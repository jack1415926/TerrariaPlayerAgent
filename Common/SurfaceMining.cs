using System;
using System.Text.RegularExpressions;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace TerrariaPlayerAgent.Common;

internal sealed record SurfaceMining(Point Center, int TileType, int ItemType, string Name, int Quantity)
{
    private static readonly Regex Request = new(
        @"^(?:请\s*)?(?:帮我\s*)?(?:收集|采集|挖)\s*(?<count>[0-9]{1,3}|一些)\s*(?:个|块|份)?\s*(?<ore>泥土块|泥土|石块|铜矿|锡矿)$");

    internal static SurfaceMining? Parse(string text, Point center)
    {
        var match = Request.Match(text);
        if (!match.Success) return null;
        string name = match.Groups["ore"].Value;
        int quantity = match.Groups["count"].Value == "一些" ? 5 : int.Parse(match.Groups["count"].Value);
        return name switch
        {
            "泥土" or "泥土块" => new(center, TileID.Dirt, ItemID.DirtBlock, "泥土块", quantity),
            "石块" => new(center, TileID.Stone, ItemID.StoneBlock, name, quantity),
            "铜矿" => new(center, TileID.Copper, ItemID.CopperOre, name, quantity),
            _ => new(center, TileID.Tin, ItemID.TinOre, name, quantity)
        };
    }

    internal bool Allows(int x, int y)
    {
        if (!WorldGen.InWorld(x, y, 2) || Math.Abs(x - Center.X) > 12 ||
            y < Center.Y - 4 || y > Center.Y + 5 || y > Main.worldSurface + 30) return false;
        Tile tile = Main.tile[x, y];
        if (!tile.HasTile || tile.IsActuated || tile.TileType != TileType ||
            tile.WallType != WallID.None || tile.TileColor != PaintID.None ||
            tile.LiquidAmount != 0 || tile.RedWire || tile.BlueWire || tile.GreenWire || tile.YellowWire || tile.HasActuator)
            return false;
        // Require an exposed face and avoid removing the direct support of any tile.
        return !Main.tile[x, y - 1].HasTile &&
            (!Main.tile[x - 1, y].HasTile || !Main.tile[x + 1, y].HasTile) &&
            WorldGen.CanKillTile(x, y);
    }
}
