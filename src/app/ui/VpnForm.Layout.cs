using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace SwissArmyVpn
{
    internal sealed partial class VpnForm
    {
        internal VpnForm(WidgetState preview)
        {
            previewState = preview;
            Text = "Swiss Army VPN";
            AutoScaleDimensions = new SizeF(96f, 96f);
            AutoScaleMode = AutoScaleMode.Dpi;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            ClientSize = Grid.ClientSize;
            themeBackground = LoadThemeBackground(Grid.ClientSize);
            StartPosition = FormStartPosition.Manual;
            MaximizeBox = false;
            MinimizeBox = true;
            BackColor = Color.FromArgb(24, 26, 31);
            ForeColor = Color.WhiteSmoke;
            Font = new Font("Segoe UI", 9f);
            ShowInTaskbar = true;
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            controlToolTipText = new Dictionary<Control, string>();
            toolTips = new ToolTip
            {
                AutoPopDelay = 5000,
                InitialDelay = 350,
                ReshowDelay = 100,
                ShowAlways = true
            };
            Label title = new Label
            {
                Text = "SWISS ARMY VPN",
                Font = new Font("Segoe UI Semibold", 14f),
                ForeColor = Color.FromArgb(235, 238, 244),
                BackColor = Color.Transparent,
                AutoSize = false,
                TextAlign = ContentAlignment.MiddleCenter,
                Bounds = Grid.Title
            };
            Controls.Add(title);

            eyeIndicator = new EyeIndicator { Bounds = Grid.Eye };
            if (preview != null) eyeIndicator.FreezeLid();
            Controls.Add(eyeIndicator);
            RegisterToolTip(title, "Swiss Army VPN controls.");

            statusPrefix = new Label
            {
                Text = "STATUS:",
                Font = new Font("Segoe UI Semibold", 10f),
                BackColor = Color.Transparent,
                AutoSize = false,
                TextAlign = ContentAlignment.MiddleLeft,
                Bounds = Grid.StatusPrefix
            };
            Controls.Add(statusPrefix);
            RegisterToolTip(statusPrefix, "Current VPN and kill-switch state.");

            statusLabel = new Label
            {
                Font = new Font("Segoe UI Semibold", 10f),
                BackColor = Color.Transparent,
                AutoSize = false,
                AutoEllipsis = true,
                TextAlign = ContentAlignment.MiddleLeft,
                Bounds = Grid.Status
            };
            Controls.Add(statusLabel);
            RegisterToolTip(statusLabel, "Current VPN and kill-switch state.");

            detailLabel = new Label
            {
                ForeColor = Color.FromArgb(170, 176, 188),
                BackColor = Color.Transparent,
                AutoSize = false,
                AutoEllipsis = true,
                TextAlign = ContentAlignment.MiddleCenter,
                Bounds = Grid.Detail
            };
            Controls.Add(detailLabel);
            RegisterToolTip(detailLabel, "A short explanation of the current state.");

            connectButton = NewButton(
                "CONNECT + ARM",
                Grid.Connect.Location,
                ConnectButtonColor,
                Grid.Connect.Size);
            disconnectButton = NewButton(
                "DISCONNECT + UNLOCK",
                Grid.Disconnect.Location,
                DisconnectButtonColor,
                Grid.Disconnect.Size);
            Controls.Add(connectButton);
            Controls.Add(disconnectButton);
            RegisterToolTip(connectButton, "Arm protection, then connect the VPN.");
            RegisterToolTip(disconnectButton, "Disconnect the VPN, then restore normal internet.");

            connectOnlyButton = NewSmallButton(
                "CONNECT", Grid.ConnectOnly.Location, Grid.ConnectOnly.Size, ConnectButtonColor);
            armOnlyButton = NewSmallButton(
                "ARM", Grid.ArmOnly.Location, Grid.ArmOnly.Size, ConnectButtonColor);
            disconnectOnlyButton = NewSmallButton(
                "DISCONNECT", Grid.DisconnectOnly.Location, Grid.DisconnectOnly.Size, DisconnectButtonColor);
            unlockOnlyButton = NewSmallButton(
                "UNLOCK", Grid.UnlockOnly.Location, Grid.UnlockOnly.Size, DisconnectButtonColor);
            Controls.Add(connectOnlyButton);
            Controls.Add(armOnlyButton);
            Controls.Add(disconnectOnlyButton);
            Controls.Add(unlockOnlyButton);
            RegisterToolTip(connectOnlyButton, "Connect without changing kill-switch protection.");
            RegisterToolTip(armOnlyButton, "Arm protection without connecting. If the VPN dies, normal internet dies with it. Fair is fair.");
            RegisterToolTip(disconnectOnlyButton, "Disconnect without unlocking. Drops the tunnel. The kill switch keeps the internet hostage.");
            RegisterToolTip(unlockOnlyButton, "Remove the kill switch without disconnecting.");

            Label serverLabel = new Label
            {
                Text = "SERVER",
                Font = new Font("Segoe UI Semibold", 8f),
                ForeColor = Color.FromArgb(225, 228, 235),
                BackColor = Color.Transparent,
                AutoSize = false,
                TextAlign = ContentAlignment.MiddleLeft,
                Bounds = Grid.ServerLabel
            };
            serverComboBox = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDown,
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 8.5f),
                Bounds = Grid.Server,
                MaxDropDownItems = 12
            };
            serverComboBox.Items.AddRange(AppConfig.SwissServerPool.Cast<object>().ToArray());
            serverComboBox.Text = AppConfig.ServerHost;
            applyServerButton = NewSmallButton(
                "APPLY", Grid.ApplyServer.Location, Grid.ApplyServer.Size, Color.FromArgb(55, 89, 144));
            serverModeCombo = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 8f),
                Bounds = Grid.ServerMode
            };
            serverModeCombo.Items.AddRange(new object[]
            {
                ServerModeLabel(ServerSelectionMode.SwissNordVpn),
                ServerModeLabel(ServerSelectionMode.AnyNordVpn),
                ServerModeLabel(ServerSelectionMode.BringYourOwn)
            });
            serverModeCombo.SelectedItem = ServerModeLabel(ReadServerSelectionMode());
            currentServerLabel = new Label
            {
                Text = "CURRENT: " + AppConfig.ServerHost,
                Font = new Font("Segoe UI Semibold", 8f),
                ForeColor = Color.FromArgb(184, 190, 201),
                BackColor = Color.Transparent,
                AutoSize = false,
                AutoEllipsis = true,
                TextAlign = ContentAlignment.MiddleRight,
                Bounds = Grid.CurrentServer
            };
            Controls.Add(serverLabel);
            Controls.Add(serverComboBox);
            Controls.Add(applyServerButton);
            Controls.Add(serverModeCombo);
            Controls.Add(currentServerLabel);
            RegisterToolTip(serverLabel, "The VPN server used by the Windows VPN profile and kill switch.");
            RegisterToolTip(
                serverComboBox,
                "Choose a Swiss server, type an official NordVPN hostname, or enter any IKEv2 hostname or IPv4.");
            RegisterToolTip(applyServerButton, "Validate and apply this server to the VPN profile.");
            RegisterToolTip(
                serverModeCombo,
                "Swiss: ch servers only. Any NordVPN: official numbered NordVPN hosts. Bring your own: any IKEv2 hostname or IPv4.");
            RegisterToolTip(currentServerLabel, "The server currently saved in the Windows VPN profile configuration.");

            topMostCheck = new CheckBox
            {
                Text = "Always on top",
                Checked = true,
                AutoSize = false,
                TextAlign = ContentAlignment.MiddleLeft,
                Bounds = Grid.AlwaysOnTop,
                ForeColor = Color.FromArgb(225, 228, 235),
                BackColor = Color.Transparent
            };
            Controls.Add(topMostCheck);
            RegisterToolTip(topMostCheck, "Keep this window above other windows.");

            monitorCheck = new CheckBox
            {
                Text = "Live monitor",
                Checked = preview != null,
                AutoSize = false,
                TextAlign = ContentAlignment.MiddleLeft,
                Bounds = Grid.Monitor,
                ForeColor = Color.FromArgb(225, 228, 235),
                BackColor = Color.Transparent
            };
            Controls.Add(monitorCheck);
            RegisterToolTip(
                monitorCheck,
                "Toggle traffic, latency, exact-route, IPv4, and IPv6 leak checks. Off means zero background probes.");

            signInButton = NewButton(
                "SET UP SIGN-IN",
                Grid.SignIn.Location,
                Color.FromArgb(55, 89, 144),
                Grid.SignIn.Size);
            signInButton.Font = new Font("Segoe UI Semibold", 8.5f);
            Controls.Add(signInButton);
            RegisterToolTip(signInButton, "Save the username and password for this VPN server.");

            clearCredentialsButton = NewButton(
                "CLEAR SAVED CREDENTIALS",
                Grid.ClearCredentials.Location,
                Color.FromArgb(116, 78, 46),
                Grid.ClearCredentials.Size);
            clearCredentialsButton.Font = new Font("Segoe UI Semibold", 7.5f);
            Controls.Add(clearCredentialsButton);
            RegisterToolTip(clearCredentialsButton, "Clear the saved VPN sign-in. Makes Windows forget the password. Finally, something it's good at.");

            refreshButton = NewButton(
                "REFRESH",
                Grid.Refresh.Location,
                Color.FromArgb(42, 45, 53),
                Grid.Refresh.Size);
            refreshButton.FlatAppearance.BorderSize = 1;
            refreshButton.FlatAppearance.BorderColor = Color.FromArgb(80, 85, 96);
            Controls.Add(refreshButton);
            RegisterToolTip(refreshButton, "Check VPN and firewall protection now.");

            telemetryLabel = new Label
            {
                Text = preview == null
                    ? "MONITOR OFF | CLICK LIVE MONITOR TO START"
                    : "VERIFYING | PING -- | TRAFFIC DOWN -- / UP --",
                ForeColor = preview == null
                    ? Color.FromArgb(132, 139, 151)
                    : Color.FromArgb(239, 75, 79),
                BackColor = Color.Transparent,
                Font = new Font("Segoe UI Semibold", 7.75f),
                AutoSize = false,
                AutoEllipsis = true,
                TextAlign = ContentAlignment.MiddleCenter,
                Bounds = Grid.Telemetry
            };
            Controls.Add(telemetryLabel);
            RegisterToolTip(telemetryLabel, "Exact VPN traffic and protected-only latency. Traffic is not a speed test.");

            routeLabel = new Label
            {
                Text = preview == null
                    ? "ROUTE CHECK OFF"
                    : "ROUTE: CHECKING | IPv4: -- | IPv6: --",
                ForeColor = preview == null
                    ? Color.FromArgb(132, 139, 151)
                    : Color.FromArgb(84, 150, 235),
                BackColor = Color.Transparent,
                Font = new Font("Segoe UI Semibold", 7.75f),
                AutoSize = false,
                AutoEllipsis = true,
                TextAlign = ContentAlignment.MiddleCenter,
                Bounds = Grid.Route
            };
            Controls.Add(routeLabel);
            RegisterToolTip(
                routeLabel,
                "Checks this IPv4 probe uses the exact VPN. IPv6 isn't tunneled, so enabling it could leak.");

            leakLabel = new Label
            {
                Text = preview == null
                    ? "IP LEAK CHECK OFF"
                    : "IP LEAK CHECK: WAITING",
                ForeColor = preview == null
                    ? Color.FromArgb(132, 139, 151)
                    : Color.FromArgb(84, 150, 235),
                BackColor = Color.Transparent,
                Font = new Font("Segoe UI Semibold", 7.75f),
                AutoSize = false,
                AutoEllipsis = true,
                TextAlign = ContentAlignment.MiddleCenter,
                Bounds = Grid.Leak
            };
            Controls.Add(leakLabel);
            RegisterToolTip(
                leakLabel,
                "Direct no-proxy IP check via ipify. This app saves no IP history; it does not test DNS or browser WebRTC.");

            GitHubMark githubMark = new GitHubMark
            {
                Bounds = Grid.GitHubMark,
                ForeColor = Color.FromArgb(184, 190, 201)
            };
            githubMark.Click += delegate { OpenGitHub(AppConfig.GitHubProfileUrl, "GitHub profile"); };
            Controls.Add(githubMark);
            RegisterToolTip(githubMark, "Justichuu on GitHub.");

            LinkLabel githubName = new LinkLabel
            {
                Text = "Justichuu",
                LinkColor = Color.FromArgb(184, 190, 201),
                ActiveLinkColor = Color.White,
                VisitedLinkColor = Color.FromArgb(184, 190, 201),
                DisabledLinkColor = Color.FromArgb(132, 139, 151),
                BackColor = Color.Transparent,
                Font = new Font("Segoe UI", 7.5f),
                AutoSize = false,
                TextAlign = ContentAlignment.MiddleLeft,
                LinkBehavior = LinkBehavior.HoverUnderline,
                Bounds = Grid.GitHubName
            };
            githubName.LinkClicked += delegate { OpenGitHub(AppConfig.GitHubProfileUrl, "GitHub profile"); };
            Controls.Add(githubName);
            RegisterToolTip(githubName, "Open Justichuu on GitHub.");

            LinkLabel versionLink = new LinkLabel
            {
                Text = "v" + AppConfig.CurrentVersion,
                LinkColor = Color.FromArgb(184, 190, 201),
                ActiveLinkColor = Color.White,
                VisitedLinkColor = Color.FromArgb(184, 190, 201),
                DisabledLinkColor = Color.FromArgb(132, 139, 151),
                BackColor = Color.Transparent,
                Font = new Font("Segoe UI", 7.5f),
                AutoSize = false,
                TextAlign = ContentAlignment.MiddleLeft,
                LinkBehavior = LinkBehavior.HoverUnderline,
                Bounds = Grid.Version
            };
            versionLink.LinkClicked += delegate { OpenGitHub(AppConfig.RepositoryUrl, "repository"); };
            Controls.Add(versionLink);
            RegisterToolTip(versionLink, "Open this repository on GitHub.");

            updateLink = new LinkLabel
            {
                Text = "CHECK UPDATE",
                LinkColor = Color.FromArgb(184, 190, 201),
                ActiveLinkColor = Color.White,
                VisitedLinkColor = Color.FromArgb(184, 190, 201),
                DisabledLinkColor = Color.FromArgb(132, 139, 151),
                BackColor = Color.Transparent,
                Font = new Font("Segoe UI", 7.5f),
                AutoSize = false,
                TextAlign = ContentAlignment.MiddleLeft,
                LinkBehavior = LinkBehavior.HoverUnderline,
                Bounds = Grid.Update
            };
            updateLink.LinkClicked += delegate { BeginCheckForUpdate(); };
            Controls.Add(updateLink);
            RegisterToolTip(
                updateLink,
                "Check the latest private GitHub release. Requires GitHub CLI sign-in.");

            ContextMenuStrip trayMenu = new ContextMenuStrip { ShowItemToolTips = true };
            ToolStripMenuItem trayOpenItem = new ToolStripMenuItem("Open Swiss Army VPN", null, delegate { RestoreFromTray(); })
            {
                ToolTipText = "Open the VPN controls."
            };
            trayMenu.Items.Add(trayOpenItem);
            trayMenu.Items.Add(new ToolStripSeparator());
            trayConnectItem = new ToolStripMenuItem("Connect + Arm", null, delegate { BeginConnect(); });
            trayDisconnectItem = new ToolStripMenuItem("Disconnect + Unlock", null, delegate { BeginDisconnect(); });
            trayConnectOnlyItem = new ToolStripMenuItem("Connect Only...", null, delegate { BeginConnectOnly(); });
            trayArmOnlyItem = new ToolStripMenuItem("Arm Only...", null, delegate { BeginArmOnly(); });
            trayDisconnectOnlyItem = new ToolStripMenuItem("Disconnect Only...", null, delegate { BeginDisconnectOnly(); });
            trayUnlockOnlyItem = new ToolStripMenuItem("Unlock Only...", null, delegate { BeginUnlockOnly(); });
            traySignInItem = new ToolStripMenuItem("Set Up Sign-In", null, delegate { BeginProtectedSignIn(false); });
            trayClearCredentialsItem = new ToolStripMenuItem("Clear Saved Credentials...", null, delegate { ClearSavedCredentials(); });
            trayUpdateItem = new ToolStripMenuItem("Check for Updates...", null, delegate { BeginCheckForUpdate(); });
            trayConnectItem.ToolTipText = "Arm protection, then connect the VPN.";
            trayDisconnectItem.ToolTipText = "Disconnect the VPN, then restore normal internet.";
            trayConnectOnlyItem.ToolTipText = "Connect without changing kill-switch protection.";
            trayArmOnlyItem.ToolTipText = "Arm protection without connecting. If the VPN dies, normal internet dies with it. Fair is fair.";
            trayDisconnectOnlyItem.ToolTipText = "Disconnect without unlocking. Drops the tunnel. The kill switch keeps the internet hostage.";
            trayUnlockOnlyItem.ToolTipText = "Remove the kill switch without disconnecting.";
            traySignInItem.ToolTipText = "Save the VPN service sign-in.";
            trayClearCredentialsItem.ToolTipText = "Clear the saved VPN sign-in. Makes Windows forget the password. Finally, something it's good at.";
            trayUpdateItem.ToolTipText = "Check the latest private GitHub release. Requires GitHub CLI sign-in.";
            trayMenu.Items.Add(trayConnectItem);
            trayMenu.Items.Add(trayDisconnectItem);
            trayMenu.Items.Add(new ToolStripSeparator());
            trayMenu.Items.Add(trayConnectOnlyItem);
            trayMenu.Items.Add(trayArmOnlyItem);
            trayMenu.Items.Add(trayDisconnectOnlyItem);
            trayMenu.Items.Add(trayUnlockOnlyItem);
            trayMenu.Items.Add(new ToolStripSeparator());
            trayMenu.Items.Add(traySignInItem);
            trayMenu.Items.Add(trayClearCredentialsItem);
            trayMenu.Items.Add(new ToolStripSeparator());
            ToolStripMenuItem trayGitHub = new ToolStripMenuItem("GitHub");
            trayGitHub.DropDownItems.Add(new ToolStripMenuItem("Justichuu", null, delegate { OpenGitHub(AppConfig.GitHubProfileUrl, "GitHub profile"); })
            {
                ToolTipText = "Open Justichuu's GitHub profile."
            });
            trayGitHub.DropDownItems.Add(new ToolStripMenuItem("This repository", null, delegate { OpenGitHub(AppConfig.RepositoryUrl, "repository"); })
            {
                ToolTipText = "Open the Swiss Army VPN repository."
            });
            trayGitHub.DropDownItems.Add(new ToolStripMenuItem("Issues", null, delegate { OpenGitHub(AppConfig.GitHubIssuesUrl, "issues"); })
            {
                ToolTipText = "Open GitHub issues."
            });
            trayGitHub.DropDownItems.Add(new ToolStripMenuItem("Releases", null, delegate { OpenGitHub(AppConfig.GitHubReleasesUrl, "releases"); })
            {
                ToolTipText = "Open GitHub releases."
            });
            trayGitHub.DropDownItems.Add(new ToolStripMenuItem("Security advisories", null, delegate { OpenGitHub(AppConfig.GitHubSecurityUrl, "security advisories"); })
            {
                ToolTipText = "Open GitHub security advisories. Report private problems there."
            });
            trayGitHub.DropDownItems.Add(new ToolStripSeparator());
            trayGitHub.DropDownItems.Add(trayUpdateItem);
            trayMenu.Items.Add(trayGitHub);
            trayMenu.Items.Add(new ToolStripSeparator());
            ToolStripMenuItem trayExitItem = new ToolStripMenuItem("Exit", null, delegate { Close(); })
            {
                ToolTipText = "Stop monitoring and close the app."
            };
            trayMenu.Items.Add(trayExitItem);

            trayIcon = new NotifyIcon
            {
                Icon = Icon,
                Text = "Swiss Army VPN",
                Visible = preview == null,
                ContextMenuStrip = trayMenu
            };
            trayIcon.MouseDoubleClick += delegate { RestoreFromTray(); };

            timer = new System.Windows.Forms.Timer { Interval = VisibleMonitoringIntervalMilliseconds };
            timer.Tick += delegate
            {
                RefreshTelemetryLabel();
                QueueMonitoringCycle(false);
            };

            connectButton.Click += delegate { BeginConnect(); };
            disconnectButton.Click += delegate { BeginDisconnect(); };
            connectOnlyButton.Click += delegate { BeginConnectOnly(); };
            armOnlyButton.Click += delegate { BeginArmOnly(); };
            disconnectOnlyButton.Click += delegate { BeginDisconnectOnly(); };
            unlockOnlyButton.Click += delegate { BeginUnlockOnly(); };
            signInButton.Click += delegate { BeginProtectedSignIn(false); };
            clearCredentialsButton.Click += delegate { ClearSavedCredentials(); };
            refreshButton.Click += delegate { UpdateStatus(); };
            applyServerButton.Click += delegate { BeginServerChange(); };
            serverModeCombo.SelectedIndexChanged += delegate
            {
                if (previewState == null) SaveServerSelectionMode(SelectedServerMode());
            };
            topMostCheck.CheckedChanged += delegate { TopMost = topMostCheck.Checked; };
            monitorCheck.CheckedChanged += delegate { SetMonitoringEnabled(monitorCheck.Checked); };
            MouseMove += HandleDisabledControlToolTip;
            Resize += HandleResize;
            FormClosing += HandleClosing;
            Shown += delegate
            {
                TopMost = topMostCheck.Checked;
                if (preview == null)
                {
                    Rectangle area = Screen.PrimaryScreen.WorkingArea;
                    Location = new Point(area.Right - Width - 18, area.Bottom - Height - 18);
                    SetMonitoringEnabled(monitorCheck.Checked);
                }
                else
                    UpdateStatus();
            };
        }

        internal void RenderPreview(string outputPath)
        {
            TopMost = false;
            ShowInTaskbar = false;
            Location = new Point(-32000, -32000);
            Show();
            Application.DoEvents();
            UpdateStatus();
            if (eyeIndicator != null) eyeIndicator.FreezeLid();
            Application.DoEvents();
            using (Bitmap bitmap = new Bitmap(Width, Height))
            {
                DrawToBitmap(bitmap, new Rectangle(0, 0, Width, Height));
                bitmap.Save(outputPath, System.Drawing.Imaging.ImageFormat.Png);
            }
            Close();
        }

        private void RegisterToolTip(Control control, string text)
        {
            if (control == null) throw new ArgumentNullException("control");
            if (string.IsNullOrWhiteSpace(text)) throw new ArgumentException("Tooltip text is required.", "text");
            controlToolTipText[control] = text;
            toolTips.SetToolTip(control, text);
        }

        private static void OpenGitHub(string url, string what)
        {
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    "Could not open the " + what + ".\r\n\r\n" + ex.Message,
                    "Swiss Army VPN",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }
        }
    }
}
