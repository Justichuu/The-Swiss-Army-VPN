using System;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace SwissArmyVpn
{
    /// <summary>
    /// Compares the exact RAS-derived interface index with Windows' selected interface for every
    /// resolved probe destination. Checking the route avoids guessing from public-IP geography.
    /// </summary>
    internal static class NetworkRouteProbe
    {
        private const uint ErrorSuccess = 0;
        private const short AddressFamilyIpv4 = 2;
        private const short AddressFamilyIpv6 = 23;

        [DllImport("iphlpapi.dll")]
        private static extern uint GetBestInterfaceEx(
            IntPtr destinationAddress,
            out uint bestInterfaceIndex);

        internal static ManagedRouteState Inspect(IPAddress[] destinations, uint expectedInterfaceIndex)
        {
            if (expectedInterfaceIndex == 0 || destinations == null || destinations.Length == 0)
                return ManagedRouteState.Unavailable;

            bool inspectedAny = false;
            foreach (IPAddress destination in destinations)
            {
                if (destination == null) continue;
                IntPtr socketAddress = IntPtr.Zero;
                try
                {
                    socketAddress = CreateSocketAddress(destination);
                    uint bestInterfaceIndex;
                    if (GetBestInterfaceEx(socketAddress, out bestInterfaceIndex) != ErrorSuccess ||
                        bestInterfaceIndex == 0)
                        return ManagedRouteState.Unavailable;
                    inspectedAny = true;
                    if (bestInterfaceIndex != expectedInterfaceIndex)
                        return ManagedRouteState.BypassRoute;
                }
                finally
                {
                    if (socketAddress != IntPtr.Zero) Marshal.FreeHGlobal(socketAddress);
                }
            }

            return inspectedAny
                ? ManagedRouteState.ViaManagedTunnel
                : ManagedRouteState.Unavailable;
        }

        private static IntPtr CreateSocketAddress(IPAddress address)
        {
            byte[] addressBytes = address.GetAddressBytes();
            bool ipv4 = address.AddressFamily == AddressFamily.InterNetwork;
            bool ipv6 = address.AddressFamily == AddressFamily.InterNetworkV6;
            if (!ipv4 && !ipv6)
                throw new ArgumentException("Only IPv4 and IPv6 destinations are supported.", "address");

            int size = ipv4 ? 16 : 28;
            int addressOffset = ipv4 ? 4 : 8;
            IntPtr socketAddress = Marshal.AllocHGlobal(size);
            for (int offset = 0; offset < size; offset++) Marshal.WriteByte(socketAddress, offset, 0);
            Marshal.WriteInt16(socketAddress, 0, ipv4 ? AddressFamilyIpv4 : AddressFamilyIpv6);
            Marshal.Copy(addressBytes, 0, IntPtr.Add(socketAddress, addressOffset), addressBytes.Length);
            if (ipv6 && address.ScopeId > 0)
                Marshal.WriteInt32(socketAddress, 24, checked((int)address.ScopeId));
            return socketAddress;
        }
    }
}
