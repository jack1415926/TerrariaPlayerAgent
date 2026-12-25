using System;
using System.IO;
using System.Text.RegularExpressions;

namespace TerrariaPlayerAgent.Common;

public enum CompanionRoleMode : byte
{
    Combat = 0,
    Logistics = 1
}

// Pure-C# authoritative role & capability configuration for AI companions.
// Explicitly decouples Player.active from combat permission (AllowCombat)
// and native multiplayer difficulty player counting (CountInDifficultyScaling),
// while managing both through the two UI-selected companion modes.
public readonly record struct CompanionRoleConfig(
    CompanionRoleMode Mode,
    bool AllowCombat,
    bool CountInDifficultyScaling)
{
    public const byte WireVersion = 1;
    public const int ProfileVersion = 1;

    public static readonly CompanionRoleConfig Combat = new(
        CompanionRoleMode.Combat,
        AllowCombat: true,
        CountInDifficultyScaling: true);

    public static readonly CompanionRoleConfig Logistics = new(
        CompanionRoleMode.Logistics,
        AllowCombat: false,
        CountInDifficultyScaling: false);

    // Legacy AI profiles default to Combat mode to preserve existing behavior.
    public static readonly CompanionRoleConfig Default = Combat;

    public bool IsCombat => Mode == CompanionRoleMode.Combat;
    public bool IsLogistics => Mode == CompanionRoleMode.Logistics;

    public string DisplayName => Mode switch
    {
        CompanionRoleMode.Logistics => "后勤助手",
        _ => "战斗队友"
    };

    public string ShortTag => Mode switch
    {
        CompanionRoleMode.Logistics => "后勤",
        _ => "战斗"
    };

    public string ModeKey => Mode switch
    {
        CompanionRoleMode.Logistics => "logistics",
        _ => "combat"
    };

    public static bool IsDefinedMode(byte raw) =>
        raw is (byte)CompanionRoleMode.Combat or (byte)CompanionRoleMode.Logistics;

    public static CompanionRoleConfig FromMode(CompanionRoleMode mode) => mode switch
    {
        CompanionRoleMode.Logistics => Logistics,
        _ => Combat
    };

    public bool TryValidate(out CompanionRoleConfig normalized, out string? error)
    {
        normalized = default;
        if (!IsDefinedMode((byte)Mode))
        {
            error = $"不支持的角色模式编号（{(byte)Mode}）。";
            return false;
        }
        CompanionRoleConfig canonical = FromMode(Mode);
        if (AllowCombat != canonical.AllowCombat || CountInDifficultyScaling != canonical.CountInDifficultyScaling)
        {
            error = "角色模式与底层权限配置不一致。";
            return false;
        }
        normalized = canonical;
        error = null;
        return true;
    }

    // Lenient fallback when restoring saved profiles.
    public static CompanionRoleConfig SanitizeForRestore(byte rawMode) =>
        IsDefinedMode(rawMode) ? FromMode((CompanionRoleMode)rawMode) : Default;

    public void Write(BinaryWriter writer)
    {
        writer.Write(WireVersion);
        writer.Write((byte)Mode);
        writer.Write(AllowCombat);
        writer.Write(CountInDifficultyScaling);
    }

    public static bool TryRead(BinaryReader reader, out CompanionRoleConfig config, out string? error)
    {
        config = default;
        try
        {
            byte version = reader.ReadByte();
            if (version != WireVersion)
            {
                error = $"不支持的角色模式同步协议版本（v{version}）。";
                return false;
            }
            byte modeRaw = reader.ReadByte();
            bool allowCombat = reader.ReadBoolean();
            bool countDifficulty = reader.ReadBoolean();
            config = new CompanionRoleConfig((CompanionRoleMode)modeRaw, allowCombat, countDifficulty);
            error = null;
            return true;
        }
        catch (Exception ex) when (ex is EndOfStreamException or IOException)
        {
            error = "角色模式数据包不完整或已损坏。";
            return false;
        }
    }

    // Compact 1-byte bitfield embedded in the 6-tick StateKind packet.
    public byte PackStateFlags(bool switchBlocked)
    {
        byte flags = 0;
        if (IsLogistics) flags |= 1 << 0;
        if (AllowCombat) flags |= 1 << 1;
        if (CountInDifficultyScaling) flags |= 1 << 2;
        if (switchBlocked) flags |= 1 << 3;
        return flags;
    }

    public static CompanionRoleConfig UnpackStateFlags(byte flags, out bool switchBlocked)
    {
        switchBlocked = (flags & (1 << 3)) != 0;
        CompanionRoleMode mode = (flags & (1 << 0)) != 0 ? CompanionRoleMode.Logistics : CompanionRoleMode.Combat;
        bool allowCombat = (flags & (1 << 1)) != 0;
        bool countDifficulty = (flags & (1 << 2)) != 0;
        var raw = new CompanionRoleConfig(mode, allowCombat, countDifficulty);
        return raw.TryValidate(out var normalized, out _) ? normalized : FromMode(mode);
    }
}

public static class CompanionRoleQuery
{
    public const string LogisticsCombatDeniedReply =
        "[TPA] 当前角色定位为「后勤助手」，不允许主动攻击、反击或接受会造成伤害的战斗任务，也不会自动切换模式。如需参战，请在 AI 角色设置中切换为「战斗队友」。";

    public const string SwitchViaSettingsOnlyReply =
        "[TPA] 角色模式只能由你在 AI 角色设置界面中手动切换并由服务端确认，不能通过对话或模型自动切换。";

    private static readonly Regex ModeQuestionPattern = new(
        @"(?:(?:你|队友)(?:现在|目前|当前)?(?:是什么|是哪[个种]|处于什么)?(?:模式|定位|角色定位)|(?:当前|现在|目前)(?:的)?(?:模式|角色模式|角色定位)|查看(?:角色)?(?:模式|定位))",
        RegexOptions.CultureInvariant);

    private static readonly Regex CombatCapabilityQuestionPattern = new(
        @"^(?:(?:你|队友)(?:现在|目前|当前)?(?:会|能|可以|要不要|是否)(?:不|没)?(?:会|能)?(?:主动)?(?:打怪|攻击敌怪|战斗|反击|自动反击|自卫|主动自卫|追击|参战|打\s*boss)(?:吗|么)?|(?:你|队友)(?:现在|目前|当前)?(?:会|能)主动攻击(?:吗|么)?)$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private static readonly Regex ScalingQuestionPattern = new(
        @"(?:(?:你|队友)(?:现在|目前|当前)?(?:会不会|会被|会|是否|能|算不算|算|计不计入|计入|影响).{0,10}(?:boss|人数|难度|血量|缩放|入侵)|(?:boss\s*战?人数|多人难度(?:缩放)?|人数缩放))",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private static readonly Regex ModeSwitchCommandPattern = new(
        @"^(?:请(?:你)?\s*)?(?:帮我\s*)?(?:把(?:你|自己|模式|定位)\s*)?(?:切换|改|换|调整|设置|调)(?:成|为|到)?\s*(?:战斗(?:队友|模式)?|后勤(?:助手|模式)?)$",
        RegexOptions.CultureInvariant);

    public static bool IsModeSwitchRequest(string normalized) =>
        ModeSwitchCommandPattern.IsMatch(normalized);

    public static bool IsRoleQuery(string text, string normalized) =>
        ModeQuestionPattern.IsMatch(normalized) ||
        CombatCapabilityQuestionPattern.IsMatch(normalized) ||
        ScalingQuestionPattern.IsMatch(normalized) ||
        (text.IndexOfAny(['?', '？']) >= 0 &&
         (normalized.Contains("后勤助手") || normalized.Contains("战斗队友") ||
          normalized.Contains("后勤模式") || normalized.Contains("战斗模式")));

    public static bool TryAnswer(string text, string normalized, CompanionRoleConfig role,
        bool holdFire, string? fireRestriction, bool switchBlocked, string? switchBlockReason, out string reply)
    {
        if (IsModeSwitchRequest(normalized))
        {
            reply = SwitchViaSettingsOnlyReply;
            return true;
        }
        if (!IsRoleQuery(text, normalized))
        {
            reply = "";
            return false;
        }

        string combatText;
        if (!role.AllowCombat)
        {
            combatText = "不会主动打怪、不接受伤害类战斗任务，也不触发自动反击或追击（仍保留避险撤退、治疗和采集/制作/仓储/施工等后勤能力）";
        }
        else if (holdFire)
        {
            combatText = $"具备战斗权限，但当前临时处于{fireRestriction ?? "禁攻"}状态（说「允许攻击」可恢复）";
        }
        else
        {
            combatText = "允许主动战斗、指定攻击、Boss 战和自动自卫，同时保留全部非战斗后勤能力";
        }

        string scalingText = role.CountInDifficultyScaling
            ? "会按原生规则计入适用的多人 Boss 血量与入侵人数缩放（不重复计算，普通模式不受人数倍率影响）"
            : "已从适用的多人 Boss 血量、入侵规模等原生战斗难度人数统计中排除";

        string switchText = switchBlocked && !string.IsNullOrWhiteSpace(switchBlockReason)
            ? $"。当前暂不可切换模式：{switchBlockReason}"
            : "。如需调整，请在控制面板点击「角色设置」手动切换。";

        reply = $"[TPA] 当前模式为「{role.DisplayName}」：{combatText}；难度缩放方面，{scalingText}{switchText}";
        return true;
    }

    // Detects clear direct attack orders so Logistics mode can give a dedicated explanation
    // across all 14.1P entrypoints (private chat, panel log, /tpamp goal) even when offline.
    public static bool IsDirectCombatOrder(string text, string normalized)
    {
        if (MultiplayerLocalGoals.BlocksWrite(text, normalized)) return false;
        if (normalized is "再次攻击" or "再攻击一次" or "再打一次" or "再射一次" or "继续攻击" or "继续打" or "攻击")
            return true;
        if (MultiplayerLocalGoals.IsCombatDiscussion(text)) return false;
        bool wantsTarget = text.Contains("傀儡") || text.Contains("假人") || text.Contains("史莱姆") ||
            text.Contains("敌怪") || text.Contains("怪") || text.Contains("Boss", StringComparison.OrdinalIgnoreCase);
        return MultiplayerLocalGoals.StartsCombatOrder(normalized) &&
            (text.Contains("攻击") || text.Contains("打中") || text.Contains("击中") || text.Contains("命中") ||
             text.Contains("射") || text.Contains("消灭") || text.Contains("打死") || text.Contains("击败") ||
             (wantsTarget && (text.Contains("打") || text.Contains("刺") || text.Contains("杀"))));
    }
}
