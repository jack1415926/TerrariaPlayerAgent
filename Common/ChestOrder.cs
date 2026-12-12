using System;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;

namespace TerrariaPlayerAgent.Common;

internal sealed class ChestOrder(Player actor, WorldChest target, string action, int type, int quantity, long receipt)
{
    private readonly TerrainRoute route = new();
    private ulong deadline = Main.GameUpdateCount + 1200;
    private Vector2[]? approaches;
    private int approach;
    private ulong approachDeadline;

    internal Player Actor => actor;
    internal long Receipt => receipt;
    internal bool IsTransfer => action != "view";
    internal bool Expired => Main.GameUpdateCount >= deadline;
    internal string Activity => $"正在前往宝箱 ({target.Tile.X}, {target.Tile.Y})";

    internal void ResetRoute()
    {
        route.Clear();
        approaches = null;
        approach = 0;
        approachDeadline = 0;
    }

    internal void ExtendDeadline(ulong ticks) => deadline += ticks;

    internal (bool Success, string Reason)? Advance(DemoPlayerSystem demo, Func<bool> authorized)
    {
        if (!authorized()) return (false, "宝箱授权已失效");
        if (Expired) return (false, "宝箱交互超时");
        if (CheckTarget() is { } failure) return (false, failure);
        if (!target.InReach(actor))
        {
            approaches ??= target.StandingPositions(actor).Distinct()
                .OrderBy(feet => Vector2.DistanceSquared(actor.Bottom, feet)).ToArray();
            while (approach < approaches.Length)
            {
                if (approachDeadline == 0) approachDeadline = Main.GameUpdateCount + 300;
                Vector2 feet = approaches[approach];
                if (Main.GameUpdateCount < approachDeadline && TerrainRoute.Standable(actor, feet) &&
                    route.Advance(demo, actor, feet, findDetour: true) == RouteProgress.Moving)
                    return null;
                demo.Stop();
                route.Clear();
                approachDeadline = 0;
                approach++;
            }
            return (false, "没有到达合法的宝箱交互位置");
        }

        demo.Stop();
        if (actor.itemAnimation > 0 || actor.itemTime > 0) return null;
        FacilityMemory.Current.Observe(target, readStock: true);
        if (action == "view") return (true, target.Contents(type));

        bool take = action == "take";
        Item[] storage = target.Storage.item;
        Item[] inventory = actor.inventory;
        string confirmation = $"{(take ? "已取出" : "已存入")} {quantity} 个 {Lang.GetItemNameValue(type)} (ID {type}) · ({target.Tile.X}, {target.Tile.Y})";
        string? error = WorldChest.Transfer(
            take ? storage : inventory, take ? storage.Length : WorldChest.InventorySlots,
            take ? inventory : storage, take ? WorldChest.InventorySlots : storage.Length,
            type, quantity, () => authorized() && CheckTarget() == null && target.InReach(actor) &&
                ReferenceEquals(storage, target.Storage.item) && ReferenceEquals(inventory, actor.inventory));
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
