using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text.Json;

namespace GPSControl;

internal sealed class GpsWindowsService : ServiceBase
{
    public const string Name = "GPSControlReceiver";
    public const string AccountSid = "S-1-5-80-3061692026-2542407225-4291561901-669370514-3306473943";
    private readonly SecurityIdentifier _subscriber;
    private ReceiverMonitor? _receiver;
    private CancellationTokenSource? _stopping;
    private Task? _publisher;
    private Task? _settingsWorker;
    private volatile string? _settingsError;
    private readonly object _powerGate = new();
    private Task _powerChange = Task.CompletedTask;

    public GpsWindowsService(SecurityIdentifier subscriber)
    {
        _subscriber = subscriber;
        ServiceName = Name;
        AutoLog = false;
        CanStop = true;
        CanShutdown = true;
        CanHandlePowerEvent = true;
    }

    public static ServiceControllerStatus? InstalledStatus()
    {
        using var service = new ServiceController(Name);
        try { return service.Status; }
        catch (InvalidOperationException error) when (error.InnerException is Win32Exception { NativeErrorCode: 1060 })
        {
            return null; // ERROR_SERVICE_DOES_NOT_EXIST
        }
    }

    protected override void OnStart(string[] args)
    {
        using var identity = WindowsIdentity.GetCurrent();
        if (identity.User?.Value != AccountSid)
            throw new InvalidOperationException("GPS Control Receiver must run under its dedicated virtual service account.");
        if (!WindowsClock.HasSystemTimePrivilege)
            throw new InvalidOperationException("The GPS Control service account lacks the Change the system time right. Reinstall the service.");

        var settings = MonitorSettings.LoadServiceTiming(MonitorSettings.ServiceSettingsPath);
        var pipe = GpsServiceStatus.OpenServer(_subscriber);
        _stopping = new();
        var receiver = new ReceiverMonitor(auditDirectory: Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "GPS Control Receiver"));
        _receiver = receiver;
        receiver.Apply(settings);
        _settingsWorker = WatchSettingsAsync(receiver, MonitorSettings.ServiceSettingsPath,
            error => _settingsError = error, _stopping.Token);
        _publisher = GpsServiceStatus.PublishAsync(pipe, () => _settingsError is { } error
            ? receiver.Snapshot with { SynchronizationStatus = error } : receiver.Snapshot, _stopping.Token);
    }

    internal static async Task WatchSettingsAsync(ReceiverMonitor receiver, string path,
        Action<string?> reportError, CancellationToken stopping)
    {
        try
        {
            while (!stopping.IsCancellationRequested)
            {
                try
                {
                    var settings = MonitorSettings.LoadServiceTiming(path);
                    receiver.Apply(settings); // Equal settings do not disturb receiver acquisition.
                    reportError(null);
                }
                catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
                {
                    reportError("Service settings could not be loaded; keeping the last accepted values. " + error.Message);
                }
                await Task.Delay(TimeSpan.FromSeconds(1), stopping);
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested) { }
    }

    protected override void OnStop() => StopReceiver();

    protected override void OnShutdown() => StopReceiver();

    protected override bool OnPowerEvent(PowerBroadcastStatus powerStatus)
    {
        if (powerStatus is PowerBroadcastStatus.Suspend or PowerBroadcastStatus.ResumeAutomatic or PowerBroadcastStatus.ResumeSuspend)
        {
            lock (_powerGate)
            {
                if (_stopping is not null && _receiver is { } receiver)
                {
                    bool suspended = powerStatus == PowerBroadcastStatus.Suspend;
                    _powerChange = _powerChange.ContinueWith(_ => receiver.SetSuspended(suspended),
                        CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
                }
            }
        }
        return true;
    }

    private void StopReceiver()
    {
        using var stopping = Interlocked.Exchange(ref _stopping, null);
        if (stopping is null)
            return;

        Task powerChange;
        lock (_powerGate) powerChange = _powerChange;
        stopping.Cancel();
        try
        {
            Task.WhenAll(_receiver!.StopAsync(), _publisher!, _settingsWorker!, powerChange).WaitAsync(ReceiverMonitor.ShutdownTimeout)
                .GetAwaiter().GetResult();
        }
        catch (System.TimeoutException error)
        {
            Trace.TraceError(error.Message);
            ExitCode = 1460; // ERROR_TIMEOUT. Process exit releases any remaining driver handle.
        }
        catch (Exception error)
        {
            Trace.TraceError(error.Message);
            ExitCode = 1064; // ERROR_EXCEPTION_IN_SERVICE.
        }
        finally
        {
            _receiver = null;
        }
    }
}
