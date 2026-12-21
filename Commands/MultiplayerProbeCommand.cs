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
    public override string Usage => "/tpamp spawn [new] | status | llm [reload] | goal <text> | chat <text> | diag | combat | team 0-5 | left/right 1-10 | attack left/right [1] | equip iron/wood | stop | remove";
    public override string Description => "Experimental multiplayer player probe.";

    public override void Action(CommandCaller caller, string input, string[] args)
    {
        if (Main.netMode != NetmodeID.MultiplayerClient)
        {
            caller.Reply("Use this probe in a multiplayer test world.");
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
            if (text.Length < 1 || text.Length > limit) { caller.Reply($"Text must contain 1-{limit} characters."); return; }
            var probe = ModContent.GetInstance<MultiplayerProbe>();
            if (action == "chat") probe.RequestChat(text);
            else
            {
                var selection = Main.LocalPlayer.GetModPlayer<ConstructionWandSelection>();
                const string areaPlacement = "在选区里放置";
                if (text.StartsWith("在选区里", StringComparison.Ordinal) || text.StartsWith("在选区内", StringComparison.Ordinal))
                {
                    if (selection.Area is not { } area) { caller.Reply("先用施工魔杖点击两个对角，锁定选区。"); return; }
                    bool single = text.StartsWith(areaPlacement, StringComparison.Ordinal) && !text.StartsWith("在选区里放置绳索");
                    string actionText = text[(single ? areaPlacement.Length : 4)..].Trim();
                    text = $"{(single ? "施工选区" : "批量施工")} {area.X} {area.Y} {area.Width} {area.Height} {actionText}";
                }
                if (text.Contains("标记处", StringComparison.Ordinal))
                {
                    if (selection.Mark is not { } mark || !Main.LocalPlayer.HasItem(ModContent.ItemType<ConstructionWand>()))
                    { caller.Reply("先用施工魔杖点选并标记目标。"); return; }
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
            caller.Reply("Usage: /tpamp llm [reload]");
            return;
        }
        if (action == "equip")
        {
            if (args.Length == 2 && args[1] is "iron" or "wood")
            {
                ModContent.GetInstance<MultiplayerProbe>().Request($"equip_{args[1]}");
                return;
            }
            caller.Reply("Use /tpamp equip iron/wood (isolated test fixture only).");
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
        bool valid = action is "spawn" or "status" or "stop" or "remove" or "combat"
            ? args.Length == 1
            : args.Length == 2 && int.TryParse(args[1], out value) &&
                (action == "team" ? value is >= 0 and <= 5 :
                    action is "left" or "right" && value is >= 1 and <= 10);
        if (!valid) { caller.Reply(Usage); return; }
        ModContent.GetInstance<MultiplayerProbe>().Request(action, value);
    }
}
