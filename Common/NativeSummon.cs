using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.Chat;
using Terraria.GameContent.Events;
using Terraria.GameContent.Items;
using Terraria.ID;
using Terraria.Localization;
using Terraria.ModLoader;

namespace TerrariaPlayerAgent.Common;

internal enum SummonCategory { None, Boss, Event, WorldState, Special }

internal sealed record SummonDescriptor(
    int ItemType,
    SummonCategory Category,
    string DisplayName,
    string TargetName,
    string[] Aliases,
    int[] ExpectedBossNpcTypes,
    string? ExpectedEventKey,
    bool RequiresCombatRole,
    bool IsModAdapter = false,
    string? UnsupportedReason = null);

internal readonly record struct SummonConditionCheck(
    bool CanUseNow,
    bool Waitable,
    string? BlockingReason,
    string? WaitDescription);

// Extensible adapter contract for third-party mod summon items that use custom hooks
// instead of ItemID.Sets.SortingPriorityBossSpawns.
internal sealed record CustomSummonAdapter(
    SummonDescriptor Descriptor,
    Func<Player, Item, SummonConditionCheck>? EvaluateConditions = null);

// Native Boss summon & Event trigger classifier, condition inspector, and server execution adapter.
// Executes strictly through Terraria/tModLoader's real ItemCheck pipeline (never calls NPC.NewNPC directly to fake a summon).
public sealed class NativeSummon : ModSystem
{
    private static readonly MethodInfo? UseEventItemsMethod = NativeMethods.Find(
        typeof(Player), "ItemCheck_UseEventItems", BindingFlags.Instance, typeof(void), typeof(Item));
    private static readonly MethodInfo? UseBossSpawnersMethod = NativeMethods.Find(
        typeof(Player), "ItemCheck_UseBossSpawners", BindingFlags.Instance, typeof(void), typeof(int), typeof(Item));
    private static bool CanRunOwnerCode => UseEventItemsMethod != null && UseBossSpawnersMethod != null;

    private static readonly Dictionary<int, CustomSummonAdapter> CustomAdapters = new();

    private static readonly Dictionary<int, SummonDescriptor> VanillaDescriptors = new()
    {
        // --- Vanilla Boss Spawners (Player.ItemCheck_UseBossSpawners + CelestialSigil) ---
        [ItemID.SlimeCrown] = new(ItemID.SlimeCrown, SummonCategory.Boss, "史莱姆王冠", "史莱姆王",
            ["史莱姆王", "史莱姆王冠", "slime king", "king slime", "slime crown"], [NPCID.KingSlime], null, true),
        [ItemID.SuspiciousLookingEye] = new(ItemID.SuspiciousLookingEye, SummonCategory.Boss, "可疑眼球", "克苏鲁之眼",
            ["克苏鲁之眼", "克眼", "可疑眼球", "可疑的眼球", "eye of cthulhu", "eoc", "suspicious looking eye"], [NPCID.EyeofCthulhu], null, true),
        [ItemID.WormFood] = new(ItemID.WormFood, SummonCategory.Boss, "蠕虫诱饵", "世界吞噬怪",
            ["世界吞噬怪", "世界吞噬者", "世吞", "蠕虫诱饵", "eater of worlds", "eow", "worm food"], [NPCID.EaterofWorldsHead], null, true),
        [ItemID.BloodySpine] = new(ItemID.BloodySpine, SummonCategory.Boss, "血腥脊椎", "克苏鲁之脑",
            ["克苏鲁之脑", "克脑", "血腥脊椎", "brain of cthulhu", "boc", "bloody spine"], [NPCID.BrainofCthulhu], null, true),
        [ItemID.Abeemination] = new(ItemID.Abeemination, SummonCategory.Boss, "憎恶之蜂", "蜂王",
            ["蜂王", "憎恶之蜂", "queen bee", "abeemination"], [NPCID.QueenBee], null, true),
        [ItemID.DeerThing] = new(ItemID.DeerThing, SummonCategory.Boss, "鹿华", "独眼巨鹿",
            ["独眼巨鹿", "鹿角怪", "巨鹿", "鹿华", "deerclops", "deer thing"], [NPCID.Deerclops], null, true),
        [ItemID.MechanicalEye] = new(ItemID.MechanicalEye, SummonCategory.Boss, "机械魔眼", "双子魔眼",
            ["双子魔眼", "双子眼", "机械魔眼", "the twins", "twins", "mechanical eye"], [NPCID.Retinazer, NPCID.Spazmatism], null, true),
        [ItemID.MechanicalWorm] = new(ItemID.MechanicalWorm, SummonCategory.Boss, "机械蠕虫", "毁灭者",
            ["毁灭者", "铁长直", "机械蠕虫", "the destroyer", "destroyer", "mechanical worm"], [NPCID.TheDestroyer], null, true),
        [ItemID.MechanicalSkull] = new(ItemID.MechanicalSkull, SummonCategory.Boss, "机械骷髅头", "机械骷髅王",
            ["机械骷髅王", "机骷", "机械骷髅头", "skeletron prime", "mechanical skull"], [NPCID.SkeletronPrime], null, true),
        [ItemID.MechdusaSummon] = new(ItemID.MechdusaSummon, SummonCategory.Boss, "奥库瑞姆剃刀", "美杜莎",
            ["美杜莎", "机械美杜莎", "奥库瑞姆剃刀", "mechdusa", "ocram's razor"],
            [NPCID.Retinazer, NPCID.Spazmatism, NPCID.TheDestroyer, NPCID.SkeletronPrime], null, true),
        [ItemID.QueenSlimeCrystal] = new(ItemID.QueenSlimeCrystal, SummonCategory.Boss, "明胶水晶", "史莱姆皇后",
            ["史莱姆皇后", "史莱姆女皇", "明胶水晶", "queen slime", "gelatin crystal"], [NPCID.QueenSlimeBoss], null, true),
        [ItemID.CelestialSigil] = new(ItemID.CelestialSigil, SummonCategory.Boss, "天界符", "月亮领主",
            ["月亮领主", "月总", "天界符", "moon lord", "celestial sigil"], [NPCID.MoonLordCore], "impending_doom", true),

        // --- Vanilla Event Trigger Items (Player.ItemCheck_UseEventItems) ---
        [ItemID.GoblinBattleStandard] = new(ItemID.GoblinBattleStandard, SummonCategory.Event, "哥布林战旗", "哥布林入侵",
            ["哥布林入侵", "哥布林军队", "哥布林战旗", "goblin army", "goblin invasion", "goblin battle standard"], [], "goblin_invasion", true),
        [ItemID.SnowGlobe] = new(ItemID.SnowGlobe, SummonCategory.Event, "水晶雪球", "雪人军团",
            ["雪人军团", "水晶雪球", "frost legion", "snow globe"], [], "frost_legion", true),
        [ItemID.PirateMap] = new(ItemID.PirateMap, SummonCategory.Event, "海盗地图", "海盗入侵",
            ["海盗入侵", "海盗军队", "海盗地图", "pirate invasion", "pirate map"], [], "pirate_invasion", true),
        [ItemID.PumpkinMoonMedallion] = new(ItemID.PumpkinMoonMedallion, SummonCategory.Event, "南瓜月勋章", "南瓜月",
            ["南瓜月", "南瓜月勋章", "pumpkin moon", "pumpkin moon medallion"], [], "pumpkin_moon", true),
        [ItemID.NaughtyPresent] = new(ItemID.NaughtyPresent, SummonCategory.Event, "调皮礼物", "霜月",
            ["霜月", "调皮礼物", "frost moon", "naughty present"], [], "frost_moon", true),
        [ItemID.SolarTablet] = new(ItemID.SolarTablet, SummonCategory.Event, "日耀碑牌", "日食",
            ["日食", "日耀碑牌", "solar eclipse", "solar tablet"], [], "solar_eclipse", true),
        [ItemID.BloodMoonStarter] = new(ItemID.BloodMoonStarter, SummonCategory.Event, "血泪", "血月",
            ["血月", "血泪", "blood moon", "bloody tear"], [], "blood_moon", true),

        // --- Known non-item-use special boss triggers (explicit boundary feedback) ---
        [ItemID.TruffleWorm] = new(ItemID.TruffleWorm, SummonCategory.Special, "松露虫", "猪龙鱼公爵",
            ["猪龙鱼公爵", "猪鲨", "松露虫", "duke fishron", "truffle worm"], [NPCID.DukeFishron], null, true, false,
            "松露虫属于海洋钓鱼诱饵触发机制，不能作为普通手持召唤物直接使用"),
        [ItemID.GuideVoodooDoll] = new(ItemID.GuideVoodooDoll, SummonCategory.Special, "向导巫毒娃娃", "血肉墙",
            ["血肉墙", "肉山", "向导巫毒娃娃", "wall of flesh", "guide voodoo doll"], [NPCID.WallofFlesh], null, true, false,
            "向导巫毒娃娃需投入地狱熔岩触发，不在手持召唤物直接执行范围内"),
        [ItemID.LihzahrdPowerCell] = new(ItemID.LihzahrdPowerCell, SummonCategory.Special, "丛林蜥蜴电池", "石巨人",
            ["石巨人", "丛林蜥蜴电池", "golem", "lihzahrd power cell"], [NPCID.Golem], null, true, false,
            "丛林蜥蜴电池需与丛林神庙祭坛交互触发，不能在任意位置直接使用"),
        [ItemID.EmpressButterfly] = new(ItemID.EmpressButterfly, SummonCategory.Special, "七彩草蛉", "光之女皇",
            ["光之女皇", "光女", "七彩草蛉", "empress of light", "prismatic lacewing"], [NPCID.HallowBoss], null, true, false,
            "七彩草蛉需在夜晚神圣之地释放并击杀触发，不在手持召唤物直接执行范围内")
    };

    private static MultiplayerTasks Tasks => ModContent.GetInstance<MultiplayerTasks>();
    private static bool ServerActor(Player player) =>
        Main.netMode == NetmodeID.Server && !player.dead && NativeCombat.IsAuthoritativeActor(player);

    public override void Load()
    {
        if (!CanRunOwnerCode)
        {
            Mod.Logger.Warn("[TPA] 原生召唤方法签名不匹配，已停用队友直接使用召唤物。");
            return;
        }
        On_Player.ItemCheck_OwnerOnlyCode += RunServerSummonOwnerCode;
        On_Player.ItemCheck_UseEventItems += CompleteServerEventTrigger;
    }

    public override void Unload()
    {
        if (!CanRunOwnerCode) return;
        On_Player.ItemCheck_OwnerOnlyCode -= RunServerSummonOwnerCode;
        On_Player.ItemCheck_UseEventItems -= CompleteServerEventTrigger;
    }

    internal static void RegisterAdapter(int itemType, CustomSummonAdapter adapter)
    {
        if (itemType > ItemID.None) CustomAdapters[itemType] = adapter;
    }

    internal static void UnregisterAdapter(int itemType) => CustomAdapters.Remove(itemType);

    private static void RunServerSummonOwnerCode(
        On_Player.orig_ItemCheck_OwnerOnlyCode orig,
        Player player,
        ref Player.ItemCheckContext context,
        Item sItem,
        int weaponDamage,
        Rectangle heldItemFrame)
    {
        orig(player, ref context, sItem, weaponDamage, heldItemFrame);
        if (!ServerActor(player) || player.whoAmI == Main.myPlayer || !Tasks.UsingSummonItem(player))
            return;
        // Run strictly the native event & boss spawner helpers (never PlaceThing, buckets, mining, or wiring).
        if (UseEventItemsMethod == null || UseBossSpawnersMethod == null) return;
        UseEventItemsMethod.Invoke(player, [sItem]);
        UseBossSpawnersMethod.Invoke(player, [player.whoAmI, sItem]);
    }

    // In installed Terraria 1.4.4.9 / tModLoader 2026.10.3.1, SolarTablet (2767), BloodMoonStarter (4271),
    // and CelestialSigil (3601) branch on (Main.netMode == 0) inside ItemCheck_UseEventItems, sending
    // MessageID.SpawnBossUseLicenseStartEvent (61) instead of updating server state when netMode == 2.
    // Mirror MessageBuffer.GetData case 61 (-6, -10, -8) strictly after orig validates conditions & ApplyItemTime.
    private static void CompleteServerEventTrigger(On_Player.orig_ItemCheck_UseEventItems orig, Player player, Item sItem)
    {
        bool watch = ServerActor(player) && Tasks.UsingSummonItem(player) &&
            player.ItemTimeIsZero && player.itemAnimation > 0 &&
            sItem.type is ItemID.SolarTablet or ItemID.BloodMoonStarter or ItemID.CelestialSigil;
        orig(player, sItem);
        if (!watch || player.ItemTimeIsZero) return;

        switch (sItem.type)
        {
            case ItemID.SolarTablet when Main.dayTime && !Main.eclipse:
                Main.eclipse = true;
                ChatHelper.BroadcastChatMessage(
                    NetworkText.FromKey(Lang.misc[Main.remixWorld ? 106 : 20].Key),
                    new Color(50, 255, 130));
                NetMessage.TrySendData(MessageID.WorldData);
                break;
            case ItemID.BloodMoonStarter when !Main.dayTime && !Main.bloodMoon:
                Main.bloodMoon = true;
                if (Main.GetMoonPhase() == Terraria.Enums.MoonPhase.Empty) Main.moonPhase = 5;
                ChatHelper.BroadcastChatMessage(
                    NetworkText.FromKey(Lang.misc[8].Key),
                    new Color(50, 255, 130));
                NetMessage.TrySendData(MessageID.WorldData);
                break;
            case ItemID.CelestialSigil when Main.hardMode && NPC.downedGolemBoss &&
                !NPC.AnyDanger() && !NPC.AnyoneNearCultists():
                WorldGen.StartImpendingDoom(720);
                NetMessage.TrySendData(MessageID.WorldData);
                break;
        }
    }

    internal static SummonDescriptor? Classify(Item item)
    {
        if (item == null || item.IsAir || item.type <= ItemID.None) return null;
        if (CustomAdapters.TryGetValue(item.type, out CustomSummonAdapter? custom))
            return custom.Descriptor;
        if (VanillaDescriptors.TryGetValue(item.type, out SummonDescriptor? vanilla))
            return vanilla;
        // Generic third-party Mod recognition strictly via tModLoader's official native SortingPriorityBossSpawns set
        // and real usable item stats — never by guessing from item name or tooltip text.
        if (item.ModItem != null &&
            item.type < ItemID.Sets.SortingPriorityBossSpawns.Length &&
            ItemID.Sets.SortingPriorityBossSpawns[item.type] != -1 &&
            item.useStyle > ItemUseStyleID.None && item.useAnimation > 0 && item.useTime > 0 &&
            item.damage <= 0 && item.createTile < TileID.Dirt && item.createWall <= WallID.None &&
            !ItemID.Sets.BossBag[item.type])
        {
            string name = string.IsNullOrWhiteSpace(item.Name) ? $"#{item.type}" : item.Name;
            return new SummonDescriptor(
                item.type, SummonCategory.Boss, name, name, [name], [], null,
                RequiresCombatRole: true, IsModAdapter: true);
        }
        return null;
    }

    internal static bool IsBossOrEventTriggerItem(Item item) => Classify(item) != null;

    internal static bool IsUsableSummonItem(Item item) =>
        Classify(item) is { Category: SummonCategory.Boss or SummonCategory.Event or SummonCategory.WorldState };

    internal sealed record InventorySummon(int Slot, Item Item, SummonDescriptor Descriptor);

    internal static InventorySummon[] FindInInventory(Player actor)
    {
        var list = new List<InventorySummon>();
        for (int i = 0; i < WorldChest.InventorySlots; i++)
        {
            Item item = actor.inventory[i];
            if (!WorldChest.Available(item)) continue;
            if (Classify(item) is { } desc)
                list.Add(new InventorySummon(i, item, desc));
        }
        return list.ToArray();
    }

    internal static InventorySummon[] MatchTarget(Player actor, string? targetText)
    {
        InventorySummon[] all = FindInInventory(actor);
        if (string.IsNullOrWhiteSpace(targetText))
            return all.Where(s => s.Descriptor.Category != SummonCategory.Special).ToArray();

        string needle = targetText.Trim();
        // Exact item ID support (#43)
        if (needle.StartsWith('#') && int.TryParse(needle[1..], out int exactId))
            return all.Where(s => s.Item.type == exactId).ToArray();

        // Exact alias / display name / item name match first
        InventorySummon[] exact = all.Where(s =>
            string.Equals(s.Descriptor.TargetName, needle, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(s.Descriptor.DisplayName, needle, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(s.Item.Name, needle, StringComparison.OrdinalIgnoreCase) ||
            s.Descriptor.Aliases.Any(a => string.Equals(a, needle, StringComparison.OrdinalIgnoreCase))).ToArray();
        if (exact.Length > 0) return exact;

        // Resolved vanilla/mod item type match
        int[] resolved = CraftingRequest.ResolveItem(needle);
        if (resolved.Length > 0)
        {
            InventorySummon[] byResolved = all.Where(s => Array.IndexOf(resolved, s.Item.type) >= 0).ToArray();
            if (byResolved.Length > 0) return byResolved;
        }

        // Partial match on target/display/item name
        return all.Where(s =>
            s.Descriptor.TargetName.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
            s.Descriptor.DisplayName.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
            s.Item.Name.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
            s.Descriptor.Aliases.Any(a => a.Contains(needle, StringComparison.OrdinalIgnoreCase))).ToArray();
    }

    internal static SummonDescriptor? SpecialTarget(string name)
    {
        if (name is "附魔日晷" or "日晷" or "附魔月晷" or "月晷")
        {
            bool sun = name.EndsWith("日晷", StringComparison.Ordinal);
            string label = sun ? "附魔日晷" : "附魔月晷";
            return new(sun ? ItemID.Sundial : ItemID.Moondial, SummonCategory.WorldState, label,
                label, [], [], null, false);
        }
        return MatchKnownTarget(name) is { Category: SummonCategory.Special } descriptor ? descriptor : null;
    }

    internal static SummonDescriptor? MatchKnownTarget(string? targetText)
    {
        if (string.IsNullOrWhiteSpace(targetText)) return null;
        string needle = targetText.Trim();
        if (needle.StartsWith('#') && int.TryParse(needle[1..], out int id) && VanillaDescriptors.TryGetValue(id, out var byId))
            return byId;
        foreach (var d in CustomAdapters.Values.Select(a => a.Descriptor).Concat(VanillaDescriptors.Values))
        {
            if (string.Equals(d.TargetName, needle, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(d.DisplayName, needle, StringComparison.OrdinalIgnoreCase) ||
                d.Aliases.Any(a => string.Equals(a, needle, StringComparison.OrdinalIgnoreCase)))
                return d;
        }
        return null;
    }

    internal static SummonConditionCheck EvaluateConditions(Player actor, Item item, SummonDescriptor desc)
    {
        if (actor.dead || !WorldChest.Available(item))
            return new(false, false, "角色已倒下或该召唤物不可用/已收藏", null);
        if (desc.Category == SummonCategory.Special)
            return new(false, false, desc.UnsupportedReason ?? "该物品需要特殊场景交互触发，不能直接使用", null);

        if (!CanRunOwnerCode)
            return new(false, false, "原生召唤接口不可用，无法直接使用召唤物", null);
        NativeFishing.RefreshServerBiomes(actor);

        if (CustomAdapters.TryGetValue(item.type, out var custom) && custom.EvaluateConditions != null)
            return custom.EvaluateConditions(actor, item);

        // Native tModLoader CombinedHooks.CanUseItem (covers ModItem.CanUseItem and GlobalItem.CanUseItem).
        if (!CombinedHooks.CanUseItem(actor, item))
        {
            // For vanilla items, continue below to give a specific human-readable reason;
            // for ModItems, CanUseItem returning false is the authoritative condition failure.
            if (item.ModItem != null)
                return new(false, true, $"{desc.DisplayName} 当前未满足该模组物品的使用条件", "等待模组召唤条件满足");
        }

        // Disabled mech summon variant in Zenith/getfixedboi seed.
        if (item.type is ItemID.MechanicalEye or ItemID.MechanicalWorm or ItemID.MechanicalSkull &&
            item.Variant == ItemVariants.DisabledBossSummonVariant)
            return new(false, false, $"{desc.DisplayName} 在当前世界种子中被禁用，需改用奥库瑞姆剃刀", null);

        // Native SummonItemCheck (already active boss of same type).
        if (item.type is ItemID.SlimeCrown or ItemID.SuspiciousLookingEye or ItemID.WormFood or ItemID.MechanicalEye
            or ItemID.MechanicalWorm or ItemID.MechanicalSkull or ItemID.Abeemination or ItemID.BloodySpine
            or ItemID.QueenSlimeCrystal or ItemID.DeerThing && !actor.SummonItemCheck(item))
            return new(false, true, $"当前世界中已存在活跃的 {desc.TargetName}", $"等待当前 {desc.TargetName} 结束");

        switch (item.type)
        {
            case ItemID.SuspiciousLookingEye:
            case ItemID.MechanicalEye:
            case ItemID.MechanicalWorm:
            case ItemID.MechanicalSkull:
                if (Main.IsItDay())
                    return new(false, true, $"当前为白天，{desc.TargetName} 只能在夜晚召唤", "等待夜晚");
                break;

            case ItemID.MechdusaSummon:
                if (!Main.zenithWorld)
                    return new(false, false, "奥库瑞姆剃刀只能在 Get fixed boi（天顶）世界中使用", null);
                if (Main.IsItDay())
                    return new(false, true, "当前为白天，奥库瑞姆剃刀只能在夜晚使用", "等待夜晚");
                if (NPC.AnyNPCs(NPCID.Retinazer) || NPC.AnyNPCs(NPCID.Spazmatism) ||
                    NPC.AnyNPCs(NPCID.TheDestroyer) || NPC.AnyNPCs(NPCID.SkeletronPrime))
                    return new(false, true, "当前已有机械 Boss 在场", "等待当前机械 Boss 结束");
                break;

            case ItemID.WormFood:
                if (!actor.ZoneCorrupt)
                    return new(false, false, "蠕虫诱饵只能在腐化之地群落使用", null);
                break;

            case ItemID.BloodySpine:
                if (!actor.ZoneCrimson)
                    return new(false, false, "血腥脊椎只能在猩红之地群落使用", null);
                break;

            case ItemID.Abeemination:
                if (!actor.ZoneJungle)
                    return new(false, false, "憎恶之蜂只能在丛林群落使用", null);
                break;

            case ItemID.QueenSlimeCrystal:
                if (!actor.ZoneHallow)
                    return new(false, false, "明胶水晶只能在神圣之地群落使用", null);
                break;

            case ItemID.DeerThing:
                if (!actor.ZoneSnow)
                    return new(false, false, "鹿华只能在雪原群落使用", null);
                break;

            case ItemID.CelestialSigil:
                if (!Main.hardMode || !NPC.downedGolemBoss)
                    return new(false, false, "天界符需要世界处于困难模式且已击败石巨人", null);
                if (NPC.MoonLordCountdown > 0)
                    return new(false, true, "月亮领主召唤倒计时已在进行中", "等待当前月亮领主事件结束");
                if (NPC.AnyDanger())
                    return new(false, true, "当前已有 Boss 或危险事件正在进行，无法使用天界符", "等待当前危险事件结束");
                if (NPC.AnyoneNearCultists())
                    return new(false, true, "当前有玩家靠近邪教徒，无法使用天界符", "等待离开邪教徒区域");
                break;

            case ItemID.GoblinBattleStandard:
                return CheckInvasionCondition(1, desc);
            case ItemID.SnowGlobe:
                return CheckInvasionCondition(2, desc);
            case ItemID.PirateMap:
                return CheckInvasionCondition(3, desc);

            case ItemID.PumpkinMoonMedallion:
            case ItemID.NaughtyPresent:
                if (Main.dayTime)
                    return new(false, true, $"当前为白天，{desc.TargetName} 只能在夜晚触发", "等待夜晚");
                if (Main.pumpkinMoon || Main.snowMoon || DD2Event.Ongoing)
                    return new(false, true, "当前已有南瓜月、霜月或旧日军团事件正在进行", "等待当前事件结束");
                break;

            case ItemID.SolarTablet:
                if (!Main.hardMode)
                    return new(false, false, "日耀碑牌需要世界处于困难模式才能触发日食", null);
                if (!Main.dayTime)
                    return new(false, true, "当前为夜晚，日食只能在白天触发", "等待白天");
                if (Main.eclipse)
                    return new(false, true, "当前日食已经在进行中", "等待当前日食结束");
                break;

            case ItemID.BloodMoonStarter:
                if (Main.dayTime)
                    return new(false, true, "当前为白天，血月只能在夜晚触发", "等待夜晚");
                if (Main.bloodMoon)
                    return new(false, true, "当前血月已经在进行中", "等待当前血月结束");
                break;
        }

        return new(true, false, null, null);
    }

    private static SummonConditionCheck CheckInvasionCondition(int invasionType, SummonDescriptor desc)
    {
        if (Main.invasionType != 0)
            return new(false, true, "当前世界已有正在进行的入侵事件", "等待当前入侵结束");
        if (!Main.CanStartInvasion(invasionType, ignoreDelay: true))
            return new(false, false, $"原生入侵条件未满足（至少需有 1 名活跃玩家达到 200 生命上限）", null);
        return new(true, false, null, null);
    }

    internal static string DescribeInventoryAndStatus(Player actor, bool combatAllowed, bool holdFire, string? targetText = null)
    {
        InventorySummon[] matches = MatchTarget(actor, targetText);
        if (matches.Length == 0)
        {
            if (MatchKnownTarget(targetText) is { } known)
                return $"[TPA] AI 普通背包里没有未收藏的「{known.DisplayName}」（用于触发 {known.TargetName}）。";
            return string.IsNullOrWhiteSpace(targetText)
                ? "[TPA] AI 普通背包里当前没有可识别的未收藏 Boss 或事件召唤物。"
                : $"[TPA] AI 普通背包里没有匹配「{targetText}」的未收藏召唤物。";
        }

        var lines = new List<string>();
        foreach (var entry in matches.Take(6))
        {
            var check = EvaluateConditions(actor, entry.Item, entry.Descriptor);
            string perm = entry.Descriptor.RequiresCombatRole && (!combatAllowed || holdFire)
                ? (!combatAllowed ? "不可用（当前为后勤助手模式）" : "不可用（当前处于禁攻状态）")
                : check.CanUseNow ? "现在可用" : $"当前不可用（{check.BlockingReason}）";
            lines.Add($"{entry.Descriptor.DisplayName}×{entry.Item.stack}→{entry.Descriptor.TargetName}：{perm}");
        }
        string timeLabel = Main.IsItDay() ? "白天" : "夜晚";
        return $"[TPA] 当前时间：{timeLabel}。{string.Join("；", lines)}。";
    }
}
