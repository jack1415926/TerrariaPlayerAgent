using System.Reflection;
using System.Text.Json;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader.IO;

namespace TerrariaPlayerAgent.GameplaySelfCheck;

internal sealed partial class GameplayFixture
{
    internal void RunExploration()
    {
        Terraria.Main.tileSolid[TileID.Iron] = true;
        for (int x = 60; x <= 140; x++)
        {
            ConstructionTile(x, 140, TileID.Stone);
            ConstructionTile(x, 135, TileID.Stone);
        }
        var origin = new Vector2(100 * 16 + 8, 140 * 16);
        PutFeet(origin);
        actor.velocity = Vector2.Zero;
        actor.statLife = actor.statLifeMax2;
        owner.position = actor.position - new Vector2(48, 0);
        var map = Property(facilities, "Exploration")!;
        void Tick(int n) { for (int t = 0; t < n; t++) Step(); }
        bool Active() => Property(tasks, "CurrentGoalId") != null;
        JsonElement Result() => JsonSerializer.SerializeToElement(tasks.GetType().GetField("lastWorldWork", all)!.GetValue(tasks));
        void Walk(int ticks)
        {
            for (int i = 0; i < ticks && Active(); i++)
            {
                Step();
                if (actor.controlRight) actor.position.X += 3;
                if (actor.controlLeft) actor.position.X -= 3;
            }
        }
        ConstructionTile(104, 138, TileID.Iron);
        for (int y = 136; y < 140; y++) ConstructionTile(103, y, TileID.Stone);
        Order("找铁矿，范围12格");
        Tick(5);
        Check(Active() && (int)Property(map, "Count")! < 24 * 5, "observation slices do not scan an entire cave in one tick");
        Tick(10);
        Check(Call(map, "Hint", new Point(104, 138)) == null && Has(104, 138, TileID.Iron),
            "solid wall hides ore and observation does not mine");
        Order("停止");
        for (int y = 136; y < 140; y++) { var tile = Terraria.Main.tile[103, y]; tile.HasTile = false; }
        Order("找铁矿");
        Tick(18);
        Check(!Active() && Call(map, "Hint", new Point(104, 138)) != null && Stock(ItemID.IronOre) == 0 &&
            Result().GetProperty("status").GetString() == "succeeded", $"visible iron marked without collection: {Activity()}");
        var saved = (TagCompound)Call(facilities, "Save")!;
        Call(facilities, "ClearWorld");
        Check((int)Property(map, "Count")! == 0, "world unload clears spatial history");
        Call(facilities, "Restore", saved);
        Check(Call(map, "Hint", new Point(104, 138)) != null && !Active(), "versioned hints restore without a foreground goal");
        var oldOre = Terraria.Main.tile[104, 138];
        oldOre.HasTile = false;
        Order("探索附近，范围16格");
        Tick(16);
        Check(Active() && (actor.controlLeft || actor.controlRight), $"chooses an unseen cave frontier: {Activity()}");
        int first = actor.controlRight ? 1 : -1;
        Step(245);
        Tick(15);
        Check(first == 1 ? actor.controlLeft : actor.controlRight, $"failed leg switches away from the obstacle: {Activity()}");
        Walk(18);
        Check(Math.Abs(actor.Bottom.X - origin.X) > 20, "explorer moved away from start");
        var id = Property(tasks, "CurrentGoalId");
        threat.position = actor.Center + new Vector2(26, 0) - threat.Size / 2;
        threat.velocity = Vector2.Zero;
        threat.active = true;
        Step();
        Check(Activity().Contains("暂停") && Equals(id, Property(tasks, "CurrentGoalId")), $"hostile pauses the same survey {Activity()}");
        threat.active = false;
        Step();
        Step(95);
        Tick(3);
        Check(!Activity().Contains("暂停") && Equals(id, Property(tasks, "CurrentGoalId")), "survey resumes after safety window");
        actor.statLife = 20;
        Walk(100);
        Check(!Active() && Math.Abs(actor.Bottom.X - origin.X) <= 8 &&
            Result().GetProperty("evidence").GetProperty("peak").GetInt32() <= 24, $"low health returns along the known trail: {Activity()}");
        actor.statLife = actor.statLifeMax2;
        PutFeet(origin);
        Order("探索附近");
        Tick(15);
        Order("等候");
        Tick(20);
        Check(!Active() && !actor.controlLeft && !actor.controlRight, "replacement does not revive exploration");
        Order("探索附近");
        Tick(15);
        Order("停止");
        Tick(5);
        Check(!Active() && !actor.controlLeft && !actor.controlRight, "stop releases exploration movement");
        Call(map, "Clear");
        PutFeet(origin);
        ConstructionTile(86, 139, TileID.Iron);
        Order("找铁矿，范围24格");
        Tick(15);
        Check(Active() && Call(map, "Hint", new Point(86, 139)) == null, "distant iron is unknown before movement");
        Walk(420);
        Check(!Active() && Result().GetProperty("status").GetString() == "succeeded" &&
            Call(map, "Hint", new Point(86, 139)) != null && Math.Abs(actor.Bottom.X - origin.X) <= 8,
            $"new cave leg reveals ore beyond initial sight and retraces to start: {Call(tasks, "DescribeActivity")}");
        PutFeet(origin);
        Order("找铁矿，范围24格");
        Tick(17);
        Check(Active() && actor.controlLeft, "remembered vein biases a later survey without claiming remote verification");
        Walk(18);
        int riskX = (int)(actor.Bottom.X / 16) - 1;
        var lava = Terraria.Main.tile[riskX, 139];
        lava.LiquidType = LiquidID.Lava;
        lava.LiquidAmount = 255;
        Step();
        Check(Activity().Contains("返回起点"), $"new lava stops forward motion: {Activity()}");
        lava.LiquidAmount = 0;
        Walk(100);
        Check(!Active() && Math.Abs(actor.Bottom.X - origin.X) <= 8, "hazard return reaches the original safe point");
        PutFeet(origin);
        Order("探索附近，限时15秒");
        Tick(15);
        Step(545);
        Check(!Active() && Result().GetProperty("description").GetString()!.Contains("返程时间"),
            "elapsed time reserves a return window rather than renewing exploration");
        Check(Goal("探索附近，范围41格", out _) is false && Goal("找铁矿，允许开路5块", out _) is false &&
            Goal("探索附近，限时121秒", out _) is false && !Active(), "range, cover and time caps reject invalid grants");
        PutFeet(origin);
        actor.inventory[9] = new Item(ItemID.MagicMirror);
        Order("探索附近，允许回城");
        var pending = tasks.GetType().GetField("pendingModel", all)!.GetValue(tasks)!;
        string token = (string)Property(Property(pending, "goal")!, "id")!;
        Order("确认 " + token[..8]);
        Walk(35);
        Check(Math.Abs(actor.Bottom.X - origin.X) > 20, "emergency return fixture leaves the start");
        actor.statLife = 20;
        Step();
        Step(241);
        var use = tasks.GetType().GetField("survivalUse", all)!;
        Check(!Active() && use.GetValue(tasks) != null && Result().GetProperty("reasonCode").GetString() == "return_blocked",
            $"blocked route hands off once to authorized native recall without claiming arrival: {Call(tasks, "DescribeActivity")}");
        Order("停止");
        Check(use.GetValue(tasks) == null, "stop cancels pending recall input");
        Call(map, "Clear");
        PutFeet(origin);
        actor.statLife = actor.statLifeMax2;
        Order("找铁矿，范围24格，最多挖1块");
        Walk(30);
        Check(Active() && Math.Abs(actor.Bottom.X - origin.X) > 16, "authorized mining starts the survey");
        foreach (var item in actor.inventory.Take(50).Where(i => i.pick > 0)) item.TurnToAir();
        Walk(110);
        Check(!Active() && Math.Abs(actor.Bottom.X - origin.X) <= 8 && Has(86, 139, TileID.Iron) &&
            Result().GetProperty("description").GetString()!.Contains("缺少可用镐"),
            $"lost pickaxe causes early return without consuming ore: {Activity()}");
        Call(map, "Clear");
        var guide = Terraria.Main.npc[3] = new NPC
        {
            whoAmI = 3, type = NPCID.Guide, netID = NPCID.Guide, townNPC = true, friendly = true,
            width = 18, height = 40, active = true, position = actor.position + new Vector2(48, 0)
        };
        Order("探索附近");
        Tick(14);
        Check(Call(map, "Describe")!.ToString()!.Contains("近期见过"), "visible town NPC is a recent sighting");
        guide.active = false;
        Order("停止");
        Call(map, "Restore", Call(map, "Save")!);
        Check(!Call(map, "Describe")!.ToString()!.Contains("近期见过"), "NPC sightings do not persist across reload");
        PutFeet(origin);
        actor.wet = true;
        actor.breathMax = 200;
        actor.breath = 80;
        Order("探索附近");
        Tick(3);
        Check(!Active() && Result().GetProperty("description").GetString()!.Contains("余气不足"),
            $"low breath returns before the critical drowning threshold: {Activity()}");
        actor.wet = false;
        actor.breath = actor.breathMax;
        Call(map, "Clear");
        var kind = map.GetType().GetNestedType("Kind", all)!;
        void Note(Point p, string feature, int type = 0) => Call(map, "Note", p, Enum.Parse(kind, feature), type);
        var support = new Point(96, 140);
        Note(support, "Waypoint");
        Call(map, "Invalidate", support, true);
        Check(Call(map, "Hint", support) == null, "removed support cannot retain a waypoint");
        Note(support, "Ore", (int)TileID.Iron);
        Note(support, "Blocked");
        Check(Equals(Call(map, "NearestOre", (int)TileID.Iron, support, 8), support),
            "a failed approach does not overwrite an observed mineral");
        Note(new Point(99, 140), "Blocked");
        Note(new Point(102, 140), "Frontier");
        Note(new Point(100, 139), "Building", (int)TileID.ClosedDoor);
        var archive = (TagCompound)Call(map, "Save")!;
        foreach (var record in archive.GetList<TagCompound>("cells"))
            record["seen"] = DateTime.UtcNow.AddMinutes(-10).Ticks;
        Call(map, "Restore", archive);
        Check(Call(map, "Hint", new Point(99, 140)) == null && Call(map, "Hint", new Point(102, 140)) != null &&
            Call(map, "Hint", new Point(100, 139)) != null && Call(map, "Hint", support) != null,
            "reload expires temporary obstruction independently of frontier, door and ore");
        object passage = Enum.Parse(map.GetType().GetNestedType("Kind", all)!, "Passage");
        for (int i = 0; i < 1000; i++) Call(map, "Note", new Point(20 + i % 100, 30 + i / 100), passage, 0);
        Check((int)Property(map, "Count")! == 512 && ((TagCompound)Call(map, "Save")!).GetList<TagCompound>("cells").Count == 512,
            "long surveys bound live and serialized observations");
    }
}
