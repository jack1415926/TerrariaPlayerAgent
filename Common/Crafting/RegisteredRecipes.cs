using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.ModLoader.Core;

namespace TerrariaPlayerAgent.Common;

internal static partial class RegisteredRecipes
{
    internal sealed record IngredientGroup(int id, string name, int[] itemTypes);
    internal sealed record Ingredient(int itemType, string name, int quantity, int inventoryQuantity,
        int matchingInventoryQuantity, IngredientGroup[] groups);
    internal sealed record Station(int tileType, string? name);
    internal sealed record RecipeDetails(int quantity, Ingredient[] ingredients, Station[] stations, string[] conditions,
        string availability);
    internal sealed record QueryResult(int itemType, string name, int totalRecipes, int disabledRecipes, RecipeDetails[] recipes)
    {
        public bool accepted => true;
        public bool started => true;
        public bool completed => true;
        public string code => totalRecipes == 0 ? "no_recipe" : "queried";
    }
    internal sealed record MaterialUsed(int itemType, string name, int quantity);
    internal sealed record Placement(int inventorySlot, int quantity, int prefix);
    internal sealed record CraftOutput(int itemType, string name, int quantity, Placement[] placements)
    {
        public int inventorySlot => placements[0].inventorySlot;
        public int prefix => placements[0].prefix;
    }
    internal sealed record CraftResult(int itemType, bool accepted, bool started, string code, string message,
        CraftOutput? output = null, MaterialUsed[]? consumed = null, int executions = 0)
    {
        public bool completed => output != null;
        internal EquipmentPlan? StationPlan { get; init; }
    }

    internal sealed record EquipmentPlan(Recipe Recipe, int? MaterialLimit, IReadOnlyDictionary<int, int>? Allocation = null,
        IReadOnlySet<int>? ProtectedSlots = null, MagicNetwork? Network = null)
    {
        internal int? StationTile => Recipe.requiredTile.Count == 0 ? null : Recipe.requiredTile[0];
        internal string StationLabel => string.Join("、", Recipe.requiredTile.Select(t => StationName(t) ?? $"#{t}"));

        // Equipment planning currently admits a single ingredient, so no reservations overlap.
        internal int Missing(Player actor)
        {
            Item ingredient = Recipe.requiredItem[0];
            int available = actor.inventory.Take(MainInventorySlots)
                .Where(slot => !slot.favorited && (MaterialLimit == null || slot.type == MaterialLimit) &&
                    MatchesIngredient(Recipe, ingredient, slot)).Sum(slot => slot.stack);
            return Math.Max(0, ingredient.stack - available);
        }

        internal string? CheckStation(Player actor) =>
            StationRequirement(Recipe, actor, StationTile.HasValue && RefreshStations(actor));
    }

    private const int MainInventorySlots = 50;
    private const int QueryLimit = 24;
    private static readonly FieldInfo? CreationHooks = ItemHook("HookOnCreate");
    private static readonly FieldInfo? CanStackHooks = ItemHook("HookCanStack");
    private static readonly FieldInfo? OnStackHooks = ItemHook("HookOnStack");
    private static readonly PropertyInfo? ConsumeHooks = typeof(Recipe).GetProperty("ConsumeIngredientHooks", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly PropertyInfo? CraftHooks = typeof(Recipe).GetProperty("OnCraftHooks", BindingFlags.Instance | BindingFlags.NonPublic);

    private static FieldInfo? ItemHook(string name) => typeof(ItemLoader).GetField(name, BindingFlags.Static | BindingFlags.NonPublic);

    internal static Recipe[] RecipesFor(int itemType) => Main.recipe.Take(Recipe.numRecipes)
        .Where(recipe => recipe != null && recipe.createItem.type == itemType).ToArray();

    internal static EquipmentPlan? PlanEquipment(Player actor, int itemType, int gatherableMaterial, int? materialLimit)
    {
        var sample = new Item(gatherableMaterial);
        return RecipesFor(itemType)
            .Where(recipe => !recipe.Disabled && recipe.createItem.stack == 1 && recipe.createItem.maxStack == 1 &&
                recipe.requiredItem.Count == 1 && recipe.requiredTile.Count <= 1 &&
                UnsupportedReason(recipe) == null && MatchesIngredient(recipe, recipe.requiredItem[0], sample))
            .Select(recipe => new EquipmentPlan(recipe, materialLimit))
            .MinBy(plan => plan.Missing(actor));
    }

    internal static QueryResult Query(Player actor, int itemType)
    {
        Recipe[] registered = RecipesFor(itemType);
        Recipe[] enabled = registered.Where(recipe => !recipe.Disabled).ToArray();
        Item[] inventory = actor.inventory.Take(MainInventorySlots).ToArray();
        int[] stacks = inventory.Select(item => item.stack).ToArray();
        Recipe[] visible = enabled.Take(QueryLimit).ToArray();
        bool checkedStations = visible.Any(NeedsAdjacency) && RefreshStations(actor);

        return new QueryResult(itemType, Lang.GetItemNameValue(itemType), enabled.Length, registered.Length - enabled.Length,
            visible.Select(recipe => new RecipeDetails(recipe.createItem.stack,
                recipe.requiredItem.Select(item => new Ingredient(item.type, item.Name, item.stack,
                    inventory.Where(slot => slot.type == item.type).Sum(slot => slot.stack),
                    inventory.Where(slot => !slot.favorited && MatchesIngredient(recipe, item, slot)).Sum(slot => slot.stack),
                    recipe.acceptedGroups.Where(id => RecipeGroup.recipeGroups.TryGetValue(id, out var group) && group.ContainsItem(item.type))
                        .Select(id => new IngredientGroup(id, RecipeGroup.recipeGroups[id].GetText(),
                            RecipeGroup.recipeGroups[id].ValidItems.Order().ToArray())).ToArray())).ToArray(),
                recipe.requiredTile.Select(tile => new Station(tile, StationName(tile))).ToArray(),
                recipe.Conditions.Select(condition => condition.Description.Value).ToArray(),
                UnsupportedReason(recipe) ?? ConditionFailure(recipe, actor, checkedStations) ?? StationRequirement(recipe, actor, checkedStations) ??
                    (ReserveIngredients(recipe, inventory, stacks, 1, out _) == null ? "missing_material" : "requirements_met")))
            .ToArray());
    }

    internal static string Describe(QueryResult result)
    {
        if (result.totalRecipes == 0) return $"[TPA] 没有启用的{result.name}配方。";

        string DescribeRecipe(RecipeDetails recipe)
        {
            var materials = recipe.ingredients.Select(item =>
                $"{item.name}×{item.quantity}（背包 {item.inventoryQuantity}" +
                (item.groups.Length > 0
                    ? $"，{string.Join(" / ", item.groups.Select(group => group.name))}共 {item.matchingInventoryQuantity}"
                    : "") + "）");
            var stations = recipe.stations.Select(station => $"制作站 #{station.tileType}" +
                (station.name == null ? "" : $"（{station.name}）"));
            var requirements = materials.Concat(stations).Concat(recipe.conditions);
            string availability = recipe.availability switch
            {
                "requirements_met" => "",
                "missing_material" => "，材料不足",
                "missing_station" => "，缺少制作站",
                "station_check_unavailable" => "，制作站待确认",
                _ => $"，{Explain(recipe.availability)}"
            };
            return $"{result.name}×{recipe.quantity}：{string.Join("、", requirements)}{availability}";
        }

        const int preview = 4;
        return "[TPA] 已注册配方：" + string.Join("；", result.recipes.Take(preview).Select(DescribeRecipe)) +
            (result.totalRecipes > preview ? $"；另有 {result.totalRecipes - preview} 条" : "") +
            (result.disabledRecipes > 0 ? $"；禁用 {result.disabledRecipes} 条" : "") + "。";
    }

    internal static string Explain(string code) => code switch
    {
        "unsupported_condition" => "条件依赖未验证的玩家或模组上下文 (unsupported_condition)",
        "unsupported_recipe_hook" => "制作回调可能写入外部状态 (unsupported_recipe_hook)",
        "unsupported_consumption_hook" => "无法核定材料消耗回调 (unsupported_consumption_hook)",
        "unsupported_global_creation" or "unsupported_item_creation" => $"成品创建回调未经验证 ({code})",
        "unsupported_item_hook" or "unsupported_hook" or "unsupported_prefix_hook" => $"前缀或堆叠回调未经验证 ({code})",
        "unsupported_recipe" => "材料、配方组或产出规格无法执行",
        "hook_contract_unavailable" => "无法核对安装版本的制作回调",
        _ => code
    };

    internal static CraftResult TryCraft(Player actor, DemoPlayerSystem demo, int itemType, int? quantity,
        Func<bool> ownsActor, Action? beforeCommit, EquipmentPlan? plan = null, bool findStation = false)
    {
        CraftResult Failure(string code, string message, bool accepted = true, bool started = true) =>
            new(itemType, accepted, started, code, message);

        const string notReady = "[TPA] 请等待 AI 停止使用物品，并确认它仍由你控制。";
        if (!ownsActor() || actor.dead) return Failure("invalid_owner", notReady, false, false);
        if (actor.itemAnimation > 0 || demo.AttackInputActive) return Failure("actor_busy", notReady, started: false);
        if (Main.netMode != NetmodeID.Server || quantity is < 1 or > CraftingRequest.MaxQuantity)
            return Failure("invalid_request", "[TPA] 无法执行该制作请求。", false, false);

        Recipe[] recipes = RecipesFor(itemType)
            .Where(recipe => !recipe.Disabled && (plan == null || ReferenceEquals(recipe, plan.Recipe))).ToArray();
        string name = Lang.GetItemNameValue(itemType);
        if (recipes.Length == 0) return Failure("no_recipe", $"[TPA] 没有启用的{name}配方。");

        var network = plan?.Network;
        CraftResult? failure = null;
        CraftResult? stationCandidate = null;
        Item[]? inventoryAfter = null;
        CraftResult? prepared = null;
        try
        {
            bool checkedStations = recipes.Any(NeedsAdjacency) && RefreshStations(actor);
            Item[] before = actor.inventory.Take(MainInventorySlots)
                .Concat(network?.Ingredients(plan!.Allocation!) ?? []).ToArray();
            int[] stacks = before.Select(item => item.stack).ToArray();
            int[] types = before.Select(item => item.type).ToArray();
            int[] prefixes = before.Select(item => item.prefix).ToArray();
            var expected = before.Select(i => i.Clone()).ToArray();

            foreach (Recipe recipe in recipes)
            {
                int perExecution = recipe.createItem.stack;
                if (UnsupportedReason(recipe) is { } unsupported)
                {
                    failure ??= Failure(unsupported, $"[TPA] 该配方无法在服务端安全执行（{Explain(unsupported)}）。");
                    continue;
                }
                if (ConditionFailure(recipe, actor, checkedStations, network) is string condition)
                {
                    failure ??= Failure("condition_unmet", condition);
                    continue;
                }
                int requested = quantity ?? perExecution;
                if (requested % perExecution != 0)
                {
                    failure ??= Failure("inexact_quantity", $"[TPA] 这条配方每次产出 {perExecution} 个，无法恰好制作 {requested} 个。");
                    continue;
                }
                int executions = requested / perExecution;
                if (requested > CraftingRequest.MaxQuantity || executions > CraftingRequest.MaxExecutions)
                {
                    failure = Failure("batch_limit",
                        $"[TPA] 单次请求最多产出 {CraftingRequest.MaxQuantity} 个、执行 {CraftingRequest.MaxExecutions} 次配方。");
                    continue;
                }
                if (StationRequirement(recipe, actor, checkedStations, network) is { } stationError)
                {
                    string stations = string.Join("、", recipe.requiredTile.Where(tile =>
                            !checkedStations || tile < 0 || tile >= actor.adjTile.Length || !actor.adjTile[tile])
                        .Select(tile => StationName(tile) ?? $"#{tile}"));
                    failure = Failure(stationError, stationError == "missing_station"
                        ? $"[TPA] 请让 AI 靠近制作站（{stations}）。" : "[TPA] 当前无法检查 AI 的制作站。");
                    if (findStation && stationError == "missing_station" && recipe.requiredTile.Count > 0 &&
                        plan?.Allocation == null && ReserveIngredients(recipe, before, stacks, executions, out _, plan?.MaterialLimit) != null)
                        stationCandidate ??= failure with { StationPlan = plan ?? new EquipmentPlan(recipe, null) };
                    continue;
                }

                int[] eligible = stacks;
                if (plan?.Allocation is { } allocation)
                {
                    var allowance = new Dictionary<int, int>(allocation);
                    eligible = new int[stacks.Length];
                    foreach (int slot in Enumerable.Range(0, stacks.Length).OrderBy(slot => stacks[slot]))
                    {
                        if (!WorldChest.Available(before[slot]) || plan.ProtectedSlots?.Contains(slot) == true) continue;
                        int type = before[slot].type;
                        eligible[slot] = Math.Min(stacks[slot], allowance.GetValueOrDefault(type));
                        allowance[type] = allowance.GetValueOrDefault(type) - eligible[slot];
                    }
                }
                var reserved = new int[recipe.requiredItem.Count, before.Length];
                int[]? balance = ReserveIngredients(recipe, before, eligible, executions, out Item? missing, plan?.MaterialLimit, reserved);
                if (balance == null)
                {
                    failure = Failure("missing_material",
                        $"[TPA] AI 背包的{missing!.Name}或可用替代材料不足（不消耗收藏物品）。本次需要 {(long)missing.stack * executions} 个。");
                    continue;
                }
                if (!ReferenceEquals(stacks, eligible))
                    for (int slot = 0; slot < balance.Length; slot++) balance[slot] += stacks[slot] - eligible[slot];

                List<Item>[] portions = Consumption(actor, recipe, executions, before, balance, reserved, network);
                var changes = before.Take(MainInventorySlots).ToArray();
                for (int slot = 0; slot < MainInventorySlots; slot++)
                {
                    if (balance[slot] == stacks[slot]) continue;
                    changes[slot] = balance[slot] == 0 ? new Item() : before[slot].Clone();
                    changes[slot].stack = balance[slot];
                }

                if (!PlaceOutputs(recipe, portions, changes, plan?.ProtectedSlots, out var placements))
                {
                    failure = Failure("inventory_full", "[TPA] AI 背包没有空位或可用堆叠容量容纳全部成品，材料未扣除。");
                    continue;
                }

                var consumed = Enumerable.Range(0, before.Length).Where(slot => stacks[slot] > balance[slot])
                    .GroupBy(slot => types[slot])
                    .Select(group => new MaterialUsed(group.Key, before[group.First()].Name,
                        group.Sum(slot => stacks[slot] - balance[slot]))).ToArray();
                var output = new CraftOutput(itemType, name, requested, placements);
                string message = $"[TPA] 已制作 {name}×{requested}（{executions} 次），消耗 {consumed.Sum(item => item.quantity)} 个材料" +
                    $"（{string.Join("、", consumed.Select(item => $"{item.name}×{item.quantity}"))}），" +
                    $"已放入 AI 背包槽位 {string.Join("、", placements.Select(place => place.inventorySlot))}。";

                bool refreshed = NeedsAdjacency(recipe) && RefreshStations(actor);
                if (!ownsActor() || actor.dead || recipe.Disabled || UnsupportedReason(recipe) != null ||
                    StationRequirement(recipe, actor, refreshed, network) != null || ConditionFailure(recipe, actor, refreshed, network) != null ||
                    Enumerable.Range(0, MainInventorySlots).Any(slot =>
                    !ReferenceEquals(actor.inventory[slot], before[slot]) || actor.inventory[slot].stack != stacks[slot] ||
                    actor.inventory[slot].type != types[slot] || actor.inventory[slot].prefix != prefixes[slot] ||
                    !WorldChest.Equivalent(expected[slot], actor.inventory[slot])))
                    return Failure("precommit_changed", "[TPA] AI 身份、配方或库存已变化，制作取消。");

                prepared = new(itemType, true, true, "crafted", message, output, consumed, executions);
                beforeCommit?.Invoke();
                if (network?.Commit(before, balance, ownsActor) is string denied) return Failure("network_changed", denied);
                inventoryAfter = changes;
                break;
            }
        }
        catch (Exception ex)
        {
            demo.Mod.Logger.Error($"[TPA-MP] Craft preparation failed for item {itemType}: {ex}");
            if (network != null) return Failure("preparation_failed", "[TPA] 魔法存储事务结果未知，请核对网络和背包，禁止重放。");
            return Failure("preparation_failed", "[TPA] 制作准备异常，未提交 AI 库存事务，请先核对模组状态。");
        }
        if (inventoryAfter == null) return (stationCandidate ?? failure)!;
        Array.Copy(inventoryAfter, actor.inventory, MainInventorySlots);
        if (prepared!.output!.placements.Length == 1)
            demo.TrackCraft(actor.inventory[prepared.output.inventorySlot], freshlyMade: true);
        demo.Mod.Logger.Info($"[TPA-MP] Crafted actor={actor.whoAmI}, item={itemType}, quantity={prepared!.output!.quantity}, executions={prepared.executions}");
        return prepared;
    }

    internal static string? UnsupportedReason(Recipe recipe)
    {
        try { return Restriction(recipe); }
        catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException or ArgumentException or
            AmbiguousMatchException or TypeLoadException or MissingMemberException)
        {
            return "hook_contract_unavailable";
        }
    }

    private static string? Restriction(Recipe recipe)
    {
        Item output = recipe.createItem;
        if (recipe.Conditions.Any(c => !Liquid(c) && !WorldFlags.Contains(c) && !EnvironmentCondition(c) && !ReadsWorldFlag(c))) return "unsupported_condition";
        if (output.IsAir || output.maxStack <= 0 || output.stack > output.maxStack ||
            recipe.requiredItem.Count is < 1 or > MainInventorySlots ||
            recipe.requiredItem.Any(item => item.IsAir) ||
            recipe.acceptedGroups.Any(id => !RecipeGroup.recipeGroups.ContainsKey(id)))
            return "unsupported_recipe";
        if (CallbackRestriction(recipe) is { } restriction) return restriction;
        return null;
    }

    private static string? StationName(int tile) => tile == TileID.WorkBenches ? "工作台" :
        tile >= 0 && tile < TileLoader.TileCount ? TileID.Search.GetName(tile) : null;

    internal static bool RefreshStations(Player actor)
    {
        var feet = actor.Bottom.ToTileCoordinates();
        if (Main.netMode != NetmodeID.Server || actor.dead || Main.playerInventory || !WorldGen.InWorld(feet.X, feet.Y, 9))
            return false;
        actor.AdjTiles();
        return true;
    }

    private static string? StationRequirement(Recipe recipe, Player actor, bool checkedStations, MagicNetwork? network = null) =>
        network != null ? recipe.requiredTile.All(network.Stations().Contains) ? null : "missing_station" :
        recipe.requiredTile.Count == 0 ? null : !checkedStations ? "station_check_unavailable" :
        recipe.requiredTile.Any(tile => tile < 0 || tile >= actor.adjTile.Length || !actor.adjTile[tile]) ? "missing_station" : null;

    private static bool MatchesIngredient(Recipe recipe, Item ingredient, Item slot) =>
        !slot.IsAir && (SameItem(ingredient, slot) ||
            recipe.acceptedGroups.All(RecipeGroup.recipeGroups.ContainsKey) &&
            recipe.AcceptedByItemGroups(slot.type, ingredient.type));

    // This is the type and net-ID comparison used by the installed native crafting path.
    private static bool SameItem(Item first, Item second) => first.type == second.type && first.netID == second.netID;

    private static bool PlaceOutputs(Recipe recipe, List<Item>[] portions, Item[] inventory,
        IReadOnlySet<int>? protectedSlots, out Placement[] placements)
    {
        Item template = recipe.createItem;
        // Stacking hooks are not creation hooks. Use a fresh slot if merging would
        // invoke an unverified handler, preserving the original stacks untouched.
        bool mayMerge = template.maxStack > 1 && !HasExternalHook(CanStackHooks, template) &&
            !HasExternalHook(OnStackHooks, template) && (template.ModItem == null ||
            !template.ModItem.GetType().GetMethods().Any(m => m.DeclaringType != typeof(ModItem) &&
                m.GetBaseDefinition().DeclaringType == typeof(ModItem) && m.Name is "CanStack" or "OnStack"));
        placements = Array.Empty<Placement>();
        int[] added = new int[inventory.Length];
        for (int run = 0; run < portions.Length; run++)
        {
            int remaining = template.stack;
            while (remaining > 0)
            {
                Item output = template.Clone();
                int produced = Math.Min(remaining, template.maxStack);
                output.stack = produced;
                if (output.ModItem != null && ReferenceEquals(output.ModItem, template.ModItem))
                    throw new InvalidOperationException("Shared output instance");
                output.Prefix(-1);
                RecipeLoader.OnCraft(output, recipe, portions[run], new Item());
                if (output.type != template.type || output.stack != produced || output.maxStack < produced)
                    throw new InvalidOperationException("The native prefix changed the prepared output.");

                for (int slot = 0; mayMerge && slot < inventory.Length && output.stack > 0; slot++)
                {
                    Item current = inventory[slot];
                    if (current.IsAir || !SameItem(current, output) || current.stack >= current.maxStack ||
                        current.prefix != output.prefix || !WorldChest.Available(current) || protectedSlots?.Contains(slot) == true ||
                        !WorldChest.SameSavedData(current, output) ||
                        HasExternalHook(CanStackHooks, current) || HasExternalHook(OnStackHooks, current)) continue;
                    Item merged = current.Clone();
                    int amount = output.stack;
                    if (!ItemLoader.TryStackItems(merged, output, out int transfer)) continue;
                    if (transfer <= 0 || merged.stack != current.stack + transfer || merged.stack > merged.maxStack ||
                        output.stack != amount - transfer || !SameItem(merged, current) || merged.prefix != current.prefix)
                        throw new InvalidOperationException("Stack hook changed the output balance");
                    inventory[slot] = merged;
                    added[slot] += transfer;
                }

                if (output.stack > 0)
                {
                    int slot = Array.FindIndex(inventory, item => item.IsAir);
                    if (slot < 0) return false;
                    inventory[slot] = output;
                    added[slot] += output.stack;
                }
                remaining -= produced;
            }
        }
        placements = Enumerable.Range(0, inventory.Length).Where(slot => added[slot] > 0)
            .Select(slot => new Placement(slot, added[slot], inventory[slot].prefix)).ToArray();
        return true;
    }

    private static bool HasExternalHook(FieldInfo? field, Item item)
    {
        if (field?.GetValue(null) is not GlobalHookList<GlobalItem> hooks) return true;
        foreach (var hook in hooks.Enumerate(item))
        {
            // The project's OnStack observer ignores items outside the world-drop array.
            if (hook is not WoodDropProbe || field != OnStackHooks) return true;
        }
        return false;
    }

    private static int[]? ReserveIngredients(Recipe recipe, Item[] inventory, int[] stacks, int executions, out Item? missing,
        int? materialLimit = null, int[,]? reserved = null)
    {
        int firstIngredient = 1, firstSlot = firstIngredient + recipe.requiredItem.Count, sink = firstSlot + inventory.Length;
        int[] slotOrder = Enumerable.Range(0, inventory.Length).OrderBy(slot => stacks[slot]).ToArray();
        var capacity = new long[sink + 1, sink + 1];
        for (int slot = 0; slot < inventory.Length; slot++)
            capacity[firstSlot + slot, sink] = !WorldChest.Available(inventory[slotOrder[slot]]) ? 0 : Math.Max(0, stacks[slotOrder[slot]]);

        for (int index = 0; index < recipe.requiredItem.Count; index++)
        {
            int ingredientNode = firstIngredient + index;
            Item ingredient = recipe.requiredItem[index];
            long need = (long)ingredient.stack * executions;
            capacity[0, ingredientNode] = need;
            for (int slot = 0; slot < inventory.Length; slot++)
                if ((materialLimit == null || inventory[slotOrder[slot]].type == materialLimit) &&
                    MatchesIngredient(recipe, ingredient, inventory[slotOrder[slot]]))
                    capacity[ingredientNode, firstSlot + slot] = need;
        }

        // Reverse edges let a later ingredient move an earlier reservation to another eligible slot.
        var parents = new int[sink + 1];
        var queue = new Queue<int>(sink + 1);
        while (true)
        {
            Array.Fill(parents, -1);
            parents[0] = 0;
            queue.Clear();
            queue.Enqueue(0);
            while (parents[sink] < 0 && queue.TryDequeue(out int node))
                for (int next = 1; next <= sink; next++)
                {
                    if (parents[next] >= 0 || capacity[node, next] <= 0) continue;
                    parents[next] = node;
                    queue.Enqueue(next);
                }
            if (parents[sink] < 0) break;

            long transfer = long.MaxValue;
            for (int node = sink; node != 0; node = parents[node])
                transfer = Math.Min(transfer, capacity[parents[node], node]);
            for (int node = sink; node != 0; node = parents[node])
            {
                int previous = parents[node];
                capacity[previous, node] -= transfer;
                capacity[node, previous] += transfer;
            }
        }

        for (int i = 0; i < recipe.requiredItem.Count; i++)
            if (capacity[0, firstIngredient + i] > 0)
            {
                missing = recipe.requiredItem[i];
                return null;
            }
        missing = null;
        if (reserved != null)
            for (int i = 0; i < recipe.requiredItem.Count; i++)
                for (int s = 0; s < inventory.Length; s++)
                    reserved[i, slotOrder[s]] = checked((int)capacity[firstSlot + s, firstIngredient + i]);
        var balance = new int[inventory.Length];
        for (int slot = 0; slot < inventory.Length; slot++)
            balance[slotOrder[slot]] = (int)capacity[firstSlot + slot, sink];
        return balance;
    }
}
