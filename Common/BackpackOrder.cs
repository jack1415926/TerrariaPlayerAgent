using System;
using System.Linq;
using Terraria;

namespace TerrariaPlayerAgent.Common;

// One visit per box and at most one source transaction per tick. No warehouse
// layout changes, withdrawals or retries against a replacement chest.
internal sealed class BackpackOrder(string id, Player actor, bool keepBuilding,
    BackpackOrder.Destination[] targets, (int Slot, Item Expected)[] materials)
    : WorldWorkOrder(actor, 3600)
{
    internal sealed record Destination(WorldChest Box, string Name, SharedChest? Grant = null)
    {
        internal bool Valid => (Grant == null || Grant.Active && Grant.DepositName == Name) &&
            WorldChest.Read(Box.Tile) == Box && Box.Name == Name && !Box.Locked && !Box.Busy;
    }

    private ChestOrder? visit;
    private int cursor, next, skipped;
    private long stored;
    private readonly long offered = materials.Sum(m => (long)m.Expected.stack);
    private bool Sorting => targets.Length == 0;
    internal override string Kind => Sorting ? "sort_pack" : "quick_stack";
    internal override string Activity => Sorting ? "整理背包" : $"快速堆叠 · {visit?.Activity ?? $"已存 {stored} 件"}";
    internal override string TimeoutReason => "背包管理超时";
    internal override void ResetRoute() => visit?.ResetRoute();
    internal override object Evidence(WorldWorkResult result) => new { offered, stored, skipped, visited = cursor, keepBuilding };
    internal override WorldWorkResult ConfirmOutcome(WorldWorkResult result) => Sorting ? result : result with
    {
        Description = $"{result.Description}，已存 {stored}/{offered} 件，跳过 {skipped} 箱",
        Committed = result.Committed == null ? null : stored > 0,
        Status = result.Status == "failed" && stored > 0 ? "partial" : result.Status
    };

    private void NextBox(bool skip)
    {
        if (skip) skipped++;
        cursor++;
        next = 0;
        visit = null;
    }

    internal override WorldWorkResult? AdvanceWork(DemoPlayerSystem demo, Func<bool> authorized)
    {
        bool Owns() => authorized() && !Actor.dead && !Expired && !demo.AttackInputActive &&
            Actor.itemAnimation == 0 && Actor.itemTime == 0;
        if (!Owns()) return null;
        if (Sorting)
            return WorldChest.SortPack(Actor, keepBuilding, Owns) is string error
                ? new("failed", "sort_failed", error) : new("succeeded", "pack_sorted", "已整理背包", true);
        if (stored == offered) return new("succeeded", "stacked", "快速堆叠完成");
        if (cursor == targets.Length) return new("failed", "no_capacity", "其余物资没有可用的同类箱位或目标不可达");
        var target = targets[cursor];
        var box = target.Box;
        if (!target.Valid)
        {
            if (visit != null) demo.Stop();
            NextBox(true);
            return null;
        }
        if (!box.InReach(Actor))
        {
            if (visit == null)
            {
                visit = new(Actor, box, "inspect", 0, 0, 0);
                visit.BindChild(Guid.NewGuid().ToString("N"), id, Deadline);
            }
            if (visit.Advance(demo, () => Owns() && target.Valid) is not { } outcome) return null;
            visit = null;
            if (!outcome.Success) { NextBox(true); return null; }
        }
        if (visit != null) { demo.Stop(); visit = null; }
        while (next < materials.Length)
        {
            int index = next++;
            var (slot, item) = materials[index];
            if (item.IsAir) continue;
            if (!WorldChest.LooseMaterial(Actor, slot) || !WorldChest.Equivalent(item, Actor.inventory[slot]))
                return new("failed", "source_changed", "待存物资或手持槽已变化");
            int count = box.QuickCapacity(item);
            if (count == 0) continue;
            var before = box.ObserveStock(null);
            string? failure = box.Deposit(Actor, slot, item, before,
                () => Owns() && target.Valid && WorldChest.LooseMaterial(Actor, slot), count);
            if (failure != null) return new("failed", "deposit_failed", failure);
            stored += count;
            materials[index] = (slot, Actor.inventory[slot].Clone());
            FacilityMemory.Current.Observe(box, readStock: true);
            return null;
        }
        NextBox(false);
        return null;
    }
}
