using System;
using Microsoft.Xna.Framework;
using Mono.Cecil.Cil;
using MonoMod.Cil;
using Terraria;
using Terraria.ID;
using Terraria.DataStructures;
using Terraria.ModLoader;

namespace TerrariaPlayerAgent.Common;

// The native quick-use and hook collision routines have local-owner branches.
// Supply the route aim and owner only for the authoritative actor's current hook.
internal static class NativeGrapple
{
    internal static void Load()
    {
        IL_Player.QuickGrapple += QuickUse;
        IL_Projectile.AI_007_GrapplingHooks += HookOwner;
    }

    internal static void Unload()
    {
        IL_Player.QuickGrapple -= QuickUse;
        IL_Projectile.AI_007_GrapplingHooks -= HookOwner;
    }

    internal static float Range(Player actor)
    {
        Item? hook = actor.QuickGrapple_GetItemToUse();
        // AI_007's travel limit for the ordinary Grappling Hook in 2026.10.3.1.
        return hook is { IsAir: false, ModItem: null, shoot: ProjectileID.Hook, shootSpeed: > 0 } ? 300 : 0;
    }

    internal static void ObserveSpawn(IEntitySource source, Projectile projectile)
    {
        if (projectile.type == ProjectileID.Hook && source is EntitySource_ItemUse { Entity: Player actor } &&
            projectile.owner == actor.whoAmI && Aim(actor).HasValue)
        {
            ModContent.GetInstance<DemoPlayerSystem>().RecordRouteHook(projectile);
            if (Main.netMode == NetmodeID.Server)
                NetMessage.SendData(MessageID.SyncProjectile, number: projectile.whoAmI);
        }
        else if (projectile.type == ProjectileID.TrackHook &&
            projectile.owner >= 0 && projectile.owner < Main.maxPlayers &&
            Main.player[projectile.owner] is { dead: false } cartActor &&
            NativeCombat.IsAuthoritativeActor(cartActor))
        {
            ModContent.GetInstance<DemoPlayerSystem>().RecordRouteHook(projectile);
            if (Main.netMode == NetmodeID.Server)
                NetMessage.SendData(MessageID.SyncProjectile, number: projectile.whoAmI);
        }
    }

    private static Vector2? Aim(Player actor) => NativeCombat.IsAuthoritativeActor(actor)
        ? ModContent.GetInstance<DemoPlayerSystem>().RouteHookAim : null;

    private static void QuickUse(ILContext il)
    {
        var cursor = new ILCursor(il);
        bool foundOwner = false;
        while (cursor.TryGotoNext(MoveType.After, i => i.MatchLdsfld<Main>(nameof(Main.myPlayer))))
        {
            foundOwner = true;
            cursor.Emit(OpCodes.Ldarg_0);
            cursor.EmitDelegate<Func<int, Player, int>>((owner, actor) => Aim(actor).HasValue ? actor.whoAmI : owner);
        }
        cursor.Index = 0;
        bool foundX = false, foundY = false;
        while (cursor.TryGotoNext(MoveType.After, i => i.MatchLdsfld<Main>(nameof(Main.mouseX)) ||
            i.MatchLdsfld<Main>(nameof(Main.mouseY))))
        {
            bool horizontal = cursor.Prev.MatchLdsfld<Main>(nameof(Main.mouseX));
            foundX |= horizontal;
            foundY |= !horizontal;
            cursor.Emit(OpCodes.Ldarg_0);
            cursor.EmitDelegate<Func<int, Player, int>>((value, actor) => Aim(actor) is Vector2 aim
                ? (int)(horizontal ? aim.X - Main.screenPosition.X : aim.Y - Main.screenPosition.Y) : value);
        }
        if (!foundOwner || !foundX || !foundY)
            throw new InvalidOperationException("TPA could not locate the native quick-grapple owner and aim.");
    }

    private static void HookOwner(ILContext il)
    {
        var cursor = new ILCursor(il);
        bool foundOwner = false;
        while (cursor.TryGotoNext(MoveType.After, i => i.MatchLdsfld<Main>(nameof(Main.myPlayer))))
        {
            foundOwner = true;
            cursor.Emit(OpCodes.Ldarg_0);
            cursor.EmitDelegate<Func<int, Projectile, int>>((owner, hook) =>
            {
                var demo = ModContent.GetInstance<DemoPlayerSystem>();
                return (demo.IsRouteHook(hook) && hook.type is ProjectileID.Hook or ProjectileID.TrackHook ||
                    hook.type == ProjectileID.TrackHook) && demo.Actor is { dead: false } actor &&
                    hook.owner == actor.whoAmI && NativeCombat.IsAuthoritativeActor(actor) ? hook.owner : owner;
            });
        }
        if (!foundOwner) throw new InvalidOperationException("TPA could not locate the native hook collision owner.");
    }
}
