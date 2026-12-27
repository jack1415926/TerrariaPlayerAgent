using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace TerrariaPlayerAgent.Common;

internal static class CraftPlan
{
    internal readonly record struct Target(int Type, int Count);
    // Only ingredient allocations use this list. A named finished item may also be taken intact.
    internal static bool OrdinaryMaterial(int type) => type is ItemID.Wood or ItemID.StoneBlock or ItemID.Gel
        or ItemID.Torch or ItemID.WoodenArrow or ItemID.IronOre or ItemID.IronBar or ItemID.LeadOre or ItemID.LeadBar
        or ItemID.Cobweb or ItemID.Silk or ItemID.SandBlock or ItemID.Glass or ItemID.Bottle or ItemID.Mushroom;

    internal enum Kind { Take, Wood, Craft, DeployBench }
    internal sealed record Offer(Point Box, int Type, int Count);
    internal sealed record Step(Kind Action, int Type, int Count, Recipe? Recipe = null, Point Target = default,
        bool Final = false, IReadOnlyDictionary<int, int>? Allocation = null);
    private sealed class Budget
    {
        internal Dictionary<int, int> Stock = new();
        internal int[] Offers = [];
        internal List<Step> Steps = new();
        internal bool Bench;
        internal int Cost => Steps.Sum(s => s.Action is Kind.Wood ? 1000 + s.Count : s.Action is Kind.Take ? 100 : 1);
        internal Budget Fork() => new()
        {
            Stock = new(Stock), Offers = (int[])Offers.Clone(), Steps = new(Steps), Bench = Bench
        };
        internal void Add(int type, int count) => Stock[type] = Stock.GetValueOrDefault(type) + count;
        internal int Use(int type, int count)
        {
            int used = Math.Min(Stock.GetValueOrDefault(type), count);
            Add(type, -used);
            return count - used;
        }
    }

    internal static Step[]? Build(Player actor, int type, int count, Offer[] offers, Func<int, bool> hasStation,
        bool gather, Point? deploy, out string reason, out HashSet<int> needed, bool replenish = false,
        IReadOnlySet<int>? protectedSlots = null, IReadOnlyList<Target>? subsequent = null, bool refreshed = false,
        bool preparedOnly = false, IReadOnlySet<Recipe>? unreachable = null, MagicNetwork? network = null, bool preparation = false)
    {
        var initial = new Budget { Offers = offers.Select(o => o.Count).ToArray() };
        foreach (Item item in actor.inventory.Take(WorldChest.InventorySlots).Where((item, slot) => protectedSlots?.Contains(slot) != true && WorldChest.Available(item)))
            initial.Add(item.type, item.stack);
        if (network != null)
            foreach (var item in MagicNetwork.Available(network.Read(out _))) initial.Add(item.type, item.stack);
        // One bounded decision, all references point into the live registry.
        var registry = Main.recipe.Take(Recipe.numRecipes).Where(r => r != null && !r.Disabled).ToLookup(r => r.createItem.type);
        var recipes = new Dictionary<int, Recipe[]>();
        var offeredTypes = offers.Select(o => o.Type).ToHashSet();
        var byType = Enumerable.Range(0, offers.Length).ToLookup(i => offers[i].Type);
        int remaining = 1100;
        bool exhausted = false, cycle = false;
        bool Spend()
        {
            if (--remaining >= 0 && System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack()) return true;
            exhausted = true;
            return false;
        }
        var path = new HashSet<int>();
        var shortages = new HashSet<int>();
        // The same search budget covers alternatives, dependency chains and order lookahead.
        string gap = $"无法在当前授权和能力内准备 {Lang.GetItemNameValue(type)} 的材料或制作站";
        int gapDepth = int.MaxValue;

        void Missing(string message, int depth)
        {
            if (depth >= gapDepth) return;
            gapDepth = depth;
            gap = message;
        }

        Recipe[] Candidates(int output)
        {
            if (!recipes.TryGetValue(output, out Recipe[]? options))
            {
                options = registry[output].Where(r => RegisteredRecipes.UnsupportedReason(r) == null).ToArray();
                recipes.Add(output, options);
            }
            return options;
        }

        Budget? Produce(int output, int quantity, Budget source, int depth, bool final, bool preview = false)
        {
            if (!Spend()) return null;
            if (!path.Add(output)) { cycle = true; return null; }
            int bestFit = -1;
            Budget? best = null;
            try
            {
                foreach (Recipe recipe in Candidates(output))
                {
                    if (!Spend()) break;
                    if (unreachable?.Contains(recipe) == true)
                    {
                        Missing("已知站点没有满足全部制作站要求的可达位置", depth);
                        continue;
                    }
                    if (RegisteredRecipes.ConditionFailure(recipe, actor, refreshed, network) is string unmet)
                    {
                        Missing(unmet, depth);
                        continue;
                    }
                    int batch = recipe.createItem.stack;
                    if (final && quantity % batch != 0) continue;
                    int runs = 1 + (quantity - 1) / batch;
                    if (runs > CraftingRequest.MaxExecutions || (long)runs * batch > CraftingRequest.MaxQuantity) continue;
                    Budget state = source.Fork();
                    int absent = recipe.requiredTile.FirstOrDefault(t => !hasStation(t) &&
                        !(state.Bench && t == TileID.WorkBenches), -1);
                    if (absent >= 0)
                    {
                        if (absent != TileID.WorkBenches || deploy == null ||
                            recipe.requiredTile.Any(t => t != absent && !hasStation(t)) ||
                            Acquire(ItemID.WorkBench, 1, state, depth + 1) is not { } withBench)
                        {
                            Missing($"缺少已知可用制作站 {FacilityMemory.StationLabel(absent)}", depth);
                            continue;
                        }
                        state = withBench;
                        state.Bench = true;
                        state.Steps.Add(new(Kind.DeployBench, ItemID.WorkBench, 1, Target: deploy.Value));
                    }
                    var ingredients = recipe.requiredItem.Select(i => (Item: i, Types: recipe.acceptedGroups
                        .SelectMany(id => RecipeGroup.recipeGroups[id].ValidItems)
                        .Where(t => recipe.AcceptedByItemGroups(t, i.type)).Prepend(i.type).Distinct()
                        .Where(t => !preparation || OrdinaryMaterial(t)).ToArray()))
                        .OrderBy(i => i.Types.Length).ToArray();
                    (Budget State, Dictionary<int, int> Allocation)? Filled(int index, Budget current, Dictionary<int, int> allocation)
                    {
                        if (!Spend()) return null;
                        if (index == ingredients.Length) return (current, allocation);
                        var (ingredient, choices) = ingredients[index];
                        if (choices.Length == 0)
                        {
                            Missing($"准备清单未授权消耗 {ingredient.Name}", depth);
                            return null;
                        }
                        long total = (long)ingredient.stack * runs;
                        if (total > 999999) return null;
                        // Try one source type and then mixed owned stocks. Forks let later ingredients backtrack.
                        (Budget State, Dictionary<int, int> Allocation)? chosen = null;
                        foreach (int alternative in choices.OrderByDescending(t => current.Stock.GetValueOrDefault(t))
                            .ThenByDescending(offeredTypes.Contains))
                        {
                            if (exhausted) break;
                            if (Acquire(alternative, (int)total, current.Fork(), depth + 1) is not { } ready) continue;
                            var used = new Dictionary<int, int>(allocation) { [alternative] = allocation.GetValueOrDefault(alternative) + (int)total };
                            if (Filled(index + 1, ready, used) is { } done && (chosen == null || done.State.Cost < chosen.Value.State.Cost)) chosen = done;
                            if (chosen?.State.Cost == current.Cost) return chosen;
                        }
                        if (choices.Length > 1)
                        {
                            Budget mixed = current.Fork();
                            var used = new Dictionary<int, int>(allocation);
                            int missing = (int)total;
                            foreach (int alternative in choices)
                            {
                                int left = mixed.Use(alternative, missing);
                                used[alternative] = used.GetValueOrDefault(alternative) + missing - left;
                                missing = left;
                            }
                            foreach (int alternative in choices)
                            {
                                if (missing == 0) break;
                                int left = TakeKnown(alternative, missing, mixed);
                                used[alternative] = used.GetValueOrDefault(alternative) + missing - left;
                                missing = left;
                            }
                            if (missing == 0 && Filled(index + 1, mixed, used) is { } done && (chosen == null || done.State.Cost < chosen.Value.State.Cost))
                                chosen = done;
                        }
                        if (chosen == null && gapDepth == int.MaxValue)
                            Missing($"缺少 {ingredient.Name} 或可用替代材料，该步骤需要 {total} 个", depth);
                        return chosen;
                    }

                    if (Filled(0, state, new()) is not { } readyRecipe) continue;
                    Budget filled = readyRecipe.State;
                    filled.Steps.Add(new(Kind.Craft, output, runs * batch, recipe, Final: final, Allocation: readyRecipe.Allocation));
                    filled.Add(output, runs * batch);
                    int fit = 0;
                    if (final && !preview && subsequent is { Count: > 0 })
                    {
                        // Reserve each finished output. Forecasts never become a write grant.
                        var forecast = filled.Fork();
                        forecast.Use(output, quantity);
                        path.Remove(output);
                        foreach (var next in subsequent)
                        {
                            if (remaining < 550) break;
                            var possible = Produce(next.Type, next.Count, forecast, 0, true, preview: true);
                            if (possible == null) continue;
                            possible.Use(next.Type, next.Count);
                            forecast = possible;
                            fit++;
                        }
                        path.Add(output);
                    }
                    if (fit > bestFit || fit == bestFit && (best == null || filled.Cost < best.Cost))
                    {
                        best = filled;
                        bestFit = fit;
                    }
                    if (filled.Cost == source.Cost + 1 && (preview || !final || fit == (subsequent?.Count ?? 0))) break;
                }
                return best;
            }
            finally { path.Remove(output); }
        }

        int TakeKnown(int item, int need, Budget state)
        {
            foreach (int i in byType[item])
            {
                if (need == 0) break;
                if (state.Offers[i] <= 0) continue;
                int n = Math.Min(need, state.Offers[i]);
                state.Offers[i] -= n;
                need -= n;
                state.Steps.Add(new(Kind.Take, item, n, Target: offers[i].Box));
            }
            return need;
        }

        Budget? Acquire(int item, int quantity, Budget state, int depth)
        {
            if (!Spend()) return null;
            int need = state.Use(item, quantity);
            if (need == 0) return state;
            shortages.Add(item);
            need = TakeKnown(item, need, state);
            if (need == 0) return state;
            Budget? produced = preparedOnly && !(preparation && depth == 0) ? null : Produce(item, need, state, depth, false);
            if (produced != null && produced.Use(item, need) == 0) return produced;
            if (gather && item == ItemID.Wood && need <= WoodCollectionPolicy.MaxQuantity)
            {
                state.Steps.Add(new(Kind.Wood, item, need));
                return state;
            }
            if (gapDepth == int.MaxValue || preparedOnly)
                Missing($"缺少 {Lang.GetItemNameValue(item)}×{need}，已授权库存不足", depth);
            return null;
        }

        if (!replenish)
        {
            Recipe[] root = Candidates(type);
            if (root.Length == 0) gap = registry[type].Any()
                ? $"配方受限：{string.Join("、", registry[type].Select(r => RegisteredRecipes.Explain(RegisteredRecipes.UnsupportedReason(r)!)).Distinct())}"
                : "没有启用的注册配方";
            else if (!root.Any(r => count % r.createItem.stack == 0 && count / r.createItem.stack <= CraftingRequest.MaxExecutions))
                gap = $"无法按注册配方精确产出 {count} 个，请按这些每批产量重新下令：{string.Join("、", root.Select(r => r.createItem.stack).Distinct())}";
        }
        Budget? result = replenish ? Acquire(type, count, initial, 0) : Produce(type, count, initial, 0, true);
        needed = shortages;
        reason = exhausted && result == null ? "达到配方规划搜索上限，未证明材料不足" :
            cycle && result == null ? $"{gap}（已排除循环依赖）" : gap;
        return result?.Steps.ToArray();
    }
}
