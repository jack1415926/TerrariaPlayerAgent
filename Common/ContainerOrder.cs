using System;
using System.Collections.Generic;
using Terraria;

namespace TerrariaPlayerAgent.Common;

internal sealed class ContainerOrder(Player actor, int itemType, int requested, Item? preferredInstance = null)
    : WorldWorkOrder(actor, (ulong)Math.Clamp(requested * 25 + 180, 240, 2400))
{
    private const ulong CooldownTicks = 12;
    private ulong nextOpenTick;
    private int opened;
    private int consumed;
    private readonly List<NativeContainer.RewardEntry> received = [];
    private readonly List<NativeContainer.RewardEntry> overflow = [];
    private string? stopReason;

    internal override string Kind => "open_container";
    internal override string Activity => $"正在开启 {Lang.GetItemNameValue(itemType)}（{opened}/{requested}）";
    internal override string TimeoutReason => "开启容器超时";

    internal override void ResetRoute() => nextOpenTick = 0;

    internal override WorldWorkResult? AdvanceWork(DemoPlayerSystem demo, Func<bool> authorized)
    {
        if (!authorized()) return BuildResult("cancelled", "authorization_lost", "开启容器授权已失效");
        if (Expired) return BuildResult(opened > 0 ? "partial" : "failed", "deadline", TimeoutReason);
        if (Actor.itemAnimation > 0 || Actor.itemTime > 0 || Main.GameUpdateCount < nextOpenTick) return null;

        demo.Stop();
        int slot = NativeContainer.FindSlot(Actor, itemType, preferredInstance);
        if (slot < 0)
        {
            stopReason = opened == 0 ? $"普通背包里没有未收藏的 {Lang.GetItemNameValue(itemType)}" : "背包中剩余可开启数量不足";
            return BuildResult(opened > 0 ? "partial" : "failed", "container_missing", stopReason);
        }

        NativeContainer.OpenOnceResult once = NativeContainer.OpenOne(Actor, slot);
        if (!once.Succeeded)
        {
            stopReason = once.FailureReason ?? "无法开启该容器";
            return BuildResult(opened > 0 ? "partial" : "failed", "container_open_failed", stopReason);
        }

        opened++;
        consumed += once.Consumed;
        received.AddRange(once.Received);
        overflow.AddRange(once.Overflow);
        nextOpenTick = Main.GameUpdateCount + CooldownTicks;

        if (opened >= requested)
            return BuildResult("succeeded", "container_opened", null);
        return null;
    }

    internal override WorldWorkResult ConfirmOutcome(WorldWorkResult result)
    {
        if (opened > 0 && result.Status is "cancelled" or "failed")
            return BuildResult(result.Status, result.ReasonCode, result.Description);
        return result;
    }

    private WorldWorkResult BuildResult(string status, string code, string? failure)
    {
        string name = Lang.GetItemNameValue(itemType);
        var mergedReceived = NativeContainer.MergeRewards(received);
        var mergedOverflow = NativeContainer.MergeRewards(overflow);

        if (opened == 0)
            return new(status, code, $"未开启 {name}：{failure ?? "条件不满足"}", Committed: false);

        string summary = $"已开启 {name}×{opened}（消耗 {consumed}）";
        if (mergedReceived.Length > 0)
            summary += $"，入包获得：{NativeContainer.FormatRewards(mergedReceived)}";
        if (mergedOverflow.Length > 0)
            summary += $"；背包空间不足，溢出到地面：{NativeContainer.FormatRewards(mergedOverflow)}";
        if (mergedReceived.Length == 0 && mergedOverflow.Length == 0)
            summary += "，本次未产生额外物品";
        if (failure != null)
            summary += $"（{failure}）";

        return new(status, code, summary, Committed: true);
    }

    internal override object Evidence(WorldWorkResult result) => new
    {
        itemType,
        requested,
        opened,
        consumed,
        received = NativeContainer.MergeRewards(received),
        overflow = NativeContainer.MergeRewards(overflow),
        stopReason
    };
}
