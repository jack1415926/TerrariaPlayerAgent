using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Terraria;

namespace TerrariaPlayerAgent.Common;

internal enum RouteProgress { Moving, Arrived, Blocked }

// Plans local motion states and executes their edges through native player input.
internal sealed partial class TerrainRoute
{
    private const int WalkStride = 96, NoVerticalProgressTicks = 75, NoRouteProgressTicks = 900;
    private const int UnmeasuredJumpSpan = 64, UnmeasuredJumpRise = 96;
    private enum Motion { Walk, Jump, Drop, Fall, Rope, ExtraJump, Grapple, Swim, Flight, AirLaunch, AirBoost, HookAttach, HookRelease, Dash, MinecartBoard, MinecartRide, MinecartDismount, MountMove }
    private readonly record struct Step(Vector2 Feet, Motion Motion, int Press = 0, Point Anchor = default,
        bool BrakeFall = false, Contact End = Contact.Ground, bool Risky = false, float? RopeExitY = null, AirState Air = default,
        Vector2? LandingHint = null, bool StraightStride = false);
    private Step? running;
    private Vector2 plannedGoal, stepOrigin;
    private Vector2 blockedAt, blockedGoal;
    private (Vector2 Origin, Vector2 Goal, Vector2 Cursor, long Sequence)? descentProbe;
    private ulong retryAfter;
    private ulong started;
    private ulong? waitingForGround;
    private ulong? waitingForRelease;
    private long inputSequence;
    private bool airborne;
    private bool hasHorizontalNavigation;
    private int landingReplans;
    private float furthestY, takeoffY;
    private ulong lastVerticalProgress;
    private readonly Queue<Step> remaining = new();
    private Vector2 searchGoal;
    private SearchContext? search;
    private (Step Step, Vector2 Origin, Vector2 Cursor, long Sequence)? dropValidation;
    private string? planStatus;
    private readonly Dictionary<Point, int> completedBoundaries = new();
    private readonly Queue<Point> boundaryTrail = new();
    private readonly HashSet<Point> visitedCells = new();
    private readonly Queue<Point> progressTrail = new();
    private Vector2? partialEnd;
    private ulong? lastProgressUpdate;
    private int updatesWithoutProgress;
    private int repeatedSegments;
    private Player? routeActor;
    private int generation;
    private long stopRevision;
    private Step? failedStep;
    private bool yieldingInput;
    internal bool PreserveCombat { get; set; }
    internal (int Nodes, int Expansions, int Work) LastSearch { get; private set; }

    private void ReleaseMovement(DemoPlayerSystem demo)
    {
        if (PreserveCombat) demo.StopMovement();
        else demo.Stop();
    }

    internal bool Planning => search != null || descentProbe.HasValue || dropValidation.HasValue;
    internal bool InProgress => running != null || remaining.Count > 0 || Planning || partialEnd.HasValue || landingReplans > 0;
    internal bool Dropping => running is { Motion: Motion.Drop };
    internal bool OwnsInput(DemoPlayerSystem demo) => running != null && inputSequence == demo.InputSequence;
    internal bool WalkingAway(DemoPlayerSystem demo, Vector2 feet, float destinationX) =>
        OwnsInput(demo) && running is { Motion: Motion.Walk } walk &&
        (walk.Feet.X - feet.X) * (destinationX - feet.X) < 0;
    internal string? LastFailure { get; private set; }

    internal void Clear()
    {
        running = null;
        airborne = false;
        landingReplans = 0;
        waitingForGround = null;
        waitingForRelease = null;
        descentProbe = null;
        retryAfter = 0;
        LastFailure = null;
        DiscardPlan();
        completedBoundaries.Clear();
        boundaryTrail.Clear();
        visitedCells.Clear();
        progressTrail.Clear();
        lastProgressUpdate = null;
        updatesWithoutProgress = 0;
        repeatedSegments = 0;
        LastSearch = default;
        failedStep = null;
        yieldingInput = false;
    }

    internal RouteProgress Advance(DemoPlayerSystem demo, Player actor, Vector2 goal, float horizontal = 10, float vertical = 16,
        bool findDetour = false, bool allowFallDamage = false)
    {
        Vector2 feet = actor.Bottom;
        ulong now = Main.GameUpdateCount;
        if (actor.dead || !ReferenceEquals(actor, demo.Actor))
        {
            Clear();
            return RecordBlocked(demo, feet, goal, "route_actor_unavailable");
        }
        if (!ReferenceEquals(routeActor, actor) || generation != demo.ActorGeneration || stopRevision != demo.StopRevision)
        {
            Clear();
            routeActor = actor;
            generation = demo.ActorGeneration;
            stopRevision = demo.StopRevision;
        }
        if ((running != null || remaining.Count > 0 || partialEnd.HasValue || waitingForRelease.HasValue) &&
            inputSequence != demo.InputSequence ||
            search != null && !search.OwnsEpoch(demo) || descentProbe is { } scanEpoch && scanEpoch.Sequence != demo.InputSequence ||
            dropValidation is { } validationEpoch && validationEpoch.Sequence != demo.InputSequence)
        {
            running = null;
            waitingForRelease = waitingForGround = null;
            DiscardPlan();
            yieldingInput = true;
            demo.RecordRoute("interrupted", null, goal, feet, "input_replaced");
        }
        if (!PreserveCombat && (demo.AttackInputActive || actor.itemAnimation > 0) || yieldingInput && demo.MovementInputActive)
            return RouteProgress.Moving;
        yieldingInput = false;
        if (now >= retryAfter) LastFailure = null;
        if (lastProgressUpdate != now)
        {
            if (lastProgressUpdate == null || OwnsInput(demo) && ObserveRouteProgress(feet))
                updatesWithoutProgress = 0;
            else updatesWithoutProgress++;
            if (lastProgressUpdate == null) ObserveRouteProgress(feet);
            lastProgressUpdate = now;
        }
        if (updatesWithoutProgress >= NoRouteProgressTicks)
        {
            if (OwnsInput(demo)) ReleaseMovement(demo);
            Clear();
            return RecordBlocked(demo, feet, goal, "route_no_progress");
        }
        if (running is { } special && IsSpecial(special.Motion))
            return AdvanceMode(demo, actor, goal, special, horizontal, vertical);

        bool ridingCart = NativeMinecart.IsRidingCart(actor);
        bool navigableMount = actor.mount.Active && (ridingCart || SurvivalEquipment.IsNavigableMount(actor.mount.Type));
        string? unsupported = LocalTerrain.UnsupportedGroundMovement(actor);
        if (unsupported != null &&
            (unsupported != "liquid_movement" || LocalTerrain.PlayerLiquid(actor) != "water") &&
            (unsupported != "mounted" || !navigableMount))
        {
            if (OwnsInput(demo)) ReleaseMovement(demo);
            Clear();
            return RecordBlocked(demo, feet, goal, unsupported, "unsupported");
        }

        bool grounded = LocalTerrain.Grounded(actor);
        Contact contact = ridingCart ? Contact.Track : actor.pulley ? Contact.Rope : actor.wet ? Contact.Water :
            grounded ? Contact.Ground : Contact.Air;
        var at = new Node(feet, contact, contact == Contact.Air ? AirState.Observe(actor) : default);
        NativeMotion? motion = demo.CurrentMotion(actor);
        if (running != null && contact is Contact.Water or Contact.Rope or Contact.Track)
        {
            ReleaseMovement(demo);
            running = null;
            airborne = false;
            DiscardPlan();
        }
        if (running is { } step)
        {
            airborne |= !grounded;
            bool navigationFailed = hasHorizontalNavigation && demo.NavigationFailed;
            Vector2 landing = step.Motion == Motion.Fall ? step.LandingHint ?? step.Feet : step.Feet;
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

                // Walking down a slope can briefly lose and regain support on
                // the same tile. Keep steering only if the remaining descent
                // from that contact still leads to the planned landing.
                if (step.Motion == Motion.Fall && airborne && grounded && !navigationFailed &&
                    demo.NavigationActive && now - lastVerticalProgress < NoVerticalProgressTicks &&
                    feet.Y < step.Feet.Y - 16 && CanWalkDown(actor, feet, step.Feet, step.Risky))
                    return RouteProgress.Moving;
            }
            if (step.Motion == Motion.Walk && demo.NavigationActive)
            {
                if (Vector2.DistanceSquared(goal, plannedGoal) < 32 * 32)
                {
                    // Refresh only a direct stride, never a planned takeoff or a door approach.
                    // Require half a stride of travel before renewing the input deadline.
                    float left = step.Feet.X - feet.X;
                    float beyond = goal.X - step.Feet.X;
                    if (step.StraightStride && goal == plannedGoal && left * beyond > 0 &&
                        Math.Abs(left) <= WalkStride / 2 && contact == Contact.Ground && feet.Y == step.Feet.Y &&
                        !actor.mount.Active && !NativeDash.CanStartNow(actor) &&
                        !NativeMinecart.FindNearestTrackTile(feet).HasValue)
                    {
                        float dx = Math.Clamp(goal.X - feet.X, -WalkStride, WalkStride);
                        Vector2 end = feet + new Vector2(dx, 0);
                        if (CanWalkStraight(actor, feet, dx) && demo.ExtendMoveTo(end.X - actor.width / 2f, 105))
                        {
                            running = step with { Feet = end };
                            demo.RecordRoute("moving", step.Motion.ToString(), goal, end);
                        }
                    }
                    return RouteProgress.Moving;
                }
                ReleaseMovement(demo);
                DiscardPlan();
            }
            if (navigationFailed || step.Motion != Motion.Walk &&
                (!airborne || !grounded || Math.Abs(feet.Y - landing.Y) > 16 || Math.Abs(feet.X - landing.X) > 20))
            {
                string failure = navigationFailed ? demo.MovementBlockedReason :
                    !grounded ? "air_step_no_progress" : !airborne ? "no_takeoff" : "landing_missed";
                ReleaseMovement(demo);
                RouteProgress replanned = ReplanAfterFailure(demo, feet, goal, failure);
                if (replanned == RouteProgress.Blocked || !grounded) return replanned;
            }
            else
            {
                if (step.Motion != Motion.Walk) ReleaseMovement(demo);
                inputSequence = demo.InputSequence;
                running = null;
                airborne = false;
                landingReplans = 0;
            }
        }

        if (contact is Contact.Ground or Contact.Water && Near(feet, goal, horizontal, vertical))
        {
            DiscardPlan();
            demo.RecordRoute("arrived", null, goal, feet);
            // Direct users may keep advancing a moving target after arrival.
            Clear();
            return RouteProgress.Arrived;
        }
        if (now < retryAfter && Vector2.DistanceSquared(feet, blockedAt) < 8 * 8 &&
            Vector2.DistanceSquared(goal, blockedGoal) < 16 * 16) return RouteProgress.Blocked;

        if (contact == Contact.Air)
        {
            if (!waitingForGround.HasValue || feet.Y > furthestY + 1)
            {
                waitingForGround = now;
                furthestY = feet.Y;
            }
            if (now - waitingForGround.Value >= NoVerticalProgressTicks)
                return RecordBlocked(demo, feet, goal, "waiting_for_ground_no_progress");
        }

        if (remaining.Count == 0)
        {
            if (partialEnd.HasValue && Near(feet, partialEnd.Value, 20, 16) &&
                contact is Contact.Ground or Contact.Water or Contact.Rope)
            {
                Point region = Region(feet);
                if (completedBoundaries.TryGetValue(region, out int visits))
                {
                    completedBoundaries[region] = visits + 1;
                    repeatedSegments++;
                }
                else
                {
                    completedBoundaries.Add(region, 1);
                    boundaryTrail.Enqueue(region);
                    if (boundaryTrail.Count > 64) completedBoundaries.Remove(boundaryTrail.Dequeue());
                    repeatedSegments = 0;
                }
                if (repeatedSegments >= 4)
                {
                    DiscardPlan();
                    return RecordBlocked(demo, feet, goal, "route_repeated_region");
                }
            }
            partialEnd = null;
            planStatus = null;
        }
        if (remaining.Count != 0 && Vector2.DistanceSquared(goal, searchGoal) > 32 * 32)
            DiscardPlan();

        Step? next = null;
        if (remaining.TryPeek(out Step cached))
        {
            LocalTerrain.FallScan validation = ValidateDrop(demo, actor, at, cached);
            if (validation == LocalTerrain.FallScan.Pending)
            {
                demo.RecordRoute("planning", null, goal, feet, "drop_validation_pending", planStatus);
                return RouteProgress.Moving;
            }
            if (validation == LocalTerrain.FallScan.Landed && CanReuse(demo, actor, motion, at, cached, allowFallDamage, out Step checkedStep))
            {
                if (checkedStep != cached)
                {
                    remaining.Dequeue();
                    next = checkedStep;
                }
                else next = cached;
            }
            else DiscardPlan();
        }

        float offsetX = goal.X - feet.X;
        float stepX = Math.Clamp(offsetX, -WalkStride, WalkStride);
        bool risk = false;
        Step? unsafeDescent = null;
        // On a level shallow bottom, avoid planning the entire distant route while stationary in water.
        // Only accept a level bottom or an immediately verifiable one-tile exit.
        if (next == null && search == null && failedStep == null && contact == Contact.Water &&
            grounded && !actor.mount.Active && !actor.accFlipper && Math.Abs(offsetX) >= 2 * WalkStride &&
            Math.Abs(goal.Y - feet.Y) <= 16 && actor.breath >= actor.breathMax / 2)
        {
            Vector2 stride = new(Math.Sign(offsetX) * 8, 0);
            Vector2 end = feet;
            for (int i = 0; i < WalkStride / 8; i++)
            {
                Vector2 probe = end + stride;
                if (ProbeContact(actor, probe) != Contact.Water || !Standable(actor, probe) ||
                    LiquidAtFeet(actor, probe - Vector2.UnitY * 16) != null) break;
                end = probe;
            }
            Vector2 bank = end + stride - Vector2.UnitY * 16;
            if (Math.Abs(bank.X - feet.X) <= 64 && goal.Y <= bank.Y &&
                CanReuse(demo, actor, motion, at, new Step(bank, Motion.Swim), allowFallDamage, out Step exit))
                next = exit;
            else if (Math.Abs(end.X - feet.X) >= 48 && CanReuse(demo, actor, motion, at,
                new Step(end, Motion.Swim, End: Contact.Water), allowFallDamage, out Step wade))
                next = wade;
        }
        if (next == null && search == null && contact == Contact.Ground && !actor.mount.Active)
        {
            if (Math.Abs(offsetX) <= 12 && goal.Y - feet.Y > vertical)
            {
                bool resuming = descentProbe is { } scan && scan.Origin == feet && scan.Sequence == demo.InputSequence &&
                    Vector2.DistanceSquared(goal, scan.Goal) <= 16 * 16;
                Vector2 below = resuming ? descentProbe!.Value.Cursor : feet;
                var status = LocalTerrain.ScanLandingBelow(actor, feet, goal.Y + vertical, throughPlatform: true,
                    ref below, probes: 192);
                if (status == LocalTerrain.FallScan.Pending)
                {
                    if (!resuming && demo.MovementInputActive) ReleaseMovement(demo);
                    descentProbe = (feet, goal, below, demo.InputSequence);
                    demo.RecordRoute("planning", null, goal, feet, "vertical_search_pending", "planning");
                    return RouteProgress.Moving;
                }
                if (status == LocalTerrain.FallScan.Landed && below.Y > feet.Y + 2)
                {
                    risk = !LocalTerrain.AllowsDryFall(actor, feet, below);
                    if (!risk) next = new(below, Motion.Drop);
                    else if (NativeMotion.CanBrakeFallInAir(actor))
                        unsafeDescent = new(below, Motion.Drop, BrakeFall: true);
                    else if (allowFallDamage) unsafeDescent = new(below, Motion.Drop, Risky: true);
                }
            }
            descentProbe = null;

            if (next == null && Math.Abs(offsetX) <= 10 && goal.Y < feet.Y &&
                CanJumpUpThroughPlatform(actor, motion, feet, new Vector2(feet.X, goal.Y), out int press))
                next = new(new Vector2(feet.X, goal.Y), Motion.Jump, press);
            bool skipFirstWalk = failedStep?.Motion == Motion.Walk;
            bool compareTravelModes = Math.Abs(offsetX) > WalkStride &&
                (NativeDash.CanStartNow(actor) || NativeMinecart.FindNearestTrackTile(feet).HasValue);
            if (next == null && !skipFirstWalk && !compareTravelModes && Math.Abs(feet.Y - goal.Y) <= vertical &&
                Math.Abs(offsetX) > horizontal && CanWalkStraight(actor, feet, stepX))
                next = new(feet + new Vector2(stepX, 0), Motion.Walk, StraightStride: stepX != offsetX);
            if (next == null && !skipFirstWalk && Math.Abs(offsetX) > horizontal && stepX == offsetX &&
                goal.Y - feet.Y <= SearchHalfHeight && CanWalkDown(actor, feet, goal))
                next = new(goal, goal.Y - feet.Y > 48 ? Motion.Fall : Motion.Walk);
            if (next == null && !skipFirstWalk && TryApproachPlatformEdge(actor, feet, goal, out Vector2 takeoff))
                next = new(takeoff, Motion.Walk);
            if (next == null && !skipFirstWalk && Math.Abs(offsetX) > horizontal && stepX == offsetX &&
                TryWalkOffPlatform(actor, motion, feet, goal, Math.Clamp(horizontal, 2, GroundNavigation.Tolerance), out Vector2 landing))
                next = new(goal, Motion.Fall, LandingHint: landing);

            // Close the distance to a door on supported ground and let the native door opener try it.
            if (next == null && !risk && !findDetour && !skipFirstWalk && !compareTravelModes && Math.Abs(offsetX) > horizontal &&
                Math.Abs(feet.Y - goal.Y) <= vertical &&
                !LocalTerrain.Blocked(actor, Math.Sign(offsetX)) &&
                Standable(actor, feet + new Vector2(Math.Sign(stepX) * 8, 0)))
                next = new(feet + new Vector2(stepX, 0), Motion.Walk);
        }

        // Do not let a direct shortcut bypass the recovery search.
        if (next is { } shortcut && failedStep is { } failed && SameAttempt(shortcut, failed))
            next = null;
        if (next == null)
        {
            Capabilities live = Capabilities.Read(actor, motion);
            if (search == null || !search.Matches(at, live, goal, demo, actor, allowFallDamage))
            {
                if (demo.MovementInputActive)
                {
                    // Existing movement from another owner must finish before a new
                    // search can start issuing touch-down or attachment actions.
                    if (search != null) DiscardPlan();
                    return RouteProgress.Moving;
                }
                search = new SearchContext(at, live, goal, demo, actor, failedStep, allowFallDamage, unsafeDescent, risk);
            }
            string status = search.Continue(demo, actor, goal, horizontal, vertical, completedBoundaries, remaining);
            LastSearch = (search.LabelCount, search.Bands, search.Work);
            if (status == "planning")
            {
                demo.RecordRoute("planning", null, goal, feet, "local_search_pending", "planning");
                return RouteProgress.Moving;
            }
            search = null;
            if (status == "route_terrain_changed")
            {
                demo.RecordRoute("replanning", null, goal, feet, status);
                return RouteProgress.Moving;
            }
            searchGoal = goal;
            if (remaining.TryPeek(out Step first))
            {
                planStatus = status;
                inputSequence = demo.InputSequence;
                if (status == "partial")
                {
                    Step last = default;
                    foreach (Step queued in remaining) last = queued;
                    partialEnd = last.Feet;
                }
                LocalTerrain.FallScan validation = ValidateDrop(demo, actor, at, first);
                if (validation == LocalTerrain.FallScan.Pending)
                {
                    demo.RecordRoute("planning", null, goal, feet, "drop_validation_pending", planStatus);
                    return RouteProgress.Moving;
                }
                if (validation == LocalTerrain.FallScan.Landed &&
                    CanReuse(demo, actor, motion, at, first, allowFallDamage, out Step checkedStep))
                {
                    if (checkedStep != first) remaining.Dequeue();
                    next = checkedStep;
                }
                else return ReplanAfterFailure(demo, feet, goal, "route_terrain_changed");
            }
            else if (contact == Contact.Air) return RouteProgress.Moving;
            else return RecordBlocked(demo, feet, goal, status);
        }
        waitingForGround = null;
        return StartStep(demo, actor, goal, next.Value, horizontal, vertical);
    }

    // Jumping over a shot or dashing away can evade imminent hazards through native input.
    internal RouteProgress Evade(DemoPlayerSystem demo, Player actor, CombatRisk.Escape escape)
    {
        if (escape.DashDirection != 0)
        {
            if (OwnsInput(demo) && running is { Motion: Motion.Dash })
                return AdvanceMode(demo, actor, escape.Feet, running.Value, 12, 24);
            if (!NativeDash.CanStartNow(actor))
                return RouteProgress.Blocked;
            Clear();
            routeActor = actor;
            generation = demo.ActorGeneration;
            stopRevision = demo.StopRevision;
            return StartStep(demo, actor, escape.Feet, new(escape.Feet, Motion.Dash, Press: escape.DashDirection), 12, 24);
        }
        if (escape.Press == 0) return Advance(demo, actor, escape.Feet);
        if (OwnsInput(demo) && running is { Motion: Motion.Jump })
            return demo.MovementInputActive ? RouteProgress.Moving : RouteProgress.Arrived;
        if (actor.Bottom != escape.Feet || !actor.releaseJump || !LocalTerrain.Grounded(actor) ||
            demo.CurrentMotion(actor) is not { CanPredictJump: true } || Math.Abs(actor.velocity.X) > 0.15f)
            return RouteProgress.Blocked;
        Clear();
        routeActor = actor;
        generation = demo.ActorGeneration;
        stopRevision = demo.StopRevision;
        return StartStep(demo, actor, escape.Feet, new(escape.Feet, Motion.Jump, escape.Press), 8, 16);
    }

    private RouteProgress StartStep(DemoPlayerSystem demo, Player actor, Vector2 goal, Step result,
        float horizontal, float vertical)
    {
        var feet = actor.Bottom;
        ulong now = Main.GameUpdateCount;
        failedStep = null;
        if (IsSpecial(result.Motion))
            return StartMode(demo, actor, goal, result, horizontal, vertical);
        if ((result.Motion == Motion.Drop || result.Motion == Motion.Jump && Math.Abs(result.Feet.X - feet.X) <= 4) &&
            Math.Abs(actor.velocity.X) > 0.15f)
            result = new(feet, Motion.Walk);
        if (result.Motion == Motion.Jump && !actor.releaseJump)
        {
            inputSequence = demo.InputSequence;
            waitingForRelease ??= now;
            return now - waitingForRelease.Value >= 12
                ? RecordBlocked(demo, feet, goal, "jump_release_time_limit") : RouteProgress.Moving;
        }
        waitingForRelease = null;
        hasHorizontalNavigation = result.Motion != Motion.Drop &&
            (result.Motion != Motion.Jump || Math.Abs(result.Feet.X - feet.X) > 4);
        if (result.Motion == Motion.Drop)
        {
            if (PreserveCombat) demo.DropKeepingCombat(12);
            else demo.Drop(12);
        }
        else
        {
            if (!hasHorizontalNavigation) ReleaseMovement(demo);
            else
            {
                float stepTol = remaining.Count > 0 ? 5 : Math.Clamp(horizontal, 2, GroundNavigation.Tolerance);
                bool moved = PreserveCombat
                    ? demo.MoveToKeepingCombat(result.Feet.X - actor.width / 2f, 105, out _, stepTol, recoverObstacles: false)
                    : demo.MoveTo(result.Feet.X - actor.width / 2f, 105, out _, stepTol, recoverObstacles: false);
                if (!moved) return RecordBlocked(demo, feet, goal, "invalid_step_target");
            }
            if (result.Motion == Motion.Jump && !demo.TryGroundJump(result.Press))
            {
                ReleaseMovement(demo);
                return RecordBlocked(demo, feet, goal, "ground_jump_unavailable");
            }
        }
        if (remaining.TryPeek(out Step planned) && planned == result) remaining.Dequeue();
        fallBrakeIssued = false;
        started = lastVerticalProgress = now;
        furthestY = takeoffY = feet.Y;
        plannedGoal = goal;
        stepOrigin = feet;
        running = result;
        inputSequence = demo.InputSequence;
        retryAfter = 0;
        LastFailure = null;
        demo.RecordRoute("moving", result.Motion.ToString(), goal, result.Feet, plan: planStatus);
        return RouteProgress.Moving;
    }

    private bool ObserveRouteProgress(Vector2 feet)
    {
        // Only register displacement reached while this route owns the input.
        // Revisiting recently crossed cells or planning more nodes cannot extend the deadline.
        var cell = new Point((int)feet.X / 16, (int)feet.Y / 16);
        if (!visitedCells.Add(cell)) return false;
        progressTrail.Enqueue(cell);
        if (progressTrail.Count > 256) visitedCells.Remove(progressTrail.Dequeue());
        return true;
    }

    private void DiscardPlan()
    {
        search = null;
        remaining.Clear();
        partialEnd = null;
        descentProbe = null;
        dropValidation = null;
        planStatus = null;
    }

    private static bool SameAttempt(Step candidate, Step failed) =>
        candidate.Motion == failed.Motion && candidate.Anchor == failed.Anchor &&
        Vector2.DistanceSquared(candidate.Feet, failed.Feet) <= 16 * 16;

    private RouteProgress ReplanAfterFailure(DemoPlayerSystem demo, Vector2 feet, Vector2 goal, string reason)
    {
        // A missed landing can put the actor on a different floor. The same endpoint
        // may then require an entirely different takeoff.
        failedStep = running?.Motion == Motion.Walk || Vector2.DistanceSquared(feet, stepOrigin) <= 16 * 16
            ? running : null;
        running = null;
        airborne = false;
        DiscardPlan();
        if (++landingReplans > 1) return RecordBlocked(demo, feet, goal, reason);
        demo.RecordRoute("replanning", null, goal, feet, reason);
        return RouteProgress.Moving;
    }

    internal string DescribeFailure(string fallback) => LastFailure switch
    {
        "fall_damage_risk" => "预计下落可能造成伤害",
        "local_search_budget" => "本次局部搜索未找到可继续的路线",
        "local_search_window" => "目标超出可探索的局部范围，未找到可接续的落脚点",
        "route_no_progress" => "持续移动仍未经过新的有效位置",
        "route_repeated_region" => "路线反复回到已走过的区段",
        "motion_capability_insufficient" => "当前运动能力不足以到达已发现的站位",
        "landing_missed" => "连续未落到计划站位",
        "motion_no_progress" => "当前运动方式未能继续接近目标",
        "rope_contact_lost" => "已失去与计划绳索的接触",
        "grapple_shot_missing" => "抓钩未发射或未能抓附",
        "grapple_target_changed" or "grapple_contact_lost" or "grapple_unexpected_anchor" => "抓钩目标或抓附状态已失效",
        "grapple_landing_missed" => "抓钩路线未到达落脚点",
        "dash_unavailable" => "当前冲刺能力不可用或处于冷却",
        "dash_restricted" => "当前战斗权限禁止冲刺撞击目标或冲刺机制安全性未确认",
        "dash_obstructed" => "冲刺路径存在障碍或危险地形",
        "minecart_board_failed" => "未能成功乘坐矿车上轨",
        "minecart_derailed" => "矿车已脱离轨道",
        "minecart_blocked" => "轨道前方受阻或禁止撞击前方敌怪",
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

    // Only anticipate short obstacles on a dry, level run. A rejected prediction
    // leaves StepUp, automatic doors and the ordinary stalled-walk recovery intact.
    internal static int RunningJumpPress(Player player, int direction, float runway, NativeMotion motion)
    {
        float speed = player.velocity.X * direction;
        // Near cruise the speed oscillates around the native cap. Faster than
        // half a tile per sample, or still accelerating, use the normal route.
        if (!motion.CanPredictJump || speed is <= 0 or > 8 || speed < motion.MaxRunSpeed * .85f ||
            speed > motion.MaxRunSpeed * 1.1f || !LocalTerrain.Grounded(player)) return 0;

        Vector2 forward = new(direction, 0);
        Vector2 probe = player.position + forward * 48;
        bool wall = Collision.SolidCollision(probe, player.width, player.height - 16);
        if (wall)
        {
            // Require a solid lip above step height, not a ceiling or a door.
            int x = (int)((probe.X + (direction > 0 ? player.width - 1 : 0)) / 16);
            int y = (int)((player.Bottom.Y - 17) / 16);
            if (!WorldGen.InWorld(x, y, 3) || !WorldGen.SolidTile(x, y) ||
                Main.tile[x, y].TileType == Terraria.ID.TileID.ClosedDoor || LocalTerrain.Blocked(player, direction, 32)) return 0;
        }
        else
        {
            Vector2 edge = player.Bottom + forward * 16;
            // A single missing sample can be a narrow seam crossed by StepDown.
            if (LocalTerrain.HasSupport(edge, player.width - 2) ||
                LocalTerrain.HasSupport(edge + forward * 16, player.width - 2) ||
                LocalTerrain.HasSupport(edge + Vector2.UnitY * 16, player.width - 2)) return 0;
        }

        int press = wall ? motion.PressForRise(64) : 1;
        float peak = motion.PeakRise(press);
        if (!LocalTerrain.AllowsDryFall(player, player.Bottom - Vector2.UnitY * peak, player.Bottom)) return 0;
        float vy = 0, height = 0;
        // One short arc only. Check the body along the flight and leave room
        // for native speed variation at touchdown and braking before the goal.
        for (int tick = 1; tick <= 60; tick++)
        {
            vy = motion.JumpVelocity(vy, tick, press);
            height -= vy;
            float distance = speed * tick;
            if (distance + GroundNavigation.BrakingDistance(player, speed) > runway) return 0;
            Vector2 top = player.position + forward * distance - Vector2.UnitY * Math.Max(0, height);
            if (LiquidAtFeet(player, top + new Vector2(player.width / 2f, player.height)) != null ||
                Collision.SolidCollision(top, player.width, player.height)) return 0;
            if (height > 0) continue;
            Vector2 landing = player.Bottom + forward * distance;
            return Standable(player, landing - forward * 16) &&
                CanWalkStraight(player, landing - forward * 16, direction * 32) ? press : 0;
        }
        return 0;
    }

    internal static bool CanWalkStraight(Player actor, Vector2 from, float distance)
    {
        int samples = (int)Math.Ceiling(Math.Abs(distance) / 8);
        for (int i = 1; i <= samples; i++)
        {
            Vector2 sample = from + new Vector2(distance * i / samples, 0);
            if (!Standable(actor, sample) || LiquidAtFeet(actor, sample) != null) return false;
        }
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
                if (!ClearBody(actor, feet) || LiquidAtFeet(actor, feet) != null) return false;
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

    private static bool TryWalkOffPlatform(Player actor, NativeMotion? motion, Vector2 from, Vector2 to,
        float tolerance, out Vector2 landing)
    {
        landing = from;
        if (to.Y - from.Y is <= 0 or > 48 ||
            motion is not { CanPredictJump: true, Wet: false, Acceleration: > 0, MaxRunSpeed: > 0, Slowdown: > 0 } sample ||
            !LocalTerrain.IsPlatform(actor, from) || !LocalTerrain.IsPlatform(actor, to) ||
            !LocalTerrain.AllowsDryFall(actor, from, to)) return false;

        Vector2 bodyOffset = new(actor.width / 2f, actor.height);
        Vector2 velocity = actor.velocity;
        var flags = (Collision.up, Collision.down);
        try
        {
            // The stationary fall probes used for solid ledges miss gaps that a
            // player crosses by continuing to move horizontally while falling.
            for (int tick = 0; tick < 96; tick++)
            {
                int direction = GroundNavigation.Steer(to.X - landing.X, tolerance, velocity.X, sample.Slowdown);
                if (direction == 0)
                    velocity.X = Math.Sign(velocity.X) * Math.Max(0, Math.Abs(velocity.X) - sample.Slowdown);
                else if (velocity.X * direction < sample.MaxRunSpeed)
                    velocity.X = direction * Math.Min(sample.MaxRunSpeed, velocity.X * direction + sample.Acceleration);
                velocity.Y = Math.Min(velocity.Y + sample.Gravity, sample.MaxFallSpeed > 0 ? sample.MaxFallSpeed : 10);
                Vector2 travel = Collision.TileCollision(landing - bodyOffset, velocity, actor.width, actor.height);
                if (travel.X != velocity.X) return false;
                landing += travel;
                if (LiquidAtFeet(actor, landing) != null || landing.Y > to.Y) return false;
                if (landing.Y == to.Y && travel.Y < velocity.Y)
                    return Standable(actor, landing) && CanWalkStraight(actor, landing, to.X - landing.X);
                velocity = travel;
            }
            return false;
        }
        finally { (Collision.up, Collision.down) = flags; }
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
                float distance = Math.Abs(dx);
                float Reach(int ticks) => sample.ForwardDistance(velocity, sample.LandingTicks(rise, ticks));
                if (Reach(maxPress) + 8 < distance) return false;
                // Use the shortest hold that clears the rise and still reaches
                // the landing with a horizontal margin. Keep the original
                // maximum-press reach at the limit where that margin is absent.
                int lo = rise > 0 ? sample.PressForRise(rise + 12) : 1, hi = maxPress;
                while (lo < hi)
                {
                    int mid = (lo + hi) / 2;
                    if (Reach(mid) >= distance) hi = mid;
                    else lo = mid + 1;
                }
                press = lo;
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

    private static bool CanWalkEdge(Player actor, Vector2 from, Vector2 to)
    {
        float dx = to.X - from.X, dy = to.Y - from.Y;
        if (Math.Abs(dy) <= 2 && CanWalkStraight(actor, from, dx)) return true;
        float y = Math.Min(from.Y, to.Y);
        return Math.Abs(dx) <= 18 && dy is >= -8 and <= 16 &&
            ClearBody(actor, new(from.X, y)) &&
            ClearBody(actor, new((from.X + to.X) / 2, y)) && ClearBody(actor, new(to.X, y));
    }

    private LocalTerrain.FallScan ValidateDrop(DemoPlayerSystem demo, Player actor, Node from, Step step)
    {
        if (step.Motion != Motion.Drop) return LocalTerrain.FallScan.Landed;
        if (from.Contact != Contact.Ground || Math.Abs(from.Feet.X - step.Feet.X) > 4)
            return LocalTerrain.FallScan.Blocked;
        Vector2 below = dropValidation is { } current && current.Step == step &&
            current.Origin == from.Feet && current.Sequence == demo.InputSequence ? current.Cursor : from.Feet;
        var scan = LocalTerrain.ScanLandingBelow(actor, from.Feet, step.Feet.Y + 2, throughPlatform: true,
            ref below, probes: 192);
        dropValidation = scan == LocalTerrain.FallScan.Pending ? (step, from.Feet, below, demo.InputSequence) : null;
        return scan == LocalTerrain.FallScan.Landed && Math.Abs(below.Y - step.Feet.Y) > 2
            ? LocalTerrain.FallScan.Blocked : scan;
    }

    private static bool CanReuse(DemoPlayerSystem demo, Player actor, NativeMotion? motion, Node from, Step step,
        bool allowFallDamage, out Step updated)
    {
        updated = step;
        if (IsAirMotion(step.Motion)) return CanStartAirMotion(demo, actor, motion, from, step);
        if (!demo.CanTargetRouteX(actor, step.Feet.X) || step.Risky && !allowFallDamage ||
            step.End is not (Contact.Rope or Contact.Track) && ProbeContact(actor, step.Feet) != step.End) return false;
        if (step.Motion == Motion.Rope)
            return TryRope(actor, motion, from, step.Feet, step.End, out updated) &&
                demo.CanTargetRouteX(actor, updated.Anchor.ToWorldCoordinates().X);
        if (step.Motion == Motion.Swim)
            return TrySwim(actor, motion, from, step.Feet, step.End, actor.accFlipper, out updated);
        if (step.Motion == Motion.MinecartBoard)
            return from.Contact == Contact.Ground && !actor.mount.Active &&
                NativeMinecart.CanBoardAt(actor, from.Feet, step.Anchor, NativeMinecart.ResolveCartMountType(actor));
        if (step.Motion == Motion.MinecartRide)
            return from.Contact == Contact.Track && NativeMinecart.IsRidingCart(actor) &&
                NativeMinecart.IsTrack(step.Anchor.X, step.Anchor.Y);
        if (step.Motion == Motion.MinecartDismount)
            return from.Contact == Contact.Track && NativeMinecart.IsRidingCart(actor) &&
                NativeMinecart.CanDismountTo(actor, step.Anchor, step.Feet);
        if (step.Motion == Motion.MountMove)
            return actor.mount.Active && !actor.mount.Cart && SurvivalEquipment.IsNavigableMount(actor.mount.Type) &&
                CanMountMove(actor, Capabilities.Read(actor, motion), from.Feet, step.Feet);
        if (from.Contact != Contact.Ground) return false;
        switch (step.Motion)
        {
            case Motion.Walk:
                return CanWalkEdge(actor, from.Feet, step.Feet) || CanWalkDown(actor, from.Feet, step.Feet);
            case Motion.Jump:
                if (!CanJump(actor, motion, from.Feet, step.Feet, out int press)) return false;
                updated = step with { Press = press };
                return true;
            case Motion.Drop:
                return step.Risky || LocalTerrain.AllowsDryFall(actor, from.Feet, step.Feet) ||
                    step.BrakeFall && NativeMotion.CanBrakeFallInAir(actor);
            case Motion.Fall:
                return CanWalkDown(actor, from.Feet, step.Feet, step.Risky);
            case Motion.Dash:
                return CanDash(demo, actor, Capabilities.Read(actor, motion), from.Feet, step.Feet);
            case Motion.ExtraJump:
                return CanExtraJump(actor, Capabilities.Read(actor, motion), from.Feet, step.Feet, out _);
            case Motion.Flight:
                return CanReachByAir(actor, Capabilities.Read(actor, motion), from.Feet, step.Feet);
            case Motion.Grapple:
                foreach (Step? hook in GrappleEdges(actor, from.Feet, step.Feet, NativeGrapple.Range(actor)))
                    if (hook is { } candidate && candidate.Anchor == step.Anchor &&
                        demo.CanTargetRouteX(actor, step.Anchor.ToWorldCoordinates().X)) return true;
                return false;
            default:
                return false;
        }
    }
}
