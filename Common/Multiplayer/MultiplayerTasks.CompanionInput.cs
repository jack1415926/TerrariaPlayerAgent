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
        $@"^(?:请你?|麻烦你?|你)?\s*(?:去)?(?:帮我\s*)?(?:去)?(?:砍|收集|采集|弄)\s*(?:(?<count>{WoodCollectionPolicy.QuantityPattern})\s*(?:个|块|份)?|一点|一些|点|些)?\s*(?:木材|木头)吧?$");
    private static readonly Regex SpokenTake = new(
        $@"^(?:请\s*)?(?:帮我\s*)?(?<again>再\s*)?(?:拿|取)(?:出)?\s*(?<count>{WoodCollectionPolicy.QuantityPattern})\s*(?:个|块|件|份|瓶|支|把|根|颗|枚)\s*(?<item>[^，,；;。！？!?]+)$");
    private static readonly Regex SpokenFill = new(
        @"^(?:请\s*)?(?:帮我\s*)?(?:把(?:刚才)?(?:框起来|框好|选中)的(?:地方|区域|选区)|在选区(?:里|内))\s*(?:铺上|铺满|铺设)\s*(?<item>[^，,；;。！？!?]+)$");
    private static readonly Regex RelativeChest = new(@"^(?<side>左|右)(?:边|手边)(?:的)?(?:那个|的)?(?:箱子|宝箱|材料箱|矿石箱)?$");
    private static readonly Regex SpokenSortChest = new(
        @"^(?:请(?:你)?)?(?:帮我)?(?:把(?:这|那)(?:个|只)?(?:箱子|宝箱)整理(?:一下)?|整理(?:一下)?(?:这|那)(?:个|只)?(?:箱子|宝箱))$");

    internal void QueueCompanionMessage(int sender, string text, IntentSelection selection, string token)
    {
        if (!ActionsEnabled || Main.netMode != NetmodeID.Server || !Probe.CanControl(sender) ||
            Demo.Actor is not { } actor || !NativeCombat.IsAuthoritativeActor(actor)) return;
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
        var control = CompanionInput.ParseControl(text, out string line);
        if (RouteControl(control, text, line, sender, actor, selection, token) is string result) return result;

        string normalized = CompanionInput.NormalizeQuery(line);
        if (DescribeConversation(normalized, actor) is string status) return status;
        if (QueuePriorityRequest(sender, text, normalized, actor, out string priority) != null) return priority;
        if (ReadCompanionQuery(sender, text, normalized, actor, out var craft) is string read) return read;
        if (CompanionInput.IsSocial(normalized))
            return ModContent.GetInstance<MultiplayerAgentBridge>().QueueConversation(sender, text, recordPlayer: false);
        string movement = CompanionInput.NormalizeMovement(normalized);
        // Only the advertised bare answer competes with a movement order. 跟随我 remains immediate.
        bool grantFollow = normalized == "跟随" &&
            PendingQuestion()?.goal.Intent?.AssistQuestion == "";
        if ((grantFollow || movement == normalized && MultiplayerLocalGoals.Parse(normalized) == null) &&
            HandleIntentAnswer(sender, text, normalized, actor, selection, out string answer, natural: true) is not null)
            return answer;

        // Questions and quoted/negative expressions can use the existing read-only chat path.
        if (MultiplayerLocalGoals.BlocksWrite(text, normalized) && !IsOpenContainerOrder(text, normalized))
            return ModContent.GetInstance<MultiplayerAgentBridge>().QueueConversation(sender, text, recordPlayer: false);

        return RouteDirectOrder(sender, text, normalized, movement, actor, selection)
            ?? RouteStorageOrder(sender, text, normalized, actor, selection)
            ?? RouteConstructionOrder(sender, text, normalized, actor, selection)
            ?? RouteCraftTradeAndWorldOrder(sender, text, normalized, actor, selection, craft)
            ?? InterpretCompanionMessage(sender, text, actor, selection);
    }

    private string? RouteControl(CompanionInput.Control control, string text, string normalized,
        int sender, Player actor, IntentSelection selection, string token)
    {
        if (control == CompanionInput.Control.None) return null;
        if (control == CompanionInput.Control.Confirm)
        {
            var proposal = ActivePendingOffer();
            if (proposal == null && token.Length == 0 && !normalized.StartsWith("确认", StringComparison.Ordinal))
                return null;
            if (proposal == null) return "[TPA] 这项提议已失效。请查看当前任务。";
            if (token != proposal.goal.id) return "[TPA] 本次确认已失效，当前提议仍待确认。";
            CompleteIntent(proposal, sender, actor, selection, out string confirmation);
            return confirmation;
        }
        if (MultiplayerLocalGoals.BlocksWrite(text, "停止")) return null;
        if (control != CompanionInput.Control.Stop)
        {
            // A stale refusal must never stop newer work.
            var offer = ActivePendingOffer();
            if (token.Length > 0 || offer != null)
            {
                if (offer == null || token != offer.goal.id || !MatchesPending(offer))
                    return "[TPA] 未匹配当前提议，未取消任何任务。";
                ClearPending();
                return "[TPA] 已取消提议。";
            }
            if (control == CompanionInput.Control.RejectOffer)
                return "[TPA] 当前没有可取消的提议。";
            if (PendingQuestion() != null)
            {
                ClearPending();
                return "[TPA] 已取消本次询问。";
            }
        }
        StopFromPlayer();
        return StopMessage;
    }

    private string? DescribeConversation(string normalized, Player actor)
    {
        if (normalized is "进度" or "进度怎么样" or "做到哪了" or "做到哪一步了" or "现在做到哪了" or "还差多少" or "做好了吗" ||
            Regex.IsMatch(normalized, @"^(?:你)?(?:怎么|为什么)?还没(?:弄好|做好|做完|完成|搞定)(?:吗|呢|啊)?$"))
            return $"[TPA] {DescribeActivity()}";
        if (normalized is "你先忙你的" or "先忙你的" or "你忙你的" or "你先忙你的吧" or "继续忙你的")
            return $"[TPA] 好，保持原来的安排。{Activity}。";
        if (normalized is "上次结果" or "刚才的结果" or "刚才做完了吗" or "刚才为什么失败" or "为什么没做完")
            return lastResult != null && lastResultController == Probe.ControllerToken
                ? $"[TPA] 上次记录：{lastResult}" : "[TPA] 还没有可核对的结果。";
        if (normalized is "你在等什么" or "还要我说什么" or "还缺什么信息" or "刚才问什么" or "要确认什么")
            return "[TPA] " + DescribePendingQuestion();
        if (normalized is "你还剩多少血" or "你还有多少血" or "你剩多少血" or "你现在在做什么" or "你现在怎么样" or "状态")
            return $"[TPA] 生命 {actor.statLife}/{actor.statLifeMax2}（{Demo.Role.DisplayName}）。{DescribeActivity()}。";
        return null;
    }

    private string? ReadCompanionQuery(int sender, string text, string normalized, Player actor,
        out CraftingRequest? craft)
    {
        craft = null;
        if (normalized == "探索记忆") return FacilityMemory.Current.Exploration.Describe();
        if (TryAnswerRoleQuery(text, normalized, actor, out string roleReply))
            return roleReply;
        if (normalized is "背包" or "查看背包" or "看看背包" or "你背包里有什么" or "你的背包里有什么")
        {
            MultiplayerInventory.TryHandle("查看背包", actor, Main.player[sender], Demo, StopGoal, out string inventory);
            return inventory;
        }
        if (IsGearQuery(normalized))
        {
            if (QueueSurvival(text, normalized, sender, actor, out string gearReply) is not null) return gearReply;
        }
        if (IsFacilityQuery(normalized))
        {
            if (QueueAutonomous(text, normalized, sender, actor, out string autoRead) is not null) return autoRead;
        }
        if (IsWarehouseQuery(normalized))
        {
            if (QueueWarehouse(text, normalized, sender, actor, out string whRead) is not null) return whRead;
        }
        if (normalized == "附近掉落物") return MultiplayerPickup.DescribeNearby(actor);
        if (MultiplayerInventory.IsCountQuery(normalized) &&
            MultiplayerInventory.TryHandle(normalized, actor, Main.player[sender], Demo, StopGoal, out string counted))
            return counted;
        if (IsMagicInquiry(normalized) && QueueMagic(text, normalized, sender, actor, out string magic) is not null)
            return magic;
        if (IsWorkProgress(normalized)) return DescribeWorkProgress(normalized, sender, actor);
        if (CraftingRequest.TryParsePlayer(normalized, out var queryRecipe, out bool queryDelegated, out string queryErr) &&
            !queryDelegated && (queryRecipe == null || queryRecipe.Action == CraftingRequest.Query))
        {
            if (queryRecipe != null)
                return RegisteredRecipes.Describe(RegisteredRecipes.Query(actor, queryRecipe.ItemType));
            if (normalized.Contains("配方") || normalized.EndsWith("怎么做", StringComparison.Ordinal) ||
                normalized.EndsWith("需要什么材料", StringComparison.Ordinal))
                return queryErr;
        }
        if (!queryDelegated && queryRecipe is { Action: CraftingRequest.Craft, Quantity: not null }) craft = queryRecipe;
        if (CanOrderChest(sender, actor) && (IsChestRead(normalized) || IsChestListQuery(normalized)))
        {
            if (QueueNaturalChest(text, normalized, sender, actor, out string read, out _) is not null) return read;
        }
        if (IsReadOnlyNpcQuery(normalized))
        {
            if (QueueNpcShop(text, normalized, sender, actor, out string npcRead, out _) is not null) return npcRead;
        }
        if (FishingPolicy.IsAnglerQuestQuery(normalized))
            return FishingInspector.DescribeAnglerQuest(actor);
        if (FishingPolicy.IsFishingQuery(normalized))
            return FishingInspector.DescribeStatus(actor);
        if (SummonPolicy.IsSummonQuery(normalized))
        {
            SummonRequest? sq = SummonPolicy.TryParse(text, normalized, out _);
            return NativeSummon.DescribeInventoryAndStatus(actor, Demo.Role.AllowCombat, HoldFire, sq?.TargetText);
        }
        if (WiringPolicy.IsWiringQuery(normalized))
            return NativeWiring.DescribeStatus(actor);
        if (WiringPolicy.IsLiquidQuery(normalized))
            return NativeLiquid.DescribeStatus(actor);
        if (CompanionWorldQuery.Classify(normalized) is var worldQuery && worldQuery != WorldSituationQueryKind.None)
            return ModContent.GetInstance<AmbientReactions>().DescribeWorldSituation(actor, worldQuery);
        return null;
    }

    private string? RouteDirectOrder(int sender, string text, string normalized, string movement,
        Player actor, IntentSelection selection)
    {
        if (QueueBackpack(text, normalized, sender, actor, out string packReply) != null) return packReply;
        if (QueueExploration(text, normalized, sender, actor, out string survey) != null) return survey;
        if (Regex.IsMatch(normalized, @"^(?:请)?(?:帮我)?(?:战前准备|准备(?:一下)?(?:今晚)?(?:打\s*(?:boss|首领)\s*(?:所需的?|的)?(?:装备和补给|物资|东西)|建房(?:需要的)?(?:木材、墙壁和家具|材料)|物资))$", RegexOptions.IgnoreCase))
            return AskLocalCraftSource(actor, text, "准备", "");

        bool directCombat = CompanionRoleQuery.IsDirectCombatOrder(text, normalized);
        if (!Demo.Role.AllowCombat && directCombat)
            return CompanionRoleQuery.LogisticsCombatDeniedReply;

        string command = normalized switch
        {
            "别打了" or "先别打" or "不要攻击" or "别攻击" => "停手",
            "可以打了" or "继续战斗" or "恢复战斗" or "恢复攻击" => "允许攻击",
            _ => movement
        };
        if (SpokenWood.Match(command) is { Success: true } wood)
        {
            if (!CanOrderChest(sender, actor)) return "[TPA] 请在你和队友都存活时下令。";
            if (WoodCollection.AxeSlot(actor) < 0) return "[TPA] 背包没有可用斧头，未开始采木。";
            if (!wood.Groups["count"].Success)
            {
                var question = LocalIntentGoal(text, default, actor, null);
                question.Intent!.LocalWood = true;
                question.Intent.Question = $"要我砍树收集多少木材？请回复 1–{WoodCollectionPolicy.MaxQuantity} 的数量，例如「十块」。";
                question.Intent.WaitingForAnswer = true;
                SubmitModelGoal(question, null, out _);
                return "[TPA] " + question.Intent.Question;
            }
            command = $"收集{wood.Groups["count"].Value}个木材";
            if (WoodCollectionPolicy.Parse(command) == 0)
                return $"[TPA] 每次可收集 1–{WoodCollectionPolicy.MaxQuantity} 个木材，未开始采木。";
        }

        if (MultiplayerLocalGoals.Parse(command) != null || MultiplayerLocalGoals.IsCeaseFire(command) || TimedMovement.IsMatch(command) ||
            command is "解除召唤" or "解除战斗召唤物" ||
            PickupAnswer.IsMatch(command) && pickupChoice != null ||
            MultiplayerPickup.IsOrder(command) || WoodCollectionPolicy.Parse(command) is > 0 ||
            CanOrderChest(sender, actor) &&
                SurfaceMining.Parse(command, actor.Bottom.ToTileCoordinates()) is { ItemType: > ItemID.None })
        {
            QueueGoalWithSelection(sender, command, selection, out string local, automatic: true);
            return local;
        }
        if (!CanOrderChest(sender, actor)) return "[TPA] 请在你和队友都存活时下令。";

        if (IsHarvestContinuation(normalized) ||
            directCombat && IsSingleCombatInstruction(normalized) ||
            normalized.StartsWith("捕捉", StringComparison.Ordinal) || normalized == "停止施工" ||
            CraftAndEquip.TryParse(text, out _) || NaturalCraftPlan.IsMatch(normalized))
        {
            QueueLocalGoal(sender, text, normalized, actor, out string localReply, out _, selection: selection);
            return localReply;
        }
        if (MultiplayerInventory.IsDelivery(normalized) &&
            MultiplayerInventory.TryHandle(normalized, actor, Main.player[sender], Demo, StopKeepingFollow, out string delivery))
            return delivery;

        return null;
    }

    private string? RouteStorageOrder(int sender, string text, string normalized, Player actor, IntentSelection selection)
    {
        if (normalized.StartsWith("自主制作", StringComparison.Ordinal) || normalized.StartsWith("补给 ", StringComparison.Ordinal) ||
            normalized.StartsWith("授权从", StringComparison.Ordinal) || normalized is "撤销共享授权" or "share revoke")
        {
            string task = normalized;
            if (normalized.StartsWith("自主制作", StringComparison.Ordinal) && normalized.Contains("标记处"))
            {
                if (ValidateIntentSelection(sender, selection).Mark is not { } bench)
                    return "[TPA] 请先用施工魔杖标记工作台位置。";
                task = normalized.Replace("标记处", $" {bench.X} {bench.Y} ", StringComparison.Ordinal);
            }
            if (QueueAutonomous(text, task, sender, actor, out string shareReply) is not null) return shareReply;
        }
        if (normalized.StartsWith("从魔法存储", StringComparison.Ordinal) || normalized.StartsWith("魔法存储 ", StringComparison.Ordinal) ||
            normalized.StartsWith("把", StringComparison.Ordinal) && normalized.EndsWith("存入魔法存储", StringComparison.Ordinal))
        {
            if (QueueMagic(text, normalized, sender, actor, out string storageReply, companionMessage: true) is not null)
                return storageReply;
        }

        if (TakeWithoutQuantity.Match(normalized) is { Success: true } partial &&
            CraftingRequest.ResolveItem(UnquoteChestName(partial.Groups["item"].Value)) is [int partialType])
        {
            string source = UnquoteChestName(partial.Groups["chest"].Value);
            WorldChest[] candidates = WorldChest.Nearby(actor).Where(box =>
                source is "" or "宝箱" or "箱子" || source.Equals(box.Name, StringComparison.OrdinalIgnoreCase)).Take(17).ToArray();
            if (source != "" && candidates.Length == 0) return $"[TPA] 附近没有看见「{source}」，请让我靠近或核对箱名。";
            return AskLocalChest(actor, text, (partialType, null, true), candidates);
        }

        Match transfer = MatchChestTransfer(normalized, out bool taking);
        if (transfer.Success &&
            CraftingRequest.ResolveItem(UnquoteChestName(transfer.Groups["item"].Value)) is [int item] &&
            WoodCollectionPolicy.ParseQuantity(transfer.Groups["count"].Value) is > 0 and <= 9999 and int amount)
        {
            string name = UnquoteChestName(transfer.Groups["chest"].Value);
            WorldChest[] boxes = WorldChest.Nearby(actor).Where(chest =>
                name is "箱子" or "宝箱" || string.Equals(chest.Name, name, StringComparison.OrdinalIgnoreCase)).Take(17).ToArray();
            if (boxes.Length == 1)
                return StartCompanionTransfer(boxes[0], taking, item, amount, transfer.Groups["again"].Success);
            if (boxes.Length > 1) return AskLocalChest(actor, text, (item, amount, taking), boxes);
            if (name.Contains('箱')) return $"[TPA] 附近没有看见「{name}」，请让我靠近或核对箱名。";
        }
        if (SpokenTake.Match(normalized) is { Success: true } take &&
            CraftingRequest.ResolveItem(take.Groups["item"].Value.Trim()) is [int type] &&
            WoodCollectionPolicy.ParseQuantity(take.Groups["count"].Value) is > 0 and <= 9999 and int count)
        {
            WorldChest[] boxes = WorldChest.Nearby(actor).Take(17).ToArray();
            return boxes.Length == 1
                ? StartCompanionTransfer(boxes[0], true, type, count, take.Groups["again"].Success)
                : AskLocalChest(actor, text, (type, count, true), boxes);
        }

        string StartCompanionTransfer(WorldChest box, bool takeItem, int itemType, int quantity, bool again)
        {
            if (IsRepeatedTransfer(normalized, again)) return lastNaturalChest.Reply!;
            if (pendingModel?.goal.Intent != null) ClearPending();
            if (SafetyOwnsInputs) return "[TPA] 队友正在避险或使用物品，请稍后重新下令。";
            if (!box.IsNearby(actor) || box.Locked || box.Busy) return "[TPA] 宝箱已变化、上锁或正在使用。";
            return StartChestOrder(text, actor, box, takeItem ? "take" : "put", itemType, quantity, naturalRequest: normalized);
        }

        if (SpokenSortChest.IsMatch(normalized))
        {
            WorldChest[] boxes = WorldChest.Nearby(actor).Take(17).ToArray();
            return boxes.Length == 1
                ? SortOneChest(text, actor, boxes[0])
                : AskLocalChest(actor, text, transfer: null, boxes);
        }
        if (QueueWarehouse(text, normalized, sender, actor, out string warehouseReply, companionMessage: true) is not null)
            return warehouseReply;
        return null;
    }

    private string? RouteConstructionOrder(int sender, string text, string normalized, Player actor, IntentSelection selection)
    {
        if (SpokenFill.Match(normalized) is { Success: true } fill)
            return PrepareLocalOffer(sender, actor, text, selection, "fill_selection", new { item = fill.Groups["item"].Value.Trim() });
        if (normalized.Contains("标记处", StringComparison.Ordinal) && !normalized.StartsWith("build ", StringComparison.Ordinal))
        {
            IntentSelection valid = ValidateIntentSelection(sender, selection);
            Point mark = valid.Mark ?? default;
            string marked = normalized.Replace("标记处", $" {mark.X} {mark.Y} ", StringComparison.Ordinal);
            if (ConstructionRequest.TryParse(marked, out var request, out string failure))
            {
                if (valid.Mark == null) return "[TPA] 请先携带施工魔杖并标记目标。";
                if (request == null || request.Target != mark) return failure;
                if (request.Action == ConstructionAction.PlaceTile &&
                    ContentSamples.ItemsByType.TryGetValue(request.ItemType, out var material) && material.createWall > 0)
                    request = request with { Action = ConstructionAction.PlaceWall };
                if (SafetyOwnsInputs) return "[TPA] 队友正在避险或使用物品，请稍后重新下令。";
                if (request.Action is ConstructionAction.RemoveTile or ConstructionAction.RemoveWall)
                {
                    var preview = ConstructionOrder.Prepare("", actor, request, constructionReadyAt, out string? reason);
                    if (preview == null) return $"[TPA] {reason}";
                    return PrepareDirectOffer(sender, actor, text, valid, $"在 ({mark.X}, {mark.Y}) 拆除{request.TargetKind}", () =>
                    {
                        if (!preview.TargetUnchanged) return (false, "[TPA] 施工目标已变化，请重新下令。");
                        bool ok = QueueConstruction(text, sender, actor, request, out string r);
                        return (ok, r);
                    }, needsSelection: true);
                }
                QueueConstruction(text, sender, actor, request, out string result);
                return result;
            }
        }
        if (ConstructionArea.TryReadSelectionAction(normalized, out string selAction))
        {
            IntentSelection validSel = ValidateIntentSelection(sender, selection);
            if (validSel.Area is not { } selArea)
                return "[TPA] 请先用施工魔杖框选施工区域。";
            string selCmd = ConstructionArea.SelectionCommand(selArea, selAction);
            if (ConstructionArea.TryParse(selCmd, out _, out _))
            {
                if (selCmd.StartsWith("施工选区 ", StringComparison.Ordinal))
                {
                    if (SafetyOwnsInputs) return "[TPA] 队友正在避险或使用物品，请稍后重新下令。";
                    QueueConstructionArea(selCmd, sender, actor, out string place);
                    return place;
                }
                return PrepareDirectOffer(sender, actor, text, validSel,
                    $"在选区 ({selArea.X}, {selArea.Y}) {selArea.Width}×{selArea.Height} 执行「{selAction}」", () =>
                    {
                        bool ok = QueueBuilding(selCmd, selCmd, sender, actor, out string r);
                        return (ok, r);
                    }, needsSelection: true);
            }
        }
        return null;
    }

    private string? RouteCraftTradeAndWorldOrder(int sender, string text, string normalized, Player actor,
        IntentSelection selection, CraftingRequest? craft)
    {
        if (QueueCraftBatch(text, normalized, sender, actor, out string batch, companionMessage: true) is not null)
            return batch;
        if (craft != null)
        {
            if (pendingModel?.goal.Intent != null) ClearPending();
            if (SafetyOwnsInputs) return "[TPA] 队友正在避险或使用物品，请稍后重新下令。";
            QueueLocalGoal(sender, text, normalized, actor, out string craftReply, out _, parsedCraft: craft);
            return craftReply;
        }

        if (QueueTradeOrContainer(sender, text, normalized, actor, true, out string trade, out _) != null)
            return trade;
        if (normalized is "回家" or "回城" or "传回家" or "传回出生点")
        {
            int recallType = FindSafeRecallItem(actor);
            if (recallType <= ItemID.None)
                return "[TPA] 普通背包里没有可用的魔镜、冰镜、手机、贝壳电话或回忆药水。";
            QueueSurvival(text, $"use {recallType}", sender, actor, out string recall);
            return recall;
        }

        if (QueueWorldAction(sender, text, normalized, actor, selection, out string world, out _) != null)
            return world;

        // Survival quick heal & direct equipment / consumable / mount / pet commands sharing QueueSurvival.
        if (normalized is "喝血药" or "回血" or "补血" or "喝药" or "喝治疗药水" or "治疗一下")
            return TryQuickHealCommand(sender, actor);
        if (QueueSurvival(text, CompanionInput.NormalizeSurvival(normalized), sender, actor, out string survivalReply, companionMessage: true) is not null)
            return survivalReply;

        return null;
    }

    private string InterpretCompanionMessage(int sender, string text, Player actor, IntentSelection selection)
    {
        string fallback = "[TPA] 我没听懂。请说明要做什么、对谁或哪个物品操作。";
        PendingModel? preserved = pendingModel is { goal.Intent: { } activeIntent } current &&
            (activeIntent.Offer != null || activeIntent.WaitingForAnswer) && MatchesPending(current)
            ? current : pendingModel?.goal.Intent?.PreviousPending is { } prev && MatchesPending(prev) ? prev : null;
        if (!QueueIntent(sender, text, actor, selection, fallback, out string proposalReply, automatic: true,
            preservePending: preserved))
            return preserved != null ? "[TPA] 原请求仍保留。" + DescribePendingQuestion() : proposalReply;
        return "[TPA] 我来核对一下。";
    }

    private PendingModel? ActivePendingOffer() =>
        pendingModel is { goal.Intent.Offer: not null } direct ? direct :
        pendingModel?.goal.Intent?.PreviousPending is { goal.Intent.Offer: not null } suspended ? suspended : null;

    private Goal LocalIntentGoal(string text, IntentSelection selection, Player actor, WorldChest[]? chests,
        WorldNpcShop.ObservedNpc[]? npcs = null) =>
        CreateGoal(text, "") with
        {
            Intent = new IntentRun(selection, automatic: true)
            {
                Chests = chests ?? WorldChest.Nearby(actor).Take(17).ToArray(),
                Npcs = npcs ?? WorldNpcShop.Nearby(actor).Take(12).ToArray()
            }
        };

    private string PrepareDirectOffer(int sender, Player actor, string text, IntentSelection selection,
        string description, Func<(bool Accepted, string Reply)> execute, bool needsSelection = false)
    {
        if (pendingModel?.goal.Intent != null) ClearPending();
        Goal goal = LocalIntentGoal(text, ValidateIntentSelection(sender, selection), actor, null);
        goal.Intent!.Offer = new IntentOffer(description, execute, NeedsSelection: needsSelection);
        SubmitModelGoal(goal, null, out _);
        return DescribeOffer(goal, goal.Intent.Offer);
    }

    private string AskLocalCraftSource(Player actor, string text, string normalizedBase, string family, bool forPlayer = false)
    {
        if (pendingModel?.goal.Intent != null) ClearPending();
        Goal goal = LocalIntentGoal(text, default, actor, null);
        var intent = goal.Intent!;
        intent.LocalCraftBase = normalizedBase;
        intent.ForPlayer = forPlayer;
        intent.Question = forPlayer ? "要交给你哪些装备？请一次说明物品、数量和来源，例如「清单 木弓、木箭*100，只用备料」。" :
            normalizedBase == "准备"
            ? "请用「清单 木弓、木箭*100，只用备料」补充物品、数量和材料来源。要穿戴或交付请一并说明。不会召唤首领。"
            : $"制作{family}甲的材料来源？只用备料、仓库取料，还是随便？";
        intent.WaitingForAnswer = true;
        SubmitModelGoal(goal, null, out _);
        return "[TPA] " + intent.Question;
    }

    private static readonly Regex NamedCraftSource = new(
        @"^(?:还是)?(?:从|用)(?<name>[^，,、;；。！？!?]+箱)(?:里)?(?:取料|拿材料|的材料)吧?$");

    private static string? ReadCraftSource(string normalized)
    {
        if (normalized.StartsWith("改成", StringComparison.Ordinal) || normalized.StartsWith("改为", StringComparison.Ordinal))
            normalized = normalized[2..].TrimStart();
        if (NamedCraftSource.Match(normalized) is { Success: true } source)
            return "取料 " + UnquoteChestName(source.Groups["name"].Value);
        return normalized.TrimEnd('吧') switch
        {
            "只用备料" or "用备料" or "用背包" or "用你的背包" or "用背包里的" or "就用你的背包" => "只用备料",
            "材料在仓库里" or "仓库取料" or "从仓库取料" or "用仓库" => "材料在仓库里",
            "随便" or "都可以" or "都行" or "你决定" => "随便",
            _ => null
        };
    }

    private bool AnswerLocalCraftSource(IntentRun intent, int sender, Player actor,
        string answer, out string reply)
    {
        if (intent.LocalCraftBase is not { } baseCmd) { reply = ""; return false; }
        if (baseCmd == "准备")
        {
            string details = Regex.Replace(MultiplayerLocalGoals.Normalize(answer), @"^(?:改成|改为)?清单\s*", "");
            if (intent.ForPlayer && !details.EndsWith("交给我", StringComparison.Ordinal)) details += "，交给我";
            string command = "准备 " + details;
            if (QueueCraftBatch(command, command, sender, actor, out reply, companionMessage: true) == true)
                return true;
            return RetryLocalAnswer(intent, answer, ref reply, "可回复「改成清单 木弓、木箭*100，只用备料」。");
        }
        string? clause = ReadCraftSource(MultiplayerLocalGoals.Normalize(answer));
        if (clause == "随便") clause = CanUseNearbyWarehouseForCraft(actor) ? "材料在仓库里" : "只用备料";
        reply = "[TPA] 未识别材料来源。";
        if (clause != null)
        {
            string full = $"{baseCmd}，{clause}";
            if (QueueCraftBatch(full, full, sender, actor, out reply, companionMessage: true) == true)
                return true;
        }
        return RetryLocalAnswer(intent, answer, ref reply, "请回复「只用备料」「仓库取料」或「随便」。");
    }

    private static bool CanUseNearbyWarehouseForCraft(Player actor)
    {
        var nearby = WorldChest.Nearby(actor).ToArray();
        return nearby.Length is >= 1 and <= 16 && nearby.All(b => !b.Locked && !b.Busy);
    }

    private string TryQuickHealCommand(int sender, Player actor)
    {
        Item? best = null;
        for (int i = 0; i < WorldChest.InventorySlots; i++)
        {
            Item item = actor.inventory[i];
            if (!WorldChest.Available(item) || item.healLife <= 0 || !item.potion) continue;
            if (best == null || item.healLife > best.healLife) best = item;
        }
        if (best == null)
            return "[TPA] 普通背包里没有可用的未收藏治疗药水。";
        QueueSurvival($"use {best.type}", $"use {best.type}", sender, actor, out string reply);
        return reply;
    }

    private static int FindSafeRecallItem(Player actor)
    {
        int[] order = [ItemID.Shellphone, ItemID.ShellphoneSpawn, ItemID.CellPhone, ItemID.MagicMirror, ItemID.IceMirror, ItemID.RecallPotion];
        foreach (int id in order)
            if (Enumerable.Range(0, WorldChest.InventorySlots).Any(i =>
                actor.inventory[i].type == id && WorldChest.Available(actor.inventory[i])))
                return id;
        return ItemID.None;
    }

    private string PrepareLocalOffer(int sender, Player actor, string text, IntentSelection selection, string skill,
        object arguments, WorldChest[]? chests = null, WorldNpcShop.ObservedNpc[]? npcs = null)
    {
        if (pendingModel?.goal.Intent != null) ClearPending();
        Goal goal = LocalIntentGoal(text, ValidateIntentSelection(sender, selection), actor, chests, npcs);
        var intent = goal.Intent!;
        intent.Offer = PrepareCheckedIntent(skill, goal, intent, actor, sender, JsonSerializer.SerializeToElement(arguments),
            out string failure);
        if (intent.Offer == null) return $"[TPA] {failure}";
        SubmitModelGoal(goal, null, out _);
        return DescribeOffer(goal, intent.Offer);
    }

    private string AskLocalChest(Player actor, string text, (int Type, int? Quantity, bool Taking)? transfer, WorldChest[] chests, string? assist = null)
    {
        if (pendingModel?.goal.Intent != null) ClearPending();
        Goal goal = LocalIntentGoal(text, default, actor, chests);
        var intent = goal.Intent!;
        if (intent.Chests.Length == 0) return "[TPA] 附近没有可见的普通宝箱。";
        intent.AssistQuestion = assist;
        intent.LocalTransfer = transfer;
        intent.LocalSort = transfer == null;
        intent.ChestNames = chests.Select(box => box.Name).ToArray();
        intent.SelectedChest = chests.Length == 1 ? 0 : null;
        intent.WaitingForAnswer = true;
        intent.ChoiceOrigin = actor.Center.ToTileCoordinates();
        SubmitModelGoal(goal, null, out _);
        intent.Question = ChestQuestion(intent);
        return "[TPA] " + intent.Question;
    }

    private static int[] FindSpokenChest(IntentRun intent, string text)
    {
        int ordinal = ChestOrdinal.Match(text) is { Success: true } number ?
            WoodCollectionPolicy.ParseQuantity(number.Groups["index"].Value) : 0;
        var direction = RelativeChest.Match(text);
        return Enumerable.Range(0, intent.Chests.Length)
            .Where(i => ordinal > 0 ? i + 1 == ordinal :
                direction.Success ? (intent.Chests[i].Tile.X - intent.ChoiceOrigin.X) *
                    (direction.Groups["side"].Value == "左" ? -1 : 1) > 0 :
                string.Equals(intent.ChestNames.Length > i ? intent.ChestNames[i] : intent.Chests[i].Name, UnquoteChestName(text), StringComparison.OrdinalIgnoreCase)).ToArray();
    }

    private bool AnswerLocalChest(PendingModel pending, IntentRun intent, int sender, Player actor,
        string answer, out string reply)
    {
        if (!CompleteChestAnswer(intent, answer, out int index, out reply)) return false;
        if (ChangedChest(actor, intent.Chests[index], intent.ChestNames[index]))
        {
            ClearPending();
            reply = "[TPA] 选中的宝箱已变化或无法使用，请重新下令。";
            return false;
        }

        if (intent.AssistQuestion is string option)
        {
            ClearPending();
            return ConfigureAssistance(sender, pending.goal.text, $"自主授权 {option} {intent.ChestNames[index]}",
                actor, out reply, intent.Chests[index]) == true;
        }
        if (intent.LocalSort)
        {
            ClearPending();
            reply = SortOneChest(pending.goal.text, actor, intent.Chests[index]);
            return true;
        }
        if (intent.LocalTransfer is not { Quantity: int quantity } transfer) { reply = ""; return false; }
        IntentOffer? order = PrepareCheckedIntent(transfer.Taking ? "take_chest" : "put_chest", pending.goal, intent, actor, sender,
            JsonSerializer.SerializeToElement(new { chest = index + 1, item = $"#{transfer.Type}", quantity }), out string failure);
        ClearPending();
        if (order == null) { reply = $"[TPA] {failure}"; return false; }
        if (SafetyOwnsInputs) { reply = "[TPA] 队友正在避险，请稍后重新下令。"; return false; }
        (bool accepted, reply) = order.Execute();
        if (accepted) reply += $" {(transfer.Taking ? "取出" : "存入")}{WeaponName(transfer.Type)} ×{quantity}。";
        return accepted;
    }
}
