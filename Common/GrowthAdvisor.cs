using System;
using System.Collections.Generic;
using System.Linq;
using Terraria;
using Terraria.ID;

namespace TerrariaPlayerAgent.Common;

// Read on the authoritative game thread. Neither advice nor a recipe preview is a grant.
internal static class GrowthAdvisor
{
    internal static string Stage => NPC.downedMoonlord ? "月亮领主后" : NPC.downedGolemBoss ? "石巨人后" :
        NPC.downedPlantBoss ? "世纪之花后" : NPC.downedMechBoss1 && NPC.downedMechBoss2 && NPC.downedMechBoss3 ?
        "三机械首领后" : Main.hardMode ? "困难模式" : "困难模式前";

    internal static string World()
    {
        List<string> done = [];
        void Add(bool flag, string name) { if (flag) done.Add(name); }
        Add(NPC.downedSlimeKing, "史莱姆王");
        Add(NPC.downedBoss1, "克苏鲁之眼");
        Add(NPC.downedBoss2, "世界吞噬怪或克苏鲁之脑");
        Add(NPC.downedQueenBee, "蜂王");
        Add(NPC.downedBoss3, "骷髅王");
        Add(NPC.downedDeerclops, "独眼巨鹿");
        Add(NPC.downedQueenSlime, "史莱姆皇后");
        Add(NPC.downedMechBoss1, "毁灭者");
        Add(NPC.downedMechBoss2, "双子魔眼");
        Add(NPC.downedMechBoss3, "机械骷髅王");
        Add(NPC.downedPlantBoss, "世纪之花");
        Add(NPC.downedGolemBoss, "石巨人");
        Add(NPC.downedFishron, "猪龙鱼公爵");
        Add(NPC.downedEmpressOfLight, "光之女皇");
        Add(NPC.downedAncientCultist, "拜月教邪教徒");
        Add(NPC.downedMoonlord, "月亮领主");
        Add(NPC.downedGoblins, "哥布林军队");
        Add(NPC.downedPirates, "海盗入侵");
        Add(NPC.downedMartians, "火星暴乱");
        Add(NPC.downedFrost, "雪人军团");
        Add(Terraria.GameContent.Events.DD2Event.DownedInvasionT1 || Terraria.GameContent.Events.DD2Event.DownedInvasionT2 ||
            Terraria.GameContent.Events.DD2Event.DownedInvasionT3, "旧日军团");
        string? modMode = ModCompatRegistry.ModeSummary();
        string stageText = string.IsNullOrWhiteSpace(modMode) ? Stage : $"{Stage}（{modMode}）";
        string[] moddedDone = ModProgressionCatalog.DownedModdedLabels();
        if (moddedDone.Length > 0) done.AddRange(moddedDone);
        return $"{stageText}，世界已记录：{(done.Count == 0 ? "暂无所列首领或入侵记录" : string.Join("、", done))}";
    }

    internal static string Routes()
    {
        string vanilla = VanillaRoutes();
        string[] moddedNext = ModProgressionCatalog.NextModdedTargets(ModProgressionCatalog.CurrentVanillaProgression(), 3);
        return moddedNext.Length == 0 ? vanilla : $"{vanilla}；MOD 后续可选：{string.Join("、", moddedNext)}";
    }

    private static string VanillaRoutes()
    {
        if (NPC.downedMoonlord) return "可补齐收藏或优化职业套装";
        if (NPC.downedAncientCultist) return "可推进天界柱，或先补给再挑战月亮领主";
        if (NPC.downedGolemBoss) return "可整备后前往地牢入口，或挑战可选首领";
        if (NPC.downedPlantBoss) return "可探索神庙或升级后的地牢";
        List<string> options = [];
        if (Main.hardMode)
        {
            if (!NPC.downedMechBoss1) options.Add("毁灭者");
            if (!NPC.downedMechBoss2) options.Add("双子魔眼");
            if (!NPC.downedMechBoss3) options.Add("机械骷髅王");
            return options.Count == 0 ? "可在地下丛林寻找世纪之花花苞，或先升级机动装备" :
                $"先提升飞行和防御，机械首领可任选：{string.Join("、", options)}";
        }
        if (!NPC.downedBoss1) options.Add("克眼前留横移空间");
        if (!NPC.downedBoss2) options.Add("探索邪恶群系");
        if (!NPC.downedBoss3) options.Add("准备骷髅王，注意手部与旋转追击");
        if (!NPC.downedQueenBee) options.Add("探索蜂巢");
        return "可选：" + string.Join("、", options.Append("准备地狱与血肉墙"));
    }

    internal static int Pick(Player actor) => WoodCollection.PickaxeSlot(actor) is int slot and >= 0 ? actor.inventory[slot].pick : 0;
    internal static int Arrows(Player actor) => actor.inventory.Take(58).Where(i =>
        WorldChest.Available(i) && i.ammo == AmmoID.Arrow && !i.notAmmo).Sum(i => i.stack);

    internal static string Capabilities(Player actor, bool combat)
    {
        var pack = actor.inventory.Take(50);
        var weapon = combat ? pack.Where(i => !i.IsAir && NativeCombat.CanAttack(actor, i))
            .MaxBy(i => actor.GetWeaponDamage(i) / (float)Math.Max(1, CombatWeapon.Cycle(actor, i))) : null;
        // The loadout comparison is advisory. Use the same eligible-target and resource
        // checks as combat when a visible boss actually gives the weapon a context.
        if (combat && Main.npc.FirstOrDefault(n => n is { active: true, boss: true } &&
            actor.WithinRange(n.Center, LocalCombat.ObservationRange) && LocalCombat.IsHostile(n) &&
            Collision.CanHitLine(actor.position, actor.width, actor.height, n.position, n.width, n.height)) is { } boss &&
            SurvivalEquipment.WeaponSlot(actor, boss) is int slot and >= 0)
            weapon = actor.inventory[slot];
        string arm = !combat ? "当前禁攻" : weapon == null ? "无可用武器" :
            $"{weapon.AffixName()}（{weapon.DamageType.DisplayName.Value}，伤害{actor.GetWeaponDamage(weapon)}，周期{CombatWeapon.Cycle(actor, weapon)}刻）";
        string Names(IEnumerable<Item> items) => string.Join("、", items.Where(i => !i.IsAir).Select(i => i.AffixName()).DefaultIfEmpty("无"));
        int Count(Func<Item, bool> filter) => pack.Where(i => WorldChest.Available(i) && filter(i)).Sum(i => i.stack);
        Item[] modAccessories = ModAccessorySlots.Enumerate(actor, enabledOnly: true)
            .Select(e => e.Item).Where(i => !i.IsAir).ToArray();
        string modAccText = modAccessories.Length == 0 ? "" : $"，扩展饰品{Names(modAccessories)}";
        return $"生命{actor.statLife}/{actor.statLifeMax2}，魔力{actor.statMana}/{actor.statManaMax2}，防御{(int)actor.statDefense}。" +
            $"{arm}，护甲{Names(actor.armor.Take(3))}，饰品{Names(actor.armor.Skip(3).Take(7))}{modAccText}" +
            (string.IsNullOrEmpty(actor.setBonus) ? "" : "，套装：" + actor.setBonus) +
            $"。镐力{Pick(actor)}%，斧力{pack.Where(NativeMining.SupportedAxe).Select(i => i.axe * 5).DefaultIfEmpty().Max()}%，" +
            $"跑速{actor.maxRunSpeed:F1}，飞行余量{NativeMotion.PropulsionTicks(actor)}刻，抓钩{Names(actor.miscEquips.Skip(4).Take(1))}。" +
            $"箭{Arrows(actor)}，子弹{actor.inventory.Take(58).Where(i => WorldChest.Available(i) && i.ammo == AmmoID.Bullet).Sum(i => i.stack)}，" +
            $"治疗{Count(i => i.healLife > 0)}，回魔{Count(i => i.healMana > 0)}，火把{Count(i => i.type == ItemID.Torch)}" +
            (combat ? "。" + CombatReadiness(actor) : "");
    }

    internal static string CombatReadiness(Player actor)
    {
        Item held = actor.HeldItem;
        string supply = held.useAmmo != AmmoID.None
            ? actor.ChooseAmmo(held) is { favorited: false } ammo
                ? ammo.consumable ? $"当前弹药 {MultiplayerPickup.Count(actor, ammo.type)}" : "当前弹药可重复使用"
                : "缺少可用弹药"
            : held.mana > 0 ? $"魔力 {actor.statMana}，每次预计 {actor.GetManaCost(held)}" : $"生命 {actor.statLife}/{actor.statLifeMax2}";
        string heal = actor.potionDelay > 0 ? "治疗冷却中" :
            actor.inventory.Take(50).Any(i => WorldChest.Available(i) && i.healLife > 0) ? "已带治疗物品" : "缺少治疗物品";
        string space = LocalTerrain.Grounded(actor) && !TerrainRoute.CanWalkStraight(actor, actor.Bottom, -64) &&
            !TerrainRoute.CanWalkStraight(actor, actor.Bottom, 64) ? "，两侧缺少四格直行空间" : "";
        return $"{supply}，{heal}{space}。";
    }

    internal static string FieldAdvice(Player actor, string command, bool combat)
    {
        var pack = actor.inventory.Take(50);
        var tips = new List<string>();
        if (!combat) tips.Add("当前禁攻，需要你保护");
        else if (!pack.Any(i => !i.IsAir && NativeCombat.CanAttack(actor, i)) && !NativeCombat.HasSummon(actor))
            tips.Add("没有可用武器或弹药");
        if (command == "下矿带什么")
        {
            if (Pick(actor) == 0) tips.Add("缺镐");
            if (!pack.Any(i => WorldChest.Available(i) && i.createTile == TileID.Torches)) tips.Add("带些火把");
            if (!pack.Any(i => WorldChest.Available(i) && i.createTile == TileID.Rope) && actor.miscEquips[4].IsAir)
                tips.Add("准备绳索或抓钩");
            if (!pack.Any(i => WorldChest.Available(i) && i.healLife > 0)) tips.Add("备好治疗药水");
            return "[TPA] 下矿前：" + (tips.Count == 0 ? "基本工具和补给齐备" : string.Join("，", tips)) +
                "。先找有退路的洞口，开荒至少带把短剑。";
        }
        bool wave = command is "南瓜月怎么打" or "霜月怎么打";
        if (wave)
        {
            if (!NPC.downedPlantBoss) tips.Add("建议先击败世纪之花");
            if (!actor.noKnockback) tips.Add("优先补防击退饰品");
            tips.Add(command == "霜月怎么打" ? "保留机动空间，减速时及时脱离近敌" : "搭宽平台，优先清掉挤压退路的敌群");
        }
        else
        {
            if (actor.wingsLogic == 0 && !NativeMotion.CanFlyMount(actor)) tips.Add("准备翅膀或飞行坐骑");
            tips.Add(NPC.downedMechBoss1 ? "射手可用巨兽鲨配水晶子弹" : "射手可先准备困难模式连弩和箭");
            tips.Add(command == "双子魔眼怎么打" ? "留长跑道，边移动边集中攻击一只" : "搭多层长平台，旋转时拉开距离，别守死一个点");
        }
        if (!actor.HasBuff(BuffID.Ironskin) || !actor.HasBuff(BuffID.Regeneration) || !actor.HasBuff(BuffID.Swiftness))
            tips.Add("检查铁皮、再生和敏捷增益");
        return $"[TPA] {Stage}，防御{(int)actor.statDefense}。{CombatReadiness(actor)}{string.Join("，", tips)}。";
    }

    internal static string Advice(Player actor, bool combat)
    {
        var pack = actor.inventory.Take(50);
        if (pack.Count(i => i.IsAir) <= 2) return "背包空间紧张，建议先向授权箱快速堆叠";
        if (Pick(actor) == 0) return "缺少可用镐，先找工具或备料制镐";
        if (Main.hardMode && actor.wingsLogic <= 0 && !NativeMotion.CanFlyMount(actor))
            return "已进入困难模式，建议先准备翅膀或飞行坐骑";
        if (actor.armor.Take(3).Any(i => i.IsAir)) return "护甲尚未齐全，可先在工作台旁用木材补缺";
        if (combat && pack.Any(i => !i.IsAir && i.useAmmo == AmmoID.Arrow) && Arrows(actor) < 10)
            return "弓箭不足，建议先补箭";
        if (combat && pack.Any(i => !i.IsAir && i.useAmmo == AmmoID.Bullet) &&
            !actor.inventory.Take(58).Any(i => WorldChest.Available(i) && i.ammo == AmmoID.Bullet))
            return "枪械缺弹，建议准备兼容子弹或备用武器";
        if (combat && pack.Any(i => !i.IsAir && i.mana > 0 && i.damage > 0 && actor.GetManaCost(i) > actor.statMana) &&
            !pack.Any(i => WorldChest.Available(i) && i.healMana > 0))
            return "当前魔力不足，建议准备回魔药水";
        if (Pick(actor) < 40) return "可在铁砧旁用铁锭或铅锭和木材提升镐力";
        if (actor.statLifeMax2 < 200) return "可探索地下寻找生命水晶";
        if (!pack.Any(i => WorldChest.Available(i) && i.healLife > 0)) return "建议先备治疗药水";
        if (actor.miscEquips[4].IsAir) return "探索前可准备抓钩";
        return "";
    }
}
