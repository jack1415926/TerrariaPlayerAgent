using System;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace TerrariaPlayerAgent.Common;

// Rebuilt on the game thread before arbitration. No simulation, hooks or retained entity references.
internal sealed class CombatRisk
{
    private const int Horizon = 14, MaxShots = 16;
    private readonly record struct Hazard(Vector2 Offset, Vector2 Velocity, Vector2 Extent,
        int Damage, int Ticks, bool Shot, float GravityStart, int Updates)
    {
        internal Vector2 At(int tick)
        {
            float falling = Math.Max(0, tick * (float)Updates - GravityStart);
            return Offset + Velocity * tick + new Vector2(0, 0.035f * falling * (falling + 1));
        }
    }

    private readonly Hazard[] nearby = new Hazard[MaxShots + 8];
    private readonly float[] importance = new float[MaxShots + 8];
    private int count, bodiesStart;
    internal int Contacts { get; private set; }
    internal int ExpectedLoss { get; private set; }
    internal bool Overlapping { get; private set; }
    internal bool IncomingShot { get; private set; }
    internal bool BossRush { get; private set; }
    private int armParent = -1;
    internal bool Imminent => Contacts > 0;
    internal bool Critical(Player actor) => Imminent && actor.statLife <= ExpectedLoss + actor.statLifeMax2 / 5;

    internal void Clear()
    {
        armParent = -1;
        bodiesStart = count = Contacts = ExpectedLoss = 0;
        BossRush = IncomingShot = Overlapping = false;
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
            if (p == null || !p.active || !p.hostile || p.damage <= 0 || p.timeLeft <= 0 || !actor.WithinRange(p.Center, 384)) continue;
            Vector2 delta = p.Center - actor.Center;
            Vector2 relative = p.velocity * p.MaxUpdates - actor.velocity;
            int horizon = ShotTicks(p);
            float time = Math.Clamp(-Vector2.Dot(delta, relative) / Math.Max(1, relative.LengthSquared()), 0, horizon);
            Vector2 extent = (p.Size + actor.Size) / 2;
            float radius = extent.Length() + 16;
            Vector2 gap = delta + relative * time;
            if (gap.LengthSquared() > radius * radius) continue;
            // Nearby misses still inform evasion, but cannot fill all 16 slots
            // ahead of a later shot on a direct collision course.
            if (Math.Abs(gap.X) > extent.X || Math.Abs(gap.Y) > extent.Y) time += Horizon + 1;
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
            // AI_001 hostile wooden arrow: +0.07 from ai[0] == 20, per native sub-update.
            var hazard = new Hazard(p.Center - actor.Center, p.velocity * updates, (p.Size + actor.Size) / 2,
                p.damage, ticks, true, arrow ? Math.Max(0, 19 - p.ai[0]) : float.PositiveInfinity, updates);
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
            ProjectileID.DeathLaser => Horizon,
            ProjectileID.WoodenArrowHostile when !p.wet => Horizon,
            ProjectileID.Skull => 8,
            _ => 4
        };
        return Math.Min(limit, (int)Math.Ceiling((double)p.timeLeft / p.MaxUpdates));
    }

    internal bool ObserveBody(Player actor, NPC npc)
    {
        if (!npc.active || npc.life <= 0 || npc.friendly || npc.damage <= 0 || npc.type == NPCID.TargetDummy ||
            !actor.WithinRange(npc.Center, 256) || !npc.noTileCollide &&
            !Collision.CanHitLine(actor.position, actor.width, actor.height, npc.position, npc.width, npc.height)) return false;
        bool impact = Add(actor, Body(actor, npc));
        if (impact && BossTactics.Read(npc).Rush) BossRush = true;
        if (impact && npc.ModNPC == null && npc.type is NPCID.PrimeSaw or NPCID.PrimeVice &&
            npc.ai[1] >= 0 && npc.ai[1] < Main.maxNPCs && npc.ai[1] == (int)npc.ai[1] &&
            Main.npc[(int)npc.ai[1]] is { active: true, type: NPCID.SkeletronPrime })
            armParent = (int)npc.ai[1];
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
            ExpectedLoss = (int)Math.Min(actor.statLifeMax2, (long)ExpectedLoss + Math.Max(1, h.Damage - (int)actor.statDefense / 2));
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
                if (first && clearance <= 0)
                {
                    cost += 80 * (Horizon + 1 - t);
                    first = false;
                }
                cost += Math.Clamp(20 - clearance, 0, 48) * (h.Shot ? 2 : 1);
            }
        }
        return cost;
    }
}
