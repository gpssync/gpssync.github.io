#nullable enable

namespace GPSControl;

partial class MonitorForm
{
    private System.ComponentModel.IContainer? components;

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            components?.Dispose();
        base.Dispose(disposing);
    }

    #region Windows Form Designer generated code

    private void InitializeComponent()
    {
        components = new System.ComponentModel.Container();
        var resources = new System.ComponentModel.ComponentResourceManager(typeof(MonitorForm));
        headerPanel = new Panel();
        titleLabel = new Label();
        modeLabel = new Label();
        versionLabel = new Label();
        clockGroup = new GroupBox();
        windowsLabel = new Label();
        windowsTime = new Label();
        gpsLabel = new Label();
        gpsTime = new Label();
        offsetLabel = new Label();
        driftValue = new Label();
        timeStatus = new Label();
        displayZone = new Label();
        receiverGroup = new GroupBox();
        receiverStatus = new Label();
        fixLabel = new Label();
        fixValue = new Label();
        usedLabel = new Label();
        usedValue = new Label();
        positionLabel = new Label();
        positionValue = new Label();
        viewLabel = new Label();
        viewValue = new Label();
        altitudeLabel = new Label();
        altitudeValue = new Label();
        settingsGroup = new GroupBox();
        automaticPortCheck = new CheckBox();
        portLabel = new Label();
        portInput = new ComboBox();
        baudLabel = new Label();
        baudInput = new NumericUpDown();
        localTimeCheck = new CheckBox();
        saveButton = new Button();
        settingsStatus = new Label();
        replayButton = new Button();
        sampleButton = new Button();
        syncIntervalLabel = new Label();
        syncIntervalInput = new NumericUpDown();
        driftThresholdLabel = new Label();
        driftThresholdInput = new NumericUpDown();
        hideButton = new Button();
        trayMenu = new ContextMenuStrip(components);
        openTrayItem = new ToolStripMenuItem();
        exitTrayItem = new ToolStripMenuItem();
        trayIcon = new NotifyIcon(components);
        refreshTimer = new System.Windows.Forms.Timer(components);
        replayDialog = new OpenFileDialog();
        headerPanel.SuspendLayout();
        clockGroup.SuspendLayout();
        receiverGroup.SuspendLayout();
        settingsGroup.SuspendLayout();
        ((System.ComponentModel.ISupportInitialize)baudInput).BeginInit();
        trayMenu.SuspendLayout();
        SuspendLayout();
        // headerPanel
        headerPanel.Location = new Point(0, 0);
        headerPanel.Size = new Size(760, 88);
        headerPanel.Name = "headerPanel";
        headerPanel.BackColor = Color.FromArgb(19, 54, 90);
        headerPanel.TabIndex = 0;
        // titleLabel
        titleLabel.Location = new Point(24, 12);
        titleLabel.Size = new Size(475, 42);
        titleLabel.Name = "titleLabel";
        titleLabel.Text = "GPS Control";
        titleLabel.Font = new Font("Segoe UI", 22F, FontStyle.Bold);
        titleLabel.ForeColor = Color.White;
        // modeLabel
        modeLabel.Location = new Point(27, 55);
        modeLabel.Size = new Size(500, 25);
        modeLabel.Name = "modeLabel";
        modeLabel.Text = "AUTOMATIC GPS SYNCHRONIZATION";
        modeLabel.Font = new Font("Segoe UI", 11F, FontStyle.Bold);
        modeLabel.ForeColor = Color.FromArgb(255, 177, 96);
        // versionLabel
        versionLabel.Location = new Point(548, 27);
        versionLabel.Size = new Size(187, 30);
        versionLabel.Name = "versionLabel";
        versionLabel.Text = "Version 2.0.3";
        versionLabel.ForeColor = Color.White;
        versionLabel.TextAlign = ContentAlignment.MiddleRight;
        // clockGroup
        clockGroup.Location = new Point(24, 103);
        clockGroup.Size = new Size(712, 167);
        clockGroup.Name = "clockGroup";
        clockGroup.Text = "Clock comparison";
        clockGroup.TabIndex = 1;
        // windowsLabel
        windowsLabel.Location = new Point(16, 27);
        windowsLabel.Size = new Size(194, 26);
        windowsLabel.Name = "windowsLabel";
        windowsLabel.Text = "Windows clock";
        // windowsTime
        windowsTime.Location = new Point(214, 24);
        windowsTime.Size = new Size(476, 30);
        windowsTime.Name = "windowsTime";
        windowsTime.Text = "—";
        windowsTime.Font = new Font("Consolas", 14F);
        windowsTime.AccessibleName = "Windows clock value";
        // gpsLabel
        gpsLabel.Location = new Point(16, 60);
        gpsLabel.Size = new Size(194, 26);
        gpsLabel.Name = "gpsLabel";
        gpsLabel.Text = "GPS clock estimate";
        // gpsTime
        gpsTime.Location = new Point(214, 57);
        gpsTime.Size = new Size(476, 30);
        gpsTime.Name = "gpsTime";
        gpsTime.Text = "Unavailable";
        gpsTime.Font = new Font("Consolas", 14F);
        gpsTime.AccessibleName = "GPS clock estimate value";
        // offsetLabel
        offsetLabel.Location = new Point(16, 93);
        offsetLabel.Size = new Size(194, 26);
        offsetLabel.Name = "offsetLabel";
        offsetLabel.Text = "Offset (GPS − Windows)";
        // driftValue
        driftValue.Location = new Point(214, 90);
        driftValue.Size = new Size(476, 30);
        driftValue.Name = "driftValue";
        driftValue.Text = "—";
        driftValue.Font = new Font("Consolas", 14F);
        driftValue.AccessibleName = "GPS time offset value";
        // timeStatus
        timeStatus.Location = new Point(16, 129);
        timeStatus.Size = new Size(420, 26);
        timeStatus.Name = "timeStatus";
        timeStatus.Text = "";
        timeStatus.ForeColor = Color.FromArgb(19, 54, 90);
        // displayZone
        displayZone.Location = new Point(460, 129);
        displayZone.Size = new Size(230, 26);
        displayZone.Name = "displayZone";
        displayZone.Text = "Display uses UTC";
        displayZone.TextAlign = ContentAlignment.MiddleRight;
        // receiverGroup
        receiverGroup.Location = new Point(24, 277);
        receiverGroup.Size = new Size(712, 169);
        receiverGroup.Name = "receiverGroup";
        receiverGroup.Text = "GPS receiver";
        receiverGroup.TabIndex = 2;
        // receiverStatus
        receiverStatus.Location = new Point(16, 25);
        receiverStatus.Size = new Size(674, 44);
        receiverStatus.Name = "receiverStatus";
        receiverStatus.Text = "Loading…";
        receiverStatus.ForeColor = Color.FromArgb(19, 54, 90);
        receiverStatus.Font = new Font("Segoe UI", 11F, FontStyle.Bold);
        // fixLabel
        fixLabel.Location = new Point(16, 75);
        fixLabel.Size = new Size(165, 26);
        fixLabel.Name = "fixLabel";
        fixLabel.Text = "Fix quality";
        // fixValue
        fixValue.Location = new Point(185, 75);
        fixValue.Size = new Size(203, 26);
        fixValue.Name = "fixValue";
        fixValue.Text = "—";
        fixValue.AccessibleName = "GPS fix quality value";
        // usedLabel
        usedLabel.Location = new Point(394, 75);
        usedLabel.Size = new Size(148, 26);
        usedLabel.Name = "usedLabel";
        usedLabel.Text = "Satellites in use";
        // usedValue
        usedValue.Location = new Point(547, 75);
        usedValue.Size = new Size(143, 26);
        usedValue.Name = "usedValue";
        usedValue.Text = "—";
        usedValue.AccessibleName = "Satellites in use value";
        // positionLabel
        positionLabel.Location = new Point(16, 105);
        positionLabel.Size = new Size(165, 26);
        positionLabel.Name = "positionLabel";
        positionLabel.Text = "Latitude, longitude";
        // positionValue
        positionValue.Location = new Point(185, 105);
        positionValue.Size = new Size(203, 26);
        positionValue.Name = "positionValue";
        positionValue.Text = "—";
        positionValue.AccessibleName = "GPS position value";
        // viewLabel
        viewLabel.Location = new Point(394, 105);
        viewLabel.Size = new Size(148, 26);
        viewLabel.Name = "viewLabel";
        viewLabel.Text = "Satellites in view";
        // viewValue
        viewValue.Location = new Point(547, 105);
        viewValue.Size = new Size(143, 26);
        viewValue.Name = "viewValue";
        viewValue.Text = "GP —   GN —";
        viewValue.AccessibleName = "Satellites in view by talker";
        // altitudeLabel
        altitudeLabel.Location = new Point(16, 135);
        altitudeLabel.Size = new Size(165, 26);
        altitudeLabel.Name = "altitudeLabel";
        altitudeLabel.Text = "Altitude";
        // altitudeValue
        altitudeValue.Location = new Point(185, 135);
        altitudeValue.Size = new Size(203, 26);
        altitudeValue.Name = "altitudeValue";
        altitudeValue.Text = "—";
        altitudeValue.AccessibleName = "GPS altitude value";
        // settingsGroup
        settingsGroup.Location = new Point(24, 453);
        settingsGroup.Size = new Size(712, 158);
        settingsGroup.Name = "settingsGroup";
        settingsGroup.Text = "Receiver and synchronization settings";
        settingsGroup.TabIndex = 3;
        settingsGroup.Enabled = false;
        // automaticPortCheck
        automaticPortCheck.Location = new Point(16, 26);
        automaticPortCheck.Size = new Size(270, 29);
        automaticPortCheck.Name = "automaticPortCheck";
        automaticPortCheck.Text = "&Detect VK-172 automatically";
        automaticPortCheck.Checked = true;
        automaticPortCheck.CheckState = CheckState.Checked;
        automaticPortCheck.TabIndex = 0;
        // portLabel
        portLabel.Location = new Point(295, 26);
        portLabel.Size = new Size(95, 29);
        portLabel.Name = "portLabel";
        portLabel.Text = "&COM port";
        portLabel.TabIndex = 1;
        portLabel.TextAlign = ContentAlignment.MiddleLeft;
        // portInput
        portInput.Location = new Point(397, 26);
        portInput.Size = new Size(160, 28);
        portInput.Name = "portInput";
        portInput.DropDownStyle = ComboBoxStyle.DropDownList;
        portInput.Enabled = false;
        portInput.TabIndex = 2;
        portInput.AccessibleName = "COM port";
        // baudLabel
        baudLabel.Location = new Point(16, 65);
        baudLabel.Size = new Size(93, 29);
        baudLabel.Name = "baudLabel";
        baudLabel.Text = "&Baud rate";
        baudLabel.TabIndex = 3;
        baudLabel.TextAlign = ContentAlignment.MiddleLeft;
        // baudInput
        baudInput.Location = new Point(113, 65);
        baudInput.Size = new Size(114, 27);
        baudInput.Name = "baudInput";
        baudInput.Minimum = 1200;
        baudInput.Maximum = 115200;
        baudInput.Increment = 100;
        baudInput.Value = 9600;
        baudInput.TabIndex = 4;
        baudInput.AccessibleName = "Baud rate";
        // localTimeCheck
        localTimeCheck.Location = new Point(246, 65);
        localTimeCheck.Size = new Size(251, 29);
        localTimeCheck.Name = "localTimeCheck";
        localTimeCheck.Text = "Display &local time";
        localTimeCheck.TabIndex = 5;
        // saveButton
        saveButton.Location = new Point(553, 60);
        saveButton.Size = new Size(137, 38);
        saveButton.Name = "saveButton";
        saveButton.Text = "&Save settings";
        saveButton.TabIndex = 6;
        saveButton.UseVisualStyleBackColor = true;
        // settingsStatus
        settingsStatus.Location = new Point(293, 625);
        settingsStatus.Size = new Size(318, 38);
        settingsStatus.Name = "settingsStatus";
        settingsStatus.Text = "GPS synchronization starts automatically.";
        settingsStatus.ForeColor = Color.FromArgb(19, 54, 90);
        settingsStatus.TabIndex = 7;
        // replayButton
        replayButton.Location = new Point(24, 625);
        replayButton.Size = new Size(128, 38);
        replayButton.Name = "replayButton";
        replayButton.Text = "&Replay NMEA…";
        replayButton.Enabled = false;
        replayButton.TabIndex = 4;
        replayButton.UseVisualStyleBackColor = true;
        // sampleButton
        sampleButton.Location = new Point(162, 625);
        sampleButton.Size = new Size(121, 38);
        sampleButton.Name = "sampleButton";
        sampleButton.Text = "Replay &sample";
        sampleButton.Enabled = false;
        sampleButton.TabIndex = 5;
        sampleButton.UseVisualStyleBackColor = true;
        // Automatic synchronization settings (editable in the Forms Designer)
        syncIntervalLabel.Location = new Point(16, 109);
        syncIntervalLabel.Size = new Size(117, 28);
        syncIntervalLabel.Name = "syncIntervalLabel";
        syncIntervalLabel.Text = "Sync every (s)";
        syncIntervalInput.Location = new Point(136, 109);
        syncIntervalInput.Size = new Size(90, 27);
        syncIntervalInput.Name = "syncIntervalInput";
        syncIntervalInput.Minimum = 1;
        syncIntervalInput.Maximum = 86400;
        syncIntervalInput.Value = 60;
        syncIntervalInput.AccessibleName = "Synchronization interval in seconds";
        driftThresholdLabel.Location = new Point(246, 109);
        driftThresholdLabel.Size = new Size(193, 28);
        driftThresholdLabel.Name = "driftThresholdLabel";
        driftThresholdLabel.Text = "Drift threshold (seconds)";
        driftThresholdInput.Location = new Point(442, 109);
        driftThresholdInput.Size = new Size(90, 27);
        driftThresholdInput.Name = "driftThresholdInput";
        driftThresholdInput.Minimum = 0.1m;
        driftThresholdInput.Maximum = 60;
        driftThresholdInput.DecimalPlaces = 3;
        driftThresholdInput.Increment = 0.1m;
        driftThresholdInput.Value = 2;
        driftThresholdInput.AccessibleName = "Drift correction threshold in seconds";
        // hideButton
        hideButton.Location = new Point(621, 625);
        hideButton.Size = new Size(115, 38);
        hideButton.Name = "hideButton";
        hideButton.Text = "&Hide to tray";
        hideButton.TabIndex = 8;
        hideButton.UseVisualStyleBackColor = true;
        headerPanel.Controls.Add(titleLabel);
        headerPanel.Controls.Add(modeLabel);
        headerPanel.Controls.Add(versionLabel);
        clockGroup.Controls.Add(windowsLabel);
        clockGroup.Controls.Add(windowsTime);
        clockGroup.Controls.Add(gpsLabel);
        clockGroup.Controls.Add(gpsTime);
        clockGroup.Controls.Add(offsetLabel);
        clockGroup.Controls.Add(driftValue);
        clockGroup.Controls.Add(timeStatus);
        clockGroup.Controls.Add(displayZone);
        receiverGroup.Controls.Add(receiverStatus);
        receiverGroup.Controls.Add(fixLabel);
        receiverGroup.Controls.Add(fixValue);
        receiverGroup.Controls.Add(usedLabel);
        receiverGroup.Controls.Add(usedValue);
        receiverGroup.Controls.Add(positionLabel);
        receiverGroup.Controls.Add(positionValue);
        receiverGroup.Controls.Add(viewLabel);
        receiverGroup.Controls.Add(viewValue);
        receiverGroup.Controls.Add(altitudeLabel);
        receiverGroup.Controls.Add(altitudeValue);
        settingsGroup.Controls.Add(automaticPortCheck);
        settingsGroup.Controls.Add(portLabel);
        settingsGroup.Controls.Add(portInput);
        settingsGroup.Controls.Add(baudLabel);
        settingsGroup.Controls.Add(baudInput);
        settingsGroup.Controls.Add(localTimeCheck);
        settingsGroup.Controls.Add(saveButton);
        settingsGroup.Controls.Add(syncIntervalLabel);
        settingsGroup.Controls.Add(syncIntervalInput);
        settingsGroup.Controls.Add(driftThresholdLabel);
        settingsGroup.Controls.Add(driftThresholdInput);
        automaticPortCheck.CheckedChanged += AutomaticPortCheck_CheckedChanged;
        saveButton.Click += SaveButton_Click;
        replayButton.Click += ReplayButton_Click;
        sampleButton.Click += SampleButton_Click;
        hideButton.Click += HideButton_Click;

        // trayMenu
        trayMenu.Items.AddRange(new ToolStripItem[] { openTrayItem, exitTrayItem });
        trayMenu.Name = "trayMenu";
        openTrayItem.Name = "openTrayItem";
        openTrayItem.Text = "&Open GPS Control";
        openTrayItem.Click += OpenTrayMenu_Click;
        exitTrayItem.Name = "exitTrayItem";
        exitTrayItem.Text = "E&xit";
        exitTrayItem.Click += ExitTrayMenu_Click;
        trayIcon.ContextMenuStrip = trayMenu;
        trayIcon.Icon = (Icon?)resources.GetObject("gpsIcon");
        trayIcon.Text = "GPS Control";
        trayIcon.Visible = true;
        trayIcon.DoubleClick += OpenTrayMenu_Click;

        refreshTimer.Interval = 250;
        refreshTimer.Tick += RefreshTimer_Tick;
        replayDialog.Filter = "NMEA recordings (*.nmea;*.txt;*.log)|*.nmea;*.txt;*.log|All files (*.*)|*.*";
        replayDialog.Title = "Open a local NMEA recording";
        replayDialog.Multiselect = false;

        // MonitorForm
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScroll = true;
        BackColor = Color.FromArgb(245, 248, 252);
        ClientSize = new Size(760, 680);
        Font = new Font("Segoe UI", 11F);
        ForeColor = Color.FromArgb(24, 36, 48);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        Icon = (Icon?)resources.GetObject("gpsIcon");
        MaximizeBox = false;
        Name = "MonitorForm";
        StartPosition = FormStartPosition.CenterScreen;
        Text = "GPS Control";
        Controls.Add(headerPanel);
        Controls.Add(clockGroup);
        Controls.Add(receiverGroup);
        Controls.Add(settingsGroup);
        Controls.Add(replayButton);
        Controls.Add(sampleButton);
        Controls.Add(settingsStatus);
        Controls.Add(hideButton);
        Shown += MonitorForm_Shown;
        FormClosing += MonitorForm_FormClosing;

        headerPanel.ResumeLayout(false);
        clockGroup.ResumeLayout(false);
        receiverGroup.ResumeLayout(false);
        settingsGroup.ResumeLayout(false);
        ((System.ComponentModel.ISupportInitialize)baudInput).EndInit();
        trayMenu.ResumeLayout(false);
        ResumeLayout(false);
    }

    #endregion

    private Panel headerPanel = null!;
    private Label titleLabel = null!;
    private Label modeLabel = null!;
    private Label versionLabel = null!;
    private GroupBox clockGroup = null!;
    private Label windowsLabel = null!;
    private Label windowsTime = null!;
    private Label gpsLabel = null!;
    private Label gpsTime = null!;
    private Label offsetLabel = null!;
    private Label driftValue = null!;
    private Label timeStatus = null!;
    private Label displayZone = null!;
    private GroupBox receiverGroup = null!;
    private Label receiverStatus = null!;
    private Label fixLabel = null!;
    private Label fixValue = null!;
    private Label usedLabel = null!;
    private Label usedValue = null!;
    private Label positionLabel = null!;
    private Label positionValue = null!;
    private Label viewLabel = null!;
    private Label viewValue = null!;
    private Label altitudeLabel = null!;
    private Label altitudeValue = null!;
    private GroupBox settingsGroup = null!;
    private CheckBox automaticPortCheck = null!;
    private Label portLabel = null!;
    private ComboBox portInput = null!;
    private Label baudLabel = null!;
    private NumericUpDown baudInput = null!;
    private CheckBox localTimeCheck = null!;
    private Button saveButton = null!;
    private Label settingsStatus = null!;
    private Button replayButton = null!;
    private Button sampleButton = null!;
    private Label syncIntervalLabel = null!;
    private NumericUpDown syncIntervalInput = null!;
    private Label driftThresholdLabel = null!;
    private NumericUpDown driftThresholdInput = null!;
    private Button hideButton = null!;
    private ContextMenuStrip trayMenu = null!;
    private ToolStripMenuItem openTrayItem = null!;
    private ToolStripMenuItem exitTrayItem = null!;
    private NotifyIcon trayIcon = null!;
    private System.Windows.Forms.Timer refreshTimer = null!;
    private OpenFileDialog replayDialog = null!;
}
