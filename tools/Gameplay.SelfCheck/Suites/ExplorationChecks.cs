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
        Check(Goal("探索附近，范围161格", out _) is false && Goal("找铁矿，允许开路5块", out _) is false &&
            Goal("探索附近，限时181秒", out _) is false && !Active(), "range, cover and time caps reject invalid grants");
        PutFeet(origin);
        Order("探索地下，范围128格，限时150秒");
        Tick(2);
        Check(Active(), "explicit long survey accepts the requested envelope");
        Order("停止");
        Check(!Active() && Goal("找铁矿并制作铁甲，范围128格", out _) is false,
            "long survey does not enlarge a crafting grant");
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
        // Failure injection only: a weapon loss during a survey is not a normal mining loadout.
        PutFeet(origin);
        actor.velocity = Vector2.Zero;
        actor.statLife = actor.statLifeMax2;
        Order("探索附近");
        Walk(32);
        var originalItems = actor.inventory.ToArray();
        for (int i = 0; i < 50; i++) actor.inventory[i] = new Item();
        threat.position = actor.Center + new Vector2(24, 0) - threat.Size / 2;
        threat.velocity = Vector2.Zero;
        threat.active = true;
        Tick(65);
        Check(Active() && Activity().Contains("返回起点") && Activity().Contains("暂停") &&
            !actor.controlUseItem, $"weapon loss marks a retreat without taking over defense: {Activity()}");
        threat.active = false;
        Array.Copy(originalItems, actor.inventory, originalItems.Length);
        Walk(280);
        Check(!Active() && Math.Abs(actor.Bottom.X - origin.X) <= 8 &&
            Result().GetProperty("description").GetString()!.Contains("无法有效自卫"),
            "survey resumes toward home, not the earlier frontier");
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
        Point a = new(80, 140), b = new(89, 140), c = new(98, 140);
        Note(a, "Waypoint");
        Note(b, "Waypoint");
        Note(c, "Waypoint");
        Call(map, "RememberLeg", a, b);
        Call(map, "RememberLeg", b, c);
        Call(map, "Restore", Call(map, "Save")!);
        Dictionary<Point, int> Routes(Point ore) => (Dictionary<Point, int>)Call(map, "StepsTo", ore, a, 40)!;
        Check(Routes(new(105, 140)).GetValueOrDefault(a, -1) == 2 && !Routes(new(73, 140)).ContainsKey(c),
            "confirmed legs survive reload without implying a reverse route");
        Check(!((Dictionary<Point, int>)Call(map, "StepsTo", new Point(105, 140), a, 10)!).ContainsKey(a),
            "historical route cannot direct a short order beyond the granted area");
        var routeArchive = (TagCompound)Call(map, "Save")!;
        foreach (var edge in routeArchive.GetList<TagCompound>("links"))
            edge["seen"] = DateTime.UtcNow.AddDays(-2).Ticks;
        Call(map, "Restore", routeArchive);
        Check(Routes(new(105, 140)).Count == 0 && Call(map, "Hint", b) != null,
            "expired movement links do not remove longer-lived observations");
        Call(map, "RememberLeg", a, b);
        Call(map, "RememberLeg", b, c);
        Call(map, "Invalidate", b, true);
        Check(!Routes(new(105, 140)).ContainsKey(a), "lost support breaks the historical chain");
        Call(map, "Clear");
        object passage = Enum.Parse(map.GetType().GetNestedType("Kind", all)!, "Passage");
        for (int i = 0; i < 1000; i++) Call(map, "Note", new Point(20 + i % 100, 30 + i / 100), passage, 0);
        Check((int)Property(map, "Count")! == 512 && ((TagCompound)Call(map, "Save")!).GetList<TagCompound>("cells").Count == 512,
            "long surveys bound live and serialized observations");

        // Phase 2 exploration deepening: scaled leg budget, deep flood avoidance, vertical stratification,
        // and broken return waypoint invalidation + memory detour links.
        Call(map, "Clear");
        for (int i = 0; i < 200; i++)
            Call(map, "RememberLeg", new Point(40 + i % 80, 130 + i / 80), new Point(45 + i % 80, 130 + i / 80));
        var bigLinkArchive = (TagCompound)Call(map, "Save")!;
        Check(bigLinkArchive.GetList<TagCompound>("links").Count > 128,
            "expanded route memory retains more than 128 directed legs for multi-branch surveys");
        Call(map, "Clear");
        PutFeet(origin);
        actor.velocity = Vector2.Zero;
        actor.statLife = actor.statLifeMax2;
        Order("探索地下，范围128格，限时150秒");
        Tick(2);
        Check(Activity().Contains("/96 段"), $"large authorized survey scales leg budget cleanly ({Activity()})");
        Order("停止");
        // Dynamic deep water ahead (3+ tiles deep without Flippers/Gills) stops forward walk into flood pit.
        PutFeet(origin);
        for (int x = 102; x <= 105; x++)
        {
            var top = Terraria.Main.tile[x, 140]; top.HasTile = false;
            for (int y = 139; y <= 142; y++)
            {
                var wt = Terraria.Main.tile[x, y];
                wt.HasTile = false;
                wt.LiquidType = LiquidID.Water;
                wt.LiquidAmount = 255;
            }
        }
        Order("探索附近，范围16格");
        Tick(18);
        Walk(12);
        Check(Active() && actor.Bottom.X < 102 * 16, $"explorer avoids walking blindly into a 3-tile deep flooded pit ({actor.Bottom.X / 16:F1})");
        Order("停止");
        for (int x = 102; x <= 105; x++)
        {
            for (int y = 139; y <= 142; y++) Terraria.Main.tile[x, y].LiquidAmount = 0;
            ConstructionTile(x, 140, TileID.Stone);
        }
        // Broken return waypoint invalidates obsolete support instead of wasting a full leg timeout.
        Call(map, "Clear");
        PutFeet(origin);
        Order("探索附近，范围20格");
        Walk(80);
        var activeWork = tasks.GetType().GetField("worldWork", all)!.GetValue(tasks);
        var orderField = activeWork != null ? Property(activeWork, "Order") : null;
        if (orderField != null)
        {
            var trailList = (List<Vector2>)orderField.GetType().GetField("trail", all)!.GetValue(orderField)!;
            if (trailList.Count >= 2)
            {
                Point mid = new((int)(trailList[^1].X / 16f), (int)(trailList[^1].Y / 16f));
                PutFeet(new Vector2((mid.X + 4) * 16 + 8, mid.Y * 16));
                for (int dx = -1; dx <= 1; dx++) { var removed = Terraria.Main.tile[mid.X + dx, mid.Y]; removed.HasTile = false; }
                Call(orderField, "RequestSafetyReturn", "测试断桥");
                Tick(3);
                Check(Call(map, "Hint", mid) == null, "broken return waypoint immediately invalidates stale memory support");
                for (int dx = -1; dx <= 1; dx++) ConstructionTile(mid.X + dx, mid.Y, TileID.Stone);
            }
        }
        Order("停止");
    }
}
