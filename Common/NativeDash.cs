using System;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace TerrariaPlayerAgent.Common;

// Observes native Player.DashMovement and drives genuine double-tap directional inputs
// without modifying position/velocity directly or hardcoding one accessory's stats.
internal sealed class NativeDash : ModSystem
{
    internal readonly record struct DashProfile(
        int Generation,
        int DashType,
        float PeakSpeed,
        int ActiveTicks,
        int CooldownTicks,
        float ObservedDisplacement,
        int Samples,
        ulong LastTick);

    private DashProfile? profile;
    private bool trackingActive;
    private int trackingDashType;
    private int trackingGeneration;
    private float trackingStartX;
    private float trackingPeakSpeed;
    private int trackingActiveTicks;
    private int trackingCooldownPeak;
    private bool trackingCooldown;

    public override void Load() => On_Player.DashMovement += ObserveDashMovement;
    public override void Unload() => On_Player.DashMovement -= ObserveDashMovement;

    private void ObserveDashMovement(On_Player.orig_DashMovement orig, Player player)
    {
        bool watch = !player.dead && NativeCombat.IsAuthoritativeActor(player);
        int delayBefore = watch ? player.dashDelay : 0;
        float xBefore = watch ? player.position.X : 0;
        orig(player);
        if (!watch) return;

        int gen = ModContent.GetInstance<DemoPlayerSystem>().ActorGeneration;
        int dashType = player.dash > 0 ? player.dash : player.dashType;

        if (delayBefore == 0 && player.dashDelay < 0)
        {
            trackingActive = true;
            trackingCooldown = false;
            trackingDashType = dashType;
            trackingGeneration = gen;
            trackingStartX = xBefore;
            trackingPeakSpeed = Math.Abs(player.velocity.X);
            trackingActiveTicks = 1;
            trackingCooldownPeak = 0;
            RecordSample();
        }
        else if (trackingActive)
        {
            if (gen != trackingGeneration || dashType != trackingDashType)
            {
                trackingActive = trackingCooldown = false;
                return;
            }
            if (player.dashDelay < 0)
            {
                trackingActiveTicks++;
                trackingPeakSpeed = Math.Max(trackingPeakSpeed, Math.Abs(player.velocity.X));
            }
            else if (player.dashDelay > 0)
            {
                if (!trackingCooldown)
                {
                    trackingCooldown = true;
                    trackingCooldownPeak = player.dashDelay;
                    RecordSample();
                }
                else
                {
                    trackingCooldownPeak = Math.Max(trackingCooldownPeak, player.dashDelay);
                }
            }
            else
            {
                trackingActive = trackingCooldown = false;
                RecordSample();
            }
        }
    }

    private void RecordSample()
    {
        float displacement = ModContent.GetInstance<DemoPlayerSystem>().Actor is { } actor
            ? Math.Abs(actor.position.X - trackingStartX)
            : 0f;
        int prevSamples = profile is { } p && p.Generation == trackingGeneration && p.DashType == trackingDashType
            ? p.Samples : 0;
        float peak = prevSamples > 0
            ? MathHelper.Lerp(profile!.Value.PeakSpeed, trackingPeakSpeed, 0.5f)
            : trackingPeakSpeed;
        int activeTicks = trackingActiveTicks > 1 ? trackingActiveTicks : (prevSamples > 0 ? profile!.Value.ActiveTicks : 14);
        int cooldownTicks = trackingCooldownPeak > 0 ? trackingCooldownPeak : (prevSamples > 0 ? profile!.Value.CooldownTicks : 25);
        float dist = displacement > 16f ? displacement : (prevSamples > 0 ? profile!.Value.ObservedDisplacement : peak * 8f);
        profile = new DashProfile(
            trackingGeneration, trackingDashType, peak, activeTicks, cooldownTicks, dist,
            prevSamples + 1, Main.GameUpdateCount);
    }

    internal void Reset()
    {
        profile = null;
        trackingActive = trackingCooldown = false;
    }

    internal static bool HasDash(Player actor) =>
        actor is { dead: false } && actor.dashType > 0;

    internal static bool IsDashing(Player actor) =>
        actor is { dead: false } && (actor.dashDelay < 0 || actor.eocDash > 0 || actor.solarDashing);

    // Shield of Cthulhu (dashType 2) and Solar Flare Armor (dashType 3) deal native collision damage.
    internal static bool DealsContactDamage(Player actor) =>
        actor.dashType is 2 or 3 || actor.dash is 2 or 3 || actor.eocDash > 0 || actor.solarDashing;

    internal static bool CanStartNow(Player actor) =>
        HasDash(actor) &&
        actor.dashDelay == 0 &&
        !actor.mount.Active &&
        !actor.pulley &&
        actor.grapCount == 0 &&
        !actor.frozen &&
        !actor.webbed &&
        !actor.stoned &&
        !actor.tongued &&
        actor.gravDir == 1;

    internal DashProfile? CurrentProfile(Player actor, int generation) =>
        profile is { } p && p.Generation == generation && p.DashType == actor.dashType ? p : null;

    internal float EstimateSpeed(Player actor, int generation)
    {
        if (CurrentProfile(actor, generation) is { PeakSpeed: > 2f } sampled)
            return sampled.PeakSpeed;
        float runBase = Math.Max(actor.maxRunSpeed, actor.accRunSpeed);
        return Math.Max(10f, runBase * 1.8f);
    }

    internal float EstimateReach(Player actor, int generation)
    {
        if (CurrentProfile(actor, generation) is { ObservedDisplacement: > 24f } sampled)
            return Math.Clamp(sampled.ObservedDisplacement, 48f, 320f);
        return Math.Clamp(EstimateSpeed(actor, generation) * 8.5f, 64f, 224f);
    }

    internal bool CanDashSafely(Player actor, int direction, int generation, bool combatAllowed, int? protectedNpc = null)
    {
        if (direction == 0 || !CanStartNow(actor)) return false;
        if (!DealsContactDamage(actor)) return true;
        if (combatAllowed && !protectedNpc.HasValue) return true;
        return !HasRestrictedNpcInCorridor(actor, direction, EstimateReach(actor, generation), !combatAllowed, protectedNpc);
    }

    internal static bool HasRestrictedNpcInCorridor(Player actor, int direction, float distance,
        bool forbidAllDamage, int? protectedNpc)
    {
        float x = direction > 0 ? actor.position.X : actor.position.X - distance;
        var corridor = new Rectangle(
            (int)(x - 8),
            (int)(actor.position.Y - 8),
            (int)(actor.width + distance + 16),
            actor.height + 16);
        for (int i = 0; i < Main.maxNPCs; i++)
        {
            NPC npc = Main.npc[i];
            if (npc == null || !npc.active || npc.dontTakeDamage || npc.friendly || npc.life <= 0) continue;
            if (!forbidAllDamage && protectedNpc.HasValue && npc.netID != protectedNpc.Value &&
                !(protectedNpc.Value == NPCID.TargetDummy && npc.type == NPCID.TargetDummy))
                continue;
            if (corridor.Intersects(npc.getRect()))
                return true;
        }
        return false;
    }

    // Computes genuine native directional key states (press -> release -> press) to trigger
    // DoCommonDashHandle / doubleTapCardinalTimer without writing velocity or position.
    internal static void ApplyDoubleTapInput(Player actor, int direction)
    {
        if (direction > 0)
        {
            // If dashTime > 0 and releaseRight is true, pressing right triggers dash immediately.
            // If releaseRight is true and dashTime <= 0, pressing right sets dashTime = 15.
            // If releaseRight is false, release right for 1 tick so Player.Update sets releaseRight = true.
            actor.controlLeft = false;
            actor.controlRight = actor.releaseRight;
        }
        else if (direction < 0)
        {
            actor.controlRight = false;
            actor.controlLeft = actor.releaseLeft;
        }
    }

    internal object Snapshot(Player actor, int generation)
    {
        var sampled = CurrentProfile(actor, generation);
        return new
        {
            available = HasDash(actor),
            ready = CanStartNow(actor),
            dashing = IsDashing(actor),
            dashType = actor.dashType,
            dashDelay = actor.dashDelay,
            dashTime = actor.dashTime,
            dealsContactDamage = DealsContactDamage(actor),
            sampledSpeed = sampled?.PeakSpeed,
            sampledDuration = sampled?.ActiveTicks,
            sampledCooldown = sampled?.CooldownTicks,
            sampledDisplacement = sampled?.ObservedDisplacement,
            samples = sampled?.Samples ?? 0
        };
    }
}
