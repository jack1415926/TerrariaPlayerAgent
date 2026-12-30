using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Microsoft.Xna.Framework;
using Mono.Cecil.Cil;
using MonoMod.Cil;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ModLoader;

namespace TerrariaPlayerAgent.Common;

// Native fishing owner/lifecycle adapter inspected against Terraria 1.4.4.9 / tModLoader 2026.10.3.1.
// Never mutates Main.myPlayer globally; every hook scopes owner checks strictly to the authoritative
// server AI actor and its currently authorized FishingOrder / tracked bobber instances.
public sealed class NativeFishing : ModSystem
{
    internal sealed class TrackedBobber(Player owner, int generation, string orderId, int castSequence, int identity)
    {
        internal Player Owner { get; } = owner;
        internal int Generation { get; } = generation;
        internal string OrderId { get; } = orderId;
        internal int CastSequence { get; } = castSequence;
        internal int Identity { get; } = identity;
        internal bool Settled { get; set; }
        internal bool Cancelled { get; set; }
        internal bool EnteredLiquid { get; set; }
        internal bool BitingObserved { get; set; }
        internal bool ReelAttempted { get; set; }
        internal bool LineSnapped { get; set; }
        internal bool EnemySpawned { get; set; }
    }

    private static readonly ConditionalWeakTable<Projectile, TrackedBobber> trackedBobbers = new();

    private static DemoPlayerSystem Demo => ModContent.GetInstance<DemoPlayerSystem>();
    private static MultiplayerTasks Tasks => ModContent.GetInstance<MultiplayerTasks>();

    public override void Load()
    {
        if (Main.dedServ) IL_Player.UpdateBiomes += ServerBiomeData;
        IL_Player.ItemCheck_CheckFishingBobbers += ReelBobbersOwner;
        On_Player.ItemCheck_CheckFishingBobber_PickAndConsumeBait += ObserveBaitConsumption;
        On_Player.ItemCheck_CheckFishingBobber_PullBobber += ObservePullBobber;
        IL_Projectile.AI_061_FishingBobber += BobberAiOwner;
        On_Projectile.FishingCheck += ObserveFishingCheck;
        IL_Projectile.Kill += BobberKillOwner;
        On_Projectile.AI_061_FishingBobber_GiveItemToPlayer += ObserveCatchDelivery;
        On_Projectile.SetDefaults += ForgetRecycledBobber;
    }

    public override void Unload()
    {
        if (Main.dedServ) IL_Player.UpdateBiomes -= ServerBiomeData;
        IL_Player.ItemCheck_CheckFishingBobbers -= ReelBobbersOwner;
        On_Player.ItemCheck_CheckFishingBobber_PickAndConsumeBait -= ObserveBaitConsumption;
        On_Player.ItemCheck_CheckFishingBobber_PullBobber -= ObservePullBobber;
        IL_Projectile.AI_061_FishingBobber -= BobberAiOwner;
        On_Projectile.FishingCheck -= ObserveFishingCheck;
        IL_Projectile.Kill -= BobberKillOwner;
        On_Projectile.AI_061_FishingBobber_GiveItemToPlayer -= ObserveCatchDelivery;
        On_Projectile.SetDefaults -= ForgetRecycledBobber;
        trackedBobbers.Clear();
    }

    private static void ForgetRecycledBobber(On_Projectile.orig_SetDefaults orig, Projectile projectile, int type)
    {
        // Prevent a recycled Projectile slot (e.g., reused by a human player's bobber) from retaining stale AI metadata.
        trackedBobbers.Remove(projectile);
        orig(projectile, type);
    }

    internal static TrackedBobber? FindBobber(Projectile projectile) =>
        projectile != null && trackedBobbers.TryGetValue(projectile, out var tracked) &&
        tracked.Identity == projectile.identity ? tracked : null;

    internal static bool IsServerActor(Player player) =>
        Main.netMode == NetmodeID.Server && !player.dead && NativeCombat.IsAuthoritativeActor(player);

    internal static bool UsingRod(Player player) =>
        IsServerActor(player) && Tasks.UsingFishing(player, player.HeldItem) != null;

    internal static bool ValidateCast(Player player, Item item) =>
        IsServerActor(player) && item.fishingPole > 0 && Tasks.UsingFishing(player, item) is { CastingAuthorized: true };

    internal static Vector2? CastAim(Player player, Item item) =>
        IsServerActor(player) && item.fishingPole > 0 && Tasks.UsingFishing(player, item) is { } order
            ? order.CurrentCastAim
            : null;

    internal static bool CanReelBobber(Player player) =>
        IsServerActor(player) && Tasks.UsingFishing(player, player.HeldItem) is { ReelingAuthorized: true };

    internal static void ObserveBobberSpawn(IEntitySource source, Projectile projectile)
    {
        if (Main.netMode != NetmodeID.Server || !projectile.bobber) return;
        Player? owner = source switch
        {
            EntitySource_ItemUse { Entity: Player p } => p,
            EntitySource_Parent { Entity: Player p } => p,
            _ => projectile.owner is >= 0 and < Main.maxPlayers ? Main.player[projectile.owner] : null
        };
        if (owner == null || !IsServerActor(owner) || projectile.owner != owner.whoAmI) return;
        if (Tasks.ActiveFishingOrder(owner) is not { } order) return;

        var tracked = new TrackedBobber(owner, Demo.ActorGeneration, order.OrderId, order.CastSequence, projectile.identity);
        trackedBobbers.AddOrUpdate(projectile, tracked);
        order.ObserveBobberSpawned(projectile, tracked);
        NetMessage.SendData(MessageID.SyncProjectile, number: projectile.whoAmI);
    }

    internal static bool CancelBobber(Projectile projectile, TrackedBobber? expected = null)
    {
        if (projectile == null) return false;
        TrackedBobber? tracked = FindBobber(projectile);
        if (tracked == null) return false;
        if (expected != null && !ReferenceEquals(tracked, expected)) return false;

        int slot = tracked.Owner.whoAmI;
        bool slotValid = slot >= 0 && slot < Main.maxPlayers &&
            ReferenceEquals(Main.player[slot], tracked.Owner) &&
            (Main.netMode != NetmodeID.Server || !NativeCombat.IsVirtualSlotClaimed(slot));
        bool sameProjectileSlot = projectile.whoAmI >= 0 && projectile.whoAmI < Main.maxProjectiles &&
            ReferenceEquals(Main.projectile[projectile.whoAmI], projectile);

        tracked.Cancelled = true;
        trackedBobbers.Remove(projectile);

        // Never touch a recycled slot, an entity whose owner slot was claimed by a real player,
        // or a projectile that no longer matches the tracked AI bobber's exact owner & identity.
        if (!slotValid || !sameProjectileSlot || !projectile.active || !projectile.bobber ||
            projectile.owner != slot || projectile.identity != tracked.Identity)
            return false;

        int identity = projectile.identity;
        // Zero out catch fields before Kill() so a cancelled/paused waiting bobber never grants a stale item.
        projectile.ai[1] = 0f;
        projectile.localAI[1] = 0f;
        projectile.Kill();
        if (Main.netMode == NetmodeID.Server)
            NetMessage.SendData(MessageID.KillProjectile, number: identity, number2: slot);
        return true;
    }

    // Safely kills only verified tracked bobbers belonging to the specified AI actor and generation.
    // Never kills untracked or human-owned bobbers even if a Player or Projectile slot was reused.
    internal static int ClearActorBobbers(Player actor, int? expectedGeneration = null)
    {
        if (actor == null) return 0;
        int slot = actor.whoAmI;
        if (slot < 0 || slot >= Main.maxPlayers || !ReferenceEquals(Main.player[slot], actor)) return 0;
        if (Main.netMode == NetmodeID.Server && NativeCombat.IsVirtualSlotClaimed(slot)) return 0;

        int cleared = 0;
        for (int i = 0; i < Main.maxProjectiles; i++)
        {
            Projectile p = Main.projectile[i];
            if (!p.active || !p.bobber || p.owner != slot) continue;
            if (FindBobber(p) is not { } tracked || !ReferenceEquals(tracked.Owner, actor)) continue;
            if (expectedGeneration.HasValue && tracked.Generation != expectedGeneration.Value) continue;
            if (CancelBobber(p, tracked)) cleared++;
        }
        return cleared;
    }

    private static bool IsActiveOrderBobber(Projectile projectile, out FishingOrder? order, out TrackedBobber? tracked)
    {
        order = null;
        tracked = FindBobber(projectile);
        if (tracked == null || tracked.Cancelled || tracked.Settled) return false;
        if (Main.netMode != NetmodeID.Server || projectile.owner != tracked.Owner.whoAmI) return false;
        if (!NativeCombat.IsAuthoritativeActor(tracked.Owner) || tracked.Owner.dead || tracked.Generation != Demo.ActorGeneration)
            return false;
        order = Tasks.ActiveFishingOrder(tracked.Owner);
        return order != null && order.OrderId == tracked.OrderId;
    }

    private static bool AllowsBobberHitboxRetract(Projectile projectile)
    {
        if (Main.netMode != NetmodeID.Server || !projectile.bobber) return false;
        if (projectile.owner is < 0 or >= Main.maxPlayers) return false;
        Player owner = Main.player[projectile.owner];
        if (!NativeCombat.IsAuthoritativeActor(owner)) return false;
        return FindBobber(projectile) != null;
    }

    private static bool AllowsBobberTick(Projectile projectile) =>
        IsActiveOrderBobber(projectile, out _, out _);

    private static bool AllowsCatchDelivery(Projectile projectile) =>
        IsActiveOrderBobber(projectile, out _, out var tracked) && tracked != null && !tracked.Settled;

    // IL Hook 1: Player.ItemCheck_CheckFishingBobbers (IL_0039: this.whoAmI == Main.myPlayer)
    private static void ReelBobbersOwner(ILContext il)
    {
        var cursor = new ILCursor(il);
        if (!cursor.TryGotoNext(MoveType.After, i => i.MatchLdsfld<Main>(nameof(Main.myPlayer))))
            throw new InvalidOperationException("TPA could not locate fishing bobber reel owner check in ItemCheck_CheckFishingBobbers.");
        cursor.Emit(OpCodes.Ldarg_0);
        cursor.EmitDelegate<Func<int, Player, int>>((local, player) =>
            CanReelBobber(player) ? player.whoAmI : local);
    }

    // IL Hook 2: Projectile.AI_061_FishingBobber
    // Four Main.myPlayer owner gates exist in Terraria 1.4.4.9 / tML 2026.10.3.1:
    //  1) Reeling hitbox intersection -> Kill() (IL_02ab)
    //  2) shimmerWet -> AddBuff(BuffID.Shimmer) (IL_03a3)
    //  3) TruffleWorm warning text (IL_069b)
    //  4) Bite progression & FishingCheck() (IL_06f5)
    private static void BobberAiOwner(ILContext il)
    {
        var cursor = new ILCursor(il);
        int patched = 0;
        while (cursor.TryGotoNext(MoveType.After, i => i.MatchLdsfld<Main>(nameof(Main.myPlayer))))
        {
            patched++;
            int gate = patched;
            cursor.Emit(OpCodes.Ldarg_0);
            if (gate == 1)
            {
                cursor.EmitDelegate<Func<int, Projectile, int>>((local, proj) =>
                    AllowsBobberHitboxRetract(proj) ? proj.owner : local);
            }
            else
            {
                cursor.EmitDelegate<Func<int, Projectile, int>>((local, proj) =>
                    AllowsBobberTick(proj) ? proj.owner : local);
            }
        }
        if (patched < 4)
            throw new InvalidOperationException($"TPA expected 4 fishing bobber owner checks in AI_061_FishingBobber, found {patched}.");
    }

    // IL Hook 3: Projectile.Kill -> AI_061_FishingBobber_GiveItemToPlayer owner gate (IL_4bf6)
    private static void BobberKillOwner(ILContext il)
    {
        var cursor = new ILCursor(il);
        if (!cursor.TryGotoNext(i => i.MatchCall<Projectile>("AI_061_FishingBobber_GiveItemToPlayer")) ||
            !cursor.TryGotoPrev(MoveType.After, i => i.MatchLdsfld<Main>(nameof(Main.myPlayer))))
            throw new InvalidOperationException("TPA could not locate bobber delivery owner check in Projectile.Kill.");
        cursor.Emit(OpCodes.Ldarg_0);
        cursor.EmitDelegate<Func<int, Projectile, int>>((local, proj) =>
            AllowsCatchDelivery(proj) ? proj.owner : local);
    }

    private static void ObserveFishingCheck(On_Projectile.orig_FishingCheck orig, Projectile projectile)
    {
        if (!IsActiveOrderBobber(projectile, out var order, out var tracked) || order == null || tracked == null)
        {
            orig(projectile);
            return;
        }
        Player owner = tracked.Owner;
        RefreshServerBiomes(owner);
        owner.displayedFishingInfo = "";
        orig(projectile);
        order.ObserveFishingCheckResult(projectile, owner.displayedFishingInfo);
    }

    // 2026.10.3.1: vanilla zones precede shimmer lighting. BiomeLoader.UpdateBiomes and
    // InZonePurity are interleaved with client filters/audio; the server has no Stardust filter.
    // Complete those two native data steps without touching lighting, visuals or achievements.
    private static void ServerBiomeData(ILContext il)
    {
        var cursor = new ILCursor(il);
        if (!cursor.TryGotoNext(MoveType.Before, i => i.MatchLdsfld<Main>("shimmerAlpha"),
                i => i.MatchStloc(out _), i => i.MatchLdarg(0), i => i.MatchCall<Player>("CanSeeShimmerEffects")))
            throw new InvalidOperationException("TPA could not locate the Player.UpdateBiomes lighting boundary.");
        var lighting = cursor.DefineLabel();
        cursor.Emit(OpCodes.Ldarg_0);
        cursor.EmitDelegate<Func<Player, bool>>(player =>
        {
            if (Main.netMode != NetmodeID.Server || !NativeCombat.IsAuthoritativeActor(player)) return false;
            LoaderManager.Get<BiomeLoader>().UpdateBiomes(player);
            player.ZonePurity = player.InZonePurity();
            return true;
        });
        cursor.Emit(OpCodes.Brfalse, lighting);
        cursor.Emit(OpCodes.Ret);
        cursor.MarkLabel(lighting);
    }

    // Scan and update against the same temporary metrics, including native scan callbacks.
    internal static void RefreshServerBiomes(Player actor)
    {
        if (Main.netMode != NetmodeID.Server || actor == null || !NativeCombat.IsAuthoritativeActor(actor)) return;
        if (Main.maxTilesX <= 20 || Main.maxTilesY <= 20) return;
        SceneMetrics? previous = Main.SceneMetrics;
        try
        {
            Main.SceneMetrics = new SceneMetrics();
            Main.SceneMetrics.ScanAndExportToMain(new SceneMetricsScanSettings
            {
                BiomeScanCenterPositionInWorld = actor.Center,
                ScanOreFinderData = false
            });
            actor.UpdateBiomes();
            // Dedicated-server Player.UpdateEquips gates SceneMetrics tile-aura buffs behind Main.myPlayer.
            // Mirror vanilla arena station auras from the freshly scanned local SceneMetrics around the AI.
            if (Main.SceneMetrics.HasCampfire) actor.AddBuff(BuffID.Campfire, 75, quiet: true);
            if (Main.SceneMetrics.HasHeartLantern) actor.AddBuff(BuffID.HeartLamp, 75, quiet: true);
            if (Main.SceneMetrics.HasCatBast) actor.AddBuff(BuffID.CatBast, 75, quiet: true);
            if (Main.SceneMetrics.HasSunflower) actor.AddBuff(BuffID.Sunflower, 75, quiet: true);
            if (Main.SceneMetrics.HasStarInBottle) actor.AddBuff(BuffID.StarInBottle, 75, quiet: true);
        }
        finally
        {
            Main.SceneMetrics = previous;
        }
    }

    private static void ObserveBaitConsumption(
        On_Player.orig_ItemCheck_CheckFishingBobber_PickAndConsumeBait orig,
        Player player, Projectile bobber, out bool pullTheBobber, out int baitTypeUsed)
    {
        if (!IsActiveOrderBobber(bobber, out var order, out var tracked) || order == null || tracked == null)
        {
            if (IsServerActor(player) && FindNativeBaitSlot(player) is int slot and >= 0 &&
                player.inventory[slot].type == ItemID.TruffleWorm)
            { pullTheBobber = false; baitTypeUsed = 0; return; }
            orig(player, bobber, out pullTheBobber, out baitTypeUsed);
            return;
        }

        // Snapshot exact bait slot before native PickAndConsumeBait runs (native scans 54..57 then 0..49).
        int baitSlot = FindNativeBaitSlot(player);
        int beforeType = baitSlot >= 0 ? player.inventory[baitSlot].type : 0;
        if ((beforeType == ItemID.TruffleWorm || order.Duke != null) &&
            (beforeType != ItemID.TruffleWorm || player != tracked.Owner || !order.BeginDukeReel(bobber)))
        { pullTheBobber = false; baitTypeUsed = 0; return; }
        int beforeStack = baitSlot >= 0 ? player.inventory[baitSlot].stack : 0;
        string beforeName = baitSlot >= 0 && !player.inventory[baitSlot].IsAir ? player.inventory[baitSlot].Name : "";

        orig(player, bobber, out pullTheBobber, out baitTypeUsed);

        int consumed = 0;
        if (baitSlot >= 0 && beforeType > 0)
        {
            Item after = player.inventory[baitSlot];
            int afterStack = after != null && !after.IsAir && after.type == beforeType ? after.stack : 0;
            consumed = Math.Max(0, beforeStack - afterStack);
        }
        tracked.ReelAttempted = true;
        order.ObserveBaitResult(bobber, pullTheBobber, baitTypeUsed > 0 ? baitTypeUsed : beforeType, beforeName, consumed);
    }

    private static void ObservePullBobber(
        On_Player.orig_ItemCheck_CheckFishingBobber_PullBobber orig,
        Player player, Projectile bobber, int baitTypeUsed)
    {
        if (!IsActiveOrderBobber(bobber, out var order, out var tracked) || order == null || tracked == null)
        {
            if (baitTypeUsed == ItemID.TruffleWorm && IsServerActor(player)) return;
            orig(player, bobber, baitTypeUsed);
            return;
        }

        if ((baitTypeUsed == ItemID.TruffleWorm || order.Duke != null) &&
            (baitTypeUsed != ItemID.TruffleWorm || player != tracked.Owner || !order.MayPullDuke(bobber))) return;
        bool expectsEnemy = baitTypeUsed == ItemID.TruffleWorm || bobber.localAI[1] < 0f;
        int expectedNpcType = baitTypeUsed == ItemID.TruffleWorm ? NPCID.DukeFishron :
            bobber.localAI[1] < 0f ? (int)(-bobber.localAI[1]) : 0;
        bool[] activeNpcBefore = expectsEnemy ? SnapshotActiveNpcs() : [];

        orig(player, bobber, baitTypeUsed);

        if (expectsEnemy)
        {
            tracked.EnemySpawned = true;
            string spawnedName = FindNewlySpawnedNpcName(activeNpcBefore, expectedNpcType);
            order.ObserveEnemyFished(bobber, expectedNpcType, spawnedName);
        }
        else if (bobber.ai[0] >= 2f && bobber.ai[1] <= 0f)
        {
            tracked.LineSnapped = true;
            order.ObserveLineSnap(bobber);
        }
        if (Main.netMode == NetmodeID.Server && bobber.whoAmI >= 0 && bobber.whoAmI < Main.maxProjectiles)
            NetMessage.SendData(MessageID.SyncProjectile, number: bobber.whoAmI);
    }

    private static void ObserveCatchDelivery(
        On_Projectile.orig_AI_061_FishingBobber_GiveItemToPlayer orig,
        Projectile projectile, Player thePlayer, int itemType)
    {
        if (Main.netMode != NetmodeID.Server || !NativeCombat.IsAuthoritativeActor(thePlayer))
        {
            orig(projectile, thePlayer, itemType);
            return;
        }

        // Strict single-settlement and ownership guard: cancelled, stale, or already-settled bobbers never award items.
        if (!IsActiveOrderBobber(projectile, out var order, out var tracked) || order == null || tracked == null)
            return;

        tracked.Settled = true;
        var invBefore = SnapshotInventoryByType(thePlayer);
        var groundBefore = SnapshotGroundItems();

        orig(projectile, thePlayer, itemType);

        var invAfter = SnapshotInventoryByType(thePlayer);
        var groundAfter = SnapshotGroundItems();
        order.ObserveCatchSettled(projectile, itemType, invBefore, invAfter, groundBefore, groundAfter);
    }

    internal static int FindNativeBaitSlot(Player player)
    {
        for (int i = 54; i < 58; i++)
            if (player.inventory[i] is { stack: > 0, bait: > 0 } item && !item.IsAir)
                return i;
        for (int i = 0; i < 50; i++)
            if (player.inventory[i] is { stack: > 0, bait: > 0 } item && !item.IsAir)
                return i;
        return -1;
    }

    private static Dictionary<int, int> SnapshotInventoryByType(Player player)
    {
        var counts = new Dictionary<int, int>();
        for (int i = 0; i < 58; i++)
        {
            Item item = player.inventory[i];
            if (item == null || item.IsAir || item.stack <= 0 || item.type <= ItemID.None) continue;
            counts[item.type] = counts.TryGetValue(item.type, out int existing) ? existing + item.stack : item.stack;
        }
        return counts;
    }

    private static (Item? Ref, int Type, int Stack)[] SnapshotGroundItems()
    {
        var snap = new (Item? Ref, int Type, int Stack)[Main.maxItems];
        for (int i = 0; i < Main.maxItems; i++)
        {
            Item g = Main.item[i];
            snap[i] = g is { active: true, IsAir: false, stack: > 0 } ? (g, g.type, g.stack) : (null, 0, 0);
        }
        return snap;
    }

    private static bool[] SnapshotActiveNpcs()
    {
        var active = new bool[Main.maxNPCs];
        for (int i = 0; i < Main.maxNPCs; i++)
            active[i] = Main.npc[i]?.active == true;
        return active;
    }

    private static string FindNewlySpawnedNpcName(bool[] before, int expectedType)
    {
        for (int i = 0; i < Main.maxNPCs && i < before.Length; i++)
        {
            NPC npc = Main.npc[i];
            if (!before[i] && npc is { active: true })
                return string.IsNullOrWhiteSpace(npc.FullName) ? Lang.GetNPCNameValue(npc.type) : npc.FullName;
        }
        return expectedType > 0 ? Lang.GetNPCNameValue(expectedType) : "敌怪";
    }
}
