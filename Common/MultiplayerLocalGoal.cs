using System;

namespace TerrariaPlayerAgent.Common;

internal enum MultiplayerLocalGoal { Follow, Wait, Return, Stop }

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

    internal static MultiplayerLocalGoal? Parse(string text) => Normalize(text).ToLowerInvariant() switch
    {
        "跟随" or "跟随我" or "跟我走" or "继续跟随" or "请跟随我" => MultiplayerLocalGoal.Follow,
        "等候" or "等一下" or "原地等候" or "原地等我" => MultiplayerLocalGoal.Wait,
        "回来" or "回来我身边" or "回到我身边" or "请回来" => MultiplayerLocalGoal.Return,
        "stop" or "停止" or "停下" or "停一下" or "停手" or "别动" => MultiplayerLocalGoal.Stop,
        _ => null
    };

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
