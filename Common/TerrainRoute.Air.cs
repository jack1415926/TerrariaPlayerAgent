using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Terraria;

namespace TerrariaPlayerAgent.Common;

internal sealed partial class TerrainRoute
{
    // Air states use velocity bands instead of a per-tick simulation. Resources
    // remain part of the graph key until an edge reaches a real contact state.
    private readonly record struct AirState(int Jumps, int Fuel, sbyte Horizontal, sbyte Vertical, Point Anchor = default,
        bool BoostUsed = false)
    {
        internal static AirState Observe(Player actor) => new(NativeMotion.AvailableExtraJumps(actor),
            NativeMotion.PropulsionTicks(actor), Band(actor.velocity.X), Band(actor.velocity.Y));

        private static sbyte Band(float speed) => (sbyte)Math.Clamp(MathF.Round(speed / 2), -16, 16);
    }

    private int airStartJumps;

    private static bool IsAirMotion(Motion motion) => motion is
        Motion.AirLaunch or Motion.AirBoost or Motion.HookAttach or Motion.HookRelease;

    private static IEnumerable<Step?> AirEntries(Player actor, Node from, Capabilities capabilities)
    {
        if (capabilities.HookRange <= 0 || capabilities.Motion is not { CanPredictJump: true } sample) yield break;
        if (from.Contact == Contact.Ground)
        {
            float reach = sample.PeakRise(sample.MaximumPress) - 12;
            foreach (int rise in AirHeights)
            {
                yield return null;
                Vector2 checkpoint = from.Feet - new Vector2(0, rise);
                if (reach < rise || !ClearSweep(actor, from.Feet, checkpoint)) continue;
                yield return new Step(checkpoint, Motion.AirLaunch, sample.PressForRise(rise + 12), End: Contact.Air,
                    Air: new AirState(capabilities.Jumps, capabilities.Fuel, 0, -2));
            }
        }
        else if (from.Contact == Contact.Air && from.Air.Vertical >= 0 && from.Air.Jumps > 0 &&
            !from.Air.BoostUsed && capabilities.NextExtraRise >= AirHeights[0] + 12)
        {
            Vector2 checkpoint = from.Feet - new Vector2(0, AirHeights[0]);
            yield return null;
            if (ClearSweep(actor, from.Feet, checkpoint))
                yield return new Step(checkpoint, Motion.AirBoost, End: Contact.Air,
                    Air: from.Air with { Jumps = from.Air.Jumps - 1, Vertical = -2, BoostUsed = true });
        }
    }

    private static readonly int[] AirHeights = [32, 64, 88];

    private static Vector2 HookFeet(Player actor, Point anchor) =>
        new(anchor.X * 16 + 8, (anchor.Y + 1) * 16 + actor.height + 2);

    private static bool CanAimHook(Player actor, Vector2 feet, Point anchor, float range)
    {
        if (range <= 0 || !SolidAnchor(anchor)) return false;
        Vector2 center = anchor.ToWorldCoordinates();
        Vector2 body = feet - new Vector2(0, actor.height / 2f);
        Vector2 hookOrigin = body + actor.MountedCenter - actor.Center;
        Vector2 approach = center + new Vector2(0, 12 * Math.Sign(body.Y - center.Y));
        return Vector2.DistanceSquared(body, center) <= range * range &&
            Collision.CanHitLine(body, 1, 1, approach, 1, 1) && ClearHookLine(hookOrigin, center, anchor);
    }

    private static bool CanReleaseAt(Player actor, Vector2 from, Point anchor, Vector2 to)
    {
        float width = Math.Abs(to.X - from.X);
        float anchorX = anchor.ToWorldCoordinates().X;
        // Detaching preserves the native pull velocity. Leave a body-width
        // corridor beside the anchor so that momentum cannot carry the
        // actor onto the solid anchor instead of the intended platform.
        bool besideAnchor = Math.Abs(to.X - anchorX) >= actor.width / 2f + 8;
        return besideAnchor && width <= 36 && to.Y >= from.Y + 6 &&
            LocalTerrain.AllowsDryFall(actor, anchor.ToWorldCoordinates(), to) &&
            ClearSweep(actor, from, new(to.X, from.Y)) && ClearSweep(actor, new(to.X, from.Y), to);
    }

    private static bool CanStartAirMotion(DemoPlayerSystem demo, Player actor, NativeMotion? motion, Node from, Step step)
    {
        if (!demo.CanTargetRouteX(actor, step.Feet.X) || actor.wet || actor.mount.Active ||
            actor.gravDir != 1 || actor.frozen || actor.webbed || actor.stoned) return false;
        switch (step.Motion)
        {
            case Motion.AirLaunch:
                return from.Contact == Contact.Ground && motion is { CanPredictJump: true } sample &&
                    sample.JumpFits(from.Feet.Y - step.Feet.Y, step.Press) &&
                    NativeGrapple.Range(actor) > 0 && ClearSweep(actor, from.Feet, step.Feet);
            case Motion.AirBoost:
                return from.Contact == Contact.Air && actor.velocity.Y >= 0 &&
                    from.Air.Jumps > step.Air.Jumps && motion is { } boost && NativeGrapple.Range(actor) > 0 &&
                    boost.ExtraRise(actor, firstOnly: true) >= from.Feet.Y - step.Feet.Y + 8 &&
                    ClearSweep(actor, from.Feet, step.Feet);
            case Motion.HookAttach:
                return from.Contact == Contact.Air && actor.grapCount == 0 &&
                    demo.CanTargetRouteX(actor, step.Anchor.ToWorldCoordinates().X) &&
                    CanAimHook(actor, from.Feet, step.Anchor, NativeGrapple.Range(actor));
            case Motion.HookRelease:
                return from.Contact == Contact.Hook && from.Air.Anchor == step.Anchor &&
                    demo.IsHookAttachedAt(step.Anchor) && ProbeContact(actor, step.Feet) == Contact.Ground &&
                    CanReleaseAt(actor, from.Feet, step.Anchor, step.Feet);
            default:
                return false;
        }
    }

    private RouteProgress AdvanceAirMode(DemoPlayerSystem demo, Player actor, Vector2 goal, Step step,
        float horizontal, float vertical)
    {
        Vector2 feet = actor.Bottom;
        ulong now = Main.GameUpdateCount;
        bool grounded = LocalTerrain.Grounded(actor);
        modeLeftGround |= !grounded;
        int steer = GroundNavigation.Steer(actor, step.Feet.X - feet.X, 4);
        if (step.Motion is Motion.AirLaunch or Motion.AirBoost)
        {
            bool boost = step.Motion == Motion.AirBoost;
            if (modeLeftGround && grounded) return FinishMode(demo, feet, goal, "air_checkpoint_missed");
            if (modeLaunched && modeLeftGround && feet.Y <= step.Feet.Y + 4 && Math.Abs(feet.X - step.Feet.X) <= 12 &&
                (!boost || NativeMotion.AvailableExtraJumps(actor) < airStartJumps))
                return ContinueAirMode(demo, actor, goal, Contact.Air, step, horizontal, vertical);
            if (!modeLaunched && actor.releaseJump)
            {
                if (boost && (actor.velocity.Y < 0 || NativeMotion.AvailableExtraJumps(actor) == 0))
                    return FinishMode(demo, feet, goal, "air_resource_changed");
                modeLaunched = true;
                modeDetachTick = now;
                demo.SetRouteInput(steer, jump: true, groundPress: !boost);
            }
            else if (modeLaunched)
            {
                bool hold = actor.jump > 0 && actor.velocity.Y < 0 &&
                    (boost || now - modeDetachTick < (ulong)step.Press);
                if (!hold && now - modeDetachTick > 18)
                    return FinishMode(demo, feet, goal, "air_checkpoint_missed");
                demo.SetRouteInput(steer, jump: hold);
            }
            return RouteProgress.Moving;
        }

        if (step.Motion == Motion.HookAttach)
        {
            if (!SolidAnchor(step.Anchor) || NativeGrapple.Range(actor) <= 0)
                return FinishMode(demo, feet, goal, "grapple_target_changed");
            if (!modeLaunched)
            {
                modeLaunched = true;
                demo.SetRouteInput(hook: step.Anchor.ToWorldCoordinates());
            }
            else if (actor.grapCount > 0)
            {
                if (!demo.IsHookAttachedAt(step.Anchor))
                    return FinishMode(demo, feet, goal, "grapple_unexpected_anchor");
                modeAttached = true;
                if (feet.Y <= step.Feet.Y + 8 &&
                    Vector2.DistanceSquared(actor.Center, step.Anchor.ToWorldCoordinates()) <= 42 * 42 &&
                    remaining.TryPeek(out Step release) && release.Motion == Motion.HookRelease &&
                    CanReleaseAt(actor, feet, step.Anchor, release.Feet))
                    return ContinueAirMode(demo, actor, goal, Contact.Hook, step, horizontal, vertical);
            }
            else if (modeAttached || !demo.HasRouteHook)
                return FinishMode(demo, feet, goal, modeAttached ? "grapple_contact_lost" : "grapple_shot_missing");
            return RouteProgress.Moving;
        }

        if (!modeDetached)
        {
            if (!demo.IsHookAttachedAt(step.Anchor))
                return FinishMode(demo, feet, goal, "grapple_contact_lost");
            demo.ReleaseRouteHook();
            modeDetached = true;
        }
        else if (grounded)
        {
            if (!Near(feet, step.Feet, 10, 8)) return FinishMode(demo, feet, goal, "grapple_landing_missed");
            return FinishMode(demo, feet, goal, null, arrived: Near(feet, goal, horizontal, vertical));
        }
        demo.SetRouteInput(steer);
        return RouteProgress.Moving;
    }

    private RouteProgress ContinueAirMode(DemoPlayerSystem demo, Player actor, Vector2 goal, Contact contact,
        Step completed, float horizontal, float vertical)
    {
        AirState live = AirState.Observe(actor) with { Anchor = completed.Anchor };
        var from = new Node(actor.Bottom, contact, live);
        if (!remaining.TryPeek(out Step next) || !IsAirMotion(next.Motion) ||
            !CanStartAirMotion(demo, actor, demo.CurrentMotion(actor), from, next))
            return FinishMode(demo, actor.Bottom, goal, "air_transition_changed");
        // All intermediate steps are still owned by this route. In particular,
        // the native hook must survive the handoff from attachment to release.
        return StartMode(demo, actor, goal, next, horizontal, vertical);
    }
}
