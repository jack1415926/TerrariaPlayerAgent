using System;

namespace TerrariaPlayerAgent.Common;

internal sealed class FollowMovement
{
    internal const float ChaseDistance = 64;
    internal const float SettleDistance = 40;
    private const ulong TurnConfirmationTicks = 12;
    private bool chasing;
    private int direction;
    private ulong? turnStarted;

    internal bool ShouldChase(float distance, bool clear, bool returning)
    {
        if (returning) return !clear || distance > SettleDistance;
        chasing = !clear || distance > (chasing ? SettleDistance : ChaseDistance);
        if (!chasing) turnStarted = null;
        return chasing;
    }

    internal bool AllowDirection(int requested, ulong tick, bool returning)
    {
        if (returning || direction == 0 || requested == direction)
        {
            direction = requested;
            turnStarted = null;
            return true;
        }

        turnStarted ??= tick;
        if (tick - turnStarted.Value < TurnConfirmationTicks) return false;
        direction = requested;
        turnStarted = null;
        return true;
    }

    internal void Clear()
    {
        chasing = false;
        direction = 0;
        turnStarted = null;
    }
}
