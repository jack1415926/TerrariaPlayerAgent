using System;
using System.Collections.Generic;
using System.Linq;
using Terraria;
using Terraria.ID;

namespace TerrariaPlayerAgent.Common;

// Each child uses the normal autonomous executor. Only this order owns the
// one-shot sources, final output reservations and delivery receipts.
internal sealed class CraftBatchOrder(string id, Player actor, CraftPlan.Target[] targets, WorldChest[] sources,
    WorldChest? destination, Player? controller, bool equip, bool returnStock, bool preparedOnly,
    MagicNetwork? network = null, MagicNetwork? store = null, bool replenish = false) : WorldWorkOrder(actor, 54000)
{
    internal static int Stock(Player actor, int type, bool includeAmmo)
    {
        int usable = actor.inventory.Take(WorldChest.InventorySlots)
            .Where(i => i.type == type && WorldChest.Available(i)).Sum(i => i.stack);
        if (includeAmmo && ContentSamples.ItemsByType[type].ammo > 0)
            usable += actor.inventory.Skip(54).Take(4).Where(i => i.type == type && WorldChest.Available(i)).Sum(i => i.stack);
        return usable;
    }

    internal static bool Worn(Player actor, int type) =>
        actor.armor.Take(10).Concat(actor.miscEquips)
            .Concat(ModAccessorySlots.Enumerate(actor, enabledOnly: false).Select(e => e.Item))
            .Any(i => i.type == type && !i.IsAir);

    internal GrowthUpgrade? Growth { get; init; }
    internal bool Preparation { get; init; }
    internal Func<int, AutonomousCraft, string?>? Gather { get; init; }
    private sealed record Parcel(int Slot, Item Expected, int Count, WorldChest? Box, bool Surplus);
    private readonly List<SharedChest> allowances = [];
    private readonly List<object> history = [];
    private readonly List<string> results = [];
    private readonly Dictionary<int, int> boxProducts = [];
    private readonly Dictionary<int, Parcel> surplus = [];
    private readonly HashSet<int> reserved = [];
    private readonly Queue<Parcel> pending = [];
    private readonly TerrainRoute route = new();
    private AutonomousCraft? current;
    private ChestOrder? visit;
    private SharedChest[] grants = [];
    private int inspected, index, made, deposited, dropped, equipped, returned;
    private bool progress, returning, failed;
    private ulong approachUntil;

    internal override string Kind => "craft_batch";
    internal override string Activity => $"制作清单 {index}/{targets.Length}，已制 {made} 项 · " +
        (visit?.Activity ?? current?.Activity ?? (pending.Count > 0 ? "交付" : "规划"));
    internal override string TimeoutReason => "制作清单达到总时限";
    internal bool HasBoxDelivery => boxProducts.Count > 0;
    internal void ObserveEquipment(Player player) => current?.ObserveEquipment(player);
    internal bool CarriesAmmunition => reserved.Concat(surplus.Keys).Any(slot =>
        Actor.inventory[slot] is { ammo: > 0 } or { consumable: true, damage: > 0 });
    internal bool Protects(int slot) => reserved.Contains(slot) || surplus.ContainsKey(slot);
    internal override void ResetRoute()
    {
        route.Clear();
        network?.Reset();
        store?.Reset();
        visit?.ResetRoute();
        current?.Pause();
    }

    internal override object Evidence(WorldWorkResult result) => new
    {
        requested = targets.Select(t => new { key = CraftingRequest.Identity(t.Type), t.Count }).ToArray(),
        sourceCore = network?.Core.ToString(), destinationCore = store?.Core.ToString(),
        networkReceipts = network?.Receipts, storeReceipts = store == network ? null : store?.Receipts,
        inspected, made, deposited, dropped, equipped, returned, history, active = current?.Snapshot(),
        boxDelivery = HasBoxDelivery && destination is { } box ? new
        {
            box.Name, x = box.Tile.X, y = box.Tile.Y,
            items = boxProducts.Select(product => new { itemType = product.Key, quantity = product.Value }).ToArray()
        } : null,
        results = results.ToArray(), pending = pending.Select(p => new { p.Slot, p.Expected.type, p.Count, p.Surplus }).ToArray()
    };

    internal override WorldWorkResult ConfirmOutcome(WorldWorkResult result)
    {
        bool changed = progress || current?.HasProgress == true;
        string receipt = string.Join("；", results);
        string incomplete = pending.Count == 0 ? "" : $"，仍有 {pending.Count} 堆未交付或归还，请核对 AI 背包";
        string? delivery = HasBoxDelivery && destination is { } box
            ? $"已存入「{box.Name}」（{box.Tile.X},{box.Tile.Y}），成品为" +
                string.Join("、", boxProducts.Select(p => $"{Lang.GetItemNameValue(p.Key)}×{p.Value}"))
            : null;
        string summary = $"已制作 {made}/{targets.Length} 项，已装备 {equipped} 项，存入 {deposited} 件，" +
            $"丢出待拾取 {dropped} 件，归还余料 {returned} 件{incomplete}。{receipt}";
        if (delivery != null)
            summary = result.Status == "succeeded"
                ? delivery + (returned > 0 ? $"，另归还余料 {returned} 件。" : "。")
                : $"{delivery}。{summary}";
        string baseDesc = CompanionSpeech.StripTpaPrefix(result.Description).TrimEnd('。');
        return result with
        {
            Status = result.Status == "failed" && changed ? "partial" : result.Status,
            Committed = result.Committed == null ? null : changed,
            Description = baseDesc.Length > 0 ? $"{baseDesc}。{summary}" : summary
        };
    }

    private (bool Success, string Reason)? Visit(WorldChest box, DemoPlayerSystem demo, Func<bool> owns)
    {
        if (visit == null)
        {
            visit = new(Actor, box, "inspect", 0, 0, 0);
            visit.BindChild(Guid.NewGuid().ToString("N"), id, Deadline);
        }
        var result = visit.Advance(demo, owns);
        if (result != null) visit = null;
        return result;
    }

    internal override WorldWorkResult? AdvanceWork(DemoPlayerSystem demo, Func<bool> authorized)
    {
        if (!authorized() || Expired) return new("cancelled", "authorization_lost", "制作授权失效");
        if (Growth?.LostProduct(Actor) == true)
            return new("failed", "growth_product_lost", "原有装备不可用，未改为消耗材料重做");
        if (Growth is { Supply: false } upgrade && upgrade.Superseded(Actor))
            return new("failed", "growth_changed", "已有同等或更合适的装备或补给，停止继续投入");
        if (demo.AttackInputActive || Actor.itemAnimation > 0 || Actor.itemTime > 0) return null;
        if ((network?.Invalid() ?? (store != network ? store?.Invalid() : null)) is string invalid)
            return new("failed", "network_changed", invalid);
        if (Preparation && inspected == 0 && index == 0 && current == null && !returning &&
            targets.All(t => Available(t.Type) >= t.Count || equip && Worn(Actor, t.Type)))
            inspected = sources.Length;
        if (inspected < sources.Length)
        {
            WorldChest box = sources[inspected];
            if (Visit(box, demo, authorized) is not { } observation) return null;
            if (!observation.Success)
            {
                if (!Preparation || sources.Length == 1) return new("failed", "source_unavailable", observation.Reason);
                results.Add($"跳过{box.Name}，{observation.Reason}");
                if (++inspected == sources.Length) grants = allowances.ToArray();
                return null;
            }
            var stock = FacilityMemory.Current.Known.Single(e => e.Tile == box.Tile).Stock!;
            foreach (var group in stock.Where(s => !s.Protected).GroupBy(s => s.Type))
                allowances.Add(new(box, group.Key, group.Sum(s => s.Count)));
            if (++inspected == sources.Length) grants = allowances.ToArray();
            return null;
        }
        // Finish the list before returning products to a network that is also a source.
        if ((store == null || store != network || index == targets.Length) && pending.TryPeek(out var parcel)) return Deliver(parcel, demo, authorized);
        if (index == targets.Length)
        {
            if (returnStock && !returning)
            {
                returning = true;
                foreach (var remainder in surplus.Values) pending.Enqueue(remainder);
                return null;
            }
            if (Preparation && destination == null && controller == null)
                foreach (var goal in targets)
                {
                    if (equip && SurvivalEquipment.Equippable(ContentSamples.ItemsByType[goal.Type]))
                    {
                        if (Worn(Actor, goal.Type) || Actor.HeldItem.type == goal.Type) continue;
                    }
                    else if (Available(goal.Type) >= goal.Count) continue;
                    return new("failed", "stock_changed", $"整备复核未通过：{Lang.GetItemNameValue(goal.Type)}，不重复消耗");
                }
            return failed ? new("failed", "incomplete_list", "清单中有未完成项") :
                dropped > 0 ? new("partial", "handoff_pending", "制作完成，地面交接尚待玩家拾取") :
                new("succeeded", "list_complete", "制作清单完成");
        }

        var target = targets[index];
        bool wear = equip && (!Preparation || SurvivalEquipment.Equippable(ContentSamples.ItemsByType[target.Type]));
        if (Preparation && current == null && wear && Worn(Actor, target.Type))
        {
            results.Add($"{Lang.GetItemNameValue(target.Type)} 已穿戴");
            index++;
            return null;
        }
        if (replenish && current == null && network != null)
        {
            if (network.Approach(demo) is not { } arrival) return null;
            if (!arrival.Success) return new("failed", "network_unreachable", arrival.Reason);
            int need = target.Count - Actor.inventory.Take(50)
                .Where(i => i.type == target.Type && WorldChest.Available(i)).Sum(i => i.stack);
            if (need > 0 && MagicNetwork.Available(network.Read(out _)).Any(i => i.type == target.Type))
            {
                string? error = network.Take(target.Type, need, authorized, out int taken);
                if (error != null || taken <= 0) return new("failed", "material_take", error ?? "网络取料失败");
                progress = true;
                return null;
            }
        }
        current ??= new(id, Actor, target.Type, target.Count, wear, null, replenish: replenish, allowHarvest: Gather != null,
            protectedSlots: reserved, subsequent: targets[(index + 1)..], preparedOnly: preparedOnly, network: network, preparation: Preparation,
            includeAmmo: !Preparation || destination == null && controller == null);
        var before = returnStock ? Actor.inventory.Take(WorldChest.InventorySlots).ToArray() : null;
        string? blocked = null;
        var outcome = current.Advance(demo, authorized, grants, n => blocked = Gather!(n, current));
        if (blocked != null) return new("failed", "wood_budget", blocked);
        progress |= current.HasProgress;
        if (before != null && (current.LastCraft != null || current.LastTake != null))
            AccountSurplus(before, current);
        if (current.Product != null && current.LastCraft == current.Product)
        {
            made++;
            if (!equip) outcome = ("succeeded", current.Product.message);
        }
        if (outcome == null) return null;
        if (outcome.Value.Status == "unknown") return new("unknown", "craft_unknown", outcome.Value.Reason, null);
        string name = $"{Lang.GetItemNameValue(target.Type)}×{target.Count}";
        history.Add(current.Snapshot(outcome.Value.Status, outcome.Value.Reason));
        if (replenish)
        {
            if (current.CraftedRequestedItem) made++;
            if (outcome.Value.Status != "succeeded")
                return new(outcome.Value.Status, "material_gap", $"{name} 备料失败，{outcome.Value.Reason}");
            if (Preparation)
            {
                if (wear)
                {
                    progress = true;
                    equipped++;
                    if (Actor.HeldItem.type == target.Type) reserved.Add(Actor.selectedItem);
                }
                else
                {
                    int needed = target.Count;
                    for (int slot = 0; slot < WorldChest.InventorySlots && needed > 0; slot++)
                    {
                        Item item = Actor.inventory[slot];
                        if (item.type != target.Type || !WorldChest.Available(item)) continue;
                        int amount = Math.Min(item.stack, needed);
                        reserved.Add(slot);
                        surplus.Remove(slot);
                        if (destination != null || controller != null)
                            pending.Enqueue(new(slot, item.Clone(), amount, destination, false));
                        needed -= amount;
                    }
                    if (needed > 0 && (destination != null || controller != null))
                        return new("failed", "delivery_shortfall", "普通背包不足，未从弹药栏交付");
                }
            }
            results.Add($"{name} 已备");
            current = null;
            index++;
            return null;
        }
        if (current.Product?.output is { } product)
        {
            if (equip && outcome.Value.Status == "succeeded")
            {
                equipped++;
                if (Actor.HeldItem.type == product.itemType) reserved.Add(Actor.selectedItem);
            }
            if (!equip)
            {
                foreach (var placement in product.placements)
                {
                    int slot = placement.inventorySlot;
                    reserved.Add(slot);
                    if (destination != null || controller != null || store != null)
                        pending.Enqueue(new(slot, Actor.inventory[slot].Clone(), placement.quantity, destination, false));
                }
            }
            results.Add($"{name} 已制" + (outcome.Value.Status == "succeeded" ? "" : $"，{outcome.Value.Reason}"));
        }
        else results.Add($"{name} 未制，{outcome.Value.Reason}");
        failed |= outcome.Value.Status != "succeeded";
        current = null;
        index++;
        return null;
    }

    private int Available(int type) => Stock(Actor, type, destination == null && controller == null);

    // Credit only quantities observed during a successful child commit. A slot
    // changed by pickup, defense or the player loses its return authorization.
    private void AccountSurplus(Item[] before, AutonomousCraft child)
    {
        for (int slot = 0; slot < before.Length; slot++)
        {
            var old = before[slot];
            Item item = Actor.inventory[slot];
            if (ReferenceEquals(old, item)) continue;
            surplus.Remove(slot, out var previous);
            if (!WorldChest.Available(item) || child.Product?.output?.placements.Any(p => p.inventorySlot == slot) == true)
                continue;
            bool same = old.type == item.type && old.prefix == item.prefix && WorldChest.SameSavedData(old, item);
            if (!same || previous != null && !WorldChest.Equivalent(previous.Expected, old)) previous = null;
            int prior = previous?.Count ?? 0;
            int delta = item.stack - (same ? old.stack : 0);
            if (delta < 0) prior = Math.Max(0, prior + delta);
            if (delta > 0 && (child.LastTake?.Type == item.type ||
                child.Product == null && child.LastCraft?.output?.itemType == item.type)) prior += delta;
            if (prior > 0 && prior <= item.stack)
                surplus[slot] = new(slot, item.Clone(), prior, child.LastTake?.Target ?? previous?.Box ?? (network == null ? sources[0] : null), true);
        }
    }

    private WorldWorkResult? Deliver(Parcel parcel, DemoPlayerSystem demo, Func<bool> owns)
    {
        if (!WorldChest.Equivalent(parcel.Expected, Actor.inventory[parcel.Slot]))
            return new("failed", "delivery_changed", "交付槽已改变，未用同类物品替代");
        if (parcel.Box == null && (parcel.Surplus ? network : store) is { } targetNetwork)
        {
            if (targetNetwork.Approach(demo) is not { } arrival) return null;
            if (!arrival.Success) return new("failed", "network_unavailable", arrival.Reason);
            var error = targetNetwork.Deposit(parcel.Slot, parcel.Expected, parcel.Count, owns, out int count);
            if (parcel.Surplus) returned += count;
            else deposited += count;
            if (error != null) return new("failed", "network_deposit", error);
        }
        else if (parcel.Box is { } box)
        {
            if (Visit(box, demo, owns) is not { } arrival) return null;
            if (!arrival.Success) return new("failed", "delivery_unavailable", arrival.Reason);
            string? error = box.Deposit(Actor, parcel.Slot, parcel.Expected, box.ObserveStock(null), owns, parcel.Count);
            if (error != null) return new("failed", "delivery_rejected", error);
            if (parcel.Surplus) returned += parcel.Count;
            else
            {
                deposited += parcel.Count;
                boxProducts[parcel.Expected.type] = boxProducts.GetValueOrDefault(parcel.Expected.type) + parcel.Count;
            }
            FacilityMemory.Current.Observe(box, readStock: true);
        }
        else
        {
            if (controller == null || !controller.active || controller.dead || Main.player[controller.whoAmI] != controller)
                return new("failed", "recipient_changed", "领取人已变化");
            if (!Actor.WithinRange(controller.Center, 96))
            {
                if (approachUntil == 0) approachUntil = Main.GameUpdateCount + 1200;
                if (Main.GameUpdateCount < approachUntil && route.Advance(demo, Actor, controller.Bottom, 48, 40,
                    findDetour: true) == RouteProgress.Moving) return null;
                return new("failed", "recipient_unreachable", "未能到达领取人身边，成品留在背包");
            }
            demo.Stop();
            if (!controller.ItemSpace(parcel.Expected).CanTakeItemToPersonalInventory ||
                !WorldNpcShop.CanFitInInventory(controller, parcel.Expected, parcel.Count))
                return new("failed", "recipient_full", "领取人背包容量不足，成品留在 AI 背包");
            if (!MultiplayerInventory.TryDrop(Actor, controller, [parcel.Slot], parcel.Count, demo.Stop, demo,
                out string reply, () => owns() && controller.active && !controller.dead && Actor.WithinRange(controller.Center, 96)))
                return new("failed", "handoff_failed", reply);
            dropped += parcel.Count;
            approachUntil = 0;
            route.Clear();
        }
        if (Preparation) progress = true;
        reserved.Remove(parcel.Slot);
        pending.Dequeue();
        return null;
    }
}
