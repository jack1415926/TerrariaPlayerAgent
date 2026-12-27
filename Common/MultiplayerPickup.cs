using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.Xna.Framework;
using Terraria;

namespace TerrariaPlayerAgent.Common;

internal sealed class MultiplayerPickup(string id, Player actor, int slot) : WorldWorkOrder(actor, 480)
{
    private static readonly Regex Request = new(@"^(?:请\s*)?(?:帮我\s*)?(?:(?:拾取|捡起来|捡起|捡)\s*(?:一下\s*)?(?<name>.+?)\s*(?:捡起来|捡起|起来)?|把\s*(?<name>.+?)\s*(?:捡起来|捡起|捡了|拾取))\s*吧?$");
    private const int SearchWidth = 12 * 16, SearchHeight = 8 * 16, ApproachMargin = 2 * 16;
    private readonly Item target = Main.item[slot];
    private readonly int targetType = Main.item[slot].type;
    private readonly int requested = Main.item[slot].stack;
    private readonly Vector2 approachOrigin = actor.Center;
    private readonly TerrainRoute route = new();
    private int received;
    private Vector2? waypoint;
    private Vector2 lastDropFeet;
    private ulong recheckAfter;
    private int approaches;
    private string phase = "accepted";

    internal override string Kind => "pickup";
    internal override string Activity => Progress;
    internal override string TimeoutReason => "拾取超时，未确认 AI 入包。";
    internal bool AssignedOnly { get; init; }
    private bool StillAssigned => !AssignedOnly || target.playerIndexTheItemIsReservedFor == Actor.whoAmI &&
        target.WithinRange(Actor.Center, 96) && target.noGrabDelay == 0;
    internal override bool PauseForSafety => AssignedOnly;
    internal override void ResetRoute() => route.Clear();
    internal int Received => received;
    internal string Progress => $"拾取 {received}/{requested} 个{Lang.GetItemNameValue(targetType)}";
    internal bool Tracks(Player player, Item item, int index) =>
        StillAssigned && ReferenceEquals(Actor, player) && ReferenceEquals(target, item) && index == slot && item.type == targetType &&
        item.stack <= QuantityLimit && (PlanOrigin is not { } origin || MultiplayerTasks.InPlanRange(origin, item.Center));
    internal bool AllowsPlanPickup(Player player, Item item) =>
        ReferenceEquals(Main.item[slot], item) && Tracks(player, item, slot);
    internal int QuantityLimit { get; init; } = int.MaxValue;
    internal Vector2? PlanOrigin { get; init; }

    internal static int Count(Player player, int itemType) => player.inventory.Take(58)
        .Where(item => !item.IsAir && item.type == itemType).Sum(item => item.stack);

    internal void Confirm(int before, int itemType, int stack, Item remainder)
    {
        int left = remainder.IsAir ? 0 : remainder.type == itemType ? remainder.stack : stack;
        received += WoodCollectionPolicy.Credit(stack, left, before, Count(Actor, itemType));
    }

    internal override WorldWorkResult? AdvanceWork(DemoPlayerSystem demo, Func<bool> authorized)
    {
        if (received > 0) return ConfirmedReceipt();
        if (!StillAssigned || !ReferenceEquals(Main.item[slot], target) || !target.active || target.IsAir || target.type != targetType)
            return new("failed", "drop_changed", "指定掉落物已消失或被拾取，未确认 AI 入包。");
        // Discovery uses the current position. An accepted drop gets a small local margin
        // rooted at acceptance so brief detours or drop motion do not immediately end the order.
        if (!InRange(Actor.Center, target.Center, 0) && !InRange(approachOrigin, target.Center, ApproachMargin))
            return new("failed", "drop_out_of_range", "指定掉落物超出接近范围。");
        if (PlanOrigin is { } origin && !MultiplayerTasks.InPlanRange(origin, target.Center))
            return new("failed", "drop_out_of_range", "指定掉落物已移出计划范围。");
        if (target.stack > QuantityLimit)
            return new("failed", "stack_budget", "整堆数量变化，超出计划许可。");
        if (!Actor.ItemSpace(target).CanTakeItemToPersonalInventory) return new("failed", "inventory_full", "背包没有可用空间。");
        Vector2 dropFeet = target.Bottom;
        if (waypoint == null || Vector2.DistanceSquared(lastDropFeet, dropFeet) > 8 * 8 ||
            Main.GameUpdateCount >= recheckAfter && !TerrainRoute.Standable(Actor, waypoint.Value))
        {
            Vector2 feet = FindApproach(Actor, dropFeet);
            if (waypoint == null || Vector2.DistanceSquared(waypoint.Value, feet) > 24 * 24)
            {
                if (approaches >= 3) return new("failed", "drop_relocated", "掉落物多次移位，未确认 AI 入包。");
                approaches++;
            }
            waypoint = feet;
            lastDropFeet = dropFeet;
            recheckAfter = Main.GameUpdateCount + 9;
        }
        RouteProgress progress = route.Advance(demo, Actor, waypoint.Value, 8, 8, findDetour: true);
        if (progress == RouteProgress.Blocked)
            return new("failed", route.LastFailure ?? "pickup_route_blocked",
                route.DescribeFailure("未找到可接近指定掉落物的路线") + "。");
        if (progress == RouteProgress.Arrived && phase != "waiting_for_pickup") demo.Stop();
        phase = progress == RouteProgress.Arrived ? "waiting_for_pickup" : "approaching";
        return null;
    }

    internal static Vector2 FindApproach(Player actor, Vector2 itemFeet)
    {
        // Prefer the surface nearest the actual drop. A platform above a drop on
        // the ground must not win just because it was scanned first.
        for (int offset = 0; offset <= 40; offset += 2)
        {
            Vector2 below = itemFeet + Vector2.UnitY * offset;
            if (TerrainRoute.Standable(actor, below)) return below;
            Vector2 above = itemFeet - Vector2.UnitY * offset;
            if (offset is > 0 and <= 24 && TerrainRoute.Standable(actor, above)) return above;
        }
        return itemFeet;
    }

    private WorldWorkResult ConfirmedReceipt() =>
        new(received >= requested ? "succeeded" : "partial", "pickup_confirmed", $"已{Progress}。", true);

    internal override WorldWorkResult ConfirmOutcome(WorldWorkResult result) => received > 0 ? ConfirmedReceipt() : result;

    internal override object Evidence(WorldWorkResult result) => Snapshot(result);

    internal object Snapshot(WorldWorkResult? result = null) => new
    {
        id, slot, item = targetType, requested, received, phase, outcome = result?.Status ?? "running",
        reason = result?.Description ?? "", approaches
    };

    internal static bool IsNearby(Player actor, Item item) => item.active && !item.IsAir &&
        InRange(actor.Center, item.Center, 0);

    private static bool InRange(Vector2 origin, Vector2 target, int margin) =>
        Math.Abs(origin.X - target.X) <= SearchWidth + margin && Math.Abs(origin.Y - target.Y) <= SearchHeight + margin;

    internal static IEnumerable<int> NearbySlots(Player actor) => Enumerable.Range(0, Main.maxItems)
        .Where(slot => IsNearby(actor, Main.item[slot]))
        .OrderBy(slot => Vector2.DistanceSquared(actor.Center, Main.item[slot].Center));

    internal static string DescribeNearby(Player actor)
    {
        var nearby = NearbySlots(actor).Take(8).ToArray();
        return nearby.Length == 0 ? "[TPA] AI 附近没有地面掉落物。" : "[TPA] " +
            string.Join("、", nearby.Select(slot => $"#{slot} {DescribeDrop(actor, Main.item[slot])}"));
    }

    internal static string DescribeDrop(Player actor, Item item) =>
        $"{item.AffixName()}×{item.stack}（{RelativePosition(actor, item)}）";

    private static string RelativePosition(Player actor, Item item)
    {
        Vector2 offset = (item.Center - actor.Center) / 16;
        string x = Math.Abs(offset.X) < 1 ? "" : $"{(offset.X < 0 ? "左" : "右")}{Math.Round(Math.Abs(offset.X))}格";
        string y = Math.Abs(offset.Y) < 1 ? "" : $"{(offset.Y < 0 ? "上" : "下")}{Math.Round(Math.Abs(offset.Y))}格";
        return x.Length + y.Length == 0 ? "身边" : x + y;
    }

    internal static bool IsOrder(string text) => Request.IsMatch(text);

    internal static int Resolve(Player actor, string text, out int[] choices, out bool targetUnderstood)
    {
        choices = [];
        targetUnderstood = false;
        Match match = Request.Match(text);
        if (!match.Success) return -3;
        string name = Regex.Replace(match.Groups["name"].Value.Trim(), @"^(?:附近|地上)的?\s*", "");
        int side = name.StartsWith("左边", StringComparison.Ordinal) ? -1 :
            name.StartsWith("右边", StringComparison.Ordinal) ? 1 : 0;
        if (side != 0) name = name[2..].TrimStart().TrimStart('的').TrimStart();
        name = Regex.Replace(name, @"^[这那][堆把个件]\s*", "");
        if (name.StartsWith('#'))
        {
            targetUnderstood = true;
            return int.TryParse(name.AsSpan(1), out int slot) && slot >= 0 && slot < Main.maxItems &&
                side == 0 && IsNearby(actor, Main.item[slot]) ? slot : -1;
        }
        int[] namedTypes = name switch
        {
            "" => [],
            "木头" => [Terraria.ID.ItemID.Wood],
            _ => CraftingRequest.ResolveItem(name)
        };
        targetUnderstood = namedTypes.Length > 0 || name is "" or "掉落物" or "东西" or "剑";
        var options = NearbySlots(actor).Where(index =>
        {
            Item item = Main.item[index];
            if (side != 0 && side * (item.Center.X - actor.Center.X) < 8) return false;
            return name switch
            {
                "" or "掉落物" or "东西" => true,
                "剑" => item.Name.EndsWith("剑", StringComparison.Ordinal) ||
                    item.type is MultiplayerAttackPolicy.WoodenSword or MultiplayerAttackPolicy.IronBroadsword or StartingKit.CopperShortsword,
                _ => namedTypes.Contains(item.type) || item.Name.Equals(name, StringComparison.OrdinalIgnoreCase) ||
                    item.AffixName().Equals(name, StringComparison.OrdinalIgnoreCase)
            };
        }).Take(4).ToArray();
        if (options.Length < 2) return options.Length == 1 ? options[0] : -1;
        float near = Vector2.Distance(actor.Center, Main.item[options[0]].Center);
        float far = Vector2.Distance(actor.Center, Main.item[options[1]].Center);
        if (far - near >= 32) return options[0];
        choices = options;
        return -2;
    }
}
