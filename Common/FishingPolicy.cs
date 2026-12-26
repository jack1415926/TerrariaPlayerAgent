using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace TerrariaPlayerAgent.Common;

internal enum FishingGoalMode
{
    AnyCatch,
    FishCount,
    SpecificItem,
    Continuous
}

internal enum FishingAreaAnchor
{
    NearbyActor,
    NearController,
    SelectionMark,
    SelectionArea,
    TileCoordinates
}

internal enum FishingPostAction
{
    None,
    ReturnToController,
    DepositToChest,
    HandToController
}

internal sealed record FishingRequest(
    FishingGoalMode Mode,
    int TargetCount,
    string? TargetItemName,
    FishingAreaAnchor Anchor,
    (int X, int Y)? TileTarget,
    bool StopWhenInventoryFull,
    FishingPostAction PostAction,
    string? DepositChestName,
    string? PreferredRodName,
    bool IsQuery = false,
    bool IsAnglerQuest = false)
{
    internal const int MaxTargetCount = 200;

    internal bool HasTargetCount => Mode != FishingGoalMode.Continuous && TargetCount > 0;
}

internal sealed record FishingCatchSummary(
    int Type,
    string Name,
    int Received,
    int Overflow,
    bool IsFish,
    bool IsCrate,
    bool IsJunk);

internal sealed record FishingBaitSummary(
    int Type,
    string Name,
    int Consumed);

internal sealed class FishingProgress
{
    private readonly Dictionary<int, (string Name, int Received, int Overflow, bool IsFish, bool IsCrate, bool IsJunk)> catches = new();
    private readonly Dictionary<int, (string Name, int Consumed)> baits = new();
    private readonly List<string> enemies = new();

    internal int CastCount { get; private set; }
    internal int SuccessfulCatches { get; private set; }
    internal int LineSnaps { get; private set; }
    internal int EmptyReels { get; private set; }
    internal int BobberLosses { get; private set; }
    internal int TotalReceivedItems { get; private set; }
    internal int TotalOverflowItems { get; private set; }
    internal int FishReceivedItems { get; private set; }
    internal int ValidCatchItems { get; private set; }
    internal int EnemySpawnCount => enemies.Count;
    internal IReadOnlyList<string> FishedEnemies => enemies;

    internal void RecordCast() => CastCount++;
    internal void RecordLineSnap() => LineSnaps++;
    internal void RecordEmptyReel() => EmptyReels++;
    internal void RecordBobberLoss() => BobberLosses++;

    internal void RecordEnemySpawn(string name)
    {
        if (!string.IsNullOrWhiteSpace(name)) enemies.Add(name);
    }

    internal void RecordBaitConsumed(int type, string name, int count)
    {
        if (type <= 0 || count <= 0) return;
        string label = string.IsNullOrWhiteSpace(name) ? $"#{type}" : name;
        if (baits.TryGetValue(type, out var existing))
            baits[type] = (existing.Name, existing.Consumed + count);
        else
            baits[type] = (label, count);
    }

    internal void RecordCatch(int type, string name, int received, int overflow, bool isFish, bool isCrate, bool isJunk, bool countCatchEvent = true)
    {
        if (type <= 0 || (received <= 0 && overflow <= 0)) return;
        if (countCatchEvent) SuccessfulCatches++;
        string label = string.IsNullOrWhiteSpace(name) ? $"#{type}" : name;
        if (catches.TryGetValue(type, out var existing))
            catches[type] = (existing.Name, existing.Received + received, existing.Overflow + overflow,
                existing.IsFish || isFish, existing.IsCrate || isCrate, existing.IsJunk && isJunk);
        else
            catches[type] = (label, received, overflow, isFish, isCrate, isJunk);

        TotalReceivedItems += received;
        TotalOverflowItems += overflow;
        if (!isJunk)
        {
            ValidCatchItems += received + overflow;
            if (isFish) FishReceivedItems += received + overflow;
        }
    }

    internal int CountForItem(int itemType) =>
        catches.TryGetValue(itemType, out var entry) ? entry.Received + entry.Overflow : 0;

    internal int ReceivedCountForItem(int itemType) =>
        catches.TryGetValue(itemType, out var entry) ? entry.Received : 0;

    internal int TargetProgress(FishingGoalMode mode, int targetItemType) => mode switch
    {
        FishingGoalMode.FishCount => FishReceivedItems,
        FishingGoalMode.AnyCatch => ValidCatchItems,
        FishingGoalMode.SpecificItem => targetItemType > 0 ? CountForItem(targetItemType) : 0,
        _ => ValidCatchItems
    };

    internal FishingCatchSummary[] CaughtItems() =>
        catches.OrderByDescending(kv => kv.Value.Received + kv.Value.Overflow).ThenBy(kv => kv.Key)
            .Select(kv => new FishingCatchSummary(kv.Key, kv.Value.Name, kv.Value.Received, kv.Value.Overflow,
                kv.Value.IsFish, kv.Value.IsCrate, kv.Value.IsJunk)).ToArray();

    internal FishingBaitSummary[] ConsumedBaits() =>
        baits.OrderByDescending(kv => kv.Value.Consumed).ThenBy(kv => kv.Key)
            .Select(kv => new FishingBaitSummary(kv.Key, kv.Value.Name, kv.Value.Consumed)).ToArray();

    internal int TotalBaitConsumed => baits.Values.Sum(v => v.Consumed);

    internal string FormatCatchList()
    {
        var items = CaughtItems();
        if (items.Length == 0) return "无";
        return string.Join("、", items.Select(c =>
            c.Overflow > 0
                ? $"{c.Name}×{c.Received}（地面溢出 {c.Overflow}）"
                : $"{c.Name}×{c.Received}"));
    }

    internal string FormatBaitList()
    {
        var list = ConsumedBaits();
        if (list.Length == 0) return "未消耗鱼饵";
        return string.Join("、", list.Select(b => $"{b.Name}×{b.Consumed}"));
    }
}

internal static class FishingPolicy
{
    private static readonly Regex QueryPattern = new(
        @"^(?:查看|检查|查询)?(?:你的?)?(?:钓鱼(?:状态|装备|能力|条件|力量|信息)|能不能钓鱼|能钓鱼吗|可以钓鱼吗|有没有鱼竿|有没有鱼饵|钓鱼准备)(?:[？?])?$",
        RegexOptions.CultureInvariant);

    private static readonly Regex CommandPattern = new(
        @"^fish(?:\s+(?<args>.+))?$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private static readonly Regex CountedFishPattern = new(
        $@"(?:钓取|钓上来|钓到|钓)(?:一下)?\s*(?<count>{WoodCollectionPolicy.QuantityPattern})\s*(?<unit>条|只|个|件|次|份|尾|匣|箱)?\s*(?<target>[^，,；;。！？!?]*)",
        RegexOptions.CultureInvariant);

    private static readonly Regex DepositChestPattern = new(
        @"(?:钓完|完成后|结束(?:后)?|满(?:了)?(?:后)?)?(?:放进|放入|存进|存入|放到|存到)\s*(?<chest>[^，,；;。！？!?]+)",
        RegexOptions.CultureInvariant);

    private static readonly Regex TileCoordPattern = new(
        @"(?:坐标|位置)\s*(?<x>\d{1,5})[\s,，]+(?<y>\d{1,5})",
        RegexOptions.CultureInvariant);

    private static readonly Regex RodPreferencePattern = new(
        @"(?:用|使用)(?<rod>[^，,；;。！？!?]*?(?:鱼竿|钓竿|钓杆))",
        RegexOptions.CultureInvariant);

    private static readonly Regex AnglerQuestQueryPattern = new(
        @"^(?:(?:请|帮我)\s*)?(?:查看|检查|查询|查一下|看看|问问)?(?:今天(?:的)?|今日)?(?:渔夫(?:今天|今日)?(?:的)?(?:任务(?:鱼)?|要什么(?:鱼)?|需要什么(?:鱼)?|任务是什么|任务完成了?(?:吗|么)?)|任务鱼(?:是什么|钓了吗|完成了?(?:吗|么)?)?)(?:[？?])?$",
        RegexOptions.CultureInvariant);

    private static readonly Regex AnglerQuestFishOrderPattern = new(
        @"(?:钓|钓取|钓一条|钓1条|钓个|钓上|钓到).*(?:渔夫任务鱼|今日任务鱼|今天的任务鱼|任务鱼|渔夫(?:今天|今日)?(?:要的)?(?:任务)?鱼)",
        RegexOptions.CultureInvariant);

    internal static bool IsAnglerQuestQuery(string normalized)
    {
        string t = normalized.Trim();
        if (t.Length == 0) return false;
        if (t.Equals("fish quest status", StringComparison.OrdinalIgnoreCase) ||
            t.Equals("angler quest", StringComparison.OrdinalIgnoreCase))
            return true;
        return AnglerQuestQueryPattern.IsMatch(t);
    }

    internal static bool IsFishingQuery(string normalized) =>
        QueryPattern.IsMatch(normalized.Trim()) || IsAnglerQuestQuery(normalized);

    // Returns null if unrelated to fishing; returns FishingRequest if recognized (including query).
    internal static FishingRequest? TryParse(string original, string normalized, out string? error)
    {
        error = null;
        string trimmed = normalized.Trim();
        if (trimmed.Length == 0) return null;

        if (IsAnglerQuestQuery(trimmed))
            return new FishingRequest(FishingGoalMode.SpecificItem, 1, null, FishingAreaAnchor.NearbyActor, null,
                false, FishingPostAction.None, null, null, IsQuery: true, IsAnglerQuest: true);

        if (QueryPattern.IsMatch(trimmed))
            return new FishingRequest(FishingGoalMode.Continuous, 0, null, FishingAreaAnchor.NearbyActor, null,
                false, FishingPostAction.None, null, null, IsQuery: true);

        if (CommandPattern.Match(trimmed) is { Success: true } cmd)
            return ParseStructuredCommand(cmd.Groups["args"].Value.Trim(), out error);

        // Quick filter for Chinese natural language fishing requests.
        bool isQuestFishOrder = AnglerQuestFishOrderPattern.IsMatch(trimmed);
        bool hasFishingVerb = isQuestFishOrder || trimmed.Contains("钓鱼") || trimmed.Contains("钓取") ||
            trimmed.Contains("钓上") || trimmed.Contains("钓到") ||
            Regex.IsMatch(trimmed, $@"钓\s*(?:{WoodCollectionPolicy.QuantityPattern})");
        if (!hasFishingVerb) return null;

        // Avoid capturing container-opening or trading orders that merely mention "钓鱼匣" / "钓鱼药水".
        if (trimmed.Contains("打开") || trimmed.Contains("开启") || trimmed.Contains("买") ||
            trimmed.Contains("卖") || trimmed.Contains("制作") || trimmed.Contains("合成") ||
            trimmed.Contains("给我") && !trimmed.Contains("钓") && !trimmed.Contains("钓鱼"))
            return null;
        if (trimmed.StartsWith("把", StringComparison.Ordinal) &&
            (trimmed.Contains("打开") || trimmed.Contains("卖给") || trimmed.Contains("放进")) &&
            !trimmed.Contains("钓鱼"))
            return null;

        if (original.Contains('?') || original.Contains('？')) return null;

        // Parse optional rod preference
        string? preferredRod = null;
        if (RodPreferencePattern.Match(trimmed) is { Success: true } rodMatch)
            preferredRod = rodMatch.Groups["rod"].Value.Trim();

        // Parse optional spatial anchor
        FishingAreaAnchor anchor = FishingAreaAnchor.NearbyActor;
        (int X, int Y)? tileTarget = null;
        if (TileCoordPattern.Match(trimmed) is { Success: true } coord &&
            int.TryParse(coord.Groups["x"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int tx) &&
            int.TryParse(coord.Groups["y"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int ty))
        {
            anchor = FishingAreaAnchor.TileCoordinates;
            tileTarget = (tx, ty);
        }
        else if (trimmed.Contains("标记处") || trimmed.Contains("标记点"))
        {
            anchor = FishingAreaAnchor.SelectionMark;
        }
        else if (trimmed.Contains("选区") || trimmed.Contains("框起来"))
        {
            anchor = FishingAreaAnchor.SelectionArea;
        }
        else if (trimmed.Contains("在这里") || trimmed.Contains("在这边") || trimmed.Contains("在这儿") ||
                 trimmed.Contains("这个湖") || trimmed.Contains("这片水") || trimmed.Contains("这个池") ||
                 trimmed.Contains("这里"))
        {
            anchor = FishingAreaAnchor.NearController;
        }

        // Parse post-action / delivery
        FishingPostAction postAction = FishingPostAction.None;
        string? depositChest = null;
        bool stopWhenFull = trimmed.Contains("背包满") || trimmed.Contains("包满") || trimmed.Contains("满包");
        if (DepositChestPattern.Match(trimmed) is { Success: true } chestMatch)
        {
            string rawChest = chestMatch.Groups["chest"].Value.Trim()
                .TrimEnd('里', '中', '内', '吧', '去', '。', '！', '!');
            if (rawChest.Length > 0)
            {
                postAction = FishingPostAction.DepositToChest;
                depositChest = rawChest;
            }
        }
        else if (trimmed.Contains("就回来") || trimmed.Contains("后回来") || trimmed.Contains("回来找我") ||
                 trimmed.Contains("然后回来") || (stopWhenFull && trimmed.Contains("回来")))
        {
            postAction = FishingPostAction.ReturnToController;
        }
        else if (trimmed.Contains("钓完给我") || trimmed.Contains("交给我") || trimmed.EndsWith("给我", StringComparison.Ordinal))
        {
            postAction = FishingPostAction.HandToController;
        }

        // Check explicit continuous phrasing ("先钓鱼，等我叫你再停止" / "持续钓鱼" / "一直钓" / "背包满了就回来")
        bool explicitContinuous = trimmed.Contains("等我叫你") || trimmed.Contains("叫你再停") ||
            trimmed.Contains("持续钓鱼") || trimmed.Contains("一直钓") || trimmed.Contains("先钓鱼");

        // Parse target mode & count
        FishingGoalMode mode = FishingGoalMode.Continuous;
        int count = 0;
        string? targetItem = null;

        // Strip trailing delivery clauses before matching the fishing target count
        string coreClause = trimmed;
        int cut = coreClause.IndexOfAny(['，', ',', '；', ';']);
        if (cut >= 0)
        {
            string first = coreClause[..cut];
            string rest = coreClause[(cut + 1)..];
            // Prefer whichever clause contains the counted fishing verb
            coreClause = CountedFishPattern.IsMatch(first) ? first :
                CountedFishPattern.IsMatch(rest) ? rest : first;
        }
        coreClause = DepositChestPattern.Replace(coreClause, "").Trim();

        if (isQuestFishOrder)
        {
            return new FishingRequest(FishingGoalMode.SpecificItem, 1, "今日任务鱼", anchor, tileTarget,
                stopWhenFull, postAction, depositChest, preferredRod, IsQuery: false, IsAnglerQuest: true);
        }

        if (!explicitContinuous && CountedFishPattern.Match(coreClause) is { Success: true } counted)
        {
            int parsed = WoodCollectionPolicy.ParseQuantity(counted.Groups["count"].Value);
            if (parsed is < 1 or > FishingRequest.MaxTargetCount)
            {
                error = $"单次钓鱼目标数量须在 1–{FishingRequest.MaxTargetCount} 之间。";
                return null;
            }
            string unit = counted.Groups["unit"].Value;
            string rawTarget = CleanTargetPhrase(counted.Groups["target"].Value);
            count = parsed;

            if (rawTarget is "" or "鱼" or "鱼类")
            {
                if (unit == "次")
                {
                    mode = FishingGoalMode.AnyCatch;
                }
                else
                {
                    mode = FishingGoalMode.FishCount;
                }
            }
            else if (rawTarget is "有效渔获" or "渔获" or "东西" or "物品" or "钓鱼产物" or "有效钓鱼产物" or "战利品")
            {
                mode = FishingGoalMode.AnyCatch;
            }
            else if (rawTarget.EndsWith("有效渔获", StringComparison.Ordinal) || rawTarget.EndsWith("渔获", StringComparison.Ordinal))
            {
                mode = FishingGoalMode.AnyCatch;
            }
            else
            {
                mode = FishingGoalMode.SpecificItem;
                targetItem = rawTarget;
            }
        }
        else if (!explicitContinuous && (trimmed.Contains("钓一次") || trimmed.Contains("钓一回")))
        {
            mode = FishingGoalMode.AnyCatch;
            count = 1;
        }
        else
        {
            mode = FishingGoalMode.Continuous;
            count = 0;
        }

        // Default: when a deposit chest is requested alongside continuous fishing without a count,
        // stop when full (or player stops) so the deposit actually runs, unless player explicitly sets a count.
        if (mode == FishingGoalMode.Continuous && postAction == FishingPostAction.DepositToChest)
            stopWhenFull = true;

        return new FishingRequest(mode, count, targetItem, anchor, tileTarget, stopWhenFull,
            postAction, depositChest, preferredRod);
    }

    private static FishingRequest? ParseStructuredCommand(string args, out string? error)
    {
        error = null;
        if (args.Length == 0 || args.Equals("status", StringComparison.OrdinalIgnoreCase))
            return new FishingRequest(FishingGoalMode.Continuous, 0, null, FishingAreaAnchor.NearbyActor, null,
                false, FishingPostAction.None, null, null, IsQuery: args.Equals("status", StringComparison.OrdinalIgnoreCase));

        string[] parts = args.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        FishingGoalMode mode = FishingGoalMode.Continuous;
        int count = 0;
        string? targetItem = null;
        FishingAreaAnchor anchor = FishingAreaAnchor.NearbyActor;
        (int X, int Y)? tileTarget = null;
        bool stopWhenFull = false;
        FishingPostAction postAction = FishingPostAction.None;
        string? chest = null;

        bool isQuest = false;

        for (int i = 0; i < parts.Length; i++)
        {
            string token = parts[i].ToLowerInvariant();
            switch (token)
            {
                case "quest":
                    mode = FishingGoalMode.SpecificItem;
                    count = 1;
                    targetItem = "今日任务鱼";
                    isQuest = true;
                    break;
                case "once":
                    mode = FishingGoalMode.AnyCatch;
                    count = 1;
                    break;
                case "continuous":
                    mode = FishingGoalMode.Continuous;
                    count = 0;
                    break;
                case "fish" when i + 1 < parts.Length && int.TryParse(parts[++i], out int fc):
                    mode = FishingGoalMode.FishCount;
                    count = fc;
                    break;
                case "any" when i + 1 < parts.Length && int.TryParse(parts[++i], out int ac):
                    mode = FishingGoalMode.AnyCatch;
                    count = ac;
                    break;
                case "item" when i + 2 < parts.Length && int.TryParse(parts[i + 2], out int ic):
                    mode = FishingGoalMode.SpecificItem;
                    targetItem = parts[i + 1];
                    count = ic;
                    i += 2;
                    break;
                case "here":
                    anchor = FishingAreaAnchor.NearController;
                    break;
                case "at" when i + 2 < parts.Length && int.TryParse(parts[i + 1], out int ax) && int.TryParse(parts[i + 2], out int ay):
                    anchor = FishingAreaAnchor.TileCoordinates;
                    tileTarget = (ax, ay);
                    i += 2;
                    break;
                case "full":
                    stopWhenFull = true;
                    break;
                case "return":
                    postAction = FishingPostAction.ReturnToController;
                    break;
                case "chest" when i + 1 < parts.Length:
                    postAction = FishingPostAction.DepositToChest;
                    chest = parts[++i];
                    break;
                default:
                    if (int.TryParse(parts[i], out int bareCount))
                    {
                        mode = FishingGoalMode.FishCount;
                        count = bareCount;
                    }
                    else
                    {
                        error = "fish 命令格式：fish [status|once|continuous|fish N|any N|item <名称/#ID> N] [here|at X Y] [full] [return|chest <箱名>]";
                        return null;
                    }
                    break;
            }
        }

        if (mode != FishingGoalMode.Continuous && (count < 1 || count > FishingRequest.MaxTargetCount))
        {
            error = $"单次钓鱼目标数量须在 1–{FishingRequest.MaxTargetCount} 之间。";
            return null;
        }
        return new FishingRequest(mode, count, targetItem, anchor, tileTarget, stopWhenFull, postAction, chest, null,
            IsQuery: false, IsAnglerQuest: isQuest);
    }

    private static string CleanTargetPhrase(string raw)
    {
        string cleaned = raw.Trim();
        // Strip trailing delivery/filler tails that could stick onto the target name.
        foreach (string suffix in new[] { "回来", "给我", "再回来", "就回来", "放进", "放入", "存入", "存进", "吧", "啊", "呢" })
        {
            int idx = cleaned.IndexOf(suffix, StringComparison.Ordinal);
            if (idx >= 0) cleaned = cleaned[..idx].Trim();
        }
        return cleaned.TrimStart('的', '一', '个', '条', '只', '件', '尾').Trim();
    }

    internal static string DescribeGoal(FishingRequest request, string? resolvedTargetName = null)
    {
        string target = request.Mode switch
        {
            FishingGoalMode.AnyCatch => request.TargetCount == 1 ? "钓取 1 件有效渔获" : $"钓取 {request.TargetCount} 件有效渔获",
            FishingGoalMode.FishCount => $"钓取 {request.TargetCount} 条鱼",
            FishingGoalMode.SpecificItem => $"钓取 {resolvedTargetName ?? request.TargetItemName} ×{request.TargetCount}",
            _ => request.StopWhenInventoryFull ? "持续钓鱼直到背包满" : "持续钓鱼直到停止"
        };
        string post = request.PostAction switch
        {
            FishingPostAction.DepositToChest => $"，完成后存入「{request.DepositChestName}」",
            FishingPostAction.ReturnToController => "，完成后回来",
            FishingPostAction.HandToController => "，完成后交给你",
            _ => ""
        };
        return target + post;
    }

    internal static string BuildReport(
        FishingRequest request,
        FishingProgress progress,
        int targetItemType,
        string? resolvedTargetName,
        string endReason,
        string? deliverySummary = null)
    {
        int matched = progress.TargetProgress(request.Mode, targetItemType);
        string goalPart = request.HasTargetCount
            ? $"目标进度 {matched}/{request.TargetCount}" +
              (request.Mode == FishingGoalMode.SpecificItem ? $"（{resolvedTargetName ?? request.TargetItemName}）" : "")
            : $"共抛竿 {progress.CastCount} 次，成功收获 {progress.SuccessfulCatches} 次（有效产物 {progress.ValidCatchItems} 件）";

        string parts = $"{endReason}。{goalPart}；渔获：{progress.FormatCatchList()}；鱼饵消耗：{progress.FormatBaitList()}";
        if (progress.LineSnaps > 0) parts += $"；断线 {progress.LineSnaps} 次";
        if (progress.EnemySpawnCount > 0) parts += $"；钓出敌怪：{string.Join("、", progress.FishedEnemies)}";
        if (!string.IsNullOrWhiteSpace(deliverySummary)) parts += $"；交付：{deliverySummary}";
        return parts;
    }
}
