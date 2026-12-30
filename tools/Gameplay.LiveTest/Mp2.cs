using System;
using System.IO;
using System.Linq;
using System.Text.Json;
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
    private int mp2Hits, mp2GunHits, mp2MagicHits, mp2StopTick;
    private float mp2StartX;
    private long mp2StartRev, mp2SwitchRev;
    private bool mp2SwitchedRole, mp2NightChanged;
    private Item[] mp2CtrlPack = [], mp2VisitorPack = [];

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
        mp2Hits = mp2GunHits = mp2MagicHits = mp2StopTick = 0;
        mp2SwitchedRole = mp2NightChanged = false;
        mp2StartX = p.Center.X;
        mp2StartRev = mp2SwitchRev = Demo.StopRevision;
        mp2CtrlPack = mp2VisitorPack = [];
        if (Id == "mp2-late-join")
        {
            p.armor[0] = new Item(ItemID.WoodHelmet);
            p.miscEquips[4] = new Item(ItemID.GrapplingHook);
            p.miscEquips[3] = new Item(ItemID.SlimySaddle);
            p.mount.SetMount(MountID.Slime, p);
        }
        if (Id is "mp2-boss-coop" or "mp2-class-switch")
        {
            oldDay = Main.dayTime;
            oldTime = Main.time;
            Main.dayTime = false;
            Main.time = 1200;
            mp2NightChanged = true;
            p.ConsumedLifeCrystals = 15;
            p.statLife = p.statLifeMax = p.statLifeMax2 = 400;
            p.armor[0] = new Item(ItemID.AdamantiteMask);
            p.armor[1] = new Item(ItemID.AdamantiteBreastplate);
            p.armor[2] = new Item(ItemID.AdamantiteLeggings);
            p.armor[3] = new Item(ItemID.LightningBoots);
            p.armor[4] = new Item(ItemID.ObsidianShield);
            if (Id == "mp2-boss-coop")
            {
                p.inventory[0] = new Item(ItemID.Megashark);
                p.inventory[1] = new Item(ItemID.GreaterHealingPotion, 2);
                p.inventory[54] = new Item(ItemID.CrystalBullet, 200);
            }
            else
            {
                p.ConsumedManaCrystals = 9;
                p.statMana = p.statManaMax = p.statManaMax2 = 200;
                p.inventory[0] = new Item(ItemID.Handgun);
                p.inventory[1] = new Item(ItemID.AmethystStaff);
                p.inventory[2] = new Item(ItemID.FieryGreatsword);
                p.inventory[54] = new Item(ItemID.MusketBall, 2);
            }
            mp2CtrlPack = Controller.inventory.Select(i => i.Clone()).ToArray();
            int vis = ActiveVisitorSlot(p);
            if (vis >= 0) mp2VisitorPack = Main.player[vis].inventory.Select(i => i.Clone()).ToArray();
            int slot = NPC.NewNPC(new EntitySource_Misc("LiveTest"), (int)p.Center.X + 160,
                (int)p.Center.Y - 90, NPCID.EyeofCthulhu, Target: p.whoAmI);
            if (slot < Main.maxNPCs && Main.npc[slot].type == NPCID.EyeofCthulhu)
            {
                enemy = Main.npc[slot];
                identity = enemy.GetGlobalNPC<CombatHitProbe>().SpawnIdentity;
                initialLife = enemy.life;
            }
        }
    }

    private void Mp2Event(JsonElement e)
    {
        if (Demo.Actor is not { } p || enemy == null) return;
        string? kind = e.GetProperty("kind").GetString();
        if (kind is not ("item-hit" or "projectile-hit") || e.GetProperty("attacker").GetInt32() != p.whoAmI ||
            kind == "projectile-hit" && e.GetProperty("projectileOwner").GetInt32() != p.whoAmI) return;
        if (e.GetProperty("npc").GetInt32() != enemy.whoAmI || e.GetProperty("damage").GetInt32() <= 0) return;
        mp2Hits++;
        int item = e.GetProperty("item").GetInt32();
        if (item == ItemID.Handgun) mp2GunHits++;
        if (item == ItemID.AmethystStaff) mp2MagicHits++;
    }

    private bool InventoriesIntact(int visitorSlot)
    {
        bool ctrlOk = mp2CtrlPack.Length == Controller.inventory.Length &&
            !mp2CtrlPack.Where((item, slot) => !WorldChest.Equivalent(item, Controller.inventory[slot])).Any();
        bool visOk = visitorSlot >= 0 && mp2VisitorPack.Length == Main.player[visitorSlot].inventory.Length &&
            !mp2VisitorPack.Where((item, slot) => !WorldChest.Equivalent(item, Main.player[visitorSlot].inventory[slot])).Any();
        return ctrlOk && visOk;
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
                int scaleMode = Main.masterMode ? GameModeID.Master : GameModeID.Expert;
                Main.GameMode = scaleMode;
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
                int scaleMode = Main.masterMode ? GameModeID.Master : GameModeID.Expert;
                Main.GameMode = scaleMode;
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
        if (Id == "mp2-boss-coop")
        {
            if (enemy == null) { Finish("BLOCKED", "Eye of Cthulhu spawn unavailable"); return true; }
            if (mp2Step == 0 && age >= 25) { SendVisitor("action", "stop"); mp2Step = 1; }
            if (mp2Step == 1 && age >= 60) { SendVisitor("goal", "向右走三秒"); mp2Step = 2; }
            if (mp2Step == 2 && age >= 95) { SendVisitor("action", "remove"); mp2Step = 3; }
            if (mp2Step == 3 && mp2Hits >= 4 && age >= 135)
            {
                if (accepted != true || Tasks.CurrentGoalId == null || Count(p, ItemID.CrystalBullet) >= 200)
                { Finish("FAIL", $"Visitor interrupted boss fight or no AI ammo spent (hits={mp2Hits}, goal={Tasks.CurrentGoalId})"); return true; }
                mp2SwitchRev = Demo.StopRevision;
                Send("goal", "原地等候");
                mp2Step = 4;
                return WaitFor("mp2-boss-coop: switched order mid-combat to 原地等候");
            }
            if (mp2Step == 4 && Tasks.CurrentGoalId == null && age >= 190)
            {
                mp2SwitchRev = Demo.StopRevision;
                mp2StopTick = age;
                Send("action", "stop");
                mp2Step = 5;
                return WaitFor("mp2-boss-coop: sent final stop");
            }
            if (mp2Step == 5 && age >= mp2StopTick + 45)
            {
                bool clean = Demo.StopRevision > mp2SwitchRev && Tasks.CurrentGoalId == null &&
                    !p.controlUseItem && !p.controlLeft && !p.controlRight && InventoriesIntact(other);
                Log("mp2-boss-coop", new { mp2Hits, ammo = Count(p, ItemID.CrystalBullet), clean, intact = InventoriesIntact(other) });
                if (clean) Pass();
                else Finish("FAIL", $"Mid-combat switch/stop or inventory isolation failed (rev={Demo.StopRevision}/{mp2SwitchRev}, intact={InventoriesIntact(other)})");
                return true;
            }
            return WaitFor($"mp2-boss-coop: step={mp2Step}, hits={mp2Hits}, age={age}");
        }
        if (Id == "mp2-class-switch")
        {
            if (enemy == null) { Finish("BLOCKED", "Eye of Cthulhu spawn unavailable"); return true; }
            if (mp2Step == 0 && mp2GunHits >= 1 && mp2MagicHits >= 1 && Count(p, ItemID.MusketBall) == 0 && p.statMana < 200)
            {
                mp2SwitchRev = Demo.StopRevision;
                mp2StopTick = age;
                Send("action", "stop");
                mp2Step = 1;
                return WaitFor("mp2-class-switch: gun->magic adaptation verified, sent stop");
            }
            if (mp2Step == 1 && age >= mp2StopTick + 45)
            {
                bool clean = Demo.StopRevision > mp2SwitchRev && Tasks.CurrentGoalId == null &&
                    !p.controlUseItem && !p.controlLeft && !p.controlRight && InventoriesIntact(other);
                Log("mp2-class-switch", new { mp2GunHits, mp2MagicHits, bullets = Count(p, ItemID.MusketBall), p.statMana, clean });
                if (clean) Pass();
                else Finish("FAIL", $"Class switch stop or isolation failed (gun={mp2GunHits}, magic={mp2MagicHits}, intact={InventoriesIntact(other)})");
                return true;
            }
            return WaitFor($"mp2-class-switch: step={mp2Step}, gun={mp2GunHits}, magic={mp2MagicHits}, bullets={Count(p, ItemID.MusketBall)}, mana={p.statMana}");
        }
        return false;
    }

    private void EndMp2()
    {
        if (mp2NightChanged)
        {
            Main.dayTime = oldDay;
            Main.time = oldTime;
            mp2NightChanged = false;
        }
        if (enemy != null && ReferenceEquals(identity, enemy.GetGlobalNPC<CombatHitProbe>().SpawnIdentity))
            enemy.active = false;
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
