using System;
using System.Text.RegularExpressions;
using Microsoft.Xna.Framework;
using Terraria.ModLoader;

namespace TerrariaPlayerAgent.Common;

internal enum ConstructionAction { PlaceTile, PlaceWall, RemoveTile, RemoveWall, OpenDoor, CloseDoor, Pound, Switch, Sit, Sleep, Trapdoor }

internal sealed record ConstructionRequest(ConstructionAction Action, Point Target, int ItemType = 0, string TargetKind = "")
{
    internal int? ExpectedType { get; init; }
    internal WorldChest? BoundChest { get; init; }
    internal Rectangle? AllowedArea { get; init; }
    private const string Coordinates = @"(?:坐标\s*)?[（(]?\s*(?<x>[0-9]+)(?:\s*[,，]\s*|\s+)(?<y>[0-9]+)\s*[)）]?";
    private static readonly Regex Place = new(
        $@"^(?:请\s*)?(?:帮我\s*)?在\s*{Coordinates}\s*(?<work>放置背景墙|铺背景墙|放置|摆放)\s*(?<item>[^。！？!?；;，,]+)$");
    private static readonly Regex Use = new(
        $@"^(?:请\s*)?(?:帮我\s*)?(?<work>拆除|移除|敲掉|打开|关闭)\s*{Coordinates}\s*(?:的)?\s*(?<kind>背景墙|墙|前景方块|方块|家具|宝箱|门)$");
    internal const string Usage = "[TPA] 请先用施工魔杖标记目标，再说「在标记处放置木材」「拆除标记处的方块」或「打开标记处的门」。";

    internal static bool TryParse(string text, out ConstructionRequest? request, out string message)
    {
        request = null;
        message = Usage;
        if (text == "build" || text.StartsWith("build ", StringComparison.Ordinal))
        {
            string[] args = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (args.Length is < 4 or > 5 || !int.TryParse(args[2], out int x) || !int.TryParse(args[3], out int y))
                return true;
            ConstructionAction? action = args[1] switch
            {
                "place" => ConstructionAction.PlaceTile, "wall" => ConstructionAction.PlaceWall,
                "hammer" => ConstructionAction.Pound,
                "switch" => ConstructionAction.Switch, "sit" => ConstructionAction.Sit,
                "sleep" => ConstructionAction.Sleep, "trapdoor" => ConstructionAction.Trapdoor,
                "remove" => ConstructionAction.RemoveTile, "remove-wall" => ConstructionAction.RemoveWall,
                "open" => ConstructionAction.OpenDoor, "close" => ConstructionAction.CloseDoor,
                _ => null
            };
            int item = 0;
            if (action.HasValue && (args.Length == 5
                ? action is ConstructionAction.PlaceTile or ConstructionAction.PlaceWall &&
                    int.TryParse(args[4], out item) && item > 0 && item < ItemLoader.ItemCount
                : action is not (ConstructionAction.PlaceTile or ConstructionAction.PlaceWall)))
                request = new(action.Value, new Point(x, y), item);
            return true;
        }

        string normalized = MultiplayerLocalGoals.Normalize(text);
        Match match = Place.Match(normalized);
        bool place = match.Success;
        if (!place) match = Use.Match(normalized);
        if (!match.Success) return false;
        if (text.Contains('?') || text.Contains('？') || !int.TryParse(match.Groups["x"].Value, out int tileX) ||
            !int.TryParse(match.Groups["y"].Value, out int tileY)) return true;

        Point target = new(tileX, tileY);
        string work = match.Groups["work"].Value;
        if (place)
        {
            string name = match.Groups["item"].Value.Trim().Trim('「', '」', '“', '”', '"').Trim();
            int[] items = CraftingRequest.ResolveItem(name);
            if (items.Length == 1)
                request = new(work == "摆放" || work == "放置" ? ConstructionAction.PlaceTile : ConstructionAction.PlaceWall,
                    target, items[0]);
            else message = $"[TPA] 无法唯一识别「{name}」，请使用完整物品名。";
            return true;
        }

        string kind = match.Groups["kind"].Value;
        if (work is "打开" or "关闭")
        {
            if (kind == "门") request = new(work == "打开" ? ConstructionAction.OpenDoor : ConstructionAction.CloseDoor, target);
        }
        else request = new(kind is "墙" or "背景墙" ? ConstructionAction.RemoveWall : ConstructionAction.RemoveTile, target,
            TargetKind: kind);
        return true;
    }
}
