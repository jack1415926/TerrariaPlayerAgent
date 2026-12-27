using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Terraria.DataStructures;
using Microsoft.Xna.Framework;
using Mono.Cecil.Cil;
using MonoMod.Cil;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace TerrariaPlayerAgent.Common;

// Use the engine's tool timing, tile reach, mining damage and drop rules.
public sealed class NativeMining : ModSystem
{
    internal int Ticks { get; private set; }
    private int targetX, targetY, sequence, initialType, itemType, pickPower, attempts;
    private string status = "idle", reason = "";
    private readonly List<object> events = new();
    private Player? miner;
    private Item? selectedTool;
    private Point? coverFor;
    private int currentType;
    private (Projectile Entity, int Identity)? toolProjectile;
    private bool chopping, inChopCall;
    private SurfaceMining? surfaceMining;
    internal string Result => status;
    internal string Reason => reason;
    internal static bool Active(Player player) =>
        (Main.netMode == NetmodeID.SinglePlayer &&
            ReferenceEquals(player, ModContent.GetInstance<DemoPlayerSystem>().Actor) &&
            ModContent.GetInstance<NativeMining>().Ticks > 0) || ActiveServerTool(player);

    internal static bool ActiveServerTool(Player player) =>
        Main.netMode == NetmodeID.Server && !player.dead && NativeCombat.IsAuthoritativeActor(player) &&
        ModContent.GetInstance<NativeMining>() is { Ticks: > 0 } mining && ReferenceEquals(mining.miner, player) &&
        ReferenceEquals(mining.selectedTool, player.HeldItem) && mining.itemType == player.HeldItem.type;

    internal static bool ActiveChop(Player player) => ActiveServerTool(player) &&
        ModContent.GetInstance<NativeMining>().chopping;

    internal static bool FinishingPickPose(Player player, Item item) =>
        player.itemAnimation > 0 && !item.channel && SupportedPickaxe(item) && NativeCombat.IsAuthoritativeActor(player) &&
        ModContent.GetInstance<NativeMining>() is { Ticks: 0 } mining &&
        ReferenceEquals(mining.miner, player) && ReferenceEquals(mining.selectedTool, item) &&
        ReferenceEquals(player.HeldItem, item) && mining.itemType == item.type;

    internal static Vector2? ToolAim(Player player, Item item)
    {
        if (!ChannelTool(item) || !ReferenceEquals(player.HeldItem, item) || !ActiveServerTool(player)) return null;
        var mining = ModContent.GetInstance<NativeMining>();
        return new Vector2(mining.targetX * 16 + 8, mining.targetY * 16 + 8);
    }

    internal static bool ValidateToolShot(Player player, Item item)
    {
        if (ToolAim(player, item) == null || !player.controlUseItem) return false;
        var mining = ModContent.GetInstance<NativeMining>();
        if (mining.LiveToolProjectile) return false;
        return mining.chopping ? mining.ValidateChop(player) : mining.ValidateSurfacePick(player);
    }

    private bool LiveToolProjectile => toolProjectile is { } shot && miner != null &&
        NativeCombat.IsAuthoritativeActor(miner) &&
        shot.Entity.whoAmI >= 0 && shot.Entity.whoAmI < Main.maxProjectiles &&
        ReferenceEquals(Main.projectile[shot.Entity.whoAmI], shot.Entity) &&
        shot.Entity.active && shot.Entity.identity == shot.Identity && shot.Entity.owner == miner.whoAmI;

    internal static bool IsToolProjectile(Projectile projectile)
    {
        if (projectile.aiStyle == ProjAIStyleID.Drill) return true; // Vanilla drills & chainsaws
        var mining = ModContent.GetInstance<NativeMining>();
        return mining?.toolProjectile is { } shot && ReferenceEquals(shot.Entity, projectile) &&
            shot.Identity == projectile.identity;
    }

    internal static void ObserveToolProjectile(IEntitySource source, Projectile projectile)
    {
        if (source is not EntitySource_ItemUse { Entity: Player player } use ||
            projectile.owner != player.whoAmI || projectile.type != use.Item.shoot ||
            ToolAim(player, use.Item) == null) return;
        var mining = ModContent.GetInstance<NativeMining>();
        mining.toolProjectile = (projectile, projectile.identity);
        NetMessage.SendData(MessageID.SyncProjectile, number: projectile.whoAmI);
    }

    public override void Load()
    {
        IL_Player.ItemCheck_Inner += EnterOwnerOnly;
        On_Player.ItemCheck_UseMiningTools += UseMiningTools;
        On_Player.ItemCheck_UseMiningTools_ActuallyUseMiningTool += UseTool;
        On_Player.PickTile += PickTile;
    }

    public override void Unload()
    {
        IL_Player.ItemCheck_Inner -= EnterOwnerOnly;
        On_Player.ItemCheck_UseMiningTools -= UseMiningTools;
        On_Player.ItemCheck_UseMiningTools_ActuallyUseMiningTool -= UseTool;
        On_Player.PickTile -= PickTile;
    }

    private static void EnterOwnerOnly(ILContext il)
    {
        var cursor = new ILCursor(il);
        if (!cursor.TryGotoNext(i => i.MatchCall<Player>("ItemCheck_OwnerOnlyCode")) ||
            !cursor.TryGotoPrev(MoveType.After, i => i.MatchLdsfld<Main>(nameof(Main.myPlayer))))
            throw new InvalidOperationException("TPA mining owner branch missing; recheck tML version.");
        cursor.Emit(OpCodes.Ldarg_0);
        cursor.EmitDelegate<Func<int, Player, int>>((owner, player) =>
            Active(player) || NativeSurvival.UsingGrowth(player) ? player.whoAmI : owner);
    }

    private static bool InBounds(int x, int y) => x > 0 && y > 0 && x < Main.maxTilesX - 1 && y < Main.maxTilesY - 1;

    private static T AtTarget<T>(int x, int y, Func<T> action)
    {
        int previousX = Player.tileTargetX, previousY = Player.tileTargetY;
        try
        {
            Player.tileTargetX = x;
            Player.tileTargetY = y;
            return action();
        }
        finally
        {
            Player.tileTargetX = previousX;
            Player.tileTargetY = previousY;
        }
    }

    internal static bool InRange(Player player, int x, int y) => InBounds(x, y) &&
        InItemRange(player, player.HeldItem, x, y);

    internal static bool InItemRange(Player player, Item item, int x, int y) =>
        AtTarget(x, y, () => player.IsTargetTileInItemRange(item));

    private static bool ChannelTool(Item item) => item.ModItem == null && item.channel &&
        item.shoot > ProjectileID.None && (ItemID.Sets.IsDrill[item.type] || ItemID.Sets.IsChainsaw[item.type]);

    private static bool SupportedTool(Item item) => !item.IsAir && item.useTime > 0 && item.useAnimation > 0 &&
        (item.shoot <= ProjectileID.None && !item.channel && item.useStyle == ItemUseStyleID.Swing || ChannelTool(item));

    internal static bool SupportedAxe(Item item) => item.axe > 0 && SupportedTool(item);

    internal static bool SupportedPickaxe(Item item) => item.pick > 0 && SupportedTool(item);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "GetPickaxeDamage")]
    private static extern int NativePickDamage(Player player, int x, int y, int power, int hitIndex, Tile tile);

    internal static int PickDamage(Player player, Item tool, int x, int y)
    {
        Tile tile = Main.tile[x, y];
        if (TileLoader.GetTile(tile.TileType) is { } modTile)
            return tool.pick >= modTile.MinPick ? Math.Max(1, (int)(tool.pick / Math.Max(0.01f, modTile.MineResist))) : 0;
        // Only the natural tile families and plants reach this query. Furniture branches can move the hit buffer.
        return NativePickDamage(player, x, y, tool.pick, 0, tile);
    }

    internal static bool IsForestTree(int x, int y) => ResourceTiles.TreeWood(x, y) == ItemID.Wood;

    internal static bool UsesAxe(int x, int y) => Main.tileAxe[Main.tile[x, y].TileType];

    internal static bool CanReachTree(Player player, int x, int y) => InRange(player, x, y) &&
        Collision.CanHitLine(player.position, player.width, player.height, new Vector2(x * 16 + 4, y * 16 + 4), 8, 8);

    internal static bool CanReachSurfaceTile(Player player, int x, int y)
    {
        return InRange(player, x, y) && CanSeeSurfaceTile(player, player.position, x, y);
    }

    internal static bool CanSeeSurfaceTile(Player player, Vector2 position, int x, int y)
    {
        // Test visibility beside an exposed face instead of inside the solid tile.
        if (SurfaceMining.OpenFace(Main.tile[x, y - 1]) && Collision.CanHitLine(position, player.width, player.height,
            new Vector2(x * 16 + 4, y * 16 - 8), 8, 8)) return true;
        // CanHitLine rejects grazing the solid side of the target itself.
        bool SideVisible(int px) => Collision.CanHit(position, player.width, player.height,
            new Vector2(px, y * 16 + 4), 8, 8);
        return (SurfaceMining.OpenFace(Main.tile[x - 1, y]) && SideVisible(x * 16 - 8)) ||
            (SurfaceMining.OpenFace(Main.tile[x + 1, y]) && SideVisible(x * 16 + 16)) ||
            (SurfaceMining.OpenFace(Main.tile[x, y + 1]) && Collision.CanHit(position, player.width, player.height,
                new Vector2(x * 16 + 4, y * 16 + 16), 8, 8));
    }

    internal bool StartChop(Player player, int x, int y)
    {
        if (Main.netMode != NetmodeID.Server || !NativeCombat.IsAuthoritativeActor(player) ||
            player.dead || player.noBuilding || !SupportedAxe(player.HeldItem) ||
            !IsForestTree(x, y) || !CanReachTree(player, x, y)) return false;
        Begin(player, x, y, 600, true);
        return true;
    }

    internal bool StartSurfacePick(Player player, int x, int y, SurfaceMining area) =>
        StartGather(player, x, y, area, null);

    internal bool StartGather(Player player, int x, int y, SurfaceMining area, Point? opening)
    {
        if (Main.netMode != NetmodeID.Server || !NativeCombat.IsAuthoritativeActor(player) ||
            player.dead || player.noBuilding ||
            !(opening is Point goal ? area.AllowsCover(new(x, y), goal) && !SupportsAnyPlayer(x, y) : area.Allows(x, y))) return false;
        bool axe = UsesAxe(x, y) || area.Tree;
        if (axe ? !SupportedAxe(player.HeldItem) : !SupportedPickaxe(player.HeldItem) ||
            PickDamage(player, player.HeldItem, x, y) <= 0) return false;
        if (area.Tree ? !CanReachTree(player, x, y) : !CanReachSurfaceTile(player, x, y)) return false;
        Begin(player, x, y, axe ? 600 : 480, axe);
        surfaceMining = area;
        coverFor = opening;
        return true;
    }

    internal bool Start(Player player, int x, int y, int ticks, out string message)
    {
        message = "Select a swing pickaxe first (pick > 0, no projectile).";
        if (player.HeldItem.pick <= 0 || player.HeldItem.shoot > ProjectileID.None) return false;
        message = "Target is outside the held tool's native range, or building is disabled.";
        if (!InRange(player, x, y) || player.noBuilding) return false;
        Tile tile = Main.tile[x, y];
        message = "Target has no active tile to mine.";
        if (!tile.HasTile || tile.IsActuated) return false;
        message = $"native_cannot_kill_tile: ({x},{y}) is protected by world rules; above={TileName(x, y - 1)}. Choose another candidate.";
        if (!WorldGen.CanKillTile(x, y)) return false;
        Begin(player, x, y, ticks, false);
        message = $"Mining tile ({x},{y}) with {player.HeldItem.Name} for at most {ticks / 60.0:F2} simulation seconds.";
        return true;
    }

    private void Begin(Player player, int x, int y, int ticks, bool chop)
    {
        ModContent.GetInstance<DemoPlayerSystem>().Stop();
        miner = player;
        chopping = chop;
        surfaceMining = null;
        coverFor = null;
        targetX = x;
        targetY = y;
        initialType = currentType = Main.tile[x, y].TileType;
        selectedTool = player.HeldItem;
        itemType = player.HeldItem.type;
        pickPower = player.HeldItem.pick;
        attempts = 0;
        events.Clear();
        sequence++;
        status = "active";
        reason = "";
        Ticks = ticks;
        player.releaseUseItem = true;
    }

    internal void Cancel()
    {
        if (Ticks > 0) Finish("cancelled", "input_cancelled");
    }

    internal void Reset()
    {
        Cancel();
        miner = null;
        chopping = inChopCall = false;
        surfaceMining = null;
        status = "idle";
        events.Clear();
    }

    public override void OnWorldUnload() => Reset();

    private void Finish(string outcome, string detail)
    {
        status = outcome;
        reason = detail;
        Ticks = 0;
        if (miner != null)
        {
            miner.controlUseItem = false;
            if (selectedTool is { channel: true }) miner.channel = false;
        }
        if (LiveToolProjectile && toolProjectile is { } shot)
        {
            shot.Entity.Kill();
            NetMessage.SendData(MessageID.KillProjectile, number: shot.Identity, number2: shot.Entity.owner);
        }
        toolProjectile = null;
        Mod.Logger.Info($"[TPA] MiningResult {System.Text.Json.JsonSerializer.Serialize(Snapshot())}");
    }

    internal void PrepareInput(Player player)
    {
        if (chopping && Ticks > 0 && ReferenceEquals(miner, player) && !ValidateChop(player)) return;
        if (!chopping && surfaceMining != null && Ticks > 0 && ReferenceEquals(miner, player) && !ValidateSurfacePick(player)) return;
        if (!Active(player)) return;
        if (!InRange(player, targetX, targetY) || player.noBuilding)
        { Finish("blocked", "out_of_range_or_building_disabled"); return; }
        if (!Main.tile[targetX, targetY].HasTile || Main.tile[targetX, targetY].IsActuated)
        { Finish("unconfirmed", "target_changed_outside_ai_pick_call"); return; }
        if (!WorldGen.CanKillTile(targetX, targetY))
        { Finish("blocked", "native_cannot_kill_tile"); return; }
        player.direction = targetX * 16 + 8 < player.Center.X ? -1 : 1;
        player.controlUseItem = true;
        if (player.itemAnimation == 0) player.releaseUseItem = true;
    }

    private bool ValidateChop(Player player)
    {
        if (ActiveChop(player) && SupportedAxe(player.HeldItem) && !player.noBuilding &&
            SameTile() && (surfaceMining?.Allows(targetX, targetY) ?? IsForestTree(targetX, targetY)) &&
            (surfaceMining is { Tree: false } ? CanReachSurfaceTile(player, targetX, targetY) :
                CanReachTree(player, targetX, targetY))) return true;
        Finish("blocked", "tree_tool_or_range_changed");
        return false;
    }

    private bool ValidateSurfacePick(Player player)
    {
        if (ActiveServerTool(player) && player.HeldItem.type == itemType && player.HeldItem.pick == pickPower &&
            SupportedPickaxe(player.HeldItem) && !player.noBuilding && SameTile() &&
            (coverFor is Point goal ? surfaceMining?.AllowsCover(new(targetX, targetY), goal) == true &&
                !SupportsAnyPlayer(targetX, targetY) :
                surfaceMining?.Allows(targetX, targetY) == true) &&
            CanReachSurfaceTile(player, targetX, targetY))
            return true;
        Finish("blocked", "mining_tile_tool_or_range_changed");
        return false;
    }

    // Opening a face must not remove the block under the AI or any nearby player.
    internal static bool SupportsAnyPlayer(int x, int y) => Main.player.Any(player =>
        player is { active: true, dead: false, ghost: false } && Math.Abs(player.Bottom.Y - y * 16) < 8 &&
        player.Right.X > x * 16 && player.Left.X < (x + 1) * 16);

    private bool SameTile() => Main.tile[targetX, targetY].HasTile && Main.tile[targetX, targetY].TileType == currentType;

    public override void PostUpdatePlayers()
    {
        if (Ticks > 0 && --Ticks == 0) Finish("unconfirmed", "time_limit_without_confirmed_break");
    }

    private static void UseMiningTools(On_Player.orig_ItemCheck_UseMiningTools orig, Player player, Item item)
    {
        if (!ReferenceEquals(player, ModContent.GetInstance<DemoPlayerSystem>().Actor))
        { orig(player, item); return; }
        if (!Active(player)) return;
        var mining = ModContent.GetInstance<NativeMining>();
        if (mining.chopping && !mining.ValidateChop(player)) return;
        if (!mining.chopping && mining.surfaceMining != null && !mining.ValidateSurfacePick(player)) return;
        AtTarget(mining.targetX, mining.targetY, () => { orig(player, item); return true; });
    }

    private static void UseTool(On_Player.orig_ItemCheck_UseMiningTools_ActuallyUseMiningTool orig,
        Player player, Item item, out bool canHitWalls, int x, int y)
    {
        var mining = ModContent.GetInstance<NativeMining>();
        if (!ActiveChop(player))
        {
            if (ActiveServerTool(player) && (x != mining.targetX || y != mining.targetY))
            {
                canHitWalls = false;
                return;
            }
            orig(player, item, out canHitWalls, x, y);
            return;
        }
        if (x != mining.targetX || y != mining.targetY || !mining.ValidateChop(player))
        {
            canHitWalls = false;
            return;
        }
        mining.inChopCall = true;
        try { orig(player, item, out canHitWalls, x, y); }
        finally { mining.inChopCall = false; }
        mining.attempts++;
        if (Main.tile[x, y].HasTile && Main.tile[x, y].TileType == mining.currentType) return;
        int left = Math.Max(0, x - 3), top = Math.Max(0, y - 32);
        NetMessage.SendTileSquare(-1, left, top, Math.Min(7, Main.maxTilesX - left),
            Math.Min(y + 3, Main.maxTilesY) - top);
        mining.Finish("broken", "native_axe_removed_trunk");
    }

    internal void ObserveDrop(Item item, Point source)
    {
        if (coverFor == null && (inChopCall || inSurfacePick && source.X == targetX && source.Y == targetY))
            ModContent.GetInstance<MultiplayerTasks>().ObserveWoodDrop(item, source);
    }

    private bool inSurfacePick;

    private static void PickTile(On_Player.orig_PickTile orig, Player player, int x, int y, int power)
    {
        var mining = ModContent.GetInstance<NativeMining>();
        if (Main.netMode == NetmodeID.Server && ActiveServerTool(player) &&
            (mining.surfaceMining == null || x != mining.targetX || y != mining.targetY)) return;
        bool tracked = !mining.chopping && Active(player) && x == mining.targetX && y == mining.targetY;
        bool hadTile = tracked && Main.tile[x, y].HasTile;
        int beforeType = tracked ? Main.tile[x, y].TileType : -1;
        bool canKillBefore = tracked && WorldGen.CanKillTile(x, y);
        bool serverPick = tracked && Main.netMode == NetmodeID.Server;
        if (serverPick && !mining.ValidateSurfacePick(player)) return;
        mining.inSurfacePick = serverPick;
        try { orig(player, x, y, power); }
        finally { mining.inSurfacePick = false; }
        if (!tracked) return;
        Tile after = Main.tile[x, y];
        mining.attempts++;
        if (mining.events.Count == 8) mining.events.RemoveAt(0);
        var entry = new { kind = "pick-tile", tick = Main.GameUpdateCount, actor = player.whoAmI,
            item = player.HeldItem.type, pickPower = power, x, y, hadTile, beforeType, canKillBefore,
            hasTileAfter = after.HasTile, typeAfter = after.HasTile ? (int)after.TileType : -1,
            broken = hadTile && !after.HasTile };
        mining.events.Add(entry);
        ModContent.GetInstance<NativeMining>().Mod.Logger.Info($"[TPA] Mining {System.Text.Json.JsonSerializer.Serialize(entry)}");
        if (after.HasTile) mining.currentType = after.TileType;
        if (entry.broken)
        {
            if (serverPick) NetMessage.SendTileSquare(-1, x, y, 3);
            mining.Finish("broken", "native_pick_removed_target");
        }
    }

    internal object? Snapshot() => status == "idle" ? null : new
    {
        sequence, status, reason, ticks = Ticks, x = targetX, y = targetY, initialType,
        item = itemType, pickPower, attempts, action = chopping ? "chop" : "pick",
        hasTileNow = InBounds(targetX, targetY) && Main.tile[targetX, targetY].HasTile,
        events = events.ToArray()
    };

    private static string TileName(int x, int y) => InBounds(x, y) && Main.tile[x, y].HasTile
        ? TileID.Search.GetName(Main.tile[x, y].TileType) : "none";

    internal static object Inspect(int x, int y)
    {
        if (!InBounds(x, y)) throw new ArgumentOutOfRangeException(nameof(x), "Tile outside world bounds.");
        Tile tile = Main.tile[x, y], above = Main.tile[x, y - 1];
        return new { x, y, hasTile = tile.HasTile, type = tile.TileType, name = TileName(x, y),
            canKill = WorldGen.CanKillTile(x, y),
            above = new { hasTile = above.HasTile, type = above.TileType, name = TileName(x, y - 1),
                isTreeTrunk = above.HasTile && TileID.Sets.IsATreeTrunk[above.TileType],
                frameX = above.TileFrameX, frameY = above.TileFrameY } };
    }

    internal static object[] Candidates(Player player)
    {
        int centerX = (int)(player.Center.X / 16), footY = (int)(player.Bottom.Y / 16);
        var tiles = new List<(int x, int y)>();
        for (int x = centerX - 6; x <= centerX + 6; x++)
            for (int y = footY - 3; y <= footY + 2; y++)
                if (InRange(player, x, y))
                {
                    Tile tile = Main.tile[x, y];
                    if (tile.HasTile && !tile.IsActuated && Main.tileSolid[tile.TileType] &&
                        !Main.tileSolidTop[tile.TileType] && !Main.tileAxe[tile.TileType] && !Main.tileHammer[tile.TileType] &&
                        WorldGen.CanKillTile(x, y))
                        tiles.Add((x, y));
                }
        return tiles.OrderBy(t => Math.Abs(t.x - centerX) + Math.Abs(t.y - footY)).Take(12)
            .Select(t => (object)new { t.x, t.y, type = Main.tile[t.x, t.y].TileType,
                name = TileID.Search.GetName(Main.tile[t.x, t.y].TileType), canKill = true }).ToArray();
    }
}
