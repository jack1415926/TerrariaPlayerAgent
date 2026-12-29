using System;
using System.Linq;
using Terraria;
using Terraria.ID;

namespace TerrariaPlayerAgent.Common;

public sealed partial class MultiplayerTasks
{
    private bool? QueueGrowth(int sender, string text, string command, Player actor, out string reply)
    {
        reply = "";
        bool combat = Demo.Role.AllowCombat && !HoldFire;
        if (command is "机械骷髅王怎么打" or "机骷怎么打" or "双子魔眼怎么打" or "南瓜月怎么打" or "霜月怎么打" or "下矿带什么")
        {
            reply = GrowthAdvisor.FieldAdvice(actor, command, combat);
            return true;
        }
        if (command is "世界进度" or "世界进度怎么样" or "我们打过哪些Boss")
        {
            reply = $"[TPA] {GrowthAdvisor.World()}。{GrowthAdvisor.Routes()}。";
            return true;
        }
        if (command is "你现在的装备怎么样" or "你的装备怎么样" or "成长评估" or "我们下一步应该做什么" or "下一步做什么")
        {
            reply = DescribeGrowth(actor, combat, command.Contains("下一步"));
            return true;
        }
        bool mining = command is "优先提升采矿能力" or "升级镐子" or "升级采矿工具";
        bool boss = command is "为挑战下一个Boss做准备" or "为挑战下一个 Boss 做准备" or "为挑战下一个首领做准备";
        bool forPlayer = command is "给我准备装备" or "帮我升级我的装备" or "帮我准备一套装备";
        bool pause = command is "暂停成长" or "继续成长";
        if (!mining && !boss && !pause && !forPlayer && command is not ("给自己升级一下装备" or "给自己升级装备" or "升级你的装备")) return null;
        if (!CanOrderChest(sender, actor) || MultiplayerLocalGoals.BlocksWrite(text, command))
        { reply = "[TPA] 请在控制者和队友存活时明确下令。"; return false; }
        if (forPlayer)
        {
            reply = AskLocalCraftSource(actor, text, "准备", "", forPlayer: true);
            return true;
        }
        if (pause)
        {
            if (ActivePlan is not { Growth: not null } plan)
            { reply = "[TPA] 没有正在执行的成长计划。"; return false; }
            if (command == "暂停成长" && !plan.GrowthPaused)
            {
                plan.GrowthPaused = true;
                worldWork?.Order.ResetRoute();
                if (!SafetyOwnsInputs)
                {
                    if (woodCollection is { Paused: false } collection)
                        collection.Pause(Demo, Terraria.ModLoader.ModContent.GetInstance<NativeMining>());
                    else Demo.Stop();
                }
            }
            else if (command == "继续成长") plan.GrowthPaused = false;
            reply = plan.GrowthPaused ? "[TPA] 已暂停成长，保留成果，原期限不延长。" : "[TPA] 将在安全时继续核对原目标。";
            return true;
        }
        if (activeGoal != null || SafetyOwnsInputs || pendingModel != null || equipmentCheck != null)
        { reply = $"[TPA] {Activity}。先完成当前工作，或停止后再下达成长目标。"; return false; }
        var choice = GrowthUpgrade.Choose(actor, combat, mining, boss, out string reason);
        if (choice == null)
        {
            reply = $"[TPA] {reason}。" + (boss ? GrowthAdvisor.Routes() + "。不会召唤首领。" : "");
            return false;
        }
        if (choice.Ore > 0)
        {
            var origin = actor.Bottom.ToTileCoordinates();
            reply = PrepareDirectOffer(sender, actor, text, default,
                $"为自己制作并手持{choice.Summary}，从这里探索24格，60秒内尝试返回，最多采{choice.Ore}格铁矿，不开路、不取箱", () =>
            {
                var fresh = GrowthUpgrade.Choose(actor, combat, true, false, out _, choice.Type);
                if (activeGoal != null || SafetyOwnsInputs || !CanOrderChest(sender, actor) || fresh == null ||
                    actor.Bottom.ToTileCoordinates() != origin ||
                    fresh.Ore > choice.Ore || fresh.Before != choice.Before)
                    return (false, "[TPA] 能力、材料或条件已变，请重新评估。");
                return (true, StartGrowth(text, actor, fresh));
            });
            return true;
        }
        reply = StartGrowth(text, actor, choice);
        return true;
    }

    private string StartGrowth(string text, Player actor, GrowthUpgrade choice, AssistPermit? permit = null)
    {
        bool following = companion.HasOrder && !companion.Assisting;
        string action = choice.Ore > 0
            ? StartExploration(text, actor, new("寻找铁矿", 24, 60,
                new(actor.Bottom.ToTileCoordinates(), TileID.Iron, ItemID.IronOre, "铁矿", choice.Ore),
                choice.Ore, Products: choice.Targets), growth: choice)
            : StartPreparation(text, actor, choice.Targets, [], null, null, !choice.Supply, false,
                permit != null, 0, null, permit, choice);
        return $"{action}{(following ? " 已结束原同行指令。" : "")} 本次为自己{(choice.Supply ? "补充" : "装备")}{choice.Summary}，只用自有材料。";
    }

    private string DescribeGrowth(Player actor, bool combat, bool next)
    {
        string hint = GrowthAdvisor.Advice(actor, combat);
        var choice = GrowthUpgrade.Choose(actor, combat, false, false, out string gap);
        string plan = choice == null ? gap : "可选升级：" + choice.Summary +
            (choice.Ore > 0 ? $"，需另行确认寻找{choice.Ore}块铁矿" : "");
        if (next)
            return $"[TPA] {GrowthAdvisor.World()}。{GrowthAdvisor.Routes()}。" +
                (hint.Length == 0 ? "" : $"我这边：{hint}。") + plan + "。";
        bool Adjacent(int type) => type < actor.adjTile.Length && actor.adjTile[type];
        string stations = RegisteredRecipes.RefreshStations(actor)
            ? string.Join("、", new[] { TileID.WorkBenches, TileID.Furnaces, TileID.Anvils }
                .Where(t => Adjacent(t)).Select(t => FacilityMemory.StationLabel(t)).DefaultIfEmpty("无基础站")) : "尚未确认";
        CheckShareScope();
        var stock = shared.Where(g => g.Active && g.Type > 0 && g.Remaining > 0 && g.Target.Accessible(actor))
            .Select(g => (g.Type, Count: Math.Min(g.Remaining, g.Target.Storage.item
                .Where(i => i.type == g.Type && WorldChest.Available(i)).Sum(i => i.stack))))
            .Where(g => g.Count > 0).Take(4).Select(g => $"{Lang.GetItemNameValue(g.Type)}×{g.Count}");
        return $"[TPA] {GrowthAdvisor.Capabilities(actor, combat)}。邻近{stations}，已授权且可取：" +
            $"{string.Join("、", stock.DefaultIfEmpty("无"))}（成长不自动取箱）。{plan}。";
    }
}
