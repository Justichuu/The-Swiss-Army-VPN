using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;

namespace SwissArmyVpn
{
    internal sealed partial class VpnForm : Form
    {
        private sealed class WidgetLayout
        {
            // The eye band is sized from the content width divided by phi squared (352 / 2.618),
            // and every row below it shifts down by the band plus its gap.
            internal readonly Size ClientSize = new Size(418, 545);
            internal readonly Rectangle Title = new Rectangle(33, 24, 352, 31);
            internal readonly Rectangle StatusPrefix = new Rectangle(33, 60, 61, 23);
            internal readonly Rectangle Status = new Rectangle(101, 60, 284, 23);
            internal readonly Rectangle Detail = new Rectangle(33, 86, 352, 21);
            internal readonly Rectangle Eye = new Rectangle(147, 112, 124, 124);
            internal readonly Rectangle Connect = new Rectangle(33, 248, 169, 40);
            internal readonly Rectangle Disconnect = new Rectangle(216, 248, 169, 40);
            internal readonly Rectangle ConnectOnly = new Rectangle(33, 294, 81, 25);
            internal readonly Rectangle ArmOnly = new Rectangle(121, 294, 81, 25);
            internal readonly Rectangle DisconnectOnly = new Rectangle(216, 294, 81, 25);
            internal readonly Rectangle UnlockOnly = new Rectangle(304, 294, 81, 25);
            internal readonly Rectangle ServerLabel = new Rectangle(33, 326, 53, 25);
            internal readonly Rectangle Server = new Rectangle(86, 326, 211, 25);
            internal readonly Rectangle ApplyServer = new Rectangle(304, 326, 81, 25);
            internal readonly Rectangle ServerMode = new Rectangle(33, 352, 168, 22);
            internal readonly Rectangle CurrentServer = new Rectangle(208, 352, 177, 22);
            internal readonly Rectangle AlwaysOnTop = new Rectangle(33, 372, 110, 30);
            internal readonly Rectangle Monitor = new Rectangle(154, 372, 110, 30);
            internal readonly Rectangle Refresh = new Rectangle(275, 372, 110, 30);
            internal readonly Rectangle SignIn = new Rectangle(33, 408, 169, 30);
            internal readonly Rectangle ClearCredentials = new Rectangle(216, 408, 169, 30);
            internal readonly Rectangle Telemetry = new Rectangle(33, 445, 352, 19);
            internal readonly Rectangle Route = new Rectangle(33, 465, 352, 19);
            internal readonly Rectangle Leak = new Rectangle(33, 485, 352, 19);
            internal readonly Rectangle Version = new Rectangle(33, 506, 48, 18);
            internal readonly Rectangle Update = new Rectangle(88, 506, 114, 18);
            internal readonly Rectangle GitHubMark = new Rectangle(216, 507, 16, 16);
            internal readonly Rectangle GitHubName = new Rectangle(236, 506, 149, 18);
        }

        private sealed class VpnActionRequest
        {
            internal Action Execute;
            internal VpnOperation Operation;
            internal string SuccessMessage;
        }

        private sealed class TrafficCounterSample
        {
            internal IntPtr ConnectionHandle;
            internal uint BytesSent;
            internal uint BytesReceived;
            internal uint ConnectDurationMilliseconds;
            internal long Timestamp;
        }

        private sealed class UpdaterHandoffResult
        {
            internal bool Ready;
            internal string FailureMessage;
        }

        private static readonly Color ConnectButtonColor = Color.FromArgb(27, 139, 93);
        private static readonly Color DisconnectButtonColor = Color.FromArgb(177, 63, 68);
        private static readonly Color DisabledButtonColor = Color.FromArgb(63, 67, 76);
        private static readonly WidgetLayout Grid = new WidgetLayout();
        private readonly Image themeBackground;
        private readonly EyeIndicator eyeIndicator;
        private readonly Label statusPrefix;
        private readonly Label statusLabel;
        private readonly Label detailLabel;
        private readonly Label telemetryLabel;
        private readonly Label routeLabel;
        private readonly Label leakLabel;
        private readonly Button connectButton;
        private readonly Button connectOnlyButton;
        private readonly Button armOnlyButton;
        private readonly Button disconnectButton;
        private readonly Button disconnectOnlyButton;
        private readonly Button unlockOnlyButton;
        private readonly Button signInButton;
        private readonly Button clearCredentialsButton;
        private readonly Button refreshButton;
        private readonly Button applyServerButton;
        private readonly ComboBox serverComboBox;
        private readonly ComboBox serverModeCombo;
        private readonly Label currentServerLabel;
        private readonly LinkLabel updateLink;
        private readonly CheckBox topMostCheck;
        private readonly CheckBox monitorCheck;
        private readonly ToolStripMenuItem trayConnectItem;
        private readonly ToolStripMenuItem trayConnectOnlyItem;
        private readonly ToolStripMenuItem trayArmOnlyItem;
        private readonly ToolStripMenuItem trayDisconnectItem;
        private readonly ToolStripMenuItem trayDisconnectOnlyItem;
        private readonly ToolStripMenuItem trayUnlockOnlyItem;
        private readonly ToolStripMenuItem traySignInItem;
        private readonly ToolStripMenuItem trayClearCredentialsItem;
        private readonly ToolStripMenuItem trayUpdateItem;
        private readonly NotifyIcon trayIcon;
        private readonly System.Windows.Forms.Timer timer;
        private readonly ToolTip toolTips;
        private readonly Dictionary<Control, string> controlToolTipText;
        private string lastTrayStatus = "Starting";
        private const int VisibleMonitoringIntervalMilliseconds = 1000;
        private const int BackgroundMonitoringIntervalMilliseconds = 5000;
        private static readonly TimeSpan ProtectionRefreshInterval = TimeSpan.FromSeconds(5);
        private static readonly TimeSpan ProtectionFreshnessWindow = TimeSpan.FromSeconds(7);
        private static readonly TimeSpan ConnectionFreshnessWindow = TimeSpan.FromSeconds(2);
        private static readonly TimeSpan PingInterval = TimeSpan.FromSeconds(5);
        private static readonly TimeSpan PingFreshnessWindow = TimeSpan.FromSeconds(12);
        private static readonly TimeSpan LeakProbeInterval = TimeSpan.FromSeconds(60);
        private readonly object monitoringSync = new object();
        private WidgetState monitoredState;
        private DateTime monitoredStateObservedUtc = DateTime.MinValue;
        private DateTime nextStateRefreshUtc = DateTime.MinValue;
        private TrafficCounterSample previousTrafficSample;
        private double monitoredDownloadMbps;
        private double monitoredUploadMbps;
        private bool monitoredTrafficReady;
        private bool monitoredConnectionVerified;
        private DateTime monitoredConnectionObservedUtc = DateTime.MinValue;
        private bool monitoredPingAvailable;
        private bool monitoredPingSucceeded;
        private long monitoredPingMilliseconds;
        private DateTime monitoredPingObservedUtc = DateTime.MinValue;
        private DateTime nextPingAllowedUtc = DateTime.MinValue;
        private LeakMonitorSnapshot leakMonitorSnapshot = LeakMonitorSnapshot.Create(LeakCheckState.Disabled);
        private DateTime nextLeakProbeAllowedUtc = DateTime.MinValue;
        private CancellationTokenSource leakProbeCancellation;
        private long protectionGeneration;
        private long monitoringEpoch;
        private int monitoringWorkerActive;
        private int pingWorkerActive;
        private int leakProbeWorkerActive;
        private int forceStateRefreshRequested;
        private int monitoringUiUpdatePending;
        private int monitoringStateUiRefreshRequested;
        private long monitoringStateUiRefreshEpoch;
        private volatile bool monitoringEnabled;
        private volatile bool monitoringStopped;
        private volatile bool monitoringPausedForAction;
        private Control lastDisabledToolTipControl;
        private VpnOperation currentOperation = VpnOperation.None;
        private UpdateCheckState updateCheckState = UpdateCheckState.Idle;
        private bool updaterHandoffStarted;
        private readonly WidgetState previewState;

        private bool IsActionRunning
        {
            get { return currentOperation != VpnOperation.None; }
        }
    }
}
