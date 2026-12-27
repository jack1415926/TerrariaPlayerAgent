using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace TerrariaPlayerAgent.GameplaySelfCheck;

internal sealed partial class GameplayFixture
{
    internal void RunPlan()
    {
        for (int x = 88; x <= 95; x++) ConstructionTile(x, 110, TileID.Stone);
        if (!WorldGen.PlaceObject(90, 109, TileID.WorkBenches, mute: true))
            throw new InvalidOperationException("plan fixture failed to place workbench");

        void PreparePlanFixture(int wood)
        {
            Order("停止");
            PutFeet(new Vector2(88 * 16 + 8, 110 * 16));
            actor.velocity = Vector2.Zero;
            actor.statLife = actor.statLifeMax2;
            actor.itemTime = actor.itemAnimation = 0;
            actor.releaseJump = true;
            for (int i = 0; i < 50; i++) actor.inventory[i] = new Item();
            actor.inventory[0] = new Item(ItemID.CopperAxe);
            if (wood > 0) actor.inventory[1] = new Item(ItemID.Wood) { stack = wood };
            Pipe("host-heartbeat");
        }

        JsonElement ReadPlan(JsonElement goal) =>
            Pipe("plan-status", goal, extra: new() { ["version"] = 1 }).GetProperty("plan");
        JsonElement Propose(JsonElement goal, JsonElement before, string invocation, params object[] steps) =>
            Pipe("plan-submit", goal, extra: new()
            {
                ["version"] = 1, ["expected_version"] = before.GetProperty("version"),
                ["observation_tick"] = before.GetProperty("observationTick"),
                ["submission_id"] = invocation, ["steps"] = steps
            });
        object Collect(int quantity) => new { skill = "collect_wood", arguments = new { quantity } };
        object Pick(string target) => new { skill = "pickup_item", arguments = new { target_id = target } };
        object Craft(int type = ItemID.WoodenSword) => new { skill = "craft_item", arguments = new { item_id = type, quantity = 1 } };
        string NewSubmission() => Guid.NewGuid().ToString("N");
        void TickPlan(int count) { for (int i = 0; i < count; i++) Step(); }

        PreparePlanFixture(7);
        Order("准备 木剑，只用备料");
        TickPlan(8);
        Check(Swords() == 1 && WoodCount(actor) == 0 && Property(tasks, "CurrentGoalId") == null,
            "preparation crafts from stock without starting a harvest");
        Order("准备 木剑，最多补采7木材");
        TickPlan(5);
        Check(Swords() == 1 && Property(tasks, "CurrentGoalId") == null, "finished stock skips crafting and harvest");
        PreparePlanFixture(17);
        Order("准备 木材*10、木剑，最多补采7木材");
        TickPlan(10);
        Check(Swords() == 1 && WoodCount(actor) == 10 && Property(tasks, "CurrentGoalId") == null,
            "a retained raw target does not hide the usable surplus in its own stack");
        PreparePlanFixture(0);
        Order("准备 木剑，最多补采3木材");
        TickPlan(4);
        Check(Swords() == 0 && Property(tasks, "CurrentGoalId") == null &&
            ((string?)tasks.GetType().GetField("lastResult", all)!.GetValue(tasks) ?? "").Contains("额度"),
            "insufficient preparation budget stops before chopping");
        PreparePlanFixture(7);
        Order("plan craft 24 1 6");
        var craftPlan = Poll();
        var draft = ReadPlan(craftPlan);
        Check(!Accepted(Propose(craftPlan, draft, NewSubmission(), Collect(7), Craft())) &&
            !Accepted(Propose(craftPlan, draft, NewSubmission(), Craft(ItemID.WoodenBow))) &&
            !Accepted(Skill("craft_item", craftPlan, new { item_id = 24, quantity = 1 })),
            "the plan budget and item scope cannot be expanded by steps or a direct skill");
        string firstSubmission = NewSubmission();
        Check(Accepted(Propose(craftPlan, draft, firstSubmission, Collect(6), Craft())) &&
            Accepted(Propose(craftPlan, draft, firstSubmission, Collect(6), Craft())) &&
            !Accepted(Propose(craftPlan, draft, firstSubmission, Craft())),
            "a duplicate plan is read-only and a reused id with a changed proposal is rejected");
        TickPlan(4);
        var craftedPlan = ReadPlan(craftPlan);
        Check(craftedPlan.GetProperty("status").GetString() == "succeeded" &&
            craftedPlan.GetProperty("receipts")[0].GetProperty("reasonCode").GetString() == "already_supplied" &&
            craftedPlan.GetProperty("receipts")[1].GetProperty("committed").GetBoolean() &&
            Swords() == 1 && WoodCount(actor) == 0,
            "execution skips an unnecessary harvest and settles one actual native recipe");
        Check(Accepted(Propose(craftPlan, draft, firstSubmission, Collect(6), Craft())) && Swords() == 1,
            "lost plan write response reconciles after the parent finishes without duplicating the craft");

        PreparePlanFixture(7);
        ConstructionTile(104, 110, TileID.Stone);
        PutFeet(new Vector2(104 * 16 + 8, 110 * 16));
        var hiddenBenches = new List<Tile>();
        for (int x = 56; x < 121; x++)
        for (int y = 90; y < 126; y++)
        {
            Tile tile = Terraria.Main.tile[x, y];
            if (!tile.HasTile || tile.TileType != TileID.WorkBenches || tile.IsActuated) continue;
            tile.IsActuated = true;
            hiddenBenches.Add(tile);
        }
        Order("plan craft 24 1 8");
        var distantBenchPlan = Poll();
        Check(Accepted(Propose(distantBenchPlan, ReadPlan(distantBenchPlan), NewSubmission(), Craft())),
            "the workbench failure check starts a real recipe plan");
        Step();
        var missingBench = ReadPlan(distantBenchPlan);
        Check(missingBench.GetProperty("status").GetString() == "replanning" &&
            missingBench.GetProperty("reasonCode").GetString() == "missing_station",
            "native station adjacency rejects crafting before the agent reaches the workbench");
        Check(Accepted(Pipe("goal-result", distantBenchPlan, "unconfirmed")), "the host may end unsuccessful replanning");
        var endedBench = ReadPlan(distantBenchPlan);
        Check(endedBench.GetProperty("status").GetString() == "failed" &&
            endedBench.GetProperty("description").GetString() == missingBench.GetProperty("description").GetString() &&
            WoodCount(actor) == 7 && Swords() == 0,
            "ending a failed replan preserves the native workbench explanation without touching the inventory");
        foreach (Tile hiddenBench in hiddenBenches) hiddenBench.IsActuated = false;

        for (int x = 80; x < 88; x++) ConstructionTile(x, 110, TileID.Stone);
        Vector2 craftStart = new(82 * 16 + 8, 110 * 16);
        JsonElement CraftReceipt(JsonElement goal) => Pipe("skill-status", goal,
            extra: new() { ["version"] = 1, ["task_id"] = goal.GetProperty("id").GetString() }).GetProperty("task");
        void WalkToCraft()
        {
            for (int tick = 0; tick < 100 && Swords() == 0 && Property(tasks, "CurrentGoalId") != null; tick++)
            {
                Step();
                Vector2 input = new(actor.controlRight ? 2 : actor.controlLeft ? -2 : 0, 0);
                actor.velocity = Collision.TileCollision(actor.position, input, actor.width, actor.height);
                actor.position += actor.velocity;
            }
        }

        PreparePlanFixture(7);
        PutFeet(craftStart);
        Order("让模型制作一把木剑");
        var naturalCraft = Poll();
        var craftArguments = new { item_id = 24, quantity = 1 };
        Check(Skill("query_recipe", naturalCraft, new { item_id = 24 }).GetProperty("skill").GetProperty("recipes")[0]
            .GetProperty("availability").GetString() == "missing_station", "the player starts within sight but outside native workbench adjacency");
        var enRoute = Skill("craft_item", naturalCraft, craftArguments);
        Check(Accepted(enRoute) && enRoute.GetProperty("skill").GetProperty("code").GetString() == "approaching_station" &&
            WoodCount(actor) == 7 && Swords() == 0, "the natural model craft accepts travel without committing prematurely");
        WalkToCraft();
        Check(actor.Bottom.X > craftStart.X && Swords() == 1 && WoodCount(actor) == 0 &&
            CraftReceipt(naturalCraft).GetProperty("completed").GetBoolean(),
            "model recipe movement reaches a native workbench and receipts one actual craft");

        PreparePlanFixture(7);
        PutFeet(craftStart);
        Order("让模型制作一把木剑");
        var stoppedCraft = Poll();
        Check(Accepted(Skill("craft_item", stoppedCraft, craftArguments)), "a second delegated craft starts its own approach");
        Step();
        Order("停止");
        PutFeet(new Vector2(88 * 16 + 8, 110 * 16));
        Step(40);
        Check(WoodCount(actor) == 7 && Swords() == 0 && CraftReceipt(stoppedCraft).GetProperty("code").GetString() == "cancelled",
            "stopping before reaching the workbench prevents the old craft even after the actor arrives");

        PreparePlanFixture(7);
        PutFeet(craftStart);
        Order("plan craft 24 1 8");
        var walkingPlan = Poll();
        Check(Accepted(Propose(walkingPlan, ReadPlan(walkingPlan), NewSubmission(), Craft())), "a composite craft can use the same station path");
        WalkToCraft();
        Check(ReadPlan(walkingPlan).GetProperty("status").GetString() == "succeeded" &&
            WoodCount(actor) == 0 && Swords() == 1, "the plan's craft child walks to the station and commits once");

        PreparePlanFixture(0);
        PutFeet(craftStart);
        for (int y = 105; y < 110; y++) ConstructionTile(84, y, TileID.Trees);
        ConstructionTile(84, 110, TileID.Grass);
        Field(lease, "lastHeartbeat", Environment.TickCount64 - 15000);
        Check(Goal("最多砍六个木材，然后做一把木剑", out var budgetReply) is false && budgetReply.Contains("还缺 7") &&
            Goal("最多砍10个木材，然后做两把木剑", out _) is false && Property(tasks, "CurrentGoalId") == null,
            "natural compound crafting rejects insufficient permission and multiple outputs before taking over");
        Order("最多砍10个木材，然后做一把木剑");
        var localPlanId = Property(tasks, "CurrentGoalId");
        Check(localPlanId != null && TaskState().GetProperty("hostSession").GetString() == "" &&
            TaskState().GetProperty("planAuthorization").GetProperty("woodBudget").GetInt32() == 10 &&
            OrderMatchesActiveLocalPlan(), "the natural two-part order installs a local plan without a model host");
        bool OrderMatchesActiveLocalPlan()
        {
            Order("先最多采集十个木材，再制作一把木剑");
            return Equals(localPlanId, Property(tasks, "CurrentGoalId"));
        }
        TickPlan(3);
        var localHarvest = tasks.GetType().GetField("woodCollection", all)!.GetValue(tasks)!;
        Check(localHarvest != null && (int)Property(mining, "Ticks")! > 0 && Swords() == 0,
            "the authorized natural plan starts the existing native chop before crafting");
        var localDrop = DropAt(dropIndex, actor.Center);
        localDrop.stack = 12;
        Call(tasks, "ObserveWoodDrop", localDrop, (Point)localHarvest!.GetType().GetField("tree", all)!.GetValue(localHarvest)!);
        Call(actor, "PickupItem", actor.whoAmI, dropIndex, localDrop);
        Call(actor, "PickupItem", actor.whoAmI, dropIndex, localDrop);
        Check(WoodCount(actor) == 7 && localDrop.stack == 5 && ReferenceEquals(Terraria.Main.item[dropIndex], localDrop),
            "the native pickup consumes only the recipe deficit and leaves five in the original ground pile");
        WalkToCraft();
        TickPlan(2);
        var localPlanReceipt = tasks.GetType().GetField("planReceipt", all)!.GetValue(tasks)!;
        var localResult = JsonSerializer.SerializeToElement(Property(localPlanReceipt, "Evidence"));
        Check(actor.Bottom.X > craftStart.X && Swords() == 1 && WoodCount(actor) == 0 &&
            localResult.GetProperty("status").GetString() == "succeeded" &&
            localResult.GetProperty("receipts")[0].GetProperty("skill").GetString() == "collect_wood" &&
            localResult.GetProperty("receipts")[1].GetProperty("skill").GetString() == "craft_item" &&
            localDrop.playerIndexTheItemIsReservedFor == owner.whoAmI,
            "the local plan walks to the workbench after native wood intake and makes exactly one sword");
        Terraria.Main.item[dropIndex] = new Item();
        for (int y = 105; y < 110; y++)
        {
            Tile naturalPlanTree = Terraria.Main.tile[84, y];
            naturalPlanTree.HasTile = false;
        }

        PreparePlanFixture(7);
        Order("最多砍十个木材，然后做一把木剑");
        TickPlan(4);
        localPlanReceipt = tasks.GetType().GetField("planReceipt", all)!.GetValue(tasks)!;
        Check(Swords() == 1 && WoodCount(actor) == 0 && JsonSerializer.SerializeToElement(Property(localPlanReceipt, "Evidence"))
            .GetProperty("receipts")[0].GetProperty("reasonCode").GetString() == "already_supplied",
            "the natural plan uses existing wood before asking the native harvester for more");

        PreparePlanFixture(7);
        PutFeet(craftStart);
        Order("先最多收集十个木材，再制作一把木剑");
        TickPlan(3);
        Check(TaskState().GetProperty("worldWork").GetProperty("kind").GetString() == "recipe_craft",
            "a second natural plan can be stopped while walking to the station");
        Order("停止");
        PutFeet(new Vector2(88 * 16 + 8, 110 * 16));
        Step(40);
        Check(Swords() == 0 && WoodCount(actor) == 7, "stopping the natural compound plan prevents a late craft");

        PreparePlanFixture(3);
        for (int y = 105; y < 110; y++) ConstructionTile(86, y, TileID.Trees);
        ConstructionTile(86, 110, TileID.Grass);
        Order("战前准备 木剑，最多补采4木材，装备");
        TickPlan(4);
        var supplyHarvest = tasks.GetType().GetField("woodCollection", all)!.GetValue(tasks)!;
        Check(supplyHarvest != null && Activity().Contains("额度余 0"), "preparation allocates the wood gap before harvesting");
        SetThreat(26);
        Step();
        Check(Activity().Contains("暂停") && (int)Property(mining, "Ticks")! == 0, "danger suspends preparation gathering");
        threat.active = false;
        Step();
        Step(95);
        TickPlan(3);
        Check(ReferenceEquals(supplyHarvest, tasks.GetType().GetField("woodCollection", all)!.GetValue(tasks)) &&
            (int)Property(mining, "Ticks")! > 0, "preparation resumes the same native harvest after safety");
        var supplyDrop = DropAt(dropIndex, actor.Center);
        Call(tasks, "ObserveWoodDrop", supplyDrop, (Point)supplyHarvest!.GetType().GetField("tree", all)!.GetValue(supplyHarvest)!);
        Call(actor, "PickupItem", actor.whoAmI, dropIndex, supplyDrop);
        Terraria.Main.item[dropIndex] = new Item();
        TickPlan(12);
        Check(Swords() == 1 && actor.HeldItem.type == ItemID.WoodenSword && WoodCount(actor) == 0 &&
            Property(tasks, "CurrentGoalId") == null, "preparation harvest receipt funds one equipped weapon");
        PreparePlanFixture(0);
        var availableDrop = DropAt(dropIndex, actor.Center);
        Order("准备 木材*4，最多补采4木材");
        Step();
        Call(actor, "PickupItem", actor.whoAmI, dropIndex, availableDrop);
        Terraria.Main.item[dropIndex] = new Item();
        TickPlan(6);
        Check(WoodCount(actor) == 4 && Property(tasks, "CurrentGoalId") == null &&
            (int)Property(mining, "Ticks")! == 0, "nearby whole pickup fills wood target without chopping");

        PreparePlanFixture(7);
        Order("准备 木剑、木弓，最多补采10木材");
        TickPlan(7);
        Check(Swords() == 1 && Activity().Contains("额度余 0"), "first product retained while the next gap is allocated");
        Order("准备 木剑，只用备料");
        TickPlan(6);
        Check(Swords() == 1 && (int)Property(mining, "Ticks")! == 0 && Property(tasks, "CurrentGoalId") == null,
            "replacing the plan retains its first commit and stops the harvest child");

        PreparePlanFixture(3);
        Order("plan craft 24 1 8");
        var materialPlan = Poll();
        var harvestDraft = ReadPlan(materialPlan);
        Check(Accepted(Propose(materialPlan, harvestDraft, NewSubmission(), Collect(4), Craft())),
            "the same planner accepts a native collection step before crafting for a real deficit");
        TickPlan(3);
        var planHarvest = tasks.GetType().GetField("woodCollection", all)!.GetValue(tasks)!;
        var activeHarvest = ReadPlan(materialPlan);
        var planWoodReceipt = JsonSerializer.SerializeToElement(Property(planHarvest, "Outcome"));
        Check(activeHarvest.GetProperty("taskId").GetString() == planWoodReceipt.GetProperty("id").GetString() &&
            !Equals(activeHarvest.GetProperty("taskId").GetString(), Property(tasks, "CurrentGoalId")) &&
            (int)Property(mining, "Ticks")! > 0,
            "native collection owns a distinct child task while its parent retains the active goal");
        var planDrop = DropAt(dropIndex, actor.Center);
        Call(tasks, "ObserveWoodDrop", planDrop, (Point)planHarvest.GetType().GetField("tree", all)!.GetValue(planHarvest)!);
        Call(actor, "PickupItem", actor.whoAmI, dropIndex, planDrop);
        Terraria.Main.item[dropIndex] = new Item();
        TickPlan(4);
        Check(ReadPlan(materialPlan).GetProperty("status").GetString() == "succeeded" &&
            Swords() == 1 && WoodCount(actor) == 0 && ReadPlan(materialPlan).GetProperty("receipts").GetArrayLength() == 2,
            "native harvest and craft advance locally in sequence without another model response");

        PreparePlanFixture(3);
        Order("plan wood 7 4");
        var lootPlan = Poll();
        const int firstPlanDrop = 181, secondPlanDrop = 182;
        JsonElement PlanDrops() => Skill("query_nearby_items", lootPlan, new { }).GetProperty("data").GetProperty("items");
        DropAt(firstPlanDrop, actor.Center).stack = 2;
        DropAt(secondPlanDrop, actor.Center + new Vector2(22, 0)).stack = 2;
        string[] refs = PlanDrops().EnumerateArray().Where(i => i.GetProperty("matchesAuthorization").GetBoolean()).Take(2)
            .Select(i => i.GetProperty("target_id").GetString()!).ToArray();
        var lootDraft = ReadPlan(lootPlan);
        Check(!AcceptsLegacyDuringPlan(lootPlan) &&
            Accepted(Propose(lootPlan, lootDraft, NewSubmission(), Pick(refs[0]), Pick(refs[1]))),
            "wood stock plans can contain multiple authorized pickup steps and block model raw input");
        bool AcceptsLegacyDuringPlan(JsonElement g) => Accepted(Pipe("/tpa right 1", g));
        Terraria.Main.item[firstPlanDrop] = new Item();
        Step();
        var replanning = ReadPlan(lootPlan);
        Check(replanning.GetProperty("status").GetString() == "replanning" &&
            replanning.GetProperty("reasonCode").GetString() == "stale_target" &&
            replanning.GetProperty("woodRemaining").GetInt32() == 4,
            "a lost drop requires a bounded replan before any wood budget is spent");
        DropAt(firstPlanDrop, actor.Center).stack = 2;
        refs = PlanDrops().EnumerateArray().Where(i => i.GetProperty("matchesAuthorization").GetBoolean()).Take(2)
            .Select(i => i.GetProperty("target_id").GetString()!).ToArray();
        Check(Accepted(Propose(lootPlan, replanning, NewSubmission(), Pick(refs[0]), Pick(refs[1]))) &&
            !Accepted(Propose(lootPlan, replanning, NewSubmission(), Pick(refs[1]))),
            "updating a plan versions the suffix and rejects delayed writes from its older version");
        Step();
        Call(actor, "PickupItem", actor.whoAmI, firstPlanDrop, Terraria.Main.item[firstPlanDrop]);
        Terraria.Main.item[firstPlanDrop] = new Item();
        Step();
        Call(actor, "PickupItem", actor.whoAmI, secondPlanDrop, Terraria.Main.item[secondPlanDrop]);
        Terraria.Main.item[secondPlanDrop] = new Item();
        TickPlan(2);
        var lootResult = ReadPlan(lootPlan);
        var lootReceipts = lootResult.GetProperty("receipts");
        Check(lootResult.GetProperty("status").GetString() == "succeeded" && WoodCount(actor) == 7 &&
            lootReceipts.GetArrayLength() == 3 && lootReceipts[1].GetProperty("taskId").GetString() !=
            lootReceipts[2].GetProperty("taskId").GetString() && lootResult.GetProperty("woodRemaining").GetInt32() == 0,
            "replanned pickup steps settle with separate IDs and preserve cumulative budget");

        PreparePlanFixture(0);
        Order("plan wood 8 8");
        var cancelledPlan = Poll();
        var cancellationDraft = ReadPlan(cancelledPlan);
        Check(Accepted(Propose(cancelledPlan, cancellationDraft, NewSubmission(), Collect(4), Collect(4))),
            "a valid plan can repeat a bounded collection skill");
        Step();
        Order("停止");
        Step();
        Check(ReadPlan(cancelledPlan).GetProperty("status").GetString() == "cancelled" &&
            !Accepted(Propose(cancelledPlan, cancellationDraft, NewSubmission(), Collect(4))) &&
            Property(tasks, "CurrentGoalId") == null && (int)Property(mining, "Ticks")! == 0,
            "player stop cancels the running child and a late proposal cannot restore it");

        PreparePlanFixture(3);
        Order("plan craft 24 1 8");
        var partialPlan = Poll();
        Check(Accepted(Propose(partialPlan, ReadPlan(partialPlan), NewSubmission(), Collect(4), Craft())),
            "a planned harvest can observe a partial supply before crafting");
        TickPlan(3);
        var partialHarvest = tasks.GetType().GetField("woodCollection", all)!.GetValue(tasks)!;
        var part = DropAt(dropIndex, actor.Center);
        part.stack = 2;
        Call(tasks, "ObserveWoodDrop", part, (Point)partialHarvest.GetType().GetField("tree", all)!.GetValue(partialHarvest)!);
        Call(actor, "PickupItem", actor.whoAmI, dropIndex, part);
        Terraria.Main.item[dropIndex] = new Item();
        Step(7300);
        var partialReceipt = ReadPlan(partialPlan);
        Check(partialReceipt.GetProperty("status").GetString() == "replanning" &&
            partialReceipt.GetProperty("receipts")[0].GetProperty("status").GetString() == "partial" &&
            partialReceipt.GetProperty("woodRemaining").GetInt32() == 4 && WoodCount(actor) == 5 && Swords() == 0,
            "a partial acquisition survives replanning without resetting the budget or committing the recipe");
        Order("停止");
        Check(WoodCount(actor) == 5, "cancelling a partial plan leaves the acquired resources in the real inventory");

        PreparePlanFixture(7);
        Order("plan craft 24 1 0");
        var missingStation = Poll();
        var stationDraft = ReadPlan(missingStation);
        for (int x = 90; x <= 93; x++) { Tile tile = Terraria.Main.tile[x, 109]; tile.HasTile = false; }
        bool admittedWithoutStation = Accepted(Propose(missingStation, stationDraft, NewSubmission(), Craft()));
        Step();
        var stationReceipt = ReadPlan(missingStation);
        Check(admittedWithoutStation && stationReceipt.GetProperty("status").GetString() == "replanning" &&
            stationReceipt.GetProperty("reasonCode").GetString() == "missing_station" && WoodCount(actor) == 7 && Swords() == 0,
            "a facility disappearing after observation cannot bypass the native station check");

        PreparePlanFixture(0);
        Order("plan wood 8 4");
        var exhaustedPlan = Poll();
        for (int i = 0; i < 3; i++)
        {
            Propose(exhaustedPlan, ReadPlan(exhaustedPlan), NewSubmission());
            Step();
        }
        var limit = ReadPlan(exhaustedPlan);
        Check(limit.GetProperty("status").GetString() == "failed" && limit.GetProperty("reasonCode").GetString() == "replan_limit" &&
            Property(tasks, "CurrentGoalId") == null && !actor.controlUseItem,
            "the third unsuccessful version ends the goal without extending its lifetime");

        Order("plan wood 8 8");
        var disconnectedPlan = Poll();
        Propose(disconnectedPlan, ReadPlan(disconnectedPlan), NewSubmission(), Collect(8));
        Step();
        Field(lease, "lastHeartbeat", Environment.TickCount64 - 15000);
        Pipe("host-heartbeat");
        Step();
        Check(!Accepted(Pipe("plan-status", disconnectedPlan, extra: new() { ["version"] = 1 })) &&
            Property(tasks, "CurrentGoalId") == null && (int)Property(mining, "Ticks")! == 0,
            "reconnecting cannot reuse an expired plan lease or its active input");

        Order("plan wood 8 8");
        var priorWorld = Poll();
        var oldDraft = ReadPlan(priorWorld);
        Call(world, "OnWorldLoad");
        Step();
        Check(!Accepted(Propose(priorWorld, oldDraft, NewSubmission(), Collect(8))) &&
            Property(tasks, "LatestGoalId") == null, "world changes invalidate a pending plan and its observation");

        for (int x = 78; x <= 110; x++)
        {
            ConstructionTile(x, 110, TileID.Grass);
            for (int y = 106; y < 110; y++) { Tile tile = Terraria.Main.tile[x, y]; tile.HasTile = false; }
        }
        void SetThreat(float dx)
        {
            Terraria.Main.npc[1] = threat;
            threat.active = true;
            threat.life = 50;
            threat.damage = 7;
            threat.position = actor.Center + new Vector2(dx, 0) - threat.Size / 2;
            threat.velocity = Vector2.Zero;
        }
        JsonElement Decision() => TaskState().GetProperty("decision").GetProperty("selection");
        PreparePlanFixture(0);
        owner.position = actor.position - new Vector2(64, 0);
        var arrowRisk = new Projectile { whoAmI = 12 };
        arrowRisk.SetDefaults(ProjectileID.WoodenArrowHostile);
        arrowRisk.active = true;
        arrowRisk.damage = 45;
        arrowRisk.Center = actor.Center + new Vector2(108, 0);
        arrowRisk.velocity = new Vector2(9, 0);
        Terraria.Main.projectile[12] = arrowRisk;
        Order("跟随我");
        Step();
        Check(!TaskState().GetProperty("decision").GetProperty("incomingShot").GetBoolean(),
            "16D a departing arrow does not interrupt follow");
        Order("停止");
        actor.velocity = Vector2.Zero;
        actor.gravity = 0.4f;
        actor.releaseJump = true;
        actor.controlJump = false;
        Player.jumpHeight = 15;
        Player.jumpSpeed = 5.01f;
        Call(actor, "JumpMovement");
        arrowRisk.velocity.X = -9;
        arrowRisk.ai[0] = 19;
        Vector2 arrowBefore = arrowRisk.position;
        Order("跟随我");
        Step();
        Check(Decision().GetProperty("behavior").GetString() == "Retreat" && actor.controlJump &&
            arrowRisk.position == arrowBefore && arrowRisk.velocity.Y == 0 && arrowRisk.ai[0] == 19,
            "16D predicted crossing selects a native jump without advancing the hostile arrow");
        Rectangle stationaryHitbox = actor.Hitbox;
        bool standingHit = false, dodgingHit = false;
        for (int frame = 0; frame < 15; frame++)
        {
            if (frame > 0) Step();
            Call(actor, "JumpMovement");
            actor.velocity.Y += actor.gravity;
            actor.velocity = Collision.TileCollision(actor.position, actor.velocity, actor.width, actor.height);
            actor.position += actor.velocity;
            arrowRisk.Update(arrowRisk.whoAmI);
            standingHit |= arrowRisk.Hitbox.Intersects(stationaryHitbox);
            dodgingHit |= arrowRisk.Hitbox.Intersects(actor.Hitbox);
        }
        Check(standingHit && !dodgingHit && arrowRisk.velocity.Y > 0 && actor.Bottom.Y < stationaryHitbox.Bottom,
            $"16D native arrow crosses the original body but misses the jumping player (rise={stationaryHitbox.Bottom - actor.Bottom.Y:F1}, shotY={arrowRisk.velocity.Y:F2})");
        arrowRisk.active = false;
        Order("停止");
        actor.jump = 0;
        actor.releaseJump = true;
        PreparePlanFixture(0);
        owner.position = actor.position - new Vector2(120, 0);
        actor.inventory[1] = new Item(ItemID.WoodenBow);
        actor.inventory[54] = new Item(ItemID.WoodenArrow) { stack = 20 };
        SetThreat(84);
        Order("跟随我");
        Step();
        Check(actor.controlLeft && !actor.controlUseItem && Decision().GetProperty("behavior").GetString() == "Follow" &&
            Decision().GetProperty("fixedPriority").GetString() == "Defend",
            "a low-threat available shot yields to costly separation from the following player");
        SetThreat(26);
        Step();
        Check(!actor.controlLeft && actor.controlUseItem && Decision().GetProperty("behavior").GetString() == "Defend",
            "urgent defense preempts following even during the switching hold");
        actor.itemAnimation = actor.itemTime = 3;
        Step();
        Check(!actor.controlLeft && !actor.controlUseItem && Decision().GetProperty("behavior").GetString() == "NativeAction",
            "native animation and cooldown retain control without another item press");
        actor.itemAnimation = actor.itemTime = 0;
        Order("停手");
        Step();
        Check(!actor.controlUseItem && !Decision().GetProperty("candidates")[1].GetProperty("Allowed").GetBoolean(),
            "the player's no-attack instruction excludes defense regardless of urgency");
        Order("允许攻击");
        threat.active = false;

        var localPolicy = New("LocalDecision");
        var candidateType = asm.GetType("TerrariaPlayerAgent.Common.BehaviorCandidate")!;
        var choiceType = asm.GetType("TerrariaPlayerAgent.Common.LocalBehavior")!;
        object Candidate(string name, int score, bool allowed = true, bool urgent = false) =>
            Activator.CreateInstance(candidateType, Enum.Parse(choiceType, name), score, "fixture", allowed, urgent)!;
        string? SelectAt(ulong tick, int defense, bool urgent = false) => Call(localPolicy, "Choose",
            Candidate("Follow", 40), Candidate("Defend", defense, true, urgent), Candidate("Retreat", 0, false), tick)?.ToString();
        Check(SelectAt(100, 38) == "Follow" && SelectAt(103, 44) == "Follow" && SelectAt(119, 44) == "Defend",
            "close ordinary candidates keep the incumbent only during the finite hold window");
        Check(SelectAt(122, 1) == "Follow" && SelectAt(123, 1, true) == "Defend",
            "an emergency interrupts a newly chosen ordinary behavior even at a lower numeric score");

        PreparePlanFixture(0);
        owner.position = actor.position - new Vector2(64, 0);
        actor.inventory[0] = new Item();
        SetThreat(26);
        Order("跟随我");
        Step();
        Check(actor.controlLeft && !actor.controlUseItem && TaskState().GetProperty("inputOwner").GetString() == "retreat",
            "with no legal weapon a nearby threat can trigger one bounded ground retreat");
        Order("停止");
        Step();
        Check(!actor.controlLeft && !actor.controlRight && !actor.controlUseItem,
            "stopping a retreat does not restore the previous follow route");
        threat.active = false;

        PreparePlanFixture(0);
        actor.lavaWet = true;
        actor.lavaImmune = false;
        Order("plan wood 8 8");
        var lavaPlan = Poll();
        Propose(lavaPlan, ReadPlan(lavaPlan), NewSubmission(), Collect(8));
        Step();
        Step(180);
        var lavaResult = ReadPlan(lavaPlan);
        Check(lavaResult.GetProperty("status").GetString() == "failed" &&
            lavaResult.GetProperty("reasonCode").GetString() == "environment_unsupported" && WoodCount(actor) == 0,
            "unhandled environmental danger ends a plan within the safety window without a fake escape");
        actor.lavaWet = false;

        PreparePlanFixture(0);
        actor.inventory[1] = new Item(ItemID.WoodenSword);
        for (int y = 105; y < 110; y++) ConstructionTile(86, y, TileID.Trees);
        Order("plan wood 8 8");
        var interruptedPlan = Poll();
        Propose(interruptedPlan, ReadPlan(interruptedPlan), NewSubmission(), Collect(8));
        TickPlan(3);
        string? plannedHarvestId = ReadPlan(interruptedPlan).GetProperty("taskId").GetString();
        SetThreat(26);
        Step();
        var underThreat = ReadPlan(interruptedPlan);
        Check(underThreat.GetProperty("status").GetString() == "paused" &&
            underThreat.GetProperty("taskId").GetString() == plannedHarvestId &&
            (int)Property(mining, "Ticks")! == 0 && actor.controlUseItem && Decision().GetProperty("behavior").GetString() == "Defend",
            "danger releases the plan child's tool input for defense while preserving its identity");
        threat.active = false;
        Step();
        Step(62);
        SetThreat(26);
        Step();
        threat.active = false;
        Step();
        Step(89);
        Check(ReadPlan(interruptedPlan).GetProperty("status").GetString() == "paused" &&
            (int)Property(mining, "Ticks")! == 0, "a second threat renews the window before the plan can regain the tool");
        Step();
        TickPlan(3);
        var resumedPlan = ReadPlan(interruptedPlan);
        Check(resumedPlan.GetProperty("status").GetString() == "executing" &&
            resumedPlan.GetProperty("taskId").GetString() == plannedHarvestId &&
            (int)Property(mining, "Ticks")! > 0 && TaskState().GetProperty("inputOwner").GetString() == "local_task",
            $"after the safety window the same version and native child regain the tool ({resumedPlan}, mining={Property(mining, "Ticks")})");
        Order("停止");

    }
}
