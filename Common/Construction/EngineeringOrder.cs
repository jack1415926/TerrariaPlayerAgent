using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ModLoader;

namespace TerrariaPlayerAgent.Common;

// Unified segmented WorldWorkOrder for 18D complex engineering:
// horizontal tunnels, flat passages, long vertical shafts, hellevators, minecart tracks,
// and verified temporary facility recycling.
// Uses genuine native tools (Player.PickTile), real WorldConstruction.Place / Minecart.FrameTrack,
// TerrainRoute approach, CraftBatchOrder supply, TemporaryFacilities tracking, and 16DE SafetyPause.
internal sealed class EngineeringOrder : WorldWorkOrder
{
    private readonly string id;
    private readonly string controllerToken;
    private readonly EngineeringSpec spec;
    private readonly TerrainRoute route = new();
    private readonly List<object> receipts = [];
    private CraftBatchOrder? supply;
    private bool supplied;

    // Segmented frontier state (no giant upfront tile arrays for deep hellevators!)
    private Point startTile;
    private Point endTile;
    private int directionX;
    private int shaftLeftX;
    private int shaftWidth;
    private int shaftCurrentY;
    private int shaftTargetY;
    private int tunnelHeight;
    private int frontierIndex;
    private int totalSlices;
    private List<(int X, int Y)> trackPath = [];
    private int trackItemType = ItemID.MinecartTrack;
    private TemporaryFacilities.FacilityRecord[] cleanupList = [];
    private int cleanupIndex;
    private bool inCleanupPhase;
    private WorldWorkResult? projectResult;
    private Rectangle? tunnelArea;

    // Per-cell execution & approach state
    private Vector2[]? approaches;
    private int approachIdx;
    private ulong approachDeadline;
    private ulong nextActionTick;
    private int stalledTicks;
    private int tilesDug;
    private int tilesPlaced;
    private int tracksPlaced;
    private int tempPlaced;
    private int tempRecycled;
    private int tempSkipped;
    private bool trackVerified;
    private int verifiedPassableSlices;
    private bool backpackFullNotified;

    internal override string Kind => "engineering";
    internal override string TimeoutReason => "工程施工达到总时限，已保留所有真实完成的进度";
    internal override string Activity => spec.Kind switch
    {
        EngineeringKind.CleanupTempFacilities => $"回收临时设施 {cleanupIndex}/{cleanupList.Length}（已拆 {tempRecycled}，跳过 {tempSkipped}）",
        EngineeringKind.Hellevator => $"地狱直通车 Y={shaftCurrentY}->{shaftTargetY}（已挖 {tilesDug}，临时 {tempPlaced}）",
        EngineeringKind.VerticalShaft => $"竖井施工 {frontierIndex}/{totalSlices} 层（已挖 {tilesDug}，临时 {tempPlaced}）",
        EngineeringKind.MinecartTrack => $"轨道施工 {frontierIndex}/{totalSlices} 格（已铺 {tracksPlaced}，已挖 {tilesDug}）",
        _ => $"通道施工 {frontierIndex}/{totalSlices} 段（已挖 {tilesDug}，已铺 {tilesPlaced}）"
    };

    private EngineeringOrder(string id, string controllerToken, Player actor, EngineeringSpec spec, ulong budget)
        : base(actor, budget)
    {
        this.id = id;
        this.controllerToken = controllerToken;
        this.spec = spec;
    }

    internal override void ResetRoute()
    {
        route.Clear();
        approaches = null;
        approachIdx = 0;
        approachDeadline = 0;
        supply?.ResetRoute();
    }

    internal static EngineeringOrder? Prepare(string id, string controllerToken, Player actor, EngineeringSpec spec,
        IntentSelection selection, WorldChest[] boxes, MagicNetwork? network, out string reason)
    {
        reason = "工程参数或施工范围无效。";
        Point actorFeet = new((int)(actor.Center.X / 16), (int)((actor.Bottom.Y - 2) / 16));

        // 1. Cleanup temporary facilities only
        if (spec.Kind == EngineeringKind.CleanupTempFacilities)
        {
            var tracker = ModContent.GetInstance<TemporaryFacilities>();
            var recs = tracker.ForController(controllerToken);
            if (recs.Length == 0)
            {
                reason = "当前没有记录到属于本控制者工程的临时施工设施。";
                return null;
            }
            if (FindPickaxeSlot(actor) < 0)
            {
                reason = "回收临时设施需要背包里有未收藏的镐或钻头。";
                return null;
            }
            var order = new EngineeringOrder(id, controllerToken, actor, spec, 24000)
            {
                cleanupList = recs,
                inCleanupPhase = true,
                totalSlices = recs.Length
            };
            return order;
        }

        // Resolve start, end, and area from spec + ConstructionWand selection
        Point start;
        Point end;
        int dirX = spec.Direction;

        if (spec.Kind is EngineeringKind.VerticalShaft or EngineeringKind.Hellevator)
        {
            if (FindPickaxeSlot(actor) < 0) { reason = "开挖竖井需要背包里有未收藏的镐或钻头。"; return null; }
            start = spec.Start is { } s ? new Point(s.X, s.Y) :
                selection.Start ?? (selection.Area is { } sa ? new Point(sa.Left, sa.Top) : new Point(actorFeet.X, actorFeet.Y + 1));
            int width = Math.Clamp(spec.Width > 0 ? spec.Width : 3, 2, 5);
            int targetY;
            if (spec.Kind == EngineeringKind.Hellevator)
            {
                // No artificial universal max depth cap: targets the world's real UnderworldLayer.
                int uw = Main.UnderworldLayer;
                targetY = uw > start.Y + 4 && uw < Main.maxTilesY - 6 ? uw : Main.maxTilesY - 8;
            }
            else if (spec.End is { } e)
            {
                targetY = Math.Max(start.Y + 1, e.Y);
            }
            else if (selection.End is { } se && se.Y > start.Y)
            {
                targetY = se.Y;
            }
            else if (selection.Area is { } sa2 && sa2.Height > 1)
            {
                width = Math.Clamp(sa2.Width, 2, 5);
                start = new Point(sa2.Left, sa2.Top);
                targetY = sa2.Bottom - 1;
            }
            else
            {
                int depth = spec.Depth > 0 ? spec.Depth : 24;
                targetY = Math.Min(Main.maxTilesY - 8, start.Y + depth - 1);
            }
            int leftX = spec.Start != null || selection.Area != null ? start.X : start.X - width / 2;
            leftX = Math.Clamp(leftX, 4, Main.maxTilesX - width - 5);
            start = new Point(leftX, Math.Clamp(start.Y, 4, Main.maxTilesY - 10));
            targetY = Math.Clamp(targetY, start.Y, Main.maxTilesY - 6);
            int rows = targetY - start.Y + 1;

            var order = new EngineeringOrder(id, controllerToken, actor, spec, ComputeBudget(rows))
            {
                startTile = start,
                endTile = new Point(leftX, targetY),
                shaftLeftX = leftX,
                shaftWidth = width,
                shaftCurrentY = start.Y,
                shaftTargetY = targetY,
                totalSlices = rows
            };
            return order;
        }

        if (spec.Kind == EngineeringKind.MinecartTrack)
        {
            int trackType = ResolveTrackItemType(spec.MaterialPreference);
            if (spec.Start is { } s && spec.End is { } e) { start = new Point(s.X, s.Y); end = new Point(e.X, e.Y); }
            else if (selection.Points.Length >= 2) { start = selection.Points[0]; end = selection.Points[^1]; }
            else if (selection.Area is { } sa) { start = new Point(sa.Left, sa.Bottom - 1); end = new Point(sa.Right - 1, sa.Bottom - 1); }
            else if ((spec.Start != null || selection.Mark != null || spec.Length > 0) && (dirX != 0 || spec.Length > 0))
            {
                start = spec.Start is { } s2 ? new Point(s2.X, s2.Y) : selection.Mark ?? actorFeet;
                int len = spec.Length > 0 ? spec.Length : 20;
                int d = dirX != 0 ? dirX : actor.direction;
                end = new Point(Math.Clamp(start.X + d * (len - 1), 4, Main.maxTilesX - 5), start.Y);
            }
            else
            {
                reason = "请用施工魔杖标记起点和终点（或框选区域），再要求铺设矿车轨道。";
                return null;
            }

            if (!WorldGen.InWorld(start.X, start.Y, 4) || !WorldGen.InWorld(end.X, end.Y, 4))
            { reason = "轨道起止坐标超出世界边界。"; return null; }

            var path = EngineeringPolicy.PlanTrackPath((start.X, start.Y), (end.X, end.Y), out string? slopeErr);
            if (path == null) { reason = slopeErr ?? "轨道坡度不合法。"; return null; }

            int neededTracks = path.Count(p => !NativeMinecart.IsTrack(p.X, p.Y));
            int haveTracks = CountItem(actor, trackType);
            if (neededTracks > 0 && haveTracks == 0 && !spec.AllowCraft && boxes.Length == 0 && network == null)
            {
                reason = $"背包缺少{Lang.GetItemNameValue(trackType)}（本线路预计需要 {neededTracks} 个）。可补充轨道，或追加「，允许制作」「，取料 箱名」。";
                return null;
            }

            // Check if obstacles exist along path when AllowDig is true
            bool needsDig = path.Any(p => TrackCellNeedsDig(p.X, p.Y));
            if (needsDig && spec.AllowDig && FindPickaxeSlot(actor) < 0)
            { reason = "轨道沿线存在地形障碍，需要背包里有未收藏的镐或钻头。"; return null; }

            var order = new EngineeringOrder(id, controllerToken, actor, spec, ComputeBudget(path.Count))
            {
                startTile = start,
                endTile = end,
                directionX = end.X >= start.X ? 1 : -1,
                trackPath = path,
                trackItemType = trackType,
                totalSlices = path.Count
            };
            if (neededTracks > haveTracks && (spec.AllowCraft || boxes.Length > 0 || network != null))
            {
                order.supply = new CraftBatchOrder(id, actor, [new CraftPlan.Target(trackType, neededTracks)],
                    boxes, null, null, false, false, !spec.AllowCraft, network, replenish: true);
                order.supply.BindChild(Guid.NewGuid().ToString("N"), id, order.Deadline);
            }
            return order;
        }

        // Horizontal Tunnel / Flat Passage
        if (FindPickaxeSlot(actor) < 0) { reason = "挖掘通道或隧道需要背包里有未收藏的镐或钻头。"; return null; }
        int height = Math.Clamp(spec.Height > 0 ? spec.Height : 3, 3, 6);

        Rectangle? bounds = spec.Area is { } areaSpec
            ? new Rectangle(areaSpec.X, areaSpec.Y, areaSpec.Width, areaSpec.Height)
            : spec.Start == null && selection.Points.Length < 2 ? selection.Area : null;
        if (bounds is { } area)
        {
            if (area.Width <= 0 || area.Height < 3 || area.Width > Main.maxTilesX ||
                !WorldGen.InWorld(area.Left, area.Top, 4) || !WorldGen.InWorld(area.Right - 1, area.Bottom - 1, 4))
            { reason = "通道选区必须在世界内，并至少包含三格净空。"; return null; }
            // Three rows are all headroom. With more rows the last row is the floor.
            int floor = area.Height == 3 ? area.Bottom : area.Bottom - 1;
            start = new Point(area.Left, floor);
            end = new Point(area.Right - 1, floor);
            height = Math.Min(6, floor - area.Top);
        }
        else if (spec.Start is { } s && spec.End is { } e)
        {
            start = new Point(s.X, s.Y);
            end = new Point(e.X, e.Y);
        }
        else if (selection.Points.Length >= 2)
        {
            start = selection.Points[0];
            end = selection.Points[^1];
            // If mostly vertical ("把这两个标记之间打通" with two vertically aligned marks), delegate to vertical shaft!
            if (Math.Abs(end.Y - start.Y) > Math.Abs(end.X - start.X) * 2 && Math.Abs(end.Y - start.Y) >= 4)
            {
                Point top = start.Y <= end.Y ? start : end;
                Point bot = start.Y <= end.Y ? end : start;
                return Prepare(id, controllerToken, actor,
                    spec with { Kind = EngineeringKind.VerticalShaft, Start = (top.X, top.Y), End = (bot.X, bot.Y), Width = 3 },
                    selection, boxes, network, out reason);
            }
        }
        else
        {
            start = spec.Start is { } s2 ? new Point(s2.X, s2.Y) : selection.Mark ?? actorFeet;
            int len = spec.Length > 0 ? spec.Length : 20;
            int d = dirX != 0 ? dirX : actor.direction;
            end = new Point(Math.Clamp(start.X + d * (len - 1), 4, Main.maxTilesX - 5), start.Y);
        }

        if (!WorldGen.InWorld(start.X, start.Y, 4) || !WorldGen.InWorld(end.X, end.Y, 4))
        { reason = "通道起止坐标超出世界边界。"; return null; }

        int dxTotal = Math.Abs(end.X - start.X) + 1;
        var tunnelOrder = new EngineeringOrder(id, controllerToken, actor, spec, ComputeBudget(dxTotal))
        {
            startTile = start,
            endTile = end,
            directionX = end.X >= start.X ? 1 : -1,
            tunnelHeight = height,
            tunnelArea = bounds,
            totalSlices = dxTotal
        };
        return tunnelOrder;
    }

    private static ulong ComputeBudget(int slices) =>
        (ulong)Math.Clamp((long)Math.Max(1, slices) * 480L, 36000L, 720000L);

    internal override WorldWorkResult? AdvanceWork(DemoPlayerSystem demo, Func<bool> owns)
    {
        if (!owns()) return new("cancelled", "authorization_lost", "工程授权已失效，已保留已完成进度");
        if (Expired) return new("failed", "deadline", TimeoutReason);
        if (Actor.noBuilding) return new("failed", "no_building", "角色当前禁止施工或挖掘");

        // Optional authorized supply sub-phase (reuses CraftBatchOrder!)
        if (supply != null)
        {
            if (supply.AdvanceWork(demo, owns) is not { } outcome) return null;
            var res = supply.ConfirmOutcome(outcome);
            supplied = res.Committed == true;
            supply = null;
            if (res.Status != "succeeded" && CountItem(Actor, trackItemType) == 0)
                return new(HasProgress ? "partial" : res.Status, res.ReasonCode, res.Description, HasProgress);
            return null;
        }

        if (Main.GameUpdateCount < nextActionTick || Actor.itemAnimation > 0 || Actor.itemTime > 0)
            return null;

        if (++stalledTicks > 900)
            return new(HasProgress ? "partial" : "failed", "no_progress",
                $"工程在当前作业面连续无进展，已安全中止并保留已完成进度（{Activity}）", HasProgress);

        if (inCleanupPhase)
            return AdvanceCleanup(demo, owns);

        return spec.Kind switch
        {
            EngineeringKind.VerticalShaft or EngineeringKind.Hellevator => AdvanceShaft(demo, owns),
            EngineeringKind.MinecartTrack => AdvanceTrack(demo, owns),
            _ => AdvanceTunnel(demo, owns)
        };
    }

    private bool HasProgress => tilesDug > 0 || tilesPlaced > 0 || tracksPlaced > 0 || tempRecycled > 0 || supplied;

    private WorldWorkResult? AdvanceTunnel(DemoPlayerSystem demo, Func<bool> owns)
    {
        while (frontierIndex < totalSlices)
        {
            int x = startTile.X + frontierIndex * directionX;
            // Interpolate floor Y smoothly if start.Y != end.Y
            int floorY = totalSlices <= 1 ? startTile.Y :
                startTile.Y + (int)Math.Round((endTile.Y - startTile.Y) * (frontierIndex / (double)(totalSlices - 1)));
            floorY = Math.Clamp(floorY, tunnelHeight + 3, Main.maxTilesY - 5);

            // 1. Check & dig headroom cells [floorY - tunnelHeight .. floorY - 1] top-down or bottom-up
            for (int y = floorY - tunnelHeight; y <= floorY - 1; y++)
            {
                Point cell = new(x, y);
                if (!NeedsDigForPassage(cell)) continue;
                if (HasUnprotectedLavaAdjacent(cell))
                    return new(HasProgress ? "partial" : "failed", "lava_hazard",
                        $"前方 ({x},{y}) 邻近岩浆且角色无防岩浆能力，已暂停保存进度（已完成 {frontierIndex}/{totalSlices} 段）", HasProgress);
                var step = ExecuteDigCell(demo, cell, owns);
                if (step != null) return step;
                return null;
            }

            // 2. Ensure passable floor at floorY (bridge gap with real blocks/platforms if available)
            Point floorPt = new(x, floorY);
            Tile floorTile = Main.tile[floorPt.X, floorPt.Y];
            bool solidFloor = floorTile.HasTile && !floorTile.IsActuated &&
                (Main.tileSolid[floorTile.TileType] || Main.tileSolidTop[floorTile.TileType]);
            if (!solidFloor)
            {
                if (tunnelArea is { } area && !area.Contains(floorPt))
                    return new(HasProgress ? "partial" : "failed", "floor_outside_selection",
                        "选区下方缺少地板，未在选区外铺路。请将地板一并框入。", HasProgress);
                int matSlot = FindFloorMaterialSlot(Actor);
                if (matSlot >= 0)
                {
                    var step = ExecutePlaceCell(demo, floorPt, matSlot, isTemp: false, owns);
                    if (step != null) return step;
                    return null;
                }
                else if (spec.Kind == EngineeringKind.FlatPassage)
                {
                    return new(HasProgress ? "partial" : "failed", "missing_floor_material",
                        $"({x},{floorY}) 脚下悬空且背包缺少铺路方块或平台，已保留已完成进度（{frontierIndex}/{totalSlices} 段）", HasProgress);
                }
            }

            // Verify this slice is genuinely passable before advancing frontier
            if (IsTunnelSlicePassable(x, floorY, tunnelHeight)) verifiedPassableSlices++;
            frontierIndex++;
            stalledTicks = 0;
            ResetRoute();
        }

        return FinishProject(new("succeeded", "tunnel_complete",
            $"通道施工完成：共推进 {totalSlices} 段（实测可通行 {verifiedPassableSlices} 段），实挖 {tilesDug} 格，铺设 {tilesPlaced} 格",
            HasProgress));
    }

    private WorldWorkResult? AdvanceShaft(DemoPlayerSystem demo, Func<bool> owns)
    {
        while (shaftCurrentY <= shaftTargetY)
        {
            int y = shaftCurrentY;

            // Check lava directly beneath this row before opening into lava!
            if (!spec.AllowRisk && !NativeLiquid.HasLavaProtection(Actor))
            {
                for (int dx = 0; dx < shaftWidth; dx++)
                {
                    Point below = new(shaftLeftX + dx, y + 1);
                    if (WorldGen.InWorld(below.X, below.Y, 3) &&
                        Main.tile[below.X, below.Y].LiquidAmount > 0 &&
                        Main.tile[below.X, below.Y].LiquidType == LiquidID.Lava)
                    {
                        return new(HasProgress ? "partial" : "failed", "lava_hazard",
                            $"竖井 Y={y + 1} 处检测到岩浆且角色无防岩浆能力，已保留已完成进度（深度推进至 Y={y}，共挖 {tilesDug} 格）",
                            HasProgress);
                    }
                }
            }

            // Check fall protection when digging into a deep open cavern below
            bool deepAirBelow = CountAirDepthBelow(shaftLeftX + shaftWidth / 2, y) > 20;
            bool actorSafeFall = Actor.noFallDmg || Actor.wingsLogic > 0 || Actor.slowFall ||
                NativeMotion.HasInfiniteFlight(Actor);
            if (deepAirBelow && !actorSafeFall && spec.AllowTempFacilities)
            {
                // Deploy a real rope or safety platform on shaftLeftX edge if AI actually has them (never conjures!)
                Point anchorPt = new(shaftLeftX, y);
                if (!Main.tile[anchorPt.X, anchorPt.Y].HasTile)
                {
                    int safetySlot = FindTempAidSlot(Actor, preferRope: true);
                    if (safetySlot >= 0)
                    {
                        var step = ExecutePlaceCell(demo, anchorPt, safetySlot, isTemp: true, owns);
                        if (step != null) return step;
                        return null;
                    }
                    else if (!spec.AllowRisk)
                    {
                        return new(HasProgress ? "partial" : "failed", "fall_risk_no_aid",
                            $"Y={y} 下方为深空洞穴，角色缺少防摔能力且背包无绳索/平台，已安全暂停保留进度（已推进 {frontierIndex}/{totalSlices} 层）",
                            HasProgress);
                    }
                }
            }

            // Dig each column of this row (leaving edge rope intact if placed)
            for (int dx = 0; dx < shaftWidth; dx++)
            {
                Point cell = new(shaftLeftX + dx, y);
                if (!NeedsDigForPassage(cell)) continue;
                // Do not dig out a temporary rope/platform we intentionally placed on the edge for ascent
                if (ModContent.GetInstance<TemporaryFacilities>().IsTrackedTemporary(cell, id)) continue;
                var step = ExecuteDigCell(demo, cell, owns);
                if (step != null) return step;
                return null;
            }

            // Periodically place authorized climbing aid (rope every tile or platform every 6 rows) if AI has real materials
            if (spec.AllowTempFacilities && (y - startTile.Y) > 0 && (y - startTile.Y) % 6 == 0)
            {
                Point aidPt = new(shaftLeftX, y);
                if (!Main.tile[aidPt.X, aidPt.Y].HasTile)
                {
                    int aidSlot = FindTempAidSlot(Actor, preferRope: false);
                    if (aidSlot >= 0 && NativeMining.InItemRange(Actor, Actor.inventory[aidSlot], aidPt.X, aidPt.Y))
                    {
                        var step = ExecutePlaceCell(demo, aidPt, aidSlot, isTemp: true, owns);
                        if (step != null) return step;
                        return null;
                    }
                }
            }

            CheckBackpackSpace();
            shaftCurrentY++;
            frontierIndex++;
            verifiedPassableSlices++;
            stalledTicks = 0;
            ResetRoute();
        }

        string label = spec.Kind == EngineeringKind.Hellevator ? "地狱直通车" : "竖井";
        return FinishProject(new("succeeded", "shaft_complete",
            $"{label}施工完成（宽 {shaftWidth} 格，Y={startTile.Y}→{shaftTargetY}）：实挖 {tilesDug} 格，临时辅助设施 {tempPlaced} 处",
            HasProgress));
    }

    private WorldWorkResult? AdvanceTrack(DemoPlayerSystem demo, Func<bool> owns)
    {
        while (frontierIndex < trackPath.Count)
        {
            var (x, y) = trackPath[frontierIndex];
            Point trackPt = new(x, y);

            // 1. Clear obstacles on track tile and cart headroom (3 tiles above track) when digging is allowed
            if (spec.AllowDig)
            {
                for (int dy = -3; dy <= 0; dy++)
                {
                    Point clearPt = new(x, y + dy);
                    if (!WorldGen.InWorld(clearPt.X, clearPt.Y, 3)) continue;
                    Tile t = Main.tile[clearPt.X, clearPt.Y];
                    if (dy == 0 && t.HasTile && t.TileType == TileID.MinecartTrack) continue;
                    if (!NeedsDigForPassage(clearPt)) continue;
                    var step = ExecuteDigCell(demo, clearPt, owns);
                    if (step != null) return step;
                    return null;
                }
            }

            // 2. Place real minecart track if not already present
            if (!NativeMinecart.IsTrack(x, y))
            {
                int slot = FindItemSlot(Actor, trackItemType);
                if (slot < 0)
                {
                    return new(HasProgress ? "partial" : "failed", "out_of_tracks",
                        $"轨道材料已耗尽（已完成 {frontierIndex}/{trackPath.Count} 格，共铺设 {tracksPlaced} 格），已保留已完成线路",
                        HasProgress);
                }
                var step = ExecutePlaceTrackCell(demo, trackPt, slot, owns);
                if (step != null) return step;
                return null;
            }

            frontierIndex++;
            stalledTicks = 0;
            ResetRoute();
        }

        // End-to-end real native track traversability verification (not just counting placed tiles!)
        bool traversable = VerifyTrackTraversability(out string verifyDetail);
        trackVerified = traversable;

        if (!traversable)
            return FinishProject(new("partial", "track_not_traversable",
                $"轨道铺设结束（共铺设 {tracksPlaced} 格），但原生通行复核未完全通过：{verifyDetail}",
                HasProgress));

        return FinishProject(new("succeeded", "track_verified",
            $"矿车轨道线路建成并通过原生连通与净空复核（{startTile.X},{startTile.Y}→{endTile.X},{endTile.Y}，共铺设 {tracksPlaced} 格，{verifyDetail}）",
            HasProgress));
    }

    private WorldWorkResult? AdvanceCleanup(DemoPlayerSystem demo, Func<bool> owns)
    {
        var tracker = ModContent.GetInstance<TemporaryFacilities>();
        while (cleanupIndex < cleanupList.Length)
        {
            var rec = cleanupList[cleanupIndex];
            if (!TemporaryFacilities.CanSafelyRecycle(rec, out string skipReason, Actor))
            {
                receipts.Add(new { step = "skip_temp", rec.Tile.X, rec.Tile.Y, skipReason });
                tempSkipped++;
                if (skipReason == "已被移除") tracker.Forget(rec.Tile);
                cleanupIndex++;
                continue;
            }
            int pickSlot = FindPickaxeSlot(Actor);
            if (pickSlot < 0)
                return new(tempRecycled > 0 ? "partial" : "failed", "missing_pickaxe", "缺少镐或钻头，无法继续回收临时设施", tempRecycled > 0);
            Item tool = Actor.inventory[pickSlot];
            if (!NativeMining.InItemRange(Actor, tool, rec.Tile.X, rec.Tile.Y))
            {
                if (Approach(demo, rec.Tile, owns, allowScaffolding: false)) return null;
                receipts.Add(new { step = "unreachable_temp", rec.Tile.X, rec.Tile.Y });
                tempSkipped++;
                cleanupIndex++;
                ResetRoute();
                continue;
            }
            demo.Stop();
            demo.SelectItem(pickSlot);
            Actor.direction = rec.Tile.X * 16 + 8 >= Actor.Center.X ? 1 : -1;
            Actor.PickTile(rec.Tile.X, rec.Tile.Y, tool.pick);
            nextActionTick = Main.GameUpdateCount + (ulong)Math.Max(2, tool.useTime);
            if (!Main.tile[rec.Tile.X, rec.Tile.Y].HasTile)
            {
                NetMessage.SendTileSquare(-1, rec.Tile.X - 1, rec.Tile.Y - 1, 3, 3);
                tracker.Forget(rec.Tile);
                tempRecycled++;
                cleanupIndex++;
                stalledTicks = 0;
                ResetRoute();
            }
            return null;
        }

        string summary = $"临时设施已回收 {tempRecycled} 处，跳过 {tempSkipped} 处";
        return projectResult is { } result
            ? result with { Description = result.Description + "。" + summary, Committed = HasProgress }
            : new("succeeded", "cleanup_complete", summary, HasProgress);
    }

    private WorldWorkResult? FinishProject(WorldWorkResult result)
    {
        if (!spec.CleanupTempAfter) return result;
        var recs = ModContent.GetInstance<TemporaryFacilities>().ForProject(id);
        if (recs.Length == 0) return result;
        projectResult = result;
        cleanupList = recs;
        cleanupIndex = 0;
        inCleanupPhase = true;
        ResetRoute();
        return null;
    }

    private WorldWorkResult? ExecuteDigCell(DemoPlayerSystem demo, Point cell, Func<bool> owns)
    {
        if (CheckProtectedTile(cell, out string protectReason))
            return new(HasProgress ? "partial" : "failed", "protected_tile",
                $"({cell.X},{cell.Y}) {protectReason}，未授权拆除，已保留已完成进度", HasProgress);

        int pickSlot = FindPickaxeSlot(Actor);
        if (pickSlot < 0)
            return new(HasProgress ? "partial" : "failed", "missing_pickaxe", "背包缺少可用的镐或钻头", HasProgress);

        Item tool = Actor.inventory[pickSlot];
        if (!Actor.HasEnoughPickPowerToHurtTile(cell.X, cell.Y) || NativeMining.PickDamage(Actor, tool, cell.X, cell.Y) <= 0)
        {
            ushort tt = Main.tile[cell.X, cell.Y].TileType;
            string tileName = tt switch
            {
                TileID.LihzahrdBrick => "丛林蜥蜴砖",
                TileID.Ebonstone => "黑檀石",
                TileID.Crimstone => "猩红石",
                TileID.Pearlstone => "珍珠石",
                TileID.Hellstone => "狱石",
                TileID.BlueDungeonBrick or TileID.GreenDungeonBrick or TileID.PinkDungeonBrick => "地牢砖",
                TileID.Demonite => "魔矿",
                TileID.Crimtane => "猩红矿",
                TileID.Obsidian => "黑曜石",
                _ => TileID.Search.GetName(tt) ?? $"方块 #{tt}"
            };
            return new(HasProgress ? "partial" : "failed", "insufficient_pick_power",
                $"({cell.X}, {cell.Y}) 的 {tileName} 硬度超出当前工具镐力（{tool.Name} 镐力 {tool.pick}），已保留已完成进度", HasProgress);
        }

        if (!NativeMining.InItemRange(Actor, tool, cell.X, cell.Y))
        {
            if (Approach(demo, cell, owns, allowScaffolding: spec.AllowTempFacilities)) return null;
            return new(HasProgress ? "partial" : "failed", "unreachable",
                $"无法到达挖掘点 ({cell.X},{cell.Y}) 的合法站位，已保留已完成进度", HasProgress);
        }

        if (!owns()) return new("cancelled", "authorization_lost", "挖掘前授权已失效");
        demo.Stop();
        demo.SelectItem(pickSlot);
        Actor.direction = cell.X * 16 + 8 >= Actor.Center.X ? 1 : -1;
        ushort beforeType = Main.tile[cell.X, cell.Y].TileType;
        Actor.PickTile(cell.X, cell.Y, tool.pick);
        nextActionTick = Main.GameUpdateCount + (ulong)Math.Max(2, tool.useTime);

        if (!Main.tile[cell.X, cell.Y].HasTile || Main.tile[cell.X, cell.Y].TileType != beforeType)
        {
            NetMessage.SendTileSquare(-1, cell.X - 1, cell.Y - 1, 3, 3);
            tilesDug++;
            stalledTicks = 0;
        }
        return null;
    }

    private WorldWorkResult? ExecutePlaceCell(DemoPlayerSystem demo, Point cell, int itemSlot, bool isTemp, Func<bool> owns)
    {
        Item item = Actor.inventory[itemSlot];
        var req = new ConstructionRequest(ConstructionAction.PlaceTile, cell, item.type);
        if (!WorldConstruction.InReach(Actor, req, item) || WorldConstruction.WorkerOccupiesPlacement(Actor, req, item))
        {
            if (Approach(demo, cell, owns, allowScaffolding: false)) return null;
            return new(HasProgress ? "partial" : "failed", "unreachable", $"无法到达放置点 ({cell.X},{cell.Y})", HasProgress);
        }

        bool wasEmpty = !Main.tile[cell.X, cell.Y].HasTile;
        int tileType = item.createTile;
        int itemType = item.type;
        int style = item.placeStyle;
        demo.Stop();
        demo.SelectItem(itemSlot);
        var edit = WorldConstruction.Place(Actor, req, item, itemSlot, owns);
        if (edit.Status != "succeeded")
            return new(HasProgress ? "partial" : edit.Status, "place_failed", $"({cell.X}, {cell.Y}) {edit.Reason}", HasProgress);

        tilesPlaced++;
        stalledTicks = 0;
        if (isTemp && wasEmpty)
        {
            tempPlaced++;
            ModContent.GetInstance<TemporaryFacilities>().RecordPlaced(cell, tileType, itemType, style, id, controllerToken);
        }
        nextActionTick = Main.GameUpdateCount + (ulong)Math.Max(2, item.useTime);
        return null;
    }

    private WorldWorkResult? ExecutePlaceTrackCell(DemoPlayerSystem demo, Point cell, int itemSlot, Func<bool> owns)
    {
        Item item = Actor.inventory[itemSlot];
        var req = new ConstructionRequest(ConstructionAction.PlaceTile, cell, item.type);
        if (!NativeMining.InItemRange(Actor, item, cell.X, cell.Y))
        {
            if (Approach(demo, cell, owns, allowScaffolding: spec.AllowTempFacilities)) return null;
            return new(HasProgress ? "partial" : "failed", "unreachable",
                $"无法到达轨道铺设点 ({cell.X},{cell.Y})，已保留已完成线路（{tracksPlaced} 格）", HasProgress);
        }

        demo.Stop();
        demo.SelectItem(itemSlot);
        var edit = WorldConstruction.Place(Actor, req, item, itemSlot, owns);
        if (edit.Status != "succeeded")
            return new(HasProgress ? "partial" : edit.Status, "track_place_failed", $"({cell.X}, {cell.Y}) {edit.Reason}", HasProgress);

        // Apply native Minecart.FrameTrack to link slopes and neighboring tracks authentically!
        Minecart.FrameTrack(cell.X, cell.Y, pound: false);
        if (frontierIndex > 0)
        {
            var prev = trackPath[frontierIndex - 1];
            if (NativeMinecart.IsTrack(prev.X, prev.Y))
                Minecart.FrameTrack(prev.X, prev.Y, pound: false);
        }
        NetMessage.SendTileSquare(-1, cell.X - 1, cell.Y - 1, 3, 3);
        tracksPlaced++;
        tilesPlaced++;
        stalledTicks = 0;
        nextActionTick = Main.GameUpdateCount + (ulong)Math.Max(2, item.useTime);
        return null;
    }

    private bool VerifyTrackTraversability(out string detail)
    {
        if (trackPath.Count == 0) { detail = "空线路"; return false; }
        int cartType = NativeMinecart.ResolveCartMountType(Actor);
        for (int i = 0; i < trackPath.Count; i++)
        {
            var (x, y) = trackPath[i];
            if (!NativeMinecart.IsTrack(x, y))
            { detail = $"第 {i + 1} 格 ({x},{y}) 缺少轨道"; return false; }
            if (!NativeMinecart.ClearCartBody(Actor, new Point(x, y), cartType))
            { detail = $"第 {i + 1} 格 ({x},{y}) 上方矿车净空不足"; return false; }
        }
        if (trackPath.Count == 1)
        {
            detail = "单格轨道与净空正常";
            return true;
        }
        return NativeMinecart.VerifyTrackFrames(trackPath, out detail);
    }

    private bool Approach(DemoPlayerSystem demo, Point target, Func<bool> owns, bool allowScaffolding)
    {
        approaches ??= FindApproachFeet(target).Distinct().OrderBy(f => Vector2.DistanceSquared(f, Actor.Bottom)).Take(12).ToArray();
        while (approachIdx < approaches.Length)
        {
            if (approachDeadline == 0) approachDeadline = Main.GameUpdateCount + 240;
            Vector2 feet = approaches[approachIdx];
            if (Main.GameUpdateCount < approachDeadline && TerrainRoute.Standable(Actor, feet) &&
                route.Advance(demo, Actor, feet, findDetour: true) == RouteProgress.Moving)
                return true;
            demo.Stop();
            route.Clear();
            approachDeadline = 0;
            approachIdx++;
        }

        // If local path exhausted and temporary facilities are authorized, try placing a real stepping platform/scaffold toward target.
        if (allowScaffolding)
        {
            int scaffoldSlot = FindTempAidSlot(Actor, preferRope: false);
            if (scaffoldSlot >= 0)
            {
                Point actorTile = new((int)(Actor.Center.X / 16), (int)((Actor.Bottom.Y - 2) / 16));
                int stepX = Math.Sign(target.X - actorTile.X);
                int stepY = Math.Sign(target.Y - actorTile.Y);
                Point scaffoldPt = new(actorTile.X + stepX, actorTile.Y + (stepY < 0 ? -2 : 0));
                if ((tunnelArea == null || tunnelArea.Value.Contains(scaffoldPt)) &&
                    WorldGen.InWorld(scaffoldPt.X, scaffoldPt.Y, 4) && !Main.tile[scaffoldPt.X, scaffoldPt.Y].HasTile)
                {
                    Item mat = Actor.inventory[scaffoldSlot];
                    var placeReq = new ConstructionRequest(ConstructionAction.PlaceTile, scaffoldPt, mat.type);
                    if (WorldConstruction.PlacementSupportFailure(placeReq, mat) == null &&
                        WorldConstruction.InReach(Actor, placeReq, mat) &&
                        !WorldConstruction.WorkerOccupiesPlacement(Actor, placeReq, mat))
                    {
                        var edit = WorldConstruction.Place(Actor, placeReq, mat, scaffoldSlot, owns);
                        if (edit.Status == "succeeded")
                        {
                            tilesPlaced++;
                            tempPlaced++;
                            ModContent.GetInstance<TemporaryFacilities>().RecordPlaced(
                                scaffoldPt, mat.createTile, mat.type, mat.placeStyle, id, controllerToken);
                            ResetRoute();
                            return true;
                        }
                    }
                }
            }
        }
        return false;
    }

    private IEnumerable<Vector2> FindApproachFeet(Point target)
    {
        Vector2 center = target.ToWorldCoordinates();
        foreach (int dx in new[] { -48, -32, -16, 0, 16, 32, 48, -64, 64 })
        foreach (int dy in new[] { 0, -16, 16, -32, 32, -48, 48 })
        {
            Vector2 feet = LocalTerrain.GroundNear(center + new Vector2(dx, dy));
            if (Math.Abs(feet.Y - center.Y) <= 96 && Math.Abs(feet.X - center.X) <= 88 && TerrainRoute.Standable(Actor, feet))
                yield return feet;
        }
    }

    private void CheckBackpackSpace()
    {
        if (backpackFullNotified) return;
        bool hasEmpty = false;
        for (int i = 0; i < WorldChest.InventorySlots; i++)
            if (Actor.inventory[i].IsAir) { hasEmpty = true; break; }
        if (!hasEmpty)
        {
            backpackFullNotified = true;
            ModContent.GetInstance<MultiplayerProbe>()?.NotifyController("[TPA] 提示：工程挖掘中 AI 背包已满，新增掉落物将留在地面。");
        }
    }

    private bool CheckProtectedTile(Point p, out string reason)
    {
        reason = "";
        Tile t = Main.tile[p.X, p.Y];
        if (!t.HasTile) return false;
        if (WorldConstruction.Wired(p)) { reason = "包含原有电线或制动器"; return true; }
        if (TileEntity.ByPosition.ContainsKey(new Point16(p.X, p.Y))) { reason = "包含独立图格实体"; return true; }
        if (WorldConstruction.IsChest(t.TileType)) { reason = "为受保护的宝箱"; return true; }
        if (Main.tileFrameImportant[t.TileType] && !ResourceTiles.NaturalPlant(t.TileType) &&
            t.TileType != TileID.MinecartTrack && t.TileType != TileID.Platforms && t.TileType != TileID.Rope)
        {
            reason = $"为受保护的设施或家具（{FacilityMemory.StationLabel(t.TileType)}）";
            return true;
        }
        if (!WorldGen.CanKillTile(p.X, p.Y)) { reason = "受原生世界规则保护不可破坏"; return true; }
        // Protect tile under another active player (do not dig the floor out from under human players!)
        foreach (Player plr in Main.player)
        {
            if (plr is not { active: true, dead: false, ghost: false } || ReferenceEquals(plr, Actor)) continue;
            if (Math.Abs(plr.Bottom.Y - p.Y * 16) < 12 && plr.Right.X > p.X * 16 && plr.Left.X < (p.X + 1) * 16)
            { reason = $"正支撑其他玩家 {plr.name}"; return true; }
        }
        return false;
    }

    private bool HasUnprotectedLavaAdjacent(Point p)
    {
        if (spec.AllowRisk || NativeLiquid.HasLavaProtection(Actor)) return false;
        Point[] dirs = [new(0, -1), new(1, 0), new(-1, 0), new(0, 1)];
        foreach (Point d in dirs)
        {
            Point n = new(p.X + d.X, p.Y + d.Y);
            if (WorldGen.InWorld(n.X, n.Y, 3) && Main.tile[n.X, n.Y].LiquidAmount > 0 &&
                Main.tile[n.X, n.Y].LiquidType == LiquidID.Lava)
                return true;
        }
        return false;
    }

    private static bool NeedsDigForPassage(Point p)
    {
        if (!WorldGen.InWorld(p.X, p.Y, 3)) return false;
        Tile t = Main.tile[p.X, p.Y];
        return t.HasTile && !t.IsActuated && Main.tileSolid[t.TileType] && !Main.tileSolidTop[t.TileType];
    }

    private static bool TrackCellNeedsDig(int x, int y)
    {
        for (int dy = -3; dy <= 0; dy++)
            if (NeedsDigForPassage(new Point(x, y + dy)))
                return true;
        return false;
    }

    private static bool IsTunnelSlicePassable(int x, int floorY, int height)
    {
        for (int y = floorY - height; y <= floorY - 1; y++)
            if (NeedsDigForPassage(new Point(x, y))) return false;
        return true;
    }

    private static int CountAirDepthBelow(int x, int y)
    {
        int air = 0;
        for (int cy = y + 1; cy < Math.Min(Main.maxTilesY - 4, y + 32); cy++)
        {
            Tile t = Main.tile[x, cy];
            if (t.HasTile && !t.IsActuated && (Main.tileSolid[t.TileType] || Main.tileSolidTop[t.TileType]))
                break;
            air++;
        }
        return air;
    }

    private static int FindPickaxeSlot(Player actor)
    {
        int best = -1, bestPick = -1;
        for (int i = 0; i < WorldChest.InventorySlots; i++)
        {
            Item it = actor.inventory[i];
            if (!WorldChest.Available(it) || !NativeMining.SupportedPickaxe(it)) continue;
            if (it.pick > bestPick) { bestPick = it.pick; best = i; }
        }
        return best;
    }

    private static int FindFloorMaterialSlot(Player actor)
    {
        int[] pref = [ItemID.WoodPlatform, ItemID.Wood, ItemID.DirtBlock, ItemID.StoneBlock];
        foreach (int id in pref)
            if (FindItemSlot(actor, id) is int s and >= 0) return s;
        for (int i = 0; i < WorldChest.InventorySlots; i++)
        {
            Item it = actor.inventory[i];
            if (WorldChest.Available(it) && it.consumable && it.createTile >= TileID.Dirt &&
                (it.createTile == TileID.Platforms ||
                 Main.tileSolid[it.createTile] && !Main.tileFrameImportant[it.createTile] && !TileID.Sets.Falling[it.createTile]))
                return i;
        }
        return -1;
    }

    private static int FindTempAidSlot(Player actor, bool preferRope)
    {
        int[] order = preferRope
            ? [ItemID.Rope, ItemID.VineRope, ItemID.SilkRope, ItemID.WebRope, ItemID.WoodPlatform]
            : [ItemID.WoodPlatform, ItemID.Rope, ItemID.VineRope, ItemID.SilkRope, ItemID.WebRope];
        foreach (int id in order)
            if (FindItemSlot(actor, id) is int s and >= 0) return s;
        // Any platform item (including modded platforms)
        for (int i = 0; i < WorldChest.InventorySlots; i++)
        {
            Item it = actor.inventory[i];
            if (WorldChest.Available(it) && it.consumable && (it.createTile == TileID.Platforms || it.createTile == TileID.Rope))
                return i;
        }
        return -1;
    }

    private static int FindItemSlot(Player actor, int itemType)
    {
        for (int i = 0; i < WorldChest.InventorySlots; i++)
            if (WorldChest.Available(actor.inventory[i]) && actor.inventory[i].type == itemType)
                return i;
        return -1;
    }

    private static int CountItem(Player actor, int itemType) =>
        actor.inventory.Take(WorldChest.InventorySlots)
            .Where(i => WorldChest.Available(i) && i.type == itemType).Sum(i => i.stack);

    private static int ResolveTrackItemType(string preference) => preference switch
    {
        "加速轨道" => ItemID.BoosterTrack,
        "压力板轨道" => ItemID.PressureTrack,
        _ => ItemID.MinecartTrack
    };

    internal override object Evidence(WorldWorkResult result) => new
    {
        id, kind = spec.Kind.ToString(), status = result.Status, reason = result.Description,
        start = new { startTile.X, startTile.Y }, end = new { endTile.X, endTile.Y },
        frontier = frontierIndex, totalSlices, tilesDug, tilesPlaced, tracksPlaced,
        tempPlaced, tempRecycled, tempSkipped, trackVerified, verifiedPassableSlices,
        receipts = receipts.TakeLast(32).ToArray()
    };
}
