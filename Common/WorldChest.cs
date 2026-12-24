using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.ModLoader.Default;
using Terraria.ModLoader.IO;

namespace TerrariaPlayerAgent.Common;

internal sealed partial record WorldChest(int Index, Chest Storage, Point Tile, ushort Type, short FrameX, short FrameY)
{
    internal const int InventorySlots = 50;
    internal const string NoRoom = "目标容量不足，未转移任何物品";
    internal string Name
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(Storage.name))
                return new string(Storage.name.Take(40).Select(c => char.IsControl(c) ? ' ' : c).ToArray());
            int[] chestItems = Type == TileID.Containers ? Chest.chestItemSpawn : Chest.chestItemSpawn2;
            int style = FrameX / 36;
            return style >= 0 && style < chestItems.Length && chestItems[style] > 0
                ? Lang.GetItemNameValue(chestItems[style]) : "普通宝箱";
        }
    }
    internal bool Locked => Chest.IsLocked(Tile.X, Tile.Y);
    internal bool Busy => Chest.UsingChest(Index) >= 0;

    internal static Rectangle DiscoveryArea(Player actor)
    {
        Point origin = actor.Center.ToTileCoordinates();
        return new(origin.X - 24, origin.Y - 12, 49, 25);
    }

    internal bool IsNearby(Player actor) => DiscoveryArea(actor).Contains(Tile) &&
        Read(Tile) == this && VisibleFrom(actor.position, actor);

    internal static IEnumerable<WorldChest> Nearby(Player actor)
    {
        Rectangle area = DiscoveryArea(actor);
        for (int x = area.Left; x < area.Right; x++)
        for (int y = area.Top; y < area.Bottom; y++)
        {
            var tile = new Point(x, y);
            if (Read(tile) is { } chest && chest.VisibleFrom(actor.position, actor))
                yield return chest;
        }
    }

    internal static WorldChest? Read(Point origin)
    {
        if (!WorldGen.InWorld(origin.X, origin.Y, 3)) return null;
        Tile anchor = Main.tile[origin.X, origin.Y];
        if (!anchor.HasTile || anchor.IsActuated || anchor.TileType is not (TileID.Containers or TileID.Containers2) ||
            anchor.TileFrameX % 36 != 0 || anchor.TileFrameY % 36 != 0) return null;
        for (int x = 0; x < 2; x++)
        for (int y = 0; y < 2; y++)
        {
            Tile part = Main.tile[origin.X + x, origin.Y + y];
            if (!part.HasTile || part.IsActuated || part.TileType != anchor.TileType ||
                part.TileFrameX != anchor.TileFrameX + 18 * x || part.TileFrameY != anchor.TileFrameY + 18 * y)
                return null;
        }
        int index = Chest.FindChest(origin.X, origin.Y);
        return index >= 0 && Main.chest[index] is { } chest
            ? new(index, chest, origin, anchor.TileType, anchor.TileFrameX, anchor.TileFrameY) : null;
    }

    internal bool InReach(Player actor) => VisibleFrom(actor.position, actor, requireRange: true);

    private bool VisibleFrom(Vector2 position, Player actor, bool requireRange = false) =>
        VisibleAt(Tile, position, actor, requireRange);

    internal static bool VisibleAt(Point Tile, Vector2 position, Player actor, bool requireRange = false)
    {
        for (int x = Tile.X; x <= Tile.X + 1; x++)
        for (int y = Tile.Y; y <= Tile.Y + 1; y++)
            if ((!requireRange || actor.IsInTileInteractionRange(x, y, TileReachCheckSettings.Simple)) &&
                Collision.CanHitLine(position, actor.width, actor.height, new Vector2(x * 16, y * 16), 16, 16))
                return true;
        return false;
    }

    internal IEnumerable<Vector2> StandingPositions(Player actor) => StandingAt(Tile, actor);

    internal static IEnumerable<Vector2> StandingAt(Point Tile, Player actor)
    {
        Vector2 center = new((Tile.X + 1) * 16, (Tile.Y + 1) * 16);
        foreach (int offset in new[] { -64, -40, -24, 24, 40, 64 })
        {
            Vector2 feet = LocalTerrain.GroundNear(center + new Vector2(offset, -16));
            if (Math.Abs(feet.Y - center.Y) <= 48 && TerrainRoute.Standable(actor, feet) &&
                VisibleAt(Tile, feet - new Vector2(actor.width / 2f, actor.height), actor))
                yield return feet;
        }
    }

    internal static bool Available(Item item) => !item.IsAir && !item.favorited && item.ModItem is not UnloadedItem;

    internal string Contents(int type)
    {
        var items = Storage.item.Select((item, slot) => (item, slot))
            .Where(entry => !entry.item.IsAir && (type == 0 || entry.item.type == type)).ToArray();
        string total = type == 0 ? "" : $"，{Lang.GetItemNameValue(type)}可取 {items.Where(e => Available(e.item)).Sum(e => (long)e.item.stack)}";
        string slots = string.Join("；", items.Select(e =>
            $"{e.item.AffixName()} ×{e.item.stack}{(Available(e.item) ? "" : "（受保护）")}"));
        return $"{Name}{total}。{(slots.Length == 0 ? "无匹配物品。" : slots)}";
    }

    // Plan against independent item instances. Publish both inventories only after the exact amount fits
    // and authorization is rechecked. The server runs this synchronously with native chest packet handling.
    internal static string? Transfer(Item[] source, int sourceSlots, Item[] destination, int destinationSlots,
        int type, int quantity, Func<bool> mayCommit) =>
        TransferToSlots(source, sourceSlots, destination, destinationSlots, type, quantity, mayCommit, null);

    internal static string? TransferToSlots(Item[] source, int sourceSlots, Item[] destination, int destinationSlots,
        int type, int quantity, Func<bool> mayCommit, IReadOnlySet<int>? reserved)
    {
        if (source.Take(sourceSlots).Where(i => i.type == type && Available(i)).Sum(i => (long)i.stack) < quantity)
            return "可转移数量不足，收藏及未加载物品不参与转移";
        var beforeSource = Snapshot(source, sourceSlots);
        var beforeDestination = Snapshot(destination, destinationSlots);
        var from = beforeSource.Select(slot => slot.Item).ToArray();
        var to = beforeDestination.Select(slot => slot.Item).ToArray();
        int remaining = quantity;
        for (int s = 0; s < from.Length && remaining > 0; s++)
        {
            Item original = from[s];
            if (original.type != type || !Available(original)) continue;
            Item balance = original.Clone();
            int amount = Math.Min(remaining, balance.stack);
            Item moving = balance.Clone();
            if (amount == balance.stack) balance = new Item();
            else ItemLoader.SplitStack(moving, balance, amount);
            if (moving.stack != amount || !SameKind(moving, original) ||
                balance.stack != original.stack - amount || (!balance.IsAir && !SameKind(balance, original)))
                return "物品拆分结果异常";

            for (int d = 0; d < to.Length && !moving.IsAir; d++)
            {
                if (reserved?.Contains(d) == true) continue;
                Item target = to[d];
                if (!SameKind(target, moving) || !Available(target) || target.stack >= target.maxStack) continue;
                Item candidate = target.Clone();
                Item input = moving.Clone();
                if (!SameSavedData(candidate, input) || !ItemLoader.TryStackItems(candidate, input, out int moved)) continue;
                if (moved <= 0 || moved > moving.stack || candidate.stack != target.stack + moved ||
                    candidate.stack > candidate.maxStack ||
                    input.stack != moving.stack - moved || !SameKind(candidate, target) ||
                    (!input.IsAir && !SameKind(input, moving)))
                    return "物品堆叠结果异常";
                to[d] = candidate;
                moving = input;
            }

            for (int d = 0; d < to.Length && !moving.IsAir; d++)
            {
                if (reserved?.Contains(d) == true || !to[d].IsAir) continue;
                if (moving.stack > moving.maxStack) return "物品原堆叠超过上限";
                to[d] = moving;
                moving = new Item();
            }
            if (!moving.IsAir) return NoRoom;
            from[s] = balance;
            remaining -= amount;
        }

        if (remaining != 0 || !mayCommit()) return "提交前授权或宝箱状态已失效";
        if (!Unchanged(source, beforeSource) || !Unchanged(destination, beforeDestination))
            return "提交前库存已变化";
        Array.Copy(from, source, from.Length);
        Array.Copy(to, destination, to.Length);
        return null;
    }

    private readonly record struct SlotState(Item Item, int Type, int Stack, int Prefix, bool Favorited)
    {
        internal SlotState(Item item) : this(item, item.type, item.stack, item.prefix, item.favorited) { }
    }

    private static SlotState[] Snapshot(Item[] inventory, int count) =>
        inventory.Take(count).Select(item => new SlotState(item)).ToArray();

    private static bool Unchanged(Item[] inventory, SlotState[] before)
    {
        for (int i = 0; i < before.Length; i++)
            if (before[i] != new SlotState(inventory[i])) return false;
        return true;
    }

    private static bool SameKind(Item left, Item right) => left.type == right.type && left.prefix == right.prefix;

    internal static bool SameSavedData(Item left, Item right)
    {
        // CanStack alone permits items with different saved mod state unless a mod explicitly opts out.
        using var a = new MemoryStream();
        using var b = new MemoryStream();
        var leftData = ItemIO.Save(left);
        var rightData = ItemIO.Save(right);
        leftData.Remove("stack");
        rightData.Remove("stack");
        TagIO.ToStream(leftData, a, compress: false);
        TagIO.ToStream(rightData, b, compress: false);
        return a.GetBuffer().AsSpan(0, (int)a.Length).SequenceEqual(b.GetBuffer().AsSpan(0, (int)b.Length));
    }
}
