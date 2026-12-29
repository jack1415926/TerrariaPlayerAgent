using System;
using System.Collections.Generic;
using System.Linq;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace TerrariaPlayerAgent.Common;

// Non-blocking WorldWorkOrder for authorized Boss summon items and Event trigger items.
// Supports optional waiting for legal conditions (e.g. night/day/conflict clear), strictly single native item press
// (never double-consumes), and real world-state confirmation (actual Boss NPC spawn or Event flag transition).
internal sealed partial class SummonOrder : WorldWorkOrder
{
    private const ulong ImmediateDeadlineTicks = 600;
    // Wait up to a full Terraria day/night cycle (~54,000 + 32,400 = 86,400 ticks; cap at 60,000 ticks ~16.6 min)
    private const ulong WaitDeadlineTicks = 60_000;
    private const ulong ConfirmWindowTicks = 45;

    private enum Phase { Waiting, ReadyToPress, Pressing, Confirming }

    private sealed record WorldSnapshot(
        Dictionary<int, (int Type, object? SpawnId)> BossNpcs,
        int InvasionType,
        int InvasionSize,
        bool PumpkinMoon,
        bool SnowMoon,
        bool Eclipse,
        bool BloodMoon,
        int MoonLordCountdown,
        bool DayTime,
        bool SlimeRain,
        bool Raining);

    private readonly int slot;
    private readonly Item boundItem;
    private readonly bool consumable;
    private readonly int itemType;
    private readonly int initialStack;
    private readonly SummonDescriptor descriptor;
    private readonly bool waitForCondition;
    private readonly SummonWaitTarget waitTarget;

    private Phase phase;
    private int previousSlot = -1;
    private bool pressed;
    private bool animationObserved;
    private ulong pressTick;
    private ulong confirmDeadline;
    private WorldSnapshot? before;
    private string waitStatus = "";

    internal SummonOrder(
        string goalId,
        Player actor,
        int slot,
        Item item,
        SummonDescriptor descriptor,
        bool waitForCondition,
        SummonWaitTarget waitTarget)
        : base(actor, waitForCondition ? WaitDeadlineTicks : ImmediateDeadlineTicks)
    {
        this.slot = slot;
        boundItem = item;
        consumable = item.consumable;
        itemType = item.type;
        initialStack = item.stack;
        this.descriptor = descriptor;
        this.waitForCondition = waitForCondition;
        this.waitTarget = waitTarget;
        phase = waitForCondition ? Phase.Waiting : Phase.ReadyToPress;
        waitStatus = waitForCondition ? $"等待{SummonPolicy.DescribeWaitTarget(waitTarget)}" : "准备触发";
        _ = goalId;
    }

    internal override string Kind => "summon";
    internal override bool PauseForSafety => special != null && !pressed;
    internal override string TimeoutReason => waitForCondition
        ? $"等待使用 {descriptor.DisplayName} 超时，未触发"
        : $"使用 {descriptor.DisplayName} 超时";

    internal override string Activity => special != null ? waitStatus : phase switch
    {
        Phase.Waiting => $"{waitStatus}以使用 {descriptor.DisplayName}（{descriptor.TargetName}）",
        Phase.ReadyToPress or Phase.Pressing => $"正在使用 {descriptor.DisplayName}（{descriptor.TargetName}）",
        Phase.Confirming => $"正在确认 {descriptor.TargetName} 触发结果",
        _ => $"处理 {descriptor.DisplayName}"
    };

    internal bool Using(DemoPlayerSystem demo, Player player, Item item) =>
        special == null && ReferenceEquals(player, Actor) && ReferenceEquals(demo.Actor, player) &&
        !player.dead && phase is Phase.ReadyToPress or Phase.Pressing or Phase.Confirming &&
        ReferenceEquals(item, boundItem) && item.type == itemType && !item.favorited;

    internal void Prepare(DemoPlayerSystem demo, Player player)
    {
        if (special != null || phase != Phase.ReadyToPress || pressed || !ReferenceEquals(player, Actor)) return;
        if (player.itemAnimation > 0 || player.itemTime > 0 || player.reuseDelay > 0 || demo.AttackInputActive)
            return;
        if (!BindingValid()) return;

        var tasks = ModContent.GetInstance<MultiplayerTasks>();
        if (descriptor.RequiresCombatRole && (!demo.Role.AllowCombat || tasks.HoldFire))
            return;

        var check = NativeSummon.EvaluateConditions(player, boundItem, descriptor);
        if (!check.CanUseNow) return;

        // Snapshot real world state right before issuing the single native item press.
        before = CaptureWorldFor(descriptor.ExpectedBossNpcTypes);
        previousSlot = player.selectedItem;
        player.selectedItem = slot;
        player.releaseUseItem = true;
        player.controlUseItem = true;
        pressed = true;
        pressTick = Main.GameUpdateCount;
        confirmDeadline = pressTick + ConfirmWindowTicks;
        phase = Phase.Pressing;
    }

    internal override WorldWorkResult? AdvanceWork(DemoPlayerSystem demo, Func<bool> authorized)
    {
        if (special != null) return AdvanceSpecial(demo, authorized, special);
        if (!authorized())
            return new("cancelled", "authorization_lost", "任务授权已失效，已取消召唤任务");

        var tasks = ModContent.GetInstance<MultiplayerTasks>();
        if (descriptor.RequiresCombatRole && (!demo.Role.AllowCombat || tasks.HoldFire))
        {
            RestoreSelectionIfNeeded();
            string reason = !demo.Role.AllowCombat
                ? "当前角色为「后勤助手」，不允许触发 Boss 或战斗事件"
                : "当前处于禁攻状态，已取消触发 Boss 或战斗事件";
            return new("cancelled", "combat_permission_denied", reason);
        }

        if (!pressed && !BindingValid())
            return new("failed", "item_unavailable", $"背包中的 {descriptor.DisplayName} 已变化、消失或被收藏");

        switch (phase)
        {
            case Phase.Waiting:
            {
                if (waitTarget == SummonWaitTarget.Night && Main.IsItDay())
                {
                    waitStatus = "等待夜晚";
                    return null;
                }
                if (waitTarget == SummonWaitTarget.Day && !Main.IsItDay())
                {
                    waitStatus = "等待白天";
                    return null;
                }
                var check = NativeSummon.EvaluateConditions(Actor, boundItem, descriptor);
                if (!check.CanUseNow)
                {
                    if (!check.Waitable)
                        return new("failed", "conditions_not_met",
                            $"无法触发 {descriptor.TargetName}：{check.BlockingReason}");
                    waitStatus = check.WaitDescription ?? "等待条件满足";
                    return null;
                }
                phase = Phase.ReadyToPress;
                return null;
            }

            case Phase.ReadyToPress:
            {
                var check = NativeSummon.EvaluateConditions(Actor, boundItem, descriptor);
                if (!check.CanUseNow)
                {
                    if (waitForCondition && check.Waitable)
                    {
                        waitStatus = check.WaitDescription ?? "等待条件满足";
                        phase = Phase.Waiting;
                        return null;
                    }
                    return new("failed", "conditions_not_met",
                        $"无法触发 {descriptor.TargetName}：{check.BlockingReason}");
                }
                return null;
            }

            case Phase.Pressing:
            {
                if (Actor.itemAnimation > 0 || Actor.itemTime > 0)
                    animationObserved = true;
                if (ObserveOutcome(out var immediate))
                {
                    RestoreSelectionIfNeeded();
                    return immediate;
                }
                if (Actor.itemAnimation == 0 && Actor.itemTime == 0 && Main.GameUpdateCount > pressTick + 1)
                {
                    confirmDeadline = Math.Min(confirmDeadline, Main.GameUpdateCount + 12);
                    phase = Phase.Confirming;
                }
                else if (Main.GameUpdateCount >= confirmDeadline)
                {
                    phase = Phase.Confirming;
                }
                return null;
            }

            case Phase.Confirming:
            {
                if (ObserveOutcome(out var confirmed))
                {
                    RestoreSelectionIfNeeded();
                    return confirmed;
                }
                if (Main.GameUpdateCount < confirmDeadline)
                    return null;

                RestoreSelectionIfNeeded();
                int consumed = ConsumedAmount();
                bool used = animationObserved || consumed > 0;
                var ev = BuildEvidence(used, consumed, [], null);
                if (used)
                    return new("partial", "trigger_unconfirmed",
                        $"已使用 {descriptor.DisplayName}（消耗 {consumed}），但未在世界状态中确认 {descriptor.TargetName} 生成或事件开启，为防重复消耗已停止重试",
                        Committed: consumed > 0, Evidence: ev);
                return new("failed", "trigger_failed",
                    $"未能触发 {descriptor.DisplayName}（消耗 {consumed}），请检查原生使用条件",
                    Committed: false, Evidence: ev);
            }
        }
        return null;
    }

    internal override WorldWorkResult ConfirmOutcome(WorldWorkResult result)
    {
        if (special != null)
            return pressed && result.Status is "cancelled" or "failed" ? result with
            {
                Committed = result.Committed == true || ConsumedAmount() > 0 || released != null,
                Description = result.Description + "。已尝试触发，请核对世界与背包，不会重试"
            } : result;
        RestoreSelectionIfNeeded();
        if (pressed && before != null && result.Status is "cancelled" or "failed" &&
            ObserveOutcome(out var observed) && observed != null)
            return observed;
        return result;
    }

    internal override void ResetRoute() => approach?.Clear();

    internal override object Evidence(WorldWorkResult result) =>
        result.Evidence ?? BuildEvidence(animationObserved || ConsumedAmount() > 0, ConsumedAmount(), [], null);

    private bool BindingValid() =>
        slot is >= 0 and < WorldChest.InventorySlots &&
        ReferenceEquals(Actor.inventory[slot], boundItem) &&
        WorldChest.Available(boundItem) &&
        boundItem.type == itemType &&
        boundItem.stack > 0;

    private int ConsumedAmount()
    {
        Item current = slot is >= 0 and < WorldChest.InventorySlots ? Actor.inventory[slot] : new Item();
        int remaining = current.type == itemType && !current.IsAir ? current.stack : 0;
        return Math.Max(0, initialStack - remaining);
    }

    private void RestoreSelectionIfNeeded()
    {
        if (pressed && previousSlot is >= 0 and < WorldChest.InventorySlots && Actor.selectedItem == slot)
        {
            if (Actor.itemAnimation == 0 && Actor.itemTime == 0)
            {
                Actor.selectedItem = previousSlot;
                previousSlot = -1;
            }
        }
    }

    private static WorldSnapshot CaptureWorld() => CaptureWorldFor(null);

    private static WorldSnapshot CaptureWorldFor(int[]? extraBossTypes)
    {
        var bosses = new Dictionary<int, (int Type, object? SpawnId)>();
        for (int i = 0; i < Main.maxNPCs; i++)
        {
            NPC npc = Main.npc[i];
            if (npc == null || !npc.active || npc.life <= 0) continue;
            if (npc.boss || IsTrackedBossType(npc.type) ||
                extraBossTypes != null && Array.IndexOf(extraBossTypes, npc.type) >= 0)
            {
                object? spawnId = npc.TryGetGlobalNPC(out CombatHitProbe probe) ? probe.SpawnIdentity : null;
                bosses[i] = (npc.type, spawnId);
            }
        }
        return new WorldSnapshot(
            bosses,
            Main.invasionType,
            Main.invasionSize,
            Main.pumpkinMoon,
            Main.snowMoon,
            Main.eclipse,
            Main.bloodMoon,
            NPC.MoonLordCountdown,
            Main.dayTime,
            Main.slimeRain,
            Main.raining);
    }

    private static bool IsTrackedBossType(int npcType) => npcType is
        NPCID.KingSlime or NPCID.EyeofCthulhu or NPCID.EaterofWorldsHead or NPCID.BrainofCthulhu or
        NPCID.QueenBee or NPCID.SkeletronHead or NPCID.Deerclops or NPCID.WallofFlesh or
        NPCID.QueenSlimeBoss or NPCID.Retinazer or NPCID.Spazmatism or NPCID.TheDestroyer or
        NPCID.SkeletronPrime or NPCID.Plantera or NPCID.Golem or NPCID.DukeFishron or
        NPCID.HallowBoss or NPCID.CultistBoss or NPCID.MoonLordCore;

    private bool ObserveOutcome(out WorldWorkResult? result)
    {
        result = null;
        if (before == null) return false;

        // 1. Check real newly spawned Boss NPCs.
        var spawnedBosses = new List<string>();
        for (int i = 0; i < Main.maxNPCs; i++)
        {
            NPC npc = Main.npc[i];
            if (npc == null || !npc.active || npc.life <= 0) continue;
            bool expectedBoss = descriptor.ExpectedBossNpcTypes.Length > 0
                ? Array.IndexOf(descriptor.ExpectedBossNpcTypes, npc.type) >= 0
                : descriptor.IsModAdapter && npc.boss;
            if (!expectedBoss) continue;
            object? spawnId = npc.TryGetGlobalNPC(out CombatHitProbe probe) ? probe.SpawnIdentity : null;
            if (before.BossNpcs.TryGetValue(i, out var prev) && prev.Type == npc.type && ReferenceEquals(prev.SpawnId, spawnId))
                continue;
            if (special != null) ConfirmedBoss = new(i, npc, npc.type, spawnId, npc.ai[0], npc.ai[1]);
            spawnedBosses.Add(string.IsNullOrWhiteSpace(npc.FullName) ? $"NPC#{npc.type}" : npc.FullName);
        }

        // 2. Check real world event / state transitions.
        string? startedEvent = descriptor.ExpectedEventKey switch
        {
            "goblin_invasion" when before.InvasionType == 0 && Main.invasionType == 1 => "哥布林入侵",
            "frost_legion" when before.InvasionType == 0 && Main.invasionType == 2 => "雪人军团",
            "pirate_invasion" when before.InvasionType == 0 && Main.invasionType == 3 => "海盗入侵",
            "pumpkin_moon" when !before.PumpkinMoon && Main.pumpkinMoon => "南瓜月",
            "frost_moon" when !before.SnowMoon && Main.snowMoon => "霜月",
            "solar_eclipse" when !before.Eclipse && Main.eclipse => "日食",
            "blood_moon" when !before.BloodMoon && Main.bloodMoon => "血月",
            "impending_doom" when before.MoonLordCountdown == 0 && NPC.MoonLordCountdown > 0 => "月亮领主降临倒计时",
            _ => null
        };

        if (spawnedBosses.Count == 0 && startedEvent == null)
            return false;

        int consumed = ConsumedAmount();
        if (special == null && consumed == 0 && (consumable || !animationObserved)) return false;
        var evidence = BuildEvidence(true, consumed, spawnedBosses.ToArray(), startedEvent);
        string consumeText = consumed > 0 ? $"消耗 {consumed} 个 {descriptor.DisplayName}" : $"未消耗 {descriptor.DisplayName}（非消耗型）";
        string outcomeText = spawnedBosses.Count > 0
            ? $"使用后观察到 {string.Join("、", spawnedBosses.Distinct())}（{consumeText}）"
            : $"使用后观察到 {startedEvent}（{consumeText}）";
        result = new WorldWorkResult("succeeded",
            spawnedBosses.Count > 0 ? "boss_spawned" : "event_started",
            outcomeText, Committed: true, Evidence: evidence);
        return true;
    }

    private object BuildEvidence(bool itemUsed, int consumed, string[] spawnedBosses, string? startedEvent) => new
    {
        itemType,
        itemName = descriptor.DisplayName,
        targetName = descriptor.TargetName,
        category = descriptor.Category.ToString().ToLowerInvariant(),
        itemUsed,
        consumed,
        consumable,
        bossSpawned = spawnedBosses.Length > 0,
        spawnedBosses,
        eventStarted = startedEvent != null,
        startedEvent,
        invasionType = Main.invasionType,
        invasionSize = Main.invasionSize,
        pumpkinMoon = Main.pumpkinMoon,
        snowMoon = Main.snowMoon,
        eclipse = Main.eclipse,
        bloodMoon = Main.bloodMoon,
        moonLordCountdown = NPC.MoonLordCountdown
    };
}
