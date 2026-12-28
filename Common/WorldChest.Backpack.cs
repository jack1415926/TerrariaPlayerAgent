using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Terraria;
using Terraria.ModLoader;
using Terraria.ID;

namespace TerrariaPlayerAgent.Common;

internal sealed partial record WorldChest
{
    internal static bool LooseMaterial(Player actor, int slot)
    {
        Item item = actor.inventory[slot];
        return slot is >= 10 and < InventorySlots && slot != actor.selectedItem && Available(item) &&
            item.maxStack > 1 && item.ammo == 0 && item.healLife == 0 && item.healMana == 0 && item.buffType == 0 &&
            item.shoot <= ProjectileID.None && WarehouseLayout.Classify(item) is StockGroup.制作材料 or StockGroup.矿石与金属锭
                or StockGroup.建筑材料 or StockGroup.植物与种子;
    }

    internal static IEnumerable<int> LooseSlots(Player actor) =>
        Enumerable.Range(10, InventorySlots - 10).Where(s => LooseMaterial(actor, s));

    internal int QuickCapacity(Item source)
    {
        if (!Storage.item.Any(i => Available(i) && SameKind(i, source) &&
            SameSavedData(i, source) && ItemLoader.CanStack(i, source))) return 0;
        if (Storage.item.Any(i => i.IsAir)) return source.stack;
        return (int)Math.Min(source.stack, Storage.item.Where(i => Available(i) && SameKind(i, source) &&
            i.stack < i.maxStack && SameSavedData(i, source) && ItemLoader.CanStack(i, source))
            .Sum(i => (long)i.maxStack - i.stack));
    }

    internal static string? SortPack(Player actor, bool keepBuilding, Func<bool> owns)
    {
        Item[] pack = actor.inventory;
        int held = actor.selectedItem;
        int[] slots = Enumerable.Range(10, InventorySlots - 10).Where(s => s != held &&
            (pack[s].IsAir || Available(pack[s]) && (!keepBuilding ||
                pack[s].createTile < TileID.Dirt && pack[s].createWall <= 0 && !pack[s].material))).ToArray();
        var before = Snapshot(pack, InventorySlots);
        Item[] copies = slots.Select(s => pack[s].Clone()).ToArray();
        var staged = slots.Select(s => pack[s]).ToArray();
        for (int d = 0; d < staged.Length; d++)
        {
            Item target = staged[d];
            if (target.IsAir) continue;
            for (int s = d + 1; s < staged.Length && target.stack < target.maxStack; s++)
            {
                Item input = staged[s];
                if (input.IsAir || !SameKind(target, input) || !SameSavedData(target, input) ||
                    !ItemLoader.CanStack(target, input)) continue;
                Item[] from = [input], to = [target];
                int amount = Math.Min(input.stack, target.maxStack - target.stack);
                if (Transfer(from, 1, to, 1, input.type, amount, () => true) is string error) return error;
                staged[d] = target = to[0];
                staged[s] = from[0];
            }
        }
        var order = NativeOrder(actor, staged);
        if (order == null) return "原生排序层不可用，未更改背包";
        if (pack != actor.inventory || held != actor.selectedItem || !Unchanged(pack, before) ||
            slots.Where((s, i) => !Equivalent(copies[i], pack[s])).Any() || !owns()) return "整理前背包或任务状态变化";
        for (int i = 0; i < slots.Length; i++) pack[slots[i]] = staged[order[i]];
        return null;
    }

    // 1.4.4.9 SortInventory and SetupSortingPriorities read the local player. Invoke only
    // the native layer delegates on the AI's slot list. Never set UI glow or global priorities.
    private static int[]? NativeOrder(Player actor, Item[] items)
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic;
        var layers = typeof(Item).Assembly.GetType("Terraria.UI.ItemSorting+ItemSortingLayers");
        if (layers == null) return null;
        string[] names = ("WeaponsMelee WeaponsRanged WeaponsMagic WeaponsMinions WeaponsAssorted WeaponsAmmo " +
            "ToolsPicksaws ToolsHamaxes ToolsPickaxes ToolsAxes ToolsHammers ToolsTerraforming ToolsAmmoLeftovers " +
            "ArmorCombat ArmorVanity ArmorAccessories EquipGrapple EquipMount EquipCart EquipLightPet EquipVanityPet " +
            "PotionsDyes PotionsHairDyes PotionsLife PotionsMana PotionsElixirs PotionsBuffs MiscValuables MiscPainting " +
            "MiscWiring MiscMaterials MiscRopes MiscExtractinator LastMaterials LastTilesImportant LastTilesCommon " +
            "LastNotTrash LastTrash").Split(' ');
        StatModifier[] damage = [actor.GetDamage(DamageClass.Melee), actor.GetDamage(DamageClass.Ranged),
            actor.GetDamage(DamageClass.Magic), actor.GetDamage(DamageClass.Summon)];
        var priority = Enumerable.Range(0, 4).OrderByDescending(i => damage[i].Additive * damage[i].Multiplicative)
            .Select(i => names[i]).Concat(names.Skip(4));
        var left = Enumerable.Range(0, items.Length).Where(i => !items[i].IsAir).ToList();
        var result = new List<int>();
        foreach (string name in priority)
        {
            if (left.Count == 0) break;
            object? layer = layers.GetField(name, flags | BindingFlags.Static)?.GetValue(null);
            if (layer?.GetType().GetField("SortingMethod", flags | BindingFlags.Instance)?.GetValue(layer)
                is not Delegate sort || sort.DynamicInvoke(layer, items, left) is not List<int> sorted) return null;
            result.AddRange(sorted);
        }
        result.AddRange(Enumerable.Range(0, items.Length).Where(i => items[i].IsAir));
        return result.Order().SequenceEqual(Enumerable.Range(0, items.Length)) ? result.ToArray() : null;
    }
}
