using System;
using System.Linq;
using System.Text.RegularExpressions;
using Terraria;
using Terraria.ID;
using Microsoft.Xna.Framework;

namespace TerrariaPlayerAgent.Common;

public sealed partial class MultiplayerTasks
{
    private static readonly Regex SpecialCommand = new(
        @"^(?:请)?(?:帮我)?(?:现在)?(?<wait>等到晚上再|等到夜晚再)?(?<verb>准备召唤|检查|能不能召唤|可以召唤|使用|启动|召唤|触发|去海边钓|海钓|钓)(?<name>[^，,？?]+?)(?:的召唤条件|的使用条件|吗)?(?<fight>[，,]?(?:然后|并|再)(?:协助我)?(?:战斗|攻击))?$");

    private bool? QueueEventSupport(string text, string command, int sender, Player actor, out string reply)
    {
        reply = "";
        if (command is "事件协作状态" or "当前世界事件")
        {
            reply = $"[TPA] {WorldEvents.Describe()}。{(Demo.Role.AllowCombat && !HoldFire ? "可协防" : "只避险和补给")}。";
            return true;
        }
        var battle = Regex.Match(command, @"^(哥布林军队|哥布林入侵|海盗入侵|火星暴乱|旧日军团|血月|日食|南瓜月|霜月|天界柱|月亮事件|入侵)(?:来了|开始了)?[，,]?协助我战斗$");
        bool ammo = command is "入侵开始后帮我补充弹药" or "入侵开始后帮我补充木箭";
        if (!battle.Success && !ammo) return null;
        if (!CanOrderChest(sender, actor) || MultiplayerLocalGoals.BlocksWrite(text, command) || SafetyOwnsInputs)
        { reply = "[TPA] 需要控制者和队友存活且可接单，请明确下令。"; return false; }
        if (ammo)
        {
            reply = PrepareDirectOffer(sender, actor, text, default,
                "接管前台，等待当前或下一次入侵，含交付总限约200秒。用队友背包成品及现成木材、石块补足100支木箭，交给你一次，不买卖、不取箱、不触发入侵", () =>
                {
                    if (!CanOrderChest(sender, actor) || SafetyOwnsInputs) return (false, "[TPA] 当前无法接单。");
                    return (true, StartPreparation(text, actor, [new(ItemID.WoodenArrow, 100)], [], null,
                        Main.player[sender], false, false, true, 0, null, awaitInvasion: true));
                });
            return true;
        }
        string kind = battle.Groups[1].Value;
        if (!Demo.Role.AllowCombat || HoldFire)
        { reply = "[TPA] 后勤助手或禁攻状态不能参与战斗。"; return false; }
        if (!WorldEvents.Active(kind))
        { reply = $"[TPA] {kind}当前未发生，不会代为触发。"; return false; }
        StopGoal();
        companion.Start(MultiplayerLocalGoal.Follow, Demo, Probe.ControllerToken!);
        companion.EventSupport = kind;
        reply = $"[TPA] {WorldEvents.Describe()}。将跟随你协防，事件结束后停止跟随。";
        return true;
    }

    private bool? QueueSpecial(string text, string normalized, int sender, Player actor, out string message)
    {
        if (QueueEventSupport(text, normalized, sender, actor, out message) is bool support) return support;
        Match match = SpecialCommand.Match(normalized);
        if (!match.Success || NativeSummon.SpecialTarget(match.Groups["name"].Value.Trim()) is not { } desc) return null;
        string verb = match.Groups["verb"].Value;
        bool inspect = verb is "准备召唤" or "检查" or "能不能召唤" or "可以召唤" ||
            normalized.EndsWith("吗", StringComparison.Ordinal) || MultiplayerLocalGoals.BlocksWrite(text, normalized);
        bool wait = match.Groups["wait"].Success, fight = match.Groups["fight"].Success;
        bool dial = desc.Category == SummonCategory.WorldState;
        if (!CanOrderChest(sender, actor)) { message = "[TPA] 需要存活的控制者和队友。"; return false; }
        if (!inspect && (!dial && (!Demo.Role.AllowCombat || HoldFire) || dial && fight))
        { message = "[TPA] 后勤助手或禁攻状态不能触发首领，日晷和月晷也不绑定战斗。"; return false; }
        if (!inspect && (wait && desc.ItemType != ItemID.EmpressButterfly ||
            verb.Contains('钓') && desc.ItemType != ItemID.TruffleWorm ||
            dial && verb is not ("使用" or "启动") || !dial && verb is "使用" or "启动"))
        { message = "[TPA] 请明确说「召唤首领名」或「使用附魔日晷/附魔月晷」。"; return false; }
        var trigger = SpecialTrigger.Inspect(actor, desc, wait, fight, out string gap);
        string effect = desc.ItemType switch
        {
            ItemID.GuideVoodooDoll => "向地狱岩浆投入1只向导巫毒娃娃，会杀死向导并尝试触发血肉墙",
            ItemID.TruffleWorm => "海钓，最多用1只松露虫收线触发猪龙鱼公爵",
            ItemID.LihzahrdPowerCell => "在丛林蜥蜴祭坛使用1枚电池触发石巨人",
            ItemID.EmpressButterfly => (wait ? "等待自然入夜，" : "") + "在夜间神圣之地释放并挥砍1只七彩草蛉触发光之女皇",
            _ => $"使用已放置的{desc.DisplayName}，全世界快进至{(desc.ItemType == ItemID.Sundial ? "黎明" : "黄昏")}，影响所有玩家并进入冷却"
        };
        if (trigger == null)
        {
            message = $"[TPA] {effect}。条件不足：{gap}。未执行。";
            return inspect;
        }
        if (wait) effect += "，含等待总限约200秒";
        if (trigger.Type == ItemID.TruffleWorm)
        {
            var sea = trigger.Spots[0].SurfaceTile;
            effect += $"，在附近海面({sea.X},{sea.Y})一带";
        }
        if (trigger.Site is { } point) effect += $"，位置({point.X},{point.Y})";
        if (!dial) effect += fight ? "，生成后尝试接战" : "，不追加主动攻击";
        if (inspect)
        {
            message = $"[TPA] {effect}。当前条件初检通过，仅检查，未执行。" +
                (!dial && (!Demo.Role.AllowCombat || HoldFire) ? "当前禁攻，不能触发。" : "");
            return true;
        }
        if (activeGoal != null || companion.HasOrder) effect += "，会接管当前任务";
        Point origin = actor.Bottom.ToTileCoordinates();
        message = PrepareDirectOffer(sender, actor, text, default, effect, () =>
        {
            if (!CanOrderChest(sender, actor) || !dial && (!Demo.Role.AllowCombat || HoldFire) || SafetyOwnsInputs ||
                trigger.Site is { } site && (!WorldChest.DiscoveryArea(actor).Contains(site) || !SpecialTrigger.Visible(actor, site)) ||
                trigger.Site == null && actor.Bottom.ToTileCoordinates() != origin ||
                trigger.Invalid(actor, true) != null)
                return (false, "[TPA] 权限、物品、地点或世界条件已变化，请重新检查。");
            var plan = new PlanRun(new("special", trigger.Type, 1, 0), actor.Center) { Trigger = trigger };
            plan.Install(Guid.NewGuid().ToString("N"), "", fight
                ? [new("special_trigger", 1), new("engage_spawn", 1)] : [new("special_trigger", 1)]);
            var goal = CreateGoal(text, "") with { Plan = plan, Deadline = plan.DeadlineMs };
            StopGoal();
            activeGoal = goal;
            return (true, $"[TPA] 已接收{desc.TargetName}任务，执行一次，可随时停止。");
        });
        return true;
    }

    private void StartTriggerStep(Goal goal, PlanRun plan, SpecialTrigger trigger, Player actor)
    {
        string task = plan.BeginStep();
        bool Owns() => OwnsPlan(goal, plan) && plan.TaskId == task &&
            (trigger.Dial || Demo.Role.AllowCombat && !HoldFire);
        WorldWorkOrder order = trigger.Type == ItemID.TruffleWorm
            ? new FishingOrder(task, actor, Probe.ControllerSlot,
                new(FishingGoalMode.AnyCatch, 1, null, FishingAreaAnchor.NearbyActor, null, false, FishingPostAction.None, null, null),
                0, null, actor.Bottom.ToTileCoordinates(), null, null, trigger.Spots) { Duke = trigger }
            : new SummonOrder(task, actor, trigger);
        order.BindChild(task, goal.id, plan.DeadlineTick);
        AttachWorldWork(goal, order, (finished, result, evidence) =>
        {
            bool combat = result is { Status: "succeeded", ReasonCode: "boss_spawned" } && trigger.Fight && Owns();
            CompletePlanStep(goal, plan, task, result with { Evidence = evidence });
            if (plan.IsClosing || !ReferenceEquals(activeGoal, goal)) return;
            CombatTarget? target = order is SummonOrder summon ? summon.ConfirmedBoss : ((FishingOrder)order).ConfirmedBoss;
            if (combat && target != null)
            {
                plan.Encounter = (target, Main.GameUpdateCount + 300);
                Probe.NotifyController($"[TPA] {result.Description}，等待该实例可攻击。");
                return;
            }
            EndActivePlan(result.Status, result.ReasonCode, result.Description);
        }, Owns);
    }

    private void HandoffBoss(PlanRun plan, Player actor, CombatTarget target, ulong until)
    {
        NPC npc = target.Npc;
        if (!Demo.Role.AllowCombat || HoldFire || pendingModel != null || !npc.active ||
            !ReferenceEquals(Main.npc[target.Slot], npc) || !MatchesTarget(target, npc) || Main.GameUpdateCount >= until)
        {
            EndActivePlan("partial", "handoff_unavailable", "已召唤，原目标或接战条件失效，不更换目标。");
            return;
        }
        // Boss introductions can be invulnerable. Never infer vulnerability from elapsed time.
        if (!LocalCombat.IsHostile(npc) || !actor.WithinRange(npc.Center, LocalCombat.ObservationRange)) return;
        if (SurvivalEquipment.WeaponSlot(actor, npc) < 0 && !NativeCombat.HasSummon(actor))
        {
            EndActivePlan("partial", "no_weapon", "已召唤，没有可用武器接战。");
            return;
        }
        string step = plan.BeginStep();
        plan.Record(step, new("succeeded", "target_ready", "原首领已可攻击"));
        EndActivePlan("succeeded", "boss_spawned", "已确认首领生成，转交战斗。");
        QueueLocalGoal(Probe.ControllerSlot, "攻击附近的怪", "攻击附近的怪", actor, out string response, out _, target);
        Probe.NotifyController(response);
    }
}
