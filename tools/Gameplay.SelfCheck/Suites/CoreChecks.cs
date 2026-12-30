using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace TerrariaPlayerAgent.GameplaySelfCheck;

internal sealed partial class GameplayFixture
{
    internal void RunCore()
    {
        Check((bool)Call(lease, "Renew", host, Environment.TickCount64)!, "native fixture host lease accepted");
        Check(Recipe.numRecipes > 1000, $"loaded {Recipe.numRecipes} native recipes via Terraria.Recipe.SetupRecipes");

        actor.gravDir = owner.gravDir = 1;
        owner.position = actor.position - new Vector2(110, 0);
        for (int x = 10; x <= 60; x++)
        {
            Tile floor = Terraria.Main.tile[x, 41];
            floor.HasTile = true;
            floor.TileType = TileID.Grass;
        }
        var threat = Terraria.Main.npc[1] = new NPC {
            whoAmI = 1, active = true, width = 20, height = 20, type = NPCID.BlueSlime,
            netID = NPCID.BlueSlime, life = 50, lifeMax = 50, damage = 7, velocity = new Vector2(3, 0),
            position = new Vector2(actor.position.X + 80, actor.Bottom.Y - 20)
        };
        Field(threat, "_globals", new[] {combat});
        Call(combat, "OnSpawn", threat, null);

        Order("等候");
        Step();
        Check(!actor.controlRight && !actor.controlUseItem, "guard ignores retreating enemy");
        Order("跟随我");
        Step();
        Check(actor.controlLeft && !actor.controlRight, "follow owner instead of pursuing retreating enemy");
        Order("换上木剑");
        Check(Activity().Contains("跟随"), "inventory selection preserves follow");
        Check(Goal("你能攻击蓝史莱姆吗？", out _) is false && Activity().Contains("跟随"), "question preserves follow");
        threat.position.X = actor.position.X + 30;
        threat.velocity.X = -3;
        Order("不要攻击蓝史莱姆");
        Step();
        Check(!actor.controlUseItem && Activity().Contains("禁攻"), "negative order inhibits defense");
        threat.netID = threat.type = NPCID.Zombie;
        Step();
        Check(actor.controlUseItem, "named restriction leaves defense against other threats available");
        threat.netID = threat.type = NPCID.BlueSlime;
        Order("停手");
        Order("停止");
        Step();
        Check(!actor.controlUseItem && Goal("攻击蓝史莱姆", out _) is false, "ordinary stop cannot lift a global restriction");
        Order("允许攻击");
        Order("停止");
        Step();
        Check(actor.controlUseItem, "cancel leaves proactive defense enabled");
        Order("用木剑攻击蓝史莱姆一次");
        Check(((string)Call(bridge, "QueueChat", 0, "你现在在做什么")!).Contains("战斗"), "chat reports foreground combat");
        Order("停止");
        Order("挖土块");
        Order("停止");
        Order("收集10个木材");
        Order("停止");
        Order("继续采集");
        Check(Activity().Contains("木材"), "resume cannot select an older mining order");
        var harvestId = Property(tasks, "CurrentGoalId");
        actor.statLife = 5;
        Step();
        Check(harvestId != null && Equals(Property(tasks, "CurrentGoalId"), harvestId) &&
            Activity().Contains("暂停") && actor.controlUseItem &&
            actor.HeldItem.type == ItemID.WoodenSword && (int)Property(mining, "Ticks")! == 0,
            "imminent threat pauses the same harvest before another tool press");
        Order("停止");
        Step();
        Check(actor.controlUseItem && Property(tasks, "CurrentGoalId") == null, "stop cancels paused work and still allows defense");
        threat.active = false;
        Step(100);
        Check(!actor.controlUseItem && Property(tasks, "CurrentGoalId") == null, "cancelled harvest stays closed after danger clears");
        actor.position.X += 96;
        Check(Goal("继续采集", out _) is false, "resume cannot silently relocate a harvest");
        actor.position.X -= 96;
        for (int y = 36; y <= 40; y++)
        {
            Tile tree = Terraria.Main.tile[30, y];
            tree.HasTile = true;
            tree.TileType = TileID.Trees;
        }
        Order("收集10个木材");
        Step();
        Check((int)Property(mining, "Ticks")! > 0 && actor.HeldItem.type == ItemID.CopperAxe,
            "work proceeds without an imminent threat");
        var harvest = tasks.GetType().GetField("woodCollection", all)!.GetValue(tasks)!;
        var start = JsonSerializer.SerializeToElement(Property(harvest, "Outcome"));
        var trunk = (Point)harvest.GetType().GetField("tree", all)!.GetValue(harvest)!;
        const int dropIndex = 3;
        var drop = new Item(ItemID.Wood) { stack = 4, active = true };
        Terraria.Main.item[dropIndex] = drop;
        Call(tasks, "ObserveWoodDrop", drop, trunk);
        for (int y = 36; y <= 40; y++)
        {
            Tile harvested = Terraria.Main.tile[30, y];
            harvested.HasTile = false;
            Tile next = Terraria.Main.tile[31, y];
            next.HasTile = true;
            next.TileType = TileID.Trees;
        }
        actor.itemAnimation = actor.itemTime = 2;
        threat.active = true;
        Step();
        Check((int)Property(mining, "Ticks")! == 0 && !actor.controlUseItem,
            "working tool yields without overriding the native cooldown");
        actor.itemAnimation = actor.itemTime = 0;
        Step();
        Check(actor.controlUseItem && actor.HeldItem.type == ItemID.WoodenSword, "defense follows cooldown");
        Check(ReferenceEquals(Call(tasks, "TrackWoodPickup", actor, drop, drop.stack), harvest),
            "the paused harvest still tracks its own drop");
        Call(actor, "PickupItem", actor.whoAmI, dropIndex, drop);
        Terraria.Main.item[dropIndex] = new Item();
        threat.active = false;
        Step();
        Step(60);
        threat.active = true;
        Step();
        threat.active = false;
        Step();
        Step(89);
        Check(Activity().Contains("暂停") && (int)Property(mining, "Ticks")! == 0, "returning threat resets the safety window");
        Step();
        Step();
        Step();
        var resumed = JsonSerializer.SerializeToElement(Property(harvest, "Outcome"));
        Check(resumed.GetProperty("status").GetString() == "running" &&
            resumed.GetProperty("id").GetString() == start.GetProperty("id").GetString() &&
            resumed.GetProperty("deadlineTick").GetUInt64() == start.GetProperty("deadlineTick").GetUInt64() &&
            resumed.GetProperty("acquired").GetInt32() == 4 && actor.inventory[1].stack == 21 &&
            (int)Property(mining, "Ticks")! > 0,
            "same job resumes on remaining resources with exactly the native pickup and original deadline");
        actor.inventory[1].stack = 17;

        var retiredDrop = new Item(ItemID.Wood) { stack = 2, active = true };
        Terraria.Main.item[dropIndex] = retiredDrop;
        Call(tasks, "ObserveWoodDrop", retiredDrop, (Point)harvest.GetType().GetField("tree", all)!.GetValue(harvest)!);
        Check(ReferenceEquals(Call(tasks, "TrackWoodPickup", actor, retiredDrop, 2), harvest),
            "the dropped stack is attributable before retiring its collection");
        threat.active = true;
        Step();
        Order("跟随我");
        threat.active = false;
        Step(100);
        Check(Activity().Contains("跟随") && (int)Property(mining, "Ticks")! == 0, "a replacement order retires paused work");

        Order("收集10个木材");
        Check(Call(tasks, "TrackWoodPickup", actor, retiredDrop, 2) == null,
            "a new collection cannot claim the previous goal's still-existing drop");
        Call(harvest, "ConfirmPickup", retiredDrop, new Item(), 2, 17, 19, dropIndex);
        Check(JsonSerializer.SerializeToElement(Property(harvest, "Outcome")).GetProperty("acquired").GetInt32() == 4,
            "a late pickup callback cannot update a retired collection");
        Terraria.Main.item[dropIndex] = new Item();
        threat.active = true;
        Step();
        threat.active = false;
        actor.inventory[3] = new Item();
        Step();
        Step(90);
        Check(Property(tasks, "CurrentGoalId") == null && ((string)Call(tasks, "DescribeActivity")!).Contains("没有可用斧头"),
            "missing tool prevents resuming");
        actor.inventory[3] = new Item(ItemID.CopperAxe);

        Order("收集10个木材");
        threat.active = true;
        Step();
        Step(7200);
        Check(Property(tasks, "CurrentGoalId") == null && ((string)Call(tasks, "DescribeActivity")!).Contains("避险期间已达到任务时限"),
            "persistent danger ends the harvest on its original budget");

        Order("让模型收集10个木材");
        var woodGoal = Poll();
        threat.active = false;
        Step();
        Check(!Accepted(Skill("collect_wood", woodGoal, new { quantity = 11 })) &&
            Accepted(Skill("collect_wood", woodGoal, new { quantity = 10 })),
            "structured harvesting accepts only the quantity granted by the player");
        Check(Pipe("collect-wood 10", woodGoal).GetProperty("skill").GetProperty("id").GetString() ==
            woodGoal.GetProperty("id").GetString(), "legacy harvesting observes the same structured invocation");
        threat.active = true;
        Step();
        Check(Activity().Contains("暂停"), "authorized model harvest pauses");
        Field(lease, "lastHeartbeat", Environment.TickCount64 - 15000);
        Check(Accepted(Pipe("host-heartbeat")), "host reconnects with a new lease");
        threat.active = false;
        Step(100);
        Check(Property(tasks, "CurrentGoalId") == null && ((string)Call(tasks, "DescribeActivity")!).Contains("租约失效") &&
            !Accepted(Pipe("collect-wood 10", woodGoal)), "revoked authorization cannot resume paused work");

        for (int y = 36; y <= 40; y++)
        {
            Tile tree = Terraria.Main.tile[31, y];
            tree.HasTile = false;
        }
        actor.inventory[54] = new Item(ItemID.WoodenArrow);
        Check(Goal("给我1个木箭", out var ammo) is true && ammo.Contains("弹药栏"), "explain reserved ammo");
        actor.inventory[4] = new Item(ItemID.WoodenBow);
        threat.active = true;
        threat.position.X = actor.position.X + 145;
        threat.velocity.X = -6;
        Step();
        Check(actor.controlUseItem && actor.HeldItem.type == ItemID.WoodenBow, "ranged defense can see beyond held melee range");
        threat.active = false;
        threat.position.X = actor.position.X + 30;
        Order("停止");
        actor.selectedItem = 0;

        Order("让模型向右走三秒");
        var waitingOnModel = Poll();
        Check(Accepted(Pipe("goal-ack", waitingOnModel, "accepted")), "idle model request is acknowledged");
        threat.active = true;
        threat.velocity.X = -3;
        Step();
        Check(actor.controlUseItem && Property(tasks, "CurrentGoalId") == null,
            "waiting for the first model action leaves idle self-defense available");
        threat.active = false;
        Order("停止");

        Order("跟随我");
        Order("让模型向右走三秒");
        var pending = Poll();
        Check(!Accepted(Pipe("/tpa approach", pending)) && Activity().Contains("跟随"),
            "invalid first action does not claim local inputs");
        Order("停止");
        Order("让模型向右走三秒");
        var stale = Poll();
        Field(lease, "lastHeartbeat", Environment.TickCount64 - 15000);
        Check(Accepted(Pipe("host-heartbeat")) && !Accepted(Pipe("/tpa right 1", stale)),
            "same host cannot recover expired control before the update");
        Step();
        Order("让模型向右走三秒");
        var movement = Poll();
        Check(!Accepted(Pipe("goal-ack", movement, "duplicate")) && Poll().ValueKind == JsonValueKind.Object,
            "premature duplicate does not consume unread goal");
        Check(Accepted(Pipe("goal-ack", movement, "accepted")) && Accepted(Pipe("goal-ack", movement, "accepted")),
            "ack retry is idempotent");
        Check(Property(tasks, "CurrentGoalId") == null && Accepted(Pipe("/tpa right 1", movement)),
            "model acknowledgment does not claim inputs before its first action");
        Order("让模型向左走三秒");
        var modelReplacement = Poll();
        Check(!Accepted(Pipe("/tpa right 1", movement)) && Property(tasks, "CurrentGoalId") == null &&
            Accepted(Pipe("/tpa left 1", modelReplacement)), "replacement retires old model input before the next takeover");
        Order("让模型制作木剑");
        var newerCraft = Poll();
        var running = tasks.GetType().GetField("activeGoal", all)!.GetValue(tasks)!;
        running.GetType().GetProperty("Deadline", all)!.SetValue(running, Environment.TickCount64 - 1);
        Step();
        Check(Property(tasks, "CurrentGoalId") == null, "lost final report cannot retain control forever");
        Check(Accepted(Pipe("goal-ack", newerCraft, "rejected")), "an older model timeout preserves the newer pending request");

        Order("让模型向右走三秒");
        var modelWithDefense = Poll();
        var firstModelInput = Pipe("/tpa right 0.01", modelWithDefense);
        Check(Accepted(firstModelInput) && firstModelInput.GetProperty("state").GetProperty("inputOwner").GetString() == "model",
            "an authorized model action claims input for the actual movement");
        threat.active = true;
        Step();
        Check(actor.controlRight && !actor.controlUseItem, "a currently executing model movement keeps its input for the bounded action");
        Step();
        var modeledWait = TaskState();
        Check(actor.controlUseItem && modeledWait.GetProperty("inputOwner").GetString() == "defense" &&
            !modeledWait.GetProperty("modelInputActive").GetBoolean() &&
            modeledWait.GetProperty("goalId").GetString() == modelWithDefense.GetProperty("id").GetString(),
            $"urgent defense takes input between model actions without retiring the goal " +
            $"(using={actor.controlUseItem}, owner={modeledWait.GetProperty("inputOwner")})");
        actor.itemAnimation = actor.itemTime = 5;
        Check(!Accepted(Pipe("/tpa left 1", modelWithDefense)) && Accepted(Pipe("/tpa stop", modelWithDefense)) &&
            actor.controlUseItem && TaskState().GetProperty("inputOwner").GetString() == "defense",
            "model writes and cleanup do not cut off a native defense action");
        actor.itemAnimation = actor.itemTime = 0;
        threat.active = false;
        Step();
        Check(Accepted(Pipe("/tpa left 1", modelWithDefense)) &&
            TaskState().GetProperty("inputOwner").GetString() == "model", "the same model goal may act again after defense releases input");
        // Replace the native movement between arbitration ticks, before the model's cleanup arrives.
        Call(demo, "Move", 1, 30);
        var newerInput = Property(demo, "InputSequence");
        Check(!TaskState().GetProperty("modelInputActive").GetBoolean() &&
            Accepted(Pipe("/tpa stop", modelWithDefense)) && Equals(newerInput, Property(demo, "InputSequence")) &&
            (bool)Property(demo, "MovementInputActive")! && !TaskState().GetProperty("modelInputActive").GetBoolean(),
            "late model cleanup neither clears nor claims a newer movement");
        Order("停止");
        Check(!Accepted(Pipe("/tpa right 1", modelWithDefense)), "player stop still rejects late model actions after local defense");

        Tile bench = Terraria.Main.tile[(int)(actor.Center.X / 16) + 2, (int)(actor.Bottom.Y / 16) - 1];
        bench.TileType = TileID.WorkBenches;
        bench.HasTile = true;
        actor.inventory[1].favorited = true;
        Check(Goal("制作木剑", out _) is false && actor.inventory[1].stack == 17, "reserved materials are not consumed");
        actor.inventory[1].favorited = false;
        Order("让模型制作木剑");
        var craft = Poll();
        Check(!Accepted(Pipe("goal-result", craft, "succeeded")) && actor.inventory[1].stack == 17,
            "cannot report a craft before commit");
        var output = Skill("craft_item", craft, new { item_id = ItemID.WoodenSword, quantity = 1 });
        Check(Accepted(output) && output.GetProperty("skill").GetProperty("completed").GetBoolean(),
            "authorized craft commits");
        int newSlot = output.GetProperty("skill").GetProperty("output").GetProperty("inventorySlot").GetInt32();
        int balance = actor.inventory[1].stack;
        Check(balance < 17 && Accepted(Pipe("wooden-sword-craft", craft)) && actor.inventory[1].stack == balance &&
            Pipe("status", craft).GetProperty("state").GetProperty("craftResult").GetProperty("completed").GetBoolean(),
            "duplicate and status recover the same transaction without double debit");
        Check(Accepted(Pipe("goal-result", craft, "failed")) && actor.inventory[newSlot].type == ItemID.WoodenSword,
            "failed transport report cannot undo the committed output");
        Check(Pipe("goal-result", craft, "failed").GetProperty("recorded").GetBoolean(),
            "repeat result finds the receipt without changing inventory");
        Check(SkillTask("skill-status", craft).GetProperty("task").GetProperty("output")
            .GetProperty("inventorySlot").GetInt32() == newSlot && actor.inventory[1].stack == balance,
            "a structured status read reconciles the committed craft after its goal has closed");
        Order("换上木剑");
        Check(newSlot != 0 && actor.selectedItem == newSlot, "select crafted sword over older copy");
        actor.selectedItem = 0;
        threat.active = true;
        Order("用木剑攻击蓝史莱姆一次");
        Step();
        Check(actor.selectedItem == newSlot && actor.controlUseItem, "combat uses actual new sword");
        Order("停止");

        Terraria.Main.ActiveWorldFileData = new Terraria.IO.WorldFileData { UniqueId = Guid.NewGuid() };
        Terraria.Main.WorldFileMetadata = Terraria.IO.FileMetadata.FromCurrentSettings(Terraria.IO.FileType.World);
        Field(profile, "actorId", Guid.NewGuid());
        actor.dead = true;
        actor.respawnTimer = 321;
        var tag = new Terraria.ModLoader.IO.TagCompound();
        Call(profile, "SaveWorldData", tag);
        using var bytes = new MemoryStream();
        Terraria.ModLoader.IO.TagIO.ToStream(tag, bytes, false);
        bytes.Position = 0;
        Call(profile, "ClearWorld");
        Call(profile, "LoadWorldData", Terraria.ModLoader.IO.TagIO.FromStream(bytes, false));
        var restored = new Player();
        var data = (Terraria.ModLoader.IO.TagCompound)profile.GetType().GetField("checkpoint", all)!.GetValue(profile)!;
        Call(profile, "Restore", restored, data);
        Check(restored.dead && restored.respawnTimer == 321 && restored.statLife == 0 &&
            restored.inventory[newSlot].type == ItemID.WoodenSword, "world checkpoint preserves death timer and equipment");
        Check(data.GetList<int>("craftedSlots").Contains(newSlot), "crafted slot remains identifiable in the saved inventory");
        data.Remove("respawnTicks");
        data.Remove("craftedSlots");
        Call(profile, "Restore", restored, data);
        Check(!restored.dead && restored.respawnTimer == 0, "legacy profiles without new fields still load");
    }
}
