using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace SwissArmyVpn
{
    /// <summary>
    /// Detects a protected update journal before the normal widget opens. Recovery runs in the
    /// installed PowerShell helper after this process exits, so even the executable can be restored.
    /// </summary>
    internal static class PrivateUpdateRecoveryManager
    {
        internal static UpdateRecoveryLaunchResult StartPendingRecovery()
        {
            try
            {
                string stateDirectory = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                    AppConfig.VpnName);
                string journalPath = Path.Combine(stateDirectory, "update-journal.json");
                string previousJournalPath = Path.Combine(stateDirectory, "update-journal.previous.json");
                if (!File.Exists(journalPath) && !File.Exists(previousJournalPath))
                    return new UpdateRecoveryLaunchResult { State = UpdateRecoveryLaunchState.None };

                string statePath = Path.Combine(stateDirectory, "install-state.json");
                if (!Directory.Exists(stateDirectory) || !File.Exists(statePath))
                    throw new InvalidOperationException("Update recovery data is incomplete. Ask Justichuu for help.");
                AssertNormalPath(stateDirectory, true);
                AssertNormalPath(statePath, false);

                string state = File.ReadAllText(statePath);
                string installDirectory = Path.GetFullPath(ReadJsonStringProperty(state, "InstallDirectory")).TrimEnd('\\');
                string runningDirectory = Path.GetFullPath(AppDomain.CurrentDomain.BaseDirectory).TrimEnd('\\');
                if (!string.Equals(installDirectory, runningDirectory, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(Path.GetFileName(installDirectory), AppConfig.VpnName, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException(
                        "Update recovery must be started by the installed Swiss Army VPN app.");
                }

                string root = Path.GetPathRoot(installDirectory);
                DriveInfo drive = new DriveInfo(root);
                if (!drive.IsReady || drive.DriveType != DriveType.Fixed)
                    throw new InvalidOperationException("The installed app is not on a ready local fixed drive.");
                AssertNormalPath(installDirectory, true);

                string updateScript = Path.Combine(installDirectory, AppConfig.UpdateScriptName);
                AssertNormalPath(updateScript, false);
                string powershell = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                    "System32", "WindowsPowerShell", "v1.0", "powershell.exe");
                if (!File.Exists(powershell))
                    throw new InvalidOperationException("Windows PowerShell is unavailable, so update recovery could not start.");

                using (Process current = Process.GetCurrentProcess())
                {
                    string[] arguments =
                    {
                        "-NoProfile",
                        "-ExecutionPolicy", "Bypass",
                        "-WindowStyle", "Hidden",
                        "-File", updateScript,
                        "-RecoverOnly",
                        "-ParentProcessId", current.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        "-ParentProcessStartTimeUtcTicks", current.StartTime.ToUniversalTime().Ticks.ToString(
                            System.Globalization.CultureInfo.InvariantCulture)
                    };
                    ProcessStartInfo startInfo = new ProcessStartInfo
                    {
                        FileName = powershell,
                        Arguments = string.Join(
                            " ",
                            arguments.Select(PrivateUpdateManager.QuoteArgument).ToArray()),
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        WindowStyle = ProcessWindowStyle.Hidden,
                        WorkingDirectory = installDirectory
                    };
                    using (Process recovery = Process.Start(startInfo))
                    {
                        if (recovery == null)
                            throw new InvalidOperationException("Windows did not start update recovery.");
                    }
                }
                return new UpdateRecoveryLaunchResult { State = UpdateRecoveryLaunchState.Started };
            }
            catch (Exception ex)
            {
                return new UpdateRecoveryLaunchResult
                {
                    State = UpdateRecoveryLaunchState.Failed,
                    ErrorMessage = string.IsNullOrWhiteSpace(ex.Message)
                        ? "Windows could not start update recovery. Ask Justichuu for help."
                        : ex.Message
                };
            }
        }

        private static void AssertNormalPath(string path, bool directory)
        {
            bool exists = directory ? Directory.Exists(path) : File.Exists(path);
            if (!exists || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("Update recovery found a missing or linked protected path.");
        }

        private static string ReadJsonStringProperty(string json, string propertyName)
        {
            Match match = Regex.Match(
                json ?? string.Empty,
                "\\\"" + Regex.Escape(propertyName) + "\\\"\\s*:\\s*\\\"(?<value>(?:\\\\.|[^\\\"])*)\\\"",
                RegexOptions.CultureInvariant);
            if (!match.Success)
                throw new InvalidOperationException("Update recovery could not read the installed app location.");
            return Regex.Unescape(match.Groups["value"].Value);
        }
    }
}
