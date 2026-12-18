using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace TerrariaPlayerAgent.Common;

public sealed partial class MultiplayerTasks
{
    private const int DropReferenceTicks = 1800;
    internal sealed record ObservedDrop(int Slot, Item Instance, int Type, ulong Expires);
    private sealed record PickupInvocation(Goal Goal, string Target, object? Result = null, long ReceiptUntil = 0);
    private PickupInvocation? modelPickup;

    private bool TryQueuePickupDelegation(string text, string normalized, Player actor, out string message)
    {
        message = "[TPA] 请指定一种可拾取物品，例如「让模型拾取木材」。";
        if (text.Contains('?') || text.Contains('？') ||
            CraftingRequest.ResolveItem(normalized["让模型拾取".Length..].Trim()) is not [int type])
            return false;
        if (actor.dead || !CanOrderChest(Probe.ControllerSlot, actor))
        {
            message = "[TPA] 拾取需要存活的控制者和 AI。";
            return false;
        }
        return TryModelHost(out string host, out message) &&
            SubmitModelGoal(CreateGoal(text, host) with { pickupItemType = type }, null, out message);
    }

    private object ObserveSkillDrops(Goal goal, Player actor)
    {
        var dropReferences = goal.DropReferences ??= new Dictionary<string, ObservedDrop>(StringComparer.Ordinal);
        dropReferences.Clear();
        ulong tick = Main.GameUpdateCount;
        ulong expires = tick + DropReferenceTicks;
        int? requestedType = goal.pickupItemType;
        int[] nearby = MultiplayerPickup.NearbySlots(actor).ToArray();
        return new
        {
            observedTick = tick, expiresTick = expires,
            hasAuthorizedDrop = requestedType.HasValue ? nearby.Any(slot => Main.item[slot].type == requestedType) : (bool?)null,
            requestedItemName = requestedType is int type ? Lang.GetItemNameValue(type) : null,
            items = nearby.Take(12).Select(slot =>
            {
                Item item = Main.item[slot];
                string reference = Guid.NewGuid().ToString("N");
                dropReferences.Add(reference, new(slot, item, item.type, expires));
                Vector2 delta = item.Center - actor.Center;
                return new
                {
                    target_id = reference, item.type, name = item.Name, quantity = item.stack, dx = delta.X, dy = delta.Y,
                    matchesAuthorization = goal.pickupItemType == item.type ||
                        goal.Plan is { Grant.kind: "wood" } plan && item.type == ItemID.Wood && InPlanRange(plan, item.Center),
                    spaceAvailable = actor.ItemSpace(item).CanTakeItemToPersonalInventory
                };
            }).ToArray()
        };
    }

    private string StartPickup(Goal goal, Player actor, int slot, PendingModel? pending = null)
    {
        var order = new MultiplayerPickup(goal.id, actor, slot);
        StartWorldWork(goal, order, PublishPickup, pending);
        Mod.Logger.Info($"[TPA-MP] Pickup {JsonSerializer.Serialize(order.Snapshot())}");
        return $"[TPA {goal.id[..6]}] 已接收拾取目标，地面槽位 {slot}。";
    }

    private object ExecutePickupSkill(SkillCall call)
    {
        string target = call.Arguments.GetProperty("target_id").GetString()!;
        if (modelPickup is { } existing && ReferenceEquals(existing.Goal, call.Goal))
            return existing.Target == target
                ? PickupReply(call.Request, existing)
                : SkillDenied(call.Request, "already_submitted", "本次委托已绑定一个掉落物。");
        if (call.Pending == null)
            return SkillDenied(call.Request, "authorization_lost", "拾取委托已失效。");
        if (call.Goal.DropReferences?.TryGetValue(target, out var observed) != true || observed == null ||
            Main.GameUpdateCount >= observed.Expires || !ReferenceEquals(Main.item[observed.Slot], observed.Instance) ||
            observed.Instance.type != observed.Type || !MultiplayerPickup.IsNearby(call.Actor, observed.Instance))
            return SkillDenied(call.Request, "stale_target", "掉落物引用已过期或对象已改变，请重新观察。");
        if (observed.Type != call.Goal.pickupItemType)
            return SkillDenied(call.Request, "not_authorized", "掉落物类型与玩家授权不匹配。");
        if (!call.Actor.ItemSpace(observed.Instance).CanTakeItemToPersonalInventory)
            return SkillDenied(call.Request, "inventory_full", "背包没有可用空间。");
        StartPickup(call.Goal, call.Actor, observed.Slot, call.Pending);
        call.Goal.DropReferences = null;
        modelPickup = new(call.Goal, target);
        Mod.Logger.Info($"[TPA-MP] Skill pickup_item accepted goal={call.Goal.id}, request={call.Request.id}");
        return PickupReply(call.Request, modelPickup);
    }

    private object? PickupResult(Goal goal) =>
        modelPickup is { } current && ReferenceEquals(current.Goal, goal) ? current.Result : null;

    private object PickupReply(Request request, PickupInvocation invocation) => new
    {
        request.id, ok = true, accepted = true, taskId = invocation.Goal.id,
        task = invocation.Result ?? worldWork?.Snapshot(workPause)
    };

    private bool PickupReceiptValid(PickupInvocation invocation) =>
        invocation.Result != null && ReceiptScopeValid(invocation.Goal, invocation.ReceiptUntil);

    private static bool RequestBindsGoal(Request request, Goal goal) =>
        request.goalId == goal.id && request.expectedStopRevision == goal.stopRevision &&
        request.worldSession == goal.worldSession && request.actorGeneration == goal.actorGeneration &&
        request.controllerToken == goal.controllerToken && request.hostSession == goal.hostSession;

    private object SkillTaskRequest(Request request, string command, JsonElement root)
    {
        if (!root.TryGetProperty("task_id", out var task) || task.ValueKind != JsonValueKind.String ||
            task.GetString() != request.goalId)
            return SkillDenied(request, "invalid_arguments", "任务号与当前目标不匹配。");
        bool active = OwnsModelGoal(request);
        if (modelPickup is { } invocation && RequestBindsGoal(request, invocation.Goal) &&
            (active || PickupReceiptValid(invocation)))
        {
            if (command == "skill-cancel" && active && worldWork is { Order: MultiplayerPickup } work &&
                ReferenceEquals(work.Goal, invocation.Goal))
            {
                FinishWorldWork(work, new("cancelled", "host_cancelled", "已停止本次拾取。"));
                return PickupReply(request, modelPickup!);
            }
            return PickupReply(request, invocation);
        }
        if (active && activeGoal is { } goal)
        {
            if (goal.woodAmount.HasValue)
            {
                if (command == "skill-cancel" && woodCollection != null)
                    EndWoodCollection("cancelled", "模型宿主结束木材任务");
                if (WoodResult(goal, null) is { } wood)
                    return new { request.id, ok = true, accepted = true, taskId = goal.id, task = wood };
            }
            if (command == "skill-status" && goal.RecipeRequest != null && committedCraft != null)
                return new { request.id, ok = true, accepted = true, taskId = goal.id, task = committedCraft };
            if (goal.RecipeRequest != null && worldWork is { Order: RecipeCraftOrder recipe } crafting &&
                ReferenceEquals(crafting.Goal, goal))
            {
                if (command == "skill-cancel")
                {
                    FinishWorldWork(crafting, new("cancelled", "host_cancelled", "已停止本次制作。"));
                    return new { request.id, ok = true, accepted = true, taskId = goal.id, task = craftReceipt!.Evidence };
                }
                return new { request.id, ok = true, accepted = true, taskId = goal.id, task = recipe.Pending };
            }
        }
        if (command == "skill-status")
        {
            if (woodReceipt is { } wood && RequestBindsGoal(request, wood.Goal) && ReceiptScopeValid(wood.Goal, wood.Until))
                return new { request.id, ok = true, accepted = true, taskId = wood.Goal.id, task = wood.Evidence };
            if (craftReceipt is { } craft && RequestBindsGoal(request, craft.Goal) && ReceiptScopeValid(craft.Goal, craft.Until))
                return new { request.id, ok = true, accepted = true, taskId = craft.Goal.id, task = craft.Evidence };
        }
        return SkillDenied(request, "result_unavailable", "此目标没有可确认的技能执行记录。");
    }
}
