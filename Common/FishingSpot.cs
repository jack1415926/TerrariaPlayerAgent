using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace TerrariaPlayerAgent.Common;

// Bounded local fishing-spot finder using Terraria's native Projectile.GetFishingPondState,
// native water-quality / atmosphere thresholds, standable shore positions, and clear cast sightlines.
internal static class FishingSpot
{
    internal const int ScanRadiusX = 32;
    internal const int ScanRadiusY = 18;
    internal const int MinimumNativeWaterTiles = 75;

    internal enum LiquidKind
    {
        Water,
        Honey,
        Lava,
        Shimmer
    }

    internal sealed record Candidate(
        Point SurfaceTile,
        Vector2 CastTarget,
        Vector2 StandFeet,
        LiquidKind Liquid,
        int EffectiveTiles,
        int WaterNeeded,
        float WaterQuality,
        int ChumCount,
        float DistanceToAnchorSq);

    private delegate void GetFishingPondStateDelegate(int x, int y, out bool lava, out bool honey, out int numWaters, out int chumCount);

    private static readonly GetFishingPondStateDelegate? NativePondState = CreatePondStateDelegate();

    private static GetFishingPondStateDelegate? CreatePondStateDelegate()
    {
        MethodInfo? method = typeof(Projectile).GetMethod("GetFishingPondState",
            BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        return method != null ? (GetFishingPondStateDelegate)Delegate.CreateDelegate(typeof(GetFishingPondStateDelegate), method) : null;
    }

    internal static void QueryNativePondState(int tileX, int tileY, out bool lava, out bool honey, out int numWaters, out int chumCount)
    {
        if (NativePondState != null && Main.instance?.ChumBucketProjectileHelper != null)
        {
            NativePondState(tileX, tileY, out lava, out honey, out numWaters, out chumCount);
            return;
        }
        // Fallback mirroring Terraria.Projectile.GetFishingPondState if reflection is unavailable.
        lava = honey = false;
        numWaters = chumCount = 0;
        if (!WorldGen.InWorld(tileX, tileY, 10)) return;
        int minX = tileX, maxX = tileX;
        while (minX > 10 && Main.tile[minX, tileY].LiquidAmount > 0 && !WorldGen.SolidTile(minX, tileY)) minX--;
        while (maxX < Main.maxTilesX - 10 && Main.tile[maxX, tileY].LiquidAmount > 0 && !WorldGen.SolidTile(maxX, tileY)) maxX++;
        for (int x = minX; x <= maxX; x++)
        {
            int y = tileY;
            while (y < Main.maxTilesY - 10 && Main.tile[x, y].LiquidAmount > 0 && !WorldGen.SolidTile(x, y))
            {
                numWaters++;
                y++;
                if (Main.tile[x, y].LiquidType == LiquidID.Lava) lava = true;
                else if (Main.tile[x, y].LiquidType == LiquidID.Honey) honey = true;
            }
        }
        if (honey) numWaters = (int)(numWaters * 1.5);
    }

    // Exact native atmosphere-adjusted full-quality pond size formula from Projectile.FishingCheck (IL_0278..IL_0315).
    internal static int ComputeWaterNeeded(int surfaceTileY)
    {
        float worldScale = Main.maxTilesX / 4200f;
        worldScale *= worldScale;
        double surface = Main.worldSurface > 0 ? Main.worldSurface : 100.0;
        float atmo = (float)((surfaceTileY - (60f + 10f * worldScale)) / (surface / 6.0));
        atmo = Math.Clamp(atmo, 0.25f, 1f);
        return Math.Max(MinimumNativeWaterTiles, (int)(300f * atmo));
    }

    internal static string DescribeLiquid(LiquidKind kind) => kind switch
    {
        LiquidKind.Honey => "蜂蜜",
        LiquidKind.Lava => "岩浆",
        LiquidKind.Shimmer => "微光",
        _ => "水"
    };

    internal static Candidate[] FindCandidates(
        Player actor,
        Point anchorTile,
        Rectangle? boundedArea,
        FishingInspector.FishingProfile profile,
        HashSet<Point>? excludedSurfaceTiles = null,
        int maxCandidates = 16,
        LiquidKind? preferredLiquid = null)
    {
        int minX, maxX, minY, maxY;
        if (boundedArea is { } area)
        {
            minX = Math.Max(10, area.Left - 2);
            maxX = Math.Min(Main.maxTilesX - 11, area.Right + 2);
            minY = Math.Max(10, area.Top - 2);
            maxY = Math.Min(Main.maxTilesY - 11, area.Bottom + 2);
        }
        else
        {
            minX = Math.Max(10, anchorTile.X - ScanRadiusX);
            maxX = Math.Min(Main.maxTilesX - 11, anchorTile.X + ScanRadiusX);
            minY = Math.Max(10, anchorTile.Y - ScanRadiusY);
            maxY = Math.Min(Main.maxTilesY - 11, anchorTile.Y + ScanRadiusY);
        }

        Vector2 anchorWorld = new(anchorTile.X * 16f + 8f, anchorTile.Y * 16f + 8f);
        var pondCache = new Dictionary<long, (LiquidKind Liquid, int EffectiveTiles, int WaterNeeded, float Quality, int Chum)>();
        var results = new List<Candidate>();

        // Scan local surface liquid tiles (sampling every tile vertically, every 2 tiles horizontally for speed,
        // and always including the anchor column itself).
        for (int y = minY; y <= maxY; y++)
        {
            for (int x = minX; x <= maxX; x++)
            {
                if (!IsLiquidSurfaceTile(x, y, out LiquidKind liquid)) continue;
                var surface = new Point(x, y);
                if (excludedSurfaceTiles != null && excludedSurfaceTiles.Contains(surface)) continue;

                // Shimmer inflicts Shimmering debuff and produces no fish in vanilla.
                if (liquid == LiquidKind.Shimmer) continue;
                if (liquid == LiquidKind.Lava && !profile.CanFishInLava) continue;
                if (preferredLiquid.HasValue && liquid != preferredLiquid.Value) continue;

                // Ensure at least 2 tiles of open air above the liquid surface so the bobber can drop cleanly.
                if (WorldGen.SolidTile(x, y - 1) || WorldGen.SolidTile(x, y - 2)) continue;

                // Deduplicate pond queries along the same horizontal liquid row to keep scanning fast.
                long pondKey = ((long)y << 20) ^ (x / 3);
                if (!pondCache.TryGetValue(pondKey, out var pond))
                {
                    QueryNativePondState(x, y, out bool inLava, out bool inHoney, out int numWaters, out int chums);
                    LiquidKind detected = inLava ? LiquidKind.Lava : inHoney ? LiquidKind.Honey : liquid;
                    int needed = ComputeWaterNeeded(y);
                    float quality = needed > 0 ? Math.Min(1f, numWaters / (float)needed) : 0f;
                    pond = (detected, numWaters, needed, quality, chums);
                    pondCache[pondKey] = pond;
                }

                if (pond.Liquid == LiquidKind.Lava && !profile.CanFishInLava) continue;
                if (pond.EffectiveTiles < MinimumNativeWaterTiles) continue;

                Vector2 castTarget = new(x * 16f + 8f, y * 16f + 4f);
                if (!TryFindStandPosition(actor, surface, castTarget, out Vector2 standFeet))
                    continue;

                float distAnchorSq = Vector2.DistanceSquared(castTarget, anchorWorld);
                results.Add(new Candidate(surface, castTarget, standFeet, pond.Liquid,
                    pond.EffectiveTiles, pond.WaterNeeded, pond.Quality, pond.Chum, distAnchorSq));
            }
        }

        // Group closely adjacent surface points so we return distinct spots/shores first.
        return results
            .OrderByDescending(c => c.WaterQuality >= 0.99f)
            .ThenByDescending(c => (int)(c.WaterQuality * 10))
            .ThenBy(c => c.DistanceToAnchorSq)
            .ThenBy(c => Vector2.DistanceSquared(actor.Bottom, c.StandFeet))
            .GroupBy(c => (c.SurfaceTile.X / 3, c.SurfaceTile.Y / 2))
            .Select(g => g.First())
            .Take(maxCandidates)
            .ToArray();
    }

    internal static string ExplainNoSpot(Player actor, Point anchorTile, Rectangle? boundedArea, FishingInspector.FishingProfile profile)
    {
        int minX = boundedArea is { } a ? Math.Max(10, a.Left - 2) : Math.Max(10, anchorTile.X - ScanRadiusX);
        int maxX = boundedArea is { } b ? Math.Min(Main.maxTilesX - 11, b.Right + 2) : Math.Min(Main.maxTilesX - 11, anchorTile.X + ScanRadiusX);
        int minY = boundedArea is { } c ? Math.Max(10, c.Top - 2) : Math.Max(10, anchorTile.Y - ScanRadiusY);
        int maxY = boundedArea is { } d ? Math.Min(Main.maxTilesY - 11, d.Bottom + 2) : Math.Min(Main.maxTilesY - 11, anchorTile.Y + ScanRadiusY);

        bool sawAnyLiquid = false;
        bool sawSmallPond = false;
        int largestPond = 0;
        bool sawLavaOnly = false;
        bool sawShimmerOnly = false;
        bool sawNoStand = false;

        for (int y = minY; y <= maxY; y++)
        for (int x = minX; x <= maxX; x++)
        {
            if (!IsLiquidSurfaceTile(x, y, out LiquidKind liquid)) continue;
            sawAnyLiquid = true;
            if (liquid == LiquidKind.Shimmer) { sawShimmerOnly = true; continue; }
            QueryNativePondState(x, y, out bool inLava, out bool inHoney, out int numWaters, out _);
            if (numWaters > largestPond) largestPond = numWaters;
            if (inLava || liquid == LiquidKind.Lava)
            {
                if (!profile.CanFishInLava) { sawLavaOnly = true; continue; }
            }
            if (numWaters < MinimumNativeWaterTiles) { sawSmallPond = true; continue; }
            if (!TryFindStandPosition(actor, new Point(x, y), new Vector2(x * 16f + 8f, y * 16f + 4f), out _))
                sawNoStand = true;
        }

        if (!sawAnyLiquid)
            return "附近已观察范围内没有发现可用水体";
        if (sawLavaOnly && largestPond >= MinimumNativeWaterTiles)
            return "附近仅发现岩浆池，但当前缺少岩浆钓鱼条件（防熔岩钓钩、熔线钓竿或熔岩鱼饵）";
        if (sawShimmerOnly && largestPond == 0)
            return "附近仅发现微光液体，原版机制无法在微光中钓取鱼类";
        if (sawSmallPond && largestPond < MinimumNativeWaterTiles)
            return $"附近水体过小（原生有效水格仅 {largestPond}，至少需要 {MinimumNativeWaterTiles} 格）";
        if (sawNoStand)
            return "附近水体缺少合法、可站立且视线无遮挡的抛竿站位";
        return "附近没有找到满足原生条件的合法钓鱼点";
    }

    internal static bool IsLiquidSurfaceTile(int x, int y, out LiquidKind kind)
    {
        kind = LiquidKind.Water;
        if (!WorldGen.InWorld(x, y, 4)) return false;
        Tile tile = Main.tile[x, y];
        if (tile.LiquidAmount == 0 || WorldGen.SolidTile(x, y)) return false;
        Tile above = Main.tile[x, y - 1];
        if (above.LiquidAmount > 0 || WorldGen.SolidTile(x, y - 1)) return false;

        kind = tile.LiquidType switch
        {
            LiquidID.Lava => LiquidKind.Lava,
            LiquidID.Honey => LiquidKind.Honey,
            LiquidID.Shimmer => LiquidKind.Shimmer,
            _ => LiquidKind.Water
        };
        return true;
    }

    internal static bool CanCastFrom(Player actor, Vector2 standFeet, Vector2 castTarget)
    {
        Vector2 standCenter = standFeet - new Vector2(0f, actor.height * 0.5f);
        float dist = Vector2.Distance(standCenter, castTarget);
        if (dist < 24f || dist > 300f) return false;
        // Bobber travels along an arc; verify clear line of sight from casting hand to just above the liquid surface.
        Vector2 waterAirTarget = castTarget - new Vector2(0f, 12f);
        return Collision.CanHitLine(standCenter - new Vector2(4f, 4f), 8, 8, waterAirTarget - new Vector2(4f, 4f), 8, 8);
    }

    private static bool TryFindStandPosition(Player actor, Point surfaceTile, Vector2 castTarget, out Vector2 bestFeet)
    {
        bestFeet = Vector2.Zero;
        float bestScore = float.MaxValue;

        // First check if AI's current standable position already works!
        if (TerrainRoute.Standable(actor, actor.Bottom) && IsDrySafeStand(actor, actor.Bottom, castTarget) &&
            CanCastFrom(actor, actor.Bottom, castTarget))
        {
            bestFeet = actor.Bottom;
            return true;
        }

        // Probe nearby shores / platforms on both sides of the liquid surface (2..12 tiles away, -5..+3 tiles vertically).
        for (int dx = 2; dx <= 12; dx++)
        {
            foreach (int side in new[] { -1, 1 })
            {
                int sx = surfaceTile.X + side * dx;
                if (sx < 10 || sx >= Main.maxTilesX - 10) continue;
                for (int dy = -5; dy <= 3; dy++)
                {
                    int sy = surfaceTile.Y + dy;
                    if (sy < 10 || sy >= Main.maxTilesY - 10) continue;
                    // Look for a solid or platform top tile at (sx, sy) so feet rest at sy * 16.
                    Tile floor = Main.tile[sx, sy];
                    if (!floor.HasTile || floor.IsActuated || !Main.tileSolid[floor.TileType]) continue;
                    Vector2 feet = new(sx * 16f + 8f, sy * 16f);
                    if (!TerrainRoute.Standable(actor, feet)) continue;
                    if (!IsDrySafeStand(actor, feet, castTarget)) continue;
                    if (!CanCastFrom(actor, feet, castTarget)) continue;

                    // Prefer positions slightly above the water surface and close to the actor.
                    float heightPenalty = feet.Y > castTarget.Y ? 120f : 0f;
                    float distPenalty = Vector2.Distance(actor.Bottom, feet) + Math.Abs(dx - 5) * 12f;
                    float score = heightPenalty + distPenalty;
                    if (score < bestScore)
                    {
                        bestScore = score;
                        bestFeet = feet;
                    }
                }
            }
        }
        return bestScore < float.MaxValue;
    }

    private static bool IsDrySafeStand(Player actor, Vector2 feet, Vector2 castTarget)
    {
        // Reject standing directly inside liquid (especially lava, or submerged below bobber level which blocks FishingCheck).
        Vector2 topLeft = feet - new Vector2(actor.width / 2f, actor.height);
        int left = (int)(topLeft.X / 16f);
        int right = (int)((topLeft.X + actor.width - 1f) / 16f);
        int top = (int)(topLeft.Y / 16f);
        int bottom = (int)((topLeft.Y + actor.height - 1f) / 16f);
        if (!WorldGen.InWorld(left, top, 2) || !WorldGen.InWorld(right, bottom, 2)) return false;
        for (int x = left; x <= right; x++)
        for (int y = top; y <= bottom; y++)
            if (Main.tile[x, y].LiquidAmount > 0) return false;
        // Also avoid standing significantly below the water surface where the line would pass upward into water.
        return feet.Y <= castTarget.Y + 32f;
    }
}
