using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace TerrariaPlayerAgent.GameplaySelfCheck;

internal sealed partial class GameplayFixture
{
    internal void RunFishing()
    {
        // --- 17C: Native fishing & continuous fishing tasks (real tML fishing hooks & bobber lifecycle) ---
        {
            var roleConfigType = asm.GetType("TerrariaPlayerAgent.Common.CompanionRoleConfig")!;
            var roleCombat = roleConfigType.GetField("Combat", all)!.GetValue(null)!;
            var roleLogistics = roleConfigType.GetField("Logistics", all)!.GetValue(null)!;
            Field(demo, "<Actor>k__BackingField", actor);
            Field(demo, "<Role>k__BackingField", roleCombat);
            Terraria.Main.player[actor.whoAmI] = actor;
            actor.active = true;
            actor.dead = false;
            actor.statLife = actor.statLifeMax = actor.statLifeMax2 = 100;
            actor.statMana = actor.statManaMax = actor.statManaMax2 = 20;
            owner.active = true;
            owner.dead = false;
            Field(probe, "controller", 0);
            Field(probe, "controllerPlayer", owner);
            Field(probe, "controllerSocket", Netplay.Clients[0].Socket);
            Field(probe, "controllerToken", "fixture");
            Order("停止");
            Call(tasks, "ClearWorldState");
            Field(tasks, "holdFireGeneration", -1);
            Field(tasks, "protectedNpc", null);

            // Initialize minimal Main.instance + ChumBucketProjectileHelper + worldSurface + anglerQuestItemNetIDs
            // so Terraria's REAL Projectile.GetFishingPondState & Projectile.FishingCheck run unmodified.
            if (Terraria.Main.instance == null)
                Terraria.Main.instance = (Terraria.Main)RuntimeHelpers.GetUninitializedObject(typeof(Terraria.Main));
            var chumField = typeof(Terraria.Main).GetField("ChumBucketProjectileHelper", all);
            if (chumField != null && chumField.GetValue(Terraria.Main.instance) == null)
                chumField.SetValue(Terraria.Main.instance, new Terraria.GameContent.ChumBucketProjectileHelper());
            Terraria.Main.worldSurface = 80;
            Terraria.Main.rockLayer = 100;
            Terraria.Main.hardMode = false;
            Terraria.Main.dayTime = true;
            Terraria.Main.time = 10000;
            Terraria.Main.raining = false;
            Terraria.Main.bloodMoon = false;
            Terraria.Main.anglerQuestFinished = false;
            Terraria.Main.anglerQuest = 0;
            Terraria.Main.rand = new Terraria.Utilities.UnifiedRandom(17);
            if (Terraria.Main.anglerQuestItemNetIDs == null || Terraria.Main.anglerQuestItemNetIDs.Length == 0)
                Terraria.Main.anglerQuestItemNetIDs = new int[] { ItemID.Batfish };

            // Clear NPCs, projectiles, ground items, chests
            for (int i = 0; i < Terraria.Main.maxNPCs; i++) Terraria.Main.npc[i] = new NPC { whoAmI = i };
            for (int i = 0; i < Terraria.Main.maxProjectiles; i++) Terraria.Main.projectile[i] = new Projectile { whoAmI = i };
            for (int i = 0; i < Terraria.Main.maxItems; i++) Terraria.Main.item[i] = new Item();
            for (int i = 0; i < Terraria.Main.maxChests; i++) Terraria.Main.chest[i] = null!;

            // Helper to build a dry shore (x=25..42, y=42) and configurable pond (x=43..43+w-1, y=42..42+h-1)
            void BuildFishingArena(int pondWidth, int pondHeight, int liquidType)
            {
                for (int x = 15; x <= 75; x++)
                for (int y = 25; y <= 65; y++)
                {
                    Terraria.Main.tile[x, y].ClearEverything();
                }
                // Dry shore floor at y = 42, x = 20..42
                for (int x = 20; x <= 42; x++)
                for (int y = 42; y <= 60; y++)
                {
                    var t = Terraria.Main.tile[x, y];
                    t.HasTile = true;
                    t.TileType = TileID.Dirt;
                }
                // Basin walls & bottom around pond x = 43..43+pondWidth-1, y = 42..42+pondHeight-1
                int rightWall = 43 + pondWidth;
                int bottomFloor = 42 + pondHeight;
                for (int x = 43; x < rightWall; x++)
                {
                    for (int y = 42; y < bottomFloor; y++)
                    {
                        var t = Terraria.Main.tile[x, y];
                        t.LiquidAmount = 255;
                        t.LiquidType = liquidType;
                    }
                    var b = Terraria.Main.tile[x, bottomFloor];
                    b.HasTile = true;
                    b.TileType = TileID.Dirt;
                }
                for (int y = 42; y <= bottomFloor; y++)
                {
                    var rw = Terraria.Main.tile[rightWall, y];
                    rw.HasTile = true;
                    rw.TileType = TileID.Dirt;
                }
                actor.position = new Vector2(40 * 16f, 42 * 16f - actor.height);
                actor.velocity = Vector2.Zero;
                owner.position = new Vector2(36 * 16f, 42 * 16f - owner.height);
                owner.velocity = Vector2.Zero;
            }

            void ClearActorBag()
            {
                for (int i = 0; i < 58; i++) actor.inventory[i] = new Item();
                actor.selectedItem = 0;
                actor.itemAnimation = 0;
                actor.itemTime = 0;
                actor.reuseDelay = 0;
                actor.fishingSkill = 0;
                actor.accFishingLine = false;
                actor.accTackleBox = false;
                actor.accLavaFishing = false;
                actor.cratePotion = false;
                actor.sonarPotion = false;
                actor.usedGummyWorm = false;
                actor.overrideFishingBobber = -1;
                for (int b = 0; b < actor.buffType.Length; b++) { actor.buffType[b] = 0; actor.buffTime[b] = 0; }
            }

            void TickFishingFrame()
            {
                gameTick.SetValue(null, Terraria.Main.GameUpdateCount + 1);
                Call(tasks, "UpdateOwnershipAndCompanion");
                Call(tasks, "Advance");
                Call(demo, "PreUpdatePlayers");
                // Advance native ItemCheck + cooldowns on actor
                if (actor.itemAnimation > 0) actor.itemAnimation--;
                if (actor.itemTime > 0) actor.itemTime--;
                if (actor.reuseDelay > 0) actor.reuseDelay--;
                actor.ItemCheck();
                if (!actor.controlUseItem) actor.releaseUseItem = true;
                // Advance all active projectiles via native Projectile.Update (runs real AI_061_FishingBobber, wet, FishingCheck, Kill -> GiveItemToPlayer!)
                for (int i = 0; i < Terraria.Main.maxProjectiles; i++)
                {
                    Projectile p = Terraria.Main.projectile[i];
                    if (p.active) p.Update(i);
                }
                // Keep actor grounded on dry shore if no horizontal/vertical move is active
                if (actor.velocity != Vector2.Zero)
                {
                    actor.velocity = Collision.TileCollision(actor.position, actor.velocity, actor.width, actor.height);
                    actor.position += actor.velocity;
                    actor.velocity.X *= 0.8f;
                    if (MathF.Abs(actor.velocity.X) < 0.05f) actor.velocity.X = 0f;
                    actor.velocity.Y = 0f;
                }
            }

            // --- 17C.A: Resource, bait, pond size, lava capability, and deterministic target pre-checks ---
            BuildFishingArena(12, 10, LiquidID.Water); // 120 water tiles >= 75
            var originalMetrics = Terraria.Main.SceneMetrics;
            float originalShimmer = Terraria.Main.shimmerAlpha;
            Terraria.Main.shimmerAlpha = 0.5f;
            actor.ZoneSnow = true;
            actor.ZonePurity = true;
            try
            {
                Call(fishingSystem, "RefreshServerBiomes", actor);
                Check(Terraria.Graphics.Effects.Filters.Scene["Stardust"] == null && !actor.ZoneSnow &&
                      actor.ZonePurity == actor.InZonePurity() && !actor.ZonePurity &&
                      ReferenceEquals(originalMetrics, Terraria.Main.SceneMetrics) && Terraria.Main.shimmerAlpha == 0.5f,
                    "Headless server refresh clears stale snow and purity without client filters or changes to global metrics and lighting");
            }
            finally
            {
                Terraria.Main.shimmerAlpha = originalShimmer;
            }
            ClearActorBag();
            // Use reflection helper with out string
            bool TryFishGoal(string text, out string reply)
            {
                object?[] a = [0, text, ""];
                bool ok = (bool)tasks.GetType().GetMethod("QueueGoal", all)!.Invoke(tasks, a)!;
                reply = (string)a[2]!;
                return ok;
            }
            object? ReadField(object target, string name) => target.GetType().GetField(name, all)!.GetValue(target);
            Check(!TryFishGoal("去附近的水池钓鱼", out string rNoRod) && rNoRod.Contains("鱼竿"),
                "17C no fishing rod rejected with clear reason");

            actor.inventory[0].SetDefaults(ItemID.WoodFishingPole);
            Check(!TryFishGoal("去附近的水池钓鱼", out string rNoBait) && rNoBait.Contains("鱼饵"),
                "17C rod without bait rejected with clear reason");

            actor.inventory[54].SetDefaults(ItemID.TruffleWorm);
            actor.inventory[54].stack = 1;
            Check(!TryFishGoal("去附近的水池钓鱼", out string rTruffle) && rTruffle.Contains("松露虫"),
                "17C Truffle Worm in first bait slot rejected for normal fishing");

            actor.inventory[54].SetDefaults(ItemID.MasterBait);
            actor.inventory[54].stack = 20;
            Check(TryFishGoal("钓鱼状态", out string rStatus) && rStatus.Contains("有效渔力") && rStatus.Contains("水"),
                "17C read-only 钓鱼状态 reports rod, bait, effective power, and liquid");

            // Too-small pond (< 75 tiles)
            BuildFishingArena(6, 5, LiquidID.Water); // 30 tiles < 75
            Check(!TryFishGoal("去附近的水池钓鱼", out string rSmallPond) && rSmallPond.Contains("过小"),
                "17C pond below native 75-tile threshold rejected");

            // Lava-only pond: rejected without lava gear, accepted with accLavaFishing!
            BuildFishingArena(12, 10, LiquidID.Lava);
            Check(!TryFishGoal("去附近的水池钓鱼", out string rLavaDenied) && rLavaDenied.Contains("岩浆"),
                "17C lava pond without lava fishing capability rejected");
            actor.accLavaFishing = true;
            Check(TryFishGoal("去附近的水池钓鱼", out string rLavaAllowed) && rLavaAllowed.Contains("岩浆"),
                "17C lava pond accepted when native accLavaFishing is active");
            Order("停止");
            actor.accLavaFishing = false;

            // Deterministic infeasible targets: quest fish without Angler, Hardmode crate in Pre-Hardmode
            BuildFishingArena(12, 10, LiquidID.Water);
            Check(!TryFishGoal("帮我钓1条蝙蝠鱼", out string rQuestNoAngler) && rQuestNoAngler.Contains("渔夫"),
                "17C quest fish rejected deterministically when no Angler exists");
            Check(!TryFishGoal("帮我钓1个珍珠木匣", out string rHardCrate) && rHardCrate.Contains("困难模式"),
                "17C Hardmode crate rejected deterministically in Pre-Hardmode");

            // --- 17C.B: Full native Cast -> Wet -> Bite -> Reel -> Catch Settlement + Multi-catch ---
            BuildFishingArena(12, 10, LiquidID.Water);
            ClearActorBag();
            actor.inventory[0].SetDefaults(ItemID.GoldenFishingRod);
            actor.inventory[54].SetDefaults(ItemID.MasterBait);
            actor.inventory[54].stack = 20;
            actor.accFishingLine = true; // prevent random 1/7 line snap during basic lifecycle test
            actor.accTackleBox = true;   // test native bait saving probability!
            int baitBefore = actor.inventory[54].stack;
            Check(TryFishGoal("帮我钓3件渔获", out string rStart3), "17C accepted multi-catch goal 帮我钓3件渔获");

            bool sawRealBobber = false;
            bool sawWetBobber = false;
            bool sawNativeBite = false;
            for (int tick = 0; tick < 8000; tick++)
            {
                TickFishingFrame();
                for (int i = 0; i < Terraria.Main.maxProjectiles; i++)
                {
                    Projectile p = Terraria.Main.projectile[i];
                    if (p.active && p.bobber && p.owner == actor.whoAmI)
                    {
                        sawRealBobber = true;
                        if (p.wet) sawWetBobber = true;
                        if (p.ai[0] == 0f && p.ai[1] < 0f && p.localAI[1] != 0f) sawNativeBite = true;
                    }
                }
                if (Property(tasks, "CurrentGoalId") == null) break;
            }
            int totalCaughtInBag = 0;
            for (int i = 1; i < 50; i++)
                if (!actor.inventory[i].IsAir && actor.inventory[i].stack > 0)
                    totalCaughtInBag += actor.inventory[i].stack;
            int baitAfter = actor.inventory[54].stack;
            int baitConsumed = baitBefore - baitAfter;
            var lastWorkJson = JsonSerializer.Serialize(ReadField(tasks, "lastWorldWork"));
            Check(sawRealBobber && sawWetBobber && sawNativeBite,
                "17C real native bobber spawned via ItemCheck_Shoot, entered water, and got native FishingCheck bite");
            Check(Property(tasks, "CurrentGoalId") == null && totalCaughtInBag >= 3 && lastWorkJson.Contains("\"status\":\"succeeded\""),
                $"17C 3-catch fishing task completed natively with real items in backpack (caught={totalCaughtInBag})");
            Check(baitConsumed >= 0 && baitConsumed <= 3,
                $"17C bait consumption followed native PickAndConsumeBait rules (consumed={baitConsumed}/3)");

            // Also verify bait consumption occurs naturally with low-power Worm without Tackle Box
            ClearActorBag();
            actor.inventory[0].SetDefaults(ItemID.GoldenFishingRod);
            actor.inventory[54].SetDefaults(ItemID.Worm); // 25% bait power, no Tackle Box -> ~1/5.17 chance per catch
            actor.inventory[54].stack = 20;
            actor.accFishingLine = true;
            actor.accTackleBox = false;
            int wormBefore = actor.inventory[54].stack;
            Check(TryFishGoal("帮我钓8件渔获", out _), "17C accepted 8-catch Worm bait consumption check");
            for (int tick = 0; tick < 20000 && Property(tasks, "CurrentGoalId") != null; tick++)
                TickFishingFrame();
            int wormConsumed = wormBefore - actor.inventory[54].stack;
            Check(Property(tasks, "CurrentGoalId") == null && wormConsumed >= 1 && wormConsumed < 8,
                $"17C Worm bait consumed probabilistically via native PickAndConsumeBait (consumed={wormConsumed}/8, neither 0 nor forced 8/8)");

            // --- 17C.C: Chest delivery after fishing (deposits only caught items, preserves favorited items) ---
            BuildFishingArena(12, 10, LiquidID.Water);
            ClearActorBag();
            actor.inventory[0].SetDefaults(ItemID.GoldenFishingRod);
            actor.inventory[1].SetDefaults(ItemID.Wood);
            actor.inventory[1].stack = 10;
            actor.inventory[1].favorited = true; // Must NOT be deposited!
            actor.inventory[54].SetDefaults(ItemID.MasterBait);
            actor.inventory[54].stack = 10;
            actor.accFishingLine = true;
            // Place a real 2x2 chest on the shore at (38, 40)
            for (int cx = 0; cx < 2; cx++)
            for (int cy = 0; cy < 2; cy++)
            {
                var ct = Terraria.Main.tile[38 + cx, 40 + cy];
                ct.HasTile = true;
                ct.TileType = TileID.Containers;
                ct.TileFrameX = (short)(cx * 18);
                ct.TileFrameY = (short)(cy * 18);
            }
            Terraria.Main.chest[0] = new Chest { x = 38, y = 40, name = "材料箱" };
            for (int s = 0; s < 40; s++) Terraria.Main.chest[0].item[s] = new Item();

            Check(TryFishGoal("fish any 1 chest 材料箱", out string rChestStart),
                "17C accepted fishing + chest delivery goal");
            for (int tick = 0; tick < 5000 && Property(tasks, "CurrentGoalId") != null; tick++)
                TickFishingFrame();
            int depositedInChest = 0;
            for (int s = 0; s < 40; s++)
                if (!Terraria.Main.chest[0].item[s].IsAir)
                    depositedInChest += Terraria.Main.chest[0].item[s].stack;
            Check(Property(tasks, "CurrentGoalId") == null && depositedInChest >= 1 &&
                actor.inventory[1].type == ItemID.Wood && actor.inventory[1].stack == 10 && actor.inventory[1].favorited,
                $"17C fishing catches deposited into 材料箱 (count={depositedInChest}) while favorited Wood stayed untouched");
            Terraria.Main.chest[0] = null!;

            BuildFishingArena(12, 10, LiquidID.Water);
            ClearActorBag();
            actor.inventory[0].SetDefaults(ItemID.GoldenFishingRod);
            actor.inventory[54].SetDefaults(ItemID.MasterBait);
            actor.inventory[54].stack = 10;
            Check(TryFishGoal("钓一条鱼，交给我", out string handReply), $"caught fish handoff ({handReply})");
            var reuse = Terraria.Main.timeItemSlotCannotBeReusedFor.ToArray();
            try
            {
                Array.Fill(Terraria.Main.timeItemSlotCannotBeReusedFor, 6000);
                for (int tick = 0; tick < 5000 && Property(tasks, "CurrentGoalId") != null; tick++)
                    TickFishingFrame();
                string report = JsonSerializer.Serialize(ReadField(tasks, "lastWorldWork"));
                Check(report.Contains("handoff_failed") && report.Contains("\"handedItems\":0") &&
                    actor.inventory.Skip(1).Take(49).Any(i => !i.IsAir), "blocked drops retain catch and report zero");
            }
            finally { reuse.CopyTo(Terraria.Main.timeItemSlotCannotBeReusedFor, 0); }

            // --- 17C.D: Full backpack native ground overflow ---
            BuildFishingArena(12, 10, LiquidID.Water);
            ClearActorBag();
            actor.inventory[0].SetDefaults(ItemID.GoldenFishingRod);
            for (int i = 1; i < 50; i++) { actor.inventory[i].SetDefaults(ItemID.StoneBlock); actor.inventory[i].stack = 9999; }
            actor.inventory[54].SetDefaults(ItemID.MasterBait);
            actor.inventory[54].stack = 10;
            actor.accFishingLine = true;
            for (int i = 0; i < Terraria.Main.maxItems; i++) Terraria.Main.item[i] = new Item();
            Check(TryFishGoal("帮我钓1件渔获", out _), "17C accepted fishing with full backpack");
            for (int tick = 0; tick < 5000 && Property(tasks, "CurrentGoalId") != null; tick++)
                TickFishingFrame();
            int groundOverflowCount = 0;
            for (int i = 0; i < Terraria.Main.maxItems; i++)
                if (Terraria.Main.item[i] is { active: true, IsAir: false, stack: > 0 })
                    groundOverflowCount += Terraria.Main.item[i].stack;
            var overflowWorkJson = JsonSerializer.Serialize(ReadField(tasks, "lastWorldWork"));
            Check(groundOverflowCount >= 1 && overflowWorkJson.Contains("\"totalOverflowItems\":"),
                $"17C full backpack produced native ground overflow (ground={groundOverflowCount}) and recorded overflow evidence");
            for (int i = 0; i < Terraria.Main.maxItems; i++) Terraria.Main.item[i] = new Item();

            // --- 17C.E: Stop mid-bite cancels bobber, prevents late settlement, preserves completed catches ---
            BuildFishingArena(12, 10, LiquidID.Water);
            ClearActorBag();
            actor.inventory[0].SetDefaults(ItemID.GoldenFishingRod);
            actor.inventory[54].SetDefaults(ItemID.MasterBait);
            actor.inventory[54].stack = 10;
            actor.accFishingLine = true;
            Check(TryFishGoal("先钓鱼，等我叫你再停止", out _), "17C accepted continuous fishing task");
            Projectile? midBiteBobber = null;
            for (int tick = 0; tick < 4000; tick++)
            {
                TickFishingFrame();
                for (int i = 0; i < Terraria.Main.maxProjectiles; i++)
                {
                    Projectile p = Terraria.Main.projectile[i];
                    if (p.active && p.bobber && p.owner == actor.whoAmI && p.wet)
                    {
                        midBiteBobber = p;
                        break;
                    }
                }
                if (midBiteBobber != null) break;
            }
            Check(midBiteBobber != null && midBiteBobber.active, "17C continuous fishing launched wet bobber");
            // Simulate an un-reeled catch waiting on bobber, then player says 停止!
            midBiteBobber!.ai[1] = ItemID.Bass;
            int bassBeforeStop = Enumerable.Range(0, 50).Where(s => actor.inventory[s].type == ItemID.Bass).Sum(s => actor.inventory[s].stack);
            Order("停止");
            int bassAfterStop = Enumerable.Range(0, 50).Where(s => actor.inventory[s].type == ItemID.Bass).Sum(s => actor.inventory[s].stack);
            // Attempt a stale/late GiveItemToPlayer on the cancelled bobber: must be blocked!
            typeof(Projectile).GetMethod("AI_061_FishingBobber_GiveItemToPlayer", all)!
                .Invoke(midBiteBobber, new object[] { actor, ItemID.Bass });
            int bassAfterLate = Enumerable.Range(0, 50).Where(s => actor.inventory[s].type == ItemID.Bass).Sum(s => actor.inventory[s].stack);
            Check(!midBiteBobber.active && bassAfterStop == bassBeforeStop && bassAfterLate == bassBeforeStop,
                "17C player stop clears bobber without awarding unhooked catch and blocks stale/duplicate settlement");

            // --- 17C.F: 16DE safety pause on enemy approach -> retract bobber -> resume same order -> finish ---
            BuildFishingArena(12, 10, LiquidID.Water);
            ClearActorBag();
            actor.inventory[0].SetDefaults(ItemID.GoldenFishingRod);
            actor.inventory[1].SetDefaults(ItemID.WoodenSword);
            actor.inventory[54].SetDefaults(ItemID.MasterBait);
            actor.inventory[54].stack = 15;
            actor.accFishingLine = true;
            Check(TryFishGoal("帮我钓2件渔获", out _), "17C started 2-catch order for 16DE safety pause/resume test");
            string? fishingGoalId = (string?)Property(tasks, "CurrentGoalId");
            // Wait until first bobber enters water
            Projectile? pausedBobber = null;
            for (int tick = 0; tick < 600 && pausedBobber == null; tick++)
            {
                TickFishingFrame();
                for (int i = 0; i < Terraria.Main.maxProjectiles; i++)
                    if (Terraria.Main.projectile[i] is { active: true, bobber: true, wet: true } p && p.owner == actor.whoAmI)
                    { pausedBobber = p; break; }
            }
            Check(pausedBobber != null, "17C bobber active in water before enemy appears");
            NPC CreateFixtureSlime(int slot, Vector2 pos, Vector2 velocity)
            {
                var s = new NPC { whoAmI = slot };
                s.SetDefaults(NPCID.BlueSlime);
                s.active = true;
                s.life = s.lifeMax = 50;
                s.damage = 10;
                s.position = pos;
                s.velocity = velocity;
                var hitProbe = (Terraria.ModLoader.GlobalNPC)New("CombatHitProbe");
                typeof(Terraria.ModLoader.GlobalType<Terraria.ModLoader.GlobalNPC>).GetProperty("PerEntityIndex", all)!
                    .SetValue(hitProbe, (short)0);
                Field(s, "_globals", new[] { hitProbe });
                Call(hitProbe, "OnSpawn", s, null);
                return Terraria.Main.npc[slot] = s;
            }
            // Spawn approaching hostile BlueSlime right next to AI
            CreateFixtureSlime(0, actor.Center + new Vector2(-28f, 0f) - new Vector2(16f, 12f), new Vector2(2f, 0f));
            TickFishingFrame();
            Check(!pausedBobber!.active && (string?)Property(tasks, "CurrentGoalId") == fishingGoalId,
                "17C enemy approach paused fishing via 16DE SafetyPause, retracted waiting bobber, and kept order alive");
            // Clear enemy and advance past 90-tick safety window -> order resumes and finishes 2/2!
            Terraria.Main.npc[0] = new NPC { whoAmI = 0 };
            for (int tick = 0; tick < 8000 && Property(tasks, "CurrentGoalId") != null; tick++)
                TickFishingFrame();
            var resumedWorkJson = JsonSerializer.Serialize(ReadField(tasks, "lastWorldWork"));
            Check(Property(tasks, "CurrentGoalId") == null && resumedWorkJson.Contains("\"status\":\"succeeded\""),
                "17C after danger cleared, same fishing order resumed and completed natively");

            // --- 17C.G: Logistics mode fishes normally AND never gains attack permission when enemy approaches ---
            BuildFishingArena(12, 10, LiquidID.Water);
            ClearActorBag();
            Field(demo, "<Role>k__BackingField", roleLogistics);
            actor.inventory[0].SetDefaults(ItemID.GoldenFishingRod);
            actor.inventory[1].SetDefaults(ItemID.WoodenSword);
            actor.inventory[54].SetDefaults(ItemID.MasterBait);
            actor.inventory[54].stack = 10;
            actor.accFishingLine = true;
            Check(TryFishGoal("帮我钓1件渔获", out _), "17C Logistics role accepted fishing goal");
            Projectile? logBobber = null;
            for (int tick = 0; tick < 600 && logBobber == null; tick++)
            {
                TickFishingFrame();
                for (int i = 0; i < Terraria.Main.maxProjectiles; i++)
                    if (Terraria.Main.projectile[i] is { active: true, bobber: true, wet: true } p && p.owner == actor.whoAmI)
                    { logBobber = p; break; }
            }
            Check(logBobber != null, "17C Logistics role cast bobber into water");
            // Spawn approaching enemy near Logistics AI while fishing -> must pause & retract bobber, NEVER attack!
            CreateFixtureSlime(0, actor.Center + new Vector2(-28f, 0f) - new Vector2(16f, 12f), new Vector2(2f, 0f));
            bool logisticsAttacked = false;
            for (int tick = 0; tick < 20; tick++)
            {
                TickFishingFrame();
                if ((bool)Property(demo, "AttackInputActive")!) logisticsAttacked = true;
            }
            Check(!logBobber!.active && !logisticsAttacked && !(bool)Property(demo, "CanParticipateInCombat")!,
                "17C Logistics AI paused fishing and retracted bobber on enemy approach without ever gaining attack permission");
            // Clear enemy -> Logistics AI resumes and completes the 1-catch fishing task!
            Terraria.Main.npc[0] = new NPC { whoAmI = 0 };
            for (int tick = 0; tick < 5000 && Property(tasks, "CurrentGoalId") != null; tick++)
                TickFishingFrame();
            var logWorkJson = JsonSerializer.Serialize(ReadField(tasks, "lastWorldWork"));
            Check(Property(tasks, "CurrentGoalId") == null && logWorkJson.Contains("\"status\":\"succeeded\""),
                "17C Logistics AI resumed and completed native fishing catch after danger cleared");

            // --- 17C.H: Angler daily quest query & one-step quest fish order ---
            BuildFishingArena(12, 10, LiquidID.Water);
            ClearActorBag();
            Field(demo, "<Role>k__BackingField", roleCombat);
            actor.inventory[0].SetDefaults(ItemID.GoldenFishingRod);
            actor.inventory[54].SetDefaults(ItemID.MasterBait);
            actor.inventory[54].stack = 10;
            Terraria.Main.anglerQuestItemNetIDs = new int[] { ItemID.Batfish };
            Terraria.Main.anglerQuest = 0;
            Terraria.Main.anglerQuestFinished = false;

            // Without Angler NPC in world: query explains missing NPC, order refuses cleanly
            for (int i = 0; i < Terraria.Main.maxNPCs; i++) Terraria.Main.npc[i] = new NPC { whoAmI = i };
            Check(TryFishGoal("今天渔夫要什么鱼？", out string noAnglerQuery) && noAnglerQuery.Contains("还没有渔夫"),
                "17C angler quest query reports missing Angler NPC");
            Check(!TryFishGoal("帮我钓今天的任务鱼", out string noAnglerOrder) && noAnglerOrder.Contains("还没有渔夫"),
                "17C angler quest fishing order refuses cleanly without Angler NPC");

            // With Angler NPC present: query reports today's quest fish + location hint; order starts FishingOrder for Batfish
            Terraria.Main.npc[0] = new NPC { whoAmI = 0, active = true, type = NPCID.Angler };
            Check(TryFishGoal("今天渔夫要什么鱼？", out string activeQuestQuery) &&
                  activeQuestQuery.Contains("地下/洞穴") && activeQuestQuery.Contains("帮我钓今天的任务鱼"),
                "17C angler quest query reports today's quest fish and location hint");
            Check(TryFishGoal("帮我钓今天的任务鱼", out string questOrderStart) && Property(tasks, "CurrentGoalId") != null,
                "17C angler quest fishing order resolves today's quest fish and starts FishingOrder");
            Order("停止");

            // Finished today: query reports done & order refuses cleanly
            Terraria.Main.anglerQuestFinished = true;
            Check(TryFishGoal("渔夫任务完成了吗？", out string doneQuestQuery) && doneQuestQuery.Contains("已完成"),
                "17C angler quest query reports finished status");
            Check(!TryFishGoal("帮我钓今天的任务鱼", out string doneQuestOrder) && doneQuestOrder.Contains("已完成"),
                "17C angler quest fishing order refuses cleanly when today's quest is already finished");
            Terraria.Main.anglerQuestFinished = false;
            Terraria.Main.npc[0] = new NPC { whoAmI = 0 };

            // Restore Combat role cleanly
            Field(demo, "<Role>k__BackingField", roleCombat);
            Order("停止");
        }
    }
}
