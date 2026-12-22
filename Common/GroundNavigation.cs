using System;
using Terraria;

namespace TerrariaPlayerAgent.Common;

// Horizontal goals only: native movement/collision still owns the actual position.
internal sealed class GroundNavigation
{
    internal const float Tolerance = 8;
    internal bool Active { get; private set; }
    internal bool Failed => status is "blocked" or "timeout" or "unsupported";
    internal bool Bounded { get; private set; }
    internal bool MovingTarget => targetVelocity != 0;
    internal float HomeX { get; private set; }
    private float minX, maxX, targetX, targetVelocity, startX, endX;
    private string status = "idle", reason = "";
    private int sequence, inputTicks;
    private float tolerance = Tolerance;
    private ulong started, ended;

    internal void SetRange(Player player, int tiles)
    {
        Clear();
        if (tiles == 0) return;
        Bounded = true;
        HomeX = player.position.X;
        minX = Math.Max(16, HomeX - tiles * 16);
        maxX = Math.Min((Main.maxTilesX - 1) * 16 - player.width, HomeX + tiles * 16);
    }

    internal string? Validate(Player player, float x)
    {
        if (!float.IsFinite(x) || x < 16 || x > (Main.maxTilesX - 1) * 16 - player.width)
            return "Target X must be a finite world pixel coordinate inside the world.";
        if (Bounded && (x < minX || x > maxX)) return "target_outside_activity_range";
        return null;
    }

    internal void Start(Player player, float x, float arrivalTolerance = Tolerance, float velocity = 0)
    {
        sequence++;
        Extend(x, velocity);
        startX = player.position.X;
        tolerance = arrivalTolerance;
        started = Main.GameUpdateCount;
        inputTicks = 0;
        Active = true;
        status = "moving";
        reason = "";
    }

    internal void Extend(float x, float velocity)
    {
        targetX = x;
        targetVelocity = velocity;
    }

    internal void Finish(string outcome, string detail, float positionX)
    {
        Active = false;
        targetVelocity = 0;
        ended = Main.GameUpdateCount;
        endX = positionX;
        status = outcome;
        reason = detail;
    }

    internal void Cancel(float? positionX)
    {
        if (Active) Finish("cancelled", "input_cancelled", positionX ?? startX);
    }

    internal void Clear()
    {
        Active = Bounded = false;
        HomeX = minX = maxX = targetX = targetVelocity = startX = 0;
        status = "idle";
        reason = "";
        inputTicks = 0;
    }

    internal static float BrakingDistance(Player player, float speed) =>
        BrakingDistance(speed, player.runSlowdown);

    private static float BrakingDistance(float speed, float slowdown) =>
        speed * speed / (2 * Math.Max(0.05f, slowdown));

    internal static int Steer(Player player, float error, float tolerance)
        => Steer(error, tolerance, player.velocity.X, player.runSlowdown);

    internal static int Steer(float error, float tolerance, float velocity, float slowdown)
    {
        if (Math.Abs(error) <= tolerance) return 0;
        int direction = Math.Sign(error);
        return direction * velocity > 0 && Math.Abs(error) <= BrakingDistance(velocity, slowdown) + 4
            ? 0 : direction;
    }

    internal int Direction(Player player)
    {
        float error = targetX - player.position.X;
        if (MovingTarget)
        {
            int forward = Math.Sign(targetVelocity);
            float remaining = error * forward;
            float closingSpeed = (player.velocity.X - targetVelocity) * forward;
            // The waypoint advances even inside the normal stop tolerance.
            if (remaining <= 0 || closingSpeed >= 0 && remaining <= tolerance + BrakingDistance(player, closingSpeed))
                return 0;
            inputTicks++;
            return forward;
        }
        if (Math.Abs(error) <= tolerance)
        {
            if (Math.Abs(player.velocity.X) <= 0.15f && LocalTerrain.Grounded(player))
                Finish("arrived", "", player.position.X);
            return 0;
        }
        int direction = Steer(player, error, tolerance);
        if (direction != 0) inputTicks++;
        return direction;
    }

    internal bool AtOutwardBoundary(Player player, int direction, bool targetMove)
    {
        if (!Bounded || direction == 0) return false;
        if (player.position.X < minX && direction > 0 || player.position.X > maxX && direction < 0) return false;
        // A goal already brakes toward its validated target. Timed input needs an earlier fence.
        float margin = targetMove ? 1 : (player.velocity.X * direction > 0 ? BrakingDistance(player, player.velocity.X) : 0) + 4;
        return direction < 0 && player.position.X - minX <= margin ||
            direction > 0 && maxX - player.position.X <= margin;
    }

    internal object Snapshot(Player player) => new
    {
        active = Active, bounded = Bounded, homeX = Bounded ? (float?)HomeX : null,
        minX = Bounded ? (float?)minX : null, maxX = Bounded ? (float?)maxX : null,
        targetX = status != "idle" ? (float?)targetX : null, startX, sequence, status, reason,
        inputTicks, tolerancePixels = tolerance,
        elapsedTicks = status == "idle" ? 0 : (Active ? Main.GameUpdateCount : ended) - started,
        displacementX = status == "idle" ? 0 : (Active ? player.position.X : endX) - startX,
        outsideBounds = Bounded && (player.position.X < minX || player.position.X > maxX)
    };
}
