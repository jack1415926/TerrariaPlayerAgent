using System;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace TerrariaPlayerAgent.Common;

internal static class LocalTerrain
{
    internal static string PlayerLiquid(Player player) => player.shimmerWet ? "shimmer" : player.lavaWet ? "lava" :
        player.honeyWet ? "honey" : player.wet ? "water" : "dry";

    internal static string? UnsupportedGroundMovement(Player player) => player.gravDir != 1 ? "inverted_gravity" :
        player.mount.Active ? "mounted" : player.grapCount > 0 ? "grappling" : PlayerLiquid(player) != "dry" ? "liquid_movement" : null;

    internal static bool Grounded(Player player) =>
        player.gravDir == 1 && player.velocity.Y == 0 && HasSupport(player.Bottom, player.width) &&
        GroundContact(player, player.position, player.controlDown);

    internal static bool GroundContact(Player player, Vector2 topLeft, bool drop = false)
    {
        // Native collision queries write global flags. Leave those as the live
        // update set them, including when a planning query probes another tile.
        var flags = (Collision.up, Collision.down, Collision.stair, Collision.stairFall, Collision.sloping);
        try
        {
            Vector2 fall = Collision.TileCollision(topLeft, Vector2.UnitY, player.width, player.height, drop, drop);
            if (fall.Y == 0) return true;
            Vector4 slope = Collision.SlopeCollision(topLeft + fall, fall, player.width, player.height,
                player.gravity, drop || player.stairFall);
            return slope.Y == topLeft.Y && slope.W == 0;
        }
        finally
        {
            (Collision.up, Collision.down, Collision.stair, Collision.stairFall, Collision.sloping) = flags;
        }
    }

    internal static bool HasSupport(Vector2 feet, int width) =>
        Collision.SolidCollision(feet - new Vector2(width / 2f, 0), width, 2, true);

    internal static bool HeadClear(Player player) => !Collision.SolidCollision(
        player.position - new Vector2(0, 16), player.width, player.height + 16);

    internal static Vector2 GroundNear(Vector2 feet)
    {
        for (int down = 0; down <= 96; down += 4)
        {
            var ground = feet + new Vector2(0, down);
            if (WorldGen.InWorld((int)(ground.X / 16), (int)(ground.Y / 16), 2) &&
                Collision.SolidCollision(new Vector2(ground.X - 2, ground.Y), 4, 2, true)) return ground;
        }
        return feet;
    }

    internal static bool Blocked(Player player, int direction, int distance = 16) => Collision.SolidCollision(
        player.position + new Vector2(direction * distance, 0), player.width, player.height);

    internal static int RecoveryPress(Player player, int direction, NativeMotion? motion = null) =>
        RecoveryPress(player, direction, Blocked(player, direction), HeadClear(player), motion);

    private static int RecoveryPress(Player player, int direction, bool blocked, bool headClear, NativeMotion? motion = null)
    {
        if (!blocked || !headClear) return 0;
        Vector2 ahead = player.position + new Vector2(direction * 16, 0);
        // This is a bounded recovery probe for raw horizontal input. Route edges
        // carry their own takeoff and landing expectations.
        for (int rise = 16; rise <= 192; rise += 16)
        {
            if (motion is { CanPredictJump: true } sample ? !sample.JumpFits(rise, sample.MaximumPress) : rise > 80)
                break;
            if (!Collision.SolidCollision(ahead - new Vector2(0, rise), player.width, player.height) &&
                !Collision.SolidCollision(player.position - new Vector2(0, rise), player.width, player.height + rise))
                return motion is { CanPredictJump: true } measured ? measured.PressForRise(rise) : 18;
        }
        return 0;
    }

    internal static bool IsPlatform(Player player, Vector2 feet)
    {
        int x = (int)(feet.X / 16), y = (int)((feet.Y + 2) / 16);
        if (!WorldGen.InWorld(x, y, 2)) return false;
        Tile tile = Main.tile[x, y];
        return tile.HasTile && !tile.IsActuated && Main.tileSolid[tile.TileType] && Main.tileSolidTop[tile.TileType] &&
            HasSupport(feet, player.width - 2);
    }

    internal static bool TryLandingBelow(Player player, Vector2 from, float limitY, bool throughPlatform, out Vector2 landing)
    {
        landing = from;
        return ScanLandingBelow(player, from, limitY, throughPlatform, ref landing, int.MaxValue) == FallScan.Landed;
    }

    internal enum FallScan { Landed, Blocked, Pending }

    internal static FallScan ScanLandingBelow(Player player, Vector2 from, float limitY, bool throughPlatform,
        ref Vector2 landing, int probes)
    {
        if (throughPlatform && !IsPlatform(player, from)) return FallScan.Blocked;
        limitY = Math.Min(limitY, (Main.maxTilesY - 3) * 16);
        Vector2 topLeft = landing - new Vector2(player.width / 2f, player.height);
        var flags = (Collision.up, Collision.down, Collision.stair, Collision.stairFall, Collision.sloping);
        try
        {
            while (landing.Y < limitY && probes-- > 0)
            {
                float requested = Math.Min(8, limitY - landing.Y);
                // Ignore only the takeoff platform. Subsequent platforms are landings.
                bool down = throughPlatform && landing.Y <= from.Y;
                if (HasLiquid(topLeft, player.width, player.height + (int)Math.Ceiling(requested))) return FallScan.Blocked;
                Vector2 travel = Collision.TileCollision(topLeft, new Vector2(0, requested), player.width, player.height,
                    down, down);
                landing.Y += travel.Y;
                if (travel.Y < requested)
                    return landing.Y > from.Y && TerrainRoute.Standable(player, landing) ? FallScan.Landed : FallScan.Blocked;
                topLeft.Y += travel.Y;
            }
            if (landing.Y < limitY) return FallScan.Pending;
            return TerrainRoute.Standable(player, landing) ? FallScan.Landed : FallScan.Blocked;
        }
        finally
        {
            (Collision.up, Collision.down, Collision.stair, Collision.stairFall, Collision.sloping) = flags;
        }
    }

    private static bool HasLiquid(Vector2 topLeft, int width, int height)
    {
        int left = (int)(topLeft.X / 16), right = (int)((topLeft.X + width - 1) / 16);
        int top = (int)(topLeft.Y / 16), bottom = (int)((topLeft.Y + height - 1) / 16);
        if (!WorldGen.InWorld(left, top, 1) || !WorldGen.InWorld(right, bottom, 1)) return true;
        for (int x = left; x <= right; x++)
            for (int y = top; y <= bottom; y++)
                if (Main.tile[x, y].LiquidAmount != 0) return true;
        return false;
    }

    internal static bool AllowsDryFall(Player player, Vector2 from, Vector2 landing)
    {
        if (!player.stoned && (player.noFallDmg || player.equippedWings != null || player.slowFall ||
            player.mount.Active && (player.mount.CanFly() || player.mount.CanHover() ||
                Mount.mounts != null && player.mount.Type >= MountID.Rudolph && player.mount.Type < Mount.mounts.Length &&
                Mount.mounts[player.mount.Type] is { fallDamage: <= 0f })))
            return true;
        // Player.Update measures tiles from the top of the body and adds extraFall
        // to the native threshold. Default navigation avoids predicted damage.
        int start = (int)((from.Y - player.height) / 16);
        int end = (int)((landing.Y - player.height) / 16);
        return end - start <= (player.stoned ? 2 : 25 + player.extraFall);
    }

    internal static object Observe(Player player)
    {
        int centerX = (int)(player.Center.X / 16), footY = (int)(player.Bottom.Y / 16);
        int originX = centerX - 8, originY = footY - 6;
        bool headClear = HeadClear(player);
        var rows = new string[11];
        for (int row = 0; row < rows.Length; row++)
        {
            var cells = new char[17];
            for (int column = 0; column < cells.Length; column++)
            {
                int x = originX + column, y = originY + row;
                char symbol = '?';
                if (x >= 0 && y >= 0 && x < Main.maxTilesX && y < Main.maxTilesY)
                {
                    Tile tile = Main.tile[x, y];
                    symbol = tile.LiquidAmount == 0 ? '.' : tile.LiquidType switch
                    {
                        LiquidID.Water => '~', LiquidID.Lava => 'L', LiquidID.Honey => 'H', LiquidID.Shimmer => 'S',
                        _ => '~'
                    };
                    if (tile.HasTile && !tile.IsActuated)
                    {
                        if (Main.tileSolidTop[tile.TileType]) symbol = '=';
                        else if (Main.tileSolid[tile.TileType])
                            symbol = tile.IsHalfBlock ? '_' : (byte)tile.Slope != 0 ? '/' : '#';
                    }
                }
                cells[column] = symbol;
            }
            rows[row] = new string(cells);
        }
        object Side(int direction)
        {
            bool blocked = Blocked(player, direction);
            return new
            {
                blocked,
                jumpClearance = RecoveryPress(player, direction, blocked, headClear) > 0,
                groundWithin4Tiles = Collision.SolidCollision(new Vector2(
                    player.position.X + direction * 32, player.Bottom.Y), player.width, 64, true)
            };
        }
        return new
        {
            grounded = Grounded(player), headClear,
            left = Side(-1), right = Side(1),
            originTileX = originX, originTileY = originY, actorTileX = centerX, actorFootTileY = footY,
            tileSize = 16, legend = ". air/nonblocking, # solid, / slope, _ half-block, = platform, ~ water, L lava, H honey, S shimmer, ? outside world",
            rows
        };
    }
}
