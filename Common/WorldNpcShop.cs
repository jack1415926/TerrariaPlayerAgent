using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ModLoader;

namespace TerrariaPlayerAgent.Common;

internal static class WorldNpcShop
{
    internal const int DiscoveryHorizontalTiles = 36;
    internal const int DiscoveryVerticalTiles = 20;
    internal const int MaxTradeQuantity = 9999;

    internal sealed record ObservedNpc(
        int Slot,
        NPC Instance,
        int Type,
        object? SpawnIdentity,
        string DisplayName,
        string TypeName,
        Point Tile,
        string[] ShopNames)
    {
        internal bool HasShop => ShopNames.Length > 0;

        internal bool IsCurrent() => Slot >= 0 && Slot < Main.maxNPCs &&
            ReferenceEquals(Main.npc[Slot], Instance) &&
            Instance is { active: true, life: > 0, friendly: true } &&
            Instance.type == Type &&
            ReferenceEquals(SpawnIdOf(Instance), SpawnIdentity) &&
            CanInteract(Instance);
    }

    internal sealed record TradeSummary(
        string Action,
        string NpcName,
        string? ShopName,
        int ItemType,
        int Requested,
        int Completed,
        long CoinsDeltaCopper,
        string? UnitPriceText,
        string? Dialogue,
        string? PartialReason);

    private static readonly Dictionary<string, int[]> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["商人"] = [NPCID.Merchant],
        ["旅商"] = [NPCID.TravellingMerchant],
        ["游商"] = [NPCID.TravellingMerchant],
        ["旅行商人"] = [NPCID.TravellingMerchant],
        ["军火商"] = [NPCID.ArmsDealer],
        ["武器商"] = [NPCID.ArmsDealer],
        ["树妖"] = [NPCID.Dryad],
        ["爆破专家"] = [NPCID.Demolitionist],
        ["炸弹人"] = [NPCID.Demolitionist],
        ["服装商"] = [NPCID.Clothier],
        ["裁缝"] = [NPCID.Clothier],
        ["哥布林"] = [NPCID.GoblinTinkerer],
        ["哥布林工匠"] = [NPCID.GoblinTinkerer],
        ["巫师"] = [NPCID.Wizard],
        ["机械师"] = [NPCID.Mechanic],
        ["护士"] = [NPCID.Nurse],
        ["向导"] = [NPCID.Guide],
        ["渔夫"] = [NPCID.Angler],
        ["蒸汽朋克人"] = [NPCID.Steampunker],
        ["染料商"] = [NPCID.DyeTrader],
        ["派对女孩"] = [NPCID.PartyGirl],
        ["机器侠"] = [NPCID.Cyborg],
        ["油漆工"] = [NPCID.Painter],
        ["巫医"] = [NPCID.WitchDoctor],
        ["海盗"] = [NPCID.Pirate],
        ["发型师"] = [NPCID.Stylist],
        ["骷髅商人"] = [NPCID.SkeletonMerchant],
        ["酒馆老板"] = [NPCID.DD2Bartender],
        ["酒保"] = [NPCID.DD2Bartender],
        ["高尔夫球手"] = [NPCID.Golfer],
        ["动物学家"] = [NPCID.BestiaryGirl],
        ["公主"] = [NPCID.Princess],
        ["松露人"] = [NPCID.Truffle],
        ["税收官"] = [NPCID.TaxCollector],
        ["圣诞老人"] = [NPCID.SantaClaus],
        ["老头"] = [NPCID.OldMan],
        ["老人"] = [NPCID.OldMan]
    };

    internal static bool CanInteract(NPC npc)
    {
        if (npc is not { active: true, life: > 0, friendly: true }) return false;
        bool? modCanChat = NPCLoader.CanChat(npc);
        if (modCanChat == false) return false;
        if (modCanChat == true) return true;
        return npc.townNPC || npc.isLikeATownNPC;
    }

    internal static string[] GetShopNames(NPC npc)
    {
        if (npc is not { active: true, life: > 0, friendly: true }) return [];
        if (NPCID.Sets.IsTownPet[npc.type]) return [];
        var names = new List<string>();
        foreach (AbstractNPCShop shop in NPCShopDatabase.AllShops)
        {
            if (shop.NpcType != npc.type) continue;
            if (!names.Contains(shop.FullName, StringComparer.OrdinalIgnoreCase))
                names.Add(shop.FullName);
        }
        return names.ToArray();
    }

    private static object? SpawnIdOf(NPC npc)
    {
        try { return npc.TryGetGlobalNPC<CombatHitProbe>(out var probe) ? probe.SpawnIdentity : npc; }
        catch { return npc; }
    }

    internal static ObservedNpc Observe(NPC npc)
    {
        string typeName = npc.TypeName;
        if (string.IsNullOrWhiteSpace(typeName)) typeName = Lang.GetNPCNameValue(npc.type);
        string full = npc.FullName ?? "";
        string display = string.IsNullOrWhiteSpace(full) ||
            (!string.IsNullOrWhiteSpace(npc.GivenName) && !full.Contains(npc.GivenName, StringComparison.OrdinalIgnoreCase))
            ? (string.IsNullOrWhiteSpace(npc.GivenName) ? typeName : $"{npc.GivenName}（{typeName}）")
            : full;
        return new ObservedNpc(
            npc.whoAmI,
            npc,
            npc.type,
            SpawnIdOf(npc),
            display,
            typeName,
            npc.Center.ToTileCoordinates(),
            GetShopNames(npc));
    }

    internal static ObservedNpc[] Nearby(Player actor, int horizontalTiles = DiscoveryHorizontalTiles,
        int verticalTiles = DiscoveryVerticalTiles)
    {
        Point origin = actor.Center.ToTileCoordinates();
        var list = new List<ObservedNpc>();
        for (int i = 0; i < Main.maxNPCs; i++)
        {
            NPC npc = Main.npc[i];
            if (!CanInteract(npc)) continue;
            Point tile = npc.Center.ToTileCoordinates();
            if (Math.Abs(tile.X - origin.X) > horizontalTiles || Math.Abs(tile.Y - origin.Y) > verticalTiles)
                continue;
            list.Add(Observe(npc));
        }
        return list.OrderBy(n => Vector2.DistanceSquared(actor.Center, n.Instance.Center)).ToArray();
    }

    internal static bool MatchesName(ObservedNpc npc, string query)
    {
        string target = query.Trim();
        if (target.Length == 0) return false;
        if (string.Equals(npc.DisplayName, target, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(npc.TypeName, target, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(npc.Instance.GivenName, target, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(Lang.GetNPCNameValue(npc.Type), target, StringComparison.OrdinalIgnoreCase))
            return true;
        if (npc.Instance.ModNPC is { } modNpc &&
            (string.Equals(modNpc.FullName, target, StringComparison.OrdinalIgnoreCase) ||
             string.Equals(modNpc.Name, target, StringComparison.OrdinalIgnoreCase)))
            return true;
        if (Aliases.TryGetValue(target, out int[]? ids) && Array.IndexOf(ids, npc.Type) >= 0)
            return true;
        return npc.DisplayName.Contains(target, StringComparison.OrdinalIgnoreCase) ||
            npc.TypeName.Contains(target, StringComparison.OrdinalIgnoreCase);
    }

    internal static ObservedNpc[] Filter(ObservedNpc[] all, Player actor, string query, bool requireShop,
        string? excludeName = null, int side = 0)
    {
        IEnumerable<ObservedNpc> queryable = all;
        if (!string.IsNullOrWhiteSpace(excludeName))
            queryable = queryable.Where(n => !MatchesName(n, excludeName));
        if (side != 0)
            queryable = queryable.Where(n => (n.Instance.Center.X - actor.Center.X) * side > 8f);
        if (!string.IsNullOrWhiteSpace(query) && query is not ("NPC" or "npc" or "商店" or "任意商人" or "附近商人" or "任意商店"))
            queryable = queryable.Where(n => MatchesName(n, query));
        ObservedNpc[] matched = queryable.ToArray();
        if (requireShop)
        {
            ObservedNpc[] withShop = matched.Where(n => n.HasShop).ToArray();
            if (withShop.Length > 0) return withShop;
        }
        return matched;
    }

    internal static bool InReach(Player actor, NPC npc)
    {
        if (npc is not { active: true, life: > 0 }) return false;
        int minX = Math.Clamp((int)(npc.position.X / 16f), 0, Main.maxTilesX - 1);
        int maxX = Math.Clamp((int)((npc.position.X + npc.width) / 16f), 0, Main.maxTilesX - 1);
        int minY = Math.Clamp((int)(npc.position.Y / 16f), 0, Main.maxTilesY - 1);
        int maxY = Math.Clamp((int)((npc.position.Y + npc.height) / 16f), 0, Main.maxTilesY - 1);
        for (int x = minX; x <= maxX; x++)
        {
            for (int y = minY; y <= maxY; y++)
            {
                if (actor.InInteractionRange(x, y, TileReachCheckSettings.Simple))
                    return true;
            }
        }
        return false;
    }

    internal static Vector2[] StandingPositions(Player actor, NPC npc)
    {
        Point center = npc.Bottom.ToTileCoordinates();
        var results = new List<Vector2>();
        for (int dx = -4; dx <= 4; dx++)
        {
            for (int dy = -3; dy <= 3; dy++)
            {
                int x = center.X + dx;
                int y = center.Y + dy;
                if (x < 2 || x >= Main.maxTilesX - 2 || y < 3 || y >= Main.maxTilesY - 2) continue;
                Vector2 feet = new(x * 16f + 8f, y * 16f);
                if (!TerrainRoute.Standable(actor, feet)) continue;
                Vector2 saved = actor.position;
                try
                {
                    actor.position = new(feet.X - actor.width * 0.5f, feet.Y - actor.height);
                    if (InReach(actor, npc)) results.Add(feet);
                }
                finally { actor.position = saved; }
            }
        }
        return results.OrderBy(p => Vector2.DistanceSquared(actor.Bottom, p)).ToArray();
    }

    internal static string DescribeNpc(Player actor, ObservedNpc npc)
    {
        int dx = (int)MathF.Round((npc.Instance.Center.X - actor.Center.X) / 16f);
        string side = dx < 0 ? $"左{Math.Abs(dx)}格" : dx > 0 ? $"右{dx}格" : "附近";
        return $"{npc.DisplayName}（{side}，{(npc.HasShop ? "有商店" : "无商店")}）";
    }

    internal static string SelectShopName(ObservedNpc npc, string? requestedShop, out string? error)
    {
        error = null;
        if (npc.ShopNames.Length == 0)
        {
            error = $"{npc.DisplayName} 不提供商店，只能对话";
            return "";
        }
        if (!string.IsNullOrWhiteSpace(requestedShop))
        {
            string[] matches = npc.ShopNames.Where(s =>
                string.Equals(s, requestedShop, StringComparison.OrdinalIgnoreCase) ||
                s.EndsWith("/" + requestedShop, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matches.Length == 1) return matches[0];
            error = $"{npc.DisplayName} 没有名为「{requestedShop}」的商店，可选：{string.Join("、", npc.ShopNames)}";
            return "";
        }
        string? defaultShop = npc.ShopNames.FirstOrDefault(s =>
            s.EndsWith("/Shop", StringComparison.OrdinalIgnoreCase));
        if (defaultShop != null) return defaultShop;
        if (npc.ShopNames.Length == 1) return npc.ShopNames[0];
        return npc.ShopNames[0];
    }

    // Runs a synchronous server-side native NPC/shop evaluation with Main.player[255]
    // temporarily pointing at the authoritative AI so vanilla and Mod Conditions reading
    // Main.LocalPlayer evaluate against the AI without ever mutating Main.myPlayer.
    private static T WithActorAsLocalPlayer<T>(Player actor, Func<T> action)
    {
        if (Main.netMode != NetmodeID.Server || Main.myPlayer != 255 || Main.player.Length <= 255)
            return action();
        Player previous = Main.player[255];
        Main.player[255] = actor;
        try { return action(); }
        finally { Main.player[255] = previous; }
    }

    private static readonly System.Reflection.PropertyInfo? TalkNpcProperty =
        typeof(Player).GetProperty(nameof(Player.talkNPC), System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);

    private static void SetTalkNpcSafe(Player actor, int npcIndex)
    {
        if (npcIndex < 0 || Main.ShopHelper != null && Main.BestiaryTracker?.Chats != null &&
            npcIndex < Main.maxNPCs && ContentSamples.NpcBestiaryCreditIdsByNpcNetIds.ContainsKey(Main.npc[npcIndex].netID))
        {
            actor.SetTalkNPC(npcIndex);
            return;
        }
        TalkNpcProperty?.SetValue(actor, npcIndex);
        try
        {
            actor.currentShoppingSettings = Main.ShopHelper != null && npcIndex >= 0 && npcIndex < Main.maxNPCs
                ? Main.ShopHelper.GetShoppingSettings(actor, Main.npc[npcIndex])
                : ShoppingSettings.NotInShop;
        }
        catch { actor.currentShoppingSettings = ShoppingSettings.NotInShop; }
    }

    private static T WithTalkingTo<T>(Player actor, NPC npc, Func<T> action)
    {
        int previousTalk = actor.talkNPC;
        ShoppingSettings previousSettings = actor.currentShoppingSettings;
        return WithActorAsLocalPlayer(actor, () =>
        {
            try
            {
                SetTalkNpcSafe(actor, npc.whoAmI);
                return action();
            }
            finally
            {
                SetTalkNpcSafe(actor, previousTalk);
                actor.currentShoppingSettings = previousSettings;
            }
        });
    }

    internal static string ReadChat(Player actor, ObservedNpc npc) =>
        WithTalkingTo(actor, npc.Instance, () =>
        {
            if (Terraria.GameInput.PlayerInput.CurrentProfile == null)
            {
                try { Terraria.GameInput.PlayerInput.Initialize(); } catch { }
            }
            string line;
            try { line = npc.Instance.GetChat() ?? ""; }
            catch { line = ""; }
            line = line.Replace('\r', ' ').Replace('\n', ' ').Trim();
            if (line.Length > 240) line = line[..240] + "…";
            return line.Length > 0 ? $"{npc.DisplayName} 说：「{line}」" : $"已与 {npc.DisplayName} 对话。";
        });

    private static Chest BuildActiveShop(Player actor, NPC npc, string shopName)
    {
        var shop = new Chest(bank: true);
        shop.SetupShop(shopName, npc);
        return shop;
    }

    internal static string BrowseShop(Player actor, ObservedNpc npc, string shopName, int filterItemType = 0) =>
        WithTalkingTo(actor, npc.Instance, () =>
        {
            Chest shop = BuildActiveShop(actor, npc.Instance, shopName);
            var entries = new List<string>();
            for (int i = 0; i < shop.item.Length; i++)
            {
                Item item = shop.item[i];
                if (item == null || item.IsAir || item.type <= ItemID.None) continue;
                if (filterItemType > 0 && item.type != filterItemType) continue;
                string price;
                if (item.shopSpecialCurrency != -1)
                    price = "特殊货币（暂不支持直接购买）";
                else
                {
                    actor.GetItemExpectedPrice(item, out _, out long buyPrice);
                    price = buyPrice <= 0 ? "免费" : FormatCoins(buyPrice);
                }
                entries.Add($"{item.Name}（{price}）");
            }
            if (entries.Count == 0)
            {
                return filterItemType > 0
                    ? $"{npc.DisplayName} 当前商店没有出售 {Lang.GetItemNameValue(filterItemType)}"
                    : $"{npc.DisplayName} 当前商店暂无可售商品";
            }
            const int maxShown = 16;
            string shown = string.Join("、", entries.Take(maxShown));
            string tail = entries.Count > maxShown ? $" 等共 {entries.Count} 种商品" : $"（共 {entries.Count} 种）";
            return $"{npc.DisplayName} 当前在售：{shown}{tail}";
        });

    internal static bool TryBuy(Player actor, ObservedNpc npc, string shopName, int itemType, int requestedQuantity,
        Func<bool> authorized, out TradeSummary summary, out string failure)
    {
        failure = "";
        int boughtCount = 0;
        long totalSpent = 0;
        string? unitPriceText = null;
        string? partialReason = null;

        (bool ok, string err) = WithTalkingTo(actor, npc.Instance, () =>
        {
            if (!authorized() || !npc.IsCurrent() || !InReach(actor, npc.Instance))
                return (false, "目标 NPC 已离开或任务授权已失效");
            Chest shop = BuildActiveShop(actor, npc.Instance, shopName);
            Item? stock = null;
            for (int i = 0; i < shop.item.Length; i++)
            {
                if (shop.item[i] is { IsAir: false } candidate && candidate.type == itemType)
                {
                    stock = candidate;
                    break;
                }
            }
            if (stock == null)
                return (false, $"{npc.DisplayName} 当前商店未出售 {Lang.GetItemNameValue(itemType)}");
            if (stock.shopSpecialCurrency != -1)
                return (false, $"{stock.Name} 需要特殊货币交易，当前暂缓支持特殊货币购买");

            actor.GetItemExpectedPrice(stock, out _, out long expectedBuy);
            unitPriceText = expectedBuy <= 0 ? "免费" : FormatCoins(expectedBuy);

            for (int n = 0; n < requestedQuantity; n++)
            {
                if (!authorized() || !npc.IsCurrent() || !InReach(actor, npc.Instance))
                {
                    partialReason = "交易中途 NPC 离开或授权失效";
                    break;
                }
                if (!PlayerLoader.CanBuyItem(actor, npc.Instance, shop.item, stock))
                {
                    partialReason = "当前不满足原生购买条件";
                    break;
                }
                actor.GetItemExpectedPrice(stock, out _, out long unitPrice);
                if (!CanFitInInventory(actor, stock, 1))
                {
                    partialReason = "AI 普通背包容量不足";
                    break;
                }
                if (!actor.CanAfford(unitPrice, -1))
                {
                    partialReason = $"货币不足（单价 {FormatCoins(unitPrice)}，当前持有 {FormatCoins(CountCoins(actor))}）";
                    break;
                }
                long coinsBefore = CountCoins(actor);
                if (!actor.BuyItem(unitPrice, -1))
                {
                    partialReason = "原生支付未通过";
                    break;
                }
                long coinsAfter = CountCoins(actor);
                long delta = Math.Max(0, coinsBefore - coinsAfter);

                Item purchased = stock.Clone();
                purchased.isAShopItem = false;
                purchased.buyOnce = false;
                purchased.shopCustomPrice = null;
                purchased.stack = 1;
                if (!PlaceInInventory(actor, purchased))
                {
                    // Guarded by CanFitInInventory above; if unexpectedly rejected, drop on ground and sync.
                    int drop = Item.NewItem(actor.GetSource_Misc("TPA_ShopOverflow"), actor.position, actor.width, actor.height,
                        purchased.type, purchased.stack, false, purchased.prefix);
                    if (drop >= 0 && drop < Main.maxItems)
                        NetMessage.SendData(MessageID.SyncItem, number: drop);
                }
                PlayerLoader.PostBuyItem(actor, npc.Instance, shop.item, purchased);
                boughtCount++;
                totalSpent += delta;
                if (stock.buyOnce)
                {
                    if (boughtCount < requestedQuantity)
                        partialReason = "该商品为单次限购";
                    break;
                }
            }

            if (boughtCount == 0)
                return (false, partialReason ?? "未能完成购买");
            return (true, "");
        });

        failure = err;
        summary = new TradeSummary("buy", npc.DisplayName, shopName, itemType, requestedQuantity, boughtCount,
            -totalSpent, unitPriceText, null, partialReason);
        return ok;
    }

    internal static bool TrySell(Player actor, ObservedNpc npc, string shopName, int itemType, int requestedQuantity,
        Func<bool> authorized, out TradeSummary summary, out string failure)
    {
        failure = "";
        int soldCount = 0;
        long totalEarned = 0;
        string? partialReason = null;

        (bool ok, string err) = WithTalkingTo(actor, npc.Instance, () =>
        {
            if (!authorized() || !npc.IsCurrent() || !InReach(actor, npc.Instance))
                return (false, "目标 NPC 已离开或任务授权已失效");
            if (itemType is ItemID.CopperCoin or ItemID.SilverCoin or ItemID.GoldCoin or ItemID.PlatinumCoin)
                return (false, "不能出售钱币");

            Chest shop = BuildActiveShop(actor, npc.Instance, shopName);
            int remaining = requestedQuantity;
            bool foundAnySlot = false;
            bool blockedByFavorite = false;

            for (int slot = 0; slot < WorldChest.InventorySlots && remaining > 0; slot++)
            {
                Item item = actor.inventory[slot];
                if (item == null || item.IsAir || item.type != itemType) continue;
                if (item.favorited)
                {
                    blockedByFavorite = true;
                    continue;
                }
                if (item.IsACoin) continue;
                foundAnySlot = true;

                if (!authorized() || !npc.IsCurrent() || !InReach(actor, npc.Instance))
                {
                    partialReason = "出售中途 NPC 离开或授权失效";
                    break;
                }

                int take = Math.Min(item.stack, remaining);
                actor.GetItemExpectedPrice(item, out long calcForSelling, out _);
                if (calcForSelling <= 0)
                {
                    partialReason = $"{item.Name} 没有售价，无法出售";
                    break;
                }
                if (!PlayerLoader.CanSellItem(actor, npc.Instance, shop.item, item))
                {
                    partialReason = $"原生规则不允许出售 {item.Name}";
                    break;
                }

                Item soldSnapshot = item.Clone();
                soldSnapshot.stack = take;
                long coinsBefore = CountCoins(actor);
                bool accepted = actor.SellItem(item, take);
                if (!accepted)
                {
                    partialReason = "背包或钱币栏容量不足，无法收款";
                    break;
                }
                long coinsAfter = CountCoins(actor);
                item.stack -= take;
                if (item.stack <= 0) item.TurnToAir();
                PlayerLoader.PostSellItem(actor, npc.Instance, shop.item, soldSnapshot);

                soldCount += take;
                remaining -= take;
                totalEarned += Math.Max(0, coinsAfter - coinsBefore);
            }

            if (soldCount == 0)
            {
                if (partialReason != null) return (false, partialReason);
                if (!foundAnySlot && blockedByFavorite)
                    return (false, $"背包里的 {Lang.GetItemNameValue(itemType)} 已收藏保护，未出售");
                return (false, $"普通背包里没有可出售的未收藏 {Lang.GetItemNameValue(itemType)}");
            }
            if (remaining > 0 && partialReason == null)
                partialReason = $"普通背包中可出售的未收藏数量仅 {soldCount} 件";
            return (true, "");
        });

        failure = err;
        summary = new TradeSummary("sell", npc.DisplayName, shopName, itemType, requestedQuantity, soldCount,
            totalEarned, null, null, partialReason);
        return ok;
    }

    internal static bool CanFitInInventory(Player actor, Item template, int count)
    {
        int need = count;
        int maxStack = Math.Max(1, template.maxStack);
        for (int i = 0; i < WorldChest.InventorySlots && need > 0; i++)
        {
            Item slot = actor.inventory[i];
            if (slot == null || slot.IsAir)
            {
                need -= maxStack;
                continue;
            }
            if (slot.type == template.type && slot.prefix == template.prefix && slot.stack < slot.maxStack &&
                ItemLoader.CanStack(slot, template))
                need -= slot.maxStack - slot.stack;
        }
        return need <= 0;
    }

    private static bool PlaceInInventory(Player actor, Item item)
    {
        if (item.maxStack > 1)
        {
            for (int i = 0; i < WorldChest.InventorySlots; i++)
            {
                Item slot = actor.inventory[i];
                if (slot != null && !slot.IsAir && slot.type == item.type && slot.prefix == item.prefix &&
                    slot.stack < slot.maxStack && ItemLoader.CanStack(slot, item))
                {
                    int room = slot.maxStack - slot.stack;
                    int add = Math.Min(room, item.stack);
                    ItemLoader.OnStack(slot, item, add);
                    slot.stack += add;
                    item.stack -= add;
                    if (item.stack <= 0) return true;
                }
            }
        }
        for (int i = 0; i < WorldChest.InventorySlots; i++)
        {
            if (actor.inventory[i] == null || actor.inventory[i].IsAir)
            {
                actor.inventory[i] = item;
                return true;
            }
        }
        return false;
    }

    internal static long CountCoins(Player actor)
    {
        long total = 0;
        for (int i = 0; i < 54; i++)
        {
            Item item = actor.inventory[i];
            if (item == null || item.IsAir || item.stack <= 0) continue;
            total += item.type switch
            {
                ItemID.CopperCoin => item.stack,
                ItemID.SilverCoin => item.stack * 100L,
                ItemID.GoldCoin => item.stack * 10_000L,
                ItemID.PlatinumCoin => item.stack * 1_000_000L,
                _ => 0L
            };
        }
        return total;
    }

    internal static string FormatCoins(long copper)
    {
        if (copper <= 0) return "0铜";
        long platinum = copper / 1_000_000;
        copper %= 1_000_000;
        long gold = copper / 10_000;
        copper %= 10_000;
        long silver = copper / 100;
        copper %= 100;
        var parts = new List<string>(4);
        if (platinum > 0) parts.Add($"{platinum}铂金");
        if (gold > 0) parts.Add($"{gold}金");
        if (silver > 0) parts.Add($"{silver}银");
        if (copper > 0) parts.Add($"{copper}铜");
        return string.Concat(parts);
    }
}
