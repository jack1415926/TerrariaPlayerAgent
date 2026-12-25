using System;
using System.Linq;
using Terraria;
using Terraria.ID;

namespace TerrariaPlayerAgent.Common;

public sealed partial class MultiplayerTasks
{
    internal SummonOrder? ActiveSummonOrder(Player player) =>
        worldWork is { Order: SummonOrder order } work && ReferenceEquals(order.Actor, player) &&
        work.Authorized() ? order : null;

    internal bool UsingSummonItem(Player player) =>
        worldWork is { Order: SummonOrder order } work && !workPause.Active && survivalUse == null &&
        order.Using(Demo, player, player.HeldItem) && work.Authorized();

    internal void PrepareSummon(Player player)
    {
        if (worldWork is { Order: SummonOrder order } work && !workPause.Active && survivalUse == null &&
            ReferenceEquals(order.Actor, player) && work.Authorized())
            order.Prepare(Demo, player);
    }

    private object[] DescribeSummonFacts(Player actor) =>
        NativeSummon.FindInInventory(actor).Select(entry =>
        {
            var check = NativeSummon.EvaluateConditions(actor, entry.Item, entry.Descriptor);
            bool roleBlocked = entry.Descriptor.RequiresCombatRole && (!Demo.Role.AllowCombat || HoldFire);
            return new
            {
                item = entry.Item.type,
                name = entry.Descriptor.DisplayName,
                target = entry.Descriptor.TargetName,
                category = entry.Descriptor.Category.ToString().ToLowerInvariant(),
                count = entry.Item.stack,
                consumable = entry.Item.consumable,
                canUseNow = !roleBlocked && check.CanUseNow,
                waitable = !roleBlocked && check.Waitable,
                blockingReason = roleBlocked
                    ? (!Demo.Role.AllowCombat ? "后勤助手模式禁止触发战斗 Boss 或事件" : "当前处于禁攻状态")
                    : check.BlockingReason
            };
        }).ToArray();

    private bool? QueueSummon(string original, string normalized, int sender, Player actor,
        out string message, out bool unresolved)
    {
        unresolved = false;
        message = "";
        SummonRequest? req = SummonPolicy.TryParse(original, normalized, out string? parseError);
        if (req == null)
        {
            if (parseError != null)
            {
                message = $"[TPA] {parseError}";
                return false;
            }
            return null;
        }

        if (req.IsQuery)
        {
            message = NativeSummon.DescribeInventoryAndStatus(actor, Demo.Role.AllowCombat, HoldFire, req.TargetText);
            return true;
        }

        if (!CanOrderChest(sender, actor))
        {
            message = "[TPA] 请在你和队友都存活时下达 Boss 或事件召唤指令。";
            return false;
        }

        return StartValidatedSummonOrder(original, sender, actor, req, out message, out unresolved);
    }

    private bool StartValidatedSummonOrder(
        string originalText,
        int sender,
        Player actor,
        SummonRequest request,
        out string message,
        out bool unresolved)
    {
        unresolved = false;
        message = "";

        if (!Probe.CanControl(sender))
        {
            message = "[TPA] 只有当前控制者可以授权 AI 使用 Boss 或事件召唤物。";
            return false;
        }

        if (actor.itemTime > 0 || actor.itemAnimation > 0 || Demo.AttackInputActive)
        {
            message = "[TPA] 请在当前物品动作结束后再下达召唤指令。";
            return false;
        }

        NativeSummon.InventorySummon[] matches = NativeSummon.MatchTarget(actor, request.TargetText);
        if (matches.Length == 0)
        {
            if (NativeSummon.MatchKnownTarget(request.TargetText) is { } known)
            {
                if (known.Category == SummonCategory.UnsupportedSpecial)
                {
                    message = $"[TPA] {known.UnsupportedReason}。";
                    return false;
                }
                message = $"[TPA] AI 普通背包里没有未收藏的「{known.DisplayName}」（用于触发 {known.TargetName}）。";
                return false;
            }
            if (string.IsNullOrWhiteSpace(request.TargetText))
            {
                message = "[TPA] AI 普通背包里没有可用的未收藏 Boss 或事件召唤物。";
                return false;
            }
            unresolved = true;
            message = $"[TPA] AI 普通背包里未找到匹配「{request.TargetText}」的召唤物。";
            return false;
        }

        // Deduplicate by item type when multiple stacks of the exact same summon exist in backpack.
        var distinctByType = matches.GroupBy(m => m.Item.type).Select(g => g.First()).ToArray();
        if (distinctByType.Length > 1)
        {
            string choices = string.Join("、", distinctByType.Take(6).Select(m => $"{m.Descriptor.DisplayName}（{m.Descriptor.TargetName}）"));
            message = $"[TPA] 背包里有多个匹配的召唤物：{choices}，请明确指明要使用哪一个。";
            return false;
        }

        NativeSummon.InventorySummon chosen = distinctByType[0];
        SummonDescriptor desc = chosen.Descriptor;

        if (desc.Category == SummonCategory.UnsupportedSpecial)
        {
            message = $"[TPA] {desc.UnsupportedReason}。";
            return false;
        }

        // Role & HoldFire permission enforcement (15.2P): Logistics mode never auto-switches and never triggers combat Boss/Event.
        if (desc.RequiresCombatRole)
        {
            if (!Demo.Role.AllowCombat)
            {
                message = $"[TPA] 当前角色定位为「后勤助手」，不允许主动触发 {desc.TargetName}，也不会自动切换角色模式。如需战斗，请由控制者在角色设置中切换为「战斗队友」。";
                return false;
            }
            if (HoldFire)
            {
                message = $"[TPA] 当前处于{FireRestriction}状态，不允许触发 {desc.TargetName}。";
                return false;
            }
        }

        var check = NativeSummon.EvaluateConditions(actor, chosen.Item, desc);
        if (!check.CanUseNow)
        {
            if (!request.WaitForCondition)
            {
                string hint = check.Waitable && !string.IsNullOrWhiteSpace(check.WaitDescription)
                    ? $"（可下令「{check.WaitDescription}再召唤{desc.TargetName}」）"
                    : "";
                message = $"[TPA] 当前无法使用 {desc.DisplayName}：{check.BlockingReason}。{hint}";
                return false;
            }
            if (!check.Waitable)
            {
                message = $"[TPA] 无法通过等待满足条件：{check.BlockingReason}。";
                return false;
            }
        }

        // If user explicitly asked to wait for night/day, honor that wait condition even if checking now.
        bool willWait = request.WaitForCondition && (
            !check.CanUseNow ||
            request.WaitTarget == SummonWaitTarget.Night && Main.IsItDay() ||
            request.WaitTarget == SummonWaitTarget.Day && !Main.IsItDay());

        var goal = CreateGoal(originalText, "");
        var order = new SummonOrder(goal.id, actor, chosen.Slot, chosen.Item, desc, willWait, request.WaitTarget);
        StartWorldWork(goal, order, (finished, result, _) =>
        {
            if (!Probe.ControllerValid || finished.controllerToken != Probe.ControllerToken) return;
            Remember(result.Description);
            Probe.NotifyController($"[TPA] {result.Description}。");
        });

        Mod.Logger.Info($"[TPA-Summon] goal={goal.id}, item={chosen.Item.type}({desc.DisplayName}), target={desc.TargetName}, " +
            $"wait={willWait}, waitTarget={request.WaitTarget}, consumable={chosen.Item.consumable}");

        message = willWait
            ? $"[TPA {goal.id[..6]}] 已接受等待召唤任务：{check.WaitDescription ?? $"等待{SummonPolicy.DescribeWaitTarget(request.WaitTarget)}"}后使用 {desc.DisplayName} 触发 {desc.TargetName}（可随时停止或换令）。"
            : $"[TPA {goal.id[..6]}] 正在通过原生流程使用 {desc.DisplayName} 触发 {desc.TargetName}。";
        return true;
    }
}
