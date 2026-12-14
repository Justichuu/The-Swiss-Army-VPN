using System;
using System.Windows.Forms;

namespace SwissArmyVpn
{
    internal sealed partial class VpnForm
    {
        private void BeginConnect()
        {
            if (IsActionRunning || previewState != null) return;

            try
            {
                if (!RasManager.IsConnected(AppConfig.VpnName) &&
                    !RasManager.HasSavedCredentials(AppConfig.VpnName))
                {
                    bool killSwitchAlreadyActive = false;
                    try
                    {
                        FirewallRuleState existingRules = FirewallManager.GetRuleState();
                        killSwitchAlreadyActive = existingRules.Found > 0;
                    }
                    catch { }

                    string networkNotice = killSwitchAlreadyActive
                        ? "The kill switch was already active and remains active. Choose DISCONNECT + UNLOCK to restore normal internet."
                        : "This attempt did not change the VPN or kill switch.";
                    DialogResult answer = MessageBox.Show(
                        "Sign-in has not been set up for Swiss Army VPN.\r\n\r\n" +
                        "Choose Yes to arm the kill switch and open SET UP SIGN-IN. Enter the username and " +
                        "password for this VPN server (NordVPN manual service, Proton IKEv2, corporate, or any " +
                        "other IKEv2 login), then connect in the Windows dialog.\r\n\r\n" +
                        networkNotice,
                        "Sign-In Required",
                        MessageBoxButtons.YesNo,
                        MessageBoxIcon.Information,
                        MessageBoxDefaultButton.Button2);
                    if (answer == DialogResult.Yes) BeginProtectedSignIn(true);
                    return;
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "Swiss Army VPN", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            RunAction(new VpnActionRequest
            {
                Operation = VpnOperation.Connect,
                SuccessMessage = "Swiss Army VPN is connected and protected.",
                Execute = delegate
                {
                    ArmKillSwitchAndVerify();

                    // Do not disturb another live connection until the kill switch has been
                    // independently observed by the unelevated UI process.
                    RasManager.DisconnectOtherConnections(AppConfig.VpnName);
                    RasManager.Connect(AppConfig.VpnName, true);

                    if (!RasManager.IsConnected(AppConfig.VpnName))
                        throw new InvalidOperationException(
                            "The VPN dropped after arming. Internet remains blocked until you unlock it.");

                    VerifyPostConnectProtectionOrDisconnect();
                }
            });
        }

        private void BeginConnectOnly()
        {
            if (IsActionRunning || previewState != null) return;

            WidgetState state;
            try
            {
                state = ReadState();
                if (state.Connected) return;
                if (!RasManager.HasSavedCredentials(AppConfig.VpnName))
                {
                    MessageBox.Show(
                        "Sign-in has not been set up for Swiss Army VPN. Choose SET UP SIGN-IN, save the username and password for this VPN server, then try CONNECT ONLY again.",
                        "Sign-In Required",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Information);
                    return;
                }
                if (state.KillSwitchIncomplete && !state.FirewallProtectionOff)
                {
                    MessageBox.Show(
                        "Kill-switch setup is incomplete. Choose UNLOCK ONLY or DISCONNECT + UNLOCK before connecting.",
                        "Protection Incomplete",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Warning);
                    return;
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "Swiss Army VPN", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            bool alreadyProtected = state.KillSwitchActive && !state.FirewallProtectionOff;
            if (!alreadyProtected)
            {
                string warning = state.FirewallProtectionOff
                    ? "Windows Firewall protection is off. CONNECT ONLY will start Swiss Army VPN without verified kill-switch protection. If the VPN drops, traffic may use normal internet. Continue?"
                    : "CONNECT ONLY will start Swiss Army VPN without arming the kill switch. It will not close other VPN connections. If Swiss Army VPN drops, traffic may use normal internet. Continue?";
                if (!ConfirmPartialAction("Connect Without Arming?", warning)) return;
            }

            RunAction(new VpnActionRequest
            {
                Operation = VpnOperation.ConnectOnly,
                SuccessMessage = "Swiss Army VPN connected. Kill-switch state was not changed.",
                Execute = delegate
                {
                    RasManager.Connect(AppConfig.VpnName, false);
                    if (!RasManager.IsConnected(AppConfig.VpnName))
                        throw new InvalidOperationException("Swiss Army VPN did not report a connected state.");
                }
            });
        }
    }
}
