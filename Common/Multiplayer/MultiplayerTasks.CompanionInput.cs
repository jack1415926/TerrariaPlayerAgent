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
        string normalized = CompanionInput.NormalizeQuery(MultiplayerLocalGoals.Normalize(text));
        if (CompanionInput.IsCancellation(text) && !MultiplayerLocalGoals.BlocksWrite(text, "停止"))
        {
            StopFromPlayer();
            return StopMessage;
        }
        if (CompanionInput.IsConfirmation(text) && (token.Length > 0 || normalized.StartsWith("确认", StringComparison.Ordinal) ||
            ActivePendingOffer() != null))
        {
            if (ActivePendingOffer() is not { } proposal || token != proposal.goal.id)
                return "[TPA] 这项提议已失效。请查看当前任务。";
            CompleteIntent(proposal, sender, actor, selection, out string confirmation);
            return confirmation;
        }
        if (normalized is "你还剩多少血" or "你还有多少血" or "你剩多少血" or "你现在在做什么" or "你现在怎么样" or "状态")
            return $"[TPA] 生命 {actor.statLife}/{actor.statLifeMax2}（{Demo.Role.DisplayName}）。{DescribeActivity()}。";
        if (TryAnswerRoleQuery(text, normalized, actor, out string roleReply))
            return roleReply;
        if (normalized is "背包" or "查看背包" or "看看背包" or "你背包里有什么" or "你的背包里有什么")
        {
            MultiplayerInventory.TryHandle("查看背包", actor, Main.player[sender], Demo, StopGoal, out string inventory);
            return inventory;
        }
        if (normalized is "查看整备" or "查看装备" or "查看弹药" or "gear status")
        {
            if (QueueSurvival(text, normalized, sender, actor, out string gearReply) is not null) return gearReply;
        }
        if (normalized is "已知设施" or "设施记忆" or "共享授权" or "share list" ||
            normalized.StartsWith("记忆库存 ", StringComparison.Ordinal))
        {
            if (QueueAutonomous(text, normalized, sender, actor, out string autoRead) is not null) return autoRead;
        }
        if (normalized is "仓库进度" || normalized.StartsWith("仓库查询 ", StringComparison.Ordinal))
        {
            if (QueueWarehouse(text, normalized, sender, actor, out string whRead) is not null) return whRead;
        }
        if (normalized is "施工位置" or "build where" or "查看施工进度" or "施工进度" or "制作进度")
        {
            QueueGoalWithSelection(sender, normalized, selection, out string progressRead, automatic: true);
            return progressRead;
        }
        if (CraftingRequest.TryParsePlayer(normalized, out var queryRecipe, out bool queryDelegated, out string queryErr) &&
            !queryDelegated && (queryRecipe == null || queryRecipe.Action == CraftingRequest.Query))
        {
            if (queryRecipe != null)
                return RegisteredRecipes.Describe(RegisteredRecipes.Query(actor, queryRecipe.ItemType));
            if (normalized.Contains("配方") || normalized.EndsWith("怎么做", StringComparison.Ordinal) ||
                normalized.EndsWith("需要什么材料", StringComparison.Ordinal))
                return queryErr;
        }
        if (CanOrderChest(sender, actor) && (ChestCount.IsMatch(normalized) || ChestView.IsMatch(normalized) ||
            normalized is "附近有哪些宝箱" or "附近有什么宝箱" or "附近宝箱" or "附近有宝箱吗"))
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
        if (CompanionInput.IsSocial(normalized))
            return ModContent.GetInstance<MultiplayerAgentBridge>().QueueConversation(sender, text, recordPlayer: false);
        if (HandleIntentAnswer(sender, text, normalized, actor, selection, out string answer, natural: true) is not null)
            return answer;

        // Questions and quoted/negative expressions can use the existing read-only chat path.
        if (MultiplayerLocalGoals.BlocksWrite(text, normalized) && !IsOpenContainerOrder(text, normalized))
            return ModContent.GetInstance<MultiplayerAgentBridge>().QueueConversation(sender, text, recordPlayer: false);

        if (!Demo.Role.AllowCombat && CompanionRoleQuery.IsDirectCombatOrder(text, normalized))
            return CompanionRoleQuery.LogisticsCombatDeniedReply;

        string command = normalized switch
        {
            "跟我来" or "跟紧我" or "来跟我走" or "跟上" or "跟着我" or "跟紧点" => "跟随我",
            "在这等我" or "在这里等我" or "等我一下" => "原地等候",
            "过来我这边" or "来我身边" or "过来" or "回来吧" or "回我这边" => "回来",
            "别打了" or "先别打" or "不要攻击" or "别攻击" => "停手",
            "可以打了" or "继续战斗" or "恢复战斗" or "恢复攻击" => "允许攻击",
            _ => normalized
        };
        if (SpokenWood.Match(command) is { Success: true } wood)
            command = $"收集{wood.Groups["count"].Value}个木材";

        if (MultiplayerLocalGoals.Parse(command) != null || MultiplayerLocalGoals.IsCeaseFire(command) || TimedMovement.IsMatch(command) ||
            command is "解除召唤" or "解除战斗召唤物" ||
            PickupAnswer.IsMatch(command) && pickupChoice != null ||
            MultiplayerPickup.IsOrder(command) || WoodCollectionPolicy.Parse(command) is > 0 ||
            !command.Contains('，') && !command.Contains(',') && CanOrderChest(sender, actor) &&
                SurfaceMining.Parse(command, actor.Bottom.ToTileCoordinates()) is { ItemType: > ItemID.None, OpeningLimit: 0 })
        {
            QueueGoalWithSelection(sender, command, selection, out string local, automatic: true);
            return local;
        }
        if (!CanOrderChest(sender, actor)) return "[TPA] 请在你和队友都存活时下令。";

        if (normalized.StartsWith("授权从", StringComparison.Ordinal) || normalized is "撤销共享授权" or "share revoke")
        {
            if (QueueAutonomous(text, normalized, sender, actor, out string shareReply) is not null) return shareReply;
        }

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
            if (taking && boxes.Length > 1) return AskLocalChest(actor, text, (item, amount), boxes);
            if (boxes.Length > 1) return "[TPA] 有多个同名箱子，请指定一个唯一的箱名再存入。";
        }
        if (SpokenTake.Match(normalized) is { Success: true } take &&
            CraftingRequest.ResolveItem(take.Groups["item"].Value.Trim()) is [int type] &&
            WoodCollectionPolicy.ParseQuantity(take.Groups["count"].Value) is > 0 and <= 9999 and int count)
            return AskLocalChest(actor, text, (type, count));

        if (SpokenSortChest.IsMatch(normalized))
        {
            WorldChest[] boxes = WorldChest.Nearby(actor).Take(17).ToArray();
            return boxes.Length == 1
                ? PrepareLocalOffer(sender, actor, text, selection, "sort_warehouse", new { chest = 1, category = "全部" }, boxes)
                : AskLocalChest(actor, text, take: null, boxes);
        }
        if (normalized is "整理仓库" or "帮我整理一下仓库" or "帮我整理仓库" or "整理一下仓库")
            return PrepareLocalOffer(sender, actor, text, selection, "sort_warehouse", new { category = "全部" });
        if (NaturalWarehouse.IsMatch(normalized) ||
            normalized.StartsWith("整理仓库 ", StringComparison.Ordinal) ||
            normalized.StartsWith("整理附近宝箱", StringComparison.Ordinal) ||
            normalized.StartsWith("整理宝箱 ", StringComparison.Ordinal))
        {
            return PrepareDirectOffer(sender, actor, text, selection, $"执行仓库指令「{normalized}」", () =>
            {
                bool ok = QueueWarehouse(text, normalized, sender, actor, out string r) == true;
                return (ok, r);
            });
        }
        if (SpokenFill.Match(normalized) is { Success: true } fill)
            return PrepareLocalOffer(sender, actor, text, selection, "fill_selection", new { item = fill.Groups["item"].Value.Trim() });
        if (normalized.StartsWith("在标记处放置", StringComparison.Ordinal))
            return PrepareLocalOffer(sender, actor, text, selection, "place_at_mark",
                new { item = normalized["在标记处放置".Length..].Trim() });
        if (ConstructionArea.TryReadSelectionAction(normalized, out string selAction))
        {
            IntentSelection validSel = ValidateIntentSelection(sender, selection);
            if (validSel.Area is not { } selArea)
                return "[TPA] 请先用施工魔杖框选施工区域。";
            string selCmd = ConstructionArea.SelectionCommand(selArea, selAction);
            if (ConstructionArea.TryParse(selCmd, out _, out _))
            {
                return PrepareDirectOffer(sender, actor, text, validSel,
                    $"在选区 ({selArea.X}, {selArea.Y}) {selArea.Width}×{selArea.Height} 执行「{selAction}」", () =>
                    {
                        bool ok = selCmd.StartsWith("批量施工 ", StringComparison.Ordinal)
                            ? QueueBuilding(selCmd, selCmd, sender, actor, out string r)
                            : QueueConstructionArea(selCmd, sender, actor, out r);
                        return (ok, r);
                    }, needsSelection: true);
            }
        }
        if (ArmorSetOrder.Match(normalized) is { Success: true } armorSet &&
            CraftingRequest.ArmorList(armorSet.Groups["family"].Value).Length == 3)
            return AskLocalCraftSource(actor, text, normalized, armorSet.Groups["family"].Value);
        if (LooksLikeCraftBatch(normalized))
        {
            return PrepareDirectOffer(sender, actor, text, selection, $"执行制作「{normalized}」", () =>
            {
                bool ok = QueueCraftBatch(text, normalized, sender, actor, out string r) == true;
                return (ok, r);
            });
        }
        if (CraftingRequest.TryParsePlayer(normalized, out var recipe, out bool delegated, out _) &&
            !delegated && recipe?.Action == CraftingRequest.Craft && recipe.Quantity is int quantity)
            return PrepareLocalOffer(sender, actor, text, selection, "craft_item", new { item = $"#{recipe.ItemType}", quantity });

        // 15A/15B/15C natural companion messages sharing the same domain executors.
        if (TryRouteCompanionNpcContainerTeleport(sender, actor, text, normalized, selection, out string extendedReply))
            return extendedReply;

        // 17C: natural fishing delegation sharing the same FishingOrder & WorldWorkOrder executor.
        if (FishingPolicy.TryParse(text, normalized, out _) != null &&
            QueueFishing(text, normalized, sender, actor, selection, out string fishingReply, out bool unresolvedFishing) is bool fishingOk &&
            (fishingOk || !unresolvedFishing))
            return fishingReply;

        // 18B: explicit Boss summon & Event trigger orders sharing the same SummonOrder & WorldWorkOrder executor.
        if (SummonPolicy.TryParse(text, normalized, out _) != null &&
            QueueSummon(text, normalized, sender, actor, out string summonReply, out bool unresolvedSummon) is bool summonOk &&
            (summonOk || !unresolvedSummon))
            return summonReply;

        // 18C: native wiring, mechanisms, and liquid operations sharing WorldWorkOrder.
        if (QueueWiringAndLiquid(text, normalized, sender, actor, selection, out string wireLiqReply) is not null)
            return wireLiqReply;

        // 18D: tunnels, shafts, hellevators, minecart tracks, and temp facility recycling sharing WorldWorkOrder.
        if (QueueEngineering(text, normalized, sender, actor, selection, out string engReply) is not null)
            return engReply;

        // Survival quick heal & direct equipment / consumable / mount / pet commands sharing QueueSurvival.
        if (normalized is "喝血药" or "回血" or "补血" or "喝药" or "喝治疗药水" or "治疗一下")
            return TryQuickHealCommand(sender, actor);
        if (QueueSurvival(text, CompanionInput.NormalizeSurvival(normalized), sender, actor, out string survivalReply) is not null)
            return survivalReply;

        string fallback = "[TPA] 我没听懂这句话。可以试试「跟我来」「看看背包」或明确说操作、对象和数量。";
        PendingModel? preserved = pendingModel is { goal.Intent: { } activeIntent } current &&
            (activeIntent.Offer != null || activeIntent.WaitingForAnswer) && MatchesPending(current)
            ? current : pendingModel?.goal.Intent?.PreviousPending is { } prev && MatchesPending(prev) ? prev : null;
        if (!QueueIntent(sender, text, actor, selection, fallback, out string proposalReply, automatic: true,
            preservePending: preserved))
            return preserved != null ? fallback + " 原有待确认或待澄清任务仍保留。" : proposalReply;
        return "[TPA] 我来核对你的意思。";
    }

    private PendingModel? ActivePendingOffer() =>
        pendingModel is { goal.Intent.Offer: not null } direct ? direct :
        pendingModel?.goal.Intent?.PreviousPending is { goal.Intent.Offer: not null } suspended ? suspended : null;

    private bool TryRouteCompanionNpcContainerTeleport(int sender, Player actor, string text, string normalized,
        IntentSelection selection, out string reply)
    {
        reply = "";

        // 15A: talk & explicit buy execute directly when unambiguous; sell requests confirm before selling items.
        if (NpcTalkPattern.IsMatch(normalized))
        {
            if (QueueNpcShop(text, normalized, sender, actor, out reply, out _) is not null) return true;
        }
        if (NpcBuyPattern.IsMatch(normalized))
        {
            if (QueueNpcShop(text, normalized, sender, actor, out reply, out bool unresolvedBuy) is bool ok && (ok || !unresolvedBuy))
                return true;
        }
        Match sell = NpcSellFromBagPattern.Match(normalized);
        if (!sell.Success) sell = NpcSellToPattern.Match(normalized);
        if (!sell.Success) sell = NpcSellAnyPattern.Match(normalized);
        if (sell.Success)
        {
            string rawNpc = sell.Groups["npc"].Success ? sell.Groups["npc"].Value : "";
            string rawItem = sell.Groups["item"].Value.Trim().TrimStart('的', '个', '件', '把', '块', '瓶', '支').Trim();
            int qty = string.IsNullOrWhiteSpace(sell.Groups["count"].Value) ? 1 : WoodCollectionPolicy.ParseQuantity(sell.Groups["count"].Value);
            if (qty is >= 1 and <= WorldNpcShop.MaxTradeQuantity &&
                CraftingRequest.ResolveItem(rawItem) is [int sellItem] &&
                ResolveNpcQuery(actor, rawNpc, requireShop: true, out WorldNpcShop.ObservedNpc? npc, out _, out _) && npc != null)
            {
                var npcs = WorldNpcShop.Nearby(actor).Take(12).ToArray();
                int idx = Array.FindIndex(npcs, n => n.Slot == npc.Slot);
                if (idx >= 0)
                {
                    reply = PrepareLocalOffer(sender, actor, text, selection, "sell_to_npc",
                        new { npc = idx + 1, item = $"#{sellItem}", quantity = qty }, npcs: npcs);
                    return true;
                }
            }
        }

        // 15B: open standard containers; Boss Bags require confirmation, ordinary crates/presents with explicit count run directly.
        Match open = BaOpenContainerPattern.Match(normalized);
        if (!open.Success) open = OpenContainerPattern.Match(normalized);
        if (open.Success && !normalized.Contains("箱子") && !normalized.Contains("宝箱") && !normalized.Contains("门"))
        {
            string rawItem = open.Groups["item"].Value.Trim();
            int qty = string.IsNullOrWhiteSpace(open.Groups["count"].Value) ? 1 : WoodCollectionPolicy.ParseQuantity(open.Groups["count"].Value);
            if (qty is >= 1 and <= NativeContainer.MaxOpenQuantity &&
                ResolveContainerItemType(actor, rawItem, out _, out _) is int containerType && containerType > ItemID.None)
            {
                if (ItemID.Sets.BossBag[containerType])
                {
                    reply = PrepareLocalOffer(sender, actor, text, selection, "open_container",
                        new { item = $"#{containerType}", quantity = qty });
                    return true;
                }
                if (QueueContainer(text, normalized, sender, actor, out reply, out _) is not null)
                    return true;
            }
        }

        // 15C: hazardous/random teleports (Demon Conch, Shellphone Hell, Teleportation Potion) confirm once;
        // standard recall, Magic Conch, Shellphone switch/home/spawn/ocean, and Wormhole to controller run directly.
        if (normalized is "使用恶魔海螺" or "用恶魔海螺" or "使用恶魔海螺去地狱" or "用恶魔海螺去地狱")
        {
            reply = PrepareLocalOffer(sender, actor, text, selection, "teleport", new { item = $"#{ItemID.DemonConch}" });
            return true;
        }
        if (normalized is "使用传送药水" or "喝一瓶传送药水" or "用传送药水" or "随机传送")
        {
            reply = PrepareLocalOffer(sender, actor, text, selection, "teleport", new { item = $"#{ItemID.TeleportationPotion}" });
            return true;
        }
        if (normalized.Contains("贝壳电话") && !normalized.StartsWith("切换") && !normalized.Contains("切换到") &&
            ParseShellphoneMode(normalized) == ItemID.ShellphoneHell)
        {
            reply = PrepareLocalOffer(sender, actor, text, selection, "teleport",
                new { item = $"#{ItemID.ShellphoneHell}", mode = "hell" });
            return true;
        }
        if (normalized is "回家" or "回城" or "传回家" or "传回出生点")
        {
            int recallType = FindSafeRecallItem(actor);
            if (recallType <= ItemID.None)
            {
                reply = "[TPA] 普通背包里没有可用的魔镜、冰镜、手机、贝壳电话或回忆药水。";
                return true;
            }
            if (QueueSurvival(text, $"use {recallType}", sender, actor, out reply) is not null) return true;
        }
        if (normalized is "使用魔镜回家" or "使用魔镜" or "喝一瓶回忆药水" or "使用回忆药水" or "使用冰镜" or "使用手机" or
            "使用魔法海螺" or "用魔法海螺" or "使用魔法海螺去海边" or "用魔法海螺去海洋" ||
            normalized.Contains("贝壳电话") ||
            normalized.Contains("虫洞药水") && (normalized.StartsWith("使用") || normalized.StartsWith("喝") ||
                normalized.StartsWith("用") || normalized.StartsWith("虫洞")))
        {
            if (QueueSurvival(text, normalized, sender, actor, out reply) is not null) return true;
        }
        return false;
    }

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

    private static bool LooksLikeCraftBatch(string normalized)
    {
        if (normalized.StartsWith("批量制作", StringComparison.Ordinal) ||
            normalized.StartsWith("craft-list ", StringComparison.Ordinal))
            return true;
        if (Regex.IsMatch(normalized, @"^(?:请)?(?:帮我)?用魔法存储(?:里的材料)?制作"))
            return true;
        string[] clauses = normalized.Split(['，', ','], StringSplitOptions.TrimEntries);
        string head = clauses[0];
        if (ArmorSetOrder.IsMatch(head))
            return clauses.Length > 1;
        return (clauses.Length > 1 || head.Contains('、')) &&
            Regex.IsMatch(head, @"^(?:请)?(?:帮我)?制作");
    }

    private string AskLocalCraftSource(Player actor, string text, string normalizedBase, string family)
    {
        if (pendingModel?.goal.Intent != null) ClearPending();
        Goal goal = LocalIntentGoal(text, default, actor, null);
        var intent = goal.Intent!;
        intent.LocalCraftBase = normalizedBase;
        intent.WaitingForAnswer = true;
        SubmitModelGoal(goal, null, out _);
        return $"[TPA] 请补充制作{family}甲的材料来源：只用备料、从附近仓库取料，还是随便（都可以）？可以直接回复「只用备料」「仓库取料」「随便」或「都可以」。";
    }

    private static bool IsLocalCraftSourceAnswer(string normalized) =>
        normalized is "随便" or "都可以" or "都行" or "你决定" or "只用备料" or "用备料" or "用背包" or
            "材料在仓库里" or "仓库取料" or "从仓库取料" or "用仓库";

    private bool AnswerLocalCraftSource(PendingModel pending, IntentRun intent, int sender, Player actor,
        string answer, out string reply)
    {
        if (intent.LocalCraftBase is not { } baseCmd) { reply = ""; return false; }
        string norm = MultiplayerLocalGoals.Normalize(answer);
        string? clause = norm switch
        {
            "只用备料" or "用备料" or "用背包" or "用你的背包" or "用背包里的" => "只用备料",
            "材料在仓库里" or "仓库取料" or "从仓库取料" or "用仓库" => "材料在仓库里",
            "随便" or "都可以" or "都行" or "你决定" => CanUseNearbyWarehouseForCraft(actor) ? "材料在仓库里" : "只用备料",
            _ => null
        };
        if (clause == null)
        {
            reply = "[TPA] 请回复「只用备料」「仓库取料」或「随便」。";
            if (intent.Round + 1 >= IntentMaxAnswers) { ClearPending(); reply += " 请重新下达完整目标。"; }
            else intent.Answers.Add(answer);
            return false;
        }
        ClearPending();
        if (SafetyOwnsInputs) { reply = "[TPA] 队友正在避险，请稍后重新下令。"; return false; }
        string full = $"{baseCmd}，{clause}";
        return QueueCraftBatch(full, full, sender, actor, out reply) == true;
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

    private string AskLocalChest(Player actor, string text, (int Type, int Quantity)? take, WorldChest[]? chests = null)
    {
        if (pendingModel?.goal.Intent != null) ClearPending();
        Goal goal = LocalIntentGoal(text, default, actor, chests);
        var intent = goal.Intent!;
        if (intent.Chests.Length == 0) return "[TPA] 附近没有可见的普通宝箱。";
        intent.LocalTake = take;
        intent.LocalSort = take == null;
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
        if (FindSpokenChest(intent, MultiplayerLocalGoals.Normalize(answer)) is not [int index])
        {
            reply = "[TPA] 无法唯一确定箱子，请说候选箱的名称或序号。";
            if (intent.Round + 1 >= IntentMaxAnswers) { ClearPending(); reply += " 请重新下达完整目标。"; }
            else intent.Answers.Add(answer);
            return false;
        }

        if (intent.LocalSort)
        {
            // Choosing a chest identifies the target only. Sorting still needs its own confirmation.
            reply = PrepareLocalOffer(sender, actor, pending.goal.text, default, "sort_warehouse",
                new { chest = 1, category = "全部" }, [intent.Chests[index]]);
            return true;
        }
        if (intent.LocalTake is not { } take) { reply = ""; return false; }
        IntentOffer? order = PrepareCheckedIntent("take_chest", pending.goal, intent, actor, sender,
            JsonSerializer.SerializeToElement(new { chest = index + 1, item = $"#{take.Type}", quantity = take.Quantity }), out string failure);
        ClearPending();
        if (order == null) { reply = $"[TPA] {failure}"; return false; }
        if (SafetyOwnsInputs) { reply = "[TPA] 队友正在避险，请稍后重新下令。"; return false; }
        (bool accepted, reply) = order.Execute();
        return accepted;
    }
}
