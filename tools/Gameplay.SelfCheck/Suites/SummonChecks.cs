using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace TerrariaPlayerAgent.GameplaySelfCheck;

internal sealed partial class GameplayFixture
{
    internal void RunSummon()
    {
        {
            var nativeDashType = asm.GetType("TerrariaPlayerAgent.Common.NativeDash")!;
            var nativeMinecartType = asm.GetType("TerrariaPlayerAgent.Common.NativeMinecart")!;
            var nativeMotionType = asm.GetType("TerrariaPlayerAgent.Common.NativeMotion")!;
            var survivalEquipType = asm.GetType("TerrariaPlayerAgent.Common.SurvivalEquipment")!;
            var terrainRouteType = asm.GetType("TerrariaPlayerAgent.Common.TerrainRoute")!;
            var combatRiskType = asm.GetType("TerrariaPlayerAgent.Common.CombatRisk")!;
            var nativeSummonType = asm.GetType("TerrariaPlayerAgent.Common.NativeSummon")!;
            var nativeContainerType = asm.GetType("TerrariaPlayerAgent.Common.NativeContainer")!;
            var nativeSurvivalType = asm.GetType("TerrariaPlayerAgent.Common.NativeSurvival")!;
            var roleConfigType = asm.GetType("TerrariaPlayerAgent.Common.CompanionRoleConfig")!;
            var roleModeType = asm.GetType("TerrariaPlayerAgent.Common.CompanionRoleMode")!;

            // Initialize native Mount & Minecart lookup tables
            Mount.Initialize();
            Minecart.Initialize();

            // Re-bind clean controller + actor on flat dry terrain
            Terraria.Main.maxTilesX = 128;
            Terraria.Main.maxTilesY = 128;
            Terraria.Main.tile = (Tilemap)Activator.CreateInstance(typeof(Tilemap), all, null, new object[] { (ushort)128, (ushort)128 }, null)!;
            Terraria.Main.tileSolid[TileID.Dirt] = true;
            Terraria.Main.tileSolid[TileID.Platforms] = true;
            Terraria.Main.tileSolidTop[TileID.Platforms] = true;
            Terraria.Main.tileRope[TileID.Rope] = true;
            Terraria.Main.tileRope[TileID.VineRope] = true;
            for (int x = 10; x < 115; x++)
            {
                var t = Terraria.Main.tile[x, 50];
                t.HasTile = true;
                t.TileType = TileID.Dirt;
            }
            for (int i = 0; i < Terraria.Main.npc.Length; i++) Terraria.Main.npc[i] = new NPC { whoAmI = i };
            for (int i = 0; i < Terraria.Main.projectile.Length; i++) Terraria.Main.projectile[i] = new Projectile { whoAmI = i };

            var hostSock18 = new LocalhostTestSocket();
            Netplay.Clients[0].State = 10; Netplay.Clients[0].IsActive = true; Netplay.Clients[0].Socket = hostSock18;
            owner = Terraria.Main.player[0];
            owner.active = true; owner.dead = false; owner.statLife = 400; owner.statLifeMax = 400; owner.statLifeMax2 = 400;
            owner.ConsumedLifeCrystals = 10;
            owner.position = new Vector2(30 * 16f, 50 * 16f - 42);
            Field(probe, "controller", 0);
            Field(probe, "controllerPlayer", owner);
            Field(probe, "controllerSocket", hostSock18);
            Field(probe, "controllerToken", "batch18-host");

            var actor18 = new Player
            {
                whoAmI = 254, active = true, dead = false, width = 20, height = 42,
                statLife = 200, statLifeMax = 200, statLifeMax2 = 200,
                ConsumedLifeCrystals = 5, releaseJump = true, releaseLeft = true, releaseRight = true,
                gravDir = 1f, gravity = 0.4f, maxFallSpeed = 10f, maxRunSpeed = 3f, accRunSpeed = 3f,
                runAcceleration = 0.15f, runSlowdown = 0.2f, direction = 1,
                position = new Vector2(20 * 16f, 50 * 16f - 42)
            };
            for (int i = 0; i < actor18.inventory.Length; i++) actor18.inventory[i] = new Item();
            for (int i = 0; i < actor18.armor.Length; i++) actor18.armor[i] = new Item();
            for (int i = 0; i < actor18.miscEquips.Length; i++) actor18.miscEquips[i] = new Item();
            Terraria.Main.player[254] = actor18;
            Field(demo, "<Actor>k__BackingField", actor18);
            Field(demo, "<ActorGeneration>k__BackingField", 18);
            Call(demo, "ApplyRole", roleConfigType.GetField("Default", all)!.GetValue(null));
            Call(dashSystem, "Reset");

            var dashMovementMethod = typeof(Player).GetMethod("DashMovement", all)!;
            var horizMovementMethod = typeof(Player).GetMethod("HorizontalMovement", all)!;
            var dryCollisionMethod = typeof(Player).GetMethod("DryCollision", all)!;
            var grappleMovementMethod = typeof(Player).GetMethod("GrappleMovement", all)!;
            var itemCheckInnerMethod = typeof(Player).GetMethod("ItemCheck_Inner", all)!;
            var ai007Method = typeof(Projectile).GetMethod("AI_007_GrapplingHooks", all)!;


            // =====================================================================
            // 18B: Boss Summon Items & Event Trigger Items
            // =====================================================================
            bool Goal18(int who, string text, out string reply)
            {
                object?[] p = [who, text, null];
                bool ok = (bool)tasks.GetType().GetMethod("QueueGoal", all)!.Invoke(tasks, p)!;
                reply = (string)p[2]!;
                return ok;
            }
            void StepSummonTick()
            {
                gameTick.SetValue(null, Terraria.Main.GameUpdateCount + 1);
                if (actor18.reuseDelay > 0) actor18.reuseDelay--;
                Call(tasks, "UpdateOwnershipAndCompanion");
                Call(tasks, "Advance");
                Call(demo, "PreUpdatePlayers");
                itemCheckInnerMethod.Invoke(actor18, null);
            }

            // Clear all inventory & world events
            for (int i = 0; i < actor18.inventory.Length; i++) actor18.inventory[i] = new Item();
            for (int i = 0; i < Terraria.Main.npc.Length; i++) Terraria.Main.npc[i] = new NPC { whoAmI = i };
            Terraria.Main.dayTime = true;
            Terraria.Main.time = 27000; // noon
            Terraria.Main.invasionType = 0;
            Terraria.Main.invasionSize = 0;
            Terraria.Main.pumpkinMoon = false;
            Terraria.Main.snowMoon = false;
            Terraria.Main.eclipse = false;
            Terraria.Main.bloodMoon = false;
            NPC.MoonLordCountdown = 0;

            // 18B.1: Classification & Protection against accidental container/consumable trigger
            var eyeItem = new Item(ItemID.SuspiciousLookingEye); eyeItem.stack = 2;
            var skullItem = new Item(ItemID.MechanicalSkull); skullItem.stack = 2;
            var goblinItem = new Item(ItemID.GoblinBattleStandard); goblinItem.stack = 2;
            var bloodTear = new Item(ItemID.BloodMoonStarter); bloodTear.stack = 2;
            var solarTab = new Item(ItemID.SolarTablet); solarTab.stack = 2;
            var pumpkinMed = new Item(ItemID.PumpkinMoonMedallion); pumpkinMed.stack = 2;
            var truffleWorm = new Item(ItemID.TruffleWorm);
            Check((bool)nativeSummonType.GetMethod("IsUsableSummonItem", all)!.Invoke(null, [eyeItem])! &&
                (bool)nativeSummonType.GetMethod("IsUsableSummonItem", all)!.Invoke(null, [goblinItem])! &&
                !(bool)nativeSummonType.GetMethod("IsUsableSummonItem", all)!.Invoke(null, [truffleWorm])!,
                "18B classify: identifies vanilla Boss/Event summons and distinguishes special non-handheld triggers (TruffleWorm)");
            Check(!(bool)nativeContainerType.GetMethod("IsStandardContainer", all)!.Invoke(null, [eyeItem])! &&
                nativeSurvivalType.GetMethod("CannotUse", all)!.Invoke(null, [actor18, eyeItem, true]) != null,
                "18B safety: NativeContainer and NativeSurvival both reject Boss summon items from accidental use");

            // 18B.1b: Name-only guessing strictly forbidden; ModItem recognition relies on SortingPriorityBossSpawns + custom adapter registry
            var fakeNamed = new Item(ItemID.DirtBlock);
            fakeNamed.SetNameOverride("Boss Summon Eye of Cthulhu");
            Check(nativeSummonType.GetMethod("Classify", all)!.Invoke(null, [fakeNamed]) == null,
                "18B safety: never guesses summon behavior from item name alone");
            var modSummonItem = new Item { type = ItemID.Gel, stack = 1, useStyle = ItemUseStyleID.HoldUp, useAnimation = 45, useTime = 45, damage = -1, createTile = -1, createWall = -1 };
            modSummonItem.SetNameOverride("Calamity Boss Summon");
            var fakeModItem = (Terraria.ModLoader.ModItem)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(SampleModBossSummon));
            typeof(Item).GetProperty("ModItem", all)!.SetValue(modSummonItem, fakeModItem);
            Check(nativeSummonType.GetMethod("Classify", all)!.Invoke(null, [modSummonItem]) == null,
                "18B mod-compat: ModItem without SortingPriorityBossSpawns is not guessed from name");
            int origGelBossVal = ItemID.Sets.SortingPriorityBossSpawns[ItemID.Gel];
            try
            {
                ItemID.Sets.SortingPriorityBossSpawns[ItemID.Gel] = 1;
                var modLike = nativeSummonType.GetMethod("Classify", all)!.Invoke(null, [modSummonItem]);
                Check(modLike != null && (bool)nativeSummonType.GetMethod("IsUsableSummonItem", all)!.Invoke(null, [modSummonItem])!,
                    "18B mod-compat: recognizes ModItem via native ItemID.Sets.SortingPriorityBossSpawns");
            }
            finally
            {
                ItemID.Sets.SortingPriorityBossSpawns[ItemID.Gel] = origGelBossVal;
            }

            // A consumed Eye plus an unrelated world transition must not settle the order.
            var orderType = asm.GetType("TerrariaPlayerAgent.Common.SummonOrder")!;
            var waitType = asm.GetType("TerrariaPlayerAgent.Common.SummonWaitTarget")!;
            actor18.inventory[0] = eyeItem;
            var observation = Activator.CreateInstance(orderType, all, null,
                ["test", actor18, 0, eyeItem, nativeSummonType.GetMethod("Classify", all)!.Invoke(null, [eyeItem]),
                    false, Enum.ToObject(waitType, 0)], null)!;
            Field(observation, "before", orderType.GetMethod("CaptureWorld", all)!.Invoke(null, null));
            eyeItem.stack--;
            Terraria.Main.invasionType = 1;
            Check(!(bool)orderType.GetMethod("ObserveOutcome", all)!.Invoke(observation, [null])!,
                "an unrelated invasion cannot confirm an Eye summon even after consumption");
            Terraria.Main.invasionType = 0;
            eyeItem.stack++;

            // 18B.2: Daytime query & direct daytime rejection (0 consumption)
            actor18.inventory[0] = eyeItem;
            actor18.selectedItem = 0;
            Check(Goal18(0, "现在能不能召唤克苏鲁之眼？", out string queryDayReply) && queryDayReply.Contains("白天") && eyeItem.stack == 2,
                $"18B query: daytime readiness query reports night requirement without consuming ({queryDayReply})");
            Check(!Goal18(0, "帮我召唤克苏鲁之眼", out string rejectDayReply) && rejectDayReply.Contains("白天") && eyeItem.stack == 2,
                $"18B precheck: daytime direct summon rejected with 0 consumption ({rejectDayReply})");

            // 18B.3: Wait for night -> cancel mid-wait -> switch to night -> must NOT trigger!
            Check(Goal18(0, "等到晚上再召唤克苏鲁之眼", out string waitCancelReply) && waitCancelReply.Contains("等待"),
                $"18B wait-cancel: accepted wait-for-night task ({waitCancelReply})");
            for (int t = 0; t < 5; t++) StepSummonTick();
            Check(eyeItem.stack == 2 && !NPC.AnyNPCs(NPCID.EyeofCthulhu), "18B wait-cancel: no premature consumption during day");
            Check(Goal18(0, "停止", out _), "18B wait-cancel: stop accepted");
            Terraria.Main.dayTime = false; Terraria.Main.time = 5000;
            for (int t = 0; t < 10; t++) StepSummonTick();
            Check(eyeItem.stack == 2 && !NPC.AnyNPCs(NPCID.EyeofCthulhu),
                "18B wait-cancel: stopped wait order never fires when night arrives");

            // 18B.4: Wait for night -> night arrives -> native ItemCheck spawns REAL Eye of Cthulhu & consumes 1
            Terraria.Main.dayTime = true; Terraria.Main.time = 27000;
            Check(Goal18(0, "等到晚上再使用这个召唤物", out string waitRealReply),
                $"18B wait-real: accepted generic wait-for-night summon ({waitRealReply})");
            for (int t = 0; t < 5; t++) StepSummonTick();
            Check(eyeItem.stack == 2 && !NPC.AnyNPCs(NPCID.EyeofCthulhu), "18B wait-real: waits non-blockingly during day");
            Terraria.Main.dayTime = false; Terraria.Main.time = 5000;
            for (int t = 0; t < 60; t++) StepSummonTick();
            Check(NPC.AnyNPCs(NPCID.EyeofCthulhu) && eyeItem.stack == 1,
                $"18B wait-real: native ItemCheck spawned real Eye of Cthulhu and consumed 1 (stack={eyeItem.stack})");

            // 18B.5: Conflict check while Eye of Cthulhu is already active
            Check(!Goal18(0, "帮我召唤克苏鲁之眼", out string conflictReply) && eyeItem.stack == 1,
                $"18B conflict: rejects duplicate Eye of Cthulhu summon while boss active ({conflictReply})");
            for (int i = 0; i < Terraria.Main.npc.Length; i++) Terraria.Main.npc[i].active = false;

            // 18B.6: Mechanical Skull ("用背包里的召唤物召唤机械骷髅王") at night
            actor18.inventory[0] = new Item();
            actor18.inventory[1] = skullItem;
            actor18.itemAnimation = 0; actor18.itemTime = 0;
            Check(Goal18(0, "用背包里的召唤物召唤机械骷髅王", out string mechReply),
                $"18B boss: accepted Skeletron Prime summon ({mechReply})");
            for (int t = 0; t < 60; t++) StepSummonTick();
            Check(NPC.AnyNPCs(NPCID.SkeletronPrime) && skullItem.stack == 1,
                $"18B boss: native ItemCheck spawned real Skeletron Prime and consumed 1 (stack={skullItem.stack})");
            for (int i = 0; i < Terraria.Main.npc.Length; i++) Terraria.Main.npc[i].active = false;

            // 18B.7: Ambiguity clarification when multiple different summon items are in backpack
            actor18.inventory[0] = new Item(ItemID.SlimeCrown);
            actor18.inventory[1] = new Item(ItemID.SuspiciousLookingEye);
            Check(!Goal18(0, "使用这个召唤物", out string ambigReply) && ambigReply.Contains("多个"),
                $"18B ambiguity: asks player to clarify when multiple summon items exist ({ambigReply})");

            // 18B.8: Real Event Triggers on Dedicated Server (Goblin Army, Pumpkin Moon, Blood Moon, Solar Eclipse)
            actor18.inventory[0] = goblinItem;
            actor18.inventory[1] = new Item();
            actor18.itemAnimation = 0; actor18.itemTime = 0;
            Check(Goal18(0, "召唤哥布林入侵", out string gobReply), $"18B event: accepted Goblin Invasion ({gobReply})");
            for (int t = 0; t < 60; t++) StepSummonTick();
            Check(Terraria.Main.invasionType == 1 && Terraria.Main.invasionSize > 0 && goblinItem.stack == 1,
                $"18B event: native Goblin Battle Standard started Goblin Invasion (size={Terraria.Main.invasionSize}, stack={goblinItem.stack})");
            Terraria.Main.invasionType = 0; Terraria.Main.invasionSize = 0;

            actor18.inventory[0] = pumpkinMed;
            actor18.itemAnimation = 0; actor18.itemTime = 0;
            Terraria.Main.dayTime = false;
            Check(Goal18(0, "触发南瓜月", out _), "18B event: accepted Pumpkin Moon");
            for (int t = 0; t < 60; t++) StepSummonTick();
            Check(Terraria.Main.pumpkinMoon && pumpkinMed.stack == 1,
                $"18B event: native Pumpkin Moon Medallion started Pumpkin Moon (stack={pumpkinMed.stack})");
            Terraria.Main.pumpkinMoon = false;

            actor18.inventory[0] = bloodTear;
            actor18.itemAnimation = 0; actor18.itemTime = 0;
            Terraria.Main.dayTime = false; Terraria.Main.bloodMoon = false;
            Check(Goal18(0, "触发血月", out _), "18B event: accepted Blood Moon");
            for (int t = 0; t < 60; t++) StepSummonTick();
            Check(Terraria.Main.bloodMoon && bloodTear.stack == 1,
                $"18B event: native Bloody Tear started Blood Moon on dedicated server netMode=2 (stack={bloodTear.stack})");
            Terraria.Main.bloodMoon = false;

            actor18.inventory[0] = solarTab;
            actor18.itemAnimation = 0; actor18.itemTime = 0; actor18.reuseDelay = 0;
            Terraria.Main.dayTime = true; Terraria.Main.eclipse = false;
            bool savedHardMode = Terraria.Main.hardMode;
            Terraria.Main.hardMode = false;
            Check(!Goal18(0, "使用日耀碑牌", out string preHardSolarReply) && preHardSolarReply.Contains("困难模式") && solarTab.stack == 2,
                $"18B progression: Solar Tablet rejected in pre-Hardmode with 0 consumption ({preHardSolarReply})");
            Terraria.Main.hardMode = true;
            Check(Goal18(0, "使用日耀碑牌", out _), "18B event: accepted Solar Eclipse in Hardmode");
            for (int t = 0; t < 60; t++) StepSummonTick();
            Check(Terraria.Main.eclipse && solarTab.stack == 1,
                $"18B event: native Solar Tablet started Solar Eclipse on dedicated server netMode=2 (stack={solarTab.stack})");
            Terraria.Main.eclipse = false;
            Terraria.Main.hardMode = savedHardMode;

            // 18B.9: Logistics Role, HoldFire & MP1 Non-Controller Permission Enforcement
            Terraria.Main.dayTime = false;
            var eyePerm = new Item(ItemID.SuspiciousLookingEye); eyePerm.stack = 2;
            actor18.inventory[0] = eyePerm;
            actor18.itemAnimation = 0; actor18.itemTime = 0;

            // Non-controller player (slot 1) cannot trigger boss or event
            var visitor18 = Terraria.Main.player[1]; visitor18.active = true;
            Check(!Goal18(1, "帮我召唤克苏鲁之眼", out string nonCtrlReply) && eyePerm.stack == 2,
                $"18B MP1 auth: non-controller player rejected from boss summon ({nonCtrlReply})");
            visitor18.active = false;

            // HoldFire rejects boss summon
            Check(Goal18(0, "停手", out _), "18B holdfire: HoldFire activated");
            Check(!Goal18(0, "帮我召唤克苏鲁之眼", out string hfReply) && hfReply.Contains("禁攻") && eyePerm.stack == 2,
                $"18B holdfire: boss summon rejected while HoldFire active ({hfReply})");
            Check(Goal18(0, "允许攻击", out _), "18B holdfire: HoldFire lifted");

            // Logistics role rejects boss & combat event summon and does NOT auto-switch role
            var logisticsRole18 = roleConfigType.GetField("Logistics", all)!.GetValue(null)!;
            var combatRole18 = roleConfigType.GetField("Combat", all)!.GetValue(null)!;
            Field(demo, "<Role>k__BackingField", logisticsRole18);
            Check(!Goal18(0, "帮我召唤克苏鲁之眼", out string logBossReply) && logBossReply.Contains("后勤助手") &&
                !(bool)demo.GetType().GetProperty("Role", all)!.GetValue(demo)!.GetType().GetProperty("AllowCombat", all)!.GetValue(demo.GetType().GetProperty("Role", all)!.GetValue(demo)!)! && eyePerm.stack == 2,
                $"18B logistics: Boss summon rejected without auto-switching role ({logBossReply})");
            actor18.inventory[0] = new Item(ItemID.BloodMoonStarter);
            Check(!Goal18(0, "触发血月", out string logEventReply) && logEventReply.Contains("后勤助手") && !Terraria.Main.bloodMoon,
                $"18B logistics: Blood Moon rejected in Logistics mode ({logEventReply})");
            var summonFacts18 = (Array)Call(tasks, "DescribeSummonFacts", actor18)!;
            Check(summonFacts18.Length == 1,
                "18B intent facts: DescribeSummonFacts exposes verified backpack summon items for intent-poll");
            var intentGoal18 = Call(tasks, "CreateGoal", "召唤血月", "", null, null, null, null)!;
            var intentRunType18 = tasks.GetType().GetNestedType("IntentRun", all)!;
            var intentSelType18 = asm.GetType("TerrariaPlayerAgent.Common.IntentSelection")!;
            var intentRun18 = Activator.CreateInstance(intentRunType18, all, null, [Activator.CreateInstance(intentSelType18)!, true], null)!;
            var summonArgsJson = System.Text.Json.JsonDocument.Parse("{\"item\":\"血泪\",\"wait\":\"none\"}").RootElement;
            object?[] prepArgs18 = ["summon_boss_or_event", intentGoal18, intentRun18, actor18, 0, summonArgsJson, null];
            var prepOffer18 = tasks.GetType().GetMethod("PrepareCheckedIntent", all)!.Invoke(tasks, prepArgs18);
            Check(prepOffer18 == null && ((string?)prepArgs18[6] ?? "").Contains("后勤助手"),
                $"18B logistics: PrepareCheckedIntent rejects model-proposed summon_boss_or_event in Logistics mode ({prepArgs18[6]})");

            // Clean up 18AB state
            Field(demo, "<Role>k__BackingField", combatRole18);
            Call(demo, "Remove");
            Call(probe, "ResetController");
        }
    }
}
