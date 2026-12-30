using System;
using MonoMod.Cil;
using Mono.Cecil.Cil;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace TerrariaPlayerAgent.Common;

public sealed class NativeSurvival : ModSystem
{
    private static Item? forcedQuickHealItem;
    private static Item? forcedQuickManaItem;

    public override void Load()
    {
        IL_Player.UpdateBuffs += PetOwners;
        IL_Player.UpdatePet += PetOwner;
        IL_Player.UpdatePetLight += PetOwner;
        On_Player.QuickMount_GetItemToUse += EquippedMount;
        On_Player.QuickHeal_GetItemToUse += ForcedQuickHeal;
        On_Player.QuickMana_GetItemToUse += ForcedQuickMana;
        On_Player.Spawn += TrackSpawn;
        On_Player.Teleport += TrackTeleport;
        On_RemoteClient.CheckSection += SkipVirtualCheckSection;
        IL_Player.ItemCheck_Inner += ItemEffects;
        On_Player.ItemCheck_Inner += ObserveUse;
        On_Player.ItemCheck_EmitDrinkParticles += DrinkParticles;
        On_Player.ItemCheck_EmitFoodParticles += FoodParticles;
        On_Player.UpdateArmorSets += ObserveEquipment;
    }

    public override void Unload()
    {
        IL_Player.UpdateBuffs -= PetOwners;
        IL_Player.UpdatePet -= PetOwner;
        IL_Player.UpdatePetLight -= PetOwner;
        On_Player.QuickMount_GetItemToUse -= EquippedMount;
        On_Player.QuickHeal_GetItemToUse -= ForcedQuickHeal;
        On_Player.QuickMana_GetItemToUse -= ForcedQuickMana;
        forcedQuickHealItem = forcedQuickManaItem = null;
        On_Player.Spawn -= TrackSpawn;
        On_Player.Teleport -= TrackTeleport;
        On_RemoteClient.CheckSection -= SkipVirtualCheckSection;
        IL_Player.ItemCheck_Inner -= ItemEffects;
        On_Player.ItemCheck_Inner -= ObserveUse;
        On_Player.ItemCheck_EmitDrinkParticles -= DrinkParticles;
        On_Player.ItemCheck_EmitFoodParticles -= FoodParticles;
        On_Player.UpdateArmorSets -= ObserveEquipment;
    }

    private static MultiplayerTasks Tasks => ModContent.GetInstance<MultiplayerTasks>();
    private static bool ServerActor(Player player) =>
        Main.netMode == NetmodeID.Server && !player.dead && NativeCombat.IsAuthoritativeActor(player);
    internal static bool UsingGrowth(Player player) =>
        ServerActor(player) && Tasks.UsingSurvivalItem(player) && Growth(player.HeldItem.type);

    internal static bool ReturnsHome(int type) => type is ItemID.MagicMirror or ItemID.IceMirror or
        ItemID.CellPhone or ItemID.Shellphone or ItemID.RecallPotion;

    internal static bool ServerTriggeredTeleport(int type) => type is ItemID.MagicConch or ItemID.DemonConch or
        ItemID.ShellphoneOcean or ItemID.ShellphoneHell or ItemID.ShellphoneSpawn or ItemID.TeleportationPotion;

    internal static bool IsShellphone(int type) => type is ItemID.Shellphone or ItemID.ShellphoneSpawn or
        ItemID.ShellphoneOcean or ItemID.ShellphoneHell or ItemID.ShellphoneDummy;

    internal static bool IsTeleportItem(int type) => ReturnsHome(type) || ServerTriggeredTeleport(type);

    internal static string DescribeTeleportKind(int type) => type switch
    {
        ItemID.MagicConch or ItemID.ShellphoneOcean => "海洋传送",
        ItemID.DemonConch or ItemID.ShellphoneHell => "地狱传送",
        ItemID.ShellphoneSpawn => "世界出生点传送",
        ItemID.TeleportationPotion => "随机传送",
        ItemID.WormholePotion => "虫洞传送",
        _ => "回城位移"
    };

    private static Item EquippedMount(On_Player.orig_QuickMount_GetItemToUse orig, Player player)
    {
        Item chosen = orig(player);
        // QuickMount normally falls back to any inventory mount on a rejected equip.
        if (!ServerActor(player) || chosen == null) return chosen!;
        return ReferenceEquals(chosen, player.miscEquips[3]) && WorldChest.Available(chosen) &&
            SurvivalEquipment.Rideable(chosen) ? chosen : null!;
    }

    private static Item ForcedQuickHeal(On_Player.orig_QuickHeal_GetItemToUse orig, Player player) =>
        ServerActor(player) && forcedQuickHealItem != null ? forcedQuickHealItem : orig(player);

    private static Item ForcedQuickMana(On_Player.orig_QuickMana_GetItemToUse orig, Player player) =>
        ServerActor(player) && forcedQuickManaItem != null ? forcedQuickManaItem : orig(player);

    internal static bool IsCombatBuffItem(Player actor, Item item, bool allowLavaBuffs = false)
    {
        if (item.IsAir || !item.consumable || item.healLife > 0 || item.healMana > 0 || item.damage > 0 ||
            item.buffType <= 0 || item.buffType >= BuffLoader.BuffCount || item.buffTime <= 0 ||
            item.ModItem != null || !WorldChest.Available(item))
            return false;
        int buff = item.buffType;
        if (actor.buffImmune[buff] || Main.debuff[buff] || Main.vanityPet[buff] || Main.lightPet[buff])
            return false;
        if (Food(buff))
        {
            if (BuffTime(actor, BuffID.WellFed3) > 180) return false;
            if (buff != BuffID.WellFed3 && BuffTime(actor, BuffID.WellFed2) > 180) return false;
            if (buff == BuffID.WellFed && BuffTime(actor, BuffID.WellFed) > 180) return false;
            return true;
        }
        if (BuffTime(actor, buff) > 180) return false;
        if (buff is BuffID.Ironskin or BuffID.Regeneration or BuffID.Swiftness or BuffID.Endurance or
            BuffID.Lifeforce or BuffID.Wrath or BuffID.Rage or BuffID.Heartreach or BuffID.Thorns or
            BuffID.Inferno or BuffID.Warmth or BuffID.Titan)
            return true;
        if (allowLavaBuffs && buff is BuffID.ObsidianSkin or BuffID.WaterWalking)
            return true;
        bool hasRanged = false, hasMagic = false, hasSummon = false, hasMeleeOrWhip = false;
        for (int i = 0; i < 50; i++)
        {
            Item w = actor.inventory[i];
            if (w.IsAir || w.damage <= 0) continue;
            if (w.DamageType.CountsAsClass(DamageClass.Ranged)) hasRanged = true;
            if (w.DamageType.CountsAsClass(DamageClass.Magic)) hasMagic = true;
            if (w.DamageType.CountsAsClass(DamageClass.Summon)) hasSummon = true;
            if (w.DamageType.CountsAsClass(DamageClass.Melee) ||
                w.shoot > ProjectileID.None && ProjectileID.Sets.IsAWhip[w.shoot]) hasMeleeOrWhip = true;
        }
        if (hasRanged && buff is BuffID.Archery or BuffID.AmmoReservation) return true;
        if (hasMagic && buff is BuffID.MagicPower or BuffID.ManaRegeneration) return true;
        if (hasSummon && buff == BuffID.Summoning) return true;
        if (hasMeleeOrWhip && buff < Main.meleeBuff.Length && Main.meleeBuff[buff])
        {
            // Only one weapon imbue flask can be active at a time.
            for (int b = 0; b < Player.MaxBuffs; b++)
                if (actor.buffType[b] > 0 && actor.buffType[b] < Main.meleeBuff.Length &&
                    Main.meleeBuff[actor.buffType[b]] && actor.buffTime[b] > 180)
                    return false;
            return true;
        }
        return false;
    }

    // Native non-blocking in-combat consumption via Player.QuickHeal / QuickMana / QuickBuff semantics.
    // Preserves movement, flight, dashes, selectedItem, and weapon autofire without calling Demo.Stop().
    internal static bool TryQuickConsume(Player actor, int slot, out string? reply, out object? result)
    {
        reply = null;
        result = null;
        if (!ServerActor(actor) || slot is < 0 or >= 50 || actor.cursed || actor.CCed)
            return false;
        Item item = actor.inventory[slot];
        if (CannotUse(actor, item, explicitOrder: false) != null)
            return false;
        string name = item.AffixName();
        int type = item.type;
        int stackBefore = item.stack;
        int lifeBefore = actor.statLife;
        int manaBefore = actor.statMana;
        int buff = item.buffType;
        int buffBefore = BuffTime(actor, buff);

        if (item.potion && item.healLife > 0)
        {
            forcedQuickHealItem = item;
            try { actor.QuickHeal(); }
            finally { forcedQuickHealItem = null; }
        }
        else if (item.healMana > 0 && !item.potion)
        {
            forcedQuickManaItem = item;
            try { actor.QuickMana(); }
            finally { forcedQuickManaItem = null; }
        }
        else if (item.consumable && buff > 0 && item.buffTime > 0 && actor.CountBuffs() < Player.MaxBuffs)
        {
            if (!CombinedHooks.CanUseItem(actor, item)) return false;
            ItemLoader.UseItem(item, actor);
            actor.AddBuff(buff, item.buffTime, quiet: true);
            if (ItemLoader.ConsumeItem(item, actor))
            {
                item.stack--;
                if (item.stack <= 0) item.TurnToAir();
            }
        }
        else
        {
            return false;
        }

        Item balance = actor.inventory[slot];
        int used = stackBefore - (balance.type == type ? balance.stack : 0);
        int lifeGain = actor.statLife - lifeBefore;
        int manaGain = actor.statMana - manaBefore;
        int duration = BuffTime(actor, buff);
        bool effect = lifeGain > 0 || manaGain > 0 || duration > buffBefore;
        if (used <= 0 && !effect) return false;
        string status = used == 1 && effect ? "succeeded" : "partial";
        result = new
        {
            status,
            quick = true,
            type,
            slot,
            used,
            lifeGain,
            manaGain,
            buff,
            duration,
            potionDelay = actor.potionDelay
        };
        reply = status == "succeeded"
            ? $"已使用 {name}，已确认消耗及效果"
            : $"使用 {name} 后未同时确认一次消耗和实际效果";
        return true;
    }

    private static void TrackSpawn(On_Player.orig_Spawn orig, Player player, PlayerSpawnContext context)
    {
        bool returning = ServerActor(player) && context == PlayerSpawnContext.RecallFromItem && Tasks.UsingSurvivalItem(player) &&
            ReturnsHome(player.HeldItem.type);
        var before = player.position;
        orig(player, context);
        if (returning) Tasks.ObserveReturn(player, before != player.position);
    }

    private static void TrackTeleport(On_Player.orig_Teleport orig, Player player, Microsoft.Xna.Framework.Vector2 newPos,
        int Style, int extraInfo)
    {
        bool tracking = ServerActor(player) && Tasks.SurvivalPressPending(player);
        var before = player.position;
        orig(player, newPos, Style, extraInfo);
        if (tracking) Tasks.ObserveReturn(player, before != player.position);
    }

    private static void SkipVirtualCheckSection(On_RemoteClient.orig_CheckSection orig, int playerIndex,
        Microsoft.Xna.Framework.Vector2 position, int fluff)
    {
        if (Main.netMode == NetmodeID.Server &&
            ModContent.GetInstance<DemoPlayerSystem>().Actor is { } actor &&
            actor.whoAmI == playerIndex && playerIndex >= 0 && playerIndex < Netplay.Clients.Length &&
            Netplay.Clients[playerIndex].State == 0)
            return;
        orig(playerIndex, position, fluff);
    }

    private static void PetOwner(ILContext il) => PetOwner(new ILCursor(il));

    private static void PetOwner(ILCursor cursor)
    {
        cursor.GotoNext(MoveType.After, i => i.MatchLdsfld<Main>(nameof(Main.myPlayer)));
        EmitOwner(cursor, (owner, player) => ServerActor(player) ? player.whoAmI : owner);
    }

    private static void PetOwners(ILContext il)
    {
        // All three Fairy Bell variants share the native spawn branch after greenFairy.
        foreach (string field in new[] { nameof(Player.lightOrb), nameof(Player.puppy), nameof(Player.wisp), nameof(Player.greenFairy) })
        {
            var cursor = new ILCursor(il);
            cursor.GotoNext(i => i.MatchStfld<Player>(field));
            PetOwner(cursor);
        }
    }

    private static void ObserveUse(On_Player.orig_ItemCheck_Inner orig, Player player)
    {
        bool observe = ServerActor(player) && Tasks.SurvivalPressPending(player);
        bool active = observe && Tasks.UsingSurvivalItem(player);
        int heldType = active ? player.HeldItem.type : 0;
        int heldUseTime = active ? player.HeldItem.useTime : 0;
        if (observe && !active) player.controlUseItem = false;
        orig(player);
        if (active && player.itemAnimation > 0 && !player.dead && ServerTriggeredTeleport(heldType) &&
            Tasks.ShouldTriggerServerTeleport(player, heldType, heldUseTime, player.itemTime))
        {
            switch (heldType)
            {
                case ItemID.MagicConch or ItemID.ShellphoneOcean:
                    player.MagicConch();
                    break;
                case ItemID.DemonConch or ItemID.ShellphoneHell:
                    player.DemonConch();
                    break;
                case ItemID.ShellphoneSpawn:
                    player.Shellphone_Spawn();
                    break;
                case ItemID.TeleportationPotion:
                    player.TeleportationPotion();
                    if (player.HeldItem.type == ItemID.TeleportationPotion && player.HeldItem.stack <= 0)
                        player.HeldItem.TurnToAir();
                    break;
            }
        }
        if (observe) Tasks.ObserveSurvivalUse(player);
    }

    private static void DrinkParticles(On_Player.orig_ItemCheck_EmitDrinkParticles orig, Player player, Item item)
    {
        if (!Main.dedServ || !ServerActor(player)) orig(player, item);
    }

    private static void FoodParticles(On_Player.orig_ItemCheck_EmitFoodParticles orig, Player player, Item item)
    {
        if (!Main.dedServ || !ServerActor(player)) orig(player, item);
    }

    private static void ObserveEquipment(On_Player.orig_UpdateArmorSets orig, Player player, int index)
    {
        orig(player, index);
        if (!ServerActor(player)) return;
        SurvivalEquipment.UpdatePets(player);
        Tasks.ObserveEquipmentUpdate(player);
    }

    // These are the buff application and held-item debit gates in the installed ItemCheck.
    // Leave the other local-player branches alone, including input and UI handling.
    private static void ItemEffects(ILContext il)
    {
        var cursor = new ILCursor(il);
        if (!cursor.TryGotoNext(i => i.MatchCall<Player>("ApplyLifeAndOrMana")) ||
            !cursor.TryGotoNext(i => i.MatchLdfld<Item>(nameof(Item.buffType))) ||
            !cursor.TryGotoNext(MoveType.After, i => i.MatchLdsfld<Main>(nameof(Main.myPlayer))))
            throw new InvalidOperationException("TPA consumable buff gate changed.");
        EmitOwner(cursor, (owner, player) =>
            ServerActor(player) && Tasks.UsingSurvivalItem(player) ? player.whoAmI : owner);
        cursor.Index = 0;
        cursor.GotoNext(i => i.MatchCall<Player>("ItemCheck_ApplyPetBuffs"));
        cursor.GotoNext(MoveType.After, i => i.MatchLdsfld<Main>(nameof(Main.myPlayer)));
        EmitOwner(cursor, (owner, player) => ServerActor(player) && Tasks.UsingSurvivalItem(player) &&
            SurvivalEquipment.Rideable(player.HeldItem) ? player.whoAmI : owner);

        // Delayed returns and teleportation potion can run on remote players even after button release.
        foreach (int id in new[] { ItemID.Shellphone, ItemID.RecallPotion, ItemID.TeleportationPotion })
        {
            cursor.GotoNext(i => i.MatchLdcI4(id));
            cursor.GotoNext(MoveType.After, i => i.MatchLdfld<Player>(nameof(Player.itemAnimation)));
            EmitOwner(cursor, (animation, player) => Main.netMode == NetmodeID.MultiplayerClient &&
                ModContent.GetInstance<MultiplayerProbe>().IsMirror(player) ||
                NativeCombat.IsAuthoritativeActor(player) && Main.netMode == NetmodeID.Server &&
                (player.dead || !Tasks.UsingSurvivalItem(player)) ? 0 : animation);
        }
        if (!cursor.TryGotoNext(i => i.MatchLdfld<Player>("dontConsumeWand")) ||
            !cursor.TryGotoPrev(MoveType.After, i => i.MatchLdsfld<Main>(nameof(Main.myPlayer))))
            throw new InvalidOperationException("TPA consumable debit gate changed.");
        EmitOwner(cursor, (owner, player) =>
            ServerActor(player) && (Tasks.UsingSurvivalItem(player) &&
            player.HeldItem.type != ItemID.TeleportationPotion || Tasks.UsingSummonItem(player)) ||
            NativeCombat.UsingThrownWeapon(player)
                ? player.whoAmI : owner);
        if (!cursor.TryGotoNext(MoveType.Before, i => i.MatchStsfld<Main>(nameof(Main.blockMouse))))
            throw new InvalidOperationException("TPA last held consumable mouse gate changed.");
        cursor.Emit(OpCodes.Ldarg_0);
        cursor.EmitDelegate<Func<bool, Player, bool>>((block, player) =>
            ServerActor(player) ? Main.blockMouse : block);
    }

    private static void EmitOwner(ILCursor cursor, Func<int, Player, int> owner)
    {
        cursor.Emit(OpCodes.Ldarg_0);
        cursor.EmitDelegate(owner);
    }

    internal static bool Growth(int type) => type is ItemID.LifeCrystal or ItemID.ManaCrystal or ItemID.LifeFruit;
    internal static bool Food(int buff) => buff is BuffID.WellFed or BuffID.WellFed2 or BuffID.WellFed3;

    internal static bool EnvironmentalDanger(Player actor) =>
        actor.lavaWet && !actor.lavaImmune || actor.wet && actor.breath <= 20 ||
        actor.statLife * 3 <= actor.statLifeMax2 && (actor.HasBuff(BuffID.OnFire) || actor.HasBuff(BuffID.Poisoned));

    internal static int BuffTime(Player actor, int type)
    {
        int slot = type > 0 ? actor.FindBuffIndex(type) : -1;
        return slot < 0 ? 0 : actor.buffTime[slot];
    }

    internal static string? CannotUse(Player actor, Item item, bool explicitOrder)
    {
        if (actor.dead || !WorldChest.Available(item)) return "角色或未收藏物品不可用";
        if (NativeSummon.IsBossOrEventTriggerItem(item)) return "Boss 或事件召唤物需通过明确召唤指令使用";
        if (item.channel || item.useAnimation <= 0 || item.useStyle <= ItemUseStyleID.None || item.useTime <= 0) return "不支持该输入方式";
        if (IsTeleportItem(item.type) || SurvivalEquipment.Rideable(item))
        {
            if (!explicitOrder) return "需要玩家明确授权";
            if (item.mountType >= MountID.Rudolph && actor.mount.Active && actor.mount.Type == item.mountType)
                return "已经骑乘该坐骑";
            return null;
        }
        if (!item.consumable ||
            item.createTile >= TileID.Dirt || item.createWall > WallID.None ||
            item.shoot > ProjectileID.None || item.mountType >= MountID.Rudolph || item.damage > 0 || item.mana > 0)
            return "该物品不属于受支持的自身消耗品";
        if (Growth(item.type))
        {
            if (!explicitOrder) return "永久成长需要玩家明确授权";
            return item.type switch
            {
                ItemID.LifeCrystal when actor.ConsumedLifeCrystals >= 15 => "已达到生命水晶上限",
                ItemID.ManaCrystal when actor.ConsumedManaCrystals >= 9 => "已达到魔力水晶上限",
                ItemID.LifeFruit when actor.ConsumedLifeCrystals < 15 || actor.ConsumedLifeFruit >= 20 =>
                    "生命果需要用满生命水晶且尚未达到生命果上限",
                _ => null
            };
        }
        int buff = item.buffType;
        bool timed = buff > 0 && buff < BuffLoader.BuffCount && item.buffTime > 0 &&
            !actor.buffImmune[buff] && !Main.debuff[buff] && !Main.vanityPet[buff] && !Main.lightPet[buff] &&
            !BuffID.Sets.TimeLeftDoesNotDecrease[buff];
        if (item.healLife <= 0 && item.healMana <= 0 && !timed) return "没有可核对的恢复或限时增益效果";
        if (item.potion && actor.potionDelay > 0) return "治疗药水正在冷却";
        bool benefit = item.healLife > 0 && actor.statLife < actor.statLifeMax2 ||
            item.healMana > 0 && actor.statMana < actor.statManaMax2 ||
            timed && BuffTime(actor, buff) < item.buffTime &&
            (!Food(buff) || !(buff != BuffID.WellFed3 && BuffTime(actor, BuffID.WellFed3) > 0 ||
                buff == BuffID.WellFed && BuffTime(actor, BuffID.WellFed2) > 0));
        return benefit || explicitOrder ? null : "当前没有可获得的恢复或增益";
    }
}

internal sealed class SurvivalUse(Player actor, int slot, bool ordered, Func<bool> owns)
{
    private readonly Item item = actor.inventory[slot];
    private readonly int previousSlot = actor.selectedItem;
    private readonly ulong deadline = Main.GameUpdateCount + 180;
    private int type, stack, life, mana, lifeMax, manaMax, growth, buff, buffTime;
    private int mount;
    private bool serverTeleportTriggered;
    internal bool? Returned { get; set; }
    private string name = "";
    internal bool Pressed { get; private set; }
    internal bool Ordered => ordered;
    internal bool Healing => item.healLife > 0;
    internal Player Actor => actor;
    internal bool Authorized => owns();
    internal object? Result { get; private set; }
    internal string? Reply { get; private set; }
    internal bool Pending(Player player) => Pressed && Result == null && ReferenceEquals(actor, player) && owns();
    internal bool Active(Player player) => Pending(player) && actor.selectedItem == slot &&
        ReferenceEquals(actor.HeldItem, item) && item.type == type && !item.favorited;
    internal bool Finished => Result != null || !owns() || Main.GameUpdateCount >= deadline;

    internal bool TryClaimServerTeleport(Player player, int heldType, int heldUseTime, int itemTimeBefore)
    {
        if (serverTeleportTriggered || !Pending(player) || heldType != type) return false;
        bool triggerTick = heldType == ItemID.TeleportationPotion
            ? itemTimeBefore == 2
            : heldUseTime > 0 && itemTimeBefore == heldUseTime / 2;
        if (!triggerTick) return false;
        serverTeleportTriggered = true;
        return true;
    }

    internal bool Prepare(Player player)
    {
        if (!ReferenceEquals(player, actor) || Finished) return false;
        if (Pressed || actor.itemAnimation > 0 || actor.itemTime > 0 || actor.reuseDelay > 0) return true;
        string? reason = ReferenceEquals(actor.inventory[slot], item)
            ? NativeSurvival.CannotUse(actor, item, ordered) : "物品在使用前已改变";
        if (reason != null)
        {
            Reply = $"未使用消耗品，{reason}";
            Result = new { status = "failed", reason };
            return true;
        }
        name = item.AffixName();
        type = item.type;
        stack = item.stack;
        mount = item.mountType;
        if (NativeSurvival.ReturnsHome(type))
        {
            actor.FindSpawn();
            if (!Player.CheckSpawn(actor.SpawnX, actor.SpawnY)) actor.SpawnX = actor.SpawnY = -1;
        }
        life = actor.statLife;
        mana = actor.statMana;
        lifeMax = actor.statLifeMax;
        manaMax = actor.statManaMax;
        growth = GrowthCount();
        buff = item.buffType;
        buffTime = NativeSurvival.BuffTime(actor, buff);
        actor.selectedItem = slot;
        actor.releaseUseItem = actor.controlUseItem = true;
        Pressed = true;
        return true;
    }

    private int GrowthCount() => type switch
    {
        ItemID.LifeCrystal => actor.ConsumedLifeCrystals,
        ItemID.LifeFruit => actor.ConsumedLifeFruit,
        ItemID.ManaCrystal => actor.ConsumedManaCrystals,
        _ => 0
    };

    internal void Observe()
    {
        Item balance = actor.inventory[slot];
        int used = stack - (balance.type == type ? balance.stack : 0);
        if (NativeSurvival.IsTeleportItem(type) || mount >= 0)
        {
            bool confirmed = mount >= 0 ? actor.mount.Active && actor.mount.Type == mount : Returned == true;
            if (!confirmed && Returned == null && (Active(actor) || type == ItemID.TeleportationPotion && !serverTeleportTriggered) &&
                actor.itemAnimation > 0 && !Finished) return;
            int expected = type is ItemID.RecallPotion or ItemID.TeleportationPotion ? 1 : 0;
            string kind = mount >= 0 ? "骑乘" : NativeSurvival.DescribeTeleportKind(type);
            string outcome = confirmed && used == expected ? "succeeded" :
                confirmed || used != 0 || Returned.HasValue ? "partial" : "failed";
            Result = new { status = outcome, type, slot, used, mount, moved = Returned,
                x = actor.Center.X, y = actor.Center.Y };
            string movedState = Returned == true ? "已确认" : Returned == false ? "未确认" : "未知";
            Reply = outcome == "succeeded" ? $"已确认 {name} 的{kind}，消耗 {used}" :
                $"{name} 未完整确认，消耗 {used}，原生{kind}{movedState}";
            return;
        }
        int lifeGain = actor.statLife - life, manaGain = actor.statMana - mana;
        int lifeMaxGain = actor.statLifeMax - lifeMax, manaMaxGain = actor.statManaMax - manaMax;
        int duration = NativeSurvival.BuffTime(actor, buff);
        bool effect = NativeSurvival.Growth(type) ? GrowthCount() == growth + 1 && lifeMaxGain + manaMaxGain > 0 :
            lifeGain > 0 || manaGain > 0 || duration > buffTime;
        string status = used == 1 && effect ? "succeeded" : used != 0 || effect ? "partial" : "failed";
        Result = new { status, type, slot, used, lifeGain, manaGain, lifeMaxGain, manaMaxGain, buff, duration,
            potionDelay = actor.potionDelay };
        Reply = status == "succeeded" ? $"已使用 {name}，已确认消耗及效果" :
            $"使用 {name} 后未同时确认一次消耗和实际效果";
    }

    internal void RestoreSelection()
    {
        if (Pressed && owns() && actor.selectedItem == slot && previousSlot is >= 0 and < 50)
        {
            if (NativeSurvival.IsTeleportItem(type) || mount >= 0)
            {
                // Do not transfer the remaining use animation to the previous tool on cancellation.
                actor.controlUseItem = false;
                actor.itemAnimation = 0;
                actor.itemTime = 0;
            }
            actor.selectedItem = previousSlot;
        }
    }
}
