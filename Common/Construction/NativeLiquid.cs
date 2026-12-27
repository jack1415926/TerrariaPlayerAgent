using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace TerrariaPlayerAgent.Common;

// Native Terraria 1.4.4.9 / tModLoader 2026.10.3.1 liquid container & safety interface.
// Invokes genuine Player.ItemCheck_UseBuckets inside a tileTargetX/Y scope — never fakes liquid edits.
internal static class NativeLiquid
{
    private delegate void UseBucketsDelegate(Player player, Item item);
    private static readonly UseBucketsDelegate? NativeUseBuckets =
        typeof(Player).GetMethod("ItemCheck_UseBuckets", BindingFlags.Instance | BindingFlags.NonPublic)
            ?.CreateDelegate<UseBucketsDelegate>();

    internal readonly record struct LiquidSafetyReport(
        bool Safe,
        bool HasLavaHazard,
        bool ActorHasLavaProtection,
        bool OverflowRisk,
        bool FacilityImpactRisk,
        string Warning);

    internal readonly record struct LiquidActionResult(
        string Status,
        string Reason,
        bool Changed = false,
        int DeltaLiquid = 0,
        bool CreatedMergeTile = false,
        int ResultingItemType = 0);

    internal static LiquidKind ReadKind(Tile tile) => tile.LiquidAmount == 0 ? LiquidKind.Any : tile.LiquidType switch
    {
        LiquidID.Water => LiquidKind.Water,
        LiquidID.Lava => LiquidKind.Lava,
        LiquidID.Honey => LiquidKind.Honey,
        LiquidID.Shimmer => LiquidKind.Shimmer,
        _ => LiquidKind.Any
    };

    internal static int ToNativeLiquidId(LiquidKind kind) => kind switch
    {
        LiquidKind.Water => LiquidID.Water,
        LiquidKind.Lava => LiquidID.Lava,
        LiquidKind.Honey => LiquidID.Honey,
        LiquidKind.Shimmer => LiquidID.Shimmer,
        _ => LiquidID.Water
    };

    internal static bool HasLavaProtection(Player actor) =>
        actor.lavaImmune || actor.HasBuff(BuffID.ObsidianSkin) || actor.lavaMax > 0 || actor.fireWalk;

    internal static bool HasWaterMobility(Player actor) =>
        actor.gills || actor.accDivingHelm || actor.accFlipper || actor.waterWalk || actor.waterWalk2;

    internal static bool IsInfinitePourBucket(int itemType, LiquidKind kind) => kind switch
    {
        LiquidKind.Water => itemType == ItemID.BottomlessBucket,
        LiquidKind.Lava => itemType == ItemID.BottomlessLavaBucket,
        LiquidKind.Honey => itemType == ItemID.BottomlessHoneyBucket,
        LiquidKind.Shimmer => itemType == ItemID.BottomlessShimmerBucket,
        LiquidKind.Any => itemType is ItemID.BottomlessBucket or ItemID.BottomlessLavaBucket
            or ItemID.BottomlessHoneyBucket or ItemID.BottomlessShimmerBucket,
        _ => false
    };

    internal static bool IsSinglePourBucket(int itemType, LiquidKind kind) => kind switch
    {
        LiquidKind.Water => itemType == ItemID.WaterBucket,
        LiquidKind.Lava => itemType == ItemID.LavaBucket,
        LiquidKind.Honey => itemType == ItemID.HoneyBucket,
        LiquidKind.Shimmer => false, // Native Terraria has no single-use shimmer bucket; only Bottomless Shimmer Bucket.
        LiquidKind.Any => itemType is ItemID.WaterBucket or ItemID.LavaBucket or ItemID.HoneyBucket,
        _ => false
    };

    internal static bool IsAbsorbSponge(int itemType, LiquidKind kind) => kind switch
    {
        LiquidKind.Water => itemType is ItemID.SuperAbsorbantSponge or ItemID.UltraAbsorbantSponge,
        LiquidKind.Lava => itemType is ItemID.LavaAbsorbantSponge or ItemID.UltraAbsorbantSponge,
        LiquidKind.Honey => itemType is ItemID.HoneyAbsorbantSponge or ItemID.UltraAbsorbantSponge,
        LiquidKind.Shimmer => itemType == ItemID.UltraAbsorbantSponge,
        LiquidKind.Any => itemType is ItemID.SuperAbsorbantSponge or ItemID.LavaAbsorbantSponge
            or ItemID.HoneyAbsorbantSponge or ItemID.UltraAbsorbantSponge,
        _ => false
    };

    internal static int FindPourTool(Player actor, LiquidKind kind)
    {
        // Prefer infinite bottomless bucket if the AI genuinely owns one; otherwise standard filled bucket.
        for (int i = 0; i < WorldChest.InventorySlots; i++)
            if (WorldChest.Available(actor.inventory[i]) && IsInfinitePourBucket(actor.inventory[i].type, kind))
                return i;
        for (int i = 0; i < WorldChest.InventorySlots; i++)
            if (WorldChest.Available(actor.inventory[i]) && IsSinglePourBucket(actor.inventory[i].type, kind))
                return i;
        return -1;
    }

    internal static int FindScoopOrDrainTool(Player actor, LiquidKind kind, bool preferBucketForTransfer)
    {
        if (preferBucketForTransfer)
        {
            if (kind == LiquidKind.Shimmer) return -1; // EmptyBucket natively cannot scoop shimmer.
            for (int i = 0; i < WorldChest.InventorySlots; i++)
                if (WorldChest.Available(actor.inventory[i]) && actor.inventory[i].type == ItemID.EmptyBucket)
                    return i;
            return -1;
        }
        // For draining/clearing, prefer appropriate absorbant sponge (does not fill inventory), then EmptyBucket.
        for (int i = 0; i < WorldChest.InventorySlots; i++)
            if (WorldChest.Available(actor.inventory[i]) && IsAbsorbSponge(actor.inventory[i].type, kind))
                return i;
        if (kind != LiquidKind.Shimmer)
        {
            for (int i = 0; i < WorldChest.InventorySlots; i++)
                if (WorldChest.Available(actor.inventory[i]) && actor.inventory[i].type == ItemID.EmptyBucket)
                    return i;
        }
        return -1;
    }

    internal static string DescribeStatus(Player actor)
    {
        var items = new List<string>();
        int Count(int id) => actor.inventory.Take(WorldChest.InventorySlots).Where(i => WorldChest.Available(i) && i.type == id).Sum(i => i.stack);
        void AddIf(int id, string label) { int c = Count(id); if (c > 0) items.Add($"{label}×{c}"); }
        AddIf(ItemID.EmptyBucket, "空桶");
        AddIf(ItemID.WaterBucket, "水桶");
        AddIf(ItemID.LavaBucket, "熔岩桶");
        AddIf(ItemID.HoneyBucket, "蜂蜜桶");
        AddIf(ItemID.BottomlessBucket, "无底水桶");
        AddIf(ItemID.BottomlessLavaBucket, "无底熔岩桶");
        AddIf(ItemID.BottomlessHoneyBucket, "无底蜂蜜桶");
        AddIf(ItemID.BottomlessShimmerBucket, "无底微光桶");
        AddIf(ItemID.SuperAbsorbantSponge, "超级吸收绵");
        AddIf(ItemID.LavaAbsorbantSponge, "熔岩吸收绵");
        AddIf(ItemID.HoneyAbsorbantSponge, "蜂蜜吸收绵");
        AddIf(ItemID.UltraAbsorbantSponge, "终极吸收绵");
        string tools = items.Count > 0 ? string.Join("、", items) : "无";
        string prot = HasLavaProtection(actor) ? "具备防岩浆能力" : "无防岩浆能力";
        return $"[TPA] 液体容器：{tools}；环境防护：{prot}。";
    }

    internal static bool CanTargetLiquidCell(Point p)
    {
        if (!WorldGen.InWorld(p.X, p.Y, 3)) return false;
        Tile t = Main.tile[p.X, p.Y];
        return !t.HasUnactuatedTile || !Main.tileSolid[t.TileType] || Main.tileSolidTop[t.TileType] || t.TileType == TileID.Grate;
    }

    internal static LiquidSafetyReport AssessSafety(Player actor, Point target, Rectangle? area, LiquidKind kind, bool pouring)
    {
        bool lavaProt = HasLavaProtection(actor);
        bool lavaHazard = kind == LiquidKind.Lava ||
            (WorldGen.InWorld(target.X, target.Y, 3) && Main.tile[target.X, target.Y].LiquidAmount > 0 &&
             Main.tile[target.X, target.Y].LiquidType == LiquidID.Lava);
        bool overflow = false;
        bool facilityImpact = false;

        if (pouring && area is Rectangle box)
        {
            // Check whether pouring inside box has open bottom or side exits leading outside the designated basin.
            for (int x = box.Left; x < box.Right && !overflow; x++)
            {
                if (WorldGen.InWorld(x, box.Bottom, 3))
                {
                    Tile below = Main.tile[x, box.Bottom];
                    if (!below.HasUnactuatedTile || !Main.tileSolid[below.TileType] || Main.tileSolidTop[below.TileType])
                        overflow = true;
                }
            }
            for (int y = target.Y; y < box.Bottom && !overflow; y++)
            {
                if (WorldGen.InWorld(box.Left - 1, y, 3))
                {
                    Tile leftWall = Main.tile[box.Left - 1, y];
                    if (!leftWall.HasUnactuatedTile || !Main.tileSolid[leftWall.TileType] || Main.tileSolidTop[leftWall.TileType])
                        overflow = true;
                }
                if (WorldGen.InWorld(box.Right, y, 3))
                {
                    Tile rightWall = Main.tile[box.Right, y];
                    if (!rightWall.HasUnactuatedTile || !Main.tileSolid[rightWall.TileType] || Main.tileSolidTop[rightWall.TileType])
                        overflow = true;
                }
            }
        }
        if (pouring)
        {
            // Check whether pouring would flood torches, chests, or wired devices inside or just below the box.
            Rectangle scan = area ?? new Rectangle(target.X, target.Y, 1, 1);
            scan.Inflate(1, 1);
            foreach (Point pt in WorldConstruction.Cells(scan))
            {
                if (!WorldGen.InWorld(pt.X, pt.Y, 3)) continue;
                Tile t = Main.tile[pt.X, pt.Y];
                if (t.HasTile && (t.TileType == TileID.Torches || WorldConstruction.IsChest(t.TileType) ||
                    (kind == LiquidKind.Lava && Main.tileFrameImportant[t.TileType] && Main.tileLavaDeath[t.TileType])))
                {
                    facilityImpact = true;
                    break;
                }
            }
        }

        var warnings = new List<string>();
        if (lavaHazard && !lavaProt) warnings.Add("涉及岩浆且当前角色缺少防岩浆能力");
        if (overflow) warnings.Add("目标区域边界未完全封闭，液体可能外溢");
        if (facilityImpact) warnings.Add("注液可能冲毁或淹没附近火把/设施");
        bool safe = !(lavaHazard && !lavaProt) && !overflow && !facilityImpact;
        return new(safe, lavaHazard, lavaProt, overflow, facilityImpact, string.Join("；", warnings));
    }

    internal static (int TileCount, int TotalLiquid) MeasureAreaLiquid(Rectangle area, LiquidKind filter)
    {
        int tiles = 0, total = 0;
        int nativeId = ToNativeLiquidId(filter);
        foreach (Point pt in WorldConstruction.Cells(area))
        {
            if (!WorldGen.InWorld(pt.X, pt.Y, 2)) continue;
            Tile t = Main.tile[pt.X, pt.Y];
            if (t.LiquidAmount == 0) continue;
            if (filter != LiquidKind.Any && t.LiquidType != nativeId) continue;
            tiles++;
            total += t.LiquidAmount;
        }
        return (tiles, total);
    }

    // Executes one native bucket or sponge use via Player.ItemCheck_UseBuckets.
    internal static LiquidActionResult ExecuteNativeBucket(Player actor, Point target, int toolSlot, bool pouring, Func<bool> owns)
    {
        if (NativeUseBuckets == null)
            return new("failed", "当前游戏版本缺少原生液体桶操作入口");
        if (!WorldGen.InWorld(target.X, target.Y, 3) || !CanTargetLiquidCell(target))
            return new("failed", "目标格被实心方块阻挡或越界");
        if (toolSlot < 0 || toolSlot >= WorldChest.InventorySlots || !WorldChest.Available(actor.inventory[toolSlot]))
            return new("failed", "液体容器槽位无效或已收藏");

        Item tool = actor.inventory[toolSlot];
        if (!NativeMining.InItemRange(actor, tool, target.X, target.Y))
            return new("failed", "目标超出液体容器的原生操作距离");
        if (!owns()) return new("cancelled", "液体操作前授权已失效");

        Tile tileBefore = Main.tile[target.X, target.Y];
        byte beforeAmt = tileBefore.LiquidAmount;
        int beforeLiquidType = tileBefore.LiquidType;
        bool beforeHasTile = tileBefore.HasTile;
        ushort beforeTileType = tileBefore.TileType;

        if (!pouring && beforeAmt == 0)
            return new("failed", "目标位置没有液体可装取或吸收");
        if (!pouring && tool.type == ItemID.EmptyBucket && tileBefore.LiquidType == LiquidID.Shimmer)
            return new("failed", "原版空桶无法装取微光，需要使用终极吸收绵");
        if (pouring && beforeAmt >= 200)
            return new("failed", "目标格液体已接近满格，无法继续倒入");

        int prevX = Player.tileTargetX, prevY = Player.tileTargetY;
        int prevSelected = actor.selectedItem;
        bool prevUse = actor.controlUseItem;
        int prevAnim = actor.itemAnimation;
        int prevTime = actor.itemTime;
        int toolTypeBefore = tool.type;
        int stackBefore = tool.stack;

        // Snapshot liquid totals in 3x3 around target (empty buckets/sponges natively pull from 3x3).
        int beforeSum3x3 = Sum3x3(target);

        try
        {
            Player.tileTargetX = target.X;
            Player.tileTargetY = target.Y;
            actor.selectedItem = toolSlot;
            actor.itemTime = 0;
            actor.itemAnimation = Math.Max(1, tool.useAnimation);
            actor.controlUseItem = true;

            NativeUseBuckets(actor, actor.inventory[toolSlot]);
        }
        finally
        {
            actor.controlUseItem = prevUse;
            actor.itemAnimation = prevAnim;
            actor.itemTime = prevTime;
            actor.selectedItem = prevSelected;
            Player.tileTargetX = prevX;
            Player.tileTargetY = prevY;
        }

        // On Server (netMode == 2), ItemCheck_UseBuckets calls Liquid.AddWater but skips NetMessage.sendWater (which checks netMode == 1).
        // Trigger native server broadcast so all multiplayer clients observe the authentic liquid change.
        if (Main.netMode == NetmodeID.Server)
        {
            NetMessage.sendWater(target.X, target.Y);
            NetMessage.SendTileSquare(-1, target.X - 1, target.Y - 1, 3, 3);
        }

        Tile tileAfter = Main.tile[target.X, target.Y];
        int afterSum3x3 = Sum3x3(target);
        int delta = afterSum3x3 - beforeSum3x3;
        bool merged = !beforeHasTile && tileAfter.HasTile && tileAfter.TileType != beforeTileType;
        bool invChanged = actor.inventory[toolSlot].type != toolTypeBefore || actor.inventory[toolSlot].stack != stackBefore;
        bool changed = delta != 0 || tileAfter.LiquidAmount != beforeAmt || tileAfter.LiquidType != beforeLiquidType || merged || invChanged;

        if (!changed)
            return new("failed", "原生液体工具未产生实际液体变化（请检查工具类型与液体是否匹配）");

        string verb = pouring ? "已通过原生容器注入液体" : "已通过原生容器吸取/装取液体";
        if (merged)
        {
            string mergedName = tileAfter.TileType switch
            {
                TileID.Obsidian => "黑曜石",
                TileID.HoneyBlock => "蜂蜜块",
                TileID.CrispyHoneyBlock => "松脆蜂蜜块",
                TileID.ShimmerBlock => "以太块",
                _ => TileID.Search.GetName(tileAfter.TileType) ?? $"方块 #{tileAfter.TileType}"
            };
            verb += $"并原生生成了{mergedName}";
        }
        return new("succeeded", verb, Changed: true, DeltaLiquid: delta, CreatedMergeTile: merged,
            ResultingItemType: actor.inventory[toolSlot].type);
    }

    private static int Sum3x3(Point c)
    {
        int s = 0;
        for (int dx = -1; dx <= 1; dx++)
        for (int dy = -1; dy <= 1; dy++)
            if (WorldGen.InWorld(c.X + dx, c.Y + dy, 2))
                s += Main.tile[c.X + dx, c.Y + dy].LiquidAmount;
        return s;
    }
}
