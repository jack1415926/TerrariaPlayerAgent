using System;
using System.Text.RegularExpressions;

namespace TerrariaPlayerAgent.Common;

internal enum SummonWaitTarget { None, Night, Day, Ready }

internal sealed record SummonRequest(
    bool IsQuery,
    bool WaitForCondition,
    SummonWaitTarget WaitTarget,
    string? TargetText,
    bool FromInventory);

// Pure C# parser and policy helper for 18B Boss summon items and Event trigger items.
internal static class SummonPolicy
{
    private static readonly Regex StructuredCommand = new(
        @"^summon(?:\s+(?<subcmd>check|status|wait|use))?(?:\s+(?<target>.+))?$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex QueryPattern = new(
        @"^(?:(?:请|帮我)\s*)?(?:(?:现在|目前|当前)?(?:能(?:不能)?|可(?:不)?可以|是否(?:可以|能))?(?:召唤|触发|开启|使用)(?<target>.+?)(?:吗|么)?|检查(?:一下)?(?<check>.+?)?(?:召唤|触发)条件|召唤(?:物)?状态|背包里?(?:有什么|有哪些)(?:Boss|boss)?召唤物)$",
        RegexOptions.Compiled);

    private static readonly Regex WaitPattern = new(
        @"^(?:(?:请|帮我)\s*)?等(?:到|至)?(?<cond>晚上|夜晚|夜里|夜间|天黑|入夜|白天|天亮|日出|条件满足|事件结束|当前事件结束|安全|空闲)再?(?:帮我\s*)?(?:使用|用|召唤|触发|开启)(?<target>.+)$",
        RegexOptions.Compiled);

    private static readonly Regex DirectPattern = new(
        @"^(?:(?:请|帮我)\s*)?(?:(?<bag>用背包里?(?:的)?(?:召唤物|物品)?(?:来|去)?)\s*)?(?:召唤|触发|开启)(?<target>.+)$",
        RegexOptions.Compiled);

    private static readonly Regex UseSummonItemPattern = new(
        @"^(?:(?:请|帮我)\s*)?(?:使用|用)(?:背包里?(?:的)?)?(?<target>(?:这个|那个)?(?:Boss|boss)?召唤物|可疑眼球|史莱姆王冠|蠕虫诱饵|血腥脊椎|憎恶之蜂|鹿华|机械魔眼|机械蠕虫|机械骷髅头|奥库瑞姆剃刀|明胶水晶|天界符|哥布林战旗|水晶雪球|海盗地图|南瓜月勋章|调皮礼物|日耀碑牌|血泪|松露虫|向导巫毒娃娃|丛林蜥蜴电池)$",
        RegexOptions.Compiled);

    private static bool IsNonBossSummonPhrase(string normalized) =>
        normalized.Contains("坐骑") ||
        normalized.Contains("宠物") ||
        normalized.Contains("照明") ||
        normalized.Contains("矿车") ||
        normalized.Contains("仆从") ||
        normalized.Contains("哨兵") ||
        normalized.Contains("法杖") ||
        normalized.Contains("攻击");

    internal static bool IsSummonQuery(string normalized)
    {
        if (string.IsNullOrWhiteSpace(normalized) || IsNonBossSummonPhrase(normalized))
            return false;
        if (normalized is "召唤状态" or "召唤物状态" or "检查召唤条件" or "背包里有哪些召唤物" or "背包有哪些召唤物" or "背包里有什么召唤物")
            return true;
        if (normalized.StartsWith("summon check", StringComparison.OrdinalIgnoreCase) ||
            normalized.StartsWith("summon status", StringComparison.OrdinalIgnoreCase))
            return true;
        return (normalized.Contains("能不能召唤") || normalized.Contains("能召唤") || normalized.Contains("可以召唤") ||
                normalized.Contains("能不能触发") || normalized.Contains("能触发") || normalized.Contains("可以触发") ||
                normalized.Contains("检查召唤条件")) &&
               (normalized.Contains('吗') || normalized.Contains('么') || normalized.Contains("能不能") ||
                normalized.Contains("可不可以") || normalized.Contains("是否") || normalized.Contains("条件"));
    }

    internal static SummonRequest? TryParse(string original, string normalized, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(normalized) || IsNonBossSummonPhrase(normalized))
            return null;

        // 1. Structured command: summon [check|status|wait|use] [target]
        if (StructuredCommand.Match(normalized) is { Success: true } cmd)
        {
            string sub = cmd.Groups["subcmd"].Value.ToLowerInvariant();
            string? target = CleanTarget(cmd.Groups["target"].Value);
            if (sub is "check" or "status")
                return new SummonRequest(true, false, SummonWaitTarget.None, target, false);
            if (sub == "wait")
                return new SummonRequest(false, true, SummonWaitTarget.Ready, target, false);
            return new SummonRequest(false, false, SummonWaitTarget.None, target, false);
        }

        // 2. Read-only condition / inventory query
        if (IsSummonQuery(normalized))
        {
            Match q = QueryPattern.Match(normalized);
            string raw = q.Success
                ? (q.Groups["target"].Success ? q.Groups["target"].Value : q.Groups["check"].Value)
                : "";
            return new SummonRequest(true, false, SummonWaitTarget.None, CleanTarget(raw), normalized.Contains("背包"));
        }

        // Question punctuation without explicit query form should not trigger a write action.
        if (original.Contains('?') || original.Contains('？'))
            return null;

        // 3. Wait-then-trigger request
        if (WaitPattern.Match(normalized) is { Success: true } wait)
        {
            string cond = wait.Groups["cond"].Value;
            SummonWaitTarget wt = cond switch
            {
                "晚上" or "夜晚" or "夜里" or "夜间" or "天黑" or "入夜" => SummonWaitTarget.Night,
                "白天" or "天亮" or "日出" => SummonWaitTarget.Day,
                _ => SummonWaitTarget.Ready
            };
            string rawTarget = wait.Groups["target"].Value;
            return new SummonRequest(false, true, wt, CleanTarget(rawTarget), rawTarget.Contains("背包"));
        }

        // 4. Direct use of known summon item / "使用这个召唤物"
        if (UseSummonItemPattern.Match(normalized) is { Success: true } useItem)
        {
            string raw = useItem.Groups["target"].Value;
            return new SummonRequest(false, false, SummonWaitTarget.None, CleanTarget(raw), normalized.Contains("背包"));
        }

        // 5. Direct summon Boss / trigger Event
        if (DirectPattern.Match(normalized) is { Success: true } direct)
        {
            string rawTarget = direct.Groups["target"].Value.Trim();
            // Avoid capturing generic chat like "开启聊天" or "开启模式".
            if (rawTarget.Length == 0 || rawTarget.Contains("模式") || rawTarget.Contains("聊天") ||
                rawTarget.Contains("宝箱") || rawTarget.Contains("箱子") || rawTarget.Contains("礼盒") ||
                rawTarget.Contains("宝藏袋") || rawTarget.Contains("木匣") || rawTarget.Contains("门"))
                return null;
            return new SummonRequest(false, false, SummonWaitTarget.None, CleanTarget(rawTarget),
                direct.Groups["bag"].Success || normalized.Contains("背包"));
        }

        return null;
    }

    internal static string? CleanTarget(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        string s = raw.Trim();
        s = Regex.Replace(s, @"^(?:一下|一个|一次|这个|那个|这件|那件|背包里?(?:的)?|我(?:们)?的?)", "").Trim();
        s = Regex.Replace(s, @"(?:的?(?:Boss|boss)?召唤物|召唤物|事件)$", m =>
        {
            string before = s[..m.Index].Trim();
            return before.Length > 0 ? "" : m.Value;
        }).Trim();
        if (s is "" or "这个Boss" or "这个boss" or "Boss" or "boss" or "这个召唤物" or "召唤物" or "这个事件" or "事件")
            return null;
        return s;
    }

    internal static string DescribeWaitTarget(SummonWaitTarget target) => target switch
    {
        SummonWaitTarget.Night => "夜晚",
        SummonWaitTarget.Day => "白天",
        SummonWaitTarget.Ready => "条件满足",
        _ => "就绪"
    };
}
