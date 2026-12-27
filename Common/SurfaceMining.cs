using System;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.Localization;
using Terraria.ModLoader;

namespace TerrariaPlayerAgent.Common;

// An order's anchored area, resource and explicit allowance for removing cover.
internal sealed record SurfaceMining(Point Center, int TileType, int ItemType, string Name, int Quantity, bool Downward = false,
    int DepthTarget = 0, int Direction = 0, int OpeningLimit = 0, Rectangle? Region = null)
{
    // Only a live survey can issue this single-cell restriction. It never survives cancellation.
    internal Point? Observed { get; init; }
    internal bool OpeningOnly { get; init; }
    internal const int RadiusX = 24, RadiusY = 24, MaxOpening = 4;
    private static readonly Regex Request = new(
        $@"^(?:请(?:你)?\s*)?(?:帮我\s*)?(?:从这里\s*)?(?:(?<direction>向下|往下|朝下|向左|往左|左边|向右|往右|右边)\s*)?(?:收集|采集|砍伐|砍|挖掘|挖)\s*(?:(?<count>一些|{WoodCollectionPolicy.QuantityPattern})\s*(?<unit>个|块|份|层)?\s*)?(?<ore>[^，,；;。！？!?]*?)(?:[，,]\s*区域\s+(?<left>[0-9]{{1,5}})\s+(?<top>[0-9]{{1,5}})\s+(?<right>[0-9]{{1,5}})\s+(?<bottom>[0-9]{{1,5}}))?(?:[，,]\s*允许开路\s*(?<opening>{WoodCollectionPolicy.QuantityPattern})\s*块)?$");

    internal bool Tree => ResourceTiles.IsWood(ItemType);

    internal static SurfaceMining? Parse(string text, Point center)
    {
        var match = Request.Match(text);
        if (!match.Success) return null;
        string name = match.Groups["ore"].Value.Trim();
        string direction = match.Groups["direction"].Value;
        bool down = direction.EndsWith('下');
        int side = direction.Contains('左') ? -1 : direction.Contains('右') ? 1 : 0;
        if (name.Length == 0 && !down) return null;
        string count = match.Groups["count"].Value;
        int quantity = count switch
        {
            "" => down ? 3 : 1,
            "一些" => 5,
            _ => WoodCollectionPolicy.ParseQuantity(count)
        };
        int depth = down && (count.Length == 0 && name.Length == 0 || match.Groups["unit"].Value == "层") ? quantity : 0;
        Rectangle? region = null;
        if (match.Groups["left"].Success)
        {
            int left = int.Parse(match.Groups["left"].Value), top = int.Parse(match.Groups["top"].Value);
            int right = int.Parse(match.Groups["right"].Value), bottom = int.Parse(match.Groups["bottom"].Value);
            region = right >= left && bottom >= top ? new Rectangle(left, top, right - left + 1, bottom - top + 1) : Rectangle.Empty;
        }
        int opening = match.Groups["opening"].Success ? WoodCollectionPolicy.ParseQuantity(match.Groups["opening"].Value) : 0;
        if (match.Groups["opening"].Success && (opening == 0 || down || name is "" or "附近资源" or "附近的资源" or "资源"))
            opening = -1;
        if (name is "" or "附近资源" or "附近的资源" or "资源")
        {
            var nearby = Nearby(center, quantity, down, depth, side, region);
            return nearby is null ? new(center, -1, ItemID.None, "附近资源", quantity, down, depth, side, opening, region) :
                nearby with { OpeningLimit = opening };
        }
        int type = name switch
        {
            "木材" or "普通木材" or "木头" => ItemID.Wood,
            "针叶木" or "雪地木材" => ItemID.BorealWood,
            "红木" or "丛林木材" => ItemID.RichMahogany,
            "棕榈木" or "棕榈木材" => ItemID.PalmWood,
            "泥土" or "泥土块" or "土块" => ItemID.DirtBlock,
            "石块" => ItemID.StoneBlock,
            "沙块" or "沙子" => ItemID.SandBlock,
            "铜矿" => ItemID.CopperOre,
            "锡矿" => ItemID.TinOre,
            _ => CraftingRequest.ResolveItem(name) is [int resolved] ? resolved : ItemID.None
        };
        int tile = type switch
        {
            ItemID.DirtBlock => TileID.Dirt,
            ItemID.StoneBlock => TileID.Stone,
            ItemID.SandBlock => TileID.Sand,
            ItemID.CopperOre => TileID.Copper,
            ItemID.TinOre => TileID.Tin,
            ItemID.IronOre => TileID.Iron,
            > ItemID.None => new Item(type).createTile,
            _ => -1
        };
        if (opening > 0 && (ResourceTiles.IsWood(type) || ResourceTiles.PlantItem(type))) opening = -1;
        return new(center, tile, type, type == ItemID.DirtBlock ? "泥土块" : name, quantity, down, depth, side, opening, region);
    }

    private static SurfaceMining? Nearby(Point center, int quantity, bool down, int depth, int side, Rectangle? region)
    {
        var byTile = ContentSamples.ItemsByType.Values.Where(item => item.type > ItemID.None && item.createTile >= TileID.Dirt)
            .ToLookup(item => item.createTile);
        SurfaceMining? best = null;
        int bestDistance = int.MaxValue;
        for (int x = center.X - (down ? 1 : 12); x <= center.X + (down ? 1 : 12); x++)
        for (int y = center.Y - (down ? 0 : 6); y <= center.Y + 6; y++)
        {
            if (!WorldGen.InWorld(x, y, 2)) continue;
            Tile tile = Main.tile[x, y];
            int distance = Math.Abs(x - center.X) + 2 * Math.Abs(y - center.Y);
            if (!tile.HasTile || distance >= bestDistance || ResourceTiles.Protected(tile)) continue;
            int resource = IsSoil(tile.TileType) ? ItemID.DirtBlock : ResourceTiles.PlantDrop(tile);
            if (resource == ItemID.None && !down) resource = ResourceTiles.TreeWood(x, y);
            if (resource == ItemID.None && TileLoader.GetTile(tile.TileType) is { } mod)
                resource = mod.GetItemDrops(x, y).FirstOrDefault(item => !item.IsAir)?.type ?? 0;
            else if (resource == ItemID.None && (ResourceTiles.Bulk(tile.TileType) || TileID.Sets.Ore[tile.TileType]))
                resource = RegisteredDrop(tile.TileType, byTile[tile.TileType].FirstOrDefault()?.type ?? ItemID.None);
            if (resource == ItemID.None) continue;
            int type = resource == ItemID.DirtBlock ? TileID.Dirt : tile.TileType;
            var selection = new SurfaceMining(center, type, resource, Lang.GetItemNameValue(resource), quantity, down, depth, side, Region: region);
            if (!selection.Allows(x, y)) continue;
            best = selection;
            bestDistance = distance;
        }
        return best;
    }

    internal bool ValidRegion => Region is not Rectangle region || !region.IsEmpty &&
        WorldGen.InWorld(region.Left, region.Top, 2) && WorldGen.InWorld(region.Right - 1, region.Bottom - 1, 2) &&
        region.Left >= Center.X - RadiusX && region.Right - 1 <= Center.X + RadiusX &&
        region.Top >= Center.Y - RadiusY && region.Bottom - 1 <= Center.Y + RadiusY;

    internal bool InScope(int x, int y) => (Observed == null || Observed == new Point(x, y)) && Math.Abs(x - Center.X) <= (Downward ? 1 : RadiusX) &&
        y >= Center.Y - (Downward ? 0 : RadiusY) && y <= Center.Y + RadiusY &&
        (Direction == 0 || (x - Center.X) * Direction > 0) &&
        (Region == null || Region.Value.Contains(x, y)) &&
        (DepthTarget == 0 || y < Center.Y + DepthTarget);

    internal bool Allows(int x, int y) => Eligible(x, y) && (Tree || HasExposedFace(x, y));

    internal bool Eligible(int x, int y)
    {
        if (!WorldGen.InWorld(x, y, 2) || !InScope(x, y)) return false;
        Tile tile = Main.tile[x, y];
        if (!tile.HasTile || ResourceTiles.Protected(tile)) return false;
        if (Observed != null && (tile.TileType != TileType || NativeMining.SupportsAnyPlayer(x, y))) return false;
        if (OpeningOnly)
        {
            Tile above = Main.tile[x, y - 1];
            if (tile.TileType != TileID.Dirt || tile.WallType == WallID.None || tile.IsHalfBlock || tile.Slope != SlopeType.Solid ||
                above.HasTile && (TileID.Sets.Falling[above.TileType] || ResourceTiles.NaturalPlant(above.TileType))) return false;
        }
        if (Tree) return ResourceTiles.TreeWood(x, y) == ItemType;
        if (ResourceTiles.PlantItem(ItemType))
        {
            Tile soil = Main.tile[x, y + 1];
            return ResourceTiles.PlantDrop(tile) == ItemType && soil.HasTile && ResourceTiles.PlantSoil(soil.TileType) &&
                (ItemType != ItemID.Cactus || ResourceTiles.SafeCactus(x, y)) && ClearNeighbors(x, y) && WorldGen.CanKillTile(x, y);
        }
        return Main.tileSolid[tile.TileType] && !Main.tileFrameImportant[tile.TileType] && !Main.tileSolidTop[tile.TileType] &&
            !Main.tileAxe[tile.TileType] && !Main.tileHammer[tile.TileType] && MatchesDrop(x, y, tile) &&
            ClearNeighbors(x, y) && WorldGen.CanKillTile(x, y);
    }

    private bool MatchesDrop(int x, int y, Tile tile) => ItemType == ItemID.DirtBlock ? IsSoil(tile.TileType) :
        TileLoader.GetTile(tile.TileType) is { } mod ? mod.GetItemDrops(x, y).Any(item => item.type == ItemType) :
        (ResourceTiles.Bulk(tile.TileType) || TileID.Sets.Ore[tile.TileType]) &&
        RegisteredDrop(tile.TileType, tile.TileType == TileType ? ItemType : ItemID.None) == ItemType;

    private static int RegisteredDrop(int tile, int fallback)
    {
        int item = TileLoader.GetItemDropFromTypeAndStyle(tile, -1);
        return item > ItemID.None ? item : fallback;
    }

    internal bool AllowsCover(Point cover, Point goal)
    {
        if (OpeningLimit <= 0 || Tree || ResourceTiles.PlantItem(ItemType) || !Eligible(goal.X, goal.Y) ||
            Math.Abs(cover.X - goal.X) + Math.Abs(cover.Y - goal.Y) != 1 ||
            !WorldGen.InWorld(cover.X, cover.Y, 2) || !InScope(cover.X, cover.Y)) return false;
        Tile tile = Main.tile[cover.X, cover.Y], above = Main.tile[cover.X, cover.Y - 1];
        if (above.HasTile && (TileID.Sets.Falling[above.TileType] || ResourceTiles.NaturalPlant(above.TileType))) return false;
        // A bare surface dirt cap can expose an ore below it without touching the surrounding sand.
        bool bareOreCap = tile.TileType == TileID.Dirt && cover.Y + 1 == goal.Y && !above.HasTile &&
            TileID.Sets.Ore[Main.tile[goal.X, goal.Y].TileType];
        return tile.HasTile && ResourceTiles.OpeningBlock(tile.TileType) && !ResourceTiles.Protected(tile) &&
            (tile.WallType != WallID.None || bareOreCap) && !tile.IsHalfBlock && tile.Slope == SlopeType.Solid &&
            HasExposedFace(cover.X, cover.Y) && ClearNeighbors(cover.X, cover.Y) && WorldGen.CanKillTile(cover.X, cover.Y);
    }

    private static bool ClearNeighbors(int x, int y)
    {
        for (int row = y - 1; row <= y + 1; row++)
        for (int column = x - 1; column <= x + 1; column++)
        {
            if (column == x && row == y) continue;
            Tile neighbor = Main.tile[column, row];
            if (ResourceTiles.Protected(neighbor) || neighbor.HasTile && Main.tileFrameImportant[neighbor.TileType] &&
                !ResourceTiles.NaturalPlant(neighbor.TileType)) return false;
            if (neighbor.HasTile && Main.tileSolid[neighbor.TileType] && !ResourceTiles.Bulk(neighbor.TileType) &&
                !TileID.Sets.Ore[neighbor.TileType] && !ResourceTiles.PlantSoil(neighbor.TileType) &&
                TileLoader.GetTile(neighbor.TileType) == null) return false;
        }
        return true;
    }

    internal string ExplainNoTarget(Point feet)
    {
        if (Observed != null) return "观察格已变化、不可达或未确认入包";
        bool outside = false, covered = false, protectedTile = false, remaining = false;
        for (int x = feet.X - RadiusX; x <= feet.X + RadiusX; x++)
        for (int y = feet.Y - RadiusY; y <= feet.Y + RadiusY; y++)
        {
            if (!WorldGen.InWorld(x, y, 2)) continue;
            Tile tile = Main.tile[x, y];
            if (!tile.HasTile) continue;
            bool matches = Tree ? ResourceTiles.TreeWood(x, y) == ItemType :
                ResourceTiles.PlantItem(ItemType) ? ResourceTiles.PlantDrop(tile) == ItemType : MatchesDrop(x, y, tile);
            if (!matches && tile.TileType != TileType) continue;
            if (!InScope(x, y)) outside = true;
            else if (!Eligible(x, y)) protectedTile = true;
            else if (!Allows(x, y)) covered = true;
            else remaining = true;
        }
        string detail = remaining ? "剩余目标离当前站位太远、不可达或已经尝试过" : protectedTile ? "剩余方块受保护" :
            covered ? "剩余方块没有露出可操作的表面" : outside ? "剩余资源超出本次区域或方向范围" : "附近没有这种资源";
        return $"未找到更多可采的{Name}，{detail}";
    }

    internal static bool HasExposedFace(int x, int y) =>
        OpenFace(Main.tile[x, y - 1]) || OpenFace(Main.tile[x - 1, y]) ||
        OpenFace(Main.tile[x + 1, y]) || OpenFace(Main.tile[x, y + 1]);

    internal static bool OpenFace(Tile tile) => !tile.HasTile || tile.IsActuated || !Main.tileSolid[tile.TileType] ||
        Main.tileSolidTop[tile.TileType];

    internal static bool IsSoil(int type) => type is TileID.Dirt or TileID.Grass;
}
