using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.Localization;

namespace TerrariaPlayerAgent.Common;

// Native fishing work order built on WorldWorkOrder, reusing TerrainRoute, 16DE SafetyPause,
// ChestOrder delivery, and authoritative server-side bobber/catch/bait attribution.
internal sealed class FishingOrder : WorldWorkOrder
{
    private enum Phase
    {
        MovingToSpot,
        ReadyToCast,
        WaitingForBobber,
        WaitingForBite,
        Reeling,
        WaitingForReturn,
        DeliveringToChest,
        ReturningToController,
        HandingToController
    }

    private const int MaxConsecutiveSpotFailures = 4;
    private const int MaxBobberLaunchTicks = 150;
    private const int MaxDryRestTicks = 45;
    private const int MaxBiteWaitTicks = 3600; // 60s without any bite in a single cast -> re-check spot
    private const int MaxReelReturnTicks = 240;
    private const int MaxNoBiteRecasts = 3;

    private readonly string orderId;
    private readonly FishingRequest request;
    private readonly int targetItemType;
    private readonly string? targetItemName;
    private readonly Point initialAnchor;
    private readonly Rectangle? boundedArea;
    private readonly WorldChest? depositChest;
    private readonly int controllerSlot;
    private readonly Player? controllerPlayer;
    private readonly FishingProgress progress = new();
    private readonly TerrainRoute route = new();
    private readonly HashSet<Point> failedSpots = new();
    private readonly List<(Projectile Projectile, NativeFishing.TrackedBobber Tracked)> activeBobbers = new();
    private readonly Dictionary<int, int> deliverableCounts = new();

    private Phase phase = Phase.MovingToSpot;
    private FishingSpot.Candidate[]? candidates;
    private int candidateIndex;
    private FishingSpot.Candidate? currentSpot;
    private ulong phaseStartedTick;
    private ulong approachDeadline;
    private Item? activeRod;
    private long inputSequence;
    private bool castPending;
    private bool reelPending;
    private int dryRestTicks;
    private int dryBiteWaitTicks;
    private int consecutiveCastFailures;
    private int consecutiveNoBiteCasts;
    private bool sawNotEnoughWater;
    private bool multipleBobbersSeen;
    private bool castOverflowed;
    private int castSequence;
    private string? pendingEndReason;
    private string pendingEndCode = "completed";
    private string pendingEndStatus = "succeeded";

    // Post-fishing delivery state (reusing ChestOrder & MultiplayerInventory)
    private Queue<(int Type, int Count)>? depositQueue;
    private ChestOrder? activeChestOrder;
    private readonly List<string> deliveryNotes = new();
    private int totalDeposited;
    private int totalHanded;

    internal FishingOrder(
        string orderId,
        Player actor,
        int controllerSlot,
        FishingRequest request,
        int targetItemType,
        string? targetItemName,
        Point initialAnchor,
        Rectangle? boundedArea,
        WorldChest? depositChest,
        FishingSpot.Candidate[] initialCandidates)
        : base(actor, ComputeBudget(request))
    {
        this.orderId = orderId;
        this.controllerSlot = controllerSlot;
        this.controllerPlayer = controllerSlot is >= 0 and < Main.maxPlayers ? Main.player[controllerSlot] : null;
        this.request = request;
        this.targetItemType = targetItemType;
        this.targetItemName = targetItemName;
        this.initialAnchor = initialAnchor;
        this.boundedArea = boundedArea;
        this.depositChest = depositChest;
        candidates = initialCandidates;
        candidateIndex = 0;
        phaseStartedTick = Main.GameUpdateCount;
    }

    private static ulong ComputeBudget(FishingRequest request) => request.Mode == FishingGoalMode.Continuous
        ? 108_000UL // 30 minutes bounded ceiling for continuous fishing; watchdog handles stuck states earlier.
        : Math.Clamp((ulong)Math.Max(1, request.TargetCount) * 3600UL, 7200UL, 72_000UL);

    // A confirmed Duke plan is the only source of this binding. Never promote
    // a normal fishing order because its first bait changed during a cast.
    internal SpecialTrigger? Duke { get; init; }
    private Projectile? committedBobber;
    internal MultiplayerTasks.CombatTarget? ConfirmedBoss { get; private set; }
    private WorldWorkResult? dukeResult;
    internal override bool PauseForSafety => committedBobber == null;
    internal string OrderId => orderId;

    private FishingInspector.FishingProfile Profile(bool lava = false)
    {
        var profile = FishingInspector.Inspect(Actor, request.PreferredRodName, lava);
        return Duke != null && profile.ActiveBait is { IsTruffleWorm: true } bait &&
            ReferenceEquals(bait.Item, Duke.Source) && profile.BestRod is { Item.favorited: false }
            ? profile with { BlockingReason = null, CanFishInWater = true } : profile;
    }

    internal bool BeginDukeReel(Projectile bobber)
    {
        if (Duke == null || committedBobber != null || !ReelingAuthorized || Duke.Invalid(Actor) != null ||
            !NativeCombat.CanActorFight(Actor) || Terraria.ModLoader.ModContent.GetInstance<MultiplayerTasks>().HoldFire ||
            !bobber.wet || bobber.lavaWet || bobber.honeyWet || bobber.shimmerWet ||
            // Player.ItemCheck_CheckFishingBobbers switches to retract (1) before picking bait.
            bobber.ai[0] != 1 || bobber.ai[1] >= 0 || bobber.localAI[1] != 1 ||
            !activeBobbers.Any(b => b.Projectile == bobber && b.Tracked.BitingObserved)) return false;
        Point cell = bobber.Center.ToTileCoordinates();
        FishingSpot.QueryNativePondState(cell.X, cell.Y, out bool lava, out bool honey, out int water, out _);
        if (lava || honey || water <= 1000 || !SpecialTrigger.Ocean(cell.X)) return false;
        committedBobber = bobber;
        dukeResult = new("partial", "reel_unconfirmed", "已尝试松露虫收线，未确认猪龙鱼公爵，不重复收线", true);
        return true;
    }

    internal bool MayPullDuke(Projectile bobber) => committedBobber == bobber && !NPC.AnyNPCs(NPCID.DukeFishron) &&
        NativeCombat.CanActorFight(Actor) && !Terraria.ModLoader.ModContent.GetInstance<MultiplayerTasks>().HoldFire;

    internal int CastSequence => castSequence;
    internal FishingProgress Progress => progress;
    internal bool CastingAuthorized => phase is Phase.ReadyToCast or Phase.WaitingForBobber && activeRod != null;
    internal bool ReelingAuthorized => phase is Phase.Reeling or Phase.WaitingForReturn && activeBobbers.Count > 0;

    internal Vector2? CurrentCastAim
    {
        get
        {
            if (currentSpot == null) return null;
            float dx = MathF.Abs(currentSpot.CastTarget.X - Actor.Center.X);
            // Aim slightly above the water surface so native gravity arcs the bobber cleanly into the pond.
            float loft = Math.Clamp(dx * 0.22f, 12f, 56f);
            return currentSpot.CastTarget - new Vector2(0f, loft);
        }
    }

    internal override string Kind => "fishing";
    internal override string TimeoutReason => "钓鱼任务达到总时限";

    internal override string Activity
    {
        get
        {
            string prog = request.HasTargetCount
                ? $"（{progress.TargetProgress(request.Mode, targetItemType)}/{request.TargetCount}）"
                : $"（已收获 {progress.SuccessfulCatches} 次）";
            return phase switch
            {
                Phase.MovingToSpot => $"前往钓点{prog}",
                Phase.ReadyToCast => $"准备抛竿{prog}",
                Phase.WaitingForBobber => $"抛竿入水中{prog}",
                Phase.WaitingForBite => $"等待咬钩{prog}",
                Phase.Reeling => $"咬钩收线中{prog}",
                Phase.WaitingForReturn => $"回收渔获中{prog}",
                Phase.DeliveringToChest => $"前往存入「{depositChest?.Name ?? "宝箱"}」",
                Phase.ReturningToController => "钓鱼完成，正在返回",
                Phase.HandingToController => "钓鱼完成，正在交付渔获",
                _ => $"钓鱼中{prog}"
            };
        }
    }

    internal bool Using(DemoPlayerSystem demo, Player player, Item item) =>
        ReferenceEquals(Actor, player) && activeRod != null && ReferenceEquals(activeRod, item) &&
        demo.InputSequence == inputSequence && item.fishingPole > 0 &&
        (castPending || reelPending || phase is Phase.ReadyToCast or Phase.WaitingForBobber or Phase.Reeling or Phase.WaitingForReturn);

    internal void Prepare(DemoPlayerSystem demo, Player player)
    {
        if (!castPending && !reelPending) return;
        if (!Using(demo, player, player.HeldItem)) return;
        if (player.itemAnimation > 0 || player.itemTime > 0 || player.reuseDelay > 0) return;

        if (currentSpot != null)
            player.direction = currentSpot.CastTarget.X < player.Center.X ? -1 : 1;

        if (castPending)
        {
            castPending = false;
            player.controlUseItem = true;
            player.releaseUseItem = true;
            castSequence++;
            progress.RecordCast();
            dryRestTicks = 0;
            sawNotEnoughWater = false;
            castOverflowed = false;
            EnterPhase(Phase.WaitingForBobber);
        }
        else if (reelPending)
        {
            reelPending = false;
            player.controlUseItem = true;
            player.releaseUseItem = true;
            EnterPhase(Phase.WaitingForReturn);
        }
    }

    internal void ObserveBobberSpawned(Projectile projectile, NativeFishing.TrackedBobber tracked)
    {
        if (tracked.OrderId != orderId || tracked.CastSequence != castSequence) return;
        activeBobbers.Add((projectile, tracked));
        if (activeBobbers.Count > 1) multipleBobbersSeen = true;
    }

    internal void ObserveFishingCheckResult(Projectile projectile, string displayedInfo)
    {
        if (string.IsNullOrEmpty(displayedInfo)) return;
        string notEnough = Language.GetTextValue("GameUI.NotEnoughWater");
        if (string.Equals(displayedInfo, notEnough, StringComparison.Ordinal))
            sawNotEnoughWater = true;
    }

    internal void ObserveBaitResult(Projectile bobber, bool pulled, int baitType, string baitName, int consumed)
    {
        if (consumed > 0 && baitType > 0)
            progress.RecordBaitConsumed(baitType, string.IsNullOrEmpty(baitName) ? Lang.GetItemNameValue(baitType) : baitName, consumed);
        if (!pulled) progress.RecordEmptyReel();
    }

    internal void ObserveLineSnap(Projectile bobber)
    {
        progress.RecordLineSnap();
    }

    internal void ObserveEnemyFished(Projectile bobber, int npcType, string npcName)
    {
        progress.RecordEnemySpawn(npcName);
        if (Duke != null && committedBobber == bobber && npcType == NPCID.DukeFishron &&
            Main.npc.FirstOrDefault(n => n.active && n.life > 0 && n.type == npcType) is { } boss)
        {
            ConfirmedBoss = new(boss.whoAmI, boss, npcType, SpecialTrigger.Identity(boss), boss.ai[0], boss.ai[1]);
            dukeResult = new("succeeded", "boss_spawned", "原生海钓收线后已确认猪龙鱼公爵生成", true);
        }
    }

    internal void ObserveCatchSettled(
        Projectile bobber,
        int nominalItemType,
        Dictionary<int, int> invBefore,
        Dictionary<int, int> invAfter,
        (Item? Ref, int Type, int Stack)[] groundBefore,
        (Item? Ref, int Type, int Stack)[] groundAfter)
    {
        bool countedEvent = false;
        var seenTypes = new HashSet<int>();

        // 1. Attribute real inventory increases (handles ModPlayer.ModifyCaughtFish & CaughtFishStack!).
        foreach (var (type, afterCount) in invAfter)
        {
            int beforeCount = invBefore.TryGetValue(type, out int b) ? b : 0;
            int delta = afterCount - beforeCount;
            if (delta <= 0) continue;
            seenTypes.Add(type);
            int overflow = CountNewGroundOverflow(type, groundBefore, groundAfter);
            if (overflow > 0) castOverflowed = true;
            RecordVerifiedCatch(type, delta, overflow, ref countedEvent);
            deliverableCounts[type] = deliverableCounts.TryGetValue(type, out int prev) ? prev + delta : delta;
        }

        // 2. Attribute pure ground overflow when backpack was completely full (zero inventory delta).
        for (int i = 0; i < groundAfter.Length && i < groundBefore.Length; i++)
        {
            var g = groundAfter[i];
            if (g.Ref == null || g.Type <= ItemID.None || g.Stack <= 0 || seenTypes.Contains(g.Type)) continue;
            var prev = groundBefore[i];
            bool isNew = !ReferenceEquals(prev.Ref, g.Ref) || prev.Type != g.Type || g.Stack > prev.Stack;
            if (!isNew) continue;
            int added = ReferenceEquals(prev.Ref, g.Ref) && prev.Type == g.Type ? g.Stack - prev.Stack : g.Stack;
            if (added <= 0) continue;
            seenTypes.Add(g.Type);
            castOverflowed = true;
            RecordVerifiedCatch(g.Type, 0, added, ref countedEvent);
        }

        // Fallback if a mod consumed the caught item immediately inside ModifyCaughtFish:
        // do NOT fabricate an item count—only record if real inventory/ground delta occurred.
    }

    private void RecordVerifiedCatch(int itemType, int received, int overflow, ref bool countedEvent)
    {
        Item sample = ContentSamples.ItemsByType.TryGetValue(itemType, out Item? s) ? s : new Item(itemType);
        string name = string.IsNullOrWhiteSpace(sample.Name) ? Lang.GetItemNameValue(itemType) : sample.Name;
        bool isFish = FishingInspector.IsFishItem(sample);
        bool isCrate = FishingInspector.IsCrateItem(sample);
        bool isJunk = FishingInspector.IsJunkItem(sample);
        progress.RecordCatch(itemType, name, received, overflow, isFish, isCrate, isJunk, countCatchEvent: !countedEvent);
        countedEvent = true;
        if (isCrate || sample.questItem)
            Terraria.ModLoader.ModContent.GetInstance<AmbientReactions>()
                ?.TriggerMilestone(AmbientEvent.FishingRareCatch, name);
    }

    private static int CountNewGroundOverflow(
        int type,
        (Item? Ref, int Type, int Stack)[] before,
        (Item? Ref, int Type, int Stack)[] after)
    {
        int added = 0;
        for (int i = 0; i < after.Length && i < before.Length; i++)
        {
            if (after[i].Ref == null || after[i].Type != type) continue;
            if (!ReferenceEquals(before[i].Ref, after[i].Ref) || before[i].Type != type)
                added += after[i].Stack;
            else if (after[i].Stack > before[i].Stack)
                added += after[i].Stack - before[i].Stack;
        }
        return added;
    }

    // Invoked by 16DE SafetyPause when danger appears (hostile, projectile, survival heal, environment).
    // Safely removes any waiting bobbers while preserving all completed progress so fishing resumes cleanly.
    internal override void ResetRoute()
    {
        route.Clear();
        activeChestOrder?.ResetRoute();
        approachDeadline = 0;
        castPending = false;
        reelPending = false;
        activeRod = null;

        // Retract/cancel any waiting bobber (ai[0] == 0). Already-pulled bobbers (ai[0] >= 1 && ai[1] > 0)
        // settle at most once via NativeFishing.ObserveCatchDelivery while the order remains authorized.
        for (int i = activeBobbers.Count - 1; i >= 0; i--)
        {
            var (proj, tracked) = activeBobbers[i];
            if (!IsOwnedTrackedBobber(proj, tracked))
            {
                tracked.Cancelled = true;
                activeBobbers.RemoveAt(i);
                continue;
            }
            if (proj.ai[0] < 1f || proj.ai[1] <= 0f)
            {
                NativeFishing.CancelBobber(proj, tracked);
                activeBobbers.RemoveAt(i);
            }
        }

        if (phase is Phase.ReadyToCast or Phase.WaitingForBobber or Phase.WaitingForBite or Phase.Reeling or Phase.WaitingForReturn)
            EnterPhase(Phase.MovingToSpot);
    }

    private bool IsOwnedTrackedBobber(Projectile proj, NativeFishing.TrackedBobber tracked) =>
        proj != null &&
        proj.whoAmI >= 0 && proj.whoAmI < Main.maxProjectiles &&
        ReferenceEquals(Main.projectile[proj.whoAmI], proj) &&
        proj.active && proj.bobber &&
        proj.identity == tracked.Identity &&
        proj.owner == Actor.whoAmI &&
        ReferenceEquals(tracked.Owner, Actor) &&
        !tracked.Cancelled && !tracked.Settled;

    private void CancelAllTrackedBobbers()
    {
        for (int i = activeBobbers.Count - 1; i >= 0; i--)
        {
            var (proj, tracked) = activeBobbers[i];
            if (IsOwnedTrackedBobber(proj, tracked))
                NativeFishing.CancelBobber(proj, tracked);
            else
                tracked.Cancelled = true;
        }
        activeBobbers.Clear();
        castPending = false;
        reelPending = false;
        activeRod = null;
    }

    private void EnterPhase(Phase next)
    {
        phase = next;
        phaseStartedTick = Main.GameUpdateCount;
        dryBiteWaitTicks = 0;
    }

    internal override WorldWorkResult? AdvanceWork(DemoPlayerSystem demo, Func<bool> authorized)
    {
        if (!authorized())
            return new("cancelled", "authorization_lost", "钓鱼任务授权已失效");

        if (dukeResult != null) return dukeResult;
        if (Duke?.Invalid(Actor) is string changed) return new("failed", "bait_changed", changed);
        PruneInactiveBobbers();

        return phase switch
        {
            Phase.MovingToSpot => AdvanceMovingToSpot(demo),
            Phase.ReadyToCast => AdvanceReadyToCast(demo),
            Phase.WaitingForBobber => AdvanceWaitingForBobber(demo),
            Phase.WaitingForBite => AdvanceWaitingForBite(demo),
            Phase.Reeling => AdvanceReeling(demo),
            Phase.WaitingForReturn => AdvanceWaitingForReturn(demo),
            Phase.DeliveringToChest => AdvanceDeliveringToChest(demo, authorized),
            Phase.ReturningToController => AdvanceReturningToController(demo),
            Phase.HandingToController => AdvanceHandingToController(demo, authorized),
            _ => null
        };
    }

    private void PruneInactiveBobbers()
    {
        for (int i = activeBobbers.Count - 1; i >= 0; i--)
        {
            var (proj, tracked) = activeBobbers[i];
            if (!IsOwnedTrackedBobber(proj, tracked))
                activeBobbers.RemoveAt(i);
        }
    }

    private WorldWorkResult? AdvanceMovingToSpot(DemoPlayerSystem demo)
    {
        // Re-check resources before moving/casting.
        var profile = Profile();
        if (profile.BlockingReason != null)
            return BeginFinishOrPostAction(
                progress.SuccessfulCatches > 0 ? "partial" : "failed",
                profile.Rods.Length == 0 ? "no_rod" : profile.Baits.Length == 0 ? "no_bait" : "fishing_condition_unmet",
                profile.BlockingReason);

        if (request.StopWhenInventoryFull && !FishingInspector.HasInventoryRoom(Actor))
            return BeginFinishOrPostAction("succeeded", "inventory_full", "背包已满，结束钓鱼");

        // Validate current spot or pick next candidate.
        if (currentSpot == null || !IsSpotStillValid(currentSpot, profile))
        {
            currentSpot = null;
            if (!SelectNextSpot(profile, out string noSpotReason))
                return BeginFinishOrPostAction(
                    progress.SuccessfulCatches > 0 ? "partial" : "failed",
                    "no_fishing_spot",
                    noSpotReason);
        }

        // Check if already standing in a valid casting position for this spot.
        if (Vector2.Distance(Actor.Bottom, currentSpot!.StandFeet) <= 20f &&
            LocalTerrain.Grounded(Actor) &&
            FishingSpot.CanCastFrom(Actor, Actor.Bottom, currentSpot.CastTarget))
        {
            demo.StopMovement();
            route.Clear();
            approachDeadline = 0;
            EnterPhase(Phase.ReadyToCast);
            return null;
        }

        if (approachDeadline == 0) approachDeadline = Main.GameUpdateCount + 480;
        if (Main.GameUpdateCount < approachDeadline && TerrainRoute.Standable(Actor, currentSpot.StandFeet))
        {
            RouteProgress step = route.Advance(demo, Actor, currentSpot.StandFeet, 16, 12, findDetour: true);
            if (step == RouteProgress.Moving) return null;
            if (step == RouteProgress.Arrived && FishingSpot.CanCastFrom(Actor, Actor.Bottom, currentSpot.CastTarget))
            {
                demo.StopMovement();
                route.Clear();
                approachDeadline = 0;
                EnterPhase(Phase.ReadyToCast);
                return null;
            }
        }

        // Candidate spot unreachable -> blacklist and try next.
        demo.Stop();
        route.Clear();
        approachDeadline = 0;
        failedSpots.Add(currentSpot.SurfaceTile);
        currentSpot = null;
        candidateIndex++;
        return null;
    }

    private WorldWorkResult? AdvanceReadyToCast(DemoPlayerSystem demo)
    {
        if (activeBobbers.Count > 0)
        {
            CancelAllTrackedBobbers();
            return null;
        }
        if (Actor.itemAnimation > 0 || Actor.itemTime > 0 || Actor.reuseDelay > 0) return null;

        bool needLava = currentSpot?.Liquid == FishingSpot.LiquidKind.Lava;
        var profile = Profile(needLava);
        if (profile.BlockingReason != null || profile.BestRod == null)
            return BeginFinishOrPostAction(
                progress.SuccessfulCatches > 0 ? "partial" : "failed",
                profile.Baits.Length == 0 ? "no_bait" : "fishing_condition_unmet",
                profile.BlockingReason ?? "缺少可用鱼竿或鱼饵");

        if (request.StopWhenInventoryFull && !FishingInspector.HasInventoryRoom(Actor))
            return BeginFinishOrPostAction("succeeded", "inventory_full", "背包已满，结束钓鱼");

        if (currentSpot == null || !IsSpotStillValid(currentSpot, profile) ||
            !FishingSpot.CanCastFrom(Actor, Actor.Bottom, currentSpot.CastTarget))
        {
            currentSpot = null;
            EnterPhase(Phase.MovingToSpot);
            return null;
        }

        // Ensure the chosen fishing rod is selected.
        if (Actor.selectedItem != profile.BestRod.Slot && !demo.SelectItem(profile.BestRod.Slot))
            return BeginFinishOrPostAction(progress.SuccessfulCatches > 0 ? "partial" : "failed", "rod_changed", "无法切换至目标鱼竿");

        if (Actor.HeldItem.fishingPole <= 0)
            return BeginFinishOrPostAction(progress.SuccessfulCatches > 0 ? "partial" : "failed", "no_rod", "手持物品不是有效鱼竿");

        demo.StopMovement();
        activeRod = Actor.HeldItem;
        inputSequence = demo.InputSequence;
        castPending = true;
        return null;
    }

    private WorldWorkResult? AdvanceWaitingForBobber(DemoPlayerSystem demo)
    {
        ulong elapsed = Main.GameUpdateCount - phaseStartedTick;

        // If native cast never produced a standard bobber projectile, fail cleanly rather than looping.
        if (activeBobbers.Count == 0)
        {
            if (elapsed > 30 && Actor.itemAnimation == 0)
            {
                consecutiveCastFailures++;
                if (consecutiveCastFailures >= 2)
                    return BeginFinishOrPostAction(
                        progress.SuccessfulCatches > 0 ? "partial" : "failed",
                        "unsupported_rod_behavior",
                        "所使用的鱼竿未生成原生浮漂，可能为不支持的特殊模组机制");
                activeRod = null;
                EnterPhase(Phase.ReadyToCast);
            }
            return null;
        }

        // Check whether any tracked bobber entered liquid.
        bool anyWet = false;
        bool allDryResting = true;
        foreach (var (proj, tracked) in activeBobbers)
        {
            if (proj.wet)
            {
                tracked.EnteredLiquid = true;
                anyWet = true;
            }
            if (proj.wet || proj.velocity.LengthSquared() > 0.04f)
                allDryResting = false;
        }

        if (anyWet)
        {
            consecutiveCastFailures = 0;
            dryRestTicks = 0;
            EnterPhase(Phase.WaitingForBite);
            return null;
        }

        if (allDryResting) dryRestTicks++;
        else dryRestTicks = 0;

        if (dryRestTicks >= MaxDryRestTicks || elapsed >= MaxBobberLaunchTicks)
        {
            CancelAllTrackedBobbers();
            consecutiveCastFailures++;
            if (currentSpot != null) failedSpots.Add(currentSpot.SurfaceTile);
            currentSpot = null;
            if (consecutiveCastFailures >= MaxConsecutiveSpotFailures)
                return BeginFinishOrPostAction(
                    progress.SuccessfulCatches > 0 ? "partial" : "failed",
                    "bobber_missed_liquid",
                    "多次抛竿未能落入可用水体，已停止钓鱼");
            EnterPhase(Phase.MovingToSpot);
        }
        return null;
    }

    private WorldWorkResult? AdvanceWaitingForBite(DemoPlayerSystem demo)
    {
        // Native FishingCheck flagged NotEnoughWater -> relocate spot immediately!
        if (sawNotEnoughWater)
        {
            CancelAllTrackedBobbers();
            if (currentSpot != null) failedSpots.Add(currentSpot.SurfaceTile);
            currentSpot = null;
            consecutiveCastFailures++;
            if (consecutiveCastFailures >= MaxConsecutiveSpotFailures)
                return BeginFinishOrPostAction(
                    progress.SuccessfulCatches > 0 ? "partial" : "failed",
                    "not_enough_water",
                    "原生水域检测提示水量不足，附近没有其他合法钓点");
            EnterPhase(Phase.MovingToSpot);
            return null;
        }

        // All bobbers vanished externally (e.g., player/world interference or rod switched).
        if (activeBobbers.Count == 0)
        {
            progress.RecordBobberLoss();
            consecutiveCastFailures++;
            if (consecutiveCastFailures >= MaxConsecutiveSpotFailures)
                return BeginFinishOrPostAction(
                    progress.SuccessfulCatches > 0 ? "partial" : "failed",
                    "bobber_lost",
                    "浮漂多次意外消失，已停止钓鱼");
            EnterPhase(Phase.MovingToSpot);
            return null;
        }

        // Check native bite signal on any tracked bobber: ai[0] == 0 && ai[1] < 0 && localAI[1] != 0.
        bool anyWet = false;
        foreach (var (proj, tracked) in activeBobbers)
        {
            if (proj.wet) anyWet = true;
            if (proj.ai[0] == 0f && proj.ai[1] < 0f && proj.localAI[1] != 0f)
            {
                tracked.BitingObserved = true;
                consecutiveNoBiteCasts = 0;
                dryBiteWaitTicks = 0;
                EnterPhase(Phase.Reeling);
                return null;
            }
        }

        // If another player drained or filled in the pond while waiting for a bite, detect loss of water promptly.
        if (!anyWet)
        {
            if (++dryBiteWaitTicks >= MaxDryRestTicks)
            {
                CancelAllTrackedBobbers();
                if (currentSpot != null) failedSpots.Add(currentSpot.SurfaceTile);
                currentSpot = null;
                consecutiveCastFailures++;
                if (consecutiveCastFailures >= MaxConsecutiveSpotFailures)
                    return BeginFinishOrPostAction(
                        progress.SuccessfulCatches > 0 ? "partial" : "failed",
                        "not_enough_water",
                        "钓鱼水体已变化或水量不足，附近没有其他合法钓点");
                EnterPhase(Phase.MovingToSpot);
                return null;
            }
        }
        else dryBiteWaitTicks = 0;

        // Watchdog: if waiting > 60s with zero bites on a cast, re-verify pond and recast rather than hanging forever.
        if (Main.GameUpdateCount - phaseStartedTick >= MaxBiteWaitTicks)
        {
            CancelAllTrackedBobbers();
            consecutiveNoBiteCasts++;
            if (consecutiveNoBiteCasts >= MaxNoBiteRecasts)
                return BeginFinishOrPostAction(
                    progress.SuccessfulCatches > 0 ? "partial" : "failed",
                    "no_bite_timeout",
                    "长时间等待未出现咬钩，已结束钓鱼");
            if (currentSpot != null) failedSpots.Add(currentSpot.SurfaceTile);
            currentSpot = null;
            EnterPhase(Phase.MovingToSpot);
        }
        return null;
    }

    private WorldWorkResult? AdvanceReeling(DemoPlayerSystem demo)
    {
        if (activeBobbers.Count == 0)
        {
            EnterPhase(Phase.ReadyToCast);
            return null;
        }
        if (Actor.itemAnimation > 0 || Actor.itemTime > 0 || Actor.reuseDelay > 0) return null;

        // Keep rod selected and trigger a single native use press so ItemCheck_CheckFishingBobbers runs.
        if (activeRod == null || !ReferenceEquals(Actor.HeldItem, activeRod) || Actor.HeldItem.fishingPole <= 0)
        {
            CancelAllTrackedBobbers();
            EnterPhase(Phase.MovingToSpot);
            return null;
        }

        // Verify at least one bobber is still biting before pulling (avoid pointless empty reels).
        bool stillBiting = activeBobbers.Any(b => b.Projectile.ai[0] == 0f && b.Projectile.ai[1] < 0f && b.Projectile.localAI[1] != 0f);
        if (!stillBiting)
        {
            // Bite window expired naturally before reel; continue waiting for next bite without wasting a recast!
            EnterPhase(Phase.WaitingForBite);
            return null;
        }

        inputSequence = demo.InputSequence;
        reelPending = true;
        return null;
    }

    private WorldWorkResult? AdvanceWaitingForReturn(DemoPlayerSystem demo)
    {
        ulong elapsed = Main.GameUpdateCount - phaseStartedTick;

        // Wait until all bobbers from this cast finish flying back & calling Kill() -> GiveItemToPlayer.
        if (activeBobbers.Count > 0 && elapsed < MaxReelReturnTicks)
            return null;

        if (activeBobbers.Count > 0)
            CancelAllTrackedBobbers();

        activeRod = null;

        if (Duke != null) return new("failed", "duke_reel_rejected", "收线时未通过松露虫或海水复验，未再次抛竿");
        // Check goal completion!
        if (request.HasTargetCount && progress.TargetProgress(request.Mode, targetItemType) >= request.TargetCount)
            return BeginFinishOrPostAction("succeeded", "goal_reached", "已完成指定钓鱼目标");

        // Check inventory full condition!
        if (castOverflowed || (request.StopWhenInventoryFull && !FishingInspector.HasInventoryRoom(Actor)))
        {
            if (request.StopWhenInventoryFull)
                return BeginFinishOrPostAction("succeeded", "inventory_full", "背包已满，结束钓鱼");
            if (!FishingInspector.HasInventoryRoom(Actor))
                return BeginFinishOrPostAction(
                    progress.SuccessfulCatches > 0 ? "partial" : "failed",
                    "inventory_full",
                    "背包已满且已产生地面溢出，已停止继续钓鱼");
        }

        // Check remaining bait & rod before starting next cast.
        var profile = FishingInspector.Inspect(Actor, request.PreferredRodName,
            requireLava: currentSpot?.Liquid == FishingSpot.LiquidKind.Lava);
        if (profile.BlockingReason != null)
            return BeginFinishOrPostAction(
                progress.SuccessfulCatches > 0 ? "partial" : "failed",
                profile.Baits.Length == 0 ? "out_of_bait" : "fishing_condition_unmet",
                profile.Baits.Length == 0 ? "鱼饵已耗尽" : profile.BlockingReason);

        // Continue fishing!
        EnterPhase(Phase.ReadyToCast);
        return null;
    }

    private WorldWorkResult? BeginFinishOrPostAction(string status, string reasonCode, string reason)
    {
        CancelAllTrackedBobbers();
        pendingEndStatus = status;
        pendingEndCode = reasonCode;
        pendingEndReason = reason;

        if (request.PostAction == FishingPostAction.DepositToChest && depositChest != null && deliverableCounts.Count > 0)
        {
            depositQueue = new Queue<(int Type, int Count)>(
                deliverableCounts.Where(kv => kv.Value > 0).Select(kv => (kv.Key, kv.Value)));
            if (depositQueue.Count > 0)
            {
                EnterPhase(Phase.DeliveringToChest);
                return null;
            }
        }
        else if (request.PostAction == FishingPostAction.ReturnToController)
        {
            EnterPhase(Phase.ReturningToController);
            return null;
        }
        else if (request.PostAction == FishingPostAction.HandToController && deliverableCounts.Count > 0)
        {
            EnterPhase(Phase.HandingToController);
            return null;
        }

        return BuildFinalResult();
    }

    private WorldWorkResult? AdvanceDeliveringToChest(DemoPlayerSystem demo, Func<bool> authorized)
    {
        if (depositChest == null || depositQueue == null)
            return BuildFinalResult();

        if (activeChestOrder == null)
        {
            while (depositQueue.Count > 0)
            {
                var (type, caughtQty) = depositQueue.Dequeue();
                int available = CountAvailableInBackpack(Actor, type);
                int toDeposit = Math.Min(caughtQty, available);
                if (toDeposit <= 0) continue;
                activeChestOrder = new ChestOrder(Actor, depositChest, "put", type, toDeposit, 0);
                break;
            }
            if (activeChestOrder == null)
                return BuildFinalResult();
        }

        if (activeChestOrder.Advance(demo, authorized) is not { } step) return null;
        if (step.Success)
        {
            totalDeposited++;
            deliveryNotes.Add(step.Reason.TrimEnd('。'));
            activeChestOrder = null;
            return null;
        }

        // Chest unavailable/full -> report remaining items preserved in AI backpack and finish cleanly.
        deliveryNotes.Add($"未能继续存入「{depositChest.Name}」：{step.Reason}，剩余渔获保留在 AI 背包");
        activeChestOrder = null;
        depositQueue.Clear();
        return BuildFinalResult();
    }

    private Player? ResolveLiveController() =>
        controllerSlot is >= 0 and < Main.maxPlayers &&
        controllerPlayer != null &&
        ReferenceEquals(Main.player[controllerSlot], controllerPlayer) &&
        controllerPlayer.active && !controllerPlayer.dead
            ? controllerPlayer : null;

    private WorldWorkResult? AdvanceReturningToController(DemoPlayerSystem demo)
    {
        if (ResolveLiveController() is not { } controller)
        {
            deliveryNotes.Add("控制者当前不可到达，已原地结束");
            return BuildFinalResult();
        }
        if (Actor.WithinRange(controller.Center, 96f))
        {
            demo.StopMovement();
            route.Clear();
            deliveryNotes.Add("已回到你身边");
            return BuildFinalResult();
        }
        if (Main.GameUpdateCount - phaseStartedTick > 900 ||
            route.Advance(demo, Actor, controller.Bottom, 32, 16, findDetour: true) == RouteProgress.Blocked)
        {
            demo.StopMovement();
            route.Clear();
            deliveryNotes.Add("返回路线受阻，渔获保留在 AI 背包");
            return BuildFinalResult();
        }
        return null;
    }

    private WorldWorkResult? AdvanceHandingToController(DemoPlayerSystem demo, Func<bool> authorized)
    {
        if (ResolveLiveController() is not { } controller)
        {
            deliveryNotes.Add("控制者当前不可交互，渔获保留在 AI 背包");
            return BuildFinalResult();
        }
        if (!Actor.WithinRange(controller.Center, 96f))
        {
            if (Main.GameUpdateCount - phaseStartedTick > 900 ||
                route.Advance(demo, Actor, controller.Bottom, 32, 16, findDetour: true) == RouteProgress.Blocked)
            {
                demo.StopMovement();
                route.Clear();
                deliveryNotes.Add("无法靠近你交付渔获，渔获保留在 AI 背包");
                return BuildFinalResult();
            }
            return null;
        }
        demo.StopMovement();
        if (Actor.itemAnimation > 0 || Actor.itemTime > 0) return null;

        int droppedTypes = 0;
        foreach (var (type, qty) in deliverableCounts.ToArray())
        {
            if (qty <= 0) continue;
            var slots = new List<int>();
            int available = 0;
            for (int i = 0; i < WorldChest.InventorySlots; i++)
            {
                if (WorldChest.Available(Actor.inventory[i]) && Actor.inventory[i].type == type)
                {
                    slots.Add(i);
                    available += Actor.inventory[i].stack;
                }
            }
            int toDrop = Math.Min(qty, available);
            if (!MultiplayerInventory.TryDrop(Actor, controller, slots.ToArray(), toDrop, demo.StopMovement, demo,
                out string message, () => authorized() && ResolveLiveController() == controller && Actor.WithinRange(controller.Center, 96f)))
            {
                deliveryNotes.Add(message);
                pendingEndStatus = "partial";
                pendingEndCode = "handoff_failed";
                break;
            }
            if (toDrop < qty)
            {
                deliveryNotes.Add("部分渔获已不可用");
                pendingEndStatus = "partial";
                pendingEndCode = "handoff_incomplete";
            }
            totalHanded += toDrop;
            droppedTypes++;
        }
        if (droppedTypes > 0) deliveryNotes.Add($"已向你丢出 {totalHanded} 件渔获，请拾取");
        return BuildFinalResult();
    }

    private WorldWorkResult BuildFinalResult()
    {
        string? delivery = deliveryNotes.Count > 0 ? string.Join("；", deliveryNotes) : null;
        string report = FishingPolicy.BuildReport(
            request, progress, targetItemType, targetItemName,
            pendingEndReason ?? "钓鱼结束", delivery);
        bool committed = progress.SuccessfulCatches > 0 || progress.TotalBaitConsumed > 0 || progress.CastCount > 0;
        return new(pendingEndStatus, pendingEndCode, report, committed);
    }

    internal override WorldWorkResult ConfirmOutcome(WorldWorkResult result)
    {
        CancelAllTrackedBobbers();
        if (Duke != null) return result with { Committed = result.Committed == true || committedBobber != null };
        // If cancelled externally (e.g., player stop / new order / death / auth lost), preserve completed catches in report!
        if (result.Status is "cancelled" or "failed" && result.ReasonCode != pendingEndCode)
        {
            string report = FishingPolicy.BuildReport(
                request, progress, targetItemType, targetItemName,
                result.Description, deliveryNotes.Count > 0 ? string.Join("；", deliveryNotes) : null);
            bool committed = progress.SuccessfulCatches > 0 || progress.TotalBaitConsumed > 0;
            return result with { Description = report, Committed = committed };
        }
        return result;
    }

    internal override object Evidence(WorldWorkResult result) => new
    {
        id = orderId,
        mode = request.Mode.ToString(),
        requested = request.TargetCount,
        targetItem = targetItemType > 0 ? targetItemType : (int?)null,
        targetProgress = progress.TargetProgress(request.Mode, targetItemType),
        casts = progress.CastCount,
        successfulCatches = progress.SuccessfulCatches,
        totalReceivedItems = progress.TotalReceivedItems,
        totalOverflowItems = progress.TotalOverflowItems,
        fishReceivedItems = progress.FishReceivedItems,
        validCatchItems = progress.ValidCatchItems,
        lineSnaps = progress.LineSnaps,
        emptyReels = progress.EmptyReels,
        bobberLosses = progress.BobberLosses,
        multipleBobbersDetected = multipleBobbersSeen,
        fishedEnemies = progress.FishedEnemies,
        catches = progress.CaughtItems(),
        baitConsumed = progress.ConsumedBaits(),
        depositChest = depositChest?.Name,
        depositedTransfers = totalDeposited,
        handedItems = totalHanded,
        delivery = deliveryNotes.ToArray()
    };

    private bool SelectNextSpot(FishingInspector.FishingProfile profile, out string failureReason)
    {
        failureReason = "";
        if (candidates == null || candidateIndex >= candidates.Length)
        {
            if (Duke != null) { failureReason = "已授权海钓点不可用"; return false; }
            candidates = FishingSpot.FindCandidates(Actor, initialAnchor, boundedArea, profile, failedSpots);
            candidateIndex = 0;
        }
        while (candidateIndex < candidates.Length)
        {
            FishingSpot.Candidate next = candidates[candidateIndex];
            if (!failedSpots.Contains(next.SurfaceTile) && IsSpotStillValid(next, profile))
            {
                currentSpot = next;
                return true;
            }
            candidateIndex++;
        }
        failureReason = FishingSpot.ExplainNoSpot(Actor, initialAnchor, boundedArea, profile);
        return false;
    }

    private bool IsSpotStillValid(FishingSpot.Candidate spot, FishingInspector.FishingProfile profile)
    {
        if (!FishingSpot.IsLiquidSurfaceTile(spot.SurfaceTile.X, spot.SurfaceTile.Y, out var liquid))
            return false;
        if (Duke != null && (!SpecialTrigger.DukeSpot(spot) || liquid != FishingSpot.LiquidKind.Water)) return false;
        if (liquid == FishingSpot.LiquidKind.Shimmer) return false;
        if (liquid == FishingSpot.LiquidKind.Lava && !profile.CanFishInLava) return false;
        FishingSpot.QueryNativePondState(spot.SurfaceTile.X, spot.SurfaceTile.Y, out bool inLava, out _, out int numWaters, out _);
        if (inLava && !profile.CanFishInLava) return false;
        return (Duke == null || numWaters > 1000) && numWaters >= FishingSpot.MinimumNativeWaterTiles && TerrainRoute.Standable(Actor, spot.StandFeet);
    }

    private static int CountAvailableInBackpack(Player actor, int itemType)
    {
        int total = 0;
        for (int i = 0; i < WorldChest.InventorySlots; i++)
            if (WorldChest.Available(actor.inventory[i]) && actor.inventory[i].type == itemType)
                total += actor.inventory[i].stack;
        return total;
    }
}
