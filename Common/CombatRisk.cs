using System;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace TerrariaPlayerAgent.Common;

// Rebuilt on the game thread before arbitration. No simulation, hooks or retained entity references.
internal sealed class CombatRisk
{
    private const int Horizon = 16, ShotHorizon = 30, MaxShots = 24, MaxBeams = 64, MaxTrails = 128;
    private readonly record struct Hazard(Vector2 Offset, Vector2 Velocity, Vector2 Extent,
        int Damage, int Ticks, bool Shot, float GravityStart, int Updates, float Gravity = 0.07f)
    {
        internal Vector2 At(int tick)
        {
            float falling = Math.Max(0, tick * (float)Updates - GravityStart);
            return Offset + Velocity * tick + new Vector2(0, 0.5f * Gravity * falling * (falling + 1));
        }
    }

    // Covers sweeping/telegraphed beam projectiles whose Terraria Colliding() uses CheckAABBvLineCollision
    // (Empress FairyQueenSunDance 923, FairyQueenLance 919 telegraph, Moon Lord PhantasmalDeathray 455).
    private readonly record struct BeamHazard(Vector2 OriginOffset, Vector2 OriginVelocity,
        float BaseAngle, float AngularVelocity, float RotateOffsetTicks,
        float Length, float HalfWidth, int Damage, int StartTick, int EndTick)
    {
        internal float ClearanceAt(int tick, Vector2 actorDisp)
        {
            Vector2 orig = OriginOffset + OriginVelocity * tick - actorDisp;
            float theta = BaseAngle + AngularVelocity * Math.Max(0f, tick - RotateOffsetTicks);
            Vector2 dir = new(MathF.Cos(theta), MathF.Sin(theta));
            float proj = Math.Clamp(Vector2.Dot(-orig, dir), 0f, Length);
            return (orig + dir * proj).Length() - HalfWidth;
        }
    }

    private readonly Hazard[] nearby = new Hazard[MaxShots + 10];
    private readonly float[] importance = new float[MaxShots + 10];
    private readonly BeamHazard[] beams = new BeamHazard[MaxBeams];
    private readonly Hazard[] trails = new Hazard[MaxTrails];
    private readonly float[] trailImportance = new float[MaxTrails];
    private readonly (float MinX, float MaxX, float MinY, float MaxY, int Damage)[] tornadoes = new (float, float, float, float, int)[4];
    private int count, bodiesStart, beamCount, trailCount, tornadoCount;
    internal int Contacts { get; private set; }
    internal int ExpectedLoss { get; private set; }
    internal bool Overlapping { get; private set; }
    internal bool IncomingShot { get; private set; }
    internal bool BossRush { get; private set; }
    internal bool CloseArmThreat { get; private set; }
    internal bool DangerousHeadClose { get; private set; }
    internal bool TornadoThreat { get; private set; }
    internal bool DeathrayActive { get; private set; }
    internal Vector2 DeathrayOrigin { get; private set; }
    internal float DeathrayAngle { get; private set; }
    internal float DeathrayOmega { get; private set; }
    internal Vector2 ClosestThreatOffset { get; private set; }
    internal float ClosestThreatDistance { get; private set; } = float.PositiveInfinity;
    private int armParent = -1;
    internal bool Imminent => Contacts > 0;
    internal bool Critical(Player actor) => Imminent &&
        actor.statLife <= ExpectedLoss + actor.statLifeMax2 / (Main.masterMode ? 4 : 5);

    internal void Clear()
    {
        armParent = -1;
        bodiesStart = count = beamCount = trailCount = tornadoCount = Contacts = ExpectedLoss = 0;
        BossRush = IncomingShot = Overlapping = CloseArmThreat = DangerousHeadClose = TornadoThreat = DeathrayActive = false;
        DeathrayOrigin = Vector2.Zero;
        DeathrayAngle = DeathrayOmega = 0f;
        ClosestThreatOffset = Vector2.Zero;
        ClosestThreatDistance = float.PositiveInfinity;
    }

    internal void Observe(Player actor)
    {
        Clear();
        // Retain the earliest plausible arrivals, not the first occupied projectile slots.
        Span<(float Time, int Slot)> shots = stackalloc (float, int)[MaxShots];
        int used = 0;
        float bestDeathrayAhead = float.PositiveInfinity;
        for (int i = 0; i < Main.maxProjectiles; i++)
        {
            Projectile p = Main.projectile[i];
            if (p == null || !p.active || !p.hostile || p.timeLeft <= 0) continue;

            // VortexVortexLightning (578) has damage==0 while telegraphing for 90 ticks before firing
            // VortexLightning (580) at 40 px/tick along ai[1] with full oldPos[] trail collision.
            if (p.type == ProjectileID.VortexVortexLightning)
            {
                if (p.ai[0] >= 55f && p.ai[0] <= 90f && actor.WithinRange(p.Center, 1600f))
                {
                    int startTick = Math.Max(0, (int)MathF.Ceiling(90f - p.ai[0]));
                    int endTick = Math.Min(ShotHorizon, startTick + 14);
                    if (startTick <= ShotHorizon)
                        AddBeam(actor, new BeamHazard(p.Center - actor.Center, Vector2.Zero, p.ai[1],
                            0f, 0f, 1200f, 68f, 160, startTick, endTick));
                }
                continue;
            }
            if (p.damage <= 0) continue;

            // Special line-collision beams (Terraria 1.4.4.9 Projectile.Colliding) whose Center sits on the boss.
            if (p.type == ProjectileID.FairyQueenSunDance && p.localAI[0] < 172f && actor.WithinRange(p.Center, 960f))
            {
                float tNow = p.localAI[0];
                Vector2 parentVel = Vector2.Zero;
                int ownerNpc = (int)p.ai[1];
                if (ownerNpc >= 0 && ownerNpc < Main.maxNPCs && Main.npc[ownerNpc] is { active: true, type: NPCID.HallowBoss } empress)
                    parentVel = empress.velocity;
                float baseAngle = tNow >= 50f ? p.rotation : p.ai[0];
                float rotDelay = Math.Max(0f, 50f - tNow);
                int startTick = Math.Max(0, (int)MathF.Ceiling(60f - tNow));
                int endTick = Math.Min(ShotHorizon, Math.Max(startTick + 1, (int)(172f - tNow)));
                if (startTick <= ShotHorizon)
                {
                    float scale = Math.Max(0.6f, p.scale);
                    AddBeam(actor, new BeamHazard(p.Center - actor.Center, parentVel, baseAngle,
                        0.34906587f / 130f, rotDelay, 860f * scale, 46f * scale + 20f, p.damage * 2, startTick, endTick));
                }
                continue;
            }
            if (p.type == ProjectileID.PhantasmalDeathray && p.scale > 0.02f && actor.WithinRange(p.Center, 2200f))
            {
                float len = Math.Max(p.localAI[1], 1600f);
                Vector2 parentVel = Vector2.Zero;
                int ownerNpc = (int)p.ai[1];
                if (ownerNpc >= 0 && ownerNpc < Main.maxNPCs && Main.npc[ownerNpc] is { active: true } srcNpc)
                    parentVel = srcNpc.velocity;
                float beamAngle = p.velocity.ToRotation();
                AddBeam(actor, new BeamHazard(p.Center - actor.Center, parentVel, beamAngle,
                    p.ai[0], 0f, len, 22f * p.scale + 26f, p.damage * 2, 0, Math.Min(ShotHorizon, p.timeLeft)));
                if (p.ai[0] != 0f && actor.WithinRange(p.Center, 1900f))
                {
                    float playerAngle = (actor.Center - p.Center).ToRotation();
                    float deltaAngle = MathHelper.WrapAngle(playerAngle - beamAngle);
                    if (Math.Sign(deltaAngle) == Math.Sign(p.ai[0]) && Math.Abs(deltaAngle) < 1.85f &&
                        Math.Abs(deltaAngle) < bestDeathrayAhead)
                    {
                        bestDeathrayAhead = Math.Abs(deltaAngle);
                        DeathrayActive = true;
                        DeathrayOrigin = p.Center;
                        DeathrayAngle = beamAngle;
                        DeathrayOmega = p.ai[0];
                    }
                }
                continue;
            }
            if (p.type == ProjectileID.FairyQueenLance)
            {
                if (p.localAI[0] <= 60f)
                {
                    // Telegraphs stationary for 60 ticks before launching at 40 px/tick along ai[0].
                    if (p.localAI[0] >= 16f && actor.WithinRange(p.Center, 2000f))
                    {
                        int startTick = Math.Max(1, (int)MathF.Ceiling(60f - p.localAI[0]));
                        int endTick = Math.Min(ShotHorizon, startTick + 12);
                        if (startTick <= ShotHorizon)
                            AddBeam(actor, new BeamHazard(p.Center - actor.Center, Vector2.Zero, p.ai[0],
                                0f, 0f, 2000f, 38f, p.damage * 2, startTick, endTick));
                    }
                    continue;
                }
                // Active lance flies at 40 px/tick with elongated line collision spanning both ahead and behind Center.
                if (actor.WithinRange(p.Center, 2000f))
                {
                    Vector2 lanceDir = new(MathF.Cos(p.rotation), MathF.Sin(p.rotation));
                    AddBeam(actor, new BeamHazard(p.Center - lanceDir * 220f - actor.Center, p.velocity, p.rotation,
                        0f, 0f, 860f, 40f, p.damage * 2, 0, Math.Min(12, p.timeLeft)));
                    continue;
                }
            }
            if (p.type is ProjectileID.HallowBossLastingRainbow or ProjectileID.CultistBossLightningOrbArc or ProjectileID.VortexLightning &&
                p.oldPos != null && p.oldPos.Length > 0)
            {
                int step = 2;
                int maxIdx = p.type == ProjectileID.HallowBossLastingRainbow ? Math.Min(80, p.oldPos.Length) : p.oldPos.Length;
                float trailRange = p.type == ProjectileID.VortexLightning ? 480f :
                    p.type == ProjectileID.HallowBossLastingRainbow ? 420f : 360f;
                Vector2 halfSize = p.Size * 0.5f;
                Vector2 trailExtent = (p.Size + actor.Size) / 2f + new Vector2(10f, 10f);
                int trailTicks = Math.Min(Horizon, Math.Max(4, (int)Math.Ceiling((double)p.timeLeft / Math.Max(1, p.MaxUpdates))));
                Vector2 lastAdded = new(float.NegativeInfinity, float.NegativeInfinity);
                for (int k = 0; k < maxIdx; k += step)
                {
                    Vector2 op = p.oldPos[k];
                    if (op == Vector2.Zero) continue;
                    Vector2 center = op + halfSize;
                    if (!actor.WithinRange(center, trailRange)) continue;
                    if (Vector2.DistanceSquared(center, lastAdded) < 24f * 24f) continue;
                    lastAdded = center;
                    AddTrail(actor, new Hazard(center - actor.Center, Vector2.Zero, trailExtent,
                        p.damage * 2, trailTicks, true, float.PositiveInfinity, 1));
                }
            }

            if (p.type is ProjectileID.Sharknado or ProjectileID.Cthulunado)
            {
                // Sharknado (384) / Cthulunado (386) stack 10–16 vertical segments with scaled width up to 225px.
                // Merge segments in the same X column into one bounding box in trails[] so they neither crowd out
                // bubbles/bolts in MaxShots=24 nor allow mid-height hover passes to clip the upper tornado column.
                if (Math.Abs(p.Center.X - actor.Center.X) <= 1200f && Math.Abs(p.Center.Y - actor.Center.Y) <= 1000f)
                {
                    if (actor.WithinRange(p.Center, 560f)) TornadoThreat = true;
                    float halfW = Math.Max(p.width, p.type == ProjectileID.Cthulunado ? 150 : 100) * 0.5f + 24f;
                    float halfH = Math.Max(p.height, 42) * 0.5f + 20f;
                    float minX = p.Center.X - halfW, maxX = p.Center.X + halfW;
                    float minY = p.Center.Y - halfH, maxY = p.Center.Y + halfH;
                    bool merged = false;
                    for (int t = 0; t < tornadoCount; t++)
                    {
                        ref var col = ref tornadoes[t];
                        if (Math.Abs((col.MinX + col.MaxX) * 0.5f - p.Center.X) <= 160f)
                        {
                            col.MinX = Math.Min(col.MinX, minX);
                            col.MaxX = Math.Max(col.MaxX, maxX);
                            col.MinY = Math.Min(col.MinY, minY);
                            col.MaxY = Math.Max(col.MaxY, maxY);
                            col.Damage = Math.Max(col.Damage, p.damage * 2);
                            merged = true;
                            break;
                        }
                    }
                    if (!merged && tornadoCount < tornadoes.Length)
                        tornadoes[tornadoCount++] = (minX, maxX, minY, maxY, p.damage * 2);
                }
                continue;
            }

            if (!actor.WithinRange(p.Center, p.MaxUpdates >= 2 ? 1150f : 760f)) continue;
            Vector2 delta = p.Center - actor.Center;
            Vector2 relative = p.velocity * p.MaxUpdates - actor.velocity;
            int horizon = ShotTicks(p);
            float time = Math.Clamp(-Vector2.Dot(delta, relative) / Math.Max(1, relative.LengthSquared()), 0, horizon);
            Vector2 inflate = p.type == ProjectileID.EyeFire ? new Vector2(30f, 30f) :
                p.type is ProjectileID.Sharknado or ProjectileID.Cthulunado ? new Vector2(32f, 24f) :
                p.type == ProjectileID.PhantasmalSphere ? new Vector2(28f, 28f) :
                p.type == ProjectileID.HallowBossLastingRainbow ? new Vector2(20f, 20f) :
                p.type is ProjectileID.HallowBossRainbowStreak or ProjectileID.VortexAcid ? new Vector2(18f, 18f) :
                p.type is ProjectileID.VortexLaser or ProjectileID.NebulaLaser or ProjectileID.NebulaSphere or ProjectileID.NebulaBolt or ProjectileID.StardustSoldierLaser or ProjectileID.PhantasmalBolt ? new Vector2(10f, 10f) : Vector2.Zero;
            Vector2 extent = (p.Size + actor.Size) / 2 + inflate;
            float radius = extent.Length() + 20f;
            Vector2 gap = delta + relative * time;
            if (p.type == ProjectileID.VortexAcid)
            {
                float fall = Math.Max(0f, time - Math.Max(0f, 14f - p.ai[0]));
                gap.Y += 0.05f * fall * (fall + 1f);
                if (delta.LengthSquared() > 520f * 520f && gap.LengthSquared() > (radius + 80f) * (radius + 80f)) continue;
            }
            else if (gap.LengthSquared() > radius * radius) continue;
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
            bool acidArc = p.type == ProjectileID.VortexAcid;
            int updates = p.MaxUpdates;
            int ticks = ShotTicks(p);
            Vector2 inflate = p.type == ProjectileID.EyeFire ? new Vector2(30f, 30f) :
                p.type is ProjectileID.Sharknado or ProjectileID.Cthulunado ? new Vector2(32f, 24f) :
                p.type == ProjectileID.PhantasmalSphere ? new Vector2(28f, 28f) :
                p.type == ProjectileID.HallowBossLastingRainbow ? new Vector2(20f, 20f) :
                p.type is ProjectileID.HallowBossRainbowStreak or ProjectileID.VortexAcid ? new Vector2(18f, 18f) :
                p.type is ProjectileID.VortexLaser or ProjectileID.NebulaLaser or ProjectileID.NebulaSphere or ProjectileID.NebulaBolt or ProjectileID.StardustSoldierLaser or ProjectileID.PhantasmalBolt ? new Vector2(10f, 10f) : Vector2.Zero;
            // Terraria Projectile.Damage applies Main.DamageVar(p.damage) * 2 to hostile projectiles.
            int effectiveDamage = p.damage * 2;
            // AI_001: hostile wooden arrow adds +0.07/sub-update from ai[0]==20; VortexAcid adds +0.1/tick from ai[0]==15.
            float gravStart = arrow ? Math.Max(0, 19 - p.ai[0]) : acidArc ? Math.Max(0, 14 - p.ai[0]) : float.PositiveInfinity;
            float grav = acidArc ? 0.1f : 0.07f;
            var hazard = new Hazard(p.Center - actor.Center, p.velocity * updates, (p.Size + actor.Size) / 2 + inflate,
                effectiveDamage, ticks, true, gravStart, updates, grav);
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
        for (int t = 0; t < tornadoCount; t++)
        {
            var col = tornadoes[t];
            Vector2 colCenter = new((col.MinX + col.MaxX) * 0.5f, (col.MinY + col.MaxY) * 0.5f);
            Vector2 colExt = new((col.MaxX - col.MinX) * 0.5f + actor.width * 0.5f,
                (col.MaxY - col.MinY) * 0.5f + actor.height * 0.5f);
            AddTrail(actor, new Hazard(colCenter - actor.Center, Vector2.Zero, colExt,
                col.Damage, 24, true, float.PositiveInfinity, 1));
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
            ProjectileID.PhantasmalSphere or
            ProjectileID.FairyQueenLance or ProjectileID.HallowBossRainbowStreak or
            ProjectileID.CultistBossFireBall or ProjectileID.CultistBossFireBallClone or
            ProjectileID.CultistBossIceMist or ProjectileID.CultistBossLightningOrb or
            ProjectileID.VortexLaser => 36,
            ProjectileID.VortexLightning or ProjectileID.VortexVortexLightning or ProjectileID.VortexAcid or
            ProjectileID.NebulaLaser or ProjectileID.NebulaSphere or ProjectileID.NebulaBolt or ProjectileID.NebulaEye or
            ProjectileID.StardustSoldierLaser or ProjectileID.StardustJellyfishSmall or ProjectileID.Twinkle => ShotHorizon,
            ProjectileID.WoodenArrowHostile when !p.wet => Horizon,
            ProjectileID.Sharknado or ProjectileID.Cthulunado or ProjectileID.SharknadoBolt or
            ProjectileID.HallowBossLastingRainbow => 24,
            ProjectileID.BombSkeletronPrime or
            ProjectileID.ThornBall or ProjectileID.FlamingScythe or ProjectileID.FlamingWood or
            ProjectileID.GreekFire1 or ProjectileID.GreekFire2 or ProjectileID.GreekFire3 or
            ProjectileID.PineNeedleHostile or ProjectileID.OrnamentHostile or ProjectileID.SantaBombs or
            ProjectileID.SpikedSlimeSpike or ProjectileID.Fireball or
            ProjectileID.FairyQueenSunDance or
            ProjectileID.CultistBossLightningOrbArc => 18,
            ProjectileID.Skull => 10,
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
            NPCID.DetonatingBubble or NPCID.Sharkron or NPCID.Sharkron2 or
            NPCID.AncientLight or NPCID.AncientDoom or NPCID.AncientCultistSquidhead or
            NPCID.MoonLordHead or NPCID.MoonLordHand or NPCID.MoonLordFreeEye or NPCID.MoonLordLeechBlob or
            NPCID.MourningWood or NPCID.Pumpking or NPCID.Everscream or NPCID.SantaNK1 or NPCID.IceQueen;
        bool pillarMob = npc.ModNPC == null && npc.type is
            NPCID.VortexHornet or NPCID.VortexHornetQueen or NPCID.VortexRifleman or NPCID.VortexSoldier or
            NPCID.NebulaBrain or NPCID.NebulaHeadcrab or NPCID.NebulaBeast or NPCID.NebulaSoldier or
            NPCID.StardustCellBig or NPCID.StardustJellyfishBig or NPCID.StardustWormHead or NPCID.StardustSoldier or
            NPCID.SolarCorite or NPCID.SolarSroller or NPCID.SolarDrakomire or NPCID.SolarDrakomireRider or
            NPCID.SolarSolenian or NPCID.SolarCrawltipedeHead or NPCID.SolarCrawltipedeBody or NPCID.SolarCrawltipedeTail or NPCID.SolarFlare;
        float detectRange = pillarMob ? 360f : (bossOrPart && (npc.velocity.LengthSquared() >= 9f || npc.boss) || npc.damage >= 50) ? 384f : 256f;
        if (!actor.WithinRange(npc.Center, detectRange) || !npc.noTileCollide &&
            !Collision.CanHitLine(actor.position, actor.width, actor.height, npc.position, npc.width, npc.height))
            return false;
        Vector2 offset = npc.Center - actor.Center;
        float dist = offset.Length();
        bool bubbleMine = npc.ModNPC == null && npc.type == NPCID.DetonatingBubble;
        bool impact = Add(actor, bubbleMine
            ? new Hazard(offset, npc.velocity, (npc.Size + actor.Size) / 2f + new Vector2(14f, 14f),
                npc.damage, 24, true, float.PositiveInfinity, 1)
            : pillarMob
                ? new Hazard(offset, npc.velocity, (npc.Size + actor.Size) / 2f + new Vector2(8f, 8f),
                    npc.damage, 15, false, float.PositiveInfinity, 1)
                : Body(actor, npc));
        if (impact || dist < ClosestThreatDistance && (bossOrPart || pillarMob || dist < 280f))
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

    private void RecordImpact(Player actor, int damage, bool overlapping, bool shot)
    {
        Contacts++;
        Overlapping |= overlapping;
        IncomingShot |= shot;
        // Tactical urgency only. Native Hurt still owns defense, immunity and actual damage.
        // Terraria 1.4.4.9 defense effectiveness: Classic 0.5, Expert 0.75, Master 1.0, then endurance.
        float defFactor = Main.masterMode ? 1.0f : Main.expertMode ? 0.75f : 0.5f;
        float afterDef = Math.Max(1f, damage - (int)actor.statDefense * defFactor);
        int mitigated = Math.Max(1, (int)MathF.Round(afterDef * Math.Max(0.1f, 1f - actor.endurance)));
        ExpectedLoss = (int)Math.Min(actor.statLifeMax2, (long)ExpectedLoss + mitigated);
    }

    private void AddBeam(Player actor, BeamHazard b)
    {
        bool impact = false, overlapping = false;
        int first = Math.Max(0, b.StartTick);
        for (int t = first; t <= b.EndTick; t++)
        {
            float c = b.ClearanceAt(t, actor.velocity * t);
            if (c <= 0f)
            {
                impact = true;
                if (t == 0) overlapping = true;
                break;
            }
        }
        if (impact) RecordImpact(actor, b.Damage, overlapping, shot: true);
        if (beamCount < MaxBeams)
            beams[beamCount++] = b;
    }

    private void AddTrail(Player actor, Hazard h)
    {
        bool impact = Intersects(actor, h);
        if (impact)
            RecordImpact(actor, h.Damage, Math.Abs(h.Offset.X) <= h.Extent.X && Math.Abs(h.Offset.Y) <= h.Extent.Y, shot: true);
        float priority = (impact ? 1000f : 0f) - h.Offset.Length();
        int index = trailCount;
        if (index == MaxTrails)
        {
            index = 0;
            for (int i = 1; i < trailCount; i++)
                if (trailImportance[i] < trailImportance[index]) index = i;
            if (trailImportance[index] >= priority) return;
        }
        else trailCount++;
        trails[index] = h;
        trailImportance[index] = priority;
    }

    private bool Add(Player actor, Hazard h)
    {
        bool impact = Intersects(actor, h);
        if (impact)
            RecordImpact(actor, h.Damage, Math.Abs(h.Offset.X) <= h.Extent.X && Math.Abs(h.Offset.Y) <= h.Extent.Y, h.Shot);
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
        var wingStats = hasWings ? actor.GetWingStats(actor.wingsLogic) : default;
        bool hasHoverBoost = hasWings && wingStats.HasDownHoverStats;
        bool canFlyUp = infiniteFlight || fuel > 14;
        bool canClimb = canFlyUp || grounded && actor.releaseJump || extraJumps > 0;
        bool lowLife = actor.statLife * 2 <= actor.statLifeMax2 ||
            actor.potionDelay > 0 && actor.statLife * 10 <= actor.statLifeMax2 * 7;

        var tactics = BossTactics.Read(target);
        bool wallOfFlesh = target.ModNPC == null && target.type is NPCID.WallofFlesh or NPCID.WallofFleshEye;
        bool kingSlime = target.ModNPC == null && target.type == NPCID.KingSlime;
        bool plantera = target.ModNPC == null && target.type == NPCID.Plantera;
        bool planteraP2 = plantera && target.life * 2 <= target.lifeMax;
        bool golem = target.ModNPC == null && target.type is NPCID.Golem or NPCID.GolemHead or NPCID.GolemHeadFree;
        bool duke = target.ModNPC == null && target.type == NPCID.DukeFishron;
        bool dukeP2 = duke && target.life * 2 <= target.lifeMax;
        bool dukeP3 = duke && target.ai[0] >= 9f;
        bool dukeCharge = duke && target.ai[0] is 1f or 6f or 11f or 12f;
        bool dukeClosingCharge = dukeCharge && Vector2.Dot(target.velocity, actor.Center - target.Center) > 0f &&
            Vector2.Distance(target.Center, actor.Center) < 760f && Math.Abs(target.Center.Y - actor.Center.Y) < 176f;
        bool empress = target.ModNPC == null && target.type == NPCID.HallowBoss;
        bool cultist = target.ModNPC == null && target.type == NPCID.CultistBoss;
        bool moonLord = target.ModNPC == null && target.type is NPCID.MoonLordCore or NPCID.MoonLordHead or NPCID.MoonLordHand;
        bool solarPillar = target.ModNPC == null && target.type == NPCID.LunarTowerSolar;
        bool airPillar = target.ModNPC == null && target.type is NPCID.LunarTowerVortex or NPCID.LunarTowerNebula or NPCID.LunarTowerStardust;
        // Distorted (BuffID.VortexDebuff) overrides vertical flight control; attempting vertical climbs/dives only
        // cancels Betsy's Wings horizontal hover speed (13.5 -> 6.9 px/t) and causes VortexAcid chain-hits.
        bool vortexDistorted = actor.vortexDebuff || actor.HasBuff(BuffID.VortexDebuff);
        // AI_120_HallowBoss cases 8 & 9: tracks player Y for ai[1]=0..39, then locks pure horizontal dash (±50, 0) for ai[1]=40..89.
        bool empressDashWindup = empress && target.ai[0] is 8f or 9f;
        bool empressDash = empressDashWindup && target.ai[1] >= 37f && target.ai[1] < 86f;
        // Flat Hoverboard boost excels against Empress/Cultist/Moon Lord barrages and Duke non-charge phases,
        // but must yield immediately to vertical evasion on Empress/Duke dashes and Golem vertical sawtooth.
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
        bool nearCeiling = !ceilingClear || Collision.SolidCollision(actor.position - new Vector2(0, 96), actor.width, 96);
        bool golemHoverBand = golem && feet.Y <= origin.Y - 384f && ceilingClear;
        bool dukeHoverOk = duke && !dukeP3 && !dukeClosingCharge;
        // Crawltipede only aggros when no solid tile exists within 15 tiles below player center (AI_006_Worms).
        // Hovering strictly 7–11.5 tiles above the solid floor stays safely inside the 15-tile grounded zone
        // while clearing tall Drakomire Riders, Srollers, and Selenians at 67 mph.
        bool solarLowHover = solarPillar && feet.Y >= origin.Y - 184f && feet.Y <= origin.Y - 112f;
        bool canHover = !grounded && hasHoverBoost && (!solarPillar || solarLowHover) && (!golem || golemHoverBand) && (!duke || dukeHoverOk) && !empressDash && (infiniteFlight || fuel > 20);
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
        float hoverSpeed = hasHoverBoost && wingStats.DownHoverSpeedOverride > speed
            ? wingStats.DownHoverSpeedOverride : speed;
        float runReach = speed * Horizon;
        float hoverReach = (canHover ? hoverSpeed : speed) * Horizon;

        float edgeMargin = duke ? 280f : maxHorizontal > 600f ? 176f : 96f;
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
        bool canDescendAir = !vortexDistorted && (canDropPlatform || !grounded && feet.Y < (airPillar && infiniteFlight ? origin.Y + 32f : plantera ? origin.Y + 112f : destroyer ? origin.Y + 8f : origin.Y + 128f));
        Point asphaltCheck = new Point((int)(feet.X / 16f), (int)(origin.Y / 16f));
        bool asphaltRunway = !plantera && !destroyer && !wallOfFlesh &&
            WorldGen.InWorld(asphaltCheck.X, asphaltCheck.Y, 2) &&
            Main.tile[asphaltCheck.X, asphaltCheck.Y].HasUnactuatedTile &&
            Main.tile[asphaltCheck.X, asphaltCheck.Y].TileType == TileID.Asphalt;
        // At the normal 25-tile ceiling, falling into a rising head can cost a full
        // health reserve. Use up to 15 more open tiles only during that crossing.
        bool risingHead = destroyerHeadDanger && headOffset.Y >= 0 && target.velocity.Y < 0;
        float maxClimbY = risingHead ? origin.Y - 640f : solarPillar ? origin.Y - 192f : airPillar ? origin.Y - 768f : moonLord ? (DeathrayActive ? Math.Min(origin.Y - 864f, DeathrayOrigin.Y - 280f) : origin.Y - 704f) : plantera ? origin.Y - (tallOrbit ? 768f : 240f) : closePrime || closeLaser ? origin.Y - 192f :
            asphaltRunway ? origin.Y - 304f : duke ? (dukeP2 || TornadoThreat || IncomingShot ? origin.Y - 576f : origin.Y - 480f) : empress ? origin.Y - 460f : golem ? origin.Y - 544f : origin.Y - 400f;
        bool highBand = feet.Y <= (solarPillar ? origin.Y - 176f : airPillar ? origin.Y - 704f : moonLord ? (DeathrayActive ? maxClimbY + 48f : origin.Y - 640f) : plantera ? origin.Y - 128f : asphaltRunway ? origin.Y - 224f : golem ? origin.Y - 528f : duke ? (dukeP2 || TornadoThreat ? origin.Y - 544f : origin.Y - 448f) : empress ? origin.Y - 384f : origin.Y - 288f) ||
            !plantera && !golem && nearCeiling || golem && !ceilingClear;
        bool canAscend = ceilingClear && feet.Y > maxClimbY && canClimb;

        // Finish or update an ongoing vertical maneuver.
        // VerticalMode: 1 = climb/fly up, -1 = drop through platform, -2 = airborne fast-fall to land & recharge wings, 0 = level.
        // Spend the reserve to avoid dropping through a rising head. Normal
        // landing/recharge resumes as soon as the crossing clears.
        bool wingFuelLow = !grounded && hasWings && !infiniteFlight && fuel <= (risingHead ? 0 : hasHoverBoost ? 18 : 24);
        if (vortexDistorted && state.VerticalMode is -1 or -2)
            state.VerticalMode = 0;
        if (state.VerticalMode == -2)
        {
            // Stay in fast-fall until we actually touch down on the target runway to recharge 100% wing fuel!
            float landY = duke ? origin.Y + 128f :
                golem ? origin.Y - 176f :
                airPillar && infiniteFlight ? origin.Y - 64f :
                moonLord && infiniteFlight ? origin.Y - 48f :
                empressDash ? origin.Y + 96f :
                destroyer || empress ? origin.Y - 176f : origin.Y - 16f;
            if (grounded && feet.Y >= landY ||
                (airPillar || moonLord) && infiniteFlight && feet.Y >= landY ||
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
                : golem
                    ? feet.Y <= origin.Y - 512f || feet.Y <= maxClimbY
                    : solarPillar
                        ? feet.Y <= origin.Y - 144f || feet.Y <= maxClimbY
                        : airPillar
                            ? feet.Y <= origin.Y - (state.Horizontal > 0 ? 640f : 64f) || feet.Y <= maxClimbY
                        : duke
                            ? feet.Y <= (dukeP2 || TornadoThreat ? origin.Y - 480f : origin.Y - 400f) || feet.Y <= maxClimbY
                            : empress && !empressDash
                                ? feet.Y <= state.VerticalStartY - 220f || feet.Y <= maxClimbY
                                : feet.Y <= state.VerticalStartY - (bossRushing ? 280f : 260f) || feet.Y <= maxClimbY;
            bool outOfAirThrust = !grounded && actor.jump == 0 && !infiniteFlight && fuel <= 0 && extraJumps == 0;
            if (reachedUpperBand || wingFuelLow || outOfAirThrust || !ceilingClear || headOverhead || now >= state.VerticalUntil)
            {
                // When finishing a high-sky wing climb, transition smoothly into a fast-fall back to the runway
                // instead of bobbing in place 2 tiles below maxClimbY. On Hoverboard/Betsy skyways,
                // settle into VerticalMode=0 so fast hover cruise activates cleanly unless wing fuel is low.
                bool hoverSkyway = golem || duke || empress || cultist || moonLord || airPillar;
                if (!plantera && !hoverSkyway && !grounded && (highBand || wingFuelLow || asphaltRunway) ||
                    hoverSkyway && !grounded && wingFuelLow)
                {
                    state.VerticalMode = -2;
                    state.VerticalStartY = feet.Y;
                    state.VerticalUntil = now + (duke ? 96u : 72u);
                }
                else state.VerticalMode = 0;
            }
        }

        // Natural long-runway platform kiting: sprint full-length passes across the arena, using wings,
        // platform drop-throughs, and instant turnaround dashes to outrun Master speeds and break projectile leads.
        float comfortTurnDist = destroyer ? 520f :
            plantera ? 760f :
            moonLord ? 1760f :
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
            else if (moonLord && DeathrayActive)
        {
            // Orbit tightly ahead of Moon Lord / True Eye Phantasmal Deathray along its rotation tangent
            // (arcing up & over the forehead eye where tangential beam speed omega*R is slowest).
            Vector2 rel = actor.Center - DeathrayOrigin;
            float dist = Math.Max(1f, rel.Length());
            float omegaSign = Math.Sign(DeathrayOmega);
            Vector2 tangent = new Vector2(-rel.Y, rel.X) * (omegaSign / dist);
            Vector2 inward = dist > 300f ? -rel * (Math.Clamp((dist - 260f) / 360f, 0f, 0.85f) / dist) : Vector2.Zero;
            Vector2 evade = tangent + inward;
            if (Math.Abs(evade.X) >= 0.15f)
            {
                int rayDir = evade.X > 0f ? 1 : -1;
                if (rayDir != dir && DirectionPassable(rayDir))
                {
                    dir = rayDir;
                    turned = true;
                }
            }
            if (evade.Y < -0.22f && canAscend && (grounded || infiniteFlight || fuel >= 18))
            {
                state.VerticalMode = 1;
                state.VerticalStartY = feet.Y;
                state.VerticalUntil = now + 18;
            }
            else if (evade.Y > 0.28f && canDescendAir && feet.Y < origin.Y + 96f)
            {
                state.VerticalMode = -2;
                state.VerticalStartY = feet.Y;
                state.VerticalUntil = now + 18;
            }
            else
            {
                state.VerticalMode = 0;
            }
        }
        else if (empressDash && dir == bossSide && bossDist < 720f && Math.Abs(bossOffset.Y) < 160f && DirectionPassable(-bossSide))
        {
            // Never sprint head-on into Empress's 50 px/tick horizontal dash (cuts dodge time in half!):
            // immediately turn away from her dash while dropping/climbing off her locked Y line!
            dir = -bossSide;
            turned = true;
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
        else if (golem)
        {
            // High-altitude 60-mph Hoverboard wall-to-wall shuttle (Y-28..Y-36): stays 20+ tiles above Golem's body,
            // outruns Fireballs/EyeBeams/Fists, and aims straight down at GolemHead without side-wall ping-pong!
            if (hitEdge && reversePassable)
            {
                dir = -dir;
                turned = true;
            }
        }
        else if (duke)
        {
            // Clockwise Ocean Oval sized for Betsy's Wings (150 fuel) and Hoverboard (170+ fuel),
            // with active Sharknado/Cthulunado vertical wall avoidance and Phase 3 continuous vertical evasion.
            int desiredDir = state.Horizontal != 0 ? state.Horizontal : 1;
            float topLaneY = dukeP2 || TornadoThreat ? origin.Y - 480f : origin.Y - 400f;
            float botLaneY = origin.Y + 144f;
            bool atRightTurn = feet.X >= origin.X + 760f || displacement >= safeEdge - 64f || LocalTerrain.Blocked(actor, 1, 96);
            bool atLeftTurn = feet.X <= origin.X - 760f || -displacement >= safeEdge - 64f || LocalTerrain.Blocked(actor, -1, 96);

            bool TornadoAhead(int d, int verticalMode, out float wallTopY, out float wallBotY)
            {
                wallTopY = float.PositiveInfinity;
                wallBotY = float.NegativeInfinity;
                for (int t = 0; t < tornadoCount; t++)
                {
                    var col = tornadoes[t];
                    float cx = (col.MinX + col.MaxX) * 0.5f;
                    float forward = (cx - actor.Center.X) * d;
                    float halfW = (col.MaxX - col.MinX) * 0.5f + actor.width * 0.5f;
                    if (forward < -halfW * 0.6f || forward > halfW + 280f) continue;
                    float downMargin = verticalMode == -2 ? 140f : 24f;
                    if (actor.Bottom.Y + downMargin < col.MinY || actor.position.Y - 24f > col.MaxY) continue;
                    wallTopY = Math.Min(wallTopY, col.MinY);
                    wallBotY = Math.Max(wallBotY, col.MaxY);
                }
                return wallTopY < float.PositiveInfinity;
            }

            float tTop = float.PositiveInfinity, tBot = float.NegativeInfinity;
            bool tornadoInFront = TornadoAhead(desiredDir, state.VerticalMode, out tTop, out tBot);
            bool bossBlockingCorner = bossSide == desiredDir && bossDist < 280f && Math.Abs(bossOffset.Y) < 112f;

            if (desiredDir > 0 && atRightTurn)
            {
                if ((tornadoInFront || bossBlockingCorner) && DirectionPassable(-1))
                {
                    // Never push deeper into a corner Cthulunado or charging Duke: reverse immediately and shift altitude!
                    dir = -1;
                    turned = true;
                    if (feet.Y < origin.Y - 32f && canDescendAir)
                    {
                        state.VerticalMode = -2;
                        state.VerticalStartY = feet.Y;
                        state.VerticalUntil = now + 56;
                    }
                    else if (canAscend && (grounded || infiniteFlight || fuel >= 28))
                    {
                        state.VerticalMode = 1;
                        state.VerticalStartY = feet.Y;
                        state.VerticalUntil = now + 48;
                    }
                }
                else
                {
                    if (feet.Y < botLaneY - 24f && state.VerticalMode != -2 && canDescendAir)
                    {
                        state.VerticalMode = -2;
                        state.VerticalStartY = feet.Y;
                        state.VerticalUntil = now + 96;
                    }
                    if ((feet.Y >= origin.Y + 32f || displacement >= safeEdge - 64f || LocalTerrain.Blocked(actor, 1, 48)) && DirectionPassable(-1))
                    {
                        dir = -1;
                        turned = true;
                    }
                }
            }
            else if (desiredDir < 0 && atLeftTurn)
            {
                if ((tornadoInFront || bossBlockingCorner) && DirectionPassable(1))
                {
                    dir = 1;
                    turned = true;
                    if (feet.Y > origin.Y - 128f && canAscend && (grounded || infiniteFlight || fuel >= 28))
                    {
                        state.VerticalMode = 1;
                        state.VerticalStartY = feet.Y;
                        state.VerticalUntil = now + 56;
                    }
                    else if (canDescendAir)
                    {
                        state.VerticalMode = -2;
                        state.VerticalStartY = feet.Y;
                        state.VerticalUntil = now + 48;
                    }
                }
                else
                {
                    if (feet.Y > topLaneY + 32f && state.VerticalMode != 1 && canAscend && (grounded || infiniteFlight || fuel >= 24))
                    {
                        state.VerticalMode = 1;
                        state.VerticalStartY = feet.Y;
                        state.VerticalUntil = now + 96;
                    }
                    if ((feet.Y <= origin.Y - 256f || -displacement >= safeEdge - 64f || LocalTerrain.Blocked(actor, -1, 48)) && DirectionPassable(1))
                    {
                        dir = 1;
                        turned = true;
                    }
                }
            }
            else if (tornadoInFront)
            {
                // If a Sharknado/Cthulunado wall blocks our forward path: climb cleanly over if headroom & fuel allow,
                // drop under if bottom clearance exists, else reverse early before clipping the column!
                if (tTop - 56f > maxClimbY && canAscend && (grounded || infiniteFlight || fuel >= 36))
                {
                    state.VerticalMode = 1;
                    state.VerticalStartY = feet.Y;
                    state.VerticalUntil = now + 48;
                }
                else if (tBot + 56f < origin.Y + 152f && canDescendAir)
                {
                    state.VerticalMode = -2;
                    state.VerticalStartY = feet.Y;
                    state.VerticalUntil = now + 48;
                }
                else if (reversePassable && now >= state.LastTurnTick + 36u)
                {
                    dir = -dir;
                    turned = true;
                    if (feet.Y < origin.Y - 48f && canDescendAir)
                    {
                        state.VerticalMode = -2;
                        state.VerticalStartY = feet.Y;
                        state.VerticalUntil = now + 56;
                    }
                    else if (canAscend && (grounded || infiniteFlight || fuel >= 28))
                    {
                        state.VerticalMode = 1;
                        state.VerticalStartY = feet.Y;
                        state.VerticalUntil = now + 48;
                    }
                }
            }
            else if (hitEdge && reversePassable)
            {
                dir = -dir;
                turned = true;
            }
        }
        else if (moonLord && DeathrayActive)
        {
            // Orbit tightly ahead of Moon Lord / True Eye Phantasmal Deathray along its rotation tangent
            // (arcing up & over the forehead eye where tangential beam speed omega*R is slowest).
            Vector2 rel = actor.Center - DeathrayOrigin;
            float dist = Math.Max(1f, rel.Length());
            float omegaSign = Math.Sign(DeathrayOmega);
            Vector2 tangent = new Vector2(-rel.Y, rel.X) * (omegaSign / dist);
            Vector2 inward = dist > 300f ? -rel * (Math.Clamp((dist - 260f) / 360f, 0f, 0.85f) / dist) : Vector2.Zero;
            Vector2 evade = tangent + inward;
            if (Math.Abs(evade.X) >= 0.15f)
            {
                int rayDir = evade.X > 0f ? 1 : -1;
                if (rayDir != dir && DirectionPassable(rayDir))
                {
                    dir = rayDir;
                    turned = true;
                }
            }
            if (evade.Y < -0.22f && canAscend && (grounded || infiniteFlight || fuel >= 18))
            {
                state.VerticalMode = 1;
                state.VerticalStartY = feet.Y;
                state.VerticalUntil = now + 18;
            }
            else if (evade.Y > 0.28f && canDescendAir && feet.Y < origin.Y + 96f)
            {
                state.VerticalMode = -2;
                state.VerticalStartY = feet.Y;
                state.VerticalUntil = now + 18;
            }
            else
            {
                state.VerticalMode = 0;
            }
        }
        else if (empressDash && dir == bossSide && bossDist < 720f && Math.Abs(bossOffset.Y) < 160f && DirectionPassable(-bossSide))
        {
            // Never sprint head-on into Empress's 50 px/tick horizontal dash (cuts dodge time in half!):
            // immediately turn away from her dash while dropping/climbing off her locked Y line!
            dir = -bossSide;
            turned = true;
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
        if (turned && !destroyerHeadDanger && !plantera && !duke && (golem || empress || bossDist < 620f || hasThreat || wallSoon))
        {
            if (empress && !empressDash)
            {
                // Shift altitude on skybridge turnarounds so the return pass never flies back through lingering Rainbows/Sun Dance.
                if (feet.Y < origin.Y - 120f && canDescendAir)
                {
                    state.VerticalMode = -2;
                    state.VerticalStartY = feet.Y;
                    state.VerticalUntil = now + 48;
                }
                else if (canAscend && !highBand && (grounded || infiniteFlight || fuel >= 24))
                {
                    state.VerticalMode = 1;
                    state.VerticalStartY = feet.Y;
                    state.VerticalUntil = now + 36;
                }
            }
            else if (golem)
            {
                // Recharge wings strictly at the far walls (never mid-room over Golem!), then climb to Y-35 Hoverboard skyway.
                if (!grounded && !infiniteFlight && fuel < 145 && Math.Abs(bossOffset.X) > 280f && canDescendAir)
                {
                    state.VerticalMode = -2;
                    state.VerticalStartY = feet.Y;
                    state.VerticalUntil = now + 64;
                }
                else if (feet.Y > origin.Y - 512f && ceilingClear && canAscend && (grounded || infiniteFlight || fuel >= 24))
                {
                    state.VerticalMode = 1;
                    state.VerticalStartY = feet.Y;
                    state.VerticalUntil = now + 56;
                }
            }
            else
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
        }

        // Empress of Light horizontal dashes (ai[0] == 8 or 9, ai[1] >= 36): she stops tracking Y at ai[1]==40
        // and rockets horizontally (±50, 0). Commit ONCE perpendicular to her locked Y line — prefer fast-falling
        // straight through platforms (+10 px/t) whenever above Y+3, or climbing when already near bottom.
        if (empressDash && Math.Abs(bossOffset.Y) < 192f)
        {
            bool empressAbove = bossOffset.Y < -20f;
            bool empressBelow = bossOffset.Y > 20f;
            bool wrongWay = (empressAbove && state.VerticalMode == 1 || empressBelow && state.VerticalMode is -1 or -2) &&
                target.ai[1] < 56f;
            if (state.VerticalMode == 0 || wrongWay)
            {
                if (empressAbove)
                {
                    if (canDescendAir && feet.Y < origin.Y + 112f)
                    {
                        state.VerticalMode = -2;
                        state.VerticalStartY = feet.Y;
                        state.VerticalUntil = now + 46;
                    }
                    else
                    {
                        state.VerticalMode = 0;
                    }
                }
                else if (bossOffset.Y <= 24f && feet.Y < origin.Y + 48f && canDescendAir &&
                    !grounded && Math.Abs(feet.Y - (origin.Y - 160f)) >= 40f && Math.Abs(feet.Y - origin.Y) >= 40f)
                {
                    // Level dash while clearly airborne away from platforms: fast-fall straight through at +10 px/tick.
                    state.VerticalMode = -2;
                    state.VerticalStartY = feet.Y;
                    state.VerticalUntil = now + 46;
                }
                else if (canAscend && !highBand && (grounded || infiniteFlight || fuel >= 18))
                {
                    state.VerticalMode = 1;
                    state.VerticalStartY = feet.Y;
                    state.VerticalUntil = now + 40;
                }
                else if (canDescendAir)
                {
                    state.VerticalMode = -2;
                    state.VerticalStartY = feet.Y;
                    state.VerticalUntil = now + 46;
                }
            }
        }
        else if (empress && !empressDashWindup && !IncomingShot && !Imminent && !grounded && state.VerticalMode == 0 &&
            hasHoverBoost && !infiniteFlight && fuel < (int)(Math.Max(100f, actor.wingTimeMax) * 0.42f) && bossDist > 260f && canDescendAir)
        {
            // Proactively tap a platform to refill Hoverboard fuel while safe.
            state.VerticalMode = -2;
            state.VerticalStartY = feet.Y;
            state.VerticalUntil = now + 64;
        }

        // Duke Fishron Clockwise Ocean Oval lane maintenance:
        // - Going right (top lane): climb to Y-30 then Hoverboard right; dive early if fuel runs low.
        // - Going left (bottom lane): Hoverboard left along Y+6, touch down on Y+10 before x=190 to arrive at left corner with 212 fuel!
        // - If Duke charges level straight at us mid-pass, break flat hover vertically.
        if (duke && (state.VerticalMode == 0 || dukeClosingCharge))
        {
            float wingMax = Math.Max(100f, actor.wingTimeMax);
            // Duke charges at 26-33 px/tick: break into full climb or fast-fall as soon as a charge
            // closes toward our vertical band, while never diving blindly onto a Cthulunado below!
            bool tornadoBelow = false;
            for (int t = 0; t < tornadoCount; t++)
            {
                var col = tornadoes[t];
                float cx = (col.MinX + col.MaxX) * 0.5f;
                float halfW = (col.MaxX - col.MinX) * 0.5f + actor.width * 0.5f;
                float fwd = (cx - actor.Center.X) * dir;
                if (fwd >= -halfW && fwd <= halfW + 240f && actor.Bottom.Y + 220f >= col.MinY && actor.position.Y <= col.MaxY)
                {
                    tornadoBelow = true;
                    break;
                }
            }
            if (dukeP3 && state.VerticalMode == 0)
            {
                // Phase 3 teleport-dash cycle: stay in continuous vertical climb/dive motion so every locked dash whiffs!
                if (feet.Y > origin.Y - 384f && canAscend && !headOverhead && (grounded || infiniteFlight || fuel >= 28))
                {
                    state.VerticalMode = 1;
                    state.VerticalStartY = feet.Y;
                    state.VerticalUntil = now + 56;
                }
                else if (canDescendAir)
                {
                    state.VerticalMode = -2;
                    state.VerticalStartY = feet.Y;
                    state.VerticalUntil = now + 56;
                }
            }
            else if (dukeClosingCharge)
            {
                // Move perpendicular to Duke's closing charge: climb away if he is below, we are low,
                // or a Cthulunado blocks the lower space; fast-fall away otherwise.
                bool dukeBelow = bossOffset.Y > 32f;
                bool dukeAbove = bossOffset.Y < -32f;
                bool wantUp = tornadoBelow || dukeBelow && feet.Y > origin.Y - 512f
                    || !dukeAbove && feet.Y >= origin.Y - 192f;
                bool wrongDir = wantUp && state.VerticalMode == -2 && bossDist < 560f && Math.Abs(bossOffset.Y) < 140f
                    || !wantUp && state.VerticalMode == 1 && bossDist < 560f && Math.Abs(bossOffset.Y) < 140f;
                if (state.VerticalMode == 0 || wrongDir)
                {
                    if (wantUp && canAscend && !headOverhead && (grounded || infiniteFlight || fuel >= 24))
                    {
                        state.VerticalMode = 1;
                        state.VerticalStartY = feet.Y;
                        state.VerticalUntil = now + 44;
                    }
                    else if (!tornadoBelow && canDescendAir)
                    {
                        state.VerticalMode = -2;
                        state.VerticalStartY = feet.Y;
                        state.VerticalUntil = now + 48;
                    }
                    else if (canAscend && !headOverhead && (grounded || infiniteFlight || fuel >= 18))
                    {
                        state.VerticalMode = 1;
                        state.VerticalStartY = feet.Y;
                        state.VerticalUntil = now + 40;
                    }
                }
            }
            else if (state.VerticalMode == 0 && dir > 0)
            {
                float dukeTopTarget = dukeP2 || TornadoThreat ? origin.Y - 464f : origin.Y - 384f;
                if (feet.Y > dukeTopTarget && canAscend && !headOverhead && (grounded || infiniteFlight || fuel >= (int)(wingMax * 0.28f)))
                {
                    state.VerticalMode = 1;
                    state.VerticalStartY = feet.Y;
                    state.VerticalUntil = now + 80;
                }
            }
            else if (state.VerticalMode == 0)
            {
                // Bottom pass going left: touch down onto Y+10 once past center (x <= X) or fuel drops below 58%
                // so we always enter the left-corner climb at 100% wingTime regardless of wing capacity!
                if (!grounded && !infiniteFlight && (fuel < (int)(wingMax * 0.58f) || feet.X <= origin.X) && canDescendAir)
                {
                    state.VerticalMode = -2;
                    state.VerticalStartY = feet.Y;
                    state.VerticalUntil = now + 56;
                }
                else if (grounded && feet.X > origin.X + 80f && hasHoverBoost && canAscend && !headOverhead)
                {
                    // Launch ~4 tiles off Y+10 into hover cruise across the east half of the bottom pass.
                    state.VerticalMode = 1;
                    state.VerticalStartY = feet.Y;
                    state.VerticalUntil = now + 10;
                }
            }
        }

        // Golem high-altitude Hoverboard skyway (Y-33..Y-36): stay 24+ tiles above Golem's body so jumps miss below
        // and homing bullets focus GolemHead; ONLY recharge wings flush against a chamber wall (never mid-room over Golem!).
        bool nearGolemWall = golem && (LocalTerrain.Blocked(actor, -1, 208) || LocalTerrain.Blocked(actor, 1, 208));
        if (golem && state.VerticalMode == 0)
        {
            if (!grounded && !infiniteFlight && fuel < 140 && nearGolemWall &&
                Math.Abs(bossOffset.X) > 280f && !IncomingShot && !Imminent && canDescendAir)
            {
                state.VerticalMode = -2;
                state.VerticalStartY = feet.Y;
                state.VerticalUntil = now + 64;
            }
            else if (feet.Y > origin.Y - 496f && ceilingClear && canAscend &&
                (grounded || infiniteFlight || fuel >= 24))
            {
                state.VerticalMode = 1;
                state.VerticalStartY = feet.Y;
                state.VerticalUntil = now + 64;
            }
        }

        // Celestial air pillars (Vortex / Stardust / Nebula): 36-tile clockwise vertical oval
        // (top lane Y-40 going right, bottom lane Y-4 going left, still 22 tiles above Y+18 ground)
        // so return passes never fly back through the trailing swarm dragged along the previous lane.
        bool nearAirCorner = airPillar && (turned || Math.Abs(displacement) >= effectiveEdge - 520f);
        if (airPillar && state.VerticalMode == 0 && !IncomingShot && !Imminent && !(vortexDistorted && canHover))
        {
            if (dir > 0 && (nearAirCorner || feet.Y > origin.Y - 224f) && feet.Y > origin.Y - 608f && ceilingClear && canAscend && (grounded || infiniteFlight || fuel >= 36))
            {
                state.VerticalMode = 1;
                state.VerticalStartY = feet.Y;
                state.VerticalUntil = now + 52;
            }
            else if (dir < 0 && nearAirCorner && feet.Y < origin.Y - 128f && canDescendAir)
            {
                state.VerticalMode = -2;
                state.VerticalStartY = feet.Y;
                state.VerticalUntil = now + 46;
            }
            else if (feet.Y > origin.Y + 16f && ceilingClear && canAscend && (grounded || infiniteFlight || fuel >= 36))
            {
                state.VerticalMode = 1;
                state.VerticalStartY = feet.Y;
                state.VerticalUntil = now + 18;
            }
        }

        // Moon Lord: after dodging a Deathray high overhead, descend smoothly back toward the skybridge band (Y-4)
        // when safe so Moon Lord tracks back down and every future Deathray has 35+ tiles of open sky above him.
        if (moonLord && !DeathrayActive && state.VerticalMode == 0 && !IncomingShot && !Imminent &&
            feet.Y < origin.Y - 144f && canDescendAir)
        {
            state.VerticalMode = -2;
            state.VerticalStartY = feet.Y;
            state.VerticalUntil = now + 44;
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
        float upDy = hasWings ? Math.Clamp(actor.velocity.Y * 4f - 120f, -168f, -56f) : -112f;
        float downDy = grounded ? 104f : Math.Clamp(actor.velocity.Y * 10f + (airPillar ? 96f : 56f), airPillar ? 64f : 24f, 180f);
        if (IncomingShot || Imminent || state.VerticalMode == 0 && (hasThreat || bossRushing && bossDist < 320f || LocalTerrain.Blocked(actor, dir, 32)))
        {
            // Model real mid-air gravity: airborne players can only hold dy=0 with native hover wings (e.g. Hoverboard).
            // When reversing direction (low forward vx), cap predicted reach so we don't hallucinate instant escape through a beam.
            float turnScale = actor.velocity.X * dir < 2f ? 0.6f : 1f;
            float flatDy = grounded || canHover ? 0f : downDy;
            float flatHoriz = (canHover ? hoverReach : runReach) * turnScale;
            float evalRun = runReach * turnScale;
            float flatCost = Cost(new Vector2(dir * flatHoriz, flatDy));
            bool blockedAhead = LocalTerrain.Blocked(actor, dir, 32);
            bool lowFuelFalling = state.VerticalMode == -2 && !grounded && hasWings && !infiniteFlight &&
                fuel < ((duke || golem) && !IncomingShot && !Imminent ? 120 : 48);
            bool safeClimb = canAscend && !headOverhead && !lowFuelFalling &&
                (!highBand || (CloseArmThreat || IncomingShot || bossRushing) && feet.Y > maxClimbY + 24f);
            float upCost = safeClimb ? Cost(new Vector2(dir * evalRun, upDy)) : float.PositiveInfinity;
            float downCost = canDescendAir ? Cost(new Vector2(dir * evalRun, downDy)) : float.PositiveInfinity;

            if (blockedAhead && state.VerticalMode == 0 && canAscend && !headOverhead)
            {
                state.VerticalMode = 1;
                state.VerticalStartY = feet.Y;
                state.VerticalUntil = now + 24;
            }
            else if ((IncomingShot || Imminent) && !empressDash && !(moonLord && DeathrayActive))
            {
                // Only interrupt a clean diagonal climb/fall or 60-mph Hoverboard cruise when facing a real collision
                // (never jitter out of Hoverboard speed for grazing Empress bolts or Duke Sharknado bolts).
                float currentCost = state.VerticalMode == 1 ? upCost :
                    state.VerticalMode is -1 or -2 || (!grounded && !canHover) ? downCost : flatCost;
                float interruptThreshold = duke ? (IncomingShot ? 110f : 260f) :
                    golem && IncomingShot ? 90f :
                    empress && (trailCount > 0 || beamCount > 0) && IncomingShot ? 80f :
                    airPillar ? (IncomingShot ? 95f : 110f) :
                    moonLord ? (IncomingShot ? 65f : 120f) :
                    (solarPillar || cultist) ? (IncomingShot ? 90f : 120f) :
                    asphaltRunway || destroyer && IncomingShot && !destroyerHeadDanger ? 90f : 160f;
                if (destroyerHeadDanger && headOffset.Y > 0) downCost = float.PositiveInfinity;
                // Against Empress Sun Dance (ai[0] == 6), dropping away from Empress widens the angular gap between beams.
                if (empress && target.ai[0] == 6f && beamCount > 0 && feet.Y < origin.Y + 64f && !float.IsPositiveInfinity(downCost))
                    downCost = Math.Max(0f, downCost - 45f);
                if (currentCost >= interruptThreshold)
                {
                    bool reversedForHazard = false;
                    // On open-sky fast bosses (Empress, Duke, Cultist, Moon Lord, air Pillars) and closed caverns (Plantera, Golem),
                    // dodge vertically instead of reversing horizontally and braking into trailing shots or chasing aerial mobs.
                    if (!wallOfFlesh && !plantera && !golem && !duke && !empress && !cultist && !moonLord && !airPillar && !solarPillar && !destroyerHeadDanger &&
                        reversePassable && actor.dashDelay >= 0 && now >= state.LastTurnTick + 12u)
                    {
                        float revFlat = Cost(new Vector2(-dir * flatHoriz, flatDy));
                        float revUp = safeClimb ? Cost(new Vector2(-dir * evalRun, upDy)) : float.PositiveInfinity;
                        float revDown = canDescendAir ? Cost(new Vector2(-dir * evalRun, downDy)) : float.PositiveInfinity;
                        float bestFwd = Math.Min(flatCost, Math.Min(upCost, downCost));
                        float bestRev = Math.Min(revFlat, Math.Min(revUp, revDown));
                        if (bestRev + 100f < bestFwd)
                        {
                            dir = -dir;
                            state.Horizontal = dir;
                            state.LastTurnTick = now;
                            turned = true;
                            reversedForHazard = true;
                            if ((grounded || canHover) && revFlat <= revUp && revFlat <= revDown)
                                state.VerticalMode = 0;
                            else if (revDown <= revUp && canDescendAir)
                            {
                                state.VerticalMode = canDropPlatform ? -1 : -2;
                                state.VerticalStartY = feet.Y;
                                state.DropPassY = dropPassY;
                                state.VerticalUntil = now + (canDropPlatform ? 24u : 48u);
                            }
                            else if (safeClimb)
                            {
                                state.VerticalMode = 1;
                                state.VerticalStartY = feet.Y;
                                state.VerticalUntil = now + (hasWings ? 40u : 20u);
                            }
                        }
                    }
                    if (!reversedForHazard)
                    {
                        if ((grounded || canHover && !dukeP3 && !(duke && TornadoThreat)) && flatCost <= upCost && flatCost <= downCost && flatCost + 60f < currentCost && state.VerticalMode != 0)
                        {
                            state.VerticalMode = 0;
                        }
                        else if (downCost <= upCost && downCost + 60f < currentCost && canDescendAir)
                        {
                            state.VerticalMode = canDropPlatform ? -1 : -2;
                            state.VerticalStartY = feet.Y;
                            state.DropPassY = dropPassY;
                            state.VerticalUntil = now + (canDropPlatform ? 24u : airPillar ? 12u : 48u);
                        }
                        else if (upCost + 60f < currentCost && safeClimb)
                        {
                            state.VerticalMode = 1;
                            state.VerticalStartY = feet.Y;
                            state.VerticalUntil = now + (asphaltRunway ? 22u : airPillar ? 12u : hasWings ? 40u : 20u);
                        }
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
        bool hoverLaunch = hasHoverBoost && (grounded || solarPillar && feet.Y > origin.Y - 112f) && (empress || golem || cultist || moonLord || airPillar || solarPillar) && !empressDash && state.VerticalMode == 0 && canAscend && !headOverhead;
        bool hoverCruise = canHover && (empress && !empressDash || golem || duke || cultist || moonLord || airPillar || solarLowHover) && (!highBand || (airPillar || solarLowHover) && ceilingClear);
        bool barrageWeave = !destroyerHeadDanger && !plantera && !duke && !golem && !solarPillar && !airPillar && !asphaltRunway && !hoverCruise && (tactics.Pattern == AttackPattern.Barrage || chargeWeave || wallOfFlesh || sameHeightLine && bossDist < 560f) &&
            state.VerticalMode == 0 && bossDist < 720f && now >= state.LastWeaveTick + (Main.masterMode ? 8u : 28u);
        if (hoverLaunch)
        {
            state.VerticalMode = 1;
            state.VerticalStartY = feet.Y;
            state.VerticalUntil = now + (solarPillar ? 24u : 14u);
            state.LastWeaveTick = now;
        }
        else if (barrageWeave)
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
                float reach = Math.Clamp(cap.EstimatedReach, 48f, 260f);
                bool safeOutwardRoom = wallOfFlesh || displacement * dir < safeEdge - 260f;
                bool spazP2Flame = target.ModNPC == null && target.type == NPCID.Spazmatism && target.ai[0] >= 3f;
                // Shield of Cthulhu (dashType == 2) bounces the player BACKWARDS on NPC contact!
                // Never dash with EoCShield when overlapping or facing a close boss/twin/arm hitbox (prevents bonk-loop trapping).
                bool eocBonkTrap = actor.dashType == 2 && (Overlapping ||
                    Math.Abs(bossOffset.Y) < 128f && bossOffset.X * dir > -64f && bossOffset.X * dir < 420f ||
                    ClosestThreatDistance < 400f && Math.Abs(ClosestThreatOffset.Y) < 128f && ClosestThreatOffset.X * dir > -64f && ClosestThreatOffset.X * dir < 380f);
                bool dashIntoCloseThreat =
                    ClosestThreatDistance < (golem ? 400f : 320f) && ClosestThreatOffset.X * dir > 0f && Math.Abs(ClosestThreatOffset.Y) < (golem ? 160f : 112f) ||
                    target.damage > 0 && dir == bossSide && bossDist < (duke || golem ? 480f : 320f) && Math.Abs(bossOffset.Y) < (duke ? 160f : golem ? 200f : 128f);
                bool dashingIntoRush = eocBonkTrap || dashIntoCloseThreat ||
                    (bossRushing && dir == bossSide && bossDist < 280f && Math.Abs(bossOffset.Y) < 120f) ||
                    (spazP2Flame && dir == bossSide && bossDist < 420f);
                bool fastOnAsphalt = asphaltRunway && grounded && actor.velocity.X * dir > 12f;
                bool suppressEmpressDash = empress && (empressDash || !grounded && actor.velocity.X * dir >= 2.5f);
                bool recentTurn = turned || now <= state.LastTurnTick + 5;
                bool wantTurnDash = !dashingIntoRush && !suppressEmpressDash && recentTurn && actor.velocity.X * dir < 3.5f &&
                    (bossRushing || IncomingShot || Imminent || bossDist < 720f || airPillar || solarPillar || moonLord);
                bool wantEvadeDash = !dashingIntoRush && !suppressEmpressDash && !fastOnAsphalt && (destroyerHeadDanger || Imminent || IncomingShot || CloseArmThreat || DangerousHeadClose ||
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
                            float dashVy = state.VerticalMode == 1 ? upDy :
                                (state.VerticalMode is -1 or -2 || !grounded && !canHover) ? downDy : 0f;
                            float runCost = Cost(new Vector2(dir * (canHover ? hoverReach : runReach), dashVy));
                            float dashCost = Cost(new Vector2(dir * dashTravel, dashVy));
                            // Never dash into a strictly worse or high-cost hazard (prevents dashing straight into beams,
                            // rainbow trails, bubbles, fists, Twin lasers, Plantera ThornBalls, or spinning Prime).
                            bool planteraCleanDash = !plantera || dashCost <= 15f && (recentTurn || target.life * 2 <= target.lifeMax);
                            bool safeTurnDash = wantTurnDash && dashCost <= Math.Min(runCost, 40f);
                            bool safeEvadeDash = wantEvadeDash && (dashCost <= 80f && dashCost + 60f < runCost && dashCost < runCost * 0.5f ||
                                actor.dashType != 2 && IncomingShot && runCost >= 400f && dashCost <= 260f && dashCost < runCost * 0.35f ||
                                (destroyerHeadDanger || bossRushing && bossDist < 220f) && dashCost <= Math.Min(runCost, 40f) ||
                                actor.dashType != 2 && Overlapping && dashCost + 200f < runCost * 0.65f);
                            if (planteraCleanDash && (safeTurnDash || safeEvadeDash))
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
            vertical = duke ? (feet.Y < origin.Y + 128f ? 1 : 0) :
                golem ? (feet.Y < origin.Y - 176f ? 1 : 0) :
                airPillar && infiniteFlight ? (feet.Y < origin.Y - 64f ? 1 : 0) :
                moonLord && infiniteFlight ? (feet.Y < origin.Y - 48f ? 1 : 0) :
                empressDash ? (feet.Y < origin.Y + 96f ? 1 : 0) :
                empress ? (feet.Y < origin.Y - 176f ? 1 : 0) :
                !destroyer && !plantera && feet.Y < origin.Y - 24f ? 1 : 0;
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
            // Native Hoverboard / Betsy / Celestial Starboard horizontal boost (Down + Jump while airborne):
            // boosts horizontal cruise speed from ~6.7 to ~11.75 px/tick and acceleration 2.5x with zero hooks.
            if (canHover && dir != 0 && !asphaltRunway &&
                (infiniteFlight || fuel > 64 || IncomingShot || Imminent || bossRushing))
            {
                wantJump = true;
                vertical = 1;
            }
            // Controlled wing glide ONLY when well-fueled and falling below the arena (never hover flat mid-air!).
            else if (!grounded && hasWings && !bossRushing && actor.velocity.Y > 5.5f && (infiniteFlight || fuel > 36) &&
                feet.Y > origin.Y + 144f)
                wantJump = true;
        }

        // Keep continuous horizontal momentum and pull back cleanly before the engagement boundary.
        int outHorizontal = dir;
        // On Golem, recharge wings and re-ascend strictly AT the far wall (outHorizontal=0) before crossing the room,
        // so we never drop diagonally down onto Golem's body in the center!
        bool golemWallPitstop = nearGolemWall && Math.Abs(bossOffset.X) > 260f &&
            (state.VerticalMode == -2 || state.VerticalMode == 1 && feet.Y > origin.Y - 480f);
        if (golemWallPitstop)
        {
            outHorizontal = 0;
            dash = 0;
        }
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
            Vector2 prev = h.Offset;
            for (int t = 1; t <= h.Ticks; t++)
            {
                Vector2 cur = h.At(t) - displacement * (t / (float)Horizon);
                Vector2 seg = cur - prev;
                Vector2 d = seg.LengthSquared() > 1f
                    ? prev + seg * Math.Clamp(-Vector2.Dot(prev, seg) / seg.LengthSquared(), 0f, 1f)
                    : cur;
                prev = cur;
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
        for (int i = 0; i < trailCount; i++)
        {
            Hazard h = trails[i];
            bool first = true;
            for (int t = 1; t <= h.Ticks; t++)
            {
                Vector2 d = h.Offset - displacement * (t / (float)Horizon);
                float clearance = Math.Max(Math.Abs(d.X) - h.Extent.X, Math.Abs(d.Y) - h.Extent.Y);
                if (first && clearance <= 0)
                {
                    cost += 80 * Math.Max(1, h.Ticks + 1 - t);
                    first = false;
                }
                cost += Math.Clamp(20 - clearance, 0, 48) * 2;
            }
        }
        for (int i = 0; i < beamCount; i++)
        {
            BeamHazard b = beams[i];
            bool first = true;
            int start = Math.Max(1, b.StartTick);
            for (int t = start; t <= b.EndTick; t++)
            {
                float clearance = b.ClearanceAt(t, displacement * (t / (float)Horizon));
                if (first && clearance <= 0f)
                {
                    cost += 80 * Math.Max(1, b.EndTick + 1 - t);
                    first = false;
                }
                cost += Math.Clamp(24f - clearance, 0f, 48f) * 2f;
            }
        }
        return cost;
    }
}
