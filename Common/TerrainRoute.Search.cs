using System;
using System.Collections.Generic;
using System.Diagnostics;
using Microsoft.Xna.Framework;
using Terraria;

namespace TerrariaPlayerAgent.Common;

internal sealed partial class TerrainRoute
{
    private const int SearchHalfWidth = 256, SearchHalfHeight = 384;
    private const int SliceWork = 192, TotalWork = 72_000, MaxLabels = 1024;
    private const ulong InitialSearchTicks = 180, ExpandedSearchTicks = 360;
    private const int HorizontalBand = 128, VerticalBand = 192, MaxBands = 6;

    [Flags]
    private enum Boundary { None = 0, Left = 1, Right = 2, Top = 4, Bottom = 8 }

    private readonly record struct SearchArea(float Left, float Right, float Top, float Bottom)
    {
        internal bool Contains(Vector2 feet) => feet.X >= Left && feet.X <= Right && feet.Y >= Top && feet.Y <= Bottom;

        internal Boundary NearEdge(Vector2 feet)
        {
            Boundary sides = Boundary.None;
            if (feet.X - Left <= HorizontalBand) sides |= Boundary.Left;
            if (Right - feet.X <= HorizontalBand) sides |= Boundary.Right;
            if (feet.Y - Top <= SearchHalfHeight / 2) sides |= Boundary.Top;
            if (Bottom - feet.Y <= SearchHalfHeight / 2) sides |= Boundary.Bottom;
            return sides;
        }

        internal SearchArea Expand(Boundary sides) => new(
            Left - (sides.HasFlag(Boundary.Left) ? HorizontalBand : 0),
            Right + (sides.HasFlag(Boundary.Right) ? HorizontalBand : 0),
            Top - (sides.HasFlag(Boundary.Top) ? VerticalBand : 0),
            Bottom + (sides.HasFlag(Boundary.Bottom) ? VerticalBand : 0));

        internal Boundary NewSides(SearchArea previous)
        {
            Boundary sides = Boundary.None;
            if (Left < previous.Left) sides |= Boundary.Left;
            if (Right > previous.Right) sides |= Boundary.Right;
            if (Top < previous.Top) sides |= Boundary.Top;
            if (Bottom > previous.Bottom) sides |= Boundary.Bottom;
            return sides;
        }
    }
    private static readonly Point[] LandingOffsets = MakeLandingOffsets();

    private enum Contact { Ground, Rope, Water, Air, Hook, Track }
    private readonly record struct Node(Vector2 Feet, Contact Contact, AirState Air = default);
    private readonly record struct Capabilities(NativeMotion? Motion, float ExtraRise, float NextExtraRise, int Jumps, int Fuel,
        bool Glide, bool InfiniteFlight, bool SwimUp, float HookRange, bool FallProtected, int ExtraFall, int Width, int Height,
        int DashType, bool DashReady, bool DashSampled, float DashSpeed, float DashReach, float DashSafetyReach,
        int CartMountType, float CartSpeed,
        int MountType, bool MountCanFly, bool MountCanHover, int MountFlightTicks)
    {
        internal static Capabilities Read(Player actor, NativeMotion? motion)
        {
            float hookRange = NativeGrapple.Range(actor);
            int jumps = NativeMotion.AvailableExtraJumps(actor);
            float extraRise = jumps > 0 ? motion?.ExtraRise(actor) ?? 0 : 0;
            float nextExtraRise = hookRange <= 0 || jumps <= 1 ? extraRise :
                motion?.ExtraRise(actor, firstOnly: true) ?? 0;
            var demo = Terraria.ModLoader.ModContent.GetInstance<DemoPlayerSystem>();
            var dashSys = Terraria.ModLoader.ModContent.GetInstance<NativeDash>();
            NativeDash.DashCapability dashCap = dashSys != null && demo != null
                ? dashSys.EvaluateCapability(actor, demo.ActorGeneration)
                : default;
            int cartType = NativeMinecart.ResolveCartMountType(actor);
            float cartSpeed = NativeMinecart.CartRunSpeed(actor, cartType);
            int mountType = actor.mount.Active ? actor.mount.Type : -1;
            bool mountCanFly = NativeMotion.CanFlyMount(actor);
            bool mountCanHover = NativeMotion.CanHoverMount(actor);
            int mountFlight = mountCanFly || mountCanHover ? NativeMotion.PropulsionTicks(actor) : 0;
            return new(motion is { } sample ? sample with { Tick = 0 } : null, extraRise, nextExtraRise,
                jumps, NativeMotion.PropulsionTicks(actor), actor.wingsLogic > 0 || actor.slowFall,
                NativeMotion.HasInfiniteFlight(actor), actor.accFlipper,
                hookRange, actor.noFallDmg || actor.equippedWings != null || actor.slowFall, actor.extraFall, actor.width, actor.height,
                dashCap.DashType, dashCap.Ready, dashCap.Sampled, dashCap.EstimatedSpeed, dashCap.EstimatedReach, dashCap.SafetyCorridorReach,
                cartType, cartSpeed, mountType, mountCanFly, mountCanHover, mountFlight);
        }
    }

    private sealed class Label(Node node, float cost, Label? parent = null, Step step = default)
    {
        internal readonly Node Node = node;
        internal readonly float Cost = cost;
        internal readonly Label? Parent = parent;
        internal readonly Step Step = step;
        internal IEnumerator<Step?>? Candidates;
        internal SearchArea? Coverage;
        internal bool Finished;
        internal bool Fringe;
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
        private readonly Step? failedStep;
        private readonly bool allowFallDamage;
        private readonly Step? directDescent;
        private readonly PriorityQueue<Label, float> open = new();
        private readonly Dictionary<Node, Label> labels = new();
        private readonly Dictionary<Vector2, Contact?> contacts = new();
        private Label? expanding, boundary;
        private readonly List<Label> fringe = new();
        private SearchArea area;
        private Boundary growToward;
        private int bands, reopenAt, reopenLimit;
        private ulong lastGrowth;
        internal int LabelCount => labels.Count;
        internal int Bands => bands;
        internal int Work => work;
        private ulong? lastSlice;
        private int work;
        private readonly Dictionary<Point, ulong> terrain = new();
        private readonly List<Point> watchedTiles = new();
        private int tileCursor;
        private float boundaryScore = float.PositiveInfinity;
        private bool risk, ability;

        internal SearchContext(Node origin, Capabilities capabilities, Vector2 goal, DemoPlayerSystem demo,
            Player actor, Step? failedStep, bool allowFallDamage, Step? directDescent, bool risk)
        {
            this.origin = origin;
            this.capabilities = capabilities;
            target = initialGoal = goal;
            initialVelocityX = actor.velocity.X;
            sequence = demo.InputSequence;
            this.failedStep = failedStep;
            this.allowFallDamage = allowFallDamage;
            this.directDescent = directDescent;
            this.risk = risk;
            area = new(origin.Feet.X - SearchHalfWidth, origin.Feet.X + SearchHalfWidth,
                origin.Feet.Y - SearchHalfHeight, origin.Feet.Y + SearchHalfHeight);
            lastGrowth = started;
            Watch(origin.Feet);
            var root = new Label(origin, 0);
            labels.Add(origin, root);
            open.Enqueue(root, Estimate(origin.Feet, goal));
        }

        internal bool OwnsEpoch(DemoPlayerSystem demo) => sequence == demo.InputSequence;

        internal bool Matches(Node at, Capabilities live, Vector2 goal, DemoPlayerSystem demo, Player actor,
            bool allowRisk) => sequence == demo.InputSequence && allowFallDamage == allowRisk &&
            at.Contact == origin.Contact && (at.Contact != Contact.Air || at.Air == origin.Air) &&
            Vector2.DistanceSquared(at.Feet, origin.Feet) <= 4 * 4 &&
            Math.Abs(actor.velocity.X - initialVelocityX) <= 0.6f &&
            Vector2.DistanceSquared(goal, initialGoal) <= 24 * 24 && live == capabilities;

        internal string Continue(DemoPlayerSystem demo, Player actor, Vector2 goal, float horizontal, float vertical,
            Dictionary<Point, int> usedBoundaries, Queue<Step> result)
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
                // Terrain watches are local to tested supports, anchors and
                // traversed contacts. Edge execution still verifies the live corridor.
                if (TerrainChanged()) return "route_terrain_changed";
                for (int i = 0; i < SliceWork; i++, work++)
                {
                    ulong limit = bands == 0 ? InitialSearchTicks : ExpandedSearchTicks;
                    if (work >= TotalWork || now - started >= limit || labels.Count >= MaxLabels)
                        return CompleteBoundary(result, "local_search_budget");
                    if (i > 0 && Stopwatch.GetElapsedTime(slice).TotalMilliseconds >= 0.75)
                        return "planning";

                    if (reopenAt < reopenLimit)
                    {
                        Label prior = fringe[reopenAt++];
                        if (prior.Finished && WantsMore(prior)) Reopen(prior);
                        if (i % 4 == 0) continue;
                    }
                    if (expanding == null)
                    {
                        if (reopenAt == reopenLimit && growToward != Boundary.None && bands < MaxBands &&
                            (open.Count == 0 || now - lastGrowth >= 12))
                        {
                            area = area.Expand(growToward);
                            growToward = Boundary.None;
                            reopenAt = 0;
                            reopenLimit = fringe.Count;
                            bands++;
                            lastGrowth = now;
                            continue;
                        }
                        if (!open.TryDequeue(out expanding, out _))
                        {
                            if (reopenAt < reopenLimit) continue;
                            return CompleteBoundary(result, risk ? "fall_damage_risk" :
                                !area.Contains(goal) ? "local_search_window" :
                                ability ? "motion_capability_insufficient" : "no_local_path");
                        }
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
                        if (!expanding.Finished && expanding.Parent != null && CanReachGoal(expanding.Node) &&
                            Near(feet, goal, horizontal, vertical))
                            return Build(expanding, result, "complete");
                        if (expanding.Candidates == null)
                        {
                            SearchArea? previous = expanding.Coverage;
                            expanding.Coverage = area;
                            Boundary sides = area.NearEdge(feet);
                            if (expanding.Parent != null && CanEnd(expanding.Node) && sides != Boundary.None)
                            {
                                TrackFringe(demo, actor, expanding, sides, goal, usedBoundaries);
                                if (CanCommitPrefix(feet, goal) &&
                                    usedBoundaries.GetValueOrDefault(Region(feet)) == 0 &&
                                    CanContinuePast(demo, actor, expanding.Node, sides))
                                    return Build(expanding, result, "partial");
                            }
                            expanding.Candidates = Edges(demo, actor, expanding, area, previous).GetEnumerator();
                        }
                    }

                    Label parent = expanding;
                    if (!parent.Candidates!.MoveNext())
                    {
                        parent.Candidates.Dispose();
                        parent.Candidates = null;
                        parent.Finished = true;
                        expanding = null;
                        if (WantsMore(parent)) Reopen(parent);
                        continue;
                    }
                    Step? candidate = parent.Candidates.Current;
                    if (++parent.Work % 24 == 0)
                    {
                        open.Enqueue(parent, parent.Cost + Estimate(parent.Node.Feet, initialGoal) + parent.Work * 0.5f);
                        expanding = null;
                    }
                    if (candidate is not { } edge) continue;
                    if (parent.Parent == null && failedStep is { } failed && SameAttempt(edge, failed)) continue;
                    var next = new Node(edge.Feet, edge.End, edge.Air);
                    if (!CanEnd(next) && !area.Contains(next.Feet)) continue;
                    float cost = parent.Cost + ActionCost(parent.Node.Feet, edge, capabilities.CartSpeed);
                    if (labels.TryGetValue(next, out Label? known) && known.Cost <= cost) continue;
                    var reached = new Label(next, cost, parent, edge);
                    labels[next] = reached;
                    open.Enqueue(reached, cost + Estimate(edge.Feet, initialGoal));
                    if (CanReachGoal(next) && Near(edge.Feet, goal, horizontal, vertical))
                        return Build(reached, result, "complete");
                }
                return "planning";
            }
            finally { demo.EndRouteSearch(timing); }
        }

        private bool WantsMore(Label label) =>
            ReferenceEquals(labels[label.Node], label) && label.Coverage is { } covered &&
            (covered.NearEdge(label.Node.Feet) & area.NewSides(covered)) != Boundary.None;

        private void Reopen(Label label)
        {
            label.Finished = false;
            label.Work = 0;
            open.Enqueue(label, label.Cost + Estimate(label.Node.Feet, initialGoal));
        }

        private void TrackFringe(DemoPlayerSystem demo, Player actor, Label label, Boundary sides, Vector2 goal,
            Dictionary<Point, int> usedBoundaries)
        {
            Vector2 feet = label.Node.Feet;
            if (!label.Fringe)
            {
                label.Fringe = true;
                fringe.Add(label);
            }
            // Extend the explored connected component in any direction. The
            // same bound applies even when the target lies inside the first area.
            if (area.Left <= 48) sides &= ~Boundary.Left;
            if (area.Right >= (Main.maxTilesX - 3) * 16) sides &= ~Boundary.Right;
            if (area.Top <= 48) sides &= ~Boundary.Top;
            if (area.Bottom >= (Main.maxTilesY - 3) * 16) sides &= ~Boundary.Bottom;
            growToward |= sides;
            if (usedBoundaries.GetValueOrDefault(Region(feet)) >= 2 || area.Contains(goal) && bands == 0)
                return;
            if (!CanContinuePast(demo, actor, label.Node, sides)) return;
            float score = label.Cost + Estimate(feet, goal) + 120 * usedBoundaries.GetValueOrDefault(Region(feet));
            if (score >= boundaryScore) return;
            boundary = label;
            boundaryScore = score;
        }

        private bool CanContinuePast(DemoPlayerSystem demo, Player actor, Node at, Boundary sides)
        {
            const int probe = 16;
            Vector2 feet = at.Feet;
            if (at.Contact == Contact.Ground)
                return sides.HasFlag(Boundary.Left) && feet.X - area.Left <= probe * 3 &&
                    demo.CanTargetRouteX(actor, feet.X - probe) && CanWalkStraight(actor, feet, -probe) ||
                    sides.HasFlag(Boundary.Right) && area.Right - feet.X <= probe * 3 &&
                    demo.CanTargetRouteX(actor, feet.X + probe) && CanWalkStraight(actor, feet, probe);
            if (at.Contact == Contact.Rope)
            {
                Point head = (feet - new Vector2(0, actor.height + 8)).ToTileCoordinates();
                return sides.HasFlag(Boundary.Top) && feet.Y - area.Top <= 32 && RopeAt(head.X, head.Y - 1) ||
                    sides.HasFlag(Boundary.Bottom) && area.Bottom - feet.Y <= 32 && RopeAt(head.X, head.Y + 1);
            }
            if (at.Contact == Contact.Track)
            {
                if (NativeMinecart.FindNearestTrackTile(feet) is not { } trackTile) return false;
                return sides.HasFlag(Boundary.Left) && feet.X - area.Left <= 48 &&
                        demo.CanTargetRouteX(actor, feet.X - 16) &&
                        NativeMinecart.HasTrackContinuation(actor, trackTile, -1, capabilities.CartMountType) ||
                    sides.HasFlag(Boundary.Right) && area.Right - feet.X <= 48 &&
                        demo.CanTargetRouteX(actor, feet.X + 16) &&
                        NativeMinecart.HasTrackContinuation(actor, trackTile, 1, capabilities.CartMountType);
            }
            return at.Contact == Contact.Water &&
                (sides.HasFlag(Boundary.Left) && feet.X - area.Left <= 32 &&
                    ProbeContact(actor, feet - new Vector2(probe, 0)) == Contact.Water ||
                sides.HasFlag(Boundary.Right) && area.Right - feet.X <= 32 &&
                    ProbeContact(actor, feet + new Vector2(probe, 0)) == Contact.Water ||
                sides.HasFlag(Boundary.Bottom) && area.Bottom - feet.Y <= 32 &&
                    ProbeContact(actor, feet + new Vector2(0, probe)) == Contact.Water ||
                sides.HasFlag(Boundary.Top) && feet.Y - area.Top <= 32 && capabilities.SwimUp &&
                    ProbeContact(actor, feet - new Vector2(0, probe)) == Contact.Water);
        }

        private void Watch(Vector2 feet)
        {
            Point point = feet.ToTileCoordinates();
            // Bound retained watches separately from contact and graph labels.
            if (watchedTiles.Count >= 4096 || !WorldGen.InWorld(point.X, point.Y, 2) ||
                !terrain.TryAdd(point, TileStamp(point))) return;
            watchedTiles.Add(point);
        }

        private static ulong TileStamp(Point point)
        {
            Tile tile = Main.tile[point.X, point.Y];
            ulong stamp = tile.HasTile ? 1ul + tile.TileType + ((ulong)(uint)tile.BlockType << 16) : 0;
            if (tile.IsActuated) stamp |= 1ul << 24;
            if (tile.LiquidAmount > 0) stamp |= (1ul + (uint)tile.LiquidType) << 25;
            return stamp;
        }

        private bool TerrainChanged()
        {
            for (int i = 0; i < Math.Min(48, watchedTiles.Count); i++)
            {
                Point point = watchedTiles[tileCursor++];
                if (terrain[point] != TileStamp(point)) return true;
                if (tileCursor == watchedTiles.Count) tileCursor = 0;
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

        private bool CanCommitPrefix(Vector2 feet, Vector2 goal)
        {
            // A fast handoff on the target's level is useful on long open
            // corridors. For a target on another floor inside the vertical
            // search band, first explore around the intervening terrain.
            bool outsideX = goal.X < area.Left || goal.X > area.Right;
            bool outsideY = goal.Y < area.Top || goal.Y > area.Bottom;
            return (outsideX && outsideY || outsideX && Math.Abs(feet.Y - goal.Y) <= toleranceY * 2 ||
                outsideY && Math.Abs(feet.X - goal.X) <= toleranceX * 2) &&
                IsForwardBoundary(feet, goal, 24, 32);
        }

        private bool IsForwardBoundary(Vector2 feet, Vector2 goal, int marginX, int marginY) =>
            goal.X < area.Left && feet.X - area.Left <= marginX ||
            goal.X > area.Right && area.Right - feet.X <= marginX ||
            goal.Y < area.Top && feet.Y - area.Top <= marginY ||
            goal.Y > area.Bottom && area.Bottom - feet.Y <= marginY;

        private static bool CanReachGoal(Node node) => node.Contact is Contact.Ground or Contact.Water;

        private static bool CanEnd(Node node) => node.Contact is Contact.Ground or Contact.Water or Contact.Rope or Contact.Track;

        private IEnumerable<Step?> Edges(DemoPlayerSystem demo, Player actor, Label label, SearchArea current, SearchArea? previous)
        {
            bool InNewBand(Vector2 feet) => current.Contains(feet) && previous?.Contains(feet) != true;
            Node from = label.Node;
            bool root = label.Parent == null;
            // Probe requested landings and attached-mode transitions before the
            // grid. Every null is a resumable piece of candidate work.
            Vector2 requested = target;
            if (label.Step.LandingHint is { } hint && hint != requested && InNewBand(hint))
                foreach (Step? step in Connect(demo, actor, from, hint, root)) yield return step;
            if (InNewBand(requested) && requested != from.Feet)
                foreach (Step? step in Connect(demo, actor, from, requested, root)) yield return step;
            if (root && previous == null && directDescent.HasValue) yield return directDescent;
            if (from.Contact is Contact.Ground or Contact.Air)
                foreach (Step? entry in AirEntries(actor, from, capabilities))
                    if (entry == null || InNewBand(entry.Value.Feet)) yield return entry;

            if (from.Contact == Contact.Ground && (previous == null || current.Bottom > previous.Value.Bottom))
            {
                Vector2 below = from.Feet;
                LocalTerrain.FallScan fall;
                do
                {
                    fall = LocalTerrain.ScanLandingBelow(actor, from.Feet, current.Bottom,
                        throughPlatform: true, ref below, probes: 8);
                    yield return null;
                } while (fall == LocalTerrain.FallScan.Pending);
                if (fall == LocalTerrain.FallScan.Landed && below.Y > from.Feet.Y + 2 && InNewBand(below))
                {
                    if (LocalTerrain.AllowsDryFall(actor, from.Feet, below))
                        yield return new Step(below, Motion.Drop);
                    else if (capabilities.Jumps > 0 || capabilities.Fuel > 0 || capabilities.Glide)
                        yield return new Step(below, Motion.Drop, BrakeFall: true);
                    else if (allowFallDamage)
                        yield return new Step(below, Motion.Drop, Risky: true);
                    else if (Near(below, target, toleranceX, toleranceY)) risk = true;
                }
            }

            // Minecart boarding from nearby ground onto real connected tracks.
            if (from.Contact == Contact.Ground && !actor.mount.Active && previous == null)
            {
                foreach (Point track in NativeMinecart.FindBoardableTracks(actor, from.Feet, capabilities.CartMountType))
                {
                    yield return null;
                    Vector2 trackFeet = NativeMinecart.TrackFeet(track);
                    if (!InNewBand(trackFeet) || !demo.CanTargetRouteX(actor, trackFeet.X)) continue;
                    Watch(trackFeet);
                    yield return new Step(trackFeet, Motion.MinecartBoard, Anchor: track, End: Contact.Track);
                }
            }

            // Riding along real connected minecart tracks (flat, slopes, junctions, ends).
            if (from.Contact == Contact.Track && NativeMinecart.FindNearestTrackTile(from.Feet) is { } currentTrack)
            {
                foreach (int dir in new[] { -1, 1 })
                {
                    foreach (int stride in TrackStrides)
                    {
                        foreach (int prefDy in TrackVerticalPreferences)
                        {
                            yield return null;
                            if (NativeMinecart.TraceTrack(actor, currentTrack, dir, stride, prefDy, capabilities.CartMountType) is not { } seg)
                                continue;
                            Vector2 segFeet = NativeMinecart.TrackFeet(seg.EndTile);
                            if (!InNewBand(segFeet) || !demo.CanTargetRouteX(actor, segFeet.X)) continue;
                            Watch(segFeet);
                            yield return new Step(segFeet, Motion.MinecartRide, Press: seg.SteeringVertical,
                                Anchor: seg.EndTile, End: Contact.Track);
                            if (seg.HitEnd || seg.Length < stride) break;
                        }
                    }
                }
            }

            // Rope nodes retain the column and live contact, so a long rope can
            // be traversed in segments without inventing an airborne launch.
            if (from.Contact is not (Contact.Water or Contact.Track) && !actor.mount.Active)
            {
                foreach (int delta in RopeProbes)
                {
                    Vector2 target = from.Feet + new Vector2(0, delta);
                    if (InNewBand(target) && TryRope(actor, capabilities.Motion, from, target, Contact.Rope, out Step rope))
                        yield return rope;
                    else yield return null;
                }
            }

            // Dynamic dash candidate generation scaled to actual physical DashReach (no hardcoded 240px/320px cap).
            // Uses bounded proportional probes and chunked corridor sweeps so per-frame search budget stays controlled.
            if (from.Contact == Contact.Ground && capabilities.DashReady && !actor.mount.Active && previous == null)
            {
                foreach (Step? dashStep in DashEdgeCandidates(demo, actor, from.Feet, requested))
                    yield return dashStep;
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
                    if (!InNewBand(to) || to == requested) yield return null;
                    else foreach (Step? step in Connect(demo, actor, from, to, root)) yield return step;
                }
            }
            int skipped = 0;
            foreach (Point offset in LandingOffsets)
            {
                Vector2 to = from.Feet + new Vector2(offset.X * 16, offset.Y * 8);
                if (!InNewBand(to) || to == requested || probeGoalHeight && to.Y == requested.Y && Math.Abs(offset.X) <= 2)
                {
                    if (++skipped % 8 == 0) yield return null;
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
            {
                contacts[to] = contact = ProbeContact(actor, to);
                Watch(to);
            }
            if (contact is not { } end) yield break;
            Vector2 delta = to - from.Feet;
            if (from.Contact == Contact.Water || end == Contact.Water)
            {
                if (TrySwim(actor, capabilities.Motion, from, to, end, capabilities.SwimUp, out Step swim)) yield return swim;
                yield break;
            }
            if (from.Contact == Contact.Track)
            {
                if (end == Contact.Ground && NativeMinecart.FindNearestTrackTile(from.Feet) is { } exitTrack &&
                    NativeMinecart.CanDismountTo(actor, exitTrack, to))
                    yield return new Step(to, Motion.MinecartDismount, Anchor: exitTrack, End: Contact.Ground);
                yield break;
            }
            if (actor.mount.Active && !actor.mount.Cart)
            {
                if (end == Contact.Ground && CanMountMove(actor, capabilities, from.Feet, to))
                    yield return new Step(to, Motion.MountMove);
                yield break;
            }
            if (from.Contact == Contact.Hook)
            {
                if (CanReleaseAt(actor, from.Feet, from.Air.Anchor, to))
                    yield return new Step(to, Motion.HookRelease, Anchor: from.Air.Anchor);
                yield break;
            }
            if (TryRope(actor, capabilities.Motion, from, to, end, out Step rope) &&
                (!root || failedStep is not { } lastRope || !SameAttempt(rope, lastRope)))
            {
                yield return rope;
                yield break;
            }
            if (from.Contact == Contact.Air && capabilities.HookRange > 0)
            {
                foreach (Step? candidate in GrappleEdges(actor, from.Feet, to, capabilities.HookRange, airborne: true))
                {
                    yield return null;
                    if (candidate is not { } hook || !demo.CanTargetRouteX(actor, hook.Anchor.ToWorldCoordinates().X)) continue;
                    Vector2 attached = HookFeet(actor, hook.Anchor);
                    if (!CanReleaseAt(actor, attached, hook.Anchor, to)) continue;
                    Watch(hook.Anchor.ToWorldCoordinates());
                    yield return new Step(attached, Motion.HookAttach, Anchor: hook.Anchor, End: Contact.Hook,
                        Air: from.Air with { Horizontal = 0, Vertical = 0, Anchor = hook.Anchor },
                        LandingHint: to);
                }
                yield break;
            }
            if (from.Contact != Contact.Ground) yield break;

            // Decompose long supported horizontal movement into walk edges.
            // Jumping merely to skip an intermediate walking node adds a needless takeoff.
            if (Math.Abs(delta.X) > WalkStride && Math.Abs(delta.Y) <= 2 &&
                CanWalkStraight(actor, from.Feet, Math.Sign(delta.X) * WalkStride))
            {
                if (capabilities.DashReady && CanDash(demo, actor, capabilities, from.Feet, to))
                    yield return new Step(to, Motion.Dash);
                yield break;
            }
            bool canWalk = Math.Abs(delta.X) <= WalkStride && Math.Abs(delta.X) >= 2 &&
                CanWalkEdge(actor, from.Feet, to);
            bool retryWalk = root && failedStep is { Motion: Motion.Walk } stalled &&
                Math.Sign(delta.X) == Math.Sign(stalled.Feet.X - from.Feet.X);
            if (canWalk && !retryWalk)
            {
                yield return new Step(to, Motion.Walk);
                yield break;
            }
            if (!retryWalk && Math.Abs(delta.X) <= WalkStride && delta.Y > 0 && delta.X != 0)
            {
                if (CanWalkDown(actor, from.Feet, to, allowFallDamage: true))
                {
                    bool safe = LocalTerrain.AllowsDryFall(actor, from.Feet, to);
                    if (safe || allowFallDamage)
                    {
                        yield return new Step(to, delta.Y > 48 ? Motion.Fall : Motion.Walk, Risky: !safe);
                        yield break;
                    }
                    if (Near(to, target, toleranceX, toleranceY)) risk = true;
                }
                yield return null;
            }
            if ((!canWalk || retryWalk) && CanJump(actor, capabilities.Motion, from.Feet, to, out int press))
            {
                var jump = new Step(to, Motion.Jump, press);
                if (!root || failedStep is not { } previous || !SameAttempt(jump, previous))
                {
                    yield return jump;
                    yield break;
                }
            }
            if (capabilities.DashReady && CanDash(demo, actor, capabilities, from.Feet, to))
                yield return new Step(to, Motion.Dash);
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
        private IEnumerable<Step?> DashEdgeCandidates(DemoPlayerSystem demo, Player actor, Vector2 fromFeet, Vector2 requested)
        {
            float maxSpan = MaxDashCandidateSpan(capabilities);
            if (maxSpan < 40f) yield break;

            var probed = new List<Vector2>(8);
            void QueueCandidate(Vector2 pt)
            {
                foreach (Vector2 seen in probed)
                    if (Math.Abs(seen.X - pt.X) < 20f && Math.Abs(seen.Y - pt.Y) < 12f)
                        return;
                probed.Add(pt);
            }

            // 1. Direct goal candidate whenever within actual dash capability — even if beyond SearchHalfWidth.
            float reqDx = Math.Abs(requested.X - fromFeet.X);
            float reqDy = requested.Y - fromFeet.Y;
            if (reqDx >= 40f && reqDx <= maxSpan && reqDy is >= -32f and <= 48f &&
                demo.CanTargetRouteX(actor, requested.X))
                QueueCandidate(requested);

            // 2. Proportional distance probes scaled to real DashReach, prioritizing goal direction first.
            int preferDir = Math.Sign(requested.X - fromFeet.X);
            if (preferDir == 0) preferDir = actor.direction != 0 ? actor.direction : 1;
            foreach (float ratio in DashForwardRatios)
            {
                float dist = capabilities.DashReach * ratio;
                if (dist < 48f) continue;
                float probeX = MathF.Floor((fromFeet.X + preferDir * dist) / 16f) * 16f + 8f;
                if (!demo.CanTargetRouteX(actor, probeX)) continue;
                yield return null;
                if (FindDashLandingAtX(actor, probeX, fromFeet.Y) is { } landing)
                    QueueCandidate(landing);
            }
            foreach (float ratio in DashReverseRatios)
            {
                float dist = capabilities.DashReach * ratio;
                if (dist < 48f) continue;
                float probeX = MathF.Floor((fromFeet.X - preferDir * dist) / 16f) * 16f + 8f;
                if (!demo.CanTargetRouteX(actor, probeX)) continue;
                yield return null;
                if (FindDashLandingAtX(actor, probeX, fromFeet.Y) is { } landing)
                    QueueCandidate(landing);
            }

            // 3. Validate each candidate with chunked corridor sweeps (16 samples = 128px per slice yield)
            // so even very long modded dashes stay strictly within per-frame compute budgets.
            foreach (Vector2 to in probed)
            {
                yield return null;
                if (!contacts.TryGetValue(to, out Contact? contact))
                {
                    contacts[to] = contact = ProbeContact(actor, to);
                    Watch(to);
                }
                if (contact != Contact.Ground) continue;

                float crossingY = Math.Min(fromFeet.Y, to.Y) - 4f;
                bool clear = true;
                foreach (bool ok in ChunkedDashCorridorClear(actor, fromFeet, new(fromFeet.X, crossingY)))
                {
                    yield return null;
                    if (!ok) { clear = false; break; }
                }
                if (!clear) continue;
                foreach (bool ok in ChunkedDashCorridorClear(actor, new(fromFeet.X, crossingY), new(to.X, crossingY)))
                {
                    yield return null;
                    if (!ok) { clear = false; break; }
                }
                if (!clear) continue;
                foreach (bool ok in ChunkedDashCorridorClear(actor, new(to.X, crossingY), to))
                {
                    yield return null;
                    if (!ok) { clear = false; break; }
                }
                if (!clear) continue;

                if (CanDash(demo, actor, capabilities, fromFeet, to, skipCorridorSweep: true))
                    yield return new Step(to, Motion.Dash);
            }
        }

        private static Vector2? FindDashLandingAtX(Player actor, float x, float baseY)
        {
            foreach (float dy in DashLandingYOffsets)
            {
                Vector2 candidate = new(x, baseY + dy);
                if (Standable(actor, candidate) && LiquidAtFeet(actor, candidate) == null)
                    return candidate;
            }
            return null;
        }

        private static IEnumerable<bool> ChunkedDashCorridorClear(Player actor, Vector2 a, Vector2 b)
        {
            int samples = Math.Max(1, (int)MathF.Ceiling(Vector2.Distance(a, b) / 8f));
            for (int i = 0; i <= samples; i++)
            {
                if (!NativeDash.CorridorPointSafe(actor, Vector2.Lerp(a, b, i / (float)samples)))
                {
                    yield return false;
                    yield break;
                }
                if (i > 0 && i % 16 == 0)
                    yield return true;
            }
            yield return true;
        }
    }

    private static Point Region(Vector2 feet) => new((int)feet.X / 64, (int)feet.Y / 64);

    private static readonly int[] RopeProbes = [-224, 224, -128, 128, -32, 32];
    private static readonly int[] TrackStrides = [6, 14, 24];
    private static readonly int[] TrackVerticalPreferences = [0, -1, 1];
    private static readonly int[] NearbyColumns = [0, -16, 16, -32, 32];
    private static readonly float[] DashForwardRatios = [1.0f, 0.75f, 0.5f, 0.35f];
    private static readonly float[] DashReverseRatios = [0.75f, 0.45f];
    private static readonly float[] DashLandingYOffsets = [0f, -16f, 16f, -32f, 32f, 48f];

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

    private static float ActionCost(Vector2 from, Step step, float cartSpeed = 10f)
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
            Motion.Dash => 18 + x / 5 + y / 6,
            Motion.MinecartBoard => 16,
            Motion.MinecartRide => 3 + x / Math.Max(4.5f, cartSpeed * 0.55f) + y / 6,
            Motion.MinecartDismount => 10 + (x + y) / 4,
            Motion.MountMove => 8 + x / 4 + y / 5,
            Motion.ExtraJump => 40 + x / 3 + y / 5,
            Motion.Flight => 42 + x / 3.5f + y / 4,
            Motion.Grapple => 55 + (x + y) / 5,
            Motion.AirLaunch => 24 + y / 4,
            Motion.AirBoost => 32 + y / 4,
            Motion.HookAttach => 40 + (x + y) / 5,
            Motion.HookRelease => 15 + (x + y) / 4,
            _ => throw new ArgumentOutOfRangeException(nameof(step))
        };
    }

    private static Contact? ProbeContact(Player actor, Vector2 feet)
    {
        Point tile = (feet - new Vector2(0, actor.height / 2f)).ToTileCoordinates();
        if (!WorldGen.InWorld(tile.X, tile.Y, 3)) return null;
        if (LiquidAtFeet(actor, feet) is int liquid)
            return liquid == Terraria.ID.LiquidID.Water && ClearBody(actor, feet) ? Contact.Water : null;
        return Standable(actor, feet) &&
            LocalTerrain.GroundContact(actor, feet - new Vector2(actor.width / 2f, actor.height)) ? Contact.Ground : null;
    }

    private static int? LiquidAtFeet(Player actor, Vector2 feet)
    {
        Vector2 position = feet - new Vector2(actor.width / 2f, actor.height);
        var flags = (Collision.honey, Collision.shimmer);
        try
        {
            if (Collision.LavaCollision(position, actor.width, actor.height)) return Terraria.ID.LiquidID.Lava;
            if (!Collision.WetCollision(position, actor.width, actor.height)) return null;
            return Collision.shimmer ? Terraria.ID.LiquidID.Shimmer :
                Collision.honey ? Terraria.ID.LiquidID.Honey : Terraria.ID.LiquidID.Water;
        }
        finally { (Collision.honey, Collision.shimmer) = flags; }
    }
}
