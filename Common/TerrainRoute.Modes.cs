using System;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace TerrariaPlayerAgent.Common;

internal sealed partial class TerrainRoute
{
    private Vector2 modePosition;
    private ulong modeProgress;
    private bool modeDetached;
    private bool modeLaunched;
    private bool modeAttached;
    private bool modeLeftGround;
    private bool fallBrakeIssued;

    private static bool IsSpecial(Motion motion) =>
        motion is Motion.Rope or Motion.ExtraJump or Motion.Grapple or Motion.Flight or Motion.Swim;

    private static bool TrySpecial(Player actor, NativeMotion? motion, Vector2 goal, out Step result)
    {
        if (TryRope(actor, goal, out result) || TrySwim(actor, goal, out result)) return true;
        Vector2 from = actor.Bottom;
        float rise = from.Y - goal.Y;
        if (rise > 0 && Math.Abs(goal.X - from.X) <= 32 && Standable(actor, goal) &&
            ClearSweep(actor, from, new(from.X, goal.Y - 4)) &&
            ClearSweep(actor, new(from.X, goal.Y - 4), goal))
        {
            if (motion is { CanPredictJump: true } sample && !sample.JumpFits(rise, sample.MaximumPress) &&
                sample.PeakRise(sample.MaximumPress) + sample.ExtraRise(actor) >= rise + 8 &&
                LocalTerrain.AllowsDryFall(actor, goal - new Vector2(0, sample.ExtraRise(actor)), goal))
            {
                result = new(goal, Motion.ExtraJump);
                return true;
            }
        }
        if (motion is { CanPredictJump: true } flight && Standable(actor, goal) &&
            CanReachByAir(actor, flight, from, goal))
        {
            result = new(goal, Motion.Flight);
            return true;
        }
        return TryGrapple(actor, goal, out result);
    }

    private static bool CanReachByAir(Player actor, NativeMotion motion, Vector2 from, Vector2 goal)
    {
        float rise = from.Y - goal.Y;
        float dx = goal.X - from.X;
        int fuel = NativeMotion.PropulsionTicks(actor);
        bool glide = actor.wingsLogic > 0 && rise < 0;
        if (fuel == 0 && !glide || rise > motion.PeakRise(motion.MaximumPress) + fuel * motion.JumpSpeed)
            return false;
        int budget = Math.Min(240, motion.LandingTicks(rise < 0 ? rise : 0, motion.MaximumPress) + fuel);
        if (motion.ForwardDistance(actor.velocity.X * Math.Sign(dx), budget) + 8 < Math.Abs(dx)) return false;
        float crossing = Math.Min(from.Y, goal.Y) - 8;
        return LocalTerrain.AllowsDryFall(actor, from, goal) &&
            ClearSweep(actor, from, new(from.X, crossing)) &&
            ClearSweep(actor, new(from.X, crossing), new(goal.X, crossing)) &&
            ClearSweep(actor, new(goal.X, crossing), goal);
    }

    private static bool TryRope(Player actor, Vector2 goal, out Step step)
    {
        step = default;
        Vector2 feet = actor.Bottom;
        float delta = goal.Y - feet.Y;
        if (!actor.pulley && (Math.Abs(delta) < 24 || actor.ropeCount > 0 || actor.frozen ||
            actor.webbed || actor.stoned || actor.tongued)) return false;
        int row = (int)((actor.position.Y - 8) / 16);
        int column = (int)(feet.X / 16);
        // Probe at most five nearby rope columns, then only a local vertical segment.
        for (int offset = 0; offset <= (actor.pulley ? 0 : 2); offset++)
        for (int side = offset == 0 ? 1 : -1; side <= 1; side += 2)
        {
            int x = column + offset * side;
            if (!RopeAt(x, row)) continue;
            Vector2 entry = new(x * 16 + 8, feet.Y);
            if (!actor.pulley && Math.Abs(entry.X - feet.X) > 4 &&
                (!LocalTerrain.Grounded(actor) || !CanWalkStraight(actor, feet, entry.X - feet.X))) continue;
            float segmentY = feet.Y + Math.Clamp(delta, -192, 192);
            int targetRow = (int)((segmentY - actor.height - 8) / 16);
            int direction = Math.Sign(targetRow - row);
            int current = row;
            while (current != targetRow && RopeAt(x, current + direction))
            {
                float nextY = feet.Y + (current + direction - row) * 16;
                if (!ClearBody(actor, new(entry.X, nextY))) break;
                current += direction;
            }
            // A platform may end the rope one tile below the exit height.
            float endY = current == targetRow ? segmentY : feet.Y + (current - row) * 16;
            if (Math.Abs(endY - feet.Y) < 8 && !actor.pulley) continue;
            step = new(new(entry.X, endY), Motion.Rope, Anchor: new(x, row));
            return true;
        }
        return false;
    }

    private static bool RopeAt(int x, int y) => WorldGen.InWorld(x, y, 2) && WorldGen.IsRope(x, y);

    private static bool TryGrapple(Player actor, Vector2 goal, out Step step)
    {
        step = default;
        float range = NativeGrapple.Range(actor);
        Vector2 from = actor.Bottom;
        if (range <= 0 || Math.Abs(from.Y - goal.Y) < 24 || actor.grapCount != 0 || !Standable(actor, goal))
            return false;
        int column = (int)(goal.X / 16);
        int goalRow = (int)(goal.Y / 16);
        for (int row = goalRow - 4; row >= goalRow - 10; row--)
        for (int x = column - 2; x <= column + 2; x++)
        {
            var anchor = new Point(x, row);
            if (!SolidAnchor(anchor)) continue;
            Vector2 center = anchor.ToWorldCoordinates();
            // The solid anchor itself limits how high the body can be pulled.
            // Allow room to steer across before falling back to the landing.
            float clearance = goal.Y - ((row + 1) * 16 + actor.height);
            if (clearance < 16 + Math.Abs(center.X - goal.X) * 1.5f) continue;
            Vector2 approach = center + new Vector2(0, 12 * Math.Sign(actor.Center.Y - center.Y));
            if (Vector2.DistanceSquared(actor.Center, center) > range * range ||
                !LocalTerrain.AllowsDryFall(actor, center, goal) ||
                !Collision.CanHitLine(actor.Center, 1, 1, approach, 1, 1) ||
                !ClearHookLine(actor.MountedCenter, center, anchor)) continue;
            step = new(goal, Motion.Grapple, Anchor: anchor);
            return true;
        }
        return false;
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

    private static bool TrySwim(Player actor, Vector2 goal, out Step step)
    {
        step = default;
        Vector2 from = actor.Bottom;
        string liquid = LocalTerrain.PlayerLiquid(actor);
        if (liquid is not ("dry" or "water") || Vector2.DistanceSquared(from, goal) > 128 * 128 ||
            !ClearSweep(actor, from, goal)) return false;
        bool water = liquid == "water";
        int samples = Math.Max(1, (int)MathF.Ceiling(Vector2.Distance(from, goal) / 8));
        for (int i = 1; i <= samples; i++)
        {
            Vector2 center = Vector2.Lerp(actor.Center, goal - new Vector2(0, actor.height / 2f), i / (float)samples);
            Point tile = center.ToTileCoordinates();
            if (!WorldGen.InWorld(tile.X, tile.Y, 2)) return false;
            Tile t = Main.tile[tile.X, tile.Y];
            if (t.LiquidAmount == 0) continue;
            if (t.LiquidType != LiquidID.Water) return false;
            water = true;
        }
        if (!water) return false;
        step = new(goal, Motion.Swim);
        return true;
    }

    private RouteProgress StartMode(DemoPlayerSystem demo, Player actor, Vector2 goal, Step mode)
    {
        if (!demo.CanTargetRouteX(actor, mode.Feet.X) ||
            mode.Motion == Motion.Grapple && !demo.CanTargetRouteX(actor, mode.Anchor.ToWorldCoordinates().X))
            return RecordBlocked(demo, actor.Bottom, goal, "invalid_step_target");
        demo.Stop();
        running = mode;
        inputSequence = demo.InputSequence;
        plannedGoal = goal;
        started = modeProgress = Main.GameUpdateCount;
        modePosition = actor.Bottom;
        modeDetached = modeLaunched = modeAttached = modeLeftGround = false;
        demo.RecordRoute("moving", mode.Motion.ToString(), goal, mode.Feet);
        return AdvanceMode(demo, actor, goal, mode, 10, 16);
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
        if (actor.dead || actor.gravDir != 1 || actor.mount.Active || actor.frozen || actor.stoned ||
            LocalTerrain.PlayerLiquid(actor) is not ("dry" or "water") ||
            actor.wet && step.Motion != Motion.Swim)
            return FinishMode(demo, feet, goal, "motion_conditions_changed");
        if (Vector2.DistanceSquared(goal, plannedGoal) > 48 * 48)
            return FinishMode(demo, feet, goal, null);
        if (now - modeProgress >= 75 || now - started >= 300)
            return FinishMode(demo, feet, goal, "motion_no_progress");

        bool grounded = LocalTerrain.Grounded(actor);
        modeLeftGround |= !grounded;
        bool near = Math.Abs(feet.X - goal.X) <= horizontal && Math.Abs(feet.Y - goal.Y) <= vertical;
        if (near && (step.Motion == Motion.Swim && actor.wet || grounded && !actor.pulley && actor.grapCount == 0))
            return FinishMode(demo, feet, goal, null, arrived: true);

        int steer = GroundNavigation.Steer(actor, step.Feet.X - feet.X, 4);
        switch (step.Motion)
        {
            case Motion.Rope:
                if (actor.pulley)
                {
                    modeAttached = true;
                    if (Math.Abs(feet.Y - step.Feet.Y) > 6)
                        demo.SetRouteInput(vertical: Math.Sign(step.Feet.Y - feet.Y));
                    else if (Math.Abs(step.Feet.Y - goal.Y) > vertical)
                        return FinishMode(demo, feet, goal, null);
                    else
                    {
                        int exit = Math.Sign(goal.X - feet.X);
                        demo.SetRouteInput(horizontal: exit == 0 ? actor.direction : exit);
                        modeDetached = true;
                    }
                }
                else if (modeDetached || modeAttached && Math.Abs(feet.Y - step.Feet.Y) <= 16)
                {
                    modeDetached = true;
                    if (grounded) return FinishMode(demo, feet, goal, null);
                    demo.SetRouteInput(horizontal: GroundNavigation.Steer(actor, goal.X - feet.X, 4));
                }
                else
                {
                    int row = (int)((actor.position.Y - 8) / 16);
                    if (!RopeAt(step.Anchor.X, row) || modeAttached)
                        return FinishMode(demo, feet, goal, "rope_contact_lost");
                    demo.SetRouteInput(horizontal: steer, vertical: Math.Abs(step.Feet.X - feet.X) <= 6
                        ? Math.Sign(step.Feet.Y - feet.Y) : 0);
                }
                break;
            case Motion.ExtraJump:
            case Motion.Flight:
                if (modeLeftGround && grounded) return FinishMode(demo, feet, goal, "landing_missed");
                bool launch = grounded && actor.releaseJump;
                bool rising = actor.jump > 0 && actor.velocity.Y < 0;
                bool extra = actor.velocity.Y >= 0 && feet.Y > step.Feet.Y + 4 && actor.releaseJump &&
                    NativeMotion.AvailableExtraJumps(actor) > 0;
                bool flight = step.Motion == Motion.Flight &&
                    (feet.Y > step.Feet.Y + 4 && NativeMotion.PropulsionTicks(actor) > 0 ||
                    actor.wingsLogic > 0 && actor.velocity.Y > 0 && Math.Abs(step.Feet.X - feet.X) > 4);
                bool rocketReady = actor.wingsLogic > 0 && actor.wingTime > 0 || actor.rocketRelease;
                demo.SetRouteInput(steer, jump: launch || rising || extra || flight && rocketReady, groundPress: launch);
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
                    if (nearAnchor && feet.Y <= Math.Min(goal.Y - 6, roofFeet + 4) && Math.Abs(feet.X - goal.X) <= 36)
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
                    return FinishMode(demo, feet, goal, null);
                demo.SetRouteInput(steer, feet.Y + 8 < goal.Y ? 1 : 0, jump: feet.Y > goal.Y + 4 &&
                    (actor.releaseJump || actor.jump > 0));
                break;
        }
        return RouteProgress.Moving;
    }

    private RouteProgress FinishMode(DemoPlayerSystem demo, Vector2 feet, Vector2 goal, string? reason, bool arrived = false)
    {
        demo.Stop();
        running = null;
        remaining.Clear();
        if (reason == null && !arrived) TrackProgress(feet, goal, completedStep: true);
        if (reason != null) return RecordBlocked(demo, feet, goal, reason);
        demo.RecordRoute(arrived ? "arrived" : "replanning", null, goal, feet);
        return arrived ? RouteProgress.Arrived : RouteProgress.Moving;
    }

    private void BrakeBeforeLanding(DemoPlayerSystem demo, Player actor, Vector2 landing)
    {
        float distance = landing.Y - actor.Bottom.Y;
        if (!fallBrakeIssued && actor.velocity.Y > 0 && distance > actor.velocity.Y + 2 &&
            distance <= actor.velocity.Y * 4 + 8 && actor.releaseJump && NativeMotion.AvailableExtraJumps(actor) > 0)
        {
            fallBrakeIssued = true;
            demo.SetRouteInput(jump: true);
        }
    }
}
