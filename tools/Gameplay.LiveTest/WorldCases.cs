using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace TerrariaPlayerAgent.Common;

public sealed partial class MultiplayerTasks
{
    internal object? LiveReceipt => lastWorldWork;
    internal object? GrowthReceipt(string? goal) => planReceipt is { } receipt &&
        receipt.Goal.id == goal && receipt.Goal.Plan?.Growth != null ? receipt.Evidence : null;
    internal int LiveGrantCount => shared.Count;
    internal bool LiveGrant(Chest chest) => shared.Any(g => g.Target.Storage == chest && g.Type == ItemID.Wood && g.Remaining == 10);
}

public sealed partial class LiveTest
{
    private readonly List<int> boxes = [];
    private object? priorReceipt;
    private bool answered, surveyAltered;
    private int priorArrows, priorBows, surveyMaxDepth, surveyRecallWait;
    private Item[] controllerPack = [];
    private static int Dropped(int type) => Main.item.Where(i => i.active && i.type == type).Sum(i => i.stack);
    private int TargetX => X + 3;
    private int TargetY => Y - 1;
    private string Command => Case.command.Replace("{x}", TargetX.ToString()).Replace("{y}", TargetY.ToString())
        .Replace("{end}", (TargetX + 3).ToString()).Replace("{floor}", Y.ToString())
        .Replace("{top}", (TargetY - 5).ToString()).Replace("{above}", (TargetY - 1).ToString())
        .Replace("{trackEnd}", (TargetX + 5).ToString()).Replace("{ramp}", (TargetY - 2).ToString());

    private void Box(int offset, string name, int wood)
    {
        int slot = WorldGen.PlaceChest(X + offset, TargetY);
        if (slot < 0) throw new InvalidOperationException("Could not place " + name);
        boxes.Add(slot);
        var b = Main.chest[slot];
        b.name = name;
        if (wood > 0) b.item[0] = new Item(ItemID.Wood, wood);
    }

    private int SurveyEnd => Id == "survey-long" ? 118 : 36;

    private void PrepareWorld(Player p)
    {
        ResetWorkEvidence();
        answered = surveyAltered = false;
        surveyMaxDepth = surveyRecallWait = 0;
        priorArrows = Dropped(ItemID.WoodenArrow);
        priorBows = Dropped(ItemID.WoodenBow);
        if (Id == "follow-craft")
        {
            p.inventory[0] = new Item(ItemID.Wood, 100);
            if (!WorldGen.PlaceObject(X + 30, Y - 1, TileID.WorkBenches, mute: true))
                throw new InvalidOperationException("No workbench at follow destination");
        }
        if (Case.setup is "bench" or "grow-armor" or "multi" or "house")
        {
            if (!WorldGen.PlaceObject(X - 2, TargetY, TileID.WorkBenches, mute: true))
                throw new InvalidOperationException("No workbench");
        }
        switch (Case.setup)
        {
            case "survey":
                if (Id == "survey-cave-branch")
                {
                    p.inventory[0] = new Item(ItemID.CopperPickaxe);
                    p.inventory[1] = new Item(ItemID.CopperShortsword);
                    p.inventory[2] = new Item(ItemID.LesserHealingPotion, 3);
                    p.inventory[3] = new Item(ItemID.Torch, 30);
                    p.inventory[4] = new Item(ItemID.Rope, 50);
                    p.armor[0] = new Item(ItemID.WoodHelmet);
                    p.armor[1] = new Item(ItemID.WoodBreastplate);
                    p.armor[2] = new Item(ItemID.WoodGreaves);
                    p.armor[3] = new Item(ItemID.CloudinaBottle);
                    p.miscEquips[4] = new Item(ItemID.GrapplingHook);
                    // Natural irregular two-branch cave: entry -> vertical shaft with rope & platforms ->
                    // upper dead-end branch ending in a 4-tile deep flooded pit, and lower irregular cavern with Iron Ore.
                    for (int x = X - 3; x <= X + 44; x++)
                    for (int y = Y - 7; y <= Y + 14; y++)
                        Main.tile[x, y].ResetToType(TileID.Stone);
                    for (int x = X - 2; x <= X + 27; x++)
                    for (int y = Y - 5; y <= Y - 1; y++)
                        Main.tile[x, y].ClearEverything();
                    Main.tile[X + 17, Y - 1].ResetToType(TileID.Stone);
                    Main.tile[X + 18, Y - 1].ResetToType(TileID.Stone);
                    // Deep water pit at end of upper branch (4 tiles deep)
                    for (int x = X + 22; x <= X + 26; x++)
                    for (int y = Y; y <= Y + 3; y++)
                    {
                        var wt = Main.tile[x, y];
                        wt.ClearEverything();
                        wt.LiquidType = LiquidID.Water;
                        wt.LiquidAmount = 255;
                    }
                    // Vertical shaft down to lower cavern with rope + staggered platforms
                    for (int x = X + 10; x <= X + 13; x++)
                    for (int y = Y; y <= Y + 9; y++)
                        Main.tile[x, y].ClearEverything();
                    for (int x = X + 10; x <= X + 13; x++)
                    {
                        Main.tile[x, Y].ResetToType(TileID.Platforms);
                        Main.tile[x, Y + 4].ResetToType(TileID.Platforms);
                        Main.tile[x, Y + 8].ResetToType(TileID.Platforms);
                    }
                    for (int y = Y - 1; y <= Y + 9; y++)
                        Main.tile[X + 11, y].ResetToType(TileID.Rope);
                    // Lower irregular cavern leading to Iron Ore
                    for (int x = X + 14; x <= X + 40; x++)
                    for (int y = Y + 5; y <= Y + 9; y++)
                        Main.tile[x, y].ClearEverything();
                    Main.tile[X + 22, Y + 9].ResetToType(TileID.Stone);
                    Main.tile[X + 23, Y + 9].ResetToType(TileID.Stone);
                    for (int x = X + 29; x <= X + 31; x++)
                        Main.tile[x, Y + 10].ClearEverything();
                    Main.tile[X + 36, Y + 9].ResetToType(TileID.Iron);
                    Main.tile[X + 37, Y + 9].ResetToType(TileID.Iron);
                    break;
                }
                if (Id == "survey-broken-return")
                {
                    p.inventory[0] = new Item(ItemID.CopperPickaxe);
                    p.inventory[1] = new Item(ItemID.CopperShortsword);
                    p.inventory[2] = new Item(ItemID.LesserHealingPotion, 2);
                    // Upper bridge at Y with open lower alternate terraced passage at Y+6 beneath it.
                    for (int x = X - 3; x <= X + 30; x++)
                    for (int y = Y - 6; y <= Y + 8; y++)
                        Main.tile[x, y].ResetToType(TileID.Stone);
                    for (int x = X - 2; x <= X + 28; x++)
                    for (int y = Y - 5; y <= Y - 1; y++)
                        Main.tile[x, y].ClearEverything();
                    for (int x = X + 4; x <= X + 20; x++)
                    for (int y = Y + 1; y <= Y + 5; y++)
                        Main.tile[x, y].ClearEverything();
                    for (int x = X + 5; x <= X + 6; x++)
                    {
                        Main.tile[x, Y].ResetToType(TileID.Platforms);
                        Main.tile[x, Y + 3].ResetToType(TileID.Platforms);
                    }
                    for (int x = X + 18; x <= X + 19; x++)
                    {
                        Main.tile[x, Y].ResetToType(TileID.Platforms);
                        Main.tile[x, Y + 3].ResetToType(TileID.Platforms);
                    }
                    Main.tile[X + 26, Y - 1].ResetToType(TileID.Iron);
                    break;
                }
                if (Id == "survey-recall-landing")
                {
                    p.inventory[0] = new Item(ItemID.CopperPickaxe);
                    p.inventory[1] = new Item(ItemID.CopperShortsword);
                    p.inventory[2] = new Item(ItemID.MagicMirror);
                    for (int x = X - 3; x <= X + 28; x++)
                        Main.tile[x, Y - 5].ResetToType(TileID.Stone);
                    for (int y = Y - 4; y < Y; y++)
                    {
                        Main.tile[X - 3, y].ResetToType(TileID.Stone);
                        Main.tile[X + 28, y].ResetToType(TileID.Stone);
                    }
                    break;
                }
                for (int x = X - 3; x <= X + SurveyEnd + 6; x++)
                    Main.tile[x, Y - 5].ResetToType(TileID.Stone);
                for (int y = Y - 4; y < Y; y++)
                    Main.tile[X - 3, y].ResetToType(TileID.Stone);
                if (Id is "survey-mine" or "survey-long")
                {
                    p.inventory[0] = new Item(ItemID.CopperPickaxe);
                    p.inventory[1] = new Item(ItemID.CopperShortsword);
                    p.inventory[2] = new Item(ItemID.LesserHealingPotion, 3);
                    p.inventory[3] = new Item(ItemID.Torch, 30);
                    p.inventory[4] = new Item(ItemID.Rope, 50);
                    p.armor[0] = new Item(ItemID.WoodHelmet);
                    p.armor[1] = new Item(ItemID.WoodBreastplate);
                    p.armor[2] = new Item(ItemID.WoodGreaves);
                    for (int y = Y - 4; y < Y; y++)
                        Main.tile[X + SurveyEnd + 6, y].ResetToType(TileID.Stone);
                    Main.tile[X + 12, Y - 1].ResetToType(TileID.Iron);
                    Main.tile[X + SurveyEnd, Y - 1].ResetToType(TileID.Iron);
                }
                else Main.tile[X + 36, Y].ResetToType(TileID.Iron);
                break;
            case "disk": Box(-5, "补给箱", 20); break;
            case "box":
                Box(Id == "box-change" ? 12 : 3, "补给箱", 20);
                if (Id == "clarify") Box(-4, "备用箱", 10);
                break;
            case "expand":
                Box(3, "混合箱", 0);
                for (int i = 0; i < 8; i++)
                {
                    Main.chest[boxes[0]].item[i] = new Item(ItemID.WoodenSword);
                    Main.chest[boxes[0]].item[i + 8] = new Item(ItemID.CopperPickaxe);
                }
                p.inventory[0] = new Item(ItemID.Chest);
                break;
            case "grow-armor":
                p.inventory[0] = new Item(ItemID.CopperPickaxe);
                p.inventory[1] = new Item(ItemID.Wood, 60);
                break;
            case "grow-ore":
                if (!WorldGen.PlaceObject(X - 3, TargetY, TileID.Furnaces, mute: true) ||
                    !WorldGen.PlaceObject(X - 1, TargetY, TileID.Anvils, mute: true))
                    throw new InvalidOperationException("Growth stations unavailable");
                p.inventory[0] = new Item(ItemID.CopperPickaxe);
                p.inventory[1] = new Item(ItemID.IronBar, 9);
                p.inventory[2] = new Item(ItemID.Wood, 3);
                p.inventory[3] = new Item(ItemID.IronOre, 2);
                Main.tile[TargetX, TargetY].ResetToType(TileID.Iron);
                break;
            case "pack-sort":
            case "pack-stack":
                controllerPack = Controller.inventory.Select(item => item.Clone()).ToArray();
                p.inventory[0] = new Item(ItemID.Wood, 3);
                p.inventory[19] = new Item(ItemID.Wood, 5) { favorited = true };
                p.inventory[28] = new Item(ItemID.Wood, 8);
                p.inventory[36] = new Item(ItemID.Wood, 7);
                p.inventory[46] = new Item(ItemID.WoodenSword);
                if (Id == "pack-stack")
                {
                    Box(-4, "甲箱", 10);
                    Box(3, "乙箱", 10);
                    foreach (int index in boxes)
                    {
                        Item[] items = Main.chest[index].item;
                        items[0].stack = items[0].maxStack - 9;
                        for (int i = 1; i < items.Length; i++) items[i] = new Item(ItemID.WoodenSword);
                    }
                }
                break;
            case "sort":
                Box(-4, "原木箱", 10); Box(3, "备用箱", 10);
                p.inventory[0] = new Item(ItemID.Chest, 2);
                break;
            case "bench":
                p.inventory[0] = new Item(ItemID.Wood, 100);
                p.inventory[1] = new Item(ItemID.StoneBlock, 10);
                break;
            case "multi":
                Box(-5, "原木箱", 9); Box(3, "备用箱", 10); Box(7, "交付箱", 0);
                break;
            case "house": Box(-5, "工料箱", 300); Main.chest[boxes[0]].item[1] = new Item(ItemID.Torch, 10); break;
            case "block": p.inventory[0] = new Item(ItemID.Wood, 5); break;
            case "bridge": p.inventory[0] = new Item(ItemID.WoodPlatform, 9); break;
            case "wire":
                p.inventory[0] = new Item(ItemID.Wrench);
                p.inventory[1] = new Item(ItemID.Wire, 10);
                break;
            case "water":
            case "shimmer":
                p.inventory[0] = new Item(ItemID.EmptyBucket);
                Main.tile[TargetX - 1, TargetY].ResetToType(TileID.Stone);
                Main.tile[TargetX + 1, TargetY].ResetToType(TileID.Stone);
                Tile t = Main.tile[TargetX, TargetY];
                t.LiquidType = Case.setup == "water" ? LiquidID.Water : LiquidID.Shimmer;
                t.LiquidAmount = 255;
                break;
        }
        PrepareWorkFixtures(p);
    }

    private static void SelectArea(string setup, int x, int y)
    {
        if (setup == "changed") x++;
        var player = Main.LocalPlayer;
        player.inventory[49] = new Item(ModContent.ItemType<ConstructionWand>());
        NetMessage.SendData(MessageID.SyncEquipment, -1, -1, null, player.whoAmI, 49);
        var selection = player.GetModPlayer<ConstructionWandSelection>();
        selection.OnEnterWorld();
        selection.Click(true, default);
        selection.Click(false, new Point(x, y - (setup == "house" ? 6 : 0)));
        selection.Click(false, new Point(x + (setup == "house" ? 11 : 8), y));
    }

    private int Stock(int i, int type) => Main.chest[boxes[i]].item.Where(t => t.type == type).Sum(t => t.stack);
    private IEnumerable<Tile> Site => from x in Enumerable.Range(TargetX, 12)
                                      from y in Enumerable.Range(TargetY - 6, 7)
                                      select Main.tile[x, y];
    private object? WorldSample()
    {
        if (Case.suite is not ("model" or "control" or "dialogue" or "protocol" or "fault" or "harvest" or "storage" or "crafting" or "construction" or "wiring" or "liquid" or "engineering")) return null;
        var tile = Main.tile[TargetX, TargetY];
        return new
        {
            targetX = TargetX,
            targetY = TargetY,
            tile.HasTile,
            tile.TileType,
            tile.LiquidAmount,
            tile.LiquidType,
            work = WorkSnapshot(),
            wires = Site.Count(t => t.RedWire),
            blocks = Site.Count(t => t.HasTile),
            walls = Site.Count(t => t.WallType != WallID.None),
            boxes = boxes.Select(i => new
            {
                Main.chest[i].name,
                Main.chest[i].x,
                Main.chest[i].y,
                stock = Main.chest[i].item.Where(t => !t.IsAir).Select(t => new { t.type, t.stack }).ToArray()
            }).ToArray(),
            grant = boxes.Count > 0 && Tasks.LiveGrant(Main.chest[boxes[0]])
        };
    }

    private bool ObserveWorld(Player p)
    {
        if (Case.setup == "survey")
        {
            if (accepted == false) { Finish("FAIL", "Survey rejected at ingress"); return true; }
            NoteWorkGoal();
            surveyMaxDepth = Math.Max(surveyMaxDepth, (int)(p.Bottom.Y / 16f) - Y);
            if (Id == "survey-recall-landing" && !answered && proposals >= 1 && Tasks.LiveIntent == "confirmation")
            {
                answered = true;
                Send("message", "确认");
                return WaitFor("survey-recall: confirmed authorized recall offer");
            }
            if (Id == "survey-broken-return" && !surveyAltered && p.Center.X >= (X + 14) * 16)
            {
                surveyAltered = true;
                for (int x = X + 7; x <= X + 12; x++) Main.tile[x, Y].ClearEverything();
                NetMessage.SendTileSquare(-1, X + 6, Y - 1, 8, 3);
                Log("survey-alter", new { kind = "bridge_destroyed", x = p.Center.X / 16f });
            }
            if (Id == "survey-recall-landing" && !surveyAltered && workId != null && p.Center.X >= (X + 10) * 16)
            {
                surveyAltered = true;
                for (int x = X + 4; x <= X + 6; x++)
                for (int y = Y - 5; y <= Y - 1; y++)
                    Main.tile[x, y].ResetToType(TileID.Stone);
                NetMessage.SendTileSquare(-1, X + 3, Y - 5, 5, 6);
                Log("survey-alter", new { kind = "tunnel_sealed", x = p.Center.X / 16f });
            }
            if (Id == "survey-defense" && workId != null && Tasks.CurrentGoalId == workId)
            {
                if (enemy == null && p.Center.X - start >= 160 && !SpawnTarget(p, 2)) return true;
                workPaused |= enemy != null && Tasks.LivePaused;
                workResumed |= workPaused && !Tasks.LivePaused && defense && damage > 0 && p.Center.X - start > 320;
            }
            if (workId == null || Tasks.CurrentGoalId != null || ReferenceEquals(priorReceipt, Tasks.LiveReceipt))
                return WaitFor($"survey: workId={workId ?? "none"}, goal={Tasks.CurrentGoalId ?? "none"}, depth={surveyMaxDepth}, altered={surveyAltered}");
            var receipt = JsonSerializer.SerializeToElement(Tasks.LiveReceipt);
            if (Id == "survey-recall-landing")
            {
                bool landedHome = Math.Abs(p.Center.X - Main.spawnTileX * 16) <= 192 &&
                    Math.Abs(p.Bottom.Y - Main.spawnTileY * 16) <= 192 &&
                    p.Bottom.Y < (Y - 20) * 16 && !p.dead;
                if (!landedHome && ++surveyRecallWait < 180)
                    return WaitFor($"survey-recall: waiting magic mirror teleport ({surveyRecallWait}/180, y={p.Bottom.Y / 16:F1} vs spawn {Main.spawnTileY})");
                Log("survey", new { receipt, landedHome, x = p.Center.X / 16f, y = p.Bottom.Y / 16f, spawnX = Main.spawnTileX, spawnY = Main.spawnTileY, mirror = Count(p, ItemID.MagicMirror) });
                if (surveyAltered && proposals == 1 && confirmations == 1 &&
                    Field(receipt, "reasonCode") == "return_blocked" && landedHome && Count(p, ItemID.MagicMirror) == 1)
                    Pass();
                else Finish("FAIL", $"Authorized recall did not verify landing (altered={surveyAltered}, code={Field(receipt, "reasonCode")}, landed={landedHome})");
                return true;
            }
            Log("survey", new { receipt, surveyMaxDepth, surveyAltered });
            bool returnedHome = Math.Abs(p.Center.X - start) <= GroundNavigation.Tolerance &&
                Math.Abs(p.Bottom.Y - Y * 16) <= 10 && LocalTerrain.Grounded(p) && !p.dead && proposals == 0 && confirmations == 0;
            if (Id == "survey-cave-branch")
            {
                if (Field(receipt, "parentTaskId") == workId && Field(receipt, "reasonCode") == "explored" &&
                    Field(receipt, "status") == "succeeded" && surveyMaxDepth >= 8 &&
                    Count(p, ItemID.IronOre) == 1 && returnedHome)
                    Pass();
                else Finish("FAIL", $"Cave branch survey incomplete (depth={surveyMaxDepth}, ore={Count(p, ItemID.IronOre)}, returned={returnedHome}, code={Field(receipt, "reasonCode")})");
                return true;
            }
            if (Id == "survey-broken-return")
            {
                if (surveyAltered && Field(receipt, "parentTaskId") == workId && Field(receipt, "reasonCode") == "explored" &&
                    Field(receipt, "status") == "succeeded" && surveyMaxDepth >= 3 &&
                    FacilityMemory.Current.Exploration.Hint(new(X + 26, Y - 1))?.Feature == ExplorationMemory.Kind.Ore && returnedHome)
                    Pass();
                else Finish("FAIL", $"Broken return replan failed (altered={surveyAltered}, depth={surveyMaxDepth}, returned={returnedHome}, code={Field(receipt, "reasonCode")})");
                return true;
            }
            bool mined = Id is "survey-mine" or "survey-long";
            if ((Id != "survey-defense" || workResumed) && Field(receipt, "parentTaskId") == workId && Field(receipt, "reasonCode") == "explored" &&
                Field(receipt, "status") == "succeeded" && receipt.TryGetProperty("evidence", out var survey) &&
                (Id == "survey-long" ? Number(survey, "farthest") is >= 109 and <= 128 : Number(survey, "farthest") is >= 27 and <= 40) && Number(survey, "scans") >= 4 &&
                (mined ? Number(survey, "spent") == 2 && Number(survey, "received") == 2 &&
                    Count(p, ItemID.IronOre) == 2 && !Main.tile[X + 12, Y - 1].HasTile && !Main.tile[X + SurveyEnd, Y - 1].HasTile :
                    Number(survey, "spent") == 0 && Main.tile[X + 36, Y].HasTile && Main.tile[X + 36, Y].TileType == TileID.Iron &&
                    FacilityMemory.Current.Exploration.Hint(new(X + 36, Y))?.Feature == ExplorationMemory.Kind.Ore) &&
                returnedHome) Pass();
            else Finish("FAIL", "Survey did not verify ore and return");
            return true;
        }
        if (Case.suite is not ("model" or "storage" or "crafting" or "construction" or "wiring" or "liquid" or "engineering")) return false;
        NoteWorkGoal();
        if (AdvanceWorkScenario(p)) return true;
        if (Id.StartsWith("source") && (proposals != 0 || confirmations != 0 || confirmed ||
            Id == "source-full" && Tasks.LiveIntent == "clarification"))
        { Finish("FAIL", "Unnecessary crafting prompt"); return true; }
        if (Case.setup == "bench" && Id.StartsWith("source") && !answered && Tasks.LiveIntent == "clarification")
        {
            answered = true;
            Send("message", Id switch { "source" => "随便", "source-any" => "都可以", _ => "只用备料" });
            return true;
        }
        if (Case.setup == "expand")
            foreach (var b in WorldChest.Nearby(p))
                if (!boxes.Contains(b.Index) && b.Tile.Y == TargetY - 1) boxes.Add(b.Index);
        if (age < 15 || Tasks.CurrentGoalId != null)
            return WaitFor($"work active: goal={Tasks.CurrentGoalId ?? "none"}, act={Tasks.Activity}");
        if (Case.setup is "grow-armor" or "grow-ore")
        {
            if (Tasks.GrowthReceipt(workId) is not { } record)
            {
                if (age < 100 || Tasks.LiveIntent == "confirmation") return false;
                Finish("FAIL", "No bound growth receipt");
                return true;
            }
            var growth = JsonSerializer.SerializeToElement(record);
            Log("growth-receipt", record);
            bool ok = Field(growth, "status") == "succeeded" && Field(growth, "reasonCode") == "growth_confirmed";
            if (Id == "grow-ore")
                ok &= confirmed && !Main.tile[TargetX, TargetY].HasTile && Count(p, ItemID.IronOre) == 0 &&
                    Count(p, ItemID.IronBar) == 0 && Count(p, ItemID.Wood) == 0 && p.HeldItem.type == ItemID.IronPickaxe &&
                    p.HeldItem.pick > p.inventory[0].pick && growth.GetProperty("receipts").GetArrayLength() == 2;
            else
                ok &= !confirmed && p.armor.Take(3).Count(i => !i.IsAir && i.defense > 0) == 1 &&
                    Count(p, ItemID.Wood) < 60 && !Main.npc.Any(n => n.active && n.boss);
            if (ok) Pass(); else Finish("FAIL", "Growth outcome or equipment mismatch");
            return true;
        }
        if (Id.StartsWith("dash-work") && !sawDash && age > 45 && Stock(0, ItemID.Wood) == 12 && Count(p, ItemID.Wood) == 8)
        { Finish("INCONCLUSIVE", "Chest reached without dash"); return true; }
        if (Id == "dash-work-stop" && stopped > 0)
        {
            if (age < stopped + 60) return true;
            if (Demo.StopRevision > revision && Math.Abs(p.velocity.X) < .05f && Count(p, ItemID.Wood) == 0 && Stock(0, ItemID.Wood) == 20 &&
                Field(WorkReceipt(), "status") == "cancelled") Pass();
            else Finish("FAIL", "Dash cancellation did not preserve stock or stop input");
            return true;
        }
        Tile tile = Main.tile[TargetX, TargetY];
        int wood = Count(p, ItemID.Wood);
        var proof = WorkReceipt();
        string? status = Field(proof, "status");
        string? code = Field(proof, "reasonCode");
        JsonElement evidence = proof.TryGetProperty("evidence", out var ev) ? ev : EmptyProof;
        bool success = Case.setup switch
        {
            "box" when Id == "model-take" => confirmed && outcome == "propose" && skill == "take_chest" && wood == 8 && Stock(0, ItemID.Wood) == 12,
            "box" when Id.StartsWith("grant") => Tasks.LiveGrant(Main.chest[boxes[0]]) && Stock(0, ItemID.Wood) == 20 && wood == 0,
            "box" => ChestTransfer(evidence) && wood == 8 && Stock(0, ItemID.Wood) == 12 && proposals == 0 && confirmations == 0 && !confirmed,
            "expand" => Number(evidence, "built") == 1 && boxes.Count == 2 && Count(p, ItemID.Chest) == 0 && Enumerable.Range(0, 2).Sum(i => Stock(i, ItemID.WoodenSword)) == 8 &&
                Enumerable.Range(0, 2).Sum(i => Stock(i, ItemID.CopperPickaxe)) == 8 && boxes.All(i => Main.chest[i].item.Count(t => !t.IsAir) == 8),
            "pack-sort" => code == "pack_sorted" && wood == 23 && p.inventory[0].stack == 3 &&
                p.inventory[19].favorited && p.inventory[10].type == ItemID.WoodenSword && p.inventory[11].stack == 15,
            "pack-stack" => confirmed && code == "stacked" && wood == 8 && p.inventory[0].stack == 3 &&
                p.inventory[19].favorited && Number(evidence, "stored") == 15 &&
                Stock(0, ItemID.Wood) + Stock(1, ItemID.Wood) == 2 * new Item(ItemID.Wood).maxStack - 3,
            "sort" => Number(evidence, "moved") > 0 && Count(p, ItemID.Chest) == 2 && (Stock(0, ItemID.Wood), Stock(1, ItemID.Wood)) is (0, 20) or (20, 0) && wood == 0,
            "bench" when Id == "sword" => Number(evidence, "made") == 1 && Count(p, ItemID.WoodenSword) == 1 && wood == 93 && Count(p, ItemID.StoneBlock) == 10,
            "bench" when Id == "handoff-msg" => Handoff(p, evidence),
            "bench" => new[] { ItemID.WoodHelmet, ItemID.WoodBreastplate, ItemID.WoodGreaves }.Select((type, i) =>
                p.armor[i].type == type || Id.StartsWith("source") && Count(p, type) == 1).All(v => v) && wood == 25 && Number(evidence, "made") == 3 &&
                (Id.StartsWith("source") ? answered == (Id != "source-full") : Number(evidence, "equipped") == 3),
            "multi" => Stock(2, ItemID.WoodenSword) == 1 && Stock(2, ItemID.WoodenBow) == 1 && wood == 0 &&
                Stock(0, ItemID.Wood) + Stock(1, ItemID.Wood) == 2 && Stock(2, ItemID.Wood) == 0 &&
                Count(p, ItemID.WoodenSword) == 0 && Count(p, ItemID.WoodenBow) == 0 && Number(evidence, "deposited") == 2 && Number(evidence, "made") == 2,
            "block" => tile.HasTile && tile.TileType == TileID.WoodBlock && wood == 4,
            "house" => Stock(0, ItemID.Wood) == 236 && Stock(0, ItemID.Torch) == 9 && wood == 0 &&
                Count(p, ItemID.WoodWall) == 2 && Housing(evidence, code, 7),
            "bridge" => Number(evidence, "used") == 9 && Platforms() == 9 && Count(p, ItemID.WoodPlatform) == 0,
            "wire" => Enumerable.Range(TargetX, 4).All(x => Main.tile[x, TargetY].RedWire) && Count(p, ItemID.Wire) == 6 && Number(evidence, "wiresUsed") == 4,
            "water" => Number(evidence, "liquidOps") == 1 && tile.LiquidAmount == 0 && Count(p, ItemID.WaterBucket) == 1 && Count(p, ItemID.EmptyBucket) == 0,
            "shimmer" => accepted == false && tile.LiquidAmount == 255 && Count(p, ItemID.EmptyBucket) == 1 && replies.Contains("终极吸收绵"),
            _ => CheckWorkFixtures(p, status, code, evidence)
        };
        bool refusal = Id is "shimmer" or "lava" or "spill" or "wire-trap" or "house-lack" or "take-duplicate";
        bool noWrite = refusal || Id.StartsWith("grant");
        bool domainRefusal = Id is "take-full" or "take-protected" or "craft-lack" or "craft-stop"
            or "tunnel-wire" or "tunnel-box" or "tunnel-hard" or "shaft-lava" or "track-lack" or "wire-large" or "wire-change";
        bool valid = Id == "tunnel-box" && status == "succeeded" && code == "tunnel_complete" ? true : noWrite ? status == null && (!refusal || accepted == false)
            : domainRefusal ? status is "failed" or "partial" or "cancelled"
            : Id == "handoff-msg" ? status == "partial" && code == "handoff_pending"
            : status == "succeeded" && proof.TryGetProperty("committed", out var commit) && commit.ValueKind == JsonValueKind.True;
        // Item removal and player slot updates travel separately. Require a stable
        // balance across multiple client samples, even after the first receipt.
        if (Id == "handoff-msg")
            receivedTicks = success && valid && ControllerReceived() ? receivedTicks + 1 : 0;
        if (success && valid && (Case.entry != "goal" || accepted == !refusal))
        {
            if (Case.setup is "pack-sort" or "pack-stack" &&
                (Controller.inventory == p.inventory || controllerPack.Length != Controller.inventory.Length ||
                controllerPack.Where((item, slot) => !WorldChest.Equivalent(item, Controller.inventory[slot])).Any()))
            {
                Finish("FAIL", "Controller inventory changed during AI backpack operation");
                return true;
            }
            if (Id == "handoff-msg" && receivedTicks < 18)
            {
                if (age < Case.limit - 1) return false;
                Finish("INCONCLUSIVE", "Confirmed drop, no stable player inventory receipt");
            }
            else Pass();
            return true;
        }
        if (status == "unknown") { Finish("INCONCLUSIVE", "Native outcome unknown"); return true; }
        if (age > 60 && accepted == false) { Finish("FAIL", "Goal rejected"); return true; }
        if (age > 90 && !noWrite && proof.ValueKind == JsonValueKind.Object && status == null && accepted == true)
        { Finish("INCONCLUSIVE", "Missing or stale work receipt"); return true; }
        if (Id == "handoff-msg" && status == "partial" && code == "handoff_pending" && age < Case.limit - 1) return false;
        if (age > 90 && Tasks.LiveIntent == "none" && (accepted == true || confirmed))
        { Finish("FAIL", "Terminal state without expected transaction"); return true; }
        return WaitFor($"work check: status={status ?? "null"}, code={code ?? "null"}, accepted={accepted}, intent={Tasks.LiveIntent}, success={success}, valid={valid}");
    }
}
