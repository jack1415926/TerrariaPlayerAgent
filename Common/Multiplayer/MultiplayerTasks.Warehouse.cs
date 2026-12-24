using System;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.Xna.Framework;
using Terraria;

namespace TerrariaPlayerAgent.Common;

public sealed partial class MultiplayerTasks
{
    private static readonly Regex NaturalWarehouse = new(
        @"^(?:请)?(?:帮我)?把(?:家里|附近)的宝箱整理(?:一下)?(?:[，,]把不同种类的物品分类存放)?" +
        @"(?<expand>[，,]箱子不够(?:的话)?就(?:自己)?制作几个)?(?:[，,](?:放好之后)?给箱子重新命名)?$");

    private WarehouseOrder? warehouse => worldWork?.Order as WarehouseOrder;

    private bool? QueueWarehouse(string text, string normalized, int sender, Player actor, out string message)
    {
        message = "[TPA] 可说「整理仓库」「整理仓库 排除 私人箱」「整理仓库 扩容」「仓库查询 木材」。";
        if (normalized == "仓库进度")
        {
            message = $"[TPA] {warehouse?.Activity ?? "当前没有仓库任务"}";
            return true;
        }
        if (NaturalWarehouse.Match(normalized) is { Success: true } natural)
            normalized = natural.Groups["expand"].Success ? "整理仓库 扩容" : "整理仓库";
        string[] args = normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (args.Length == 0 || args[0] is not ("整理仓库" or "整理附近宝箱" or "整理宝箱" or "仓库查询")) return null;
        if (!CanOrderChest(sender, actor) || text.Contains('?') || text.Contains('？')) return false;
        bool query = args[0] == "仓库查询", single = args[0] == "整理宝箱";
        bool expand = false, supply = false, keep = false, deposit = false;
        int item = 0;
        StockGroup? only = null;
        string? exclude = null;
        Rectangle area = WorldChest.DiscoveryArea(actor);
        if (single && args.Length != 2) return false;
        if (query)
        {
            if (args.Length != 2) return false;
            if (Category(args[1]) is { } group) only = group;
            else if (CraftingRequest.ResolveItem(args[1]) is [int resolved]) item = resolved;
            else return false;
        }
        for (int i = single || query ? args.Length : 1; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "扩容": expand = true; break;
                case "存入材料": deposit = true; break;
                case "允许仓库取料": supply = true; break;
                case "保留箱名": keep = true; break;
                case "排除" when i + 1 < args.Length && exclude == null: exclude = args[++i]; break;
                case "仅" when i + 1 < args.Length && only == null:
                    only = Category(args[++i]);
                    if (only == null) return false;
                    break;
                case "区域" when i + 4 < args.Length:
                    if (!ConstructionArea.TryParse($"施工选区 {string.Join(" ", args.Skip(i + 1).Take(4))} 宝箱",
                        out var selected, out _) || !area.Contains(selected)) return false;
                    area = selected;
                    i += 4;
                    break;
                default: return false;
            }
        }
        if (supply && !expand || only != null && expand || deposit && (only != null || expand)) return false;
        var nearby = WorldChest.Nearby(actor).Where(b => area.Contains(new Rectangle(b.Tile.X, b.Tile.Y, 2, 2))).ToArray();
        if (exclude != null && !nearby.Any(b => b.Name == exclude))
        {
            message = "[TPA] 未找到要排除的箱名，未接单。";
            return false;
        }
        var boxes = nearby.Where(b => b.Name != exclude && (!single || b.Name == args[1])).ToList();
        if (boxes.Count is 0 or > 16 || single && boxes.Count != 1)
        {
            message = "[TPA] 需要 1–16 个本地可见普通箱，单箱名称须唯一。请缩小区域或核对箱名。";
            return false;
        }
        if (boxes.FirstOrDefault(b => b.Locked || b.Busy) is { } blocked)
        {
            message = $"[TPA] {blocked.Name} 已锁定或被占用，请排除或关闭后再试。";
            return false;
        }
        message = StartWarehouseOrder(text, actor, boxes, area, only, expand, supply, keep, query, item, deposit);
        return true;
    }

    private string StartWarehouseOrder(string text, Player actor, System.Collections.Generic.List<WorldChest> boxes,
        Rectangle area, StockGroup? only, bool expand = false, bool supply = false, bool keep = false,
        bool query = false, int item = 0, bool deposit = false)
    {
        var goal = CreateGoal(text, "");
        var order = new WarehouseOrder(goal.id, actor, boxes, area, only, expand, supply, keep, query, item, deposit,
            () => constructionReadyAt, tick => constructionReadyAt = tick);
        StartWorldWork(goal, order, (finished, result, _) =>
        {
            if (!Probe.ControllerValid || finished.controllerToken != Probe.ControllerToken) return;
            Remember(result.Description);
            Probe.NotifyController($"[TPA] {result.Description}。");
        });
        return $"[TPA] 已接收{(query ? "查询" : "整理")}，共 {boxes.Count} 箱，" +
            (expand ? supply ? "允许扩容及仓库取料" : "仅用 AI 自有物资扩容" : "不扩容");
    }

    private static StockGroup? Category(string name) => name == "矿石" ? StockGroup.矿石与金属锭 :
        Enum.TryParse<StockGroup>(name, out var group) && group.ToString() == name && Enum.IsDefined(group) ? group : null;
}
