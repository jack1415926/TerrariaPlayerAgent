using System;
using Microsoft.Xna.Framework;
using Terraria;

namespace TerrariaPlayerAgent.Common;

internal sealed class NpcShopOrder(
    Player actor,
    WorldNpcShop.ObservedNpc target,
    string action,
    string shopName,
    int itemType,
    int quantity) : WorldWorkOrder(actor, 1200)
{
    internal Func<int>? RemainingNeed { get; init; }
    private readonly TerrainRoute route = new();
    private Vector2[]? approaches;
    private Vector2 approachedNpcPosition;
    private int approach;
    private ulong approachDeadline;
    private WorldNpcShop.TradeSummary? summary;

    internal override string Kind => "npc_shop";
    internal override string Activity => action switch
    {
        "talk" => $"正在前往与 {target.DisplayName} 对话",
        "browse" => $"正在前往查看 {target.DisplayName} 的商店",
        "buy" => $"正在前往 {target.DisplayName} 处购买 {Lang.GetItemNameValue(itemType)}×{quantity}",
        "sell" => $"正在前往 {target.DisplayName} 处出售 {Lang.GetItemNameValue(itemType)}×{quantity}",
        _ => $"正在前往与 {target.DisplayName} 交互"
    };
    internal override string TimeoutReason => $"前往 {target.DisplayName} 交互超时";

    internal override void ResetRoute()
    {
        route.Clear();
        approaches = null;
        approach = 0;
        approachDeadline = 0;
    }

    internal override WorldWorkResult? AdvanceWork(DemoPlayerSystem demo, Func<bool> authorized)
    {
        if (!authorized()) return new("cancelled", "authorization_lost", "NPC 交互授权已失效");
        if (Expired) return new("failed", "deadline", TimeoutReason);
        if (!target.IsCurrent())
            return new("failed", "npc_unavailable", $"目标 NPC {target.DisplayName} 已离开或不可交互");

        if (!WorldNpcShop.InReach(Actor, target.Instance))
        {
            if (approaches == null || Vector2.DistanceSquared(approachedNpcPosition, target.Instance.Center) > 48f * 48f)
            {
                approachedNpcPosition = target.Instance.Center;
                approaches = WorldNpcShop.StandingPositions(Actor, target.Instance);
                approach = 0;
                approachDeadline = 0;
                route.Clear();
            }
            while (approach < approaches.Length)
            {
                if (approachDeadline == 0) approachDeadline = Main.GameUpdateCount + 300;
                Vector2 feet = approaches[approach];
                if (Main.GameUpdateCount < approachDeadline && TerrainRoute.Standable(Actor, feet) &&
                    route.Advance(demo, Actor, feet, findDetour: true) == RouteProgress.Moving)
                    return null;
                demo.Stop();
                route.Clear();
                approachDeadline = 0;
                approach++;
            }
            return new("failed", "npc_unreachable", $"无法到达 {target.DisplayName} 的合法交互位置");
        }

        demo.Stop();
        if (Actor.itemAnimation > 0 || Actor.itemTime > 0) return null;

        if (action == "talk")
        {
            string line = WorldNpcShop.ReadChat(Actor, target);
            summary = new("talk", target.DisplayName, null, 0, 0, 0, 0, null, line, null);
            return new("succeeded", "npc_talked", line, Committed: false);
        }

        if (action == "browse")
        {
            string stock = WorldNpcShop.BrowseShop(Actor, target, shopName, itemType);
            summary = new("browse", target.DisplayName, shopName, itemType, 0, 0, 0, null, stock, null);
            return new("succeeded", "shop_browsed", stock, Committed: false);
        }

        if (action == "buy")
        {
            int needed = Math.Min(quantity, RemainingNeed?.Invoke() ?? quantity);
            if (needed <= 0) return new("succeeded", "already_supplied", "到达时已有足量成品，未花费钱币");
            bool ok = WorldNpcShop.TryBuy(Actor, target, shopName, itemType, needed, authorized,
                out WorldNpcShop.TradeSummary trade, out string failure);
            summary = trade;
            if (!ok) return new("failed", "shop_buy_failed", $"购买失败：{failure}", Committed: false);
            string itemName = Lang.GetItemNameValue(itemType);
            long spent = Math.Abs(trade.CoinsDeltaCopper);
            bool partial = trade.Completed < trade.Requested;
            string desc = partial
                ? $"已从 {target.DisplayName} 购得 {itemName}×{trade.Completed}（原定 {trade.Requested}），花费 {WorldNpcShop.FormatCoins(spent)}；未买满原因：{trade.PartialReason}"
                : $"已从 {target.DisplayName} 购得 {itemName}×{trade.Completed}，花费 {WorldNpcShop.FormatCoins(spent)}";
            return new(partial ? "partial" : "succeeded", partial ? "shop_buy_partial" : "shop_buy_confirmed",
                desc, Committed: true);
        }

        if (action == "sell")
        {
            bool ok = WorldNpcShop.TrySell(Actor, target, shopName, itemType, quantity, authorized,
                out WorldNpcShop.TradeSummary trade, out string failure);
            summary = trade;
            if (!ok) return new("failed", "shop_sell_failed", $"出售失败：{failure}", Committed: false);
            string itemName = Lang.GetItemNameValue(itemType);
            bool partial = trade.Completed < trade.Requested;
            string desc = partial
                ? $"已向 {target.DisplayName} 出售 {itemName}×{trade.Completed}（原定 {trade.Requested}），获得 {WorldNpcShop.FormatCoins(trade.CoinsDeltaCopper)}；{trade.PartialReason}"
                : $"已向 {target.DisplayName} 出售 {itemName}×{trade.Completed}，获得 {WorldNpcShop.FormatCoins(trade.CoinsDeltaCopper)}";
            return new(partial ? "partial" : "succeeded", partial ? "shop_sell_partial" : "shop_sell_confirmed",
                desc, Committed: true);
        }

        return new("failed", "unsupported_npc_action", "不支持的 NPC 交互操作");
    }

    internal override object Evidence(WorldWorkResult result) => new
    {
        action,
        npc = target.DisplayName,
        npcType = target.Type,
        npcSlot = target.Slot,
        shop = shopName,
        itemType,
        requested = quantity,
        completed = summary?.Completed ?? 0,
        coinsDeltaCopper = summary?.CoinsDeltaCopper ?? 0,
        unitPrice = summary?.UnitPriceText,
        partialReason = summary?.PartialReason
    };
}
