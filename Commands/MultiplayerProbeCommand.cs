using System;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;
using TerrariaPlayerAgent.Common;

namespace TerrariaPlayerAgent.Commands;

// Deliberately separate from /tpa until multiplayer mechanics are verified.
public sealed class MultiplayerProbeCommand : ModCommand
{
    public override string Command => "tpamp";
    public override CommandType Type => CommandType.Chat;
    public override string Usage => "/tpamp spawn [new] | status | compat | llm [reload|test|preset <name>] | goal <text> | chat <text> | diag | combat | team 0-5 | left/right 1-10 | attack left/right [1] | equip iron/wood | stop | remove";
    public override string Description => "多人联机 AI 队友指令（生成/恢复、状态、模型配置、目标、聊天与控制）。";

    public override void Action(CommandCaller caller, string input, string[] args)
    {
        if (Main.netMode != NetmodeID.MultiplayerClient)
        {
            caller.Reply("[TPA] /tpamp 仅在多人联机世界（Host & Play 或独立专服）中可用。");
            return;
        }
        string action = args.Length > 0 ? args[0].ToLowerInvariant() : "";
        if (action == "spawn" && args.Length == 2 && args[1] == "new")
        {
            ModContent.GetInstance<MultiplayerProbe>().Request("spawn_new");
            return;
        }
        if (action is "goal" or "chat")
        {
            string text = string.Join(" ", args, 1, args.Length - 1).Trim();
            int limit = action == "chat" ? 300 : 500;
            if (text.Length < 1 || text.Length > limit) { caller.Reply($"[TPA] 内容长度须在 1–{limit} 字之间。"); return; }
            var probe = ModContent.GetInstance<MultiplayerProbe>();
            if (action == "chat") probe.RequestChat(text);
            else
            {
                var selection = Main.LocalPlayer.GetModPlayer<ConstructionWandSelection>();
                if (ConstructionArea.TryReadSelectionAction(text, out string selectionAction))
                {
                    if (selection.Area is not { } area) { caller.Reply("[TPA] 请先用施工魔杖点击两个对角，锁定选区。"); return; }
                    text = ConstructionArea.SelectionCommand(area, selectionAction);
                }
                if (text.Contains("标记处", StringComparison.Ordinal))
                {
                    if (selection.Mark is not { } mark || !Main.LocalPlayer.HasItem(ModContent.ItemType<ConstructionWand>()))
                    { caller.Reply("[TPA] 请先用施工魔杖点选并标记目标。"); return; }
                    text = text.Replace("标记处", $" {mark.X} {mark.Y} ", StringComparison.Ordinal);
                }
                probe.RequestGoal(text);
            }
            return;
        }
        if (action == "diag" && args.Length == 1)
        {
            ModContent.GetInstance<MultiplayerProbe>().PrintDiagnostics(caller);
            return;
        }
        if (action == "llm")
        {
            if (args.Length == 1)
            {
                ModContent.GetInstance<MultiplayerProbe>().Request("llm_status");
                return;
            }
            if (args.Length == 2 && args[1].Equals("reload", StringComparison.OrdinalIgnoreCase))
            {
                ModContent.GetInstance<MultiplayerProbe>().Request("llm_reload");
                return;
            }
            if (args.Length == 2 && args[1].Equals("test", StringComparison.OrdinalIgnoreCase))
            {
                ModContent.GetInstance<MultiplayerProbe>().Request("llm_test");
                return;
            }
            if (args[1].Equals("preset", StringComparison.OrdinalIgnoreCase))
            {
                if (args.Length == 2)
                {
                    caller.Reply($"[TPA] 用法：/tpamp llm preset <{Common.BuiltInAgent.LlmSettings.PresetNamesText}>");
                    return;
                }
                if (args.Length == 3 && args[2].Length <= 32)
                {
                    ModContent.GetInstance<MultiplayerProbe>().Request("llm_preset:" + args[2].Trim().ToLowerInvariant());
                    return;
                }
            }
            caller.Reply($"[TPA] 用法：/tpamp llm [reload | test | preset <{Common.BuiltInAgent.LlmSettings.PresetNamesText}>]");
            return;
        }
        if (action == "equip")
        {
            if (args.Length == 2 && args[1] is "iron" or "wood")
            {
                ModContent.GetInstance<MultiplayerProbe>().Request($"equip_{args[1]}");
                return;
            }
            caller.Reply("[TPA] 用法：/tpamp equip iron|wood（仅限隔离测试环境）。");
            return;
        }
        if (action == "attack")
        {
            if (!MultiplayerAttackPolicy.TryParseCommand(args, out string attackAction, out int seconds))
            {
                caller.Reply(Usage);
                return;
            }
            ModContent.GetInstance<MultiplayerProbe>().Request(attackAction, seconds);
            return;
        }
        int value = 0;
        bool valid = action is "spawn" or "status" or "compat" or "stop" or "remove" or "combat"
            ? args.Length == 1
            : args.Length == 2 && int.TryParse(args[1], out value) &&
                (action == "team" ? value is >= 0 and <= 5 :
                    action is "left" or "right" && value is >= 1 and <= 10);
        if (!valid) { caller.Reply(Usage); return; }
        ModContent.GetInstance<MultiplayerProbe>().Request(action, value);
    }
}
