using System;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace TerrariaPlayerAgent.Common;

// Terraria 1.4.4.9 NPC.VanillaAI_Inner, styles 4, 11, 12, 30-32 and 69. Read live state
// only. These observations neither grant a target nor own inputs or cooldowns.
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
            case NPCID.EyeofCthulhu when npc.aiStyle == NPCAIStyleID.EyeOfCthulhu:
                if (ai[0] is 1 or 2) return new(AttackPattern.Transform);
                if (ai[0] is not (0 or 3)) return default;
                // Allow one slow weapon cycle to start crossing the line of attack.
                float hover = ai[0] == 3 ? 200 : Main.expertMode ? 210 : 600;
                return ai[1] switch
                {
                    0 => new(ai[2] >= hover - 48 ? AttackPattern.Windup : AttackPattern.Hover),
                    1 => new(AttackPattern.Windup),
                    2 => new(AttackPattern.Charge),
                    3 or 5 when ai[0] == 3 => new(AttackPattern.Windup),
                    4 when ai[0] == 3 => new(AttackPattern.Charge),
                    _ => default
                };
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
            default: return default;
        }
    }

    // AI_069 checks the targeted player's top-left against the ocean bounds.
    // Do not chase inland or below the surface just to regain a firing angle.
    internal static bool AllowsStation(Player actor, NPC target, Vector2 feet)
    {
        if (target.type != NPCID.DukeFishron || target.ModNPC != null ||
            target.aiStyle != NPCAIStyleID.DukeFishron) return true;
        Vector2 position = feet - new Vector2(actor.width / 2f, actor.height);
        return position.Y >= 800 && position.Y <= Main.worldSurface * 16 &&
            (position.X <= 6400 || position.X >= Main.maxTilesX * 16 - 6400);
    }

    internal float Priority(Player owner, NPC npc, bool ready)
    {
        if (!Known) return 0;
        if (Pattern == AttackPattern.Leaving) return -240;
        bool threateningOwner = !owner.dead && npc.target == owner.whoAmI && owner.WithinRange(npc.Center, 240) &&
            Vector2.Dot(npc.velocity, owner.Center - npc.Center) > 0;
        // A linked, hittable hand is valuable while it threatens the team or shields the head in expert.
        float bonus = Appendage && ready && (Main.expertMode || Pressure) ? 112 : 0;
        if (threateningOwner) bonus += owner.itemAnimation > 0 && owner.HeldItem.damage > 0 ? 96 : 56;
        return bonus;
    }

    internal float WeaponFit(Item item, AttackForm form, int cycle)
    {
        if (!Known || form.Summon()) return 1;
        float fit = Pressure && form is AttackForm.Swing or AttackForm.Thrust or AttackForm.Spear ? 0.25f : 1;
        if (Pressure && cycle > 30) fit *= 0.8f;
        if (Pressure && item.channel) fit *= 0.65f;
        if (Pattern == AttackPattern.Barrage && form == AttackForm.Shot && cycle <= 24) fit *= 1.2f;
        return fit;
    }
}
