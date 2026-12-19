using System;
using Mono.Cecil.Cil;
using MonoMod.Cil;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.Localization;
using Terraria.ModLoader;

namespace TerrariaPlayerAgent.Common;

public sealed class NativePlayerInteractions : ModSystem
{
    [ThreadStatic]
    private static bool updatingServerDoors;
    [ThreadStatic]
    private static CritterCapture? catching;

    public override void Load()
    {
        IL_Player.UpdateBuffs += TickBuffs;
        IL_Player.Update += RemoveExpiredBuffs;
        IL_Player.GrabItems += GrabItems;
        On_Player.PickupItem += PickupItem;
        On_NPC.CheckCatchNPC += CheckCatch;
        IL_Player.ItemCheck_OwnerOnlyCode += CatchOwner;
        On_NetMessage.SendData += SkipDoorHelperLocalControls;
    }

    public override void Unload()
    {
        IL_Player.UpdateBuffs -= TickBuffs;
        IL_Player.Update -= RemoveExpiredBuffs;
        IL_Player.GrabItems -= GrabItems;
        On_Player.PickupItem -= PickupItem;
        On_NPC.CheckCatchNPC -= CheckCatch;
        IL_Player.ItemCheck_OwnerOnlyCode -= CatchOwner;
        On_NetMessage.SendData -= SkipDoorHelperLocalControls;
    }

    private static bool IsServerActor(Player player) => Main.netMode == NetmodeID.Server &&
        !player.dead && NativeCombat.IsAuthoritativeActor(player);

    internal static bool UsingCatch(Player player) => IsServerActor(player) &&
        ModContent.GetInstance<MultiplayerTasks>().UsingCapture(player, player.HeldItem) != null;

    private static void CatchOwner(ILContext il)
    {
        var cursor = new ILCursor(il);
        if (!cursor.TryGotoNext(i => i.MatchCall<Player>("ItemCheck_CatchCritters")) ||
            !cursor.TryGotoPrev(MoveType.After, i => i.MatchLdsfld<Main>(nameof(Main.myPlayer))))
            throw new InvalidOperationException("TPA could not locate the native critter catch owner check.");
        cursor.Emit(OpCodes.Ldarg_0);
        cursor.EmitDelegate<Func<int, Player, int>>((owner, player) =>
            UsingCatch(player) ? player.whoAmI : owner);
    }

    private static bool CheckCatch(On_NPC.orig_CheckCatchNPC orig, NPC npc, Microsoft.Xna.Framework.Rectangle hitbox,
        Item item, Player player, bool lavaProof)
    {
        if (!IsServerActor(player)) return orig(npc, hitbox, item, player, lavaProof);
        var order = ModContent.GetInstance<MultiplayerTasks>().UsingCapture(player, item);
        if (order == null || !order.Matches(npc)) return false;
        var previous = catching;
        catching = order;
        try { return orig(npc, hitbox, item, player, lavaProof); }
        finally { catching = previous; }
    }

    internal static void ObserveCatchDrop(Item item, IEntitySource source)
    {
        if (catching is { } order && source is EntitySource_Caught { Catcher: Player player, Entity: NPC npc } &&
            ReferenceEquals(player, order.Actor) && order.Matches(npc))
            order.ObserveDrop(item);
    }

    internal static void UpdateAutomaticDoors(Player player)
    {
        if (!IsServerActor(player) || player.noBuilding || !ModContent.GetInstance<MultiplayerProbe>().ControllerValid)
            return;
        updatingServerDoors = true;
        try { player.doorHelper.Update(player); }
        finally { updatingServerDoors = false; }
    }

    private static void SkipDoorHelperLocalControls(On_NetMessage.orig_SendData original, int type, int remoteClient,
        int ignoreClient, NetworkText text, int number, float number2, float number3, float number4,
        int number5, int number6, int number7)
    {
        // Native auto-close sends the local player's controls before broadcasting the door change.
        // A dedicated server has no local player at Main.myPlayer.
        if (updatingServerDoors && type == MessageID.PlayerControls && number == Main.myPlayer) return;
        original(type, remoteClient, ignoreClient, text, number, number2, number3, number4, number5, number6, number7);
    }

    private static void TickBuffs(ILContext il)
    {
        var cursor = new ILCursor(il);
        if (!cursor.TryGotoNext(MoveType.Before,
            i => i.MatchLdsfld<Main>(nameof(Main.myPlayer)),
            i => i.MatchBneUn(out _),
            i => i.MatchLdsfld(typeof(BuffID.Sets).FullName!, nameof(BuffID.Sets.TimeLeftDoesNotDecrease))))
            throw new InvalidOperationException("TPA could not locate the native buff timer owner check.");
        cursor.Index++;
        AllowServerActor(cursor);
    }

    private static void RemoveExpiredBuffs(ILContext il)
    {
        var cursor = new ILCursor(il);
        if (!cursor.TryGotoNext(MoveType.Before,
            i => i.MatchStfld<Player>(nameof(Player.forceWerewolf)),
            i => i.MatchLdarg(0), i => i.MatchLdfld<Entity>(nameof(Entity.whoAmI)),
            i => i.MatchLdsfld<Main>(nameof(Main.myPlayer)), i => i.MatchBneUn(out _)))
            throw new InvalidOperationException("TPA could not locate the expired buff owner check.");
        cursor.Index += 4;
        AllowServerActor(cursor);
    }

    private static void GrabItems(ILContext il)
    {
        var cursor = new ILCursor(il);
        if (!cursor.TryGotoNext(MoveType.After, i => i.MatchLdsfld<Main>(nameof(Main.myPlayer))))
            throw new InvalidOperationException("TPA could not locate the native pickup owner check.");
        AllowServerActor(cursor);

        // OnPickup can consume an item without calling PickupItem, so mirror that removal too.
        int itemIndex = -1;
        if (!cursor.TryGotoNext(MoveType.After, i => i.MatchLdsfld<Main>(nameof(Main.item)),
            i => i.MatchLdloc(out itemIndex), i => i.MatchNewobj<Item>(), i => i.MatchStelemRef()))
            throw new InvalidOperationException("TPA could not locate pickup removal after the item hook.");
        cursor.Emit(OpCodes.Ldarg_0);
        cursor.Emit(OpCodes.Ldloc, il.Body.Variables[itemIndex]);
        cursor.EmitDelegate<Action<Player, int>>(SyncPickup);
    }

    private static void AllowServerActor(ILCursor cursor)
    {
        cursor.Emit(OpCodes.Ldarg_0);
        cursor.EmitDelegate<Func<int, Player, int>>((owner, player) =>
            IsServerActor(player) ? player.whoAmI : owner);
    }

    private static Item PickupItem(On_Player.orig_PickupItem orig, Player player, int slot, int itemIndex, Item item)
    {
        int stack = item.stack;
        int type = item.type;
        var tasks = IsServerActor(player) ? ModContent.GetInstance<MultiplayerTasks>() : null;
        var pickup = tasks?.TrackPickup(player, item, itemIndex);
        int beforePickup = pickup == null ? 0 : MultiplayerPickup.Count(player, type);
        var collection = tasks?.TrackWoodPickup(player, item, stack);
        int? limit = tasks?.PlanWoodPickupLimit(player, item);
        if (limit == 0) return item;
        int before = collection == null ? 0 : WoodCollection.Count(player, type);
        if (limit is int allowed && collection != null && allowed < stack)
        {
            Item portion = ItemLoader.TransferWithLimit(item.Clone(), allowed);
            try { orig(player, slot, itemIndex, portion); }
            finally
            {
                // Native pickup writes its remainder to the slot. Restore the part
                // held back by this order along with anything that did not enter inventory.
                int after = WoodCollection.Count(player, type);
                item.stack = stack - Math.Clamp(after - before, 0, allowed);
                Main.item[itemIndex] = item;
                collection.ConfirmPickup(item, item, stack, before, after, itemIndex);
                if (item.stack != stack) SyncPickup(player, itemIndex);
            }
            return item;
        }
        Item remainder = orig(player, slot, itemIndex, item);
        pickup?.Confirm(beforePickup, type, stack, remainder);
        collection?.ConfirmPickup(item, remainder, stack, before, WoodCollection.Count(player, type), itemIndex);
        if (!ReferenceEquals(item, remainder) || stack != remainder.stack)
            SyncPickup(player, itemIndex);
        return remainder;
    }

    private static void SyncPickup(Player player, int itemIndex)
    {
        if (IsServerActor(player)) NetMessage.SendData(MessageID.SyncItem, number: itemIndex);
    }
}
