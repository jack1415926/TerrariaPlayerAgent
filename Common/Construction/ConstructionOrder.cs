using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace TerrariaPlayerAgent.Common;

internal sealed class ConstructionOrder : WorldWorkOrder
{
    private readonly string id;
    private readonly Rectangle area;
    private readonly WorldConstruction.Cell[] before;
    private readonly WorldChest? chest;
    private readonly TerrainRoute route = new();
    private readonly List<(int Type, int Count)> drops = [];
    private Vector2[]? approaches;
    private int approach;
    private ulong approachDeadline;
    private bool observingDrops, started;
    private (Item Item, int Type, int Prefix, ulong Start, int Duration)? animation;

    private ConstructionOrder(string id, Player actor, ConstructionRequest request, Rectangle area) : base(actor, 1500)
    {
        this.id = id;
        Request = request;
        this.area = area;
        before = WorldConstruction.Cells(area).Select(WorldConstruction.Read).ToArray();
        if (request.Action == ConstructionAction.RemoveTile && WorldConstruction.IsChest(WorldConstruction.Read(request.Target).Type))
            chest = WorldChest.Read(area.Location);
    }

    internal ConstructionRequest Request { get; }
    internal ulong NextEdit { get; private set; }
    internal override string Kind => "construction";
    internal override string Activity => "正在施工";
    internal override string TimeoutReason => "施工超时，未确认所请求的世界变化";
    private bool UsingTool => Request.Action is ConstructionAction.Pound or ConstructionAction.RemoveTile or ConstructionAction.RemoveWall;
    private bool Placing => Request.Action is ConstructionAction.PlaceTile or ConstructionAction.PlaceWall;
    private bool UsesItem => UsingTool || Placing;

    internal (int Remaining, int Duration) DisplayAnimation =>
        SameAnimationItem(Actor.HeldItem) && animation is { } current &&
        Main.GameUpdateCount - current.Start < (ulong)current.Duration
            ? (current.Duration - (int)(Main.GameUpdateCount - current.Start), current.Duration) : default;

    private bool SameAnimationItem(Item item) => animation is { } current &&
        ReferenceEquals(current.Item, item) && item.type == current.Type && item.prefix == current.Prefix;

    internal override void ResetRoute()
    {
        animation = null;
        route.Clear();
        approaches = null;
        approach = 0;
        approachDeadline = 0;
    }

    internal override WorldWorkResult? AdvanceWork(DemoPlayerSystem demo, Func<bool> authorized)
    {
        if (Advance(demo, authorized) is not { } edit) return null;
        string reasonCode = edit.Status switch
        {
            "succeeded" => "edit_confirmed",
            "partial" => "partial_edit",
            "unknown" => "edit_unconfirmed",
            "cancelled" => "authorization_lost",
            _ => "edit_rejected"
        };
        return new(edit.Status, reasonCode, edit.Reason, edit.Status == "unknown" ? null : edit.Changed, Snapshot(edit));
    }

    internal override object Evidence(WorldWorkResult result) => Snapshot(new WorldConstruction.Edit(result.Status, result.Description));

    internal static ConstructionOrder? Prepare(string id, Player actor, ConstructionRequest request, ulong nextEdit, out string? reason)
    {
        Point target = request.Target;
        Point origin = actor.Center.ToTileCoordinates();
        reason = "目标超出附近施工范围或世界边界";
        if (!WorldGen.InWorld(target.X, target.Y, 4) ||
            request.AllowedArea == null && (Math.Abs(origin.X - target.X) > 24 || Math.Abs(origin.Y - target.Y) > 12)) return null;

        Rectangle area = request.BoundChest is { } chest ? new Rectangle(chest.Tile.X, chest.Tile.Y, 2, 2) :
            request.Action is not (ConstructionAction.PlaceWall or ConstructionAction.PlaceTile or ConstructionAction.RemoveWall)
            ? WorldConstruction.ExistingFootprint(target) : new Rectangle(target.X, target.Y, 1, 1);
        if (!WorldConstruction.InBounds(area)) return null;
        if ((reason = WorldConstruction.CheckTarget(request, area)) != null) return null;
        var order = new ConstructionOrder(id, actor, request, area) { NextEdit = nextEdit };
        if (order.UsesItem)
        {
            int slot = order.FindSlot();
            if (slot < 0)
            {
                reason = order.MissingItem();
                return null;
            }
            if ((reason = WorldConstruction.PlacementSupportFailure(request, actor.inventory[slot])) != null) return null;
        }
        return order;
    }

    private int FindSlot()
    {
        if (Actor.selectedItem is >= 0 and < WorldChest.InventorySlots && WorldConstruction.CanUse(Request, Actor.HeldItem))
            return Actor.selectedItem;
        int bestSlot = -1, bestPower = -1;
        for (int i = 0; i < WorldChest.InventorySlots; i++)
        {
            Item item = Actor.inventory[i];
            if (!WorldConstruction.CanUse(Request, item)) continue;
            int power = item.pick + item.hammer;
            if (power <= bestPower) continue;
            bestSlot = i;
            bestPower = power;
        }
        return bestSlot;
    }

    private string MissingItem() => Placing ? "背包缺少指定的未收藏材料，或该物品与施工类型不匹配" :
        Request.Action is ConstructionAction.RemoveWall or ConstructionAction.Pound ? "需要未收藏的普通挥砍式锤子" : "需要未收藏的普通挥砍式镐";

    internal bool TargetUnchanged => WorldConstruction.Cells(area).Select(WorldConstruction.Read).SequenceEqual(before) &&
        (chest == null || WorldChest.Read(area.Location) == chest);

    internal WorldConstruction.Edit? Advance(DemoPlayerSystem demo, Func<bool> authorized)
    {
        if (!authorized()) return new("cancelled", "施工授权已失效");
        if (Expired) return new("failed", "施工超时，未确认所请求的世界变化");
        if (Actor.noBuilding) return new("failed", "角色当前禁止施工");
        if (!TargetUnchanged)
            return new("failed", "施工目标已变化，请核对后重新下令");
        if (WorldConstruction.CheckTarget(Request, area) is { } failure) return new("failed", failure);

        int slot = FindSlot();
        Item? item = slot >= 0 ? Actor.inventory[slot] : null;
        if (UsesItem && item == null) return new("failed", MissingItem());
        if (!WorldConstruction.InReach(Actor, Request, item) ||
            Placing && WorldConstruction.WorkerOccupiesPlacement(Actor, Request, item!))
        {
            animation = null;
            if (Approach(demo)) return null;
            return new("failed", "未找到合法且可达的施工位置");
        }
        demo.Stop();
        if (Main.GameUpdateCount < NextEdit || Actor.itemAnimation > 0 || Actor.itemTime > 0) return null;
        if (animation is { } pending && !ReferenceEquals(Actor.HeldItem, pending.Item)) animation = null;
        if (item != null && SameAnimationItem(item) && DisplayAnimation.Remaining > 0) return null;
        if (item != null && (!demo.SelectItem(slot) || !ReferenceEquals(Actor.HeldItem, item)))
            return new("failed", "无法选中施工材料或工具");
        if (item != null && !ItemLoader.CanUseItem(item, Actor))
            return new("failed", "物品使用规则拒绝该材料或工具");
        if (Request.Action == ConstructionAction.RemoveTile &&
            !Actor.HasEnoughPickPowerToHurtTile(Request.Target.X, Request.Target.Y))
            return new("failed", "目前的镐力不足以破坏目标");
        if (!authorized()) return new("cancelled", "执行前施工授权已失效");
        if (!WorldConstruction.Cells(area).Select(WorldConstruction.Read).SequenceEqual(before) ||
            WorldConstruction.CheckTarget(Request, area) != null || !WorldConstruction.InReach(Actor, Request, item) ||
            item != null && (!ReferenceEquals(Actor.HeldItem, item) || !WorldConstruction.CanUse(Request, item)))
            return new("failed", "提交前目标、工具或操作距离改变");

        int facing = Math.Sign(Request.Target.X * 16 + 8 - Actor.Center.X);
        if (facing != 0) Actor.direction = facing;
        if (item != null)
        {
            if (!SameAnimationItem(item) || animation is not { } current)
            {
                float speed = item.createTile >= TileID.Dirt ? Actor.tileSpeed : item.createWall >= WallID.None ? Actor.wallSpeed : 1f;
                // Leave at least one six-tick display snapshot before committing a fast edit.
                int duration = Math.Max(7, CombinedHooks.TotalAnimationTime(item.useAnimation * speed, Actor, item));
                animation = (item, item.type, item.prefix, Main.GameUpdateCount, duration);
                return null;
            }
            NextEdit = current.Start + (ulong)Math.Max(1, item.useTime);
            animation = null;
        }
        started = true;
        if (Placing) return WorldConstruction.Place(Actor, Request, item!, slot, authorized);
        if (Request.Action is not (ConstructionAction.RemoveTile or ConstructionAction.RemoveWall)) return WorldConstruction.Interact(Actor, Request, area);

        observingDrops = true;
        try { return WorldConstruction.Remove(Actor, Request, area, item!, chest?.Index ?? -1); }
        finally { observingDrops = false; }
    }

    private bool Approach(DemoPlayerSystem demo)
    {
        approaches ??= StandingPositions().Distinct().OrderBy(feet => Vector2.DistanceSquared(feet, Actor.Bottom)).Take(8).ToArray();
        while (approach < approaches.Length)
        {
            if (approachDeadline == 0) approachDeadline = Main.GameUpdateCount + 240;
            Vector2 feet = approaches[approach];
            if (Main.GameUpdateCount < approachDeadline && TerrainRoute.Standable(Actor, feet) &&
                route.Advance(demo, Actor, feet, findDetour: true) == RouteProgress.Moving)
                return true;
            demo.Stop();
            route.Clear();
            approachDeadline = 0;
            approach++;
        }
        return false;
    }

    private IEnumerable<Vector2> StandingPositions()
    {
        Vector2 center = Request.Target.ToWorldCoordinates();
        foreach (int x in new[] { -64, -40, -24, 24, 40, 64 })
        foreach (int y in new[] { -48, -16, 16 })
        {
            Vector2 feet = LocalTerrain.GroundNear(center + new Vector2(x, y));
            if (Math.Abs(feet.Y - center.Y) <= 96 && TerrainRoute.Standable(Actor, feet) &&
                WorldConstruction.Visible(Actor, feet - new Vector2(Actor.width / 2f, Actor.height), Request.Target))
                yield return feet;
        }
    }

    internal void ObserveDrop(Item item, Point source)
    {
        if (observingDrops && area.Contains(source) && !item.IsAir)
            drops.Add((item.type, item.stack));
    }

    internal object Snapshot(WorldConstruction.Edit? result = null) => new
    {
        id, action = Request.Action.ToString(), x = Request.Target.X, y = Request.Target.Y,
        itemType = Request.ItemType, started, status = result?.Status ?? "running", reason = result?.Reason,
        changed = result?.Status == "unknown" ? (bool?)null : result?.Changed ?? false,
        used = result?.Status == "unknown" ? (int?)null : result?.Used ?? 0, chestIndex = result?.ChestIndex ?? -1,
        drops = drops.Select(d => new { type = d.Type, count = d.Count }).ToArray()
    };
}
