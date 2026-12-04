using System;
using System.Collections.Generic;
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
        private UIText actorStatus = null!, teamStatus = null!, healthStatus = null!;
        private int health = 10;
        private static MultiplayerProbe Probe => ModContent.GetInstance<MultiplayerProbe>();

        public override void OnInitialize()
        {
            box = new UIPanel { BackgroundColor = new Color(23, 32, 49, 245), BorderColor = new Color(98, 128, 169) };
            box.SetPadding(0);
            box.Left.Set(24, 0);
            box.Top.Set(136, 0);
            box.Width.Set(366, 0);
            box.Height.Set(307, 0);
            launcher = MakeButton("AI 面板", 24, 102, 110);
            launcher.OnLeftClick += (_, _) => Toggle();
            Append(launcher);
            Label("AI 控制面板", 12, 12);
            actorStatus = Label("", 12, 43);
            Button("关闭", 298, 7, 56, Toggle, () => true);
            Button("生成", 12, 71, 80, () => Probe.Request("spawn"), () => !Probe.HasActor);
            Button("停止", 99, 71, 80, () => Probe.Request("stop"), Owner);
            Button("状态", 186, 71, 80, () => Probe.Request("status"), () => true);
            Button("诊断", 273, 71, 81, () =>
            {
                Probe.StartDisplayDiagnostics();
                Probe.Request("combat");
            }, Owner);
            Button("跟随", 12, 106, 109, () => Probe.RequestGoal("跟随我"), Alive);
            Button("等候", 128, 106, 109, () => Probe.RequestGoal("原地等候"), Alive);
            Button("回来", 244, 106, 110, () => Probe.RequestGoal("回来"), Alive);

            teamStatus = Label("", 12, 143);
            for (int i = 0; i < Teams.Length; i++)
            {
                int team = i;
                Button(Teams[i], 12 + 58 * i, 164, 52, () => Probe.Request("team", team), Owner);
            }

            healthStatus = Label("", 12, 204);
            Button("−", 12, 225, 39, () => Adjust(-1), TestAlive);
            Button("+", 57, 225, 39, () => Adjust(1), TestAlive);
            Button("应用", 102, 225, 58, () => Probe.Request("test_health", health), TestAlive);
            Button("10 HP", 166, 225, 56, () => Probe.Request("test_health", Math.Min(10, Probe.PanelMaxLife)), TestAlive);
            Button("满血", 228, 225, 54, () => Probe.Request("test_health", Probe.PanelMaxLife), TestAlive);
            Button("测试死亡", 12, 263, 165, () => Probe.Request("test_death"), TestAlive);
            Button("立即重生", 185, 263, 169, () => Probe.Request("test_respawn"), () => Probe.PanelTestControls && Probe.PanelLife <= 0);
        }

        private static bool Owner() => Probe.CanControlActor;
        private static bool Alive() => Owner() && Probe.PanelLife > 0;
        private static bool TestAlive() => Probe.PanelTestControls && Alive();
        private void Adjust(int delta) => health = Math.Clamp(health + delta, 1, Math.Max(1, Probe.PanelMaxLife));
        internal void Toggle()
        {
            if (box.Parent == null) Append(box);
            else box.Remove();
        }

        public override void Update(GameTime gameTime)
        {
            base.Update(gameTime);
            if (launcher.IsMouseHovering) Main.LocalPlayer.mouseInterface = true;
            if (box.Parent == null) return;
            if (box.IsMouseHovering) Main.LocalPlayer.mouseInterface = true;
            actorStatus.SetText(!Probe.HasActor ? "尚未生成 AI" : Probe.PanelLife <= 0
                ? $"已死亡 · 重生倒计时 {Math.Max(0, (Probe.PanelRespawnTicks + 59) / 60)} 秒"
                : $"生命 {Probe.PanelLife}/{Probe.PanelMaxLife}" + (Owner() ? "" : " · 仅观察"));
            teamStatus.SetText($"队伍  {(Probe.HasActor ? Teams[Math.Clamp(Probe.PanelTeam, 0, 5)] : "—")}");
            health = Math.Clamp(health, 1, Probe.HasActor ? Math.Max(1, Probe.PanelMaxLife) : 100);
            healthStatus.SetText(Probe.PanelTestControls ? $"测试操作 · 设定 {health} HP" : "测试操作 · 需服务器启用");
            foreach (var (button, enabled) in buttons)
                button.BackgroundColor = !enabled() ? DisabledColor : button.IsMouseHovering ? new Color(67, 94, 136) : ButtonColor;
        }

        private UIText Label(string caption, int x, int y)
        {
            var label = new UIText(caption, 0.85f) { IgnoresMouseInteraction = true };
            label.Left.Set(x, 0);
            label.Top.Set(y, 0);
            box.Append(label);
            return label;
        }

        private void Button(string caption, int x, int y, int width, Action action, Func<bool> enabled)
        {
            var button = MakeButton(caption, x, y, width);
            button.OnLeftClick += (_, _) => { if (enabled()) action(); };
            box.Append(button);
            buttons.Add((button, enabled));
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
