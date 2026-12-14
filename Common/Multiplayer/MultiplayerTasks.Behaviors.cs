using Terraria;
using Terraria.ModLoader;

namespace TerrariaPlayerAgent.Common;

public sealed partial class MultiplayerTasks
{
    private struct SafetyPause
    {
        private ulong? started;
        internal ulong SafeAfter { get; private set; }
        internal string? Reason { get; private set; }
        internal bool Active => started.HasValue;

        internal bool Hold(string reason, ulong tick)
        {
            bool entering = !Active;
            started ??= tick;
            SafeAfter = tick + 90;
            Reason = reason;
            return entering;
        }

        internal ulong? Resume(ulong tick, bool inputBusy)
        {
            if (started is not ulong since || tick < SafeAfter || inputBusy) return null;
            this = default;
            return tick - since;
        }
    }

    private SafetyPause workPause;
    private bool modelInputIssued;
    private bool modelActionInterrupted;

    private static bool IsShortModelGoal(Goal? goal) =>
        goal is { hostSession.Length: > 0, RecipeRequest: null, woodAmount: null, pickupItemType: null, Plan: null };

    private bool ModelInputActive => modelInputIssued && (Demo.MovementInputActive || Demo.AttackInputActive ||
        goalAttackSequence != 0 && goalAttackSequence == Demo.AttackSequence &&
        Demo.Actor is { } actor && (actor.itemAnimation > 0 || actor.itemTime > 0));

    private void StopModelInput()
    {
        if (ModelInputActive) Demo.Stop();
        modelInputIssued = false;
    }

    private void UpdateWorkSafety(bool usingSurvival)
    {
        Player? worker = worldWork?.Order is { PauseForSafety: true } order ? order.Actor :
            woodCollection == null ? autonomous?.Actor : null;
        if (worker == null) return;
        string? danger = usingSurvival ? "survival" : MultiplayerCompanion.InDanger(worker) ? "hostile" :
            NativeSurvival.EnvironmentalDanger(worker) ? "environment" : null;
        ulong now = Main.GameUpdateCount;
        if (danger != null)
        {
            if (!workPause.Hold(danger, now)) return;
            worldWork?.Order.ResetRoute();
            autonomous?.Pause();
            if (!usingSurvival) Demo.Stop();
            return;
        }
        if (workPause.Resume(now, Demo.AttackInputActive || Demo.MovementInputActive ||
            worker.itemAnimation > 0 || worker.itemTime > 0) is ulong elapsed)
            autonomous?.Resume(elapsed);
    }

    private void ArbitrateCompanion(bool usingSurvival)
    {
        if (usingSurvival)
        {
            // Survival cleared the old control intent. It must not reappear after the animation.
            modelInputIssued = false;
            return;
        }
        if (!ModelInputActive) modelInputIssued = false;
        bool modelWaiting = IsShortModelGoal(activeGoal) && !modelInputIssued || ActivePlan is { IsWaiting: true };
        bool interruptedWork = workPause.Active || woodCollection is { Paused: true };
        bool workRunning = activeGoal != null && !modelWaiting && !interruptedWork &&
            committedCraft == null && activeGoal.id != modelWoodResult?.id;

        companion.ProtectedNpc = HoldFire ? protectedNpc : null;
        if (!companion.TryDefend(Demo, Probe, ActionsEnabled && !workRunning && (!HoldFire || protectedNpc.HasValue),
            urgentOnly: interruptedWork || modelWaiting) && !companion.OwnsDefenseInput(Demo))
            companion.Update(Demo, Probe);
    }

    private string InputOwner => survivalUse != null ? "survival" : ModelInputActive ? "model" :
        companion.OwnsDefenseInput(Demo) ? "defense" :
        !Demo.MovementInputActive && !Demo.AttackInputActive &&
            ModContent.GetInstance<NativeMining>().Ticks == 0 ? "none" :
        workPause.Active ? "none" : worldWork != null ? "world_work" :
        activeGoal != null ? "local_task" : companion.HasOrder ? "companion" : "manual";
}
