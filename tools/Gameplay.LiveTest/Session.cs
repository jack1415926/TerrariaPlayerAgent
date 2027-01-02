using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.ModLoader.IO;

namespace TerrariaPlayerAgent.Common;

public sealed partial class LiveTest
{
    private static LiveTest? client;
    private bool isVisitor, visitorMarked;
    private string clientCase = "";
    private TagCompound? memory;
    private ulong inputTick;
    private string? boundGoal, observedGoal;
    private string lastStage = "";
    private int samples;
    private string suffix => Environment.GetEnvironmentVariable("TPA_LIVE_RELOAD") == "1" ? "-reload" : "";
    private string ClientLogFile => isVisitor ? "client2-events.jsonl" : "client-events.jsonl";

    private static object DeliveryInventory(Player p) => new
    {
        bows = Count(p, ItemID.WoodenBow),
        arrows = Count(p, ItemID.WoodenArrow),
        slots = p.inventory.Select((i, slot) => new { slot, i.type, i.stack })
            .Where(i => i.type is ItemID.WoodenBow or ItemID.WoodenArrow).ToArray()
    };

    private static void AppendLineShared(string path, string line, bool swallowOnExhaustion = false)
    {
        byte[] bytes = System.Text.Encoding.UTF8.GetBytes(line);
        for (int attempt = 0; attempt < 8; attempt++)
        {
            try
            {
                using var fs = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                fs.Write(bytes, 0, bytes.Length);
                return;
            }
            catch (IOException) when (attempt < 7)
            {
                System.Threading.Thread.Sleep(4);
            }
            catch (IOException) when (swallowOnExhaustion)
            {
                return;
            }
        }
    }

    private static string[]? TryReadLinesShared(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(fs, System.Text.Encoding.UTF8);
            var lines = new System.Collections.Generic.List<string>();
            while (reader.ReadLine() is { } row) lines.Add(row);
            return lines.ToArray();
        }
        catch (IOException)
        {
            return null;
        }
    }

    private void ClientEvent(string kind, object data)
    {
        string activeCase = clientCase != "" ? clientCase : isVisitor ? ReadCurrentCaseId() : "";
        if (activeCase == "") return;
        string line = JsonSerializer.Serialize(new
        {
            id = activeCase,
            time = DateTime.UtcNow,
            tick = Main.GameUpdateCount,
            kind,
            data
        }) + "\n";
        AppendLineShared(PathOf(ClientLogFile), line, swallowOnExhaustion: true);
    }

    private string ReadCurrentCaseId()
    {
        string path = PathOf("current-case");
        if (!File.Exists(path)) return "";
        return TryReadLinesShared(path) is { Length: > 0 } rows ? rows[0].Trim() : "";
    }

    internal static void Sent(long sequence, string text, bool automatic) =>
        client?.ClientEvent("sent", new { sequence, text, automatic, dispatchSerial = client.dispatchSerial });

    internal static void ClientReply(string text) =>
        client?.ClientEvent("client-reply", new { text, canControl = Probe.CanControlActor });

    private string ClientBaseCase => tests.FirstOrDefault(t => t.id == clientCase)?.baseId ?? clientCase;

    private int MirrorInterval()
    {
        if (isVisitor) return 6;
        if (ClientBaseCase == "soak-motion") return 120;
        if (ClientBaseCase == "handoff-msg") return 6;
        Test? match = tests.FirstOrDefault(t => t.id == clientCase);
        if (match == null) return 30;
        return ResolveHandler(match) switch
        {
            "sync" or "mp2" => 6,
            "motion" or "battle" or "boss" or "fishing" or "physics" => 30,
            _ => 60
        };
    }

    private void Mirror()
    {
        if (!isVisitor && clientCase == "") return;
        int every = MirrorInterval();
        if (ticks % every != 0) return;
        if (!isVisitor && ClientBaseCase == "handoff-msg") ClientEvent("inventory", DeliveryInventory(Main.LocalPlayer));
        var p = Probe.LiveMirror;
        ClientEvent("mirror", new
        {
            serverTick = Probe.LiveTick,
            exists = p != null,
            canControl = Probe.CanControlActor,
            x = p?.Center.X,
            y = p?.Bottom.Y,
            mount = p?.mount.Type,
            mounted = p?.mount.Active,
            life = Probe.PanelLife,
            mana = Probe.PanelMana,
            max = Probe.PanelMaxLife,
            dead = Probe.PanelDead,
            name = Probe.ActorName,
            role = Probe.MirrorRole.ModeKey,
            activity = Probe.PanelActivity,
            gear = p?.miscEquips.Select(i => i.type).ToArray(),
            armor = p?.armor.Take(3).Select(i => i.type).ToArray(),
            held = p?.HeldItem.type,
            animation = p?.itemAnimation,
            hair = p?.hair,
            hairRgb = Probe.MirrorAppearance.HairColor.ToHex(),
            entities = p == null ? null : Main.projectile.Where(q => q.active && q.owner == p.whoAmI)
                .Take(20).Select(q => new { q.type, q.bobber, q.minion, q.sentry, q.identity }).ToArray()
        });
    }

    private void VisitorClient()
    {
        ticks++;
        if (!visitorMarked && ticks >= 15)
        {
            visitorMarked = true;
            File.WriteAllText(PathOf("visitor-joined"), Main.myPlayer.ToString());
        }
        string cur = ReadCurrentCaseId();
        if (cur != "") clientCase = cur;
        Mirror();
        string request = PathOf($"request-visitor-{serial + 1}");
        if (ticks % 2 != 0 || !File.Exists(request)) return;
        string[]? cmd = TryReadLinesShared(request);
        if (cmd == null) return;
        serial++;
        if (cmd.Length > 2 && cmd[2] != "") clientCase = cmd[2];
        ClientEvent("dispatch", new { serial, entry = cmd[0], command = cmd[1], visitor = true });
        if (cmd[0] == "action") Probe.Request(cmd[1]);
        else if (cmd[0] == "goal")
        {
            string input = "/tpamp goal " + cmd[1];
            ModContent.GetInstance<Commands.MultiplayerProbeCommand>().Action(new Caller(), input, input.Split(' ')[1..]);
        }
        else if (cmd[0] == "status")
        {
            string input = "/tpamp status";
            ModContent.GetInstance<Commands.MultiplayerProbeCommand>().Action(new Caller(), input, ["status"]);
        }
        else if (cmd[0] == "message") Probe.RequestCompanionMessage(cmd[1]);
    }

    private void CleanupWorldAfterCase(bool preserveInvasion)
    {
        Main.pumpkinMoon = Main.snowMoon = Main.bloodMoon = Main.eclipse = Main.slimeRain = false;
        Main.fastForwardTimeToDawn = Main.fastForwardTimeToDusk = false;
        Main.raining = false;
        Main.rainTime = 0;
        Main.dayTime = true;
        Main.time = 18000;
        if (!preserveInvasion)
        {
            Main.invasionType = Main.invasionSize = Main.invasionSizeStart = 0;
            NPC.waveNumber = 0;
            NPC.waveKills = 0;
            NPC.totalInvasionPoints = 0;
            NPC.MoonLordCountdown = 0;
        }
        bool keepLunarTowers = preserveInvasion && NPC.LunarApocalypseIsUp;
        int aiSlot = Demo.Actor?.whoAmI ?? -1;
        foreach (var q in Main.ActiveProjectiles)
            if (q.hostile || (aiSlot >= 0 && q.owner == aiSlot)) q.active = false;
        foreach (var n in Main.ActiveNPCs)
            if (!n.friendly && !n.townNPC &&
                !(keepLunarTowers && n.type is NPCID.LunarTowerSolar or NPCID.LunarTowerVortex or NPCID.LunarTowerNebula or NPCID.LunarTowerStardust) &&
                (!preserveInvasion || InArena(n.Center))) n.active = false;
        Main.wofNPCIndex = -1;
    }

    private void ResetWorldAndActors(Player p)
    {
        // Only after a genuine stop acknowledgement. Clear cached world/receipt state between tests.
        if (Tasks.LatestGoalId != null || Tasks.LiveIntent != "none")
            throw new InvalidOperationException("dirty_fixture: Previous command still pending after stop");
        Tasks.ClearWorldState();
        memory ??= FacilityMemory.Current.Save();
        FacilityMemory.Current.Restore(memory);
        bool keepInvasion = Id == "event-supply" || PillarBoss;
        CleanupWorldAfterCase(keepInvasion);
        // Remove the slot and sync it. Inactive flags alone leave stale overflow
        // items visible to the client during the following scenario.
        for (int slot = 0; slot < Main.maxItems; slot++)
        {
            Item drop = Main.item[slot];
            if (!drop.active || !InArena(drop.Center)) continue;
            Main.item[slot] = new Item();
            NetMessage.SendData(MessageID.SyncItem, number: slot);
        }
        // A shallow TurnToAir leaves wingSlot and other accessory fields on the item.
        foreach (var item in p.inventory.Concat(p.armor).Concat(p.miscEquips)) item.TurnToAir(true);
        p.mount.Dismount(p);
        Array.Clear(p.buffType);
        Array.Clear(p.buffTime);
        p.immune = false;
        p.immuneTime = 0;
        p.potionDelay = 0;
        p.ConsumedLifeCrystals = p.ConsumedLifeFruit = p.ConsumedManaCrystals = 0;
        p.statLife = p.statLifeMax = p.statLifeMax2 = 100;
        p.statMana = p.statManaMax = p.statManaMax2 = 20;
        p.manaRegenDelay = 0;
        p.wingTime = p.wingTimeMax = 0;
        p.rocketTime = 0;
        p.empressBrooch = false;
        p.extraAccessory = false;
        p.shadowDodge = false;
        p.shadowDodgeTimer = 0;
        p.noKnockback = false;
        p.dashDelay = 0;
        p.direction = 1;
        p.releaseUseItem = true;
        p.itemTime = p.itemAnimation = p.reuseDelay = 0;
        p.ClearBuff(BuffID.PotionSickness);
        boundGoal = observedGoal = null;
        lastStage = "";
        samples = 0;
        received = false;
        inputTick = 0;
        observedNpcs.Clear();
        observedProjs.Clear();
        observedBuffs.Clear();
    }

    private void NoteEntityIds(int npcType = 0, int projType = 0, int buffType = 0)
    {
        if (npcType > 0) observedNpcs.Add(npcType);
        if (projType > 0) observedProjs.Add(projType);
        if (buffType > 0) observedBuffs.Add(buffType);
    }

    private int[] ActiveDebuffs(Player p)
    {
        var list = new System.Collections.Generic.List<int>();
        for (int i = 0; i < p.buffType.Length; i++)
        {
            int t = p.buffType[i];
            if (t <= 0 || p.buffTime[i] <= 0) continue;
            // Terraria marks un-cancellable station/equip auras in Main.debuff[]; exclude benign buffs so only genuine combat debuffs surface.
            if (t is BuffID.PotionSickness or BuffID.ManaSickness or BuffID.Campfire or BuffID.HeartLamp or BuffID.CatBast
                or BuffID.Sunflower or BuffID.PeaceCandle or BuffID.StarInBottle or BuffID.DryadsWard or BuffID.Honey
                or BuffID.Werewolf or BuffID.Merfolk or BuffID.ShadowDodge or BuffID.IceBarrier or BuffID.PaladinsShield)
                continue;
            if (t < Main.debuff.Length && Main.debuff[t])
            {
                list.Add(t);
                observedBuffs.Add(t);
            }
        }
        return list.ToArray();
    }

    private static int HealingPotionCount(Player p)
    {
        int total = 0;
        for (int i = 0; i < 50; i++)
            if (p.inventory[i] is { IsAir: false, potion: true, healLife: > 0 } item)
                total += item.stack;
        return total;
    }

    private static string? ResolveNpcName(int type) =>
        type <= 0 ? null :
        NPCID.Search.TryGetName(type, out string name) ? name :
        NPCLoader.GetNPC(type)?.Name;

    private static string? ResolveProjName(int type) =>
        type <= 0 ? null :
        ProjectileID.Search.TryGetName(type, out string name) ? name :
        ProjectileLoader.GetProjectile(type)?.Name;

    private static string? ResolveBuffName(int type) =>
        type <= 0 ? null :
        BuffID.Search.TryGetName(type, out string name) ? name :
        BuffLoader.GetBuff(type)?.Name;

    private void EmitEntityNames()
    {
        if (observedNpcs.Count == 0 && observedProjs.Count == 0 && observedBuffs.Count == 0) return;
        var npc = new System.Collections.Generic.Dictionary<string, string>();
        foreach (int id in observedNpcs)
            if (ResolveNpcName(id) is { } name) npc[id.ToString()] = name;
        var proj = new System.Collections.Generic.Dictionary<string, string>();
        foreach (int id in observedProjs)
            if (ResolveProjName(id) is { } name) proj[id.ToString()] = name;
        var buff = new System.Collections.Generic.Dictionary<string, string>();
        foreach (int id in observedBuffs)
            if (ResolveBuffName(id) is { } name) buff[id.ToString()] = name;
        if (npc.Count > 0 || proj.Count > 0 || buff.Count > 0)
            Log("id-names", new { npc, proj, buff });
    }

    private void VerifyCleanFixture(Player p)
    {
        if (!Controller.active || Controller.dead || Controller.statLife <= 0)
            throw new InvalidOperationException($"dirty_fixture: Controller unavailable (active={Controller.active}, dead={Controller.dead}, life={Controller.statLife})");
        if (Main.pumpkinMoon || Main.snowMoon || Main.bloodMoon || Main.eclipse)
            throw new InvalidOperationException($"dirty_fixture: Active world event (pumpkin={Main.pumpkinMoon}, snow={Main.snowMoon}, blood={Main.bloodMoon}, eclipse={Main.eclipse})");
        bool keepInvasion = Id == "event-supply" || PillarBoss;
        if (!keepInvasion && Main.invasionType != 0)
            throw new InvalidOperationException($"dirty_fixture: Residual invasionType={Main.invasionType}");
        if (!keepInvasion)
        {
            foreach (var n in Main.ActiveNPCs)
                if (!n.friendly && !n.townNPC && n.lifeMax > 5)
                    throw new InvalidOperationException($"dirty_fixture: Residual hostile NPC #{n.type} at ({n.Center.X / 16f:F0},{n.Center.Y / 16f:F0})");
        }
        if (p.statLifeMax != 100 || p.statLifeMax2 != 100 || p.statManaMax != 20 || p.statManaMax2 != 20)
            throw new InvalidOperationException($"dirty_fixture: Actor stats not reset (HP={p.statLifeMax}/{p.statLifeMax2}, MP={p.statManaMax}/{p.statManaMax2})");
        if (Tasks.CurrentGoalId != null || Tasks.LiveIntent != "none")
            throw new InvalidOperationException($"dirty_fixture: Residual task/intent (goal={Tasks.CurrentGoalId}, intent={Tasks.LiveIntent})");
    }

    private bool InArena(Microsoft.Xna.Framework.Vector2 point) =>
        Math.Abs(point.X / 16 - X) < 120 && Math.Abs(point.Y / 16 - Y) < 36;

    private void Stage(Player p)
    {
        string? goal = Tasks.CurrentGoalId;
        boundGoal ??= goal;
        // Goal changes must survive the 100-sample diagnostic cap.
        if (Case.contract?.requireOriginalGoal == true && observedGoal != goal)
        {
            Log("goal-change", new { previous = observedGoal, goal });
            observedGoal = goal;
        }
        bool controls = p.controlLeft || p.controlRight || p.controlJump || p.controlUseItem;
        string stage = $"{goal}/{Tasks.LiveIntent}/{controls}/{Tasks.Activity}";
        if (lastStage != stage && samples++ < 100)
        {
            lastStage = stage;
            Log("stage", new { goal, intent = Tasks.LiveIntent, activity = Tasks.Activity, controls, p.controlLeft, p.controlRight, p.controlJump, p.controlUseItem });
        }
    }

    private bool Receipt(string code, out JsonElement evidence)
    {
        evidence = default;
        if (Tasks.LiveReceipt is not { } receipt || ReferenceEquals(receipt, priorReceipt)) return false;
        var result = JsonSerializer.SerializeToElement(receipt);
        return result.GetProperty("acceptedTick").GetUInt64() >= inputTick &&
            result.GetProperty("id").GetString() == boundGoal && boundGoal != null &&
            result.GetProperty("reasonCode").GetString() == code &&
            result.GetProperty("status").GetString() == "succeeded" &&
            result.TryGetProperty("evidence", out evidence);
    }

    private bool ContainerSettled(Player p)
    {
        if (!Receipt("container_opened", out var e) || e.GetProperty("opened").GetInt32() != 3 ||
           e.GetProperty("consumed").GetInt32() != 3 || e.GetProperty("itemType").GetInt32() != ItemID.WoodenCrate ||
           e.GetProperty("overflow").GetArrayLength() != 0) return false;
        var gains = e.GetProperty("received").EnumerateArray().GroupBy(i => i.GetProperty("Type").GetInt32()).ToArray();
        return gains.Length > 0 && gains.All(g => Count(p, g.Key) == g.Sum(i => i.GetProperty("Stack").GetInt32()));
    }

    private bool PurchaseSettled(Player p) => Receipt("shop_buy_confirmed", out var e) && merchant != null &&
        e.GetProperty("npcSlot").GetInt32() == merchant.whoAmI && e.GetProperty("itemType").GetInt32() == ItemID.Torch &&
        e.GetProperty("completed").GetInt32() == 5 && Coins(p) - 10000 == e.GetProperty("coinsDeltaCopper").GetInt32();

    private bool diskSurveySent;
    private bool SurveyRestored()
    {
        var map = FacilityMemory.Current.Exploration;
        var origin = new Microsoft.Xna.Framework.Point(X, Y);
        var ore = new Microsoft.Xna.Framework.Point(X + 17, Y);
        return map.Hint(ore) is { Feature: ExplorationMemory.Kind.Ore, Type: TileID.Iron } &&
            map.StepsTo(ore, origin, 24).ContainsKey(origin);
    }

    private object ProfileState(Player p) => new
    {
        actor = ModContent.GetInstance<MultiplayerProfile>().ActorId,
        p.name,
        p.hair,
        hairColor = p.hairColor.PackedValue,
        role = Demo.Role.ModeKey,
        p.ConsumedLifeCrystals,
        p.ConsumedManaCrystals,
        wood = Count(p, ItemID.Wood),
        hook = p.miscEquips[4].type,
        armor = p.armor[0].type,
        station = Main.tile[X + 3, Y - 1].TileType,
        known = FacilityMemory.Current.Known.Any(e => e.Tile.X == X + 3)
    };

    private bool Restart(Player p)
    {
        if (Id != "disk-reload" || age < 60) return false;
        if (p.ConsumedLifeCrystals != 1 || Count(p, ItemID.LifeCrystal) != 0 ||
            p.ConsumedManaCrystals != 1 || !FacilityMemory.Current.Known.Any(e => e.Tile.X == X + 3)) return false;
        if (age >= Case.limit)
        {
            Finish("BLOCKED", "Did not establish pending proposal and grant before saving");
            return true;
        }
        if (!diskSurveySent)
        {
            diskSurveySent = true;
            Send("goal", "找铁矿，范围24格");
            return true;
        }
        if (conversationStep == 0)
        {
            if (Tasks.CurrentGoalId != null || !SurveyRestored()) return true;
            var survey = JsonSerializer.SerializeToElement(Tasks.LiveReceipt);
            if (Field(survey, "reasonCode") != "explored" || Math.Abs(p.Center.X - start) > GroundNavigation.Tolerance)
            { Finish("FAIL", "No verified survey return before checkpoint"); return true; }
            Log("survey", survey);
            Turn("授权从补给箱取最多十个木材", "goal");
        }
        else if (conversationStep == 1 && Tasks.LiveGrant(Main.chest[boxes[0]])) Turn("整理仓库");
        if (conversationStep != 2 || Tasks.LiveIntent != "confirmation" || !Tasks.LiveGrant(Main.chest[boxes[0]])) return true;
        Log("before-exit", new { Tasks.LiveGrantCount, Tasks.LiveIntent, box = Stock(0, ItemID.Wood) });
        Log("checkpoint", ProfileState(p));
        File.WriteAllText(PathOf("checkpoint.json"), JsonSerializer.Serialize(ProfileState(p)));
        phase = "shutdown";
        File.WriteAllText(PathOf("restart"), inputTick.ToString());
        // Same native save-on-exit branch as Main.ExecuteCommand (tML 2026.10.3.1).
        Netplay.SaveOnServerExit = true;
        Netplay.Disconnect = true;
        return true;
    }
}
