using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ModLoader;

namespace TerrariaPlayerAgent.Common;

internal sealed class WoodCollection(string id, Player actor, int requested, SurfaceMining? miningArea = null)
{
    internal sealed record Result(string id, int resource, int requested, int acquired, string status, string reason, ulong? deadlineTick)
    {
        public bool accepted => started;
        public bool started => status != "rejected";
        public bool committed => acquired > 0;
    }

    internal const int MaxTicks = 7200;
    private const int ClearTicks = 90;
    private enum Phase { Search, Approach, Chop, Pickup }
    private const int SearchRadius = 24; // tiles from the current actor
    private const int TaskRadius = SearchRadius * 2;
    private readonly float originX = actor.Center.X;
    private readonly ulong deadline = Main.GameUpdateCount + MaxTicks;
    private readonly HashSet<Point> visited = new();
    private readonly HashSet<Point> retried = new();
    private readonly TerrainRoute route = new();
    private readonly Dictionary<Item, (int Stack, int Own)> drops = new(ReferenceEqualityComparer.Instance);
    private readonly List<object> events = new();
    private readonly Item sample = new(miningArea?.ItemType ?? ItemID.Wood);
    private readonly int startingInventory = Count(actor, miningArea?.ItemType ?? ItemID.Wood);
    private Phase phase;
    private Point tree;
    private Point? veinAnchor, coverFor;
    private int openingRemaining = miningArea?.OpeningLimit ?? 0;
    private bool Trees => miningArea is null or { Tree: true };
    private Vector2[]? miningStands;
    private int miningStand;
    private ulong approachDeadline;
    private ulong pickupDeadline;
    private ulong? pausedAt, clearSince;
    private string status = "running", reason = "", lastFailure = "";
    private int acquired, acquiredBeforeSwing;

    internal Player Actor => actor;
    internal string? ParentTaskId { get; init; }
    internal ulong? ParentDeadline { get; init; }
    internal Vector2? PlanOrigin { get; init; }
    internal int? SurveyRadius { get; init; }
    private ulong Deadline => Math.Min(deadline, ParentDeadline ?? ulong.MaxValue);
    internal Point Origin { get; } = miningArea?.Center ?? actor.Bottom.ToTileCoordinates();
    internal bool Delegated { get; init; }
    internal bool Paused => pausedAt.HasValue;
    internal bool Expired => Main.GameUpdateCount >= Deadline;
    internal int Remaining => Math.Max(1, requested - acquired);
    internal Result Outcome => new(id, ItemType, requested, acquired, status, reason, Deadline);
    private int Depth => miningArea == null ? 0 : Math.Max(0, (int)((actor.Bottom.Y + 2) / 16) - miningArea.Center.Y);
    internal bool Complete => miningArea is { DepthTarget: > 0 } dig ? !Paused && acquired > 0 && Depth >= dig.DepthTarget : acquired >= requested;
    internal string Progress => miningArea is { DepthTarget: > 0 } dig ? $"{acquired} 个{dig.Name}，已下挖 {Depth}/{dig.DepthTarget} 层" :
        $"{acquired}/{requested} {miningArea?.Name ?? "木材"}";
    internal string CompletionReason => miningArea is { DepthTarget: > 0 } ? "已达到指定挖掘深度" : "已达到实际拾取数量";
    internal SurfaceMining? ResumeMining => miningArea == null || Complete ? miningArea : miningArea with
    {
        Quantity = Remaining, OpeningLimit = openingRemaining // The original area and unused allowance stay anchored.
    };
    internal int ItemType => sample.type;
    internal static int AxeSlot(Player player) => Enumerable.Range(0, 50)
        .Where(slot => NativeMining.SupportedAxe(player.inventory[slot]))
        .OrderByDescending(slot => (float)player.inventory[slot].axe / player.inventory[slot].useTime)
        .DefaultIfEmpty(-1).First();
    internal static int PickaxeSlot(Player player) => Enumerable.Range(0, 50)
        .Where(slot => NativeMining.SupportedPickaxe(player.inventory[slot]))
        .OrderByDescending(slot => player.inventory[slot].pick).DefaultIfEmpty(-1).First();
    internal static int Count(Player player, int type) => player.inventory.Take(50)
        .Where(item => !item.IsAir && item.type == type).Sum(item => item.stack);

    private bool ValidTarget(int x, int y) =>
        InScope(new Vector2(x * 16 + 8, y * 16 + 8)) && (miningArea?.Allows(x, y) ?? NativeMining.IsForestTree(x, y));

    private bool InScope(Vector2 point) =>
        Math.Abs(point.X - originX) <= TaskRadius * 16 + 64 &&
        (PlanOrigin is not { } origin || MultiplayerTasks.InPlanRange(origin, point, SurveyRadius));

    private bool TargetStillValid() => coverFor is Point goal
        ? miningArea?.AllowsCover(tree, goal) == true
        : ValidTarget(tree.X, tree.Y);

    private bool CanReach() => Trees ? NativeMining.CanReachTree(actor, tree.X, tree.Y) :
        NativeMining.CanReachSurfaceTile(actor, tree.X, tree.Y);

    private int ToolSlot(Point tile)
    {
        bool axe = Trees || NativeMining.UsesAxe(tile.X, tile.Y);
        return Enumerable.Range(0, 50).Where(i => axe
                ? NativeMining.SupportedAxe(actor.inventory[i])
                : NativeMining.SupportedPickaxe(actor.inventory[i]) &&
                    NativeMining.PickDamage(actor, actor.inventory[i], tile.X, tile.Y) > 0)
            .OrderByDescending(i => NativeMining.InItemRange(actor, actor.inventory[i], tile.X, tile.Y))
            .ThenByDescending(i =>
            {
                Item item = actor.inventory[i];
                float effect = axe ? item.axe : NativeMining.PickDamage(actor, item, tile.X, tile.Y);
                return effect / Math.Max(1f, item.useTime * (axe || item.channel ? 1f : actor.pickSpeed));
            })
            .ThenByDescending(i => i == actor.selectedItem).DefaultIfEmpty(-1).First();
    }

    internal void Pause(DemoPlayerSystem demo, NativeMining mining)
    {
        // Recheck unfinished work from the current position. Keep completed swings and their tracked drops.
        if (phase == Phase.Approach || phase == Phase.Chop && mining.Ticks > 0 &&
            drops.Count == 0 && acquired == acquiredBeforeSwing)
        {
            visited.Remove(tree);
            phase = Phase.Search;
        }
        route.Clear();
        miningStands = null;
        miningStand = 0;
        demo.Stop();
        pausedAt = Main.GameUpdateCount;
        clearSince = null;
        status = "paused";
        reason = "近敌逼近，暂缓采集";
        Record(new { kind = "paused", tick = Main.GameUpdateCount, acquired });
    }

    internal bool ReadyToResume(DemoPlayerSystem demo, bool danger)
    {
        if (danger)
        {
            clearSince = null;
            return false;
        }
        clearSince ??= Main.GameUpdateCount;
        return Main.GameUpdateCount - clearSince.Value >= ClearTicks &&
            !demo.AttackInputActive && !demo.MovementInputActive && actor.itemAnimation == 0 && actor.itemTime == 0;
    }

    internal string? Resume()
    {
        if (!Complete)
        {
            if (WorkFailure() is { } failure) return failure;
            if (Trees ? AxeSlot(actor) < 0 : PickaxeSlot(actor) < 0 && AxeSlot(actor) < 0)
                return Trees ? "背包没有可用斧头" : "背包没有可用采集工具";
        }

        // Keep the remaining pickup time, subject to the original overall task deadline.
        if (phase == Phase.Pickup) pickupDeadline += Main.GameUpdateCount - pausedAt!.Value;
        pausedAt = clearSince = null;
        status = "running";
        reason = "";
        Record(new { kind = "resumed", tick = Main.GameUpdateCount, acquired });
        return null;
    }

    private string? WorkFailure()
    {
        if (actor.noBuilding) return "当前位置禁止使用采集工具";
        if (!actor.ItemSpace(sample).CanTakeItemToPersonalInventory) return "背包没有目标资源的容量";
        return null;
    }

    internal string? Advance(DemoPlayerSystem demo, NativeMining mining)
    {
        if (Expired) return Paused ? "避险期间已达到任务时限" : "任务超时";
        if (Paused || Complete) return null;
        if (WorkFailure() is { } failure) return failure;
        if (phase == Phase.Pickup)
        {
            GatherDrops(demo);
            return null;
        }
        if (phase == Phase.Chop)
        {
            if (mining.Ticks > 0) return null;
            Record(new { kind = miningArea == null ? "chop_result" : "pick_result", tick = Main.GameUpdateCount, x = tree.X, y = tree.Y,
                result = mining.Result, reason = mining.Reason, drops = drops.Count });
            if (coverFor is Point exposed)
            {
                bool broken = mining.Result == "broken";
                if (broken) veinAnchor = exposed;
                Record(new { kind = "cover_result", tick = Main.GameUpdateCount, x = tree.X, y = tree.Y,
                    targetX = exposed.X, targetY = exposed.Y, broken, remaining = openingRemaining });
                NextTree(demo, broken ? "原生工具已移除遮盖方块" : "未确认开路", completed: broken);
                return null;
            }
            if (drops.Count != 0)
            {
                phase = Phase.Pickup;
                pickupDeadline = Main.GameUpdateCount + 240;
            }
            else if (acquired > acquiredBeforeSwing) NextTree(demo, "已拾取目标资源", completed: true);
            else if (miningArea?.TileType == TileID.Dirt && mining.Reason == "mining_tile_tool_or_range_changed" &&
                ValidTarget(tree.X, tree.Y) && retried.Add(tree))
            {
                visited.Remove(tree);
                NextTree(demo, "挥镐时位置或可达性变化，将重试一次");
            }
            else NextTree(demo, mining.Result == "broken" ? "未确认目标资源掉落" :
                mining.Reason == "time_limit_without_confirmed_break" ? "当前工具在时限内未能破坏方块，可能镐力不足" : "采集受阻或未确认");
            return null;
        }
        if (actor.itemAnimation > 0) return null;
        if (phase == Phase.Search)
        {
            if (visited.Count >= (Trees ? 16 : 96)) return Reason("已达到采集尝试上限");
            var candidate = FindTarget();
            if (candidate == null)
            {
                if (miningArea is { DepthTarget: > 0 } && !LocalTerrain.Grounded(actor)) return null;
                return Reason(miningArea?.ExplainNoTarget(actor.Bottom.ToTileCoordinates()) ?? "附近没有可尝试的森林树木");
            }
            (tree, coverFor) = candidate.Value;
            visited.Add(tree);
            approachDeadline = Main.GameUpdateCount + 210;
            miningStands = null;
        }
        if (!TargetStillValid())
        {
            NextTree(demo, "目标已变化或受到保护");
            return null;
        }
        int slot = ToolSlot(tree);
        if (slot < 0)
        {
            NextTree(demo, "工具强度不足或没有匹配的采集工具");
            return null;
        }
        if (actor.selectedItem != slot && !demo.SelectItem(slot)) return "背包没有可用采集工具";
        if (phase == Phase.Search)
            Record(new { kind = coverFor.HasValue ? "cover_selected" : Trees ? "tree_selected" : "tile_selected",
                tick = Main.GameUpdateCount, x = tree.X, y = tree.Y, item = actor.HeldItem.type, slot });

        if (CanReach())
        {
            bool started = miningArea == null ? mining.StartChop(actor, tree.X, tree.Y) :
                mining.StartGather(actor, tree.X, tree.Y, miningArea, coverFor);
            if (!started)
            {
                NextTree(demo, "原生工具操作被拒绝");
                return null;
            }
            if (coverFor.HasValue) openingRemaining--;
            else if (!Trees) veinAnchor = tree;
            route.Clear();
            acquiredBeforeSwing = acquired;
            phase = Phase.Chop;
            return null;
        }

        miningStands ??= FindStands();
        while (miningStand < miningStands.Length && Main.GameUpdateCount < approachDeadline)
        {
            if (route.Advance(demo, actor, miningStands[miningStand], 6, 8, findDetour: true) == RouteProgress.Moving)
            {
                phase = Phase.Approach;
                return null;
            }
            miningStand++;
            demo.Stop();
            route.Clear();
        }
        NextTree(demo, Main.GameUpdateCount >= approachDeadline ? "接近采集目标超时" : "目标受地形阻挡或在工具范围之外");
        return null;
    }

    private Vector2[] FindStands()
    {
        var candidates = new HashSet<Vector2>();
        Vector2 tileCenter = new(tree.X * 16 + 8, tree.Y * 16 + 8);
        Item tool = actor.HeldItem;
        int span = Math.Clamp(actor.blockRange + tool.tileBoost + 3, 2, 9) * 16;
        for (int offset = -span; offset <= span; offset += 16)
        for (int height = -48; height <= 24; height += 36)
        {
            Vector2 feet = LocalTerrain.GroundNear(tileCenter + new Vector2(offset, height));
            if (!TerrainRoute.Standable(actor, feet) || coverFor.HasValue &&
                Math.Abs(feet.X - tileCenter.X) < actor.width / 2f + 8 && Math.Abs(feet.Y - (tileCenter.Y - 8)) < 8) continue;
            Vector2 top = feet - new Vector2(actor.width / 2f, actor.height);
            bool visible = Trees ? Collision.CanHitLine(top, actor.width, actor.height, tileCenter - new Vector2(4), 8, 8) :
                NativeMining.CanSeeSurfaceTile(actor, top, tree.X, tree.Y);
            if (visible) candidates.Add(feet);
        }
        return candidates.OrderBy(feet => Vector2.DistanceSquared(actor.Bottom, feet)).Take(10).ToArray();
    }

    private (Point Node, Point? CoverFor)? FindTarget()
    {
        Point feet = actor.Bottom.ToTileCoordinates();
        Point? best = null, cover = null, covered = null;
        int bestDistance = int.MaxValue, coverDistance = int.MaxValue;
        int vertical = Trees ? 9 : SurfaceMining.RadiusY;
        if (miningArea?.Observed is Point observed)
            return !visited.Contains(observed) && ValidTarget(observed.X, observed.Y) ? (observed, null) : null;
        for (int x = feet.X - SearchRadius; x <= feet.X + SearchRadius; x++)
        for (int y = feet.Y - vertical; y <= feet.Y + vertical; y++)
        {
            if (!WorldGen.InWorld(x, y, 2) || !Main.tile[x, y].HasTile ||
                Math.Abs(x * 16 + 8 - originX) > TaskRadius * 16) continue;
            var candidate = new Point(x, y);
            if (visited.Contains(candidate)) continue;
            int distance = Math.Abs(x - feet.X) * (miningArea?.Downward == true ? 3 : 1) + 2 * Math.Abs(y + 1 - feet.Y);
            if (veinAnchor is Point anchor && Math.Abs(x - anchor.X) + Math.Abs(y - anchor.Y) == 1)
                distance -= 12; // Follow a connected vein when the next face is accessible.
            if (distance < bestDistance && ValidTarget(x, y))
            {
                best = candidate;
                bestDistance = distance;
            }
            if (openingRemaining <= 0 || miningArea is not { } area || !area.Eligible(x, y) || area.Allows(x, y))
                continue;
            foreach (Point step in Cardinal)
            {
                Point candidateCover = candidate + step;
                int score = distance + Math.Abs(candidateCover.X - feet.X) + Math.Abs(candidateCover.Y - feet.Y);
                if (score >= coverDistance || visited.Contains(candidateCover) ||
                    !area.AllowsCover(candidateCover, candidate)) continue;
                cover = candidateCover;
                covered = candidate;
                coverDistance = score;
            }
        }
        return best is Point node ? (node, null) : cover is Point opening ? (opening, covered) : null;
    }

    private static readonly Point[] Cardinal = [new(0, -1), new(-1, 0), new(1, 0), new(0, 1)];

    private void GatherDrops(DemoPlayerSystem demo)
    {
        var item = Main.item.Take(Main.maxItems).Where(i => i.active && i.type == ItemType &&
                Math.Abs(i.Center.Y - Origin.Y * 16) <= (Trees ? 16 : SurfaceMining.RadiusY + 4) * 16 &&
                (PlanOrigin.HasValue && !Delegated ? BudgetedPickupLimit(i) > 0 : Tracks(i, i.stack)))
            .OrderBy(i => Vector2.DistanceSquared(i.Center, actor.Center)).FirstOrDefault();
        if (item == null || Main.GameUpdateCount >= pickupDeadline)
        {
            bool collected = item == null && acquired > acquiredBeforeSwing;
            NextTree(demo, collected ? "已拾取目标资源" : item == null ? "掉落物已不可追踪" : "未能接近并拾取剩余掉落物",
                completed: collected);
            return;
        }
        Vector2 feet = MultiplayerPickup.FindApproach(actor, item.Bottom);
        RouteProgress progress = route.Advance(demo, actor, feet, 10, 12, findDetour: true);
        if (progress == RouteProgress.Blocked) NextTree(demo, route.DescribeFailure("未找到拾取掉落物的路线"));
    }

    private void NextTree(DemoPlayerSystem demo, string detail, bool completed = false)
    {
        lastFailure = completed ? "" : detail;
        Record(new { kind = miningArea == null ? "tree_finished" : "tile_finished", tick = Main.GameUpdateCount, x = tree.X, y = tree.Y, detail });
        coverFor = null;
        drops.Clear();
        miningStands = null;
        miningStand = 0;
        route.Clear();
        demo.Stop();
        phase = Phase.Search;
    }

    internal void TrackDrop(Item item, Point source)
    {
        bool cascading = Trees || ItemType == ItemID.Cactus;
        if (phase != Phase.Chop || coverFor.HasValue || item.type != ItemType || item.stack <= 0 ||
            !cascading && source != tree || Math.Abs(source.X - tree.X) > 3 ||
            source.Y < tree.Y - 32 || source.Y > tree.Y) return;
        drops[item] = (item.stack, item.stack);
        Record(new { kind = miningArea == null ? "wood_drop" : "mineral_drop", tick = Main.GameUpdateCount, source.X, source.Y, quantity = item.stack });
    }

    private int OwnWood(Item item, int stack)
    {
        if (!drops.TryGetValue(item, out var expected)) return 0;
        if (expected.Stack == stack) return expected.Own;
        drops.Remove(item);
        return 0;
    }

    internal bool Tracks(Item item, int stack) => InScope(item.Center) && OwnWood(item, stack) > 0;

    internal int BudgetedPickupLimit(Item item) => !Paused && InScope(item.Center) && OwnWood(item, item.stack) == item.stack
        ? Math.Max(0, requested - acquired) : 0;

    internal void ReserveRemainingWood(int controller)
    {
        for (int slot = 0; slot < Main.maxItems; slot++)
        {
            Item item = Main.item[slot];
            if (!item.active || item.IsAir || item.type != ItemType ||
                !drops.TryGetValue(item, out var tracked) || tracked != (item.stack, item.stack) ||
                item.playerIndexTheItemIsReservedFor != actor.whoAmI &&
                item.playerIndexTheItemIsReservedFor != Main.myPlayer &&
                item.playerIndexTheItemIsReservedFor != controller) continue;
            item.playerIndexTheItemIsReservedFor = controller;
            item.timeSinceTheItemHasBeenReservedForSomeone = 0;
            item.beingGrabbed = false;
            NetMessage.SendData(MessageID.ItemOwner, number: slot);
        }
    }

    internal void TrackStack(Item destination, Item source, int quantity)
    {
        int from = OwnWood(source, source.stack), into = OwnWood(destination, destination.stack);
        if ((from == 0 && into == 0) || !source.active || !destination.active ||
            !Main.item.Any(item => ReferenceEquals(item, source)) ||
            !Main.item.Any(item => ReferenceEquals(item, destination))) return;
        SetDrop(source, source.stack - quantity, Math.Max(0, from - quantity));
        SetDrop(destination, destination.stack + quantity,
            into + WoodCollectionPolicy.OwnInTransfer(source.stack, from, quantity));
    }

    private void SetDrop(Item item, int stack, int own)
    {
        if (own > 0) drops[item] = (stack, own);
        else drops.Remove(item);
    }

    internal void ConfirmPickup(Item item, Item remainder, int stack, int before, int after, int groundSlot)
    {
        int own = OwnWood(item, stack);
        if (own == 0) return;
        drops.Remove(item);
        int left = remainder.IsAir ? 0 : remainder.stack;
        // A different leftover item cannot establish a wood remainder.
        if (left > 0 && remainder.type != ItemType) return;
        var (added, ownLeft) = WoodCollectionPolicy.AssessPickup(stack, own, left, before, after);
        SetDrop(remainder, left, ownLeft);
        if (added == 0) return;
        acquired += added;
        Record(new { kind = miningArea == null ? "wood_pickup" : "mineral_pickup", tick = Main.GameUpdateCount, groundSlot,
            incoming = stack, groundRemainder = left, before, after, added, acquired });
    }

    private void Record(object entry)
    {
        if (events.Count == 96) events.RemoveAt(0);
        events.Add(entry);
    }

    private string Reason(string message) => lastFailure.Length == 0 ? message : $"{message}（上次：{lastFailure}）";

    internal void Finish(string outcome, string detail)
    {
        if (status is not ("running" or "paused")) return;
        status = outcome;
        reason = detail;
        drops.Clear();
    }

    internal object Snapshot() => new
    {
        id, parentTaskId = ParentTaskId, deadlineTick = Deadline, resource = ItemType,
        source = Delegated ? "model" : ParentTaskId != null ? "child" : "player", status, reason, requested, acquired,
        committed = acquired > 0, startingInventory, startingWood = startingInventory,
        depth = Depth, requestedDepth = miningArea?.DepthTarget, openingRemaining, phase = phase.ToString(), treesTried = visited.Count, events = events.ToArray()
    };
}

public sealed class WoodDropProbe : GlobalItem
{
    public override bool CanPickup(Item item, Player player) =>
        Main.netMode != NetmodeID.Server || ModContent.GetInstance<MultiplayerTasks>().PlanWoodPickupLimit(player, item) != 0;

    public override void OnSpawn(Item item, IEntitySource source)
    {
        NativePlayerInteractions.ObserveCatchDrop(item, source);
        if (Main.netMode == NetmodeID.Server && source is EntitySource_TileBreak tileBreak)
        {
            ModContent.GetInstance<NativeMining>().ObserveDrop(item, tileBreak.TileCoords);
            ModContent.GetInstance<MultiplayerTasks>().ObserveConstructionDrop(item, tileBreak.TileCoords);
        }
    }

    public override void OnStack(Item destination, Item source, int numToTransfer)
    {
        if (Main.netMode == NetmodeID.Server)
            ModContent.GetInstance<MultiplayerTasks>().ObserveWoodStack(destination, source, numToTransfer);
    }
}
