using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace TerrariaPlayerAgent.GameplaySelfCheck;

internal sealed partial class GameplayFixture
{
    internal void RunPickupHarvest()
    {
        const int groundRow = 111, testColumn = 103;
        for (int x = testColumn - 2; x <= testColumn + 2; x++) ConstructionTile(x, groundRow, TileID.Dirt);
        Vector2 groundFeet = new(testColumn * 16 + 8, groundRow * 16);
        PutFeet(groundFeet);
        int chosenDrop = 175;
        Item DropAt(int slot, Vector2 position) => Terraria.Main.item[slot] = new Item(ItemID.Wood) { active = true, stack = 4,
            position = position, width = 12, height = 12, playerIndexTheItemIsReservedFor = actor.whoAmI };
        Tile halfBrick = Terraria.Main.tile[testColumn + 1, groundRow - 1];
        halfBrick.HasTile = true;
        halfBrick.TileType = TileID.Dirt;
        halfBrick.IsHalfBlock = true;
        Vector2 raisedFeet = groundFeet + new Vector2(16, -8);
        DropAt(chosenDrop, raisedFeet + new Vector2(-6, -12));
        var countPickup = asm.GetType("TerrariaPlayerAgent.Common.MultiplayerPickup")!.GetMethod("Count", all)!;
        int WoodCount(Player player) => (int)countPickup.Invoke(null, [player, ItemID.Wood])!;

        const int pickupRow = 76, pickupBench = 100;
        for (int x = 87; x <= 113; x++) ConstructionTile(x, pickupRow, TileID.Dirt);
        Vector2 pickupStart = new(pickupBench * 16 - 100, pickupRow * 16);
        var oldMovement = (actor.maxRunSpeed, actor.accRunSpeed, actor.runAcceleration, actor.runSlowdown);
        void ResetPickupRun()
        {
            Order("停止");
            PutFeet(pickupStart);
            actor.velocity = Vector2.Zero;
            actor.maxRunSpeed = actor.accRunSpeed = 3;
            actor.runAcceleration = 0.08f;
            actor.runSlowdown = 0.2f;
            actor.itemAnimation = actor.itemTime = 0;
        }
        Item GroundWood(float x) => DropAt(chosenDrop, new Vector2(pickupStart.X + x - 6, pickupStart.Y - 12));
        bool DriveNativePickup(Item drop)
        {
            bool jumped = false;
            for (int i = 0; i < 160 && TaskState().GetProperty("worldWork").ValueKind != JsonValueKind.Null; i++)
            {
                Step();
                jumped |= actor.controlJump;
                Call(actor, "JumpMovement");
                Call(actor, "HorizontalMovement");
                actor.velocity.Y += actor.gravity;
                Call(actor, "DryCollision", false, false);
                Call(actor, "SlopingCollision", false, false);
                Call(actor, "GrabItems", actor.whoAmI);
                if (drop.active && ReferenceEquals(drop, Terraria.Main.item[chosenDrop])) drop.UpdateItem(chosenDrop);
            }
            return jumped;
        }
        ResetPickupRun();
        Item leftWood = GroundWood(-48);
        Item rightWood = DropAt(chosenDrop + 1, new Vector2(pickupStart.X + 42, pickupStart.Y - 12));
        rightWood.stack = 6;
        Check(Goal("帮我把左边那堆木材捡起来", out string spokenPickup) is true &&
            TaskState().GetProperty("pickup").GetProperty("slot").GetInt32() == chosenDrop,
            $"spoken direction uniquely selects the left pile ({spokenPickup})");
        Order("停止");
        Check(Goal("捡木材", out string whichPile) is false &&
            whichPile.Contains("第1堆") && whichPile.Contains("第2堆") && whichPile.Contains("左") && whichPile.Contains("右"),
            $"an ambiguous request lists directly answerable piles ({whichPile})");
        Order("第2堆");
        Check(TaskState().GetProperty("pickup").GetProperty("slot").GetInt32() == chosenDrop + 1,
            "a short clarification binds only the selected ground item");
        int beforeClarifiedPickup = WoodCount(actor);
        rightWood.position = actor.position;
        Call(actor, "GrabItems", actor.whoAmI);
        Step();
        Check(WoodCount(actor) == beforeClarifiedPickup + 6 && leftWood.active && leftWood.stack == 4,
            "native pickup credits only the chosen pile and leaves the other one in place");
        DropAt(chosenDrop + 1, new Vector2(pickupStart.X + 42, pickupStart.Y - 12));
        Check(Goal("捡木材", out _) is false, "a new ambiguity takes a fresh observation");
        var newDrop = DropAt(chosenDrop + 1, new Vector2(pickupStart.X + 42, pickupStart.Y - 12));
        Check(Goal("第2堆", out _) is false && newDrop.active && TaskState().GetProperty("worldWork").ValueKind == JsonValueKind.Null,
            "the answer cannot authorize a replacement item in the same ground slot");
        Check(Goal("捡木材", out _) is false, "the replaced pile can appear in a new clarification");
        Order("停止");
        Check(Goal("第2堆", out _) is false && newDrop.active, "stopping invalidates the pending choice");
        Check(Goal("捡木材", out _) is false, "ambiguous pickup can be asked again after a stop");
        Step(1800);
        Check(Goal("第2堆", out _) is false && newDrop.active, "expired clarification cannot start a pickup");
        Terraria.Main.item[chosenDrop + 1] = new Item();

        ResetPickupRun();
        ConstructionTile(pickupBench, pickupRow - 1, TileID.WorkBenches);
        ConstructionTile(pickupBench + 1, pickupRow - 1, TileID.WorkBenches);
        Item shiftedWood = GroundWood(124);
        Order("拾取木材");
        Step();
        shiftedWood.position.X += 20;
        Step();
        var shiftedPickup = TaskState().GetProperty("pickup");
        Check(shiftedPickup.GetProperty("approaches").GetInt32() == 1,
            $"a small shift out from beneath the bench stays on the same ground approach ({shiftedPickup})");

        ResetPickupRun();
        Item bait = GroundWood(100);
        int woodBeforeWalk = WoodCount(actor);
        Order("拾取木材");
        bool jumpedForWood = DriveNativePickup(bait);
        var walkedPickup = TaskState().GetProperty("lastWorldWork");
        Check(WoodCount(actor) == woodBeforeWalk + 4 && !jumpedForWood &&
            walkedPickup.GetProperty("evidence").GetProperty("approaches").GetInt32() == 1,
            $"ground wood beneath a workbench is picked up with one walking approach (jumped={jumpedForWood}, {walkedPickup})");
        Tile firstBench = Terraria.Main.tile[pickupBench, pickupRow - 1];
        Tile secondBench = Terraria.Main.tile[pickupBench + 1, pickupRow - 1];
        firstBench.HasTile = secondBench.HasTile = false;

        ResetPickupRun();
        Item driftingWood = GroundWood(188);
        int woodBeforeDrift = WoodCount(actor);
        Order("拾取木材");
        Step();
        driftingWood.position.X += 12;
        DriveNativePickup(driftingWood);
        var edgePickup = TaskState().GetProperty("lastWorldWork");
        Check(WoodCount(actor) == woodBeforeDrift + 4 &&
            edgePickup.GetProperty("reasonCode").GetString() == "pickup_confirmed",
            $"a small drift past the discovery boundary preserves pickup of the same drop ({edgePickup})");

        ResetPickupRun();
        Item escapedWood = GroundWood(188);
        Order("拾取木材");
        Step();
        escapedWood.position.X += 80;
        Step();
        Check(TaskState().GetProperty("lastWorldWork").GetProperty("reasonCode").GetString() == "drop_out_of_range",
            "the accepted drop still fails if it moves outside the bounded local approach");
        Order("停止");
        (actor.maxRunSpeed, actor.accRunSpeed, actor.runAcceleration, actor.runSlowdown) = oldMovement;
        for (int x = 87; x <= 113; x++)
        {
            Tile pickupFloor = Terraria.Main.tile[x, pickupRow];
            pickupFloor.HasTile = false;
        }
        PutFeet(groundFeet);
        actor.velocity = Vector2.Zero;
        DropAt(chosenDrop, raisedFeet + new Vector2(-6, -12));

        int beforeGrab = WoodCount(actor);
        actor.itemAnimation = actor.itemTime = 0;
        Order($"拾取 #{chosenDrop}");
        Step();
        Check(TaskState().GetProperty("worldWork").GetProperty("kind").GetString() == "pickup" &&
            TaskState().GetProperty("pickup").GetProperty("received").GetInt32() == 0,
            "raised loot starts the shared lifecycle without credit before a native pickup");
        PutFeet(raisedFeet);
        Call(actor, "GrabItems", actor.whoAmI);
        Order("停止");
        var collectedDrop = TaskState().GetProperty("lastWorldWork");
        Check(WoodCount(actor) == beforeGrab + 4 && collectedDrop.GetProperty("status").GetString() == "succeeded" &&
            collectedDrop.GetProperty("evidence").GetProperty("received").GetInt32() == 4,
            "native grab on a half-brick confirms the transfer even when stop arrives before the next task update");

        DropAt(chosenDrop, actor.Center);
        Order($"拾取 #{chosenDrop}");
        DropAt(chosenDrop, actor.Center);
        Step();
        Check(TaskState().GetProperty("lastWorldWork").GetProperty("reasonCode").GetString() == "drop_changed" &&
            WoodCount(actor) == beforeGrab + 4, "a reused drop slot with the same item type cannot inherit an order");

        var contestedLoot = DropAt(chosenDrop, actor.Center);
        int humanWood = WoodCount(owner);
        Order($"拾取 #{chosenDrop}");
        Terraria.Main.item[chosenDrop] = (Item)Call(owner, "PickupItem", owner.whoAmI, chosenDrop, contestedLoot)!;
        Step();
        Check(WoodCount(owner) == humanWood + 4 && WoodCount(actor) == beforeGrab + 4 &&
            TaskState().GetProperty("lastWorldWork").GetProperty("evidence").GetProperty("received").GetInt32() == 0,
            "a human pickup never supplies AI progress");

        var relocatedLoot = DropAt(chosenDrop, actor.Center);
        Order($"拾取 #{chosenDrop}");
        Step();
        relocatedLoot.position.X -= 36;
        Step();
        Check(TaskState().GetProperty("pickup").GetProperty("approaches").GetInt32() == 2,
            "the same relocated drop is replanned within the original order");
        Order("等候");
        relocatedLoot.position = actor.Center;
        Call(actor, "GrabItems", actor.whoAmI);
        Check(TaskState().GetProperty("lastWorldWork").GetProperty("status").GetString() == "cancelled" &&
            TaskState().GetProperty("lastWorldWork").GetProperty("evidence").GetProperty("received").GetInt32() == 0,
            "natural loot after replacement cannot change the cancelled pickup result");

        var inventoryBeforeFull = (Item[])actor.inventory.Clone();
        for (int i = 0; i < 50; i++) actor.inventory[i] = new Item(ItemID.StoneBlock) { stack = 9999 };
        DropAt(chosenDrop, actor.Center);
        Order($"拾取 #{chosenDrop}");
        Step();
        Check(TaskState().GetProperty("lastWorldWork").GetProperty("reasonCode").GetString() == "inventory_full" &&
            Terraria.Main.item[chosenDrop].stack == 4, "full inventory leaves the drop intact");
        Array.Copy(inventoryBeforeFull, actor.inventory, actor.inventory.Length);

        PutFeet(groundFeet);
        Terraria.Main.item[chosenDrop].position = actor.Center;
        Terraria.Main.npc[1] = threat;
        threat.active = true;
        threat.life = 50;
        threat.damage = 7;
        threat.position = actor.Center - threat.Size / 2;
        threat.velocity = Vector2.Zero;
        Order($"拾取 #{chosenDrop}");
        Step();
        var threatenedPickup = TaskState().GetProperty("lastWorldWork");
        Check(threatenedPickup.GetProperty("reasonCode").GetString() == "hostile" &&
            Terraria.Main.item[chosenDrop].stack == 4, "impending contact ends pickup without silently resuming after defense");
        threat.active = false;
        Terraria.Main.item[chosenDrop] = new Item();
        Order("停止");
        PutFeet(groundFeet);

        Pipe("host-heartbeat");
        Order("跟随我");
        Order("让模型拾取木材");
        var delegatedPickup = Poll();
        var catalog = Pipe("skill-list", delegatedPickup, extra: new() { ["version"] = 1 });
        Check(Accepted(catalog) && catalog.GetProperty("skills").EnumerateArray().Count(entry =>
            entry.GetProperty("allowed").GetBoolean() && entry.GetProperty("mode").GetString() != "read") == 1 &&
            delegatedPickup.GetProperty("pickupItemType").GetInt32() == ItemID.Wood,
            "skill discovery exposes only the write operation scoped to the player goal");
        Check(!Accepted(Pipe("skill-list", delegatedPickup, extra: new() { ["version"] = 2 })) &&
            !Accepted(Skill("unknown", delegatedPickup, new { })) &&
            !Accepted(Skill("query_recipe", delegatedPickup, new { item_id = true })) &&
            !Accepted(Skill("query_recipe", delegatedPickup, new { item_id = int.MaxValue })) &&
            !Accepted(Skill("query_state", delegatedPickup, new { extra = true })) &&
            !Accepted(Skill("craft_item", delegatedPickup, new { item_id = ItemID.WoodenSword, quantity = 1 })),
            "unsupported versions, unknown skills, malformed arguments and unauthorized writes are refused");
        Check(Accepted(Skill("query_state", delegatedPickup, new { })) &&
            Accepted(Skill("query_inventory", delegatedPickup, new { })) &&
            Accepted(Skill("query_recipe", delegatedPickup, new { item_id = ItemID.WoodenSword })) &&
            !Skill("query_facilities", delegatedPickup, new { }).GetProperty("data").GetRawText().Contains("stock") &&
            Activity().Contains("跟随"), "structured reads preserve local work and do not disclose chest contents");

        JsonElement ObserveDrops() => Skill("query_nearby_items", delegatedPickup, new { }).GetProperty("data");
        for (int i = 0; i < 12; i++)
            Terraria.Main.item[chosenDrop + 1 + i] = new Item(ItemID.Gel) { stack = 2, active = true, position = actor.Center };
        var emptyObservation = ObserveDrops();
        Check(!emptyObservation.GetProperty("hasAuthorizedDrop").GetBoolean() &&
            emptyObservation.GetProperty("items").GetArrayLength() == 12 && Activity().Contains("跟随"),
            "a full list of unrelated drops still proves absence without taking over follow");
        Check(Accepted(Pipe("goal-result", delegatedPickup, "failed", new() { ["summary"] = "附近没有找到掉落的木材。" })) &&
            Activity().Contains("跟随") && TaskState().GetProperty("worldWork").ValueKind == JsonValueKind.Null,
            "a non-applied pickup report closes only the pending goal and preserves follow");
        Order("让模型拾取木材");
        delegatedPickup = Poll();
        JsonElement pickupState = Pipe("status", delegatedPickup).GetProperty("state");
        Check(delegatedPickup.TryGetProperty("actorSlot", out JsonElement pickupActorSlot) &&
            pickupActorSlot.GetInt32() == pickupState.GetProperty("actor").GetProperty("slot").GetInt32() &&
            delegatedPickup.GetProperty("actorGeneration").GetInt32() == pickupState.GetProperty("actor").GetProperty("generation").GetInt32() &&
            delegatedPickup.GetProperty("stopRevision").GetInt64() == pickupState.GetProperty("stopRevision").GetInt64(),
            "the built-in host can match the delegated pickup poll to the real server status before asking the model");
        DropAt(chosenDrop, actor.Center + new Vector2(24, 0));
        var boundedObservation = ObserveDrops();
        Check(boundedObservation.GetProperty("hasAuthorizedDrop").GetBoolean() &&
            boundedObservation.GetProperty("items").EnumerateArray().All(item => item.GetProperty("type").GetInt32() != ItemID.Wood),
            "an authorized drop beyond the twelve references still counts as present");
        for (int i = 1; i < 12; i++) Terraria.Main.item[chosenDrop + 1 + i] = new Item();
        Terraria.Main.item[chosenDrop + 1] = new Item(ItemID.Gel) { stack = 2, active = true, position = actor.Center };
        JsonElement Nearby() => Skill("query_nearby_items", delegatedPickup, new { }).GetProperty("data").GetProperty("items");
        string Target(JsonElement list, int type) => list.EnumerateArray().First(item => item.GetProperty("type").GetInt32() == type)
            .GetProperty("target_id").GetString()!;
        var nearby = Nearby();
        string staleTarget = Target(nearby, ItemID.Wood);
        Check(Skill("pickup_item", delegatedPickup, new { target_id = Target(nearby, ItemID.Gel) })
            .GetProperty("reasonCode").GetString() == "not_authorized", "an observed drop cannot expand pickup authorization");
        DropAt(chosenDrop, actor.Center);
        Check(Skill("pickup_item", delegatedPickup, new { target_id = staleTarget }).GetProperty("reasonCode").GetString() == "stale_target",
            "server references reject a new object reusing the same slot and type");
        string expiredTarget = Target(Nearby(), ItemID.Wood);
        Step(1800);
        Check(Skill("pickup_item", delegatedPickup, new { target_id = expiredTarget }).GetProperty("reasonCode").GetString() == "stale_target",
            "an expired reference is rejected even while the same object still exists");
        string authorizedTarget = Target(Nearby(), ItemID.Wood);
        int pickupBalance = WoodCount(actor);
        var acceptedPickup = Skill("pickup_item", delegatedPickup, new { target_id = authorizedTarget });
        Check(Accepted(acceptedPickup) && acceptedPickup.GetProperty("task").GetProperty("status").GetString() == "accepted" &&
            Accepted(Skill("pickup_item", delegatedPickup, new { target_id = authorizedTarget })) &&
            !Accepted(Pipe("goal-result", delegatedPickup, "succeeded")) && WoodCount(actor) == pickupBalance,
            "a repeated pickup start returns acceptance without another task or a fabricated commit");
        Call(actor, "GrabItems", actor.whoAmI);
        Order("停止");
        var settledPickup = SkillTask("skill-status", delegatedPickup).GetProperty("task");
        Check(settledPickup.GetProperty("status").GetString() == "succeeded" &&
            settledPickup.GetProperty("evidence").GetProperty("received").GetInt32() == 4 && WoodCount(actor) == pickupBalance + 4 &&
            Accepted(SkillTask("skill-cancel", delegatedPickup)) &&
            !Accepted(Skill("pickup_item", delegatedPickup, new { target_id = authorizedTarget })),
            "a player stop after native entry leaves the exact pickup receipt and rejects write replay");
        Field(lease, "lastHeartbeat", Environment.TickCount64 - 15000);
        Check(Accepted(Pipe("host-heartbeat")) && !Accepted(SkillTask("skill-status", delegatedPickup)),
            "a renewed host with identical session text cannot retrieve old structured receipts");
        Terraria.Main.item[chosenDrop + 1] = new Item();

        var requestType = asm.GetType("TerrariaPlayerAgent.Common.CraftingRequest")!;
        int[] ResolveItem(string name) => (int[])requestType.GetMethod("ResolveItem", all)!.Invoke(null, [name])!;
        var surfaceType = asm.GetType("TerrariaPlayerAgent.Common.SurfaceMining")!;
        object? Ore(string text) => surfaceType.GetMethod("Parse", all)!.Invoke(null, [text, new Point(testColumn, groundRow)]);
        object? iron = Ore("挖铁矿石");
        var pickups = asm.GetType("TerrariaPlayerAgent.Common.MultiplayerPickup")!;
        int raisedDropIndex = 174;
        Terraria.Main.item[raisedDropIndex] = new Item(ItemID.Wood) { active = true, stack = 4,
            position = actor.Center + new Vector2(170, -20) };
        int pickup = (int)pickups.GetMethod("Resolve", all)!.Invoke(null, [actor, "捡起地上的木材", null, null])!;
        Check(ResolveItem("次级治疗药水") is [ItemID.LesserHealingPotion] &&
            ResolveItem("生命水晶") is [ItemID.LifeCrystal] &&
            iron != null && (int)Property(iron, "ItemType")! == ItemID.IronOre && pickup == raisedDropIndex,
            $"Chinese survival and ore names resolve against native item IDs and nearby wood is found (pickup={pickup})");

        TerrainTestSideOre();
        void TerrainTestSideOre()
        {
            Terraria.Main.worldSurface = groundRow;
            Terraria.Main.tileSolid[TileID.Iron] = true;
            Tile ore = Terraria.Main.tile[testColumn + 5, groundRow];
            ore.TileType = TileID.Iron;
            ore.HasTile = true;
            ore.WallType = WallID.DirtUnsafe;
            Tile cap = Terraria.Main.tile[testColumn + 5, groundRow - 1];
            cap.TileType = TileID.Stone;
            cap.HasTile = true;
            Check((bool)Call(iron!, "Allows", testColumn + 5, groundRow)!,
                "a side-exposed iron vein under stone with a natural dirt wall is a mining candidate");
            ore.RedWire = true;
            Check(!(bool)Call(iron!, "Allows", testColumn + 5, groundRow)!,
                "mining still protects wired terrain");
        }

        // Use the public collection order and the installed ItemCheck/toolTime, tile drop and GrabItems paths.
        void ResetHarvest(int tool, int column = 100)
        {
            Order("停止");
            Terraria.Main.tile = (Tilemap)Activator.CreateInstance(typeof(Tilemap), all, null,
                new object[] { (ushort)Terraria.Main.maxTilesX, (ushort)Terraria.Main.maxTilesY }, null)!;
            Terraria.Main.worldSurface = 48;
            Terraria.Main.rockLayer = 90;
            foreach (var enemy in Terraria.Main.npc) enemy.active = false;
            foreach (var projectile in Terraria.Main.projectile) projectile.active = false;
            for (int i = 0; i < Terraria.Main.projectile.Length; i++) Terraria.Main.projectile[i] = new Projectile { whoAmI = i };
        for (int i = 0; i < Terraria.Main.item.Length; i++) Terraria.Main.item[i] = new Item();
            for (int i = 0; i < 58; i++) actor.inventory[i] = new Item();
            actor.inventory[0] = new Item(tool);
            actor.selectedItem = 0;
            actor.itemAnimation = actor.itemTime = actor.reuseDelay = 0;
            Field(actor, "toolTime", 0);
            actor.channel = actor.wet = actor.noBuilding = false;
            actor.releaseUseItem = true;
            actor.pickSpeed = 1;
            actor.releaseJump = true;
            actor.jump = 0;
            actor.gravity = 0.4f;
            actor.velocity = Vector2.Zero;
            PutFeet(MixedFeet(column, 142));
            owner.position = actor.position - new Vector2(48, 0);
            for (int x = column - 12; x <= column + 12; x++) ConstructionTile(x, 142, TileID.Dirt);
        }

        foreach (string hookName in new[] { "HookOnSpawn", "HookOnStack" })
        {
            var hook = itemLoader.GetField(hookName, all)!.GetValue(null)!;
            var perType = (Terraria.ModLoader.GlobalItem[][])hook.GetType().GetField("hookGlobalsByType", all)!.GetValue(hook)!;
            foreach (int type in new[] { ItemID.CobaltOre, ItemID.IronOre, ItemID.BorealWood, ItemID.RichMahogany, ItemID.PalmWood,
                ItemID.Daybloom, ItemID.DaybloomSeeds, ItemID.Mushroom, ItemID.Cactus, ItemID.SandBlock })
                perType[type] = [dropHook];
        }

        (bool Press, bool ToolProjectile, int Attempts) TickHarvest(int count, bool collect = true, bool move = false)
        {
            bool press = false, toolProjectile = false;
            int attempts = 0;
            for (int tick = 0; tick < count; tick++)
            {
                Step();
                press |= actor.controlUseItem;
                if (move) NativeJumpAndCollision();
                Call(actor, "ItemCheck_Inner");
                if (Property(mining, "Result") is "active" or "broken")
                {
                    var snapshot = JsonSerializer.SerializeToElement(Call(mining, "Snapshot"));
                    attempts = Math.Max(attempts, snapshot.GetProperty("attempts").GetInt32());
                }
                foreach (var projectile in Terraria.Main.projectile)
                {
                    if (!projectile.active || projectile.owner != actor.whoAmI) continue;
                    toolProjectile |= projectile.type == actor.HeldItem.shoot;
                    projectile.Update(projectile.whoAmI);
                }
                Call(mining, "PostUpdatePlayers");
                if (!collect) continue;
                // Keep the item instance, stack, reservation and native transfer intact.
                // This fixture has no full world-item physics, so bring nearby drops into grab range.
                for (int index = 0; index < Terraria.Main.maxItems; index++)
                {
                    Item drop = Terraria.Main.item[index];
                    if (!drop.active || Vector2.DistanceSquared(drop.Center, actor.Center) >= 100 * 100) continue;
                    drop.Center = actor.Center;
                    drop.noGrabDelay = 0;
                    drop.FindOwner(index);
                }
                Call(actor, "GrabItems", actor.whoAmI);
            }
            return (press, toolProjectile, attempts);
        }

        ResetHarvest(ItemID.GoldPickaxe);
        EnsureContentSamples(ItemID.IronOre, ItemID.IronBar, ItemID.IronHelmet, ItemID.IronChainmail, ItemID.IronGreaves);
        ConstructionTile(103, 141, TileID.Iron);
        ConstructionTile(104, 141, TileID.Iron);
        Order("找铁矿，最多挖1块");
        var surveyMining = TickHarvest(150);
        Check(surveyMining.Press && Stock(ItemID.IronOre) == 1 && Has(104, 141, TileID.Iron) &&
            Property(tasks, "CurrentGoalId") == null, $"observed ore uses one native pick receipt and leaves neighbor intact: {Activity()} {Stock(ItemID.IronOre)}");
        ResetHarvest(ItemID.GoldPickaxe);
        Check(WorldGen.PlaceObject(97, 141, TileID.Furnaces, mute: true) &&
            WorldGen.PlaceObject(99, 141, TileID.Anvils, mute: true), "exploration fixture installs furnace and anvil");
        actor.inventory[1] = new Item(ItemID.IronHelmet);
        actor.inventory[2] = new Item(ItemID.IronGreaves);
        int chainCost = Terraria.Main.recipe.Take(Recipe.numRecipes).First(r => r.createItem.type == ItemID.IronChainmail)
            .requiredItem[0].stack;
        actor.inventory[3] = new Item(ItemID.IronBar, chainCost - 1);
        actor.inventory[4] = new Item(ItemID.IronOre, 2);
        ConstructionTile(103, 141, TileID.Iron);
        Order("帮我找铁矿并制作铁甲");
        string OfferId()
        {
            var pending = tasks.GetType().GetField("pendingModel", all)!.GetValue(tasks)!;
            return (string)Property(Property(pending, "goal")!, "id")!;
        }
        string explorationOffer = OfferId();
        Check(Property(tasks, "CurrentGoalId") == null && Has(103, 141, TileID.Iron), "ore and armor await one parent consent");
        Order("确认 " + explorationOffer[..8]);
        TickHarvest(240);
        Check(Stock(ItemID.IronChainmail) == 1 && Stock(ItemID.IronHelmet) == 1 && Stock(ItemID.IronGreaves) == 1 &&
            Stock(ItemID.IronBar) == 0 && Stock(ItemID.IronOre) == 0 && Property(tasks, "CurrentGoalId") == null,
            $"surveyed ore funds smelting and missing armor only: {Call(tasks, "DescribeActivity")}");
        ResetHarvest(ItemID.CopperPickaxe);
        EnsureContentSamples(ItemID.IronPickaxe, ItemID.LeadPickaxe, ItemID.Wood);
        Check(WorldGen.PlaceObject(97, 141, TileID.Furnaces, mute: true) &&
            WorldGen.PlaceObject(99, 141, TileID.Anvils, mute: true), "growth furnace and anvil");
        var pickRecipe = Terraria.Main.recipe.Take(Recipe.numRecipes).First(r => r.createItem.type == ItemID.IronPickaxe);
        actor.inventory[1] = new Item(ItemID.IronBar, pickRecipe.requiredItem.Single(i => i.type == ItemID.IronBar).stack - 1);
        actor.inventory[2] = new Item(ItemID.Wood, 10);
        actor.inventory[3] = new Item(ItemID.IronOre, 2);
        ConstructionTile(103, 141, TileID.Iron);
        Check(Goal("优先提升采矿能力", out string grow) is true && grow.Contains("最多采1格") &&
            Property(tasks, "CurrentGoalId") == null, $"growth requests only missing ore: {grow}");
        string growOffer = OfferId();
        Order("确认 " + growOffer[..8]);
        TickHarvest(260);
        Check(actor.HeldItem.type == ItemID.IronPickaxe && actor.HeldItem.pick > actor.inventory[0].pick &&
            Stock(ItemID.IronBar) == 0 && Stock(ItemID.IronOre) == 0 && Property(tasks, "CurrentGoalId") == null &&
            Call(tasks, "DescribeActivity")!.ToString()!.Contains("成长已核验"),
            $"ore receipt, smelt, craft, actual pick gain: {Call(tasks, "DescribeActivity")}");
        ResetHarvest(ItemID.GoldPickaxe);
        for (int y = 137; y < 142; y++)
        {
            ConstructionTile(98, y, TileID.Stone);
            ConstructionTile(102, y, TileID.Dirt);
            var barrier = Terraria.Main.tile[102, y];
            barrier.WallType = WallID.DirtUnsafe;
        }
        Order("探索附近");
        TickHarvest(30);
        Check(Enumerable.Range(137, 5).All(y => Has(102, y, TileID.Dirt)), "observation grant leaves the dead end intact");
        Order("探索附近，允许开路1块");
        Order("确认 " + OfferId()[..8]);
        TickHarvest(160);
        Check(Enumerable.Range(137, 5).Count(y => Has(102, y, TileID.Dirt)) == 4,
            $"one authorized opening cannot expand into a tunnel: {Call(tasks, "DescribeActivity")}");
        ResetHarvest(ItemID.CopperPickaxe);
        Terraria.Main.tileSolid[TileID.Cobalt] = true;
        for (int x = 102; x <= 103; x++) ConstructionTile(x, 141, TileID.Cobalt);
        Order($"向右挖2块#{ItemID.CobaltOre}");
        var weak = TickHarvest(45);
        Check(!weak.Press && Has(102, 141, TileID.Cobalt) && Has(103, 141, TileID.Cobalt) && Stock(ItemID.CobaltOre) == 0,
            "the native cobalt pick threshold prevents a copper tool press underground");
        actor.inventory[1] = new Item(ItemID.CobaltDrill);
        Order($"向右挖2块#{ItemID.CobaltOre}");
        var drilled = TickHarvest(210);
        Check(drilled.Press && drilled.ToolProjectile && !Has(102, 141, TileID.Cobalt) && !Has(103, 141, TileID.Cobalt) &&
            Stock(ItemID.CobaltOre) == 2 && Terraria.Main.myPlayer == 255,
            $"the scoped drill shoots natively and mines the underground cobalt vein into real inventory ({drilled})");
        Check(!actor.channel && !Terraria.Main.projectile.Any(p => p.active && p.owner == actor.whoAmI),
            "completing a channel-tool order releases the drill projectile");
        Call(actor, "ItemCheck_Shoot", actor.whoAmI, actor.HeldItem, actor.GetWeaponDamage(actor.HeldItem));
        Check(!Terraria.Main.projectile.Any(p => p.active && p.owner == actor.whoAmI),
            "a drill cannot shoot through the same hook without a matching mining action");

        foreach (var (tool, trunkType, substrate, product, resource) in new[]
        {
            (ItemID.CopperAxe, TileID.Trees, TileID.Grass, ItemID.Wood, "木材"),
            (ItemID.CobaltChainsaw, TileID.Trees, TileID.SnowBlock, ItemID.BorealWood, "雪地木材"),
            (ItemID.Picksaw, TileID.Trees, TileID.JungleGrass, ItemID.RichMahogany, "丛林木材"),
            (ItemID.CopperAxe, TileID.PalmTree, TileID.Sand, ItemID.PalmWood, "棕榈木材")
        })
        {
            ResetHarvest(tool);
            Terraria.Main.tileAxe[trunkType] = true;
            Terraria.Main.tileSolid[substrate] = true;
            ConstructionTile(102, 142, substrate);
            for (int y = 135; y <= 141; y++)
            {
                ConstructionTile(102, y, trunkType);
                Tile harvestTrunk = Terraria.Main.tile[102, y];
                harvestTrunk.TileFrameX = 0;
                harvestTrunk.TileFrameY = (short)(trunkType == TileID.PalmTree ? 0 : 22);
            }
            Order($"收集1个{resource}");
            var felled = TickHarvest(450);
            Check(!Has(102, 141, trunkType) && Stock(product) >= 1 && felled.Press &&
                (tool != ItemID.CobaltChainsaw || felled.ToolProjectile),
                $"native tool {tool} yields the expected trunk resource {product} and actual intake ({felled})");
        }

        ResetHarvest(ItemID.GoldPickaxe);
        Terraria.Main.tileFrameImportant[TileID.MatureHerbs] = Terraria.Main.tileFrameImportant[TileID.ImmatureHerbs] =
            Terraria.Main.tileFrameImportant[TileID.Plants] = true;
        ConstructionTile(101, 141, TileID.ImmatureHerbs);
        ConstructionTile(102, 141, TileID.MatureHerbs);
        Tile mature = Terraria.Main.tile[102, 141];
        mature.TileFrameX = 0;
        Order($"采集1个#{ItemID.Daybloom}");
        TickHarvest(120);
        Check(Has(101, 141, TileID.ImmatureHerbs) && !Has(102, 141, TileID.MatureHerbs) && Stock(ItemID.Daybloom) == 1,
            "mature herb harvest uses its native item drop and leaves the immature plant");
        ConstructionTile(102, 141, TileID.Plants);
        Tile mushroom = Terraria.Main.tile[102, 141];
        mushroom.TileFrameX = 144;
        Order($"采集1个#{ItemID.Mushroom}");
        TickHarvest(120);
        Check(!Has(102, 141, TileID.Plants) && Stock(ItemID.Mushroom) == 1, "the surface mushroom frame gives a native harvest receipt");

        ResetHarvest(ItemID.GoldPickaxe);
        ConstructionTile(103, 139, TileID.Iron);
        foreach (var point in new[] { new Point(102, 139), new Point(104, 139), new Point(103, 138), new Point(103, 140) })
        {
            ConstructionTile(point.X, point.Y, TileID.Stone);
            Tile covering = Terraria.Main.tile[point.X, point.Y];
            covering.WallType = WallID.CaveUnsafe;
        }
        Order($"挖1块#{ItemID.IronOre}");
        TickHarvest(40);
        Check(Has(102, 139, TileID.Stone) && Has(103, 139, TileID.Iron) && Stock(ItemID.StoneBlock) == 0,
            "an ordinary ore order never removes its surrounding cover");
        Check(Goal($"挖1块#{ItemID.IronOre}，允许开路5块", out _) is false, "the explicit cover allowance has an upper bound");
        Tile wireCover = Terraria.Main.tile[102, 139];
        wireCover.RedWire = true;
        Order($"挖1块#{ItemID.IronOre}，允许开路1块");
        TickHarvest(40);
        Check(Has(102, 139, TileID.Stone) && Has(103, 139, TileID.Iron),
            "an explicit cover allowance cannot authorize a wired site");
        wireCover.RedWire = false;
        Order($"挖1块#{ItemID.IronOre}，允许开路1块");
        TickHarvest(220);
        int coversLeft = new[] { new Point(102, 139), new Point(104, 139), new Point(103, 138), new Point(103, 140) }
            .Count(tile => Has(tile.X, tile.Y, TileID.Stone));
        Check(coversLeft == 3 && !Has(103, 139, TileID.Iron) && Stock(ItemID.IronOre) == 1,
            $"an explicit bounded cover edit opens one face and credits only the mined ore (covers left {coversLeft})");

        // Match the original desert test: solid bare dirt caps a three-wide iron vein surrounded by sand.
        ResetHarvest(ItemID.CopperPickaxe);
        Terraria.Main.tileSolid[TileID.Sand] = true;
        for (int x = 101; x <= 105; x++)
        {
            for (int y = 142; y <= 145; y++)
                ConstructionTile(x, y, x is >= 102 and <= 104 && y <= 144 ? TileID.Iron : TileID.Sand);
            ConstructionTile(x, 146, TileID.Dirt);
        }
        for (int x = 102; x <= 104; x++) ConstructionTile(x, 141, TileID.Dirt);
        Order("挖1块铁矿石");
        Check(!TickHarvest(45).Press && Has(102, 141, TileID.Dirt) && Stock(ItemID.IronOre) == 0,
            "ordinary digging leaves the bare surface cap over the desert vein intact");
        Vector2 beforeStandingOnCap = owner.Bottom;
        owner.Bottom = MixedFeet(102, 141);
        Order("挖1块铁矿石，区域 102 141 102 142，允许开路1块");
        Check(!TickHarvest(60).Press && Has(102, 141, TileID.Dirt) && Has(102, 142, TileID.Iron),
            "an opening allowance cannot remove a bare cap supporting the controlling player");
        owner.Bottom = beforeStandingOnCap;
        ConstructionTile(102, 140, TileID.Sand);
        Order("挖1块铁矿石，区域 102 141 102 142，允许开路1块");
        Check(!TickHarvest(60).Press && Has(102, 140, TileID.Sand) && Has(102, 141, TileID.Dirt),
            "a bare cap supporting falling sand is still excluded from the opening allowance");
        Tile supportedSand = Terraria.Main.tile[102, 140];
        supportedSand.HasTile = false;
        Order("挖1块铁矿石，允许开路1块");
        TickHarvest(200, move: true);
        int desertCapsLeft = Enumerable.Range(102, 3).Count(x => Has(x, 141, TileID.Dirt));
        int desertOreLeft = Enumerable.Range(102, 3).Count(x => Has(x, 142, TileID.Iron));
        Check(desertCapsLeft == 2 && desertOreLeft == 2 && Stock(ItemID.IronOre) == 1 &&
            Has(101, 142, TileID.Sand) && Has(105, 142, TileID.Sand),
            $"one explicit opening removes one bare dirt cap and collects iron with the native copper pick ({desertCapsLeft} caps, {Stock(ItemID.IronOre)} ore)");

        ResetHarvest(ItemID.CopperAxe);
        Terraria.Main.tileAxe[TileID.Cactus] = true;
        Terraria.Main.tileSolid[TileID.Sand] = true;
        ConstructionTile(102, 142, TileID.Sand);
        ConstructionTile(102, 141, TileID.Cactus);
        ConstructionTile(102, 140, TileID.Cactus);
        Tile protectedStem = Terraria.Main.tile[102, 140];
        protectedStem.BlueWire = true;
        Order($"采集1个#{ItemID.Cactus}");
        Check(!TickHarvest(40).Press && Has(102, 141, TileID.Cactus),
            "a protected upper cactus segment prevents cutting its base");
        protectedStem.BlueWire = false;
        Order($"采集1个#{ItemID.Cactus}");
        TickHarvest(180);
        Check(!Has(102, 141, TileID.Cactus) && Stock(ItemID.Cactus) >= 1,
            "the native axe harvests a desert cactus rooted on sand");

        ResetHarvest(ItemID.GoldPickaxe);
        ConstructionTile(99, 141, TileID.Iron);
        ConstructionTile(103, 141, TileID.Iron);
        Check(Goal($"挖1块#{ItemID.IronOre}，区域 103 141 101 141", out _) is false,
            "a reversed rectangular mining selection is rejected");
        Order($"挖1块#{ItemID.IronOre}，区域 103 141 103 141");
        TickHarvest(150);
        Check(Has(99, 141, TileID.Iron) && !Has(103, 141, TileID.Iron) && Stock(ItemID.IronOre) == 1,
            "a bounded rectangle leaves a closer matching ore outside the authorized cell");

        ResetHarvest(ItemID.CobaltDrill);
        ConstructionTile(102, 141, TileID.Cobalt);
        Order($"挖1块#{ItemID.CobaltOre}");
        TickHarvest(1);
        Check(Has(102, 141, TileID.Cobalt) && actor.channel, "starting the drill applies only the first native hit");
        Order("停止");
        TickHarvest(60);
        Check(Has(102, 141, TileID.Cobalt) && !actor.channel && !actor.controlUseItem && Stock(ItemID.CobaltOre) == 0,
            "stopping an in-progress drill does not apply its next native hit");

        ResetHarvest(ItemID.GoldPickaxe);
        ConstructionTile(104, 141, TileID.Dirt);
        ConstructionTile(108, 141, TileID.Iron);
        float beforeApproach = actor.Center.X;
        Order($"挖1块#{ItemID.IronOre}");
        TickHarvest(250, move: true);
        Check(actor.Center.X > beforeApproach + 40 && !Has(108, 141, TileID.Iron) && Stock(ItemID.IronOre) == 1,
            $"native movement takes the shared terrain route past a step to mine and collect ore ({actor.Center.X - beforeApproach:F0}px, {Call(tasks, "DescribeActivity")})");

        ResetHarvest(ItemID.GoldPickaxe);
        ConstructionTile(102, 141, TileID.Iron);
        Order($"挖1块#{ItemID.IronOre}");
        var capturePose = probe.GetType().GetMethod("CapturePose", all)!;
        object? ToolSwing() => Property(capturePose.Invoke(null, [actor, actor.HeldItem])!, "Swing");
        bool sawMiningPose = false;
        for (int tick = 0; tick < 150 && Has(102, 141, TileID.Iron); tick++)
        {
            TickHarvest(1);
            sawMiningPose |= ToolSwing() != null;
        }
        Check(sawMiningPose && !Has(102, 141, TileID.Iron) && Stock(ItemID.IronOre) == 1 &&
            (int)Property(mining, "Ticks")! == 0 && !actor.controlUseItem && actor.itemAnimation > 0,
            "the last native pick hit releases mining input before its original animation ends");
        Check(ToolSwing() != null,
            $"the server keeps publishing the last pick swing during its native animation tail (remaining={actor.itemAnimation})");
        Check(Property(capturePose.Invoke(null, [actor, new Item(ItemID.GoldPickaxe)])!, "Swing") == null,
            "the mining animation tail belongs to the original held pickaxe instance");
        byte[] HarvestDisplayPacket()
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            Call(probe, "WriteState", writer);
            return stream.ToArray();
        }
        byte[] finalSwingPacket = HarvestDisplayPacket();
        TickHarvest(60);
        Check(actor.itemAnimation == 0 && ToolSwing() == null && Stock(ItemID.IronOre) == 1,
            "the native pick animation reaches idle and its display pose expires without another hit");
        byte[] idlePickPacket = HarvestDisplayPacket();
        var miningReplica = New("MultiplayerProbe");
        void ReceivePickPacket(byte[] packet)
        {
            using var reader = new BinaryReader(new MemoryStream(packet));
            Call(miningReplica, "Receive", reader, 256);
        }
        uint beforeMirrorTick = Terraria.Main.GameUpdateCount;
        Terraria.Main.player[actor.whoAmI] = new Player { whoAmI = actor.whoAmI };
        Terraria.Main.netMode = NetmodeID.MultiplayerClient;
        Terraria.Main.myPlayer = owner.whoAmI;
        try
        {
            ReceivePickPacket(finalSwingPacket);
            Player mirror = Terraria.Main.player[actor.whoAmI];
            Check(mirror.itemAnimation > 0 && !mirror.controlUseItem && mirror.itemLocation != mirror.Center,
                "the final pick pose reaches the client without creating a use input");
            gameTick.SetValue(null, beforeMirrorTick + (uint)mirror.itemAnimation);
            Call(miningReplica, "ApplyMirrorAnimation");
            Check(mirror.itemAnimation == 0 && mirror.itemTime == 0 && mirror.itemRotation == 0 && mirror.itemLocation == mirror.Center,
                "the last snapshot's pick hand pose clears on expiry even before the next idle snapshot");
            ReceivePickPacket(idlePickPacket);
            Check(mirror.itemAnimation == 0 && mirror.itemLocation == mirror.Center && !mirror.controlUseItem,
                "the idle pick snapshot keeps the mirror at rest without issuing a tool press");
        }
        finally
        {
            Call(miningReplica, "ClearMirror");
            gameTick.SetValue(null, beforeMirrorTick);
            Terraria.Main.player[actor.whoAmI] = actor;
            Terraria.Main.netMode = NetmodeID.Server;
            Terraria.Main.myPlayer = 255;
        }

        foreach (var (tileType, product) in new[]
        {
            (TileID.Dirt, ItemID.DirtBlock), (TileID.Stone, ItemID.StoneBlock), (TileID.Sand, ItemID.SandBlock)
        })
        {
            ResetHarvest(ItemID.GoldPickaxe);
            Terraria.Main.tileSolid[tileType] = true;
            ConstructionTile(102, 141, tileType);
            Order($"挖1块#{product}，区域 102 141 102 141");
            TickHarvest(120);
            Check(!Has(102, 141, tileType) && Stock(product) == 1,
                $"native break and pickup confirm the ordinary terrain drop {product}");
        }

        ResetHarvest(ItemID.BugNet);
        foreach (string hookName in new[] { "HookOnSpawn", "HookOnStack" })
        {
            var hook = itemLoader.GetField(hookName, all)!.GetValue(null)!;
            var perType = (Terraria.ModLoader.GlobalItem[][])hook.GetType().GetField("hookGlobalsByType", all)!.GetValue(hook)!;
            perType[ItemID.Bunny] = [dropHook];
        }
        NPC SpawnFixtureBunny(int slot, float dx, int type = NPCID.Bunny)
        {
            var bunny = new NPC { whoAmI = slot };
            bunny.SetDefaults(type);
            bunny.active = true;
            bunny.Bottom = actor.Bottom + new Vector2(dx, 0);
            var probe = (Terraria.ModLoader.GlobalNPC)New("CombatHitProbe");
            typeof(Terraria.ModLoader.GlobalType<Terraria.ModLoader.GlobalNPC>).GetProperty("PerEntityIndex", all)!
                .SetValue(probe, (short)0);
            Field(bunny, "_globals", new[] { probe });
            Call(probe, "OnSpawn", bunny, null);
            return Terraria.Main.npc[slot] = bunny;
        }
        NPC rabbit = SpawnFixtureBunny(31, 14), otherRabbit = SpawnFixtureBunny(32, 19);
        Order("捕捉兔子");
        TickHarvest(90);
        Check(!rabbit.active && otherRabbit.active && Stock(ItemID.Bunny) == 1 &&
            ((string)Call(tasks, "DescribeActivity")!).Contains("已捕捉并入包"),
            $"the native bug net catches only the bound NPC and confirms the real catch item ({Call(tasks, "DescribeActivity")})");
        actor.itemAnimation = actor.itemTime = 0;
        Order("捕捉兔子");
        Step();
        Order("停止");
        TickHarvest(35);
        Check(!actor.controlUseItem && otherRabbit.active && Stock(ItemID.Bunny) == 1,
            "stopping a capture cancels the net input and cannot catch another creature");

        ResetHarvest(ItemID.BugNet);
        for (int x = 113; x <= 122; x++) ConstructionTile(x, 142, TileID.Dirt);
        NPC visibleRabbit = SpawnFixtureBunny(31, 248);
        NPC fartherRabbit = SpawnFixtureBunny(32, 270);
        Check(Goal("捕捉兔子", out string visibleBunnyReply) is true,
            $"the public capture order can select a normal bunny at the captured scene's gap ({visibleBunnyReply})");
        TickHarvest(320, move: true);
        Check(!visibleRabbit.active && fartherRabbit.active && Stock(ItemID.Bunny) == 1,
            "the native route and bug net catch just the selected bunny starting about sixteen tiles away");

        ResetHarvest(ItemID.BugNet);
        NPC distantRabbit = SpawnFixtureBunny(31, 400);
        Check(Goal("捕捉兔兔", out string distantReply) is false && distantReply.Contains("24 格") && distantRabbit.active,
            "capture reports the AI-centered search boundary without pursuing farther creatures");
        distantRabbit.active = false;
        NPC statueRabbit = SpawnFixtureBunny(31, 14);
        statueRabbit.SpawnedFromStatue = true;
        Check(Goal("捕捉兔子", out string statueReply) is false && statueReply.Contains("雕像") && statueRabbit.active,
            "the public order explains the original statue restriction without swinging the net");
        NPC townRabbit = SpawnFixtureBunny(32, 14, NPCID.TownBunny);
        Check(Goal($"捕捉#{NPCID.TownBunny}", out string townReply) is false && townReply.Contains("不支持") && townRabbit.active,
            "a town bunny with no native catch item cannot be captured even by exact type");
        NPC goldRabbit = SpawnFixtureBunny(33, 12, NPCID.GoldBunny);
        NPC costumedRabbit = SpawnFixtureBunny(34, 19, NPCID.BunnyXmas);
        Check(costumedRabbit.catchItem == ItemID.Bunny && goldRabbit.catchItem == ItemID.GoldBunny,
            "native defaults distinguish a costumed ordinary bunny from a gold bunny");
        Order("捕捉兔兔");
        TickHarvest(100);
        Check(!costumedRabbit.active && statueRabbit.active && goldRabbit.active && townRabbit.active && Stock(ItemID.Bunny) == 1,
            "the Chinese rabbit alias catches the native costume variant without substituting a gold, town or statue bunny");

        ResetHarvest(ItemID.GoldPickaxe);
        actor.inventory[1] = new Item(ItemID.WoodWall, 30);
        for (int x = 113; x <= 138; x++) ConstructionTile(x, 142, TileID.Dirt);
        Order("批量施工 102 141 30 1 铺满木墙");
        for (int tick = 0; tick < 2400 && Property(tasks, "CurrentGoalId") != null; tick++)
        {
            Step();
            NativeJumpAndCollision();
        }
        Check(Enumerable.Range(102, 30).All(x => Terraria.Main.tile[x, 141].WallType == WallID.Wood) &&
            actor.inventory[1].IsAir && actor.Center.X > 124 * 16,
            $"batch crosses initial construction window via native motion ({actor.Center.X / 16}, {Call(tasks, "DescribeActivity")})");

        ResetHarvest(ItemID.GoldPickaxe);
        const int bridgeRow = 136, bridgeStart = 106, bridgeWidth = 7;
        ContentSamples.ItemsByType.TryAdd(ItemID.WoodPlatform, new Item(ItemID.WoodPlatform));
        for (int x = 99; x < bridgeStart; x++) ConstructionTile(x, bridgeRow, TileID.WoodBlock);
        for (int y = bridgeRow + 1; y < 142; y++) ConstructionTile(bridgeStart - 1, y, TileID.WoodBlock);
        actor.Bottom = MixedFeet(104, bridgeRow);
        Check(TileObject.CanPlace(bridgeStart, bridgeRow, TileID.Platforms, 0, 1, out _) &&
            WorldGen.PlaceObject(bridgeStart, bridgeRow, TileID.Platforms, mute: true) &&
            WorldGen.PlaceObject(bridgeStart + 1, bridgeRow, TileID.Platforms, mute: true),
            "vanilla permits a seven-cell bridge beside the roof and preserves the two initial wooden platforms");
        actor.inventory[1] = new Item(ItemID.WoodPlatform, 5);
        Check(Goal($"批量施工 {bridgeStart} {bridgeRow} {bridgeWidth} 1 搭桥", out _) is true,
            "the canonical single-row roof bridge is accepted with only the five missing platforms");
        Order("停止施工");
        const string floatingBridge = "批量施工 112 136 1 1 搭桥";
        Order(floatingBridge);
        CompleteConstruction(floatingBridge, "failed");
        Check(Stock(ItemID.WoodPlatform) == 5 && !Has(112, 136, TileID.Platforms) &&
            ((string)Call(tasks, "DescribeActivity")!).Contains("平台需要邻近"),
            "a lone platform without a neighbor or background wall does not spend stock");
        string WandBridgeOrder(string instruction, int height)
        {
            object?[] corners = [new Point(bridgeStart, bridgeRow), new Point(bridgeStart + bridgeWidth - 1, bridgeRow + height - 1), null];
            object?[] action = [instruction, null];
            if (areaType.GetMethod("TryFromCorners", all)!.Invoke(null, corners) is not true ||
                areaType.GetMethod("TryReadSelectionAction", all)!.Invoke(null, action) is not true)
                throw new InvalidOperationException($"the wand did not recognize {instruction}");
            return (string)areaType.GetMethod("SelectionCommand", all)!.Invoke(null, [corners[2], action[1]])!;
        }
        string bridgeOrder = WandBridgeOrder("在选区搭平台", 1);
        Check(bridgeOrder == $"批量施工 {bridgeStart} {bridgeRow} {bridgeWidth} 1 搭平台" &&
            WandBridgeOrder("在选区里搭平台", 1) == bridgeOrder &&
            Goal(WandBridgeOrder("在选区内搭平台桥", 2), out string tallBridgeReply) is false && tallBridgeReply.Contains("单行"),
            "the wand preserves the one-row selection and routes bridge aliases to the same height check");
        Check(Goal(bridgeOrder, out string bridgeReply) is true,
            $"the natural platform-bridge wording reaches the same batch plan ({bridgeReply})");
        int BridgePlatforms() => Enumerable.Range(bridgeStart, bridgeWidth).Count(x => Has(x, bridgeRow, TileID.Platforms));
        void StepBridge()
        {
            Step();
            NativeJumpAndCollision();
        }
        for (int tick = 0; tick < 480 && BridgePlatforms() < 4 && Property(tasks, "CurrentGoalId") != null; tick++) StepBridge();
        Check(BridgePlatforms() == 4 && Stock(ItemID.WoodPlatform) == 3 &&
            Enumerable.Range(bridgeStart, 4).All(x => Has(x, bridgeRow, TileID.Platforms)) && Property(tasks, "CurrentGoalId") != null,
            $"the native bridge extends from the roof before stopping ({Call(tasks, "DescribeActivity")})");
        bool pendingBridgeSwing = false;
        for (int tick = 0; tick < 125 && BridgePlatforms() == 4; tick++)
        {
            StepBridge();
            if (((ValueTuple<int, int>)Property(tasks, "ConstructionAnimation")!).Item1 > 0)
            {
                pendingBridgeSwing = true;
                break;
            }
        }
        Check(pendingBridgeSwing && BridgePlatforms() == 4, "the next uncommitted platform swing is visible before stopping");
        Order("停止施工");
        for (int tick = 0; tick < 60; tick++) StepBridge();
        Check(BridgePlatforms() == 4 && Stock(ItemID.WoodPlatform) == 3 && BuildStatus() == "cancelled" &&
            Construction().GetProperty("used").GetInt32() == 2,
            "stopping a bridge keeps the two new edits and does not spend another platform");
        Order(bridgeOrder);
        for (int tick = 0; tick < 560 && Property(tasks, "CurrentGoalId") != null; tick++) StepBridge();
        Check(BridgePlatforms() == bridgeWidth && Stock(ItemID.WoodPlatform) == 0 && BuildStatus() == "succeeded" &&
            Construction().GetProperty("used").GetInt32() == 3 && Construction().GetProperty("changed").GetInt32() == 3,
            $"reissuing the roof bridge lays only the three remaining platforms ({Call(tasks, "DescribeActivity")})");

    }
}
