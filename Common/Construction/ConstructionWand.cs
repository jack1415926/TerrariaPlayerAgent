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
    private bool areaMode;
    private Point? firstCorner;
    internal Point? Mark { get; private set; }
    internal Rectangle? Area { get; private set; }

    public override void OnEnterWorld()
    {
        areaMode = false;
        firstCorner = Mark = null;
        Area = null;
    }

    internal void Click(bool alternate, Point tile)
    {
        if (alternate)
        {
            areaMode = !areaMode;
            firstCorner = Mark = null;
            Area = null;
            Main.NewText(areaMode ? "施工魔杖：左键点击选区的两个对角。" : "施工魔杖：左键标记一格。", Color.LightCyan);
            return;
        }
        if (!WorldGen.InWorld(tile.X, tile.Y, 4)) return;
        if (!areaMode)
        {
            Mark = tile;
            Main.NewText("已标记施工点。", Color.LightCyan);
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
            Main.NewText("选区最大为 24 × 12 格，请重新选择第二角。", Color.Orange);
            return;
        }
        Area = selected;
        firstCorner = null;
        Main.NewText($"已锁定 {SizeLabel(selected)} 格施工选区。", Color.LightCyan);
    }

    private static string SizeLabel(Rectangle area) => $"{area.Width} × {area.Height}";

    internal (Rectangle Bounds, string? Label, bool CanLock)? GetVisualSelection(Point cursor)
    {
        if (Area is Rectangle locked) return (locked, SizeLabel(locked), true);
        if (firstCorner is Point first)
        {
            bool canLock = ConstructionArea.TryFromCorners(first, cursor, out Rectangle preview);
            return preview.IsEmpty ? (new Rectangle(first.X, first.Y, 1, 1), null, false) :
                (preview, SizeLabel(preview), canLock);
        }
        return Mark is Point point ? (new Rectangle(point.X, point.Y, 1, 1), null, true) : null;
    }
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
        if (Main.gameMenu || Main.LocalPlayer.GetModPlayer<ConstructionWandSelection>()
            .GetVisualSelection(Main.MouseWorld.ToTileCoordinates()) is not { } selection)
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
