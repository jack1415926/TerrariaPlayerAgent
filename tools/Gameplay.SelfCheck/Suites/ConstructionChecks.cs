using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace TerrariaPlayerAgent.GameplaySelfCheck;

internal sealed partial class GameplayFixture
{
    internal void RunConstruction()
    {
        void ConstructionTile(int x, int y, ushort type)
        {
            var tile = Terraria.Main.tile[x, y];
            tile.HasTile = true;
            tile.TileType = type;
        }
        for (int x = 19; x <= 85; x++) ConstructionTile(x, 105, TileID.Stone);
        void Stand(int x) => actor.position = new Vector2(x * 16, 105 * 16 - actor.height);
        Stand(36);
        long revisionBeforeCursorOrder = (long)Property(demo, "StopRevision")!;
        foreach (string obsolete in new[] { "在光标处放置木材", "自主制作四个木墙，允许在光标处放置工作台" })
            Check(Goal(obsolete, out string wandHint) is false && wandHint.Contains("施工魔杖") &&
                (long)Property(demo, "StopRevision")! == revisionBeforeCursorOrder,
                $"an obsolete cursor order points to the construction wand without taking over: {obsolete}");
        var redirected = New("TerrainRoute");
        Check(Call(redirected, "Advance", demo, actor, actor.Bottom + new Vector2(80, 0), 10f, 16f, false, false)?.ToString() == "Moving" &&
            (bool)Property(demo, "NavigationActive")!, "a ground route owns the old horizontal input");
        Check(Call(redirected, "Advance", demo, actor, actor.Bottom, 10f, 16f, false, false)?.ToString() == "Arrived" &&
            !(bool)Property(demo, "NavigationActive")!, "arrival at a changed goal releases the old route input");
        actor.itemAnimation = actor.itemTime = 0;
        for (int slot = 0; slot < 50; slot++) actor.inventory[slot] = new Item();
        actor.inventory[3] = new Item(ItemID.Wood) { stack = 5 };
        actor.inventory[4] = new Item(ItemID.CopperPickaxe);
        actor.inventory[5] = new Item(ItemID.WoodWall) { stack = 3 };
        actor.inventory[6] = new Item(ItemID.WoodenHammer);
        JsonElement Construction() => Pipe("status").GetProperty("state").GetProperty("construction");
        string BuildStatus() => Construction().GetProperty("status").GetString()!;
        void CompleteConstruction(string command, string expected = "succeeded")
        {
            for (int i = 0; i < 16 && Property(tasks, "CurrentGoalId") != null; i++) Step(34);
            if (BuildStatus() != expected)
                throw new InvalidOperationException($"{command}: {Construction()}, actor={actor.position}, {Player.tileRangeX}/{Player.tileRangeY}");
        }
        void Work(string command)
        {
            Order(command);
            CompleteConstruction(command);
        }
        bool Has(int x, int y, int type) => Terraria.Main.tile[x, y] is { HasTile: true } t && t.TileType == type;
        Order($"build place 39 104 {ItemID.Wood}");
        object? buildGoalId = Property(tasks, "CurrentGoalId");
        Pipe("host-heartbeat");
        Order("让模型向右走三秒");
        var buildPending = Poll();
        Check(Equals(Property(tasks, "CurrentGoalId"), buildGoalId) &&
            !Accepted(Pipe("/tpa approach", buildPending)) &&
            Accepted(Pipe("/tpa right 1", buildPending)), "construction yields only to a valid model action");
        Step(100);
        Check(BuildStatus() == "cancelled" && actor.inventory[3].stack == 5 && !Has(39, 104, TileID.WoodBlock),
            "cancelled construction cannot edit or debit after takeover");
        void CheckConstructionPresentation(string command, int heldType)
        {
            Order(command);
            Step(3);
            for (int i = 0; i < 10 && actor.HeldItem.type != heldType && Property(tasks, "CurrentGoalId") != null; i++) Step(3);
            using var state = new MemoryStream();
            using var writer = new BinaryWriter(state);
            Call(probe, "WriteState", writer);
            state.Position = 0;
            using var reader = new BinaryReader(state);
            var replica = New("MultiplayerProbe");
            Terraria.Main.player[actor.whoAmI] = new Player { whoAmI = actor.whoAmI };
            Terraria.Main.netMode = NetmodeID.MultiplayerClient;
            Terraria.Main.myPlayer = 0;
            try
            {
                Call(replica, "Receive", reader, 256);
                Player mirror = Terraria.Main.player[actor.whoAmI];
                Check(mirror.HeldItem.type == heldType && mirror.lastVisualizedSelectedItem.type == heldType &&
                    mirror.itemAnimation > 0 && !mirror.controlUseItem && !actor.controlUseItem && actor.itemAnimation == 0,
                    $"construction presents the selected item and native animation to the mirror without a second use: {command}");
                Item visualItem = mirror.lastVisualizedSelectedItem;
                mirror.itemLocation = Vector2.Zero;
                Terraria.Main.dedServ = false;
                mirror.ItemCheck_ApplyUseStyle(0, visualItem, new Rectangle(0, 0, visualItem.width, visualItem.height));
                Check(Vector2.Distance(mirror.itemLocation, mirror.Center) < 80,
                    $"native client use style positions the construction item beside the mirror: {command}");
            }
            finally
            {
                Call(replica, "ClearMirror");
                Terraria.Main.player[actor.whoAmI] = actor;
                Terraria.Main.dedServ = true;
                Terraria.Main.netMode = NetmodeID.Server;
                Terraria.Main.myPlayer = 255;
            }
        }

        CheckConstructionPresentation("在 39 104 放置木材", ItemID.Wood);
        Check(!Has(39, 104, TileID.WoodBlock) && actor.inventory[3].stack == 5 &&
            !Construction().GetProperty("started").GetBoolean(),
            "seeing the held material does not claim the construction has committed");
        Order("停止");
        Step(60);
        Check(BuildStatus() == "cancelled" && !Has(39, 104, TileID.WoodBlock) && actor.inventory[3].stack == 5 &&
            (ValueTuple<int, int>)Property(tasks, "ConstructionAnimation")! == default,
            "stopping during the displayed swing clears the pose and prevents any later edit or debit");
        actor.direction = -1;
        CheckConstructionPresentation("在 39 104 放置木材", ItemID.Wood);
        CompleteConstruction("在 39 104 放置木材");
        Check(actor.direction == 1, "placing a block on the right turns an actor that was facing left");
        Check(Has(39, 104, TileID.WoodBlock) && actor.inventory[3].stack == 4 &&
            Construction().GetProperty("used").GetInt32() == 1 &&
            buildPackets.Contains((MessageID.TileSquare, 38, 103, 3, 0)) &&
            Goal("在 39 104 放置木材", out _) is false && actor.inventory[3].stack == 4,
            "native block placement consumes exactly one and duplicate placement cannot debit again");
        Check(Goal($"build place 38 104 {ItemID.StoneBlock}", out _) is false &&
            Goal($"build place 99999 104 {ItemID.Wood}", out _) is false,
            "construction rejects absent material and out-of-world coordinates");
        Stand(67);
        ConstructionTile(69, 104, TileID.Grass);
        ConstructionTile(71, 104, TileID.Grass);
        for (int x = 69; x <= 71; x++) ConstructionTile(x, 103, TileID.Stone);
        Order("在 70 104 放置木材");
        CompleteConstruction("sealed one-tile pocket", "failed");
        Check(!Has(70, 104, TileID.WoodBlock) && actor.inventory[3].stack == 4,
            "a fully sealed pocket remains unreachable and cannot debit material");
        for (int x = 69; x <= 71; x++)
        {
            Tile cap = Terraria.Main.tile[x, 103];
            cap.HasTile = false;
        }
        Work("在 70 104 放置木材");
        Check(Has(70, 104, TileID.WoodBlock) && actor.inventory[3].stack == 3,
            "a one-tile pocket with a clear opening above can be filled from the nearby floor");
        for (int x = 69; x <= 71; x++)
        {
            Tile pocket = Terraria.Main.tile[x, 104];
            pocket.HasTile = false;
        }
        actor.inventory[3].stack = 4;
        ConstructionTile(71, 103, TileID.TargetDummy);
        Check(Goal("在 70 103 放置木材", out string supportHint) is false && supportHint.Contains("相邻支撑") &&
            actor.inventory[3].stack == 4 && !Terraria.Main.tile[70, 103].HasTile,
            "a target dummy does not provide block support and the unsupported order is rejected before approach");
        Tile dummyTile = Terraria.Main.tile[71, 103];
        dummyTile.HasTile = false;
        Stand(36);
        CheckConstructionPresentation("拆除 39 104 的方块", ItemID.CopperPickaxe);
        CompleteConstruction("拆除 39 104 的方块");
        Check(!Terraria.Main.tile[39, 104].HasTile && actor.inventory[3].stack == 4 &&
            Construction().GetProperty("used").GetInt32() == 0 &&
            Construction().GetProperty("drops").EnumerateArray().Any(d => d.GetProperty("type").GetInt32() == ItemID.Wood &&
                d.GetProperty("count").GetInt32() == 1),
            "exact native pick removes the tile and observes its native wood drop without consuming material");
        actor.inventory[6].favorited = true;
        Work("在 39 104 放置背景墙木墙");
        Check(Terraria.Main.tile[39, 104].WallType == WallID.Wood && actor.inventory[5].stack == 2 &&
            Goal("拆除 39 104 的背景墙", out _) is false, "wall placement uses the background layer and removal requires a usable hammer");
        actor.inventory[6].favorited = false;
        CheckConstructionPresentation("拆除 39 104 的背景墙", ItemID.WoodenHammer);
        CompleteConstruction("拆除 39 104 的背景墙");
        Check(Terraria.Main.tile[39, 104].WallType == WallID.None && !Terraria.Main.tile[39, 104].HasTile,
            "native hammer removes the authorized background without changing foreground");

        void PlaceFurniture(int x, int itemType, int type, int bottom = 104)
        {
            actor.inventory[7] = new Item(itemType);
            var data = Terraria.ObjectData.TileObjectData.GetTileData(type, actor.inventory[7].placeStyle);
            int y = bottom - data.Height + 1 + data.Origin.Y;
            Work($"build place {x} {y} {itemType}");
            var top = Terraria.ObjectData.TileObjectData.TopLeft(x, y);
            Check(Enumerable.Range(0, data.Width).All(dx => Enumerable.Range(0, data.Height).All(dy => Has(top.X + dx, top.Y + dy, type))) &&
                actor.inventory[7].IsAir, $"native furniture {type} footprint confirmed with one item consumed");
        }
        Stand(44);
        actor.direction = 1;
        PlaceFurniture(41, ItemID.WorkBench, TileID.WorkBenches);
        Check(actor.direction == -1, "placing a workbench on the left turns an actor that was facing right");
        Stand(19);
        PlaceFurniture(22, ItemID.WoodenTable, TileID.Tables);
        Stand(23);
        PlaceFurniture(26, ItemID.Furnace, TileID.Furnaces);
        Stand(29);
        PlaceFurniture(32, ItemID.IronAnvil, TileID.Anvils);
        Stand(37);
        PlaceFurniture(35, ItemID.WoodPlatform, TileID.Platforms);
        PlaceFurniture(39, ItemID.Torch, TileID.Torches);
        Stand(46);
        PlaceFurniture(48, ItemID.WoodenChair, TileID.Chairs);
        Stand(52);
        PlaceFurniture(54, ItemID.Chest, TileID.Containers);
        var placedChestIndex = Construction().GetProperty("chestIndex").GetInt32();
        Chest placedChest = Terraria.Main.chest[placedChestIndex];
        Check(Chest.FindChest(placedChest.x, placedChest.y) == placedChestIndex && placedChest.item.All(i => i.IsAir) &&
            buildPackets.Contains((MessageID.ChestUpdates, 0, placedChest.x, placedChest.y + 1, placedChestIndex)),
            "native chest registers the correct slots and emits a placement packet with the same index");
        string RemoveChest = $"拆除 {placedChest.x} {placedChest.y} 的宝箱";
        placedChest.item[0] = new Item(ItemID.Wood);
        Check(Goal(RemoveChest, out _) is false && placedChest.item[0].type == ItemID.Wood, "construction refuses a nonempty chest");
        placedChest.item[0].TurnToAir();
        owner.chest = placedChestIndex;
        Check(Goal(RemoveChest, out _) is false, "construction refuses a chest open by a real player");
        owner.chest = -1;
        Work(RemoveChest);
        Check(Chest.FindChest(placedChest.x, placedChest.y) == -1 &&
            buildPackets.Contains((MessageID.ChestUpdates, 1, placedChest.x, placedChest.y, placedChestIndex)),
            "native empty chest removal clears its registry and emits the matching removal packet");

        Stand(61);
        ConstructionTile(64, 101, TileID.Stone);
        PlaceFurniture(64, ItemID.WoodenDoor, TileID.ClosedDoor);
        Work("打开 64 103 的门");
        Check(Has(64, 103, TileID.OpenDoor), "door executes native open state transition");
        Work("关闭 64 103 的门");
        Check(Has(64, 103, TileID.ClosedDoor), "door executes native close state transition");

        Vector2 actorAtDoor = new(64 * 16 - actor.width, 105 * 16 - actor.height);
        Vector2 ownerBeyondDoor = new(69 * 16, 105 * 16 - owner.height);
        owner.position = new Vector2(64 * 16 - owner.width, ownerBeyondDoor.Y);
        owner.controlRight = true;
        owner.doorHelper.Update(owner);
        Check(Has(64, 103, TileID.OpenDoor), "native player door helper opens the supported door from walking input");
        owner.controlRight = false;
        owner.position = ownerBeyondDoor;
        owner.doorHelper.Update(owner);
        Check(Has(64, 103, TileID.ClosedDoor) && autoDoorPackets.Any(packet => packet.Type == MessageID.PlayerControls),
            "the unadapted native helper closes after exit and sends local player controls");

        autoDoorPackets.Clear();
        actor.position = actorAtDoor;
        actor.velocity = owner.velocity = Vector2.Zero;
        Order("跟随我");
        Step();
        Check(actor.controlRight && !actor.controlJump && Has(64, 103, TileID.OpenDoor) &&
            Collision.TileCollision(actor.position, new Vector2(4, 0), actor.width, actor.height).X == 4,
            "server companion opens a closed door from the normal follow input without jumping");
        Order("停止");
        actor.position = new Vector2(64 * 16, actorAtDoor.Y);
        Step();
        Check(Has(64, 103, TileID.OpenDoor), "automatic closure waits while the companion occupies the doorway");
        actor.position = ownerBeyondDoor + new Vector2(32, 0);
        Step();
        Check(Has(64, 103, TileID.ClosedDoor), "the native server door closes after the companion leaves a clear doorway");
        Check(autoDoorPackets.Count(packet => packet is (MessageID.ToggleDoorState, 0, 64, _)) == 1 &&
            autoDoorPackets.Count(packet => packet is (MessageID.ToggleDoorState, 1, 64, _)) == 1 &&
            autoDoorPackets.All(packet => packet.Type != MessageID.PlayerControls),
            "server automatic doors broadcast their open and close states without a local player controls packet");

        Vector2 actorAtRightOfDoor = new(65 * 16, actorAtDoor.Y);
        Vector2 ownerLeftOfDoor = new(60 * 16, ownerBeyondDoor.Y);
        actor.position = actorAtRightOfDoor;
        owner.position = ownerLeftOfDoor;
        Order("跟随我");
        Step();
        Check(actor.controlLeft && !actor.controlJump && Has(64, 103, TileID.OpenDoor) &&
            Collision.TileCollision(actor.position, new Vector2(-4, 0), actor.width, actor.height).X == -4,
            "server companion also opens and can walk through the door from right to left");
        Order("停止");
        actor.position = ownerLeftOfDoor - new Vector2(32, 0);
        owner.position = new Vector2(64 * 16, ownerBeyondDoor.Y);
        Step();
        Check(Has(64, 103, TileID.OpenDoor), "automatic closure does not close a door occupied by a real player");
        owner.position = ownerBeyondDoor;
        Stand(61);
        Work("关闭 64 103 的门");

        ConstructionTile(65, 103, TileID.Stone);
        Order("打开 64 103 的门");
        Step(34);
        Check(BuildStatus() == "failed" && Has(64, 103, TileID.ClosedDoor) && Has(65, 103, TileID.Stone),
            "a blocked door preserves both the door and its obstruction");

        Stand(61);
        Order($"build place 73 104 {ItemID.Wood}");
        Step();
        for (int tick = 0; tick < 180 && TaskState().GetProperty("actor").GetProperty("route")
            .GetProperty("status").GetString() == "planning"; tick++) Step();
        Check(Property(tasks, "CurrentGoalId") != null && !Terraria.Main.tile[73, 104].HasTile && actor.controlRight,
            $"distant construction first produces normal movement input ({TaskState().GetProperty("actor").GetProperty("route")})");
        Order("停止");
        Stand(71);
        Step();
        Check(BuildStatus() == "cancelled" && !Terraria.Main.tile[73, 104].HasTile && actor.inventory[3].stack == 4,
            "cancelling while moving prevents a late world edit and material debit");
        Order($"build place 73 104 {ItemID.Wood}");
        ConstructionTile(73, 104, TileID.Stone);
        Step();
        Check(BuildStatus() == "failed" && Has(73, 104, TileID.Stone) && actor.inventory[3].stack == 4,
            "a foreground change after authorization cannot be overwritten or debited");
        Order($"build place 75 104 {ItemID.Wood}");
        Order("跟随我");
        Step();
        Check(BuildStatus() == "cancelled" && !Terraria.Main.tile[75, 104].HasTile && actor.inventory[3].stack == 4,
            "replacement by a follow order revokes the previous construction edit");

        actor.inventory[8] = new Item(ItemID.StoneBlock) { stack = 2 };
        actor.inventory[9] = new Item(ItemID.DirtBlock) { stack = 2 };
        Stand(77);
        Order($"build place 77 104 {ItemID.StoneBlock}");
        Step();
        Check(Property(tasks, "CurrentGoalId") != null && !Terraria.Main.tile[77, 104].HasTile &&
            actor.inventory[8].stack == 2 && (actor.controlLeft || actor.controlRight),
            "the worker moves clear of its own placement instead of placing inside its body");
        Stand(75);
        CompleteConstruction("placing the stored stone after stepping aside");
        Order($"build place 78 104 {ItemID.DirtBlock}");
        Stand(80); // Use the side where the newly placed stone does not block the sightline.
        Step();
        Check(Has(77, 104, TileID.Stone) && actor.inventory[8].stack == 1 && !Terraria.Main.tile[78, 104].HasTile,
            "a new construction order does not commit during its initial swing");
        CompleteConstruction("placing dirt after the stone edit");
        Check(Has(78, 104, TileID.Dirt) && actor.inventory[9].stack == 1,
            "stone and dirt use their own registered block types and one material per edit");

        Stand(80);
        Order("拆除 78 104 的方块");
        var unfinishedEdit = Property(tasks, "construction")!;
        unfinishedEdit.GetType().GetProperty("NextEdit", all)!.SetValue(unfinishedEdit, Terraria.Main.GameUpdateCount + 34);
        Order($"build place 82 104 {ItemID.DirtBlock}");
        Step();
        Check(Has(78, 104, TileID.Dirt) && !Has(82, 104, TileID.Dirt) && actor.inventory[9].stack == 1,
            "replacing an unfinished edit carries its native tool interval into the new order");
        Order("停止");

        // The standalone harness does not populate the native content sample dictionaries.
        foreach (int item in new[] {ItemID.Wood, ItemID.StoneBlock, ItemID.WoodenSword, ItemID.IronBroadsword})
        {
            ContentSamples.ItemsByType.TryAdd(item, new Item(item));
            ContentSamples.ItemPersistentIdsByNetIds.TryAdd(item, $"Fixture/{item}");
        }
        ContentSamples.ItemsByType.TryAdd(ItemID.WoodWall, new Item(ItemID.WoodWall));
        actor.inventory[5] = new Item(ItemID.WoodWall, 3);
        Check(Goal("批量施工 81 104 4 1 铺满木墙", out string missing13) is false && missing13.Contains("×1"),
            "batch checks missing wall quantity before takeover");
        Order("批量施工 81 104 3 1 铺满木墙");
        for (int i = 0; i < 6 && actor.inventory[5].stack == 3; i++) Step(35);
        Check(actor.inventory[5].stack == 2 && Terraria.Main.tile[81, 104].WallType == WallID.Wood &&
            Terraria.Main.tile[82, 104].WallType == WallID.None, "one committed batch action per tick");
        Order("停止施工");
        Step(90);
        Check(actor.inventory[5].stack == 2 && Terraria.Main.tile[82, 104].WallType == WallID.None &&
            Construction().GetProperty("used").GetInt32() == 1, "cancel retains completed wall and clears pending edits");
        Work("批量施工 81 104 3 1 铺满木墙");
        Check(actor.inventory[5].IsAir && Terraria.Main.tile[83, 104].WallType == WallID.Wood,
            "reissued batch skips already confirmed walls");
        Order("批量施工 49 104 30 1 拆除泥土");
        Order("停止");
        for (int x = 24; x <= 58; x++) ConstructionTile(x, 87, TileID.Stone);
        int NewBox(int x, string name, int type, int count)
        {
            int index = WorldGen.PlaceChest(x, 86);
            Terraria.Main.chest[index].name = name;
            Terraria.Main.chest[index].item[0] = new Item(type) { stack = count };
            return index;
        }
        Chest woodBox = Terraria.Main.chest[NewBox(34, "工料箱", ItemID.Wood, 2)];
        Chest stoneBox = Terraria.Main.chest[NewBox(40, "石料箱", ItemID.StoneBlock, 10)];
        actor.position = new Vector2(37 * 16, 87 * 16 - actor.height);
        actor.itemAnimation = actor.itemTime = 0;
        for (int i = 0; i < 50; i++) actor.inventory[i] = new Item();
        int Stock(int item) => actor.inventory.Take(50).Where(i => i.type == item).Sum(i => i.stack);
        JsonElement Auto() => Pipe("status").GetProperty("state").GetProperty("autonomousCraft");
        void DriveAuto(string command, string status = "succeeded")
        {
            Order(command);
            for (int i = 0; i < 80 && Property(tasks, "CurrentGoalId") != null; i++) Step(36);
            if (Auto().GetProperty("status").GetString() != status) throw new InvalidOperationException($"{command}: {Auto()}");
        }
        Order("附近有哪些宝箱");
        Check(Goal("记忆库存 木材", out var unseen) is true && !unseen.Contains("工料箱"),
            "discovery alone does not disclose or snapshot a new chest's contents");
        Order("看看工料箱里有什么");
        Step();
        var savedFacilities = new Terraria.ModLoader.IO.TagCompound();
        Call(profile, "SaveWorldData", savedFacilities);
        using var facilityBytes = new MemoryStream();
        Terraria.ModLoader.IO.TagIO.ToStream(savedFacilities, facilityBytes, false);
        facilityBytes.Position = 0;
        var facilityRoundTrip = Terraria.ModLoader.IO.TagIO.FromStream(facilityBytes, false);
        var worldGuid = Terraria.Main.ActiveWorldFileData.UniqueId;
        Terraria.Main.ActiveWorldFileData.UniqueId = Guid.NewGuid();
        Call(profile, "LoadWorldData", facilityRoundTrip);
        Check(Goal("记忆库存 木材", out var wrongWorld) is true && !wrongWorld.Contains("工料箱"),
            "a different world cannot load the facility and stock memory");
        Terraria.Main.ActiveWorldFileData.UniqueId = worldGuid;
        Call(profile, "ClearWorld");
        Call(profile, "LoadWorldData", facilityRoundTrip);
        Check(Goal("记忆库存 木材", out var restoredStock) is true && restoredStock.Contains("工料箱") && restoredStock.Contains("历史可取 2"),
            "profile tag round-trip restores legally observed historical stock");

        Check(WorldGen.PlaceObject(36, 86, TileID.WorkBenches, mute: true), "native fixture installs a known workbench");
        Check(Terraria.Main.recipe.Take(Recipe.numRecipes).Any(recipe => recipe.createItem.type == ItemID.WoodWall &&
            recipe.createItem.stack == 4 && recipe.requiredTile.Contains(TileID.WorkBenches) &&
            recipe.requiredItem.Any(item => item.type == ItemID.Wood && item.stack == 1)),
            "the installed workbench recipe spends one wood for a batch of four walls");
        actor.inventory[0] = new Item(ItemID.Wood);
        const string wallSupplyOrder = "批量施工 37 86 3 1 铺满木墙，取料 工料箱";
        Order(wallSupplyOrder);
        CompleteConstruction(wallSupplyOrder, "failed");
        string noCraftReply = (string)Call(tasks, "DescribeActivity")!;
        Check(noCraftReply.Contains("允许制作") && Stock(ItemID.Wood) == 1 && woodBox.item[0].stack == 2 &&
            Enumerable.Range(37, 3).All(x => Terraria.Main.tile[x, 86].WallType == WallID.None),
            $"a raw-material-only construction explains the missing craft permission without spending stock ({noCraftReply})");
        Work(wallSupplyOrder + "，允许制作");
        Check(Stock(ItemID.Wood) == 0 && Stock(ItemID.WoodWall) == 1 && woodBox.item[0].stack == 2 &&
            Enumerable.Range(37, 3).All(x => Terraria.Main.tile[x, 86].WallType == WallID.Wood),
            "the same authorized construction uses three walls from a whole native batch of four");
        foreach (Item item in actor.inventory.Take(50).Where(item => item.type == ItemID.WoodWall)) item.TurnToAir();
        DriveAuto("autocraft 24 1", "failed");
        Check(woodBox.item[0].stack == 2 && Stock(ItemID.Wood) == 0,
            "historical stock conveys no autonomous transfer permission");
        Order("授权从工料箱取最多两个木材");
        Order("授权从石料箱取最多两个石块");
        actor.inventory[0] = new Item(ItemID.Wood);
        woodBox.item[0].TurnToAir(); // Simulate a change made after the last legal view.
        DriveAuto($"autocraft {ItemID.WoodenArrow} 50", "failed");
        Check(Stock(ItemID.Wood) == 1 && stoneBox.item[0].stack == 10 &&
            Goal("记忆库存 木材", out var refreshed) is true && !refreshed.Contains("工料箱"),
            "a stale snapshot cannot debit a chest and a legal revisit refreshes its contents");
        woodBox.item[0] = new Item(ItemID.Wood);
        DriveAuto($"autocraft {ItemID.WoodenArrow} 50");
        Check(Stock(ItemID.WoodenArrow) == 50 && woodBox.item[0].IsAir && stoneBox.item[0].stack == 8 &&
            Stock(ItemID.Wood) == 0 && Stock(ItemID.StoneBlock) == 0,
            "stale stock is refreshed and two authorized chests plus own balance settle a multi-material batch");
        Check(Goal("共享授权", out var allowance) is true && allowance.Contains("工料箱") &&
            allowance.Contains("剩余额度 1") && allowance.Contains("石料箱") && allowance.Contains("剩余额度 0"),
            "shared allowances debit only successful takes");
        Order("撤销共享授权");
        Check(Goal("共享授权", out var revoked) is true && revoked.Contains("无共享"), "explicit revocation clears live grants");
        woodBox.item[0] = new Item(ItemID.BorealWood);
        actor.inventory[10] = new Item(ItemID.Wood);
        actor.inventory[11] = new Item(ItemID.StoneBlock) { stack = 2 };
        Order($"share take {woodBox.x} {woodBox.y} {ItemID.BorealWood} 1");
        DriveAuto($"autocraft {ItemID.WoodenArrow} 50");
        Check(Stock(ItemID.WoodenArrow) == 100 && Stock(ItemID.Wood) == 0 && Stock(ItemID.BorealWood) == 0 &&
            woodBox.item[0].IsAir, "one recipe-group demand can mix owned wood with a shared variant");
        Order("撤销共享授权");

        actor.position = new Vector2(52 * 16, 87 * 16 - actor.height);
        Check(WorldGen.PlaceObject(49, 86, TileID.Furnaces, mute: true) &&
            WorldGen.PlaceObject(54, 86, TileID.Anvils, mute: true), "native fixture installs furnace and anvil");
        actor.inventory[0] = new Item(ItemID.IronOre) { stack = 24 };
        DriveAuto($"autocraft {ItemID.IronBroadsword} 1 equip");
        Check(Stock(ItemID.IronOre) == 0 && Stock(ItemID.IronBar) == 0 &&
            actor.HeldItem.type == ItemID.IronBroadsword && Auto().GetProperty("completed").GetArrayLength() == 2,
            "recursive plan smelts native intermediate bars and equips the actual final sword");

        for (int x = 105; x <= 120; x++) ConstructionTile(x, 95, TileID.Stone);
        actor.position = new Vector2(112 * 16, 95 * 16 - actor.height);
        actor.inventory[0] = new Item(ItemID.Wood) { stack = 11 };
        DriveAuto("自主制作四个木墙，允许在 115 94 放置工作台");
        Check(Has(115, 94, TileID.WorkBenches) && Has(116, 94, TileID.WorkBenches) &&
            Stock(ItemID.WoodWall) == 4 && Stock(ItemID.WorkBench) == 0 && Stock(ItemID.Wood) == 0,
            "authorized deployment crafts and installs a native bench, then uses actual adjacency");

        for (int i = 0; i < 50; i++) actor.inventory[i] = new Item();
        DriveAuto($"autocraft {ItemID.Wood} 1", "failed");
        Check(Auto().GetProperty("completed").GetArrayLength() == 0 && Stock(ItemID.Wood) == 0,
            "reversible recipes cannot make wood from cyclic empty inputs");

        woodBox.item[0] = new Item(ItemID.Wood) { stack = 7 };
        actor.position = new Vector2(37 * 16, 87 * 16 - actor.height);
        Order("附近有哪些宝箱");
        Order("授权从工料箱取最多七个木材");
        Order("自主制作一把木剑");
        Step();
        Order("撤销共享授权");
        Step(50);
        Check(Auto().GetProperty("status").GetString() == "cancelled" && woodBox.item[0].stack == 7 && Stock(ItemID.Wood) == 0,
            "revocation during an autonomous visit prevents all old transfers");

        Vector2 workPosition = new(30 * 16 - 38, 41 * 16 - 42);
        actor.position = workPosition;
        actor.inventory[0] = new Item(ItemID.CopperAxe);
        actor.inventory[1] = new Item(ItemID.Wood) { stack = 3 };
        for (int y = 36; y <= 40; y++) ConstructionTile(29, y, TileID.Trees);
        ConstructionTile(29, 41, TileID.Grass);
        Tile bench = Terraria.Main.tile[(int)(actor.Center.X / 16) + 2, (int)(actor.Bottom.Y / 16) - 1];
        bench.TileType = TileID.WorkBenches;
        bench.HasTile = true;
        Order("自主制作一把木剑并装备");
        object? autoGoalId = Property(tasks, "CurrentGoalId");
        Pipe("host-heartbeat");
        Order("让模型向右走三秒");
        var autoPending = Poll();
        Check(Equals(Property(tasks, "CurrentGoalId"), autoGoalId) && Accepted(Pipe("goal-ack", autoPending, "accepted")),
            "autonomous crafting retains the goal through model acknowledgment");
        Step();
        Step();
        var autoHarvest = tasks.GetType().GetField("woodCollection", all)!.GetValue(tasks)!;
        var autoRequest = JsonSerializer.SerializeToElement(Property(autoHarvest, "Outcome"));
        var childHarvest = JsonSerializer.SerializeToElement(Call(autoHarvest, "Snapshot"));
        Check(childHarvest.GetProperty("parentTaskId").GetString() == (string?)Property(tasks, "CurrentGoalId") &&
            childHarvest.GetProperty("deadlineTick").GetUInt64() <= Auto().GetProperty("deadline").GetUInt64() &&
            autoRequest.GetProperty("id").GetString() != childHarvest.GetProperty("parentTaskId").GetString(),
            "a harvest subtask has its own identity and a deadline bounded by its actual parent");
        Check(autoRequest.GetProperty("requested").GetInt32() == 4, "autonomous material preparation starts a bounded native wood subtask");
        var autoDrop = new Item(ItemID.Wood) { stack = 4, active = true };
        Terraria.Main.item[dropIndex] = autoDrop;
        Call(tasks, "ObserveWoodDrop", autoDrop, (Point)autoHarvest.GetType().GetField("tree", all)!.GetValue(autoHarvest)!);
        Call(actor, "PickupItem", actor.whoAmI, dropIndex, autoDrop);
        Terraria.Main.item[dropIndex] = new Item();
        for (int i = 0; i < 12 && Property(tasks, "CurrentGoalId") != null; i++) Step(36);
        Check(Auto().GetProperty("status").GetString() == "succeeded" && Stock(ItemID.Wood) == 0 &&
            actor.HeldItem.type == ItemID.WoodenSword && Auto().GetProperty("completed").GetArrayLength() == 2,
            "actual native pickup settles the wood subtask before the parent crafts and equips");
        Order("停止");
        Check(!Accepted(Pipe("/tpa right 1", autoPending)), "player stop invalidates a model waiting across local completion");

        actor.inventory[1] = new Item(ItemID.Wood) { stack = 7 };
        int previousSwords = Swords();
        long revisionBeforeQuestion = (long)Property(demo, "StopRevision")!;
        Order("木剑怎么做？");
        Check(Goal("制作木剑？", out _) is false && Goal("让模型制作木剑?", out _) is false &&
            Swords() == previousSwords && Stock(ItemID.Wood) == 7 &&
            (long)Property(demo, "StopRevision")! == revisionBeforeQuestion,
            "plain and delegated crafting questions leave inventory and task authority unchanged");

        for (int x = 18; x <= 35; x++) ConstructionTile(x, 41, TileID.Grass);
        actor.position = new Vector2(24 * 16, 41 * 16 - actor.height);
        actor.statLife = 5;
        actor.inventory[0] = new Item(ItemID.WoodenSword);
        actor.selectedItem = 0;
        Terraria.Main.npc[1] = threat;
        threat.active = true;
        threat.position = new Vector2(actor.position.X + 28, actor.position.Y + 12);
        threat.velocity = new Vector2(-3, 0);
        Order("在 22 40 放置木材");
        Step();
        var suspendedBuild = TaskState().GetProperty("worldWork");
        Check(Activity().Contains("暂停") && !Has(22, 40, TileID.WoodBlock) &&
            Stock(ItemID.Wood) == 7 && actor.controlUseItem && actor.HeldItem.type == ItemID.WoodenSword,
            "construction yields to imminent defense before touching the world or materials");
        Check(suspendedBuild.GetProperty("status").GetString() == "paused" &&
            suspendedBuild.GetProperty("reasonCode").GetString() == "hostile",
            "shared task status identifies a paused construction and its interruption cause");
        threat.active = false;
        Step(89);
        Check(!Has(22, 40, TileID.WoodBlock), "construction waits for the safe window");
        threat.active = true;
        Step();
        var secondDanger = TaskState().GetProperty("worldWork");
        Check(secondDanger.GetProperty("deadlineTick").GetUInt64() == suspendedBuild.GetProperty("deadlineTick").GetUInt64() &&
            secondDanger.GetProperty("safeAfterTick").GetUInt64() > suspendedBuild.GetProperty("safeAfterTick").GetUInt64(),
            "repeated danger restarts the safe window without extending the standalone work deadline");
        threat.active = false;
        Step(89);
        Check(!Has(22, 40, TileID.WoodBlock), "the second danger cannot leave the old resume time valid");
        Step();
        Check(!Has(22, 40, TileID.WoodBlock), "construction starts a fresh swing before editing when the safe window ends");
        CompleteConstruction("construction after the safe window");
        Check(Has(22, 40, TileID.WoodBlock) && Stock(ItemID.Wood) == 6 && BuildStatus() == "succeeded",
            "construction resumes the same edit once after the safe window");
        var buildTerminal = TaskState().GetProperty("lastWorldWork");
        Order("停止");
        Check(Has(22, 40, TileID.WoodBlock) && Stock(ItemID.Wood) == 6 &&
            buildTerminal.GetProperty("id").GetString() == suspendedBuild.GetProperty("id").GetString() &&
            TaskState().GetProperty("lastWorldWork").GetProperty("reasonCode").GetString() == "edit_confirmed",
            "stopping after the commit preserves the tile, material cost and terminal result");

        actor.position = new Vector2(37 * 16, 87 * 16 - actor.height);
        Order("附近有哪些宝箱");
        Order("授权从工料箱取最多七个木材");
        Order("授权从石料箱取最多两个石块");
        woodBox.item[0].TurnToAir();
        int oldX = woodBox.x, oldY = woodBox.y;
        WorldGen.KillTile(oldX, oldY);
        Check(Chest.FindChest(oldX, oldY) == -1, "old shared chest is removed by the game");
        Chest rebuiltBox = Terraria.Main.chest[NewBox(oldX, "重建箱", ItemID.Wood, 9)];
        Order("附近有哪些宝箱");
        Check(Goal($"share refresh {rebuiltBox.x} {rebuiltBox.y}", out _) is false &&
            Goal("授权从重建箱取最多七个木材", out var newGrant) is true && newGrant.Contains("已授权") &&
            Goal("共享授权", out var remainingGrants) is true && remainingGrants.Contains("石料箱"),
            "replacement chest needs and can receive its own grant without revoking other chests");

        for (int i = 0; i < 50; i++) actor.inventory[i] = new Item();
        actor.position = new Vector2(38 * 16, 87 * 16 - actor.height);
        Order("自主制作一把木剑");
        Step();
        Check(Auto().GetProperty("activity").GetString()!.Contains("复查共享箱"), "shared chest visit starts before danger");
        threat.active = true;
        threat.velocity = Vector2.Zero;
        threat.position = new Vector2(actor.position.X + 10, actor.position.Y + 4);
        Step();
        Step(1200);
        Check(Activity().Contains("暂停") && rebuiltBox.item[0].stack == 9, "paused shared visit makes no transfer");
        threat.active = false;
        Step(90);
        for (int i = 0; i < 12 && Property(tasks, "CurrentGoalId") != null; i++) Step(36);
        Check(Auto().GetProperty("status").GetString() == "succeeded" && rebuiltBox.item[0].stack == 2 &&
            Swords() == 1 && Stock(ItemID.Wood) == 0, "shared visit keeps its time budget through danger and settles once");
        Check(Goal("授权从重建箱取最多七个木材", out var repeatedGrant) is true && repeatedGrant.Contains("剩余额度 0"),
            "retries of a grant for the same live chest do not refill a spent allowance");

        actor.inventory[4] = new Item(ItemID.Wood) { stack = 2 };
        threat.active = true;
        Order("把两个木材存回重建箱");
        Step();
        Check(Activity().Contains("暂停") && rebuiltBox.item[0].stack == 2 && Stock(ItemID.Wood) == 2,
            "standalone chest transfer also yields before editing inventory");
        Order("停止");
        threat.active = false;
        Step(100);
        Check(rebuiltBox.item[0].stack == 2 && Stock(ItemID.Wood) == 2,
            "stop revokes a paused chest transfer before the safe window");
        Check(TaskState().GetProperty("lastWorldWork").GetProperty("status").GetString() == "cancelled",
            "stopping paused chest work records one terminal result");

        threat.active = true;
        Order("把一个木材存回重建箱");
        Step();
        Step(1200);
        var timedOutChest = TaskState().GetProperty("lastWorldWork");
        threat.active = false;
        Step(90);
        Check(timedOutChest.GetProperty("reasonCode").GetString() == "deadline" &&
            TaskState().GetProperty("worldWork").ValueKind == JsonValueKind.Null &&
            rebuiltBox.item[0].stack == 2 && Stock(ItemID.Wood) == 2,
            "standalone chest work expires even under continuous danger and cannot resume later");
        Order("把两个木材存回重建箱");
        actor.dead = true;
        Step();
        actor.dead = false;
        Step(90);
        Check(TaskState().GetProperty("lastWorldWork").GetProperty("reasonCode").GetString() == "actor_dead" &&
            rebuiltBox.item[0].stack == 2 && Stock(ItemID.Wood) == 2 && !actor.controlUseItem,
            "death releases the world order before it can edit either inventory");

        Order("撤销共享授权");
        Order("授权从重建箱取最多两个木材");
        actor.inventory[4].stack = 5;
        owner.chest = Chest.FindChest(rebuiltBox.x, rebuiltBox.y);
        DriveAuto("自主制作一把木剑", "failed");
        Check(Auto().GetProperty("reason").GetString()!.Contains("真人正在操作该宝箱") &&
            rebuiltBox.item[0].stack == 2 && Stock(ItemID.Wood) == 5 && Swords() == 1,
            "a failed shared visit preserves its reason and commits no additional craft");
        owner.chest = -1;


        var areaType = asm.GetType("TerrariaPlayerAgent.Common.ConstructionArea")!;
        object?[] corners = [new Point(93, 109), new Point(90, 109), null];
        Check((bool)areaType.GetMethod("TryFromCorners", all)!.Invoke(null, corners)! &&
            corners[2] is Rectangle { X: 90, Y: 109, Width: 4, Height: 1 },
            "wand corners are inclusive and work in reverse click order");
        object?[] oversized = ["施工选区 90 109 25 1 工作台", null, null];
        Check(!(bool)areaType.GetMethod("TryParse", all)!.Invoke(null, oversized)!,
            "the server rejects an oversized wand selection");

        var wandSelection = New("ConstructionWandSelection");
        (Rectangle Bounds, string? Label, bool CanLock)? WandVisual(Point mouse) =>
            ((Rectangle, string?, bool)?)Call(wandSelection, "GetVisualSelection", mouse);
        foreach (var (first, last, size, action) in new[]
        {
            (new Point(90, 108), new Point(96, 108), new Point(7, 1), "搭平台"),
            (new Point(104, 113), new Point(92, 107), new Point(13, 7), "建木屋")
        })
        {
            Call(wandSelection, "OnEnterWorld");
            Call(wandSelection, "Click", true, first);
            Call(wandSelection, "Click", false, first);
            Rectangle expected = new(Math.Min(first.X, last.X), Math.Min(first.Y, last.Y), size.X, size.Y);
            string label = $"{size.X} × {size.Y}";
            var preview = WandVisual(last);
            Check(preview == (expected, label, true) && expected.Contains(first) && expected.Contains(last) &&
                Property(wandSelection, "Area") == null,
                $"the unlocked wand follows the cursor with both endpoints and a live {label} label ({preview})");
            Check(WandVisual(first) is { Label: "1 × 1", CanLock: true }, "the first wand corner counts as its own cell");
            Call(wandSelection, "Click", false, last);
            Check(WandVisual(last + new Point(4, 4)) == preview && Equals(Property(wandSelection, "Area"), expected),
                $"the locked {label} wand stays put and keeps its label after moving the mouse");
            string command = (string)areaType.GetMethod("SelectionCommand", all)!.Invoke(null, [expected, action])!;
            object?[] payload = [command, null, null];
            Check(areaType.GetMethod("TryParse", all)!.Invoke(null, payload) is true && Equals(payload[1], expected) && Equals(payload[2], action),
                $"the displayed {label} matches the actual server selection for {action}");
        }
        Call(wandSelection, "OnEnterWorld");
        Call(wandSelection, "Click", true, new Point(70, 100));
        Call(wandSelection, "Click", false, new Point(70, 100));
        Point tooFar = new(94, 100);
        Check(WandVisual(tooFar) is { Label: "25 × 1", CanLock: false }, "an oversized preview still shows its real dimensions as invalid");
        Call(wandSelection, "Click", false, tooFar);
        Check(Property(wandSelection, "Area") == null && WandVisual(new Point(76, 100)) is { Label: "7 × 1", CanLock: true },
            "an invalid second corner keeps the first corner available for another selection");

        for (int x = 88; x <= 95; x++) ConstructionTile(x, 110, TileID.Stone);
        actor.position = new Vector2(88 * 16, 110 * 16 - actor.height);
        var benchItem = actor.inventory[6] = new Item(ItemID.WorkBench);
        var find = areaType.GetMethod("FindPlacement", all)!;
        Check(find.Invoke(null, [actor, benchItem, new Rectangle(90, 109, 1, 1)]) == null,
            "a workbench cannot extend outside a one-tile wand selection");
        object? request = find.Invoke(null, [actor, benchItem, corners[2]]);
        Check(request != null, "an open selection with native support yields a valid furniture target");
        var worldConstruction = asm.GetType("TerrariaPlayerAgent.Common.WorldConstruction")!;
        object? placed = worldConstruction.GetMethod("Place", all)!.Invoke(null, [actor, request, benchItem, 6, (Func<bool>)(() => true)]);
        Check(placed != null && (string)Property(placed, "Status")! == "succeeded" && actor.inventory[6].IsAir &&
            Enumerable.Range(90, 4).Count(x => Has(x, 109, TileID.WorkBenches)) == 2 &&
            !Has(89, 109, TileID.WorkBenches) && !Has(94, 109, TileID.WorkBenches),
            "the registered workbench placement consumes one item wholly within the selected tiles");

    }
}
