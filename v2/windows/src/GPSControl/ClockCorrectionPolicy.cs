namespace GPSControl;
internal sealed record CorrectionPolicyOptions(
    TimeSpan MaximumSampleAge,
    int RequiredConsecutiveSamples,
    TimeSpan Deadband,
    TimeSpan AutomaticCorrectionCap,
    TimeSpan Cooldown,
    TimeSpan ClockStepTolerance,
    TimeSpan RmcCadenceTolerance,
    TimeSpan ConfirmationLifetime,
    TimeSpan ConfirmationOffsetTolerance);

internal enum CorrectionState
{
    MonitorOnly,
    NoReceiver,
    UntrustedRmc,
    StaleRmc,
    WindowsClockStep,
    WithinDeadband,
    Cooldown,
    ConfirmationRequired,
    ConfirmationRejected,
    Apply
}

internal sealed record CorrectionConfirmation(TimeSpan Offset, long RequestedAt);
internal sealed record CorrectionDecision(
    CorrectionState State,
    TimeSpan? Offset = null,
    DateTimeOffset? TargetUtc = null,
    CorrectionConfirmation? Confirmation = null);

internal sealed class ClockCorrectionPolicy
{
    private readonly TimeProvider _clock;
    private readonly CorrectionPolicyOptions _options;
    private (DateTimeOffset Utc, long ArrivedAt)? _lastRmc;
    private int _consecutiveSamples;
    private bool _connected;
    private long _generation;
    private DateTimeOffset _lastWindowsUtc;
    private long _lastClockTimestamp;
    private long? _lastAttemptAt;
    private CorrectionConfirmation? _pendingConfirmation;

    public ClockCorrectionPolicy(TimeProvider clock, CorrectionPolicyOptions options)
    {
        if (options.MaximumSampleAge <= TimeSpan.Zero || options.RequiredConsecutiveSamples < 2 ||
            options.Deadband < TimeSpan.Zero || options.AutomaticCorrectionCap < TimeSpan.Zero ||
            (options.AutomaticCorrectionCap != TimeSpan.Zero && options.AutomaticCorrectionCap <= options.Deadband) ||
            options.Cooldown <= TimeSpan.Zero || options.ClockStepTolerance < TimeSpan.Zero ||
            options.RmcCadenceTolerance < TimeSpan.Zero ||
            options.ConfirmationLifetime <= TimeSpan.Zero || options.ConfirmationOffsetTolerance < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(options));

        _clock = clock;
        _options = options;
        _lastWindowsUtc = clock.GetUtcNow();
        _lastClockTimestamp = clock.GetTimestamp();
    }

    public long BeginConnection()
    {
        ResetTrust();
        _connected = true;
        return ++_generation;
    }

    public void InvalidateConnection()
    {
        _connected = false;
        ResetTrust();
    }

    public void ObserveSuccessfulWrite(DateTimeOffset windowsUtc, long timestamp)
    {
        _lastWindowsUtc = windowsUtc;
        _lastClockTimestamp = timestamp;
    }

    public void CancelConfirmation() => _pendingConfirmation = null;

    public void ObserveRmc(long generation, DateTimeOffset? gpsUtc, long arrivedAt)
    {
        if (!_connected || generation != _generation)
            return;

        long now = _clock.GetTimestamp();
        if (gpsUtc is not { Offset.Ticks: 0, Year: >= 2000 and <= 2099 } utc ||
            arrivedAt > now || _clock.GetElapsedTime(arrivedAt, now) >= _options.MaximumSampleAge)
        {
            ResetTrust();
            return;
        }

        if (_lastRmc is { } previous)
        {
            if (arrivedAt <= previous.ArrivedAt)
            {
                ResetTrust();
                return;
            }
            if (utc <= previous.Utc)
            {
                ResetTrust();
                _lastRmc = (utc, arrivedAt);
                return;
            }
            TimeSpan arrivalInterval = _clock.GetElapsedTime(previous.ArrivedAt, arrivedAt);
            if (arrivalInterval >= _options.MaximumSampleAge ||
                (utc - previous.Utc - arrivalInterval).Duration() > _options.RmcCadenceTolerance)
                ResetTrust();
        }

        _lastRmc = (utc, arrivedAt);
        if (_consecutiveSamples < _options.RequiredConsecutiveSamples)
            _consecutiveSamples++;
    }

    public CorrectionDecision Evaluate(bool correctionsEnabled = false, CorrectionConfirmation? approval = null)
    {
        DateTimeOffset windowsUtc = _clock.GetUtcNow();
        long now = _clock.GetTimestamp();
        TimeSpan elapsed = _clock.GetElapsedTime(_lastClockTimestamp, now);
        bool clockStepped = elapsed < TimeSpan.Zero ||
            (windowsUtc - _lastWindowsUtc - elapsed).Duration() > _options.ClockStepTolerance;
        _lastWindowsUtc = windowsUtc;
        _lastClockTimestamp = now;

        if (clockStepped)
            ResetTrust();
        if (!correctionsEnabled)
        {
            _pendingConfirmation = null;
            return new(CorrectionState.MonitorOnly);
        }
        if (clockStepped)
            return new(CorrectionState.WindowsClockStep);
        if (!_connected)
            return new(CorrectionState.NoReceiver);
        if (_lastRmc is not { } sample)
            return new(CorrectionState.UntrustedRmc);

        TimeSpan age = _clock.GetElapsedTime(sample.ArrivedAt, now);
        if (age < TimeSpan.Zero || age >= _options.MaximumSampleAge)
        {
            ResetTrust();
            return new(CorrectionState.StaleRmc);
        }
        if (_consecutiveSamples < _options.RequiredConsecutiveSamples)
            return new(CorrectionState.UntrustedRmc);

        DateTimeOffset targetUtc = sample.Utc + age;
        TimeSpan offset = targetUtc - windowsUtc;
        TimeSpan magnitude = offset.Duration();
        bool largeCorrection = magnitude > _options.AutomaticCorrectionCap;
        if (!largeCorrection || (_pendingConfirmation is { } pending &&
            (_clock.GetElapsedTime(pending.RequestedAt, now) >= _options.ConfirmationLifetime ||
             Math.Sign(pending.Offset.Ticks) != Math.Sign(offset.Ticks) ||
             (pending.Offset - offset).Duration() > _options.ConfirmationOffsetTolerance)))
            _pendingConfirmation = null;

        if (approval is not null && !ReferenceEquals(approval, _pendingConfirmation))
            return new(CorrectionState.ConfirmationRejected, offset);
        if (magnitude < _options.Deadband)
            return new(CorrectionState.WithinDeadband, offset);
        if (_lastAttemptAt is long attempted && _clock.GetElapsedTime(attempted, now) < _options.Cooldown)
            return new(CorrectionState.Cooldown, offset);

        if (largeCorrection && approval is null)
        {
            _pendingConfirmation ??= new(offset, now);
            return new(CorrectionState.ConfirmationRequired, offset, targetUtc, _pendingConfirmation);
        }

        _lastAttemptAt = now;
        ResetTrust();
        return new(CorrectionState.Apply, offset, targetUtc);
    }

    private void ResetTrust()
    {
        _lastRmc = null;
        _consecutiveSamples = 0;
        _pendingConfirmation = null;
    }
}
