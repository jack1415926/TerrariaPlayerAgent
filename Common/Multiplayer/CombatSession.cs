using System;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace TerrariaPlayerAgent.Common;

// A slot can be reused. A training dummy also has a tile identity.
internal sealed record CombatTarget(int Slot, NPC Npc, int Type, object? SpawnIdentity, float TileX, float TileY)
{
    internal static CombatTarget Capture(NPC npc) => new(npc.whoAmI, npc, npc.type,
        npc.GetGlobalNPC<CombatHitProbe>().SpawnIdentity, npc.ai[0], npc.ai[1]);

    internal bool Matches(NPC npc) =>
        ReferenceEquals(npc, Npc) && npc.type == Type &&
        ReferenceEquals(npc.GetGlobalNPC<CombatHitProbe>().SpawnIdentity, SpawnIdentity) &&
        (Type != NPCID.TargetDummy || npc.ai[0] == TileX && npc.ai[1] == TileY);
}

// Combat bindings belong to the current foreground goal. Only an explicit repeat
// may reuse the last local target, and it still needs live identity and range checks.
internal sealed class CombatSession
{
    private (CombatTarget Target, int Generation, string Controller)? previous;
    internal CombatTarget? Target { get; private set; }
    internal LocalCombat? Local { get; private set; }
    internal bool Lost { get; private set; }

    internal void Clear()
    {
        Local = null;
        Target = null;
        Lost = false;
    }

    internal void ForgetPrevious() => previous = null;

    internal void BindModel(CombatTarget? target)
    {
        Clear();
        Target = target;
    }

    internal void BindLocal(CombatTarget target, LocalCombat local, int generation, string controller)
    {
        Local = local;
        Target = target;
        Lost = false;
        previous = (target, generation, controller);
    }

    internal NPC? RepeatTarget(Player actor, int generation, string? controller, int range)
    {
        var candidate = Target ?? (previous is { } saved && saved.Generation == generation &&
            saved.Controller == controller ? saved.Target : null);
        return candidate is { } bound && Main.npc[bound.Slot] is { active: true, life: > 0 } old &&
            bound.Matches(old) && LocalCombat.HasBoundSegmentInRange(actor, old, range) &&
            (bound.Type == NPCID.TargetDummy || LocalCombat.IsBossEncounterActive(old)) ? old : null;
    }

    internal bool MarkLostIfMissing()
    {
        if (Local != null || Target == null || Lost || Resolve() != null) return false;
        Lost = true;
        return true;
    }

    internal NPC? Resolve() => Target is { } target && Main.npc[target.Slot] is { active: true } npc &&
        Includes(npc) ? npc : null;

    internal bool Includes(NPC npc)
    {
        if (Lost || Target is not { } target) return false;
        if (target.Matches(npc)) return true;
        if (npc.realLife >= 0 && npc.realLife == target.Slot && Main.npc[target.Slot] is { } head && target.Matches(head))
            return true;
        return target.Type switch
        {
            NPCID.BrainofCthulhu => npc.type == NPCID.Creeper,
            NPCID.SkeletronHead when Local?.Instruction.Contains("头部") != true =>
                npc.type == NPCID.SkeletronHand && (int)npc.ai[1] == target.Slot,
            NPCID.SkeletronPrime when Local?.Instruction.Contains("头部") != true =>
                LocalCombat.LinkedPrimeArm(npc, target.Slot),
            NPCID.TheDestroyer => npc.type == NPCID.Probe,
            NPCID.Plantera => npc.type == NPCID.PlanterasTentacle,
            NPCID.WallofFlesh => npc.type is NPCID.TheHungry or NPCID.TheHungryII or NPCID.WallofFleshEye,
            NPCID.KingSlime => npc.type == NPCID.SlimeSpiked,
            NPCID.Golem => npc.type is NPCID.GolemHead or NPCID.GolemHeadFree or NPCID.GolemFistLeft or NPCID.GolemFistRight,
            NPCID.DukeFishron => npc.type is NPCID.DetonatingBubble or NPCID.Sharkron or NPCID.Sharkron2,
            NPCID.CultistBoss => npc.type is NPCID.AncientLight or NPCID.AncientDoom or NPCID.AncientCultistSquidhead,
            NPCID.MoonLordCore => npc.type is NPCID.MoonLordHead or NPCID.MoonLordHand or NPCID.MoonLordFreeEye or NPCID.MoonLordLeechBlob,
            _ when LocalCombat.IsLunarPillar(target.Type) => LocalCombat.IsPillarMinion(target.Type, npc.type),
            _ when LocalCombat.IsWormBoss(target.Type) =>
                LocalCombat.IsWormBoss(npc.type) || npc.type == NPCID.VileSpitEaterOfWorlds,
            _ => false
        };
    }

    // The caller keeps the original goal, authorization and deadline across target changes.
    internal bool TryTransfer(Player? actor, MultiplayerTasks.Goal fight, out string? notice)
    {
        notice = null;
        if (Local is not { IsSustainedBoss: true } combat || Target is not { Npc.life: <= 0 } defeated ||
            actor is not { dead: false }) return false;

        NPC? next;
        if (fight.text.Contains("双子") && combat.BoundType is NPCID.Spazmatism or NPCID.Retinazer)
        {
            int sibling = combat.BoundType == NPCID.Spazmatism ? NPCID.Retinazer : NPCID.Spazmatism;
            next = Main.npc.FirstOrDefault(n => n.active && n.life > 0 && LocalCombat.IsHostile(n) &&
                n.type == sibling && actor.WithinRange(n.Center, 2400));
            if (next == null) return false;
            notice = $"已击败 {defeated.Npc.FullName}，继续对付 {next.FullName}。";
        }
        else if (LocalCombat.IsWormBoss(combat.BoundType))
        {
            next = Main.npc.Where(n => n.active && n.life > 0 && LocalCombat.IsWormBoss(n.type) &&
                actor.WithinRange(n.Center, 1200)).MinBy(n => Vector2.DistanceSquared(actor.Center, n.Center));
            if (next == null) return false;
        }
        else return false;

        int slot = combat.Flexible ? SurvivalEquipment.WeaponSlot(actor, next) : -1;
        int weapon = slot >= 0 ? actor.inventory[slot].type : combat.SelectedWeapon;
        BindLocal(CombatTarget.Capture(next), LocalCombat.TransferSibling(actor, next, combat, weapon),
            fight.actorGeneration, fight.controllerToken);
        return true;
    }
}
