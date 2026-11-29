using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace GPSControl;

public partial class MonitorForm : Form
{
    private readonly bool _useService;
    private readonly string _settingsPath;
    private readonly string _serviceSettingsPath;
    private MonitorSettings? _pendingServiceSettings;
    private MonitorSettings _desktopSettings = MonitorSettings.Defaults;
    private readonly bool _synchronize;
    private readonly Func<ReceiverMonitor> _createReceiver;
    private ReceiverMonitor? _receiver;
    private SerialReceivers? _shownInventory;
    private bool _displayLocal;
    private bool _stopping;
    private bool _saving;
    private bool _ready;
    private Task _sourceChange = Task.CompletedTask;

    public MonitorForm() : this(useService: false) { }

    internal MonitorForm(bool useService, string? settingsPath = null, bool synchronize = true, Func<ReceiverMonitor>? createReceiver = null,
        string? serviceSettingsPath = null)
    {
        _useService = useService;
        _settingsPath = settingsPath ?? MonitorSettings.SettingsPath;
        _serviceSettingsPath = serviceSettingsPath ?? MonitorSettings.ServiceSettingsPath;
        _synchronize = synchronize;
        _createReceiver = createReceiver ?? (() => new ReceiverMonitor(synchronize: _synchronize, useService: _useService));
        InitializeComponent();
    }

    private async void MonitorForm_Shown(object? sender, EventArgs e)
    {
        versionLabel.Text = $"Version {typeof(MonitorForm).Assembly.GetName().Version!.ToString(3)}";
        _receiver = _createReceiver();
        refreshTimer.Start();
        MonitorSettings? saved = null;
        try
        {
            saved = await Task.Run(() => MonitorSettings.Load(_settingsPath));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            settingsStatus.Text = $"Settings could not be loaded. Choose settings and save again. {error.Message}";
        }
        if (_stopping || IsDisposed)
            return;

        var settings = saved ?? MonitorSettings.Defaults;
        _desktopSettings = settings;
        if (_useService)
        {
            try
            {
                var serviceSettings = await Task.Run(() => MonitorSettings.LoadServiceTiming(_serviceSettingsPath));
                settings = serviceSettings with { DisplayLocal = settings.DisplayLocal };
                _pendingServiceSettings = serviceSettings;
                settingsStatus.Text = "Saved service timing loaded; waiting for service acknowledgement.";
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
            {
                settings = MonitorSettings.Defaults with { DisplayLocal = settings.DisplayLocal };
                settingsStatus.Text = "Service settings could not be loaded. Choose timing and save again. " + error.Message;
            }
            if (_stopping || IsDisposed) return;
        }
        automaticPortCheck.Checked = settings.AutomaticPort;
        baudInput.Value = settings.Baud;
        syncIntervalInput.Value = settings.SyncIntervalSeconds;
        driftThresholdInput.Value = settings.DriftThresholdMilliseconds / 1000m;
        localTimeCheck.Checked = _displayLocal = settings.DisplayLocal;
        SetPortChoices(settings.Port);
        var receiver = _receiver;
        _sourceChange = _sourceChange.ContinueWith(_ => receiver.Apply(saved ?? MonitorSettings.Defaults),
            CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        await _sourceChange;
        if (_stopping || IsDisposed) return;
        if (!_useService && saved is not null)
            settingsStatus.Text = "Saved receiver settings loaded.";
        automaticPortCheck.Enabled = baudInput.Enabled = !_useService;
        portInput.Enabled = !_useService && !settings.AutomaticPort;
        _ready = true;
        RefreshTimer_Tick(null, EventArgs.Empty);
    }

    private async void SaveButton_Click(object? sender, EventArgs e)
    {
        if (_receiver is null || !_ready || _stopping || _saving || !_sourceChange.IsCompleted)
            return;

        bool automatic = automaticPortCheck.Checked;
        var selected = portInput.SelectedItem as ReceiverPort;
        if (!_useService && !automatic && selected is null)
        {
            settingsStatus.Text = "Select an available COM port.";
            return;
        }
        var settings = _useService ? _desktopSettings : new MonitorSettings(1, automatic,
            automatic ? null : selected?.Name, automatic ? null : selected?.DeviceId, (int)baudInput.Value, localTimeCheck.Checked);
        settings = settings with
        {
            DisplayLocal = localTimeCheck.Checked,
            SyncIntervalSeconds = (int)syncIntervalInput.Value,
            DriftThresholdMilliseconds = (int)(driftThresholdInput.Value * 1000)
        };

        _saving = true;
        settingsGroup.Enabled = false;
        var receiver = _receiver;
        try
        {
            settingsStatus.Text = "Saving settings and waiting for the current clock request to finish…";
            _sourceChange = Task.Run(() =>
            {
                settings.Save(_settingsPath);
                if (_useService) settings.SaveServiceTiming(_serviceSettingsPath);
                receiver.Apply(settings);
            });
            RefreshTimer_Tick(null, EventArgs.Empty);
            await _sourceChange;
            if (!_stopping)
            {
                _displayLocal = settings.DisplayLocal;
                _desktopSettings = settings;
                _pendingServiceSettings = _useService ? settings.ServiceTiming : null;
                settingsStatus.Text = _useService
                    ? "Service timing saved; awaiting service start/apply."
                    : "Settings saved. See receiver status above.";
            }
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            if (!_stopping && !IsDisposed)
                settingsStatus.Text = (_useService ? "Service settings could not be saved. " : "Settings could not be saved. ") + error.Message;
        }
        finally
        {
            _saving = false;
            if (!_stopping && !IsDisposed)
                RefreshTimer_Tick(null, EventArgs.Empty);
        }
    }

    private void AutomaticPortCheck_CheckedChanged(object? sender, EventArgs e) =>
        portInput.Enabled = !_useService && !automaticPortCheck.Checked;

    private void SetPortChoices(string? selectedPort)
    {
        if (_receiver is null)
            return;
        var inventory = _receiver.Inventory;
        _shownInventory = inventory;
        if (portInput.Items.Cast<ReceiverPort>().SequenceEqual(inventory.Ports) &&
            string.Equals((portInput.SelectedItem as ReceiverPort)?.Name, selectedPort, StringComparison.OrdinalIgnoreCase))
            return;

        portInput.BeginUpdate();
        try
        {
            portInput.Items.Clear();
            foreach (var port in inventory.Ports)
            {
                int index = portInput.Items.Add(port);
                if (string.Equals(port.Name, selectedPort, StringComparison.OrdinalIgnoreCase))
                    portInput.SelectedIndex = index;
            }
        }
        finally { portInput.EndUpdate(); }
    }

    private void RefreshTimer_Tick(object? sender, EventArgs e)
    {
        if (_receiver is null)
            return;

        if (!portInput.DroppedDown && !ReferenceEquals(_shownInventory, _receiver.Inventory))
        {
            var selection = (portInput.SelectedItem as ReceiverPort)?.Name;
            SetPortChoices(selection ?? _receiver.Snapshot.Request.Settings?.Port);
        }

        var snapshot = _receiver.Snapshot;
        if (_useService && !_saving && _pendingServiceSettings is { } pending &&
            _receiver.AppliedServiceSettings == pending)
        {
            settingsStatus.Text = FormattableString.Invariant(
                $"Service applied: every {pending.SyncIntervalSeconds} s; threshold {pending.DriftThresholdMilliseconds / 1000m:0.000} s.");
            _pendingServiceSettings = null;
        }
        var windowsUtc = DateTimeOffset.UtcNow;
        long now = Stopwatch.GetTimestamp();
        windowsTime.Text = FormatTime(windowsUtc);
        receiverStatus.Text = snapshot.Status;
        displayZone.Text = _displayLocal ? "Display uses local time" : "Display uses UTC";
        bool replaying = _receiver.Replaying;
        bool canChangeSource = _ready && !_stopping && !_saving && _sourceChange.IsCompleted;
        settingsGroup.Enabled = replayButton.Enabled = canChangeSource;
        modeLabel.Text = (_receiver.UsingService ? "SERVICE · " : "") + _receiver.SynchronizationStatus;
        replayButton.Text = replaying ? "Return to live" : "Replay NMEA…";
        sampleButton.Enabled = canChangeSource && !replaying;
        offsetLabel.Text = replaying ? "Replay offset" : "Offset (GPS − Windows)";

        if (snapshot.Time is GpsTime reading)
        {
            TimeSpan age = Stopwatch.GetElapsedTime(reading.ReceivedAt, now);
            bool fresh = age <= NmeaMonitor.TimeFreshness;
            var gpsUtc = fresh ? reading.EstimateAt(now) : reading.Utc;
            gpsTime.Text = fresh ? FormatTime(gpsUtc) : "Unavailable";
            driftValue.Text = fresh ? $"{(gpsUtc - windowsUtc).TotalSeconds:+0.000;-0.000;0.000} s" : "—";
            timeStatus.Text = fresh ? reading.CorrectionTrusted ? $"Valid RMC, received {age.TotalSeconds:0.0} s ago" : "GPS time is not qualified for synchronization" : "RMC time is stale";
        }
        else
        {
            gpsTime.Text = "Unavailable";
            driftValue.Text = "—";
            timeStatus.Text = snapshot.TimeStatus;
        }

        var fix = snapshot.Fix;
        if (fix is not null && Stopwatch.GetElapsedTime(fix.ReceivedAt, now) <= NmeaMonitor.TelemetryFreshness)
        {
            fixValue.Text = fix.Quality switch
            {
                0 => "No fix", 1 => "GPS", 2 => "Differential GPS", 3 => "PPS fix",
                4 => "RTK fixed", 5 => "RTK float", 6 => "Estimated", 7 => "Manual", 8 => "Simulation",
                _ => $"Unknown ({fix.Quality})"
            };
            positionValue.Text = fix.Latitude is decimal latitude && fix.Longitude is decimal longitude
                ? $"{latitude:0.000000}, {longitude:0.000000}" : "—";
            altitudeValue.Text = fix.AltitudeMetres is decimal altitude ? $"{altitude:0.0} m" : "—";
            usedValue.Text = fix.SatellitesInUse?.ToString() ?? "—";
        }
        else
        {
            fixValue.Text = fix is null ? "—" : "Stale";
            positionValue.Text = altitudeValue.Text = usedValue.Text = "—";
        }
        viewValue.Text = $"GP {CountInView(snapshot.GpView, now)}   GN {CountInView(snapshot.GnView, now)}";
    }

    private string FormatTime(DateTimeOffset utc) => _displayLocal
        ? utc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss.fff zzz", CultureInfo.InvariantCulture)
        : utc.ToString("yyyy-MM-dd HH:mm:ss.fff 'UTC'", CultureInfo.InvariantCulture);

    private static string CountInView(SatellitesInView? view, long now) =>
        view is not null && Stopwatch.GetElapsedTime(view.ReceivedAt, now) <= NmeaMonitor.TelemetryFreshness
            ? view.Count.ToString() : "—";

    private async void ReplayButton_Click(object? sender, EventArgs e)
    {
        if (_receiver is null || !_ready || _stopping || !_sourceChange.IsCompleted)
            return;
        var receiver = _receiver;
        bool returnToLive = receiver.Replaying;
        if (!returnToLive && replayDialog.ShowDialog(this) != DialogResult.OK) return;
        if (_stopping || !_sourceChange.IsCompleted) return;
        string path = replayDialog.FileName;
        settingsStatus.Text = returnToLive ? "Returning to the live receiver…"
            : "Switching to replay after the current clock request finishes…";
        _sourceChange = Task.Run(() =>
        {
            if (returnToLive) receiver.ReturnToLive();
            else receiver.Replay(path);
        });
        RefreshTimer_Tick(null, EventArgs.Empty);
        await _sourceChange;
        if (!_stopping && !IsDisposed)
        {
            settingsStatus.Text = returnToLive ? "Live receiver selected. Waiting for qualified GPS time."
                : "Replay active. Recording data never sets the clock.";
            RefreshTimer_Tick(null, EventArgs.Empty);
        }
    }

    private async void SampleButton_Click(object? sender, EventArgs e)
    {
        if (_receiver is null || !_ready || _stopping || !_sourceChange.IsCompleted) return;
        var receiver = _receiver;
        settingsStatus.Text = "Switching to replay after the current clock request finishes…";
        _sourceChange = Task.Run(receiver.ReplaySample);
        RefreshTimer_Tick(null, EventArgs.Empty);
        await _sourceChange;
        if (!_stopping && !IsDisposed)
        {
            settingsStatus.Text = "Replay active. Recording data never sets the clock.";
            RefreshTimer_Tick(null, EventArgs.Empty);
        }
    }

    private void HideButton_Click(object? sender, EventArgs e) => Hide();

    private void OpenTrayMenu_Click(object? sender, EventArgs e) => RestoreWindow();

    internal void RestoreWindow()
    {
        if (_stopping || IsDisposed)
            return;
        Show();
        WindowState = FormWindowState.Normal;
        Activate();
    }

    private void ExitTrayMenu_Click(object? sender, EventArgs e) => Close();

    private async void MonitorForm_FormClosing(object? sender, FormClosingEventArgs e)
    {
        if (_receiver is null)
            return;
        if (_stopping)
        {
            e.Cancel = e.CloseReason == CloseReason.UserClosing;
            return;
        }

        e.Cancel = e.CloseReason == CloseReason.UserClosing;
        _stopping = true;
        refreshTimer.Stop();
        trayIcon.Visible = false;
        Text = "GPS Control — Closing…";
        Enabled = false;
        try
        {
            await Task.WhenAll(_receiver.StopAsync(), _sourceChange).WaitAsync(ReceiverMonitor.ShutdownTimeout);
        }
        catch (Exception error)
        {
            // A driver or disk failure must not leave the tray process holding the receiver indefinitely.
            // Normal process exit releases any handles left inside a stalled native call.
            Trace.TraceError($"GPS Control shutdown did not drain normally: {error.Message}");
        }
        finally
        {
            _receiver = null;
            if (e.Cancel && !IsDisposed)
                BeginInvoke(Close);
        }
    }

    protected override void WndProc(ref Message message)
    {
        const int powerBroadcast = 0x0218;
        const int suspend = 0x0004;
        const int resumeAutomatic = 0x0012;
        if (message.Msg == powerBroadcast && !_stopping && _receiver is { } receiver &&
            (message.WParam == suspend || message.WParam == resumeAutomatic))
        {
            bool suspended = message.WParam == suspend;
            _sourceChange = _sourceChange.ContinueWith(_ => receiver.SetSuspended(suspended),
                CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }
        base.WndProc(ref message);
    }
}
