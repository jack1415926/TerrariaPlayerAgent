using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using static TerrariaPlayerAgent.Common.WarehouseLayout;

namespace TerrariaPlayerAgent.Common;

internal sealed class WarehouseOrder(string id, Player actor, List<WorldChest> boxes, Rectangle area,
    StockGroup? only, bool expand, bool supply, bool keepNames, bool query, int itemType, bool deposit,
    Func<ulong> ready, Action<ulong> setReady) : WorldWorkOrder(actor, 54000)
{
    private enum Phase { Inspect, Deposit, Plan, Expand, Move, Finish }
    private Phase phase;
    private readonly Dictionary<int, WorldChest.Observation> seen = new();
    private readonly Dictionary<string, int> labels = new();
    private List<Move> moves = [];
    private ChestOrder? visit;
    private ConstructionOrder? build;
    private AutonomousCraft? craft;
    private SharedChest[] grants = [];
    private ConstructionRequest? site;
    private int cursor, moved, renamed, tidied, built, made, replans;
    private readonly Queue<(int Slot, Item Item)> deposits = new(deposit
        ? actor.inventory.Take(WorldChest.InventorySlots).Select((i, slot) => (slot, i))
            .Where(e => WorldChest.Available(e.i) && e.i.material &&
                Classify(e.i) is StockGroup.制作材料 or StockGroup.矿石与金属锭 or StockGroup.建筑材料 or StockGroup.植物与种子)
            .Select(e => (e.slot, e.i.Clone())) : []);
    private readonly HashSet<int> rejected = [];
    private int deposited;
    private bool reconsiderLayout;
    private int bag = -1;
    private Item? cargo;
    private string? shortage;
    private readonly List<object> recipes = [];
    private bool craftProgress;

    private bool Carrying => cargo != null;
    internal int CargoSlot => bag;
    internal bool CarriesAmmunition => cargo is { ammo: > 0 } or { consumable: true, damage: > 0 };
    internal (int Remaining, int Duration) Animation => build?.DisplayAnimation ?? default;
    internal override string Kind => "warehouse";
    internal override string TimeoutReason => "仓库整理达到总时限";
    private string PhaseLabel() => phase switch
    {
        Phase.Inspect => "盘点箱子",
        Phase.Deposit => "存入背包物资",
        Phase.Plan => "规划分区",
        Phase.Expand => "扩容建箱",
        Phase.Move => "搬运整理",
        Phase.Finish => "收尾核对",
        _ => "整理中"
    };
    internal override string Activity => $"仓库 · {craft?.Activity ?? build?.Activity ?? visit?.Activity ?? PhaseLabel()} · " +
        $"已查 {seen.Count}/{boxes.Count} 箱，已搬 {moved} 堆，新增 {built} 箱";
    private bool Changed => deposited + moved + renamed + tidied + built + made > 0 || Carrying || craftProgress || craft?.HasProgress == true;
    internal override object Evidence(WorldWorkResult result) => new
    {
        boxes = boxes.Count, inspected = seen.Count, deposited, moved, renamed, tidied, built, made, replans,
        free = seen.Values.Sum(v => v.View.Free), bag, carrying = cargo == null ? null : new { cargo.type, cargo.stack, cargo.prefix },
        recipes, activeCraft = craft?.Snapshot()
    };

    internal override WorldWorkResult ConfirmOutcome(WorldWorkResult result)
    {
        string tail = cargo == null ? "" : $"。搬运未完成，请核对 AI 背包第 {bag + 1} 格，取出时 {cargo.AffixName()}×{cargo.stack}";
        if (deposit) tail += $"。背包材料已存 {deposited} 堆";
        if (made > built) tail += "。已制作的未放置宝箱请核对 AI 背包";
        if (craft?.HasProgress == true || craftProgress && shortage != null) tail += "。扩容已取得的材料或中间产物保留在 AI 背包，请核对";
        return result with
        {
            Status = result.Status == "failed" && Changed ? "partial" : result.Status,
            Description = result.Description + (query ? "" : $"。已搬 {moved} 堆，整理 {tidied} 箱，命名 {renamed} 箱，新增 {built} 箱") + tail,
            Committed = result.Committed == null ? null : result.Committed == true || Changed
        };
    }

    internal override void ResetRoute()
    {
        visit?.ResetRoute();
        build?.ResetRoute();
        craft?.Pause();
    }

    private WorldWorkResult Failure(string reason) => new("failed", "warehouse_incomplete", reason);

    internal override WorldWorkResult? AdvanceWork(DemoPlayerSystem demo, Func<bool> authorized)
    {
        if (!authorized() || Expired) return new("cancelled", "authorization_lost", "仓库授权已失效");
        if (phase == Phase.Expand) return demo.AttackInputActive ? null : Expand(demo, authorized);
        if (phase == Phase.Plan)
        {
            View[] bins = Enumerable.Range(0, boxes.Count).Select(n => seen[n].View).ToArray();
            if (query) return Report(bins);
            if (deposits.TryPeek(out var entry))
            {
                var group = Classify(entry.Item);
                cursor = Enumerable.Range(0, bins.Length).Where(k => !rejected.Contains(k) &&
                    (bins[k].Free > 0 || bins[k].Items.Any(s => !s.Fixed && s.Type == entry.Item.type)))
                    .OrderByDescending(k => bins[k].Items.Any(s => s.Type == entry.Item.type))
                    .ThenByDescending(k => bins[k].Items.Count(s => s.Group == group))
                    .ThenByDescending(k => bins[k].Free).FirstOrDefault(-1);
                if (cursor < 0) return Failure("没有能容纳下一堆背包材料的宝箱");
                phase = Phase.Deposit;
                return null;
            }
            moves = Plan(bins);
            // Use existing space and consolidate split stacks before spending resources.
            if (moves.Count == 0 && expand && shortage == null && ExtraBins(bins) > 0)
            {
                if (built >= 3 || boxes.Count >= 16) shortage = "达到单次扩容三箱或仓库十六箱上限";
                else if (!StartExpansion()) shortage = "授权区没有可用的同排宝箱位置";
                else return null;
            }
            reconsiderLayout = moves.Count > 0 && expand;
            phase = Phase.Move;
            return null;
        }
        if (phase == Phase.Move && moves.Count == 0)
        {
            if (reconsiderLayout)
            {
                phase = Phase.Plan;
                return null;
            }
            phase = Phase.Finish;
            labels.Clear();
            cursor = 0;
        }
        int n = phase == Phase.Move ? Carrying ? moves[0].To : moves[0].From : cursor;
        WorldChest box = boxes[n];
        if (visit == null)
        {
            visit = new(Actor, box, "inspect", 0, 0, 0);
            visit.BindChild(Guid.NewGuid().ToString("N"), id, Deadline);
        }
        if (visit.Advance(demo, authorized) is not { } result) return null;
        visit = null;
        if (!result.Success) return Failure($"{box.Name}（{box.Tile.X},{box.Tile.Y}）{result.Reason}");
        if (!box.Accessible(Actor) || !authorized()) return Failure("交互条件改变");

        if (phase == Phase.Inspect)
        {
            var observed = box.ObserveStock(only);
            if (!query)
            {
                if (box.Tidy(Actor, observed, null, authorized, out bool changed) is string error) return Failure(error);
                if (changed) { tidied++; observed = box.ObserveStock(only); }
            }
            seen[n] = observed;
            if (++cursor == boxes.Count) phase = Phase.Plan;
            return null;
        }

        if (!seen[n].Matches(box))
        {
            if (Carrying || ++replans > 8) return Failure("库存或箱名改变，已停止搬运");
            seen[n] = box.ObserveStock(only);
            phase = Phase.Plan;
            return null;
        }
        if (phase == Phase.Deposit)
        {
            var (slot, expected) = deposits.Peek();
            if (!WorldChest.Equivalent(expected, Actor.inventory[slot])) return Failure("待存材料已变化");
            var error = box.Deposit(Actor, slot, expected, seen[n], authorized);
            if (error == null)
            {
                deposited++;
                deposits.Dequeue();
                rejected.Clear();
                seen[n] = box.ObserveStock(null);
            }
            else if (error == WorldChest.NoRoom) rejected.Add(n);
            else return Failure(error);
            phase = Phase.Plan;
            return null;
        }
        if (phase == Phase.Move) return MoveStack(n, box, authorized);

        string? label = null;
        if (!keepNames && only == null)
        {
            string stem = Label(seen[n].View);
            int serial = labels[stem] = labels.GetValueOrDefault(stem) + 1;
            label = serial == 1 ? stem : $"{stem} {serial}";
        }
        bool rename = label != null && label != box.Storage.name;
        if (box.Tidy(Actor, seen[n], label, authorized, out bool edited) is string problem) return Failure(problem);
        if (rename) renamed++;
        if (edited) seen[n] = box.ObserveStock(only);
        if (++cursor < boxes.Count) return null;
        return shortage == null ? new("succeeded", "warehouse_sorted", $"已整理 {boxes.Count} 箱，空余 {seen.Values.Sum(v => v.View.Free)} 格")
            : new("partial", "expansion_unavailable", $"已按现有容量整理，扩容未完成，{shortage}");
    }

    private WorldWorkResult? MoveStack(int n, WorldChest box, Func<bool> owns)
    {
        if (cargo == null)
        {
            bag = Array.FindLastIndex(Actor.inventory, WorldChest.InventorySlots - 1, WorldChest.InventorySlots, i => i.IsAir);
            if (bag < 0) return Failure("AI 背包至少需要一个空格");
            int slot = moves[0].Slot;
            if (!box.Exchange(Actor, slot, bag, new Item(), seen[n], owns)) return Failure("取货前库存或授权变化");
            cargo = seen[n].Copies[slot];
        }
        else
        {
            int slot = Array.FindIndex(box.Storage.item, i => i.IsAir);
            Move? displaced = null;
            if (slot < 0)
            {
                displaced = moves.FirstOrDefault(m => m.From == n);
                if (displaced == null) return Failure("目标箱已满");
                slot = displaced.Slot;
            }
            if (!box.Exchange(Actor, slot, bag, cargo, seen[n], owns)) return Failure("交货前背包、目标或授权变化");
            moved++;
            moves.RemoveAt(0);
            cargo = displaced == null ? null : seen[n].Copies[slot];
            if (displaced != null)
            {
                moves.Remove(displaced);
                moves.Insert(0, displaced);
            }
            else bag = -1;
        }
        seen[n] = box.ObserveStock(only);
        // Until its last scheduled exchange, slot numbers in this container must remain stable.
        if (!moves.Any(m => m.From == n || m.To == n))
        {
            int free = seen[n].View.Free;
            if (box.Tidy(Actor, seen[n], null, owns, out bool changed) is string reason) return Failure(reason);
            if (changed)
            {
                seen[n] = box.ObserveStock(only);
                reconsiderLayout |= seen[n].View.Free > free;
            }
        }
        return null;
    }

    private WorldWorkResult Report(View[] bins)
    {
        long total = 0;
        List<string> locations = [];
        for (int n = 0; n < bins.Length; n++)
        {
            long count = bins[n].Items.Where(i => itemType > 0 ? i.Type == itemType : i.Group == only).Sum(i => (long)i.Count);
            if (count == 0) continue;
            total += count;
            var b = boxes[n];
            locations.Add($"{b.Name}({b.Tile.X},{b.Tile.Y})×{count}");
        }
        return new("succeeded", "warehouse_observed", $"本次逐箱观察合计 {total}。{string.Join("，", locations)}");
    }

    // Chests are passable. Keep the door swing clear and use only the existing storage row.
    private static bool ClearDoor(Point target)
    {
        for (int x = target.X - 2; x <= target.X + 3; x++)
        for (int y = target.Y - 2; y <= target.Y; y++)
            if (WorldConstruction.Read(new(x, y)) is { Present: true, Type: TileID.ClosedDoor or TileID.OpenDoor }) return false;
        return true;
    }

    private bool StartExpansion()
    {
        var chest = new Item(ItemID.Chest);
        var candidates = boxes.SelectMany(b => new[] { -2, 2, -3, 3, -4, 4 }
            .Select(dx => new Point(b.Tile.X + dx, b.Tile.Y + 1))).Distinct()
            .Where(p => area.Contains(p) && WorldGen.InWorld(p.X, p.Y, 5) && ClearDoor(p))
            .OrderBy(p => Vector2.DistanceSquared(Actor.Center, p.ToWorldCoordinates()));
        site = candidates.Where(p => WorldConstruction.CanPlanFurniture(Actor, p, chest, area))
            .Select(p => new ConstructionRequest(ConstructionAction.PlaceTile, p, ItemID.Chest) { AllowedArea = area })
            .FirstOrDefault();
        if (site == null) return false;
        if (!Actor.inventory.Take(WorldChest.InventorySlots).Any(i => i.type == ItemID.Chest && WorldChest.Available(i)))
        {
            grants = supply ? seen.SelectMany(pair => pair.Value.View.Items.Where(i => !i.Fixed)
                .GroupBy(i => i.Type).Select(g => new SharedChest(boxes[pair.Key], g.Key, g.Sum(i => i.Count)))).ToArray() : [];
            craft = new(id, Actor, ItemID.Chest, 1, false, null, allowHarvest: false);
        }
        phase = Phase.Expand;
        return true;
    }

    private void SurveyAgain(string? reason)
    {
        shortage = reason;
        seen.Clear();
        cursor = 0;
        phase = Phase.Inspect;
    }

    private WorldWorkResult? Expand(DemoPlayerSystem demo, Func<bool> owns)
    {
        if (craft != null)
        {
            if (craft.Advance(demo, owns, grants, _ => throw new InvalidOperationException("未授权采集")) is not { } result)
                return null;
            recipes.Add(craft.Snapshot(result.Status, result.Reason));
            craftProgress |= craft.HasProgress;
            craft = null;
            if (result.Status == "unknown") return new("unknown", "craft_unknown", result.Reason, null);
            if (result.Status != "succeeded") { SurveyAgain(result.Reason); return null; }
            made++;
            return null;
        }
        if (!ClearDoor(site!.Target)) { SurveyAgain("门附近位置已改变"); return null; }
        if (build == null)
        {
            string child = Guid.NewGuid().ToString("N");
            build = ConstructionOrder.Prepare(child, Actor, site, ready(), out string? reason);
            if (build == null) { SurveyAgain(reason ?? "未找到施工位置"); return null; }
            build.BindChild(child, id, Deadline);
        }
        var edit = build.Advance(demo, () => owns() && ClearDoor(site.Target));
        setReady(build.NextEdit);
        if (edit == null) return null;
        build = null;
        if (edit.Value.Status == "unknown") return new("unknown", "placement_unknown", edit.Value.Reason, null);
        if (edit.Value.Status != "succeeded")
        {
            if (edit.Value.Changed) return new("partial", "placement_partial", edit.Value.Reason, true);
            SurveyAgain(edit.Value.Reason);
            return null;
        }
        if (edit.Value.ChestIndex < 0 || Main.chest[edit.Value.ChestIndex] is not { } placed ||
            WorldChest.Read(new(placed.x, placed.y)) is not { } box || box.Index != edit.Value.ChestIndex ||
            !area.Contains(new Rectangle(placed.x, placed.y, 2, 2)) || boxes.Contains(box))
            return new("unknown", "registration_unknown", "新箱实体无法确认", null);
        boxes.Add(box);
        built++;
        SurveyAgain(null);
        return null;
    }
}
