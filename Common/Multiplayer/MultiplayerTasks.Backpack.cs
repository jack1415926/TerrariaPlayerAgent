using System;
using System.Linq;
using System.Text.RegularExpressions;
using Terraria;
using Destination = TerrariaPlayerAgent.Common.BackpackOrder.Destination;

namespace TerrariaPlayerAgent.Common;

public sealed partial class MultiplayerTasks
{
    private bool? QueueBackpack(string text, string normalized, int sender, Player actor, out string reply)
    {
        string command = normalized.Replace(',', '，');
        bool sort = Regex.IsMatch(command, @"^(?:请)?整理(?:一下)?(?:你的)?背包(?:，(?:但)?保留施工材料)?$");
        bool home = command is "背包快满了，先回去存东西" or "回去存东西" or "先回去存东西";
        bool grant = command.StartsWith("授权存入 ", StringComparison.Ordinal);
        reply = "[TPA] 请在控制者和队友存活时明确下令。";
        if (!sort && !home && !grant && !Regex.IsMatch(command,
            @"^(?:请)?(?:把背包里的材料)?快速堆叠(?:到附近(?:宝箱|箱子))?$")) return null;
        if (!CanOrderChest(sender, actor) || MultiplayerLocalGoals.BlocksWrite(text, normalized)) return false;
        CheckShareScope();
        if (grant)
        {
            string name = command[5..].Trim();
            if (WorldChest.Nearby(actor).Where(b => b.Name == name).ToArray() is not [WorldChest box] ||
                box.Busy || box.Locked)
            { reply = "[TPA] 请指定附近唯一、未锁定且无人使用的箱名。"; return false; }
            var access = shared.FirstOrDefault(g => g.Target == box && g.DepositName == name);
            if (access == null)
            {
                if (shared.Count >= 24) { reply = "[TPA] 已达共享授权上限。"; return false; }
                shared.Add(new(box, 0, 0) { DepositName = name });
            }
            reply = $"[TPA] 已授权本会话向{Label(box)}快速存入同类材料，不授予共享查看或取料权限。";
            return true;
        }
        if (activeGoal != null || pendingModel != null || equipmentCheck != null || SafetyOwnsInputs)
        {
            reply = "[TPA] 当前任务、待答请求或物品使用占用背包。请等结束或先停止，预留物资未动。";
            return false;
        }
        if (sort)
        {
            reply = StartBackpack(text, actor, [], [], command.Contains("保留施工材料"));
            return true;
        }
        var materials = PackMaterials(actor);
        if (materials.Length == 0) { reply = "[TPA] 普通背包没有可存的未保护材料。"; return false; }
        var grants = shared.Where(g => g.Active && g.DepositName != null).ToArray();
        var targets = grants.Select(g => new Destination(g.Target, g.DepositName!, g))
            .Where(d => d.Valid && (home || d.Box.IsNearby(actor)))
            .OrderBy(d => actor.DistanceSQ(d.Box.Tile.ToWorldCoordinates())).Take(16).ToArray();
        if (targets.Length != 0)
        {
            reply = StartBackpack(text, actor, targets, materials);
            return true;
        }
        if (grants.Length > 0 || home)
        {
            reply = "[TPA] 没有可用的授权存入箱。请在基地附近说「授权存入 箱名」，再让我返回。";
            return false;
        }
        targets = WorldChest.Nearby(actor).Where(b => !b.Locked && !b.Busy)
            .Select(b => new Destination(b, b.Name)).Take(17).ToArray();
        if (targets.Length is 0 or > 16)
        { reply = "[TPA] 请靠近可用普通箱或用「授权存入 箱名」指定范围。"; return false; }
        string scope = string.Join("、", targets.Select(d => Label(d.Box)));
        reply = PrepareDirectOffer(sender, actor, text, default,
            $"只本次前往{scope}，将背包 {materials.Length} 堆共 {materials.Sum(m => (long)m.Expected.stack)} 件材料按同类存入，不取料", () =>
            {
                if (activeGoal != null || SafetyOwnsInputs || !CanOrderChest(sender, actor) ||
                    targets.Any(d => !d.Valid || !d.Box.IsNearby(actor)) ||
                    materials.Any(m => !WorldChest.LooseMaterial(actor, m.Slot) ||
                        !WorldChest.Equivalent(m.Expected, actor.inventory[m.Slot])))
                    return (false, "[TPA] 任务、材料或箱子已变化，请重新下令。");
                return (true, StartBackpack(text, actor, targets, materials));
            });
        return true;
    }

    private static (int Slot, Item Expected)[] PackMaterials(Player actor) =>
        WorldChest.LooseSlots(actor).Select(s => (s, actor.inventory[s].Clone())).ToArray();

    private string StartBackpack(string text, Player actor, Destination[] targets,
        (int Slot, Item Expected)[] materials, bool keepBuilding = false, AssistPermit? permit = null)
    {
        bool replacing = companion.HasOrder && !companion.Assisting;
        var goal = CreateGoal(text, "") with { Assistance = permit };
        StartWorldWork(goal, new BackpackOrder(goal.id, actor, keepBuilding, targets, materials), (finished, result, _) =>
        {
            if (!Probe.ControllerValid || finished.controllerToken != Probe.ControllerToken) return;
            Remember(result.Description);
            Probe.NotifyController($"[TPA] {result.Description}。");
        });
        string prefix = replacing ? "[TPA] 已结束原同行指令。" : "[TPA] ";
        return prefix + (targets.Length == 0 ? "已接收整理背包。" : $"已接收快速堆叠，将前往 {targets.Length} 个授权箱。");
    }
}
