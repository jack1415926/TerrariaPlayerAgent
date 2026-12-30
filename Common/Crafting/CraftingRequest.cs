using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace TerrariaPlayerAgent.Common;

internal sealed record CraftingRequest(string Action, int ItemType, int? Quantity = null)
{
    internal const string Query = "recipe-query";
    internal const string Craft = "recipe-craft";
    internal const string WoodenSwordQuery = "wooden-sword-recipe";
    internal const string WoodenSwordCraft = "wooden-sword-craft";
    internal const int MaxQuantity = 200;
    internal const int MaxExecutions = 50;

    private static readonly Regex CraftText = new(
        $@"^(?:请\s*)?(?:帮我\s*)?(?:制作|做|造)\s*(?:(?<count>-?[0-9]+|{WoodCollectionPolicy.QuantityPattern})\s*(?:个|把|支|件|枚|根|块|份)\s*|(?<count>-?[0-9]+)\s+)?(?<name>.*)$",
        RegexOptions.CultureInvariant);
    private static readonly Regex QueryText = new(
        @"^(?:查询\s*(?<name>.+?)\s*配方|(?<name>.+?)\s*(?:配方|怎么做|需要什么材料))$",
        RegexOptions.CultureInvariant);
    private static readonly Lazy<Dictionary<string, string>> ChineseItemNames = new(LoadChineseItemNames);

    internal string Command => (Action, ItemType, Quantity) switch
    {
        (Query, ItemID.WoodenSword, _) => WoodenSwordQuery,
        (Craft, ItemID.WoodenSword, 1) => WoodenSwordCraft,
        (_, _, int quantity) => FormattableString.Invariant($"{Action} {ItemType} {quantity}"),
        _ => FormattableString.Invariant($"{Action} {ItemType}")
    };

    internal static bool TryParseCommand(string command, out CraftingRequest? request)
    {
        request = null;
        if (command == WoodenSwordQuery) { request = new(Query, ItemID.WoodenSword); return true; }
        if (command == WoodenSwordCraft) { request = new(Craft, ItemID.WoodenSword, 1); return true; }

        var parts = command.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || parts[0] is not (Query or Craft)) return false;
        if (parts.Length is < 2 or > 3 || !int.TryParse(parts[1], out int itemType) ||
            itemType <= ItemID.None || itemType >= ItemLoader.ItemCount) return true;
        if (parts.Length == 2)
            request = new(parts[0], itemType);
        else if (parts[0] == Craft && int.TryParse(parts[2], out int quantity) && quantity is >= 1 and <= MaxQuantity)
            request = new(Craft, itemType, quantity);
        return true;
    }

    // Protect a pending question even when a local recipe lookup cannot resolve the item.
    internal static bool IsLocalQuery(string text) => !text.StartsWith("让模型", StringComparison.Ordinal) &&
        !CraftText.IsMatch(text) && QueryText.IsMatch(text);

    internal static bool TryParsePlayer(string text, out CraftingRequest? request, out bool delegateToModel, out string error)
    {
        request = null;
        error = "";
        delegateToModel = text.StartsWith("让模型", StringComparison.Ordinal);
        if (delegateToModel) text = text["让模型".Length..].TrimStart();

        Match match = CraftText.Match(text);
        bool craft = match.Success;
        if (!craft) match = QueryText.Match(text);
        if (!match.Success) return false;
        string name = match.Groups["name"].Value.Trim();
        string count = match.Groups["count"].Value;
        int? quantity = count.Length == 0 ? null : WoodCollectionPolicy.ParseQuantity(count);
        if (quantity is < 1 or > MaxQuantity)
        {
            error = $"[TPA] 指定产量须为 1–{MaxQuantity}。";
            return true;
        }

        int[] itemTypes = ResolveItem(name);
        if (itemTypes.Length != 1)
        {
            error = itemTypes.Length == 0 ? $"[TPA] 无法识别物品「{name}」，可使用名称或 #物品ID。" :
                $"[TPA] 「{name}」对应多个物品，请指定 ID（{string.Join("、", itemTypes.Take(8).Select(Identity))}）。";
            return true;
        }
        if (craft && quantity == null && itemTypes[0] == ItemID.WoodenSword) quantity = 1;
        request = new(craft ? Craft : Query, itemTypes[0], quantity);
        return true;
    }

    internal static int[] ResolveItem(string name)
    {
        if (int.TryParse(name.TrimStart('#'), out int id))
            return id > ItemID.None && id < ItemLoader.ItemCount ? new[] { id } : Array.Empty<int>();
        if (name.Length == 0) return Array.Empty<int>();
        int alias = name switch
        {
            "木头" or "普通木材" => ItemID.Wood,
            "木盔甲" => ItemID.WoodBreastplate,
            "木护腿" => ItemID.WoodGreaves,
            "次级治疗药水" or "弱效治疗药水" => ItemID.LesserHealingPotion,
            "次级魔力药水" or "弱效魔力药水" => ItemID.LesserManaPotion,
            "生命水晶" => ItemID.LifeCrystal,
            "魔力水晶" => ItemID.ManaCrystal,
            "铁矿" or "铁矿石" => ItemID.IronOre,
            _ => ItemID.None
        };
        if (name.Contains('/') && ModContent.TryFind<ModItem>(name, out var registered)) return [registered.Type];
        return ContentSamples.ItemsByType.Keys.Concat(Main.recipe.Take(Recipe.numRecipes)
                .Where(recipe => recipe != null).Select(recipe => recipe.createItem.type))
            .Append(alias).Where(type => type > ItemID.None).Distinct()
            .Where(type => type == alias || MatchesName(type, name))
            .Order().ToArray();
    }

    // Match only an unambiguous registered head/body/legs trio. This is a
    // naming shorthand, not a prediction of a mod's set bonus or preferred class.
    internal static int[] ArmorList(string family)
    {
        if (family.Length == 0) return [];
        var candidates = Main.recipe.Take(Recipe.numRecipes).Where(r => r != null && !r.Disabled)
            .Select(r => r.createItem).Where(i => !i.vanity && (i.headSlot >= 0 || i.bodySlot >= 0 || i.legSlot >= 0))
            .DistinctBy(i => i.type).Where(i =>
            {
                string? key = ItemID.Search.GetName(i.type);
                var name = key != null && ChineseItemNames.Value.TryGetValue(key, out string? chinese) ? chinese : i.Name;
                return name.StartsWith(family, StringComparison.Ordinal) && name[family.Length..] is
                    "头盔" or "面具" or "头饰" or "兜帽" or "帽" or "胸甲" or "链甲" or "护胫" or "护腿";
            }).ToArray();
        return candidates.Length == 3 && candidates.Where(i => i.headSlot >= 0).ToArray() is [var head] &&
            candidates.Where(i => i.bodySlot >= 0).ToArray() is [var body] &&
            candidates.Where(i => i.legSlot >= 0).ToArray() is [var legs] &&
            head != body && head != legs && body != legs && head.ModItem?.Mod == body.ModItem?.Mod && body.ModItem?.Mod == legs.ModItem?.Mod
            ? [head.type, body.type, legs.type] : [];
    }

    internal static string Identity(int type) => ItemLoader.GetItem(type)?.FullName ??
        ContentSamples.ItemPersistentIdsByNetIds.GetValueOrDefault(type, ItemID.Search.GetName(type) ?? $"#{type}");

    internal static string ChineseName(int type)
    {
        string? key = ItemID.Search.GetName(type);
        return key != null && ChineseItemNames.Value.TryGetValue(key, out string? chinese)
            ? chinese : Lang.GetItemNameValue(type);
    }

    private static bool MatchesName(int itemType, string name)
    {
        string? key = ItemID.Search.GetName(itemType);
        return string.Equals(Lang.GetItemNameValue(itemType), name, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(key, name, StringComparison.OrdinalIgnoreCase) ||
            key != null && ChineseItemNames.Value.TryGetValue(key, out string? translated) && translated == name ||
            ContentSamples.ItemPersistentIdsByNetIds.TryGetValue(itemType, out string? persistent) &&
                string.Equals(persistent, name, StringComparison.OrdinalIgnoreCase);
    }

    private static Dictionary<string, string> LoadChineseItemNames()
    {
        var localized = new Dictionary<string, string>(StringComparer.Ordinal);
        using var stream = typeof(Item).Assembly.GetManifestResourceStream("Terraria.Localization.Content.zh_Hans.Items.json");
        if (stream == null) return localized;
        using var document = JsonDocument.Parse(stream,
            new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        if (document.RootElement.TryGetProperty("ItemName", out var names))
            foreach (var entry in names.EnumerateObject())
                if (entry.Value.ValueKind == JsonValueKind.String)
                    localized[entry.Name] = entry.Value.GetString()!;
        return localized;
    }
}
