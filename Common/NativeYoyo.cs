using System;
using Microsoft.Xna.Framework;
using Mono.Cecil.Cil;
using MonoMod.Cil;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace TerrariaPlayerAgent.Common;

// Vanilla ordinary yoyos steer and retract in AI_099_2. Keep its timing, range and collision.
internal static class NativeYoyo
{
    internal static void Load()
    {
        IL_Projectile.AI_099_1 += Counterweight;
        IL_Projectile.AI_099_2 += Apply;
        On_Projectile.AI_099_2 += Update;
    }

    internal static void Unload()
    {
        On_Projectile.AI_099_2 -= Update;
        IL_Projectile.AI_099_1 -= Counterweight;
        IL_Projectile.AI_099_2 -= Apply;
    }

    private static void Update(On_Projectile.orig_AI_099_2 orig, Projectile projectile)
    {
        // A replaced actor or a real connection claiming the slot must not inherit a held yoyo.
        if (Main.netMode == NetmodeID.Server && NativeCombat.FindWeaponShot(projectile) is { Form: AttackForm.Yoyo } shot &&
            !NativeCombat.IsCurrentShot(projectile, shot))
        {
            projectile.Kill();
            return;
        }
        orig(projectile);
    }

    private static NativeCombat.WeaponShot? Shot(Projectile projectile) =>
        NativeCombat.FindWeaponShot(projectile) is { Form: AttackForm.Yoyo } shot &&
        NativeCombat.IsCurrentShot(projectile, shot) ? shot : null;

    private static Vector2? Aim(NativeCombat.WeaponShot shot)
    {
        var demo = ModContent.GetInstance<DemoPlayerSystem>();
        return shot.AttackSequence == demo.AttackSequence && shot.Owner.controlUseItem &&
            demo.OwnsWeaponUse(shot.Owner.HeldItem) ? demo.AttackAim : null;
    }

    // Vanilla spawns glove yoyos and counterweights from the original projectile on a hit.
    // Counterweights use mouse deltas. Do not feed the human cursor into the AI's orbit.
    private static void Counterweight(ILContext il)
    {
        var c = new ILCursor(il);
        while (c.TryGotoNext(MoveType.After, i => i.MatchLdsfld<Main>(nameof(Main.myPlayer))))
        {
            c.Emit(OpCodes.Ldarg_0);
            c.EmitDelegate<Func<int, Projectile, int>>((local, p) => Shot(p) != null ? p.owner : local);
        }
        c.Index = 0;
        c.GotoNext(MoveType.After, i => i.MatchLdfld<Player>(nameof(Player.channel)));
        c.Emit(OpCodes.Ldarg_0);
        c.EmitDelegate<Func<bool, Projectile, bool>>((channel, p) =>
            channel && (Shot(p) is not { } shot || Aim(shot).HasValue));
        foreach (string field in new[] { nameof(Main.lastMouseX), nameof(Main.lastMouseY) })
        {
            c.GotoNext(MoveType.After, i => i.MatchLdsfld<Main>(field), i => i.OpCode == OpCodes.Sub);
            c.Emit(OpCodes.Ldarg_0);
            c.EmitDelegate<Func<int, Projectile, int>>((delta, p) => Shot(p) != null ? 0 : delta);
        }
    }

    private static void Apply(ILContext il)
    {
        var cursor = new ILCursor(il);
        int ownerReads = 0;
        while (cursor.TryGotoNext(MoveType.After, i => i.MatchLdsfld<Main>(nameof(Main.myPlayer))))
        {
            ownerReads++;
            cursor.Emit(OpCodes.Ldarg_0);
            cursor.EmitDelegate<Func<int, Projectile, int>>((owner, projectile) =>
                Shot(projectile) != null ? projectile.owner : owner);
        }
        cursor.Index = 0;
        if (ownerReads != 4 || !cursor.TryGotoNext(MoveType.After, i => i.MatchLdfld<Player>(nameof(Player.channel))))
            throw new InvalidOperationException("TPA yoyo owner/channel gates changed.");
        cursor.Emit(OpCodes.Ldarg_0);
        cursor.EmitDelegate<Func<bool, Projectile, bool>>((channel, projectile) =>
            channel && (Shot(projectile) is not { } shot || Aim(shot).HasValue));

        if (!cursor.TryGotoNext(i => i.MatchCall<Main>("get_MouseScreen")) ||
            !cursor.TryGotoNext(MoveType.After, i => i.MatchCall<Vector2>("op_Addition")))
            throw new InvalidOperationException("TPA yoyo cursor calculation changed.");
        cursor.Emit(OpCodes.Ldarg_0);
        cursor.EmitDelegate<Func<Vector2, Projectile, Vector2>>((mouse, projectile) =>
            Shot(projectile) is { } shot ? Aim(shot) ?? mouse : mouse);

        // Returning or superseded yoyos must not keep the actor's newer item use busy.
        cursor.Index = 0;
        if (!cursor.TryGotoNext(i => i.MatchStfld<Player>(nameof(Player.heldProj))) ||
            !cursor.TryGotoPrev(MoveType.After, i => i.MatchLdloc(0)))
            throw new InvalidOperationException("TPA yoyo held-item pose gate changed.");
        cursor.Emit(OpCodes.Ldarg_0);
        cursor.EmitDelegate<Func<bool, Projectile, bool>>((skip, projectile) =>
            skip || Shot(projectile) is { } shot && !Aim(shot).HasValue);
    }
}
