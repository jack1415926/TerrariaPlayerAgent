using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.GameContent.UI.Elements;
using Terraria.GameInput;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.UI;

namespace TerrariaPlayerAgent.Common;

public sealed class MultiplayerControlPanel : ModSystem
{
    internal static ModKeybind? ToggleKey;
    private UserInterface? ui;
    private ControlState? panel;
    private GameTime time = new();

    public override void Load()
    {
        if (Main.dedServ) return;
        ToggleKey = KeybindLoader.RegisterKeybind(Mod, "AI控制面板", "O");
        ui = new UserInterface();
    }

    public override void Unload() => ToggleKey = null;
    public override void OnWorldUnload() => ui?.SetState(null);

    internal void Toggle()
    {
        if (ui == null || Main.netMode != NetmodeID.MultiplayerClient || Main.gameMenu) return;
        panel?.Toggle();
    }

    public override void UpdateUI(GameTime gameTime)
    {
        time = gameTime;
        if (ui == null || Main.netMode != NetmodeID.MultiplayerClient || Main.gameMenu) return;
        if (ui.CurrentState == null) ui.SetState(panel ??= new ControlState());
        ui.Update(gameTime);
    }

    public override void ModifyInterfaceLayers(List<GameInterfaceLayer> layers)
    {
        int index = layers.FindIndex(layer => layer.Name == "Vanilla: Mouse Text");
        if (index < 0) return;
        layers.Insert(index, new LegacyGameInterfaceLayer("TerrariaPlayerAgent: 控制面板", () =>
        {
            if (Main.netMode == NetmodeID.MultiplayerClient) ui?.Draw(Main.spriteBatch, time);
            return true;
        }, InterfaceScaleType.UI));
    }

    private sealed class ControlState : UIState
    {
        private static readonly Color ButtonColor = new(43, 62, 92);
        private static readonly Color DisabledColor = new(39, 43, 53);
        private static readonly string[] Teams = { "无", "红", "绿", "蓝", "黄", "粉" };
        private readonly List<(UIPanel button, Func<bool> enabled)> buttons = new();
        private UIPanel box = null!, launcher = null!;
        private readonly UIElement controls = new(), inventory = new();
        private readonly UIText[] itemLabels = new UIText[6];
        private UIText inventoryTitle = null!, pageButtonText = null!;
        private int page, selectedSlot = -1;
        private bool viewingEquipment;
        private HeldItemWire[] visibleItems = [];
        private UIText activity = null!, actorStatus = null!, teamStatus = null!, healthStatus = null!;
        private int health = 10;
        private readonly List<UIElement> testControls = new();
        private static MultiplayerProbe Probe => ModContent.GetInstance<MultiplayerProbe>();

        public override void OnInitialize()
        {
            box = new UIPanel { BackgroundColor = new Color(23, 32, 49, 245), BorderColor = new Color(98, 128, 169) };
            box.SetPadding(0);
            box.Left.Set(24, 0);
            box.Top.Set(136, 0);
            box.Width.Set(366, 0);
            foreach (var content in new[] { controls, inventory })
            {
                content.Top.Set(36, 0);
                content.Width.Set(0, 1);
                content.Height.Set(-36, 1);
            }
            launcher = MakeButton("AI 面板", 24, 102, 110);
            launcher.OnLeftClick += (_, _) => Toggle();
            Append(launcher);
            Label(box, "AI 控制面板", 12, 12);
            Button(box, "关闭", 298, 7, 56, Toggle, () => true);
            var pageButton = Button(box, "物品", 230, 7, 56, ToggleInventory, () => ShowingInventory || Owner());
            pageButtonText = (UIText)pageButton.Children.First();
            actorStatus = Label(controls, "", 12, 7);
            Button(controls, "新建", 12, 35, 62, () => Probe.Request("spawn_new"), () => !Probe.HasActor);
            Button(controls, "恢复", 81, 35, 62, () => Probe.Request("spawn"), () => !Probe.HasActor);
            Button(controls, "停止", 150, 35, 62, () => Probe.Request("stop"), Owner);
            Button(controls, "状态", 219, 35, 62, () => Probe.Request("status"), () => true);
            Button(controls, "诊断", 288, 35, 66, () =>
            {
                Probe.StartDisplayDiagnostics();
                Probe.Request("combat");
            }, Owner);
            Button(controls, "跟随", 12, 70, 109, () => Probe.RequestGoal("跟随我"), Alive);
            Button(controls, "等候", 128, 70, 109, () => Probe.RequestGoal("原地等候"), Alive);
            Button(controls, "回来", 244, 70, 110, () => Probe.RequestGoal("回来"), Alive);

            activity = Label(controls, "", 12, 107);
            teamStatus = Label(controls, "", 12, 134);
            for (int i = 0; i < Teams.Length; i++)
            {
                int team = i;
                Button(controls, Teams[i], 12 + 58 * i, 155, 52, () => Probe.Request("team", team), Owner);
            }

            int testStart = buttons.Count;
            healthStatus = Label(controls, "", 12, 195);
            Button(controls, "−", 12, 216, 39, () => Adjust(-1), TestAlive);
            Button(controls, "+", 57, 216, 39, () => Adjust(1), TestAlive);
            Button(controls, "应用", 102, 216, 58, () => Probe.Request("test_health", health), TestAlive);
            Button(controls, "10 HP", 166, 216, 56, () => Probe.Request("test_health", Math.Min(10, Probe.PanelMaxLife)), TestAlive);
            Button(controls, "满血", 228, 216, 54, () => Probe.Request("test_health", Probe.PanelMaxLife), TestAlive);
            Button(controls, "测试死亡", 12, 254, 165, () => Probe.Request("test_death"), TestAlive);
            Button(controls, "立即重生", 185, 254, 169, () => Probe.Request("test_respawn"), () => Probe.PanelTestControls && Probe.PanelDead);
            testControls.Add(healthStatus);
            for (int i = testStart; i < buttons.Count; i++) testControls.Add(buttons[i].button);
            foreach (var element in testControls) element.Remove();

            inventoryTitle = Label(inventory, "", 12, 10);
            InventoryButton("背包", 212, 4, 68, () => ChangeInventoryTab(false));
            InventoryButton("装备", 286, 4, 68, () => ChangeInventoryTab(true));
            for (int row = 0; row < itemLabels.Length; row++)
            {
                int index = row;
                var entry = InventoryButton("", 12, 36 + 29 * row, 342, () =>
                {
                    int i = page * itemLabels.Length + index;
                    if (i < visibleItems.Length) selectedSlot = visibleItems[i].Slot;
                });
                itemLabels[row] = (UIText)entry.Children.First();
            }
            InventoryButton("上一页", 12, 212, 67, () => ChangePage(-1));
            InventoryButton("下一页", 85, 212, 67, () => ChangePage(1));
            InventoryButton("刷新", 292, 212, 62, RefreshInventory);
            InventoryButton("手持", 12, 242, 62, () => ItemAction("hand"));
            InventoryButton("穿戴", 82, 242, 62, () => ItemAction("equip"));
            InventoryButton("使用", 152, 242, 62, () => ItemAction("use"));
            InventoryButton("卸下", 222, 242, 62, () => ItemAction("remove"));
            InventoryButton("取一件", 292, 242, 62, () => ItemAction("drop"));
            InventoryButton("共享权限", 12, 272, 125, () => Probe.RequestGoal("共享授权"));
            InventoryButton("撤销共享", 144, 272, 125, () => Probe.RequestGoal("撤销共享授权"));
            ShowPage(false);
        }

        private static bool Owner() => Probe.CanControlActor;
        private static bool Alive() => Owner() && !Probe.PanelDead;
        private static bool TestAlive() => Probe.PanelTestControls && Alive();
        private bool ShowingInventory => inventory.Parent == box;
        private void Adjust(int delta) => health = Math.Clamp(health + delta, 1, Math.Max(1, Probe.PanelMaxLife));
        internal void Toggle()
        {
            if (box.Parent == null) Append(box);
            else
            {
                box.Remove();
                if (ShowingInventory) ShowPage(false);
            }
        }

        private void ToggleInventory()
        {
            if (ShowingInventory) ShowPage(false);
            else if (Owner())
            {
                ShowPage(true);
                ChangeInventoryTab(false);
                RefreshInventory();
            }
        }

        private void ShowPage(bool showInventory)
        {
            controls.Remove();
            inventory.Remove();
            box.Height.Set(showInventory ? 344 : ControlHeight, 0);
            box.Append(showInventory ? inventory : controls);
            pageButtonText.SetText(showInventory ? "返回" : "物品");
            if (box.Parent != null) box.Recalculate();
        }

        private static int ControlHeight => Probe.PanelTestControls ? 334 : 232;

        private void ChangeInventoryTab(bool equipment)
        {
            viewingEquipment = equipment;
            page = 0;
            selectedSlot = -1;
            UpdateInventory();
        }

        private void ChangePage(int delta)
        {
            page = Math.Clamp(page + delta, 0, Math.Max(0, (visibleItems.Length - 1) / itemLabels.Length));
            selectedSlot = -1;
            UpdateInventory();
        }

        private static void RefreshInventory() => Probe.Request("inventory_view");

        private void ItemAction(string action)
        {
            if (!Alive() || selectedSlot < 0) return;
            var selected = visibleItems.FirstOrDefault(entry => entry.Slot == selectedSlot);
            if (selected.Type <= ItemID.None) return;
            if (action == "remove" ? !viewingEquipment : viewingEquipment || selected.Slot >= 50) return;
            Probe.RequestGoal($"panel item {action} {selected.Slot} {selected.Type} {selected.Prefix}");
            selectedSlot = -1;
            RefreshInventory();
        }

        private UIPanel InventoryButton(string caption, int x, int y, int width, Action action)
        {
            var button = MakeButton(caption, x, y, width);
            button.OnLeftClick += (_, _) => { if (Owner()) action(); };
            inventory.Append(button);
            return button;
        }

        private void UpdateInventory()
        {
            visibleItems = (viewingEquipment ? Probe.PanelEquipment : Probe.PanelInventory)
                .Where(entry => entry.Type > ItemID.None && entry.Stack > 0).ToArray();
            int last = Math.Max(0, (visibleItems.Length - 1) / itemLabels.Length);
            page = Math.Min(page, last);
            inventoryTitle.SetText($"{(viewingEquipment ? "装备" : "背包")} {page + 1}/{last + 1}");
            for (int row = 0; row < itemLabels.Length; row++)
            {
                int index = page * itemLabels.Length + row;
                var entry = index < visibleItems.Length ? visibleItems[index] : default;
                itemLabels[row].SetText(entry.Type <= ItemID.None ? "" :
                    $"{(entry.Slot == selectedSlot ? "▶ " : "")}{Lang.GetItemNameValue(entry.Type)} ×{entry.Stack}");
            }
        }

        public override void Update(GameTime gameTime)
        {
            base.Update(gameTime);
            if (launcher.IsMouseHovering) Main.LocalPlayer.mouseInterface = true;
            if (box.Parent == null) return;
            if (box.IsMouseHovering) Main.LocalPlayer.mouseInterface = true;
            if (ShowingInventory && !Owner()) ShowPage(false);
            if (ShowingInventory) UpdateInventory(); else UpdateControls();
            foreach (var (button, enabled) in buttons)
                button.BackgroundColor = !enabled() ? DisabledColor : button.IsMouseHovering ? new Color(67, 94, 136) : ButtonColor;
        }

        private void UpdateControls()
        {
            if (Probe.PanelTestControls != (healthStatus.Parent != null))
            {
                box.Height.Set(ControlHeight, 0);
                foreach (var element in testControls)
                    if (Probe.PanelTestControls) controls.Append(element); else element.Remove();
                box.Recalculate();
            }
            actorStatus.SetText(!Probe.HasActor ? "尚未生成 AI" : Probe.PanelDead
                ? $"已死亡 · 重生倒计时 {Math.Max(0, (Probe.PanelRespawnTicks + 59) / 60)} 秒"
                : $"生命 {Probe.PanelLife}/{Probe.PanelMaxLife}  魔力 {Probe.PanelMana}/{Probe.PanelMaxMana}" + (Owner() ? "" : " · 仅观察"));
            string summary = Probe.HasActor ? Probe.PanelActivity : "首次请新建，已有档案请恢复";
            activity.SetText(summary.Length <= 21 ? summary : summary[..20] + "…");
            teamStatus.SetText($"队伍  {(Probe.HasActor ? Teams[Math.Clamp(Probe.PanelTeam, 0, 5)] : "—")}");
            health = Math.Clamp(health, 1, Probe.HasActor ? Math.Max(1, Probe.PanelMaxLife) : 100);
            if (Probe.PanelTestControls) healthStatus.SetText($"测试操作 · 设定 {health} HP");
        }

        private static UIText Label(UIElement parent, string caption, int x, int y)
        {
            var label = new UIText(caption, 0.85f) { IgnoresMouseInteraction = true };
            label.Left.Set(x, 0);
            label.Top.Set(y, 0);
            parent.Append(label);
            return label;
        }

        private UIPanel Button(UIElement parent, string caption, int x, int y, int width, Action action, Func<bool> enabled)
        {
            var button = MakeButton(caption, x, y, width);
            button.OnLeftClick += (_, _) => { if (enabled()) action(); };
            parent.Append(button);
            buttons.Add((button, enabled));
            return button;
        }

        private static UIPanel MakeButton(string caption, int x, int y, int width)
        {
            var button = new UIPanel { BackgroundColor = ButtonColor, BorderColor = new Color(79, 102, 135) };
            button.SetPadding(0);
            button.Left.Set(x, 0);
            button.Top.Set(y, 0);
            button.Width.Set(width, 0);
            button.Height.Set(28, 0);
            button.Append(new UIText(caption, 0.8f) { HAlign = 0.5f, VAlign = 0.5f, IgnoresMouseInteraction = true });
            return button;
        }
    }
}

public sealed class MultiplayerPanelInput : ModPlayer
{
    public override void ProcessTriggers(TriggersSet triggersSet)
    {
        if (MultiplayerControlPanel.ToggleKey?.JustPressed == true)
            ModContent.GetInstance<MultiplayerControlPanel>().Toggle();
    }
}
