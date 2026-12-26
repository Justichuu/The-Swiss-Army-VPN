using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Forms;

namespace SwissArmyVpn
{
    internal sealed partial class VpnForm
    {
        private static string ServerModeLabel(ServerSelectionMode mode)
        {
            if (mode == ServerSelectionMode.BringYourOwn) return "Bring your own";
            if (mode == ServerSelectionMode.AnyNordVpn) return "Any NordVPN";
            return "Swiss NordVPN";
        }

        private ServerSelectionMode SelectedServerMode()
        {
            string selected = serverModeCombo.SelectedItem as string;
            if (string.Equals(selected, ServerModeLabel(ServerSelectionMode.BringYourOwn), StringComparison.Ordinal))
                return ServerSelectionMode.BringYourOwn;
            if (string.Equals(selected, ServerModeLabel(ServerSelectionMode.AnyNordVpn), StringComparison.Ordinal))
                return ServerSelectionMode.AnyNordVpn;
            return ServerSelectionMode.SwissNordVpn;
        }

        private static ServerSelectionMode ReadServerSelectionMode()
        {
            try { return AppConfig.ServerMode; }
            catch { return ServerSelectionMode.SwissNordVpn; }
        }

        private static void SaveServerSelectionMode(ServerSelectionMode value)
        {
            try { AppConfig.ServerMode = value; }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "Swiss Army VPN", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        /// <summary>
        /// Validates the selected hostname before launching the transactional elevated switcher.
        /// The switcher performs the authoritative connected/firewall checks and updates the RAS
        /// profile, persisted server file, and install state as one rollback-capable operation.
        /// </summary>
        private void BeginServerChange()
        {
            if (IsActionRunning || previewState != null) return;

            ServerSelectionMode mode = SelectedServerMode();
            string hostname;
            try
            {
                hostname = NetworkSafety.NormalizeServerHostname(serverComboBox.Text, mode);
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "Invalid VPN Server", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            if (string.Equals(hostname, AppConfig.ServerHost, StringComparison.OrdinalIgnoreCase)) return;
            if (MessageBox.Show(
                "Change the Windows VPN profile and kill-switch server to:\r\n\r\n" + hostname +
                "\r\n\r\nThe VPN must be disconnected and the kill switch unlocked." +
                (mode == ServerSelectionMode.BringYourOwn
                    ? "\r\n\r\nBring your own uses Windows IKEv2 with the username and password from SET UP SIGN-IN. " +
                      "WireGuard and OpenVPN clients are not driven by this widget."
                    : string.Empty),
                "Apply VPN Server?",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                return;

            RunAction(new VpnActionRequest
            {
                Operation = VpnOperation.ChangeServer,
                SuccessMessage = "VPN server changed to " + hostname + ".",
                Execute = delegate { RunServerSwitcher(hostname, mode); }
            });
        }

        private static void RunServerSwitcher(string hostname, ServerSelectionMode mode)
        {
            string scriptPath = Path.Combine(
                AppDomain.CurrentDomain.BaseDirectory,
                AppConfig.ServerSwitcherScriptName);
            if (!File.Exists(scriptPath))
                throw new InvalidOperationException(
                    "The server-switch helper is missing. Reinstall Swiss Army VPN before changing servers.");

            string arguments = "-NoProfile -ExecutionPolicy Bypass -File \"" + scriptPath +
                "\" -Server \"" + hostname + "\"";
            if (mode == ServerSelectionMode.BringYourOwn)
                arguments += " -BringYourOwn";
            else if (mode == ServerSelectionMode.AnyNordVpn)
                arguments += " -AllowAnyNordVpn";
            Process process;
            try
            {
                process = Process.Start(new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = arguments,
                    UseShellExecute = true,
                    Verb = "runas",
                    WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory,
                    WindowStyle = ProcessWindowStyle.Hidden
                });
                if (process == null)
                    throw new InvalidOperationException("Windows could not open Administrator approval.");
            }
            catch (Win32Exception ex)
            {
                if (ex.NativeErrorCode == 1223)
                    throw new InvalidOperationException("Administrator approval was canceled. The VPN server was not changed.");
                throw new InvalidOperationException("Windows could not open Administrator approval for the server change.", ex);
            }

            using (process)
            {
                process.WaitForExit();
                if (process.ExitCode != 0)
                    throw new InvalidOperationException(
                        "The VPN server change failed. The previous setting should still be active; run the switch helper manually for detailed output.");
            }
        }
    }
}
