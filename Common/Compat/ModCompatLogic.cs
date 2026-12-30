using System;
using System.Collections.Generic;
using System.Linq;

namespace TerrariaPlayerAgent.Common;

// Pure C# models and reconciliation algorithms for 22A third-party mod compatibility.
// Kept Terraria-free so Unit.SelfCheck can validate logic offline without loading tML.
internal sealed record ModCompatEntry(
    string Name,
    string Version,
    bool Supported,
    string Detail);

internal sealed record ModProgressionEntry(
    string Key,
    string ModSource,
    string DisplayName,
    float Progression,
    bool IsBoss,
    bool IsMiniboss,
    bool IsEvent,
    int[] NpcIds,
    int[] SpawnItemIds,
    Func<bool>? DownedCheck,
    Func<bool>? AvailableCheck)
{
    internal bool IsModded => !string.IsNullOrWhiteSpace(ModSource) &&
        !string.Equals(ModSource, "Terraria", StringComparison.OrdinalIgnoreCase);

    internal bool? IsDowned()
    {
        if (DownedCheck == null) return false;
        try { return DownedCheck(); }
        catch { return null; }
    }

    internal bool IsAvailable()
    {
        if (AvailableCheck == null) return true;
        try { return AvailableCheck(); }
        catch { return false; }
    }
}

internal enum ModSlotRestoreAction
{
    RestoreToModSlot,
    ReturnToInventory,
    KeepInOverflow
}

internal sealed record SavedModSlotRecord(
    string SlotFullName,
    bool IsUnloadedItem,
    int SourceIndex);

internal sealed record ModSlotRestoreDecision(
    int SourceIndex,
    string SlotFullName,
    ModSlotRestoreAction Action,
    int InventorySlot = -1);

internal static class ModCompatLogic
{
    internal static readonly string[] KnownEcosystemMods =
    [
        "FargowiltasSouls",
        "Fargowiltas",
        "MagicStorage",
        "RecipeBrowser",
        "BossChecklist",
        "AlchemistNPCLite",
        "OreExcavator",
        "ImproveGame",
        "WingSlotExtra",
        "Luminance"
    ];

    internal static string FormatRegistrySummary(IReadOnlyList<ModCompatEntry> entries, string? modeSummary,
        int modAccessorySlotCount, int moddedProgressionCount)
    {
        if (entries.Count == 0 && modAccessorySlotCount == 0 && moddedProgressionCount == 0)
            return "[TPA] 当前未检测到已接入的第三方生态 MOD（纯原版兼容模式）。";

        var parts = new List<string>();
        foreach (var e in entries)
        {
            string status = e.Supported ? "已接入" : "已降级";
            string detail = string.IsNullOrWhiteSpace(e.Detail) ? "" : $"·{e.Detail}";
            parts.Add($"{e.Name} {e.Version}({status}{detail})");
        }
        var extras = new List<string>();
        if (!string.IsNullOrWhiteSpace(modeSummary)) extras.Add($"模式：{modeSummary}");
        if (modAccessorySlotCount > 0) extras.Add($"扩展饰品栏：{modAccessorySlotCount}");
        if (moddedProgressionCount > 0) extras.Add($"MOD 首领/事件目录：{moddedProgressionCount}");
        string tail = extras.Count == 0 ? "" : "；" + string.Join("，", extras);
        return $"[TPA] 第三方 MOD 兼容：{(parts.Count == 0 ? "无" : string.Join("，", parts))}{tail}。";
    }

    internal static string[] SelectDownedModdedLabels(IEnumerable<ModProgressionEntry> entries) =>
        entries.Where(e => e.IsModded && !string.IsNullOrWhiteSpace(e.DisplayName) && e.IsDowned() == true)
            .OrderBy(e => e.Progression)
            .ThenBy(e => e.DisplayName, StringComparer.OrdinalIgnoreCase)
            .Select(e => e.DisplayName)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

    internal static string[] SelectNextModdedTargets(IEnumerable<ModProgressionEntry> entries, float minProgression,
        int maxCount = 3)
    {
        if (maxCount <= 0) return [];
        var candidates = entries
            .Where(e => e.IsModded && (e.IsBoss || e.IsMiniboss) && !string.IsNullOrWhiteSpace(e.DisplayName) &&
                e.IsDowned() == false && e.IsAvailable())
            .OrderBy(e => e.Progression)
            .ThenBy(e => e.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var nearStage = candidates.Where(e => e.Progression >= minProgression - 0.5f).Take(maxCount).ToArray();
        var chosen = nearStage.Length > 0 ? nearStage : candidates.Take(maxCount).ToArray();
        return chosen.Select(e => e.DisplayName).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    // Reconciles saved ModAccessorySlot entries against currently loaded slot names and free inventory slots.
    // Never drops an item: missing slots return concrete items to empty bag slots, or keep them in overflow.
    internal static ModSlotRestoreDecision[] PlanModSlotRestore(
        IReadOnlyList<SavedModSlotRecord> records,
        IReadOnlySet<string> loadedSlotFullNames,
        IReadOnlyList<int> emptyInventorySlots)
    {
        var usedSlots = new HashSet<string>(StringComparer.Ordinal);
        int freeCursor = 0;
        var decisions = new ModSlotRestoreDecision[records.Count];
        for (int i = 0; i < records.Count; i++)
        {
            SavedModSlotRecord rec = records[i];
            if (!rec.IsUnloadedItem && !string.IsNullOrWhiteSpace(rec.SlotFullName) &&
                loadedSlotFullNames.Contains(rec.SlotFullName) && usedSlots.Add(rec.SlotFullName))
            {
                decisions[i] = new ModSlotRestoreDecision(rec.SourceIndex, rec.SlotFullName, ModSlotRestoreAction.RestoreToModSlot);
                continue;
            }
            if (!rec.IsUnloadedItem && freeCursor < emptyInventorySlots.Count)
            {
                decisions[i] = new ModSlotRestoreDecision(rec.SourceIndex, rec.SlotFullName,
                    ModSlotRestoreAction.ReturnToInventory, emptyInventorySlots[freeCursor++]);
                continue;
            }
            decisions[i] = new ModSlotRestoreDecision(rec.SourceIndex, rec.SlotFullName, ModSlotRestoreAction.KeepInOverflow);
        }
        return decisions;
    }

    internal static bool IsVersionAtLeast(Version? actual, Version minimum) =>
        actual != null && actual >= minimum;
}
