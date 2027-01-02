using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace TerrariaPlayerAgent.GameplaySelfCheck;

internal sealed partial class GameplayFixture
{
    internal void RunSurvival()
    {
        Terraria.Main.maxTilesX = Terraria.Main.maxTilesY = 256;
        Terraria.Main.tile = (Tilemap)Activator.CreateInstance(typeof(Tilemap), all, null, new object[] {(ushort)256, (ushort)256}, null)!;
        object facilities = asm.GetType("TerrariaPlayerAgent.Common.FacilityMemory")!.GetProperty("Current", all)!.GetValue(null)!;
        Call(facilities, "ClearWorld");
        for (int x = 10; x <= 120; x++) ConstructionTile(x, 87, TileID.Stone);
        Check(WorldGen.PlaceObject(84, 86, TileID.Furnaces, mute: true) &&
            WorldGen.PlaceObject(16, 86, TileID.Anvils, mute: true), "native fixture installs distant stations");
        Call(facilities, "ObserveStation", new Point(83, 85));
        Call(facilities, "ObserveStation", new Point(16, 86));
        actor.position = new Vector2(50 * 16, 87 * 16 - actor.height);
        for (int i = 0; i < 50; i++) actor.inventory[i] = new Item();
        actor.inventory[0] = new Item(ItemID.IronOre) { stack = 24 };
        Order($"autocraft {ItemID.IronBroadsword} 1 equip");
        Step();
        actor.position = new Vector2(87 * 16, 87 * 16 - actor.height);
        Step(36);
        Step(36);
        Check(Stock(ItemID.IronBar) == 8 && Property(tasks, "CurrentGoalId") != null && actor.controlLeft,
            "moving to the furnace keeps the remembered anvil in the original task range");
        actor.position = new Vector2(19 * 16, 87 * 16 - actor.height);
        for (int i = 0; i < 12 && Property(tasks, "CurrentGoalId") != null; i++) Step(36);
        Check(Auto().GetProperty("status").GetString() == "succeeded" && Stock(ItemID.IronBar) == 0 &&
            actor.HeldItem.type == ItemID.IronBroadsword, "separated workstations complete one craft and equip order");

        foreach (int type in new[] { ItemID.LesserHealingPotion, ItemID.LesserManaPotion, ItemID.IronskinPotion, ItemID.Apple,
            ItemID.LifeCrystal, ItemID.ManaCrystal, ItemID.LifeFruit, ItemID.WoodHelmet, ItemID.WoodBreastplate, ItemID.WoodGreaves,
            ItemID.Shackle, ItemID.AmethystStaff, ItemID.FlamingArrow })
        {
            ContentSamples.ItemsByType.TryAdd(type, new Item(type));
            ContentSamples.ItemPersistentIdsByNetIds.TryAdd(type, $"Fixture/{type}");
        }
        actor.statLifeMax = actor.statLifeMax2 = 100;
        actor.statManaMax = actor.statManaMax2 = 20;
        actor.statLife = 42;
        actor.statMana = 0;
        actor.potionDelay = 0;
        for (int i = 0; i < 50; i++) actor.inventory[i] = new Item();
        actor.inventory[0] = new Item(ItemID.WoodenSword);
        actor.inventory[1] = new Item(ItemID.LesserHealingPotion) { stack = 2 };
        actor.selectedItem = 0;
        void FinishItemUse()
        {
            actor.itemAnimation = actor.itemTime = actor.reuseDelay = 0;
            Step();
        }
        void PressItemUse()
        {
            Step();
            Check(actor.controlUseItem, "authorized survival order produces native use input");
            Call(actor, "ItemCheck_Inner");
        }
        Terraria.Main.projHook[ProjectileID.Hook] = true;
        for (int i = 0; i < Terraria.Main.dust.Length; i++) Terraria.Main.dust[i] ??= new Dust();
        Item hook12 = actor.inventory[7] = new Item(ItemID.GrapplingHook);
        Order("装备抓钩");
        Check(ReferenceEquals(actor.miscEquips[4], hook12) && actor.inventory[7].IsAir, "functional hook uses the original item");
        Item otherHook = actor.inventory[7] = new Item(ItemID.GrapplingHook);
        Order("gear equip 7");
        Check(ReferenceEquals(actor.miscEquips[4], otherHook) && ReferenceEquals(actor.inventory[7], hook12),
            "functional replacement returns the exact old item");
        otherHook.favorited = true;
        Check(Goal("卸下抓钩", out _) is false && ReferenceEquals(actor.miscEquips[4], otherHook), "protected hook cannot be removed");
        otherHook.favorited = false;
        Order("卸下抓钩");
        Check(actor.miscEquips[4].IsAir && actor.inventory.Count(i => ReferenceEquals(i, otherHook)) == 1,
            "unequip conserves hook");
        actor.inventory[2] = new Item();
        actor.inventory[7] = new Item(ItemID.RecallPotion, 2);
        actor.selectedItem = 7;
        var beforeRecall = actor.position;
        Order("使用回忆药水");
        PressItemUse();
        Check(actor.itemAnimation > 0 && actor.position == beforeRecall, "return waits for native animation");
        Order("停止");
        for (int t = 0; t < 50; t++) Call(actor, "ItemCheck_Inner");
        Check(actor.position == beforeRecall && actor.inventory[7].stack == 2, "stopping a selected recall cancels delayed spawn and debit");
        actor.inventory[7] = new Item();
        actor.selectedItem = 0;
        FinishItemUse();
        int humanLife = owner.statLife, humanMana = owner.statMana;
        Check(Goal($"use {ItemID.LesserHealingPotion}?", out _) is false, "consumable question is read-only");
        Order($"use {ItemID.LesserHealingPotion}");
        PressItemUse();
        Check(actor.statLife == 92 && actor.inventory[1].stack == 1 && actor.potionDelay > 0 &&
            actor.HasBuff(BuffID.PotionSickness), "native potion heals, consumes one and starts potion sickness");
        FinishItemUse();
        Check(actor.selectedItem == 0 && Goal($"use {ItemID.LesserHealingPotion}", out _) is false,
            "healing restores selection and respects potion cooldown");

        actor.statManaMax2 = 100;
        actor.inventory[2] = new Item(ItemID.LesserManaPotion) { stack = 2 };
        Order($"use {ItemID.LesserManaPotion}");
        PressItemUse();
        Check(actor.statMana > 0 && actor.inventory[2].stack == 1 && actor.HasBuff(BuffID.ManaSickness),
            "native mana potion consumes one and applies mana sickness");
        FinishItemUse();
        actor.inventory[3] = new Item(ItemID.IronskinPotion);
        Order($"use {ItemID.IronskinPotion}");
        PressItemUse();
        Check(actor.inventory[3].IsAir && actor.HasBuff(BuffID.Ironskin), "native buff potion applies its registered buff");
        FinishItemUse();
        int ironSkinSlot = actor.FindBuffIndex(BuffID.Ironskin);
        int ironSkinTicks = actor.buffTime[ironSkinSlot];
        Call(actor, "UpdateBuffs", actor.whoAmI);
        Check(actor.buffTime[ironSkinSlot] == ironSkinTicks - 1, "virtual player's buff duration advances through native tick logic");
        actor.inventory[3] = new Item(ItemID.Apple);
        Order($"use {ItemID.Apple}");
        PressItemUse();
        Check(actor.inventory[3].IsAir && actor.HasBuff(ContentSamples.ItemsByType[ItemID.Apple].buffType), "native food consumes and applies fed state");
        FinishItemUse();

        actor.ConsumedLifeCrystals = actor.ConsumedManaCrystals = actor.ConsumedLifeFruit = 0;
        actor.inventory[3] = new Item(ItemID.LifeFruit);
        Check(Goal($"use {ItemID.LifeFruit}", out _) is false && actor.inventory[3].type == ItemID.LifeFruit,
            "life fruit keeps the native life crystal prerequisite");
        actor.inventory[3] = new Item(ItemID.LifeCrystal);
        Order("使用生命水晶");
        PressItemUse();
        Check(actor.inventory[3].IsAir && actor.ConsumedLifeCrystals == 1 && actor.statLifeMax == 120 &&
            owner.statLife == humanLife, "native life crystal consumes once and only changes the AI's growth");
        FinishItemUse();
        actor.inventory[3] = new Item(ItemID.ManaCrystal);
        Order($"use {ItemID.ManaCrystal}");
        PressItemUse();
        Check(actor.inventory[3].IsAir && actor.ConsumedManaCrystals == 1 && actor.statManaMax == 40 &&
            owner.statMana == humanMana, "native mana crystal consumes once and only changes the AI's growth");
        FinishItemUse();

        actor.inventory[3] = new Item(ItemID.LesserHealingPotion) { stack = 2 };
        actor.potionDelay = 0;
        actor.DelBuff(actor.FindBuffIndex(BuffID.PotionSickness));
        actor.statLife = 110; actor.statLifeMax2 = actor.statLifeMax;
        Step(65);
        Check(!actor.controlUseItem && actor.inventory[3].stack == 2, "automatic recovery saves potions for a meaningful deficit");
        actor.statLife = 22;
        actor.inventory[1].favorited = true;
        actor.position = new Vector2(64 * 16, 87 * 16 - actor.height);
        actor.inventory[4] = new Item(ItemID.Wood) { stack = 3 };
        Order("在 62 86 放置木材");
        Step(13);
        Check(actor.controlUseItem && actor.HeldItem == actor.inventory[3] && !Has(62, 86, TileID.WoodBlock),
            "emergency healing takes precedence over authorized construction and skips protected stock");
        Call(actor, "ItemCheck_Inner");
        Check(actor.statLife == 72 && actor.inventory[3].stack == 1 && actor.inventory[1].stack == 1,
            "automatic recovery commits exactly one native potion");
        FinishItemUse();
        Step(90);
        CompleteConstruction("construction after emergency recovery");
        Check(Has(62, 86, TileID.WoodBlock) && actor.inventory[4].stack == 2,
            "construction resumes after emergency recovery");
        actor.inventory[6] = new Item(ItemID.LesserManaPotion);
        actor.statMana = 0;
        Order($"use {ItemID.LesserManaPotion}");
        Order("停止");
        Step();
        Check(!actor.controlUseItem && actor.inventory[6].type == ItemID.LesserManaPotion && actor.statMana == 0,
            "stop cancels an unpressed consumable order");
        int handBeforePotion = actor.selectedItem;
        Order($"use {ItemID.LesserManaPotion}");
        Step();
        int potionSlot = actor.selectedItem;
        int potionCount = actor.HeldItem.stack;
        Pipe("host-heartbeat");
        Order("让模型向右走三秒");
        var duringPotion = Poll();
        Check(potionSlot != handBeforePotion && actor.controlUseItem && actor.HeldItem.type == ItemID.LesserManaPotion &&
            !Accepted(Pipe("/tpa right 1", duringPotion)),
            "model takeover waits while a consumable owns the selected slot");
        Order("停止");
        Step();
        Check(actor.selectedItem == handBeforePotion && !actor.controlUseItem && !actor.controlRight &&
            actor.inventory[potionSlot].type == ItemID.LesserManaPotion && actor.inventory[potionSlot].stack == potionCount &&
            !Accepted(Pipe("/tpa right 1", duringPotion)),
            "stop restores selection before invalidating authority and rejects late model input");

        int previousLife = actor.statLife, previousPotionDelay = actor.potionDelay;
        actor.statLife = 22;
        actor.potionDelay = 0;
        Field(tasks, "nextSurvivalCheck", Terraria.Main.GameUpdateCount);
        Pipe("host-heartbeat");
        Order("让模型向右走三秒");
        var interruptedMove = Poll();
        Check(Accepted(Pipe("/tpa right 1", interruptedMove)), "model movement starts before the healing safety check");
        Step();
        var healingPreemption = TaskState();
        Check(healingPreemption.GetProperty("modelActionInterrupted").GetBoolean() &&
            !healingPreemption.GetProperty("modelInputActive").GetBoolean() &&
            healingPreemption.GetProperty("inputOwner").GetString() == "survival" && actor.controlUseItem && !actor.controlRight &&
            healingPreemption.GetProperty("goalId").GetString() == interruptedMove.GetProperty("id").GetString(),
            "emergency healing preempts model movement without falsely finalizing the goal");
        Order("停止");
        actor.statLife = previousLife;
        actor.potionDelay = previousPotionDelay;

        for (int i = 0; i < 10; i++) actor.armor[i] = new Item();
        var helmet = new Item(ItemID.WoodHelmet);
        var ward = new Item(ItemID.Shackle);
        ward.Prefix(PrefixID.Warding);
        actor.inventory[7] = helmet;
        actor.inventory[8] = ward;
        void ApplyNativeEquipment()
        {
            Call(actor, "ResetEffects");
            Call(actor, "UpdateEquips", actor.whoAmI);
            Call(actor, "UpdateArmorSets", actor.whoAmI);
            Step();
        }
        Check(Goal("gear equip 7 1", out _) is false, "helmet cannot occupy the chest slot");
        Order("gear equip 7 0");
        ApplyNativeEquipment();
        Check(ReferenceEquals(actor.armor[0], helmet) && (int)actor.statDefense >= helmet.defense &&
            ((string)Call(tasks, "DescribeActivity")!).Contains("已确认穿戴"),
            "native character update verifies the equipped helmet and its defense");
        var ironHelmet = new Item(ItemID.IronHelmet);
        actor.inventory[7] = ironHelmet;
        Order("gear equip 7 0");
        ApplyNativeEquipment();
        Check(ReferenceEquals(actor.armor[0], ironHelmet) && ReferenceEquals(actor.inventory[7], helmet),
            "replacing armor returns the actual previous item to the source slot");
        Order("gear equip 8 3");
        ApplyNativeEquipment();
        Check(ReferenceEquals(actor.armor[3], ward) && ward.prefix == PrefixID.Warding &&
            (int)actor.statDefense >= ironHelmet.defense + ward.defense + 4,
            "native accessory update applies the actual Warding item and its prefix bonus");
        actor.inventory[9] = new Item(ItemID.Shackle);
        Check(Goal("gear equip 9 4", out _) is false && Goal("gear equip 9 8", out _) is false,
            "duplicate accessories and locked slots cannot be equipped");
        for (int i = 0; i < 50; i++)
            if (actor.inventory[i].IsAir) actor.inventory[i] = new Item(ItemID.Wood);
        Check(Goal("gear remove 3", out _) is false && ReferenceEquals(actor.armor[3], ward),
            "full ordinary inventory prevents unequipping without loss");
        actor.inventory[49].TurnToAir();
        Order("gear remove 3");
        ApplyNativeEquipment();
        Check(actor.armor[3].IsAir && ReferenceEquals(actor.inventory[49], ward) &&
            (int)actor.statDefense < ironHelmet.defense + ward.defense + 4, "unequip preserves the exact accessory and removes the effect");

        for (int i = 0; i < 50; i++) actor.inventory[i] = new Item();
        actor.inventory[0] = new Item(ItemID.WoodenSword);
        actor.inventory[1] = new Item(ItemID.Wood) { stack = 40 };
        Check(WorldGen.PlaceObject(65, 86, TileID.WorkBenches, mute: true), "survival fixture installs a native workbench");
        Order($"autocraft {ItemID.WoodBreastplate} 1 equip");
        for (int i = 0; i < 10 && Property(tasks, "CurrentGoalId") != null; i++) { Step(15); ApplyNativeEquipment(); }
        Check(Auto().GetProperty("status").GetString() == "succeeded" &&
            actor.armor[1].type == ItemID.WoodBreastplate && Stock(ItemID.WoodBreastplate) == 0,
            "registered crafting equips the exact newly made armor after native refresh");

        Chest aid = Terraria.Main.chest[NewBox(59, "整备箱", ItemID.LesserHealingPotion, 5)];
        actor.position = new Vector2(57 * 16, 87 * 16 - actor.height);
        actor.inventory[2] = new Item(ItemID.LesserHealingPotion);
        Order("附近有哪些宝箱");
        Check(Goal("附近有哪些宝箱", out var restockList) is true && restockList.Contains("整备箱"),
            "restock fixture discovers the supply chest from a clear standing position");
        DriveAuto($"restock {ItemID.LesserHealingPotion} 3", "failed");
        Check(aid.item[0].stack == 5, "restocking cannot infer permission from a visible chest");
        DriveAuto("补给 次级治疗药水 3，授权从整备箱取最多两瓶弱效治疗药水");
        Check(aid.item[0].stack == 3 && Stock(ItemID.LesserHealingPotion) == 3,
            "one-order Chinese authorization takes exactly the deficit without a separate grant");
        Check(Goal("共享授权", out var grantsAfterRestock) is true && grantsAfterRestock.Contains("当前无"),
            "one-order restock authorization does not survive the order");
        DriveAuto($"restock {ItemID.LesserHealingPotion} 3");
        Check(aid.item[0].stack == 3 && Auto().GetProperty("completed").GetArrayLength() == 0,
            "restocking twice to the same target spends nothing after the first order");
        actor.position = new Vector2(65 * 16, 87 * 16 - actor.height);
        actor.inventory[3] = new Item(ItemID.StoneBlock) { stack = 5 };
        DriveAuto($"restock {ItemID.WoodenArrow} 30");
        Check(Stock(ItemID.WoodenArrow) >= 30 && Auto().GetProperty("completed").GetArrayLength() == 1,
            "one bounded restock uses the registered arrow recipe when there is no shared ammo");

        actor.inventory[5] = new Item(ItemID.WoodenBow);
        actor.inventory[6] = new Item(ItemID.FlamingArrow) { stack = 3 };
        actor.inventory[7] = new Item(ItemID.AmethystStaff);
        for (int i = 54; i <= 57; i++) actor.inventory[i] = new Item();
        Order("gear ammo 6 54");
        var combatType = asm.GetType("TerrariaPlayerAgent.Common.NativeCombat")!;
        var canAttack = combatType.GetMethod("CanAttack", all, [typeof(Player), typeof(Item)])!;
        bool CanAttack(Item item) => (bool)canAttack.Invoke(null, [actor, item])!;
        Check(actor.ChooseAmmo(actor.inventory[5]).type == ItemID.FlamingArrow && CanAttack(actor.inventory[5]),
            "bow resource check follows native ammo slot precedence and admits flaming arrows");
        actor.inventory[54].favorited = true;
        actor.statMana = 0;
        Check(!CanAttack(actor.inventory[5]) && !CanAttack(actor.inventory[7]) && CanAttack(actor.inventory[0]),
            "protected native ammo and empty mana leave melee as the viable fallback");
        actor.inventory[54].favorited = false;
        actor.statMana = actor.statManaMax2 = 40;
        Check(CanAttack(actor.inventory[7]), "staff is eligible again after actual mana is available");

        Call(demo, "SelectItem", 5);
        Call(demo, "Attack", 1, 1, actor.Center + new Vector2(120, 0), null);
        Step();
        Call(actor, "ItemCheck_Inner");
        var findShot = combatType.GetMethod("FindWeaponShot", all)!;
        Check(actor.inventory[54].stack == 2 && Terraria.Main.projectile.Any(p =>
            p.active && p.owner == actor.whoAmI && p.type == ProjectileID.FireArrow && findShot.Invoke(null, new object[] {p}) != null),
            "native bow shot consumes the priority flaming arrow and spawns its projectile");
        FinishItemUse();
        Call(demo, "SelectItem", 7);
        int manaBeforeShot = actor.statMana;
        Call(demo, "Attack", 1, 1, actor.Center + new Vector2(120, 0), null);
        Step();
        Call(actor, "ItemCheck_Inner");
        Check(actor.statMana < manaBeforeShot && Terraria.Main.projectile.Any(p =>
            p.active && p.owner == actor.whoAmI && p.type == actor.HeldItem.shoot && findShot.Invoke(null, new object[] {p}) != null),
            "native gem staff pays its actual mana cost and spawns its projectile");
        FinishItemUse();

        actor.statMana = 0;
        if (actor.FindBuffIndex(BuffID.ManaSickness) is int manaSickness and >= 0) actor.DelBuff(manaSickness);
        actor.inventory[8] = new Item(ItemID.LesserManaPotion);
        threat.active = true;
        threat.position = new Vector2(actor.position.X + 20, actor.position.Y + 8);
        threat.velocity = new Vector2(-3, 0);
        Step(65);
        Check(actor.controlUseItem && actor.HeldItem.type == ItemID.LesserManaPotion,
            "threatened staff user recovers mana before attempting another attack");
        Call(actor, "ItemCheck_Inner");
        Check(actor.statMana > 0 && actor.inventory[8].IsAir && actor.HasBuff(BuffID.ManaSickness),
            "automatic mana recovery uses the normal potion and sickness");
        threat.active = false;
        FinishItemUse();

        var characterSave = new Terraria.ModLoader.IO.TagCompound();
        Call(profile, "SaveWorldData", characterSave);
        using var characterBytes = new MemoryStream();
        Terraria.ModLoader.IO.TagIO.ToStream(characterSave, characterBytes, false);
        characterBytes.Position = 0;
        var characterCopy = new Player();
        Call(profile, "Restore", characterCopy, Terraria.ModLoader.IO.TagIO.FromStream(characterBytes, false).GetCompound("profile"));
        Check(characterCopy.ConsumedLifeCrystals == 1 && characterCopy.ConsumedManaCrystals == 1 &&
            characterCopy.statLifeMax == 120 && characterCopy.statManaMax == 40 &&
            characterCopy.armor[1].type == ItemID.WoodBreastplate && characterCopy.inventory[54].type == ItemID.FlamingArrow &&
            characterCopy.potionDelay == actor.potionDelay && characterCopy.HasBuff(BuffID.ManaSickness) &&
            owner.ConsumedLifeCrystals == 0 && owner.ConsumedManaCrystals == 0,
            "native growth, armor and ammunition survive the existing isolated tag checkpoint");

        actor.inventory[8] = new Item(ItemID.LifeCrystal);
        Order($"use {ItemID.LifeCrystal}");
        Field(probe, "controllerToken", "fixture replacement");
        Step();
        Check(!actor.controlUseItem && actor.ConsumedLifeCrystals == 1 && actor.inventory[8].type == ItemID.LifeCrystal,
            "changing controllers invalidates a queued permanent growth use");
        Field(probe, "controllerToken", "fixture");
        actor.dead = true;
        actor.respawnTimer = 27;
        var deathSave = new Terraria.ModLoader.IO.TagCompound();
        Call(profile, "SaveWorldData", deathSave);
        Call(profile, "Restore", characterCopy, deathSave.GetCompound("profile"));
        Check(characterCopy.dead && characterCopy.respawnTimer == 27 && characterCopy.ConsumedLifeCrystals == 1 &&
            characterCopy.ConsumedManaCrystals == 1 && characterCopy.armor[1].type == ItemID.WoodBreastplate,
            "death checkpoint keeps grown stats and equipped items for the restored player");

        actor.dead = false;
        actor.respawnTimer = 0;
        actor.statLife = actor.statLifeMax2;
        Order("停止");
        typeof(Terraria.Main).GetMethod("Initialize_TileAndNPCData1_Part2", all)!.Invoke(null, null);
        Item fairyBell = actor.inventory[9] = new Item(ItemID.FairyBell);
        Check(fairyBell.buffType == BuffID.FairyBlue && Terraria.Main.lightPet[fairyBell.buffType],
            "the installed Fairy Bell has the native light-pet slot and blue-family buff");
        Order("gear equip 9");
        Check(ReferenceEquals(actor.miscEquips[1], fairyBell) && actor.hideMisc[1],
            "the public equipment command moves the original Fairy Bell to the light-pet slot");
        Check(Goal("召唤照明宠物", out string summonFairyReply) is true,
            $"the equipped Fairy Bell is accepted by the public summon command ({summonFairyReply})");

        (int Buff, int Projectile)[] fairyColors = [(BuffID.FairyBlue, ProjectileID.BlueFairy),
            (BuffID.FairyRed, ProjectileID.PinkFairy), (BuffID.FairyGreen, ProjectileID.GreenFairy)];
        var survivalEquipment = asm.GetType("TerrariaPlayerAgent.Common.SurvivalEquipment")!;
        var updatePets = survivalEquipment.GetMethod("UpdatePets", all)!;
        bool IsOwnedFairy(Projectile p) =>
            p.active && p.owner == actor.whoAmI && fairyColors.Any(color => color.Projectile == p.type);
        var syncedFairies = new HashSet<int>();
        On_NetMessage.hook_SendData captureFairySync = (next, type, remote, ignore, message, number, n2, n3, n4, n5, n6, n7) =>
        {
            if (type == MessageID.SyncProjectile && IsOwnedFairy(Terraria.Main.projectile[number]))
                syncedFairies.Add(Terraria.Main.projectile[number].type);
            next(type, remote, ignore, message, number, n2, n3, n4, n5, n6, n7);
        };
        On_NetMessage.SendData += captureFairySync;
        try
        {
            var observedFairyColors = new HashSet<int>();
            for (int variant = 0; variant < fairyColors.Length; variant++)
            {
                if (variant > 0) Order("召唤照明宠物");
                int seed = Enumerable.Range(0, 32).First(i => new Terraria.Utilities.UnifiedRandom(i).Next(3) == variant);
                Terraria.Main.rand = new Terraria.Utilities.UnifiedRandom(seed);
                actor.position = new Vector2(110 * 16, 110 * 16 - actor.height);
                actor.velocity = Vector2.Zero;
                updatePets.Invoke(null, [actor]);
                actor.UpdateBuffs(actor.whoAmI);
                int activeBuff = fairyColors.Single(color => actor.HasBuff(color.Buff)).Buff;
                Projectile fairy = Terraria.Main.projectile.Single(IsOwnedFairy);
                Call(tasks, "ObserveEquipmentUpdate", actor);
                var acknowledgement = tasks.GetType().GetField("equipmentCheck", all)!.GetValue(tasks)!;
                Check(fairy.type == fairyColors.Single(color => color.Buff == activeBuff).Projectile &&
                    syncedFairies.Contains(fairy.type) && (bool)Property(acknowledgement, "Confirmed")!,
                    $"native Fairy Bell color {activeBuff} spawns one matching projectile under the AI slot and broadcasts it");
                observedFairyColors.Add(activeBuff);

                Vector2 previousFairy = fairy.Center;
                actor.position.X += 112;
                float initialGap = Vector2.Distance(actor.Center, fairy.Center);
                for (int tick = 0; tick < 65 && fairy.active; tick++) fairy.Update(fairy.whoAmI);
                Check(fairy.active && fairy.Center.X > previousFairy.X + 40 &&
                    Vector2.Distance(actor.Center, fairy.Center) < initialGap,
                    $"native Fairy Bell projectile {fairy.type} follows the authority after the AI moves");

                using var state = new MemoryStream();
                using var stateWriter = new BinaryWriter(state);
                Call(probe, "WriteState", stateWriter);
                state.Position = 0;
                using var stateReader = new BinaryReader(state);
                var fairyReplica = New("MultiplayerProbe");
                var lightField = typeof(Lighting).GetField("_activeEngine", all)!;
                object? previousLighting = lightField.GetValue(null);
                try
                {
                    Terraria.Main.netMode = NetmodeID.MultiplayerClient;
                    Terraria.Main.myPlayer = owner.whoAmI;
                    Call(fairyReplica, "Receive", stateReader, 256);
                    Player fairyMirror = Terraria.Main.player[actor.whoAmI];
                    Call(fairyReplica, "ApplyDisplay", (double)probe.GetType().GetProperty("Now", all)!.GetValue(null)!);
                    fairyMirror.UpdateBuffs(fairyMirror.whoAmI);
                    Check(fairyColors.Count(color => fairyMirror.HasBuff(color.Buff)) == 1 && fairyMirror.HasBuff(activeBuff),
                        $"state packet mirrors only the active Fairy Bell color {activeBuff}");

                    var lighting = new Terraria.Graphics.Light.LightingEngine();
                    lightField.SetValue(null, lighting);
                    fairy.Update(fairy.whoAmI);
                    var lights = (System.Collections.IEnumerable)lighting.GetType().GetField("_perFrameLights", all)!.GetValue(lighting)!;
                    object lamp = lights.Cast<object>().First();
                    Point tile = (Point)lamp.GetType().GetField("Position", all)!.GetValue(lamp)!;
                    Vector3 rgb = (Vector3)lamp.GetType().GetField("Color", all)!.GetValue(lamp)!;
                    var map = (Terraria.Graphics.Light.LightMap)lighting.GetType().GetField("_workingLightMap", all)!.GetValue(lighting)!;
                    map.SetSize(17, 17);
                    map.LightDecayThroughAir = 0.9f;
                    Field(lighting, "_workingProcessedArea", new Rectangle(tile.X - 8, tile.Y - 8, 17, 17));
                    Call(lighting, "ApplyPerFrameLights");
                    map.Blur();
                    Check(rgb.LengthSquared() > 0 && Vector2.Distance(tile.ToWorldCoordinates(), fairy.Center) < 32 &&
                        map[8, 8].LengthSquared() > 0 && map[9, 8].LengthSquared() > 0,
                        $"native client lighting receives Fairy Bell projectile {fairy.type} and lights a neighboring tile ({rgb})");
                }
                finally
                {
                    Call(fairyReplica, "ClearMirror");
                    lightField.SetValue(null, previousLighting);
                    Terraria.Main.netMode = NetmodeID.Server;
                    Terraria.Main.myPlayer = 255;
                }

                Order("解除照明宠物");
                actor.ResetEffects();
                actor.UpdateBuffs(actor.whoAmI);
                for (int tick = 0; tick < 15 && fairy.active; tick++) fairy.Update(fairy.whoAmI);
                Call(tasks, "ObserveEquipmentUpdate", actor);
                Check(fairyColors.All(color => !actor.HasBuff(color.Buff)) && !Terraria.Main.projectile.Any(IsOwnedFairy) &&
                    actor.hideMisc[1], $"dismiss clears Fairy Bell color {activeBuff} and lets the native projectile expire");
            }
            Check(observedFairyColors.Count == fairyColors.Length, "the native Fairy Bell exercised all three colors");
            Order("卸下照明宠物");
            Check(actor.miscEquips[1].IsAir && actor.inventory.Count(item => ReferenceEquals(item, fairyBell)) == 1,
                "unequip returns the same Fairy Bell without another fairy");
        }
        finally { On_NetMessage.SendData -= captureFairySync; }

        // Active-combat quick-heal continues when the human controller is temporarily respawning,
        // while non-combat idle survival still waits for a living controller.
        actor.statLifeMax = actor.statLifeMax2 = 500;
        actor.statLife = 120;
        actor.potionDelay = 0;
        int sickIdx = actor.FindBuffIndex(BuffID.PotionSickness);
        if (sickIdx >= 0) actor.DelBuff(sickIdx);
        for (int i = 0; i < 50; i++) actor.inventory[i] = new Item();
        actor.inventory[0] = new Item(ItemID.IronBroadsword);
        actor.inventory[1] = new Item(ItemID.GreaterHealingPotion) { stack = 3 };
        actor.selectedItem = 0;
        bool savedOwnerDead = owner.dead;
        try
        {
            owner.dead = true;
            Field(tasks, "nextSurvivalCheck", 0UL);
            Call(tasks, "UpdateSurvival");
            Check(actor.statLife == 120 && actor.inventory[1].stack == 3,
                "idle non-combat survival stays paused while controller is dead");

            var dummyHostile = Terraria.Main.npc[61];
            dummyHostile.SetDefaults(NPCID.BlueSlime);
            dummyHostile.active = true;
            dummyHostile.life = dummyHostile.lifeMax = 500;
            dummyHostile.Center = actor.Center + new Vector2(120f, 0f);
            object combatSession = tasks.GetType().GetField("combatSession", all)!.GetValue(tasks)!;
            Type localCombatType = asm.GetType("TerrariaPlayerAgent.Common.LocalCombat")!;
            object localCombat = Activator.CreateInstance(localCombatType, all, null,
                [actor, dummyHostile, 0, "击败测试", false, true, null], null)!;
            Field(combatSession, "<Local>k__BackingField", localCombat);
            Field(tasks, "nextSurvivalCheck", 0UL);
            Call(tasks, "UpdateSurvival");
            Check(actor.statLife == 270 && actor.inventory[1].stack == 2 && actor.potionDelay > 0,
                "active-combat quick-heal continues while controller is respawning");
            Field(combatSession, "<Local>k__BackingField", null);
            dummyHostile.active = false;
        }
        finally
        {
            owner.dead = savedOwnerDead;
        }

    }
}
