using System;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;

namespace TerrariaPlayerAgent.Common;

internal sealed class MultiplayerPickup(string id, Player actor, int slot)
{
    private readonly Item target = Main.item[slot];
    private readonly int targetType = Main.item[slot].type;
    private readonly int requested = Main.item[slot].stack;
    private readonly ulong deadline = Main.GameUpdateCount + 240;
    private int received;
    private float? waypoint;
    private int approaches;
    private string phase = "accepted", outcome = "running", reason = "";

    internal Player Actor => actor;
    internal string Progress => $"拾取 {received}/{requested}（地面槽位 {slot}）";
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
            return $"已确认 {received}/{requested} 个物品入包（原地面槽位 {slot}）。";
        }
        if (!ReferenceEquals(Main.item[slot], target) || !target.active || target.type != targetType)
            return Fail("指定掉落物已消失或被拾取，未确认 AI 入包。");
        if (Main.GameUpdateCount >= deadline) return Fail("拾取超时，未确认 AI 入包。");
        if (!IsNearby(actor, target)) return Fail("指定掉落物超出视线或接近范围。");
        if (!actor.ItemSpace(target).CanTakeItemToPersonalInventory) return Fail("背包没有可用空间。");
        if (waypoint.HasValue && demo.NavigationFailed) return Fail("地形阻挡，无法走到指定掉落物。");

        if (Math.Abs(target.Center.X - actor.Center.X) <= 10)
        {
            if (phase == "approaching" && demo.NavigationActive) demo.Stop();
            waypoint = null;
            phase = "waiting_for_pickup";
            return null;
        }

        float x = target.Center.X - actor.width / 2f;
        if (waypoint is float previous && demo.NavigationActive && Math.Abs(x - previous) <= 16) return null;
        if (approaches >= 3) return Fail("掉落物多次移位，未确认 AI 入包。");
        if (!demo.ExtendMoveTo(x, 90) && !demo.MoveTo(x, 90, out _)) return Fail("找不到可走的接近位置。");
        waypoint = x;
        approaches++;
        phase = "approaching";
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
        reason = detail;
    }

    internal object Snapshot() => new { id, slot, item = targetType, requested, received, phase, outcome, reason, approaches };

    private static bool IsNearby(Player actor, Item item) => item.active && !item.IsAir &&
        actor.WithinRange(item.Center, 160) &&
        Collision.CanHitLine(actor.position, actor.width, actor.height, item.position, item.width, item.height);

    internal static string DescribeNearby(Player actor)
    {
        var nearby = Enumerable.Range(0, Main.maxItems).Where(slot => IsNearby(actor, Main.item[slot]))
            .OrderBy(slot => Vector2.DistanceSquared(actor.Center, Main.item[slot].Center)).Take(8).ToArray();
        return nearby.Length == 0 ? "[TPA] 附近没有可见掉落物。" : "[TPA] " +
            string.Join("、", nearby.Select(slot => $"#{slot} {Main.item[slot].AffixName()}×{Main.item[slot].stack}"));
    }

    internal static int Resolve(Player actor, string text)
    {
        if (text == "把这把剑捡起来")
        {
            var options = Enumerable.Range(0, Main.maxItems).Where(index => IsNearby(actor, Main.item[index]) &&
                Main.item[index].type is MultiplayerAttackPolicy.WoodenSword or MultiplayerAttackPolicy.IronBroadsword
                    or StartingKit.CopperShortsword).Take(2).ToArray();
            return options.Length == 1 ? options[0] : -1;
        }
        return text.StartsWith("拾取 #", StringComparison.Ordinal) && int.TryParse(text.AsSpan(4), out int slot) &&
            slot >= 0 && slot < Main.maxItems && IsNearby(actor, Main.item[slot]) ? slot : -1;
    }
}
