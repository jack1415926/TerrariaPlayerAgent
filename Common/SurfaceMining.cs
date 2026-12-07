using System;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.Localization;
using Terraria.ModLoader;

namespace TerrariaPlayerAgent.Common;

internal sealed record SurfaceMining(Point Center, int TileType, int ItemType, string Name, int Quantity, bool Downward = false,
    int DepthTarget = 0)
{
    private static readonly Regex Request = new(
        $@"^(?:请(?:你)?\s*)?(?:帮我\s*)?(?:从这里\s*)?(?:(?<down>向下|往下|朝下)\s*)?(?:收集|采集|挖掘|挖)\s*(?:(?<count>一些|{WoodCollectionPolicy.QuantityPattern})\s*(?<unit>个|块|份|层)?\s*)?(?<ore>[^，,；;。！？!?]*)$");

    internal static SurfaceMining? Parse(string text, Point center)
    {
        var match = Request.Match(text);
        if (!match.Success) return null;
        string name = match.Groups["ore"].Value.Trim();
        bool down = match.Groups["down"].Success;
        if (name.Length == 0 && !down) return null;
        string count = match.Groups["count"].Value;
        int quantity = count switch
        {
            "" => down ? 3 : 1,
            "一些" => 5,
            _ => WoodCollectionPolicy.ParseQuantity(count)
        };
        int depth = down && (count.Length == 0 && name.Length == 0 || match.Groups["unit"].Value == "层") ? quantity : 0;
        if (name is "" or "附近资源" or "附近的资源" or "资源")
            return Nearby(center, quantity, down, depth) ?? new(center, -1, ItemID.None, "附近资源", quantity, down, depth);
        int type = name switch
        {
            "泥土" or "泥土块" or "土块" => ItemID.DirtBlock,
            "石块" => ItemID.StoneBlock,
            "铜矿" => ItemID.CopperOre,
            "锡矿" => ItemID.TinOre,
            _ => ResolveItem(name)
        };
        if (type <= ItemID.None) return new(center, -1, ItemID.None, name, quantity, down);
        int tile = type switch
        {
            ItemID.DirtBlock => TileID.Dirt,
            ItemID.StoneBlock => TileID.Stone,
            ItemID.CopperOre => TileID.Copper,
            ItemID.TinOre => TileID.Tin,
            _ => ContentSamples.ItemsByType[type].createTile
        };
        return new(center, tile, type, type == ItemID.DirtBlock ? "泥土块" : name, quantity, down, depth);
    }

    private static int ResolveItem(string name)
    {
        if (!name.StartsWith('#'))
            return ContentSamples.ItemsByType.Values.FirstOrDefault(item => item.type > ItemID.None &&
                (string.Equals(Lang.GetItemNameValue(item.type), name, StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(ItemID.Search.GetName(item.type), name, StringComparison.OrdinalIgnoreCase)))?.type ?? 0;
        return int.TryParse(name.AsSpan(1), out int id) && ContentSamples.ItemsByType.ContainsKey(id) ? id : 0;
    }

    private static SurfaceMining? Nearby(Point center, int quantity, bool down, int depth)
    {
        var byTile = ContentSamples.ItemsByType.Values.Where(item => item.type > ItemID.None && item.createTile >= TileID.Dirt)
            .ToLookup(item => item.createTile);
        SurfaceMining? best = null;
        int bestDistance = int.MaxValue;
        for (int x = center.X - (down ? 1 : 12); x <= center.X + (down ? 1 : 12); x++)
        for (int y = center.Y - (down ? 0 : 4); y <= center.Y + 5; y++)
        {
            if (!WorldGen.InWorld(x, y, 2)) continue;
            Tile tile = Main.tile[x, y];
            int distance = Math.Abs(x - center.X) + 2 * Math.Abs(y - center.Y);
            if (!tile.HasTile || distance >= bestDistance || !Main.tileSolid[tile.TileType] || Main.tileFrameImportant[tile.TileType]) continue;
            int resource = IsSoil(tile.TileType) ? ItemID.DirtBlock : TileLoader.GetTile(tile.TileType) is { } modTile
                ? modTile.GetItemDrops(x, y).FirstOrDefault(item => !item.IsAir)?.type ?? 0
                : byTile[tile.TileType].FirstOrDefault()?.type ?? 0;
            if (resource == 0) continue;
            int type = resource == ItemID.DirtBlock ? TileID.Dirt : tile.TileType;
            var selection = new SurfaceMining(center, type, resource, Lang.GetItemNameValue(resource), quantity, down, depth);
            if (!selection.Allows(x, y)) continue;
            best = selection;
            bestDistance = distance;
        }
        return best;
    }

    internal bool Allows(int x, int y)
    {
        if (!WorldGen.InWorld(x, y, 2) || !InScope(x, y)) return false;
        Tile tile = Main.tile[x, y];
        return SafeTerrain(tile) && MatchesDrop(x, y, tile) && HasExposedFace(x, y) && WorldGen.CanKillTile(x, y);
    }

    private bool InScope(int x, int y) => Math.Abs(x - Center.X) <= (Downward ? 1 : ItemType == ItemID.DirtBlock ? 24 : 16) &&
        y >= Center.Y - (Downward ? 0 : 4) && y <= Center.Y + 12 && y <= Main.worldSurface + 30 &&
        (DepthTarget == 0 || y < Center.Y + DepthTarget);

    private static bool SafeTerrain(Tile tile) => tile.HasTile && !tile.IsActuated && Main.tileSolid[tile.TileType] &&
        !Main.tileFrameImportant[tile.TileType] && tile.WallType == WallID.None && tile.TileColor == PaintID.None &&
        tile.LiquidAmount == 0 && !(tile.RedWire || tile.BlueWire || tile.GreenWire || tile.YellowWire || tile.HasActuator);

    private bool MatchesDrop(int x, int y, Tile tile) => ItemType == ItemID.DirtBlock ? IsSoil(tile.TileType) :
        TileLoader.GetTile(tile.TileType) is { } modTile ? modTile.GetItemDrops(x, y).Any(item => item.type == ItemType) :
        tile.TileType == TileType;

    internal string ExplainNoTarget(Point feet)
    {
        bool outside = false, covered = false, protectedTile = false, remaining = false;
        for (int x = feet.X - 24; x <= feet.X + 24; x++)
        for (int y = feet.Y - 5; y <= feet.Y + 14; y++)
        {
            if (!WorldGen.InWorld(x, y, 2)) continue;
            Tile tile = Main.tile[x, y];
            if (!tile.HasTile) continue;
            bool safe = SafeTerrain(tile);
            if (safe ? !MatchesDrop(x, y, tile) : tile.TileType != TileType &&
                !(ItemType == ItemID.DirtBlock && IsSoil(tile.TileType))) continue;
            if (!InScope(x, y)) outside = true;
            else if (!safe) protectedTile = true;
            else if (!HasExposedFace(x, y)) covered = true;
            else if (!WorldGen.CanKillTile(x, y)) protectedTile = true;
            else remaining = true;
        }
        string detail = remaining ? "剩余目标离当前站位太远、不可达或已经尝试过" : protectedTile ? "剩余方块受保护" :
            covered ? "剩余方块没有露出可操作的表面" : outside ? "剩余资源超出本次浅层或方向范围" : "附近没有这种资源";
        return $"未找到更多可挖的{Name}，{detail}";
    }

    internal static bool HasExposedFace(int x, int y)
    {
        Tile above = Main.tile[x, y - 1];
        return !above.HasTile || IsSoil(above.TileType) && above.WallType == WallID.None &&
            (!Main.tile[x - 1, y].HasTile || !Main.tile[x + 1, y].HasTile);
    }

    internal static bool IsSoil(int type) => type is TileID.Dirt or TileID.Grass;
}
