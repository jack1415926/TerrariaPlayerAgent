using System;
using System.Linq;
using System.Text.RegularExpressions;
using Terraria;

namespace TerrariaPlayerAgent.Common;

public sealed partial class MultiplayerTasks
{
    private const string ChestExample = "[TPA] 可以说「附近有哪些宝箱」「看看补给箱里有什么」「从补给箱取八个木材」或「把四个木材存回补给箱」。";
    private const string ChestQuantity = $@"(?<count>{WoodCollectionPolicy.QuantityPattern})\s*(?:个|块|份|把|件|瓶|支|根|枚|颗)";
    private const string ChestName = @"(?<chest>[^，,；;。！？!?]+?)";
    private const string ItemName = @"(?<item>[^，,；;。！？!?]+?)";
    private const string ChestCourtesy = @"^(?:请\s*)?(?:帮我\s*)?";
    private static readonly Regex ChestTake = new(
        $@"{ChestCourtesy}(?<again>再\s*)?从\s*{ChestName}\s*(?:里面|里)?\s*(?:取出|拿出|取|拿)\s*{ChestQuantity}\s*{ItemName}$");
    private static readonly Regex ChestPut = new(
        $@"{ChestCourtesy}(?<again>再\s*)?把\s*(?:(?:你(?:的)?|自己(?:的)?)?背包(?:里|中)的\s*)?{ChestQuantity}\s*{ItemName}\s*(?:存回|存入|放进|放回)\s*{ChestName}$");
    private static readonly Regex ChestPutInto = new(
        $@"{ChestCourtesy}(?<again>再\s*)?(?:往|向)\s*{ChestName}\s*(?:里面|里)?\s*(?:存入|放入|存|放)\s*{ChestQuantity}\s*{ItemName}$");
    private static readonly Regex ChestCount = new(
        $@"{ChestCourtesy}(?:看看|查看|看一下|查一下|查询)?\s*{ChestName}\s*(?:里面|里)\s*(?:还有|有|剩)\s*多少\s*{ItemName}$");
    private static readonly Regex ChestView = new(
        $@"{ChestCourtesy}(?:看看|查看|看一下|查一下|查询)\s*{ChestName}(?:\s*(?:里面|里)\s*(?:有什么|的东西)|\s*的内容)?$");
    private static readonly Regex ChestOrdinal = new(@"^第\s*(?<index>[0-9]+|[一二两三四五六七八九十]{1,3})\s*(?:个|号)(?:宝箱|箱子)?$");

    private static Match MatchChestTransfer(string normalized, out bool taking)
    {
        Match match = ChestTake.Match(normalized);
        taking = match.Success;
        if (taking) return match;
        match = ChestPut.Match(normalized);
        return match.Success ? match : ChestPutInto.Match(normalized);
    }

    private static bool IsChestListQuery(string normalized) =>
        normalized is "附近有哪些宝箱" or "附近有什么宝箱" or "附近有宝箱吗" or "附近宝箱" or
            "看看附近的宝箱" or "找找附近的宝箱" or "附近有哪些箱子" or "附近有什么箱子";

    // null leaves unrelated goals to their normal handlers.
    private bool? QueueNaturalChest(string text, string normalized, int sender, Player actor, out string message, out bool ambiguous)
    {
        ambiguous = false;
        message = "[TPA] 需要存活的控制者和 AI。";
        if (normalized == "查看背包") return null;
        if (IsChestListQuery(normalized))
        {
            if (!CanOrderChest(sender, actor)) return false;
            message = DiscoverChests(actor);
            return true;
        }

        Match match = MatchChestTransfer(normalized, out bool taking);
        string action = taking ? "take" : "put";
        if (!match.Success)
        {
            action = "view";
            match = ChestCount.Match(normalized);
            if (!match.Success) match = ChestView.Match(normalized);
        }
        if (!match.Success) return null;
        string name = UnquoteChestName(match.Groups["chest"].Value);
        Match ordinal = ChestOrdinal.Match(name);
        WorldChest[] named = ordinal.Success ? [] : FindNamedChests(actor, name);
        if (!name.Contains('箱') && !ordinal.Success && named.Length == 0)
            return null;
        if (!CanOrderChest(sender, actor)) return false;
        bool transfer = action != "view";
        int quantity = transfer ? WoodCollectionPolicy.ParseQuantity(match.Groups["count"].Value) : 0;
        if (transfer && (text.Contains('?') || text.Contains('？') || quantity is < 1 or > 999999))
        {
            message = ChestExample;
            return false;
        }
        if (transfer && IsRepeatedTransfer(normalized, match.Groups["again"].Success))
        {
            message = lastNaturalChest.Reply!;
            return true;
        }

        WorldChest? target;
        if (ordinal.Success)
        {
            message = "[TPA] 请先问「附近有哪些宝箱」，再按列表顺序指定。";
            if (!HasChestObservation) return false;
            int index = WoodCollectionPolicy.ParseQuantity(ordinal.Groups["index"].Value) - 1;
            target = index >= 0 && index < observedChests.Length ? observedChests[index] : null;
        }
        else
        {
            if (named.Length > 1)
            {
                ambiguous = true;
                message = $"[TPA] 有多个叫「{name}」的宝箱。请按扫描列表说「第几个宝箱」。";
                return false;
            }
            target = named.SingleOrDefault();
            if (target == null && name is "宝箱" or "箱子" or "这个宝箱" or "这个箱子")
            {
                var nearby = WorldChest.Nearby(actor).Take(2).ToArray();
                if (nearby.Length == 1) target = nearby[0];
                ambiguous = nearby.Length > 1;
            }
        }
        if (target == null || WorldChest.Read(target.Tile) != target)
        {
            message = $"[TPA] 无法唯一确认「{name}」对应的宝箱。请重新扫描，再按箱名或顺序指定。";
            return false;
        }

        int type = 0;
        if (match.Groups["item"].Success)
        {
            string item = UnquoteChestName(match.Groups["item"].Value);
            int[] types = CraftingRequest.ResolveItem(item);
            if (types.Length != 1)
            {
                message = types.Length == 0 ? $"[TPA] 未找到物品「{item}」，请用物品的完整名称。" :
                    $"[TPA] 「{item}」对应多种物品。请先查看整箱，再用完整名称或列表里的物品 ID。";
                return false;
            }
            type = types[0];
        }
        if (!transfer && InspectionWouldInterrupt) return TryInspectChest(actor, target, type, out message);
        message = StartChestOrder(text, actor, target, action, type, quantity, naturalRequest: transfer ? normalized : null);
        return true;
    }

    private bool IsRepeatedTransfer(string normalized, bool again) =>
        lastNaturalChest.Owner == Probe.ControllerToken && lastNaturalChest.Generation == Demo.ActorGeneration &&
        lastNaturalChest.Text == normalized && (!again || chestOrder is { IsTransfer: true, Receipt: 0 });

    private WorldChest[] FindNamedChests(Player actor, string name) => WorldChest.Nearby(actor)
        .Concat(HasChestObservation ? observedChests.Where(c => WorldChest.Read(c.Tile) == c) : [])
        .Where(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)).Distinct().Take(2).ToArray();

    private static string UnquoteChestName(string name) => name.Trim().Trim('「', '」', '“', '”', '"').Trim();
}
