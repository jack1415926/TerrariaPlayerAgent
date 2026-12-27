using System;
using System.Linq;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;
using static TerrariaPlayerAgent.Common.WarehouseLayout;

namespace TerrariaPlayerAgent.Common;

internal sealed partial record WorldChest
{
    internal bool Accessible(Player actor) => Read(Tile) == this && !Locked && !Busy && InReach(actor);

    // Hold independent observations only for the current order. Persist the smaller
    // FacilityMemory projection, never a transferable copy or a durable capability.
    internal sealed record Observation(View View, Item[] Copies, string Name)
    {
        internal bool Matches(WorldChest box) => Name == box.Storage.name && Copies.Length == box.Storage.item.Length &&
            Copies.Select((copy, slot) => Equivalent(copy, box.Storage.item[slot])).All(ok => ok);
    }

    internal static bool Equivalent(Item copy, Item actual) => copy.IsAir && actual.IsAir ||
        SameKind(copy, actual) && copy.stack == actual.stack && copy.favorited == actual.favorited &&
        copy.maxStack == actual.maxStack && (!Available(copy) || SameSavedData(copy, actual));

    // Freeze only the offered slots. A later pickup is not part of this deposit.
    internal static (int Slot, Item Expected)[] MaterialSnapshot(Player actor) =>
        actor.inventory.Take(InventorySlots).Select((item, slot) => (item, slot))
            .Where(e => Available(e.item) && e.item.material && Classify(e.item) is
                StockGroup.制作材料 or StockGroup.矿石与金属锭 or StockGroup.建筑材料 or StockGroup.植物与种子)
            .Select(e => (e.slot, e.item.Clone())).ToArray();

    internal Observation ObserveStock(StockGroup? only)
    {
        FacilityMemory.Current.Observe(this, readStock: true);
        var stock = FacilityMemory.Current.Known.Single(e => e.Tile == Tile).Stock!;
        var items = stock.Select(s =>
        {
            var group = Classify(Storage.item[s.Index]);
            return new Stack(s.Index, s.Type, s.Count, group, s.Protected || only.HasValue && group != only);
        }).ToArray();
        return new(new(Storage.item.Length, items), Storage.item.Select(i => i.Clone()).ToArray(), Storage.name);
    }

    internal string? Deposit(Player actor, int slot, Item expected, Observation before, Func<bool> owns, int? quantity = null)
    {
        // A one-slot source prevents a matching ID elsewhere in the backpack being selected.
        Item[] source = [actor.inventory[slot]];
        Item[] target = Storage.item;
        string? error = Transfer(source, 1, target, target.Length, expected.type, quantity ?? expected.stack,
            () => Equivalent(expected, actor.inventory[slot]) && before.Matches(this) && owns() &&
                Accessible(actor) && Storage.item == target);
        if (error == null) actor.inventory[slot] = source[0];
        return error;
    }

    internal bool Exchange(Player actor, int slot, int bag, Item expectedBag, Observation before, Func<bool> owns)
    {
        var box = Storage.item;
        var pack = actor.inventory;
        if (!Equivalent(expectedBag, pack[bag]) || !before.Matches(this) ||
            !box[slot].IsAir && !Available(box[slot]) || !pack[bag].IsAir && !Available(pack[bag]) ||
            !owns() || !Accessible(actor) || box != Storage.item || pack != actor.inventory) return false;
        (pack[bag], box[slot]) = (box[slot], pack[bag]);
        return true;
    }

    internal string? Tidy(Player actor, Observation before, string? label, Func<bool> owns, out bool changed)
    {
        changed = false;
        Item[] original = Storage.item;
        Item[] staged = (Item[])original.Clone();
        var movable = before.View.Items.Where(s => !s.Fixed).OrderBy(s => s.Group).ThenBy(s => s.Type)
            .ThenBy(s => staged[s.Slot].prefix).ThenByDescending(s => s.Count).Select(s => staged[s.Slot]).ToArray();
        var fixedSlots = before.View.Items.Where(s => s.Fixed).Select(s => s.Slot).ToHashSet();
        int[] slots = Enumerable.Range(0, staged.Length).Where(s => !fixedSlots.Contains(s)).ToArray();
        int used = 0;
        foreach (Item item in movable)
        {
            Item balance = item;
            for (int i = 0; i < used && !balance.IsAir; i++)
            {
                Item target = staged[slots[i]];
                int quantity = Math.Min(balance.stack, target.maxStack - target.stack);
                if (quantity <= 0 || !SameKind(target, balance) || !SameSavedData(target, balance) ||
                    !ItemLoader.CanStack(target, balance)) continue;
                Item[] from = [balance], to = [target];
                if (Transfer(from, 1, to, 1, item.type, quantity, () => true) is string error) return error;
                balance = from[0];
                staged[slots[i]] = to[0];
            }
            if (!balance.IsAir) staged[slots[used++]] = balance;
        }
        foreach (int s in slots.Skip(used))
            if (!staged[s].IsAir) staged[s] = new Item();
        bool rename = label != null && label != Storage.name;
        if (!before.Matches(this) || !owns() || !Accessible(actor) || original != Storage.item)
            return "整理提交前授权或库存已改变";
        changed = !original.SequenceEqual(staged) || rename;
        if (!changed) return null;
        Array.Copy(staged, original, original.Length);
        if (rename)
        {
            Storage.name = label!;
            NetMessage.SendData(MessageID.ChestName, number: Index, number2: Tile.X, number3: Tile.Y);
        }
        return null;
    }
}
