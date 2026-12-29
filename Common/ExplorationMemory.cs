using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader.IO;

namespace TerrariaPlayerAgent.Common;

// Historical hints only. Live observations and the actual return trail belong to the order.
internal sealed class ExplorationMemory
{
    internal const int Capacity = 512;
    internal enum Kind { Passage, Entrance, Shaft, Ore, Water, Lava, Hazard, Chest, Station, Waypoint, Blocked, Frontier, Building }
    internal sealed record Observation(Point Tile, Kind Feature, int Type, long Seen, int Failures);
    private readonly Dictionary<Point, Observation> cells = [];
    private readonly Queue<Point> fifo = [];
    // Moving NPCs are session-only sightings. Never use a historical NPC slot as a target.
    private readonly Dictionary<int, (Point Tile, string Name, ulong Tick)> residents = [];
    internal void SeeResident(NPC npc) =>
        residents[npc.whoAmI] = (npc.Center.ToTileCoordinates(), npc.TypeName, Main.GameUpdateCount);
    internal int Count => cells.Values.Count(o => o.Seen != 0);
    internal void Clear() { cells.Clear(); fifo.Clear(); residents.Clear(); }

    internal Observation? Hint(Point p) => cells.TryGetValue(p, out var cell) &&
        DateTime.UtcNow.Ticks - cell.Seen <= Lifetime(cell.Feature) ? cell : null;

    private static long Lifetime(Kind kind) => kind switch
    {
        Kind.Blocked => TimeSpan.TicksPerMinute * 5,
        Kind.Frontier => TimeSpan.TicksPerHour,
        _ => TimeSpan.TicksPerDay * 7
    };

    internal Point? NearestOre(int type, Point origin, int radius)
    {
        // A remembered location may bias the next observation point, never a mining target.
        Point? closest = null;
        int distance = int.MaxValue;
        foreach (var cell in cells.Values)
        {
            if (cell.Feature != Kind.Ore || cell.Type != type || Hint(cell.Tile) == null) continue;
            int dx = Math.Abs(cell.Tile.X - origin.X), dy = Math.Abs(cell.Tile.Y - origin.Y);
            if (dx > radius || dy > radius || dx + dy >= distance) continue;
            closest = cell.Tile;
            distance = dx + dy;
        }
        return closest;
    }

    internal void Note(Point p, Kind feature, int type = 0)
    {
        int failures = feature == Kind.Blocked ? Math.Min(8, (Hint(p)?.Failures ?? 0) + 1) : 0;
        var previous = Hint(p)?.Feature;
        if (feature is Kind.Passage or Kind.Frontier && previous is Kind.Blocked or Kind.Waypoint) return;
        if (feature is Kind.Waypoint or Kind.Frontier or Kind.Blocked &&
            previous is Kind.Ore or Kind.Chest or Kind.Station or Kind.Water or Kind.Lava or Kind.Hazard or Kind.Building) return;
        Store(new(p, feature, type, DateTime.UtcNow.Ticks, failures));
    }

    private void Store(Observation entry)
    {
        if (!cells.ContainsKey(entry.Tile))
        {
            if (cells.Count == Capacity) cells.Remove(fifo.Dequeue());
            fifo.Enqueue(entry.Tile);
        }
        cells[entry.Tile] = entry;
    }

    internal void Invalidate(Point p, bool empty = false)
    {
        var feature = Hint(p)?.Feature;
        if (empty && feature != null)
        {
            // Keep the bounded FIFO slot, but drop the obsolete support immediately.
            cells[p] = cells[p] with { Seen = 0 };
        }
        else if (feature is Kind.Ore or Kind.Water or Kind.Lava or Kind.Chest or Kind.Station or Kind.Hazard or Kind.Building or Kind.Shaft or Kind.Entrance)
            Note(p, Kind.Passage);
    }

    internal static string Label(Observation o) => (o.Feature switch
    {
        Kind.Ore => o.Type switch
        {
            TileID.Iron => "铁矿", TileID.Lead => "铅矿", TileID.Copper => "铜矿", TileID.Tin => "锡矿",
            TileID.Silver => "银矿", TileID.Tungsten => "钨矿", TileID.Gold => "金矿", TileID.Platinum => "铂金矿",
            _ => "矿物 " + FacilityMemory.StationLabel(o.Type)
        },
        Kind.Entrance => "洞口候选", Kind.Shaft => "竖井候选", Kind.Water => "水域",
        Kind.Lava => "岩浆", Kind.Hazard => "危险", Kind.Chest => "宝箱", Kind.Station => "设施",
        Kind.Building => "门", Kind.Blocked => $"受阻×{o.Failures}", Kind.Frontier => "边界", Kind.Waypoint => "路标", _ => "通道"
    }) + $"({o.Tile.X},{o.Tile.Y})";

    internal string Describe()
    {
        var landmarks = cells.Values.Where(c => Hint(c.Tile) != null && c.Feature is not (Kind.Passage or Kind.Waypoint))
            .OrderByDescending(c => c.Feature == Kind.Ore).ThenByDescending(c => c.Seen).Take(8);
        var recent = residents.Values.Where(n => Main.GameUpdateCount - n.Tick < 1800)
            .OrderByDescending(n => n.Tick).Take(3).Select(n => $"近期见过{n.Name}({n.Tile.X},{n.Tile.Y})");
        return $"[TPA] 队友探索历史 {Count}/{Capacity}，仅作线索。"+ string.Join("、",
            recent.Concat(landmarks.Select(o => $"{Label(o)} {new DateTime(o.Seen, DateTimeKind.Utc).ToLocalTime():MM-dd HH:mm}")));
    }

    internal TagCompound Save() => new()
    {
        ["version"] = 1, ["source"] = "actor_survey",
        ["cells"] = fifo.Select(p => cells[p]).Where(o => o.Type < TileID.Count && Hint(o.Tile) != null).Select(o =>
            new TagCompound { ["x"] = o.Tile.X, ["y"] = o.Tile.Y, ["kind"] = (int)o.Feature,
                ["type"] = o.Type, ["seen"] = o.Seen, ["failures"] = o.Failures }).ToList()
    };

    internal void Restore(TagCompound data)
    {
        Clear();
        if (data.GetInt("version") != 1 || data.GetString("source") != "actor_survey") return;
        long now = DateTime.UtcNow.Ticks;
        foreach (var tag in data.GetList<TagCompound>("cells").Take(Capacity))
        {
            Point p = new(tag.GetInt("x"), tag.GetInt("y"));
            int type = tag.GetInt("type");
            long seen = tag.GetLong("seen");
            var kind = (Kind)tag.GetInt("kind");
            if (!WorldGen.InWorld(p.X, p.Y, 3) || !Enum.IsDefined(kind) || type < 0 || type >= TileID.Count ||
                seen <= 0 || seen > now || now - seen > Lifetime(kind)) continue;
            Store(new(p, kind, type, seen, Math.Clamp(tag.GetInt("failures"), 0, 8)));
        }
    }
}
