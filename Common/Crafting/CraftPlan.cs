using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace TerrariaPlayerAgent.Common;

internal static class CraftPlan
{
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
        bool gather, Point? deploy, out string reason, out HashSet<int> needed, bool replenish = false)
    {
        var initial = new Budget { Offers = offers.Select(o => o.Count).ToArray() };
        foreach (Item item in actor.inventory.Take(WorldChest.InventorySlots).Where(WorldChest.Available))
            initial.Add(item.type, item.stack);
        var recipes = new Dictionary<int, Recipe[]>();
        var path = new HashSet<int>();
        var shortages = new HashSet<int>();
        int remaining = 1100;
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
                options = RegisteredRecipes.RecipesFor(output).Where(r => !r.Disabled && r.requiredTile.Count <= 1 &&
                    RegisteredRecipes.UnsupportedReason(r) == null).Take(32).ToArray();
                recipes.Add(output, options);
            }
            return options;
        }

        Budget? Produce(int output, int quantity, Budget source, int depth, bool final)
        {
            if (depth > 6 || remaining-- <= 0 || source.Steps.Count >= 32 || !path.Add(output)) return null;
            Budget? best = null;
            try
            {
                foreach (Recipe recipe in Candidates(output))
                {
                    if (remaining-- <= 0) break;
                    int batch = recipe.createItem.stack;
                    if (final && quantity % batch != 0) continue;
                    int runs = (quantity + batch - 1) / batch;
                    if (runs > CraftingRequest.MaxExecutions || (long)runs * batch > CraftingRequest.MaxQuantity) continue;
                    Budget state = source.Fork();
                    if (recipe.requiredTile.Count == 1 && !hasStation(recipe.requiredTile[0]) &&
                        !(state.Bench && recipe.requiredTile[0] == TileID.WorkBenches))
                    {
                        if (recipe.requiredTile[0] != TileID.WorkBenches || deploy == null ||
                            Acquire(ItemID.WorkBench, 1, state, depth + 1) is not { } withBench)
                        {
                            Missing($"缺少已知可用制作站 {FacilityMemory.StationLabel(recipe.requiredTile[0])}", depth);
                            continue;
                        }
                        state = withBench;
                        state.Bench = true;
                        state.Steps.Add(new(Kind.DeployBench, ItemID.WorkBench, 1, Target: deploy.Value));
                    }
                    var ingredients = recipe.requiredItem.Select(i => (Item: i, Types: recipe.acceptedGroups
                        .SelectMany(id => RecipeGroup.recipeGroups[id].ValidItems)
                        .Where(t => recipe.AcceptedByItemGroups(t, i.type)).Prepend(i.type).Distinct().Take(16).ToArray()))
                        .OrderBy(i => i.Types.Length).ToArray();
                    (Budget State, Dictionary<int, int> Allocation)? Filled(int index, Budget current, Dictionary<int, int> allocation)
                    {
                        if (remaining-- <= 0) return null;
                        if (index == ingredients.Length) return (current, allocation);
                        var (ingredient, choices) = ingredients[index];
                        long total = (long)ingredient.stack * runs;
                        if (total > 999999) return null;
                        // Try one source type and then mixed owned stocks. Forks let later ingredients backtrack.
                        (Budget State, Dictionary<int, int> Allocation)? chosen = null;
                        foreach (int alternative in choices.OrderByDescending(t => current.Stock.GetValueOrDefault(t)))
                        {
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
                        if (chosen == null) Missing($"缺少 {ingredient.Name} 或可用替代材料，该步骤需要 {total} 个", depth);
                        return chosen;
                    }

                    if (Filled(0, state, new()) is not { } readyRecipe || readyRecipe.State.Steps.Count >= 32) continue;
                    Budget filled = readyRecipe.State;
                    filled.Steps.Add(new(Kind.Craft, output, runs * batch, recipe, Final: final, Allocation: readyRecipe.Allocation));
                    filled.Add(output, runs * batch);
                    if (best == null || filled.Cost < best.Cost) best = filled;
                }
                return best;
            }
            finally { path.Remove(output); }
        }

        int TakeKnown(int item, int need, Budget state)
        {
            for (int i = 0; i < offers.Length && need > 0 && state.Steps.Count < 32; i++)
            {
                if (offers[i].Type != item || state.Offers[i] <= 0) continue;
                int n = Math.Min(need, state.Offers[i]);
                state.Offers[i] -= n;
                need -= n;
                state.Steps.Add(new(Kind.Take, item, n, Target: offers[i].Box));
            }
            return need;
        }

        Budget? Acquire(int item, int quantity, Budget state, int depth)
        {
            if (remaining-- <= 0 || depth > 7) return null;
            int need = state.Use(item, quantity);
            if (need == 0) return state;
            shortages.Add(item);
            need = TakeKnown(item, need, state);
            if (need == 0) return state;
            Budget? produced = Produce(item, need, state, depth, false);
            if (produced != null && produced.Use(item, need) == 0) return produced;
            if (gather && item == ItemID.Wood && need <= WoodCollectionPolicy.MaxQuantity && state.Steps.Count < 32)
            {
                state.Steps.Add(new(Kind.Wood, item, need));
                return state;
            }
            Missing($"缺少 {Lang.GetItemNameValue(item)}×{need}，已知来源不足或依赖超出可执行范围", depth);
            return null;
        }

        if (!replenish)
        {
            Recipe[] root = Candidates(type);
            if (root.Length == 0) gap = "没有可执行的启用配方，可能需要尚未支持的环境、自定义回调或多个同时邻接的站点";
            else if (!root.Any(r => count % r.createItem.stack == 0 && count / r.createItem.stack <= CraftingRequest.MaxExecutions))
                gap = $"无法按注册配方精确产出 {count} 个，请按这些每批产量重新下令：{string.Join("、", root.Select(r => r.createItem.stack).Distinct())}";
        }
        Budget? result = replenish ? Acquire(type, count, initial, 0) : Produce(type, count, initial, 0, true);
        needed = shortages;
        reason = remaining <= 0 && result == null ? "达到配方规划搜索上限，需要更明确的材料或制作站" : gap;
        return result?.Steps.ToArray();
    }
}
