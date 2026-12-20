using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace TerrariaPlayerAgent.Common;

internal static partial class RegisteredRecipes
{
    // Only built-in world predicates with no player context. Compare the actual
    // condition instance, never a translated description supplied by another mod.
    private static readonly HashSet<Condition> WorldFlags = typeof(Condition).GetFields(BindingFlags.Public | BindingFlags.Static)
        .Where(f => f.FieldType == typeof(Condition) && (f.Name.StartsWith("Downed", StringComparison.Ordinal) ||
            f.Name.StartsWith("NotDowned", StringComparison.Ordinal) ||
            f.Name is "Hardmode" or "PreHardmode" or "TimeDay" or "TimeNight"))
        .Select(f => (Condition)f.GetValue(null)!).ToHashSet<Condition>(ReferenceEqualityComparer.Instance);

    private static bool Liquid(Condition c) => ReferenceEquals(c, Condition.NearWater) ||
        ReferenceEquals(c, Condition.NearLava) || ReferenceEquals(c, Condition.NearHoney) ||
        ReferenceEquals(c, Condition.NearShimmer);

    internal static bool EnvironmentCondition(Condition c) => ReferenceEquals(c, Condition.InSnow) ||
        ReferenceEquals(c, Condition.InGraveyard) || MagicNetwork.IsCampfire(c);

    private static bool Check(Condition c, Player actor, bool refreshed, MagicNetwork? network)
    {
        if (network != null && (Liquid(c) || EnvironmentCondition(c))) return network.Meets(c);
        if (ReferenceEquals(c, Condition.InSnow)) return actor.ZoneSnow;
        if (ReferenceEquals(c, Condition.InGraveyard)) return actor.ZoneGraveyard;
        if (MagicNetwork.IsCampfire(c)) return false;
        if (!Liquid(c)) return c.IsMet();
        if (!refreshed) return false;
        if (ReferenceEquals(c, Condition.NearWater)) return actor.adjWater || actor.adjTile[TileID.Sinks];
        if (ReferenceEquals(c, Condition.NearLava)) return actor.adjLava;
        if (ReferenceEquals(c, Condition.NearHoney)) return actor.adjHoney;
        return actor.adjShimmer;
    }

    internal static string? ConditionFailure(Recipe recipe, Player actor, bool refreshed, MagicNetwork? network = null) =>
        recipe.Conditions.FirstOrDefault(c => !Check(c, actor, refreshed, network)) is { } unmet
            ? $"条件未满足：{unmet.Description.Value}" : null;

    private static bool NeedsAdjacency(Recipe recipe) => recipe.requiredTile.Count != 0 || recipe.Conditions.Any(Liquid);

    // Unknown delegates cannot be probed by running them. Admit only these complete
    // straight-line method bodies, without calls, branches, global writes or exception handlers.
    // Unrecognised compiler output is intentionally unsupported.
    private static byte[]? Body(MethodInfo method)
    {
        if (method.IsGenericMethod || method.DeclaringType == null || method.DeclaringType.IsGenericType ||
            method.DeclaringType.Assembly.IsDynamic ||
            method.GetMethodBody() is not { } body || body.ExceptionHandlingClauses.Count != 0) return null;
        return body.GetILAsByteArray();
    }

    private static bool ReadsWorldFlag(Condition c)
    {
        var predicate = c.Predicate;
        if (predicate.GetInvocationList().Length != 1 ||
            Body(predicate.Method) is not [0x7e, _, _, _, _, 0x2a] code) return false; // ldsfld; ret
        var field = predicate.Method.Module.ResolveField(BitConverter.ToInt32(code, 1));
        return field?.FieldType == typeof(bool) && (field.DeclaringType == typeof(NPC) || field.DeclaringType == typeof(Main));
    }

    private static bool ConstantWrite(MethodInfo method, byte argument, bool quantity = false)
    {
        if (Body(method) is not { Length: >= 4 } bytes) return false;
        int i = bytes[0] == 0 ? 1 : 0;
        if (bytes[i++] != argument) return false;
        int size = bytes[i] switch { >= 0x15 and <= 0x1e => 1, 0x1f => 2, 0x20 => 5, _ => 0 };
        if (size == 0 || bytes[^1] != 0x2a) return false;
        i += size;
        if (quantity) return bytes.Length == i + 2 && bytes[i] == 0x54; // stind.i4
        if (bytes.Length != i + 6 || bytes[i] != 0x7d) return false; // stfld
        var field = method.Module.ResolveField(BitConverter.ToInt32(bytes, i + 1));
        if (field?.FieldType != typeof(int) || field.IsStatic || field.IsInitOnly) return false;
        return method.IsStatic ? field.DeclaringType == typeof(Item) && field.Name is "damage" or "rare" or "value"
            : field.DeclaringType == method.DeclaringType && typeof(ModItem).IsAssignableFrom(field.DeclaringType);
    }

    private static bool Alchemy(Recipe r) => Equals(ConsumeHooks?.GetValue(r), Recipe.IngredientQuantityRules.Alchemy);

    private static readonly FieldInfo?[] PrefixHooks =
        [ItemHook("HookChoosePrefix"), ItemHook("HookPrefixChance"), ItemHook("HookAllowPrefix"), ItemHook("HookApplyPrefix")];

    private static string? CallbackRestriction(Recipe recipe)
    {
        if (ConsumeHooks == null || CraftHooks == null) return "hook_contract_unavailable";
        if (ConsumeHooks.GetValue(recipe) is Delegate consume && !Alchemy(recipe) &&
            (consume.GetInvocationList().Length != 1 || !consume.Method.IsStatic || consume.Target != null ||
                !ConstantWrite(consume.Method, 0x04, quantity: true))) return "unsupported_consumption_hook";
        if (CraftHooks.GetValue(recipe) is Delegate create &&
            (create.GetInvocationList().Length != 1 || !create.Method.IsStatic || create.Target != null ||
                !ConstantWrite(create.Method, 0x03))) return "unsupported_recipe_hook";
        Item output = recipe.createItem;
        // Item.Prefix(-1) returns before prefix callbacks for stackable or
        // non-prefixable results on the installed build.
        bool rollsPrefix = output.maxStack == 1 && output.CanHavePrefixes();
        if (rollsPrefix && PrefixHooks.Any(h => HasExternalHook(h, output))) return "unsupported_prefix_hook";
        if (HasExternalHook(CreationHooks, output)) return "unsupported_global_creation";
        if (output.ModItem is { } mod)
        {
            if (rollsPrefix && mod.GetType().GetMethods(BindingFlags.Instance | BindingFlags.Public).Any(m =>
                m.DeclaringType != typeof(ModItem) && m.GetBaseDefinition().DeclaringType == typeof(ModItem) &&
                (m.Name is "ChoosePrefix" or "PrefixChance" or "AllowPrefix" or "ApplyPrefix")))
                return "unsupported_item_hook";
            var method = mod.GetType().GetMethod(nameof(ModItem.OnCreated), [typeof(Terraria.DataStructures.ItemCreationContext)]);
            if (method == null || method.DeclaringType != typeof(ModItem) && !ConstantWrite(method, 0x02))
                return "unsupported_item_creation";
        }
        return null;
    }

    // Start from the full nominal max-flow reservation. Discounts may release units
    // but never debit another slot or exceed the player's recipe allocation.
    private static List<Item>[] Consumption(Player actor, Recipe recipe, int runs, Item[] inventory, int[] balance, int[,] reserved, MagicNetwork? network)
    {
        var portions = new List<Item>[runs];
        bool alchemy = Alchemy(recipe);
        for (int run = 0; run < runs; run++)
        {
            portions[run] = [];
            for (int index = 0; index < recipe.requiredItem.Count; index++)
            {
                var ingredient = recipe.requiredItem[index];
                int debit = ingredient.stack;
                // The installed Alchemy delegate reads Main.LocalPlayer.alchemyTable.
                if (alchemy)
                {
                    if (network?.Stations().Contains(TileID.AlchemyTable) ?? actor.alchemyTable)
                        for (int k = 0; k < ingredient.stack; k++) if (Main.rand.NextBool(3)) debit--;
                }
                else RecipeLoader.ConsumeIngredient(recipe, ingredient.type, ref debit, false);
                if (debit < 0 || debit > ingredient.stack) throw new InvalidOperationException("Ingredient callback exceeded reservation");
                int remaining = ingredient.stack;
                for (int slot = 0; slot < inventory.Length && remaining > 0; slot++)
                {
                    int allocated = Math.Min(remaining, reserved[index, slot]);
                    if (allocated == 0) continue;
                    int used = Math.Min(debit, allocated);
                    reserved[index, slot] -= allocated;
                    balance[slot] += allocated - used;
                    remaining -= allocated;
                    debit -= used;
                    if (used == 0) continue;
                    Item portion = inventory[slot].Clone();
                    portion.stack = used;
                    portions[run].Add(portion);
                }
                if (remaining != 0) throw new InvalidOperationException("Incomplete reservation");
            }
        }
        return portions;
    }
}
