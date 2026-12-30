using System.Text.Json;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace TerrariaPlayerAgent.GameplaySelfCheck;

internal sealed partial class GameplayFixture
{
    internal void RunAssistance()
    {
        for (int x = 35; x < 85; x++) ConstructionTile(x, 72, TileID.Stone);
        var home = new Vector2(50 * 16 + 8, 72 * 16);
        PutFeet(home);
        owner.position = actor.position + new Vector2(64, 0);
        actor.velocity = owner.velocity = Vector2.Zero;
        actor.inventory[4] = new Item(ItemID.WoodenBow);
        actor.inventory[5] = new Item(ItemID.StoneBlock, 10);
        Terraria.Main.dayTime = true;
        Terraria.Main.raining = Terraria.Main.eclipse = Terraria.Main.bloodMoon = false;
        Terraria.Main.invasionSize = 0;
        var selection = Activator.CreateInstance(asm.GetType("TerrariaPlayerAgent.Common.IntentSelection")!)!;
        string Speak(string line, string token = "") =>
            (string)Call(tasks, "RouteCompanionMessage", 0, line, actor, selection, token)!;
        string Token()
        {
            var pending = tasks.GetType().GetField("pendingModel", all)!.GetValue(tasks)!;
            return (string)Property(Property(pending, "goal")!, "id")!;
        }
        string? Id() => (string?)Property(tasks, "CurrentGoalId");
        void Tick(int count) { for (int i = 0; i < count; i++) Step(); }
        string Status() { Goal("自主诊断", out string reply); return reply; }
        int Arrows() => actor.inventory.Take(58).Where(i => i.type == ItemID.WoodenArrow).Sum(i => i.stack);
        Tick(180);
        Check(Id() == null && Arrows() == 0 && Status().Contains("指令模式") &&
            Goal("自主授权 补箭", out _) is false, "default mode does not grant jobs");
        Order("建议模式");
        Tick(3700);
        Check(Status().Contains("提醒 1 次") && Arrows() == 0 && Id() == null &&
            !Accepted(Pipe("intent-poll")) && Poll().ValueKind == JsonValueKind.Null, $"persistent shortage gives one offline suggestion: {Status()}");
        Pipe("host-disconnect");
        Order("自主协助模式");
        Tick(181);
        Check(Id() == null && Arrows() == 0, "assist mode alone does not consume materials");
        Check(Speak("自主授权").Contains("指定") && Speak("自主状态").Contains("自主协助") &&
            Speak("你在等什么").Contains("指定") && Speak("补箭").Contains("已授权"),
            "one clarification and zero additional confirmations grant one backpack job");
        Step();
        Check(Id() == null && Status().Contains("补箭("), "missing workbench keeps the one-shot grant unspent");
        Check(WorldGen.PlaceObject(48, 71, TileID.WorkBenches, mute: true), "native workbench available");
        Step(60);
        int before = Stock(ItemID.Wood);
        Tick(12);
        Check(Arrows() == 100 && Stock(ItemID.Wood) == before - 4 && Stock(ItemID.StoneBlock) == 6 && Id() == null,
            $"one admitted preparation fills arrow target from exact stock: {Status()} arrows={Arrows()}");
        foreach (Item item in actor.inventory.Where(i => i.type == ItemID.WoodenArrow)) item.TurnToAir();
        Step(750);
        Tick(60);
        Check(Arrows() == 0 && Stock(ItemID.Wood) == before - 4, "consumed permit cannot recur after cooldown");

        var arrows = Terraria.Main.item[165] = new Item(ItemID.WoodenArrow, 15)
        {
            active = true, position = actor.position + new Vector2(42, 0), playerIndexTheItemIsReservedFor = owner.whoAmI
        };
        Order("自主授权 拾取木箭");
        Step();
        Check(Id() == null, "a human-reserved stack is ineligible");
        arrows.playerIndexTheItemIsReservedFor = actor.whoAmI;
        Step(61);
        Check(Id() != null && Activity().Contains("拾取木箭"), $"AI-reserved stack starts a pickup: {Status()}");
        arrows.playerIndexTheItemIsReservedFor = owner.whoAmI;
        Step();
        Check(Id() == null && Status().Contains("冷却") && Arrows() == 0, "changed reservation fails once and cools down");
        arrows.playerIndexTheItemIsReservedFor = actor.whoAmI;
        Order("自主授权 拾取木箭");
        Order("自主授权 补箭");
        Tick(12);
        Check(Arrows() == 100 && arrows.stack == 15, $"cooled pickup yields to independently granted supply: {Status()}");
        arrows.active = false;

        Order("自主授权 探索");
        Step();
        string? scout = Id();
        Check(scout != null && Activity().Contains("自主协助"), $"autonomous scouting starts a real plan: {Status()}");
        Check(Speak("自主授权").Contains("指定") && Speak("查看背包").Length > 0 &&
            Speak("你在等什么").Contains("指定") && Speak("跟随").Contains("已授权") &&
            Id() == scout && Status().Contains("跟随("), "bare follow answers the grant without taking over scouting");
        Check(Speak("自主授权").Contains("指定") && Speak("自主授权 整理背包").Contains("已授权") &&
            Speak("你在等什么").Contains("没有") && Speak("补充 补箭").Contains("失效") &&
            !Status().Contains("补箭(") && Id() == scout, "complete grant consumes the open choice only");
        Check(Speak("进度").Contains("探索") && Speak("自主授权 采铁矿").Contains("确认") &&
            Speak("取消提议", Token()).Contains("已取消") && Id() == scout, "progress and refusal keep the live scout");
        owner.inventory[0] = new Item(ItemID.WoodenSword);
        owner.itemAnimation = 10;
        Step();
        Check(Id() == scout && Activity().Contains("暂停"), "owner combat pauses lower priority work");
        owner.itemAnimation = 0;
        Step();
        Step(91);
        Check(Id() == scout && !Activity().Contains("暂停"), "safe window resumes the same job without new consent");
        Order("原地等候");
        Tick(80);
        Check(Id() == null && Activity().Contains("等候"), "manual guard replaces autonomous work and prevents restart");
        Order("停止");
        Check(Status().Contains("指令模式") && !actor.controlUseItem, "stop revokes runtime autonomy");

        Order("自主协助模式");
        Order("自主授权 跟随");
        owner.position = actor.position + new Vector2(212, 0);
        Tick(3);
        Check(Activity().Contains("跟随"), $"explicit follow grant uses companion navigation: {Status()}");
        Order("指令模式");
        Check(!Activity().Contains("跟随"), "mode change releases only automatic following");
        Order("跟随我");
        Order("建议模式");
        Check(Activity().Contains("跟随"), "mode selection cannot cancel manual follow");
        Order("停止");

        owner.position = actor.position + new Vector2(64, 0);
        var box = PlaceChest(53, 0);
        box.name = "箭箱";
        box.item[2] = new Item(ItemID.Wood, 4);
        box.item[5] = new Item(ItemID.StoneBlock, 4);
        Order("自主协助模式");
        foreach (string option in new[] { "跟随", "拾取木箭", "补箭", "补箭，取料 箭箱", "整理 箭箱",
            "整理背包", "快速堆叠 箭箱", "提升采矿", "探索", "采铁矿" })
        {
            string direct = Speak("自主授权 " + option);
            if (direct.Contains("提议：")) Speak("取消提议", Token());
            Order("指令模式");
            Order("自主协助模式");
            string prompt = Speak("自主授权");
            string answer = Speak(option);
            bool unavailableUpgrade = option == "提升采矿" && direct.EndsWith("只用背包现成材料，未授权。", StringComparison.Ordinal);
            Check(prompt.Contains(option.Replace("箭箱", "箱名")) &&
                (unavailableUpgrade
                    ? answer == direct + " 可改选其他授权项。" && Speak("你在等什么") == prompt &&
                        Speak("整理背包").Contains("已授权") && !Status().Contains("提升采矿(")
                    : answer == direct && (answer.Contains("已授权") || answer.Contains("提议："))),
                $"advertised option matches the direct decision: {option} / {direct} / {answer}");
            if (answer.Contains("提议：")) Speak("取消提议", Token());
            Order("指令模式");
            Order("自主协助模式");
        }
        Speak("自主授权");
        Check(Speak("快速堆叠 不存在箱").Contains("唯一") && Speak("你在等什么").Contains("指定") &&
            Speak("改成快速堆叠 箭箱").Contains("提议：") && Speak("取消提议", Token()).Contains("已取消"),
            "a wrong box can be corrected once without granting or repeating the request");
        Speak("自主授权");
        Speak("跟随我");
        Check(Activity().Contains("跟随") && Speak("你在等什么").Contains("没有"), "explicit follow remains a replacement");
        Order("停止");
        Order("自主协助模式");
        Check(Speak("自主授权 整理 箭箱").Contains("确认"), "single chest requires scoped approval");
        string consent = Token();
        box.name = "别的箱";
        Check(Speak("确认", consent).Contains("变化") && !Status().Contains("单箱整理") &&
            Speak("确认", consent).Contains("失效"), "renaming and late approval cannot install a grant");
        box.name = "箭箱";
        Speak("自主授权 整理 箭箱");
        consent = Token();
        Speak("撤销自主授权");
        Order("自主协助模式");
        Check(Speak("确认", consent).Contains("变化") && !Status().Contains("单箱整理"),
            "old consent does not cross a revoked mode session");
        var spare = PlaceChest(45, 1);
        spare.name = "备用箱";
        spare.item[1] = new Item(ItemID.Wood, 10);
        string question = Speak("自主授权 整理");
        string correction = Speak("改成箭箱");
        Check(question.Contains("箱") && correction.Contains("箭箱") && correction.Contains("确认"),
            $"multiple bins use one normal chest clarification and one bound offer: {question} / {correction}");
        Speak("确认", Token());
        Tick(175);
        Check(Id() == null && Status().Contains("单箱整理完成") && spare.item[1].stack == 10 && box.name == "箭箱",
            $"only the chosen chest is tidied: {Status()}");
        foreach (Item item in actor.inventory.Where(i => i.type is ItemID.WoodenArrow or ItemID.Wood or ItemID.StoneBlock))
            item.TurnToAir();
        Check(Speak("自主授权 补箭，取料 箭箱").Contains("确认") && Speak("确认", Token()).Contains("已授权"),
            "named box enters an authorized preparation exactly once");
        Tick(75);
        Check(Arrows() == 100 && spare.item[1].stack == 10 && box.item.All(i => i.IsAir),
            $"native supply uses only the bound box: {Status()}");
        Order("自主授权 采铁矿");
        Speak("确认", Token());
        Step();
        Check(Id() == null, "surface mining waits for exploration evidence");
        object map = Property(facilities, "Exploration")!;
        Call(map, "Note", new Point(55, 71), Enum.Parse(map.GetType().GetNestedType("Kind", all)!, "Ore"), (int)TileID.Iron);
        Step(61);
        Check(Id() != null && Activity().Contains("铁矿") && Stock(ItemID.IronOre) == 0,
            $"history can start a granted survey but cannot confirm any ore: {Status()}");
        Order("自主授权 跟随");
        owner.position = actor.position + new Vector2(300, 0);
        Tick(3);
        Check(Id() == null && Activity().Contains("跟随"), "moving owner preempts low-priority mining via explicit follow");
        Order("停止");
        PutFeet(home);
        owner.position = actor.position + new Vector2(64, 0);
        Order("自主协助模式");
        Step();
        Order("自主授权 探索");
        Step(18001);
        Tick(130);
        Check(Id() == null && Status().Contains("待用授权：无"), "time limit expires unstarted permission");
        var role = asm.GetType("TerrariaPlayerAgent.Common.CompanionRoleConfig")!;
        Field(demo, "<Role>k__BackingField", role.GetField("Logistics", all)!.GetValue(null)!);
        threat.position = actor.Center + new Vector2(26, 0) - threat.Size / 2;
        threat.active = true;
        threat.velocity = Vector2.Zero;
        foreach (string mode in new[] { "指令模式", "建议模式", "自主协助模式" })
        {
            Order(mode);
            Step();
            Check(!actor.controlUseItem && !((bool)Property(demo, "AttackInputActive")!), $"Logistics never attacks in {mode}");
        }
        threat.active = false;
        actor.inventory[9] = new Item(ItemID.LesserHealingPotion);
        actor.statLife = 22;
        actor.potionDelay = 0;
        Step(65);
        Check(actor.controlUseItem && actor.HeldItem.type == ItemID.LesserHealingPotion && Id() == null,
            "native emergency healing retains priority in Logistics assistance");
        actor.dead = true;
        Step();
        actor.dead = false;
        Check(Status().Contains("指令模式"), "death drops the mode and all permissions");
    }
}
