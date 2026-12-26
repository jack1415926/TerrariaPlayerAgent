using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.ObjectData;

namespace TerrariaPlayerAgent.Common;

internal static class WorldConstruction
{
    private static readonly Point[] Sides = [new(0, -1), new(0, 1), new(-1, 0), new(1, 0)];
    internal readonly record struct Cell(bool Present, ushort Type, short FrameX, short FrameY, bool Actuated, int Shape, ushort Wall);
    internal readonly record struct Edit(string Status, string Reason, bool Changed = false, int Used = 0, int ChestIndex = -1);

    internal static bool IsChest(int tile) => tile is TileID.Containers or TileID.Containers2;
    internal static bool IsMechanismTile(int tile) => tile is TileID.Switches or TileID.Lever or
        TileID.PressurePlates or TileID.WeightedPressurePlate or TileID.ProjectilePressurePad or
        TileID.Timers or TileID.InletPump or TileID.OutletPump or TileID.Teleporter or
        TileID.Lamps or TileID.HangingLanterns or TileID.Chandeliers or TileID.Candles or
        TileID.Candelabras or TileID.Traps or TileID.TallGateClosed or TileID.Campfire;

    internal static bool Furniture(int tile) => IsChest(tile) || StandardFurniture(tile) || IsMechanismTile(tile) ||
        tile is TileID.WorkBenches or TileID.Tables or TileID.Chairs or TileID.ClosedDoor or TileID.OpenDoor or
            TileID.Beds or TileID.TrapdoorClosed or TileID.Furnaces or TileID.Anvils or TileID.Platforms or TileID.Torches;
    private static bool StandardFurniture(int tile) => tile >= TileID.Count && tile < TileLoader.TileCount &&
        Main.tileFrameImportant[tile] && !Main.tileContainer[tile] && !Main.tileSign[tile] &&
        (TileID.Sets.RoomNeeds.CountsAsChair.Contains(tile) || TileID.Sets.RoomNeeds.CountsAsTable.Contains(tile) ||
            TileID.Sets.RoomNeeds.CountsAsTorch.Contains(tile)) && SimpleData(TileObjectData.GetTileData(tile, 0));

    private static bool SimpleData(TileObjectData? data) => data is { Width: >= 1 and <= 5, Height: >= 1 and <= 5 } &&
        data.HookPostPlaceMyPlayer.hook == null && data.HookPostPlaceEveryone.hook == null &&
        data.HookPlaceOverride.hook == null && data.HookCheckIfCanPlace.hook == null;

    private static bool PlainBlock(int tile) => tile >= 0 && tile < TileLoader.TileCount && Main.tileSolid[tile] &&
        !Main.tileFrameImportant[tile] && !TileID.Sets.Falling[tile] && !Main.tileAxe[tile] && !Main.tileHammer[tile];

    internal static Cell Read(Point p)
    {
        Tile tile = Main.tile[p.X, p.Y];
        bool framed = tile.HasTile && Main.tileFrameImportant[tile.TileType];
        return new(tile.HasTile, tile.HasTile ? tile.TileType : (ushort)0,
            framed ? tile.TileFrameX : (short)0, framed ? tile.TileFrameY : (short)0,
            tile.IsActuated, tile.HasTile ? (int)tile.BlockType : 0, tile.WallType);
    }

    internal static Rectangle ExistingFootprint(Point p)
    {
        Tile tile = Main.tile[p.X, p.Y];
        if (!tile.HasTile || TileObjectData.GetTileData(tile) is not { } data)
            return new Rectangle(p.X, p.Y, 1, 1);
        Point16 origin = TileObjectData.TopLeft(p.X, p.Y);
        return new Rectangle(origin.X, origin.Y, data.Width, data.Height);
    }

    internal static IEnumerable<Point> Cells(Rectangle area)
    {
        for (int x = area.Left; x < area.Right; x++)
        for (int y = area.Top; y < area.Bottom; y++)
            yield return new Point(x, y);
    }

    internal static bool InBounds(Rectangle area) =>
        WorldGen.InWorld(area.Left, area.Top, 3) && WorldGen.InWorld(area.Right - 1, area.Bottom - 1, 3);

    internal static bool Wired(Point p)
    {
        Tile tile = Main.tile[p.X, p.Y];
        return tile.RedWire || tile.BlueWire || tile.GreenWire || tile.YellowWire || tile.HasActuator;
    }

    internal static string? CheckTarget(ConstructionRequest request, Rectangle area)
    {
        if (request.BoundChest is { } expectedChest && WorldChest.Read(expectedChest.Tile) != expectedChest)
            return "目标宝箱已移除或改变";
        Point p = request.Target;
        Cell tile = Read(p);
        if (request.ExpectedType is int expected &&
            (request.Action == ConstructionAction.RemoveWall ? tile.Wall : tile.Type) != expected)
            return "拆除对象已经改变";
        if (request.AllowedArea is Rectangle allowed && !allowed.Contains(area)) return "目标超出授权范围";
        if (request.Action is ConstructionAction.RemoveWall or ConstructionAction.RemoveTile or
            ConstructionAction.Pound && Cells(area).Any(Wired))
            return "目标含线路或致动器";
        switch (request.Action)
        {
            case ConstructionAction.PlaceTile:
                return tile.Present ? "目标前景格已被占用" : null;
            case ConstructionAction.PlaceWall:
                return tile.Wall != 0 ? "目标已有背景墙" : null;
            case ConstructionAction.RemoveWall:
                return tile.Wall == 0 ? "目标没有背景墙" :
                    tile.Present && Main.tileFrameImportant[tile.Type] ? "前景设施可能依赖这面墙" :
                    !Player.CanPlayerSmashWall(p.X, p.Y) ? "原生规则要求从墙的可拆边缘开始" : null;
            case ConstructionAction.Switch:
                return tile.Present && !tile.Actuated && tile.Type is TileID.Switches or TileID.Lever &&
                    !Cells(area).Any(Wired) ? null : "仅允许明确触发未接线的普通开关或拉杆";
            case ConstructionAction.Sit:
                return tile.Present && !tile.Actuated && tile.Type == TileID.Chairs ? null : "需要普通椅子";
            case ConstructionAction.Sleep:
                return tile.Present && !tile.Actuated && tile.Type == TileID.Beds ? null : "需要床";
            case ConstructionAction.Trapdoor:
                return tile.Present && !tile.Actuated && tile.Type is TileID.TrapdoorClosed or TileID.TrapdoorOpen &&
                    !Cells(area).Any(Wired) ? null : "需要未接线的活板门";
            case ConstructionAction.Pound:
                if (!tile.Present || tile.Actuated || !PlainBlock(tile.Type) && tile.Type != TileID.Platforms ||
                    !WorldGen.CanPoundTile(p.X, p.Y)) return "目标不可锤击";
                break;
            case ConstructionAction.OpenDoor:
            case ConstructionAction.CloseDoor:
                return !tile.Present || tile.Actuated ||
                    tile.Type != (request.Action == ConstructionAction.OpenDoor ? TileID.ClosedDoor : TileID.OpenDoor)
                    ? "目标没有处于所需开关状态的普通门" : null;
        }

        if (!tile.Present || tile.Actuated || (!PlainBlock(tile.Type) && !Furniture(tile.Type)))
            return "目标没有受支持的前景方块或家具";
        if (request.TargetKind == "宝箱" && !IsChest(tile.Type) ||
            request.TargetKind is "方块" or "前景方块" && !PlainBlock(tile.Type) && tile.Type != TileID.Platforms ||
            request.TargetKind == "家具" && (!Furniture(tile.Type) || IsChest(tile.Type)) ||
            request.TargetKind == "门" && tile.Type is not (TileID.OpenDoor or TileID.ClosedDoor))
            return "目标与明确授权的对象类型不符";
        if (tile.Type >= TileID.Count && Main.tileFrameImportant[tile.Type] &&
            !SimpleData(TileObjectData.GetTileData(Main.tile[p.X, p.Y]))) return "设施含特殊放置逻辑";
        if (Cells(area).Any(q => TileEntity.ByPosition.ContainsKey(new Point16(q.X, q.Y))))
            return "目标含独立图格实体";
        if (Furniture(tile.Type) && tile.Type != TileID.Platforms && Occupied(area)) return "设施区域被角色占用";
        if (IsChest(tile.Type))
        {
            if (WorldChest.Read(area.Location) is not { } chest || chest.Locked || chest.Busy ||
                chest.Storage.item.Any(item => !item.IsAir))
                return "宝箱未注册、被锁、正在使用或仍有物品";
        }
        if (!WorldGen.CanKillTile(p.X, p.Y)) return "原生世界规则保护该目标或其承重关系";
        // Removing this target may reframe adjoining furniture. Refuse when an attached object could also fall.
        Rectangle neighbors = area;
        neighbors.Inflate(1, 1);
        if (Cells(neighbors).Any(q => !area.Contains(q) && Main.tile[q.X, q.Y] is { HasTile: true } adjacent &&
            (TileID.Sets.Falling[adjacent.TileType] ||
                Main.tileFrameImportant[adjacent.TileType] && adjacent.TileType != TileID.Platforms)))
            return "相邻有家具或受重力影响的方块，无法保证只拆指定目标";
        return null;
    }

    internal static bool CanUse(ConstructionRequest request, Item item)
    {
        if (item.IsAir || item.favorited) return false;
        return request.Action switch
        {
            ConstructionAction.PlaceTile => item.type == request.ItemType && item.consumable &&
                (PlainBlock(item.createTile) || item.createTile is TileID.Rope or TileID.MinecartTrack || Furniture(item.createTile) && item.createTile != TileID.OpenDoor),
            ConstructionAction.PlaceWall => item.type == request.ItemType && item.consumable &&
                item.createWall > 0 && item.createWall < WallLoader.WallCount,
            ConstructionAction.RemoveTile => NativeMining.SupportedPickaxe(item),
            ConstructionAction.Pound or ConstructionAction.RemoveWall => item.hammer > 0 && item.pick == 0 && item.axe == 0 &&
                item.shoot <= ProjectileID.None && item.useStyle == ItemUseStyleID.Swing,
            _ => false
        };
    }

    internal static bool InReach(Player actor, ConstructionRequest request, Item? item) =>
        (item == null ? actor.IsInTileInteractionRange(request.Target.X, request.Target.Y, TileReachCheckSettings.Simple) :
            NativeMining.InItemRange(actor, item, request.Target.X, request.Target.Y)) &&
        Visible(actor, actor.position, request.Target);

    internal static bool Visible(Player actor, Vector2 position, Point p)
    {
        Tile tile = Main.tile[p.X, p.Y];
        bool passable = !tile.HasTile || tile.IsActuated || !Main.tileSolid[tile.TileType] || Main.tileSolidTop[tile.TileType];
        if (passable && Collision.CanHit(position, actor.width, actor.height, p.ToWorldCoordinates(4, 4), 8, 8))
            return true;
        // A recessed target can be reached through an exposed face even if its center is hidden by the lip.
        return Sides.Any(side => Main.tile[p.X + side.X, p.Y + side.Y] is var neighbor &&
            (!neighbor.HasTile || neighbor.IsActuated || !Main.tileSolid[neighbor.TileType]) &&
            Collision.CanHit(position, actor.width, actor.height,
                p.ToWorldCoordinates(4, 4) + new Vector2(side.X * 12, side.Y * 12), 8, 8));
    }

    private static bool Occupied(Rectangle area)
    {
        Rectangle pixels = Pixels(area);
        return Main.player.Any(p => p is { active: true, dead: false } && p.Hitbox.Intersects(pixels)) ||
            Main.npc.Any(n => n is { active: true } && n.Hitbox.Intersects(pixels));
    }

    private static Rectangle Pixels(Rectangle area) => new(area.X * 16, area.Y * 16, area.Width * 16, area.Height * 16);

    private static bool PassThroughTile(int type) => type is TileID.MinecartTrack or TileID.Rope;

    internal static bool WorkerOccupiesPlacement(Player actor, ConstructionRequest request, Item item)
    {
        if (request.Action == ConstructionAction.PlaceWall || PassThroughTile(item.createTile)) return false;
        Point p = request.Target;
        Rectangle area = new(p.X, p.Y, 1, 1);
        if (Furniture(item.createTile) && !FindObjectPlacement(actor, p, item, out _, out area)) return false;
        return actor.Hitbox.Intersects(Pixels(area));
    }

    private static bool FindObjectPlacement(Player actor, Point p, Item item, out TileObject placement, out Rectangle area)
    {
        int direction = IsChest(item.createTile) || actor.Center.X <= p.X * 16 + 8 ? 1 : -1;
        area = default;
        if (!TileObject.CanPlace(p.X, p.Y, item.createTile, item.placeStyle, direction, out placement)) return false;
        TileObjectData data = TileObjectData.GetTileData(item.createTile, item.placeStyle, placement.alternate);
        if (item.createTile >= TileID.Count && !SimpleData(data)) return false;
        area = new Rectangle(placement.xCoord, placement.yCoord, data.Width, data.Height);
        return true;
    }

    internal static bool CanPlanBench(Player actor, Point p)
    {
        Point origin = actor.Center.ToTileCoordinates();
        return !actor.noBuilding && WorldGen.InWorld(p.X, p.Y, 4) && Math.Abs(origin.X - p.X) <= 24 &&
            Math.Abs(origin.Y - p.Y) <= 12 && FindObjectPlacement(actor, p, new Item(ItemID.WorkBench), out _, out Rectangle area) &&
            InBounds(area) && Cells(area).All(q => !Read(q).Present);
    }

    internal static bool CanPlanFurniture(Player actor, Point target, Item item, Rectangle allowed)
    {
        return (item.createTile != TileID.Platforms || PlatformAttached(target)) &&
            FindObjectPlacement(actor, target, item, out _, out Rectangle area) && allowed.Contains(area) &&
            InBounds(area) && !Occupied(area) && Cells(area).All(p => !Read(p).Present);
    }

    private static bool Attached(Point p, bool wall) => Sides.Any(side =>
        Main.tile[p.X + side.X, p.Y + side.Y] is var tile &&
        (wall ? tile.HasTile || tile.WallType != WallID.None :
            tile.HasTile && !tile.IsActuated && (Main.tileSolid[tile.TileType] || Main.tileSolidTop[tile.TileType])));

    private static bool Support(Point p, Item item, bool wall) => Attached(p, wall) ||
        !wall && item.createTile == TileID.Rope && (Read(p).Wall != 0 ||
            Sides.Any(d => Read(p + d) is { Present: true, Type: TileID.Rope }));

    private static bool PlatformAttached(Point p)
    {
        if (Read(p).Wall != WallID.None) return true;
        // The installed Player placement check accepts a neighboring tile, including diagonals.
        foreach (Point neighbor in Cells(new Rectangle(p.X - 1, p.Y - 1, 3, 3)))
            if (neighbor != p && Main.tile[neighbor.X, neighbor.Y].HasTile) return true;
        return false;
    }

    internal static string? PlacementSupportFailure(ConstructionRequest request, Item item) => request.Action switch
    {
        ConstructionAction.PlaceTile when item.createTile == TileID.MinecartTrack => null,
        ConstructionAction.PlaceTile when item.createTile == TileID.Platforms && !PlatformAttached(request.Target) =>
            "平台需要邻近方块、平台或该格的背景墙，请从屋顶边缘等已有支撑处开始",
        ConstructionAction.PlaceTile when !Furniture(item.createTile) && !Support(request.Target, item, false) =>
            "方块需要相邻支撑，请标记紧贴实心方块或平台的空格",
        ConstructionAction.PlaceWall when !Attached(request.Target, wall: true) => "背景墙需要连接相邻墙或方块",
        _ => null
    };

    internal static Edit Place(Player actor, ConstructionRequest request, Item item, int slot, Func<bool> owns)
    {
        int x = request.Target.X, y = request.Target.Y;
        bool wall = request.Action == ConstructionAction.PlaceWall;
        int type = wall ? item.createWall : item.createTile;
        bool chest = !wall && IsChest(type);
        var area = new Rectangle(x, y, 1, 1);
        bool multi = !wall && Furniture(type);
        TileObject placement = default;
        if (PlacementSupportFailure(request, item) is { } supportFailure) return new("failed", supportFailure);
        if (multi)
        {
            if (!FindObjectPlacement(actor, request.Target, item, out placement, out area))
                return new("failed", "原生放置检查拒绝。请检查物体原点、支撑、空间和朝向");
        }
        if (request.AllowedArea is Rectangle allowed && !allowed.Contains(area))
            return new("failed", "家具完整占地已超出施工选区");
        bool blocksEntities = !wall && !PassThroughTile(type);
        if (!InBounds(area) || !wall && (Cells(area).Any(p => Read(p).Present) || blocksEntities && Occupied(area)))
            return new("failed", "施工范围超界或被方块、玩家或生物占用");
        if (chest && Chest.FindEmptyChest(area.X, area.Y, type, item.placeStyle) < 0)
            return new("failed", "无法分配原生宝箱槽位");
        if (!(wall ? WallLoader.CanPlace(x, y, type) : TileLoader.CanPlace(x, y, type)))
            return new("failed", "原生放置钩子拒绝此次施工");
        int before = item.stack;
        int style = item.placeStyle;
        Item used = item.Clone();
        if (!ItemLoader.ConsumeItem(item, actor))
            return new("failed", "物品消耗规则拒绝此次施工");
        if (!owns() || !ReferenceEquals(actor.inventory[slot], item) || item.stack != before ||
            !CanUse(request, item) || item.placeStyle != style || (wall ? item.createWall : item.createTile) != type ||
            !InReach(actor, request, item) || CheckTarget(request, area) != null ||
            !wall && (Cells(area).Any(p => Read(p).Present) || blocksEntities && Occupied(area)))
            return new("cancelled", "提交前授权、材料或施工范围已变化");
        if (PlacementSupportFailure(request, item) != null ||
            multi && (!FindObjectPlacement(actor, request.Target, item, out placement, out Rectangle latest) || latest != area))
            return new("failed", "提交前支撑或放置原点已变化");

        int index = -1;
        string itemName = item.Name;
        Exception? nativeFailure = null;
        try
        {
            if (wall) WorldGen.PlaceWall(x, y, type, mute: true);
            else if (chest) index = WorldGen.PlaceChest(x, y, (ushort)type, style: style);
            else if (multi)
            {
                if (TileObject.Place(placement)) WorldGen.SquareTileFrame(x, y);
            }
            else WorldGen.PlaceTile(x, y, type, mute: true, forced: false, plr: actor.whoAmI, style: style);
        }
        catch (Exception exception)
        {
            nativeFailure = exception;
        }

        bool MatchesType(Point p) => wall ? Read(p).Wall == type : Read(p) is { Present: true } tile && tile.Type == type;
        int placed = Cells(area).Count(MatchesType);
        if (chest && index < 0) index = Chest.FindChest(area.X, area.Y);
        if (placed == 0 && index < 0)
        {
            if (nativeFailure != null) throw new InvalidOperationException("Native placement failed without a matching edit.", nativeFailure);
            return new("failed", "原生调用后没有观测到目标放置");
        }

        // Once the world changed, account for the single placement. Never remove a committed object to retry.
        bool debited = ReferenceEquals(actor.inventory[slot], item) && item.stack == before;
        bool registered = !chest || index >= 0 && WorldChest.Read(area.Location)?.Index == index;
        if (debited)
        {
            if (--item.stack == 0) item.TurnToAir();
            try
            {
                if (wall) WallLoader.PlaceInWorld(x, y, used);
                else TileLoader.PlaceInWorld(x, y, used);
            }
            catch (Exception exception)
            {
                nativeFailure ??= exception;
            }
        }
        try
        {
            if (chest && registered)
                NetMessage.SendData(MessageID.ChestUpdates, number: type == TileID.Containers ? 0 : 4,
                    number2: x, number3: y, number4: style, number5: index);
            Sync(area);
        }
        catch (Exception exception)
        {
            nativeFailure ??= exception;
        }
        if (nativeFailure != null)
            ModContent.GetInstance<MultiplayerTasks>().Mod.Logger.Error("[TPA] Exception during construction placement", nativeFailure);
        bool confirmed = Cells(area).All(MatchesType) &&
            (!multi || Cells(area).All(p => TileObjectData.GetTileStyle(Main.tile[p.X, p.Y]) == style));
        if (confirmed && registered && !wall)
        {
            if (chest && WorldChest.Read(area.Location) is { } placedChest) FacilityMemory.Current.Observe(placedChest);
            else if (FacilityMemory.Station(type)) FacilityMemory.Current.ObserveStation(area.Location);
        }
        return confirmed && registered && debited && nativeFailure == null
            ? new("succeeded", $"已放置 {itemName}，消耗 1 个材料", true, 1, index)
            : new("partial", "已发生世界变化，物体范围、容器注册、扣料或同步未完全确认", true, debited ? 1 : 0, index);
    }

    internal static Edit? Remove(Player actor, ConstructionRequest request, Rectangle area, Item tool, int chestIndex)
    {
        int x = request.Target.X, y = request.Target.Y;
        bool wall = request.Action == ConstructionAction.RemoveWall;
        Cell before = Read(request.Target);
        if (wall) actor.PickWall(x, y, (int)(tool.hammer * 1.5f));
        else actor.PickTile(x, y, tool.pick);
        Cell after = Read(request.Target);
        if (wall ? after.Wall != WallID.None : after.Present)
        {
            if (after == before) return null;
            Sync(area);
            return new("partial", "工具已改变目标，但目标尚未完整拆除", true);
        }
        bool complete = wall || Cells(area).All(p => !Read(p).Present);
        if (chestIndex >= 0)
        {
            complete &= Main.chest[chestIndex] == null;
            if (complete)
                NetMessage.SendData(MessageID.ChestUpdates, number: before.Type == TileID.Containers ? 1 : 5,
                    number2: area.X, number3: area.Y, number5: chestIndex);
        }
        Sync(area);
        if (complete && !wall && (IsChest(before.Type) || FacilityMemory.Station(before.Type)))
            FacilityMemory.Current.Forget(area.Location);
        return complete ? new("succeeded", wall ? "已用锤子拆除目标背景墙" : "已用镐拆除指定对象", true)
            : new("partial", "目标已发生变化，完整拆除或注销尚未确认", true);
    }

    // 2026.10.3.1 keeps the hammer cycle private. Bind the exact signature before use.
    private delegate void Hammer(Player actor, Item tool, int hit, ref bool wall, int x, int y);
    private static readonly Hammer? Pound = typeof(Player).GetMethod("ItemCheck_UseMiningTools_TryPoundingTile",
        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.CreateDelegate<Hammer>();

    internal static Edit Interact(Player actor, ConstructionRequest request, Rectangle area)
    {
        Point p = request.Target;
        Cell before = Read(p);
        bool ok;
        switch (request.Action)
        {
            case ConstructionAction.Sit:
                if (actor.sitting.isSitting || actor.sleeping.isSleeping) return new("failed", "已经在休息");
                actor.sitting.SitDown(actor, p.X, p.Y);
                ok = actor.sitting.isSitting;
                break;
            case ConstructionAction.Sleep:
                if (actor.sitting.isSitting || actor.sleeping.isSleeping) return new("failed", "已经在休息");
                actor.sleeping.StartSleeping(actor, p.X, p.Y);
                ok = actor.sleeping.isSleeping;
                break;
            case ConstructionAction.Switch:
                Wiring.HitSwitchAndSync(p.X, p.Y);
                ok = Read(p) != before;
                break;
            case ConstructionAction.Trapdoor:
                ok = WorldGen.ShiftTrapdoor(p.X, p.Y, actor.Center.Y > p.Y * 16, -1) && Read(p) != before;
                break;
            case ConstructionAction.Pound:
                if (Pound == null) return new("failed", "当前版本没有匹配的原生锤击入口");
                int hit = actor.hitTile.HitObject(p.X, p.Y, 1);
                bool canHitWall = true;
                actor.poundRelease = true;
                Pound(actor, actor.HeldItem, hit, ref canHitWall, p.X, p.Y);
                ok = Read(p) is { Present: true } after && after.Type == before.Type && after.Shape != before.Shape;
                break;
            default: return OperateDoor(actor, request, area);
        }
        Sync(area);
        string actionName = request.Action switch
        {
            ConstructionAction.Sit => "就座",
            ConstructionAction.Sleep => "入睡",
            ConstructionAction.Pound => "锤击塑形",
            ConstructionAction.Switch => "切换开关",
            ConstructionAction.Trapdoor => "操作活板门",
            _ => "设施交互"
        };
        return ok ? new("succeeded", $"已确认{actionName}", true) :
            new("failed", "未确认所请求的设施或形态变化");
    }

    internal static Edit OperateDoor(Player actor, ConstructionRequest request, Rectangle area)
    {
        Point p = request.Target;
        bool open = request.Action == ConstructionAction.OpenDoor;
        int direction = actor.Center.X <= p.X * 16 + 8 ? 1 : -1;
        var swing = new Rectangle(area.X - 1, area.Y, 3, area.Height);
        if (!InBounds(swing)) return new("failed", "门的活动范围越界");
        if (open)
        {
            if (Occupied(new Rectangle(area.X + direction, area.Y, 1, area.Height)))
                return new("failed", "门的开启方向被玩家或生物占用");
            WorldGen.OpenDoor(p.X, p.Y, direction);
        }
        else WorldGen.CloseDoor(p.X, p.Y, forced: false);

        if (!Cells(swing).Any(q => Read(q) is { Present: true } tile &&
                tile.Type == (open ? TileID.OpenDoor : TileID.ClosedDoor)) ||
            Cells(area).Any(q => Read(q) is { Present: true } tile && tile.Type == (open ? TileID.ClosedDoor : TileID.OpenDoor)))
            return new("failed", "门受阻、锁定或没有发生所请求的状态变化");
        Sync(swing);
        return new("succeeded", open ? "已打开门" : "已关闭门", true);
    }

    // Send a server tile rectangle including adjoining frames. Containers also require a native index update.
    private static void Sync(Rectangle area) => NetMessage.SendTileSquare(-1, area.X - 1, area.Y - 1,
        area.Width + 2, area.Height + 2);
}
