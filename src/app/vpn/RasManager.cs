using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;

namespace SwissArmyVpn
{
    internal sealed class RasConnection
    {
        internal string Name;
        internal IntPtr Handle;
    }

    internal sealed class RasConnectionStatistics
    {
        internal uint BytesSent;
        internal uint BytesReceived;
        internal uint ConnectDurationMilliseconds;
    }

    internal static class RasManager
    {
        private const uint ErrorSuccess = 0;
        private const uint ErrorBufferTooSmall = 603;
        private const uint RasCredentialUserName = 0x00000001;
        private const uint RasCredentialPassword = 0x00000002;
        private const uint RasCredentialDomain = 0x00000004;
        private const uint RasCredentialDefault = 0x00000008;
        private const int RasConnectionStateConnected = 0x2000;
        private const uint RasApiVersionCurrent = 4;
        private const int RasProjectionInfoTypeIkev2 = 2;
        private const uint RasProjectionInfoBaseSize = 108;
        private const uint RasProjectionInfoMaximumSize = 65536;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 4)]
        private struct RASCONN
        {
            public int dwSize;
            public IntPtr hrasconn;

            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 257)]
            public string szEntryName;

            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 17)]
            public string szDeviceType;

            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 129)]
            public string szDeviceName;

            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string szPhonebook;

            public int dwSubEntry;
            public Guid guidEntry;
            public int dwFlags;
            public ulong logonSessionLuid;
            public Guid guidCorrelationId;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 4)]
        private struct RASCREDENTIALS
        {
            public int dwSize;
            public uint dwMask;

            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 257)]
            public string szUserName;

            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 257)]
            public string szPassword;

            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 16)]
            public string szDomain;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 4)]
        private struct RASCONNSTATUS
        {
            public int dwSize;
            public int rasconnstate;
            public uint dwError;

            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 17)]
            public string szDeviceType;

            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 129)]
            public string szDeviceName;

            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 129)]
            public string szPhoneNumber;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        private struct RAS_STATS
        {
            public uint dwSize;
            public uint dwBytesXmited;
            public uint dwBytesRcved;
            public uint dwFramesXmited;
            public uint dwFramesRcved;
            public uint dwCrcErr;
            public uint dwTimeoutErr;
            public uint dwAlignmentErr;
            public uint dwHardwareOverrunErr;
            public uint dwFramingErr;
            public uint dwBufferOverrunErr;
            public uint dwCompressionRatioIn;
            public uint dwCompressionRatioOut;
            public uint dwBps;
            public uint dwConnectDuration;
        }

        [DllImport("rasapi32.dll", EntryPoint = "RasEnumConnectionsW", CharSet = CharSet.Unicode)]
        private static extern uint RasEnumConnections(IntPtr connections, ref int bufferSize, out int connectionCount);

        [DllImport("rasapi32.dll", EntryPoint = "RasHangUpW")]
        private static extern uint RasHangUp(IntPtr connection);

        [DllImport("rasapi32.dll", EntryPoint = "RasSetCredentialsW", CharSet = CharSet.Unicode)]
        private static extern uint RasSetCredentials(
            string phonebook,
            string entryName,
            ref RASCREDENTIALS credentials,
            [MarshalAs(UnmanagedType.Bool)] bool clearCredentials);

        [DllImport("rasapi32.dll", EntryPoint = "RasGetCredentialsW", CharSet = CharSet.Unicode)]
        private static extern uint RasGetCredentials(
            string phonebook,
            string entryName,
            ref RASCREDENTIALS credentials);

        [DllImport("rasapi32.dll", EntryPoint = "RasGetConnectStatusW", CharSet = CharSet.Unicode)]
        private static extern uint RasGetConnectStatus(
            IntPtr connection,
            ref RASCONNSTATUS status);

        [DllImport("rasapi32.dll", EntryPoint = "RasGetConnectionStatistics")]
        private static extern uint RasGetConnectionStatistics(
            IntPtr connection,
            ref RAS_STATS statistics);

        [DllImport("rasapi32.dll", EntryPoint = "RasGetProjectionInfoEx", ExactSpelling = true)]
        private static extern uint RasGetProjectionInfoEx(
            IntPtr connection,
            IntPtr projection,
            ref uint bufferSize);

        internal static List<RasConnection> GetConnections()
        {
            int bufferSize = 0;
            int connectionCount;
            uint result = RasEnumConnections(IntPtr.Zero, ref bufferSize, out connectionCount);

            if (result == ErrorSuccess && connectionCount == 0)
                return new List<RasConnection>();

            if (result != ErrorBufferTooSmall && result != ErrorSuccess)
                throw new Win32Exception((int)result, "Windows could not read the active VPN connections.");

            int structureSize = Marshal.SizeOf(typeof(RASCONN));
            if (bufferSize < structureSize) bufferSize = structureSize;
            IntPtr buffer = Marshal.AllocHGlobal(bufferSize);

            try
            {
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    for (int offset = 0; offset + structureSize <= bufferSize; offset += structureSize)
                        Marshal.WriteInt32(buffer, offset, structureSize);

                    int suppliedSize = bufferSize;
                    result = RasEnumConnections(buffer, ref suppliedSize, out connectionCount);

                    if (result == ErrorBufferTooSmall && suppliedSize > bufferSize)
                    {
                        IntPtr replacement = Marshal.AllocHGlobal(suppliedSize);
                        Marshal.FreeHGlobal(buffer);
                        bufferSize = suppliedSize;
                        buffer = replacement;
                        continue;
                    }

                    if (result != ErrorSuccess)
                        throw new Win32Exception((int)result, "Windows could not read the active VPN connections.");

                    List<RasConnection> connections = new List<RasConnection>();
                    for (int index = 0; index < connectionCount; index++)
                    {
                        IntPtr item = IntPtr.Add(buffer, index * structureSize);
                        RASCONN value = (RASCONN)Marshal.PtrToStructure(item, typeof(RASCONN));
                        connections.Add(new RasConnection
                        {
                            Name = value.szEntryName ?? string.Empty,
                            Handle = value.hrasconn
                        });
                    }
                    return connections;
                }

                throw new InvalidOperationException("The active VPN list changed while it was being read. Try again.");
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        internal static bool IsConnected(string name)
        {
            return GetConnections().Any(c =>
                string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase) &&
                IsConnectionEstablished(c.Handle));
        }

        /// <summary>
        /// Confirms that an exact live RAS handle has reached the connected state and has no
        /// connection-level error. Enumeration alone is insufficient because dialing and teardown
        /// handles can remain visible temporarily.
        /// </summary>
        internal static bool IsConnectionEstablished(IntPtr connection)
        {
            if (connection == IntPtr.Zero) return false;
            RASCONNSTATUS status = new RASCONNSTATUS
            {
                dwSize = Marshal.SizeOf(typeof(RASCONNSTATUS)),
                szDeviceType = string.Empty,
                szDeviceName = string.Empty,
                szPhoneNumber = string.Empty
            };
            uint result = RasGetConnectStatus(connection, ref status);
            if (result != ErrorSuccess) return false;
            return status.rasconnstate == RasConnectionStateConnected && status.dwError == 0;
        }

        /// <summary>
        /// Maps one exact IKEv2 RAS handle to its Windows IPv4 interface index by reading the
        /// handle's documented projection address and finding the one adapter that owns it. An
        /// unavailable or ambiguous mapping returns zero; this method never guesses an adapter.
        /// </summary>
        internal static uint GetConnectionInterfaceIndex(IntPtr connection)
        {
            if (connection == IntPtr.Zero || !IsConnectionEstablished(connection)) return 0;

            IPAddress projectedAddress = TryGetProjectedIkev2Ipv4Address(connection);
            if (projectedAddress == null) return 0;
            List<uint> matches = FindIpv4InterfaceIndices(projectedAddress);
            return matches.Count == 1 ? matches[0] : 0;
        }

        /// <summary>
        /// Reads the binary IPv4 client address from the IKEv2 member of RAS_PROJECTION_INFO.
        /// The native union has architecture-dependent pointer fields after the values used here,
        /// so a bounded raw buffer keeps the shared leading layout exact on both x86 and x64.
        /// </summary>
        private static IPAddress TryGetProjectedIkev2Ipv4Address(IntPtr connection)
        {
            uint allocationSize = RasProjectionInfoBaseSize;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                if (allocationSize < RasProjectionInfoBaseSize ||
                    allocationSize > RasProjectionInfoMaximumSize)
                    return null;

                int byteCount = checked((int)allocationSize);
                IntPtr projection = Marshal.AllocHGlobal(byteCount);
                try
                {
                    Marshal.Copy(new byte[byteCount], 0, projection, byteCount);
                    Marshal.WriteInt32(projection, 0, checked((int)RasApiVersionCurrent));
                    uint returnedSize = allocationSize;
                    uint result = RasGetProjectionInfoEx(connection, projection, ref returnedSize);
                    if (result == ErrorBufferTooSmall && returnedSize > allocationSize)
                    {
                        allocationSize = returnedSize;
                        continue;
                    }
                    if (result != ErrorSuccess ||
                        returnedSize < 16 ||
                        Marshal.ReadInt32(projection, 4) != RasProjectionInfoTypeIkev2 ||
                        unchecked((uint)Marshal.ReadInt32(projection, 8)) != ErrorSuccess)
                        return null;

                    byte[] addressBytes = new byte[4];
                    Marshal.Copy(IntPtr.Add(projection, 12), addressBytes, 0, addressBytes.Length);
                    IPAddress address = new IPAddress(addressBytes);
                    if (address.AddressFamily != AddressFamily.InterNetwork ||
                        IPAddress.Any.Equals(address) ||
                        IPAddress.Loopback.Equals(address))
                        return null;
                    return address;
                }
                finally
                {
                    Marshal.FreeHGlobal(projection);
                }
            }
            return null;
        }

        private static List<uint> FindIpv4InterfaceIndices(IPAddress requiredAddress)
        {
            List<uint> matches = new List<uint>();
            foreach (NetworkInterface adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (adapter.OperationalStatus != OperationalStatus.Up)
                    continue;
                try
                {
                    IPInterfaceProperties properties = adapter.GetIPProperties();
                    bool addressMatches = properties.UnicastAddresses.Any(unicast =>
                        unicast.Address != null &&
                        unicast.Address.AddressFamily == AddressFamily.InterNetwork &&
                        !IPAddress.Any.Equals(unicast.Address) &&
                        !IPAddress.Loopback.Equals(unicast.Address) &&
                        (requiredAddress == null || requiredAddress.Equals(unicast.Address)));
                    if (!addressMatches) continue;
                    IPv4InterfaceProperties ipv4 = properties.GetIPv4Properties();
                    if (ipv4 != null && ipv4.Index > 0)
                        matches.Add(checked((uint)ipv4.Index));
                }
                catch (NetworkInformationException) { }
            }
            return matches.Distinct().ToList();
        }

        /// <summary>
        /// Reads byte counters maintained by Windows for the exact RAS tunnel handle. These are
        /// cumulative tunnel counters, not an internet speed test.
        /// </summary>
        internal static RasConnectionStatistics ReadConnectionStatistics(IntPtr connection)
        {
            if (connection == IntPtr.Zero)
                throw new ArgumentException("A live RAS connection handle is required.", "connection");

            RAS_STATS statistics = new RAS_STATS
            {
                dwSize = (uint)Marshal.SizeOf(typeof(RAS_STATS))
            };
            uint result = RasGetConnectionStatistics(connection, ref statistics);
            if (result != ErrorSuccess)
                throw new Win32Exception((int)result, "Windows could not read live VPN traffic counters.");

            return new RasConnectionStatistics
            {
                BytesSent = statistics.dwBytesXmited,
                BytesReceived = statistics.dwBytesRcved,
                ConnectDurationMilliseconds = statistics.dwConnectDuration
            };
        }

        internal static void DisconnectOtherConnections(string managedName)
        {
            // RAS exposes live connection handles separately from saved phonebook entries.
            // Hanging up these handles preserves every profile and its saved configuration.
            // Windows does not expose enough ownership information here to restart displaced
            // sessions safely, so DISCONNECT + UNLOCK intentionally does not restore them.
            HashSet<IntPtr> requestedHandles = new HashSet<IntPtr>();
            DateTime deadline = DateTime.UtcNow.AddSeconds(12);

            try
            {
                while (DateTime.UtcNow < deadline)
                {
                    RasConnection[] others = GetConnections()
                        .Where(c => !string.Equals(c.Name, managedName, StringComparison.OrdinalIgnoreCase))
                        .ToArray();

                    if (others.Length == 0) return;

                    foreach (RasConnection connection in others)
                    {
                        // A connection can remain in the RAS list briefly while RasHangUp finishes.
                        // Request each handle once, but also catch a newly connected RAS session.
                        if (!requestedHandles.Add(connection.Handle)) continue;

                        uint result = RasHangUp(connection.Handle);
                        if (result != ErrorSuccess)
                        {
                            string displayName = string.IsNullOrWhiteSpace(connection.Name)
                                ? "an unnamed RAS connection"
                                : "'" + connection.Name + "'";
                            throw new Win32Exception((int)result,
                                "Windows would not disconnect " + displayName + ".");
                        }
                    }

                    Thread.Sleep(250);
                }

                string[] remaining = GetConnections()
                    .Where(c => !string.Equals(c.Name, managedName, StringComparison.OrdinalIgnoreCase))
                    .Select(c => string.IsNullOrWhiteSpace(c.Name) ? "(unnamed RAS connection)" : c.Name)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();

                if (remaining.Length == 0) return;

                throw new InvalidOperationException(
                    "These active RAS connections did not close:\r\n\r\n" +
                    string.Join("\r\n", remaining));
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException(
                    "Swiss Army VPN could not take over the active VPN connections. " +
                    "The kill switch remains armed, and no VPN profile was deleted. " +
                    "Use DISCONNECT + UNLOCK to restore normal networking.\r\n\r\n" +
                    ex.Message,
                    ex);
            }
        }

        internal static void Connect(string name, bool expectKillSwitch)
        {
            if (IsConnected(name)) return;

            ProcessStartInfo startInfo = new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "rasdial.exe"),
                Arguments = PrivateUpdateManager.QuoteArgument(name),
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            string output;
            int exitCode;
            using (Process process = Process.Start(startInfo))
            {
                output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
                process.WaitForExit();
                exitCode = process.ExitCode;
            }

            if (exitCode != 0)
                throw new InvalidOperationException(
                    BuildConnectFailureMessage(exitCode, output, expectKillSwitch));

            DateTime deadline = DateTime.UtcNow.AddSeconds(12);
            while (DateTime.UtcNow < deadline)
            {
                if (IsConnected(name)) return;
                Thread.Sleep(250);
            }

            string recovery = expectKillSwitch
                ? "Internet remains blocked until you use DISCONNECT + UNLOCK."
                : "CONNECT ONLY did not change the kill-switch state. Check the widget status before trying again.";
            throw new InvalidOperationException(
                "Windows finished dialing, but the VPN did not report a connected state. " + recovery);
        }

        internal static void Disconnect(string name)
        {
            RasConnection[] matches = GetConnections()
                .Where(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase))
                .ToArray();

            foreach (RasConnection match in matches)
            {
                uint result = RasHangUp(match.Handle);
                if (result != ErrorSuccess)
                    throw new Win32Exception((int)result, "Windows could not disconnect Swiss Army VPN.");
            }

            DateTime deadline = DateTime.UtcNow.AddSeconds(12);
            while (DateTime.UtcNow < deadline)
            {
                if (!IsConnected(name)) return;
                Thread.Sleep(250);
            }

            throw new InvalidOperationException("Swiss Army VPN is still connected after the disconnect request.");
        }

        internal static void OpenSignIn(string name)
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "rasphone.exe"),
                Arguments = "-d " + PrivateUpdateManager.QuoteArgument(name),
                UseShellExecute = true
            });
        }

        /// <summary>
        /// Clears credentials saved specifically for the Windows account running this process.
        /// This must run before elevation changes the process identity.
        /// </summary>
        internal static void ClearCurrentUserCredentials(string name)
        {
            string phonebook = GetAllUsersPhonebook();

            if (!File.Exists(phonebook))
                throw new FileNotFoundException("The all-user Windows VPN phonebook was not found.", phonebook);

            uint identityMask = RasCredentialUserName | RasCredentialPassword | RasCredentialDomain;
            ClearCredentialMask(
                phonebook,
                name,
                identityMask,
                "Windows could not clear the sign-in saved for this Windows account.");
        }

        /// <summary>
        /// Clears machine-default credentials for an all-user RAS entry. The caller must be elevated.
        /// </summary>
        internal static void ClearDefaultCredentials(string name)
        {
            string phonebook = GetAllUsersPhonebook();

            if (!File.Exists(phonebook))
                throw new FileNotFoundException("The all-user Windows VPN phonebook was not found.", phonebook);

            uint identityMask = RasCredentialUserName | RasCredentialPassword | RasCredentialDomain;
            ClearCredentialMask(
                phonebook,
                name,
                identityMask | RasCredentialDefault,
                "Windows could not clear the shared default sign-in for Swiss Army VPN.");
        }

        internal static bool HasSavedCredentials(string name)
        {
            string phonebook = GetAllUsersPhonebook();
            if (!File.Exists(phonebook))
                throw new InvalidOperationException(
                    "The Swiss Army VPN profile is missing. Reinstall Swiss Army VPN to restore it.");

            uint identityMask = RasCredentialUserName | RasCredentialPassword | RasCredentialDomain;
            return HasSavedPassword(phonebook, name, identityMask) ||
                   HasSavedPassword(phonebook, name, identityMask | RasCredentialDefault);
        }

        private static bool HasSavedPassword(string phonebook, string name, uint mask)
        {
            RASCREDENTIALS credentials = NewCredentials(mask);
            uint result = RasGetCredentials(phonebook, name, ref credentials);
            if (result == 623)
                throw new InvalidOperationException(
                    "The Swiss Army VPN profile is missing. Reinstall Swiss Army VPN to restore it.");
            if (result != ErrorSuccess)
                throw new InvalidOperationException(
                    "Windows could not check whether Swiss Army VPN has a saved sign-in. " +
                    "Open SET UP SIGN-IN and try again.");
            bool hasUserName = (credentials.dwMask & RasCredentialUserName) != 0 &&
                !string.IsNullOrWhiteSpace(credentials.szUserName);
            bool hasPassword = (credentials.dwMask & RasCredentialPassword) != 0;
            return hasUserName && hasPassword;
        }

        private static void ClearCredentialMask(
            string phonebook,
            string name,
            uint mask,
            string failureMessage)
        {
            RASCREDENTIALS credentials = NewCredentials(mask);

            uint result = RasSetCredentials(phonebook, name, ref credentials, true);
            if (result != ErrorSuccess)
                throw new Win32Exception((int)result, failureMessage);
        }

        private static RASCREDENTIALS NewCredentials(uint mask)
        {
            return new RASCREDENTIALS
            {
                dwSize = Marshal.SizeOf(typeof(RASCREDENTIALS)),
                dwMask = mask,
                szUserName = string.Empty,
                szPassword = string.Empty,
                szDomain = string.Empty
            };
        }

        private static string GetAllUsersPhonebook()
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "Microsoft", "Network", "Connections", "Pbk", "rasphone.pbk");
        }

        private static string BuildConnectFailureMessage(
            int exitCode,
            string output,
            bool expectKillSwitch)
        {
            int code = ExtractRasErrorCode(exitCode, output);
            string actionName = expectKillSwitch ? "CONNECT + ARM" : "CONNECT ONLY";
            string recovery = expectKillSwitch
                ? "\r\n\r\nThe kill switch is still armed, so internet remains blocked. " +
                  "Choose DISCONNECT + UNLOCK if you want to stop and restore normal internet."
                : "\r\n\r\nCONNECT ONLY did not change the kill-switch state. Check the widget status before choosing another action.";
            string normalInternetCheck = expectKillSwitch
                ? "\r\n\r\nAfter unlocking, confirm normal internet works."
                : "\r\n\r\nConfirm normal internet works.";

            switch (code)
            {
                case 703:
                    return
                        "Swiss Army VPN does not have a usable saved sign-in.\r\n\r\n" +
                        "Choose SET UP SIGN-IN, enter the username and password for this VPN server, " +
                        "and save them. Then try " + actionName + " again." + recovery;
                case 691:
                    return
                        "Windows rejected the saved VPN username or password.\r\n\r\n" +
                        "Choose CLEAR SAVED CREDENTIALS, then SET UP SIGN-IN and enter the correct " +
                        "credentials for this VPN server." + recovery;
                case 623:
                    return
                        "The Swiss Army VPN profile is missing. Reinstall Swiss Army VPN to restore it." + recovery;
                case 633:
                case 756:
                case 910:
                    return
                        "Windows is already starting or stopping a VPN connection. Wait a few seconds, click REFRESH, " +
                        "and try again." + recovery;
                case 809:
                    return
                        "Windows could not reach the Swiss Army VPN server." + recovery +
                        normalInternetCheck + " Then check the router or " +
                        "firewall before trying again.";
                case 868:
                    return
                        "Windows could not find the configured Swiss Army VPN server." + recovery +
                        normalInternetCheck + " If it does, reinstall " +
                        "Swiss Army VPN or check its server setting.";
                case 812:
                    return
                        "The VPN server refused the connection settings or account policy. Reinstall Swiss Army VPN " +
                        "and try again. Ask Justichuu if it still fails." + recovery;
                case 13801:
                    return
                        "Windows could not verify the VPN server's security credentials. For a NordVPN server, " +
                        "reinstall Swiss Army VPN to restore its certificate. For bring-your-own, install that " +
                        "provider's trusted root or check the hostname, then try again." + recovery;
            }

            string message = code > 0
                ? "Windows could not connect to Swiss Army VPN (error " + code + ")."
                : "Windows could not connect to Swiss Army VPN.";
            return message + recovery;
        }

        private static int ExtractRasErrorCode(int exitCode, string output)
        {
            Match match = Regex.Match(output ?? string.Empty,
                @"Remote Access error\s+(\d+)", RegexOptions.IgnoreCase);
            int parsed;
            if (match.Success && int.TryParse(match.Groups[1].Value, out parsed)) return parsed;
            return exitCode >= 600 && exitCode <= 20000 ? exitCode : 0;
        }

    }
}
