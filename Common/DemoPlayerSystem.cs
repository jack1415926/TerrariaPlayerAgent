using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ModLoader;

namespace TerrariaPlayerAgent.Common;

public sealed class DemoPlayerSystem : ModSystem
{
    internal Player? Actor { get; private set; }
    internal CompanionRoleConfig Role { get; private set; } = CompanionRoleConfig.Default;
    internal CompanionRoleMode RoleMode => Role.Mode;
    internal bool CanParticipateInCombat => Actor != null && Role.AllowCombat;
    internal bool CountsForMultiplayerDifficulty => Actor != null && Role.CountInDifficultyScaling;
    internal long StopRevision { get; private set; }
    private Player? previousSlot;
    private int moveDirection;
    private int moveTicks;
    private int jumpTicks;
    private bool groundJumpInput;
    private int dashDirection;
    private int dashTicks;
    private (int Horizontal, int Vertical, bool Jump, Vector2? Hook, bool GroundPress, int Dash, Point? MinecartTrack, bool DismountCart, ulong Tick)? routedInput;
    private (Projectile Projectile, int Identity, int Owner, int Generation, Player ActorRef)? routeHook;
    internal bool HasRouteHook => routeHook is { } shot && IsRouteHook(shot.Projectile);
    internal bool IsHookAttachedAt(Point anchor) => routeHook is { } shot && IsRouteHook(shot.Projectile) &&
        shot.Projectile.ai[0] == 2 && shot.Projectile.Center.ToTileCoordinates() == anchor;
    internal Vector2? RouteHookAim => routedInput?.Hook;
    private int autoJumpCount;
    private int dropTicks, stalledTicks, recoveryJumps;
    private bool allowRecoveryJump;
    private float progressX;
    private int progressDirection;
    private (Vector2 Start, int Direction, ulong Tick, bool LeftGround)? obstacleJump;
    private string blockedReason = "";
    internal string MovementBlockedReason => blockedReason;
    private readonly GroundNavigation navigation = new();
    private NativeMotion? jumpSample;
    internal long InputSequence { get; private set; }
    private bool measureRouteSearch;
    private int routeSearches;
    private long peakRouteSearch;
    private RouteSample? lastRoute;
    private readonly record struct RouteSample(string Status, string? Motion, Vector2 Goal, Vector2 Feet,
        string? Reason, ulong Tick, long Sequence, string? Plan);
    private int updatesThisTick;
    private int lastUpdates;
    private long totalUpdates;
    private int attackTicks;
    private int attackDirection;
    private Item? attackItem;
    private int? ammoBeforeShot;
    private Func<bool>? attackReady;
    private Item? pressedWeapon;
    internal bool OwnsWeaponUse(Item item) => Actor is { } actor && ReferenceEquals(pressedWeapon, item) &&
        (actor.controlUseItem || actor.itemAnimation > 0);
    internal bool RefreshWeaponUse(Item item) => OwnsWeaponUse(item) && attackReady?.Invoke() != false;
    internal Vector2? AttackAim { get; private set; }
    internal void RefreshAttackAim(Vector2 aim, int? direction = null)
    {
        AttackAim = aim;
        if (direction is int dir && dir != 0) attackDirection = dir;
    }
    internal int AttackSequence { get; private set; }
    private int movementProbeTicks;
    private float movementProbeStartX;
    private readonly List<object> combatEvents = new();
    private readonly List<NPC> testEnemies = new();
    private int hitCount, hurtCount, deathCount, respawnCount;
    internal int ActorGeneration { get; private set; }

    public override void Load()
    {
        On_Player.JumpMovement += CaptureJumpMovement;
        NativeGrapple.Load();
        measureRouteSearch = Environment.GetEnvironmentVariable("TPA_MP_TIMING") == "1";
    }
    public override void Unload()
    {
        On_Player.JumpMovement -= CaptureJumpMovement;
        NativeGrapple.Unload();
    }

    private void CaptureJumpMovement(On_Player.orig_JumpMovement original, Player player)
    {
        if (!player.dead && NativeCombat.IsAuthoritativeActor(player))
        {
            jumpSample = new(Main.GameUpdateCount, ActorGeneration, Player.jumpHeight, Player.jumpSpeed,
                player.gravity, player.maxFallSpeed, player.gravDir, player.wet, player.mount.Active ? player.mount.Type : -1,
                player.slowFall, Math.Max(player.maxRunSpeed, player.accRunSpeed), player.runAcceleration, player.runSlowdown);
            // Player.Update can change the actor's state after route input was prepared.
            if (groundJumpInput && player.controlJump && player.releaseJump &&
                (LocalTerrain.UnsupportedGroundMovement(player) != null || !LocalTerrain.Grounded(player)))
            {
                jumpTicks = 0;
                player.controlJump = false;
            }
        }
        original(player);
    }

    internal NativeMotion? CurrentMotion(Player player) =>
        ReferenceEquals(player, Actor) && !player.dead && jumpSample is { } sample && sample.Generation == ActorGeneration &&
        Main.GameUpdateCount - sample.Tick <= 1 && sample.GravityDirection == player.gravDir && sample.Wet == player.wet &&
        sample.MountType == (player.mount.Active ? player.mount.Type : -1) &&
        sample.SlowFall == player.slowFall && NativeCombat.IsAuthoritativeActor(player) ? sample : null;

    internal void RecordRoute(string status, string? motion, Vector2 goal, Vector2 feet, string? reason = null, string? plan = null) =>
        lastRoute = new(status, motion, goal, feet, reason, Main.GameUpdateCount, InputSequence, plan);

    internal long BeginRouteSearch()
    {
        routeSearches++;
        return measureRouteSearch ? Stopwatch.GetTimestamp() : 0;
    }

    internal void EndRouteSearch(long started)
    {
        if (measureRouteSearch) peakRouteSearch = Math.Max(peakRouteSearch, Stopwatch.GetTimestamp() - started);
    }

    internal string Spawn(Player owner, bool createProfile = false, CompanionAppearance? customAppearance = null,
        CompanionRoleConfig? customRole = null)
    {
        if (Actor != null)
            return Main.netMode == NetmodeID.Server
                ? "[TPA] AI 队友已存在，可使用 /tpamp status 查看状态或点击「收起」。"
                : "Demo already exists. Use /tpa status or /tpa remove.";

        int slot = -1;
        if (Main.netMode == NetmodeID.Server)
        {
            for (int i = Main.maxPlayers - 1; i >= 0; i--)
                if (!Main.player[i].active && !NativeCombat.IsVirtualSlotClaimed(i))
                { slot = i; break; }
        }
        else slot = Array.FindIndex(Main.player, 0, Main.maxPlayers,
            p => !p.active && !ReferenceEquals(p, owner));
        if (slot < 0)
            return Main.netMode == NetmodeID.Server ? "[TPA] 当前没有空闲玩家槽位。" : "No free player slot.";

        Vector2? spawn = FindSpawn(owner);
        if (spawn == null)
            return Main.netMode == NetmodeID.Server ? "[TPA] 附近缺少开阔落脚点，请移到空地再试。" : "No clear space nearby. Move to open ground and try again.";

        var actor = new Player
        {
            whoAmI = slot,
            position = spawn.Value,
            active = true,
            statLife = 100,
            statLifeMax = 100,
            statMana = 20,
            direction = owner.direction,
            releaseJump = true
        };
        CompanionAppearanceNative.ApplyTo(actor, customAppearance ?? CompanionAppearance.Default);
        actor.fallStart = actor.fallStart2 = (int)(actor.position.Y / 16);
        CompanionRoleConfig resolvedRole = customRole is { } requested && requested.TryValidate(out var validRole, out _)
            ? validRole : CompanionRoleConfig.Default;
        if (Main.netMode == NetmodeID.Server)
        {
            var profile = ModContent.GetInstance<MultiplayerProfile>();
            if (profile.Prepare(owner, actor, createProfile) is { } failure)
                return failure;
            if (!createProfile)
                resolvedRole = profile.RestoredRole;
            Mod.Logger.Info($"[TPA] starting inventory: {StartingInventory.Describe(actor)}");
        }
        previousSlot = Main.player[slot];
        Actor = actor;
        Role = resolvedRole;
        navigation.Clear();
        ModContent.GetInstance<NativeMining>().Reset();
        ModContent.GetInstance<NativeDash>()?.Reset();
        Main.player[slot] = actor;
        ActorGeneration++;
        totalUpdates = 0;
        lastUpdates = 0;
        autoJumpCount = 0;
        combatEvents.Clear();
        hitCount = hurtCount = deathCount = respawnCount = 0;
        Mod.Logger.Info($"[TPA] Spawn slot={slot}, name={actor.name}, role={Role.ModeKey}, allowCombat={Role.AllowCombat}, " +
            $"difficultyScaling={Role.CountInDifficultyScaling}, human={owner.whoAmI}, position={actor.position}");
        return Main.netMode == NetmodeID.Server
            ? $"[TPA] 已生成队友「{actor.name}」（{Role.DisplayName}，槽位 {slot}）。可用控制面板或 /tpamp status 查看状态。"
            : $"Spawned {actor.name} ({Role.DisplayName}) in player slot {slot}. Use /tpa status.";
    }

    internal bool ApplyAppearance(CompanionAppearance appearance)
    {
        if (Actor is not { } actor || !NativeCombat.IsAuthoritativeActor(actor)) return false;
        CompanionAppearanceNative.ApplyTo(actor, appearance);
        Mod.Logger.Info($"[TPA] Appearance updated slot={actor.whoAmI}, name={actor.name}, skinVariant={actor.skinVariant}, hair={actor.hair}");
        return true;
    }

    internal bool ApplyRole(CompanionRoleConfig role)
    {
        if (Actor is not { } actor || !NativeCombat.IsAuthoritativeActor(actor)) return false;
        if (!role.TryValidate(out CompanionRoleConfig validated, out _)) return false;
        Role = validated;
        Mod.Logger.Info($"[TPA] Role updated slot={actor.whoAmI}, name={actor.name}, role={Role.ModeKey}, " +
            $"allowCombat={Role.AllowCombat}, difficultyScaling={Role.CountInDifficultyScaling}");
        return true;
    }

    private static Vector2? FindSpawn(Player owner)
    {
        foreach (int side in new[] { owner.direction, -owner.direction })
        {
            for (int rise = 0; rise <= 5; rise++)
            {
                Vector2 position = owner.Bottom + new Vector2(80 * side - 10, -42 - rise * 16);
                if (position.X >= 16 && position.Y >= 16 &&
                    position.X + 20 < (Main.maxTilesX - 1) * 16 &&
                    position.Y + 42 < (Main.maxTilesY - 1) * 16 &&
                    !Collision.SolidCollision(position, 20, 42))
                    return position;
            }
        }
        return null;
    }

    internal void Move(int direction, int ticks)
    {
        Stop();
        moveDirection = direction;
        moveTicks = ticks;
        allowRecoveryJump = true;
        progressX = Actor?.position.X ?? 0;
        progressDirection = direction;
        if (Main.netMode == NetmodeID.Server && Actor != null)
        {
            movementProbeTicks = ticks + 30;
            movementProbeStartX = Actor.position.X;
            Mod.Logger.Info($"[TPA-Move] start direction={direction}, ticks={ticks}, x={Actor.position.X}, active={Actor.active}");
        }
    }

    internal bool SetRange(int tiles)
    {
        if (Actor == null || Actor.dead || tiles < 0 || tiles > 100) return false;
        RequestStop();
        navigation.SetRange(Actor, tiles);
        return true;
    }

    internal bool NavigationActive => navigation.Active;
    internal bool NavigationTracksMotion => navigation.MovingTarget;
    internal bool AttackInputActive => attackTicks > 0;
    internal bool MovementInputActive => moveTicks > 0 || jumpTicks > 0 || dropTicks > 0 || dashTicks > 0 || routedInput.HasValue;
    internal bool NavigationFailed => navigation.Failed;

    internal bool ExtendMoveTo(float x, int ticks, float targetVelocity = 0)
    {
        if (Actor == null || !navigation.Active || navigation.Validate(Actor, x) != null) return false;
        navigation.Extend(x, targetVelocity);
        moveTicks = Math.Max(moveTicks, ticks);
        return true;
    }

    internal bool MoveTo(float? x, int ticks, out string message, float tolerance = GroundNavigation.Tolerance,
        float targetVelocity = 0, bool recoverObstacles = true) =>
        MoveToInternal(x, ticks, out message, tolerance, targetVelocity, recoverObstacles, keepCombat: false);

    internal bool MoveToKeepingCombat(float? x, int ticks, out string message, float tolerance = GroundNavigation.Tolerance,
        float targetVelocity = 0, bool recoverObstacles = true) =>
        MoveToInternal(x, ticks, out message, tolerance, targetVelocity, recoverObstacles, keepCombat: true);

    private bool MoveToInternal(float? x, int ticks, out string message, float tolerance,
        float targetVelocity, bool recoverObstacles, bool keepCombat)
    {
        message = "No living AI, or home requires an activity range first.";
        if (Actor == null || Actor.dead || (!x.HasValue && !navigation.Bounded)) return false;
        float goal = x ?? navigation.HomeX;
        string? invalid = navigation.Validate(Actor, goal);
        if (invalid != null) { message = invalid; return false; }
        if (keepCombat) StopMovement();
        else Stop();
        navigation.Start(Actor, goal, tolerance, targetVelocity);
        moveTicks = ticks;
        allowRecoveryJump = recoverObstacles;
        progressX = Actor.position.X;
        message = $"Moving toward world pixel X={goal:F2}, tolerance={tolerance}, at most {ticks / 60.0:F2} simulation seconds.";
        return true;
    }

    internal void Jump()
    {
        attackTicks = dropTicks = 0;
        blockedReason = "";
        stalledTicks = recoveryJumps = 0;
        obstacleJump = null;
        jumpTicks = 12;
        groundJumpInput = false;
    }

    internal bool TryGroundJump(int ticks)
    {
        if (Actor is not { } actor || jumpTicks > 0 || LocalTerrain.UnsupportedGroundMovement(actor) != null ||
            !LocalTerrain.Grounded(actor) || !actor.releaseJump)
            return false;
        if (CurrentMotion(actor) is { } sample)
        {
            if (sample.HoldTicks <= 0 || !float.IsFinite(sample.JumpSpeed) || sample.JumpSpeed <= 0) return false;
            ticks = Math.Min(ticks, sample.MaximumPress);
        }
        jumpTicks = ticks;
        groundJumpInput = true;
        return true;
    }

    internal void Drop(int ticks)
    {
        Stop();
        dropTicks = ticks;
    }

    internal void DropKeepingCombat(int ticks)
    {
        StopMovement();
        dropTicks = ticks;
    }

    internal void ReleaseDrop() => dropTicks = 0;

    // PostUpdateEverything issues controls once per task update. PreUpdatePlayers
    // consumes held directions/jump until the next decision, never past it.
    internal bool CanTargetRouteX(Player actor, float feetX) =>
        navigation.Validate(actor, feetX - actor.width / 2f) == null;

    internal void SetRouteInput(int horizontal = 0, int vertical = 0, bool jump = false, Vector2? hook = null,
        bool groundPress = false, int dash = 0, Point? minecartTrack = null, bool dismountCart = false) =>
        routedInput = (horizontal, vertical, jump, hook, groundPress, dash, minecartTrack, dismountCart, Main.GameUpdateCount);

    internal bool TryStartDash(int direction, int maxTicks = 8)
    {
        if (direction == 0 || Actor is not { dead: false } actor || !NativeDash.CanStartNow(actor))
            return false;
        if (navigation.AtOutwardBoundary(actor, direction, targetMove: false))
            return false;
        StopMovement();
        dashDirection = Math.Sign(direction);
        dashTicks = Math.Clamp(maxTicks, 3, 20);
        return true;
    }

    internal void RecordRouteHook(Projectile projectile)
    {
        if (Actor is { } actor && projectile.owner == actor.whoAmI)
            routeHook = (projectile, projectile.identity, projectile.owner, ActorGeneration, actor);
    }

    internal bool IsRouteHook(Projectile projectile) => routeHook is { } shot &&
        ReferenceEquals(shot.Projectile, projectile) &&
        projectile.whoAmI >= 0 && projectile.whoAmI < Main.maxProjectiles &&
        ReferenceEquals(Main.projectile[projectile.whoAmI], projectile) &&
        projectile.active && shot.Identity == projectile.identity &&
        shot.Owner == projectile.owner && shot.Generation == ActorGeneration &&
        ReferenceEquals(Actor, shot.ActorRef);

    internal void ReleaseRouteHook()
    {
        if (routeHook is not { } shot) return;
        bool owned = IsRouteHook(shot.Projectile);
        routeHook = null;
        if (Actor is { } actor && ReferenceEquals(actor, shot.ActorRef) &&
            actor.whoAmI == shot.Owner && NativeCombat.IsAuthoritativeActor(actor))
            actor.RemoveAllGrapplingHooks();
        else if (owned && !NativeCombat.IsVirtualSlotClaimed(shot.Owner))
        {
            int identity = shot.Projectile.identity;
            shot.Projectile.Kill();
            if (Main.netMode == NetmodeID.Server)
                NetMessage.SendData(MessageID.KillProjectile, number: identity, number2: shot.Owner);
        }
    }

    // Only the verified retract-on-release weapon may be cancelled this way.
    // Mining owns its own drill channel.
    private void ReleaseWeaponChannel()
    {
        if (Actor is not { } actor || pressedWeapon is not { } weapon) return;
        if (weapon.type == ItemID.BookStaff && actor.altFunctionUse == 1) actor.altFunctionUse = 0;
        if (weapon.channel && NativeCombat.IsSupportedServerWeapon(weapon)) actor.channel = false;
    }

    internal void Stop()
    {
        InputSequence++;
        ClearMovementIntent();
        ModContent.GetInstance<NativeMining>().Cancel();
        attackTicks = 0;
        attackReady = null;
        AttackAim = null;
        if (Actor != null) NativeCombat.CancelControlled(Actor);
        ReleaseWeaponChannel();
        attackItem = pressedWeapon = null;
        ammoBeforeShot = null;
        if (Actor != null)
            ClearInput(Actor);
    }

    internal void StopMovement()
    {
        InputSequence++;
        ClearMovementIntent();
        if (Actor is not { } actor) return;
        actor.controlLeft = actor.controlRight = actor.controlUp = actor.controlDown = false;
        actor.controlJump = actor.controlHook = false;
    }

    private void ClearMovementIntent()
    {
        ReleaseRouteHook();
        routedInput = null;
        navigation.Cancel(Actor?.position.X);
        moveTicks = jumpTicks = moveDirection = dropTicks = dashTicks = dashDirection = stalledTicks = recoveryJumps = 0;
        groundJumpInput = false;
        obstacleJump = null;
        progressDirection = 0;
        blockedReason = "";
    }

    internal void RequestStop()
    {
        StopRevision++;
        Stop();
    }

    internal void StopCombatOnly()
    {
        bool hadWeaponPress = attackTicks > 0 || pressedWeapon != null;
        AttackSequence++;
        attackTicks = 0;
        attackReady = null;
        AttackAim = null;
        if (Actor != null) NativeCombat.CancelControlled(Actor);
        ReleaseWeaponChannel();
        attackItem = pressedWeapon = null;
        ammoBeforeShot = null;
        if (hadWeaponPress && Actor is { } actor && NativeCombat.IsSupportedServerWeapon(actor.HeldItem))
            actor.controlUseItem = false;
    }

    internal void Attack(int direction, int ticks, Vector2? aim = null, Func<bool>? ready = null)
    {
        if (!Role.AllowCombat) return;
        Stop();
        QueueAttack(direction, ticks, aim, ready);
    }

    internal void AttackWhileMoving(int direction, int ticks, Vector2? aim, Func<bool> ready)
    {
        if (!Role.AllowCombat) return;
        QueueAttack(direction, ticks, aim, ready);
    }

    // Extends a continuous auto-reuse weapon hold without bumping AttackSequence or clearing movement.
    internal bool ContinueAttack(int direction, int ticks, Vector2? aim, Func<bool> ready)
    {
        if (!Role.AllowCombat || Actor is not { dead: false } actor ||
            !ReferenceEquals(actor.HeldItem, attackItem) || actor.HeldItem.IsAir ||
            actor.HeldItem.channel || CombatWeapon.Form(actor.HeldItem).Summon()) return false;
        attackDirection = direction;
        attackTicks = Math.Max(attackTicks, ticks);
        AttackAim = aim;
        attackReady = ready;
        return true;
    }

    private void QueueAttack(int direction, int ticks, Vector2? aim, Func<bool>? ready)
    {
        if (!Role.AllowCombat) return;
        AttackSequence++;
        attackDirection = direction;
        attackItem = Actor?.HeldItem;
        var form = attackItem == null ? AttackForm.None : CombatWeapon.Form(attackItem);
        attackTicks = form.Summon() || form.Controlled() ? Math.Min(ticks, CombatWeapon.PressTicks(form)) : ticks;
        pressedWeapon = null;
        AttackAim = aim;
        attackReady = ready;
    }

    internal string Equip(string weapon)
    {
        if (Actor == null || Actor.dead) return "No living demo. Spawn one or wait for automatic respawn.";
        int type = weapon switch { "wood" => ItemID.WoodenSword, "iron" => ItemID.IronBroadsword,
            "pick" => ItemID.CopperPickaxe, _ => 0 };
        if (type == 0) return "Equipment must be wood, iron or pick.";
        Stop();
        int slot = weapon == "pick" ? 1 : 0;
        Actor.inventory[slot].SetDefaults(type);
        Actor.selectedItem = slot;
        Actor.releaseUseItem = true;
        return $"Equipped vanilla {Actor.HeldItem.Name} (item={type}, damage={Actor.HeldItem.damage}).";
    }

    // Track the actual new instance, even when an older copy of its type is equipped.
    private readonly Dictionary<int, (Item Item, int Prefix)> craftedWeapons = new();

    private (Item Item, int Type, int Prefix, int Generation, string? Controller, ulong Until)? recentCraftedGear;

    internal void TrackCraft(Item item) => TrackCraft(item, freshlyMade: false);

    internal void TrackCraft(Item item, bool freshlyMade)
    {
        if (freshlyMade && item is { maxStack: 1, stack: 1 } && SurvivalEquipment.Equippable(item))
            recentCraftedGear = (item, item.type, item.prefix, ActorGeneration,
                ModContent.GetInstance<MultiplayerProbe>().ControllerToken, Main.GameUpdateCount + 3600);
        if (NativeCombat.IsSupportedServerWeapon(item))
            craftedWeapons[item.type] = (item, item.prefix);
    }

    internal Item? RecentCraftedGear(Player actor, string controller) =>
        ReferenceEquals(Actor, actor) && recentCraftedGear is { } craft && craft.Generation == ActorGeneration &&
        craft.Controller == controller && Main.GameUpdateCount < craft.Until &&
        craft.Item.type == craft.Type && craft.Item.prefix == craft.Prefix && craft.Item.stack == 1 &&
        WorldChest.Available(craft.Item) && Array.IndexOf(actor.inventory, craft.Item, 0, WorldChest.InventorySlots) >= 0
            ? craft.Item : null;

    internal int CraftedSlot(Player actor, int type)
    {
        if (!craftedWeapons.TryGetValue(type, out var craft)) return -1;
        int slot = Array.IndexOf(actor.inventory, craft.Item, 0, 50);
        if (slot >= 0 && craft.Item.type == type && craft.Item.prefix == craft.Prefix && !craft.Item.IsAir)
            return slot;
        craftedWeapons.Remove(type);
        return -1;
    }

    internal bool SelectItem(int slot)
    {
        if (Actor == null || Actor.dead || slot < 0 || slot >= 50 || Actor.inventory[slot].IsAir) return false;
        Stop();
        Actor.selectedItem = slot;
        Actor.releaseUseItem = true;
        return true;
    }

    internal string SpawnEnemy(string kind)
    {
        if (Actor == null || Actor.dead) return "No living demo. Spawn one or wait for automatic respawn.";
        int type = kind switch { "slime" => NPCID.BlueSlime, "zombie" => NPCID.Zombie, "eye" => NPCID.DemonEye, _ => -1 };
        if (type < 0) return "Enemy must be slime, zombie or eye.";
        Vector2 bottom = Actor.Bottom + new Vector2(Actor.direction * 28, 0);
        int slot = NPC.NewNPC(Actor.GetSource_Misc("TPA combat test"), (int)bottom.X, (int)bottom.Y, type);
        if (slot >= Main.maxNPCs) return "No free NPC slot.";
        NPC npc = Main.npc[slot];
        testEnemies.Add(npc);
        Mod.Logger.Info($"[TPA] Test enemy slot={slot}, type={npc.type}, life={npc.life}, damage={npc.damage}");
        return $"Spawned vanilla {kind}, NPC slot={slot}, life={npc.life}, damage={npc.damage}.";
    }

    internal void ClearEnemies()
    {
        foreach (NPC npc in testEnemies)
            if (ReferenceEquals(Main.npc[npc.whoAmI], npc)) npc.active = false;
        testEnemies.Clear();
    }

    private void RecordCombat(object entry)
    {
#if TPA_LIVE
        LiveTest.Combat(entry);
#endif
        if (combatEvents.Count == 64) combatEvents.RemoveAt(0);
        combatEvents.Add(entry);
        Mod.Logger.Info($"[TPA] Combat {System.Text.Json.JsonSerializer.Serialize(entry)}");
    }

    internal void RecordHit(Item item, NPC npc, int damage)
    {
        hitCount++;
        var hit = new { kind = "item-hit", tick = Main.GameUpdateCount, attacker = Actor!.whoAmI,
            item = item.type, item.prefix, slot = Actor.selectedItem,
            crafted = ReferenceEquals(item, Actor.HeldItem) && CraftedSlot(Actor, item.type) == Actor.selectedItem, npc = npc.whoAmI, npcType = npc.type, damage, targetLifeAfter = npc.life,
            attackSequence = AttackSequence };
        RecordCombat(hit);
        if (OwnsWeaponUse(item))
            ModContent.GetInstance<MultiplayerTasks>().ObserveAttackHit(npc, AttackSequence, item.type, damage, hit);
    }

    internal void RecordSummon(Projectile projectile, NativeCombat.WeaponShot shot)
    {
        ModContent.GetInstance<MultiplayerTasks>().ObserveSummon(shot);
        RecordCombat(new { kind = "summon-spawn", tick = Main.GameUpdateCount, item = shot.ItemType,
            attackSequence = shot.AttackSequence, projectile = projectile.type, projectile.minionSlots, projectile.sentry });
    }

    internal void RecordProjectileHit(Projectile projectile, NPC npc, int damage)
    {
        if (Actor == null || NativeCombat.FindWeaponShot(projectile) is not { } shot ||
            !ReferenceEquals(shot.Owner, Actor) || shot.Generation != ActorGeneration) return;
        hitCount++;
        // The projectile may outlive the weapon that spawned it; do not claim the current held item is the source.
        var hit = new { kind = "projectile-hit", tick = Main.GameUpdateCount, attacker = Actor.whoAmI,
            projectileOwner = projectile.owner, projectile = projectile.type,
            attackSequence = shot.AttackSequence, item = shot.ItemType,
            heldItemAtHit = Actor.HeldItem.type, npc = npc.whoAmI, npcType = npc.type,
            damage, targetLifeAfter = npc.life };
        RecordCombat(hit);
        if (shot.Form.Summon())
        {
            ModContent.GetInstance<MultiplayerTasks>().ObserveSummonHit(npc, shot.ItemType, damage);
            return;
        }
        ModContent.GetInstance<MultiplayerTasks>().ObserveAttackHit(npc, shot.AttackSequence, shot.ItemType, damage, hit);
    }

    internal void RecordAttackStart(int direction, int ticks, string source = "command")
    {
        if (Actor == null) return;
        RecordCombat(new { kind = "attack-input", tick = Main.GameUpdateCount, attacker = Actor.whoAmI,
            item = Actor.HeldItem.type, Actor.HeldItem.prefix, slot = Actor.selectedItem, source,
            crafted = CraftedSlot(Actor, Actor.HeldItem.type) == Actor.selectedItem, direction, ticks, attackSequence = AttackSequence });
    }

    internal void ObserveAmmoBeforeShot(Player player, Item? ammo) =>
        ammoBeforeShot = ammo == null ? null : MultiplayerPickup.Count(player, ammo.type);

    internal void RecordAmmoShot(Projectile projectile, int weapon, int ammo)
    {
        if (Actor == null) return;
        RecordCombat(new { kind = Actor.HeldItem.useAmmo == AmmoID.Arrow ? "bow-shot" : "ammo-shot", tick = Main.GameUpdateCount, attackSequence = AttackSequence,
            item = weapon, ammo, projectile = projectile.type,
            projectileOwner = projectile.owner, ammoBefore = ammoBeforeShot,
            ammoAfter = MultiplayerPickup.Count(Actor, ammo) });
    }

    internal void RecordHurt(Player.HurtInfo info)
    {
        hurtCount++;
        int source = info.DamageSource.SourceNPCIndex;
        RecordCombat(new { kind = "hurt", tick = Main.GameUpdateCount, victim = Actor!.whoAmI,
            npc = source, npcType = source >= 0 ? Main.npc[source].type : -1,
            damage = info.Damage, lifeBefore = Actor.statLife });
    }

    internal void RecordDeath(PlayerDeathReason reason)
    {
        deathCount++;
        if (Actor != null) NativeFishing.ClearActorBobbers(Actor, ActorGeneration);
        Stop();
        RecordCombat(new { kind = "death", tick = Main.GameUpdateCount, victim = Actor!.whoAmI,
            npc = reason.SourceNPCIndex, life = Actor.statLife, dead = Actor.dead,
            respawnTimer = Actor.respawnTimer });
    }

    internal void RecordRespawn()
    {
        respawnCount++;
        Stop();
        RecordCombat(new { kind = "respawn", tick = Main.GameUpdateCount, slot = Actor!.whoAmI,
            life = Actor.statLife, dead = Actor.dead, item = Actor.HeldItem.type,
            x = Actor.position.X, y = Actor.position.Y,
            worldSpawnX = Main.spawnTileX, worldSpawnY = Main.spawnTileY });
    }

    // A respawn is a new instance lifetime for the same slot, so the generation must advance.
    internal void RecordActorRespawn()
    {
        if (Actor == null || !Actor.active) return;
        NativeCombat.RetirePersistent(Actor);
        ActorGeneration++;
        RecordRespawn();
    }

    private static void ClearInput(Player player)
    {
        player.controlLeft = player.controlRight = player.controlUp = player.controlDown = player.controlHook = false;
        player.controlJump = player.controlUseItem = player.controlUseTile = false;
        player.controlThrow = player.controlHook = player.controlMount = false;
        player.controlInv = player.controlQuickHeal = player.controlQuickMana = false;
    }

    internal void Remove()
    {
        RequestStop();
        ClearEnemies();
        craftedWeapons.Clear();
        recentCraftedGear = null;
        if (Actor == null)
            return;
        int slot = Actor.whoAmI;
        NativeCombat.RetirePersistent(Actor);
        NativeFishing.ClearActorBobbers(Actor, ActorGeneration);
        if (NativeCombat.IsAuthoritativeActor(Actor) && Main.netMode == NetmodeID.Server)
            foreach (Projectile projectile in Main.ActiveProjectiles)
                if (projectile.owner == slot && SurvivalEquipment.IsPetProjectile(projectile.type))
                {
                    int identity = projectile.identity;
                    projectile.Kill();
                    NetMessage.SendData(MessageID.KillProjectile, number: identity, number2: slot);
                }
        ActorGeneration++;
        // A connecting real client takes priority over the experimental virtual slot.
        bool claimed = Main.netMode == NetmodeID.Server && NativeCombat.IsVirtualSlotClaimed(slot);
        if (!claimed)
        {
            Actor.active = false;
            if (ReferenceEquals(Main.player[slot], Actor) && previousSlot != null)
                Main.player[slot] = previousSlot;
        }
        Mod.Logger.Info($"[TPA] Removed slot={slot}, updates={totalUpdates}");
        Actor = null;
        Role = CompanionRoleConfig.Default;
        jumpSample = null;
        lastRoute = null;
        routeSearches = 0;
        peakRouteSearch = 0;
        movementProbeTicks = 0;
        previousSlot = null;
        navigation.Clear();
        ModContent.GetInstance<NativeDash>()?.Reset();
    }

    public override void PreUpdatePlayers()
    {
        if (Actor == null)
            return;
        // Actor is only created by single-player or server Spawn; a client has no authoritative actor.
        if (!ReferenceEquals(Main.player[Actor.whoAmI], Actor))
        {
            if (Main.netMode == NetmodeID.Server)
            {
                ModContent.GetInstance<MultiplayerTasks>().CancelGoal("角色槽位已改变");
                ModContent.GetInstance<MultiplayerProfile>().Capture(Actor);
            }
            Remove();
            return;
        }
        updatesThisTick = 0;
        if (Main.netMode == NetmodeID.Server && !NativeCombat.CanUseContinuousDamage(Actor))
        {
            if (attackItem != null) StopCombatOnly();
            NativeCombat.RetirePersistent(Actor);
        }
        ClearInput(Actor);
        if (Actor.dead || !Actor.active)
        {
            if (moveTicks > 0 && Main.netMode == NetmodeID.Server)
                Mod.Logger.Warn($"[TPA-Move] cancelled remaining={moveTicks}, active={Actor.active}, dead={Actor.dead}");
            Stop();
            return;
        }
        if (Main.netMode == NetmodeID.Server &&
            ModContent.GetInstance<MultiplayerTasks>().PrepareSurvivalInput(Actor))
        {
            routedInput = null;
            return;
        }
        if (navigation.Active)
        {
            if (LocalTerrain.UnsupportedGroundMovement(Actor) is { } unsupported)
            {
                navigation.Finish("unsupported", unsupported, Actor.position.X);
                blockedReason = unsupported;
            }
            else if (moveTicks == 0)
            {
                navigation.Finish("timeout", "target_move_time_limit", Actor.position.X);
                blockedReason = "target_move_time_limit";
            }
            else moveDirection = navigation.Direction(Actor);
            if (!navigation.Active) moveTicks = jumpTicks = 0;
        }
        if (moveTicks > 0 && navigation.AtOutwardBoundary(Actor, moveDirection, navigation.Active))
        {
            if (navigation.Active) navigation.Finish("blocked", "activity_boundary", Actor.position.X);
            blockedReason = "activity_boundary";
            moveTicks = jumpTicks = 0;
        }
        ObserveObstacleJump(Actor);
        if (groundJumpInput && jumpTicks > 0 && !Actor.releaseJump && (Actor.jump == 0 || Actor.velocity.Y >= 0))
            jumpTicks = 0;
        Actor.controlLeft = moveTicks > 0 && moveDirection < 0;
        Actor.controlRight = moveTicks > 0 && moveDirection > 0;
        NativePlayerInteractions.UpdateAutomaticDoors(Actor);
        if (moveTicks > 0 && moveDirection != 0) AdjustMovement(Actor);
        if (moveTicks == 0) Actor.controlLeft = Actor.controlRight = false;
        Actor.controlJump = jumpTicks > 0;
        Actor.controlDown = dropTicks > 0;
        if (dashTicks > 0)
        {
            if (!NativeDash.HasDash(Actor) || Actor.mount.Active || Actor.pulley || Actor.grapCount > 0 ||
                navigation.AtOutwardBoundary(Actor, dashDirection, targetMove: false))
            {
                dashTicks = dashDirection = 0;
            }
            else if (Actor.dashDelay < 0)
            {
                // Native dash has launched; let native DashMovement complete deceleration.
                dashTicks = dashDirection = 0;
            }
            else if (Actor.dashDelay > 0)
            {
                dashTicks = dashDirection = 0;
            }
            else
            {
                NativeDash.ApplyDoubleTapInput(Actor, dashDirection);
            }
        }
        if (routedInput is { } input && Main.GameUpdateCount - input.Tick < MultiplayerAgentBridge.TaskInterval &&
            NativeCombat.IsAuthoritativeActor(Actor))
        {
            bool insideRange = !navigation.AtOutwardBoundary(Actor, input.Horizontal, targetMove: false);
            Actor.controlLeft = insideRange && input.Horizontal < 0;
            Actor.controlRight = insideRange && input.Horizontal > 0;
            Actor.controlUp = input.Vertical < 0;
            Actor.controlDown = input.Vertical > 0;
            Actor.controlJump = input.Jump;
            groundJumpInput = input.GroundPress;
            if (input.Dash != 0 && NativeDash.CanStartNow(Actor) &&
                !navigation.AtOutwardBoundary(Actor, input.Dash, targetMove: false))
                NativeDash.ApplyDoubleTapInput(Actor, input.Dash);
            if (input.DismountCart && NativeMinecart.IsRidingCart(Actor))
                NativeMinecart.DismountCleanly(Actor);
            if (input.MinecartTrack is { } track && !NativeMinecart.IsRidingCart(Actor) && !HasRouteHook && !Actor.dead)
                NativeMinecart.TryTriggerNativeBoard(Actor, track, input.Horizontal);
            if (input.Hook.HasValue && !HasRouteHook && NativeGrapple.Range(Actor) > 0 && !Actor.dead)
            {
                Actor.controlHook = true;
                Actor.QuickGrapple();
            }
            // Hook, cart and dash triggers are single decisions. StopMovement,
            // replacement and survival all revoke the held input immediately.
            routedInput = Main.GameUpdateCount - input.Tick + 1 < MultiplayerAgentBridge.TaskInterval &&
                (input.Horizontal != 0 || input.Vertical != 0 || input.Jump)
                ? (input.Horizontal, input.Vertical, input.Jump, null, input.GroundPress, 0, null, false, input.Tick)
                : null;
        }
        else routedInput = null;
        ModContent.GetInstance<NativeMining>().PrepareInput(Actor);
        if (Main.netMode == NetmodeID.Server)
        {
            var tasks = ModContent.GetInstance<MultiplayerTasks>();
            tasks.PrepareCapture(Actor);
            tasks.PrepareFishing(Actor);
            tasks.PrepareSummon(Actor);
        }
        if (attackTicks > 0 && (!Role.AllowCombat || !ReferenceEquals(Actor.HeldItem, attackItem) || attackReady?.Invoke() == false ||
            (!ReferenceEquals(pressedWeapon, Actor.HeldItem) && !NativeCombat.CanAttack(Actor, Actor.HeldItem))))
        {
            RecordCombat(new { kind = "attack-aborted", attackSequence = AttackSequence, item = attackItem?.type,
                tick = Main.GameUpdateCount, reason = Role.AllowCombat ? "attack_conditions_changed" : "role_forbids_combat" });
            NativeCombat.CancelControlled(Actor);
            attackTicks = 0;
        }
        if (attackTicks > 0 && pressedWeapon is { channel: true } held &&
            NativeCombat.ShouldRelease(Actor, held, AttackAim)) attackTicks = 0;
        if (attackTicks > 0)
        {
            Actor.direction = attackDirection;
            pressedWeapon = Actor.HeldItem;
            Actor.controlUseItem = true;
            // A new press between swings preserves vanilla non-auto-reuse swords.
            if (Actor.itemAnimation == 0)
            {
                Actor.releaseUseItem = true;
                // Native BookStaff right-click branch, without sending a world-interaction input.
                if (Actor.HeldItem.type == ItemID.BookStaff && AttackAim is Vector2 target &&
                    Math.Abs(target.X - Actor.Center.X) >= 96 && Math.Abs(target.Y - Actor.Center.Y) < 64 &&
                    Actor.statMana >= Actor.GetManaCost(Actor.HeldItem) * 2)
                    Actor.altFunctionUse = 1;
            }
            attackTicks--;
        }
        else if (pressedWeapon is { channel: true })
        {
            ReleaseWeaponChannel();
            pressedWeapon = null;
        }
        if (moveTicks > 0) moveTicks--;
        if (jumpTicks > 0) jumpTicks--;
        if (dropTicks > 0) dropTicks--;
        if (dashTicks > 0) dashTicks--;
        // The engine updates and draws this occupied slot. Do not call Player.Update again.
    }

    private void AdjustMovement(Player player)
    {
        if (progressDirection != moveDirection)
        {
            progressDirection = moveDirection;
            progressX = player.position.X;
            stalledTicks = recoveryJumps = 0;
        }
        if (obstacleJump.HasValue) return;
        bool grounded = LocalTerrain.Grounded(player);
        if (!grounded || jumpTicks > 0 || player.velocity.X * moveDirection < -0.15f)
        {
            progressX = player.position.X;
            stalledTicks = 0;
            return;
        }
        float advance = (player.position.X - progressX) * moveDirection;
        progressX = player.position.X;
        // Native acceleration starts below a pixel per tick. Count only consecutive
        // frames without forward progress so StepUp can run at the obstacle first.
        stalledTicks = advance > 0.01f ? 0 : stalledTicks + 1;
        // Give native StepUp time to walk onto short ledges before trying to jump.
        if (allowRecoveryJump && recoveryJumps < 2 && stalledTicks >= 6 &&
            LocalTerrain.RecoveryPress(player, moveDirection, CurrentMotion(player)) is > 0 and var press &&
            TryGroundJump(press))
        {
            recoveryJumps++;
            autoJumpCount++;
            stalledTicks = 0;
            obstacleJump = (player.position, moveDirection, Main.GameUpdateCount, false);
            Mod.Logger.Info($"[TPA-Move] recovery started tick={Main.GameUpdateCount}, attempt={recoveryJumps}, position={player.position}, direction={moveDirection}");
            return;
        }
        if (stalledTicks < 45) return;
        blockedReason = !LocalTerrain.HeadClear(player) ? "blocked_with_low_ceiling" :
            recoveryJumps >= 2 ? "no_progress_after_jump_attempts" :
            allowRecoveryJump ? "no_reachable_jump_clearance" : "route_walk_stalled";
        if (navigation.Active) navigation.Finish("blocked", blockedReason, player.position.X);
        moveTicks = jumpTicks = 0;
        Mod.Logger.Info($"[TPA] MovementBlocked tick={Main.GameUpdateCount}, reason={blockedReason}, position={player.position}");
    }

    private void ObserveObstacleJump(Player player)
    {
        if (obstacleJump is not { } attempt) return;
        bool grounded = LocalTerrain.Grounded(player);
        if (!grounded)
        {
            obstacleJump = (attempt.Start, attempt.Direction, attempt.Tick, true);
            return;
        }
        if (!attempt.LeftGround && Main.GameUpdateCount - attempt.Tick < 20) return;
        float gain = (player.position.X - attempt.Start.X) * attempt.Direction;
        if (attempt.LeftGround && gain >= 12) recoveryJumps = 0;
        obstacleJump = null;
        Mod.Logger.Info($"[TPA-Move] recovery finished tick={Main.GameUpdateCount}, leftGround={attempt.LeftGround}, " +
            $"gain={gain:F1}px, takeoff={attempt.Start}, landing={player.position}");
    }

    internal void RecordUpdate(Player player)
    {
        if (ReferenceEquals(player, Actor))
        {
            updatesThisTick++;
            totalUpdates++;
        }
    }

    public override void PostUpdatePlayers()
    {
        lastUpdates = updatesThisTick;
        if (Main.netMode != NetmodeID.Server || Actor == null || movementProbeTicks <= 0) return;
        movementProbeTicks--;
        if (movementProbeTicks % 10 == 0)
            Mod.Logger.Info($"[TPA-Move] sample tick={Main.GameUpdateCount}, remaining={moveTicks}, " +
                $"active={Actor.active}, updates={updatesThisTick}, left={Actor.controlLeft}, right={Actor.controlRight}, " +
                $"position={Actor.position}, velocity={Actor.velocity}, frozen={Actor.frozen}, " +
                $"stoned={Actor.stoned}, webbed={Actor.webbed}, " +
                $"acceleration={Actor.runAcceleration}, maxSpeed={Actor.maxRunSpeed}, blocked={blockedReason}");
        if (movementProbeTicks == 0)
            Mod.Logger.Info($"[TPA-Move] end deltaX={Actor.position.X - movementProbeStartX}");
    }

    internal object? Snapshot() => Actor == null ? null : new
    {
        slot = Actor.whoAmI,
        name = Actor.name,
        roleMode = Role.ModeKey,
        roleLabel = Role.DisplayName,
        allowCombat = Role.AllowCombat,
        countInDifficultyScaling = Role.CountInDifficultyScaling,
        active = Actor.active,
        generation = ActorGeneration,
        x = Actor.position.X, y = Actor.position.Y,
        velocityX = Actor.velocity.X, velocityY = Actor.velocity.Y,
        life = Actor.statLife, dead = Actor.dead, respawnTimer = Actor.respawnTimer,
        moveTicks, jumpTicks, attackTicks, attackSequence = AttackSequence, dropTicks, autoJumpCount, recoveryJumps, blockedReason,
        navigation = navigation.Snapshot(Actor),
        route = ObserveRoute(),
        terrain = LocalTerrain.Observe(Actor),
        movement = ObserveMovement(Actor),
        mining = ModContent.GetInstance<NativeMining>().Snapshot(),
        mineCandidates = NativeMining.Candidates(Actor),
        mineTicks = ModContent.GetInstance<NativeMining>().Ticks,
        selectedSlot = Actor.selectedItem,
        nearbyHostiles = Main.npc.Where(n => n.active && !n.friendly && n.life > 0 && n.damage > 0 &&
                Vector2.DistanceSquared(n.Center, Actor.Center) <= 480 * 480)
            .OrderBy(n => Vector2.DistanceSquared(n.Center, Actor.Center)).Take(8)
            .Select(n => new { slot = n.whoAmI, type = n.type, name = n.FullName,
                x = n.position.X, y = n.position.Y, width = n.width, height = n.height,
                dx = n.Center.X - Actor.Center.X, dy = n.Center.Y - Actor.Center.Y,
                distancePixels = Vector2.Distance(n.Center, Actor.Center),
                velocityX = n.velocity.X, velocityY = n.velocity.Y, life = n.life,
                contactDamage = n.damage, touching = n.Hitbox.Intersects(Actor.Hitbox) }).ToArray(),
        inventory = Actor.inventory.Take(50).Select((item, slot) => new { slot, item })
            .Where(entry => !entry.item.IsAir).Select(entry => new { entry.slot, type = entry.item.type,
                name = entry.item.Name, stack = entry.item.stack, prefix = entry.item.prefix,
                pick = entry.item.pick, shoot = entry.item.shoot }).ToArray(),
        direction = Actor.direction, item = Actor.HeldItem.type,
        itemAnimation = Actor.itemAnimation, usingItem = Actor.controlUseItem,
        hitCount, hurtCount, deathCount, respawnCount,
        combatEvents = combatEvents.ToArray(),
        enemies = testEnemies.Select(n => new { slot = n.whoAmI, type = n.type,
            active = ReferenceEquals(Main.npc[n.whoAmI], n) && n.active,
            life = n.life, x = n.position.X, y = n.position.Y }).ToArray(),
        left = Actor.controlLeft, right = Actor.controlRight, jumping = Actor.controlJump,
        updatesPerTick = lastUpdates, totalUpdates
    };

#if TPA_LIVE
    internal object? LiveRoute => ObserveRoute();
    internal int LiveSearches => routeSearches;
#endif
    private object? ObserveRoute()
    {
        if (lastRoute is not { } r) return null;
        bool replaced = r.Status is "moving" or "planning" && r.Sequence != InputSequence;
        return new
        {
            status = replaced ? "interrupted" : r.Status, motion = r.Motion,
            reason = replaced ? "input_replaced" : r.Reason, tick = r.Tick, plan = replaced ? null : r.Plan,
            goalX = r.Goal.X, goalY = r.Goal.Y, stepOrObservedX = r.Feet.X, stepOrObservedY = r.Feet.Y,
            searches = routeSearches, searchPeakMs = measureRouteSearch ? peakRouteSearch * 1000d / Stopwatch.Frequency : (double?)null
        };
    }

    private object ObserveMovement(Player actor)
    {
        var sample = CurrentMotion(actor);
        return new
        {
            tick = Main.GameUpdateCount, actor.gravDir, actor.width, actor.height, actor.maxRunSpeed, actor.accRunSpeed,
            actor.runAcceleration, actor.runSlowdown, actor.releaseJump, actor.jump, velocityX = actor.velocity.X, velocityY = actor.velocity.Y, actor.direction,
            actor.gravity, actor.maxFallSpeed, actor.noFallDmg, actor.extraFall, actor.slowFall,
            grounded = LocalTerrain.Grounded(actor), actor.pulley, actor.grapCount,
            extraJumpsAvailable = NativeMotion.AvailableExtraJumps(actor), actor.rocketTime, actor.wingTime,
            infiniteFlight = NativeMotion.HasInfiniteFlight(actor),
            mountActive = actor.mount.Active, mountType = actor.mount.Type, mountCart = actor.mount.Cart,
            mountCanFly = NativeMotion.CanFlyMount(actor), mountCanHover = NativeMotion.CanHoverMount(actor),
            mountFlyTime = actor.mount.Active ? actor.mount.FlyTime : 0, actor.onTrack,
            dash = ModContent.GetInstance<NativeDash>()?.Snapshot(actor, ActorGeneration),
            liquid = LocalTerrain.PlayerLiquid(actor), unsupported = LocalTerrain.UnsupportedGroundMovement(actor),
            jumpSampleTick = sample?.Tick, jumpHoldTicks = sample?.HoldTicks, jumpSpeed = sample?.JumpSpeed
        };
    }

    internal string Status(Player owner)
    {
        if (Actor == null)
            return Main.netMode == NetmodeID.Server
                ? "[TPA] 当前没有活跃的 AI 队友，请点击「新建」/「恢复」或输入 /tpamp spawn。"
                : "No demo. Use /tpa spawn.";
        if (Main.netMode == NetmodeID.Server)
        {
            string held = Actor.HeldItem.IsAir ? "空手" : Actor.HeldItem.AffixName();
            string lifeState = Actor.dead ? $"已死亡（重生倒计时 {Actor.respawnTimer} tick）" : $"生命 {Actor.statLife}/{Actor.statLifeMax2}";
            string scaling = Role.CountInDifficultyScaling ? "计入多人缩放" : "不计入多人缩放";
            return $"[TPA] 队友「{Actor.name}」· {Role.DisplayName}（{scaling}）· 槽位 {Actor.whoAmI} · {lifeState} · 手持 {held} · 位置 ({Actor.position.X:F0}, {Actor.position.Y:F0})。";
        }
        return $"AI name={Actor.name}, role={Role.DisplayName}({Role.ModeKey},combat={Role.AllowCombat},scaling={Role.CountInDifficultyScaling}), " +
            $"slot={Actor.whoAmI}, human={owner.whoAmI}, sameObject={ReferenceEquals(Actor, owner)}; " +
            $"pos=({Actor.position.X:F1},{Actor.position.Y:F1}), velocity=({Actor.velocity.X:F2},{Actor.velocity.Y:F2}); " +
            $"life={Actor.statLife}/{Actor.statLifeMax2}, dead={Actor.dead}, respawnTicks={Actor.respawnTimer}; " +
            $"moveTicks={moveTicks}, jumpTicks={jumpTicks}, autoJumps={autoJumpCount}, attackTicks={attackTicks}, item={Actor.HeldItem.type}; " +
            $"hits={hitCount}, hurts={hurtCount}, deaths={deathCount}, respawns={respawnCount}, updates/tick={lastUpdates}, total={totalUpdates}.";
    }

    public override void OnWorldUnload() => Remove();
    public override void ClearWorld() => Remove();
    public override void OnModUnload() => Remove();
}

public sealed class DemoUpdateProbe : ModPlayer
{
    public override void PreUpdate() => ModContent.GetInstance<DemoPlayerSystem>().RecordUpdate(Player);

    private DemoPlayerSystem System => ModContent.GetInstance<DemoPlayerSystem>();

    public override void PostUpdate()
    {
        // Player.Update's local-only interaction block skips this for extra slots.
        if (NativeCombat.IsAuthoritativeActor(Player) && Player.whoAmI != Main.myPlayer && !Player.dead)
            Player.Update_NPCCollision();
    }

    public override void OnHitNPCWithItem(Item item, NPC target, NPC.HitInfo hit, int damageDone)
    {
        if (NativeCombat.IsAuthoritativeActor(Player)) System.RecordHit(item, target, damageDone);
    }

    public override void OnHurt(Player.HurtInfo info)
    {
        if (NativeCombat.IsAuthoritativeActor(Player)) System.RecordHurt(info);
    }

    public override void Kill(double damage, int hitDirection, bool pvp, PlayerDeathReason damageSource)
    {
        if (NativeCombat.IsAuthoritativeActor(Player)) System.RecordDeath(damageSource);
    }
}
