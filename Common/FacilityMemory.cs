using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.ModLoader.IO;
using Terraria.ObjectData;

namespace TerrariaPlayerAgent.Common;

public sealed class FacilityMemory : ModSystem
{
    internal sealed record Slot(int Index, int Type, int Count, int Prefix, bool Protected);
    internal sealed record Entry(Point Tile, int Type, int Style, string Name, long Found, long Seen,
        long InventorySeen = 0, Slot[]? Stock = null);
    private const int Capacity = 256;
    private readonly Dictionary<Point, Entry> entries = new();
    private readonly Dictionary<Point, Chest> liveChests = new();
    internal ExplorationMemory Exploration { get; } = new();
    internal IEnumerable<Entry> Known => entries.Values;
    internal static FacilityMemory Current => ModContent.GetInstance<FacilityMemory>();
    private static int indexedCount = -1;
    private static readonly HashSet<int> recipeTiles = [];
    private static bool RequiredByRecipe(int type)
    {
        if (indexedCount != Recipe.numRecipes)
        {
            recipeTiles.Clear();
            foreach (var recipe in Main.recipe.Take(Recipe.numRecipes))
                if (recipe != null && !recipe.Disabled) recipeTiles.UnionWith(recipe.requiredTile);
            indexedCount = Recipe.numRecipes;
        }
        return recipeTiles.Contains(type);
    }

    public override void Unload()
    {
        recipeTiles.Clear();
        indexedCount = -1;
    }

    internal static bool Station(int type) => type is TileID.WorkBenches or TileID.Furnaces or TileID.Anvils or
        TileID.Tables or TileID.Chairs or TileID.Bottles or TileID.HeavyWorkBench or TileID.Sawmill or TileID.Loom || RequiredByRecipe(type);

    internal static bool Near(Vector2 origin, Point tile) => Math.Abs(origin.X - tile.X * 16f) <= 48 * 16 &&
        Math.Abs(origin.Y - tile.Y * 16f) <= 20 * 16;

    internal void Observe(WorldChest chest, bool readStock = false)
    {
        if (liveChests.TryGetValue(chest.Tile, out Chest? original) && original != chest.Storage)
            Forget(chest.Tile);
        liveChests[chest.Tile] = chest.Storage;
        Entry known = Record(chest.Tile, chest.Type, chest.FrameX / 36, chest.Name);
        if (!readStock) return;
        entries[chest.Tile] = known with { InventorySeen = DateTime.UtcNow.Ticks,
            Stock = chest.Storage.item.Select((i, slot) => (i, slot)).Where(e => !e.i.IsAir)
                .Select(e => new Slot(e.slot, e.i.type, e.i.stack, e.i.prefix, !WorldChest.Available(e.i))).ToArray() };
    }

    // Access metadata only. Never persist a storage grant or copy network contents per endpoint.
    internal void ObserveAccess(Point tile, string label) =>
        Record(tile, Main.tile[tile.X, tile.Y].TileType, 0, "魔法存储" + label);

    internal void ObserveStation(Point p)
    {
        Tile tile = Main.tile[p.X, p.Y];
        if (!tile.HasTile || tile.IsActuated || !Station(tile.TileType)) return;
        int style = TileObjectData.GetTileStyle(tile);
        Record(p, tile.TileType, style, StationLabel(tile.TileType));
    }

    internal static string StationLabel(int type) => type switch
    {
        TileID.WorkBenches => "工作台",
        TileID.Furnaces => "熔炉",
        TileID.Anvils => "铁砧/铅砧",
        TileID.MythrilAnvil => "秘银/山铜砧",
        TileID.AdamantiteForge => "精金/钛金熔炉",
        TileID.Hellforge => "地狱熔炉",
        TileID.HeavyWorkBench => "重型工作台",
        TileID.TinkerersWorkbench => "工匠作坊",
        TileID.Sawmill => "锯木机",
        TileID.Loom => "织布机",
        TileID.Tables => "桌子",
        TileID.Chairs => "椅子",
        TileID.Bottles => "放置的瓶子",
        TileID.AlchemyTable => "炼药桌",
        TileID.DemonAltar => "恶魔/猩红祭坛",
        TileID.CookingPots => "烹饪锅",
        TileID.Kegs => "酒桶",
        TileID.ImbuingStation => "灌注站",
        TileID.DyeVat => "染缸",
        TileID.CrystalBall => "水晶球",
        TileID.Autohammer => "自动锤炼机",
        TileID.LunarCraftingStation => "远古操纵机",
        TileID.Bookcases => "书架",
        TileID.Sinks => "水槽",
        TileID.Campfire => "篝火",
        _ => TileID.Search.GetName(type) ?? $"设施 #{type}"
    };

    internal void Survey(Player actor)
    {
        foreach (WorldChest chest in WorldChest.Nearby(actor)) Observe(chest);
        foreach (Point tile in VisibleStations(actor)) ObserveStation(tile);
    }

    private static IEnumerable<Point> VisibleStations(Player actor)
    {
        Point p = actor.Center.ToTileCoordinates();
        for (int x = p.X - 24; x <= p.X + 24; x++)
        for (int y = p.Y - 10; y <= p.Y + 10; y++)
        {
            var point = new Point(x, y);
            if (!WorldGen.InWorld(x, y, 4)) continue;
            Tile tile = Main.tile[x, y];
            if (!tile.HasTile || tile.IsActuated || !Station(tile.TileType) ||
                !WorldConstruction.Visible(actor, actor.position, point)) continue;
            var top = TileObjectData.TopLeft(x, y);
            yield return new Point(top.X, top.Y);
        }
    }

    internal object DescribeForSkill(Player actor) => new
    {
        observedTick = Main.GameUpdateCount,
        stations = VisibleStations(actor).Distinct().Take(16).Select(tile =>
            new { x = tile.X, y = tile.Y, type = Main.tile[tile.X, tile.Y].TileType,
                name = StationLabel(Main.tile[tile.X, tile.Y].TileType) }).ToArray(),
        chests = WorldChest.Nearby(actor).Take(12).Select(chest =>
            new { x = chest.Tile.X, y = chest.Tile.Y, chest.Name, chest.Locked, chest.Busy }).ToArray(),
        remembered = Known.Where(e => Near(actor.Center, e.Tile)).OrderByDescending(e => e.Seen).Take(16)
            .Select(e => new { x = e.Tile.X, y = e.Tile.Y, e.Type, e.Name, observedUtcTicks = e.Seen }).ToArray()
    };

    private Entry Record(Point p, int type, int style, string name)
    {
        long now = DateTime.UtcNow.Ticks;
        if (!entries.TryGetValue(p, out Entry? existing) || existing.Type != type || existing.Style != style)
            existing = new Entry(p, type, style, name, now, now);
        else
            existing = existing with { Name = name, Seen = now };
        entries[p] = existing;
        if (entries.Count > Capacity) Forget(entries.Values.MinBy(e => e.Seen)!.Tile);
        return existing;
    }

    internal void Forget(Point p)
    {
        entries.Remove(p);
        liveChests.Remove(p);
    }

    internal TagCompound Save() => new() { ["version"] = 1, ["exploration"] = Exploration.Save(), ["entries"] = entries.Values.Select(e =>
        new TagCompound { ["x"] = e.Tile.X, ["y"] = e.Tile.Y, ["type"] = e.Type,
            ["stationKey"] = TileLoader.GetTile(e.Type)?.FullName ?? "", ["style"] = e.Style,
            ["name"] = e.Name, ["found"] = e.Found, ["seen"] = e.Seen, ["stockSeen"] = e.InventorySeen,
            ["stock"] = (e.Stock ?? []).Select(s => new TagCompound { ["slot"] = s.Index,
                ["item"] = ContentSamples.ItemPersistentIdsByNetIds.GetValueOrDefault(s.Type, ""),
                ["count"] = s.Count, ["prefix"] = s.Prefix, ["protected"] = s.Protected ? (byte)1 : (byte)0 }).ToList() }).ToList() };

    internal void Restore(TagCompound data)
    {
        ClearWorld();
        if (data.GetInt("version") != 1) return;
        if (data.ContainsKey("exploration")) Exploration.Restore(data.GetCompound("exploration"));
        var itemIds = ContentSamples.ItemPersistentIdsByNetIds.ToLookup(pair => pair.Value, pair => pair.Key);
        foreach (TagCompound e in data.GetList<TagCompound>("entries").Take(Capacity))
        {
            Point p = new(e.GetInt("x"), e.GetInt("y"));
            int type = e.GetInt("type");
            if (e.GetString("stationKey") is { Length: > 0 } key)
            {
                if (!ModContent.TryFind<ModTile>(key, out var station)) continue;
                type = station.Type;
            }
            else if (type >= TileID.Count) continue;
            if (!WorldGen.InWorld(p.X, p.Y, 3) || !WorldConstruction.IsChest(type) && !Station(type)) continue;
            long stockSeen = Math.Clamp(e.GetLong("stockSeen"), 0, DateTime.MaxValue.Ticks);
            Slot[]? stock = stockSeen == 0 ? null : e.GetList<TagCompound>("stock").Take(40)
                .Select(s => new Slot(s.GetInt("slot"), itemIds[s.GetString("item")].FirstOrDefault(),
                    s.GetInt("count"), s.GetInt("prefix"), s.GetByte("protected") != 0))
                .Where(s => s.Index is >= 0 and < 40 && s.Type > 0 && s.Count > 0)
                .DistinctBy(s => s.Index).ToArray();
            entries[p] = new Entry(p, type, e.GetInt("style"), e.GetString("name"), e.GetLong("found"),
                e.GetLong("seen"), stockSeen, stock);
        }
    }

    public override void ClearWorld()
    {
        Exploration.Clear();
        entries.Clear();
        liveChests.Clear();
    }
}
