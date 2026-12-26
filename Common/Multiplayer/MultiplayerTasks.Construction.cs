using System;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;

namespace TerrariaPlayerAgent.Common;

public sealed partial class MultiplayerTasks
{
    private ConstructionBatch? building => worldWork?.Order as ConstructionBatch;
    private ConstructionOrder? construction => worldWork?.Order as ConstructionOrder ?? building?.Current;
    private WiringAndLiquidOrder? wiringOrLiquid => worldWork?.Order as WiringAndLiquidOrder;
    private EngineeringOrder? engineering => worldWork?.Order as EngineeringOrder;

    private bool QueueBuilding(string text, string normalized, int sender, Player actor, out string message)
    {
        message = "[TPA] 批量施工 X Y 宽 高 建木屋，可追加「，允许制作」「，取料 材料箱」或「，魔法存储取料」。";
        if (!CanOrderChest(sender, actor) || text.Contains('?') || text.Contains('？') ||
            !ConstructionArea.TryParse(normalized, out Rectangle area, out string task)) return false;
        if (building != null && activeGoal is { } current && current.text == text && Matches(current))
        { message = $"[TPA] {building.Activity}。"; return true; }
        string[] clauses = task.Split(['，', ','], StringSplitOptions.TrimEntries);
        WorldChest[] boxes = [];
        MagicNetwork? network = null;
        bool craft = false;
        foreach (string clause in clauses.Skip(1))
        {
            if (clause == "允许制作") { craft = true; continue; }
            if (network != null || boxes.Length > 0) return false;
            if (clause == "魔法存储取料")
            {
                if (!MagicNetwork.Select(actor, Main.player[sender], null, true, out network, out message) ||
                    network?.Crafting != true) return false;
            }
            else if (clause.StartsWith("取料 ") && clause.Length > 3)
            {
                boxes = WorldChest.Nearby(actor).Where(b => b.Name == clause[3..].Trim()).ToArray();
                if (boxes.Length != 1 || boxes[0].Busy || boxes[0].Locked)
                { message = "[TPA] 请指定唯一可用的附近材料箱。"; return false; }
            }
            else return false;
        }
        Goal goal = CreateGoal(text, "");
        var order = ConstructionBatch.Plan(goal.id, actor, area, clauses[0],
            construction?.NextEdit ?? building?.NextEdit ?? constructionReadyAt, boxes, network, craft, out string failure);
        if (order == null) { message = "[TPA] " + failure; return false; }
        StartWorldWork(goal, order, (finished, result, evidence) =>
        {
            constructionReadyAt = order.Current?.NextEdit ?? order.NextEdit;
            lastConstruction = evidence;
            if (!Probe.ControllerValid || finished.controllerToken != Probe.ControllerToken) return;
            Remember(result.Description);
            Probe.NotifyController($"[TPA] {result.Description}");
        });
        lastConstruction = null;
        message = $"[TPA] 已接{order.Activity}。预计材料 {order.Estimate}。" +
            (craft ? "本单允许按原生配方制作缺少的材料。" : "本单只使用已有成品。");
        return true;
    }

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
        if (building == null && construction is { } current && current.Request == request && activeGoal is { } existing && Matches(existing))
        {
            message = $"[TPA {existing.id[..6]}] {current.Activity}。";
            return true;
        }

        Goal goal = CreateGoal(text, "");
        ulong nextEdit = construction?.NextEdit ?? building?.NextEdit ?? constructionReadyAt;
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

    internal bool? QueueWiringAndLiquid(string text, string normalized, int sender, Player actor,
        IntentSelection selection, out string message)
    {
        message = "";
        WiringRequest? wireReq = WiringPolicy.TryParseWiring(text, normalized);
        if (wireReq != null)
        {
            if (wireReq.Action == WiringAction.Query)
            {
                message = NativeWiring.DescribeStatus(actor);
                return true;
            }
            if (!CanOrderChest(sender, actor))
            {
                message = "[TPA] 电路与机关操作需要存活的控制者和 AI。";
                return false;
            }
            IntentSelection validated = ValidateIntentSelection(sender, selection);
            // In offline/server tests or direct structured coordinates, keep explicit coords even without wand.
            if (selection.Mark != null || selection.Area != null || selection.Waypoints != null)
                validated = selection;
            bool allowCombat = Demo.Role.AllowCombat && !HoldFire;
            Goal goal = CreateGoal(text, "");
            var order = WiringAndLiquidOrder.PrepareWiring(goal.id, actor, wireReq, validated, allowCombat, out string fail);
            if (order == null) { message = "[TPA] " + fail; return false; }
            StartWorldWork(goal, order, (finished, result, evidence) =>
            {
                lastConstruction = evidence;
                if (!Probe.ControllerValid || finished.controllerToken != Probe.ControllerToken) return;
                Remember(result.Description);
                Probe.NotifyController($"[TPA] {result.Description}");
            });
            lastConstruction = null;
            message = $"[TPA] 已接电路/机关任务：{order.Activity}。";
            return true;
        }

        LiquidRequest? liqReq = WiringPolicy.TryParseLiquid(text, normalized);
        if (liqReq != null)
        {
            if (liqReq.Action == LiquidAction.Query)
            {
                message = NativeLiquid.DescribeStatus(actor);
                return true;
            }
            if (!CanOrderChest(sender, actor))
            {
                message = "[TPA] 液体操作需要存活的控制者和 AI。";
                return false;
            }
            IntentSelection validated = (selection.Mark != null || selection.Area != null || selection.Waypoints != null)
                ? selection : ValidateIntentSelection(sender, selection);
            bool allowCombat = Demo.Role.AllowCombat && !HoldFire;
            Goal goal = CreateGoal(text, "");
            var order = WiringAndLiquidOrder.PrepareLiquid(goal.id, actor, liqReq, validated, allowCombat, out string fail);
            if (order == null) { message = "[TPA] " + fail; return false; }
            StartWorldWork(goal, order, (finished, result, evidence) =>
            {
                lastConstruction = evidence;
                if (!Probe.ControllerValid || finished.controllerToken != Probe.ControllerToken) return;
                Remember(result.Description);
                Probe.NotifyController($"[TPA] {result.Description}");
            });
            lastConstruction = null;
            message = $"[TPA] 已接液体作业：{order.Activity}。";
            return true;
        }
        return null;
    }

    internal bool? QueueEngineering(string text, string normalized, int sender, Player actor,
        IntentSelection selection, out string message)
    {
        message = "";
        EngineeringSpec? spec = EngineeringPolicy.TryParse(text, normalized);
        if (spec == null) return null;
        if (!CanOrderChest(sender, actor))
        {
            message = "[TPA] 工程施工需要存活的控制者和 AI。";
            return false;
        }
        WorldChest[] boxes = [];
        MagicNetwork? network = null;
        if (spec.UseMagicStorage)
        {
            if (!MagicNetwork.Select(actor, Main.player[sender], null, true, out network, out message) || network?.Crafting != true)
                return false;
        }
        else if (spec.SourceChestName.Length > 0)
        {
            boxes = WorldChest.Nearby(actor).Where(b => b.Name == spec.SourceChestName).ToArray();
            if (boxes.Length != 1 || boxes[0].Busy || boxes[0].Locked)
            { message = "[TPA] 请指定唯一可用的附近材料箱。"; return false; }
        }
        IntentSelection validated = (selection.Mark != null || selection.Area != null || selection.Waypoints != null)
            ? selection : ValidateIntentSelection(sender, selection);
        Goal goal = CreateGoal(text, "");
        var order = EngineeringOrder.Prepare(goal.id, Probe.ControllerToken ?? "", actor, spec, validated, boxes, network, out string fail);
        if (order == null) { message = "[TPA] " + fail; return false; }
        StartWorldWork(goal, order, (finished, result, evidence) =>
        {
            lastConstruction = evidence;
            if (!Probe.ControllerValid || finished.controllerToken != Probe.ControllerToken) return;
            Remember(result.Description);
            Probe.NotifyController($"[TPA] {result.Description}");
        });
        lastConstruction = null;
        message = $"[TPA] 已接工程施工任务：{order.Activity}。";
        return true;
    }
}
