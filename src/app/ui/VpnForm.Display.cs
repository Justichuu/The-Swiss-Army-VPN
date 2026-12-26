using System;
using System.Drawing;
using System.Globalization;

namespace SwissArmyVpn
{
    internal sealed partial class VpnForm
    {
        private void ApplyPreviewTelemetry(WidgetState state)
        {
            bool protectedState = state != null && state.Connected && state.KillSwitchActive &&
                !state.KillSwitchIncomplete && !state.FirewallProtectionOff;
            SetTelemetryDisplay(
                protectedState && state.PreviewTelemetryAvailable
                    ? "PROTECTED | LATENCY " + state.PreviewLatencyMilliseconds.ToString(CultureInfo.InvariantCulture) +
                      " ms | D " + state.PreviewDownloadMbps.ToString("0.0", CultureInfo.InvariantCulture) +
                      " / U " + state.PreviewUploadMbps.ToString("0.0", CultureInfo.InvariantCulture) + " Mbps"
                    : protectedState
                    ? "PROTECTED | LATENCY -- | D -- / U -- Mbps"
                    : "NOT PROTECTED | LATENCY OFF | D -- / U -- Mbps",
                protectedState
                    ? Color.FromArgb(244, 196, 75)
                    : Color.FromArgb(239, 75, 79));
            SetLeakDisplay(
                protectedState
                    ? "ROUTE: VPN TUNNEL | IPv4: REACHABLE | IPv6: NO RESPONSE"
                    : "ROUTE CHECK: FULL PROTECTION REQUIRED",
                protectedState
                    ? Color.FromArgb(57, 206, 136)
                    : Color.FromArgb(239, 75, 79),
                protectedState
                    ? "IP LEAK CHECK: NO LEAK SIGNALS"
                    : "IP LEAK CHECK: PAUSED",
                protectedState
                    ? Color.FromArgb(57, 206, 136)
                    : Color.FromArgb(239, 75, 79));
        }

        private void RefreshTelemetryLabel()
        {
            if (previewState != null) return;
            if (monitoringPausedForAction || IsActionRunning) return;
            if (!monitoringEnabled)
            {
                SetTelemetryDisplay(
                    "MONITOR OFF | CLICK LIVE MONITOR TO START",
                    Color.FromArgb(132, 139, 151));
                SetLeakDisplay(
                    "ROUTE CHECK OFF",
                    Color.FromArgb(132, 139, 151),
                    "IP LEAK CHECK OFF",
                    Color.FromArgb(132, 139, 151));
                return;
            }

            WidgetState state;
            DateTime stateObservedUtc;
            bool connectionVerified;
            DateTime connectionObservedUtc;
            bool trafficReady;
            double downloadMbps;
            double uploadMbps;
            bool pingAvailable;
            bool pingSucceeded;
            long pingMilliseconds;
            DateTime pingObservedUtc;
            LeakMonitorSnapshot leakSnapshot;
            lock (monitoringSync)
            {
                state = monitoredState;
                stateObservedUtc = monitoredStateObservedUtc;
                connectionVerified = monitoredConnectionVerified;
                connectionObservedUtc = monitoredConnectionObservedUtc;
                trafficReady = monitoredTrafficReady;
                downloadMbps = monitoredDownloadMbps;
                uploadMbps = monitoredUploadMbps;
                pingAvailable = monitoredPingAvailable;
                pingSucceeded = monitoredPingSucceeded;
                pingMilliseconds = monitoredPingMilliseconds;
                pingObservedUtc = monitoredPingObservedUtc;
                leakSnapshot = leakMonitorSnapshot;
            }

            DateTime now = DateTime.UtcNow;
            bool stateFresh = now - stateObservedUtc <= ProtectionFreshnessWindow;
            bool connectionFresh = connectionVerified &&
                now - connectionObservedUtc <= ConnectionFreshnessWindow;
            bool protectedStatusStale = IsFullyProtected(state) && !connectionFresh;
            if (!stateFresh || state == null || protectedStatusStale)
            {
                ApplyControlState(null);
                bool firstObservationPending = state == null || stateObservedUtc == DateTime.MinValue;
                ApplyStatus(
                    firstObservationPending
                        ? Color.FromArgb(84, 150, 235)
                        : Color.FromArgb(239, 75, 79),
                    firstObservationPending ? "CHECKING STATUS" : "STATUS CHECK DELAYED",
                    firstObservationPending
                        ? "Reading VPN and kill-switch protection..."
                        : "Live protection status is stale. Click REFRESH.",
                    firstObservationPending ? "Checking status" : "Status check delayed");
            }
            else
            {
                bool stateUnavailable = state.ConnectionAmbiguous || !string.IsNullOrEmpty(state.Error);
                ApplyControlState(stateUnavailable ? null : state);
                bool tunnelIdentityUnavailable = string.IsNullOrEmpty(state.Error) &&
                    !state.ConnectionAmbiguous && state.Connected && state.KillSwitchActive &&
                    !state.KillSwitchIncomplete && !state.FirewallProtectionOff &&
                    state.TunnelInterfaceIndex == 0;
                bool exposureSignal = leakSnapshot != null &&
                    leakSnapshot.State == LeakCheckState.ExposureDetected;
                if (exposureSignal)
                {
                    ApplyStatus(
                        Color.FromArgb(239, 75, 79),
                        "EXPOSURE SIGNAL DETECTED",
                        "The live route or IP check needs attention.",
                        "Exposure signal detected");
                }
                else if (tunnelIdentityUnavailable)
                {
                    ApplyStatus(
                        Color.FromArgb(244, 178, 65),
                        "LIVE VERIFY UNAVAILABLE",
                        "VPN is connected, but its tunnel route could not be verified.",
                        "Live verification unavailable");
                }
                else
                {
                    ApplyDisplayState(
                        state.ConnectionAmbiguous
                            ? WidgetDisplayState.Unavailable
                            : GetDisplayState(state),
                        state);
                }
            }
            if (!stateFresh || state == null || !IsFullyProtected(state) || !connectionFresh)
            {
                string reason;
                if (!stateFresh || state == null)
                    reason = state == null ? "CHECKING" : "STATUS STALE";
                else if (!string.IsNullOrEmpty(state.Error))
                    reason = "STATUS UNAVAILABLE";
                else if (state.ConnectionAmbiguous)
                    reason = "RAS AMBIGUOUS";
                else if (!state.Connected)
                    reason = "VPN OFF";
                else if (state.KillSwitchActive && !state.KillSwitchIncomplete &&
                    !state.FirewallProtectionOff && state.TunnelInterfaceIndex == 0)
                    reason = "TUNNEL ID UNAVAILABLE";
                else if (!IsFullyProtected(state))
                    reason = "VPN NOT PROTECTED";
                else
                    reason = "VERIFYING VPN";
                SetTelemetryDisplay(
                    reason + " | LATENCY OFF | D -- / U -- Mbps",
                    Color.FromArgb(239, 75, 79));
                RefreshLeakDisplay(leakSnapshot, false);
                return;
            }

            string traffic = trafficReady
                ? "D " + FormatMegabitsPerSecond(downloadMbps) + " / U " +
                    FormatMegabitsPerSecond(uploadMbps) + " Mbps"
                : "D -- / U -- Mbps";
            bool pingFresh = pingAvailable && now - pingObservedUtc <= PingFreshnessWindow;
            if (leakSnapshot != null && leakSnapshot.State == LeakCheckState.ExposureDetected)
            {
                string exposurePing = pingFresh && pingSucceeded
                    ? string.Format("LAT {0} ms", pingMilliseconds)
                    : pingFresh ? "LAT TIMEOUT" : "LAT --";
                SetTelemetryDisplay(
                    "EXPOSURE | " + exposurePing + " | " + traffic,
                    Color.FromArgb(239, 75, 79));
                RefreshLeakDisplay(leakSnapshot, true);
                return;
            }
            if (!pingFresh || !pingSucceeded)
            {
                string pingText = pingFresh ? "LATENCY TIMEOUT" : "LATENCY --";
                SetTelemetryDisplay(
                    "PROTECTED | " + pingText + " | " + traffic,
                    Color.FromArgb(244, 178, 65));
                RefreshLeakDisplay(leakSnapshot, true);
                return;
            }

            Color telemetryColor = pingMilliseconds <= 80
                ? Color.FromArgb(57, 206, 136)
                : pingMilliseconds <= 160
                    ? Color.FromArgb(244, 196, 75)
                    : pingMilliseconds <= 300
                        ? Color.FromArgb(244, 178, 65)
                        : Color.FromArgb(239, 75, 79);
            SetTelemetryDisplay(
                string.Format("PROTECTED | LATENCY {0} ms | {1}", pingMilliseconds, traffic),
                telemetryColor);
            RefreshLeakDisplay(leakSnapshot, true);
        }

        private static string FormatMegabitsPerSecond(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value) || value < 0) return "--";
            if (value >= 9999.5) return "9999+";
            return value >= 1000
                ? value.ToString("0.0", CultureInfo.InvariantCulture)
                : value.ToString("0.00", CultureInfo.InvariantCulture);
        }

        private void RefreshLeakDisplay(LeakMonitorSnapshot snapshot, bool fullyProtected)
        {
            if (!fullyProtected || snapshot == null ||
                snapshot.State == LeakCheckState.WaitingForProtection)
            {
                SetLeakDisplay(
                    "ROUTE CHECK: FULL PROTECTION REQUIRED",
                    Color.FromArgb(239, 75, 79),
                    "IP LEAK CHECK: PAUSED",
                    Color.FromArgb(239, 75, 79));
                return;
            }

            switch (snapshot.State)
            {
                case LeakCheckState.Checking:
                    SetLeakDisplay(
                        "ROUTE: CHECKING | IPv4: CHECKING | IPv6: CHECKING",
                        Color.FromArgb(84, 150, 235),
                        "IP LEAK CHECK: CHECKING",
                        Color.FromArgb(84, 150, 235));
                    return;
                case LeakCheckState.NoLeakSignals:
                    SetLeakDisplay(
                        "ROUTE: VPN TUNNEL | IPv4: REACHABLE | IPv6: NO RESPONSE",
                        Color.FromArgb(57, 206, 136),
                        "IP LEAK CHECK: NO LEAK SIGNALS",
                        Color.FromArgb(57, 206, 136));
                    return;
                case LeakCheckState.ExposureDetected:
                    string route = snapshot.RouteState == ManagedRouteState.BypassRoute
                        ? "BYPASS SIGNAL"
                        : snapshot.RouteState == ManagedRouteState.ViaManagedTunnel
                            ? "VPN TUNNEL"
                            : "UNAVAILABLE";
                    string ipv6 = snapshot.Ipv6ResponseReceived
                        ? "EXPOSED"
                        : "NO RESPONSE";
                    SetLeakDisplay(
                        "ROUTE: " + route + " | IPv4: " +
                            (snapshot.Ipv4ResponseReceived ? "RESPONDED" : "NO RESPONSE") +
                            " | IPv6: " + ipv6,
                        Color.FromArgb(239, 75, 79),
                        "IP LEAK CHECK: EXPOSURE SIGNAL DETECTED",
                        Color.FromArgb(239, 75, 79));
                    return;
                case LeakCheckState.CheckIncomplete:
                    SetLeakDisplay(
                        "ROUTE: INCOMPLETE | IPv4: " + GetProbeStatusText(snapshot.Ipv4Status) +
                            " | IPv6: " + GetProbeStatusText(snapshot.Ipv6Status),
                        Color.FromArgb(244, 178, 65),
                        "IP LEAK CHECK: INCOMPLETE - RETRYING",
                        Color.FromArgb(244, 178, 65));
                    return;
                default:
                    SetLeakDisplay(
                        "ROUTE CHECK OFF",
                        Color.FromArgb(132, 139, 151),
                        "IP LEAK CHECK OFF",
                        Color.FromArgb(132, 139, 151));
                    return;
            }
        }

        private static string GetProbeStatusText(PublicAddressProbeStatus status)
        {
            switch (status)
            {
                case PublicAddressProbeStatus.Success: return "REACHABLE";
                case PublicAddressProbeStatus.Timeout: return "TIMEOUT";
                case PublicAddressProbeStatus.Cancelled: return "CANCELLED";
                case PublicAddressProbeStatus.InvalidResponse: return "INVALID";
                case PublicAddressProbeStatus.Unavailable: return "N/A";
                default: return "NOT RUN";
            }
        }

        /// <summary>
        /// Avoids repainting the transparent telemetry label and themed background when its visual
        /// value did not change.
        /// </summary>
        private void SetTelemetryDisplay(string text, Color color)
        {
            if (!string.Equals(telemetryLabel.Text, text, StringComparison.Ordinal))
                telemetryLabel.Text = text;
            if (telemetryLabel.ForeColor.ToArgb() != color.ToArgb())
                telemetryLabel.ForeColor = color;
        }

        private void SetLeakDisplay(
            string routeText,
            Color routeColor,
            string leakText,
            Color leakColor)
        {
            if (!string.Equals(routeLabel.Text, routeText, StringComparison.Ordinal))
                routeLabel.Text = routeText;
            if (routeLabel.ForeColor.ToArgb() != routeColor.ToArgb())
                routeLabel.ForeColor = routeColor;
            if (!string.Equals(leakLabel.Text, leakText, StringComparison.Ordinal))
                leakLabel.Text = leakText;
            if (leakLabel.ForeColor.ToArgb() != leakColor.ToArgb())
                leakLabel.ForeColor = leakColor;
        }

        private static WidgetDisplayState GetDisplayState(WidgetState state)
        {
            if (state == null || !string.IsNullOrEmpty(state.Error))
                return WidgetDisplayState.Unavailable;
            if (state.FirewallProtectionOff)
                return WidgetDisplayState.FirewallProtectionOff;
            if (state.KillSwitchIncomplete)
                return WidgetDisplayState.ProtectionIncomplete;
            if (state.Connected && state.KillSwitchActive)
                return WidgetDisplayState.Protected;
            if (state.Connected)
                return WidgetDisplayState.ConnectedWithoutProtection;
            if (state.KillSwitchActive)
                return WidgetDisplayState.InternetBlocked;
            return WidgetDisplayState.Disconnected;
        }

        /// <summary>
        /// The eye is shut only when nothing can observe this machine's traffic.
        /// Wait screens stay open: unproven is never treated as hidden.
        /// </summary>
        private static EyeVerdict GetEyeVerdict(WidgetDisplayState displayState)
        {
            switch (displayState)
            {
                case WidgetDisplayState.Protected:
                case WidgetDisplayState.InternetBlocked:
                    return EyeVerdict.Hidden;
                case WidgetDisplayState.Disconnected:
                case WidgetDisplayState.Connecting:
                case WidgetDisplayState.ConnectingOnly:
                case WidgetDisplayState.ArmingOnly:
                case WidgetDisplayState.PreparingSignIn:
                case WidgetDisplayState.Disconnecting:
                case WidgetDisplayState.DisconnectingOnly:
                case WidgetDisplayState.UnlockingOnly:
                case WidgetDisplayState.ConnectedWithoutProtection:
                case WidgetDisplayState.ProtectionIncomplete:
                case WidgetDisplayState.FirewallProtectionOff:
                    return EyeVerdict.Watched;
                default:
                    return EyeVerdict.Unknown;
            }
        }

        private void ApplyDisplayState(WidgetDisplayState displayState, WidgetState state)
        {
            if (eyeIndicator != null) eyeIndicator.Verdict = GetEyeVerdict(displayState);

            switch (displayState)
            {
                case WidgetDisplayState.Connecting:
                    ApplyStatus(Color.FromArgb(84, 150, 235), "CONNECTING AND ARMING",
                        "Waiting for Windows and the VPN...", "Connecting and arming");
                    return;
                case WidgetDisplayState.ConnectingOnly:
                    ApplyStatus(Color.FromArgb(84, 150, 235), "CONNECTING VPN ONLY",
                        "Kill-switch state is not being changed...", "Connecting VPN only");
                    return;
                case WidgetDisplayState.ArmingOnly:
                    ApplyStatus(Color.FromArgb(84, 150, 235), "ARMING KILL SWITCH ONLY",
                        "VPN connection state is not being changed...", "Arming kill switch only");
                    return;
                case WidgetDisplayState.PreparingSignIn:
                    ApplyStatus(Color.FromArgb(84, 150, 235), "ARMING PROTECTED SIGN-IN",
                        "Blocking normal internet before sign-in...", "Arming protected sign-in");
                    return;
                case WidgetDisplayState.Disconnecting:
                    ApplyStatus(Color.FromArgb(84, 150, 235), "DISCONNECTING AND UNLOCKING",
                        "Restoring normal internet...", "Disconnecting and unlocking");
                    return;
                case WidgetDisplayState.DisconnectingOnly:
                    ApplyStatus(Color.FromArgb(84, 150, 235), "DISCONNECTING VPN ONLY",
                        "Kill-switch state is not being changed...", "Disconnecting VPN only");
                    return;
                case WidgetDisplayState.UnlockingOnly:
                    ApplyStatus(Color.FromArgb(84, 150, 235), "REMOVING KILL SWITCH ONLY",
                        "VPN connection state is not being changed...", "Removing kill switch only");
                    return;
                case WidgetDisplayState.Protected:
                    ApplyStatus(Color.FromArgb(57, 206, 136), "CONNECTED AND PROTECTED",
                        "Swiss Army VPN is active. The kill switch is armed.", "Connected and protected");
                    return;
                case WidgetDisplayState.ConnectedWithoutProtection:
                    ApplyStatus(Color.FromArgb(244, 178, 65), "CONNECTED, NOT PROTECTED",
                        "The VPN is active without kill-switch protection.", "Connected, not protected");
                    return;
                case WidgetDisplayState.InternetBlocked:
                    ApplyStatus(Color.FromArgb(239, 75, 79), "VPN DOWN - INTERNET BLOCKED",
                        "The kill switch is active. Use DISCONNECT + UNLOCK.", "VPN down - internet blocked");
                    return;
                case WidgetDisplayState.ProtectionIncomplete:
                    ApplyStatus(Color.FromArgb(239, 75, 79), "KILL SWITCH SETUP INCOMPLETE",
                        "Use DISCONNECT + UNLOCK, then rebuild protection.", "Setup incomplete");
                    return;
                case WidgetDisplayState.FirewallProtectionOff:
                    string firewallDetail = state != null && state.ManagedRulesPresent
                        ? "Firewall is off; saved kill-switch rules are inactive."
                        : "Windows Firewall is off. The kill switch cannot arm.";
                    ApplyStatus(Color.FromArgb(239, 75, 79), "FIREWALL PROTECTION OFF",
                        firewallDetail, "Firewall protection off");
                    return;
                default:
                    ApplyStatus(Color.FromArgb(239, 75, 79), "STATUS UNAVAILABLE",
                        "Protection status unavailable. Click REFRESH.", "Status unavailable");
                    return;
                case WidgetDisplayState.Disconnected:
                    ApplyStatus(Color.FromArgb(132, 139, 151), "DISCONNECTED",
                        "The VPN is off. Normal internet is available.", "Disconnected");
                    return;
            }
        }

        private void ApplyStatus(Color color, string status, string detail, string trayStatus)
        {
            statusPrefix.ForeColor = color;
            statusLabel.Text = status;
            statusLabel.ForeColor = Color.WhiteSmoke;
            detailLabel.Text = detail;
            lastTrayStatus = trayStatus;
            UpdateTrayToolTip();
        }

        /// <summary>
        /// Keeps the tray hover text useful while staying under the legacy Windows notification-icon
        /// text limit. The monitor state is included because it controls every live network probe.
        /// </summary>
        private void UpdateTrayToolTip()
        {
            string tip = "Swiss Army VPN | MON: " + (monitoringEnabled ? "ON" : "OFF") +
                " | " + lastTrayStatus;
            trayIcon.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
        }
    }
}
