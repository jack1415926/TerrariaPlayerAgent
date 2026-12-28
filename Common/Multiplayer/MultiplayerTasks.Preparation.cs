using System;
using System.Collections.Generic;
using System.Linq;
using Terraria;
using Terraria.ID;

namespace TerrariaPlayerAgent.Common;

public sealed partial class MultiplayerTasks
{
    internal sealed record PurchaseGrant(WorldNpcShop.ObservedNpc Npc, string Shop, int Type, int Count);
    internal sealed record Preparation(CraftPlan.Target[] Targets, WorldChest[] Sources, WorldChest? Destination,
        Player? Recipient, bool Equip, bool ReturnStock, bool PreparedOnly, PurchaseGrant? Purchase)
    {
        private readonly (WorldChest Box, string Name)[] bindings = Sources.Append(Destination)
            .OfType<WorldChest>().Select(b => (b, b.Name)).ToArray();

        internal bool Bound => bindings.All(b => WorldChest.Read(b.Box.Tile) == b.Box && b.Box.Name == b.Name);
    }

    private string StartPreparation(string text, Player actor, CraftPlan.Target[] targets, WorldChest[] sources,
        WorldChest? destination, Player? recipient, bool equip, bool returnStock, bool prepared, int budget, PurchaseGrant? buy, AssistPermit? permit = null, GrowthUpgrade? growth = null, bool awaitInvasion = false)
    {
        // A retained raw stack is reserved by slot. Let recipes use its excess before
        // reserving the balance, otherwise a single large stack can trigger needless chopping.
        if (destination == null && recipient == null)
            targets = targets.OrderBy(t => CraftPlan.OrdinaryMaterial(t.Type)).ToArray();
        var plan = new PlanRun(new("prepare", 0, targets.Length, budget), actor.Center)
        {
            AwaitInvasion = awaitInvasion,
            Growth = growth,
            Supplies = new(targets, sources, destination, recipient, equip, returnStock, prepared, buy)
        };
        Goal goal = CreateGoal(text, "") with { Plan = plan, Deadline = plan.DeadlineMs, Assistance = permit };
        List<PlanStep> steps = [];
        if (buy != null) steps.Add(new("buy_from_npc", buy.Count));
        int wood = targets.FirstOrDefault(t => t.Type == ItemID.Wood).Count;
        if (budget > 0 && wood > 0 && sources.Length == 0)
            steps.Add(new("pickup_item", Math.Min(budget, wood), "wood"));
        steps.Add(new("prepare_batch", targets.Length));
        plan.Install(Guid.NewGuid().ToString("N"), "", steps.ToArray());
        StopGoal();
        activeGoal = goal;
        if (growth != null) return $"[TPA {goal.id[..6]}] 已接成长计划。";
        return $"[TPA {goal.id[..6]}] 已接准备清单 {targets.Length} 项，按缺口执行，拾取和补采共限 {budget} 木材。";
    }

    private void AdvancePreparation(Goal goal, PlanRun plan, Preparation supplies, Player actor)
    {
        if (!plan.HasMore)
        {
            if (plan.Growth is { } upgrade)
            {
                bool verified = upgrade.Verified(actor, out string evidence);
                EndActivePlan(verified ? "succeeded" : "partial", verified ? "growth_confirmed" : "growth_unverified",
                    (verified ? "成长已核验：" : "未核实预期提升：") + evidence);
                return;
            }
            EndActivePlan("succeeded", "goal_confirmed", plan.PreparationSummary);
            return;
        }
        string task = plan.BeginStep();
        bool Owns() => OwnsPlan(goal, plan) && plan.TaskId == task && supplies.Bound;
        void Attach(WorldWorkOrder order)
        {
            order.BindChild(task, goal.id, plan.DeadlineTick);
            AttachWorldWork(goal, order, (_, result, evidence) =>
            {
                CompletePlanStep(goal, plan, task, result with { Evidence = evidence });
            }, Owns);
        }

        try
        {
            if (!Owns())
            {
                CompletePlanStep(goal, plan, task, new("cancelled", "binding_changed", "授权箱名称或实例变化，准备已取消"));
                return;
            }
            if (plan.NextSkill == "buy_from_npc" && supplies.Purchase is { } buy)
            {
                int target = supplies.Targets.Single(t => t.Type == buy.Type).Count;
                int Missing() => supplies.Equip && CraftBatchOrder.Worn(actor, buy.Type) ? 0 :
                    Math.Max(0, target - CraftBatchOrder.Stock(actor, buy.Type, supplies.Destination == null && supplies.Recipient == null));
                int quantity = Math.Min(buy.Count, Missing());
                if (quantity == 0)
                    CompletePlanStep(goal, plan, task, new("succeeded", "already_supplied", "已有足量成品，跳过采购"));
                else
                    Attach(new NpcShopOrder(actor, buy.Npc, "buy", buy.Shop, buy.Type, quantity) { RemainingNeed = Missing });
                return;
            }
            if (plan.NextSkill == "pickup_item")
            {
                int missing = supplies.Targets.Single(t => t.Type == ItemID.Wood).Count - UsableWood(actor);
                int slot = MultiplayerPickup.NearbySlots(actor).FirstOrDefault(i => Main.item[i].type == ItemID.Wood &&
                    Main.item[i].stack <= Math.Min(missing, plan.NextQuantity) && InPlanRange(plan, Main.item[i].Center), -1);
                if (slot < 0)
                    CompletePlanStep(goal, plan, task, new("succeeded", "skip_pickup", "没有符合缺口和额度的整堆木材"));
                else
                {
                    goal.DropReferences = new() { ["wood"] = new(slot, Main.item[slot], ItemID.Wood, Main.GameUpdateCount + DropReferenceTicks) };
                    StartPlanPickup(goal, plan, actor, task, missing);
                }
                return;
            }
            string? Gather(int quantity, AutonomousCraft child)
            {
                if (!Owns() || woodCollection != null) return "补采授权已失效或采集任务仍在运行";
                if (quantity > plan.WoodRemaining) return $"需补采 {quantity} 木材，剩余额度 {plan.WoodRemaining}";
                plan.WoodSpent += quantity;
                BeginCollection(goal, actor, quantity, parentDeadline: Math.Min(plan.DeadlineTick, child.Deadline), harvestOrigin: plan.Origin,
                    deliver: result =>
                    {
                        if (plan.TaskId != task) return;
                        plan.WoodSpent += Math.Max(0, result.acquired - quantity);
                        child.RecordHarvest(result);
                        if (result.status != "succeeded") plan.Reason = result.reason;
                    });
                return null;
            }
            Attach(new CraftBatchOrder(task, actor, supplies.Targets, supplies.Sources, supplies.Destination,
                supplies.Recipient, supplies.Equip, supplies.ReturnStock, supplies.PreparedOnly, replenish: true)
            {
                Preparation = true, Growth = plan.Growth, Gather = plan.Grant.woodBudget > 0 ? Gather : null
            });
        }
        catch (Exception ex)
        {
            Mod.Logger.Error($"[TPA-MP] Preparation step {task}", ex);
            CompletePlanStep(goal, plan, task, new("unknown", "preparation_error", "准备结果未知，请核对库存", null));
        }
    }
}
