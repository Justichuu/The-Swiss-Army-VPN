using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Globalization;
using System.Linq;
using Microsoft.Win32;
using System.Net;
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyTitle("Swiss Army VPN")]
[assembly: System.Reflection.AssemblyDescription("Swiss Army VPN kill-switch widget")]
[assembly: System.Reflection.AssemblyCompany("Justichuu")]
[assembly: System.Reflection.AssemblyProduct("Swiss Army VPN")]
[assembly: System.Reflection.AssemblyCopyright("Copyright 2026 Justichuu")]
[assembly: System.Reflection.AssemblyVersion("1.5.1.0")]
[assembly: System.Reflection.AssemblyFileVersion("1.5.1.0")]
[assembly: System.Reflection.AssemblyInformationalVersion("1.5.1.0")]

namespace SwissArmyVpn
{
    internal enum ServerSelectionMode
    {
        SwissNordVpn,
        AnyNordVpn,
        BringYourOwn
    }

    internal static class AppConfig
    {
        internal const string VpnName = "Swiss Army VPN";
        internal const string RuleGroup = "Swiss Army VPN Kill Switch";
        internal const string Publisher = "Justichuu";
        // The project handle changed because I got bored; keep the old publisher only for safe upgrades.
        internal const string LegacyPublisher = "Jaye";
        internal const string DefaultServer = "ch221.nordvpn.com";
        internal const string CurrentVersion = "1.5.1.0";
        internal const string GitHubRepository = "Justichuu/The-Swiss-Army-VPN";
        internal const string GitHubProfileUrl = "https://github.com/Justichuu";
        internal const string RepositoryUrl = "https://github.com/Justichuu/The-Swiss-Army-VPN";
        internal const string GitHubIssuesUrl = "https://github.com/Justichuu/The-Swiss-Army-VPN/issues";
        internal const string GitHubReleasesUrl = "https://github.com/Justichuu/The-Swiss-Army-VPN/releases";
        internal const string GitHubSecurityUrl = "https://github.com/Justichuu/The-Swiss-Army-VPN/security/advisories";
        internal const string UpdateScriptName = "Update Swiss Army VPN.ps1";
        internal const string ServerSwitcherScriptName = "Switch Swiss Army VPN Server.ps1";
        internal const string RuleDescriptionPrefix =
            "Swiss Army VPN fail-closed rule. Allowed server IPv4 addresses: ";

        internal static readonly string[] RuleNames =
        {
            "Swiss Army VPN Kill Switch - Wired IPv4",
            "Swiss Army VPN Kill Switch - Wired IPv6",
            "Swiss Army VPN Kill Switch - Wireless IPv4",
            "Swiss Army VPN Kill Switch - Wireless IPv6"
        };

        internal static string ServerHost
        {
            get
            {
                string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "VPN Server.txt");
                if (!File.Exists(path)) return DefaultServer;
                string value = File.ReadAllText(path).Trim();
                return value.Length == 0 ? DefaultServer : value;
            }
        }

        internal static string[] SwissServerPool
        {
            get
            {
                string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "VPN Servers.txt");
                if (!File.Exists(path)) return new[] { DefaultServer };
                return File.ReadAllLines(path)
                    .Select(value => value.Trim().ToLowerInvariant())
                    .Where(NetworkSafety.IsSwissNordVpnHostname)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(value => value, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
        }

        internal static bool AllowAnyNordVpnServer
        {
            get { return ServerMode == ServerSelectionMode.AnyNordVpn; }
        }

        /// <summary>
        /// Swiss-only, any official NordVPN country, or bring-your-own IKEv2 endpoint.
        /// Bring-your-own wins if both registry values were ever set.
        /// </summary>
        internal static ServerSelectionMode ServerMode
        {
            get
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Justichuu\Swiss Army VPN"))
                {
                    if (key == null) return ServerSelectionMode.SwissNordVpn;
                    if (Convert.ToInt32(key.GetValue("BringYourOwnConnect", 0), CultureInfo.InvariantCulture) == 1)
                        return ServerSelectionMode.BringYourOwn;
                    if (Convert.ToInt32(key.GetValue("AllowAnyNordVpnServer", 0), CultureInfo.InvariantCulture) == 1)
                        return ServerSelectionMode.AnyNordVpn;
                    return ServerSelectionMode.SwissNordVpn;
                }
            }
            set
            {
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(@"Software\Justichuu\Swiss Army VPN"))
                {
                    if (key == null) throw new InvalidOperationException("Windows could not save the server selection mode.");
                    key.SetValue(
                        "BringYourOwnConnect",
                        value == ServerSelectionMode.BringYourOwn ? 1 : 0,
                        RegistryValueKind.DWord);
                    key.SetValue(
                        "AllowAnyNordVpnServer",
                        value == ServerSelectionMode.AnyNordVpn ? 1 : 0,
                        RegistryValueKind.DWord);
                }
            }
        }

        internal static bool IsSupportedPublisher(string value)
        {
            return string.Equals(value, Publisher, StringComparison.Ordinal) ||
                string.Equals(value, LegacyPublisher, StringComparison.Ordinal);
        }
    }

    internal sealed class WidgetState
    {
        internal bool Connected;
        internal bool ConnectionAmbiguous;
        internal IntPtr ConnectionHandle;
        internal uint TunnelInterfaceIndex;
        internal bool KillSwitchActive;
        internal bool KillSwitchIncomplete;
        internal bool FirewallProtectionOff;
        internal bool ManagedRulesPresent;
        internal WidgetDisplayState? PreviewDisplayState;
        internal bool PreviewTelemetryAvailable;
        internal long PreviewLatencyMilliseconds;
        internal double PreviewDownloadMbps;
        internal double PreviewUploadMbps;
        internal string Error;
    }

    internal enum WidgetDisplayState
    {
        Disconnected,
        Connecting,
        ConnectingOnly,
        ArmingOnly,
        PreparingSignIn,
        Disconnecting,
        DisconnectingOnly,
        UnlockingOnly,
        Protected,
        ConnectedWithoutProtection,
        InternetBlocked,
        ProtectionIncomplete,
        FirewallProtectionOff,
        Unavailable
    }

    internal enum VpnOperation
    {
        None,
        Connect,
        ConnectOnly,
        ArmOnly,
        PrepareSignIn,
        Disconnect,
        DisconnectOnly,
        UnlockOnly,
        ClearCredentials,
        ChangeServer,
        CheckingUpdate,
        AwaitingUpdateConfirmation,
        PreparingUpdate,
        StartingUpdate
    }

    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            string previewName = GetArgument(args, "--preview-state");
            string previewOutput = GetArgument(args, "--preview-output");
            if (!string.IsNullOrEmpty(previewName) && !string.IsNullOrEmpty(previewOutput))
            {
                WidgetState preview = CreatePreview(previewName);
                using (VpnForm form = new VpnForm(preview))
                    form.RenderPreview(Path.GetFullPath(previewOutput));
                return;
            }

            if (args.Length == 2 && string.Equals(args[0], "--diagnostic-output", StringComparison.OrdinalIgnoreCase))
            {
                RunDiagnostics(args[1]);
                return;
            }

            if (args.Length > 0 && string.Equals(args[0], "--firewall-arm", StringComparison.OrdinalIgnoreCase))
            {
                RunAdministratorHelper(delegate
                {
                    if (args.Length != 2) throw new InvalidOperationException("The firewall helper received invalid arguments.");
                    FirewallManager.CreateRules(NetworkSafety.ParseValidatedIpv4List(args[1]));
                });
                return;
            }

            if (args.Length > 0 && string.Equals(args[0], "--firewall-remove", StringComparison.OrdinalIgnoreCase))
            {
                RunAdministratorHelper(FirewallManager.RemoveRules);
                return;
            }

            if (args.Length > 0 && string.Equals(args[0], "--clear-default-credentials", StringComparison.OrdinalIgnoreCase))
            {
                RunAdministratorHelper(delegate { RasManager.ClearDefaultCredentials(AppConfig.VpnName); });
                return;
            }

            UpdateRecoveryLaunchResult recovery = PrivateUpdateRecoveryManager.StartPendingRecovery();
            if (recovery.State == UpdateRecoveryLaunchState.Started) return;
            if (recovery.State == UpdateRecoveryLaunchState.Failed)
            {
                MessageBox.Show(
                    recovery.ErrorMessage,
                    "Swiss Army VPN Update Recovery",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
                return;
            }

            try
            {
                bool created;
                using (Mutex instance = new Mutex(
                    true,
                    "Global\\SwissArmyVPNWidget-9F71DB12",
                    out created))
                {
                    if (!created)
                    {
                        MessageBox.Show(
                            "Swiss Army VPN is already running in this or another Windows session. " +
                            "Use its system-tray icon or close that copy first.",
                            "Swiss Army VPN",
                            MessageBoxButtons.OK,
                            MessageBoxIcon.Information);
                        return;
                    }

                    using (VpnForm form = new VpnForm(null))
                        Application.Run(form);
                }
            }
            catch (UnauthorizedAccessException)
            {
                ShowInstanceCoordinationError();
            }
            catch (WaitHandleCannotBeOpenedException)
            {
                ShowInstanceCoordinationError();
            }
            catch (IOException)
            {
                ShowInstanceCoordinationError();
            }
        }

        private static void ShowInstanceCoordinationError()
        {
            MessageBox.Show(
                "Windows could not coordinate Swiss Army VPN across user sessions. Another user may already have it " +
                "open. Close the other copy or sign out of the other session, then try again.",
                "Swiss Army VPN Could Not Start",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }

        private static void RunAdministratorHelper(Action action)
        {
            if (!IsAdministrator())
            {
                Environment.ExitCode = 2;
                return;
            }

            try
            {
                action();
                Environment.ExitCode = 0;
            }
            catch
            {
                Environment.ExitCode = 2;
            }
        }

        private static void RunDiagnostics(string outputPath)
        {
            List<string> lines = new List<string>();
            try
            {
                FirewallManager.AssertFirewallAvailable();
                FirewallRuleState rules = FirewallManager.GetRuleState();
                List<RasConnection> connections = RasManager.GetConnections();
                IPAddress[] addresses = NetworkSafety.ResolveAndValidateServer(AppConfig.ServerHost);
                lines.Add("RESULT: PASS");
                lines.Add("PROCESS: " + Process.GetCurrentProcess().ProcessName + ".exe");
                lines.Add("FIREWALL: RUNNING AND ENABLED");
                lines.Add("MANAGED RULES FOUND: " + rules.Found);
                lines.Add("MANAGED RULES VALID: " + rules.Valid);
                lines.Add("VPN CONNECTED: " + connections.Any(c => string.Equals(c.Name, AppConfig.VpnName, StringComparison.OrdinalIgnoreCase)));
                lines.Add("ACTIVE RAS CONNECTIONS: " + connections.Count);
                lines.Add("SERVER: " + AppConfig.ServerHost);
                lines.Add("SERVER IPV4 COUNT: " + addresses.Length);
            }
            catch (Exception ex)
            {
                lines.Add("RESULT: FAIL");
                lines.Add("ERROR: " + ex.Message.Replace("\r", " ").Replace("\n", " "));
                Environment.ExitCode = 2;
            }

            File.WriteAllLines(Path.GetFullPath(outputPath), lines.ToArray());
        }

        private static bool IsAdministrator()
        {
            WindowsIdentity identity = WindowsIdentity.GetCurrent();
            WindowsPrincipal principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }

        private static string GetArgument(string[] args, string name)
        {
            for (int i = 0; i + 1 < args.Length; i++)
                if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase)) return args[i + 1];
            return null;
        }

        private static WidgetState CreatePreview(string name)
        {
            switch (name.ToLowerInvariant())
            {
                case "disconnected": return new WidgetState();
                case "connecting": return new WidgetState { PreviewDisplayState = WidgetDisplayState.Connecting };
                case "protected": return new WidgetState { Connected = true, KillSwitchActive = true };
                case "working": return CreateWorkingPreview(24, 84.6, 18.2);
                case "unprotected": return new WidgetState { Connected = true };
                case "blocked": return new WidgetState { KillSwitchActive = true };
                case "incomplete": return new WidgetState { KillSwitchIncomplete = true };
                case "firewalloff": return new WidgetState
                {
                    FirewallProtectionOff = true,
                    ManagedRulesPresent = true,
                    KillSwitchIncomplete = true
                };
                case "error": return new WidgetState { Error = "Windows could not read the VPN or firewall status." };
                default: throw new ArgumentException("Unknown preview state: " + name);
            }
        }

        /// <summary>
        /// Creates a protected documentation-preview state with representative live-monitor values.
        /// These values are visual examples only and never enter the live monitoring path.
        /// </summary>
        private static WidgetState CreateWorkingPreview(long latencyMilliseconds, double downloadMbps, double uploadMbps)
        {
            return new WidgetState
            {
                Connected = true,
                KillSwitchActive = true,
                PreviewTelemetryAvailable = true,
                PreviewLatencyMilliseconds = latencyMilliseconds,
                PreviewDownloadMbps = downloadMbps,
                PreviewUploadMbps = uploadMbps
            };
        }

    }
}
