using System;
using System.Text.RegularExpressions;

namespace TerrariaPlayerAgent.Common;

internal enum MultiplayerLocalGoal { Follow, Wait, Return, Stop, HoldFire, AllowFire, Stay }

internal static class MultiplayerLocalGoals
{
    private static readonly char[] Separators = { '，', ',', '、', '；', ';', '。', '.', '！', '!', '？', '?' };

    internal static string Normalize(string text)
    {
        int end = text.Length;
        while (end > 0 && (char.IsWhiteSpace(text[end - 1]) || Array.IndexOf(Separators, text[end - 1]) >= 0))
            end--;
        return text[..end].TrimStart();
    }

    internal static bool AllowsFallDamage(string normalized) => normalized is "跟随我，允许摔伤" or "跟随我,允许摔伤";

    internal static MultiplayerLocalGoal? Parse(string text) => Normalize(text).ToLowerInvariant() switch
    {
        "跟随" or "跟随我" or "跟我走" or "继续跟随" or "请跟随我" or "跟随我，允许摔伤" or "跟随我,允许摔伤" => MultiplayerLocalGoal.Follow,
        "等候" or "等一下" or "原地等候" or "原地等我" => MultiplayerLocalGoal.Wait,
        "回来" or "回来我身边" or "回到我身边" or "请回来" => MultiplayerLocalGoal.Return,
        "stop" or "停止" or "停下" or "停一下" or "取消任务" => MultiplayerLocalGoal.Stop,
        "别动" or "不要移动" => MultiplayerLocalGoal.Stay,
        "停手" or "禁止攻击" or "停止攻击" or "不要攻击" or "别打了" => MultiplayerLocalGoal.HoldFire,
        "允许攻击" or "恢复自卫" => MultiplayerLocalGoal.AllowFire,
        _ => null
    };

    internal static bool StartsCombatOrder(string text) => Regex.IsMatch(text,
        @"^(?:请(?:你)?|帮我|你)?\s*(?:再|继续|先)?\s*(?:站远一点[，,]|靠近|走近|接近|过去|使用|用|拿|换上|攻击|打|击中|命中|射|消灭|击败|刺|杀)");

    internal static bool HasCeaseFireClause(string text) =>
        IsCeaseFire(text.Split(['，', ',', '；', ';'], 2)[0].Trim());

    internal static bool BlocksWrite(string text, string normalized)
    {
        if (Regex.IsMatch(text, @"[?？]") ||
            Regex.IsMatch(normalized, @"(?:吗|么|如何|为什么|能不能|要不要|会不会|是否|可不可以|能否|可否|怎么办|会怎样|会怎么样|是什么)$") ||
            Regex.IsMatch(normalized, @"^(?:怎么|如何|为什么|如果|假如|要是|假设|例如|比如|我说|他说|她说|你说|我(?:觉得|想问|不想|不需要)|你(?:能不能|可不可以|会不会|能否|可否|是否|能|可以))"))
            return true;
        return Parse(normalized) == null && !HasCeaseFireClause(normalized) &&
            Regex.IsMatch(normalized, @"^\s*(?:请(?:你)?\s*)?(?:先|暂时)?\s*(?:别|不要|不用|不必|不准|禁止|无需|不许|千万别)");
    }

    // Questions, reported speech and conditions never grant a combat goal.
    internal static bool IsCombatDiscussion(string text) =>
        Regex.IsMatch(text, "攻击|打|射|命中|击中|消灭|击败|刺|杀|停手") &&
        Regex.IsMatch(text, "[?？吗么“”「」『』‘’\"']|能否|能不能|可否|会不会|是否|可以不|如何|为什么|假如|如果|要是|一旦|等我|说|例如|比如|能不|能攻击|先别.*再|你会|可不可以|你能|能打|可以攻击|允许攻击.+");

    internal static bool IsCeaseFire(string text) =>
        Regex.IsMatch(text, @"^(?:请|请你|你)?\s*(?:先|暂时)?(?:不要|别|不准|禁止|停止|不用|别再|不要再)\s*(?:主动)?(?:攻击|打|射击|击杀|杀|消灭)[^，。；,;]*$");

    internal static bool AmbiguousCombat(string text) =>
        Regex.IsMatch(text, "攻击|打|射|命中|击中|消灭|击败|刺|杀") &&
        Regex.IsMatch(text, "不|别|禁止|停止攻击|取消攻击|停手后|勿|严禁");

    internal static string? Unsupported(string text)
    {
        string[] clauses = Normalize(text).Split(Separators,
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (clauses.Length > 1)
        {
            foreach (string clause in clauses)
                if (Parse(clause) != null) return "请把同行或停止指令单独发送。";
        }
        if (text.Contains("拾取") || text.Contains("捡"))
            return "请说要捡的物品，例如「捡起地上的木材」。";
        if (text.Contains("挖") && (text.Contains("土") || text.Contains("方块")))
            return "请说要挖的资源和方向，例如「收集10个泥土块」或「向下挖」。";
        if (text.Contains("砍") && text.Contains("树"))
            return "当前只能按数量采集，请说「帮我收集 10 个木材」。";
        return null;
    }
}
