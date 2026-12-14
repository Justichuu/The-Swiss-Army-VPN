using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Threading;
using System.Windows.Forms;

namespace SwissArmyVpn
{
    internal sealed partial class VpnForm
    {
        private WidgetState ReadState()
        {
            if (previewState != null) return previewState;
            List<RasConnection> connections = RasManager.GetConnections();
            RasConnection[] matches = connections
                .Where(c => string.Equals(c.Name, AppConfig.VpnName, StringComparison.OrdinalIgnoreCase))
                .ToArray();
            bool connected = matches.Any(c => RasManager.IsConnectionEstablished(c.Handle));
            bool ambiguous = matches.Length > 1 || connections.Any(c =>
                !string.Equals(c.Name, AppConfig.VpnName, StringComparison.OrdinalIgnoreCase));
            IntPtr connectionHandle = matches.Length == 1 ? matches[0].Handle : IntPtr.Zero;
            uint tunnelInterfaceIndex = matches.Length == 1 && connected
                ? RasManager.GetConnectionInterfaceIndex(matches[0].Handle)
                : 0;

            try
            {
                FirewallRuleState firewall = FirewallManager.GetRuleState();
                WidgetState state = new WidgetState
                {
                    Connected = connected,
                    ConnectionAmbiguous = ambiguous,
                    ConnectionHandle = connectionHandle,
                    TunnelInterfaceIndex = tunnelInterfaceIndex,
                    ManagedRulesPresent = firewall.Found > 0,
                    KillSwitchActive = firewall.Valid == AppConfig.RuleNames.Length,
                    KillSwitchIncomplete = firewall.Found > 0 &&
                        firewall.Valid != AppConfig.RuleNames.Length
                };
                if (state.Connected && !state.ConnectionAmbiguous && state.KillSwitchActive)
                {
                    try { NetworkSafety.AssertSupportedEgress(); }
                    catch (Exception ex)
                    {
                        state.Error = "Protection topology could not be verified. " + ex.Message;
                    }
                }
                return state;
            }
            catch (FirewallProtectionException)
            {
                FirewallRuleState stored = FirewallManager.GetStoredRuleState();
                return new WidgetState
                {
                    Connected = connected,
                    ConnectionAmbiguous = ambiguous,
                    ConnectionHandle = connectionHandle,
                    TunnelInterfaceIndex = tunnelInterfaceIndex,
                    FirewallProtectionOff = true,
                    ManagedRulesPresent = stored.Found > 0,
                    KillSwitchIncomplete = stored.Found > 0
                };
            }
        }

        private void UpdateStatus()
        {
            if (IsActionRunning) return;
            UpdateCurrentServerLabel();
            if (previewState == null)
            {
                if (monitoringEnabled)
                {
                    QueueMonitoringCycle(true);
                    RefreshTelemetryLabel();
                    return;
                }

                try
                {
                    WidgetState state = ReadState();
                    ResetActionLabels();
                    bool unavailable = !string.IsNullOrEmpty(state.Error);
                    ApplyControlState(unavailable ? null : state);
                    ApplyDisplayState(
                        state.ConnectionAmbiguous ? WidgetDisplayState.Unavailable : GetDisplayState(state),
                        state);
                }
                catch
                {
                    ResetActionLabels();
                    ApplyControlState(null);
                    ApplyDisplayState(WidgetDisplayState.Unavailable, null);
                }
                SetTelemetryDisplay(
                    "MONITOR OFF | CLICK LIVE MONITOR TO START",
                    Color.FromArgb(132, 139, 151));
                return;
            }

            try
            {
                WidgetState state = ReadState();
                ResetActionLabels();
                bool unavailable = !string.IsNullOrEmpty(state.Error);
                ApplyControlState(unavailable ? null : state);
                ApplyDisplayState(state.PreviewDisplayState ?? GetDisplayState(state), state);
                ApplyPreviewTelemetry(state);
            }
            catch
            {
                ResetActionLabels();
                ApplyControlState(null);
                ApplyDisplayState(WidgetDisplayState.Unavailable, null);
                ApplyPreviewTelemetry(null);
            }
        }

        /// <summary>
        /// Refreshes the read-only active-server indicator without replacing a pending hostname
        /// that the user is editing in the selector.
        /// </summary>
        private void UpdateCurrentServerLabel()
        {
            currentServerLabel.Text = "CURRENT: " + AppConfig.ServerHost;
        }

        /// <summary>
        /// Starts or stops every periodic traffic, latency, route, and public-IP probe. Manual status
        /// refresh remains available while monitoring is off.
        /// </summary>
        private void SetMonitoringEnabled(bool enabled)
        {
            if (previewState != null || monitoringStopped) return;
            if (enabled && IsActionRunning) return;
            Interlocked.Increment(ref monitoringEpoch);
            monitoringEnabled = enabled;
            UpdateTrayToolTip();
            if (enabled)
            {
                lock (monitoringSync)
                {
                    leakMonitorSnapshot = LeakMonitorSnapshot.Create(LeakCheckState.WaitingForProtection);
                    nextLeakProbeAllowedUtc = DateTime.MinValue;
                }
                UpdateMonitoringTimerInterval();
                timer.Start();
                Interlocked.Exchange(ref forceStateRefreshRequested, 1);
                QueueMonitoringCycle(true);
                RefreshTelemetryLabel();
                return;
            }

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
                leakMonitorSnapshot = LeakMonitorSnapshot.Create(LeakCheckState.Disabled);
                nextLeakProbeAllowedUtc = DateTime.MinValue;
            }
            CancelLeakProbe();
            SetTelemetryDisplay(
                "MONITOR OFF | CLICK LIVE MONITOR TO START",
                Color.FromArgb(132, 139, 151));
            SetLeakDisplay(
                "ROUTE CHECK OFF",
                Color.FromArgb(132, 139, 151),
                "IP LEAK CHECK OFF",
                Color.FromArgb(132, 139, 151));
            UpdateStatus();
        }

        /// <summary>
        /// Restarts monitoring after a serialized VPN action and forces the cached protection state
        /// to be replaced before another protected result is displayed.
        /// </summary>
        private void ResumeMonitoringAfterAction()
        {
            if (monitoringStopped) return;
            monitoringPausedForAction = false;
            if (!monitoringEnabled) return;
            lock (monitoringSync)
            {
                nextLeakProbeAllowedUtc = DateTime.MinValue;
                leakMonitorSnapshot = LeakMonitorSnapshot.Create(LeakCheckState.WaitingForProtection);
            }
            UpdateMonitoringTimerInterval();
            Interlocked.Exchange(ref forceStateRefreshRequested, 1);
            timer.Start();
            QueueMonitoringCycle(true);
        }

        /// <summary>
        /// Samples quickly while the telemetry is visible and backs off while the window is hidden in
        /// the system tray, where sub-second traffic updates cannot be seen.
        /// </summary>
        private void UpdateMonitoringTimerInterval()
        {
            timer.Interval = Visible && WindowState != FormWindowState.Minimized
                ? VisibleMonitoringIntervalMilliseconds
                : BackgroundMonitoringIntervalMilliseconds;
        }

        /// <summary>
        /// Queues one serialized monitoring pass. Firewall and topology checks are cached for five
        /// seconds, while inexpensive exact-handle RAS counters run once a second when visible and
        /// once every five seconds in the system tray.
        /// </summary>
        private void QueueMonitoringCycle(bool forceStateRefresh)
        {
            if (previewState != null || !monitoringEnabled || monitoringStopped || monitoringPausedForAction ||
                IsDisposed || Disposing) return;
            if (forceStateRefresh) Interlocked.Exchange(ref forceStateRefreshRequested, 1);
            if (Interlocked.CompareExchange(ref monitoringWorkerActive, 1, 0) != 0) return;
            long expectedEpoch = Interlocked.Read(ref monitoringEpoch);

            ThreadPool.QueueUserWorkItem(delegate
            {
                bool stateRefreshed = false;
                try
                {
                    stateRefreshed = CollectMonitoringSample(expectedEpoch);
                }
                catch
                {
                    stateRefreshed = CacheUnavailableMonitoringState(expectedEpoch);
                }
                finally
                {
                    Interlocked.Exchange(ref monitoringWorkerActive, 0);
                }
                PostMonitoringUpdate(stateRefreshed, expectedEpoch);
            });
        }

        private bool IsMonitoringCycleCurrent(long expectedEpoch)
        {
            return monitoringEnabled && !monitoringStopped && !monitoringPausedForAction &&
                Interlocked.Read(ref monitoringEpoch) == expectedEpoch;
        }

        private bool CollectMonitoringSample(long expectedEpoch)
        {
            if (!IsMonitoringCycleCurrent(expectedEpoch)) return false;
            DateTime now = DateTime.UtcNow;
            bool force = Interlocked.Exchange(ref forceStateRefreshRequested, 0) != 0;
            if (!IsMonitoringCycleCurrent(expectedEpoch))
            {
                if (force) Interlocked.Exchange(ref forceStateRefreshRequested, 1);
                return false;
            }
            bool refreshState;
            lock (monitoringSync)
            {
                if (!IsMonitoringCycleCurrent(expectedEpoch))
                {
                    if (force) Interlocked.Exchange(ref forceStateRefreshRequested, 1);
                    return false;
                }
                refreshState = force || monitoredState == null || now >= nextStateRefreshUtc;
                if (refreshState) nextStateRefreshUtc = now.Add(ProtectionRefreshInterval);
            }

            if (refreshState)
            {
                WidgetState observed;
                try { observed = ReadState(); }
                catch
                {
                    observed = new WidgetState
                    {
                        Error = "Windows could not verify VPN and firewall protection."
                    };
                }
                if (!IsMonitoringCycleCurrent(expectedEpoch) ||
                    !CacheObservedState(observed, DateTime.UtcNow, expectedEpoch))
                    return false;
            }

            WidgetState state;
            DateTime stateObservedUtc;
            lock (monitoringSync)
            {
                if (!IsMonitoringCycleCurrent(expectedEpoch)) return false;
                state = monitoredState;
                stateObservedUtc = monitoredStateObservedUtc;
            }

            if (state == null || !state.Connected || state.ConnectionHandle == IntPtr.Zero ||
                DateTime.UtcNow - stateObservedUtc > ProtectionFreshnessWindow)
            {
                if (IsMonitoringCycleCurrent(expectedEpoch)) InvalidateConnectionVerification();
                return refreshState;
            }

            try
            {
                if (!IsMonitoringCycleCurrent(expectedEpoch)) return refreshState;
                if (!RasManager.IsConnectionEstablished(state.ConnectionHandle))
                    throw new InvalidOperationException("The VPN tunnel is not fully connected.");
                RasConnectionStatistics statistics = RasManager.ReadConnectionStatistics(state.ConnectionHandle);
                if (!CacheTrafficSample(state.ConnectionHandle, statistics, expectedEpoch))
                    return refreshState;
                if (!IsMonitoringCycleCurrent(expectedEpoch)) return refreshState;
                QueuePingIfEligible();
                QueueLeakProbeIfEligible();
            }
            catch
            {
                if (IsMonitoringCycleCurrent(expectedEpoch))
                {
                    InvalidateConnectionVerification();
                    Interlocked.Exchange(ref forceStateRefreshRequested, 1);
                }
            }
            return refreshState;
        }

        private bool CacheObservedState(WidgetState state, DateTime observedUtc, long expectedEpoch)
        {
            bool connectionChanged;
            lock (monitoringSync)
            {
                if (!IsMonitoringCycleCurrent(expectedEpoch)) return false;
                bool oldProtected = IsFullyProtected(monitoredState);
                IntPtr oldHandle = monitoredState == null ? IntPtr.Zero : monitoredState.ConnectionHandle;
                uint oldInterfaceIndex = monitoredState == null ? 0 : monitoredState.TunnelInterfaceIndex;
                bool newProtected = IsFullyProtected(state);
                connectionChanged = oldProtected != newProtected || oldHandle != state.ConnectionHandle ||
                    oldInterfaceIndex != state.TunnelInterfaceIndex;
                if (connectionChanged)
                {
                    protectionGeneration++;
                    nextLeakProbeAllowedUtc = DateTime.MinValue;
                    leakMonitorSnapshot = LeakMonitorSnapshot.Create(
                        newProtected ? LeakCheckState.Checking : LeakCheckState.WaitingForProtection);
                }

                monitoredState = state;
                monitoredStateObservedUtc = observedUtc;
                if (!newProtected)
                {
                    monitoredPingAvailable = false;
                    monitoredPingSucceeded = false;
                }
                if (oldHandle != state.ConnectionHandle || !state.Connected)
                {
                    previousTrafficSample = null;
                    monitoredTrafficReady = false;
                    monitoredConnectionVerified = false;
                    monitoredConnectionObservedUtc = DateTime.MinValue;
                }
            }
            if (connectionChanged) CancelLeakProbe();
            return true;
        }

        private bool CacheUnavailableMonitoringState(long expectedEpoch)
        {
            return CacheObservedState(
                new WidgetState { Error = "Windows could not verify VPN and firewall protection." },
                DateTime.UtcNow,
                expectedEpoch);
        }

        /// <summary>
        /// Converts modular 32-bit RAS byte-counter deltas into decimal megabits per second. A new
        /// handle or reduced connection duration is treated as a reset and requires a warm-up sample.
        /// </summary>
        private bool CacheTrafficSample(
            IntPtr handle,
            RasConnectionStatistics statistics,
            long expectedEpoch)
        {
            long timestamp = Stopwatch.GetTimestamp();
            TrafficCounterSample current = new TrafficCounterSample
            {
                ConnectionHandle = handle,
                BytesSent = statistics.BytesSent,
                BytesReceived = statistics.BytesReceived,
                ConnectDurationMilliseconds = statistics.ConnectDurationMilliseconds,
                Timestamp = timestamp
            };

            lock (monitoringSync)
            {
                if (!IsMonitoringCycleCurrent(expectedEpoch)) return false;
                TrafficCounterSample previous = previousTrafficSample;
                monitoredTrafficReady = false;
                if (previous != null && previous.ConnectionHandle == handle &&
                    statistics.ConnectDurationMilliseconds >= previous.ConnectDurationMilliseconds)
                {
                    double seconds = (timestamp - previous.Timestamp) / (double)Stopwatch.Frequency;
                    if (seconds >= 0.05 && seconds <= 10.0)
                    {
                        uint receivedDelta = unchecked(statistics.BytesReceived - previous.BytesReceived);
                        uint sentDelta = unchecked(statistics.BytesSent - previous.BytesSent);
                        monitoredDownloadMbps = receivedDelta * 8.0 / seconds / 1000000.0;
                        monitoredUploadMbps = sentDelta * 8.0 / seconds / 1000000.0;
                        monitoredTrafficReady = true;
                    }
                }

                previousTrafficSample = current;
                monitoredConnectionVerified = true;
                monitoredConnectionObservedUtc = DateTime.UtcNow;
            }
            return true;
        }

        private void InvalidateConnectionVerification()
        {
            bool connectionWasVerified;
            lock (monitoringSync)
            {
                connectionWasVerified = monitoredConnectionVerified;
                if (connectionWasVerified)
                {
                    protectionGeneration++;
                    nextLeakProbeAllowedUtc = DateTime.MinValue;
                    leakMonitorSnapshot = LeakMonitorSnapshot.Create(LeakCheckState.WaitingForProtection);
                }
                monitoredConnectionVerified = false;
                monitoredConnectionObservedUtc = DateTime.MinValue;
                monitoredTrafficReady = false;
                previousTrafficSample = null;
                monitoredPingAvailable = false;
                monitoredPingSucceeded = false;
            }
            if (connectionWasVerified) CancelLeakProbe();
        }

        /// <summary>
        /// Starts at most one ICMP request every five seconds, only after fresh VPN, firewall, topology, and
        /// exact-handle checks all pass. A generation and handle guard discards late replies.
        /// </summary>
        private void QueuePingIfEligible()
        {
            if (!monitoringEnabled || monitoringPausedForAction) return;
            DateTime now = DateTime.UtcNow;
            long generation;
            IntPtr handle;
            uint tunnelInterfaceIndex;
            lock (monitoringSync)
            {
                if (!IsFullyProtected(monitoredState) || !monitoredConnectionVerified ||
                    now - monitoredStateObservedUtc > ProtectionFreshnessWindow ||
                    now - monitoredConnectionObservedUtc > ConnectionFreshnessWindow ||
                    now < nextPingAllowedUtc)
                    return;
                if (Interlocked.CompareExchange(ref pingWorkerActive, 1, 0) != 0) return;
                nextPingAllowedUtc = now.Add(PingInterval);
                generation = protectionGeneration;
                handle = monitoredState.ConnectionHandle;
                tunnelInterfaceIndex = monitoredState.TunnelInterfaceIndex;
            }

            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    bool succeeded = false;
                    long milliseconds = 0;
                    try
                    {
                        using (Ping ping = new Ping())
                        {
                            PingReply reply = ping.Send(IPAddress.Parse("1.1.1.1"), 750);
                            succeeded = reply != null && reply.Status == IPStatus.Success;
                            if (succeeded) milliseconds = reply.RoundtripTime;
                        }
                    }
                    catch { }

                    bool sameConnectionStillEstablished = false;
                    try
                    {
                        List<RasConnection> currentConnections = RasManager.GetConnections();
                        RasConnection[] currentMatches = currentConnections
                            .Where(c => string.Equals(
                                c.Name,
                                AppConfig.VpnName,
                                StringComparison.OrdinalIgnoreCase))
                            .ToArray();
                        sameConnectionStillEstablished = currentConnections.Count == 1 &&
                            currentMatches.Length == 1 &&
                            currentMatches[0].Handle == handle &&
                            RasManager.GetConnectionInterfaceIndex(handle) == tunnelInterfaceIndex &&
                            RasManager.IsConnectionEstablished(handle);
                    }
                    catch { }

                    bool protectionStillValid = false;
                    if (sameConnectionStillEstablished)
                    {
                        try
                        {
                            FirewallRuleState currentRules = FirewallManager.GetRuleState();
                            NetworkSafety.AssertSupportedEgress();
                            protectionStillValid = currentRules.Valid == AppConfig.RuleNames.Length;
                        }
                        catch { }
                    }

                    bool forceRefreshAfterProbe = false;
                    lock (monitoringSync)
                    {
                        if (monitoringEnabled && sameConnectionStillEstablished && protectionStillValid &&
                            generation == protectionGeneration && IsFullyProtected(monitoredState) &&
                            monitoredState.ConnectionHandle == handle &&
                            monitoredState.TunnelInterfaceIndex == tunnelInterfaceIndex && monitoredConnectionVerified)
                        {
                            monitoredPingAvailable = true;
                            monitoredPingSucceeded = succeeded;
                            monitoredPingMilliseconds = milliseconds;
                            monitoredPingObservedUtc = DateTime.UtcNow;
                        }
                        else if (monitoringEnabled && generation == protectionGeneration && monitoredState != null &&
                            monitoredState.ConnectionHandle == handle &&
                            monitoredState.TunnelInterfaceIndex == tunnelInterfaceIndex)
                        {
                            protectionGeneration++;
                            monitoredConnectionVerified = false;
                            monitoredConnectionObservedUtc = DateTime.MinValue;
                            monitoredTrafficReady = false;
                            previousTrafficSample = null;
                            monitoredPingAvailable = false;
                            monitoredPingSucceeded = false;
                            forceRefreshAfterProbe = true;
                        }
                    }
                    if (forceRefreshAfterProbe)
                        Interlocked.Exchange(ref forceStateRefreshRequested, 1);
                }
                finally
                {
                    Interlocked.Exchange(ref pingWorkerActive, 0);
                    PostMonitoringUpdate(false);
                }
            });
        }

        /// <summary>
        /// Starts at most one low-frequency public-IP sweep after the exact RAS handle and its
        /// tunnel interface index have both been freshly verified. Late results are rejected by
        /// generation, handle, interface, firewall, topology, and connection checks.
        /// </summary>
        private void QueueLeakProbeIfEligible()
        {
            if (!monitoringEnabled || monitoringStopped || monitoringPausedForAction) return;
            DateTime now = DateTime.UtcNow;
            long generation;
            IntPtr handle;
            uint tunnelInterfaceIndex;
            CancellationTokenSource cancellation;

            lock (monitoringSync)
            {
                if (!IsFullyProtected(monitoredState) || !monitoredConnectionVerified ||
                    now - monitoredStateObservedUtc > ProtectionFreshnessWindow ||
                    now - monitoredConnectionObservedUtc > ConnectionFreshnessWindow)
                {
                    if (Interlocked.CompareExchange(ref leakProbeWorkerActive, 0, 0) == 0)
                        leakMonitorSnapshot = LeakMonitorSnapshot.Create(LeakCheckState.WaitingForProtection);
                    return;
                }
                if (now < nextLeakProbeAllowedUtc) return;
                if (Interlocked.CompareExchange(ref leakProbeWorkerActive, 1, 0) != 0) return;

                generation = protectionGeneration;
                handle = monitoredState.ConnectionHandle;
                tunnelInterfaceIndex = monitoredState.TunnelInterfaceIndex;
                nextLeakProbeAllowedUtc = now.Add(LeakProbeInterval);
                leakMonitorSnapshot = LeakMonitorSnapshot.Create(LeakCheckState.Checking);
                cancellation = new CancellationTokenSource();
                leakProbeCancellation = cancellation;
            }

            PostMonitoringUpdate(false);
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    LeakProbeSweepResult sweep = PublicIpLeakProbe.Run(
                        tunnelInterfaceIndex,
                        cancellation.Token);
                    if (cancellation.IsCancellationRequested) return;

                    bool contextStillValid = IsLeakProbeContextStillValid(handle, tunnelInterfaceIndex);
                    lock (monitoringSync)
                    {
                        bool sameGeneration = monitoringEnabled && !monitoringStopped &&
                            generation == protectionGeneration && IsFullyProtected(monitoredState) &&
                            monitoredState.ConnectionHandle == handle &&
                            monitoredState.TunnelInterfaceIndex == tunnelInterfaceIndex &&
                            monitoredConnectionVerified;
                        if (sameGeneration && contextStillValid)
                        {
                            leakMonitorSnapshot = LeakMonitorSnapshot.FromSweep(sweep);
                        }
                        else if (sameGeneration)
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
                            Interlocked.Exchange(ref forceStateRefreshRequested, 1);
                        }
                    }
                }
                catch (Exception)
                {
                    if (!cancellation.IsCancellationRequested)
                    {
                        lock (monitoringSync)
                        {
                            if (monitoringEnabled && !monitoringStopped &&
                                generation == protectionGeneration && IsFullyProtected(monitoredState) &&
                                monitoredState.ConnectionHandle == handle &&
                                monitoredState.TunnelInterfaceIndex == tunnelInterfaceIndex)
                            {
                                leakMonitorSnapshot = LeakMonitorSnapshot.Create(LeakCheckState.CheckIncomplete);
                            }
                        }
                    }
                }
                finally
                {
                    lock (monitoringSync)
                    {
                        if (ReferenceEquals(leakProbeCancellation, cancellation))
                            leakProbeCancellation = null;
                    }
                    cancellation.Dispose();
                    Interlocked.Exchange(ref leakProbeWorkerActive, 0);
                    PostMonitoringUpdate(false);
                }
            });
        }

        private static bool IsLeakProbeContextStillValid(IntPtr handle, uint tunnelInterfaceIndex)
        {
            try
            {
                List<RasConnection> currentConnections = RasManager.GetConnections();
                RasConnection[] currentMatches = currentConnections
                    .Where(connection => string.Equals(
                        connection.Name,
                        AppConfig.VpnName,
                        StringComparison.OrdinalIgnoreCase))
                    .ToArray();
                if (currentConnections.Count != 1 || currentMatches.Length != 1 ||
                    currentMatches[0].Handle != handle ||
                    RasManager.GetConnectionInterfaceIndex(handle) != tunnelInterfaceIndex ||
                    !RasManager.IsConnectionEstablished(handle))
                    return false;

                FirewallRuleState currentRules = FirewallManager.GetRuleState();
                NetworkSafety.AssertSupportedEgress();
                return currentRules.Valid == AppConfig.RuleNames.Length;
            }
            catch
            {
                return false;
            }
        }

        private void CancelLeakProbe()
        {
            CancellationTokenSource cancellation;
            lock (monitoringSync)
            {
                cancellation = leakProbeCancellation;
                leakProbeCancellation = null;
            }
            if (cancellation == null) return;
            try { cancellation.Cancel(); }
            catch (ObjectDisposedException) { }
        }

        private static bool IsFullyProtected(WidgetState state)
        {
            return state != null && string.IsNullOrEmpty(state.Error) && state.Connected &&
                !state.ConnectionAmbiguous && state.ConnectionHandle != IntPtr.Zero &&
                state.TunnelInterfaceIndex != 0 &&
                state.KillSwitchActive && !state.KillSwitchIncomplete && !state.FirewallProtectionOff;
        }

        private void PostMonitoringUpdate(bool stateRefreshed)
        {
            PostMonitoringUpdate(stateRefreshed, Interlocked.Read(ref monitoringEpoch));
        }

        private void PostMonitoringUpdate(bool stateRefreshed, long expectedEpoch)
        {
            if (!monitoringEnabled || monitoringStopped || IsDisposed || Disposing ||
                monitoringPausedForAction || IsActionRunning || !IsHandleCreated) return;
            if (stateRefreshed && IsMonitoringCycleCurrent(expectedEpoch))
            {
                Interlocked.Exchange(ref monitoringStateUiRefreshEpoch, expectedEpoch);
                Interlocked.Exchange(ref monitoringStateUiRefreshRequested, 1);
            }
            if (Interlocked.CompareExchange(ref monitoringUiUpdatePending, 1, 0) != 0) return;
            try
            {
                BeginInvoke(new Action(delegate
                {
                    Interlocked.Exchange(ref monitoringUiUpdatePending, 0);
                    bool refreshStateUi = Interlocked.Exchange(
                        ref monitoringStateUiRefreshRequested,
                        0) != 0;
                    long refreshEpoch = Interlocked.Read(ref monitoringStateUiRefreshEpoch);
                    if (!monitoringEnabled || monitoringStopped || monitoringPausedForAction ||
                        IsActionRunning || IsDisposed || Disposing) return;
                    if (refreshStateUi && IsMonitoringCycleCurrent(refreshEpoch)) ApplyMonitoredState();
                    RefreshTelemetryLabel();
                }));
            }
            catch (InvalidOperationException)
            {
                Interlocked.Exchange(ref monitoringUiUpdatePending, 0);
            }
        }

        private void ApplyMonitoredState()
        {
            WidgetState state;
            lock (monitoringSync) state = monitoredState;
            ResetActionLabels();
            bool unavailable = state == null || !string.IsNullOrEmpty(state.Error);
            ApplyControlState(unavailable ? null : state);
            WidgetDisplayState displayState = state != null && state.ConnectionAmbiguous
                ? WidgetDisplayState.Unavailable
                : GetDisplayState(state);
            ApplyDisplayState(displayState, state);
        }
    }
}
