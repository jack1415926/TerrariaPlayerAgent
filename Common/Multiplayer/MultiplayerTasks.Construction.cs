using System;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;

namespace TerrariaPlayerAgent.Common;

public sealed partial class MultiplayerTasks
{
    private ConstructionOrder? construction => worldWork?.Order as ConstructionOrder;
    internal (int Remaining, int Duration) ConstructionAnimation =>
        construction?.DisplayAnimation ?? warehouse?.Animation ?? autonomous?.ConstructionAnimation ?? default;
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
        ulong nextEdit = construction?.NextEdit ?? constructionReadyAt;
        var order = ConstructionOrder.Prepare(goal.id, actor, request, nextEdit, out string? failure);
        if (order == null)
        {
            message = $"[TPA] {failure ?? "目标无效"}。";
            return false;
        }
        StartWorldWork(goal, order, (finished, result, evidence) => PublishConstruction(order, finished, result, evidence));
        lastConstruction = null;
        message = $"[TPA {goal.id[..6]}] 已接施工指令。{order.Activity}。";
        return true;
    }

    private void PublishConstruction(ConstructionOrder order, Goal goal, WorldWorkResult result, object evidence)
    {
        constructionReadyAt = order.NextEdit;
        lastConstruction = evidence;
        if (!Probe.ControllerValid || goal.controllerToken != Probe.ControllerToken) return;
        Remember(result.Description);
        Probe.NotifyController($"[TPA {goal.id[..6]}] {result.Description}。");
    }

    internal void ObserveConstructionDrop(Item item, Point source) => construction?.ObserveDrop(item, source);
}
