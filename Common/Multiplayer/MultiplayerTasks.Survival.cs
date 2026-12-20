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

    private bool? QueueSurvival(string original, string text, int sender, Player actor, out string message)
    {
        if (text.StartsWith("panel item ", StringComparison.Ordinal))
            return QueuePanelItem(text, sender, actor, out message);
        message = "[TPA] 可说「使用次级治疗药水」「穿戴木胸甲」「卸下装备槽 1」或「查看整备」。";
        if (text is "查看整备" or "查看装备" or "查看弹药" or "gear status")
        {
            message = DescribeSurvival(actor);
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
            equipmentCheck = new(actor, slot, actor.armor[slot]);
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
                int[] types = CraftingRequest.ResolveItem(value);
                source = types.Length == 1 ? Array.FindIndex(actor.inventory, 0, 50,
                    item => item.type == types[0] && WorldChest.Available(item)) : -1;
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
            if (NativeSurvival.CannotUse(actor, selected, true) is { } reason)
            {
                message = $"[TPA] {reason}。";
                return false;
            }
            StopKeepingFollow();
            StartSurvival(actor, source, true);
            message = $"[TPA] 正在使用 {selected.AffixName()}。";
            return true;
        }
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
        modelActionInterrupted |= ModelInputActive;
        Demo.Stop();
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
        if (!ActionsEnabled || !Probe.ControllerValid || Main.player[Probe.ControllerSlot].dead ||
            Demo.Actor is not { dead: false, itemAnimation: 0, itemTime: 0 } actor ||
            !NativeCombat.IsAuthoritativeActor(actor) || Main.GameUpdateCount < nextSurvivalCheck)
            return false;
        nextSurvivalCheck = Main.GameUpdateCount + 12;
        bool threatened = localRisk.Hostile || localRisk.Environment;
        int lifeMissing = actor.statLifeMax2 - actor.statLife;
        bool heal = lifeMissing >= 20 && (actor.statLife * 100 <= actor.statLifeMax2 * (threatened ? 55 : 30) ||
            actor.statLife <= 35 && threatened);
        bool mana = !heal && !HoldFire && (threatened || localCombat != null) && actor.HeldItem.mana > 0 && NativeCombat.IsSupportedServerWeapon(actor.HeldItem) &&
            !actor.CheckMana(actor.HeldItem, pay: false, blockQuickMana: true) &&
            NativeSurvival.BuffTime(actor, BuffID.ManaSickness) == 0;
        bool food = !heal && !mana && !threatened && actor.HasBuff(BuffID.Starving);
        if (!heal && !mana && !food) return false;
        int missing = heal ? lifeMissing : actor.statManaMax2 - actor.statMana;
        int slot = Enumerable.Range(0, 50).Select(i => (Slot: i, Item: actor.inventory[i]))
            .Where(e => warehouse?.CargoSlot != e.Slot && craftBatch?.Protects(e.Slot) != true && e.Item.ModItem == null && (food ? NativeSurvival.Food(e.Item.buffType) :
                    (heal ? e.Item.healLife : e.Item.healMana) > 0) &&
                NativeSurvival.CannotUse(actor, e.Item, false) == null)
            .Select(e => (e.Slot, Restore: food ? e.Item.buffTime :
                heal ? actor.GetHealLife(e.Item, true) : actor.GetHealMana(e.Item, true)))
            .Where(e => e.Restore > 0)
            .OrderBy(e => food ? 0 : Math.Max(0, missing - e.Restore) / (threatened ? 5 : 2) + Math.Max(0, e.Restore - missing))
            .ThenBy(e => e.Restore).Select(e => e.Slot).DefaultIfEmpty(-1).First();
        if (slot < 0) return false;
        StartSurvival(actor, slot, false);
        return true;
    }

    private static string DescribeSurvival(Player actor)
    {
        string wear = string.Join("、", actor.armor.Take(10).Select((item, slot) => (item, slot))
            .Where(e => !e.item.IsAir).Select(e => $"{e.slot} {e.item.AffixName()}"));
        var ordinary = actor.inventory.Take(50).Select((item, slot) => (item, slot));
        string candidates = string.Join("、", ordinary.Where(e => !e.item.IsAir && SurvivalEquipment.Equippable(e.item))
            .Take(18).Select(e => $"{e.slot} {e.item.AffixName()}"));
        string ammo = string.Join("、", actor.inventory.Take(50).Concat(actor.inventory.Skip(54).Take(4))
            .Where(i => !i.IsAir && i.ammo > 0).GroupBy(i => i.type)
            .Select(g => $"{g.First().Name}×{g.Sum(i => i.stack)}"));
        var chosen = actor.HeldItem.useAmmo > 0 ? actor.ChooseAmmo(actor.HeldItem) : null;
        return $"[TPA] 生命 {actor.statLife}/{actor.statLifeMax2}，魔力 {actor.statMana}/{actor.statManaMax2}，防御 {(int)actor.statDefense}。" +
            $"手持 {actor.HeldItem.AffixName()}。装备 { (wear.Length == 0 ? "空" : wear) }。可选装备 { (candidates.Length == 0 ? "无" : candidates) }。" +
            $"弹药 { (ammo.Length == 0 ? "无" : ammo) }。原生优先弹药 {chosen?.Name ?? "无"}。";
    }

    private static object? SurvivalState(Player? actor) => actor == null ? null : new
    {
        life = actor.statLife, maxLife = actor.statLifeMax2, mana = actor.statMana, maxMana = actor.statManaMax2,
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
