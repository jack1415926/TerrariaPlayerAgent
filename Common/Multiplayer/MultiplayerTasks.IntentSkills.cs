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
        new("explore", "Observe visible nearby terrain and return to start. purpose: area, cave, water or ore. ore requires item. No harvesting, opening or teleport.",
            [new("purpose", TextLimit: 5), new("radius", 8, 40), new("seconds", 15, 120), IntentItem with { Optional = true }]),
        new("prepare_supplies", "Reach stock targets, skipping existing products. Optional second item needs second_quantity. source_chest=0 means backpack only. wood_budget covers nearby pickup and chopping. destination: keep, equip (single target only), give. No purchases.",
            [IntentItem, IntentCraftCount, new("second_item", Optional: true, TextLimit: 80),
                new("second_quantity", 1, CraftingRequest.MaxQuantity, Optional: true), new("source_chest", 0, 17),
                new("wood_budget", 0, WoodCollectionPolicy.MaxQuantity), new("destination", TextLimit: 5)]),
        new("autocraft", "Prepare materials and craft with the usual autonomous executor and existing grants. equip=1 equips one result.", [IntentItem, IntentCraftCount, new("equip", 0, 1)]),
        new("craft_armor_set", "Craft a named three-piece armor family such as 木. source_chest is required if the player asks for warehouse materials. 0 means AI backpack only.", [new("family", TextLimit: 40), new("source_chest", 0, 17)]),
        new("fill_selection", "Fill the player's current wand selection with one named building material, using AI stock.", [IntentItem]),
        new("place_at_mark", "Place one named building item at the player's wand mark.", [IntentItem]),
        new("query_magic_storage", "Read a named item's count from the unique usable nearby Magic Storage network.", [IntentItem]),
        new("take_magic_storage", "Withdraw the exact item and quantity from the unique usable nearby Magic Storage network.", [IntentItem, IntentCount]),
        new("put_magic_storage", "Deposit the exact item and quantity into the unique usable nearby Magic Storage network.", [IntentItem, IntentCount]),
        new("query_npc_shop", "Talk to one observed friendly NPC (mode='talk') or browse their active shop stock (mode='browse').", [new("npc", 1, 12), new("mode", TextLimit: 8), IntentItem with { Optional = true }]),
        new("buy_from_npc", "Buy an exact quantity of a named item from one observed shop NPC using AI coins.", [new("npc", 1, 12), IntentItem, IntentCount]),
        new("sell_to_npc", "Sell an exact quantity of a named unfavorited item from AI backpack to one observed shop NPC.", [new("npc", 1, 12), IntentItem, IntentCount]),
        new("open_container", "Open an exact quantity of a standard right-click container item (Boss Bag, crate, present, etc.) in AI backpack.", [IntentItem, new("quantity", 1, NativeContainer.MaxOpenQuantity)]),
        new("teleport", "Use a native teleport item held in AI backpack (Magic/Ice Mirror, Recall/Teleportation/Wormhole Potion, Magic/Demon Conch, Shellphone). Optional mode for Shellphone: home|spawn|ocean|hell. Optional target_player for Wormhole Potion.", [IntentItem, new("mode", Optional: true, TextLimit: 12), new("target_player", Optional: true, TextLimit: 40)]),
        new("fish", "Start a native fishing task using AI's real fishing rod and bait. mode is fish|any|item|continuous; quantity is 1-200 when mode != continuous; item is required only when mode='item'; location is nearby|here; chest is optional nearby chest name to deposit catches; return_when_full=1 stops when backpack full and returns.", [new("mode", TextLimit: 12), new("quantity", 0, FishingRequest.MaxTargetCount, Optional: true), IntentItem with { Optional = true }, new("location", Optional: true, TextLimit: 12), new("chest", Optional: true, TextLimit: 40), new("return_when_full", 0, 1, Optional: true)]),
        new("summon_boss_or_event", "Use a verified Boss summon or Event trigger item currently in AI backpack through native item execution. wait is none|night|day|ready.", [IntentItem, new("wait", Optional: true, TextLimit: 12)]),
        new("wire_operation", "Execute native wiring, actuator, or mechanism interaction using the player's wand selection. action is place|remove|connect|actuator|remove_actuator|toggle_actuator|trigger|connect_device|connect_door; color is red|blue|green|yellow|any; allow_test=1 tests after wiring; allow_hazard=1 requires explicit player authorization for side effects.", [new("action", TextLimit: 20), new("color", Optional: true, TextLimit: 10), new("device", Optional: true, TextLimit: 20), new("allow_test", 0, 1, Optional: true), new("allow_hazard", 0, 1, Optional: true)]),
        new("liquid_operation", "Execute native bucket/sponge/pump liquid operation using real containers in AI inventory. action is scoop|pour|fill|drain|transfer|pump|basin|pond; liquid is water|lava|honey|shimmer|any; allow_risk=1 requires explicit player authorization for lava/overflow risk.", [new("action", TextLimit: 16), new("liquid", Optional: true, TextLimit: 12), new("allow_risk", 0, 1, Optional: true)]),
        new("engineering_build", "Execute segmented engineering construction using real tools and wand marks/selection. kind is tunnel|passage|shaft|hellevator|track|cleanup; direction is left|right|auto; length/width/height/depth are optional tile dimensions.", [new("kind", TextLimit: 16), new("direction", Optional: true, TextLimit: 8), new("length", 0, 2000, Optional: true), new("width", 0, 5, Optional: true), new("height", 0, 6, Optional: true), new("depth", 0, 2000, Optional: true), new("allow_temp", 0, 1, Optional: true), new("cleanup_temp", 0, 1, Optional: true)])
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
        bool CurrentChest(WorldChest box)
        {
            int index = Array.IndexOf(intent.Chests, box);
            return index >= 0 && index < intent.ChestNames.Length &&
                !ChangedChest(actor, box, intent.ChestNames[index]);
        }
        WorldChest? ChestAt(int index) => index >= 1 && index <= intent.Chests.Length ? intent.Chests[index - 1] : null;
        bool ceaseFire = MultiplayerLocalGoals.HasCeaseFireClause(MultiplayerLocalGoals.Normalize(goal.text));
        IntentOffer Local(string description, string command, bool selection = false, CombatTarget? target = null, bool isCombat = false) =>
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
            }, selection, isCombat);

        failure = "请明确要操作的对象。";
        if (ceaseFire && skill is not ("collect" or "follow" or "return" or "wait" or "hold_fire" or "fish"))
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
            case "explore":
            {
                string mode = IntentText(args, "purpose");
                var ore = mode == "ore" ? NamedOre(ItemText(), actor) : null;
                if (mode is not ("area" or "cave" or "water" or "ore") || (mode == "ore") != (ore != null) ||
                    mode != "ore" && ItemText().Length != 0) return null;
                string purpose = mode switch { "area" => "探索", "cave" => "洞穴", "water" => "水域", _ => "寻找" + ItemText() };
                var survey = new ExplorationRequest(purpose, Number("radius"), Number("seconds"), ore);
                return new($"{purpose}，起点横纵各 {survey.Radius} 格，限 {survey.Seconds} 秒，只观察并返回起点",
                    () => Accepted(StartExploration(goal.text, actor, survey)));
            }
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
                if (!Demo.Role.AllowCombat)
                {
                    failure = "当前角色定位为「后勤助手」，不允许主动攻击或接受战斗任务，也不会自动切换模式。";
                    return null;
                }
                int enemyIndex = Number("enemy") - 1;
                if (enemyIndex >= intent.Enemies.Length) return null;
                CombatTarget enemy = intent.Enemies[enemyIndex];
                int hits = Number("hits");
                return Local($"限 {hits} 次命中，攻击 {enemy.Npc.FullName}（候选 {enemyIndex + 1}）",
                    $"攻击{(enemy.Type == NPCID.TargetDummy ? "傀儡" : "敌怪")} {hits} 次", target: enemy, isCombat: true);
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
                    bool dropped = MultiplayerInventory.TryDrop(actor, Main.player[sender], [slot], 1, StopKeepingFollow, Demo, out string reply);
                    return (dropped, reply);
                });
            case "query_npc_shop":
            {
                int npcIndex = Number("npc") - 1;
                if (npcIndex < 0 || npcIndex >= intent.Npcs.Length) { failure = IntentQuestion("npc", intent); return null; }
                WorldNpcShop.ObservedNpc npc = intent.Npcs[npcIndex];
                if (!npc.IsCurrent()) { failure = "目标 NPC 已离开或不可交互。"; return null; }
                string mode = IntentText(args, "mode");
                if (mode is not ("talk" or "browse")) { failure = "请说明是要对话还是查看商店。"; return null; }
                string shopName = "";
                if (mode == "browse")
                {
                    shopName = WorldNpcShop.SelectShopName(npc, null, out string? shopErr);
                    if (shopErr != null) { failure = shopErr; return null; }
                }
                int filterType = 0;
                if (ItemText().Length > 0 && CraftingRequest.ResolveItem(ItemText()) is [int resolvedFilter])
                    filterType = resolvedFilter;
                string desc = mode == "talk" ? $"与 {npc.DisplayName} 对话" : $"查看 {npc.DisplayName} 的商店";
                return new(desc, () =>
                {
                    if (!npc.IsCurrent()) return RejectChanged();
                    if (WorldNpcShop.InReach(actor, npc.Instance) && actor.itemAnimation == 0 && actor.itemTime == 0)
                        return Accepted("[TPA] " + (mode == "talk"
                            ? WorldNpcShop.ReadChat(actor, npc)
                            : WorldNpcShop.BrowseShop(actor, npc, shopName, filterType)));
                    if (InspectionWouldInterrupt) return (false, InspectionBusy);
                    return Accepted(StartNpcShopOrder(goal.text, actor, npc, mode, shopName, filterType, 0));
                });
            }
            case "buy_from_npc" or "sell_to_npc":
            {
                int npcIndex = Number("npc") - 1;
                if (npcIndex < 0 || npcIndex >= intent.Npcs.Length) { failure = IntentQuestion("npc", intent); return null; }
                WorldNpcShop.ObservedNpc npc = intent.Npcs[npcIndex];
                if (!npc.IsCurrent()) { failure = "目标 NPC 已离开或不可交互。"; return null; }
                string shopName = WorldNpcShop.SelectShopName(npc, null, out string? shopErr);
                if (shopErr != null) { failure = shopErr; return null; }
                if (CraftingRequest.ResolveItem(ItemText()) is not [int tradeType])
                { failure = "请指定可唯一识别的完整物品名。"; return null; }
                int tradeCount = Number("quantity");
                bool buying = skill == "buy_from_npc";
                string desc = buying
                    ? $"从 {npc.DisplayName} 购买 {WeaponName(tradeType)} ×{tradeCount}（使用 AI 货币）"
                    : $"将 AI 背包中未收藏的 {WeaponName(tradeType)} ×{tradeCount} 卖给 {npc.DisplayName}";
                return new(desc, () => npc.IsCurrent()
                    ? Accepted(StartNpcShopOrder(goal.text, actor, npc, buying ? "buy" : "sell", shopName, tradeType, tradeCount))
                    : RejectChanged());
            }
            case "open_container":
            {
                int containerType = ResolveContainerItemType(actor, ItemText(), out string? containerErr, out _);
                if (containerType <= ItemID.None) { failure = containerErr ?? "请指定可开启的容器物品名称。"; return null; }
                int openQty = Number("quantity");
                int slot = NativeContainer.FindSlot(actor, containerType);
                if (slot < 0) { failure = $"AI 普通背包里没有未收藏的 {WeaponName(containerType)}。"; return null; }
                if (NativeContainer.CannotOpen(actor, actor.inventory[slot]) is { } blockReason)
                { failure = blockReason; return null; }
                Item bound = actor.inventory[slot];
                return new($"按原生机制开启背包中的 {WeaponName(containerType)} ×{openQty}", () =>
                {
                    int currentSlot = NativeContainer.FindSlot(actor, containerType, bound);
                    return currentSlot >= 0 && NativeContainer.CannotOpen(actor, actor.inventory[currentSlot]) == null
                        ? Accepted(StartContainerOrder(goal.text, actor, containerType, openQty, actor.inventory[currentSlot]))
                        : RejectChanged();
                });
            }
            case "teleport":
            {
                string rawTeleport = ItemText();
                string mode = IntentText(args, "mode");
                string targetPlayer = IntentText(args, "target_player");
                if (rawTeleport.Contains("虫洞") || CraftingRequest.ResolveItem(rawTeleport) is [ItemID.WormholePotion])
                {
                    string targetLabel = targetPlayer.Length == 0 ? "你" : targetPlayer;
                    return new($"消耗一瓶虫洞药水传送到同队玩家 {targetLabel} 身边", () =>
                    {
                        bool ok = TryWormholeTeleport(sender, actor, targetPlayer.Length == 0 ? null : targetPlayer, out string reply);
                        return (ok, reply);
                    });
                }
                if (rawTeleport.Contains("贝壳电话") || CraftingRequest.ResolveItem(rawTeleport) is [int sp] && NativeSurvival.IsShellphone(sp))
                {
                    int desiredMode = mode switch
                    {
                        "ocean" => ItemID.ShellphoneOcean,
                        "hell" => ItemID.ShellphoneHell,
                        "spawn" => ItemID.ShellphoneSpawn,
                        "home" => ItemID.Shellphone,
                        _ => ParseShellphoneMode(rawTeleport) ?? (CraftingRequest.ResolveItem(rawTeleport) is [int resolvedSp] &&
                            NativeSurvival.IsShellphone(resolvedSp) && resolvedSp != ItemID.ShellphoneDummy ? resolvedSp : ItemID.Shellphone)
                    };
                    string modeText = desiredMode switch
                    {
                        ItemID.ShellphoneOcean => "海洋",
                        ItemID.ShellphoneHell => "地狱",
                        ItemID.ShellphoneSpawn => "世界出生点",
                        _ => "回家"
                    };
                    return Local($"使用贝壳电话（{modeText}模式）进行原生传送", $"使用贝壳电话去{modeText}");
                }
                if (CraftingRequest.ResolveItem(rawTeleport) is [int tpType] && NativeSurvival.IsTeleportItem(tpType))
                    return Local($"使用 {WeaponName(tpType)}（{NativeSurvival.DescribeTeleportKind(tpType)}）", $"use {tpType}");
                failure = "请指定 AI 背包中受支持的传送物品（如魔镜、魔法海螺、恶魔海螺、贝壳电话、传送药水或虫洞药水）。";
                return null;
            }
            case "fish":
            {
                string fishMode = IntentText(args, "mode").ToLowerInvariant();
                FishingGoalMode parsedMode = fishMode switch
                {
                    "fish" => FishingGoalMode.FishCount,
                    "any" => FishingGoalMode.AnyCatch,
                    "item" => FishingGoalMode.SpecificItem,
                    "continuous" => FishingGoalMode.Continuous,
                    _ => FishingGoalMode.Continuous
                };
                int fishQty = Number("quantity");
                if (parsedMode != FishingGoalMode.Continuous && fishQty <= 0) fishQty = 1;
                string fishItem = ItemText();
                if (parsedMode == FishingGoalMode.SpecificItem && fishItem.Length == 0)
                {
                    failure = "请指定要钓取的鱼类或物品名称。";
                    return null;
                }
                string loc = IntentText(args, "location").ToLowerInvariant();
                FishingAreaAnchor anchor = loc == "here" ? FishingAreaAnchor.NearController : FishingAreaAnchor.NearbyActor;
                string chestName = IntentText(args, "chest");
                bool returnWhenFull = Number("return_when_full") == 1;
                FishingPostAction post = chestName.Length > 0 ? FishingPostAction.DepositToChest :
                    returnWhenFull ? FishingPostAction.ReturnToController : FishingPostAction.None;
                var req = new FishingRequest(parsedMode, parsedMode == FishingGoalMode.Continuous ? 0 : fishQty,
                    fishItem.Length > 0 ? fishItem : null, anchor, null, returnWhenFull, post,
                    chestName.Length > 0 ? chestName : null, null);
                var profile = FishingInspector.Inspect(actor);
                if (profile.BlockingReason != null)
                {
                    failure = profile.BlockingReason;
                    return null;
                }
                string summary = FishingPolicy.DescribeGoal(req) + $"（{profile.BestRod!.Name} + {profile.ActiveBait!.Name}）";
                return new(summary, () =>
                {
                    bool ok = StartValidatedFishingOrder(goal.text, sender, actor, req, intent.Selection, out string reply, out _);
                    return (ok, reply);
                });
            }
            case "summon_boss_or_event":
            {
                if (!Demo.Role.AllowCombat)
                {
                    failure = "当前角色定位为「后勤助手」，不允许触发 Boss 或战斗事件，也不会自动切换模式。";
                    return null;
                }
                if (HoldFire)
                {
                    failure = $"当前处于{FireRestriction}状态，不允许触发 Boss 或战斗事件。";
                    return null;
                }
                string rawTarget = ItemText();
                NativeSummon.InventorySummon[] matches = NativeSummon.MatchTarget(actor, rawTarget);
                var distinct = matches.GroupBy(m => m.Item.type).Select(g => g.First()).ToArray();
                if (distinct.Length == 0)
                {
                    failure = $"AI 普通背包里没有匹配「{rawTarget}」的未收藏 Boss 或事件召唤物。";
                    return null;
                }
                if (distinct.Length > 1)
                {
                    failure = $"背包里有多个匹配的召唤物：{string.Join("、", distinct.Take(6).Select(m => m.Descriptor.DisplayName))}，请明确指明哪一个。";
                    return null;
                }
                string waitRaw = IntentText(args, "wait").ToLowerInvariant();
                SummonWaitTarget wt = waitRaw switch
                {
                    "night" => SummonWaitTarget.Night,
                    "day" => SummonWaitTarget.Day,
                    "ready" => SummonWaitTarget.Ready,
                    _ => SummonWaitTarget.None
                };
                bool wait = wt != SummonWaitTarget.None;
                var chosen = distinct[0];
                var req = new SummonRequest(false, wait, wt, $"#{chosen.Item.type}", true);
                string desc = wait
                    ? $"等待{SummonPolicy.DescribeWaitTarget(wt)}后使用 {chosen.Descriptor.DisplayName} 触发 {chosen.Descriptor.TargetName}"
                    : $"使用背包中的 {chosen.Descriptor.DisplayName} 触发 {chosen.Descriptor.TargetName}";
                return new(desc, () =>
                {
                    bool ok = StartValidatedSummonOrder(goal.text, sender, actor, req, out string reply, out _);
                    return (ok, reply);
                }, IsCombat: true);
            }
            case "wire_operation":
            {
                string act = IntentText(args, "action").ToLowerInvariant();
                WiringAction? wAct = act switch
                {
                    "place" => WiringAction.PlaceWire,
                    "remove" => WiringAction.RemoveWire,
                    "connect" => WiringAction.ConnectPoints,
                    "actuator" => WiringAction.PlaceActuator,
                    "remove_actuator" => WiringAction.RemoveActuator,
                    "toggle_actuator" => WiringAction.ToggleActuator,
                    "trigger" => WiringAction.TriggerMechanism,
                    "connect_device" => WiringAction.ConnectDeviceToSwitch,
                    "connect_door" => WiringAction.ConnectDoorWithSwitch,
                    _ => null
                };
                if (wAct == null) { failure = "请明确电路操作类型。"; return null; }
                string colRaw = IntentText(args, "color");
                WireColor wc = colRaw.Length > 0 ? WiringPolicy.ParseColor(colRaw, out _) : WireColor.Red;
                if (colRaw.Equals("any", StringComparison.OrdinalIgnoreCase)) wc = WireColor.Any;
                bool allowTest = Number("allow_test") == 1 && WiringPolicy.AllowsTest(goal.text);
                bool allowHazard = Number("allow_hazard") == 1 && WiringPolicy.AllowsHazard(goal.text);
                string dev = IntentText(args, "device");
                var req = new WiringRequest(wAct.Value, wc, DeviceHint: dev, AllowTest: allowTest,
                    AllowHazardous: allowHazard, PlaceSwitch: wAct == WiringAction.ConnectDoorWithSwitch,
                    ExplicitColor: colRaw.Length > 0);
                bool needsSel = intent.Selection.Mark.HasValue || intent.Selection.Area.HasValue || intent.Selection.Points.Length > 0;
                string wActLabel = wAct.Value switch
                {
                    WiringAction.PlaceWire => "铺设电线",
                    WiringAction.RemoveWire => "拆除电线",
                    WiringAction.ConnectPoints => "连接电线",
                    WiringAction.PlaceActuator => "放置致动器",
                    WiringAction.RemoveActuator => "拆除致动器",
                    WiringAction.TriggerMechanism => "触发机关",
                    WiringAction.ConnectDoorWithSwitch => "连接门与开关",
                    _ => "电路作业"
                };
                string effects = (allowTest ? "，接线后通电测试" : "") + (allowHazard ? "，允许触发危险装置" : "");
                return new($"执行原生电路操作：{wActLabel}（{WiringPolicy.ColorName(wc)}）{effects}", () =>
                {
                    Goal g = CreateGoal(goal.text, "");
                    var order = WiringAndLiquidOrder.PrepareWiring(g.id, actor, req, intent.Selection,
                        Demo.Role.AllowCombat && !HoldFire, out string err);
                    if (order == null) return (false, "[TPA] " + err);
                    StartWorldWork(g, order, (fin, res, ev) =>
                    {
                        lastConstruction = ev;
                        if (!Probe.ControllerValid || fin.controllerToken != Probe.ControllerToken) return;
                        Remember(res.Description);
                        Probe.NotifyController($"[TPA] {res.Description}");
                    });
                    return (true, $"[TPA] 已接电路/机关任务：{order.Activity}。");
                }, NeedsSelection: needsSel);
            }
            case "liquid_operation":
            {
                string act = IntentText(args, "action").ToLowerInvariant();
                LiquidAction? lAct = act switch
                {
                    "scoop" => LiquidAction.Scoop,
                    "pour" => LiquidAction.Pour,
                    "fill" => LiquidAction.FillArea,
                    "drain" => LiquidAction.DrainArea,
                    "transfer" => LiquidAction.Transfer,
                    "pump" => LiquidAction.OperatePump,
                    "basin" => LiquidAction.BuildBasinAndFill,
                    "pond" => LiquidAction.TopUpFishingPond,
                    _ => null
                };
                if (lAct == null) { failure = "请明确液体操作类型。"; return null; }
                string liqRaw = IntentText(args, "liquid");
                LiquidKind lk = liqRaw.Length > 0 ? WiringPolicy.ParseLiquidKind(liqRaw) : LiquidKind.Any;
                bool allowRisk = Number("allow_risk") == 1 && WiringPolicy.AllowsLiquidRisk(goal.text);
                var req = new LiquidRequest(lAct.Value, lk, AllowRisk: allowRisk);
                bool needsSel = intent.Selection.Mark.HasValue || intent.Selection.Area.HasValue || intent.Selection.Points.Length > 0;
                string lActLabel = lAct.Value switch
                {
                    LiquidAction.Scoop => "舀取液体",
                    LiquidAction.Pour => "倾倒液体",
                    LiquidAction.FillArea => "填充区域液体",
                    LiquidAction.DrainArea => "排干区域液体",
                    LiquidAction.Transfer => "转移液体",
                    LiquidAction.OperatePump => "操作泵抽液",
                    LiquidAction.BuildBasinAndFill => "筑池注液",
                    LiquidAction.TopUpFishingPond => "补水扩池",
                    _ => "液体作业"
                };
                return new($"执行原生液体操作：{lActLabel}（{WiringPolicy.LiquidName(lk)}）{(allowRisk ? "，允许岩浆、外溢及设施风险" : "")}", () =>
                {
                    Goal g = CreateGoal(goal.text, "");
                    var order = WiringAndLiquidOrder.PrepareLiquid(g.id, actor, req, intent.Selection,
                        Demo.Role.AllowCombat && !HoldFire, out string err);
                    if (order == null) return (false, "[TPA] " + err);
                    StartWorldWork(g, order, (fin, res, ev) =>
                    {
                        lastConstruction = ev;
                        if (!Probe.ControllerValid || fin.controllerToken != Probe.ControllerToken) return;
                        Remember(res.Description);
                        Probe.NotifyController($"[TPA] {res.Description}");
                    });
                    return (true, $"[TPA] 已接液体作业：{order.Activity}。");
                }, NeedsSelection: needsSel);
            }
            case "engineering_build":
            {
                string kindRaw = IntentText(args, "kind").ToLowerInvariant();
                EngineeringKind? ek = kindRaw switch
                {
                    "tunnel" => EngineeringKind.HorizontalTunnel,
                    "passage" => EngineeringKind.FlatPassage,
                    "shaft" => EngineeringKind.VerticalShaft,
                    "hellevator" => EngineeringKind.Hellevator,
                    "track" => EngineeringKind.MinecartTrack,
                    "cleanup" => EngineeringKind.CleanupTempFacilities,
                    _ => null
                };
                if (ek == null) { failure = "请明确工程类型（水平隧道/平整通道/竖井/地狱直通车/矿车轨道/清理临时设施）。"; return null; }
                string dirRaw = IntentText(args, "direction").ToLowerInvariant();
                int dir = dirRaw == "left" ? -1 : dirRaw == "right" ? 1 : 0;
                int len = Number("length");
                int w = Number("width");
                int h = Number("height");
                int d = Number("depth");
                bool allowTemp = !args.TryGetProperty("allow_temp", out _) || Number("allow_temp") == 1;
                bool cleanupTemp = Number("cleanup_temp") == 1;
                var spec = new EngineeringSpec(ek.Value, Direction: dir, Length: len, Width: w > 0 ? w : 3,
                    Height: h > 0 ? h : 3, Depth: d, AllowTempFacilities: allowTemp, CleanupTempAfter: cleanupTemp);
                bool needsSel = intent.Selection.Mark.HasValue || intent.Selection.Area.HasValue || intent.Selection.Points.Length > 0;
                string engLabel = ek.Value switch
                {
                    EngineeringKind.HorizontalTunnel => "水平隧道",
                    EngineeringKind.FlatPassage => "平整通道",
                    EngineeringKind.VerticalShaft => "竖井",
                    EngineeringKind.Hellevator => "地狱直通车",
                    EngineeringKind.MinecartTrack => "矿车轨道",
                    EngineeringKind.CleanupTempFacilities => "清理临时设施",
                    _ => "工程施工"
                };
                return new($"执行工程施工：{engLabel}", () =>
                {
                    Goal g = CreateGoal(goal.text, "");
                    var order = EngineeringOrder.Prepare(g.id, Probe.ControllerToken ?? "", actor, spec,
                        intent.Selection, [], null, out string err);
                    if (order == null) return (false, "[TPA] " + err);
                    StartWorldWork(g, order, (fin, res, ev) =>
                    {
                        lastConstruction = ev;
                        if (!Probe.ControllerValid || fin.controllerToken != Probe.ControllerToken) return;
                        Remember(res.Description);
                        Probe.NotifyController($"[TPA] {res.Description}");
                    });
                    return (true, $"[TPA] 已接工程施工任务：{order.Activity}。");
                }, NeedsSelection: needsSel);
            }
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
            case "prepare_supplies":
            {
                string mode = IntentText(args, "destination");
                int sourceIndex = Number("source_chest"), budget = Number("wood_budget");
                WorldChest? materialBox = ChestAt(sourceIndex);
                if (sourceIndex > 0 && (materialBox == null || !CurrentChest(materialBox)) ||
                    sourceIndex == 0 && (goal.text.Contains("仓库") || goal.text.Contains("材料箱")))
                { failure = IntentQuestion("chest", intent); return null; }
                if (mode is not ("keep" or "equip" or "give") || mode == "equip" &&
                    (quantity != 1 || !ContentSamples.ItemsByType.TryGetValue(type, out var gear) || !SurvivalEquipment.Equippable(gear)))
                { failure = "请明确保留、交给你或装备一件可用装备。"; return null; }
                CraftPlan.Target[] list = [new(type, quantity)];
                if (args.TryGetProperty("second_item", out _) || args.TryGetProperty("second_quantity", out _))
                {
                    if (Number("second_quantity") == 0 || CraftingRequest.ResolveItem(IntentText(args, "second_item")) is not [int second] ||
                        second == type || mode == "equip")
                    { failure = "请指定不同的第二件物资及数量，或仅指定一件待装备物品。"; return null; }
                    list = [.. list, new(second, Number("second_quantity"))];
                }
                string items = string.Join("、", list.Select(t => $"{WeaponName(t.Type)}×{t.Count}"));
                string from = materialBox == null ? "" : $"及{Label(materialBox)}";
                string to = mode == "give" ? "交给你" : mode == "equip" ? "装备" : "留在背包";
                return new($"按缺口准备{items}并{to}，使用 AI 背包{from}的成品和普通材料，拾取和补采共限 {budget} 木材",
                    () => materialBox != null && !CurrentChest(materialBox) ? RejectChanged() :
                        Accepted(StartPreparation(goal.text, actor, list, materialBox == null ? [] : [materialBox], null,
                            mode == "give" ? Main.player[sender] : null, mode == "equip", false, false, budget, null)));
            }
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
                    ? action == "view" && InspectionWouldInterrupt
                        ? (TryInspectChest(actor, box, type, out string view), view)
                        : Accepted(StartChestOrder(goal.text, actor, box, action, type, quantity))
                    : RejectChanged());
            case "query_magic_storage" or "take_magic_storage" or "put_magic_storage":
                if (!MagicNetwork.Select(actor, Main.player[sender], null, false, out var network, out failure) ||
                    network == null) return null;
                string operation = skill == "query_magic_storage" ? "查询" : skill == "take_magic_storage" ? "取出" : "存入";
                return new($"在魔法存储核心 ({network.Core.X}, {network.Core.Y}) {operation} {name}" +
                    (quantity > 0 ? $" ×{quantity}" : ""), () => !network.IsNearby ? RejectChanged() : network.Invalid() is string reason
                        ? (false, $"[TPA] {reason}。") : operation == "查询" && InspectionWouldInterrupt
                            ? (false, InspectionBusy) : Accepted(StartMagicOrder(goal.text, actor, network, operation, type, quantity)));
        }

        failure = IntentQuestion("selection", intent);
        return null;
    }
}
