using System;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.DataStructures;

namespace TerrariaPlayerAgent.Common;

// Included only by the separate StorageSelfCheck build in an isolated disposable server.
public sealed partial class StorageCheck : ModSystem
{
    public override void Load() => Main.OnTickForThirdPartySoftwareOnly += Run;
    public override void Unload() => Main.OnTickForThirdPartySoftwareOnly -= Run;

    private static void Check(bool ok, string evidence)
    {
        if (!ok) throw new InvalidOperationException(evidence);
        Console.WriteLine("11C PASS " + evidence);
    }

    private static void Run()
    {
        string? mode = Environment.GetEnvironmentVariable("TPA_STORAGE_TEST");
        if (mode is not ("A" or "B") || Main.gameMenu || Main.netMode != NetmodeID.Server ||
            Main.worldName != "TPA11C" || Main.player.Any(p => p.active)) return;
        Main.OnTickForThirdPartySoftwareOnly -= Run;
        try
        {
            Console.WriteLine("11C LOADED " + string.Join(", ", ModLoader.Mods.Select(m => $"{m.Name}@{m.Version}")));
            bool enabled = ModLoader.TryGetMod("MagicStorage", out var storage);
            Check(enabled == (mode == "B"), "expected optional mod state " + mode);
            var demo = ModContent.GetInstance<DemoPlayerSystem>();
            Player actor = Main.player[254] = new Player { whoAmI = 254, active = true, width = 20, height = 42 };
            typeof(DemoPlayerSystem).GetProperty("Actor", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(demo, actor);
            actor.Bottom = new Vector2(1000 * 16, 100 * 16);
            for (int x = 975; x < 1026; x++)
            for (int y = 87; y <= 105; y++)
            {
                var tile = Main.tile[x, y];
                tile.ClearEverything();
                if (y == 100) { tile.HasTile = true; tile.TileType = TileID.Stone; }
            }
            Check(WorldGen.PlaceObject(998, 99, TileID.WorkBenches, mute: true), "native workbench");
            actor.inventory[0] = new Item(ItemID.Wood, 30);
            actor.inventory[1] = new Item(ItemID.IronBar, 2);
            var sword = RegisteredRecipes.TryCraft(actor, demo, ItemID.WoodenSword, 1, () => true, null);
            Check(sword.completed, "vanilla " + sword.message);
            var order = new CraftBatchOrder("check", actor, [new(ItemID.WoodenSword, 1), new(ItemID.WoodenBow, 1)],
                [], null, null, false, false, false);
            var batch = Drive(order, demo);
            Check(batch.Status == "succeeded", "batch " + batch.Description);
            actor.inventory[5] = new Item(ItemID.StoneBlock, 1);
            actor.inventory[6] = new Item(ItemID.WoodenArrow, 1);
            StorageCheckGlobal.Calls = 0;
            var arrows = RegisteredRecipes.TryCraft(actor, demo, ItemID.WoodenArrow, 25, () => true, null);
            Check(arrows.completed && StorageCheckGlobal.Calls == 0 && actor.inventory[6].stack == 1 &&
                actor.inventory[arrows.output!.inventorySlot].stack == 25, "global stack and prefix isolation " + arrows.message);
            if (enabled) NetworkChecks(storage!, actor, demo);
            // Furniture snap and hammer state persist until Player.Update. Isolate item fixtures
            // rather than resetting native cooldowns on the same player between suites.
            Player builder = Main.player[254] = new Player { whoAmI = 254, active = true, width = 20, height = 42 };
            builder.Bottom = new Vector2(1000 * 16, 100 * 16);
            typeof(DemoPlayerSystem).GetProperty("Actor", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(demo, builder);
            BuildChecks(builder, demo);
            Main.player[254] = actor;
            typeof(DemoPlayerSystem).GetProperty("Actor", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(demo, actor);
            ItemChecks(actor);
            Console.WriteLine("11C COMPLETE " + mode);
            Environment.Exit(0);
        }
        catch (Exception ex)
        {
            Console.WriteLine("11C FAILED " + ex);
            Environment.Exit(1);
        }
    }

    private static void BuildChecks(Player actor, DemoPlayerSystem demo)
    {
        var clock = typeof(Main).GetField("_gameUpdateCount", BindingFlags.Static | BindingFlags.NonPublic)!;
        var saved = Main.GameUpdateCount;
        var previous = actor.Bottom;
        for (int i = 0; i < 50; i++) actor.inventory[i] = new Item();
        int[] stock = [ItemID.Wood, ItemID.WoodWall, ItemID.WorkBench, ItemID.WoodenChair, ItemID.Torch, ItemID.WoodenDoor];
        for (int i = 0; i < stock.Length; i++) actor.inventory[i] = new Item(stock[i], i < 2 ? 100 : 1);
        var plan = ConstructionBatch.Plan("house", actor, new Rectangle(980, 95, 12, 6), "建木屋",
            0, [], null, false, out var reason) ?? throw new Exception(reason);
        WorldWorkResult? result = null;
        for (int k = 0; k < 500 && result == null; k++)
        {
            if (plan.Target is Point p)
                actor.Bottom = new Vector2((p.X < 986 ? 983 : p.X == 987 ? 990 : 986) * 16 + 8, 100 * 16);
            clock.SetValue(null, Main.GameUpdateCount + 35);
            result = plan.AdvanceWork(demo, () => true);
        }
        Check(result?.ReasonCode == "housing_valid" && actor.inventory[0].stack == 83 && actor.inventory[1].stack == 60,
            $"house {result?.Description} at {plan.Target} {plan.Activity} {plan.Estimate}");
        actor.Bottom = new Vector2(1019 * 16, 100 * 16);
        actor.inventory[6] = new Item(ItemID.WoodenHammer);
        actor.inventory[7] = new Item(ItemID.CopperPickaxe);
        void Edit(ConstructionAction action, int x, int y, int item = 0)
        {
            var order = ConstructionOrder.Prepare("check", actor, new(action, new Point(x, y), item), 0,
                out var failure) ?? throw new Exception($"{action} {failure}");
            WorldWorkResult? edit = null;
            for (int n = 0; n < 50 && edit == null; n++)
            {
                clock.SetValue(null, Main.GameUpdateCount + 35);
                edit = order.AdvanceWork(demo, () => true);
            }
            Check(edit?.Status == "succeeded", $"native {action} {item} {edit?.Description}");
        }
        Edit(ConstructionAction.PlaceTile, 1022, 99, ItemID.Wood);
        Edit(ConstructionAction.Pound, 1022, 99);
        actor.itemTime = 0;
        Edit(ConstructionAction.Pound, 1022, 99);
        actor.itemTime = 0;
        Edit(ConstructionAction.RemoveTile, 1022, 99);
        actor.inventory[8] = new Item(ItemID.Rope, 2);
        Edit(ConstructionAction.PlaceTile, 1022, 99, ItemID.Rope);
        Edit(ConstructionAction.PlaceTile, 1022, 98, ItemID.Rope);
        actor.inventory[8] = new Item(ItemID.WorkBench);
        Edit(ConstructionAction.PlaceTile, 1016, 99, ItemID.WorkBench);
        Edit(ConstructionAction.RemoveTile, 1016, 99);
        actor.inventory[8] = new Item(ItemID.WoodPlatform, 2);
        Edit(ConstructionAction.PlaceTile, 1016, 99, ItemID.WoodPlatform);
        Edit(ConstructionAction.Pound, 1016, 99);
        actor.itemTime = 0;
        actor.Bottom = new Vector2(986 * 16, 100 * 16);
        Edit(ConstructionAction.Sit, 987, 99);
        actor.sitting.SitUp(actor);
        actor.Bottom = new Vector2(979 * 16, 100 * 16);
        Check(WorldGen.PlaceObject(976, 99, TileID.Beds, mute: true), "bed fixture");
        Edit(ConstructionAction.Sleep, 977, 99);
        actor.sleeping.StopSleeping(actor);
        actor.Bottom = new Vector2(1019 * 16, 100 * 16);
        Check(WorldGen.PlaceObject(1018, 99, TileID.Lever, mute: true), "lever fixture");
        var wired = Main.tile[1018, 99];
        wired.RedWire = true;
        Check(ConstructionOrder.Prepare("wire", actor, new(ConstructionAction.Switch, new Point(1018, 99)),
            0, out _) == null, "wired lever refused");
        wired.RedWire = false;
        Edit(ConstructionAction.Switch, 1018, 99);
        Main.tile[1020, 100].ClearEverything();
        Main.tile[1021, 100].ClearEverything();
        var trap = Terraria.ObjectData.TileObjectData.GetTileData(TileID.TrapdoorClosed, 0);
        Check(WorldGen.PlaceObject(1020 + trap.Origin.X, 100, TileID.TrapdoorClosed, mute: true), "trapdoor fixture");
        Edit(ConstructionAction.Trapdoor, 1020, 100);
        actor.Bottom = previous;
        int index = Chest.FindChest(996, 98);
        if (index < 0) index = WorldGen.PlaceChest(996, 99);
        Check(index >= 0, "supply chest");
        Main.chest[index].item[0] = new Item(ItemID.Wood, 2);
        var box = WorldChest.Read(new Point(996, 98))!;
        for (int i = 0; i < 50; i++) actor.inventory[i] = new Item();
        var supplied = ConstructionBatch.Plan("supply", actor, new Rectangle(998, 99, 4, 1), "铺满木墙",
            0, [box], null, true, out reason) ?? throw new Exception(reason);
        result = null;
        for (int k = 0; k < 180 && result == null; k++)
        {
            clock.SetValue(null, Main.GameUpdateCount + 35);
            result = supplied.AdvanceWork(demo, () => true);
        }
        Check(result?.Status == "succeeded" && Main.chest[index].item[0].stack == 1 &&
            Main.tile[1001, 99].WallType == WallID.Wood, $"chest to workbench to wall {result?.Description} {supplied.Activity}");

        // Recreate the live shortage: the house needs 55 walls and already has 12 in the bag.
        for (int x = 938; x <= 963; x++)
        for (int y = 90; y <= 103; y++)
        {
            var tile = Main.tile[x, y];
            tile.ClearEverything();
            if (y == 100) { tile.HasTile = true; tile.TileType = TileID.Stone; }
        }
        Check(WorldGen.PlaceObject(957, 99, TileID.WorkBenches, mute: true), "external workbench for the raw-wood house");
        for (int i = 0; i < stock.Length; i++) actor.inventory[i] = new Item(stock[i], i == 0 ? 31 : i == 1 ? 12 : 1);
        actor.Bottom = new Vector2(958 * 16 + 8, 100 * 16);
        var rawWoodHouse = ConstructionBatch.Plan("raw-wood-house", actor, new Rectangle(942, 94, 13, 7), "建木屋",
            0, [], null, true, out reason) ?? throw new Exception(reason);
        result = null;
        bool wallsReady = false;
        for (int k = 0; k < 550 && result == null; k++)
        {
            wallsReady |= actor.inventory.Take(50).Where(i => i.type == ItemID.WoodWall).Sum(i => i.stack) >= 55;
            if (wallsReady && rawWoodHouse.Target is Point p)
            {
                int stand = p.X < 948 ? 945 : p.X == 949 ? 952 : p.X >= 952 ? 950 : 948;
                actor.Bottom = new Vector2(stand * 16 + 8, Math.Min(100, p.Y + 5) * 16);
            }
            clock.SetValue(null, Main.GameUpdateCount + 35);
            result = rawWoodHouse.AdvanceWork(demo, () => true);
        }
        Check(wallsReady && result?.ReasonCode == "housing_valid", $"raw wood becomes a native valid house in one order: {result?.Description} {rawWoodHouse.Activity}");
        JsonElement houseReceipt = JsonSerializer.SerializeToElement(rawWoodHouse.Evidence(result!));
        JsonElement materials = houseReceipt.GetProperty("materials");
        JsonElement wallCraft = materials.GetProperty("history")[0].GetProperty("completed").EnumerateArray()
            .Single(action => action.GetProperty("action").GetString() == "craft");
        Check(houseReceipt.GetProperty("id").GetString() == "raw-wood-house" && houseReceipt.GetProperty("changed").GetInt32() == 79 &&
            materials.GetProperty("made").GetInt32() == 1 && wallCraft.GetProperty("output").GetProperty("quantity").GetInt32() == 44 &&
            wallCraft.GetProperty("consumed")[0].GetProperty("quantity").GetInt32() == 11 && actor.inventory[0].IsAir &&
            actor.inventory.Take(50).Where(i => i.type == ItemID.WoodWall).Sum(i => i.stack) == 1,
            "one house receipt confirms eleven native wall batches, 79 edits and one leftover wall");
        clock.SetValue(null, saved);
    }

    private static void ItemChecks(Player actor)
    {
        var tasks = ModContent.GetInstance<MultiplayerTasks>();
        var field = typeof(MultiplayerTasks).GetField("survivalUse", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var start = actor.Bottom;
        int testBuff = ModContent.ItemType<SurvivalCheckPotion>();
        foreach (int type in new[] { ItemID.MagicMirror, ItemID.IceMirror, ItemID.CellPhone, ItemID.Shellphone,
            ItemID.RecallPotion, ItemID.FuzzyCarrot, ItemID.SlimySaddle, testBuff })
        {
            actor.Bottom = start;
            actor.inventory[9] = new Item(type, type == ItemID.RecallPotion || type == testBuff ? 2 : 1);
            int expectedMount = actor.inventory[9].mountType;
            var use = new SurvivalUse(actor, 9, true, () => true);
            field.SetValue(tasks, use);
            for (int tick = 0; tick < 150; tick++)
            {
                actor.controlUseItem = false;
                use.Prepare(actor);
                actor.ItemCheck();
                if (use.Result != null && actor.itemTime == 0 && actor.itemAnimation == 0) break;
            }
            Check(use.Result?.ToString()?.Contains("succeeded") == true && actor.inventory[9].stack == 1 &&
                (type == testBuff ? actor.HasBuff(BuffID.Ironskin) && ReferenceEquals(SurvivalCheckPotion.User, actor) :
                expectedMount >= MountID.Rudolph ? actor.mount.Active && actor.mount.Type == expectedMount :
                actor.Bottom != start),
                $"native item {type} {use.Result} {use.Reply} stack {actor.inventory[9].stack}");
            use.RestoreSelection();
            field.SetValue(tasks, null);
        }
        actor.QuickMount();
        Check(!actor.mount.Active, "native dismount");
        Item saddle = actor.inventory[9] = new Item(ItemID.FuzzyCarrot);
        Check(SurvivalEquipment.SwapMisc(actor, 3, 9), "mount slot");
        actor.QuickMount();
        Check(actor.mount.Active && actor.mount.Type == saddle.mountType &&
            LocalTerrain.UnsupportedGroundMovement(actor) == "mounted", "equipped mount excludes walking");
        actor.QuickMount();
        Check(!actor.mount.Active && SurvivalEquipment.SwapMisc(actor, 3, -1), "quick dismount and unequip");
        actor.inventory[9] = new Item(ItemID.Minecart);
        Check(SurvivalEquipment.SwapMisc(actor, 2, 9) && SurvivalEquipment.SwapMisc(actor, 2, -1), "cart equipment");
        foreach (int type in new[] { ItemID.DogWhistle, ItemID.ShadowOrb, ItemID.WispinaBottle })
        {
            Item pet = actor.inventory[9] = new Item(type);
            int slot = SurvivalEquipment.MiscSlot(pet);
            Check(SurvivalEquipment.SwapMisc(actor, slot, 9), $"equip {type}");
            actor.hideMisc[slot] = false;
            SurvivalEquipment.UpdatePets(actor);
            actor.UpdateBuffs(actor.whoAmI);
            Check(actor.HasBuff(pet.buffType) && Main.projectile.Any(p => p.active && p.owner == actor.whoAmI &&
                p.type == SurvivalEquipment.PetProjectile(pet.buffType)), $"native pet {type} buff {pet.buffType}");
            Check(SurvivalEquipment.SwapMisc(actor, slot, -1) && !actor.HasBuff(pet.buffType) &&
                actor.inventory.Count(i => ReferenceEquals(i, pet)) == 1, "pet returned");
        }
    }

    private static WorldWorkResult Drive(WorldWorkOrder order, DemoPlayerSystem demo)
    {
        for (int k = 0; k < 120; k++)
            if (order.AdvanceWork(demo, () => true) is { } result) return order.ConfirmOutcome(result);
        throw new Exception("order stalled " + order.Activity);
    }

    private static void NetworkChecks(Mod storage, Player actor, DemoPlayerSystem demo)
    {
        actor.inventory[0] = new Item(ItemID.Wood, 10);
        int component = storage.Find<ModItem>("StorageComponent").Type;
        Check(CraftingRequest.ResolveItem("MagicStorage/StorageComponent") is [int type] && type == component, "registered mod key");
        var made = RegisteredRecipes.TryCraft(actor, demo, component, 1, () => true, null);
        Check(made.completed && actor.inventory[made.output!.inventorySlot].ModItem?.Mod == storage, "mod recipe " + made.message);
        ModTileEntity Place(string name, int x)
        {
            var type = storage.Find<ModTile>(name).Type;
            if (!WorldGen.PlaceObject(x + 1, 99, type, mute: true)) throw new Exception("placement " + name);
            if (!TileEntity.ByPosition.ContainsKey(new Point16(x, 98)))
                storage.Find<ModTileEntity>("TE" + name).Hook_AfterPlacement(x + 1, 99, type, 0, 1, 0);
            return (ModTileEntity)TileEntity.ByPosition[new Point16(x, 98)];
        }
        var heart = Place("StorageHeart", 1000);
        var access = Place("CraftingAccess", 1002);
        Place("StorageUnit", 1004);
        heart.GetType().GetMethod("ResetAndSearch")!.Invoke(heart, null);
        Check(ReferenceEquals(access.GetType().GetMethod("GetHeart")!.Invoke(access, null), heart), "connected network");
        // A headless fixture has no connected human. Exercise only the AI's native access rights.
        Player owner = actor;
        Check(MagicNetwork.Select(actor, owner, null, true, out var selected, out var info) && selected!.Crafting, info);
        var network = selected!;
        for (int i = 0; i < 50; i++) actor.inventory[i] = new Item();
        actor.inventory[0] = new Item(ItemID.Wood, 25);
        int Count(int type) => network.Read(out _).Where(i => i.type == type).Sum(i => i.stack);
        var snapshot = MagicStorageOrder.DepositSnapshot(actor, "存入材料", 0);
        actor.inventory[1] = new Item(ItemID.Wood, 4);
        var bulk = Drive(new MagicStorageOrder(actor, network, "存入材料", 0, 0, null, snapshot), demo);
        Check(bulk.Status == "succeeded" && Count(ItemID.Wood) == 25 && actor.inventory[1].stack == 4,
            "bulk deposit excludes material acquired after the offer");
        actor.inventory[1] = new Item();
        var restore = Drive(new MagicStorageOrder(actor, network, "取出", ItemID.Wood, 25, null), demo);
        Check(restore.Status == "succeeded" && Count(ItemID.Wood) == 0 && actor.inventory[0].stack == 25,
            "restore wood after bulk deposit");
        var deposit = Drive(new MagicStorageOrder(actor, network, "存入", ItemID.Wood, 20, null), demo);
        Check(deposit.Status == "succeeded" && Count(ItemID.Wood) == 20 && actor.inventory[0].stack == 5, deposit.Description);
        var query = Drive(new MagicStorageOrder(actor, network, "查询", ItemID.Wood, 0, null), demo);
        Check(query.Description.Contains("共 20 件"), query.Description);
        var withdraw = Drive(new MagicStorageOrder(actor, network, "取出", ItemID.Wood, 3, null), demo);
        Check(withdraw.Status == "succeeded" && Count(ItemID.Wood) == 17 && actor.inventory[1].stack == 3, withdraw.Description);
        actor.inventory[0] = new Item();
        actor.inventory[1] = new Item();
        CraftBatchOrder Order(params CraftPlan.Target[] targets) =>
            new("net", actor, targets, [], null, null, false, false, false, network, network);
        var denied = Drive(Order(new CraftPlan.Target(ItemID.WoodenSword, 1)), demo);
        Check(denied.Status == "failed" && Count(ItemID.Wood) == 17, "no network workbench " + denied.Description);
        access.GetType().GetMethod("TryDepositStation")!.Invoke(access, [new Item(ItemID.WorkBench)]);
        Check(network.Stations().Contains(TileID.WorkBenches), "native crafting station");
        var completed = Drive(Order(new(ItemID.WoodenSword, 1), new(ItemID.WoodenBow, 1)), demo);
        Check(completed.Status == "succeeded" && Count(ItemID.Wood) == 0 && Count(ItemID.WoodenSword) == 1 &&
            Count(ItemID.WoodenBow) == 1 && actor.inventory.Take(50).All(i => i.IsAir), "network only " + completed.Description);
        var stopped = new MagicStorageOrder(actor, network, "取出", ItemID.WoodenSword, 1, null);
        Check(stopped.AdvanceWork(demo, () => false)?.Status == "cancelled" && Count(ItemID.WoodenSword) == 1,
            "cancelled order preserves the sword");
        actor.inventory[0] = new Item(ItemID.Wood, 2);
        var partial = Drive(new MagicStorageOrder(actor, network, "存入", ItemID.Wood, 3, null), demo);
        Check(partial.Status == "partial" && Count(ItemID.Wood) == 2, "partial transfer reconciled");
        int boxId = WorldGen.PlaceChest(996, 99);
        var box = WorldChest.Read(new Point(996, 98))!;
        Main.chest[boxId].item[0] = new Item(ItemID.Wood, 5);
        var mixed = new CraftBatchOrder("mixed", actor, [new(ItemID.WoodenSword, 1)], [box], null, null, false, false,
            false, network, network);
        var combined = Drive(mixed, demo);
        Check(combined.Status == "succeeded" && Count(ItemID.WoodenSword) == 2 && Count(ItemID.Wood) == 0 &&
            box.Storage.item[0].IsAir, "mixed " + combined.Description);
        void Supply(int type, int amount)
        {
            int slot = Array.FindIndex(actor.inventory, i => i.IsAir);
            actor.inventory[slot] = new Item(type, amount);
            var error = network.Deposit(slot, actor.inventory[slot].Clone(), amount, () => true, out int actual);
            Check(error == null && actual == amount, $"supply {type} x{actual} {error}");
        }
        Supply(ItemID.WoodWall, 2);
        var wallOrder = ConstructionBatch.Plan("network", actor, new Rectangle(1000, 97, 2, 1), "铺满木墙",
            0, [], network, false, out string gap) ?? throw new Exception(gap);
        var tickField = typeof(Main).GetField("_gameUpdateCount", BindingFlags.Static | BindingFlags.NonPublic)!;
        var initialTick = Main.GameUpdateCount;
        WorldWorkResult? wallResult = null;
        for (int i = 0; i < 100 && wallResult == null; i++)
        {
            tickField.SetValue(null, Main.GameUpdateCount + 35);
            wallResult = wallOrder.AdvanceWork(demo, () => true);
        }
        tickField.SetValue(null, initialTick);
        Check(wallResult?.Status == "succeeded" && Count(ItemID.WoodWall) == 0 &&
            Main.tile[1001, 97].WallType == WallID.Wood, $"MS construction {wallResult?.Description}");
        Supply(ItemID.Wood, 10);
        Supply(ItemID.IronBar, 2);
        Supply(ItemID.Sapphire, 3);
        Supply(ItemID.Diamond, 1);
        int interfaceType = storage.Find<ModItem>("CraftingAccess").Type;
        var recursive = Drive(Order(new CraftPlan.Target(interfaceType, 1)), demo);
        Check(recursive.Status == "succeeded" && Count(interfaceType) == 1 && Count(component) == 0 &&
            Count(ItemID.IronBar) == 0 && Count(ItemID.Wood) == 0 && Count(ItemID.Sapphire) == 0 &&
            Count(ItemID.Diamond) == 0, "recursive MS recipe " + recursive.Description);
        var condition = RegisteredRecipes.RecipesFor(ItemID.CookedMarshmallow).SelectMany(r => r.Conditions).First(MagicNetwork.IsCampfire);
        Check(!network.Meets(condition), "registered Magic Storage campfire condition absent");
        access.GetType().GetMethod("TryDepositStation")!.Invoke(access, [new Item(storage.Find<ModItem>("BiomeGlobe").Type)]);
        Check(network.Meets(condition), "real Biome Globe station");
        Supply(ItemID.Marshmallow, 1);
        var cooked = Drive(Order(new CraftPlan.Target(ItemID.CookedMarshmallow, 1)), demo);
        Check(cooked.Status == "succeeded" && Count(ItemID.CookedMarshmallow) == 1, "campfire recipe " + cooked.Description);
        Supply(ItemID.Wood, 7);
        network.InterruptNextReturn();
        var interrupted = Drive(Order(new CraftPlan.Target(ItemID.WoodenSword, 1)), demo);
        Check(interrupted.Status == "succeeded" && Count(ItemID.WoodenSword) == 3 && Count(ItemID.Wood) == 0,
            "lost reply after native debit settles exactly one sword");
        Supply(ItemID.Wood, 10);
        Supply(ItemID.IronBar, 2);
        network.InterruptNextReturn(partial: true);
        var incomplete = Drive(Order(new CraftPlan.Target(component, 1)), demo);
        int Both(int type) => Count(type) + actor.inventory.Take(50).Where(i => i.type == type).Sum(i => i.stack);
        Check(incomplete.Status == "unknown" && Both(ItemID.Wood) == 10 && Both(ItemID.IronBar) == 2 &&
            Both(component) == 0, "partial debit stops without output and retains measured material");
        Place("StorageHeart", 1010);
        Place("StorageUnit", 1012);
        Check(!MagicNetwork.Select(actor, owner, null, false, out _, out _) &&
            MagicNetwork.Select(actor, owner, network.Core, true, out _, out _), "second heart requires selection");
        owner.active = false;
        Check(network.Approach(demo)?.Success == false, "inactive actor prevents access");
        owner.active = true;
    }
}

// Test-only fallback for a real registered, item-specific global. Non-prefixable
// arrows must not invoke the prefix hook; a separate output slot avoids merging.
public sealed class StorageCheckGlobal : GlobalItem
{
    internal static int Calls;
    public override bool AppliesToEntity(Item entity, bool lateInstantiation) => entity.type == ItemID.WoodenArrow;
    public override bool? PrefixChance(Item item, int pre, Terraria.Utilities.UnifiedRandom rand)
    {
        Calls++;
        return null;
    }

    public override void OnStack(Item destination, Item source, int numToTransfer) => Calls++;
}

internal sealed partial class MagicNetwork
{
    internal void InterruptNextReturn(bool partial = false)
    {
        var actual = BindCommit();
        commit = (player, target, debit, credit) =>
        {
            commit = actual;
            actual(player, target, partial ? [debit[0]] : debit, credit);
            throw new InvalidOperationException("11C controlled interruption after commit");
        };
    }
}

// Registered only in the isolated test build. Exercise a real tML callback with a known contract.
public sealed class SurvivalCheckPotion : ModItem
{
    internal static Player? User;
    public override string Texture => "Terraria/Images/Item_" + ItemID.IronskinPotion;
    public override void SetDefaults() => Item.CloneDefaults(ItemID.IronskinPotion);
    public override bool? UseItem(Player player)
    {
        User = player;
        return true;
    }
}
