using System;
using Terraria;
using Terraria.ModLoader;

namespace TerrariaPlayerAgent.Common;

// A sample from the authoritative player's own native jump update. Predictions
// describe dry ordinary movement and never write back to the Player.
internal readonly record struct NativeMotion(ulong Tick, int Generation, int HoldTicks, float JumpSpeed,
    float Gravity, float MaxFallSpeed, float GravityDirection, bool Wet, int MountType, bool SlowFall,
    float MaxRunSpeed, float Acceleration, float Slowdown)
{
    // The rocket timer consumes one unit per native ten-tick thrust period.
    internal static int PropulsionTicks(Player actor) =>
        (actor.wingsLogic > 0 ? (int)Math.Clamp(actor.wingTime, 0, 240) : 0) +
        (actor.rocketBoots > 0 ? Math.Clamp(actor.rocketTime, 0, 24) * 10 : 0);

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

    internal bool CanPredictJump => MountType < 0 && !SlowFall && HoldTicks > 0 && JumpSpeed > Gravity && Gravity > 0 &&
        float.IsFinite(JumpSpeed) && float.IsFinite(Gravity);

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
            vy = tick <= press ? -JumpSpeed : vy;
            vy = Math.Min(vy + Gravity, MaxFallSpeed > 0 ? MaxFallSpeed : 10);
            y += vy;
            if (vy > 0 && y >= -rise) return tick;
        }
        return 240;
    }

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
