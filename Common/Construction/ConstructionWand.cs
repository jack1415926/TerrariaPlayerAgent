using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using ReLogic.Content;
using Terraria;
using Terraria.DataStructures;
using Terraria.GameContent;
using Terraria.ID;
using Terraria.ModLoader;

namespace TerrariaPlayerAgent.Common;

public sealed class ConstructionWand : ModItem
{
    public override string Texture => $"{Mod.Name}/Common/Construction/ConstructionWand";

    public override void SetDefaults()
    {
        Item.width = 20;
        Item.height = 20;
        Item.maxStack = 1;
        Item.holdStyle = ItemHoldStyleID.HoldFront;
        Item.useStyle = ItemUseStyleID.Swing;
        Item.useTime = Item.useAnimation = 18;
        Item.noMelee = true;
        Item.rare = ItemRarityID.White;
    }

    public override void AddRecipes() => CreateRecipe()
        .AddRecipeGroup(RecipeGroupID.Wood, 8)
        .AddIngredient(ItemID.Gel, 2)
        .AddTile(TileID.WorkBenches)
        .Register();

    public override bool AltFunctionUse(Player player) => true;

    public override bool? UseItem(Player player)
    {
        if (!Main.dedServ && player.whoAmI == Main.myPlayer)
            player.GetModPlayer<ConstructionWandSelection>().Click(player.altFunctionUse == 2, Main.MouseWorld.ToTileCoordinates());
        return true;
    }

    public override void HoldStyle(Player player, Rectangle heldItemFrame) =>
        player.itemRotation = -0.55f * player.direction * player.gravDir;
}

public sealed class ConstructionWandSelection : ModPlayer
{
    internal const int MaxWaypoints = 8;
    private enum SelectionMode { SinglePoint, Area, Endpoints }
    private SelectionMode mode;
    private Point? firstCorner;
    private readonly System.Collections.Generic.List<Point> waypoints = [];
    internal Point? Mark { get; private set; }
    internal Rectangle? Area { get; private set; }
    internal Point[] Waypoints => waypoints.ToArray();
    internal Point? StartPoint => waypoints.Count >= 1 ? waypoints[0] : Mark;
    internal Point? EndPoint => waypoints.Count >= 2 ? waypoints[^1] : null;

    public override void OnEnterWorld()
    {
        mode = SelectionMode.SinglePoint;
        firstCorner = Mark = null;
        Area = null;
        waypoints.Clear();
    }

    internal void Click(bool alternate, Point tile)
    {
        if (alternate)
        {
            mode = mode switch
            {
                SelectionMode.SinglePoint => SelectionMode.Area,
                SelectionMode.Area => SelectionMode.Endpoints,
                _ => SelectionMode.SinglePoint
            };
            firstCorner = Mark = null;
            Area = null;
            waypoints.Clear();
            string tip = mode switch
            {
                SelectionMode.Area => "施工魔杖：选区模式，左键点击两个对角锁定选区（最大 24×12）。",
                SelectionMode.Endpoints => "施工魔杖：起止点/连线模式，依次左键标记起点、终点及路径点（不限距离，最多 8 点）。",
                _ => "施工魔杖：单点模式，左键标记施工点。"
            };
            Main.NewText(tip, Color.LightCyan);
            return;
        }
        if (!WorldGen.InWorld(tile.X, tile.Y, 4)) return;
        if (mode == SelectionMode.SinglePoint)
        {
            if (Mark is Point prev && prev != tile)
            {
                waypoints.Clear();
                waypoints.Add(prev);
                waypoints.Add(tile);
            }
            else if (waypoints.Count == 0)
            {
                waypoints.Add(tile);
            }
            Mark = tile;
            Main.NewText($"已标记施工点 ({tile.X}, {tile.Y})。", Color.LightCyan);
            return;
        }
        if (mode == SelectionMode.Endpoints)
        {
            if (waypoints.Count >= MaxWaypoints) waypoints.Clear();
            if (waypoints.Count == 0 || waypoints[^1] != tile) waypoints.Add(tile);
            Mark = tile;
            string role = waypoints.Count == 1 ? "起点" : waypoints.Count == 2 ? "终点" : $"第 {waypoints.Count} 个路径点";
            Main.NewText($"已标记工程{role} ({tile.X}, {tile.Y})，共 {waypoints.Count} 个点。", Color.LightCyan);
            return;
        }
        if (firstCorner is not Point first)
        {
            firstCorner = tile;
            Area = null;
            Main.NewText("已标记第一角，再点对角锁定选区。", Color.LightCyan);
            return;
        }
        if (!ConstructionArea.TryFromCorners(first, tile, out Rectangle selected))
        {
            Main.NewText("选区最大为 24 × 12 格，请重新选择第二角；长距离工程可右键切换为起止点模式。", Color.Orange);
            return;
        }
        Area = selected;
        firstCorner = null;
        waypoints.Clear();
        waypoints.Add(new Point(selected.Left, selected.Top));
        waypoints.Add(new Point(selected.Right - 1, selected.Bottom - 1));
        Main.NewText($"已锁定 {SizeLabel(selected)} 格施工选区。", Color.LightCyan);
    }

    private static string SizeLabel(Rectangle area) => $"{area.Width} × {area.Height}";

    internal (Rectangle Bounds, string? Label, bool CanLock)? GetVisualSelection(Point cursor)
    {
        if (mode == SelectionMode.Endpoints && waypoints.Count > 0)
        {
            Point last = waypoints[^1];
            return (new Rectangle(last.X, last.Y, 1, 1), null, true);
        }
        if (Area is Rectangle locked) return (locked, SizeLabel(locked), true);
        if (firstCorner is Point first)
        {
            bool canLock = ConstructionArea.TryFromCorners(first, cursor, out Rectangle preview);
            return preview.IsEmpty ? (new Rectangle(first.X, first.Y, 1, 1), null, false) :
                (preview, SizeLabel(preview), canLock);
        }
        return Mark is Point point ? (new Rectangle(point.X, point.Y, 1, 1), null, true) : null;
    }

    internal bool IsEndpointsMode => mode == SelectionMode.Endpoints && waypoints.Count > 0;
}

public sealed class ConstructionWandOverlay : ModSystem
{
    private Asset<Texture2D> held = null!, marker = null!, corner = null!;

    public override void Load()
    {
        if (Main.dedServ) return;
        string root = $"{Mod.Name}/Common/Construction/";
        held = ModContent.Request<Texture2D>(root + "ConstructionWand_Held");
        marker = ModContent.Request<Texture2D>(root + "ConstructionCoordinateMarker");
        corner = ModContent.Request<Texture2D>(root + "ConstructionRegionCorner");
        On_PlayerDrawLayers.DrawPlayer_27_HeldItem += DrawHeldWand;
    }

    public override void Unload()
    {
        if (!Main.dedServ) On_PlayerDrawLayers.DrawPlayer_27_HeldItem -= DrawHeldWand;
    }

    private void DrawHeldWand(On_PlayerDrawLayers.orig_DrawPlayer_27_HeldItem orig, ref PlayerDrawSet info)
    {
        if (info.heldItem.ModItem is not ConstructionWand || !held.IsLoaded)
        {
            orig(ref info);
            return;
        }
        // Keep vanilla hand placement, lighting, flipping and animation for the existing Swing style.
        int type = info.heldItem.type;
        Asset<Texture2D> inventory = TextureAssets.Item[type];
        try
        {
            TextureAssets.Item[type] = held;
            orig(ref info);
        }
        finally { TextureAssets.Item[type] = inventory; }
    }

    public override void PostDrawTiles()
    {
        if (Main.gameMenu) return;
        var wand = Main.LocalPlayer.GetModPlayer<ConstructionWandSelection>();
        if (wand.IsEndpointsMode)
        {
            Point[] pts = wand.Waypoints;
            Matrix wpView = Main.GameViewMatrix.TransformationMatrix;
            var wpSprite = Main.spriteBatch;
            Texture2D cross = marker.Value;
            wpSprite.Begin(SpriteSortMode.Deferred, BlendState.AlphaBlend, SamplerState.PointClamp,
                DepthStencilState.None, RasterizerState.CullNone, null, wpView);
            for (int i = 0; i < pts.Length; i++)
            {
                Vector2 pos = new Vector2(pts[i].X * 16 + 8, pts[i].Y * 16 + 8) - Main.screenPosition;
                Color tint = i == 0 ? Color.LightGreen : i == pts.Length - 1 ? Color.Cyan : Color.White;
                wpSprite.Draw(cross, pos, null, tint, 0f, cross.Size() * 0.5f, 1f, SpriteEffects.None, 0f);
            }
            wpSprite.End();
            return;
        }
        if (wand.GetVisualSelection(Main.MouseWorld.ToTileCoordinates()) is not { } selection)
            return;
        var (area, label, canLock) = selection;
        Point start = (new Vector2(area.X * 16, area.Y * 16) - Main.screenPosition).ToPoint();
        int width = area.Width * 16, height = area.Height * 16;
        Matrix view = Main.GameViewMatrix.TransformationMatrix;
        Vector2 first = Vector2.Transform(new Vector2(start.X, start.Y), view);
        Vector2 last = Vector2.Transform(new Vector2(start.X + width, start.Y + height), view);
        Vector2 min = Vector2.Min(first, last), max = Vector2.Max(first, last);
        if (max.X <= 0 || max.Y <= 0 || min.X >= Main.screenWidth || min.Y >= Main.screenHeight) return;

        var sprite = Main.spriteBatch;
        var pixel = TextureAssets.MagicPixel.Value;
        Color color = canLock ? new Color(83, 230, 199, 220) : new Color(255, 162, 79, 230);
        sprite.Begin(SpriteSortMode.Deferred, BlendState.AlphaBlend, SamplerState.PointClamp,
            DepthStencilState.None, RasterizerState.CullNone, null, view);
        if (label == null)
        {
            Texture2D cross = marker.Value;
            sprite.Draw(cross, new Vector2(start.X + 8, start.Y + 8), null, Color.White,
                0f, cross.Size() * 0.5f, 1f, SpriteEffects.None, 0f);
        }
        else
        {
            sprite.Draw(pixel, new Rectangle(start.X, start.Y, width, height), color * 0.09f);
            int size = Math.Min(corner.Value.Width, Math.Min(width, height) / 2);
            Color tint = canLock ? Color.White : new Color(255, 180, 145);
            DrawCorner(start.X, start.Y, SpriteEffects.None);
            DrawCorner(start.X + width - size, start.Y, SpriteEffects.FlipHorizontally);
            DrawCorner(start.X, start.Y + height - size, SpriteEffects.FlipVertically);
            DrawCorner(start.X + width - size, start.Y + height - size,
                SpriteEffects.FlipHorizontally | SpriteEffects.FlipVertically);
            void DrawCorner(int x, int y, SpriteEffects flip) => sprite.Draw(corner.Value,
                new Rectangle(x, y, size, size), null, tint, 0f, Vector2.Zero, flip, 0f);
        }
        sprite.End();

        if (label == null) return;
        DrawSizeLabel(sprite, label, min, max, color);
    }

    private static void DrawSizeLabel(SpriteBatch sprite, string label, Vector2 min, Vector2 max, Color color)
    {
        const float margin = 4f;
        var font = FontAssets.MouseText.Value;
        Vector2 size = font.MeasureString(label);
        float left = Math.Max(0, min.X), right = Math.Min(Main.screenWidth, max.X);
        float x = Math.Clamp((left + right - size.X) * 0.5f, margin, Math.Max(margin, Main.screenWidth - size.X - margin));
        float y = min.Y - size.Y - margin;
        if (y < margin) y = max.Y + margin;
        y = Math.Clamp(y, margin, Math.Max(margin, Main.screenHeight - size.Y - margin));

        // Draw in screen space so the label stays upright and readable at any game zoom.
        sprite.Begin(SpriteSortMode.Deferred, BlendState.AlphaBlend, SamplerState.PointClamp,
            DepthStencilState.None, RasterizerState.CullNone, null, Matrix.Identity);
        Utils.DrawBorderStringFourWay(sprite, font, label, x, y, color, Color.Black, Vector2.Zero);
        sprite.End();
    }
}
