using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace TerrariaPlayerAgent.Common;

public sealed partial class MultiplayerTasks
{
    private static readonly Regex NaturalShare = new(
        $@"^授权从\s*(?<box>[^，,。！？!?]+?)\s*(?:里)?取\s*最多\s*(?<count>{WoodCollectionPolicy.QuantityPattern})\s*(?:个|块|份|件)\s*(?<item>[^，,。！？!?]+)$");
    private static readonly Regex NaturalCraft = new(
        $@"^自主制作\s*(?:(?<count>{WoodCollectionPolicy.QuantityPattern})\s*(?:个|块|把|件|份|支|根))?\s*(?<item>[^，,。！？!?]+?)(?<equip>并装备|并换上)?(?:[，,]\s*允许在\s*(?<x>[0-9]+)\s+(?<y>[0-9]+)\s*放置工作台)?$");
    private readonly List<SharedChest> shared = new();
    private (string World, int Generation, string? Owner) shareScope;
    private AutonomousCraft? autonomous;
    private object? lastAutonomous;

    private void CheckShareScope()
    {
        var current = (WorldId, Demo.ActorGeneration, Probe.ControllerToken);
        if (current == shareScope) return;
        ClearGrants();
        shareScope = current;
    }

    private void ClearGrants()
    {
        foreach (SharedChest grant in shared) grant.Revoke();
        shared.Clear();
    }

    private bool? QueueAutonomous(string text, string normalized, int sender, Player actor, out string message)
    {
        message = "[TPA] 需要存活的控制者和 AI。";
        bool sharing = normalized is "撤销共享授权" or "共享授权" || normalized.StartsWith("授权从") || normalized.StartsWith("share ");
        bool craft = normalized.StartsWith("自主制作") || normalized.StartsWith("autocraft ");
        bool replenish = normalized.StartsWith("补给 ", StringComparison.Ordinal) || normalized.StartsWith("restock ", StringComparison.Ordinal);
        bool recognition = normalized is "已知设施" or "设施记忆" || normalized.StartsWith("记忆库存 ");
        if (!sharing && !craft && !recognition && !replenish) return null;
        if (!CanOrderChest(sender, actor)) return false;
        CheckShareScope();
        if (recognition)
        {
            var memory = FacilityMemory.Current;
            if (!normalized.StartsWith("记忆库存 "))
            {
                memory.Survey(actor);
                var entries = memory.Known.OrderBy(e => Vector2.DistanceSquared(actor.Center, e.Tile.ToWorldCoordinates())).Take(16).ToArray();
                message = entries.Length == 0 ? "[TPA] 暂无已知设施。" : "[TPA] 已知设施 · " +
                    string.Join("；", entries.Select(e => $"{e.Name} ({e.Tile.X}, {e.Tile.Y})"));
                return true;
            }
            int[] items = CraftingRequest.ResolveItem(normalized["记忆库存 ".Length..].Trim());
            if (items.Length != 1) { message = "[TPA] 请指定唯一物品名。"; return false; }
            var matches = memory.Known.Where(e => e.Stock?.Any(s => s.Type == items[0]) == true)
                .OrderByDescending(e => e.InventorySeen).Take(16);
            var counts = matches.Select(e => $"{e.Name} ({e.Tile.X}, {e.Tile.Y}) 历史可取 {e.Stock!.Where(s => s.Type == items[0] && !s.Protected).Sum(s => s.Count)}（{new DateTime(e.InventorySeen, DateTimeKind.Utc):u}）").ToArray();
            message = counts.Length == 0 ? "[TPA] 没有这个物品的历史库存记录。" :
                "[TPA] 历史快照，实际库存以重新开箱为准。 " + string.Join("；", counts);
            return true;
        }
        if (sharing) return QueueShare(text, normalized, actor, out message);

        message = "[TPA] 可说「自主制作两把木剑」或「自主制作一把木剑并装备，允许在 120 80 放置工作台」。";
        if (text.Contains('?') || text.Contains('？')) return false;
        int type, count, x, y;
        bool equip;
        Point? bench = null;
        if (replenish)
        {
            message = "[TPA] 可说「补给 木箭 30」或「补给 次级治疗药水 3」，数量是希望达到的库存。";
            int split = normalized.LastIndexOf(' ');
            int start = normalized.IndexOf(' ') + 1;
            if (split <= start || !int.TryParse(normalized[(split + 1)..], out count) ||
                CraftingRequest.ResolveItem(normalized[start..split].Trim()) is not [int supplyType]) return false;
            var supply = new Item(supplyType);
            if (supply.ModItem != null || NativeSurvival.Growth(supplyType) ||
                supply.ammo != AmmoID.Arrow && (!supply.consumable || supply.healLife <= 0 && supply.healMana <= 0))
                return false;
            type = supplyType;
            equip = false;
        }
        else if (normalized.StartsWith("autocraft ", StringComparison.Ordinal))
        {
            string[] args = normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (args.Length < 3 || !int.TryParse(args[1], out type) || !int.TryParse(args[2], out count)) return false;
            int next = 3;
            equip = args.Length > next && args[next] == "equip";
            if (equip) next++;
            if (args.Length != next)
            {
                if (args.Length != next + 3 || args[next] != "bench" ||
                    !int.TryParse(args[next + 1], out x) || !int.TryParse(args[next + 2], out y)) return false;
                bench = new Point(x, y);
            }
        }
        else
        {
            Match m = NaturalCraft.Match(normalized);
            if (!m.Success) return false;
            int[] items = CraftingRequest.ResolveItem(m.Groups["item"].Value.Trim());
            if (items.Length != 1) { message = "[TPA] 请使用唯一的完整成品名。"; return false; }
            type = items[0];
            count = m.Groups["count"].Success ? WoodCollectionPolicy.ParseQuantity(m.Groups["count"].Value) : 1;
            equip = m.Groups["equip"].Success;
            if (m.Groups["x"].Success)
            {
                if (!int.TryParse(m.Groups["x"].Value, out x) || !int.TryParse(m.Groups["y"].Value, out y)) return false;
                bench = new Point(x, y);
            }
        }
        if (type <= 0 || type >= Terraria.ModLoader.ItemLoader.ItemCount || count is < 1 or > CraftingRequest.MaxQuantity)
            return false;
        if (equip && (count != 1 || !ContentSamples.ItemsByType.TryGetValue(type, out Item? sample) ||
            !SurvivalEquipment.Equippable(sample)))
        {
            message = "[TPA] 换装支持一件武器、工具、功能护甲或饰品。";
            return false;
        }
        if (bench is Point p && (!WorldGen.InWorld(p.X, p.Y, 4) || !FacilityMemory.Near(actor.Center, p)))
        {
            message = "[TPA] 授权的工作台格超出附近施工范围。";
            return false;
        }
        if (autonomous != null && activeGoal?.text == text)
        {
            message = $"[TPA] {autonomous.Activity}。";
            return true;
        }
        var goal = CreateGoal(text, "");
        StopGoal();
        activeGoal = goal;
        autonomous = new(goal.id, actor, type, count, equip, bench, replenish);
        lastAutonomous = null;
        lastHarvest = null;
        message = $"[TPA {goal.id[..6]}] 已接单。{autonomous.Activity}。";
        return true;
    }

    private bool QueueShare(string text, string command, Player actor, out string message)
    {
        message = "[TPA] 可说「授权从补给箱取最多十个木材」或「撤销共享授权」。先用「附近有哪些宝箱」确认目标。";
        if (text.Contains('?') || text.Contains('？')) return false;
        if (command is "撤销共享授权" or "share revoke")
        {
            ClearGrants();
            if (autonomous != null || chestOrder != null) StopGoal();
            message = "[TPA] 已撤销本会话所有共享授权。";
            return true;
        }
        shared.RemoveAll(grant =>
        {
            if (WorldChest.Read(grant.Target.Tile) == grant.Target) return false;
            grant.Revoke();
            return true;
        });
        if (command is "共享授权" or "share list")
        {
            message = shared.Count == 0 ? "[TPA] 当前无共享授权。" : "[TPA] " +
                string.Join("；", shared.Select(g => $"{g.Target.Name} ({g.Target.Tile.X}, {g.Target.Tile.Y}) " +
                    (g.Type == 0 ? "仅查看" : $"{Lang.GetItemNameValue(g.Type)}剩余额度 {g.Remaining}")));
            return true;
        }

        string[] args = command.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (args is ["share", "refresh", _, _] && int.TryParse(args[2], out int rx) && int.TryParse(args[3], out int ry))
        {
            var allowed = shared.FirstOrDefault(g => g.Active && g.Target.Tile == new Point(rx, ry));
            if (allowed == null || WorldChest.Read(allowed.Target.Tile) != allowed.Target)
            { message = "[TPA] 无有效的共享查询授权。"; return false; }
            message = StartChestOrder(text, actor, allowed.Target, "view", 0, 0);
            return true;
        }
        if (!HasChestObservation) return false;
        WorldChest? target;
        int item = 0, amount = 0;
        if (args.Length is 4 or 6 && args[0] == "share" && int.TryParse(args[2], out int x) && int.TryParse(args[3], out int y))
        {
            if (args.Length == 6)
            {
                if (args[1] != "take" || !int.TryParse(args[4], out item) || item <= 0 ||
                    item >= Terraria.ModLoader.ItemLoader.ItemCount || !int.TryParse(args[5], out amount) || amount <= 0) return false;
            }
            else if (args[1] != "view") return false;
            target = observedChests.FirstOrDefault(c => c.Tile == new Point(x, y));
        }
        else
        {
            Match m = NaturalShare.Match(command);
            if (!m.Success) return false;
            var matches = observedChests.Where(c => c.Name == m.Groups["box"].Value.Trim()).ToArray();
            if (matches.Length != 1)
            { message = "[TPA] 需要唯一箱名。同名箱可先重命名，或用 share take 指定坐标。"; return false; }
            target = matches[0];
            var items = CraftingRequest.ResolveItem(m.Groups["item"].Value.Trim());
            if (items.Length != 1) { message = "[TPA] 请指定唯一材料名。"; return false; }
            item = items[0];
            amount = WoodCollectionPolicy.ParseQuantity(m.Groups["count"].Value);
            if (amount <= 0) return false;
        }
        if (target == null || WorldChest.Read(target.Tile) != target || amount > 999999) return false;
        var previous = shared.FirstOrDefault(g => g.Target == target && g.Type == item);
        // Identical grant retries do not refill an allowance. Explicit revocation starts a new grant.
        if (previous != null)
        {
            message = $"[TPA] 已有共享授权，剩余额度 {previous.Remaining}。如需重新授权，请先撤销。";
            return true;
        }
        if (shared.Count >= 24) { message = "[TPA] 达到本会话共享授权上限。"; return false; }
        shared.Add(new SharedChest(target, item, amount));
        message = $"[TPA] 已授权「{target.Name}」{(item == 0 ? "仅查看" : $"查看及取用 {Lang.GetItemNameValue(item)}，最多 {amount} 个")}。";
        return true;
    }

    private void AdvanceAutonomous()
    {
        if (autonomous is not { } task || activeGoal is not { } goal || woodCollection != null) return;
        CheckShareScope();
        try
        {
            if (task.Expired) { EndAutonomous("failed", "达到自主制作总时限"); return; }
            if (workPausedAt.HasValue || Demo.AttackInputActive) return;
            if (task.Advance(Demo, () => autonomous == task && Matches(goal) && CanControlWorker(task.Actor) &&
                Probe.ControllerSlot is int slot and >= 0 && !Main.player[slot].dead, shared.ToArray(),
                n => BeginCollection(Guid.NewGuid().ToString("N"), task.Actor, n)) is { } terminal)
                EndAutonomous(terminal.Status, terminal.Reason);
        }
        catch (Exception ex)
        {
            Mod.Logger.Error($"[TPA-MP] Autonomous craft {goal.id}", ex);
            EndAutonomous("unknown", "执行异常，请核对已完成步骤和实际库存");
        }
    }

    private void EndAutonomous(string status, string reason)
    {
        if (autonomous is not { } task) return;
        Goal? goal = activeGoal;
        EndWoodCollection("cancelled", reason);
        if (status == "failed" && task.HasProgress) status = "partial";
        lastAutonomous = task.Snapshot(status, reason);
        autonomous = null;
        ClearGoal();
        if (ReferenceEquals(task.Actor, Demo.Actor) && NativeCombat.IsAuthoritativeActor(task.Actor)) Demo.Stop();
        Mod.Logger.Info($"[TPA-MP] AutonomousCraft {JsonSerializer.Serialize(lastAutonomous)}");
        if (goal?.controllerToken != Probe.ControllerToken || !Probe.ControllerValid) return;
        string progress = task.HasProgress && status != "succeeded" ? "已完成的入包与施工保留。" : "";
        Remember($"{reason}。{progress}");
        Probe.NotifyController($"[TPA] {lastResult}");
    }
}
