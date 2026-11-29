using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Principal;
using System.ServiceProcess;
using TimeoutException = System.TimeoutException;

namespace GPSControl.Tests;

internal static class ResponsivenessTests
{
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    public static async Task<int> RunAsync()
    {
        int checks = 0;
        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
            checks++;
        }

        async Task CheckCoreResponsiveness()
        {
            var statusReceiver = new ReceiverMonitor(synchronize: false, discover: () => SerialReceivers.Empty);
            try
            {
                typeof(ReceiverMonitor).GetField("_auditError", PrivateInstance)!.SetValue(statusReceiver, "Synthetic audit failure");
                using var held = new GateHold(Gate(statusReceiver));
                string status = statusReceiver.SynchronizationStatus;
                Check(!held.TimedOut, "Reading Windows synchronization status must not wait for an in-flight clock or audit operation");
                Check(status == "Synthetic audit failure", "The nonblocking status read retains audit failure reporting");
            }
            finally { await statusReceiver.StopAsync().WaitAsync(ReceiverMonitor.ShutdownTimeout); }

            // A worker can finish before StopAsync reaches its await. Exercise that exact completion boundary.
            var completedReceiver = (ReceiverMonitor)RuntimeHelpers.GetUninitializedObject(typeof(ReceiverMonitor));
            foreach (var (name, value) in new (string, object)[]
            {
                ("_stop", new CancellationTokenSource()), ("_stopGate", new object()), ("_correctionGate", new object()),
                ("_worker", Task.CompletedTask), ("_inventoryWorker", Task.CompletedTask)
            }) typeof(ReceiverMonitor).GetField(name, PrivateInstance)!.SetValue(completedReceiver, value);
            try
            {
                using var held = new GateHold(Gate(completedReceiver));
                Task stopped = completedReceiver.StopAsync();
                Check(!held.TimedOut && !stopped.IsCompleted, "Windows StopAsync returns a drain task when completed workers still need the native gate");
                Check(ReferenceEquals(stopped, completedReceiver.StopAsync()), "Repeated shutdown retains the same deferred drain task");
                var cancellation = (CancellationTokenSource)typeof(ReceiverMonitor).GetField("_stop", PrivateInstance)!.GetValue(completedReceiver)!;
                Check(cancellation.IsCancellationRequested, "Deferred shutdown cancels the receiver immediately");
                held.Release();
                await stopped.WaitAsync(ReceiverMonitor.ShutdownTimeout);
                Check(stopped.IsCompletedSuccessfully, "Deferred Windows shutdown completes after the native gate is released");
            }
            finally { await completedReceiver.StopAsync().WaitAsync(ReceiverMonitor.ShutdownTimeout); }
        }

        string temporary = Path.Combine(Path.GetTempPath(), "gps-windows-responsiveness-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temporary);
        try
        {
            foreach (string action in new[] { "replay", "replay-power", "save", "return", "power", "failed-save" })
            {
                var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var thread = new Thread(() =>
                {
                    Exception? failure = null;
                    ReceiverMonitor? receiver = null;
                    Task? pending = null;
                    try
                    {
                        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException, threadScope: true);
                        string path = Path.Combine(temporary, action, "monitor.json");
                        if (action == "failed-save") Directory.CreateDirectory(path);
                        else MonitorSettings.Defaults.Save(path);
                        receiver = new ReceiverMonitor(synchronize: false, discover: () => SerialReceivers.Empty);
                        using var form = new MonitorForm(false, path, synchronize: false, createReceiver: () => receiver)
                        { Opacity = 0, ShowInTaskbar = false };
                        T Control<T>(string name) where T : Control => (T)form.Controls.Find(name, true).Single();
                        Task Pending() => (Task)typeof(MonitorForm).GetField("_sourceChange", PrivateInstance)!.GetValue(form)!;
                        async Task Until(Func<bool> condition, string message)
                        {
                            var elapsed = Stopwatch.StartNew();
                            while (!condition() && elapsed.Elapsed < TimeSpan.FromSeconds(5)) await Task.Delay(25);
                            if (!condition()) throw new TimeoutException(message);
                        }
                        using var heartbeat = new System.Windows.Forms.Timer { Interval = 50 };
                        int ticks = 0;
                        heartbeat.Tick += (_, _) => ticks++;
                        form.Shown += async (_, _) =>
                        {
                            try
                            {
                                await Until(() => Control<Button>("saveButton").Enabled && Control<Button>("sampleButton").Enabled &&
                                    Control<Button>("replayButton").Enabled &&
                                    Control<Label>("settingsStatus").Text.StartsWith(action == "failed-save"
                                        ? "Settings could not be loaded." : "Saved receiver settings loaded.", StringComparison.Ordinal),
                                    "The Windows test window did not finish loading");
                                if (action == "failed-save")
                                {
                                    Control<Button>("saveButton").PerformClick();
                                    await Until(() => Control<Label>("settingsStatus").Text.StartsWith("Settings could not be saved.", StringComparison.Ordinal),
                                        "The failed Windows Save was not reported");
                                    pending = Pending();
                                    Check(pending.IsFaulted && Directory.Exists(path), "A real failed Save is reported and preserves the conflicting destination");
                                    form.Close();
                                    return;
                                }
                                if (action == "return")
                                {
                                    Control<Button>("sampleButton").PerformClick();
                                    await Until(() => receiver.Replaying && Control<Button>("replayButton").Enabled,
                                        "Replay setup did not finish before return testing");
                                }
                                MonitorRequest before = receiver.Snapshot.Request;
                                using var held = new GateHold(Gate(receiver));
                                heartbeat.Start();
                                if (action == "save")
                                {
                                    Control<NumericUpDown>("syncIntervalInput").Value = 17;
                                    Control<NumericUpDown>("driftThresholdInput").Value = 3.25m;
                                    Control<Button>("saveButton").PerformClick();
                                }
                                else if (action is "power" or "replay-power")
                                {
                                    if (action == "replay-power") Control<Button>("sampleButton").PerformClick();
                                    var wndProc = typeof(MonitorForm).GetMethod("WndProc", PrivateInstance)!;
                                    wndProc.Invoke(form, new object[] { Message.Create(form.Handle, 0x0218, 0x0004, 0) });
                                    wndProc.Invoke(form, new object[] { Message.Create(form.Handle, 0x0218, 0x0012, 0) });
                                }
                                else Control<Button>(action == "replay" ? "sampleButton" : "replayButton").PerformClick();
                                Check(!held.TimedOut, "The Windows " + action + " handler returns while the backend gate is held");
                                pending = Pending();
                                Check(!pending.IsCompleted, "The Windows " + action + " operation remains tracked until its gate is available");
                                await Until(() => !Control<Button>("saveButton").Enabled && !Control<Button>("replayButton").Enabled &&
                                    !Control<Button>("sampleButton").Enabled, "Windows source controls did not enter their pending state");
                                Check(ReferenceEquals(before, receiver.Snapshot.Request), "Pending Windows " + action + " preserves the current request until serialized retirement");
                                await Task.Delay(650);
                                Check(!held.TimedOut && ticks >= 2, "The actual Windows refresh timer and UI dispatcher remain responsive during " + action);
                                if (action is "return" or "power" or "replay-power")
                                {
                                    held.Release();
                                    await pending.WaitAsync(TimeSpan.FromSeconds(3));
                                    if (action == "replay-power")
                                    {
                                        await Until(() => Control<Label>("settingsStatus").Text.StartsWith("Replay active.", StringComparison.Ordinal),
                                            "Replay completion was not displayed after the queued power events");
                                        Check(receiver.Replaying && !receiver.Snapshot.Request.Suspended,
                                            "Suspend and resume queued during a pending Windows replay retain the selected replay source");
                                    }
                                    else Check(!receiver.Replaying && !receiver.Snapshot.Request.Suspended,
                                            "Return and ordered power updates finish in the live resumed state");
                                    form.Close();
                                }
                                else
                                {
                                    form.Close();
                                    Check(form.Visible && !form.Enabled, "Windows Close dispatches and waits for pending work without blocking the UI");
                                    int beforeClose = ticks;
                                    await Task.Delay(250);
                                    Check(!held.TimedOut && ticks > beforeClose, "The Windows dispatcher remains responsive while Close drains pending work");
                                    held.Release();
                                }
                            }
                            catch (Exception error) { failure = error; form.Close(); }
                            finally { heartbeat.Stop(); }
                        };
                        Application.Run(form);
                        if (failure is not null) throw failure;
                        Check(pending is { IsCompleted: true }, "Closing the Windows test window drains its retained source operation");
                        Check(receiver.StopAsync().IsCompletedSuccessfully, "Windows form closing completes the receiver drain");
                        if (action == "save")
                            Check(MonitorSettings.Load(path) is { SyncIntervalSeconds: 17, DriftThresholdMilliseconds: 3250 },
                                "Closing during Windows Save preserves the requested interval and threshold");
                        completed.TrySetResult();
                    }
                    catch (Exception error) { completed.TrySetException(error); }
                    finally { receiver?.StopAsync().WaitAsync(ReceiverMonitor.ShutdownTimeout).GetAwaiter().GetResult(); }
                }) { IsBackground = true };
                thread.SetApartmentState(ApartmentState.STA);
                thread.Start();
                await completed.Task.WaitAsync(TimeSpan.FromSeconds(30));
                Check(thread.Join(TimeSpan.FromSeconds(3)), "The Windows responsiveness test thread exits cleanly");
            }

            await CheckCoreResponsiveness();
            var replayReceiver = new ReceiverMonitor(synchronize: false, discover: () => SerialReceivers.Empty);
            try
            {
                replayReceiver.Apply(MonitorSettings.Defaults);
                replayReceiver.ReplaySample();
                replayReceiver.SetSuspended(true);
                Check(replayReceiver.Snapshot.Request is { Suspended: true, UseBundledSample: true },
                    "Suspending preserves the selected bundled recording");
                replayReceiver.SetSuspended(false);
                Check(replayReceiver.Snapshot.Request is { Suspended: false, UseBundledSample: true },
                    "Resuming preserves bundled replay instead of opening a live receiver");
                string recording = Path.GetFullPath("samples/synthetic-vk172.nmea");
                replayReceiver.Replay(recording);
                replayReceiver.SetSuspended(true);
                Check(replayReceiver.Snapshot.Request is { Suspended: true } suspended && suspended.ReplayPath == recording,
                    "Suspending preserves the selected recording file");
                replayReceiver.SetSuspended(false);
                Check(replayReceiver.Snapshot.Request is { Suspended: false } resumed && resumed.ReplayPath == recording,
                    "Resuming preserves the recording path and its replay-only trust boundary");
                replayReceiver.ReturnToLive();
                Check(!replayReceiver.Replaying && replayReceiver.Snapshot.Request.Settings == MonitorSettings.Defaults,
                    "Return to live remains the explicit operation that restores the saved receiver after replay power events");
            }
            finally { await replayReceiver.StopAsync().WaitAsync(ReceiverMonitor.ShutdownTimeout); }
            var serviceReceiver = new ReceiverMonitor(synchronize: false, discover: () => SerialReceivers.Empty);
            using var identity = WindowsIdentity.GetCurrent();
            using var service = new GpsWindowsService(identity.User!);
            using var serviceStopping = new CancellationTokenSource();
            typeof(GpsWindowsService).GetField("_receiver", PrivateInstance)!.SetValue(service, serviceReceiver);
            typeof(GpsWindowsService).GetField("_stopping", PrivateInstance)!.SetValue(service, serviceStopping);
            typeof(GpsWindowsService).GetField("_publisher", PrivateInstance)!.SetValue(service, Task.CompletedTask);
            typeof(GpsWindowsService).GetField("_settingsWorker", PrivateInstance)!.SetValue(service, Task.CompletedTask);
            try
            {
                using var held = new GateHold(Gate(serviceReceiver));
                var power = typeof(GpsWindowsService).GetMethod("OnPowerEvent", PrivateInstance)!;
                power.Invoke(service, new object[] { PowerBroadcastStatus.Suspend });
                power.Invoke(service, new object[] { PowerBroadcastStatus.ResumeAutomatic });
                Check(!held.TimedOut, "Windows service power callbacks return without waiting for a native operation");
                var pending = (Task)typeof(GpsWindowsService).GetField("_powerChange", PrivateInstance)!.GetValue(service)!;
                Check(!pending.IsCompleted, "The service retains its ordered power operations until they finish");
                Task stopped = Task.Run(() => typeof(GpsWindowsService).GetMethod("OnStop", PrivateInstance)!.Invoke(service, null));
                await Task.Delay(200);
                Check(!stopped.IsCompleted, "Windows service shutdown waits for queued power operations");
                held.Release();
                await stopped.WaitAsync(ReceiverMonitor.ShutdownTimeout);
                Check(pending.IsCompletedSuccessfully && !serviceReceiver.Snapshot.Request.Suspended,
                    "Windows service shutdown drains ordered suspend/resume updates in the resumed state");
                Check(serviceReceiver.StopAsync().IsCompletedSuccessfully, "Windows service power testing leaves no receiver work running");
            }
            finally { await serviceReceiver.StopAsync().WaitAsync(ReceiverMonitor.ShutdownTimeout); }
        }
        finally { Directory.Delete(temporary, recursive: true); }
        return checks;
    }

    private static object Gate(ReceiverMonitor receiver) => typeof(ReceiverMonitor).GetField("_correctionGate", PrivateInstance)!.GetValue(receiver)!;

    private sealed class GateHold : IDisposable
    {
        private readonly ManualResetEventSlim _entered = new();
        private readonly ManualResetEventSlim _release = new();
        private readonly Thread _thread;
        private int _timedOut;
        public bool TimedOut => Volatile.Read(ref _timedOut) != 0;
        public GateHold(object gate)
        {
            _thread = new Thread(() =>
            {
                lock (gate)
                {
                    _entered.Set();
                    if (!_release.Wait(TimeSpan.FromSeconds(5))) Volatile.Write(ref _timedOut, 1);
                }
            }) { IsBackground = true };
            _thread.Start();
            if (!_entered.Wait(TimeSpan.FromSeconds(3))) throw new TimeoutException("The native gate fixture did not start");
        }
        public void Release() => _release.Set();
        public void Dispose()
        {
            Release();
            if (!_thread.Join(TimeSpan.FromSeconds(3))) throw new TimeoutException("The native gate fixture did not finish");
            _entered.Dispose();
            _release.Dispose();
        }
    }
}
