using System;
using System.Reflection;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace TerrariaPlayerAgent.Common;

// A sample from the authoritative player's own native jump update. Predictions
// describe dry ordinary movement and never write back to the Player.
internal readonly record struct NativeMotion(ulong Tick, int Generation, int HoldTicks, float JumpSpeed,
    float Gravity, float MaxFallSpeed, float GravityDirection, bool Wet, int MountType, bool SlowFall,
    float MaxRunSpeed, float Acceleration, float Slowdown)
{
    private static readonly MethodInfo? HoverIgnoresFatigueMethod =
        typeof(Mount).GetMethod("DoesHoverIgnoresFatigue", BindingFlags.Instance | BindingFlags.NonPublic);

    internal static bool HasInfiniteFlight(Player actor) =>
        actor.empressBrooch && (actor.wingsLogic > 0 || actor.rocketBoots > 0) ||
        actor.mount.Active && actor.mount.CanHover() &&
            HoverIgnoresFatigueMethod?.Invoke(actor.mount, null) is true;

    internal static bool CanFlyMount(Player actor) =>
        actor.mount.Active && !actor.mount.Cart && (actor.mount.CanFly() || actor.mount.CanHover());

    internal static bool CanHoverMount(Player actor) =>
        actor.mount.Active && !actor.mount.Cart && actor.mount.CanHover();

    // Reads real runtime wing/rocket/flying-mount flight ticks without capping to a single vanilla item.
    // When rocket boots are paired with wings, Player.Update converts rocketTime * 6 into bonus wingTime;
    // standalone rocket boots consume 1 unit per 10-tick thrust period.
    internal static int PropulsionTicks(Player actor)
    {
        if (HasInfiniteFlight(actor)) return 600;
        if (actor.mount.Active)
            return !actor.mount.Cart && (actor.mount.CanFly() || actor.mount.CanHover())
                ? Math.Max(0, actor.mount.FlyTime)
                : 0;
        int wing = actor.wingsLogic > 0 ? Math.Max(0, (int)MathF.Ceiling(actor.wingTime)) : 0;
        int rocket = actor.rocketBoots > 0 ? Math.Max(0, actor.rocketTime) * (actor.wingsLogic > 0 ? 6 : 10) : 0;
        return wing + rocket;
    }

    internal static int MaxPropulsionTicks(Player actor)
    {
        if (HasInfiniteFlight(actor)) return 600;
        if (actor.mount.Active)
        {
            if (actor.mount.Cart || Mount.mounts == null || actor.mount.Type < MountID.Rudolph || actor.mount.Type >= Mount.mounts.Length)
                return 0;
            return Math.Max(0, Mount.mounts[actor.mount.Type].flightTimeMax);
        }
        int wing = actor.wingsLogic > 0 ? Math.Max(0, actor.wingTimeMax) : 0;
        int rocket = actor.rocketBoots > 0 ? Math.Max(0, actor.rocketTimeMax) * (actor.wingsLogic > 0 ? 6 : 10) : 0;
        return wing + rocket;
    }

    internal static bool CanBrakeFallInAir(Player actor) =>
        AvailableExtraJumps(actor) > 0 || PropulsionTicks(actor) > 0 || actor.wingsLogic > 0 || actor.slowFall;

    internal static int AvailableExtraJumps(Player actor)
    {
        if (actor.blockExtraJumps || ExtraJumpLoader.OrderedJumps is not { } jumps ||
            actor.ExtraJumps.Length < ExtraJumpLoader.ExtraJumpCount) return 0;
        int count = 0;
        foreach (ExtraJump jump in jumps)
            if (actor.GetJumpState(jump).Available && jump.CanStart(actor) &&
                PlayerLoader.CanStartExtraJump(jump, actor)) count++;
        return count;
    }

    internal float ExtraRise(Player actor, bool firstOnly = false)
    {
        if (!CanPredictJump || actor.blockExtraJumps || ExtraJumpLoader.OrderedJumps is not { } jumps ||
            actor.ExtraJumps.Length < ExtraJumpLoader.ExtraJumpCount) return 0;
        float rise = 0;
        foreach (ExtraJump jump in jumps)
        {
            if (!actor.GetJumpState(jump).Available || !jump.CanStart(actor) ||
                !PlayerLoader.CanStartExtraJump(jump, actor)) continue;
            float multiplier = jump.GetDurationMultiplier(actor);
            PlayerLoader.ModifyExtraJumpDurationMultiplier(jump, actor, ref multiplier);
            if (float.IsFinite(multiplier) && multiplier >= 0)
                rise += PeakRise(Math.Clamp((int)(HoldTicks * multiplier), 0, 119) + 1);
            if (firstOnly) break;
        }
        return rise;
    }

    internal bool CanPredictJump => (MountType < 0 || !IsCartMount(MountType)) && !SlowFall && HoldTicks > 0 && JumpSpeed > Gravity && Gravity > 0 &&
        float.IsFinite(JumpSpeed) && float.IsFinite(Gravity);

    private static bool IsCartMount(int type) =>
        type >= 0 && type < Terraria.ID.MountID.Sets.Cart.Length && Terraria.ID.MountID.Sets.Cart[type];

    internal int MaximumPress => Math.Clamp(HoldTicks, 1, 119) + 1;
    internal bool JumpFits(float rise, int ticks) => PeakRise(ticks) >= rise;

    internal float PeakRise(int ticks)
    {
        float launch = JumpSpeed - Gravity;
        double coast = Math.Floor(launch / Gravity);
        return (float)(launch * ticks + coast * (launch - Gravity * (coast + 1) / 2));
    }

    internal int PressForRise(float rise)
    {
        int lo = 1, hi = MaximumPress;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (JumpFits(rise + 4, mid)) hi = mid;
            else lo = mid + 1;
        }
        return lo;
    }

    internal int LandingTicks(float rise, int press)
    {
        float y = 0, vy = 0;
        for (int tick = 1; tick <= 240; tick++)
        {
            vy = JumpVelocity(vy, tick, press);
            y += vy;
            if (vy > 0 && y >= -rise) return tick;
        }
        return 240;
    }

    internal float JumpVelocity(float previous, int tick, int press) =>
        Math.Min((tick <= press ? -JumpSpeed : previous) + Gravity, MaxFallSpeed > 0 ? MaxFallSpeed : 10);

    internal float ForwardDistance(float velocity, int ticks)
    {
        float distance = 0;
        for (int i = 0; i < ticks; i++)
        {
            if (velocity < MaxRunSpeed) velocity = Math.Min(MaxRunSpeed, velocity + Acceleration);
            distance += velocity;
        }
        return distance;
    }
}
