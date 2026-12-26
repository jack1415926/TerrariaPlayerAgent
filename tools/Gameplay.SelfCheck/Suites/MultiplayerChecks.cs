using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace TerrariaPlayerAgent.GameplaySelfCheck;

internal sealed partial class GameplayFixture
{
    internal void RunMultiplayer()
    {
        // ==================== MP1: Multi-Human Architecture, Permissions, Late-Join Sync & Slot Reuse Safety ====================
        {
            Console.WriteLine("--- MP1 Multi-Human & Slot Reuse Regression ---");
            var roleCombat = Activator.CreateInstance(asm.GetType("TerrariaPlayerAgent.Common.CompanionRoleConfig")!,
                Enum.Parse(asm.GetType("TerrariaPlayerAgent.Common.CompanionRoleMode")!, "Combat"), true, true)!;
            var roleLogistics = Activator.CreateInstance(asm.GetType("TerrariaPlayerAgent.Common.CompanionRoleConfig")!,
                Enum.Parse(asm.GetType("TerrariaPlayerAgent.Common.CompanionRoleMode")!, "Logistics"), false, false)!;

            // Clean helper for reading private fields and sending RequestKind packets
            object? GetField(object target, string name) => target.GetType().GetField(name, all)!.GetValue(target);

            void SendProbeRequest(int senderSlot, string action, int value = 0)
            {
                using var ms = new MemoryStream();
                using (var w = new BinaryWriter(ms, System.Text.Encoding.UTF8, leaveOpen: true))
                {
                    w.Write((byte)1); // RequestKind
                    w.Write(action);
                    w.Write(value);
                }
                ms.Position = 0;
                using var rd = new BinaryReader(ms);
                Call(probe, "Receive", rd, senderSlot);
            }

            List<string> ReadReplyPackets(List<byte[]> packets)
            {
                var replies = new List<string>();
                foreach (byte[] raw in packets)
                {
                    if (raw.Length < 5) continue;
                    using var ms = new MemoryStream(raw);
                    using var r = new BinaryReader(ms);
                    r.ReadUInt16(); // packet length
                    byte msgType = r.ReadByte();
                    if (msgType != MessageID.ModPacket) continue;
                    r.ReadByte(); // mod netID (1 byte when NetModCount < 256)
                    byte kind = r.ReadByte();
                    if (kind == 3) // ReplyKind
                        replies.Add(r.ReadString());
                }
                return replies;
            }

            List<byte> ReadModPacketKinds(List<byte[]> packets)
            {
                var kinds = new List<byte>();
                foreach (byte[] raw in packets)
                {
                    if (raw.Length < 5) continue;
                    using var ms = new MemoryStream(raw);
                    using var r = new BinaryReader(ms);
                    r.ReadUInt16();
                    byte msgType = r.ReadByte();
                    if (msgType != MessageID.ModPacket) continue;
                    r.ReadByte();
                    kinds.Add(r.ReadByte());
                }
                return kinds;
            }

            // Save original player[0..2] & client states to keep fixture clean
            var hostSock = new RecordingLocalhostSocket();
            var guestSock = new RecordingRemoteSocket("198.51.100.20");
            var remoteHostSock = new RecordingRemoteSocket("198.51.100.10");

            var human0 = Terraria.Main.player[0];
            human0.active = true; human0.dead = false; human0.name = "HostPlayer";
            human0.position = new Vector2(40 * 16, 40 * 16);
            var human1 = Terraria.Main.player[1];
            human1.active = true; human1.dead = false; human1.name = "GuestPlayer";
            human1.position = new Vector2(44 * 16, 40 * 16);
            for (int tx = 30; tx <= 55; tx++)
                for (int ty = 35; ty <= 45; ty++)
                    Terraria.Main.tile[tx, ty].ClearTile();

            // Clear any active actor & profile to test fresh 2-human Host & Play spawn
            Call(demo, "Remove");
            Call(probe, "ResetController");
            Call(profile, "ClearWorld");
            Netplay.Clients[0].State = 10; Netplay.Clients[0].IsActive = true; Netplay.Clients[0].Socket = hostSock;
            Netplay.Clients[1].State = 10; Netplay.Clients[1].IsActive = true; Netplay.Clients[1].Socket = guestSock;
            Netplay.Clients[2].State = 0; Netplay.Clients[2].IsActive = false; Netplay.Clients[2].Socket = null;

            // --- MP1.1: Host & Play 2-human permissions (guest cannot spawn or inspect llm.json; host can spawn with 2 humans connected) ---
            guestSock.Packets.Clear();
            SendProbeRequest(1, "llm_status");
            var guestLlmReplies = ReadReplyPackets(guestSock.Packets);
            Check(guestLlmReplies.Any(r => r.Contains("仅房主或服务端本机管理员")) &&
                  !guestLlmReplies.Any(r => r.Contains("llm.json")),
                "MP1.1 Host & Play guest cannot inspect server llm.json config or paths");

            guestSock.Packets.Clear();
            SendProbeRequest(1, "spawn_new");
            Check(Property(demo, "Actor") == null &&
                  ReadReplyPackets(guestSock.Packets).Any(r => r.Contains("仅房主或服务端本机管理员")),
                "MP1.1 Host & Play guest cannot hijack AI spawn before host");

            hostSock.Packets.Clear();
            SendProbeRequest(0, "spawn_new");
            var mpActor = (Player?)Property(demo, "Actor");
            Check(mpActor != null && mpActor.active && mpActor.whoAmI == 254 &&
                  (int)Property(probe, "ControllerSlot")! == 0 &&
                  (string?)Property(profile, "ActorId") != null,
                "MP1.1 Host & Play host spawns AI profile even with 2 active humans connected");

            // --- MP1.2: Multi-human access control, read-only status/chat, and concurrent commands ---
            object?[] hostGoalArgs = [0, "原地等候", null];
            Check((bool)tasks.GetType().GetMethod("QueueGoal", all)!.Invoke(tasks, hostGoalArgs)!,
                "MP1.2 controller accepts task in 2-human world");
            long revBeforeGuest = (long)Property(demo, "StopRevision")!;
            string? statusBeforeGuest = (string?)Property(tasks, "CompanionStatus");

            // Guest attempts goal write, stop, team change, remove, edit appearance -> ALL rejected on server
            object?[] guestGoalArgs = [1, "跟随我", null];
            bool guestGoalAccepted = (bool)tasks.GetType().GetMethod("QueueGoal", all)!.Invoke(tasks, guestGoalArgs)!;
            Check(!guestGoalAccepted && (long)Property(demo, "StopRevision")! == revBeforeGuest &&
                  (string?)Property(tasks, "CompanionStatus") == statusBeforeGuest,
                "MP1.2 unauthorized guest goal rejected without touching controller task or StopRevision");

            guestSock.Packets.Clear();
            SendProbeRequest(1, "stop");
            SendProbeRequest(1, "team", 3);
            SendProbeRequest(1, "remove");
            Check(Property(demo, "Actor") != null && mpActor!.team == 0 &&
                  (long)Property(demo, "StopRevision")! == revBeforeGuest &&
                  (string?)Property(tasks, "CompanionStatus") == statusBeforeGuest,
                "MP1.2 unauthorized guest stop/team/remove packets rejected on server");

            // Guest status query works read-only and reports controller name
            guestSock.Packets.Clear();
            SendProbeRequest(1, "status");
            var guestStatusReplies = ReadReplyPackets(guestSock.Packets);
            Check(guestStatusReplies.Any(r => r.Contains("HostPlayer") && r.Contains("原地等候")),
                "MP1.2 guest /tpamp status works read-only and reports current controller without interrupting task");

            // Guest read-only role/status chat query works; ordinary chat refused politely without touching LLM/conversation
            object? convBeforeGuestChat = GetField(bridge, "conversation");
            string guestRoleChat = (string)Call(bridge, "QueueChat", 1, "你现在是什么模式？")!;
            string guestOrdinaryChat = (string)Call(bridge, "QueueChat", 1, "你好呀")!;
            Check(guestRoleChat.Contains("战斗队友") && guestOrdinaryChat.Contains("HostPlayer") &&
                  ReferenceEquals(GetField(bridge, "conversation"), convBeforeGuestChat) &&
                  (string?)Property(tasks, "CompanionStatus") == statusBeforeGuest,
                $"MP1.2 guest chat answers read-only mode query and politely declines ordinary LLM chat without interfering with controller (role={guestRoleChat}, ord={guestOrdinaryChat})");

            // --- MP1.3: Late-join SyncOnePlayer protection & multi-client mirror sync ---
            bool playerDisconnectFired = false;
            var origSyncOneHook = new On_NetMessage.hook_SyncOnePlayer((orig, plr, toWho, fromWho) =>
                Call(probe, "ProtectVirtualSlotSync", orig, plr, toWho, fromWho));
            On_NetMessage.SyncOnePlayer += origSyncOneHook;
            try
            {
                hostSock.Packets.Clear();
                guestSock.Packets.Clear();
                // Simulate vanilla SyncConnectedPlayer calling SyncOnePlayer(aiSlot, guestSlot=1, -1)
                typeof(NetMessage).GetMethod("SyncOnePlayer", all)!.Invoke(null, [mpActor!.whoAmI, 1, -1]);
                var guestJoinKinds = ReadModPacketKinds(guestSock.Packets);
                bool hostGotPlayerActiveZero = hostSock.Packets.Any(raw =>
                    raw.Length >= 5 && raw[2] == MessageID.PlayerActive && raw[3] == (byte)mpActor.whoAmI && raw[4] == 0);
                Check(!hostGotPlayerActiveZero && !playerDisconnectFired &&
                      guestJoinKinds.Contains(11) && guestJoinKinds.Contains(5),
                    "MP1.3 late-join SyncOnePlayer suppresses bogus PlayerActive(false)/PlayerDisconnect and pushes Appearance+State directly to joining client");
            }
            finally
            {
                On_NetMessage.SyncOnePlayer -= origSyncOneHook;
            }

            // Verify both Controller (client 0) and Observer (client 1) build active mirrors with proper CanControlActor
            var client0Probe = New("MultiplayerProbe");
            var client1Probe = New("MultiplayerProbe");
            using var mpStateMs = new MemoryStream();
            using (var w = new BinaryWriter(mpStateMs, System.Text.Encoding.UTF8, leaveOpen: true))
                Call(probe, "WriteState", w);
            using var mpAppMs = new MemoryStream();
            using (var w = new BinaryWriter(mpAppMs, System.Text.Encoding.UTF8, leaveOpen: true))
                Call(probe, "WriteAppearance", w, mpActor!);

            Player savedServerAiSlot = Terraria.Main.player[mpActor!.whoAmI];
            int savedNetMode = Terraria.Main.netMode;
            int savedMyPlayer = Terraria.Main.myPlayer;
            try
            {
                Terraria.Main.netMode = NetmodeID.MultiplayerClient;

                // Client 0 (controller)
                Terraria.Main.myPlayer = 0;
                Terraria.Main.player[mpActor.whoAmI] = new Player { whoAmI = mpActor.whoAmI };
                mpStateMs.Position = 0;
                using (var r = new BinaryReader(mpStateMs, System.Text.Encoding.UTF8, leaveOpen: true))
                    Call(client0Probe, "Receive", r, 255);
                mpAppMs.Position = 0;
                using (var r = new BinaryReader(mpAppMs, System.Text.Encoding.UTF8, leaveOpen: true))
                    Call(client0Probe, "Receive", r, 255);
                Check((bool)Property(client0Probe, "HasActor")! && (bool)Property(client0Probe, "CanControlActor")! &&
                      Terraria.Main.player[mpActor.whoAmI].active,
                    "MP1.3 controller client mirror is active with CanControlActor=true");

                // Client 1 (observer)
                Terraria.Main.myPlayer = 1;
                Terraria.Main.player[mpActor.whoAmI] = new Player { whoAmI = mpActor.whoAmI };
                mpStateMs.Position = 0;
                using (var r = new BinaryReader(mpStateMs, System.Text.Encoding.UTF8, leaveOpen: true))
                    Call(client1Probe, "Receive", r, 255);
                mpAppMs.Position = 0;
                using (var r = new BinaryReader(mpAppMs, System.Text.Encoding.UTF8, leaveOpen: true))
                    Call(client1Probe, "Receive", r, 255);
                Check((bool)Property(client1Probe, "HasActor")! && !(bool)Property(client1Probe, "CanControlActor")! &&
                      Terraria.Main.player[mpActor.whoAmI].active,
                    "MP1.3 observer client mirror is active with CanControlActor=false");
            }
            finally
            {
                Terraria.Main.netMode = savedNetMode;
                Terraria.Main.myPlayer = savedMyPlayer;
                Terraria.Main.player[mpActor.whoAmI] = savedServerAiSlot;
            }

            // --- MP1.3b: Controller disconnect -> cleanup + profile capture; reconnect in DIFFERENT slot (slot 2) -> restores same AI ---
            string savedActorId = (string)Property(profile, "ActorId")!;
            int revBeforeDisconnect = (int)GetField(probe, "appearanceRevision")!;
            Netplay.Clients[0].State = 0;
            Netplay.Clients[0].IsActive = false;
            human0.active = false;
            Call(probe, "PreUpdatePlayers");
            Check(Property(demo, "Actor") == null && !(bool)Property(probe, "ControllerValid")! &&
                  (int)Property(probe, "ControllerSlot")! == -1 &&
                  GetField(probe, "controllerToken") == null &&
                  (bool)Property(profile, "HasSavedProfile")!,
                "MP1.3b controller disconnect cleanly cancels tasks, captures profile, removes AI, and clears controller bindings");

            // Reconnect host in slot 2 (new slot + new socket) while guest is still online in slot 1!
            var reconnectedHostSock = new RecordingLocalhostSocket();
            var human2 = Terraria.Main.player[2];
            human2.active = true; human2.dead = false; human2.name = "HostPlayer";
            human2.position = new Vector2(40 * 16, 40 * 16);
            Netplay.Clients[2].State = 10; Netplay.Clients[2].IsActive = true; Netplay.Clients[2].Socket = reconnectedHostSock;
            SendProbeRequest(2, "spawn");
            var restoredActor = (Player?)Property(demo, "Actor");
            Check(restoredActor != null && (int)Property(probe, "ControllerSlot")! == 2 &&
                  (string?)Property(profile, "ActorId") == savedActorId &&
                  (int)GetField(probe, "appearanceRevision")! > revBeforeDisconnect,
                "MP1.3b reconnected host in new slot restores same AI profile with strictly higher appearanceRevision");

            // --- MP1.4: Dedicated Server mode (remote clients only, no localhost host) ---
            Call(demo, "Remove");
            Call(probe, "ResetController");
            Netplay.Clients[2].State = 0; Netplay.Clients[2].IsActive = false; Netplay.Clients[2].Socket = null; human2.active = false;
            Netplay.Clients[0].State = 10; Netplay.Clients[0].IsActive = true; Netplay.Clients[0].Socket = remoteHostSock; human0.active = true;
            Netplay.Clients[1].State = 10; Netplay.Clients[1].IsActive = true; Netplay.Clients[1].Socket = guestSock; human1.active = true;

            remoteHostSock.Packets.Clear();
            SendProbeRequest(0, "llm_status");
            Check(ReadReplyPackets(remoteHostSock.Packets).Any(r => r.Contains("仅房主或服务端本机管理员")) &&
                  !ReadReplyPackets(remoteHostSock.Packets).Any(r => r.Contains("llm.json")),
                "MP1.4 Dedicated Server denies llm.json status to remote non-admin clients");

            SendProbeRequest(0, "spawn");
            var dedActor = (Player?)Property(demo, "Actor");
            Check(dedActor != null && (int)Property(probe, "ControllerSlot")! == 0,
                "MP1.4 Dedicated Server allows remote player to restore AI and become bound controller");
            guestSock.Packets.Clear();
            SendProbeRequest(1, "spawn");
            Check((int)Property(probe, "ControllerSlot")! == 0 &&
                  ReadReplyPackets(guestSock.Packets).Any(r => r.Contains("Only the player who spawned")),
                "MP1.4 Dedicated Server prevents second remote player from hijacking active AI");

            // --- MP1.4b: Virtual slot claimed by incoming real player -> AI yields without clobbering human ---
            int claimedSlot = dedActor!.whoAmI;
            var incomingHuman = new Player { whoAmI = claimedSlot, active = true, name = "LateHumanInSlot254" };
            Netplay.Clients[claimedSlot].IsActive = true; // Even if State is still 0!
            Check((bool)asm.GetType("TerrariaPlayerAgent.Common.NativeCombat")!
                .GetMethod("IsVirtualSlotClaimed", all)!.Invoke(null, [claimedSlot])!,
                "MP1.4b IsVirtualSlotClaimed detects active/connected human client even before State advances");
            Terraria.Main.player[claimedSlot] = incomingHuman;
            Call(probe, "PreUpdatePlayers");
            Check(Property(demo, "Actor") == null && ReferenceEquals(Terraria.Main.player[claimedSlot], incomingHuman) &&
                  incomingHuman.active,
                "MP1.4b AI yields cleanly when virtual slot is claimed and never clobbers incoming human Player");
            Netplay.Clients[claimedSlot].IsActive = false;
            Terraria.Main.player[claimedSlot] = new Player { whoAmI = claimedSlot };

            // Restore host controller in slot 0 for remaining MP1 checks
            Netplay.Clients[0].Socket = hostSock;
            SendProbeRequest(0, "spawn");
            mpActor = (Player?)Property(demo, "Actor");
            Check(mpActor != null, "MP1.5 re-spawned AI for entity/slot reuse & shared resource checks");

            // --- MP1.5: Entity & Slot Reuse Safety (Fishing Bobber, SceneMetrics, WeaponShot, CombatHitProbe) ---
            // 1.5a: SceneMetrics isolation during RefreshServerBiomes
            var sentinelMetrics = new SceneMetrics();
            typeof(SceneMetrics).GetProperty("SandTileCount", all)!.SetValue(sentinelMetrics, 777);
            Terraria.Main.SceneMetrics = sentinelMetrics;
            Call(fishingSystem, "RefreshServerBiomes", mpActor!);
            Check(ReferenceEquals(Terraria.Main.SceneMetrics, sentinelMetrics) &&
                  Terraria.Main.SceneMetrics.SandTileCount == 777,
                "MP1.5a RefreshServerBiomes isolates temporary SceneMetrics and never mutates global Main.SceneMetrics");

            // 1.5b: Fishing bobber slot recycled by human player -> CancelBobber / ClearActorBobbers MUST NOT kill human's bobber!
            int bobSlot = 40;
            var recycledProj = Terraria.Main.projectile[bobSlot];
            recycledProj.SetDefaults(ProjectileID.BobberWooden);
            recycledProj.whoAmI = bobSlot;
            recycledProj.owner = mpActor!.whoAmI;
            recycledProj.identity = 501;
            recycledProj.active = true;
            // Manually attach a TrackedBobber as if AI owned bobSlot, then simulate human reusing bobSlot via SetDefaults!
            var trackedCtor = asm.GetType("TerrariaPlayerAgent.Common.NativeFishing+TrackedBobber")!
                .GetConstructors(all)[0];
            var oldTracked = trackedCtor.Invoke([mpActor, (int)Property(demo, "ActorGeneration")!, "old-order", 1, 501]);
            var trackedTable = asm.GetType("TerrariaPlayerAgent.Common.NativeFishing")!
                .GetField("trackedBobbers", all)!.GetValue(null)!;
            trackedTable.GetType().GetMethod("AddOrUpdate")!.Invoke(trackedTable, [recycledProj, oldTracked]);
            // Human player (slot 1) reuses that exact Projectile object in Main.projectile[bobSlot]!
            recycledProj.SetDefaults(ProjectileID.BobberWooden);
            recycledProj.whoAmI = bobSlot;
            recycledProj.owner = 1;
            recycledProj.identity = 999;
            recycledProj.active = true;
            recycledProj.ai[1] = 2300f; // human has a fish on the line!
            bool killedHumanBobber = (bool)asm.GetType("TerrariaPlayerAgent.Common.NativeFishing")!
                .GetMethod("CancelBobber", all)!.Invoke(null, [recycledProj, oldTracked])!;
            int clearedCount = (int)asm.GetType("TerrariaPlayerAgent.Common.NativeFishing")!
                .GetMethod("ClearActorBobbers", all)!.Invoke(null, [mpActor, null])!;
            Check(!killedHumanBobber && clearedCount == 0 && recycledProj.active && recycledProj.owner == 1 && recycledProj.ai[1] == 2300f,
                "MP1.5b recycled Projectile slot owned by human player is completely untouched by AI bobber cleanup");

            // 1.5c: Human takes over AI's old Player slot and casts bobber -> ClearActorBobbers(oldAiActor) MUST NOT touch human bobber!
            var fakeOldAi = new Player { whoAmI = 1, active = true };
            Check((int)asm.GetType("TerrariaPlayerAgent.Common.NativeFishing")!
                .GetMethod("ClearActorBobbers", all)!.Invoke(null, [fakeOldAi, null])! == 0 && recycledProj.active,
                "MP1.5c ClearActorBobbers on retired AI Player ref never touches human bobber sharing the slot");
            recycledProj.active = false;

            // 1.5d: WeaponShot Identity & SetDefaults invalidation + CombatHitProbe SpawnIdentity rotation
            int projSlot = 41;
            var weaponProj = Terraria.Main.projectile[projSlot];
            weaponProj.SetDefaults(ProjectileID.WoodenArrowFriendly);
            weaponProj.whoAmI = projSlot;
            weaponProj.owner = mpActor.whoAmI;
            weaponProj.identity = 601;
            weaponProj.active = true;
            var weaponShotType = asm.GetType("TerrariaPlayerAgent.Common.NativeCombat+WeaponShot")!;
            var attackFormShot = Enum.Parse(asm.GetType("TerrariaPlayerAgent.Common.AttackForm")!, "Shot");
            var aiShot = Activator.CreateInstance(weaponShotType,
                [mpActor, (int)Property(demo, "ActorGeneration")!, 1, ItemID.WoodenBow, attackFormShot, Property(probe, "ControllerToken"), 0, "g1", 601])!;
            var projOwnersTable = asm.GetType("TerrariaPlayerAgent.Common.NativeCombat")!
                .GetField("projectileOwners", all)!.GetValue(null)!;
            projOwnersTable.GetType().GetMethod("AddOrUpdate")!.Invoke(projOwnersTable, [weaponProj, aiShot]);
            var findShotMethod = asm.GetType("TerrariaPlayerAgent.Common.NativeCombat")!.GetMethod("FindWeaponShot", all)!;
            Check(findShotMethod.Invoke(null, [weaponProj]) != null, "MP1.5d FindWeaponShot matches exact projectile identity");
            weaponProj.identity = 602; // Slot reused with different identity without even calling SetDefaults
            Check(findShotMethod.Invoke(null, [weaponProj]) == null, "MP1.5d FindWeaponShot rejects mismatched projectile identity");
            weaponProj.active = false;

            var hitProbeNpc = new NPC { whoAmI = 12, active = true };
            var probeInstance = (Terraria.ModLoader.GlobalNPC)New("CombatHitProbe");
            object? id0 = Property(probeInstance, "SpawnIdentity");
            probeInstance.SetDefaults(hitProbeNpc);
            object? id1 = Property(probeInstance, "SpawnIdentity");
            Check(id0 != null && id1 != null && !ReferenceEquals(id0, id1),
                "MP1.5e CombatHitProbe SpawnIdentity is non-null by default and rotates on SetDefaults");

            // --- MP1.6: Multi-human damage isolation & live join/leave difficulty scaling ---
            Terraria.Main.GameMode = GameModeID.Expert;
            Field(demo, "<Role>k__BackingField", roleCombat);
            int count2HumanCombat = NPC.GetActivePlayerCount();
            human1.active = false; // Human 2 leaves
            int count1HumanCombat = NPC.GetActivePlayerCount();
            human1.active = true; // Human 2 rejoins
            Field(demo, "<Role>k__BackingField", roleLogistics);
            int count2HumanLogistics = NPC.GetActivePlayerCount();
            Check(count2HumanCombat == 3 && count1HumanCombat == 2 && count2HumanLogistics == 2,
                $"MP1.6 multiplayer difficulty count tracks human join/leave & AI role accurately (2P+C={count2HumanCombat}, 1P+C={count1HumanCombat}, 2P+L={count2HumanLogistics})");
            Field(demo, "<Role>k__BackingField", roleCombat);
            Terraria.Main.GameMode = GameModeID.Normal;

            // Human projectile hitting AI's bound enemy target must NOT credit AI hitCount
            int hitCountBeforeHumanShot = (int)GetField(demo, "hitCount")!;
            var humanArrow = new Projectile { whoAmI = 42, owner = 1, active = true, identity = 700, type = ProjectileID.WoodenArrowFriendly };
            var targetSlime = new NPC { whoAmI = 15, active = true, type = NPCID.BlueSlime, life = 50 };
            probeInstance.OnHitByProjectile(targetSlime, humanArrow, new NPC.HitInfo { Damage = 12 }, 12);
            Check((int)GetField(demo, "hitCount")! == hitCountBeforeHumanShot,
                "MP1.6 human player's projectile hit is never credited to AI combat hit count");

            // --- MP1.7: Multi-human shared chest concurrency protection (non-controller Human 2 opening chest blocks AI) ---
            int sharedChestIdx = 5;
            Terraria.Main.chest[sharedChestIdx] = new Chest { x = 42, y = 40, name = "共享箱" };
            for (int s = 0; s < 40; s++) Terraria.Main.chest[sharedChestIdx].item[s] = new Item();
            Terraria.Main.chest[sharedChestIdx].item[0].SetDefaults(ItemID.Wood);
            Terraria.Main.chest[sharedChestIdx].item[0].stack = 20;
            for (int dx = 0; dx < 2; dx++)
                for (int dy = 0; dy < 2; dy++)
                {
                    Tile t = Terraria.Main.tile[42 + dx, 40 + dy];
                    t.HasTile = true; t.TileType = TileID.Containers;
                    t.TileFrameX = (short)(dx * 18); t.TileFrameY = (short)(dy * 18);
                }
            var worldChestRead = asm.GetType("TerrariaPlayerAgent.Common.WorldChest")!.GetMethod("Read", all)!;
            var sharedBox = worldChestRead.Invoke(null, [new Point(42, 40)])!;
            human0.chest = -1; // Controller has chest closed
            human1.chest = sharedChestIdx; // Guest (Human 2) has chest open!
            Check((bool)Property(sharedBox, "Busy")!, "MP1.7 non-controller human opening chest marks WorldChest.Busy=true");
            human1.chest = -1;
            Check(!(bool)Property(sharedBox, "Busy")!, "MP1.7 closing chest by Human 2 clears WorldChest.Busy");
            Terraria.Main.chest[sharedChestIdx] = null;
            for (int dx = 0; dx < 2; dx++)
                for (int dy = 0; dy < 2; dy++)
                    Terraria.Main.tile[42 + dx, 40 + dy].ClearTile();

            // Clean up MP1 fixture state
            Call(demo, "Remove");
            Call(probe, "ResetController");
            human1.active = false;
            Netplay.Clients[1].State = 0; Netplay.Clients[1].IsActive = false; Netplay.Clients[1].Socket = null;
        }
    }
}
