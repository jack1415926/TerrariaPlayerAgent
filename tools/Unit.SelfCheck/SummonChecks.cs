using System;
using TerrariaPlayerAgent.Common;

namespace TerrariaPlayerAgent.UnitSelfCheck;

internal static class SummonChecks
{
    internal static void Run(CheckRunner c)
    {
        // 1. Queries (read-only)
        foreach (string q in new[]
        {
            "现在能不能召唤这个Boss？",
            "现在能召唤克苏鲁之眼吗？",
            "可以触发血月吗",
            "检查召唤条件",
            "召唤状态",
            "背包里有哪些召唤物",
            "summon check 克苏鲁之眼",
            "summon status"
        })
        {
            string norm = MultiplayerLocalGoals.Normalize(q);
            c.Check($"query recognized: {q}", SummonPolicy.IsSummonQuery(norm));
            var req = SummonPolicy.TryParse(q, norm, out string? err);
            c.Check($"query parsed as read-only: {q}", req != null && req.IsQuery && err == null);
        }

        // 2. Direct Boss & Event trigger instructions
        {
            string text = "帮我召唤克苏鲁之眼";
            var req = SummonPolicy.TryParse(text, MultiplayerLocalGoals.Normalize(text), out _);
            c.Check($"direct boss summon parsed: {req}",
                req is { IsQuery: false, WaitForCondition: false, TargetText: "克苏鲁之眼" });
        }
        {
            string text = "用背包里的召唤物召唤机械骷髅王";
            var req = SummonPolicy.TryParse(text, MultiplayerLocalGoals.Normalize(text), out _);
            c.Check($"direct boss summon from inventory parsed: {req}",
                req is { IsQuery: false, WaitForCondition: false, TargetText: "机械骷髅王", FromInventory: true });
        }
        {
            string text = "触发血月";
            var req = SummonPolicy.TryParse(text, MultiplayerLocalGoals.Normalize(text), out _);
            c.Check($"direct event trigger parsed: {req}",
                req is { IsQuery: false, WaitForCondition: false, TargetText: "血月" });
        }
        {
            string text = "召唤哥布林入侵";
            var req = SummonPolicy.TryParse(text, MultiplayerLocalGoals.Normalize(text), out _);
            c.Check($"direct goblin invasion parsed: {req}",
                req is { IsQuery: false, WaitForCondition: false, TargetText: "哥布林入侵" });
        }
        {
            string text = "使用日耀碑牌";
            var req = SummonPolicy.TryParse(text, MultiplayerLocalGoals.Normalize(text), out _);
            c.Check($"direct solar tablet item use parsed: {req}",
                req is { IsQuery: false, WaitForCondition: false, TargetText: "日耀碑牌" });
        }

        // 3. Wait-then-trigger instructions
        {
            string text = "等到晚上再使用这个召唤物";
            var req = SummonPolicy.TryParse(text, MultiplayerLocalGoals.Normalize(text), out _);
            c.Check($"wait-for-night generic summon parsed: {req}",
                req is { IsQuery: false, WaitForCondition: true, WaitTarget: SummonWaitTarget.Night, TargetText: null });
        }
        {
            string text = "等到晚上再召唤克苏鲁之眼";
            var req = SummonPolicy.TryParse(text, MultiplayerLocalGoals.Normalize(text), out _);
            c.Check($"wait-for-night named boss parsed: {req}",
                req is { IsQuery: false, WaitForCondition: true, WaitTarget: SummonWaitTarget.Night, TargetText: "克苏鲁之眼" });
        }
        {
            string text = "等到白天再使用日耀碑牌";
            var req = SummonPolicy.TryParse(text, MultiplayerLocalGoals.Normalize(text), out _);
            c.Check($"wait-for-day event item parsed: {req}",
                req is { IsQuery: false, WaitForCondition: true, WaitTarget: SummonWaitTarget.Day, TargetText: "日耀碑牌" });
        }
        {
            string text = "summon wait 机械骷髅王";
            var req = SummonPolicy.TryParse(text, MultiplayerLocalGoals.Normalize(text), out _);
            c.Check($"structured wait summon parsed: {req}",
                req is { IsQuery: false, WaitForCondition: true, WaitTarget: SummonWaitTarget.Ready, TargetText: "机械骷髅王" });
        }

        // 4. Exclusions: must NOT capture mount/pet/minion/container/chest/question writes
        foreach (string nonSummon in new[]
        {
            "召唤坐骑",
            "召唤宠物",
            "召唤照明宠物",
            "召唤仆从攻击蓝史莱姆",
            "开启木匣",
            "开启克苏鲁之眼的宝藏袋",
            "开启宝箱",
            "打开门",
            "帮我召唤克苏鲁之眼？"
        })
        {
            string norm = MultiplayerLocalGoals.Normalize(nonSummon);
            var req = SummonPolicy.TryParse(nonSummon, norm, out _);
            c.Check($"non-boss/question excluded: {nonSummon}", req == null);
        }
    }
}
