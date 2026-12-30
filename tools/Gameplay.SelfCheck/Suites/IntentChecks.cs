using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace TerrariaPlayerAgent.GameplaySelfCheck;

internal sealed partial class GameplayFixture
{
    internal void RunIntent()
    {
        for (int x = 10; x <= 60; x++) ConstructionTile(x, 41, TileID.Grass);
        Tile bench = Terraria.Main.tile[(int)(actor.Center.X / 16) + 2, (int)(actor.Bottom.Y / 16) - 1];
        bench.TileType = TileID.WorkBenches;

        // Drive the normal goal entry and server phases on the native assembly fixture.
        const string equipmentOrder = "给你自己做一把木剑并换上";
        JsonElement Equipment() => Pipe("status").GetProperty("state").GetProperty("craftAndEquip");
        int Swords() => actor.inventory.Count(item => item.type == ItemID.WoodenSword);
        actor.dead = false;
        threat.active = false;
        Field(lease, "lastHeartbeat", Environment.TickCount64 - 15000);
        bench.HasTile = false;
        Vector2 workPosition = actor.position;
        int benchX = (int)(actor.Center.X / 16) + 12;
        Tile farBench = Terraria.Main.tile[benchX, 40];
        farBench.TileType = TileID.WorkBenches;
        farBench.HasTile = true;
        actor.inventory[1] = new Item(ItemID.Wood) { stack = 8 };
        Item oldSword = actor.inventory[0];
        actor.selectedItem = 0;
        int oldSwords = Swords();
        Check(Goal(equipmentOrder + "？", out _) is false && Property(tasks, "CurrentGoalId") == null,
            "a question does not authorize a combination task");
        Order(equipmentOrder);
        long equipmentRevision = (long)Property(demo, "StopRevision")!;
        Step();
        Step();
        Check(actor.controlRight && actor.inventory[1].stack == 8 &&
            Equipment().GetProperty("harvest").ValueKind == JsonValueKind.Null,
            "enough materials skip harvesting and approach a visible distant station");
        actor.position.X = benchX * 16 - 32; // Stand where the live route would be adjacent.
        Step();
        var recipeOutput = Equipment().GetProperty("craft").GetProperty("output");
        int producedSlot = recipeOutput.GetProperty("inventorySlot").GetInt32();
        var produced = actor.inventory[producedSlot];
        Check(Swords() == oldSwords + 1 && actor.inventory[1].stack == 1 &&
            ReferenceEquals(actor.HeldItem, oldSword) && (long)Property(demo, "StopRevision")! == equipmentRevision,
            "the authorized recipe commits once under the parent revision before equipment");
        var postCraftGoal = Property(tasks, "CurrentGoalId");
        threat.active = true;
        threat.velocity = Vector2.Zero;
        threat.position = actor.Center - threat.Size / 2;
        Step();
        Check(Activity().Contains("暂停") && Equals(postCraftGoal, Property(tasks, "CurrentGoalId")) &&
            actor.inventory[1].stack == 1 && Swords() == oldSwords + 1, "16E danger after recipe commit holds the existing equipment step");
        threat.active = false;
        Step(89);
        Check(Activity().Contains("暂停"), "16E equipment waits for the whole safety interval");
        (actor.inventory[producedSlot], actor.inventory[49]) = (actor.inventory[49], produced);
        Step();
        Step();
        Step();
        Check(Equipment().GetProperty("status").GetString() == "succeeded" && Swords() == oldSwords + 1 &&
            actor.selectedItem == 49 && ReferenceEquals(actor.HeldItem, produced) &&
            produced.prefix == recipeOutput.GetProperty("prefix").GetInt32() && owner.inventory[0].stack == 100,
            "success requires the exact newly made instance after it moves slots");

        actor.position = workPosition;
        farBench.HasTile = false;
        bench.HasTile = true;
        actor.inventory[1].stack = 3;
        for (int y = 36; y <= 40; y++)
        {
            Tile tree = Terraria.Main.tile[29, y];
            tree.HasTile = true;
            tree.TileType = TileID.Trees;
        }
        Order(equipmentOrder + "，用附近普通木材，不要动我的库存");
        string equipmentId = (string)Property(tasks, "CurrentGoalId")!;
        Step();
        Step();
        var child = tasks.GetType().GetField("woodCollection", all)!.GetValue(tasks)!;
        var childStart = JsonSerializer.SerializeToElement(Property(child, "Outcome"));
        Check(childStart.GetProperty("requested").GetInt32() == 4 && childStart.GetProperty("id").GetString() != equipmentId &&
            (int)Property(mining, "Ticks")! > 0, "child harvest requests exactly the registered recipe deficit");
        var childDrop = new Item(ItemID.Wood) { stack = 4, active = true };
        Terraria.Main.item[dropIndex] = childDrop;
        Call(tasks, "ObserveWoodDrop", childDrop, (Point)child.GetType().GetField("tree", all)!.GetValue(child)!);
        threat.position.X = actor.position.X + 30;
        threat.velocity = Vector2.Zero;
        threat.active = true;
        Step();
        Call(actor, "PickupItem", actor.whoAmI, dropIndex, childDrop);
        Terraria.Main.item[dropIndex] = new Item();
        Step();
        Check(Activity().Contains("采集暂停") && Equals(Property(tasks, "CurrentGoalId"), equipmentId) &&
            Swords() == oldSwords + 1 && actor.inventory[1].stack == 7,
            "danger pauses the child and parent even when the last drop enters inventory");
        threat.active = false;
        Step();
        Step(90);
        for (int i = 0; i < 4; i++) Step();
        JsonElement collected = Equipment().GetProperty("harvest");
        Check(Equipment().GetProperty("status").GetString() == "succeeded" && Swords() == oldSwords + 2 &&
            collected.GetProperty("acquired").GetInt32() == 4 && actor.HeldItem.type == ItemID.WoodenSword,
            "parent resumes, rechecks the actual balance, and completes once after harvest");

        const int materialsSlot = 48;
        actor.inventory[materialsSlot] = new Item(ItemID.Wood) { stack = 8 };
        bench.HasTile = false;
        farBench.HasTile = true;
        for (int x = benchX - 4; x <= benchX + 4; x++)
        {
            Tile ground = Terraria.Main.tile[x, 41];
            ground.HasTile = false;
        }
        Order(equipmentOrder);
        Step();
        Step();
        Check(Equipment().GetProperty("status").GetString() == "failed" && actor.inventory[materialsSlot].stack == 8 &&
            Equipment().GetProperty("reason").GetString()!.Contains("可达"), "unreachable station preserves materials");
        farBench.HasTile = false;
        bench.HasTile = true;
        var emptySlots = Enumerable.Range(0, 50).Where(slot => actor.inventory[slot].IsAir).ToArray();
        foreach (int slot in emptySlots) actor.inventory[slot] = new Item(ItemID.DirtBlock);
        Order(equipmentOrder);
        Step();
        Step();
        Check(Equipment().GetProperty("craft").GetProperty("code").GetString() == "inventory_full" &&
            Swords() == oldSwords + 2 && actor.inventory[materialsSlot].stack == 8, "failed craft preserves inventory and does not equip an old copy");
        foreach (int slot in emptySlots) actor.inventory[slot] = new Item();

        Order(equipmentOrder);
        Step();
        Step();
        int committedSlot = Equipment().GetProperty("craft").GetProperty("output").GetProperty("inventorySlot").GetInt32();
        var committed = actor.inventory[committedSlot];
        Order("跟随我");
        Step();
        Check(Activity().Contains("跟随") && Equipment().GetProperty("status").GetString() == "cancelled" &&
            ReferenceEquals(actor.inventory[committedSlot], committed) && !ReferenceEquals(actor.HeldItem, committed) &&
            actor.inventory[materialsSlot].stack == 1, "replacement after commit retains the new item and cancels equipment");

        actor.inventory[materialsSlot].stack = 8;
        Order(equipmentOrder);
        Step();
        Step();
        int lostInstanceSlot = Equipment().GetProperty("craft").GetProperty("output").GetProperty("inventorySlot").GetInt32();
        actor.inventory[lostInstanceSlot] = actor.inventory[lostInstanceSlot].Clone();
        int swordsAfterCommit = Swords();
        Step();
        Step();
        Check(Equipment().GetProperty("status").GetString() == "partial" && Swords() == swordsAfterCommit &&
            actor.inventory[materialsSlot].stack == 1 && actor.selectedItem != lostInstanceSlot,
            "unverifiable item identity reports partial completion without crafting again");

        Order(equipmentOrder);
        Step();
        threat.active = true;
        Step();
        Order("停止");
        threat.active = false;
        Step(100);
        Check(Property(tasks, "CurrentGoalId") == null && Equipment().GetProperty("status").GetString() == "cancelled" &&
            !actor.controlUseItem && actor.inventory[materialsSlot].stack == 1, "stop cancels both the paused child and its parent");

        Order(equipmentOrder);
        Step();
        actor.dead = true;
        actor.respawnTimer = 200;
        Step();
        Check(Property(tasks, "CurrentGoalId") == null && Equipment().GetProperty("status").GetString() == "cancelled" &&
            Equipment().GetProperty("reason").GetString()!.Contains("死亡"), "death retires the entire combination task");

        actor.dead = false;
        actor.itemAnimation = actor.itemTime = 0;
        owner.chest = -1;
        for (int x = 20; x <= 70; x++)
        {
            var ground = Terraria.Main.tile[x, 72];
            ground.TileType = TileID.Grass;
            ground.HasTile = true;
        }
        Chest PlaceChest(int x, int index, int style = 0)
        {
            for (int dx = 0; dx < 2; dx++)
            for (int dy = 0; dy < 2; dy++)
            {
                var tile = Terraria.Main.tile[x + dx, 70 + dy];
                tile.HasTile = true;
                tile.TileType = TileID.Containers;
                tile.TileFrameX = (short)(style * 36 + dx * 18);
                tile.TileFrameY = (short)(dy * 18);
            }
            var chest = new Chest { x = x, y = 70, name = index == 0 ? "fixture supplies" : "" };
            Array.Fill(chest.item, new Item());
            return Terraria.Main.chest[index] = chest;
        }
        var supplies = PlaceChest(44, 0);
        var locked = PlaceChest(49, 1, style: 2);
        supplies.item[0] = new Item(ItemID.Wood) { stack = 5 };
        supplies.item[1] = new Item(ItemID.Wood) { stack = 6 };
        supplies.item[2] = new Item(ItemID.Wood) { stack = 7, favorited = true };
        supplies.item[3] = new Item(ItemID.WoodenSword) { prefix = PrefixID.Legendary };
        for (int slot = 0; slot < 50; slot++) actor.inventory[slot] = new Item();
        actor.inventory[0] = new Item(ItemID.Wood) { stack = 9996 };
        actor.inventory[1] = new Item(ItemID.Wood) { stack = 2, favorited = true };
        actor.position = new Vector2(33 * 16, 72 * 16 - actor.height);
        Vector2 distant = actor.position;
        string View(int type) => $"chest view 44 70 {type}";
        string Take(int type, int count, int id) => $"chest take 44 70 {type} {count} {id}";
        string Put(int type, int count, int id) => $"chest put 44 70 {type} {count} {id}";
        Check(Goal(View(ItemID.Wood), out _) is false &&
            Goal("chest list", out var found) is true && found.Contains("(44, 70)") && found.Contains("(49, 70)") && !found.Contains("可取"),
            "chest discovery reports distinct targets without exposing contents");
        Order(View(ItemID.Wood));
        Step();
        Check(Activity().Contains("正在前往宝箱") && actor.controlRight, "chest order advances native route before reading distant contents");
        actor.position.X = 42 * 16;
        Step();
        Check(((string)Call(tasks, "DescribeActivity")!).Contains("可取 11"), "authorized inquiry excludes protected stacks from available count");
        Order("chest view 49 70");
        Step();
        Check(Chest.IsLocked(locked.x, locked.y) && ((string)Call(tasks, "DescribeActivity")!).Contains("宝箱已锁定"),
            "native locked chest access is refused");

        Order(Take(ItemID.Wood, 8, 1));
        object? chestGoalId = Property(tasks, "CurrentGoalId");
        Check(TaskState().GetProperty("worldWork").GetProperty("status").GetString() == "accepted" &&
            supplies.item[0].stack > 0, "accepted chest work does not claim a completed transfer");
        Pipe("host-heartbeat");
        Order("让模型向右走三秒");
        var chestPending = Poll();
        Check(Equals(Property(tasks, "CurrentGoalId"), chestGoalId) && Accepted(Pipe("/tpa stop", chestPending)) &&
            Accepted(Pipe("goal-ack", chestPending, "rejected")), "failed model startup leaves the active chest order intact");
        Step();
        Check(actor.inventory[0].stack == 9999 && actor.inventory[2].stack == 5 &&
            supplies.item[0].IsAir && supplies.item[1].stack == 3 && supplies.item[2].stack == 7 && actor.inventory[1].stack == 2,
            "take merges and splits multiple slots without touching favorites");
        Check(Goal(Take(ItemID.Wood, 8, 1), out var receipt) is true && receipt.Contains("已取出 8") &&
            Goal(Take(ItemID.Wood, 1, 1), out _) is false && supplies.item[1].stack == 3,
            "duplicate requests replay the receipt and conflicting reuse cannot transfer");
        var chestResult = TaskState().GetProperty("lastWorldWork");
        Check(chestResult.GetProperty("reasonCode").GetString() == "transfer_confirmed" &&
            chestResult.GetProperty("committed").GetBoolean() &&
            chestResult.GetProperty("evidence").GetProperty("transferred").GetInt32() == 8,
            "shared terminal result records actual receipt and transfer amount");
        Order(Take(ItemID.WoodenSword, 1, 2));
        Step();
        Order(Put(ItemID.WoodenSword, 1, 3));
        Step();
        Check(supplies.item[0].prefix == PrefixID.Legendary && actor.inventory.Take(50).All(i => i.type != ItemID.WoodenSword),
            "take and deposit round-trip an item prefix");
        Order(Put(ItemID.Wood, 4, 4));
        Step();
        Check(supplies.item[1].stack == 7 && actor.inventory[0].stack == 9995 && owner.inventory[0].stack == 100,
            "deposit consistently debits only the AI inventory");

        for (int slot = 4; slot < supplies.item.Length; slot++) supplies.item[slot] = new Item(ItemID.StoneBlock);
        supplies.item[3] = new Item(ItemID.Wood) { stack = 9998 };
        supplies.item[1].stack = 9999;
        Order(Put(ItemID.Wood, 2, 5));
        Step();
        Check(supplies.item[3].stack == 9998 && actor.inventory[0].stack == 9995 &&
            Goal(Put(ItemID.Wood, 2, 5), out receipt) is true && receipt.Contains("容量不足"),
            "capacity failure cannot publish a partially merged deposit");

        Order(Take(ItemID.Wood, 1, 6));
        owner.chest = 0;
        Step();
        owner.chest = -1;
        Check(supplies.item[1].stack == 9999 && Goal(Take(ItemID.Wood, 1, 6), out receipt) is true && receipt.Contains("真人"),
            "native open-chest ownership blocks even a previously accepted order");

        actor.position = distant;
        Order(Take(ItemID.Wood, 1, 7));
        Step();
        Order("停止");
        actor.position.X = 42 * 16;
        Step();
        Check(supplies.item[1].stack == 9999 && Goal(Take(ItemID.Wood, 1, 7), out receipt) is true && receipt.Contains("取消"),
            "revoked chest authorization never commits after movement");
        Order(Take(ItemID.Wood, 1, 8));
        var replacement = PlaceChest(44, 0);
        replacement.item[0] = new Item(ItemID.Wood) { stack = 12 };
        Step();
        Check(replacement.item[0].stack == 12 && Goal(Take(ItemID.Wood, 1, 8), out receipt) is true && receipt.Contains("移除或改变"),
            "target replacement at the same coordinates cannot inherit the order");

        var from = new[] { new Item(ItemID.Wood) { stack = 3 } };
        var to = new[] { new Item(ItemID.Wood) { stack = 2 } };
        var transfer = asm.GetType("TerrariaPlayerAgent.Common.WorldChest")!.GetMethod("Transfer", all)!;
        var refused = transfer.Invoke(null, [from, 1, to, 1, ItemID.Wood, 1, (Func<bool>)(() => false)]);
        Check(refused is string && from[0].stack == 3 && to[0].stack == 2,
            "authorization revoked at final commit leaves both staged inventories unchanged");

        replacement.name = "补给箱";
        replacement.item[0].stack = 11;
        locked.name = "补给箱";
        Field(builtIn, "core", null);
        Check(Goal("附近有哪些宝箱？", out var list) is true && list.Contains("第1个") &&
            Goal("从补给箱取八个木材", out var ambiguous) is false && ambiguous.Contains("多个"),
            "natural chest discovery numbers targets and same-name transfer is refused");
        Check(Goal("从第一个宝箱取八个木材？", out _) is false && replacement.item[0].stack == 11,
            "a natural transfer question does not authorize moving items");
        Field(fixtureCore, "<HostSession>k__BackingField", host);
        Field(builtIn, "core", fixtureCore);

        JsonElement ClaimIntent() => Pipe("intent-poll").GetProperty("intent");
        JsonElement IntentResult(JsonElement intent, string outcome, string skill = "", object? parameters = null, string reason = "") =>
            Pipe("intent-result", extra: new()
            {
                ["goalId"] = intent.GetProperty("id"), ["round"] = intent.GetProperty("round"),
                ["outcome"] = outcome, ["skill"] = skill, ["arguments"] = parameters, ["reason"] = reason
            });
        string ConfirmIntent(JsonElement intent) => "确认 " + intent.GetProperty("id").GetString()![..8];

        Check(Goal("跟我走", out _) is true && !Accepted(Pipe("intent-poll")) &&
            Goal("可以把木材给我吗？", out _) is false && !Accepted(Pipe("intent-poll")) &&
            Goal("别把木材给我", out _) is false && !Accepted(Pipe("intent-poll")) &&
            Goal("拾取 #999999", out _) is false && !Accepted(Pipe("intent-poll")),
            "fixed commands, questions and negations stay off the interpreter");
        Order("帮我拿一下箱子里的木材");
        var firstIntent = ClaimIntent();
        Check(Poll().ValueKind == JsonValueKind.Null && !Accepted(Pipe("/tpa right 1")) &&
            Accepted(IntentResult(firstIntent, "clarify", reason: "chest")) && replacement.item[0].stack == 11,
            "interpreter does not grant the model a writable goal or a transfer");
        Order("左边那个，拿一个");
        var clarifiedIntent = ClaimIntent();
        int chestChoice = clarifiedIntent.GetProperty("facts").GetProperty("chests").EnumerateArray()
            .Single(entry => entry.GetProperty("X").GetInt32() == 44).GetProperty("Choice").GetInt32();
        var proposedTake = new { chest = chestChoice, item = "木头", quantity = 1 };
        Check(clarifiedIntent.GetProperty("round").GetInt32() == 1 &&
            !Accepted(IntentResult(firstIntent, "propose", "take_chest", proposedTake)) &&
            Accepted(IntentResult(clarifiedIntent, "propose", "take_chest", proposedTake)) &&
            replacement.item[0].stack == 11 && Goal("确认", out _) is false,
            "clarification preserves goal identity and an exact confirmation token is required");
        Order(ConfirmIntent(clarifiedIntent));
        Check(replacement.item[0].stack == 11 && Goal(ConfirmIntent(clarifiedIntent), out _) is false,
            "confirmation accepts once and awaits actual execution");
        var inventoryBeforeIntent = actor.inventory.Select(item => item.Clone()).ToArray();
        int priorWood = actor.inventory.Where(item => item.type == ItemID.Wood).Sum(item => item.stack);
        Step();
        Check(replacement.item[0].stack == 10 &&
            actor.inventory.Where(item => item.type == ItemID.Wood).Sum(item => item.stack) == priorWood + 1,
            "confirmed proposal commits through the chest executor");
        replacement.item[0].stack++;
        Array.Copy(inventoryBeforeIntent, actor.inventory, actor.inventory.Length);

        Order("劳驾帮我处理一下物资");
        var explorationIntent = ClaimIntent();
        var exploreArgs = new { purpose = "ore", item = "铁矿石", radius = 24, seconds = 60 };
        Check(Accepted(IntentResult(explorationIntent, "propose", "explore", exploreArgs)) &&
            Property(tasks, "CurrentGoalId") == null, "model exploration cannot acquire foreground before consent");
        Order(ConfirmIntent(explorationIntent));
        Step();
        Check(Activity().Contains("寻找铁矿石"), "confirmed model survey starts local read-only exploration");
        Order("停止");
        Check(!Accepted(IntentResult(explorationIntent, "propose", "explore", exploreArgs)) &&
            Property(tasks, "CurrentGoalId") == null, "late model answer cannot restore an exploration order");
        Order("劳驾帮我处理一下物资");
        var suppliesIntent = ClaimIntent();
        Check(suppliesIntent.GetProperty("facts").GetProperty("growth").GetProperty("stage").GetString()!.Length > 0,
            "model receives current growth context before a scoped preparation proposal");
        var suppliesArgs = new { item = "木剑", quantity = 1, second_item = "木弓", second_quantity = 1,
            source_chest = chestChoice, wood_budget = 0, destination = "keep" };
        Check(Accepted(IntentResult(suppliesIntent, "propose", "prepare_supplies", suppliesArgs)) &&
            Property(tasks, "CurrentGoalId") == null && replacement.item[0].stack == 11,
            "model preparation proposal cannot take materials before consent");
        Order(ConfirmIntent(suppliesIntent));
        Check(Property(tasks, "CurrentGoalId") != null && Activity().Contains("额度"),
            "one model confirmation starts the same preparation plan");
        Order("停止");
        Check(!Accepted(IntentResult(suppliesIntent, "propose", "prepare_supplies", suppliesArgs)) &&
            Property(tasks, "CurrentGoalId") == null, "late model preparation cannot resume a cancelled plan");

        Item priorPick = actor.inventory[4];
        actor.inventory[4] = new Item(ItemID.CopperPickaxe);
        Field(tasks, "lastConstruction", new { id = "prior-build" });
        Order("劳驾帮我处理一下这里的工程");
        var shaftIntent = ClaimIntent();
        Check(Accepted(IntentResult(shaftIntent, "propose", "engineering_build",
            new { kind = "shaft", depth = 5, width = 3 })) &&
            TaskState().GetProperty("construction").GetProperty("id").GetString() == "prior-build",
            "a proposal alone keeps the previous construction receipt");
        Check(Goal(ConfirmIntent(shaftIntent), out _) is true && Property(tasks, "CurrentGoalId") != null &&
            TaskState().GetProperty("construction").ValueKind == JsonValueKind.Null,
            "confirmed engineering cannot display a previous construction result");
        Order("停止");
        actor.inventory[4] = priorPick;

        foreach (string skill in new[] { "sort_warehouse", "craft_armor_set" })
        {
            Order("劳驾帮我处理一下物资");
            var proposal = ClaimIntent();
            object args = skill == "sort_warehouse"
                ? new { chest = chestChoice, category = "全部" }
                : new { source_chest = chestChoice, family = "木" };
            Check(Accepted(IntentResult(proposal, "propose", skill, args)) && !Accepted(Pipe("intent-poll")),
                skill + " prepares the selected source");
            replacement.name = "私人箱";
            Check(Goal(ConfirmIntent(proposal), out string renamedReply) is false && renamedReply.Contains("变化") &&
                Property(tasks, "CurrentGoalId") == null && replacement.item[0].stack == 11,
                skill + " rejects a renamed chest before starting work");
            replacement.name = "补给箱";
        }

        Order("劳驾把刚框好的地方铺成木板");
        var unmarked = ClaimIntent();
        Check(Accepted(IntentResult(unmarked, "propose", "fill_selection", new { item = $"#{ItemID.Wood}" })) &&
            Goal(ConfirmIntent(unmarked), out _) is false && Property(tasks, "CurrentGoalId") == null,
            "the model cannot authorize construction without a player's selection");
        Order("劳驾做点装备");
        var invalidCraft = ClaimIntent();
        Check(Accepted(IntentResult(invalidCraft, "propose", "craft_item",
            new { item = $"#{ItemID.WoodenSword}", quantity = -1 })) &&
            Goal(ConfirmIntent(invalidCraft), out _) is false && actor.inventory[0].stack == inventoryBeforeIntent[0].stack,
            "an invalid craft parameter cannot produce a confirmable order or spend materials");

        foreach (string replacementCommand in new[] { "原地等候", "停止" })
        {
            Order("劳驾把木头拿来");
            var staleIntent = ClaimIntent();
            Order(replacementCommand);
            Check(!Accepted(IntentResult(staleIntent, "propose", "take_chest", proposedTake)),
                "replacement or stop invalidates a delayed interpretation");
        }
        Order("劳驾把木头拿来");
        var deadIntent = ClaimIntent();
        actor.dead = true;
        Check(!Accepted(IntentResult(deadIntent, "propose", "take_chest", proposedTake)), "death invalidates interpretation before dispatch");
        Step();
        actor.dead = false;
        Order("劳驾把木头拿来");
        var timedIntent = ClaimIntent();
        var pendingIntent = tasks.GetType().GetField("pendingModel", all)!.GetValue(tasks)!;
        var intentScope = Property(pendingIntent, "goal")!;
        intentScope.GetType().GetProperty("Deadline", all)!.SetValue(intentScope, Environment.TickCount64 - 1);
        Check(!Accepted(IntentResult(timedIntent, "propose", "take_chest", proposedTake)), "expired interpretation cannot publish a proposal");
        Order("停止");
        var selectionType14P = asm.GetType("TerrariaPlayerAgent.Common.IntentSelection")!;
        var emptySelection14P = Activator.CreateInstance(selectionType14P)!;
        string Speak14P(string message, string token = "") =>
            (string)Call(tasks, "RouteCompanionMessage", 0, message, actor, emptySelection14P, token)!;
        Order("自主协助模式");
        Speak14P("自主授权");
        Speak14P("劳驾把木头拿来");
        var intervening = ClaimIntent();
        Check(Speak14P("你在等什么").Contains("指定"), "model interpretation temporarily preserves the grant question");
        Speak14P("撤销自主授权");
        Order("自主协助模式");
        Check(Accepted(IntentResult(intervening, "no_action")) && Speak14P("你在等什么").Contains("没有") &&
            Speak14P("补充 补箭").Contains("失效"), "a late model reply cannot restore a revoked grant question");
        Order("跟随我");
        Check(Speak14P("你怎么还没弄好？").Contains("跟随") && Speak14P("你先忙你的").Contains("跟随") &&
            !Accepted(Pipe("intent-poll")), "progress and reassurance stay local with the model online");
        Speak14P("自主授权");
        Speak14P("劳驾把木头拿来");
        var dismissed = ClaimIntent();
        Check(Speak14P("算了").Contains("取消本次询问") && Activity().Contains("跟随") &&
            !Accepted(IntentResult(dismissed, "no_action")) && Speak14P("你在等什么").Contains("没有"),
            "dismissal during interpretation cancels the suspended question without stopping manual follow");
        Speak14P("自主授权");
        Speak14P("劳驾把木头拿来");
        var superseded = ClaimIntent();
        Check(Speak14P("跟随？").Contains("仍保留") && Speak14P("你在等什么").Contains("指定") &&
            Speak14P("跟随").Contains("已授权") && Activity().Contains("跟随") &&
            !Accepted(IntentResult(superseded, "propose", "take_chest", proposedTake)) &&
            Speak14P("你在等什么").Contains("没有"),
            "answering the displayed question supersedes an in-flight interpretation without a stale offer");
        Order("停止");
        Field(builtIn, "core", null);
        Check(Goal("劳驾把木头拿来", out _) is false && Goal("等候", out _) is true &&
            Goal("向右走三秒", out _) is true && Poll().ValueKind == JsonValueKind.Null,
            "model offline keeps fixed local commands usable");
        Order("停止");
        Pipe("host-disconnect");
        string OfferToken14P()
        {
            var pending = tasks.GetType().GetField("pendingModel", all)!.GetValue(tasks)!;
            return (string)Property(Property(pending, "goal")!, "id")!;
        }
        var address14P = asm.GetType("TerrariaPlayerAgent.Common.CompanionInput")!.GetMethod("TryAddress", all)!;
        bool Address14P(string input, bool enabled, out string text)
        {
            object?[] args = [input, enabled, "Agent Demo", null];
            bool accepted = (bool)address14P.Invoke(null, args)!;
            text = (string)args[3]!;
            return accepted;
        }
        Check(!Address14P("跟我来", false, out _) && !Address14P("@同伴 跟我来", true, out _) &&
            !Address14P("/tpamp stop", true, out _) &&
            Address14P("@队友：跟我来", false, out var addressed) && addressed == "跟我来" &&
            Address14P("@Agent Demo 等候", false, out addressed) && addressed == "等候",
            "private routing accepts only mode or exact companion mentions, with commands and other addresses untouched");
        Check(Speak14P("跟我来。").Length > 0 && Activity().Contains("跟随") &&
            Speak14P("你还剩多少血？").Contains("生命") && !Accepted(Pipe("host-poll")) &&
            Speak14P("你能把木材给我吗？").Contains("未连接模型") && Activity().Contains("跟随"),
            "automatic offline entry executes follow, reads health and sends questions to read-only chat");
        Item previousTool14P = actor.inventory[4];
        actor.inventory[4] = new Item(ItemID.CopperAxe);
        Check(Speak14P("不要帮我弄十块木头").Contains("未连接模型") &&
            Speak14P("你去帮我弄点木头？").Contains("未连接模型") &&
            Speak14P("你在等什么").Contains("没有") && Activity().Contains("跟随"),
            "negation and a wood question neither start a job nor arm a quantity prompt");
        Speak14P("向右走三秒");
        Check(Speak14P("怎么还没弄好？").Contains("正在移动"), "timed movement is not reported as idle");
        Order("停止");
        Check(Speak14P("帮我砍二十个木材。").Contains("开始收集 20") && Property(tasks, "CurrentGoalId") != null,
            "a bounded spoken wood order starts the native collection without a model or confirmation");
        Speak14P("算了，先别挖了。");
        Check(Speak14P("继续采集").Contains("开始收集 20"), "offline harvest continuation uses the last authorized remainder");
        Order("停止");
        actor.inventory[4] = previousTool14P;
        Item previousDrop14P = Terraria.Main.item[173];
        Terraria.Main.item[173] = new Item(ItemID.Wood) { active = true, stack = 4, position = actor.Center - new Vector2(56, 16) };
        Check(Speak14P("帮我捡一下左边那堆木头。").Contains("开始拾取"),
            "an unambiguous spoken pickup reaches the existing drop executor without confirmation");
        Order("停止");
        Terraria.Main.item[173] = previousDrop14P;
        Vector2 beforeChestChoice14P = actor.position;
        actor.position.X = 46 * 16;
        string prompt = Speak14P("帮我拿点木材");
        string pendingChoice = OfferToken14P();
        foreach (string query in new[] { "找找附近的宝箱", "附近有哪些箱子？", "附近有什么箱子", "看看附近的宝箱" })
            Check(Speak14P(query).Contains("补给箱") && OfferToken14P() == pendingChoice,
                "nearby chest aliases read locally without consuming the pending choice: " + query);
        Check(prompt.Contains("数量") && prompt.Contains("宝箱") && Speak14P("刚才问什么？") == prompt &&
            Speak14P("进度怎么样？").Contains("等你补充") && OfferToken14P() == pendingChoice,
            "one prompt requests missing quantity and chest, and follow-ups preserve the same order");
        Check(Speak14P("左边那个，拿三个").Contains("×3") && replacement.item[0].stack == 11,
            "one answer supplies target and quantity before transfer");
        actor.position = beforeChestChoice14P;
        Step();
        Check(replacement.item[0].stack == 8 && Speak14P("上次结果").Contains("3"),
            "combined reply takes exactly three and exposes the real result");
        actor.position.X = 46 * 16;
        Speak14P("把一个木材存入宝箱");
        Check(Speak14P("改成三个吧，往左边那个存").Contains("×3"), "a correction keeps deposit direction");
        actor.position = beforeChestChoice14P;
        Step();
        Check(replacement.item[0].stack == 11, "corrected deposit restores three items");
        actor.position.X = 46 * 16;
        Speak14P("帮我拿点木材");
        Check(Speak14P("两个").Contains("哪个") && Speak14P("第一个").Contains("×2"),
            "quantity first retains it through the second answer");
        Order("停止");
        Speak14P("帮我拿点木材");
        Check(Speak14P("左边那个").Contains("多少") && Speak14P("还是拿三个吧").Contains("×3"),
            "target first only asks for the remaining quantity");
        Order("停止");
        Speak14P("帮我拿一个木材");
        Check(Speak14P("左边那个，拿三个？").Contains("仍保留") && Property(tasks, "CurrentGoalId") == null &&
            Speak14P("左边那个，存三个").Contains("方向") && Property(tasks, "CurrentGoalId") == null,
            "a question or opposite direction never authorizes the pending transfer");
        Check(!Speak14P("左边那个").Contains("前往") && Property(tasks, "CurrentGoalId") == null,
            "a contradictory edit cannot leave the old quantity armed");
        Speak14P("帮我拿一个木材");
        Check(Speak14P("左边那个，拿三个").Contains("×3"), "a new quantity overrides the original one");
        Order("停止");
        Speak14P("帮我拿点木材");
        replacement.name = "改名箱";
        Check(Speak14P("第一个，拿两个").Contains("变化") && Property(tasks, "CurrentGoalId") == null,
            "renamed candidate cannot consume an ordinal reply");
        replacement.name = "补给箱";
        Speak14P("帮我拿点木材");
        Speak14P("麻烦你先跟我一起走吧");
        Check(Activity().Contains("跟随") && !Speak14P("左边那个，拿三个").Contains("前往") &&
            replacement.item[0].stack == 11, "replaced local question cannot be revived");
        Order("停止");
        Check(Speak14P("帮我整理一下这个宝箱").Contains("你指哪个") &&
            Speak14P("左边那个箱子").Contains("已接收整理") &&
            Property(tasks, "CurrentGoalId") != null && replacement.item[0].stack == 11,
            "single chest sorting needs only the target answer");
        Order("停止");
        Check(Speak14P("整理仓库").Contains("锁定") && Property(tasks, "CurrentGoalId") == null,
            "blocked warehouse reports its locked chest before asking for consent");
        Check(Speak14P("帮我拿一个木材").Contains("宝箱") &&
            Speak14P("左边那个箱子。").Contains("前往") && replacement.item[0].stack == 11,
            "a local chest answer binds the choice and accepts once without a confirmation code");
        actor.position = beforeChestChoice14P;
        Step();
        Check(replacement.item[0].stack == 10, "spoken chest clarification uses the normal native transfer");
        actor.position.X = 46 * 16;
        Check(Speak14P("把一个木材存入宝箱").Contains("你指哪个") &&
            Speak14P("左边那个箱子").Contains("前往"), "ambiguous deposit only needs the target");
        actor.position = beforeChestChoice14P;
        Step();
        Check(replacement.item[0].stack == 11, "the selected deposit returns wood instead of taking more");
        Array.Copy(inventoryBeforeIntent, actor.inventory, actor.inventory.Length);
        Terraria.Main.chest[1] = null!;
        Check(Speak14P("从补给箱拿点木材").Contains("取多少") && Speak14P("改成两个").Contains("×2"),
            "one named chest only needs a quantity");
        Order("停止");
        Check(Speak14P("整理宝箱 补给箱").Contains("已接收整理") &&
            Property(tasks, "CurrentGoalId") != null, "an explicitly named single chest starts directly");
        for (int i = 0; i < 30 && Property(tasks, "CurrentGoalId") != null; i++) Step(30);
        Check(Property(tasks, "CurrentGoalId") == null && replacement.name == "补给箱" &&
            replacement.item[0].stack == 11, "single chest sort preserves stock and custom name");
        Check(Speak14P("整理仓库").Contains("确认"), "whole warehouse still requires consent");
        string sortToken = OfferToken14P();
        Check(Speak14P("你有哪些装备？").Contains("功能装备") &&
            Speak14P("看看你的背包") == Speak14P("查看背包") && OfferToken14P() == sortToken,
            "spoken read-only queries preserve warehouse confirmation");
        Speak14P("算了", sortToken);
        Check(Speak14P("确认", sortToken).Contains("失效"), "cancelled warehouse sort cannot run");
        Check(Speak14P("整理仓库 扩容").Contains("补给箱"), "warehouse expansion names the selected chest");
        string expandToken = OfferToken14P();
        replacement.name = "私人箱";
        Check(Speak14P("确认", expandToken).Contains("变化") && Property(tasks, "CurrentGoalId") == null,
            "changing a chest after the offer cannot start expansion");
        replacement.name = "补给箱";
        Check(!Speak14P("从补给箱取一个木材？").Contains("前往") && Property(tasks, "CurrentGoalId") == null,
            "a chest question cannot start a transfer");
        Check(Speak14P("从补给箱取一个木材").Contains("前往") && replacement.item[0].stack == 11,
            "an exact named transfer starts without confirmation");
        Step();
        Check(replacement.item[0].stack == 10 && Speak14P("从补给箱取一个木材").Contains("完成") &&
            Property(tasks, "CurrentGoalId") == null, "a repeated transfer returns its receipt");
        string originalReceipt = Speak14P("从补给箱取一个木材");
        locked.name = "备用箱";
        Terraria.Main.chest[1] = locked;
        Check(Speak14P("帮我拿两个木材").Contains("哪个") && Speak14P("补给箱").Contains("前往"),
            "second withdrawal is selected via clarification");
        Step();
        Check(replacement.item[0].stack == 8 && Speak14P("从补给箱取一个木材") == originalReceipt &&
            Property(tasks, "CurrentGoalId") == null, "clarified transfer cannot overwrite a different order's receipt");
        Terraria.Main.chest[1] = null!;
        Check(Speak14P("把两个木材存入补给箱").Contains("前往"), "return clarified items");
        Step();
        Check(Speak14P("把一个木材存入补给箱").Contains("前往"), "explicit deposit needs no proposal");
        Step();
        Check(replacement.item[0].stack == 11, "direct deposit returns the actual item");
        Check(Speak14P("帮我拿一个木材").Contains("前往"), "a single visible chest needs no selection");
        Speak14P("算了");
        Step();
        Check(replacement.item[0].stack == 11, "cancelling before arrival preserves stock");
        Check(Speak14P("再拿一个木材").Contains("前往"), "explicit repeat starts a fresh order");
        Step();
        Check(replacement.item[0].stack == 10 && Speak14P("再拿一个木材").Contains("前往"),
            "a completed repeat does not block the next explicit repeat");
        Speak14P("算了");
        Check(Speak14P("再把一个木材存入补给箱").Contains("前往"), "return the repeated withdrawal");
        Step();
        Check(replacement.item[0].stack == 11, "repeated transfer balances actual stock");
        actor.inventory[4] = new Item(ItemID.CopperAxe);
        Order("跟随我");
        Check(Speak14P("你去帮我弄点木头").Contains("砍树收集多少") && Activity().Contains("跟随") &&
            Speak14P("十块？").Contains("仍保留") && Speak14P("你先忙你的").Contains("等你补充") &&
            Speak14P("201块").Contains("1–200") && Speak14P("改成十块吧").Contains("开始收集 10") &&
            Property(tasks, "CurrentGoalId") != null && replacement.item[0].stack == 11,
            "wood clarification keeps follow through a question and corrects an excessive count without chest access");
        var woodId = Property(tasks, "CurrentGoalId");
        Check(Speak14P("补充 十块").Contains("失效") && Speak14P("你怎么还没弄好").Contains("采集") &&
            Equals(woodId, Property(tasks, "CurrentGoalId")), "a repeated answer and progress do not restart harvesting");
        Check(Speak14P("帮我砍点木材").Contains("多少") && Speak14P("算了").Contains("取消本次询问") &&
            Equals(woodId, Property(tasks, "CurrentGoalId")), "cancelling a quantity prompt preserves existing work");
        Check(Speak14P("收集木头").Contains("多少") && Speak14P("算了，回来吧").Contains("回到你身边") &&
            Speak14P("补充 十个").Contains("失效") && Property(tasks, "CurrentGoalId") == null,
            "return replaces harvesting and invalidates its pending answer");
        Order("停止");
        Check(Speak14P("你去帮我弄十块木头吧").Contains("开始收集 10") &&
            Speak14P("你在等什么").Contains("没有"), "complete spoken wood order starts directly");
        Order("停止");
        Speak14P("帮我砍十个木材");
        object? running = Property(tasks, "CurrentGoalId");
        Check(running != null && Speak14P("整理仓库").Contains("提议"), "local work coexists with a pending offer");
        string pendingSort = OfferToken14P();
        Check(Speak14P("你先忙你的吧").Contains("等你确认") && Speak14P("怎么还没做好？").Contains("采集") &&
            OfferToken14P() == pendingSort && Equals(running, Property(tasks, "CurrentGoalId")),
            "casual follow-ups neither approve nor replace a pending warehouse offer");
        foreach (string query in new[] { "施工进度", "施工位置", "制作进度", "仓库进度", "共享授权", "附近掉落物" })
        {
            string answer = Speak14P(query);
            Check(!answer.Contains("模型") && Goal(query, out string fixedReply) is true && fixedReply == answer &&
                OfferToken14P() == pendingSort && Equals(running, Property(tasks, "CurrentGoalId")),
                "both inspection routes agree and keep pending and foreground: " + query);
        }
        const string missingRecipe = "查询不存在的物品配方";
        Check(Goal(missingRecipe, out string lookupError) is false && lookupError.Contains("无法识别") &&
            Speak14P(missingRecipe) == lookupError && OfferToken14P() == pendingSort &&
            Equals(running, Property(tasks, "CurrentGoalId")), "a failed recipe read cannot replace the pending offer");
        string nearView = Speak14P("看看补给箱里有什么");
        Check(nearView.Contains("×11") && Equals(running, Property(tasks, "CurrentGoalId")),
            "in-reach inventory is read without starting an order");
        Vector2 inspectPosition = actor.position;
        actor.position.X = 33 * 16;
        Check(Speak14P("看看补给箱里有什么").Contains("保留") && Equals(running, Property(tasks, "CurrentGoalId")),
            "a remote read does not start travel during another task");
        actor.position = inspectPosition;
        Check(Speak14P("仓库查询 木材").Contains("保留") && Equals(running, Property(tasks, "CurrentGoalId")) &&
            OfferToken14P() == pendingSort, "warehouse inspection cannot take over local work");
        Check(Goal("从补给箱取一个木材？", out _) is false && OfferToken14P() == pendingSort,
            "rejected fixed question cannot dismiss a pending offer");
        Check(Speak14P("取消提议", sortToken).Contains("未匹配") && OfferToken14P() == pendingSort &&
            Speak14P("不确认", pendingSort).Contains("已取消提议") && Speak14P("确认", pendingSort).Contains("失效") &&
            Equals(running, Property(tasks, "CurrentGoalId")), "declining an offer cancels only that offer");
        Check(Speak14P("取消提议", pendingSort).Contains("未匹配") && Equals(running, Property(tasks, "CurrentGoalId")),
            "late refusal never falls through to stop");
        Speak14P("整理仓库");
        Check(Speak14P("取消任务").Contains("取消") && Property(tasks, "CurrentGoalId") == null, "explicit stop still cancels all");
        actor.inventory[4] = previousTool14P;
        Check(Speak14P("站远一点，再用木弓射击傀儡").Contains("傀儡") &&
            Property(tasks, "CurrentGoalId") == null, "ranged combat with distance clause uses the local target check");
        Check(Speak14P("攻击蓝史莱姆一次").Contains("敌怪") && Speak14P("查询魔法存储中的铁锭").Contains("未启用"),
            "offline combat and storage explain missing targets and dependencies");
        Check(Speak14P("从魔法存储取出二十个铁锭").Contains("未启用") &&
            Speak14P("把背包里的材料存入魔法存储").Contains("未启用"), "storage transfers explain missing dependency");
        Check(Speak14P("捕捉兔子").Contains("找不到") && Speak14P("停止施工").Contains("未停止"),
            "missing critter and idle construction use local domain feedback");
        Check(Speak14P("挖1块铁矿石，允许开路5块").Contains("允许开路") &&
            Speak14P("挖1块铁矿石，区域 1 1 2 2").Contains("范围"),
            "explicit mining clauses retain the existing opening and region limits");
        Check(Speak14P("在标记处放置木材").Contains("魔杖") && Speak14P("打开标记处的门").Contains("魔杖") &&
            Speak14P("在选区里放置工作台").Contains("魔杖"), "missing wand is explained before creating an offer");
        Check(Speak14P("打开开关").Contains("魔杖") &&
            Speak14P("自主制作一把木剑并装备，允许在标记处放置工作台").Contains("魔杖"),
            "mechanisms and bench placement request missing marks rather than opening an item");
        Check(Speak14P("帮我在这个湖边钓999条鱼").Contains("数量"),
            "invalid fishing quantity returns the domain limit");
        Check(Speak14P("最多砍十个木材，然后做一把木剑").Contains("最多补采"), "bounded wood plan starts offline");
        Order("停止");
        Check(Speak14P(equipmentOrder).Contains("并换上"), "explicit craft-and-equip starts offline");
        Order("停止");
        Vector2 originalOwner = owner.position;
        owner.position = actor.position - new Vector2(300, 0);
        Check(Speak14P("给我两个木材").Contains("身边"), "offline delivery explains distance without a model");
        owner.position = originalOwner;
        Check(Speak14P("帮我整理一下仓库。").Contains("回复「确认」") && Property(tasks, "CurrentGoalId") == null,
            "automatic warehouse work makes a local offer before touching stock");
        string oldOffer14P = OfferToken14P();
        Speak14P("算了，先别整理了。");
        Speak14P("帮我整理一下仓库。");
        string newOffer14P = OfferToken14P();
        Check(oldOffer14P != newOffer14P && Speak14P("确认", oldOffer14P).Contains("失效") &&
            Speak14P("确认？", newOffer14P).Contains("未连接模型") && Property(tasks, "CurrentGoalId") == null &&
            Speak14P("好的", newOffer14P).Contains("未连接模型") && Property(tasks, "CurrentGoalId") == null &&
            Speak14P("确认", newOffer14P).Contains("已接收") && Speak14P("确认", newOffer14P).Contains("失效"),
            "cancelled, replaced and replayed confirmation tokens do not execute");
        Order("停止");
        Speak14P("整理一下仓库");
        string expiredOffer14P = OfferToken14P();
        var localPending14P = tasks.GetType().GetField("pendingModel", all)!.GetValue(tasks)!;
        object localScope14P = Property(localPending14P, "goal")!;
        localScope14P.GetType().GetProperty("Deadline", all)!.SetValue(localScope14P, Environment.TickCount64 - 1);
        Check(Speak14P("确认", expiredOffer14P).Contains("失效") && Property(tasks, "CurrentGoalId") == null,
            "an expired offline proposal cannot be authorized by a late confirmation");
        Order("停止");
        Terraria.Main.chest[1] = locked;
        void SendCompanionPacket14P(long sequence, string message)
        {
            using var packet = new MemoryStream();
            using var writer = new BinaryWriter(packet);
            writer.Write((byte)9);
            writer.Write(sequence);
            writer.Write(message);
            writer.Write("");
            writer.Write(false);
            writer.Write(false);
            packet.Position = 0;
            using var reader = new BinaryReader(packet);
            Call(probe, "Receive", reader, 0);
        }
        SendCompanionPacket14P(91, "跟我来");
        SendCompanionPacket14P(91, "取消任务");
        Check(Activity().Contains("跟随"), "the shared panel and native chat packet consumes one sequence only");
        Order("停止");
        Pipe("host-heartbeat");

        locked.name = "上锁的箱子";
        Call(tasks, "ClearChestState");
        Order("看看补给箱里有什么");
        Step();
        string visibleStock = (string)Call(tasks, "DescribeActivity")!;
        Check(visibleStock.Contains("×11") && !visibleStock.Contains("prefix") && !visibleStock.Contains("(44, 70)"),
            "natural inquiry resolves a named chest without a prior scan and hides internal fields");
        Check(Goal("拆除补给箱", out var loadedChest) is false && loadedChest.Contains("物品"),
            "named chest removal reaches native container protection without a model");
        Order("附近有哪些宝箱？");
        Order("看看补给箱里有多少木材");
        Step();
        Check(((string)Call(tasks, "DescribeActivity")!).Contains("可取 11"), "natural inquiry resolves the Chinese item name");
        int WoodTotal() => actor.inventory.Take(50).Where(item => item.type == ItemID.Wood).Sum(item => item.stack);
        int before = WoodTotal();
        Order("从第一个宝箱取八个木材");
        Step();
        Order("把四个木材存回补给箱");
        Step();
        Check(WoodTotal() == before + 4 && replacement.item.Where(item => item.type == ItemID.Wood).Sum(item => item.stack) == 7 &&
            Goal("把四个木材存回补给箱", out var replay) is true && replay.Contains("已存入 4") &&
            Property(tasks, "CurrentGoalId") == null, "natural take and put commit once and duplicate text returns the receipt");
        Order("再把四个木材存回补给箱");
        Step();
        Check(WoodTotal() == before && replacement.item.Where(item => item.type == ItemID.Wood).Sum(item => item.stack) == 11 &&
            Goal("查看背包", out var backpack) is true && !backpack.Contains("宝箱"),
            "explicit repeat authorizes a fresh transfer and backpack commands are unaffected");

        // --- Offline companion routing expansion (Modules A & B) ---
        {
            // Ensure LifeCrystal vs LifeCrystalBoulder duplicate display name narrows cleanly to carried LifeCrystal.
            ContentSamples.ItemsByType.TryAdd(ItemID.LifeCrystal, new Item(ItemID.LifeCrystal));
            ContentSamples.ItemsByType.TryAdd(ItemID.LifeCrystalBoulder, new Item(ItemID.LifeCrystalBoulder));
            ContentSamples.ItemsByType.TryAdd(ItemID.GrapplingHook, new Item(ItemID.GrapplingHook));
            ContentSamples.ItemsByType.TryAdd(ItemID.MagicMirror, new Item(ItemID.MagicMirror));
            ContentSamples.ItemsByType.TryAdd(ItemID.LesserHealingPotion, new Item(ItemID.LesserHealingPotion));
            Terraria.Main.projHook[ProjectileID.Hook] = true;

            Item[] savedInv = actor.inventory.Select(i => i.Clone()).ToArray();
            Item savedHook = actor.miscEquips[4].Clone();
            int savedLife = actor.statLife, savedMax = actor.statLifeMax, savedMax2 = actor.statLifeMax2;
            bool savedDay = Terraria.Main.dayTime;
            double savedTime = Terraria.Main.time;
            int savedInvasion = Terraria.Main.invasionType;
            int savedInvProg = Terraria.Main.invasionProgress;
            int savedInvMax = Terraria.Main.invasionProgressMax;
            bool savedHard = Terraria.Main.hardMode;

            // 1. Offline read-only queries (gear, facilities, memory, recipe, world situation, angler quest)
            Check(Speak14P("查看整备").Contains("功能装备"), "offline message routes gear status query");
            Check(Speak14P("已知设施").Contains("已知设施") || Speak14P("已知设施").Contains("暂无已知设施"),
                "offline message routes facility memory query");
            Check(Speak14P("记忆库存 木材").Contains("历史快照") || Speak14P("记忆库存 木材").Contains("没有这个物品的历史库存记录"),
                "offline message routes stock memory query");
            Check(Speak14P("查询木剑配方").Contains("木剑") || Speak14P("查询木剑配方").Contains("已注册配方"),
                "offline message routes recipe query");

            Terraria.Main.dayTime = true;
            Terraria.Main.time = 21600;
            Terraria.Main.invasionType = 1;
            Terraria.Main.invasionProgress = 40;
            Terraria.Main.invasionProgressMax = 100;
            Terraria.Main.hardMode = true;
            Check(Speak14P("现在几点了？").Contains("10:30"), "offline message answers world time query");
            Check(Speak14P("现在什么天气？").Contains("当前天气"), "offline message answers weather query");
            string evtReply = Speak14P("哥布林打到多少了？");
            Check(evtReply.Contains("哥布林") && evtReply.Contains("40%"), "offline message answers invasion progress query");
            Check(Speak14P("我们在什么群系？").Contains("当前位置"), "offline message answers location query");
            Check(Speak14P("附近有什么发现？").Contains("视野内发现"), "offline message answers nearby discovery query");
            Check(Speak14P("今天渔夫要什么鱼？").Contains("渔夫"), "offline message answers angler quest query");

            // 2. LifeCrystal duplicate-name narrowing & equipment / quick heal / safe recall
            for (int i = 0; i < 50; i++) actor.inventory[i] = new Item();
            actor.statLife = 50;
            actor.statLifeMax = actor.statLifeMax2 = 100;
            actor.potionDelay = 0;
            actor.itemTime = actor.itemAnimation = actor.reuseDelay = 0;
            actor.inventory[0] = new Item(ItemID.LifeCrystal);
            actor.inventory[1] = new Item(ItemID.GrapplingHook);
            actor.inventory[2] = new Item(ItemID.LesserHealingPotion) { stack = 2 };
            actor.inventory[3] = new Item(ItemID.MagicMirror);
            actor.miscEquips[4] = new Item();

            string crystalQuestion = Speak14P("使用生命水晶？");
            Check(!Speak14P("用生命水晶？").Contains("正在使用") &&
                !Speak14P("别把抓钩装上").Contains("抓钩槽现为") &&
                !Speak14P("「把抓钩装上」").Contains("抓钩槽现为") && actor.miscEquips[4].IsAir,
                "questions, negatives and quotes do not authorize use or equipment changes");
            Check(!crystalQuestion.Contains("正在使用") && Property(tasks, "CurrentGoalId") == null &&
                actor.inventory[0].type == ItemID.LifeCrystal,
                "question form of consumable does not execute write");
            string crystalReply = Speak14P("使用生命水晶");
            Check(crystalReply.Contains("正在使用"), "offline message resolves LifeCrystal uniquely despite LifeCrystalBoulder collision");
            Order("停止");
            actor.itemTime = actor.itemAnimation = actor.reuseDelay = 0;

            Check(Speak14P("装备抓钩").Contains("抓钩槽现为") && actor.miscEquips[4].type == ItemID.GrapplingHook,
                "offline message equips grappling hook");
            Check(Speak14P("卸下抓钩").Contains("抓钩槽现为空") && actor.miscEquips[4].IsAir,
                "offline message unequips grappling hook");
            Check(Speak14P("喝血药").Contains("正在使用"), "offline quick heal picks available healing potion");
            Order("停止");
            actor.itemTime = actor.itemAnimation = actor.reuseDelay = 0;
            Check(Speak14P("回家").Contains("正在使用"), "offline safe recall uses available magic mirror");
            Order("停止");
            actor.itemTime = actor.itemAnimation = actor.reuseDelay = 0;

            // 3. Shared grant, warehouse expand offer, batch craft offer, armor source clarification
            string grantReply = Speak14P("授权从补给箱取最多十个木材");
            Check(grantReply.Contains("已授权") && grantReply.Contains("10"), "offline message handles shared chest grant");
            Check(Speak14P("共享授权").Contains("补给箱"), "offline message lists shared grants");
            Check(Speak14P("撤销共享授权").Contains("已撤销"), "offline message revokes shared grants");

            Terraria.Main.chest[1] = null!;
            Check(Speak14P("整理仓库 扩容").Contains("回复「确认」") && Property(tasks, "CurrentGoalId") == null,
                "offline warehouse expand creates local confirmation offer");
            Speak14P("算了", OfferToken14P());

            actor.inventory[0] = new Item(ItemID.Wood) { stack = 80 };
            bench.HasTile = true;
            int swordsBefore = Swords();
            Check(Speak14P("帮我做一把木剑").Contains("靠近制作站") && actor.inventory[0].stack == 80,
                "missing station gives actionable feedback without spending materials");
            Vector2 chestPosition = actor.position;
            actor.position = workPosition;
            Speak14P("帮我做一把木剑？");
            Check(Swords() == swordsBefore && actor.inventory[0].stack == 80, "craft question spends nothing");
            string singleCraft = Speak14P("帮我做一把木剑");
            actor.position = chestPosition;
            Check(Swords() == swordsBefore + 1 && actor.inventory[0].stack == 73,
                "explicit single craft commits once without confirmation: " + singleCraft);
            Check(Speak14P("帮我找矿").Contains("哪种矿") && Speak14P("探索记忆").Contains("历史") &&
                Speak14P("不存在矿石").Contains("未识别") &&
                Speak14P("你在等什么").Contains("哪种矿") && Speak14P("改成铁矿石").Contains("已接"),
                "survey asks once, preserves its question through memory reads and starts without extra confirmation");
            string surveyId = (string)Property(tasks, "CurrentGoalId")!;
            Speak14P("帮我找矿");
            Speak14P("铁矿石");
            Check(Speak14P("你在等什么").Contains("没有") && Equals(Property(tasks, "CurrentGoalId"), surveyId) &&
                Speak14P("补充 铜矿石").Contains("失效"), "a repeated survey answer closes the question without restarting");
            Check(Speak14P("探索附近，允许开路1块").Contains("确认") &&
                Speak14P("取消提议", OfferToken14P()).Contains("已取消") && Equals(Property(tasks, "CurrentGoalId"), surveyId),
                "rejecting terrain edits preserves a running observation order");
            Order("停止");
            Speak14P("帮我找矿，允许开路1块");
            Check(Speak14P("帮我找铁矿").Contains("已接") && Speak14P("你在等什么").Contains("没有"),
                "a complete survey replaces the question without inheriting its terrain permission");
            Order("停止");
            Speak14P("帮我找矿");
            Speak14P("不存在矿石");
            Check(Speak14P("不存在矿石").Contains("重新说明") && Speak14P("补充 铁矿石").Contains("失效") &&
                Property(tasks, "CurrentGoalId") == null, "exhausted survey answers cannot start a late order");
            Check(Speak14P("帮我准备一下今晚打 Boss 的东西").Contains("清单") &&
                Speak14P("算了").Contains("取消本次询问") && Property(tasks, "CurrentGoalId") == null,
                "casual boss preparation asks for one list without granting a summon");
            Check(Speak14P("帮我准备今晚打 Boss 所需的装备和补给").Contains("清单") &&
                Speak14P("进度").Length > 0 && Speak14P("你在等什么").Contains("清单") &&
                Speak14P("清单 #999999，只用备料").Contains("改成清单") &&
                Speak14P("改成清单 木剑，只用备料").Contains("已接") && Property(tasks, "CurrentGoalId") != null,
                "open combat supplies accept a corrected list without a second confirmation or a summon");
            Order("停止");
            Check(Speak14P("准备 木剑，只用备料").Contains("已接") && Property(tasks, "CurrentGoalId") != null,
                "explicit preparation with prepared stock needs zero confirmations");
            var preparationId = Property(tasks, "CurrentGoalId");
            Speak14P("战前准备");
            Speak14P("清单 木剑，只用备料");
            Check(Speak14P("你在等什么").Contains("没有") && Equals(Property(tasks, "CurrentGoalId"), preparationId),
                "a repeated preparation answer leaves only the original running plan");
            Check(Speak14P("准备 木剑，取料 补给箱").Contains("回复「确认」") &&
                Speak14P("进度").Contains("额度") && Equals(Property(tasks, "CurrentGoalId"), preparationId),
                "asking about a storage proposal leaves preparation running");
            string rejectedPreparation = OfferToken14P();
            Speak14P("取消提议", rejectedPreparation);
            Check(Speak14P("确认", rejectedPreparation).Contains("失效") && Equals(Property(tasks, "CurrentGoalId"), preparationId),
                "reject and late consent preserve old foreground");
            Order("停止");
            Check(Speak14P("批量制作 木剑，只用备料，取料 补给箱").Contains("不能同时") &&
                Speak14P("批量制作 木剑，魔法存储取料，只用备料").Contains("不能同时") &&
                Speak14P("你在等什么").Contains("没有") && Property(tasks, "CurrentGoalId") == null,
                "prepared-only never silently broadens the batch source");
            Check(Speak14P("批量制作 木剑，只用备料").Contains("已接") && Property(tasks, "CurrentGoalId") != null,
                "a local prepared-only batch starts directly");
            Order("停止");
            Check(Speak14P("批量制作 木剑，取料 补给箱").Contains("回复「确认」") && Property(tasks, "CurrentGoalId") == null,
                "explicit warehouse batch still asks before accessing storage");
            Check(Speak14P("确认", OfferToken14P()).Contains("已接"), "confirmed warehouse batch starts once");
            Order("停止");

            Speak14P("帮我制作一套木甲");
            string armorQuestion = OfferToken14P();
            Check(Speak14P("从不存在箱取料").Contains("唯一材料箱") && OfferToken14P() == armorQuestion &&
                Speak14P("你在等什么").Contains("材料来源") && Speak14P("改成只用备料").Contains("0 个授权箱"),
                "wrong material box keeps the question and allows a backpack-only correction");
            Order("停止");
            Speak14P("帮我制作一套木甲");
            Check(Speak14P("改为从补给箱取料吧").Contains("补给箱") && Speak14P("要确认什么？").Contains("取料箱") &&
                Property(tasks, "CurrentGoalId") == null, "a named material answer still requires storage consent");
            Speak14P("取消提议", OfferToken14P());
            Speak14P("帮我制作一套木甲");
            Check(Speak14P("就用你的背包吧").Contains("0 个授权箱"), "a natural backpack answer needs no consent");
            Order("停止");
            string clarifyArmor = Speak14P("帮我制作一套木甲");
            Check(clarifyArmor.Contains("材料来源") && Property(tasks, "CurrentGoalId") == null,
                "unsourced armor set asks local source clarification");
            string afterAny = Speak14P("随便");
            Check(afterAny.Contains("补给箱") && afterAny.Contains("确认") && Property(tasks, "CurrentGoalId") == null,
                "a flexible answer discloses the actual warehouse scope before use");
            string sourceToken = OfferToken14P();
            replacement.name = "改名箱";
            Check(Speak14P("确认", sourceToken).Contains("变化") && Property(tasks, "CurrentGoalId") == null,
                "changing the selected chest invalidates the prepared batch");
            replacement.name = "补给箱";
            Terraria.Main.chest[0] = null!;
            Speak14P("帮我制作一套木甲");
            Check(Speak14P("随便").Contains("0 个授权箱") && Property(tasks, "CurrentGoalId") != null,
                "without visible storage a flexible answer uses the backpack directly");
            Terraria.Main.chest[0] = replacement;
            Order("停止");

            Check(Speak14P("给自己做套木甲，只用备料").Contains("0 个授权箱") &&
                Property(tasks, "CurrentGoalId") != null,
                "explicit prepared materials skip source clarification and authorize no chests");
            Order("停止");
            Check(Speak14P("请帮我做1套木甲").Contains("材料来源") &&
                Speak14P("只用备料").Contains("0 个授权箱"),
                "abbreviated armor order retains source through the batch parser");
            Order("停止");

            // 4. Colloquial combat stance aliases
            Check(Speak14P("别打了").Contains("不再") || Speak14P("别打了").Contains("禁攻"), "colloquial cease-fire alias sets hold fire");
            Check(Speak14P("可以打了").Contains("恢复主动自卫"), "colloquial allow-fire alias releases hold fire");

            // Restore fixture state
            Terraria.Main.chest[1] = locked;
            Array.Copy(savedInv, actor.inventory, savedInv.Length);
            actor.miscEquips[4] = savedHook;
            actor.statLife = savedLife;
            actor.statLifeMax = savedMax;
            actor.statLifeMax2 = savedMax2;
            Terraria.Main.dayTime = savedDay;
            Terraria.Main.time = savedTime;
            Terraria.Main.invasionType = savedInvasion;
            Terraria.Main.invasionProgress = savedInvProg;
            Terraria.Main.invasionProgressMax = savedInvMax;
            Terraria.Main.hardMode = savedHard;
            Order("停止");
        }
    }
}
