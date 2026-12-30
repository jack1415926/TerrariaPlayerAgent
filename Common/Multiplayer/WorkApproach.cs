using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;

namespace TerrariaPlayerAgent.Common;

// Per-order movement only. Callers check interaction range before advancing and
// retain control of authorization, commit, fallback and the overall deadline.
internal sealed class WorkApproach(ulong ticksPerCandidate)
{
    private readonly TerrainRoute route = new();
    private Vector2[]? candidates;
    private int index;
    private ulong deadline;

    // An exhausted list stays exhausted until the order explicitly invalidates it.
    internal bool Initialized => candidates != null;

    internal void Reset(Vector2[]? ordered = null)
    {
        route.Clear();
        candidates = ordered;
        index = 0;
        deadline = 0;
    }

    internal void SetNearest(Player actor, IEnumerable<Vector2> positions, int limit = int.MaxValue) =>
        Reset(positions.Distinct().OrderBy(feet => Vector2.DistanceSquared(feet, actor.Bottom)).Take(limit).ToArray());

    internal bool Advance(DemoPlayerSystem demo, Player actor)
    {
        while (candidates != null && index < candidates.Length)
        {
            if (deadline == 0) deadline = Main.GameUpdateCount + ticksPerCandidate;
            Vector2 feet = candidates[index];
            if (Main.GameUpdateCount < deadline && TerrainRoute.Standable(actor, feet) &&
                route.Advance(demo, actor, feet, findDetour: true) == RouteProgress.Moving)
                return true;
            demo.Stop();
            route.Clear();
            deadline = 0;
            index++;
        }
        return false;
    }
}
