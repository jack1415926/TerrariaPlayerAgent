using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Terraria;
using Terraria.ID;
using Microsoft.Xna.Framework;

namespace TerrariaPlayerAgent.Common;

public sealed partial class MultiplayerTasks
{
    private static readonly Regex ArmorSetOrder = new(
        @"^(?:请(?:你)?\s*)?(?:(?:帮我|给你自己|给自己)\s*)?(?:制作|做)\s*[一1]?套\s*(?<family>[^，,；;]+?)(?:护甲|盔甲|甲)$");

    private CraftBatchOrder? craftBatch => worldWork?.Order as CraftBatchOrder;

    private bool? QueueCraftBatch(string text, string normalized, int sender, Player actor, out string message,
        bool companionMessage = false)
    {
        message = "[TPA] 可说「批量制作 木剑、木弓，材料在仓库里，存入 成品箱，余料归还」。";
        if (normalized == "制作进度")
        {
            message = "[TPA] " + (craftBatch?.Activity ?? autonomous?.Activity ?? "当前没有自主制作订单");
            return true;
        }
        normalized = Regex.Replace(normalized, @"^(?:请)?(?:帮我)?用魔法存储(?:里的材料)?制作([^，,]+)", "制作$1，魔法存储取料");
        string[] clauses = normalized.Split(['，', ','], StringSplitOptions.TrimEntries);
        string head = clauses[0];
        bool list = head.StartsWith("批量制作", StringComparison.Ordinal) || head.StartsWith("craft-list ", StringComparison.Ordinal);
        var armor = ArmorSetOrder.Match(head);
        if (!list && !armor.Success && (!(clauses.Length > 1 || head.Contains('、')) ||
            !Regex.IsMatch(head, @"^(?:请)?(?:帮我)?制作"))) return null;
        if (!CanOrderChest(sender, actor) || text.Contains('?') || text.Contains('？')) return false;
        if (craftBatch != null && activeGoal?.text == text)
        {
            message = $"[TPA] {craftBatch.Activity}";
            return true;
        }
        head = Regex.Replace(head, @"^(?:请)?(?:帮我)?(?:批量制作|制作|craft-list )", "").Trim();
        if (armor.Success)
        {
            var pieces = CraftingRequest.ArmorList(armor.Groups["family"].Value);
            if (pieces.Length != 3)
            {
                message = "[TPA] 无法唯一确定三件护甲，请用「批量制作 头部名称、胸部名称、腿部名称」指定。";
                return false;
            }
            if (companionMessage && clauses.Length == 1)
            {
                message = AskLocalCraftSource(actor, text, normalized, armor.Groups["family"].Value);
                return true;
            }
            head = string.Join("、", pieces.Select(t => $"#{t}"));
        }
        var targets = new List<CraftPlan.Target>();
        foreach (string part in head.Split(['、', ';', '；'], StringSplitOptions.TrimEntries))
        {
            if (part.Length == 0 || targets.Count >= 12) return false;
            var quantity = Regex.Match(part, @"^(.+?)[*×]([0-9]+)$");
            string spec = quantity.Success ? $"{quantity.Groups[2].Value}个{quantity.Groups[1].Value}" : part;
            if (!CraftingRequest.TryParsePlayer("制作" + spec, out var request, out _, out var error) || request == null)
            {
                message = error;
                return false;
            }
            targets.Add(new(request.ItemType, request.Quantity ?? 1));
        }

        string? source = null, destination = null;
        Point? core = null;
        bool magic = false, put = false;
        bool give = false, equip = false, returnStock = false, retain = false, prepared = false;
        foreach (string clause in clauses.Skip(1))
        {
            switch (clause)
            {
                case "魔法存储取料" or "材料在魔法存储里": magic = true; break;
                case "存回魔法存储" or "做好之后放回魔法存储" or "存入魔法存储": put = true; break;
                case "材料在仓库里" or "仓库取料" when source == null: source = ""; break;
                case "交给我" or "做好之后交给我" or "做好之后把装备交给我": give = true; break;
                case "自己装备" or "装备": equip = true; break;
                case "只用备料": prepared = true; break;
                case "留在背包": retain = true; break;
                case "余料归还" or "剩余材料放回仓库": returnStock = true; break;
                default:
                    if (core == null && TryCore(clause, out var selected)) core = selected;
                    else if (clause.StartsWith("取料 ", StringComparison.Ordinal) && source == null) source = clause[3..].Trim();
                    else if (clause.StartsWith("存入 ", StringComparison.Ordinal) && destination == null) destination = clause[3..].Trim();
                    else return false;
                    break;
            }
        }
        if (new[] { give, equip, retain, put, destination != null }.Count(x => x) > 1 ||
            returnStock && source == null && !magic || core != null && !magic && !put ||
            equip && targets.Any(t => t.Count != 1 || !ContentSamples.ItemsByType.TryGetValue(t.Type, out Item? sample) ||
                !SurvivalEquipment.Equippable(sample))) return false;

        var nearby = source == null && destination == null ? [] : WorldChest.Nearby(actor).ToArray();
        WorldChest? to = null;
        if (destination != null)
        {
            if (nearby.Where(b => b.Name == destination).ToArray() is not [WorldChest box] || box.Busy || box.Locked)
            {
                message = "[TPA] 交付箱需要唯一、可见、未锁定且未占用。";
                return false;
            }
            to = box;
        }
        var sources = new List<WorldChest>();
        if (source == "")
            sources.AddRange(nearby.Where(b => b != to));
        else if (source != null)
        {
            foreach (var name in source.Split('、', StringSplitOptions.TrimEntries))
            {
                if (nearby.Where(b => b.Name == name).ToArray() is not [WorldChest box] || box == to || sources.Contains(box))
                {
                    message = $"[TPA] 请指定唯一材料箱「{name}」，材料箱与交付箱须分开。";
                    return false;
                }
                sources.Add(box);
            }
        }
        if (source != null && (sources.Count is 0 or > 16 || sources.Any(b => b.Locked || b.Busy)))
        {
            message = "[TPA] 请指定 1–16 个未锁定、无人使用的可见普通材料箱。";
            return false;
        }
        MagicNetwork? bound = null;
        if (magic || put)
        {
            if (!MagicNetwork.Select(actor, Main.player[sender], core, magic, out bound, out message)) return false;
            if (magic && !bound!.Crafting)
            {
                message = "[TPA] 网络制作需要附近可见并已连接的制作访问点。";
                return false;
            }
        }
        string Start() => StartCraftBatch(text, actor, targets.ToArray(), sources.ToArray(), to,
            give ? Main.player[sender] : null, equip, returnStock, prepared, magic ? bound : null, put ? bound : null);

        if (companionMessage && NeedsBatchConfirmation(prepared, sources.Count > 0 || magic, give || equip || put || to != null))
        {
            string scope = sources.Count == 0 ? "" : $"，取料箱：{string.Join("、", sources.Select(Label))}";
            if (to != null) scope += $"，交付箱：{Label(to)}";
            if (bound != null) scope += $"，魔法存储核心 ({bound.Core.X}, {bound.Core.Y})";
            // Keep the selected instances. Never resolve a broader set of sources after consent.
            var selected = sources.Select(b => (Box: b, Name: b.Name)).ToList();
            if (to != null) selected.Add((to, to.Name));
            message = PrepareDirectOffer(sender, actor, text, default, $"执行制作「{normalized}」{scope}", () =>
            {
                if (selected.Any(s => ChangedChest(actor, s.Box, s.Name)) ||
                    bound != null && (!bound.IsNearby || bound.Invalid() != null))
                    return (false, "[TPA] 制作来源或交付目标已变化，请重新下令。");
                return (true, Start());
            });
            return true;
        }
        if (companionMessage && SafetyOwnsInputs)
        {
            message = "[TPA] 队友正在避险或使用物品，请稍后重新下令。";
            return false;
        }
        message = Start();
        return true;
    }

    private string StartCraftBatch(string text, Player actor, CraftPlan.Target[] targets, WorldChest[] sources,
        WorldChest? destination, Player? recipient, bool equip, bool returnStock, bool prepared, MagicNetwork? sourceNetwork,
        MagicNetwork? destinationNetwork)
    {
        var goal = CreateGoal(text, "");
        var order = new CraftBatchOrder(goal.id, actor, targets, sources, destination,
            recipient, equip, returnStock, prepared, sourceNetwork, destinationNetwork);
        StartWorldWork(goal, order, (finished, result, _) =>
        {
            if (!Probe.ControllerValid || finished.controllerToken != Probe.ControllerToken) return;
            string desc = CleanSentence(result.Description);
            Remember(desc);
            Probe.NotifyController($"[TPA] {desc}。");
            if (result.Status != "succeeded") return;
            if (order.HasBoxDelivery)
                Probe.SendSpeech(SpeechChannel.Companion, result.Description, mirrorToChat: false, showBubble: true);
            else if (result.ReasonCode == "list_complete")
                Terraria.ModLoader.ModContent.GetInstance<AmbientReactions>()?.TriggerMilestone(AmbientEvent.CraftingDone);
        });
        MagicNetwork? bound = sourceNetwork ?? destinationNetwork;
        return $"[TPA] 已接 {targets.Length} 项制作，使用 AI 可用背包物资及 {sources.Length} 个授权箱，不主动采集。" +
            (bound == null ? "" : $" 绑定魔法存储核心 ({bound.Core.X}, {bound.Core.Y})");
    }
}
