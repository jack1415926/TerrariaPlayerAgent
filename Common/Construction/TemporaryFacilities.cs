using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ModLoader;

namespace TerrariaPlayerAgent.Common;

// Authoritative tracker for temporary construction facilities (platforms, ropes, scaffolding blocks)
// actually placed by AI engineering orders. Never misclassifies pre-existing player structures,
// and re-verifies ownership/modifications before recycling.
internal sealed class TemporaryFacilities : ModSystem
{
    internal sealed record FacilityRecord(
        Point Tile,
        int TileType,
        int ItemType,
        int Style,
        string ProjectId,
        string ControllerToken,
        ulong PlacedTick);

    private const int MaxTrackedRecords = 2048;
    private readonly List<FacilityRecord> records = [];

    internal IReadOnlyList<FacilityRecord> Records => records;

    public override void OnWorldUnload() => records.Clear();

    internal void RecordPlaced(Point tile, int tileType, int itemType, int style, string projectId, string controllerToken)
    {
        records.RemoveAll(r => r.Tile == tile);
        if (records.Count >= MaxTrackedRecords) records.RemoveAt(0);
        records.Add(new FacilityRecord(tile, tileType, itemType, style, projectId, controllerToken, Main.GameUpdateCount));
    }

    internal void Forget(Point tile) => records.RemoveAll(r => r.Tile == tile);

    internal FacilityRecord[] ForProject(string projectId) =>
        records.Where(r => r.ProjectId == projectId).Reverse().ToArray();

    internal FacilityRecord[] ForController(string controllerToken) =>
        records.Where(r => r.ControllerToken == controllerToken).Reverse().ToArray();

    internal bool IsTrackedTemporary(Point tile, string? projectId = null) =>
        records.Any(r => r.Tile == tile && (projectId == null || r.ProjectId == projectId));

    // Re-verifies whether a tracked temporary facility still belongs exclusively to the AI project
    // and has not been modified, replaced, wired, attached to furniture, or stood upon by another player.
    internal static bool CanSafelyRecycle(FacilityRecord rec, out string skipReason, Player? recycler = null)
    {
        skipReason = "";
        Point p = rec.Tile;
        if (!WorldGen.InWorld(p.X, p.Y, 3)) { skipReason = "越界"; return false; }
        Tile tile = Main.tile[p.X, p.Y];
        if (!tile.HasTile) { skipReason = "已被移除"; return false; }
        if (tile.TileType != rec.TileType) { skipReason = "已被替换为其他方块"; return false; }
        if (tile.IsActuated || tile.TileColor != PaintID.None) { skipReason = "已被涂漆或致动修改"; return false; }
        if (WorldConstruction.Wired(p)) { skipReason = "已接入电线或制动器"; return false; }
        if (TileEntity.ByPosition.ContainsKey(new Point16(p.X, p.Y))) { skipReason = "含独立图格实体"; return false; }
        if (!WorldGen.CanKillTile(p.X, p.Y)) { skipReason = "受原生世界规则保护"; return false; }

        // Never remove a facility being used by another player, or one currently supporting the recycler's feet.
        Rectangle tilePixels = new(p.X * 16, p.Y * 16 - 4, 16, 20);
        foreach (Player plr in Main.player)
        {
            if (plr is not { active: true, dead: false, ghost: false }) continue;
            if (recycler != null && ReferenceEquals(plr, recycler))
            {
                if (Math.Abs(plr.Bottom.Y - p.Y * 16) <= 6 && plr.Right.X > p.X * 16 && plr.Left.X < (p.X + 1) * 16)
                {
                    skipReason = "施工角色正站在该临时设施上";
                    return false;
                }
                continue;
            }
            if (plr.Hitbox.Intersects(tilePixels))
            {
                skipReason = "有其他角色正在使用该临时设施";
                return false;
            }
        }

        // Check if another player placed furniture, torches, chests, or falling blocks relying on this tile
        Point[] dirs = [new(0, -1), new(0, 1), new(-1, 0), new(1, 0)];
        foreach (Point d in dirs)
        {
            Point n = new(p.X + d.X, p.Y + d.Y);
            if (!WorldGen.InWorld(n.X, n.Y, 2)) continue;
            Tile nt = Main.tile[n.X, n.Y];
            if (!nt.HasTile) continue;
            if (nt.TileType == rec.TileType) continue; // Adjacent part of same platform/rope chain is fine
            if (TileID.Sets.Falling[nt.TileType] ||
                (Main.tileFrameImportant[nt.TileType] && nt.TileType != TileID.Platforms && nt.TileType != TileID.MinecartTrack))
            {
                skipReason = "相邻附着了家具、火把、箱子或受重力影响的方块";
                return false;
            }
        }
        return true;
    }
}
