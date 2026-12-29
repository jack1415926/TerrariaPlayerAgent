using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace TerrariaPlayerAgent.GameplaySelfCheck;

internal sealed partial class GameplayFixture
{
    internal void RunGrowth()
    {
        EnsureContentSamples(ItemID.IronPickaxe, ItemID.LeadPickaxe, ItemID.IronBar, ItemID.LeadBar, ItemID.Wood,
            ItemID.WoodHelmet, ItemID.WoodBreastplate, ItemID.WoodGreaves, ItemID.WoodenBow, ItemID.WoodenArrow);
        for (int x = 35; x < 80; x++) ConstructionTile(x, 72, TileID.Stone);
        PutFeet(new Vector2(50 * 16 + 8, 72 * 16));
        owner.position = actor.position + new Vector2(64, 0);
        actor.velocity = owner.velocity = Vector2.Zero;
        Terraria.Main.dayTime = true;
        Terraria.Main.raining = Terraria.Main.eclipse = Terraria.Main.bloodMoon = false;
        Terraria.Main.invasionSize = 0;
        for (int i = 0; i < 58; i++) actor.inventory[i] = new Item();
        actor.inventory[0] = new Item(ItemID.CopperPickaxe);
        var selection = Activator.CreateInstance(asm.GetType("TerrariaPlayerAgent.Common.IntentSelection")!)!;
        string Speak(string line, string token = "") => (string)Call(tasks, "RouteCompanionMessage", 0, line, actor, selection, token)!;
        string Token() => (string)Property(Property(tasks.GetType().GetField("pendingModel", all)!.GetValue(tasks)!, "goal")!, "id")!;
        void Tick(int n) { for (int i = 0; i < n; i++) { Step(); Call(tasks, "ObserveEquipmentUpdate", actor); } }
        string? Id() => (string?)Property(tasks, "CurrentGoalId");
        Check(Speak("下矿带什么？").Contains("火把") && Speak("机骷怎么打？").Contains("多层长平台") &&
            Speak("霜月怎么打？").Contains("机动空间") && Id() == null && !Terraria.Main.snowMoon,
            "read-only field checks do not initiate a trip, fight or event");
        Check(Speak("你现在的装备怎么样？").Contains("镐力35%") && Speak("我们下一步应该做什么？").Contains("护甲"),
            "fresh character recognizes armor gaps and current tool");
        bool hard = Terraria.Main.hardMode, eye = NPC.downedBoss1;
        Terraria.Main.hardMode = NPC.downedBoss1 = true;
        string next = Speak("我们下一步应该做什么？");
        Terraria.Main.hardMode = hard;
        NPC.downedBoss1 = eye;
        Check(next.Contains("困难模式") && next.Contains("机械首领") && next.Contains("克苏鲁之眼") &&
            next.Contains("翅膀") && Id() == null, "progress changes routes without touching the foreground");
        Pipe("host-disconnect");
        actor.inventory[1] = new Item(ItemID.Wood, 60);
        actor.inventory[2] = new Item(ItemID.IronBar, 16);
        Check(Goal("优先提升采矿能力", out string missing) is false && Id() == null,
            $"no anvil blocks the order: {missing}");
        Check(WorldGen.PlaceObject(49, 71, TileID.Anvils, mute: true), "growth anvil");
        Check(Speak("给我准备装备").Contains("交给你") && Speak("我们下一步应该做什么？").Contains("可选") &&
            Speak("清单 木弓，只用备料").Contains("交给我") && Id() == null, "player delivery keeps recipient across inspection");
        Speak("取消提议", Token());
        actor.inventory[2].favorited = true;
        Check(Goal("优先提升采矿能力", out _) is false && Id() == null, "favorite bars cannot fund an upgrade");
        actor.inventory[2].favorited = false;
        Order("优先提升采矿能力");
        string? first = Id();
        Order("暂停成长");
        Tick(15);
        Check(first != null && first == Id() && Speak("成长评估").Contains("镐力") &&
            Stock(ItemID.IronBar) == 16 && Activity().Contains("暂停"), "pause and inspection preserve materials and plan");
        Order("继续成长");
        Order("原地等候");
        Tick(4);
        Check(Id() == null && Stock(ItemID.IronBar) == 16, "replacement cancels before material commit");
        Order("停止");
        Order("优先提升采矿能力");
        actor.inventory[7] = new Item(ItemID.GoldPickaxe);
        Tick(3);
        Check(Stock(ItemID.IronBar) == 16 && Id() == null, "newly acquired superior pick skips investment");
        actor.inventory[7].TurnToAir();
        Order("自主协助模式");
        Check(Speak("自主授权 提升采矿").Contains("确认") && Speak("确认", Token()).Contains("已授权"), "scoped prepared-only growth");
        Order("撤销自主授权");
        Tick(180);
        Check(Stock(ItemID.IronBar) == 16 && Id() == null, "withdrawn autonomy stays cancelled");
        Order("自主协助模式");
        Speak("自主授权 提升采矿");
        Speak("确认", Token());
        Step(18001);
        Tick(3);
        Check(Stock(ItemID.IronBar) == 16 && Id() == null && !Speak("自主状态").Contains("提升采矿("),
            "an expired growth grant cannot spend on a later review");
        Speak("自主授权 提升采矿");
        Speak("确认", Token());
        Tick(210);
        Check(actor.HeldItem.type == ItemID.IronPickaxe && Id() == null && Speak("自主状态").Contains("成长已核验"),
            $"offline one-shot pick upgrade: {Speak("自主状态")}");
        int remaining = Stock(ItemID.IronBar);
        Check(Goal("优先提升采矿能力", out _) is false && Stock(ItemID.IronBar) == remaining &&
            Speak("成长评估").Contains("镐力40%"), "new pick prevents redundant crafting");
        actor.inventory[7] = new Item(ItemID.LeadBar, 20);
        Check(Goal("优先提升采矿能力", out _) is false && Stock(ItemID.LeadBar) == 20,
            "small lead-over-iron gain does not justify a second upgrade");
        Order("建议模式");
        Tick(3800);
        Check(Speak("自主诊断").Contains("提醒 1 次") && Stock(ItemID.IronBar) == remaining, "stable need produces one suggestion");
        Order("指令模式");
        EnsureContentSamples(ItemID.HermesBoots);
        actor.inventory[10] = new Item(ItemID.HermesBoots);
        Order("给自己升级一下装备");
        actor.inventory[10].TurnToAir();
        Tick(5);
        Check(Id() == null && Call(tasks, "DescribeActivity")!.ToString()!.Contains("原有装备不可用"),
            "lost owned accessory cannot become a new craft");
        Check(WorldGen.PlaceObject(53, 71, TileID.WorkBenches, mute: true), "starter bench");
        int wood = Stock(ItemID.Wood);
        Order("给自己升级一下装备");
        Step();
        Order("暂停成长");
        Tick(12);
        Check(Stock(ItemID.Wood) == wood && Id() != null, "paused craft child cannot spend");
        Order("停止");
        Tick(3);
        Check(Id() == null && Stock(ItemID.Wood) == wood, "stopped growth cannot resume");
        string prepare = Speak("为挑战下一个 Boss 做准备。");
        Tick(32);
        Check(prepare.Contains("已接") && actor.armor.Take(3).Any(i => !i.IsAir) && Id() == null &&
            !Terraria.Main.npc.Any(n => n.active && n.boss), $"boss readiness equips one piece with no summon: {prepare} {Activity()}");
    }
}
