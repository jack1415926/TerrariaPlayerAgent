using System;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace TerrariaPlayerAgent.Common;

public sealed partial class MultiplayerTasks : ModSystem
{
    internal const string ServerAgentMode = "multiplayer_server";
    internal AgentHostLease HostLease { get; } = new();
    private Goal? unreadGoal;
    private PendingModel? pendingModel;
    private Goal? activeGoal;
    private RegisteredRecipes.CraftResult? committedCraft;
    private (string Id, long Lease)? receivedResult;
    internal bool AlreadyReported(string id) => receivedResult == (id, HostLease.Generation);
    private CombatTarget? goalTarget;
    private LocalCombat? localCombat;
    private ulong nextBiomeRefresh;
    private (CombatTarget Target, int Generation, string Controller)? lastCombatTarget;
    private object? goalHit;
    private bool targetLost, retreatStarted;
    private int goalAttackSequence, goalAttackAttempts, goalAttackDirection;
    private float combatOriginX;
    private readonly MultiplayerCompanion companion = new();
    private WoodCollection? woodCollection;
    private sealed record HarvestBinding(Goal Goal, Action<WoodCollection.Result>? Deliver);
    private HarvestBinding? harvestBinding;
    private WoodCollection.Result? modelWoodResult;
    private CraftAndEquip? craftAndEquip;
    private object? lastCraftAndEquip;
    private sealed record HarvestOrder(SurfaceMining? Area, int Remaining, Point Origin, int Generation,
        string Controller, ulong EndedAt);
    private HarvestOrder? lastHarvest;
    private int holdFireGeneration = -1;
    private int? protectedNpc;
    internal bool HoldFire => Demo.Actor != null && holdFireGeneration == Demo.ActorGeneration;
    internal bool AllowsContinuousDamage => !HoldFire || protectedNpc.HasValue;

    internal bool AllowsProjectile(NPC npc, NativeCombat.WeaponShot shot, Projectile projectile)
    {
        if (HoldFire && (!protectedNpc.HasValue || npc.netID == protectedNpc ||
            protectedNpc == NPCID.TargetDummy && npc.type == NPCID.TargetDummy)) return false;
        if (!shot.Form.Summon()) return true;
        if (goalTarget == null) return LocalCombat.IsHostile(npc);
        return activeGoal != null && Matches(activeGoal) && IsBoundTarget(npc) &&
            (projectile.minion || projectile.sentry || shot.Goal == CurrentGoalId);
    }

    internal void ObserveSummon(NativeCombat.WeaponShot shot)
    {
        if (shot.Goal == CurrentGoalId) localCombat?.ObserveSummon(shot.AttackSequence);
    }

    internal void ObserveSummonHit(NPC npc, int type, int damage)
    {
        if (localCombat is { } combat && combat.AcceptsSummon(type) &&
            activeGoal is { } fight && Matches(fight) && IsBoundTarget(npc))
            combat.ObserveSummonHit(damage);
    }

    private string FireRestriction => protectedNpc switch
    {
        NPCID.BlueSlime => "蓝史莱姆禁攻",
        NPCID.TargetDummy => "傀儡禁攻",
        _ => "全部禁攻"
    };
    private string? lastResult;
    private string? lastResultController;
    private MultiplayerPickup? pickup => worldWork?.Order as MultiplayerPickup;
    private object? lastPickup;
    private object? lastWoodCollection;
    private DemoPlayerSystem Demo => ModContent.GetInstance<DemoPlayerSystem>();
    private MultiplayerProbe Probe => ModContent.GetInstance<MultiplayerProbe>();
    // Enabled by default for normal Steam/Workshop play; explicit "0" still allows read-only or disabled dev runs.
    internal static bool Enabled => Environment.GetEnvironmentVariable("TPA_MP_READONLY_BRIDGE") != "0";
    internal static bool ActionsEnabled => Enabled && Environment.GetEnvironmentVariable("TPA_MP_AGENT") != "0";
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private static string CleanBody(string message) => CompanionSpeech.StripTpaPrefix(message);
    private static string CleanSentence(string message) => CleanBody(message).TrimEnd('。');

    private void Remember(string message)
    {
        lastResult = CleanSentence(message);
        lastResultController = Probe.ControllerToken;
    }

    internal void UpdateOwnershipAndCompanion()
    {
        UpdateAssistance();
        CheckPlanLifetime();
        if (shared.Count > 0 && (!Probe.ControllerValid || Demo.Actor is not { dead: false } ||
            Main.player[Probe.ControllerSlot].dead)) ClearGrants();
        if (pendingModel is { } pending && !MatchesPending(pending))
        {
            bool stillOwnsRequest = pending.baseRevision == Demo.StopRevision && MatchesIdentity(pending.goal);
            PendingModel? suspended = pending.goal.Intent?.PreviousPending;
            if (pending.goal.Plan == null) ClearPending(clearConfirmation: suspended == null);
            else EndPendingPlan(pending, "cancelled", "authorization_lost", "规划委托的授权已失效。");
            if (suspended != null && MatchesPending(suspended))
                pendingModel = suspended;
            else if (suspended?.goal.Intent?.Offer != null)
                Probe.SendConfirmation("");
            if (stillOwnsRequest && pendingModel == null) Probe.NotifyController(pending.goal.hostSession.Length == 0
                ? "[TPA] 这次澄清或确认已超时，请重新下令。"
                : "[TPA] 模型宿主离线、租约失效或等待超时，未执行新目标。");
        }
        if (activeGoal is { } goal)
        {
            bool sameIdentity = Matches(goal);
            bool workAuthorized = worldWork is { } work ? ValidWorldWorker(work.Order) :
                (autonomous?.Actor ?? craftAndEquip?.Actor ?? woodCollection?.Actor) is not { } taskActor ||
                Probe.ControllerSlot is int slot and >= 0 && CanOrderChest(slot, taskActor);
            bool hostLost = !HostValid(goal);
            if (!sameIdentity || !workAuthorized || hostLost)
            {
                if (modelWoodResult?.id == goal.id || committedCraft != null)
                    ClearGoal();
                else
                {
                    bool reportedByTask = autonomous != null || worldWork != null || craftAndEquip != null || woodCollection != null;
                    if (sameIdentity && workAuthorized)
                    {
                        // The expired foreground goal owns neither independent survival
                        // input nor a newer pending request under a valid lease.
                        StopModelInput();
                        CancelActiveGoal("模型宿主已离线、租约失效或任务超时", "model_expired");
                    }
                    else
                    {
                        bool actorDied = Demo.Actor is { dead: true };
                        CancelGoal(actorDied ? "AI 已死亡" : "AI、控制者、世界或任务授权已变化",
                            actorDied ? "actor_dead" : "authorization_lost");
                        Demo.RequestStop();
                    }
                    if (!reportedByTask) Probe.NotifyController(sameIdentity ? "[TPA] 目标已取消：宿主已离线、租约失效或任务超时。" :
                        "[TPA] 目标已取消：AI、控制者或世界已变化。");
                }
            }
        }
        if (localCombat == null && goalTarget != null && goalHit == null && !targetLost && ResolveTarget() == null)
        {
            targetLost = true;
            StopModelInput();
        }
        ObserveLocalRisk();
        bool usingSurvival = UpdateSurvival();
        if (woodCollection is { Expired: false } collection &&
            (!collection.Complete || (craftAndEquip != null || autonomous != null || ActivePlan != null) && collection.Paused))
        {
            bool danger = ActivePlan?.GrowthPaused == true || usingSurvival || localRisk.Hostile || localRisk.Environment ||
                activeGoal?.Assistance != null && OwnerFighting;
            if (collection.Paused)
            {
                if (collection.ReadyToResume(Demo, danger))
                {
                    if (collection.Resume() is { } failure) EndWoodCollection("failed", $"危险解除后无法继续：{failure}");
                    else RecordSafetyResume();
                }
            }
            else if (danger)
            {
                collection.Pause(Demo, ModContent.GetInstance<NativeMining>());
                Probe.NotifyController($"[TPA] {collection.Outcome.reason}。已收集 {collection.Progress}。");
            }
        }
        if (worldWork is { Order: MultiplayerPickup { Received: 0, AssignedOnly: false } } pickupWork && localRisk.Hostile)
            FinishWorldWork(pickupWork, new("failed", "hostile", "近敌逼近，已中断拾取，请在安全后重新下令"));
        UpdateWorkSafety(usingSurvival);
        EndUnsupportedEnvironment();
        ArbitrateCompanion(usingSurvival);
    }

    internal void Advance()
    {
        if (Main.netMode == NetmodeID.Server && Demo.Actor is { dead: false } biomeActor &&
            Main.GameUpdateCount >= nextBiomeRefresh)
        {
            nextBiomeRefresh = Main.GameUpdateCount + 60;
            NativeFishing.RefreshServerBiomes(biomeActor);
        }
        if (autonomous is { Expired: true }) EndAutonomous("failed", "达到自主制作总时限");
        if (woodCollection != null && worldWork?.Order is ExplorationOrder { AbortMining: true })
            EndWoodCollection("cancelled", "已到返程条件，停止本次采矿");
        AdvanceWorldWork();
        if (survivalUse != null) return;
        AdvanceAutonomous();
        if (craftAndEquip is { Expired: true })
            EndCraftAndEquip("failed", "达到组合任务总时限");
        if (woodCollection is { } collection)
        {
            if (collection.Complete && (craftAndEquip == null && autonomous == null && ActivePlan == null || !collection.Paused))
                EndWoodCollection("succeeded", collection.CompletionReason);
            else if (collection.Advance(Demo, ModContent.GetInstance<NativeMining>()) is { } failure)
                EndWoodCollection("failed", failure);
        }
        else if (!workPause.Active && craftAndEquip is { } equipment && activeGoal is { } equipmentGoal &&
            equipment.Advance(Demo, () => Matches(equipmentGoal) && CanControlWorker(equipment.Actor),
                requested => BeginCollection(equipmentGoal, equipment.Actor, requested,
                    parentDeadline: equipment.Deadline, deliver: equipment.RecordHarvest)) is { } result)
            EndCraftAndEquip(result.Status, result.Reason);
        if (localCombat is { } combat && activeGoal is { } fight &&
            combat.Advance(Demo, ResolveTarget(), companion.Risk) is { } combatResult)
        {
            // Explicit "击败双子魔眼" defeats both Twins under the same goal & remaining deadline without substituting unrelated NPCs.
            if (combat.IsSustainedBoss && fight.text.Contains("双子") &&
                combat.BoundType is NPCID.Spazmatism or NPCID.Retinazer &&
                goalTarget is { Npc.life: <= 0 } defeatedTwin &&
                Demo.Actor is { dead: false } twinFighter &&
                Main.npc.FirstOrDefault(n => n.active && n.life > 0 && LocalCombat.IsHostile(n) &&
                    n.type == (combat.BoundType == NPCID.Spazmatism ? NPCID.Retinazer : NPCID.Spazmatism) &&
                    twinFighter.WithinRange(n.Center, 960)) is { } sibling)
            {
                int nextWeapon = combat.Flexible ? SurvivalEquipment.WeaponSlot(twinFighter, sibling) : -1;
                int weaponType = nextWeapon >= 0 ? twinFighter.inventory[nextWeapon].type : combat.SelectedWeapon;
                string firstName = defeatedTwin.Npc.FullName;
                goalTarget = new CombatTarget(sibling.whoAmI, sibling, sibling.type,
                    sibling.GetGlobalNPC<CombatHitProbe>().SpawnIdentity, sibling.ai[0], sibling.ai[1]);
                lastCombatTarget = (goalTarget, fight.actorGeneration, fight.controllerToken);
                localCombat = LocalCombat.TransferSibling(twinFighter, sibling, combat, weaponType);
                Probe.NotifyController($"[TPA {fight.id[..6]}] 已击败 {firstName}，继续对付 {sibling.FullName}。");
            }
            else
            {
                Demo.Stop();
                ClearGoal();
                Remember(combatResult);
                Probe.NotifyController($"[TPA {fight.id[..6]}] {combatResult}");
                Mod.Logger.Info($"[TPA-MP] LocalCombat id={fight.id}, hits={combat.HitCount}, result={combatResult}");
            }
        }
        AdvancePlan();
    }

    internal static string WorldId => ModContent.GetInstance<WorldSession>().Id;
    internal string? CurrentGoalId => activeGoal?.id;
    internal string? LatestGoalId => pendingModel?.goal.id ?? CurrentGoalId;
    internal string? CompanionStatus => ActionsEnabled ? companion.Status : null;
    internal string CompanionDefense => companion.DefenseDecision;
    internal string CompanionMovement => companion.MovementDecision;
    internal string? ResourceProgress => woodCollection?.Progress;
    internal string? PickupProgress => pickup?.Progress;
    internal string Activity
    {
        get
        {
            string activity = Demo.Actor switch
            {
                null => "尚未生成",
                { dead: true } => "等待重生",
                _ when woodCollection != null => $"{(woodCollection.Paused ? "采集暂停，正在避险" : "采集")} {woodCollection.Progress}",
                _ when craftAndEquip != null => craftAndEquip.Activity,
                _ when autonomous != null => autonomous.Activity,
                _ when worldWork != null => worldWork.Order.Activity,
                _ when localCombat is { WaitingForTarget: true } => "首领暂时离开范围，等待原目标返回",
                _ when localCombat != null => $"战斗中，已命中 {localCombat.HitCount} 次",
                _ when committedCraft != null => "已制作，等待回执",
                _ when activeGoal != null && activeGoal.id == modelWoodResult?.id => "采集结束，等待回执",
                _ when ActivePlan?.Encounter != null => "已确认生成，等待首领可攻击",
                _ when ActivePlan?.Trigger != null => "准备特殊触发",
                _ when activeGoal != null => "模型任务进行中",
                _ => companion.Status
            };
            if (worldWork?.Order is ExplorationOrder exploring)
                activity = exploring.Activity + (woodCollection == null ? "" : " · " + activity);
            else if (ActivePlan is { Supplies: not null } plan)
                activity = $"{activeGoal!.text} · {(worldWork == null ? "核对目标" : activity)}" +
                    (plan.Growth == null ? $" · 木材额度余 {plan.WoodRemaining}" : $" · {plan.Growth.Name}") +
                    (plan.Index == 0 ? "" : $" · {plan.PreparationProgress}") +
                    (plan.Reason.Length == 0 ? "" : $" · {plan.Reason}");
            if (woodCollection != null && craftAndEquip != null) activity = $"{craftAndEquip.Activity} · {activity}";
            if (ActivePlan is { AwaitInvasion: true, Index: 0, IsWaiting: true } && !WorldEvents.Invasion)
                activity = "等待入侵后补充木箭";
            if (ActivePlan?.GrowthPaused == true) activity += " · 成长已暂停";
            if (workPause.Active) activity += " · 暂停避险";
            else if (activeGoal != null && Main.GameUpdateCount < resumedUntil && woodCollection is not { Paused: true })
                activity += " · 已恢复工作";
            if (survivalUse != null) activity += survivalUse.Healing ? " · 正在治疗" : " · 使用消耗品";
            if (companion.DefenseDecision == "approaching_threat") activity += " · 迎敌";
            if (companion.DefenseDecision == "target_found") activity += " · 自卫";
            if (companion.DefenseDecision is "retreating" or "braking" || localCombat is { Evading: true }) activity += " · 闪避危险";
            if (pendingModel != null) activity += pendingModel.goal.Intent switch
            {
                { Offer: not null } => " · 等你确认",
                { WaitingForAnswer: true } => " · 等你补充信息",
                { } => " · 正在核对新请求",
                _ => " · 新委托待接管"
            };
            if (assistance is { } state)
                activity = state.Mode + (activeGoal?.Assistance is { } permit ? $"·{AssistName(permit.Behavior)}" : "") + " · " + activity;
            return HoldFire ? FireRestriction + " · " + activity : activity;
        }
    }
    internal string DescribeActivity() => Activity +
        (lastResult != null && lastResultController == Probe.ControllerToken ? $"。上次结果：{lastResult}" : "");

    private void StopKeepingFollow()
    {
        bool follow = companion.Following;
        StopGoal();
        if (follow && Probe.ControllerToken is string token)
            companion.Start(MultiplayerLocalGoal.Follow, Demo, token);
    }

    internal void StopGoal()
    {
        CancelGoal("收到停止或同行指令");
        Demo.RequestStop();
    }

    internal bool QueueGoal(int sender, string text, out string message) =>
        QueueGoalWithSelection(sender, text, default, out message);

    internal bool QueueGoalWithSelection(int sender, string text, IntentSelection selection, out string message, bool automatic = false)
    {
        message = "[TPA] 多人队友指令需要在多人联机服务端中启用后使用。";
        if (!ActionsEnabled || Main.netMode != NetmodeID.Server) return false;
        message = "[TPA] 只有当前 AI 控制者可以下达目标。";
        if (!Probe.CanControl(sender)) return false;
        message = "[TPA] 请确保 AI 队友存活，并输入 1–500 字的目标。";
        text = text.Trim();
        if (text.Length is < 1 or > 500 || Demo.Actor is not { } actor ||
            !NativeCombat.IsAuthoritativeActor(actor)) return false;
        string normalized = MultiplayerLocalGoals.Normalize(text);
        if (QueueSpecial(text, normalized, sender, actor, out message) is bool special) return special;
        if (QueueGrowth(sender, text, normalized, actor, out message) is bool growth) return growth;
        if (ConfigureAssistance(sender, text, normalized, actor, out message) is bool configured) return configured;
        if (TryAnswerRoleQuery(text, normalized, actor, out message))
            return true;
        if (HandleIntentAnswer(sender, text, normalized, actor, selection, out message) is bool answer)
            return answer;
        if (MultiplayerLocalGoals.BlocksWrite(text, normalized) &&
            !ChestCount.IsMatch(normalized) && !ChestView.IsMatch(normalized) &&
            !IsReadOnlyNpcQuery(normalized) && !IsOpenContainerOrder(text, normalized) &&
            !FishingPolicy.IsFishingQuery(normalized) &&
            !SummonPolicy.IsSummonQuery(normalized) &&
            !WiringPolicy.IsWiringQuery(normalized) &&
            !WiringPolicy.IsLiquidQuery(normalized) &&
            CompanionWorldQuery.Classify(normalized) == WorldSituationQueryKind.None &&
            !System.Text.RegularExpressions.Regex.IsMatch(normalized, @"^(?:你?有多少[^，,；;]+|[^，,；;]+(?:怎么做|配方|需要什么材料)|附近(?:有哪[些个]|有什么|有)(?:宝箱|箱子)(?:吗)?)$"))
        {
            message = "[TPA] 未执行动作。可用 /tpamp chat 提问，或明确下达单一目标。";
            return false;
        }
        if (QueueBackpack(text, normalized, sender, actor, out message) is bool pack) return pack;
        // A rejected question is not a replacement goal. Ambiguous reads must not
        // fall through to a fresh model request and evict the original conversation.
        bool preserveQuestion = pendingModel?.goal.Intent != null && IsInspection(normalized);
        if (!preserveQuestion && pendingModel?.goal.Intent != null) ClearPending();
        var movement = TimedMovement.Match(normalized);
        if (movement.Success)
        {
            int seconds = WoodCollectionPolicy.ParseQuantity(movement.Groups["seconds"].Value);
            if (!CanOrderChest(sender, actor) || seconds is < 1 or > TimedMoveMaxSeconds)
            {
                message = $"[TPA] 需要存活的控制者和 AI，限时移动为 1–{TimedMoveMaxSeconds} 秒。";
                return false;
            }
            if (movement.Groups["model"].Success)
                return TryModelHost(out string host, out message) &&
                    SubmitModelGoal(CreateGoal(text, host), null, out message);
            message = StartTimedMove(movement.Groups["side"].Value == "左", seconds);
            return true;
        }
        bool accepted = QueueLocalGoal(sender, text, normalized, actor, out message, out bool unresolved, selection: selection);
        return unresolved && !preserveQuestion
            ? QueueIntent(sender, text, actor, selection, message, out message, automatic) : accepted;
    }

    internal const int TimedMoveMaxSeconds = 10;
    private static readonly System.Text.RegularExpressions.Regex TimedMovement = new(
        $@"^(?<model>让模型\s*)?(?:改为)?向(?<side>[左右])(?:走|移动)\s*(?<seconds>{WoodCollectionPolicy.QuantityPattern})\s*秒(?:[，,]\s*然后停止)?$");

    internal string StartTimedMove(bool left, int seconds)
    {
        CancelGoal();
        Demo.RequestStop();
        Demo.Move(left ? -1 : 1, seconds * 60);
        return $"[TPA] 正在向{(left ? "左" : "右")}移动，最多 {seconds} 秒。";
    }

    private bool QueueLocalGoal(int sender, string text, string normalized, Player actor, out string message,
        out bool unresolved, CombatTarget? requestedTarget = null, IntentSelection selection = default)
    {
        unresolved = false;
        message = "[TPA] 当前无法执行目标。";
        if (QueueExploration(text, normalized, sender, actor, out string survey) is bool queued)
        {
            message = survey;
            return queued;
        }
        if (QueuePickupAnswer(text, normalized, actor, out string pickupAnswer) is bool pickedOption)
        {
            message = pickupAnswer;
            return pickedOption;
        }
        if (CompanionWorldQuery.Classify(normalized) is var worldQuery && worldQuery != WorldSituationQueryKind.None)
        {
            message = ModContent.GetInstance<AmbientReactions>().DescribeWorldSituation(actor, worldQuery);
            return true;
        }
        if (QueueFishing(text, normalized, sender, actor, selection, out string fishingReply, out bool ambiguousFishing) is bool acceptedFishing)
        {
            unresolved = ambiguousFishing;
            message = fishingReply;
            return acceptedFishing;
        }
        if (QueueSummon(text, normalized, sender, actor, out string summonReply, out bool ambiguousSummon) is bool acceptedSummon)
        {
            unresolved = ambiguousSummon;
            message = summonReply;
            return acceptedSummon;
        }
        if (QueueWiringAndLiquid(text, normalized, sender, actor, selection, out string wireLiqReply) is bool acceptedWireLiq)
        {
            message = wireLiqReply;
            return acceptedWireLiq;
        }
        if (QueueEngineering(text, normalized, sender, actor, selection, out string engReply) is bool acceptedEng)
        {
            message = engReply;
            return acceptedEng;
        }
        if (normalized.Contains("光标处", StringComparison.Ordinal) || normalized.Contains("标记处", StringComparison.Ordinal))
        {
            message = ConstructionRequest.Usage;
            return false;
        }
        if (QueueMagic(text, normalized, sender, actor, out message) is bool acceptedMagic) return acceptedMagic;
        if (QueueCraftBatch(text, normalized, sender, actor, out message) is bool acceptedBatch) return acceptedBatch;
        if (QueueWarehouse(text, normalized, sender, actor, out message) is bool acceptedWarehouse) return acceptedWarehouse;
        if (QueueNpcShop(text, normalized, sender, actor, out string npcReply, out bool ambiguousNpc) is bool acceptedNpc)
        {
            unresolved = ambiguousNpc;
            message = npcReply;
            return acceptedNpc;
        }
        if (QueueContainer(text, normalized, sender, actor, out string containerReply, out bool ambiguousContainer) is bool acceptedContainer)
        {
            unresolved = ambiguousContainer;
            message = containerReply;
            return acceptedContainer;
        }
        if (QueueSurvival(text, normalized, sender, actor, out string survivalReply) is bool acceptedSurvival)
        {
            message = survivalReply;
            return acceptedSurvival;
        }
        if (QueueAutonomous(text, normalized, sender, actor, out string autonomousReply) is bool acceptedAutonomous)
        {
            message = autonomousReply;
            return acceptedAutonomous;
        }
        if (normalized.StartsWith("捕捉", StringComparison.Ordinal))
        {
            string name = normalized[2..].Trim().TrimStart('一', '只').Trim();
            return QueueCapture(text, actor, name, out message);
        }
        if (normalized is "施工位置" or "build where")
        {
            Point human = Main.player[sender].Center.ToTileCoordinates();
            Point worker = actor.Center.ToTileCoordinates();
            message = $"[TPA] 图格坐标。你在 ({human.X}, {human.Y})，AI 在 ({worker.X}, {worker.Y})。X 向右增大，Y 向下增大。";
            return true;
        }
        if (normalized is "查看施工进度" or "施工进度")
        {
            message = "[TPA] " + (building?.Activity ?? construction?.Activity ?? wiringOrLiquid?.Activity ?? engineering?.Activity ?? "当前无施工任务");
            return true;
        }
        if (normalized == "停止施工")
        {
            if (text.Contains('?') || text.Contains('？') || building == null && construction == null && wiringOrLiquid == null && engineering == null)
            { message = "[TPA] 未停止施工。"; return false; }
            StopGoal();
            message = "[TPA] 已停止施工，保留已完成部分。";
            return true;
        }
        if (normalized.StartsWith("批量施工 ", StringComparison.Ordinal))
            return QueueBuilding(text, normalized, sender, actor, out message);
        if (normalized.StartsWith("施工选区 ", StringComparison.Ordinal))
            return QueueConstructionArea(text, sender, actor, out message);
        if (ConstructionRequest.TryParse(text, out var constructionRequest, out message))
            return constructionRequest != null && QueueConstruction(text, sender, actor, constructionRequest, out message);
        if (normalized.StartsWith("拆除", StringComparison.Ordinal) && normalized.EndsWith('箱'))
        {
            var boxes = FindNamedChests(actor, UnquoteChestName(normalized[2..]));
            if (boxes is [WorldChest box])
                return QueueConstruction(text, sender, actor,
                    new ConstructionRequest(ConstructionAction.RemoveTile, box.Tile, TargetKind: "宝箱")
                    { BoundChest = box }, out message);
            message = boxes.Length == 0 ? "[TPA] 附近没有同名宝箱。" : "[TPA] 有多个同名宝箱，请用施工魔杖标记要拆的宝箱，再说「拆除标记处的宝箱」。";
            return false;
        }
        if (normalized.StartsWith("在", StringComparison.Ordinal) && normalized.Contains("放置", StringComparison.Ordinal) ||
            normalized.StartsWith("拆除", StringComparison.Ordinal))
        {
            message = ConstructionRequest.Usage;
            return false;
        }
        if (text == "chest" || text.StartsWith("chest ", StringComparison.Ordinal))
            return QueueChest(text, sender, actor, out message);
        if (QueueNaturalChest(text, normalized, sender, actor, out string chestReply, out bool ambiguousChest) is bool acceptedChest)
        {
            unresolved = ambiguousChest;
            message = chestReply;
            return acceptedChest;
        }
        if (MultiplayerLocalGoals.IsCombatDiscussion(text))
        {
            unresolved = MultiplayerLocalGoals.HasCeaseFireClause(normalized) &&
                normalized.IndexOfAny(['，', ',', '；', ';']) >= 0;
            message = "[TPA] 未执行动作。可明确下令「攻击蓝史莱姆一次」，或说「停手」禁止攻击。";
            return false;
        }
        MultiplayerLocalGoal? localGoal = MultiplayerLocalGoals.Parse(text);
        if (normalized is "解除召唤" or "解除战斗召唤物")
        {
            StopKeepingFollow();
            int removed = NativeCombat.RetirePersistent(actor);
            message = $"[TPA] 已解除召唤，清理 {removed} 个战斗实体。禁攻设置保持不变。";
            return true;
        }
        if (localGoal == MultiplayerLocalGoal.AllowFire)
        {
            if (!Demo.Role.AllowCombat)
            {
                message = CompanionRoleQuery.LogisticsCombatDeniedReply;
                return false;
            }
            holdFireGeneration = -1;
            protectedNpc = null;
            message = "[TPA] 已恢复主动自卫，不会恢复旧任务。";
            return true;
        }
        if (localGoal == MultiplayerLocalGoal.HoldFire || MultiplayerLocalGoals.IsCeaseFire(normalized))
        {
            if (!Demo.Role.AllowCombat)
            {
                message = "[TPA] 当前角色定位为「后勤助手」，已默认禁止战斗与自动反击。";
                return true;
            }
            int? restriction = normalized.Contains("蓝史莱姆") || normalized.Contains("蓝色史莱姆") ? NPCID.BlueSlime :
                normalized.Contains("傀儡") || normalized.Contains("假人") ? NPCID.TargetDummy : null;
            // Multiple restrictions must never implicitly release a previous prohibition.
            protectedNpc = HoldFire && protectedNpc != restriction ? null : restriction;
            StopKeepingFollow();
            holdFireGeneration = Demo.ActorGeneration;
            if (!protectedNpc.HasValue && Demo.Actor is { } guard) NativeCombat.RetirePersistent(guard);
            message = $"[TPA] {FireRestriction}（自卫也遵守）。说「允许攻击」解除，重生或重新生成后也会解除。";
            return true;
        }
        if (localGoal == null && MultiplayerLocalGoals.AmbiguousCombat(normalized))
        {
            unresolved = MultiplayerLocalGoals.HasCeaseFireClause(normalized);
            message = "[TPA] 未执行。请将禁攻、换装和攻击要求分开说明。";
            return false;
        }
        if (MultiplayerInventory.TryHandle(normalized, actor, Main.player[sender], Demo, StopKeepingFollow, out message))
            return true;
        if (normalized == "附近掉落物")
        {
            message = MultiplayerPickup.DescribeNearby(actor);
            return true;
        }
        if (normalized.StartsWith("plan ", StringComparison.Ordinal))
            return QueuePlan(text, normalized, actor, out message);
        if (QueueNaturalCraftPlan(text, normalized, actor, out string planReply) is bool acceptedPlan)
        {
            message = planReply;
            return acceptedPlan;
        }
        if (normalized.StartsWith("让模型拾取", StringComparison.Ordinal))
            return TryQueuePickupDelegation(text, normalized, actor, out message);
        if (CraftAndEquip.TryParse(text, out bool onlyWood))
        {
            if (text.Contains('?') || text.Contains('？'))
            {
                message = "[TPA] 请用明确指令下达制作目标。";
                return false;
            }
            if (actor.dead)
            {
                message = "[TPA] AI 已死亡，请重生后再下令。";
                return false;
            }
            Goal equipmentGoal = CreateGoal(text, "");
            CancelGoal();
            Demo.RequestStop();
            activeGoal = equipmentGoal;
            craftAndEquip = new(equipmentGoal.id, actor, ItemID.WoodenSword, ItemID.Wood, onlyWood);
            lastCraftAndEquip = null;
            lastHarvest = null;
            message = $"[TPA {equipmentGoal.id[..6]}] 已接单，将准备材料、制作一把木剑并换上。";
            return true;
        }
        if (CraftingRequest.TryParsePlayer(normalized, out var recipeRequest, out bool delegateToModel, out string recipeError))
        {
            if (recipeRequest == null)
            {
                message = recipeError;
                unresolved = !delegateToModel;
                return false;
            }
            if (recipeRequest.Action == CraftingRequest.Craft && (text.Contains('?') || text.Contains('？')))
            {
                message = "[TPA] 请用明确指令下达制作目标。";
                return false;
            }
            if (delegateToModel)
            {
                if (actor.dead)
                {
                    message = "[TPA] AI 已死亡，请重生后再下达模型目标。";
                    return false;
                }
                return TryModelHost(out string session, out message) &&
                    SubmitModelGoal(CreateGoal(text, session, recipeRequest: recipeRequest), null, out message);
            }
            if (recipeRequest.Action == CraftingRequest.Query)
            {
                message = RegisteredRecipes.Describe(RegisteredRecipes.Query(actor, recipeRequest.ItemType));
                return true;
            }
            long revision = Demo.StopRevision;
            var result = RegisteredRecipes.TryCraft(actor, Demo, recipeRequest.ItemType, recipeRequest.Quantity,
                () => Probe.ControllerValid && Probe.ControllerSlot == sender &&
                Demo.StopRevision == revision && NativeCombat.IsAuthoritativeActor(actor), StopGoal);
            message = result.message;
            Remember(message);
            return result.completed;
        }
        if (normalized.StartsWith("让模型", StringComparison.Ordinal) &&
            WoodCollectionPolicy.Parse(normalized["让模型".Length..].TrimStart()) is int modelWoodAmount)
        {
            if (modelWoodAmount == 0)
            {
                message = $"[TPA] 请指定 1–{WoodCollectionPolicy.MaxQuantity} 个木材。";
                return false;
            }
            if (actor.dead)
            {
                message = "[TPA] AI 已死亡，请重生后再下达模型目标。";
                return false;
            }
            return TryModelHost(out string session, out message) &&
                SubmitModelGoal(CreateGoal(text, session, woodAmount: modelWoodAmount), null, out message);
        }
        if (localGoal == MultiplayerLocalGoal.Stop)
        {
            StopFromPlayer();
            message = StopMessage;
            return true;
        }
        if (actor.dead) return false;
        if (normalized is "允许在我周围采矿" or "允许在我周围挖掘")
        {
            message = "[TPA] 可以直接下达采集目标，例如「挖土块」或「收集10个石块」。";
            return true;
        }
        if (localGoal is { } command)
        {
            if (command is MultiplayerLocalGoal.Follow or MultiplayerLocalGoal.Return && Main.player[sender].dead)
            {
                message = "[TPA] 请先重生，再叫 AI 跟随或回来。";
                return false;
            }
            StopGoal();
            bool allowFallDamage = command == MultiplayerLocalGoal.Follow && MultiplayerLocalGoals.AllowsFallDamage(normalized);
            message = companion.Start(command, Demo, Probe.ControllerToken!, allowFallDamage);
            if (allowFallDamage) message += "本次跟随允许承担下落伤害。";
            if (HoldFire) message += $"当前{FireRestriction}。";
            return true;
        }
        int? woodAmount = WoodCollectionPolicy.Parse(normalized);
        Point feet = actor.Bottom.ToTileCoordinates();
        SurfaceMining? mining;
        bool resumeMining = IsHarvestContinuation(normalized);
        if (resumeMining)
        {
            if (woodCollection != null && normalized is not ("继续往下挖" or "再挖一次"))
            {
                message = $"[TPA] {Activity}。";
                return true;
            }
            if (woodCollection != null || lastHarvest is not { } previous ||
                previous.Generation != Demo.ActorGeneration || previous.Controller != Probe.ControllerToken ||
                Main.GameUpdateCount - previous.EndedAt > WoodCollection.MaxTicks || previous.Remaining <= 0)
            {
                message = "[TPA] 当前没有可续的本地采集任务，请明确指定资源和数量。";
                return false;
            }
            if (Math.Abs(feet.X - previous.Origin.X) > 2 || Math.Abs(feet.Y - previous.Origin.Y) > (previous.Area?.Downward == true ? 8 : 2))
            {
                message = "[TPA] 已离开上次作业点，请在当前位置重新指定资源和数量。";
                return false;
            }
            mining = previous.Area;
            if (mining == null)
            {
                if (normalized != "继续采集")
                {
                    message = "[TPA] 上一单是木材。若要挖掘，请重新指定资源。";
                    return false;
                }
                woodAmount = previous.Remaining;
            }
            else if (normalized == "继续往下挖" && !mining.Downward)
            {
                message = "[TPA] 上一单不是下挖，请明确指定下挖目标。";
                return false;
            }
            else if (normalized == "再挖一次") mining = mining with { Quantity = 1, DepthTarget = 0 };
        }
        else
        {
            mining = woodAmount is > 0 ? null : SurfaceMining.Parse(normalized, feet);
            if (woodAmount == 0 && mining is { ItemType: > ItemID.None } named &&
                (named.ItemType != ItemID.Wood || named.Direction != 0 || named.Region.HasValue)) woodAmount = null;
        }
        if (mining != null)
        {
            if (!mining.ValidRegion)
            {
                message = "[TPA] 请用「，区域 左 上 右 下」指定以接单点为中心、各轴 24 格内的有效图格范围。";
                return false;
            }
            if (mining.OpeningLimit is < 0 or > SurfaceMining.MaxOpening)
            {
                message = "[TPA] 请指定矿物或自然方块，并在末尾写「，允许开路1块」至「，允许开路4块」。";
                return false;
            }
            if (mining.DepthTarget > 8)
            {
                message = "[TPA] 单次向下挖最多 8 层。";
                return false;
            }
            if (mining.Quantity is < 1 or > 80)
            {
                message = "[TPA] 采集数量为 1–80。";
                return false;
            }
            if (mining.ItemType == 0)
            {
                unresolved = mining.Name != "附近资源";
                message = mining.Name == "附近资源" ? "[TPA] 附近没有找到符合条件的可挖资源。" :
                    $"[TPA] 无法识别采集资源「{mining.Name}」。";
                return false;
            }
            if (mining.Tree ? WoodCollection.AxeSlot(actor) < 0 :
                WoodCollection.PickaxeSlot(actor) < 0 && (mining.ItemType != ItemID.Cactus || WoodCollection.AxeSlot(actor) < 0))
            {
                message = mining.Tree ? "[TPA] 背包没有可用的斧头。" : "[TPA] 背包没有可用的镐。";
                return false;
            }
        }
        int pickupSlot = MultiplayerPickup.Resolve(actor, normalized, out int[] pickupOptions, out bool pickupTargetUnderstood);
        bool pickupRequested = pickupSlot != -3;
        if (pickupRequested && (text.Contains('?') || text.Contains('？')))
        {
            message = "[TPA] 请用明确指令指定要捡的掉落物。";
            return false;
        }
        if (pickupRequested && pickupSlot < 0)
        {
            unresolved = pickupSlot == -1 && !pickupTargetUnderstood;
            message = pickupSlot == -2 ? AskPickupChoice(text, actor, pickupOptions) :
                "[TPA] AI 附近没有找到你指定的地面掉落物。";
            return false;
        }
        if (woodAmount == 0)
        {
            message = $"[TPA] 请按「帮我收集 10 个木材」下达单一采集目标，数量为 1–{WoodCollectionPolicy.MaxQuantity}。";
            return false;
        }
        if (woodAmount.HasValue && WoodCollection.AxeSlot(actor) < 0)
        {
            message = "[TPA] 背包没有可用斧头，已收集 0 个木材。";
            return false;
        }
        if (!pickupRequested && mining == null && woodAmount == null && MultiplayerLocalGoals.Unsupported(text) is { } unsupported)
        {
            unresolved = true;
            message = $"[TPA] {unsupported}";
            return false;
        }
        CombatTarget? target = null;
        int? weapon = null;
        bool flexibleWeapon = false;
        bool wantsDummy = text.Contains("傀儡") || text.Contains("假人");
        bool wantsSlime = text.Contains("史莱姆");
        bool repeat = normalized is "再次攻击" or "再攻击一次" or "再打一次" or "再射一次" or "继续攻击" or "继续打" or "攻击";
        bool attack = MultiplayerLocalGoals.StartsCombatOrder(normalized) && (text.Contains("攻击") || text.Contains("打中") || text.Contains("击中") || text.Contains("命中") ||
            text.Contains("射") || text.Contains("消灭") || text.Contains("打死") || text.Contains("击败") ||
            (wantsDummy || wantsSlime) && (text.Contains("打") || text.Contains("刺") || text.Contains("杀")));
        int? requestedHits = null;
        if (!pickupRequested && !woodAmount.HasValue && mining == null && (attack || repeat))
        {
            if (!Demo.Role.AllowCombat)
            {
                message = CompanionRoleQuery.LogisticsCombatDeniedReply;
                return false;
            }
            if (!LocalCombat.TryParseHitCount(normalized, out requestedHits))
            {
                message = $"[TPA] 请指定一个 1–{LocalCombat.MaxRequestedHits} 次的命中次数。";
                return false;
            }
            if (HoldFire && protectedNpc == null)
            {
                message = "[TPA] 当前已禁攻，请先说「允许攻击」。";
                return false;
            }
            int specified = MultiplayerAttackPolicy.ResolveGoalWeapon(text, ItemID.None);
            if (specified == 0)
            {
                var match = System.Text.RegularExpressions.Regex.Match(normalized,
                    @"(?:^|[，,。；;]\s*)(?:再\s*)?(?:使用|用)\s*(?<item>[^，,。；;]+?)\s*(?:攻击|射击|刺击|击败|打死|消灭)");
                if (match.Success && CraftingRequest.ResolveItem(match.Groups["item"].Value.Trim()) is [int type])
                    specified = type;
                else if (MultiplayerAttackPolicy.ResolveGoalWeapon(text, ItemID.WoodenSword) == 0)
                {
                    message = "[TPA] 请指定一件受支持武器，例如「用铁阔剑攻击蓝史莱姆一次」或「用 #物品ID 攻击蓝史莱姆一次」。";
                    return false;
                }
            }
            const int range = LocalCombat.ObservationRange;
            if (normalized.Contains("这只怪") && Main.npc.Count(n => LocalCombat.IsHostile(n) &&
                actor.WithinRange(n.Center, range)) > 1)
            {
                message = "[TPA] 附近有多只敌怪，无法确定你指的是哪一只。请指定种类。";
                return false;
            }
            if (wantsDummy && wantsSlime)
            {
                message = "[TPA] 每个战斗目标只能指定一个傀儡或一只蓝史莱姆。";
                return false;
            }
            // Match the requested part before the generic name substring search:
            // a request for a hand must never silently fall back to its head.
            const int TwinsPairSentinel = -2;
            const int GolemAnySentinel = -3;
            int bossPart = System.Text.RegularExpressions.Regex.Match(normalized,
                $@"(?:攻击|击败|消灭|射击)\s*(克苏鲁之眼|克眼|机械骷髅王(?:头部)?|机骷|骷髅王(?:的手|之手|手部|头部)?|双子魔眼|双子眼|魔焰眼|激光眼|毁灭者|世纪之花|世花|猪龙鱼公爵|猪鲨|公爵|石巨人)(?:(?:{WoodCollectionPolicy.QuantityPattern})次)?$").Groups[1].Value switch
            {
                "克苏鲁之眼" or "克眼" => NPCID.EyeofCthulhu,
                "机械骷髅王" or "机械骷髅王头部" or "机骷" => NPCID.SkeletronPrime,
                "骷髅王" or "骷髅王头部" => NPCID.SkeletronHead,
                "骷髅王的手" or "骷髅王之手" or "骷髅王手部" => NPCID.SkeletronHand,
                "双子魔眼" or "双子眼" => TwinsPairSentinel,
                "魔焰眼" => NPCID.Spazmatism,
                "激光眼" => NPCID.Retinazer,
                "毁灭者" => NPCID.TheDestroyer,
                "世纪之花" or "世花" => NPCID.Plantera,
                "猪龙鱼公爵" or "猪鲨" or "公爵" => NPCID.DukeFishron,
                "石巨人" => GolemAnySentinel,
                _ => 0
            };
            bool MatchesBossPart(NPC n) => bossPart switch
            {
                TwinsPairSentinel => n.type is NPCID.Spazmatism or NPCID.Retinazer,
                GolemAnySentinel => n.type is NPCID.Golem or NPCID.GolemHead or NPCID.GolemHeadFree,
                _ => n.type == bossPart
            };
            bool blue = text.Contains("蓝史莱姆") || text.Contains("蓝色史莱姆");
            NPC? npc;
            if (repeat)
            {
                var previous = goalTarget ?? (lastCombatTarget is { } saved && saved.Generation == Demo.ActorGeneration &&
                    saved.Controller == Probe.ControllerToken ? saved.Target : null);
                npc = previous is { } bound && Main.npc[bound.Slot] is { active: true, life: > 0 } old &&
                    LocalCombat.HasBoundSegmentInRange(actor, old, range) && MatchesTarget(bound, old) &&
                    (bound.Type == NPCID.TargetDummy || LocalCombat.IsHostile(old)) ? old : null;
            }
            else if (requestedTarget is { } exact)
                npc = MatchesTarget(exact, exact.Npc) && exact.Npc.active && exact.Npc.life > 0 &&
                    (exact.Type == NPCID.TargetDummy || LocalCombat.IsHostile(exact.Npc)) && LocalCombat.HasBoundSegmentInRange(actor, exact.Npc, range) ? exact.Npc : null;
            else
                npc = Main.npc.Where(n => n.active && n.life > 0 &&
                    (bossPart != 0 ? LocalCombat.HasBoundSegmentInRange(actor, n, normalized.StartsWith("击败", StringComparison.Ordinal) ? 960f : range) : actor.WithinRange(n.Center, range)) &&
                    (wantsDummy ? n.type == NPCID.TargetDummy : LocalCombat.IsHostile(n) &&
                     (bossPart != 0 ? MatchesBossPart(n) : blue ? n.netID == NPCID.BlueSlime : wantsSlime ? n.FullName.Contains("史莱姆") :
                      normalized.Contains("附近的怪") || normalized.Contains("这只怪") || normalized.Contains("敌怪") ||
                      n.FullName.Length > 0 && text.Contains(n.FullName, StringComparison.OrdinalIgnoreCase))))
                    .OrderByDescending(n => HoldFire && protectedNpc == n.netID ? float.NegativeInfinity :
                        wantsDummy ? -Vector2.DistanceSquared(n.Center, actor.Center) :
                        LocalCombat.TargetScore(actor, Main.player[Probe.ControllerSlot], n, specified))
                    .ThenBy(n => n.whoAmI).FirstOrDefault();
            if (npc == null)
            {
                message = repeat ? "[TPA] 上一次攻击目标已失效或超出范围，请重新指定。" : wantsDummy ?
                    "[TPA] AI 周围 480 像素内没有已激活的傀儡。" : "[TPA] AI 周围没有找到你指定的敌怪。";
                return false;
            }
            if (HoldFire && (npc.netID == protectedNpc || protectedNpc == NPCID.TargetDummy && npc.type == NPCID.TargetDummy))
            {
                message = $"[TPA] {FireRestriction}，请先说「允许攻击」。";
                return false;
            }
            flexibleWeapon = specified == 0;
            int slot = flexibleWeapon ? SurvivalEquipment.WeaponSlot(actor, npc) : Array.FindIndex(actor.inventory, 0, 50,
                item => item.type == specified && NativeCombat.IsSupportedServerWeapon(item) &&
                    (item.mana > 0 || NativeCombat.CanAttack(actor, item)));
            if (slot < 0 && flexibleWeapon && NativeCombat.HasSummon(actor))
                slot = Array.FindIndex(actor.inventory, 0, 50, item => CombatWeapon.Form(item).Summon() &&
                    NativeCombat.HasSummon(actor, type => type == item.type));
            if (slot < 0)
            {
                message = "[TPA] 没有满足弹药、魔力或使用条件的可用武器。";
                return false;
            }
            weapon = actor.inventory[slot].type;
            target = new CombatTarget(npc.whoAmI, npc, npc.type, npc.GetGlobalNPC<CombatHitProbe>().SpawnIdentity, npc.ai[0], npc.ai[1]);
        }
        if (!pickupRequested && !woodAmount.HasValue && mining == null && target == null)
        {
            unresolved = true;
            message = "[TPA] 未识别目标。可明确指定操作、对象和数量。";
            return false;
        }
        Goal goal = CreateGoal(text, "", target, weapon);
        if (pickupSlot >= 0)
        {
            message = StartPickup(goal, actor, pickupSlot);
            return true;
        }
        if ((woodAmount ?? mining?.Quantity) is int requested)
        {
            StartCollection(goal, actor, requested, mining);
            message = mining is { DepthTarget: > 0 } dig ? $"[TPA {goal.id[..6]}] 开始向下挖 {dig.DepthTarget} 层{dig.Name}。" :
                $"[TPA {goal.id[..6]}] 开始收集 {requested} 个{mining?.Name ?? "木材"}。";
            return true;
        }
        if (target != null && weapon is int combatWeapon)
        {
            StopGoal();
            activeGoal = goal;
            goalTarget = target;
            lastCombatTarget = (target, goal.actorGeneration, goal.controllerToken);
            if (target.Npc.boss && Main.netMode == NetmodeID.Server)
            {
                NativeFishing.RefreshServerBiomes(actor);
                nextBiomeRefresh = Main.GameUpdateCount + 60;
            }
            localCombat = new LocalCombat(actor, target.Npc, combatWeapon, normalized, repeat, flexibleWeapon, requestedHits);
            message = $"[TPA {goal.id[..6]}] 正在用{WeaponName(combatWeapon)}对付 {target.Npc.FullName}。" +
                (LocalCombat.Sustained(target.Npc, normalized, requestedHits) ? $"本次最多战斗约{LocalCombat.BossDuration(target.Npc, normalized) / 60}秒，超出范围停止追击，等原目标最多2秒。" : "");
            return true;
        }
        return false;
    }

    private Goal CreateGoal(string text, string host, CombatTarget? target = null, int? weapon = null,
        CraftingRequest? recipeRequest = null, int? woodAmount = null) =>
        new(Guid.NewGuid().ToString("N"), text, ServerAgentMode, Demo.StopRevision + 1,
            WorldId, Demo.Actor!.whoAmI, Demo.ActorGeneration, Probe.ControllerToken!, host, target?.Slot, weapon, recipeRequest, woodAmount)
        { Lease = HostLease.Generation };

    private bool TryModelHost(out string host, out string message)
    {
        message = "[TPA] 未连接模型服务。请在 llm.json 配置 apiKey（输入 /tpamp llm 查看路径），或启动外部模型宿主；本地离线口令仍可正常使用。";
        return TryHost(out host);
    }

    private bool SubmitModelGoal(Goal goal, CombatTarget? target, out string message)
    {
        // A newer short goal supersedes an executing model's inputs. Local work
        // and delegated skills keep their existing authority until takeover.
        if (IsShortModelGoal(goal) && IsShortModelGoal(activeGoal))
        {
            StopModelInput();
            ClearGoal();
        }
        if (pendingModel is { goal.Plan: not null } replaced)
            EndPendingPlan(replaced, "cancelled", "replaced", "玩家替换了待规划目标。");
        else if (pendingModel?.goal.Intent != null && goal.Intent?.PreviousPending == null) ClearPending();
        else if (goal.Intent?.PreviousPending != null && unreadGoal?.id == pendingModel?.goal.id) unreadGoal = null;
        pendingModel = new PendingModel(goal, target, Demo.StopRevision);
        unreadGoal = goal;
        if (target != null)
            Mod.Logger.Info($"[TPA-MP] goal={goal.id}, npc={target.Slot}, type={target.Type}, weapon={goal.attackWeapon}, distance={Vector2.Distance(Demo.Actor!.Center, target.Npc.Center):F1}px");
        message = $"[TPA {goal.id[..6]}] 目标已提交，等待宿主接单。";
        return true;
    }

    private WoodCollection StartCollection(Goal goal, Player actor, int requested, SurfaceMining? mining = null,
        PendingModel? pending = null)
    {
        if (pending != null)
            ActivateModelGoal(goal, pending.target);
        else
        {
            CancelGoal();
            Demo.RequestStop();
            activeGoal = goal;
        }
        return BeginCollection(goal, actor, requested, mining, delegated: pending != null);
    }

    private WoodCollection BeginCollection(Goal goal, Player actor, int requested, SurfaceMining? mining = null,
        bool delegated = false, ulong? parentDeadline = null, Action<WoodCollection.Result>? deliver = null,
        string? taskId = null, Vector2? harvestOrigin = null)
    {
        lastHarvest = null;
        harvestBinding = new(goal, deliver);
        return woodCollection = new WoodCollection(taskId ?? (deliver == null ? goal.id : Guid.NewGuid().ToString("N")), actor, requested, mining)
        {
            Delegated = delegated, ParentTaskId = deliver == null ? null : goal.id, ParentDeadline = parentDeadline,
            PlanOrigin = harvestOrigin, SurveyRadius = mining?.Observed != null ? goal.Plan?.Survey?.Radius : null
        };
    }

    private bool OwnsHarvest => harvestBinding is { Goal: var goal } && ReferenceEquals(activeGoal, goal) &&
        Matches(goal) && HostValid(goal) && CanOrderChest(Probe.ControllerSlot, Demo.Actor!) &&
        (goal.Plan == null || OwnsPlan(goal, goal.Plan));

    internal bool TryAnswerRoleQuery(string text, string normalized, Player actor, out string reply)
    {
        string? switchBlock = CompanionDifficultyScaling.GetModeSwitchBlockReason(actor, Demo);
        return CompanionRoleQuery.TryAnswer(text, normalized, Demo.Role, HoldFire, FireRestriction,
            switchBlock != null, switchBlock, out reply);
    }

    internal string StopMessage => !Demo.Role.AllowCombat
        ? "[TPA] 已取消当前任务，原地待命（当前为后勤助手模式，不会主动攻击）。"
        : HoldFire ? $"[TPA] 已取消当前任务，仍然{FireRestriction}。"
        : "[TPA] 已取消当前任务，原地待命，保留主动自卫。";

    internal void StopFromPlayer()
    {
        StopGoal();
        ResetAssistance();
    }

    // Clears pending/running combat goals, attack inputs, defense pursuit, and active combat projectiles
    // when switching from Combat to Logistics, while preserving non-combat tasks and companion follow/wait.
    internal int RevokeCombatForLogisticsSwitch(Player actor)
    {
        lastCombatTarget = null;
        companion.ClearCombatOnly(Demo);
        Demo.StopCombatOnly();

        if (pendingModel is { } pending && (pending.target != null || pending.goal.Intent?.Offer?.IsCombat == true))
            ClearPending();

        if (localCombat != null || goalTarget != null)
        {
            if (activeGoal != null && unreadGoal?.id == activeGoal.id) unreadGoal = null;
            activeGoal = null;
            localCombat = null;
            goalTarget = null;
            goalHit = null;
            targetLost = retreatStarted = false;
            goalAttackSequence = goalAttackAttempts = goalAttackDirection = 0;
            modelInputIssued = false;
            modelActionInterrupted = false;
            Demo.RequestStop();
        }

        return NativeCombat.ClearActiveCombatDamageSources(actor);
    }

    private void ActivateModelGoal(Goal goal, CombatTarget? target)
    {
        CancelGoal();
        Demo.RequestStop();
        activeGoal = goal;
        goalTarget = target;
        combatOriginX = Demo.Actor!.position.X;
        goal.Deadline = Environment.TickCount64 + (goal.woodAmount.HasValue ? 210_000 : 90_000);
    }

    internal bool TryHost(out string hostSession)
    {
        hostSession = HostLease.Current(Environment.TickCount64) ?? "";
        return hostSession.Length != 0;
    }

    private bool Matches(Goal goal) => MatchesIdentity(goal) && goal.stopRevision == Demo.StopRevision &&
        (goal.Assistance == null || goal.Assistance.Bound && assistance is { Enabled: true } state && state.Valid(this));

    private static bool CanControlWorker(Player actor) => ActionsEnabled && NativeCombat.IsAuthoritativeActor(actor);

    private bool MatchesIdentity(Goal goal) => Probe.ControllerValid && Demo.Actor is { active: true, dead: false } actor &&
        NativeCombat.IsAuthoritativeActor(actor) &&
        goal.worldSession == WorldId && goal.actorGeneration == Demo.ActorGeneration &&
        goal.controllerToken == Probe.ControllerToken;

    private bool HostValid(Goal goal) => goal.hostSession.Length == 0 ||
        goal.Lease == HostLease.Generation && Environment.TickCount64 < goal.Deadline &&
        TryHost(out string session) && session == goal.hostSession;

    private bool MatchesPending(PendingModel pending) =>
        pending.baseRevision == Demo.StopRevision && MatchesIdentity(pending.goal) &&
        HostValid(pending.goal) && (pending.goal.Intent == null ||
            Environment.TickCount64 < pending.goal.Deadline && !Main.player[Probe.ControllerSlot].dead);

    private void ClearPending(bool clearConfirmation = true)
    {
        if (pendingModel != null && unreadGoal?.id == pendingModel.goal.id) unreadGoal = null;
        if (clearConfirmation && (pendingModel?.goal.Intent?.Offer != null ||
            pendingModel?.goal.Intent?.PreviousPending?.goal.Intent?.Offer != null))
            Probe.SendConfirmation("");
        pendingModel = null;
    }

    private bool IsSlimeGoal => goalTarget?.Type == NPCID.BlueSlime;

    private static string WeaponName(int type) => type switch
    {
        ItemID.CopperShortsword => "铜短剑",
        ItemID.WoodenSword => "木剑",
        ItemID.WoodenBow => "木弓",
        ItemID.IronBroadsword => "铁阔剑",
        _ => Lang.GetItemNameValue(type)
    };

    private bool IsBoundTarget(NPC npc) => !targetLost && goalTarget is { } target &&
        (MatchesTarget(target, npc) ||
         npc.realLife >= 0 && npc.realLife == target.Slot && Main.npc[target.Slot] is { } head &&
         MatchesTarget(target, head));

    private static bool MatchesTarget(CombatTarget target, NPC npc) =>
        ReferenceEquals(npc, target.Npc) && npc.type == target.Type &&
        ReferenceEquals(npc.GetGlobalNPC<CombatHitProbe>().SpawnIdentity, target.SpawnIdentity) &&
        (target.Type != NPCID.TargetDummy || npc.ai[0] == target.TileX && npc.ai[1] == target.TileY);

    private NPC? ResolveTarget() => goalTarget is { } target && Main.npc[target.Slot] is { active: true } npc &&
        IsBoundTarget(npc) ? npc : null;

    internal void ObserveAttackHit(NPC npc, int attackSequence, int itemType, int damage, object hit)
    {
        companion.ObserveHit(Demo, Probe, npc, attackSequence, itemType, damage);
        if (localCombat is { } combat && activeGoal is { } fight && Matches(fight) && IsBoundTarget(npc))
        {
            combat.ObserveHit(attackSequence, itemType, damage);
            return;
        }
        // Native hit hooks can report a killing blow after the NPC has gone inactive.
        if (activeGoal == null || !Matches(activeGoal) || goalHit != null || goalAttackAttempts == 0 || damage <= 0 ||
            attackSequence != goalAttackSequence || itemType != activeGoal.attackWeapon || !IsBoundTarget(npc)) return;
        goalHit = hit;
        Demo.Stop();
    }

    internal void ObserveWoodDrop(Item item, Point source)
    {
        if (OwnsHarvest) woodCollection?.TrackDrop(item, source);
    }

    internal void ObserveWoodStack(Item destination, Item source, int quantity)
    {
        if (woodCollection is { } collection && collection.ItemType == source.type && OwnsHarvest)
            collection.TrackStack(destination, source, quantity);
    }

    internal WoodCollection? TrackWoodPickup(Player player, Item item, int stack) =>
        woodCollection is { } collection && collection.ItemType == item.type && ReferenceEquals(collection.Actor, player) &&
        OwnsHarvest &&
        collection.Tracks(item, stack) ? collection : null;

    internal int? PlanWoodPickupLimit(Player player, Item item)
    {
        if (worldWork?.Order is ExplorationOrder && woodCollection is { } mining && item.type == mining.ItemType &&
            NativeCombat.IsAuthoritativeActor(player))
            return OwnsHarvest ? mining.BudgetedPickupLimit(item) : 0;
        if (item.type != ItemID.Wood || activeGoal is not { Plan: not null, hostSession.Length: 0 } ||
            !NativeCombat.IsAuthoritativeActor(player)) return null;
        if (worldWork?.Order is MultiplayerPickup pickup && worldWork.Authorized() && pickup.AllowsPlanPickup(player, item))
            return pickup.QuantityLimit;
        return OwnsHarvest && woodCollection is { } collection ? collection.BudgetedPickupLimit(item) : 0;
    }

    internal MultiplayerPickup? TrackPickup(Player player, Item item, int slot) =>
        worldWork is { } work && work.Authorized() ? work.Order switch
        {
            MultiplayerPickup target when target.Tracks(player, item, slot) => target,
            CritterCapture capture => capture.Track(player, item, slot),
            _ => null
        } : null;

    private void EndWoodCollection(string outcome, string reason)
    {
        if (woodCollection is not { } collection) return;
        HarvestBinding? binding = harvestBinding;
        lastHarvest = binding?.Deliver == null && !collection.Complete && activeGoal is { hostSession.Length: 0 } previous && MatchesIdentity(previous)
            ? new HarvestOrder(collection.ResumeMining, collection.Remaining, collection.Origin, previous.actorGeneration,
                previous.controllerToken, Main.GameUpdateCount) : null;
        woodCollection = null;
        harvestBinding = null;
        if (binding?.Goal is { Plan: not null, hostSession.Length: 0 } boundedGoal && MatchesIdentity(boundedGoal) &&
            Probe.ControllerSlot is int controller and >= 0)
            collection.ReserveRemainingWood(controller);
        collection.Finish(outcome, reason);
        if (!collection.Paused && ReferenceEquals(Demo.Actor, collection.Actor) && NativeCombat.IsAuthoritativeActor(collection.Actor))
            Demo.Stop();
        lastWoodCollection = collection.Snapshot();
        Mod.Logger.Info($"[TPA-MP] WoodCollection {JsonSerializer.Serialize(lastWoodCollection)}");
        if (binding?.Deliver is { } deliver)
        {
            if (ReferenceEquals(binding.Goal, activeGoal)) deliver(collection.Outcome);
            return;
        }
        if (activeGoal?.woodAmount != null)
        {
            modelWoodResult = collection.Outcome;
            activeGoal.Deadline = Environment.TickCount64 + 20_000;
            woodReceipt = new(activeGoal, modelWoodResult, Environment.TickCount64 + 90_000);
        }
        if (outcome == "cancelled" || activeGoal?.woodAmount == null)
            ClearGoal();
        Remember($"已收集 {collection.Progress}。{CleanSentence(reason)}");
        Probe.NotifyController($"[TPA] {lastResult}。");
    }

    private void EndCraftAndEquip(string status, string reason)
    {
        if (craftAndEquip is not { } equipment) return;
        if (status == "failed" && equipment.Crafted) status = "partial";
        bool defending = woodCollection is { Paused: true } || workPause.Active || survivalUse != null;
        EndWoodCollection("cancelled", reason);
        if (!defending && ReferenceEquals(Demo.Actor, equipment.Actor) && NativeCombat.IsAuthoritativeActor(equipment.Actor))
            Demo.Stop();
        lastCraftAndEquip = equipment.Snapshot(status, reason);
        ClearGoal();
        Remember(equipment.DescribeResult(status, reason));
        Probe.NotifyController($"[TPA] {lastResult}。");
        Mod.Logger.Info($"[TPA-MP] CraftAndEquip {JsonSerializer.Serialize(lastCraftAndEquip)}");
    }

    private void PublishPickup(Goal goal, WorldWorkResult result, object evidence)
    {
        lastPickup = evidence;
        if (modelPickup is { } invocation && ReferenceEquals(invocation.Goal, goal))
            modelPickup = invocation with
            {
                Result = lastWorldWork,
                ReceiptUntil = Environment.TickCount64 + 90_000
            };
        if (!Probe.ControllerValid || goal.controllerToken != Probe.ControllerToken) return;
        string desc = CleanSentence(result.Description);
        Remember(desc);
        Probe.NotifyController(result.Status == "cancelled" ? $"[TPA] 拾取取消：{desc}。" :
            $"[TPA] {desc}。");
    }

    internal void CancelGoal(string reason = "目标已替换或取消", string reasonCode = "cancelled")
    {
        pickupChoice = null;
        survivalUse?.RestoreSelection();
        survivalUse = null;
        equipmentCheck = null;
        companion.Clear();
        localDecision.Release(Main.GameUpdateCount);
        if (pendingModel is { goal.Plan: not null } pending) EndPendingPlan(pending, "cancelled", reasonCode, reason);
        else ClearPending();
        CancelActiveGoal(reason, reasonCode);
    }

    private void CancelActiveGoal(string reason, string reasonCode)
    {
        if (ActivePlan != null) EndActivePlan("cancelled", reasonCode, reason);
        if (autonomous != null) EndAutonomous("cancelled", reason);
        if (worldWork is { } work) FinishWorldWork(work, new("cancelled", reasonCode, reason));
        if (craftAndEquip != null) EndCraftAndEquip("cancelled", reason);
        if (woodCollection != null) EndWoodCollection("cancelled", reason);
        ClearGoal();
    }

    private void ClearGoal()
    {
        if (activeGoal != null && unreadGoal?.id == activeGoal.id) unreadGoal = null;
        activeGoal = null;
        workPause = default;
        resumedUntil = 0;
        environmentSince = null;
        modelInputIssued = false;
        modelActionInterrupted = false;
        committedCraft = null;
        craftAndEquip = null;
        localCombat = null;
        goalTarget = null;
        goalHit = null;
        targetLost = retreatStarted = false;
        goalAttackSequence = goalAttackAttempts = goalAttackDirection = 0;
    }

    internal void ClearWorldState()
    {
        CancelGoal("世界已退出", "world_unloaded");
        ResetAssistance();
        companion.ClearDefense();
        lastCombatTarget = null;
        lastHarvest = null;
        holdFireGeneration = -1;
        lastResult = lastResultController = null;
        receivedResult = null;
        lastWoodCollection = null;
        lastCraftAndEquip = null;
        modelWoodResult = null;
        lastPickup = null;
        modelPickup = null;
        planReceipt = null;
        woodReceipt = null;
        craftReceipt = null;
        lastConstruction = null;
        lastWorldWork = null;
        constructionReadyAt = 0;
        ClearChestState();
        ClearGrants();
        lastAutonomous = null;
        lastSurvivalUse = null;
        nextSurvivalCheck = 0;
    }

    internal bool ReportGoal(string id, string status, string detail, bool ack)
    {
        PendingModel? pending = pendingModel is { } next && next.goal.id == id ? next : null;
        Goal? goal = pending?.goal ?? (activeGoal?.id == id ? activeGoal : null);
        if (goal == null)
        {
            if (!ack && (planReceipt is { } plan && plan.Goal.id == id && ReceiptScopeValid(plan.Goal, plan.Until) ||
                modelPickup is { } invocation && invocation.Goal.id == id && PickupReceiptValid(invocation) ||
                woodReceipt is { } wood && wood.Goal.id == id && ReceiptScopeValid(wood.Goal, wood.Until) ||
                craftReceipt is { } craft && craft.Goal.id == id && ReceiptScopeValid(craft.Goal, craft.Until)))
                return true;
            return false;
        }
        if (goal.Intent != null || goal.hostSession.Length == 0 || !HostValid(goal) ||
            !(pending != null ? MatchesPending(pending) : Matches(goal))) return false;
        if (ack)
        {
            if (status == "duplicate") return goal.Acknowledged;
            if (status is not ("accepted" or "rejected" or "stale")) return false;
            if (goal.Acknowledged) return status == "accepted";
            if (status == "accepted") goal.Acknowledged = true;
        }
        if (goal.RecipeRequest != null && !ack)
        {
            if (pending == null && worldWork?.Order is RecipeCraftOrder) return false;
            if (goal.RecipeRequest.Action == CraftingRequest.Query && goal.QueryReply != null)
            {
                detail = goal.QueryReply;
                status = "succeeded";
            }
            else if (pending != null || committedCraft == null)
            {
                if (status == "succeeded") return false;
                detail = goal.RecipeFailure ?? "未收到服务器配方执行结果，未提交制作。";
                status = "failed";
            }
            else
            {
                // The server already announced the transaction. Reports cannot alter that fact.
                receivedResult = (id, goal.Lease);
                ClearGoal();
                return true;
            }
        }
        if (goal.woodAmount != null)
        {
            if (pending == null)
            {
                if (ack || modelWoodResult?.id != id) return false;
                // The server has already reported the actual collection result.
                receivedResult = (id, goal.Lease);
                ClearGoal();
                return true;
            }
            if (!ack && status == "succeeded") return false;
            if (!ack && pending.woodRejection is { } rejection) detail = rejection.reason;
        }
        if (goal.pickupItemType.HasValue && !ack && (pending == null || status == "succeeded"))
            return false;
        if (goal.Plan is { } activePlanning && !ack)
        {
            if (status == "succeeded") return false;
            if (pending != null) EndPendingPlan(pending, "failed", "planning_ended", "宿主未提交可执行计划。");
            else if (activePlanning.Status == "replanning")
                EndActivePlan("failed", "planning_ended", activePlanning.Reason);
            else return false;
            return true;
        }

        if (id == unreadGoal?.id) unreadGoal = null;
        if (!ack) receivedResult = (id, goal.Lease);
        if (!ack || status is "rejected" or "stale")
        {
            if (pending != null) ClearPending();
            else
            {
                StopModelInput();
                ClearGoal();
            }
        }
        detail = CleanBody(detail);
        if (detail.Length > 500) detail = detail[..500];
        string message = ack && status == "accepted" ? "宿主已接单，正在处理。" :
            ack ? $"目标未执行。{detail}" : status switch
            {
                "succeeded" => detail,
                "finished" => $"模型已结束，请以实际行动结果为准。{detail}",
                "interrupted" => $"目标已中断。{detail}",
                "unknown" => $"未能确认游戏是否执行动作。{detail}",
                _ => $"目标未完成。{detail}"
            };
        Probe.NotifyController($"[TPA {id[..Math.Min(id.Length, 6)]}] {message}");
        Mod.Logger.Info($"[TPA-MP] goal={id}, ack={ack}, status={status}");
        return true;
    }

    internal object StatusSnapshot(Request request)
    {
        PendingModel? pending = pendingModel is { } candidate && request.goalId == candidate.goal.id &&
            request.hostSession == candidate.goal.hostSession && MatchesPending(candidate) ? candidate : null;
        return new { id = request.id, ok = true, accepted = true, reply = "Snapshot", state = Snapshot(pending), hostOnline = TryHost(out _) };
    }

    internal Goal? PollGoal(string host) =>
        unreadGoal is { Intent: null } unread && unread.hostSession == host &&
        (pendingModel is { } pending && unread.id == pending.goal.id ? MatchesPending(pending) : Matches(unread) && HostValid(unread))
            ? unread : null;

    internal object ExecuteAction(Request request, string command)
    {
        string id = request.id;
        PendingModel? pending = pendingModel is { } candidate && MatchesPendingRequest(candidate, request) ? candidate : null;
        bool recipeCommand = CraftingRequest.TryParseCommand(command, out var recipeRequest);
        if (survivalUse != null && (pending != null || OwnsModelGoal(request)) &&
            recipeRequest?.Action != CraftingRequest.Query && !(pending != null && command == "/tpa stop"))
            return new { id, ok = true, accepted = false, reply = "正在使用消耗品，请在原生动作结束后重试。",
                state = Snapshot(pending) };
        if (command != "/tpa stop" && recipeRequest?.Action != CraftingRequest.Query &&
            (companion.OwnsDefenseInput(Demo) || companion.OwnsRetreatInput(Demo)) &&
            (pending != null || OwnsModelGoal(request)))
            return new { id, ok = true, accepted = false, reply = "正在自卫，请在原生动作结束后重试。",
                state = Snapshot(pending) };
        if (command == WoodCollectionPolicy.ModelCommand || command.StartsWith(WoodCollectionPolicy.ModelCommand + " ", StringComparison.Ordinal))
            return ExecuteWoodSkill(request, command, pending);

        if (activeGoal?.woodAmount != null && command == "/tpa stop" && OwnsModelGoal(request))
        {
            if (woodCollection != null) EndWoodCollection("cancelled", "模型宿主结束木材任务");
            return new { id, ok = true, accepted = true, reply = "Wood collection input stopped.", state = Snapshot() };
        }
        if (recipeCommand)
            return recipeRequest == null
                ? new { id, ok = true, accepted = false, reply = "配方或制作参数无效。", state = Snapshot(pending) }
                : ExecuteRecipeSkill(request, recipeRequest, pending);

        if (pending is { } next)
        {
            // A failed model call still runs cleanup. Until the first action, that cleanup owns no inputs.
            if (command == "/tpa stop")
                return new { id, ok = true, accepted = true, reply = "Model goal has not taken control.", state = Snapshot(next) };
            if (next.goal.recipeAction != null || next.goal.woodAmount.HasValue || next.goal.pickupItemType.HasValue || next.goal.Plan != null)
                return new { id, ok = true, accepted = false, reply = "该目标仅授权其指定的技能。", state = Snapshot(next) };
            if (next.target == null && !TryMovement(command, out _, out _))
                return new { id, ok = true, accepted = false, reply = "未授权该动作，原任务继续。", state = Snapshot(next) };
            ActivateModelGoal(next.goal, next.target);
        }
        if (!OwnsRequest(request))
            return new { id, ok = true, accepted = false, interrupted = true,
                reply = "Goal ownership expired; no action executed.", state = Snapshot() };
        if ((activeGoal?.recipeAction != null || activeGoal?.woodAmount != null || activeGoal?.pickupItemType != null ||
            activeGoal?.Plan != null) &&
            command != "/tpa stop")
            return new { id, ok = true, accepted = false, reply = "该目标仅授权其指定的技能。", state = Snapshot() };

        try
        {
            string reply = Execute(command);
            if (IsShortModelGoal(activeGoal) && activeGoal is { } running)
            {
                modelInputIssued = Demo.MovementInputActive || Demo.AttackInputActive;
                modelActionInterrupted = false;
                running.Deadline = Environment.TickCount64 + 90_000;
            }
            return new { id, ok = true, accepted = true, reply, state = Snapshot() };
        }
        catch (InvalidOperationException ex)
        {
            return new { id, ok = true, accepted = false, reply = ex.Message, state = Snapshot() };
        }
    }

    private bool MatchesPendingRequest(PendingModel pending, Request request) =>
        pending.goal.Intent == null && ActionsEnabled && request.agentMode == ServerAgentMode &&
        RequestBindsGoal(request, pending.goal) && MatchesPending(pending);

    private object ExecuteWoodSkill(Request request, string command, PendingModel? pending)
    {
        string id = request.id;
        var amountText = command.AsSpan(WoodCollectionPolicy.ModelCommand.Length).Trim();
        if (!int.TryParse(amountText, NumberStyles.None, CultureInfo.InvariantCulture, out int requested) ||
            requested is < 1 or > WoodCollectionPolicy.MaxQuantity)
            return new { id, ok = true, accepted = false,
                reply = $"木材目标须为 1–{WoodCollectionPolicy.MaxQuantity}。", state = Snapshot(pending) };
        return ExecuteWoodSkill(request, requested, pending);
    }

    private object ExecuteWoodSkill(Request request, int requested, PendingModel? pending)
    {
        string id = request.id;
        Goal? goal = pending?.goal ?? (OwnsModelGoal(request) ? activeGoal : null);
        if (goal == null || Demo.Actor is not { } actor || !NativeCombat.IsAuthoritativeActor(actor))
            return new { id, ok = true, accepted = false, interrupted = true,
                reply = "Goal ownership expired; no action executed.", state = Snapshot() };

        if (goal.woodAmount != requested)
            return new { id, ok = true, accepted = false, reply = "当前真人目标未授权该木材数量。", state = Snapshot(pending) };

        WoodCollection.Result? result = WoodResult(goal, pending);
        if (result == null && pending != null)
        {
            if (WoodCollection.AxeSlot(actor) < 0)
            {
                result = new(goal.id, ItemID.Wood, requested, 0, "rejected", "背包没有可用斧头", null);
                pendingModel = pending = pending with { woodRejection = result };
            }
            else
            {
                result = StartCollection(goal, actor, requested, pending: pending).Outcome;
                pending = null;
            }
        }

        if (result == null)
            return new { id, ok = true, accepted = false, reply = "木材任务已停止。", state = Snapshot(pending) };
        string reply = result.status == "running" ? $"正在收集木材（{result.acquired}/{result.requested}）。" : result.reason;
        return new { id, ok = true, accepted = result.accepted, reply, skill = result, state = Snapshot(pending) };
    }

    private WoodCollection.Result? WoodResult(Goal? goal, PendingModel? pending)
    {
        if (goal?.woodAmount == null) return null;
        if (pending != null) return pending.woodRejection;
        var result = woodCollection?.Outcome ?? modelWoodResult;
        return result?.id == goal.id ? result : null;
    }

    private object ExecuteRecipeSkill(Request request, CraftingRequest recipeRequest, PendingModel? pending)
    {
        string id = request.id;
        Goal? goal = pending?.goal ?? ((recipeRequest.Action == CraftingRequest.Query
            ? OwnsModelGoal(request) : OwnsRequest(request)) ? activeGoal : null);
        if (goal == null || Demo.Actor is not { } actor || !NativeCombat.IsAuthoritativeActor(actor))
            return new { id, ok = true, accepted = false, interrupted = true,
                reply = "Goal ownership expired; no action executed.", state = Snapshot() };

        if (recipeRequest.Action == CraftingRequest.Query)
        {
            var query = RegisteredRecipes.Query(actor, recipeRequest.ItemType);
            string description = RegisteredRecipes.Describe(query);
            if (goal.RecipeRequest == recipeRequest) goal.QueryReply = description;
            return new { id, ok = true, accepted = true, reply = description, skill = query, state = Snapshot(pending) };
        }

        if (goal.RecipeRequest != recipeRequest)
        {
            var denied = new RegisteredRecipes.CraftResult(recipeRequest.ItemType, false, false, "not_authorized",
                "当前真人目标未授权制作该物品及产量。");
            return new { id, ok = true, accepted = false, reply = denied.message, skill = denied, state = Snapshot(pending) };
        }

        // One inventory transaction per goal. Repeated requests return the original commit.
        if (pending == null && committedCraft is { } previous)
            return new { id, ok = true, accepted = true, reply = previous.message, skill = previous, state = Snapshot() };
        if (pending == null && worldWork?.Order is RecipeCraftOrder ongoing)
            return RecipeApproachReply(request, ongoing);

        var result = RegisteredRecipes.TryCraft(actor, Demo, recipeRequest.ItemType, recipeRequest.Quantity,
            () => NativeCombat.IsAuthoritativeActor(actor) &&
                (pending != null ? MatchesPendingRequest(pending, request) : OwnsRequest(request)),
            pending == null ? null : () => ActivateModelGoal(pending.goal, pending.target), findStation: true);
        if (RecipeCraftOrder.Prepare(actor, recipeRequest, result.StationPlan) is { } approach)
        {
            if (pending == null) AttachWorldWork(goal, approach, PublishApproachedCraft);
            else StartWorldWork(goal, approach, PublishApproachedCraft, pending);
            return RecipeApproachReply(request, approach);
        }
        if (result.completed)
        {
            committedCraft = result;
            craftReceipt = new(goal, result, Environment.TickCount64 + 90_000);
            goal.Deadline = Environment.TickCount64 + 20_000;
            Remember(result.message);
            Probe.NotifyController(result.message);
        }
        else goal.RecipeFailure = result.message;
        return new { id, ok = true, accepted = result.accepted, reply = result.message, skill = result,
            state = Snapshot(result.completed ? null : pending) };
    }

    private object RecipeApproachReply(Request request, RecipeCraftOrder order) =>
        new { request.id, ok = true, accepted = true, reply = order.Activity, skill = order.Pending, state = Snapshot() };

    private void PublishApproachedCraft(Goal goal, WorldWorkResult result, object evidence)
    {
        var craft = (RegisteredRecipes.CraftResult)evidence;
        craftReceipt = new(goal, craft, Environment.TickCount64 + 90_000);
        Remember(craft.message);
        if (Probe.ControllerValid && goal.controllerToken == Probe.ControllerToken)
            Probe.NotifyController(craft.message);
    }

    private bool OwnsRequest(Request request) => woodCollection == null && pickup == null && localCombat == null && OwnsModelGoal(request);

    private bool OwnsModelGoal(Request request) => ActionsEnabled && request.agentMode == ServerAgentMode && activeGoal != null &&
        activeGoal.hostSession.Length != 0 &&
        RequestBindsGoal(request, activeGoal) && Matches(activeGoal) && HostValid(activeGoal);

    private string Execute(string command)
    {
        if (command == "/tpa stop") { StopModelInput(); return "Input stopped."; }
        if (command == "/tpa retreat")
        {
            if (!IsSlimeGoal || goalHit == null || retreatStarted || Demo.Actor is not { } actor ||
                !NativeCombat.IsAuthoritativeActor(actor))
                throw new InvalidOperationException("退避仅在命中指定蓝史莱姆后可执行一次。");
            if (actor.itemAnimation > 0) throw new InvalidOperationException("请等待当前攻击动画结束后再退避。");
            int toward = ResolveTarget() is { } slime && Math.Abs(slime.Center.X - actor.Center.X) > 4f ?
                Math.Sign(slime.Center.X - actor.Center.X) : goalAttackDirection;
            float retreatX = actor.position.X - 48f * toward;
            if (Math.Abs(retreatX - combatOriginX) > 288f)
                throw new InvalidOperationException("退避终点已超出本次战斗范围。");
            if (!Demo.MoveTo(retreatX, 90, out string message)) throw new InvalidOperationException(message);
            retreatStarted = true;
            Probe.NotifyController("[TPA] 命中后正在退避。");
            return message;
        }
        if (targetLost || goalHit != null) throw new InvalidOperationException("该战斗目标已结束出招。");
        if (command == "/tpa approach")
        {
            if (!Demo.Role.AllowCombat)
                throw new InvalidOperationException("当前角色定位为后勤助手，不允许执行战斗接近动作。");
            if (ResolveTarget() is not { } npc || Demo.Actor is not { } player ||
                !NativeCombat.IsAuthoritativeActor(player) ||
                Math.Abs(IsSlimeGoal ? npc.Bottom.Y - player.Bottom.Y : npc.Center.Y - player.Center.Y) > 24f)
                throw new InvalidOperationException("靠近需要同层的指定目标。");
            float offset = npc.Center.X - player.Center.X;
            float standOff = activeGoal?.attackWeapon == ItemID.WoodenBow ? 96 : 20;
            float step = offset - Math.Clamp(offset, -standOff, standOff);
            if (IsSlimeGoal)
                step = Math.Clamp(step, -96f, 96f);
            float targetX = player.position.X + step;
            if (IsSlimeGoal && Math.Abs(targetX - combatOriginX) > 240f)
                throw new InvalidOperationException("蓝史莱姆已超出本次战斗范围。");
            if (!Demo.MoveTo(targetX, IsSlimeGoal ? 90 : 180, out string message)) throw new InvalidOperationException(message);
            Probe.NotifyController(IsSlimeGoal ? "[TPA] 正在靠近蓝史莱姆。" : "[TPA] 正在靠近傀儡。");
            return message;
        }
        string[] parts = command.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts is ["/tpa", "select", var slotText])
        {
            if (activeGoal?.attackWeapon is not int weapon || Demo.Actor is not { itemAnimation: 0 } player ||
                !NativeCombat.IsAuthoritativeActor(player))
                throw new InvalidOperationException("换装需要有效的战斗目标，且须等待攻击动画结束。");
            if (!int.TryParse(slotText, NumberStyles.None, CultureInfo.InvariantCulture, out int slot) ||
                slot is < 0 or >= 50 || player.inventory[slot].type != weapon ||
                !NativeCombat.IsSupportedServerWeapon(player.inventory[slot]))
                throw new InvalidOperationException($"该槽位没有本目标指定的{WeaponName(weapon)}。");
            if (!Demo.SelectItem(slot)) throw new InvalidOperationException("无法选中该槽位。");
            return $"已选中{WeaponName(weapon)}（槽位 {slot}）。";
        }
        if (parts.Length >= 2 && parts[0] == "/tpa" && parts[1] == "attack")
        {
            if (!Demo.Role.AllowCombat)
                throw new InvalidOperationException("当前角色定位为后勤助手，不允许执行战斗攻击。");
            if (ResolveTarget() is not { } npc || goalAttackAttempts >= 3 ||
                Demo.Actor is not { itemAnimation: 0 } actor || actor.HeldItem.type != activeGoal?.attackWeapon ||
                !NativeCombat.IsSupportedServerWeapon(actor.HeldItem) ||
                !MultiplayerAttackPolicy.TryParseCommand(parts[1..], out string action, out int duration) ||
                !MultiplayerAttackPolicy.TryDirection(action, out int direction))
                throw new InvalidOperationException("攻击需要指定目标、已就绪的指定武器和剩余次数。");
            if (HoldFire && (!protectedNpc.HasValue || protectedNpc == npc.netID ||
                protectedNpc == NPCID.TargetDummy && npc.type == NPCID.TargetDummy))
                throw new InvalidOperationException("当前禁攻限制禁止攻击该目标。");
            float dx = npc.Center.X - actor.Center.X;
            bool bow = NativeCombat.IsWoodenBow(actor.HeldItem);
            if (!bow && IsSlimeGoal && (Math.Abs(actor.position.X - combatOriginX) > 240f ||
                Math.Abs(npc.Bottom.Y - actor.Bottom.Y) > 24f || Math.Abs(dx) > 44f || dx * direction < -4f))
                throw new InvalidOperationException("请根据蓝史莱姆的当前位置调整距离或攻击方向。");
            string? invalid = MultiplayerAttackPolicy.Validate(Probe.ControllerValid, true, !actor.dead,
                NativeCombat.IsAuthoritativeActor(actor), actor.HeldItem.type, direction, duration);
            if (invalid != null) throw new InvalidOperationException(invalid);
            if (bow && !NativeCombat.HasWoodenArrow(actor, actor.HeldItem))
                throw new InvalidOperationException("木弓缺少原生优先选中的木箭。");
            if (bow && (actor.itemTime > 0 || !CanBowShot(actor, npc, direction)))
                throw new InvalidOperationException("请等武器冷却，并确认目标在射击距离内、方向正确且无遮挡。");
            int ticks = bow ? 1 : duration * 60;
            Demo.Attack(direction, ticks, bow ? npc.Center : null,
                bow ? () => ResolveTarget() == npc && CanBowShot(actor, npc, direction) : null);
            goalAttackAttempts++;
            goalAttackSequence = Demo.AttackSequence;
            goalAttackDirection = direction;
            Demo.RecordAttackStart(direction, ticks);
            return $"开始使用{WeaponName(actor.HeldItem.type)}攻击。";
        }
        if (IsSlimeGoal) throw new InvalidOperationException("蓝史莱姆目标使用 approach、attack 和 retreat 控制战斗范围。");
        if (!TryMovement(command, out string side, out double seconds))
            throw new InvalidOperationException("Only /tpa left/right [0-3 seconds] and /tpa stop are supported.");
        Demo.Move(side == "left" ? -1 : 1, (int)Math.Ceiling(seconds * 60));
        Probe.NotifyController($"[TPA] 正在向{(side == "left" ? "左" : "右")}移动，最多 {seconds:F1} 秒。");
        return $"Moving {side} for {seconds:F2}s.";
    }

    private static bool TryMovement(string command, out string side, out double seconds)
    {
        string[] parts = command.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        seconds = 2;
        side = "";
        if (parts.Length is < 2 or > 3 || parts[0] != "/tpa" || parts[1] is not ("left" or "right") ||
            (parts.Length == 3 && !double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out seconds)) ||
            !double.IsFinite(seconds) || seconds <= 0 || seconds > 3)
            return false;
        side = parts[1];
        return true;
    }

    private object? ObserveTarget(NPC? npc)
    {
        if (npc == null || Demo.Actor is not { } actor) return null;
        Vector2 offset = npc.Center - actor.Center;
        return new { slot = npc.whoAmI, x = npc.Center.X, y = npc.Center.Y,
            dx = offset.X, dy = offset.Y, groundDy = npc.Bottom.Y - actor.Bottom.Y,
            velocityX = npc.velocity.X, velocityY = npc.velocity.Y, life = npc.life, distancePixels = offset.Length() };
    }

    private static bool CanBowShot(Player actor, NPC target, int direction) =>
        LocalCombat.CanAimAt(actor, target, actor.HeldItem.type, direction);

    private object Snapshot(PendingModel? pending = null)
    {
        Goal? goal = pending?.goal ?? activeGoal;
        CombatTarget? target = pending == null ? goalTarget : pending.target;
        NPC? npc = pending == null ? ResolveTarget() :
            target is { Npc: { active: true } pendingNpc } && MatchesTarget(target, pendingNpc) ? pendingNpc : null;
        return new
        {
        agentMode = ServerAgentMode,
        netMode = Main.netMode,
        worldSession = ModContent.GetInstance<WorldSession>().Id,
        tick = Main.GameUpdateCount,
        stopRevision = pending?.goal.stopRevision ?? Demo.StopRevision,
        gameMenu = Main.gameMenu,
        paused = Main.gamePaused,
        focused = (bool?)null,
        player = (object?)null,
        controllerSlot = Probe.ControllerSlot,
        controllerToken = Probe.ControllerToken,
        goalId = goal?.id,
        hostSession = goal?.hostSession,
        recipeAction = goal?.recipeAction,
        woodAmount = goal?.woodAmount,
        pickupItemType = goal?.pickupItemType,
        skillProtocol = SkillProtocolVersion,
        planAuthorization = goal?.planAuthorization,
        woodSkill = WoodResult(goal, pending),
        woodSkillResult = modelWoodResult,
        goalAcknowledged = goal?.Acknowledged,
        craftResult = pending == null ? committedCraft : null,
        attackTargetSlot = goal?.attackTargetSlot,
        attackTargetKind = target == null ? null : target.Type == NPCID.BlueSlime ? "slime" : "dummy",
        attackWeapon = goal?.attackWeapon,
        attackHit = pending == null ? goalHit : null,
        attackTarget = ObserveTarget(npc),
        activity = Activity,
        role = new
        {
            mode = Demo.Role.ModeKey,
            label = Demo.Role.DisplayName,
            allowCombat = Demo.Role.AllowCombat,
            countInDifficultyScaling = Demo.Role.CountInDifficultyScaling,
            switchBlocked = CompanionDifficultyScaling.GetModeSwitchBlockReason(Demo.Actor, Demo) != null
        },
        inputOwner = InputOwner,
        decision = DecisionSnapshot(),
        modelInputActive = pending == null && ModelInputActive,
        modelActionInterrupted = pending == null && modelActionInterrupted,
        worldWork = worldWork?.Snapshot(workPause),
        lastWorldWork,
        survivalUse = lastSurvivalUse,
        survival = SurvivalState(Demo.Actor),
        companionStatus = CompanionStatus,
        companionMovement = CompanionMovement,
        companionDefense = CompanionDefense,
        woodCollection = woodCollection?.Snapshot() ?? lastWoodCollection,
        craftAndEquip = craftAndEquip?.Snapshot() ?? lastCraftAndEquip,
        construction = building?.Evidence(new("running", "building", building.Activity)) ?? construction?.Snapshot() ?? lastConstruction,
        autonomousCraft = autonomous?.Snapshot() ?? lastAutonomous,
        pickup = pickup?.Snapshot() ?? lastPickup,
        actorProfileId = ModContent.GetInstance<MultiplayerProfile>().ActorId,
        actor = ModContent.GetInstance<DemoPlayerSystem>().Snapshot()
        };
    }

    internal sealed record Request(string id, string command, long? expectedStopRevision = null,
        string? agentMode = null, string? worldSession = null, int? actorGeneration = null,
        string? controllerToken = null, string? goalId = null, string? hostSession = null);
    internal sealed record Goal(string id, string text, string agentMode, long stopRevision, string worldSession,
        int actorSlot, int actorGeneration, string controllerToken, string hostSession, int? attackTargetSlot, int? attackWeapon,
        [property: JsonIgnore] CraftingRequest? RecipeRequest, int? woodAmount)
    {
        internal long Lease { get; init; }
        public int? pickupItemType { get; init; }
        internal AssistPermit? Assistance { get; init; }
        internal PlanRun? Plan { get; init; }
        internal IntentRun? Intent { get; init; }
        public PlanGrant? planAuthorization => Plan?.Grant;
        internal System.Collections.Generic.Dictionary<string, ObservedDrop>? DropReferences { get; set; }
        internal bool Acknowledged { get; set; }
        internal string? QueryReply { get; set; }
        internal string? RecipeFailure { get; set; }
        internal long Deadline { get; set; } = Environment.TickCount64 + 90_000;
        public string? recipeAction => RecipeRequest?.Command;
    }
    internal sealed record PendingModel(Goal goal, CombatTarget? target, long baseRevision, WoodCollection.Result? woodRejection = null);
    internal sealed record CombatTarget(int Slot, NPC Npc, int Type, object? SpawnIdentity, float TileX, float TileY);
}
