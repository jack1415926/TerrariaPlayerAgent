using System;
using System.Collections.Generic;
using System.Linq;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.ModLoader.Default;
using Terraria.ModLoader.IO;
using Terraria.UI;

namespace TerrariaPlayerAgent.Common;

// Generic adapter over tModLoader's public AccessorySlotLoader / ModAccessorySlotPlayer API.
// Covers WingSlotExtraSlot, FargowiltasSouls EModeAccessorySlot, and any future ModAccessorySlot
// with zero mod-specific hardcoding, plus lossless profile persistence across mod toggles.
internal static class ModAccessorySlots
{
    internal const int SlotBase = 100;

    internal readonly record struct FunctionalSlotEntry(
        int VirtualSlot,
        int ModSlotType,
        string FullName,
        string Name,
        Item Item,
        bool Enabled);

    internal static bool IsModSlot(int virtualSlot) => virtualSlot >= SlotBase;
    internal static int ToVirtualSlot(int modSlotType) => SlotBase + modSlotType;
    internal static int ToModSlotType(int virtualSlot) => virtualSlot - SlotBase;

    internal static int LoadedSlotCount
    {
        get
        {
            try { return ModContent.GetContent<ModAccessorySlot>().Count(); }
            catch { return 0; }
        }
    }

    private static bool TryGetLoader(out AccessorySlotLoader? loader)
    {
        try
        {
            loader = LoaderManager.Get<AccessorySlotLoader>();
            return loader != null && LoadedSlotCount > 0;
        }
        catch
        {
            loader = null;
            return false;
        }
    }

    private static bool TryGetSlotPlayer(Player actor, out ModAccessorySlotPlayer? modPlayer)
    {
        modPlayer = null;
        if (actor == null) return false;
        try { return actor.TryGetModPlayer(out modPlayer) && modPlayer != null && modPlayer.SlotCount > 0; }
        catch { return false; }
    }

    internal static FunctionalSlotEntry[] Enumerate(Player actor, bool enabledOnly = true)
    {
        if (!TryGetLoader(out var loader) || loader == null || !TryGetSlotPlayer(actor, out var modPlayer) || modPlayer == null)
            return [];

        int count = Math.Min(LoadedSlotCount, modPlayer.SlotCount);
        var list = new List<FunctionalSlotEntry>(count);
        for (int i = 0; i < count; i++)
        {
            bool enabled;
            try { enabled = loader.ModdedIsItemSlotUnlockedAndUsable(i, actor); }
            catch { enabled = false; }
            // A broken availability check blocks equipping, but must not hide saved items.
            if (enabledOnly && !enabled) continue;
            try
            {
                var slot = loader.Get(i, actor);
                if (slot?.FunctionalItem is not Item item) continue;
                list.Add(new FunctionalSlotEntry(ToVirtualSlot(i), i, slot.FullName, slot.Name, item, enabled));
            }
            catch when (enabledOnly) { continue; }
        }
        return list.ToArray();
    }

    // Empty is safe for display only. Writes require a successful read and the same live item.
    internal static Item GetFunctionalItem(Player actor, int virtualSlot) =>
        ReadFunctionalItem(actor, virtualSlot) ?? new Item();

    private static Item? ReadFunctionalItem(Player actor, int virtualSlot)
    {
        if (!IsModSlot(virtualSlot) || !TryGetLoader(out var loader) || loader == null ||
            !TryGetSlotPlayer(actor, out var modPlayer) || modPlayer == null)
            return null;
        int type = ToModSlotType(virtualSlot);
        if (type < 0 || type >= Math.Min(LoadedSlotCount, modPlayer.SlotCount)) return null;
        try { return loader.Get(type, actor)?.FunctionalItem; }
        catch { return null; }
    }

    private static bool TrySetFunctionalItem(Player actor, int virtualSlot, Item item, Item? expected = null)
    {
        if (!IsModSlot(virtualSlot) || !TryGetLoader(out var loader) || loader == null ||
            !TryGetSlotPlayer(actor, out var modPlayer) || modPlayer == null)
            return false;
        int type = ToModSlotType(virtualSlot);
        if (type < 0 || type >= Math.Min(LoadedSlotCount, modPlayer.SlotCount)) return false;
        try
        {
            ModAccessorySlot? slot = loader.Get(type, actor);
            if (slot?.FunctionalItem is not Item current) return false;
            // Restore only into empty slots. A failed restore stays in the existing overflow list.
            if (expected == null ? !current.IsAir : !ReferenceEquals(current, expected) || current.favorited)
                return false;
            slot.FunctionalItem = item;
            return true;
        }
        catch
        {
            return false;
        }
    }

    internal static string SlotLabel(Player actor, int virtualSlot)
    {
        if (!IsModSlot(virtualSlot)) return $"装备槽 {virtualSlot}";
        int type = ToModSlotType(virtualSlot);
        if (TryGetLoader(out var loader) && loader != null && type >= 0 && type < LoadedSlotCount)
        {
            try
            {
                ModAccessorySlot? slot = loader.Get(type, actor);
                if (slot != null && !string.IsNullOrWhiteSpace(slot.Name))
                    return $"扩展饰品槽 {slot.Name}（#{virtualSlot}）";
            }
            catch { }
        }
        return $"扩展饰品槽 #{virtualSlot}";
    }

    internal static bool ConflictsWithModSlots(Player actor, Item item, int ignoreVirtualSlot)
    {
        bool allowMultiWings = ModCompatRegistry.AllowMultipleWings();
        foreach (var entry in Enumerate(actor, enabledOnly: true))
        {
            if (entry.VirtualSlot == ignoreVirtualSlot || entry.Item.IsAir) continue;
            if (entry.Item.type == item.type) return true;
            if (!allowMultiWings && entry.Item.wingSlot > 0 && item.wingSlot > 0) return true;
            try
            {
                if (!ItemLoader.CanAccessoryBeEquippedWith(actor, entry.Item, item)) return true;
            }
            catch { return true; }
        }
        return false;
    }

    internal static bool CanEquip(Player actor, Item item, int virtualSlot)
    {
        if (!IsModSlot(virtualSlot) || !item.accessory || item.vanity || item.maxStack != 1) return false;
        if (item.expertOnly && !Main.expertMode || item.master && !Main.masterMode) return false;
        if (!TryGetLoader(out var loader) || loader == null || !TryGetSlotPlayer(actor, out var modPlayer) || modPlayer == null)
            return false;

        int type = ToModSlotType(virtualSlot);
        if (type < 0 || type >= Math.Min(LoadedSlotCount, modPlayer.SlotCount)) return false;

        try
        {
            if (!loader.ModdedIsItemSlotUnlockedAndUsable(type, actor)) return false;
            if (!loader.CanPlayerAcceptItem(actor, type, item, ItemSlot.Context.ModdedAccessorySlot)) return false;
            if (!ItemLoader.CanEquipAccessory(actor, item, type, modded: true)) return false;
            if (loader.IsAccessoryInConflict(actor, item, type, ItemSlot.Context.ModdedAccessorySlot)) return false;
        }
        catch
        {
            return false;
        }

        bool allowMultiWings = ModCompatRegistry.AllowMultipleWings();
        for (int i = 3; i < 10; i++)
        {
            Item worn = actor.armor[i];
            if (worn.IsAir) continue;
            if (worn.type == item.type) return false;
            if (!allowMultiWings && worn.wingSlot > 0 && item.wingSlot > 0) return false;
            if (!ItemLoader.CanAccessoryBeEquippedWith(actor, worn, item)) return false;
        }
        return !ConflictsWithModSlots(actor, item, virtualSlot);
    }

    internal static bool IsSpecializedSlot(Player actor, int modSlotType)
    {
        if (!TryGetLoader(out var loader) || loader == null) return false;
        try
        {
            Item probe = ContentSamples.ItemsByType.TryGetValue(ItemID.Shackle, out Item? sample)
                ? sample
                : new Item(ItemID.Shackle);
            return !loader.CanPlayerAcceptItem(actor, modSlotType, probe, ItemSlot.Context.ModdedAccessorySlot);
        }
        catch
        {
            return false;
        }
    }

    internal static int ChooseModDestination(Player actor, Item item, bool specializedOnly, bool emptyOnly)
    {
        foreach (var entry in Enumerate(actor, enabledOnly: true))
        {
            if (entry.Item.favorited) continue;
            if (emptyOnly && !entry.Item.IsAir) continue;
            if (!CanEquip(actor, item, entry.VirtualSlot)) continue;
            bool specialized = IsSpecializedSlot(actor, entry.ModSlotType);
            if (specializedOnly && !specialized) continue;
            if (!specializedOnly && specialized) continue;
            return entry.VirtualSlot;
        }
        return -1;
    }

    internal static bool TrySwapWithInventory(Player actor, int inventorySlot, int virtualSlot, Item expected)
    {
        if (inventorySlot is < 0 or >= WorldChest.InventorySlots || !IsModSlot(virtualSlot) ||
            expected.stack != 1 || !WorldChest.Available(expected) ||
            !ReferenceEquals(actor.inventory[inventorySlot], expected))
            return false;

        Item? current = ReadFunctionalItem(actor, virtualSlot);
        if (current == null || current.favorited || !CanEquip(actor, expected, virtualSlot)) return false;
        if (!ReferenceEquals(actor.inventory[inventorySlot], expected) || expected.stack != 1 ||
            !WorldChest.Available(expected) || !TrySetFunctionalItem(actor, virtualSlot, expected, current)) return false;
        actor.inventory[inventorySlot] = current;
        return true;
    }

    internal static bool TryRemoveToInventory(Player actor, int virtualSlot)
    {
        if (!IsModSlot(virtualSlot)) return false;
        Item? current = ReadFunctionalItem(actor, virtualSlot);
        if (current == null || !WorldChest.Available(current)) return false;
        int empty = Array.FindIndex(actor.inventory, 0, WorldChest.InventorySlots, item => item.IsAir);
        if (empty < 0) return false;
        if (!TrySetFunctionalItem(actor, virtualSlot, new Item(), current)) return false;
        actor.inventory[empty] = current;
        return true;
    }

    internal static List<TagCompound> CaptureTag(Player actor, IReadOnlyList<TagCompound>? existingOverflow)
    {
        var saved = new List<TagCompound>();
        foreach (var entry in Enumerate(actor, enabledOnly: false))
        {
            if (entry.Item.IsAir) continue;
            saved.Add(new TagCompound
            {
                ["slot"] = entry.FullName,
                ["item"] = ItemIO.Save(entry.Item)
            });
        }
        if (existingOverflow != null)
        {
            foreach (TagCompound pending in existingOverflow)
                saved.Add((TagCompound)pending.Clone());
        }
        return saved;
    }

    internal static void RestoreTag(
        Player actor,
        IList<TagCompound> entries,
        List<TagCompound> remainingOverflow,
        out int restoredToSlots,
        out int returnedToBag)
    {
        remainingOverflow.Clear();
        restoredToSlots = 0;
        returnedToBag = 0;
        if (entries.Count == 0) return;

        var slotLookup = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var slot in Enumerate(actor, enabledOnly: false))
            slotLookup.TryAdd(slot.FullName, slot.VirtualSlot);

        var loadedItems = new Item[entries.Count];
        var records = new SavedModSlotRecord[entries.Count];
        for (int i = 0; i < entries.Count; i++)
        {
            TagCompound raw = entries[i];
            try
            {
                string fullName = raw.ContainsKey("slot") ? raw.GetString("slot") : "";
                Item item = ItemIO.Load(raw.GetCompound("item"));
                loadedItems[i] = item;
                records[i] = new SavedModSlotRecord(fullName, item.IsAir || item.ModItem is UnloadedItem, i);
            }
            catch (Exception)
            {
                // One incompatible ModItem must not discard the rest of the saved slots.
                loadedItems[i] = new Item();
                records[i] = new SavedModSlotRecord("", true, i);
            }
        }

        var emptyBag = new List<int>();
        for (int i = 0; i < WorldChest.InventorySlots; i++)
            if (actor.inventory[i].IsAir) emptyBag.Add(i);

        var decisions = ModCompatLogic.PlanModSlotRestore(records, slotLookup.Keys.ToHashSet(StringComparer.Ordinal), emptyBag);
        foreach (var d in decisions)
        {
            Item item = loadedItems[d.SourceIndex];
            switch (d.Action)
            {
                case ModSlotRestoreAction.RestoreToModSlot when slotLookup.TryGetValue(d.SlotFullName, out int vSlot) &&
                    TrySetFunctionalItem(actor, vSlot, item):
                    restoredToSlots++;
                    break;
                case ModSlotRestoreAction.ReturnToInventory when d.InventorySlot is >= 0 and < WorldChest.InventorySlots &&
                    actor.inventory[d.InventorySlot].IsAir:
                    actor.inventory[d.InventorySlot] = item;
                    returnedToBag++;
                    break;
                default:
                    remainingOverflow.Add((TagCompound)entries[d.SourceIndex].Clone());
                    break;
            }
        }
    }
}
