using System;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.Xna.Framework;
using Terraria;

namespace TerrariaPlayerAgent.Common;

internal static class ConstructionArea
{
    private const int MaxWidth = 24, MaxHeight = 12;

    internal static bool TryFromCorners(Point first, Point second, out Rectangle area)
    {
        area = default;
        if (!WorldGen.InWorld(first.X, first.Y, 4) || !WorldGen.InWorld(second.X, second.Y, 4)) return false;
        area = new Rectangle(Math.Min(first.X, second.X), Math.Min(first.Y, second.Y),
            Math.Abs(first.X - second.X) + 1, Math.Abs(first.Y - second.Y) + 1);
        return area.Width <= MaxWidth && area.Height <= MaxHeight;
    }

    internal static string NormalizeBatchTask(string task) => task switch
    {
        "搭平台" or "搭平台桥" or "搭木平台桥" or "铺设平台桥" => "搭桥",
        _ => task
    };

    internal static bool TryReadSelectionAction(string text, out string action)
    {
        if (Regex.IsMatch(text, @"^(?:请)?(?:帮我)?在(?:(?:我)?(?:刚才)?(?:选|选中|框选|框好)的(?:地方|区域)|选区)(?:里|内)?(?:盖|建|建造)(?:[一1]?(?:个|间|座))?(?:基础)?木屋$"))
        {
            action = "建木屋";
            return true;
        }
        const string prefix = "在选区";
        action = "";
        if (!text.StartsWith(prefix, StringComparison.Ordinal)) return false;
        string suffix = text[prefix.Length..].TrimStart();
        if (suffix.StartsWith('里') || suffix.StartsWith('内'))
        {
            action = suffix[1..].TrimStart();
            return true;
        }
        string firstClause = suffix.Split(['，', ','], 2)[0];
        if (NormalizeBatchTask(MultiplayerLocalGoals.Normalize(firstClause)) != "搭桥") return false;
        action = suffix;
        return true;
    }

    internal static string SelectionCommand(Rectangle area, string action)
    {
        const string place = "放置";
        bool single = action.StartsWith(place, StringComparison.Ordinal) && !action.StartsWith("放置绳索", StringComparison.Ordinal);
        string task = single ? action[place.Length..].TrimStart() : action;
        return $"{(single ? "施工选区" : "批量施工")} {area.X} {area.Y} {area.Width} {area.Height} {task}";
    }

    internal static bool TryParse(string text, out Rectangle area, out string item)
    {
        area = default;
        item = "";
        string[] args = text.Split(' ', 6, StringSplitOptions.RemoveEmptyEntries);
        bool batch = args.Length > 0 && args[0] == "批量施工";
        if (args.Length != 6 || !batch && args[0] != "施工选区" ||
            !int.TryParse(args[1], out int x) || !int.TryParse(args[2], out int y) ||
            !int.TryParse(args[3], out int width) || !int.TryParse(args[4], out int height) ||
            width < 1 || width > (batch ? 80 : MaxWidth) || height < 1 || height > (batch ? 16 : MaxHeight) || width * height > 320 || !WorldGen.InWorld(x, y, 4) ||
            !WorldGen.InWorld(x + width - 1, y + height - 1, 4)) return false;
        area = new Rectangle(x, y, width, height);
        item = args[5].Trim();
        return item.Length != 0;
    }

    internal static ConstructionRequest? FindPlacement(Player actor, Item item, Rectangle area)
    {
        Point origin = actor.Center.ToTileCoordinates();
        if (actor.noBuilding || !WorldConstruction.Furniture(item.createTile)) return null;
        var locations = WorldConstruction.Cells(area)
            .Where(p => Math.Abs(origin.X - p.X) <= 24 && Math.Abs(origin.Y - p.Y) <= 12)
            .OrderBy(p => Vector2.DistanceSquared(p.ToWorldCoordinates(), actor.Center));

        foreach (Point tile in locations)
        {
            if (!WorldConstruction.CanPlanFurniture(actor, tile, item, area)) continue;
            return new ConstructionRequest(ConstructionAction.PlaceTile, tile, item.type) { AllowedArea = area };
        }
        return null;
    }
}
