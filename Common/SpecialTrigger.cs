using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.ObjectData;

namespace TerrariaPlayerAgent.Common;

// A scoped offer, never a durable authorization. All observations must still match at use.
internal sealed record SpecialTrigger(SummonDescriptor Descriptor, int Slot, Item Source, Point? Site,
    NPC? Guide, object? GuideSpawn, bool WaitNight, bool Fight, FishingSpot.Candidate[] Spots)
{
    internal int Type => Descriptor.ItemType;
    internal bool Dial => Type is ItemID.Sundial or ItemID.Moondial;
    internal int Boss => Dial ? 0 : Descriptor.ExpectedBossNpcTypes[0];
    internal int TileType => Type switch
    {
        ItemID.LihzahrdPowerCell => TileID.LihzahrdAltar,
        ItemID.Sundial => TileID.Sundial,
        ItemID.Moondial => TileID.Moondial,
        _ => -1
    };
    internal static object? Identity(NPC n) => n.TryGetGlobalNPC(out CombatHitProbe probe) ? probe.SpawnIdentity : null;

    internal static bool Ocean(int x) => x < 380 || x > Main.maxTilesX - 380;
    internal static bool DukeSpot(FishingSpot.Candidate s) => s.Liquid == FishingSpot.LiquidKind.Water &&
        Ocean(s.SurfaceTile.X) && s.EffectiveTiles > 1000;

    internal static bool Visible(Player actor, Point p) => WorldGen.InWorld(p.X, p.Y, 5) &&
        Collision.CanHitLine(actor.position, actor.width, actor.height, p.ToWorldCoordinates(), 1, 1);

    internal bool InReach(Player actor) => Site is not Point p ||
        Visible(actor, p) && actor.IsInTileInteractionRange(p.X, p.Y, TileReachCheckSettings.Simple);

    internal bool SiteValid(Point p)
    {
        if (!WorldGen.InWorld(p.X, p.Y, 5)) return false;
        Tile tile = Main.tile[p.X, p.Y];
        if (Type == ItemID.GuideVoodooDoll)
            return p.Y >= Main.maxTilesY - 204 && NativeLiquid.ReadKind(tile) == LiquidKind.Lava && tile.LiquidAmount >= 220 &&
                !WorldGen.SolidTile(p.X, p.Y) && Main.tile[p.X, p.Y - 1].LiquidAmount == 0;
        if (!tile.HasTile || tile.IsActuated || tile.TileType != TileType ||
            TileObjectData.GetTileData(tile) is not { } data) return false;
        int x0 = p.X - tile.TileFrameX / 18 % data.Width;
        int y0 = p.Y - tile.TileFrameY / 18 % data.Height;
        for (int x = x0; x < x0 + data.Width; x++)
        for (int y = y0; y < y0 + data.Height; y++)
        {
            Tile part = Main.tile[x, y];
            if (!part.HasTile || part.IsActuated || part.TileType != TileType ||
                part.TileFrameX != tile.TileFrameX + (x - p.X) * 18 ||
                part.TileFrameY != tile.TileFrameY + (y - p.Y) * 18) return false;
        }
        return true;
    }

    internal static int Blade(Player actor) => Array.FindIndex(actor.inventory, 0, 50, i =>
        WorldChest.Available(i) && i.shoot <= ProjectileID.None && CombatWeapon.Form(i) == AttackForm.Swing &&
        NativeCombat.CanAttack(actor, i));

    internal string? Invalid(Player actor, bool inspectBiome = false)
    {
        if (Site is Point p && !SiteValid(p)) return "原触发地点已变化";
        if (Dial)
        {
            int days = Type == ItemID.Sundial ? Main.sundialCooldown : Main.moondialCooldown;
            return Main.fastForwardTimeToDawn || Main.fastForwardTimeToDusk ? "世界已经在快进" :
                days > 0 ? $"冷却尚余 {days} 个周期" : null;
        }
        if (NPC.AnyNPCs(Boss)) return $"{Descriptor.TargetName}已存在";
        if (Slot < 0 || !ReferenceEquals(actor.inventory[Slot], Source) || Source.type != Type ||
            !WorldChest.Available(Source)) return $"需要未收藏的{Descriptor.DisplayName}，请核对原槽位";
        switch (Type)
        {
            case ItemID.LihzahrdPowerCell:
                if (!Main.hardMode || !NPC.downedPlantBoss) return "需要困难模式且已击败世纪之花";
                if (Array.FindIndex(actor.inventory, 0, 58, i => i.type == Type) != Slot)
                    return "原生祭坛将优先消耗另一槽电池，已停止";
                break;
            case ItemID.GuideVoodooDoll:
                if (Main.wofNPCIndex >= 0) return "已有血肉墙";
                if (Guide is not { active: true, type: NPCID.Guide, life: > 0 } ||
                    !ReferenceEquals(Main.npc[Guide.whoAmI], Guide) || !ReferenceEquals(Identity(Guide), GuideSpawn) ||
                    Main.npc.Count(n => n.active && n.type == NPCID.Guide) != 1) return "需要原先唯一存活的向导";
                break;
            case ItemID.EmpressButterfly:
                if (Main.dayTime && !WaitNight) return "只在夜间释放，可指定等到晚上再召唤";
                if (inspectBiome) NativeFishing.RefreshServerBiomes(actor);
                if (!actor.ZoneHallow) return "请先到神圣之地";
                if (actor.dontHurtCritters || Blade(actor) < 0) return "需关闭小动物保护并提供可用的无射弹挥砍武器";
                if (!NPC.CanReleaseNPCs(actor.whoAmI) || !CombinedHooks.CanUseItem(actor, Source))
                    return "当前不能释放草蛉";
                break;
            case ItemID.TruffleWorm:
                if (NativeFishing.FindNativeBaitSlot(actor) != Slot) return "请把松露虫放在原生第一鱼饵位";
                break;
        }
        return null;
    }

    internal static SpecialTrigger? Inspect(Player actor, SummonDescriptor descriptor, bool wait, bool fight, out string message)
    {
        int type = descriptor.ItemType;
        int slot = type == ItemID.TruffleWorm ? NativeFishing.FindNativeBaitSlot(actor) :
            Array.FindIndex(actor.inventory, 0, 50, i => i.type == type && WorldChest.Available(i));
        NPC? guide = type == ItemID.GuideVoodooDoll ? Main.npc.FirstOrDefault(n => n.active && n.type == NPCID.Guide) : null;
        var trigger = new SpecialTrigger(descriptor, slot, slot < 0 ? new Item() : actor.inventory[slot], null,
            guide, guide == null ? null : Identity(guide), wait, fight, []);
        var gaps = new List<string>();
        if (trigger.Invalid(actor, true) is string failure) gaps.Add(failure);
        if (slot < 0 && type == ItemID.GuideVoodooDoll && guide == null) gaps.Add("需要存活的向导");
        if (slot < 0 && type == ItemID.LihzahrdPowerCell && (!Main.hardMode || !NPC.downedPlantBoss))
            gaps.Add("需进入困难模式并击败世纪之花");
        if (slot < 0 && type == ItemID.EmpressButterfly) gaps.Add("可先用捕虫网捕捉七彩草蛉，需在夜间神圣之地释放");
        if (type == ItemID.TruffleWorm)
        {
            var profile = FishingInspector.Inspect(actor);
            if (profile.BestRod == null || profile.BestRod.Item.favorited) gaps.Add("需要未收藏的可用鱼竿");
            if (profile.ActiveBait?.IsTruffleWorm != true) gaps.Add("松露虫须为第一顺位鱼饵");
            var spots = FishingSpot.FindCandidates(actor, actor.Bottom.ToTileCoordinates(), null, profile,
                preferredLiquid: FishingSpot.LiquidKind.Water).Where(DukeSpot).ToArray();
            if (spots.Length == 0) gaps.Add("请靠近世界边缘的海水钓点，原生有效水量须超过1000格");
            trigger = trigger with { Spots = spots };
        }
        else if (trigger.TileType >= 0 || type == ItemID.GuideVoodooDoll)
        {
            Rectangle area = WorldChest.DiscoveryArea(actor);
            float best = float.MaxValue;
            for (int x = area.Left; x < area.Right; x++)
            for (int y = area.Top; y < area.Bottom; y++)
            {
                Point candidate = new(x, y);
                float distance = actor.DistanceSQ(candidate.ToWorldCoordinates());
                if (distance >= best || !trigger.SiteValid(candidate) || !Visible(actor, candidate)) continue;
                trigger = trigger with { Site = candidate };
                best = distance;
            }
            if (trigger.Site == null) gaps.Add(trigger.Dial ? $"需要附近已放置的{descriptor.DisplayName}" :
                type == ItemID.GuideVoodooDoll ? "需要附近可见的地狱岩浆表面" : "需要附近可见的完整丛林蜥蜴祭坛");
        }
        message = string.Join("；", gaps);
        return gaps.Count == 0 ? trigger : null;
    }
}
