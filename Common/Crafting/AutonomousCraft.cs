using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace TerrariaPlayerAgent.Common;

internal sealed class AutonomousCraft(string id, Player actor, int type, int count, bool equip, Point? deploy, bool replenish = false, bool allowHarvest = true,
    IReadOnlySet<int>? protectedSlots = null, IReadOnlyList<CraftPlan.Target>? subsequent = null, bool preparedOnly = false,
    MagicNetwork? network = null, bool preparation = false, bool includeAmmo = true)
{
    private readonly ulong deadline = Main.GameUpdateCount + 12600;
    private readonly Vector2 origin = actor.Center;
    private readonly List<object> committed = new();
    private readonly Dictionary<(Point Tile, int Type), string> failedVisits = new();
    private readonly HashSet<Point> surveyed = new();
    private readonly HashSet<Recipe> unreachable = new();
    private readonly HashSet<Point> blockedStations = new();
    private CraftingStationApproach? stationApproach;
    private CraftPlan.Step? step;
    private ChestOrder? chest;
    private SharedChest? grant;
    private ConstructionOrder? placement;
    private int decisions;
    private bool refresh, gathering, gatherFailed, deployed, equipped;
    private Item? output;
    private int outputPrefix, outputSlot;
    private RegisteredRecipes.CraftResult? final;
    private EquipmentCheck? worn;
    private WoodCollection.Result? latestHarvest;

    internal Player Actor => actor;
    internal RegisteredRecipes.CraftResult? Product => final;
    internal SharedChest? LastTake { get; private set; }
    internal RegisteredRecipes.CraftResult? LastCraft { get; private set; }
    internal bool CraftedRequestedItem { get; private set; }
    internal (int Remaining, int Duration) ConstructionAnimation => placement?.DisplayAnimation ?? default;
    internal ulong Deadline => deadline;
    internal bool Expired => Main.GameUpdateCount >= deadline;
    internal bool HasProgress => committed.Count != 0;
    private string StepLabel() => step?.Action switch
    {
        CraftPlan.Kind.Take => "取料",
        CraftPlan.Kind.Wood => "采集木材",
        CraftPlan.Kind.Craft => "制作",
        CraftPlan.Kind.DeployBench => "放置工作台",
        _ => "规划"
    };
    internal string Activity => $"{(replenish ? "整备补给" : "自主制作")} {Lang.GetItemNameValue(type)}×{count} · " +
        (gathering ? "采集木材" : refresh ? "复查共享箱" : StepLabel());

    internal void RecordHarvest(WoodCollection.Result result)
    {
        latestHarvest = result;
        gathering = false;
        gatherFailed |= result.status != "succeeded";
        if (result.acquired > 0) committed.Add(new { action = "gather", taskId = result.id, count = result.acquired, result.reason });
        step = null;
    }

    internal void Pause()
    {
        stationApproach?.Clear();
        network?.Reset();
        chest?.ResetRoute();
        placement?.ResetRoute();
        equipped = false;
    }

    internal void Resume(ulong pausedTicks)
    {
        chest?.ExtendDeadline(pausedTicks);
        placement?.ExtendDeadline(pausedTicks);
    }

    internal void ObserveEquipment(Player player)
    {
        if (worn is { Reply: null } check && ReferenceEquals(player, actor)) check.Observe();
    }

    internal (string Status, string Reason)? Advance(DemoPlayerSystem demo, Func<bool> owns, SharedChest[] grants,
        Action<int> gather)
    {
        LastTake = null;
        LastCraft = null;
        if (!owns()) return ("cancelled", "自主制作授权已失效");
        if (Expired) return ("failed", "达到自主制作总时限");
        if (final != null || preparation && output != null)
        {
            if (!equip) return ("succeeded", final!.message);
            if (actor.itemAnimation > 0 || actor.itemTime > 0) return null;
            if (worn is { } check)
                return check.Reply == null ? null : (check.Confirmed ? "succeeded" : "partial", check.Reply);
            if (equipped)
                return actor.selectedItem == outputSlot && ReferenceEquals(actor.HeldItem, output) &&
                    actor.HeldItem.type == type && actor.HeldItem.stack == 1 && actor.HeldItem.prefix == outputPrefix
                    ? ("succeeded", $"已装备 {actor.HeldItem.AffixName()}") : ("partial", "未确认实际装备");
            outputSlot = Array.IndexOf(actor.inventory, output, 0, WorldChest.InventorySlots);
            if (outputSlot < 0 || preparation && !WorldChest.Available(output!) || output!.type != type || output.stack != 1 || output.prefix != outputPrefix)
                return ("partial", "未找到可用的原成品实例");
            if (SurvivalEquipment.Wearable(output))
            {
                int target = SurvivalEquipment.Destination(actor, output);
                if (target < 0 || !SurvivalEquipment.TryWear(actor, outputSlot, target, output))
                    return ("partial", "缺少可用装备槽");
                worn = new(actor, target, output);
                return null;
            }
            if (!demo.SelectItem(outputSlot)) return ("partial", "未能选中成品");
            equipped = true;
            return null;
        }
        if (gathering) return null;
        if (chest is { } visit)
        {
            var access = grant!;
            var result = visit.Advance(demo, () => ReferenceEquals(chest, visit) && owns() && access.Active &&
                (refresh ? access.Remaining > 0 : access.Allows(step!.Type, step.Count)));
            if (result == null) return null;
            if (!refresh && result.Value.Success)
            {
                access.Spend(step!.Count);
                LastTake = access;
                committed.Add(new { action = "take", taskId = visit.ChildId, item = step.Type, count = step.Count,
                    x = step.Target.X, y = step.Target.Y });
            }
            else if (!result.Value.Success && (refresh || !result.Value.Reason.Contains("数量不足")))
                failedVisits[(access.Target.Tile, access.Type)] = result.Value.Reason;
            surveyed.Add(access.Target.Tile);
            chest = null;
            grant = null;
            refresh = false;
            step = null;
            return null;
        }
        if (placement is { } edit)
        {
            var result = edit.Advance(demo, () => ReferenceEquals(placement, edit) && owns());
            if (result == null) return null;
            if (result.Value.Changed) committed.Add(new { action = "deploy", taskId = edit.ChildId, result.Value.Status, result.Value.Used });
            if (result.Value.Status != "succeeded") return ("failed", result.Value.Reason);
            deployed = true;
            placement = null;
            step = null;
            return null;
        }

        if (network != null)
        {
            if (network.Approach(demo) is not { } arrival) return null;
            if (!arrival.Success) return ("failed", arrival.Reason);
        }
        var memory = FacilityMemory.Current;
        if (step == null)
        {
            int reserve = replenish && includeAmmo && new Item(type).ammo > 0 ? actor.inventory.Skip(54).Take(4)
                .Where(item => item.type == type && WorldChest.Available(item)).Sum(item => item.stack) : 0;
            if (replenish)
            {
                int total = reserve + actor.inventory.Take(50).Where(item =>
                    item.type == type && WorldChest.Available(item)).Sum(item => item.stack);
                if (total >= count && preparation && equip)
                {
                    output = actor.inventory.Take(WorldChest.InventorySlots).First(i => i.type == type && WorldChest.Available(i));
                    outputPrefix = output.prefix;
                    return null;
                }
                if (total >= count) return ("succeeded", $"已有 {total} 个可用 {Lang.GetItemNameValue(type)}，达到整备目标 {count}");
            }
            if (++decisions > 128) return ("failed", "达到执行重规划上限");
            memory.Survey(actor);
            bool adjacency = RegisteredRecipes.RefreshStations(actor);
            var networkTiles = network?.Stations();
            bool HasStation(int station) => networkTiles?.Contains(station) ?? (Adjacent(station, adjacency) || Stations(station).Any());
            var nearbyGrants = grants.Where(g => g.Active && g.Remaining > 0 && WithinFacilityRange(g.Target.Tile) &&
                !failedVisits.ContainsKey((g.Target.Tile, g.Type))).OrderBy(g => Vector2.DistanceSquared(actor.Center, g.Target.Tile.ToWorldCoordinates())).ToArray();
            var known = memory.Known.ToDictionary(e => e.Tile);
            var offers = nearbyGrants.Select(g => new CraftPlan.Offer(g.Target.Tile, g.Type, Math.Min(g.Remaining,
                known.GetValueOrDefault(g.Target.Tile)?.Stock?.Where(s => s.Type == g.Type && !s.Protected).Sum(s => s.Count) ?? 0)))
                .Where(o => o.Count > 0).ToArray();
            Point? bench = !deployed && deploy is Point candidate && WorldConstruction.CanPlanBench(actor, candidate)
                ? candidate : null;
            var plan = CraftPlan.Build(actor, type, count - reserve, offers, HasStation,
                allowHarvest && !gatherFailed && WoodCollection.AxeSlot(actor) >= 0, bench, out string gap, out var needed, replenish, protectedSlots, subsequent, adjacency,
                preparedOnly, unreachable, network, preparation);
            var uncheckedBox = nearbyGrants.FirstOrDefault(g => !surveyed.Contains(g.Target.Tile) &&
                (plan == null || plan.Any(s => s.Action == CraftPlan.Kind.Wood) ? needed.Contains(g.Type) :
                    plan.Any(s => s.Action == CraftPlan.Kind.Take && s.Type == g.Type && s.Target == g.Target.Tile)));
            if (uncheckedBox != null)
            {
                grant = uncheckedBox;
                refresh = true;
                chest = new ChestOrder(actor, grant.Target, "view", grant.Type, 0, 0);
                chest.BindChild(Guid.NewGuid().ToString("N"), id, deadline);
                return null;
            }
            if (plan == null)
            {
                if (deploy != null && !deployed && bench == null && gap.Contains("工作台"))
                    gap += "，授权格目前无法安放工作台";
                var failedVisit = failedVisits.FirstOrDefault(entry => needed.Contains(entry.Key.Type));
                if (failedVisit.Value != null)
                    gap += $"。共享箱 ({failedVisit.Key.Tile.X}, {failedVisit.Key.Tile.Y}) 未完成交互，{failedVisit.Value}";
                return ("failed", gap);
            }
            step = plan[0];
            switch (step.Action)
            {
                case CraftPlan.Kind.Take:
                    grant = nearbyGrants.Single(g => g.Target.Tile == step.Target && g.Type == step.Type);
                    chest = new ChestOrder(actor, grant.Target, "take", step.Type, step.Count, 0) { ReservedInventory = protectedSlots };
                    chest.BindChild(Guid.NewGuid().ToString("N"), id, deadline);
                    return null;
                case CraftPlan.Kind.Wood:
                    gathering = true;
                    gather(step.Count);
                    return null;
                case CraftPlan.Kind.DeployBench:
                    string childId = Guid.NewGuid().ToString("N");
                    placement = ConstructionOrder.Prepare(childId, actor,
                        new ConstructionRequest(ConstructionAction.PlaceTile, step.Target, ItemID.WorkBench), 0, out string? failure);
                    placement?.BindChild(childId, id, deadline);
                    return placement == null ? ("failed", failure ?? "工作台部署位置不可用") : null;
            }
        }

        Recipe recipe = step.Recipe!;
        if (recipe.Disabled || RegisteredRecipes.UnsupportedReason(recipe) != null)
        {
            ResetStep(demo);
            return null;
        }
        bool checkedTiles = recipe.requiredTile.Count > 0 && RegisteredRecipes.RefreshStations(actor);
        if (network == null && recipe.requiredTile.Any(t => !Adjacent(t, checkedTiles)))
        {
            stationApproach ??= new(actor, blockedStations);
            var stations = recipe.requiredTile.SelectMany(Stations).DistinctBy(e => e.Tile).ToArray();
            if (stationApproach.Advance(demo, stations)) return null;
            if (recipe.requiredTile.Count > 1) unreachable.Add(recipe);
            else foreach (var candidate in stations) blockedStations.Add(candidate.Tile);
            ResetStep(demo);
            return null;
        }
        if (actor.itemAnimation > 0 || actor.itemTime > 0 || demo.AttackInputActive) return null;
        var craft = RegisteredRecipes.TryCraft(actor, demo, step.Type, step.Count, owns, demo.Stop,
            new RegisteredRecipes.EquipmentPlan(recipe, null, step.Allocation, protectedSlots, network));
        if (craft.output == null)
        {
            if (craft.code == "preparation_failed") return ("unknown", craft.message);
            if (craft.code is not ("missing_material" or "missing_station" or "precommit_changed"))
                return ("failed", craft.message);
            ResetStep(demo);
            return null;
        }
        LastCraft = craft;
        CraftedRequestedItem |= craft.output.itemType == type;
        committed.Add(new { action = "craft", craft.output, craft.consumed });
        if (step.Final)
        {
            final = craft;
            output = actor.inventory[craft.output.inventorySlot];
            outputPrefix = output.prefix;
        }
        ResetStep(demo);
        return null;
    }

    private bool Adjacent(int station, bool checkedStations) =>
        checkedStations && station >= 0 && station < actor.adjTile.Length && actor.adjTile[station];

    private bool WithinFacilityRange(Point tile) =>
        FacilityMemory.Near(origin, tile) || FacilityMemory.Near(actor.Center, tile);

    private IEnumerable<FacilityMemory.Entry> Stations(int station) =>
        FacilityMemory.Current.Known.Where(e => e.Type == station && WithinFacilityRange(e.Tile) &&
            !blockedStations.Contains(e.Tile));

    private void ResetStep(DemoPlayerSystem demo)
    {
        step = null;
        stationApproach?.Clear();
        demo.Stop();
    }

    internal object Snapshot(string status = "running", string reason = "") =>
        new { id, type, count, equip, replenish, status, reason, deadline, activity = Activity,
            child = chest?.ChildState() ?? placement?.ChildState(), latestHarvest, completed = committed.ToArray(), final };
}
