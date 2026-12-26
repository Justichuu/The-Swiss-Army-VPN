using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Threading;

namespace SwissArmyVpn
{
    internal sealed class FirewallRuleState
    {
        internal int Found;
        internal int Valid;
        internal string AllowedServerMetadata;
    }

    internal sealed class FirewallProtectionException : InvalidOperationException
    {
        internal FirewallProtectionException(string message) : base(message) { }
    }

    internal static class FirewallManager
    {
        private const int DirectionOutbound = 2;
        private const int ActionBlock = 0;
        private const int ProtocolAny = 256;
        private const int AllProfiles = 0x7fffffff;

        internal static void AssertFirewallAvailable()
        {
            using (ServiceController controller = new ServiceController("MpsSvc"))
            {
                if (controller.Status != ServiceControllerStatus.Running)
                    throw new FirewallProtectionException(
                        "Windows Defender Firewall is not running. Turn it on before arming kill-switch protection.");
            }

            object policyObject = null;
            try
            {
                policyObject = Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FwPolicy2", true));
                dynamic policy = policyObject;
                int currentProfiles = (int)policy.CurrentProfileTypes;
                foreach (int profile in new[] { 1, 2, 4 })
                {
                    if ((currentProfiles & profile) == 0) continue;
                    bool enabled = (bool)policy.FirewallEnabled[profile];
                    if (!enabled)
                        throw new FirewallProtectionException(
                            "Windows Defender Firewall is disabled for an active network. Turn it on before arming kill-switch protection.");
                }
            }
            finally
            {
                Release(policyObject);
            }
        }

        /// <summary>
        /// Reads and validates the managed rules only after confirming that Windows Firewall is
        /// running and enabled for every active profile. Callers may treat a fully valid result as
        /// enforced protection.
        /// </summary>
        internal static FirewallRuleState GetRuleState()
        {
            AssertFirewallAvailable();
            return GetStoredRuleState();
        }

        /// <summary>
        /// Reads stored rule objects without claiming that Windows Firewall is enforcing them.
        /// This is used only for cleanup verification and failure reporting.
        /// </summary>
        internal static FirewallRuleState GetStoredRuleState()
        {
            object policyObject = null;
            object rulesObject = null;
            FirewallRuleState state = new FirewallRuleState();
            bool metadataConsistent = true;

            try
            {
                policyObject = Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FwPolicy2", true));
                dynamic policy = policyObject;
                rulesObject = policy.Rules;
                dynamic rules = rulesObject;

                for (int index = 0; index < AppConfig.RuleNames.Length; index++)
                {
                    object ruleObject = null;
                    try
                    {
                        ruleObject = rules.Item(AppConfig.RuleNames[index]);
                        state.Found++;
                        dynamic rule = ruleObject;
                        string expectedInterface = index < 2 ? "Lan" : "Wireless";
                        bool expectedIpv6 = index % 2 == 1;
                        string addresses = Convert.ToString(rule.RemoteAddresses) ?? string.Empty;
                        string description = Convert.ToString(rule.Description) ?? string.Empty;
                        IPAddress[] metadataAddresses;
                        string canonicalMetadata;
                        bool metadataValid = TryReadAllowedServerMetadata(
                            description,
                            out metadataAddresses,
                            out canonicalMetadata);
                        string expectedAddresses = expectedIpv6
                            ? "::/1,8000::/1"
                            : metadataValid ? BuildIpv4Complement(metadataAddresses) : string.Empty;
                        bool addressesValid = metadataValid &&
                            AddressListsEquivalent(addresses, expectedAddresses);

                        if ((bool)rule.Enabled &&
                            Convert.ToInt32(rule.Direction) == DirectionOutbound &&
                            Convert.ToInt32(rule.Action) == ActionBlock &&
                            Convert.ToInt32(rule.Protocol) == ProtocolAny &&
                            string.Equals(Convert.ToString(rule.Grouping), AppConfig.RuleGroup, StringComparison.Ordinal) &&
                            string.Equals(Convert.ToString(rule.InterfaceTypes), expectedInterface, StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(Convert.ToString(rule.LocalAddresses), "*", StringComparison.Ordinal) &&
                            Convert.ToInt32(rule.Profiles) == AllProfiles &&
                            addressesValid)
                        {
                            state.Valid++;
                            if (state.AllowedServerMetadata == null)
                                state.AllowedServerMetadata = canonicalMetadata;
                            else if (!string.Equals(
                                state.AllowedServerMetadata,
                                canonicalMetadata,
                                StringComparison.Ordinal))
                                metadataConsistent = false;
                        }
                    }
                    catch (Exception ex)
                    {
                        if (!IsMissingRule(ex)) throw;
                    }
                    finally
                    {
                        Release(ruleObject);
                    }
                }
            }
            finally
            {
                Release(rulesObject);
                Release(policyObject);
            }

            if (!metadataConsistent)
            {
                state.Valid = 0;
                state.AllowedServerMetadata = null;
            }

            return state;
        }

        internal static void CreateRules(IPAddress[] allowedServers)
        {
            AssertFirewallAvailable();
            string blockedIpv4 = BuildIpv4Complement(allowedServers);
            string description = AppConfig.RuleDescriptionPrefix +
                BuildAllowedServerMetadata(allowedServers);

            try
            {
                RemoveRules();
                AddRule(AppConfig.RuleNames[0], "Lan", blockedIpv4, description);
                AddRule(AppConfig.RuleNames[1], "Lan", "::/1,8000::/1", description);
                AddRule(AppConfig.RuleNames[2], "Wireless", blockedIpv4, description);
                AddRule(AppConfig.RuleNames[3], "Wireless", "::/1,8000::/1", description);

                DateTime deadline = DateTime.UtcNow.AddSeconds(3);
                do
                {
                    FirewallRuleState state = GetRuleState();
                    if (state.Valid == AppConfig.RuleNames.Length) return;
                    Thread.Sleep(150);
                }
                while (DateTime.UtcNow < deadline);

                throw new InvalidOperationException("Windows did not activate all four kill-switch firewall rules.");
            }
            catch (Exception setupFailure)
            {
                try
                {
                    RemoveRules();
                }
                catch (Exception cleanupFailure)
                {
                    throw new InvalidOperationException(
                        "Kill-switch setup failed and Windows could not remove every partial rule. " +
                        "Internet may be blocked. Use DISCONNECT + UNLOCK or Emergency Unlock.",
                        new AggregateException(setupFailure, cleanupFailure));
                }

                throw new InvalidOperationException(
                    "Kill-switch setup failed. Partial firewall changes were removed and no VPN connection was changed.",
                    setupFailure);
            }
        }

        internal static void RemoveRules()
        {
            object policyObject = null;
            object rulesObject = null;

            try
            {
                policyObject = Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FwPolicy2", true));
                dynamic policy = policyObject;
                rulesObject = policy.Rules;
                dynamic rules = rulesObject;

                foreach (string name in AppConfig.RuleNames)
                {
                    try { rules.Remove(name); }
                    catch (Exception ex)
                    {
                        if (!IsMissingRule(ex)) throw;
                    }
                }
            }
            finally
            {
                Release(rulesObject);
                Release(policyObject);
            }

            FirewallRuleState remaining = GetStoredRuleState();
            if (remaining.Found != 0)
                throw new InvalidOperationException("Windows did not remove every Swiss Army VPN kill-switch rule.");
        }

        private static void AddRule(
            string name,
            string interfaceType,
            string remoteAddresses,
            string description)
        {
            object policyObject = null;
            object rulesObject = null;
            object ruleObject = null;

            try
            {
                policyObject = Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FwPolicy2", true));
                dynamic policy = policyObject;
                rulesObject = policy.Rules;
                dynamic rules = rulesObject;

                ruleObject = Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FWRule", true));
                dynamic rule = ruleObject;
                rule.Name = name;
                rule.Description = description;
                rule.Grouping = AppConfig.RuleGroup;
                rule.Protocol = ProtocolAny;
                rule.LocalAddresses = "*";
                rule.RemoteAddresses = remoteAddresses;
                rule.Direction = DirectionOutbound;
                rule.InterfaceTypes = interfaceType;
                rule.Profiles = AllProfiles;
                rule.Action = ActionBlock;
                rule.Enabled = true;
                rules.Add(rule);
            }
            finally
            {
                Release(ruleObject);
                Release(rulesObject);
                Release(policyObject);
            }
        }

        private static string BuildIpv4Complement(IPAddress[] addresses)
        {
            ulong[] allowed = addresses
                .Where(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                .Select(ToUInt32)
                .Distinct()
                .OrderBy(v => v)
                .ToArray();

            if (allowed.Length == 0)
                throw new InvalidOperationException("The Swiss Army VPN server did not resolve to a usable IPv4 address.");

            List<string> ranges = new List<string>();
            ulong start = 0;
            foreach (ulong address in allowed)
            {
                if (start < address)
                    ranges.Add(FormatRange(start, address - 1));
                start = address + 1;
            }

            if (start <= uint.MaxValue)
                ranges.Add(FormatRange(start, uint.MaxValue));

            return string.Join(",", ranges);
        }

        private static ulong ToUInt32(IPAddress address)
        {
            byte[] b = address.GetAddressBytes();
            return ((ulong)b[0] << 24) | ((ulong)b[1] << 16) | ((ulong)b[2] << 8) | b[3];
        }

        private static string FromUInt32(ulong value)
        {
            return string.Format("{0}.{1}.{2}.{3}",
                (value >> 24) & 255,
                (value >> 16) & 255,
                (value >> 8) & 255,
                value & 255);
        }

        private static string FormatRange(ulong start, ulong end)
        {
            return start == end ? FromUInt32(start) : FromUInt32(start) + "-" + FromUInt32(end);
        }

        /// <summary>
        /// Creates stable metadata used to prove that each block rule is the exact complement of
        /// the same finite set of allowed VPN-server addresses.
        /// </summary>
        private static string BuildAllowedServerMetadata(IEnumerable<IPAddress> addresses)
        {
            return string.Join(",", addresses
                .Where(a => a != null &&
                    a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                .Select(a => new { Address = a, Numeric = ToUInt32(a) })
                .OrderBy(item => item.Numeric)
                .Select(item => item.Address.ToString())
                .Distinct(StringComparer.Ordinal)
                .ToArray());
        }

        private static bool TryReadAllowedServerMetadata(
            string description,
            out IPAddress[] addresses,
            out string canonicalMetadata)
        {
            addresses = new IPAddress[0];
            canonicalMetadata = null;
            if (string.IsNullOrEmpty(description) ||
                !description.StartsWith(AppConfig.RuleDescriptionPrefix, StringComparison.Ordinal))
                return false;

            string value = description.Substring(AppConfig.RuleDescriptionPrefix.Length);
            try
            {
                addresses = NetworkSafety.ParseValidatedIpv4List(value);
                canonicalMetadata = BuildAllowedServerMetadata(addresses);
                return canonicalMetadata.Length > 0 &&
                    string.Equals(value, canonicalMetadata, StringComparison.Ordinal);
            }
            catch
            {
                addresses = new IPAddress[0];
                canonicalMetadata = null;
                return false;
            }
        }

        private static bool AddressListsEquivalent(string actual, string expected)
        {
            string[] actualTokens = SplitAddressList(actual);
            string[] expectedTokens = SplitAddressList(expected);
            return actualTokens.SequenceEqual(expectedTokens, StringComparer.OrdinalIgnoreCase);
        }

        private static string[] SplitAddressList(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return new string[0];
            return value.Split(',')
                .Select(token => token.Trim())
                .Where(token => token.Length > 0)
                .OrderBy(token => token, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        private static void Release(object value)
        {
            if (value != null && Marshal.IsComObject(value))
            {
                try { Marshal.FinalReleaseComObject(value); }
                catch { }
            }
        }

        private static bool IsMissingRule(Exception ex)
        {
            return ex.HResult == unchecked((int)0x80070002) ||
                   ex.HResult == unchecked((int)0x80070490);
        }
    }
}
