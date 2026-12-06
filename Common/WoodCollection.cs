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
    private enum Phase { Search, Approach, Chop, Pickup }
    private const int SearchRadius = 24; // tiles from the current actor
    private const int TaskRadius = SearchRadius * 2;
    private readonly float originX = actor.Center.X;
    private readonly ulong deadline = Main.GameUpdateCount + 7200;
    private readonly HashSet<Point> visited = new();
    private readonly Dictionary<Item, (int Stack, int Own)> drops = new(ReferenceEqualityComparer.Instance);
    private readonly List<object> events = new();
    private readonly Item sample = new(miningArea?.ItemType ?? ItemID.Wood);
    private readonly int startingInventory = Count(actor, miningArea?.ItemType ?? ItemID.Wood);
    private Phase phase;
    private Point tree;
    private ulong pickupDeadline;
    private string status = "running", reason = "", lastFailure = "";
    private int acquired;

    internal Player Actor => actor;
    internal bool Complete => acquired >= requested;
    internal string Progress => $"{acquired}/{requested} {miningArea?.Name ?? "木材"}";
    internal int ItemType => sample.type;
    internal static int AxeSlot(Player player) => Array.FindIndex(player.inventory, 0, 50, NativeMining.SupportedAxe);
    internal static int PickaxeSlot(Player player) => Array.FindIndex(player.inventory, 0, 50, NativeMining.SupportedPickaxe);
    internal static int Count(Player player, int type) => player.inventory.Take(50)
        .Where(item => !item.IsAir && item.type == type).Sum(item => item.stack);

    private bool ValidTarget(int x, int y) => miningArea?.Allows(x, y) ?? NativeMining.IsForestTree(x, y);

    internal string? Advance(DemoPlayerSystem demo, NativeMining mining)
    {
        if (Main.GameUpdateCount >= deadline) return "任务超时";
        if (actor.noBuilding) return "当前位置禁止使用采集工具";
        if (Complete) return null;
        if (!actor.ItemSpace(sample).CanTakeItemToPersonalInventory) return "背包没有目标资源的容量";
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
            if (drops.Count != 0)
            {
                phase = Phase.Pickup;
                pickupDeadline = Main.GameUpdateCount + 240;
            }
            else NextTree(demo, mining.Result == "broken" ? "未确认目标资源掉落" : "采集受阻或未确认");
            return null;
        }
        if (actor.itemAnimation > 0) return null;
        if (!(miningArea == null ? NativeMining.SupportedAxe(actor.HeldItem) : NativeMining.SupportedPickaxe(actor.HeldItem)))
        {
            int slot = miningArea == null ? AxeSlot(actor) : PickaxeSlot(actor);
            if (slot < 0 || !demo.SelectItem(slot)) return miningArea == null ? "背包没有可用斧头" : "背包没有可用镐";
        }
        if (phase == Phase.Search)
        {
            if (visited.Count >= (miningArea == null ? 16 : 96)) return Reason("已达到采集尝试上限");
            if (FindTree(actor) is not { } candidate)
                return Reason(miningArea == null ? "附近没有可尝试的森林树木" : "许可范围内没有可尝试的露出资源");
            tree = candidate;
            visited.Add(tree);
            Record(new { kind = miningArea == null ? "tree_selected" : "tile_selected", tick = Main.GameUpdateCount, x = tree.X, y = tree.Y,
                item = actor.HeldItem.type, slot = actor.selectedItem });
        }
        if (!ValidTarget(tree.X, tree.Y))
            NextTree(demo, "目标已变化或受到保护");
        else if (miningArea == null ? NativeMining.CanReachTree(actor, tree.X, tree.Y) :
            NativeMining.CanReachSurfaceTile(actor, tree.X, tree.Y))
        {
            bool started = miningArea == null ? mining.StartChop(actor, tree.X, tree.Y) :
                mining.StartSurfacePick(actor, tree.X, tree.Y, miningArea);
            if (started) phase = Phase.Chop;
            else NextTree(demo, "原生工具操作被拒绝");
        }
        else if (phase == Phase.Search)
        {
            float treeX = tree.X * 16 + 8;
            float dx = treeX - actor.Center.X;
            float destination = treeX - Math.Clamp(dx, -24f, 24f) - actor.width / 2f;
            if (demo.MoveTo(destination, 210, out _)) phase = Phase.Approach;
            else NextTree(demo, "无法接近目标");
        }
        else if (!demo.NavigationActive)
            NextTree(demo, "目标受地形阻挡或在工具范围之外");
        return null;
    }

    private Point? FindTree(Player player)
    {
        int center = (int)(player.Center.X / 16), feet = (int)(player.Bottom.Y / 16);
        Point? best = null;
        int bestDistance = int.MaxValue;
        for (int x = center - SearchRadius; x <= center + SearchRadius; x++)
        {
            if (Math.Abs(x * 16 + 8 - originX) > TaskRadius * 16) continue;
            for (int y = feet - 5; y <= feet + 3; y++)
            {
                var candidate = new Point(x, y);
                int distance = Math.Abs(x - center) + 2 * Math.Abs(y + 1 - feet);
                if (distance >= bestDistance || visited.Contains(candidate) || !ValidTarget(x, y)) continue;
                best = candidate;
                bestDistance = distance;
            }
        }
        return best;
    }

    private void GatherDrops(DemoPlayerSystem demo)
    {
        var item = Main.item.Take(Main.maxItems).Where(i => i.active && i.type == ItemType && Tracks(i, i.stack))
            .OrderBy(i => Vector2.DistanceSquared(i.Center, actor.Center)).FirstOrDefault();
        if (item == null || Main.GameUpdateCount >= pickupDeadline)
        {
            NextTree(demo, item == null ? "掉落物已拾取或已不可追踪" : "未能接近并拾取剩余掉落物");
            return;
        }
        if (!demo.NavigationActive && Math.Abs(item.Center.X - actor.Center.X) > 12 &&
            Math.Abs(item.Center.X - originX) <= TaskRadius * 16 + 64 &&
            Math.Abs(item.Center.Y - actor.Bottom.Y) <= 80)
            demo.MoveTo(item.Center.X - actor.width / 2f, 90, out _);
    }

    private void NextTree(DemoPlayerSystem demo, string failure)
    {
        lastFailure = failure;
        Record(new { kind = miningArea == null ? "tree_finished" : "tile_finished", tick = Main.GameUpdateCount, x = tree.X, y = tree.Y, detail = failure });
        drops.Clear();
        demo.Stop();
        phase = Phase.Search;
    }

    internal void TrackDrop(Item item, Point source)
    {
        if (phase != Phase.Chop || item.type != ItemType || item.stack <= 0 ||
            miningArea != null && source != tree || Math.Abs(source.X - tree.X) > 3 ||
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

    internal bool Tracks(Item item, int stack) => OwnWood(item, stack) > 0;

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
        status = outcome;
        reason = detail;
    }

    internal object Snapshot() => new
    {
        id, resource = ItemType, source = "player", status, reason, requested, acquired, startingWood = startingInventory,
        phase = phase.ToString(), treesTried = visited.Count, events = events.ToArray()
    };
}

public sealed class WoodDropProbe : GlobalItem
{
    public override void OnSpawn(Item item, IEntitySource source)
    {
        if (Main.netMode == NetmodeID.Server && source is EntitySource_TileBreak tileBreak)
            ModContent.GetInstance<NativeMining>().ObserveDrop(item, tileBreak.TileCoords);
    }

    public override void OnStack(Item destination, Item source, int numToTransfer)
    {
        if (Main.netMode == NetmodeID.Server)
            ModContent.GetInstance<MultiplayerAgentBridge>().ObserveWoodStack(destination, source, numToTransfer);
    }
}
