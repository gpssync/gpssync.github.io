using System.Text;
using System.Globalization;
using System.Text.Json;

namespace GPSControl.Tests;

internal static class ClockCorrectionSimulation
{
    private static readonly DateTimeOffset StartUtc = new(2026, 11, 27, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan OneSecond = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan SmallOffset = TimeSpan.FromMilliseconds(430);
    private static readonly TimeSpan LargeOffset = TimeSpan.FromSeconds(4);

    // These thresholds belong to the simulation. The monitor has no correction settings.
    private static readonly CorrectionPolicyOptions Options = new(
        MaximumSampleAge: TimeSpan.FromSeconds(3),
        RequiredConsecutiveSamples: 3,
        Deadband: TimeSpan.FromMilliseconds(100),
        AutomaticCorrectionCap: TimeSpan.FromSeconds(2),
        Cooldown: TimeSpan.FromSeconds(10),
        ClockStepTolerance: TimeSpan.FromMilliseconds(250),
        RmcCadenceTolerance: TimeSpan.FromMilliseconds(500),
        ConfirmationLifetime: TimeSpan.FromSeconds(6),
        ConfirmationOffsetTolerance: TimeSpan.FromMilliseconds(100));

    public static int Run()
    {
        int checks = 0;

        var monitor = new Scenario();
        monitor.FeedSequence(LargeOffset);
        Check(monitor.Tick().State == CorrectionState.MonitorOnly && monitor.Clock.Attempts == 0,
            "Default monitoring never calls the fake clock setter");

        var forward = new Scenario();
        for (int i = 0; i < 2; i++)
        {
            forward.FeedRmc(SmallOffset);
            Check(forward.Tick(true).State == CorrectionState.UntrustedRmc && forward.Clock.Attempts == 0,
                "Fewer than three samples cannot correct the clock");
        }
        forward.FeedRmc(SmallOffset);
        forward.Clock.Advance(TimeSpan.FromMilliseconds(620));
        DateTimeOffset expectedTarget = forward.Clock.GetUtcNow() + SmallOffset;
        var correction = forward.Tick(true);
        Check(correction is { State: CorrectionState.Apply, Offset: not null } && correction.Offset == SmallOffset &&
            correction.TargetUtc == expectedTarget, "Correction uses signed offset and monotonic sample projection");
        Check(forward.Clock.GetUtcNow() == expectedTarget && forward.Clock.Attempts == 1 &&
            forward.WriteResult == FakeWriteResult.Verified, "Positive correction changes only the fake clock and passes readback");
        Check(forward.Tick(true).State != CorrectionState.Apply && forward.Clock.Attempts == 1,
            "An issued correction cannot be replayed");

        foreach (TimeSpan drift in new[] { Options.Deadband - TimeSpan.FromMilliseconds(1), -Options.Deadband + TimeSpan.FromMilliseconds(1), TimeSpan.Zero })
        {
            var inBand = new Scenario();
            inBand.FeedSequence(drift);
            Check(inBand.Tick(true).State == CorrectionState.WithinDeadband && inBand.Clock.Attempts == 0,
                "Both deadband boundaries and zero suppress fake writes");
        }

        foreach (TimeSpan drift in new[] { Options.AutomaticCorrectionCap, -Options.AutomaticCorrectionCap })
        {
            var atCap = new Scenario();
            atCap.FeedSequence(drift);
            DateTimeOffset expected = atCap.Clock.GetUtcNow() + drift;
            Check(atCap.Tick(true).Offset == drift && atCap.Clock.GetUtcNow() == expected &&
                atCap.Clock.Attempts == 1, "Both signed automatic cap boundaries apply in simulation");
        }

        var stale = new Scenario();
        stale.FeedSequence(SmallOffset);
        var telemetryOnly = new NmeaMonitor();
        for (int i = 0; i < 3; i++)
        {
            stale.Clock.Advance(OneSecond);
            foreach (byte value in Encoding.ASCII.GetBytes(
                "$GPGGA,120000.250,4807.038,N,01131.000,E,1,08,1.0,0.0,M,0.0,M,,*63\r\n"))
                telemetryOnly.ReceiveByte(value, stale.Clock.GetTimestamp());
        }
        Check(telemetryOnly.Fix?.ReceivedAt == stale.Clock.GetTimestamp() && telemetryOnly.Time is null &&
            stale.Tick(true).State == CorrectionState.StaleRmc && stale.Clock.Attempts == 0,
            "Fresh GGA traffic cannot refresh an RMC sample at the expiry boundary");

        foreach (DateTimeOffset? invalidUtc in new DateTimeOffset?[]
        {
            null,
            StartUtc.AddYears(-27),
            StartUtc.ToOffset(OneSecond * 3600)
        })
        {
            var invalid = new Scenario();
            invalid.FeedSequence(SmallOffset);
            invalid.Clock.Advance(OneSecond);
            invalid.Policy.ObserveRmc(invalid.Generation, invalidUtc, invalid.Clock.GetTimestamp());
            Check(invalid.Tick(true).State == CorrectionState.UntrustedRmc && invalid.Clock.Attempts == 0,
                "Invalid fix, out-of-policy date, and non-UTC input remove eligibility");
        }

        foreach (TimeSpan utcStep in new[] { TimeSpan.Zero, -OneSecond })
        {
            var stopped = new Scenario();
            stopped.FeedSequence(SmallOffset);
            DateTimeOffset lastGood = stopped.Clock.GetUtcNow() + SmallOffset;
            stopped.Clock.Advance(OneSecond);
            stopped.Policy.ObserveRmc(stopped.Generation, lastGood + utcStep, stopped.Clock.GetTimestamp());
            Check(stopped.Tick(true).State == CorrectionState.UntrustedRmc && stopped.Clock.Attempts == 0,
                "Duplicate or backward RMC invalidates a previously qualified sequence");
            stopped.FeedRmc(SmallOffset);
            stopped.FeedRmc(SmallOffset);
            Check(stopped.Tick(true).State == CorrectionState.UntrustedRmc && stopped.Clock.Attempts == 0,
                "After a duplicate or backward sample the full sequence must qualify again");
            stopped.FeedRmc(SmallOffset);
            Check(stopped.Tick(true).State == CorrectionState.Apply && stopped.Clock.Attempts == 1,
                "Fresh advancing samples recover eligibility after rejection");
        }

        foreach (long receiptOffset in new[] { TimeSpan.FromSeconds(-4).Ticks, TimeSpan.FromSeconds(1).Ticks, 0L })
        {
            var arrival = new Scenario();
            arrival.FeedSequence(SmallOffset);
            arrival.Policy.ObserveRmc(arrival.Generation, arrival.Clock.GetUtcNow() + OneSecond,
                arrival.Clock.GetTimestamp() + receiptOffset);
            Check(arrival.Tick(true).State == CorrectionState.UntrustedRmc && arrival.Clock.Attempts == 0,
                "Delayed, future, and non-advancing receipt timestamps cannot authorize correction");
        }

        var gap = new Scenario();
        gap.FeedRmc(SmallOffset);
        gap.FeedRmc(SmallOffset);
        gap.Clock.Advance(Options.MaximumSampleAge);
        gap.FeedRmc(SmallOffset);
        Check(gap.Tick(true).State == CorrectionState.UntrustedRmc && gap.Clock.Attempts == 0,
            "A fresh RMC after a long gap starts a new sequence");

        var reconnect = new Scenario();
        reconnect.FeedSequence(LargeOffset);
        var oldApproval = reconnect.Tick(true).Confirmation!;
        long oldGeneration = reconnect.Generation;
        reconnect.Policy.InvalidateConnection();
        Check(reconnect.Tick(true, oldApproval).State == CorrectionState.NoReceiver && reconnect.Clock.Attempts == 0,
            "Disconnect or suspend invalidates trusted time and pending approval");
        reconnect.Generation = reconnect.Policy.BeginConnection();
        for (int i = 0; i < 3; i++)
        {
            reconnect.Clock.Advance(OneSecond);
            reconnect.Policy.ObserveRmc(oldGeneration, reconnect.Clock.GetUtcNow() + LargeOffset,
                reconnect.Clock.GetTimestamp());
        }
        Check(reconnect.Tick(true).State == CorrectionState.UntrustedRmc && reconnect.Clock.Attempts == 0,
            "Samples from the prior connection cannot requalify the resumed monitor");
        reconnect.FeedSequence(LargeOffset);
        Check(reconnect.Tick(true, oldApproval).State == CorrectionState.ConfirmationRejected &&
            reconnect.Clock.Attempts == 0, "A reconnected receiver cannot use the old confirmation");

        foreach (TimeSpan wallStep in new[] { LargeOffset, -LargeOffset })
        {
            var stepped = new Scenario();
            stepped.FeedSequence(SmallOffset);
            stepped.Clock.StepUtc(wallStep);
            Check(stepped.Tick(true).State == CorrectionState.WindowsClockStep && stepped.Clock.Attempts == 0 &&
                stepped.Tick(true).State == CorrectionState.UntrustedRmc,
                "A forward or backward Windows wall-clock step invalidates the sample sequence");
        }

        foreach (TimeSpan drift in new[] { LargeOffset, -LargeOffset })
        {
            var large = new Scenario();
            large.FeedSequence(drift);
            var request = large.Tick(true);
            Check(request is { State: CorrectionState.ConfirmationRequired, Confirmation: not null } &&
                request.Offset == drift && large.Clock.Attempts == 0, "Large signed corrections require confirmation");
            large.FeedRmc(drift);
            large.Clock.Advance(TimeSpan.FromMilliseconds(240));
            DateTimeOffset requestedUtc = large.Clock.GetUtcNow() + drift;
            var approved = large.Tick(true, request.Confirmation);
            Check(approved is { State: CorrectionState.Apply } && approved.TargetUtc == requestedUtc &&
                large.Clock.GetUtcNow() == requestedUtc && large.Clock.Attempts == 1 &&
                large.WriteResult == FakeWriteResult.Verified, "Approval applies a newly checked large target to the fake clock");
            Check(large.Tick(true, request.Confirmation).State != CorrectionState.Apply && large.Clock.Attempts == 1,
                "A confirmation cannot be used twice");
        }

        var oldConfirmation = new Scenario();
        oldConfirmation.FeedSequence(LargeOffset);
        var staleApproval = oldConfirmation.Tick(true).Confirmation!;
        oldConfirmation.Clock.Advance(Options.MaximumSampleAge);
        Check(oldConfirmation.Tick(true, staleApproval).State == CorrectionState.StaleRmc &&
            oldConfirmation.Clock.Attempts == 0, "Large-jump confirmation must still have a fresh RMC");

        var expired = new Scenario();
        expired.FeedSequence(LargeOffset);
        var expiredApproval = expired.Tick(true).Confirmation!;
        for (int i = 0; i < Options.ConfirmationLifetime.TotalSeconds; i++)
            expired.FeedRmc(LargeOffset);
        Check(expired.Tick(true, expiredApproval).State == CorrectionState.ConfirmationRejected &&
            expired.Clock.Attempts == 0, "Approval expires even if valid RMC continues");

        var changed = new Scenario();
        changed.FeedSequence(LargeOffset);
        var changedApproval = changed.Tick(true).Confirmation!;
        changed.FeedRmc(LargeOffset + TimeSpan.FromMilliseconds(200));
        Check(changed.Tick(true, changedApproval).State == CorrectionState.ConfirmationRejected &&
            changed.Clock.Attempts == 0, "A changed offset requires a new approval");

        var disabled = new Scenario();
        disabled.FeedSequence(LargeOffset);
        var disabledApproval = disabled.Tick(true).Confirmation!;
        Check(disabled.Tick(false, disabledApproval).State == CorrectionState.MonitorOnly &&
            disabled.Tick(true, disabledApproval).State == CorrectionState.ConfirmationRejected &&
            disabled.Clock.Attempts == 0, "Monitor-only mode cancels pending approval and blocks the fake setter");

        var wrongDate = new Scenario(new(1998, 11, 27, 12, 0, 0, TimeSpan.Zero));
        for (int i = 0; i < Options.RequiredConsecutiveSamples; i++)
        {
            wrongDate.Clock.Advance(OneSecond);
            wrongDate.Policy.ObserveRmc(wrongDate.Generation, StartUtc.AddSeconds(i + 1), wrongDate.Clock.GetTimestamp());
        }
        Check(wrongDate.Tick(true).State == CorrectionState.ConfirmationRequired && wrongDate.Clock.Attempts == 0,
            "A wrong Windows date does not invalidate a plausible GPS date or permit an automatic jump");

        var denied = new Scenario();
        denied.Clock.DenyWrites = true;
        denied.FeedSequence(SmallOffset);
        DateTimeOffset beforeDenied = denied.Clock.GetUtcNow();
        denied.Tick(true);
        Check(denied.Clock.Attempts == 1 && denied.WriteResult == FakeWriteResult.AccessDenied &&
            denied.Clock.GetUtcNow() == beforeDenied, "Simulated denial leaves the fake UTC unchanged");
        denied.Clock.DenyWrites = false;
        denied.FeedSequence(SmallOffset);
        Check(denied.Tick(true).State == CorrectionState.Cooldown && denied.Clock.Attempts == 1,
            "Cooldown rate-limits attempts even after a failed write");
        for (int i = 0; i < 7; i++)
            denied.FeedRmc(SmallOffset);
        Check(denied.Tick(true).State == CorrectionState.Apply && denied.Clock.Attempts == 2 &&
            denied.WriteResult == FakeWriteResult.Verified, "Fresh samples can authorize an attempt at the cooldown boundary");

        var mismatched = new Scenario();
        mismatched.Clock.IgnoreWrites = true;
        mismatched.FeedSequence(SmallOffset);
        mismatched.Tick(true);
        Check(mismatched.Clock.Attempts == 1 && mismatched.WriteResult == FakeWriteResult.ReadbackMismatch,
            "Simulated write acknowledgement alone does not count as success without UTC readback");

        return checks;

        void Check(bool passed, string description)
        {
            if (!passed)
                throw new InvalidOperationException($"Clock simulation failed: {description}.");
            checks++;
        }
    }

    public static int RunAutomatic()
    {
        int checks = 0;
        foreach (TimeSpan offset in new[] { LargeOffset, -LargeOffset, TimeSpan.FromDays(10), -TimeSpan.FromDays(10), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(-2) })
        {
            var clock = new FakeWindowsClock(StartUtc);
            var session = Create(clock);
            long generation = session.Connect();
            for (int i = 0; i < 2; i++)
            {
                Feed(clock, session, generation, offset, 1);
                Check(session.Synchronize().Outcome == ClockWriteOutcome.Blocked && clock.Attempts == 0, "Three samples are required");
            }
            Feed(clock, session, generation, offset, 1);
            DateTimeOffset target = clock.GetUtcNow() + offset;
            Check(session.Synchronize().Outcome == ClockWriteOutcome.Verified && clock.GetUtcNow() == target,
                "Automatic positive, negative, threshold-boundary and multi-day corrections verify without enabling or confirmation");
            Check(session.Enabled && clock.Attempts == 1, "Automatic synchronization remains active");
        }
        foreach (TimeSpan offset in new[] { TimeSpan.Zero, TimeSpan.FromMilliseconds(1999), TimeSpan.FromMilliseconds(-1999) })
        {
            var clock = new FakeWindowsClock(StartUtc);
            var session = Create(clock);
            long generation = session.Connect();
            Feed(clock, session, generation, offset);
            Check(session.Synchronize().Decision == CorrectionState.WithinDeadband && clock.Attempts == 0, "Sub-threshold offsets do not write");
        }
        {
            var clock = new FakeWindowsClock(StartUtc) { DenyWrites = true };
            var session = Create(clock);
            long generation = session.Connect();
            Feed(clock, session, generation, LargeOffset);
            Check(session.Synchronize() is { Outcome: ClockWriteOutcome.NativeError, NativeError: 1314 } && session.Enabled,
                "Permission denial is reported and does not require re-enabling");
            clock.DenyWrites = false;
            Feed(clock, session, generation, LargeOffset);
            Check(session.Synchronize().Decision == CorrectionState.Cooldown && clock.Attempts == 1, "Failures are rate limited");
            clock.Advance(TimeSpan.FromSeconds(60));
            Feed(clock, session, generation, LargeOffset);
            Check(session.Synchronize().Outcome == ClockWriteOutcome.Verified && clock.Attempts == 2, "Permission recovery retries automatically");
        }
        foreach (bool slow in new[] { false, true })
        {
            var clock = new FakeWindowsClock(StartUtc) { IgnoreWrites = true };
            var session = new ClockCorrectionSession(clock, utc => { if (slow) clock.Advance(TimeSpan.FromSeconds(8)); return clock.TrySetUtc(utc) ? 0 : 1314; });
            long generation = session.Connect();
            Feed(clock, session, generation, LargeOffset);
            Check(session.Synchronize().Outcome == ClockWriteOutcome.ReadbackMismatch, "Successful no-op and slow no-op writes fail verification");
        }
        {
            var clock = new FakeWindowsClock(StartUtc);
            var session = Create(clock);
            long generation = session.Connect();
            Feed(clock, session, generation, LargeOffset);
            clock.Advance(TimeSpan.FromSeconds(3));
            Check(session.Synchronize().Decision == CorrectionState.StaleRmc && clock.Attempts == 0, "Stale input never sets time");
            Feed(clock, session, generation, LargeOffset);
            session.ObserveRmc(generation, null);
            Check(session.Synchronize().Outcome == ClockWriteOutcome.Blocked, "Invalid input resets trust");
            Feed(clock, session, generation, LargeOffset);
            session.ObserveRmc(generation, new(clock.GetUtcNow() + LargeOffset, clock.GetTimestamp(), false));
            Check(session.Synchronize().Outcome == ClockWriteOutcome.Blocked, "Untrusted source modes reset trust");
            Feed(clock, session, generation, LargeOffset);
            clock.StepUtc(TimeSpan.FromSeconds(5));
            Check(session.Synchronize().Decision == CorrectionState.WindowsClockStep, "External clock steps force acquisition");
            long oldGeneration = generation;
            generation = session.Connect();
            Feed(clock, session, oldGeneration, LargeOffset);
            Check(session.Synchronize().Outcome == ClockWriteOutcome.Blocked, "Old connection generations cannot set time");
            Feed(clock, session, generation, LargeOffset);
            session.Disconnect();
            Check(!session.Enabled && session.Synchronize().Outcome == ClockWriteOutcome.Blocked, "Disconnect blocks writes");
        }
        foreach (string mode in new[] { "E", "M", "S", "N", "V" })
        {
            var clock = new FakeWindowsClock(StartUtc);
            var session = Create(clock);
            long generation = session.Connect();
            var parser = new NmeaMonitor();
            parser.RmcObserved += time => session.ObserveRmc(generation, time);
            for (int i = 0; i < 3; i++)
            {
                clock.Advance(OneSecond);
                var utc = clock.GetUtcNow() + LargeOffset;
                string body = $"GPRMC,{utc:HHmmss.fff},A,4807.038,N,01131.000,E,0.0,0.0,{utc:ddMMyy},,,{mode}";
                int checksum = 0;
                foreach (char ch in body) checksum ^= ch;
                foreach (byte value in Encoding.ASCII.GetBytes("$" + $"{body}*{checksum:X2}\r\n"))
                    parser.ReceiveByte(value, clock.GetTimestamp());
            }
            Check(session.Synchronize().Outcome == ClockWriteOutcome.Blocked && clock.Attempts == 0, "Non-live RMC modes are not clock sources");
        }
        foreach (int quality in new[] { 0, 6, 7, 8, 99 })
        {
            var clock = new FakeWindowsClock(StartUtc);
            var session = Create(clock);
            long generation = session.Connect();
            Feed(clock, session, generation, LargeOffset);
            session.ObserveFix(new(quality, 0, null, null, null, clock.GetTimestamp()));
            Check(session.Synchronize().Outcome == ClockWriteOutcome.Blocked && clock.Attempts == 0,
                "No-fix, estimated, manual, simulated and unknown fixes cannot synchronize");
            session.ObserveFix(new(1, 8, null, null, null, clock.GetTimestamp()));
            Feed(clock, session, generation, LargeOffset);
            Check(session.Synchronize().Outcome == ClockWriteOutcome.Verified, "Fresh valid fixes recover automatic synchronization");
        }
        {
            var clock = new FakeWindowsClock(StartUtc);
            var session = Create(clock);
            long generation = session.Connect();
            Feed(clock, session, generation, TimeSpan.Zero);
            Check(session.Synchronize().Decision == CorrectionState.WithinDeadband, "A no-adjustment check starts the configured interval");
            Feed(clock, session, generation, LargeOffset);
            Check(session.Synchronize().Decision == CorrectionState.Cooldown && clock.Attempts == 0,
                "Configured interval also applies after a no-adjustment check");
            clock.Advance(TimeSpan.FromSeconds(60));
            Feed(clock, session, generation, LargeOffset);
            Check(session.Synchronize().Outcome == ClockWriteOutcome.Verified, "The next interval checks and corrects accumulated drift");
        }
        return checks;

        static ClockCorrectionSession Create(FakeWindowsClock clock) => new(clock, utc => clock.TrySetUtc(utc) ? 0 : 1314);
        static void Feed(FakeWindowsClock clock, ClockCorrectionSession session, long generation, TimeSpan offset, int count = 3)
        {
            for (int i = 0; i < count; i++)
            {
                clock.Advance(OneSecond);
                session.ObserveRmc(generation, new(clock.GetUtcNow() + offset, clock.GetTimestamp()));
            }
        }
        void Check(bool condition, string reason)
        {
            if (!condition) throw new InvalidOperationException("Automatic synchronization: " + reason);
            checks++;
        }
    }

    private enum FakeWriteResult { NotAttempted, Verified, AccessDenied, ReadbackMismatch }

    private sealed class Scenario
    {
        public FakeWindowsClock Clock { get; }
        public ClockCorrectionPolicy Policy { get; }
        public long Generation { get; set; }
        public FakeWriteResult WriteResult { get; private set; }

        public Scenario(DateTimeOffset? initialUtc = null)
        {
            Clock = new(initialUtc ?? StartUtc);
            Policy = new(Clock, Options);
            Generation = Policy.BeginConnection();
        }

        public void FeedRmc(TimeSpan gpsMinusWindows)
        {
            Clock.Advance(OneSecond);
            Policy.ObserveRmc(Generation, Clock.GetUtcNow() + gpsMinusWindows, Clock.GetTimestamp());
        }

        public void FeedSequence(TimeSpan gpsMinusWindows)
        {
            for (int i = 0; i < Options.RequiredConsecutiveSamples; i++)
                FeedRmc(gpsMinusWindows);
        }

        public CorrectionDecision Tick(bool correctionsEnabled = false, CorrectionConfirmation? approval = null)
        {
            var decision = Policy.Evaluate(correctionsEnabled, approval);
            WriteResult = FakeWriteResult.NotAttempted;
            if (decision is { State: CorrectionState.Apply, TargetUtc: { } targetUtc })
            {
                WriteResult = !Clock.TrySetUtc(targetUtc) ? FakeWriteResult.AccessDenied
                    : Clock.GetUtcNow() == targetUtc ? FakeWriteResult.Verified
                    : FakeWriteResult.ReadbackMismatch;
            }
            return decision;
        }
    }

    private sealed class FakeWindowsClock(DateTimeOffset utcNow) : TimeProvider
    {
        private long _timestamp;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override DateTimeOffset GetUtcNow() => utcNow;
        public override long GetTimestamp() => _timestamp;
        public bool DenyWrites { get; set; }
        public bool IgnoreWrites { get; set; }
        public int Attempts { get; private set; }

        public void Advance(TimeSpan elapsed)
        {
            _timestamp += elapsed.Ticks;
            utcNow += elapsed;
        }

        public void StepUtc(TimeSpan delta) => utcNow += delta;

        public bool TrySetUtc(DateTimeOffset requestedUtc)
        {
            Attempts++;
            if (DenyWrites)
                return false;
            if (!IgnoreWrites)
                utcNow = requestedUtc;
            return true;
        }
    }
}
