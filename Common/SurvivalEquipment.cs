using System;
using System.Linq;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace TerrariaPlayerAgent.Common;

internal static class SurvivalEquipment
{
    internal static readonly string[] MiscNames = ["宠物", "照明宠物", "矿车", "坐骑", "抓钩"];

    internal static int MiscSlot(Item item)
    {
        if (item.IsAir || item.stack != 1 || item.maxStack != 1) return -1;
        if (item.mountType >= MountID.Rudolph && item.mountType < MountID.Sets.Cart.Length)
            return MountID.Sets.Cart[item.mountType] ? 2 : 3;
        if (item.shoot > ProjectileID.None && Main.projHook[item.shoot]) return 4;
        if (item.buffType <= 0 || item.buffType >= BuffLoader.BuffCount) return -1;
        return Main.lightPet[item.buffType] ? 1 : Main.vanityPet[item.buffType] ? 0 : -1;
    }

    internal static bool Rideable(Item item) => MiscSlot(item) == 3 &&
        item.mountType >= MountID.Rudolph && item.mountType < MountLoader.MountCount &&
        (item.mountType >= MountID.Sets.Cart.Length || !MountID.Sets.Cart[item.mountType]);

    internal static bool IsNavigableMount(int mountType) =>
        mountType >= MountID.Rudolph && mountType < MountLoader.MountCount &&
        mountType != MountID.Drill;

    private static readonly int[] FairyBuffs = [BuffID.FairyBlue, BuffID.FairyRed, BuffID.FairyGreen];
    // The first three bits in the existing mirror packet keep their original meanings.
    internal static readonly int[] PetBuffs = [BuffID.Puppy, BuffID.ShadowOrb, BuffID.Wisp, .. FairyBuffs];

    internal static int PetProjectile(int buff) => buff switch
    {
        BuffID.Puppy => ProjectileID.Puppy,
        BuffID.ShadowOrb => ProjectileID.ShadowOrb,
        BuffID.Wisp => ProjectileID.Wisp,
        BuffID.FairyBlue => ProjectileID.BlueFairy,
        BuffID.FairyRed => ProjectileID.PinkFairy,
        BuffID.FairyGreen => ProjectileID.GreenFairy,
        _ => 0
    };

    internal static bool IsPetProjectile(int projectile) =>
        projectile > 0 && PetBuffs.Any(buff => PetProjectile(buff) == projectile);

    internal static bool MatchesPetProjectile(int buff, int projectile) =>
        projectile > 0 && (Array.IndexOf(FairyBuffs, buff) >= 0
            ? FairyBuffs.Any(color => PetProjectile(color) == projectile)
            : PetProjectile(buff) == projectile);

    internal static bool HasPetBuff(Player actor, int buff) =>
        buff == BuffID.FairyBlue ? FairyBuffs.Any(actor.HasBuff) : actor.HasBuff(buff);

    internal static bool PetBuffImmune(Player actor, int buff) =>
        buff == BuffID.FairyBlue ? FairyBuffs.All(color => actor.buffImmune[color]) : actor.buffImmune[buff];

    internal static void ClearPetBuff(Player actor, int buff)
    {
        if (buff == BuffID.FairyBlue)
        {
            // UpdatePetLight chooses one of the three colors for this equipped buff.
            foreach (int color in FairyBuffs) actor.ClearBuff(color);
        }
        else if (PetProjectile(buff) > 0) actor.ClearBuff(buff);
    }

    internal static void UpdatePets(Player actor)
    {
        // Player.Update skips both equipment handlers on remote slots.
        for (int slot = 0; slot < 2; slot++)
        {
            Item item = actor.miscEquips[slot];
            if (actor.hideMisc[slot] || MiscSlot(item) != slot || item.ModItem != null ||
                PetProjectile(item.buffType) == 0 || HasPetBuff(actor, item.buffType)) continue;
            if (slot == 0) actor.UpdatePet(actor.whoAmI);
            else actor.UpdatePetLight(actor.whoAmI);
        }
    }

    internal static bool SwapMisc(Player actor, int slot, int source)
    {
        if (slot is < 0 or > 4 || source is < -1 or >= 50) return false;
        Item old = actor.miscEquips[slot];
        if (!old.IsAir && !WorldChest.Available(old)) return false;
        if (source == -1)
        {
            if (old.IsAir) return false;
            source = Array.FindIndex(actor.inventory, 0, 50, i => i.IsAir);
            if (source < 0) return false;
        }
        else
        {
            Item next = actor.inventory[source];
            if (!WorldChest.Available(next) || MiscSlot(next) != slot ||
                next.expertOnly && !Main.expertMode || next.master && !Main.masterMode) return false;
        }
        (actor.miscEquips[slot], actor.inventory[source]) = (actor.inventory[source], old);
        if (slot < 2)
        {
            actor.hideMisc[slot] = true;
            ClearPetBuff(actor, old.buffType);
        }
        return true;
    }

    internal static bool Handheld(Item item) => item.maxStack == 1 &&
        (item.damage > 0 || item.pick > 0 || item.axe > 0 || item.hammer > 0);
    internal static bool Wearable(Item item) => item.maxStack == 1 && !item.vanity &&
        (item.headSlot >= 0 || item.bodySlot >= 0 || item.legSlot >= 0 || item.accessory);
    internal static bool Equippable(Item item) => Handheld(item) || Wearable(item);

    internal static bool Legal(Player actor, Item item, int slot)
    {
        if (!Wearable(item) || !actor.IsItemSlotUnlockedAndUsable(slot) ||
            item.expertOnly && !Main.expertMode || item.master && !Main.masterMode) return false;
        if (slot < 3) return slot switch
        {
            0 => item.headSlot >= 0, 1 => item.bodySlot >= 0, 2 => item.legSlot >= 0, _ => false
        };
        return slot < 10 && item.accessory && ItemLoader.CanEquipAccessory(actor, item, slot, false) &&
            Enumerable.Range(3, 7).Where(i => i != slot && !actor.armor[i].IsAir)
                .All(i => actor.armor[i].type != item.type &&
                    (actor.armor[i].wingSlot <= 0 || item.wingSlot <= 0) &&
                    ItemLoader.CanAccessoryBeEquippedWith(actor, actor.armor[i], item));
    }

    internal static int Destination(Player actor, Item item, int? requested = null) =>
        Enumerable.Range(0, 10).Where(i => (!requested.HasValue || requested == i) &&
            !actor.armor[i].favorited && Legal(actor, item, i))
        .OrderBy(i => actor.armor[i].IsAir ? 0 : 1).DefaultIfEmpty(-1).First();

    internal static bool TryWear(Player actor, int source, int slot, Item item)
    {
        if (source is < 0 or >= 50 || item.stack != 1 || !WorldChest.Available(item) ||
            !ReferenceEquals(actor.inventory[source], item) || slot is < 0 or >= 10 || actor.armor[slot].favorited ||
            !Legal(actor, item, slot)) return false;
        (actor.inventory[source], actor.armor[slot]) = (actor.armor[slot], item);
        return true;
    }

    internal static bool TryRemove(Player actor, int slot)
    {
        if (slot is < 0 or >= 10 || !WorldChest.Available(actor.armor[slot])) return false;
        int empty = Array.FindIndex(actor.inventory, 0, 50, item => item.IsAir);
        if (empty < 0) return false;
        (actor.inventory[empty], actor.armor[slot]) = (actor.armor[slot], actor.inventory[empty]);
        return true;
    }

    internal static int ArmorUpgrade(Player actor)
    {
        // Preserve ongoing set bonuses. Handle clear upgrades and empty slots while idle.
        if (!string.IsNullOrEmpty(actor.setBonus)) return -1;
        return Enumerable.Range(0, 50).FirstOrDefault(i =>
        {
            Item item = actor.inventory[i];
            if (!WorldChest.Available(item) || item.ModItem != null || item.accessory || !Wearable(item)) return false;
            int slot = Destination(actor, item);
            return slot is >= 0 and < 3 && item.defense > actor.armor[slot].defense;
        }, -1);
    }

    internal static int AccessoryUpgrade(Player actor, bool travel) =>
        Enumerable.Range(0, 50).Where(i =>
        {
            Item item = actor.inventory[i];
            if (!WorldChest.Available(item) || !item.accessory || item.ModItem != null) return false;
            int target = Destination(actor, item);
            if (target < 0 || !actor.armor[target].IsAir) return false;
            return travel ? item.type is ItemID.HermesBoots or ItemID.CloudinaBottle or ItemID.Aglet :
                item.type is ItemID.BandofRegeneration or ItemID.Shackle;
        }).DefaultIfEmpty(-1).First();

    internal static int WeaponSlot(Player actor, NPC target, bool conserveArrows = false)
    {
        int direction = target.Center.X < actor.Center.X ? -1 : 1;
        var tactics = BossTactics.Read(target);
        return Enumerable.Range(0, 50).Where(i =>
        {
            Item item = actor.inventory[i];
            return NativeCombat.CanAttack(actor, item, out var ammo) &&
                !(tactics.Known && target.reflectsProjectiles && item.shoot > ProjectileID.None) &&
                (!conserveArrows || ammo == null || MultiplayerPickup.Count(actor, ammo.type) > 1);
        })
            .OrderByDescending(i => LocalCombat.InStrikeRange(actor, target, actor.inventory[i], direction))
            .ThenByDescending(i =>
            {
                Item item = actor.inventory[i];
                float distance = actor.Distance(target.Center);
                int cycle = Math.Max(1, CombatWeapon.Cycle(actor, item));
                var form = CombatWeapon.Form(item);
                if (form == AttackForm.Minion || form == AttackForm.Sentry && (target.boss || target.life > actor.GetWeaponDamage(item) * 3))
                    return float.MaxValue;
                float damagePerSecond = 60f * actor.GetWeaponDamage(item) / cycle;
                if (form == AttackForm.Whip && NativeCombat.HasSummon(actor)) damagePerSecond *= 1.5f;
                float switchCost = actor.selectedItem == i ? 1.15f : 1f;
                bool shot = CombatWeapon.Form(item) == AttackForm.Shot;
                float rangeFit = !tactics.Pressure && shot && distance < LocalCombat.StandOff(actor, item) * 0.45f ? 0.6f : 1f;
                if (!shot && item.mana == 0 && !item.consumable) rangeFit *= 1.25f;
                return damagePerSecond * switchCost * rangeFit * tactics.WeaponFit(actor, item, form, cycle) / (1f + actor.GetManaCost(item) * 0.04f);
            })
            .ThenByDescending(i => actor.CanAutoReuseItem(actor.inventory[i]))
            .DefaultIfEmpty(-1).First();
    }
}

internal sealed class EquipmentCheck(Player actor, int slot, Item expected, bool? dismissPet = null)
{
    private readonly ulong deadline = Main.GameUpdateCount + 120;
    internal Player Actor => actor;
    internal string? Reply { get; private set; }
    internal bool Confirmed { get; private set; }

    internal void Observe()
    {
        if (dismissPet is bool dismiss)
        {
            bool exists = Main.projectile.Any(p => p.active && p.owner == actor.whoAmI &&
                SurvivalEquipment.MatchesPetProjectile(expected.buffType, p.type));
            Confirmed = ReferenceEquals(actor.miscEquips[slot], expected) &&
                SurvivalEquipment.HasPetBuff(actor, expected.buffType) != dismiss && exists != dismiss;
            if (Confirmed || Main.GameUpdateCount >= deadline)
                Reply = Confirmed ? $"已确认{(dismiss ? "解除" : "召唤")}{SurvivalEquipment.MiscNames[slot]}" :
                    "宠物增益与所属实体未完整确认";
            return;
        }
        Confirmed = ReferenceEquals(actor.armor[slot], expected) &&
            (expected.IsAir || SurvivalEquipment.Legal(actor, expected, slot));
        Reply = Confirmed
            ? $"已确认{(expected.IsAir ? "卸下" : "穿戴")}，装备槽 {slot}，更新后防御 {(int)actor.statDefense}" +
                (string.IsNullOrWhiteSpace(actor.setBonus) ? "" : $"，套装效果 {actor.setBonus}")
            : "装备变化已提交，原生角色更新后未确认目标槽和物品";
    }
}
