using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Terraria;

namespace TerrariaPlayerAgent.Common;

internal enum RouteProgress { Moving, Arrived, Blocked }

// Plans short paths over standing positions; native player input executes each step.
internal sealed class TerrainRoute
{
    private enum Motion { Walk, Jump, Drop }
    private readonly record struct Step(Vector2 Feet, Motion Motion);
    private Step? running;
    private Vector2 plannedGoal;
    private Vector2 blockedAt, blockedGoal;
    private ulong retryAfter;
    private ulong started;
    private bool airborne;

    internal bool InProgress => running != null;

    internal void Clear()
    {
        running = null;
        airborne = false;
        retryAfter = 0;
    }

    internal RouteProgress Advance(DemoPlayerSystem demo, Player actor, Vector2 goal, float horizontal = 10, float vertical = 16,
        bool findDetour = false)
    {
        bool grounded = LocalTerrain.Grounded(actor);
        if (running is { } step)
        {
            airborne |= !grounded;
            if (step.Motion != Motion.Walk && (airborne && !grounded || !airborne && Main.GameUpdateCount - started < 12) &&
                Main.GameUpdateCount - started < 75) return RouteProgress.Moving;
            if (step.Motion == Motion.Walk && demo.NavigationActive)
            {
                if (Vector2.DistanceSquared(goal, plannedGoal) < 32 * 32)
                    return RouteProgress.Moving;
                demo.Stop();
            }
            if (demo.NavigationFailed || step.Motion != Motion.Walk &&
                (!airborne || !grounded || Math.Abs(actor.Bottom.Y - step.Feet.Y) > 16 || Math.Abs(actor.Bottom.X - step.Feet.X) > 20))
            {
                Clear();
                demo.Stop();
                return RecordBlocked(actor.Bottom, goal);
            }
            Clear();
        }

        Vector2 feet = actor.Bottom;
        if (Math.Abs(feet.X - goal.X) <= horizontal && Math.Abs(feet.Y - goal.Y) <= vertical)
            return RouteProgress.Arrived;
        if (!grounded) return RouteProgress.Moving;
        if (Main.GameUpdateCount < retryAfter && Vector2.DistanceSquared(feet, blockedAt) < 8 * 8 &&
            Vector2.DistanceSquared(goal, blockedGoal) < 16 * 16) return RouteProgress.Blocked;

        Step? next = null;
        float offsetX = goal.X - feet.X;
        float stepX = Math.Clamp(offsetX, -96f, 96f);
        if (LocalTerrain.CanDropThroughPlatform(actor, goal)) next = new(new Vector2(feet.X, goal.Y), Motion.Drop);
        else if (Math.Abs(feet.X - goal.X) <= 10 && goal.Y < feet.Y &&
            CanJumpUpThroughPlatform(actor, feet, new Vector2(feet.X, goal.Y)))
            next = new(new Vector2(feet.X, goal.Y), Motion.Jump);
        else if (Math.Abs(feet.Y - goal.Y) <= vertical && Math.Abs(offsetX) > horizontal &&
            CanWalkStraight(actor, feet, stepX))
            next = new(feet + new Vector2(stepX, 0), Motion.Walk);
        else if (findDetour || Math.Abs(feet.Y - goal.Y) > vertical || LocalTerrain.Blocked(actor, Math.Sign(goal.X - feet.X)))
            next = Search(actor, goal);

        if (next == null && !findDetour && Math.Abs(feet.X - goal.X) > horizontal)
        {
            if (!LocalTerrain.Blocked(actor, Math.Sign(stepX)) || LocalTerrain.CanJumpObstacle(actor, Math.Sign(stepX)))
                next = new(feet + new Vector2(stepX, 0), Motion.Walk);
        }
        if (next is not { } result) return RecordBlocked(feet, goal);
        if (result.Motion == Motion.Jump && !actor.releaseJump) return RouteProgress.Moving;
        started = Main.GameUpdateCount;
        plannedGoal = goal;
        running = result;
        retryAfter = 0;
        if (result.Motion == Motion.Drop) demo.Drop(12);
        else
        {
            if (Math.Abs(result.Feet.X - feet.X) <= 4) demo.Stop();
            else if (!demo.MoveTo(result.Feet.X - actor.width / 2f, 105, out _))
            {
                Clear();
                return RouteProgress.Blocked;
            }
            if (result.Motion == Motion.Jump && !demo.TryGroundJump(18))
            {
                Clear();
                demo.Stop();
            }
        }
        return RouteProgress.Moving;
    }

    private RouteProgress RecordBlocked(Vector2 feet, Vector2 goal)
    {
        blockedAt = feet;
        blockedGoal = goal;
        retryAfter = Main.GameUpdateCount + 9;
        return RouteProgress.Blocked;
    }

    private static bool ClearBody(Player actor, Vector2 feet) =>
        !Collision.SolidCollision(feet - new Vector2(actor.width / 2f - 1, actor.height), actor.width - 2, actor.height - 1);

    internal static bool Standable(Player actor, Vector2 feet) =>
        WorldGen.InWorld((int)(feet.X / 16), (int)(feet.Y / 16), 3) && ClearBody(actor, feet) &&
        Collision.SolidCollision(feet - new Vector2(actor.width / 2f - 1, 0), actor.width - 2, 2, true);

    private static bool CanWalkStraight(Player actor, Vector2 from, float distance)
    {
        int samples = (int)Math.Ceiling(Math.Abs(distance) / 8);
        for (int i = 1; i <= samples; i++)
            if (!Standable(actor, from + new Vector2(distance * i / samples, 0))) return false;
        return true;
    }

    private static bool IsPlatform(Player actor, Vector2 feet)
    {
        if (!Standable(actor, feet)) return false;
        Tile tile = Main.tile[(int)(feet.X / 16), (int)((feet.Y + 2) / 16)];
        return tile.HasTile && !tile.IsActuated && Main.tileSolidTop[tile.TileType];
    }

    private static bool CanJumpUpThroughPlatform(Player actor, Vector2 from, Vector2 to)
    {
        float rise = from.Y - to.Y;
        if (actor.wet || rise is <= 0 or > LocalTerrain.DryPlatformHeight || !IsPlatform(actor, to)) return false;
        // A one-way platform only supports landing. A straight jump needs headroom
        // along the column and clearance at the landing, not another tile above the apex.
        return !Collision.SolidCollision(to - new Vector2(actor.width / 2f - 1, actor.height),
            actor.width - 2, actor.height + (int)rise - 1);
    }

    private static bool CanJump(Player actor, Vector2 from, Vector2 to)
    {
        float rise = from.Y - to.Y;
        if (rise is < -48 or > 80 || Math.Abs(from.X - to.X) > 64) return false;
        float apex = Math.Min(from.Y, to.Y) - 16;
        // Sample clearance on takeoff, across the gap, and above the landing.
        for (int i = 0; i <= 4; i++)
        {
            float t = i / 4f;
            if (!ClearBody(actor, new(from.X, MathHelper.Lerp(from.Y, apex, t))) ||
                !ClearBody(actor, new(MathHelper.Lerp(from.X, to.X, t), apex)) ||
                !ClearBody(actor, new(to.X, MathHelper.Lerp(apex, to.Y, t)))) return false;
        }
        return true;
    }

    private static Step? Search(Player actor, Vector2 goal)
    {
        Vector2 origin = actor.Bottom;
        var queue = new Queue<(Point Cell, Step? First)>();
        var visited = new HashSet<Point> { Point.Zero };
        var landing = new Dictionary<Point, bool>();
        queue.Enqueue((Point.Zero, null));
        Step? best = null;
        float Score(Vector2 feet) => Math.Abs(feet.X - goal.X) + Math.Abs(feet.Y - goal.Y) * 1.5f;
        float bestScore = Score(origin) - 1;
        while (queue.TryDequeue(out var entry) && visited.Count < 160)
        {
            Vector2 from = origin + new Vector2(entry.Cell.X * 16, entry.Cell.Y * 8);
            for (int dx = -4; dx <= 4; dx++)
            for (int dy = -10; dy <= 8; dy++)
            {
                if (dx == 0 && dy == 0) continue;
                var cell = new Point(entry.Cell.X + dx, entry.Cell.Y + dy);
                if (Math.Abs(cell.X) > 8 || Math.Abs(cell.Y) > 12 || visited.Contains(cell)) continue;
                Vector2 to = origin + new Vector2(cell.X * 16, cell.Y * 8);
                if (!landing.TryGetValue(cell, out bool stands))
                    landing[cell] = stands = Standable(actor, to);
                if (!stands) continue;
                bool drop = dx == 0 && dy > 0 && LocalTerrain.CanDropBetween(actor, from, to);
                bool walk = Math.Abs(dx) == 1 && dy is >= 0 and <= 2 &&
                    ClearBody(actor, new(to.X, from.Y)) && ClearBody(actor, Vector2.Lerp(from, to, 0.5f));
                if (!walk && !drop)
                {
                    if (dx == 0 && (dy >= 0 || !IsPlatform(actor, to)) || !CanJump(actor, from, to)) continue;
                    if (dy == 0 && Math.Abs(dx) > 1 && Standable(actor, from + new Vector2(Math.Sign(dx) * 16, 0))) continue;
                }
                var first = entry.First ?? new Step(to, walk ? Motion.Walk : drop ? Motion.Drop : Motion.Jump);
                visited.Add(cell);
                queue.Enqueue((cell, first));
                float score = Score(to);
                if (score >= bestScore) continue;
                bestScore = score;
                best = first;
                if (score <= 12) return best;
            }
        }
        return best;
    }
}
