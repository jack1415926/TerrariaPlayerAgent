using System;
using System.IO;
using System.Linq;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.IO;

namespace TerrariaPlayerAgent.Common;

public sealed partial class LiveTest
{
    private static PlayerFileData RenameVisitor(On_Player.orig_LoadPlayer orig, string playerPath, bool cloudSave)
    {
        PlayerFileData data = orig(playerPath, cloudSave);
        if (Environment.GetEnvironmentVariable("TPA_LIVE_CLIENT") == "visitor" && data?.Player != null &&
            !data.Player.name.EndsWith("_v2", StringComparison.Ordinal))
            data.Player.name += "_v2";
        return data!;
    }

    private int mp2Step, mp2JoinTick, mp2OldGameMode = -1;
    private int mp2CombatPlayers, mp2CombatHp, mp2CombatScaledFor;
    private float mp2StartX;
    private long mp2StartRev;
    private bool mp2SwitchedRole;

    private int ActiveVisitorSlot(Player actor) =>
        Enumerable.Range(0, Main.maxPlayers).FirstOrDefault(
            i => i != Probe.ControllerSlot && i != actor.whoAmI &&
                 Main.player[i].active && Netplay.Clients[i].State == 10, -1);

    private void PrepareMp2(Player p)
    {
        mp2Step = 0;
        mp2JoinTick = 0;
        mp2OldGameMode = -1;
        mp2CombatPlayers = mp2CombatHp = mp2CombatScaledFor = 0;
        mp2SwitchedRole = false;
        mp2StartX = p.Center.X;
        mp2StartRev = Demo.StopRevision;
        if (Id == "mp2-late-join")
        {
            p.armor[0] = new Item(ItemID.WoodHelmet);
            p.miscEquips[4] = new Item(ItemID.GrapplingHook);
            p.miscEquips[3] = new Item(ItemID.SlimySaddle);
            p.mount.SetMount(MountID.Slime, p);
        }
    }

    private bool ObserveMp2(Player p)
    {
        if (Id == "mp2-late-join")
        {
            if (!File.Exists(PathOf("ready-visitor")))
                File.WriteAllText(PathOf("ready-visitor"), "1");
            int visitor = ActiveVisitorSlot(p);
            if (!File.Exists(PathOf("visitor-joined")) || visitor < 0)
                return WaitFor($"mp2-late-join: waiting visitor join (marker={File.Exists(PathOf("visitor-joined"))}, slot={visitor})");
            if (mp2JoinTick == 0)
            {
                mp2JoinTick = age;
                Log("visitor-online", new { visitor, p.mount.Active, p.mount.Type, hook = p.miscEquips[4].type });
            }
            if (age - mp2JoinTick >= 90 && p.mount.Active && p.mount.Type == MountID.Slime && p.miscEquips[4].type == ItemID.GrapplingHook)
            {
                Pass();
                return true;
            }
            return WaitFor($"mp2-late-join: collecting mirror samples ({age - mp2JoinTick}/90)");
        }
        int other = ActiveVisitorSlot(p);
        if (other < 0)
        {
            Finish("BLOCKED", "Visitor client not connected");
            return true;
        }
        if (Id == "mp2-defense")
        {
            if (mp2Step == 0 && age >= 45) { mp2StartRev = Demo.StopRevision; SendVisitor("status", ""); mp2Step++; }
            if (mp2Step == 1 && age >= 120) { SendVisitor("action", "stop"); mp2Step++; }
            if (mp2Step == 2 && age >= 180) { SendVisitor("goal", "向右走三秒"); mp2Step++; }
            if (mp2Step == 3 && age >= 240) { SendVisitor("action", "remove"); mp2Step++; }
            if (age > 60 && (!Tasks.LiveFollowing || p.dead || Controller.dead || Demo.StopRevision != mp2StartRev))
            { Finish("FAIL", "Controller defense interrupted"); return true; }
            if (age >= nextGroup && enemy is not { active: true })
            {
                if (!SpawnTarget(p, -2)) return true;
                nextGroup += 210;
            }
            if (age >= 600 && defense && hitCount >= 2 && lastHit > 260 && mp2Step == 4 && accepted == true)
            { Pass(); return true; }
            return WaitFor($"mp2-defense: {hitCount} hits, last {lastHit}, visitor stage {mp2Step}");
        }
        if (Id == "mp2-observer-denied")
        {
            if (mp2Step == 0)
            {
                mp2StartX = p.Center.X;
                mp2StartRev = Demo.StopRevision;
                mp2Step = 1;
                SendVisitor("status", "");
                return WaitFor("mp2-observer: sent status");
            }
            if (mp2Step == 1 && age >= 30) { mp2Step = 2; SendVisitor("goal", "向右走三秒"); return WaitFor("mp2-observer: sent goal"); }
            if (mp2Step == 2 && age >= 60) { mp2Step = 3; SendVisitor("action", "stop"); return WaitFor("mp2-observer: sent stop"); }
            if (mp2Step == 3 && age >= 90) { mp2Step = 4; SendVisitor("action", "remove"); return WaitFor("mp2-observer: sent remove"); }
            if (mp2Step == 4 && age >= 150)
            {
                if (Demo.Actor == p && Probe.ControllerValid && Demo.StopRevision == mp2StartRev &&
                    Math.Abs(p.Center.X - mp2StartX) < 4 && Tasks.CurrentGoalId == null)
                    Pass();
                else Finish("FAIL", "Visitor altered AI state or stopRevision");
                return true;
            }
            return WaitFor($"mp2-observer: step={mp2Step}, age={age}");
        }
        if (Id == "mp2-private-isolation")
        {
            if (age >= 60 && replies.Contains("功能装备"))
            {
                Pass();
                return true;
            }
            return WaitFor($"mp2-private: waiting controller reply (age={age})");
        }
        if (Id == "mp2-boss-scaling")
        {
            if (mp2Step == 0 && age >= 15)
            {
                mp2OldGameMode = Main.GameMode;
                Main.GameMode = GameModeID.Expert;
                mp2CombatPlayers = NPC.GetActivePlayerCount();
                int slot = NPC.NewNPC(new EntitySource_Misc("LiveTest"), (int)p.Center.X + 240, (int)p.Center.Y - 120, NPCID.EyeofCthulhu);
                if (slot >= Main.maxNPCs) { Finish("BLOCKED", "No NPC slot for combat scaling check"); return true; }
                NPC eye = Main.npc[slot];
                mp2CombatHp = eye.lifeMax;
                mp2CombatScaledFor = eye.statsAreScaledForThisManyPlayers;
                eye.active = false;
                Main.GameMode = mp2OldGameMode;
                mp2Step = 1;
                mp2SwitchedRole = true;
                Send("edit", "begin");
                return WaitFor("mp2-scaling: switching to logistics");
            }
            if (mp2Step == 1 && Demo.Role.IsLogistics && age >= 45)
            {
                Main.GameMode = GameModeID.Expert;
                int logisticsPlayers = NPC.GetActivePlayerCount();
                int slot = NPC.NewNPC(new EntitySource_Misc("LiveTest"), (int)p.Center.X + 240, (int)p.Center.Y - 120, NPCID.EyeofCthulhu);
                if (slot >= Main.maxNPCs) { Finish("BLOCKED", "No NPC slot for logistics scaling check"); return true; }
                NPC eye = Main.npc[slot];
                int logisticsHp = eye.lifeMax;
                int logisticsScaledFor = eye.statsAreScaledForThisManyPlayers;
                eye.active = false;
                Main.GameMode = mp2OldGameMode;
                mp2OldGameMode = -1;
                Log("mp2-scaling", new { mp2CombatPlayers, logisticsPlayers, mp2CombatScaledFor, logisticsScaledFor, mp2CombatHp, logisticsHp });
                Send("edit", "restore");
                mp2SwitchedRole = false;
                mp2Step = 2;
                if (mp2CombatPlayers == 3 && logisticsPlayers == 2 &&
                    mp2CombatScaledFor == 3 && logisticsScaledFor == 2 &&
                    mp2CombatHp > logisticsHp)
                    Pass();
                else Finish("FAIL", $"Unexpected scaling: combat={mp2CombatPlayers}p/{mp2CombatHp}hp vs logistics={logisticsPlayers}p/{logisticsHp}hp");
                return true;
            }
            return WaitFor($"mp2-scaling: step={mp2Step}, role={Demo.Role.ModeKey}");
        }
        return false;
    }

    private void EndMp2()
    {
        if (mp2OldGameMode >= 0)
        {
            Main.GameMode = mp2OldGameMode;
            mp2OldGameMode = -1;
        }
        if (mp2SwitchedRole)
        {
            Send("edit", "restore");
            mp2SwitchedRole = false;
        }
    }
}
