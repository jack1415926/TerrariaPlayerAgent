using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using ReLogic.Graphics;
using Terraria;
using Terraria.GameContent;
using Terraria.GameContent.UI.Elements;
using Terraria.GameInput;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.UI;

namespace TerrariaPlayerAgent.Common;

public sealed class MultiplayerControlPanel : ModSystem
{
    internal static ModKeybind? ToggleKey;
    internal static ModKeybind? CompanionChatKey;
    private UserInterface? ui;
    private UserInterface? appearanceUi;
    private ControlState? panel;
#if TPA_LIVE
    internal void LiveDraft(string text) => (panel ??= new ControlState()).LiveDraft(text);
#endif
    private CompanionAppearanceModal? appearanceModal;
    private GameTime time = new();

    public override void Load()
    {
        if (Main.dedServ) return;
        ToggleKey = KeybindLoader.RegisterKeybind(Mod, "AI控制面板", "O");
        CompanionChatKey = KeybindLoader.RegisterKeybind(Mod, "切换队友聊天", "P");
        ui = new UserInterface();
        appearanceUi = new UserInterface();
        On_Main.DoUpdate_HandleChat += HandleNativeChat;
    }

    public override void Unload()
    {
        if (!Main.dedServ) On_Main.DoUpdate_HandleChat -= HandleNativeChat;
        ToggleKey = CompanionChatKey = null;
    }

    private void HandleNativeChat(On_Main.orig_DoUpdate_HandleChat orig)
    {
        if (Main.netMode == NetmodeID.MultiplayerClient && !Main.drawingPlayerChat &&
            (panel?.OwnsTextInput == true || appearanceModal?.OwnsTextInput == true))
        {
            PlayerInput.WritingText = true;
            return;
        }
        orig();
    }
    public override void OnWorldUnload()
    {
        panel?.ResetInput();
        appearanceModal?.Close();
        ui?.SetState(null);
        appearanceUi?.SetState(null);
    }

    internal void OpenCreateModal()
    {
        if (appearanceUi == null || Main.netMode != NetmodeID.MultiplayerClient || Main.gameMenu) return;
        appearanceModal ??= new CompanionAppearanceModal();
        appearanceModal.OpenCreate();
        appearanceUi.SetState(appearanceModal);
    }

    internal void OpenEditModal()
    {
        if (appearanceUi == null || Main.netMode != NetmodeID.MultiplayerClient || Main.gameMenu) return;
        var probe = ModContent.GetInstance<MultiplayerProbe>();
        if (!probe.CanControlActor) return;
        appearanceModal ??= new CompanionAppearanceModal();
        appearanceModal.OpenEdit(probe.MirrorAppearance, probe.MirrorRole);
        appearanceUi.SetState(appearanceModal);
    }

    internal bool IsAppearanceModalOpen => appearanceModal?.IsOpen == true;

    internal void Toggle()
    {
        if (ui == null || Main.netMode != NetmodeID.MultiplayerClient || Main.gameMenu) return;
        if (appearanceModal?.IsOpen == true) return;
        panel?.Toggle();
    }

    public override void UpdateUI(GameTime gameTime)
    {
        time = gameTime;
        if (ui == null || Main.netMode != NetmodeID.MultiplayerClient || Main.gameMenu) return;
        if (appearanceModal?.IsOpen == true)
        {
            appearanceUi?.Update(gameTime);
            return;
        }
        if (appearanceUi?.CurrentState != null) appearanceUi.SetState(null);
        if (ui.CurrentState == null) ui.SetState(panel ??= new ControlState());
        ui.Update(gameTime);
    }

    public override void ModifyInterfaceLayers(List<GameInterfaceLayer> layers)
    {
        int index = layers.FindIndex(layer => layer.Name == "Vanilla: Mouse Text");
        if (index < 0) return;
        layers.Insert(index, new LegacyGameInterfaceLayer("TerrariaPlayerAgent: 控制面板", () =>
        {
            if (Main.netMode == NetmodeID.MultiplayerClient)
            {
                ui?.Draw(Main.spriteBatch, time);
                if (appearanceModal?.IsOpen == true)
                    appearanceUi?.Draw(Main.spriteBatch, time);
                var probe = ModContent.GetInstance<MultiplayerProbe>();
                if (Main.drawingPlayerChat && probe.CanControlActor && probe.CompanionChatMode)
                {
                    string chatTag = probe.ActorName.Length > 0 ? $"队友私聊 · {probe.ActorName}" : "队友私聊";
                    Utils.DrawBorderString(Main.spriteBatch, chatTag, new Vector2(12, Main.screenHeight / Main.UIScale - 56),
                        Color.LightCyan, 0.8f);
                }
            }
            return true;
        }, InterfaceScaleType.UI));
    }

    private enum PanelPage { Overview, Inventory, History }
    private enum HistoryFilter { All, ChatOnly, AmbientOnly }

    internal static string Composition => ReLogic.OS.Platform.Get<ReLogic.Localization.IME.IImeService>().CompositionString ?? "";

    internal static string VisibleDraft(string value, bool editing, float width, float scale)
    {
        string text = editing ? value + Composition + "|" : value;
        var font = FontAssets.MouseText.Value;
        int start = Math.Max(0, text.Length - 80);
        while (start < text.Length && (char.IsLowSurrogate(text[start]) ||
            font.MeasureString(text[start..]).X * scale > width)) start++;
        return text[start..];
    }

    internal static void DrawCandidates(UIElement field)
    {
        var bounds = field.GetDimensions();
        Main.instance.DrawWindowsIMEPanel(new Vector2(bounds.X + bounds.Width / 2, bounds.Y - 4), 0.5f);
    }

    private sealed class ControlState : UIState
    {
        // Lantern-brass & deep slate palette grounded in Terraria's night/UI aesthetic.
        private static readonly Color PanelBg = new(18, 24, 36, 244);
        private static readonly Color PanelBorder = new(76, 98, 132);
        private static readonly Color Brass = new(214, 180, 108);
        private static readonly Color CardBg = new(26, 35, 52, 232);
        private static readonly Color CardBorder = new(56, 74, 104);
        private static readonly Color DividerColor = new(54, 70, 98, 170);

        private static readonly Color BtnIdle = new(37, 51, 75);
        private static readonly Color BtnHover = new(53, 73, 106);
        private static readonly Color BtnDisabled = new(27, 32, 43);
        private static readonly Color BtnBorder = new(74, 96, 130);
        private static readonly Color DangerIdle = new(102, 41, 48);
        private static readonly Color DangerHover = new(134, 54, 64);
        private static readonly Color DangerBorder = new(182, 86, 96);

        private static readonly string[] TeamNames = ["无", "红", "绿", "蓝", "黄", "粉"];
        private static readonly Color[] TeamSwatches =
        [
            new(138, 150, 170), new(226, 86, 86), new(84, 198, 118),
            new(86, 154, 236), new(234, 196, 78), new(226, 114, 188)
        ];

        private const int PanelWidth = 392;
        private const int HeaderHeight = 40;
        private const int PageSize = 6;

        private readonly List<StyledButton> styledButtons = new();
        private SlatePanel box = null!;
        private UIText panelTitle = null!;
        private LauncherPill launcher = null!;
        private UIElement headerDrag = null!;
        private readonly UIElement overviewPage = new(), inventoryPage = new(), historyPage = new();
        private PanelPage activePage = PanelPage.Overview;
        private bool dragging;
        private Vector2 dragOffset;

        private TabButton tabOverview = null!, tabInventory = null!, tabHistory = null!;

        // Overview
        private VitalsCard vitalsCard = null!;
        private readonly TeamChip[] teamChips = new TeamChip[6];
        private readonly List<UIElement> testControls = new();
        private UIText healthStatus = null!;
        private int health = 10;

        // Inventory
        private readonly ItemRowElement[] itemRows = new ItemRowElement[PageSize];
        private UIText inventoryMeta = null!;
        private TabButton bagSubTab = null!, equipSubTab = null!;
        private int invPage, selectedSlot = -1;
        private bool viewingEquipment;
        private HeldItemWire[] visibleItems = [];

        // History
        private HistoryFeedElement historyFeed = null!;
        private UIText historyMeta = null!;
        private TabButton filterAllBtn = null!, filterChatBtn = null!, filterAmbientBtn = null!;
        private HistoryFilter historyFilter = HistoryFilter.All;
        private int historyScroll;
        private string draft = "";
        private bool composing;
        private ulong? textInputTick;
        private UIText draftLabel = null!;

        private static MultiplayerProbe Probe => ModContent.GetInstance<MultiplayerProbe>();
        private static CompanionSpeech Speech => ModContent.GetInstance<CompanionSpeech>();

        public override void OnInitialize()
        {
            launcher = new LauncherPill();
            launcher.Left.Set(24, 0);
            launcher.Top.Set(102, 0);
            launcher.Width.Set(108, 0);
            launcher.Height.Set(28, 0);
            launcher.OnLeftClick += (_, _) => Toggle();
            Append(launcher);

            box = new SlatePanel(PanelBg, PanelBorder, Brass);
            box.SetPadding(0);
            box.Left.Set(24, 0);
            box.Top.Set(138, 0);
            box.Width.Set(PanelWidth, 0);

            headerDrag = new UIElement();
            headerDrag.Width.Set(PanelWidth - 224, 0);
            headerDrag.Height.Set(HeaderHeight, 0);
            headerDrag.OnLeftMouseDown += (evt, _) =>
            {
                dragging = true;
                dragOffset = new Vector2(evt.MousePosition.X - box.Left.Pixels, evt.MousePosition.Y - box.Top.Pixels);
            };
            headerDrag.OnLeftMouseUp += (_, _) => dragging = false;
            box.Append(headerDrag);

            panelTitle = new UIText("AI 队友", 0.92f) { TextColor = new Color(242, 236, 222), IgnoresMouseInteraction = true };
            panelTitle.Left.Set(16, 0);
            panelTitle.Top.Set(11, 0);
            box.Append(panelTitle);

            tabOverview = AddHeaderTab("总览", 168, 56, () => SwitchPage(PanelPage.Overview), () => true);
            tabInventory = AddHeaderTab("物品", 228, 56, () => SwitchPage(PanelPage.Inventory), () => activePage == PanelPage.Inventory || Owner());
            tabHistory = AddHeaderTab("记录", 288, 56, () => SwitchPage(PanelPage.History), () => true);

            var closeBtn = AddButton(box, "×", 352, 7, 28, 26, Toggle, () => true);
            closeBtn.SetFontScale(0.95f);

            foreach (var page in new[] { overviewPage, inventoryPage, historyPage })
            {
                page.Top.Set(HeaderHeight, 0);
                page.Width.Set(0, 1);
                page.Height.Set(-HeaderHeight, 1);
            }

            BuildOverviewPage();
            BuildInventoryPage();
            BuildHistoryPage();
            SwitchPage(PanelPage.Overview);
        }

        private void BuildOverviewPage()
        {
            vitalsCard = new VitalsCard();
            vitalsCard.Left.Set(12, 0);
            vitalsCard.Top.Set(10, 0);
            vitalsCard.Width.Set(PanelWidth - 24, 0);
            vitalsCard.Height.Set(74, 0);
            overviewPage.Append(vitalsCard);

            // Primary tactical commands (one-click access)
            AddButton(overviewPage, "跟随", 12, 94, 86, 30, () => Probe.RequestGoal("跟随我"), Alive);
            AddButton(overviewPage, "等候", 104, 94, 86, 30, () => Probe.RequestGoal("原地等候"), Alive);
            AddButton(overviewPage, "回来", 196, 94, 86, 30, () => Probe.RequestGoal("回来"), Alive);
            AddButton(overviewPage, "停止", 288, 94, 92, 30, () => Probe.Request("stop"), Owner, danger: true);

            // Lifecycle, appearance & diagnostics
            AddButton(overviewPage, "新建", 12, 132, 70, 28, () => ModContent.GetInstance<MultiplayerControlPanel>().OpenCreateModal(), () => !Probe.HasActor);
            AddButton(overviewPage, "恢复", 86, 132, 70, 28, () => Probe.Request("spawn"), () => !Probe.HasActor);
            AddButton(overviewPage, "角色设置", 160, 132, 84, 28, () => ModContent.GetInstance<MultiplayerControlPanel>().OpenEditModal(), Owner);
            AddButton(overviewPage, "状态", 248, 132, 64, 28, () => Probe.Request("status"), () => true);
            AddButton(overviewPage, "诊断", 316, 132, 64, 28, () =>
            {
                Probe.StartDisplayDiagnostics();
                Probe.Request("combat");
            }, Owner);

            // Team selector strip
            var teamLabel = new UIText("队伍", 0.78f) { TextColor = new Color(168, 184, 210), IgnoresMouseInteraction = true };
            teamLabel.Left.Set(14, 0);
            teamLabel.Top.Set(173, 0);
            overviewPage.Append(teamLabel);

            for (int i = 0; i < TeamNames.Length; i++)
            {
                int team = i;
                var chip = new TeamChip(TeamNames[i], TeamSwatches[i]);
                chip.Left.Set(58 + 54 * i, 0);
                chip.Top.Set(168, 0);
                chip.Width.Set(50, 0);
                chip.Height.Set(26, 0);
                chip.OnLeftClick += (_, _) => { if (Owner()) Probe.Request("team", team); };
                overviewPage.Append(chip);
                teamChips[i] = chip;
            }

            AddButton(overviewPage, "指令模式", 12, 202, 84, 28, () => Probe.RequestGoal("指令模式"), Alive);
            AddButton(overviewPage, "建议模式", 100, 202, 84, 28, () => Probe.RequestGoal("建议模式"), Alive);
            AddButton(overviewPage, "自主协助", 188, 202, 96, 28, () => Probe.RequestGoal("自主协助模式"), Alive);
            AddButton(overviewPage, "自主状态", 288, 202, 92, 28, () => Probe.RequestGoal("自主状态"), Alive);

            // Test-only controls (mounted dynamically only when PanelTestControls is enabled)
            var divider = new Hairline(DividerColor);
            divider.Left.Set(12, 0);
            divider.Top.Set(238, 0);
            divider.Width.Set(PanelWidth - 24, 0);
            divider.Height.Set(1, 0);
            testControls.Add(divider);

            healthStatus = new UIText("", 0.76f) { TextColor = new Color(188, 198, 216), IgnoresMouseInteraction = true };
            healthStatus.Left.Set(14, 0);
            healthStatus.Top.Set(246, 0);
            testControls.Add(healthStatus);

            testControls.Add(AddButton(overviewPage, "−", 12, 268, 42, 26, () => Adjust(-1), TestAlive));
            testControls.Add(AddButton(overviewPage, "+", 58, 268, 42, 26, () => Adjust(1), TestAlive));
            testControls.Add(AddButton(overviewPage, "应用", 106, 268, 66, 26, () => Probe.Request("test_health", health), TestAlive));
            testControls.Add(AddButton(overviewPage, "10 HP", 178, 268, 98, 26, () => Probe.Request("test_health", Math.Min(10, Probe.PanelMaxLife)), TestAlive));
            testControls.Add(AddButton(overviewPage, "满血", 282, 268, 98, 26, () => Probe.Request("test_health", Probe.PanelMaxLife), TestAlive));
            testControls.Add(AddButton(overviewPage, "测试死亡", 12, 300, 180, 26, () => Probe.Request("test_death"), TestAlive, danger: true));
            testControls.Add(AddButton(overviewPage, "立即重生", 200, 300, 180, 26, () => Probe.Request("test_respawn"), () => Probe.PanelTestControls && Probe.PanelDead));

            foreach (var element in testControls) element.Remove();
        }

        private void BuildInventoryPage()
        {
            bagSubTab = new TabButton("背包", () => ChangeInventoryTab(false), Owner);
            bagSubTab.Left.Set(12, 0);
            bagSubTab.Top.Set(10, 0);
            bagSubTab.Width.Set(68, 0);
            bagSubTab.Height.Set(26, 0);
            inventoryPage.Append(bagSubTab);

            equipSubTab = new TabButton("装备", () => ChangeInventoryTab(true), Owner);
            equipSubTab.Left.Set(84, 0);
            equipSubTab.Top.Set(10, 0);
            equipSubTab.Width.Set(68, 0);
            equipSubTab.Height.Set(26, 0);
            inventoryPage.Append(equipSubTab);

            inventoryMeta = new UIText("", 0.78f) { TextColor = new Color(166, 184, 212), IgnoresMouseInteraction = true };
            inventoryMeta.Left.Set(164, 0);
            inventoryMeta.Top.Set(15, 0);
            inventoryPage.Append(inventoryMeta);

            AddButton(inventoryPage, "刷新", 316, 10, 64, 26, RefreshInventory, Owner);

            for (int row = 0; row < PageSize; row++)
            {
                int index = row;
                var itemRow = new ItemRowElement();
                itemRow.Left.Set(12, 0);
                itemRow.Top.Set(44 + 31 * row, 0);
                itemRow.Width.Set(PanelWidth - 24, 0);
                itemRow.Height.Set(28, 0);
                itemRow.OnLeftClick += (_, _) =>
                {
                    if (!Owner()) return;
                    int i = invPage * PageSize + index;
                    selectedSlot = i < visibleItems.Length && visibleItems[i].Type > 0 ? visibleItems[i].Slot : -1;
                };
                inventoryPage.Append(itemRow);
                itemRows[row] = itemRow;
            }

            AddButton(inventoryPage, "上一页", 12, 236, 72, 26, () => ChangeInvPage(-1), () => Owner() && invPage > 0);
            AddButton(inventoryPage, "下一页", 90, 236, 72, 26, () => ChangeInvPage(1), () => Owner() && (invPage + 1) * PageSize < visibleItems.Length);

            AddButton(inventoryPage, "整理背包", 176, 236, 96, 26, () => Probe.RequestGoal("整理背包"), Owner);
            AddButton(inventoryPage, "快速堆叠", 278, 236, 102, 26, () => Probe.RequestGoal("快速堆叠"), Owner);
            AddButton(inventoryPage, "手持", 12, 270, 68, 28, () => ItemAction("hand"), () => CanBagItemAction());
            AddButton(inventoryPage, "穿戴", 86, 270, 68, 28, () => ItemAction("equip"), () => CanBagItemAction());
            AddButton(inventoryPage, "使用", 160, 270, 68, 28, () => ItemAction("use"), () => CanBagItemAction());
            AddButton(inventoryPage, "卸下", 234, 270, 68, 28, () => ItemAction("remove"), () => CanEquipRemoveAction());
            AddButton(inventoryPage, "取一件", 308, 270, 72, 28, () => ItemAction("drop"), () => CanBagItemAction());

            AddButton(inventoryPage, "共享权限", 12, 304, 180, 26, () => Probe.RequestGoal("共享授权"), Owner);
            AddButton(inventoryPage, "撤销共享", 200, 304, 180, 26, () => Probe.RequestGoal("撤销共享授权"), Owner);
        }

        private void BuildHistoryPage()
        {
            filterAllBtn = new TabButton("全部", () => SetHistoryFilter(HistoryFilter.All), () => true);
            filterAllBtn.Left.Set(12, 0);
            filterAllBtn.Top.Set(10, 0);
            filterAllBtn.Width.Set(56, 0);
            filterAllBtn.Height.Set(26, 0);
            historyPage.Append(filterAllBtn);

            filterChatBtn = new TabButton("对话", () => SetHistoryFilter(HistoryFilter.ChatOnly), () => true);
            filterChatBtn.Left.Set(72, 0);
            filterChatBtn.Top.Set(10, 0);
            filterChatBtn.Width.Set(56, 0);
            filterChatBtn.Height.Set(26, 0);
            historyPage.Append(filterChatBtn);

            filterAmbientBtn = new TabButton("环境", () => SetHistoryFilter(HistoryFilter.AmbientOnly), () => true);
            filterAmbientBtn.Left.Set(132, 0);
            filterAmbientBtn.Top.Set(10, 0);
            filterAmbientBtn.Width.Set(56, 0);
            filterAmbientBtn.Height.Set(26, 0);
            historyPage.Append(filterAmbientBtn);

            historyMeta = new UIText("", 0.76f) { TextColor = new Color(156, 174, 202), IgnoresMouseInteraction = true };
            historyMeta.Left.Set(202, 0);
            historyMeta.Top.Set(15, 0);
            historyPage.Append(historyMeta);

            AddButton(historyPage, "清空", 320, 10, 60, 26, () =>
            {
                Speech.ClearHistory();
                historyScroll = 0;
            }, () => Speech.History.Count > 0);

            historyFeed = new HistoryFeedElement();
            historyFeed.Left.Set(12, 0);
            historyFeed.Top.Set(44, 0);
            historyFeed.Width.Set(PanelWidth - 24, 0);
            historyFeed.Height.Set(200, 0);
            historyFeed.OnScrollWheel += (evt, _) =>
            {
                int delta = evt.ScrollWheelValue > 0 ? 1 : -1;
                ScrollHistory(delta);
            };
            historyPage.Append(historyFeed);

            AddButton(historyPage, "较新", 12, 250, 72, 26, () => ScrollHistory(-3), () => historyScroll > 0);
            AddButton(historyPage, "较早", 90, 250, 72, 26, () => ScrollHistory(3), () => historyScroll < historyFeed.MaxScroll);
            AddButton(historyPage, "切换聊天模式", 248, 250, 132, 26, () => Probe.ToggleCompanionChat(), Owner);

            var input = new UIPanel { BackgroundColor = CardBg, BorderColor = CardBorder };
            input.Left.Set(12, 0);
            input.Top.Set(284, 0);
            input.Width.Set(292, 0);
            input.Height.Set(32, 0);
            input.SetPadding(0);
            input.OnLeftClick += (_, _) =>
            {
                if (!Owner()) return;
                composing = true;
                Main.clrInput();
            };
            draftLabel = new UIText("点击输入队友消息", 0.8f) { IgnoresMouseInteraction = true };
            draftLabel.Left.Set(8, 0);
            draftLabel.Top.Set(7, 0);
            input.Append(draftLabel);
            historyPage.Append(input);
            AddButton(historyPage, "发送", 312, 284, 68, 32, SendDraft, () => Owner() && draft.Trim().Length > 0);
            AddButton(historyPage, "确认", 12, 322, 72, 26, () => Probe.RequestCompanionMessage("确认"),
                () => Alive() && Probe.ConfirmationToken.Length != 0);
            AddButton(historyPage, "取消提议", 90, 322, 104, 26, () => Probe.RequestCompanionMessage("取消提议"),
                () => Owner() && Probe.ConfirmationToken.Length != 0);
            AddButton(historyPage, "停止任务", 200, 322, 104, 26, () => Probe.Request("stop"), Owner, danger: true);
        }

        private TabButton AddHeaderTab(string label, int x, int width, Action onClick, Func<bool> enabled)
        {
            var tab = new TabButton(label, onClick, enabled);
            tab.Left.Set(x, 0);
            tab.Top.Set(7, 0);
            tab.Width.Set(width, 0);
            tab.Height.Set(26, 0);
            box.Append(tab);
            return tab;
        }

        private StyledButton AddButton(UIElement parent, string caption, int x, int y, int width, int height,
            Action action, Func<bool> enabled, bool danger = false)
        {
            var btn = new StyledButton(caption, enabled, danger);
            btn.Left.Set(x, 0);
            btn.Top.Set(y, 0);
            btn.Width.Set(width, 0);
            btn.Height.Set(height, 0);
            btn.OnLeftClick += (_, _) => { if (enabled()) action(); };
            parent.Append(btn);
            styledButtons.Add(btn);
            return btn;
        }

        private static bool Owner() => Probe.CanControlActor;
        private static bool Alive() => Owner() && !Probe.PanelDead;
        private static bool TestAlive() => Probe.PanelTestControls && Alive();

        private bool CanBagItemAction() => Alive() && !viewingEquipment && selectedSlot is >= 0 and < 50 &&
            visibleItems.Any(e => e.Slot == selectedSlot && e.Type > ItemID.None);

        private bool CanEquipRemoveAction() => Alive() && viewingEquipment && selectedSlot is >= 0 and < 10 &&
            visibleItems.Any(e => e.Slot == selectedSlot && e.Type > ItemID.None);

        private void Adjust(int delta) => health = Math.Clamp(health + delta, 1, Math.Max(1, Probe.PanelMaxLife));

        internal void Toggle()
        {
            if (box.Parent == null)
            {
                Append(box);
                if (activePage == PanelPage.History) Speech.MarkRead();
            }
            else
            {
                dragging = false;
                composing = false;
                box.Remove();
            }
        }

        private void SwitchPage(PanelPage next)
        {
            if (next == PanelPage.Inventory && !Owner()) next = PanelPage.Overview;
            if (next != PanelPage.History) composing = false;
            activePage = next;
            overviewPage.Remove();
            inventoryPage.Remove();
            historyPage.Remove();

            int height = next switch
            {
                PanelPage.Overview => OverviewHeight,
                PanelPage.Inventory => HeaderHeight + 340,
                PanelPage.History => HeaderHeight + 358,
                _ => OverviewHeight
            };
            box.Height.Set(height, 0);
            box.Append(next switch
            {
                PanelPage.Inventory => inventoryPage,
                PanelPage.History => historyPage,
                _ => overviewPage
            });

            if (next == PanelPage.Inventory)
            {
                ChangeInventoryTab(false);
                RefreshInventory();
            }
            else if (next == PanelPage.History)
            {
                historyScroll = 0;
                Speech.MarkRead();
            }
            if (box.Parent != null) box.Recalculate();
        }

        private int OverviewHeight => HeaderHeight + (Probe.PanelTestControls ? 338 : 238);

        internal bool OwnsTextInput => (composing || textInputTick == Main.GameUpdateCount) &&
            box.Parent != null && activePage == PanelPage.History && Owner();

        internal void ResetInput() { draft = ""; composing = false; textInputTick = null; }
#if TPA_LIVE
        internal void LiveDraft(string text)
        {
            draft=text;
            SendDraft();
        }
#endif

        private void SendDraft()
        {
            if (!Owner() || draft.Trim().Length == 0) return;
            Probe.RequestCompanionMessage(draft);
            draft = "";
            composing = false;
        }

        private void UpdateDraft()
        {
            if (Main.drawingPlayerChat || !Owner() || Main.mouseLeft && Main.mouseLeftRelease && !box.IsMouseHovering)
                composing = false;
            if (composing)
            {
                textInputTick = Main.GameUpdateCount;
                PlayerInput.WritingText = true;
                Main.instance.HandleIME();
                draft = Main.GetInputText(draft);
                if (draft.Length > 500) draft = draft[..500];
                if (Main.inputTextEscape) composing = false;
                else if (Main.inputTextEnter && Composition.Length == 0) SendDraft();
            }
            string visible = VisibleDraft(draft, composing, 270, 0.8f);
            draftLabel.SetText(visible.Length == 0 ? (Owner() ? "点击输入队友消息" : "仅当前控制者可发送指令") : visible);
        }

        public override void Draw(SpriteBatch spriteBatch)
        {
            base.Draw(spriteBatch);
            if (composing && OwnsTextInput) DrawCandidates(draftLabel.Parent);
        }

        private void ChangeInventoryTab(bool equipment)
        {
            viewingEquipment = equipment;
            invPage = 0;
            selectedSlot = -1;
            UpdateInventory();
        }

        private void ChangeInvPage(int delta)
        {
            invPage = Math.Clamp(invPage + delta, 0, Math.Max(0, (visibleItems.Length - 1) / PageSize));
            selectedSlot = -1;
            UpdateInventory();
        }

        private static void RefreshInventory() => Probe.Request("inventory_view");

        private void ItemAction(string action)
        {
            if (!Alive() || selectedSlot < 0) return;
            var selected = visibleItems.FirstOrDefault(entry => entry.Slot == selectedSlot);
            if (selected.Type <= ItemID.None) return;
            if (action == "remove" ? !CanEquipRemoveAction() : viewingEquipment || selected.Slot >= 50) return;
            Probe.RequestGoal($"panel item {action} {selected.Slot} {selected.Type} {selected.Prefix}");
            selectedSlot = -1;
            RefreshInventory();
        }

        private void SetHistoryFilter(HistoryFilter filter)
        {
            historyFilter = filter;
            historyScroll = 0;
        }

        private void ScrollHistory(int delta) =>
            historyScroll = Math.Clamp(historyScroll + delta, 0, historyFeed.MaxScroll);

        private List<SpeechHistoryEntry> FilteredHistory()
        {
            var all = Speech.History;
            var list = new List<SpeechHistoryEntry>(all.Count);
            for (int i = 0; i < all.Count; i++)
            {
                SpeechHistoryEntry entry = all[i];
                bool match = historyFilter switch
                {
                    HistoryFilter.ChatOnly => entry.Channel is SpeechChannel.Player or SpeechChannel.Companion,
                    HistoryFilter.AmbientOnly => entry.Channel is SpeechChannel.Ambient or SpeechChannel.Alert,
                    _ => true
                };
                if (match) list.Add(entry);
            }
            return list;
        }

        private void UpdateInventory()
        {
            visibleItems = viewingEquipment ? Probe.PanelEquipment : Probe.PanelInventory
                .Where(entry => entry.Type > ItemID.None && entry.Stack > 0).ToArray();
            int last = Math.Max(0, (visibleItems.Length - 1) / PageSize);
            invPage = Math.Min(invPage, last);
            bagSubTab.Active = !viewingEquipment;
            equipSubTab.Active = viewingEquipment;
            inventoryMeta.SetText($"{visibleItems.Length} 项 · {invPage + 1}/{last + 1}");
            for (int row = 0; row < PageSize; row++)
            {
                int index = invPage * PageSize + row;
                HeldItemWire entry = index < visibleItems.Length ? visibleItems[index] : default;
                string label = index >= visibleItems.Length ? "" : viewingEquipment ? entry.Slot switch
                {
                    0 => "头盔", 1 => "胸甲", 2 => "护腿",
                    >= 10 and < 15 => SurvivalEquipment.MiscNames[entry.Slot - 10],
                    _ => $"饰品{entry.Slot - 2}"
                } : entry.Slot >= 54 ? $"弹药{entry.Slot - 53}" : entry.Slot >= 50 ? $"钱币{entry.Slot - 49}" : $"#{entry.Slot}";
                itemRows[row].Bind(entry, label, entry.Type > ItemID.None && entry.Slot == selectedSlot);
            }
        }

        private void UpdateOverview()
        {
            bool testMounted = healthStatus.Parent != null;
            if (Probe.PanelTestControls != testMounted)
            {
                box.Height.Set(OverviewHeight, 0);
                foreach (var element in testControls)
                    if (Probe.PanelTestControls) overviewPage.Append(element); else element.Remove();
                box.Recalculate();
            }

            vitalsCard.Sync(Probe.HasActor, Owner(), Probe.PanelDead,
                Probe.PanelLife, Probe.PanelMaxLife, Probe.PanelMana, Probe.PanelMaxMana,
                Probe.PanelRespawnTicks, Probe.PanelActivity, Probe.MirrorRole);

            int activeTeam = Probe.HasActor ? Math.Clamp(Probe.PanelTeam, 0, 5) : -1;
            for (int i = 0; i < teamChips.Length; i++)
            {
                teamChips[i].Active = i == activeTeam;
                teamChips[i].Enabled = Owner();
            }

            health = Math.Clamp(health, 1, Probe.HasActor ? Math.Max(1, Probe.PanelMaxLife) : 100);
            if (Probe.PanelTestControls) healthStatus.SetText($"测试控制 · 设定血量 {health} HP");
        }

        private void UpdateHistory()
        {
            Speech.MarkRead();
            filterAllBtn.Active = historyFilter == HistoryFilter.All;
            filterChatBtn.Active = historyFilter == HistoryFilter.ChatOnly;
            filterAmbientBtn.Active = historyFilter == HistoryFilter.AmbientOnly;
            historyFeed.Bind(this);
        }

        public override void Update(GameTime gameTime)
        {
            base.Update(gameTime);
            launcher.Sync(Probe.HasActor, Probe.PanelDead, Speech.UnreadCount > 0, box.Parent != null);
            if (launcher.IsMouseHovering) Main.LocalPlayer.mouseInterface = true;
            if (box.Parent == null) return;

            if (dragging)
            {
                if (!Main.mouseLeft) dragging = false;
                else
                {
                    float maxX = Math.Max(8f, Main.screenWidth - PanelWidth - 8f);
                    float maxY = Math.Max(8f, Main.screenHeight - box.Height.Pixels - 8f);
                    box.Left.Set(Math.Clamp(Main.mouseX - dragOffset.X, 8f, maxX), 0);
                    box.Top.Set(Math.Clamp(Main.mouseY - dragOffset.Y, 8f, maxY), 0);
                    box.Recalculate();
                }
            }

            if (box.IsMouseHovering || dragging) Main.LocalPlayer.mouseInterface = true;
            if (activePage == PanelPage.Inventory && !Owner()) SwitchPage(PanelPage.Overview);

            string titleText = Probe.HasActor ? Probe.ActorDisplayName : "AI 队友";
            if (titleText.Length > 10) titleText = titleText[..9] + "…";
            panelTitle.SetText(titleText);

            tabOverview.Active = activePage == PanelPage.Overview;
            tabInventory.Active = activePage == PanelPage.Inventory;
            tabHistory.Active = activePage == PanelPage.History;
            tabHistory.Badge = activePage != PanelPage.History && Speech.UnreadCount > 0;

            if (activePage == PanelPage.Overview) UpdateOverview();
            else if (activePage == PanelPage.Inventory) UpdateInventory();
            else { UpdateHistory(); UpdateDraft(); }

            foreach (var button in styledButtons) button.RefreshStyle();
        }

        // --- Custom lightweight UI primitives ---

        private sealed class SlatePanel : UIElement
        {
            private readonly Color bg, border, accent;
            public SlatePanel(Color bg, Color border, Color accent) { this.bg = bg; this.border = border; this.accent = accent; }

            protected override void DrawSelf(SpriteBatch sb)
            {
                Rectangle r = GetDimensions().ToRectangle();
                Texture2D px = TextureAssets.MagicPixel.Value;
                sb.Draw(px, new Rectangle(r.X + 3, r.Y + 3, r.Width, r.Height), new Color(0, 0, 0, 95));
                sb.Draw(px, r, bg);
                // Top header band slightly lifted
                sb.Draw(px, new Rectangle(r.X + 1, r.Y + 1, r.Width - 2, HeaderHeight - 1), new Color(25, 34, 52, 235));
                sb.Draw(px, new Rectangle(r.X + 1, r.Y + HeaderHeight, r.Width - 2, 1), DividerColor);
                // Subtle lantern-brass top accent bar + left title pip
                sb.Draw(px, new Rectangle(r.X + 1, r.Y + 1, r.Width - 2, 2), accent * 0.85f);
                sb.Draw(px, new Rectangle(r.X + 9, r.Y + 13, 3, 14), accent);
                CompanionSpeech.DrawBorder(sb, px, r, border);
            }
        }

        private sealed class Hairline : UIElement
        {
            private readonly Color color;
            public Hairline(Color color) { this.color = color; IgnoresMouseInteraction = true; }
            protected override void DrawSelf(SpriteBatch sb) =>
                sb.Draw(TextureAssets.MagicPixel.Value, GetDimensions().ToRectangle(), color);
        }

        private sealed class LauncherPill : UIElement
        {
            private bool hasActor, dead, unread, open;
            public void Sync(bool hasActor, bool dead, bool unread, bool open)
            {
                this.hasActor = hasActor;
                this.dead = dead;
                this.unread = unread;
                this.open = open;
            }

            protected override void DrawSelf(SpriteBatch sb)
            {
                Rectangle r = GetDimensions().ToRectangle();
                Texture2D px = TextureAssets.MagicPixel.Value;
                Color bg = open ? new Color(36, 48, 70, 240) : IsMouseHovering ? new Color(34, 46, 68, 235) : new Color(20, 27, 40, 230);
                Color border = open ? Brass : IsMouseHovering ? new Color(138, 166, 206) : PanelBorder;
                sb.Draw(px, r, bg);
                CompanionSpeech.DrawBorder(sb, px, r, border);

                Color dot = !hasActor ? new Color(112, 122, 140) : dead ? new Color(214, 78, 86) : new Color(86, 196, 118);
                sb.Draw(px, new Rectangle(r.X + 10, r.Y + 10, 7, 7), dot);

                DynamicSpriteFont font = FontAssets.MouseText.Value;
                string keyLabel = ToggleKey?.GetAssignedKeys().FirstOrDefault() is { Length: > 0 } k ? k : "O";
                Utils.DrawBorderStringFourWay(sb, font, $"队友 · {keyLabel}", r.X + 24, r.Y + 5,
                    new Color(236, 240, 248), new Color(12, 16, 24), Vector2.Zero, 0.78f);

                if (unread)
                    sb.Draw(px, new Rectangle(r.Right - 13, r.Y + 10, 6, 6), new Color(242, 174, 78));
            }
        }

        private sealed class TabButton : UIElement
        {
            private readonly string label;
            private readonly Func<bool> enabled;
            public bool Active;
            public bool Badge;

            public TabButton(string label, Action onClick, Func<bool> enabled)
            {
                this.label = label;
                this.enabled = enabled;
                OnLeftClick += (_, _) => { if (enabled()) onClick(); };
            }

            protected override void DrawSelf(SpriteBatch sb)
            {
                Rectangle r = GetDimensions().ToRectangle();
                Texture2D px = TextureAssets.MagicPixel.Value;
                bool ok = enabled();
                Color bg = Active ? new Color(46, 58, 82) : !ok ? BtnDisabled : IsMouseHovering ? new Color(38, 52, 76) : new Color(24, 33, 49);
                sb.Draw(px, r, bg);
                CompanionSpeech.DrawBorder(sb, px, r, Active ? Brass * 0.9f : CardBorder);
                if (Active) sb.Draw(px, new Rectangle(r.X + 2, r.Bottom - 2, r.Width - 4, 2), Brass);

                DynamicSpriteFont font = FontAssets.MouseText.Value;
                const float scale = 0.76f;
                Vector2 size = font.MeasureString(label) * scale;
                Color textColor = !ok ? new Color(110, 120, 138) : Active ? new Color(248, 238, 212) : new Color(196, 208, 226);
                Utils.DrawBorderStringFourWay(sb, font, label,
                    r.X + (r.Width - size.X) * 0.5f, r.Y + (r.Height - size.Y) * 0.5f + 3f,
                    textColor, new Color(10, 14, 22), Vector2.Zero, scale);

                if (Badge)
                    sb.Draw(px, new Rectangle(r.Right - 8, r.Y + 4, 5, 5), new Color(242, 174, 78));
            }
        }

        private sealed class StyledButton : UIElement
        {
            private readonly string caption;
            private readonly Func<bool> enabled;
            private readonly bool danger;
            private float fontScale = 0.78f;
            private bool isEnabled;

            public StyledButton(string caption, Func<bool> enabled, bool danger)
            {
                this.caption = caption;
                this.enabled = enabled;
                this.danger = danger;
            }

            public void SetFontScale(float scale) => fontScale = scale;
            public void RefreshStyle() => isEnabled = enabled();

            protected override void DrawSelf(SpriteBatch sb)
            {
                Rectangle r = GetDimensions().ToRectangle();
                Texture2D px = TextureAssets.MagicPixel.Value;
                bool ok = isEnabled;
                Color bg = !ok ? BtnDisabled : danger
                    ? (IsMouseHovering ? DangerHover : DangerIdle)
                    : (IsMouseHovering ? BtnHover : BtnIdle);
                Color border = !ok ? new Color(46, 54, 68) : danger ? DangerBorder : IsMouseHovering ? new Color(120, 152, 198) : BtnBorder;
                sb.Draw(px, r, bg);
                CompanionSpeech.DrawBorder(sb, px, r, border);

                DynamicSpriteFont font = FontAssets.MouseText.Value;
                Vector2 size = font.MeasureString(caption) * fontScale;
                Color textColor = !ok ? new Color(106, 114, 128) : danger ? new Color(255, 228, 228) : new Color(234, 240, 248);
                Utils.DrawBorderStringFourWay(sb, font, caption,
                    r.X + (r.Width - size.X) * 0.5f, r.Y + (r.Height - size.Y) * 0.5f + 3f,
                    textColor, new Color(10, 14, 22), Vector2.Zero, fontScale);
            }
        }

        private sealed class TeamChip : UIElement
        {
            private readonly string name;
            private readonly Color swatch;
            public bool Active, Enabled;

            public TeamChip(string name, Color swatch) { this.name = name; this.swatch = swatch; }

            protected override void DrawSelf(SpriteBatch sb)
            {
                Rectangle r = GetDimensions().ToRectangle();
                Texture2D px = TextureAssets.MagicPixel.Value;
                Color bg = !Enabled ? BtnDisabled : Active ? new Color(48, 60, 84) : IsMouseHovering ? BtnHover : new Color(30, 41, 60);
                sb.Draw(px, r, bg);
                CompanionSpeech.DrawBorder(sb, px, r, Active ? Brass : CardBorder);

                sb.Draw(px, new Rectangle(r.X + 7, r.Y + 9, 8, 8), Enabled ? swatch : swatch * 0.45f);
                DynamicSpriteFont font = FontAssets.MouseText.Value;
                Color text = !Enabled ? new Color(106, 114, 128) : Active ? new Color(248, 240, 218) : new Color(214, 224, 238);
                Utils.DrawBorderStringFourWay(sb, font, name, r.X + 20, r.Y + 4, text, new Color(10, 14, 22), Vector2.Zero, 0.76f);
            }
        }

        private sealed class VitalsCard : UIElement
        {
            private bool hasActor, owner, dead;
            private int life, maxLife, mana, maxMana, respawnTicks;
            private string activity = "";
            private CompanionRoleConfig role = CompanionRoleConfig.Default;

            public VitalsCard() { IgnoresMouseInteraction = true; }

            public void Sync(bool hasActor, bool owner, bool dead, int life, int maxLife, int mana, int maxMana, int respawnTicks, string activity, CompanionRoleConfig role)
            {
                this.hasActor = hasActor;
                this.owner = owner;
                this.dead = dead;
                this.life = life;
                this.maxLife = Math.Max(1, maxLife);
                this.mana = mana;
                this.maxMana = Math.Max(1, maxMana);
                this.respawnTicks = respawnTicks;
                this.activity = activity ?? "";
                this.role = role;
            }

            protected override void DrawSelf(SpriteBatch sb)
            {
                Rectangle r = GetDimensions().ToRectangle();
                Texture2D px = TextureAssets.MagicPixel.Value;
                DynamicSpriteFont font = FontAssets.MouseText.Value;

                sb.Draw(px, r, CardBg);
                CompanionSpeech.DrawBorder(sb, px, r, CardBorder);

                if (!hasActor)
                {
                    Utils.DrawBorderStringFourWay(sb, font, "尚未生成 AI 队友", r.X + 14, r.Y + 14,
                        new Color(224, 230, 242), new Color(10, 14, 22), Vector2.Zero, 0.84f);
                    Utils.DrawBorderStringFourWay(sb, font, "首次游玩点「新建」，已有档案点「恢复」", r.X + 14, r.Y + 42,
                        new Color(148, 166, 194), new Color(10, 14, 22), Vector2.Zero, 0.74f);
                    return;
                }

                if (dead)
                {
                    int sec = Math.Max(0, (respawnTicks + 59) / 60);
                    float pct = Math.Clamp(1f - respawnTicks / 600f, 0f, 1f);
                    DrawBar(sb, px, font, new Rectangle(r.X + 12, r.Y + 12, r.Width - 24, 22),
                        pct, new Color(176, 68, 66), new Color(56, 24, 26), $"已倒下 · 重生倒计时 {sec} 秒");
                }
                else
                {
                    int half = (r.Width - 32) / 2;
                    DrawBar(sb, px, font, new Rectangle(r.X + 12, r.Y + 12, half, 22),
                        Math.Clamp(life / (float)maxLife, 0f, 1f),
                        new Color(206, 66, 76), new Color(56, 24, 30), $"生命 {life}/{maxLife}");
                    DrawBar(sb, px, font, new Rectangle(r.X + 20 + half, r.Y + 12, half, 22),
                        Math.Clamp(mana / (float)maxMana, 0f, 1f),
                        new Color(64, 138, 228), new Color(22, 38, 62), $"魔力 {mana}/{maxMana}");
                }

                Color dot = dead ? new Color(214, 78, 86) : new Color(86, 196, 118);
                sb.Draw(px, new Rectangle(r.X + 13, r.Y + 48, 7, 7), dot);

                // Role badge pill (Combat vs Logistics) on the right side of the activity row
                Color badgeColor = role.IsLogistics ? new Color(102, 182, 232) : new Color(92, 184, 134);
                string badgeText = role.ShortTag;
                Vector2 badgeSize = font.MeasureString(badgeText) * 0.68f;
                int badgeW = (int)Math.Ceiling(badgeSize.X) + 12;
                var badgeRect = new Rectangle(r.Right - badgeW - 10, r.Y + 43, badgeW, 18);
                sb.Draw(px, badgeRect, badgeColor * 0.22f);
                CompanionSpeech.DrawBorder(sb, px, badgeRect, badgeColor * 0.8f);
                Utils.DrawBorderStringFourWay(sb, font, badgeText, badgeRect.X + 6, badgeRect.Y + 1,
                    badgeColor, new Color(10, 14, 22), Vector2.Zero, 0.68f);

                string line = (owner ? "" : "[仅观察] ") + (string.IsNullOrWhiteSpace(activity) ? "待命中" : activity);
                if (line.Length > 21) line = line[..20] + "…";
                Utils.DrawBorderStringFourWay(sb, font, line, r.X + 26, r.Y + 43,
                    new Color(214, 226, 242), new Color(10, 14, 22), Vector2.Zero, 0.78f);
            }

            private static void DrawBar(SpriteBatch sb, Texture2D px, DynamicSpriteFont font, Rectangle rect,
                float ratio, Color fill, Color track, string label)
            {
                sb.Draw(px, rect, track);
                int fillW = (int)Math.Round((rect.Width - 2) * ratio);
                if (fillW > 0)
                    sb.Draw(px, new Rectangle(rect.X + 1, rect.Y + 1, fillW, rect.Height - 2), fill);
                CompanionSpeech.DrawBorder(sb, px, rect, new Color(74, 92, 122));

                const float scale = 0.72f;
                Vector2 size = font.MeasureString(label) * scale;
                Utils.DrawBorderStringFourWay(sb, font, label,
                    rect.X + (rect.Width - size.X) * 0.5f, rect.Y + (rect.Height - size.Y) * 0.5f + 1f,
                    new Color(246, 248, 252), new Color(10, 12, 18), Vector2.Zero, scale);
            }
        }

        private sealed class ItemRowElement : UIElement
        {
            private HeldItemWire item;
            private bool selected;

            private string slotLabel = "";

            public void Bind(HeldItemWire entry, string label, bool isSelected)
            {
                slotLabel = label;
                item = entry;
                selected = isSelected;
            }

            protected override void DrawSelf(SpriteBatch sb)
            {
                Rectangle r = GetDimensions().ToRectangle();
                Texture2D px = TextureAssets.MagicPixel.Value;
                bool hasItem = item.Type > ItemID.None && item.Stack > 0;
                Color bg = !hasItem ? new Color(22, 29, 43, 180)
                    : selected ? new Color(52, 62, 84)
                    : IsMouseHovering ? new Color(38, 52, 76) : CardBg;
                sb.Draw(px, r, bg);
                CompanionSpeech.DrawBorder(sb, px, r, selected ? Brass : CardBorder);
                if (selected) sb.Draw(px, new Rectangle(r.X + 1, r.Y + 1, 3, r.Height - 2), Brass);
                if (slotLabel.Length > 0)
                    Utils.DrawBorderStringFourWay(sb, FontAssets.MouseText.Value, slotLabel, r.X + 34, r.Y + 6,
                        new Color(166, 184, 212), Color.Black, Vector2.Zero, 0.7f);
                if (!hasItem) return;

                // Draw native Terraria item sprite scaled cleanly into 22x22 slot
                if (item.Type < ItemLoader.ItemCount)
                {
                    Main.instance.LoadItem(item.Type);
                    Texture2D tex = TextureAssets.Item[item.Type].Value;
                    Rectangle frame = Main.itemAnimations[item.Type]?.GetFrame(tex) ?? tex.Bounds;
                    float scale = Math.Min(1f, 20f / Math.Max(1, Math.Max(frame.Width, frame.Height)));
                    Vector2 drawPos = new(r.X + 18, r.Y + r.Height * 0.5f);
                    sb.Draw(tex, drawPos, frame, Color.White, 0f, frame.Size() * 0.5f, scale, SpriteEffects.None, 0f);
                }

                DynamicSpriteFont font = FontAssets.MouseText.Value;
                string name = Lang.GetItemNameValue(item.Type);
                while (name.Length > 2 && font.MeasureString(name).X * 0.76f > r.Width - 174)
                    name = name[..^2] + "…";
                Utils.DrawBorderStringFourWay(sb, font, name, r.X + 104, r.Y + 5,
                    selected ? new Color(250, 240, 214) : new Color(228, 236, 246),
                    new Color(10, 14, 22), Vector2.Zero, 0.76f);

                string stack = $"×{item.Stack}";
                Vector2 stackSize = font.MeasureString(stack) * 0.74f;
                Utils.DrawBorderStringFourWay(sb, font, stack, r.Right - stackSize.X - 10, r.Y + 6,
                    new Color(180, 198, 224), new Color(10, 14, 22), Vector2.Zero, 0.74f);
            }
        }

        private sealed class HistoryFeedElement : UIElement
        {
            private readonly List<(SpeechHistoryEntry Entry, string? Text)> rows = new();
            private int firstRow, capacity;
            private int version = -1;
            private HistoryFilter filter;
            private const float TextScale = 0.74f;
            private float lineHeight;
            public int MaxScroll => Math.Max(0, rows.Count - capacity);

            public void Bind(ControlState panel)
            {
                var font = FontAssets.MouseText.Value;
                var bounds = GetDimensions();
                lineHeight = Math.Max(20, font.LineSpacing * TextScale);
                capacity = Math.Max(1, (int)((bounds.Height - 16) / lineHeight));
                if (version != Speech.HistoryVersion || filter != panel.historyFilter)
                {
                    var anchor = panel.historyScroll > 0 && firstRow < rows.Count ? rows[firstRow] : default;
                    int offset = firstRow;
                    while (offset > 0 && rows[offset].Text != null) offset--;
                    offset = firstRow - offset;
                    rows.Clear();
                    filter = panel.historyFilter;
                    version = Speech.HistoryVersion;
                    var items = panel.FilteredHistory();
                    panel.historyMeta.SetText($"共 {items.Count} 条");
                    foreach (var entry in items)
                    {
                        rows.Add((entry, null));
                        foreach (string line in CompanionSpeech.WrapText(font, entry.Text, (int)bounds.Width - 24, TextScale, maxLines: 0))
                            rows.Add((entry, line));
                    }
                    if (panel.historyScroll > 0)
                    {
                        int header = rows.FindIndex(row => row.Text == null && row.Entry == anchor.Entry);
                        panel.historyScroll = header < 0 ? MaxScroll : MaxScroll - header - offset;
                    }
                }
                panel.historyScroll = Math.Clamp(panel.historyScroll, 0, MaxScroll);
                firstRow = MaxScroll - panel.historyScroll;
            }

            protected override void DrawSelf(SpriteBatch sb)
            {
                Rectangle r = GetDimensions().ToRectangle();
                Texture2D px = TextureAssets.MagicPixel.Value;
                DynamicSpriteFont font = FontAssets.MouseText.Value;

                sb.Draw(px, r, CardBg);
                CompanionSpeech.DrawBorder(sb, px, r, CardBorder);

                if (rows.Count == 0)
                {
                    List<string> emptyLines = CompanionSpeech.WrapText(font,
                        "还没有对话或环境记录。可在下方直接输入消息，按 P 键切换队友聊天，或 @队友 对话。", r.Width - 28, 0.76f, maxLines: 0);
                    float ey = r.Y + 92;
                    foreach (string line in emptyLines)
                    {
                        Vector2 sz = font.MeasureString(line) * 0.76f;
                        Utils.DrawBorderStringFourWay(sb, font, line,
                            r.X + (r.Width - sz.X) * 0.5f, ey,
                            new Color(142, 160, 188), new Color(10, 14, 22), Vector2.Zero, 0.76f);
                        ey += 20;
                    }
                    return;
                }

                for (int i = firstRow; i < Math.Min(rows.Count, firstRow + capacity); i++)
                {
                    float y = r.Y + 8 + (i - firstRow) * lineHeight;
                    var (e, line) = rows[i];
                    string companionTag = Probe.HasActor && Probe.ActorName.Length > 0
                        ? (Probe.ActorName.Length > 8 ? Probe.ActorName[..7] + "…" : Probe.ActorName) : "队友";
                    (string tag, Color tagColor, Color bodyColor) = e.Channel switch
                    {
                        SpeechChannel.Player => ("你", new Color(96, 206, 134), new Color(224, 246, 232)),
                        SpeechChannel.Companion => (companionTag, new Color(138, 208, 255), new Color(238, 244, 252)),
                        SpeechChannel.Alert => ("预警", new Color(246, 174, 86), new Color(255, 232, 202)),
                        _ => ("环境", new Color(158, 180, 212), new Color(210, 222, 238))
                    };

                    if (line != null)
                    {
                        Utils.DrawBorderStringFourWay(sb, font, line, r.X + 12, y,
                            bodyColor, new Color(10, 14, 22), Vector2.Zero, TextScale);
                        continue;
                    }
                    // Header line: [HH:mm] [Tag]
                    Utils.DrawBorderStringFourWay(sb, font, e.TimeLabel, r.X + 10, y,
                        new Color(128, 144, 170), new Color(10, 14, 22), Vector2.Zero, 0.68f);

                    Vector2 tagSize = font.MeasureString(tag) * 0.68f;
                    var pill = new Rectangle(r.X + 52, (int)y - 1, (int)Math.Ceiling(tagSize.X) + 10, 16);
                    sb.Draw(px, pill, tagColor * 0.22f);
                    CompanionSpeech.DrawBorder(sb, px, pill, tagColor * 0.75f);
                    Utils.DrawBorderStringFourWay(sb, font, tag, pill.X + 5, y,
                        tagColor, new Color(10, 14, 22), Vector2.Zero, 0.68f);
                }
            }
        }
    }
}

public sealed class MultiplayerPanelInput : ModPlayer
{
    internal bool AppearancePreview { get; set; }

    public override void ModifyDrawInfo(ref Terraria.DataStructures.PlayerDrawSet drawInfo)
    {
        // In-world UICharacter otherwise samples hair lighting at the preview's world position.
        if (AppearancePreview) drawInfo.colorHair = Player.GetHairColor(useLighting: false);
    }

    public override void ProcessTriggers(TriggersSet triggersSet)
    {
        var panel = ModContent.GetInstance<MultiplayerControlPanel>();
        if (panel.IsAppearanceModalOpen) return;
        if (MultiplayerControlPanel.ToggleKey?.JustPressed == true && !PlayerInput.WritingText)
            panel.Toggle();
        if (MultiplayerControlPanel.CompanionChatKey?.JustPressed == true && !PlayerInput.WritingText)
            ModContent.GetInstance<MultiplayerProbe>().ToggleCompanionChat();
    }
}
