using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Terraria;
using Terraria.DataStructures;
using Terraria.ModLoader;

namespace TerrariaPlayerAgent.Common;

// Single authoritative owner of optional third-party mod discovery, fail-closed signature probing,
// and safe Mod.Call capability queries. Zero hard compile-time mod dependencies.
public sealed class ModCompatRegistry : ModSystem
{
    private static readonly Version MinMagicStorageVersion = new(0, 7, 0, 0);

    private static readonly Dictionary<string, ModCompatEntry> Detected = new(StringComparer.OrdinalIgnoreCase);
    private static Mod? magicStorageMod;
    private static bool magicStorageSupported;
    private static string? magicStorageReason;
    private static Mod? wingSlotExtraMod;
    private static Func<bool>? readAllowMultipleWings;
    private static Mod? fargoSoulsMod;
    private static Mod? fargoMutantMod;
    private static Mod? bossChecklistMod;
    private static bool postSetupDone;

    internal static bool HasMagicStorage => magicStorageMod != null;
    internal static bool MagicStorageSupported => magicStorageMod != null && magicStorageSupported;
    internal static string? MagicStorageReason => magicStorageReason;
    internal static bool HasWingSlotExtra => wingSlotExtraMod != null;
    internal static bool HasFargoSouls => fargoSoulsMod != null;
    internal static bool HasFargoMutant => fargoMutantMod != null;
    internal static bool HasBossChecklist => bossChecklistMod != null;

    internal static IReadOnlyList<ModCompatEntry> Entries =>
        Detected.Values.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToArray();

    public override void PostSetupContent()
    {
        RefreshProbes();
        postSetupDone = true;
    }

    public override void PostAddRecipes()
    {
        if (!postSetupDone) RefreshProbes();
        ModProgressionCatalog.Initialize(Mod, bossChecklistMod, fargoSoulsMod);
        int slotCount = ModAccessorySlots.LoadedSlotCount;
        if (Detected.Count > 0 || slotCount > 0 || ModProgressionCatalog.ModdedCount > 0)
            Mod.Logger.Info(DescribeSummary());
    }

    public override void Unload()
    {
        ModProgressionCatalog.Unload();
        Detected.Clear();
        magicStorageMod = null;
        magicStorageSupported = false;
        magicStorageReason = null;
        wingSlotExtraMod = null;
        readAllowMultipleWings = null;
        fargoSoulsMod = null;
        fargoMutantMod = null;
        bossChecklistMod = null;
        postSetupDone = false;
    }

    internal static void RefreshProbes()
    {
        Detected.Clear();
        magicStorageMod = null;
        magicStorageSupported = false;
        magicStorageReason = null;
        wingSlotExtraMod = null;
        readAllowMultipleWings = null;
        fargoSoulsMod = null;
        fargoMutantMod = null;
        bossChecklistMod = null;

        foreach (string modName in ModCompatLogic.KnownEcosystemMods)
        {
            if (!TryFindMod(modName, out Mod? mod) || mod == null) continue;
            string ver = mod.Version?.ToString() ?? "unknown";
            switch (modName)
            {
                case "MagicStorage":
                    magicStorageMod = mod;
                    magicStorageSupported = ProbeMagicStorage(mod, out magicStorageReason);
                    Detected[modName] = new(modName, ver, magicStorageSupported,
                        magicStorageSupported ? "签名校验通过" : (magicStorageReason ?? "签名不匹配"));
                    break;

                case "WingSlotExtra":
                    wingSlotExtraMod = mod;
                    readAllowMultipleWings = BindWingSlotMultipleConfig(mod);
                    Detected[modName] = new(modName, ver, true,
                        readAllowMultipleWings != null ? "通用扩展栏+多翅膀配置" : "通用扩展栏");
                    break;

                case "BossChecklist":
                    bossChecklistMod = mod;
                    Detected[modName] = new(modName, ver, true, "动态 Boss/事件目录");
                    break;

                case "FargowiltasSouls":
                    fargoSoulsMod = mod;
                    Detected[modName] = new(modName, ver, true, "模式与进度探针+扩展栏");
                    break;

                case "Fargowiltas":
                    fargoMutantMod = mod;
                    Detected[modName] = new(modName, ver, true, "商店与环境探针");
                    break;

                case "AlchemistNPCLite":
                    Detected[modName] = new(modName, ver, true, "原生多商店 NPC");
                    break;

                case "RecipeBrowser":
                    Detected[modName] = new(modName, ver, true, "与原生配方表并存");
                    break;

                case "OreExcavator":
                    Detected[modName] = new(modName, ver, true, "已识别(22D接入连锁Call)");
                    break;

                case "ImproveGame":
                    Detected[modName] = new(modName, ver, true, "已识别(22D接入机制感知)");
                    break;

                case "Luminance":
                    Detected[modName] = new(modName, ver, true, "前置渲染库");
                    break;
            }
        }
    }

    internal static bool TryGetMagicStorage(out Mod? mod, out string failureReason)
    {
        if (!postSetupDone && magicStorageMod == null && TryFindMod("MagicStorage", out _))
            RefreshProbes();

        if (magicStorageMod == null)
        {
            mod = null;
            failureReason = "[TPA] 未启用魔法存储（Magic Storage）模组。";
            return false;
        }
        if (!magicStorageSupported)
        {
            mod = null;
            failureReason = $"[TPA] 当前魔法存储版本 {magicStorageMod.Version} 未通过接口签名校验：{magicStorageReason ?? "未知不兼容"}。";
            return false;
        }
        mod = magicStorageMod;
        failureReason = "";
        return true;
    }

    internal static bool AllowMultipleWings()
    {
        if (readAllowMultipleWings == null) return false;
        try { return readAllowMultipleWings(); }
        catch { return false; }
    }

    internal static bool FargoEternityMode() => TryCallBool(fargoSoulsMod, "EternityMode");
    internal static bool FargoMasochistMode() => TryCallBool(fargoSoulsMod, "MasochistMode");
    internal static bool FargoDoubleTapDashDisabled() => TryCallBool(fargoMutantMod, "DoubleTapDashDisabled");
    internal static bool FargoSwarmActive() => TryCallBool(fargoMutantMod, "SwarmActive");

    internal static string? ModeSummary()
    {
        if (fargoSoulsMod == null) return null;
        if (FargoMasochistMode()) return "法狗受虐模式";
        if (FargoEternityMode()) return "法狗永恒模式";
        return null;
    }

    internal static string DescribeSummary() => ModCompatLogic.FormatRegistrySummary(
        Entries,
        ModeSummary(),
        ModAccessorySlots.LoadedSlotCount,
        ModProgressionCatalog.ModdedCount);

    internal static bool TryCallBool(Mod? mod, params object[] args)
    {
        if (mod == null || args.Length == 0) return false;
        try { return mod.Call(args) is true; }
        catch { return false; }
    }

    private static bool TryFindMod(string name, out Mod? mod)
    {
        try { return ModLoader.TryGetMod(name, out mod); }
        catch
        {
            mod = null;
            return false;
        }
    }

    // Fail-closed reflection signature verification for MagicStorage >= 0.7.0.0.
    // Guarantees all types, fields, properties, and methods MagicNetwork invokes exist with exact shapes.
    internal static bool ProbeMagicStorage(Mod mod, out string? reason)
    {
        reason = null;
        if (!ModCompatLogic.IsVersionAtLeast(mod.Version, MinMagicStorageVersion))
        {
            reason = $"最低要求 {MinMagicStorageVersion}，当前为 {mod.Version}";
            return false;
        }
        try
        {
            Assembly? asm = mod.Code;
            if (asm == null) { reason = "未找到程序集"; return false; }

            Type? security = asm.GetType("MagicStorage.Common.Systems.SecuritySystem");
            Type? netHelper = asm.GetType("MagicStorage.NetHelper");
            Type? component = asm.GetType("MagicStorage.Components.TEStorageComponent");
            Type? heart = asm.GetType("MagicStorage.Components.TEStorageHeart");
            Type? craftingAccess = asm.GetType("MagicStorage.Components.TECraftingAccess");
            Type? storageUnit = asm.GetType("MagicStorage.Components.TEStorageUnit");
            Type? craftingGui = asm.GetType("MagicStorage.CraftingGUI");
            if (security == null || netHelper == null || component == null || heart == null ||
                craftingAccess == null || storageUnit == null || craftingGui == null)
            {
                reason = "缺少关键类型（SecuritySystem/NetHelper/TEStorage*/CraftingGUI）";
                return false;
            }

            if (security.GetMethod("CanPlayerAccessImmediately", [typeof(Player), typeof(int)])?.ReturnType != typeof(bool))
            { reason = "SecuritySystem.CanPlayerAccessImmediately 签名不匹配"; return false; }

            MethodInfo? enter = security.GetMethod("CreateAccessContext", [typeof(int)]);
            if (enter == null || enter.ReturnType.GetMethod("Dispose", Type.EmptyTypes) == null)
            { reason = "SecuritySystem.CreateAccessContext 签名不匹配"; return false; }

            if (netHelper.GetMethod("SendRefreshNetworkItems", [typeof(Point16), typeof(bool), typeof(int[])]) == null)
            { reason = "NetHelper.SendRefreshNetworkItems 签名不匹配"; return false; }

            FieldInfo? assigned = component.GetField("assignedNetwork", BindingFlags.Instance | BindingFlags.NonPublic);
            if (assigned == null || assigned.FieldType != typeof(int))
            { reason = "TEStorageComponent.assignedNetwork 字段不匹配"; return false; }

            if (component.GetMethod("GetHeart", Type.EmptyTypes) == null)
            { reason = "TEStorageComponent.GetHeart 缺失"; return false; }

            if (heart.GetMethod("GetStorageUnits", Type.EmptyTypes) == null ||
                heart.GetMethod("GetStoredItems", Type.EmptyTypes) == null ||
                heart.GetMethod("AnyClientUsingThis", Type.EmptyTypes)?.ReturnType != typeof(bool) ||
                heart.GetMethod("TryWithdraw", [typeof(Item), typeof(bool), typeof(Player), typeof(bool)])?.ReturnType != typeof(Item) ||
                heart.GetMethod("TryDeposit", [typeof(Item), typeof(Player)]) == null)
            { reason = "TEStorageHeart 读写方法签名不匹配"; return false; }

            FieldInfo? stations = craftingAccess.GetField("stations");
            if (stations == null || stations.FieldType != typeof(List<Item>))
            { reason = "TECraftingAccess.stations 字段不匹配"; return false; }

            if (storageUnit.GetProperty("Inactive")?.PropertyType != typeof(bool) ||
                storageUnit.GetProperty("Capacity")?.PropertyType != typeof(int) ||
                storageUnit.GetProperty("NumItems")?.PropertyType != typeof(int))
            { reason = "TEStorageUnit 容量属性不匹配"; return false; }

            MethodInfo? commit = craftingGui.GetMethod("HandleCraftWithdrawAndDeposit",
                BindingFlags.Static | BindingFlags.NonPublic, null,
                [heart, typeof(List<Item>), typeof(List<Item>)], null);
            if (commit == null || commit.ReturnType != typeof(List<Item>))
            { reason = "CraftingGUI.HandleCraftWithdrawAndDeposit 签名不匹配"; return false; }

            return true;
        }
        catch (Exception ex)
        {
            reason = ex.Message;
            return false;
        }
    }

    private static Func<bool>? BindWingSlotMultipleConfig(Mod mod)
    {
        try
        {
            Type? cfgType = mod.Code?.GetType("WingSlotExtra.WingSlotGameplayConfig");
            PropertyInfo? prop = cfgType?.GetProperty("AllowMultipleWings", BindingFlags.Instance | BindingFlags.Public);
            if (cfgType == null || prop == null || prop.PropertyType != typeof(bool)) return null;
            MethodInfo? getInstance = typeof(ModContent).GetMethod(nameof(ModContent.GetInstance), Type.EmptyTypes)
                ?.MakeGenericMethod(cfgType);
            if (getInstance == null) return null;
            return () =>
            {
                object? cfg = getInstance.Invoke(null, null);
                return cfg != null && prop.GetValue(cfg) is true;
            };
        }
        catch
        {
            return null;
        }
    }
}
