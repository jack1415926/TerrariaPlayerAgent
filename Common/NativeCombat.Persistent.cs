using System;
using Microsoft.Xna.Framework;
using Mono.Cecil.Cil;
using MonoMod.Cil;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace TerrariaPlayerAgent.Common;

public sealed partial class NativeCombat
{
    private static MultiplayerProbe Probe => ModContent.GetInstance<MultiplayerProbe>();
    private static MultiplayerTasks Tasks => ModContent.GetInstance<MultiplayerTasks>();

    internal static bool HasSummon(Player actor, Func<int, bool>? accepts = null)
    {
        foreach (var p in Main.ActiveProjectiles)
            if ((p.minion || p.sentry) && p.owner == actor.whoAmI && FindWeaponShot(p) is { } shot &&
                shot.Form.Summon() && IsCurrentShot(p, shot) && accepts?.Invoke(shot.ItemType) != false) return true;
        return false;
    }

    internal static void FocusSummons(Player actor, NPC? target)
    {
        int slot = target?.whoAmI ?? -1;
        if (actor.MinionAttackTargetNPC == slot || !IsAuthoritativeActor(actor)) return;
        if (target != null && !CombatWeapon.Form(actor.HeldItem).Summon() && !HasSummon(actor)) return;
        actor.MinionAttackTargetNPC = slot;
        if (Main.netMode == NetmodeID.Server)
            NetMessage.SendData(MessageID.MinionAttackTargetUpdate, number: actor.whoAmI);
    }

    internal static int RetirePersistent(Player actor) => Retire(actor, true);

    internal static void CancelControlled(Player actor)
    {
        if (Main.netMode == NetmodeID.Server)
        {
            Retire(actor, false);
            FocusSummons(actor, null);
        }
    }

    private static int Retire(Player actor, bool includeSummons)
    {
        if (Main.netMode != NetmodeID.Server) return 0;
        int count = 0;
        foreach (var p in Main.ActiveProjectiles)
        {
            if (p.owner != actor.whoAmI || FindWeaponShot(p) is not { } shot || !ReferenceEquals(shot.Owner, actor) ||
                !(shot.Form.Controlled() || includeSummons && shot.Form.Summon())) continue;
            if (p.minion && shot.Buff > 0 && actor.HasBuff(shot.Buff)) actor.ClearBuff(shot.Buff);
            // Kill can itself trigger a payload. Invalidate ownership before any further AI runs.
            projectileOwners.Remove(p);
            p.active = false;
            NetMessage.SendData(MessageID.KillProjectile, number: p.identity, number2: p.owner);
            count++;
        }
        return count;
    }

    internal static bool ShouldRelease(Player actor, Item held, Vector2? aim)
    {
        if (!CombatWeapon.Form(held).Controlled()) return false;
        foreach (var p in Main.ActiveProjectiles)
        {
            if (p.owner != actor.whoAmI || p.type != held.shoot || FindWeaponShot(p) is not { } shot ||
                shot.AttackSequence != Demo.AttackSequence || !IsCurrentShot(p, shot)) continue;
            return shot.Form switch
            {
                AttackForm.Flail => p.ai[0] != 0 || p.localAI[1] >= (aim.HasValue && actor.Distance(aim.Value) > 56 ? 6 : 18),
                AttackForm.Guided => aim.HasValue && p.Distance(aim.Value) < 36,
                // AI_075 automatically enters the laser stage at 180, then sustains it while held.
                AttackForm.Charge => p.ai[0] >= 210,
                AttackForm.ChannelShot => !CombatWeapon.TryResources(actor, held, out _, out _, out _, paid: true),
                _ => false
            };
        }
        return true;
    }

    private static void HookPersistent(bool load)
    {
        if (load)
        {
            IL_Player.ItemCheck_ApplyPetBuffs += SummonBuff;
            IL_Player.SpawnMinionOnCursor += SummonCursor;
            IL_Player.FindSentryRestingSpot += SummonCursor;
            IL_Player.UpdateMaxTurrets += TurretOwner;
            On_Projectile.SetDefaults += ForgetPreviousShot;
            IL_Projectile.Update += MinionCapacity;
            IL_Projectile.AI_062 += ProjectileControls;
            IL_Projectile.VanillaAI += SentryFire;
            IL_Projectile.AI_015_Flails += ProjectileControls;
            IL_Projectile.AI_009_MagicMissiles += ProjectileControls;
            IL_Projectile.AI_075 += ProjectileControls;
        }
        else
        {
            IL_Player.ItemCheck_ApplyPetBuffs -= SummonBuff;
            IL_Player.SpawnMinionOnCursor -= SummonCursor;
            IL_Player.FindSentryRestingSpot -= SummonCursor;
            IL_Player.UpdateMaxTurrets -= TurretOwner;
            On_Projectile.SetDefaults -= ForgetPreviousShot;
            IL_Projectile.Update -= MinionCapacity;
            IL_Projectile.AI_062 -= ProjectileControls;
            IL_Projectile.VanillaAI -= SentryFire;
            IL_Projectile.AI_015_Flails -= ProjectileControls;
            IL_Projectile.AI_009_MagicMissiles -= ProjectileControls;
            IL_Projectile.AI_075 -= ProjectileControls;
        }
    }

    private static void SummonBuff(ILContext il)
    {
        var c = new ILCursor(il);
        while (c.TryGotoNext(MoveType.After, i => i.MatchLdsfld<Main>(nameof(Main.myPlayer))))
        {
            c.Emit(OpCodes.Ldarg_0);
            c.EmitDelegate<Func<int, Player, int>>((local, actor) =>
                AuthorizedAttack(actor, actor.HeldItem) && CombatWeapon.Form(actor.HeldItem) == AttackForm.Minion
                    ? actor.whoAmI : local);
        }
    }

    private static void SummonCursor(ILContext il)
    {
        var c = new ILCursor(il);
        c.GotoNext(MoveType.After, i => i.MatchCall<Main>("get_MouseWorld"));
        c.Emit(OpCodes.Ldarg_0);
        c.EmitDelegate<Func<Vector2, Player, Vector2>>((mouse, actor) => ProjectileAim(actor) ?? mouse);
    }

    private static void SummonUse(ILContext il)
    {
        foreach (string call in new[] { nameof(Player.AddBuff), "FreeUpPetsAndMinions" })
        {
            var c = new ILCursor(il);
            c.GotoNext(i => i.MatchCall<Player>(call));
            c.GotoPrev(MoveType.After, i => i.MatchLdsfld<Main>(nameof(Main.myPlayer)));
            c.Emit(OpCodes.Ldarg_0);
            c.EmitDelegate<Func<int, Player, int>>((local, actor) =>
                AuthorizedAttack(actor, actor.HeldItem) && CombatWeapon.Form(actor.HeldItem).Summon() ? actor.whoAmI : local);
        }
    }

    private static void TurretOwner(ILContext il)
    {
        ExtendOwnerCheck(il, false, OwnerRule.Any);
        var c = new ILCursor(il);
        c.GotoNext(i => i.MatchCallvirt<Projectile>("get_WipableTurret"));
        c.Remove();
        c.Emit(OpCodes.Ldarg_0);
        c.EmitDelegate<Func<Projectile, Player, bool>>((p, actor) => IsAuthoritativeActor(actor)
            ? p.active && p.owner == actor.whoAmI && p.sentry && !p.TurretShouldPersist() && FindWeaponShot(p) != null
            : p.WipableTurret);
    }

    private static void ForgetPreviousShot(On_Projectile.orig_SetDefaults orig, Projectile p, int type)
    {
        // Incoming network spawns can reuse a Projectile object without going through NewProjectile.
        projectileOwners.Remove(p);
        orig(p, type);
    }

    private static void MinionCapacity(ILContext il)
    {
        var c = new ILCursor(il);
        c.GotoNext(i => i.MatchLdfld<Player>(nameof(Player.maxMinions)));
        EmitOwner(c);
        // The final owner gate sends native netUpdate changes, including aim and attack stages.
        c.GotoNext(i => i.MatchLdfld<Projectile>(nameof(Projectile.netUpdate2)));
        c.GotoPrev(MoveType.After, i => i.MatchLdsfld<Main>(nameof(Main.myPlayer)));
        AdaptOwner(c);
    }

    private static void SentryFire(ILContext il)
    {
        // VanillaAI style 53 checks local ownership, then passes myPlayer as the child owner.
        var c = new ILCursor(il);
        c.GotoNext(i => i.MatchLdcI4(ProjectileID.FrostBlastFriendly), i => i.MatchStloc(out _));
        c.GotoPrev(MoveType.After, i => i.MatchLdsfld<Main>(nameof(Main.myPlayer)));
        AdaptOwner(c);
        EmitOwner(c);
    }

    private static bool OwnsControls(Projectile p) => FindWeaponShot(p) is { } shot &&
        (shot.Form.Controlled() || shot.Form.Summon()) && IsCurrentShot(p, shot);

    private static void EmitOwner(ILCursor c)
    {
        c.GotoNext(MoveType.After, i => i.MatchLdsfld<Main>(nameof(Main.myPlayer)));
        AdaptOwner(c);
    }

    private static void AdaptOwner(ILCursor c)
    {
        c.Emit(OpCodes.Ldarg_0);
        c.EmitDelegate<Func<int, Projectile, int>>((local, p) => OwnsControls(p) ? p.owner : local);
    }

    private static void ProjectileControls(ILContext il)
    {
        var c = new ILCursor(il);
        while (c.TryGotoNext(MoveType.After, i => i.MatchLdsfld<Main>(nameof(Main.myPlayer)))) AdaptOwner(c);
        c.Index = 0;
        while (c.TryGotoNext(MoveType.After, i => i.MatchCall<Main>("get_MouseWorld") ||
            i.MatchLdsfld<Main>(nameof(Main.mouseX)) || i.MatchLdsfld<Main>(nameof(Main.mouseY))))
        {
            bool world = c.Prev.MatchCall<Main>("get_MouseWorld");
            bool x = c.Prev.MatchLdsfld<Main>(nameof(Main.mouseX));
            c.Emit(OpCodes.Ldarg_0);
            if (world)
                c.EmitDelegate<Func<Vector2, Projectile, Vector2>>((mouse, p) =>
                    OwnsControls(p) ? Demo.AttackAim ?? mouse : mouse);
            else
                c.EmitDelegate<Func<int, Projectile, int>>((mouse, p) =>
                    OwnsControls(p) && Demo.AttackAim is Vector2 aim ? (int)(x ? aim.X - Main.screenPosition.X :
                        Main.player[p.owner].gravDir < 0 ? Main.screenPosition.Y + Main.screenHeight - aim.Y :
                        aim.Y - Main.screenPosition.Y) : mouse);
        }
    }
}
