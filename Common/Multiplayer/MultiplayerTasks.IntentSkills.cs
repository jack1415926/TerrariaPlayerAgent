using System;
using System.Linq;
using System.Text.Json;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace TerrariaPlayerAgent.Common;

public sealed partial class MultiplayerTasks
{
    // Proposal descriptors share the skill parameter validator. Only the player confirmation path can execute these.
    private sealed record IntentSkill(string Id, string Description, Parameter[] Parameters);
    private static readonly Parameter IntentItem = new("item", TextLimit: 80);
    private static readonly Parameter IntentCount = new("quantity", 1, 9999);
    private static readonly Parameter IntentChest = new("chest", 1, 17);
    private static readonly Parameter IntentCraftCount = new("quantity", 1, CraftingRequest.MaxQuantity);

    private static readonly IntentSkill[] IntentSkills =
    [
        new("move", "Timed horizontal movement. side is left or right and seconds is a whole number. No destination claim.", [new("side", TextLimit: 5), new("seconds", 1, TimedMoveMaxSeconds)]),
        new("follow", "Follow the controller.", []),
        new("return", "Come back to the controller.", []),
        new("wait", "Wait in place.", []),
        new("hold_fire", "Stop attacking, including self-defense until the player allows it again.", []),
        new("pickup_item", "Pick up one entire drop using its observed choice number.", [new("drop", 1, 12)]),
        new("collect", "Collect an exact quantity of a named resource without opening a path. Use '附近资源' only if the player requests any nearby resource.", [IntentItem, new("quantity", 1, 80)]),
        new("attack", "Attack one observed enemy with the normal weapon selection, limited by hit count.", [new("enemy", 1, 12), new("hits", 1, LocalCombat.MaxRequestedHits)]),
        new("equip", "Equip a named weapon, tool or piece of functional gear.", [IntentItem]),
        new("use_item", "Use a named item through the existing survival item handler.", [IntentItem]),
        new("query_inventory", "Show AI inventory to the player.", []),
        new("deliver_item", "Give an exact quantity of a named item from the AI backpack to the controller.", [IntentItem, IntentCount]),
        new("deliver_recent_gear", "Give the most recently crafted, individually traceable gear still in the AI backpack.", []),
        new("query_chest", "Read one observed ordinary chest through its usual approach/check.", [IntentChest, IntentItem with { Optional = true }]),
        new("take_chest", "Take an exact item quantity from one observed ordinary chest.", [IntentChest, IntentItem, IntentCount]),
        new("put_chest", "Deposit an exact item quantity into one observed ordinary chest.", [IntentChest, IntentItem, IntentCount]),
        new("sort_warehouse", "Reorganize observed chests without expansion or renaming. Specify the chest choice for a single box; omit chest only for the whole local warehouse. Specify category such as 矿石, or '全部' only if requested.", [new("category", TextLimit: 32), IntentChest with { Optional = true }]),
        new("craft_item", "Craft the exact item and quantity using AI inventory at a current station.", [IntentItem, IntentCraftCount]),
        new("autocraft", "Prepare materials and craft with the usual autonomous executor and existing grants. equip=1 equips one result.", [IntentItem, IntentCraftCount, new("equip", 0, 1)]),
        new("craft_armor_set", "Craft a named three-piece armor family such as 木. source_chest is required if the player asks for warehouse materials. 0 means AI backpack only.", [new("family", TextLimit: 40), new("source_chest", 0, 17)]),
        new("fill_selection", "Fill the player's current wand selection with one named building material, using AI stock.", [IntentItem]),
        new("place_at_mark", "Place one named building item at the player's wand mark.", [IntentItem]),
        new("query_magic_storage", "Read a named item's count from the unique usable nearby Magic Storage network.", [IntentItem]),
        new("take_magic_storage", "Withdraw the exact item and quantity from the unique usable nearby Magic Storage network.", [IntentItem, IntentCount]),
        new("put_magic_storage", "Deposit the exact item and quantity into the unique usable nearby Magic Storage network.", [IntentItem, IntentCount])
    ];

    private IntentOffer? PrepareCheckedIntent(string skill, Goal goal, IntentRun intent, Player actor, int sender,
        JsonElement args, out string failure)
    {
        failure = "目标参数不完整，请明确操作、对象和数量。";
        return Array.Find(IntentSkills, entry => entry.Id == skill) is { } definition &&
            ValidateParameters(definition.Parameters, args) ? PrepareIntent(skill, goal, intent, actor, sender, args, out failure) : null;
    }

    private IntentOffer? PrepareIntent(string skill, Goal goal, IntentRun intent, Player actor, int sender,
        JsonElement args, out string failure)
    {
        string ItemText() => IntentText(args, "item");
        int Number(string key) => args.TryGetProperty(key, out var value) ? value.GetInt32() : 0;
        (bool, string) RejectChanged() => (false, "[TPA] 目标已变化或不可用，请重新下令。");
        (bool, string) Accepted(string reply) => (true, reply);
        bool CurrentChest(WorldChest box) => box.IsNearby(actor) && !box.Locked && !box.Busy;
        WorldChest? ChestAt(int index) => index >= 1 && index <= intent.Chests.Length ? intent.Chests[index - 1] : null;
        string Label(WorldChest b) => $"「{b.Name}」({b.Tile.X}, {b.Tile.Y})";
        bool ceaseFire = MultiplayerLocalGoals.HasCeaseFireClause(MultiplayerLocalGoals.Normalize(goal.text));
        IntentOffer Local(string description, string command, bool selection = false, CombatTarget? target = null) =>
            new(description, () =>
            {
                bool accepted = QueueLocalGoal(sender, command, command, actor, out string reply, out _, target);
                if (accepted && ceaseFire && skill != "hold_fire")
                {
                    // A compound order may tighten fire restrictions but cannot lift one.
                    protectedNpc = null;
                    holdFireGeneration = Demo.ActorGeneration;
                    reply += " 本次已禁攻，自卫也遵守。";
                }
                return (accepted, reply);
            }, selection);

        failure = "请明确要操作的对象。";
        if (ceaseFire && skill is not ("collect" or "follow" or "return" or "wait" or "hold_fire"))
        {
            failure = "请将禁攻和这项操作分开下达。";
            return null;
        }
        if (ceaseFire && skill == "hold_fire" && goal.text.IndexOfAny(['，', ',', '；', ';']) >= 0)
        {
            failure = "停手后的下一步是什么？请指定目标和数量。";
            return null;
        }
        string prefix = ceaseFire && skill != "hold_fire" ? "禁攻，并" : "";
        switch (skill)
        {
            case "move":
                string side = IntentText(args, "side");
                int seconds = Number("seconds");
                if (side is not ("left" or "right")) { failure = "请明确移动方向和时长。"; return null; }
                return new($"向{(side == "left" ? "左" : "右")}尝试移动 {seconds} 秒", () =>
                    Accepted(StartTimedMove(side == "left", seconds)));
            case "follow": return Local(prefix + "跟随你", "跟随我");
            case "return": return Local(prefix + "回到你身边", "回来");
            case "wait": return Local(prefix + "原地等候", "原地等候");
            case "hold_fire": return Local("禁止攻击，包括自卫", "停手");
            case "query_inventory": return Local("查看 AI 背包", "查看背包");
            case "pickup_item":
                int dropIndex = Number("drop") - 1;
                if (dropIndex >= intent.Drops.Length) return null;
                var (drop, count) = intent.Drops[dropIndex];
                if (!drop.IsCurrent(actor) || drop.Instance.stack != count) return null;
                return new($"捡起整堆 {MultiplayerPickup.DescribeDrop(actor, drop.Instance)}", () =>
                    drop.IsCurrent(actor) && drop.Instance.stack == count &&
                    actor.ItemSpace(drop.Instance).CanTakeItemToPersonalInventory
                        ? Accepted(StartPickup(CreateGoal(goal.text, ""), actor, drop.Slot)) : RejectChanged());
            case "attack":
                int enemyIndex = Number("enemy") - 1;
                if (enemyIndex >= intent.Enemies.Length) return null;
                CombatTarget enemy = intent.Enemies[enemyIndex];
                int hits = Number("hits");
                return Local($"限 {hits} 次命中，攻击 {enemy.Npc.FullName}（候选 {enemyIndex + 1}）",
                    $"攻击{(enemy.Type == NPCID.TargetDummy ? "傀儡" : "敌怪")} {hits} 次", target: enemy);
            case "sort_warehouse":
                string category = IntentText(args, "category");
                StockGroup? group = Category(category);
                if (group == null && category != "全部") { failure = "请明确仓库分类。"; return null; }
                var area = WorldChest.DiscoveryArea(actor);
                int sortChoice = Number("chest");
                var boxes = sortChoice == 0 ? intent.Chests.ToList() : new System.Collections.Generic.List<WorldChest>();
                if (sortChoice > 0 && ChestAt(sortChoice) is { } sortedChest) boxes.Add(sortedChest);
                if (boxes.Count is 0 or > 16 || !boxes.All(b => CurrentChest(b) &&
                    area.Contains(new Rectangle(b.Tile.X, b.Tile.Y, 2, 2))))
                { failure = "需要 1–16 个范围内未锁定且未使用的普通宝箱。"; return null; }
                return new($"整理 {category}，涉及 {string.Join("、", boxes.Select(Label))}，保留箱名，不扩容", () =>
                    boxes.All(CurrentChest)
                        ? Accepted(StartWarehouseOrder(goal.text, actor, boxes, area, group, keep: true)) : RejectChanged());
            case "craft_armor_set":
                var pieces = CraftingRequest.ArmorList(IntentText(args, "family"));
                if (pieces.Length != 3) { failure = "无法唯一确定该系列的三件装备，请指定护甲系列。"; return null; }
                int chestIndex = Number("source_chest");
                if (chestIndex == 0 && (goal.text.Contains("仓库") || goal.text.Contains("材料箱")))
                { failure = IntentQuestion("chest", intent); return null; }
                WorldChest? source = ChestAt(chestIndex);
                if (chestIndex > 0 && (source == null || !CurrentChest(source)))
                { failure = IntentQuestion("chest", intent); return null; }
                var targets = pieces.Select(type => new CraftPlan.Target(type, 1)).ToArray();
                return new($"制作各一件 {string.Join("、", pieces.Select(WeaponName))}，取料范围为 AI 背包" +
                    (source == null ? "" : $"及 {Label(source)}，余料归还"), () =>
                    source == null || CurrentChest(source)
                        ? Accepted(StartCraftBatch(goal.text, actor, targets, source == null ? [] : [source], null,
                            null, false, source != null, false, null, null)) : RejectChanged());
            case "deliver_recent_gear":
                if (Demo.RecentCraftedGear(actor, goal.controllerToken) is not { } item)
                { failure = "未确认有可交付的近期成品，请用明确的物品名称和数量重新下令。"; return null; }
                return new($"交付近期制作的 {item.AffixName()} ×1 给你", () =>
                {
                    int slot = Array.IndexOf(actor.inventory, item, 0, WorldChest.InventorySlots);
                    if (!ReferenceEquals(Demo.RecentCraftedGear(actor, goal.controllerToken), item) || slot < 0 ||
                        actor.itemAnimation > 0 || !actor.WithinRange(Main.player[sender].Center, 96)) return RejectChanged();
                    return Accepted(MultiplayerInventory.Drop(actor, Main.player[sender], [slot], 1, StopKeepingFollow, Demo));
                });
        }
        int type = 0;
        if (ItemText().Length != 0 && CraftingRequest.ResolveItem(ItemText()) is [int resolved]) type = resolved;
        bool anyResource = skill == "collect" && ItemText() == "附近资源";
        if (type == 0 && !anyResource && !(skill == "query_chest" && ItemText().Length == 0))
        {
            failure = "请指定可唯一识别的完整物品名。";
            return null;
        }
        string name = anyResource ? "附近资源" : type > 0 ? WeaponName(type) : "";
        string typed = anyResource ? "附近资源" : $"#{type}";
        int quantity = Number("quantity");
        switch (skill)
        {
            case "collect": return Local($"{prefix}采集 {name} ×{quantity}，无需开路", $"采集{quantity}个{typed}");
            case "equip":
                return Local($"装备 {name}", ContentSamples.ItemsByType.TryGetValue(type, out Item? sample) &&
                    SurvivalEquipment.Wearable(sample) ? $"穿戴{typed}" : $"切换到{typed}");
            case "use_item": return Local($"使用一次 {name}", $"use {type}");
            case "deliver_item" when goal.text.Contains("刚做") || goal.text.Contains("刚才做") ||
                goal.text.Contains("刚制作"):
                failure = "这条目标指向近期成品，请明确成品身份。";
                return null;
            case "deliver_item": return Local($"交付 {name} ×{quantity} 给你", $"给我{quantity}个{typed}");
            case "craft_item": return Local($"用 AI 背包物资制作 {name} ×{quantity}", $"制作{quantity}个{typed}");
            case "autocraft":
                bool equip = Number("equip") == 1;
                return Local($"自主准备 {name} ×{quantity}{(equip ? " 并装备" : "")}，沿用现有共享授权",
                    $"autocraft {type} {quantity}{(equip ? " equip" : "")}");
            case "place_at_mark":
                if (intent.Selection.Mark is not { } mark) break;
                string placement = ContentSamples.ItemsByType.TryGetValue(type, out Item? material) && material.createWall > 0
                    ? "wall" : "place";
                return Local($"在标记格 ({mark.X}, {mark.Y}) 放置 {name}", $"build {placement} {mark.X} {mark.Y} {type}", true);
            case "fill_selection":
                if (intent.Selection.Area is not { } region) break;
                return Local($"用 AI 背包里的 {name} 铺设选区 ({region.X}, {region.Y})，大小 {region.Width}×{region.Height}",
                    ConstructionArea.SelectionCommand(region, $"铺满 {typed}"), true);
            case "query_chest" or "take_chest" or "put_chest":
                if (ChestAt(Number("chest")) is not { } box || !CurrentChest(box))
                { failure = IntentQuestion("chest", intent); return null; }
                string action = skill == "query_chest" ? "view" : skill == "take_chest" ? "take" : "put";
                string summary = action == "view" ? $"查看 {Label(box)} {name}" :
                    $"{(action == "take" ? "取出" : "存入")} {name} ×{quantity}，目标 {Label(box)}";
                return new(summary, () => CurrentChest(box)
                    ? Accepted(StartChestOrder(goal.text, actor, box, action, type, quantity)) : RejectChanged());
            case "query_magic_storage" or "take_magic_storage" or "put_magic_storage":
                if (!MagicNetwork.Select(actor, Main.player[sender], null, false, out var network, out failure) ||
                    network == null) return null;
                string operation = skill == "query_magic_storage" ? "查询" : skill == "take_magic_storage" ? "取出" : "存入";
                return new($"在魔法存储核心 ({network.Core.X}, {network.Core.Y}) {operation} {name}" +
                    (quantity > 0 ? $" ×{quantity}" : ""), () => !network.IsNearby ? RejectChanged() : network.Invalid() is string reason
                        ? (false, $"[TPA] {reason}。") : Accepted(StartMagicOrder(goal.text, actor, network, operation, type, quantity)));
        }

        failure = IntentQuestion("selection", intent);
        return null;
    }
}
