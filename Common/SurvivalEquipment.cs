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

    internal static Item SlotItem(Player actor, int slot) =>
        ModAccessorySlots.IsModSlot(slot)
            ? ModAccessorySlots.GetFunctionalItem(actor, slot)
            : slot is >= 0 and < 10 ? actor.armor[slot] : new Item();

    internal static bool Legal(Player actor, Item item, int slot)
    {
        if (!Wearable(item) || item.expertOnly && !Main.expertMode || item.master && !Main.masterMode) return false;
        if (ModAccessorySlots.IsModSlot(slot))
            return ModAccessorySlots.CanEquip(actor, item, slot);
        if (!actor.IsItemSlotUnlockedAndUsable(slot)) return false;
        if (slot < 3) return slot switch
        {
            0 => item.headSlot >= 0, 1 => item.bodySlot >= 0, 2 => item.legSlot >= 0, _ => false
        };
        bool allowMultiWings = ModCompatRegistry.AllowMultipleWings();
        return slot < 10 && item.accessory && ItemLoader.CanEquipAccessory(actor, item, slot, false) &&
            Enumerable.Range(3, 7).Where(i => i != slot && !actor.armor[i].IsAir)
                .All(i => actor.armor[i].type != item.type &&
                    (allowMultiWings || actor.armor[i].wingSlot <= 0 || item.wingSlot <= 0) &&
                    ItemLoader.CanAccessoryBeEquippedWith(actor, actor.armor[i], item)) &&
            !ModAccessorySlots.ConflictsWithModSlots(actor, item, slot);
    }

    internal static int Destination(Player actor, Item item, int? requested = null)
    {
        if (requested.HasValue)
        {
            int target = requested.Value;
            return !SlotItem(actor, target).favorited && Legal(actor, item, target) ? target : -1;
        }
        if (item.accessory)
        {
            int specializedEmpty = ModAccessorySlots.ChooseModDestination(actor, item, specializedOnly: true, emptyOnly: true);
            if (specializedEmpty >= 0) return specializedEmpty;
            int vanillaEmpty = Enumerable.Range(3, 7)
                .FirstOrDefault(i => actor.armor[i].IsAir && !actor.armor[i].favorited && Legal(actor, item, i), -1);
            if (vanillaEmpty >= 0) return vanillaEmpty;
            int generalEmpty = ModAccessorySlots.ChooseModDestination(actor, item, specializedOnly: false, emptyOnly: true);
            if (generalEmpty >= 0) return generalEmpty;
            int specializedReplace = ModAccessorySlots.ChooseModDestination(actor, item, specializedOnly: true, emptyOnly: false);
            if (specializedReplace >= 0) return specializedReplace;
            int vanillaReplace = Enumerable.Range(3, 7)
                .FirstOrDefault(i => !actor.armor[i].favorited && Legal(actor, item, i), -1);
            if (vanillaReplace >= 0) return vanillaReplace;
            return ModAccessorySlots.ChooseModDestination(actor, item, specializedOnly: false, emptyOnly: false);
        }
        return Enumerable.Range(0, 3).Where(i => !actor.armor[i].favorited && Legal(actor, item, i))
            .OrderBy(i => actor.armor[i].IsAir ? 0 : 1).DefaultIfEmpty(-1).First();
    }

    internal static bool TryWear(Player actor, int source, int slot, Item item)
    {
        if (ModAccessorySlots.IsModSlot(slot))
            return ModAccessorySlots.TrySwapWithInventory(actor, source, slot, item);
        if (source is < 0 or >= 50 || item.stack != 1 || !WorldChest.Available(item) ||
            !ReferenceEquals(actor.inventory[source], item) || slot is < 0 or >= 10 || actor.armor[slot].favorited ||
            !Legal(actor, item, slot)) return false;
        (actor.inventory[source], actor.armor[slot]) = (actor.armor[slot], item);
        return true;
    }

    internal static bool TryRemove(Player actor, int slot)
    {
        if (ModAccessorySlots.IsModSlot(slot))
            return ModAccessorySlots.TryRemoveToInventory(actor, slot);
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
        int best = -1, gain = 0;
        for (int i = 0; i < 50; i++)
        {
            Item item = actor.inventory[i];
            if (!WorldChest.Available(item) || item.accessory || !Wearable(item)) continue;
            int slot = Destination(actor, item);
            if (slot is < 0 or >= 3 || item.defense - actor.armor[slot].defense <= gain) continue;
            gain = item.defense - actor.armor[slot].defense;
            best = i;
        }
        return best;
    }

    internal static int AccessoryUpgrade(Player actor, bool travel)
    {
        int best = -1, priority = 0;
        for (int i = 0; i < 50; i++)
        {
            Item item = actor.inventory[i];
            if (!WorldChest.Available(item) || !item.accessory) continue;
            int score = item.ModItem == null
                ? (travel, item.type) switch
                {
                    (true, ItemID.TerrasparkBoots or ItemID.LightningBoots or ItemID.FrostsparkBoots or ItemID.AmphibianBoots) => 5,
                    (true, ItemID.EmpressFlightBooster) => 6,
                    (true, ItemID.HermesBoots or ItemID.CloudinaBottle or ItemID.EoCShield or ItemID.MasterNinjaGear) => 3,
                    (true, ItemID.Aglet) => 1,
                    (false, ItemID.ObsidianShield or ItemID.CobaltShield or ItemID.AnkhShield) when !actor.noKnockback => 4 + item.defense,
                    (false, ItemID.WormScarf or ItemID.BrainOfConfusion or ItemID.MasterNinjaGear or ItemID.EoCShield) => 6,
                    (false, ItemID.CharmofMyths or ItemID.StarVeil or ItemID.CrossNecklace or ItemID.EmpressFlightBooster) => 5,
                    (false, ItemID.TerrasparkBoots or ItemID.LightningBoots or ItemID.FrostsparkBoots or ItemID.AmphibianBoots) => 4,
                    (false, ItemID.RangerEmblem or ItemID.WarriorEmblem or ItemID.SorcererEmblem or ItemID.SummonerEmblem or ItemID.AvengerEmblem or ItemID.StingerNecklace or ItemID.SharkToothNecklace) => 4,
                    (false, ItemID.ManaRegenerationBand) when actor.HeldItem.mana > 0 => 3,
                    (false, ItemID.BandofRegeneration) => 2,
                    (false, ItemID.Shackle) => 1,
                    _ => 0
                }
                : 0;
            if (item.wingSlot > 0 && actor.wingsLogic <= 0)
                score = Math.Max(score, travel ? 5 : 3);
            else if (item.ModItem != null && item.defense > 0)
                score = Math.Max(score, 1 + Math.Min(3, item.defense / 2));
            if (score <= priority) continue;
            int target = Destination(actor, item);
            if (target < 0 || !SlotItem(actor, target).IsAir) continue;
            priority = score;
            best = i;
        }
        return best;
    }

    internal static int WeaponSlot(Player actor, NPC target, bool conserveArrows = false)
    {
        int direction = target.Center.X < actor.Center.X ? -1 : 1;
        var tactics = BossTactics.Read(target);
        float distance = actor.Distance(target.Center);
        int best = -1;
        float bestScore = -1;
        bool ready = false;
        for (int i = 0; i < 50; i++)
        {
            Item item = actor.inventory[i];
            if (item.IsAir || target.reflectsProjectiles && item.shoot > ProjectileID.None ||
                !NativeCombat.CanAttack(actor, item, out var ammo, out int ammoDamage)) continue;
            int remaining = ammo is { consumable: true, stack: <= 3 } ? MultiplayerPickup.Count(actor, ammo.type) : int.MaxValue;
            if (conserveArrows && remaining <= 1) continue;
            bool inRange = LocalCombat.InStrikeRange(actor, target, item, direction);
            if (ready && !inRange) continue;
            var form = CombatWeapon.Form(item);
            int cycle = Math.Max(1, CombatWeapon.Cycle(actor, item));
            // PickAmmo already includes native weapon and class modifiers. Estimate
            // mitigation for ranking only, never write damage back to the actor.
            int damage = ammo == null ? actor.GetWeaponDamage(item) : ammoDamage;
            int defense = Math.Max(0, target.defense - actor.GetWeaponArmorPenetration(item));
            float score = Math.Max(1, damage - defense * .5f) * 60 / cycle;
            if (form == AttackForm.Shot && item.useTime < item.useAnimation && !item.channel)
            {
                int uses = CombatWeapon.BurstUses(actor, item, ammo);
                // Additional rounds may miss a moving target or arrive during immunity.
                score *= 1 + .5f * Math.Min(3, uses - 1);
            }
            if (form == AttackForm.Whip && NativeCombat.HasSummon(actor)) score *= 1.5f;
            if (item.type == ItemID.DaedalusStormbow)
            {
                if (target.type == NPCID.TheDestroyer || target.realLife >= 0 && Main.npc[target.realLife].type == NPCID.TheDestroyer ||
                    LocalCombat.IsWormBoss(target.type))
                    score *= 2.8f;
                else if (target.type == NPCID.Probe)
                    score *= 0.30f;
            }
            if (item.type == ItemID.VortexBeater) score *= 1.6f;
            else if (item.type == ItemID.Phantasm) score *= 3.2f;
            if (actor.selectedItem == i) score *= 1.15f;
            if (form is AttackForm.Shot or AttackForm.ChannelShot)
            {
                if (!tactics.Pressure && distance < LocalCombat.StandOff(actor, item) * .45f) score *= .6f;
            }
            else if (item.mana == 0 && !item.consumable) score *= 1.25f;
            int mana = actor.GetManaCost(item);
            score *= tactics.WeaponFit(item, form, cycle) / (1 + mana * .04f);
            if (mana > 0 && actor.statMana < mana * 2) score *= .55f;
            if (remaining <= 3 || item.consumable && item.stack <= 3) score *= .7f;
            if (form == AttackForm.Charge && (actor.statMana < mana * 3 || target.life <= damage)) score *= .35f;
            if (form == AttackForm.Minion || form == AttackForm.Sentry && (target.boss || target.life > damage * 3))
                score = float.MaxValue;
            if (ready == inRange && (score < bestScore || score == bestScore &&
                (!actor.CanAutoReuseItem(item) || actor.CanAutoReuseItem(actor.inventory[best])))) continue;
            best = i;
            bestScore = score;
            ready = inRange;
        }
        return best;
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
        Item current = SurvivalEquipment.SlotItem(actor, slot);
        Confirmed = (expected.IsAir ? current.IsAir : ReferenceEquals(current, expected)) &&
            (expected.IsAir || SurvivalEquipment.Legal(actor, expected, slot));
        Reply = Confirmed
            ? $"已确认{(expected.IsAir ? "卸下" : "穿戴")}，{ModAccessorySlots.SlotLabel(actor, slot)}，更新后防御 {(int)actor.statDefense}" +
                (string.IsNullOrWhiteSpace(actor.setBonus) ? "" : $"，套装效果 {actor.setBonus}")
            : "装备变化已提交，原生角色更新后未确认目标槽和物品";
    }
}
