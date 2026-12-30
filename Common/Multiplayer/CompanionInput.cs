using System;
using System.Text.RegularExpressions;

namespace TerrariaPlayerAgent.Common;

internal static class CompanionInput
{
    private static readonly Regex InventoryQuery = new(
        @"^(?:(?:请)?(?:让我|给我)?(?:看看|看下|看一下|查看)(?:你的?)?(?<what>装备|整备|背包)|你(?:现在)?有(?:什么|哪些)(?<what>装备)|你的?(?<what>背包|装备)(?:里|中)?有(?:什么|哪些))$");
    private static readonly Regex Dismiss = new(
        @"^(?:请你?)?(?:下(?<slot>坐骑)|把(?<slot>坐骑|照明宠物|宠物)收(?:起来|起|回)|收(?:起|回)(?<slot>坐骑|照明宠物|宠物))吧?$");
    private static readonly Regex Equipment = new(
        @"^(?:请你?)?(?:把(?<item>\p{L}+?)(?:装上|装备上|穿上|戴上)|(?:装上|穿上|戴上)(?<item>\p{L}+?))吧?$");
    private static readonly Regex UseItem = new(
        @"^(?:请你?)?(?:使用|用)(?:[一1](?:个|颗|瓶|份))?(?<item>\p{L}+?)吧?$");

    // A courtesy or correction may wrap a simple movement request, never a write or a compound command.
    private static readonly Regex Movement = new(
        @"^(?:(?:算了|改一下)[，,]\s*)?(?:改成|换成|还是)?(?:麻烦你?|请你?|帮我)?(?:先)?(?<action>跟上我?|跟紧我|跟紧点|跟着我走?|跟我(?:一起)?走|跟我来|跟随我|来跟我走|在这(?:里)?等我|等我一下|原地等候|过来(?:帮我|我这边)?|来我身边|回来|回我这边)吧?$");

    internal static string NormalizeMovement(string text)
    {
        var match = Movement.Match(text);
        if (!match.Success) return text;
        return match.Groups["action"].Value switch
        {
            "在这等我" or "在这里等我" or "等我一下" or "原地等候" => "原地等候",
            "过来" or "过来帮我" or "过来我这边" or "来我身边" or "回来" or "回我这边" => "回来",
            _ => "跟随我"
        };
    }

    internal static string NormalizeQuery(string text) =>
        InventoryQuery.Match(text) is { Success: true } query
            ? query.Groups["what"].Value == "背包" ? "查看背包" : "查看整备"
            : text;

    // Only called after the write guard and more specific travel, summon and crafting orders.
    internal static string NormalizeSurvival(string text)
    {
        if (Dismiss.Match(text) is { Success: true } dismiss)
            return "解除" + dismiss.Groups["slot"].Value;
        if (Equipment.Match(text) is { Success: true } equip)
            return "装备" + equip.Groups["item"].Value;
        if (UseItem.Match(text) is { Success: true } use)
            return "使用" + use.Groups["item"].Value;
        return text;
    }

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

    internal enum Control { None, Confirm, RejectOffer, Dismiss, Stop }

    // Packet construction and server routing must agree on which phrases reference an offer.
    internal static Control ParseControl(string text, out string line)
    {
        line = MultiplayerLocalGoals.Normalize(text);
        if (line is "取消提议" or "不确认" or "取消确认" or "别执行" or "不要执行")
            return Control.RejectOffer;
        if (line is "算了" or "算了吧" or "取消" or "不用了") return Control.Dismiss;
        if (text.IndexOfAny(['?', '？']) < 0 && line is "确认" or "确认执行" or "就这么做" or "就这样做" or
            "开始吧" or "执行吧" or "好，就这么做" or "好,就这么做")
            return Control.Confirm;
        if (MultiplayerLocalGoals.Parse(line) == MultiplayerLocalGoal.Stop ||
            Regex.IsMatch(line, @"^(?:算了[，,]\s*)?(?:先|暂时)?(?:别|不要|不用)(?:再|继续)?(?:挖(?:矿)?|采集|做|施工|整理)(?:了|吧)?$"))
            return Control.Stop;
        return Control.None;
    }

    internal static bool ReferencesOffer(string text) =>
        ParseControl(text, out _) is Control.Confirm or Control.RejectOffer or Control.Dismiss;

    internal static bool IsSocial(string text) => text is "你好" or "嗨" or "谢谢" or "辛苦了" or "晚安" or "早上好" or
        "好" or "好的" or "可以";
}
