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
        motion is Motion.Rope or Motion.ExtraJump or Motion.Grapple or Motion.Flight or Motion.Swim;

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
        bool glide = capabilities.Glide && rise < 0;
        if (fuel == 0 && !glide || rise > motion.PeakRise(motion.MaximumPress) + fuel * motion.JumpSpeed)
            return false;
        int budget = Math.Min(240, motion.LandingTicks(rise < 0 ? rise : 0, motion.MaximumPress) + fuel);
        float velocity = from == actor.Bottom ? actor.velocity.X * Math.Sign(dx) : 0;
        if (motion.ForwardDistance(velocity, budget) + 8 < Math.Abs(dx)) return false;
        float crossing = Math.Min(from.Y, goal.Y) - 8;
        return LocalTerrain.AllowsDryFall(actor, from, goal) &&
            ClearSweep(actor, from, new(from.X, crossing)) &&
            ClearSweep(actor, new(from.X, crossing), new(goal.X, crossing)) &&
            ClearSweep(actor, new(goal.X, crossing), goal);
    }

    private static bool TryRope(Player actor, NativeMotion? motion, Node from, Vector2 goal, Contact end, out Step step)
    {
        step = default;
        if (from.Contact == Contact.Water || end == Contact.Water || actor.frozen || actor.webbed ||
            actor.stoned || actor.tongued || from.Contact != Contact.Rope && actor.ropeCount > 0) return false;
        Vector2 feet = from.Feet;
        float delta = goal.Y - feet.Y;
        if (Math.Abs(delta) > 192 || from.Contact != Contact.Rope && Math.Abs(delta) < 24) return false;
        int row = (int)((feet.Y - actor.height - 8) / 16);
        int column = (int)(feet.X / 16);
        int reach = from.Contact == Contact.Ground ? 2 : 0;
        for (int offset = 0; offset <= reach; offset++)
        for (int side = offset == 0 ? 1 : -1; side <= 1; side += 2)
        {
            int x = column + offset * side;
            float centerX = x * 16 + 8;
            if (!RopeAt(x, row) || Math.Abs(goal.X - centerX) > 48) continue;
            if (Math.Abs(centerX - feet.X) > 4 && from.Contact != Contact.Rope &&
                (from.Contact != Contact.Ground || !CanWalkStraight(actor, feet, centerX - feet.X))) continue;
            int targetRow = (int)((goal.Y - actor.height - 8) / 16);
            int direction = Math.Sign(targetRow - row);
            int current = row;
            while (current != targetRow && RopeAt(x, current + direction))
            {
                float nextY = feet.Y + (current + direction - row) * 16;
                if (!ClearBody(actor, new(centerX, nextY))) break;
                current += direction;
            }
            if (end == Contact.Rope && current != targetRow) continue;
            float exitY = current == targetRow ? goal.Y : feet.Y + (current - row) * 16;
            int press = 0;
            if (end == Contact.Ground)
            {
                if (Math.Abs(current - targetRow) > 1) continue;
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

    private static IEnumerable<Step?> GrappleEdges(Player actor, Vector2 from, Vector2 goal, float range)
    {
        if (range <= 0 || Math.Abs(from.Y - goal.Y) < 24 || actor.grapCount != 0 ||
            Vector2.DistanceSquared(from, goal) > (range + 128) * (range + 128)) yield break;
        Vector2 bodyCenter = from - new Vector2(0, actor.height / 2f);
        Vector2 hookOrigin = bodyCenter + actor.MountedCenter - actor.Center;
        int column = (int)(goal.X / 16);
        int goalRow = (int)(goal.Y / 16);
        for (int row = goalRow - 4; row >= goalRow - 10; row--)
        for (int x = column - 2; x <= column + 2; x++)
        {
            yield return null;
            var anchor = new Point(x, row);
            if (!SolidAnchor(anchor)) continue;
            Vector2 center = anchor.ToWorldCoordinates();
            float clearance = goal.Y - ((row + 1) * 16 + actor.height);
            if (clearance < 16 + Math.Abs(center.X - goal.X) * 1.5f) continue;
            Vector2 approach = center + new Vector2(0, 12 * Math.Sign(bodyCenter.Y - center.Y));
            if (Vector2.DistanceSquared(bodyCenter, center) > range * range ||
                !LocalTerrain.AllowsDryFall(actor, center, goal) ||
                !Collision.CanHitLine(bodyCenter, 1, 1, approach, 1, 1) ||
                !ClearHookLine(hookOrigin, center, anchor)) continue;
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

    private static bool TrySwim(Player actor, Node from, Vector2 goal, Contact end, bool canSwimUp, out Step step)
    {
        step = default;
        if (from.Contact == Contact.Rope || Vector2.DistanceSquared(from.Feet, goal) > 128 * 128 ||
            goal.Y < from.Feet.Y - 4 && !canSwimUp || !ClearSweep(actor, from.Feet, goal)) return false;
        bool water = from.Contact == Contact.Water;
        int samples = Math.Max(1, (int)MathF.Ceiling(Vector2.Distance(from.Feet, goal) / 8));
        for (int i = 1; i <= samples; i++)
        {
            Vector2 center = Vector2.Lerp(from.Feet, goal, i / (float)samples) - new Vector2(0, actor.height / 2f);
            Point tile = center.ToTileCoordinates();
            if (!WorldGen.InWorld(tile.X, tile.Y, 2)) return false;
            Tile t = Main.tile[tile.X, tile.Y];
            if (t.LiquidAmount == 0) continue;
            if (t.LiquidType != LiquidID.Water) return false;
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
        demo.Stop();
        running = mode;
        inputSequence = demo.InputSequence;
        plannedGoal = goal;
        started = modeProgress = Main.GameUpdateCount;
        modePosition = actor.Bottom;
        modeDetached = modeLaunched = modeAttached = modeLeftGround = false;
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
        if (actor.dead || actor.gravDir != 1 || actor.mount.Active || actor.frozen || actor.stoned ||
            LocalTerrain.PlayerLiquid(actor) is not ("dry" or "water") ||
            actor.wet && step.Motion != Motion.Swim)
            return FinishMode(demo, feet, goal, "motion_conditions_changed");
        if (now - modeProgress >= 75 || now - started >= 300)
            return FinishMode(demo, feet, goal, "motion_no_progress");

        bool grounded = LocalTerrain.Grounded(actor);
        modeLeftGround |= !grounded;
        bool landed = grounded && !actor.pulley && actor.grapCount == 0;
        bool atEndpoint = step.End switch
        {
            Contact.Rope => actor.pulley && Near(feet, step.Feet, 8, 6),
            Contact.Water => actor.wet && Near(feet, step.Feet, 8, 8),
            _ => landed && Near(feet, step.Feet, 10, 8)
        };
        if (atEndpoint && (step.Motion == Motion.Swim || modeLeftGround || modeAttached || modeDetached ||
            step.Motion == Motion.Rope && step.End == Contact.Rope))
            return FinishMode(demo, feet, goal, null,
                arrived: step.End != Contact.Rope && Near(feet, goal, horizontal, vertical));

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
                    if (!RopeAt(step.Anchor.X, row) || modeAttached)
                        return FinishMode(demo, feet, goal, "rope_contact_lost");
                    demo.SetRouteInput(horizontal: GroundNavigation.Steer(actor, ropeX - feet.X, 4),
                        vertical: Math.Abs(ropeX - feet.X) <= 6 ? Math.Sign(ropeTargetY - feet.Y) : 0);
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
                demo.SetRouteInput(steer, feet.Y + 8 < step.Feet.Y ? 1 : 0, jump: feet.Y > step.Feet.Y + 4 &&
                    (actor.releaseJump || actor.jump > 0));
                break;
        }
        return RouteProgress.Moving;
    }

    private RouteProgress FinishMode(DemoPlayerSystem demo, Vector2 feet, Vector2 goal, string? reason, bool arrived = false)
    {
        demo.Stop();
        inputSequence = demo.InputSequence;
        running = null;
        if (reason != null) return ReplanAfterFailure(demo, feet, goal, reason);
        landingReplans = 0;
        if (arrived) Clear();
        demo.RecordRoute(arrived ? "arrived" : "step_complete", null, goal, feet);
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
