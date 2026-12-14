using System;
using Terraria;

namespace TerrariaPlayerAgent.Common;

// A bounded world interaction. Parent tasks may also invoke the same domain executor.
internal abstract class WorldWorkOrder(Player actor, ulong budget)
{
    internal Player Actor => actor;
    internal ulong Deadline { get; private set; } = Main.GameUpdateCount + budget;
    internal bool Expired => Main.GameUpdateCount >= Deadline;
    internal abstract string Kind { get; }
    internal abstract string Activity { get; }
    internal abstract string TimeoutReason { get; }
    internal virtual bool PauseForSafety => true;
    internal abstract void ResetRoute();
    internal abstract WorldWorkResult? AdvanceWork(DemoPlayerSystem demo, Func<bool> authorized);
    internal abstract object Evidence(WorldWorkResult result);
    internal virtual WorldWorkResult ConfirmOutcome(WorldWorkResult result) => result;

    // Used by the autonomous parent's bounded child steps, not by standalone orders.
    internal void ExtendDeadline(ulong ticks) => Deadline += ticks;
}

internal sealed record WorldWorkResult(string Status, string ReasonCode, string Description, bool? Committed = false,
    object? Evidence = null);
