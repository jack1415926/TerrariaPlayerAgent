using System;
using System.Linq;
using System.Reflection;
using Terraria;
using Terraria.ID;
using Terraria.Localization;
using Terraria.ModLoader;
using Terraria.ModLoader.Core;

namespace TerrariaPlayerAgent.Common;

internal static class WoodenSwordRecipe
{
    private const int MainInventorySlots = 50;
    private static readonly FieldInfo? CreationHooks = typeof(ItemLoader).GetField("HookOnCreate", BindingFlags.Static | BindingFlags.NonPublic);
    private static readonly PropertyInfo? ConsumeHooks = typeof(Recipe).GetProperty("ConsumeIngredientHooks", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly PropertyInfo? CraftHooks = typeof(Recipe).GetProperty("OnCraftHooks", BindingFlags.Instance | BindingFlags.NonPublic);

    private static Recipe[] EnabledRecipes() => Main.recipe.Take(Recipe.numRecipes)
        .Where(recipe => recipe is { Disabled: false } && recipe.createItem.type == ItemID.WoodenSword).ToArray();

    internal static string Describe(Player actor)
    {
        var recipes = EnabledRecipes();
        if (recipes.Length == 0) return "[TPA] 没有启用的木剑配方。";

        string DescribeRecipe(Recipe recipe)
        {
            var materials = recipe.requiredItem.Select(item =>
                $"{item.Name}×{item.stack}（背包 {actor.inventory.Take(MainInventorySlots).Where(slot => slot.type == item.type).Sum(slot => slot.stack)}）");
            var stations = recipe.requiredTile.Select(type => $"制作站 #{type}" +
                (type == TileID.WorkBenches ? "（工作台）" : ""));
            var requirements = materials.Concat(stations)
                .Concat(recipe.Conditions.Select(condition => condition.Description.Value));
            return $"{Lang.GetItemNameValue(recipe.createItem.type)}×{recipe.createItem.stack}：{string.Join("、", requirements)}";
        }

        return "[TPA] 已注册配方：" + string.Join("；", recipes.Take(4).Select(DescribeRecipe)) +
            (recipes.Length > 4 ? $"；另有 {recipes.Length - 4} 条" : "") +
            "。括号为 AI 同类型库存，未计替代材料。可下令「制作木剑」。";
    }

    internal static bool TryCraft(Player actor, DemoPlayerSystem demo, Func<bool> ownsActor, Action stop, out string reply)
    {
        reply = "[TPA] 请等待 AI 停止使用物品，并确认它仍由你控制。";
        if (!ownsActor() || actor.dead || actor.itemAnimation > 0 || demo.AttackInputActive) return false;
        var feet = actor.Bottom.ToTileCoordinates();
        if (Main.netMode != NetmodeID.Server || Main.playerInventory || !WorldGen.InWorld(feet.X, feet.Y, 9))
        {
            reply = "[TPA] 当前无法检查 AI 的制作站。";
            return false;
        }
        Recipe[] recipes = EnabledRecipes();
        if (recipes.Length == 0)
        {
            reply = "[TPA] 没有启用的木剑配方。";
            return false;
        }

        Item[]? inventoryAfter = null;
        string? log = null;
        try
        {
            actor.AdjTiles();
            if (!actor.adjTile[TileID.WorkBenches])
            {
                reply = "[TPA] 请让 AI 靠近已放置的工作台。";
                return false;
            }

            Item[] before = actor.inventory.Take(MainInventorySlots).ToArray();
            int[] stacks = before.Select(item => item.stack).ToArray();
            foreach (Recipe recipe in recipes)
            {
                if (!recipe.requiredTile.Contains(TileID.WorkBenches) || recipe.Conditions.Count != 0 ||
                    HasRecipeHooks(recipe) ||
                    recipe.createItem.stack != 1 || recipe.requiredItem.Count == 0 || HasCreationHook(recipe.createItem))
                {
                    reply = "[TPA] 当前木剑配方包含服务器制作尚不能执行的条件、输出或自定义回调。";
                    continue;
                }
                if (recipe.requiredTile.Any(tile => tile < 0 || tile >= actor.adjTile.Length || !actor.adjTile[tile]))
                {
                    reply = "[TPA] AI 还缺少这条木剑配方需要的制作站。";
                    continue;
                }

                int[] balance = (int[])stacks.Clone();
                Item? missing = ReserveIngredients(recipe, before, balance);
                if (missing != null)
                {
                    reply = $"[TPA] AI 背包的{missing.Name}不足。配方需要 {missing.stack} 个。";
                    continue;
                }

                int destination = Array.FindIndex(balance, stack => stack == 0);
                if (destination < 0)
                {
                    reply = "[TPA] AI 背包没有空位放木剑，材料未扣除。";
                    continue;
                }

                var changes = (Item[])before.Clone();
                for (int slot = 0; slot < MainInventorySlots; slot++)
                {
                    if (slot == destination || balance[slot] == stacks[slot]) continue;
                    changes[slot] = balance[slot] == 0 ? new Item() : before[slot].Clone();
                    changes[slot].stack = balance[slot];
                }
                Item sword = recipe.createItem.Clone();
                sword.Prefix(-1);
                if (sword.type != ItemID.WoodenSword || sword.stack != 1)
                {
                    reply = "[TPA] 木剑成品发生异常变化，材料未扣除。";
                    return false;
                }
                changes[destination] = sword;

                // Build the entire write set before cancelling the previous goal or touching live slots.
                if (!ownsActor() || actor.dead || Enumerable.Range(0, MainInventorySlots).Any(slot =>
                    !ReferenceEquals(actor.inventory[slot], before[slot]) || actor.inventory[slot].stack != stacks[slot]))
                {
                    reply = "[TPA] AI 身份或库存已变化，制作取消。";
                    return false;
                }
                int consumed = stacks.Zip(balance).Sum(pair => pair.First - pair.Second);
                log = $"[TPA-MP] Crafted actor={actor.whoAmI}, item={sword.type}, slot={destination}, consumed={consumed}, prefix={sword.prefix}";
                reply = $"[TPA] 已制作 {sword.AffixName()}，消耗 {consumed} 个材料，已放入 AI 背包第 {destination} 槽。";
                stop();
                inventoryAfter = changes;
                break;
            }
        }
        catch (Exception ex)
        {
            demo.Mod.Logger.Error($"[TPA-MP] Wooden sword craft preparation failed: {ex}");
            reply = "[TPA] 准备木剑制作失败，材料未扣除。";
            return false;
        }
        if (inventoryAfter == null) return false;
        Array.Copy(inventoryAfter, actor.inventory, MainInventorySlots);
        demo.Mod.Logger.Info(log);
        return true;
    }

    private static Item? ReserveIngredients(Recipe recipe, Item[] before, int[] balance)
    {
        foreach (Item ingredient in recipe.requiredItem)
        {
            int needed = ingredient.stack;
            if (ingredient.IsAir || needed <= 0) return ingredient;
            for (int slot = 0; slot < before.Length && needed > 0; slot++)
            {
                if (balance[slot] <= 0 || !((before[slot].type == ingredient.type && before[slot].netID == ingredient.netID) ||
                    recipe.AcceptedByItemGroups(before[slot].type, ingredient.type))) continue;
                int take = Math.Min(balance[slot], needed);
                balance[slot] -= take;
                needed -= take;
            }
            if (needed != 0) return ingredient;
        }
        return null;
    }

    private static bool HasCreationHook(Item item) => item.ModItem != null ||
        CreationHooks?.GetValue(null) is not GlobalHookList<GlobalItem> hooks || hooks.Enumerate(item).GetEnumerator().MoveNext();

    private static bool HasRecipeHooks(Recipe recipe) =>
        ConsumeHooks == null || CraftHooks == null || ConsumeHooks.GetValue(recipe) != null || CraftHooks.GetValue(recipe) != null;
}
