using System;
using System.Windows.Forms;

namespace SwissArmyVpn
{
    internal sealed partial class VpnForm
    {
        private void HandleResize(object sender, EventArgs e)
        {
            if (WindowState == FormWindowState.Minimized)
            {
                ClearActiveToolTip();
                UpdateMonitoringTimerInterval();
                Hide();
                trayIcon.BalloonTipTitle = "Swiss Army VPN";
                trayIcon.BalloonTipText = "Still running in the system tray.";
                trayIcon.BalloonTipIcon = ToolTipIcon.Info;
                trayIcon.ShowBalloonTip(1800);
            }
        }

        private void RestoreFromTray()
        {
            ClearActiveToolTip();
            Show();
            WindowState = FormWindowState.Normal;
            ClearActiveToolTip();
            UpdateMonitoringTimerInterval();
            Activate();
            BringToFront();
            Invalidate(true);
            Update();
            UpdateStatus();
        }

        /// <summary>
        /// Dismisses both automatic and manually displayed tooltips before a tray visibility
        /// transition so WinForms cannot retain an orphaned tooltip window over the restored form.
        /// </summary>
        private void ClearActiveToolTip()
        {
            toolTips.Hide(this);
            lastDisabledToolTipControl = null;
        }

        private void HandleClosing(object sender, FormClosingEventArgs e)
        {
            if (previewState != null) return;
            if (e.CloseReason == CloseReason.WindowsShutDown)
            {
                trayIcon.Visible = false;
                return;
            }

            if (updaterHandoffStarted)
            {
                monitoringStopped = true;
                monitoringEnabled = false;
                monitoringPausedForAction = true;
                CancelLeakProbe();
                timer.Stop();
                trayIcon.Visible = false;
                trayIcon.Dispose();
                return;
            }

            if (IsActionRunning)
            {
                MessageBox.Show(
                    "Wait for the current operation to finish before exiting.",
                    "Swiss Army VPN",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
                e.Cancel = true;
                return;
            }

            string warningMessage;
            try
            {
                warningMessage = GetExitWarningMessage(ReadState());
            }
            catch
            {
                warningMessage =
                    "VPN and kill-switch status could not be verified. Exit Swiss Army VPN anyway?";
            }

            if (!string.IsNullOrEmpty(warningMessage))
            {
                DialogResult answer = MessageBox.Show(
                    warningMessage,
                    "Exit Swiss Army VPN?",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2);
                if (answer != DialogResult.Yes)
                {
                    e.Cancel = true;
                    return;
                }
            }

            monitoringStopped = true;
            monitoringEnabled = false;
            monitoringPausedForAction = true;
            CancelLeakProbe();
            timer.Stop();
            trayIcon.Visible = false;
            trayIcon.Dispose();
        }

        /// <summary>
        /// Returns an exit warning only when closing could leave a tunnel or traffic protection active,
        /// or when Windows cannot prove both are off. A verified disconnected and disarmed state exits silently.
        /// </summary>
        private static string GetExitWarningMessage(WidgetState state)
        {
            if (state == null || !string.IsNullOrEmpty(state.Error) || state.ConnectionAmbiguous)
                return "VPN and kill-switch status could not be verified. Exit Swiss Army VPN anyway?";
            if (state.FirewallProtectionOff && state.ManagedRulesPresent)
            {
                return "WARNING: Saved kill-switch rules remain while Windows Firewall is off. They may block internet " +
                    "when Firewall is turned back on. Exit anyway?";
            }
            if (state.KillSwitchActive || state.KillSwitchIncomplete)
            {
                return "WARNING: The kill switch is armed or incomplete. If this app exits, internet may stay blocked. " +
                    "Exit anyway?";
            }
            if (state.Connected)
                return "Swiss Army VPN is connected. Closing this app will not disconnect the VPN. Exit anyway?";
            return null;
        }
    }
}
