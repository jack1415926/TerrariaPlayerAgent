using System;
using System.IO;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.Chat;
using Terraria.Chat.Commands;
using Terraria.Localization;
using Mono.Cecil.Cil;
using MonoMod.Cil;
using TerrariaPlayerAgent.Common.BuiltInAgent;

namespace TerrariaPlayerAgent.Common;

// Disposable test-world probe. This is not a network-connected vanilla client.
public sealed class MultiplayerProbe : ModSystem
{
    private const byte RequestKind = 1, ReplyKind = 3, GoalKind = 4, StateKind = 5, ChatKind = 6, PanelInventoryKind = 7, SpeechKind = 8;
    private const byte CompanionMessageKind = 9, ConfirmationKind = 10;
    private const byte AppearanceSyncKind = 11, CreateCustomKind = 12, EditAppearanceKind = 13;
    internal const byte AppearanceProtocolVersion = 1;
    internal bool CompanionChatMode { get; private set; }
    internal string ConfirmationToken { get; private set; } = "";
    private int controller = -1, mirrorSlot = -1;
    private int appearanceRevision;
    private int mirrorAppearanceRevision;
    private CompanionAppearance mirrorAppearance = CompanionAppearance.Default;
    private CompanionRoleConfig mirrorRole = CompanionRoleConfig.Default;
    private bool mirrorModeSwitchBlocked;
    private (int Slot, int Revision, CompanionAppearance Appearance, CompanionRoleConfig? Role)? pendingAppearance;
    private ulong lastAppearanceRequestTick;
    private Player? controllerPlayer;
    private object? controllerSocket;
    private object? goalSequenceSocket;
    private long sentGoalSequence, receivedGoalSequence;
    private string? controllerToken;
    internal bool ControllerValid => controller >= 0 && controller < Main.maxPlayers &&
        controllerSocket != null && Main.player[controller].active && ReferenceEquals(Main.player[controller], controllerPlayer) &&
        Netplay.Clients[controller].State != 0 && ReferenceEquals(Netplay.Clients[controller].Socket, controllerSocket);
    internal int ControllerSlot => ControllerValid ? controller : -1;
    internal string? ControllerToken => ControllerValid ? controllerToken : null;
    internal string ControllerName => ControllerValid && controllerPlayer is { name.Length: > 0 } ? controllerPlayer.name : "";

    // Explicit multiplayer permission model:
    // - ServerAdmin: host / server-local admin (IsLocalHost on Host & Play or localhost-attached Dedicated Server).
    // - Controller: current bound AI controller (slot + Player ref + ISocket + controllerToken).
    // - DelegatedOperator: reserved extension seam for future explicit operator delegation/transfer (false by default).
    // - Observer: any other connected human player (read-only status/appearance sync only).
    internal static bool IsLocalHostClient(int slot)
    {
        if (Main.netMode != NetmodeID.Server || slot < 0 || slot >= Netplay.Clients.Length) return false;
        try { return Netplay.Clients[slot]?.Socket?.GetRemoteAddress()?.IsLocalHost() == true; }
        catch { return false; }
    }

    internal static bool IsHostAndPlayServer
    {
        get
        {
            if (Main.netMode != NetmodeID.Server) return false;
            if (Program.LaunchParameters.ContainsKey("-localsteamid") ||
                Program.LaunchParameters.ContainsKey("-localwegameid"))
                return true;
            for (int i = 0; i < Main.maxPlayers; i++)
                if (Netplay.Clients[i].State != 0 && IsLocalHostClient(i))
                    return true;
            return false;
        }
    }

    internal bool IsServerAdmin(int slot) => IsLocalHostClient(slot);
    internal bool IsController(int slot) => ControllerValid && controller == slot;
    internal bool IsDelegatedOperator(int slot) => false;
    internal bool CanControl(int slot) => IsController(slot) || IsDelegatedOperator(slot);

    internal bool CanSpawnOrCreate(int sender, out string denial)
    {
        denial = "";
        if (Demo.Actor != null || ControllerValid)
        {
            denial = IsController(sender)
                ? "[TPA] AI 队友已存在。"
                : $"[TPA] 只有当前控制者可以操作这位 AI 队友。{(ControllerName.Length > 0 ? $"（当前控制者：{ControllerName}）" : "")}";
            return false;
        }
        if (IsHostAndPlayServer && !IsServerAdmin(sender))
        {
            denial = "[TPA] 仅房主或服务端本机管理员可创建或恢复 AI 队友。";
            return false;
        }
        return true;
    }

    private void ResetController()
    {
        controller = -1;
        controllerPlayer = null;
        controllerSocket = null;
        controllerToken = null;
        goalSequenceSocket = null;
        receivedGoalSequence = 0;
    }
    private Player? mirror, previous;
    private int mirrorItemSlot = -1;
    private HeldItemWire mirrorHeld;
    private bool hasMirrorHeld;
    private int mirrorController = -1, mirrorLife, mirrorMaxLife, mirrorMana, mirrorMaxMana, mirrorRespawnTicks;
    private bool mirrorTestControls;
    private readonly DisplaySync display = new();
    private uint stateSequence;
    private Vector2 lastSentPosition;
    internal bool IsMirror(Player player) => ReferenceEquals(player, mirror);
    private bool hasSentPosition;
    private int combatDiagnosticTicks;
    private int displayDiagnosticTicks, mirrorServerAnimation, mirrorServerAnimationMax;
    private long mirrorServerTick;
    private ulong mirrorAnimationReceivedAt;
    private AvatarPoseWire mirrorPose;
    private DemoPlayerSystem Demo => ModContent.GetInstance<DemoPlayerSystem>();
    private static double Now => Environment.TickCount64 / 1000.0;
    // Test HP/death buttons default OFF for normal Workshop play; scripts/play.ps1 opts in via TPA_MP_TEST_CONTROLS=1.
    private static bool TestControlsEnabled => Environment.GetEnvironmentVariable("TPA_NORMAL_PLAY") != "1" &&
        Environment.GetEnvironmentVariable("TPA_MP_TEST_CONTROLS") == "1";
    internal bool HasActor => mirror != null;
#if TPA_LIVE
    internal Player? LiveMirror => mirror;
    internal long LiveTick => mirrorServerTick;
#endif
    internal string ActorName => mirror is { name.Length: > 0 } ? mirror.name : "";
    internal string ActorDisplayName => ActorName.Length > 0 ? ActorName : "AI 队友";
    internal CompanionAppearance MirrorAppearance => mirrorAppearance;
    internal CompanionRoleConfig MirrorRole => mirrorRole;
    internal bool MirrorModeSwitchBlocked => mirrorModeSwitchBlocked;
    internal int MirrorAppearanceRevision => mirrorAppearanceRevision;
    internal Vector2? MirrorTopWorld => mirror is { active: true, dead: false }
        ? new Vector2(mirror.Center.X, mirror.Top.Y + mirror.gfxOffY)
        : null;
    internal bool CanControlActor => mirror != null && mirrorController == Main.myPlayer;
    internal bool PanelTestControls => CanControlActor && mirrorTestControls;
    internal string PanelActivity { get; private set; } = "";
    internal int PanelLife => mirrorLife;
    internal bool PanelDead => mirrorPose.Corpse.HasValue;
    internal int PanelMaxLife => mirrorMaxLife;
    internal int PanelMana => mirrorMana;
    internal int PanelMaxMana => mirrorMaxMana;
    internal HeldItemWire[] PanelInventory { get; private set; } = [];
    internal HeldItemWire[] PanelEquipment { get; private set; } = [];
    internal int PanelRespawnTicks => mirrorRespawnTicks;
    internal int PanelTeam => mirror?.team ?? 0;

    public override void Load()
    {
        IL_Netplay.UpdateConnectedClients += PreserveVirtualSlot;
        On_NetMessage.SyncOnePlayer += ProtectVirtualSlotSync;
        On_ChatHelper.SendChatMessageToClient += SendChat;
        if (!Main.dedServ) On_ChatHelper.SendChatMessageFromClient += SendPlayerChat;
    }

    public override void Unload()
    {
        IL_Netplay.UpdateConnectedClients -= PreserveVirtualSlot;
        On_NetMessage.SyncOnePlayer -= ProtectVirtualSlotSync;
        On_ChatHelper.SendChatMessageToClient -= SendChat;
        if (!Main.dedServ) On_ChatHelper.SendChatMessageFromClient -= SendPlayerChat;
    }

    private void ProtectVirtualSlotSync(On_NetMessage.orig_SyncOnePlayer orig, int plr, int toWho, int fromWho)
    {
        // When another real player joins (SyncConnectedPlayer), vanilla loops active Main.player[] and calls
        // SyncOnePlayer(aiSlot, newClient, -1). Because Netplay.Clients[aiSlot].State != 10, vanilla would enter
        // its disconnect branch, broadcast PlayerActive(aiSlot, false) to EVERY client (hiding the AI mirror!),
        // and fire PlayerDisconnect(aiSlot). Intercept only the authoritative AI slot and push full mirror state
        // directly to the late-joining client instead.
        if (Main.netMode == NetmodeID.Server && Demo.Actor is { } actor &&
            actor.whoAmI == plr && NativeCombat.IsAuthoritativeActor(actor))
        {
            if (toWho >= 0 && toWho < Main.maxPlayers && toWho != plr && Netplay.Clients[toWho].State >= 3)
            {
                if (appearanceRevision <= 0) appearanceRevision = 1;
                SendAppearance(toWho);
                SendState(toWho);
            }
            return;
        }
        orig(plr, toWho, fromWho);
    }

    private void PreserveVirtualSlot(ILContext il)
    {
        var cursor = new ILCursor(il);
        // Skip only the unconnected-slot cleanup. Never toggle active across threads.
        if (!cursor.TryGotoNext(MoveType.Before,
            i => i.MatchLdsfld<Main>(nameof(Main.player)),
            i => i.MatchLdloc(1),
            i => i.OpCode == OpCodes.Ldelem_Ref,
            i => i.MatchLdfld<Entity>(nameof(Entity.active)),
            i => i.MatchLdsfld<Main>(nameof(Main.player)),
            i => i.MatchLdloc(1),
            i => i.OpCode == OpCodes.Ldelem_Ref,
            i => i.MatchLdcI4(0),
            i => i.MatchStfld<Entity>(nameof(Entity.active))))
            throw new InvalidOperationException("TPA virtual slot cleanup pattern missing; recheck tML version.");
        var branch = il.Instrs[cursor.Index + 9];
        // MonoMod converts branch operands to ILLabel while invoking manipulators.
        if (branch.OpCode.FlowControl != FlowControl.Cond_Branch || branch.Operand is not ILLabel end)
            throw new InvalidOperationException("TPA virtual slot cleanup exit missing; recheck tML version.");
        cursor.Emit(OpCodes.Ldloc, il.Body.Variables[1]);
        cursor.EmitDelegate<Func<int, bool>>(slot => Main.netMode == NetmodeID.Server &&
            Demo.Actor is { } actor && actor.whoAmI == slot &&
            ReferenceEquals(Main.player[slot], actor) && !NativeCombat.IsVirtualSlotClaimed(slot));
        cursor.Emit(OpCodes.Brtrue, end);
    }

    private void SendChat(On_ChatHelper.orig_SendChatMessageToClient orig, NetworkText text, Color color, int playerId)
    {
        if (Main.netMode == NetmodeID.Server && Demo.Actor?.whoAmI == playerId &&
            !NativeCombat.IsVirtualSlotClaimed(playerId)) return;
        orig(text, color, playerId);
    }

    internal void Request(string action, int value = 0)
    {
        var packet = Mod.GetPacket();
        packet.Write(RequestKind);
        packet.Write(action);
        packet.Write(value);
        packet.Send();
    }

    internal void ToggleCompanionChat()
    {
        if (Main.netMode != NetmodeID.MultiplayerClient || !CanControlActor) return;
        CompanionChatMode = !CompanionChatMode;
        string nameHint = ActorName.Length > 0 && ActorName != "队友" ? $"@{ActorName} 或 @队友" : "@队友";
        Main.NewText(CompanionChatMode ? $"聊天栏：{ActorDisplayName} 私聊。再次按快捷键返回公共聊天。" :
            $"聊天栏：公共聊天。可用 {nameHint} 加消息私聊。", Color.LightCyan);
    }

    internal void RequestCreateCustom(CompanionAppearance appearance, CompanionRoleConfig? role = null)
    {
        if (Main.netMode != NetmodeID.MultiplayerClient) return;
        var packet = Mod.GetPacket();
        packet.Write(CreateCustomKind);
        packet.Write(AppearanceProtocolVersion);
        appearance.Write(packet);
        (role ?? CompanionRoleConfig.Default).Write(packet);
        packet.Send();
    }

    internal void RequestEditAppearance(CompanionAppearance appearance, CompanionRoleConfig? role = null)
    {
        if (Main.netMode != NetmodeID.MultiplayerClient || !CanControlActor) return;
        var packet = Mod.GetPacket();
        packet.Write(EditAppearanceKind);
        packet.Write(AppearanceProtocolVersion);
        appearance.Write(packet);
        if (role is { } chosen) chosen.Write(packet);
        packet.Send();
    }

    private void SendPlayerChat(On_ChatHelper.orig_SendChatMessageFromClient orig, ChatMessage message)
    {
        if (Main.netMode == NetmodeID.MultiplayerClient && CanControlActor &&
            message.CommandId.Equals(ChatCommandId.FromType<SayChatCommand>()) &&
            CompanionInput.TryAddress(message.Text, CompanionChatMode, mirror?.name ?? "", out string text))
        {
            RequestCompanionMessage(text);
            return;
        }
        orig(message);
    }

    internal void RequestCompanionMessage(string text) => SendGoalText(text, automatic: true);
    internal void RequestGoal(string text) => SendGoalText(text, automatic: false);

    private void SendGoalText(string text, bool automatic)
    {
        var packet = Mod.GetPacket();
        packet.Write(automatic ? CompanionMessageKind : GoalKind);
        packet.Write(++sentGoalSequence);
        packet.Write(text);
        if (automatic) packet.Write(CompanionInput.IsConfirmation(text) || CompanionInput.IsDismissal(text) ? ConfirmationToken : "");
        var selection = Main.LocalPlayer.GetModPlayer<ConstructionWandSelection>();
        bool hasWand = Main.LocalPlayer.HasItem(ModContent.ItemType<ConstructionWand>());
        packet.Write(hasWand && selection.Mark.HasValue);
        if (hasWand && selection.Mark is { } mark) { packet.Write(mark.X); packet.Write(mark.Y); }
        packet.Write(hasWand && selection.Area.HasValue);
        if (hasWand && selection.Area is { } area)
        {
            packet.Write(area.X); packet.Write(area.Y); packet.Write(area.Width); packet.Write(area.Height);
        }
        Point[] waypoints = hasWand ? selection.Waypoints : [];
        byte wpCount = (byte)Math.Min(ConstructionWandSelection.MaxWaypoints, waypoints.Length);
        packet.Write(wpCount);
        for (int i = 0; i < wpCount; i++) { packet.Write(waypoints[i].X); packet.Write(waypoints[i].Y); }
        packet.Send();
#if TPA_LIVE
        LiveTest.Sent(sentGoalSequence, text, automatic);
#endif
    }

    internal void RequestChat(string text)
    {
        var packet = Mod.GetPacket(); packet.Write(ChatKind); packet.Write(text); packet.Send();
    }

    internal void NotifyController(string text)
    {
        if (ControllerValid) SendReply(controller, text);
    }

    internal void SendAdminReply(int recipient, string text)
    {
        if (Main.netMode == NetmodeID.Server && recipient >= 0 && recipient < Main.maxPlayers &&
            Netplay.Clients[recipient].State != 0 && IsServerAdmin(recipient))
            SendReply(recipient, text);
    }

    internal void SendConfirmation(string token)
    {
        if (Main.netMode != NetmodeID.Server || !ControllerValid) return;
        var packet = Mod.GetPacket();
        packet.Write(ConfirmationKind);
        packet.Write(token);
        packet.Send(controller);
    }

    internal void SendSpeech(SpeechChannel channel, string text, bool mirrorToChat, bool showBubble)
    {
        if (Main.netMode != NetmodeID.Server || !ControllerValid) return;
        text = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
        if (text.Length == 0) return;
        if (text.Length > 300) text = text[..300];
        var packet = Mod.GetPacket();
        packet.Write(SpeechKind);
        packet.Write((byte)channel);
        packet.Write((byte)((mirrorToChat ? 1 : 0) | (showBubble ? 2 : 0)));
        packet.Write(text);
        packet.Send(controller);
    }

    private void SendReply(int recipient, string text)
    {
#if TPA_LIVE
        LiveTest.Reply(text);
#endif
        var packet = Mod.GetPacket(); packet.Write(ReplyKind); packet.Write(text); packet.Send(recipient);
    }

    internal void Receive(BinaryReader reader, int sender)
    {
        byte kind = reader.ReadByte();
        if (Main.netMode == NetmodeID.Server && kind == ChatKind)
        {
            string text = reader.ReadString();
            if (sender >= 0 && sender < Main.maxPlayers && Main.player[sender].active)
                SendReply(sender, ModContent.GetInstance<MultiplayerAgentBridge>().QueueChat(sender, text));
            return;
        }
        if (Main.netMode == NetmodeID.Server && kind is GoalKind or CompanionMessageKind)
        {
            long sequence = reader.ReadInt64();
            string text = reader.ReadString();
            if (sender < 0 || sender >= Main.maxPlayers || !Main.player[sender].active) return;
            bool automatic = kind == CompanionMessageKind;
            if (automatic && !CanControl(sender)) return;
            if (CanControl(sender))
            {
                if (!ReferenceEquals(goalSequenceSocket, controllerSocket))
                {
                    goalSequenceSocket = controllerSocket;
                    receivedGoalSequence = 0;
                }
                if (sequence <= receivedGoalSequence) return;
                receivedGoalSequence = sequence;
            }
            string token = automatic ? reader.ReadString() : "";
            Point? mark = reader.ReadBoolean() ? new Point(reader.ReadInt32(), reader.ReadInt32()) : null;
            Rectangle? area = reader.ReadBoolean() ?
                new Rectangle(reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32()) : null;
            Point[]? waypoints = null;
            if (reader.BaseStream.Position < reader.BaseStream.Length)
            {
                int wpCount = Math.Min(ConstructionWandSelection.MaxWaypoints, (int)reader.ReadByte());
                if (wpCount > 0 && reader.BaseStream.Position + wpCount * 8 <= reader.BaseStream.Length)
                {
                    waypoints = new Point[wpCount];
                    for (int i = 0; i < wpCount; i++)
                        waypoints[i] = new Point(reader.ReadInt32(), reader.ReadInt32());
                }
            }
            var tasks = ModContent.GetInstance<MultiplayerTasks>();
            var selection = new IntentSelection(mark, area, waypoints);
#if TPA_LIVE
            LiveTest.Received(sequence, text, automatic, sender, selection);
#endif
            if (automatic)
            {
                tasks.QueueCompanionMessage(sender, text, selection, token);
                return;
            }
            bool accepted = tasks.QueueGoalWithSelection(sender, text, selection, out string message);
#if TPA_LIVE
            LiveTest.Accepted(sender, accepted);
#endif
            Mod.Logger.Info($"[TPA-MP] goal sender={sender}, accepted={accepted}, reply={message}");
            SendReply(sender, message);
            return;
        }
        if (Main.netMode == NetmodeID.Server && kind == CreateCustomKind)
        {
            if (sender < 0 || sender >= Main.maxPlayers || !Main.player[sender].active) return;
            byte version = reader.ReadByte();
            if (version != AppearanceProtocolVersion)
            {
                SendReply(sender, $"[TPA] 不支持的创建协议版本（v{version}）。");
                return;
            }
            if (!CompanionAppearance.TryRead(reader, out CompanionAppearance raw, out string? readError))
            {
                SendReply(sender, $"[TPA] {readError}");
                return;
            }
            CompanionRoleConfig rawRole = CompanionRoleConfig.Default;
            if (reader.BaseStream.Position < reader.BaseStream.Length &&
                !CompanionRoleConfig.TryRead(reader, out rawRole, out string? roleReadError))
            {
                SendReply(sender, $"[TPA] {roleReadError}");
                return;
            }
            if (!CanSpawnOrCreate(sender, out string spawnDenial))
            {
                SendReply(sender, spawnDenial);
                return;
            }
            if (!raw.TryValidate(CompanionAppearanceNative.MaxHairCount, out CompanionAppearance validated, out string? validationError))
            {
                SendReply(sender, $"[TPA] {validationError}");
                return;
            }
            if (!rawRole.TryValidate(out CompanionRoleConfig validatedRole, out string? roleValidationError))
            {
                SendReply(sender, $"[TPA] {roleValidationError}");
                return;
            }
            bool hadActor = Demo.Actor != null;
            string reply = Demo.Spawn(Main.player[sender], createProfile: true, validated, validatedRole);
            if (!hadActor && Demo.Actor != null && controller < 0)
            {
                controller = sender; controllerPlayer = Main.player[sender];
                controllerSocket = Netplay.Clients[sender].Socket;
                controllerToken = Guid.NewGuid().ToString("N");
                appearanceRevision++;
                SendAppearance();
            }
            SendState();
            Mod.Logger.Info($"[TPA-MP] create_custom sender={sender}, name={validated.Name}, role={validatedRole.ModeKey}, result={reply}");
            SendReply(sender, reply);
            return;
        }
        if (Main.netMode == NetmodeID.Server && kind == EditAppearanceKind)
        {
            if (sender < 0 || sender >= Main.maxPlayers || !Main.player[sender].active) return;
            byte version = reader.ReadByte();
            if (version != AppearanceProtocolVersion)
            {
                SendReply(sender, $"[TPA] 不支持的外观协议版本（v{version}）。");
                return;
            }
            if (!CompanionAppearance.TryRead(reader, out CompanionAppearance raw, out string? readError))
            {
                SendReply(sender, $"[TPA] {readError}");
                return;
            }
            CompanionRoleConfig? requestedRole = null;
            if (reader.BaseStream.Position < reader.BaseStream.Length)
            {
                if (!CompanionRoleConfig.TryRead(reader, out CompanionRoleConfig parsedRole, out string? roleReadError))
                {
                    SendReply(sender, $"[TPA] {roleReadError}");
                    return;
                }
                if (!parsedRole.TryValidate(out CompanionRoleConfig validatedRole, out string? roleValidationError))
                {
                    SendReply(sender, $"[TPA] {roleValidationError}");
                    return;
                }
                requestedRole = validatedRole;
            }
            if (!CanControl(sender) || Demo.Actor is not { } actor || !NativeCombat.IsAuthoritativeActor(actor))
            {
                SendReply(sender, "[TPA] 仅当前 AI 控制者可编辑角色设置。");
                return;
            }
            if (!raw.TryValidate(CompanionAppearanceNative.MaxHairCount, out CompanionAppearance validated, out string? validationError))
            {
                SendReply(sender, $"[TPA] {validationError}");
                return;
            }
            CompanionRoleConfig previousRole = Demo.Role;
            bool roleChanged = requestedRole is { } nextRole && nextRole.Mode != previousRole.Mode;
            if (roleChanged && CompanionDifficultyScaling.GetModeSwitchBlockReason(actor, Demo) is { } blockReason)
            {
                Mod.Logger.Info($"[TPA-MP] role_switch_blocked sender={sender}, from={previousRole.ModeKey}, to={requestedRole!.Value.ModeKey}, reason={blockReason}");
                SendReply(sender, $"[TPA] 无法切换角色模式：{blockReason}");
                return;
            }
            bool renamed = !string.Equals(actor.name, validated.Name, StringComparison.Ordinal);
            Demo.ApplyAppearance(validated);
            int clearedProjectiles = 0;
            if (roleChanged && requestedRole is { } appliedRole)
            {
                Demo.ApplyRole(appliedRole);
                if (previousRole.AllowCombat && !appliedRole.AllowCombat)
                    clearedProjectiles = ModContent.GetInstance<MultiplayerTasks>().RevokeCombatForLogisticsSwitch(actor);
            }
            ModContent.GetInstance<MultiplayerProfile>().Capture(actor);
            appearanceRevision++;
            SendAppearance();
            SendState();
            string reply;
            if (roleChanged)
            {
                string renameNote = renamed ? $"，并已更名为「{validated.Name}」" : "";
                reply = Demo.Role.IsLogistics
                    ? $"[TPA] 已切换为「后勤助手」模式{renameNote}：已禁止主动攻击与自动反击，并清理未执行的战斗任务及攻击来源（清理射弹 {clearedProjectiles}）；后续新生成的 Boss 与新开始的入侵将不再计入该 AI 人数（已存在的敌怪血量不变）。"
                    : $"[TPA] 已切换为「战斗队友」模式{renameNote}：已恢复主动战斗与自动自卫权限；后续新生成的 Boss 与新开始的入侵将按原生规则计入该 AI 人数（已存在的敌怪血量不变）。";
            }
            else
            {
                reply = renamed
                    ? $"[TPA] 已更新外观，队友已更名为「{validated.Name}」。"
                    : $"[TPA] 已更新「{validated.Name}」的外观。";
            }
            Mod.Logger.Info($"[TPA-MP] edit_appearance sender={sender}, name={validated.Name}, role={Demo.Role.ModeKey}, roleChanged={roleChanged}, rev={appearanceRevision}");
            SendReply(sender, reply);
            return;
        }
        if (Main.netMode == NetmodeID.Server && kind == RequestKind)
        {
            string action = reader.ReadString();
            int value = reader.ReadInt32();
            if (sender < 0 || sender >= Main.maxPlayers || !Main.player[sender].active) return;
            if (action == "appearance_sync")
            {
                if (Demo.Actor is { } worker && NativeCombat.IsAuthoritativeActor(worker))
                {
                    if (appearanceRevision <= 0) appearanceRevision = 1;
                    SendAppearance(sender);
                }
                return;
            }
            if (action == "inventory_view")
            {
                if (CanControl(sender) && Demo.Actor is { } worker && NativeCombat.IsAuthoritativeActor(worker))
                {
                    var inventory = Mod.GetPacket();
                    inventory.Write(PanelInventoryKind);
                    inventory.Write((short)worker.whoAmI);
                    for (int i = 0; i < 58; i++)
                    {
                        Item item = worker.inventory[i];
                        new HeldItemWire(i, item.type, item.prefix, item.stack).Write(inventory);
                    }
                    inventory.Send(sender);
                }
                return;
            }
            Mod.Logger.Info($"[TPA-MP] request sender={sender}, action={action}, value={value}");
            string reply;
            if (action == "status")
            {
                reply = Demo.Status(Main.player[sender]);
                var tasks = ModContent.GetInstance<MultiplayerTasks>();
                if (Demo.Actor != null)
                {
                    string ownerLabel = ControllerName.Length > 0 ? $" 控制者={ControllerName}。" : "";
                    reply += $"{ownerLabel} {tasks.DescribeActivity()}。";
                }
            }
            else if (action == "compat")
            {
                reply = ModCompatRegistry.DescribeSummary();
            }
            else if (action is "llm_status" or "llm_reload" or "llm_test" ||
                action.StartsWith("llm_preset:", StringComparison.Ordinal))
            {
                if (!IsServerAdmin(sender))
                    reply = "[TPA] 仅房主或服务端本机管理员可查看、检测或修改模型配置。";
                else
                {
                    BuiltInAgentSystem? builtIn = ModContent.GetInstance<BuiltInAgentSystem>();
                    if (builtIn == null)
                        reply = "[TPA] 内置模型系统未加载。";
                    else if (action == "llm_test")
                        reply = builtIn.StartConnectivityProbe(sender);
                    else if (action.StartsWith("llm_preset:", StringComparison.Ordinal))
                        reply = builtIn.ApplyPreset(action["llm_preset:".Length..]);
                    else
                        reply = builtIn.DescribeStatus(action == "llm_reload");
                }
            }
            else if (action is "spawn" or "spawn_new")
            {
                if (!CanSpawnOrCreate(sender, out string spawnDenial))
                    reply = spawnDenial;
                else
                {
                    bool hadActor = Demo.Actor != null;
                    reply = Demo.Spawn(Main.player[sender], action == "spawn_new");
                    if (!hadActor && Demo.Actor != null && controller < 0)
                    {
                        controller = sender; controllerPlayer = Main.player[sender];
                        controllerSocket = Netplay.Clients[sender].Socket;
                        controllerToken = Guid.NewGuid().ToString("N");
                        appearanceRevision++;
                        SendAppearance();
                    }
                }
            }
            else if (!CanControl(sender))
                reply = controller >= 0
                    ? "[TPA] 只有当前控制者可以操作这位 AI 队友。"
                    : "[TPA] 当前没有活跃的 AI 队友，请先点击「新建」/「恢复」或输入 /tpamp spawn。";
            else if (action == "remove")
            {
                ModContent.GetInstance<MultiplayerTasks>().CancelGoal();
                ModContent.GetInstance<MultiplayerProfile>().Capture(Demo.Actor);
                Demo.Remove(); ResetController(); reply = "[TPA] 已收起 AI 队友并保存档案。";
            }
            else if (Demo.Actor == null) reply = "[TPA] 当前没有活跃的 AI 队友，请先点击「新建」/「恢复」或输入 /tpamp spawn。";
            else if (action is "test_health" or "test_death" or "test_respawn")
            {
                Player actor = Demo.Actor;
                if (!TestControlsEnabled)
                    reply = "[TPA] 测试操作未启用。";
                else if (!ControllerValid || controller != sender || !NativeCombat.IsAuthoritativeActor(actor))
                    reply = "[TPA] 只有当前 AI 的生成者可以执行测试操作。";
                else if (action == "test_respawn" && actor.dead)
                {
                    ModContent.GetInstance<MultiplayerTasks>().StopGoal();
                    actor.respawnTimer = 0;
                    reply = "[TPA] 已请求 AI 立即重生。";
                }
                else if (action == "test_death" && !actor.dead)
                {
                    int damage = Math.Max(1, actor.statLife);
                    actor.Hurt(new Player.HurtInfo
                    {
                        DamageSource = PlayerDeathReason.ByCustomReason(NetworkText.FromLiteral($"{actor.name} 在死亡测试中倒下了。")),
                        SourceDamage = damage,
                        Damage = damage,
                        HitDirection = -actor.direction,
                        CooldownCounter = -1
                    });
                    reply = actor.dead ? "[TPA] 已触发 AI 测试死亡。" : "[TPA] 游戏规则阻止了这次测试死亡。";
                }
                else if (action == "test_health" && !actor.dead && value >= 1 && value <= actor.statLifeMax2)
                {
                    actor.statLife = value;
                    actor.lifeRegenTime = actor.lifeRegenCount = 0;
                    reply = $"[TPA] AI 血量已设为 {value}/{actor.statLifeMax2}。";
                }
                else reply = "[TPA] 当前 AI 状态或设定血量无效。";
            }
            else if (action == "combat")
            {
                combatDiagnosticTicks = 1200;
                reply = "[TPA] 已开启 20 秒战斗诊断，复现动作后可查看状态。";
            }
            else if (action is "equip_iron" or "equip_wood")
            {
                if (!MultiplayerTestEquipPolicy.Enabled)
                    reply = MultiplayerTestEquipPolicy.DisabledMessage;
                else if (!ControllerValid || controller != sender)
                    reply = "[TPA] 只有当前 AI 控制者可以切换测试武器。";
                else if (Demo.Actor == null || Demo.Actor.dead)
                    reply = "[TPA] AI 当前未存活，请先生成或等待自动重生。";
                else if (!NativeCombat.IsAuthoritativeActor(Demo.Actor))
                    reply = "[TPA] AI 槽位或身份已变化，已拒绝切换测试武器。";
                else
                {
                    ModContent.GetInstance<MultiplayerTasks>().CancelGoal();
                    Demo.RequestStop();
                    reply = $"[TPA] {Demo.Equip(action == "equip_wood" ? "wood" : "iron")}（仅限隔离测试环境）。";
                }
            }
            else if (action is "attack_left" or "attack_right")
            {
                if (!Demo.Role.AllowCombat)
                    reply = CompanionRoleQuery.LogisticsCombatDeniedReply;
                else if (ModContent.GetInstance<MultiplayerTasks>().HoldFire)
                    reply = "[TPA] 当前已禁攻，请先说「允许攻击」。";
                else if (!MultiplayerAttackPolicy.TryDirection(action, out int direction))
                    reply = "[TPA] 攻击方向无效。";
                else
                {
                    string? invalid = MultiplayerAttackPolicy.Validate(
                        ControllerValid, controller == sender,
                        Demo.Actor is { active: true, dead: false },
                        Demo.Actor != null && NativeCombat.IsAuthoritativeActor(Demo.Actor),
                        Demo.Actor?.HeldItem.type ?? 0, direction, value);
                    if (invalid != null)
                        reply = invalid;
                    else if (!NativeCombat.IsSupportedServerWeapon(Demo.Actor!.HeldItem))
                        reply = "[TPA] 当前手持武器不满足原生攻击条件。";
                    else if (NativeCombat.IsWoodenBow(Demo.Actor!.HeldItem) &&
                        !NativeCombat.HasWoodenArrow(Demo.Actor, Demo.Actor.HeldItem))
                        reply = "[TPA] 木弓缺少原生优先选中的木箭。";
                    else if (NativeCombat.IsWoodenBow(Demo.Actor!.HeldItem) &&
                        (Demo.Actor.itemTime != 0 || Demo.Actor.itemAnimation != 0))
                        reply = "[TPA] 请等待木弓冷却。";
                    else
                    {
                        ModContent.GetInstance<MultiplayerTasks>().CancelGoal();
                        Demo.RequestStop();
                        bool bow = NativeCombat.IsWoodenBow(Demo.Actor!.HeldItem);
                        int ticks = bow ? 1 : value * 60;
                        Demo.Attack(direction, ticks);
                        Demo.RecordAttackStart(direction, ticks);
                        reply = bow ? $"[TPA] 已请求向{(direction < 0 ? "左" : "右")}射一箭。" :
                            $"[TPA] 正在用 {Demo.Actor.HeldItem.Name} 向{(direction < 0 ? "左" : "右")}攻击 {value} 秒。";
                    }
                }
            }
            else if (action == "stop")
            {
                ModContent.GetInstance<MultiplayerTasks>().StopFromPlayer();
                reply = ModContent.GetInstance<MultiplayerTasks>().StopMessage;
            }
            else if (action == "team" && value is >= 0 and <= 5)
            {
                Demo.Actor.team = value;
                string teamName = value switch { 1 => "红队", 2 => "绿队", 3 => "蓝队", 4 => "黄队", 5 => "粉队", _ => "无队伍" };
                reply = $"[TPA] 已切换队友队伍：{teamName}。";
            }
            else if ((action is "left" or "right") && value is >= 1 and <= MultiplayerTasks.TimedMoveMaxSeconds)
            {
                reply = ModContent.GetInstance<MultiplayerTasks>().StartTimedMove(action == "left", value);
            }
            else reply = "[TPA] 无效的队友指令。";
            SendState();
            Mod.Logger.Info($"[TPA-MP] reply sender={sender}, result={reply}");
            SendReply(sender, reply);
        }
        else if (Main.netMode == NetmodeID.MultiplayerClient && kind == StateKind)
        {
            int slot = reader.ReadInt16();
            if (slot == -1) { ClearMirror(); return; }
            var position = new Vector2(reader.ReadSingle(), reader.ReadSingle());
            var velocity = new Vector2(reader.ReadSingle(), reader.ReadSingle());
            int direction = reader.ReadSByte(), team = reader.ReadByte(), life = reader.ReadInt32();
            uint sequence = reader.ReadUInt32();
            long serverTick = reader.ReadInt64();
            byte flags = reader.ReadByte();
            HeldItemWire held = HeldItemWire.Read(reader);
            int itemAnimation = reader.ReadInt32(), itemAnimationMax = reader.ReadInt32();
            int controllerSlot = reader.ReadInt16();
            int maxLife = reader.ReadInt32(), respawnTicks = reader.ReadInt32();
            bool testControls = reader.ReadBoolean();
            AvatarPoseWire pose = AvatarPoseWire.Read(reader);
            string activity = reader.ReadString();
            int mana = reader.ReadInt32(), maxMana = reader.ReadInt32();
            HeldItemWire[] equipment = new HeldItemWire[10];
            for (int i = 0; i < equipment.Length; i++) equipment[i] = HeldItemWire.Read(reader);
            HeldItemWire[] misc = new HeldItemWire[5];
            for (int i = 0; i < misc.Length; i++) misc[i] = HeldItemWire.Read(reader);
            int mount = reader.ReadInt32();
            byte pets = reader.ReadByte();
            int serverAppearanceRevision = reader.BaseStream.Position + 4 <= reader.BaseStream.Length
                ? reader.ReadInt32() : 0;
            bool hasRoleFlags = reader.BaseStream.Position + 1 <= reader.BaseStream.Length;
            byte roleFlags = hasRoleFlags ? reader.ReadByte() : (byte)0;
            if (slot < 0 || slot >= Main.maxPlayers || slot == Main.myPlayer) return;
            if (mirrorSlot != slot) ClearMirrorCore(preservePendingSlot: slot);
            if (mirror == null)
            {
                // Never replace an existing real player on this client.
                if (Main.player[slot].active) return;
                previous = Main.player[slot];
                mirror = new Player { whoAmI = slot, active = true };
                CompanionAppearanceNative.ApplyTo(mirror, CompanionAppearance.Default);
                mirrorSlot = slot;
                Main.player[slot] = mirror;
            }
            if (!ReferenceEquals(Main.player[slot], mirror)) { ClearMirror(); return; }
            mirror.active = true;
            if (hasRoleFlags)
                mirrorRole = CompanionRoleConfig.UnpackStateFlags(roleFlags, out mirrorModeSwitchBlocked);
            ApplyPendingOrRequestAppearance(slot, serverAppearanceRevision);
            // Keep the authoritative sample; position is applied per tick in PostUpdatePlayers.
            var result = display.Add(new SyncSnapshot
            {
                Sequence = sequence, ServerTick = serverTick,
                X = position.X, Y = position.Y, VelocityX = velocity.X, VelocityY = velocity.Y,
                ReceivedAt = Now, Teleported = (flags & 1) != 0
            });
            if (result != SnapshotResult.Accepted) return;
            mirror.direction = direction; mirror.team = team;
            bool wasDead = PanelDead;
            mirrorLife = life;
            mirrorMana = mana;
            mirrorMaxMana = maxMana;
            if (mirrorController != controllerSlot && mirrorController == Main.myPlayer)
            {
                CompanionChatMode = false;
                ConfirmationToken = "";
            }
            mirrorController = controllerSlot;
            mirrorMaxLife = maxLife;
            mirrorRespawnTicks = respawnTicks;
            mirrorTestControls = testControls;
            PanelActivity = activity;
            mirrorServerAnimation = itemAnimation;
            mirrorServerAnimationMax = itemAnimationMax;
            mirrorAnimationReceivedAt = Main.GameUpdateCount;
            mirrorServerTick = serverTick;
            if (mirrorPose.Swing.HasValue && !pose.Swing.HasValue) ClearSwingPose(mirror);
            mirrorPose = pose;
            ApplyMirrorLife();
            if (pose.Corpse is { } corpse)
                ApplyCorpse(mirror, corpse);
            else if (wasDead)
            {
                ApplyCorpse(mirror, default);
                mirror.immuneAlpha = 0;
            }
            ApplyHeldItem(held);
            mirror.statMana = mana;
            mirror.statManaMax2 = maxMana;
            PanelEquipment = [.. equipment, .. misc];
            for (int i = 0; i < equipment.Length + misc.Length; i++)
            {
                bool functional = i >= equipment.Length;
                HeldItemWire entry = functional ? misc[i - equipment.Length] : equipment[i];
                Item item = functional ? mirror.miscEquips[i - equipment.Length] : mirror.armor[i];
                if (entry.Slot != i || entry.Type < ItemID.None || entry.Type >= ItemLoader.ItemCount ||
                    item.type == entry.Type && item.prefix == entry.Prefix) continue;
                item.SetDefaults(entry.Type);
                if (entry.Prefix != 0) item.Prefix(entry.Prefix);
            }
            if (mount >= 0 && mount < MountLoader.MountCount)
            {
                if (!mirror.mount.Active || mirror.mount.Type != mount) mirror.mount.SetMount(mount, mirror);
            }
            else if (mirror.mount.Active) mirror.mount.Dismount(mirror);
            for (int i = 0; i < SurvivalEquipment.PetBuffs.Length; i++)
            {
                int buff = SurvivalEquipment.PetBuffs[i];
                if ((pets & (1 << i)) != 0)
                    mirror.AddBuff(buff, 60, quiet: true);
                else if (mirror.HasBuff(buff)) mirror.ClearBuff(buff);
            }
            // Feed the native remote-player animation without setting use input or running another update.
            mirror.lastVisualizedSelectedItem = mirror.HeldItem;
            ApplyMirrorAnimation();
        }
        else if (Main.netMode == NetmodeID.MultiplayerClient && kind == AppearanceSyncKind)
        {
            byte version = reader.ReadByte();
            if (version != AppearanceProtocolVersion) return;
            int slot = reader.ReadInt16();
            int rev = reader.ReadInt32();
            if (!CompanionAppearance.TryRead(reader, out CompanionAppearance incoming, out _)) return;
            CompanionRoleConfig? incomingRole = null;
            if (reader.BaseStream.Position < reader.BaseStream.Length &&
                CompanionRoleConfig.TryRead(reader, out CompanionRoleConfig parsedRole, out _) &&
                parsedRole.TryValidate(out CompanionRoleConfig validRole, out _))
                incomingRole = validRole;
            if (slot < 0 || slot >= Main.maxPlayers || slot == Main.myPlayer || rev <= 0) return;
            pendingAppearance = (slot, rev, incoming, incomingRole);
            if (mirror != null && mirrorSlot == slot && rev >= mirrorAppearanceRevision)
            {
                CompanionAppearanceNative.ApplyTo(mirror, incoming);
                mirrorAppearance = CompanionAppearanceNative.CaptureFrom(mirror);
                if (incomingRole is { } syncedRole) mirrorRole = syncedRole;
                mirrorAppearanceRevision = rev;
            }
        }
        else if (Main.netMode == NetmodeID.MultiplayerClient && kind == PanelInventoryKind)
        {
            int slot = reader.ReadInt16();
            var items = new HeldItemWire[58];
            for (int i = 0; i < items.Length; i++) items[i] = HeldItemWire.Read(reader);
            if (slot == mirrorSlot && CanControlActor) PanelInventory = items;
        }
        else if (Main.netMode == NetmodeID.MultiplayerClient && kind == SpeechKind)
        {
            var channel = (SpeechChannel)reader.ReadByte();
            byte flags = reader.ReadByte();
            string text = reader.ReadString();
            ModContent.GetInstance<CompanionSpeech>().Receive(channel, text, (flags & 1) != 0, (flags & 2) != 0);
        }
        else if (Main.netMode == NetmodeID.MultiplayerClient && kind == ConfirmationKind)
            ConfirmationToken = reader.ReadString();
        else if (Main.netMode == NetmodeID.MultiplayerClient && kind == ReplyKind)
        {
            string reply = reader.ReadString();
#if TPA_LIVE
            LiveTest.ClientReply(reply);
#endif
            // Keep task IDs in receipts and diagnostics, not in the ordinary chat line.
            string shown = reply.StartsWith("[TPA ", StringComparison.Ordinal) && reply.IndexOf(']') == 11
                ? "[TPA] " + CompanionSpeech.StripTpaPrefix(reply) : reply;
            Main.NewText(shown, Color.LightBlue);
            if (CanControlActor) ModContent.GetInstance<CompanionSpeech>().ReceiveReply(reply);
        }
    }

    public override void PreUpdatePlayers()
    {
        if (Main.netMode != NetmodeID.Server || controller < 0) return;
        // Yield if a real connection claims the unreserved slot. Never kick a client.
        if (!ControllerValid || Demo.Actor == null ||
            NativeCombat.IsVirtualSlotClaimed(Demo.Actor.whoAmI))
        {
            ModContent.GetInstance<MultiplayerTasks>().CancelGoal();
            ModContent.GetInstance<MultiplayerProfile>().Capture(Demo.Actor);
            Demo.Remove(); ResetController(); SendState();
        }
    }

    public override void PostUpdatePlayers()
    {
        if (Main.netMode == NetmodeID.Server)
        {
            if (controller >= 0 && Main.GameUpdateCount % 6 == 0) SendState();
            return;
        }
        ApplyDisplay(Now);
        if (Main.netMode == NetmodeID.MultiplayerClient && displayDiagnosticTicks > 0 &&
            --displayDiagnosticTicks % 30 == 0 && mirror is { } player)
            Mod.Logger.Info($"[TPA-Display] serverTick={mirrorServerTick}, serverAnimation={mirrorServerAnimation}, " +
                $"clientAnimation={player.itemAnimation}/{player.itemAnimationMax}, item={player.HeldItem.type}, " +
                $"rotation={player.itemRotation:F2}, itemPosition={player.itemLocation}, bodyFrameY={player.bodyFrame.Y}, " +
                $"life={player.statLife}, dead={player.dead}, position={player.position}, velocity={player.velocity}");
    }

    public override void PostUpdateNPCs()
    {
        if (Main.netMode != NetmodeID.Server || combatDiagnosticTicks <= 0) return;
        combatDiagnosticTicks--;
        if (Demo.Actor is not { } actor) { combatDiagnosticTicks = 0; return; }
        if (combatDiagnosticTicks % 30 != 0) return;
        string enemies = string.Join("; ", Main.npc.Where(n => n.active && !n.friendly && n.damage > 0 &&
                Vector2.DistanceSquared(n.Center, actor.Center) < 800 * 800).Take(8)
            .Select(n => $"npc={n.whoAmI}/type={n.type},target={n.target},distance={Vector2.Distance(n.Center, actor.Center):F0}," +
                $"touching={n.Hitbox.Intersects(actor.Hitbox)},noAggro={actor.npcTypeNoAggro[n.type]}"));
        var tasks = ModContent.GetInstance<MultiplayerTasks>();
        Vector2 offset = ControllerValid ? Main.player[controller].Bottom - actor.Bottom : Vector2.Zero;
        Mod.Logger.Info($"[TPA-Combat] tick={Main.GameUpdateCount},slot={actor.whoAmI},active={actor.active},dead={actor.dead},ghost={actor.ghost}," +
            $"life={actor.statLife},immune={actor.immune}/{actor.immuneTime},god={actor.creativeGodMode},aggro={actor.aggro}," +
            $"position={actor.position},velocity={actor.velocity},controllerOffset={offset},animation={actor.itemAnimation}," +
            $"left={actor.controlLeft},right={actor.controlRight},jump={actor.controlJump},down={actor.controlDown},use={actor.controlUseItem}," +
            $"generation={Demo.ActorGeneration},stopRevision={Demo.StopRevision}," +
            $"companion={tasks.CompanionStatus},movement={tasks.CompanionMovement},defense={tasks.CompanionDefense}; {enemies}");
    }

    // Called after native player updates, before drawing: the mirror is positioned for this frame.
    private void ApplyDisplay(double now)
    {
        if (mirror == null || mirrorSlot < 0) return;
        if (!ReferenceEquals(Main.player[mirrorSlot], mirror)) { ClearMirror(); return; }
        mirror.active = true;
        ApplyMirrorLife();
        if (!display.TrySample(now, out DisplaySample sample))
        {
            ApplyMirrorAnimation();
            return;
        }
        Vector2 position = new(sample.X, sample.Y);
        if (!mirror.dead)
        {
            position = KeepDisplayOutOfTiles(mirror, position, sample);
            if (mirror.gfxOffY != 0 && DisplayOverlapsTerrain(mirror, position + Vector2.UnitY * mirror.gfxOffY, sample))
                mirror.gfxOffY = 0;
        }
        float correction = Vector2.Distance(mirror.position, position);
        if (correction > 0.01f) display.RecordCorrection(correction, now);
        mirror.position = position;
        if (display.TryGetLatest(out SyncSnapshot latest))
        {
            // Keep the authoritative velocity; only the displayed position is smoothed.
            mirror.velocity.X = latest.VelocityX;
            mirror.velocity.Y = latest.VelocityY;
        }
        ApplyMirrorAnimation();
    }

    private static Vector2 KeepDisplayOutOfTiles(Player player, Vector2 position, in DisplaySample sample)
    {
        if (!DisplayOverlapsTerrain(player, position, sample)) return position;

        Vector2 before = new(sample.Before.X, sample.Before.Y);
        Vector2 after = new(sample.After.X, sample.After.Y);
        // Drawing diagonally between two clear snapshots can cut through a step.
        Vector2 aboveStep = new(position.X, Math.Min(before.Y, after.Y));
        if (!DisplayOverlapsTerrain(player, aboveStep, sample)) return aboveStep;

        if (Vector2.DistanceSquared(position, after) < Vector2.DistanceSquared(position, before))
            (before, after) = (after, before);
        if (!DisplayOverlapsTerrain(player, before, sample)) return before;
        return DisplayOverlapsTerrain(player, after, sample) ? position : after;
    }

    private static bool DisplayOverlapsTerrain(Player player, Vector2 position, in DisplaySample sample)
    {
        if (!Collision.SolidCollision(position, player.width, player.height)) return false;

        // The broad test treats a slope as a whole tile. Check the corners of each
        // clipped rectangle against Terraria's actual tile shape, including half blocks.
        const float inset = 0.25f;
        Vector2 min = position + new Vector2(inset);
        Vector2 max = position + new Vector2(player.width - inset, player.height - inset);
        Point first = min.ToTileCoordinates();
        Point last = max.ToTileCoordinates();
        for (int x = first.X; x <= last.X; x++)
        for (int y = first.Y; y <= last.Y; y++)
        {
            if (!WorldGen.InWorld(x, y, 1)) continue;
            Tile tile = Main.tile[x, y];
            if (Main.tileSolidTop[tile.TileType]) continue;
            // Door packets update the world immediately, while the mirror plays older
            // positions. An authoritative endpoint inside this cell proves the door
            // did not block the recorded passage. Extrapolation has no such bracket.
            if (tile.HasTile && tile.TileType == TileID.ClosedDoor &&
                sample.Before.Sequence != sample.After.Sequence &&
                (SnapshotOverlapsTile(player, sample.Before, x, y, inset) ||
                 SnapshotOverlapsTile(player, sample.After, x, y, inset))) continue;
            float left = Math.Max(min.X, x * 16);
            float top = Math.Max(min.Y, y * 16);
            float right = Math.Min(max.X, MathF.BitDecrement((x + 1) * 16f));
            float bottom = Math.Min(max.Y, MathF.BitDecrement((y + 1) * 16f));
            if (Collision.IsWorldPointSolid(new Vector2(left, top), true) ||
                Collision.IsWorldPointSolid(new Vector2(right, top), true) ||
                Collision.IsWorldPointSolid(new Vector2(left, bottom), true) ||
                Collision.IsWorldPointSolid(new Vector2(right, bottom), true))
                return true;
        }
        return false;
    }

    private static bool SnapshotOverlapsTile(Player player, in SyncSnapshot snapshot, int x, int y, float inset) =>
        snapshot.X + inset < (x + 1) * 16 && snapshot.X + player.width - inset >= x * 16 &&
        snapshot.Y + inset < (y + 1) * 16 && snapshot.Y + player.height - inset >= y * 16;

    private void ApplyMirrorLife()
    {
        if (mirror == null) return;
        mirror.dead = PanelDead;
        mirror.statLife = mirrorLife;
        mirror.statLifeMax2 = mirrorMaxLife;
    }

    private void ApplyMirrorAnimation()
    {
        if (mirror == null) return;
        ulong elapsed = Main.GameUpdateCount - mirrorAnimationReceivedAt;
        int animation = mirror.dead || elapsed >= (ulong)Math.Max(0, mirrorServerAnimation)
            ? 0 : mirrorServerAnimation - (int)elapsed;
        mirror.itemAnimation = animation;
        mirror.itemAnimationMax = animation > 0 ? mirrorServerAnimationMax : 0;
        if (animation == 0)
        {
            // Native client updates must not leave an old use animation visible after a server stop.
            mirror.itemTime = mirror.itemTimeMax = 0;
            if (mirrorPose.Swing.HasValue) ClearSwingPose(mirror);
        }
        else if (mirrorPose.Swing is { } swing)
        {
            mirror.itemLocation = mirror.position + new Vector2(swing.OffsetX, swing.OffsetY);
            mirror.itemRotation = swing.Rotation;
        }
    }

    private static void ClearSwingPose(Player player)
    {
        player.itemRotation = 0;
        player.itemLocation = player.Center;
    }

    private static void ApplyCorpse(Player player, CorpsePoseWire pose)
    {
        ApplyPart(pose.Head, out player.headPosition, out player.headVelocity, out player.headRotation);
        ApplyPart(pose.Body, out player.bodyPosition, out player.bodyVelocity, out player.bodyRotation);
        ApplyPart(pose.Legs, out player.legPosition, out player.legVelocity, out player.legRotation);
    }

    private static void ApplyPart(CorpsePartWire part, out Vector2 position, out Vector2 velocity, out float rotation)
    {
        position = new Vector2(part.X, part.Y);
        velocity = new Vector2(part.VelocityX, part.VelocityY);
        rotation = part.Rotation;
    }

    private static CorpsePartWire CapturePart(Vector2 position, Vector2 velocity, float rotation) =>
        new(position.X, position.Y, velocity.X, velocity.Y, rotation);

    private static AvatarPoseWire CapturePose(Player actor, Item held)
    {
        if (actor.dead)
            return new AvatarPoseWire(new CorpsePoseWire(
                CapturePart(actor.headPosition, actor.headVelocity, actor.headRotation),
                CapturePart(actor.bodyPosition, actor.bodyVelocity, actor.bodyRotation),
                CapturePart(actor.legPosition, actor.legVelocity, actor.legRotation)), null);
        if (actor.itemAnimation <= 0 || !NativeCombat.HasServerSwingPose(actor, held)) return default;
        Vector2 offset = actor.itemLocation - actor.position;
        return new AvatarPoseWire(null, new SwingPoseWire(offset.X, offset.Y, actor.itemRotation));
    }

    internal void PrintDiagnostics(CommandCaller caller)
    {
        StartDisplayDiagnostics();
        caller.Reply($"[TPA] 显示诊断 snapshots={display.ReceivedCount} dup={display.DuplicateCount} " +
            $"late={display.OutOfOrderCount} extrap={display.ExtrapolatedFrames} stale={display.StaleFrames} " +
            $"teleport={display.TeleportCount} correction_last={display.LastCorrection:F1} max={display.MaxCorrection:F1}");
        var recent = display.RecentCorrections;
        for (int i = Math.Max(0, recent.Count - 5); i < recent.Count; i++)
            caller.Reply($"[TPA] seq={recent[i].Sequence} tick={recent[i].ServerTick} " +
                $"offset={recent[i].Offset:F1} t={recent[i].Time:F2}");
    }

    internal void StartDisplayDiagnostics() => displayDiagnosticTicks = 1200;

    private void SendAppearance(int toClient = -1)
    {
        if (Main.netMode != NetmodeID.Server || Demo.Actor is not { } actor || Mod == null) return;
        var packet = Mod.GetPacket();
        WriteAppearance(packet, actor);
        packet.Send(toClient);
    }

    private void WriteAppearance(BinaryWriter packet, Player actor)
    {
        packet.Write(AppearanceSyncKind);
        packet.Write(AppearanceProtocolVersion);
        packet.Write((short)actor.whoAmI);
        packet.Write(appearanceRevision);
        CompanionAppearanceNative.CaptureFrom(actor).Write(packet);
        Demo.Role.Write(packet);
    }

    private void ApplyPendingOrRequestAppearance(int slot, int serverRev)
    {
        if (mirror == null || mirrorSlot != slot) return;
        if (pendingAppearance is { } pending && pending.Slot == slot && pending.Revision >= mirrorAppearanceRevision)
        {
            CompanionAppearanceNative.ApplyTo(mirror, pending.Appearance);
            mirrorAppearance = CompanionAppearanceNative.CaptureFrom(mirror);
            if (pending.Role is { } syncedRole) mirrorRole = syncedRole;
            mirrorAppearanceRevision = pending.Revision;
        }
        if (serverRev > 0 && serverRev != mirrorAppearanceRevision &&
            Mod != null && Netplay.Connection?.Socket != null &&
            (lastAppearanceRequestTick == 0 || Main.GameUpdateCount - lastAppearanceRequestTick >= 30))
        {
            lastAppearanceRequestTick = Main.GameUpdateCount;
            Request("appearance_sync");
        }
    }

    private void SendState(int toClient = -1)
    {
        if (Main.netMode != NetmodeID.Server || Mod == null) return;
        var packet = Mod.GetPacket();
        WriteStateCore(packet, updateBroadcastOrigin: toClient < 0);
        packet.Send(toClient);
    }

    private void WriteState(BinaryWriter packet) => WriteStateCore(packet, updateBroadcastOrigin: true);

    private void WriteStateCore(BinaryWriter packet, bool updateBroadcastOrigin)
    {
        packet.Write(StateKind);
        var actor = Demo.Actor;
        packet.Write((short)(actor?.whoAmI ?? -1));
        if (actor != null)
        {
            // The server marks a jump on its fixed 6-tick cadence; normal movement cannot reach 96 px.
            bool teleported = updateBroadcastOrigin && hasSentPosition &&
                Vector2.Distance(lastSentPosition, actor.position) > DisplaySync.DefaultTeleportDistance;
            if (updateBroadcastOrigin)
            {
                lastSentPosition = actor.position;
                hasSentPosition = true;
            }
            packet.Write(actor.position.X); packet.Write(actor.position.Y);
            packet.Write(actor.velocity.X); packet.Write(actor.velocity.Y);
            packet.Write((sbyte)actor.direction); packet.Write((byte)actor.team); packet.Write(actor.statLife);
            packet.Write(stateSequence++);
            packet.Write((long)Main.GameUpdateCount);
            packet.Write((byte)(teleported ? 1 : 0));
            Item held = actor.HeldItem;
            new HeldItemWire(actor.selectedItem, held.type, held.prefix, held.stack).Write(packet);
            var tasks = ModContent.GetInstance<MultiplayerTasks>();
            var (constructionRemaining, constructionDuration) = tasks.ConstructionAnimation;
            packet.Write(constructionRemaining > 0 ? constructionRemaining : actor.itemAnimation);
            packet.Write(constructionRemaining > 0 ? constructionDuration : actor.itemAnimationMax);
            packet.Write((short)ControllerSlot);
            packet.Write(actor.statLifeMax2);
            packet.Write(actor.dead ? actor.respawnTimer : 0);
            packet.Write(TestControlsEnabled);
            CapturePose(actor, held).Write(packet);
            packet.Write(tasks.Activity);
            packet.Write(actor.statMana);
            packet.Write(actor.statManaMax2);
            for (int i = 0; i < 10; i++)
            {
                Item worn = actor.armor[i];
                new HeldItemWire(i, worn.type, worn.prefix, worn.stack).Write(packet);
            }
            for (int i = 0; i < 5; i++)
            {
                Item worn = actor.miscEquips[i];
                new HeldItemWire(10 + i, worn.type, worn.prefix, worn.stack).Write(packet);
            }
            packet.Write(actor.mount.Active ? actor.mount.Type : -1);
            byte pets = 0;
            for (int i = 0; i < SurvivalEquipment.PetBuffs.Length; i++)
                if (actor.HasBuff(SurvivalEquipment.PetBuffs[i])) pets |= (byte)(1 << i);
            packet.Write(pets);
            packet.Write(appearanceRevision);
            packet.Write(Demo.Role.PackStateFlags(CompanionDifficultyScaling.GetModeSwitchBlockReason(actor, Demo) != null));
        }
        else hasSentPosition = false;
    }

    // The mirror only carries the displayed held item; the server remains authoritative.
    private void ApplyHeldItem(HeldItemWire held)
    {
        if (mirror == null || held.Slot >= mirror.inventory.Length) return;
        if (hasMirrorHeld && mirrorHeld.Slot == held.Slot && mirrorHeld.Type == held.Type &&
            mirrorHeld.Prefix == held.Prefix && mirrorHeld.Stack == held.Stack) return;
        if (mirrorItemSlot >= 0 && mirrorItemSlot != held.Slot && mirrorItemSlot < mirror.inventory.Length)
            mirror.inventory[mirrorItemSlot].SetDefaults(ItemID.None);
        Item item = mirror.inventory[held.Slot];
        if (held.Type <= 0)
        {
            item.SetDefaults(ItemID.None);
        }
        else
        {
            item.SetDefaults(held.Type);
            // Prefix(int) validates the prefix and applies its stat changes; assigning item.prefix skips both.
            if (held.Prefix != 0) item.Prefix(held.Prefix);
            item.stack = System.Math.Max((short)1, held.Stack);
        }
        mirror.selectedItem = held.Slot;
        mirrorItemSlot = held.Slot;
        mirrorHeld = held;
        hasMirrorHeld = true;
    }

    private void ClearMirror() => ClearMirrorCore(preservePendingSlot: -1);

    private void ClearMirrorCore(int preservePendingSlot)
    {
        display.Reset();
        if (mirror != null && mirrorSlot >= 0 && ReferenceEquals(Main.player[mirrorSlot], mirror))
        {
            mirror.active = false;
            if (previous != null) Main.player[mirrorSlot] = previous;
        }
        mirror = previous = null; mirrorSlot = -1;
        mirrorAppearanceRevision = 0;
        mirrorAppearance = CompanionAppearance.Default;
        mirrorRole = CompanionRoleConfig.Default;
        mirrorModeSwitchBlocked = false;
        if (preservePendingSlot < 0 || pendingAppearance?.Slot != preservePendingSlot)
            pendingAppearance = null;
        lastAppearanceRequestTick = 0;
        mirrorItemSlot = -1;
        hasMirrorHeld = false;
        mirrorController = -1;
        CompanionChatMode = false;
        ConfirmationToken = "";
        mirrorLife = mirrorMaxLife = mirrorMana = mirrorMaxMana = mirrorRespawnTicks = 0;
        mirrorTestControls = false;
        PanelActivity = "";
        PanelInventory = PanelEquipment = [];
        displayDiagnosticTicks = mirrorServerAnimation = mirrorServerAnimationMax = 0;
        mirrorAnimationReceivedAt = 0;
        mirrorPose = default;
        mirrorServerTick = 0;
    }

    public override void OnWorldUnload()
    {
        ClearMirror(); ResetController();
        appearanceRevision = 0;
        hasSentPosition = false; combatDiagnosticTicks = 0;
    }
}
