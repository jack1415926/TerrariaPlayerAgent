using System.Linq;
using Terraria;
using Terraria.ID;
using Terraria.Localization;

namespace TerrariaPlayerAgent.Common;

internal static class WoodenSwordRecipe
{
    internal static string Describe(Player actor)
    {
        var recipes = Main.recipe.Take(Recipe.numRecipes)
            .Where(recipe => recipe is { Disabled: false } && recipe.createItem.type == ItemID.WoodenSword)
            .ToArray();
        if (recipes.Length == 0) return "[TPA] 没有启用的木剑配方。";

        string DescribeRecipe(Recipe recipe)
        {
            var materials = recipe.requiredItem.Select(item =>
                $"{item.Name}×{item.stack}（背包 {actor.inventory.Take(50).Where(slot => slot.type == item.type).Sum(slot => slot.stack)}）");
            var stations = recipe.requiredTile.Select(type => $"制作站 #{type}" +
                (type == TileID.WorkBenches ? "（工作台）" : ""));
            var requirements = materials.Concat(stations)
                .Concat(recipe.Conditions.Select(condition => condition.Description.Value));
            return $"{Lang.GetItemNameValue(recipe.createItem.type)}×{recipe.createItem.stack}：{string.Join("、", requirements)}";
        }

        return "[TPA] 已注册配方：" + string.Join("；", recipes.Take(4).Select(DescribeRecipe)) +
            (recipes.Length > 4 ? $"；另有 {recipes.Length - 4} 条" : "") +
            "。材料括号为同类型库存，未计替代材料。服务器制作尚未开放。";
    }
}
