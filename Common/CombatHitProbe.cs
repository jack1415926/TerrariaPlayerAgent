using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ModLoader;

namespace TerrariaPlayerAgent.Common;

// Server-owned AI projectiles hit on the server. ModPlayer.OnHitNPCWithProj is documented
// client-only, so the authoritative record comes from the GlobalNPC hook.
public sealed class CombatHitProbe : GlobalNPC
{
    public override bool InstancePerEntity => true;
    internal object SpawnIdentity { get; private set; } = new();

    public override void SetDefaults(NPC entity)
    {
        SpawnIdentity = new object();
    }

    public override void OnSpawn(NPC npc, IEntitySource source)
    {
        SpawnIdentity = new object();
    }

    private static bool AuthorizedRelease(NPC npc, Player player, Item item) =>
        ModContent.GetInstance<MultiplayerTasks>().ActiveSummonOrder(player)?.MatchesButterfly(npc, item) == true;

    public override bool? CanBeHitByItem(NPC npc, Player player, Item item) =>
        npc.type == NPCID.EmpressButterfly && Main.netMode == NetmodeID.Server &&
        NativeCombat.IsAuthoritativeActor(player) && !AuthorizedRelease(npc, player, item) ? false : null;

    public override bool? CanBeHitByProjectile(NPC npc, Projectile projectile) =>
        npc.type == NPCID.EmpressButterfly && Main.netMode == NetmodeID.Server &&
        NativeCombat.FindWeaponShot(projectile) != null ? false : null;

    public override void ModifyHitByItem(NPC npc, Player player, Item item, ref NPC.HitModifiers modifiers)
    {
        // 1.4.4.9 StrikeNPC marks single-player hits locally. The server normally
        // gets the interaction from MessageBuffer; the virtual Player has no client.
        if (npc.type == NPCID.EmpressButterfly && Main.netMode == NetmodeID.Server &&
            NativeCombat.IsAuthoritativeActor(player) &&
            ModContent.GetInstance<MultiplayerTasks>().ActiveSummonOrder(player) is { } order &&
            order.MatchesButterfly(npc, item))
        {
            npc.PlayerInteraction(player.whoAmI);
            order.RecordButterflyHit();
        }
    }

    public override void OnHitByProjectile(NPC npc, Projectile projectile, NPC.HitInfo hit, int damageDone)
    {
        if (Main.netMode != NetmodeID.Server) return;
        var system = ModContent.GetInstance<DemoPlayerSystem>();
        if (system.Actor is not { } actor || projectile.owner != actor.whoAmI) return;
        if (!NativeCombat.IsAuthoritativeActor(actor)) return;
        system.RecordProjectileHit(projectile, npc, damageDone);
    }
}
