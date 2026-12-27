using System;
using System.Linq;
using System.Text.RegularExpressions;
using Terraria;
using Terraria.ID;

namespace TerrariaPlayerAgent.Common;

public sealed partial class MultiplayerTasks
{
    private static readonly Regex OpenContainerPattern = new(
        $@"^(?:请\s*)?(?:帮我\s*)?(?:把|将)?(?:背包里的?|身上的?)?(?:打开|开启|开)(?:背包里的?|身上的?)?(?<count>{WoodCollectionPolicy.QuantityPattern})?(?:个|只|份|包|袋|箱|匣)?\s*(?<item>[^，,；;。！？!?]+?)(?:[，,]?\s*(?:然后|并)?告诉我(?:获得了什么|开出了什么|出了什么|结果))?$");
    private static readonly Regex BaOpenContainerPattern = new(
        $@"^(?:请\s*)?(?:帮我\s*)?(?:把|将)(?:背包里的?|身上的?)?(?<count>{WoodCollectionPolicy.QuantityPattern})?(?:个|只|份|包|袋|箱|匣)?\s*(?<item>[^，,；;。！？!?]+?)(?:打开|开启|全开了|开了)(?:[，,]?\s*(?:然后|并)?告诉我(?:获得了什么|开出了什么|出了什么|结果))?$");

    internal static bool IsOpenContainerOrder(string original, string normalized) =>
        original.IndexOfAny(['?', '？']) < 0 &&
        !normalized.Contains("箱子") && !normalized.Contains("宝箱") && !normalized.Contains("门") &&
        (BaOpenContainerPattern.IsMatch(normalized) || OpenContainerPattern.IsMatch(normalized));

    private bool? QueueContainer(string original, string normalized, int sender, Player actor, out string message,
        out bool unresolved, bool companionMessage = false)
    {
        unresolved = false;
        message = "";
        if (normalized.Contains("箱子") || normalized.Contains("宝箱") || normalized.Contains("门"))
            return null;

        Match match = BaOpenContainerPattern.Match(normalized);
        if (!match.Success) match = OpenContainerPattern.Match(normalized);
        if (!match.Success) return null;
        if (original.Contains('?') || original.Contains('？')) return null;
        // “打开开关” is a mechanism command, even though it also matches the open-item verb.
        if (WiringPolicy.TryParseWiring(original, normalized) != null) return null;

        string rawItem = match.Groups["item"].Value.Trim();
        string rawCount = match.Groups["count"].Value.Trim();
        int quantity = string.IsNullOrWhiteSpace(rawCount) ? 1 : WoodCollectionPolicy.ParseQuantity(rawCount);
        if (quantity is < 1 or > NativeContainer.MaxOpenQuantity)
        {
            message = $"[TPA] 单次开启容器数量须在 1–{NativeContainer.MaxOpenQuantity} 之间。";
            return false;
        }

        if (!CanOrderChest(sender, actor))
        {
            message = "[TPA] 请在你和队友都存活时开启容器。";
            return false;
        }

        int itemType = ResolveContainerItemType(actor, rawItem, out string? error, out unresolved);
        if (itemType <= ItemID.None)
        {
            message = $"[TPA] {error}";
            return false;
        }

        int slot = NativeContainer.FindSlot(actor, itemType);
        if (slot < 0)
        {
            bool hasFav = actor.inventory.Take(WorldChest.InventorySlots).Any(i => i is { IsAir: false } && i.type == itemType && i.favorited);
            message = hasFav
                ? $"[TPA] 背包里的 {Lang.GetItemNameValue(itemType)} 已收藏保护，未开启。"
                : $"[TPA] AI 普通背包里没有 {Lang.GetItemNameValue(itemType)}。";
            return false;
        }
        Item chosen = actor.inventory[slot];
        if (NativeContainer.CannotOpen(actor, chosen) is { } reason)
        {
            message = $"[TPA] {reason}。";
            return false;
        }

        if (companionMessage && ItemID.Sets.BossBag[itemType])
        {
            message = PrepareLocalOffer(sender, actor, original, default, "open_container",
                new { item = $"#{itemType}", quantity });
            return true;
        }
        message = StartContainerOrder(original, actor, itemType, quantity, chosen);
        return true;
    }

    internal static int ResolveContainerItemType(Player actor, string rawName, out string? error, out bool ambiguous)
    {
        error = null;
        ambiguous = false;
        string cleaned = rawName.Trim().TrimStart('的', '一', '个', '只', '份', '包', '袋', '匣').Trim();
        if (cleaned.Length == 0)
        {
            error = "请指定要开启的容器物品名称。";
            return 0;
        }

        // First try exact/standard item resolution across all registered vanilla and mod items.
        int[] resolved = CraftingRequest.ResolveItem(cleaned);
        if (resolved.Length == 1) return resolved[0];

        // Also match against actual openable containers currently in AI's backpack (handles natural
        // phrases like "克苏鲁之眼的宝藏袋" -> "宝藏袋（克苏鲁之眼）").
        string compact = NormalizeContainerName(cleaned);
        int[] bagMatches = actor.inventory.Take(WorldChest.InventorySlots)
            .Where(i => WorldChest.Available(i) && NativeContainer.IsStandardContainer(i))
            .Select(i => i.type)
            .Distinct()
            .Where(type =>
            {
                string[] candidateNames = [NormalizeContainerName(Lang.GetItemNameValue(type)),
                    NormalizeContainerName(CraftingRequest.ChineseName(type))];
                string strippedQuery = compact.Replace("宝藏袋", "").Replace("的", "");
                foreach (string itemName in candidateNames)
                {
                    if (itemName == compact || itemName.Contains(compact, StringComparison.OrdinalIgnoreCase) ||
                        compact.Contains(itemName, StringComparison.OrdinalIgnoreCase))
                        return true;
                    if (strippedQuery.Length >= 2 && compact.Contains("宝藏袋") &&
                        ItemID.Sets.BossBag[type] && itemName.Contains(strippedQuery, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
                return false;
            }).ToArray();

        if (bagMatches.Length == 1) return bagMatches[0];
        if (bagMatches.Length > 1)
        {
            ambiguous = true;
            error = "背包中有多个匹配的容器：" + string.Join("、", bagMatches.Select(Lang.GetItemNameValue)) + "，请写完整名称。";
            return 0;
        }

        ambiguous = true;
        error = $"无法识别或未在背包中找到可开启容器「{cleaned}」。";
        return 0;
    }

    private static string NormalizeContainerName(string text) =>
        text.Replace(" ", "").Replace("（", "(").Replace("）", ")").Replace("的", "").Trim();

    private string StartContainerOrder(string text, Player actor, int itemType, int quantity, Item? preferredInstance = null)
    {
        var goal = CreateGoal(text, "");
        var order = new ContainerOrder(actor, itemType, quantity, preferredInstance);
        StartWorldWork(goal, order, (finished, result, _) =>
        {
            if (!Probe.ControllerValid || finished.controllerToken != Probe.ControllerToken) return;
            Remember(result.Description);
            Probe.NotifyController($"[TPA] {result.Description}。");
        });
        return $"[TPA {goal.id[..6]}] 开始开启 {Lang.GetItemNameValue(itemType)}×{quantity}。";
    }
}
