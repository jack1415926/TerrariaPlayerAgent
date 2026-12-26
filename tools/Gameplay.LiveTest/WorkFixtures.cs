using System;
using System.Linq;
using System.Text.Json;
using Terraria;
using Terraria.ID;

namespace TerrariaPlayerAgent.Common;

public sealed partial class LiveTest
{
    private void PrepareWorkFixtures(Player p)
    {
        switch (Id)
        {
            case "dash-work-shield":
            case "dash-work-tabi":
            case "dash-work-stop":
            case "take-far": Box(20, "远端箱", 20); break;
            case "take-duplicate": Box(-5, "同名箱", 20); Box(3, "同名箱", 20); break;
            case "take-protected":
                Box(3, "收藏箱", 20);
                Main.chest[boxes[0]].item[0].favorited = true;
                break;
            case "take-full":
                Box(3, "满包箱", 20);
                for (int n = 0; n < 50; n++) p.inventory[n] = new Item(ItemID.WoodenSword);
                break;
            case "sort-exclude":
                Box(-5, "原木箱", 10); Box(3, "备用箱", 10); Box(7, "私人箱", 37);
                break;
            case "craft-lack":
            case "craft-stop":
                if (!WorldGen.PlaceObject(X - 2, TargetY, TileID.WorkBenches, mute: true))
                    throw new InvalidOperationException("No workbench");
                p.inventory[0] = new Item(ItemID.Wood, Id == "craft-lack" ? 6 : 21);
                break;
            case "house-short":
                p.inventory[0] = new Item(ItemID.Wood, 29);
                p.inventory[1] = new Item(ItemID.WoodWall, 40);
                p.inventory[2] = new Item(ItemID.WorkBench);
                p.inventory[3] = new Item(ItemID.WoodenChair);
                p.inventory[4] = new Item(ItemID.Torch);
                p.inventory[5] = new Item(ItemID.WoodenDoor);
                break;
            case "house-lack": p.inventory[0] = new Item(ItemID.Wood, 5); break;
            case "bridge-resume": p.inventory[0] = new Item(ItemID.WoodPlatform, 9); break;
            case "wire-blue":
            case "wire-cut":
            case "wire-light":
            case "wire-trap":
                p.inventory[0] = new Item(Id == "wire-cut" ? ItemID.WireCutter : ItemID.WireKite);
                p.inventory[1] = new Item(ItemID.Wire, 10);
                for (int i = 0; i < 4; i++)
                {
                    var t = Main.tile[TargetX + i, TargetY];
                    t.RedWire = Id != "wire-light";
                    t.BlueWire = Id == "wire-cut";
                }
                if (Id is "wire-light" or "wire-trap")
                {
                    Main.tile[TargetX, TargetY].ResetToType(TileID.Switches);
                    Main.tile[TargetX + 3, TargetY].ResetToType(Id == "wire-light" ? TileID.Torches : TileID.Traps);
                    if (Id == "wire-trap") for (int i = 0; i < 4; i++) { var t = Main.tile[TargetX + i, TargetY]; t.RedWire = true; }
                }
                break;
            case "wire-actuator": p.inventory[0] = new Item(ItemID.Actuator, 2); break;
            case "wire-large":
            case "wire-change":
                Main.tile[TargetX, TargetY].ResetToType(TileID.Switches);
                if (Id == "wire-large") Main.tile[X + 90, Y - 12].ResetToType(TileID.Traps);
                // Keep all 2112 connected cells within the common reset rectangle.
                for (int x = TargetX; x <= X + 90; x++)
                    for (int y = Y - 12; y <= Y + 11; y++)
                    {
                        var t = Main.tile[x, y];
                        t.RedWire = true;
                    }
                break;
            case "spill": p.inventory[0] = new Item(ItemID.WaterBucket); break;
            case "lava":
            case "pour":
                p.inventory[0] = new Item(Id == "lava" ? ItemID.LavaBucket : ItemID.WaterBucket);
                Main.tile[TargetX - 1, TargetY].ResetToType(TileID.Stone);
                Main.tile[TargetX + 1, TargetY].ResetToType(TileID.Stone);
                break;
            case "tunnel":
                p.inventory[0] = new Item(ItemID.CopperPickaxe);
                for (int x = TargetX; x <= TargetX + 10; x++)
                    for (int y = Y - 4; y < Y; y++) Main.tile[x, y].ResetToType(TileID.Dirt);
                break;
            case "tunnel-wire":
            case "tunnel-hard":
                p.inventory[0] = new Item(ItemID.CopperPickaxe);
                var barrier = Main.tile[TargetX, TargetY];
                barrier.ResetToType(Id == "tunnel-wire" ? TileID.Dirt : TileID.LihzahrdBrick);
                barrier.RedWire = Id == "tunnel-wire";
                break;
            case "tunnel-box":
                p.inventory[0] = new Item(ItemID.CopperPickaxe);
                Box(3, "保护箱", 13);
                break;
            case "shaft":
            case "shaft-lava":
                p.inventory[0] = new Item(ItemID.CopperPickaxe);
                for (int x = TargetX; x < TargetX + 3; x++)
                    for (int y = Y; y <= Y + 3; y++) Main.tile[x, y].ResetToType(TileID.Dirt);
                if (Id == "shaft-lava")
                {
                    var lava = Main.tile[TargetX + 1, Y + 1];
                    lava.ClearEverything();
                    lava.LiquidType = LiquidID.Lava;
                    lava.LiquidAmount = 255;
                }
                break;
            case "track-slope":
            case "track-lack":
                p.inventory[0] = new Item(ItemID.MinecartTrack, Id == "track-slope" ? 6 : 2);
                p.inventory[1] = new Item(ItemID.CopperPickaxe);
                break;
        }
    }

    private int Tracks() => Site.Count(t => t.HasTile && t.TileType == TileID.MinecartTrack);
    private int ShaftLeaves() => Enumerable.Range(TargetX, 3).Sum(x => Enumerable.Range(Y, 3).Count(y => Main.tile[x, y].HasTile));
    private int TunnelLeaves() => Enumerable.Range(TargetX, 10).Sum(x => Enumerable.Range(Y - 3, 3).Count(y => Main.tile[x, y].HasTile));
    private object WorkSnapshot() => new
    {
        workId,
        workRequest,
        resumePlaced,
        resumed,
        topologyChanged,
        blue = Site.Count(t => t.BlueWire),
        lampFrame = Main.tile[TargetX + 3, TargetY].TileFrameX,
        switchFrame = Main.tile[TargetX, TargetY].TileFrameX,
        actuator = Main.tile[TargetX, Y].HasActuator,
        shaft = ShaftLeaves(),
        tunnel = TunnelLeaves(),
        tracks = Tracks(),
        circuitCells = Id is "wire-large" or "wire-change" ?
            Enumerable.Range(TargetX, 88).Sum(x => Enumerable.Range(Y - 12, 24).Count(y => Main.tile[x, y].RedWire)) : 0,
        handoff = Id == "handoff-msg" && Probe.ControllerValid ? new
        {
            inventory = DeliveryInventory(Controller),
            ground = Main.item.Take(Main.maxItems).Select((item, slot) => (item, slot))
                .Where(x => x.item.active && x.item.type is ItemID.WoodenBow or ItemID.WoodenArrow)
                .Select(x => new { x.slot, x.item.type, x.item.stack, x.item.noGrabDelay,
                    owner = x.item.playerIndexTheItemIsReservedFor, x.item.keepTime }).ToArray(),
            droppedBows = Dropped(ItemID.WoodenBow) - priorBows,
            droppedArrows = Dropped(ItemID.WoodenArrow) - priorArrows,
            playerBows = Count(Controller, ItemID.WoodenBow) - priorPlayerBows,
            playerArrows = Count(Controller, ItemID.WoodenArrow) - priorPlayerArrows
        } : null
    };

    private bool CheckWorkFixtures(Player p, string? status, string? code, JsonElement e)
    {
        var t = Main.tile[TargetX, TargetY];
        int wood = Count(p, ItemID.Wood), swords = Count(p, ItemID.WoodenSword);
        bool PairedWires(bool red, bool blue) => Enumerable.Range(TargetX, 4).All(x =>
            Main.tile[x, TargetY].RedWire == red && Main.tile[x, TargetY].BlueWire == blue);
        return Id switch
        {
            "dash-work-shield" or "dash-work-tabi" => sawDash && ChestTransfer(e) && wood == 8 && Stock(0, ItemID.Wood) == 12 && p.Center.X - start > 160,
            "take-far" => ChestTransfer(e) && wood == 8 && Stock(0, ItemID.Wood) == 12 && p.Center.X - start > 160 && moving >= 20,
            "take-duplicate" => replies.Contains("多个") && wood == 0 && Stock(0, ItemID.Wood) == 20 && Stock(1, ItemID.Wood) == 20,
            "take-protected" => code == "chest_unavailable" && wood == 0 && Stock(0, ItemID.Wood) == 20 &&
                Main.chest[boxes[0]].item[0].favorited && replies.Contains("收藏"),
            "take-full" => code == "chest_unavailable" && wood == 0 && Stock(0, ItemID.Wood) == 20 && swords == 50 && replies.Contains("容量不足"),
            "sort-exclude" => (Stock(0, ItemID.Wood), Stock(1, ItemID.Wood)) is (20, 0) or (0, 20) && wood == 0 &&
                Main.chest[boxes[2]].name == "私人箱" && Main.chest[boxes[2]].item[0].stack == 37 && Stock(2, ItemID.Wood) == 37,
            "craft-lack" => wood == 6 && swords == 0 && Number(e, "made") == 0 && (replies.Contains("缺少") || replies.Contains("不足")),
            "craft-stop" => stopped > 0 && Demo.StopRevision > revision && status == "cancelled" && swords is > 0 and < 3 &&
                wood + 7 * swords == 21 && Number(e, "made") == swords,
            "house-short" => Housing(e, code, 6) && wood == 0 && p.inventory.Take(6).All(i => i.IsAir),
            "house-lack" => replies.Contains("背包缺少") && wood == 5 && Site.All(cell => !cell.HasTile && cell.WallType == WallID.None),
            "bridge-resume" => resumed && Platforms() == 9 && Count(p, ItemID.WoodPlatform) == 0 && Number(e, "used") == 9 - resumePlaced,
            "wire-blue" => PairedWires(true, true) && Count(p, ItemID.Wire) == 6 && Number(e, "wiresUsed") == 4,
            "wire-cut" => PairedWires(false, true) && Number(e, "changed") == 4,
            "wire-light" => PairedWires(true, false) && Count(p, ItemID.Wire) == 6 && code == "wired_and_tested" &&
                Main.tile[TargetX + 3, TargetY].TileFrameX != 0,
            "wire-actuator" => Main.tile[TargetX, Y].HasActuator && Count(p, ItemID.Actuator) == 1,
            "wire-trap" => replies.Contains("陷阱") && t.TileFrameX == 0 && PairedWires(true, false),
            "wire-large" => code == "hazard_confirmation_required" && replies.Contains("陷阱") && t.TileFrameX == 0 &&
                Main.GameUpdateCount - workRequest > 8,
            "wire-change" => topologyChanged && t.TileFrameX == 0 && code == "hazard_confirmation_required" &&
                e.GetRawText().Contains("circuit_invalidated_restart") && replies.Contains("陷阱"),
            "pour" => t.LiquidType == LiquidID.Water && t.LiquidAmount == 255 && Count(p, ItemID.WaterBucket) == 0 &&
                Count(p, ItemID.EmptyBucket) == 1 && Number(e, "liquidOps") == 1,
            "spill" => Count(p, ItemID.WaterBucket) == 1 && Site.All(cell => cell.LiquidAmount == 0) && replies.Contains("外溢"),
            "lava" => Count(p, ItemID.LavaBucket) == 1 && t.LiquidAmount == 0 && replies.Contains("岩浆"),
            "tunnel" => code == "tunnel_complete" && TunnelLeaves() == 0 && Number(e, "tilesDug") == 30 &&
                Enumerable.Range(TargetX, 10).All(x => Main.tile[x, Y - 4].HasTile && Main.tile[x, Y].HasTile) &&
                Enumerable.Range(Y - 3, 3).All(y => Main.tile[TargetX + 10, y].HasTile),
            "tunnel-wire" => code == "protected_tile" && t.HasTile && t.RedWire,
            "tunnel-hard" => code == "insufficient_pick_power" && t.HasTile && t.TileType == TileID.LihzahrdBrick,
            // Chests are passable. A successful no-op is correct only with an intact chest and no digging.
            "tunnel-box" => (code == "protected_tile" || code == "tunnel_complete" && Number(e, "tilesDug") == 0 &&
                Number(e, "verifiedPassableSlices") == 2) && Stock(0, ItemID.Wood) == 13 && wood == 0 &&
                Chest.FindChest(TargetX, TargetY - 1) == boxes[0] && Enumerable.Range(TargetX, 2).All(x =>
                Enumerable.Range(TargetY - 1, 2).All(y => Main.tile[x, y].HasTile && Main.tile[x, y].TileType == TileID.Containers)),
            "shaft" => code == "shaft_complete" && ShaftLeaves() == 0 && Number(e, "tilesDug") == 9 &&
                Enumerable.Range(TargetX, 3).All(x => Main.tile[x, Y + 3].HasTile),
            "shaft-lava" => code == "lava_hazard" && Main.tile[TargetX + 1, Y].HasTile && Main.tile[TargetX + 1, Y + 1].LiquidAmount == 255,
            "track-slope" => code == "track_verified" && Number(e, "tracksPlaced") == 6 && Tracks() == 6 &&
                Count(p, ItemID.MinecartTrack) == 0 && Main.tile[TargetX + 5, TargetY - 2].TileType == TileID.MinecartTrack,
            "track-lack" => code == "out_of_tracks" && Tracks() == 2 && Count(p, ItemID.MinecartTrack) == 0 && Number(e, "tracksPlaced") == 2,
            _ => false
        };
    }
}
