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

// The owner checks used here were inspected in tML 2026.10.3.1. Never change Main.myPlayer.
public sealed partial class NativeCombat : ModSystem
{
    internal sealed record WeaponShot(Player Owner, int Generation, int AttackSequence, int ItemType, AttackForm Form, string? Controller, int Buff, string? Goal, int Identity = -1);
    private static readonly ConditionalWeakTable<Projectile, WeaponShot> projectileOwners = new();

    internal static WeaponShot? FindWeaponShot(Projectile projectile) =>
        projectile != null && projectileOwners.TryGetValue(projectile, out var shot) &&
        (shot.Identity < 0 || shot.Identity == projectile.identity) ? shot : null;

    internal static bool IsVirtualSlotClaimed(int slot)
    {
        if (Main.netMode != NetmodeID.Server || slot < 0 || slot >= Netplay.Clients.Length) return false;
        RemoteClient? client = Netplay.Clients[slot];
        if (client == null) return false;
        if (client.State != 0 || client.IsActive) return true;
        try { return client.Socket?.IsConnected() == true; }
        catch { return false; }
    }

    public override void Load()
    {
        NativeYoyo.Load();
        HookPersistent(true);
        IL_Player.ItemCheck_Inner += ItemStart;
        IL_Player.ItemCheck_OwnerOnlyCode += MeleeOwner;
        IL_Player.ItemCheck_Shoot += ProjectileStart;
        On_Player.ItemCheck_Shoot += CheckShotResources;
        IL_Player.ItemCheck_ApplyUseStyle_Inner += ServerSwingPose;
        IL_Player.UpdateMeleeHitCooldowns += MeleeCooldown;
        IL_Projectile.Damage += ServerProjectileDamage;
        IL_Projectile.Kill += ServerProjectileKillSecondary;
        On_Projectile.NewProjectile_IEntitySource_float_float_float_float_int_int_float_int_float_float_float += TrackWeaponShot;
        On_Player.ItemCheck_PlayInstruments += PlayInstruments;
        IL_Player.Hurt_HurtInfo_bool += LethalHurt;
        IL_Player.Hurt_PlayerDeathReason_int_int_refHurtInfo_bool_bool_int_bool_float_float_float += ServerActorDodges;
        IL_Player.BrainOfConfusionDodge += ServerActorDodgeOwner;
        IL_Player.NinjaDodge += ServerActorDodgeOwner;
        IL_Player.DashMovement += ServerDashCollision;
        On_Player.UpdateDead += UpdateDead;
        On_Player.DropTombstone += DropTombstone;
    }

    public override void Unload()
    {
        NativeYoyo.Unload();
        HookPersistent(false);
        IL_Player.ItemCheck_Inner -= ItemStart;
        IL_Player.ItemCheck_OwnerOnlyCode -= MeleeOwner;
        IL_Player.ItemCheck_Shoot -= ProjectileStart;
        On_Player.ItemCheck_Shoot -= CheckShotResources;
        IL_Player.ItemCheck_ApplyUseStyle_Inner -= ServerSwingPose;
        IL_Player.UpdateMeleeHitCooldowns -= MeleeCooldown;
        IL_Projectile.Damage -= ServerProjectileDamage;
        IL_Projectile.Kill -= ServerProjectileKillSecondary;
        On_Projectile.NewProjectile_IEntitySource_float_float_float_float_int_int_float_int_float_float_float -= TrackWeaponShot;
        projectileOwners.Clear();
        On_Player.ItemCheck_PlayInstruments -= PlayInstruments;
        IL_Player.Hurt_HurtInfo_bool -= LethalHurt;
        IL_Player.Hurt_PlayerDeathReason_int_int_refHurtInfo_bool_bool_int_bool_float_float_float -= ServerActorDodges;
        IL_Player.BrainOfConfusionDodge -= ServerActorDodgeOwner;
        IL_Player.NinjaDodge -= ServerActorDodgeOwner;
        IL_Player.DashMovement -= ServerDashCollision;
        On_Player.UpdateDead -= UpdateDead;
        On_Player.DropTombstone -= DropTombstone;
    }

    // A client mirror and a slot claimed by a real connection must never simulate damage.
    internal static bool IsAuthoritativeActor(Player player) =>
        Main.netMode is NetmodeID.SinglePlayer or NetmodeID.Server &&
        player.active && player.whoAmI >= 0 && player.whoAmI < Main.maxPlayers &&
        ReferenceEquals(player, ModContent.GetInstance<DemoPlayerSystem>().Actor) &&
        ReferenceEquals(Main.player[player.whoAmI], player) &&
        (Main.netMode == NetmodeID.SinglePlayer || !IsVirtualSlotClaimed(player.whoAmI));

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

    private static DemoPlayerSystem Demo => ModContent.GetInstance<DemoPlayerSystem>();

    // Unified authoritative combat permission check shared across weapons, projectiles,
    // self-defense, and future summon/sentry/continuous damage extensions.
    internal static bool CanActorFight(Player player) =>
        !player.dead && IsAuthoritativeActor(player) && Demo.Role.AllowCombat;

    internal static bool CanUseContinuousDamage(Player player) => CanActorFight(player) &&
        (Main.netMode != NetmodeID.Server || Probe.ControllerValid && Tasks.AllowsContinuousDamage);

    private static bool AuthorizedAttack(Player player, Item item) =>
        CanActorFight(player) && Demo.OwnsWeaponUse(item) &&
        (!RequiresControl(item) || CanUseContinuousDamage(player));

    private static bool RequiresControl(Item item) => Main.netMode == NetmodeID.Server &&
        (item.channel || CombatWeapon.Form(item).Summon());

    // Cleans up active AI-owned combat projectiles, minions, sentries, and continuous damage sources
    // when transitioning to Logistics mode, while leaving non-combat pets, light pets, hooks, and tools untouched.
    internal static int ClearActiveCombatDamageSources(Player actor)
    {
        if (!IsAuthoritativeActor(actor)) return 0;
        int removed = RetirePersistent(actor);
        for (int i = 0; i < Main.maxProjectiles; i++)
        {
            Projectile projectile = Main.projectile[i];
            if (!projectile.active || projectile.owner != actor.whoAmI) continue;
            if (SurvivalEquipment.IsPetProjectile(projectile.type) ||
                Main.projPet[projectile.type] ||
                (projectile.type >= ProjectileID.None && projectile.type < ProjectileID.Sets.LightPet.Length && ProjectileID.Sets.LightPet[projectile.type]) ||
                projectile.aiStyle == ProjAIStyleID.Hook ||
                projectile.aiStyle == ProjAIStyleID.Bobber ||
                (projectile.type >= ProjectileID.None && projectile.type < ProjectileID.Sets.IsAGravestone.Length && ProjectileID.Sets.IsAGravestone[projectile.type]))
                continue;

            bool trackedShot = FindWeaponShot(projectile) is { } shot &&
                ReferenceEquals(shot.Owner, actor) && shot.Generation == Demo.ActorGeneration;
            bool combatDamageSource = trackedShot || projectile.minion || projectile.sentry ||
                (projectile.friendly && !projectile.hostile && projectile.damage > 0 &&
                 projectile.aiStyle is not (10 or 16 or 26 or 75 or 146) &&
                 !NativeMining.IsToolProjectile(projectile));
            if (!combatDamageSource) continue;

            projectileOwners.Remove(projectile);
            projectile.Kill();
            if (Main.netMode == NetmodeID.Server)
                NetMessage.SendData(MessageID.SyncProjectile, number: i);
            removed++;
        }
        return removed;
    }

    internal static bool UsingThrownWeapon(Player player) => player.selectedItem is >= 0 and < 50 &&
        player.HeldItem is { consumable: true, noMelee: true } item && item.useAmmo == AmmoID.None &&
        AuthorizedAttack(player, item) && item.shoot > ProjectileID.None;

    private static bool IsServerSwing(Player player) =>
        Main.netMode == NetmodeID.Server && CombatWeapon.UsesMeleeHitbox(player.HeldItem);

    internal static bool IsSupportedServerWeapon(Item item) => CombatWeapon.Form(item) != AttackForm.None;

    internal static bool IsAimed(Item item) => CombatWeapon.Form(item) is
        AttackForm.Thrust or AttackForm.Spear or AttackForm.Whip or AttackForm.Yoyo or AttackForm.Shot or
        AttackForm.ChannelShot or AttackForm.Minion or AttackForm.Sentry or AttackForm.Guided or AttackForm.Flail or AttackForm.Charge;

    internal static bool CanAttack(Player player, Item item) => CanAttack(player, item, out _);

    internal static bool CanAttack(Player player, Item item, out Item? ammo) =>
        CanAttack(player, item, out ammo, out _);

    internal static bool CanAttack(Player player, Item item, out Item? ammo, out int ammoDamage) =>
        CombatWeapon.ReadResources(player, item, out ammo, out _, out _, out ammoDamage) &&
        (!RequiresControl(item) || CanUseContinuousDamage(player));

    internal static bool IsWoodenBow(Item item) => item.type == ItemID.WoodenBow &&
        item.useAmmo == AmmoID.Arrow && item.shoot == ProjectileID.WoodenArrowFriendly &&
        item.useStyle == ItemUseStyleID.Shoot && item.noMelee;

    internal static bool HasWoodenArrow(Player player, Item bow) =>
        player.ChooseAmmo(bow) is { type: ItemID.WoodenArrow, consumable: true, stack: > 0 };

    // A tool can finish its last edit before the native swing animation runs out.
    internal static bool HasServerSwingPose(Player player, Item item) => Main.netMode == NetmodeID.Server &&
        (CombatWeapon.UsesMeleeHitbox(item) && (player.itemAnimation > 0 || Demo.OwnsWeaponUse(item)) ||
         NativeMining.SupportedAxe(item) || NativeMining.ActiveServerTool(player) ||
         NativeMining.FinishingPickPose(player, item) || NativePlayerInteractions.UsingCatch(player));

    private static void CheckShotResources(On_Player.orig_ItemCheck_Shoot orig, Player player, int slot, Item item, int damage)
    {
        if (IsAuthoritativeActor(player) && !NativeMining.ValidateToolShot(player, item) && !NativeFishing.ValidateCast(player, item))
        {
            // ItemCheck_PayMana already ran. Requiring a second cast worth of mana loses exact-cost shots.
            if (!AuthorizedAttack(player, item) || !Demo.RefreshWeaponUse(item) ||
                !CombatWeapon.TryResources(player, item, out Item? ammo, out _, out _, paid: true)) return;
            Demo.ObserveAmmoBeforeShot(player, ammo);
        }
        orig(player, slot, item, damage);
    }

    private static void PlayInstruments(On_Player.orig_ItemCheck_PlayInstruments orig, Player player, Item item)
    {
        // The server-side swing enters owner-only code, where instrument input expects a local client.
        if (Main.dedServ && (IsServerSwing(player) || NativeMining.ActiveServerTool(player) ||
            NativePlayerInteractions.UsingCatch(player) || NativeSurvival.UsingGrowth(player)) &&
            IsAuthoritativeActor(player)) return;
        orig(player, item);
    }

    private static bool AllowedByRule(Player player, OwnerRule rule) => rule switch
    {
        OwnerRule.Melee => CombatWeapon.UsesMeleeHitbox(player.HeldItem) && AuthorizedAttack(player, player.HeldItem) ||
            NativeMining.Active(player) || NativePlayerInteractions.UsingCatch(player) || NativeSurvival.UsingGrowth(player),
        OwnerRule.ServerSwing => HasServerSwingPose(player, player.HeldItem),
        // PickAmmo can already have consumed the last round at the owner gate.
        OwnerRule.Ranged => NativeMining.ToolAim(player, player.HeldItem).HasValue ||
            NativeFishing.UsingRod(player) ||
            AuthorizedAttack(player, player.HeldItem) && IsAimed(player.HeldItem),
        OwnerRule.Supported => AuthorizedAttack(player, player.HeldItem) || NativeMining.Active(player) ||
            NativePlayerInteractions.UsingCatch(player) || NativeFishing.UsingRod(player),
        _ => true
    };

    private static void ItemStart(ILContext il)
    {
        ExtendOwnerCheck(il, false, OwnerRule.Supported);
        SummonUse(il);
    }
    private static void MeleeOwner(ILContext il) => ExtendOwnerCheck(il, false, OwnerRule.Melee);
    // The first hit sets a per-NPC cooldown. Let the authoritative server swing run its native countdown.
    private static void MeleeCooldown(ILContext il) => ExtendOwnerCheck(il, false, OwnerRule.ServerSwing);
    private static void ProjectileStart(ILContext il)
    {
        ExtendOwnerCheck(il, false, OwnerRule.Ranged);
        var cursor = new ILCursor(il);
        bool foundWorld = false, foundX = false, foundY = false;
        while (cursor.TryGotoNext(MoveType.After, i => i.MatchCall<Main>("get_MouseWorld") ||
            i.MatchLdsfld<Main>(nameof(Main.mouseX)) || i.MatchLdsfld<Main>(nameof(Main.mouseY))))
        {
            bool world = cursor.Prev.MatchCall<Main>("get_MouseWorld");
            bool horizontal = cursor.Prev.MatchLdsfld<Main>(nameof(Main.mouseX));
            foundWorld |= world;
            foundX |= horizontal;
            foundY |= !world && !horizontal;
            cursor.Emit(OpCodes.Ldarg_0);
            if (world)
                cursor.EmitDelegate<Func<Vector2, Player, Vector2>>((value, player) => ProjectileAim(player) ?? value);
            else
                cursor.EmitDelegate<Func<int, Player, int>>((value, player) =>
                    ProjectileAim(player) is Vector2 aim ? (int)(horizontal ? aim.X - Main.screenPosition.X :
                        player.gravDir < 0 ? Main.screenPosition.Y + Main.screenHeight - aim.Y : aim.Y - Main.screenPosition.Y) : value);
        }
        if (!foundWorld || !foundX || !foundY)
            throw new InvalidOperationException($"TPA projectile aim missing in {il.Method.Name}; recheck the tML version.");
    }

    private static Vector2? ProjectileAim(Player player) =>
        NativeMining.ToolAim(player, player.HeldItem) ?? NativeFishing.CastAim(player, player.HeldItem) ??
        (AuthorizedAttack(player, player.HeldItem)
            ? Demo.AttackAim ?? player.MountedCenter + new Vector2(64f * player.direction, 0f)
            : null);

    private static int TrackWeaponShot(
        On_Projectile.orig_NewProjectile_IEntitySource_float_float_float_float_int_int_float_int_float_float_float orig,
        IEntitySource source, float x, float y, float speedX, float speedY, int type, int damage,
        float knockback, int owner, float ai0, float ai1, float ai2)
    {
        // Capture the parent before native creation can reuse its inactive slot.
        WeaponShot? shot = null;
        if (Main.netMode == NetmodeID.Server)
        {
            if (source is EntitySource_ItemUse { Entity: Player player } use && AuthorizedAttack(player, use.Item))
                shot = new WeaponShot(player, Demo.ActorGeneration, Demo.AttackSequence, use.Item.type, CombatWeapon.Form(use.Item),
                    Probe.ControllerToken, use.Item.buffType, Tasks.CurrentGoalId);
            else if (source is EntitySource_Parent { Entity: Projectile parent })
            {
                shot = FindWeaponShot(parent);
                if (shot != null && shot.Form.Summon() && (parent.minion || parent.sentry))
                    shot = shot with { Goal = Tasks.CurrentGoalId };
            }
        }
        int index = orig(source, x, y, speedX, speedY, type, damage, knockback, owner, ai0, ai1, ai2);
        if (index < 0 || index >= Main.maxProjectiles) return index;

        Projectile projectile = Main.projectile[index];
        NativeGrapple.ObserveSpawn(source, projectile);
        NativeMining.ObserveToolProjectile(source, projectile);
        NativeFishing.ObserveBobberSpawn(source, projectile);
        if (Main.netMode != NetmodeID.Server) return index;
        if (source is EntitySource_Buff { Entity: Player petOwner } && IsAuthoritativeActor(petOwner) &&
            projectile.owner == petOwner.whoAmI && SurvivalEquipment.PetBuffs.Any(buff =>
                SurvivalEquipment.MatchesPetProjectile(buff, projectile.type) && petOwner.HasBuff(buff)))
            NetMessage.SendData(MessageID.SyncProjectile, number: index);
        if (shot != null && IsCurrentShot(projectile, shot) &&
            (CombatWeapon.CombatProjectile(projectile.type) || !projectile.hostile &&
             (shot.Form.Summon() && (projectile.minion || projectile.sentry) ||
              shot.Form == AttackForm.Charge && projectile.type == ProjectileID.ChargedBlasterCannon ||
              shot.Form == AttackForm.ChannelShot && projectile.type is ProjectileID.VortexBeater or
                  ProjectileID.VortexBeaterRocket or ProjectileID.Phantasm or ProjectileID.PhantasmArrow)))
        {
            shot = shot with { Identity = projectile.identity };
            projectileOwners.AddOrUpdate(projectile, shot);
            if (shot.Form.Summon() && (projectile.minion || projectile.sentry))
                Demo.RecordSummon(projectile, shot);
            if (source is EntitySource_ItemUse_WithAmmo ammo && ammo.AmmoItemIdUsed > ItemID.None)
                Demo.RecordAmmoShot(projectile, shot.ItemType, ammo.AmmoItemIdUsed);
            // Vanilla only broadcasts creation for the local owner.
            NetMessage.SendData(MessageID.SyncProjectile, number: index);
        }
        return index;
    }

    internal static bool IsCurrentShot(Projectile projectile, WeaponShot shot) =>
        Main.netMode == NetmodeID.Server && !shot.Owner.dead && projectile.owner == shot.Owner.whoAmI &&
        shot.Generation == Demo.ActorGeneration && CanActorFight(shot.Owner) &&
        (!(shot.Form.Summon() || shot.Form.Controlled()) ||
         CanUseContinuousDamage(shot.Owner) && shot.Controller == Probe.ControllerToken);

    private static int ServerWeaponShotOwner(int local, Projectile projectile) =>
        FindWeaponShot(projectile) is { Owner.hostile: false } shot && IsCurrentShot(projectile, shot) ? projectile.owner : local;

    // Terraria 1.4.4.9 / tML 2026.10.3.1 Projectile.Kill guards CrystalBullet (89) shards (90)
    // and HolyArrow (91) falling stars (92) behind owner == Main.myPlayer. Unlock only these
    // verified non-tile-breaking combat branches for tracked authoritative AI shots.
    private static void ServerProjectileKillSecondary(ILContext il)
    {
        var cursor = new ILCursor(il);
        if (!cursor.TryGotoNext(MoveType.After,
            i => i.MatchLdfld<Projectile>(nameof(Projectile.type)),
            i => i.MatchLdcI4(ProjectileID.HolyArrow),
            i => i.MatchBeq(out _),
            i => i.MatchLdarg(0),
            i => i.MatchLdfld<Projectile>(nameof(Projectile.type)),
            i => i.MatchLdcI4(ProjectileID.HallowStar)) ||
            !cursor.TryGotoNext(MoveType.After,
            i => i.MatchLdfld<Projectile>(nameof(Projectile.owner)),
            i => i.MatchLdsfld<Main>(nameof(Main.myPlayer))))
            throw new InvalidOperationException($"TPA HolyArrow secondary spawn gate missing in {il.Method.Name}; recheck the tML version.");
        cursor.Emit(OpCodes.Ldarg_0);
        cursor.EmitDelegate<Func<int, Projectile, int>>(ServerWeaponShotOwner);

        if (!cursor.TryGotoNext(MoveType.After,
            i => i.MatchLdarg(0),
            i => i.MatchLdfld<Projectile>(nameof(Projectile.type)),
            i => i.MatchLdcI4(ProjectileID.CrystalBullet),
            i => i.MatchBneUn(out _),
            i => i.MatchLdarg(0),
            i => i.MatchLdfld<Projectile>(nameof(Projectile.owner)),
            i => i.MatchLdsfld<Main>(nameof(Main.myPlayer))))
            throw new InvalidOperationException($"TPA CrystalBullet shard spawn gate missing in {il.Method.Name}; recheck the tML version.");
        cursor.Emit(OpCodes.Ldarg_0);
        cursor.EmitDelegate<Func<int, Projectile, int>>(ServerWeaponShotOwner);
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
        cursor.EmitDelegate<Func<int, Projectile, int>>(ServerWeaponShotOwner);

        // Keep native hook vetoes and immunities. Only add a denial for unauthorized targets.
        int index = -1;
        cursor.GotoNext(MoveType.After, i => i.MatchLdsfld<Main>(nameof(Main.npc)), i => i.MatchLdloc(out index),
            i => i.OpCode == OpCodes.Ldelem_Ref, i => i.MatchCall(typeof(CombinedHooks), "CanHitNPCWithProj"));
        cursor.Emit(OpCodes.Ldarg_0);
        cursor.Emit(OpCodes.Ldloc, il.Body.Variables[index]);
        cursor.EmitDelegate<Func<bool?, Projectile, int, bool?>>((result, p, slot) =>
            FindWeaponShot(p) is { } source && !Tasks.AllowsProjectile(Main.npc[slot], source, p) ? false : result);

        // Terraria 1.4.4.9 / tML 2026.10.3.1 skips hostile projectile -> player collision on dedicated servers
        // (Main.netMode == 2) because human clients resolve hostile projectile hits locally for Main.myPlayer.
        // Enable the exact vanilla hostile-projectile damage + StatusPlayer path solely for our live
        // authoritative server AI so boss/event projectiles deal authentic damage and debuffs.
        if (!cursor.TryGotoNext(MoveType.After,
            i => i.MatchLdsfld<Main>(nameof(Main.netMode)),
            i => i.MatchLdcI4(NetmodeID.Server),
            i => i.MatchBeq(out _),
            i => i.MatchLdarg(0),
            i => i.MatchLdfld<Projectile>(nameof(Projectile.hostile)),
            i => i.MatchBrfalse(out _),
            i => i.MatchLdsfld<Main>(nameof(Main.myPlayer))))
            throw new InvalidOperationException($"TPA hostile projectile server gate missing in {il.Method.Name}; recheck the tML version.");
        // Patch the Main.myPlayer check at the gate entry first (cursor is right after ldsfld Main.myPlayer).
        cursor.EmitDelegate<Func<int, int>>(HostileProjectileTargetSlot);
        // Walk back to the Main.netMode load in the same guard and bypass only when an authoritative server AI is alive.
        cursor.TryGotoPrev(MoveType.After, i => i.MatchLdsfld<Main>(nameof(Main.netMode)));
        cursor.EmitDelegate<Func<int, int>>(netMode =>
            netMode == NetmodeID.Server && ActiveServerActorSlot() >= 0 ? NetmodeID.SinglePlayer : netMode);
        // Patch the second Main.myPlayer load that stores the target player index (loc.3) for collision, Hurt & StatusPlayer.
        if (!cursor.TryGotoNext(MoveType.After, i => i.MatchCall(typeof(Projectile), "get_ModProjectile")) ||
            !cursor.TryGotoNext(MoveType.After, i => i.MatchLdsfld<Main>(nameof(Main.myPlayer))))
            throw new InvalidOperationException($"TPA hostile projectile target slot load missing in {il.Method.Name}; recheck the tML version.");
        cursor.EmitDelegate<Func<int, int>>(HostileProjectileTargetSlot);
    }

    private static int ActiveServerActorSlot() =>
        Main.netMode == NetmodeID.Server && Demo.Actor is { active: true, dead: false } actor &&
        IsAuthoritativeActor(actor) ? actor.whoAmI : -1;

    private static int HostileProjectileTargetSlot(int local) =>
        ActiveServerActorSlot() is int slot and >= 0 ? slot : local;

    private static void LethalHurt(ILContext il) => ExtendOwnerCheck(il, true, OwnerRule.Any);

    // Enable native dodge checks (FreeDodge, BlackBelt/MasterNinjaGear, BrainOfConfusion,
    // Hallowed ShadowDodge, ConsumableDodge) for our server-side authoritative AI.
    private static void ServerActorDodges(ILContext il)
    {
        var cursor = new ILCursor(il);
        if (!cursor.TryGotoNext(MoveType.After, i => i.MatchLdfld<Player.HurtInfo>(nameof(Player.HurtInfo.Dodgeable))))
            throw new InvalidOperationException($"TPA Hurt dodge block missing in {il.Method.Name}; recheck the tML version.");
        int patched = 0;
        while (patched < 5 && cursor.TryGotoNext(MoveType.After, i => i.MatchLdsfld<Main>(nameof(Main.myPlayer))))
        {
            cursor.Emit(OpCodes.Ldarg_0);
            cursor.EmitDelegate<Func<int, Player, int>>((owner, player) =>
                IsAuthoritativeActor(player) ? player.whoAmI : owner);
            patched++;
        }
        if (patched != 5)
            throw new InvalidOperationException($"TPA Hurt dodge owner checks changed ({patched}/5) in {il.Method.Name}; recheck the tML version.");
    }

    private static void ServerActorDodgeOwner(ILContext il) => ExtendOwnerCheck(il, false, OwnerRule.Any);

    // Allow Shield of Cthulhu (dash == 2) and Solar Flare (dash == 3) dash collision damage
    // on the authoritative server AI, strictly gated by CanActorFight and !HoldFire.
    private static void ServerDashCollision(ILContext il)
    {
        var cursor = new ILCursor(il);
        int patched = 0;
        while (cursor.TryGotoNext(MoveType.After, i => i.MatchLdsfld<Main>(nameof(Main.myPlayer))))
        {
            cursor.Emit(OpCodes.Ldarg_0);
            cursor.EmitDelegate<Func<int, Player, int>>((owner, player) =>
                CanActorFight(player) && !Tasks.HoldFire ? player.whoAmI : owner);
            patched++;
        }
        if (patched < 4)
            throw new InvalidOperationException($"TPA DashMovement owner checks changed ({patched}) in {il.Method.Name}; recheck the tML version.");
    }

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
