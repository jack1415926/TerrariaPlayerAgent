using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.GameContent;
using Terraria.ID;
using Terraria.ModLoader;

namespace TerrariaPlayerAgent.Common;

public sealed class ConstructionWand : ModItem
{
    public override string Texture => $"Terraria/Images/Item_{ItemID.WandofSparking}";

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
        sprite.Draw(pixel, new Rectangle(start.X, start.Y, width, height), color * 0.12f);
        sprite.Draw(pixel, new Rectangle(start.X, start.Y, width, 2), color);
        sprite.Draw(pixel, new Rectangle(start.X, start.Y + height - 2, width, 2), color);
        sprite.Draw(pixel, new Rectangle(start.X, start.Y, 2, height), color);
        sprite.Draw(pixel, new Rectangle(start.X + width - 2, start.Y, 2, height), color);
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
