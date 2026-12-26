using System;

namespace SwissArmyVpn
{
    internal enum UpdateCheckState
    {
        Idle,
        Checking,
        AwaitingConfirmation,
        Preparing,
        Starting,
        Failed
    }

    internal sealed class GitHubReleaseInfo
    {
        internal string TagName;
        internal string VersionText;
        internal Version Version;
        internal bool Immutable;
        internal string GitHubCliPath;
    }

    internal sealed class ProcessResult
    {
        internal int ExitCode;
        internal string StandardOutput;
        internal string StandardError;
    }

    internal enum UpdateRecoveryLaunchState
    {
        None,
        Started,
        Failed
    }

    internal sealed class UpdateRecoveryLaunchResult
    {
        internal UpdateRecoveryLaunchState State;
        internal string ErrorMessage;
    }
}
