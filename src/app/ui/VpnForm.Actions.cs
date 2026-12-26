using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Net;
using System.Threading;
using System.Windows.Forms;

namespace SwissArmyVpn
{
    internal sealed partial class VpnForm
    {
        private void BeginArmOnly()
        {
            if (IsActionRunning || previewState != null) return;

            WidgetState state;
            try
            {
                state = ReadState();
                if (state.FirewallProtectionOff)
                    throw new FirewallProtectionException(
                        "Windows Defender Firewall is off. Turn it on before using ARM ONLY.");
                if (state.KillSwitchIncomplete)
                    throw new InvalidOperationException(
                        "Kill-switch setup is incomplete. Choose UNLOCK ONLY or DISCONNECT + UNLOCK before arming again.");
                if (state.KillSwitchActive) return;
                AssertNoOtherRasConnectionsForArmOnly();
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "Swiss Army VPN", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            if (!state.Connected && !ConfirmPartialAction(
                "Arm Without Connecting?",
                "ARM ONLY will block normal internet and DNS without connecting the VPN. The block persists until a VPN connection succeeds or you choose UNLOCK ONLY or DISCONNECT + UNLOCK. Continue?"))
                return;

            RunAction(new VpnActionRequest
            {
                Operation = VpnOperation.ArmOnly,
                SuccessMessage = state.Connected
                    ? "Kill switch armed. Swiss Army VPN remains connected."
                    : "Kill switch armed. Normal internet is blocked.",
                Execute = ArmKillSwitchAndVerify
            });
        }

        private void BeginDisconnectOnly()
        {
            if (IsActionRunning || previewState != null) return;

            WidgetState state;
            try
            {
                state = ReadState();
                if (!state.Connected) return;
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "Swiss Army VPN", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            string warning = state.KillSwitchActive && !state.FirewallProtectionOff
                ? "DISCONNECT ONLY will stop Swiss Army VPN but leave the kill switch armed. Normal internet will remain blocked. Use CONNECT ONLY to attempt reconnection or UNLOCK ONLY to restore normal internet. Continue?"
                : "DISCONNECT ONLY will stop Swiss Army VPN without changing firewall rules. The kill switch is not fully active, so traffic may use normal internet immediately. Continue?";
            if (!ConfirmPartialAction("Disconnect Without Unlocking?", warning)) return;

            RunAction(new VpnActionRequest
            {
                Operation = VpnOperation.DisconnectOnly,
                SuccessMessage = "Swiss Army VPN disconnected. Kill-switch state was not changed.",
                Execute = delegate { RasManager.Disconnect(AppConfig.VpnName); }
            });
        }

        private void BeginUnlockOnly()
        {
            if (IsActionRunning || previewState != null) return;

            WidgetState state;
            try
            {
                state = ReadState();
                if (!state.ManagedRulesPresent && !state.KillSwitchActive && !state.KillSwitchIncomplete) return;
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "Swiss Army VPN", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            string warning = state.Connected
                ? "UNLOCK ONLY will remove kill-switch firewall rules and leave Swiss Army VPN connected. If the VPN drops, traffic may use normal internet. Continue?"
                : "UNLOCK ONLY will remove the kill-switch firewall rules and restore normal internet. Swiss Army VPN will remain disconnected. Continue?";
            if (!ConfirmPartialAction("Unlock Without Disconnecting?", warning)) return;

            RunAction(new VpnActionRequest
            {
                Operation = VpnOperation.UnlockOnly,
                SuccessMessage = "Kill switch removed. VPN connection state was not changed.",
                Execute = delegate { RunElevatedHelper("--firewall-remove", null); }
            });
        }

        private static void AssertNoOtherRasConnectionsForArmOnly()
        {
            string[] otherConnections = RasManager.GetConnections()
                .Where(c => !string.Equals(c.Name, AppConfig.VpnName, StringComparison.OrdinalIgnoreCase))
                .Select(c => string.IsNullOrWhiteSpace(c.Name) ? "(unnamed RAS connection)" : c.Name)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            if (otherConnections.Length == 0) return;

            throw new InvalidOperationException(
                "ARM ONLY does not disconnect other VPN connections. Disconnect these connections first, or use CONNECT + ARM:\r\n\r\n" +
                string.Join("\r\n", otherConnections));
        }

        private static bool ConfirmPartialAction(string title, string message)
        {
            return MessageBox.Show(
                message,
                title,
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2) == DialogResult.Yes;
        }

        private void BeginDisconnect()
        {
            RunAction(new VpnActionRequest
            {
                Operation = VpnOperation.Disconnect,
                SuccessMessage = "Swiss Army VPN is disconnected. Normal internet is restored.",
                Execute = delegate
                {
                    // Restore normal networking first, even if the tunnel is already down.
                    // RAS sessions displaced during takeover are deliberately not restarted.
                    RunElevatedHelper("--firewall-remove", null);
                    RasManager.Disconnect(AppConfig.VpnName);
                }
            });
        }

        /// <summary>
        /// Arms and verifies fail-closed firewall protection before opening Windows' RAS dial
        /// dialog. The dialog can establish a connection, so it must never be opened unprotected.
        /// </summary>
        private void BeginProtectedSignIn(bool warningAlreadyAccepted)
        {
            if (IsActionRunning || previewState != null) return;

            if (!warningAlreadyAccepted)
            {
                DialogResult answer = MessageBox.Show(
                    "Windows may connect the VPN from its sign-in dialog. Swiss Army VPN will arm the whole-computer " +
                    "kill switch first. If you cancel sign-in, normal internet stays blocked until you choose " +
                    "DISCONNECT + UNLOCK.\r\n\r\nContinue?",
                    "Set Up Sign-In Safely?",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2);
                if (answer != DialogResult.Yes) return;
            }

            RunAction(new VpnActionRequest
            {
                Operation = VpnOperation.PrepareSignIn,
                SuccessMessage = "Protected sign-in is open. Unlock if you cancel it.",
                Execute = delegate
                {
                    ArmKillSwitchAndVerify();
                    RasManager.DisconnectOtherConnections(AppConfig.VpnName);
                    RasManager.OpenSignIn(AppConfig.VpnName);
                }
            });
        }

        /// <summary>
        /// Creates all managed rules and verifies their exact semantics from the unelevated process.
        /// </summary>
        private static void ArmKillSwitchAndVerify()
        {
            IPAddress[] servers = NetworkSafety.ResolveAndValidateServer(AppConfig.ServerHost);
            NetworkSafety.AssertSupportedEgress();
            FirewallManager.AssertFirewallAvailable();
            RunElevatedHelper(
                "--firewall-arm",
                string.Join(",", servers.Select(a => a.ToString()).ToArray()));

            FirewallRuleState armed = FirewallManager.GetRuleState();
            if (armed.Valid != AppConfig.RuleNames.Length)
                throw new InvalidOperationException(
                    "The kill switch did not remain fully armed. Existing VPN connections were not changed. " +
                    "Use DISCONNECT + UNLOCK before trying again.");
        }

        /// <summary>
        /// Rechecks protection after dialing. If protection cannot be proven, the new VPN session is
        /// disconnected so the application never reports an unprotected connection as successful.
        /// </summary>
        private static void VerifyPostConnectProtectionOrDisconnect()
        {
            Exception protectionFailure = null;
            try
            {
                FirewallRuleState state = FirewallManager.GetRuleState();
                if (state.Valid == AppConfig.RuleNames.Length) return;
                protectionFailure = new InvalidOperationException(
                    "The managed firewall rules no longer match the required protection.");
            }
            catch (Exception ex)
            {
                protectionFailure = ex;
            }

            try
            {
                RasManager.Disconnect(AppConfig.VpnName);
            }
            catch (Exception disconnectFailure)
            {
                throw new InvalidOperationException(
                    "Protection could not be verified, and Windows could not disconnect the VPN. " +
                    "Use DISCONNECT + UNLOCK immediately. Internet may be unprotected or blocked.",
                    new AggregateException(protectionFailure, disconnectFailure));
            }

            throw new InvalidOperationException(
                "Protection could not be verified after connecting, so Swiss Army VPN was disconnected. " +
                "Firewall rules remain fail-closed; use DISCONNECT + UNLOCK to restore normal internet.",
                protectionFailure);
        }

        private static void RunElevatedHelper(string command, string value)
        {
            string arguments = command;
            if (!string.IsNullOrEmpty(value)) arguments += " " + QuoteCommandLine(value);

            Process process;
            try
            {
                process = Process.Start(new ProcessStartInfo
                {
                    FileName = Application.ExecutablePath,
                    Arguments = arguments,
                    UseShellExecute = true,
                    Verb = "runas",
                    WindowStyle = ProcessWindowStyle.Hidden
                });
                if (process == null)
                    throw new InvalidOperationException(
                        "Windows could not open Administrator approval. Try again or ask Justichuu.");
            }
            catch (Win32Exception ex)
            {
                if (ex.NativeErrorCode == 1223)
                    throw new InvalidOperationException("Administrator approval was canceled. No changes were made.");
                throw new InvalidOperationException(
                    "Windows could not open Administrator approval. Try again or ask Justichuu.");
            }

            using (process)
            {
                process.WaitForExit();
                if (process.ExitCode != 0)
                {
                    if (string.Equals(command, "--firewall-arm", StringComparison.OrdinalIgnoreCase))
                    {
                        string armFailure =
                            "The kill switch could not be turned on. No VPN connection was changed.";
                        try
                        {
                            FirewallRuleState stored = FirewallManager.GetStoredRuleState();
                            armFailure = stored.Found > 0
                                ? "Kill-switch setup failed and some firewall rules remain. Internet may be blocked. " +
                                  "Use DISCONNECT + UNLOCK or Emergency Unlock."
                                : armFailure + " No partial firewall rules remain.";
                        }
                        catch
                        {
                            armFailure =
                                "Kill-switch setup failed, and Windows could not verify whether partial firewall rules remain. " +
                                "Internet may be blocked. Use DISCONNECT + UNLOCK or Emergency Unlock.";
                        }
                        throw new InvalidOperationException(armFailure);
                    }
                    if (string.Equals(command, "--firewall-remove", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException(
                            "The kill switch could not be fully removed. Internet may still be blocked. " +
                            "Run Emergency Unlock or ask Justichuu.");
                    if (string.Equals(command, "--clear-default-credentials", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException(
                            "Windows could not clear the shared default VPN sign-in. " +
                            "The sign-in saved for this Windows account was not changed. Try again or ask Justichuu.");
                    throw new InvalidOperationException("The requested VPN change failed. Try again or ask Justichuu.");
                }
            }
        }

        private static string QuoteCommandLine(string value)
        {
            return "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        }

        private void ClearSavedCredentials()
        {
            if (IsActionRunning || previewState != null) return;

            bool connected = false;
            try { connected = RasManager.IsConnected(AppConfig.VpnName); }
            catch { }

            string confirmation =
                "Clear the username, password, and domain saved by Windows for Swiss Army VPN?\r\n\r\n" +
                (connected
                    ? "The current VPN connection will stay open, but SET UP SIGN-IN will be required after it disconnects."
                    : "SET UP SIGN-IN will be required before the next connection.");

            DialogResult answer = MessageBox.Show(
                confirmation,
                "Clear Saved Credentials?",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.Yes) return;

            currentOperation = VpnOperation.ClearCredentials;
            timer.Stop();
            UseWaitCursor = true;
            ApplyControlState(null);

            bool sharedDefaultCleared = false;
            try
            {
                // Clear shared defaults while elevated, then return to the original Windows
                // identity to clear that user's private RAS credential record.
                RunElevatedHelper("--clear-default-credentials", null);
                sharedDefaultCleared = true;
                RasManager.ClearCurrentUserCredentials(AppConfig.VpnName);
                if (RasManager.HasSavedCredentials(AppConfig.VpnName))
                    throw new InvalidOperationException(
                        "Windows still reports a saved Swiss Army VPN sign-in for this account. " +
                        "Nothing was reported as cleared; try again or ask Justichuu.");
                MessageBox.Show(
                    "The shared default sign-in and credentials saved for this Windows account are now cleared.\r\n\r\n" +
                    (connected
                        ? "The current VPN connection was not disconnected. Use SET UP SIGN-IN before reconnecting."
                        : "Use SET UP SIGN-IN before connecting."),
                    "Credentials Cleared",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                string message = sharedDefaultCleared
                    ? "The shared default sign-in was cleared, but the sign-in saved for this Windows account was not.\r\n\r\n" +
                      ex.Message
                    : ex.Message;
                MessageBox.Show(message, "Swiss Army VPN", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                currentOperation = VpnOperation.None;
                UseWaitCursor = false;
                UpdateStatus();
                ResumeMonitoringAfterAction();
            }
        }

        /// <summary>
        /// Runs one serialized VPN transition off the UI thread and returns all completion handling
        /// to the form thread. The operation enum is the single source of truth for the busy state.
        /// </summary>
        private void RunAction(VpnActionRequest request)
        {
            if (request == null) throw new ArgumentNullException("request");
            if (request.Execute == null) throw new ArgumentException("The VPN action has no work to run.", "request");
            if (request.Operation == VpnOperation.None)
                throw new ArgumentException("The VPN action must declare an operation.", "request");
            if (IsActionRunning || previewState != null) return;

            currentOperation = request.Operation;
            PauseMonitoringForAction();
            ApplyBusyState(request.Operation);
            UseWaitCursor = true;

            ThreadPool.QueueUserWorkItem(delegate
            {
                Exception failure = null;
                try { request.Execute(); }
                catch (Exception ex) { failure = ex; }

                BeginInvoke(new Action(delegate
                {
                    currentOperation = VpnOperation.None;
                    ResetActionLabels();
                    UseWaitCursor = false;
                    if (failure == null && request.Operation == VpnOperation.ChangeServer)
                        serverComboBox.Text = AppConfig.ServerHost;
                    UpdateStatus();
                    ResumeMonitoringAfterAction();

                    if (failure != null)
                    {
                        ShowActionFailure(failure);
                    }
                    else
                    {
                        trayIcon.BalloonTipTitle = "Swiss Army VPN";
                        trayIcon.BalloonTipText = request.SuccessMessage;
                        trayIcon.BalloonTipIcon = ToolTipIcon.Info;
                        trayIcon.ShowBalloonTip(2500);
                    }
                }));
            });
        }

        /// <summary>
        /// Failures that can only be cleared by running a command get the copyable dialog. Every
        /// other failure keeps the plain message box.
        /// </summary>
        private void ShowActionFailure(Exception failure)
        {
            CommandRequiredException commandFailure = failure as CommandRequiredException;
            if (commandFailure != null)
            {
                CommandFailureDialog.Show(
                    this,
                    "Swiss Army VPN",
                    commandFailure.Message,
                    commandFailure.Command);
                return;
            }

            MessageBox.Show(failure.Message, "Swiss Army VPN", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }

        private void PauseMonitoringForAction()
        {
            Interlocked.Increment(ref monitoringEpoch);
            monitoringPausedForAction = true;
            timer.Stop();
            lock (monitoringSync)
            {
                protectionGeneration++;
                monitoredConnectionVerified = false;
                monitoredConnectionObservedUtc = DateTime.MinValue;
                monitoredTrafficReady = false;
                previousTrafficSample = null;
                monitoredPingAvailable = false;
                monitoredPingSucceeded = false;
                leakMonitorSnapshot = LeakMonitorSnapshot.Create(LeakCheckState.WaitingForProtection);
                nextLeakProbeAllowedUtc = DateTime.MinValue;
            }
            CancelLeakProbe();
            if (monitoringEnabled)
            {
                SetTelemetryDisplay(
                    "ACTION RUNNING | LIVE CHECK PAUSED",
                    Color.FromArgb(84, 150, 235));
                SetLeakDisplay(
                    "ROUTE CHECK PAUSED DURING ACTION",
                    Color.FromArgb(84, 150, 235),
                    "IP LEAK CHECK: PAUSED",
                    Color.FromArgb(84, 150, 235));
            }
        }

        private void ApplyBusyState(VpnOperation operation)
        {
            bool connecting = operation == VpnOperation.Connect;
            bool connectingOnly = operation == VpnOperation.ConnectOnly;
            bool armingOnly = operation == VpnOperation.ArmOnly;
            bool disconnecting = operation == VpnOperation.Disconnect;
            bool disconnectingOnly = operation == VpnOperation.DisconnectOnly;
            bool unlockingOnly = operation == VpnOperation.UnlockOnly;
            bool preparingSignIn = operation == VpnOperation.PrepareSignIn;
            bool changingServer = operation == VpnOperation.ChangeServer;
            connectButton.Text = connecting ? "CONNECTING..." : "CONNECT + ARM";
            connectOnlyButton.Text = connectingOnly ? "CONNECT..." : "CONNECT";
            armOnlyButton.Text = armingOnly ? "ARM..." : "ARM";
            disconnectButton.Text = disconnecting ? "DISCONNECTING..." : "DISCONNECT + UNLOCK";
            disconnectOnlyButton.Text = disconnectingOnly ? "STOP..." : "DISCONNECT";
            unlockOnlyButton.Text = unlockingOnly ? "UNLOCK..." : "UNLOCK";
            signInButton.Text = preparingSignIn ? "ARMING SIGN-IN..." : "SET UP SIGN-IN";
            applyServerButton.Text = changingServer ? "APPLYING..." : "APPLY";
            trayConnectItem.Text = connecting ? "Connecting + Arming..." : "Connect + Arm";
            trayConnectOnlyItem.Text = connectingOnly ? "Connecting Only..." : "Connect Only...";
            trayArmOnlyItem.Text = armingOnly ? "Arming Only..." : "Arm Only...";
            trayDisconnectItem.Text = disconnecting ? "Disconnecting + Unlocking..." : "Disconnect + Unlock";
            trayDisconnectOnlyItem.Text = disconnectingOnly ? "Disconnecting Only..." : "Disconnect Only...";
            trayUnlockOnlyItem.Text = unlockingOnly ? "Unlocking Only..." : "Unlock Only...";
            traySignInItem.Text = preparingSignIn ? "Arming Protected Sign-In..." : "Set Up Sign-In";
            switch (updateCheckState)
            {
                case UpdateCheckState.Checking:
                    updateLink.Text = "CHECKING...";
                    trayUpdateItem.Text = "Checking for Updates...";
                    break;
                case UpdateCheckState.AwaitingConfirmation:
                    updateLink.Text = "UPDATE READY";
                    trayUpdateItem.Text = "Update Available";
                    break;
                case UpdateCheckState.Preparing:
                    updateLink.Text = "PREPARING...";
                    trayUpdateItem.Text = "Preparing Update...";
                    break;
                case UpdateCheckState.Starting:
                    updateLink.Text = "STARTING...";
                    trayUpdateItem.Text = "Starting Update...";
                    break;
                default:
                    updateLink.Text = "CHECK UPDATE";
                    trayUpdateItem.Text = "Check for Updates...";
                    break;
            }
            ApplyControlState(null);

            if (operation == VpnOperation.CheckingUpdate)
            {
                ApplyStatus(Color.FromArgb(84, 150, 235), "CHECKING FOR UPDATE",
                    "Reading the private GitHub release...", "Checking for update");
                return;
            }
            if (operation == VpnOperation.AwaitingUpdateConfirmation)
            {
                ApplyStatus(Color.FromArgb(84, 150, 235), "UPDATE AVAILABLE",
                    "Waiting for your answer...", "Update available");
                return;
            }
            if (operation == VpnOperation.PreparingUpdate)
            {
                ApplyStatus(Color.FromArgb(84, 150, 235), "PREPARING UPDATE",
                    "Downloading and verifying the private release...", "Preparing update");
                return;
            }
            if (operation == VpnOperation.StartingUpdate)
            {
                ApplyStatus(Color.FromArgb(84, 150, 235), "STARTING UPDATE",
                    "The VPN and kill switch will stay as they are.", "Starting update");
                return;
            }
            if (operation == VpnOperation.ChangeServer)
            {
                ApplyStatus(Color.FromArgb(84, 150, 235), "CHANGING SERVER",
                    "Validating and updating the Windows VPN profile...", "Changing VPN server");
                return;
            }

            if (operation == VpnOperation.Connect)
            {
                ApplyDisplayState(WidgetDisplayState.Connecting, null);
            }
            else if (operation == VpnOperation.ConnectOnly)
            {
                ApplyDisplayState(WidgetDisplayState.ConnectingOnly, null);
            }
            else if (operation == VpnOperation.ArmOnly)
            {
                ApplyDisplayState(WidgetDisplayState.ArmingOnly, null);
            }
            else if (operation == VpnOperation.PrepareSignIn)
            {
                ApplyDisplayState(WidgetDisplayState.PreparingSignIn, null);
            }
            else if (operation == VpnOperation.Disconnect)
            {
                ApplyDisplayState(WidgetDisplayState.Disconnecting, null);
            }
            else if (operation == VpnOperation.DisconnectOnly)
            {
                ApplyDisplayState(WidgetDisplayState.DisconnectingOnly, null);
            }
            else if (operation == VpnOperation.UnlockOnly)
            {
                ApplyDisplayState(WidgetDisplayState.UnlockingOnly, null);
            }
        }

        private void ResetActionLabels()
        {
            connectButton.Text = "CONNECT + ARM";
            connectOnlyButton.Text = "CONNECT";
            armOnlyButton.Text = "ARM";
            disconnectButton.Text = "DISCONNECT + UNLOCK";
            disconnectOnlyButton.Text = "DISCONNECT";
            unlockOnlyButton.Text = "UNLOCK";
            signInButton.Text = "SET UP SIGN-IN";
            applyServerButton.Text = "APPLY";
            trayConnectItem.Text = "Connect + Arm";
            trayConnectOnlyItem.Text = "Connect Only...";
            trayArmOnlyItem.Text = "Arm Only...";
            trayDisconnectItem.Text = "Disconnect + Unlock";
            trayDisconnectOnlyItem.Text = "Disconnect Only...";
            trayUnlockOnlyItem.Text = "Unlock Only...";
            traySignInItem.Text = "Set Up Sign-In";
            updateLink.Text = "CHECK UPDATE";
            trayUpdateItem.Text = "Check for Updates...";
        }

        private void ApplyControlState(WidgetState state)
        {
            bool protectedState = state != null && state.Connected && state.KillSwitchActive && !state.KillSwitchIncomplete;
            bool fullyInactive = state != null && !state.Connected && !state.KillSwitchActive && !state.KillSwitchIncomplete;
            bool protectionCanArm = state != null && !state.FirewallProtectionOff;
            bool connectEnabled = !IsActionRunning && protectionCanArm && !protectedState && !state.KillSwitchIncomplete;
            bool disconnectEnabled = !IsActionRunning && (state == null || !fullyInactive);
            bool connectOnlyEnabled = !IsActionRunning && state != null && !state.Connected &&
                (!state.KillSwitchIncomplete || state.FirewallProtectionOff);
            bool armOnlyEnabled = !IsActionRunning && protectionCanArm &&
                !state.KillSwitchActive && !state.KillSwitchIncomplete;
            bool disconnectOnlyEnabled = !IsActionRunning && state != null && state.Connected;
            bool unlockOnlyEnabled = !IsActionRunning &&
                (state == null || state.ManagedRulesPresent || state.KillSwitchActive || state.KillSwitchIncomplete);
            bool signInEnabled = !IsActionRunning && protectionCanArm;

            SetButtonAvailability(connectButton, connectEnabled, ConnectButtonColor);
            SetButtonAvailability(connectOnlyButton, connectOnlyEnabled, ConnectButtonColor);
            SetButtonAvailability(armOnlyButton, armOnlyEnabled, ConnectButtonColor);
            SetButtonAvailability(disconnectButton, disconnectEnabled, DisconnectButtonColor);
            SetButtonAvailability(disconnectOnlyButton, disconnectOnlyEnabled, DisconnectButtonColor);
            SetButtonAvailability(unlockOnlyButton, unlockOnlyEnabled, DisconnectButtonColor);
            signInButton.Enabled = signInEnabled;
            clearCredentialsButton.Enabled = !IsActionRunning;
            refreshButton.Enabled = !IsActionRunning;
            serverComboBox.Enabled = !IsActionRunning && previewState == null;
            serverModeCombo.Enabled = !IsActionRunning && previewState == null;
            SetButtonAvailability(
                applyServerButton,
                !IsActionRunning && previewState == null,
                Color.FromArgb(55, 89, 144));
            monitorCheck.Enabled = !IsActionRunning;
            trayConnectItem.Enabled = connectEnabled;
            trayConnectOnlyItem.Enabled = connectOnlyEnabled;
            trayArmOnlyItem.Enabled = armOnlyEnabled;
            trayDisconnectItem.Enabled = disconnectEnabled;
            trayDisconnectOnlyItem.Enabled = disconnectOnlyEnabled;
            trayUnlockOnlyItem.Enabled = unlockOnlyEnabled;
            traySignInItem.Enabled = signInEnabled;
            trayClearCredentialsItem.Enabled = !IsActionRunning;
            updateLink.Enabled = !IsActionRunning && previewState == null;
            trayUpdateItem.Enabled = !IsActionRunning && previewState == null;
        }

        private static void SetButtonAvailability(Button button, bool enabled, Color enabledColor)
        {
            button.Enabled = enabled;
            button.BackColor = enabled ? enabledColor : DisabledButtonColor;
            button.ForeColor = enabled ? Color.White : Color.FromArgb(164, 169, 179);
            button.FlatAppearance.BorderColor = enabled
                ? Color.FromArgb(235, 238, 244)
                : Color.FromArgb(92, 97, 108);
            button.Cursor = enabled ? Cursors.Hand : Cursors.Default;
        }
    }
}
