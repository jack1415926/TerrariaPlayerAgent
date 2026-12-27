using System;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ModLoader;

namespace TerrariaPlayerAgent.Common;

public sealed partial class MultiplayerTasks
{
    private const string ChestUsage = "[TPA] chest list | chest view X Y [itemID] | chest take/put X Y itemID 数量 请求号";
    private ChestOrder? chestOrder => worldWork?.Order as ChestOrder;
    private WorldChest[] observedChests = [];
    private (string? Owner, int Generation, ulong Expires) chestObservation;
    private long lastChestReceipt;
    private string? lastChestReceiptOwner, lastChestRequest, lastChestReply;
    private (string? Owner, int Generation, string? Text, string? GoalId, string? Reply) lastNaturalChest;

    private bool QueueChest(string text, int sender, Player actor, out string message)
    {
        message = "[TPA] 需要存活的控制者和 AI。";
        if (!CanOrderChest(sender, actor)) return false;

        string[] args = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        message = ChestUsage;
        if (args.Length < 2) return false;
        if (args is [_, "list"])
        {
            message = $"{DiscoverChests(actor, detailed: true)} 当前请求号下限（须大于）{lastChestReceipt}。";
            return true;
        }

        string action = args[1];
        bool transfer = action is "take" or "put";
        if (!(transfer ? args.Length == 7 : action == "view" && args.Length is 4 or 5) ||
            !int.TryParse(args[2], out int x) || !int.TryParse(args[3], out int y)) return false;
        int type = 0, quantity = 0;
        long receipt = 0;
        if (args.Length >= 5 && (!int.TryParse(args[4], out type) || type < 1 || type >= ItemLoader.ItemCount))
            return false;
        if (transfer)
        {
            if (!int.TryParse(args[5], out quantity) || quantity is < 1 or > 999999 ||
                !long.TryParse(args[6], out receipt) || receipt <= 0) return false;
            if (receipt <= lastChestReceipt)
            {
                if (receipt == lastChestReceipt && Probe.ControllerToken == lastChestReceiptOwner && text == lastChestRequest)
                {
                    message = lastChestReply!;
                    return true;
                }
                message = $"[TPA] 请求号 {receipt} 已过期或已用于其他指令。新指令请用大于 {lastChestReceipt} 的请求号。";
                return false;
            }
        }
        message = "[TPA] 未找到有效的宝箱引用。请先用 chest list 在 AI 视野内重新扫描。";
        if (!HasChestObservation ||
            observedChests.FirstOrDefault(c => c.Tile == new Point(x, y)) is not { } chest ||
            WorldChest.Read(chest.Tile) != chest) return false;

        if (!transfer && InspectionWouldInterrupt) return TryInspectChest(actor, chest, type, out message);
        message = StartChestOrder(text, actor, chest, action, type, quantity, receipt);
        if (transfer)
        {
            lastChestReceipt = receipt;
            lastChestReceiptOwner = Probe.ControllerToken;
            lastChestRequest = text;
            lastChestReply = message;
        }
        return true;
    }

    private bool CanOrderChest(int sender, Player actor) =>
        !actor.dead && !Main.player[sender].dead && CanControlWorker(actor);

    private bool HasChestObservation => chestObservation.Owner == Probe.ControllerToken &&
        chestObservation.Generation == Demo.ActorGeneration && chestObservation.Expires > Main.GameUpdateCount;

    private string DiscoverChests(Player actor, bool detailed = false)
    {
        observedChests = WorldChest.Nearby(actor)
            .OrderBy(c => Vector2.DistanceSquared(actor.Center, c.Tile.ToWorldCoordinates()))
            .Take(16).ToArray();
        chestObservation = (Probe.ControllerToken, Demo.ActorGeneration, Main.GameUpdateCount + 3600);
        foreach (WorldChest chest in observedChests) FacilityMemory.Current.Observe(chest);
        return observedChests.Length == 0 ? "[TPA] 附近没有可见的普通世界宝箱。" :
            "[TPA] " + string.Join("；", observedChests.Select((c, i) =>
                $"第{i + 1}个 {c.Name}{(detailed ? $" ({c.Tile.X}, {c.Tile.Y}) [类型 {c.Type}/{c.FrameX / 36}]" : "")}" +
                $"{(c.Locked ? "（锁定）" : "")}{(c.Busy ? "（有人操作）" : "")}"));
    }

    private string StartChestOrder(string text, Player actor, WorldChest chest, string action, int type, int quantity, long receipt = 0, string? naturalRequest = null)
    {
        Goal goal = CreateGoal(text, "");
        var order = new ChestOrder(actor, chest, action, type, quantity, receipt);
        StartWorldWork(goal, order, (finished, result, _) => PublishChest(order, finished, result));
        Mod.Logger.Info($"[TPA-MP] Chest id={goal.id}, action={action}, x={chest.Tile.X}, y={chest.Tile.Y}, item={type}, quantity={quantity}");
        string reply = $"[TPA {goal.id[..6]}] 已接单，前往「{chest.Name}」。{(receipt > 0 ? $" 请求号 {receipt}。" : "")}";
        if (naturalRequest != null)
            lastNaturalChest = (Probe.ControllerToken, Demo.ActorGeneration, naturalRequest, goal.id, reply);
        return reply;
    }

    private void PublishChest(ChestOrder task, Goal goal, WorldWorkResult result)
    {
        string status = result.Status switch
        {
            "succeeded" => "完成",
            "cancelled" => "取消",
            "unknown" => "结果未知",
            _ => "失败"
        };
        string reason = result.Description;
        if (task.Receipt > 0)
            lastChestReply = $"[TPA] 宝箱请求 {task.Receipt} {status}。{reason}";
        string message = $"[TPA {goal.id[..6]}] 宝箱{status}。{reason}";
        if (task.IsTransfer && goal.id == lastNaturalChest.GoalId)
            lastNaturalChest.Reply = message;
        Mod.Logger.Info(message);
        if (goal.controllerToken != Probe.ControllerToken || !Probe.ControllerValid) return;
        Remember(reason);
        Probe.NotifyController(task.Receipt > 0 ? lastChestReply! : message);
    }

    private void ClearChestState()
    {
        observedChests = [];
        chestObservation = default;
        lastChestReceipt = 0;
        lastChestReceiptOwner = lastChestRequest = lastChestReply = null;
        lastNaturalChest = default;
    }
}
