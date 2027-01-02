using System;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace TerrariaPlayerAgent.Common;

// Terraria 1.4.4.9 NPC.VanillaAI_Inner, styles 4, 6, 11, 12, 15, 27-28, 30-32, 37, 43, 45-48, 51, 54, 69, 77-79, 81-82, 84 and 120.
// Read live state only. These observations neither grant a target nor own inputs or cooldowns.
internal enum AttackPattern { Generic, Hover, Transform, Windup, Charge, Pursuit, Leaving, Barrage }

internal readonly record struct BossTactics(AttackPattern Pattern, bool Appendage = false)
{
    internal bool Known => Pattern != AttackPattern.Generic;
    internal bool Rush => Pattern is AttackPattern.Charge or AttackPattern.Pursuit;
    internal bool Pressure => Rush || Pattern is AttackPattern.Windup or AttackPattern.Barrage;

    // Twin eyes share the transformation and initial charge states. Retinazer
    // switches to sustained laser fire instead of charging after transformation.
    private static BossTactics Twin(float phase, float action, bool laser)
    {
        if (phase is 1 or 2) return new(AttackPattern.Transform);
        if (phase is not (0 or 3)) return default;
        if (phase == 3 && laser)
            return action is 0 or 1 ? new(AttackPattern.Barrage) : default;
        return action switch
        {
            0 => new(phase == 3 ? AttackPattern.Barrage : AttackPattern.Hover),
            1 => new(AttackPattern.Windup),
            2 => new(AttackPattern.Charge),
            _ => default
        };
    }

    internal static BossTactics Read(NPC npc)
    {
        if (!npc.active || npc.life <= 0 || npc.ModNPC != null) return default;
        var ai = npc.ai;
        switch (npc.type)
        {
            case NPCID.KingSlime when npc.aiStyle == NPCAIStyleID.KingSlime:
                if (ai[1] == 5f) return new(AttackPattern.Transform);
                return Math.Abs(npc.velocity.Y) > 0.5f ? new(AttackPattern.Charge) : new(AttackPattern.Hover);
            case NPCID.SlimeSpiked:
                return new(AttackPattern.Barrage, true);
            case NPCID.EyeofCthulhu when npc.aiStyle == NPCAIStyleID.EyeOfCthulhu:
                if (ai[0] is 1 or 2) return new(AttackPattern.Transform);
                if (ai[0] is not (0 or 3)) return default;
                // Allow one slow weapon cycle to start crossing the line of attack.
                float hover = ai[0] == 3 ? 200 : Main.expertMode ? 210 : 600;
                bool lowExpertChain = ai[0] == 3 && Main.expertMode && npc.life * 2 <= npc.lifeMax;
                return ai[1] switch
                {
                    0 => new(ai[2] >= hover - 48 ? AttackPattern.Windup : AttackPattern.Hover),
                    1 => new(AttackPattern.Windup),
                    2 => new(AttackPattern.Charge),
                    3 or 5 when ai[0] == 3 => new(lowExpertChain ? AttackPattern.Charge : AttackPattern.Windup),
                    4 when ai[0] == 3 => new(AttackPattern.Charge),
                    _ => default
                };
            case NPCID.EaterofWorldsHead when npc.aiStyle == NPCAIStyleID.Worm:
                return new(npc.velocity.LengthSquared() >= 16f ? AttackPattern.Charge : AttackPattern.Barrage);
            case NPCID.EaterofWorldsBody when npc.aiStyle == NPCAIStyleID.Worm:
            case NPCID.EaterofWorldsTail when npc.aiStyle == NPCAIStyleID.Worm:
                return new(AttackPattern.Barrage, true);
            case NPCID.VileSpitEaterOfWorlds:
                return new(AttackPattern.Charge, true);
            case NPCID.BrainofCthulhu when npc.aiStyle == NPCAIStyleID.BrainOfCthulhu:
                return new(npc.dontTakeDamage ? AttackPattern.Transform : AttackPattern.Pursuit);
            case NPCID.Creeper:
                return new(AttackPattern.Charge, true);
            case NPCID.QueenBee when npc.aiStyle == NPCAIStyleID.QueenBee:
                return ai[0] switch
                {
                    0 => new((int)ai[1] % 2 == 1 ? AttackPattern.Charge : AttackPattern.Windup),
                    1 => new(AttackPattern.Hover),
                    3 => new(AttackPattern.Barrage),
                    4 or 5 => new(AttackPattern.Leaving),
                    _ => new(AttackPattern.Hover)
                };
            case NPCID.WallofFlesh when npc.aiStyle == NPCAIStyleID.WallOfFleshMouth:
            case NPCID.WallofFleshEye when npc.aiStyle == NPCAIStyleID.WallOfFleshEye:
                return new(AttackPattern.Pursuit);
            case NPCID.TheHungry:
            case NPCID.TheHungryII:
                return new(AttackPattern.Charge, true);
            case NPCID.DukeFishron when npc.aiStyle == NPCAIStyleID.DukeFishron:
                return ai[0] switch
                {
                    -1 or 4 or 9 => new(AttackPattern.Transform),
                    0 or 5 or 10 => new(AttackPattern.Hover),
                    1 or 6 or 11 => new(AttackPattern.Charge),
                    2 or 3 or 7 or 8 => new(AttackPattern.Barrage),
                    12 => new(AttackPattern.Windup),
                    _ => default
                };
            case NPCID.DetonatingBubble:
            case NPCID.Sharkron:
            case NPCID.Sharkron2:
                return new(AttackPattern.Charge, true);
            case NPCID.Retinazer when npc.aiStyle == NPCAIStyleID.Retinazer:
            case NPCID.Spazmatism when npc.aiStyle == NPCAIStyleID.Spaazmatism:
                return Twin(ai[0], ai[1], npc.type == NPCID.Retinazer);
            case NPCID.SkeletronPrime when npc.aiStyle == NPCAIStyleID.SkeletronPrimeHead:
            case NPCID.SkeletronHead when npc.aiStyle == NPCAIStyleID.SkeletronHead:
                return ai[1] switch
                {
                    0 => new(ai[2] >= (npc.type == NPCID.SkeletronPrime ? 552 : 752) ? AttackPattern.Windup : AttackPattern.Hover),
                    1 or 2 => new(AttackPattern.Pursuit),
                    3 => new(AttackPattern.Leaving),
                    _ => default
                };
            case NPCID.SkeletronHand when npc.aiStyle == NPCAIStyleID.SkeletronHand:
                int parent = (int)ai[1];
                if (parent < 0 || parent >= Main.maxNPCs || ai[1] != parent ||
                    Main.npc[parent] is not { active: true, type: NPCID.SkeletronHead, aiStyle: NPCAIStyleID.SkeletronHead, life: > 0 } head ||
                    head.ai[1] == 3) return default;
                return ai[2] switch
                {
                    0 or 3 => new(AttackPattern.Hover, true),
                    1 or 4 => new(AttackPattern.Windup, true),
                    2 or 5 => new(AttackPattern.Charge, true),
                    _ => default
                };
            case NPCID.TheDestroyer when npc.aiStyle == NPCAIStyleID.TheDestroyer:
            case NPCID.TheDestroyerBody when npc.aiStyle == NPCAIStyleID.TheDestroyer:
            case NPCID.TheDestroyerTail when npc.aiStyle == NPCAIStyleID.TheDestroyer:
                if (npc.type != NPCID.TheDestroyer &&
                    (npc.realLife < 0 || npc.realLife >= Main.maxNPCs ||
                     Main.npc[npc.realLife] is not { active: true, type: NPCID.TheDestroyer, life: > 0 }))
                    return default;
                bool fastDive = npc.type == NPCID.TheDestroyer && npc.velocity.LengthSquared() >= 25f;
                return new(fastDive ? AttackPattern.Charge : AttackPattern.Barrage, npc.type != NPCID.TheDestroyer);
            case NPCID.Probe:
                return new(AttackPattern.Barrage, true);
            case NPCID.Plantera when npc.aiStyle == NPCAIStyleID.Plantera:
                return new(npc.life * 2 <= npc.lifeMax ? AttackPattern.Pursuit : AttackPattern.Barrage);
            case NPCID.PlanterasTentacle:
                return new(AttackPattern.Pursuit, true);
            case NPCID.Golem when npc.aiStyle == NPCAIStyleID.GolemBody:
                return Math.Abs(npc.velocity.Y) > 1f ? new(AttackPattern.Charge) : new(AttackPattern.Barrage);
            case NPCID.GolemHead when npc.aiStyle == NPCAIStyleID.GolemHead:
            case NPCID.GolemHeadFree when npc.aiStyle == NPCAIStyleID.FreeGolemHead:
                return new(AttackPattern.Barrage);
            case NPCID.GolemFistLeft:
            case NPCID.GolemFistRight:
                return new(AttackPattern.Charge, true);
            case NPCID.HallowBoss when npc.aiStyle == NPCAIStyleID.EmpressOfLight:
                return (int)ai[0] switch
                {
                    0 or 3 or 10 => new(AttackPattern.Transform),
                    1 => new(AttackPattern.Hover),
                    2 or 4 or 5 or 6 or 7 or 11 or 12 => new(AttackPattern.Barrage),
                    8 or 9 => new(ai[1] >= 36f ? AttackPattern.Charge : AttackPattern.Windup),
                    13 => new(AttackPattern.Leaving),
                    _ => default
                };
            case NPCID.CultistBoss when npc.aiStyle == NPCAIStyleID.LunaticCultist:
                return (int)ai[0] switch
                {
                    -1 or 0 => new(AttackPattern.Hover),
                    1 or 5 => new(AttackPattern.Transform),
                    2 or 3 or 4 or 6 or 7 or 8 => new(AttackPattern.Barrage),
                    _ => default
                };
            case NPCID.AncientLight:
            case NPCID.AncientDoom:
            case NPCID.AncientCultistSquidhead:
                return new(AttackPattern.Charge, true);
            case NPCID.MoonLordCore when npc.aiStyle == NPCAIStyleID.MoonLordCore:
                return new(npc.dontTakeDamage ? AttackPattern.Transform : AttackPattern.Barrage);
            case NPCID.MoonLordHead when npc.aiStyle == NPCAIStyleID.MoonLordHead:
            case NPCID.MoonLordHand when npc.aiStyle == NPCAIStyleID.MoonLordHand:
                return new(AttackPattern.Barrage, true);
            case NPCID.MoonLordFreeEye:
            case NPCID.MoonLordLeechBlob:
                return new(AttackPattern.Charge, true);
            case NPCID.LunarTowerSolar:
            case NPCID.LunarTowerVortex:
            case NPCID.LunarTowerNebula:
            case NPCID.LunarTowerStardust:
                return new(AttackPattern.Barrage);
            case NPCID.SolarCrawltipedeHead:
            case NPCID.SolarCrawltipedeBody:
            case NPCID.SolarCrawltipedeTail:
            case NPCID.SolarCorite:
            case NPCID.SolarSroller:
            case NPCID.NebulaBeast:
            case NPCID.StardustWormHead:
                return new(AttackPattern.Charge, true);
            case NPCID.MourningWood:
            case NPCID.Everscream:
            case NPCID.SantaNK1:
                return new(AttackPattern.Barrage);
            case NPCID.Pumpking:
            case NPCID.IceQueen:
                return new(AttackPattern.Pursuit);
            default: return default;
        }
    }

    // Native biome/arena boundary guards: keep Duke Fishron inside the Ocean surface band,
    // Plantera underground, Queen Bee underground if already underground, and Wall of Flesh in Underworld.
    internal static bool AllowsStation(Player actor, NPC target, Vector2 feet)
    {
        if (target.ModNPC != null) return true;
        if (target.type == NPCID.DukeFishron && target.aiStyle == NPCAIStyleID.DukeFishron)
        {
            Vector2 position = feet - new Vector2(actor.width / 2f, actor.height);
            return position.Y >= 800 && position.Y <= Main.worldSurface * 16 &&
                (position.X <= 6400 || position.X >= Main.maxTilesX * 16 - 6400);
        }
        if (target.type == NPCID.Plantera && target.aiStyle == NPCAIStyleID.Plantera)
            return feet.Y > Main.worldSurface * 16 + 32f;
        if (target.type == NPCID.QueenBee && target.aiStyle == NPCAIStyleID.QueenBee &&
            actor.Bottom.Y > Main.worldSurface * 16 + 32f)
            return feet.Y > Main.worldSurface * 16 + 32f;
        if (target.type is NPCID.WallofFlesh or NPCID.WallofFleshEye)
            return feet.Y >= (Main.UnderworldLayer - 32) * 16f && feet.Y <= (Main.maxTilesY - 24) * 16f;
        return true;
    }

    internal float Priority(Player owner, NPC npc, bool ready)
    {
        if (!Known) return 0;
        if (Pattern == AttackPattern.Leaving) return -240;
        bool threateningOwner = !owner.dead && npc.target == owner.whoAmI && owner.WithinRange(npc.Center, 240) &&
            Vector2.Dot(npc.velocity, owner.Center - npc.Center) > 0;
        // A linked, hittable appendage/minion (Skeletron hand, Creeper, Destroyer Probe, Plantera Tentacle, Hungry)
        // is high priority while it threatens the team or shields the head.
        float bonus = Appendage && ready && (Main.expertMode || Pressure) ? 112 : 0;
        // In Expert/Master, Skeletron's head gains +25 defense per alive hand; prioritize hands strongly.
        if (npc.type == NPCID.SkeletronHand && Main.expertMode && ready) bonus += 80;
        if (npc.type == NPCID.Creeper && ready) bonus += 90;
        // The Twins: focus-fire one twin at a time so both never enter Phase 2 together.
        // Finish an already-transformed twin first; otherwise prioritize Spazmatism's Cursed Flame threat.
        if (npc.type is NPCID.Retinazer or NPCID.Spazmatism)
        {
            int siblingType = npc.type == NPCID.Spazmatism ? NPCID.Retinazer : NPCID.Spazmatism;
            NPC? sibling = null;
            for (int i = 0; i < Main.maxNPCs; i++)
            {
                NPC other = Main.npc[i];
                if (other.active && other.life > 0 && other.type == siblingType) { sibling = other; break; }
            }
            if (sibling != null)
            {
                bool selfTransformed = npc.ai[0] >= 1f;
                bool siblingTransformed = sibling.ai[0] >= 1f;
                if (selfTransformed && !siblingTransformed) bonus += 140;
                else if (!selfTransformed && siblingTransformed) bonus -= 90;
                else if (npc.type == NPCID.Spazmatism) bonus += 110;
            }
        }
        if (threateningOwner) bonus += owner.itemAnimation > 0 && owner.HeldItem.damage > 0 ? 96 : 56;
        return bonus;
    }

    internal float WeaponFit(Item item, AttackForm form, int cycle)
    {
        if (!Known || form.Summon()) return 1;
        float fit = Pressure && form is AttackForm.Swing or AttackForm.Thrust or AttackForm.Spear ? 0.25f : 1;
        if (Pressure && cycle > 30) fit *= 0.8f;
        if (Pressure && item.channel && form != AttackForm.ChannelShot) fit *= 0.65f;
        if (Pattern == AttackPattern.Barrage && form is AttackForm.Shot or AttackForm.ChannelShot && cycle <= 24) fit *= 1.2f;
        return fit;
    }
}
