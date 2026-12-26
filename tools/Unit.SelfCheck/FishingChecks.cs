using TerrariaPlayerAgent.Common;

namespace TerrariaPlayerAgent.UnitSelfCheck;

internal static class FishingChecks
{
    public static void Run(CheckRunner r)
    {
        // 1. Query recognition
        r.Check("fish query: 钓鱼状态", FishingPolicy.IsFishingQuery("钓鱼状态"));
        r.Check("fish query: 能钓鱼吗", FishingPolicy.IsFishingQuery("能钓鱼吗？"));
        r.Check("fish query: 查看钓鱼能力", FishingPolicy.IsFishingQuery("查看钓鱼能力"));
        r.Check("fish query: unrelated", !FishingPolicy.IsFishingQuery("查看背包"));

        // 1b. Angler quest query & order parsing
        r.Check("angler query: 渔夫任务", FishingPolicy.IsAnglerQuestQuery("渔夫任务") && FishingPolicy.IsFishingQuery("渔夫任务"));
        r.Check("angler query: 今天渔夫要什么鱼", FishingPolicy.IsAnglerQuestQuery("今天渔夫要什么鱼？"));
        r.Check("angler query: 今日任务鱼", FishingPolicy.IsAnglerQuestQuery("今日任务鱼"));
        r.Check("angler query: 渔夫任务完成了吗", FishingPolicy.IsAnglerQuestQuery("渔夫任务完成了吗？"));
        var questQueryReq = FishingPolicy.TryParse("今天渔夫要什么鱼？", "今天渔夫要什么鱼", out _);
        r.Check("angler query tryParse returns IsQuery+IsAnglerQuest", questQueryReq is { IsQuery: true, IsAnglerQuest: true });

        var questOrder = FishingPolicy.TryParse("帮我钓今天的任务鱼。", "帮我钓今天的任务鱼", out _);
        r.Check("angler order: 帮我钓今天的任务鱼", questOrder is { Mode: FishingGoalMode.SpecificItem, TargetCount: 1, IsQuery: false, IsAnglerQuest: true });

        var questOrderHand = FishingPolicy.TryParse("去钓渔夫任务鱼，钓完交给我", "去钓渔夫任务鱼，钓完交给我", out _);
        r.Check("angler order with handoff", questOrderHand is { Mode: FishingGoalMode.SpecificItem, TargetCount: 1, IsAnglerQuest: true, PostAction: FishingPostAction.HandToController });

        var questCmd = FishingPolicy.TryParse("fish quest return", "fish quest return", out _);
        r.Check("angler structured cmd: fish quest return", questCmd is { Mode: FishingGoalMode.SpecificItem, TargetCount: 1, IsAnglerQuest: true, PostAction: FishingPostAction.ReturnToController });

        r.Check("angler question does not start write order", FishingPolicy.TryParse("能帮我钓今天的任务鱼吗？", "能帮我钓今天的任务鱼吗", out _) == null);

        // 2. Natural language parsing
        var reqHere = FishingPolicy.TryParse("在这里钓鱼。", "在这里钓鱼", out _);
        r.Check("nl: 在这里钓鱼 parsed", reqHere is { Mode: FishingGoalMode.Continuous, Anchor: FishingAreaAnchor.NearController, IsQuery: false });

        var reqNearby = FishingPolicy.TryParse("去附近的水池钓鱼。", "去附近的水池钓鱼", out _);
        r.Check("nl: 去附近的水池钓鱼 parsed", reqNearby is { Mode: FishingGoalMode.Continuous, Anchor: FishingAreaAnchor.NearbyActor });

        var reqTenFish = FishingPolicy.TryParse("帮我在这个湖边钓10条鱼。", "帮我在这个湖边钓10条鱼", out _);
        r.Check("nl: 帮我在这个湖边钓10条鱼", reqTenFish is { Mode: FishingGoalMode.FishCount, TargetCount: 10, Anchor: FishingAreaAnchor.NearController });

        var reqFiveCrates = FishingPolicy.TryParse("帮我钓5个木匣。", "帮我钓5个木匣", out _);
        r.Check("nl: 帮我钓5个木匣", reqFiveCrates is { Mode: FishingGoalMode.SpecificItem, TargetCount: 5, TargetItemName: "木匣" });

        var reqChest = FishingPolicy.TryParse("在附近钓鱼，钓完放进材料箱。", "在附近钓鱼，钓完放进材料箱", out _);
        r.Check("nl: 钓完放进材料箱", reqChest is { PostAction: FishingPostAction.DepositToChest, DepositChestName: "材料箱", StopWhenInventoryFull: true });

        var reqFullReturn = FishingPolicy.TryParse("你去钓鱼，背包满了就回来。", "你去钓鱼，背包满了就回来", out _);
        r.Check("nl: 背包满了就回来", reqFullReturn is { Mode: FishingGoalMode.Continuous, StopWhenInventoryFull: true, PostAction: FishingPostAction.ReturnToController });

        var reqWaitStop = FishingPolicy.TryParse("先钓鱼，等我叫你再停止。", "先钓鱼，等我叫你再停止", out _);
        r.Check("nl: 先钓鱼，等我叫你再停止", reqWaitStop is { Mode: FishingGoalMode.Continuous, TargetCount: 0, PostAction: FishingPostAction.None });

        var reqOnce = FishingPolicy.TryParse("钓一次有效渔获", "钓一次有效渔获", out _);
        r.Check("nl: 钓一次有效渔获", reqOnce is { Mode: FishingGoalMode.AnyCatch, TargetCount: 1 });

        var reqAny5 = FishingPolicy.TryParse("帮我钓5件渔获", "帮我钓5件渔获", out _);
        r.Check("nl: 帮我钓5件渔获", reqAny5 is { Mode: FishingGoalMode.AnyCatch, TargetCount: 5 });

        var reqCoord = FishingPolicy.TryParse("在坐标 120 80 钓鱼", "在坐标 120 80 钓鱼", out _);
        r.Check("nl: tile coords", reqCoord is { Anchor: FishingAreaAnchor.TileCoordinates, TileTarget: (120, 80) });

        // 3. Structured command parsing
        var cmdItem = FishingPolicy.TryParse("fish item #2334 3 chest 材料箱", "fish item #2334 3 chest 材料箱", out _);
        r.Check("cmd: fish item chest", cmdItem is { Mode: FishingGoalMode.SpecificItem, TargetItemName: "#2334", TargetCount: 3, PostAction: FishingPostAction.DepositToChest, DepositChestName: "材料箱" });

        // 4. Must NOT hijack container opening, shopping, or questions
        r.Check("no hijack: 打开木匣", FishingPolicy.TryParse("打开三个木匣", "打开三个木匣", out _) == null);
        r.Check("no hijack: 买钓鱼药水", FishingPolicy.TryParse("买5瓶钓鱼药水", "买5瓶钓鱼药水", out _) == null);
        r.Check("no hijack: question", FishingPolicy.TryParse("你能帮我钓10条鱼吗？", "你能帮我钓10条鱼吗", out _) == null);
        r.Check("invalid count > max", FishingPolicy.TryParse("帮我钓999条鱼", "帮我钓999条鱼", out string? rangeErr) == null && rangeErr != null);

        // 5. Progress tracking & metric distinction (casts vs catches vs total items vs fish vs specific item)
        var progress = new FishingProgress();
        progress.RecordCast();
        progress.RecordCatch(2290, "鲈鱼", received: 1, overflow: 0, isFish: true, isCrate: false, isJunk: false);
        progress.RecordBaitConsumed(2002, "蠕虫", 1);

        progress.RecordCast();
        progress.RecordCatch(2334, "木匣", received: 1, overflow: 0, isFish: false, isCrate: true, isJunk: false);
        // Native bait save: 0 bait consumed on second cast!

        progress.RecordCast();
        progress.RecordCatch(2337, "旧鞋", received: 1, overflow: 0, isFish: false, isCrate: false, isJunk: true);

        progress.RecordCast();
        progress.RecordCatch(3196, "炸弹鱼", received: 3, overflow: 1, isFish: true, isCrate: false, isJunk: false);
        progress.RecordBaitConsumed(2002, "蠕虫", 1);

        progress.RecordCast();
        progress.RecordLineSnap();
        progress.RecordEnemySpawn("游荡眼球怪鱼");

        r.Check("progress casts == 5", progress.CastCount == 5);
        r.Check("progress catches == 4", progress.SuccessfulCatches == 4);
        r.Check("progress total received == 6", progress.TotalReceivedItems == 6);
        r.Check("progress total overflow == 1", progress.TotalOverflowItems == 1);
        r.Check("progress fish count == 5 (excludes crate & junk)", progress.FishReceivedItems == 5);
        r.Check("progress valid catch count == 6 (excludes junk)", progress.ValidCatchItems == 6);
        r.Check("progress specific crate count == 1", progress.TargetProgress(FishingGoalMode.SpecificItem, 2334) == 1);
        r.Check("progress bait consumed == 2 (not forced per cast)", progress.TotalBaitConsumed == 2);
        r.Check("progress line snaps == 1", progress.LineSnaps == 1);
        r.Check("progress enemy spawns == 1", progress.EnemySpawnCount == 1);

        string report = FishingPolicy.BuildReport(reqTenFish!, progress, 0, null, "已停止", "存入材料箱");
        r.Check("report mentions progress", report.Contains("5/10"));
        r.Check("report mentions catches", report.Contains("鲈鱼×1") && report.Contains("木匣×1") && report.Contains("地面溢出 1"));
        r.Check("report mentions bait", report.Contains("蠕虫×2"));
        r.Check("report mentions enemy & snap", report.Contains("断线 1 次") && report.Contains("游荡眼球怪鱼"));
        r.Check("report mentions delivery", report.Contains("存入材料箱"));
    }
}
