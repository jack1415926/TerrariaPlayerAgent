using System;
using MonoMod.Cil;
using Mono.Cecil.Cil;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace TerrariaPlayerAgent.Common;

public sealed class NativeSurvival : ModSystem
{
    public override void Load()
    {
        IL_Player.ItemCheck_Inner += ItemEffects;
        On_Player.ItemCheck_Inner += ObserveUse;
        On_Player.ItemCheck_EmitDrinkParticles += DrinkParticles;
        On_Player.ItemCheck_EmitFoodParticles += FoodParticles;
        On_Player.UpdateArmorSets += ObserveEquipment;
    }

    public override void Unload()
    {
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

    private static void ObserveUse(On_Player.orig_ItemCheck_Inner orig, Player player)
    {
        bool observe = ServerActor(player) && Tasks.SurvivalPressPending(player);
        if (observe && !Tasks.UsingSurvivalItem(player)) player.controlUseItem = false;
        orig(player);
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
        if (ServerActor(player)) Tasks.ObserveEquipmentUpdate(player);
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
        if (!cursor.TryGotoNext(i => i.MatchLdfld<Player>("dontConsumeWand")) ||
            !cursor.TryGotoPrev(MoveType.After, i => i.MatchLdsfld<Main>(nameof(Main.myPlayer))))
            throw new InvalidOperationException("TPA consumable debit gate changed.");
        EmitOwner(cursor, (owner, player) =>
            ServerActor(player) && Tasks.UsingSurvivalItem(player) || NativeCombat.UsingThrownWeapon(player)
                ? player.whoAmI : owner);
        if (!cursor.TryGotoNext(MoveType.Before, i => i.MatchStsfld<Main>(nameof(Main.blockMouse))))
            throw new InvalidOperationException("TPA last held consumable mouse gate changed.");
        cursor.Emit(OpCodes.Ldarg_0);
        cursor.EmitDelegate<Func<bool, Player, bool>>((block, player) =>
            NativeCombat.UsingThrownWeapon(player) ? Main.blockMouse : block);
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
        if (!item.consumable || item.useStyle <= ItemUseStyleID.None || item.useTime <= 0 ||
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
        return benefit ? null : "当前没有可获得的恢复或增益";
    }
}

internal sealed class SurvivalUse(Player actor, int slot, bool ordered, Func<bool> owns)
{
    private readonly Item item = actor.inventory[slot];
    private readonly int previousSlot = actor.selectedItem;
    private readonly ulong deadline = Main.GameUpdateCount + 180;
    private int type, stack, life, mana, lifeMax, manaMax, growth, buff, buffTime;
    private string name = "";
    internal bool Pressed { get; private set; }
    internal bool Ordered => ordered;
    internal Player Actor => actor;
    internal bool Authorized => owns();
    internal object? Result { get; private set; }
    internal string? Reply { get; private set; }
    internal bool Pending(Player player) => Pressed && Result == null && ReferenceEquals(actor, player) && owns();
    internal bool Active(Player player) => Pending(player) && actor.selectedItem == slot &&
        ReferenceEquals(actor.HeldItem, item) && item.type == type && !item.favorited;
    internal bool Finished => Result != null || !owns() || Main.GameUpdateCount >= deadline;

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
            actor.selectedItem = previousSlot;
    }
}
