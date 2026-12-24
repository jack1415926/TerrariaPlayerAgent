using System;
using System.Text.RegularExpressions;

namespace TerrariaPlayerAgent.Common;

internal static class CompanionInput
{
    internal static bool TryAddress(string message, bool privateMode, string name, out string text)
    {
        text = message.Trim();
        if (text.Length == 0 || text.StartsWith('/')) return false;
        if (!text.StartsWith('@')) return privateMode;
        return StripMention(name, ref text) || StripMention("Agent Demo", ref text) || StripMention("队友", ref text);
    }

    private static bool StripMention(string name, ref string text)
    {
        if (name.Length == 0 || !text.StartsWith("@" + name, StringComparison.OrdinalIgnoreCase)) return false;
        int end = name.Length + 1;
        if (text.Length <= end || (!char.IsWhiteSpace(text[end]) && text[end] is not (':' or '：'))) return false;
        text = text[end..].TrimStart(' ', '\t', ':', '：').Trim();
        return text.Length > 0;
    }

    internal static bool IsConfirmation(string text) => text.IndexOfAny(['?', '？']) < 0 &&
        MultiplayerLocalGoals.Normalize(text) is "确认" or "确认执行" or "就这么做" or "就这样做" or "开始吧" or "执行吧" or
            "好，就这么做" or "好,就这么做";

    internal static bool IsCancellation(string text)
    {
        string line = MultiplayerLocalGoals.Normalize(text);
        return line is "算了" or "算了吧" or "取消" or "不用了" or "别执行" or "不要执行" or "不确认" or "取消确认" ||
            MultiplayerLocalGoals.Parse(line) == MultiplayerLocalGoal.Stop ||
            Regex.IsMatch(line, @"^(?:算了[，,]\s*)?(?:先|暂时)?(?:别|不要|不用)(?:再|继续)?(?:挖(?:矿)?|采集|做|施工|整理)(?:了|吧)?$");
    }

    internal static bool IsSocial(string text) => text is "你好" or "嗨" or "谢谢" or "辛苦了" or "晚安" or "早上好" or
        "好" or "好的" or "可以";
}
