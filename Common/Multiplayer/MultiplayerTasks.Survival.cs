using System;
using System.Linq;
using Terraria;
using Terraria.ID;

namespace TerrariaPlayerAgent.Common;

public sealed partial class MultiplayerTasks
{
    private SurvivalUse? survivalUse;
    private object? lastSurvivalUse;
    private EquipmentCheck? equipmentCheck;
    private ulong nextSurvivalCheck;

    internal bool UsingSurvivalItem(Player player) => survivalUse?.Active(player) == true;
    internal bool SurvivalPressPending(Player player) => survivalUse?.Pending(player) == true;
    internal bool ShouldTriggerServerTeleport(Player player, int heldType, int heldUseTime, int itemTimeBefore) =>
        survivalUse?.TryClaimServerTeleport(player, heldType, heldUseTime, itemTimeBefore) == true;
    internal void ObserveReturn(Player player, bool moved)
    {
        if (survivalUse is { } use && use.Pending(player))
        {
            use.Returned = moved;
            Demo.StopMovement();
            companion.ClearDefense();
            if (moved) RefreshAfterTeleport(player);
        }
    }

    private void RefreshAfterTeleport(Player actor)
    {
        actor.velocity = Microsoft.Xna.Framework.Vector2.Zero;
        actor.fallStart = (int)(actor.position.Y / 16f);
        NativeFishing.RefreshServerBiomes(actor);
        ObserveLocalRisk();
    }
    internal void ObserveSurvivalUse(Player player)
    {
        if (survivalUse is { } use && use.Pending(player)) use.Observe();
    }
    internal bool PrepareSurvivalInput(Player player) => survivalUse?.Prepare(player) == true;

    internal void ObserveEquipmentUpdate(Player actor)
    {
        if (equipmentCheck is { } check && ReferenceEquals(check.Actor, actor) && check.Reply == null)
            check.Observe();
        autonomous?.ObserveEquipment(actor);
        craftBatch?.ObserveEquipment(actor);
    }

    private bool? QueueSurvival(string original, string text, int sender, Player actor, out string message,
        bool companionMessage = false)
    {
        if (text.StartsWith("panel item ", StringComparison.Ordinal))
            return QueuePanelItem(text, sender, actor, out message);
        message = "[TPA] 可说「使用弱效治疗药水」「穿戴木胸甲」「卸下装备槽 1」或「查看整备」。";
        if (IsGearQuery(text))
        {
            message = DescribeSurvival(actor);
            return true;
        }
        if (text is "使用魔镜回家" or "使用魔镜") text = $"use {ItemID.MagicMirror}";
        if (text is "喝一瓶回忆药水" or "使用回忆药水") text = $"use {ItemID.RecallPotion}";
        if (text == "使用冰镜") text = $"use {ItemID.IceMirror}";
        if (text == "使用手机") text = $"use {ItemID.CellPhone}";
        if (text is "使用魔法海螺" or "用魔法海螺" or "使用魔法海螺去海边" or "用魔法海螺去海洋") text = $"use {ItemID.MagicConch}";
        if (text is "使用恶魔海螺" or "用恶魔海螺" or "使用恶魔海螺去地狱" or "用恶魔海螺去地狱") text = $"use {ItemID.DemonConch}";
        if (text is "喝一瓶传送药水" or "使用传送药水" or "用传送药水" or "随机传送") text = $"use {ItemID.TeleportationPotion}";
        if (TryHandleTeleportCommands(original, text, sender, actor, companionMessage, out string teleportReply) is bool teleportHandled)
        {
            message = teleportReply;
            return teleportHandled;
        }
        if (text.StartsWith("装备", StringComparison.Ordinal) && text.Length > 2)
            text = "穿戴" + text[2..];
        if (text is "下矿车" or "解除矿车")
        {
            if (!CanOrderChest(sender, actor) || original.Contains('?') || original.Contains('？')) return false;
            if (!NativeMinecart.IsRidingCart(actor))
            {
                message = "[TPA] 当前未乘坐矿车。";
                return false;
            }
            StopGoal();
            NativeMinecart.DismountCleanly(actor);
            message = !actor.mount.Active ? "[TPA] 已下矿车。" : "[TPA] 未能解除矿车状态。";
            return !actor.mount.Active;
        }
        if (text is "使用坐骑" or "召唤坐骑" or "解除坐骑" or "召唤宠物" or "召唤照明宠物" or
            "解除宠物" or "解除照明宠物" || text.StartsWith("卸下") && Array.IndexOf(SurvivalEquipment.MiscNames, text[2..]) >= 0)
        {
            if (!CanOrderChest(sender, actor) || original.Contains('?') || original.Contains('？') ||
                actor.itemTime > 0 || actor.itemAnimation > 0 || Demo.AttackInputActive) return false;
            int slot = Array.IndexOf(SurvivalEquipment.MiscNames, text[2..]);
            if (text.StartsWith("卸下")) return ChangeMisc(actor, slot, -1, out message);
            bool dismiss = text.StartsWith("解除");
            Item equipped = actor.miscEquips[slot];
            if (slot == 3)
            {
                message = "[TPA] 请先装备受支持的坐骑，并检查当前骑乘状态。";
                if (actor.mount.Active != dismiss) return false;
                if (!dismiss && equipped.IsAir)
                {
                    int sourceSlot = UniqueMisc(actor, slot);
                    if (sourceSlot < 0 || !SurvivalEquipment.Rideable(actor.inventory[sourceSlot])) return false;
                    return QueueSurvival(original, $"use {actor.inventory[sourceSlot].type}", sender, actor, out message);
                }
                if (!dismiss && (!WorldChest.Available(equipped) || !SurvivalEquipment.Rideable(equipped))) return false;
                StopGoal();
                actor.QuickMount();
                bool ok = dismiss ? !actor.mount.Active : actor.mount.Active && actor.mount.Type == equipped.mountType;
                message = ok ? $"[TPA] 已确认{text}。" : "[TPA] 原生快捷坐骑操作未达到目标状态。";
                return ok;
            }
            message = "[TPA] 请先装备狗哨、暗影珠、瓶中精灵或仙灵铃铛，检查增益免疫。";
            if (equipped.ModItem != null || SurvivalEquipment.MiscSlot(equipped) != slot ||
                SurvivalEquipment.PetProjectile(equipped.buffType) == 0 ||
                !dismiss && (SurvivalEquipment.PetBuffImmune(actor, equipped.buffType) || !WorldChest.Available(equipped))) return false;
            StopKeepingFollow();
            actor.hideMisc[slot] = dismiss;
            if (dismiss) SurvivalEquipment.ClearPetBuff(actor, equipped.buffType);
            equipmentCheck = new(actor, slot, equipped, dismiss);
            message = "[TPA] 等待原生宠物状态更新。";
            return true;
        }
        bool use = text.StartsWith("使用", StringComparison.Ordinal) || text.StartsWith("use ", StringComparison.Ordinal);
        if (use && text.StartsWith("使用", StringComparison.Ordinal) && text.Contains("攻击")) return null;
        bool wear = text.StartsWith("穿戴", StringComparison.Ordinal) || text.StartsWith("gear equip ", StringComparison.Ordinal);
        bool remove = text.StartsWith("卸下装备槽", StringComparison.Ordinal) || text.StartsWith("gear remove ", StringComparison.Ordinal);
        bool travel = text is "整理探索装备" or "gear prepare travel";
        bool prepare = travel || text is "整理装备" or "整理战斗装备" or "gear prepare" or "gear prepare combat";
        bool hand = text.StartsWith("gear hand ", StringComparison.Ordinal);
        bool ammo = text.StartsWith("gear ammo ", StringComparison.Ordinal);
        bool unammo = text.StartsWith("gear unammo ", StringComparison.Ordinal);
        if (!use && !wear && !remove && !prepare && !hand && !ammo && !unammo) return null;
        if (!CanOrderChest(sender, actor) || original.Contains('?') || original.Contains('？')) return false;
        if (actor.itemTime > 0 || actor.itemAnimation > 0 || Demo.AttackInputActive)
        {
            message = "[TPA] 请在当前物品动作结束后再下令。";
            return false;
        }
        if (hand || ammo)
        {
            string[] args = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (args.Length != (hand ? 3 : 4) || !int.TryParse(args[2], out int index) ||
                index is < 0 or >= 50 || actor.inventory[index].IsAir) return false;
            Item item = actor.inventory[index];
            if (hand)
            {
                StopKeepingFollow();
                if (!Demo.SelectItem(index)) return false;
                message = $"[TPA] 已选中第 {index} 槽的 {item.AffixName()}。";
                return true;
            }
            if (!int.TryParse(args[3], out int reserve) || reserve is < 54 or > 57 || item.ammo <= 0 ||
                !WorldChest.Available(item) || !actor.inventory[reserve].IsAir) return false;
            StopKeepingFollow();
            (actor.inventory[index], actor.inventory[reserve]) = (actor.inventory[reserve], item);
            message = $"[TPA] 已将 {item.AffixName()}×{item.stack} 移入弹药槽 {reserve}。";
            return true;
        }
        if (unammo)
        {
            if (!int.TryParse(text[12..], out int reserve) || reserve is < 54 or > 57 ||
                !WorldChest.Available(actor.inventory[reserve])) return false;
            int empty = Array.FindIndex(actor.inventory, 0, 50, item => item.IsAir);
            if (empty < 0)
            {
                message = "[TPA] 普通背包没有空位。";
                return false;
            }
            StopKeepingFollow();
            (actor.inventory[empty], actor.inventory[reserve]) = (actor.inventory[reserve], actor.inventory[empty]);
            message = $"[TPA] 弹药已移回普通背包槽 {empty}。";
            return true;
        }
        if (remove)
        {
            string value = text[(text.StartsWith("gear", StringComparison.Ordinal) ? 12 : 5)..].Trim();
            if (!int.TryParse(value, out int slot) || !SurvivalEquipment.TryRemove(actor, slot))
            {
                message = "[TPA] 卸装需要合法的未收藏装备槽和普通背包空位。";
                return false;
            }
            StopKeepingFollow();
            equipmentCheck = new(actor, slot, SurvivalEquipment.SlotItem(actor, slot));
            message = "[TPA] 已移回背包，等待原生装备刷新。";
            return true;
        }

        int source;
        int? destination = null;
        if (prepare)
        {
            source = travel ? SurvivalEquipment.AccessoryUpgrade(actor, true) : SurvivalEquipment.ArmorUpgrade(actor);
            if (source < 0) source = travel ? SurvivalEquipment.ArmorUpgrade(actor) : SurvivalEquipment.AccessoryUpgrade(actor, false);
        }
        else
        {
            string value = use ? text[(text[0] == 'u' ? 4 : 2)..].Trim() :
                text[(text[0] == 'g' ? 11 : 2)..].Trim();
            if (text.StartsWith("gear equip ", StringComparison.Ordinal))
            {
                string[] args = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (args.Length is < 1 or > 2 || !int.TryParse(args[0], out source)) return false;
                if (args.Length == 2)
                {
                    if (!int.TryParse(args[1], out int requested)) return false;
                    destination = requested;
                }
            }
            else
            {
                int misc = Array.IndexOf(SurvivalEquipment.MiscNames, value);
                if (!use && misc >= 0) return ChangeMisc(actor, misc, UniqueMisc(actor, misc), out message);
                int[] types = CraftingRequest.ResolveItem(value);
                if (types.Length == 1)
                {
                    source = Array.FindIndex(actor.inventory, 0, 50,
                        item => item.type == types[0] && WorldChest.Available(item));
                }
                else if (types.Length > 1)
                {
                    // Narrow vanilla/mod duplicate display names (e.g. LifeCrystal vs LifeCrystalBoulder)
                    // strictly to distinct available item types actually carried in ordinary inventory.
                    int[] inBagTypes = types.Where(t => Enumerable.Range(0, 50).Any(i =>
                        actor.inventory[i].type == t && WorldChest.Available(actor.inventory[i]))).ToArray();
                    source = inBagTypes.Length == 1
                        ? Array.FindIndex(actor.inventory, 0, 50,
                            item => item.type == inBagTypes[0] && WorldChest.Available(item))
                        : -1;
                }
                else
                {
                    source = -1;
                }
            }
        }
        if (source is < 0 or >= 50 || !WorldChest.Available(actor.inventory[source]))
        {
            message = prepare ? "[TPA] 没有明确的护甲升级或适合空余槽的饰品。" : "[TPA] 请指定普通背包里唯一的未收藏物品。";
            return false;
        }
        Item selected = actor.inventory[source];
        if (use)
        {
            if (companionMessage && NeedsTeleportConfirmation(selected.type))
            {
                message = PrepareLocalOffer(sender, actor, original, default, "teleport", new { item = $"#{selected.type}" });
                return true;
            }
            if (selected.type == ItemID.WormholePotion)
                return TryWormholeTeleport(sender, actor, null, out message);
            if (selected.type == ItemID.ShellphoneDummy)
                selected.ChangeItemType(ItemID.Shellphone);
            if (NativeSurvival.CannotUse(actor, selected, true) is { } reason)
            {
                message = $"[TPA] {reason}。";
                return false;
            }
            if (NativeSurvival.IsTeleportItem(selected.type) || SurvivalEquipment.Rideable(selected)) StopGoal();
            else StopKeepingFollow();
            StartSurvival(actor, source, true);
            message = $"[TPA] 正在使用 {selected.AffixName()}。";
            return true;
        }
        int functional = SurvivalEquipment.MiscSlot(selected);
        if (functional >= 0 && destination == null) return ChangeMisc(actor, functional, source, out message);
        int target = SurvivalEquipment.Destination(actor, selected, destination);
        if (target < 0 || !SurvivalEquipment.TryWear(actor, source, target, selected))
        {
            message = "[TPA] 没有可用装备槽，或饰品、收藏装备与指定槽冲突。";
            return false;
        }
        StopKeepingFollow();
        equipmentCheck = new(actor, target, selected);
        message = "[TPA] 已调整装备，等待原生装备刷新。";
        return true;
    }

    private static int UniqueMisc(Player actor, int slot)
    {
        int[] choices = Enumerable.Range(0, 50).Where(i => WorldChest.Available(actor.inventory[i]) &&
            SurvivalEquipment.MiscSlot(actor.inventory[i]) == slot).Take(2).ToArray();
        return choices.Length == 1 ? choices[0] : -2;
    }

    private bool? TryHandleTeleportCommands(string original, string text, int sender, Player actor, bool companionMessage, out string message)
    {
        message = "";
        if (text.Contains("虫洞药水") && (text.StartsWith("使用") || text.StartsWith("喝") || text.StartsWith("用") || text.StartsWith("虫洞")))
        {
            if (!CanOrderChest(sender, actor) || original.Contains('?') || original.Contains('？')) return false;
            string? targetPlayer = ExtractWormholeTarget(text);
            return TryWormholeTeleport(sender, actor, targetPlayer, out message);
        }
        if (text.Contains("贝壳电话"))
        {
            if (!CanOrderChest(sender, actor) || original.Contains('?') || original.Contains('？')) return false;
            if (actor.itemTime > 0 || actor.itemAnimation > 0 || Demo.AttackInputActive)
            {
                message = "[TPA] 请在当前物品动作结束后再下令。";
                return false;
            }
            bool switchOnly = text.StartsWith("切换", StringComparison.Ordinal) || text.Contains("切换到");
            int? targetMode = ParseShellphoneMode(text);
            int slot = Array.FindIndex(actor.inventory, 0, WorldChest.InventorySlots,
                item => WorldChest.Available(item) && NativeSurvival.IsShellphone(item.type));
            if (slot < 0)
            {
                message = "[TPA] 普通背包里没有可用的未收藏贝壳电话。";
                return false;
            }
            Item phone = actor.inventory[slot];
            if (companionMessage && !switchOnly && NeedsTeleportConfirmation(targetMode ?? phone.type))
            {
                message = PrepareLocalOffer(sender, actor, original, default, "teleport",
                    new { item = $"#{ItemID.ShellphoneHell}", mode = "hell" });
                return true;
            }
            if (targetMode is int desired && phone.type != desired)
                phone.ChangeItemType(desired);
            else if (phone.type == ItemID.ShellphoneDummy)
                phone.ChangeItemType(ItemID.Shellphone);
            if (switchOnly)
            {
                if (targetMode == null)
                {
                    message = "[TPA] 请指明贝壳电话模式：回家、出生点、海洋或地狱。";
                    return false;
                }
                message = $"[TPA] 已将贝壳电话切换为 {phone.Name}（{NativeSurvival.DescribeTeleportKind(phone.type)}）。";
                return true;
            }
            if (NativeSurvival.CannotUse(actor, phone, true) is { } reason)
            {
                message = $"[TPA] {reason}。";
                return false;
            }
            StopGoal();
            StartSurvival(actor, slot, true);
            message = $"[TPA] 正在使用 {phone.AffixName()}（{NativeSurvival.DescribeTeleportKind(phone.type)}）。";
            return true;
        }
        return null;
    }

    internal static int? ParseShellphoneMode(string text)
    {
        if (text.Contains("海洋") || text.Contains("海边") || text.Contains("大海")) return ItemID.ShellphoneOcean;
        if (text.Contains("地狱") || text.Contains("冥界") || text.Contains("下界")) return ItemID.ShellphoneHell;
        if (text.Contains("出生点") || text.Contains("世界出生点")) return ItemID.ShellphoneSpawn;
        if (text.Contains("回家") || text.Contains("家里") || text.Contains("家") || text.Contains("床")) return ItemID.Shellphone;
        return null;
    }

    private static string? ExtractWormholeTarget(string text)
    {
        var m = System.Text.RegularExpressions.Regex.Match(text,
            @"(?:传送到|传到|去)(?<target>[^，,；;。！？!?]+?)(?:身边|旁边|那里|那儿|处)?$");
        if (!m.Success) return null;
        string raw = m.Groups["target"].Value.Trim();
        return raw is "" or "我" or "我这" or "我这里" or "控制者" ? null : raw;
    }

    internal bool TryWormholeTeleport(int sender, Player actor, string? targetPlayerName, out string message)
    {
        if (!CanOrderChest(sender, actor))
        {
            message = "[TPA] 请在你和队友都存活时使用虫洞药水。";
            return false;
        }
        if (actor.itemTime > 0 || actor.itemAnimation > 0 || Demo.AttackInputActive)
        {
            message = "[TPA] 请在当前物品动作结束后再使用虫洞药水。";
            return false;
        }

        Player? target;
        if (string.IsNullOrWhiteSpace(targetPlayerName))
        {
            target = Main.player[sender];
        }
        else
        {
            Player[] matches = Enumerable.Range(0, Main.maxPlayers)
                .Select(i => Main.player[i])
                .Where(p => p is { active: true, dead: false } && !ReferenceEquals(p, actor) &&
                    string.Equals(p.name, targetPlayerName, StringComparison.OrdinalIgnoreCase))
                .ToArray();
            if (matches.Length != 1)
            {
                message = $"[TPA] 未找到唯一的存活目标玩家「{targetPlayerName}」。";
                return false;
            }
            target = matches[0];
        }

        if (target is not { active: true, dead: false } || ReferenceEquals(target, actor))
        {
            message = "[TPA] 目标玩家当前不可传送。";
            return false;
        }
        if (actor.team == 0 || actor.team != target.team)
        {
            message = "[TPA] 虫洞药水要求双方加入同一队伍（非无队伍状态）。";
            return false;
        }
        bool hasUnfavoritedInBag = Enumerable.Range(0, 58).Any(i =>
            actor.inventory[i] is { IsAir: false, type: ItemID.WormholePotion, stack: > 0, favorited: false });
        bool hasInVoidBag = actor.useVoidBag() && actor.bank4.item.Any(i =>
            i is { IsAir: false, type: ItemID.WormholePotion, stack: > 0, favorited: false });
        if (!actor.HasUnityPotion() || !hasUnfavoritedInBag && !hasInVoidBag)
        {
            bool onlyFav = Enumerable.Range(0, 58).Any(i =>
                actor.inventory[i] is { IsAir: false, type: ItemID.WormholePotion, stack: > 0, favorited: true });
            message = onlyFav
                ? "[TPA] 背包里的虫洞药水已收藏保护，未消耗。"
                : "[TPA] AI 背包里没有可用的虫洞药水。";
            return false;
        }

        int beforePotions = CountWormholePotions(actor);
        var beforePos = actor.position;
        StopGoal();
        TakeUnfavoritedUnityPotion(actor);
        actor.Teleport(target.position, TeleportationStyleID.TeleportationPotion, 0);
        if (Main.netMode == NetmodeID.Server)
        {
            NetMessage.SendData(MessageID.TeleportEntity, -1, -1, null, 0,
                actor.whoAmI, target.position.X, target.position.Y, TeleportationStyleID.TeleportationPotion);
        }
        RefreshAfterTeleport(actor);
        int afterPotions = CountWormholePotions(actor);
        int used = Math.Max(0, beforePotions - afterPotions);
        bool moved = actor.position != beforePos ||
            Microsoft.Xna.Framework.Vector2.DistanceSquared(actor.position, target.position) < 4f;
        string status = used == 1 && moved ? "succeeded" : moved || used > 0 ? "partial" : "failed";
        lastSurvivalUse = new
        {
            status, type = ItemID.WormholePotion, target = target.name, team = actor.team, used, moved,
            x = actor.Center.X, y = actor.Center.Y
        };
        string reply = status == "succeeded"
            ? $"已通过虫洞药水传送到 {target.name} 身边，消耗 {used}"
            : $"虫洞药水传送未完整确认，消耗 {used}";
        Remember(reply);
        message = $"[TPA] {reply}。";
        return status == "succeeded";
    }

    private static void TakeUnfavoritedUnityPotion(Player actor)
    {
        // Temporarily shield favorited Wormhole Potions so native TakeUnityPotion only consumes an unfavorited stack.
        var shielded = new System.Collections.Generic.List<(Item[] Array, int Index, Item Saved)>();
        for (int i = 0; i < 58; i++)
        {
            if (actor.inventory[i] is { IsAir: false, type: ItemID.WormholePotion, favorited: true } fav)
            {
                shielded.Add((actor.inventory, i, fav));
                actor.inventory[i] = new Item();
            }
        }
        if (actor.useVoidBag())
        {
            for (int i = 0; i < actor.bank4.item.Length; i++)
            {
                if (actor.bank4.item[i] is { IsAir: false, type: ItemID.WormholePotion, favorited: true } fav)
                {
                    shielded.Add((actor.bank4.item, i, fav));
                    actor.bank4.item[i] = new Item();
                }
            }
        }
        try { actor.TakeUnityPotion(); }
        finally
        {
            foreach (var (array, index, saved) in shielded) array[index] = saved;
        }
    }

    private static int CountWormholePotions(Player actor)
    {
        int total = 0;
        for (int i = 0; i < 58; i++)
            if (actor.inventory[i] is { IsAir: false, type: ItemID.WormholePotion }) total += actor.inventory[i].stack;
        if (actor.useVoidBag())
            for (int i = 0; i < actor.bank4.item.Length; i++)
                if (actor.bank4.item[i] is { IsAir: false, type: ItemID.WormholePotion }) total += actor.bank4.item[i].stack;
        return total;
    }

    private bool ChangeMisc(Player actor, int slot, int source, out string message)
    {
        message = "[TPA] 请指定唯一合法装备，检查收藏标记和卸装空位。";
        if (!SurvivalEquipment.SwapMisc(actor, slot, source)) return false;
        StopKeepingFollow();
        Item current = actor.miscEquips[slot];
        message = $"[TPA] {SurvivalEquipment.MiscNames[slot]}槽现为{(current.IsAir ? "空" : current.AffixName())}。";
        return true;
    }

    private bool QueuePanelItem(string text, int sender, Player actor, out string message)
    {
        message = "[TPA] 物品已变化，请刷新面板后重选。";
        string[] args = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (!CanOrderChest(sender, actor) || args.Length != 6 || !int.TryParse(args[3], out int slot) ||
            !int.TryParse(args[4], out int type) || !int.TryParse(args[5], out int prefix)) return false;
        bool removing = args[2] == "remove";
        Item[] items = removing ? actor.armor : actor.inventory;
        if (slot < 0 || slot >= (removing ? 10 : 50) || items[slot].IsAir ||
            items[slot].type != type || items[slot].prefix != prefix) return false;
        if (args[2] == "drop")
            return MultiplayerInventory.DropPanelItem(actor, Main.player[sender], slot, StopKeepingFollow, Demo, out message);
        string? command = args[2] switch
        {
            "hand" or "equip" or "remove" => $"gear {args[2]} {slot}",
            "use" when WorldChest.Available(items[slot]) => $"use {type}",
            _ => null
        };
        return command != null && QueueSurvival(command, command, sender, actor, out message) == true;
    }

    private void StartSurvival(Player actor, int slot, bool ordered)
    {
        string? owner = Probe.ControllerToken;
        int generation = Demo.ActorGeneration;
        long revision = Demo.StopRevision;
        string world = WorldId;
        modelInput.YieldToSurvival(Demo);
        survivalUse = new(actor, slot, ordered, () =>
            owner != null && Probe.ControllerToken == owner && Probe.ControllerSlot >= 0 &&
            !Main.player[Probe.ControllerSlot].dead && generation == Demo.ActorGeneration &&
            revision == Demo.StopRevision && world == WorldId && CanControlWorker(actor) && !actor.dead);
        nextSurvivalCheck = Main.GameUpdateCount + 60;
    }

    private bool UpdateSurvival()
    {
        if (equipmentCheck?.Reply is string equipmentReply)
        {
            equipmentCheck = null;
            Remember(equipmentReply);
            Probe.NotifyController($"[TPA] {equipmentReply}。");
        }
        if (survivalUse is { } use)
        {
            if (!use.Authorized)
            {
                survivalUse = null;
                return false;
            }
            if (!use.Finished || use.Result != null && (use.Actor.itemTime > 0 || use.Actor.itemAnimation > 0))
                return true;
            use.RestoreSelection();
            lastSurvivalUse = use.Result ?? new { status = "cancelled", reason = "物品未在授权时限内使用" };
            survivalUse = null;
            if (use.Ordered || use.Result != null)
            {
                Remember(use.Reply ?? "消耗品使用已取消或超时");
                Probe.NotifyController($"[TPA] {lastResult}。");
            }
            return false;
        }
        if (!ActionsEnabled || !Probe.ControllerValid ||
            Demo.Actor is not { dead: false } actor ||
            !NativeCombat.IsAuthoritativeActor(actor) || Main.GameUpdateCount < nextSurvivalCheck)
            return false;
        bool controllerDead = Main.player[Probe.ControllerSlot].dead;
        bool threatened = localRisk.Hostile || localRisk.Environment;
        bool inActiveCombat = combatSession.Local != null || companion.EventSupport != null ||
            threatened && (companion.Risk.BossRush || companion.Risk.IncomingShot);
        if (controllerDead && !inActiveCombat)
            return false;
        bool busyAnimation = actor.itemAnimation > 0 || actor.itemTime > 0;
        if (busyAnimation && !inActiveCombat)
            return false;
        nextSurvivalCheck = Main.GameUpdateCount + (inActiveCombat ? 3u : 12u);
        int lifeMissing = actor.statLifeMax2 - actor.statLife;
        // Reserve enough life for the current exposure. The estimate never changes native Hurt or potion timers.
        int reserve = threatened ? Math.Min(actor.statLifeMax2 * 3 / 5, companion.Risk.ExpectedLoss) : 0;
        bool emergency = threatened && companion.Risk.Critical(actor);
        int threatenedHealPct = Main.masterMode ? 68 : Main.expertMode ? 62 : 55;
        int reserveFloorPct = Main.masterMode ? 48 : 40;
        bool heal = lifeMissing > 0 && (emergency || lifeMissing >= 20 &&
            (actor.statLife * 100 <= actor.statLifeMax2 * (threatened || inActiveCombat ? threatenedHealPct : 30) ||
             (threatened || inActiveCombat) && (actor.statLife <= 35 || actor.statLife - reserve <= actor.statLifeMax2 * reserveFloorPct / 100)));
        if (busyAnimation && !inActiveCombat && !heal) return false;
        bool allowManaDuringSickness = combatSession.Local?.IsSustainedBoss == true &&
            !actor.CheckMana(actor.HeldItem, pay: false, blockQuickMana: true) && actor.statMana < actor.GetManaCost(actor.HeldItem);
        bool mana = Demo.Role.AllowCombat && !HoldFire && (threatened || combatSession.Local != null) && actor.HeldItem.mana > 0 && NativeCombat.IsSupportedServerWeapon(actor.HeldItem) &&
            CombatWeapon.HasRoom(actor, actor.HeldItem, CombatWeapon.Form(actor.HeldItem)) &&
            !actor.CheckMana(actor.HeldItem, pay: false, blockQuickMana: true) &&
            (NativeSurvival.BuffTime(actor, BuffID.ManaSickness) == 0 || allowManaDuringSickness) &&
            combatSession.Local?.HasReadyAlternative() != true;
        bool food = !heal && !mana && !threatened && actor.HasBuff(BuffID.Starving);
        bool wantCombatBuff = !heal && !mana && !food && inActiveCombat &&
            (combatSession.Local?.IsSustainedBoss == true || companion.EventSupport != null);
        if (!heal && !mana && !food && !wantCombatBuff) return false;
        int SelectRestore(bool life)
        {
            int missing = life ? lifeMissing : actor.statManaMax2 - actor.statMana;
            return Enumerable.Range(0, 50).Select(i => (Slot: i, Item: actor.inventory[i]))
                .Where(e => warehouse?.CargoSlot != e.Slot && craftBatch?.Protects(e.Slot) != true && e.Item.ModItem == null && (food ? NativeSurvival.Food(e.Item.buffType) :
                        (life ? e.Item.healLife : e.Item.healMana) > 0) &&
                    NativeSurvival.CannotUse(actor, e.Item, false) == null)
                .Select(e => (e.Slot, Restore: food ? e.Item.buffTime :
                    life ? actor.GetHealLife(e.Item, true) : actor.GetHealMana(e.Item, true)))
                .Where(e => e.Restore > 0)
                .OrderByDescending(e => life && (emergency || Main.masterMode && inActiveCombat) && actor.statLife + e.Restore > reserve)
                .ThenBy(e => food ? 0 : Math.Max(0, missing - e.Restore) / (threatened || inActiveCombat ? 5 : 2) + Math.Max(0, e.Restore - missing))
                .ThenBy(e => e.Restore).Select(e => e.Slot).DefaultIfEmpty(-1).First();
        }
        int SelectCombatBuff()
        {
            bool allowLava = actor.position.Y / 16f > Main.UnderworldLayer - 40 ||
                combatSession.Local?.BoundType == NPCID.WallofFlesh;
            return Enumerable.Range(0, 50).Select(i => (Slot: i, Item: actor.inventory[i]))
                .Where(e => warehouse?.CargoSlot != e.Slot && craftBatch?.Protects(e.Slot) != true &&
                    NativeSurvival.IsCombatBuffItem(actor, e.Item, allowLava))
                .OrderByDescending(e => NativeSurvival.Food(e.Item.buffType) ? 3 :
                    e.Item.buffType is BuffID.Ironskin or BuffID.Endurance or BuffID.Lifeforce or BuffID.Regeneration or BuffID.Swiftness ? 2 : 1)
                .Select(e => e.Slot).DefaultIfEmpty(-1).First();
        }
        int slot = wantCombatBuff ? SelectCombatBuff() : SelectRestore(heal);
        if (slot < 0 && heal && mana && !emergency) slot = SelectRestore(false);
        if (slot < 0 && inActiveCombat && (combatSession.Local?.IsSustainedBoss == true || companion.EventSupport != null))
        {
            slot = SelectCombatBuff();
            wantCombatBuff = slot >= 0;
        }
        if (slot < 0) return false;
        // During active combat, drink potions/buffs natively without Demo.Stop() so movement,
        // wings, dashes, and autofire never freeze in front of a Master Mode Boss.
        if (inActiveCombat)
        {
            if (NativeSurvival.TryQuickConsume(actor, slot, out string? quickReply, out object? quickResult))
            {
                lastSurvivalUse = quickResult;
                nextSurvivalCheck = Main.GameUpdateCount + (wantCombatBuff ? 6u : 12u);
                if (!wantCombatBuff && quickReply != null)
                {
                    Remember(quickReply);
                    Probe.NotifyController($"[TPA] {lastResult}。");
                }
            }
            return false;
        }
        StartSurvival(actor, slot, false);
        return true;
    }

    private static string DescribeSurvival(Player actor)
    {
        string misc = string.Join("、", actor.miscEquips.Where(i => !i.IsAir).Select(i => i.AffixName()));
        string wear = string.Join("、", actor.armor.Take(10).Select((item, slot) => (item, slot))
            .Where(e => !e.item.IsAir).Select(e => $"{e.slot} {e.item.AffixName()}"));
        var ordinary = actor.inventory.Take(50).Select((item, slot) => (item, slot));
        string candidates = string.Join("、", ordinary.Where(e => !e.item.IsAir && SurvivalEquipment.Equippable(e.item))
            .Take(18).Select(e => $"{e.slot} {e.item.AffixName()}"));
        string ammo = string.Join("、", actor.inventory.Take(50).Concat(actor.inventory.Skip(54).Take(4))
            .Where(i => !i.IsAir && i.ammo > 0).GroupBy(i => i.type)
            .Select(g => $"{g.First().Name}×{g.Sum(i => i.stack)}"));
        var chosen = actor.HeldItem.useAmmo > 0 ? actor.ChooseAmmo(actor.HeldItem) : null;
        string heldName = actor.HeldItem.IsAir ? "空手" : actor.HeldItem.AffixName();
        return $"[TPA] 生命 {actor.statLife}/{actor.statLifeMax2}，魔力 {actor.statMana}/{actor.statManaMax2}，防御 {(int)actor.statDefense}。" +
            $"功能装备 {(misc.Length == 0 ? "空" : misc)}，骑乘 {(actor.mount.Active ? "是" : "否")}。手持 {heldName}。装备 {(wear.Length == 0 ? "空" : wear)}。可选装备 {(candidates.Length == 0 ? "无" : candidates)}。" +
            $"弹药 {(ammo.Length == 0 ? "无" : ammo)}。原生优先弹药 {chosen?.Name ?? "无"}。";
    }

    private static object? SurvivalState(Player? actor) => actor == null ? null : new
    {
        life = actor.statLife, maxLife = actor.statLifeMax2, mana = actor.statMana, maxMana = actor.statManaMax2,
        mounted = actor.mount.Active, mountType = actor.mount.Type,
        misc = actor.miscEquips.Select((item, slot) => new { slot, item.type, item.prefix }).ToArray(),
        defense = (int)actor.statDefense, actor.setBonus, actor.potionDelay,
        lifeCrystals = actor.ConsumedLifeCrystals, lifeFruit = actor.ConsumedLifeFruit, manaCrystals = actor.ConsumedManaCrystals,
        buffs = actor.buffType.Select((type, i) => new { type, ticks = actor.buffTime[i] })
            .Where(b => b.type > 0 && b.ticks > 0).ToArray(),
        equipment = actor.armor.Take(10).Select((item, slot) => new { slot, item.type, item.prefix, item.favorited })
            .Where(e => e.type > 0).ToArray(),
        ammo = actor.inventory.Take(50).Concat(actor.inventory.Skip(54).Take(4))
            .Where(item => !item.IsAir && item.ammo > 0).GroupBy(item => item.type)
            .Select(g => new { type = g.Key, count = g.Sum(item => item.stack),
                available = g.Where(WorldChest.Available).Sum(item => item.stack) }).ToArray()
    };
}
