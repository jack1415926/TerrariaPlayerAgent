using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace TerrariaPlayerAgent.Common;

internal sealed partial class TerrainRoute
{
    private Vector2 modePosition;
    private ulong modeProgress;
    private bool modeDetached;
    private ulong modeDetachTick;
    private bool modeLaunched;
    private bool modeAttached;
    private bool modeLeftGround;
    private bool fallBrakeIssued;

    private static bool IsSpecial(Motion motion) =>
        IsAirMotion(motion) || motion is Motion.Rope or Motion.ExtraJump or Motion.Grapple or Motion.Flight or Motion.Swim
            or Motion.Dash or Motion.MinecartBoard or Motion.MinecartRide or Motion.MinecartDismount or Motion.MountMove;

    private static bool IsMountCompatibleMotion(Motion motion) =>
        motion is Motion.MinecartBoard or Motion.MinecartRide or Motion.MinecartDismount or Motion.MountMove;

    private static float MaxDashCandidateSpan(Capabilities capabilities) =>
        capabilities.DashReach <= 0f ? 0f :
        capabilities.DashSampled
            ? capabilities.DashReach + 32f
            : capabilities.DashReach + Math.Max(32f, capabilities.DashReach * 0.15f);

    private static bool CanDash(DemoPlayerSystem demo, Player actor, Capabilities capabilities, Vector2 from, Vector2 to,
        bool skipCorridorSweep = false)
    {
        if (!capabilities.DashReady || actor.mount.Active || actor.pulley) return false;
        float dx = to.X - from.X;
        float dy = to.Y - from.Y;
        float absX = Math.Abs(dx);
        float maxSpan = MaxDashCandidateSpan(capabilities);
        if (absX < 40f || absX > maxSpan || dy < -32f || dy > 48f)
            return false;
        // Don't plan a landing shorter than the expected native run-out.
        if (absX + GroundNavigation.Tolerance < capabilities.DashReach) return false;
        int dir = Math.Sign(dx);
        var dash = Terraria.ModLoader.ModContent.GetInstance<NativeDash>();
        var tasks = Terraria.ModLoader.ModContent.GetInstance<MultiplayerTasks>();
        bool combatAllowed = demo.Role.AllowCombat && !tasks.HoldFire;
        if (dash != null)
        {
            var safety = dash.AssessDashSafety(actor, from, to, dir, demo.ActorGeneration, combatAllowed,
                skipCorridorSweep: skipCorridorSweep);
            return safety.IsSafe;
        }
        float crossing = Math.Min(from.Y, to.Y) - 4f;
        return LocalTerrain.AllowsDryFall(actor, from, to) &&
            ClearSweep(actor, from, new(from.X, crossing)) &&
            ClearSweep(actor, new(from.X, crossing), new(to.X, crossing)) &&
            ClearSweep(actor, new(to.X, crossing), to);
    }

    private static bool CanMountMove(Player actor, Capabilities capabilities, Vector2 from, Vector2 to)
    {
        if (!actor.mount.Active || actor.mount.Cart || !SurvivalEquipment.IsNavigableMount(actor.mount.Type))
            return false;
        float dx = Math.Abs(to.X - from.X);
        float rise = from.Y - to.Y;
        if (capabilities.MountCanHover)
            return dx <= 256f && Math.Abs(rise) <= 256f && ClearSweep(actor, from, to);
        if (capabilities.MountCanFly)
        {
            if (capabilities.InfiniteFlight)
                return dx <= 256f && Math.Abs(rise) <= 256f && ClearSweep(actor, from, to);
            int fuel = capabilities.MountFlightTicks;
            if (fuel <= 0 && rise > 48f) return false;
            float maxRise = 64f + fuel * 4.5f;
            float maxSpan = Math.Max(96f, (fuel + 40) * Math.Max(4f, actor.maxRunSpeed));
            return rise <= maxRise && dx <= maxSpan && LocalTerrain.AllowsDryFall(actor, from, to) &&
                ClearSweep(actor, from, new(from.X, Math.Min(from.Y, to.Y) - 8)) &&
                ClearSweep(actor, new(from.X, Math.Min(from.Y, to.Y) - 8), new(to.X, Math.Min(from.Y, to.Y) - 8)) &&
                ClearSweep(actor, new(to.X, Math.Min(from.Y, to.Y) - 8), to);
        }
        // Ground mount (e.g. Bunny, Slime, Unicorn, Golf Cart, ModMount)
        if (Math.Abs(to.Y - from.Y) <= 16f && dx <= 128f && CanWalkEdge(actor, from, to))
            return true;
        return dx <= 160f && rise <= 144f && LocalTerrain.AllowsDryFall(actor, from, to) &&
            ClearSweep(actor, from, new(from.X, Math.Min(from.Y, to.Y) - 16)) &&
            ClearSweep(actor, new(from.X, Math.Min(from.Y, to.Y) - 16), new(to.X, Math.Min(from.Y, to.Y) - 16)) &&
            ClearSweep(actor, new(to.X, Math.Min(from.Y, to.Y) - 16), to);
    }

    private static bool CanExtraJump(Player actor, Capabilities capabilities, Vector2 from, Vector2 to,
        out bool shortOfRise)
    {
        shortOfRise = false;
        float rise = from.Y - to.Y;
        if (rise <= 0 || Math.Abs(to.X - from.X) > 32 || capabilities.Motion is not { CanPredictJump: true } sample ||
            sample.JumpFits(rise, sample.MaximumPress) ||
            !ClearSweep(actor, from, new(from.X, to.Y - 4)) ||
            !ClearSweep(actor, new(from.X, to.Y - 4), to)) return false;
        shortOfRise = sample.PeakRise(sample.MaximumPress) + capabilities.ExtraRise < rise + 8;
        return !shortOfRise && LocalTerrain.AllowsDryFall(actor, to - new Vector2(0, capabilities.ExtraRise), to);
    }

    private static bool CanReachByAir(Player actor, Capabilities capabilities, Vector2 from, Vector2 goal)
    {
        if (capabilities.Motion is not { CanPredictJump: true } motion) return false;
        float rise = from.Y - goal.Y;
        float dx = goal.X - from.X;
        int fuel = capabilities.Fuel;
        bool infinite = capabilities.InfiniteFlight;
        bool glide = capabilities.Glide && rise < 0;
        if (!infinite && fuel == 0 && !glide) return false;
        if (!infinite && rise > motion.PeakRise(motion.MaximumPress) + fuel * Math.Max(motion.JumpSpeed, 4.5f))
            return false;
        int budget = infinite
            ? 360
            : Math.Min(480, motion.LandingTicks(rise < 0 ? rise : 0, motion.MaximumPress) + fuel);
        float airSpeed = Math.Max(motion.MaxRunSpeed, actor.wingsLogic > 0 ? actor.wingAccRunSpeed : 0f);
        float velocity = from == actor.Bottom ? actor.velocity.X * Math.Sign(dx) : 0;
        float reach = airSpeed > motion.MaxRunSpeed
            ? airSpeed * budget
            : motion.ForwardDistance(velocity, budget);
        if (reach + 8 < Math.Abs(dx)) return false;
        float crossing = Math.Min(from.Y, goal.Y) - 8;
        return LocalTerrain.AllowsDryFall(actor, from, goal) &&
            ClearSweep(actor, from, new(from.X, crossing)) &&
            ClearSweep(actor, new(from.X, crossing), new(goal.X, crossing)) &&
            ClearSweep(actor, new(goal.X, crossing), goal);
    }

    private static bool TryRope(Player actor, NativeMotion? motion, Node from, Vector2 goal, Contact end, out Step step)
    {
        step = default;
        if (from.Contact == Contact.Water || from.Contact == Contact.Track || end is Contact.Water or Contact.Track ||
            actor.mount.Active || actor.frozen || actor.webbed ||
            actor.stoned || actor.tongued || from.Contact != Contact.Rope && actor.ropeCount > 0) return false;
        Vector2 feet = from.Feet;
        float delta = goal.Y - feet.Y;
        if (Math.Abs(delta) > 256 || from.Contact != Contact.Rope && Math.Abs(delta) < 16) return false;
        int headRow = (int)((feet.Y - actor.height - 8) / 16);
        int feetRow = (int)((feet.Y + 2) / 16);
        int column = (int)(feet.X / 16);
        int reach = from.Contact == Contact.Ground ? 3 : 0;
        for (int offset = 0; offset <= reach; offset++)
        for (int side = offset == 0 ? 1 : -1; side <= 1; side += 2)
        {
            int x = column + offset * side;
            float centerX = x * 16 + 8;
            // Player.FindPulley permits a six-pixel side grip beside a wall.
            // Check the same column and full climbing corridor at that grip.
            if (!ClearBody(actor, new(centerX, feet.Y)))
            {
                if (ClearBody(actor, new(centerX - 6, feet.Y))) centerX -= 6;
                else if (ClearBody(actor, new(centerX + 6, feet.Y))) centerX += 6;
                else continue;
            }
            if (Math.Abs(goal.X - centerX) > 56) continue;
            // Detect rope at head height, slightly below when descending off a ledge/platform, or 1 tile overhead when climbing up.
            int row = headRow;
            if (!RopeAt(x, row))
            {
                if (delta > 0 && RopeAt(x, headRow + 1)) row = headRow + 1;
                else if (delta > 0 && RopeAt(x, feetRow)) row = feetRow;
                else if (delta < 0 && from.Contact == Contact.Ground && RopeAt(x, headRow - 1)) row = headRow - 1;
                else continue;
            }
            if (Math.Abs(centerX - feet.X) > 4 && from.Contact != Contact.Rope &&
                (from.Contact != Contact.Ground || !CanWalkStraight(actor, feet, centerX - feet.X))) continue;
            int targetRow = (int)((goal.Y - actor.height - 8) / 16);
            int direction = Math.Sign(targetRow - row);
            int current = row;
            while (current != targetRow && RopeAt(x, current + direction))
            {
                float nextY = feet.Y + (current + direction - headRow) * 16;
                if (!ClearBody(actor, new(centerX, nextY))) break;
                current += direction;
            }
            if (end == Contact.Rope && current != targetRow) continue;
            float exitY = current == targetRow ? goal.Y : feet.Y + (current - headRow) * 16;
            int press = 0;
            if (end == Contact.Ground)
            {
                if (Math.Abs(current - targetRow) > 2) continue;
                Vector2 exit = new(centerX, exitY);
                if (Math.Abs(goal.X - centerX) > 16 || exitY > goal.Y)
                {
                    // Native Player.Update can jump directly out of a pulley.
                    // A lateral exit across a gap needs upward clearance.
                    if (!CanJump(actor, motion, exit, goal, out press)) continue;
                }
                else if (!ClearSweep(actor, exit, goal)) continue;
            }
            step = new(new(end == Contact.Rope ? centerX : goal.X, goal.Y), Motion.Rope, press,
                Anchor: new(x, row), End: end, RopeExitY: end == Contact.Ground ? exitY : null);
            return true;
        }
        return false;
    }

    private static bool RopeAt(int x, int y) => WorldGen.InWorld(x, y, 2) && WorldGen.IsRope(x, y);

    private static IEnumerable<Step?> GrappleEdges(Player actor, Vector2 from, Vector2 goal, float range, bool airborne = false)
    {
        if (range <= 0 || !airborne && Math.Abs(from.Y - goal.Y) < 24 || actor.grapCount != 0 ||
            Vector2.DistanceSquared(from, goal) > (range + 128) * (range + 128)) yield break;
        int column = (int)(goal.X / 16);
        int goalRow = (int)(goal.Y / 16);
        for (int row = goalRow - 4; row >= goalRow - 10; row--)
        for (int x = column - 2; x <= column + 2; x++)
        {
            yield return null;
            var anchor = new Point(x, row);
            Vector2 center = anchor.ToWorldCoordinates();
            float clearance = goal.Y - ((row + 1) * 16 + actor.height);
            if (clearance < 16 + Math.Abs(center.X - goal.X) * 1.5f) continue;
            if (!LocalTerrain.AllowsDryFall(actor, center, goal) || !CanAimHook(actor, from, anchor, range))
                continue;
            yield return new Step(goal, Motion.Grapple, Anchor: anchor);
        }
    }

    private static bool ClearHookLine(Vector2 from, Vector2 target, Point anchor)
    {
        // Vanilla grapples can latch onto a platform that walking line-of-sight ignores.
        int samples = Math.Max(1, (int)MathF.Ceiling(Vector2.Distance(from, target) / 4));
        for (int i = 1; i < samples; i++)
        {
            Point point = Vector2.Lerp(from, target, i / (float)samples).ToTileCoordinates();
            if (point == anchor) continue;
            if (!WorldGen.InWorld(point.X, point.Y, 2)) return false;
            Tile tile = Main.tile[point.X, point.Y];
            if (tile.HasTile && !tile.IsActuated && (Main.tileSolid[tile.TileType] || Main.tileSolidTop[tile.TileType]))
                return false;
        }
        return true;
    }

    private static bool SolidAnchor(Point point)
    {
        if (!WorldGen.InWorld(point.X, point.Y, 2)) return false;
        Tile tile = Main.tile[point.X, point.Y];
        return tile.HasTile && !tile.IsActuated && Main.tileSolid[tile.TileType] && !Main.tileSolidTop[tile.TileType];
    }

    private static bool TrySwim(Player actor, NativeMotion? motion, Node from, Vector2 goal, Contact end, bool canSwimUp, out Step step)
    {
        step = default;
        // A submerged player can still take off from a solid floor, without a flipper jump.
        float rise = from.Feet.Y - goal.Y;
        if (!canSwimUp && from.Contact == Contact.Water && end == Contact.Ground && rise is > 4 and <= 24 &&
            motion is { Wet: true, CanPredictJump: true } && Math.Abs(from.Feet.X - goal.X) <= 64 &&
            Standable(actor, from.Feet) && LocalTerrain.GroundContact(actor, from.Feet - new Vector2(actor.width / 2f, actor.height)) &&
            CanJump(actor, motion, from.Feet, goal, out int press))
        {
            step = new(goal, Motion.Swim, Press: press, End: end);
            return true;
        }
        if (from.Contact == Contact.Rope || Vector2.DistanceSquared(from.Feet, goal) > 128 * 128 ||
            goal.Y < from.Feet.Y - 4 && !canSwimUp || !ClearSweep(actor, from.Feet, goal)) return false;
        bool water = from.Contact == Contact.Water;
        int samples = Math.Max(1, (int)MathF.Ceiling(Vector2.Distance(from.Feet, goal) / 8));
        for (int i = 1; i <= samples; i++)
        {
            Vector2 feet = Vector2.Lerp(from.Feet, goal, i / (float)samples);
            Point tile = feet.ToTileCoordinates();
            if (!WorldGen.InWorld(tile.X, tile.Y, 2)) return false;
            if (LiquidAtFeet(actor, feet) is not int liquid) continue;
            if (liquid != LiquidID.Water) return false;
            water = true;
        }
        if (!water) return false;
        step = new(goal, Motion.Swim, End: end);
        return true;
    }

    private RouteProgress StartMode(DemoPlayerSystem demo, Player actor, Vector2 goal, Step mode, float horizontal, float vertical)
    {
        if (!demo.CanTargetRouteX(actor, mode.Feet.X) ||
            mode.Motion == Motion.Grapple && !demo.CanTargetRouteX(actor, mode.Anchor.ToWorldCoordinates().X))
            return RecordBlocked(demo, actor.Bottom, goal, "invalid_step_target");
        if (remaining.TryPeek(out Step planned) && planned == mode) remaining.Dequeue();
        if (mode.Motion != Motion.HookRelease) ReleaseMovement(demo);
        stepOrigin = actor.Bottom;
        running = mode;
        inputSequence = demo.InputSequence;
        plannedGoal = goal;
        started = modeProgress = Main.GameUpdateCount;
        modePosition = actor.Bottom;
        modeDetached = modeLaunched = modeAttached = modeLeftGround = false;
        airStartJumps = mode.Motion == Motion.AirBoost ? NativeMotion.AvailableExtraJumps(actor) : 0;
        demo.RecordRoute("moving", mode.Motion.ToString(), goal, mode.Feet, plan: planStatus);
        return AdvanceMode(demo, actor, goal, mode, horizontal, vertical);
    }

    private RouteProgress AdvanceMode(DemoPlayerSystem demo, Player actor, Vector2 goal, Step step, float horizontal, float vertical)
    {
        Vector2 feet = actor.Bottom;
        ulong now = Main.GameUpdateCount;
        if (Vector2.DistanceSquared(feet, modePosition) > 1)
        {
            modePosition = feet;
            modeProgress = now;
        }
        if (actor.dead || actor.gravDir != 1 || actor.frozen || actor.stoned ||
            actor.mount.Active && !IsMountCompatibleMotion(step.Motion) ||
            LocalTerrain.PlayerLiquid(actor) is not ("dry" or "water") ||
            actor.wet && step.Motion is not (Motion.Swim or Motion.MinecartRide or Motion.MountMove))
            return FinishMode(demo, feet, goal, "motion_conditions_changed");
        ulong timeLimit = step.Motion is Motion.MinecartRide or Motion.MountMove ? 600ul : 300ul;
        if (now - modeProgress >= 75 || now - started >= timeLimit)
            return FinishMode(demo, feet, goal, "motion_no_progress");
        if (IsAirMotion(step.Motion)) return AdvanceAirMode(demo, actor, goal, step, horizontal, vertical);

        bool grounded = LocalTerrain.Grounded(actor);
        modeLeftGround |= !grounded;
        bool landed = grounded && !actor.pulley && actor.grapCount == 0 && !actor.mount.Cart;
        bool atEndpoint = step.End switch
        {
            Contact.Rope => actor.pulley && Near(feet, step.Feet, 8, 6),
            Contact.Track => NativeMinecart.IsRidingCart(actor) && Near(feet, step.Feet, 24, 24),
            Contact.Water => actor.wet && Near(feet, step.Feet, 8, 8),
            _ => landed && Near(feet, step.Feet, step.Motion == Motion.Dash ? 20 : 12, 10)
        };
        if (atEndpoint && (step.Motion is Motion.Swim or Motion.MinecartRide or Motion.MountMove ||
            modeLeftGround || modeAttached || modeDetached ||
            step.Motion == Motion.Rope && step.End == Contact.Rope ||
            step.Motion == Motion.MinecartBoard && NativeMinecart.IsRidingCart(actor)))
            return FinishMode(demo, feet, goal, null,
                arrived: step.End is not (Contact.Rope or Contact.Track) && Near(feet, goal, horizontal, vertical));

        int steer = GroundNavigation.Steer(actor, step.Feet.X - feet.X, 4);
        switch (step.Motion)
        {
            case Motion.Rope:
                float ropeX = step.Anchor.X * 16 + 8;
                int row = (int)((actor.position.Y - 8) / 16);
                float ropeTargetY = step.RopeExitY ?? step.Feet.Y;
                if (actor.pulley)
                {
                    modeAttached = true;
                    if (Math.Abs(feet.Y - ropeTargetY) > 6)
                    {
                        int direction = Math.Sign(ropeTargetY - feet.Y);
                        if (!RopeAt(step.Anchor.X, row) && !RopeAt(step.Anchor.X, row + direction))
                            return FinishMode(demo, feet, goal, "rope_contact_lost");
                        demo.SetRouteInput(vertical: direction);
                    }
                    else
                    {
                        if (step.Press > 0 && !actor.releaseJump) break;
                        int exit = Math.Sign(step.Feet.X - ropeX);
                        demo.SetRouteInput(horizontal: exit == 0 ? actor.direction : exit, jump: step.Press > 0);
                        modeDetached = true;
                        modeDetachTick = now;
                    }
                }
                else if (modeDetached || modeAttached && Math.Abs(feet.Y - step.Feet.Y) <= 16)
                {
                    modeDetached = true;
                    if (grounded) return FinishMode(demo, feet, goal, "landing_missed");
                    demo.SetRouteInput(steer, jump: step.Press > 0 && now - modeDetachTick < (ulong)step.Press &&
                        actor.jump > 0 && actor.velocity.Y < 0);
                }
                else
                {
                    bool ropeAtHead = RopeAt(step.Anchor.X, row);
                    bool ropeAbove = RopeAt(step.Anchor.X, row - 1);
                    bool ropeBelow = RopeAt(step.Anchor.X, row + 1) || RopeAt(step.Anchor.X, (int)((feet.Y + 2) / 16));
                    if ((!ropeAtHead && !ropeAbove && !ropeBelow) || modeAttached)
                        return FinishMode(demo, feet, goal, "rope_contact_lost");
                    int wantVert = Math.Sign(ropeTargetY - feet.Y);
                    bool aligned = Math.Abs(ropeX - feet.X) <= 8;
                    bool hopToCatch = aligned && wantVert < 0 && !ropeAtHead && ropeAbove && grounded && actor.releaseJump;
                    demo.SetRouteInput(horizontal: GroundNavigation.Steer(actor, ropeX - feet.X, 4),
                        vertical: aligned ? (wantVert == 0 ? -1 : wantVert) : 0,
                        jump: hopToCatch, groundPress: hopToCatch);
                }
                break;
            case Motion.Dash:
            {
                int dir = step.Press != 0 ? Math.Sign(step.Press) : Math.Sign(step.Feet.X - feet.X);
                if (dir == 0) return FinishMode(demo, feet, goal, null, arrived: Near(feet, goal, horizontal, vertical));
                // AssessDashSafety checks availability before launch. A negative
                // delay is the native launch receipt, not a rejected second dash.
                if (actor.dashDelay < 0) modeLaunched = true;
                if (!modeLaunched)
                {
                    if (!NativeDash.HasDash(actor) || actor.dashDelay > 0)
                        return FinishMode(demo, feet, goal, "dash_unavailable");
                    var dashSys = Terraria.ModLoader.ModContent.GetInstance<NativeDash>();
                    var tasks = Terraria.ModLoader.ModContent.GetInstance<MultiplayerTasks>();
                    bool combatAllowed = demo.Role.AllowCombat && !tasks.HoldFire;
                    if (dashSys != null)
                    {
                        var safety = dashSys.AssessDashSafety(actor, feet, step.Feet, dir, demo.ActorGeneration, combatAllowed);
                        if (!safety.IsSafe)
                            return FinishMode(demo, feet, goal, safety.Status == DashSafetyStatus.BlockedByObstacle
                                ? "dash_obstructed" : "dash_restricted");
                    }
                    demo.SetRouteInput(dash: dir);
                }
                else
                {
                    // Allow long native/modded dashes to finish coasting naturally without a hardcoded 35-tick cutoff;
                    // progress and overall mode timeouts still guard against stalls.
                    bool dashEnded = actor.dashDelay >= 0;
                    float runFloor = Math.Max(actor.maxRunSpeed, actor.accRunSpeed) + 0.5f;
                    bool coastedDown = dashEnded && grounded && Math.Abs(actor.velocity.X) <= runFloor;
                    if (dashEnded && grounded && Near(feet, step.Feet, 24, 16))
                        return FinishMode(demo, feet, goal, null, arrived: Near(feet, goal, horizontal, vertical));
                    if (coastedDown && !Near(feet, step.Feet, 24, 16))
                    {
                        // The observed run-out replaces the predicted takeoff of
                        // the next step. Replan from here without walking back.
                        DiscardPlan();
                        return FinishMode(demo, feet, goal, null, arrived: Near(feet, goal, horizontal, vertical));
                    }
                    // Hop cleanly over gaps or step-ups while maintaining dash momentum.
                    bool gapAhead = grounded && !LocalTerrain.HasSupport(feet + new Vector2(dir * 16f, 0f), actor.width - 2);
                    bool needHop = grounded && actor.releaseJump && (feet.Y > step.Feet.Y + 4 || gapAhead);
                    demo.SetRouteInput(horizontal: steer, jump: needHop, groundPress: needHop);
                }
                break;
            }
            case Motion.MinecartBoard:
            {
                if (NativeMinecart.IsRidingCart(actor))
                    return FinishMode(demo, feet, goal, null, arrived: false);
                if (!NativeMinecart.IsTrack(step.Anchor.X, step.Anchor.Y))
                    return FinishMode(demo, feet, goal, "minecart_board_failed");
                Vector2 trackCenter = step.Anchor.ToWorldCoordinates();
                if (!modeLaunched)
                {
                    if (Math.Abs(trackCenter.X - actor.Center.X) > 64f)
                    {
                        demo.SetRouteInput(horizontal: GroundNavigation.Steer(actor, trackCenter.X - feet.X, 8));
                    }
                    else
                    {
                        modeLaunched = true;
                        modeDetachTick = now;
                        int boardDir = Math.Sign(goal.X - feet.X);
                        if (boardDir == 0) boardDir = actor.direction;
                        demo.SetRouteInput(horizontal: boardDir, minecartTrack: step.Anchor);
                    }
                }
                else if (now - modeDetachTick > 45 || (now - modeDetachTick > 6 && !demo.HasRouteHook && actor.grapCount == 0))
                {
                    return FinishMode(demo, feet, goal, "minecart_board_failed");
                }
                break;
            }
            case Motion.MinecartRide:
            {
                if (!NativeMinecart.IsRidingCart(actor))
                    return FinishMode(demo, feet, goal, "minecart_derailed");
                float dx = step.Feet.X - feet.X;
                int dir = Math.Sign(dx);
                var tasks = Terraria.ModLoader.ModContent.GetInstance<MultiplayerTasks>();
                bool combatAllowed = demo.Role.AllowCombat && !tasks.HoldFire;
                if (!combatAllowed && dir != 0 &&
                    NativeMinecart.HasRestrictedNpcAheadOnTrack(actor, dir, 64f, true, null))
                {
                    // Brake cleanly to avoid unauthorized minecart collision damage in logistics/hold-fire mode.
                    int brake = Math.Abs(actor.velocity.X) > 0.5f ? -Math.Sign(actor.velocity.X) : 0;
                    demo.SetRouteInput(horizontal: brake);
                    if (Math.Abs(actor.velocity.X) <= 0.5f)
                        return FinishMode(demo, feet, goal, "minecart_blocked");
                    break;
                }
                // Check if next planned step continues riding in the same direction; if not, brake smoothly near target.
                bool continuingSameDir = remaining.TryPeek(out Step nextStep) &&
                    nextStep.Motion == Motion.MinecartRide && Math.Sign(nextStep.Feet.X - step.Feet.X) == dir;
                int drive = dir;
                if (!continuingSameDir)
                {
                    float speed = Math.Abs(actor.velocity.X);
                    float brakeDist = speed * speed / 0.45f + 12f;
                    if (Math.Abs(dx) <= brakeDist && actor.velocity.X * dir > 1.5f)
                        drive = -dir;
                    else if (Math.Abs(dx) <= 16f && speed <= 1.5f)
                        drive = 0;
                }
                demo.SetRouteInput(horizontal: drive, vertical: step.Press);
                break;
            }
            case Motion.MinecartDismount:
            {
                if (NativeMinecart.IsRidingCart(actor))
                {
                    float dx = step.Feet.X - feet.X;
                    if (Math.Abs(actor.velocity.X) > 3f && Math.Abs(dx) <= 48f)
                        demo.SetRouteInput(horizontal: -Math.Sign(actor.velocity.X));
                    else if (Math.Abs(dx) > 32f)
                        demo.SetRouteInput(horizontal: Math.Sign(dx));
                    else
                    {
                        modeDetached = true;
                        demo.SetRouteInput(horizontal: steer, dismountCart: true);
                    }
                }
                else
                {
                    modeDetached = true;
                    if (grounded && Near(feet, step.Feet, 16, 12))
                        return FinishMode(demo, feet, goal, null, arrived: Near(feet, goal, horizontal, vertical));
                    if (grounded && now - started > 30)
                        return FinishMode(demo, feet, goal, "landing_missed");
                    demo.SetRouteInput(horizontal: steer);
                }
                break;
            }
            case Motion.MountMove:
            {
                if (!actor.mount.Active || actor.mount.Cart)
                    return FinishMode(demo, feet, goal, "motion_conditions_changed");
                if (NativeMotion.CanHoverMount(actor))
                {
                    int vDir = Math.Abs(feet.Y - step.Feet.Y) <= 8f ? 0 : Math.Sign(step.Feet.Y - feet.Y);
                    bool lift = feet.Y > step.Feet.Y + 6f;
                    demo.SetRouteInput(horizontal: steer, vertical: vDir, jump: lift);
                    if (Near(feet, step.Feet, 14, 14))
                        return FinishMode(demo, feet, goal, null, arrived: Near(feet, goal, horizontal, vertical));
                }
                else if (NativeMotion.CanFlyMount(actor))
                {
                    bool launch = grounded && actor.releaseJump && (feet.Y > step.Feet.Y + 8 || Math.Abs(step.Feet.X - feet.X) > 24);
                    bool rising = actor.jump > 0 && actor.velocity.Y < 0;
                    bool flyThrust = feet.Y > step.Feet.Y + 6 && (NativeMotion.HasInfiniteFlight(actor) || actor.mount.FlyTime > 0);
                    demo.SetRouteInput(horizontal: steer, jump: launch || rising || flyThrust, groundPress: launch);
                    if (Near(feet, step.Feet, 14, 14) && (grounded || Math.Abs(actor.velocity.Y) < 2f))
                        return FinishMode(demo, feet, goal, null, arrived: Near(feet, goal, horizontal, vertical));
                }
                else
                {
                    // Ground mount navigation
                    bool needJump = grounded && actor.releaseJump &&
                        (feet.Y > step.Feet.Y + 8 || LocalTerrain.Blocked(actor, steer));
                    bool holdJump = actor.jump > 0 && actor.velocity.Y < 0 && feet.Y > step.Feet.Y;
                    demo.SetRouteInput(horizontal: steer, jump: needJump || holdJump, groundPress: needJump);
                }
                break;
            }
            case Motion.ExtraJump:
            case Motion.Flight:
                if (modeLeftGround && grounded) return FinishMode(demo, feet, goal, "landing_missed");
                bool launchJump = grounded && actor.releaseJump;
                bool risingJump = actor.jump > 0 && actor.velocity.Y < 0;
                bool extra = actor.velocity.Y >= 0 && feet.Y > step.Feet.Y + 4 && actor.releaseJump &&
                    NativeMotion.AvailableExtraJumps(actor) > 0;
                bool hasThrust = NativeMotion.HasInfiniteFlight(actor) || NativeMotion.PropulsionTicks(actor) > 0;
                bool wingGlide = actor.wingsLogic > 0 && actor.velocity.Y > 0 &&
                    (Math.Abs(step.Feet.X - feet.X) > 4 || !LocalTerrain.AllowsDryFall(actor, feet, step.Feet));
                bool wantFlight = step.Motion == Motion.Flight && (feet.Y > step.Feet.Y + 4 && hasThrust || wingGlide);
                // Standalone rocket boots require a 1-tick release (rocketRelease == true) after ground jump ends.
                bool rocketReady = actor.wingsLogic > 0 && (actor.wingTime > 0 || actor.empressBrooch || wingGlide) ||
                    actor.rocketBoots > 0 && actor.rocketRelease;
                demo.SetRouteInput(steer, jump: launchJump || risingJump || extra || wantFlight && rocketReady, groundPress: launchJump);
                break;
            case Motion.Grapple:
                if (!modeDetached && (!SolidAnchor(step.Anchor) || NativeGrapple.Range(actor) <= 0))
                    return FinishMode(demo, feet, goal, "grapple_target_changed");
                if (!modeLaunched)
                {
                    modeLaunched = true;
                    demo.SetRouteInput(hook: step.Anchor.ToWorldCoordinates());
                }
                else if (!modeDetached && actor.grapCount > 0)
                {
                    if (!demo.IsHookAttachedAt(step.Anchor))
                        return FinishMode(demo, feet, goal, "grapple_unexpected_anchor");
                    modeAttached = true;
                    float roofFeet = (step.Anchor.Y + 1) * 16 + actor.height;
                    bool nearAnchor = Vector2.DistanceSquared(actor.Center, step.Anchor.ToWorldCoordinates()) <= 42 * 42;
                    if (nearAnchor && feet.Y <= Math.Min(step.Feet.Y - 6, roofFeet + 4) && Math.Abs(feet.X - step.Feet.X) <= 36)
                    {
                        demo.ReleaseRouteHook();
                        demo.SetRouteInput(steer);
                        modeDetached = true;
                    }
                    else if (actor.Center.Y <= step.Anchor.Y * 16 + 24)
                        return FinishMode(demo, feet, goal, "grapple_landing_missed");
                }
                else if (modeDetached)
                {
                    if (grounded) return FinishMode(demo, feet, goal, "grapple_landing_missed");
                    demo.SetRouteInput(steer);
                }
                else if (modeAttached || !demo.HasRouteHook)
                    return FinishMode(demo, feet, goal, modeAttached ? "grapple_contact_lost" : "grapple_shot_missing");
                break;
            case Motion.Swim:
                if (!actor.wet && modeLeftGround && grounded)
                    return FinishMode(demo, feet, goal, "landing_missed");
                if (step.Press > 0)
                {
                    if (!modeLaunched)
                    {
                        if (!actor.wet || !grounded) return FinishMode(demo, feet, goal, "motion_conditions_changed");
                        if (!actor.releaseJump) break;
                        modeLaunched = true;
                        modeDetachTick = now;
                    }
                    bool hold = now - modeDetachTick < (ulong)step.Press &&
                        (now == modeDetachTick || actor.jump > 0 && actor.velocity.Y < 0);
                    demo.SetRouteInput(steer, jump: hold);
                    break;
                }
                demo.SetRouteInput(steer, feet.Y + 8 < step.Feet.Y ? 1 : 0, jump: feet.Y > step.Feet.Y + 4 &&
                    (actor.releaseJump || actor.jump > 0));
                break;
        }
        return RouteProgress.Moving;
    }

    private RouteProgress FinishMode(DemoPlayerSystem demo, Vector2 feet, Vector2 goal, string? reason, bool arrived = false)
    {
        ReleaseMovement(demo);
        inputSequence = demo.InputSequence;
        if (reason != null) return ReplanAfterFailure(demo, feet, goal, reason);
        running = null;
        landingReplans = 0;
        if (arrived) Clear();
        demo.RecordRoute(arrived ? "arrived" : "step_complete", null, goal, feet);
        return arrived ? RouteProgress.Arrived : RouteProgress.Moving;
    }

    private void BrakeBeforeLanding(DemoPlayerSystem demo, Player actor, Vector2 landing)
    {
        float distance = landing.Y - actor.Bottom.Y;
        if (actor.velocity.Y <= 0 || distance <= actor.velocity.Y + 2) return;
        if (distance <= actor.velocity.Y * 5 + 12)
        {
            if (actor.wingsLogic > 0 || actor.slowFall)
            {
                demo.SetRouteInput(jump: true);
                return;
            }
            if (!fallBrakeIssued && actor.releaseJump && NativeMotion.AvailableExtraJumps(actor) > 0)
            {
                fallBrakeIssued = true;
                demo.SetRouteInput(jump: true);
                return;
            }
            if (actor.rocketBoots > 0 && actor.rocketTime > 0)
            {
                demo.SetRouteInput(jump: actor.rocketRelease);
            }
        }
    }
}
