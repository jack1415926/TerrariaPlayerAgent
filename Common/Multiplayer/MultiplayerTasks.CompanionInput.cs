using System;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace TerrariaPlayerAgent.Common;

public sealed partial class MultiplayerTasks
{
    private static readonly Regex SpokenWood = new(
        $@"^(?:请\s*)?(?:帮我\s*)?砍\s*(?<count>{WoodCollectionPolicy.QuantityPattern})\s*(?:个|块|份)?\s*(?:木材|木头)$");
    private static readonly Regex SpokenTake = new(
        $@"^(?:请\s*)?(?:帮我\s*)?(?:拿|取)(?:出)?\s*(?<count>{WoodCollectionPolicy.QuantityPattern})\s*(?:个|块|件|份|瓶|支|把|根|颗|枚)\s*(?<item>[^，,；;。！？!?]+)$");
    private static readonly Regex SpokenFill = new(
        @"^(?:请\s*)?(?:帮我\s*)?(?:把(?:刚才)?(?:框起来|框好|选中)的(?:地方|区域|选区)|在选区(?:里|内))\s*(?:铺上|铺满|铺设)\s*(?<item>[^，,；;。！？!?]+)$");
    private static readonly Regex RelativeChest = new(@"^(?<side>左|右)(?:边|手边)(?:的)?(?:那个|的)?(?:箱子|宝箱|材料箱|矿石箱)?$");

    internal void QueueCompanionMessage(int sender, string text, IntentSelection selection, string token)
    {
        if (!ActionsEnabled || Main.netMode != NetmodeID.Server || !Probe.ControllerValid ||
            Probe.ControllerSlot != sender || Demo.Actor is not { } actor || !NativeCombat.IsAuthoritativeActor(actor)) return;
        text = text.Trim();
        if (text.Length is < 1 or > 500)
        {
            Probe.NotifyController("[TPA] 队友消息需要 1–500 字。");
            return;
        }

        Probe.SendSpeech(SpeechChannel.Player, text, false, false);
        string reply = RouteCompanionMessage(sender, text, actor, selection, token);
        Probe.NotifyController(reply);
    }

    private string RouteCompanionMessage(int sender, string text, Player actor, IntentSelection selection, string token)
    {
        string normalized = MultiplayerLocalGoals.Normalize(text);
        if (CompanionInput.IsCancellation(text) && !MultiplayerLocalGoals.BlocksWrite(text, "停止"))
        {
            StopFromPlayer();
            return StopMessage;
        }
        if (CompanionInput.IsConfirmation(text) && (token.Length > 0 || normalized.StartsWith("确认", StringComparison.Ordinal) ||
            pendingModel?.goal.Intent?.Offer != null))
        {
            if (pendingModel is not { goal.Intent.Offer: not null } proposal || token != proposal.goal.id)
                return "[TPA] 这项提议已失效。请查看当前任务。";
            CompleteIntent(proposal, sender, actor, selection, out string confirmation);
            return confirmation;
        }
        if (normalized is "你还剩多少血" or "你还有多少血" or "你剩多少血" or "你现在在做什么" or "你现在怎么样" or "状态")
            return $"[TPA] 生命 {actor.statLife}/{actor.statLifeMax2}。{DescribeActivity()}。";
        if (normalized is "背包" or "查看背包" or "看看背包" or "你背包里有什么" or "你的背包里有什么")
        {
            MultiplayerInventory.TryHandle("查看背包", actor, Main.player[sender], Demo, StopGoal, out string inventory);
            return inventory;
        }
        if (CanOrderChest(sender, actor) && (ChestCount.IsMatch(normalized) || ChestView.IsMatch(normalized) ||
            normalized is "附近有哪些宝箱" or "附近有什么宝箱" or "附近宝箱" or "附近有宝箱吗"))
        {
            if (QueueNaturalChest(text, normalized, sender, actor, out string read, out _) is not null) return read;
        }
        if (CompanionInput.IsSocial(normalized))
            return ModContent.GetInstance<MultiplayerAgentBridge>().QueueConversation(sender, text, recordPlayer: false);
        if (HandleIntentAnswer(sender, text, normalized, actor, selection, out string answer, natural: true) is not null)
            return answer;

        // Questions and quoted/negative expressions can use the existing read-only chat path.
        if (MultiplayerLocalGoals.BlocksWrite(text, normalized))
            return ModContent.GetInstance<MultiplayerAgentBridge>().QueueConversation(sender, text, recordPlayer: false);

        string command = normalized switch
        {
            "跟我来" or "跟紧我" or "来跟我走" => "跟随我",
            "在这等我" or "在这里等我" or "等我一下" => "原地等候",
            "过来我这边" or "来我身边" => "回来",
            _ => normalized
        };
        if (SpokenWood.Match(command) is { Success: true } wood)
            command = $"收集{wood.Groups["count"].Value}个木材";

        if (MultiplayerLocalGoals.Parse(command) != null || MultiplayerLocalGoals.IsCeaseFire(command) || TimedMovement.IsMatch(command) ||
            PickupAnswer.IsMatch(command) && pickupChoice != null ||
            MultiplayerPickup.IsOrder(command) || WoodCollectionPolicy.Parse(command) is > 0 ||
            !command.Contains('，') && !command.Contains(',') && CanOrderChest(sender, actor) &&
                SurfaceMining.Parse(command, actor.Bottom.ToTileCoordinates()) is { ItemType: > ItemID.None, OpeningLimit: 0 })
        {
            QueueGoalWithSelection(sender, command, selection, out string local, automatic: true);
            return local;
        }
        if (!CanOrderChest(sender, actor)) return "[TPA] 请在你和队友都存活时下令。";

        Match transfer = ChestTake.Match(normalized);
        bool taking = transfer.Success;
        if (!taking)
        {
            transfer = ChestPut.Match(normalized);
            if (!transfer.Success) transfer = ChestPutInto.Match(normalized);
        }
        if (transfer.Success &&
            CraftingRequest.ResolveItem(UnquoteChestName(transfer.Groups["item"].Value)) is [int item] &&
            WoodCollectionPolicy.ParseQuantity(transfer.Groups["count"].Value) is > 0 and <= 9999 and int amount)
        {
            string name = UnquoteChestName(transfer.Groups["chest"].Value);
            WorldChest[] boxes = WorldChest.Nearby(actor).Where(chest =>
                name is "箱子" or "宝箱" || string.Equals(chest.Name, name, StringComparison.OrdinalIgnoreCase)).Take(17).ToArray();
            if (boxes.Length == 1)
                return PrepareLocalOffer(sender, actor, text, selection, taking ? "take_chest" : "put_chest",
                    new { chest = 1, item = $"#{item}", quantity = amount }, boxes);
            if (taking && boxes.Length > 1) return AskLocalChest(actor, text, item, amount, boxes);
            if (boxes.Length > 1) return "[TPA] 有多个同名箱子，请指定一个唯一的箱名再存入。";
        }
        if (SpokenTake.Match(normalized) is { Success: true } take &&
            CraftingRequest.ResolveItem(take.Groups["item"].Value.Trim()) is [int type] &&
            WoodCollectionPolicy.ParseQuantity(take.Groups["count"].Value) is > 0 and <= 9999 and int count)
            return AskLocalChest(actor, text, type, count);

        if (normalized is "整理仓库" or "帮我整理一下仓库" or "帮我整理仓库" or "整理一下仓库")
            return PrepareLocalOffer(sender, actor, text, selection, "sort_warehouse", new { category = "全部" });
        if (SpokenFill.Match(normalized) is { Success: true } fill)
            return PrepareLocalOffer(sender, actor, text, selection, "fill_selection", new { item = fill.Groups["item"].Value.Trim() });
        if (normalized.StartsWith("在标记处放置", StringComparison.Ordinal))
            return PrepareLocalOffer(sender, actor, text, selection, "place_at_mark",
                new { item = normalized["在标记处放置".Length..].Trim() });
        if (CraftingRequest.TryParsePlayer(normalized, out var recipe, out bool delegated, out _) &&
            !delegated && recipe?.Action == CraftingRequest.Craft && recipe.Quantity is int quantity)
            return PrepareLocalOffer(sender, actor, text, selection, "craft_item", new { item = $"#{recipe.ItemType}", quantity });

        string fallback = "[TPA] 我没听懂这句话。可以试试「跟我来」「看看背包」或明确说操作、对象和数量。";
        if (pendingModel?.goal.Intent != null) ClearPending();
        if (!QueueIntent(sender, text, actor, selection, fallback, out string proposalReply, automatic: true))
            return proposalReply;
        return "[TPA] 我来核对你的意思。";
    }

    private Goal LocalIntentGoal(string text, IntentSelection selection, Player actor, WorldChest[]? chests) =>
        CreateGoal(text, "") with
        {
            Intent = new IntentRun(selection, automatic: true) { Chests = chests ?? WorldChest.Nearby(actor).Take(17).ToArray() }
        };

    private string PrepareLocalOffer(int sender, Player actor, string text, IntentSelection selection, string skill,
        object arguments, WorldChest[]? chests = null)
    {
        if (pendingModel?.goal.Intent != null) ClearPending();
        Goal goal = LocalIntentGoal(text, ValidateIntentSelection(sender, selection), actor, chests);
        var intent = goal.Intent!;
        intent.Offer = PrepareCheckedIntent(skill, goal, intent, actor, sender, JsonSerializer.SerializeToElement(arguments),
            out string failure);
        if (intent.Offer == null) return $"[TPA] {failure}";
        SubmitModelGoal(goal, null, out _);
        return DescribeOffer(goal, intent.Offer);
    }

    private string AskLocalChest(Player actor, string text, int type, int quantity, WorldChest[]? chests = null)
    {
        if (pendingModel?.goal.Intent != null) ClearPending();
        Goal goal = LocalIntentGoal(text, default, actor, chests);
        var intent = goal.Intent!;
        if (intent.Chests.Length == 0) return "[TPA] 附近没有可见的普通宝箱。";
        intent.LocalTake = (type, quantity);
        intent.WaitingForAnswer = true;
        intent.ChoiceOrigin = actor.Center.ToTileCoordinates();
        SubmitModelGoal(goal, null, out _);
        return "[TPA] " + IntentQuestion("chest", intent) + "。可以直接回复箱名、方位或序号。";
    }

    private int[] FindSpokenChest(IntentRun intent, string text)
    {
        int ordinal = ChestOrdinal.Match(text) is { Success: true } number ?
            WoodCollectionPolicy.ParseQuantity(number.Groups["index"].Value) : 0;
        var direction = RelativeChest.Match(text);
        return Enumerable.Range(0, intent.Chests.Length)
            .Where(i => ordinal > 0 ? i + 1 == ordinal :
                direction.Success ? (intent.Chests[i].Tile.X - intent.ChoiceOrigin.X) *
                    (direction.Groups["side"].Value == "左" ? -1 : 1) > 0 :
                string.Equals(intent.Chests[i].Name, UnquoteChestName(text), StringComparison.OrdinalIgnoreCase)).ToArray();
    }

    private bool AnswerLocalChest(PendingModel pending, IntentRun intent, int sender, Player actor,
        string answer, out string reply)
    {
        if (intent.LocalTake is not { } take) { reply = ""; return false; }
        if (FindSpokenChest(intent, MultiplayerLocalGoals.Normalize(answer)) is not [int index])
        {
            reply = "[TPA] 无法唯一确定箱子，请说候选箱的名称或序号。";
            if (intent.Round + 1 >= IntentMaxAnswers) { ClearPending(); reply += " 请重新下达完整目标。"; }
            else intent.Answers.Add(answer);
            return false;
        }

        IntentOffer? order = PrepareCheckedIntent("take_chest", pending.goal, intent, actor, sender,
            JsonSerializer.SerializeToElement(new { chest = index + 1, item = $"#{take.Type}", quantity = take.Quantity }), out string failure);
        ClearPending();
        if (order == null) { reply = $"[TPA] {failure}"; return false; }
        if (SafetyOwnsInputs) { reply = "[TPA] 队友正在避险，请稍后重新下令。"; return false; }
        (bool accepted, reply) = order.Execute();
        return accepted;
    }
}
