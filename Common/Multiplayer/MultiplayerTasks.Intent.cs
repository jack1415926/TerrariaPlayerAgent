using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;
using TerrariaPlayerAgent.Common.BuiltInAgent;

namespace TerrariaPlayerAgent.Common;

internal readonly record struct IntentSelection(Point? Mark, Rectangle? Area, Point[]? Waypoints = null)
{
    internal Point[] Points => Waypoints ?? [];
    internal Point? Start => Waypoints is { Length: >= 1 } ? Waypoints[0] : Mark;
    internal Point? End => Waypoints is { Length: >= 2 } ? Waypoints[^1] : null;
    internal bool SameAs(IntentSelection other) =>
        Mark == other.Mark && Area == other.Area && Points.SequenceEqual(other.Points);
}

public sealed partial class MultiplayerTasks
{
    internal sealed class IntentRun(IntentSelection selection, bool automatic = false)
    {
        internal IntentSelection Selection { get; } = selection;
        internal bool Automatic { get; } = automatic;
        internal PendingModel? PreviousPending { get; set; }
        internal (int Type, int? Quantity, bool Taking)? LocalTransfer { get; set; }
        internal bool LocalSort { get; set; }
        internal int? SelectedChest { get; set; }
        internal string[] ChestNames { get; set; } = [];
        internal string Question { get; set; } = "";
        internal string? AssistQuestion { get; set; }
        internal string? LocalSurvey { get; set; }
        internal bool LocalWood { get; set; }
        internal bool ForPlayer { get; set; }
        internal string? LocalCraftBase { get; set; }
        internal Point ChoiceOrigin { get; set; }
        internal List<string> Answers { get; } = [];
        internal bool Claimed { get; set; }
        internal bool WaitingForAnswer { get; set; }
        internal WorldChest[] Chests { get; set; } = [];
        internal WorldNpcShop.ObservedNpc[] Npcs { get; set; } = [];
        internal (ObservedDrop Drop, int Count)[] Drops { get; set; } = [];
        internal CombatTarget[] Enemies { get; set; } = [];
        internal IntentOffer? Offer { get; set; }
        internal int Round => Answers.Count;
    }

    internal sealed record IntentOffer(string Description, Func<(bool Accepted, string Reply)> Execute,
        bool NeedsSelection = false, bool IsCombat = false);
    private const int IntentMaxAnswers = 2;

    private bool QueueIntent(int sender, string text, Player actor, IntentSelection selection, string fallback, out string reply,
        bool automatic = false, PendingModel? preservePending = null)
    {
        reply = fallback + " 口语理解需要已连接的内置模型。";
        if (!CanOrderChest(sender, actor) || !TryHost(out string host) ||
            ModContent.GetInstance<BuiltInAgentSystem>()?.OwnsSession(host) != true) return false;

        var intent = new IntentRun(ValidateIntentSelection(sender, selection), automatic) { PreviousPending = preservePending };
        return SubmitModelGoal(CreateGoal(text, host) with { Intent = intent }, null, out reply);
    }

    private void RestoreOrClearPending(IntentRun intent)
    {
        PendingModel? previous = intent.PreviousPending;
        ClearPending(clearConfirmation: false);
        if (previous != null && MatchesPending(previous))
            pendingModel = previous;
        else if (previous?.goal.Intent?.Offer != null || intent.Offer != null)
            Probe.SendConfirmation("");
    }

    private static IntentSelection ValidateIntentSelection(int sender, IntentSelection selection)
    {
        if (!Main.player[sender].HasItem(ModContent.ItemType<ConstructionWand>())) return default;
        Point? mark = selection.Mark is { } position && WorldGen.InWorld(position.X, position.Y, 4) ? position : null;
        Rectangle? area = selection.Area is { Width: >= 1 and <= 24, Height: >= 1 and <= 12 } region &&
            WorldGen.InWorld(region.X, region.Y, 4) && WorldGen.InWorld(region.Right - 1, region.Bottom - 1, 4) ? region : null;
        Point[]? waypoints = selection.Waypoints is { Length: > 0 } raw
            ? raw.Where(p => WorldGen.InWorld(p.X, p.Y, 4)).Take(ConstructionWandSelection.MaxWaypoints).ToArray()
            : null;
        return new(mark, area, waypoints is { Length: > 0 } ? waypoints : null);
    }

    private bool? HandleIntentAnswer(int sender, string text, string normalized, Player actor, IntentSelection selection,
        out string reply, bool natural = false)
    {
        reply = "[TPA] 本次澄清或确认已失效，请重新下令。";
        bool confirm = !natural && (normalized == "确认" || normalized.StartsWith("确认 ", StringComparison.Ordinal));
        bool supplement = normalized == "补充" || normalized.StartsWith("补充 ", StringComparison.Ordinal);
        // A bare relative answer is accepted only while the server is asking about candidates.
        var question = PendingQuestion();
        bool relative = question != null &&
            System.Text.RegularExpressions.Regex.IsMatch(normalized,
                @"^(?:左边|右边|上面|下面)(?:的)?(?:那个|那堆|那只)(?:箱子|宝箱|材料箱|矿石箱)?(?:[，,\s]|$)");
        bool shortAnswer = natural && question?.goal.Intent is { } waiting &&
            IsSpokenAnswer(waiting, normalized);
        if (!confirm && !supplement && !relative && !shortAnswer) return null;
        if ((confirm ? pendingModel : question) is not { goal.Intent: { } intent } pending || !MatchesPending(pending) ||
            !CanOrderChest(sender, actor)) return false;

        if (confirm)
        {
            if (text != "确认 " + pending.goal.id[..8])
            {
                reply = "[TPA] 请按当前提议中的确认编号回复。";
                return false;
            }
            return CompleteIntent(pending, sender, actor, selection, out reply);
        }
        string answer = supplement ? text[2..].Trim() : text;
        if (!intent.WaitingForAnswer || intent.Round >= IntentMaxAnswers || answer.Length == 0) return false;
        if (MultiplayerLocalGoals.BlocksWrite(answer, MultiplayerLocalGoals.Normalize(answer)))
        {
            reply = "[TPA] 没有执行。原问题仍保留。" + intent.Question;
            return false;
        }
        // A valid answer supersedes the intervening interpretation, preserving the original deadline.
        if (!ReferenceEquals(pending, pendingModel))
        {
            RestoreOrClearPending(pendingModel!.goal.Intent!);
            if (!ReferenceEquals(pending, pendingModel)) return false;
        }
        if (intent.LocalWood)
        {
            var count = WoodAnswer.Match(MultiplayerLocalGoals.Normalize(answer));
            int quantity = WoodCollectionPolicy.ParseQuantity(count.Groups["n"].Value);
            if (quantity is < 1 or > WoodCollectionPolicy.MaxQuantity)
            {
                reply = "[TPA] 未识别有效的采木数量。";
                return RetryLocalAnswer(intent, answer, ref reply, intent.Question);
            }
            return QueueGoalWithSelection(sender, $"收集{quantity}个木材", selection, out reply, automatic: true);
        }
        if (intent.LocalTransfer != null || intent.LocalSort)
            return AnswerLocalChest(pending, intent, sender, actor, answer, out reply);
        if (intent.AssistQuestion != null)
        {
            string option = GrantAnswer(MultiplayerLocalGoals.Normalize(answer));
            if (option.Length == 0) reply = "[TPA] " + GrantHelp;
            else if (ConfigureAssistance(sender, text, "自主授权 " + option, actor, out reply) == true) return true;
            return RetryLocalAnswer(intent, answer, ref reply, "可改选其他授权项。");
        }
        if (intent.LocalSurvey != null || intent.LocalCraftBase != null)
        {
            bool accepted = intent.LocalSurvey != null
                ? AnswerSurvey(intent, sender, actor, answer, out reply)
                : AnswerLocalCraftSource(intent, sender, actor, answer, out reply);
            // A duplicate of a running order reports progress without starting a new goal.
            if (accepted && ReferenceEquals(pendingModel, pending)) ClearPending();
            return accepted;
        }
        intent.Answers.Add(answer);
        intent.Claimed = false;
        intent.WaitingForAnswer = false;
        reply = "[TPA] 已收到补充，正在核对目标。";
        return true;
    }

    private bool CompleteIntent(PendingModel pending, int sender, Player actor, IntentSelection selection, out string reply)
    {
        reply = "[TPA] 这项提议已失效。请查看当前任务。";
        if (!MatchesPending(pending) || !CanOrderChest(sender, actor) ||
            pending.goal.Intent is not { Offer: { } offer } intent) return false;
        ClearPending();
        if (offer.NeedsSelection && (!selection.SameAs(intent.Selection) || !ValidateIntentSelection(sender, selection).SameAs(selection)))
        {
            reply = "[TPA] 施工标记或选区已变化，请重新下令。";
            return false;
        }
        if (SafetyOwnsInputs)
        {
            reply = "[TPA] AI 正在避险或使用物品，请在安全时重新下令。";
            return false;
        }
        (bool accepted, reply) = offer.Execute();
        return accepted;
    }

    private string DescribeOffer(Goal goal, IntentOffer offer)
    {
        Probe.SendConfirmation(goal.id);
        string confirm = goal.Intent!.Automatic ? "回复「确认」或点面板的确认按钮" : $"回复「确认 {goal.id[..8]}」";
        return $"[TPA] 提议：{offer.Description}。{confirm}后执行。";
    }

    internal bool IntentReady(string host) => pendingModel is { goal.Intent: { } intent } pending &&
        pending.goal.hostSession == host && MatchesPending(pending) &&
        !intent.Claimed && !intent.WaitingForAnswer && intent.Offer == null;

    internal object DispatchIntent(Request request, string command, JsonElement root)
    {
#if TPA_LIVE
        if (command=="intent-result") LiveTest.IncomingIntent();
#endif
        if (pendingModel is not { goal.Intent: { } intent, goal.hostSession.Length: > 0 } pending ||
            !MatchesPending(pending) || request.hostSession != pending.goal.hostSession || Demo.Actor is not { } actor)
            return SkillDenied(request, "authorization_lost", "口语目标已失效。");
        Goal goal = pending.goal;
        if (command == "intent-poll")
        {
            if (intent.Claimed || intent.WaitingForAnswer || intent.Offer != null)
                return SkillDenied(request, "no_intent", "当前没有可领取的口语目标。");
            intent.Claimed = true;
            if (intent.Round == 0)
            {
                intent.Chests = WorldChest.Nearby(actor).Take(17).ToArray();
                intent.ChestNames = intent.Chests.Select(c => c.Name).ToArray();
                intent.Npcs = WorldNpcShop.Nearby(actor).Take(12).ToArray();
                intent.ChoiceOrigin = actor.Center.ToTileCoordinates();
                intent.Drops = MultiplayerPickup.NearbySlots(actor).Take(12).Select(slot =>
                {
                    Item item = Main.item[slot];
                    return (new ObservedDrop(slot, item, item.type, Main.GameUpdateCount + DropReferenceTicks), item.stack);
                }).ToArray();
                intent.Enemies = Main.npc.Where(n => n is { active: true, life: > 0 } &&
                    (LocalCombat.IsHostile(n) || n.type == NPCID.TargetDummy) && actor.WithinRange(n.Center, LocalCombat.ObservationRange))
                    .OrderBy(n => Vector2.DistanceSquared(n.Center, actor.Center)).Take(12)
                    .Select(CombatTarget.Capture).ToArray();
            }
            return new
            {
                request.id, ok = true, accepted = true,
                intent = new
                {
                    goal.id, goal.text, automatic = intent.Automatic, round = intent.Round, answers = intent.Answers.ToArray(), lastQuestion = intent.Question,
                    skills = IntentSkills.Where(s => Demo.Role.AllowCombat || s.Id is not ("attack" or "summon_boss_or_event"))
                        .Select(s => new { id = s.Id, description = s.Description,
                            parameters = s.Parameters.Select(p => p.Describe()).ToArray() }).ToArray(),
                    facts = new
                    {
                        growth = new
                        {
                            stage = GrowthAdvisor.Stage, world = GrowthAdvisor.World(), routes = GrowthAdvisor.Routes(),
                            life = actor.statLife, maxLife = actor.statLifeMax2, mana = actor.statMana, maxMana = actor.statManaMax2,
                            armor = actor.armor.Take(10).Select(i => i.type).ToArray(), arrows = GrowthAdvisor.Arrows(actor),
                            pick = GrowthAdvisor.Pick(actor), defense = (int)actor.statDefense,
                            advice = GrowthAdvisor.Advice(actor, Demo.Role.AllowCombat && !HoldFire)
                        },
                        role = new
                        {
                            mode = Demo.Role.ModeKey,
                            label = Demo.Role.DisplayName,
                            allowCombat = Demo.Role.AllowCombat,
                            countInDifficultyScaling = Demo.Role.CountInDifficultyScaling
                        },
                        drops = intent.Drops.Select((d, i) => new { choice = i + 1, item = d.Drop.Type,
                            description = MultiplayerPickup.DescribeDrop(actor, d.Drop.Instance) }).ToArray(),
                        chests = IntentChestChoices(intent),
                        npcs = intent.Npcs.Select((n, i) => new { choice = i + 1, name = n.DisplayName, typeName = n.TypeName,
                            hasShop = n.HasShop, dx = n.Tile.X - intent.ChoiceOrigin.X, dy = n.Tile.Y - intent.ChoiceOrigin.Y }).ToArray(),
                        enemies = intent.Enemies.Select((e, i) => new { choice = i + 1, name = e.Npc.FullName,
                            dx = (e.Npc.Center.X - actor.Center.X) / 16, dy = (e.Npc.Center.Y - actor.Center.Y) / 16 }).ToArray(),
                        inventory = actor.inventory.Take(WorldChest.InventorySlots).Where(WorldChest.Available)
                            .GroupBy(item => item.type).Select(g => new { item = g.Key, name = g.First().Name, count = g.Sum(i => i.stack) }),
                        coins = WorldNpcShop.FormatCoins(WorldNpcShop.CountCoins(actor)),
                        containers = actor.inventory.Take(WorldChest.InventorySlots)
                            .Where(i => WorldChest.Available(i) && NativeContainer.IsStandardContainer(i))
                            .GroupBy(i => i.type).Select(g => new { item = g.Key, name = g.First().Name, count = g.Sum(i => i.stack) }).ToArray(),
                        teleports = actor.inventory.Take(WorldChest.InventorySlots)
                            .Where(i => WorldChest.Available(i) && (NativeSurvival.IsTeleportItem(i.type) ||
                                NativeSurvival.IsShellphone(i.type) || i.type == ItemID.WormholePotion))
                            .GroupBy(i => i.type).Select(g => new { item = g.Key, name = g.First().Name, count = g.Sum(i => i.stack) }).ToArray(),
                        fishing = DescribeFishingFact(actor),
                        summons = DescribeSummonFacts(actor),
                        wiring = NativeWiring.DescribeStatus(actor),
                        liquids = NativeLiquid.DescribeStatus(actor),
                        recentGear = Demo.RecentCraftedGear(actor, goal.controllerToken)?.AffixName(),
                        mark = intent.Selection.Mark is { } mark ? new { mark.X, mark.Y } : null,
                        area = intent.Selection.Area is { } box ? new { box.X, box.Y, box.Width, box.Height } : null,
                        waypoints = intent.Selection.Points.Select(p => new { p.X, p.Y }).ToArray()
                    }
                }
            };
        }

        if (!intent.Claimed || intent.WaitingForAnswer || intent.Offer != null || request.goalId != goal.id ||
            !root.TryGetProperty("round", out var round) || round.ValueKind != JsonValueKind.Number ||
            !round.TryGetInt32(out int index) || index != intent.Round)
            return SkillDenied(request, "stale_intent", "口语请求已变化。");
        string state = IntentText(root, "outcome");
#if TPA_LIVE
        LiveTest.Intent(state, IntentText(root, "skill"));
#endif
        string reply;
        if (state == "propose" &&
            Array.Find(IntentSkills, s => s.Id == IntentText(root, "skill")) is { } skill &&
            root.TryGetProperty("arguments", out var args) && ValidateParameters(skill.Parameters, args))
        {
            intent.Offer = PrepareIntent(skill.Id, goal, intent, actor, Probe.ControllerSlot, args, out reply);
            if (intent.Offer is { } offer)
            {
                if (MayAnswerModelInquiry(intent, skill.Id))
                {
                    RestoreOrClearPending(intent);
                    (_, reply) = offer.Execute();
                }
                else
                {
                    intent.PreviousPending = null;
                    reply = DescribeOffer(goal, offer);
                }
            }
            else
                reply = ClarifyIntent(intent, reply);
        }
        else if (state == "clarify")
        {
            reply = ClarifyIntent(intent, IntentQuestion(IntentText(root, "reason"), intent));
        }
        else if (state == "chat" && intent.Automatic)
        {
            RestoreOrClearPending(intent);
            reply = ModContent.GetInstance<MultiplayerAgentBridge>().QueueConversation(
                Probe.ControllerSlot, goal.text, recordPlayer: false);
        }
        else
        {
            RestoreOrClearPending(intent);
            reply = state == "no_action"
                ? (intent.Automatic ? "这句话没有明确可执行的目标，可以继续聊天，或直接说明操作、对象和数量。" : "这句话没有明确可执行的目标，聊天可使用队友聊天或 /tpamp chat。")
                : "暂时无法理解这条目标，请明确指定操作、对象和数量。";
        }
        Probe.NotifyController(reply.StartsWith("[TPA]", StringComparison.Ordinal) ? reply : $"[TPA] {reply}");
        return new { request.id, ok = true, accepted = true };
    }

    private string ClarifyIntent(IntentRun intent, string question)
    {
        // The host has classified a new task. Only chat/no-action may restore an older offer.
        if (intent.PreviousPending?.goal.Intent?.Offer != null) Probe.SendConfirmation("");
        intent.PreviousPending = null;
        if (intent.Round >= IntentMaxAnswers)
        {
            ClearPending();
            return "本次澄清已到上限，未执行。请重新下达完整目标。";
        }
        intent.WaitingForAnswer = true;
        intent.Question = question;
        string q = question.EndsWith('？') || question.EndsWith('。') ? question : question + "。";
        return intent.Automatic ? $"{q}直接回复即可，也可以说「算了」。" :
            $"{q}请用目标入口回复「补充 …」，或用「取消任务」结束。";
    }

    private static string IntentQuestion(string reason, IntentRun intent) => reason switch
    {
        "chest_quantity" => IntentQuestion("chest", intent) + "。还需要多少？可以一起回答。",
        "chest" when intent.Chests.Length == 0 => "附近看不到普通宝箱，请先让我靠近。",
        "chest" => "你指哪个普通宝箱？" + string.Join("；", IntentChestChoices(intent)
            .Select(c => c.Description)),
        "npc" => intent.Npcs.Length == 0
            ? "附近没有可见的友好 NPC，请靠近目标 NPC 后再试。"
            : "你指哪位 NPC？" + string.Join("；", intent.Npcs.Select((n, i) =>
                $"第{i + 1}位「{n.DisplayName}」（{(n.HasShop ? "有商店" : "无商店")}）")),
        "quantity" => "请告诉我准确数量。",
        "source" => "请指定材料来源及可用范围，例如一个材料箱或 AI 背包。",
        "selection" => "请先用施工魔杖完成标记或选区，然后重新下达施工目标。",
        "target" => "请描述要操作的对象、名称和相对位置。",
        _ => "请明确要执行的操作、对象和数量。"
    };

    private sealed record IntentChestChoice(int Choice, string Description, int X, int Y, int Dx, int Dy);
    private static IntentChestChoice[] IntentChestChoices(IntentRun intent)
    {
        Point feet = intent.ChoiceOrigin;
        return intent.Chests.Select((chest, index) =>
        {
            int dx = chest.Tile.X - feet.X, dy = chest.Tile.Y - feet.Y;
            string side = dx < 0 ? $"左{Math.Abs(dx)}格" : dx > 0 ? $"右{dx}格" : "正对";
            string name = intent.ChestNames.Length > index ? intent.ChestNames[index] : chest.Name;
            string label = $"第{index + 1}个「{name}」（{side}）";
            return new IntentChestChoice(index + 1, label, chest.Tile.X, chest.Tile.Y, dx, dy);
        }).ToArray();
    }

    private static string IntentText(JsonElement obj, string key) =>
        obj.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
}
