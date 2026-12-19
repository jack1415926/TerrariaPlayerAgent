using System;
using Microsoft.Xna.Framework;

namespace TerrariaPlayerAgent.Common;

// A sample from the authoritative player's own native jump update. Predictions
// describe dry ordinary movement and never write back to the Player.
internal readonly record struct NativeMotion(ulong Tick, int Generation, int HoldTicks, float JumpSpeed,
    float Gravity, float MaxFallSpeed, float GravityDirection, bool Wet, bool Mounted, bool SlowFall,
    float MaxRunSpeed, float Acceleration, float Slowdown)
{
    internal bool CanPredictJump => !SlowFall && HoldTicks > 0 && JumpSpeed > Gravity && Gravity > 0 &&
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
