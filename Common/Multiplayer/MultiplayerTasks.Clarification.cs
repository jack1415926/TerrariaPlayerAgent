using System;
using Terraria;
using System.Text.RegularExpressions;

namespace TerrariaPlayerAgent.Common;

public sealed partial class MultiplayerTasks
{
    private static readonly Regex TakeWithoutQuantity = new(
        $@"{ChestCourtesy}(?:从\s*{ChestName}\s*(?:里面|里)?\s*)?(?:拿|取)(?:出)?\s*(?:一点|一些|点)\s*{ItemName}$");
    private static readonly Regex ReplyAmount = new(
        $@"^(?:还是|就)?(?:改成|改为|换成|只要|要)?(?<verb>拿出|取出|取|拿|存入|存|放入|放)?\s*(?<n>{WoodCollectionPolicy.QuantityPattern})\s*(?:个|块|份|瓶|件|把|支|根|枚|颗)?(?:就行|就好|吧)?$");
    private static readonly Regex WoodAnswer = new(
        $@"^(?:改成|改为|就|要)?\s*(?<n>{WoodCollectionPolicy.QuantityPattern})\s*(?:个|块|份)?(?:木材|木头)?(?:就好|就行|吧)?$");
    private static readonly Regex ReplyBox = new(
        @"^(?:改成|换成|换到|就选|选)?(?<from>从|往|向)?(?<box>.+?)(?<verb>拿出|取出|拿|取|存入|放入|存|放)?(?:吧)?$");

    private PendingModel? PendingQuestion() => pendingModel is { goal.Intent.WaitingForAnswer: true } current
        ? current : pendingModel?.goal.Intent?.PreviousPending is { goal.Intent.WaitingForAnswer: true } previous
            ? previous : null;

    private bool RetryLocalAnswer(IntentRun intent, string answer, ref string reply, string hint)
    {
        if (pendingModel?.goal.Intent != intent) return false;
        intent.Answers.Add(answer);
        if (intent.Round >= IntentMaxAnswers)
        {
            ClearPending();
            reply += " 本次未执行，请重新说明完整目标。";
        }
        else reply += " " + hint;
        return false;
    }

    private string DescribePendingQuestion()
    {
        if (pendingModel is not { goal.Intent: { } current } pending || !MatchesPending(pending))
            return "当前没有等你回答的问题。";
        var intent = current;
        if (!intent.WaitingForAnswer && intent.Offer == null &&
            intent.PreviousPending is { goal.Intent: { } previous } earlier && MatchesPending(earlier))
            intent = previous;
        if (intent.Offer != null) return $"等你确认：{intent.Offer.Description}。";
        return intent.WaitingForAnswer ? intent.Question : "正在核对你的请求。";
    }

    private static readonly Regex SurveyAnswer = new(@"^(?:改成|改为)?(?<ore>[^，,、；;？? ]{1,12}矿(?:石)?)$");

    private bool AnswerSurvey(IntentRun intent, int sender, Player actor, string answer, out string reply)
    {
        var match = SurveyAnswer.Match(MultiplayerLocalGoals.Normalize(answer));
        string name = match.Groups["ore"].Value;
        reply = "[TPA] 未识别矿物。";
        if (match.Success && NamedOre(name, actor) != null)
        {
            string full = Regex.Replace(intent.LocalSurvey!, @"矿石?", name);
            if (QueueExploration(full, full, sender, actor, out reply) == true) return true;
        }
        return RetryLocalAnswer(intent, answer, ref reply, "请回复完整矿物名，例如「改成铁矿石」。");
    }

    private static string GrantAnswer(string text) => Regex.Replace(text, @"^(?:改成|改为)", "");

    private static bool IsSpokenAnswer(IntentRun intent, string text)
    {
        if (intent.LocalWood) return WoodAnswer.IsMatch(text);
        if (intent.AssistQuestion == "")
            return ParseGrant(GrantAnswer(text), out _) != LocalBehavior.Wait;
        if (intent.LocalSurvey != null) return SurveyAnswer.IsMatch(text) && !SurveyCommand.IsMatch(text);
        if (intent.LocalCraftBase == "准备") return Regex.IsMatch(text, @"^(?:改成|改为)?清单\s*.+$");
        if (intent.LocalCraftBase != null) return ReadCraftSource(text) != null;
        bool chestReply = ReadChestReply(intent, text, out _, out _, out string? error);
        if (intent.LocalTransfer != null || intent.LocalSort) return chestReply;
        return chestReply && error == null || text is "用我的背包" or "用你的背包" or "用背包里的" ||
            ReadCraftSource(text) != null || text.Length <= 24 && CraftingRequest.ResolveItem(text).Length == 1;
    }

    private static string ChestQuestion(IntentRun intent)
    {
        bool needsCount = intent.LocalTransfer is { Quantity: null };
        if (intent.SelectedChest is int selected && intent.LocalTransfer is { Quantity: null } item)
            return item.Taking ? $"从「{intent.ChestNames[selected]}」取多少{WeaponName(item.Type)}？" :
                $"往「{intent.ChestNames[selected]}」存多少{WeaponName(item.Type)}？";
        string choices = IntentQuestion("chest", intent);
        return needsCount ? $"{choices}。还需要数量，比如「第一个，三个」。" :
            $"{choices}。回复箱名、方位或序号即可。";
    }

    private static bool DirectionMatches(IntentRun intent, Match clause)
    {
        if (intent.LocalTransfer is not { } transfer)
            return !intent.LocalSort || !clause.Groups["verb"].Success && !clause.Groups["from"].Success;
        return (!clause.Groups["verb"].Success ||
                transfer.Taking == (clause.Groups["verb"].Value is "拿" or "取" or "拿出" or "取出")) &&
            (!clause.Groups["from"].Success || transfer.Taking == (clause.Groups["from"].Value == "从"));
    }

    // Parse the complete reply before applying either field. Unknown clauses cannot
    // be discarded. A bare list number picks a box only when no quantity is missing.
    private static bool ReadChestReply(IntentRun intent, string text, out int? index, out int? amount, out string? error)
    {
        index = amount = null;
        error = null;
        bool recognized = false;
        foreach (string part in text.Split(['，', ',', '；', ';'], StringSplitOptions.TrimEntries))
        {
            if ((intent.LocalSort || intent.LocalTransfer is { Quantity: not null }) &&
                int.TryParse(part, out int ordinal) && ordinal > 0 && ordinal <= intent.Chests.Length)
            {
                recognized = true;
                if (index != null) error = "请只选一个箱子。";
                else index = ordinal - 1;
                continue;
            }
            Match number = ReplyAmount.Match(part);
            if (number.Success)
            {
                recognized = true;
                int n = WoodCollectionPolicy.ParseQuantity(number.Groups["n"].Value);
                if (intent.LocalSort || amount != null || n is < 1 or > 9999 || !DirectionMatches(intent, number))
                    error = "请给出一个 1–9999 的数量，存取方向要和原指令一致。";
                else amount = n;
                continue;
            }
            Match box = ReplyBox.Match(part);
            int[] choices = FindSpokenChest(intent, part);
            bool exact = choices.Length > 0;
            string name = box.Groups["box"].Value;
            if (!exact) choices = FindSpokenChest(intent, name);
            if (choices.Length > 0 || ChestOrdinal.IsMatch(name) || RelativeChest.IsMatch(name)) recognized = true;
            if (choices.Length != 1 || index != null || !exact && !DirectionMatches(intent, box))
                error = "请指定一个候选箱，其他操作请单独下令。";
            else index = choices[0];
        }
        return recognized;
    }

    private bool CompleteChestAnswer(IntentRun intent, string answer, out int index, out string reply)
    {
        index = -1;
        reply = "";
        ReadChestReply(intent, MultiplayerLocalGoals.Normalize(answer), out int? selected, out int? amount, out string? error);
        if (error == null)
        {
            if (amount.HasValue && intent.LocalTransfer is { } transfer)
                intent.LocalTransfer = (transfer.Type, amount, transfer.Taking);
            intent.SelectedChest = selected ?? intent.SelectedChest;
            if (intent.SelectedChest is int chosen && intent.LocalTransfer is not { Quantity: null })
            {
                index = chosen;
                return true;
            }
        }
        else if (intent.LocalTransfer is { } uncertain)
        {
            // A conflicting correction revokes the old amount. A later box-only
            // answer must not accidentally spend it.
            intent.LocalTransfer = (uncertain.Type, null, uncertain.Taking);
            intent.SelectedChest = intent.Chests.Length == 1 ? 0 : null;
        }
        intent.Answers.Add(answer);
        if (intent.Round >= IntentMaxAnswers)
        {
            ClearPending();
            reply = "[TPA] 仍未确定箱子或数量，本次未执行。请重新说明完整目标。";
            return false;
        }
        intent.Question = ChestQuestion(intent);
        reply = "[TPA] " + error + intent.Question;
        return false;
    }
}
