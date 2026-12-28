using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace TerrariaPlayerAgent.Common;

internal static class MultiplayerInventory
{
    private static readonly Regex Request = new(
        $@"^(?:请\s*)?(?:(?<drop>给我|丢出|丢下|丢掉|扔出|扔下|扔掉|丢|扔)\s*(?<count>{WoodCollectionPolicy.QuantityPattern})?\s*(?:个|块|份|瓶|把|件|枚|支)?\s*|(?<select>切换到|换上|换到|选中)\s*|(?<query>你?有多少)\s*)(?<item>[^，,；;。！？!?]+)$");

    internal static bool IsCountQuery(string text) => Request.Match(text).Groups["query"].Success;
    internal static bool IsDelivery(string text) => Request.Match(text).Groups["drop"].Success;

    internal static bool TryHandle(string text, Player actor, Player controller, DemoPlayerSystem demo,
        Action stop, out string reply)
    {
        reply = "";
        if (text is "你背包里有什么" or "背包" or "查看背包")
        {
            var inventory = actor.inventory.Take(50).Concat(actor.inventory.Skip(54).Take(4))
                .Where(item => !item.IsAir).ToArray();
            reply = inventory.Length == 0 ? "[TPA] 背包为空。" : "[TPA] " +
                string.Join("、", inventory.Select(item => $"{item.AffixName()}×{item.stack}"));
            return true;
        }
        Match match = Request.Match(text);
        if (!match.Success) return false;
        // A combined combat request must reach the combat dispatcher with its weapon intact.
        if (match.Groups["select"].Success && (text.Contains("攻击") || text.Contains("傀儡") ||
            text.Contains("史莱姆") || text.Contains("射击") || text.Contains("打中"))) return false;
        int count = match.Groups["count"].Success ? WoodCollectionPolicy.ParseQuantity(match.Groups["count"].Value) : 1;
        if (match.Groups["drop"].Success && count is < 1 or > 9999)
        {
            reply = "[TPA] 请指定 1–9999 个物品，例如「给我两个木材」。";
            return true;
        }
        string name = match.Groups["item"].Value.Trim();
        int type = name switch
        {
            "木材" => ItemID.Wood, "木剑" => ItemID.WoodenSword, "铁阔剑" => ItemID.IronBroadsword,
            "木弓" => ItemID.WoodenBow, "木箭" => ItemID.WoodenArrow,
            "铜短剑" => ItemID.CopperShortsword, "石块" => ItemID.StoneBlock, "泥土块" => ItemID.DirtBlock,
            "铜矿" => ItemID.CopperOre, "锡矿" => ItemID.TinOre, _ => 0
        };
        if (name.StartsWith('#')) int.TryParse(name.AsSpan(1), out type);
        else if (type == 0 && CraftingRequest.ResolveItem(name) is [int resolved])
            type = resolved;
        bool query = match.Groups["query"].Success;
        var candidates = Enumerable.Range(0, 50);
        candidates = candidates.Concat(Enumerable.Range(54, 4));
        var slots = candidates.Where(slot => !actor.inventory[slot].IsAir &&
            (type > 0 ? actor.inventory[slot].type == type :
                string.Equals(actor.inventory[slot].Name, name, StringComparison.OrdinalIgnoreCase))).ToArray();
        int total = slots.Sum(slot => actor.inventory[slot].stack);
        int transferable = slots.Where(slot => slot < 50 && !actor.inventory[slot].favorited)
            .Sum(slot => actor.inventory[slot].stack);
        int[] regular = slots.Where(slot => slot < 50).ToArray();
        if (slots.Select(slot => actor.inventory[slot].type).Distinct().Count() > 1)
            reply = "[TPA] 物品名有歧义，请指定完整物品名。";
        else if (query)
            reply = $"[TPA] 当前背包有 {total} 个 {name}，可交付 {transferable} 个。";
        else if (actor.dead)
            reply = "[TPA] AI 已死亡，重生后才能操作背包。";
        else if (slots.Length == 0)
            reply = $"[TPA] 背包里没有 {name}。";
        else if (regular.Length == 0)
            reply = $"[TPA] {name}×{total} 在弹药栏，只能操作普通背包物品。";
        else if (match.Groups["select"].Success)
        {
            if (actor.itemAnimation > 0) reply = "[TPA] 请等当前物品使用结束再换装。";
            else
            {
                stop();
                int crafted = demo.CraftedSlot(actor, actor.inventory[regular[0]].type);
                int selected = crafted >= 0 ? crafted : regular[0];
                reply = demo.SelectItem(selected) ?
                    $"[TPA] 已选中{actor.HeldItem.AffixName()}。" : "[TPA] 选槽失败。";
            }
        }
        else if (controller.dead || !actor.WithinRange(controller.Center, 96))
            reply = "[TPA] 请到 AI 身边再领取物品。";
        else if (actor.itemAnimation > 0)
            reply = "[TPA] 请等当前物品使用结束再交付。";
        else
            reply = transferable < count ?
                $"[TPA] 可交付库存仅有 {transferable}，共持有 {total}（弹药栏和收藏品保留），未执行。" :
                Drop(actor, controller, regular, count, stop, demo);
        return true;
    }

    internal static bool DropPanelItem(Player actor, Player controller, int slot, Action stop, DemoPlayerSystem demo, out string message)
    {
        if (!actor.WithinRange(controller.Center, 96)) { message = "[TPA] 请到 AI 身边再领取物品。"; return false; }
        if (actor.itemAnimation > 0 || actor.itemTime > 0) { message = "[TPA] 请等当前物品使用结束再领取。"; return false; }
        if (!WorldChest.Available(actor.inventory[slot])) { message = "[TPA] 该物品不可交付。"; return false; }
        return TryDrop(actor, controller, [slot], 1, stop, demo, out message);
    }

    internal static string Drop(Player actor, Player controller, int[] slots, int count, Action stop, DemoPlayerSystem demo,
        Func<bool>? owns = null)
    {
        TryDrop(actor, controller, slots, count, stop, demo, out string message, owns);
        return message;
    }

    internal static bool TryDrop(Player actor, Player controller, int[] slots, int count, Action stop,
        DemoPlayerSystem demo, out string message, Func<bool>? owns = null)
    {
        int remaining = count;
        var plan = new List<(int Slot, Item Original, int OriginalStack, int Quantity)>();
        foreach (int slot in slots)
        {
            var item = actor.inventory[slot];
            if (item.favorited) continue;
            int quantity = Math.Min(remaining, item.stack);
            plan.Add((slot, item, item.stack, quantity));
            remaining -= quantity;
            if (remaining == 0) break;
        }
        if (remaining > 0 || count <= 0) { message = $"[TPA] 可交付库存仅有 {count - remaining}，未执行。"; return false; }

        // Ordinary handoff must not become a lava offering (even outside the
        // Underworld, the native lava handler can kill a Guide).
        if (plan.Any(e => e.Original.type == ItemID.GuideVoodooDoll) &&
            (!LocalTerrain.Grounded(actor) || !TerrainRoute.CanWalkStraight(actor, actor.Bottom, 24) ||
             !TerrainRoute.CanWalkStraight(actor, actor.Bottom, -24) ||
             Collision.LavaCollision(actor.position - new Vector2(32, 8), actor.width + 64, actor.height + 24)))
        {
            message = "[TPA] 向导巫毒娃娃只能在远离岩浆的平地交接，请先换位置。";
            return false;
        }
        var free = Enumerable.Range(0, Main.maxItems).Where(slot =>
            !Main.item[slot].active && Main.timeItemSlotCannotBeReusedFor[slot] == 0)
            .Take(plan.Count).ToArray();
        if (free.Length != plan.Count) { message = "[TPA] 世界掉落物已满，未执行。"; return false; }
        var before = free.Select(slot => Main.item[slot]).ToArray();
        var remainders = new List<Item>();
        int attempted = 0;
        try
        {
            foreach (var entry in plan)
            {
                Item remainder = entry.Quantity == entry.OriginalStack ? new Item() : entry.Original.Clone();
                Item portion = remainder.IsAir ? entry.Original.Clone() :
                    ItemLoader.TransferWithLimit(remainder, entry.Quantity);
                if (portion.type != entry.Original.type || portion.stack != entry.Quantity ||
                    (remainder.IsAir ? 0 : remainder.stack) != entry.OriginalStack - entry.Quantity)
                    throw new InvalidOperationException("The native split did not preserve the inventory balance.");
                portion.favorited = false;
                int expected = free[attempted];
                if (!ReferenceEquals(Main.item[expected], before[attempted]) || Main.item[expected].active)
                    throw new InvalidOperationException("A planned world slot changed during the handoff.");
                attempted++;
                int slot = Item.NewItem(actor.GetSource_Misc("TPA resource handoff"), actor.Hitbox, portion,
                    noBroadcast: true);
                if (slot != expected || !Main.item[slot].active ||
                    !WorldChest.Equivalent(portion, Main.item[slot]))
                    throw new InvalidOperationException("The native drop did not preserve the planned slot, type and stack.");
                remainders.Add(remainder);
            }
            if (owns != null && !owns()) throw new InvalidOperationException("Handoff authorization changed");
            if (plan.Any(entry => !ReferenceEquals(actor.inventory[entry.Slot], entry.Original) ||
                entry.Original.stack != entry.OriginalStack))
                throw new InvalidOperationException("The AI inventory changed during the handoff.");
        }
        catch (Exception ex)
        {
            for (int i = 0; i < attempted; i++) Main.item[free[i]] = before[i];
            demo.Mod.Logger.Error($"[TPA-MP] Resource handoff rolled back: {ex}");
            message = "[TPA] 掉落失败，AI 库存未扣除。";
            return false;
        }
        stop();
        for (int i = 0; i < plan.Count; i++) actor.inventory[plan[i].Slot] = remainders[i];
        int direction = controller.Center.X < actor.Center.X ? -1 : 1;
        foreach (int slot in free)
        {
            Item groundItem = Main.item[slot];
            groundItem.velocity = groundItem.type == ItemID.GuideVoodooDoll
                ? Vector2.Zero : new Vector2(direction * 4 + actor.velocity.X, -2);
            groundItem.noGrabDelay = 30;
            NetMessage.SendData(MessageID.SyncItem, number: slot);
            // FindOwner can reserve a fresh drop for the virtual Player for 300 ticks.
            // Only direct nearby handoffs to the recipient. Pickup remains native.
            if (Main.netMode == NetmodeID.Server && controller.active && !controller.dead &&
                actor.WithinRange(controller.Center, 96) && Main.player[controller.whoAmI] == controller)
            {
                groundItem.playerIndexTheItemIsReservedFor = controller.whoAmI;
                groundItem.timeSinceTheItemHasBeenReservedForSomeone = 0;
                NetMessage.SendData(MessageID.ItemOwner, number: slot);
            }
        }
        demo.Mod.Logger.Info($"[TPA-MP] Inventory drop item={plan[0].Original.type}, count={count}, groundSlots={string.Join(",", free)}");
        message = $"[TPA] 已丢出 {count} 个{plan[0].Original.Name}，请拾取。";
        return true;
    }
}
