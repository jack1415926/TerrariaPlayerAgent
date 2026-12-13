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
        Main.NewText($"已锁定 {selected.Width} × {selected.Height} 格施工选区。", Color.LightCyan);
    }

    internal Rectangle? VisibleSelection => Area ?? ((Mark ?? firstCorner) is Point point ?
        new Rectangle(point.X, point.Y, 1, 1) : null);
}

public sealed class ConstructionWandOverlay : ModSystem
{
    public override void PostDrawTiles()
    {
        if (Main.gameMenu || Main.LocalPlayer.GetModPlayer<ConstructionWandSelection>().VisibleSelection is not Rectangle area)
            return;
        Point start = (new Vector2(area.X * 16, area.Y * 16) - Main.screenPosition).ToPoint();
        int width = area.Width * 16, height = area.Height * 16;
        if (!new Rectangle(start.X, start.Y, width, height).Intersects(new Rectangle(0, 0, Main.screenWidth, Main.screenHeight)))
            return;
        var sprite = Main.spriteBatch;
        var pixel = TextureAssets.MagicPixel.Value;
        var color = new Color(83, 230, 199, 220);
        sprite.Begin(SpriteSortMode.Deferred, BlendState.AlphaBlend, SamplerState.PointClamp,
            DepthStencilState.None, RasterizerState.CullNone, null, Main.GameViewMatrix.TransformationMatrix);
        sprite.Draw(pixel, new Rectangle(start.X, start.Y, width, height), color * 0.12f);
        sprite.Draw(pixel, new Rectangle(start.X, start.Y, width, 2), color);
        sprite.Draw(pixel, new Rectangle(start.X, start.Y + height - 2, width, 2), color);
        sprite.Draw(pixel, new Rectangle(start.X, start.Y, 2, height), color);
        sprite.Draw(pixel, new Rectangle(start.X + width - 2, start.Y, 2, height), color);
        sprite.End();
    }
}
