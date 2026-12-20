using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;

namespace TerrariaPlayerAgent.Common;

internal sealed class ChestOrder(Player actor, WorldChest target, string action, int type, int quantity, long receipt)
    : WorldWorkOrder(actor, 1200)
{
    private readonly TerrainRoute route = new();
    private Vector2[]? approaches;
    private int approach;
    private ulong approachDeadline;

    internal IReadOnlySet<int>? ReservedInventory { get; init; }
    internal long Receipt => receipt;
    internal bool IsTransfer => action is "take" or "put";
    internal override string Kind => "chest";
    internal override string Activity => $"正在前往宝箱「{target.Name}」";
    internal override string TimeoutReason => "宝箱交互超时";

    internal override void ResetRoute()
    {
        route.Clear();
        approaches = null;
        approach = 0;
        approachDeadline = 0;
    }

    internal override WorldWorkResult? AdvanceWork(DemoPlayerSystem demo, Func<bool> authorized)
    {
        if (Advance(demo, authorized) is not { } result) return null;
        if (result.Success) return new("succeeded", IsTransfer ? "transfer_confirmed" : "contents_read", result.Reason, IsTransfer);
        return authorized() ? new("failed", "chest_unavailable", result.Reason) :
            new("cancelled", "authorization_lost", result.Reason);
    }

    internal override object Evidence(WorldWorkResult result) => new
    {
        action, x = target.Tile.X, y = target.Tile.Y, itemType = type, requested = quantity, receipt,
        transferred = result.Committed is bool committed ? committed ? quantity : 0 : (int?)null
    };

    internal (bool Success, string Reason)? Advance(DemoPlayerSystem demo, Func<bool> authorized)
    {
        if (!authorized()) return (false, "宝箱授权已失效");
        if (Expired) return (false, "宝箱交互超时");
        if (CheckTarget() is { } failure) return (false, failure);
        if (!target.InReach(Actor))
        {
            approaches ??= target.StandingPositions(Actor).Distinct()
                .OrderBy(feet => Vector2.DistanceSquared(Actor.Bottom, feet)).ToArray();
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
            return (false, "没有到达合法的宝箱交互位置");
        }

        demo.Stop();
        if (Actor.itemAnimation > 0 || Actor.itemTime > 0) return null;
        FacilityMemory.Current.Observe(target, readStock: true);
        if (action == "inspect") return (true, "已复查库存");
        if (action == "view") return (true, target.Contents(type));

        bool take = action == "take";
        Item[] storage = target.Storage.item;
        Item[] inventory = Actor.inventory;
        string confirmation = $"{(take ? "已取出" : "已存入")} {quantity} 个{Lang.GetItemNameValue(type)}（{target.Name}）。";
        string? error = WorldChest.TransferToSlots(
            take ? storage : inventory, take ? storage.Length : WorldChest.InventorySlots,
            take ? inventory : storage, take ? WorldChest.InventorySlots : storage.Length,
            type, quantity, () => authorized() && CheckTarget() == null && target.InReach(Actor) &&
                ReferenceEquals(storage, target.Storage.item) && ReferenceEquals(inventory, Actor.inventory),
            take ? ReservedInventory : null);
        if (error != null) return (false, error);
        FacilityMemory.Current.Observe(target, readStock: true);
        return (true, confirmation);
    }

    private string? CheckTarget()
    {
        if (WorldChest.Read(target.Tile) != target)
        {
            FacilityMemory.Current.Forget(target.Tile);
            return "目标宝箱已移除或改变，请重新扫描";
        }
        if (target.Locked) return "宝箱已锁定";
        return target.Busy ? "真人正在操作该宝箱，请关闭后重新下令" : null;
    }
}
