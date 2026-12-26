using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace TerrariaPlayerAgent.GameplaySelfCheck;

internal sealed partial class GameplayFixture
{
    internal void RunRole()
    {
        // =========================================================================
        // 15.2P: AI Companion Role (Combat / Logistics) & Native Multiplayer Scaling
        // =========================================================================
        {
            var roleConfigType = asm.GetType("TerrariaPlayerAgent.Common.CompanionRoleConfig")!;
            var roleCombat = roleConfigType.GetField("Combat", all)!.GetValue(null)!;
            var roleLogistics = roleConfigType.GetField("Logistics", all)!.GetValue(null)!;
            var appType = asm.GetType("TerrariaPlayerAgent.Common.CompanionAppearance")!;
            var appDefault = appType.GetField("Default", all)!.GetValue(null)!;
            var appNative = asm.GetType("TerrariaPlayerAgent.Common.CompanionAppearanceNative")!;
            var captureApp = appNative.GetMethod("CaptureFrom", all)!;

            // Ensure clean server & player state for scaling matrix.
            Terraria.Main.netMode = NetmodeID.Server;
            Terraria.Main.myPlayer = 255;
            Terraria.Main.invasionType = 0;
            Terraria.Main.invasionSize = 0;
            Terraria.Main.invasionSizeStart = 0;
            Terraria.Main.invasionDelay = 0;
            Terraria.Main.pumpkinMoon = false;
            Terraria.Main.snowMoon = false;
            Terraria.Main.getGoodWorld = false;
            Terraria.Main.hardMode = false;
            Terraria.NPC.MoonLordCountdown = 0;
            Terraria.NPC.LunarApocalypseIsUp = false;
            Terraria.Main.CurrentFrameFlags.AnyActiveBossNPC = false;
            for (int i = 0; i < Terraria.Main.maxNPCs; i++) Terraria.Main.npc[i] = new NPC();
            for (int i = 0; i < Terraria.Main.maxProjectiles; i++) Terraria.Main.projectile[i] = new Projectile();
            for (int i = 0; i < 255; i++)
            {
                Terraria.Main.player[i] = new Player { whoAmI = i, active = false };
                Netplay.Clients[i] ??= new RemoteClient();
                Netplay.Clients[i].State = 0;
            }
            Terraria.Main.player[0] = owner;
            owner.active = true;
            owner.dead = false;
            owner.ConsumedLifeCrystals = 5; // 200 HP -> eligible for invasions
            Netplay.Clients[0].State = 10;
            Netplay.Clients[0].Socket = new LocalhostTestSocket();
            Field(probe, "controller", 0);
            Field(probe, "controllerPlayer", owner);
            Field(probe, "controllerSocket", Netplay.Clients[0].Socket);
            Field(probe, "controllerToken", "role-fixture");
            actor.active = true;
            actor.dead = false;
            actor.statLifeMax = actor.statLifeMax2 = 100;
            actor.statLife = 100;
            actor.ConsumedLifeCrystals = 0;
            Terraria.Main.player[actor.whoAmI] = actor;
            Field(demo, "<Actor>k__BackingField", actor);
            Field(demo, "<Role>k__BackingField", roleCombat);

            // Hook a sample GlobalNPC into NPCLoader.HookApplyDifficultyAndPlayerScaling to verify 3rd-party Mod hooks receive adjusted counts.
            var scalingProbeGlobal = new RoleScalingGlobalNpcProbe();
            typeof(Terraria.ModLoader.GlobalType<Terraria.ModLoader.GlobalNPC>).GetProperty("PerEntityIndex", all)!.SetValue(scalingProbeGlobal, (short)-1);
            var npcLoaderType = typeof(Terraria.ModLoader.NPCLoader);
            var scalingHookList = npcLoaderType.GetField("HookApplyDifficultyAndPlayerScaling", all)!.GetValue(null)!;
            var prevHookGlobals = scalingHookList.GetType().GetField("hookGlobals", all)!.GetValue(scalingHookList);
            var prevHookByType = scalingHookList.GetType().GetField("hookGlobalsByType", all)!.GetValue(scalingHookList);
            var perNpcType = new Terraria.ModLoader.GlobalNPC[Terraria.ModLoader.NPCLoader.NPCCount][];
            Array.Fill(perNpcType, new Terraria.ModLoader.GlobalNPC[] { scalingProbeGlobal });
            scalingHookList.GetType().GetField("hookGlobals", all)!.SetValue(scalingHookList, new Terraria.ModLoader.GlobalNPC[] { scalingProbeGlobal });
            scalingHookList.GetType().GetField("hookGlobalsByType", all)!.SetValue(scalingHookList, perNpcType);

            int savedGameMode = Terraria.Main.GameMode;
            (int LifeMax, int ScaledFor, int ModHookPlayers, float ModHookBalance) SampleNpc(int npcType, int gameMode)
            {
                Terraria.Main.GameMode = gameMode;
                scalingProbeGlobal.Reset();
                var sample = new NPC();
                sample.SetDefaults(npcType);
                return (sample.lifeMax, sample.statsAreScaledForThisManyPlayers,
                    scalingProbeGlobal.LastNumPlayers, scalingProbeGlobal.LastBalance);
            }
            int SampleInvasion(int invasionType)
            {
                Terraria.Main.invasionType = 0;
                Terraria.Main.invasionSize = 0;
                Terraria.Main.invasionSizeStart = 0;
                Terraria.Main.invasionDelay = 0;
                Terraria.Main.StartInvasion(invasionType);
                int size = Terraria.Main.invasionSize;
                Terraria.Main.invasionType = 0;
                Terraria.Main.invasionSize = 0;
                Terraria.Main.invasionSizeStart = 0;
                return size;
            }

            try
            {
                // Scenario 1: 1 real player, no AI
                Field(demo, "<Actor>k__BackingField", null);
                actor.active = false;
                var s1_eoc_norm = SampleNpc(NPCID.EyeofCthulhu, GameModeID.Normal);
                var s1_eoc_exp = SampleNpc(NPCID.EyeofCthulhu, GameModeID.Expert);
                var s1_eoc_mst = SampleNpc(NPCID.EyeofCthulhu, GameModeID.Master);
                var s1_ks_exp = SampleNpc(NPCID.KingSlime, GameModeID.Expert);
                var s1_sk_exp = SampleNpc(NPCID.SkeletronHead, GameModeID.Expert);
                var s1_slime_exp = SampleNpc(NPCID.BlueSlime, GameModeID.Expert);
                int s1_goblin = SampleInvasion(InvasionID.GoblinArmy);
                int s1_pirate = SampleInvasion(InvasionID.PirateInvasion);
                int s1_martian = SampleInvasion(InvasionID.MartianMadness);
                int s1_count = Terraria.NPC.GetActivePlayerCount();

                // Scenario 4: 2 real players, no AI (exact vanilla 2-player baseline)
                var human2 = new Player { whoAmI = 1, active = true, ConsumedLifeCrystals = 5 };
                Terraria.Main.player[1] = human2;
                Netplay.Clients[1].State = 10;
                var s4_eoc_norm = SampleNpc(NPCID.EyeofCthulhu, GameModeID.Normal);
                var s4_eoc_exp = SampleNpc(NPCID.EyeofCthulhu, GameModeID.Expert);
                var s4_eoc_mst = SampleNpc(NPCID.EyeofCthulhu, GameModeID.Master);
                var s4_ks_exp = SampleNpc(NPCID.KingSlime, GameModeID.Expert);
                var s4_sk_exp = SampleNpc(NPCID.SkeletronHead, GameModeID.Expert);
                var s4_slime_exp = SampleNpc(NPCID.BlueSlime, GameModeID.Expert);
                int s4_goblin = SampleInvasion(InvasionID.GoblinArmy);
                int s4_pirate = SampleInvasion(InvasionID.PirateInvasion);
                int s4_martian = SampleInvasion(InvasionID.MartianMadness);
                int s4_count = Terraria.NPC.GetActivePlayerCount();
                Terraria.Main.player[1] = new Player { whoAmI = 1, active = false };
                Netplay.Clients[1].State = 0;

                // Scenario 2: 1 real player + Combat AI
                actor.active = true;
                Terraria.Main.player[actor.whoAmI] = actor;
                Field(demo, "<Actor>k__BackingField", actor);
                Field(demo, "<Role>k__BackingField", roleCombat);
                actor.ConsumedLifeCrystals = 0; // Fresh AI (<200 HP)
                int s2_goblin_fresh = SampleInvasion(InvasionID.GoblinArmy);
                actor.ConsumedLifeCrystals = 5; // Grown AI (>=200 HP)
                var s2_eoc_norm = SampleNpc(NPCID.EyeofCthulhu, GameModeID.Normal);
                var s2_eoc_exp = SampleNpc(NPCID.EyeofCthulhu, GameModeID.Expert);
                var s2_eoc_mst = SampleNpc(NPCID.EyeofCthulhu, GameModeID.Master);
                var s2_ks_exp = SampleNpc(NPCID.KingSlime, GameModeID.Expert);
                var s2_sk_exp = SampleNpc(NPCID.SkeletronHead, GameModeID.Expert);
                var s2_slime_exp = SampleNpc(NPCID.BlueSlime, GameModeID.Expert);
                int s2_goblin = SampleInvasion(InvasionID.GoblinArmy);
                int s2_pirate = SampleInvasion(InvasionID.PirateInvasion);
                int s2_martian = SampleInvasion(InvasionID.MartianMadness);
                int s2_count = Terraria.NPC.GetActivePlayerCount();

                // Scenario 3: 1 real player + Logistics AI (actor stays active=true AND has 5 Life Crystals!)
                Field(demo, "<Role>k__BackingField", roleLogistics);
                var s3_eoc_norm = SampleNpc(NPCID.EyeofCthulhu, GameModeID.Normal);
                var s3_eoc_exp = SampleNpc(NPCID.EyeofCthulhu, GameModeID.Expert);
                var s3_eoc_mst = SampleNpc(NPCID.EyeofCthulhu, GameModeID.Master);
                var s3_ks_exp = SampleNpc(NPCID.KingSlime, GameModeID.Expert);
                var s3_sk_exp = SampleNpc(NPCID.SkeletronHead, GameModeID.Expert);
                var s3_slime_exp = SampleNpc(NPCID.BlueSlime, GameModeID.Expert);
                int s3_goblin = SampleInvasion(InvasionID.GoblinArmy);
                int s3_pirate = SampleInvasion(InvasionID.PirateInvasion);
                int s3_martian = SampleInvasion(InvasionID.MartianMadness);
                int s3_count = Terraria.NPC.GetActivePlayerCount();

                // CanStartInvasion check when ONLY AI has 5 Life Crystals (human has 0):
                owner.ConsumedLifeCrystals = 0;
                bool canStartLogisticsOnly = Terraria.Main.CanStartInvasion(InvasionID.GoblinArmy, true);
                Field(demo, "<Role>k__BackingField", roleCombat);
                bool canStartCombatOnly = Terraria.Main.CanStartInvasion(InvasionID.GoblinArmy, true);
                owner.ConsumedLifeCrystals = 5;

                // Scenario 5: 2 real players + Combat AI (3 counted) vs 2 real players + Logistics AI (2 counted)
                Terraria.Main.player[1] = human2;
                Netplay.Clients[1].State = 10;
                Field(demo, "<Role>k__BackingField", roleCombat);
                var s5c_eoc_exp = SampleNpc(NPCID.EyeofCthulhu, GameModeID.Expert);
                var s5c_eoc_mst = SampleNpc(NPCID.EyeofCthulhu, GameModeID.Master);
                int s5c_goblin = SampleInvasion(InvasionID.GoblinArmy);
                int s5c_count = Terraria.NPC.GetActivePlayerCount();

                Field(demo, "<Role>k__BackingField", roleLogistics);
                var s5l_eoc_exp = SampleNpc(NPCID.EyeofCthulhu, GameModeID.Expert);
                var s5l_eoc_mst = SampleNpc(NPCID.EyeofCthulhu, GameModeID.Master);
                int s5l_goblin = SampleInvasion(InvasionID.GoblinArmy);
                int s5l_count = Terraria.NPC.GetActivePlayerCount();

                // 3 real players baseline (no AI) to compare with Scenario 5 Combat AI
                Field(demo, "<Actor>k__BackingField", null);
                actor.active = false;
                var human3 = new Player { whoAmI = 2, active = true, ConsumedLifeCrystals = 5 };
                Terraria.Main.player[2] = human3;
                Netplay.Clients[2].State = 10;
                var b3_eoc_exp = SampleNpc(NPCID.EyeofCthulhu, GameModeID.Expert);
                var b3_eoc_mst = SampleNpc(NPCID.EyeofCthulhu, GameModeID.Master);
                int b3_goblin = SampleInvasion(InvasionID.GoblinArmy);
                Terraria.Main.player[2] = new Player { whoAmI = 2, active = false };
                Netplay.Clients[2].State = 0;
                Terraria.Main.player[1] = new Player { whoAmI = 1, active = false };
                Netplay.Clients[1].State = 0;
                actor.active = true;
                Field(demo, "<Actor>k__BackingField", actor);

                Console.WriteLine($"[15.2P-Matrix] 1P(noAI): count={s1_count} EoC(N/E/M)={s1_eoc_norm.LifeMax}/{s1_eoc_exp.LifeMax}/{s1_eoc_mst.LifeMax} KS(E)={s1_ks_exp.LifeMax} Skel(E)={s1_sk_exp.LifeMax} Slime(E)={s1_slime_exp.LifeMax} Inv(G/P/M)={s1_goblin}/{s1_pirate}/{s1_martian}");
                Console.WriteLine($"[15.2P-Matrix] 1P+Combat: count={s2_count} EoC(N/E/M)={s2_eoc_norm.LifeMax}/{s2_eoc_exp.LifeMax}/{s2_eoc_mst.LifeMax} KS(E)={s2_ks_exp.LifeMax} Skel(E)={s2_sk_exp.LifeMax} Slime(E)={s2_slime_exp.LifeMax} Inv(G0/G5/P/M)={s2_goblin_fresh}/{s2_goblin}/{s2_pirate}/{s2_martian}");
                Console.WriteLine($"[15.2P-Matrix] 1P+Logistics: count={s3_count} EoC(N/E/M)={s3_eoc_norm.LifeMax}/{s3_eoc_exp.LifeMax}/{s3_eoc_mst.LifeMax} KS(E)={s3_ks_exp.LifeMax} Skel(E)={s3_sk_exp.LifeMax} Slime(E)={s3_slime_exp.LifeMax} Inv(G/P/M)={s3_goblin}/{s3_pirate}/{s3_martian}");
                Console.WriteLine($"[15.2P-Matrix] 2P(noAI): count={s4_count} EoC(N/E/M)={s4_eoc_norm.LifeMax}/{s4_eoc_exp.LifeMax}/{s4_eoc_mst.LifeMax} KS(E)={s4_ks_exp.LifeMax} Skel(E)={s4_sk_exp.LifeMax} Slime(E)={s4_slime_exp.LifeMax} Inv(G/P/M)={s4_goblin}/{s4_pirate}/{s4_martian}");
                Console.WriteLine($"[15.2P-Matrix] 2P+Combat(3): count={s5c_count} EoC(E/M)={s5c_eoc_exp.LifeMax}/{s5c_eoc_mst.LifeMax} InvG={s5c_goblin} | 3P(noAI): EoC(E/M)={b3_eoc_exp.LifeMax}/{b3_eoc_mst.LifeMax} InvG={b3_goblin}");
                Console.WriteLine($"[15.2P-Matrix] 2P+Logistics(2): count={s5l_count} EoC(E/M)={s5l_eoc_exp.LifeMax}/{s5l_eoc_mst.LifeMax} InvG={s5l_goblin}");

                Check(s1_count == 1 && s4_count == 2 && s2_count == 2 && s3_count == 1 && actor.active,
                    "15.2P NPC.GetActivePlayerCount counts Combat AI once (no double count) and excludes Logistics AI while Player.active stays true");
                Check(s2_eoc_exp.LifeMax == s4_eoc_exp.LifeMax && s2_eoc_exp.LifeMax > s1_eoc_exp.LifeMax &&
                    s2_eoc_mst.LifeMax == s4_eoc_mst.LifeMax && s2_eoc_mst.LifeMax > s1_eoc_mst.LifeMax &&
                    s2_ks_exp.LifeMax == s4_ks_exp.LifeMax && s2_sk_exp.LifeMax == s4_sk_exp.LifeMax &&
                    s2_eoc_exp.ScaledFor == 2 && s2_eoc_exp.ModHookPlayers == 2 && MathF.Abs(s2_eoc_exp.ModHookBalance - 1.35f) < 0.001f,
                    "15.2P Combat AI Expert & Master Boss HP and Mod GlobalNPC scaling hooks match 2 real players exactly");
                Check(s3_eoc_exp.LifeMax == s1_eoc_exp.LifeMax && s3_eoc_mst.LifeMax == s1_eoc_mst.LifeMax &&
                    s3_ks_exp.LifeMax == s1_ks_exp.LifeMax && s3_sk_exp.LifeMax == s1_sk_exp.LifeMax &&
                    s3_eoc_exp.ScaledFor == 1 && s3_eoc_exp.ModHookPlayers == 1 && MathF.Abs(s3_eoc_exp.ModHookBalance - 1.0f) < 0.001f,
                    "15.2P Logistics AI Expert & Master Boss HP and Mod GlobalNPC scaling hooks match 1 real player exactly");
                Check(s1_eoc_norm.LifeMax == s2_eoc_norm.LifeMax && s1_eoc_norm.LifeMax == s3_eoc_norm.LifeMax &&
                    s1_eoc_norm.LifeMax == s4_eoc_norm.LifeMax,
                    "15.2P Classic (Normal) mode Boss HP receives no erroneous multiplayer scaling in any mode");
                Check(s1_slime_exp.LifeMax == s2_slime_exp.LifeMax && s1_slime_exp.LifeMax == s3_slime_exp.LifeMax &&
                    s1_slime_exp.LifeMax == s4_slime_exp.LifeMax,
                    "15.2P vanilla ordinary enemy (Blue Slime) HP is not erroneously player-scaled");
                Check(s1_goblin == 120 && s4_goblin == 160 && s2_goblin_fresh == 120 && s2_goblin == 160 && s3_goblin == 120 &&
                    s1_pirate == 180 && s4_pirate == 240 && s2_pirate == 240 && s3_pirate == 180 &&
                    s1_martian == 200 && s4_martian == 240 && s2_martian == 240 && s3_martian == 200 &&
                    !canStartLogisticsOnly && canStartCombatOnly,
                    "15.2P Invasion sizes & CanStartInvasion follow vanilla LifeCrystal rules for Combat AI and exclude Logistics AI");
                Check(s5c_count == 3 && s5c_eoc_exp.LifeMax == b3_eoc_exp.LifeMax && s5c_eoc_mst.LifeMax == b3_eoc_mst.LifeMax && s5c_goblin == b3_goblin &&
                    s5l_count == 2 && s5l_eoc_exp.LifeMax == s4_eoc_exp.LifeMax && s5l_eoc_mst.LifeMax == s4_eoc_mst.LifeMax && s5l_goblin == s4_goblin,
                    "15.2P 2-real-player + Combat AI matches 3 players; 2-real-player + Logistics AI matches 2 players");
            }
            finally
            {
                Terraria.Main.GameMode = savedGameMode;
                scalingHookList.GetType().GetField("hookGlobals", all)!.SetValue(scalingHookList, prevHookGlobals);
                scalingHookList.GetType().GetField("hookGlobalsByType", all)!.SetValue(scalingHookList, prevHookByType);
            }

            // --- Unified combat permissions, survival/retreat, and non-combat retention in Logistics mode ---
            Field(demo, "<Role>k__BackingField", roleLogistics);
            for (int x = 78; x <= 112; x++)
            {
                ConstructionTile(x, 110, TileID.Grass);
                for (int y = 104; y < 110; y++) { Tile tile = Terraria.Main.tile[x, y]; tile.HasTile = false; }
            }
            actor.position = new Vector2(92 * 16, 110 * 16 - actor.height);
            owner.position = actor.position - new Vector2(64, 0);
            actor.velocity = Vector2.Zero;
            actor.statLifeMax = actor.statLifeMax2 = 200;
            actor.statLife = 200;
            actor.inventory[0] = new Item(ItemID.WoodenSword);
            actor.inventory[1] = new Item(ItemID.CopperAxe);
            actor.inventory[2] = new Item(ItemID.Wood) { stack = 20 };
            actor.inventory[3] = new Item(ItemID.LesserHealingPotion) { stack = 5 };
            actor.selectedItem = 0;

            // Place hostile Blue Slime right next to Logistics AI
            var logSlime = new NPC();
            logSlime.SetDefaults(NPCID.BlueSlime);
            logSlime.whoAmI = 1;
            logSlime.active = true;
            logSlime.life = logSlime.lifeMax = 50;
            logSlime.damage = 10;
            logSlime.position = actor.Center + new Vector2(26, 0) - logSlime.Size / 2;
            Terraria.Main.npc[1] = logSlime;

            // Direct local combat commands & AllowFire must be denied without auto-switching mode
            Check(!(bool)Goal("攻击蓝史莱姆一次", out string logAtkReply)! && logAtkReply.Contains("后勤助手") &&
                Equals(Property(demo, "Role"), roleLogistics),
                "15.2P Logistics mode rejects targeted attack order and never auto-switches mode");
            Check(!(bool)Goal("允许攻击", out string logAllowReply)! && logAllowReply.Contains("后勤助手") &&
                Equals(Property(demo, "Role"), roleLogistics),
                "15.2P Logistics mode rejects AllowFire command without switching mode");

            // Debug /tpamp attack_right must be denied in Logistics mode
            using (var atkMs = new MemoryStream())
            {
                using (var w = new BinaryWriter(atkMs, System.Text.Encoding.UTF8, leaveOpen: true))
                {
                    w.Write((byte)1); // RequestKind
                    w.Write("attack_right");
                    w.Write(1);
                }
                atkMs.Position = 0;
                using var rd = new BinaryReader(atkMs);
                Call(probe, "Receive", rd, 0);
            }
            Check(!(bool)Property(demo, "AttackInputActive")! && !actor.controlUseItem,
                "15.2P Logistics mode blocks /tpamp attack debug command");

            // Auto-defense & combat pursuit disabled; Logistics AI retreats instead!
            Order("跟随我");
            Step();
            Check(!actor.controlUseItem && !(bool)Property(demo, "AttackInputActive")! &&
                TaskState().GetProperty("companionDefense").GetString() != "target_found" &&
                TaskState().GetProperty("companionDefense").GetString() != "approaching_threat" &&
                (actor.controlLeft || TaskState().GetProperty("inputOwner").GetString() == "retreat"),
                "15.2P Logistics mode suppresses auto-counterattack/pursuit and retains danger avoidance retreat");

            // Logistics AI still heals when hurt
            Array.Clear(actor.buffType);
            Array.Clear(actor.buffTime);
            Field(tasks, "nextSurvivalCheck", 0UL);
            actor.statLife = 50;
            actor.potionDelay = 0;
            Step(15);
            Check(tasks.GetType().GetField("survivalUse", all)!.GetValue(tasks) != null || actor.statLife > 50 || actor.inventory[3].stack < 5,
                "15.2P Logistics AI retains native survival healing when injured");
            Order("停止");
            logSlime.active = false;
            actor.statLife = 200;

            // Non-combat gathering, crafting, warehousing, and construction continue working normally in Logistics mode
            for (int y = 105; y < 110; y++) ConstructionTile(95, y, TileID.Trees);
            Check((bool)Goal("收集5个木材", out _)!, "15.2P Logistics AI accepts wood gathering normally");
            object? logisticsWork = Property(tasks, "CurrentGoalId");
            int logisticsSequence = CombatSequence();
            logSlime.active = true;
            logSlime.damage = 90;
            actor.statLife = 140;
            actor.potionDelay = 0;
            Field(tasks, "nextSurvivalCheck", 0UL);
            Step();
            Check(Activity().Contains("暂停") && CombatSequence() == logisticsSequence,
                "16E logistics holds gathering without issuing an attack");
            Check(actor.controlUseItem && actor.HeldItem.type == ItemID.LesserHealingPotion && Activity().Contains("治疗"),
                "16D high exposure triggers healing above the ordinary threatened threshold");
            Call(actor, "ItemCheck_Inner");
            Check(actor.statLife == 190 && actor.inventory[3].stack == 4 && actor.potionDelay > 0 &&
                CombatSequence() == logisticsSequence, "16DE logistics heals once through native use without an attack");
            logSlime.active = false;
            FinishItemUse();
            Step(91);
            Check(Equals(logisticsWork, Property(tasks, "CurrentGoalId")) && !Activity().Contains("暂停") &&
                CombatSequence() == logisticsSequence, $"16E logistics resumes the original gathering job after danger ({Activity()})");
            Order("停止");
            ConstructionTile(92, 109, TileID.WorkBenches);
            actor.adjTile[TileID.WorkBenches] = true;
            int woodBeforeCraft = WoodCount(actor);
            Check((bool)Goal("制作木剑", out string logCraftReply)! && WoodCount(actor) < woodBeforeCraft,
                $"15.2P Logistics AI completes crafting normally ({logCraftReply})");
            // Construction & chest in Logistics mode
            int logChestIndex = Terraria.WorldGen.PlaceChest(90, 109, TileID.Containers, false, 0);
            if (logChestIndex >= 0)
            {
                Terraria.Main.chest[logChestIndex].name = "后勤箱";
                Terraria.Main.chest[logChestIndex].item[0] = new Item(ItemID.IronBar) { stack = 5 };
            }
            Check(logChestIndex >= 0 && (bool)Goal("查看「后勤箱」", out _)!,
                "15.2P Logistics AI accepts warehousing/chest work order normally");
            Order("停止");
            if (logChestIndex >= 0)
            {
                Terraria.Main.chest[logChestIndex] = null;
                for (int cx = 90; cx <= 91; cx++) for (int cy = 108; cy <= 109; cy++) Terraria.Main.tile[cx, cy].ClearTile();
            }
            Terraria.Main.tile[94, 109].ClearTile();
            Check((bool)Goal("build place 94 109 9", out _)!,
                "15.2P Logistics AI accepts construction work order normally");
            Order("停止");

            // Model cannot bypass Logistics combat permission via intent-poll / intent-result or /tpa attack
            var builtInField = typeof(Terraria.ModLoader.ModContent).Assembly.GetType("Terraria.ModLoader.ContentInstance")!;
            var intentEnemiesCheck = new NPC();
            intentEnemiesCheck.SetDefaults(NPCID.BlueSlime);
            intentEnemiesCheck.whoAmI = 2;
            intentEnemiesCheck.active = true;
            intentEnemiesCheck.life = intentEnemiesCheck.lifeMax = 50;
            intentEnemiesCheck.damage = 7;
            intentEnemiesCheck.position = actor.Center + new Vector2(48, 0);
            Field(intentEnemiesCheck, "_globals", new[] { combat });
            Terraria.Main.npc[2] = intentEnemiesCheck;
            // Inject a pending intent directly and verify intent-poll excludes "attack" and intent-result rejects "attack"
            var intentGoal = Call(tasks, "CreateGoal", "去打那只史莱姆", host, null, null, null, null)!;
            var intentRunType = tasks.GetType().GetNestedType("IntentRun", all)!;
            var intentSelType = asm.GetType("TerrariaPlayerAgent.Common.IntentSelection")!;
            var intentRun = Activator.CreateInstance(intentRunType, all, null, [Activator.CreateInstance(intentSelType)!, true], null)!;
            intentGoal.GetType().GetProperty("Intent", all)!.SetValue(intentGoal, intentRun);
            object?[] submitArgs = [intentGoal, null, null];
            Call(tasks, "SubmitModelGoal", submitArgs);
            var polledIntent = ClaimIntent();
            var skillIds = polledIntent.GetProperty("skills").EnumerateArray()
                .Select(s => s.GetProperty("id").GetString()).ToArray();
            Check(!skillIds.Contains("attack") &&
                polledIntent.GetProperty("facts").GetProperty("role").GetProperty("mode").GetString() == "logistics" &&
                !polledIntent.GetProperty("facts").GetProperty("role").GetProperty("allowCombat").GetBoolean(),
                "15.2P intent-poll exposes Logistics role facts and hides attack skill from LLM");
            var attackProposal = IntentResult(polledIntent, "propose", "attack", new { enemy = 1, hits = 1 });
            Check(tasks.GetType().GetField("pendingModel", all)!.GetValue(tasks) is not { } pmAfter ||
                pmAfter.GetType().GetProperty("goal", all)!.GetValue(pmAfter)!.GetType().GetProperty("Intent", all)!.GetValue(
                    pmAfter.GetType().GetProperty("goal", all)!.GetValue(pmAfter)!) is { } irAfter &&
                irAfter.GetType().GetProperty("Offer", all)!.GetValue(irAfter) == null,
                "15.2P server refuses model-proposed attack intent in Logistics mode");
            Call(tasks, "ClearPending", true);
            intentEnemiesCheck.active = false;

            // --- Natural language queries across all entrypoints (do not clear active tasks) ---
            Check((bool)Goal("收集5个木材", out _)!, "15.2P start non-combat task before role queries");
            string? runningWoodGoalId = (string?)Property(tasks, "CurrentGoalId");
            Check((bool)Goal("你现在是什么模式？", out string q1)! && q1.Contains("后勤助手") &&
                (string?)Property(tasks, "CurrentGoalId") == runningWoodGoalId,
                "15.2P /tpamp goal answers mode query accurately without interrupting active task");
            Check((bool)Goal("你现在会主动打怪吗？", out string q2)! && q2.Contains("不会主动打怪"),
                "15.2P answers active combat capability query in Logistics mode");
            Check((bool)Goal("你会被计入 Boss 战人数吗？", out string q3)! && q3.Contains("排除"),
                "15.2P answers Boss scaling count query in Logistics mode");
            Check((bool)Goal("切换为战斗模式", out string q4)! && q4.Contains("角色设置") &&
                Equals(Property(demo, "Role"), roleLogistics),
                "15.2P chat/goal mode switch command is refused and never changes role");
            string chatModeReply = (string)Call(bridge, "QueueChat", 0, "你会被计入 Boss 战人数吗？")!;
            Check(chatModeReply.Contains("后勤助手") && chatModeReply.Contains("排除"),
                "15.2P /tpamp chat answers mode & scaling query directly from server truth");
            string companionModeReply = (string)Call(tasks, "RouteCompanionMessage", 0, "你现在会主动打怪吗？", actor,
                Activator.CreateInstance(intentSelType)!, "")!;
            Check(companionModeReply.Contains("后勤助手") && companionModeReply.Contains("不会主动打怪"),
                "15.2P 14.1P private chat / panel entrypoint answers mode query directly");
            string companionDenyAtk = (string)Call(tasks, "RouteCompanionMessage", 0, "攻击蓝史莱姆一次", actor,
                Activator.CreateInstance(intentSelType)!, "")!;
            Check(companionDenyAtk.Contains("后勤助手") && Equals(Property(demo, "Role"), roleLogistics),
                "15.2P 14.1P private chat / panel entrypoint refuses direct attack command without switching mode");
            Order("停止");

            // --- Mode switching rules: Boss block, Invasion block, sustained attack block, Combat->Logistics cleanup ---
            void SendEditPacket(object appearanceObj, object roleObj)
            {
                using var ms = new MemoryStream();
                using (var w = new BinaryWriter(ms, System.Text.Encoding.UTF8, leaveOpen: true))
                {
                    w.Write((byte)13); // EditAppearanceKind
                    w.Write((byte)1);  // AppearanceProtocolVersion
                    Call(appearanceObj, "Write", w);
                    Call(roleObj, "Write", w);
                }
                ms.Position = 0;
                using var rd = new BinaryReader(ms);
                Call(probe, "Receive", rd, 0);
            }

            // Start in Combat mode
            Field(demo, "<Role>k__BackingField", roleCombat);
            var currentLook = captureApp.Invoke(null, [actor])!;

            // 1. Blocked during active Boss fight; existing Boss HP untouched; appearance-only edit still allowed!
            var activeBoss = new NPC();
            Terraria.Main.GameMode = GameModeID.Expert;
            activeBoss.SetDefaults(NPCID.EyeofCthulhu);
            activeBoss.whoAmI = 5;
            activeBoss.active = true;
            activeBoss.boss = true;
            int bossLifeBefore = activeBoss.lifeMax;
            Terraria.Main.npc[5] = activeBoss;

            SendEditPacket(currentLook, roleLogistics);
            Check(Equals(Property(demo, "Role"), roleCombat) && activeBoss.lifeMax == bossLifeBefore,
                "15.2P blocks mode switch during active Boss fight and never mutates existing Boss HP");

            var rgbType = asm.GetType("TerrariaPlayerAgent.Common.RgbColor")!;
            object Rgb(byte r, byte g, byte b) => Activator.CreateInstance(rgbType, r, g, b)!;
            var renamedLook = Activator.CreateInstance(appType,
                "星辰守卫", 0, 0,
                Rgb(215, 90, 55), Rgb(105, 90, 75), Rgb(255, 125, 90),
                Rgb(60, 150, 230), Rgb(220, 230, 240), Rgb(45, 55, 85), Rgb(70, 65, 55))!;
            SendEditPacket(renamedLook, roleCombat);
            Check(actor.name == "星辰守卫" && Equals(Property(demo, "Role"), roleCombat),
                "15.2P allows appearance-only edit (same mode) even while a Boss is active");
            activeBoss.active = false;
            Terraria.Main.npc[5] = new NPC();

            // 2. Blocked during active Invasion
            Terraria.Main.invasionType = InvasionID.GoblinArmy;
            Terraria.Main.invasionSize = 120;
            SendEditPacket(renamedLook, roleLogistics);
            Check(Equals(Property(demo, "Role"), roleCombat),
                "15.2P blocks mode switch during active Invasion");
            Terraria.Main.invasionType = 0;
            Terraria.Main.invasionSize = 0;

            // 3. Blocked during unfinished sustained attack
            actor.selectedItem = 0;
            Call(demo, "Attack", 1, 30, null, null);
            SendEditPacket(renamedLook, roleLogistics);
            Check(Equals(Property(demo, "Role"), roleCombat),
                "15.2P blocks mode switch during unfinished sustained attack");
            Call(demo, "Stop");

            // 4. Allowed Combat -> Logistics switch: clears combat projectiles, preserves pet projectile & non-combat task!
            Check((bool)Goal("收集5个木材", out _)!, "15.2P start non-combat wood task before Combat->Logistics switch");
            string? woodTaskBeforeSwitch = (string?)Property(tasks, "CurrentGoalId");
            var combatProj = new Projectile { whoAmI = 10, active = true, owner = actor.whoAmI, type = ProjectileID.WoodenArrowFriendly, friendly = true, damage = 12 };
            var petProj = new Projectile { whoAmI = 11, active = true, owner = actor.whoAmI, type = ProjectileID.Puppy, friendly = true, damage = 0 };
            Terraria.Main.projPet[ProjectileID.Puppy] = true;
            Terraria.Main.projectile[10] = combatProj;
            Terraria.Main.projectile[11] = petProj;
            SendEditPacket(renamedLook, roleLogistics);
            Check(Equals(Property(demo, "Role"), roleLogistics) &&
                !combatProj.active && petProj.active &&
                (string?)Property(tasks, "CurrentGoalId") == woodTaskBeforeSwitch,
                "15.2P Combat->Logistics switch clears combat projectiles while preserving non-combat pet and ongoing gathering task");
            // Newly spawned Boss after Combat->Logistics switch immediately uses 1-player HP while pre-switch Boss was untouched
            int postSwitchSavedMode = Terraria.Main.GameMode;
            Terraria.Main.GameMode = GameModeID.Expert;
            var postSwitchBoss = new NPC();
            postSwitchBoss.SetDefaults(NPCID.EyeofCthulhu);
            Terraria.Main.GameMode = postSwitchSavedMode;
            Check(postSwitchBoss.lifeMax == 3640 && postSwitchBoss.statsAreScaledForThisManyPlayers == 1 && bossLifeBefore == 4914,
                "15.2P post-switch Boss uses updated Logistics scaling (3640) while pre-switch Boss stayed at Combat scaling (4914)");
            Order("停止");
            Terraria.Main.projectile[10] = new Projectile();
            Terraria.Main.projectile[11] = new Projectile();

            // --- Profile save/reload & legacy compatibility (no "role" tag -> Combat) & CreateCustomKind Logistics + mirror sync ---
            var roleWorldTag = new Terraria.ModLoader.IO.TagCompound();
            Call(profile, "Capture", actor);
            Call(profile, "SaveWorldData", roleWorldTag);
            Call(profile, "ClearWorld");
            Call(profile, "LoadWorldData", roleWorldTag);
            var restoredLogActor = new Player { whoAmI = 254, active = true };
            string? prepErr = (string?)Call(profile, "Prepare", owner, restoredLogActor, false);
            Check(prepErr == null && Equals(Property(profile, "RestoredRole"), roleLogistics),
                "15.2P SaveWorldData -> LoadWorldData -> Prepare roundtrips Logistics role");

            var legacyNoRoleTag = (Terraria.ModLoader.IO.TagCompound)roleWorldTag.Clone();
            legacyNoRoleTag.GetCompound("profile").Remove("role");
            Call(profile, "ClearWorld");
            Call(profile, "LoadWorldData", legacyNoRoleTag);
            string? legacyPrepErr = (string?)Call(profile, "Prepare", owner, new Player { whoAmI = 254, active = true }, false);
            Check(legacyPrepErr == null && Equals(Property(profile, "RestoredRole"), roleCombat),
                "15.2P legacy profile without role compound defaults cleanly to Combat mode");

            // CreateCustomKind with Logistics role + client mirror StateKind & AppearanceSyncKind sync
            Field(demo, "<Actor>k__BackingField", null);
            Field(probe, "controller", -1);
            Field(probe, "controllerPlayer", null);
            Field(probe, "controllerSocket", null);
            Field(probe, "appearanceRevision", 0);
            Terraria.Main.player[254] = new Player { whoAmI = 254 };
            Call(profile, "ClearWorld");
            owner.position = new Vector2(40 * 16, 40 * 16);
            for (int tx = 30; tx <= 55; tx++)
                for (int ty = 35; ty <= 45; ty++)
                    Terraria.Main.tile[tx, ty].ClearTile();
            using (var createLogMs = new MemoryStream())
            {
                using (var w = new BinaryWriter(createLogMs, System.Text.Encoding.UTF8, leaveOpen: true))
                {
                    w.Write((byte)12); // CreateCustomKind
                    w.Write((byte)1);  // AppearanceProtocolVersion
                    Call(appDefault, "Write", w);
                    Call(roleLogistics, "Write", w);
                }
                createLogMs.Position = 0;
                using var rd = new BinaryReader(createLogMs);
                Call(probe, "Receive", rd, 0);
            }
            var spawnedLog = (Player?)Property(demo, "Actor");
            Check(spawnedLog != null && Equals(Property(demo, "Role"), roleLogistics) && spawnedLog.active,
                "15.2P CreateCustomKind spawns Logistics AI with active=true and Logistics role");

            using var stateLogMs = new MemoryStream();
            using (var w = new BinaryWriter(stateLogMs, System.Text.Encoding.UTF8, leaveOpen: true))
                Call(probe, "WriteState", w);
            var roleClientProbe = New("MultiplayerProbe");
            int logSlot = spawnedLog!.whoAmI;
            Player savedLogSlot = Terraria.Main.player[logSlot];
            Terraria.Main.player[logSlot] = new Player { whoAmI = logSlot };
            Terraria.Main.netMode = NetmodeID.MultiplayerClient;
            Terraria.Main.myPlayer = 0;
            try
            {
                stateLogMs.Position = 0;
                using var rd = new BinaryReader(stateLogMs);
                Call(roleClientProbe, "Receive", rd, 256);
                Check(Equals(Property(roleClientProbe, "MirrorRole"), roleLogistics) &&
                    !(bool)Property(roleClientProbe, "MirrorModeSwitchBlocked")!,
                    "15.2P StateKind syncs MirrorRole=Logistics and MirrorModeSwitchBlocked to client");
            }
            finally
            {
                Call(roleClientProbe, "ClearMirror");
                Terraria.Main.player[logSlot] = savedLogSlot;
                Terraria.Main.netMode = NetmodeID.Server;
                Terraria.Main.myPlayer = 255;
            }

            // Restore original fixture actor cleanly.
            Field(demo, "<Actor>k__BackingField", actor);
            Field(demo, "<Role>k__BackingField", roleCombat);
            Terraria.Main.player[actor.whoAmI] = actor;
        }
    }
}
