using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace TerrariaPlayerAgent.GameplaySelfCheck;

internal sealed partial class GameplayFixture
{
    internal void RunBackpack()
    {
        for (int x = 35; x < 85; x++) ConstructionTile(x, 72, TileID.Stone);
        PutFeet(new Vector2(50 * 16 + 8, 72 * 16));
        owner.position = actor.position + new Vector2(64, 0);
        actor.velocity = owner.velocity = Vector2.Zero;
        Terraria.Main.dayTime = true;
        Terraria.Main.raining = Terraria.Main.eclipse = Terraria.Main.bloodMoon = false;
        Terraria.Main.invasionSize = 0;
        var selection = Activator.CreateInstance(asm.GetType("TerrariaPlayerAgent.Common.IntentSelection")!)!;
        string Speak(string line, string token = "") => (string)Call(tasks, "RouteCompanionMessage", 0, line, actor, selection, token)!;
        string Token()
        {
            var pending = tasks.GetType().GetField("pendingModel", all)!.GetValue(tasks)!;
            return (string)Property(Property(pending, "goal")!, "id")!;
        }
        void Tick(int ticks) { for (int i = 0; i < ticks; i++) Step(); }
        string Status() => TaskState().GetProperty("lastWorldWork").ToString();
        var bag = actor.inventory;
        for (int i = 0; i < bag.Length; i++) bag[i] = new Item();
        var human = owner.inventory[11] = new Item(ItemID.Wood, 23);
        var held = bag[14] = new Item(ItemID.Wood, 6);
        actor.selectedItem = 14;
        var hot = bag[0] = new Item(ItemID.Wood, 4);
        var fav = bag[12] = new Item(ItemID.Wood, 5) { favorited = true };
        var coin = bag[50] = new Item(ItemID.SilverCoin, 3);
        var ammo = bag[54] = new Item(ItemID.WoodenArrow, 7);
        bag[33] = new Item(ItemID.Wood, 10);
        bag[45] = new Item(ItemID.Wood, 15);
        bag[46] = new Item(ItemID.WoodenSword);
        bag[47] = new Item(ItemID.WoodenSword) { prefix = PrefixID.Legendary };
        Check(Speak("整理一下你的背包。").Contains("已接收"), "offline sorting without confirmation");
        Tick(3);
        Check(bag[10].type == ItemID.WoodenSword && bag[11].type == ItemID.WoodenSword &&
            bag.Take(50).Count(i => i.prefix == PrefixID.Legendary) == 1 && bag[13].stack == 25 &&
            bag[14] == held && bag[12] == fav && bag[0] == hot && bag[50] == coin && bag[54] == ammo,
            $"native order, merge and fixed slots: {Status()}");
        bag[41] = new Item(ItemID.Wood, 2);
        Order("整理背包，但保留施工材料。");
        Tick(3);
        Check(bag[41].stack == 2 && bag[13].stack == 25, "construction material pinned");
        var first = PlaceChest(52, 0);
        first.name = "甲箱";
        var second = PlaceChest(46, 1);
        second.name = "乙箱";
        foreach (Chest box in new[] { first, second })
        {
            for (int i = 1; i < box.item.Length; i++) box.item[i] = new Item(ItemID.WoodenSword);
            box.item[0] = new Item(ItemID.Wood);
            box.item[0].stack = box.item[0].maxStack - 8;
        }
        Order("授权存入 甲箱");
        Order("授权存入 乙箱");
        Check(Goal($"share refresh {first.x} {first.y}", out _) is false &&
            Goal("共享授权", out string grants) is true && grants.Contains("仅快速存入"),
            "deposit does not grant shared read access");
        Check(Speak("把背包里的材料快速堆叠到附近箱子。").Contains("已接收"), "direct authorized quick stack");
        Check(Goal("整理背包", out _) is false && Speak("整理背包").Contains("占用"), "active work keeps its slots");
        Tick(12);
        Check(first.item[0].stack == first.item[0].maxStack && second.item[0].stack == second.item[0].maxStack &&
            bag[13].stack == 9 && Status().Contains("partial"), $"partial capacity across two bins: {Status()}");
        first.item[1].TurnToAir();
        Order("背包快满了，先回去存东西。");
        Step();
        Order("停止");
        Tick(6);
        Check(first.item[1].stack == 9 && bag[41].stack == 2 && Status().Contains("cancelled"),
            $"stop after first commit: {Status()}");
        Order("快速堆叠");
        Order("撤销共享授权");
        Tick(3);
        Check(bag[41].stack == 2 && human == owner.inventory[11] && human.stack == 23, "revocation and human isolation");
        Check(Speak("快速堆叠").Contains("确认"), "missing deposit grant requires scope confirmation");
        string old = Token();
        Check(Speak("取消提议", old).Contains("已取消") && Speak("确认", old).Contains("失效"), "reject bound proposal");
        Tick(3);
        Check(bag[41].stack == 2 && Property(tasks, "CurrentGoalId") == null, "late consent cannot start a deposit");
        Order("授权存入 甲箱");
        Order("快速堆叠");
        int chestIndex = Array.IndexOf(Terraria.Main.chest, first);
        owner.chest = chestIndex;
        Tick(4);
        owner.chest = -1;
        Check(bag[41].stack == 2 && Status().Contains("no_capacity"), "occupied chest skipped");
        Order("快速堆叠");
        Terraria.Main.chest[chestIndex] = new Chest { x = first.x, y = first.y, name = first.name };
        Tick(4);
        Terraria.Main.chest[chestIndex] = first;
        Check(bag[41].stack == 2 && Status().Contains("no_capacity"), "replacement chest not authorized");
        Order("快速堆叠");
        Order("原地等候");
        Tick(4);
        Check(bag[41].stack == 2 && Status().Contains("cancelled"), "replacement command keeps uncommitted stock");
        Order("停止");
        Order("撤销共享授权");
        Order("自主协助模式");
        Check(Speak("自主授权 快速堆叠 甲箱").Contains("确认") && Speak("确认", Token()).Contains("已授权"),
            "one scoped autonomous permit");
        Tick(185);
        Check(bag[41].stack == 2, "small deposit does not spend permit");
        bag[41].stack = 30;
        Tick(70);
        Check(bag[41].IsAir && Status().Contains("assistance") && Status().Contains("stacked"),
            $"idle post-gather stock triggers offline assistance: {Status()}");
        bag[41] = new Item(ItemID.Wood, 30);
        Tick(650);
        Check(bag[41].stack == 30, "one-shot permit stays spent");
        bag[42] = new Item(ItemID.Wood, 3);
        bag[43] = new Item(ItemID.Wood, 4);
        Order("自主授权 整理背包");
        Tick(70);
        Check(Status().Contains("pack_sorted") && Status().Contains("assistance") &&
            bag.Any(i => i.type == ItemID.Wood && i.stack == 37), $"one autonomous consolidation: {Status()}");
        Order("授权存入 甲箱");
        Order("快速堆叠");
        actor.dead = true;
        Step();
        actor.dead = false;
        Tick(3);
        Check(bag.Any(i => i.type == ItemID.Wood && i.stack == 37) && Property(tasks, "CurrentGoalId") == null, "death cannot revive deposit");
    }
}
