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
    private const int MaxPlanSteps = 6;
    private const int MaxPlanVersions = 3;
    private const int PlanLifetimeTicks = 12000;
    private const int PlanLifetimeMs = 210000;
    private const int PlanObservationTicks = 3600;
    private const int PlanRadiusPixels = 48 * 16;
    private static readonly Regex NaturalCraftPlan = new(
        $@"^(?:请(?:你)?\s*)?(?:帮我\s*)?(?:先\s*)?(?:(?:最多|至多)\s*(?:砍|采集|收集)|(?:砍|采集|收集)\s*(?:最多|至多))\s*(?<budget>{WoodCollectionPolicy.QuantityPattern})\s*(?:个|块|份)?\s*木材\s*[,，;；]?\s*(?:然后(?:再)?|再)\s*(?<craft>.+)$",
        RegexOptions.CultureInvariant);
    internal sealed record PlanGrant(string kind, int itemId, int quantity, int woodBudget);
    internal sealed record PlanStep(string Skill, int Quantity, string? Target = null);
    private sealed record StepReceipt(int version, int step, string taskId, string skill, string status,
        string reasonCode, string description, bool? committed, object? evidence, ulong elapsedTicks);

    internal sealed class PlanRun(PlanGrant grant, Vector2 origin)
    {
        private readonly string id = Guid.NewGuid().ToString("N");
        internal string Id => id;
        internal PlanGrant Grant => grant;
        internal Vector2 Origin => origin;
        internal ulong DeadlineTick { get; } = Main.GameUpdateCount + PlanLifetimeTicks;
        internal long DeadlineMs { get; } = Environment.TickCount64 + PlanLifetimeMs;
        internal bool Expired => Main.GameUpdateCount >= DeadlineTick || Environment.TickCount64 >= DeadlineMs;
        internal ulong? ObservationTick { get; set; }
        internal string Status { get; set; } = "planning";
        internal string Reason { get; set; } = "";
        internal string ReasonCode { get; set; } = "";
        internal int Version { get; set; }
        internal int Index { get; set; }
        internal (CombatTarget Target, ulong Until)? Encounter { get; set; }
        internal SpecialTrigger? Trigger { get; init; }
        internal bool AwaitInvasion { get; init; }
        internal GrowthUpgrade? Growth { get; init; }
        internal bool GrowthPaused { get; set; }
        internal ExplorationRequest? Survey { get; init; }
        internal Preparation? Supplies { get; init; }
        internal int WoodSpent { get; set; }
        internal string? SubmissionId { get; set; }
        internal string? SubmissionPayload { get; set; }
        internal string? TaskId { get; set; }
        private PlanStep[] steps = [];
        private readonly List<StepReceipt> receipts = [];
        private ulong stepStarted;
        internal bool Started => Version != 0;
        internal string PreparationProgress => string.Join("、", receipts.Select(r => r.reasonCode switch
        {
            "already_supplied" or "skip_pickup" => "已跳过",
            "shop_buy_partial" => "部分购得",
            _ when r.skill == "explore" => "已探索返回",
            _ when r.skill == "buy_from_npc" => "已采购",
            _ when r.skill == "pickup_item" => r.status == "succeeded" ? "已拾取" : "拾取未完成",
            _ => "已核对清单"
        }));
        internal string PreparationSummary => string.Join("。", receipts.Select(r => r.description));
        internal bool Committed => receipts.Any(r => r.committed == true);
        internal bool CommittedCraft => receipts.Any(r => r.skill == "craft_item" && r.committed == true);
        internal bool IsWaiting => TaskId == null;
        internal int WoodRemaining => Math.Max(0, grant.woodBudget - WoodSpent);
        internal bool IsClosing { get; set; }
        internal bool HasMore => Index < steps.Length;
        internal string NextSkill => steps[Index].Skill;
        internal int NextQuantity => steps[Index].Quantity;
        internal string? NextTarget => steps[Index].Target;

        internal void Install(string submission, string payload, PlanStep[] parsedSteps)
        {
            steps = parsedSteps;
            SubmissionId = submission;
            SubmissionPayload = payload;
            Version++;
            Index = 0;
            Status = "executing";
            Reason = ReasonCode = "";
            ObservationTick = null;
        }

        internal string BeginStep()
        {
            stepStarted = Main.GameUpdateCount;
            return TaskId = Guid.NewGuid().ToString("N");
        }

        internal void Record(string taskId, WorldWorkResult result)
        {
            receipts.Add(new(Version, Index + 1, taskId, NextSkill, result.Status, result.ReasonCode, result.Description,
                result.Committed, result.Evidence, Main.GameUpdateCount - stepStarted));
            TaskId = null;
            Index++;
        }

        internal object Snapshot(string goalId, bool paused) => new
        {
            id, goalId, version = Version, status = (paused || GrowthPaused) && Status == "executing" ? "paused" : Status,
            reasonCode = ReasonCode, description = Reason, observationTick = ObservationTick,
            deadlineTick = DeadlineTick, submissionId = SubmissionId, woodRemaining = WoodRemaining,
            step = HasMore ? Index + 1 : (int?)null, taskId = TaskId,
            skill = HasMore ? NextSkill : null, receipts = receipts.ToArray()
        };
    }

    private SkillReceipt<object>? planReceipt;
    private PlanRun? ActivePlan => activeGoal?.Plan;

    private bool? QueueNaturalCraftPlan(string text, string normalized, Player actor, out string message)
    {
        Match match = NaturalCraftPlan.Match(normalized);
        message = "";
        if (!match.Success) return null;

        int budget = WoodCollectionPolicy.ParseQuantity(match.Groups["budget"].Value);
        if (text.Contains('?') || text.Contains('？') || budget is < 1 or > WoodCollectionPolicy.MaxQuantity ||
            !CraftingRequest.TryParsePlayer(match.Groups["craft"].Value, out var craft, out bool delegated, out _) ||
            delegated || craft is not { Action: CraftingRequest.Craft, Quantity: null or 1 })
        {
            message = $"[TPA] 请明确采木上限（1–{WoodCollectionPolicy.MaxQuantity}）及一件成品，例如「最多砍十个木材，然后做一把木剑」。";
            return false;
        }
        if (!CanOrderChest(Probe.ControllerSlot, actor))
        {
            message = "[TPA] 复合委托需要存活的控制者和 AI。";
            return false;
        }
        if (ActivePlan is { } existing && activeGoal is { hostSession.Length: 0 } current &&
            existing.Grant.itemId == craft.ItemType && existing.Grant.woodBudget == budget)
        {
            message = $"[TPA {current.id[..6]}] 已在执行该制作计划。";
            return true;
        }
        if (RegisteredRecipes.PlanEquipment(actor, craft.ItemType, ItemID.Wood, ItemID.Wood) is not { } recipe)
        {
            message = "[TPA] 当前计划只支持可用单一木材配方制作的一件装备。";
            return false;
        }
        int missing = recipe.Missing(actor);
        if (missing > budget)
        {
            message = $"[TPA] 制作还缺 {missing} 个木材，超过允许采集的 {budget} 个。";
            return false;
        }

        var plan = new PlanRun(new("craft", craft.ItemType, 1, budget), actor.Center);
        plan.Install(Guid.NewGuid().ToString("N"), "", [new("collect_wood", budget), new("craft_item", 1)]);
        Goal goal = CreateGoal(text, "") with { Plan = plan, Deadline = plan.DeadlineMs };
        StopGoal();
        activeGoal = goal;
        message = $"[TPA {goal.id[..6]}] 已接单。最多补采 {budget} 个木材，然后制作「{Lang.GetItemNameValue(craft.ItemType)}」一件。";
        return true;
    }

    private bool QueuePlan(string text, string normalized, Player actor, out string message)
    {
        message = "[TPA] 用法为 plan craft 物品ID 1 木材预算，或 plan wood 目标库存 木材预算。";
        string[] fields = normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length is < 4 or > 5 || !int.TryParse(fields[^1], out int budget) ||
            budget is < 0 or > WoodCollectionPolicy.MaxQuantity) return false;
        PlanGrant grant;
        if (fields is [_, "craft", var item, "1", _] && CraftingRequest.ResolveItem(item) is [int itemType])
        {
            if (RegisteredRecipes.PlanEquipment(actor, itemType, ItemID.Wood, ItemID.Wood) == null)
            {
                message = "[TPA] 当前计划只支持可用单一木材配方制作的一件装备。";
                return false;
            }
            grant = new("craft", itemType, 1, budget);
        }
        else if (fields is [_, "wood", var count, _] && int.TryParse(count, out int desired) &&
            desired is >= 1 and <= WoodCollectionPolicy.MaxQuantity)
            grant = new("wood", ItemID.Wood, desired, budget);
        else return false;

        if (!CanOrderChest(Probe.ControllerSlot, actor))
        {
            message = "[TPA] 复合委托需要存活的控制者和 AI。";
            return false;
        }
        if (!TryModelHost(out string host, out message)) return false;
        var plan = new PlanRun(grant, actor.Center);
        return SubmitModelGoal(CreateGoal(text, host) with { Plan = plan, Deadline = plan.DeadlineMs }, null, out message);
    }

    internal object DispatchPlan(Request request, string command, JsonElement root)
    {
        if (!root.TryGetProperty("version", out var protocol) || protocol.ValueKind != JsonValueKind.Number ||
            !protocol.TryGetInt32(out int protocolVersion) || protocolVersion != SkillProtocolVersion)
            return SkillDenied(request, "unsupported_version", "不支持该计划协议版本。");

        PendingModel? pending = pendingModel is { } candidate && MatchesPendingRequest(candidate, request) ? candidate : null;
        Goal? goal = pending?.goal ?? (OwnsModelGoal(request) ? activeGoal : null);
        if (goal?.Plan is not { } plan)
        {
            if (planReceipt is { } receipt && RequestBindsGoal(request, receipt.Goal) &&
                ReceiptScopeValid(receipt.Goal, receipt.Until) &&
                (command == "plan-status" || receipt.Goal.Plan is { Started: true } settled &&
                 root.TryGetProperty("submission_id", out var oldId) && oldId.ValueKind == JsonValueKind.String &&
                 oldId.GetString() == settled.SubmissionId && root.TryGetProperty("steps", out var oldSteps) &&
                 oldSteps.GetRawText() == settled.SubmissionPayload))
                return new { request.id, ok = true, accepted = true, plan = receipt.Evidence };
            return SkillDenied(request, "authorization_lost", "目标或宿主授权已失效。");
        }
        if (plan.Expired)
        {
            if (pending != null) EndPendingPlan(pending, "failed", "deadline", "计划等待已达总期限。");
            else EndActivePlan("failed", "deadline", "计划已达总期限。");
            return new { request.id, ok = true, accepted = true, plan = planReceipt?.Evidence };
        }
        if (command == "plan-status")
        {
            if (plan.Status is "planning" or "replanning") plan.ObservationTick = Main.GameUpdateCount;
            return PlanReply(request, goal, plan);
        }

        if (!root.TryGetProperty("submission_id", out var submission) || submission.ValueKind != JsonValueKind.String ||
            !Guid.TryParseExact(submission.GetString(), "N", out _) ||
            !root.TryGetProperty("steps", out var steps) || steps.ValueKind != JsonValueKind.Array)
            return SkillDenied(request, "invalid_arguments", "计划信封无效。");
        string payload = steps.GetRawText();
        if (plan.SubmissionId == submission.GetString())
            return plan.SubmissionPayload == payload ? PlanReply(request, goal, plan) :
                SkillDenied(request, "submission_conflict", "同一提交号对应了不同计划。");
        if (!root.TryGetProperty("expected_version", out var expected) || expected.ValueKind != JsonValueKind.Number ||
            !expected.TryGetInt32(out int version) || version != plan.Version ||
            plan.Status is not ("planning" or "replanning"))
            return SkillDenied(request, "stale_plan", "计划版本已失效或当前步骤仍在执行。");
        if (!root.TryGetProperty("observation_tick", out var observation) || observation.ValueKind != JsonValueKind.Number ||
            !observation.TryGetUInt64(out ulong tick) || plan.ObservationTick != tick ||
            Main.GameUpdateCount - tick > PlanObservationTicks)
            return SkillDenied(request, "stale_observation", "请先取得新的计划观察。");
        if (!CanOrderChest(Probe.ControllerSlot, Demo.Actor!) || !InPlanRange(plan, Demo.Actor!.Center))
            return SkillDenied(request, "authorization_lost", "需要存活的控制者和 AI。");
        if (pending != null && SafetyOwnsInputs)
            return SkillDenied(request, "input_busy", "等待当前原生安全动作。");
        if (!TryParsePlan(goal, plan, steps, out PlanStep[] parsed, out string error))
            return SkillDenied(request, error, "步骤、目标引用或累计额度超出当前计划许可。");

        if (pending != null && parsed.Length == 0 && plan.Grant.kind == "wood" &&
            UsableWood(Demo.Actor!) >= plan.Grant.quantity)
        {
            plan.Install(submission.GetString()!, payload, parsed);
            EndPendingPlan(pending, "succeeded", "goal_confirmed", "已有足量可用木材。");
            return new { request.id, ok = true, accepted = true, plan = planReceipt?.Evidence };
        }
        if (pending != null)
        {
            ClearPending(); // This exact proposal takes over; it is not being cancelled.
            ActivateModelGoal(goal, pending.target);
            goal.Deadline = plan.DeadlineMs;
        }
        plan.Install(submission.GetString()!, payload, parsed);
        Mod.Logger.Info($"[TPA-MP] Plan goal={goal.id}, version={plan.Version}, steps={parsed.Length}");
        return PlanReply(request, goal, plan);
    }

    private bool TryParsePlan(Goal goal, PlanRun plan, JsonElement steps, out PlanStep[] parsed, out string error)
    {
        parsed = [];
        error = "invalid_arguments";
        if (steps.GetArrayLength() > MaxPlanSteps) return false;
        var result = new List<PlanStep>();
        int woodBudget = plan.WoodRemaining;
        foreach (var entry in steps.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object || entry.EnumerateObject().Count() != 2 ||
                !entry.TryGetProperty("skill", out var name) || name.ValueKind != JsonValueKind.String ||
                !entry.TryGetProperty("arguments", out var args)) return false;
            string skill = name.GetString()!;
            Skill? definition = Array.Find(Skills, s => s.Id == skill);
            if (definition == null || !definition.Write || !definition.Validate(args)) return false;
            error = "not_authorized";
            if (skill == "craft_item")
            {
                if (plan.Grant.kind != "craft" || plan.CommittedCraft || result.Exists(s => s.Skill == skill) ||
                    args.GetProperty("item_id").GetInt32() != plan.Grant.itemId ||
                    args.TryGetProperty("quantity", out var quantity) && quantity.GetInt32() != 1) return false;
                result.Add(new(skill, 1));
            }
            else if (skill == "collect_wood")
            {
                int count = args.GetProperty("quantity").GetInt32();
                if ((woodBudget -= count) < 0) return false;
                result.Add(new(skill, count));
            }
            else if (skill == "pickup_item")
            {
                if (plan.Grant.kind != "wood") return false;
                string target = args.GetProperty("target_id").GetString()!;
                if (goal.DropReferences?.TryGetValue(target, out var drop) != true ||
                    drop == null || drop.Type != ItemID.Wood || drop.Instance.stack <= 0 ||
                    (woodBudget -= drop.Instance.stack) < 0) return false;
                result.Add(new(skill, drop.Instance.stack, target));
            }
            else return false;
        }
        parsed = result.ToArray();
        return true;
    }

    private object PlanReply(Request request, Goal goal, PlanRun plan) => new
    {
        request.id, ok = true, accepted = true, plan = plan.Snapshot(goal.id,
            ReferenceEquals(activeGoal, goal) && (SafetyOwnsInputs || workPause.Active || woodCollection is { Paused: true }))
    };

    private static int UsableWood(Player actor) => actor.inventory.Take(WorldChest.InventorySlots)
        .Where(i => i.type == ItemID.Wood && WorldChest.Available(i)).Sum(i => i.stack);

    private bool OwnsPlan(Goal goal, PlanRun plan) => ReferenceEquals(activeGoal, goal) && ReferenceEquals(goal.Plan, plan) &&
        !plan.Expired && !plan.IsClosing && Matches(goal) && HostValid(goal) &&
        Demo.Actor is { } actor && CanOrderChest(Probe.ControllerSlot, actor) && InPlanRange(plan, actor.Center);

    private static bool InPlanRange(PlanRun plan, Vector2 point) =>
        InPlanRange(plan.Origin, point, plan.Survey?.Radius);

    internal static bool InPlanRange(Vector2 origin, Vector2 point, int? surveyRadius = null)
    {
        if (surveyRadius is < 8 or > ExplorationOrder.MaxRadius) return false;
        int pixels = surveyRadius.HasValue ? surveyRadius.Value * 16 : PlanRadiusPixels;
        return Math.Abs(point.X - origin.X) <= pixels && Math.Abs(point.Y - origin.Y) <= pixels;
    }

    private static bool PlanAllows(PlanRun plan, string skill) => plan.Trigger == null && plan.Survey == null && plan.Supplies == null && (skill == "collect_wood" ||
        (plan.Grant.kind == "wood" ? skill == "pickup_item" : skill == "craft_item"));

    private void CheckPlanLifetime()
    {
        if (pendingModel is { } pending && pending.goal.Plan is { Expired: true })
            EndPendingPlan(pending, "failed", "deadline", "计划等待已达总期限。");
        if (activeGoal is not { Plan: { } plan } goal) return;
        if (plan.Survey is { } survey && plan.IsWaiting && plan.HasMore && plan.NextSkill == "explore" &&
            Main.GameUpdateCount >= plan.DeadlineTick - PlanLifetimeTicks + (ulong)survey.Seconds * 60)
            EndActivePlan("failed", "deadline", "探索等待已达授权时限。");
        else if (plan.Expired)
            EndActivePlan("failed", "deadline", "计划已达总期限。");
        else if (!OwnsPlan(goal, plan))
            EndActivePlan("cancelled", "authorization_lost", "计划授权已失效或角色超出许可范围。");
    }

    private void AdvancePlan()
    {
        if (activeGoal is not { Plan: { Status: "executing", IsWaiting: true } plan } goal ||
            !OwnsPlan(goal, plan) || plan.GrowthPaused || SafetyOwnsInputs || Demo.Actor is not { itemTime: 0, itemAnimation: 0 } actor)
            return;
        if (plan.Encounter is { } encounter)
        {
            HandoffBoss(plan, actor, encounter.Target, encounter.Until);
            return;
        }
        if (UnsafeForPlan(actor) || goal.Assistance != null && OwnerFighting) return;

        if (plan.Trigger is { } trigger)
        {
            StartTriggerStep(goal, plan, trigger, actor);
            return;
        }
        if (plan.AwaitInvasion && plan.HasMore && !WorldEvents.Invasion) return;
        if (plan.Growth is { } upgrade && plan.HasMore && upgrade.Superseded(actor))
        {
            EndActivePlan("succeeded", "already_supplied", "已有同等或更合适的装备或补给，跳过本次升级");
            return;
        }
        if (plan.Survey is { } survey && plan.HasMore && plan.NextSkill == "explore")
        {
            StartSurveyStep(goal, plan, survey, actor);
            return;
        }
        if (plan.Supplies is { } supplies)
        {
            AdvancePreparation(goal, plan, supplies, actor);
            return;
        }

        int missing;
        RegisteredRecipes.EquipmentPlan? recipe = null;
        if (plan.Grant.kind == "wood")
            missing = plan.Grant.quantity - UsableWood(actor);
        else
        {
            recipe = RegisteredRecipes.PlanEquipment(actor, plan.Grant.itemId, ItemID.Wood, ItemID.Wood);
            missing = recipe?.Missing(actor) ?? 0;
        }
        if (plan.CommittedCraft || (plan.Grant.kind == "wood" && missing <= 0))
        {
            EndActivePlan("succeeded", "goal_confirmed", goal.hostSession.Length == 0 && plan.CommittedCraft
                ? $"已制作「{Lang.GetItemNameValue(plan.Grant.itemId)}」一件。"
                : "已按实际库存或成品确认目标。");
            return;
        }
        if (!plan.HasMore)
        {
            RequirePlanRevision(plan, "goal_not_met", "步骤已完成，实际状态仍未达到目标。");
            return;
        }

        string taskId = plan.BeginStep();
        try
        {
            switch (plan.NextSkill)
            {
                case "collect_wood":
                    int quantity = Math.Min(missing, plan.NextQuantity);
                    if (quantity <= 0)
                        CompletePlanStep(goal, plan, taskId, new("succeeded", "already_supplied", "已有足量木材，跳过采集。"));
                    else if (quantity > plan.WoodRemaining)
                        CompletePlanStep(goal, plan, taskId, new("failed", "budget", "采集额度已用尽。"));
                    else if (WoodCollection.AxeSlot(actor) < 0)
                        CompletePlanStep(goal, plan, taskId, new("failed", "no_tool", "背包没有可用斧头。"));
                    else
                    {
                        plan.WoodSpent += quantity;
                        BeginCollection(goal, actor, quantity, delegated: goal.hostSession.Length > 0, parentDeadline: plan.DeadlineTick,
                            taskId: taskId, harvestOrigin: plan.Origin, deliver: result =>
                            {
                                plan.WoodSpent += Math.Max(0, result.acquired - quantity);
                                CompletePlanStep(goal, plan, taskId, new(result.status == "failed" && result.committed
                                    ? "partial" : result.status, result.status == "succeeded" ? "harvest_confirmed" : "wood_shortfall",
                                    result.reason, result.committed, result));
                            });
                    }
                    break;
                case "pickup_item":
                    StartPlanPickup(goal, plan, actor, taskId, missing);
                    break;
                case "craft_item":
                    if (recipe == null)
                        CompletePlanStep(goal, plan, taskId, new("failed", "recipe_unavailable", "授权配方已不可用。"));
                    else
                    {
                        var craft = RegisteredRecipes.TryCraft(actor, Demo, plan.Grant.itemId, 1,
                            () => OwnsPlan(goal, plan) && plan.TaskId == taskId, Demo.Stop, recipe, findStation: true);
                        var request = new CraftingRequest(CraftingRequest.Craft, plan.Grant.itemId, 1);
                        if (RecipeCraftOrder.Prepare(actor, request, craft.StationPlan, point => InPlanRange(plan, point)) is { } approach)
                        {
                            approach.BindChild(taskId, goal.id, plan.DeadlineTick);
                            AttachWorldWork(goal, approach, (_, result, evidence) =>
                                CompletePlanStep(goal, plan, taskId, result with { Evidence = evidence }),
                                () => OwnsPlan(goal, plan) && plan.TaskId == taskId);
                            break;
                        }
                        CompletePlanStep(goal, plan, taskId, new(craft.completed ? "succeeded" : "failed",
                            craft.code, craft.message, craft.completed, craft));
                    }
                    break;
            }
        }
        catch (Exception exception)
        {
            Mod.Logger.Error($"[TPA-MP] Plan step {taskId}", exception);
            CompletePlanStep(goal, plan, taskId, new("unknown", "execution_exception", "步骤结果无法确认，请核对实际状态。", null));
        }
    }

    private void StartPlanPickup(Goal goal, PlanRun plan, Player actor, string taskId, int missing)
    {
        if (goal.DropReferences?.TryGetValue(plan.NextTarget!, out var drop) != true || drop == null ||
            Main.GameUpdateCount >= drop.Expires || !ReferenceEquals(Main.item[drop.Slot], drop.Instance) ||
            drop.Instance.type != ItemID.Wood || !MultiplayerPickup.IsNearby(actor, drop.Instance) ||
            !InPlanRange(plan, drop.Instance.Center))
        {
            CompletePlanStep(goal, plan, taskId, new("failed", "stale_target", "掉落物已失效，请重新观察。"));
            return;
        }
        int cap = Math.Min(plan.NextQuantity, Math.Min(missing, plan.WoodRemaining));
        if (drop.Instance.stack > cap)
        {
            CompletePlanStep(goal, plan, taskId, new("failed", "stack_budget", "当前整堆数量超出剩余缺口或额度。"));
            return;
        }
        if (!actor.ItemSpace(drop.Instance).CanTakeItemToPersonalInventory)
        {
            CompletePlanStep(goal, plan, taskId, new("failed", "inventory_full", "背包没有可用空间。"));
            return;
        }
        plan.WoodSpent += drop.Instance.stack;
        var order = new MultiplayerPickup(taskId, actor, drop.Slot) { QuantityLimit = drop.Instance.stack, PlanOrigin = plan.Origin };
        order.BindChild(taskId, goal.id, plan.DeadlineTick);
        AttachWorldWork(goal, order, (_, result, evidence) =>
            CompletePlanStep(goal, plan, taskId, result with { Evidence = evidence }),
            () => OwnsPlan(goal, plan) && plan.TaskId == taskId);
    }

    private void CompletePlanStep(Goal goal, PlanRun plan, string taskId, WorldWorkResult result)
    {
        if (!ReferenceEquals(activeGoal, goal) || !ReferenceEquals(goal.Plan, plan) || plan.TaskId != taskId) return;
        string skill = plan.NextSkill;
        plan.Record(taskId, result);
        if (plan.IsClosing || result.Status == "succeeded") return;
        if (plan.Supplies != null && plan.HasMore && result.Status is "failed" or "partial" &&
            result.Committed != null && result.ReasonCode is not ("deadline" or "authorization_lost"))
        {
            if (skill == "pickup_item" || result.ReasonCode == "shop_buy_partial")
            {
                plan.Reason = $"步骤未完成，按实际库存重算。{result.Description}";
                return;
            }
        }
        if (plan.Supplies != null && result.Status is "cancelled" or "partial")
            EndActivePlan(result.Status, result.ReasonCode, result.Description);
        else if (result.Status == "unknown")
            EndActivePlan("unknown", result.ReasonCode, result.Description);
        else if (result.ReasonCode is "stale_target" or "drop_changed" or "drop_out_of_range" or "drop_relocated" or
            "stack_budget" or "missing_material" or "missing_station" or "precommit_changed" or "wood_shortfall" or "hostile")
            RequirePlanRevision(plan, result.ReasonCode, result.Description);
        else
            EndActivePlan("failed", result.ReasonCode, result.Description);
    }

    private void RequirePlanRevision(PlanRun plan, string code, string description)
    {
        if (activeGoal is { hostSession.Length: 0 })
        {
            EndActivePlan("failed", code, description);
            return;
        }
        if (plan.Version >= MaxPlanVersions)
        {
            EndActivePlan("failed", "replan_limit", $"已达到重规划上限。{description}");
            return;
        }
        plan.Status = "replanning";
        plan.ReasonCode = code;
        plan.Reason = description;
        plan.ObservationTick = null;
    }

    private void EndActivePlan(string status, string code, string description)
    {
        if (activeGoal is not { Plan: { IsClosing: false } plan } goal) return;
        plan.IsClosing = true;
        if ((plan.Supplies != null || plan.Survey != null) && woodCollection != null) EndWoodCollection("cancelled", description);
        if (worldWork is { } work && ReferenceEquals(work.Goal, goal))
            FinishWorldWork(work, new("cancelled", code, description));
        if (woodCollection != null) EndWoodCollection("cancelled", description);
        SavePlanReceipt(goal, plan, status, code, description);
        ClearGoal();
    }

    private void EndPendingPlan(PendingModel pending, string status, string code, string description)
    {
        if (pending.goal.Plan is { } plan) SavePlanReceipt(pending.goal, plan, status, code, description);
        ClearPending();
    }

    private void SavePlanReceipt(Goal goal, PlanRun plan, string status, string code, string description)
    {
        plan.Status = status == "failed" && plan.Committed ? "partial" : status;
        plan.ReasonCode = code;
        if (plan.Supplies != null)
        {
            string summary = plan.PreparationSummary;
            if (summary.Length > 0)
                description = summary.EndsWith(description, StringComparison.Ordinal) ? summary : description + "。" + summary;
            if (plan.Growth == null) description += $"。木材额度余 {plan.WoodRemaining}";
        }
        string cleanDesc = CleanBody(description);
        plan.Reason = description;
        FinishAssistance(goal, plan.Status, description);
        planReceipt = new(goal, plan.Snapshot(goal.id, false), Environment.TickCount64 + 90_000);
        Remember(cleanDesc);
        if (Probe.ControllerValid && goal.controllerToken == Probe.ControllerToken)
            Probe.NotifyController($"[TPA {goal.id[..6]}] {cleanDesc}");
        Mod.Logger.Info($"[TPA-MP] Plan {JsonSerializer.Serialize(planReceipt.Evidence)}");
    }
}
