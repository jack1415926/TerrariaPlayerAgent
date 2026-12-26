using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using ReLogic.Graphics;
using ReLogic.OS;
using Terraria;
using Terraria.Audio;
using Terraria.GameContent;
using Terraria.GameContent.UI.Elements;
using Terraria.GameInput;
using Terraria.ID;
using Terraria.Localization;
using Terraria.ModLoader;
using Terraria.UI;

namespace TerrariaPlayerAgent.Common;

// In-game AI character creation & appearance editing overlay.
// Deliberately avoids mounting Terraria's menu-only UICharacterCreation wholesale
// (which writes .plr files and mutates Main.menuMode / Main.MenuUI), and instead
// directly reuses its native preview, style, hairstyle, color-picker, and HSL slider widgets
// against a completely isolated temporary Player instance.
internal sealed class CompanionAppearanceModal : UIState
{
    private enum CategoryId
    {
        CharInfo = 0,
        Clothing = 1,
        HairStyle = 2,
        HairColor = 3,
        Eye = 4,
        Skin = 5,
        Shirt = 6,
        Undershirt = 7,
        Pants = 8,
        Shoes = 9,
        Count = 10
    }

    private enum HslSliderId { Hue = 0, Saturation = 1, Luminosity = 2 }

    private static readonly Color PanelBg = new(18, 24, 36, 246);
    private static readonly Color PanelBorder = new(76, 98, 132);
    private static readonly Color Brass = new(214, 180, 108);
    private static readonly Color CardBg = new(26, 35, 52, 236);
    private static readonly Color CardBorder = new(56, 74, 104);
    private static readonly Color DividerColor = new(54, 70, 98, 180);
    private static readonly Color BtnIdle = new(37, 51, 75);
    private static readonly Color BtnHover = new(53, 73, 106);
    private static readonly Color BtnConfirmIdle = new(40, 88, 66);
    private static readonly Color BtnConfirmHover = new(54, 114, 86);
    private static readonly Color BtnConfirmBorder = new(96, 174, 134);

    private const int ModalWidth = 564;
    private const int ModalHeight = 486;
    private const int HeaderHeight = 42;

    private bool isOpen;
    private bool editMode;
    private Player? previewPlayer;
    private CompanionRoleConfig initialRole = CompanionRoleConfig.Default;
    private CompanionRoleConfig selectedRole = CompanionRoleConfig.Default;
    private List<int> creationHairstyles = [];
    private CategoryId selectedCategory = CategoryId.CharInfo;
    private Vector3 currentColorHsl;
    private string nameDraft = CompanionAppearance.DefaultName;
    private bool editingName;
    private ulong? nameInputTick;
    private bool escWasDown;
    private string statusNote = "";
    private bool statusIsError;

    private readonly List<(UIElement Element, string Tooltip)> hoverTooltips = new();
    private ModalFrame? modalBox;
    private UIText? headerTitle;
    private UIElement? previewMount;
    private UICharacter? charPreview;
    private UIText? previewNameText;
    private UIText? categoryHintText;
    private readonly UIColoredImageButton?[] categoryButtons = new UIColoredImageButton?[(int)CategoryId.Count];
    private UIColoredImageButton? genderMaleBtn;
    private UIColoredImageButton? genderFemaleBtn;

    private UIElement? middleHost;
    private UIElement? infoPane;
    private UIElement? clothingPane;
    private UIElement? hairstylesPane;
    private UIElement? hslPane;
    private UIPanel? nameInputBox;
    private UIText? nameDisplayLabel;
    private UIText? nameCountLabel;
    private UIText? hslHexLabel;
    private UIText? statusLabel;
    private ModalButton? confirmButton;
    private RoleModeCard? combatModeCard;
    private RoleModeCard? logisticsModeCard;
    private UIText? roleDetailLine1;
    private UIText? roleDetailLine2;

    // Host container for 15.2P companion role & multiplayer difficulty scaling controls.
    internal UIElement? ExtensionContainer { get; private set; }

    internal bool IsOpen => isOpen;
    internal bool IsEditMode => editMode;
    internal bool OwnsTextInput => isOpen && (editingName || nameInputTick == Main.GameUpdateCount);

    private static MultiplayerProbe Probe => ModContent.GetInstance<MultiplayerProbe>();

    internal void OpenCreate()
    {
        OpenInternal(isEdit: false, CompanionAppearance.Default, CompanionRoleConfig.Default);
    }

    internal void OpenEdit(CompanionAppearance current, CompanionRoleConfig currentRole)
    {
        OpenInternal(isEdit: true, current, currentRole);
    }

    internal void Close()
    {
        if (!isOpen) return;
        isOpen = false;
        editingName = false;
        nameInputTick = null;
        previewPlayer = null;
        charPreview = null;
        combatModeCard = logisticsModeCard = null;
        roleDetailLine1 = roleDetailLine2 = null;
        hoverTooltips.Clear();
        UISliderBase.EscapeElements();
        RemoveAllChildren();
        modalBox = null;
    }

    private void OpenInternal(bool isEdit, CompanionAppearance initial, CompanionRoleConfig role)
    {
        Close();
        editMode = isEdit;
        isOpen = true;
        initialRole = role.TryValidate(out var validRole, out _) ? validRole : CompanionRoleConfig.Default;
        selectedRole = initialRole;
        statusNote = "";
        statusIsError = false;
        editingName = false;
        escWasDown = Main.keyState.IsKeyDown(Keys.Escape);

        creationHairstyles = CompanionAppearanceNative.GetCreationHairstyles();
        previewPlayer = CompanionAppearanceNative.CreatePreviewPlayer(initial);
        nameDraft = previewPlayer.name;

        BuildModal();
        SelectCategory(CategoryId.CharInfo);
        Recalculate();
        SoundEngine.PlaySound(SoundID.MenuOpen);
    }

    private void BuildModal()
    {
        RemoveAllChildren();
        if (previewPlayer == null) return;

        modalBox = new ModalFrame(PanelBg, PanelBorder, Brass);
        modalBox.Width.Set(ModalWidth, 0);
        modalBox.Height.Set(ModalHeight, 0);
        modalBox.HAlign = 0.5f;
        modalBox.VAlign = 0.5f;
        modalBox.SetPadding(0);
        Append(modalBox);

        headerTitle = new UIText(editMode ? "AI 队友角色设置" : "创建 AI 队友", 0.96f)
        {
            TextColor = new Color(246, 238, 222),
            IgnoresMouseInteraction = true
        };
        headerTitle.Left.Set(18, 0);
        headerTitle.Top.Set(11, 0);
        modalBox.Append(headerTitle);

        var isolationBadge = new UIText("独立预览 · 不影响真人存档", 0.72f)
        {
            TextColor = new Color(152, 174, 206),
            IgnoresMouseInteraction = true
        };
        isolationBadge.Left.Set(192, 0);
        isolationBadge.Top.Set(15, 0);
        modalBox.Append(isolationBadge);

        var closeBtn = new ModalButton("×", () => true, false, CancelAndClose);
        closeBtn.Left.Set(ModalWidth - 40, 0);
        closeBtn.Top.Set(7, 0);
        closeBtn.Width.Set(28, 0);
        closeBtn.Height.Set(26, 0);
        modalBox.Append(closeBtn);

        BuildPreviewBanner(modalBox);
        BuildCategoryBar(modalBox);

        middleHost = new UIElement();
        middleHost.Left.Set(14, 0);
        middleHost.Top.Set(208, 0);
        middleHost.Width.Set(ModalWidth - 28, 0);
        middleHost.Height.Set(222, 0);
        middleHost.SetPadding(0);
        modalBox.Append(middleHost);

        BuildInfoPane();
        BuildClothingPane();
        BuildHairstylesPane();
        BuildHslPane();
        BuildFooter(modalBox);
    }

    private void BuildPreviewBanner(UIElement root)
    {
        var banner = new UIPanel { BackgroundColor = CardBg, BorderColor = CardBorder };
        banner.Left.Set(14, 0);
        banner.Top.Set(HeaderHeight + 10, 0);
        banner.Width.Set(ModalWidth - 28, 0);
        banner.Height.Set(96, 0);
        banner.SetPadding(0);
        root.Append(banner);

        // Native animated UICharacter preview bound directly to the isolated temporary Player.
        previewMount = new UIElement();
        previewMount.Left.Set(18, 0);
        previewMount.Top.Set(6, 0);
        previewMount.Width.Set(84, 0);
        previewMount.Height.Set(84, 0);
        previewMount.SetPadding(0);
        banner.Append(previewMount);

        charPreview = new UICharacter(previewPlayer!, animated: true, hasBackPanel: false, characterScale: 1.5f, useAClone: false);
        charPreview.Width.Set(80, 0);
        charPreview.Height.Set(80, 0);
        charPreview.HAlign = 0.5f;
        charPreview.VAlign = 0.5f;
        previewMount.Append(charPreview);

        previewNameText = new UIText(previewPlayer!.name, 0.96f)
        {
            TextColor = new Color(246, 240, 224),
            IgnoresMouseInteraction = true
        };
        previewNameText.Left.Set(114, 0);
        previewNameText.Top.Set(16, 0);
        banner.Append(previewNameText);

        categoryHintText = new UIText("点击下方图标调整名称、体型、发型与配色", 0.76f)
        {
            TextColor = new Color(166, 186, 214),
            IgnoresMouseInteraction = true
        };
        categoryHintText.Left.Set(114, 0);
        categoryHintText.Top.Set(46, 0);
        banner.Append(categoryHintText);

        // Turn preview direction button
        var flipBtn = new ModalButton("转身", () => true, false, () =>
        {
            if (previewPlayer == null) return;
            previewPlayer.direction = -previewPlayer.direction;
            SoundEngine.PlaySound(SoundID.MenuTick);
        });
        flipBtn.Left.Set(114, 0);
        flipBtn.Top.Set(66, 0);
        flipBtn.Width.Set(56, 0);
        flipBtn.Height.Set(22, 0);
        banner.Append(flipBtn);

        // Native quick action buttons: Copy Template, Paste Template, Randomize Appearance.
        var copyTpl = new UIColoredImageButton(Main.Assets.Request<Texture2D>("Images/UI/CharCreation/Copy"), isSmall: true);
        copyTpl.Left.Set(ModalWidth - 178, 0);
        copyTpl.Top.Set(30, 0);
        copyTpl.OnLeftMouseDown += (_, _) => CopyAppearanceTemplate();
        banner.Append(copyTpl);
        hoverTooltips.Add((copyTpl, "复制外观模板"));

        var pasteTpl = new UIColoredImageButton(Main.Assets.Request<Texture2D>("Images/UI/CharCreation/Paste"), isSmall: true);
        pasteTpl.Left.Set(ModalWidth - 138, 0);
        pasteTpl.Top.Set(30, 0);
        pasteTpl.OnLeftMouseDown += (_, _) => PasteAppearanceTemplate();
        banner.Append(pasteTpl);
        hoverTooltips.Add((pasteTpl, "粘贴外观模板"));

        var randBtn = new UIColoredImageButton(Main.Assets.Request<Texture2D>("Images/UI/CharCreation/Randomize"), isSmall: true);
        randBtn.Left.Set(ModalWidth - 98, 0);
        randBtn.Top.Set(30, 0);
        randBtn.OnLeftMouseDown += (_, _) => RandomizeAll();
        banner.Append(randBtn);
        hoverTooltips.Add((randBtn, "随机生成外观"));

        var quickLabel = new UIText("复制 / 粘贴 / 随机", 0.68f)
        {
            TextColor = new Color(152, 170, 198),
            IgnoresMouseInteraction = true
        };
        quickLabel.Left.Set(ModalWidth - 180, 0);
        quickLabel.Top.Set(68, 0);
        banner.Append(quickLabel);
    }

    private void BuildCategoryBar(UIElement root)
    {
        var bar = new UIElement();
        bar.Left.Set(14, 0);
        bar.Top.Set(HeaderHeight + 112, 0);
        bar.Width.Set(ModalWidth - 28, 0);
        bar.Height.Set(48, 0);
        bar.SetPadding(0);
        root.Append(bar);

        const float startX = 28f;
        const float stepX = 48f;

        UIColoredImageButton MakeCategoryButton(CategoryId id, string texturePath, string tooltip)
        {
            var btn = new UIColoredImageButton(Main.Assets.Request<Texture2D>(texturePath), isSmall: false);
            btn.Left.Set(startX + (int)id * stepX, 0);
            btn.Top.Set(2, 0);
            btn.OnLeftMouseDown += (_, _) => SelectCategory(id);
            bar.Append(btn);
            categoryButtons[(int)id] = btn;
            hoverTooltips.Add((btn, tooltip));
            return btn;
        }

        MakeCategoryButton(CategoryId.CharInfo, "Images/UI/CharCreation/CharInfo", "角色信息与名称");
        MakeCategoryButton(CategoryId.Clothing, previewPlayer!.Male
            ? "Images/UI/CharCreation/ClothStyleMale"
            : "Images/UI/CharCreation/ClothStyleFemale", "性别与服装风格");

        var hairBtn = MakeCategoryButton(CategoryId.HairStyle, "Images/UI/CharCreation/HairStyle_Hair", "发型");
        hairBtn.SetMiddleTexture(Main.Assets.Request<Texture2D>("Images/UI/CharCreation/HairStyle_Arrow"));

        MakeCategoryButton(CategoryId.HairColor, "Images/UI/CharCreation/ColorHair", "发色");
        var eyeBtn = MakeCategoryButton(CategoryId.Eye, "Images/UI/CharCreation/ColorEye", "瞳色");
        eyeBtn.SetMiddleTexture(Main.Assets.Request<Texture2D>("Images/UI/CharCreation/ColorEyeBack"));
        MakeCategoryButton(CategoryId.Skin, "Images/UI/CharCreation/ColorSkin", "肤色");
        MakeCategoryButton(CategoryId.Shirt, "Images/UI/CharCreation/ColorShirt", "上衣颜色");
        MakeCategoryButton(CategoryId.Undershirt, "Images/UI/CharCreation/ColorUndershirt", "内衬颜色");
        MakeCategoryButton(CategoryId.Pants, "Images/UI/CharCreation/ColorPants", "裤子颜色");
        MakeCategoryButton(CategoryId.Shoes, "Images/UI/CharCreation/ColorShoes", "鞋子颜色");

        UpdateColorPickerSwatches();
    }

    private void BuildInfoPane()
    {
        infoPane = new UIElement();
        infoPane.Width.Set(0, 1f);
        infoPane.Height.Set(0, 1f);
        infoPane.SetPadding(0);

        var nameTitle = new UIText("角色名称", 0.84f)
        {
            TextColor = new Color(224, 232, 244),
            IgnoresMouseInteraction = true
        };
        nameTitle.Left.Set(4, 0);
        nameTitle.Top.Set(4, 0);
        infoPane.Append(nameTitle);

        nameCountLabel = new UIText("", 0.74f)
        {
            TextColor = new Color(156, 174, 202),
            IgnoresMouseInteraction = true
        };
        nameCountLabel.Left.Set(ModalWidth - 88, 0);
        nameCountLabel.Top.Set(6, 0);
        infoPane.Append(nameCountLabel);

        nameInputBox = new UIPanel { BackgroundColor = CardBg, BorderColor = Brass * 0.8f };
        nameInputBox.Left.Set(0, 0);
        nameInputBox.Top.Set(28, 0);
        nameInputBox.Width.Set(380, 0);
        nameInputBox.Height.Set(36, 0);
        nameInputBox.SetPadding(0);
        nameInputBox.OnLeftClick += (_, _) =>
        {
            editingName = true;
            Main.clrInput();
            SoundEngine.PlaySound(SoundID.MenuTick);
        };
        infoPane.Append(nameInputBox);

        nameDisplayLabel = new UIText(nameDraft, 0.88f) { IgnoresMouseInteraction = true };
        nameDisplayLabel.Left.Set(10, 0);
        nameDisplayLabel.Top.Set(8, 0);
        nameInputBox.Append(nameDisplayLabel);

        var randAppearanceBtn = new ModalButton("随机生成外观", () => true, false, RandomizeAll);
        randAppearanceBtn.Left.Set(392, 0);
        randAppearanceBtn.Top.Set(28, 0);
        randAppearanceBtn.Width.Set(144, 0);
        randAppearanceBtn.Height.Set(36, 0);
        infoPane.Append(randAppearanceBtn);

        var nameTip = new UIText("支持中英文（1–20 字）；改名后 @新名称 与 @队友 均可直接对话。", 0.72f)
        {
            TextColor = new Color(152, 172, 202),
            IgnoresMouseInteraction = true
        };
        nameTip.Left.Set(4, 0);
        nameTip.Top.Set(70, 0);
        infoPane.Append(nameTip);

        // 15.2P companion role & multiplayer difficulty scaling controls.
        var extPanel = new UIPanel { BackgroundColor = new Color(22, 30, 46, 224), BorderColor = CardBorder };
        extPanel.Left.Set(0, 0);
        extPanel.Top.Set(94, 0);
        extPanel.Width.Set(0, 1f);
        extPanel.Height.Set(124, 0);
        extPanel.SetPadding(8);
        infoPane.Append(extPanel);
        ExtensionContainer = extPanel;

        var extTitle = new UIText("角色定位与多人难度缩放", 0.80f)
        {
            TextColor = Brass,
            IgnoresMouseInteraction = true
        };
        extTitle.Left.Set(2, 0);
        extTitle.Top.Set(0, 0);
        extPanel.Append(extTitle);

        combatModeCard = new RoleModeCard(
            "战斗队友",
            "主动战斗/自卫 · 计入难度人数",
            new Color(92, 184, 134),
            () => SelectRole(CompanionRoleConfig.Combat));
        combatModeCard.Left.Set(0, 0);
        combatModeCard.Top.Set(22, 0);
        combatModeCard.Width.Set(252, 0);
        combatModeCard.Height.Set(44, 0);
        extPanel.Append(combatModeCard);

        logisticsModeCard = new RoleModeCard(
            "后勤助手",
            "禁攻仅后勤避险 · 排除难度人数",
            new Color(102, 182, 232),
            () => SelectRole(CompanionRoleConfig.Logistics));
        logisticsModeCard.Left.Set(264, 0);
        logisticsModeCard.Top.Set(22, 0);
        logisticsModeCard.Width.Set(252, 0);
        logisticsModeCard.Height.Set(44, 0);
        extPanel.Append(logisticsModeCard);

        roleDetailLine1 = new UIText("", 0.70f)
        {
            TextColor = new Color(206, 218, 236),
            IgnoresMouseInteraction = true
        };
        roleDetailLine1.Left.Set(2, 0);
        roleDetailLine1.Top.Set(72, 0);
        extPanel.Append(roleDetailLine1);

        roleDetailLine2 = new UIText("", 0.68f)
        {
            TextColor = new Color(152, 174, 206),
            IgnoresMouseInteraction = true
        };
        roleDetailLine2.Left.Set(2, 0);
        roleDetailLine2.Top.Set(92, 0);
        extPanel.Append(roleDetailLine2);

        RefreshRoleControls();
    }

    private void BuildClothingPane()
    {
        clothingPane = new UIElement();
        clothingPane.Width.Set(0, 1f);
        clothingPane.Height.Set(0, 1f);
        clothingPane.SetPadding(0);

        int[] styles = CompanionAppearance.ValidClothStyles;
        int half = styles.Length / 2;
        for (int i = 0; i < styles.Length; i++)
        {
            int xOffset = i >= half ? 24 : 0;
            var clothBtn = new UIClothStyleButton(previewPlayer!, styles[i]);
            clothBtn.Left.Set(24 + i * 46 + xOffset, 0);
            clothBtn.Top.Set(10, 0);
            clothBtn.OnLeftMouseDown += (_, _) =>
            {
                UpdateGenderButtons();
                SetStatus("已切换服装风格", isError: false);
            };
            clothingPane.Append(clothBtn);
        }

        var maleSep = new UIHorizontalSeparator
        {
            Color = DividerColor
        };
        maleSep.Left.Set(24, 0);
        maleSep.Top.Set(100, 0);
        maleSep.Width.Set(224, 0);
        clothingPane.Append(maleSep);

        var femaleSep = new UIHorizontalSeparator
        {
            Color = DividerColor
        };
        femaleSep.Left.Set(278, 0);
        femaleSep.Top.Set(100, 0);
        femaleSep.Width.Set(224, 0);
        clothingPane.Append(femaleSep);

        genderMaleBtn = new UIColoredImageButton(Main.Assets.Request<Texture2D>("Images/UI/CharCreation/ClothStyleMale"), isSmall: false);
        genderMaleBtn.Left.Set(114, 0);
        genderMaleBtn.Top.Set(112, 0);
        genderMaleBtn.OnLeftMouseDown += (_, _) =>
        {
            if (previewPlayer == null) return;
            previewPlayer.Male = true;
            UpdateGenderButtons();
            SoundEngine.PlaySound(SoundID.MenuTick);
        };
        clothingPane.Append(genderMaleBtn);

        genderFemaleBtn = new UIColoredImageButton(Main.Assets.Request<Texture2D>("Images/UI/CharCreation/ClothStyleFemale"), isSmall: false);
        genderFemaleBtn.Left.Set(368, 0);
        genderFemaleBtn.Top.Set(112, 0);
        genderFemaleBtn.OnLeftMouseDown += (_, _) =>
        {
            if (previewPlayer == null) return;
            previewPlayer.Male = false;
            UpdateGenderButtons();
            SoundEngine.PlaySound(SoundID.MenuTick);
        };
        clothingPane.Append(genderFemaleBtn);

        var genderHint = new UIText("上方直接点选 10 种原生身体/服装样式，下方快捷切换性别", 0.74f)
        {
            TextColor = new Color(156, 174, 202),
            IgnoresMouseInteraction = true
        };
        genderHint.Left.Set(74, 0);
        genderHint.Top.Set(172, 0);
        clothingPane.Append(genderHint);

        UpdateGenderButtons();
    }

    private void BuildHairstylesPane()
    {
        hairstylesPane = new UIElement();
        hairstylesPane.Width.Set(0, 1f);
        hairstylesPane.Height.Set(0, 1f);
        hairstylesPane.SetPadding(0);

        var list = new UIList();
        list.Width.Set(-24, 1f);
        list.Height.Set(-6, 1f);
        list.Top.Set(4, 0);
        list.SetPadding(2);
        hairstylesPane.Append(list);

        var scrollbar = new UIScrollbar();
        scrollbar.HAlign = 1f;
        scrollbar.Top.Set(8, 0);
        scrollbar.Height.Set(-16, 1f);
        scrollbar.SetView(100f, 1000f);
        list.SetScrollbar(scrollbar);
        hairstylesPane.Append(scrollbar);

        const int columns = 10;
        int total = creationHairstyles.Count;
        int rows = (total + columns - 1) / columns;

        var grid = new UIElement();
        grid.Width.Set(0, 1f);
        grid.Height.Set(rows * 48 + 8, 0);
        grid.SetPadding(0);
        list.Add(grid);

        for (int i = 0; i < total; i++)
        {
            int hairId = creationHairstyles[i];
            var hairBtn = new UIHairStyleButton(previewPlayer!, hairId);
            hairBtn.Left.Set((i % columns) * 48 + 10, 0);
            hairBtn.Top.Set((i / columns) * 48 + 2, 0);
            hairBtn.SkipRenderingContent(i / columns);
            hairBtn.OnLeftMouseDown += (_, _) => SetStatus($"已选择发型 #{hairId + 1}", isError: false);
            grid.Append(hairBtn);
        }
    }

    private void BuildHslPane()
    {
        hslPane = new UIElement();
        hslPane.Width.Set(0, 1f);
        hslPane.Height.Set(0, 1f);
        hslPane.SetPadding(0);

        var sliderBox = new UIPanel { BackgroundColor = CardBg, BorderColor = CardBorder };
        sliderBox.Width.Set(340, 0);
        sliderBox.Height.Set(118, 0);
        sliderBox.HAlign = 0.5f;
        sliderBox.Top.Set(14, 0);
        sliderBox.SetPadding(0);
        sliderBox.PaddingTop = 6;
        hslPane.Append(sliderBox);

        sliderBox.Append(CreateHslSlider(HslSliderId.Hue, 4));
        sliderBox.Append(CreateHslSlider(HslSliderId.Saturation, 38));
        sliderBox.Append(CreateHslSlider(HslSliderId.Luminosity, 72));

        var hexPanel = new UIPanel { BackgroundColor = CardBg, BorderColor = CardBorder };
        hexPanel.Left.Set(304, 0);
        hexPanel.Top.Set(148, 0);
        hexPanel.Width.Set(134, 0);
        hexPanel.Height.Set(34, 0);
        hexPanel.SetPadding(0);
        hslPane.Append(hexPanel);

        hslHexLabel = new UIText("#FFFFFF", 0.88f)
        {
            HAlign = 0.5f,
            VAlign = 0.5f,
            IgnoresMouseInteraction = true
        };
        hexPanel.Append(hslHexLabel);

        var copyHex = new UIColoredImageButton(Main.Assets.Request<Texture2D>("Images/UI/CharCreation/Copy"), isSmall: true);
        copyHex.Left.Set(98, 0);
        copyHex.Top.Set(148, 0);
        copyHex.OnLeftMouseDown += (_, _) => CopyCurrentHex();
        hslPane.Append(copyHex);
        hoverTooltips.Add((copyHex, "复制色值"));

        var pasteHex = new UIColoredImageButton(Main.Assets.Request<Texture2D>("Images/UI/CharCreation/Paste"), isSmall: true);
        pasteHex.Left.Set(142, 0);
        pasteHex.Top.Set(148, 0);
        pasteHex.OnLeftMouseDown += (_, _) => PasteCurrentHex();
        hslPane.Append(pasteHex);
        hoverTooltips.Add((pasteHex, "粘贴色值"));

        var randColor = new UIColoredImageButton(Main.Assets.Request<Texture2D>("Images/UI/CharCreation/Randomize"), isSmall: true);
        randColor.Left.Set(186, 0);
        randColor.Top.Set(148, 0);
        randColor.OnLeftMouseDown += (_, _) => RandomizeCurrentColor();
        hslPane.Append(randColor);
        hoverTooltips.Add((randColor, "随机该颜色"));

        var colorHelp = new UIText("拖动色相 / 饱和度 / 亮度滑块，或复制粘贴十六进制色值", 0.72f)
        {
            TextColor = new Color(152, 172, 202),
            IgnoresMouseInteraction = true
        };
        colorHelp.Left.Set(96, 0);
        colorHelp.Top.Set(192, 0);
        hslPane.Append(colorHelp);
    }

    private UIColoredSlider CreateHslSlider(HslSliderId id, float topPx)
    {
        var slider = new UIColoredSlider(
            LocalizedText.Empty,
            () => GetHslComponent(id),
            value => SetHslComponent(id, value),
            () => { },
            pointAt => GetHslSliderColorAt(id, pointAt),
            Color.Transparent);
        slider.VAlign = 0f;
        slider.HAlign = 0f;
        slider.Width = StyleDimension.FromPixelsAndPercent(-16f, 1f);
        slider.Left.Set(8f, 0f);
        slider.Top.Set(topPx, 0f);
        return slider;
    }

    private void BuildFooter(UIElement root)
    {
        var sep = new UIHorizontalSeparator { Color = DividerColor };
        sep.Left.Set(14, 0);
        sep.Top.Set(ModalHeight - 54, 0);
        sep.Width.Set(ModalWidth - 28, 0);
        root.Append(sep);

        statusLabel = new UIText("", 0.74f)
        {
            TextColor = new Color(156, 178, 210),
            IgnoresMouseInteraction = true
        };
        statusLabel.Left.Set(16, 0);
        statusLabel.Top.Set(ModalHeight - 36, 0);
        root.Append(statusLabel);

        var cancelBtn = new ModalButton("取消", () => true, false, CancelAndClose);
        cancelBtn.Left.Set(ModalWidth - 220, 0);
        cancelBtn.Top.Set(ModalHeight - 42, 0);
        cancelBtn.Width.Set(94, 0);
        cancelBtn.Height.Set(30, 0);
        root.Append(cancelBtn);

        confirmButton = new ModalButton(editMode ? "保存设置" : "确认创建", () => true, confirm: true, ConfirmAndSubmit);
        confirmButton.Left.Set(ModalWidth - 116, 0);
        confirmButton.Top.Set(ModalHeight - 42, 0);
        confirmButton.Width.Set(102, 0);
        confirmButton.Height.Set(30, 0);
        root.Append(confirmButton);
    }

    private void SelectCategory(CategoryId category)
    {
        selectedCategory = category;
        editingName = false;
        UISliderBase.EscapeElements();

        for (int i = 0; i < categoryButtons.Length; i++)
            categoryButtons[i]?.SetSelected(i == (int)category);

        middleHost?.RemoveAllChildren();
        UIElement? next = category switch
        {
            CategoryId.CharInfo => infoPane,
            CategoryId.Clothing => clothingPane,
            CategoryId.HairStyle => hairstylesPane,
            _ => hslPane
        };
        if (next != null) middleHost?.Append(next);

        if (category >= CategoryId.HairColor)
        {
            Color target = GetCurrentCategoryColor();
            currentColorHsl = CompanionAppearanceNative.RgbToScaledHsl(target);
            UpdateHexLabel(target);
        }

        categoryHintText?.SetText(category switch
        {
            CategoryId.CharInfo => "角色名称与配置信息",
            CategoryId.Clothing => "性别与身体服装风格",
            CategoryId.HairStyle => "发型选择（支持滚轮浏览）",
            CategoryId.HairColor => "发色调整",
            CategoryId.Eye => "瞳色调整",
            CategoryId.Skin => "肤色调整",
            CategoryId.Shirt => "上衣颜色调整",
            CategoryId.Undershirt => "内衬颜色调整",
            CategoryId.Pants => "裤子颜色调整",
            CategoryId.Shoes => "鞋子颜色调整",
            _ => ""
        });
        middleHost?.Recalculate();
        SoundEngine.PlaySound(SoundID.MenuTick);
    }

    private Color GetCurrentCategoryColor()
    {
        if (previewPlayer == null) return Color.White;
        return selectedCategory switch
        {
            CategoryId.HairColor => previewPlayer.hairColor,
            CategoryId.Eye => previewPlayer.eyeColor,
            CategoryId.Skin => previewPlayer.skinColor,
            CategoryId.Shirt => previewPlayer.shirtColor,
            CategoryId.Undershirt => previewPlayer.underShirtColor,
            CategoryId.Pants => previewPlayer.pantsColor,
            CategoryId.Shoes => previewPlayer.shoeColor,
            _ => Color.White
        };
    }

    private void ApplyPendingColor(Color color)
    {
        if (previewPlayer == null) return;
        switch (selectedCategory)
        {
            case CategoryId.HairColor: previewPlayer.hairColor = color; break;
            case CategoryId.Eye: previewPlayer.eyeColor = color; break;
            case CategoryId.Skin: previewPlayer.skinColor = color; break;
            case CategoryId.Shirt: previewPlayer.shirtColor = color; break;
            case CategoryId.Undershirt: previewPlayer.underShirtColor = color; break;
            case CategoryId.Pants: previewPlayer.pantsColor = color; break;
            case CategoryId.Shoes: previewPlayer.shoeColor = color; break;
        }
        UpdateColorPickerSwatches();
        UpdateHexLabel(color);
    }

    private float GetHslComponent(HslSliderId id) => id switch
    {
        HslSliderId.Hue => currentColorHsl.X,
        HslSliderId.Saturation => currentColorHsl.Y,
        HslSliderId.Luminosity => currentColorHsl.Z,
        _ => 1f
    };

    private void SetHslComponent(HslSliderId id, float value)
    {
        value = MathHelper.Clamp(value, 0f, 1f);
        switch (id)
        {
            case HslSliderId.Hue: currentColorHsl.X = value; break;
            case HslSliderId.Saturation: currentColorHsl.Y = value; break;
            case HslSliderId.Luminosity: currentColorHsl.Z = value; break;
        }
        ApplyPendingColor(CompanionAppearanceNative.ScaledHslToRgb(currentColorHsl));
    }

    private Color GetHslSliderColorAt(HslSliderId id, float pointAt) => id switch
    {
        HslSliderId.Hue => CompanionAppearanceNative.ScaledHslToRgb(pointAt, 1f, 0.5f),
        HslSliderId.Saturation => CompanionAppearanceNative.ScaledHslToRgb(currentColorHsl.X, pointAt, currentColorHsl.Z),
        HslSliderId.Luminosity => CompanionAppearanceNative.ScaledHslToRgb(currentColorHsl.X, currentColorHsl.Y, pointAt),
        _ => Color.White
    };

    private void UpdateColorPickerSwatches()
    {
        if (previewPlayer == null) return;
        categoryButtons[(int)CategoryId.HairColor]?.SetColor(previewPlayer.hairColor);
        categoryButtons[(int)CategoryId.Eye]?.SetColor(previewPlayer.eyeColor);
        categoryButtons[(int)CategoryId.Skin]?.SetColor(previewPlayer.skinColor);
        categoryButtons[(int)CategoryId.Shirt]?.SetColor(previewPlayer.shirtColor);
        categoryButtons[(int)CategoryId.Undershirt]?.SetColor(previewPlayer.underShirtColor);
        categoryButtons[(int)CategoryId.Pants]?.SetColor(previewPlayer.pantsColor);
        categoryButtons[(int)CategoryId.Shoes]?.SetColor(previewPlayer.shoeColor);
    }

    private void UpdateGenderButtons()
    {
        if (previewPlayer == null) return;
        genderMaleBtn?.SetSelected(previewPlayer.Male);
        genderFemaleBtn?.SetSelected(!previewPlayer.Male);
        categoryButtons[(int)CategoryId.Clothing]?.SetImageWithoutSettingSize(
            Main.Assets.Request<Texture2D>(previewPlayer.Male
                ? "Images/UI/CharCreation/ClothStyleMale"
                : "Images/UI/CharCreation/ClothStyleFemale"));
    }

    private void UpdateHexLabel(Color color)
    {
        hslHexLabel?.SetText(CompanionAppearanceNative.FromXna(color).ToHex());
    }

    private void RandomizeAll()
    {
        if (previewPlayer == null) return;
        CompanionAppearanceNative.RandomizeAppearance(previewPlayer, creationHairstyles);
        UpdateGenderButtons();
        UpdateColorPickerSwatches();
        if (selectedCategory >= CategoryId.HairColor)
        {
            Color color = GetCurrentCategoryColor();
            currentColorHsl = CompanionAppearanceNative.RgbToScaledHsl(color);
            UpdateHexLabel(color);
        }
        SetStatus("已随机生成外观", isError: false);
        SoundEngine.PlaySound(SoundID.MenuTick);
    }

    private void RandomizeCurrentColor()
    {
        currentColorHsl = CompanionAppearanceNative.RandomHslVector();
        ApplyPendingColor(CompanionAppearanceNative.ScaledHslToRgb(currentColorHsl));
        SoundEngine.PlaySound(SoundID.MenuTick);
    }

    private void CopyCurrentHex()
    {
        string hex = CompanionAppearanceNative.FromXna(GetCurrentCategoryColor()).ToHex();
        try { Platform.Get<IClipboard>().Value = hex; } catch { }
        SetStatus($"已复制色值 {hex}", isError: false);
        SoundEngine.PlaySound(SoundID.MenuTick);
    }

    private void PasteCurrentHex()
    {
        string clip = "";
        try { clip = Platform.Get<IClipboard>().Value ?? ""; } catch { }
        if (!RgbColor.TryParseHex(clip, out RgbColor rgb))
        {
            SetStatus("剪贴板不是有效的十六进制色值", isError: true);
            return;
        }
        Color color = CompanionAppearanceNative.ToXna(rgb);
        currentColorHsl = CompanionAppearanceNative.RgbToScaledHsl(color);
        ApplyPendingColor(color);
        SetStatus($"已粘贴色值 {rgb.ToHex()}", isError: false);
        SoundEngine.PlaySound(SoundID.MenuTick);
    }

    private void CopyAppearanceTemplate()
    {
        if (previewPlayer == null) return;
        string json = CompanionAppearanceNative.CaptureFrom(previewPlayer).ToVanillaTemplateJson();
        try { Platform.Get<IClipboard>().Value = json; } catch { }
        SetStatus("已复制原生外观模板", isError: false);
        SoundEngine.PlaySound(SoundID.MenuTick);
    }

    private void PasteAppearanceTemplate()
    {
        if (previewPlayer == null) return;
        string clip = "";
        try { clip = Platform.Get<IClipboard>().Value ?? ""; } catch { }
        CompanionAppearance current = CompanionAppearanceNative.CaptureFrom(previewPlayer);
        if (!CompanionAppearance.TryApplyVanillaTemplateJson(clip, current, CompanionAppearanceNative.MaxHairCount, out CompanionAppearance updated))
        {
            SetStatus("剪贴板不含有效的原生外观模板", isError: true);
            return;
        }
        CompanionAppearanceNative.ApplyTo(previewPlayer, updated);
        UpdateGenderButtons();
        UpdateColorPickerSwatches();
        if (selectedCategory >= CategoryId.HairColor)
        {
            Color c = GetCurrentCategoryColor();
            currentColorHsl = CompanionAppearanceNative.RgbToScaledHsl(c);
            UpdateHexLabel(c);
        }
        SetStatus("已应用剪贴板外观模板", isError: false);
        SoundEngine.PlaySound(SoundID.MenuTick);
    }

    private void SetStatus(string text, bool isError)
    {
        statusNote = text;
        statusIsError = isError;
        if (statusLabel == null) return;
        statusLabel.TextColor = isError ? new Color(246, 128, 128) : new Color(156, 186, 218);
        statusLabel.SetText(text);
    }

    private void SelectRole(CompanionRoleConfig next)
    {
        if (editMode && Probe.MirrorModeSwitchBlocked && next.Mode != initialRole.Mode)
        {
            SetStatus("当前处于 Boss 战、事件或持续攻击期间，暂不可切换模式。", isError: true);
            SoundEngine.PlaySound(SoundID.MenuTick);
            return;
        }
        selectedRole = next;
        RefreshRoleControls();
        SetStatus($"已选择「{selectedRole.DisplayName}」模式", isError: false);
        SoundEngine.PlaySound(SoundID.MenuTick);
    }

    private void RefreshRoleControls()
    {
        bool blocked = editMode && Probe.MirrorModeSwitchBlocked;
        if (combatModeCard != null)
        {
            combatModeCard.Selected = selectedRole.IsCombat;
            combatModeCard.Locked = blocked && !initialRole.IsCombat;
        }
        if (logisticsModeCard != null)
        {
            logisticsModeCard.Selected = selectedRole.IsLogistics;
            logisticsModeCard.Locked = blocked && !initialRole.IsLogistics;
        }
        if (roleDetailLine1 != null)
        {
            roleDetailLine1.SetText(selectedRole.IsCombat
                ? "战斗权限：允许主动攻击、Boss 战与自动自卫；保留全部采集/制作/仓储/施工。"
                : "战斗权限：禁止攻击与反击，保留正常受伤、治疗、避险撤退与全部后勤能力。");
        }
        if (roleDetailLine2 != null)
        {
            if (blocked)
            {
                roleDetailLine2.TextColor = new Color(246, 178, 96);
                roleDetailLine2.SetText("当前处于 Boss 战、入侵事件或持续攻击中：暂不可切换模式（仍可保存外观）。");
            }
            else
            {
                roleDetailLine2.TextColor = new Color(152, 174, 206);
                roleDetailLine2.SetText(selectedRole.CountInDifficultyScaling
                    ? "难度统计：按原生规则计入适用 Boss/入侵人数；切换后仅对后续新生成生效。"
                    : "难度统计：从适用 Boss/入侵人数缩放中排除；切换后不修改已存在 Boss 血量。");
            }
        }
    }

    private void CancelAndClose()
    {
        SoundEngine.PlaySound(SoundID.MenuClose);
        Close();
    }

    private void ConfirmAndSubmit()
    {
        if (previewPlayer == null) return;
        editingName = false;
        previewPlayer.name = nameDraft;
        CompanionAppearance candidate = CompanionAppearanceNative.CaptureFrom(previewPlayer) with { Name = nameDraft };
        if (!candidate.TryValidate(CompanionAppearanceNative.MaxHairCount, out CompanionAppearance validated, out string? error))
        {
            SetStatus(error ?? "外观配置无效。", isError: true);
            SelectCategory(CategoryId.CharInfo);
            return;
        }
        if (editMode)
        {
            if (!Probe.CanControlActor)
            {
                SetStatus("当前已失去队友控制权，无法保存。", isError: true);
                return;
            }
            if (selectedRole.Mode != initialRole.Mode && Probe.MirrorModeSwitchBlocked)
            {
                SetStatus("当前处于 Boss 战、事件或持续攻击期间，暂不可切换模式。", isError: true);
                SelectCategory(CategoryId.CharInfo);
                return;
            }
            Probe.RequestEditAppearance(validated, selectedRole);
        }
        else
        {
            if (Probe.HasActor)
            {
                SetStatus("AI 队友已存在，请从控制面板点击「角色设置」进行编辑。", isError: true);
                return;
            }
            Probe.RequestCreateCustom(validated, selectedRole);
        }
        SoundEngine.PlaySound(SoundID.MenuTick);
        Close();
    }

    public override void Update(GameTime gameTime)
    {
        if (!isOpen) return;

        // Auto-close if world state invalidated the modal's target.
        if (editMode && !Probe.CanControlActor)
        {
            Close();
            return;
        }
        if (!editMode && Probe.HasActor)
        {
            Close();
            return;
        }

        base.Update(gameTime);
        Main.LocalPlayer.mouseInterface = true;

        bool escDown = Main.keyState.IsKeyDown(Keys.Escape);
        bool escJustPressed = escDown && !escWasDown;
        escWasDown = escDown;

        if (Main.drawingPlayerChat || (Main.mouseLeft && Main.mouseLeftRelease && nameInputBox?.IsMouseHovering != true))
            editingName = false;
        if (editingName)
        {
            nameInputTick = Main.GameUpdateCount;
            PlayerInput.WritingText = true;
            Main.instance.HandleIME();
            string next = CompanionAppearance.SanitizeNameInput(Main.GetInputText(nameDraft));
            if (next != nameDraft)
            {
                nameDraft = next;
                if (previewPlayer != null)
                    previewPlayer.name = nameDraft.Trim().Length > 0 ? nameDraft.Trim() : CompanionAppearance.DefaultName;
            }
            if (Main.inputTextEscape || Main.inputTextEnter)
                editingName = false;
        }
        else if (escJustPressed)
        {
            CancelAndClose();
            return;
        }

        if (nameDisplayLabel != null)
        {
            string shown = nameDraft + (editingName ? "|" : "");
            nameDisplayLabel.TextColor = nameDraft.Length == 0 && !editingName
                ? new Color(138, 152, 178) : new Color(246, 242, 230);
            nameDisplayLabel.SetText(shown.Length == 0 ? "点击输入角色名称" : shown);
        }
        nameCountLabel?.SetText($"{nameDraft.Trim().Length}/{CompanionAppearance.MaxNameLength}");
        previewNameText?.SetText(string.IsNullOrWhiteSpace(nameDraft) ? "（未命名）" : nameDraft.Trim());
        if (editMode) RefreshRoleControls();
    }

    public override void Draw(SpriteBatch spriteBatch)
    {
        if (!isOpen) return;
        base.Draw(spriteBatch);
        foreach (var (element, tip) in hoverTooltips)
        {
            if (element.Parent != null && element.IsMouseHovering)
            {
                DynamicSpriteFont font = FontAssets.MouseText.Value;
                Vector2 pos = new(Main.mouseX + 14, Main.mouseY + 14);
                Vector2 size = font.MeasureString(tip) * 0.8f;
                if (pos.X + size.X > Main.screenWidth - 10) pos.X = Main.screenWidth - size.X - 10;
                if (pos.Y + size.Y > Main.screenHeight - 10) pos.Y = Main.screenHeight - size.Y - 10;
                Utils.DrawBorderStringFourWay(spriteBatch, font, tip, pos.X, pos.Y,
                    new Color(246, 242, 228), Color.Black, Vector2.Zero, 0.8f);
                break;
            }
        }
    }

    private sealed class ModalFrame : UIElement
    {
        private readonly Color bg, border, accent;
        public ModalFrame(Color bg, Color border, Color accent) { this.bg = bg; this.border = border; this.accent = accent; }

        protected override void DrawSelf(SpriteBatch sb)
        {
            Texture2D px = TextureAssets.MagicPixel.Value;
            // Subtle backdrop scrim to focus modal interaction without obscuring the world completely.
            sb.Draw(px, new Rectangle(0, 0, Main.screenWidth, Main.screenHeight), new Color(6, 10, 18, 130));

            Rectangle r = GetDimensions().ToRectangle();
            sb.Draw(px, new Rectangle(r.X + 4, r.Y + 4, r.Width, r.Height), new Color(0, 0, 0, 120));
            sb.Draw(px, r, bg);
            sb.Draw(px, new Rectangle(r.X + 1, r.Y + 1, r.Width - 2, HeaderHeight - 1), new Color(25, 34, 52, 240));
            sb.Draw(px, new Rectangle(r.X + 1, r.Y + HeaderHeight, r.Width - 2, 1), DividerColor);
            sb.Draw(px, new Rectangle(r.X + 1, r.Y + 1, r.Width - 2, 2), accent * 0.9f);
            sb.Draw(px, new Rectangle(r.X + 9, r.Y + 13, 3, 15), accent);
            CompanionSpeech.DrawBorder(sb, px, r, border);
        }
    }

    private sealed class ModalButton : UIElement
    {
        private readonly string caption;
        private readonly Func<bool> enabled;
        private readonly bool confirm;

        public ModalButton(string caption, Func<bool> enabled, bool confirm, Action onClick)
        {
            this.caption = caption;
            this.enabled = enabled;
            this.confirm = confirm;
            OnLeftClick += (_, _) => { if (enabled()) onClick(); };
        }

        protected override void DrawSelf(SpriteBatch sb)
        {
            Rectangle r = GetDimensions().ToRectangle();
            Texture2D px = TextureAssets.MagicPixel.Value;
            bool ok = enabled();
            Color bg = !ok ? new Color(27, 32, 43)
                : confirm ? (IsMouseHovering ? BtnConfirmHover : BtnConfirmIdle)
                : (IsMouseHovering ? BtnHover : BtnIdle);
            Color border = !ok ? new Color(46, 54, 68)
                : confirm ? BtnConfirmBorder
                : (IsMouseHovering ? new Color(120, 152, 198) : new Color(74, 96, 130));
            sb.Draw(px, r, bg);
            CompanionSpeech.DrawBorder(sb, px, r, border);

            DynamicSpriteFont font = FontAssets.MouseText.Value;
            const float scale = 0.78f;
            Vector2 size = font.MeasureString(caption) * scale;
            Color text = !ok ? new Color(106, 114, 128) : new Color(240, 245, 252);
            Utils.DrawBorderStringFourWay(sb, font, caption,
                r.X + (r.Width - size.X) * 0.5f, r.Y + (r.Height - size.Y) * 0.5f + 1f,
                text, new Color(10, 14, 22), Vector2.Zero, scale);
        }
    }

    private sealed class RoleModeCard : UIElement
    {
        private readonly string title;
        private readonly string subtitle;
        private readonly Color accent;
        public bool Selected;
        public bool Locked;

        public RoleModeCard(string title, string subtitle, Color accent, Action onClick)
        {
            this.title = title;
            this.subtitle = subtitle;
            this.accent = accent;
            OnLeftClick += (_, _) => onClick();
        }

        protected override void DrawSelf(SpriteBatch sb)
        {
            Rectangle r = GetDimensions().ToRectangle();
            Texture2D px = TextureAssets.MagicPixel.Value;
            Color bg = Locked ? new Color(24, 28, 38)
                : Selected ? new Color(36, 52, 74)
                : IsMouseHovering ? new Color(32, 44, 64)
                : new Color(24, 33, 49);
            Color border = Locked ? new Color(50, 58, 72)
                : Selected ? accent
                : IsMouseHovering ? new Color(104, 134, 174)
                : CardBorder;
            sb.Draw(px, r, bg);
            CompanionSpeech.DrawBorder(sb, px, r, border);
            if (Selected)
                sb.Draw(px, new Rectangle(r.X + 1, r.Y + 1, 4, r.Height - 2), accent);

            DynamicSpriteFont font = FontAssets.MouseText.Value;
            Color titleColor = Locked ? new Color(122, 130, 144) : Selected ? new Color(248, 244, 228) : new Color(216, 226, 240);
            Color subColor = Locked ? new Color(98, 106, 120) : Selected ? accent : new Color(148, 168, 196);
            Utils.DrawBorderStringFourWay(sb, font, title + (Selected ? " ✓" : ""), r.X + 10, r.Y + 4,
                titleColor, new Color(10, 14, 22), Vector2.Zero, 0.78f);
            Utils.DrawBorderStringFourWay(sb, font, subtitle, r.X + 10, r.Y + 24,
                subColor, new Color(10, 14, 22), Vector2.Zero, 0.64f);
        }
    }
}
