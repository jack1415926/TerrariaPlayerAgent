using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;

namespace TerrariaPlayerAgent.Common;

internal sealed class CraftingStationApproach(Player actor, HashSet<Point> blocked)
{
    private readonly TerrainRoute route = new();
    private (Point Tile, int Type, Vector2 Feet)[]? approaches;
    private int approach;
    private ulong deadline;

    internal bool Advance(DemoPlayerSystem demo, IEnumerable<FacilityMemory.Entry> stations,
        Func<Vector2, bool>? inRange = null)
    {
        approaches ??= stations.SelectMany(e => new[] { -48, -24, 24, 48 }
                .Select(x => (e.Tile, e.Type, Feet: LocalTerrain.GroundNear(e.Tile.ToWorldCoordinates() + new Vector2(x, -24)))))
            .Where(p => Math.Abs(p.Feet.Y - p.Tile.Y * 16) <= 72 && TerrainRoute.Standable(actor, p.Feet) &&
                (inRange == null || inRange(p.Feet - new Vector2(0, actor.height / 2f))))
            .OrderBy(p => Vector2.DistanceSquared(actor.Bottom, p.Feet)).Take(16).ToArray();
        while (approach < approaches.Length)
        {
            var entry = approaches[approach];
            if (deadline == 0) deadline = Main.GameUpdateCount + 300;
            if (FacilityMemory.Near(actor.Center, entry.Tile) && WorldConstruction.Visible(actor, actor.position, entry.Tile))
            {
                Tile tile = Main.tile[entry.Tile.X, entry.Tile.Y];
                if (!tile.HasTile || tile.IsActuated || tile.TileType != entry.Type)
                {
                    FacilityMemory.Current.Forget(entry.Tile);
                    blocked.Add(entry.Tile);
                }
            }
            if (!blocked.Contains(entry.Tile) && Main.GameUpdateCount < deadline &&
                TerrainRoute.Standable(actor, entry.Feet) &&
                route.Advance(demo, actor, entry.Feet, findDetour: true) == RouteProgress.Moving) return true;
            approach++;
            deadline = 0;
            route.Clear();
            demo.Stop();
        }
        return false;
    }

    internal void Clear()
    {
        approaches = null;
        approach = 0;
        deadline = 0;
        route.Clear();
    }
}
