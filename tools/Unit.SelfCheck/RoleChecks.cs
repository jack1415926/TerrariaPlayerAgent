using System;
using System.IO;
using TerrariaPlayerAgent.Common;

namespace TerrariaPlayerAgent.UnitSelfCheck;

// Offline checks for 15.2P CompanionRoleConfig, wire/state-flag roundtrips,
// validation, legacy defaults, and natural language role queries/denials.
internal static class RoleChecks
{
    public static void Run(CheckRunner r)
    {
        DefaultsAndDecoupledSemantics(r);
        ValidationAndRestoreFallback(r);
        WireAndStateFlagsRoundtrip(r);
        NaturalLanguageQueriesAndDenials(r);
    }

    private static void DefaultsAndDecoupledSemantics(CheckRunner r)
    {
        r.Check("default role is Combat for legacy compatibility",
            CompanionRoleConfig.Default == CompanionRoleConfig.Combat &&
            CompanionRoleConfig.Default.IsCombat &&
            !CompanionRoleConfig.Default.IsLogistics);

        r.Check("Combat role grants combat and multiplayer difficulty scaling",
            CompanionRoleConfig.Combat.AllowCombat &&
            CompanionRoleConfig.Combat.CountInDifficultyScaling &&
            CompanionRoleConfig.Combat.DisplayName == "战斗队友");

        r.Check("Logistics role revokes combat and excludes difficulty scaling",
            !CompanionRoleConfig.Logistics.AllowCombat &&
            !CompanionRoleConfig.Logistics.CountInDifficultyScaling &&
            CompanionRoleConfig.Logistics.DisplayName == "后勤助手");

        r.Check("FromMode maps both modes canonically",
            CompanionRoleConfig.FromMode(CompanionRoleMode.Combat) == CompanionRoleConfig.Combat &&
            CompanionRoleConfig.FromMode(CompanionRoleMode.Logistics) == CompanionRoleConfig.Logistics);
    }

    private static void ValidationAndRestoreFallback(CheckRunner r)
    {
        r.Check("Combat validates cleanly",
            CompanionRoleConfig.Combat.TryValidate(out var c, out string? e1) && e1 == null && c == CompanionRoleConfig.Combat);
        r.Check("Logistics validates cleanly",
            CompanionRoleConfig.Logistics.TryValidate(out var l, out string? e2) && e2 == null && l == CompanionRoleConfig.Logistics);

        var mismatched = new CompanionRoleConfig(CompanionRoleMode.Logistics, AllowCombat: true, CountInDifficultyScaling: false);
        r.Check("mismatched capability flags rejected", !mismatched.TryValidate(out _, out string? e3) && e3 != null);

        var unknownMode = new CompanionRoleConfig((CompanionRoleMode)99, AllowCombat: true, CountInDifficultyScaling: true);
        r.Check("unknown role mode rejected", !unknownMode.TryValidate(out _, out string? e4) && e4 != null);

        r.Check("restore fallback recovers Combat for unknown mode byte",
            CompanionRoleConfig.SanitizeForRestore(99) == CompanionRoleConfig.Combat);
        r.Check("restore fallback preserves Logistics mode byte",
            CompanionRoleConfig.SanitizeForRestore((byte)CompanionRoleMode.Logistics) == CompanionRoleConfig.Logistics);
    }

    private static void WireAndStateFlagsRoundtrip(CheckRunner r)
    {
        foreach (var role in new[] { CompanionRoleConfig.Combat, CompanionRoleConfig.Logistics })
        {
            using var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms, System.Text.Encoding.UTF8, leaveOpen: true))
                role.Write(w);
            ms.Position = 0;
            using var rd = new BinaryReader(ms, System.Text.Encoding.UTF8, leaveOpen: true);
            r.Check($"wire read succeeds for {role.ModeKey}",
                CompanionRoleConfig.TryRead(rd, out var decoded, out string? err) && err == null && decoded == role);
        }

        using (var badVer = new MemoryStream(new byte[] { 99, 0, 1, 1 }))
        using (var rd = new BinaryReader(badVer))
            r.Check("unsupported role wire version rejected", !CompanionRoleConfig.TryRead(rd, out _, out _));

        using (var truncated = new MemoryStream(new byte[] { CompanionRoleConfig.WireVersion, 1 }))
        using (var rd = new BinaryReader(truncated))
            r.Check("truncated role payload rejected cleanly", !CompanionRoleConfig.TryRead(rd, out _, out _));

        byte combatOpen = CompanionRoleConfig.Combat.PackStateFlags(switchBlocked: false);
        var u1 = CompanionRoleConfig.UnpackStateFlags(combatOpen, out bool b1);
        r.Check("state flags roundtrip Combat unlocked", u1 == CompanionRoleConfig.Combat && !b1);

        byte logisticsLocked = CompanionRoleConfig.Logistics.PackStateFlags(switchBlocked: true);
        var u2 = CompanionRoleConfig.UnpackStateFlags(logisticsLocked, out bool b2);
        r.Check("state flags roundtrip Logistics locked", u2 == CompanionRoleConfig.Logistics && b2);
    }

    private static void NaturalLanguageQueriesAndDenials(CheckRunner r)
    {
        bool Ask(string text, CompanionRoleConfig role, out string reply, bool blocked = false) =>
            CompanionRoleQuery.TryAnswer(text, MultiplayerLocalGoals.Normalize(text), role,
                holdFire: false, fireRestriction: null, switchBlocked: blocked,
                switchBlockReason: blocked ? "当前正在进行 Boss 战" : null, out reply);

        r.Check("answers mode query in Combat mode",
            Ask("你现在是什么模式？", CompanionRoleConfig.Combat, out string r1) &&
            r1.Contains("战斗队友") && r1.Contains("计入"));

        r.Check("answers active combat query in Logistics mode",
            Ask("你现在会主动打怪吗？", CompanionRoleConfig.Logistics, out string r2) &&
            r2.Contains("后勤助手") && r2.Contains("不会主动打怪"));

        r.Check("does not hijack specific-target combat questions",
            !Ask("你能攻击蓝史莱姆吗？", CompanionRoleConfig.Combat, out _));

        r.Check("answers boss scaling query in Logistics mode",
            Ask("你会被计入 Boss 战人数吗？", CompanionRoleConfig.Logistics, out string r3) &&
            r3.Contains("排除"));

        r.Check("reports live switch block reason when Boss active",
            Ask("你现在是什么模式？", CompanionRoleConfig.Combat, out string r4, blocked: true) &&
            r4.Contains("当前暂不可切换模式") && r4.Contains("Boss 战"));

        r.Check("refuses chat-based mode switch requests",
            Ask("切换为战斗模式", CompanionRoleConfig.Logistics, out string r5) &&
            r5 == CompanionRoleQuery.SwitchViaSettingsOnlyReply &&
            Ask("把你改成后勤助手", CompanionRoleConfig.Combat, out string r6) &&
            r6 == CompanionRoleQuery.SwitchViaSettingsOnlyReply);

        r.Check("detects direct combat orders for Logistics refusal without catching questions",
            CompanionRoleQuery.IsDirectCombatOrder("攻击蓝史莱姆一次", "攻击蓝史莱姆一次") &&
            CompanionRoleQuery.IsDirectCombatOrder("用木剑打傀儡", "用木剑打傀儡") &&
            CompanionRoleQuery.IsDirectCombatOrder("再次攻击", "再次攻击") &&
            !CompanionRoleQuery.IsDirectCombatOrder("你现在会主动打怪吗？", "你现在会主动打怪吗") &&
            !CompanionRoleQuery.IsDirectCombatOrder("帮我收集10个木材", "帮我收集10个木材"));
    }
}
