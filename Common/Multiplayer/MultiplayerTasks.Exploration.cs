using System;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace TerrariaPlayerAgent.Common;

public sealed partial class MultiplayerTasks
{
    private static readonly Regex SurveyCommand = new(
        @"^(?:请(?:你)?)?(?:帮我)?(?<goal>探索(?:附近未探索区域|附近|地下|洞穴)?|调查附近地下资源|(?:寻找|找)(?:地下)?洞穴入口|(?:寻找|找)(?:钓鱼点|水域)|(?:寻找|找)(?<ore>[^，,；;？?]*?矿(?:石)?)(?<craft>并制作(?:一套)?铁甲)?)(?:\s*(?<amount>\d+)(?<unit>格|秒)(?:后返回)?)?$");
    private const string SurveyHelp = "[TPA] 可说「找铁矿，范围24格，限时60秒，最多挖3块」。范围 8–160 格，时间 15–180 秒，组合制作限 40 格和 120 秒，默认只标记并返回起点。";

    private static SurfaceMining? NamedOre(string name, Player actor)
    {
        int[] ids = CraftingRequest.ResolveItem(name);
        if (ids.Length == 0 && name.EndsWith("矿", StringComparison.Ordinal)) ids = CraftingRequest.ResolveItem(name + "石");
        if (ids is not [int type]) return null;
        var area = SurfaceMining.Parse($"挖1块#{type}", actor.Bottom.ToTileCoordinates());
        return area is { TileType: > 0 } && area.TileType < TileID.Sets.Ore.Length && TileID.Sets.Ore[area.TileType] ? area : null;
    }

    private static int IronDeficit(Player actor, CraftPlan.Target[] targets)
    {
        int Cost(int output, int input) => Main.recipe.Take(Recipe.numRecipes)
            .Where(r => r != null && !r.Disabled && r.createItem.type == output && r.createItem.stack == 1 &&
                r.requiredItem.Count == 1 && r.requiredItem[0].type == input)
            .Select(r => r.requiredItem[0].stack).DefaultIfEmpty(-1).Min();
        int bars = 0;
        foreach (var t in targets)
        {
            if (CraftBatchOrder.Stock(actor, t.Type, false) > 0) continue;
            int cost = Cost(t.Type, ItemID.IronBar);
            if (cost <= 0) return -1;
            bars += cost;
        }
        int smelt = Cost(ItemID.IronBar, ItemID.IronOre);
        return smelt <= 0 ? -1 : Math.Max(0, (bars - CraftBatchOrder.Stock(actor, ItemID.IronBar, false)) * smelt -
            CraftBatchOrder.Stock(actor, ItemID.IronOre, false));
    }

    private bool? QueueExploration(string text, string normalized, int sender, Player actor, out string reply)
    {
        reply = SurveyHelp;
        if (normalized == "探索记忆") { reply = FacilityMemory.Current.Exploration.Describe(); return true; }
        string[] parts = normalized.Split(['，', ','], StringSplitOptions.TrimEntries);
        Match match = SurveyCommand.Match(parts[0]);
        if (!match.Success || NpcBuyPattern.IsMatch(normalized)) return null;
        if (!CanOrderChest(sender, actor))
        {
            reply = "[TPA] 控制者和队友都需要存活且可接单，未开始探索。";
            return false;
        }
        if (MultiplayerLocalGoals.BlocksWrite(text, normalized)) return false;
        if (ActivePlan?.Survey != null && activeGoal?.text == text) { reply = "[TPA] " + Activity; return true; }
        string goal = match.Groups["goal"].Value;
        int radius = 0, seconds = 0, take = 0, open = 0;
        bool recall = false;
        if (match.Groups["amount"].Success)
        {
            if (!int.TryParse(match.Groups["amount"].Value, out int value) || value == 0) return false;
            if (match.Groups["unit"].Value == "格") radius = value; else seconds = value;
        }
        foreach (string clause in parts.Skip(1))
        {
            if (clause == "允许回城" && !recall) { recall = true; continue; }
            var field = Regex.Match(clause, @"^(范围|限时|最多挖|允许开路)([0-9]+)(格|秒|块)$");
            if (!field.Success || !int.TryParse(field.Groups[2].Value, out int n) || n == 0) return false;
            switch (field.Groups[1].Value + field.Groups[3].Value)
            {
                case "范围格" when radius == 0: radius = n; break;
                case "限时秒" when seconds == 0: seconds = n; break;
                case "最多挖块" when take == 0: take = n; break;
                case "允许开路块" when open == 0: open = n; break;
                default: return false;
            }
        }
        if (radius == 0) radius = 24;
        if (seconds == 0) seconds = 60;
        if (radius is < 8 or > ExplorationOrder.MaxRadius || seconds is < 15 or > 180 ||
            match.Groups["craft"].Success && (radius > 40 || seconds > 120) || take > WoodCollectionPolicy.MaxQuantity ||
            open > SurfaceMining.MaxOpening) return false;
        string name = match.Groups["ore"].Value;
        SurfaceMining? ore = name.Length == 0 ? null : NamedOre(name, actor);
        if (name.Length > 0 && ore == null)
        {
            if (name != "矿" && name != "矿石") { reply = "[TPA] 未识别矿种，请指定完整矿物名。"; return false; }
            var pending = LocalIntentGoal(text, default, actor, null);
            var intent = pending.Intent!;
            intent.LocalSurvey = normalized;
            intent.Question = "要找哪种矿？请回复「铁矿石」或「改成铜矿石」，未指定采矿数量只标记。";
            intent.WaitingForAnswer = true;
            SubmitModelGoal(pending, null, out _);
            reply = "[TPA] " + intent.Question;
            return true;
        }
        if (ore == null && take > 0) return false;
        int deficit = 0;
        CraftPlan.Target[]? products = null;
        if (match.Groups["craft"].Success)
        {
            if (ore?.ItemType != ItemID.IronOre) return false;
            products = [new(ItemID.IronHelmet, 1), new(ItemID.IronChainmail, 1), new(ItemID.IronGreaves, 1)];
            int need = IronDeficit(actor, products);
            if (need < 0) { reply = "[TPA] 无法核对当前铁甲或冶炼配方。"; return false; }
            deficit = need;
            take = Math.Min(need, take == 0 ? WoodCollectionPolicy.MaxQuantity : take);
        }
        string purpose = ore != null ? $"寻找{name}" : goal.Contains("入口") ? "洞穴" :
            goal.Contains("钓鱼") || goal.Contains("水域") ? "水域" : goal.Contains("调查") ? "调查" : "探索";
        var request = new ExplorationRequest(purpose, radius, seconds, ore, take, open, recall, products);
        (bool, string) Start()
        {
            if ((take > 0 || open > 0) && WoodCollection.PickaxeSlot(actor) < 0)
                return (false, "[TPA] 缺少可用的原生镐，未启动采矿或开路。");
            return (true, StartExploration(text, actor, request));
        }
        if (open > 0 || recall || products != null)
        {
            string impact = $"{purpose}，起点横纵各 {radius} 格，{seconds} 秒内尝试返回，最多采矿 {take} 格" +
                (open > 0 ? $"，可破坏最多 {open} 格可见天然泥土开路" : "") +
                (recall ? "，返程受阻允许用一次回城物品，可能消耗一瓶回忆药水" : "") +
                (products != null ? $"，按当前配方缺 {deficit} 块铁矿，返回后用背包材料冶炼并补齐铁甲三件" : "") +
                (deficit > take ? "。本单采矿上限不足以补齐缺口，仍需另行备料" : "");
            reply = PrepareDirectOffer(sender, actor, text, default, impact, Start);
            return true;
        }
        if (SafetyOwnsInputs) { reply = "[TPA] 正在避险或使用物品，请稍后下令。"; return false; }
        (bool ok, reply) = Start();
        return ok;
    }

    private string StartExploration(string text, Player actor, ExplorationRequest request, AssistPermit? permit = null, GrowthUpgrade? growth = null)
    {
        var plan = new PlanRun(new("explore", request.Ore?.ItemType ?? 0, request.Take, 0), actor.Center)
        {
            Growth = growth,
            Survey = request,
            Supplies = request.Products == null ? null : new(request.Products, [], null, null, growth != null, false, false, null)
        };
        Goal goal = CreateGoal(text, "") with { Plan = plan, Deadline = plan.DeadlineMs, Assistance = permit };
        PlanStep explore = new("explore", request.Take);
        plan.Install(Guid.NewGuid().ToString("N"), "", request.Products == null ? [explore] :
            [explore, new("prepare_batch", request.Products.Length)]);
        StopGoal();
        activeGoal = goal;
        return $"[TPA] 已接{request.Purpose}，起点横纵各 {request.Radius} 格，限 {request.Seconds} 秒，" +
            (request.Take > 0 ? $"最多采矿 {request.Take} 格" : "不采矿") + "，预留返程时间。";
    }

    private void StartSurveyStep(Goal goal, PlanRun plan, ExplorationRequest request, Player actor)
    {
        string task = plan.BeginStep();
        if (request.Products != null)
        {
            int need = plan.Growth is { } growth
                ? GrowthUpgrade.Choose(actor, false, true, false, out _, growth.Type)?.Ore ?? -1
                : IronDeficit(actor, request.Products);
            if (plan.Growth != null && need > request.Take)
            {
                CompletePlanStep(goal, plan, task, new("failed", "budget_changed", "铁矿缺口已超过原授权，未扩大采集"));
                return;
            }
            if (need <= 0)
            {
                CompletePlanStep(goal, plan, task, need == 0 ? new("succeeded", "already_supplied", "库存够用，跳过找矿") :
                    new("failed", "recipe_changed", "配方已变化"));
                return;
            }
            request = request with { Take = Math.Min(request.Take, need) };
            if (request.Take == 0) { CompletePlanStep(goal, plan, task, new("failed", "no_budget", "库存已变化，未授权采矿")); return; }
        }
        bool Owns() => OwnsPlan(goal, plan) && plan.TaskId == task;
        ExplorationOrder? order = null;
        ulong accepted = plan.DeadlineTick - PlanLifetimeTicks;
        Vector2 home = plan.Origin + new Vector2(0, actor.height / 2f);
        order = new(actor, request, home, accepted, (area, until) =>
        {
            if (!Owns() || woodCollection != null) throw new InvalidOperationException("采集授权已变化");
            BeginCollection(goal, actor, 1, area, parentDeadline: Math.Min(plan.DeadlineTick, until),
                harvestOrigin: plan.Origin, deliver: result =>
                {
                    if (plan.TaskId == task) order!.RecordHarvest(result);
                });
        });
        order.BindChild(task, goal.id, Math.Min(plan.DeadlineTick, accepted + (ulong)request.Seconds * 60));
        AttachWorldWork(goal, order, (_, result, evidence) =>
        {
            bool recall = request.Recall && result.ReasonCode == "return_blocked" && Owns();
            CompletePlanStep(goal, plan, task, result with { Evidence = evidence });
            if (result.Status == "succeeded" && request.Products == null && ReferenceEquals(activeGoal, goal))
                EndActivePlan("succeeded", result.ReasonCode, result.Description);
            if (recall && activeGoal == null && FindSafeRecallItem(actor) is int type && type > ItemID.None)
            {
                int slot = Array.FindIndex(actor.inventory, 0, WorldChest.InventorySlots, i => i.type == type && WorldChest.Available(i));
                if (slot >= 0 && NativeSurvival.CannotUse(actor, actor.inventory[slot], true) == null)
                    StartSurvival(actor, slot, true);
            }
        }, Owns);
    }
}
