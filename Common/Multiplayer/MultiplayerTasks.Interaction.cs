using System;
using Terraria;
using Terraria.ID;

namespace TerrariaPlayerAgent.Common;

public sealed partial class MultiplayerTasks
{
    // Decide before starting work. Starting a WorldWorkOrder always takes over the foreground.
    private bool InspectionWouldInterrupt => activeGoal != null || companion.Active || Demo.MovementInputActive || pendingModel != null;
    private const string InspectionBusy =
        "[TPA] 这次查询需要另起任务，已保留当前安排。要改去查看，请先停止当前任务或处理待答问题。";

    private bool TryInspectChest(Player actor, WorldChest chest, int type, out string message)
    {
        message = InspectionBusy;
        if (!chest.InReach(actor) || WorldChest.Read(chest.Tile) != chest) return false;
        if (chest.Locked || chest.Busy)
        {
            message = "[TPA] 宝箱已锁定或正在使用。";
            return false;
        }
        message = "[TPA] " + chest.Contents(type);
        return true;
    }

    private static bool IsMagicInquiry(string command) =>
        command is "附近的魔法存储" or "魔法存储 列表" or "魔法存储 状态" ||
        command.StartsWith("查询魔法存储", StringComparison.Ordinal) ||
        command.StartsWith("魔法存储 查询 ", StringComparison.Ordinal);

    private static bool IsInspection(string command) =>
        command is "探索记忆" or "制作进度" or "施工位置" or "build where" or "查看施工进度" or "施工进度" or
            "仓库进度" or "共享授权" or "share list" or "已知设施" or "设施记忆" or
            "查看背包" or "背包" or "你背包里有什么" or "查看整备" or "查看装备" or "查看弹药" or
            "gear status" or "附近掉落物" or "chest list" or "附近有哪些宝箱" or "附近有什么宝箱" or
            "附近有宝箱吗" or "附近宝箱" or "看看附近的宝箱" or "找找附近的宝箱" or "附近有哪些箱子" or "附近有什么箱子" ||
        command.StartsWith("记忆库存 ", StringComparison.Ordinal) ||
        command.StartsWith("仓库查询 ", StringComparison.Ordinal) ||
        command.StartsWith("chest view ", StringComparison.Ordinal) ||
        command.StartsWith("share refresh ", StringComparison.Ordinal) ||
        IsMagicInquiry(command) || ChestCount.IsMatch(command) || ChestView.IsMatch(command) ||
        IsReadOnlyNpcQuery(command) || FishingPolicy.IsFishingQuery(command) || FishingPolicy.IsAnglerQuestQuery(command) ||
        SummonPolicy.IsSummonQuery(command) || WiringPolicy.IsWiringQuery(command) || WiringPolicy.IsLiquidQuery(command) ||
        CompanionWorldQuery.Classify(command) != WorldSituationQueryKind.None ||
        MultiplayerInventory.IsCountQuery(command) ||
        CraftingRequest.TryParsePlayer(command, out var recipe, out bool delegated, out _) &&
            !delegated && recipe?.Action == CraftingRequest.Query;

    private static bool IsSingleCombatInstruction(string command)
    {
        string[] parts = command.Split(['，', ',', '；', ';'], StringSplitOptions.TrimEntries);
        return parts.Length == 1 || parts is ["站远一点", var attack] &&
            CompanionRoleQuery.IsDirectCombatOrder(attack, attack);
    }

    private static bool IsHarvestContinuation(string command) =>
        command is "继续挖" or "继续挖掘" or "继续采集" or "接着挖" or "继续往下挖" or "再挖一次";

    // An interpretation alone never authorizes a model write. Even NPC reads
    // must still pass the foreground check if the actor would need to approach.
    private static bool MayAnswerModelInquiry(IntentRun intent, string skill) =>
        intent.Automatic && skill is "query_inventory" or "query_npc_shop";

    private static bool ChangedChest(Player actor, WorldChest box, string name) =>
        box.Name != name || !box.IsNearby(actor) || box.Locked || box.Busy;

    private static string Label(WorldChest b) => $"「{b.Name}」({b.Tile.X}, {b.Tile.Y})";

    private static bool NeedsTeleportConfirmation(int type) =>
        type is ItemID.DemonConch or ItemID.TeleportationPotion or ItemID.ShellphoneHell;

    private static bool NeedsBatchConfirmation(bool prepared, bool usesStorage, bool redirectsOutput) =>
        !prepared || usesStorage || redirectsOutput;
}
