using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace TerrariaPlayerAgent.Common;

internal sealed class CraftAndEquip(string id, Player actor, int itemType, int materialType, bool onlySpecifiedMaterial)
{
    private enum Step { Materials, Harvest, Station, Equip, Verify }
    private const int StationSearchRadius = 24;
    private const int StationTicks = 1200;
    private const int ApproachTicks = 480;
    private static readonly Regex WoodenSwordOrder = new(
        @"^(?:请\s*)?给\s*(?:你\s*)?自己\s*(?:制作|做|造)\s*(?:一|1)\s*把\s*木剑\s*(?:并|然后|再)\s*(?:换上|装备)(?:\s*[，,]\s*(?<wood>用附近普通木材))?(?:\s*[，,]\s*不要动我的库存)?$",
        RegexOptions.CultureInvariant);
    private readonly ulong deadline = Main.GameUpdateCount + WoodCollection.MaxTicks + StationTicks + 300;
    private readonly TerrainRoute route = new();
    private readonly string name = Lang.GetItemNameValue(itemType);
    private Step step;
    private RegisteredRecipes.EquipmentPlan? plan;
    private WoodCollection.Result? harvest;
    private RegisteredRecipes.CraftResult? craft;
    private Item? craftedItem;
    private Point[] observedStations = [];
    private (Point Tile, Vector2 Feet)[]? approaches;
    private int approach;
    private ulong stationDeadline, approachDeadline;
    private int? equippedSlot;
    private bool reconsideredMaterials;

    internal Player Actor => actor;
    internal bool Crafted => craft?.completed == true;
    internal bool Expired => Main.GameUpdateCount >= deadline;
    internal ulong Deadline => deadline;
    internal void Pause()
    {
        route.Clear();
        approaches = null;
        approach = 0;
        approachDeadline = 0;
        // Self-defense can select another item. Only reselect the exact already-crafted instance.
        if (step == Step.Verify) step = Step.Equip;
    }
    internal string Activity => step switch
    {
        Step.Materials => $"正在核对{name}的配方和材料",
        Step.Harvest => $"正在为{name}准备材料",
        Step.Station => $"正在确认或前往{name}的制作站",
        _ => $"已制作{name}，正在换装并验证"
    };

    internal static bool TryParse(string text, out bool onlyWood)
    {
        var match = WoodenSwordOrder.Match(MultiplayerLocalGoals.Normalize(text));
        onlyWood = match.Groups["wood"].Success;
        return match.Success;
    }

    internal void RecordHarvest(WoodCollection.Result result)
    {
        harvest = result;
        if (result.status != "cancelled") step = Step.Materials;
    }

    internal (string Status, string Reason)? Advance(DemoPlayerSystem demo, Func<bool> ownsActor, Action<int> startHarvest)
    {
        if (Expired) return ("failed", "达到组合任务总时限");
        if (!ownsActor()) return ("cancelled", "组合任务授权已失效");
        switch (step)
        {
            case Step.Materials:
                plan ??= RegisteredRecipes.PlanEquipment(actor, itemType, materialType, onlySpecifiedMaterial ? materialType : null);
                if (plan == null || plan.Recipe.Disabled || plan.Recipe.requiredItem.Count != 1)
                    return ("failed", $"没有可用的{name}组合制作配方");
                int missing = plan.Missing(actor);
                if (missing == 0)
                {
                    stationDeadline = Main.GameUpdateCount + StationTicks;
                    approach = 0;
                    approachDeadline = 0;
                    step = Step.Station;
                    return null;
                }
                string material = Lang.GetItemNameValue(materialType);
                if (harvest != null)
                    return ("failed", $"{harvest.reason}，当前可用材料仍缺 {missing} 个{material}，请补足后重新下令");
                if (missing > WoodCollectionPolicy.MaxQuantity)
                    return ("failed", $"缺少的{material}超出单次采集上限");
                if (WoodCollection.AxeSlot(actor) < 0)
                    return ("failed", $"还缺 {missing} 个{material}，请提供可用斧头或补足材料");
                if (plan.StationTile is int station)
                    observedStations = VisibleStations(station).ToArray();
                step = Step.Harvest;
                startHarvest(missing);
                return null;
            case Step.Station:
                if (plan!.Recipe.Disabled)
                    return ("failed", $"{name}的制作配方已禁用");
                string? stationCheck = plan.CheckStation(actor);
                if (stationCheck == "missing_station")
                {
                    if (Main.GameUpdateCount < stationDeadline && ApproachStation(demo, plan.StationTile!.Value)) return null;
                    return ("failed", $"附近找不到可达的{plan.StationLabel}，请带我到制作站旁再下令");
                }
                if (stationCheck != null)
                    return ("failed", $"无法确认{plan.StationLabel}的制作条件，请带我到制作站旁再下令");
                if (actor.itemAnimation > 0 || actor.itemTime > 0 || demo.AttackInputActive) return null;

                craft = RegisteredRecipes.TryCraft(actor, demo, itemType, 1, ownsActor, demo.Stop, plan);
                if (craft.output is not { } output)
                {
                    if (craft.code == "missing_material" && harvest == null && !reconsideredMaterials)
                    {
                        reconsideredMaterials = true;
                        demo.Stop();
                        route.Clear();
                        approaches = null;
                        step = Step.Materials;
                        return null;
                    }
                    const string prefix = "[TPA] ";
                    return ("failed", craft.message.StartsWith(prefix, StringComparison.Ordinal)
                        ? craft.message[prefix.Length..].TrimEnd('。') : craft.message);
                }
                craftedItem = actor.inventory[output.inventorySlot];
                step = Step.Equip;
                return null;
            case Step.Equip:
                int slot = Array.IndexOf(actor.inventory, craftedItem, 0, 50);
                if (slot < 0 || !MatchesCraft(actor.inventory[slot]) || !demo.SelectItem(slot))
                    return ("partial", "未能定位并选中新成品");
                equippedSlot = slot;
                step = Step.Verify;
                return null;
            case Step.Verify:
                return actor.selectedItem == equippedSlot && MatchesCraft(actor.HeldItem)
                    ? ("succeeded", $"已制作并换上 {actor.HeldItem.AffixName()}（第 {equippedSlot} 槽）")
                    : ("partial", "未确认手持物为本次成品");
            default:
                return null; // The server advances the active harvest separately.
        }
    }

    private bool MatchesCraft(Item item) => ReferenceEquals(item, craftedItem) &&
        item.type == itemType && item.stack == 1 && item.prefix == craft?.output?.prefix;

    private bool IsStation(Point tile, int type) =>
        Main.tile[tile.X, tile.Y] is { HasTile: true, IsActuated: false } block && block.TileType == type;

    private IEnumerable<Point> VisibleStations(int type)
    {
        Point origin = actor.Bottom.ToTileCoordinates();
        for (int x = origin.X - StationSearchRadius; x <= origin.X + StationSearchRadius; x++)
        for (int y = origin.Y - 8; y <= origin.Y + 8; y++)
        {
            var tile = new Point(x, y);
            if (WorldGen.InWorld(x, y, 9) && IsStation(tile, type) &&
                Collision.CanHitLine(actor.position, actor.width, actor.height, tile.ToWorldCoordinates(0, 0), 16, 16))
                yield return tile;
        }
    }

    private IEnumerable<(Point Tile, Vector2 Feet)> StandingPositions(Point tile)
    {
        Vector2 center = tile.ToWorldCoordinates();
        foreach (int offset in new[] { -40, -24, 24, 40 })
        {
            Vector2 feet = LocalTerrain.GroundNear(center + new Vector2(offset, -16));
            if (Math.Abs(feet.Y - center.Y) <= 40 && TerrainRoute.Standable(actor, feet))
                yield return (tile, feet);
        }
    }

    private bool ApproachStation(DemoPlayerSystem demo, int type)
    {
        approaches ??= VisibleStations(type).Concat(observedStations).Distinct()
            .Where(tile => IsStation(tile, type))
            .SelectMany(StandingPositions)
            .DistinctBy(candidate => candidate.Feet)
            .OrderBy(candidate => Vector2.DistanceSquared(actor.Bottom, candidate.Feet)).Take(8).ToArray();
        while (approach < approaches.Length)
        {
            var target = approaches[approach];
            if (approachDeadline == 0) approachDeadline = Main.GameUpdateCount + ApproachTicks;
            if (Main.GameUpdateCount < approachDeadline && IsStation(target.Tile, type) &&
                TerrainRoute.Standable(actor, target.Feet) &&
                route.Advance(demo, actor, target.Feet, findDetour: true) == RouteProgress.Moving)
                return true;
            route.Clear();
            demo.Stop();
            approachDeadline = 0;
            approach++;
        }
        return false;
    }

    internal string DescribeResult(string status, string reason)
    {
        if (status == "succeeded") return reason;
        string progress = Crafted ? $"已制作{name}，成品已入包，整单未完成" :
            harvest is { acquired: > 0 } result ? $"已收集 {result.acquired} 个{Lang.GetItemNameValue(result.resource)}，整单未完成" :
            $"未完成制作并装备{name}";
        return $"{progress}。{reason}";
    }

    internal object Snapshot(string status = "running", string reason = "") =>
        new { id, itemType, step = step.ToString(), status, reason, deadline, harvest, craft, equippedSlot };
}
