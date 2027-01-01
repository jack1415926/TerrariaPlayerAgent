using System;
using Microsoft.Xna.Framework;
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
        internal bool Announced;
        internal bool Active => started.HasValue;
        internal ulong Elapsed(ulong now) => started.HasValue ? now - started.Value : 0;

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
    private readonly LocalDecision localDecision = new();
    private MultiplayerCompanion.Perception localRisk;
    private ulong localRiskTick = ulong.MaxValue;
    private ulong? environmentSince;
    private int safetyResumes;
    private ulong resumedUntil, nextSafetyNotice, nextHelp;

    private void RecordSafetyResume(bool announce = true)
    {
        safetyResumes++;
        resumedUntil = Main.GameUpdateCount + 90;
        if (announce) SafetyNotice("安全了，我继续刚才的工作。");
    }

    private bool SafetyNotice(string message)
    {
        if (Main.GameUpdateCount < nextSafetyNotice || !Probe.ControllerValid) return false;
        nextSafetyNotice = Main.GameUpdateCount + 90;
        Probe.NotifyController("[TPA] " + message);
        return true;
    }

    private static bool IsShortModelGoal(Goal? goal) =>
        goal is { hostSession.Length: > 0, RecipeRequest: null, woodAmount: null, pickupItemType: null, Plan: null, Intent: null };

    private void ObserveLocalRisk()
    {
        localRiskTick = Main.GameUpdateCount;
        companion.CheckEvent(Demo, Probe);
        companion.ProtectedNpc = HoldFire ? protectedNpc : null;
        if (ActionsEnabled && Probe.ControllerValid && Demo.Actor is { dead: false } actor &&
            NativeCombat.IsAuthoritativeActor(actor))
        {
            localRisk = companion.Observe(actor, Main.player[Probe.ControllerSlot],
                Demo.Role.AllowCombat && (!HoldFire || protectedNpc.HasValue) && combatSession.Local == null);
        }
        else
        {
            companion.Risk.Clear();
            localRisk = default;
        }
        companion.TrackDanger(localRisk.Hostile, localRiskTick);
    }

    private bool UnsafeForPlan(Player actor) => localRiskTick == Main.GameUpdateCount
        ? localRisk.Hostile || localRisk.Environment
        : NativeSurvival.EnvironmentalDanger(actor) || MultiplayerCompanion.InDanger(actor);

    private void UpdateWorkSafety(bool usingSurvival)
    {
        Player? worker = worldWork?.Order is { PauseForSafety: true } order ? order.Actor :
            woodCollection == null ? autonomous?.Actor ?? craftAndEquip?.Actor : null;
        if (worker == null) return;
        string? danger = usingSurvival ? "survival" : companion.Risk.IncomingShot ? "projectile" : localRisk.Hostile ? "hostile" :
            localRisk.Environment ? "environment" : activeGoal?.Assistance != null && OwnerFighting ? "owner_combat" : null;
        ulong now = Main.GameUpdateCount;
        if (danger != null)
        {
            bool entered = workPause.Hold(danger, now);
            if (worldWork?.Order is ExplorationOrder survey && localRisk.Hostile)
            {
                if (companion.Risk.Critical(worker))
                    survey.RequestSafetyReturn("生命不足以承受当前威胁");
                else if (workPause.Elapsed(now) >= 45 && now % 15 == 0 &&
                    (!Demo.Role.AllowCombat || HoldFire || !HasSurveyDefense(worker)))
                    survey.RequestSafetyReturn("持续遇险且无法有效自卫");
            }
            if (!entered) return;
            worldWork?.Order.ResetRoute();
            autonomous?.Pause();
            craftAndEquip?.Pause();
            workPause.Announced = SafetyNotice(usingSurvival ? "我先用一下补给。" : "有危险，我先避一下。");
            if (!usingSurvival) Demo.Stop();
            return;
        }
        bool announced = workPause.Announced;
        if (workPause.Resume(now, Demo.AttackInputActive || Demo.MovementInputActive ||
            worker.itemAnimation > 0 || worker.itemTime > 0 || worker.reuseDelay > 0) is ulong elapsed)
        {
            RecordSafetyResume(announced);
            autonomous?.Resume(elapsed);
        }
    }

    private static bool HasSurveyDefense(Player worker)
    {
        for (int i = 0; i < 50; i++)
            if (!worker.inventory[i].IsAir && NativeCombat.CanAttack(worker, worker.inventory[i])) return true;
        return NativeCombat.HasSummon(worker);
    }

    private void EndUnsupportedEnvironment()
    {
        if (!localRisk.Environment || activeGoal == null)
        {
            environmentSince = null;
            return;
        }
        if (worldWork == null && woodCollection == null && autonomous == null && craftAndEquip == null && ActivePlan == null)
            return;
        ulong now = Main.GameUpdateCount;
        environmentSince ??= now;
        if (now - environmentSince.Value < 180) return;
        const string code = "environment_unsupported";
        const string message = "环境危险持续，当前能力无法安全继续任务。";
        if (ActivePlan != null) EndActivePlan("failed", code, message);
        else if (worldWork is { } work) FinishWorldWork(work, new("failed", code, message));
        else if (autonomous != null) EndAutonomous("failed", message);
        else if (craftAndEquip != null) EndCraftAndEquip("failed", message);
        else if (woodCollection != null) EndWoodCollection("failed", message);
    }

    private void ArbitrateCompanion(bool usingSurvival)
    {
        ulong tick = Main.GameUpdateCount;
        if (!usingSurvival && tick >= nextHelp && tick >= nextSafetyNotice &&
            Demo.Actor is { dead: false } hurt && localRisk.Hostile && companion.Risk.Critical(hurt))
        {
            SafetyNotice("我快撑不住了，帮我挡一下！");
            nextHelp = tick + 600;
        }
        if (usingSurvival)
        {
            // Survival cleared the old control intent. It must not reappear after the animation.
            modelInput.Release();
            companion.YieldSafety(Demo, "survival_owns_input");
            localDecision.Forced(LocalBehavior.Survival, "authorized_consumable", tick, urgent: true);
            return;
        }
        if (!ActionsEnabled || !Probe.ControllerValid || Demo.Actor is not { dead: false } actor ||
            !NativeCombat.IsAuthoritativeActor(actor))
        {
            companion.ClearDefense();
            localDecision.Forced(LocalBehavior.Wait, "actor_or_controller_unavailable", tick);
            return;
        }
        if (modelInput.Active(Demo) && IsShortModelGoal(activeGoal) && actor.itemAnimation == 0 && actor.itemTime == 0 &&
            (companion.Risk.IncomingShot || companion.Risk.Contacts > 1 && companion.Risk.Critical(actor)))
        {
            modelInput.Stop(Demo, interrupted: true);
        }
        bool hasModelInput = modelInput.Active(Demo);
        if (!hasModelInput) modelInput.Release();
        bool modelWaiting = IsShortModelGoal(activeGoal) && !hasModelInput || ActivePlan is { IsWaiting: true };
        bool interruptedWork = workPause.Active || woodCollection is { Paused: true };
        bool workRunning = activeGoal != null && !modelWaiting && !interruptedWork &&
            committedCraft == null && activeGoal.id != modelWoodResult?.id;

        if (Demo.AttackInputActive || actor.itemAnimation > 0 || actor.itemTime > 0)
        {
            if (!workRunning && !interruptedWork && !modelWaiting) companion.TryDefenseJump(Demo, actor);
            localDecision.Forced(LocalBehavior.NativeAction, "native_animation_or_cooldown", tick);
            return;
        }

        Player owner = Main.player[Probe.ControllerSlot];
        float gap = owner.dead && companion.EventSupport != null
            ? Vector2.Distance(companion.SupportCenter(owner), actor.Bottom) : Vector2.Distance(owner.Center, actor.Center);
        int returnCost = (int)Math.Clamp((gap - 64) / 2, 0, 48);
        var primary = workRunning ? new BehaviorCandidate(hasModelInput ? LocalBehavior.Model : LocalBehavior.Work, 55, "authorized_task") :
            interruptedWork ? new(LocalBehavior.SafetyWait, 20, workPause.Reason ?? "harvest_safety_window") :
            companion.Returning ? new(LocalBehavior.Return, 55 + returnCost, "player_return_order") :
            companion.Following ? new(LocalBehavior.Follow, 28 + returnCost, "player_follow_order") :
            companion.HasOrder ? new(LocalBehavior.Guard, 15, "player_hold_order") :
            new BehaviorCandidate(LocalBehavior.Wait, 10, modelWaiting ? "model_wait" : "idle");
        var defense = companion.ConsiderDefense(Demo, actor, owner, localRisk,
            Demo.Role.AllowCombat && !workRunning && warehouse?.CarriesAmmunition != true &&
                craftBatch?.CarriesAmmunition != true && (!HoldFire || protectedNpc.HasValue),
            interruptedWork && activeGoal?.Assistance == null || modelWaiting, gap);
        CombatRisk.Escape retreatGoal = default;
        var retreat = workRunning ? new BehaviorCandidate(LocalBehavior.Retreat, 0, "active_input_owner", false) :
            companion.ConsiderRetreat(Demo, actor, owner, localRisk, interruptedWork || modelWaiting, defense.Candidate.Allowed, out retreatGoal,
                workPause.Active && worldWork?.Order is ExplorationOrder survey ? survey.RetreatAnchor : null);
        ReviewAssistance(actor, owner, gap, tick);
        LocalBehavior choice = localDecision.Choose(primary, defense.Candidate, retreat, tick);
        if (choice is LocalBehavior.Defend or LocalBehavior.Pursue && companion.ExecuteDefense(Demo, Probe, actor, defense))
            return;
        if (choice == LocalBehavior.Retreat && companion.ExecuteRetreat(Demo, actor, retreatGoal))
        {
            // A passing boss may only be in the 160 px defense window during
            // the dodge. Preserve the post's escape input and revalidate the shot.
            if (primary.Behavior == LocalBehavior.Guard && companion.OwnsRetreatInput(Demo) &&
                defense is { Candidate.Allowed: true, Target.boss: true, Approach: null } &&
                CombatWeapon.Form(actor.inventory[defense.Slot]) == AttackForm.Shot)
                companion.ExecuteDefense(Demo, Probe, actor, defense);
            return;
        }
        if (TryAssist(choice, actor, tick)) return;
        if (choice != primary.Behavior && choice != LocalBehavior.Suggest) localDecision.Fallback(primary, tick);
        companion.YieldSafety(Demo, defense.Candidate.Reason);
        if (primary.Behavior is LocalBehavior.Follow or LocalBehavior.Return or LocalBehavior.Guard)
        {
            bool assisting = companion.Assisting;
            companion.Update(Demo, Probe, localRisk.Hostile);
            if (assisting && !companion.Assisting && assistance is { } state)
            {
                state.Grants.Remove(LocalBehavior.AssistFollow);
                state.Outcome = "自主跟随已停止，重新跟随需要再次授权";
            }
        }
    }

    private object DecisionSnapshot() => new
    {
        assistance = assistance == null ? null : new
        {
            mode = assistance.Mode, activity = activeGoal?.Assistance?.Behavior.ToString(), assistance.Outcome,
            assistance.Notices, assistance.NextReview, opportunities = assistance.Review.ToArray(),
            cooldowns = assistance.Cooldowns
        },
        selection = localDecision.Snapshot(), hostile = localRisk.Hostile, environment = localRisk.Environment,
        contacts = companion.Risk.Contacts, overlapping = companion.Risk.Overlapping,
        incomingShot = companion.Risk.IncomingShot, expectedLoss = companion.Risk.ExpectedLoss,
        goalId = activeGoal?.id, planId = ActivePlan?.Id, planVersion = ActivePlan?.Version, taskId = ActivePlan?.TaskId,
        pauseReason = workPause.Reason ?? (woodCollection is { Paused: true } ? "harvest_safety_window" : null),
        safeAfter = workPause.Active ? (ulong?)workPause.SafeAfter : null, environmentSince, safetyResumes
    };

    private string InputOwner => survivalUse != null ? "survival" : modelInput.Active(Demo) ? "model" :
        companion.OwnsRetreatInput(Demo) ? "retreat" :
        companion.OwnsDefenseInput(Demo) ? "defense" :
        !Demo.MovementInputActive && !Demo.AttackInputActive &&
            ModContent.GetInstance<NativeMining>().Ticks == 0 ? "none" :
        workPause.Active ? "none" : worldWork != null ? "world_work" :
        activeGoal != null ? "local_task" : companion.HasOrder ? "companion" : "manual";
}
