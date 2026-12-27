using System;
using System.Collections.Generic;
using System.Reflection;
using Microsoft.Xna.Framework;
using Mono.Cecil.Cil;
using MonoMod.Cil;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace TerrariaPlayerAgent.Common;

// Native minecart and track topology helper. Uses genuine TrackHook (403), Minecart.GetOnTrack,
// Mount.SetMount / Dismount, and real TileID.MinecartTrack frames — no fake track physics or teleports.
internal sealed class NativeMinecart : ModSystem
{
    private static readonly MethodInfo LaunchMinecartHookMethod =
        typeof(Player).GetMethod("LaunchMinecartHook", BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new InvalidOperationException("TPA could not locate Player.LaunchMinecartHook.");
    public override void Load() => IL_Player.GrappleMovement += TrackHookOwner;
    public override void Unload() => IL_Player.GrappleMovement -= TrackHookOwner;

    private static void TrackHookOwner(ILContext il)
    {
        var cursor = new ILCursor(il);
        bool found = false;
        while (cursor.TryGotoNext(MoveType.After, i => i.MatchLdsfld<Main>(nameof(Main.myPlayer))))
        {
            found = true;
            cursor.Emit(OpCodes.Ldarg_0);
            cursor.EmitDelegate<Func<int, Player, int>>((owner, player) =>
                !player.dead && NativeCombat.IsAuthoritativeActor(player) && HasAuthoritativeTrackHook(player)
                    ? player.whoAmI : owner);
        }
        if (!found)
            throw new InvalidOperationException("TPA could not locate native GrappleMovement owner check.");
    }

    internal static bool HasAuthoritativeTrackHook(Player actor)
    {
        if (actor.grapCount <= 0) return false;
        for (int i = 0; i < actor.grapCount && i < actor.grappling.Length; i++)
        {
            int idx = actor.grappling[i];
            if (idx >= 0 && idx < Main.maxProjectiles && Main.projectile[idx] is { active: true, type: ProjectileID.TrackHook } p &&
                p.owner == actor.whoAmI)
                return true;
        }
        return false;
    }

    internal static bool IsRidingCart(Player actor) => actor is { dead: false } && actor.mount.Active && actor.mount.Cart;

    // Resolves the actual cart mount type the native game will mount (miscEquips[2] or built-in Wooden Minecart).
    internal static int ResolveCartMountType(Player actor)
    {
        Item equipped = actor.miscEquips[Player.miscSlotCart];
        if (!equipped.IsAir && equipped.mountType >= MountID.Rudolph &&
            equipped.mountType < MountID.Sets.Cart.Length && MountID.Sets.Cart[equipped.mountType] &&
            (!equipped.expertOnly || Main.expertMode) && (!equipped.masterOnly || Main.masterMode))
            return equipped.mountType;
        return MountID.MinecartWood;
    }

    internal static bool HasEquippedCart(Player actor)
    {
        Item equipped = actor.miscEquips[Player.miscSlotCart];
        return !equipped.IsAir && equipped.mountType >= MountID.Rudolph &&
            equipped.mountType < MountID.Sets.Cart.Length && MountID.Sets.Cart[equipped.mountType] &&
            (!equipped.expertOnly || Main.expertMode) && (!equipped.masterOnly || Main.masterMode);
    }

    internal static float CartRunSpeed(Player actor, int cartMountType)
    {
        if (Mount.mounts == null || cartMountType < 0 || cartMountType >= Mount.mounts.Length || Mount.mounts[cartMountType] is not { } data)
            return 10f;
        if (actor.UsingSuperCart && data.MinecartUpgradeRunSpeed > 0f)
            return data.MinecartUpgradeRunSpeed;
        return data.runSpeed > 0f ? data.runSpeed : 10f;
    }

    internal static float CartAcceleration(Player actor, int cartMountType)
    {
        if (Mount.mounts == null || cartMountType < 0 || cartMountType >= Mount.mounts.Length || Mount.mounts[cartMountType] is not { } data)
            return 0.1f;
        if (actor.UsingSuperCart && data.MinecartUpgradeAcceleration > 0f)
            return data.MinecartUpgradeAcceleration;
        return data.acceleration > 0f ? data.acceleration : 0.1f;
    }

    internal static int CartHeight(int cartMountType) => 42 + Math.Max(0, Mount.GetHeightBoost(cartMountType));

    internal static bool IsTrack(int x, int y)
    {
        if (!WorldGen.InWorld(x, y, 3)) return false;
        Tile tile = Main.tile[x, y];
        return tile.HasTile && !tile.IsActuated && tile.TileType == TileID.MinecartTrack;
    }

    internal static Vector2 TrackFeet(Point tile) => new(tile.X * 16 + 8, tile.Y * 16 + 16);

    internal static bool ClearCartBody(Player actor, Point trackTile, int cartMountType)
    {
        int height = CartHeight(cartMountType);
        Vector2 topLeft = new(trackTile.X * 16 + 8 - actor.width / 2f + 1, trackTile.Y * 16 + 16 - height);
        return !Collision.SolidCollision(topLeft, actor.width - 2, height - 2);
    }

    internal static bool CanBoardAt(Player actor, Vector2 feet, Point trackTile, int cartMountType)
    {
        if (!IsTrack(trackTile.X, trackTile.Y) || actor.dead || actor.frozen || actor.webbed ||
            actor.stoned || actor.tongued || actor.gravDir != 1)
            return false;
        if (!ClearCartBody(actor, trackTile, cartMountType)) return false;
        Vector2 trackCenter = trackTile.ToWorldCoordinates();
        Vector2 bodyCenter = feet - new Vector2(0, actor.height / 2f);
        if (Math.Abs(trackCenter.X - bodyCenter.X) > 72f || Math.Abs(trackCenter.Y - bodyCenter.Y) > 64f)
            return false;
        if (!Collision.CanHitLine(bodyCenter, 2, 2, trackCenter, 2, 2))
            return false;
        Vector2 probe = new(trackCenter.X - actor.width / 2f, trackCenter.Y - actor.height / 2f);
        return Minecart.GetOnTrack(trackTile.X, trackTile.Y, ref probe, actor.width, actor.height);
    }

    internal static IEnumerable<Point> FindBoardableTracks(Player actor, Vector2 feet, int cartMountType)
    {
        int cx = (int)(feet.X / 16);
        int cy = (int)((feet.Y - actor.height / 2f) / 16);
        for (int dx = -4; dx <= 4; dx++)
        for (int dy = -3; dy <= 3; dy++)
        {
            var pt = new Point(cx + dx, cy + dy);
            if (CanBoardAt(actor, feet, pt, cartMountType))
                yield return pt;
        }
    }

    // Terraria 1.4.4.9 / tML 2026.10.3.1. The native frame tables encode
    // -1 = closed, 0/1/2 = up/level/down. A junction must match both sides
    // of the requested path on the same frame. Missing tables fail verification.
    internal static bool VerifyTrackFrames(IReadOnlyList<(int X, int Y)> path, out string detail)
    {
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Static;
        if (typeof(Minecart).GetField("_leftSideConnection", flags)?.GetValue(null) is not int[] left ||
            typeof(Minecart).GetField("_rightSideConnection", flags)?.GetValue(null) is not int[] right)
        { detail = "无法读取当前版本的轨道连接表"; return false; }

        for (int i = 0; i < path.Count; i++)
        {
            var (x, y) = path[i];
            Tile tile = Main.tile[x, y];
            bool Connects(int frame, int neighbor)
            {
                if (neighbor < 0 || neighbor >= path.Count) return true;
                var (nx, ny) = path[neighbor];
                int[] side = nx < x ? left : right;
                return Math.Abs(nx - x) == 1 && Math.Abs(ny - y) <= 1 &&
                    frame >= 0 && frame < side.Length && side[frame] == 1 + ny - y;
            }
            bool Matches(int frame) => Connects(frame, i - 1) && Connects(frame, i + 1);
            if (!Matches(tile.TileFrameX) && !Matches(tile.TileFrameY))
            { detail = $"({x},{y}) 的轨道帧未连接指定线路"; return false; }
        }
        detail = $"已核对指定线路全部 {path.Count} 格的轨道连接和净空";
        return true;
    }

    internal static bool TryNextTrack(Player actor, Point current, int direction, int preferredDy, int cartMountType,
        out Point next, out int chosenDy, out bool isJunction)
    {
        next = current;
        chosenDy = 0;
        isJunction = false;
        if (direction == 0 || !IsTrack(current.X, current.Y)) return false;

        Tile curTile = Main.tile[current.X, current.Y];
        int front = curTile.TileFrameX;
        int back = curTile.TileFrameY;
        isJunction = back >= 0;

        // Check bumper blocking exit in this direction.
        if ((Minecart.DrawBumper(front) || Minecart.DrawBouncyBumper(front)) && !IsTrack(current.X + direction, current.Y) &&
            !IsTrack(current.X + direction, current.Y - 1) && !IsTrack(current.X + direction, current.Y + 1))
            return false;

        Span<int> order = preferredDy < 0 ? stackalloc int[] { -1, 0, 1 } :
            preferredDy > 0 ? stackalloc int[] { 1, 0, -1 } :
            stackalloc int[] { 0, -1, 1 };

        foreach (int dy in order)
        {
            var candidate = new Point(current.X + direction, current.Y + dy);
            if (!IsTrack(candidate.X, candidate.Y)) continue;
            if (!ClearCartBody(actor, candidate, cartMountType)) continue;
            next = candidate;
            chosenDy = dy;
            return true;
        }
        return false;
    }

    internal readonly record struct TrackSegment(Point EndTile, int Length, bool HitEnd, int SteeringVertical);

    // Traces along real connected track tiles from start in direction up to maxTiles.
    internal static TrackSegment? TraceTrack(Player actor, Point start, int direction, int maxTiles,
        int preferredDy, int cartMountType)
    {
        if (direction == 0 || !IsTrack(start.X, start.Y)) return null;
        Point cur = start;
        int steps = 0;
        bool hitEnd = false;
        int verticalHint = 0;
        for (int i = 0; i < maxTiles; i++)
        {
            if (!TryNextTrack(actor, cur, direction, preferredDy, cartMountType, out Point next, out int dy, out bool junction))
            {
                hitEnd = true;
                break;
            }
            if (junction && dy != 0) verticalHint = dy;
            cur = next;
            steps++;
        }
        return steps > 0 ? new TrackSegment(cur, steps, hitEnd, verticalHint) : null;
    }

    internal static bool HasTrackContinuation(Player actor, Point tile, int direction, int cartMountType) =>
        TryNextTrack(actor, tile, direction, 0, cartMountType, out _, out _, out _);

    internal static Point? FindNearestTrackTile(Vector2 feet)
    {
        int cx = (int)(feet.X / 16);
        int cy = (int)(feet.Y / 16);
        Point? best = null;
        float bestDist = float.MaxValue;
        for (int dx = -1; dx <= 1; dx++)
        for (int dy = -2; dy <= 1; dy++)
        {
            int x = cx + dx, y = cy + dy;
            if (!IsTrack(x, y)) continue;
            float d = Vector2.DistanceSquared(feet, TrackFeet(new Point(x, y)));
            if (d < bestDist)
            {
                bestDist = d;
                best = new Point(x, y);
            }
        }
        return best;
    }

    internal static bool CanDismountTo(Player actor, Point trackTile, Vector2 groundFeet)
    {
        Vector2 origin = TrackFeet(trackTile);
        float dx = Math.Abs(groundFeet.X - origin.X);
        float dy = groundFeet.Y - origin.Y;
        if (dx > 40f || dy < -16f || dy > 80f) return false;
        return TerrainRoute.Standable(actor, groundFeet) &&
            LocalTerrain.AllowsDryFall(actor, origin, groundFeet) &&
            !Collision.SolidCollision(groundFeet - new Vector2(actor.width / 2f - 1, actor.height),
                actor.width - 2, actor.height - 1);
    }

    internal static bool HasRestrictedNpcAheadOnTrack(Player actor, int direction, float lookAhead,
        bool forbidAllDamage, int? protectedNpc)
    {
        if (direction == 0) return false;
        float x = direction > 0 ? actor.position.X : actor.position.X - lookAhead;
        var box = new Rectangle((int)(x - 8), (int)(actor.position.Y - 16),
            (int)(actor.width + lookAhead + 16), actor.height + 32);
        for (int i = 0; i < Main.maxNPCs; i++)
        {
            NPC npc = Main.npc[i];
            if (npc == null || !npc.active || npc.dontTakeDamage || npc.friendly || npc.life <= 0) continue;
            if (!forbidAllDamage && protectedNpc.HasValue && npc.netID != protectedNpc.Value &&
                !(protectedNpc.Value == NPCID.TargetDummy && npc.type == NPCID.TargetDummy))
                continue;
            if (box.Intersects(npc.getRect())) return true;
        }
        return false;
    }

    // Mounts the authoritative actor onto a verified track tile using native LaunchMinecartHook,
    // or if TrackHook already attached/snap is immediate, lets native Minecart.GetOnTrack + SetMount engage.
    internal static bool TryTriggerNativeBoard(Player actor, Point trackTile, int direction)
    {
        if (!IsTrack(trackTile.X, trackTile.Y) || actor.dead || actor.mount.Active && actor.mount.Cart)
            return false;
        actor.direction = direction != 0 ? direction : (trackTile.X * 16 + 8 >= actor.Center.X ? 1 : -1);
        actor.minecartLeft = actor.direction < 0;
        LaunchMinecartHookMethod.Invoke(actor, [trackTile.X, trackTile.Y]);
        return true;
    }

    internal static void DismountCleanly(Player actor)
    {
        if (actor.mount.Active && actor.mount.Cart)
            actor.mount.Dismount(actor);
    }
}
