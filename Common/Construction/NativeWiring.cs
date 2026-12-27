using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ModLoader;

namespace TerrariaPlayerAgent.Common;

// Native Terraria 1.4.4.9 / tModLoader 2026.10.3.1 wiring, actuator, and mechanism interface.
// Strictly uses real WorldGen.PlaceWire*/KillWire*, PlaceActuator/KillActuator, Wiring.HitSwitchAndSync,
// Wiring.Actuate, and Player.CanDoWireStuffHere — never constructs a fake logic circuit.
internal static class NativeWiring
{
    internal const int MaxCircuitTraceCells = 2048;
    internal const int DefaultSliceBudget = 256;
    internal const int DefaultVerifySliceBudget = 512;

    private static readonly Point[] OrthoDirs = [new(1, 0), new(-1, 0), new(0, 1), new(0, -1)];
    private static long topologyVersion;

    internal static void NotifyTopologyChanged() => topologyVersion++;

    internal readonly record struct CircuitReport(
        int WireTiles,
        WireColor[] Colors,
        List<Point> Lights,
        List<Point> Doors,
        List<Point> Actuators,
        List<Point> Pumps,
        List<Point> Teleporters,
        List<Point> Traps,
        List<Point> Explosives,
        List<Point> UnknownModDevices,
        CircuitInspectionStatus Status = CircuitInspectionStatus.CompleteSafe,
        bool IsComplete = true,
        bool IsInvalidated = false,
        int PendingFrontierCount = 0,
        string? InvalidationReason = null)
    {
        internal bool HasHazardous => WiringPolicy.RequiresHazardAuthorization(
            Traps.Count > 0, Explosives.Count > 0, Teleporters.Count > 0,
            Pumps.Count > 0, UnknownModDevices.Count > 0);
        internal bool HasNonPumpHazard => HasCombatHazard || Teleporters.Count > 0 || UnknownModDevices.Count > 0;
        internal bool HasCombatHazard => Traps.Count > 0 || Explosives.Count > 0;
        internal bool ConfirmedSafe => Status == CircuitInspectionStatus.CompleteSafe && IsComplete && !IsInvalidated && !HasHazardous;
        internal bool ConfirmedNoCombatHazard => IsComplete && !IsInvalidated && !HasCombatHazard;
        internal bool HasUnknownRegion => !IsComplete || IsInvalidated;
    }

    internal readonly record struct WireConnectivityResult(
        WireConnectivityStatus Status,
        int VisitedTiles,
        int PendingFrontier,
        WireColor? MatchedColor = null,
        string? InvalidationReason = null)
    {
        internal bool IsConnected => Status == WireConnectivityStatus.Connected;
        internal bool IsConfirmedDisconnected => Status == WireConnectivityStatus.Disconnected;
        internal bool IsIncomplete => Status == WireConnectivityStatus.Incomplete;
        internal bool IsInvalidated => Status == WireConnectivityStatus.Invalidated;
    }

    private readonly record struct WatchedWireCell(Point Tile, ulong Stamp, ushort NeighborMask);

    private static ulong WireTileStamp(Point p)
    {
        if (!WorldGen.InWorld(p.X, p.Y, 2)) return 0ul;
        Tile t = Main.tile[p.X, p.Y];
        ulong s = t.HasTile ? 1ul + t.TileType : 0ul;
        if (t.HasActuator) s |= 1ul << 20;
        if (t.RedWire) s |= 1ul << 21;
        if (t.BlueWire) s |= 1ul << 22;
        if (t.GreenWire) s |= 1ul << 23;
        if (t.YellowWire) s |= 1ul << 24;
        return s;
    }

    private static ushort NeighborWireMask(Point p)
    {
        ushort mask = 0;
        for (int i = 0; i < 4; i++)
        {
            Point n = new(p.X + OrthoDirs[i].X, p.Y + OrthoDirs[i].Y);
            if (!WorldGen.InWorld(n.X, n.Y, 2)) continue;
            Tile t = Main.tile[n.X, n.Y];
            int bits = (t.RedWire ? 1 : 0) | (t.BlueWire ? 2 : 0) | (t.GreenWire ? 4 : 0) | (t.YellowWire ? 8 : 0);
            mask |= (ushort)(bits << (i * 4));
        }
        return mask;
    }

    private static bool CellChanged(WatchedWireCell w) =>
        WireTileStamp(w.Tile) != w.Stamp || NeighborWireMask(w.Tile) != w.NeighborMask;

    // Stateful, resumable, cancellable incremental BFS circuit inspector.
    // Preserves per-frame compute budgets while supporting arbitrarily large circuits, loops,
    // branches, 4 wire colors, and live modification invalidation.
    internal sealed class CircuitInspector
    {
        private readonly Point start;
        private readonly Rectangle originFootprint;
        private readonly List<WireColor> colors = [];
        private readonly HashSet<Point> visitedTiles = [];
        private readonly HashSet<(Point, WireColor)> visitedState = [];
        private readonly Queue<(Point, WireColor)> queue = [];
        private readonly List<WatchedWireCell> originWatch = [];
        private readonly List<WatchedWireCell> watchedNodes = [];
        private readonly List<Point> lights = [];
        private readonly List<Point> doors = [];
        private readonly List<Point> actuators = [];
        private readonly List<Point> pumps = [];
        private readonly List<Point> teleporters = [];
        private readonly List<Point> traps = [];
        private readonly List<Point> explosives = [];
        private readonly List<Point> unknownMods = [];
        private readonly long startTopologyVersion;
        private int rollingCheckCursor;
        private int verifyCursor;
        private bool verifiedComplete;
        private bool invalidated;
        private string? invalidationReason;
        private bool paused;
        private bool cancelled;

        internal Point Start => start;
        internal bool IsPaused => paused;
        internal bool IsCancelled => cancelled;
        internal bool IsComplete => verifiedComplete && !invalidated && !cancelled;
        internal bool IsInvalidated => invalidated;
        internal int VisitedTileCount => visitedTiles.Count;
        internal int PendingFrontierCount => queue.Count;
        internal int RemainingVerifyCount => Math.Max(0, watchedNodes.Count - verifyCursor);

        internal CircuitInspector(Point start, WireColor? filter = null)
        {
            this.start = start;
            startTopologyVersion = topologyVersion;
            originFootprint = WorldConstruction.ExistingFootprint(start);

            WireColor[] checkColors = filter is WireColor c and (WireColor.Red or WireColor.Blue or WireColor.Green or WireColor.Yellow)
                ? [c]
                : [WireColor.Red, WireColor.Blue, WireColor.Green, WireColor.Yellow];

            foreach (Point pt in WorldConstruction.Cells(originFootprint))
                originWatch.Add(new WatchedWireCell(pt, WireTileStamp(pt), NeighborWireMask(pt)));

            foreach (WireColor wc in checkColors)
            {
                if (WorldConstruction.Cells(originFootprint).Any(pt => HasWire(pt, wc)))
                    colors.Add(wc);
            }

            foreach (Point pt in WorldConstruction.Cells(originFootprint))
            foreach (WireColor wc in colors)
            {
                if (HasWire(pt, wc) && visitedState.Add((pt, wc)))
                    queue.Enqueue((pt, wc));
            }
        }

        internal void Pause() => paused = true;
        internal void Resume() => paused = false;
        internal void Cancel()
        {
            cancelled = true;
            queue.Clear();
        }

        internal CircuitReport Step(int stateBudget = DefaultSliceBudget, int verifyBudget = DefaultVerifySliceBudget)
        {
            if (cancelled)
                return BuildReport(CircuitInspectionStatus.Invalidated, isComplete: false, "电路检查已取消");
            if (invalidated)
                return BuildReport(CircuitInspectionStatus.Invalidated, isComplete: false, invalidationReason);
            if (paused)
                return CurrentReport();

            if (!CheckLiveIntegrity(rollingLimit: 64))
                return BuildReport(CircuitInspectionStatus.Invalidated, isComplete: false, invalidationReason);

            int budget = Math.Max(1, stateBudget);
            int processed = 0;
            while (queue.Count > 0 && processed < budget)
            {
                var (cur, wc) = queue.Dequeue();
                processed++;
                if (visitedTiles.Add(cur))
                {
                    watchedNodes.Add(new WatchedWireCell(cur, WireTileStamp(cur), NeighborWireMask(cur)));
                    Tile t = Main.tile[cur.X, cur.Y];
                    if (t.HasActuator) actuators.Add(cur);
                    if (t.HasTile)
                    {
                        ushort type = t.TileType;
                        if (IsLightDevice(type)) lights.Add(cur);
                        else if (IsDoorLikeDevice(type)) doors.Add(cur);
                        else if (IsPumpDevice(type)) pumps.Add(cur);
                        else if (type == TileID.Teleporter) teleporters.Add(cur);
                        else if (IsTrapDevice(type)) traps.Add(cur);
                        else if (IsExplosiveDevice(type)) explosives.Add(cur);
                        else if (type >= TileID.Count && !originFootprint.Contains(cur) &&
                            TileLoader.GetTile(type) != null)
                            unknownMods.Add(cur);
                    }
                }
                foreach (Point d in OrthoDirs)
                {
                    Point next = new(cur.X + d.X, cur.Y + d.Y);
                    if (!WorldGen.InWorld(next.X, next.Y, 2)) continue;
                    if (HasWire(next, wc) && visitedState.Add((next, wc)))
                        queue.Enqueue((next, wc));
                }
            }

            // Once BFS frontier empties, run budgeted full consistency verification before confirming CompleteSafe.
            if (queue.Count == 0 && !verifiedComplete)
            {
                int vBudget = Math.Max(1, verifyBudget);
                int checkedCount = 0;
                while (verifyCursor < watchedNodes.Count && checkedCount < vBudget)
                {
                    if (CellChanged(watchedNodes[verifyCursor]))
                    {
                        MarkInvalidated($"已扫描图格 ({watchedNodes[verifyCursor].Tile.X},{watchedNodes[verifyCursor].Tile.Y}) 的线路或装置状态已变化");
                        return BuildReport(CircuitInspectionStatus.Invalidated, isComplete: false, invalidationReason);
                    }
                    verifyCursor++;
                    checkedCount++;
                }
                if (verifyCursor >= watchedNodes.Count)
                {
                    if (!CheckOriginUnchanged())
                        return BuildReport(CircuitInspectionStatus.Invalidated, isComplete: false, invalidationReason);
                    verifiedComplete = true;
                }
            }

            return CurrentReport();
        }

        // Full synchronous snapshot check right before native mechanism triggering.
        internal bool ValidateSnapshot()
        {
            if (cancelled || invalidated) return false;
            if (topologyVersion != startTopologyVersion)
            {
                MarkInvalidated("检测到电路拓扑变更");
                return false;
            }
            if (!CheckOriginUnchanged()) return false;
            foreach (WatchedWireCell w in watchedNodes)
            {
                if (CellChanged(w))
                {
                    MarkInvalidated($"图格 ({w.Tile.X},{w.Tile.Y}) 线路或装置已修改");
                    return false;
                }
            }
            return true;
        }

        internal CircuitReport CurrentReport()
        {
            if (invalidated || cancelled)
                return BuildReport(CircuitInspectionStatus.Invalidated, isComplete: false, invalidationReason ?? "电路检查已失效或取消");
            bool hasHazard = WiringPolicy.RequiresHazardAuthorization(
                traps.Count > 0, explosives.Count > 0, teleporters.Count > 0,
                pumps.Count > 0, unknownMods.Count > 0);
            if (!verifiedComplete)
                return BuildReport(hasHazard ? CircuitInspectionStatus.HazardFound : CircuitInspectionStatus.Incomplete,
                    isComplete: false, null);
            return BuildReport(hasHazard ? CircuitInspectionStatus.HazardFound : CircuitInspectionStatus.CompleteSafe,
                isComplete: true, null);
        }

        private bool CheckLiveIntegrity(int rollingLimit)
        {
            if (topologyVersion != startTopologyVersion)
            {
                MarkInvalidated("检查期间发生电路布线或拆线变更");
                return false;
            }
            if (!CheckOriginUnchanged()) return false;
            int checks = Math.Min(rollingLimit, watchedNodes.Count);
            for (int i = 0; i < checks; i++)
            {
                if (rollingCheckCursor >= watchedNodes.Count) rollingCheckCursor = 0;
                WatchedWireCell w = watchedNodes[rollingCheckCursor++];
                if (CellChanged(w))
                {
                    MarkInvalidated($"检查期间电路在 ({w.Tile.X},{w.Tile.Y}) 发生修改");
                    return false;
                }
            }
            return true;
        }

        private bool CheckOriginUnchanged()
        {
            foreach (WatchedWireCell w in originWatch)
            {
                if (CellChanged(w))
                {
                    MarkInvalidated($"触发起点 ({w.Tile.X},{w.Tile.Y}) 的机关或线路已变化");
                    return false;
                }
            }
            return true;
        }

        private void MarkInvalidated(string reason)
        {
            invalidated = true;
            invalidationReason = reason;
            verifiedComplete = false;
            queue.Clear();
        }

        private CircuitReport BuildReport(CircuitInspectionStatus status, bool isComplete, string? reason) =>
            new(visitedTiles.Count, colors.ToArray(),
                [.. lights], [.. doors], [.. actuators], [.. pumps],
                [.. teleporters], [.. traps], [.. explosives], [.. unknownMods],
                Status: status, IsComplete: isComplete,
                IsInvalidated: status == CircuitInspectionStatus.Invalidated,
                PendingFrontierCount: queue.Count + (queue.Count == 0 && !isComplete ? RemainingVerifyCount : 0),
                InvalidationReason: reason);
    }

    // Stateful, resumable wire connectivity checker that never reports budget exhaustion as "disconnected".
    internal sealed class WireConnectivitySession
    {
        private readonly Rectangle footA;
        private readonly Rectangle footB;
        private readonly HashSet<Point> visitedTiles = [];
        private readonly HashSet<(Point, WireColor)> visitedState = [];
        private readonly Queue<(Point, WireColor)> queue = [];
        private readonly List<WatchedWireCell> originWatch = [];
        private readonly List<WatchedWireCell> watchedNodes = [];
        private readonly long startTopologyVersion;
        private int rollingCheckCursor;
        private int verifyCursor;
        private bool connected;
        private WireColor? matchedColor;
        private bool verifiedDisconnected;
        private bool invalidated;
        private string? invalidationReason;
        private bool paused;
        private bool cancelled;

        internal bool IsPaused => paused;
        internal bool IsCancelled => cancelled;
        internal int VisitedTileCount => visitedTiles.Count;
        internal int PendingFrontierCount => queue.Count;

        internal WireConnectivitySession(Point a, Point b, WireColor? color = null)
        {
            startTopologyVersion = topologyVersion;
            footA = WorldConstruction.ExistingFootprint(a);
            footB = WorldConstruction.ExistingFootprint(b);

            WireColor[] checkColors = color is WireColor c and (WireColor.Red or WireColor.Blue or WireColor.Green or WireColor.Yellow)
                ? [c]
                : [WireColor.Red, WireColor.Blue, WireColor.Green, WireColor.Yellow];

            foreach (Point pt in WorldConstruction.Cells(footA))
                originWatch.Add(new WatchedWireCell(pt, WireTileStamp(pt), NeighborWireMask(pt)));

            foreach (Point pt in WorldConstruction.Cells(footA))
            foreach (WireColor wc in checkColors)
            {
                if (HasWire(pt, wc) && visitedState.Add((pt, wc)))
                    queue.Enqueue((pt, wc));
            }
        }

        internal void Pause() => paused = true;
        internal void Resume() => paused = false;
        internal void Cancel() { cancelled = true; queue.Clear(); }

        internal WireConnectivityResult Step(int stateBudget = DefaultSliceBudget, int verifyBudget = DefaultVerifySliceBudget)
        {
            if (cancelled)
                return new(WireConnectivityStatus.Invalidated, visitedTiles.Count, 0, null, "连通性检查已取消");
            if (invalidated)
                return new(WireConnectivityStatus.Invalidated, visitedTiles.Count, 0, null, invalidationReason);
            if (connected)
                return new(WireConnectivityStatus.Connected, visitedTiles.Count, 0, matchedColor);
            if (verifiedDisconnected)
                return new(WireConnectivityStatus.Disconnected, visitedTiles.Count, 0);
            if (paused)
                return new(WireConnectivityStatus.Incomplete, visitedTiles.Count, queue.Count);

            if (!CheckLiveIntegrity(64))
                return new(WireConnectivityStatus.Invalidated, visitedTiles.Count, 0, null, invalidationReason);

            int budget = Math.Max(1, stateBudget);
            int processed = 0;
            while (queue.Count > 0 && processed < budget)
            {
                var (cur, wc) = queue.Dequeue();
                processed++;
                if (visitedTiles.Add(cur))
                    watchedNodes.Add(new WatchedWireCell(cur, WireTileStamp(cur), NeighborWireMask(cur)));
                if (footB.Contains(cur))
                {
                    if (!CheckOriginUnchanged())
                        return new(WireConnectivityStatus.Invalidated, visitedTiles.Count, 0, null, invalidationReason);
                    connected = true;
                    matchedColor = wc;
                    queue.Clear();
                    return new(WireConnectivityStatus.Connected, visitedTiles.Count, 0, wc);
                }
                foreach (Point d in OrthoDirs)
                {
                    Point next = new(cur.X + d.X, cur.Y + d.Y);
                    if (WorldGen.InWorld(next.X, next.Y, 2) && HasWire(next, wc) && visitedState.Add((next, wc)))
                        queue.Enqueue((next, wc));
                }
            }

            if (queue.Count == 0)
            {
                int vBudget = Math.Max(1, verifyBudget);
                int checkedCount = 0;
                while (verifyCursor < watchedNodes.Count && checkedCount < vBudget)
                {
                    if (CellChanged(watchedNodes[verifyCursor]))
                    {
                        MarkInvalidated($"连通性检查期间 ({watchedNodes[verifyCursor].Tile.X},{watchedNodes[verifyCursor].Tile.Y}) 发生线路修改");
                        return new(WireConnectivityStatus.Invalidated, visitedTiles.Count, 0, null, invalidationReason);
                    }
                    verifyCursor++;
                    checkedCount++;
                }
                if (verifyCursor >= watchedNodes.Count)
                {
                    if (!CheckOriginUnchanged())
                        return new(WireConnectivityStatus.Invalidated, visitedTiles.Count, 0, null, invalidationReason);
                    verifiedDisconnected = true;
                    return new(WireConnectivityStatus.Disconnected, visitedTiles.Count, 0);
                }
                return new(WireConnectivityStatus.Incomplete, visitedTiles.Count, watchedNodes.Count - verifyCursor);
            }

            return new(WireConnectivityStatus.Incomplete, visitedTiles.Count, queue.Count);
        }

        private bool CheckLiveIntegrity(int rollingLimit)
        {
            if (topologyVersion != startTopologyVersion)
            {
                MarkInvalidated("连通性检查期间发生电路变更");
                return false;
            }
            if (!CheckOriginUnchanged()) return false;
            int checks = Math.Min(rollingLimit, watchedNodes.Count);
            for (int i = 0; i < checks; i++)
            {
                if (rollingCheckCursor >= watchedNodes.Count) rollingCheckCursor = 0;
                WatchedWireCell w = watchedNodes[rollingCheckCursor++];
                if (CellChanged(w))
                {
                    MarkInvalidated($"连通性检查期间 ({w.Tile.X},{w.Tile.Y}) 状态变更");
                    return false;
                }
            }
            return true;
        }

        private bool CheckOriginUnchanged()
        {
            foreach (WatchedWireCell w in originWatch)
            {
                if (CellChanged(w))
                {
                    MarkInvalidated($"起点 ({w.Tile.X},{w.Tile.Y}) 线路状态变更");
                    return false;
                }
            }
            return true;
        }

        private void MarkInvalidated(string reason)
        {
            invalidated = true;
            invalidationReason = reason;
            queue.Clear();
        }
    }

    internal readonly record struct WireActionResult(
        string Status,
        string Reason,
        bool Changed = false,
        int WireConsumed = 0,
        int ActuatorConsumed = 0,
        int AffectedDevices = 0,
        bool Teleported = false);

    internal static bool HasWire(Point p, WireColor color)
    {
        if (!WorldGen.InWorld(p.X, p.Y, 2)) return false;
        Tile t = Main.tile[p.X, p.Y];
        return color switch
        {
            WireColor.Red => t.RedWire,
            WireColor.Blue => t.BlueWire,
            WireColor.Green => t.GreenWire,
            WireColor.Yellow => t.YellowWire,
            WireColor.Any => t.RedWire || t.BlueWire || t.GreenWire || t.YellowWire,
            _ => false
        };
    }

    internal static bool HasActuator(Point p) => WorldGen.InWorld(p.X, p.Y, 2) && Main.tile[p.X, p.Y].HasActuator;
    internal static bool IsActuated(Point p) => WorldGen.InWorld(p.X, p.Y, 2) && Main.tile[p.X, p.Y].IsActuated;

    internal static bool CanDoWireStuffHere(Player actor, Point p) =>
        WorldGen.InWorld(p.X, p.Y, 3) && actor.CanDoWireStuffHere(p.X, p.Y);

    internal static bool IsMulticolorTool(Item item) => !item.IsAir && !item.favorited &&
        item.type is ItemID.MulticolorWrench or ItemID.WireKite;

    internal static bool MatchesPlacementTool(Item item, WireColor color)
    {
        if (item.IsAir || item.favorited) return false;
        if (IsMulticolorTool(item)) return true;
        return color switch
        {
            WireColor.Red => item.type == ItemID.Wrench,
            WireColor.Blue => item.type == ItemID.BlueWrench,
            WireColor.Green => item.type == ItemID.GreenWrench,
            WireColor.Yellow => item.type == ItemID.YellowWrench,
            WireColor.Any => item.type is ItemID.Wrench or ItemID.BlueWrench or ItemID.GreenWrench or ItemID.YellowWrench,
            _ => false
        };
    }

    internal static bool MatchesCutterTool(Item item) => !item.IsAir && !item.favorited &&
        item.type is ItemID.WireCutter or ItemID.WireKite or ItemID.MulticolorWrench;

    internal static int FindPlacementTool(Player actor, WireColor color)
    {
        // Prefer The Grand Design / Multicolor Wrench if already selected or present; otherwise exact color wrench.
        if (actor.selectedItem is >= 0 and < WorldChest.InventorySlots &&
            MatchesPlacementTool(actor.HeldItem, color))
            return actor.selectedItem;
        int fallback = -1;
        for (int i = 0; i < WorldChest.InventorySlots; i++)
        {
            Item item = actor.inventory[i];
            if (!MatchesPlacementTool(item, color)) continue;
            if (!IsMulticolorTool(item)) return i;
            if (fallback < 0) fallback = i;
        }
        return fallback;
    }

    internal static WireColor InferAvailableColor(Player actor)
    {
        if (FindPlacementTool(actor, WireColor.Red) >= 0) return WireColor.Red;
        if (FindPlacementTool(actor, WireColor.Blue) >= 0) return WireColor.Blue;
        if (FindPlacementTool(actor, WireColor.Green) >= 0) return WireColor.Green;
        if (FindPlacementTool(actor, WireColor.Yellow) >= 0) return WireColor.Yellow;
        return WireColor.Red;
    }

    internal static int FindCutterTool(Player actor)
    {
        if (actor.selectedItem is >= 0 and < WorldChest.InventorySlots && MatchesCutterTool(actor.HeldItem))
            return actor.selectedItem;
        int fallback = -1;
        for (int i = 0; i < WorldChest.InventorySlots; i++)
        {
            Item item = actor.inventory[i];
            if (!MatchesCutterTool(item)) continue;
            if (item.type == ItemID.WireCutter) return i;
            if (fallback < 0) fallback = i;
        }
        return fallback;
    }

    internal static int FindWireSlot(Player actor)
    {
        for (int i = 0; i < WorldChest.InventorySlots; i++)
            if (WorldChest.Available(actor.inventory[i]) && actor.inventory[i].type == ItemID.Wire)
                return i;
        return -1;
    }

    internal static int CountWire(Player actor) =>
        actor.inventory.Take(WorldChest.InventorySlots).Where(i => WorldChest.Available(i) && i.type == ItemID.Wire).Sum(i => i.stack);

    internal static int FindActuatorSlot(Player actor)
    {
        for (int i = 0; i < WorldChest.InventorySlots; i++)
            if (WorldChest.Available(actor.inventory[i]) && actor.inventory[i].type == ItemID.Actuator)
                return i;
        return -1;
    }

    internal static int CountActuators(Player actor) =>
        actor.inventory.Take(WorldChest.InventorySlots).Where(i => WorldChest.Available(i) && i.type == ItemID.Actuator).Sum(i => i.stack);

    internal static int FindActuationRodSlot(Player actor)
    {
        for (int i = 0; i < WorldChest.InventorySlots; i++)
            if (WorldChest.Available(actor.inventory[i]) && actor.inventory[i].type == ItemID.ActuationRod)
                return i;
        return -1;
    }

    internal static bool InWireReach(Player actor, Item tool, Point p)
    {
        // Grand Design (WireKite) in Terraria has extended wiring range, but we still require reasonable server reach
        // (native item range for wrenches/cutters/actuators, and bounded reach for WireKite).
        if (tool.type == ItemID.WireKite)
            return WorldGen.InWorld(p.X, p.Y, 3) && actor.WithinRange(p.ToWorldCoordinates(), 320f);
        return NativeMining.InItemRange(actor, tool, p.X, p.Y);
    }

    internal static string DescribeStatus(Player actor)
    {
        var tools = new List<string>();
        if (FindPlacementTool(actor, WireColor.Red) >= 0) tools.Add("红线工具");
        if (FindPlacementTool(actor, WireColor.Blue) >= 0) tools.Add("蓝线工具");
        if (FindPlacementTool(actor, WireColor.Green) >= 0) tools.Add("绿线工具");
        if (FindPlacementTool(actor, WireColor.Yellow) >= 0) tools.Add("黄线工具");
        if (FindCutterTool(actor) >= 0) tools.Add("拆线工具");
        if (FindActuationRodSlot(actor) >= 0) tools.Add("致动魔杖");
        int wires = CountWire(actor);
        int actuators = CountActuators(actor);
        string toolDesc = tools.Count > 0 ? string.Join("、", tools) : "无";
        return $"[TPA] 电路工具：{toolDesc}；电线库存：{wires}；制动器库存：{actuators}。";
    }

    internal static WireActionResult PlaceWire(Player actor, Point p, WireColor color, int toolSlot, Func<bool> owns)
    {
        if (color is not (WireColor.Red or WireColor.Blue or WireColor.Green or WireColor.Yellow))
            return new("failed", "请指定具体的电线颜色（红/蓝/绿/黄）");
        if (!CanDoWireStuffHere(actor, p))
            return new("failed", "目标位置受世界规则保护（例如击败石巨人前的神庙区域），无法布线");
        if (HasWire(p, color))
            return new("succeeded", $"({p.X},{p.Y}) 已有{WiringPolicy.ColorName(color)}，跳过重复布线", Changed: false);

        Item tool = actor.inventory[toolSlot];
        if (!MatchesPlacementTool(tool, color))
            return new("failed", $"缺少可放置{WiringPolicy.ColorName(color)}的扳手或综合布线工具");
        if (!InWireReach(actor, tool, p))
            return new("failed", "目标超出布线工具操作距离");

        int wireSlot = FindWireSlot(actor);
        if (wireSlot < 0) return new("failed", "背包缺少未收藏的电线材料");
        Item wireItem = actor.inventory[wireSlot];
        int beforeStack = wireItem.stack;
        if (!ItemLoader.ConsumeItem(wireItem, actor))
            return new("failed", "物品消耗规则拒绝消耗电线");
        if (!owns() || !ReferenceEquals(actor.inventory[wireSlot], wireItem) || wireItem.stack != beforeStack)
            return new("cancelled", "提交前授权或电线库存已变化");

        bool placed = color switch
        {
            WireColor.Red => WorldGen.PlaceWire(p.X, p.Y),
            WireColor.Blue => WorldGen.PlaceWire2(p.X, p.Y),
            WireColor.Green => WorldGen.PlaceWire3(p.X, p.Y),
            WireColor.Yellow => WorldGen.PlaceWire4(p.X, p.Y),
            _ => false
        };
        if (!placed || !HasWire(p, color))
            return new("failed", "原生布线调用未产生电线变化");

        if (--wireItem.stack <= 0) wireItem.TurnToAir();
        NotifyTopologyChanged();
        NetMessage.SendTileSquare(-1, p.X, p.Y, 1);
        return new("succeeded", $"已放置{WiringPolicy.ColorName(color)}", Changed: true, WireConsumed: 1);
    }

    internal static WireActionResult RemoveWire(Player actor, Point p, WireColor color, int toolSlot, Func<bool> owns)
    {
        if (!CanDoWireStuffHere(actor, p))
            return new("failed", "目标位置受世界规则保护，无法拆线");
        if (!HasWire(p, color))
            return new("succeeded", $"({p.X},{p.Y}) 没有目标电线，跳过", Changed: false);

        Item tool = actor.inventory[toolSlot];
        if (!MatchesCutterTool(tool))
            return new("failed", "缺少钢丝钳或综合拆线工具");
        if (!InWireReach(actor, tool, p))
            return new("failed", "目标超出拆线工具操作距离");
        if (!owns()) return new("cancelled", "拆线前授权已失效");

        bool removed = false;
        if (color == WireColor.Any)
        {
            if (WorldGen.KillWire4(p.X, p.Y)) removed = true;
            if (WorldGen.KillWire3(p.X, p.Y)) removed = true;
            if (WorldGen.KillWire2(p.X, p.Y)) removed = true;
            if (WorldGen.KillWire(p.X, p.Y)) removed = true;
        }
        else
        {
            removed = color switch
            {
                WireColor.Red => WorldGen.KillWire(p.X, p.Y),
                WireColor.Blue => WorldGen.KillWire2(p.X, p.Y),
                WireColor.Green => WorldGen.KillWire3(p.X, p.Y),
                WireColor.Yellow => WorldGen.KillWire4(p.X, p.Y),
                _ => false
            };
        }
        if (!removed)
            return new("failed", "原生拆线调用未移除目标电线");

        NotifyTopologyChanged();
        NetMessage.SendTileSquare(-1, p.X, p.Y, 1);
        return new("succeeded", $"已拆除{WiringPolicy.ColorName(color)}", Changed: true);
    }

    internal static WireActionResult PlaceActuator(Player actor, Point p, int actuatorSlot, Func<bool> owns)
    {
        if (!CanDoWireStuffHere(actor, p))
            return new("failed", "目标位置受世界规则保护，无法放置制动器");
        if (HasActuator(p))
            return new("succeeded", $"({p.X},{p.Y}) 已有制动器，跳过", Changed: false);
        Tile tile = Main.tile[p.X, p.Y];
        if (!tile.HasTile)
            return new("failed", "制动器需要放置在已有方块图格上");

        Item item = actor.inventory[actuatorSlot];
        if (!WorldChest.Available(item) || item.type != ItemID.Actuator)
            return new("failed", "背包缺少未收藏的制动器");
        if (!NativeMining.InItemRange(actor, item, p.X, p.Y))
            return new("failed", "目标超出制动器操作距离");
        int beforeStack = item.stack;
        if (!ItemLoader.ConsumeItem(item, actor))
            return new("failed", "物品消耗规则拒绝消耗制动器");
        if (!owns() || !ReferenceEquals(actor.inventory[actuatorSlot], item) || item.stack != beforeStack)
            return new("cancelled", "提交前授权或制动器库存已变化");

        bool placed = WorldGen.PlaceActuator(p.X, p.Y);
        if (!placed || !HasActuator(p))
            return new("failed", "原生制动器放置未生效");
        if (--item.stack <= 0) item.TurnToAir();
        NotifyTopologyChanged();
        NetMessage.SendTileSquare(-1, p.X, p.Y, 1);
        return new("succeeded", "已放置制动器", Changed: true, ActuatorConsumed: 1);
    }

    internal static WireActionResult RemoveActuator(Player actor, Point p, int toolSlot, Func<bool> owns)
    {
        if (!CanDoWireStuffHere(actor, p))
            return new("failed", "目标位置受世界规则保护，无法拆除制动器");
        if (!HasActuator(p))
            return new("succeeded", $"({p.X},{p.Y}) 没有制动器，跳过", Changed: false);

        Item tool = actor.inventory[toolSlot];
        if (!MatchesCutterTool(tool))
            return new("failed", "缺少钢丝钳或综合拆线工具");
        if (!InWireReach(actor, tool, p))
            return new("failed", "目标超出拆线工具操作距离");
        if (!owns()) return new("cancelled", "拆除制动器前授权已失效");

        bool removed = WorldGen.KillActuator(p.X, p.Y);
        if (!removed || HasActuator(p))
            return new("failed", "原生制动器拆除未生效");
        NotifyTopologyChanged();
        NetMessage.SendTileSquare(-1, p.X, p.Y, 1);
        return new("succeeded", "已拆除制动器", Changed: true);
    }

    internal static WireActionResult ToggleActuator(Player actor, Point p, int rodSlot, Func<bool> owns)
    {
        if (!CanDoWireStuffHere(actor, p))
            return new("failed", "目标位置受世界规则保护");
        if (!HasActuator(p) && !Main.tile[p.X, p.Y].HasTile)
            return new("failed", "目标没有可虚化的方块");
        Item rod = actor.inventory[rodSlot];
        if (!WorldChest.Available(rod) || rod.type != ItemID.ActuationRod)
            return new("failed", "背包缺少致动魔杖");
        if (!NativeMining.InItemRange(actor, rod, p.X, p.Y))
            return new("failed", "目标超出致动魔杖操作距离");
        if (!owns()) return new("cancelled", "授权已失效");

        bool before = Main.tile[p.X, p.Y].IsActuated;
        bool ok = Wiring.Actuate(p.X, p.Y);
        bool after = Main.tile[p.X, p.Y].IsActuated;
        if (!ok && before == after)
            return new("failed", "原生致动调用未改变方块状态");
        NetMessage.SendTileSquare(-1, p.X, p.Y, 1);
        return new("succeeded", after ? "已虚化目标方块" : "已恢复目标方块为实心", Changed: true, AffectedDevices: 1);
    }

    internal static bool IsTriggerableMechanism(Point p)
    {
        if (!WorldGen.InWorld(p.X, p.Y, 2)) return false;
        Tile t = Main.tile[p.X, p.Y];
        if (!t.HasTile) return false;
        return t.TileType is TileID.Switches or TileID.Lever or TileID.PressurePlates or TileID.WeightedPressurePlate
            or TileID.ProjectilePressurePad or TileID.Timers or TileID.Detonator
            || t.TileType >= TileID.Count && TileLoader.GetTile(t.TileType) != null;
    }

    internal static bool IsLightDevice(ushort type) =>
        type is TileID.Torches or TileID.Lamps or TileID.HangingLanterns or TileID.Chandeliers
            or TileID.Candles or TileID.Candelabras or TileID.Campfire or TileID.Fireplace or TileID.Lampposts
            or TileID.WaterCandle or TileID.PeaceCandle or TileID.ShadowCandle or TileID.ChineseLanterns
            or TileID.SkullLanterns or TileID.Jackolanterns or TileID.DiscoBall;

    internal static bool IsDoorLikeDevice(ushort type) =>
        type is TileID.ClosedDoor or TileID.OpenDoor or TileID.TrapdoorClosed or TileID.TrapdoorOpen
            or TileID.TallGateClosed or TileID.TallGateOpen;

    internal static bool IsTrapDevice(ushort type) =>
        type is TileID.Traps or TileID.GeyserTrap or TileID.Boulder or TileID.RollingCactus;

    internal static bool IsExplosiveDevice(ushort type) =>
        type is TileID.Explosives or TileID.LandMine or TileID.Detonator;

    internal static bool IsPumpDevice(ushort type) =>
        type is TileID.InletPump or TileID.OutletPump;

    // Single-shot bounded inspection sharing the exact same CircuitInspector engine.
    // Explicitly reports Incomplete when maxCells is reached with frontier remaining — never assumes safe.
    internal static CircuitReport InspectCircuit(Point start, WireColor? filter = null, int maxCells = MaxCircuitTraceCells)
    {
        var inspector = new CircuitInspector(start, filter);
        return inspector.Step(stateBudget: Math.Max(1, maxCells), verifyBudget: int.MaxValue);
    }

    // Single-shot bounded connectivity check sharing WireConnectivitySession.
    // Never reports budget exhaustion as Disconnected.
    internal static WireConnectivityResult AreConnectedByWire(Point a, Point b, WireColor? color = null, int maxCells = MaxCircuitTraceCells)
    {
        var session = new WireConnectivitySession(a, b, color);
        return session.Step(stateBudget: Math.Max(1, maxCells), verifyBudget: int.MaxValue);
    }

    internal static string DescribeHazards(CircuitReport circuit)
    {
        var hazards = new List<string>();
        if (circuit.Traps.Count > 0) hazards.Add($"陷阱×{circuit.Traps.Count}");
        if (circuit.Explosives.Count > 0) hazards.Add($"炸药×{circuit.Explosives.Count}");
        if (circuit.Teleporters.Count > 0) hazards.Add($"传送装置×{circuit.Teleporters.Count}");
        if (circuit.Pumps.Count > 0) hazards.Add($"水泵×{circuit.Pumps.Count}");
        if (circuit.UnknownModDevices.Count > 0) hazards.Add($"第三方模组机关×{circuit.UnknownModDevices.Count}");
        return string.Join("、", hazards);
    }

    internal static WireActionResult TriggerMechanism(Player actor, Point p, bool allowHazardous, bool allowCombat,
        Func<bool> owns, CircuitReport? preVerifiedReport = null, CircuitInspector? preVerifiedInspector = null)
    {
        if (!WorldGen.InWorld(p.X, p.Y, 3) || !IsTriggerableMechanism(p))
            return new("failed", "目标位置没有可触发的开关、拉杆、压力板或机关触发器");
        if (!actor.IsInTileInteractionRange(p.X, p.Y, TileReachCheckSettings.Simple))
            return new("failed", "目标超出原生交互距离");

        CircuitReport circuit;
        if (preVerifiedInspector != null)
        {
            if (preVerifiedInspector.Start != p || !preVerifiedInspector.ValidateSnapshot())
                return new("failed", "电路状态已发生变化，原有检测结果已失效，请重新检查后再触发");
            circuit = preVerifiedInspector.CurrentReport();
        }
        else if (preVerifiedReport is { } pre)
        {
            circuit = pre;
        }
        else
        {
            circuit = InspectCircuit(p);
        }

        MechanismTriggerDecision decision = WiringPolicy.EvaluateMechanismTrigger(
            circuit.Status, circuit.IsComplete, circuit.HasCombatHazard, circuit.HasHazardous,
            allowHazardous, allowCombat, canContinueInspection: false);

        switch (decision)
        {
            case MechanismTriggerDecision.DenyCombatRestriction:
                return new("failed", "当前角色处于禁攻或后勤模式，不允许触发连接陷阱或炸药的电路");
            case MechanismTriggerDecision.DenyIncompleteLogistics:
                return new("failed", $"该电路规模较大（已查 {circuit.WireTiles} 格，仍有 {circuit.PendingFrontierCount} 处未检查），检查尚未完成；后勤或禁攻模式下不能将未检查完的电路视为安全电路");
            case MechanismTriggerDecision.DenyInvalidated:
                return new("failed", $"电路检查结果已失效（{circuit.InvalidationReason ?? "电路状态已变化"}），请重新检查");
            case MechanismTriggerDecision.RequireConfirmation:
                if (circuit.HasHazardous)
                    return new("failed", $"该电路连接了带明显副作用的装置（{DescribeHazards(circuit)}），请在指令中明确授权触发（如追加「授权触发」或「启动机关」）");
                return new("failed", $"该电路检查尚未完成（已查 {circuit.WireTiles} 格，仍有 {circuit.PendingFrontierCount} 处待查），风险未知；请通过增量检查完成扫描或在确认安全后明确授权触发");
            case MechanismTriggerDecision.AllowTrigger:
                break;
            default:
                return new("failed", "电路检查尚未完成，无法确认触发安全性");
        }

        if (!owns()) return new("cancelled", "触发机关前授权已失效");

        // Snapshot connected cells & actor position before triggering real native Wiring.HitSwitchAndSync.
        var watched = new List<Point> { p };
        watched.AddRange(circuit.Lights.Take(32));
        watched.AddRange(circuit.Doors.Take(32));
        watched.AddRange(circuit.Actuators.Take(64));
        watched.AddRange(circuit.Pumps.Take(16));
        watched.AddRange(circuit.UnknownModDevices.Take(16));
        var beforeCells = watched.Distinct().ToDictionary(pt => pt, pt => (
            Cell: WorldConstruction.Read(pt),
            Liquid: Main.tile[pt.X, pt.Y].LiquidAmount,
            LiquidType: Main.tile[pt.X, pt.Y].LiquidType));
        Vector2 actorPosBefore = actor.position;

        Wiring.SetCurrentUser(actor.whoAmI);
        try
        {
            Wiring.HitSwitchAndSync(p.X, p.Y);
        }
        finally
        {
            Wiring.SetCurrentUser(-1);
        }

        int changedCount = 0;
        foreach (var (pt, snap) in beforeCells)
        {
            var nowCell = WorldConstruction.Read(pt);
            Tile nowTile = Main.tile[pt.X, pt.Y];
            if (nowCell != snap.Cell || nowTile.LiquidAmount != snap.Liquid || nowTile.LiquidType != snap.LiquidType)
            {
                changedCount++;
                NetMessage.SendTileSquare(-1, pt.X - 1, pt.Y - 1, 3, 3);
            }
        }
        bool teleported = Vector2.DistanceSquared(actor.position, actorPosBefore) > 32f * 32f;
        if (teleported)
        {
            if (Main.netMode == NetmodeID.Server) NativeFishing.RefreshServerBiomes(actor);
            else actor.UpdateBiomes();
            ModContent.GetInstance<DemoPlayerSystem>()?.Stop();
        }
        bool anyChange = changedCount > 0 || teleported || circuit.WireTiles > 0;
        string incompleteNote = !circuit.IsComplete ? "（在明确授权下触发了未完全扫描电路）" : "";
        string summary = teleported ? $"已触发电路并完成原生传送{incompleteNote}" :
            changedCount > 0 ? $"已通过原生电路触发，确认 {changedCount} 处图格/装置状态变化{incompleteNote}" :
            circuit.WireTiles > 0 ? $"已按原生机制触发开关并激活相连电路{incompleteNote}" : "已切换开关状态（未连接电线）";
        return new(anyChange ? "succeeded" : "failed", summary, Changed: anyChange, AffectedDevices: changedCount, Teleported: teleported);
    }

    // Finds a nearby device matching a hint ("light", "door", "switch", "lever", "pump", "teleporter") around an anchor.
    internal static Point? FindNearbyDevice(Point anchor, string hint, int radiusX = 16, int radiusY = 10, Point? exclude = null)
    {
        Point? best = null;
        int bestDist = int.MaxValue;
        for (int x = anchor.X - radiusX; x <= anchor.X + radiusX; x++)
        for (int y = anchor.Y - radiusY; y <= anchor.Y + radiusY; y++)
        {
            if (!WorldGen.InWorld(x, y, 3)) continue;
            var pt = new Point(x, y);
            if (exclude.HasValue && WorldConstruction.ExistingFootprint(exclude.Value).Contains(pt)) continue;
            Tile t = Main.tile[x, y];
            if (!t.HasTile) continue;
            bool match = hint switch
            {
                "light" => IsLightDevice(t.TileType),
                "door" => IsDoorLikeDevice(t.TileType),
                "switch" => t.TileType is TileID.Switches or TileID.Lever or TileID.PressurePlates or TileID.WeightedPressurePlate or TileID.Timers,
                "lever" => t.TileType == TileID.Lever,
                "plate" => t.TileType is TileID.PressurePlates or TileID.WeightedPressurePlate,
                "pump" => IsPumpDevice(t.TileType),
                "inlet_pump" => t.TileType == TileID.InletPump,
                "outlet_pump" => t.TileType == TileID.OutletPump,
                "teleporter" => t.TileType == TileID.Teleporter,
                "trap" => IsTrapDevice(t.TileType),
                _ => false
            };
            if (!match) continue;
            int d = Math.Abs(x - anchor.X) + Math.Abs(y - anchor.Y);
            if (d < bestDist) { bestDist = d; best = pt; }
        }
        return best;
    }
}
