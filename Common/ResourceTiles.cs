using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.Enums;
using Terraria.ID;

namespace TerrariaPlayerAgent.Common;

// Candidate rules only. Yield and quantity come from native tile-break receipts.
internal static class ResourceTiles
{
    internal static bool Protected(Tile tile) => tile.IsActuated || tile.HasActuator || tile.RedWire ||
        tile.BlueWire || tile.GreenWire || tile.YellowWire || tile.TileColor != PaintID.None ||
        tile.WallColor != PaintID.None || tile.LiquidAmount > 0 ||
        tile.WallType is not (WallID.None or WallID.DirtUnsafe or WallID.GrassUnsafe or
            WallID.CaveUnsafe or WallID.Cave2Unsafe or WallID.Cave3Unsafe or WallID.Cave4Unsafe or
            WallID.Cave5Unsafe or WallID.Cave6Unsafe or WallID.Cave7Unsafe or WallID.Cave8Unsafe or
            WallID.MudUnsafe or WallID.JungleUnsafe or WallID.JungleUnsafe1 or WallID.JungleUnsafe2 or
            WallID.JungleUnsafe3 or WallID.IceUnsafe or WallID.SnowWallUnsafe);

    internal static bool Bulk(int type) => type is TileID.Dirt or TileID.Grass or TileID.Stone or TileID.Mud or
        TileID.Sand or TileID.ClayBlock or TileID.Silt or TileID.Slush or TileID.SnowBlock or TileID.IceBlock or
        TileID.HardenedSand or TileID.Sandstone or TileID.Ash;

    internal static bool OpeningBlock(int type) => type is TileID.Dirt or TileID.Grass or TileID.Stone or
        TileID.Mud or TileID.ClayBlock or TileID.SnowBlock or TileID.IceBlock;

    internal static bool IsWood(int type) => type is ItemID.Wood or ItemID.BorealWood or ItemID.RichMahogany or
        ItemID.PalmWood or ItemID.Ebonwood or ItemID.Shadewood or ItemID.Pearlwood or ItemID.AshWood;

    internal static int TreeWood(int x, int y)
    {
        if (!WorldGen.InWorld(x, y, 2)) return ItemID.None;
        Tile trunk = Main.tile[x, y], above = Main.tile[x, y - 1], ground = Main.tile[x, y + 1];
        if (!trunk.HasTile || trunk.TileType is not (TileID.Trees or TileID.PalmTree or TileID.VanityTreeSakura or TileID.VanityTreeYellowWillow) ||
            !above.HasTile || above.TileType != trunk.TileType || !ground.HasTile || Protected(trunk) ||
            Protected(above) || Protected(ground) || !WorldGen.CanKillTile(x, y)) return ItemID.None;

        WorldGen.GetTreeBottom(x, y, out int bottomX, out int bottomY);
        if (bottomX != x || bottomY != y + 1) return ItemID.None;
        // Cutting the base can cascade up the trunk. Check adjoining trunk/branch frames too.
        for (int row = y; row >= y - 32 && WorldGen.InWorld(x, row, 2); row--)
        {
            Tile stem = Main.tile[x, row];
            if (!stem.HasTile || stem.TileType != trunk.TileType) break;
            for (int column = x - 2; column <= x + 2; column++)
            {
                Tile branch = Main.tile[column, row];
                if (branch.HasTile && branch.TileType == trunk.TileType && Protected(branch)) return ItemID.None;
            }
            if (row == y - 32) return ItemID.None;
        }
        if (trunk.TileType == TileID.PalmTree)
            return ground.TileType is TileID.Sand or TileID.Ebonsand or TileID.Crimsand or TileID.Pearlsand
                ? ItemID.PalmWood : ItemID.None;
        return WorldGen.GetTreeType(ground.TileType) switch
        {
            TreeTypes.Forest => ItemID.Wood,
            TreeTypes.Snow => ItemID.BorealWood,
            TreeTypes.Jungle => ItemID.RichMahogany,
            TreeTypes.Corrupt => ItemID.Ebonwood,
            TreeTypes.Crimson => ItemID.Shadewood,
            TreeTypes.Hallowed => ItemID.Pearlwood,
            TreeTypes.Ash => ItemID.AshWood,
            _ => ItemID.None
        };
    }

    internal static bool NaturalPlant(int type) => type is TileID.Plants or TileID.Plants2 or TileID.MushroomPlants or
        TileID.ImmatureHerbs or TileID.MatureHerbs or TileID.BloomingHerbs or TileID.Cactus;

    internal static bool PlantSoil(int type) => Bulk(type) || type is TileID.JungleGrass or TileID.MushroomGrass or
        TileID.CorruptGrass or TileID.CrimsonGrass or TileID.HallowedGrass or TileID.Cactus or TileID.Ebonsand or
        TileID.Crimsand or TileID.Pearlsand;

    internal static int PlantDrop(Tile tile)
    {
        if (tile.TileType == TileID.BloomingHerbs || tile.TileType == TileID.MatureHerbs)
            return (tile.TileFrameX / 18) switch
            {
                0 => ItemID.Daybloom, 1 => ItemID.Moonglow, 2 => ItemID.Blinkroot,
                3 => ItemID.Deathweed, 4 => ItemID.Waterleaf, 5 => ItemID.Fireblossom, 6 => ItemID.Shiverthorn,
                _ => ItemID.None
            };
        // Grass plant frames for the natural surface mushroom.
        if ((tile.TileType is TileID.Plants or TileID.Plants2) && tile.TileFrameX == 144) return ItemID.Mushroom;
        if (tile.TileType == TileID.MushroomPlants) return ItemID.GlowingMushroom;
        if (tile.TileType == TileID.Cactus) return ItemID.Cactus;
        return ItemID.None;
    }

    internal static bool SafeCactus(int x, int y)
    {
        Tile soil = Main.tile[x, y + 1];
        if (!soil.HasTile || soil.TileType is not (TileID.Sand or TileID.Ebonsand or TileID.Crimsand or TileID.Pearlsand))
            return false;

        var seen = new HashSet<Point>();
        var next = new Stack<Point>();
        next.Push(new(x, y));
        while (next.TryPop(out Point point))
        {
            if (!WorldGen.InWorld(point.X, point.Y, 2) || !seen.Add(point)) continue;
            Tile segment = Main.tile[point.X, point.Y];
            if (!segment.HasTile || segment.TileType != TileID.Cactus) continue;
            if (Math.Abs(point.X - x) > 3 || point.Y < y - 12 || point.Y > y + 1 || Protected(segment)) return false;
            next.Push(new(point.X - 1, point.Y));
            next.Push(new(point.X + 1, point.Y));
            next.Push(new(point.X, point.Y - 1));
            next.Push(new(point.X, point.Y + 1));
        }
        return true;
    }

    internal static bool PlantItem(int type) => type is ItemID.Daybloom or ItemID.Moonglow or ItemID.Blinkroot or
        ItemID.Deathweed or ItemID.Waterleaf or ItemID.Fireblossom or ItemID.Shiverthorn or ItemID.Mushroom or
        ItemID.GlowingMushroom or ItemID.Cactus;
}
