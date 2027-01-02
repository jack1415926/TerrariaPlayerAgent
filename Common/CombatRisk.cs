using System;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace TerrariaPlayerAgent.Common;

// Rebuilt on the game thread before arbitration. No simulation, hooks or retained entity references.
internal sealed class CombatRisk
{
    private const int Horizon = 16, ShotHorizon = 30, MaxShots = 24;
    private readonly record struct Hazard(Vector2 Offset, Vector2 Velocity, Vector2 Extent,
        int Damage, int Ticks, bool Shot, float GravityStart, int Updates)
    {
        internal Vector2 At(int tick)
        {
            float falling = Math.Max(0, tick * (float)Updates - GravityStart);
            return Offset + Velocity * tick + new Vector2(0, 0.035f * falling * (falling + 1));
        }
    }

    private readonly Hazard[] nearby = new Hazard[MaxShots + 10];
    private readonly float[] importance = new float[MaxShots + 10];
    private int count, bodiesStart;
    internal int Contacts { get; private set; }
    internal int ExpectedLoss { get; private set; }
    internal bool Overlapping { get; private set; }
    internal bool IncomingShot { get; private set; }
    internal bool BossRush { get; private set; }
    internal bool CloseArmThreat { get; private set; }
    internal bool DangerousHeadClose { get; private set; }
    internal Vector2 ClosestThreatOffset { get; private set; }
    internal float ClosestThreatDistance { get; private set; } = float.PositiveInfinity;
    private int armParent = -1;
    internal bool Imminent => Contacts > 0;
    internal bool Critical(Player actor) => Imminent &&
        actor.statLife <= ExpectedLoss + actor.statLifeMax2 / (Main.masterMode ? 4 : 5);

    internal void Clear()
    {
        armParent = -1;
        bodiesStart = count = Contacts = ExpectedLoss = 0;
        BossRush = IncomingShot = Overlapping = CloseArmThreat = DangerousHeadClose = false;
        ClosestThreatOffset = Vector2.Zero;
        ClosestThreatDistance = float.PositiveInfinity;
    }

    internal void Observe(Player actor)
    {
        Clear();
        // Retain the earliest plausible arrivals, not the first occupied projectile slots.
        Span<(float Time, int Slot)> shots = stackalloc (float, int)[MaxShots];
        int used = 0;
        for (int i = 0; i < Main.maxProjectiles; i++)
        {
            Projectile p = Main.projectile[i];
            if (p == null || !p.active || !p.hostile || p.damage <= 0 || p.timeLeft <= 0 || !actor.WithinRange(p.Center, 760)) continue;
            Vector2 delta = p.Center - actor.Center;
            Vector2 relative = p.velocity * p.MaxUpdates - actor.velocity;
            int horizon = ShotTicks(p);
            float time = Math.Clamp(-Vector2.Dot(delta, relative) / Math.Max(1, relative.LengthSquared()), 0, horizon);
            Vector2 inflate = p.type == ProjectileID.EyeFire ? new Vector2(30f, 30f) : Vector2.Zero;
            Vector2 extent = (p.Size + actor.Size) / 2 + inflate;
            float radius = extent.Length() + 20;
            Vector2 gap = delta + relative * time;
            if (gap.LengthSquared() > radius * radius) continue;
            // Nearby misses still inform evasion, but cannot fill all 24 slots
            // ahead of a later shot on a direct collision course.
            if (Math.Abs(gap.X) > extent.X || Math.Abs(gap.Y) > extent.Y) time += ShotHorizon + 1;
            int pos = used;
            while (pos > 0 && shots[pos - 1].Time > time)
            {
                if (pos < MaxShots) shots[pos] = shots[pos - 1];
                pos--;
            }
            if (pos == MaxShots) continue;
            shots[pos] = (time, i);
            used = Math.Min(MaxShots, used + 1);
        }
        for (int i = 0; i < used; i++)
        {
            Projectile p = Main.projectile[shots[i].Slot];
            bool arrow = p.type == ProjectileID.WoodenArrowHostile && !p.wet;
            int updates = p.MaxUpdates;
            int ticks = ShotTicks(p);
            Vector2 inflate = p.type == ProjectileID.EyeFire ? new Vector2(30f, 30f) : Vector2.Zero;
            // Terraria Projectile.Damage applies Main.DamageVar(p.damage) * 2 to hostile projectiles.
            int effectiveDamage = p.damage * 2;
            // AI_001 hostile wooden arrow: +0.07 from ai[0] == 20, per native sub-update.
            var hazard = new Hazard(p.Center - actor.Center, p.velocity * updates, (p.Size + actor.Size) / 2 + inflate,
                effectiveDamage, ticks, true, arrow ? Math.Max(0, 19 - p.ai[0]) : float.PositiveInfinity, updates);
            if (p.tileCollide)
            {
                for (int t = 1; t <= ticks; t++)
                {
                    Vector2 a = actor.Center + hazard.At(t - 1), b = actor.Center + hazard.At(t);
                    if (Collision.CanHitLine(a, 1, 1, b, 1, 1)) continue;
                    hazard = hazard with { Ticks = t - 1 };
                    break;
                }
            }
            Add(actor, hazard);
        }
        bodiesStart = count;
    }

    private static int ShotTicks(Projectile p)
    {
        int limit = p.type switch
        {
            ProjectileID.DeathLaser or ProjectileID.EyeLaser or ProjectileID.EyeBeam or ProjectileID.PinkLaser or
            ProjectileID.CursedFlameHostile or ProjectileID.EyeFire or
            ProjectileID.BulletDeadeye or ProjectileID.SniperBullet or ProjectileID.SaucerLaser or ProjectileID.MartianTurretBolt or
            ProjectileID.FrostWave or ProjectileID.FrostShard or
            ProjectileID.SeedPlantera or ProjectileID.PoisonSeedPlantera or
            ProjectileID.QueenBeeStinger or ProjectileID.HornetStinger or ProjectileID.Stinger or
            ProjectileID.PhantasmalBolt or ProjectileID.PhantasmalEye or ProjectileID.PhantasmalDeathray or
            ProjectileID.FairyQueenLance or ProjectileID.HallowBossRainbowStreak => ShotHorizon,
            ProjectileID.WoodenArrowHostile when !p.wet => Horizon,
            ProjectileID.BombSkeletronPrime or
            ProjectileID.ThornBall or ProjectileID.FlamingScythe or ProjectileID.FlamingWood or
            ProjectileID.GreekFire1 or ProjectileID.GreekFire2 or ProjectileID.GreekFire3 or
            ProjectileID.PineNeedleHostile or ProjectileID.OrnamentHostile or ProjectileID.SantaBombs or
            ProjectileID.SpikedSlimeSpike or ProjectileID.Fireball or
            ProjectileID.PhantasmalSphere or ProjectileID.HallowBossLastingRainbow or ProjectileID.FairyQueenSunDance or
            ProjectileID.CultistBossLightningOrbArc => 18,
            ProjectileID.Skull or ProjectileID.Sharknado or ProjectileID.Cthulunado or ProjectileID.SharknadoBolt => 10,
            _ => 8
        };
        return Math.Min(limit, (int)Math.Ceiling((double)p.timeLeft / p.MaxUpdates));
    }

    internal bool ObserveBody(Player actor, NPC npc)
    {
        if (!npc.active || npc.life <= 0 || npc.friendly || npc.damage <= 0 || npc.type == NPCID.TargetDummy)
            return false;
        bool bossOrPart = npc.boss || npc.ModNPC == null && npc.type is
            NPCID.PrimeSaw or NPCID.PrimeVice or NPCID.PrimeCannon or NPCID.PrimeLaser or
            NPCID.SkeletronHand or NPCID.TheDestroyerBody or NPCID.TheDestroyerTail or NPCID.Probe or
            NPCID.PlanterasHook or NPCID.PlanterasTentacle or
            NPCID.EaterofWorldsHead or NPCID.EaterofWorldsBody or NPCID.EaterofWorldsTail or NPCID.VileSpitEaterOfWorlds or
            NPCID.Creeper or NPCID.WallofFlesh or NPCID.WallofFleshEye or NPCID.TheHungry or NPCID.TheHungryII or
            NPCID.SlimeSpiked or NPCID.GolemHead or NPCID.GolemHeadFree or NPCID.GolemFistLeft or NPCID.GolemFistRight or
            NPCID.MourningWood or NPCID.Pumpking or NPCID.Everscream or NPCID.SantaNK1 or NPCID.IceQueen;
        float detectRange = bossOrPart && (npc.velocity.LengthSquared() >= 9f || npc.boss) ? 384f : 256f;
        if (!actor.WithinRange(npc.Center, detectRange) || !npc.noTileCollide &&
            !Collision.CanHitLine(actor.position, actor.width, actor.height, npc.position, npc.width, npc.height))
            return false;
        Vector2 offset = npc.Center - actor.Center;
        float dist = offset.Length();
        bool impact = Add(actor, Body(actor, npc));
        if (impact || dist < ClosestThreatDistance && (bossOrPart || dist < 160f))
        {
            if (dist < ClosestThreatDistance)
            {
                ClosestThreatDistance = dist;
                ClosestThreatOffset = offset;
            }
        }
        var tactics = BossTactics.Read(npc);
        if (impact && tactics.Rush) BossRush = true;
        if (npc.ModNPC == null && (npc.type == NPCID.TheDestroyer && dist <= 280f ||
            tactics.Rush && npc.boss && dist <= 260f))
            DangerousHeadClose = true;
        if (npc.ModNPC == null && npc.type is NPCID.PrimeSaw or NPCID.PrimeVice or NPCID.SkeletronHand &&
            npc.ai[1] >= 0 && npc.ai[1] < Main.maxNPCs && npc.ai[1] == (int)npc.ai[1] &&
            Main.npc[(int)npc.ai[1]] is { active: true, type: NPCID.SkeletronPrime or NPCID.SkeletronHead })
        {
            if (impact) armParent = (int)npc.ai[1];
            if (dist <= 240f || impact) CloseArmThreat = true;
        }
        return impact;
    }

    private static Hazard Body(Player actor, NPC npc) => new(npc.Center - actor.Center, npc.velocity,
        (npc.Size + actor.Size) / 2, npc.damage, Horizon, false, float.PositiveInfinity, 1);

    internal static bool Urgent(Player actor, NPC npc) => Intersects(actor, Body(actor, npc));

    private static bool Intersects(Player actor, Hazard h)
    {
        Vector2 previous = h.Offset;
        bool impact = Math.Abs(previous.X) <= h.Extent.X + (h.Shot ? 0 : 16) && Math.Abs(previous.Y) <= h.Extent.Y + (h.Shot ? 0 : 8) &&
            (h.Shot || Vector2.Dot(previous, h.Velocity - actor.velocity) <= 0);
        for (int t = 1; !impact && t <= h.Ticks; t++)
        {
            Vector2 next = h.At(t) - actor.velocity * t;
            Vector2 segment = next - previous;
            Vector2 gap = previous + segment * Math.Clamp(-Vector2.Dot(previous, segment) /
                Math.Max(0.001f, segment.LengthSquared()), 0, 1);
            impact = Math.Abs(gap.X) <= h.Extent.X && Math.Abs(gap.Y) <= h.Extent.Y;
            previous = next;
        }
        return impact;
    }

    private bool Add(Player actor, Hazard h)
    {
        bool impact = Intersects(actor, h);
        if (impact)
        {
            Contacts++;
            Overlapping |= Math.Abs(h.Offset.X) <= h.Extent.X && Math.Abs(h.Offset.Y) <= h.Extent.Y;
            IncomingShot |= h.Shot;
            // Tactical urgency only. Native Hurt still owns defense, immunity and actual damage.
            // Terraria 1.4.4.9 defense effectiveness: Classic 0.5, Expert 0.75, Master 1.0, then endurance.
            float defFactor = Main.masterMode ? 1.0f : Main.expertMode ? 0.75f : 0.5f;
            float afterDef = Math.Max(1f, h.Damage - (int)actor.statDefense * defFactor);
            int mitigated = Math.Max(1, (int)MathF.Round(afterDef * Math.Max(0.1f, 1f - actor.endurance)));
            ExpectedLoss = (int)Math.Min(actor.statLifeMax2, (long)ExpectedLoss + mitigated);
        }
        // Preserve all retained projectile trajectories. Rank bodies independently
        // so a late NPC slot cannot evict a more dangerous collision.
        int index = count;
        float priority = (impact ? 1000 : 0) + Math.Min(h.Damage, 500) - h.Offset.Length();
        if (index == nearby.Length)
        {
            index = bodiesStart;
            for (int i = index + 1; i < count; i++)
                if (importance[i] < importance[index]) index = i;
            if (importance[index] >= priority) return impact;
        }
        else count++;
        nearby[index] = h;
        importance[index] = priority;
        return impact;
    }

    internal readonly record struct Escape(Vector2 Feet, int Press = 0, bool Brake = false, int DashDirection = 0)
    {
        internal bool ChangeLevel { get; init; }
    }

    // The fist and saw can catch a running player long before the head arrives.
    // Jump over an incoming arm only when the current runway also supports landing.
    internal bool JumpArm(DemoPlayerSystem demo, Player actor, NPC head, float originX, float leash)
    {
        if (head.whoAmI != armParent || head.type != NPCID.SkeletronPrime || !actor.releaseJump ||
            !LocalTerrain.Grounded(actor) || !LocalTerrain.IsPlatform(actor, actor.Bottom) ||
            demo.CurrentMotion(actor) is not { CanPredictJump: true } motion) return false;
        int press = motion.PressForRise(actor.height + 24);
        float rise = MathF.Ceiling(motion.PeakRise(press));
        int direction = Math.Sign(actor.velocity.X);
        float travel = motion.ForwardDistance(Math.Abs(actor.velocity.X), motion.LandingTicks(0, press)) * direction;
        float end = actor.Bottom.X + travel;
        if (rise > 160 || Math.Abs(travel) > 240 || Math.Abs(end - originX) > leash ||
            !demo.CanTargetRouteX(actor, end) || !TerrainRoute.CanWalkStraight(actor, actor.Bottom, travel) ||
            Collision.SolidCollision(actor.position + new Vector2(Math.Min(0, travel), -rise),
                actor.width + (int)Math.Ceiling(Math.Abs(travel)), actor.height + (int)rise)) return false;
        Vector2 run = actor.velocity * Horizon;
        return Cost(run - new Vector2(0, Math.Min(rise, motion.JumpSpeed * Horizon))) < Cost(run) &&
            demo.TryGroundJump(press);
    }

    // A pursuing head can pin the actor against the end of a runway. Start
    // crossing layers before contact, while a grounded launch is still possible.
    internal Escape? PlatformExit(Player actor, NPC threat, float originX, float leash)
    {
        if (threat.target != actor.whoAmI || BossTactics.Read(threat).Pattern != AttackPattern.Pursuit ||
            !LocalTerrain.Grounded(actor) || !LocalTerrain.IsPlatform(actor, actor.Bottom) ||
            LocalTerrain.UnsupportedGroundMovement(actor) != null || !actor.WithinRange(threat.Center, 320) ||
            Vector2.Dot(threat.velocity, actor.Center - threat.Center) <= 0) return null;
        Vector2 feet = actor.Bottom;
        // Prefer a clear escape lane until the short forecast shows an intersection.
        int away = threat.Center.X < actor.Center.X ? 1 : -1;
        float remaining = leash - (feet.X - originX) * away;
        bool turning = remaining < 144 && actor.velocity.X * away >= 0;
        if (!turning && !BossRush && TerrainRoute.CanWalkStraight(actor, feet, away * 96)) return null;
        if (threat.Center.Y <= actor.Center.Y &&
            LocalTerrain.TryLandingBelow(actor, feet, feet.Y + 192, true, out var below) &&
            below.Y - feet.Y >= 64 && LocalTerrain.IsPlatform(actor, below) &&
            LocalTerrain.AllowsDryFall(actor, feet, below) && Cost(new(0, 36)) <= Cost(actor.velocity * Horizon))
            return new Escape(below) { ChangeLevel = true };
        if ((!turning && threat.Center.Y < actor.Center.Y) || NativeMotion.PropulsionTicks(actor) == 0 &&
            NativeMotion.AvailableExtraJumps(actor) == 0 && NativeGrapple.Range(actor) <= 0) return null;
        for (int tiles = 4; tiles <= 12; tiles++)
        {
            // At the outer edge lift toward the inside of the runway. The
            // native route must still validate the flight, hook or jump arc.
            Vector2 landing = feet + new Vector2(turning ? -away * 112 : 0, -tiles * 16);
            if (LocalTerrain.IsPlatform(actor, landing) && TerrainRoute.Standable(actor, landing) &&
                Cost(new(turning ? -away * 24 : 0, -48)) <= Cost(actor.velocity * Horizon))
                return new Escape(landing) { ChangeLevel = true };
        }
        return null;
    }

    internal Escape? Choose(DemoPlayerSystem demo, Player actor, Player? owner) =>
        ChooseEscape(demo, actor, owner, null);

    internal Escape? ChooseEscape(DemoPlayerSystem demo, Player actor, Player? owner, Vector2? post, Vector2? returnAnchor = null)
    {
        if (!Imminent || actor.gravDir != 1 || actor.stoned || actor.frozen) return null;
        Vector2 feet = actor.Bottom;
        NativeMotion? motion = demo.CurrentMotion(actor);
        float speed = Math.Max(1, Math.Max(actor.maxRunSpeed, actor.accRunSpeed));
        float stride = Math.Clamp(speed * (Contacts > 1 ? 22 : 16), 32, 96);
        bool grounded = LocalTerrain.Grounded(actor);
        Escape? best = null;
        float score = Cost(actor.velocity * Horizon);
        void Offer(Vector2 goal, Vector2 predicted, float effort, int press = 0, int dashDirection = 0)
        {
            if (post is Vector2 anchor && (dashDirection != 0 || Math.Abs(goal.Y - anchor.Y) > 16 ||
                Math.Abs(goal.X - anchor.X) > 112)) return;
            if (owner != null && Vector2.Distance(goal, owner.Bottom) > Math.Max(144, Vector2.Distance(feet, owner.Bottom))) return;
            // Break ties between safer escapes toward a confirmed return leg.
            // Never make a dangerous path win on distance alone.
            float candidate = Cost(predicted) + effort;
            if (returnAnchor is Vector2 home && Vector2.DistanceSquared(goal, home) > Vector2.DistanceSquared(feet, home))
                candidate += 8;
            if (candidate + 0.5f >= score) return;
            score = candidate;
            best = new(goal, press, false, dashDirection);
        }
        if (grounded && Math.Abs(actor.velocity.X) > 0.15f && actor.runSlowdown > 0)
        {
            float drift = actor.velocity.X * Math.Min(Horizon, Math.Abs(actor.velocity.X) / actor.runSlowdown / 2);
            float brakeCost = Cost(new Vector2(drift, 0));
            if (brakeCost + 1 < score && TerrainRoute.CanWalkStraight(actor, feet, drift))
            {
                score = brakeCost;
                best = new(feet, Brake: true);
            }
        }
        for (int side = -1; side <= 1; side += 2)
        {
            float dx = side * stride;
            if (!demo.CanTargetRouteX(actor, feet.X + dx)) continue;
            float travel = Math.Min(stride, motion?.ForwardDistance(side * actor.velocity.X, Horizon) ?? speed * Horizon / 2);
            Vector2 goal = feet + new Vector2(dx, 0);
            if (grounded && TerrainRoute.CanWalkStraight(actor, feet, dx))
                Offer(goal, new Vector2(side * travel, 0), 1);
            else
            {
                // Only propose a destination. The existing motion graph owns all flight, hook and jump edges.
                if (grounded && actor.wet && LocalTerrain.PlayerLiquid(actor) == "water" &&
                    TerrainRoute.Standable(actor, goal))
                    Offer(goal, new Vector2(side * travel * .5f, 0), 3);
                Vector2 raised = LocalTerrain.GroundNear(goal - new Vector2(0, 80));
                if (TerrainRoute.Standable(actor, raised) && LocalTerrain.AllowsDryFall(actor, feet, raised))
                    Offer(raised, (raised - feet) * 0.5f, 8);
            }
            if (post == null && NativeDash.CanStartNow(actor))
            {
                var dashSys = Terraria.ModLoader.ModContent.GetInstance<NativeDash>();
                var tasks = Terraria.ModLoader.ModContent.GetInstance<MultiplayerTasks>();
                bool combatAllowed = demo.Role.AllowCombat && !tasks.HoldFire;
                if (dashSys != null)
                {
                    var dashCap = dashSys.EvaluateCapability(actor, demo.ActorGeneration);
                    float dashReach = Math.Max(48f, dashCap.EstimatedReach);
                    Vector2 rawDashGoal = feet + new Vector2(side * dashReach, 0);
                    Vector2 dashGoal = grounded ? rawDashGoal : LocalTerrain.GroundNear(rawDashGoal);
                    if (demo.CanTargetRouteX(actor, dashGoal.X))
                    {
                        var safety = dashSys.AssessDashSafety(actor, feet, dashGoal, side, demo.ActorGeneration, combatAllowed);
                        if (safety.IsSafe)
                        {
                            float horizonTravel = Math.Min(dashReach,
                                dashCap.EstimatedSpeed * Math.Min(Horizon, Math.Max(6, dashCap.EstimatedActiveTicks)));
                            Offer(dashGoal, new Vector2(side * horizonTravel, 0), 2.5f, dashDirection: side);
                        }
                    }
                }
            }
        }
        if (post == null && grounded && LocalTerrain.TryLandingBelow(actor, feet, feet.Y + 112, true, out var below) &&
            LocalTerrain.AllowsDryFall(actor, feet, below))
            Offer(below, new Vector2(0, Math.Min(below.Y - feet.Y, actor.gravity * Horizon * Horizon / 2)), 3);
        if (grounded && (IncomingShot || BossRush) && motion is { CanPredictJump: true } jump && actor.releaseJump &&
            Math.Abs(actor.velocity.X) <= 0.15f && LocalTerrain.UnsupportedGroundMovement(actor) == null)
        {
            int press = BossRush ? jump.MaximumPress : jump.PressForRise(actor.height);
            float rise = MathF.Ceiling(jump.PeakRise(press));
            if (rise <= 160 && !Collision.SolidCollision(actor.position - new Vector2(0, rise), actor.width, (int)rise))
                Offer(feet, new Vector2(0, -Math.Min(rise, jump.JumpSpeed * Horizon)), 2, press);
        }
        return best;
    }

    // A committed shot can occupy a whole movement window. Start the safe
    // stride first, then use AttackWhileMoving without replacing its owner.
    internal bool Strafe(DemoPlayerSystem demo, Player actor, NPC threat, TerrainRoute route,
        float anchorX, float limit, int runwayDirection = 0)
    {
        if (IncomingShot || threat.target != actor.whoAmI || !LocalTerrain.Grounded(actor) ||
            LocalTerrain.UnsupportedGroundMovement(actor) != null || actor.itemAnimation > 0 || demo.AttackInputActive)
            return false;
        float gap = threat.Center.X - actor.Center.X;
        int away = Math.Abs(gap) < 24 && Math.Abs(actor.velocity.X) > 0.5f
            ? Math.Sign(actor.velocity.X) : gap < 0 ? 1 : -1;
        if (runwayDirection != 0) away = runwayDirection;
        bool continuing = route.OwnsInput(demo) && demo.NavigationActive &&
            !route.WalkingAway(demo, actor.Bottom, actor.Center.X + away);
        if (continuing && runwayDirection == 0) return true;
        // Keep the endpoint stable so Advance can extend the current stride
        // before braking. Validate the next stride, not the entire arena.
        float end = runwayDirection == 0 ? Math.Clamp(actor.Bottom.X + away * 112, anchorX - limit, anchorX + limit)
            : anchorX + away * limit;
        float dx = end - actor.Bottom.X;
        float travel = demo.CurrentMotion(actor)?.ForwardDistance(away * actor.velocity.X, Horizon) ?? 0;
        if (runwayDirection != 0 && dx * away > 96 && demo.CanTargetRouteX(actor, end) &&
            TerrainRoute.CanWalkStraight(actor, actor.Bottom, away * 96) &&
            (continuing || Cost(new Vector2(away * Math.Min(96, travel), 0)) <= Cost(actor.velocity * Horizon)))
            return route.Advance(demo, actor, new Vector2(end, actor.Bottom.Y), 8, 16) == RouteProgress.Moving && route.OwnsInput(demo);
        dx = Math.Clamp(dx, -112, 112);
        // A full seven-tile strafe often fails near an arena wall. Shorten it
        // without reversing into the boss, leaving the original leash intact.
        while (dx * away >= 24 && (!demo.CanTargetRouteX(actor, actor.Bottom.X + dx) ||
            !TerrainRoute.CanWalkStraight(actor, actor.Bottom, dx))) dx *= .5f;
        if (dx * away < 24) return false;
        Vector2 feet = actor.Bottom + new Vector2(dx, 0);
        if (!BossTactics.AllowsStation(actor, threat, feet)) return false;
        if (Cost(new Vector2(away * Math.Min(Math.Abs(dx), travel), 0)) > Cost(actor.velocity * Horizon)) return false;
        return route.Advance(demo, actor, feet, 8, 16) == RouteProgress.Moving && route.OwnsInput(demo);
    }

    internal struct KiteState
    {
        internal int Horizontal;
        internal int VerticalMode; // 1 = climb/fly up, -1 = drop through platform, 0 = level/land
        internal ulong VerticalUntil;
        internal float VerticalStartY;
        internal float DropPassY;
        internal ulong LastTurnTick;
        internal ulong LastDashTick;
        internal ulong LastWeaveTick;
        internal bool ReleaseJumpPulse;
    }

    internal readonly record struct KiteCommand(int Horizontal, int Vertical, bool Jump, int Dash);

    // Unified real-time 2D boss/event/platform kiting controller. Handles full-speed horizontal sprint,
    // native wings/rocket/extra-jump climbs, diagonal platform drop-throughs, instant turnaround dashes,
    // proactive barrage vertical weaving, EoC Shield counter-dashes, and Wall of Flesh monotonic runs.
    internal bool TryEvaluateKite(DemoPlayerSystem demo, Player actor, NPC target, Vector2 origin, float maxHorizontal,
        float engageRange, ref KiteState state, out KiteCommand command)
    {
        command = default;
        if (actor.gravDir != 1 || actor.stoned || actor.frozen || actor.webbed ||
            actor.mount.Active || actor.pulley || actor.grapCount > 0 || actor.wet)
            return false;

        ulong now = Main.GameUpdateCount;
        Vector2 feet = actor.Bottom;
        bool grounded = LocalTerrain.Grounded(actor);
        bool onPlatform = grounded && LocalTerrain.IsPlatform(actor, feet);
        bool hasWings = actor.wingsLogic > 0;
        bool infiniteFlight = NativeMotion.HasInfiniteFlight(actor);
        int fuel = NativeMotion.PropulsionTicks(actor);
        int extraJumps = NativeMotion.AvailableExtraJumps(actor);
        bool canFlyUp = infiniteFlight || fuel > 14;
        bool canClimb = canFlyUp || grounded && actor.releaseJump || extraJumps > 0;
        bool lowLife = actor.statLife * 2 <= actor.statLifeMax2 ||
            actor.potionDelay > 0 && actor.statLife * 10 <= actor.statLifeMax2 * 7;

        var tactics = BossTactics.Read(target);
        bool wallOfFlesh = target.ModNPC == null && target.type is NPCID.WallofFlesh or NPCID.WallofFleshEye;
        bool kingSlime = target.ModNPC == null && target.type == NPCID.KingSlime;
        bool plantera = target.ModNPC == null && target.type == NPCID.Plantera;
        bool planteraP2 = plantera && target.life * 2 <= target.lifeMax;
        // Use wing clearance against seed volleys as well as phase-two tentacles.
        // Never deepen a blind descent into the thorn-ball pit.
        bool tallOrbit = plantera && hasWings;
        bool closePrime = target.ModNPC == null && target.type == NPCID.SkeletronPrime && engageRange <= 544f;
        bool closeLaser = target.ModNPC == null && target.type == NPCID.Retinazer &&
            engageRange <= 544f && tactics.Pattern == AttackPattern.Barrage;
        bool destroyer = target.ModNPC == null && target.type == NPCID.TheDestroyer;
        bool bossRushing = tactics.Rush || BossRush || DangerousHeadClose;
        Vector2 bossOffset = target.Center - actor.Center;
        Vector2 headOffset = bossOffset;
        float headDist = headOffset.Length();
        float bossDist = headDist;
        if (destroyer)
        {
            // Keep headOffset separate so we NEVER lose track of the lethal Master Destroyer Head (~380 dmg),
            // while tracking bossOffset/bossDist to the closest active segment for coil kiting.
            float nearestSq = bossOffset.LengthSquared();
            for (int i = 0; i < Main.maxNPCs; i++)
            {
                NPC seg = Main.npc[i];
                if (!seg.active || seg.life <= 0 || seg.realLife != target.whoAmI) continue;
                Vector2 off = seg.Center - actor.Center;
                float sq = off.LengthSquared();
                if (sq < nearestSq) { nearestSq = sq; bossOffset = off; }
            }
            bossDist = MathF.Sqrt(nearestSq);
        }
        // Master head contact can consume most of the health bar. Start braking before the
        // head enters the 340px exclusion radius if this run would cross it within one horizon.
        Vector2 closing = target.velocity - actor.velocity;
        // Sample closest approach, not just the end of the interval: a fast pass
        // may already be on the other side of the player at tick 16.
        float approach = destroyer ? Math.Clamp(-Vector2.Dot(headOffset, closing) /
            Math.Max(1f, closing.LengthSquared()), 0f, Horizon) : 0f;
        bool crossingHead = approach > 0 && (headOffset + closing * approach).LengthSquared() < 340f * 340f;
        bool destroyerHeadDanger = destroyer && (headDist < 340f || crossingHead);
        int bossSide = bossOffset.X < 0 ? -1 : 1;
        bool hasThreat = Imminent || IncomingShot || CloseArmThreat || DangerousHeadClose ||
            ClosestThreatDistance < (lowLife ? 240f : 190f);
        Vector2 threatOffset = ClosestThreatDistance < float.PositiveInfinity ? ClosestThreatOffset : bossOffset;

        // Require an open arena or platform-capable environment; narrow tunnels yield to TerrainRoute.
        bool ceilingClear = !Collision.SolidCollision(actor.position - new Vector2(0, 64), actor.width, 64);
        bool wallLeft = LocalTerrain.Blocked(actor, -1, 24);
        bool wallRight = LocalTerrain.Blocked(actor, 1, 24);
        if (wallLeft && wallRight && !ceilingClear) return false;

        bool DirectionPassable(int d)
        {
            if (d == 0) return false;
            float nextX = feet.X + d * 48f;
            float curDisp = feet.X - origin.X;
            bool movingOutward = curDisp * d > 0f;
            if (!wallOfFlesh && movingOutward && Math.Abs(nextX - origin.X) > maxHorizontal - 32f || !demo.CanTargetRouteX(actor, nextX))
                return false;
            if (!BossTactics.AllowsStation(actor, target, feet + new Vector2(d * 48f, 0)))
                return false;
            if (LocalTerrain.Blocked(actor, d, 24) && !ceilingClear)
                return false;
            // Without fall protection or flight, avoid sprinting blindly off unverified cliffs or into lava.
            if (grounded && !hasWings && !actor.noFallDmg && !actor.slowFall &&
                !LocalTerrain.HasSupport(feet + new Vector2(d * 24f, 0), actor.width - 2) &&
                !LocalTerrain.TryLandingBelow(actor, feet + new Vector2(d * 24f, 0), feet.Y + 192f, false, out _))
                return false;
            Point aheadTile = (feet + new Vector2(d * 24f, -8f)).ToTileCoordinates();
            if (WorldGen.InWorld(aheadTile.X, aheadTile.Y, 2))
            {
                Tile tile = Main.tile[aheadTile.X, aheadTile.Y];
                if (tile.LiquidAmount > 0 && tile.LiquidType is LiquidID.Lava or LiquidID.Shimmer &&
                    !(tile.LiquidType == LiquidID.Lava && (actor.lavaImmune || actor.waterWalk || actor.waterWalk2)))
                    return false;
            }
            return true;
        }

        int wofMarchDir = 1;
        float wofGap = 0f;
        if (wallOfFlesh)
        {
            // Wall of Flesh advances monotonically in one direction: pace at 340–460px ahead
            // (never outrun it out of weapon range, and close in if spawned far away).
            wofMarchDir = Math.Abs(target.velocity.X) > 0.2f ? Math.Sign(target.velocity.X) : -bossSide;
            if (wofMarchDir == 0) wofMarchDir = 1;
            wofGap = (actor.Center.X - target.Center.X) * wofMarchDir;
            state.Horizontal = wofGap > 620f ? -wofMarchDir : wofMarchDir;
        }
        else if (state.Horizontal == 0)
        {
            state.Horizontal = DirectionPassable(-bossSide) ? -bossSide : DirectionPassable(bossSide) ? bossSide : -bossSide;
        }

        int dir = state.Horizontal;
        float displacement = feet.X - origin.X;
        float speed = Math.Max(4.5f, Math.Max(actor.maxRunSpeed, actor.accRunSpeed));
        float runReach = speed * Horizon;

        float edgeMargin = maxHorizontal > 600f ? 176f : 96f;
        float safeEdge = destroyer ? Math.Min(680f, Math.Max(48f, maxHorizontal - edgeMargin))
            : Math.Max(48f, maxHorizontal - edgeMargin);
        if (closePrime) safeEdge = Math.Min(safeEdge, 240f);
        bool onBottomBand = feet.Y >= origin.Y + 96f;
        float effectiveEdge = bossRushing && onBottomBand && bossDist < 280f ? Math.Max(48f, safeEdge - 96f) : safeEdge;
        bool wallSoon = !wallOfFlesh && LocalTerrain.Blocked(actor, dir, 96);
        bool hitEdge = !wallOfFlesh && (displacement * dir >= effectiveEdge || wallSoon || !DirectionPassable(dir));
        bool reversePassable = !wallOfFlesh && DirectionPassable(-dir);
        // Only treat a rushing head as overhead when it actually sits directly above our head,
        // never when it is trailing behind horizontally on the same platform.
        bool headOverhead = bossRushing && bossOffset.Y < -24f && bossOffset.Y > -144f && Math.Abs(bossOffset.X) < 80f;
        bool headCrowding = bossRushing && bossDist < 260f && Math.Abs(bossOffset.Y) < 112f;
        bool urgentClose = IncomingShot || CloseArmThreat || DangerousHeadClose || Imminent || headCrowding ||
            ClosestThreatDistance < (lowLife ? 220f : 165f);

        bool TrySafeBelow(Vector2 fromFeet, bool passCurrent, out float passThroughY)
        {
            passThroughY = fromFeet.Y + 20f;
            float maxDropY = plantera ? (target.life * 2 <= target.lifeMax ? origin.Y + 152f : origin.Y + 112f) :
                destroyer ? origin.Y + 8f : origin.Y + 144f;
            if (fromFeet.Y >= maxDropY || bossOffset.Y < -320f) return false;
            float projectedAfterDrop = new Vector2(bossOffset.X, bossOffset.Y - 160f).Length();
            if (projectedAfterDrop > engageRange - 80f && !(bossRushing && bossDist < 260f)) return false;
            Vector2 probe = fromFeet;
            if (!passCurrent)
            {
                if (!LocalTerrain.TryLandingBelow(actor, fromFeet, fromFeet.Y + 144f, false, out Vector2 first) ||
                    !LocalTerrain.IsPlatform(actor, first)) return false;
                probe = first;
            }
            if (!LocalTerrain.TryLandingBelow(actor, probe, probe.Y + 208f, throughPlatform: true, out Vector2 lower) ||
                lower.Y - probe.Y < 64f || !LocalTerrain.AllowsDryFall(actor, fromFeet, lower))
                return false;
            if (plantera && lower.Y > origin.Y + 176f) return false; // Stay above deep pit ThornBalls.
            if (destroyer && lower.Y > origin.Y + 24f) return false; // Stay on upper platforms above Destroyer coils.
            passThroughY = probe.Y + 20f;
            return true;
        }
        float dropPassY = feet.Y + 20f;
        bool canDropPlatform = onPlatform
            ? TrySafeBelow(feet, true, out dropPassY)
            : !grounded && feet.Y <= origin.Y - 32f && TrySafeBelow(feet, false, out dropPassY);
        bool canDescendAir = canDropPlatform || !grounded && feet.Y < (plantera ? origin.Y + 112f : destroyer ? origin.Y + 8f : origin.Y + 128f);
        Point asphaltCheck = new Point((int)(feet.X / 16f), (int)(origin.Y / 16f));
        bool asphaltRunway = !plantera && !destroyer && !wallOfFlesh &&
            WorldGen.InWorld(asphaltCheck.X, asphaltCheck.Y, 2) &&
            Main.tile[asphaltCheck.X, asphaltCheck.Y].HasUnactuatedTile &&
            Main.tile[asphaltCheck.X, asphaltCheck.Y].TileType == TileID.Asphalt;
        // At the normal 25-tile ceiling, falling into a rising head can cost a full
        // health reserve. Use up to 15 more open tiles only during that crossing.
        bool risingHead = destroyerHeadDanger && headOffset.Y >= 0 && target.velocity.Y < 0;
        float maxClimbY = risingHead ? origin.Y - 640f : plantera ? origin.Y - (tallOrbit ? 768f : 240f) : closePrime || closeLaser ? origin.Y - 192f :
            asphaltRunway ? origin.Y - 304f : origin.Y - 400f;
        bool highBand = feet.Y <= (plantera ? origin.Y - 128f : asphaltRunway ? origin.Y - 224f : origin.Y - 288f);
        bool canAscend = ceilingClear && feet.Y > maxClimbY && canClimb;

        // Finish or update an ongoing vertical maneuver.
        // VerticalMode: 1 = climb/fly up, -1 = drop through platform, -2 = airborne fast-fall to land & recharge wings, 0 = level.
        // Spend the reserve to avoid dropping through a rising head. Normal
        // landing/recharge resumes as soon as the crossing clears.
        bool wingFuelLow = !grounded && hasWings && !infiniteFlight && fuel <= (risingHead ? 0 : 24);
        if (state.VerticalMode == -2)
        {
            // Stay in fast-fall until we actually touch down on the target runway to recharge 100% wing fuel!
            if (grounded && feet.Y >= (destroyer ? origin.Y - 168f : origin.Y - 16f) ||
                feet.Y >= (destroyer ? origin.Y - 64f : origin.Y + 156f) || now >= state.VerticalUntil)
                state.VerticalMode = 0;
        }
        else if (state.VerticalMode == -1)
        {
            float floorCap = plantera ? origin.Y + 144f :
                destroyer ? origin.Y + 16f : origin.Y + 144f;
            if (feet.Y >= state.DropPassY || feet.Y >= floorCap || now >= state.VerticalUntil)
                state.VerticalMode = 0;
        }
        else if (state.VerticalMode == 1)
        {
            bool reachedUpperBand = plantera
                ? feet.Y <= origin.Y - (tallOrbit ? 720f : 192f) || feet.Y <= maxClimbY
                : feet.Y <= state.VerticalStartY - (bossRushing ? 280f : 260f) || feet.Y <= maxClimbY;
            bool outOfAirThrust = !grounded && actor.jump == 0 && !infiniteFlight && fuel <= 0 && extraJumps == 0;
            if (reachedUpperBand || wingFuelLow || outOfAirThrust || !ceilingClear || headOverhead || now >= state.VerticalUntil)
            {
                // When finishing a high-sky wing climb, transition smoothly into a fast-fall back to the runway
                // instead of bobbing in place 2 tiles below maxClimbY.
                if (!plantera && !grounded && (highBand || wingFuelLow || asphaltRunway))
                {
                    state.VerticalMode = -2;
                    state.VerticalStartY = feet.Y;
                    state.VerticalUntil = now + 72;
                }
                else state.VerticalMode = 0;
            }
        }

        // Natural long-runway platform kiting: sprint full-length passes across the arena, using wings,
        // platform drop-throughs, and instant turnaround dashes to outrun Master speeds and break projectile leads.
        float comfortTurnDist = destroyer ? 520f :
            plantera ? 760f :
            target.ModNPC == null && target.type == NPCID.Spazmatism && target.ai[0] >= 1f ? engageRange * 0.94f :
            bossRushing ? engageRange * 0.86f : engageRange * 0.84f;
        bool tooFarAway = !wallOfFlesh && !asphaltRunway && bossSide != dir && bossDist >= comfortTurnDist;
        bool verticalClearForTurn = Math.Abs(bossOffset.Y) >= 104f || canDropPlatform || (canAscend && !headOverhead);
        bool turned = false;

        if (destroyerHeadDanger)
        {
            // Never reverse into the Master Destroyer Head (~380 dmg): sprint/fly/dash strictly away from headOffset.
            // For a nearly vertical intercept carry lateral momentum across the
            // head's path instead of braking on every change of side.
            int fleeHead = risingHead && Math.Abs(headOffset.X) < 80f && Math.Abs(actor.velocity.X) >= 4f &&
                Math.Abs(target.velocity.X) < Math.Abs(actor.velocity.X)
                ? Math.Sign(actor.velocity.X) : headOffset.X < 0 ? 1 : -1;
            if (fleeHead != dir && DirectionPassable(fleeHead))
            {
                dir = fleeHead;
                turned = true;
            }
            if (canAscend && (!highBand || headOffset.Y >= 0) && (infiniteFlight || fuel >= 18 || grounded || risingHead))
            {
                state.VerticalMode = 1;
                state.VerticalStartY = feet.Y;
                state.VerticalUntil = now + 32;
            }
        }
        else if (plantera)
        {
            // Leave a run-up for the climb. A wall or low ceiling forces
            // an earlier turn in a smaller natural cavern.
            int desiredDir = state.Horizontal != 0 ? state.Horizontal : 1;
            // Start vertical travel early in pursuit so the return pass
            // clears the boss before we reverse horizontal momentum.
            float orbitSpan = tallOrbit ? (planteraP2 ? 192f : 384f) : 720f;
            bool deepTurn = tallOrbit && planteraP2;
            float topLaneY = origin.Y - (tallOrbit ? 704f : 160f);
            float botLaneY = origin.Y + 160f;
            bool atRightWall = feet.X >= origin.X + orbitSpan || LocalTerrain.Blocked(actor, 1, 80) || displacement >= safeEdge - 64f;
            bool atLeftWall = feet.X <= origin.X - orbitSpan || LocalTerrain.Blocked(actor, -1, 80) || -displacement >= safeEdge - 64f;
            bool nearTop = feet.Y <= topLaneY + 12f;
            bool nearLow = feet.Y >= botLaneY - 16f;

            if (desiredDir > 0 && atRightWall)
            {
                if (!nearLow)
                {
                    state.VerticalMode = -1;
                    state.VerticalStartY = feet.Y;
                    state.DropPassY = botLaneY - 24f;
                    state.VerticalUntil = now + 52;
                }
                if ((feet.Y >= (deepTurn ? botLaneY - 160f : origin.Y - (tallOrbit ? 264f : 8f)) || LocalTerrain.Blocked(actor, 1, 48)) && DirectionPassable(-1))
                {
                    dir = -1;
                    turned = true;
                }
            }
            else if (desiredDir < 0 && atLeftWall)
            {
                if (!nearTop && canAscend)
                {
                    state.VerticalMode = 1;
                    state.VerticalStartY = feet.Y;
                    state.VerticalUntil = now + 56;
                }
                if ((feet.Y <= (deepTurn ? topLaneY + 160f : origin.Y + (tallOrbit ? -320f : 8f)) || !ceilingClear || LocalTerrain.Blocked(actor, -1, 48)) && DirectionPassable(1))
                {
                    dir = 1;
                    turned = true;
                }
            }
            else if (hitEdge && reversePassable)
            {
                dir = -dir;
                turned = true;
            }
            else
            {
                // Break the straight seed line once per crossing. Keep the middle
                // platform as the fallback, and leave corner turns to the orbit.
                float along = displacement * desiredDir;
                // If pursuit cuts across the lane, move off it before the body
                // reaches us. Keep orbiting when the boss is already trailing.
                float ahead = bossOffset.X * desiredDir;
                bool crossingPursuit = planteraP2 && ahead is > 0f and < 360f &&
                    Math.Abs(bossOffset.Y) < 144f;
                bool crossMiddle = !IncomingShot && (crossingPursuit ||
                    !planteraP2 && along is > -280f and < 32f);
                if (crossMiddle && desiredDir > 0 && feet.Y < origin.Y - 48f && canDescendAir)
                {
                    state.VerticalMode = -1;
                    state.DropPassY = origin.Y - 48f;
                    state.VerticalUntil = now + 24;
                }
                else if (crossMiddle && desiredDir < 0 && feet.Y > origin.Y + 48f && canAscend && !headOverhead)
                {
                    state.VerticalMode = 1;
                    state.VerticalStartY = feet.Y;
                    state.VerticalUntil = now + 16;
                }
                else if (!crossMiddle && desiredDir > 0 && !nearTop && canAscend && (grounded || infiniteFlight || fuel >= 18))
                {
                    state.VerticalMode = 1;
                    state.VerticalStartY = feet.Y;
                    state.VerticalUntil = now + 44;
                }
                else if (!crossMiddle && desiredDir < 0 && !nearLow && feet.Y < botLaneY - 24f)
                {
                    state.VerticalMode = -1;
                    state.VerticalStartY = feet.Y;
                    state.DropPassY = botLaneY - 24f;
                    state.VerticalUntil = now + 48;
                }
            }
        }
        else if (hitEdge && reversePassable)
        {
            // When turning at the runway edge against a spinning/rushing boss at the same Y height,
            // climb OVER or drop UNDER it first so we never reverse flat head-on into the skull.
            bool rushingSameBand = bossRushing && bossSide == -dir && bossDist < 300f && Math.Abs(bossOffset.Y) < 112f;
            if (rushingSameBand && displacement * dir < maxHorizontal - 120f)
            {
                if (!highBand && canAscend && !headOverhead && (infiniteFlight || fuel >= 18 || grounded))
                {
                    state.VerticalMode = 1;
                    state.VerticalStartY = feet.Y;
                    state.VerticalUntil = now + 40;
                }
                else if (highBand && canDropPlatform)
                {
                    state.VerticalMode = -1;
                    state.VerticalStartY = feet.Y;
                    state.DropPassY = dropPassY;
                    state.VerticalUntil = now + 26;
                }
                else
                {
                    dir = -dir;
                    turned = true;
                }
            }
            else
            {
                dir = -dir;
                turned = true;
            }
        }
        else if (kingSlime && bossSide == dir && Math.Abs(bossOffset.X) < 300f &&
            Math.Abs(bossOffset.Y) < target.height + actor.height && reversePassable &&
            -displacement * dir < safeEdge - 160f)
        {
            // Leave braking room before meeting a large hopping hitbox on the same platform.
            dir = -dir;
            turned = true;
        }
        else if (tooFarAway && reversePassable && now >= state.LastTurnTick + (destroyer ? 54u : bossRushing ? 48u : 46u) &&
            (!bossRushing || verticalClearForTurn))
        {
            if (bossRushing && Math.Abs(bossOffset.Y) < 96f && bossDist < engageRange - 120f)
            {
                if (state.VerticalMode == 0)
                {
                    if ((highBand || bossOffset.Y <= 0) && canDropPlatform)
                    {
                        state.VerticalMode = -1;
                        state.VerticalStartY = feet.Y;
                        state.DropPassY = dropPassY;
                        state.VerticalUntil = now + 24;
                    }
                    else if (canAscend && !headOverhead)
                    {
                        state.VerticalMode = 1;
                        state.VerticalStartY = feet.Y;
                        state.VerticalUntil = now + 34;
                    }
                }
            }
            else
            {
                float fwdCost = Cost(new Vector2(dir * runReach, 0));
                float revCost = Cost(new Vector2(-dir * runReach, 0));
                if (bossDist >= engageRange - 140f || revCost <= fwdCost + 90f)
                {
                    dir = -dir;
                    turned = true;
                }
            }
        }

        // During Destroyer, stay on the upper platform band (above coils) whenever we dip onto the middle/lower bands.
        if (destroyer && state.VerticalMode == 0 && feet.Y > origin.Y - 96f && canAscend &&
            (grounded || infiniteFlight || fuel >= 24))
        {
            state.VerticalMode = 1;
            state.VerticalStartY = feet.Y;
            state.VerticalUntil = now + 30;
        }

        if (turned)
        {
            state.Horizontal = dir;
            state.LastTurnTick = now;
        }
        else if (!DirectionPassable(dir))
        {
            return false;
        }

        // Pair turnarounds with a vertical arc (orbital loop in enclosed caverns like Plantera/Queen Bee/BoC,
        // and clean jump-over/drop-under arcs on open arenas) so we never reverse flat into bosses or shots.
        if (turned && !destroyerHeadDanger && !plantera && (bossDist < 620f || hasThreat || wallSoon))
        {
            bool preferDrop = wallSoon || plantera
                ? feet.Y < origin.Y - 16f
                : highBand || (bossRushing && bossOffset.Y <= 16f && feet.Y < origin.Y + 64f);
            if (preferDrop && canDropPlatform)
            {
                state.VerticalMode = -1;
                state.VerticalStartY = feet.Y;
                state.DropPassY = dropPassY;
                state.VerticalUntil = now + 26;
            }
            else if (canAscend && !headOverhead && (feet.Y >= origin.Y - 96f || threatOffset.Y >= -32f || plantera) &&
                (infiniteFlight || fuel >= 22 || grounded))
            {
                state.VerticalMode = 1;
                state.VerticalStartY = feet.Y;
                state.VerticalUntil = now + 34;
            }
            else if (canDropPlatform)
            {
                state.VerticalMode = -1;
                state.VerticalStartY = feet.Y;
                state.DropPassY = dropPassY;
                state.VerticalUntil = now + 26;
            }
        }

        // Approaching the runway edge while a boss is rushing/spinning: ascend high & early so we soar OVER it on turnaround
        // instead of getting pinned flat on the middle/bottom platform.
        if (!wallOfFlesh && !plantera && bossRushing && state.VerticalMode == 0 && !highBand && canAscend && !headOverhead &&
            displacement * dir >= effectiveEdge - 360f && bossDist < 580f && (infiniteFlight || fuel >= 22 || grounded))
        {
            state.VerticalMode = 1;
            state.VerticalStartY = feet.Y;
            state.VerticalUntil = now + 52;
        }

        // When a hovering boss climbs far overhead, ascend a layer to keep clean line of sight.
        if (state.VerticalMode == 0 && !bossRushing && !highBand && canAscend &&
            bossOffset.Y < -260f && bossDist >= engageRange * 0.6f && (infiniteFlight || fuel >= 30 || grounded))
        {
            state.VerticalMode = 1;
            state.VerticalStartY = feet.Y;
            state.VerticalUntil = now + 30;
        }

        // Real-time 2D threat & projectile evasion (CAN interrupt an active climb/drop if an incoming laser,
        // seed, or rushing head intersects our current trajectory!).
        if (IncomingShot || Imminent || state.VerticalMode == 0 && (hasThreat || bossRushing && bossDist < 320f || LocalTerrain.Blocked(actor, dir, 32)))
        {
            // Model real mid-air gravity: airborne players cannot hover at dy=0; releasing Jump falls under gravity.
            float upDy = hasWings ? Math.Clamp(actor.velocity.Y * 4f - 120f, -168f, -56f) : -112f;
            float downDy = grounded ? 104f : Math.Clamp(actor.velocity.Y * 10f + 56f, 24f, 160f);
            float flatDy = grounded ? 0f : downDy;
            float flatCost = Cost(new Vector2(dir * runReach, flatDy));
            bool blockedAhead = LocalTerrain.Blocked(actor, dir, 32);
            bool lowFuelFalling = state.VerticalMode == -2 && !grounded && hasWings && !infiniteFlight && fuel < 48;
            bool safeClimb = canAscend && !headOverhead && !lowFuelFalling &&
                (!highBand || (CloseArmThreat || IncomingShot || bossRushing) && feet.Y > maxClimbY + 24f);
            float upCost = safeClimb ? Cost(new Vector2(dir * runReach, upDy)) : float.PositiveInfinity;
            float downCost = canDescendAir ? Cost(new Vector2(dir * runReach, downDy)) : float.PositiveInfinity;

            if (blockedAhead && state.VerticalMode == 0 && canAscend && !headOverhead)
            {
                state.VerticalMode = 1;
                state.VerticalStartY = feet.Y;
                state.VerticalUntil = now + 24;
            }
            else if (IncomingShot || Imminent)
            {
                // Only interrupt a clean diagonal climb/fall when our current trajectory faces a real collision
                // (never jitter mid-air over harmless near-misses). On Asphalt runways, hop crisply over direct shots!
                float currentCost = state.VerticalMode == 1 ? upCost :
                    state.VerticalMode is -1 or -2 || !grounded ? downCost : flatCost;
                // React earlier to a predicted laser impact, without diving toward the head.
                float interruptThreshold = asphaltRunway || destroyer && IncomingShot && !destroyerHeadDanger ? 90f : 160f;
                if (destroyerHeadDanger && headOffset.Y > 0) downCost = float.PositiveInfinity;
                if (currentCost >= interruptThreshold)
                {
                    if (grounded && flatCost <= upCost && flatCost <= downCost && flatCost + 60f < currentCost && state.VerticalMode != 0)
                    {
                        state.VerticalMode = 0;
                    }
                    else if (downCost <= upCost && downCost + 60f < currentCost && canDescendAir)
                    {
                        state.VerticalMode = canDropPlatform ? -1 : -2;
                        state.VerticalStartY = feet.Y;
                        state.DropPassY = dropPassY;
                        state.VerticalUntil = now + (canDropPlatform ? 24u : 48u);
                    }
                    else if (upCost + 60f < currentCost && safeClimb)
                    {
                        state.VerticalMode = 1;
                        state.VerticalStartY = feet.Y;
                        state.VerticalUntil = now + (asphaltRunway ? 22u : hasWings ? 40u : 20u);
                    }
                }
            }
            else if (state.VerticalMode == 0 && (urgentClose || bossRushing && bossDist < 320f))
            {
                if (CloseArmThreat && threatOffset.Y >= -32f && safeClimb) upCost -= 70f;
                if (plantera && feet.Y >= origin.Y + 48f && canDropPlatform) downCost += 120f;
                if (highBand && canDropPlatform && (headCrowding || headOverhead || CloseArmThreat)) downCost -= 95f;
                else if (feet.Y >= origin.Y - 16f && canDropPlatform) downCost += 35f;
                if (!infiniteFlight && hasWings && fuel < 32 && canDropPlatform) downCost -= 55f;
                if ((headCrowding || headOverhead) && canDropPlatform) downCost -= 110f;

                if (downCost <= upCost && downCost + 10f < flatCost && canDropPlatform)
                {
                    state.VerticalMode = -1;
                    state.VerticalStartY = feet.Y;
                    state.DropPassY = dropPassY;
                    state.VerticalUntil = now + 24;
                }
                else if (upCost + 10f < flatCost && safeClimb)
                {
                    state.VerticalMode = 1;
                    state.VerticalStartY = feet.Y;
                    state.VerticalUntil = now + (highBand ? 20u : hasWings ? 32u : 20u);
                }
                else if (bossRushing && bossDist < 320f && safeClimb && feet.Y >= origin.Y - 220f)
                {
                    // Diagonal wing flight (~9.4 px/t) cleanly outruns spinning Skeletron Prime & Skeletron (~8.0 px/t).
                    state.VerticalMode = 1;
                    state.VerticalStartY = feet.Y;
                    state.VerticalUntil = now + 48;
                }
                else if ((headCrowding || bossRushing && bossDist < 240f || CloseArmThreat && bossDist >= 470f) && canDropPlatform)
                {
                    state.VerticalMode = -1;
                    state.VerticalStartY = feet.Y;
                    state.DropPassY = dropPassY;
                    state.VerticalUntil = now + 24;
                }
                else if ((CloseArmThreat || bossRushing && bossDist < 240f) && safeClimb)
                {
                    state.VerticalMode = 1;
                    state.VerticalStartY = feet.Y;
                    state.VerticalUntil = now + 24;
                }
            }
        }

        // On an Asphalt runway, hug the Asphalt for 90+ mph sprint speed and NEVER hover flat in mid-air!
        // Only jump early (310px) when the boss is actually approaching HEAD-ON (moving opposite or stationary);
        // if the boss is hovering/moving in our same direction, stay at 90 mph on Asphalt until close (230px)!
        bool bossApproachingHeadOn = target.velocity.X * dir <= 2f;
        bool closingHeadOnAsphalt = asphaltRunway && dir == bossSide && Math.Abs(bossOffset.Y) < 120f &&
            (bossDist < 230f || bossApproachingHeadOn && bossDist < 310f);
        bool threatAheadOnAsphalt = asphaltRunway && ClosestThreatDistance < 280f &&
            ClosestThreatOffset.X * dir > 0f && Math.Abs(ClosestThreatOffset.Y) < 112f &&
            (ClosestThreatDistance < 200f || bossApproachingHeadOn && Math.Abs(actor.velocity.X) > 10f);
        bool closeBossAheadOnAsphalt = closingHeadOnAsphalt || threatAheadOnAsphalt;
        bool asphaltPaceHop = asphaltRunway && grounded && dir != bossSide && bossDist > 900f && state.VerticalMode == 0;
        if ((closeBossAheadOnAsphalt || asphaltPaceHop) && state.VerticalMode != 1 && canAscend && !headOverhead &&
            (grounded || infiniteFlight || fuel >= 20))
        {
            state.VerticalMode = 1;
            state.VerticalStartY = feet.Y;
            state.VerticalUntil = now + (closeBossAheadOnAsphalt ? 24u : 18u);
        }
        else if (asphaltRunway && !closeBossAheadOnAsphalt && state.VerticalMode == 0 && !IncomingShot && !Imminent &&
            (!grounded || feet.Y < origin.Y - 16f))
        {
            state.VerticalMode = -2;
            state.VerticalStartY = feet.Y;
            state.VerticalUntil = now + 72;
        }

        // Proactive vertical weaving against ranged barrage & linear-charge bosses (Twins lasers/flames/dashes,
        // Prime Laser, Destroyer lasers, Queen Bee charges/stingers, EoC dashes, WoF lasers) so zero-lead shots & dashes miss cleanly.
        // Skip blind sky-weaving on Asphalt runways (stay fast on Asphalt and hop reactively over direct shots/charges).
        bool sameHeightLine = Math.Abs(bossOffset.Y) < 96f && !plantera;
        bool chargeWeave = !plantera && !kingSlime && tactics.Pattern == AttackPattern.Charge;
        bool barrageWeave = !destroyerHeadDanger && !plantera && !asphaltRunway && (tactics.Pattern == AttackPattern.Barrage || chargeWeave || wallOfFlesh || sameHeightLine && bossDist < 560f) &&
            state.VerticalMode == 0 && bossDist < 720f && now >= state.LastWeaveTick + (Main.masterMode ? 8u : 28u);
        if (barrageWeave)
        {
            if (highBand && !grounded)
            {
                // High in open sky above top platform: fast-fall cleanly back to the lower platform to break laser leads & recharge wings.
                state.VerticalMode = -2;
                state.VerticalStartY = feet.Y;
                state.VerticalUntil = now + 72;
                state.LastWeaveTick = now;
            }
            else if (highBand && canDropPlatform)
            {
                state.VerticalMode = -1;
                state.VerticalStartY = feet.Y;
                state.DropPassY = dropPassY;
                state.VerticalUntil = now + 24;
                state.LastWeaveTick = now;
            }
            else if (canAscend && !headOverhead && (grounded || infiniteFlight || fuel >= 30))
            {
                state.VerticalMode = 1;
                state.VerticalStartY = feet.Y;
                state.VerticalUntil = now + (hasWings ? 52u : 18u);
                state.LastWeaveTick = now;
            }
            else if (canDropPlatform)
            {
                state.VerticalMode = -1;
                state.VerticalStartY = feet.Y;
                state.DropPassY = dropPassY;
                state.VerticalUntil = now + 24;
                state.LastWeaveTick = now;
            }
        }

        // Safe horizontal dash burst (supports airborne wing/platform dashes!):
        // 1) Instant turnaround dash: fires strictly right after turning (never randomly mid-runway, never outward near edge,
        //    and NEVER when dashing into a projectile/boss increases Cost).
        // 2) Threat evasion dash: bursts clear of Destroyer Head, imminent charges, lasers, or close appendages.
        // 3) Shield of Cthulhu emergency counter-dash: bonks an unavoidable head-on rush for i-frames + bounce.
        int dash = 0;
        if (NativeDash.CanStartNow(actor) && now >= state.LastDashTick + 22)
        {
            var dashSys = Terraria.ModLoader.ModContent.GetInstance<NativeDash>();
            var tasks = Terraria.ModLoader.ModContent.GetInstance<MultiplayerTasks>();
            bool combatAllowed = demo.Role.AllowCombat && !tasks.HoldFire;
            if (dashSys != null)
            {
                var cap = dashSys.EvaluateCapability(actor, demo.ActorGeneration);
                float reach = Math.Clamp(cap.EstimatedReach, 48f, 160f);
                bool safeOutwardRoom = wallOfFlesh || displacement * dir < safeEdge - 140f;
                bool spazP2Flame = target.ModNPC == null && target.type == NPCID.Spazmatism && target.ai[0] >= 3f;
                // Shield of Cthulhu (dashType == 2) bounces the player BACKWARDS on NPC contact!
                // Never dash with EoCShield when overlapping or facing a close boss/twin/arm hitbox (prevents bonk-loop trapping).
                bool eocBonkTrap = actor.dashType == 2 && (Overlapping ||
                    Math.Abs(bossOffset.Y) < 128f && bossOffset.X * dir > -64f && bossOffset.X * dir < 420f ||
                    ClosestThreatDistance < 400f && Math.Abs(ClosestThreatOffset.Y) < 128f && ClosestThreatOffset.X * dir > -64f && ClosestThreatOffset.X * dir < 380f);
                bool dashingIntoRush = eocBonkTrap ||
                    (bossRushing && dir == bossSide && bossDist < 280f && Math.Abs(bossOffset.Y) < 120f) ||
                    (spazP2Flame && dir == bossSide && bossDist < 420f);
                bool fastOnAsphalt = asphaltRunway && grounded && actor.velocity.X * dir > 12f;
                bool recentTurn = turned || now <= state.LastTurnTick + 5;
                bool wantTurnDash = !dashingIntoRush && recentTurn && actor.velocity.X * dir < 3.5f &&
                    (bossRushing || IncomingShot || Imminent || bossDist < 720f);
                bool wantEvadeDash = !dashingIntoRush && !fastOnAsphalt && (destroyerHeadDanger || Imminent || IncomingShot || CloseArmThreat || DangerousHeadClose ||
                    bossRushing && bossDist < 260f);
                if (safeOutwardRoom && (wantTurnDash || wantEvadeDash))
                {
                    Vector2 dashGoal = feet + new Vector2(dir * reach, 0);
                    if ((wallOfFlesh || Math.Abs(dashGoal.X - origin.X) <= maxHorizontal - 120f) &&
                        demo.CanTargetRouteX(actor, dashGoal.X) &&
                        BossTactics.AllowsStation(actor, target, dashGoal))
                    {
                        var safety = dashSys.AssessAirborneDashSafety(actor, feet, dashGoal, dir, demo.ActorGeneration,
                            combatAllowed);
                        if (safety.IsSafe)
                        {
                            float dashTravel = Math.Min(reach, cap.EstimatedSpeed * Math.Min(Horizon, Math.Max(6, cap.EstimatedActiveTicks)));
                            float dashVy = state.VerticalMode == 1 ? -96f : state.VerticalMode == -1 ? 96f : 0f;
                            float runCost = Cost(new Vector2(dir * runReach, dashVy));
                            float dashCost = Cost(new Vector2(dir * dashTravel, dashVy));
                            // Never dash into a strictly worse hazard (prevents dashing straight into Twin lasers, Plantera ThornBalls, or spinning Prime).
                            // On Plantera, allow clean corner turnaround dashes when dashCost is safe so we never stall at corners.
                            bool planteraCleanDash = !plantera || dashCost <= 15f && (recentTurn || target.life * 2 <= target.lifeMax);
                            if (planteraCleanDash && (wantTurnDash && dashCost <= runCost ||
                                dashCost + 25f < runCost ||
                                (destroyerHeadDanger || bossRushing && bossDist < 220f) && dashCost <= runCost))
                            {
                                dash = dir;
                                state.LastDashTick = now;
                            }
                        }
                    }
                }
            }
        }

        bool wantJump = false;
        int vertical = 0;
        if (wingFuelLow || state.VerticalMode == -2)
        {
            // Fast-fall to the platform at full gravity (~10 px/t) to recharge 100% wing fuel
            // and sweep 25+ vertical tiles through laser/flame lines instead of bobbing in place!
            // On open arenas (non-Destroyer/Plantera), drop through the upper platform (origin.Y - 160) to land on
            // the middle runway (origin.Y) for a huge 400px diagonal dodge sweep.
            if (wingFuelLow && state.VerticalMode != -2)
            {
                state.VerticalMode = -2;
                state.VerticalUntil = now + 72;
            }
            state.ReleaseJumpPulse = false;
            wantJump = false;
            vertical = !destroyer && !plantera && feet.Y < origin.Y - 24f ? 1 : 0;
        }
        else if (state.VerticalMode == -1)
        {
            vertical = 1;
        }
        else if (state.VerticalMode == 1)
        {
            // Grounded jumps require releaseJump == true for 1 tick before pressing Jump again;
            // standalone rocket boots and extra jumps likewise need a 1-tick release after ground jump ends.
            bool needsRelease = grounded && !actor.releaseJump ||
                !grounded && actor.jump == 0 && !hasWings &&
                (extraJumps > 0 && !actor.releaseJump || actor.rocketBoots > 0 && actor.rocketTime > 0 && !actor.rocketRelease);
            if (needsRelease && !state.ReleaseJumpPulse)
            {
                state.ReleaseJumpPulse = true;
                wantJump = false;
            }
            else
            {
                state.ReleaseJumpPulse = false;
                wantJump = true;
            }
        }
        else
        {
            state.ReleaseJumpPulse = false;
            // Controlled wing glide ONLY when well-fueled and falling below the arena (never hover flat mid-air!).
            if (!grounded && hasWings && !bossRushing && actor.velocity.Y > 5.5f && (infiniteFlight || fuel > 36) &&
                feet.Y > origin.Y + 144f)
                wantJump = true;
        }

        // Keep continuous horizontal momentum and pull back cleanly before the engagement boundary.
        int outHorizontal = dir;
        if (wallOfFlesh && wofGap is > 440f and <= 620f && !IncomingShot && ClosestThreatDistance > 200f)
        {
            // Hold position briefly on the Underworld bridge so we stay in crisp weapon range of WoF Eyes
            // instead of outrunning Master WoF's slow early-phase march speed past EngageRange.
            outHorizontal = 0;
            dash = 0;
        }
        // In a short Prime or Retinazer engagement the boss can cross the remaining 100 px
        // while the actor brakes. Account for relative motion without extending the leash.
        float projectedRange = closePrime || closeLaser
            ? Math.Max(bossDist, (bossOffset + (target.velocity - actor.velocity) * Horizon).Length())
            : bossDist;
        if (!wallOfFlesh && bossSide != dir && projectedRange >= engageRange - 100f && DirectionPassable(bossSide))
        {
            outHorizontal = bossSide;
            if (closePrime || closeLaser) dash = 0;
            state.Horizontal = bossSide;
            state.LastTurnTick = now;
            if (state.VerticalMode == 0 && (Imminent || CloseArmThreat || bossRushing && Math.Abs(bossOffset.Y) < 96f))
            {
                if (canDropPlatform && (highBand || bossOffset.Y <= 0) && !plantera)
                { vertical = 1; state.VerticalMode = -1; state.DropPassY = dropPassY; state.VerticalUntil = now + 24; }
                else if (canAscend && !headOverhead)
                { wantJump = true; state.VerticalMode = 1; state.VerticalStartY = feet.Y; state.VerticalUntil = now + 26; }
            }
        }

        if (closePrime && tactics.Pattern == AttackPattern.Hover)
        {
            // The hovering head follows climbs with a delay. Diving through
            // platforms as it rises can lose it even inside the horizontal leash.
            dash = 0;
            if (!IncomingShot && !Imminent && !CloseArmThreat)
            {
                vertical = 0;
                wantJump = bossOffset.Y < -300f && actor.velocity.Y >= 0 && canClimb &&
                    ceilingClear && (!grounded || actor.releaseJump);
                if (Math.Abs(bossOffset.X) > 120f && DirectionPassable(bossSide))
                    outHorizontal = bossSide;
                else if (Math.Abs(bossOffset.X) <= 120f)
                    outHorizontal = 0;
            }
        }
        if (!wallOfFlesh && displacement * outHorizontal >= safeEdge)
        {
            int inward = -Math.Sign(displacement);
            outHorizontal = DirectionPassable(inward) ? inward : 0;
            if (outHorizontal != 0) state.Horizontal = outHorizontal;
        }

        command = new KiteCommand(outHorizontal, vertical, wantJump, dash);
        return true;
    }

    // Compare clearances throughout the short forecast, including nearby hazards outside the current path.
    private float Cost(Vector2 displacement)
    {
        float cost = 0;
        for (int i = 0; i < count; i++)
        {
            Hazard h = nearby[i];
            bool first = true;
            for (int t = 1; t <= h.Ticks; t++)
            {
                Vector2 d = h.At(t) - displacement * (t / (float)Horizon);
                float clearance = Math.Max(Math.Abs(d.X) - h.Extent.X, Math.Abs(d.Y) - h.Extent.Y);
                // Entering the hitbox earlier is worse than buying time, even if crossing it is fast.
                // Scale by h.Ticks (up to ShotHorizon=30), NEVER Horizon=16, so late hits (t=18..30) never go negative!
                if (first && clearance <= 0)
                {
                    cost += 80 * Math.Max(1, h.Ticks + 1 - t);
                    first = false;
                }
                cost += Math.Clamp(20 - clearance, 0, 48) * (h.Shot ? 2 : 1);
            }
        }
        return cost;
    }
}
