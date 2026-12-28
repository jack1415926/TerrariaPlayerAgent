using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.Linq;

namespace TerrariaPlayerAgent.Common;

internal enum LocalBehavior { Wait, Follow, Return, Guard, Work, Model, Defend, Pursue, Retreat, Survival, NativeAction, SafetyWait,
    AssistFollow, SupplyArrows, FetchArrows, SortBox, Scout, MineIron, Suggest, QuickStack, SortPack, UpgradePick }

internal readonly record struct BehaviorCandidate(LocalBehavior Behavior, int Utility, string Reason,
    bool Allowed = true, bool Urgent = false);

// Evaluates feasible alternatives only. Authorization and native control gates are enforced at the executor.
internal sealed class LocalDecision
{
    private const ulong HoldTicks = 18;
    private const int SwitchMargin = 8;
    private readonly bool timing = Environment.GetEnvironmentVariable("TPA_MP_TIMING") == "1";
    private BehaviorCandidate current = new(LocalBehavior.Wait, 0, "idle");
    private BehaviorCandidate baseline, defense, retreat;
    internal IReadOnlyList<BehaviorCandidate> Opportunities { get; set; } = [];
    private LocalBehavior fixedPriority;
    private ulong since;
    private int evaluations, switches, preemptions;
    private long totalCost, peakCost;

    internal LocalBehavior Choose(BehaviorCandidate primary, BehaviorCandidate response, BehaviorCandidate escape, ulong tick)
    {
        long started = timing ? Stopwatch.GetTimestamp() : 0;
        baseline = primary;
        defense = response;
        retreat = escape;
        // Read-only comparison with the former defense-first policy using the same available executor.
        fixedPriority = response.Allowed ? response.Behavior : primary.Behavior;
        var chosen = Prefer(Prefer(primary, response), escape);
        foreach (var item in Opportunities) chosen = Prefer(chosen, item);
        if (!chosen.Urgent && tick - since < HoldTicks)
        {
            BehaviorCandidate held = current.Behavior == primary.Behavior ? primary :
                current.Behavior == response.Behavior ? response : escape;
            foreach (var item in Opportunities)
                if (item.Behavior == current.Behavior) held = item;
            if (held.Behavior == current.Behavior && held.Allowed && chosen.Utility - held.Utility <= SwitchMargin)
                chosen = held;
        }
        Apply(chosen, tick);
        evaluations++;
        if (timing)
        {
            long elapsed = Stopwatch.GetTimestamp() - started;
            totalCost += elapsed;
            peakCost = Math.Max(peakCost, elapsed);
        }
        return chosen.Behavior;
    }

    private static BehaviorCandidate Prefer(BehaviorCandidate current, BehaviorCandidate proposed) =>
        proposed.Allowed && (!current.Allowed || (proposed.Urgent == current.Urgent
            ? proposed.Utility > current.Utility : proposed.Urgent)) ? proposed : current;

    internal void Forced(LocalBehavior behavior, string reason, ulong tick, bool urgent = false)
    {
        Opportunities = [];
        baseline = new(behavior, 0, reason, true, urgent);
        defense = new(LocalBehavior.Defend, 0, "control_unavailable", false);
        retreat = new(LocalBehavior.Retreat, 0, "control_unavailable", false);
        fixedPriority = behavior;
        Apply(baseline, tick);
    }

    internal void Release(ulong tick) => Forced(LocalBehavior.Wait, "input_released", tick);
    internal void Fallback(BehaviorCandidate primary, ulong tick) =>
        Apply(primary with { Reason = "selected_response_unavailable" }, tick);

    private void Apply(BehaviorCandidate selected, ulong tick)
    {
        if (selected.Behavior != current.Behavior)
        {
            switches++;
            if (selected.Urgent) preemptions++;
            since = tick;
        }
        current = selected;
    }

    internal string Scores() => $"当前 {current.Behavior}，基础 {baseline.Utility}" +
        (defense.Allowed ? $"，防御 {defense.Utility}" : "") + (retreat.Allowed ? $"，撤退 {retreat.Utility}" : "");

    internal object Snapshot() => new
    {
        behavior = current.Behavior.ToString(), current.Reason, since, evaluations, switches, preemptions,
        fixedPriority = fixedPriority.ToString(),
        candidateCount = (baseline.Allowed ? 1 : 0) + (defense.Allowed ? 1 : 0) + (retreat.Allowed ? 1 : 0) + Opportunities.Count(c => c.Allowed),
        candidates = new[] { baseline, defense, retreat }.Concat(Opportunities).Select(Describe).ToArray(),
        meanMs = timing && evaluations > 0 ? totalCost * 1000d / Stopwatch.Frequency / evaluations : (double?)null,
        peakMs = timing ? peakCost * 1000d / Stopwatch.Frequency : (double?)null
    };

    private static object Describe(BehaviorCandidate item) =>
        new { behavior = item.Behavior.ToString(), item.Utility, item.Reason, item.Allowed, item.Urgent };
}
