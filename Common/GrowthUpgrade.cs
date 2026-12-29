using System;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.GameContent;
using Terraria.ID;

namespace TerrariaPlayerAgent.Common;

// Immutable goal and comparison baseline. PlanRun owns execution and receipts.
internal sealed record GrowthUpgrade(int Type, int Count, int Slot, int Before, int Ore, bool Owned, string Cost, int Score)
{
    internal bool Mining => Type is ItemID.IronPickaxe or ItemID.LeadPickaxe;
    internal bool Supply => Type == ItemID.WoodenArrow;
    internal string Name => Lang.GetItemNameValue(Type);
    internal CraftPlan.Target[] Targets => [new(Type, Count)];
    internal string Summary => $"{Name}×{Count}（{Cost}）";

    internal bool Superseded(Player actor)
    {
        if (Mining)
        {
            int target = ContentSamples.ItemsByType[Type].pick;
            int current = GrowthAdvisor.Pick(actor);
            return current > target || current == target && CraftBatchOrder.Stock(actor, Type, false) == 0;
        }
        if (Supply) return GrowthAdvisor.Arrows(actor) >= Count;
        if (Slot < 0) return false;
        Item worn = SurvivalEquipment.SlotItem(actor, Slot);
        return !worn.IsAir && worn.type != Type &&
            (worn.defense >= ContentSamples.ItemsByType[Type].defense || worn.favorited ||
             !string.IsNullOrEmpty(actor.setBonus));
    }

    internal bool LostProduct(Player actor) => Owned && !CraftBatchOrder.Worn(actor, Type) &&
        CraftBatchOrder.Stock(actor, Type, false) == 0;

    internal bool Verified(Player actor, out string result)
    {
        if (Mining)
        {
            int power = GrowthAdvisor.Pick(actor);
            result = $"镐力 {Before}% → {power}%";
            return actor.HeldItem.type == Type && actor.HeldItem.pick > Before && power > Before;
        }
        if (Supply)
        {
            int arrows = GrowthAdvisor.Arrows(actor);
            result = $"可用箭 {Before} → {arrows}";
            return arrows >= Count;
        }
        if (Slot >= 0)
        {
            Item worn = SurvivalEquipment.SlotItem(actor, Slot);
            result = $"{Name}，{ModAccessorySlots.SlotLabel(actor, Slot)}，当前防御 {(int)actor.statDefense}";
            return worn.type == Type && !worn.IsAir;
        }
        result = $"{Name}，武器伤害 {actor.GetWeaponDamage(actor.HeldItem)}";
        return actor.HeldItem.type == Type && NativeCombat.CanAttack(actor, actor.HeldItem);
    }

    // The preview offer bounds a hypothetical shortage only. It is never passed to the executor.
    internal static GrowthUpgrade? Choose(Player actor, bool combat, bool mining, bool boss, out string reason,
        int only = 0, bool prepared = false)
    {
        int pick = GrowthAdvisor.Pick(actor);
        int arrows = GrowthAdvisor.Arrows(actor);
        bool refreshed = RegisteredRecipes.RefreshStations(actor);
        bool Adjacent(int t) => refreshed && t >= 0 && t < actor.adjTile.Length && actor.adjTile[t];
        var bag = actor.inventory.Take(50);
        bool bow = bag.Any(i => !i.IsAir && i.useAmmo == AmmoID.Arrow);
        bool usableRanged = combat && bag.Any(i => !i.IsAir && CombatWeapon.Form(i) == AttackForm.Shot && NativeCombat.CanAttack(actor, i));
        string gap = "";
        GrowthUpgrade? best = null;
        void Consider(int type, int weight, int slot = -1, int count = 1)
        {
            if (only != 0 && only != type || !ContentSamples.ItemsByType.TryGetValue(type, out var sample)) return;
            bool tool = sample.pick > 0;
            if (tool && (sample.pick - pick < 5 || !NativeMining.SupportedPickaxe(sample))) return;
            if (slot >= 0)
            {
                Item worn = SurvivalEquipment.SlotItem(actor, slot);
                if (SurvivalEquipment.Destination(actor, sample) != slot ||
                    !worn.IsAir && (worn.defense >= sample.defense || !string.IsNullOrEmpty(actor.setBonus))) return;
            }
            int need = type == ItemID.WoodenArrow ? count - actor.inventory.Skip(54).Take(4)
                .Where(i => WorldChest.Available(i) && i.type == type).Sum(i => i.stack) : count;
            bool owned = CraftBatchOrder.Stock(actor, type, false) >= need;
            if (!owned && !bag.Any(i => i.IsAir)) { gap = "背包没有空位，建议先快速堆叠"; return; }
            bool explore = !prepared && type == ItemID.IronPickaxe && pick > 0 && !actor.wet;
            CraftPlan.Offer[] preview = explore ? [new(Point.Zero, ItemID.IronOre, 6)] : [];
            var steps = CraftPlan.Build(actor, type, need, preview, Adjacent, false, null, out string missing, out _,
                replenish: true, refreshed: refreshed, preparedOnly: prepared, preparation: true);
            if (steps == null)
            {
                if (gap.Length == 0 || type == ItemID.IronPickaxe && mining) gap = missing;
                return;
            }
            int ore = steps.Where(s => s.Action == CraftPlan.Kind.Take).Sum(s => s.Count);
            // Subtract intermediate outputs (e.g. smelted bars) from total recipe inputs.
            var inputs = steps.Where(s => s.Allocation != null).SelectMany(s => s.Allocation!)
                .GroupBy(k => k.Key).Select(g => (Type: g.Key, Count: g.Sum(k => k.Value) -
                    steps.Where(s => s.Action == CraftPlan.Kind.Craft && s.Type == g.Key).Sum(s => s.Count)))
                .Where(i => i.Count > 0).ToArray();
            string cost = owned ? "已有成品" : string.Join("、", inputs.Select(i => $"{Lang.GetItemNameValue(i.Type)}×{i.Count}"));
            // Prefer a usable owned item to a new craft. Charge for each raw unit
            // and penalize an uncertain trip more than a station-side craft.
            int score = weight + (tool ? sample.pick - pick : 0) + (owned ? 100 : 0) - inputs.Sum(i => i.Count) - ore * 12;
            if (ore > 0 && FacilityMemory.Current.Exploration.NearestOre(TileID.Iron, actor.Bottom.ToTileCoordinates(), 24) != null)
                score += 8;
            if (best == null || score > best.Score)
                best = new(type, count, slot, tool ? pick : type == ItemID.WoodenArrow ? arrows : (int)actor.statDefense,
                    ore, owned, cost, score);
        }

        if (!mining)
        {
            bool prioritizeCombat = combat && boss;
            int accessory = SurvivalEquipment.AccessoryUpgrade(actor, !prioritizeCombat);
            if (accessory < 0) accessory = SurvivalEquipment.AccessoryUpgrade(actor, prioritizeCombat);
            if (accessory >= 0)
            {
                Item item = actor.inventory[accessory];
                Consider(item.type, Main.hardMode ? 95 : 65, SurvivalEquipment.Destination(actor, item));
            }
            int armor = SurvivalEquipment.ArmorUpgrade(actor);
            if (armor >= 0)
            {
                Item item = actor.inventory[armor];
                Consider(item.type, 75, SurvivalEquipment.Destination(actor, item));
            }
            if (combat && bow && arrows < 10) Consider(ItemID.WoodenArrow, boss ? 155 : 90, count: 100);
            if (combat && !bow && !usableRanged && arrows >= 10) Consider(ItemID.WoodenBow, boss ? 140 : 72);
            foreach (int id in new[] { ItemID.WoodHelmet, ItemID.WoodBreastplate, ItemID.WoodGreaves })
            {
                if (!ContentSamples.ItemsByType.TryGetValue(id, out var piece)) continue;
                int slot = SurvivalEquipment.Destination(actor, piece);
                if (slot >= 0 && SurvivalEquipment.SlotItem(actor, slot).IsAir && piece.defense > 0)
                    Consider(id, 70 + piece.defense * 10 + (boss ? 20 : 0), slot);
            }
        }
        if (!boss)
        {
            int priority = pick == 0 ? 150 : 62;
            Consider(ItemID.IronPickaxe, priority);
            Consider(ItemID.LeadPickaxe, priority);
        }
        reason = mining && pick >= 40 ? $"当前镐力 {pick}%，已达到本轮基础镐目标" :
            gap.Length > 0 ? gap : "当前没有收益明确且可执行的基础升级";
        return best;
    }
}
