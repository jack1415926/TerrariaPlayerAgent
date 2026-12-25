using System;
using System.Collections.Generic;
using System.Linq;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ModLoader.Default;

namespace TerrariaPlayerAgent.Common;

internal static class FishingInspector
{
    internal sealed record RodEntry(int Slot, Item Item, int Type, string Name, int Power, bool LavaCapable);
    internal sealed record BaitEntry(int Slot, Item Item, int Type, string Name, int Power, int Stack, bool IsLavaBait, bool IsTruffleWorm);

    internal sealed record FishingProfile(
        RodEntry[] Rods,
        RodEntry? BestRod,
        BaitEntry[] Baits,
        BaitEntry? ActiveBait,
        PlayerFishingConditions NativeConditions,
        int EffectivePower,
        float PowerMultiplier,
        bool CanFishInWater,
        bool CanFishInHoney,
        bool CanFishInLava,
        bool HasFishingLine,
        bool HasTackleBox,
        bool HasLavaHook,
        bool HasCrateBuff,
        bool HasSonarBuff,
        bool HasFishingBuff,
        bool UsedGummyWorm,
        int OverrideBobber,
        string? BlockingReason);

    internal static FishingProfile Inspect(Player actor, string? preferredRodName = null, bool requireLava = false)
    {
        NativeFishing.RefreshServerBiomes(actor);

        var rods = new List<RodEntry>();
        for (int i = 0; i < WorldChest.InventorySlots; i++)
        {
            Item item = actor.inventory[i];
            if (item == null || item.IsAir || item.stack <= 0 || item.fishingPole <= 0 || item.ModItem is UnloadedItem)
                continue;
            bool lavaRod = item.type >= ItemID.None && item.type < ItemID.Sets.CanFishInLava.Length && ItemID.Sets.CanFishInLava[item.type];
            rods.Add(new RodEntry(i, item, item.type, item.AffixName(), item.fishingPole, lavaRod));
        }

        // Match Terraria's native Fishing_GetBait order: ammo slots 54..57 first, then 0..49.
        var baits = new List<BaitEntry>();
        void CollectBait(int slot)
        {
            Item item = actor.inventory[slot];
            if (item == null || item.IsAir || item.stack <= 0 || item.bait <= 0 || item.ModItem is UnloadedItem)
                return;
            bool lavaBait = item.type >= ItemID.None && item.type < ItemID.Sets.IsLavaBait.Length && ItemID.Sets.IsLavaBait[item.type];
            baits.Add(new BaitEntry(slot, item, item.type, item.Name, item.bait, item.stack, lavaBait, item.type == ItemID.TruffleWorm));
        }
        for (int i = 54; i < 58; i++) CollectBait(i);
        for (int i = 0; i < WorldChest.InventorySlots; i++) CollectBait(i);

        RodEntry? chosenRod = SelectRod(rods, preferredRodName, requireLava);
        BaitEntry? activeBait = baits.FirstOrDefault();

        // Evaluate Terraria's exact native GetFishingConditions using the selected rod (without mutating actor.selectedItem).
        PlayerFishingConditions conditions = EvaluateNativeConditions(actor, chosenRod?.Slot);

        bool canLava = chosenRod != null && activeBait != null && !activeBait.IsTruffleWorm &&
            (chosenRod.LavaCapable || activeBait.IsLavaBait || actor.accLavaFishing);
        bool canWaterOrHoney = chosenRod != null && activeBait != null && !activeBait.IsTruffleWorm && conditions.FinalFishingLevel > 0;

        string? blockReason = null;
        if (rods.Count == 0)
            blockReason = "背包里没有可用的鱼竿";
        else if (chosenRod == null)
            blockReason = $"背包里没有找到指定的鱼竿「{preferredRodName}」";
        else if (baits.Count == 0 || activeBait == null)
            blockReason = "背包和弹药槽里没有可用的鱼饵";
        else if (activeBait.IsTruffleWorm)
            blockReason = "当前顺位第一的鱼饵是松露虫（用于召唤猪龙鱼公爵），无法直接用于常规钓鱼，请先调整鱼饵顺位";
        else if (conditions.FinalFishingLevel <= 0)
            blockReason = "当前有效钓鱼能力为 0，请检查鱼竿和鱼饵";
        else if (requireLava && !canLava)
            blockReason = "当前缺少岩浆钓鱼条件（需要防熔岩钓钩、熔线钓竿或地狱熔岩鱼饵之一）";

        return new FishingProfile(
            rods.ToArray(),
            chosenRod,
            baits.ToArray(),
            activeBait,
            conditions,
            conditions.FinalFishingLevel,
            conditions.LevelMultipliers,
            canWaterOrHoney,
            canWaterOrHoney,
            canLava,
            actor.accFishingLine,
            actor.accTackleBox,
            actor.accLavaFishing,
            actor.cratePotion,
            actor.sonarPotion,
            actor.HasBuff(BuffID.Fishing),
            actor.usedGummyWorm,
            actor.overrideFishingBobber,
            blockReason);
    }

    private static RodEntry? SelectRod(List<RodEntry> rods, string? preferredRodName, bool requireLava)
    {
        if (rods.Count == 0) return null;
        if (!string.IsNullOrWhiteSpace(preferredRodName))
        {
            int[] resolved = CraftingRequest.ResolveItem(preferredRodName);
            RodEntry? exact = rods.FirstOrDefault(r =>
                resolved.Contains(r.Type) ||
                r.Name.Contains(preferredRodName, StringComparison.OrdinalIgnoreCase) ||
                r.Item.Name.Contains(preferredRodName, StringComparison.OrdinalIgnoreCase));
            return exact;
        }
        return rods
            .OrderByDescending(r => requireLava && r.LavaCapable)
            .ThenByDescending(r => r.Power)
            .ThenBy(r => r.Slot)
            .First();
    }

    private static PlayerFishingConditions EvaluateNativeConditions(Player actor, int? rodSlot)
    {
        int prevSelected = actor.selectedItem;
        try
        {
            if (rodSlot is >= 0 and < WorldChest.InventorySlots)
                actor.selectedItem = rodSlot.Value;
            return actor.GetFishingConditions();
        }
        finally
        {
            actor.selectedItem = prevSelected;
        }
    }

    internal static bool IsFishItem(Item item)
    {
        if (item == null || item.IsAir || item.type <= ItemID.None) return false;
        if (item.rare < ItemRarityID.White) return false;
        if (item.type < ItemID.Sets.IsFishingCrate.Length && ItemID.Sets.IsFishingCrate[item.type]) return false;
        if (item.questItem) return true;
        if (item.type is ItemID.Oyster or ItemID.JojaCola or ItemID.BombFish or ItemID.FrostDaggerfish)
            return item.type is ItemID.BombFish or ItemID.FrostDaggerfish;
        if (item.damage > 0 || item.accessory || item.pick > 0 || item.axe > 0 || item.hammer > 0 ||
            item.defense > 0 || item.createTile >= TileID.Dirt || item.createWall > WallID.None || item.mountType >= MountID.Rudolph ||
            item.vanity || item.ammo != AmmoID.None || item.bait > 0 || item.fishingPole > 0)
            return false;
        return item.maxStack > 1;
    }

    internal static bool IsCrateItem(Item item) =>
        item is { IsAir: false, type: > ItemID.None } &&
        item.type < ItemID.Sets.IsFishingCrate.Length && ItemID.Sets.IsFishingCrate[item.type];

    internal static bool IsJunkItem(Item item) => item is { IsAir: false } && item.rare < ItemRarityID.White;

    internal static bool HasInventoryRoom(Player actor)
    {
        for (int i = 0; i < WorldChest.InventorySlots; i++)
            if (actor.inventory[i] == null || actor.inventory[i].IsAir)
                return true;
        return false;
    }

    // Reliable pre-check for specific target items whose vanilla conditions are deterministically unmet.
    // Returns null if allowed or uncertain (e.g., mod items or RNG-only fish); returns a clear reason if impossible.
    internal static string? CheckSpecificTargetFeasibility(Player actor, int targetItemType, FishingProfile profile, FishingSpot.Candidate[] spots)
    {
        if (targetItemType <= ItemID.None) return null;
        if (!ContentSamples.ItemsByType.TryGetValue(targetItemType, out Item? sample)) return null;

        // 1. Quest fish deterministic rules (mirrors Projectile.FishingCheck_ProbeForQuestFish).
        if (sample.questItem && Main.anglerQuestItemNetIDs != null && Main.anglerQuestItemNetIDs.Length > 0)
        {
            if (!NPC.AnyNPCs(NPCID.Angler))
                return $"{sample.Name} 是渔夫任务鱼，但当前世界还没有渔夫 NPC，无法钓出";
            if (Main.anglerQuestFinished)
                return $"{sample.Name} 是渔夫任务鱼，但今日渔夫任务已完成，今天无法再钓出任务鱼";
            int todayQuest = Main.anglerQuest is >= 0 && Main.anglerQuest < Main.anglerQuestItemNetIDs.Length
                ? Main.anglerQuestItemNetIDs[Main.anglerQuest] : -1;
            if (todayQuest != targetItemType)
                return $"{sample.Name} 是渔夫任务鱼，但今日渔夫任务目标不是它（今日目标：{Lang.GetItemNameValue(todayQuest)}）";
            if (actor.HasItem(targetItemType))
                return $"AI 背包里已经持有任务鱼 {sample.Name}，原版规则下持有同类任务鱼时无法再钓出";
        }

        // 2. Hardmode vs Pre-Hardmode crate gating.
        if (targetItemType < ItemID.Sets.IsFishingCrate.Length && ItemID.Sets.IsFishingCrate[targetItemType])
        {
            bool isHardCrate = targetItemType < ItemID.Sets.IsFishingCrateHardmode.Length &&
                ItemID.Sets.IsFishingCrateHardmode[targetItemType];
            if (isHardCrate && !Main.hardMode)
                return $"{sample.Name} 仅在困难模式（肉后）产出，当前世界尚未进入困难模式";
            if (!isHardCrate && Main.hardMode && targetItemType is ItemID.WoodenCrate or ItemID.IronCrate or ItemID.GoldenCrate
                or ItemID.JungleFishingCrate or ItemID.FloatingIslandFishingCrate or ItemID.CorruptFishingCrate
                or ItemID.CrimsonFishingCrate or ItemID.HallowedFishingCrate or ItemID.DungeonFishingCrate
                or ItemID.FrozenCrate or ItemID.OasisCrate or ItemID.LavaCrate or ItemID.OceanCrate)
                return $"当前世界已进入困难模式，原版钓鱼会产出对应的困难模式匣子而非 {sample.Name}";
        }

        // 3. Liquid-exclusive vanilla targets.
        bool lavaOnly = targetItemType is ItemID.Obsidifish or ItemID.FlarefinKoi or ItemID.LavaCrate or ItemID.LavaCrateHard
            or ItemID.DemonConch or ItemID.BottomlessLavaBucket or ItemID.LavaAbsorbantSponge or ItemID.SuperheatedBlood
            or ItemID.LavaCharm or ItemID.ObsidianSwordfish;
        if (lavaOnly)
        {
            if (!profile.CanFishInLava)
                return $"钓取 {sample.Name} 需要在岩浆中钓鱼，但当前不具备岩浆钓鱼条件";
            if (spots.Length > 0 && !spots.Any(s => s.Liquid == FishingSpot.LiquidKind.Lava))
                return $"钓取 {sample.Name} 需要在岩浆中钓鱼，但附近没有符合条件的岩浆池";
        }
        if (targetItemType == ItemID.Honeyfin && spots.Length > 0 && !spots.Any(s => s.Liquid == FishingSpot.LiquidKind.Honey))
            return $"钓取 {sample.Name} 需要在蜂蜜中钓鱼，但附近没有符合条件的蜂蜜池";

        // 4. Deterministic biome checks for unambiguous vanilla biome crates/fish.
        if (targetItemType is ItemID.JungleFishingCrate or ItemID.JungleFishingCrateHard or ItemID.NeonTetra or ItemID.VariegatedLardfish or ItemID.DoubleCod &&
            !actor.ZoneJungle)
            return $"{sample.Name} 需要在丛林群落中钓取，当前位置不处于丛林群落";
        if (targetItemType is ItemID.FrozenCrate or ItemID.FrozenCrateHard or ItemID.AtlanticCod or ItemID.FrostMinnow or ItemID.FrostDaggerfish &&
            !actor.ZoneSnow)
            return $"{sample.Name} 需要在雪原群落中钓取，当前位置不处于雪原群落";
        if (targetItemType is ItemID.CorruptFishingCrate or ItemID.CorruptFishingCrateHard or ItemID.Ebonkoi &&
            !actor.ZoneCorrupt)
            return $"{sample.Name} 需要在腐化群落中钓取，当前位置不处于腐化群落";
        if (targetItemType is ItemID.CrimsonFishingCrate or ItemID.CrimsonFishingCrateHard or ItemID.CrimsonTigerfish or ItemID.Hemopiranha &&
            !actor.ZoneCrimson)
            return $"{sample.Name} 需要在猩红群落中钓取，当前位置不处于猩红群落";
        if (targetItemType is ItemID.HallowedFishingCrate or ItemID.HallowedFishingCrateHard or ItemID.Prismite or ItemID.PrincessFish &&
            !actor.ZoneHallow)
            return $"{sample.Name} 需要在神圣群落中钓取，当前位置不处于神圣群落";
        if (targetItemType is ItemID.DungeonFishingCrate or ItemID.DungeonFishingCrateHard && !actor.ZoneDungeon)
            return $"{sample.Name} 需要在地牢中钓取，当前位置不处于地牢";
        if (targetItemType is ItemID.OasisCrate or ItemID.OasisCrateHard or ItemID.Oyster or ItemID.Flounder && !actor.ZoneDesert)
            return $"{sample.Name} 需要在沙漠/绿洲群落中钓取，当前位置不处于沙漠群落";
        if (targetItemType is ItemID.OceanCrate or ItemID.OceanCrateHard or ItemID.Shrimp or ItemID.Tuna or ItemID.RedSnapper or ItemID.Trout &&
            !actor.ZoneBeach)
            return $"{sample.Name} 需要在海洋群落中钓取，当前位置不处于海洋群落";
        if (targetItemType is ItemID.FloatingIslandFishingCrate or ItemID.FloatingIslandFishingCrateHard or ItemID.Damselfish &&
            !actor.ZoneSkyHeight)
            return $"{sample.Name} 需要在空岛/太空高度钓取，当前高度不符合条件";

        return null;
    }

    internal static string DescribeStatus(Player actor)
    {
        var profile = Inspect(actor);
        var spots = FishingSpot.FindCandidates(actor, actor.Center.ToTileCoordinates(), null, profile, maxCandidates: 4);

        string rodText = profile.BestRod != null
            ? $"{profile.BestRod.Name}（渔力 {profile.BestRod.Power}%{(profile.BestRod.LavaCapable ? "，可岩浆钓" : "")}）"
            : "无";
        string baitText = profile.ActiveBait != null
            ? $"{profile.ActiveBait.Name}×{profile.ActiveBait.Stack}（饵力 {profile.ActiveBait.Power}%{(profile.ActiveBait.IsLavaBait ? "，熔岩饵" : "")}{(profile.ActiveBait.IsTruffleWorm ? "，Boss召唤饵" : "")}）"
            : "无";

        var abilities = new List<string>();
        if (profile.HasFishingLine) abilities.Add("防断线");
        if (profile.HasTackleBox) abilities.Add("省饵");
        if (profile.HasLavaHook) abilities.Add("防熔岩钓钩");
        if (profile.HasFishingBuff) abilities.Add("钓鱼增益");
        if (profile.HasCrateBuff) abilities.Add("宝匣增益");
        if (profile.HasSonarBuff) abilities.Add("声呐增益");
        if (profile.UsedGummyWorm) abilities.Add("黏性蠕虫");
        if (profile.OverrideBobber > -1) abilities.Add("浮漂饰品");

        var liquids = new List<string>();
        if (profile.CanFishInWater) liquids.Add("水");
        if (profile.CanFishInHoney) liquids.Add("蜂蜜");
        if (profile.CanFishInLava) liquids.Add("岩浆");

        string spotText = spots.Length > 0
            ? $"附近可用钓点 {spots.Length} 处（最佳：{FishingSpot.DescribeLiquid(spots[0].Liquid)}，原生水格 {spots[0].EffectiveTiles}/{spots[0].WaterNeeded}）"
            : "附近未发现符合原生条件的可用钓点";

        string summary = $"[TPA] 钓鱼状态：鱼竿={rodText}；鱼饵={baitText}；有效渔力={profile.EffectivePower}%（环境倍率 {profile.PowerMultiplier:F2}×）；" +
            $"支持液体={(liquids.Count > 0 ? string.Join("/", liquids) : "无")}；" +
            $"特性={(abilities.Count > 0 ? string.Join("、", abilities) : "无")}；{spotText}。";
        if (profile.BlockingReason != null)
            summary += $"限制：{profile.BlockingReason}。";
        return summary;
    }
}
