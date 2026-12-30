using System;
using System.Linq;
using System.Collections.Generic;
using TerrariaPlayerAgent.Common;

namespace TerrariaPlayerAgent.UnitSelfCheck;

internal static class CompatChecks
{
    internal static void Run(CheckRunner r)
    {
        // 1. Registry summary formatting (vanilla vs mixed supported/degraded)
        string empty = ModCompatLogic.FormatRegistrySummary([], null, 0, 0);
        r.Check("empty registry reports vanilla mode", empty.Contains("纯原版兼容模式", StringComparison.Ordinal));

        var entries = new[]
        {
            new ModCompatEntry("BossChecklist", "2.2.4", true, "动态 Boss/事件目录"),
            new ModCompatEntry("MagicStorage", "0.8.0.0", false, "签名不匹配")
        };
        string summary = ModCompatLogic.FormatRegistrySummary(entries, "法狗永恒模式", 2, 14);
        r.Check("supported mod formatted", summary.Contains("BossChecklist 2.2.4(已接入", StringComparison.Ordinal));
        r.Check("degraded mod carries reason", summary.Contains("MagicStorage 0.8.0.0(已降级·签名不匹配)", StringComparison.Ordinal));
        r.Check("summary includes active mode", summary.Contains("法狗永恒模式", StringComparison.Ordinal));
        r.Check("summary includes mod accessory slot count", summary.Contains("扩展饰品栏：2", StringComparison.Ordinal));
        r.Check("summary includes modded progression count", summary.Contains("MOD 首领/事件目录：14", StringComparison.Ordinal));

        // 2. Progression catalog filtering, sorting, and exception safety
        var prog = new[]
        {
            new ModProgressionEntry("Terraria EyeOfCthulhu", "Terraria", "克苏鲁之眼", 2f, true, false, false, [4], [43], () => true, () => true),
            new ModProgressionEntry("Fargo Mutant", "FargowiltasSouls", "突变体", 21f, true, false, false, [900], [9001], () => false, () => true),
            new ModProgressionEntry("Fargo Devi", "FargowiltasSouls", "戴维安特", 6.9f, true, false, false, [901], [9002], () => true, () => true),
            new ModProgressionEntry("Fargo Abom", "FargowiltasSouls", "憎恶", 20f, true, false, false, [902], [9003], () => false, () => true),
            new ModProgressionEntry("Fargo Hidden", "FargowiltasSouls", "不可用首领", 10f, true, false, false, [903], [], () => false, () => false),
            new ModProgressionEntry("Fargo Throwing", "FargowiltasSouls", "异常回调首领", 15f, true, false, false, [904], [],
                () => throw new InvalidOperationException("boom"), () => true),
            new ModProgressionEntry("Fargo Uncertain", "FargowiltasSouls", "条件异常首领", 19f, true, false, false, [905], [],
                () => false, () => throw new InvalidOperationException("boom")),
            new ModProgressionEntry("Fargo Event", "FargowiltasSouls", "自定义事件", 9f, false, false, true, [], [], () => false, () => true)
        };

        string[] downed = ModCompatLogic.SelectDownedModdedLabels(prog);
        r.Check("only downed modded boss returned", downed.Length == 1 && downed[0] == "戴维安特");

        string[] next = ModCompatLogic.SelectNextModdedTargets(prog, minProgression: 18f, maxCount: 2);
        r.Check("ordered next modded targets", next.Length == 2 && next[0] == "憎恶" && next[1] == "突变体");

        // Falls back to earlier undefeated modded bosses when nothing is >= minProgression
        string[] fallback = ModCompatLogic.SelectNextModdedTargets(prog, minProgression: 30f, maxCount: 2);
        r.Check("fallback modded targets when past stage", fallback.Length == 2 && fallback[0] == "憎恶" && fallback[1] == "突变体");

        r.Check("failed progression checks are neither recommended nor reported as defeated",
            ModCompatLogic.SelectNextModdedTargets(prog, 0, 10).SequenceEqual(new[] { "憎恶", "突变体" }));

        // 3. ModAccessorySlot lossless restore reconciliation
        var records = new[]
        {
            new SavedModSlotRecord("WingSlotExtra/WingSlotExtraSlot", IsUnloadedItem: false, SourceIndex: 0),
            new SavedModSlotRecord("FargowiltasSouls/EModeAccessorySlot", IsUnloadedItem: false, SourceIndex: 1),
            new SavedModSlotRecord("RemovedMod/SecretSlot", IsUnloadedItem: true, SourceIndex: 2),
            new SavedModSlotRecord("RemovedMod/ExtraSlot", IsUnloadedItem: false, SourceIndex: 3),
            new SavedModSlotRecord("WingSlotExtra/WingSlotExtraSlot", IsUnloadedItem: false, SourceIndex: 4) // duplicate slot key
        };
        var loaded = new HashSet<string>(StringComparer.Ordinal) { "WingSlotExtra/WingSlotExtraSlot" };
        var freeBag = new[] { 12, 13 };
        var plan = ModCompatLogic.PlanModSlotRestore(records, loaded, freeBag);
        r.Check("one decision per saved record", plan.Length == 5);
        r.Check("loaded slot restores directly", plan[0].Action == ModSlotRestoreAction.RestoreToModSlot);
        r.Check("missing slot concrete item returns to first free bag slot",
            plan[1].Action == ModSlotRestoreAction.ReturnToInventory && plan[1].InventorySlot == 12);
        r.Check("UnloadedItem stays in overflow even with free bag slots",
            plan[2].Action == ModSlotRestoreAction.KeepInOverflow);
        r.Check("second missing slot concrete item takes next free bag slot",
            plan[3].Action == ModSlotRestoreAction.ReturnToInventory && plan[3].InventorySlot == 13);
        r.Check("duplicate slot key with full bag stays in overflow",
            plan[4].Action == ModSlotRestoreAction.KeepInOverflow);

        // 4. Version threshold helper
        r.Check("0.7.0.11 >= 0.7.0.0", ModCompatLogic.IsVersionAtLeast(new Version(0, 7, 0, 11), new Version(0, 7, 0, 0)));
        r.Check("0.7.1.0 >= 0.7.0.0", ModCompatLogic.IsVersionAtLeast(new Version(0, 7, 1, 0), new Version(0, 7, 0, 0)));
        r.Check("0.6.9.9 < 0.7.0.0", !ModCompatLogic.IsVersionAtLeast(new Version(0, 6, 9, 9), new Version(0, 7, 0, 0)));
        r.Check("null version rejected", !ModCompatLogic.IsVersionAtLeast(null, new Version(0, 7, 0, 0)));
    }
}
