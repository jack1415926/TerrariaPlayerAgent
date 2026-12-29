using System.Linq;
using Terraria;
using Terraria.ID;

namespace TerrariaPlayerAgent.Common;

public sealed partial class MultiplayerTasks
{
    internal string LiveIntent => ActivePendingOffer() != null ? "confirmation" :
        pendingModel?.goal.Intent is { } intent ? intent.WaitingForAnswer ? "clarification" : "host" : "none";
}

public sealed partial class LiveTest
{
    private bool? accepted;
    private string outcome = "", skill = "";
    private bool confirmed;

    internal static void Accepted(int sender, bool ok)
    {
        if (current is not { } r) return;
        if (sender != Probe.ControllerSlot)
        {
            r.Log("visitor-accepted", new { sender, ok });
            return;
        }
        r.accepted = ok;
        r.Log("accepted", ok);
    }

    internal static void Intent(string type, string name)
    {
        if (current is not { } r) return;
        r.outcome = type;
        r.skill = name;
        r.Log("host-result", new { type, name });
    }

    private void Equipment(Player p)
    {
        accepted = null;
        confirmed = false;
        outcome = skill = "";
        p.ClearBuff(BuffID.Ironskin);
        p.hideMisc = 0;
        switch (Case.setup)
        {
            case "crystal": p.inventory[0] = new Item(ItemID.LifeCrystal); break;
            case "hook": p.inventory[7] = new Item(ItemID.GrapplingHook); break;
            case "hook-on": p.miscEquips[4] = new Item(ItemID.GrapplingHook); break;
            case "pet": p.inventory[7] = new Item(ItemID.EatersBone); break; // 吞噬怪骨头
            case "light": p.miscEquips[1] = new Item(ItemID.FairyBell); break;
            case "slime":
                p.miscEquips[3] = new Item(ItemID.SlimySaddle);
                p.mount.SetMount(MountID.Slime, p);
                break;
        }
    }

    private bool AutoConfirm(Player p)
    {
        TrackProposal();
        if (age >= (Id == "social" ? 70 : 30) && !confirmed && Tasks.LiveIntent == "confirmation")
        {
            confirmed = true;
            Send("message", "确认");
            return true;
        }
        return false;
    }

    private bool CheckReadOnly(Player p)
    {
        bool asking = TrackProposal();
        bool readOnly = Case.command is "查看整备" or "已知设施" or "记忆库存 木材" or "查询永夜刃配方" or
            "你有什么装备？" or "看看你的背包" or "gear status";
        if (!readOnly) return false;
        unexpectedReadChange |= Inventory(p) != inventoryBefore || Tasks.CurrentGoalId != null;
        if (unexpectedReadChange || asking)
        { Finish("FAIL", "Read-only query requested confirmation or changed inventory/task"); return true; }
        return false;
    }

    private bool ObserveInteraction(Player p)
    {
        if (CheckReadOnly(p)) return true;
        if (AutoConfirm(p)) return true;
        bool ok = Case.command switch
        {
            "查看整备" or "gear status" => replies.Contains("功能装备") && replies.Contains("防御") && replies.Contains("生命"),
            "装备抓钩" => p.miscEquips[4].type == ItemID.GrapplingHook && Count(p, ItemID.GrapplingHook) == 0,
            "卸下抓钩" => p.miscEquips[4].IsAir && Count(p, ItemID.GrapplingHook) == 1,
            "装备宠物" => p.miscEquips[0].type == ItemID.EatersBone && Count(p, ItemID.EatersBone) == 0,
            "解除照明宠物" => p.miscEquips[1].type == ItemID.FairyBell && p.hideMisc[1],
            "解除坐骑" => !p.mount.Active && p.miscEquips[3].type == ItemID.SlimySaddle,
            "已知设施" => replies.Contains("已知设施"),
            "记忆库存 木材" => replies.Contains("历史快照") || replies.Contains("没有这个物品的历史库存记录"),
            "查询永夜刃配方" => replies.Contains("永夜刃") && replies.Contains("草剑"),
            _ => false
        };
        if (ok && age >= 12) { Pass(); return true; }
        if (age >= 60 && Id != "social" && Case.suite != "model" && Case.entry == "message" && (replies.Contains("没听懂") || replies.Contains("没有配置") ||
            replies.Contains("尚未配置") || replies.Contains("未连接") || outcome is "chat" or "no_action"))
        {
            phase = "offline-routing";
            Finish("FAIL", "No offline action or query result");
            return true;
        }
        return false;
    }

    private static int Count(Player p, int type) => p.inventory.Where(i => i.type == type).Sum(i => i.stack);
}
