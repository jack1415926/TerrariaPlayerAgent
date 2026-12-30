using System.Reflection;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader.IO;

namespace TerrariaPlayerAgent.GameplaySelfCheck;

internal sealed partial class GameplayFixture
{
    internal void RunCompat()
    {
        var registryType = asm.GetType("TerrariaPlayerAgent.Common.ModCompatRegistry")!;
        var modSlotsType = asm.GetType("TerrariaPlayerAgent.Common.ModAccessorySlots")!;
        var progCatalogType = asm.GetType("TerrariaPlayerAgent.Common.ModProgressionCatalog")!;
        var progEntryType = asm.GetType("TerrariaPlayerAgent.Common.ModProgressionEntry")!;
        var survivalEquipType = asm.GetType("TerrariaPlayerAgent.Common.SurvivalEquipment")!;
        var growthAdvisorType = asm.GetType("TerrariaPlayerAgent.Common.GrowthAdvisor")!;
        var profileType = asm.GetType("TerrariaPlayerAgent.Common.MultiplayerProfile")!;
        var magicNetType = asm.GetType("TerrariaPlayerAgent.Common.MagicNetwork")!;

        var find = asm.GetType("TerrariaPlayerAgent.Common.NativeMethods")!.GetMethod("Find", all)!;
        object? Probe(string name, Type result, params Type[] parameters) =>
            find.Invoke(null, [typeof(Player), name, BindingFlags.Instance, result, parameters]);
        Check(Probe("LaunchMinecartHook", typeof(void), typeof(int), typeof(int)) != null &&
            Probe("LaunchMinecartHook", typeof(bool), typeof(int), typeof(int)) == null &&
            Probe("LaunchMinecartHook", typeof(void), typeof(short), typeof(int)) == null &&
            Probe("MissingNativeHelper", typeof(void)) == null,
            "Native helper lookup requires exact arguments and return type, missing is unavailable");

        // 1. Registry fail-closed behavior in pure vanilla headless runtime
        string summary = (string)registryType.GetMethod("DescribeSummary", all)!.Invoke(null, null)!;
        Check(summary.Contains("纯原版兼容模式", StringComparison.Ordinal),
            $"Headless vanilla summary should report pure vanilla mode, got: {summary}");

        object?[] magicArgs = [null, null];
        bool magicOk = (bool)registryType.GetMethod("TryGetMagicStorage", all)!.Invoke(null, magicArgs)!;
        Check(!magicOk && ((string)magicArgs[1]!).Contains("未启用魔法存储", StringComparison.Ordinal),
            "TryGetMagicStorage should fail closed when MagicStorage is absent");

        // 2. ModAccessorySlots headless safety & slot namespace checks
        Check((int)modSlotsType.GetProperty("LoadedSlotCount", all)!.GetValue(null)! == 0,
            "LoadedSlotCount should safely return 0 when LoaderManager is uninitialized");
        Check((bool)modSlotsType.GetMethod("IsModSlot", all)!.Invoke(null, [100])!,
            "Virtual slot 100 should be recognized as mod slot");
        Check(!(bool)modSlotsType.GetMethod("IsModSlot", all)!.Invoke(null, [9])!,
            "Vanilla slot 9 should not be treated as mod slot");

        var actor = new Player { whoAmI = 254, active = true, dead = false, statLife = 200, statLifeMax = 200, statLifeMax2 = 200 };
        for (int i = 0; i < actor.inventory.Length; i++) actor.inventory[i] = new Item();
        for (int i = 0; i < actor.armor.Length; i++) actor.armor[i] = new Item();
        for (int i = 0; i < actor.miscEquips.Length; i++) actor.miscEquips[i] = new Item();

        Array enumerated = (Array)modSlotsType.GetMethod("Enumerate", all)!.Invoke(null, [actor, true])!;
        Check(enumerated.Length == 0, "Enumerate should return empty safely without ModAccessorySlotPlayer");

        // 3. SurvivalEquipment.SlotItem + wing priority in AccessoryUpgrade
        var wings = new Item();
        wings.SetDefaults(ItemID.AngelWings);
        actor.inventory[4] = wings;
        int accIdx = (int)survivalEquipType.GetMethod("AccessoryUpgrade", all)!.Invoke(null, [actor, true])!;
        Check(accIdx == 4, $"AccessoryUpgrade(travel=true) should pick wings when wingsLogic==0, got {accIdx}");

        int dest = (int)survivalEquipType.GetMethod("Destination", all)!.Invoke(null, [actor, wings, null])!;
        Check(dest is >= 3 and < 10, $"Without mod slots, wings destination should be vanilla accessory slot, got {dest}");
        Check(!(bool)modSlotsType.GetMethod("TrySwapWithInventory", all)!.Invoke(null, [actor, 4, 100, wings])! &&
            ReferenceEquals(actor.inventory[4], wings), "Unreadable extension slot must not consume inventory");

        bool wornOk = (bool)survivalEquipType.GetMethod("TryWear", all)!.Invoke(null, [actor, 4, dest, wings])!;
        Check(wornOk && ReferenceEquals(survivalEquipType.GetMethod("SlotItem", all)!.Invoke(null, [actor, dest]), wings),
            "TryWear + SlotItem should match equipped wings");

        // 4. Lossless ModAccessorySlot persistence across mod unload (concrete item returned to bag / overflow preserved)
        var savedModSlots = new List<TagCompound>
        {
            new()
            {
                ["slot"] = "WingSlotExtra/WingSlotExtraSlot",
                ["item"] = ItemIO.Save(new Item(ItemID.DemonWings))
            }
        };
        var overflow = new List<TagCompound>();
        object?[] restoreArgs = [actor, savedModSlots, overflow, 0, 0];
        modSlotsType.GetMethod("RestoreTag", all)!.Invoke(null, restoreArgs);
        int restored = (int)restoreArgs[3]!;
        int returned = (int)restoreArgs[4]!;
        Check(restored == 0 && returned == 1 && overflow.Count == 0 &&
            actor.inventory.Take(50).Any(i => i.type == ItemID.DemonWings),
            $"Unloaded mod slot with concrete wings should return to inventory (restored={restored}, returned={returned}, overflow={overflow.Count})");

        var damaged = new TagCompound { ["slot"] = "Broken/Slot", ["item"] = "incompatible data" };
        var mixed = new List<TagCompound> { damaged, savedModSlots[0] };
        actor.inventory[Array.FindIndex(actor.inventory, i => i.type == ItemID.DemonWings)] = new Item();
        object?[] mixedArgs = [actor, mixed, overflow, 0, 0];
        modSlotsType.GetMethod("RestoreTag", all)!.Invoke(null, mixedArgs);
        Check((int)mixedArgs[4]! == 1 && actor.inventory.Count(i => i.type == ItemID.DemonWings) == 1 &&
            overflow.Count == 1 && overflow[0].GetString("item") == "incompatible data",
            "Incompatible slot remains recoverable while the next item restores exactly once");

        // Fill inventory completely -> item must be preserved in overflow and re-emitted on CaptureTag
        for (int i = 0; i < 50; i++) actor.inventory[i] = new Item(ItemID.DirtBlock);
        var overflowFull = new List<TagCompound>();
        object?[] fullArgs = [actor, savedModSlots, overflowFull, 0, 0];
        modSlotsType.GetMethod("RestoreTag", all)!.Invoke(null, fullArgs);
        Check((int)fullArgs[4]! == 0 && overflowFull.Count == 1,
            "When inventory is full, missing mod slot item must be kept in overflow");
        var recaptured = (List<TagCompound>)modSlotsType.GetMethod("CaptureTag", all)!.Invoke(null, [actor, overflowFull])!;
        Check(recaptured.Count == 1 && recaptured[0].GetString("slot") == "WingSlotExtra/WingSlotExtraSlot",
            "CaptureTag must carry forward unrestored overflow entries without loss");

        // 5. GrowthAdvisor incorporates ModProgressionCatalog entries cleanly and reverts on Unload
        var entriesList = (System.Collections.IList)progCatalogType.GetField("Entries", all)!.GetValue(null)!;
        entriesList.Clear();
        try
        {
            entriesList.Add(Activator.CreateInstance(progEntryType, [
                "FargowiltasSouls DeviBoss", "FargowiltasSouls", "戴维安特", 6.9f,
                true, false, false, new[] { 9991 }, Array.Empty<int>(),
                (Func<bool>)(() => true), (Func<bool>)(() => true)
            ])!);
            entriesList.Add(Activator.CreateInstance(progEntryType, [
                "FargowiltasSouls AbomBoss", "FargowiltasSouls", "憎恶", 20f,
                true, false, false, new[] { 9992 }, Array.Empty<int>(),
                (Func<bool>)(() => false), (Func<bool>)(() => true)
            ])!);

            string worldText = (string)growthAdvisorType.GetMethod("World", all)!.Invoke(null, null)!;
            string routesText = (string)growthAdvisorType.GetMethod("Routes", all)!.Invoke(null, null)!;
            Check(worldText.Contains("戴维安特", StringComparison.Ordinal),
                $"GrowthAdvisor.World() should include downed modded boss, got: {worldText}");
            Check(routesText.Contains("憎恶", StringComparison.Ordinal),
                $"GrowthAdvisor.Routes() should include next modded target, got: {routesText}");
        }
        finally
        {
            progCatalogType.GetMethod("Unload", all)!.Invoke(null, null);
        }

        // Verify clean revert after Unload
        string vanillaWorld = (string)growthAdvisorType.GetMethod("World", all)!.Invoke(null, null)!;
        Check(!vanillaWorld.Contains("戴维安特", StringComparison.Ordinal),
            "ModProgressionCatalog.Unload() should clear modded progression cleanly");

        // The first mod id equals Count. The next id has no registered set entry.
        int first = ItemID.Count;
        var bossBags = ItemID.Sets.BossBag;
        var previous = ContentSamples.ItemsByType.GetValueOrDefault(first);
        var summon = new Item { type = first, stack = 1, useStyle = ItemUseStyleID.HoldUp,
            useTime = 30, useAnimation = 30, createTile = -1, createWall = -1 };
        summon.SetNameOverride("Fixture Summon");
        var sample = new SampleModBossSummon();
        typeof(Terraria.ModLoader.ModType).GetField("<Mod>k__BackingField", all)!.SetValue(sample, new WarehouseSampleMod());
        typeof(Item).GetProperty("ModItem", all)!.SetValue(summon, sample);
        var classify = asm.GetType("TerrariaPlayerAgent.Common.NativeSummon")!.GetMethod("Classify", all)!;
        try
        {
            ItemID.Sets.BossBag = [.. bossBags, false];
            ContentSamples.ItemsByType[first] = summon;
            entriesList.Add(Activator.CreateInstance(progEntryType, [
                "Fixture Boss", "WarehouseFixture", "Test Boss", 10f, true, false, false,
                new[] { 9993 }, new[] { first, int.MaxValue }, null, null
            ])!);
            progCatalogType.GetMethod("RegisterModdedSummonAdapters", all)!.Invoke(null, null);
            Check(classify.Invoke(null, [summon]) != null, "First registered mod item counts as a summon");
        }
        finally
        {
            progCatalogType.GetMethod("Unload", all)!.Invoke(null, null);
            ItemID.Sets.BossBag = bossBags;
            if (previous == null) ContentSamples.ItemsByType.Remove(first);
            else ContentSamples.ItemsByType[first] = previous;
        }
        Check(classify.Invoke(null, [summon]) == null, "Unloading removes the registered summon adapter");

        // 6. MagicNetwork.IsCampfire fails closed without throwing when MagicStorage is absent
        bool campfire = (bool)magicNetType.GetMethod("IsCampfire", all)!.Invoke(null, [Condition.InRain])!;
        Check(!campfire, "MagicNetwork.IsCampfire should return false when MagicStorage is absent");

        // 7. MultiplayerProfile has modAccessoryOverflow field cleared on ClearWorld
        var profileInstance = Activator.CreateInstance(profileType)!;
        var profileOverflow = (System.Collections.IList)profileType.GetField("modAccessoryOverflow", all)!.GetValue(profileInstance)!;
        profileOverflow.Add(damaged);
        profileType.GetMethod("ClearWorld", all)!.Invoke(profileInstance, null);
        Check(profileOverflow.Count == 0, "MultiplayerProfile.ClearWorld should keep modAccessoryOverflow empty");
    }
}
