using System;
using System.Linq;
using System.Runtime.CompilerServices;
using Microsoft.Xna.Framework;
using Mono.Cecil.Cil;
using MonoMod.Cil;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.Localization;
using Terraria.ModLoader;

namespace TerrariaPlayerAgent.Common;

// The owner checks used here were inspected in tML 2026.08.3.0. Never change Main.myPlayer.
public sealed class NativeCombat : ModSystem
{
    internal sealed record WeaponShot(Player Owner, int Generation, int AttackSequence, int ItemType);
    private static readonly ConditionalWeakTable<Projectile, WeaponShot> projectileOwners = new();

    internal static WeaponShot? FindWeaponShot(Projectile projectile) =>
        projectileOwners.TryGetValue(projectile, out var shot) ? shot : null;

    public override void Load()
    {
        IL_Player.ItemCheck_Inner += ItemStart;
        IL_Player.ItemCheck_OwnerOnlyCode += MeleeOwner;
        IL_Player.ItemCheck_Shoot += ProjectileStart;
        IL_Player.ItemCheck_ApplyUseStyle_Inner += ServerSwingPose;
        IL_Player.UpdateMeleeHitCooldowns += MeleeCooldown;
        IL_Projectile.Damage += ServerProjectileDamage;
        On_Projectile.NewProjectile_IEntitySource_float_float_float_float_int_int_float_int_float_float_float += TrackWeaponShot;
        On_Player.ItemCheck_PlayInstruments += PlayInstruments;
        IL_Player.Hurt_HurtInfo_bool += LethalHurt;
        On_Player.UpdateDead += UpdateDead;
        On_Player.DropTombstone += DropTombstone;
    }

    public override void Unload()
    {
        IL_Player.ItemCheck_Inner -= ItemStart;
        IL_Player.ItemCheck_OwnerOnlyCode -= MeleeOwner;
        IL_Player.ItemCheck_Shoot -= ProjectileStart;
        IL_Player.ItemCheck_ApplyUseStyle_Inner -= ServerSwingPose;
        IL_Player.UpdateMeleeHitCooldowns -= MeleeCooldown;
        IL_Projectile.Damage -= ServerProjectileDamage;
        On_Projectile.NewProjectile_IEntitySource_float_float_float_float_int_int_float_int_float_float_float -= TrackWeaponShot;
        projectileOwners.Clear();
        On_Player.ItemCheck_PlayInstruments -= PlayInstruments;
        IL_Player.Hurt_HurtInfo_bool -= LethalHurt;
        On_Player.UpdateDead -= UpdateDead;
        On_Player.DropTombstone -= DropTombstone;
    }

    // A client mirror and a slot claimed by a real connection must never simulate damage.
    internal static bool IsAuthoritativeActor(Player player) =>
        Main.netMode is NetmodeID.SinglePlayer or NetmodeID.Server &&
        player.active && player.whoAmI >= 0 && player.whoAmI < Main.maxPlayers &&
        ReferenceEquals(player, ModContent.GetInstance<DemoPlayerSystem>().Actor) &&
        ReferenceEquals(Main.player[player.whoAmI], player) &&
        (Main.netMode == NetmodeID.SinglePlayer || Netplay.Clients[player.whoAmI].State == 0);

    private static void UpdateDead(On_Player.orig_UpdateDead orig, Player player)
    {
        orig(player);
        // The native countdown runs for extra slots, but only the local slot calls Spawn.
        if (!IsAuthoritativeActor(player) || !player.dead || player.respawnTimer > 0 ||
            player.difficulty != PlayerDifficultyID.SoftCore)
            return;
        player.FindSpawn();
        if (!Player.CheckSpawn(player.SpawnX, player.SpawnY))
            player.SpawnX = player.SpawnY = -1;
        var system = ModContent.GetInstance<DemoPlayerSystem>();
        int generation = system.ActorGeneration;
        player.Spawn(PlayerSpawnContext.ReviveFromDeath);
        if (system.ActorGeneration == generation) system.RecordActorRespawn();
    }

    private void DropTombstone(On_Player.orig_DropTombstone orig, Player player,
        long coins, NetworkText deathText, int hitDirection)
    {
        if (Main.netMode != NetmodeID.Server || !IsAuthoritativeActor(player))
        {
            orig(player, coins, deathText, hitDirection);
            return;
        }
        int before = Main.projectile.Count(IsActiveGrave);
        orig(player, coins, deathText, hitDirection);
        int after = Main.projectile.Count(IsActiveGrave);
        Mod.Logger.Info($"[TPA-Death] tick={Main.GameUpdateCount}, slot={player.whoAmI}, " +
            $"position={player.position}, newTombstoneProjectiles={after - before}");
    }

    private static bool IsActiveGrave(Projectile projectile) =>
        projectile.active && ProjectileID.Sets.IsAGravestone[projectile.type];

    private enum OwnerRule { Supported, Melee, ServerSwing, Ranged, Any }

    private static bool IsSinglePlayerMelee(Player player) => Main.netMode == NetmodeID.SinglePlayer &&
        player.HeldItem.type is ItemID.WoodenSword or ItemID.IronBroadsword;

    // Representative server swing only. The field checks guard against a modded item merely
    // sharing the ID; the ID whitelist stays until the hitbox path is verified in game.
    private static bool IsServerSwing(Player player) => Main.netMode == NetmodeID.Server && IsSwingWeapon(player.HeldItem);

    internal static bool IsSwingWeapon(Item item) =>
        item.ModItem == null && item.damage > 0 && item.DamageType.CountsAsClass(DamageClass.Melee) &&
        item.pick == 0 && item.axe == 0 && item.hammer == 0 && !item.channel &&
        item.useStyle == ItemUseStyleID.Swing && !item.noMelee && item.shoot <= ProjectileID.None;

    internal static bool IsSupportedServerWeapon(Item item) =>
        !item.IsAir && (item.type == ItemID.CopperShortsword || IsSwingWeapon(item) || IsBow(item) || IsStaff(item));

    internal static bool IsBow(Item item) => item.ModItem == null && item.damage > 0 && !item.channel &&
        item.useAmmo == AmmoID.Arrow && item.shoot == ProjectileID.WoodenArrowFriendly &&
        item.useStyle == ItemUseStyleID.Shoot && item.noMelee;

    internal static bool IsStaff(Item item) =>
        item.type is ItemID.AmethystStaff or ItemID.TopazStaff or ItemID.SapphireStaff or
            ItemID.EmeraldStaff or ItemID.RubyStaff or ItemID.DiamondStaff or ItemID.AmberStaff &&
        item.ModItem == null && item.mana > 0 && item.shoot > ProjectileID.None &&
        item.useAmmo == AmmoID.None && item.useStyle == ItemUseStyleID.Shoot && !item.channel && item.noMelee;

    internal static bool IsAimed(Item item) => IsBow(item) || IsStaff(item);

    private static bool SupportedArrow(Item item) => item.type is ItemID.WoodenArrow or ItemID.FlamingArrow or ItemID.FrostburnArrow;

    internal static bool CanAttack(Player player, Item item) => CanAttack(player, item, out _);

    internal static bool CanAttack(Player player, Item item, out Item? ammo)
    {
        ammo = null;
        if (!IsSupportedServerWeapon(item)) return false;
        if (IsBow(item))
        {
            ammo = player.ChooseAmmo(item);
            return ammo is { stack: > 0, favorited: false } && SupportedArrow(ammo);
        }
        return !IsStaff(item) || player.CheckMana(item, pay: false, blockQuickMana: true);
    }

    internal static bool IsWoodenBow(Item item) => item.type == ItemID.WoodenBow &&
        item.useAmmo == AmmoID.Arrow && item.shoot == ProjectileID.WoodenArrowFriendly &&
        item.useStyle == ItemUseStyleID.Shoot && item.noMelee;

    internal static bool HasWoodenArrow(Player player, Item bow) =>
        player.ChooseAmmo(bow) is { type: ItemID.WoodenArrow, consumable: true, stack: > 0 };

    // The last chop can finish before the same swing reaches the native melee code.
    internal static bool HasServerSwingPose(Player player, Item item) => Main.netMode == NetmodeID.Server &&
        (IsSwingWeapon(item) || NativeMining.SupportedAxe(item) || NativeMining.ActiveServerTool(player));

    private static bool IsServerShortsword(Player player) => Main.netMode == NetmodeID.Server &&
        player.HeldItem.type == ItemID.CopperShortsword;

    private static bool IsServerProjectileWeapon(Player player) => IsServerShortsword(player) ||
        Main.netMode == NetmodeID.Server && IsAimed(player.HeldItem);

    private static void PlayInstruments(On_Player.orig_ItemCheck_PlayInstruments orig, Player player, Item item)
    {
        // The server-side swing enters owner-only code, where instrument input expects a local client.
        if (Main.dedServ && (IsServerSwing(player) || NativeMining.ActiveServerTool(player) || NativeSurvival.UsingGrowth(player)) &&
            IsAuthoritativeActor(player)) return;
        orig(player, item);
    }

    private static bool AllowedByRule(Player player, OwnerRule rule) => rule switch
    {
        OwnerRule.Melee => IsSinglePlayerMelee(player) || IsServerSwing(player) ||
            NativeMining.Active(player) || NativeSurvival.UsingGrowth(player),
        OwnerRule.ServerSwing => HasServerSwingPose(player, player.HeldItem),
        // PickAmmo runs before this gate and may already have consumed the last arrow.
        OwnerRule.Ranged => IsServerProjectileWeapon(player),
        OwnerRule.Supported => IsSinglePlayerMelee(player) || IsServerSwing(player) ||
            IsServerProjectileWeapon(player) || NativeMining.Active(player),
        _ => true
    };

    private static void ItemStart(ILContext il) => ExtendOwnerCheck(il, false, OwnerRule.Supported);
    private static void MeleeOwner(ILContext il) => ExtendOwnerCheck(il, false, OwnerRule.Melee);
    // The first hit sets a per-NPC cooldown. Let the authoritative server swing run its native countdown.
    private static void MeleeCooldown(ILContext il) => ExtendOwnerCheck(il, false, OwnerRule.ServerSwing);
    private static void ProjectileStart(ILContext il)
    {
        ExtendOwnerCheck(il, false, OwnerRule.Ranged);
        var cursor = new ILCursor(il);
        if (!cursor.TryGotoNext(MoveType.After, i => i.MatchCall<Main>("get_MouseWorld")))
            throw new InvalidOperationException($"TPA projectile aim missing in {il.Method.Name}; recheck the tML version.");
        cursor.Emit(OpCodes.Ldarg_0);
        cursor.EmitDelegate<Func<Vector2, Player, Vector2>>((mouse, player) =>
            Main.netMode == NetmodeID.Server && IsServerProjectileWeapon(player) &&
                IsAuthoritativeActor(player)
                ? ProjectileAim(player)
                : mouse);

        if (!cursor.TryGotoNext(MoveType.Before, i => i.MatchCall("Terraria.ModLoader.CombinedHooks", "ModifyShootStats")) ||
            !cursor.TryGotoPrev(MoveType.After, i => i.MatchCall<Vector2>(".ctor")) ||
            !il.Instrs[cursor.Index - 4].MatchLdloca(out int velocity))
            throw new InvalidOperationException($"TPA projectile velocity missing in {il.Method.Name}; recheck the tML version.");
        // Supply horizontal aim before the native shoot-stat hooks apply weapon modifiers.
        cursor.Emit(OpCodes.Ldloca, il.Body.Variables[velocity]);
        cursor.Emit(OpCodes.Ldarg_0);
        cursor.EmitDelegate<SetProjectileVelocity>((ref Vector2 nativeVelocity, Player player) =>
        {
            if (IsServerShortsword(player) && IsAuthoritativeActor(player))
                nativeVelocity = new Vector2(player.direction * nativeVelocity.Length(), 0f);
            else if (Main.netMode == NetmodeID.Server && IsAimed(player.HeldItem) && IsAuthoritativeActor(player))
                nativeVelocity = (ProjectileAim(player) - player.MountedCenter)
                    .SafeNormalize(new Vector2(player.direction, 0f)) * nativeVelocity.Length();
        });
    }

    private static Vector2 ProjectileAim(Player player) =>
        (IsAimed(player.HeldItem) ? ModContent.GetInstance<DemoPlayerSystem>().AttackAim : null) ??
        player.MountedCenter + new Vector2(64f * player.direction, 0f);

    private delegate void SetProjectileVelocity(ref Vector2 velocity, Player player);

    private static int TrackWeaponShot(
        On_Projectile.orig_NewProjectile_IEntitySource_float_float_float_float_int_int_float_int_float_float_float orig,
        IEntitySource source, float x, float y, float speedX, float speedY, int type, int damage,
        float knockback, int owner, float ai0, float ai1, float ai2)
    {
        int index = orig(source, x, y, speedX, speedY, type, damage, knockback, owner, ai0, ai1, ai2);
        if (index < 0 || index >= Main.maxProjectiles) return index;

        Projectile projectile = Main.projectile[index];
        NativeGrapple.ObserveSpawn(source, projectile);
        if (Main.netMode != NetmodeID.Server) return index;
        projectileOwners.Remove(projectile);
        if (source is EntitySource_ItemUse { Entity: Player player } use &&
            (type == ProjectileID.CopperShortswordStab && use.Item.type == ItemID.CopperShortsword ||
                IsBow(use.Item) && source is EntitySource_ItemUse_WithAmmo ammo &&
                ammo.AmmoItemIdUsed is ItemID.WoodenArrow or ItemID.FlamingArrow or ItemID.FrostburnArrow &&
                type is ProjectileID.WoodenArrowFriendly or ProjectileID.FireArrow or ProjectileID.FrostburnArrow ||
                IsStaff(use.Item) && type == use.Item.shoot) &&
            projectile.owner == player.whoAmI && IsAuthoritativeActor(player))
        {
            var demo = ModContent.GetInstance<DemoPlayerSystem>();
            projectileOwners.Add(projectile, new WeaponShot(player, demo.ActorGeneration, demo.AttackSequence, use.Item.type));
            if (source is EntitySource_ItemUse_WithAmmo arrow && IsBow(use.Item))
                demo.RecordBowShot(projectile, use.Item.type, arrow.AmmoItemIdUsed);
            // Vanilla only broadcasts creation for the local owner.
            NetMessage.SendData(MessageID.SyncProjectile, number: index);
        }
        return index;
    }

    private static void ServerProjectileDamage(ILContext il)
    {
        var cursor = new ILCursor(il);
        // Match the NPC hit gate after the earlier projectile-versus-player and tile-cutting owner checks.
        if (!cursor.TryGotoNext(MoveType.After,
            i => i.MatchLdfld<Projectile>(nameof(Projectile.owner)),
            i => i.MatchLdsfld<Main>(nameof(Main.myPlayer)),
            i => i.MatchBneUn(out _), i => i.MatchLdcR4(1f)))
            throw new InvalidOperationException($"TPA projectile damage owner check missing in {il.Method.Name}; recheck the tML version.");
        cursor.Index -= 2;
        cursor.Emit(OpCodes.Ldarg_0);
        cursor.EmitDelegate<Func<int, Projectile, int>>((local, projectile) =>
            Main.netMode == NetmodeID.Server && projectileOwners.TryGetValue(projectile, out var shot) &&
            shot.Owner is { dead: false, hostile: false } player && projectile.owner == player.whoAmI &&
            shot.Generation == ModContent.GetInstance<DemoPlayerSystem>().ActorGeneration &&
            IsAuthoritativeActor(player) ? projectile.owner : local);
    }

    private static void LethalHurt(ILContext il) => ExtendOwnerCheck(il, true, OwnerRule.Any);

    private static void ServerSwingPose(ILContext il)
    {
        var cursor = new ILCursor(il);
        if (!cursor.TryGotoNext(MoveType.After, i => i.MatchLdsfld<Main>(nameof(Main.dedServ))))
            throw new InvalidOperationException($"TPA swing pose check missing in {il.Method.Name}; recheck the tML version.");
        cursor.Emit(OpCodes.Ldarg_0);
        cursor.Emit(OpCodes.Ldarg_2);
        // The native melee hitbox is anchored at the item location computed by this routine.
        cursor.EmitDelegate<Func<bool, Player, Item, bool>>((dedicated, player, item) =>
            dedicated && !(HasServerSwingPose(player, item) && IsAuthoritativeActor(player)));
    }

    private static void ExtendOwnerCheck(ILContext il, bool last, OwnerRule rule)
    {
        var cursor = new ILCursor(il);
        bool found;
        if (last)
        {
            cursor.Index = il.Instrs.Count;
            found = cursor.TryGotoPrev(MoveType.After, i => i.MatchLdsfld<Main>(nameof(Main.myPlayer)));
        }
        else
            found = cursor.TryGotoNext(MoveType.After, i => i.MatchLdsfld<Main>(nameof(Main.myPlayer)));
        if (!found)
            throw new InvalidOperationException($"TPA combat owner check missing in {il.Method.Name}; recheck the tML version.");
        cursor.Emit(OpCodes.Ldarg_0);
        cursor.EmitDelegate<Func<int, Player, int>>((owner, player) =>
            IsAuthoritativeActor(player) && AllowedByRule(player, rule) ? player.whoAmI : owner);
    }
}
