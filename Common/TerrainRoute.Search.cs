using System;
using System.Collections.Generic;
using System.Diagnostics;
using Microsoft.Xna.Framework;
using Terraria;

namespace TerrariaPlayerAgent.Common;

internal sealed partial class TerrainRoute
{
    // These are search limits. Action reach is checked separately against native
    // motion and the terrain. A search can execute a prefix at its forward boundary.
    private const int SearchHalfWidth = 256, SearchHalfHeight = 384;
    private const int SliceWork = 192, TotalWork = 48_000, MaxLabels = 640;
    private const ulong SearchTicks = 180, RouteTicks = 3600;
    private static readonly Point[] LandingOffsets = MakeLandingOffsets();

    private enum Contact { Ground, Rope, Water, Air }
    private readonly record struct Node(Vector2 Feet, Contact Contact);
    private readonly record struct Capabilities(NativeMotion? Motion, float ExtraRise, int Jumps, int Fuel,
        bool Glide, bool SwimUp, float HookRange, bool FallProtected, int ExtraFall, int Width, int Height)
    {
        internal static Capabilities Read(Player actor, NativeMotion? motion) => new(
            motion is { } sample ? sample with { Tick = 0 } : null, motion?.ExtraRise(actor) ?? 0,
            NativeMotion.AvailableExtraJumps(actor), NativeMotion.PropulsionTicks(actor), actor.wingsLogic > 0,
            actor.accFlipper, NativeGrapple.Range(actor), actor.noFallDmg || actor.equippedWings != null,
            actor.extraFall, actor.width, actor.height);
    }

    private sealed class Label(Node node, float cost, Label? parent = null, Step step = default)
    {
        internal readonly Node Node = node;
        internal readonly float Cost = cost;
        internal readonly Label? Parent = parent;
        internal readonly Step Step = step;
        internal IEnumerator<Step?>? Candidates;
        internal int Work;
    }

    private sealed class SearchContext
    {
        private readonly Node origin;
        private readonly Capabilities capabilities;
        private readonly Vector2 initialGoal;
        private Vector2 target;
        private float toleranceX, toleranceY;
        private readonly float initialVelocityX;
        private readonly ulong started = Main.GameUpdateCount;
        private readonly long sequence;
        private readonly bool skipFirstWalk, allowFallDamage;
        private readonly Step? directDescent;
        private readonly PriorityQueue<Label, float> open = new();
        private readonly Dictionary<Node, Label> labels = new();
        private readonly Dictionary<Vector2, Contact?> contacts = new();
        private Label? expanding, boundary;
        private ulong? lastSlice;
        private int work;
        private readonly int tileLeft, tileTop, tileColumns;
        private readonly ulong[] terrain;
        private int tileCursor, sampledTiles;
        private float boundaryScore = float.PositiveInfinity;
        private bool risk, ability;

        internal SearchContext(Node origin, Capabilities capabilities, Vector2 goal, DemoPlayerSystem demo,
            Player actor, bool skipFirstWalk, bool allowFallDamage, Step? directDescent, bool risk)
        {
            this.origin = origin;
            this.capabilities = capabilities;
            target = initialGoal = goal;
            initialVelocityX = actor.velocity.X;
            sequence = demo.InputSequence;
            this.skipFirstWalk = skipFirstWalk;
            this.allowFallDamage = allowFallDamage;
            this.directDescent = directDescent;
            this.risk = risk;
            Point originTile = origin.Feet.ToTileCoordinates();
            tileLeft = Math.Max(2, originTile.X - SearchHalfWidth / 16 - 3);
            tileTop = Math.Max(2, originTile.Y - SearchHalfHeight / 16 - 11);
            tileColumns = Math.Max(0, Math.Min(Main.maxTilesX - 2, originTile.X + SearchHalfWidth / 16 + 4) - tileLeft);
            int rows = Math.Max(0, Math.Min(Main.maxTilesY - 2, originTile.Y + SearchHalfHeight / 16 + 2) - tileTop);
            terrain = new ulong[tileColumns * rows];
            var root = new Label(origin, 0);
            labels.Add(origin, root);
            open.Enqueue(root, Estimate(origin.Feet, goal));
        }

        internal bool OwnsEpoch(DemoPlayerSystem demo) => sequence == demo.InputSequence;

        internal bool Matches(Node at, Capabilities live, Vector2 goal, DemoPlayerSystem demo, Player actor,
            bool allowRisk) => sequence == demo.InputSequence && allowFallDamage == allowRisk &&
            at.Contact == origin.Contact && Vector2.DistanceSquared(at.Feet, origin.Feet) <= 4 * 4 &&
            Math.Abs(actor.velocity.X - initialVelocityX) <= 0.6f &&
            Vector2.DistanceSquared(goal, initialGoal) <= 24 * 24 && live == capabilities;

        internal string Continue(DemoPlayerSystem demo, Player actor, Vector2 goal, float horizontal, float vertical,
            HashSet<Node> usedBoundaries, Queue<Step> result)
        {
            ulong now = Main.GameUpdateCount;
            if (lastSlice == now) return "planning";
            lastSlice = now;
            long timing = demo.BeginRouteSearch();
            long slice = Stopwatch.GetTimestamp();
            try
            {
                target = goal;
                toleranceX = horizontal;
                toleranceY = vertical;
                // Read a bounded band of live tiles, including solid, actuator,
                // slope and liquid state. Candidate execution also reprobes its
                // corridor because some tiles may change between these reads.
                if (TerrainChanged()) return "route_terrain_changed";
                for (int i = 0; i < SliceWork; i++, work++)
                {
                    if (work >= TotalWork || now - started >= SearchTicks || labels.Count >= MaxLabels)
                        return CompleteBoundary(result, "local_search_budget");
                    if (i >= 8 && Stopwatch.GetElapsedTime(slice).TotalMilliseconds >= 0.75)
                        return "planning";

                    if (expanding == null)
                    {
                        if (!open.TryDequeue(out expanding, out _))
                            return CompleteBoundary(result, risk ? "fall_damage_risk" :
                                Outside(goal) ? "local_search_window" : ability ? "motion_capability_insufficient" : "no_local_path");
                        if (!ReferenceEquals(labels[expanding.Node], expanding))
                        {
                            expanding.Candidates?.Dispose();
                            expanding = null;
                            continue;
                        }
                        Vector2 feet = expanding.Node.Feet;
                        if (expanding.Candidates == null && expanding.Parent != null &&
                            expanding.Node.Contact is Contact.Ground or Contact.Water &&
                            ProbeContact(actor, feet) != expanding.Node.Contact)
                            return "route_terrain_changed";
                        if (expanding.Parent != null && Near(feet, goal, horizontal, vertical))
                            return Build(expanding, result, "complete");
                        if (expanding.Parent != null && Outside(goal) &&
                            !usedBoundaries.Contains(expanding.Node) && IsForwardBoundary(feet, goal))
                        {
                            if (IsForwardBoundary(feet, goal, 24, 32))
                                return Build(expanding, result, "partial");
                            float score = expanding.Cost + Estimate(feet, goal);
                            if (score < boundaryScore)
                            {
                                boundary = expanding;
                                boundaryScore = score;
                            }
                        }
                        expanding.Candidates ??= Edges(demo, actor, expanding).GetEnumerator();
                    }

                    Label parent = expanding;
                    if (!parent.Candidates!.MoveNext())
                    {
                        parent.Candidates.Dispose();
                        expanding = null;
                        continue;
                    }
                    Step? candidate = parent.Candidates.Current;
                    if (++parent.Work % 24 == 0)
                    {
                        open.Enqueue(parent, parent.Cost + Estimate(parent.Node.Feet, initialGoal) + parent.Work * 0.5f);
                        expanding = null;
                    }
                    if (candidate is not { } edge) continue;
                    var next = new Node(edge.Feet, edge.End);
                    float cost = parent.Cost + ActionCost(parent.Node.Feet, edge);
                    if (labels.TryGetValue(next, out Label? known) && known.Cost <= cost) continue;
                    var reached = new Label(next, cost, parent, edge);
                    labels[next] = reached;
                    open.Enqueue(reached, cost + Estimate(edge.Feet, initialGoal));
                    if (Near(edge.Feet, goal, horizontal, vertical))
                        return Build(reached, result, "complete");
                }
                return "planning";
            }
            finally { demo.EndRouteSearch(timing); }
        }

        private bool TerrainChanged()
        {
            for (int i = 0; i < Math.Min(96, terrain.Length); i++)
            {
                Tile tile = Main.tile[tileLeft + tileCursor % tileColumns, tileTop + tileCursor / tileColumns];
                ulong stamp = tile.HasTile ? 1ul + tile.TileType + ((ulong)(uint)tile.BlockType << 16) : 0;
                if (tile.IsActuated) stamp |= 1ul << 24;
                if (tile.LiquidAmount > 0) stamp |= (1ul + (uint)tile.LiquidType) << 25;
                if (tileCursor < sampledTiles && terrain[tileCursor] != stamp) return true;
                terrain[tileCursor++] = stamp;
                sampledTiles = Math.Max(tileCursor, sampledTiles);
                if (tileCursor == terrain.Length) tileCursor = 0;
            }
            return false;
        }

        private string CompleteBoundary(Queue<Step> result, string failure) =>
            boundary == null ? failure : Build(boundary, result, "partial");

        private static string Build(Label end, Queue<Step> result, string status)
        {
            var path = new Stack<Step>();
            for (Label? label = end; label?.Parent != null; label = label.Parent)
                path.Push(label.Step);
            foreach (Step step in path) result.Enqueue(step);
            return status;
        }

        private bool Outside(Vector2 feet) => Math.Abs(feet.X - origin.Feet.X) > SearchHalfWidth ||
            Math.Abs(feet.Y - origin.Feet.Y) > SearchHalfHeight;

        private bool IsForwardBoundary(Vector2 feet, Vector2 goal, int marginX = WalkStride, int marginY = 64) =>
            Math.Abs(goal.X - origin.Feet.X) > SearchHalfWidth &&
            (feet.X - origin.Feet.X) * Math.Sign(goal.X - origin.Feet.X) >= SearchHalfWidth - marginX ||
            Math.Abs(goal.Y - origin.Feet.Y) > SearchHalfHeight &&
            (feet.Y - origin.Feet.Y) * Math.Sign(goal.Y - origin.Feet.Y) >= SearchHalfHeight - marginY;

        private IEnumerable<Step?> Edges(DemoPlayerSystem demo, Player actor, Label label)
        {
            Node from = label.Node;
            bool root = label.Parent == null;
            // Probe requested landings and attached-mode transitions before the
            // grid. Every null is a resumable piece of candidate work.
            Vector2 requested = target;
            if (!Outside(requested) && requested != from.Feet)
                foreach (Step? step in Connect(demo, actor, from, requested, root)) yield return step;
            if (root && directDescent.HasValue) yield return directDescent;

            if (from.Contact == Contact.Ground)
            {
                Vector2 below = from.Feet;
                LocalTerrain.FallScan fall;
                do
                {
                    fall = LocalTerrain.ScanLandingBelow(actor, from.Feet, origin.Feet.Y + SearchHalfHeight,
                        throughPlatform: true, ref below, probes: 8);
                    yield return null;
                } while (fall == LocalTerrain.FallScan.Pending);
                if (fall == LocalTerrain.FallScan.Landed && below.Y > from.Feet.Y + 2)
                {
                    if (LocalTerrain.AllowsDryFall(actor, from.Feet, below))
                        yield return new Step(below, Motion.Drop);
                    else if (capabilities.Jumps > 0)
                        yield return new Step(below, Motion.Drop, BrakeFall: true);
                    else if (allowFallDamage)
                        yield return new Step(below, Motion.Drop, Risky: true);
                    else if (Near(below, target, toleranceX, toleranceY)) risk = true;
                }
            }

            // Rope nodes retain the column and live contact, so a long rope can
            // be traversed in segments without inventing an airborne launch.
            if (from.Contact != Contact.Water)
            {
                foreach (int delta in RopeProbes)
                {
                    Vector2 target = from.Feet + new Vector2(0, delta);
                    if (!Outside(target) && TryRope(actor, capabilities.Motion, from, target, Contact.Rope, out Step rope))
                        yield return rope;
                    else yield return null;
                }
            }

            // A route often needs to reach a shelf at the requested height
            // before travelling across it. Try the nearby landings at that
            // height early, while keeping all bounded detours in the grid.
            bool probeGoalHeight = Math.Abs(requested.Y - from.Feet.Y) >= 24;
            if (probeGoalHeight)
            {
                foreach (int dx in NearbyColumns)
                {
                    Vector2 to = new(from.Feet.X + dx, requested.Y);
                    if (Outside(to) || to == requested) yield return null;
                    else foreach (Step? step in Connect(demo, actor, from, to, root)) yield return step;
                }
            }
            foreach (Point offset in LandingOffsets)
            {
                Vector2 to = from.Feet + new Vector2(offset.X * 16, offset.Y * 8);
                if (Outside(to) || to == requested || probeGoalHeight && to.Y == requested.Y && Math.Abs(offset.X) <= 2)
                {
                    yield return null;
                    continue;
                }
                foreach (Step? step in Connect(demo, actor, from, to, root)) yield return step;
            }
        }

        private IEnumerable<Step?> Connect(DemoPlayerSystem demo, Player actor, Node from, Vector2 to, bool root)
        {
            yield return null;
            if (!demo.CanTargetRouteX(actor, to.X)) yield break;
            if (!contacts.TryGetValue(to, out Contact? contact))
                contacts[to] = contact = ProbeContact(actor, to);
            if (contact is not { } end) yield break;
            Vector2 delta = to - from.Feet;
            if (from.Contact == Contact.Water || end == Contact.Water)
            {
                if (TrySwim(actor, from, to, end, capabilities.SwimUp, out Step swim)) yield return swim;
                yield break;
            }
            if (TryRope(actor, capabilities.Motion, from, to, end, out Step rope))
            {
                yield return rope;
                yield break;
            }
            if (from.Contact != Contact.Ground) yield break;

            // Decompose long supported horizontal movement into walk edges.
            // Jumping merely to skip an intermediate walking node adds a needless takeoff.
            if (Math.Abs(delta.X) > WalkStride && Math.Abs(delta.Y) <= 2 &&
                CanWalkStraight(actor, from.Feet, delta.X)) yield break;
            bool canWalk = Math.Abs(delta.X) <= WalkStride && Math.Abs(delta.X) >= 2 &&
                CanWalkEdge(actor, from.Feet, to);
            if (canWalk && (!root || !skipFirstWalk))
            {
                yield return new Step(to, Motion.Walk);
                yield break;
            }
            if (Math.Abs(delta.X) <= WalkStride && delta.Y > 0 && delta.X != 0)
            {
                if (CanWalkDown(actor, from.Feet, to))
                {
                    yield return new Step(to, delta.Y > 48 ? Motion.Fall : Motion.Walk);
                    yield break;
                }
                if (CanWalkDown(actor, from.Feet, to, allowFallDamage: true))
                {
                    if (allowFallDamage)
                    {
                        yield return new Step(to, Motion.Fall, Risky: true);
                        yield break;
                    }
                    if (Near(to, target, toleranceX, toleranceY)) risk = true;
                }
                yield return null;
            }
            if (!canWalk && CanJump(actor, capabilities.Motion, from.Feet, to, out int press))
            {
                yield return new Step(to, Motion.Jump, press);
                yield break;
            }

            if (CanExtraJump(actor, capabilities, from.Feet, to, out bool shortOfRise))
                yield return new Step(to, Motion.ExtraJump);
            else ability |= shortOfRise && Near(to, target, toleranceX, toleranceY);
            yield return null;
            if (CanReachByAir(actor, capabilities, from.Feet, to))
                yield return new Step(to, Motion.Flight);
            if (capabilities.HookRange > 0)
                foreach (Step? hook in GrappleEdges(actor, from.Feet, to, capabilities.HookRange))
                    if (hook == null || demo.CanTargetRouteX(actor, hook.Value.Anchor.ToWorldCoordinates().X))
                        yield return hook;
        }
    }

    private static readonly int[] RopeProbes = [-192, 192, -32, 32];
    private static readonly int[] NearbyColumns = [0, -16, 16, -32, 32];

    private static Point[] MakeLandingOffsets()
    {
        var offsets = new List<Point>();
        for (int radius = 1; radius <= 24; radius++)
        for (int x = -8; x <= 8; x++)
        for (int y = -radius; y <= radius; y++)
            if (Math.Max(Math.Abs(x), Math.Abs(y)) == radius) offsets.Add(new Point(x, y));
        return offsets.ToArray();
    }

    private static bool Near(Vector2 feet, Vector2 goal, float horizontal, float vertical) =>
        Math.Abs(feet.X - goal.X) <= horizontal && Math.Abs(feet.Y - goal.Y) <= vertical;

    private static float Estimate(Vector2 feet, Vector2 goal) =>
        Math.Abs(feet.X - goal.X) * 0.28f + Math.Abs(feet.Y - goal.Y) * 0.30f;

    private static float ActionCost(Vector2 from, Step step)
    {
        Vector2 delta = step.Feet - from;
        float x = Math.Abs(delta.X), y = Math.Abs(delta.Y);
        return step.Motion switch
        {
            Motion.Walk => 3 + x / 3,
            Motion.Jump => 24 + x / 4 + y / 8,
            Motion.Drop or Motion.Fall => 12 + x / 3 + y / 6 + (step.Risky ? 70 : step.BrakeFall ? 30 : 0),
            Motion.Rope => 12 + x / 2 + y / 2,
            Motion.Swim => 14 + (x + y) / 2,
            Motion.ExtraJump => 40 + x / 3 + y / 5,
            Motion.Flight => 50 + x / 3 + y / 4,
            Motion.Grapple => 55 + (x + y) / 5,
            _ => throw new ArgumentOutOfRangeException(nameof(step))
        };
    }

    private static Contact? ProbeContact(Player actor, Vector2 feet)
    {
        Point tile = (feet - new Vector2(0, actor.height / 2f)).ToTileCoordinates();
        if (!WorldGen.InWorld(tile.X, tile.Y, 3)) return null;
        if (LiquidAtCenter(actor, feet) is int liquid)
            return liquid == Terraria.ID.LiquidID.Water && ClearBody(actor, feet) ? Contact.Water : null;
        return Standable(actor, feet) &&
            LocalTerrain.GroundContact(actor, feet - new Vector2(actor.width / 2f, actor.height)) ? Contact.Ground : null;
    }

    private static int? LiquidAtCenter(Player actor, Vector2 feet)
    {
        Point tile = (feet - new Vector2(0, actor.height / 2f)).ToTileCoordinates();
        if (!WorldGen.InWorld(tile.X, tile.Y, 2)) return null;
        Tile liquid = Main.tile[tile.X, tile.Y];
        return liquid.LiquidAmount > 0 ? liquid.LiquidType : null;
    }
}
