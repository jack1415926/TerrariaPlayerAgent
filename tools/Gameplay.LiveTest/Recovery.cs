using System;
using System.Linq;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;

namespace TerrariaPlayerAgent.Common;

public sealed partial class LiveTest
{
    private int generation;
    private bool interrupted, sawDeath, chatSent;
    private NPC? merchant;
    private bool spawnedMerchant;
    private static bool Eye => NPC.AnyNPCs(NPCID.EyeofCthulhu);
    private static int Coins(Player p) => Count(p, ItemID.CopperCoin) + 100 * Count(p, ItemID.SilverCoin) +
        10000 * Count(p, ItemID.GoldCoin) + 1000000 * Count(p, ItemID.PlatinumCoin);
    private object Conditions(Player p) => new
    {
        p.dead,
        Demo.ActorGeneration,
        Main.dayTime,
        eye = Eye,
        Main.invasionType,
        Main.invasionSize,
        coins = Coins(p),
        merchant = merchant?.whoAmI,
        sawDeath,
        chatSent,
        interrupted
    };

    private void PrepareRecovery(Player p)
    {
        generation = Demo.ActorGeneration;
        interrupted = sawDeath = chatSent = false;
        if (spawnedMerchant && merchant != null && ReferenceEquals(merchant, Main.npc[merchant.whoAmI])) merchant.active = false;
        merchant = null;
        spawnedMerchant = false;
        if (Id == "event-supply")
        {
            if (!WorldEvents.Invasion) throw new InvalidOperationException("No active invasion");
            p.inventory[1] = new Item(ItemID.WoodenArrow, 100);
        }
        else if (Case.suite is "boss" or "event")
        {
            if (Eye || Main.invasionType != 0) throw new InvalidOperationException("Existing boss or invasion");
            Main.dayTime = Id != "night-eye";
            Main.time = 1000;
            p.inventory[0] = new Item(Id == "goblins" ? ItemID.GoblinBattleStandard : ItemID.SuspiciousLookingEye, 2);
        }
        switch (Id)
        {
            case "stale": p.inventory[0] = new Item(ItemID.Wood, 30); break;
            case "mine":
                p.inventory[0] = new Item(ItemID.CopperPickaxe);
                Main.tile[TargetX, TargetY].ResetToType(TileID.Iron);
                break;
            case "crate": p.inventory[0] = new Item(ItemID.WoodenCrate, 3); break;
            case "favorite": p.inventory[0] = new Item(ItemID.WoodenCrate) { favorited = true }; break;
            case "recall": p.inventory[0] = new Item(ItemID.RecallPotion); break;
            case "shop":
                int slot = NPC.NewNPC(new EntitySource_Misc("LiveTest"), (X + 8) * 16, Y * 16, NPCID.Merchant);
                if (slot >= Main.maxNPCs) throw new InvalidOperationException("No merchant slot");
                merchant = Main.npc[slot];
                spawnedMerchant = true;
                p.inventory[0] = new Item(ItemID.GoldCoin);
                break;
        }
    }

    private bool ObserveRecovery(Player p)
    {
        int stock = Count(p, ItemID.Wood);
        bool ok = false;
        switch (Id)
        {
            case "mention": case "private": ok = moving > 60 && p.Center.X - start > 320; break;
            case "bridge-cancel":
                int placed = Site.Count(t => t.HasTile && t.TileType == TileID.Platforms);
                if (stopped == 0 && placed is >= 2 and < 9)
                { stopped = age; revision = Demo.StopRevision; Send("action", "stop"); }
                ok = stopped > 0 && age >= stopped + 90 && Demo.StopRevision > revision && Tasks.CurrentGoalId == null &&
                    placed is >= 2 and < 9 && placed + Count(p, ItemID.WoodPlatform) == 9 && replies.Contains("取消");
                break;
            case "replace":
                if (!interrupted && p.Center.X - start > 65)
                { interrupted = true; Send("goal", "向左走三秒"); }
                ok = interrupted && age > 145 && p.Center.X < start - 70 && p.velocity.X < 0 && turns == 1;
                break;
            case "death":
                if (!interrupted && moving > 15) { interrupted = true; Send("action", "test_death"); }
                if (p.dead && !sawDeath) { sawDeath = true; Send("action", "test_respawn"); }
                ok = sawDeath && !p.dead && p.statLife > 0 && Demo.ActorGeneration > generation && age > 140 &&
                    Tasks.CurrentGoalId == null && !p.controlRight && Math.Abs(p.velocity.X) < .1f;
                break;
            case "clarify":
                if (!answered && Tasks.LiveIntent == "clarification" && age >= 25)
                { answered = true; Send("message", "补给箱"); }
                ok = answered && confirmations == 0 && proposals == 0 && stock == 8 &&
                    Stock(0, ItemID.Wood) == 12 && Stock(1, ItemID.Wood) == 10;
                break;
            case "social":
                if (!chatSent && Tasks.LiveIntent == "confirmation" && age >= 15)
                { chatSent = true; Send("message", "你好"); }
                ok = chatSent && confirmed && confirmations == 1 && SortedOnce(p);
                break;
            case "stale":
                ok = confirmed && replies.Contains("选区已变化") && age > 70 && stock == 30 && !Site.Any(t => t.HasTile);
                break;
            case "box-change":
                if (!interrupted && Tasks.CurrentGoalId != null && stock == 0 && Stock(0, ItemID.Wood) == 20)
                {
                    Main.chest[boxes[0]].item[0] = new Item(ItemID.StoneBlock, 20);
                    interrupted = true;
                    Log("fault", "wood replaced by stone");
                }
                ok = interrupted && !confirmed && proposals == 0 && age >= 120 && Tasks.CurrentGoalId == null && stock == 0 &&
                    Stock(0, ItemID.StoneBlock) == 20 && Count(p, ItemID.StoneBlock) == 0 && replies.Contains("不足");
                break;
            case "mine":
                ok = !Main.tile[TargetX, TargetY].HasTile && Count(p, ItemID.IronOre) == 1 &&
                    Tasks.CurrentGoalId == null && replies.Contains("已收集 1/1 铁矿石"); break;
            case "crate": ok = Count(p, ItemID.WoodenCrate) == 0 && ContainerSettled(p) && Tasks.CurrentGoalId == null; break;
            case "favorite": ok = accepted == false && replies.Contains("收藏") && p.inventory[0].favorited && Count(p, ItemID.WoodenCrate) == 1; break;
            case "shop": ok = Count(p, ItemID.Torch) == 5 && PurchaseSettled(p) && Coins(p) is > 0 and < 10000 && Tasks.CurrentGoalId == null; break;
            case "recall": ok = Count(p, ItemID.RecallPotion) == 0 && Math.Abs(p.Center.X / 16 - X) < 10 && Math.Abs(p.Bottom.Y / 16 - Main.spawnTileY) < 10; break;
            case "day-eye": ok = accepted == false && replies.Contains("白天") && !Eye && Count(p, ItemID.SuspiciousLookingEye) == 2; break;
            case "cancel-eye":
                if (age > 30 && !interrupted && replies.Contains("等待") && Tasks.CurrentGoalId != null)
                { interrupted = true; revision = Demo.StopRevision; Send("action", "stop"); }
                if (interrupted && Demo.StopRevision > revision && Main.dayTime)
                { Main.dayTime = false; Main.time = 1000; Log("night", age); }
                ok = age > 150 && interrupted && !Main.dayTime && !Eye && Count(p, ItemID.SuspiciousLookingEye) == 2 && Tasks.CurrentGoalId == null;
                break;
            case "night-eye": ok = Receipt("boss_spawned", out _) && Eye && Count(p, ItemID.SuspiciousLookingEye) == 1; break;
            case "event-supply":
                receivedTicks = confirmed && Tasks.CurrentGoalId == null && Count(p, ItemID.WoodenArrow) == 0 &&
                    Count(Controller, ItemID.WoodenArrow) == priorPlayerArrows + 100 ? receivedTicks + 1 : 0;
                ok = receivedTicks >= 18;
                break;
            case "goblins": ok = Receipt("event_started", out _) && Main.invasionType == 1 && Main.invasionSize > 0 && Count(p, ItemID.GoblinBattleStandard) == 1; break;
        }
        if (!ok || age < 12) return false;
        Pass();
        return true;
    }
}
