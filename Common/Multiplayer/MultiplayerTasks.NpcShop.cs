using System;
using System.Linq;
using System.Text.RegularExpressions;
using Terraria;
using Terraria.ID;

namespace TerrariaPlayerAgent.Common;

public sealed partial class MultiplayerTasks
{
    private static readonly Regex NpcTalkPattern = new(
        @"^(?:请\s*)?(?:帮我\s*)?(?:去\s*)?(?:跟|和|向|找)(?<npc>[^，,；;。！？!?]+?)(?:对话|聊聊|聊聊天|说话|打个招呼|问候)$");
    private static readonly Regex NpcBrowsePattern = new(
        @"^(?:请\s*)?(?:帮我\s*)?(?:去\s*)?(?:看看|查看|查一下|查询|问问)(?<npc>[^，,；;。！？!?]+?)(?:今天|现在)?(?:卖什么|卖些什么|的商店|商店|有什么卖|卖什么东西)$");
    private static readonly Regex NpcBrowseShortPattern = new(
        @"^(?<npc>[^，,；;。！？!?]+?)(?:今天|现在)?(?:卖什么|卖些什么|的商店|商店)$");
    private static readonly Regex NpcBuyPattern = new(
        $@"^(?:请\s*)?(?:帮我\s*)?(?:去|向|找|从|在)(?<npc>[^，,；;。！？!?]+?)(?:那里|那儿|处|这里|商店|的商店)?(?:购买|买)(?<count>{WoodCollectionPolicy.QuantityPattern})?(?:个|块|件|份|瓶|支|把|根|颗|枚|组)?\s*(?<item>[^，,；;。！？!?]+)$");
    private static readonly Regex NpcSellFromBagPattern = new(
        $@"^(?:请\s*)?(?:帮我\s*)?(?:把|将)(?:背包里的?|身上的?)?(?<count>{WoodCollectionPolicy.QuantityPattern})?(?:个|块|件|份|瓶|支|把|根|颗|枚)?(?:多余的?)?\s*(?<item>[^，,；;。！？!?]+?)(?:卖给|出售给|卖到)(?<npc>[^，,；;。！？!?]+)$");
    private static readonly Regex NpcSellToPattern = new(
        $@"^(?:请\s*)?(?:帮我\s*)?(?:去|向|找)?(?<npc>[^，,；;。！？!?]+?)(?:那里|那儿|处)?(?:出售|卖掉|卖出|卖)(?:背包里的?)?(?<count>{WoodCollectionPolicy.QuantityPattern})?(?:个|块|件|份|瓶|支|把|根|颗|枚)?(?:多余的?)?\s*(?<item>[^，,；;。！？!?]+)$");
    private static readonly Regex NpcSellAnyPattern = new(
        $@"^(?:请\s*)?(?:帮我\s*)?(?:卖掉|出售|卖出)(?:背包里的?|身上的?)?(?<count>{WoodCollectionPolicy.QuantityPattern})?(?:个|块|件|份|瓶|支|把|根|颗|枚)?(?:多余的?)?\s*(?<item>[^，,；;。！？!?]+)$");
    private static readonly Regex ExcludeNpcClause = new(@"^(?<exclude>.+?)以外的(?<rest>.+)$");

    internal static bool IsReadOnlyNpcQuery(string normalized) =>
        normalized.ToLowerInvariant() is "附近npc" or "附近有哪些npc" or "附近有什么npc" or "附近商人" or "附近有哪些商人" or "附近有什么商人" ||
        NpcBrowsePattern.IsMatch(normalized) || NpcBrowseShortPattern.IsMatch(normalized);

    private bool? QueueNpcShop(string original, string normalized, int sender, Player actor, out string message,
        out bool unresolved, bool companionMessage = false)
    {
        unresolved = false;
        message = "";

        if (normalized.ToLowerInvariant() is "附近npc" or "附近有哪些npc" or "附近有什么npc" or "附近商人" or "附近有哪些商人" or "附近有什么商人")
        {
            var npcs = WorldNpcShop.Nearby(actor);
            message = npcs.Length == 0
                ? "[TPA] 附近没有可见的友好 NPC。"
                : "[TPA] 附近可见 NPC：" + string.Join("；", npcs.Take(12).Select(n => WorldNpcShop.DescribeNpc(actor, n))) + "。";
            return true;
        }

        if (NpcTalkPattern.Match(normalized) is { Success: true } talk)
        {
            if (original.Contains('?') || original.Contains('？')) return null;
            return TryStartNpcTask(original, sender, actor, "talk", talk.Groups["npc"].Value, 0, 0, out message, out unresolved);
        }

        Match browse = NpcBrowsePattern.Match(normalized);
        if (!browse.Success) browse = NpcBrowseShortPattern.Match(normalized);
        if (browse.Success)
        {
            return TryStartNpcTask(original, sender, actor, "browse", browse.Groups["npc"].Value, 0, 0, out message, out unresolved);
        }

        if (NpcBuyPattern.Match(normalized) is { Success: true } buy)
        {
            if (original.Contains('?') || original.Contains('？')) return null;
            return ParseAndStartTrade(original, sender, actor, "buy", buy.Groups["npc"].Value,
                buy.Groups["item"].Value, buy.Groups["count"].Value, out message, out unresolved);
        }

        Match sell = NpcSellFromBagPattern.Match(normalized);
        if (!sell.Success) sell = NpcSellToPattern.Match(normalized);
        if (sell.Success)
        {
            if (original.Contains('?') || original.Contains('？')) return null;
            return ParseAndStartTrade(original, sender, actor, "sell", sell.Groups["npc"].Value,
                sell.Groups["item"].Value, sell.Groups["count"].Value, out message, out unresolved, companionMessage);
        }

        if (NpcSellAnyPattern.Match(normalized) is { Success: true } sellAny)
        {
            if (original.Contains('?') || original.Contains('？')) return null;
            return ParseAndStartTrade(original, sender, actor, "sell", "",
                sellAny.Groups["item"].Value, sellAny.Groups["count"].Value, out message, out unresolved, companionMessage);
        }

        return null;
    }

    private bool ParseAndStartTrade(string original, int sender, Player actor, string action,
        string rawNpc, string rawItem, string rawCount, out string message, out bool unresolved, bool companionMessage = false)
    {
        unresolved = false;
        string itemText = rawItem.Trim().TrimStart('的', '个', '件', '把', '块', '瓶', '支').Trim();
        int quantity = string.IsNullOrWhiteSpace(rawCount) ? 1 : WoodCollectionPolicy.ParseQuantity(rawCount);
        if (quantity is < 1 or > WorldNpcShop.MaxTradeQuantity)
        {
            message = $"[TPA] 交易数量须在 1–{WorldNpcShop.MaxTradeQuantity} 之间。";
            return false;
        }
        int[] resolved = CraftingRequest.ResolveItem(itemText);
        if (resolved.Length != 1)
        {
            unresolved = true;
            message = $"[TPA] 无法唯一识别物品「{itemText}」，请写完整的游戏内物品名。";
            return false;
        }
        return TryStartNpcTask(original, sender, actor, action, rawNpc, resolved[0], quantity, out message, out unresolved, companionMessage);
    }

    private bool TryStartNpcTask(string original, int sender, Player actor, string action, string rawNpc,
        int itemType, int quantity, out string message, out bool unresolved, bool companionMessage = false)
    {
        unresolved = false;
        if (!CanOrderChest(sender, actor))
        {
            message = "[TPA] 请在你和队友都存活时进行 NPC 交互。";
            return false;
        }
        if (ResolveNpcQuery(actor, rawNpc, action != "talk", out WorldNpcShop.ObservedNpc? target, out string error, out unresolved)
            is false || target == null)
        {
            message = $"[TPA] {error}";
            return false;
        }

        string shopName = "";
        if (action != "talk")
        {
            shopName = WorldNpcShop.SelectShopName(target, null, out string? shopError);
            if (shopError != null)
            {
                message = $"[TPA] {shopError}。";
                return false;
            }
        }

        if (companionMessage && action == "sell")
        {
            message = PrepareLocalOffer(sender, actor, original, default, "sell_to_npc",
                new { npc = 1, item = $"#{itemType}", quantity }, npcs: [target]);
            return true;
        }

        // Read-only browse/talk when already in reach executes immediately without cancelling foreground work.
        if (action is "talk" or "browse" && WorldNpcShop.InReach(actor, target.Instance) &&
            actor.itemAnimation == 0 && actor.itemTime == 0)
        {
            message = "[TPA] " + (action == "talk"
                ? WorldNpcShop.ReadChat(actor, target)
                : WorldNpcShop.BrowseShop(actor, target, shopName, itemType));
            return true;
        }

        if (action is "talk" or "browse" && InspectionWouldInterrupt)
        {
            message = InspectionBusy;
            return false;
        }
        message = StartNpcShopOrder(original, actor, target, action, shopName, itemType, quantity);
        return true;
    }

    internal static bool ResolveNpcQuery(Player actor, string rawNpc, bool requireShop,
        out WorldNpcShop.ObservedNpc? target, out string error, out bool ambiguous)
    {
        target = null;
        error = "";
        ambiguous = false;
        string cleaned = rawNpc.Trim();
        int side = 0;
        if (cleaned.StartsWith("左边", StringComparison.Ordinal) || cleaned.StartsWith("左手边", StringComparison.Ordinal))
        {
            side = -1;
            cleaned = Regex.Replace(cleaned, @"^左(?:边|手边)(?:那个|的)?", "").Trim();
        }
        else if (cleaned.StartsWith("右边", StringComparison.Ordinal) || cleaned.StartsWith("右手边", StringComparison.Ordinal))
        {
            side = 1;
            cleaned = Regex.Replace(cleaned, @"^右(?:边|手边)(?:那个|的)?", "").Trim();
        }
        cleaned = Regex.Replace(cleaned, @"^(?:最近的?|旁边的?|那位|那个)", "").Trim();

        string? excluded = null;
        if (ExcludeNpcClause.Match(cleaned) is { Success: true } ex)
        {
            excluded = ex.Groups["exclude"].Value.Trim();
            cleaned = ex.Groups["rest"].Value.Trim();
            if (cleaned.StartsWith("指定", StringComparison.Ordinal)) cleaned = cleaned[2..].Trim();
        }

        var nearby = WorldNpcShop.Nearby(actor);
        if (nearby.Length == 0)
        {
            error = "附近没有可见的友好 NPC。";
            return false;
        }

        var candidates = WorldNpcShop.Filter(nearby, actor, cleaned, requireShop, excluded, side);
        if (candidates.Length == 0)
        {
            error = string.IsNullOrWhiteSpace(cleaned)
                ? "附近没有符合条件的可交易 NPC。"
                : $"附近没有找到名为「{cleaned}」的可交互 NPC。当前附近：{string.Join("、", nearby.Take(6).Select(n => n.DisplayName))}。";
            return false;
        }
        if (candidates.Length > 1)
        {
            ambiguous = true;
            error = "附近有多个符合条件的 NPC：" + string.Join("；", candidates.Take(6).Select(n => WorldNpcShop.DescribeNpc(actor, n))) + "。请指定具体 NPC 名称或左右方位。";
            return false;
        }
        target = candidates[0];
        return true;
    }

    private string StartNpcShopOrder(string text, Player actor, WorldNpcShop.ObservedNpc target, string action,
        string shopName, int itemType, int quantity)
    {
        var goal = CreateGoal(text, "");
        var order = new NpcShopOrder(actor, target, action, shopName, itemType, quantity);
        StartWorldWork(goal, order, (finished, result, _) =>
        {
            if (!Probe.ControllerValid || finished.controllerToken != Probe.ControllerToken) return;
            string desc = CleanSentence(result.Description);
            Remember(desc);
            Probe.NotifyController($"[TPA] {desc}。");
        });
        return $"[TPA {goal.id[..6]}] {order.Activity}。";
    }
}
