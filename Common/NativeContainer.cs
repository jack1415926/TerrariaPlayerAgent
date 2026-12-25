using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace TerrariaPlayerAgent.Common;

internal static class NativeContainer
{
    internal const int MaxOpenQuantity = 99;

    internal sealed record RewardEntry(int Type, int Prefix, string Name, int Stack);

    internal sealed record OpenOnceResult(
        bool Succeeded,
        int Consumed,
        RewardEntry[] Received,
        RewardEntry[] Overflow,
        string? FailureReason);

    private static readonly MethodInfo? OpenLegacyPresentMethod =
        typeof(Player).GetMethod("OpenLegacyPresent", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
    private static readonly MethodInfo? RightClickCallHooksMethod =
        typeof(ItemLoader).GetMethod("RightClickCallHooks", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);

    internal static bool IsStandardContainer(Item item)
    {
        if (item == null || item.IsAir || item.type <= ItemID.None) return false;
        if (NativeSummon.IsBossOrEventTriggerItem(item)) return false;
        int type = item.type;
        if (ItemID.Sets.BossBag[type] || ItemID.Sets.IsFishingCrate[type] || ItemID.Sets.OpenableBag[type])
            return true;
        if (type is ItemID.BluePresent or ItemID.GreenPresent or ItemID.YellowPresent)
            return true;
        if (!ItemLoader.CanRightClick(item)) return false;
        if (Main.ItemDropsDB != null && Main.ItemDropsDB.GetRulesForItemID(type).Count > 0)
            return true;
        return item.ModItem != null;
    }

    internal static string? CannotOpen(Player actor, Item item)
    {
        if (actor.dead || !WorldChest.Available(item)) return "角色或未收藏物品不可用";
        if (!IsStandardContainer(item)) return $"{item.Name} 不属于受支持的原生右键开启容器";
        if (item.type == ItemID.LockBox && !HasKey(actor, ItemID.GoldenKey))
            return "打开金锁盒需要金钥匙";
        if (item.type == ItemID.ObsidianLockbox && !actor.HasItemInInventoryOrOpenVoidBag(ItemID.ShadowKey))
            return "打开暗影锁盒需要暗影钥匙";
        return null;
    }

    private static bool HasKey(Player actor, int keyType)
    {
        for (int i = 0; i < 58; i++)
        {
            if (actor.inventory[i] is { IsAir: false } slot && slot.type == keyType && slot.stack > 0)
                return true;
        }
        return actor.HasItemInInventoryOrOpenVoidBag(keyType);
    }

    internal static int FindSlot(Player actor, int itemType, Item? preferredInstance = null)
    {
        if (preferredInstance != null)
        {
            int exact = Array.IndexOf(actor.inventory, preferredInstance, 0, WorldChest.InventorySlots);
            if (exact >= 0 && WorldChest.Available(actor.inventory[exact]) && actor.inventory[exact].type == itemType)
                return exact;
        }
        for (int i = 0; i < WorldChest.InventorySlots; i++)
        {
            if (WorldChest.Available(actor.inventory[i]) && actor.inventory[i].type == itemType)
                return i;
        }
        return -1;
    }

    internal static OpenOnceResult OpenOne(Player actor, int slot)
    {
        if (slot is < 0 or >= WorldChest.InventorySlots)
            return new(false, 0, [], [], "无效的背包槽位");
        Item item = actor.inventory[slot];
        if (CannotOpen(actor, item) is { } reason)
            return new(false, 0, [], [], reason);

        int type = item.type;
        int beforeStack = item.stack;
        bool hasDropRules = Main.ItemDropsDB != null && Main.ItemDropsDB.GetRulesForItemID(type).Count > 0;

        // Snapshot ground items and inventory before invoking native open routines so every
        // spawned drop and direct inventory addition is attributed strictly from real game state.
        var groundBefore = new (Item? Ref, int Type, int Stack)[Main.maxItems];
        for (int i = 0; i < Main.maxItems; i++)
        {
            Item g = Main.item[i];
            groundBefore[i] = g is { active: true, IsAir: false } ? (g, g.type, g.stack) : (null, 0, 0);
        }
        var invBefore = SnapshotInventory(actor);

        if (hasDropRules || ItemID.Sets.BossBag[type] || ItemID.Sets.IsFishingCrate[type] ||
            ItemID.Sets.OpenableBag[type] || type is ItemID.BluePresent or ItemID.GreenPresent or ItemID.YellowPresent)
        {
            if (!InvokeVanillaOpen(actor, type))
                return new(false, 0, [], [], "未满足原生容器开启前置条件");
            InvokeRightClickHooks(item, actor);
        }
        else
        {
            InvokeRightClickHooks(item, actor);
        }

        if (ItemLoader.ConsumeItem(item, actor))
        {
            item.stack--;
            if (item.stack <= 0) item.TurnToAir();
        }

        int afterStack = ReferenceEquals(actor.inventory[slot], item) && !item.IsAir && item.type == type ? item.stack : 0;
        int consumed = Math.Max(0, beforeStack - afterStack);

        var received = new List<RewardEntry>();
        var overflow = new List<RewardEntry>();

        // 1) Detect rewards directly inserted into inventory by custom ModItem.RightClick hooks.
        var invAfterDirect = SnapshotInventory(actor);
        foreach (var delta in DiffInventory(invBefore, invAfterDirect, excludeType: type))
            received.Add(delta);

        // 2) Detect rewards spawned on the ground by native QuickSpawnItem / DropFromItem / NewItem,
        // then collect them via native Player.GetItem so stack limits, prefixes, mod data and ground overflow are preserved.
        for (int i = 0; i < Main.maxItems; i++)
        {
            Item ground = Main.item[i];
            if (ground is not { active: true, IsAir: false } || ground.stack <= 0) continue;
            var prev = groundBefore[i];
            int spawnedStack;
            if (prev.Ref == null || !ReferenceEquals(prev.Ref, ground) || prev.Type != ground.type)
                spawnedStack = ground.stack;
            else if (ground.stack > prev.Stack)
                spawnedStack = ground.stack - prev.Stack;
            else
                continue;

            int rewardType = ground.type;
            int rewardPrefix = ground.prefix;
            string rewardName = ground.AffixName();

            Item toPickup = ground.Clone();
            toPickup.stack = spawnedStack;
            bool splitExisting = prev.Ref != null && ReferenceEquals(prev.Ref, ground) && prev.Type == ground.type && prev.Stack > 0;
            if (splitExisting)
                ground.stack = prev.Stack;

            Item remainder = actor.GetItem(actor.whoAmI, toPickup, GetItemSettings.PickupItemFromWorld);
            int leftover = remainder is { IsAir: false, stack: > 0 } ? remainder.stack : 0;
            int taken = Math.Max(0, spawnedStack - leftover);

            if (taken > 0)
                received.Add(new RewardEntry(rewardType, rewardPrefix, rewardName, taken));

            if (leftover > 0)
            {
                overflow.Add(new RewardEntry(rewardType, rewardPrefix, rewardName, leftover));
                if (splitExisting)
                {
                    ground.stack = prev.Stack + leftover;
                }
                else
                {
                    remainder.active = true;
                    remainder.position = actor.Center;
                    Main.item[i] = remainder;
                }
                NetMessage.SendData(MessageID.SyncItem, number: i);
            }
            else if (!splitExisting)
            {
                Main.item[i] = new Item();
                NetMessage.SendData(MessageID.SyncItem, number: i);
            }
        }

        return new OpenOnceResult(
            consumed > 0 || received.Count > 0 || overflow.Count > 0,
            consumed,
            MergeRewards(received),
            MergeRewards(overflow),
            consumed == 0 && received.Count == 0 && overflow.Count == 0 ? "开启后未产生消耗或奖励" : null);
    }

    private static bool InvokeVanillaOpen(Player actor, int type)
    {
        if (ItemID.Sets.BossBag[type]) { actor.OpenBossBag(type); return true; }
        if (ItemID.Sets.IsFishingCrate[type]) { actor.OpenFishingCrate(type); return true; }
        switch (type)
        {
            case ItemID.HerbBag: actor.OpenHerbBag(type); return true;
            case ItemID.CanOfWorms: actor.OpenCanofWorms(type); return true;
            case ItemID.Oyster: actor.OpenOyster(type); return true;
            case ItemID.GoodieBag: actor.OpenGoodieBag(type); return true;
            case ItemID.LockBox:
                if (!actor.ConsumeItem(ItemID.GoldenKey, false, true)) return false;
                actor.OpenLockBox(type);
                return true;
            case ItemID.ObsidianLockbox:
                if (!actor.HasItemInInventoryOrOpenVoidBag(ItemID.ShadowKey)) return false;
                actor.OpenShadowLockbox(type);
                return true;
            case ItemID.Present: actor.OpenPresent(type); return true;
            case ItemID.BluePresent or ItemID.GreenPresent or ItemID.YellowPresent:
                if (OpenLegacyPresentMethod != null) OpenLegacyPresentMethod.Invoke(actor, [type]);
                else actor.DropFromItem(type);
                return true;
            default:
                actor.DropFromItem(type);
                return true;
        }
    }

    private static void InvokeRightClickHooks(Item item, Player actor)
    {
        if (RightClickCallHooksMethod != null)
            RightClickCallHooksMethod.Invoke(null, [item, actor]);
        else
            item.ModItem?.RightClick(actor);
    }

    private static Dictionary<(int Type, int Prefix), (string Name, int Stack)> SnapshotInventory(Player actor)
    {
        var map = new Dictionary<(int, int), (string, int)>();
        for (int i = 0; i < 58; i++)
        {
            Item it = actor.inventory[i];
            if (it == null || it.IsAir || it.stack <= 0) continue;
            var key = (it.type, (int)it.prefix);
            if (map.TryGetValue(key, out var existing))
                map[key] = (existing.Item1, existing.Item2 + it.stack);
            else
                map[key] = (it.AffixName(), it.stack);
        }
        return map;
    }

    private static IEnumerable<RewardEntry> DiffInventory(
        Dictionary<(int Type, int Prefix), (string Name, int Stack)> before,
        Dictionary<(int Type, int Prefix), (string Name, int Stack)> after,
        int excludeType)
    {
        foreach (var kv in after)
        {
            if (kv.Key.Type == excludeType) continue;
            int prev = before.TryGetValue(kv.Key, out var old) ? old.Stack : 0;
            int diff = kv.Value.Stack - prev;
            if (diff > 0)
                yield return new RewardEntry(kv.Key.Type, kv.Key.Prefix, kv.Value.Name, diff);
        }
    }

    internal static RewardEntry[] MergeRewards(IEnumerable<RewardEntry> entries)
    {
        var merged = new Dictionary<(int Type, int Prefix), RewardEntry>();
        foreach (var e in entries)
        {
            var key = (e.Type, e.Prefix);
            if (merged.TryGetValue(key, out var existing))
                merged[key] = existing with { Stack = existing.Stack + e.Stack };
            else
                merged[key] = e;
        }
        return merged.Values.ToArray();
    }

    internal static string FormatRewards(RewardEntry[] entries) => entries.Length == 0
        ? "无"
        : string.Join("、", entries.Select(e => e.Stack > 1 ? $"{e.Name}×{e.Stack}" : e.Name));
}
