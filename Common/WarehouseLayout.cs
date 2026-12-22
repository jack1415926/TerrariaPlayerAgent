using System;
using System.Collections.Generic;
using System.Linq;
using Terraria;
using Terraria.ID;

namespace TerrariaPlayerAgent.Common;

internal enum StockGroup
{
    矿石与金属锭, 建筑材料, 植物与种子, 制作材料, 武器, 工具, 护甲, 饰品, 消耗品, 弹药, 钓鱼用品, 家具与设施, 特殊物品, 未分类
}

internal static class WarehouseLayout
{
    // Primary use wins over incidental damage, consumability and recipe membership.
    internal static StockGroup Classify(Item i)
    {
        int tile = i.createTile;
        if (i.questItem || ItemID.Sets.SortingPriorityBossSpawns[i.type] >= 0) return StockGroup.特殊物品;
        if (i.fishingPole > 0 || i.bait > 0) return StockGroup.钓鱼用品;
        if (i.pick > 0 || i.axe > 0 || i.hammer > 0 || i.type == ItemID.BugNet) return StockGroup.工具;
        if (i.accessory) return StockGroup.饰品;
        if (i.headSlot >= 0 || i.bodySlot >= 0 || i.legSlot >= 0) return StockGroup.护甲;
        if (i.ammo > 0 && !i.notAmmo) return StockGroup.弹药;
        if (i.damage > 0) return StockGroup.武器;
        if (tile >= 0 && (TileID.Sets.Ore[tile] || tile == TileID.MetalBars)) return StockGroup.矿石与金属锭;
        if (tile is TileID.ImmatureHerbs or TileID.Saplings || ItemID.Sets.GrassSeeds[i.type] ||
            i.type is ItemID.Daybloom or ItemID.Moonglow or ItemID.Blinkroot or ItemID.Deathweed or
                ItemID.Waterleaf or ItemID.Fireblossom or ItemID.Shiverthorn) return StockGroup.植物与种子;
        if (tile >= 0 && (FacilityMemory.Station(tile) ||
            Main.tileFrameImportant[tile] && !Main.tileSolid[tile] && !TileID.Sets.Platforms[tile])) return StockGroup.家具与设施;
        if (tile >= 0 || i.createWall > 0) return StockGroup.建筑材料;
        if (i.healLife > 0 || i.healMana > 0 || i.buffType > 0) return StockGroup.消耗品;
        if (i.material) return StockGroup.制作材料;
        return i.consumable ? StockGroup.消耗品 : StockGroup.未分类;
    }

    internal sealed record Stack(int Slot, int Type, int Count, StockGroup Group, bool Fixed);
    internal sealed record View(int Capacity, Stack[] Items)
    {
        internal int Free => Capacity - Items.Length;
        internal int Usable => Capacity - Items.Count(i => i.Fixed);
    }
    internal sealed record Move(int From, int Slot, int To);

    // Keep a group together when one bin can fit it. Prefer a dedicated bin among
    // those that fit. Larger groups still span bins, keeping existing stacks up to quota.
    internal static List<Move> Plan(View[] bins)
    {
        int[] room = bins.Select(b => b.Usable).ToArray();
        var result = new List<Move>();
        var groups = bins.SelectMany((b, n) => b.Items.Where(i => !i.Fixed).Select(i => (Bin: n, Item: i)))
            .GroupBy(x => x.Item.Group).OrderByDescending(g => g.Count()).ThenBy(g => g.Key);
        foreach (var group in groups)
        {
            var here = group.ToLookup(x => x.Bin, x => x.Item);
            int groupSize = group.Count(), left = groupSize;
            var quota = new int[bins.Length];
            foreach (int n in Enumerable.Range(0, bins.Length).Where(n => room[n] > 0)
                .OrderByDescending(n => room[n] >= groupSize)
                .ThenByDescending(n => room[n] == bins[n].Usable)
                .ThenByDescending(n => Math.Min(room[n], here[n].Count()))
                .ThenByDescending(n => room[n]))
            {
                quota[n] = Math.Min(left, room[n]);
                left -= quota[n];
                room[n] -= quota[n];
                if (left == 0) break;
            }
            var targets = new Queue<int>();
            for (int n = 0; n < bins.Length; n++)
                for (int k = here[n].Count(); k < quota[n]; k++) targets.Enqueue(n);
            for (int n = 0; n < bins.Length; n++)
                foreach (var item in here[n].OrderByDescending(i => i.Count).Skip(quota[n]))
                    result.Add(new(n, item.Slot, targets.Dequeue()));
        }
        return result;
    }

    internal static int ExtraBins(View[] bins)
    {
        int capacity = bins.Max(b => b.Capacity);
        // Reserve a dedicated bin only for categories occupying at least a fifth of a chest.
        int wanted = bins.SelectMany(b => b.Items).Where(i => !i.Fixed).GroupBy(i => i.Group)
            .Sum(g => g.Count() / capacity + (g.Count() % capacity >= Math.Max(2, capacity / 5) ? 1 : 0));
        return Math.Max(0, wanted - bins.Count(b => b.Usable > 0));
    }

    internal static string Label(View bin)
    {
        var groups = bin.Items.GroupBy(i => i.Group).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).ToArray();
        return groups.Length switch
        {
            0 => "空箱",
            1 => groups[0].Key.ToString(),
            2 => $"{groups[0].Key}和{groups[1].Key}",
            _ => $"{groups[0].Key}等"
        };
    }
}
