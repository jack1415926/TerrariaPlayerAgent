using System;
using TerrariaPlayerAgent.Common;

namespace TerrariaPlayerAgent.UnitSelfCheck;

// Deterministic replay checks for Common/DisplaySync.cs.
internal static class DisplayChecks
{
    public static void Run(CheckRunner r)
    {
        NormalMovement(r);
        InterpolationDelayIsHonoured(r);
        StopHoldsAuthority(r);
        DirectionReversal(r);
        IrregularIntervals(r);
        ExtrapolationUsesTicksPerSecond(r);
        ExtrapolationIsCappedAndContinuous(r);
        MovingThenStoppingDoesNotOvershoot(r);
        OutOfOrderAndDuplicate(r);
        UnmarkedJumpIsNotATeleport(r);
        ResetClearsDisplayAndCounters(r);
        CorrectionHistoryIsBounded(r);
        MovementRecoversAfterOutage(r);
        StaleRecoveryThenStop(r);
        RepeatedOutagesStayBounded(r);
        BuffersStayBounded(r);
        NormalPlaybackIsNotRateLimited(r);
        ExplicitTeleportOnNormalCadenceResetsImmediately(r);
        ExplicitTeleportDuringOutageResetsImmediately(r);
    }

    private static SyncSnapshot Snap(uint sequence, double receivedAt, float x, float y = 0f,
        float vx = 2f, float vy = 0f, long tick = 0, bool teleported = false) =>
        new()
        {
            Sequence = sequence, ServerTick = tick, X = x, Y = y,
            VelocityX = vx, VelocityY = vy, ReceivedAt = receivedAt,
            Teleported = teleported
        };

    private static void NormalMovement(CheckRunner r)
    {
        var sync = new DisplaySync();
        for (uint i = 0; i < 6; i++)
            r.Check($"accept seq {i}", sync.Add(Snap(i + 1, i * 0.1, i * 12f)) == SnapshotResult.Accepted);

        r.Check("sample exists", sync.TrySample(0.35, out DisplaySample sample));
        r.Near("interpolates between snapshots", 27.6f, sample.X, 0.01f);
        r.Check("not extrapolated", !sample.Extrapolated);
        r.Check("not stale", !sample.Stale);

        sync.TrySample(0.1, out DisplaySample early);
        r.Near("starts at oldest snapshot", 0f, early.X, 0.01f);
    }

    private static void InterpolationDelayIsHonoured(CheckRunner r)
    {
        var sync = new DisplaySync();
        sync.Add(Snap(1, 0.0, 0f, vx: 1f));
        sync.Add(Snap(2, 0.1, 6f, vx: 1f));
        r.Check("delayed samples", sync.TrySample(0.15, out DisplaySample sample));
        r.Near("uses the delayed render time", 1.8f, sample.X, 0.01f);
        r.Check("delay sample is interpolated", !sample.Extrapolated);
    }

    private static void StopHoldsAuthority(CheckRunner r)
    {
        var sync = new DisplaySync();
        sync.Add(Snap(1, 0.0, 50f, vx: 0f));
        sync.Add(Snap(2, 0.1, 50f, vx: 0f));
        sync.Add(Snap(3, 0.2, 50f, vx: 0f));

        r.Check("stop samples", sync.TrySample(0.6, out DisplaySample sample));
        r.Near("stopped actor stays at authority", 50f, sample.X, 0.001f);
        r.Check("stop is not extrapolated", !sample.Extrapolated);
        r.Check("stop is not stale before the stale window", !sample.Stale);

        sync.TrySample(0.2 + sync.StaleAfter + 0.01, out DisplaySample late);
        r.Check("stale after silence", late.Stale);
        r.Near("stale holds the last authority", 50f, late.X, 0.001f);
    }

    private static void DirectionReversal(CheckRunner r)
    {
        var sync = new DisplaySync();
        sync.Add(Snap(1, 0.0, 0f));
        sync.Add(Snap(2, 0.1, 12f));
        sync.Add(Snap(3, 0.2, 6f, vx: -1f));
        r.Check("reversal samples", sync.TrySample(0.25, out DisplaySample sample));
        r.Near("reversal interpolates backwards", 10.2f, sample.X, 0.01f);
    }

    private static void IrregularIntervals(CheckRunner r)
    {
        var sync = new DisplaySync();
        sync.Add(Snap(1, 0.00, 0f));
        sync.Add(Snap(2, 0.06, 6f));
        sync.Add(Snap(3, 0.20, 20f));
        sync.Add(Snap(4, 0.27, 27f));
        r.Check("irregular samples", sync.TrySample(0.20, out DisplaySample sample));
        r.Near("uses receive times", 8f, sample.X, 0.05f);
        r.Check("stays inside the segment", sample.X >= 6f && sample.X <= 20f);
    }

    private static void ExtrapolationUsesTicksPerSecond(CheckRunner r)
    {
        var sync = new DisplaySync();
        sync.Add(Snap(1, 0.0, 0f, vx: 3f));
        sync.Add(Snap(2, 0.1, 10f, vx: 3f));

        r.Check("extrapolates during a gap", sync.TrySample(0.35, out DisplaySample sample));
        r.Check("gap sample is extrapolated", sample.Extrapolated);
        r.Near("prediction converts ticks to pixels", 33.4f, sample.X, 0.01f);
        r.Near("predicted displacement", 23.4f, sample.X - 10f, 0.01f);
    }

    private static void ExtrapolationIsCappedAndContinuous(CheckRunner r)
    {
        var sync = new DisplaySync();
        sync.Add(Snap(1, 0.0, 0f, vx: 3f));
        sync.Add(Snap(2, 0.1, 10f, vx: 3f));

        r.Check("capped sample", sync.TrySample(0.5, out DisplaySample capped));
        r.Near("stops at the 150 ms endpoint", 37f, capped.X, 0.01f);

        r.Check("still capped", sync.TrySample(0.55, out DisplaySample stillCapped));
        r.Near("cap holds before staleness", 37f, stillCapped.X, 0.01f);

        sync.TrySample(0.59, out DisplaySample beforeStale);
        sync.TrySample(0.62, out DisplaySample afterStale);
        r.Check("stale flag crosses the threshold", !beforeStale.Stale && afterStale.Stale);
        r.Near("no backward jump when going stale", 0f, afterStale.X - beforeStale.X, 0.01f);
        r.Near("stale keeps the predicted endpoint", 37f, afterStale.X, 0.01f);
    }

    private static void MovingThenStoppingDoesNotOvershoot(CheckRunner r)
    {
        var sync = new DisplaySync();
        sync.Add(Snap(1, 0.0, 0f, vx: 3f));
        sync.Add(Snap(2, 0.1, 18f, vx: 3f));
        sync.Add(Snap(3, 0.2, 36f, vx: 0f));
        sync.Add(Snap(4, 0.3, 36f, vx: 0f));

        sync.TrySample(0.25, out DisplaySample moving);
        r.Near("still moves before the stop", 23.4f, moving.X, 0.01f);

        for (int step = 0; step <= 10; step++)
        {
            double now = 0.4 + step * 0.05;
            sync.TrySample(now, out DisplaySample sample);
            if (sample.X > 36.001f || sample.X < 35.999f)
            {
                r.Check($"stopped display stays at 36 (now={now:F2}, x={sample.X:F3})", false);
                return;
            }
        }
        r.Check("stopped display never overshoots", true);
    }

    private static void OutOfOrderAndDuplicate(CheckRunner r)
    {
        var sync = new DisplaySync();
        sync.Add(Snap(5, 0.1, 50f));
        r.Check("duplicate rejected", sync.Add(Snap(5, 0.1, 50f)) == SnapshotResult.Duplicate);
        r.Check("old snapshot rejected", sync.Add(Snap(3, 0.0, 0f)) == SnapshotResult.OutOfOrder);
        r.Check("counters", sync.DuplicateCount == 1 && sync.OutOfOrderCount == 1);
        sync.TrySample(0.2, out DisplaySample sample);
        r.Near("old snapshot never overwrites", 50f, sample.X, 0.001f);
    }

    private static void UnmarkedJumpIsNotATeleport(CheckRunner r)
    {
        var sync = new DisplaySync();
        sync.Add(Snap(1, 0.0, 0f));
        sync.Add(Snap(2, 0.1, 500f));
        r.Check("unmarked jump is not a teleport", sync.TeleportCount == 0);
        r.Check("unmarked jump keeps both snapshots", sync.BufferedSnapshots == 2);
    }

    private static void ResetClearsDisplayAndCounters(CheckRunner r)
    {
        var sync = new DisplaySync();
        sync.Add(Snap(1, 0.0, 10f));
        sync.TrySample(0.1, out _);
        sync.RecordCorrection(2.5f, 0.1);
        sync.Reset();

        r.Check("reset drops snapshots", !sync.HasSnapshots);
        r.Check("reset stops sampling", !sync.TrySample(0.2, out _));
        r.Check("reset clears per-instance counters",
            sync.ReceivedCount == 0 && sync.CorrectionCount == 0 &&
            sync.ExtrapolatedFrames == 0 && sync.LastCorrection == 0f && sync.MaxCorrection == 0f);
        r.Check("reset allows a new sequence", sync.Add(Snap(1, 0.3, 99f)) == SnapshotResult.Accepted);
    }

    private static void CorrectionHistoryIsBounded(CheckRunner r)
    {
        var sync = new DisplaySync();
        sync.Add(Snap(1, 0.0, 0f));
        for (int i = 0; i < DisplaySync.CorrectionHistory + 10; i++)
            sync.RecordCorrection(i, 0.1 + i * 0.001);
        r.Check("history is bounded", sync.RecentCorrections.Count == DisplaySync.CorrectionHistory);
        r.Check("correction counters", sync.CorrectionCount == DisplaySync.CorrectionHistory + 10);
        r.Check("max correction tracked", sync.MaxCorrection == DisplaySync.CorrectionHistory + 9);
    }

    private static void MovementRecoversAfterOutage(CheckRunner r)
    {
        var cases = new (string Label, float X, float Vx, double End, float Expected)[]
        {
            ("behind", 10f, 0f, 2.3, 10f),
            ("ahead", 60f, 3f, 2.8, 87f),
            ("reversed", 5f, -3f, 2.8, -22f),
            ("large gap", 200f, 0f, 4.0, 200f)
        };
        foreach (var (label, x, velocity, end, expected) in cases)
        {
            var (sync, previous, maxStep, corrected) = FreezePrediction(r);
            RunFrames(sync, 0.7, 0.8, ref previous, ref maxStep, ref corrected);
            sync.Add(Snap(3, 0.8, x, vx: velocity, teleported: false));
            if (label == "large gap")
                r.Check("large movement after an outage is not a teleport", sync.TeleportCount == 0);
            RunFrames(sync, 0.8, end, ref previous, ref maxStep, ref corrected);
            r.Check($"recovery ({label}) is rate limited", corrected);
            r.Check($"recovery ({label}) never jumps more than one step", maxStep <= 10.01f);
            r.Near($"recovery ({label}) converges", expected, previous, 0.5f);
        }
    }

    private static void StaleRecoveryThenStop(CheckRunner r)
    {
        var (sync, previous, maxStep, corrected) = FreezePrediction(r);
        RunFrames(sync, 0.7, 0.8, ref previous, ref maxStep, ref corrected);
        sync.Add(Snap(3, 0.8, 10f, vx: 0f));
        sync.Add(Snap(4, 0.9, 10f, vx: 0f));
        RunFrames(sync, 0.8, 2.3, ref previous, ref maxStep, ref corrected);

        r.Near("recovery then stop settles", 10f, previous, 0.5f);
        float settled = previous;
        float settleStep = 0f;
        bool unused = false;
        RunFrames(sync, 2.3, 2.8, ref previous, ref settleStep, ref unused);
        r.Check("recovery then stop does not drift", settleStep <= 0.01f);
        r.Near("recovery then stop holds position", settled, previous, 0.01f);
    }

    private static void RepeatedOutagesStayBounded(CheckRunner r)
    {
        var sync = new DisplaySync();
        uint sequence = 1;
        double time = 0;
        float x = 0f, previous = 0f, maxStep = 0f;
        bool corrected = false;
        for (int cycle = 0; cycle < 3; cycle++)
        {
            sync.Add(Snap(sequence++, time, x, vx: 3f));
            time += 0.1; x += 18f;
            sync.Add(Snap(sequence++, time, x, vx: 3f));

            double staleAt = time + 0.8;
            r.Check($"cycle {cycle} goes stale", sync.TrySample(staleAt, out DisplaySample stale) && stale.Stale);
            previous = stale.X;
            RunFrames(sync, staleAt, staleAt + 0.2, ref previous, ref maxStep, ref corrected);

            time = staleAt + 0.2; x += 10f;
            sync.Add(Snap(sequence++, time, x, vx: 0f));
            RunFrames(sync, time, time + 0.7, ref previous, ref maxStep, ref corrected);
            r.Near($"cycle {cycle} converges after recovery", x, previous, 0.5f);
        }
        r.Check("repeated outages stay rate limited", maxStep <= 10.01f);
        r.Check("buffer stays bounded", sync.BufferedSnapshots <= DisplaySync.Capacity);
        r.Check("corrections stay bounded", sync.RecentCorrections.Count <= DisplaySync.CorrectionHistory);
    }

    private static void BuffersStayBounded(CheckRunner r)
    {
        var sync = new DisplaySync();
        for (uint i = 1; i <= 40; i++) sync.Add(Snap(i, i * 0.05, i * 2f));
        r.Check("snapshot buffer capped", sync.BufferedSnapshots == DisplaySync.Capacity);
        r.Check("all snapshots counted", sync.ReceivedCount == 40);
    }

    private static void NormalPlaybackIsNotRateLimited(CheckRunner r)
    {
        var sync = new DisplaySync();
        sync.Add(Snap(1, 0.0, 0f, vx: 3f));
        sync.Add(Snap(2, 0.1, 18f, vx: 3f));
        sync.TrySample(0.12, out _);

        sync.Add(Snap(3, 0.15, 90f, vx: 3f));
        r.Check("normal playback samples", sync.TrySample(0.3, out DisplaySample sample));
        r.Check("normal playback is not rate limited", !sample.Correcting);
        r.Near("normal playback reaches the target", 95.4f, sample.X, 0.01f);
    }

    private static void ExplicitTeleportOnNormalCadenceResetsImmediately(CheckRunner r)
    {
        var sync = new DisplaySync();
        sync.Add(Snap(1, 0.0, 0f));
        sync.Add(Snap(2, 0.1, 10f));
        sync.TrySample(0.12, out _);

        sync.Add(Snap(3, 0.2, 500f, teleported: true));
        r.Check("normal-cadence teleport is counted", sync.TeleportCount == 1);
        r.Check("normal-cadence teleport discards older snapshots", sync.BufferedSnapshots == 1);
        r.Check("normal-cadence teleport samples", sync.TrySample(0.25, out DisplaySample sample));
        r.Near("normal-cadence teleport lands immediately", 500f, sample.X, 0.001f);
        r.Check("normal-cadence teleport is not eased", !sample.Correcting);
    }

    private static void ExplicitTeleportDuringOutageResetsImmediately(CheckRunner r)
    {
        var (sync, previous, maxStep, corrected) = FreezePrediction(r);
        RunFrames(sync, 0.7, 0.8, ref previous, ref maxStep, ref corrected);

        sync.Add(Snap(3, 0.8, 300f, teleported: true));
        r.Check("explicit teleport during outage is counted", sync.TeleportCount == 1);
        r.Check("explicit teleport samples", sync.TrySample(0.81, out DisplaySample sample));
        r.Near("explicit teleport lands immediately", 300f, sample.X, 0.001f);
        r.Check("explicit teleport is not eased", !sample.Correcting);
    }

    private static (DisplaySync sync, float previous, float maxStep, bool corrected) FreezePrediction(CheckRunner r)
    {
        var sync = new DisplaySync();
        sync.Add(Snap(1, 0.0, 0f, vx: 3f));
        sync.Add(Snap(2, 0.1, 10f, vx: 3f));
        sync.TrySample(0.7, out DisplaySample frozen);
        r.Check("freeze is stale", frozen.Stale);
        r.Near("freeze sits on the prediction endpoint", 37f, frozen.X, 0.01f);
        return (sync, frozen.X, 0f, false);
    }

    private static void RunFrames(DisplaySync sync, double from, double to,
        ref float previous, ref float maxStep, ref bool corrected)
    {
        int frames = (int)Math.Round((to - from) * 60);
        for (int i = 1; i <= frames; i++)
        {
            sync.TrySample(from + i / 60.0, out DisplaySample sample);
            maxStep = MathF.Max(maxStep, MathF.Abs(sample.X - previous));
            previous = sample.X;
            if (sample.Correcting) corrected = true;
        }
    }
}
