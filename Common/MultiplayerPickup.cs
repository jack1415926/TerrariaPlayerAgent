using System;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.Xna.Framework;
using Terraria;

namespace TerrariaPlayerAgent.Common;

internal sealed class MultiplayerPickup(string id, Player actor, int slot)
{
    private static readonly Regex Request = new(@"^(?:请\s*)?(?:帮我\s*)?(?:拾取|捡起|捡|把)\s*(?:附近(?:的)?|地上(?:的)?)?(?<name>.+?)\s*(?:捡起来|捡起|起来)?$");
    private readonly Item target = Main.item[slot];
    private readonly int targetType = Main.item[slot].type;
    private readonly int requested = Main.item[slot].stack;
    private readonly ulong deadline = Main.GameUpdateCount + 480;
    private readonly TerrainRoute route = new();
    private int received;
    private Vector2? waypoint;
    private int approaches;
    private string phase = "accepted", outcome = "running", reason = "";

    internal Player Actor => actor;
    internal int Received => received;
    internal string Progress => $"拾取 {received}/{requested} 个{Lang.GetItemNameValue(targetType)}";
    internal bool Tracks(Player player, Item item, int index) =>
        ReferenceEquals(actor, player) && ReferenceEquals(target, item) && index == slot && item.type == targetType;

    internal static int Count(Player player, int itemType) => player.inventory.Take(58)
        .Where(item => !item.IsAir && item.type == itemType).Sum(item => item.stack);

    internal void Confirm(int before, int itemType, int stack, Item remainder)
    {
        int left = remainder.IsAir ? 0 : remainder.type == itemType ? remainder.stack : stack;
        received += WoodCollectionPolicy.Credit(stack, left, before, Count(actor, itemType));
    }

    internal string? Advance(DemoPlayerSystem demo)
    {
        if (received > 0)
        {
            outcome = received >= requested ? "succeeded" : "partial";
            return $"已拾取 {received}/{requested} 个{Lang.GetItemNameValue(targetType)}。";
        }
        if (!ReferenceEquals(Main.item[slot], target) || !target.active || target.type != targetType)
            return Fail("指定掉落物已消失或被拾取，未确认 AI 入包。");
        if (Main.GameUpdateCount >= deadline) return Fail("拾取超时，未确认 AI 入包。");
        if (!IsNearby(actor, target)) return Fail("指定掉落物超出接近范围。");
        if (!actor.ItemSpace(target).CanTakeItemToPersonalInventory) return Fail("背包没有可用空间。");
        Vector2 feet = LocalTerrain.GroundNear(new(target.Center.X, target.position.Y + target.height - 8));
        if (waypoint == null || Vector2.DistanceSquared(waypoint.Value, feet) > 24 * 24)
        {
            if (approaches >= 3) return Fail("掉落物多次移位，未确认 AI 入包。");
            waypoint = feet;
            approaches++;
        }
        RouteProgress progress = route.Advance(demo, actor, feet, 10, 16);
        if (progress == RouteProgress.Blocked) return Fail("地形阻挡，无法走到指定掉落物。");
        if (progress == RouteProgress.Arrived && phase != "waiting_for_pickup") demo.Stop();
        phase = progress == RouteProgress.Arrived ? "waiting_for_pickup" : "approaching";
        return null;
    }

    private string Fail(string detail)
    {
        outcome = "failed";
        return detail;
    }

    internal void Finish(string detail, bool cancelled)
    {
        if (cancelled) outcome = "cancelled";
        else if (outcome == "running") outcome = "failed";
        reason = detail;
    }

    internal object Snapshot() => new { id, slot, item = targetType, requested, received, phase, outcome, reason, approaches };

    private static bool IsNearby(Player actor, Item item) => item.active && !item.IsAir &&
        Math.Abs(actor.Center.X - item.Center.X) <= 12 * 16 && Math.Abs(actor.Center.Y - item.Center.Y) <= 8 * 16;

    internal static string DescribeNearby(Player actor)
    {
        var nearby = Enumerable.Range(0, Main.maxItems).Where(slot => IsNearby(actor, Main.item[slot]))
            .OrderBy(slot => Vector2.DistanceSquared(actor.Center, Main.item[slot].Center)).Take(8).ToArray();
        return nearby.Length == 0 ? "[TPA] AI 附近没有地面掉落物。" : "[TPA] " +
            string.Join("、", nearby.Select(slot => $"#{slot} {Main.item[slot].AffixName()}×{Main.item[slot].stack}" +
                $"（{RelativePosition(actor, Main.item[slot])}）"));
    }

    private static string RelativePosition(Player actor, Item item)
    {
        Vector2 offset = (item.Center - actor.Center) / 16;
        string x = Math.Abs(offset.X) < 1 ? "" : $"{(offset.X < 0 ? "左" : "右")}{Math.Round(Math.Abs(offset.X))}格";
        string y = Math.Abs(offset.Y) < 1 ? "" : $"{(offset.Y < 0 ? "上" : "下")}{Math.Round(Math.Abs(offset.Y))}格";
        return x.Length + y.Length == 0 ? "身边" : x + y;
    }

    internal static int Resolve(Player actor, string text)
    {
        if (text.StartsWith("把", StringComparison.Ordinal) && !text.Contains("捡")) return -3;
        Match match = Request.Match(text);
        if (!match.Success) return -3;
        string name = match.Groups["name"].Value.Trim();
        if (name.Length > 2 && (name.StartsWith("这把", StringComparison.Ordinal) || name.StartsWith("这堆", StringComparison.Ordinal)))
            name = name[2..];
        if (name.StartsWith('#'))
            return int.TryParse(name.AsSpan(1), out int slot) && slot >= 0 && slot < Main.maxItems &&
                IsNearby(actor, Main.item[slot]) ? slot : -1;
        int[] namedTypes = CraftingRequest.ResolveItem(name);
        var options = Enumerable.Range(0, Main.maxItems).Where(index =>
        {
            Item item = Main.item[index];
            if (!IsNearby(actor, item)) return false;
            return name switch
            {
                "这件东西" or "这个东西" or "掉落物" or "东西" => true,
                "剑" or "这把剑" => item.Name.EndsWith("剑", StringComparison.Ordinal) ||
                    item.type is MultiplayerAttackPolicy.WoodenSword or MultiplayerAttackPolicy.IronBroadsword or StartingKit.CopperShortsword,
                _ => namedTypes.Contains(item.type) || item.Name.Equals(name, StringComparison.OrdinalIgnoreCase) ||
                    item.AffixName().Equals(name, StringComparison.OrdinalIgnoreCase)
            };
        }).OrderBy(index => Vector2.DistanceSquared(actor.Center, Main.item[index].Center)).Take(2).ToArray();
        if (options.Length < 2) return options.Length == 1 ? options[0] : -1;
        float near = Vector2.Distance(actor.Center, Main.item[options[0]].Center);
        float far = Vector2.Distance(actor.Center, Main.item[options[1]].Center);
        return far - near >= 32 ? options[0] : -2;
    }
}
