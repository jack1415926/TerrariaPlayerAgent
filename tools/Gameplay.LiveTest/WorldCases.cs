using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace TerrariaPlayerAgent.Common;

public sealed partial class MultiplayerTasks
{
    internal object? LiveReceipt => lastWorldWork;
    internal bool LiveGrant(Chest chest) => shared.Any(g => g.Target.Storage == chest && g.Type == ItemID.Wood && g.Remaining == 10);
}

public sealed partial class LiveTest
{
    private readonly List<int> boxes = [];
    private object? priorReceipt;
    private bool answered;
    private int priorArrows, priorBows;
    private static int Dropped(int type) => Main.item.Where(i => i.active && i.type == type).Sum(i => i.stack);
    private int TargetX => X + 3;
    private int TargetY => Y - 1;
    private string Command => Case.command.Replace("{x}", TargetX.ToString()).Replace("{y}", TargetY.ToString())
        .Replace("{end}", (TargetX + 3).ToString());

    private void Box(int offset, string name, int wood)
    {
        int slot = WorldGen.PlaceChest(X + offset, TargetY);
        if (slot < 0) throw new InvalidOperationException("Could not place " + name);
        boxes.Add(slot);
        var b = Main.chest[slot];
        b.name = name;
        if (wood > 0) b.item[0] = new Item(ItemID.Wood, wood);
    }

    private void PrepareWorld(Player p)
    {
        priorReceipt = Tasks.LiveReceipt;
        answered = false;
        priorArrows = Dropped(ItemID.WoodenArrow);
        priorBows = Dropped(ItemID.WoodenBow);
        if (Case.setup is "bench" or "multi" or "house")
        {
            if (!WorldGen.PlaceObject(X - 2, TargetY, TileID.WorkBenches, mute: true))
                throw new InvalidOperationException("No workbench");
        }
        switch (Case.setup)
        {
            case "box": Box(3, "补给箱", 20); break;
            case "expand":
                Box(3, "混合箱", 0);
                for (int i = 0; i < 8; i++)
                {
                    Main.chest[boxes[0]].item[i] = new Item(ItemID.WoodenSword);
                    Main.chest[boxes[0]].item[i + 8] = new Item(ItemID.CopperPickaxe);
                }
                p.inventory[0] = new Item(ItemID.Chest);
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
        if (Case.suite is not ("model" or "control" or "fault" or "harvest" or "storage" or "crafting" or "construction" or "wiring" or "liquid")) return null;
        var tile = Main.tile[TargetX, TargetY];
        return new
        {
            targetX = TargetX,
            targetY = TargetY,
            tile.HasTile,
            tile.TileType,
            tile.LiquidAmount,
            tile.LiquidType,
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
        if (Case.suite is not ("model" or "storage" or "crafting" or "construction" or "wiring" or "liquid")) return false;
        if (Case.setup == "bench" && Id.StartsWith("source") && !answered && Tasks.LiveIntent == "clarification")
        {
            answered = true;
            Send("message", Id == "source" ? "随便" : "都可以");
            return true;
        }
        if (Case.setup == "expand")
            foreach (var b in WorldChest.Nearby(p))
                if (!boxes.Contains(b.Index) && b.Tile.Y == TargetY - 1) boxes.Add(b.Index);
        if (age < 15 || Tasks.CurrentGoalId != null) return false;
        Tile tile = Main.tile[TargetX, TargetY];
        int wood = Count(p, ItemID.Wood);
        bool success = Case.setup switch
        {
            "box" when Id == "model-take" => confirmed && outcome == "propose" && skill == "take_chest" && wood == 8 && Stock(0, ItemID.Wood) == 12,
            "box" when Id.StartsWith("grant") => Tasks.LiveGrant(Main.chest[boxes[0]]) && Stock(0, ItemID.Wood) == 20 && wood == 0,
            "box" => wood == 8 && Stock(0, ItemID.Wood) == 12 && (Case.entry == "goal" || confirmed),
            "expand" => boxes.Count == 2 && Count(p, ItemID.Chest) == 0 && Enumerable.Range(0, 2).Sum(i => Stock(i, ItemID.WoodenSword)) == 8 &&
                Enumerable.Range(0, 2).Sum(i => Stock(i, ItemID.CopperPickaxe)) == 8 && boxes.All(i => Main.chest[i].item.Count(t => !t.IsAir) == 8),
            "sort" => (Stock(0, ItemID.Wood), Stock(1, ItemID.Wood)) is (0, 20) or (20, 0) && wood == 0,
            "bench" when Id == "sword" => Count(p, ItemID.WoodenSword) == 1 && wood == 93,
            "bench" when Id == "handoff-msg" => Dropped(ItemID.WoodenBow) - priorBows == 1 &&
                Dropped(ItemID.WoodenArrow) - priorArrows == 50 && wood < 100 && replies.Contains("丢出待拾取"),
            "bench" => new[] { ItemID.WoodHelmet, ItemID.WoodBreastplate, ItemID.WoodGreaves }.Select((type, i) =>
                p.armor[i].type == type || Id.StartsWith("source") && Count(p, type) == 1).All(v => v) && wood < 100,
            "multi" => Stock(2, ItemID.WoodenSword) == 1 && Stock(2, ItemID.WoodenBow) == 1 && wood == 0 &&
                Stock(0, ItemID.Wood) + Stock(1, ItemID.Wood) == 2,
            "block" => tile.HasTile && tile.TileType == TileID.WoodBlock && wood == 4,
            "house" => Stock(0, ItemID.Wood) < 300 && Site.Any(t => t.WallType != WallID.None) && replies.Contains("原生住房检查通过"),
            "bridge" => Site.Count(t => t.HasTile && t.TileType == TileID.Platforms) == 9 && Count(p, ItemID.WoodPlatform) == 0,
            "wire" => Enumerable.Range(TargetX, 4).All(x => Main.tile[x, TargetY].RedWire) && Count(p, ItemID.Wire) == 6,
            "water" => tile.LiquidAmount == 0 && Count(p, ItemID.WaterBucket) == 1 && Count(p, ItemID.EmptyBucket) == 0,
            "shimmer" => accepted == false && tile.LiquidAmount == 255 && Count(p, ItemID.EmptyBucket) == 1 && replies.Contains("终极吸收绵"),
            _ => false
        };
        if (success) { Pass(); return true; }
        if (age > 60 && accepted == false) { Finish("FAIL", "Goal rejected"); return true; }
        if (age > 90 && Tasks.LiveIntent == "none" && (accepted == true || confirmed))
        { Finish("FAIL", "Terminal state without expected transaction"); return true; }
        return false;
    }
}
