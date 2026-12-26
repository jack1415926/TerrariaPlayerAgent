using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ModLoader;

namespace TerrariaPlayerAgent.Common;

// Version-pinned optional binding. Only public player-aware writes may mutate a heart.
// Never bind a unit as an independent stock source.
internal sealed partial class MagicNetwork
{
    private readonly ModTileEntity access, heart;
    private readonly Player actor, owner;
    private readonly int security;
    private readonly Type securitySystem, netHelper;
    private readonly FieldInfo assigned;
    private readonly ModTileEntity[] units;
    private readonly TerrainRoute route = new();
    private Vector2[]? feet;
    private int choice;
    private ulong until;
    private Point Tile => access.Position.ToPoint();
    internal Point Core => heart.Position.ToPoint();
    internal bool Crafting => access.Name == "TECraftingAccess";
    private static ModTileEntity? Heart(ModTileEntity target) =>
        target.GetType().GetMethod("GetHeart")!.Invoke(target, null) as ModTileEntity;
    private static bool Live(ModTileEntity entity) =>
        TileEntity.ByPosition.TryGetValue(entity.Position, out var current) && ReferenceEquals(current, entity) &&
        entity.IsTileValidForEntity(entity.Position.X, entity.Position.Y) &&
        !Main.tile[entity.Position.X, entity.Position.Y].IsActuated;

    private MagicNetwork(Player actor, Player owner, ModTileEntity access, ModTileEntity heart)
    {
        this.actor = actor;
        this.owner = owner;
        this.access = access;
        this.heart = heart;
        var code = heart.Mod.Code;
        securitySystem = code.GetType("MagicStorage.Common.Systems.SecuritySystem", true)!;
        netHelper = code.GetType("MagicStorage.NetHelper", true)!;
        assigned = code.GetType("MagicStorage.Components.TEStorageComponent", true)!
            .GetField("assignedNetwork", BindingFlags.Instance | BindingFlags.NonPublic)!;
        security = (int)assigned.GetValue(heart)!;
        units = Allowed() ? Units() : [];
    }

    internal static bool Select(Player actor, Player owner, Point? core, bool crafting, out MagicNetwork? network,
        out string message, bool list = false)
    {
        network = null;
        message = "[TPA] 未启用魔法存储（Magic Storage）模组。";
        if (!ModLoader.TryGetMod("MagicStorage", out var mod)) return false;
        if (mod.Version != new Version(0, 7, 0, 11))
        {
            message = $"[TPA] 未验证的魔法存储版本 {mod.Version}，当前仅支持 0.7.0.11。";
            return false;
        }
        var origin = actor.Center.ToTileCoordinates();
        var found = new List<(ModTileEntity Access, ModTileEntity Core)>();
        var labels = new List<string>();
        for (int x = origin.X - 24; x <= origin.X + 24; x++)
        for (int y = origin.Y - 12; y <= origin.Y + 12; y++)
        {
            if (!WorldGen.InWorld(x, y, 4) || !TileEntity.ByPosition.TryGetValue(new Point16(x, y), out var entity) ||
                entity is not ModTileEntity entry || entry.Mod != mod ||
                entry.Name is not ("TEStorageHeart" or "TEStorageAccess" or "TECraftingAccess") ||
                !Live(entry) || !WorldChest.VisibleAt(new(x, y), actor.position, actor)) continue;
            var center = Heart(entry);
            string kind = entry.Name switch { "TEStorageHeart" => "核心", "TECraftingAccess" => "制作", _ => "访问" };
            if (center == null || !Live(center)) { labels.Add($"{kind}({x},{y})未连接"); continue; }
            FacilityMemory.Current.ObserveAccess(new Point(x, y), $"{kind} · 核心 {center.Position.X} {center.Position.Y}");
            labels.Add($"{kind}({x},{y})→核心 {center.Position.X} {center.Position.Y}");
            if (core == null || center.Position.ToPoint() == core) found.Add((entry, center));
        }
        message = labels.Count == 0 ? "[TPA] 附近没有可见的魔法存储设施。" : "[TPA] " + string.Join("；", labels.Take(16));
        if (list) return true;
        if (found.Select(f => f.Core).Distinct().Count() != 1)
        {
            message = message.TrimEnd('。') + "。请用「核心 X Y」指定唯一网络。";
            return false;
        }
        var pair = found.OrderByDescending(p => crafting && p.Access.Name == "TECraftingAccess")
            .ThenBy(p => Vector2.DistanceSquared(actor.Center, p.Access.Position.ToWorldCoordinates())).First();
        var selected = new MagicNetwork(actor, owner, pair.Access, pair.Core);
        if (selected.Invalid() is string reason) { message = $"[TPA] {reason}。"; return false; }
        network = selected;
        return true;
    }

    private ModTileEntity[] Units() => ((IEnumerable<ModTileEntity>)heart.GetType().GetMethod("GetStorageUnits")!
        .Invoke(heart, null)!).ToArray();

    private bool Allowed()
    {
        var can = securitySystem.GetMethod("CanPlayerAccessImmediately")!;
        return Main.netMode == NetmodeID.Server && actor.active && !actor.dead && owner.active && !owner.dead &&
            ReferenceEquals(Main.player[actor.whoAmI], actor) && ReferenceEquals(Main.player[owner.whoAmI], owner) &&
            (int)assigned.GetValue(heart)! == security && (int)assigned.GetValue(access)! == security &&
            (bool)can.Invoke(null, [actor, security])! && (bool)can.Invoke(null, [owner, security])!;
    }

    internal string? Invalid()
    {
        if (!Live(access) || !Live(heart) || Heart(access) != heart) return "魔法存储设施或连接已变化";
        if (!actor.active || actor.dead || !owner.active || owner.dead) return "AI 或控制者未存活";
        if (!Allowed()) return "AI 或控制者没有该网络的原生访问权限";
        if ((bool)heart.GetType().GetMethod("AnyClientUsingThis")!.Invoke(heart, null)!) return "真人正在使用存储网络";
        if (units.Length == 0 || units.Any(u => u.Name != "TEStorageUnit" || !Live(u) ||
                (int)assigned.GetValue(u)! != security || Heart(u) != heart) ||
            units.Distinct().Count() != units.Length || !units.SequenceEqual(Units()))
            return "存储单元缺失、连接变化或含非普通单元";
        return null;
    }

    internal bool InReach => WorldChest.VisibleAt(Tile, actor.position, actor, true);
    internal bool IsNearby => WorldChest.DiscoveryArea(actor).Contains(Tile) && WorldChest.VisibleAt(Tile, actor.position, actor);
    internal void Reset()
    {
        route.Clear();
        feet = null;
        choice = 0;
        until = 0;
    }

    internal (bool Success, string Reason)? Approach(DemoPlayerSystem demo)
    {
        if (Invalid() is string error) return (false, error);
        if (InReach)
        {
            demo.Stop();
            Reset();
            if (actor.itemAnimation > 0 || actor.itemTime > 0 || demo.AttackInputActive) return null;
            return (true, "");
        }
        feet ??= WorldChest.StandingAt(Tile, actor).Distinct().OrderBy(p => Vector2.DistanceSquared(actor.Bottom, p)).ToArray();
        while (choice < feet.Length)
        {
            if (until == 0) until = Main.GameUpdateCount + 300;
            if (Main.GameUpdateCount < until && route.Advance(demo, actor, feet[choice], findDetour: true) == RouteProgress.Moving)
                return null;
            demo.Stop();
            route.Clear();
            choice++;
            until = 0;
        }
        return (false, "无法到达魔法存储访问点");
    }

    internal HashSet<int> Stations()
    {
        var result = new HashSet<int>();
        if (!Crafting || !InReach || Invalid() != null) return result;
        foreach (Item item in (List<Item>)access.GetType().GetField("stations")!.GetValue(access)!)
        {
            if (item.IsAir || item.createTile < TileID.Dirt) continue;
            result.Add(item.createTile);
            switch (item.createTile)
            {
                case TileID.AdamantiteForge: result.Add(TileID.Hellforge); result.Add(TileID.Furnaces); break;
                case TileID.Hellforge or TileID.GlassKiln: result.Add(TileID.Furnaces); break;
                case TileID.MythrilAnvil: result.Add(TileID.Anvils); break;
                case TileID.AlchemyTable: result.Add(TileID.Bottles); result.Add(TileID.Tables); break;
                case TileID.BewitchingTable or TileID.Tables2: result.Add(TileID.Tables); break;
            }
        }
        if (result.Contains(TileID.WorkBenches) || result.Contains(TileID.Tables)) result.Add(TileID.Chairs);
        if (StationItems.Any(i => i.ModItem?.FullName == "MagicStorage/BiomeGlobe"))
        {
            result.Add(TileID.Campfire);
            result.Add(TileID.DemonAltar);
        }
        result.Add(Main.tile[Tile.X, Tile.Y].TileType);
        return result;
    }

    private List<Item> StationItems => (List<Item>)access.GetType().GetField("stations")!.GetValue(access)!;

    internal static bool IsCampfire(Condition condition) =>
        ModLoader.TryGetMod("MagicStorage", out var mod) && mod.Version == new Version(0, 7, 0, 11) &&
        ReferenceEquals(condition, mod.Call("Get Campfire Condition"));

    internal bool Meets(Condition c)
    {
        if (!Crafting || !InReach || Invalid() != null) return false;
        var items = StationItems.Where(i => !i.IsAir).ToArray();
        bool globe = items.Any(i => i.ModItem?.FullName == "MagicStorage/BiomeGlobe");
        if (IsCampfire(c)) return globe;
        if (ReferenceEquals(c, Condition.InSnow)) return globe || items.Any(i => i.ModItem?.FullName == "MagicStorage/SnowBiomeEmulator");
        if (ReferenceEquals(c, Condition.InGraveyard)) return globe || items.Any(i => i.createTile == TileID.Tombstones);
        bool Source(bool[] flags) => items.Any(i => i.createTile >= TileID.Dirt && flags[i.createTile]);
        if (ReferenceEquals(c, Condition.NearWater)) return globe || Source(TileID.Sets.CountsAsWaterSource) ||
            items.Any(i => i.type is ItemID.WaterBucket or ItemID.BottomlessBucket);
        if (ReferenceEquals(c, Condition.NearLava)) return globe || Source(TileID.Sets.CountsAsLavaSource) ||
            items.Any(i => i.type is ItemID.LavaBucket or ItemID.BottomlessLavaBucket);
        if (ReferenceEquals(c, Condition.NearHoney)) return globe || Source(TileID.Sets.CountsAsHoneySource) ||
            items.Any(i => i.type is ItemID.HoneyBucket or ItemID.BottomlessHoneyBucket);
        return ReferenceEquals(c, Condition.NearShimmer) && Source(TileID.Sets.CountsAsShimmerSource);
    }

    private Item[] Items() => ((IEnumerable<Item>)heart.GetType().GetMethod("GetStoredItems")!.Invoke(heart, null)!).ToArray();

    // Native withdrawal selects a type/prefix and may combine across units. Refuse
    // ambiguous keys instead of accidentally taking favorites or merging mod state.
    internal Item[] Read(out int free)
    {
        if (!InReach || Invalid() != null) throw new InvalidOperationException("魔法存储访问已失效");
        int Number(ModTileEntity u, string key) => (int)u.GetType().GetProperty(key)!.GetValue(u)!;
        free = units.Where(u => !(bool)u.GetType().GetProperty("Inactive")!.GetValue(u)!)
            .Sum(u => Number(u, "Capacity") - Number(u, "NumItems"));
        return Items();
    }

    internal static IEnumerable<Item> Available(Item[] stock)
    {
        foreach (var group in stock.GroupBy(i => (i.type, i.prefix)))
        {
            var first = group.First();
            if (group.All(i => WorldChest.Available(i) && (i == first || WorldChest.SameSavedData(i, first))))
                foreach (var i in group) yield return i;
        }
    }

    private static long Total(Item[] items, Item key) =>
        items.Where(i => i.type == key.type && i.prefix == key.prefix).Sum(i => (long)i.stack);

    private void Refresh(int type)
    {
        // A display notification must never interrupt settlement of an observed native debit.
        try { netHelper.GetMethod("SendRefreshNetworkItems")!.Invoke(null, [heart.Position, false, new int[] { type }]); }
        catch (Exception ex) { heart.Mod.Logger.Warn($"[TPA] Network refresh failed for {Core} item {type}", ex); }
    }

    private readonly Queue<object> receipts = [];
    internal object[] Receipts => receipts.ToArray();
    private void Record(string action, Item item, long requested, long actual, bool anomalous)
    {
        if (receipts.Count == 64) receipts.Dequeue();
        receipts.Enqueue(new { action, item.type, item.prefix, requested, actual, anomalous, tick = Main.GameUpdateCount });
    }

    private bool Authorized(Func<bool> owns) => owns() && InReach && Invalid() == null;
    private static Item Portion(Item item, int quantity)
    {
        Item clone = item.Clone();
        clone.stack = quantity;
        return clone;
    }

    private Item Withdraw(Item wanted, Func<bool> owns)
    {
        var stock = Read(out _);
        long before = Total(stock, wanted);
        if (before < wanted.stack || stock.Where(i => i.type == wanted.type && i.prefix == wanted.prefix)
            .Any(i => !WorldChest.Available(i) || !WorldChest.SameSavedData(i, wanted)) || !Authorized(owns))
            throw new InvalidOperationException("材料或授权已改变");
        Item? result = null;
        Exception? failure = null;
        try
        {
            result = (Item)heart.GetType().GetMethod("TryWithdraw", [typeof(Item), typeof(bool), typeof(Player), typeof(bool)])!
                .Invoke(heart, [wanted.Clone(), true, actor, false])!;
        }
        catch (TargetInvocationException ex) { failure = ex; }
        long delta = before - Total(Items(), wanted);
        Record("withdraw", wanted, wanted.stack, delta, failure != null);
        if (delta < 0 || delta > wanted.stack || delta == 0 && failure != null)
            throw new InvalidOperationException("无法确认网络取出结果", failure);
        if (result != null && delta == result.stack && (result.IsAir || WorldChest.Equivalent(Portion(wanted, result.stack), result)))
            return result;
        // Single-threaded call, one prevalidated homogeneous key. Settle only
        // the measured debit if a native notification interrupted the return.
        if (delta > 0) return Portion(wanted, (int)delta);
        throw new InvalidOperationException("网络取出收据与实物不符");
    }

    internal string? Take(int type, int requested, Func<bool> owns, out int count)
    {
        count = 0;
        var stock = Read(out _);
        var match = Available(stock.Where(i => i.type == type).ToArray()).FirstOrDefault();
        if (match == null) return "无可用库存或同前缀物品含不同属性";
        int slot = Array.FindIndex(actor.inventory, 0, WorldChest.InventorySlots, i => i.IsAir);
        if (slot < 0) return "AI 普通背包需要空槽";
        int quantity = (int)Math.Min(requested, Math.Min(match.maxStack, Total(stock, match)));
        Item result = Withdraw(Portion(match, quantity), owns);
        if (result.IsAir) return "未取到物品";
        actor.inventory[slot] = result;
        count = result.stack;
        Refresh(type);
        return null;
    }

    internal string? Deposit(int slot, Item expected, int quantity, Func<bool> owns, out int count)
    {
        count = 0;
        Item source = actor.inventory[slot];
        if (!WorldChest.Available(source) || !WorldChest.Equivalent(expected, source) || quantity < 1 || quantity > source.stack)
            return "待存物品已改变";
        var stock = Read(out _);
        if (stock.Any(i => i.type == source.type && i.prefix == source.prefix &&
            (!WorldChest.Available(i) || !WorldChest.SameSavedData(i, source)))) return "同前缀项受保护或数据不一致";
        long before = Total(stock, source);
        Item input = Portion(source, quantity);
        if (!Authorized(owns)) return "提交前授权失效";
        try
        {
            heart.GetType().GetMethod("TryDeposit", [typeof(Item), typeof(Player)])!.Invoke(heart, [input, actor]);
        }
        finally
        {
            long delta = Total(Items(), source) - before;
            Record("deposit", expected, quantity, delta, quantity - input.stack != delta);
            if (delta > 0 && delta <= quantity)
            {
                count = (int)delta;
                source.stack -= count;
                if (source.stack == 0) actor.inventory[slot] = new Item();
                Refresh(expected.type);
            }
        }
        if (quantity - input.stack != count) throw new InvalidOperationException("网络存入余量与实际变化不符");
        return count == quantity ? null : "网络剩余容量不足";
    }
}
