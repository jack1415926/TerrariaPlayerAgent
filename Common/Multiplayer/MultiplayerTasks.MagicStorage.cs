using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.Xna.Framework;
using Terraria;

namespace TerrariaPlayerAgent.Common;

public sealed partial class MultiplayerTasks
{
    private static bool TryCore(string text, out Point core)
    {
        core = default;
        if (text.Split(' ', StringSplitOptions.RemoveEmptyEntries) is not ["核心", var sx, var sy] ||
            !int.TryParse(sx, out int x) || !int.TryParse(sy, out int y) || !WorldGen.InWorld(x, y, 3)) return false;
        core = new(x, y);
        return true;
    }

    private bool? QueueMagic(string text, string normalized, int sender, Player actor, out string message)
    {
        message = "[TPA] 可说「附近的魔法存储」「查询魔法存储中的铁锭」「从魔法存储取出20个铁锭」「魔法存储 存入 铁锭 20」。";
        if (!normalized.Contains("魔法存储") || !(normalized.StartsWith("魔法存储 ", StringComparison.Ordinal) ||
            normalized.StartsWith("查询魔法存储", StringComparison.Ordinal) || normalized.StartsWith("从魔法存储", StringComparison.Ordinal) ||
            normalized.StartsWith("把", StringComparison.Ordinal) || normalized == "附近的魔法存储")) return null;
        if (!CanOrderChest(sender, actor)) return false;
        var clauses = normalized.Split(['，', ','], StringSplitOptions.TrimEntries);
        if (clauses.Length > 2) return false;
        Point? core = null;
        if (clauses.Length == 2)
        {
            if (!TryCore(clauses[1], out var selected)) return false;
            core = selected;
        }
        string command = clauses[0];
        if (command is "附近的魔法存储" or "魔法存储 列表")
            return MagicNetwork.Select(actor, Main.player[sender], core, false, out _, out message, list: true);
        command = Regex.Replace(command, @"^查询魔法存储(?:中的|里的)(.+)$", "魔法存储 查询 $1");
        command = Regex.Replace(command, @"^从魔法存储取出([0-9]+)个(.+)$", "魔法存储 取出 $2 $1");
        command = Regex.Replace(command, @"^把([0-9]+)个(.+)存入魔法存储$", "魔法存储 存入 $2 $1");
        if (command == "把背包里的材料存入魔法存储") command = "魔法存储 存入材料";
        var match = Regex.Match(command, @"^魔法存储 (查询|取出|存入|存入材料|状态)(?: (.+?))?(?: ([0-9]+))?$");
        if (!match.Success) return false;
        string action = match.Groups[1].Value;
        string name = match.Groups[2].Value;
        string amount = match.Groups[3].Value;
        int item = 0, count = 0;
        StockGroup? group = null;
        if (action is "取出" or "存入")
        {
            if (!int.TryParse(amount, out count) || count is < 1 or > 99999) return false;
        }
        else if (amount.Length != 0) return false;
        if (action is "取出" or "存入" or "查询")
        {
            if (action == "查询" && name is "材料" or "可用材料") action = "材料";
            else if (action == "查询" && Category(name) is { } category) group = category;
            else if (CraftingRequest.ResolveItem(name) is [int resolved]) item = resolved;
            else { message = "[TPA] 请指定唯一物品名、注册名或分类。"; return false; }
        }
        else if (name.Length != 0) return false;
        if (action is not ("查询" or "材料" or "状态") && (text.Contains('?') || text.Contains('？'))) return false;
        if (!MagicNetwork.Select(actor, Main.player[sender], core, false, out var network, out message)) return false;
        message = StartMagicOrder(text, actor, network!, action, item, count, group);
        return true;
    }

    private string StartMagicOrder(string text, Player actor, MagicNetwork network, string action, int item, int count,
        StockGroup? group = null)
    {
        var goal = CreateGoal(text, "");
        var order = new MagicStorageOrder(actor, network, action, item, count, group);
        StartWorldWork(goal, order, (finished, result, _) =>
        {
            if (!Probe.ControllerValid || finished.controllerToken != Probe.ControllerToken) return;
            Remember(result.Description);
            Probe.NotifyController($"[TPA] {result.Description}");
        });
        return "[TPA] " + order.Activity;
    }
}

internal sealed class MagicStorageOrder(Player actor, MagicNetwork network, string action, int type, int requested,
    StockGroup? group) : WorldWorkOrder(actor, 3600)
{
    private readonly Queue<(int Slot, Item Expected)> deposits = new(actor.inventory.Take(WorldChest.InventorySlots)
        .Select((item, slot) => (item, slot)).Where(e => WorldChest.Available(e.item) &&
            (action == "存入材料" && e.item.material && WarehouseLayout.Classify(e.item) is
                StockGroup.制作材料 or StockGroup.矿石与金属锭 or StockGroup.建筑材料 or StockGroup.植物与种子 ||
             action == "存入" && e.item.type == type))
        .Select(e => (e.slot, e.item.Clone())));
    private int transferred;
    internal override string Kind => "magic_storage";
    internal override string Activity => $"魔法存储 ({network.Core.X}, {network.Core.Y}) · {action}，已转移 {transferred}";
    internal override string TimeoutReason => "魔法存储访问超时";
    internal override void ResetRoute() => network.Reset();
    internal override object Evidence(WorldWorkResult result) => new { action, type, requested, transferred, core = network.Core.ToString(), receipts = network.Receipts };
    internal override WorldWorkResult ConfirmOutcome(WorldWorkResult result) => result with
    {
        Status = transferred > 0 && result.Status == "failed" ? "partial" : result.Status,
        Description = transferred > 0 ? $"{result.Description}。已实际转移 {transferred} 件" : result.Description,
        Committed = result.Committed == null ? null : transferred > 0
    };

    internal override WorldWorkResult? AdvanceWork(DemoPlayerSystem demo, Func<bool> authorized)
    {
        if (!authorized()) return new("cancelled", "authorization_lost", "授权失效");
        if (network.Approach(demo) is not { } arrival) return null;
        if (!arrival.Success) return new("failed", "access_failed", arrival.Reason);
        if (action is "查询" or "状态" or "材料")
        {
            var items = network.Read(out int free);
            bool Match(Item i) => action == "状态" || (action == "材料" ? i.material : group.HasValue ? WarehouseLayout.Classify(i) == group : i.type == type);
            var selected = items.Where(Match).ToArray();
            long total = selected.Sum(i => (long)i.stack);
            var available = MagicNetwork.Available(selected).ToArray();
            long usable = available.Sum(i => (long)i.stack);
            string preview = group.HasValue || action == "材料" ? "。可用 " +
                string.Join("、", available.GroupBy(i => i.type).OrderByDescending(g => g.Sum(i => (long)i.stack)).Take(8)
                    .Select(g => $"{g.First().Name}×{g.Sum(i => (long)i.stack)}")) : "";
            return new("succeeded", "observed", $"核心 ({network.Core.X}, {network.Core.Y})，共 {total} 件，可用 {usable}，受保护或属性冲突 {total - usable}，可用单元空槽 {free}{preview}");
        }
        int moved;
        string? error;
        if (action == "取出") error = network.Take(type, requested - transferred, authorized, out moved);
        else
        {
            if (!deposits.TryDequeue(out var parcel)) return new("failed", "insufficient", "AI 背包可存数量不足");
            int count = action == "存入材料" ? parcel.Expected.stack : Math.Min(parcel.Expected.stack, requested - transferred);
            error = network.Deposit(parcel.Slot, parcel.Expected, count, authorized, out moved);
        }
        transferred += moved;
        if (error != null) return new("failed", "storage_rejected", error);
        if (action == "存入材料" ? deposits.Count > 0 : transferred < requested) return null;
        return new("succeeded", "storage_confirmed", $"{action}完成");
    }
}
