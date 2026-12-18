using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Terraria;

namespace TerrariaPlayerAgent.Common;

internal enum RouteProgress { Moving, Arrived, Blocked }

// Plans short paths over standing positions; native player input executes each step.
internal sealed class TerrainRoute
{
    private const int MaxJumpSpan = 64, MaxJumpDescent = 48;
    private enum Motion { Walk, Jump, Drop }
    private readonly record struct Step(Vector2 Feet, Motion Motion);
    private Step? running;
    private Vector2 plannedGoal;
    private Vector2 blockedAt, blockedGoal;
    private ulong retryAfter;
    private ulong started;
    private ulong? waitingForGround;
    private ulong? waitingForRelease;
    private long inputSequence;
    private bool airborne;
    private bool retriedLanding;

    internal bool InProgress => running != null;
    internal bool Dropping => running is { Motion: Motion.Drop };
    internal bool OwnsInput(DemoPlayerSystem demo) => running != null && inputSequence == demo.InputSequence;
    internal string? LastFailure { get; private set; }

    internal void Clear()
    {
        running = null;
        airborne = false;
        retriedLanding = false;
        waitingForGround = null;
        waitingForRelease = null;
        retryAfter = 0;
        LastFailure = null;
    }

    internal RouteProgress Advance(DemoPlayerSystem demo, Player actor, Vector2 goal, float horizontal = 10, float vertical = 16,
        bool findDetour = false)
    {
        Vector2 feet = actor.Bottom;
        ulong now = Main.GameUpdateCount;
        if (running != null && inputSequence != demo.InputSequence)
        {
            Clear();
            demo.RecordRoute("interrupted", null, goal, feet, "input_replaced");
            if (demo.MovementInputActive || demo.AttackInputActive) return RouteProgress.Moving;
        }
        if (LocalTerrain.UnsupportedGroundMovement(actor) is { } unsupported)
        {
            if (running != null) demo.Stop();
            Clear();
            return RecordBlocked(demo, feet, goal, unsupported, "unsupported");
        }

        bool grounded = LocalTerrain.Grounded(actor);
        if (running is { } step)
        {
            airborne |= !grounded;
            if (step.Motion != Motion.Walk && (airborne && !grounded || !airborne && now - started < 12) &&
                now - started < 75) return RouteProgress.Moving;
            if (step.Motion == Motion.Walk && demo.NavigationActive)
            {
                if (Vector2.DistanceSquared(goal, plannedGoal) < 32 * 32)
                    return RouteProgress.Moving;
                demo.Stop();
            }
            if (demo.NavigationFailed || step.Motion != Motion.Walk &&
                (!airborne || !grounded || Math.Abs(actor.Bottom.Y - step.Feet.Y) > 16 || Math.Abs(actor.Bottom.X - step.Feet.X) > 20))
            {
                string failure = demo.NavigationFailed ? demo.MovementBlockedReason :
                    now - started >= 75 ? "air_step_time_limit" : !airborne ? "no_takeoff" : "landing_missed";
                // A missed platform can still leave the actor on a useful approach. Retry once from that landing.
                bool canReplan = failure == "landing_missed" && !retriedLanding && grounded && Standable(actor, feet);
                Clear();
                demo.Stop();
                if (!canReplan) return RecordBlocked(demo, feet, goal, failure);
                retriedLanding = true;
            }
            else Clear();
        }

        if (!grounded)
        {
            if (!waitingForGround.HasValue)
            {
                waitingForGround = now;
                demo.RecordRoute("waiting_for_ground", null, goal, feet);
            }
            return now - waitingForGround.Value >= 75
                ? RecordBlocked(demo, feet, goal, "waiting_for_ground_time_limit") : RouteProgress.Moving;
        }
        waitingForGround = null;
        if (Math.Abs(feet.X - goal.X) <= horizontal && Math.Abs(feet.Y - goal.Y) <= vertical)
        {
            demo.RecordRoute("arrived", null, goal, feet);
            return RouteProgress.Arrived;
        }
        if (now < retryAfter && Vector2.DistanceSquared(feet, blockedAt) < 8 * 8 &&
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
        else if (Math.Abs(offsetX) > horizontal && stepX == offsetX && CanWalkDown(actor, feet, goal))
            next = new(goal, Motion.Walk);
        else if (TryApproachPlatformEdge(actor, feet, goal, out Vector2 takeoff))
            next = new(takeoff, Motion.Walk);
        else if (findDetour || Math.Abs(feet.Y - goal.Y) > vertical || LocalTerrain.Blocked(actor, Math.Sign(goal.X - feet.X)))
        {
            long searchStarted = demo.BeginRouteSearch();
            next = Search(actor, goal);
            demo.EndRouteSearch(searchStarted);
        }

        if (next == null && !findDetour && Math.Abs(feet.X - goal.X) > horizontal)
        {
            if (!LocalTerrain.Blocked(actor, Math.Sign(stepX)) || LocalTerrain.CanJumpObstacle(actor, Math.Sign(stepX)))
                next = new(feet + new Vector2(stepX, 0), Motion.Walk);
        }
        if (next is not { } result) return RecordBlocked(demo, feet, goal, "no_local_path");
        if (result.Motion == Motion.Jump && !actor.releaseJump)
        {
            waitingForRelease ??= now;
            return now - waitingForRelease.Value >= 12
                ? RecordBlocked(demo, feet, goal, "jump_release_time_limit") : RouteProgress.Moving;
        }
        waitingForRelease = null;
        if (result.Motion == Motion.Drop) demo.Drop(12);
        else
        {
            if (Math.Abs(result.Feet.X - feet.X) <= 4) demo.Stop();
            else if (!demo.MoveTo(result.Feet.X - actor.width / 2f, 105, out _,
                Math.Clamp(horizontal, 2, GroundNavigation.Tolerance)))
                return RecordBlocked(demo, feet, goal, "invalid_step_target");
            if (result.Motion == Motion.Jump && !StartJump(demo, actor, feet, result.Feet))
            {
                demo.Stop();
                return RecordBlocked(demo, feet, goal, "ground_jump_unavailable");
            }
        }
        started = now;
        plannedGoal = goal;
        running = result;
        inputSequence = demo.InputSequence;
        retryAfter = 0;
        LastFailure = null;
        demo.RecordRoute("moving", result.Motion.ToString(), goal, result.Feet);
        return RouteProgress.Moving;
    }

    private static bool StartJump(DemoPlayerSystem demo, Player actor, Vector2 from, Vector2 to) =>
        Math.Abs(from.X - to.X) <= 4 && to.Y < from.Y && IsPlatform(actor, to)
            ? demo.TryPlatformJump(from.Y - to.Y) : demo.TryGroundJump(18);

    private RouteProgress RecordBlocked(DemoPlayerSystem demo, Vector2 feet, Vector2 goal, string reason, string status = "blocked")
    {
        LastFailure = reason;
        blockedAt = feet;
        blockedGoal = goal;
        retryAfter = Main.GameUpdateCount + 9;
        demo.RecordRoute(status, null, goal, feet, reason);
        return RouteProgress.Blocked;
    }

    private static bool ClearBody(Player actor, Vector2 feet) =>
        !Collision.SolidCollision(feet - new Vector2(actor.width / 2f - 1, actor.height), actor.width - 2, actor.height - 1);

    internal static bool Standable(Player actor, Vector2 feet) =>
        WorldGen.InWorld((int)(feet.X / 16), (int)(feet.Y / 16), 3) && ClearBody(actor, feet) &&
        LocalTerrain.HasSupport(feet, actor.width - 2);

    internal static bool CanWalkStraight(Player actor, Vector2 from, float distance)
    {
        int samples = (int)Math.Ceiling(Math.Abs(distance) / 8);
        for (int i = 1; i <= samples; i++)
            if (!Standable(actor, from + new Vector2(distance * i / samples, 0))) return false;
        return true;
    }

    private static bool CanWalkDown(Player actor, Vector2 from, Vector2 to)
    {
        const int maxDescent = 3 * 16;
        float descent = to.Y - from.Y;
        if (descent is <= 0 or > maxDescent || !Standable(actor, to)) return false;

        // Trace a supported corridor in the walking direction. A missing floor must be
        // reachable by falling in place before the next horizontal sample.
        int samples = (int)MathF.Ceiling(Math.Abs(to.X - from.X) / 8);
        float floorY = from.Y;
        for (int i = 1; i <= samples; i++)
        {
            float x = MathHelper.Lerp(from.X, to.X, i / (float)samples);
            while (true)
            {
                Vector2 feet = new(x, floorY);
                if (!ClearBody(actor, feet)) return false;
                if (LocalTerrain.HasSupport(feet, actor.width - 2)) break;
                if (floorY >= to.Y) return false;
                floorY = Math.Min(floorY + 2, to.Y);
            }
        }
        return to.Y - floorY < 2;
    }

    private static bool IsPlatform(Player actor, Vector2 feet)
    {
        if (!Standable(actor, feet)) return false;
        Tile tile = Main.tile[(int)(feet.X / 16), (int)((feet.Y + 2) / 16)];
        return tile.HasTile && !tile.IsActuated && Main.tileSolidTop[tile.TileType];
    }

    private static bool TryApproachPlatformEdge(Player actor, Vector2 from, Vector2 to, out Vector2 takeoff)
    {
        takeoff = from;
        float offsetX = to.X - from.X;
        int direction = Math.Sign(offsetX);
        if (direction == 0 || to.Y - from.Y is <= 0 or > MaxJumpDescent ||
            Math.Abs(offsetX) <= MaxJumpSpan && actor.velocity.X * direction >= -0.15f ||
            !IsPlatform(actor, from) || !IsPlatform(actor, to)) return false;

        // Spend the direction change on the high platform. Stop at the centre
        // of its last usable tile, so normal braking has space before the edge.
        int column = (int)(from.X / 16) + direction;
        for (int i = 0; i < MaxJumpSpan / 16; i++, column += direction)
        {
            Vector2 next = new(column * 16 + 8, from.Y);
            if (!IsPlatform(actor, next) || !CanWalkStraight(actor, takeoff, next.X - takeoff.X)) break;
            takeoff = next;
        }
        return Math.Abs(takeoff.X - from.X) > GroundNavigation.Tolerance;
    }

    private static bool CanJumpUpThroughPlatform(Player actor, Vector2 from, Vector2 to)
    {
        float rise = from.Y - to.Y;
        if (actor.wet || rise is <= 0 or > LocalTerrain.DryPlatformRise || !IsPlatform(actor, to)) return false;
        // A one-way platform only supports landing. A straight jump needs headroom
        // along the column and clearance at the landing, not another tile above the apex.
        return !Collision.SolidCollision(to - new Vector2(actor.width / 2f - 1, actor.height),
            actor.width - 2, actor.height + (int)rise - 1);
    }

    private static bool CanJump(Player actor, Vector2 from, Vector2 to)
    {
        float rise = from.Y - to.Y;
        if (rise is < -MaxJumpDescent or > 80 || Math.Abs(from.X - to.X) > MaxJumpSpan) return false;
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
        const int dropRows = LocalTerrain.DryPlatformDescent / 8;
        queue.Enqueue((Point.Zero, null));
        Step? best = null;
        float Score(Vector2 feet) => Math.Abs(feet.X - goal.X) + Math.Abs(feet.Y - goal.Y) * 1.5f;
        float bestScore = Score(origin) - 1;
        while (queue.TryDequeue(out var entry) && visited.Count < 160)
        {
            Vector2 from = origin + new Vector2(entry.Cell.X * 16, entry.Cell.Y * 8);
            for (int dx = -4; dx <= 4; dx++)
            for (int dy = -10; dy <= (dx == 0 ? dropRows : 8); dy++)
            {
                if (dx == 0 && dy == 0) continue;
                var cell = new Point(entry.Cell.X + dx, entry.Cell.Y + dy);
                if (Math.Abs(cell.X) > 8 || cell.Y is < -12 or > dropRows || visited.Contains(cell)) continue;
                Vector2 to = origin + new Vector2(cell.X * 16, cell.Y * 8);
                if (!landing.TryGetValue(cell, out bool stands))
                    landing[cell] = stands = Standable(actor, to);
                if (!stands) continue;
                bool drop = dx == 0 && dy > 0 && LocalTerrain.CanDropBetween(actor, from, to);
                float crossingY = Math.Min(from.Y, to.Y);
                bool walk = Math.Abs(dx) == 1 && dy is >= -1 and <= 2 &&
                    ClearBody(actor, new(from.X, crossingY)) &&
                    ClearBody(actor, new((from.X + to.X) / 2, crossingY)) && ClearBody(actor, new(to.X, crossingY));
                if (!walk && !drop)
                {
                    if (dx == 0 && (dy >= 0 || !IsPlatform(actor, to)) || !CanJump(actor, from, to)) continue;
                    if (dy == 0 && Math.Abs(dx) > 1 && Standable(actor, from + new Vector2(Math.Sign(dx) * 16, 0))) continue;
                }
                var first = entry.First ?? new Step(to, walk ? Motion.Walk : drop ? Motion.Drop : Motion.Jump);
                visited.Add(cell);
                queue.Enqueue((cell, first));
                float score = Score(to);
                if (score < bestScore)
                {
                    bestScore = score;
                    best = first;
                    if (score <= 12) return best;
                }
                if (visited.Count >= 160) return best;
            }
        }
        return best;
    }
}
