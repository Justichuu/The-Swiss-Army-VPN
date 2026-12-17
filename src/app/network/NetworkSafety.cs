using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace SwissArmyVpn
{
    internal static class NetworkSafety
    {
        private static readonly Regex NordVpnHostnamePattern = new Regex(
            @"^[a-z]{2}[0-9]+\.nordvpn\.com$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex SwissNordVpnHostnamePattern = new Regex(
            @"^ch[0-9]+\.nordvpn\.com$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex SafeDnsLabelPattern = new Regex(
            @"^(?:[a-z0-9_](?:[a-z0-9_-]{0,61}[a-z0-9_])?|xn--[a-z0-9-]{1,59})$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex UnsafeEndpointCharacterPattern = new Regex(
            @"[:/\\ @\$;`|&<>'""()\[\]{}#?%!,~]",
            RegexOptions.CultureInvariant);

        /// <summary>Returns whether a hostname is an official numbered NordVPN endpoint.</summary>
        internal static bool IsNordVpnHostname(string host)
        {
            return !string.IsNullOrWhiteSpace(host) && NordVpnHostnamePattern.IsMatch(host.Trim());
        }

        /// <summary>Returns whether a hostname is an official numbered Swiss NordVPN endpoint.</summary>
        internal static bool IsSwissNordVpnHostname(string host)
        {
            return !string.IsNullOrWhiteSpace(host) && SwissNordVpnHostnamePattern.IsMatch(host.Trim());
        }

        /// <summary>
        /// Returns whether a value is a safe IKEv2 endpoint: official NordVPN host, public or
        /// private IPv4, or a strict ASCII FQDN. Rejects loopback, link-local, multicast, URLs,
        /// ports, and shell metacharacters before any privileged change begins.
        /// </summary>
        internal static bool IsSafeVpnEndpoint(string host)
        {
            string normalized;
            return TryNormalizeSafeVpnEndpoint(host, out normalized);
        }

        internal static bool TryNormalizeSafeVpnEndpoint(string host, out string normalized)
        {
            normalized = null;
            if (string.IsNullOrWhiteSpace(host)) return false;

            string candidate = host.Trim().ToLowerInvariant();
            if (candidate.Length == 0 || candidate.Length > 253) return false;

            IPAddress parsed;
            if (Regex.IsMatch(candidate, @"^\d{1,3}(?:\.\d{1,3}){3}$") &&
                IPAddress.TryParse(candidate, out parsed))
            {
                if (parsed.AddressFamily != AddressFamily.InterNetwork || !IsAllowedVpnIpv4(parsed))
                    return false;
                normalized = parsed.ToString();
                return true;
            }

            if (UnsafeEndpointCharacterPattern.IsMatch(candidate) ||
                candidate.IndexOf("..", StringComparison.Ordinal) >= 0 ||
                candidate[0] == '.' ||
                candidate[candidate.Length - 1] == '.' ||
                !candidate.Contains("."))
                return false;

            string[] labels = candidate.Split('.');
            if (labels.Length < 2) return false;
            // A last label that starts with a digit, as in 127.1 or 999.1.1.1, can read as an IP.
            char first = labels[labels.Length - 1][0];
            if (first < 'a' || first > 'z') return false;
            for (int i = 0; i < labels.Length; i++)
            {
                if (!SafeDnsLabelPattern.IsMatch(labels[i])) return false;
            }

            normalized = candidate;
            return true;
        }

        /// <summary>
        /// Normalizes and validates a user-selected server without performing network I/O.
        /// Swiss and NordVPN modes reject other providers before any privileged change begins.
        /// Bring-your-own accepts any safe IKEv2 hostname or IPv4 address.
        /// </summary>
        internal static string NormalizeServerHostname(string host, ServerSelectionMode mode)
        {
            string normalized;
            if (!TryNormalizeSafeVpnEndpoint(host, out normalized))
                throw new InvalidOperationException(InvalidEndpointMessage(mode));

            if (mode == ServerSelectionMode.BringYourOwn)
                return normalized;
            if (!IsNordVpnHostname(normalized))
                throw new InvalidOperationException(InvalidEndpointMessage(mode));
            if (mode == ServerSelectionMode.SwissNordVpn && !IsSwissNordVpnHostname(normalized))
                throw new InvalidOperationException(
                    "Swiss-only mode accepts ch<number>.nordvpn.com servers. Choose Any NordVPN or Bring your own.");
            return normalized;
        }

        /// <summary>
        /// Normalizes a hostname that is already stored on the machine. The saved value may be a
        /// Swiss server, another NordVPN country, or a bring-your-own endpoint.
        /// </summary>
        internal static string NormalizePersistedServerHostname(string host)
        {
            return NormalizeServerHostname(host, ServerSelectionMode.BringYourOwn);
        }

        internal static string InvalidEndpointMessage(ServerSelectionMode mode)
        {
            if (mode == ServerSelectionMode.BringYourOwn)
                return
                    "Enter a VPN hostname or IPv4 address such as ikev2.example.com, vpn.company.local, " +
                    "or 203.0.113.10. URLs, ports, and IPv6 literals are not accepted.";
            if (mode == ServerSelectionMode.AnyNordVpn)
                return "Enter an official NordVPN hostname such as ch221.nordvpn.com or us1234.nordvpn.com.";
            return "Enter a Swiss NordVPN hostname such as ch221.nordvpn.com, or choose another server mode.";
        }

        /// <summary>Kept for callers that still pass the old Any-NordVPN checkbox flag.</summary>
        internal static string NormalizeServerHostname(string host, bool allowAnyNordVpnServer)
        {
            return NormalizeServerHostname(
                host,
                allowAnyNordVpnServer ? ServerSelectionMode.AnyNordVpn : ServerSelectionMode.SwissNordVpn);
        }
        /// <summary>
        /// Windows Firewall rules can only be scoped to wired, wireless, or remote-access adapters,
        /// so any other adapter carrying traffic sits outside the managed block rules. IPv6
        /// transition tunnels are reported separately: they are always-on Windows features that
        /// cannot be "disconnected", so the message has to say how to switch them off instead.
        /// </summary>
        internal static void AssertSupportedEgress()
        {
            List<string> unsupported = new List<string>();
            List<string> transitionTunnels = new List<string>();
            List<string> transitionCommands = new List<string>();
            bool hasActiveRasConnection = RasManager.GetConnections().Count > 0;
            foreach (NetworkInterface adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (adapter.OperationalStatus != OperationalStatus.Up || !CanCarryEgress(adapter)) continue;

                int type = (int)adapter.NetworkInterfaceType;
                bool handled =
                    adapter.NetworkInterfaceType == NetworkInterfaceType.Ethernet ||
                    adapter.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ||
                    adapter.NetworkInterfaceType == NetworkInterfaceType.FastEthernetFx ||
                    adapter.NetworkInterfaceType == NetworkInterfaceType.FastEthernetT ||
                    adapter.NetworkInterfaceType == NetworkInterfaceType.GigabitEthernet;

                bool harmless = adapter.NetworkInterfaceType == NetworkInterfaceType.Loopback;
                // An active Windows RAS VPN normally appears as PPP. It is safe to classify
                // temporarily because the kill switch is armed before every non-managed RAS
                // handle is disconnected and verified gone. Non-RAS tunnel adapters still fail.
                bool activeRasVpn = adapter.NetworkInterfaceType == NetworkInterfaceType.Ppp &&
                    hasActiveRasConnection;

                if (handled || harmless || activeRasVpn) continue;

                string transitionTunnelName = GetTransitionTunnelName(adapter);
                if (transitionTunnelName != null)
                {
                    string disableCommand = "netsh interface " + transitionTunnelName + " set state disabled";
                    transitionCommands.Add(disableCommand);
                    transitionTunnels.Add(adapter.Name + "\r\n    " + disableCommand);
                }
                else
                {
                    unsupported.Add(adapter.Name + " (type " + type + ")");
                }
            }

            if (transitionTunnels.Count == 0 && unsupported.Count == 0) return;

            StringBuilder message = new StringBuilder();
            if (transitionTunnels.Count > 0)
                message.Append(
                    "Windows is running an IPv6 transition tunnel. It carries internet traffic on a route the " +
                    "kill switch cannot cover, so Swiss Army VPN will not arm while it is switched on. Open " +
                    "Command Prompt as administrator, run the command below, then try again:\r\n\r\n" +
                    string.Join("\r\n\r\n", transitionTunnels) +
                    "\r\n\r\nTo switch it back on later, run the same command with \"default\" in place of " +
                    "\"disabled\".");

            if (unsupported.Count > 0)
            {
                if (message.Length > 0) message.Append("\r\n\r\n");
                message.Append(
                    "The kill switch cannot safely classify this active internet adapter. " +
                    "Disconnect it before arming Swiss Army VPN:\r\n\r\n" + string.Join("\r\n", unsupported));
            }

            if (transitionCommands.Count > 0)
                throw new CommandRequiredException(
                    message.ToString(),
                    string.Join("\r\n", transitionCommands.ToArray()));

            throw new InvalidOperationException(message.ToString());
        }

        /// <summary>
        /// Returns the netsh context name for a recognised IPv6 transition tunnel, or null when the
        /// adapter is some other kind of tunnel that the user has to deal with themselves.
        /// </summary>
        private static string GetTransitionTunnelName(NetworkInterface adapter)
        {
            if (adapter.NetworkInterfaceType != NetworkInterfaceType.Tunnel) return null;

            string text = ((adapter.Name ?? string.Empty) + " " + (adapter.Description ?? string.Empty))
                .ToLowerInvariant();
            if (text.Contains("teredo")) return "teredo";
            if (text.Contains("isatap")) return "isatap";
            if (text.Contains("6to4")) return "6to4";
            return null;
        }

        internal static IPAddress[] ResolveAndValidateServer(string host)
        {
            string normalizedHost = NormalizePersistedServerHostname(host);

            IPAddress literal;
            if (IPAddress.TryParse(normalizedHost, out literal) &&
                literal.AddressFamily == AddressFamily.InterNetwork)
            {
                return new[] { literal };
            }

            IPAddress[] addresses;
            try
            {
                addresses = Dns.GetHostAddresses(normalizedHost)
                    .Where(a => a.AddressFamily == AddressFamily.InterNetwork)
                    .Where(IsAllowedVpnIpv4)
                    .Distinct()
                    .ToArray();
            }
            catch (SocketException ex)
            {
                throw new InvalidOperationException(
                    "Windows could not look up the Swiss Army VPN server. Check that normal internet and DNS work, " +
                    "then try again. The kill switch was not changed.",
                    ex);
            }

            if (addresses.Length == 0)
                throw new InvalidOperationException(
                    "Could not resolve " + host + " to an allowed IPv4 address. The kill switch was not changed.");

            return addresses;
        }

        internal static IPAddress[] ParseValidatedIpv4List(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                throw new InvalidOperationException("No VPN server addresses were supplied to the firewall helper.");

            List<IPAddress> addresses = new List<IPAddress>();
            foreach (string token in value.Split(','))
            {
                IPAddress address;
                if (!IPAddress.TryParse(token.Trim(), out address) ||
                    address.AddressFamily != AddressFamily.InterNetwork ||
                    !IsAllowedVpnIpv4(address))
                {
                    throw new InvalidOperationException("The firewall helper received an invalid VPN IPv4 address.");
                }
                addresses.Add(address);
            }

            return addresses.Distinct().ToArray();
        }

        /// <summary>
        /// Treats an active adapter as a possible egress path when it has either a gateway or a
        /// usable non-link-local address. Route-based tunnel and cellular adapters often omit a
        /// conventional gateway, so gateway-only classification would let an unsupported path pass.
        /// </summary>
        private static bool CanCarryEgress(NetworkInterface adapter)
        {
            try
            {
                IPInterfaceProperties properties = adapter.GetIPProperties();
                if (properties.GatewayAddresses.Any(g =>
                    g.Address != null &&
                    !IPAddress.Any.Equals(g.Address) &&
                    !IPAddress.IPv6Any.Equals(g.Address)))
                    return true;

                return properties.UnicastAddresses.Any(unicast =>
                {
                    IPAddress address = unicast.Address;
                    if (address == null || IPAddress.Any.Equals(address) ||
                        IPAddress.Loopback.Equals(address) || IPAddress.IPv6Any.Equals(address) ||
                        IPAddress.IPv6None.Equals(address) || IPAddress.IPv6Loopback.Equals(address))
                        return false;
                    if (address.AddressFamily == AddressFamily.InterNetwork)
                    {
                        byte[] bytes = address.GetAddressBytes();
                        return bytes.Length == 4 && !(bytes[0] == 169 && bytes[1] == 254);
                    }
                    return address.AddressFamily == AddressFamily.InterNetworkV6 &&
                        !address.IsIPv6LinkLocal && !address.IsIPv6Multicast;
                });
            }
            catch (NetworkInformationException)
            {
                return true;
            }
        }

        internal static bool IsPublicIpv4(IPAddress address)
        {
            byte[] b = address.GetAddressBytes();
            if (b.Length != 4) return false;
            if (b[0] == 10 || b[0] == 127 || b[0] == 0) return false;
            if (b[0] == 169 && b[1] == 254) return false;
            if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return false;
            if (b[0] == 192 && b[1] == 168) return false;
            if (b[0] >= 224) return false;
            return true;
        }

        /// <summary>
        /// IPv4 addresses the kill switch may pin as the VPN server. Public and RFC1918/CGNAT
        /// addresses are allowed so bring-your-own and lab concentrators work. Loopback,
        /// unspecified, link-local, and multicast stay rejected.
        /// </summary>
        internal static bool IsAllowedVpnIpv4(IPAddress address)
        {
            if (address == null) return false;
            byte[] b = address.GetAddressBytes();
            if (b.Length != 4) return false;
            if (b[0] == 0 || b[0] == 127) return false;
            if (b[0] == 169 && b[1] == 254) return false;
            if (b[0] >= 224) return false;
            return true;
        }

        internal static bool IsPublicIpv6(IPAddress address)
        {
            if (address == null || address.AddressFamily != AddressFamily.InterNetworkV6 ||
                IPAddress.IPv6Any.Equals(address) || IPAddress.IPv6None.Equals(address) ||
                IPAddress.IPv6Loopback.Equals(address) || address.IsIPv6LinkLocal ||
                address.IsIPv6Multicast || address.IsIPv6SiteLocal)
                return false;

            byte[] bytes = address.GetAddressBytes();
            return bytes.Length == 16 && (bytes[0] & 0xFE) != 0xFC;
        }
    }
}
