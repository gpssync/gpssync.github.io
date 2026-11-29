using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace GPSControl.Tests;

internal static class ServicePreferencesTests
{
    public static async Task<int> RunAsync()
    {
        int checks = 0;
        string temporary = Path.Combine(Path.GetTempPath(), "gps-service-preferences-" + Guid.NewGuid().ToString("N"));
        string shared = Path.Combine(temporary, "service", "monitor.json");
        Directory.CreateDirectory(Path.GetDirectoryName(shared)!);
        try
        {
            var status = GPSControl.Program.ManageService("Status");
            Check(status.ExitCode == 0 && (status.Output.Contains("GPSControlReceiver", StringComparison.Ordinal) ||
                status.Output.Contains("GPS Control Receiver is not installed.", StringComparison.Ordinal)),
                "The shipped service launcher executes its complete embedded script without exceeding the Windows command-line limit");
            var unicodeStatus = GPSControl.Program.ManageService("Status", Path.Combine(temporary, "東京's", "GPSControl.exe"));
            Check(unicodeStatus.ExitCode == 0, "The standard-input service launcher preserves non-ASCII text and quoted executable paths");

            var resume = await ApplyDuringResume();
            Check(resume.Joined, "A settings apply blocked at the correction gate completes after resume");
            Check(resume.ResumedWithNewTiming, "A concurrent timing reload cannot restore the suspended state after resume");
            var audit = PublishAuditFailure(temporary);
            Check(audit.Failed, "The audit test exercises an actual append failure");
            Check(audit.Published, "The service snapshot preserves the actual audit error shown by standalone synchronization status");

            var requested = new MonitorSettings(1, false, "COM7", "synthetic-device", 115200, true, 17, 3250);
            var expected = MonitorSettings.Defaults with { SyncIntervalSeconds = 17, DriftThresholdMilliseconds = 3250 };
            Check(requested.ServiceTiming == expected, "Only timing preferences are projected onto service defaults");
            requested.SaveServiceTiming(shared);
            Check(MonitorSettings.LoadServiceTiming(shared) == expected, "Service timing round trip preserves a nondefault interval and threshold");
            Check(MonitorSettings.Load(shared) == expected, "Saved service preferences contain no desktop receiver or display override");
            requested.Save(shared);
            Check(MonitorSettings.LoadServiceTiming(shared) == expected, "Reading valid non-timing fields cannot reconfigure the service receiver");
            File.WriteAllText(shared, """{"SchemaVersion":1,"AutomaticPort":true,"Baud":9600}""");
            Check(MonitorSettings.LoadServiceTiming(shared) == MonitorSettings.Defaults, "Older preferences inherit the original interval and threshold defaults");
            foreach (var boundary in new[]
            {
                MonitorSettings.Defaults with { SyncIntervalSeconds = 1, DriftThresholdMilliseconds = 100 },
                MonitorSettings.Defaults with { SyncIntervalSeconds = 86400, DriftThresholdMilliseconds = 60000 }
            })
            {
                boundary.SaveServiceTiming(shared);
                Check(MonitorSettings.LoadServiceTiming(shared) == boundary, "Supported service timing boundary is preserved");
            }
            foreach (var invalid in new[]
            {
                expected with { SyncIntervalSeconds = 0 }, expected with { SyncIntervalSeconds = 86401 },
                expected with { DriftThresholdMilliseconds = 99 }, expected with { DriftThresholdMilliseconds = 60001 }
            })
            {
                File.WriteAllText(shared, JsonSerializer.Serialize(invalid));
                Reject(() => MonitorSettings.LoadServiceTiming(shared), "Out-of-range service timing is rejected");
            }
            foreach (string invalid in new[] { "{bad", "{}", """{"SchemaVersion":99,"AutomaticPort":true,"Baud":9600}""", new string('x', 16385) })
            {
                File.WriteAllText(shared, invalid);
                Reject(() => MonitorSettings.LoadServiceTiming(shared), "Malformed, unsupported or oversized service preferences are rejected");
            }
            File.Delete(shared);
            Reject(() => MonitorSettings.LoadServiceTiming(shared), "Missing service preferences do not silently reset startup timing");
            string unavailable = Path.Combine(temporary, "not-installed", "monitor.json");
            Reject(() => expected.SaveServiceTiming(unavailable), "Saving requires an installer-prepared service preferences directory");
            Check(!Directory.Exists(Path.GetDirectoryName(unavailable)), "Saving cannot create an unprotected service preferences directory");

            expected.SaveServiceTiming(shared);
            var receiver = new ReceiverMonitor(synchronize: false, discover: () => SerialReceivers.Empty);
            using var stopping = new CancellationTokenSource();
            string? reported = null;
            int reports = 0;
            Task watcher = GpsWindowsService.WatchSettingsAsync(receiver, shared, error =>
            {
                Volatile.Write(ref reported, error);
                Interlocked.Increment(ref reports);
            }, stopping.Token);
            try
            {
                await Until(() => receiver.Snapshot.Request.Settings == expected, "Initial service preferences were not applied");
                Check(receiver.Snapshot.Request.Settings == expected, "Settings load without any status viewer or physical receiver");
                MonitorRequest unchanged = receiver.Snapshot.Request;
                int previousReports = Volatile.Read(ref reports);
                await Until(() => Volatile.Read(ref reports) > previousReports, "Unchanged preferences were not polled");
                Check(ReferenceEquals(unchanged, receiver.Snapshot.Request), "Polling equal settings does not retire the current receiver generation");

                var changed = expected with { SyncIntervalSeconds = 90, DriftThresholdMilliseconds = 1500 };
                changed.SaveServiceTiming(shared);
                await Until(() => receiver.Snapshot.Request.Settings == changed, "Changed service preferences were not applied");
                Check(!ReferenceEquals(unchanged, receiver.Snapshot.Request), "A live timing change retires the old receiver generation");
                Check(receiver.Snapshot.Request.Settings == changed, "A running service reloads both selected values without a desktop viewer");
                MonitorRequest lastAccepted = receiver.Snapshot.Request;
                foreach (string? invalid in new string?[] { "{bad", new string('x', 16385), null })
                {
                    if (invalid is null) File.Delete(shared); else File.WriteAllText(shared, invalid);
                    previousReports = Volatile.Read(ref reports);
                    await Until(() => Volatile.Read(ref reports) > previousReports && Volatile.Read(ref reported) is not null,
                        "The service did not report unreadable preferences");
                    Check(ReferenceEquals(lastAccepted, receiver.Snapshot.Request), "Invalid or deleted runtime preferences retain the last applied timing");
                    Check(Volatile.Read(ref reported)!.Contains("last accepted values", StringComparison.Ordinal), "A settings failure is reported instead of claiming default timing was applied");
                }
                expected.SaveServiceTiming(shared);
                await Until(() => receiver.Snapshot.Request.Settings == expected && Volatile.Read(ref reported) is null,
                    "The service did not recover after valid preferences returned");
                Check(Volatile.Read(ref reported) is null && receiver.Snapshot.Request.Settings == expected,
                    "Valid replacement preferences recover automatically and clear the error");
                stopping.Cancel();
                await watcher.WaitAsync(TimeSpan.FromSeconds(2));
                Check(watcher.IsCompletedSuccessfully, "Service preferences polling drains promptly on cancellation");
            }
            finally
            {
                stopping.Cancel();
                await watcher.WaitAsync(TimeSpan.FromSeconds(2));
                await receiver.StopAsync().WaitAsync(ReceiverMonitor.ShutdownTimeout);
            }
            var restarted = new ReceiverMonitor(synchronize: false, discover: () => SerialReceivers.Empty);
            try
            {
                restarted.Apply(MonitorSettings.LoadServiceTiming(shared));
                Check(restarted.Snapshot.Request.Settings == expected, "A restarted service reads the persisted choices before starting receiver work");
            }
            finally { await restarted.StopAsync().WaitAsync(ReceiverMonitor.ShutdownTimeout); }

            var ui = await SaveFromServiceWindow(temporary, shared, expected);
            Check(ui.LoadedShared, "Service window displays shared timing rather than unrelated local defaults");
            Check(ui.TimingEditable, "Interval, threshold and Save remain available while the service is stopped");
            Check(ui.ReceiverLocked, "Service window keeps receiver and baud ownership controls disabled");
            Check(ui.SavedShared, "Saving in the actual service window persists both values for the next service start");
            Check(ui.SavedLocal, "The app retains the same timing values in its own saved preferences");
            Check(ui.PreservedReceiver, "Saving service timing preserves the independently saved standalone receiver, identity and baud rate");
            Check(ui.AwaitingAcknowledgement, "Saving without a running service does not claim the service applied the values");
        }
        finally { Directory.Delete(temporary, recursive: true); }
        return checks;

        void Check(bool condition, string context)
        {
            if (!condition) throw new InvalidOperationException(context);
            checks++;
        }
        void Reject(Action action, string context)
        {
            bool rejected = false;
            try { action(); }
            catch (Exception error) when (error is InvalidDataException or IOException or JsonException) { rejected = true; }
            Check(rejected, context);
        }
    }

    private static async Task Until(Func<bool> condition, string failure)
    {
        var elapsed = Stopwatch.StartNew();
        while (!condition())
        {
            if (elapsed.Elapsed > TimeSpan.FromSeconds(6)) throw new InvalidOperationException(failure);
            await Task.Delay(25);
        }
    }

    private static async Task<(bool Joined, bool ResumedWithNewTiming)> ApplyDuringResume()
    {
        var receiver = new ReceiverMonitor(synchronize: false, discover: () => SerialReceivers.Empty);
        var next = MonitorSettings.Defaults with { SyncIntervalSeconds = 17, DriftThresholdMilliseconds = 3250 };
        object gate = typeof(ReceiverMonitor).GetField("_correctionGate", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(receiver)!;
        using var attempted = new ManualResetEventSlim();
        Exception? applyError = null;
        var applyThread = new Thread(() =>
        {
            attempted.Set();
            try { receiver.Apply(next); }
            catch (Exception error) { applyError = error; }
        }) { IsBackground = true };
        try
        {
            receiver.Apply(MonitorSettings.Defaults);
            receiver.SetSuspended(true);
            lock (gate)
            {
                applyThread.Start();
                if (!attempted.Wait(TimeSpan.FromSeconds(2)) ||
                    !SpinWait.SpinUntil(() => (applyThread.ThreadState & System.Threading.ThreadState.WaitSleepJoin) != 0,
                        TimeSpan.FromSeconds(2)))
                    throw new TimeoutException("The settings apply did not reach the held correction gate.");
                // The old Apply captured Suspended=true before waiting for this gate.
                receiver.SetSuspended(false);
            }
            bool joined = applyThread.Join(TimeSpan.FromSeconds(2));
            if (applyError is not null) throw new InvalidOperationException("Concurrent settings apply failed.", applyError);
            return (joined, joined && !receiver.Snapshot.Request.Suspended && receiver.Snapshot.Request.Settings == next);
        }
        finally
        {
            if (applyThread.IsAlive) applyThread.Join(TimeSpan.FromSeconds(2));
            await receiver.StopAsync().WaitAsync(ReceiverMonitor.ShutdownTimeout);
        }
    }

    private static (bool Failed, bool Published) PublishAuditFailure(string temporary)
    {
        string blocked = Path.Combine(temporary, "audit-parent-is-a-file");
        File.WriteAllText(blocked, "This fixture prevents the audit directory from being created.");
        string? message = null;
        try { ClockCorrectionAudit.Append(blocked, "synthetic", new(CorrectionState.Apply, ClockWriteOutcome.Verified)); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { message = "Clock audit could not be saved: " + error.Message; }
        if (message is null) return (false, false);

        // Exercise the publication boundary without starting discovery, serial or service workers.
        var receiver = (ReceiverMonitor)RuntimeHelpers.GetUninitializedObject(typeof(ReceiverMonitor));
        var request = new MonitorRequest(MonitorSettings.Defaults);
        using var stopping = new CancellationTokenSource();
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        typeof(ReceiverMonitor).GetField("_request", fields)!.SetValue(receiver, request);
        typeof(ReceiverMonitor).GetField("_stop", fields)!.SetValue(receiver, stopping);
        typeof(ReceiverMonitor).GetField("_correctionGate", fields)!.SetValue(receiver, new object());
        typeof(ReceiverMonitor).GetField("_auditError", fields)!.SetValue(receiver, message);
        typeof(ReceiverMonitor).GetMethod("Publish", fields)!.Invoke(receiver, new object[] { request, "Synthetic live status", new NmeaMonitor() });
        return (true, receiver.Snapshot.SynchronizationStatus == message && receiver.SynchronizationStatus == message);
    }

    private sealed record WindowResult(bool LoadedShared, bool TimingEditable, bool ReceiverLocked,
        bool SavedShared, bool SavedLocal, bool PreservedReceiver, bool AwaitingAcknowledgement);

    private static async Task<WindowResult> SaveFromServiceWindow(string temporary, string shared, MonitorSettings expected)
    {
        string local = Path.Combine(temporary, "desktop", "monitor.json");
        var standalone = new MonitorSettings(1, false, "COM7", "synthetic-standalone", 4800, true, 12, 2222);
        standalone.Save(local);
        var completed = new TaskCompletionSource<WindowResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                using var form = new MonitorForm(true, local, synchronize: false,
                    createReceiver: () => new ReceiverMonitor(synchronize: false, discover: () => SerialReceivers.Empty), serviceSettingsPath: shared)
                { Opacity = 0, ShowInTaskbar = false };
                var interval = (NumericUpDown)form.Controls.Find("syncIntervalInput", true).Single();
                var threshold = (NumericUpDown)form.Controls.Find("driftThresholdInput", true).Single();
                var save = (Button)form.Controls.Find("saveButton", true).Single();
                var status = form.Controls.Find("settingsStatus", true).Single();
                bool loaded = false, editable = false, locked = false, clicked = false;
                var elapsed = Stopwatch.StartNew();
                long savedAt = 0;
                using var timer = new System.Windows.Forms.Timer { Interval = 25 };
                timer.Tick += (_, _) =>
                {
                    try
                    {
                        if (elapsed.Elapsed > TimeSpan.FromSeconds(10)) throw new TimeoutException(
                            $"Service settings window did not finish its save test. Clicked={clicked}; SaveEnabled={save.Enabled}; Status={status.Text}");
                        if (!clicked && status.Text.StartsWith("Saved service timing loaded", StringComparison.Ordinal))
                        {
                            loaded = interval.Value == expected.SyncIntervalSeconds && threshold.Value == expected.DriftThresholdMilliseconds / 1000m;
                            editable = interval.Enabled && threshold.Enabled && save.Enabled;
                            locked = new[] { "automaticPortCheck", "portInput", "baudInput" }
                                .All(name => !form.Controls.Find(name, true).Single().Enabled);
                            interval.Value = 90;
                            threshold.Value = 1.5m;
                            clicked = true;
                            save.PerformClick();
                        }
                        if (clicked && save.Enabled && status.Text.StartsWith("Service timing saved;", StringComparison.Ordinal))
                        {
                            savedAt = savedAt == 0 ? Stopwatch.GetTimestamp() : savedAt;
                            if (Stopwatch.GetElapsedTime(savedAt) < TimeSpan.FromMilliseconds(1100)) return;
                            var changed = expected with { SyncIntervalSeconds = 90, DriftThresholdMilliseconds = 1500 };
                            completed.TrySetResult(new(loaded, editable, locked,
                                MonitorSettings.LoadServiceTiming(shared) == changed,
                                MonitorSettings.Load(local)?.ServiceTiming == changed,
                                MonitorSettings.Load(local) == standalone with { SyncIntervalSeconds = 90, DriftThresholdMilliseconds = 1500 },
                                status.Text.Contains("awaiting", StringComparison.OrdinalIgnoreCase)));
                            timer.Stop();
                            form.Close();
                        }
                    }
                    catch (Exception error)
                    {
                        timer.Stop();
                        completed.TrySetException(error);
                        form.Close();
                    }
                };
                timer.Start();
                Application.Run(form);
                if (!completed.Task.IsCompleted) completed.TrySetException(new InvalidOperationException("Service settings window closed before verification."));
            }
            catch (Exception error) { completed.TrySetException(error); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return await completed.Task.WaitAsync(TimeSpan.FromSeconds(15));
    }
}
