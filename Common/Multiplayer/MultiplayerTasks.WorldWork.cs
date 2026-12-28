using System;
using System.Text.Json;
using Terraria;

namespace TerrariaPlayerAgent.Common;

public sealed partial class MultiplayerTasks
{
    private WorldWork? worldWork;
    private object? lastWorldWork;

    private sealed class WorldWork(Goal goal, WorldWorkOrder order, Func<bool> authorized, Action<Goal, WorldWorkResult, object> publish)
    {
        private readonly ulong accepted = Main.GameUpdateCount;
        private ulong? started;
        internal Goal Goal => goal;
        internal WorldWorkOrder Order => order;
        internal Func<bool> Authorized => authorized;
        internal Action<Goal, WorldWorkResult, object> Publish => publish;
        internal void MarkStarted() => started ??= Main.GameUpdateCount;

        internal object Snapshot(SafetyPause pause, WorldWorkResult? result = null, object? evidence = null) => new
        {
            id = order.ChildId ?? goal.id, parentTaskId = order.ParentId, kind = order.Kind,
            source = goal.Assistance != null ? "assistance" : goal.hostSession.Length == 0 ? "player" : "agent",
            status = result?.Status ?? (pause.Active ? "paused" : started.HasValue ? "running" : "accepted"),
            reasonCode = result?.ReasonCode ?? pause.Reason, description = result?.Description ?? order.Activity,
            acceptedTick = accepted, startedTick = started, deadlineTick = order.Deadline,
            elapsedTicks = Main.GameUpdateCount - accepted,
            safeAfterTick = pause.Active && result == null ? (ulong?)pause.SafeAfter : null,
            committed = result?.Committed, evidence
        };
    }

    private bool AuthorizedWork(WorldWorkOrder order, Goal goal) =>
        ReferenceEquals(worldWork?.Order, order) && ReferenceEquals(activeGoal, goal) && Matches(goal) && HostValid(goal) &&
        ValidWorldWorker(order);

    private bool ValidWorldWorker(WorldWorkOrder order) => CanControlWorker(order.Actor) &&
        Probe.ControllerSlot is int slot and >= 0 && !Main.player[slot].dead;

    private void StartWorldWork(Goal goal, WorldWorkOrder order, Action<Goal, WorldWorkResult, object> publish,
        PendingModel? pending = null)
    {
        if (pending == null) StopGoal();
        else ActivateModelGoal(goal, pending.target);
        activeGoal = goal;
        AttachWorldWork(goal, order, publish);
    }

    private bool QueueCapture(string text, Player actor, string name, out string message)
    {
        message = "[TPA] 请明确指定要捕捉的生物。可说「捕捉兔子」。";
        if (actor.dead || name.Length == 0 || text.Contains('?') || text.Contains('？')) return false;
        if (CritterCapture.Choose(actor, name, out string failure) is not { } target)
        {
            message = $"[TPA] {failure}";
            return false;
        }
        if (Array.FindIndex(actor.inventory, 0, 50, CritterCapture.Net) < 0)
        {
            message = "[TPA] 背包没有可用的原生捕虫网。";
            return false;
        }
        var goal = CreateGoal(text, "");
        var capture = new CritterCapture(goal.id, actor, target);
        StartWorldWork(goal, capture, (finished, result, _) =>
        {
            if (!Probe.ControllerValid || finished.controllerToken != Probe.ControllerToken) return;
            string desc = CleanSentence(result.Description);
            Remember(desc);
            Probe.NotifyController($"[TPA] {desc}。");
        });
        Mod.Logger.Info($"[TPA-Capture] goal={goal.id}, npc={target.type}, slot={target.whoAmI}, item={target.catchItem}, distance={MathF.Sqrt(actor.DistanceSQ(target.Center)):F1}px");
        message = $"[TPA] 已接收捕捉目标 {target.FullName}。";
        return true;
    }

    internal CritterCapture? UsingCapture(Player player, Item item) =>
        worldWork is { Order: CritterCapture capture } work && !workPause.Active && survivalUse == null &&
        capture.Using(Demo, player, item) && work.Authorized() ? capture : null;

    internal void PrepareCapture(Player player) => UsingCapture(player, player.HeldItem)?.Prepare(Demo, player);

    private void AttachWorldWork(Goal goal, WorldWorkOrder order, Action<Goal, WorldWorkResult, object> publish,
        Func<bool>? ownsChild = null) =>
        worldWork = new(goal, order, () => AuthorizedWork(order, goal) && (ownsChild?.Invoke() ?? true), publish);

    private void AdvanceWorldWork()
    {
        if (worldWork is not { } work) return;
        WorldWorkResult? result;
        if (!work.Authorized())
            result = new("cancelled", "authorization_lost", "任务授权或角色已失效");
        else if (work.Order.Expired)
            result = new("failed", "deadline", work.Order.TimeoutReason);
        else if (workPause.Active || survivalUse != null || work.Goal.Plan?.GrowthPaused == true)
            return;
        else
        {
            work.MarkStarted();
            try { result = work.Order.AdvanceWork(Demo, work.Authorized); }
            catch (Exception exception)
            {
                Mod.Logger.Error($"[TPA-MP] {work.Order.Kind} {work.Goal.id}", exception);
                result = new("unknown", "execution_exception", "操作结果无法确认，请先核对目标及库存", null);
            }
        }
        if (result != null) FinishWorldWork(work, result);
    }

    private void FinishWorldWork(WorldWork work, WorldWorkResult result)
    {
        // Detach before publishing, so a repeated or stale completion cannot close a replacement.
        if (!ReferenceEquals(worldWork, work)) return;
        worldWork = null;
        result = work.Order.ConfirmOutcome(result);
        if (!workPause.Active && survivalUse == null && NativeCombat.IsAuthoritativeActor(work.Order.Actor))
            Demo.Stop();
        object evidence = result.Evidence ?? work.Order.Evidence(result);
        lastWorldWork = work.Snapshot(workPause, result, evidence);
        if (work.Order.ParentId == null)
        {
            FinishAssistance(work.Goal, result.Status, result.Description);
            ClearGoal();
        }
        else workPause = default;
        Mod.Logger.Info($"[TPA-MP] WorldWork {JsonSerializer.Serialize(lastWorldWork)}");
        work.Publish(work.Goal, result, evidence);
        if (result.Status == "succeeded")
        {
            AmbientEvent milestone = result.ReasonCode switch
            {
                "housing_valid" => AmbientEvent.HouseBuilt,
                "warehouse_sorted" => AmbientEvent.WarehouseSorted,
                _ => AmbientEvent.None
            };
            if (milestone != AmbientEvent.None)
                Terraria.ModLoader.ModContent.GetInstance<AmbientReactions>()?.TriggerMilestone(milestone);
        }
    }
}
