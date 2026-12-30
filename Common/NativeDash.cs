using System;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace TerrariaPlayerAgent.Common;

internal enum DashConfidence
{
    None,
    UnsampledEstimate,
    VerifiedSample,
    UnverifiedMod
}

internal enum DashContactDamageRisk
{
    None,
    KnownContactDamage,
    UnknownMechanism
}

internal enum DashSafetyStatus
{
    Safe,
    Unavailable,
    BlockedByObstacle,
    UnsafeLanding,
    BlockedByRestrictedNpc,
    UncertainUnverifiedRange,
    UncertainMechanism
}

// Observes native Player.DashMovement and drives genuine double-tap directional inputs
// without modifying position/velocity directly or hardcoding one accessory's stats.
internal sealed class NativeDash : ModSystem
{
    internal readonly record struct DashProfile(
        int Generation,
        int DashType,
        int EquipKey,
        int SpeedKey,
        float PeakSpeed,
        int ActiveTicks,
        int CooldownTicks,
        float ActiveDisplacement,
        float ObservedDisplacement,
        float MaxObservedDisplacement,
        int Samples,
        int CleanSamples,
        ulong LastTick);

    // Separates physical capability, safety inspection envelope, and confidence semantics.
    internal readonly record struct DashCapability(
        bool Available,
        bool Ready,
        int DashType,
        DashConfidence Confidence,
        DashContactDamageRisk ContactDamageRisk,
        float EstimatedSpeed,
        int EstimatedActiveTicks,
        int EstimatedCooldownTicks,
        float ActiveBurstReach,
        float EstimatedReach,
        float SafetyCorridorReach,
        bool Sampled)
    {
        internal bool IsUncertain => Confidence is DashConfidence.UnsampledEstimate or DashConfidence.UnverifiedMod
            || ContactDamageRisk == DashContactDamageRisk.UnknownMechanism;
    }

    internal readonly record struct DashSafetyAssessment(
        DashSafetyStatus Status,
        bool IsSafe,
        bool IsUncertain,
        float CheckedDistance,
        float RequiredSafetyDistance,
        string Reason);

    private DashProfile? profile;
    private bool trackingActive;
    private bool trackingCooldown;
    private bool trackingObstructed;
    private int trackingDashType;
    private int trackingGeneration;
    private int trackingEquipKey;
    private int trackingSpeedKey;
    private int trackingBaseSamples;
    private int trackingBaseCleanSamples;
    private float trackingStartX;
    private float trackingPeakSpeed;
    private int trackingActiveTicks;
    private float trackingActiveDisplacement;
    private int trackingCooldownPeak;

    public override void Load() => On_Player.DashMovement += ObserveDashMovement;
    public override void Unload() => On_Player.DashMovement -= ObserveDashMovement;

    private void ObserveDashMovement(On_Player.orig_DashMovement orig, Player player)
    {
        bool watch = !player.dead && NativeCombat.IsAuthoritativeActor(player);
        int delayBefore = watch ? player.dashDelay : 0;
        float xBefore = watch ? player.position.X : 0f;
        int equipBefore = watch ? ComputeEquipKey(player) : 0;
        int speedBefore = watch ? ComputeSpeedKey(player) : 0;

        orig(player);
        if (!watch) return;

        int gen = ModContent.GetInstance<DemoPlayerSystem>().ActorGeneration;
        int dashType = EffectiveDashType(player);

        if (delayBefore == 0 && player.dashDelay < 0)
        {
            var existing = MatchingProfile(gen, dashType, equipBefore, speedBefore, ignoreSpeed: false);
            trackingActive = true;
            trackingCooldown = false;
            trackingObstructed = false;
            trackingDashType = dashType;
            trackingGeneration = gen;
            trackingEquipKey = equipBefore;
            trackingSpeedKey = speedBefore;
            trackingBaseSamples = existing?.Samples ?? 0;
            trackingBaseCleanSamples = existing?.CleanSamples ?? 0;
            trackingStartX = xBefore;
            trackingPeakSpeed = Math.Abs(player.velocity.X);
            trackingActiveTicks = 1;
            trackingActiveDisplacement = Math.Abs(player.position.X - xBefore);
            trackingCooldownPeak = 0;
        }
        else if (trackingActive)
        {
            if (gen != trackingGeneration || dashType != trackingDashType || ComputeEquipKey(player) != trackingEquipKey)
            {
                trackingActive = trackingCooldown = false;
                return;
            }
            if (player.dashDelay < 0)
            {
                trackingActiveTicks++;
                float vx = Math.Abs(player.velocity.X);
                trackingPeakSpeed = Math.Max(trackingPeakSpeed, vx);
                trackingActiveDisplacement = Math.Abs(player.position.X - trackingStartX);
                if (trackingActiveTicks > 1 && vx < 1f)
                    trackingObstructed = true;
            }
            else if (player.dashDelay > 0)
            {
                if (!trackingCooldown)
                {
                    trackingCooldown = true;
                    trackingCooldownPeak = player.dashDelay;
                    trackingActiveDisplacement = Math.Abs(player.position.X - trackingStartX);
                    RecordSample(player, completed: false);
                }
                else
                {
                    trackingCooldownPeak = Math.Max(trackingCooldownPeak, player.dashDelay);
                }
            }
            else
            {
                trackingActive = trackingCooldown = false;
                RecordSample(player, completed: true);
            }
        }
    }

    private void RecordSample(Player actor, bool completed)
    {
        float displacement = Math.Abs(actor.position.X - trackingStartX);
        var prev = MatchingProfile(trackingGeneration, trackingDashType, trackingEquipKey, trackingSpeedKey, ignoreSpeed: true);

        float peak = prev is { Samples: > 0 } pPeak
            ? MathHelper.Lerp(pPeak.PeakSpeed, trackingPeakSpeed, 0.5f)
            : Math.Max(1f, trackingPeakSpeed);
        int activeTicks = trackingActiveTicks > 1
            ? trackingActiveTicks
            : (prev is { ActiveTicks: > 0 } pAct ? pAct.ActiveTicks : 14);
        int cooldownTicks = trackingCooldownPeak > 0
            ? trackingCooldownPeak
            : (prev is { CooldownTicks: > 0 } pCd ? pCd.CooldownTicks : 25);
        float activeDisp = trackingActiveDisplacement > 8f
            ? trackingActiveDisplacement
            : (prev is { ActiveDisplacement: > 8f } pAd ? pAd.ActiveDisplacement : peak * activeTicks * 0.85f);

        float kinematicEst = EstimateKinematicReach(peak, activeTicks, actor.maxRunSpeed, actor.accRunSpeed, actor.runSlowdown);
        int cleanSamples = trackingBaseCleanSamples;
        float observedDisp;
        float maxObservedDisp = prev?.MaxObservedDisplacement ?? 0f;

        if (completed && !trackingObstructed && displacement > 16f)
        {
            cleanSamples = trackingBaseCleanSamples + 1;
            observedDisp = prev is { CleanSamples: > 0 } pClean
                ? MathHelper.Lerp(pClean.ObservedDisplacement, displacement, 0.5f)
                : displacement;
            maxObservedDisp = Math.Max(maxObservedDisp, displacement);
        }
        else if (prev is { CleanSamples: > 0 } pPriorClean)
        {
            // Keep prior unobstructed displacement intact instead of shrinking on wall hits or provisional ticks.
            observedDisp = pPriorClean.ObservedDisplacement;
            maxObservedDisp = Math.Max(maxObservedDisp, displacement);
        }
        else
        {
            observedDisp = Math.Max(displacement, kinematicEst);
            maxObservedDisp = Math.Max(maxObservedDisp, displacement);
        }

        int samples = completed ? trackingBaseSamples + 1 : Math.Max(trackingBaseSamples, 1);
        profile = new DashProfile(
            trackingGeneration, trackingDashType, trackingEquipKey, trackingSpeedKey,
            peak, activeTicks, cooldownTicks, activeDisp, observedDisp, maxObservedDisp,
            samples, cleanSamples, Main.GameUpdateCount);
    }

    internal void Reset()
    {
        profile = null;
        trackingActive = trackingCooldown = trackingObstructed = false;
    }

    internal static int EffectiveDashType(Player actor) =>
        actor.dash > 0 ? actor.dash : actor.dashType;

    internal static bool IsKnownVanillaDashType(int dashType) =>
        dashType is 1 or 2 or 3 or 5;

    internal static bool HasDash(Player actor) =>
        actor is { dead: false } && EffectiveDashType(actor) > 0;

    internal static bool IsDashing(Player actor) =>
        actor is { dead: false } && (actor.dashDelay < 0 || actor.eocDash > 0 || actor.solarDashing);

    // Shield of Cthulhu (dashType 2) and Solar Flare Armor (dashType 3) deal native collision damage.
    internal static bool DealsContactDamage(Player actor) =>
        actor.dashType is 2 or 3 || actor.dash is 2 or 3 || actor.eocDash > 0 || actor.solarDashing;

    internal static DashContactDamageRisk GetContactDamageRisk(Player actor)
    {
        if (!HasDash(actor)) return DashContactDamageRisk.None;
        if (DealsContactDamage(actor)) return DashContactDamageRisk.KnownContactDamage;
        int dt = EffectiveDashType(actor);
        return IsKnownVanillaDashType(dt)
            ? DashContactDamageRisk.None
            : DashContactDamageRisk.UnknownMechanism;
    }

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

    private static int ComputeEquipKey(Player actor)
    {
        var hash = new HashCode();
        hash.Add(EffectiveDashType(actor));
        hash.Add(actor.wingsLogic);
        hash.Add(actor.mount.Active ? actor.mount.Type : -1);
        int equipCount = Math.Min(10, actor.armor?.Length ?? 0);
        for (int i = 0; i < equipCount; i++)
        {
            Item? item = actor.armor![i];
            if (item != null && !item.IsAir)
            {
                hash.Add(item.type);
                hash.Add(item.prefix);
            }
            else hash.Add(0);
        }
        return hash.ToHashCode();
    }

    private static int ComputeSpeedKey(Player actor)
    {
        var hash = new HashCode();
        hash.Add((int)MathF.Round(actor.maxRunSpeed * 20f));
        hash.Add((int)MathF.Round(actor.accRunSpeed * 20f));
        hash.Add((int)MathF.Round(actor.runSlowdown * 20f));
        hash.Add((int)MathF.Round(actor.runAcceleration * 20f));
        return hash.ToHashCode();
    }

    private DashProfile? MatchingProfile(int generation, int dashType, int equipKey, int speedKey, bool ignoreSpeed) =>
        profile is { } p &&
        p.Generation == generation &&
        p.DashType == dashType &&
        p.EquipKey == equipKey &&
        (ignoreSpeed || p.SpeedKey == speedKey)
            ? p : null;

    internal DashProfile? CurrentProfile(Player actor, int generation)
    {
        int dt = EffectiveDashType(actor);
        if (dt <= 0) return null;
        return MatchingProfile(generation, dt, ComputeEquipKey(actor), ComputeSpeedKey(actor),
            ignoreSpeed: IsDashing(actor));
    }

    // Physics-grounded kinematic estimate from runtime speed and deceleration, with NO arbitrary upper clamp.
    internal static float EstimateKinematicReach(float peakSpeed, int activeTicks,
        float maxRunSpeed, float accRunSpeed, float runSlowdown)
    {
        float vPeak = float.IsFinite(peakSpeed) ? Math.Max(4f, peakSpeed) : 10f;
        int ticks = Math.Max(4, activeTicks);
        float runBase = Math.Max(1f, Math.Max(maxRunSpeed, accRunSpeed));
        float slowdown = float.IsFinite(runSlowdown) && runSlowdown > 0.05f ? runSlowdown : 0.2f;
        // Active burst displacement + post-burst coasting deceleration down to run speed.
        float burst = vPeak * ticks * 0.9f;
        float excessV = Math.Max(0f, vPeak - runBase);
        float coast = (vPeak + runBase) * 0.5f * (excessV / Math.Max(0.25f, slowdown * 1.5f));
        return Math.Max(48f, burst + coast);
    }

    internal DashCapability EvaluateCapability(Player actor, int generation)
    {
        if (!HasDash(actor))
            return new(false, false, 0, DashConfidence.None, DashContactDamageRisk.None,
                0f, 0, 0, 0f, 0f, 0f, false);

        int dt = EffectiveDashType(actor);
        bool ready = CanStartNow(actor);
        DashContactDamageRisk damageRisk = GetContactDamageRisk(actor);
        bool knownVanilla = IsKnownVanillaDashType(dt);
        DashProfile? sampled = CurrentProfile(actor, generation);

        if (sampled is { CleanSamples: > 0, PeakSpeed: > 1f } clean)
        {
            float physicalReach = Math.Max(48f, clean.ObservedDisplacement);
            float maxSeen = Math.Max(physicalReach, clean.MaxObservedDisplacement);
            // Safety corridor always covers full observed travel plus margin — never truncated to a fixed cap.
            float safetyReach = maxSeen + Math.Max(32f, maxSeen * 0.12f);
            float burstReach = Math.Max(32f, clean.ActiveDisplacement);
            DashConfidence conf = knownVanilla ? DashConfidence.VerifiedSample : DashConfidence.UnverifiedMod;
            return new(true, ready, dt, conf, damageRisk,
                clean.PeakSpeed, clean.ActiveTicks, clean.CooldownTicks,
                burstReach, physicalReach, safetyReach, Sampled: true);
        }

        // Unsampled (or only wall-clipped/provisional): derive dynamically from live runtime parameters,
        // without capping to any vanilla accessory's reach.
        float runBase = Math.Max(1f, Math.Max(actor.maxRunSpeed, actor.accRunSpeed));
        float estSpeed = sampled is { PeakSpeed: > 1f } prov
            ? prov.PeakSpeed
            : Math.Max(10f, runBase * 2.2f);
        int estTicks = sampled is { ActiveTicks: > 1 } provT ? provT.ActiveTicks : 14;
        int estCooldown = sampled is { CooldownTicks: > 0 } provC ? provC.CooldownTicks : 25;
        float estReach = sampled is { ObservedDisplacement: > 24f } provD
            ? provD.ObservedDisplacement
            : EstimateKinematicReach(estSpeed, estTicks, actor.maxRunSpeed, actor.accRunSpeed, actor.runSlowdown);
        float estBurst = sampled is { ActiveDisplacement: > 16f } provB
            ? provB.ActiveDisplacement
            : estSpeed * estTicks * 0.85f;
        // Unverified dashes use a wider conservative safety corridor until an unobstructed sample is recorded.
        float estSafetyReach = Math.Max(estReach * 1.5f, estReach + 160f);
        DashConfidence estConf = knownVanilla ? DashConfidence.UnsampledEstimate : DashConfidence.UnverifiedMod;

        return new(true, ready, dt, estConf, damageRisk,
            estSpeed, estTicks, estCooldown,
            Math.Max(32f, estBurst), Math.Max(48f, estReach), estSafetyReach, Sampled: false);
    }

    internal float EstimateSpeed(Player actor, int generation) =>
        EvaluateCapability(actor, generation).EstimatedSpeed;

    internal float EstimateReach(Player actor, int generation) =>
        EvaluateCapability(actor, generation).EstimatedReach;

    internal float SafetyReach(Player actor, int generation) =>
        EvaluateCapability(actor, generation).SafetyCorridorReach;

    internal DashSafetyAssessment AssessDashSafety(Player actor, Vector2 from, Vector2 to, int direction,
        int generation, bool combatAllowed, int? protectedNpc = null, float? maxCheckDistance = null,
        bool skipCorridorSweep = false) =>
        AssessDashSafetyCore(actor, from, to, direction, generation, combatAllowed, protectedNpc,
            maxCheckDistance, skipCorridorSweep, allowAirborne: false);

    internal DashSafetyAssessment AssessAirborneDashSafety(Player actor, Vector2 from, Vector2 to, int direction,
        int generation, bool combatAllowed, int? protectedNpc = null) =>
        AssessDashSafetyCore(actor, from, to, direction, generation, combatAllowed, protectedNpc,
            maxCheckDistance: null, skipCorridorSweep: false, allowAirborne: true);

    private DashSafetyAssessment AssessDashSafetyCore(Player actor, Vector2 from, Vector2 to, int direction,
        int generation, bool combatAllowed, int? protectedNpc, float? maxCheckDistance,
        bool skipCorridorSweep, bool allowAirborne)
    {
        if (direction == 0 || !CanStartNow(actor))
            return new(DashSafetyStatus.Unavailable, false, false, 0f, 0f, "冲刺当前不可用或处于冷却");

        DashCapability cap = EvaluateCapability(actor, generation);
        float targetSpan = Math.Abs(to.X - from.X);
        float requiredSafety = Math.Max(targetSpan, cap.SafetyCorridorReach);

        // If caller imposes a check distance smaller than required safety range, never treat unchecked range as safe.
        if (maxCheckDistance.HasValue && maxCheckDistance.Value + 0.5f < requiredSafety)
            return new(DashSafetyStatus.UncertainUnverifiedRange, false, true,
                maxCheckDistance.Value, requiredSafety, "冲刺安全检测范围未覆盖完整可能位移");

        // Ensure the corridor lies within valid world tiles before claiming safety.
        float endX = from.X + direction * requiredSafety;
        float minWorldX = 48f;
        float maxWorldX = (Main.maxTilesX - 3) * 16f;
        float checkedDist = requiredSafety;
        if (endX < minWorldX || endX > maxWorldX)
        {
            float clampedX = Math.Clamp(endX, minWorldX, maxWorldX);
            checkedDist = Math.Abs(clampedX - from.X);
            // If we cannot verify the safety corridor past world edge, only allow if target itself is safe and
            // a solid world boundary stops further movement; still flag unverified if target is out of world.
            if (to.X < minWorldX || to.X > maxWorldX)
                return new(DashSafetyStatus.UncertainUnverifiedRange, false, true,
                    checkedDist, requiredSafety, "冲刺目标超出有效世界检查范围");
        }

        // Contact-damage & unknown third-party mechanism checks cover the FULL safety corridor, never a truncated cap.
        bool restrictDamage = !combatAllowed || protectedNpc.HasValue;
        if (restrictDamage)
        {
            if (cap.ContactDamageRisk == DashContactDamageRisk.KnownContactDamage)
            {
                if (HasRestrictedNpcInCorridor(actor, from, direction, checkedDist, !combatAllowed, protectedNpc))
                    return new(DashSafetyStatus.BlockedByRestrictedNpc, false, false,
                        checkedDist, requiredSafety, "后勤/禁攻模式下禁止朝受限目标方向执行接触伤害冲刺");
            }
            else if (cap.ContactDamageRisk == DashContactDamageRisk.UnknownMechanism)
            {
                if (HasRestrictedNpcInCorridor(actor, from, direction, checkedDist, !combatAllowed, protectedNpc))
                    return new(DashSafetyStatus.BlockedByRestrictedNpc, false, true,
                        checkedDist, requiredSafety, "未知第三方冲刺机制路径上存在受限目标");
                // Cannot confirm a third-party dash won't deal unintended contact damage in Logistics/HoldFire mode.
                return new(DashSafetyStatus.UncertainMechanism, false, true,
                    checkedDist, requiredSafety, "无法确认第三方冲刺机制是否具有接触伤害或未知效果，后勤/禁攻模式下不默认放行");
            }
        }

        // Check landing standability & fall safety at destination (when target differs from origin).
        if (targetSpan > 1f)
        {
            if (allowAirborne)
            {
                if (!CorridorPointSafe(actor, to))
                    return new(DashSafetyStatus.BlockedByObstacle, false, cap.IsUncertain,
                        checkedDist, requiredSafety, "空中冲刺目标存在障碍或危险液体");
                bool protectedFall = actor.wingsLogic > 0 || actor.noFallDmg || actor.slowFall;
                if (!protectedFall && !TerrainRoute.Standable(actor, to) &&
                    (!LocalTerrain.TryLandingBelow(actor, to, to.Y + 384f, true, out Vector2 airBelow) ||
                     !LocalTerrain.AllowsDryFall(actor, from, airBelow) ||
                     HasDangerousLiquid(actor, airBelow)))
                    return new(DashSafetyStatus.UnsafeLanding, false, cap.IsUncertain,
                        checkedDist, requiredSafety, "空中冲刺下方无安全落点");
            }
            else if (!TerrainRoute.Standable(actor, to) || !LocalTerrain.AllowsDryFall(actor, from, to))
                return new(DashSafetyStatus.UnsafeLanding, false, cap.IsUncertain,
                    checkedDist, requiredSafety, "冲刺落点不可安全站立或存在摔落风险");

            // Check obstacles & dangerous liquids along corridor from -> to (unless caller already swept in budgeted chunks).
            if (!skipCorridorSweep)
            {
                float crossingY = Math.Min(from.Y, to.Y) - 4f;
                if (!CorridorClear(actor, from, new(from.X, crossingY)) ||
                    !CorridorClear(actor, new(from.X, crossingY), new(to.X, crossingY)) ||
                    !CorridorClear(actor, new(to.X, crossingY), to))
                    return new(DashSafetyStatus.BlockedByObstacle, false, cap.IsUncertain,
                        checkedDist, requiredSafety, "冲刺途中存在实心障碍或危险液体");
            }

            // Overshoot check: if active burst exceeds target distance and there is no backstop wall,
            // verify the actor will not immediately overshoot off a cliff into lava or lethal drop.
            float overshoot = cap.ActiveBurstReach - targetSpan;
            if (!allowAirborne && overshoot > 24f)
            {
                float probeDist = Math.Min(overshoot, 96f);
                int steps = Math.Max(1, (int)MathF.Ceiling(probeDist / 16f));
                for (int i = 1; i <= steps; i++)
                {
                    Vector2 beyond = new(to.X + direction * (probeDist * i / steps), to.Y);
                    if (beyond.X < minWorldX || beyond.X > maxWorldX) break;
                    // A solid wall stops overshoot cleanly.
                    if (Collision.SolidCollision(beyond - new Vector2(actor.width / 2f - 1, actor.height),
                        actor.width - 2, actor.height - 1))
                        break;
                    if (HasDangerousLiquid(actor, beyond))
                        return new(DashSafetyStatus.UnsafeLanding, false, cap.IsUncertain,
                            checkedDist, requiredSafety, "冲刺过冲范围存在危险液体");
                    if (!LocalTerrain.HasSupport(beyond, actor.width - 2))
                    {
                        if (!LocalTerrain.TryLandingBelow(actor, beyond, beyond.Y + 384f, true, out Vector2 dropLanding) ||
                            !LocalTerrain.AllowsDryFall(actor, to, dropLanding) ||
                            HasDangerousLiquid(actor, dropLanding))
                            return new(DashSafetyStatus.UnsafeLanding, false, cap.IsUncertain,
                                checkedDist, requiredSafety, "冲刺后可能过冲跌落至不安全落点");
                        break;
                    }
                }
            }
        }

        // For unknown third-party mechanism in combat mode when never sampled, surface uncertainty explicitly.
        if (cap.Confidence == DashConfidence.UnverifiedMod && !cap.Sampled)
            return new(DashSafetyStatus.UncertainMechanism, false, true,
                checkedDist, requiredSafety, "未采样的第三方冲刺机制尚无实测数据，不默认判定为安全路径");

        return new(DashSafetyStatus.Safe, true, cap.IsUncertain,
            checkedDist, requiredSafety, "冲刺路径与安全范围已核查");
    }

    internal static bool CorridorPointSafe(Player actor, Vector2 feet) =>
        !Collision.SolidCollision(feet - new Vector2(actor.width / 2f - 1, actor.height),
            actor.width - 2, actor.height - 1) &&
        !HasDangerousLiquid(actor, feet);

    private static bool CorridorClear(Player actor, Vector2 a, Vector2 b)
    {
        int samples = Math.Max(1, (int)MathF.Ceiling(Vector2.Distance(a, b) / 8f));
        for (int i = 0; i <= samples; i++)
            if (!CorridorPointSafe(actor, Vector2.Lerp(a, b, i / (float)samples)))
                return false;
        return true;
    }

    private static bool HasDangerousLiquid(Player actor, Vector2 feet)
    {
        Vector2 pos = feet - new Vector2(actor.width / 2f, actor.height);
        if (!actor.lavaImmune && Collision.LavaCollision(pos, actor.width, actor.height))
            return true;
        var flags = (Collision.honey, Collision.shimmer);
        try
        {
            if (Collision.WetCollision(pos, actor.width, actor.height) && Collision.shimmer)
                return true;
        }
        finally { (Collision.honey, Collision.shimmer) = flags; }
        return false;
    }

    internal bool CanDashSafely(Player actor, int direction, int generation, bool combatAllowed, int? protectedNpc = null)
    {
        if (direction == 0 || !CanStartNow(actor)) return false;
        DashCapability cap = EvaluateCapability(actor, generation);
        if (cap.ContactDamageRisk == DashContactDamageRisk.None) return true;
        if (combatAllowed && !protectedNpc.HasValue)
            return cap.Confidence != DashConfidence.UnverifiedMod || cap.Sampled;
        if (cap.ContactDamageRisk == DashContactDamageRisk.UnknownMechanism)
            return false;
        return !HasRestrictedNpcInCorridor(actor, actor.Bottom, direction, cap.SafetyCorridorReach, !combatAllowed, protectedNpc);
    }

    internal static bool HasRestrictedNpcInCorridor(Player actor, int direction, float distance,
        bool forbidAllDamage, int? protectedNpc) =>
        HasRestrictedNpcInCorridor(actor, actor.Bottom, direction, distance, forbidAllDamage, protectedNpc);

    internal static bool HasRestrictedNpcInCorridor(Player actor, Vector2 fromFeet, int direction, float distance,
        bool forbidAllDamage, int? protectedNpc)
    {
        Vector2 topLeft = fromFeet - new Vector2(actor.width / 2f, actor.height);
        float x = direction > 0 ? topLeft.X : topLeft.X - distance;
        var corridor = new Rectangle(
            (int)(x - 8),
            (int)(topLeft.Y - 8),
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
        var cap = EvaluateCapability(actor, generation);
        var sampled = CurrentProfile(actor, generation);
        return new
        {
            available = cap.Available,
            ready = cap.Ready,
            dashing = IsDashing(actor),
            dashType = cap.DashType,
            dashDelay = actor.dashDelay,
            dashTime = actor.dashTime,
            dealsContactDamage = DealsContactDamage(actor),
            contactDamageRisk = cap.ContactDamageRisk.ToString(),
            confidence = cap.Confidence.ToString(),
            uncertain = cap.IsUncertain,
            estimatedSpeed = cap.EstimatedSpeed,
            estimatedReach = cap.EstimatedReach,
            activeBurstReach = cap.ActiveBurstReach,
            safetyCorridorReach = cap.SafetyCorridorReach,
            sampledSpeed = sampled?.PeakSpeed,
            sampledDuration = sampled?.ActiveTicks,
            sampledCooldown = sampled?.CooldownTicks,
            sampledDisplacement = sampled?.ObservedDisplacement,
            maxObservedDisplacement = sampled?.MaxObservedDisplacement,
            samples = sampled?.Samples ?? 0,
            cleanSamples = sampled?.CleanSamples ?? 0
        };
    }
}
