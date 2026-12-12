using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace TerrariaPlayerAgent.Common;

internal sealed class AutonomousCraft(string id, Player actor, int type, int count, bool equip, Point? deploy)
{
    private readonly ulong deadline = Main.GameUpdateCount + 12600;
    private readonly List<object> committed = new();
    private readonly HashSet<(Point, int)> avoided = new();
    private readonly HashSet<Point> surveyed = new();
    private readonly HashSet<Point> blockedStations = new();
    private readonly TerrainRoute route = new();
    private CraftPlan.Step? step;
    private ChestOrder? chest;
    private SharedChest? grant;
    private ConstructionOrder? placement;
    private (Point Tile, Vector2 Feet)[]? approaches;
    private ulong approachDeadline;
    private int approach, decisions;
    private bool refresh, gathering, gatherFailed, deployed, equipped;
    private Item? output;
    private int outputPrefix, outputSlot;
    private RegisteredRecipes.CraftResult? final;

    internal Player Actor => actor;
    internal bool Expired => Main.GameUpdateCount >= deadline;
    internal bool HasProgress => committed.Count != 0;
    internal string Activity => $"自主制作 {Lang.GetItemNameValue(type)}×{count} · " +
        (gathering ? "采集木材" : refresh ? "复查共享箱" : step?.Action.ToString() ?? "规划");

    internal void RecordHarvest(WoodCollection.Result result)
    {
        gathering = false;
        gatherFailed |= result.status != "succeeded";
        if (result.acquired > 0) committed.Add(new { action = "gather", count = result.acquired, result.reason });
        step = null;
    }

    internal void Pause(DemoPlayerSystem demo)
    {
        route.Clear();
        demo.Stop();
    }

    internal (string Status, string Reason)? Advance(DemoPlayerSystem demo, Func<bool> owns, SharedChest[] grants,
        Action<int> gather)
    {
        if (!owns()) return ("cancelled", "自主制作授权已失效");
        if (Expired) return ("failed", "达到自主制作总时限");
        if (final != null)
        {
            if (!equip) return ("succeeded", final.message);
            if (equipped)
                return actor.selectedItem == outputSlot && ReferenceEquals(actor.HeldItem, output) &&
                    actor.HeldItem.type == type && actor.HeldItem.stack == 1 && actor.HeldItem.prefix == outputPrefix
                    ? ("succeeded", $"已制作并装备 {actor.HeldItem.AffixName()}") : ("partial", "成品已制作，未确认实际装备");
            outputSlot = Array.IndexOf(actor.inventory, output, 0, WorldChest.InventorySlots);
            if (outputSlot < 0 || output!.type != type || output.stack != 1 || output.prefix != outputPrefix ||
                !demo.SelectItem(outputSlot)) return ("partial", "成品已制作，未找到原成品实例");
            equipped = true;
            return null;
        }
        if (gathering) return null;
        if (chest != null)
        {
            var access = grant!;
            var result = chest.Advance(demo, () => owns() && access.Active &&
                (refresh ? access.Remaining > 0 : access.Allows(step!.Type, step.Count)));
            if (result == null) return null;
            if (!refresh && result.Value.Success)
            {
                access.Spend(step!.Count);
                committed.Add(new { action = "take", item = step.Type, count = step.Count, x = step.Target.X, y = step.Target.Y });
            }
            else if (!refresh && (result.Value.Reason.Contains("容量") ||
                !result.Value.Reason.Contains("数量不足")))
                avoided.Add((access.Target.Tile, access.Type));
            if (refresh && !result.Value.Success) avoided.Add((access.Target.Tile, access.Type));
            surveyed.Add(access.Target.Tile);
            chest = null;
            grant = null;
            refresh = false;
            step = null;
            return null;
        }
        if (placement != null)
        {
            var result = placement.Advance(demo, owns);
            if (result == null) return null;
            if (result.Value.Changed) committed.Add(new { action = "deploy", result.Value.Status, result.Value.Used });
            if (result.Value.Status != "succeeded") return ("failed", result.Value.Reason);
            deployed = true;
            placement = null;
            step = null;
            return null;
        }

        var memory = FacilityMemory.Current;
        if (step == null)
        {
            if (++decisions > 48) return ("failed", "达到执行重规划上限");
            memory.Survey(actor);
            bool adjacency = RegisteredRecipes.RefreshStations(actor);
            bool HasStation(int station) => Adjacent(station, adjacency) ||
                memory.Known.Any(e => e.Type == station && FacilityMemory.Near(actor, e.Tile) && !blockedStations.Contains(e.Tile));
            var nearbyGrants = grants.Where(g => g.Active && g.Remaining > 0 && FacilityMemory.Near(actor, g.Target.Tile) &&
                !avoided.Contains((g.Target.Tile, g.Type))).OrderBy(g => Vector2.DistanceSquared(actor.Center, g.Target.Tile.ToWorldCoordinates())).ToArray();
            var known = memory.Known.ToDictionary(e => e.Tile);
            var offers = nearbyGrants.Select(g => new CraftPlan.Offer(g.Target.Tile, g.Type, Math.Min(g.Remaining,
                known.GetValueOrDefault(g.Target.Tile)?.Stock?.Where(s => s.Type == g.Type && !s.Protected).Sum(s => s.Count) ?? 0)))
                .Where(o => o.Count > 0).ToArray();
            Point? bench = !deployed && deploy is Point candidate && WorldConstruction.CanPlanBench(actor, candidate)
                ? candidate : null;
            var plan = CraftPlan.Build(actor, type, count, offers, HasStation,
                !gatherFailed && WoodCollection.AxeSlot(actor) >= 0, bench, out string gap, out var needed);
            var uncheckedBox = nearbyGrants.FirstOrDefault(g => !surveyed.Contains(g.Target.Tile) &&
                (plan == null || plan.Any(s => s.Action == CraftPlan.Kind.Wood) ? needed.Contains(g.Type) :
                    plan.Any(s => s.Action == CraftPlan.Kind.Take && s.Type == g.Type && s.Target == g.Target.Tile)));
            if (uncheckedBox != null)
            {
                grant = uncheckedBox;
                refresh = true;
                chest = new ChestOrder(actor, grant.Target, "view", grant.Type, 0, 0);
                return null;
            }
            if (plan == null) return ("failed", deploy != null && !deployed && bench == null &&
                gap.Contains("工作台") ? $"{gap}，授权格目前无法安放工作台" : gap);
            step = plan[0];
            switch (step.Action)
            {
                case CraftPlan.Kind.Take:
                    grant = nearbyGrants.Single(g => g.Target.Tile == step.Target && g.Type == step.Type);
                    chest = new ChestOrder(actor, grant.Target, "take", step.Type, step.Count, 0);
                    return null;
                case CraftPlan.Kind.Wood:
                    gathering = true;
                    gather(step.Count);
                    return null;
                case CraftPlan.Kind.DeployBench:
                    placement = ConstructionOrder.Prepare(id, actor,
                        new ConstructionRequest(ConstructionAction.PlaceTile, step.Target, ItemID.WorkBench), 0, out string? failure);
                    return placement == null ? ("failed", failure ?? "工作台部署位置不可用") : null;
            }
        }

        Recipe recipe = step.Recipe!;
        if (recipe.Disabled || RegisteredRecipes.UnsupportedReason(recipe) != null)
        {
            ResetStep(demo);
            return null;
        }
        if (recipe.requiredTile.Count == 1 && !Adjacent(recipe.requiredTile[0], RegisteredRecipes.RefreshStations(actor)))
        {
            if (Approach(demo, recipe.requiredTile[0])) return null;
            foreach (var candidate in Stations(recipe.requiredTile[0])) blockedStations.Add(candidate.Tile);
            ResetStep(demo);
            return null;
        }
        if (actor.itemAnimation > 0 || actor.itemTime > 0 || demo.AttackInputActive) return null;
        var craft = RegisteredRecipes.TryCraft(actor, demo, step.Type, step.Count, owns, demo.Stop,
            new RegisteredRecipes.EquipmentPlan(recipe, null, step.Allocation));
        if (craft.output == null)
        {
            if (craft.code is not ("missing_material" or "missing_station" or "precommit_changed"))
                return ("failed", craft.message);
            ResetStep(demo);
            return null;
        }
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

    private IEnumerable<FacilityMemory.Entry> Stations(int station) =>
        FacilityMemory.Current.Known.Where(e => e.Type == station && FacilityMemory.Near(actor, e.Tile) &&
            !blockedStations.Contains(e.Tile));

    private bool Approach(DemoPlayerSystem demo, int station)
    {
        approaches ??= Stations(station).SelectMany(e => new[] { -48, -24, 24, 48 }
                .Select(x => (e.Tile, LocalTerrain.GroundNear(e.Tile.ToWorldCoordinates() + new Vector2(x, -24)))))
            .Where(p => Math.Abs(p.Item2.Y - p.Tile.Y * 16) <= 72 && TerrainRoute.Standable(actor, p.Item2))
            .OrderBy(p => Vector2.DistanceSquared(actor.Bottom, p.Item2)).Take(16).ToArray();
        while (approach < approaches.Length)
        {
            var entry = approaches[approach];
            if (approachDeadline == 0) approachDeadline = Main.GameUpdateCount + 300;
            if (WorldConstruction.Visible(actor, actor.position, entry.Tile) && FacilityMemory.Near(actor, entry.Tile))
            {
                Tile tile = Main.tile[entry.Tile.X, entry.Tile.Y];
                if (!tile.HasTile || tile.IsActuated || tile.TileType != station)
                {
                    FacilityMemory.Current.Forget(entry.Tile);
                    blockedStations.Add(entry.Tile);
                }
            }
            if (!blockedStations.Contains(entry.Tile) && Main.GameUpdateCount < approachDeadline &&
                TerrainRoute.Standable(actor, entry.Feet) &&
                route.Advance(demo, actor, entry.Feet, findDetour: true) == RouteProgress.Moving) return true;
            approach++;
            approachDeadline = 0;
            route.Clear();
            demo.Stop();
        }
        return false;
    }

    private void ResetStep(DemoPlayerSystem demo)
    {
        step = null;
        approach = 0;
        approachDeadline = 0;
        approaches = null;
        route.Clear();
        demo.Stop();
    }

    internal object Snapshot(string status = "running", string reason = "") =>
        new { id, type, count, equip, status, reason, activity = Activity, completed = committed.ToArray(), final };
}
