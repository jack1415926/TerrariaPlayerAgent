using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Terraria;

namespace TerrariaPlayerAgent.Common;

internal enum RouteProgress { Moving, Arrived, Blocked }

// Plans short paths over standing positions; native player input executes each step.
internal sealed partial class TerrainRoute
{
    private const int MaxSearchNodes = 160, MaxJumpChecks = 400, SearchColumns = 8, SearchUpRows = 24, SearchDownRows = 24;
    private const int WalkStride = 96, NoVerticalProgressTicks = 75;
    private const int UnmeasuredJumpSpan = 64, UnmeasuredJumpRise = 96;
    private enum Motion { Walk, Jump, Drop, Fall, Rope, ExtraJump, Grapple, Swim, Flight }
    private readonly record struct Step(Vector2 Feet, Motion Motion, int Press = 0, Point Anchor = default, bool BrakeFall = false);
    private Step? running;
    private Vector2 plannedGoal;
    private Vector2 blockedAt, blockedGoal;
    private (Vector2 Origin, Vector2 Goal, Vector2 Cursor, long Sequence)? descentProbe;
    private ulong retryAfter;
    private ulong started;
    private ulong? waitingForGround;
    private ulong? waitingForRelease;
    private long inputSequence;
    private bool airborne;
    private bool hasHorizontalNavigation;
    private bool retriedLanding;
    private float furthestY, takeoffY;
    private ulong lastVerticalProgress;
    private readonly Queue<Step> remaining = new();
    private Vector2 searchGoal;
    private Vector2 progressGoal;
    private float bestRemaining = float.PositiveInfinity;
    private int stepsWithoutProgress;

    internal bool InProgress => running != null || descentProbe.HasValue;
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
        descentProbe = null;
        retryAfter = 0;
        LastFailure = null;
        remaining.Clear();
        stepsWithoutProgress = 0;
        bestRemaining = float.PositiveInfinity;
    }

    internal RouteProgress Advance(DemoPlayerSystem demo, Player actor, Vector2 goal, float horizontal = 10, float vertical = 16,
        bool findDetour = false, bool allowFallDamage = false)
    {
        Vector2 feet = actor.Bottom;
        ulong now = Main.GameUpdateCount;
        if (running != null && inputSequence != demo.InputSequence)
        {
            Clear();
            demo.RecordRoute("interrupted", null, goal, feet, "input_replaced");
            if (demo.MovementInputActive || demo.AttackInputActive) return RouteProgress.Moving;
        }
        if (running is { } special && IsSpecial(special.Motion))
            return AdvanceMode(demo, actor, goal, special, horizontal, vertical);
        if (running == null)
        {
            TrackProgress(feet, goal, completedStep: false);
            if (stepsWithoutProgress >= 12) return RecordBlocked(demo, feet, goal, "route_no_progress");
        }
        if (LocalTerrain.UnsupportedGroundMovement(actor) is { } unsupported)
        {
            if (unsupported == "liquid_movement" && TrySwim(actor, goal, out Step swim))
                return StartMode(demo, actor, goal, swim);

            if (running != null) demo.Stop();
            Clear();
            return RecordBlocked(demo, feet, goal, unsupported, "unsupported");
        }

        bool grounded = LocalTerrain.Grounded(actor);
        NativeMotion? motion = demo.CurrentMotion(actor);
        if (running == null && (actor.pulley || !grounded) && TryRope(actor, goal, out Step attached))
            return StartMode(demo, actor, goal, attached);
        if (running == null && !grounded && TrySwim(actor, goal, out Step waterEntry))
            return StartMode(demo, actor, goal, waterEntry);
        bool replanningWalk = false;
        if (running is { } step)
        {
            airborne |= !grounded;
            bool navigationFailed = hasHorizontalNavigation && demo.NavigationFailed;
            if (step.Motion != Motion.Walk)
            {
                if (step.Motion == Motion.Drop && feet.Y > takeoffY) demo.ReleaseDrop();
                if (step.BrakeFall && airborne && !grounded) BrakeBeforeLanding(demo, actor, step.Feet);
                if (feet.Y > furthestY + 1)
                {
                    furthestY = feet.Y;
                    lastVerticalProgress = now;
                    if (step.Motion == Motion.Fall && demo.NavigationActive)
                        demo.ExtendMoveTo(step.Feet.X - actor.width / 2f, 105);
                }
                bool preparing = step.Motion == Motion.Fall ? demo.NavigationActive : now - started < 16;
                if ((!airborne && preparing || airborne && !grounded &&
                    now - lastVerticalProgress < NoVerticalProgressTicks) && !navigationFailed)
                    return RouteProgress.Moving;
            }
            if (step.Motion == Motion.Walk && demo.NavigationActive)
            {
                if (Vector2.DistanceSquared(goal, plannedGoal) < 32 * 32)
                    return RouteProgress.Moving;
                demo.Stop();
                remaining.Clear();
            }
            if (navigationFailed || step.Motion != Motion.Walk &&
                (!airborne || !grounded || Math.Abs(feet.Y - step.Feet.Y) > 16 || Math.Abs(feet.X - step.Feet.X) > 20))
            {
                string failure = navigationFailed ? demo.MovementBlockedReason :
                    !grounded ? "air_step_no_progress" : !airborne ? "no_takeoff" : "landing_missed";
                bool canReplan = !retriedLanding && grounded && Standable(actor, feet) &&
                    (failure is "landing_missed" or "route_walk_stalled");
                Clear();
                demo.Stop();
                if (!canReplan) return RecordBlocked(demo, feet, goal, failure);
                retriedLanding = true;
                replanningWalk = failure == "route_walk_stalled";
            }
            else
            {
                if (step.Motion != Motion.Walk) demo.Stop();
                TrackProgress(feet, goal, completedStep: true);
                running = null;
                airborne = false;
                retriedLanding = false;
            }
        }

        if (!grounded)
        {
            if (!waitingForGround.HasValue)
                demo.RecordRoute("waiting_for_ground", null, goal, feet);
            if (!waitingForGround.HasValue || feet.Y > furthestY + 1)
            {
                waitingForGround = now;
                furthestY = feet.Y;
            }
            return now - waitingForGround.Value >= NoVerticalProgressTicks
                ? RecordBlocked(demo, feet, goal, "waiting_for_ground_no_progress") : RouteProgress.Moving;
        }
        waitingForGround = null;
        if (Math.Abs(feet.X - goal.X) <= horizontal && Math.Abs(feet.Y - goal.Y) <= vertical)
        {
            Clear();
            demo.RecordRoute("arrived", null, goal, feet);
            return RouteProgress.Arrived;
        }
        if (now < retryAfter && Vector2.DistanceSquared(feet, blockedAt) < 8 * 8 &&
            Vector2.DistanceSquared(goal, blockedGoal) < 16 * 16) return RouteProgress.Blocked;

        TrackProgress(feet, goal, completedStep: false);
        if (stepsWithoutProgress >= 12)
        {
            remaining.Clear();
            return RecordBlocked(demo, feet, goal, "route_no_progress");
        }
        Step? next = null;
        bool risk = false, budget = false;
        Vector2? riskyLanding = null;
        float offsetX = goal.X - feet.X;
        float stepX = Math.Clamp(offsetX, -WalkStride, WalkStride);
        if (remaining.TryPeek(out Step cached) && Vector2.DistanceSquared(goal, searchGoal) < 16 * 16 &&
            CanReuse(actor, motion, feet, cached))
            next = cached;
        else
            remaining.Clear();

        if (next == null && Math.Abs(offsetX) <= 12 && goal.Y - feet.Y > vertical)
        {
            Vector2 below = descentProbe is { } scan && feet == scan.Origin && goal == scan.Goal &&
                scan.Sequence == demo.InputSequence ? scan.Cursor : feet;
            var status = LocalTerrain.ScanLandingBelow(actor, feet, goal.Y + vertical, throughPlatform: true,
                ref below, probes: 192);
            if (status == LocalTerrain.FallScan.Pending)
            {
                if (!descentProbe.HasValue && demo.MovementInputActive) demo.Stop();
                descentProbe = (feet, goal, below, demo.InputSequence);
                demo.RecordRoute("planning", null, goal, feet, "vertical_search_pending");
                return RouteProgress.Moving;
            }
            if (status == LocalTerrain.FallScan.Landed)
            {
                risk = !LocalTerrain.AllowsDryFall(actor, feet, below);
                if (risk) riskyLanding = below;
                else next = new(below, Motion.Drop);
            }
        }
        descentProbe = null;
        if (next == null && Math.Abs(offsetX) <= 10 && goal.Y < feet.Y &&
            CanJumpUpThroughPlatform(actor, motion, feet, new Vector2(feet.X, goal.Y), out int press))
            next = new(new Vector2(feet.X, goal.Y), Motion.Jump, press);
        if (next == null && !replanningWalk && Math.Abs(feet.Y - goal.Y) <= vertical &&
            Math.Abs(offsetX) > horizontal && CanWalkStraight(actor, feet, stepX))
            next = new(feet + new Vector2(stepX, 0), Motion.Walk);
        if (next == null && !replanningWalk && Math.Abs(offsetX) > horizontal && stepX == offsetX &&
            CanWalkDown(actor, feet, goal))
            next = new(goal, goal.Y - feet.Y > 48 ? Motion.Fall : Motion.Walk);
        if (next == null && !replanningWalk && TryApproachPlatformEdge(actor, feet, goal, out Vector2 takeoff))
            next = new(takeoff, Motion.Walk);
        // Try a direct alternate mode before using a search prefix to get closer.
        if (next == null && TrySpecial(actor, motion, goal, out Step mode))
            next = mode;
        if (next == null && (findDetour || replanningWalk || Math.Abs(feet.Y - goal.Y) > vertical ||
            LocalTerrain.Blocked(actor, Math.Sign(offsetX))))
        {
            long searchStarted = demo.BeginRouteSearch();
            Search(actor, motion, goal, replanningWalk, out budget);
            demo.EndRouteSearch(searchStarted);
            if (remaining.TryPeek(out Step first)) next = first;
        }

        if (next == null && riskyLanding is Vector2 risky)
        {
            if (NativeMotion.AvailableExtraJumps(actor) > 0) next = new(risky, Motion.Drop, BrakeFall: true);
            else if (allowFallDamage) next = new(risky, Motion.Drop);
        }
        if (next == null && allowFallDamage && Math.Abs(offsetX) > horizontal && stepX == offsetX &&
            CanWalkDown(actor, feet, goal, allowFallDamage: true))
            next = new(goal, Motion.Fall);

        // A short raw walk can still let the engine handle a step or a door.
        // Keep it on supported ground and let the route own any jump.
        if (next == null && !risk && !findDetour && !replanningWalk && Math.Abs(offsetX) > horizontal &&
            Math.Abs(feet.Y - goal.Y) <= vertical &&
            Standable(actor, feet + new Vector2(Math.Sign(stepX) * 8, 0)))
            next = new(feet + new Vector2(stepX, 0), Motion.Walk);
        if (next is not { } result)
            return RecordBlocked(demo, feet, goal, risk ? "fall_damage_risk" :
                budget ? "local_search_budget" : "no_local_path");
        if (IsSpecial(result.Motion)) return StartMode(demo, actor, goal, result);
        if ((result.Motion == Motion.Drop || result.Motion == Motion.Jump && Math.Abs(result.Feet.X - feet.X) <= 4) &&
            Math.Abs(actor.velocity.X) > 0.15f)
            result = new(feet, Motion.Walk);
        if (result.Motion == Motion.Jump && !actor.releaseJump)
        {
            waitingForRelease ??= now;
            return now - waitingForRelease.Value >= 12
                ? RecordBlocked(demo, feet, goal, "jump_release_time_limit") : RouteProgress.Moving;
        }
        waitingForRelease = null;
        hasHorizontalNavigation = result.Motion != Motion.Drop &&
            (result.Motion != Motion.Jump || Math.Abs(result.Feet.X - feet.X) > 4);
        if (result.Motion == Motion.Drop) demo.Drop(12);
        else
        {
            if (!hasHorizontalNavigation) demo.Stop();
            else if (!demo.MoveTo(result.Feet.X - actor.width / 2f, 105, out _,
                Math.Clamp(horizontal, 2, GroundNavigation.Tolerance), recoverObstacles: false))
                return RecordBlocked(demo, feet, goal, "invalid_step_target");
            if (result.Motion == Motion.Jump && !demo.TryGroundJump(result.Press))
            {
                demo.Stop();
                return RecordBlocked(demo, feet, goal, "ground_jump_unavailable");
            }
        }
        if (remaining.TryPeek(out Step planned) && planned == result) remaining.Dequeue();
        fallBrakeIssued = false;
        started = lastVerticalProgress = now;
        furthestY = takeoffY = feet.Y;
        plannedGoal = goal;
        running = result;
        inputSequence = demo.InputSequence;
        retryAfter = 0;
        LastFailure = null;
        demo.RecordRoute("moving", result.Motion.ToString(), goal, result.Feet);
        return RouteProgress.Moving;
    }

    private void TrackProgress(Vector2 feet, Vector2 goal, bool completedStep)
    {
        float distance = Math.Abs(goal.X - feet.X) + 1.5f * Math.Abs(goal.Y - feet.Y);
        if (Vector2.DistanceSquared(goal, progressGoal) >= 32 * 32)
        {
            progressGoal = goal;
            bestRemaining = float.PositiveInfinity;
        }
        if (distance < bestRemaining - 4)
        {
            bestRemaining = distance;
            stepsWithoutProgress = 0;
        }
        else if (completedStep) stepsWithoutProgress++;
    }

    internal string DescribeFailure(string fallback) => LastFailure switch
    {
        "fall_damage_risk" => "预计下落可能造成伤害",
        "local_search_budget" => "本次局部搜索未找到可继续的路线",
        "route_no_progress" => "连续路线步骤没有缩短到目标的距离",
        "landing_missed" => "连续未落到计划站位",
        "motion_no_progress" => "当前运动方式未能继续接近目标",
        "rope_contact_lost" => "已失去与计划绳索的接触",
        "grapple_shot_missing" => "抓钩未发射或未能抓附",
        "grapple_target_changed" or "grapple_contact_lost" or "grapple_unexpected_anchor" => "抓钩目标或抓附状态已失效",
        "grapple_landing_missed" => "抓钩路线未到达落脚点",
        _ => fallback
    };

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

    private static bool CanWalkDown(Player actor, Vector2 from, Vector2 to, bool allowFallDamage = false)
    {
        float descent = to.Y - from.Y;
        if (descent <= 0 || !Standable(actor, to) || !allowFallDamage && !LocalTerrain.AllowsDryFall(actor, from, to)) return false;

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
                if (descent > 48)
                {
                    if (!LocalTerrain.TryLandingBelow(actor, feet, to.Y + 1, throughPlatform: false, out Vector2 landing))
                        return false;
                    floorY = landing.Y;
                }
                else floorY = Math.Min(floorY + 2, to.Y);
            }
        }
        return to.Y - floorY < 2;
    }

    private static bool TryApproachPlatformEdge(Player actor, Vector2 from, Vector2 to, out Vector2 takeoff)
    {
        takeoff = from;
        float offsetX = to.X - from.X;
        int direction = Math.Sign(offsetX);
        if (direction == 0 || to.Y <= from.Y ||
            Math.Abs(offsetX) <= UnmeasuredJumpSpan && actor.velocity.X * direction >= -0.15f ||
            !LocalTerrain.IsPlatform(actor, from) || !LocalTerrain.IsPlatform(actor, to)) return false;

        // Spend the direction change on the high platform. Stop at the centre
        // of its last usable tile, so normal braking has space before the edge.
        int column = (int)(from.X / 16) + direction;
        for (int i = 0; i < UnmeasuredJumpSpan / 16; i++, column += direction)
        {
            Vector2 next = new(column * 16 + 8, from.Y);
            if (!LocalTerrain.IsPlatform(actor, next) || !CanWalkStraight(actor, takeoff, next.X - takeoff.X)) break;
            takeoff = next;
        }
        return Math.Abs(takeoff.X - from.X) > GroundNavigation.Tolerance;
    }

    private static bool CanJumpUpThroughPlatform(Player actor, NativeMotion? motion, Vector2 from, Vector2 to, out int press)
    {
        float rise = from.Y - to.Y;
        press = motion is { CanPredictJump: true } sample ? sample.PressForRise(rise) : 18;
        if (rise <= 0 || !LocalTerrain.IsPlatform(actor, to) ||
            (motion is { CanPredictJump: true } actual ? !actual.JumpFits(rise, press) : rise > UnmeasuredJumpRise))
            return false;
        return !Collision.SolidCollision(to - new Vector2(actor.width / 2f - 1, actor.height),
            actor.width - 2, actor.height + (int)rise - 1);
    }

    private static bool CanJump(Player actor, NativeMotion? motion, Vector2 from, Vector2 to, out int press)
    {
        float rise = from.Y - to.Y;
        float dx = to.X - from.X;
        if (dx == 0) return CanJumpUpThroughPlatform(actor, motion, from, to, out press);
        press = 18;
        float peakRise = UnmeasuredJumpRise;
        if (motion is { CanPredictJump: true } sample)
        {
            int maxPress = sample.MaximumPress;
            if (!sample.JumpFits(Math.Max(0, rise), maxPress)) return false;
            press = maxPress;
            if (sample.MaxRunSpeed > 0 && sample.Acceleration > 0)
            {
                float velocity = from == actor.Bottom ? actor.velocity.X * Math.Sign(dx) : 0;
                float Reach(int ticks) => sample.ForwardDistance(velocity, sample.LandingTicks(rise, ticks)) + 8;
                if (Reach(maxPress) < Math.Abs(dx)) return false;
                // Shorten an upward jump only if it still has time to clear
                // the obstacle and travel sideways before it comes back down.
                if (rise > 0)
                {
                    int shorter = sample.PressForRise(rise + 12);
                    if (Reach(shorter) >= Math.Abs(dx) + 8) press = shorter;
                }
            }
            peakRise = sample.PeakRise(press);
        }
        else if (rise > UnmeasuredJumpRise || Math.Abs(dx) > UnmeasuredJumpSpan) return false;
        if (!LocalTerrain.AllowsDryFall(actor, new Vector2(from.X, from.Y - peakRise), to)) return false;

        // The envelope is a reachability filter. This corridor approximates
        // obstacle clearance, with native contact used to validate the landing.
        float apex = Math.Min(from.Y, to.Y) - 16;
        return ClearSweep(actor, from, new(from.X, apex)) &&
            ClearSweep(actor, new(from.X, apex), new(to.X, apex)) && ClearSweep(actor, new(to.X, apex), to);
    }

    private static bool ClearSweep(Player actor, Vector2 from, Vector2 to)
    {
        int samples = Math.Max(1, (int)Math.Ceiling(Vector2.Distance(from, to) / 8));
        for (int i = 0; i <= samples; i++)
            if (!ClearBody(actor, Vector2.Lerp(from, to, i / (float)samples))) return false;
        return true;
    }

    private static bool CanReuse(Player actor, NativeMotion? motion, Vector2 from, Step step) =>
        Standable(actor, step.Feet) && step.Motion switch
        {
            Motion.Walk => Math.Abs(from.Y - step.Feet.Y) <= 2 && CanWalkStraight(actor, from, step.Feet.X - from.X) ||
                CanWalkDown(actor, from, step.Feet),
            Motion.Jump => CanJump(actor, motion, from, step.Feet, out int press) && press == step.Press,
            Motion.Drop => Math.Abs(from.X - step.Feet.X) <= 4 &&
                LocalTerrain.TryLandingBelow(actor, from, step.Feet.Y + 2, throughPlatform: true, out Vector2 landing) &&
                Math.Abs(landing.Y - step.Feet.Y) <= 2 && LocalTerrain.AllowsDryFall(actor, from, landing),
            _ => false
        };

    private void Search(Player actor, NativeMotion? motion, Vector2 goal, bool skipFirstWalk, out bool budget)
    {
        Vector2 origin = actor.Bottom;
        var queue = new Queue<Point>();
        var reached = new Dictionary<Point, (Point Parent, Step Step)> { [Point.Zero] = default };
        var landing = new Dictionary<Point, bool>();
        queue.Enqueue(Point.Zero);
        Point best = Point.Zero;
        float Score(Vector2 feet) => Math.Abs(feet.X - goal.X) + Math.Abs(feet.Y - goal.Y) * 1.5f;
        float bestScore = Score(origin) - 1;
        searchGoal = goal;
        budget = Math.Abs(goal.X - origin.X) > SearchColumns * 16 ||
            goal.Y < origin.Y - SearchUpRows * 8 || goal.Y > origin.Y + SearchDownRows * 8;
        int jumpChecks = 0;
        int span = motion is { CanPredictJump: true } ? SearchColumns : UnmeasuredJumpSpan / 16;
        while (queue.TryDequeue(out Point at))
        {
            Vector2 from = at == Point.Zero ? origin : reached[at].Step.Feet;
            if (goal.Y > from.Y && LocalTerrain.TryLandingBelow(actor, from,
                Math.Min(goal.Y + 8, origin.Y + SearchDownRows * 8), throughPlatform: true, out Vector2 below) &&
                below.Y > from.Y + 2 && LocalTerrain.AllowsDryFall(actor, from, below))
            {
                var cell = new Point(at.X, (int)MathF.Round((below.Y - origin.Y) / 8));
                if (!reached.ContainsKey(cell))
                {
                    if (Enqueue(cell, at, new(below, Motion.Drop))) goto BuildPath;
                    if (reached.Count >= MaxSearchNodes)
                    {
                        budget = true;
                        goto BuildPath;
                    }
                }
            }
            for (int dx = -span; dx <= span; dx++)
            for (int dy = -SearchUpRows; dy <= SearchDownRows; dy++)
            {
                if (dx == 0 && dy >= 0) continue;
                var cell = new Point(at.X + dx, at.Y + dy);
                if (Math.Abs(cell.X) > SearchColumns || cell.Y is < -SearchUpRows or > SearchDownRows ||
                    reached.ContainsKey(cell)) continue;
                Vector2 to = origin + new Vector2(cell.X * 16, cell.Y * 8);
                if (!landing.TryGetValue(cell, out bool stands))
                    landing[cell] = stands = Standable(actor, to) &&
                        LocalTerrain.GroundContact(actor, to - new Vector2(actor.width / 2f, actor.height));
                if (!stands) continue;
                float crossingY = Math.Min(from.Y, to.Y);
                bool walk = Math.Abs(dx) == 1 && dy is >= -1 and <= 2 &&
                    ClearBody(actor, new(from.X, crossingY)) &&
                    ClearBody(actor, new((from.X + to.X) / 2, crossingY)) && ClearBody(actor, new(to.X, crossingY));
                int press = 0;
                if (walk && at == Point.Zero && skipFirstWalk) continue;
                if (!walk)
                {
                    if (dy == 0 && Math.Abs(dx) > 1 && Standable(actor, from + new Vector2(Math.Sign(dx) * 16, 0))) continue;
                    if (++jumpChecks > MaxJumpChecks)
                    {
                        budget = true;
                        goto BuildPath;
                    }
                    if (!CanJump(actor, motion, from, to, out press)) continue;
                }
                if (Enqueue(cell, at, new(to, walk ? Motion.Walk : Motion.Jump, press))) goto BuildPath;
                if (reached.Count >= MaxSearchNodes)
                {
                    budget = true;
                    goto BuildPath;
                }
            }
        }

        BuildPath:
        if (best == Point.Zero) return;
        var ordered = new Stack<Step>();
        while (best != Point.Zero)
        {
            var entry = reached[best];
            ordered.Push(entry.Step);
            best = entry.Parent;
        }
        foreach (Step step in ordered) remaining.Enqueue(step);

        bool Enqueue(Point cell, Point at, Step step)
        {
            reached.Add(cell, (at, step));
            queue.Enqueue(cell);
            float score = Score(step.Feet);
            if (score >= bestScore) return false;
            best = cell;
            bestScore = score;
            return score <= 12;
        }
    }
}
