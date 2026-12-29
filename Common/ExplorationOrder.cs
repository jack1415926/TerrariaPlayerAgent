using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.ObjectData;
using static TerrariaPlayerAgent.Common.ExplorationMemory.Kind;

namespace TerrariaPlayerAgent.Common;

internal sealed record ExplorationRequest(string Purpose, int Radius, int Seconds, SurfaceMining? Ore = null,
    int Take = 0, int Open = 0, bool Recall = false, CraftPlan.Target[]? Products = null);

// Chooses local observation points only. TerrainRoute owns all movement and reachability decisions.
internal sealed class ExplorationOrder(Player actor, ExplorationRequest request, Vector2 home, ulong accepted,
    Action<SurfaceMining, ulong> gather) : WorldWorkOrder(actor, (ulong)request.Seconds * 60)
{
    private const int Sight = 9, Height = 7, Width = Sight * 2 + 1, Samples = Width * (Height * 2 + 1);
    internal const int Slice = 24, MaxLegs = 48, MaxRadius = 160;
    private readonly int maxLegs = Math.Clamp(request.Radius * 3 / 4, MaxLegs, 96);
    private readonly TerrainRoute route = new();
    private readonly List<Vector2> trail = [home];
    private readonly HashSet<Point> attempts = [];
    private readonly HashSet<Point> visited = [home.ToTileCoordinates()];
    private readonly HashSet<Point> dug = [];
    private readonly HashSet<Point> failedReturnNodes = [];
    private readonly List<Point> stands = [], ores = [], cover = [];
    private readonly List<Point> hazards = [];
    private readonly List<WoodCollection.Result> receipts = [];
    private readonly Dictionary<Point, string> discoveries = [];
    private readonly ulong turnAt = accepted + (ulong)request.Seconds * 36;
    private ExplorationMemory Map => FacilityMemory.Current.Exploration;
    private Point eye, leg;
    private Point? departure;
    private int guidedLegs;
    private Vector2? destination;
    private ulong legUntil;
    private int cursor, legs, failures, scans, spent, opened, received, peak, backtracks;
    private bool sawRope, returning, retracing, found, mining, opening, changed, triedAlternateReturn;
    private string reason = "", lastFailure = "";
    private Point? target;
    private int farthest, consecutiveFailures;
    private readonly Point? historical = request.Ore == null ? null :
        FacilityMemory.Current.Exploration.NearestOre(request.Ore.TileType, home.ToTileCoordinates(), request.Radius);
    private Point Feet => Actor.Bottom.ToTileCoordinates();
    private static int Distance(Point a, Point b) => Math.Max(Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));
    private bool Inside(Point p) => Distance(p, home.ToTileCoordinates()) <= request.Radius;
    internal override string Kind => "explore";
    internal override string TimeoutReason => "探索总时限已到，未确认返程";
    internal override string Activity => $"{request.Purpose} · " +
        (returning ? $"返回起点（{reason}）" : mining ? opening ? "有限开路" : "采矿" :
            retracing ? "回溯岔路" : destination != null ? "探索前进" : "观察边界") +
        $" · {legs}/{maxLegs} 段，发现 {discoveries.Count}，余 {Math.Max(0, (long)Deadline - (long)Main.GameUpdateCount) / 60} 秒" +
        (request.Take > 0 ? $"，入包 {received}，采矿额度余 {request.Take - spent}" : "") +
        (request.Open > 0 ? $"，开路余 {request.Open - opened}" : "");

    internal override object Evidence(WorldWorkResult result) => new
    {
        request.Purpose, request.Radius, request.Seconds, request.Take, request.Open, legs, failures, scans, peak, farthest, guidedLegs,
        spent, opened, received, found, returning, reason, lastFailure, backtracks, pathNodes = trail.Count,
        observations = discoveries.Values.ToArray(), receipts = receipts.ToArray()
    };

    internal override WorldWorkResult ConfirmOutcome(WorldWorkResult result) => result with
    {
        Committed = result.Committed == null ? null : changed,
        Description = result.Description + $"。已观察 {scans} 轮，采矿实收 {received}，开路已分配 {opened}" +
            (discoveries.Count == 0 ? "" : "。发现 " + string.Join("、", discoveries.Values.Take(5))) +
            (lastFailure == "" ? "" : $"。最近受阻：{lastFailure}")
    };

    internal override void ResetRoute()
    {
        route.Clear();
        departure = null;
        cursor = 0;
        legUntil = 0;
    }

    private void Turn(DemoPlayerSystem demo, string why)
    {
        SetReturn(why);
        demo.Stop();
    }

    // Safety owns the inputs until the quiet window expires. Only mark the
    // order for return here; do not stop a potion, defense or newer movement.
    internal void RequestSafetyReturn(string why)
    {
        if (!returning) SetReturn(why);
    }

    private void SetReturn(string why)
    {
        returning = true;
        reason = why;
        destination = null;
        ResetRoute();
    }

    internal Vector2? RetreatAnchor
    {
        get
        {
            if (!returning) return null;
            for (int i = trail.Count - 1; i >= 0; i--)
                if (Vector2.DistanceSquared(Actor.Bottom, trail[i]) >= 24 * 24) return trail[i];
            return null;
        }
    }

    internal bool AbortMining => mining && (returning || Retreat() != null);

    private string? Retreat()
    {
        // Reserve more time for a long winding trail even when close to the origin.
        if (trail.Count > 1 && Main.GameUpdateCount + (ulong)(trail.Count - 1) * 90 >= Deadline)
            return "预留沿路回程时间";
        if (Actor.wet && Actor.breathMax > 0 && Actor.breath * 2 < Actor.breathMax) return "水下余气不足";
        if (Main.GameUpdateCount >= turnAt) return "保留返程时间";
        if (legs >= maxLegs) return "搜索预算用尽";
        if (Distance(Feet, home.ToTileCoordinates()) >= request.Radius - 1) return "到达范围边界";
        if (destination is Vector2 going)
        {
            // A previously dry corridor may have flooded during a pause or while walking.
            Point next = new(Feet.X + Math.Sign(going.X - Actor.Bottom.X), Feet.Y - 1);
            for (int y = next.Y - 1; y <= next.Y + 1; y++)
            {
                if (!WorldGen.InWorld(next.X, y, 3)) return "接近世界边缘";
                Tile live = Main.tile[next.X, y];
                if (live.LiquidAmount > 0 && live.LiquidType is LiquidID.Lava or LiquidID.Shimmer ||
                    live.HasTile && live.TileType is TileID.Spikes or TileID.WoodenSpikes or TileID.Traps)
                {
                    Map.Note(new(next.X, y), live.LiquidAmount > 0 && live.LiquidType == LiquidID.Lava ? Lava : Hazard);
                    return "前路出现危险地形";
                }
            }
        }
        if (Actor.statLife * 3 <= Actor.statLifeMax2) return "生命不足";
        if (Actor.statLife * 2 < Actor.statLifeMax2 &&
            !Actor.inventory.Take(50).Any(i => i.healLife > 0 && WorldChest.Available(i))) return "缺少治疗物资";
        if (Actor.HeldItem.mana > 0 && Actor.statMana < Actor.HeldItem.mana) return "当前武器魔力不足";
        if ((mining || request.Take > spent || request.Open > opened) && WoodCollection.PickaxeSlot(Actor) < 0) return "缺少可用镐";
        if (request.Take > 0 && !Actor.inventory.Take(50).Any(i => i.IsAir ||
            i.type == request.Ore!.ItemType && i.stack < i.maxStack && WorldChest.Available(i))) return "背包已满";
        return null;
    }

    internal override WorldWorkResult? AdvanceWork(DemoPlayerSystem demo, Func<bool> authorized)
    {
        if (!authorized() || Expired) return new("cancelled", "authorization_lost", "探索授权已失效");
        farthest = Math.Max(farthest, Distance(Feet, home.ToTileCoordinates()));
        if (mining) return null;
        if (Actor.itemAnimation > 0 || Actor.itemTime > 0 || demo.AttackInputActive) return null;
        if (!returning && Retreat() is string why) Turn(demo, why);
        if (returning || retracing)
        {
            if (destination == null)
            {
                while (trail.Count > 1)
                {
                    if (Near(trail[^1])) { trail.RemoveAt(trail.Count - 1); continue; }
                    Point nodeTile = trail[^1].ToTileCoordinates();
                    if (Distance(nodeTile, Feet) <= Sight + 2 && !TerrainRoute.Standable(Actor, trail[^1]))
                    {
                        Map.Invalidate(nodeTile, empty: true);
                        failedReturnNodes.Add(nodeTile);
                        trail.RemoveAt(trail.Count - 1);
                        continue;
                    }
                    break;
                }
                if (returning && Near(home))
                {
                    bool met = request.Take > 0 ? received >= request.Take :
                        request.Purpose is "探索" or "调查" ? scans > 0 : found;
                    return new(met ? "succeeded" : "failed", met ? "explored" : "target_missing",
                        $"{reason}，已返回起点" + (met ? "" : "，未达到目标"));
                }
                destination = trail[^1];
            }
            return Travel(demo);
        }
        if (destination != null) return Travel(demo);
        if (!LocalTerrain.Grounded(Actor)) return null;
        if (cursor == 0 || eye != Actor.Center.ToTileCoordinates())
        {
            eye = Actor.Center.ToTileCoordinates();
            target = null;
            sawRope = false;
            cursor = 0;
            stands.Clear(); ores.Clear(); cover.Clear(); hazards.Clear();
        }
        int end = Math.Min(cursor + Slice, Samples);
        peak = Math.Max(peak, end - cursor);
        for (; cursor < end; cursor++)
        {
            Point p = new(eye.X + cursor % Width - Sight, eye.Y + cursor / Width - Height);
            if (Inside(p) && WorldGen.InWorld(p.X, p.Y, 4) && WorldConstruction.Visible(Actor, Actor.position, p))
                Observe(p);
        }
        if (cursor < Samples) return null;
        scans++;
        cursor = 0;
        foreach (var npc in Main.ActiveNPCs)
        {
            if (!npc.townNPC) continue;
            Point p = npc.Center.ToTileCoordinates();
            if (Math.Abs(p.X - eye.X) <= Sight && Math.Abs(p.Y - eye.Y) <= Height && Inside(p) &&
                WorldGen.InWorld(p.X, p.Y, 4) && Collision.CanHit(Actor.position, Actor.width, Actor.height,
                    npc.position, npc.width, npc.height))
                Map.SeeResident(npc);
        }
        Map.Note(Feet, Waypoint);
        if (hazards.Any(p => Distance(p, Feet) <= 3)) Turn(demo, "附近有危险地形");
        else if (request.Take > 0 && spent >= request.Take) Turn(demo, "采矿额度已分配");
        else if (found && request.Take == 0) Turn(demo, "已标记目标");
        else if (request.Take > 0 && TryGather(ores, false)) return null;
        else if (Choose(demo.CurrentMotion(Actor)) is Point next)
        {
            attempts.Add(next);
            Map.Note(next, Frontier);
            leg = next;
            destination = next.ToWorldCoordinates(8, 0);
            legs++;
        }
        else if (opened < request.Open && TryGather(cover, true)) return null;
        else if (trail.Count > 1) { retracing = true; backtracks++; }
        else Turn(demo, "没有新的安全边界");
        return null;
    }

    private bool Near(Vector2 point) => Math.Abs(Actor.Bottom.X - point.X) <= GroundNavigation.Tolerance &&
        Math.Abs(Actor.Bottom.Y - point.Y) <= 10 && LocalTerrain.Grounded(Actor);

    private bool DeepWaterHazard(Point p)
    {
        if (Actor.accFlipper || Actor.gills || Actor.merman || Actor.accDivingHelm || Actor.ignoreWater) return false;
        if (!WorldGen.InWorld(p.X, p.Y, 4)) return false;
        int depth = 0;
        for (int dy = 0; dy <= 3 && p.Y + dy < Main.maxTilesY - 3; dy++)
        {
            Tile t = Main.tile[p.X, p.Y + dy];
            if (t.LiquidAmount >= 128 && t.LiquidType == LiquidID.Water &&
                (!t.HasTile || !Main.tileSolid[t.TileType] || t.IsActuated))
                depth++;
            else if (depth > 0) break;
        }
        return depth >= 3;
    }

    private bool TrySelectMemoryReturnHop(out Vector2 hop)
    {
        hop = default;
        Point homeTile = home.ToTileCoordinates();
        var steps = Map.StepsToTarget(homeTile, homeTile, request.Radius, 2, 2);
        if (steps.Count == 0) return false;
        int bestSteps = int.MaxValue;
        Point? best = null;
        foreach (var (node, dist) in steps)
        {
            if (node == Feet || failedReturnNodes.Contains(node) || Distance(node, Feet) is < 3 or > Sight + 4) continue;
            if (Map.Hint(node)?.Feature is Blocked or Hazard or Lava) continue;
            Vector2 world = node.ToWorldCoordinates(8, 0);
            if (!TerrainRoute.Standable(Actor, world) || DeepWaterHazard(new(node.X, node.Y - 1))) continue;
            if (dist < bestSteps) { bestSteps = dist; best = node; }
        }
        if (best is not Point chosen) return false;
        hop = chosen.ToWorldCoordinates(8, 0);
        return true;
    }

    private WorldWorkResult? Travel(DemoPlayerSystem demo)
    {
        Vector2 goal = destination!.Value;
        bool back = returning || retracing;
        if (legUntil == 0)
        {
            int distTiles = Distance(Feet, goal.ToTileCoordinates());
            ulong budget = back && (distTiles > 14 || trail.Count > 1)
                ? (ulong)Math.Clamp(distTiles * 20, 240, 480)
                : 240UL;
            legUntil = Main.GameUpdateCount + budget;
            if (LocalTerrain.Grounded(Actor)) departure = Feet;
        }
        Point ahead = new(Feet.X + Math.Sign(goal.X - Actor.Bottom.X), Feet.Y - 1);
        bool floodedAhead = !back && !Actor.wet && Math.Abs(goal.X - Actor.Bottom.X) > 12f &&
            request.Purpose != "水域" && DeepWaterHazard(ahead);
        if (floodedAhead)
        {
            Map.Note(ahead, Water);
            Map.Note(goal.ToTileCoordinates(), Blocked);
            lastFailure = "前路出现深水阻路";
        }
        else if (!Near(goal) && Main.GameUpdateCount < legUntil &&
            (back || TerrainRoute.Standable(Actor, goal)) &&
            route.Advance(demo, Actor, goal, GroundNavigation.Tolerance, 10, findDetour: true) == RouteProgress.Moving)
            return null;
        demo.Stop();
        bool reached = !floodedAhead && Near(goal);
        if (reached && departure is Point start) Map.RememberLeg(start, Feet);
        if (!reached)
        {
            failures++;
            if (!floodedAhead) lastFailure = route.LastFailure ?? "未能抵达站位";
            Point goalTile = goal.ToTileCoordinates();
            if (!TerrainRoute.Standable(Actor, goal)) Map.Invalidate(goalTile, empty: true);
            else Map.Note(goalTile, Blocked);
        }
        destination = null;
        ResetRoute();
        if (back)
        {
            if (!reached)
            {
                failedReturnNodes.Add(goal.ToTileCoordinates());
                if (trail.Count > 1)
                {
                    trail.RemoveAt(trail.Count - 1);
                    Turn(demo, "改试较早的路标");
                }
                else if (!triedAlternateReturn && TrySelectMemoryReturnHop(out Vector2 alt))
                {
                    triedAlternateReturn = true;
                    trail.Add(alt);
                    Turn(demo, "改走记忆中的备用路线");
                }
                else return new("failed", "return_blocked", "已知返程路线不可用，未确认安全返回");
            }
            else retracing = false;
        }
        else if (reached)
        {
            consecutiveFailures = 0;
            visited.Add(Feet);
            trail.Add(Actor.Bottom);
            Map.Note(leg, Waypoint);
        }
        else if (++consecutiveFailures >= 2)
        {
            // Recover from a bad approach at the last confirmed stand, not at a speculative target.
            consecutiveFailures = 0;
            if (trail.Count > 1 || !Near(home)) { retracing = true; backtracks++; }
            else Turn(demo, "连续受阻");
        }
        return null;
    }

    private void Observe(Point p)
    {
        Tile tile = Main.tile[p.X, p.Y];
        int type = tile.TileType;
        void Mark(ExplorationMemory.Kind feature, int id = 0)
        {
            Map.Note(p, feature, id);
            if (discoveries.Count < 32 || feature == Ore && request.Ore?.TileType == id)
            {
                if (discoveries.Count == 32 && !discoveries.ContainsKey(p)) discoveries.Remove(discoveries.Keys.First());
                discoveries[p] = ExplorationMemory.Label(Map.Hint(p)!);
            }
        }
        if (tile.LiquidAmount > 0)
        {
            if (tile.LiquidType == LiquidID.Water)
            {
                Mark(Water);
                if (request.Purpose == "水域") found = true;
            }
            else { hazards.Add(p); Mark(tile.LiquidType == LiquidID.Lava ? Lava : Hazard); }
            return;
        }
        if (!tile.HasTile || tile.IsActuated)
        {
            Map.Invalidate(p, empty: true);
            if (p.Y >= Feet.Y + 4 && Math.Abs(p.X - Feet.X) <= 3)
            {
                Mark(Shaft);
                if (request.Purpose == "洞穴") found = true;
            }
            return;
        }
        sawRope |= WorldGen.IsRope(p.X, p.Y);
        if (type is TileID.Spikes or TileID.WoodenSpikes or TileID.Traps or TileID.Hellstone)
        {
            Mark(Hazard); hazards.Add(p); return;
        }
        if (TileID.Sets.Ore[type])
        {
            Mark(Ore, type);
            if (type == request.Ore?.TileType)
            {
                found = true;
                if (!dug.Contains(p)) { target = p; ores.Add(p); }
            }
        }
        else if (type is TileID.ClosedDoor or TileID.OpenDoor) Mark(Building, type);
        else if (WorldConstruction.IsChest(type))
        {
            var top = TileObjectData.TopLeft(p.X, p.Y);
            if (WorldChest.Read(new(top.X, top.Y)) is { } box)
            {
                FacilityMemory.Current.Observe(box);
                Mark(ExplorationMemory.Kind.Chest, type);
            }
        }
        else if (Main.tileFrameImportant[type] && FacilityMemory.Station(type))
        {
            var top = TileObjectData.TopLeft(p.X, p.Y);
            FacilityMemory.Current.ObserveStation(new(top.X, top.Y));
            Mark(Station, type);
        }
        else Map.Invalidate(p);
        if (type == TileID.Dirt && p.Y < Feet.Y && p.Y >= Feet.Y - 3 && Math.Abs(p.X - Feet.X) is >= 2 and <= 3)
            cover.Add(p);
        if (!Main.tileSolid[type] || !SurfaceMining.OpenFace(Main.tile[p.X, p.Y - 1]) ||
            !TerrainRoute.Standable(Actor, p.ToWorldCoordinates(8, 0))) return;
        stands.Add(p);
        if (p.Y >= Feet.Y + 2 && Map.Hint(p)?.Feature is null or Passage or Frontier)
        {
            Mark(Entrance);
            if (request.Purpose == "洞穴") found = true;
        }
    }

    private Point? Choose(NativeMotion? motion)
    {
        int best = int.MinValue;
        Point? choice = null;
        Point? direction = target;
        if (direction == null && historical is Point known && Map.Hint(known) is { Feature: Ore } vein && vein.Type == request.Ore?.TileType &&
            !dug.Contains(known)) direction = known;
        var steps = target == null && direction is Point ore
            ? Map.StepsTo(ore, home.ToTileCoordinates(), request.Radius) : null;
        bool guided = false;
        // Screen the return climb too. Rope, hook and flight feasibility belongs to the route graph.
        float lift = motion is { CanPredictJump: true } sample
            ? sample.PeakRise(sample.MaximumPress) + sample.ExtraRise(Actor) : 48;
        bool assisted = NativeMotion.HasInfiniteFlight(Actor) || NativeMotion.PropulsionTicks(Actor) > 0 ||
            NativeGrapple.Range(Actor) > 0 || sawRope || Actor.pulley || Actor.wet;
        Point heading = Feet - (trail.Count > 1 ? trail[^2].ToTileCoordinates() : Feet);
        // Deduplicate by 2x2 tile cells and stratify across level/upper/lower bands so flat floors
        // in large caverns cannot crowd out upper ledges, lower cave chambers or rope/shaft entries.
        var byCell = new Dictionary<(int, int), Point>();
        foreach (Point s in stands)
        {
            var key = (s.X >> 1, s.Y >> 1);
            if (!byCell.TryGetValue(key, out Point existing) || Distance(s, Feet) > Distance(existing, Feet))
                byCell[key] = s;
        }
        var level = byCell.Values.Where(p => Math.Abs(p.Y - Feet.Y) <= 2).OrderByDescending(p => Distance(p, Feet)).Take(24);
        var upper = byCell.Values.Where(p => p.Y < Feet.Y - 2).OrderBy(p => Math.Abs(p.Y - Feet.Y)).Take(12);
        var lower = byCell.Values.Where(p => p.Y > Feet.Y + 2).OrderBy(p => Math.Abs(p.Y - Feet.Y)).Take(12);
        foreach (var p in level.Concat(upper).Concat(lower))
        {
            int distance = Distance(p, Feet), descent = p.Y - Feet.Y;
            if (distance < 3 || !assisted && Math.Abs(descent) * 16 > lift || !Inside(p) ||
                request.Take > 0 && ores.Contains(p) ||
                request.Purpose != "水域" && DeepWaterHazard(new(p.X, p.Y - 1)) ||
                attempts.Any(a => Distance(a, p) < 3) || visited.Any(t => Distance(t, p) < 3) ||
                hazards.Any(h => Distance(p, h) <= 2)) continue;
            var hint = Map.Hint(p);
            int novelty = hint?.Feature switch { Waypoint => -20, Blocked => -32 * hint.Failures, _ => 8 };
            int score = novelty + 2 * distance - Math.Abs(descent) * 2 + (request.Purpose == "探索" ? 0 : descent * 4);
            int ahead = Math.Sign(p.X - Feet.X);
            if (Map.Hint(new(p.X + ahead * 3, p.Y)) == null) score += 8;
            if (ahead != 0 && heading.X != 0 && ahead != Math.Sign(heading.X)) score -= 12;
            if (direction is Point resource) score -= 5 * Distance(resource, p);
            bool closer = steps != null && steps.TryGetValue(Feet, out int here) &&
                steps.TryGetValue(p, out int there) && there < here && hint?.Feature != Blocked;
            if (closer) score += 48;
            if (hazards.Any(h => Distance(h, p) <= 4)) score -= 18;
            if (score > best) { best = score; choice = p; guided = closer; }
        }
        if (guided) guidedLegs++;
        foreach (var p in stands)
            if (Map.Hint(p) == null) Map.Note(p, Passage);
        return choice;
    }

    private bool TryGather(List<Point> candidates, bool clear)
    {
        foreach (Point p in candidates.Where(p => !dug.Contains(p)).OrderBy(p => Distance(p, Feet)).Take(12))
        {
            if (!Inside(p) || !NativeMining.CanReachSurfaceTile(Actor, p.X, p.Y)) continue;
            if (!clear && (!Main.tile[p.X, p.Y].HasTile || Main.tile[p.X, p.Y].TileType != request.Ore!.TileType)) continue;
            var area = clear ? new SurfaceMining(Feet, TileID.Dirt, ItemID.DirtBlock, "泥土", 1) :
                request.Ore! with { Center = Feet, Quantity = 1 };
            area = area with { Observed = p, OpeningOnly = clear };
            if (!area.Allows(p.X, p.Y)) continue;
            dug.Add(p);
            mining = true;
            opening = clear;
            if (clear) opened++; else spent++;
            gather(area, Math.Min(turnAt, Main.GameUpdateCount + 600));
            return true;
        }
        return false;
    }

    internal void RecordHarvest(WoodCollection.Result result)
    {
        receipts.Add(result);
        mining = false;
        cursor = 0;
        changed |= result.committed;
        if (!opening) received += result.acquired;
        if (result.status != "succeeded") lastFailure = result.reason;
        target = null;
    }
}
