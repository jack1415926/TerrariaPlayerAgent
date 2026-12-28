using System;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace TerrariaPlayerAgent.Common;

// Terraria 1.4.4.9 NPC.VanillaAI_Inner, styles 4, 11 and 12. Read live state
// only. These observations neither grant a target nor own inputs or cooldowns.
internal enum AttackPattern { Generic, Hover, Transform, Windup, Charge, Pursuit, Leaving }

internal readonly record struct BossTactics(AttackPattern Pattern, bool Appendage = false)
{
    internal bool Known => Pattern != AttackPattern.Generic;
    internal bool Rush => Pattern is AttackPattern.Charge or AttackPattern.Pursuit;
    internal bool Pressure => Rush || Pattern == AttackPattern.Windup;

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
            case NPCID.SkeletronHead when npc.aiStyle == NPCAIStyleID.SkeletronHead:
                return ai[1] switch
                {
                    0 => new(ai[2] >= 752 ? AttackPattern.Windup : AttackPattern.Hover),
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

    internal float WeaponFit(Player actor, Item item, AttackForm form, int cycle)
    {
        if (!Known || form.Summon()) return 1;
        float fit = Pressure && form is AttackForm.Swing or AttackForm.Thrust or AttackForm.Spear ? 0.25f : 1;
        if (Pressure && cycle > 30) fit *= 0.8f;
        if (item.mana > 0 && actor.statMana < actor.GetManaCost(item) * 2) fit *= 0.55f;
        if (item.useAmmo != AmmoID.None && actor.ChooseAmmo(item) is { stack: <= 3 }) fit *= 0.7f;
        return fit;
    }
}
