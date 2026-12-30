using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace TerrariaPlayerAgent.GameplaySelfCheck;

internal sealed partial class GameplayFixture
{
    internal void RunShopTeleport()
    {
        // --- Batch 15: 14.1P chat-preservation fix + 15A NPC/Shop + 15B Containers + 15C Native Teleports ---
        {
            // Restore built-in host stub for Batch 15 checks.
            Field(builtIn, "core", fixtureCore);
            Check((bool)Call(lease, "Renew", host, Environment.TickCount64)!, "batch 15 host lease active");
            var b15SelectionType = asm.GetType("TerrariaPlayerAgent.Common.IntentSelection")!;
            var b15EmptySel = Activator.CreateInstance(b15SelectionType)!;
            string Speak15(string message, string token = "") =>
                (string)Call(tasks, "RouteCompanionMessage", 0, message, actor, b15EmptySel, token)!;
            object? Pending15() => tasks.GetType().GetField("pendingModel", all)!.GetValue(tasks);
            string? PendingId15() => Pending15() is { } p ? (string)Property(Property(p, "goal")!, "id")! : null;

            // Clear any leftover world state and build a clean flat ground row at y=60.
            Order("停止");
            for (int i = 0; i < Terraria.Main.maxNPCs; i++) Terraria.Main.npc[i] = new NPC { whoAmI = i };
            for (int i = 0; i < Terraria.Main.maxItems; i++) Terraria.Main.item[i] = new Item();
            Array.Fill(Terraria.Main.chest, null!);
            for (int x = 15; x < 95; x++)
            {
                for (int y = 40; y < 65; y++)
                {
                    var tile = Terraria.Main.tile[x, y];
                    tile.ClearEverything();
                    if (y >= 60) { tile.HasTile = true; tile.TileType = TileID.Dirt; }
                }
            }
            Terraria.Main.tileSolid[TileID.Dirt] = true;
            Terraria.Main.tileSolid[TileID.Stone] = true;
            Terraria.Main.tileSolid[TileID.Sand] = true;
            Terraria.Main.tileSolid[TileID.Ash] = true;
            actor.dead = false; actor.statLife = actor.statLifeMax2 = 100;
            owner.dead = false; owner.statLife = owner.statLifeMax2 = 100;
            actor.position = new Vector2(40 * 16, 60 * 16 - actor.height);
            actor.velocity = Vector2.Zero;
            owner.position = new Vector2(42 * 16, 60 * 16 - owner.height);
            owner.velocity = Vector2.Zero;
            for (int i = 0; i < 58; i++) actor.inventory[i] = new Item();

            // 1) 14.1P residual bugfix: ordinary chat and read-only queries must NOT clear pending confirmation/clarification.
            void PutTestChest15(int slot, int cx, int cy, string name)
            {
                var chest = new Chest { x = cx, y = cy, name = name };
                for (int k = 0; k < chest.item.Length; k++) chest.item[k] = new Item();
                Terraria.Main.chest[slot] = chest;
                for (int dx = 0; dx < 2; dx++)
                    for (int dy = 0; dy < 2; dy++)
                    {
                        var ct = Terraria.Main.tile[cx + dx, cy + dy];
                        ct.HasTile = true; ct.TileType = TileID.Containers;
                        ct.TileFrameX = (short)(dx * 18); ct.TileFrameY = (short)(dy * 18);
                    }
            }
            PutTestChest15(0, 38, 58, "左箱");
            Terraria.Main.chest[0].item[0] = new Item(ItemID.Wood) { stack = 15 };
            PutTestChest15(1, 44, 58, "右箱");
            Terraria.Main.chest[1].item[0] = new Item(ItemID.IronBar) { stack = 20 };

            // Offline model: unrecognized chat preserves pending confirmation.
            Field(builtIn, "core", null);
            Check(Speak15("整理一下仓库").Contains("回复「确认」"), "14.1P fix setup: offline warehouse confirmation created");
            string keepTokenOffline = PendingId15()!;
            string offlineChatReply = Speak15("今天这片草原风景真不错啊");
            Check(offlineChatReply.Contains("仍保留") && PendingId15() == keepTokenOffline,
                "14.1P fix: unrecognized chat while model offline preserves pending confirmation");
            Check(Speak15("你还剩多少血？").Contains("生命") && PendingId15() == keepTokenOffline,
                "14.1P fix: health query preserves pending confirmation");
            Check(Speak15("确认", keepTokenOffline).Contains("已接收"),
                "14.1P fix: preserved confirmation still executes after offline chat and status query");
            Order("停止");

            // Online model: unrecognized chat classified as 'chat' or 'no_action' restores pending confirmation.
            Field(builtIn, "core", fixtureCore);
            Check(Speak15("整理一下仓库").Contains("回复「确认」"), "14.1P fix setup: online warehouse confirmation created");
            string keepTokenOnline = PendingId15()!;
            Check(Speak15("刚才那只史莱姆蹦得真高").Contains("核对"), "14.1P fix: online unrecognized chat enters model classification");
            var chatIntent = ClaimIntent();
            Check(Accepted(IntentResult(chatIntent, "chat")) && PendingId15() == keepTokenOnline,
                "14.1P fix: model 'chat' classification restores pending confirmation without loss");
            Check(Speak15("嗯哼好像天要黑了").Contains("核对"), "14.1P fix: second unrecognized chat enters classification");
            var noActionIntent = ClaimIntent();
            Check(Accepted(IntentResult(noActionIntent, "no_action")) && PendingId15() == keepTokenOnline,
                "14.1P fix: model 'no_action' classification restores pending confirmation");
            Check(Speak15("确认", keepTokenOnline).Contains("已接收"),
                "14.1P fix: restored confirmation token executes cleanly");
            Order("停止");

            // A new clarification retires the old proposal even if the player declines.
            Speak15("整理一下仓库");
            string priorOffer = PendingId15()!;
            Speak15("帮忙从附近拿些东西备用");
            var combinedQuestion = ClaimIntent();
            Check(Accepted(IntentResult(combinedQuestion, "clarify", reason: "chest_quantity")) &&
                Speak15("还缺什么信息？").Contains("多少") && Speak15("确认", priorOffer).Contains("失效"),
                "a simulated model clarification retires the prior offer");
            Check(Speak15("左箱，改成三个").Contains("补充"), "model clarification accepts both fields in one answer");
            var amended = ClaimIntent();
            Check(amended.GetProperty("lastQuestion").GetString()!.Contains("多少") &&
                amended.GetProperty("answers")[0].GetString() == "左箱，改成三个" &&
                !Accepted(IntentResult(combinedQuestion, "no_action")) &&
                Accepted(IntentResult(amended, "propose", "take_chest", new { chest = 1, item = $"#{ItemID.Wood}", quantity = 3 })) &&
                Speak15("要确认什么").Contains("×3") && Terraria.Main.chest[0].item[0].stack == 15,
                "latest reply carries question context but still requires confirmation for model writes");
            Speak15("不确认", PendingId15()!);
            Check(Pending15() == null && Terraria.Main.chest[0].item[0].stack == 15, "declined interpretation leaves no older offer");
            // Expired pending confirmation must NOT be resurrected when chat returns.
            Check(Speak15("整理一下仓库").Contains("回复「确认」"), "14.1P fix setup: expirable confirmation created");
            var expPending = Pending15()!;
            var expGoal = Property(expPending, "goal")!;
            Check(Speak15("随便聊聊今天天气").Contains("核对"), "14.1P fix: chat enters classification while confirmation pending");
            expGoal.GetType().GetProperty("Deadline", all)!.SetValue(expGoal, Environment.TickCount64 - 1);
            var expChatIntent = ClaimIntent();
            Check(Accepted(IntentResult(expChatIntent, "chat")) && Pending15() == null,
                "14.1P fix: expired confirmation is never resurrected after chat classification");
            Order("停止");

            // 2) 15A: Native NPC discovery, talk, shop browse, buy, sell & failure boundaries.
            Terraria.GameContent.UI.CustomCurrencyManager.Initialize();
            for (int id = 0; id < ItemID.Count; id++)
                if (!ContentSamples.ItemsByType.ContainsKey(id))
                    ContentSamples.ItemsByType[id] = new Item(id);
            if (!Terraria.ModLoader.NPCShopDatabase.AllShops.Any())
            {
                typeof(Terraria.ModLoader.NPCShopDatabase).GetMethod("Initialize", all)!.Invoke(null, null);
                typeof(Terraria.ModLoader.NPCShopDatabase).GetMethod("FinishSetup", all)!.Invoke(null, null);
            }
            Terraria.Main.ShopHelper ??= new Terraria.GameContent.ShopHelper();
            Call(Terraria.Main.ShopHelper, "ReinitializePersonalityDatabase");
            Terraria.Main.BestiaryTracker ??= new Terraria.GameContent.Bestiary.BestiaryUnlocksTracker();

            // Spawn Merchant at x=49 (outside immediate reach so AI walks via TerrainRoute), Nurse at x=36, Travelling Merchant at x=42.
            NPC merchant = Terraria.Main.npc[10] = new NPC { whoAmI = 10 };
            merchant.SetDefaults(NPCID.Merchant);
            merchant.active = true; merchant.friendly = true; merchant.townNPC = true; merchant.life = merchant.lifeMax = 250;
            merchant.GivenName = "阿尔弗雷德";
            merchant.position = new Vector2(49 * 16, 60 * 16 - merchant.height);

            NPC nurse = Terraria.Main.npc[11] = new NPC { whoAmI = 11 };
            nurse.SetDefaults(NPCID.Nurse);
            nurse.active = true; nurse.friendly = true; nurse.townNPC = true; nurse.life = nurse.lifeMax = 250;
            nurse.GivenName = "汉娜";
            nurse.position = new Vector2(38 * 16, 60 * 16 - nurse.height);

            NPC traveler = Terraria.Main.npc[12] = new NPC { whoAmI = 12 };
            traveler.SetDefaults(NPCID.TravellingMerchant);
            traveler.active = true; traveler.friendly = true; traveler.townNPC = true; traveler.life = traveler.lifeMax = 250;
            traveler.GivenName = "旅行者";
            traveler.position = new Vector2(41 * 16, 60 * 16 - traveler.height);
            Array.Clear(Terraria.Main.travelShop);
            Terraria.Main.travelShop[0] = ItemID.Stopwatch;
            Terraria.Main.travelShop[1] = ItemID.DynastyWood;

            // Also register a third-party style custom shop for Guide? Better: register a custom NPCShop on a modded-like unused NPC type or test Tavernkeep special currency.
            NPC bartender = Terraria.Main.npc[13] = new NPC { whoAmI = 13 };
            bartender.SetDefaults(NPCID.DD2Bartender);
            bartender.active = true; bartender.friendly = true; bartender.townNPC = true; bartender.life = bartender.lifeMax = 250;
            bartender.position = new Vector2(42 * 16, 60 * 16 - bartender.height);

            // Read-only NPC discovery does not clear pending confirmation.
            Check(Speak15("整理一下仓库").Contains("回复「确认」"), "15A setup: confirmation pending before NPC query");
            string tokenBeforeNpcRead = PendingId15()!;
            string nearbyNpcsReply = Speak15("附近有哪些NPC？");
            Check(nearbyNpcsReply.Contains("阿尔弗雷德") && nearbyNpcsReply.Contains("汉娜") &&
                PendingId15() == tokenBeforeNpcRead,
                "15A: read-only nearby NPC discovery lists friendly NPCs without clearing pending confirmation");
            Order("停止");

            // Travelling Merchant shop query uses real Main.travelShop stock.
            string travelShopReply = Speak15("看看旅商今天卖什么");
            Check(travelShopReply.Contains(Lang.GetItemNameValue(ItemID.Stopwatch)) &&
                travelShopReply.Contains(Lang.GetItemNameValue(ItemID.DynastyWood)),
                "15A: Travelling Merchant browse reads real native Main.travelShop stock and prices");

            // Nurse has no shop -> rejected for buy, allowed for talk.
            Check(Goal("去护士那里买5个火把", out string nurseBuyErr) is false && nurseBuyErr.Contains("不提供商店"),
                "15A: buying from a non-shop NPC (Nurse) is cleanly refused");
            Check(Goal("跟护士对话", out string nurseChat) is true && nurseChat.Contains("汉娜"),
                "15A: talking to a friendly NPC in reach returns native dialogue");

            // Special currency item (Tavernkeep's Defender Medals item) is refused clearly.
            Check(Goal($"去酒馆老板那里买1个#{ItemID.DD2FlameburstTowerT1Popper}", out _) is true,
                "15A: Tavernkeep special-currency order accepted for reach check");
            for (int t = 0; t < 15 && Property(tasks, "CurrentGoalId") != null; t++) Step();
            string tavernResult = (string?)tasks.GetType().GetField("lastResult", all)!.GetValue(tasks) ?? "";
            Check(tavernResult.Contains("特殊货币"),
                $"15A: special-currency shop item is cleanly refused with reason (got={tavernResult})");

            // Give AI 2 Silver Coins (200 copper) and buy 20 Torches (vanilla 50 copper each -> 1000 copper -> insufficient!).
            actor.inventory[50] = new Item(ItemID.SilverCoin) { stack = 2 };
            Check(Goal("去商人那里买20个火把", out _) is true, "15A: distant merchant buy order accepted");
            for (int t = 0; t < 240 && Property(tasks, "CurrentGoalId") != null; t++)
            {
                Call(demo, "PreUpdatePlayers");
                actor.position += actor.velocity;
                if (actor.controlRight) actor.position.X += 3f;
                if (actor.controlLeft) actor.position.X -= 3f;
                Step();
            }
            int torchesAfterLowFunds = actor.inventory.Take(50).Where(i => i.type == ItemID.Torch).Sum(i => i.stack);
            Check(torchesAfterLowFunds > 0 && torchesAfterLowFunds < 20 &&
                ((string?)tasks.GetType().GetField("lastResult", all)!.GetValue(tasks) ?? "").Contains("货币不足"),
                $"15A: AI walks to Merchant, buys only what coins afford ({torchesAfterLowFunds}/20) and reports insufficient coins");

            for (int i = 0; i < 58; i++) actor.inventory[i] = new Item();
            actor.inventory[50] = new Item(ItemID.SilverCoin, 2);
            actor.inventory[0] = new Item(ItemID.Wood, 8);
            actor.inventory[1] = new Item(ItemID.Gel, 8);
            Order("准备 火把*20，从商人买20个火把");
            for (int t = 0; t < 60 && Property(tasks, "CurrentGoalId") != null; t++) Step();
            int suppliedTorches = actor.inventory.Take(50).Where(i => i.type == ItemID.Torch).Sum(i => i.stack);
            var supplyReceipt = tasks.GetType().GetField("planReceipt", all)!.GetValue(tasks)!;
            var supplyEvidence = JsonSerializer.SerializeToElement(Property(supplyReceipt, "Evidence"));
            Check(suppliedTorches >= 20 && suppliedTorches < 23 && supplyEvidence.GetProperty("status").GetString() == "succeeded" &&
                supplyEvidence.GetProperty("receipts").GetArrayLength() == 2 &&
                supplyEvidence.GetProperty("receipts")[0].GetProperty("status").GetString() == "partial",
                $"one partial purchase followed by native recipe batches covers the remaining gap without rebuying: {supplyEvidence}");

            // Give AI 1 Gold Coin (10,000 copper) and buy 20 Torches -> native payment + change + exact 20 torches.
            for (int i = 0; i < 58; i++) actor.inventory[i] = new Item();
            actor.inventory[50] = new Item(ItemID.GoldCoin) { stack = 1 };
            long coinsBeforeBuy = (long)asm.GetType("TerrariaPlayerAgent.Common.WorldNpcShop")!
                .GetMethod("CountCoins", all)!.Invoke(null, [actor])!;
            Check(Goal("从护士以外的商人那里买20个火把", out _) is true, "15A: buy 20 torches from Merchant (excluding Nurse) accepted");
            for (int t = 0; t < 60 && Property(tasks, "CurrentGoalId") != null; t++) Step();
            int torchesBought = actor.inventory.Take(50).Where(i => i.type == ItemID.Torch).Sum(i => i.stack);
            long coinsAfterBuy = (long)asm.GetType("TerrariaPlayerAgent.Common.WorldNpcShop")!
                .GetMethod("CountCoins", all)!.Invoke(null, [actor])!;
            Check(torchesBought == 20 && coinsAfterBuy < coinsBeforeBuy && coinsAfterBuy > 0,
                $"15A: native BuyItem deducts coins with change (before={coinsBeforeBuy}, after={coinsAfterBuy}) and grants 20 torches");

            Order("准备 火把*25，从商人买25个火把");
            for (int t = 0; t < 60 && Property(tasks, "CurrentGoalId") != null; t++) Step();
            Check(actor.inventory.Take(50).Where(i => i.type == ItemID.Torch).Sum(i => i.stack) == 25 &&
                Property(tasks, "CurrentGoalId") == null, "preparation spends only for the five missing torches");

            // Full inventory refuses buy without spending coins.
            for (int i = 0; i < 50; i++) actor.inventory[i] = new Item(ItemID.WoodenSword);
            long coinsBeforeFull = (long)asm.GetType("TerrariaPlayerAgent.Common.WorldNpcShop")!
                .GetMethod("CountCoins", all)!.Invoke(null, [actor])!;
            Check(Goal("去商人那里买1个火把", out _) is true, "15A: buy with full bag starts order");
            for (int t = 0; t < 20 && Property(tasks, "CurrentGoalId") != null; t++) Step();
            long coinsAfterFull = (long)asm.GetType("TerrariaPlayerAgent.Common.WorldNpcShop")!
                .GetMethod("CountCoins", all)!.Invoke(null, [actor])!;
            Check(coinsAfterFull == coinsBeforeFull &&
                ((string?)tasks.GetType().GetField("lastResult", all)!.GetValue(tasks) ?? "").Contains("容量不足"),
                "15A: full inventory refuses purchase without spending coins");

            // Native SellItem: sell 3 unfavorited Wooden Swords while protecting favorited Wooden Sword and equipped armor.
            for (int i = 0; i < 58; i++) actor.inventory[i] = new Item();
            actor.inventory[0] = new Item(ItemID.WoodenSword) { favorited = true };
            actor.inventory[1] = new Item(ItemID.WoodenSword);
            actor.inventory[2] = new Item(ItemID.WoodenSword);
            actor.inventory[3] = new Item(ItemID.WoodenSword);
            actor.armor[0] = new Item(ItemID.WoodHelmet);
            // Spoken companion sell requires confirmation first.
            Check(Speak15("把背包里3个木剑卖给商人").Contains("回复「确认」") &&
                actor.inventory.Take(50).Count(i => i.type == ItemID.WoodenSword) == 4,
                "15A: companion spoken sell creates confirmation proposal before selling");
            string sellToken = PendingId15()!;
            Check(Speak15("确认", sellToken).Contains("前往"), "15A: confirmed sell starts NpcShopOrder");
            for (int t = 0; t < 30 && Property(tasks, "CurrentGoalId") != null; t++) Step();
            long coinsAfterSell = (long)asm.GetType("TerrariaPlayerAgent.Common.WorldNpcShop")!
                .GetMethod("CountCoins", all)!.Invoke(null, [actor])!;
            Check(actor.inventory[0].type == ItemID.WoodenSword && actor.inventory[0].favorited &&
                actor.inventory.Take(50).Count(i => i.type == ItemID.WoodenSword) == 1 &&
                actor.armor[0].type == ItemID.WoodHelmet && coinsAfterSell > 0,
                $"15A: native SellItem sells 3 unfavorited swords for {coinsAfterSell} copper, preserving favorited and equipped items");

            // Stop mid-order cancels NPC interaction cleanly.
            actor.position = new Vector2(20 * 16, 60 * 16 - actor.height);
            Check(Goal("去商人那里买5个火把", out _) is true && Property(tasks, "CurrentGoalId") != null, "15A: distant buy starts");
            Order("停止");
            Check(Property(tasks, "CurrentGoalId") == null, "15A: stop cancels in-progress NPC shop order");

            // 3) 15B: Native container items (Boss Bag, Fishing Crate, Present, LockBox, overflow, favorites, stop).
            Terraria.Main.ItemDropsDB ??= new Terraria.GameContent.ItemDropRules.ItemDropDatabase();
            if (Terraria.Main.ItemDropsDB.GetRulesForItemID(ItemID.EyeOfCthulhuBossBag).Count == 0)
                Terraria.Main.ItemDropsDB.Populate();
            Terraria.Main.ItemDropSolver = new Terraria.GameContent.ItemDropRules.ItemDropResolver(Terraria.Main.ItemDropsDB);
            var containerApi = asm.GetType("TerrariaPlayerAgent.Common.NativeContainer")!;
            var modeSwitch = new Item(ItemID.Gel);
            typeof(Item).GetProperty("ModItem", all)!.SetValue(modeSwitch,
                System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(SampleModeSwitch)));
            Check(Terraria.ModLoader.ItemLoader.CanRightClick(modeSwitch) &&
                !(bool)containerApi.GetMethod("IsStandardContainer", all)!.Invoke(null, [modeSwitch])! &&
                !(bool)containerApi.GetMethod("IsStandardContainer", all)!.Invoke(null,
                    [new Item { type = int.MaxValue, stack = 1 }])!,
                "Right-click alone and stale item ids must not authorize a container open");
            Terraria.Main.GameMode = GameModeID.Expert;
            actor.position = new Vector2(40 * 16, 60 * 16 - actor.height);
            for (int i = 0; i < 58; i++) actor.inventory[i] = new Item();
            for (int i = 0; i < Terraria.Main.maxItems; i++) Terraria.Main.item[i] = new Item();

            // Boss Bag via spoken companion input requires confirmation; direct execution grants real native loot.
            actor.inventory[0] = new Item(ItemID.EyeOfCthulhuBossBag) { stack = 2 };
            Check(Speak15("打开一个克苏鲁之眼的宝藏袋").Contains("回复「确认」") && actor.inventory[0].stack == 2,
                "15B: opening Boss Bag via companion chat asks for confirmation first");
            string bagToken = PendingId15()!;
            Check(Speak15("确认", bagToken).Contains("开始开启"), "15B: confirmed Boss Bag opening starts ContainerOrder");
            for (int t = 0; t < 20 && Property(tasks, "CurrentGoalId") != null; t++) Step();
            bool gotEocShield = actor.inventory.Take(50).Any(i => i.type == ItemID.EoCShield);
            int totalBagLoot = actor.inventory.Take(58).Count(i => !i.IsAir && i.type != ItemID.EyeOfCthulhuBossBag);
            string bagLast = (string?)tasks.GetType().GetField("lastResult", all)!.GetValue(tasks) ?? "";
            Check(actor.inventory[0].stack == 1 && gotEocShield && totalBagLoot >= 2,
                $"15B: native Boss Bag consumed 1 and yielded real drops including Shield of Cthulhu (stack={actor.inventory[0].stack}, slots={totalBagLoot}, last={bagLast})");

            // Fishing Crates: open 3 Wooden Crates and test stop after first crate preserves partial progress.
            for (int i = 0; i < 58; i++) actor.inventory[i] = new Item();
            for (int i = 0; i < Terraria.Main.maxItems; i++) Terraria.Main.item[i] = new Item();
            actor.inventory[0] = new Item(ItemID.WoodenCrate) { stack = 5 };
            Check(Speak15("把背包里的三个木匣打开").Contains("开始开启"), "15B: ordinary wooden crate runs directly without extra confirmation");
            Step(); // Opens 1st crate and enters cooldown.
            Order("停止"); // Cancel before 2nd crate.
            Check(actor.inventory[0].stack == 4 &&
                ((string?)tasks.GetType().GetField("lastResult", all)!.GetValue(tasks) ?? "").Contains("已开启"),
                "15B: stopping multi-crate order preserves 1st opened crate and does not open remaining");

            // Full 3-crate run completes cleanly.
            Check(Goal("把背包里的三个木匣打开", out _) is true, "15B: opening 3 wooden crates accepted");
            for (int t = 0; t < 80 && Property(tasks, "CurrentGoalId") != null; t++) Step();
            Check(actor.inventory[0].stack == 1, "15B: 3 wooden crates consumed exactly 3 stacks");

            // Present opens natively.
            for (int i = 0; i < 58; i++) actor.inventory[i] = new Item();
            actor.inventory[0] = new Item(ItemID.Present) { stack = 1 };
            Check(Goal("打开一个礼物，然后告诉我获得了什么", out _) is true, "15B: Present open command accepted");
            for (int t = 0; t < 20 && Property(tasks, "CurrentGoalId") != null; t++) Step();
            Check(!actor.inventory.Any(i => i.type == ItemID.Present) &&
                actor.inventory.Take(58).Any(i => !i.IsAir),
                "15B: Present consumed and rewards attributed from real game state");

            // Golden Lock Box requires Golden Key; without key it fails without consuming Lock Box.
            for (int i = 0; i < 58; i++) actor.inventory[i] = new Item();
            actor.inventory[0] = new Item(ItemID.LockBox) { stack = 1 };
            Check(Goal($"打开一个#{ItemID.LockBox}", out string lockNoKey) is false && lockNoKey.Contains("金钥匙") &&
                actor.inventory[0].stack == 1, "15B: Lock Box without Golden Key is refused without consuming item");
            actor.inventory[1] = new Item(ItemID.GoldenKey) { stack = 1 };
            Check(Goal($"打开一个#{ItemID.LockBox}", out _) is true, "15B: Lock Box with Golden Key accepted");
            for (int t = 0; t < 20 && Property(tasks, "CurrentGoalId") != null; t++) Step();
            Check(!actor.inventory.Any(i => i.type is ItemID.LockBox or ItemID.GoldenKey) &&
                actor.inventory.Take(58).Any(i => !i.IsAir),
                "15B: Lock Box consumes Golden Key and opens natively");

            // Full backpack causes genuine ground overflow reported honestly.
            for (int i = 0; i < 58; i++) actor.inventory[i] = new Item();
            for (int i = 0; i < Terraria.Main.maxItems; i++) Terraria.Main.item[i] = new Item();
            for (int i = 0; i < 49; i++) actor.inventory[i] = new Item(ItemID.WoodenSword);
            actor.inventory[49] = new Item(ItemID.EyeOfCthulhuBossBag) { stack = 2 };
            Check(Goal($"打开一个#{ItemID.EyeOfCthulhuBossBag}", out _) is true, "15B: opening Boss Bag with full backpack accepted");
            for (int t = 0; t < 20 && Property(tasks, "CurrentGoalId") != null; t++) Step();
            bool hasOverflowOnGround = Terraria.Main.item.Any(i => i is { active: true, IsAir: false, stack: > 0 });
            Check(actor.inventory[49].stack == 1 && hasOverflowOnGround &&
                ((string?)tasks.GetType().GetField("lastResult", all)!.GetValue(tasks) ?? "").Contains("溢出到地面"),
                "15B: full backpack leaves overflow rewards on ground and reports ground overflow");

            // Favorited container and non-container Boss summon item are refused.
            for (int i = 0; i < 58; i++) actor.inventory[i] = new Item();
            actor.inventory[0] = new Item(ItemID.WoodenCrate) { stack = 1, favorited = true };
            actor.inventory[1] = new Item(ItemID.SuspiciousLookingEye) { stack = 1 };
            Check(Goal("打开一个木匣", out string favBagErr) is false && favBagErr.Contains("收藏") && actor.inventory[0].stack == 1,
                "15B: favorited container is protected");
            Check(Goal("打开一个#43", out string summonErr) is false && summonErr.Contains("不属于") && actor.inventory[1].stack == 1,
                "15B: Boss summon item is refused as non-container");

            // 4) 15C: Native teleports (Magic Conch, Demon Conch, Shellphone modes, Teleportation Potion, Wormhole Potion).
            var savedTileMap = Terraria.Main.tile;
            int savedMaxX = Terraria.Main.maxTilesX, savedMaxY = Terraria.Main.maxTilesY;
            double savedSurface = Terraria.Main.worldSurface, savedRock = Terraria.Main.rockLayer;
            int savedSpawnX = Terraria.Main.spawnTileX, savedSpawnY = Terraria.Main.spawnTileY;
            try
            {
                Terraria.Main.maxTilesX = 420;
                Terraria.Main.maxTilesY = 300;
                Terraria.Main.worldSurface = 80;
                Terraria.Main.rockLayer = 120;
                Terraria.Main.spawnTileX = 210;
                Terraria.Main.spawnTileY = 60;
                Terraria.Main.tile = (Tilemap)Activator.CreateInstance(typeof(Tilemap), all, null, [(ushort)420, (ushort)300], null)!;
                // Surface ground across beaches and spawn at y=60.
                for (int x = 10; x < 410; x++)
                {
                    for (int y = 60; y < 65; y++) { var t = Terraria.Main.tile[x, y]; t.HasTile = true; t.TileType = x is < 100 or > 320 ? TileID.Sand : TileID.Dirt; }
                }
                // Underground floor for TeleportationPotion (y=110).
                for (int x = 100; x < 220; x++)
                {
                    var t = Terraria.Main.tile[x, 110]; t.HasTile = true; t.TileType = TileID.Stone;
                }
                // Underworld floor for DemonConch (UnderworldLayer = 300 - 200 = 100 -> target range y=120..200).
                for (int x = 105; x < 315; x++)
                {
                    for (int y = 155; y < 160; y++) { var t = Terraria.Main.tile[x, y]; t.HasTile = true; t.TileType = TileID.Ash; }
                }

                void RunSurvivalUseTicks(int maxTicks)
                {
                    for (int tick = 0; tick < maxTicks; tick++)
                    {
                        gameTick.SetValue(null, Terraria.Main.GameUpdateCount + 1);
                        Call(demo, "PreUpdatePlayers");
                        actor.ItemCheck();
                        Call(tasks, "UpdateOwnershipAndCompanion");
                        if (tasks.GetType().GetField("survivalUse", all)!.GetValue(tasks) == null) break;
                    }
                }

                // Magic Conch: teleports to ocean beach natively without consuming item.
                for (int i = 0; i < 58; i++) actor.inventory[i] = new Item();
                actor.inventory[0] = new Item(ItemID.MagicConch);
                actor.position = new Vector2(180 * 16, 60 * 16 - actor.height);
                Vector2 beforeConch = actor.position;
                Check(Goal("使用魔法海螺", out _) is true, "15C: Magic Conch order accepted");
                RunSurvivalUseTicks(120);
                Check(actor.position != beforeConch && (actor.position.X > 300 * 16 || actor.position.X < 100 * 16) &&
                    actor.inventory[0].type == ItemID.MagicConch && actor.inventory[0].stack == 1,
                    $"15C: Magic Conch natively teleports AI to ocean beach (x={actor.position.X / 16:F1}) without consuming item");

                // Demon Conch: teleports to Underworld natively without consuming item (and companion chat requires confirm).
                actor.inventory[0] = new Item(ItemID.DemonConch);
                actor.position = new Vector2(210 * 16, 60 * 16 - actor.height);
                Check(Speak15($"use {ItemID.DemonConch}").Contains("回复「确认」") && Property(tasks, "CurrentGoalId") == null,
                    "numeric use cannot skip the hazardous teleport confirmation");
                Check(Speak15("使用恶魔海螺").Contains("回复「确认」"), "15C: Demon Conch via companion chat asks confirmation");
                string demonToken = PendingId15()!;
                Check(Speak15("确认", demonToken).Contains("正在使用"), "15C: confirmed Demon Conch starts native item use");
                RunSurvivalUseTicks(120);
                Check(actor.position.Y / 16f >= Terraria.Main.UnderworldLayer &&
                    actor.inventory[0].type == ItemID.DemonConch,
                    $"15C: Demon Conch natively teleports AI to Underworld (y={actor.position.Y / 16:F1})");

                // Shellphone: switch from Dummy -> Spawn mode and teleport to world spawn natively.
                actor.inventory[0] = new Item(ItemID.ShellphoneDummy);
                actor.position = new Vector2(140 * 16, 60 * 16 - actor.height);
                Check(Speak15("切换贝壳电话到世界出生点").Contains("出生点") && actor.inventory[0].type == ItemID.ShellphoneSpawn,
                    "15C: Shellphone switches mode natively via ChangeItemType");
                Check(Goal("使用贝壳电话去世界出生点", out _) is true, "15C: Shellphone Spawn mode accepted");
                RunSurvivalUseTicks(120);
                Check(MathF.Abs(actor.Center.X - 210 * 16) < 48f && actor.inventory[0].type == ItemID.ShellphoneSpawn,
                    $"15C: Shellphone Spawn mode natively teleports AI to world spawn (x={actor.Center.X / 16:F1})");

                // Teleportation Potion: native random teleport consumes 1 potion; stopping mid-animation cancels without spending.
                actor.inventory[0] = new Item(ItemID.TeleportationPotion) { stack = 3 };
                actor.position = new Vector2(210 * 16, 60 * 16 - actor.height);
                Vector2 beforeTpPot = actor.position;
                Check(Goal("使用传送药水", out _) is true, "15C: Teleportation Potion accepted");
                // Advance 2 ticks then stop before itemTime reaches 2.
                RunSurvivalUseTicks(2);
                Order("停止");
                RunSurvivalUseTicks(30);
                Check(actor.position == beforeTpPot && actor.inventory[0].stack == 3,
                    "15C: stopping Teleportation Potion mid-animation cancels teleport and preserves stack");
                Check(Goal("使用传送药水", out _) is true, "15C: Teleportation Potion re-accepted");
                RunSurvivalUseTicks(60);
                Check(actor.position != beforeTpPot && actor.inventory[0].stack == 2,
                    $"15C: Teleportation Potion natively teleports AI (to {actor.position.X / 16:F1},{actor.position.Y / 16:F1}) and consumes 1 bottle (stack={actor.inventory[0].stack})");

                // Wormhole Potion: checks team, favorite protection, native TakeUnityPotion, and teleports to teammate.
                actor.inventory[0] = new Item(ItemID.WormholePotion) { stack = 1, favorited = true };
                actor.team = 0; owner.team = 0;
                actor.position = new Vector2(120 * 16, 60 * 16 - actor.height);
                owner.position = new Vector2(260 * 16, 60 * 16 - owner.height);
                Check(Goal("使用虫洞药水", out string noTeamErr) is false && noTeamErr.Contains("同一队伍") &&
                    actor.inventory[0].stack == 1,
                    "15C: Wormhole Potion refuses when not in a shared non-zero team");
                actor.team = 1; owner.team = 1;
                Check(Goal("使用虫洞药水", out string favPotErr) is false && favPotErr.Contains("收藏") &&
                    actor.inventory[0].stack == 1,
                    "15C: Wormhole Potion protects favorited stack");
                actor.inventory[1] = new Item(ItemID.WormholePotion) { stack = 2 };
                Check(Speak15("用虫洞药水传送到我身边").Contains("虫洞药水传送到") &&
                    actor.inventory[0].stack == 1 && actor.inventory[0].favorited &&
                    actor.inventory[1].stack == 1 &&
                    Vector2.Distance(actor.position, owner.position) < 4f,
                    "15C: Wormhole Potion consumes 1 unfavorited bottle, preserves favorited stack, and teleports to same-team player");
            }
            finally
            {
                Terraria.Main.tile = savedTileMap;
                Terraria.Main.maxTilesX = savedMaxX;
                Terraria.Main.maxTilesY = savedMaxY;
                Terraria.Main.worldSurface = savedSurface;
                Terraria.Main.rockLayer = savedRock;
                Terraria.Main.spawnTileX = savedSpawnX;
                Terraria.Main.spawnTileY = savedSpawnY;
                actor.team = 0; owner.team = 0;
            }

            // 5) Unified Intent Skills for 15A/15B/15C via intent-poll / intent-result.
            actor.position = new Vector2(40 * 16, 60 * 16 - actor.height);
            for (int i = 0; i < 58; i++) actor.inventory[i] = new Item();
            actor.inventory[0] = new Item(ItemID.Present) { stack = 2 };
            actor.inventory[50] = new Item(ItemID.SilverCoin) { stack = 5 };
            Order("劳驾帮我问问旅行者卖啥");
            var npcIntent = ClaimIntent();
            var intentFacts = npcIntent.GetProperty("facts");
            Check(intentFacts.GetProperty("npcs").GetArrayLength() >= 2 &&
                intentFacts.GetProperty("containers").GetArrayLength() >= 1 &&
                intentFacts.GetProperty("coins").GetString()!.Contains("银"),
                "15 unified intent-poll exports live npcs, containers and coins facts");
            int travelChoice = intentFacts.GetProperty("npcs").EnumerateArray()
                .Single(n => n.GetProperty("name").GetString()!.Contains("旅行者")).GetProperty("choice").GetInt32();
            Check(Accepted(IntentResult(npcIntent, "propose", "query_npc_shop", new { npc = travelChoice, mode = "browse" })),
                "15 unified intent-result accepts query_npc_shop proposal");
            Order(ConfirmIntent(npcIntent));
            Check(Property(tasks, "CurrentGoalId") == null, "15 unified query_npc_shop in reach completes immediately");

            Order("劳驾把礼盒拆一个看看");
            var containerIntent = ClaimIntent();
            Check(Accepted(IntentResult(containerIntent, "propose", "open_container",
                new { item = $"#{ItemID.Present}", quantity = 1 })),
                "15 unified intent-result accepts open_container proposal");
            Order(ConfirmIntent(containerIntent));
            for (int t = 0; t < 20 && Property(tasks, "CurrentGoalId") != null; t++) Step();
            Check(actor.inventory[0].stack == 1, "15 unified open_container executes via ContainerOrder after confirmation");
            Order("停止");
        }
    }
}
