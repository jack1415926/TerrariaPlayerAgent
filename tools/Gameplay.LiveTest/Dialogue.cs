using System;
using System.Linq;
using System.Text.Json;
using Terraria;
using Terraria.ID;

namespace TerrariaPlayerAgent.Common;

public sealed partial class LiveTest
{
    private const string TestName = "松果验证员";
    private CompanionAppearance savedLook;
    private CompanionRoleConfig savedRole;
    private int conversationStep, lastTurn, confirmations, proposals;
    private int requestsBefore, repliesBefore, blockedBefore;
    private bool initialOffer, latePacket, unexpectedReadChange;
    private string inventoryBefore = "";
    private static string Inventory(Player p) => string.Join(",", p.inventory.Concat(p.armor).Concat(p.miscEquips)
        .Select(i => $"{i.type}/{i.stack}/{i.prefix}/{i.favorited}"));

    private void PrepareDialogue(Player p)
    {
        if (Id == "colloquial-wood") p.inventory[0] = new Item(ItemID.CopperAxe);
        conversationStep = lastTurn = confirmations = proposals = 0;
        initialOffer = latePacket = unexpectedReadChange = false;
        requestsBefore = LiveHttp.Sent;
        repliesBefore = LiveHttp.Returned;
        blockedBefore = LiveHttp.Blocked;
        switch (Case.setup)
        {
            case "soak":
                // Sealed lane limits incidental outdoor spawns. No changes once the run starts.
                for (int x = X - 23; x <= X + 23; x++)
                    for (int y = Y - 9; y < Y; y++)
                        if (y == Y - 9 || Math.Abs(x - X) == 23) Main.tile[x, y].ResetToType(TileID.Stone);
                break;
            case "saddle": p.miscEquips[3] = new Item(ItemID.SlimySaddle); break;
            case "recall-sync": p.inventory[0] = new Item(ItemID.RecallPotion); break;
            case "wood": p.inventory[0] = new Item(ItemID.Wood, 19); break;
            case "no-bait": p.inventory[0] = new Item(ItemID.WoodFishingPole); break;
        }
    }

    private void Turn(string text, string entry = "message")
    {
        lastTurn = age;
        conversationStep++;
        Send(entry, text);
    }

    private bool TrackProposal()
    {
        bool asking = Tasks.LiveIntent == "confirmation";
        if (asking && !initialOffer)
        {
            initialOffer = true;
            Log("proposal", new { age });
        }
        return asking;
    }

    private bool ObserveDialogue(Player p)
    {
        bool asking = TrackProposal();
        if (CheckReadOnly(p)) return true;
        if (Id is "pick-combined" or "pick-revise" or "keep-moving")
        {
            if (age >= Case.limit) { Finish("TIMEOUT", "Dialogue did not settle"); return true; }
            if (age - lastTurn < 15) return true;
            if (Id == "keep-moving")
            {
                if (conversationStep == 0) { revision = Demo.StopRevision; Turn("仓库查询 木材"); }
                else if (Demo.StopRevision != revision || Tasks.CurrentGoalId != null || !replies.Contains("保留"))
                    Finish("FAIL", "Inspection or refusal replaced movement");
                else if (conversationStep == 1) Turn("整理仓库");
                else if (conversationStep == 2 && asking) Turn("施工进度");
                else if (conversationStep == 3 && asking && replies.Contains("无施工任务")) Turn("你怎么还没弄好？");
                else if (conversationStep == 4 && asking && replies.Contains("正在移动 · 等你确认")) Turn("你先忙你的");
                else if (conversationStep == 5 && asking && replies.Contains("保持原来的安排")) Turn("取消提议");
                else if (conversationStep == 6 && age >= 100 && moving > 55 && p.Center.X - start > 120 &&
                    p.velocity.X > 0 && Tasks.LiveIntent == "none" && replies.Contains("已取消提议") &&
                    proposals == 1 && confirmations == 0 && Stock(0, ItemID.Wood) == 10 && Stock(1, ItemID.Wood) == 10) Pass();
                return true;
            }
            if (asking || proposals != 0 || confirmations != 0)
            { Finish("FAIL", "Local answer unexpectedly required confirmation"); return true; }
            if (conversationStep == 0 && Id == "pick-revise" && Tasks.LiveIntent == "clarification")
                Turn("刚才问什么？");
            else if (!answered && Tasks.LiveIntent == "clarification" && (Id == "pick-revise" || replies.Contains("数量")))
            {
                if (Stock(0, ItemID.Wood) != 10 || Stock(1, ItemID.Wood) != 10 || Count(p, ItemID.Wood) != 0)
                { Finish("FAIL", "Changed inventory before clarification"); return true; }
                answered = true;
                Turn(Id == "pick-revise" ? "左边那个，改成三个" : "左边那个，拿三个");
            }
            else if (answered && Tasks.LiveIntent == "none" && Tasks.CurrentGoalId == null &&
                Receipt("transfer_confirmed", out var taken) && Number(taken, "transferred") == 3 &&
                Number(taken, "x") == Main.chest[boxes[0]].x && Stock(0, ItemID.Wood) == 7 &&
                Stock(1, ItemID.Wood) == 10 && Count(p, ItemID.Wood) == 3) Pass();
            return true;
        }
        if (Id is "cancel-offer" or "query-offer" or "double-confirm" or "replace-offer")
        {
            if (age >= Case.limit) { Finish("TIMEOUT", "Proposal sequence unfinished"); return true; }
            if (age - lastTurn < 25) return true;
            bool untouched = Count(p, ItemID.Wood) == 0 && Stock(0, ItemID.Wood) == 10 && Stock(1, ItemID.Wood) == 10;
            if (conversationStep == 0)
            {
                if (!untouched) { Finish("FAIL", "Sorting before consent"); return true; }
                if (!asking) { Finish("FAIL", "Required proposal missing"); return true; }
                if (Id == "replace-offer") Turn("向右走三秒", "goal");
                else Turn(Id switch { "cancel-offer" => "取消提议", "query-offer" => "状态", _ => "确认" });
                return true;
            }
            if (conversationStep == 1)
            {
                if (Id == "query-offer" && (!asking || !replies.Contains("生命") || !untouched))
                { Finish("FAIL", "Status query lost or executed pending offer"); return true; }
                Turn("确认");
                return true;
            }
            if (age - lastTurn < 55) return true;
            bool cancelled = Id is "cancel-offer" or "replace-offer";
            bool ok = cancelled ? untouched && replies.Contains("失效") && confirmations == 1 &&
                    (Id == "replace-offer" ? moving > 40 && p.Center.X - start > 80 : replies.Contains("取消")) :
                SortedOnce(p) &&
                    (Id == "double-confirm" ? confirmations == 2 && replies.Contains("失效") : confirmations == 1);
            if (ok && proposals == 1 && Tasks.LiveIntent == "none") Pass();
            else if (cancelled || Tasks.CurrentGoalId == null) Finish("FAIL", "Confirmation identity or sort balance mismatch");
            return true;
        }
        if (Id == "colloquial-wood")
        {
            if (asking || Tasks.CurrentGoalId != null || Count(p, ItemID.Wood) != 0)
            { Finish("FAIL", "Unexpected task or proposal before wood quantity"); return true; }
            if (age >= Case.limit) { Finish("TIMEOUT", "Wood clarification did not settle"); return true; }
            if (age - lastTurn < 15) return true;
            if (conversationStep == 0 && Tasks.LiveIntent == "clarification" && replies.Contains("砍树收集多少"))
                Turn("算了，回来吧");
            else if (conversationStep == 1 && Tasks.LiveIntent == "none" && replies.Contains("回到你身边"))
                Turn("补充 十块");
            else if (conversationStep == 2 && Tasks.LiveIntent == "none" && replies.Contains("已失效")) Pass();
            return true;
        }
        if (!Id.StartsWith("colloquial-")) return false;
        bool satisfied = Id switch
        {
            "colloquial-life" => p.ConsumedLifeCrystals == 1 && p.statLifeMax == 120 && Count(p, ItemID.LifeCrystal) == 0,
            "colloquial-hook" => p.miscEquips[4].type == ItemID.GrapplingHook && Count(p, ItemID.GrapplingHook) == 0,
            "colloquial-gear" => replies.Contains("功能装备") && replies.Contains("抓钩"),
            "colloquial-bag" => replies.Contains("木材") && replies.Contains("19"),
            "colloquial-off" or "colloquial-off-alt" => !p.mount.Active && p.miscEquips[3].type == ItemID.SlimySaddle,
            "colloquial-fish" or "colloquial-number" => replies.Contains("鱼饵") && Count(p, ItemID.WoodFishingPole) == 1,
            "colloquial-house" => asking && replies.Contains("木屋") && replies.Contains("12") && replies.Contains("7") && Site.All(t => !t.HasTile),
            "colloquial-sort" => Tasks.LiveIntent == "clarification" && Stock(0, ItemID.Wood) == 10 && Stock(1, ItemID.Wood) == 10,
            _ => false
        };
        if (satisfied && age >= 20) { Pass(); return true; }
        if (age >= 90 && !satisfied)
        {
            phase = "phrasing";
            if (replies.Contains("没听懂") || replies.Contains("未连接模型"))
                Finish("FAIL", "Offline phrasing not handled; no domain execution");
            else Finish("INCONCLUSIVE", "No verified action or clarification");
            return true;
        }
        return true;
    }

    private bool SortedOnce(Player p) =>
        Receipt("warehouse_sorted", out var proof) && Number(proof, "moved") > 0 &&
        Count(p, ItemID.Wood) == 0 && (Stock(0, ItemID.Wood), Stock(1, ItemID.Wood)) is (20, 0) or (0, 20);

    private bool ModelConversation(Player p, bool asking)
    {
        if (LiveHttp.Failure != null)
        { Finish("ERROR", LiveHttp.Failure); return true; }
        if (Id == "protocol-limit")
        {
            if (LiveHttp.Blocked > blockedBefore && LiveHttp.Sent == requestsBefore && Count(p, ItemID.Wood) == 0 &&
                Stock(0, ItemID.Wood) == 20 && !asking && Tasks.LiveIntent == "none" && outcome == "error") { Pass(); return true; }
        }
        else if (Id == "protocol-late")
        {
            if (conversationStep == 0 && LiveHttp.Sent > requestsBefore) Turn("向右走三秒", "goal");
            if (asking || Count(p, ItemID.Wood) != 0 || Stock(0, ItemID.Wood) != 20)
            { Finish("FAIL", "Stale response revived or executed"); return true; }
            if (latePacket && LiveHttp.Returned > repliesBefore && moving > 50 && age - lastTurn > 105 && p.velocity.X > 0 &&
               Tasks.LiveIntent == "none" && p.Center.X - start > 120) { Pass(); return true; }
        }
        else
        {
            if (Id == "model-quantity" && conversationStep == 0)
            {
                if (asking || Count(p, ItemID.Wood) != 0 || Stock(0, ItemID.Wood) != 20)
                { Finish("FAIL", "Missing quantity was guessed or inventory changed"); return true; }
                if (Tasks.LiveIntent == "clarification")
                {
                    if (outcome != "clarify" || !replies.Contains("数量") || LiveHttp.Returned != repliesBefore + 1)
                    { Finish("FAIL", "Expected one model question about quantity"); return true; }
                    Turn("八块");
                }
            }
            if (asking && !confirmed && age >= 30)
            {
                int expected = Id == "model-quantity" ? 2 : 1;
                if (skill != "take_chest" || outcome != "propose" || LiveHttp.Returned != repliesBefore + expected ||
                    Count(p, ItemID.Wood) != 0 || Stock(0, ItemID.Wood) != 20 ||
                    !replies.Contains("补给箱") || !replies.Contains("木材") || !replies.Contains("×8"))
                { Finish("FAIL", "Unexpected proposal, refused confirmation"); return true; }
                confirmed = true;
                Turn("确认");
            }
            if (confirmed && confirmations == 1 && Receipt("transfer_confirmed", out var e) &&
                ChestTransfer(e) && Count(p, ItemID.Wood) == 8 && Stock(0, ItemID.Wood) == 12)
            { Pass(); return true; }
            if (Case.suite == "model" && LiveHttp.Blocked > blockedBefore)
            { Finish("BLOCKED", "Request budget exhausted"); return true; }
        }
        if (age >= Case.limit) Finish("TIMEOUT", "No verified host outcome");
        return true;
    }

    internal static void IncomingIntent()
    {
        if (current is { } r)
        {
            r.latePacket = r.Id == "protocol-late" && r.conversationStep > 0;
            r.Log("intent-arrival", new { r.latePacket });
        }
    }

    private bool Sync(Player p)
    {
        if (Id == "sync-role")
        {
            if (conversationStep == 0 && age > 15) Turn("begin", "edit");
            if (conversationStep == 1 && Demo.Role.IsLogistics && p.name == TestName && age - lastTurn > 40)
                Turn("攻击蓝史莱姆", "named");
            if (conversationStep == 2 && age - lastTurn > 45 && replies.Contains(CompanionRoleQuery.LogisticsCombatDeniedReply) &&
                Tasks.CurrentGoalId == null && p.hairColor.R == 51 && p.hairColor.G == 102 && p.hairColor.B == 153)
                Turn("restore", "edit");
            if (conversationStep == 3 && age - lastTurn > 45 && p.name != TestName && Demo.Role.IsCombat)
            { Pass(); return true; }
            if (age >= Case.limit) Finish("TIMEOUT", "No verified logistics denial and appearance restoration");
            return true;
        }
        if (Id == "sync-death")
        {
            if (!interrupted && moving > 15) { interrupted = true; Turn("test_death", "action"); }
            if (p.dead && !sawDeath) { sawDeath = true; lastTurn = age; }
            if (sawDeath && age - lastTurn > 48 && conversationStep == 1) Turn("test_respawn", "action");
        }
        bool ok = Id switch
        {
            "sync-hook" => p.miscEquips[4].type == ItemID.GrapplingHook && Count(p, ItemID.GrapplingHook) == 0,
            "sync-life" => p.ConsumedLifeCrystals == 1 && p.statLifeMax == 120 && Count(p, ItemID.LifeCrystal) == 0,
            "sync-mount" => p.mount.Active && p.mount.Type == MountID.Slime,
            "sync-teleport" => Count(p, ItemID.RecallPotion) == 0 && Math.Abs(p.Bottom.Y / 16 - Main.spawnTileY) < 10,
            "sync-death" => sawDeath && !p.dead && Demo.ActorGeneration > generation && p.statLife > 0,
            _ => false
        };
        if (ok && age - lastTurn >= 85) Pass(); // Final verdict also requires independent client evidence.
        else if (age >= Case.limit) Finish("TIMEOUT", "No server change to synchronize");
        return true;
    }
}
