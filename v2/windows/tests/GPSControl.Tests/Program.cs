using System.Diagnostics;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using GPSControl;
using GPSControl.Tests;

if (args is ["--desktop-instance-hold", var instanceSuffix, var readyFile])
{
    using var identity = WindowsIdentity.GetCurrent();
    bool elevated = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    if (!elevated) throw new InvalidOperationException("The first-instance integration probe requires elevation.");
    using var instance = new DesktopInstance(instanceSuffix);
    if (!instance.IsFirst) throw new InvalidOperationException("The integration probe name is already in use.");
    File.WriteAllText(readyFile, System.Text.Json.JsonSerializer.Serialize(new { elevated, firstInstance = true, instanceSuffix }));
    if (!instance.RestoreRequested.WaitOne(TimeSpan.FromSeconds(90)))
        throw new TimeoutException("The ordinary-user restore request did not reach the elevated first instance.");
    File.WriteAllText(readyFile + ".passed", "Elevated first instance received the ordinary-user restore request.");
    Console.WriteLine("PASS: elevated-first ordinary-user window recovery signal.");
    return;
}
if (args is ["--desktop-instance-signal", var targetInstance])
{
    using var identity = WindowsIdentity.GetCurrent();
    if (new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
        throw new InvalidOperationException("The second-instance integration probe must be an ordinary-user process.");
    using var instance = new DesktopInstance(targetInstance);
    if (instance.IsFirst) throw new InvalidOperationException("The elevated first-instance integration probe is missing.");
    instance.RestoreRequested.Set();
    Console.WriteLine("PASS: ordinary-user launch can restore its elevated first instance.");
    return;
}

if (args is ["--service-admin-invoke-test", var stagedExecutable, var serviceAction] &&
    serviceAction is "Status" or "Install" or "Start" or "Stop" or "Remove")
{
    var result = GPSControl.Program.ManageService(serviceAction, stagedExecutable);
    Console.WriteLine(result.Output);
    Environment.ExitCode = result.ExitCode;
    return;
}

if (args is ["--capture-window", var destination])
{
    var completed = new TaskCompletionSource();
    var thread = new Thread(() =>
    {
        string settings = Path.Combine(Path.GetTempPath(), "gps-control-capture-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            Application.EnableVisualStyles();
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            using var form = new MonitorForm(false, settings, createReceiver: () => new ReceiverMonitor(new(TimeProvider.System, _ => 1314)))
            { Opacity = 0, ShowInTaskbar = false };
            using var timer = new System.Windows.Forms.Timer { Interval = 1500 };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                using var bitmap = new System.Drawing.Bitmap(form.Width, form.Height);
                form.DrawToBitmap(bitmap, new System.Drawing.Rectangle(0, 0, form.Width, form.Height));
                bitmap.Save(destination, System.Drawing.Imaging.ImageFormat.Png);
                form.Close();
            };
            timer.Start();
            Application.Run(form);
            completed.SetResult();
        }
        catch (Exception error) { completed.SetException(error); }
        finally { if (File.Exists(settings)) File.Delete(settings); }
    });
    thread.SetApartmentState(ApartmentState.STA);
    thread.Start();
    await completed.Task.WaitAsync(TimeSpan.FromSeconds(20));
    Console.WriteLine("PASS: current Windows interface rendered with an isolated test clock.");
    return;
}

if (args is ["--service-status-test"])
{
    var status = await GpsServiceStatus.ReadAsync(CancellationToken.None);
    if (status is null) throw new InvalidOperationException("The dedicated synchronization service status was not authenticated.");
    Console.WriteLine("PASS: authenticated synchronization service status is available.");
    return;
}

if (args.Length is 3 or 4 && args[0] == "--service-timing-test")
{
    int interval = int.Parse(args[1]), threshold = int.Parse(args[2]);
    bool expectError = args.Length == 4 && args[3] == "error";
    var deadline = Stopwatch.StartNew();
    while (deadline.Elapsed < TimeSpan.FromSeconds(12))
    {
        var frame = await GpsServiceStatus.ReadAsync(CancellationToken.None);
        if (frame?.AppliedSettings is { } applied && applied.SyncIntervalSeconds == interval &&
            applied.DriftThresholdMilliseconds == threshold &&
            frame.SynchronizationStatus.StartsWith("Service settings could not be loaded", StringComparison.Ordinal) == expectError)
        {
            Console.WriteLine($"PASS: authenticated service applied interval {interval}s, threshold {threshold}ms.");
            return;
        }
        await Task.Delay(300);
    }
    throw new Exception("The service did not acknowledge the expected timing settings.");
}

if (args is ["--service-ui-timing-test", var uiIntervalText, var uiThresholdText, var capturePath])
{
    int interval = int.Parse(uiIntervalText), threshold = int.Parse(uiThresholdText);
    var completed = new TaskCompletionSource();
    var thread = new Thread(() =>
    {
        try
        {
            Application.EnableVisualStyles();
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            using var form = new MonitorForm(useService: true) { Opacity = 0, ShowInTaskbar = false };
            T Control<T>(string name) where T : Control => (T)form.Controls.Find(name, true).Single();
            using var timer = new System.Windows.Forms.Timer { Interval = 100 };
            var elapsed = Stopwatch.StartNew();
            bool saved = false;
            timer.Tick += (_, _) =>
            {
                try
                {
                    if (elapsed.Elapsed > TimeSpan.FromSeconds(20)) throw new Exception("Service UI timing acknowledgement timed out.");
                    if (!saved && Control<Label>("settingsStatus").Text.StartsWith("Service applied:", StringComparison.Ordinal))
                    {
                        if (Control<CheckBox>("automaticPortCheck").Enabled || Control<NumericUpDown>("baudInput").Enabled)
                            throw new Exception("Service receiver controls must remain read-only.");
                        Control<NumericUpDown>("syncIntervalInput").Value = interval;
                        Control<NumericUpDown>("driftThresholdInput").Value = threshold / 1000m;
                        Control<Button>("saveButton").PerformClick();
                        saved = true;
                    }
                    else if (saved && Control<Label>("settingsStatus").Text == FormattableString.Invariant(
                        $"Service applied: every {interval} s; threshold {threshold / 1000m:0.000} s."))
                    {
                        using var bitmap = new System.Drawing.Bitmap(form.Width, form.Height);
                        form.DrawToBitmap(bitmap, new System.Drawing.Rectangle(0, 0, form.Width, form.Height));
                        bitmap.Save(capturePath, System.Drawing.Imaging.ImageFormat.Png);
                        timer.Stop(); form.Close();
                    }
                }
                catch (Exception error) { timer.Stop(); completed.TrySetException(error); form.Close(); }
            };
            timer.Start(); Application.Run(form); completed.TrySetResult();
        }
        catch (Exception error) { completed.TrySetException(error); }
    });
    thread.SetApartmentState(ApartmentState.STA); thread.Start();
    await completed.Task.WaitAsync(TimeSpan.FromSeconds(30));
    Console.WriteLine("PASS: desktop Save settings was applied and acknowledged by the native service.");
    return;
}

Console.WriteLine($"Passed {ClockCorrectionSimulation.Run()} clock correction simulation checks.");
Console.WriteLine($"Passed {ClockCorrectionSimulation.RunAutomatic()} automatic synchronization checks.");
Console.WriteLine($"Passed {await ResponsivenessTests.RunAsync()} Windows responsiveness checks.");
Console.WriteLine($"Passed {await ServicePreferencesTests.RunAsync()} service preference checks.");
Console.WriteLine($"Passed {InstallerTests.Run()} automatic installer context and clock-source policy checks.");

int checks = 0;
var parser = new NmeaMonitor();
long arrival = Stopwatch.GetTimestamp();
const string firstRmc = "GPRMC,235959.875,A,4807.038,N,01131.000,E,0.0,0.0,311226,,,A";
const string midnightRmc = "GNRMC,000000.125,A,4807.038,N,01131.000,E,0.0,0.0,010127,,,A";
const string gga = "GPGGA,000000.125,4807.038,N,01131.000,E,1,00,1.0,0.0,M,0.0,M,,";

string sentence = Sentence(firstRmc);
Feed(parser, "noise" + sentence[..13], arrival);
Check(parser.Time is null, "Partial input does not publish time");
Feed(parser, sentence[13..] + Sentence(gga) + Sentence("GPGSV,1,1,00") + Sentence("GNGSV,1,1,12"), arrival);
Check(parser.Time?.Utc == new DateTimeOffset(2026, 12, 31, 23, 59, 59, 875, TimeSpan.Zero),
    "Fragmented RMC preserves fractional UTC");
Check(parser.Time!.EstimateAt(arrival + Stopwatch.Frequency) == parser.Time.Utc.AddSeconds(1),
    "Projection uses monotonic elapsed time");
Check(parser.Fix is { Quality: 1, SatellitesInUse: 0, AltitudeMetres: 0, Latitude: 48.1173m },
    "Combined sentences preserve valid zero telemetry and parse coordinates");
Check(parser.GpView?.Count == 0 && parser.GnView?.Count == 12, "Per-talker counts stay separate");

long future = arrival + 4 * Stopwatch.Frequency;
Feed(parser, Sentence(gga), future);
Check(Stopwatch.GetElapsedTime(parser.Time!.ReceivedAt, future) > NmeaMonitor.TimeFreshness &&
    parser.Fix?.ReceivedAt == future, "GGA traffic cannot refresh RMC time");
Feed(parser, Sentence(midnightRmc, "\n"), future);
Check(parser.Time?.Utc == new DateTimeOffset(2027, 1, 1, 0, 0, 0, 125, TimeSpan.Zero),
    "UTC midnight rollover and LF accepted");
Feed(parser, Sentence(midnightRmc), future);
Check(parser.Time is null && parser.TimeStatus.Contains("repeated"), "Frozen RMC invalidates estimate");
Feed(parser, Sentence(firstRmc), future);
Check(parser.Time is null && parser.TimeStatus.Contains("backward"), "Backward RMC invalidates estimate");
Feed(parser, Sentence(midnightRmc), future);
Check(parser.Time is not null, "Advancing RMC recovers after a backward sample");
Feed(parser, Sentence(midnightRmc.Replace(",A,", ",V,")), future);
Check(parser.Time is null && parser.TimeStatus.Contains("no valid fix"), "Invalid-status RMC clears time");

foreach (string invalid in new[]
{
    sentence[..^4] + (sentence[^4..^2] == "00" ? "FF" : "00") + "\r\n",
    sentence[..^2] + "X\r\n",
    "$" + new string('X', NmeaMonitor.MaximumLineLength * 10) + "\r\n",
    Sentence(firstRmc.Replace("GPRMC", "GPRMC_EXTRA")),
    Sentence(firstRmc.Replace("311226", "321226")),
    Sentence(firstRmc.Replace("235959.875", "235960")),
    Sentence(firstRmc.Replace("235959.875", "235959.12345678"))
})
{
    var bad = new NmeaMonitor();
    Feed(bad, invalid, arrival);
    Check(bad.Time is null, "Malformed or unsupported sentence rejected");
    Feed(bad, "$unfinished" + sentence, arrival);
    Check(bad.Time is not null, "Start marker recovers framing");
}

foreach (var (date, year) in new[] { ("010100", 2000), ("311299", 2099) })
{
    var boundary = new NmeaMonitor();
    Feed(boundary, Sentence(firstRmc.Replace("311226", date)), arrival);
    Check(boundary.Time?.Utc.Year == year, "Two-digit year policy boundary");
}

Feed(parser, Sentence(gga.Replace("4807.038,N", "9000.100,N").Replace("0.0,M", ",M")), arrival);
Check(parser.Fix is { Latitude: null, Longitude: null, AltitudeMetres: null },
    "Out-of-bounds coordinates and missing altitude are unavailable");
Feed(parser, Sentence(gga.Replace(",1,00", ",9,00")), arrival);
Check(parser.Fix is { Quality: 9, Latitude: null, Longitude: null }, "Unknown fix remains unknown");

var vk172 = new ReceiverPort("COM7", @"USB\VID_1546&PID_01A7\001", true);
var other = new ReceiverPort("COM4", @"USB\VID_2222&PID_1111\002", false);
var automatic = MonitorSettings.Defaults;
var manual = automatic with { AutomaticPort = false, Port = other.Name, DeviceId = other.DeviceId };
Check(SerialReceivers.IsVk172Id(vk172.DeviceId!) && !SerialReceivers.IsVk172Id(@"USB\VID_1546&PID_01A70\002"),
    "USB hardware match uses a complete product ID");
Check(new SerialReceivers([vk172, other], null).Select(automatic).Port == vk172, "Auto selects only VK-172");
Check(new SerialReceivers([other], null).Select(automatic).Port is null, "No fallback to unrelated serial ports");
Check(new SerialReceivers([vk172, vk172 with { Name = "COM8" }], null).Select(automatic).Port is null,
    "Multiple matches require selection");
Check(new SerialReceivers([vk172 with { Name = "COM8" }], null).Select(automatic).Port?.Name == "COM8",
    "Auto follows a COM-number change");
Check(new SerialReceivers([vk172, other], null).Select(manual).Port == other, "Manual selection is honored");
Check(new SerialReceivers([other with { DeviceId = "different" }], null).Select(manual).Port is null,
    "A replacement device cannot take over a saved manual binding");

string settingsFile = Path.Combine(Path.GetTempPath(), "gps-control-test-" + Guid.NewGuid().ToString("N") + ".json");
try
{
    Check(MonitorSettings.Load(settingsFile) is null, "Missing settings enter setup");
    File.WriteAllText(settingsFile, """{"SchemaVersion":1,"AutomaticPort":true,"Port":null,"DeviceId":null,"Baud":9600,"DisplayLocal":false}""");
    Check(MonitorSettings.Load(settingsFile) == automatic, "Legacy settings use the 60-second interval and 2-second threshold");
    Check(!(automatic with { SyncIntervalSeconds = 0 }).IsValid && !(automatic with { SyncIntervalSeconds = 86401 }).IsValid &&
        !(automatic with { DriftThresholdMilliseconds = 99 }).IsValid && !(automatic with { DriftThresholdMilliseconds = 60001 }).IsValid, "Synchronization timing limits");
    manual.Save(settingsFile);
    Check(MonitorSettings.Load(settingsFile) == manual, "Saved settings reload with manual identity");
    (automatic with { DisplayLocal = true }).Save(settingsFile);
    Check(MonitorSettings.Load(settingsFile) == automatic with { DisplayLocal = true }, "Settings replace atomically");
    File.WriteAllText(settingsFile, """{"SchemaVersion":1,"Baud":999999}""");
    try
    {
        MonitorSettings.Load(settingsFile);
        throw new Exception("Out-of-range saved baud was accepted");
    }
    catch (InvalidDataException) { checks++; }

    var formStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    var formThread = new Thread(() =>
    {
        try
        {
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException, threadScope: true);
            using var form = new MonitorForm(useService: false, settingsPath: settingsFile, synchronize: false)
            {
                Opacity = 0,
                ShowInTaskbar = false
            };
            var status = form.Controls.Find("settingsStatus", searchAllChildren: true).Single();
            var save = form.Controls.Find("saveButton", searchAllChildren: true).Single();
            using var refresh = new System.Windows.Forms.Timer { Interval = 50 };
            var elapsed = Stopwatch.StartNew();
            bool recovered = false;
            refresh.Tick += (_, _) =>
            {
                recovered = save.Enabled && status.Text.StartsWith("Settings could not be loaded.", StringComparison.Ordinal);
                if (recovered || elapsed.Elapsed > TimeSpan.FromSeconds(5))
                {
                    refresh.Stop();
                    form.Close();
                }
            };
            refresh.Start();
            Application.Run(form);
            formStarted.SetResult(recovered);
        }
        catch (Exception error) { formStarted.SetException(error); }
    }) { IsBackground = true };
    formThread.SetApartmentState(ApartmentState.STA);
    formThread.Start();
    Check(await formStarted.Task.WaitAsync(TimeSpan.FromSeconds(15)),
        "Invalid saved settings display a recovery message and leave Save settings available");
}
finally { File.Delete(settingsFile); }

int replayClockWrites = 0;
var receiver = new ReceiverMonitor(new(TimeProvider.System, _ =>
{
    replayClockWrites++;
    return 1314;
}));
try
{
    receiver.Replay(Path.GetFullPath("samples/synthetic-vk172.nmea"));
    await WaitFor(() => receiver.Snapshot.Time is not null, "Replay did not publish its first RMC.");
    Check(receiver.Snapshot.Status.StartsWith("Replay:", StringComparison.Ordinal),
        "The recording enters replay mode on the normal receive path");
    Check(!receiver.CorrectionEnabled && replayClockWrites == 0,
        "The receiver cannot arm correction from a replay, even with valid RMC");
    await WaitFor(() => receiver.Snapshot.Status.EndsWith("(finished)", StringComparison.Ordinal),
        "Replay did not reach the end of the fixture.");
    Check(receiver.Snapshot.Time is null && receiver.Snapshot.Fix is { Quality: 0, SatellitesInUse: 0 },
        "Replay reports loss of RMC fix and zero satellites");
    receiver.ReplaySample();
    await WaitFor(() => receiver.Snapshot.Time is not null, "Built-in sample did not publish its first RMC.");
    Check(receiver.Replaying && receiver.Snapshot.Status == "Replay: Built-in sample" &&
        !receiver.CorrectionEnabled && replayClockWrites == 0,
        "The embedded recording supplies telemetry without arming correction");
    receiver.ReturnToLive();
    Check(receiver.Snapshot.Time is null && receiver.Snapshot.Fix is null,
        "Switching sources immediately clears the previous generation");
    receiver.SetSuspended(true);
    await WaitFor(() => receiver.Snapshot.Status.Contains("paused"), "The monitor did not pause.");
    receiver.SetSuspended(false);
    await WaitFor(() => receiver.Snapshot.Status.StartsWith("Waiting for receiver", StringComparison.Ordinal),
        "Resume did not return to setup.");
    Check(receiver.Snapshot.Time is null, "Suspend and resume leave no accepted sample");

    if (args.Contains("--live"))
    {
        await WaitFor(() => receiver.Inventory.Select(automatic).Port is not null,
            "Windows did not identify a single VK-172.");
        receiver.Apply(automatic);
        await WaitFor(() => receiver.Snapshot.Status.StartsWith("Connected", StringComparison.Ordinal),
            "The VK-172 did not open: " + receiver.Snapshot.Status);
        Console.WriteLine(receiver.Snapshot.Status);
        await WaitFor(() => receiver.Snapshot.Time is not null || receiver.Snapshot.Fix is not null ||
            receiver.Snapshot.GpView is not null || receiver.Snapshot.GnView is not null,
            "No valid live RMC, GGA, or GSV arrived.");
        Console.WriteLine("Received checksum-valid VK-172 NMEA.");
        Console.WriteLine(receiver.Snapshot.Time is not null
            ? "Valid GPS time was available at the check."
            : "No valid GPS time was available at the check.");
    }
}
finally
{
    Task stopped = receiver.StopAsync();
    Check(ReferenceEquals(stopped, receiver.StopAsync()), "Repeated shutdown uses the same drain operation");
    await stopped.WaitAsync(ReceiverMonitor.ShutdownTimeout);
}

using (var identity = WindowsIdentity.GetCurrent())
using (var stopPublishing = new CancellationTokenSource())
{
    string pipeName = "GPSControl.Test." + Guid.NewGuid().ToString("N");
    var subscriber = identity.User!;
    var frame = new ReceiverSnapshot(new(null), "Synthetic service status",
        new(new DateTimeOffset(2026, 11, 27, 12, 0, 0, TimeSpan.Zero), Stopwatch.GetTimestamp()), "Valid RMC");
    var server = GpsServiceStatus.OpenServer(subscriber, pipeName);
    var pipeRules = server.GetAccessControl().GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<PipeAccessRule>().ToArray();
    var administrators = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
    Check(pipeRules.Any(rule => rule.IdentityReference.Equals(administrators) && rule.AccessControlType == AccessControlType.Allow &&
        (rule.PipeAccessRights & PipeAccessRights.ReadData) != 0 && (rule.PipeAccessRights & PipeAccessRights.Write) == 0),
        "Administrator setup views can read service status without obtaining a command channel");
    Check(pipeRules.Any(rule => rule.IdentityReference.Equals(new SecurityIdentifier(WellKnownSidType.NetworkSid, null)) &&
        rule.AccessControlType == AccessControlType.Deny), "The local status pipe continues denying network clients");
    Task publishing = GpsServiceStatus.PublishAsync(server,
        () => frame, stopPublishing.Token);
    try
    {
        Check(await GpsServiceStatus.ReadAsync(CancellationToken.None, pipeName) is null,
            "The desktop rejects status from a pipe not owned by the expected Windows service account");
        await Task.Delay(300); // Let the deliberately rejected connection finish before the authorized exchange.
        var received = await GpsServiceStatus.ReadAsync(CancellationToken.None, pipeName, subscriber);
        Check(received?.Time == frame.Time && received?.Status == frame.Status,
            "The allowed reader gets a complete clock status frame from the authenticated publisher");
        await Task.Delay(300); // The output-only publisher disconnects after allowing its reader to drain.
        Check((await GpsServiceStatus.ReadAsync(CancellationToken.None, pipeName, subscriber))?.Time == frame.Time,
            "The status listener continues accepting connections after a completed exchange");
    }
    finally
    {
        stopPublishing.Cancel();
        await publishing.WaitAsync(ReceiverMonitor.ShutdownTimeout);
    }
}

var serviceMonitor = new ReceiverMonitor(new(TimeProvider.System, _ => 1314));
try
{
    serviceMonitor.Replay(Path.GetFullPath("samples/synthetic-vk172.nmea"));
    await WaitFor(() => serviceMonitor.Snapshot.Time is not null, "The service monitor did not process the replay fixture.");
    Check(!serviceMonitor.CorrectionEnabled,
        "Replay cannot synchronize even in the automatic service engine");
}
finally { await serviceMonitor.StopAsync().WaitAsync(ReceiverMonitor.ShutdownTimeout); }

Console.WriteLine($"Passed {checks} monitor checks.");

void Check(bool condition, string context)
{
    if (!condition)
        throw new Exception(context);
    checks++;
}

static string Sentence(string body, string newline = "\r\n")
{
    int checksum = 0;
    foreach (char ch in body)
        checksum ^= ch;
    return "$" + $"{body}*{checksum:X2}{newline}";
}

static void Feed(NmeaMonitor parser, string input, long time)
{
    foreach (byte value in Encoding.ASCII.GetBytes(input))
        parser.ReceiveByte(value, time);
}

static async Task WaitFor(Func<bool> condition, string failure)
{
    var timeout = Stopwatch.StartNew();
    while (!condition())
    {
        if (timeout.Elapsed > TimeSpan.FromSeconds(12))
            throw new Exception(failure);
        await Task.Delay(50);
    }
}
