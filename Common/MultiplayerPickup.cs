using System;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;

namespace TerrariaPlayerAgent.Common;

internal sealed class MultiplayerPickup(Player actor, int slot)
{
    private readonly Item target = Main.item[slot];
    private readonly int targetType = Main.item[slot].type;
    private readonly ulong deadline = Main.GameUpdateCount + 240;
    private int received;
    private bool approached;

    internal Player Actor => actor;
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
        if (received > 0) return $"已确认 {received} 个物品入包（原地面槽位 {slot}）。";
        if (!ReferenceEquals(Main.item[slot], target) || !target.active || target.type != targetType)
            return "指定掉落物已消失或被拾取，未确认 AI 入包。";
        if (Main.GameUpdateCount >= deadline || !IsNearby(actor, target))
            return "无法接近指定掉落物，未确认 AI 入包。";
        if (!actor.ItemSpace(target).CanTakeItemToPersonalInventory) return "背包没有可用空间。";
        if (!approached && Math.Abs(target.Center.X - actor.Center.X) > 10)
            approached = demo.MoveTo(target.Center.X - actor.width / 2f, 150, out _);
        return null;
    }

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
                MultiplayerAttackPolicy.IsSupportedAttackItem(Main.item[index].type)).Take(2).ToArray();
            return options.Length == 1 ? options[0] : -1;
        }
        return text.StartsWith("拾取 #", StringComparison.Ordinal) && int.TryParse(text.AsSpan(4), out int slot) &&
            slot >= 0 && slot < Main.maxItems && IsNearby(actor, Main.item[slot]) ? slot : -1;
    }
}
