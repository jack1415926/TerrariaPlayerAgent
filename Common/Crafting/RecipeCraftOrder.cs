using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;

namespace TerrariaPlayerAgent.Common;

internal sealed class RecipeCraftOrder : WorldWorkOrder
{
    private readonly CraftingRequest request;
    private readonly RegisteredRecipes.EquipmentPlan plan;
    private readonly FacilityMemory.Entry[] stations;
    private readonly Func<Vector2, bool>? inRange;
    private readonly CraftingStationApproach approach;

    private RecipeCraftOrder(Player actor, CraftingRequest request, RegisteredRecipes.EquipmentPlan plan,
        FacilityMemory.Entry[] stations, Func<Vector2, bool>? inRange) : base(actor, 1200)
    {
        this.request = request;
        this.plan = plan;
        this.stations = stations;
        this.inRange = inRange;
        approach = new(actor, new HashSet<Point>());
    }

    internal static RecipeCraftOrder? Prepare(Player actor, CraftingRequest request,
        RegisteredRecipes.EquipmentPlan? plan, Func<Vector2, bool>? inRange = null)
    {
        if (plan?.StationTile is not int station) return null;
        var memory = FacilityMemory.Current;
        memory.Survey(actor);
        var stations = memory.Known.Where(entry => entry.Type == station && FacilityMemory.Near(actor.Center, entry.Tile) &&
            (inRange == null || inRange(entry.Tile.ToWorldCoordinates())) &&
            Main.tile[entry.Tile.X, entry.Tile.Y] is { HasTile: true, IsActuated: false } tile && tile.TileType == station).ToArray();
        return stations.Length == 0 ? null : new(actor, request, plan, stations, inRange);
    }

    internal override string Kind => "recipe_craft";
    internal override string Activity => $"正在前往{plan.StationLabel}制作{Lang.GetItemNameValue(request.ItemType)}";
    internal override string TimeoutReason => $"前往{plan.StationLabel}超时，未制作或扣料。";
    internal RegisteredRecipes.CraftResult Pending => new(request.ItemType, true, true, "approaching_station", Activity);
    internal override void ResetRoute() => approach.Clear();

    internal override WorldWorkResult? AdvanceWork(DemoPlayerSystem demo, Func<bool> authorized)
    {
        if (plan.Recipe.Disabled) return new("failed", "recipe_unavailable", "授权配方已不可用。");
        if (plan.CheckStation(Actor) is { } failure)
        {
            if (failure == "missing_station" && approach.Advance(demo, plan.StationTile!.Value, stations, inRange)) return null;
            return new("failed", failure, $"无法靠近可用的{plan.StationLabel}，未制作或扣料。");
        }
        if (Actor.itemAnimation > 0 || Actor.itemTime > 0 || demo.AttackInputActive) return null;
        var result = RegisteredRecipes.TryCraft(Actor, demo, request.ItemType, request.Quantity, authorized, demo.Stop, plan);
        return new(result.completed ? "succeeded" : "failed", result.code, result.message, result.completed, result);
    }

    internal override object Evidence(WorldWorkResult result) => new RegisteredRecipes.CraftResult(request.ItemType,
        true, true, result.Status == "cancelled" ? "cancelled" : result.ReasonCode, result.Description);
}
