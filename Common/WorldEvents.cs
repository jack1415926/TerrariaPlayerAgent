using System;
using System.Collections.Generic;
using Terraria;
using Terraria.GameContent.Events;
using Terraria.ID;

namespace TerrariaPlayerAgent.Common;

// Flags may overlap (e.g. an invasion on a Blood Moon). Never infer a new grant from a flag.
internal static class WorldEvents
{
    internal static bool Invasion => Main.invasionSize > 0 && Main.invasionType is 1 or 2 or 3 or 4;
    internal static bool Pillars => NPC.TowerActiveSolar || NPC.TowerActiveVortex || NPC.TowerActiveNebula || NPC.TowerActiveStardust;
    internal static bool Dangerous => Invasion || Main.bloodMoon || Main.eclipse || Main.pumpkinMoon || Main.snowMoon ||
        DD2Event.Ongoing || Pillars || NPC.MoonLordCountdown > 0;
    internal static bool Active(string name) => name switch
    {
        "哥布林军队" or "哥布林入侵" => Invasion && Main.invasionType == 1,
        "海盗入侵" => Invasion && Main.invasionType == 3,
        "火星暴乱" => Invasion && Main.invasionType == 4,
        "旧日军团" => DD2Event.Ongoing,
        "血月" => Main.bloodMoon,
        "日食" => Main.eclipse,
        "南瓜月" => Main.pumpkinMoon,
        "霜月" => Main.snowMoon,
        "天界柱" => Pillars,
        "月亮事件" => Pillars || NPC.MoonLordCountdown > 0,
        "入侵" => Invasion,
        _ => false
    };

    // The server advances NPC.waveNumber. Main.invasionProgressWave is the client HUD.
    private static int CurrentWave => Math.Max(0, Main.netMode == NetmodeID.MultiplayerClient
        ? Main.invasionProgressWave : NPC.waveNumber);

    internal static int Wave(string? name) =>
        name is "南瓜月" or "霜月" or "旧日军团" && Active(name) ? CurrentWave : 0;

    internal static string Describe()
    {
        var events = new List<string>();
        if (Invasion) events.Add((Main.invasionType switch { 1 => "哥布林军队", 2 => "雪人军团", 3 => "海盗入侵", _ => "火星暴乱" }) +
            $"，剩余规模 {Main.invasionSize}");
        foreach (string name in new[] { "血月", "日食", "南瓜月", "霜月", "旧日军团" })
            if (Active(name)) events.Add(name);
        if ((Main.pumpkinMoon || Main.snowMoon || DD2Event.Ongoing) && CurrentWave > 0)
            events.Add($"第 {CurrentWave} 波");
        if (NPC.TowerActiveSolar) events.Add("日耀柱");
        if (NPC.TowerActiveVortex) events.Add("星旋柱");
        if (NPC.TowerActiveNebula) events.Add("星云柱");
        if (NPC.TowerActiveStardust) events.Add("星尘柱");
        if (NPC.MoonLordCountdown > 0) events.Add($"月亮领主倒计时 {NPC.MoonLordCountdown} 刻");
        return events.Count == 0 ? "没有进行中的协作事件" : string.Join("、", events);
    }

    internal static bool MoonBoss(int type) => type is NPCID.MourningWood or NPCID.Pumpking or
        NPCID.Everscream or NPCID.SantaNK1 or NPCID.IceQueen;

    internal static int Priority(NPC npc, Player owner)
    {
        if (!Dangerous || (uint)npc.type >= NPCID.Count || npc.type == NPCID.None || owner.dead) return 0;
        int group = NPC.GetNPCInvasionGroup(npc.type);
        bool waveMember = Main.pumpkinMoon && group == -2 || Main.snowMoon && group == -1 ||
            DD2Event.Ongoing && NPCID.Sets.BelongsToInvasionOldOnesArmy[npc.type];
        bool member = waveMember || Invasion && group == Main.invasionType;
        bool lateWave = waveMember && CurrentWave >= 5;
        bool moonBoss = waveMember && MoonBoss(npc.type);
        bool moonElite = waveMember && npc.type is NPCID.HeadlessHorseman or NPCID.Poltergeist or NPCID.Splinterling or NPCID.Hellhound or
            NPCID.ElfCopter or NPCID.Flocko or NPCID.Krampus or NPCID.Yeti;
        return (member ? 32 : 0) + (moonBoss ? 48 : moonElite ? 20 : 0) + (lateWave && npc.damage >= 30 ? 16 : 0) +
            (npc.target == owner.whoAmI && owner.WithinRange(npc.Center, 144) ? 36 : 0);
    }
}
