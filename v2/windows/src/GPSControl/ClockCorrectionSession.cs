using System.Globalization;

namespace GPSControl;

internal enum ClockWriteOutcome { Blocked, Verified, NativeError, ReadbackMismatch }
internal sealed record ClockSetOutcome(int Error = 0, string? Message = null);
internal sealed record ClockWriteResult(
    CorrectionState Decision,
    ClockWriteOutcome Outcome = ClockWriteOutcome.Blocked,
    DateTimeOffset? SystemUtcBefore = null,
    DateTimeOffset? RequestedUtc = null,
    DateTimeOffset? SystemUtcAfter = null,
    TimeSpan? Offset = null,
    int NativeError = 0,
    string? ErrorMessage = null);

internal sealed class ClockCorrectionSession
{
    private static readonly TimeSpan ReadbackTolerance = TimeSpan.FromMilliseconds(250);
    private static readonly CorrectionPolicyOptions AutomaticPolicy = new(
        NmeaMonitor.TimeFreshness, 3, TimeSpan.FromSeconds(2), TimeSpan.MaxValue,
        TimeSpan.FromSeconds(60), TimeSpan.FromMilliseconds(250),
        TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(30), TimeSpan.FromMilliseconds(100));
    private readonly TimeProvider _clock;
    private readonly Func<DateTimeOffset, ClockSetOutcome> _setUtc;
    private ClockCorrectionPolicy _policy;
    private long _generation;
    private GpsFix? _fix;
    private long _policyGeneration;
    private long? _lastCheckedAt;
    private TimeSpan _interval = TimeSpan.FromSeconds(60);

    public ClockCorrectionSession(TimeProvider clock, Func<DateTimeOffset, int> setUtc)
        : this(clock, utc => new ClockSetOutcome(setUtc(utc))) { }

    public ClockCorrectionSession(TimeProvider clock, Func<DateTimeOffset, ClockSetOutcome> setUtc)
    {
        _clock = clock;
        _setUtc = setUtc;
        _policy = new(clock, AutomaticPolicy);
    }

    public bool Enabled { get; private set; }
    public ClockWriteResult? LastWrite { get; private set; }
    public string Status { get; private set; } = "Waiting for a live GPS receiver";

    public long Connect(int intervalSeconds = 60, int thresholdMilliseconds = 2000)
    {
        Disconnect();
        _policy = new(_clock, AutomaticPolicy with
        {
            Cooldown = TimeSpan.FromSeconds(intervalSeconds),
            Deadband = TimeSpan.FromMilliseconds(thresholdMilliseconds)
        });
        _fix = null;
        _interval = TimeSpan.FromSeconds(intervalSeconds);
        _lastCheckedAt = null;
        _policyGeneration = _policy.BeginConnection();
        Enabled = true;
        Status = "Acquiring three valid GPS time samples";
        return ++_generation;
    }

    public void Disconnect()
    {
        Enabled = false;
        _generation++;
        _policy.InvalidateConnection();
        Status = "Waiting for a live GPS receiver";
    }

    public void ObserveRmc(long generation, GpsTime? time)
    {
        if (!Enabled || generation != _generation) return;
        _policy.ObserveRmc(_policyGeneration,
            time is { CorrectionTrusted: true } ? time.Utc : null,
            time?.ReceivedAt ?? _clock.GetTimestamp());
    }

    public void ObserveFix(GpsFix? fix) => _fix = fix;

    public ClockWriteResult Synchronize()
    {
        if (Enabled && _fix is { Quality: < 1 or > 5 } fix &&
            _clock.GetElapsedTime(fix.ReceivedAt, _clock.GetTimestamp()) < NmeaMonitor.TelemetryFreshness)
        {
            _policy.ObserveRmc(_policyGeneration, null, _clock.GetTimestamp());
            Status = "Waiting for a valid live GPS fix";
            return new(CorrectionState.UntrustedRmc);
        }
        if (Enabled && _lastCheckedAt is long checkedAt)
        {
            TimeSpan sinceCheck = _clock.GetElapsedTime(checkedAt, _clock.GetTimestamp());
            if (sinceCheck >= TimeSpan.Zero && sinceCheck < _interval)
                return new(CorrectionState.Cooldown);
        }
        var decision = _policy.Evaluate(Enabled);
        if (decision.State is CorrectionState.Apply or CorrectionState.WithinDeadband)
            _lastCheckedAt = _clock.GetTimestamp();
        if (decision is not { State: CorrectionState.Apply, TargetUtc: { } target, Offset: { } offset })
        {
            Status = decision.State switch
            {
                CorrectionState.WithinDeadband => "In sync · drift " +
                    decision.Offset!.Value.TotalSeconds.ToString("+0.000;-0.000;0.000", CultureInfo.InvariantCulture) + " s",
                CorrectionState.Cooldown => LastWrite is { Outcome: ClockWriteOutcome.NativeError or ClockWriteOutcome.ReadbackMismatch }
                    ? Status : "Automatic GPS synchronization active",
                CorrectionState.NoReceiver or CorrectionState.MonitorOnly => "Waiting for a live GPS receiver",
                CorrectionState.WindowsClockStep => "Clock changed · reacquiring GPS time",
                _ => "Waiting for three fresh, advancing GPS samples"
            };
            return new(decision.State);
        }

        DateTimeOffset before = target - offset;
        DateTimeOffset requested = new(target.Ticks - target.Ticks % TimeSpan.TicksPerMillisecond, TimeSpan.Zero);
        long started = _clock.GetTimestamp();
        ClockSetOutcome native;
        try { native = _setUtc(requested); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        { native = new(31, error.Message); }
        DateTimeOffset after = _clock.GetUtcNow();
        long finished = _clock.GetTimestamp();
        TimeSpan elapsed = _clock.GetElapsedTime(started, finished);
        var outcome = native.Error != 0 ? ClockWriteOutcome.NativeError
            : elapsed >= TimeSpan.Zero && (after - requested - elapsed).Duration() <= ReadbackTolerance
                ? ClockWriteOutcome.Verified : ClockWriteOutcome.ReadbackMismatch;
        // Account for our own write so it is not mistaken for an unrelated clock jump.
        _policy.ObserveSuccessfulWrite(after, finished);
        LastWrite = new(decision.State, outcome, before, requested, after, offset, native.Error, native.Message);
        Status = outcome switch
        {
            ClockWriteOutcome.Verified => "Clock synchronized and verified at " + after.ToString("HH:mm:ss 'UTC'", CultureInfo.InvariantCulture),
            ClockWriteOutcome.ReadbackMismatch => "Clock readback failed · retry scheduled",
            _ when native.Error is 13 or 5 or 1314 => "Time-setting permission required",
            _ when native.Error == 170 => "Another automatic time service is active",
            _ => "Clock setting failed · " + (native.Message ?? "error " + native.Error)
        };
        return LastWrite;
    }
}
