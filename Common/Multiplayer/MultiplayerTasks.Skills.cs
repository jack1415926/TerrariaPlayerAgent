using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Terraria;
using Terraria.ModLoader;

namespace TerrariaPlayerAgent.Common;

public sealed partial class MultiplayerTasks
{
    internal const int SkillProtocolVersion = 1;
    private sealed record SkillReceipt<T>(Goal Goal, T Evidence, long Until);
    private SkillReceipt<WoodCollection.Result>? woodReceipt;
    private SkillReceipt<RegisteredRecipes.CraftResult>? craftReceipt;
    private sealed record Parameter(string Name, int Min = 0, int Max = 0, bool Optional = false, bool Reference = false, int TextLimit = 0)
    {
        private int Maximum => Name == "item_id" ? ItemLoader.ItemCount - 1 : Max;
        internal object Describe() => new
        {
            name = Name, type = Reference || TextLimit > 0 ? "string" : "integer", required = !Optional,
            min = Reference || TextLimit > 0 ? null : (int?)Min,
            max = Reference || TextLimit > 0 ? null : (int?)Maximum,
            maxLength = TextLimit > 0 ? (int?)TextLimit : null
        };
        internal bool Valid(JsonElement value) => Reference
            ? value.ValueKind == JsonValueKind.String && Guid.TryParseExact(value.GetString(), "N", out _)
            : TextLimit > 0 ? value.ValueKind == JsonValueKind.String &&
                value.GetString() is { Length: > 0 } typed && typed.Length <= TextLimit && !typed.Any(char.IsControl)
            : value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int number) && number >= Min && number <= Maximum;
    }

    private sealed record Skill(string Id, string Description, string Mode, Parameter[] Parameters,
        Func<Goal, bool> Permitted, Func<MultiplayerTasks, SkillCall, object> Execute)
    {
        internal bool Write => Mode != "read";
        internal bool Validate(JsonElement arguments) => ValidateParameters(Parameters, arguments);
    }

    private static bool ValidateParameters(Parameter[] parameters, JsonElement arguments)
    {
        if (arguments.ValueKind != JsonValueKind.Object) return false;
        int seen = 0;
        foreach (var argument in arguments.EnumerateObject())
        {
            int index = Array.FindIndex(parameters, p => p.Name == argument.Name);
            if (index < 0 || (seen & (1 << index)) != 0 || !parameters[index].Valid(argument.Value)) return false;
            seen |= 1 << index;
        }
        for (int i = 0; i < parameters.Length; i++)
            if (!parameters[i].Optional && (seen & (1 << i)) == 0) return false;
        return true;
    }

    private readonly record struct SkillCall(Request Request, Goal Goal, PendingModel? Pending, Player Actor, JsonElement Arguments)
    {
        internal object Read(object data) => new { Request.id, ok = true, accepted = true, data };
        internal int Int(string name) => Arguments.GetProperty(name).GetInt32();
        internal int? OptionalInt(string name) => Arguments.TryGetProperty(name, out var value) ? value.GetInt32() : null;
    }

    private static readonly Skill[] Skills =
    [
        new("query_state", "Read AI vitals, motion and current task.", "read", [], _ => true,
            (tasks, call) => call.Read(new
            {
                life = call.Actor.statLife, maxLife = call.Actor.statLifeMax2, mana = call.Actor.statMana,
                maxMana = call.Actor.statManaMax2, x = call.Actor.Center.X, y = call.Actor.Center.Y,
                vx = call.Actor.velocity.X, vy = call.Actor.velocity.Y, heldItem = call.Actor.HeldItem.type,
                gear = call.Actor.armor.Take(10).Select((item, slot) => new { slot, item.type, item.prefix }).Where(i => i.type > 0),
                taskId = tasks.CurrentGoalId, activity = tasks.Activity, inputOwner = tasks.InputOwner,
                decision = tasks.DecisionSnapshot(),
                lastSkillResult = tasks.PickupResult(call.Goal) ?? (object?)tasks.WoodResult(call.Goal, call.Pending) ??
                    (ReferenceEquals(tasks.activeGoal, call.Goal) ? tasks.committedCraft : null)
            })),
        new("query_inventory", "Read AI inventory totals and usable quantities.", "read", [], _ => true,
            (_, call) => call.Read(call.Actor.inventory.Take(58).Select((item, slot) => new
            {
                slot, item.type, name = item.Name, total = item.stack, protectedItem = item.favorited,
                usable = slot < WorldChest.InventorySlots && WorldChest.Available(item) ? item.stack : 0
            }).Where(i => i.total > 0 && i.type > 0).ToArray())),
        new("query_facilities", "Read nearby facilities and historical observations; chest contents are excluded.", "read", [], _ => true,
            (_, call) => call.Read(FacilityMemory.Current.DescribeForSkill(call.Actor))),
        new("query_nearby_items", "List nearby drops. Use a returned target_id for authorized pickup.", "read", [], _ => true,
            (tasks, call) => call.Read(tasks.ObserveSkillDrops(call.Goal, call.Actor))),
        new("query_recipe", "Read registered recipes for an item.", "read", [new("item_id", 1)], _ => true,
            (tasks, call) => tasks.ExecuteRecipeSkill(call.Request, new(CraftingRequest.Query, call.Int("item_id")), call.Pending)),
        new("pickup_item", "Collect one previously observed stack of the player-authorized type.", "continuous",
            [new("target_id", Reference: true)], goal => goal.pickupItemType.HasValue,
            (tasks, call) => tasks.ExecutePickupSkill(call)),
        new("collect_wood", "Collect the exact wood quantity delegated by the player.", "continuous",
            [new("quantity", 1, WoodCollectionPolicy.MaxQuantity)], goal => goal.woodAmount.HasValue,
            (tasks, call) => tasks.ExecuteWoodSkill(call.Request, call.Int("quantity"), call.Pending)),
        new("craft_item", "Craft the exact delegated item and quantity. The server can approach a known crafting station before committing.", "transaction",
            [new("item_id", 1), new("quantity", 1, CraftingRequest.MaxQuantity, Optional: true)],
            goal => goal.RecipeRequest?.Action == CraftingRequest.Craft,
            (tasks, call) => tasks.ExecuteRecipeSkill(call.Request,
                new(CraftingRequest.Craft, call.Int("item_id"), call.OptionalInt("quantity")), call.Pending))
    ];

    internal object DispatchSkill(Request request, string command, JsonElement root)
    {
        if (!root.TryGetProperty("version", out var version) || version.ValueKind != JsonValueKind.Number ||
            !version.TryGetInt32(out int protocol) || protocol != SkillProtocolVersion)
            return SkillDenied(request, "unsupported_version", "不支持该技能协议版本。");
        if (command is "skill-status" or "skill-cancel")
            return SkillTaskRequest(request, command, root);

        PendingModel? pending = pendingModel is { } candidate && MatchesPendingRequest(candidate, request) ? candidate : null;
        Goal? goal = pending?.goal ?? (OwnsModelGoal(request) ? activeGoal : null);
        if (goal == null || Demo.Actor is not { } actor)
            return SkillDenied(request, "authorization_lost", "目标或宿主授权已失效。");
        if (command == "skill-list")
            return new
            {
                request.id, ok = true, accepted = true, version = SkillProtocolVersion,
                authorization = new { goal.pickupItemType, goal.woodAmount, goal.planAuthorization, recipe = goal.RecipeRequest?.Command },
                skills = Skills.Select(skill => new
                {
                    id = skill.Id, description = skill.Description, mode = skill.Mode,
                    allowed = skill.Permitted(goal), ready = SkillReady(skill, goal, actor),
                    planAllowed = goal.Plan is { } plan && PlanAllows(plan, skill.Id),
                    parameters = skill.Parameters.Select(p => p.Describe()).ToArray()
                }).ToArray()
            };
        Skill? definition = root.TryGetProperty("skill", out var name) && name.ValueKind == JsonValueKind.String
            ? Array.Find(Skills, skill => skill.Id == name.GetString()) : null;
        if (definition == null) return SkillDenied(request, "unknown_skill", "技能未开放。");
        if (!root.TryGetProperty("arguments", out var arguments) || !definition.Validate(arguments))
            return SkillDenied(request, "invalid_arguments", "技能参数无效。");
        if (!definition.Permitted(goal))
            return SkillDenied(request, "not_authorized", "玩家未授权此技能。");
        if (definition.Write && !CanOrderChest(Probe.ControllerSlot, actor))
            return SkillDenied(request, "authorization_lost", "需要存活的控制者和 AI。");
        if (definition.Write && SafetyOwnsInputs)
            return SkillDenied(request, "input_busy", "安全动作占用输入，请等待原生动作结束。");
        return definition.Execute(this, new(request, goal, pending, actor, arguments));
    }

    private bool SafetyOwnsInputs => survivalUse != null || companion.OwnsDefenseInput(Demo) || companion.OwnsRetreatInput(Demo);

    private bool? SkillReady(Skill skill, Goal goal, Player actor)
    {
        if (!skill.Permitted(goal)) return false;
        if (!skill.Write) return true;
        if (!CanOrderChest(Probe.ControllerSlot, actor) || SafetyOwnsInputs) return false;
        if (skill.Id == "collect_wood") return WoodCollection.AxeSlot(actor) >= 0;
        // Target and recipe conditions are evaluated on demand with the proposed parameters.
        return null;
    }

    private bool ReceiptScopeValid(Goal goal, long until) =>
        Environment.TickCount64 < until && MatchesIdentity(goal) && goal.Lease == HostLease.Generation &&
        TryHost(out string session) && session == goal.hostSession;

    private static object SkillDenied(Request request, string reasonCode, string reply) =>
        new { request.id, ok = true, accepted = false, reasonCode, reply };
}
