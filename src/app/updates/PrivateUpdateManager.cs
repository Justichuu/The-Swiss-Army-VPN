using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace SwissArmyVpn
{
    /// <summary>
    /// Locates GitHub CLI and reads private release metadata without exposing or copying its token.
    /// All calls are direct child processes; no command shell is involved.
    /// </summary>
    internal static class PrivateUpdateManager
    {
        private const int AuthenticationTimeoutMilliseconds = 15000;
        private const int ReleaseTimeoutMilliseconds = 30000;
        private const int MaximumCapturedCharacters = 65536;

        internal static GitHubReleaseInfo CheckLatestRelease()
        {
            string githubCli = FindGitHubCli();
            if (githubCli == null)
            {
                throw new InvalidOperationException(
                    "A system-wide GitHub CLI is not installed. Install it with winget install --id GitHub.cli, " +
                    "reopen Swiss Army VPN, then try again.");
            }

            ProcessResult cliVersion = RunProcess(
                githubCli,
                new[] { "--version" },
                AuthenticationTimeoutMilliseconds);
            Match cliVersionMatch = Regex.Match(
                cliVersion.StandardOutput ?? string.Empty,
                @"(?m)^gh version (\d+)\.(\d+)\.(\d+)",
                RegexOptions.CultureInvariant);
            Version parsedCliVersion;
            if (cliVersion.ExitCode != 0 || !cliVersionMatch.Success ||
                !Version.TryParse(
                    cliVersionMatch.Groups[1].Value + "." +
                    cliVersionMatch.Groups[2].Value + "." +
                    cliVersionMatch.Groups[3].Value,
                    out parsedCliVersion) ||
                parsedCliVersion < new Version(2, 96, 0))
            {
                throw new InvalidOperationException(
                    "GitHub CLI 2.96 or newer is required. Update it with winget upgrade --id GitHub.cli, " +
                    "reopen Swiss Army VPN, then try again.");
            }

            ProcessResult authentication;
            try
            {
                authentication = RunProcess(
                    githubCli,
                    new[] { "auth", "status", "--active", "--hostname", "github.com" },
                    AuthenticationTimeoutMilliseconds);
            }
            catch (System.TimeoutException)
            {
                throw new InvalidOperationException(
                    "GitHub did not respond in time. Check the VPN or internet connection, then try again.");
            }

            if (authentication.ExitCode != 0)
            {
                throw new InvalidOperationException(
                    "GitHub CLI is not signed in. Open PowerShell, run gh auth login, and sign in with an " +
                    "account that can access the private repository.");
            }

            const string query =
                "(.tag_name // \"\") + \"|\" + ((.immutable // false) | tostring) + \"|\" + " +
                "((.draft // false) | tostring) + \"|\" + ((.prerelease // false) | tostring)";
            ProcessResult release;
            try
            {
                release = RunProcess(
                    githubCli,
                    new[]
                    {
                        "api",
                        "--hostname", "github.com",
                        "repos/" + AppConfig.GitHubRepository + "/releases/latest",
                        "--jq", query
                    },
                    ReleaseTimeoutMilliseconds);
            }
            catch (System.TimeoutException)
            {
                throw new InvalidOperationException(
                    "GitHub did not respond in time. Check the VPN or internet connection, then try again.");
            }

            if (release.ExitCode != 0)
            {
                throw new InvalidOperationException(
                    "GitHub could not read the private release. Make sure this GitHub account has access to " +
                    AppConfig.GitHubRepository + ", then try again.");
            }

            string[] fields = (release.StandardOutput ?? string.Empty).Trim().Split('|');
            if (fields.Length != 4 ||
                !string.Equals(fields[2], "false", StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(fields[3], "false", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    "GitHub did not return a normal published release. Nothing was downloaded.");
            }

            // Releases before the four-part scheme are still tagged v1.2.3, so the fourth
            // segment stays optional and defaults to zero when a tag omits it.
            Match tag = Regex.Match(
                fields[0],
                @"^v(\d+)\.(\d+)\.(\d+)(?:\.(\d+))?$",
                RegexOptions.CultureInvariant);
            if (!tag.Success)
            {
                throw new InvalidOperationException(
                    "The latest release tag is not a supported version number. Expected v1.2.3.4. Nothing was downloaded.");
            }
            if (!string.Equals(fields[1], "true", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    "The latest release is not locked against changes. Update stopped safely. " +
                    "Ask Justichuu to publish an immutable release.");
            }

            string versionText = string.Format(
                System.Globalization.CultureInfo.InvariantCulture,
                "{0}.{1}.{2}.{3}",
                tag.Groups[1].Value,
                tag.Groups[2].Value,
                tag.Groups[3].Value,
                tag.Groups[4].Success ? tag.Groups[4].Value : "0");
            Version version;
            if (!Version.TryParse(versionText, out version))
                throw new InvalidOperationException("The latest release version could not be read safely.");

            return new GitHubReleaseInfo
            {
                TagName = fields[0],
                VersionText = versionText,
                Version = version,
                Immutable = string.Equals(fields[1], "true", StringComparison.OrdinalIgnoreCase),
                GitHubCliPath = githubCli
            };
        }

        internal static string QuoteArgument(string value)
        {
            if (value == null) throw new ArgumentNullException("value");
            if (value.Length == 0) return "\"\"";
            if (value.IndexOfAny(new[] { ' ', '\t', '\n', '\v', '\"' }) < 0) return value;

            StringBuilder quoted = new StringBuilder();
            quoted.Append('\"');
            int backslashes = 0;
            foreach (char character in value)
            {
                if (character == '\\')
                {
                    backslashes++;
                    continue;
                }

                if (character == '\"')
                {
                    quoted.Append('\\', (backslashes * 2) + 1);
                    quoted.Append('\"');
                }
                else
                {
                    quoted.Append('\\', backslashes);
                    quoted.Append(character);
                }
                backslashes = 0;
            }
            quoted.Append('\\', backslashes * 2);
            quoted.Append('\"');
            return quoted.ToString();
        }

        private static string FindGitHubCli()
        {
            List<string> candidates = new List<string>();
            AddCandidate(candidates, Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "GitHub CLI", "gh.exe"));
            AddCandidate(candidates, Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                "GitHub CLI", "gh.exe"));
            return candidates.FirstOrDefault(File.Exists);
        }

        private static void AddCandidate(List<string> candidates, string candidate)
        {
            if (string.IsNullOrWhiteSpace(candidate)) return;
            if (!Path.IsPathRooted(candidate) || candidate.StartsWith("\\\\", StringComparison.Ordinal)) return;
            if (!candidates.Contains(candidate, StringComparer.OrdinalIgnoreCase)) candidates.Add(candidate);
        }

        private static ProcessResult RunProcess(string fileName, IEnumerable<string> arguments, int timeoutMilliseconds)
        {
            if (string.IsNullOrWhiteSpace(fileName)) throw new ArgumentException("Program path is required.", "fileName");
            if (arguments == null) throw new ArgumentNullException("arguments");

            ProcessStartInfo startInfo = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = string.Join(" ", arguments.Select(QuoteArgument).ToArray()),
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            foreach (string variableName in new[] { "GH_TOKEN", "GITHUB_TOKEN", "GH_HOST", "GH_REPO", "GH_CONFIG_DIR" })
                startInfo.EnvironmentVariables.Remove(variableName);
            StringBuilder standardOutput = new StringBuilder();
            StringBuilder standardError = new StringBuilder();
            object outputLock = new object();

            using (Process process = new Process { StartInfo = startInfo })
            {
                process.OutputDataReceived += delegate(object sender, DataReceivedEventArgs e)
                {
                    if (e.Data == null) return;
                    lock (outputLock)
                    {
                        if (standardOutput.Length < MaximumCapturedCharacters)
                            standardOutput.AppendLine(e.Data.Substring(
                                0,
                                Math.Min(e.Data.Length, MaximumCapturedCharacters - standardOutput.Length)));
                    }
                };
                process.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs e)
                {
                    if (e.Data == null) return;
                    lock (outputLock)
                    {
                        if (standardError.Length < MaximumCapturedCharacters)
                            standardError.AppendLine(e.Data.Substring(
                                0,
                                Math.Min(e.Data.Length, MaximumCapturedCharacters - standardError.Length)));
                    }
                };

                if (!process.Start()) throw new InvalidOperationException("GitHub CLI could not start.");
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                if (!process.WaitForExit(timeoutMilliseconds))
                {
                    try { process.Kill(); }
                    catch (InvalidOperationException) { }
                    process.WaitForExit();
                    throw new System.TimeoutException();
                }
                process.WaitForExit();
                lock (outputLock)
                {
                    return new ProcessResult
                    {
                        ExitCode = process.ExitCode,
                        StandardOutput = standardOutput.ToString(),
                        StandardError = standardError.ToString()
                    };
                }
            }
        }
    }
}
