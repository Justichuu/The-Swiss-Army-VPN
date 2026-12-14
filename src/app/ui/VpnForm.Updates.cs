using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

namespace SwissArmyVpn
{
    internal sealed partial class VpnForm
    {
        /// <summary>
        /// Starts a serialized, non-blocking check of the latest private GitHub release.
        /// GitHub CLI retains and supplies its own credential; this app never reads the token.
        /// </summary>
        private void BeginCheckForUpdate()
        {
            if (IsActionRunning || previewState != null) return;

            currentOperation = VpnOperation.CheckingUpdate;
            updateCheckState = UpdateCheckState.Checking;
            PauseMonitoringForAction();
            ApplyBusyState(currentOperation);
            UseWaitCursor = true;

            ThreadPool.QueueUserWorkItem(delegate
            {
                GitHubReleaseInfo release = null;
                Exception failure = null;
                try { release = PrivateUpdateManager.CheckLatestRelease(); }
                catch (Exception ex) { failure = ex; }

                PostToUi(delegate { CompleteReleaseCheck(release, failure); });
            });
        }

        private void CompleteReleaseCheck(GitHubReleaseInfo release, Exception failure)
        {
            if (failure != null)
            {
                FinishUpdateOperation(UpdateCheckState.Failed);
                MessageBox.Show(
                    string.IsNullOrWhiteSpace(failure.Message)
                        ? "The private update check failed. Nothing was downloaded."
                        : failure.Message,
                    "Swiss Army VPN Update",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
                return;
            }
            if (release == null)
            {
                FinishUpdateOperation(UpdateCheckState.Failed);
                MessageBox.Show(
                    "GitHub did not return release information. Nothing was downloaded.",
                    "Swiss Army VPN Update",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
                return;
            }

            Version currentVersion = Version.Parse(AppConfig.CurrentVersion);
            int comparison = release.Version.CompareTo(currentVersion);
            if (comparison == 0)
            {
                FinishUpdateOperation(UpdateCheckState.Idle);
                MessageBox.Show(
                    "Swiss Army VPN v" + AppConfig.CurrentVersion + " is already current.",
                    "No Update Needed",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
                return;
            }
            if (comparison < 0)
            {
                FinishUpdateOperation(UpdateCheckState.Idle);
                MessageBox.Show(
                    "This build is newer than the latest published release. No downgrade was performed.",
                    "No Update Needed",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
                return;
            }

            currentOperation = VpnOperation.AwaitingUpdateConfirmation;
            updateCheckState = UpdateCheckState.AwaitingConfirmation;
            ApplyBusyState(currentOperation);
            DialogResult answer = MessageBox.Show(
                "Swiss Army VPN v" + release.VersionText + " is available. Download and install it now?\r\n\r\n" +
                "The app will close. Your VPN connection and kill switch will not be changed.",
                "Private Update Available",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button1);
            if (answer != DialogResult.Yes)
            {
                FinishUpdateOperation(UpdateCheckState.Idle);
                return;
            }

            BeginUpdaterPreparation(release);
        }

        private void BeginUpdaterPreparation(GitHubReleaseInfo release)
        {
            if (release == null) throw new ArgumentNullException("release");
            currentOperation = VpnOperation.PreparingUpdate;
            updateCheckState = UpdateCheckState.Preparing;
            ApplyBusyState(currentOperation);

            ThreadPool.QueueUserWorkItem(delegate
            {
                UpdaterHandoffResult result = PrepareUpdaterHandoff(release);
                PostToUi(delegate
                {
                    if (!result.Ready)
                    {
                        FinishUpdateOperation(UpdateCheckState.Failed);
                        MessageBox.Show(
                            result.FailureMessage,
                            "Swiss Army VPN Update",
                            MessageBoxButtons.OK,
                            MessageBoxIcon.Error);
                        return;
                    }

                    currentOperation = VpnOperation.StartingUpdate;
                    updateCheckState = UpdateCheckState.Starting;
                    ApplyBusyState(currentOperation);
                    updaterHandoffStarted = true;
                    Close();
                });
            });
        }

        /// <summary>
        /// Starts the installed updater unelevated, then waits for its elevated child to validate the
        /// locked release and signal readiness. The form closes only after this handshake succeeds.
        /// </summary>
        private static UpdaterHandoffResult PrepareUpdaterHandoff(GitHubReleaseInfo release)
        {
            string installDirectory = Path.GetFullPath(AppDomain.CurrentDomain.BaseDirectory).TrimEnd('\\');
            string updateScript = Path.Combine(installDirectory, AppConfig.UpdateScriptName);
            if (!File.Exists(updateScript))
            {
                return new UpdaterHandoffResult
                {
                    FailureMessage =
                        "The update helper is missing. Reinstall Swiss Army VPN from the latest package, then try again."
                };
            }

            string transactionId = Guid.NewGuid().ToString("N");
            string localUpdateRoot = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Justichuu",
                "Swiss Army VPN",
                "Updates",
                transactionId);
            string protectedStatusRoot = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "Swiss Army VPN",
                "Updates",
                transactionId);
            string readyPath = Path.Combine(protectedStatusRoot, "ready.txt");
            string protectedFailurePath = Path.Combine(protectedStatusRoot, "failure.txt");
            string localFailurePath = Path.Combine(localUpdateRoot, "failure.txt");
            string localCancelPath = Path.Combine(localUpdateRoot, "cancel.txt");

            try
            {
                ValidateInstalledUpdateHelper(installDirectory, updateScript);
                string powershell = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                    "System32", "WindowsPowerShell", "v1.0", "powershell.exe");
                string[] arguments =
                {
                    "-NoProfile",
                    "-ExecutionPolicy", "Bypass",
                    "-WindowStyle", "Hidden",
                    "-File", updateScript,
                    "-ExpectedTag", release.TagName,
                    "-ParentProcessId", Process.GetCurrentProcess().Id.ToString(
                        System.Globalization.CultureInfo.InvariantCulture),
                    "-ParentProcessStartTimeUtcTicks", Process.GetCurrentProcess().StartTime.ToUniversalTime().Ticks.ToString(
                        System.Globalization.CultureInfo.InvariantCulture),
                    "-GitHubCliPath", release.GitHubCliPath,
                    "-TransactionId", transactionId
                };
                ProcessStartInfo startInfo = new ProcessStartInfo
                {
                    FileName = powershell,
                    Arguments = string.Join(
                        " ",
                        arguments.Select(PrivateUpdateManager.QuoteArgument).ToArray()),
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden,
                    WorkingDirectory = installDirectory
                };
                foreach (string variableName in new[] { "GH_TOKEN", "GITHUB_TOKEN", "GH_HOST", "GH_REPO", "GH_CONFIG_DIR" })
                    startInfo.EnvironmentVariables.Remove(variableName);

                using (Process updater = Process.Start(startInfo))
                {
                    if (updater == null)
                        throw new InvalidOperationException("Windows did not start the update helper.");

                    DateTime deadline = DateTime.UtcNow.AddMinutes(5);
                    while (DateTime.UtcNow < deadline)
                    {
                        if (File.Exists(readyPath)) return new UpdaterHandoffResult { Ready = true };
                        string failure = ReadHandshakeFailure(protectedFailurePath);
                        string localFailure = ReadHandshakeFailure(localFailurePath);
                        if (failure != null || localFailure != null)
                        {
                            if (localFailure != null) TryDeleteLocalUpdateDirectory(localUpdateRoot);
                            return new UpdaterHandoffResult { FailureMessage = failure ?? localFailure };
                        }
                        if (updater.HasExited)
                        {
                            Thread.Sleep(150);
                            failure = ReadHandshakeFailure(protectedFailurePath);
                            localFailure = ReadHandshakeFailure(localFailurePath);
                            if (localFailure != null) TryDeleteLocalUpdateDirectory(localUpdateRoot);
                            return new UpdaterHandoffResult
                            {
                                FailureMessage = failure ?? localFailure ??
                                    "The update helper stopped before it was ready. Nothing was installed."
                            };
                        }
                        Thread.Sleep(200);
                    }

                    try
                    {
                        Directory.CreateDirectory(localUpdateRoot);
                        File.WriteAllText(localCancelPath, "cancel", new UTF8Encoding(false));
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                    try
                    {
                        if (updater.WaitForExit(5000)) TryDeleteLocalUpdateDirectory(localUpdateRoot);
                    }
                    catch (InvalidOperationException) { }
                    return new UpdaterHandoffResult
                    {
                        FailureMessage =
                            "The update did not become ready in five minutes. The app stayed open and nothing was installed."
                    };
                }
            }
            catch (Win32Exception ex)
            {
                return new UpdaterHandoffResult
                {
                    FailureMessage = ex.NativeErrorCode == 1223
                        ? "Administrator approval was canceled. The update was not installed."
                        : "Windows could not start the update helper. Nothing was installed."
                };
            }
            catch (Exception)
            {
                return new UpdaterHandoffResult
                {
                    FailureMessage = "Windows could not start the update helper. Nothing was installed."
                };
            }
        }

        private static string ReadHandshakeFailure(string failurePath)
        {
            if (!File.Exists(failurePath)) return null;
            try
            {
                string message = File.ReadAllText(failurePath).Trim();
                if (message.Length > 2000) message = message.Substring(0, 2000);
                return message.Length == 0
                    ? "The update helper stopped safely. Nothing was installed."
                    : message;
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        private static void TryDeleteLocalUpdateDirectory(string directory)
        {
            try
            {
                string safeRoot = Path.GetFullPath(Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Justichuu", "Swiss Army VPN", "Updates")).TrimEnd('\\') + "\\";
                string resolved = Path.GetFullPath(directory).TrimEnd('\\');
                if (resolved.StartsWith(safeRoot, StringComparison.OrdinalIgnoreCase) &&
                    Regex.IsMatch(Path.GetFileName(resolved), "^[a-f0-9]{32}$", RegexOptions.CultureInvariant) &&
                    Directory.Exists(resolved))
                {
                    Directory.Delete(resolved, true);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        /// <summary>
        /// Binds update execution to the protected installation registered by the installer. This
        /// prevents a copied EXE from running an arbitrary same-name PowerShell file beside itself.
        /// </summary>
        private static void ValidateInstalledUpdateHelper(string installDirectory, string updateScript)
        {
            string normalizedInstall = Path.GetFullPath(installDirectory).TrimEnd('\\');
            string stateDirectory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "Swiss Army VPN");
            string statePath = Path.Combine(stateDirectory, "install-state.json");
            string markerPath = Path.Combine(normalizedInstall, "install-ownership.json");
            if (!File.Exists(statePath) || !File.Exists(markerPath) || !File.Exists(updateScript))
            {
                throw new InvalidOperationException(
                    "Private updates require the installed copy of Swiss Army VPN. Reinstall the latest package first.");
            }

            string state = File.ReadAllText(statePath);
            string marker = File.ReadAllText(markerPath);
            string stateProduct = ReadJsonStringProperty(state, "ProductName");
            string stateInstallId = ReadJsonStringProperty(state, "InstallId");
            string stateInstallDirectory = ReadJsonStringProperty(state, "InstallDirectory");
            string stateVersion = ReadJsonStringProperty(state, "Version");
            string markerProduct = ReadJsonStringProperty(marker, "ProductName");
            string markerInstallId = ReadJsonStringProperty(marker, "InstallId");
            string markerInstallDirectory = ReadJsonStringProperty(marker, "InstallDirectory");
            string markerVersion = ReadJsonStringProperty(marker, "Version");
            Guid parsedInstallId;
            if (!string.Equals(stateProduct, AppConfig.VpnName, StringComparison.Ordinal) ||
                !string.Equals(markerProduct, AppConfig.VpnName, StringComparison.Ordinal) ||
                !Guid.TryParse(stateInstallId, out parsedInstallId) ||
                !string.Equals(stateInstallId, markerInstallId, StringComparison.Ordinal) ||
                !string.Equals(stateVersion, AppConfig.CurrentVersion, StringComparison.Ordinal) ||
                !string.Equals(stateVersion, markerVersion, StringComparison.Ordinal) ||
                !string.Equals(
                    Path.GetFullPath(stateInstallDirectory).TrimEnd('\\'),
                    normalizedInstall,
                    StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(
                    Path.GetFullPath(markerInstallDirectory).TrimEnd('\\'),
                    normalizedInstall,
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    "The installation ownership records do not match this app. Nothing was downloaded.");
            }

            using (Microsoft.Win32.RegistryKey key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Swiss Army VPN Widget",
                false))
            {
                if (key == null ||
                    !AppConfig.IsSupportedPublisher(Convert.ToString(key.GetValue("Publisher"))) ||
                    !string.Equals(Convert.ToString(key.GetValue("DisplayVersion")), AppConfig.CurrentVersion, StringComparison.Ordinal) ||
                    !string.Equals(
                        Path.GetFullPath(Convert.ToString(key.GetValue("InstallLocation"))).TrimEnd('\\'),
                        normalizedInstall,
                        StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException(
                        "Windows does not recognize this as the installed Swiss Army VPN app. Nothing was downloaded.");
                }
            }

            if ((File.GetAttributes(updateScript) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("The installed update helper is linked. Update stopped safely.");
        }

        private static string ReadJsonStringProperty(string json, string propertyName)
        {
            if (json == null) throw new ArgumentNullException("json");
            Match match = Regex.Match(
                json,
                "\\\"" + Regex.Escape(propertyName) + "\\\"\\s*:\\s*\\\"(?<value>(?:\\\\.|[^\\\"])*)\\\"",
                RegexOptions.CultureInvariant);
            if (!match.Success)
                throw new InvalidOperationException("The installation ownership data is incomplete.");
            return Regex.Unescape(match.Groups["value"].Value);
        }

        private void PostToUi(Action action)
        {
            if (action == null || IsDisposed || Disposing) return;
            try { BeginInvoke(action); }
            catch (InvalidOperationException) { }
        }

        private void FinishUpdateOperation(UpdateCheckState finalState)
        {
            updateCheckState = finalState;
            currentOperation = VpnOperation.None;
            ResetActionLabels();
            UseWaitCursor = false;
            UpdateStatus();
            ResumeMonitoringAfterAction();
            if (finalState == UpdateCheckState.Failed) updateCheckState = UpdateCheckState.Idle;
        }
    }
}
