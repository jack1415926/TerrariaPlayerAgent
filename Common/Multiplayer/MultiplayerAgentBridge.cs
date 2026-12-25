using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;
using TerrariaPlayerAgent.Common.BuiltInAgent;

namespace TerrariaPlayerAgent.Common;

// The default bridge is read-only; goal-bound actions require a separate opt-in.
// Clients must never consume it; only the authoritative server answers.
public sealed class MultiplayerAgentBridge : ModSystem
{
    public const string ServerAgentMode = MultiplayerTasks.ServerAgentMode;
    private int pollTicks;
    private string directory = "";
    private WindowsAgentPipe? pipe;
    private Conversation? conversation;
    private long nextChatAt;
    private bool measureUpdates;
    private int measuredUpdates;
    private long totalUpdateTicks, peakUpdateTicks;
    private DemoPlayerSystem Demo => ModContent.GetInstance<DemoPlayerSystem>();
    private MultiplayerProbe Probe => ModContent.GetInstance<MultiplayerProbe>();
    private MultiplayerTasks Tasks => ModContent.GetInstance<MultiplayerTasks>();
    internal string AcceptanceDirectory => directory;

    public override void OnModLoad()
    {
        if (!MultiplayerTasks.Enabled) return;
        directory = Path.Combine(Main.SavePath, "TPA");
        measureUpdates = Environment.GetEnvironmentVariable("TPA_MP_TIMING") == "1";
    }

    public override void PostUpdateEverything()
    {
        if (Main.netMode != NetmodeID.Server || !MultiplayerTasks.Enabled) return;
        if (OperatingSystem.IsWindows() && directory.Length != 0 && pipe == null)
        {
            string name = WindowsAgentPipe.NameFor(directory);
            pipe = new WindowsAgentPipe(name);
            Mod.Logger.Info($"[TPA-MP] pipe={name}");
        }
        if (directory.Length != 0)
            ModContent.GetInstance<BuiltInAgentSystem>()?.EnsureStarted(directory);
        if (++pollTicks % 3 != 0) return;
        long started = measureUpdates ? Stopwatch.GetTimestamp() : 0;
        // Keep dispatch and task updates in the same hook so requests take effect before tasks advance.
        if (OperatingSystem.IsWindows()) pipe?.Dispatch(ProcessRequest);
        ModContent.GetInstance<BuiltInAgentSystem>()?.Dispatch(ProcessRequest);
        Tasks.UpdateOwnershipAndCompanion();
        UpdateConversation();
        Tasks.Advance();
        if (measureUpdates) RecordUpdateTime(Stopwatch.GetTimestamp() - started);
    }

    private void RecordUpdateTime(long elapsed)
    {
        totalUpdateTicks += elapsed;
        peakUpdateTicks = Math.Max(peakUpdateTicks, elapsed);
        if (++measuredUpdates < 200) return;
        double toMilliseconds = 1000d / Stopwatch.Frequency;
        Mod.Logger.Info($"[TPA-MP] bridge updates={measuredUpdates}, meanMs={totalUpdateTicks * toMilliseconds / measuredUpdates:F3}, peakMs={peakUpdateTicks * toMilliseconds:F3}");
        measuredUpdates = 0;
        totalUpdateTicks = peakUpdateTicks = 0;
    }

    internal string QueueChat(int sender, string text) => QueueConversation(sender, text, recordPlayer: true);

    internal string QueueConversation(int sender, string text, bool recordPlayer)
    {
        if (!MultiplayerTasks.ActionsEnabled || Demo.Actor is not { } actor || !NativeCombat.IsAuthoritativeActor(actor))
            return "[TPA] 对话仅在 AI 队友存活且运行于服务端时开放。";
        text = text.Trim();
        if (text.Length is < 1 or > 300) return "[TPA] 对话长度为 1–300 字。";
        string question = MultiplayerLocalGoals.Normalize(text);
        bool isController = Probe.CanControl(sender);
        if (!isController)
        {
            // Allow other human players read-only status & role queries without touching controller state or LLM quota.
            if (question is "你现在在做什么" or "你现在怎么样" or "状态")
            {
                string ownerNote = Probe.ControllerName.Length > 0 ? $"控制者：{Probe.ControllerName}；" : "";
                return $"[TPA] {actor.name}（{Demo.Role.DisplayName}，{ownerNote}生命 {actor.statLife}/{actor.statLifeMax2}）。{Tasks.DescribeActivity()}。";
            }
            if (Tasks.TryAnswerRoleQuery(text, question, actor, out string observerRoleReply))
                return observerRoleReply;
            string controllerInfo = Probe.ControllerName.Length > 0 ? $"当前由 {Probe.ControllerName} 控制 {actor.name}；" : "";
            return $"[TPA] {controllerInfo}对话仅对当前 AI 控制者开放，你可使用 /tpamp status 查看队友状态。";
        }
        if (recordPlayer) Probe.SendSpeech(SpeechChannel.Player, text, mirrorToChat: false, showBubble: false);
        if ((question is "你背包里有什么" or "背包" or "查看背包" ||
            question.StartsWith("你有多少", StringComparison.Ordinal) || question.StartsWith("有多少", StringComparison.Ordinal)) &&
            MultiplayerInventory.TryHandle(question, actor, Main.player[sender], Demo, Tasks.StopGoal, out string inventory))
        {
            if (recordPlayer) Probe.SendSpeech(SpeechChannel.Companion, StripPrefix(inventory), mirrorToChat: false, showBubble: true);
            return inventory;
        }
        if (question is "你现在在做什么" or "你现在怎么样" or "状态")
        {
            string statusReply = $"[TPA] 生命 {actor.statLife}/{actor.statLifeMax2}（{Demo.Role.DisplayName}）。{Tasks.DescribeActivity()}。";
            if (recordPlayer) Probe.SendSpeech(SpeechChannel.Companion, StripPrefix(statusReply), mirrorToChat: false, showBubble: true);
            return statusReply;
        }
        if (Tasks.TryAnswerRoleQuery(text, question, actor, out string roleReply))
        {
            if (recordPlayer) Probe.SendSpeech(SpeechChannel.Companion, StripPrefix(roleReply), mirrorToChat: false, showBubble: true);
            return roleReply;
        }
        if (!Tasks.TryHost(out string hostSession))
            return "[TPA] 未连接模型服务。请在本机 llm.json 配置 apiKey（输入 /tpamp llm 查看路径），或启动外部宿主。";
        long now = Environment.TickCount64;
        if (conversation != null || now < nextChatAt) return "[TPA] 请稍后再发一条对话。";
        conversation = new Conversation(Guid.NewGuid().ToString("N"), text, MultiplayerTasks.WorldId, Demo.ActorGeneration,
            Probe.ControllerToken!, hostSession, Tasks.HostLease.Generation, now + 20_000);
        nextChatAt = now + 5000;
        Mod.Logger.Info($"[TPA-MP] Conversation queued id={conversation.id}");
        return "[TPA] 已收到对话。";
    }

    private bool MatchesConversationOwner(Conversation current) => Probe.ControllerValid &&
        current.world == MultiplayerTasks.WorldId && current.generation == Demo.ActorGeneration &&
        current.controller == Probe.ControllerToken && Demo.Actor is { } actor &&
        NativeCombat.IsAuthoritativeActor(actor);

    private bool MatchesConversation(Conversation current) => MatchesConversationOwner(current) &&
        current.lease == Tasks.HostLease.Generation && Tasks.TryHost(out string host) && host == current.host;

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
        ModContent.GetInstance<AmbientReactions>()?.Tick();
    }

    private static string StripPrefix(string text) =>
        text.StartsWith("[TPA] ", StringComparison.Ordinal) ? text[6..] : text;

    public override void OnWorldUnload()
    {
        measuredUpdates = 0;
        totalUpdateTicks = peakUpdateTicks = 0;
        Tasks.ClearWorldState();
        conversation = null;
        nextChatAt = 0;
        Tasks.HostLease.Clear();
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

    private object ProcessRequest(JsonElement root)
    {
        var request = root.Deserialize<MultiplayerTasks.Request>() ?? throw new InvalidDataException("Empty request.");
        string id = request.id;
        if (!Guid.TryParse(id, out _) || request.command is not { Length: <= 700 } ||
            request.agentMode != ServerAgentMode)
            throw new InvalidDataException("Invalid multiplayer Agent request.");

        string command = request.command.Trim();
        if (command == "status")
            return Tasks.StatusSnapshot(request);
        if (!MultiplayerTasks.ActionsEnabled) throw new InvalidOperationException("Read-only mode; only status is allowed.");
        if (command is "intent-poll" or "intent-result")
            return Tasks.DispatchIntent(request, command, root);
        if (command is "plan-status" or "plan-submit") return Tasks.DispatchPlan(request, command, root);
        if (command is "skill-list" or "skill-call" or "skill-status" or "skill-cancel")
            return Tasks.DispatchSkill(request, command, root);
        if (command == "host-heartbeat")
        {
            bool accepted = Tasks.HostLease.Renew(request.hostSession, Environment.TickCount64);
            return new { id, ok = true, accepted,
                reply = accepted ? "Heartbeat accepted." : "Another Agent host is online or the session is invalid." };
        }
        if (command == "host-disconnect")
        {
            Tasks.HostLease.Disconnect(request.hostSession);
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
                object? ambient = ModContent.GetInstance<AmbientReactions>()?.BuildChatContext();
                return new { id, ok = true, accepted = true, chat = new { current.id, current.text, ambient } };
            }
            if (!current.claimed || Text(root, "chatId") != current.id)
                return new { id, ok = true, accepted = false };
            conversation = null;
            string summary = Text(root, "summary").Replace('\r', ' ').Replace('\n', ' ').Trim();
            if (summary.Length > 300) summary = summary[..300];
            if (summary.Length == 0) Probe.NotifyController("[TPA] 对话暂时不可用。");
            else Probe.SendSpeech(SpeechChannel.Companion, summary, mirrorToChat: true, showBubble: true);
            Mod.Logger.Info($"[TPA-MP] Conversation reply id={current.id}, hasText={summary.Length != 0}");
            return new { id, ok = true, accepted = true };
        }
        if (command is "host-poll" or "goal-ack" or "goal-result")
        {
            if (!Tasks.TryHost(out string current) || request.hostSession != current)
                return new { id, ok = true, accepted = false, reply = "Agent host session is not active." };
            if (command == "host-poll")
                return new { id, ok = true, accepted = true, goal = Tasks.PollGoal(current), intentReady = Tasks.IntentReady(current) };
            if (!Guid.TryParse(request.goalId, out _)) throw new InvalidDataException("Invalid goal id.");
            bool ack = command == "goal-ack";
            bool accepted = Tasks.ReportGoal(request.goalId!, Text(root, "status"), Text(root, ack ? "reason" : "summary"), ack);
            return new { id, ok = true, accepted, recorded = !ack && Tasks.AlreadyReported(request.goalId!) };
        }
        if (command == "test-goals" && Tasks.CanStartAcceptance(request))
        {
            string testId = ModContent.GetInstance<MultiplayerGoalAcceptance>().Start();
            return new { id, ok = true, accepted = true, reply = "Acceptance started", testId };
        }
        return Tasks.ExecuteAction(request, command);
    }

    private sealed record Conversation(string id, string text, string world, int generation,
        string controller, string host, long lease, long deadline, bool claimed = false);
}
