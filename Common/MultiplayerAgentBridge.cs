using System;
using System.IO;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace TerrariaPlayerAgent.Common;

// The default bridge is read-only; goal-bound actions require a separate opt-in.
// Clients must never consume it; only the authoritative server answers.
public sealed class MultiplayerAgentBridge : ModSystem
{
    public const string ServerAgentMode = "multiplayer_server";
    private int pollTicks;
    private string directory = "";
    private WindowsAgentPipe? pipe;
    private readonly AgentHostLease hostLease = new();
    private Goal? unreadGoal;
    private PendingModel? pendingModel;
    private Goal? activeGoal;
    private string? latestGoalId;
    private CombatTarget? goalTarget;
    private LocalCombat? localCombat;
    private (CombatTarget Target, int Generation, string Controller)? lastCombatTarget;
    private object? goalHit;
    private bool targetLost, retreatStarted;
    private int goalAttackSequence, goalAttackAttempts, goalAttackDirection;
    private float combatOriginX;
    private readonly MultiplayerCompanion companion = new();
    private WoodCollection? woodCollection;
    private (SurfaceMining Area, int Generation, string Controller)? lastMining;
    private MultiplayerPickup? pickup;
    private object? lastPickup;
    private Conversation? conversation;
    private long nextChatAt, nextDangerAt;
    private int dangerGeneration = -1;
    private bool lowLifeReported;
    private object? lastWoodCollection;
    private DemoPlayerSystem Demo => ModContent.GetInstance<DemoPlayerSystem>();
    private MultiplayerProbe Probe => ModContent.GetInstance<MultiplayerProbe>();
    internal bool Enabled => Program.LaunchParameters.ContainsKey("-tpatest") ||
        Environment.GetEnvironmentVariable("TPA_MP_READONLY_BRIDGE") == "1";
    internal bool ActionsEnabled => Enabled && Environment.GetEnvironmentVariable("TPA_MP_AGENT") == "1";
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public override void OnModLoad()
    {
        if (!Enabled) return;
        directory = Path.Combine(Main.SavePath, "TPA");
        Directory.CreateDirectory(directory);
    }

    public override void PostUpdateEverything()
    {
        if (directory.Length == 0) return;
        if (Main.netMode != NetmodeID.Server || !OperatingSystem.IsWindows()) return;
        if (pipe == null)
        {
            string name = WindowsAgentPipe.NameFor(directory);
            pipe = new WindowsAgentPipe(name);
            Mod.Logger.Info($"[TPA-MP] pipe={name}");
        }
        if (++pollTicks % 3 != 0) return;
        pipe.Dispatch(ProcessRequest);
        if (pendingModel is { } pending && !MatchesPending(pending))
        {
            bool stillOwnsRequest = pending.baseRevision == Demo.StopRevision && MatchesIdentity(pending.goal);
            ClearPending();
            if (stillOwnsRequest) Probe.NotifyController("[TPA] 模型宿主已离线或会话已变化，未执行新目标。");
        }
        if (activeGoal is { } goal)
        {
            bool sameIdentity = Matches(goal);
            bool hostLost = goal.hostSession.Length != 0 && (!TryHost(out string session) || session != goal.hostSession);
            if (!sameIdentity || hostLost)
            {
                bool reportedByTask = woodCollection != null || pickup != null;
                CancelGoal(sameIdentity ? "模型宿主已离线或会话已变化" :
                    Demo.Actor is { dead: true } ? "AI 已死亡" : "AI、控制者或世界已变化");
                Demo.RequestStop();
                if (!reportedByTask) Probe.NotifyController(sameIdentity ? "目标已取消：宿主已离线。" :
                    "目标已取消：AI、控制者或世界已变化。");
            }
        }
        if (localCombat == null && goalTarget != null && goalHit == null && !targetLost && ResolveTarget() == null)
        {
            targetLost = true;
            Demo.Stop();
        }
        bool foreground = activeGoal != null || ModContent.GetInstance<MultiplayerGoalAcceptance>().Running;
        if (!companion.TryDefend(Demo, Probe, ActionsEnabled && !foreground)) companion.Update(Demo, Probe);
        UpdateConversation();
        if (woodCollection is { } collection)
        {
            if (collection.Complete) EndWoodCollection("succeeded", collection.CompletionReason);
            else if (collection.Advance(Demo, ModContent.GetInstance<NativeMining>()) is { } failure)
                EndWoodCollection("failed", failure);
        }
        if (pickup?.Advance(Demo) is { } pickupResult)
            EndPickup(pickupResult);
        if (localCombat is { } combat && activeGoal is { } fight &&
            combat.Advance(Demo, ResolveTarget()) is { } result)
        {
            Demo.Stop();
            ClearGoal();
            Probe.NotifyController($"[TPA {fight.id[..6]}] {result}");
            Mod.Logger.Info($"[TPA-MP] LocalCombat id={fight.id}, hits={combat.HitCount}, result={result}");
        }
    }

    private string WorldId => ModContent.GetInstance<WorldSession>().Id;
    internal string AcceptanceDirectory => directory;
    internal string? CurrentGoalId => activeGoal?.id;
    internal string? CompanionStatus => ActionsEnabled ? companion.Status : null;
    internal string CompanionDefense => companion.DefenseDecision;
    internal string CompanionMovement => companion.MovementDecision;
    internal string? ResourceProgress => woodCollection?.Progress;
    internal string? PickupProgress => pickup?.Progress;
    internal void StopGoal() { Demo.RequestStop(); CancelGoal("收到停止或同行指令"); }

    internal string QueueChat(int sender, string text)
    {
        if (!ActionsEnabled || !Probe.ControllerValid || Probe.ControllerSlot != sender ||
            Demo.Actor is not { } actor || !NativeCombat.IsAuthoritativeActor(actor))
            return "[TPA] 对话仅对当前 AI 控制者开放。";
        text = text.Trim();
        if (text.Length is < 1 or > 300) return "[TPA] 对话长度为 1–300 字。";
        string question = MultiplayerLocalGoals.Normalize(text);
        if ((question is "你背包里有什么" or "背包" or "查看背包" ||
            question.StartsWith("你有多少", StringComparison.Ordinal) || question.StartsWith("有多少", StringComparison.Ordinal)) &&
            MultiplayerInventory.TryHandle(question, actor, Main.player[sender], Demo, StopGoal, out string inventory))
            return inventory;
        if (question is "你现在在做什么" or "你现在怎么样" or "状态")
            return $"[TPA] 生命 {actor.statLife}/{actor.statLifeMax2}。" +
                (PickupProgress is { } pickingUp ? $"{pickingUp}。" : ResourceProgress is { } progress ? $"采集进度 {progress}。" :
                    $"同行状态 {companion.Status}。");
        if (!TryHost(out string hostSession)) return "[TPA] 对话宿主未联机。";
        long now = Environment.TickCount64;
        if (conversation != null || now < nextChatAt) return "[TPA] 请稍后再发一条对话。";
        conversation = new Conversation(Guid.NewGuid().ToString("N"), text, WorldId, Demo.ActorGeneration,
            Probe.ControllerToken!, hostSession, now + 20_000);
        nextChatAt = now + 5000;
        Mod.Logger.Info($"[TPA-MP] Conversation queued id={conversation.id}");
        return "[TPA] 已收到对话。";
    }

    private bool MatchesConversationOwner(Conversation current) => Probe.ControllerValid &&
        current.world == WorldId && current.generation == Demo.ActorGeneration &&
        current.controller == Probe.ControllerToken && Demo.Actor is { } actor &&
        NativeCombat.IsAuthoritativeActor(actor);

    private bool MatchesConversation(Conversation current) => MatchesConversationOwner(current) &&
        TryHost(out string host) && host == current.host;

    private void UpdateConversation()
    {
        long now = Environment.TickCount64;
        if (conversation is { } current)
        {
            if (!MatchesConversation(current))
            {
                conversation = null;
                if (MatchesConversationOwner(current)) Probe.NotifyController("[TPA] 对话宿主已离线或会话已变化。");
            }
            else if (now >= current.deadline)
            {
                conversation = null;
                Probe.NotifyController("[TPA] 对话超时。");
            }
        }
        if (!ActionsEnabled || !Probe.ControllerValid || Demo.Actor is not { active: true, dead: false } player) return;
        if (dangerGeneration != Demo.ActorGeneration)
        {
            dangerGeneration = Demo.ActorGeneration;
            lowLifeReported = false;
            nextDangerAt = 0;
        }
        if (player.statLife * 2 > player.statLifeMax2) lowLifeReported = false;
        if (lowLifeReported || now < nextDangerAt || player.statLife * 4 > player.statLifeMax2) return;
        lowLifeReported = true;
        nextDangerAt = now + 10_000;
        Probe.NotifyController($"[TPA] 我的生命只剩 {player.statLife}/{player.statLifeMax2}。");
    }

    internal bool QueueGoal(int sender, string text, out string message)
    {
        message = "Goal entry requires play.ps1 -MultiplayerAgent.";
        if (!ActionsEnabled || directory.Length == 0 || Main.netMode != NetmodeID.Server) return false;
        message = "Only the current AI controller can submit a goal.";
        if (!Probe.ControllerValid || Probe.ControllerSlot != sender) return false;
        message = "Prepare a living AI and a goal of 1-500 characters.";
        text = text.Trim();
        if (text.Length is < 1 or > 500 || Demo.Actor is not { } actor ||
            !NativeCombat.IsAuthoritativeActor(actor)) return false;
        string normalized = MultiplayerLocalGoals.Normalize(text);
        if (MultiplayerInventory.TryHandle(normalized, actor, Main.player[sender], Demo, StopGoal, out message))
            return true;
        if (normalized == "附近掉落物")
        {
            message = MultiplayerPickup.DescribeNearby(actor);
            return true;
        }
        if (normalized is "木剑配方" or "查询木剑配方" or "木剑怎么做")
        {
            message = WoodenSwordRecipe.Describe(actor);
            return true;
        }
        if (normalized is "制作木剑" or "做一把木剑" or "帮我制作木剑" or "做木剑" or "造一把木剑")
        {
            long revision = Demo.StopRevision;
            return WoodenSwordRecipe.TryCraft(actor, Demo, () => Probe.ControllerValid && Probe.ControllerSlot == sender &&
                Demo.StopRevision == revision && NativeCombat.IsAuthoritativeActor(actor), StopGoal, out message);
        }
        MultiplayerLocalGoal? localGoal = MultiplayerLocalGoals.Parse(text);
        if (localGoal == MultiplayerLocalGoal.Stop)
        {
            StopFromPlayer();
            message = "[TPA] 已停止行动，原地等候。";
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
            message = companion.Start(command, Demo, Probe.ControllerToken!);
            return true;
        }
        int? woodAmount = WoodCollectionPolicy.Parse(normalized);
        Point feet = actor.Bottom.ToTileCoordinates();
        SurfaceMining? mining;
        bool resumeMining = normalized is "继续挖" or "继续挖掘" or "继续采集" or "接着挖" or "继续往下挖" or "再挖一次";
        if (resumeMining)
        {
            if (woodCollection is { } currentCollection && normalized is not ("继续往下挖" or "再挖一次"))
            {
                message = $"[TPA] 正在采集，进度 {currentCollection.Progress}。";
                return true;
            }
            if (lastMining is not { } previous || previous.Generation != Demo.ActorGeneration || previous.Controller != Probe.ControllerToken)
            {
                message = "[TPA] 没有可继续的挖掘任务，请先指定资源或说「向下挖」。";
                return false;
            }
            mining = previous.Area with { Center = feet };
            if (normalized == "继续往下挖") mining = mining with { Downward = true, DepthTarget = 3 };
            if (normalized == "再挖一次") mining = mining with { Quantity = 1, DepthTarget = 0 };
        }
        else mining = woodAmount.HasValue ? null : SurfaceMining.Parse(normalized, feet);
        if (mining != null)
        {
            if (mining.DepthTarget > 8)
            {
                message = "[TPA] 单次向下挖最多 8 层。";
                return false;
            }
            if (mining.Quantity is < 1 or > 80)
            {
                message = "[TPA] 浅层采集数量为 1–80。";
                return false;
            }
            if (mining.ItemType == 0)
            {
                message = mining.Name == "附近资源" ? "[TPA] 附近没有找到符合条件的可挖资源。" :
                    $"[TPA] 无法识别采集资源「{mining.Name}」。";
                return false;
            }
            if (WoodCollection.PickaxeSlot(actor) < 0)
            {
                message = "[TPA] 背包没有可用的镐。";
                return false;
            }
        }
        int pickupSlot = MultiplayerPickup.Resolve(actor, normalized);
        bool pickupRequested = pickupSlot != -3;
        if (pickupRequested && pickupSlot < 0)
        {
            message = pickupSlot == -2 ? "[TPA] 附近有多个匹配的掉落物，请说物品名或走近你要捡的那一堆。" :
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
            message = $"[TPA] {unsupported}";
            return false;
        }
        CombatTarget? target = null;
        int? weapon = null;
        bool wantsDummy = text.Contains("傀儡") || text.Contains("假人");
        bool wantsSlime = text.Contains("史莱姆");
        bool repeat = normalized is "再次攻击" or "再攻击一次" or "再打一次" or "再射一次" or "继续攻击" or "继续打" or "攻击";
        bool attack = text.Contains("攻击") || text.Contains("打中") || text.Contains("击中") || text.Contains("命中") ||
            text.Contains("射") || text.Contains("消灭") || text.Contains("打死") || text.Contains("击败") ||
            (wantsDummy || wantsSlime) && (text.Contains("打") || text.Contains("刺") || text.Contains("杀"));
        if (!pickupRequested && !woodAmount.HasValue && mining == null && (attack || repeat))
        {
            if (wantsDummy && wantsSlime)
            {
                message = "每个战斗目标只能指定一个傀儡或一只蓝史莱姆。";
                return false;
            }
            int equipped = NativeCombat.IsSupportedServerWeapon(actor.HeldItem) ? actor.HeldItem.type :
                actor.inventory.Take(50).FirstOrDefault(item => NativeCombat.IsSupportedServerWeapon(item) &&
                    (!NativeCombat.IsWoodenBow(item) || NativeCombat.HasWoodenArrow(actor, item)))?.type ?? ItemID.None;
            weapon = MultiplayerAttackPolicy.ResolveGoalWeapon(text, equipped);
            if (weapon == 0)
            {
                message = "请指定铜短剑、木剑、铁阔剑或木弓，或持有其中一件后再下令。";
                return false;
            }
            if (!actor.inventory.Take(50).Any(item => item.type == weapon && NativeCombat.IsSupportedServerWeapon(item)))
            {
                message = $"AI 背包里没有可用的{WeaponName(weapon.Value)}。";
                return false;
            }
            if (weapon == ItemID.WoodenBow && !actor.inventory.Take(50)
                .Any(item => NativeCombat.IsWoodenBow(item) && NativeCombat.HasWoodenArrow(actor, item)))
            {
                message = "木弓任务需要 AI 背包中有原生优先选中的木箭。";
                return false;
            }
            bool blue = text.Contains("蓝史莱姆") || text.Contains("蓝色史莱姆");
            int range = wantsDummy ? 480 : 240;
            NPC? npc;
            if (repeat)
            {
                var previous = goalTarget ?? (lastCombatTarget is { } saved && saved.Generation == Demo.ActorGeneration &&
                    saved.Controller == Probe.ControllerToken ? saved.Target : null);
                npc = previous is { } bound && Main.npc[bound.Slot] is { active: true, life: > 0 } old &&
                    actor.WithinRange(old.Center, bound.Type == NPCID.TargetDummy ? 480 : 240) && MatchesTarget(bound, old) ? old : null;
            }
            else
                npc = Main.npc.Where(n => n.active && n.life > 0 && actor.WithinRange(n.Center, range) &&
                    (wantsDummy ? n.type == NPCID.TargetDummy : LocalCombat.IsHostile(n) &&
                     (blue ? n.netID == NPCID.BlueSlime : wantsSlime ? n.FullName.Contains("史莱姆") :
                      normalized.Contains("附近的怪") || normalized.Contains("这只怪") || normalized.Contains("敌怪") ||
                      n.FullName.Length > 0 && text.Contains(n.FullName, StringComparison.OrdinalIgnoreCase))))
                    .OrderBy(n => Vector2.DistanceSquared(n.Center, actor.Center)).ThenBy(n => n.whoAmI).FirstOrDefault();
            if (npc == null)
            {
                message = repeat ? "[TPA] 上一次攻击目标已失效或超出范围，请重新指定。" : wantsDummy ?
                    "[TPA] AI 周围 480 像素内没有已激活的傀儡。" : "[TPA] AI 周围没有找到你指定的敌怪。";
                return false;
            }
            target = new CombatTarget(npc.whoAmI, npc, npc.type, npc.GetGlobalNPC<CombatHitProbe>().SpawnIdentity, npc.ai[0], npc.ai[1]);
        }
        bool local = pickupRequested || woodAmount.HasValue || mining != null || target != null;
        string hostSession = "";
        if (!local && !TryHost(out hostSession))
        {
            message = "[TPA] 外部模型宿主离线。请启动 run-agent.ps1 -HostMode；本地跟随、拾取和采集仍可使用。";
            return false;
        }
        var goal = new Goal(Guid.NewGuid().ToString("N"), text, ServerAgentMode, Demo.StopRevision + 1,
            WorldId, Demo.ActorGeneration, Probe.ControllerToken!, hostSession, target?.Slot, weapon);
        if (pickupSlot >= 0)
        {
            StopGoal();
            pickup = new MultiplayerPickup(goal.id, actor, pickupSlot);
            activeGoal = goal;
            message = $"[TPA {goal.id[..6]}] 已接收拾取目标，地面槽位 {pickupSlot}。";
            Mod.Logger.Info($"[TPA-MP] Pickup {JsonSerializer.Serialize(pickup.Snapshot())}");
            return true;
        }
        if ((woodAmount ?? mining?.Quantity) is int requested)
        {
            CancelGoal();
            Demo.RequestStop();
            woodCollection = new WoodCollection(goal.id, actor, requested, mining);
            activeGoal = goal;
            if (mining != null) lastMining = (mining, goal.actorGeneration, goal.controllerToken);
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
            localCombat = new LocalCombat(actor, target.Npc, combatWeapon, normalized, repeat);
            message = $"[TPA {goal.id[..6]}] 正在用{WeaponName(combatWeapon)}对付 {target.Npc.FullName}。";
            return true;
        }
        if (companion.Active || woodCollection != null || pickup != null)
            pendingModel = new PendingModel(goal, target, Demo.StopRevision);
        else
            ActivateModelGoal(goal, target);
        unreadGoal = goal;
        if (target != null)
            Mod.Logger.Info($"[TPA-MP] goal={goal.id}, npc={target.Slot}, type={target.Type}, weapon={weapon}, distance={Vector2.Distance(actor.Center, target.Npc.Center):F1}px");
        message = $"[TPA {goal.id[..6]}] 目标已提交，等待宿主接单。";
        return true;
    }

    internal void StopFromPlayer()
    {
        StopGoal();
        companion.SuspendPursuit();
    }

    private void ActivateModelGoal(Goal goal, CombatTarget? target)
    {
        CancelGoal();
        Demo.RequestStop();
        activeGoal = goal;
        goalTarget = target;
        combatOriginX = Demo.Actor!.position.X;
        latestGoalId = goal.id;
    }

    private bool TryHost(out string hostSession)
    {
        hostSession = hostLease.Current(Environment.TickCount64) ?? "";
        return hostSession.Length != 0;
    }

    private bool Matches(Goal goal) => MatchesIdentity(goal) && goal.stopRevision == Demo.StopRevision;

    private bool MatchesIdentity(Goal goal) => Probe.ControllerValid && Demo.Actor is { active: true, dead: false } &&
        goal.worldSession == WorldId && goal.actorGeneration == Demo.ActorGeneration &&
        goal.controllerToken == Probe.ControllerToken;

    private bool MatchesPending(PendingModel pending) =>
        pending.baseRevision == Demo.StopRevision && MatchesIdentity(pending.goal) &&
        TryHost(out string session) && session == pending.goal.hostSession;

    private void ClearPending()
    {
        if (pendingModel != null && unreadGoal?.id == pendingModel.goal.id) unreadGoal = null;
        pendingModel = null;
    }

    private bool IsSlimeGoal => goalTarget?.Type == NPCID.BlueSlime;

    private static string WeaponName(int type) => type switch
    {
        ItemID.CopperShortsword => "铜短剑",
        ItemID.WoodenSword => "木剑",
        ItemID.WoodenBow => "木弓",
        _ => "铁阔剑"
    };

    private bool IsBoundTarget(NPC npc) => !targetLost && goalTarget is { } target &&
        MatchesTarget(target, npc);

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
        if (activeGoal is { } goal && Matches(goal)) woodCollection?.TrackDrop(item, source);
    }

    internal void ObserveWoodStack(Item destination, Item source, int quantity)
    {
        if (woodCollection is { } collection && collection.ItemType == source.type)
            collection.TrackStack(destination, source, quantity);
    }

    internal WoodCollection? TrackWoodPickup(Player player, Item item, int stack) =>
        woodCollection is { } collection && collection.ItemType == item.type && ReferenceEquals(collection.Actor, player) &&
        activeGoal is { } goal && Matches(goal) && collection.Tracks(item, stack) ? collection : null;

    internal MultiplayerPickup? TrackPickup(Player player, Item item, int slot) =>
        activeGoal is { } goal && Matches(goal) && pickup?.Tracks(player, item, slot) == true ? pickup : null;

    private void EndWoodCollection(string outcome, string reason)
    {
        if (woodCollection is not { } collection) return;
        if (collection.ResumeMining is { } remainder && activeGoal is { } previous && MatchesIdentity(previous))
            lastMining = (remainder, previous.actorGeneration, previous.controllerToken);
        woodCollection = null;
        ClearGoal();
        if (ReferenceEquals(Demo.Actor, collection.Actor) && NativeCombat.IsAuthoritativeActor(collection.Actor))
            Demo.Stop();
        collection.Finish(outcome, reason);
        lastWoodCollection = collection.Snapshot();
        Mod.Logger.Info($"[TPA-MP] WoodCollection {JsonSerializer.Serialize(lastWoodCollection)}");
        Probe.NotifyController($"[TPA] 已收集 {collection.Progress}。{reason}。");
    }

    private void EndPickup(string reason, bool cancelled = false)
    {
        if (pickup is not { } task) return;
        pickup = null;
        ClearGoal();
        if (ReferenceEquals(Demo.Actor, task.Actor) && NativeCombat.IsAuthoritativeActor(task.Actor)) Demo.Stop();
        task.Finish(reason, cancelled);
        lastPickup = task.Snapshot();
        Mod.Logger.Info($"[TPA-MP] Pickup {JsonSerializer.Serialize(lastPickup)}");
        Probe.NotifyController(cancelled ? $"[TPA] 拾取取消：{reason}。{task.Progress}。" : $"[TPA] {reason}");
    }

    internal void CancelGoal(string reason = "目标已替换或取消")
    {
        companion.Clear();
        ClearPending();
        if (woodCollection != null) EndWoodCollection("cancelled", reason);
        if (pickup != null) EndPickup(reason, cancelled: true);
        ClearGoal();
    }

    private void ClearGoal()
    {
        if (activeGoal != null && unreadGoal?.id == activeGoal.id) unreadGoal = null;
        activeGoal = null;
        localCombat = null;
        latestGoalId = null;
        goalTarget = null;
        goalHit = null;
        targetLost = retreatStarted = false;
        goalAttackSequence = goalAttackAttempts = goalAttackDirection = 0;
    }

    public override void OnWorldUnload()
    {
        CancelGoal("世界已退出");
        companion.ClearDefense();
        lastCombatTarget = null;
        lastMining = null;
        lastWoodCollection = null;
        lastPickup = null;
        conversation = null;
        nextChatAt = 0;
        hostLease.Clear();
        ClosePipe();
    }

    public override void Unload() => ClosePipe();

    private void ClosePipe()
    {
        if (OperatingSystem.IsWindows()) pipe?.Dispose();
        pipe = null;
    }

    private static string Text(JsonElement root, string key) => root.ValueKind == JsonValueKind.Object &&
        root.TryGetProperty(key, out var value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

    private void ReportGoal(JsonElement root, bool ack)
    {
        string id = Text(root, "goalId"), status = Text(root, "status");
        if (id == unreadGoal?.id) unreadGoal = null;
        ModContent.GetInstance<MultiplayerGoalAcceptance>().Observe(id, ack, status);
        bool isPending = pendingModel?.goal.id == id;
        if ((!isPending && id != latestGoalId) || !Probe.ControllerValid) return;
        if (!ack || status is "rejected" or "stale")
        {
            if (isPending) ClearPending();
            else
            {
                Demo.Stop();
                ClearGoal();
            }
        }
        string detail = Text(root, ack ? "reason" : "summary");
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
    }

    private object ProcessRequest(JsonElement root)
    {
        var request = root.Deserialize<Request>() ?? throw new InvalidDataException("Empty request.");
        string id = request.id;
        if (!Guid.TryParse(id, out _) || request.command is not { Length: <= 700 } ||
            request.agentMode != ServerAgentMode)
            throw new InvalidDataException("Invalid multiplayer Agent request.");

        string command = request.command.Trim();
        if (command == "status")
        {
            PendingModel? pending = pendingModel is { } candidate && request.goalId == candidate.goal.id &&
                request.hostSession == candidate.goal.hostSession && MatchesPending(candidate) ? candidate : null;
            return new { id, ok = true, accepted = true, reply = "Snapshot", state = Snapshot(pending), hostOnline = TryHost(out _) };
        }
        if (!ActionsEnabled) throw new InvalidOperationException("Read-only mode; only status is allowed.");
        if (command == "host-heartbeat")
        {
            bool accepted = hostLease.Renew(request.hostSession, Environment.TickCount64);
            return new { id, ok = true, accepted,
                reply = accepted ? "Heartbeat accepted." : "Another Agent host is online or the session is invalid." };
        }
        if (command == "host-disconnect")
        {
            hostLease.Disconnect(request.hostSession);
            return new { id, ok = true, accepted = true };
        }
        if (command is "chat-poll" or "chat-result")
        {
            if (conversation is not { } current || current.host != request.hostSession ||
                current.deadline <= Environment.TickCount64 || !MatchesConversation(current))
                return new { id, ok = true, accepted = false };
            if (command == "chat-poll")
            {
                if (current.claimed) return new { id, ok = true, accepted = false };
                conversation = current with { claimed = true };
                return new { id, ok = true, accepted = true, chat = new { current.id, current.text } };
            }
            if (!current.claimed || Text(root, "chatId") != current.id)
                return new { id, ok = true, accepted = false };
            conversation = null;
            string summary = Text(root, "summary").Replace('\r', ' ').Replace('\n', ' ').Trim();
            if (summary.Length > 300) summary = summary[..300];
            Probe.NotifyController(summary.Length == 0 ? "[TPA] 对话暂时不可用。" : $"[TPA 对话] {summary}");
            Mod.Logger.Info($"[TPA-MP] Conversation reply id={current.id}, hasText={summary.Length != 0}");
            return new { id, ok = true, accepted = true };
        }
        if (command is "host-poll" or "goal-ack" or "goal-result")
        {
            if (!TryHost(out string current) || request.hostSession != current)
                return new { id, ok = true, accepted = false, reply = "Agent host session is not active." };
            if (command == "host-poll")
            {
                if (unreadGoal is not { } unread || unread.hostSession != current ||
                    !(pendingModel is { } pending && unread.id == pending.goal.id ? MatchesPending(pending) : Matches(unread)))
                    return new { id, ok = true, accepted = true, goal = (Goal?)null };
                return new { id, ok = true, accepted = true, goal = unread };
            }
            if (!Guid.TryParse(request.goalId, out _)) throw new InvalidDataException("Invalid goal id.");
            ReportGoal(root, command == "goal-ack");
            return new { id, ok = true, accepted = true };
        }
        if (command == "test-goals" && activeGoal == null && pendingModel == null && !companion.Active &&
            Probe.ControllerValid && request.controllerToken == Probe.ControllerToken && request.worldSession == WorldId &&
            request.actorGeneration == Demo.ActorGeneration && request.expectedStopRevision == Demo.StopRevision)
        {
            string testId = ModContent.GetInstance<MultiplayerGoalAcceptance>().Start();
            return new { id, ok = true, accepted = true, reply = "Acceptance started", testId };
        }
        if (pendingModel is { } next && request.goalId == next.goal.id && MatchesPending(next) &&
            request.expectedStopRevision == next.goal.stopRevision && request.worldSession == next.goal.worldSession &&
            request.actorGeneration == next.goal.actorGeneration && request.controllerToken == next.goal.controllerToken &&
            request.hostSession == next.goal.hostSession)
        {
            // A failed model call still runs cleanup. Until the first action, that cleanup owns no inputs.
            if (command == "/tpa stop")
                return new { id, ok = true, accepted = true, reply = "Model goal has not taken control.", state = Snapshot(next) };
            ActivateModelGoal(next.goal, next.target);
        }
        if (!OwnsRequest(request))
            return new { id, ok = true, accepted = false, interrupted = true,
                reply = "Goal ownership expired; no action executed.", state = Snapshot() };

        try
        {
            string reply = Execute(command);
            return new { id, ok = true, accepted = true, reply, state = Snapshot() };
        }
        catch (InvalidOperationException ex)
        {
            return new { id, ok = true, accepted = false, reply = ex.Message, state = Snapshot() };
        }
    }

    private bool OwnsRequest(Request request) => ActionsEnabled && request.agentMode == ServerAgentMode && activeGoal != null &&
        woodCollection == null && pickup == null && localCombat == null && activeGoal.hostSession.Length != 0 &&
        Matches(activeGoal) && request.expectedStopRevision == Demo.StopRevision && request.worldSession == WorldId &&
        request.actorGeneration == Demo.ActorGeneration && request.controllerToken == Probe.ControllerToken &&
        request.goalId == activeGoal.id && request.hostSession == activeGoal.hostSession &&
        TryHost(out string hostSession) && hostSession == activeGoal.hostSession;

    private string Execute(string command)
    {
        if (command == "/tpa stop") { Demo.Stop(); return "Input stopped."; }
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
            if (ResolveTarget() is not { } npc || goalAttackAttempts >= 3 ||
                Demo.Actor is not { itemAnimation: 0 } actor || actor.HeldItem.type != activeGoal?.attackWeapon ||
                !NativeCombat.IsSupportedServerWeapon(actor.HeldItem) ||
                !MultiplayerAttackPolicy.TryParseCommand(parts[1..], out string action, out int duration) ||
                !MultiplayerAttackPolicy.TryDirection(action, out int direction))
                throw new InvalidOperationException("攻击需要指定目标、已就绪的指定武器和剩余次数。");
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
                throw new InvalidOperationException("请等木弓冷却，并确认目标在 160 像素内、方向正确且无遮挡。");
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
        double seconds = 2;
        if (parts.Length is < 2 or > 3 || parts[0] != "/tpa" || parts[1] is not ("left" or "right") ||
            (parts.Length == 3 && !double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out seconds)) ||
            !double.IsFinite(seconds) || seconds <= 0 || seconds > 3)
            throw new InvalidOperationException("Only /tpa left/right [0-3 seconds] and /tpa stop are supported.");
        Demo.Move(parts[1] == "left" ? -1 : 1, (int)Math.Ceiling(seconds * 60));
        Probe.NotifyController($"[TPA] 正在向{(parts[1] == "left" ? "左" : "右")}移动，最多 {seconds:F1} 秒。");
        return $"Moving {parts[1]} for {seconds:F2}s.";
    }

    private object? ObserveTarget(NPC? npc)
    {
        if (npc == null || Demo.Actor is not { } actor) return null;
        Vector2 offset = npc.Center - actor.Center;
        return new { slot = npc.whoAmI, x = npc.Center.X, y = npc.Center.Y,
            dx = offset.X, dy = offset.Y, groundDy = npc.Bottom.Y - actor.Bottom.Y,
            velocityX = npc.velocity.X, velocityY = npc.velocity.Y, life = npc.life, distancePixels = offset.Length() };
    }

    private static bool CanBowShot(Player actor, NPC target, int direction)
    {
        Vector2 offset = target.Center - actor.Center;
        return offset.X * direction > 4 && Math.Abs(offset.Y) <= 48 && offset.LengthSquared() <= 160 * 160 &&
            Collision.CanHitLine(actor.position, actor.width, actor.height, target.position, target.width, target.height);
    }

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
        attackTargetSlot = goal?.attackTargetSlot,
        attackTargetKind = target == null ? null : target.Type == NPCID.BlueSlime ? "slime" : "dummy",
        attackWeapon = goal?.attackWeapon,
        attackHit = pending == null ? goalHit : null,
        attackTarget = ObserveTarget(npc),
        companionStatus = CompanionStatus,
        companionMovement = CompanionMovement,
        companionDefense = CompanionDefense,
        woodCollection = woodCollection?.Snapshot() ?? lastWoodCollection,
        pickup = pickup?.Snapshot() ?? lastPickup,
            actorProfileId = ModContent.GetInstance<MultiplayerProfile>().ActorId,
        actor = ModContent.GetInstance<DemoPlayerSystem>().Snapshot()
        };
    }

    private sealed record Request(string id, string command, long? expectedStopRevision = null,
        string? agentMode = null, string? worldSession = null, int? actorGeneration = null,
        string? controllerToken = null, string? goalId = null, string? hostSession = null);
    private sealed record Goal(string id, string text, string agentMode, long stopRevision, string worldSession,
        int actorGeneration, string controllerToken, string hostSession, int? attackTargetSlot, int? attackWeapon);
    private sealed record PendingModel(Goal goal, CombatTarget? target, long baseRevision);
    private sealed record Conversation(string id, string text, string world, int generation,
        string controller, string host, long deadline, bool claimed = false);
    private sealed record CombatTarget(int Slot, NPC Npc, int Type, object? SpawnIdentity, float TileX, float TileY);
}
