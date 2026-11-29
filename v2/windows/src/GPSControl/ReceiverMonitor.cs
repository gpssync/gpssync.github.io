using System.Diagnostics;
using System.IO.Ports;

namespace GPSControl;

internal sealed record MonitorRequest(MonitorSettings? Settings, string? ReplayPath = null, bool Suspended = false,
    bool UseBundledSample = false)
{
    public bool Replaying => ReplayPath is not null || UseBundledSample;
}
internal sealed record ReceiverSnapshot(MonitorRequest Request, string Status,
    GpsTime? Time = null, string TimeStatus = "", GpsFix? Fix = null,
    SatellitesInView? GpView = null, SatellitesInView? GnView = null,
    string SynchronizationStatus = "Waiting for GPS time synchronization");

internal sealed class ReceiverMonitor
{
    public static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(8);
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _worker;
    private readonly Task _inventoryWorker;
    private readonly object _correctionGate = new();
    private readonly ClockCorrectionSession? _correction;
    private readonly bool _useService;
    private readonly Func<SerialReceivers> _discover;
    private readonly string _auditDirectory;
    private volatile string? _auditError;
    private readonly object _stopGate = new();
    private Task? _stopTask;
    private ReceiverPort? _correctionPort;
    private volatile MonitorRequest _request = new(null);
    private volatile ReceiverSnapshot? _snapshot;
    private volatile SerialReceivers _inventory = SerialReceivers.Empty;
    private MonitorSettings? _liveSettings;
    private volatile MonitorSettings? _appliedServiceSettings;
    public MonitorSettings? AppliedServiceSettings => _appliedServiceSettings;

    public ReceiverMonitor(ClockCorrectionSession? correction = null, bool synchronize = true, bool useService = false, string? auditDirectory = null,
        Func<SerialReceivers>? discover = null)
    {
        _useService = useService;
        _discover = discover ?? SerialReceivers.Discover;
        _auditDirectory = auditDirectory ?? Path.GetDirectoryName(MonitorSettings.SettingsPath)!;
        if (synchronize && !useService)
            _correction = correction ?? new(TimeProvider.System, WindowsClock.SetUtc);
        _inventoryWorker = useService ? Task.CompletedTask : Task.Run(DiscoverAsync);
        _worker = Task.Run(RunAsync);
    }

    public SerialReceivers Inventory => _inventory;
    public bool Replaying => _request.Replaying;
    public bool UsingService => _useService && !Replaying;

    public ReceiverSnapshot Snapshot
    {
        get
        {
            MonitorRequest request = _request;
            ReceiverSnapshot? snapshot = _snapshot;
            return snapshot is not null && ReferenceEquals(snapshot.Request, request)
                ? snapshot : new(request, "Waiting for receiver");
        }
    }

    public void Apply(MonitorSettings? settings)
    {
        lock (_correctionGate)
        {
            _liveSettings = settings;
            if (!_request.Replaying && _request.Settings is { } previous && settings is { } next &&
                previous with { DisplayLocal = next.DisplayLocal } == next)
                return;
            ChangeRequest(new(settings, Suspended: _request.Suspended));
        }
    }

    public void Replay(string path) => ChangeRequest(new(null, path, _request.Suspended));
    public void ReplaySample() => ChangeRequest(new(null, Suspended: _request.Suspended, UseBundledSample: true));
    public void ReturnToLive() => ChangeRequest(new(_liveSettings, Suspended: _request.Suspended));
    public void SetSuspended(bool suspended)
    {
        lock (_correctionGate)
            ChangeRequest(_request with { Suspended = suspended });
    }

    public bool CorrectionEnabled
    {
        get { lock (_correctionGate) return _correction?.Enabled == true; }
    }

    public string SynchronizationStatus
    {
        get
        {
            if (Replaying) return "Replay · clock synchronization paused";
            if (_useService) return Snapshot.SynchronizationStatus;
            return _auditError ?? Snapshot.SynchronizationStatus;
        }
    }

    public Task StopAsync()
    {
        lock (_stopGate)
        {
            if (_stopTask is not null) return _stopTask;
            _stop.Cancel();
            return _stopTask = Task.Run(FinishStopAsync);
        }
    }

    private async Task FinishStopAsync()
    {
        try
        {
            await Task.WhenAll(_worker, _inventoryWorker).ConfigureAwait(false);
        }
        finally
        {
            lock (_correctionGate) DisconnectCorrection();
            _stop.Dispose();
        }
    }

    private async Task DiscoverAsync()
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                var inventory = _discover();
                lock (_correctionGate)
                {
                    _inventory = inventory;
                    if (_correctionPort is not null &&
                        (_request.Settings is not { } settings || inventory.Select(settings).Port != _correctionPort))
                        DisconnectCorrection();
                }
                await Task.Delay(TimeSpan.FromSeconds(2), _stop.Token);
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
    }

    private async Task RunAsync()
    {
        var readBuffer = new byte[512];
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                MonitorRequest request = _request;
                if (request.Suspended)
                    _snapshot = new(request, "GPS synchronization paused during sleep");
                else if (request.Replaying)
                    await ReadReplayAsync(request, readBuffer);
                else if (_useService)
                    await ReadServiceAsync(request);
                else if (request.Settings is MonitorSettings settings)
                    await ReadReceiverAsync(request, settings, readBuffer);
                else
                    _snapshot = new(request, "Waiting for receiver settings");

                await Task.Delay(150, _stop.Token);
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
    }

    private async Task ReadReceiverAsync(MonitorRequest request, MonitorSettings settings, byte[] buffer)
    {
        int retrySeconds = 1;
        while (IsCurrent(request))
        {
            var (port, status) = _inventory.Select(settings);
            if (port is null)
            {
                _snapshot = new(request, status);
                retrySeconds = 1;
                await Task.Delay(250, _stop.Token);
                continue;
            }

            try
            {
                var nmea = new NmeaMonitor();
                using var serial = new SerialPort(port.Name, settings.Baud, Parity.None, 8, StopBits.One)
                {
                    Handshake = Handshake.None,
                    DtrEnable = false,
                    RtsEnable = false,
                    ReadTimeout = 300
                };
                _snapshot = new(request, $"Opening {port.Name} at {settings.Baud} baud");
                if (!IsCurrent(request))
                    return;
                serial.Open();
                string connected = $"Connected to {port} at {settings.Baud} baud";
                var connectionInventory = _inventory;
                try
                {
                    lock (_correctionGate)
                    {
                        if (_correction is not null && IsCurrent(request) && port.IsVk172 &&
                            _inventory.Select(settings).Port == port)
                        {
                            _correctionPort = port;
                            long generation = _correction.Connect(settings.SyncIntervalSeconds, settings.DriftThresholdMilliseconds);
                            nmea.RmcObserved += time =>
                            {
                                if (IsCurrent(request) && _correctionPort == port)
                                    _correction.ObserveRmc(generation, time);
                            };
                        }
                    }
                    Publish(request, connected, nmea);
                    retrySeconds = 1;

                    while (IsCurrent(request))
                    {
                        SerialReceivers latest = _inventory;
                        if (!ReferenceEquals(latest, connectionInventory))
                        {
                            if (latest.Select(settings).Port != port)
                                break;
                            connectionInventory = latest;
                        }

                        int bytesRead;
                        try { bytesRead = serial.Read(buffer, 0, buffer.Length); }
                        catch (TimeoutException) { continue; }

                        // Keep a whole read together so a rejected RMC in the same read is seen before approval.
                        lock (_correctionGate)
                        {
                            for (int i = 0; i < bytesRead; i++)
                                nmea.ReceiveByte(buffer[i], Stopwatch.GetTimestamp());
                            if (IsCurrent(request) && _correctionPort == port && _correction is not null)
                            {
                                _correction.ObserveFix(nmea.Fix);
                                var result = _correction.Synchronize();
                                if (result.Outcome != ClockWriteOutcome.Blocked)
                                {
                                    try { ClockCorrectionAudit.Append(_auditDirectory, port.Name, result); _auditError = null; }
                                    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                                    { _auditError = "Clock audit could not be saved: " + error.Message; }
                                }
                            }
                        }
                        Publish(request, connected, nmea);
                    }
                    _snapshot = new(request, "Receiver connection changed");
                }
                finally
                {
                    lock (_correctionGate)
                    {
                        if (ReferenceEquals(_request, request))
                            DisconnectCorrection();
                    }
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                _snapshot = new(request, error is UnauthorizedAccessException
                    ? $"{port.Name} is busy or access was denied. Close other GPS apps and check the port."
                    : $"{port.Name} connection failed: {error.Message}");
                for (int poll = 0; poll < retrySeconds * 4 && IsCurrent(request) &&
                    _inventory.Select(settings).Port == port; poll++)
                    await Task.Delay(250, _stop.Token);
                retrySeconds = Math.Min(retrySeconds * 2, 16);
            }
        }
    }

    private async Task ReadServiceAsync(MonitorRequest request)
    {
        while (IsCurrent(request))
        {
            ReceiverStatusFrame? frame = await GpsServiceStatus.ReadAsync(_stop.Token);
            if (!IsCurrent(request))
                return;

            _appliedServiceSettings = frame?.AppliedSettings;
            _snapshot = frame is null
                ? new(request, "Waiting for the GPS Control Windows service")
                : new(request, frame.Status, frame.Time, frame.TimeStatus, frame.Fix, frame.GpView, frame.GnView, frame.SynchronizationStatus);
            await Task.Delay(500, _stop.Token);
        }
    }

    private async Task ReadReplayAsync(MonitorRequest request, byte[] buffer)
    {
        var nmea = new NmeaMonitor();
        string replay = request.UseBundledSample ? "Replay: Built-in sample" : $"Replay: {Path.GetFileName(request.ReplayPath)}";
        Publish(request, replay, nmea);
        try
        {
            await using Stream recording = request.UseBundledSample
                ? typeof(ReceiverMonitor).Assembly.GetManifestResourceStream("GPSControl.Sample.nmea")
                    ?? throw new IOException("The built-in recording is missing.")
                : new FileStream(request.ReplayPath!, FileMode.Open, FileAccess.Read, FileShare.Read,
                    bufferSize: buffer.Length, useAsync: true);
            while (IsCurrent(request))
            {
                int count = await recording.ReadAsync(buffer, _stop.Token);
                if (count == 0)
                    break;
                for (int i = 0; i < count && IsCurrent(request); i++)
                {
                    if (nmea.ReceiveByte(buffer[i], Stopwatch.GetTimestamp()))
                    {
                        Publish(request, replay, nmea);
                        for (int poll = 0; poll < 4 && IsCurrent(request); poll++)
                            await Task.Delay(250, _stop.Token);
                    }
                }
                Publish(request, replay, nmea);
            }
            Publish(request, replay + " (finished)", nmea);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _snapshot = new(request, $"Replay could not read the file: {error.Message}");
        }

        while (IsCurrent(request))
            await Task.Delay(150, _stop.Token);
    }

    private bool IsCurrent(MonitorRequest request) =>
        !_stop.IsCancellationRequested && ReferenceEquals(_request, request);

    private void ChangeRequest(MonitorRequest request)
    {
        lock (_correctionGate)
        {
            _request = request;
            DisconnectCorrection();
        }
    }

    private void DisconnectCorrection()
    {
        _correctionPort = null;
        _correction?.Disconnect();
    }

    private void Publish(MonitorRequest request, string status, NmeaMonitor nmea)
    {
        if (IsCurrent(request))
            _snapshot = new(request, status, nmea.Time, nmea.TimeStatus, nmea.Fix, nmea.GpView, nmea.GnView,
                _auditError ?? _correction?.Status ?? "Waiting for GPS synchronization");
    }
}
