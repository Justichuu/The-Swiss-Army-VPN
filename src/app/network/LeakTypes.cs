using System;
using System.Net;

namespace SwissArmyVpn
{
    internal enum PublicAddressProbeStatus
    {
        NotRun,
        Success,
        Timeout,
        Cancelled,
        Unavailable,
        InvalidResponse
    }

    internal enum ManagedRouteState
    {
        NotChecked,
        ViaManagedTunnel,
        BypassRoute,
        Unavailable
    }

    internal enum LeakCheckState
    {
        Disabled,
        WaitingForProtection,
        Checking,
        NoLeakSignals,
        ExposureDetected,
        CheckIncomplete
    }

    internal sealed class PublicAddressProbeResult
    {
        internal readonly PublicAddressProbeStatus Status;
        internal readonly IPAddress Address;
        internal readonly bool HttpResponseReceived;

        internal PublicAddressProbeResult(PublicAddressProbeStatus status, IPAddress address)
            : this(status, address, status == PublicAddressProbeStatus.Success)
        {
        }

        internal PublicAddressProbeResult(
            PublicAddressProbeStatus status,
            IPAddress address,
            bool httpResponseReceived)
        {
            Status = status;
            Address = address;
            HttpResponseReceived = httpResponseReceived;
        }
    }

    internal sealed class LeakProbeConfiguration
    {
        internal readonly Uri Ipv4Endpoint;
        internal readonly Uri Ipv6Endpoint;
        internal readonly TimeSpan RequestTimeout;
        internal readonly int MaximumResponseBytes;

        internal LeakProbeConfiguration(
            Uri ipv4Endpoint,
            Uri ipv6Endpoint,
            TimeSpan requestTimeout,
            int maximumResponseBytes)
        {
            Ipv4Endpoint = ipv4Endpoint;
            Ipv6Endpoint = ipv6Endpoint;
            RequestTimeout = requestTimeout;
            MaximumResponseBytes = maximumResponseBytes;
        }
    }

    internal sealed class LeakProbeSweepResult
    {
        internal readonly ManagedRouteState RouteBefore;
        internal readonly ManagedRouteState RouteAfter;
        internal readonly PublicAddressProbeResult Ipv4;
        internal readonly PublicAddressProbeResult Ipv6;

        internal LeakProbeSweepResult(
            ManagedRouteState routeBefore,
            ManagedRouteState routeAfter,
            PublicAddressProbeResult ipv4,
            PublicAddressProbeResult ipv6)
        {
            RouteBefore = routeBefore;
            RouteAfter = routeAfter;
            Ipv4 = ipv4;
            Ipv6 = ipv6;
        }
    }

    internal sealed class LeakMonitorSnapshot
    {
        internal readonly LeakCheckState State;
        internal readonly ManagedRouteState RouteState;
        internal readonly PublicAddressProbeStatus Ipv4Status;
        internal readonly PublicAddressProbeStatus Ipv6Status;
        internal readonly bool Ipv4ResponseReceived;
        internal readonly bool Ipv6ResponseReceived;
        internal readonly DateTime ObservedUtc;

        internal LeakMonitorSnapshot(
            LeakCheckState state,
            ManagedRouteState routeState,
            PublicAddressProbeStatus ipv4Status,
            PublicAddressProbeStatus ipv6Status,
            bool ipv4ResponseReceived,
            bool ipv6ResponseReceived,
            DateTime observedUtc)
        {
            State = state;
            RouteState = routeState;
            Ipv4Status = ipv4Status;
            Ipv6Status = ipv6Status;
            Ipv4ResponseReceived = ipv4ResponseReceived;
            Ipv6ResponseReceived = ipv6ResponseReceived;
            ObservedUtc = observedUtc;
        }

        internal static LeakMonitorSnapshot Create(LeakCheckState state)
        {
            return new LeakMonitorSnapshot(
                state,
                ManagedRouteState.NotChecked,
                PublicAddressProbeStatus.NotRun,
                PublicAddressProbeStatus.NotRun,
                false,
                false,
                DateTime.UtcNow);
        }

        /// <summary>
        /// Reduces route and public-address observations to one conservative display state. A failed
        /// IPv6 request is only "no response"; it is never treated as proof that leakage is impossible.
        /// </summary>
        internal static LeakMonitorSnapshot FromSweep(LeakProbeSweepResult sweep)
        {
            ManagedRouteState routeState = sweep.RouteBefore == ManagedRouteState.BypassRoute &&
                sweep.RouteAfter == ManagedRouteState.BypassRoute
                    ? ManagedRouteState.BypassRoute
                    : sweep.RouteBefore == ManagedRouteState.ViaManagedTunnel &&
                      sweep.RouteAfter == ManagedRouteState.ViaManagedTunnel
                        ? ManagedRouteState.ViaManagedTunnel
                        : ManagedRouteState.Unavailable;

            bool ipv4Exposure = sweep.Ipv4.HttpResponseReceived &&
                routeState == ManagedRouteState.BypassRoute;
            bool ipv6Exposure = sweep.Ipv6.HttpResponseReceived;
            LeakCheckState state;
            if (ipv4Exposure || ipv6Exposure)
            {
                state = LeakCheckState.ExposureDetected;
            }
            else if (sweep.Ipv4.Status == PublicAddressProbeStatus.Success &&
                routeState == ManagedRouteState.ViaManagedTunnel)
            {
                state = LeakCheckState.NoLeakSignals;
            }
            else
            {
                state = LeakCheckState.CheckIncomplete;
            }

            return new LeakMonitorSnapshot(
                state,
                routeState,
                sweep.Ipv4.Status,
                sweep.Ipv6.Status,
                sweep.Ipv4.HttpResponseReceived,
                sweep.Ipv6.HttpResponseReceived,
                DateTime.UtcNow);
        }
    }
}
