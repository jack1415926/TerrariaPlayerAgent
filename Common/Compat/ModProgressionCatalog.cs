using System;
using System.Collections.Generic;
using System.Linq;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace TerrariaPlayerAgent.Common;

// Read-only dynamic progression and modded summon catalog.
// Prefers BossChecklist's official GetBossInfoDictionary Mod.Call, falls back to FargowiltasSouls
// official Mod.Call downed queries, and registers modded summon items directly into NativeSummon.
internal static class ModProgressionCatalog
{
    private static readonly List<ModProgressionEntry> Entries = [];
    private static readonly List<int> RegisteredSummonItemIds = [];

    internal static IReadOnlyList<ModProgressionEntry> All => Entries;
    internal static int ModdedCount => Entries.Count(e => e.IsModded);

    internal static void Initialize(Mod ownerMod, Mod? bossChecklist, Mod? fargoSouls)
    {
        Unload();

        bool loadedFromChecklist = bossChecklist != null && TryLoadBossChecklist(ownerMod, bossChecklist);
        if (!loadedFromChecklist && fargoSouls != null)
            LoadFargoSoulsFallback(fargoSouls);

        RegisterModdedSummonAdapters();
    }

    internal static void Unload()
    {
        foreach (int itemId in RegisteredSummonItemIds)
            NativeSummon.UnregisterAdapter(itemId);
        RegisteredSummonItemIds.Clear();
        Entries.Clear();
    }

    internal static string[] DownedModdedLabels() =>
        ModCompatLogic.SelectDownedModdedLabels(Entries);

    internal static string[] NextModdedTargets(float vanillaStageProgression, int maxCount = 3) =>
        ModCompatLogic.SelectNextModdedTargets(Entries, vanillaStageProgression, maxCount);

    internal static float CurrentVanillaProgression()
    {
        // BossChecklist canonical vanilla progression scale (KingSlime=1 .. MoonLord=18).
        if (NPC.downedMoonlord) return 18f;
        if (NPC.downedAncientCultist) return 17f;
        if (NPC.downedGolemBoss) return 14f;
        if (NPC.downedPlantBoss) return 12f;
        if (NPC.downedMechBoss1 && NPC.downedMechBoss2 && NPC.downedMechBoss3) return 11f;
        if (Main.hardMode) return 8f;
        if (NPC.downedBoss3) return 5f;
        if (NPC.downedBoss2) return 3f;
        if (NPC.downedBoss1) return 2f;
        return 1f;
    }

    private static bool TryLoadBossChecklist(Mod ownerMod, Mod bossChecklist)
    {
        try
        {
            object? raw = bossChecklist.Call("GetBossInfoDictionary", ownerMod, "1.6");
            if (raw is not Dictionary<string, Dictionary<string, object>> dict || dict.Count == 0)
                return false;

            var parsed = new List<ModProgressionEntry>(dict.Count);
            foreach (var (dictKey, info) in dict)
            {
                if (info == null) continue;
                string key = ReadString(info, "key") ?? dictKey;
                string modSource = ReadString(info, "modSource") ?? "";
                string displayName = ReadString(info, "displayName") ?? key;
                float progression = ReadFloat(info, "progression");
                bool isBoss = ReadBool(info, "isBoss");
                bool isMiniboss = ReadBool(info, "isMiniboss");
                bool isEvent = ReadBool(info, "isEvent");
                int[] npcIds = ReadIntArray(info, "npcIDs");
                int[] spawnItems = ReadIntArray(info, "spawnItems");
                Func<bool>? downed = info.TryGetValue("downed", out object? dObj) ? dObj as Func<bool> : null;
                Func<bool>? available = info.TryGetValue("availability", out object? aObj) ? aObj as Func<bool> : null;

                parsed.Add(new ModProgressionEntry(
                    key, modSource, displayName, progression, isBoss, isMiniboss, isEvent,
                    npcIds, spawnItems, downed, available));
            }
            Entries.AddRange(parsed);
            return parsed.Count > 0;
        }
        catch (Exception ex)
        {
            ownerMod.Logger.Warn($"[TPA-Compat] BossChecklist GetBossInfoDictionary failed: {ex.Message}");
            return false;
        }
    }

    private static void LoadFargoSoulsFallback(Mod fargoSouls)
    {
        // Only used when BossChecklist is absent; queries official SoulsModCalls directly.
        (string Key, string Name, float Prog, string CallName)[] fargoBosses =
        [
            ("FargowiltasSouls DeviBoss", "戴维安特", 6.9f, "DownedDevi"),
            ("FargowiltasSouls CosmosChampion", "宇宙英灵·埃里达努斯", 19.0f, "DownedEridanus"),
            ("FargowiltasSouls AbomBoss", "憎恶", 20.0f, "DownedAbom"),
            ("FargowiltasSouls MutantBoss", "突变体", 21.0f, "DownedMutant"),
            ("FargowiltasSouls DukeFishronEX", "猪龙鱼公爵EX", 20.5f, "DownedFishronEX")
        ];
        foreach (var b in fargoBosses)
        {
            string call = b.CallName;
            Entries.Add(new ModProgressionEntry(
                b.Key, "FargowiltasSouls", b.Name, b.Prog,
                IsBoss: true, IsMiniboss: false, IsEvent: false,
                NpcIds: [], SpawnItemIds: [],
                // IsDowned distinguishes failed queries from a confirmed undefeated boss.
                DownedCheck: () => (bool)fargoSouls.Call(call),
                AvailableCheck: null));
        }
    }

    private static void RegisterModdedSummonAdapters()
    {
        foreach (var entry in Entries)
        {
            if (!entry.IsModded || entry.SpawnItemIds.Length == 0) continue;
            if (!entry.IsBoss && !entry.IsMiniboss && !entry.IsEvent) continue;
            SummonCategory category = entry.IsEvent ? SummonCategory.Event : SummonCategory.Boss;

            foreach (int itemId in entry.SpawnItemIds)
            {
                if (itemId < ItemID.Count || itemId >= ItemID.Sets.BossBag.Length) continue;
                if (!ContentSamples.ItemsByType.TryGetValue(itemId, out Item? sample) || sample == null || sample.IsAir)
                    continue;
                if (sample.ModItem == null || sample.useStyle <= ItemUseStyleID.None ||
                    sample.useAnimation <= 0 || sample.useTime <= 0 ||
                    sample.createTile >= TileID.Dirt || sample.createWall > WallID.None ||
                    ItemID.Sets.BossBag[itemId])
                    continue;

                string itemName = string.IsNullOrWhiteSpace(sample.Name) ? $"#{itemId}" : sample.Name;
                string targetName = string.IsNullOrWhiteSpace(entry.DisplayName) ? itemName : entry.DisplayName;
                var aliases = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { itemName, targetName };
                if (!string.IsNullOrWhiteSpace(sample.ModItem.Name)) aliases.Add(sample.ModItem.Name);
                if (!string.IsNullOrWhiteSpace(sample.ModItem.FullName)) aliases.Add(sample.ModItem.FullName);

                var descriptor = new SummonDescriptor(
                    ItemType: itemId,
                    Category: category,
                    DisplayName: itemName,
                    TargetName: targetName,
                    Aliases: aliases.ToArray(),
                    ExpectedBossNpcTypes: entry.NpcIds,
                    ExpectedEventKey: entry.IsEvent ? entry.Key : null,
                    RequiresCombatRole: true,
                    IsModAdapter: true);

                NativeSummon.RegisterAdapter(itemId, new CustomSummonAdapter(descriptor));
                RegisteredSummonItemIds.Add(itemId);
            }
        }
    }

    private static string? ReadString(Dictionary<string, object> info, string key)
    {
        if (!info.TryGetValue(key, out object? val) || val == null) return null;
        return val switch
        {
            string s => s,
            Func<string> f => SafeInvoke(f),
            _ => val.ToString()
        };
    }

    private static float ReadFloat(Dictionary<string, object> info, string key)
    {
        if (!info.TryGetValue(key, out object? val) || val == null) return 0f;
        return val switch
        {
            float f => f,
            double d => (float)d,
            int i => i,
            _ => 0f
        };
    }

    private static bool ReadBool(Dictionary<string, object> info, string key) =>
        info.TryGetValue(key, out object? val) && val is true;

    private static int[] ReadIntArray(Dictionary<string, object> info, string key)
    {
        if (!info.TryGetValue(key, out object? val) || val == null) return [];
        return val switch
        {
            int[] arr => arr.Where(x => x > 0).Distinct().ToArray(),
            IEnumerable<int> seq => seq.Where(x => x > 0).Distinct().ToArray(),
            int single when single > 0 => [single],
            _ => []
        };
    }

    private static string? SafeInvoke(Func<string> fn)
    {
        try { return fn(); }
        catch { return null; }
    }
}
