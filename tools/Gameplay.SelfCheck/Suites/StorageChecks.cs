using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace TerrariaPlayerAgent.GameplaySelfCheck;

internal sealed partial class GameplayFixture
{
    internal void RunStorage()
    {
        // Batch 11A. Use the same server goal, clock, storage objects and recipe table.
        for (int x = 19; x <= 85; x++) ConstructionTile(x, 87, TileID.Stone);
        if (!WorldGen.PlaceObject(36, 86, TileID.WorkBenches, mute: true))
            throw new InvalidOperationException("storage fixture failed to place workbench");
        Chest rebuiltBox = Terraria.Main.chest[NewBox(34, "重建箱", ItemID.Wood, 9)];
        Chest stoneBox = Terraria.Main.chest[NewBox(40, "石料箱", ItemID.StoneBlock, 10)];
        actor.position = new Vector2(37 * 16, 87 * 16 - actor.height);
        for (int i = 0; i < 50; i++) actor.inventory[i] = new Item();
        foreach (var box in new[] { rebuiltBox, stoneBox })
            for (int i = 0; i < box.item.Length; i++) box.item[i] = new Item();
        JsonElement WarehouseResult() => TaskState().GetProperty("lastWorldWork");
        JsonElement SortWarehouse(string command, string expected = "succeeded")
        {
            Order(command);
            for (int k = 0; k < 140 && Property(tasks, "CurrentGoalId") != null; k++) Step(30);
            var result = WarehouseResult();
            if (Property(tasks, "CurrentGoalId") != null || result.GetProperty("status").GetString() != expected)
                throw new Exception($"{command}: {result} / {Activity()}");
            return result.GetProperty("evidence");
        }
        const string sort = "整理仓库 区域 33 84 10 4";
        rebuiltBox.item[1] = new Item(ItemID.Wood, 7);
        rebuiltBox.item[3] = new Item(ItemID.StoneBlock, 3);
        rebuiltBox.item[4] = new Item(ItemID.WoodenSword) { prefix = PrefixID.Legendary };
        stoneBox.item[2] = new Item(ItemID.Wood, 5);
        stoneBox.item[3] = new Item(ItemID.IronBroadsword);
        stoneBox.item[6] = new Item(ItemID.WoodenSword);
        stoneBox.item[9] = new Item(ItemID.Wood, 2) { favorited = true };
        Check(Goal(sort + "？", out _) is false && Goal(sort + " 允许仓库取料", out _) is false,
            "warehouse questions and unscoped spending do not grant write access");
        Order(sort);
        for (int k = 0; k < 6 && actor.inventory[49].IsAir; k++) Step();
        Check(!actor.inventory[49].IsAir && Goal("仓库进度", out var progress) is true && progress.Contains("已查"),
            "warehouse uses a real backpack slot and exposes progress");
        Order("停止");
        Step();
        Check(WarehouseResult().GetProperty("status").GetString() == "cancelled" &&
            WarehouseResult().GetProperty("description").GetString()!.Contains("第 50 格") && !actor.inventory[49].IsAir,
            "cancelling between chests preserves and reports the actual load");
        var cargoBox = actor.inventory[49].type == ItemID.Wood ? stoneBox : rebuiltBox;
        (cargoBox.item[12], actor.inventory[49]) = (actor.inventory[49], cargoBox.item[12]);
        var sorted = SortWarehouse(sort);
        Check(sorted.GetProperty("moved").GetInt32() == 2 && rebuiltBox.item.Any(i => i.type == ItemID.Wood && i.stack == 12) &&
            stoneBox.item.Count(i => i.type == ItemID.WoodenSword) == 2 && stoneBox.item.Any(i => i.prefix == PrefixID.Legendary) &&
            stoneBox.item[9].favorited && stoneBox.item[9].stack == 2 && actor.inventory[49].IsAir,
            "mixed chests consolidate compatible stacks, preserve prefixes and leave protected items in place");
        Check(rebuiltBox.name == "建筑材料" && buildPackets.Any(p => p.Type == MessageID.ChestName && p.X == rebuiltBox.x) &&
            Goal("记忆库存 木材", out var remembered) is true && remembered.Contains("历史可取 12"),
            "warehouse updates native name, outgoing packet and stock memory");
        var repeated = SortWarehouse(sort);
        Check(repeated.GetProperty("moved").GetInt32() == 0 && repeated.GetProperty("renamed").GetInt32() == 0,
            "second pass requires no transport or rename");
        Order(sort);
        owner.chest = Chest.FindChest(rebuiltBox.x, rebuiltBox.y);
        Step();
        owner.chest = -1;
        Check(WarehouseResult().GetProperty("description").GetString()!.Contains("真人") && Stock(ItemID.Wood) == 0,
            "a player opening an accepted chest prevents the visit");

        actor.inventory[1] = new Item(ItemID.Wood, 4) { material = true };
        actor.inventory[2] = new Item(ItemID.Wood, 2) { material = true, favorited = true };
        Check(SortWarehouse(sort + " 存入材料").GetProperty("deposited").GetInt32() == 1 &&
            actor.inventory[1].IsAir && actor.inventory[2].stack == 2 && rebuiltBox.item.Any(i => i.type == ItemID.Wood && i.stack == 16),
            "explicit material deposit uses compatible storage and keeps favorites");

        var emptySelection = Activator.CreateInstance(asm.GetType("TerrariaPlayerAgent.Common.IntentSelection")!)!;
        string Speak(string text, string token = "") =>
            (string)Call(tasks, "RouteCompanionMessage", 0, text, actor, emptySelection, token)!;
        actor.inventory[1] = new Item(ItemID.Wood, 3) { material = true };
        Check(Speak(sort + " 存入材料").Contains("1 堆"), "warehouse offer discloses the selected material stack");
        string offer = (string)Property(tasks, "LatestGoalId")!;
        actor.inventory[1].stack++;
        Check(Speak("确认", offer).Contains("待存材料已变化") && Property(tasks, "CurrentGoalId") == null,
            "changed material stack rejects the offer");
        Speak(sort + " 存入材料");
        offer = (string)Property(tasks, "LatestGoalId")!;
        actor.inventory[3] = new Item(ItemID.Wood, 5) { material = true };
        Check(Speak("确认", offer).Contains("已接收"), "confirming the original material selection starts sorting");
        for (int k = 0; k < 140 && Property(tasks, "CurrentGoalId") != null; k++) Step(30);
        Check(Property(tasks, "CurrentGoalId") == null && WarehouseResult().GetProperty("status").GetString() == "succeeded" &&
            actor.inventory[1].IsAir && actor.inventory[2].stack == 2 && actor.inventory[3].stack == 5 &&
            rebuiltBox.item.Any(i => i.type == ItemID.Wood && i.stack == 20),
            "ordinary warehouse excludes materials picked up after the offer");
        actor.inventory[3] = new Item();

        for (int i = 0; i < rebuiltBox.item.Length; i++) rebuiltBox.item[i] = new Item();
        for (int i = 0; i < stoneBox.item.Length - 1; i++) stoneBox.item[i] = new Item(ItemID.Wood) { favorited = true };
        stoneBox.item[^1] = new Item();
        for (int i = 0; i < 3; i++) rebuiltBox.item[i] = new Item(ItemID.CopperPickaxe);
        rebuiltBox.item[3] = new Item(ItemID.WoodenSword);
        rebuiltBox.item[4] = new Item(ItemID.WoodenBow);
        var compact = SortWarehouse(sort);
        Check(compact.GetProperty("moved").GetInt32() == 0 &&
            rebuiltBox.item.Count(item => item.type is ItemID.WoodenSword or ItemID.WoodenBow) == 2 &&
            stoneBox.item.Take(stoneBox.item.Length - 1).All(item => item.type == ItemID.Wood && item.favorited && item.stack == 1) &&
            stoneBox.item[^1].IsAir,
            $"a one-slot secondary box does not split a category that fits together in the current box ({compact})");

        for (int i = 0; i < 49; i++) actor.inventory[i] = new Item(ItemID.WoodenSword);
        for (int i = 0; i < rebuiltBox.item.Length; i++)
        {
            rebuiltBox.item[i] = new Item(i == 0 ? ItemID.WoodenSword : ItemID.CopperPickaxe);
            stoneBox.item[i] = new Item(i == 0 ? ItemID.CopperPickaxe : ItemID.WoodenSword);
        }
        Check(SortWarehouse(sort).GetProperty("moved").GetInt32() == 2 && actor.inventory[49].IsAir &&
            rebuiltBox.item.All(i => i.type == ItemID.CopperPickaxe) && stoneBox.item.All(i => i.type == ItemID.WoodenSword),
            "two full containers exchange through a single available backpack slot");
        for (int i = 0; i < 50; i++) actor.inventory[i] = new Item();

        Item MarkedWood(int mark)
        {
            var modItem = new WarehouseSample { Mark = mark };
            typeof(Terraria.ModLoader.ModType).GetField("<Mod>k__BackingField", all)!.SetValue(modItem, new WarehouseSampleMod());
            var wood = new Item(ItemID.Wood, 3);
            typeof(Item).GetProperty("ModItem", all)!.SetValue(wood, modItem);
            return wood;
        }
        Item[] marked = [MarkedWood(1)], otherMark = [MarkedWood(2)];
        Check(transfer.Invoke(null, [marked, 1, otherMark, 1, ItemID.Wood, 3, (Func<bool>)(() => true)]) is string &&
            marked[0].stack == 3 && otherMark[0].stack == 3,
            "identical type and prefix with distinct serialized ModItem data cannot merge");

        for (int i = 0; i < rebuiltBox.item.Length; i++) rebuiltBox.item[i] = new Item();
        for (int i = 0; i < 8; i++)
        {
            rebuiltBox.item[i] = new Item(ItemID.WoodenSword);
            rebuiltBox.item[i + 8] = new Item(ItemID.CopperPickaxe);
        }
        actor.position = new Vector2(36 * 16, 87 * 16 - actor.height);
        const string grow = "整理仓库 区域 31 84 5 4 扩容";
        SortWarehouse("整理仓库 区域 34 85 2 2 扩容", "partial");
        Check(WarehouseResult().GetProperty("description").GetString()!.Contains("位置"), "no space is reported without spending");
        SortWarehouse(grow, "partial");
        Check(WarehouseResult().GetProperty("description").GetString()!.Contains("缺少"), "no materials produces a partial result");
        rebuiltBox.item[20] = new Item(ItemID.Wood, 8);
        actor.inventory[0] = new Item(ItemID.IronBar, 2);
        var grown = SortWarehouse(grow + " 允许仓库取料");
        Check(grown.GetProperty("built").GetInt32() == 1 && grown.GetProperty("made").GetInt32() == 1 &&
            Stock(ItemID.IronBar) == 0 && Stock(ItemID.Wood) == 0 && Stock(ItemID.Chest) == 0 &&
            rebuiltBox.item.Count(i => !i.IsAir) == 8 && Terraria.Main.chest.Any(b => b != null && b.x < 34 && b.y == 85 &&
                b.item.Count(i => !i.IsAir) == 8 && b.name != rebuiltBox.name),
            "real chest recipe consumes authorized wood and own bars, registers, names and uses the new container");
        Check(SortWarehouse(grow).GetProperty("built").GetInt32() == 0, "stable warehouse does not expand again");
        // 11B uses the live recipe table and real game objects. The synthetic recipes
        // below occupy unused registry slots only for this isolated fixture.
        void BatchChecks()
        {
            void EmptyPack()
            {
                for (int i = 0; i < 50; i++) actor.inventory[i] = new Item();
            }
            JsonElement Batch(string command, string status = "succeeded")
            {
                Order(command);
                for (int tick = 0; tick < 180 && Property(tasks, "CurrentGoalId") != null; tick++) Step(12);
                var work = WarehouseResult();
                if (Property(tasks, "CurrentGoalId") != null || work.GetProperty("status").GetString() != status)
                    throw new Exception($"{command} {Activity()} {work.GetProperty("description").GetString()} {work.GetProperty("status")}");
                return work.GetProperty("evidence");
            }
            (JsonElement Evidence, List<string> Replies, List<string> Speech) CaptureBatch(string command, string status = "succeeded")
            {
                var socket = new RecordingSocket();
                var remote = Netplay.Clients[owner.whoAmI];
                var before = remote.Socket;
                var ambientType = asm.GetType("TerrariaPlayerAgent.Common.AmbientReactions")!;
                var ambient = typeof(Terraria.ModLoader.ModContent).GetMethods().Single(method =>
                    method.Name == "GetInstance" && method.IsGenericMethodDefinition)
                    .MakeGenericMethod(ambientType).Invoke(null, null)!;
                Call(ambient, "OnWorldUnload");
                remote.Socket = socket;
                Field(probe, "controllerSocket", socket);
                try
                {
                    JsonElement evidence = Batch(command, status);
                    var replies = new List<string>();
                    var speech = new List<string>();
                    foreach (byte[] packet in socket.Packets)
                    {
                        if (packet.Length < 5 || packet[2] != 250 || packet[3] != 1) continue;
                        using var reader = new BinaryReader(new MemoryStream(packet));
                        reader.BaseStream.Position = 4;
                        switch (reader.ReadByte())
                        {
                            case 3: replies.Add(reader.ReadString()); break;
                            case 8:
                                reader.ReadByte(); // channel
                                reader.ReadByte(); // presentation flags
                                speech.Add(reader.ReadString());
                                break;
                        }
                    }
                    return (evidence, replies, speech);
                }
                finally
                {
                    remote.Socket = before;
                    Field(probe, "controllerSocket", before);
                }
            }
            int originalCount = Recipe.numRecipes;
            var saved = Terraria.Main.recipe.Skip(originalCount).Take(24).ToArray();
            Recipe Register(Item result, params Item[] ingredients)
            {
                var recipe = (Recipe)Activator.CreateInstance(typeof(Recipe), all, null, new object?[] { null }, null)!;
                recipe.createItem = result;
                recipe.requiredItem.AddRange(ingredients);
                Terraria.Main.recipe[Recipe.numRecipes++] = recipe;
                return recipe;
            }
            EmptyPack();
            actor.position = new Vector2(36 * 16, 87 * 16 - actor.height);
            var outbox = Terraria.Main.chest.Single(b => b != null && b.x < 34 && b.y == 85);
            foreach (var b in new[] { rebuiltBox, stoneBox, outbox })
                for (int slot = 0; slot < b.item.Length; slot++) b.item[slot] = new Item();
            rebuiltBox.name = "原木箱";
            stoneBox.name = "备用箱";
            outbox.name = "交付箱";
            rebuiltBox.item[0] = new Item(ItemID.Wood, 7);
            stoneBox.item[0] = new Item(ItemID.Wood, 10);
            actor.inventory[0] = new Item(ItemID.WoodenBow);
            Order("准备 木剑，取料 原木箱");
            Step();
            rebuiltBox.name = "改名";
            Step();
            Check(Property(tasks, "CurrentGoalId") == null && rebuiltBox.item[0].stack == 7 && Swords() == 0,
                "a changed binding cancels the active preparation before taking materials");
            rebuiltBox.name = "原木箱";
            var preparation = Batch("准备 木剑、木弓，取料 原木箱、备用箱，存入 交付箱");
            Check(preparation.GetProperty("made").GetInt32() == 1 && preparation.GetProperty("deposited").GetInt32() == 2 &&
                rebuiltBox.item[0].stack + stoneBox.item[0].stack == 10 &&
                outbox.item.Any(i => i.type == ItemID.WoodenSword) && outbox.item.Any(i => i.type == ItemID.WoodenBow),
                "plan uses authorized material and existing bow, delivering each exactly once");
            EmptyPack();
            for (int slot = 0; slot < outbox.item.Length; slot++) outbox.item[slot] = new Item();
            rebuiltBox.item[0] = new Item(ItemID.Wood, 7);
            stoneBox.item[0] = new Item(ItemID.Wood, 10);
            var delivery = CaptureBatch("批量制作 木剑、木弓，取料 原木箱、备用箱，存入 交付箱");
            var receipt = delivery.Evidence;
            Check(receipt.GetProperty("made").GetInt32() == 2 && receipt.GetProperty("deposited").GetInt32() == 2 &&
                rebuiltBox.item[0].stack + stoneBox.item[0].stack == 0 && outbox.item.Any(i => i.type == ItemID.WoodenSword) &&
                outbox.item.Any(i => i.type == ItemID.WoodenBow), "two authorized sources supply a batch and exact equipment reaches its destination");
            string deliveredSword = Lang.GetItemNameValue(ItemID.WoodenSword) + "×1";
            string deliveredBow = Lang.GetItemNameValue(ItemID.WoodenBow) + "×1";
            bool Details(string text) => text.Contains("交付箱") && text.Contains(deliveredSword) && text.Contains(deliveredBow);
            Check(delivery.Speech.Count == 1 && Details(delivery.Speech[0]) && delivery.Replies.Any(Details),
                $"the completed batch tells the player what reached the named box (speech={string.Join("|", delivery.Speech)})");
            var boxDelivery = receipt.GetProperty("boxDelivery");
            Check(boxDelivery.GetProperty("Name").GetString() == outbox.name && boxDelivery.GetProperty("x").GetInt32() == outbox.x &&
                boxDelivery.GetProperty("y").GetInt32() == outbox.y && boxDelivery.GetProperty("items").EnumerateArray()
                    .Select(item => (item.GetProperty("itemType").GetInt32(), item.GetProperty("quantity").GetInt32()))
                    .SequenceEqual(new[] { ((int)ItemID.WoodenSword, 1), ((int)ItemID.WoodenBow, 1) }),
                "the named delivery receipt records the actual box coordinates and both committed quantities");
            actor.inventory[0] = new Item(ItemID.Wood, 10);
            var partial = Batch("批量制作 木剑、木剑", "partial");
            Check(partial.GetProperty("made").GetInt32() == 1 && Stock(ItemID.WoodenSword) == 1 && Stock(ItemID.Wood) == 3,
                "a partial order cannot promise the same ten wood to two swords");
            EmptyPack();
            actor.inventory[0] = new Item(ItemID.Wood, 14);
            Order("批量制作 木剑、木剑");
            for (int k = 0; k < 6 && Stock(ItemID.WoodenSword) == 0; k++) Step();
            Order("停止");
            Step(60);
            Check(Stock(ItemID.WoodenSword) == 1 && Stock(ItemID.Wood) == 7 &&
                WarehouseResult().GetProperty("status").GetString() == "cancelled", "stop keeps the first output and cancels all remaining debits");

            EmptyPack();
            var oldPosition = owner.position;
            owner.position = actor.position;
            int held = owner.inventory[0].stack;
            actor.inventory[0] = new Item(ItemID.Wood, 7);
            int ground = Terraria.Main.item.Count(i => i.active && i.type == ItemID.WoodenSword);
            var stackRecipient = new Player();
            for (int i = 0; i < 50; i++) stackRecipient.inventory[i] = new Item(ItemID.WoodenSword);
            var arrows = new Item(ItemID.WoodenArrow);
            stackRecipient.inventory[0] = new Item(ItemID.WoodenArrow, arrows.maxStack - 2);
            var fits = asm.GetType("TerrariaPlayerAgent.Common.WorldNpcShop")!.GetMethod("CanFitInInventory", all)!;
            Check((bool)fits.Invoke(null, [stackRecipient, arrows, 2])! && !(bool)fits.Invoke(null, [stackRecipient, arrows, 3])!,
                "recipient can accept exactly remaining arrow stack capacity without empty slots");
            var handoff = Batch("帮我制作一把木剑，交给我", "partial");
            Check(handoff.GetProperty("dropped").GetInt32() == 1 && Stock(ItemID.WoodenSword) == 0 &&
                Terraria.Main.item.Count(i => i.active && i.type == ItemID.WoodenSword) == ground + 1 &&
                Terraria.Main.item.Any(i => i.active && i.type == ItemID.WoodenSword &&
                    i.playerIndexTheItemIsReservedFor == owner.whoAmI && i.noGrabDelay == 30) &&
                owner.inventory[0].stack == held, "recipient handoff confirms a physical drop without writing human inventory");
            owner.position = oldPosition;
            EmptyPack();
            for (int slot = 0; slot < 50; slot++) actor.inventory[slot] = new Item(ItemID.Wood, 8);
            Batch("批量制作 木剑", "failed");
            Check(Stock(ItemID.Wood) == 400, "a full backpack cannot lose a partial ingredient stack");
            EmptyPack();

            actor.inventory[0] = new Item(ItemID.Wood, 100);
            Batch("帮我制作一套木甲");
            Check(Stock(ItemID.WoodHelmet) == 1 && Stock(ItemID.WoodBreastplate) == 1 && Stock(ItemID.WoodGreaves) == 1,
                "unique armor family expands to three actual registered recipes");
            EmptyPack();
            // Real Night's Edge chain, including the volcanic sword precursor.
            Check(WorldGen.PlaceObject(38, 86, TileID.Anvils, mute: true), "install native anvil adjacent to the workbench");
            ConstructionTile(36, 84, TileID.DemonAltar);
            actor.inventory[0] = new Item(ItemID.Muramasa);
            actor.inventory[1] = new Item(ItemID.LightsBane);
            actor.inventory[2] = new Item(ItemID.BladeofGrass);
            actor.inventory[3] = new Item(ItemID.HellstoneBar, 20);
            Batch("批量制作 永夜刃，只用备料", "failed");
            Check(Stock(ItemID.HellstoneBar) == 20 && Stock(ItemID.FieryGreatsword) == 0,
                "prepared-only order cannot spend ingots on missing prerequisites");
            Batch("批量制作 永夜刃");
            Check(Stock(ItemID.NightsEdge) == 1 && Stock(ItemID.HellstoneBar) == 0 && Stock(ItemID.FieryGreatsword) == 0,
                "registered Night's Edge consumes a real crafted prerequisite and three available swords");

            EmptyPack();
            Item sample = new(ItemID.SlimeStaff);
            var custom = new WarehouseSample();
            typeof(Terraria.ModLoader.ModType).GetField("<Mod>k__BackingField", all)!.SetValue(custom, new WarehouseSampleMod());
            typeof(Item).GetProperty("ModItem", all)!.SetValue(sample, custom);
            var special = Register(sample, new Item(ItemID.Wood, 5));
            special.AddOnCraftCallback(WarehouseSample.Crafted).AddConsumeIngredientCallback(WarehouseSample.Consume);
            special.requiredTile.AddRange([TileID.WorkBenches, TileID.Anvils]);
            special.Conditions.Add(Condition.Hardmode);
            bool wasHard = Terraria.Main.hardMode;
            Terraria.Main.hardMode = false;
            actor.inventory[0] = new Item(ItemID.Wood, 5);
            string request = $"craft-list #{ItemID.SlimeStaff}*1";
            Batch(request, "failed");
            Check(Stock(ItemID.Wood) == 5 && WarehouseResult().GetProperty("description").GetString()!.Contains("条件"),
                "world condition refuses the registered recipe before ingredient hooks");
            Terraria.Main.hardMode = true;
            special.Conditions.Add(Condition.NearWater);
            Batch(request, "failed");
            Check(Stock(ItemID.Wood) == 5, "dry server actor cannot borrow another player's liquid adjacency");
            ConstructionTile(35, 84, TileID.Sinks);
            Batch(request);
            Check(actor.inventory.Any(i => i.type == ItemID.SlimeStaff && i.ModItem is WarehouseSample { Mark: 91 } &&
                i.value == 4321) && custom.Mark == 0 && Stock(ItemID.Wood) == 2,
                "two stations and sink permit a cloned ModItem with native consume, craft and OnCreated hooks");
            Terraria.Main.hardMode = wasHard;
            special.Conditions.Clear();
            special.Conditions.Add(new Condition("Fixture.LocalOnly", () => Terraria.Main.LocalPlayer.active));
            Batch(request, "failed");
            Check(WarehouseResult().GetProperty("description").GetString()!.Contains("unsupported_condition"),
                "unknown LocalPlayer condition is not invoked");
            special.Conditions.Clear();
            special.AddOnCraftCallback(WarehouseSample.External);
            Batch(request, "failed");
            Check(WarehouseSample.Calls == 0 && WarehouseResult().GetProperty("description").GetString()!.Contains("unsupported_recipe_hook"),
                "an external writing callback is rejected before any side effect");

            EmptyPack();
            var existing = Terraria.Main.recipe.Take(Recipe.numRecipes).Select(r => r.createItem.type).ToHashSet();
            var ids = Enumerable.Range(1, 500).Where(i => !existing.Contains(i) && i != ItemID.Wood &&
                new Item(i) is { maxStack: >= 3, healLife: 0, healMana: 0, buffType: 0 }).Take(9).ToArray();
            for (int i = 0; i < ids.Length; i++)
                Register(new Item(ids[i], i == 0 ? 3 : 1), new Item(i == 0 ? ItemID.Wood : ids[i - 1]));
            rebuiltBox.item[0] = new Item(ItemID.Wood, 1);
            var deep = Batch($"批量制作 #{ids[^1]}，取料 原木箱，余料归还");
            Check(Stock(ids[^1]) == 1 && deep.GetProperty("returned").GetInt32() == 2 &&
                rebuiltBox.item.Any(i => i.type == ids[0] && i.stack == 2), "nine registered dependency levels return only the two surplus intermediates");
            EmptyPack();
            // First recipe would spend the last wood. The second leaves it for the sword.
            Register(new Item(ids[^1]), new Item(ItemID.Wood, 7));
            Register(new Item(ids[^1]), new Item(ItemID.StoneBlock, 2));
            actor.inventory[0] = new Item(ItemID.Wood, 7);
            actor.inventory[1] = new Item(ItemID.StoneBlock, 2);
            var alternate = Batch($"批量制作 #{ids[^1]}、木剑，只用备料");
            Check(alternate.GetProperty("made").GetInt32() == 2 && Stock(ItemID.WoodenSword) == 1 &&
                Stock(ItemID.StoneBlock) == 0 && Stock(ItemID.Wood) == 0,
                "candidate selection reserves common materials across the ordered batch");
            EmptyPack();
            actor.inventory[0] = new Item(ItemID.Wood, 7);
            for (int s = 0; s < outbox.item.Length; s++) outbox.item[s] = new Item(ItemID.CopperPickaxe);
            var blockedDelivery = CaptureBatch("批量制作 木剑，存入 交付箱", "partial");
            Check(Stock(ItemID.WoodenSword) == 1 && Stock(ItemID.Wood) == 0 &&
                outbox.item.All(i => i.type == ItemID.CopperPickaxe) && blockedDelivery.Speech.Count == 0 &&
                blockedDelivery.Evidence.GetProperty("deposited").GetInt32() == 0,
                "full delivery box keeps the crafted product in AI inventory and sends no success speech");
            EmptyPack();
            actor.inventory[0] = new Item(ItemID.Wood, 17);
            outbox.item[0] = new Item();
            var incompleteDelivery = CaptureBatch("批量制作 木剑、木弓，存入 交付箱", "partial");
            var recorded = incompleteDelivery.Evidence.GetProperty("boxDelivery").GetProperty("items").EnumerateArray().Single();
            Check(outbox.item[0].type == ItemID.WoodenSword && Stock(ItemID.WoodenBow) == 1 &&
                incompleteDelivery.Speech.Count == 0 && recorded.GetProperty("itemType").GetInt32() == ItemID.WoodenSword &&
                recorded.GetProperty("quantity").GetInt32() == 1 && incompleteDelivery.Replies.Any(reply =>
                    reply.Contains("仍有 1 堆未交付") && reply.Contains("已存入「交付箱」") && reply.Contains(deliveredSword)),
                "partial delivery reports the sword actually stored and keeps the undelivered bow in the backpack");
            Array.Copy(saved, 0, Terraria.Main.recipe, originalCount, saved.Length);
            Recipe.numRecipes = originalCount;
            EmptyPack();
        }
        BatchChecks();
    }
}
