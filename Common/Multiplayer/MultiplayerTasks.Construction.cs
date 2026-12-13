using System;
using System.Linq;
using System.Text.Json;
using Microsoft.Xna.Framework;
using Terraria;

namespace TerrariaPlayerAgent.Common;

public sealed partial class MultiplayerTasks
{
    private ConstructionOrder? construction;
    private object? lastConstruction;
    private ulong constructionReadyAt;

    private bool QueueConstructionArea(string text, int sender, Player actor, out string message)
    {
        message = "[TPA] 请用施工魔杖框选区域，再说「在选区里放置工作台」。";
        if (text.Contains('?') || text.Contains('？') || !CanOrderChest(sender, actor) ||
            !ConstructionArea.TryParse(MultiplayerLocalGoals.Normalize(text), out var area, out string name)) return false;
        if (!Main.player[sender].inventory.Take(50).Any(item => item.ModItem is ConstructionWand && !item.IsAir)) return false;
        if (CraftingRequest.ResolveItem(name) is not [int itemType])
        { message = "[TPA] 请指定一件可以放置的家具。"; return false; }
        Item? item = actor.inventory.Take(50).FirstOrDefault(item => item.type == itemType &&
            WorldChest.Available(item) && WorldConstruction.Furniture(item.createTile));
        if (item == null) { message = $"[TPA] AI 背包里没有可放置的{name}。"; return false; }
        if (ConstructionArea.FindPlacement(actor, item, area) is not { } request)
        { message = "[TPA] 选区里没有合法位置，请检查家具占地、支撑、占用和 AI 的施工范围。"; return false; }
        return QueueConstruction(text, sender, actor, request, out message);
    }

    private bool QueueConstruction(string text, int sender, Player actor, ConstructionRequest request, out string message)
    {
        message = "[TPA] 施工需要存活的控制者和 AI。";
        if (actor.dead || Main.player[sender].dead || !CanControlWorker(actor)) return false;
        if (construction is { } current && current.Request == request && activeGoal is { } existing && Matches(existing))
        {
            message = $"[TPA {existing.id[..6]}] {current.Activity}。";
            return true;
        }

        Goal goal = CreateGoal(text, "");
        var order = ConstructionOrder.Prepare(goal.id, actor, request, constructionReadyAt, out string? failure);
        if (order == null)
        {
            message = $"[TPA] {failure ?? "目标无效"}。";
            return false;
        }
        StopGoal();
        activeGoal = goal;
        construction = order;
        lastConstruction = null;
        message = $"[TPA {goal.id[..6]}] 已接施工指令。{order.Activity}。";
        return true;
    }

    private void AdvanceConstruction()
    {
        if (construction is not { } task || activeGoal is not { } goal) return;
        if (workPausedAt.HasValue && !task.Expired) return;
        bool Authorized() => construction == task && Matches(goal) && CanControlWorker(task.Actor) &&
            Probe.ControllerSlot is int slot and >= 0 && !Main.player[slot].dead;
        WorldConstruction.Edit? result;
        try { result = task.Advance(Demo, Authorized); }
        catch (Exception exception)
        {
            Mod.Logger.Error($"[TPA-MP] Construction {goal.id}", exception);
            result = new("unknown", "原生施工发生异常，请核对目标和背包后再尝试");
        }
        if (construction != task) return;
        constructionReadyAt = task.NextEdit;
        if (result is { } terminal) EndConstruction(terminal);
    }

    private void EndConstruction(WorldConstruction.Edit result)
    {
        if (construction is not { } task || activeGoal is not { } goal) return;
        construction = null;
        ClearGoal();
        if (ReferenceEquals(Demo.Actor, task.Actor) && NativeCombat.IsAuthoritativeActor(task.Actor)) Demo.Stop();
        lastConstruction = task.Snapshot(result);
        Mod.Logger.Info($"[TPA-MP] Construction {JsonSerializer.Serialize(lastConstruction)}");
        if (!Probe.ControllerValid || goal.controllerToken != Probe.ControllerToken) return;
        Remember(result.Reason);
        Probe.NotifyController($"[TPA {goal.id[..6]}] {result.Reason}。");
    }

    internal void ObserveConstructionDrop(Item item, Point source) => construction?.ObserveDrop(item, source);
}
