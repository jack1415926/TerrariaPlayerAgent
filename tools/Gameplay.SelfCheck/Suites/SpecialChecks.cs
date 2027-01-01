using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Game = Terraria.Main;

namespace TerrariaPlayerAgent.GameplaySelfCheck;

internal sealed partial class GameplayFixture
{
    internal void RunSpecial()
    {
        for (int x = 30; x < 85; x++) ConstructionTile(x, 80, TileID.Stone);
        PutFeet(new Vector2(50 * 16 + 8, 80 * 16));
        owner.position = actor.position - new Vector2(48, 0);
        var selection = Activator.CreateInstance(asm.GetType("TerrariaPlayerAgent.Common.IntentSelection")!)!;
        string Speak(string line, string token = "") => (string)Call(tasks, "RouteCompanionMessage", 0, line, actor, selection, token)!;
        string Token() => (string)Property(Property(tasks.GetType().GetField("pendingModel", all)!.GetValue(tasks)!, "goal")!, "id")!;
        string? Id() => (string?)Property(tasks, "CurrentGoalId");
        void Tick(int ticks) { for (int i = 0; i < ticks; i++) Step(); }
        actor.inventory[8] = new Item(ItemID.GuideVoodooDoll);
        var lava = Game.tile[51, 79];
        lava.LiquidType = LiquidID.Lava;
        lava.LiquidAmount = 255;
        Check(Goal($"panel item drop 8 {ItemID.GuideVoodooDoll} 0", out string danger) is false &&
            danger.Contains("岩浆") && actor.inventory[8].stack == 1, "ordinary handoff refuses indirect lava offering");
        lava.LiquidAmount = 0;
        actor.inventory[8].TurnToAir();
        Check(Speak("准备召唤血肉墙。").Contains("向导巫毒娃娃") && Id() == null, "preparation never issues a trigger");
        Check(Speak("帮我检查石巨人的召唤条件。").Contains("丛林蜥蜴电池") && Id() == null,
            "offline condition query preserves state");
        Check(Speak("去海边钓猪龙鱼公爵。").Contains("松露虫") && Id() == null, "Duke needs native ocean fishing supplies");
        Check(Speak("使用附魔月晷").Contains("放置") && !Game.fastForwardTimeToDusk, "inventory alone cannot advance time");
        Check(WorldGen.PlaceObject(47, 79, TileID.Sundial, mute: true), "placed dial for consent checks");
        int priorCooldown = Game.sundialCooldown;
        Game.sundialCooldown = 3;
        Check(Speak("使用附魔日晷").Contains("冷却") && Id() == null, "cooldown blocks interaction");
        Game.sundialCooldown = 0;
        Check(Speak("使用附魔日晷").Contains("确认") && !Game.fastForwardTimeToDawn, "time change waits for consent");
        string dial = Token();
        Game.sundialCooldown = 2;
        Check(Speak("确认", dial).Contains("变化") && !Game.fastForwardTimeToDawn, "cooldown rechecked before use");
        Game.sundialCooldown = priorCooldown;
        Check(Speak("血月来了，协助我战斗。").Contains("未发生") && !Game.bloodMoon, "combat order does not start event");
        Game.bloodMoon = true;
        Check(Speak("血月来了，协助我战斗。").Contains("跟随"), "event support reuses follow");
        Vector2 beforeShelter = owner.position;
        owner.position += new Vector2(0, 64);
        ConstructionTile((int)(owner.Center.X / 16), 84, TileID.Stone);
        Tick(2);
        Check(Activity().Contains("跟随") && !actor.controlDown,
            "event defender stays near a sheltered controller without attempting to enter the sealed room");
        owner.position = beforeShelter;
        object companion = tasks.GetType().GetField("companion", all)!.GetValue(tasks)!;
        bool Supporting() => Property(companion, "EventSupport") is "血月";
        void Revive()
        {
            actor.dead = false;
            Call(demo, "RecordActorRespawn");
            Tick(2);
        }
        owner.dead = true;
        Tick(2);
        Check(Supporting(), "event support stays active when the owner is down");
        owner.dead = false;
        actor.dead = true;
        Tick(2);
        Revive();
        Check(Supporting(), "same actor native respawn continues only the event order");
        actor.dead = true;
        Tick(2);
        Order("停止");
        Revive();
        Check(!Supporting() && !Activity().Contains("跟随"), "stop during death cancels event recovery");
        Order("血月来了，协助我战斗");
        Order("原地等候");
        Tick(2);
        Check(!Supporting(), "replacement order drops event support");
        Order("血月来了，协助我战斗");
        actor.dead = true;
        Tick(2);
        Game.bloodMoon = false;
        Tick(2);
        Game.bloodMoon = true;
        Revive();
        Check(!Supporting(), "event ending while dead cannot transfer to the next event");
        Order("血月来了，协助我战斗");
        Call(demo, "RecordActorRespawn");
        Tick(2);
        Check(!Supporting(), "unobserved generation replacement does not inherit the order");
        Order("血月来了，协助我战斗");
        Game.bloodMoon = false;
        Tick(2);
        Check(!Activity().Contains("跟随"), "follow ends with event");
        Game.pumpkinMoon = Game.snowMoon = Game.eclipse = NPC.TowerActiveSolar = true;
        string events = Speak("事件协作状态");
        Check(events.Contains("日食") && events.Contains("霜月") && events.Contains("南瓜月") && events.Contains("日耀柱"),
            "event readout retains simultaneous native flags");
        Game.pumpkinMoon = Game.snowMoon = Game.eclipse = NPC.TowerActiveSolar = false;
        Game.pumpkinMoon = true;
        NPC.waveNumber = 4;
        Check(Speak("事件协作状态").Contains("第 4 波"), "server wave is independent of the client HUD");
        var priority = asm.GetType("TerrariaPlayerAgent.Common.WorldEvents")!.GetMethod("Priority", all)!;
        int Rank(int type) => (int)priority.Invoke(null, [new NPC { type = type, damage = 60, target = 255 }, owner])!;
        int early = Rank(NPCID.Pumpking);
        NPC.waveNumber = 5;
        Check(early > 0 && Rank(NPCID.Pumpking) > early && Rank(NPCID.BlueSlime) == 0 && Rank(NPCID.IceQueen) == 0,
            "late pumpkin wave rewards only its own participants");
        Game.pumpkinMoon = false;
        Game.snowMoon = true;
        Check(Rank(NPCID.IceQueen) > 0 && Rank(NPCID.Pumpking) == 0, "snow wave uses native event group");
        Check(Speak("霜月来了，协助我战斗。").Contains("跟随"), "wave support accepted");
        Tick(2);
        NPC.waveNumber++;
        Tick(2);
        Check(Activity().Contains("跟随"), "wave transition preserves the support order");
        Game.snowMoon = false;
        NPC.waveNumber = 0;
        actor.itemTime = 5;
        Tick(1);
        Check(!Activity().Contains("跟随"), "event cleanup is not starved by native action cooldown");
        actor.itemTime = 0;
        Game.invasionType = 4;
        Game.invasionSize = 60;
        Check(Speak("事件协作状态").Contains("火星暴乱"), "invasion size and type reported");
        Game.invasionType = Game.invasionSize = 0;
        Check(Speak("入侵开始后帮我补充弹药。").Contains("确认"), "player delivery is scoped, no implicit purchases");
        Speak("确认", Token());
        Tick(5);
        Check(Id() != null && Activity().Contains("等待入侵"), "invasion wait cannot execute prematurely");
        Order("停止");
        Game.invasionType = 1;
        Game.invasionSize = 30;
        Tick(5);
        Check(Id() == null, "stopped invasion wait cannot revive");
        Game.invasionType = Game.invasionSize = 0;
        EnsureContentSamples(ItemID.WoodenArrow);
        actor.inventory[6] = new Item(ItemID.WoodenArrow, 100);
        Speak("入侵开始后帮我补充木箭");
        Speak("确认", Token());
        Tick(4);
        Check(Stock(ItemID.WoodenArrow) == 100 && Id() != null, "resupply preserves arrows until invasion");
        Game.invasionType = 3;
        Game.invasionSize = 40;
        Tick(16);
        Check(Stock(ItemID.WoodenArrow) == 0 && Id() == null &&
            Game.item.Any(i => i.active && i.type == ItemID.WoodenArrow && i.stack == 100),
            $"one actual handoff after pirate invasion: {Call(tasks, "DescribeActivity")}");
        Game.invasionType = Game.invasionSize = 0;
        Check(WorldGen.PlaceObject(53, 79, TileID.LihzahrdAltar, mute: true), "real registered altar placed");
        var cell = actor.inventory[3] = new Item(ItemID.LihzahrdPowerCell, 2);
        bool hard = Game.hardMode, plant = NPC.downedPlantBoss;
        try
        {
            Game.hardMode = false;
            Check(Speak("召唤石巨人").Contains("世纪之花") && cell.stack == 2, "progression gate blocks consumption");
            // Only this isolated fixture supplies the pre-existing progression conditions.
            Game.hardMode = NPC.downedPlantBoss = true;
            string proposal = Speak("召唤石巨人");
            Check(proposal.Contains("确认") && Id() == null && cell.stack == 2, $"altar preview only: {proposal}");
            string stale = Token();
            Speak("取消提议", stale);
            Check(Speak("确认", stale).Contains("失效"), "rejected high-impact proposal is inert");
            Speak("召唤石巨人");
            string token = Token();
            actor.inventory[2] = new Item(ItemID.LihzahrdPowerCell) { favorited = true };
            Check(Speak("确认", token).Contains("变化") && cell.stack == 2, "earlier protected cell blocks native scan");
            actor.inventory[2].TurnToAir();
            Speak("召唤石巨人");
            Speak("确认", Token());
            Order("原地等候");
            Tick(5);
            Check(cell.stack == 2 && !NPC.AnyNPCs(NPCID.Golem), "replacement before interaction cancels altar");
            Order("停止");
            Order("停手");
            Check(Speak("召唤石巨人").Contains("禁攻"), "hold fire denies indirect summon");
            Order("允许攻击");
            var role = asm.GetType("TerrariaPlayerAgent.Common.CompanionRoleConfig")!;
            Field(demo, "<Role>k__BackingField", role.GetField("Logistics", all)!.GetValue(null)!);
            Check(Speak("召唤石巨人").Contains("后勤") && Speak("召唤光之女皇").Contains("后勤") &&
                Speak("召唤血肉墙").Contains("后勤") && Speak("去海边钓猪龙鱼公爵").Contains("后勤"),
                "logistics cannot use any indirect trigger");
            Field(demo, "<Role>k__BackingField", role.GetField("Default", all)!.GetValue(null)!);
            Speak("召唤石巨人");
            token = Token();
            Speak("确认", token);
            for (int t = 0; t < 10; t++)
            {
                Step();
                // This fixture has no tML global registry. Attach the normal identity
                // probe to the actual newly spawned NPC before the observation tick.
                if (Game.npc.FirstOrDefault(n => n.active && n.type == NPCID.Golem) is { } golem)
                {
                    Field(golem, "_globals", new[] { combat });
                    Call(combat, "OnSpawn", golem, null);
                    Tick(3);
                    break;
                }
            }
            Check(cell.stack == 1 && NPC.AnyNPCs(NPCID.Golem) && Id() == null &&
                TaskState().GetProperty("lastWorldWork").GetProperty("reasonCode").GetString() == "boss_spawned",
                $"native altar consumed once and spawned Golem: {Call(tasks, "DescribeActivity")}");
            Speak("确认", token);
            Tick(3);
            Check(cell.stack == 1, "duplicate confirmation cannot repeat a trigger");
        }
        finally { Game.hardMode = hard; NPC.downedPlantBoss = plant; }
    }
}
