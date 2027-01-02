using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.DataStructures;

namespace TerrariaPlayerAgent.Common;

public sealed partial class LiveTest : ModSystem
{
    private record TestContract(bool requireOriginalGoal = false, double minPrimaryDamageRatio = 0,
        double maxEnvDamageRatio = 0, int envDamageFloor = 0, int observationTicks = 0,
        int minWave = 0, int minWavePoints = 0, int minFieldHits = 0, int minBossKills = 0);
    private record Test(string id, string suite, string command, string entry, string setup, int limit, string? requires = null, string? handler = null, string? baseId = null, int repeatIndex = 0, int repeatTotal = 0, TestContract? contract = null);
    private readonly System.Collections.Generic.HashSet<string> passed = [];
    private static LiveTest? current;
    private string root = "";
    private Test[] tests = [];
    private int serial, visitorSerial, index, ticks, age, stopped, moving, damage;
    private readonly System.Collections.Generic.HashSet<int> observedNpcs = [], observedProjs = [], observedBuffs = [];
    private long revision;
    private float start, stopX;
    private bool received, sentCreate;
    private int gameThread;
    private bool spawnFailed;
    private string replies = "", phase = "join", pending = "";
    private NPC? enemy;
    private int initialLife;
    private bool WaitFor(string note) { pending = note; return false; }
    private Test Case => tests[index];
    private string RunKey => suffix != "" && CheckpointEnabled ? "_checkpoint" : Case.id;
    private string Id => Case.baseId ?? Case.id;
    private string Handler => Case.handler ?? ResolveHandler(Case);
    private static string ResolveHandler(Test t)
    {
        string tid = t.baseId ?? t.id;
        return t.suite switch
        {
            "soak" => "soak",
            "sync" => "sync",
            "protocol" or "model" => "protocol",
            "mp2" => "mp2",
            "assistance" => "extended",
            "fishing" => "fishing",
            "special" when t.setup != "flat" => "special",
            "special" => "battle",
            "follow" => "motion",
            "mobility" when t.setup == "follow" => "motion",
            "mobility" when t.setup == "survey" => "world",
            "storage" or "crafting" or "construction" or "wiring" or "liquid" or "engineering" => "world",
            _ when t.setup == "boss" => "boss",
            _ when tid is "flat" or "walk-speed" or "mount-slime-movement" or "step" or "potion" => "physics",
            _ when tid is "guard-night" or "guard-pumpkin" or "auto-heal" or "heal-cooldown" or "no-potion"
                or "combat-heal-ctrl-dead" or "melee" or "ranged" or "throw-star" or "melee-step" or "ranged-retreat" or "ranged-chase"
                or "ranged-cover" or "single-hit" or "no-ammo" => "battle",
            _ when tid is "pick-combined" or "pick-revise" or "keep-moving" or "cancel-offer"
                or "query-offer" or "double-confirm" or "replace-offer" || tid.StartsWith("colloquial-") => "dialogue",
            _ when tid is "mention" or "private" or "bridge-cancel" or "replace" or "death" or "clarify"
                or "social" or "stale" or "box-change" or "mine" or "crate" or "favorite" or "shop"
                or "recall" or "day-eye" or "cancel-eye" or "night-eye" or "event-supply" or "goblins" => "recovery",
            _ when tid is "restore" or "life" or "life-id" or "life-msg" or "fruit" or "cancel" or "disk-reload" => "core",
            _ => "interaction"
        };
    }
    private int SampleInterval => Handler switch
    {
        "soak" => 300,
        "sync" or "mp2" => 12,
        _ when Id == "handoff-msg" => 12,
        "motion" or "battle" or "boss" or "fishing" or "physics" => 30,
        _ => 60
    };
    private int PositionInterval => Handler switch
    {
        "soak" => 0,
        "sync" or "mp2" => 6,
        _ when Id == "handoff-msg" => 6,
        "motion" or "battle" or "boss" or "fishing" or "physics" => 12,
        _ => 0
    };
    private static MultiplayerProbe Probe => ModContent.GetInstance<MultiplayerProbe>();
    private static DemoPlayerSystem Demo => ModContent.GetInstance<DemoPlayerSystem>();
    private static MultiplayerTasks Tasks => ModContent.GetInstance<MultiplayerTasks>();
    private string PathOf(string file) => Path.Combine(root, file);

    public override void OnWorldLoad()
    {
        string? dir = Environment.GetEnvironmentVariable("TPA_LIVE_DIR");
        if (dir == null || !Program.LaunchParameters.ContainsKey("-tpatest") ||
            !File.Exists(Path.Combine(dir, "cases.json"))) return;
        isVisitor = Environment.GetEnvironmentVariable("TPA_LIVE_CLIENT") == "visitor";
        string expected = Main.dedServ ? "TerrariaPlayerAgent/.local/tModLoader" : isVisitor ? "client2" : "client";
        if (!Path.GetFullPath(Path.Combine(dir, expected)).Equals(Path.GetFullPath(Main.SavePath), StringComparison.OrdinalIgnoreCase)) return;
        root = dir;
        tests = JsonSerializer.Deserialize<Test[]>(File.ReadAllText(PathOf("cases.json")))!;
        if (!Main.dedServ) client = this;
        if (suffix != "") index = CheckpointEnabled ? 0 : Array.FindIndex(tests, t => t.id == "disk-reload");
        if (Main.dedServ)
        {
            string diff = (Environment.GetEnvironmentVariable("TPA_LIVE_DIFFICULTY") ?? "master").Trim().ToLowerInvariant();
            int targetMode = diff switch
            {
                "classic" or "normal" => GameModeID.Normal,
                "expert" => GameModeID.Expert,
                _ => GameModeID.Master
            };
            if (suffix == "" && Main.GameMode != targetMode) Main.GameMode = targetMode;
            current = this;
            if (suffix == "" && TryPreflightBlockAll()) return;
            File.WriteAllText(PathOf("ready" + suffix), Main.versionNumber);
        }
    }

    private bool TryPreflightBlockAll()
    {
        if (tests.Length == 0) return false;
        var reasons = new string[tests.Length];
        for (int i = 0; i < tests.Length; i++)
        {
            string tid = tests[i].baseId ?? tests[i].id;
            if (WorldProgressCompatible(tid, out string? why)) return false;
            reasons[i] = why ?? "World progress incompatible with first challenge";
        }
        phase = "preflight";
        for (int i = 0; i < tests.Length; i++)
        {
            index = i;
            if (i == 0) Log("progress", ProgressSnapshot());
            Log("result", new { status = "BLOCKED", reason = reasons[i], pending = (string?)null, after = (object?)null });
            File.WriteAllText(PathOf(RunKey + ".pending"), JsonSerializer.Serialize(new
            {
                status = "BLOCKED",
                reason = reasons[i],
                pending = (string?)null,
                phase = "preflight",
                age = 0,
                replies = "",
                after = (object?)null,
                boundGoal = (string?)null,
                inputTick = 0UL,
                moving = 0,
                accepted = (bool?)null,
                confirmed = false,
                outcome = (string?)null,
                skill = (string?)null,
                receipt = (object?)null
            }));
            File.Move(PathOf(RunKey + ".pending"), PathOf(RunKey + ".json"));
        }
        Done();
        return true;
    }

    public override void Load()
    {
        if (!Main.dedServ && Environment.GetEnvironmentVariable("TPA_LIVE_CLIENT") == "visitor")
            On_Player.LoadPlayer += RenameVisitor;
    }

    public override void OnWorldUnload() { current = client = null; root = ""; }
    public override void Unload()
    {
        On_Player.LoadPlayer -= RenameVisitor;
        current = client = null;
    }

    private void Log(string kind, object data) =>
        AppendLineShared(PathOf("events.jsonl"), JsonSerializer.Serialize(new
        {
            tick = Main.GameUpdateCount,
            time = DateTime.UtcNow,
            id = RunKey,
            phase,
            kind,
            data
        }) + "\n");

    internal static void Reply(string text)
    {
        if (current is not { } run) return;
        run.NoteWorkGoal();
        run.boundGoal ??= Tasks.CurrentGoalId;
        if (text.Contains("提议：")) run.proposals++;
        run.replies += text + "\n";
        run.Log("reply", text);
    }

    internal static void Received(long sequence, string text, bool automatic, int sender, IntentSelection selection)
    {
        if (current is not { } run) return;
        if (!Probe.CanControl(sender)) return;
        run.Log("received", new
        {
            sequence,
            text,
            automatic,
            area = selection.Area is { } a ? new { a.X, a.Y, a.Width, a.Height } : null,
            mark = selection.Mark is { } m ? new { m.X, m.Y } : null
        });
        if (text == "确认") run.confirmations++;
        bool matches = text == run.Command;
        if (!automatic && run.Case.setup is "house" or "bridge" &&
            ConstructionArea.TryReadSelectionAction(run.Command, out var action))
        {
            Rectangle area = run.Case.setup == "house" ? new(run.TargetX, run.TargetY - 6, 12, 7) : new(run.TargetX, run.TargetY, 9, 1);
            matches = text == ConstructionArea.SelectionCommand(area, action);
        }
        if (matches && automatic == (run.Case.entry != "goal"))
        {
            // A summon can be cast by independent defense in the network transit window.
            // Seed this encounter at authenticated receipt, before production target selection.
            if (run.Id == "minion" && !run.received && Demo.Actor is { } actor)
                run.spawnFailed = Environment.CurrentManagedThreadId != run.gameThread || !run.SpawnTarget(actor, run.battleOffset);
            run.NoteWorkRequest();
            if (!run.received) run.inputTick = Main.GameUpdateCount;
            run.received = true;
        }
    }

    internal static void Combat(object entry)
    {
        if (current is not { } run) return;
        run.Log("combat", entry);
        var hit = JsonSerializer.SerializeToElement(entry);
        if (hit.TryGetProperty("npcType", out var nt) && nt.ValueKind == JsonValueKind.Number)
            run.NoteEntityIds(npcType: nt.GetInt32());
        if (hit.TryGetProperty("projectile", out var pt) && pt.ValueKind == JsonValueKind.Number)
            run.NoteEntityIds(projType: pt.GetInt32());
        run.BattleEvent(hit);
    }

    public override void PostUpdateEverything()
    {
        if (root == "" || phase == "done") return;
        try
        {
            if (Main.netMode == NetmodeID.MultiplayerClient) Client();
            else if (Main.netMode == NetmodeID.Server) Server();
        }
        catch (Exception ex)
        {
            File.WriteAllText(PathOf("error.txt"), ex.ToString());
            Done();
        }
    }

    private void Done()
    {
        current = null;
        phase = "done";
        File.WriteAllText(PathOf("done"), "");
    }

    private sealed class Caller : CommandCaller
    {
        public CommandType CommandType => CommandType.Chat;
        public Player Player => Main.LocalPlayer;
        public void Reply(string text, Color color) => Main.NewText(text, color);
    }

    private void Client()
    {
        if (!Main.LocalPlayer.active || Main.gameMenu) return;
        if (isVisitor) { VisitorClient(); return; }
        if (++ticks == 45) Probe.Request("spawn");
        Mirror();
        string request = PathOf($"request{suffix}-{serial + 1}");
        if (ticks % 2 != 0 || !File.Exists(request)) return;
        string[]? cmd = TryReadLinesShared(request);
        if (cmd == null) return; // transient sharing violation, retry on a later tick
        serial++;
        if (clientCase != cmd[5])
        {
            clientCase = cmd[5];
            PrepareEventObserver(Main.LocalPlayer);
        }
        if (ClientBaseCase == "handoff-msg" && cmd[0] == "message" && cmd[1] != "确认")
            ClientEvent("inventory-before", DeliveryInventory(Main.LocalPlayer));
        ClientEvent("dispatch", new { serial, entry = cmd[0], command = cmd[1] });
        dispatchSerial = serial;
        try { DispatchClientCommand(cmd); }
        finally { dispatchSerial = null; }
    }

    private int? dispatchSerial;
    private void DispatchClientCommand(string[] cmd)
    {
        if (cmd[0] == "action" && cmd[1] == "stop")
            Main.LocalPlayer.GetModPlayer<ConstructionWandSelection>().OnEnterWorld();
        if (cmd.Length > 2 && cmd[2] is "bridge" or "house" or "stale" or "changed") SelectArea(cmd[2], int.Parse(cmd[3]), int.Parse(cmd[4]));
        if (cmd[0] == "runner")
        {
            if (ClientBaseCase is "event-recovery" or "combat-heal-ctrl-dead" && cmd[1] == "knockout")
                Main.LocalPlayer.KillMe(PlayerDeathReason.ByCustomReason(Terraria.Localization.NetworkText.FromLiteral("LiveTest")), 9999, 0);
            else ControlRunner(cmd[1]);
            return;
        }
        if (cmd[0] == "edit")
        {
            if (cmd[1] == "begin")
            {
                savedLook = Probe.MirrorAppearance;
                savedRole = Probe.MirrorRole;
                Probe.RequestEditAppearance(savedLook with { Name = TestName, HairColor = new RgbColor(51, 102, 153) }, CompanionRoleConfig.Logistics);
            }
            else Probe.RequestEditAppearance(savedLook, savedRole);
        }
        else if (cmd[0] == "action") Probe.Request(cmd[1]);
        else if (cmd[0] == "panel") ModContent.GetInstance<MultiplayerControlPanel>().LiveDraft(cmd[1]);
        else if (cmd[0] is "mention" or "named" or "private")
        {
            bool whisper = cmd[0] == "private";
            if (Probe.CompanionChatMode != whisper) Probe.ToggleCompanionChat();
            string raw = (whisper ? "" : cmd[0] == "named" ? "@" + Probe.ActorName + "：" : "@队友 ") + cmd[1];
            ClientEvent("chat-input", new { raw, whisper, Probe.ActorName });
            Terraria.Chat.ChatHelper.SendChatMessageFromClient(new Terraria.Chat.ChatMessage(raw));
            if (whisper) Probe.ToggleCompanionChat();
        }
        else if (cmd[0] == "message") Probe.RequestCompanionMessage(cmd[1]);
        else
        {
            string input = "/tpamp goal " + cmd[1];
            ModContent.GetInstance<Commands.MultiplayerProbeCommand>().Action(new Caller(), input, input.Split(' ')[1..]);
        }
    }

    private void Send(string entry, string command, string? purpose = null)
    {
        Log("send", new { serial = serial + 1, entry, command, purpose });
        File.WriteAllLines(PathOf("next"), [entry, command, command == Command ? Case.setup : Id == "stale" && command == "确认" ? "changed" : "", TargetX.ToString(), TargetY.ToString(), RunKey]);
        File.Move(PathOf("next"), PathOf($"request{suffix}-{++serial}"));
    }

    private void SendVisitor(string entry, string command)
    {
        Log("send-visitor", new { serial = visitorSerial + 1, entry, command });
        File.WriteAllLines(PathOf("next-visitor"), [entry, command, RunKey]);
        File.Move(PathOf("next-visitor"), PathOf($"request-visitor-{++visitorSerial}"));
    }

    private int pillarX, pillarY;
    private bool TriggerCase => Case.suite == "special" && Case.setup != "flat";
    private int X => PillarBoss && pillarX > 0 ? pillarX :
        Id is "special-duke" or "boss-duke" or "boss-duke-long" ? 250 :
        Id == "event-recovery" ? Main.spawnTileX - 50 : Id == "boss-wof" ? 500 :
        FullArena ? Main.maxTilesX / 2 + 400 : Main.spawnTileX;
    // Native respawn returns to spawnTileY. Keep it on the fighting surface,
    // outside the solid foundation, without teleporting or healing after death.
    private int Y => PillarBoss && pillarY > 0 ? pillarY :
        Id == "boss-destroyer" ? Main.spawnTileY - 70 :
        FullNight || Id == "event-recovery" ? Main.spawnTileY : Id is "survey-mine" or "survey-long" or "survey-cave-branch" or "survey-broken-return" or "survey-recall-landing"
            or "boss-plantera" or "boss-golem" or "cave-water-fire" or "cave-water-volley" or "boss-eow" or "boss-boc" or "boss-bee" ? (int)Main.rockLayer + 40 :
        Id is "special-wall" or "boss-wof" ? Main.maxTilesY - 140 : Main.spawnTileY - 40;

    private void Prepare(Player p)
    {
        try
        {
            pillarX = pillarY = 0;
            if ((LateBoss || PillarBoss) && !LateBossReady())
            {
                Finish("BLOCKED", "World progress incompatible with first challenge, see progress");
                return;
            }
            if (PillarBoss && !ResolvePillarAnchor())
            {
                Finish("BLOCKED", $"Active native pillar not found for {Id}");
                return;
            }
            if (CheckpointEnabled) PreserveCheckpoint(p);
            else if (tests.Length > 1 && Id != "disk-reload" &&
                (Case.setup == "boss" || FullNight || Id is "survey-long" or "survey-cave-branch" or "survey-broken-return"))
                restoreSessionTerrain = CaptureCaseTerrain();
            ResetWorldAndActors(p);
            VerifyCleanFixture(p);
        }
        catch (InvalidOperationException ex)
        {
            Log("dirty-fixture", new { reason = ex.Message });
            Finish("BLOCKED", ex.Message);
            return;
        }
        foreach (int slot in boxes) Main.chest[slot] = null!;
        boxes.Clear();
        if (Id == "follow-cave")
        {
            if (!FindCaveFloor()) { Finish("BLOCKED", "No suitable existing cave floor in search area"); return; }
        }
        else for (int x = X - 25; x <= X + (Id == "survey-long" ? 136 : 110); x++)
            for (int y = Y - 30; y <= Y + 20; y++)
            {
                var t = Main.tile[x, y];
                t.ClearEverything();
                if (y >= Y) t.ResetToType(TileID.Stone);
            }
        p.Bottom = Id == "follow-cave" ? caveStart : new Vector2(X * 16 + 8, Y * 16);
        p.velocity = Vector2.Zero;
        p.fallStart = p.fallStart2 = (int)(p.Bottom.Y / 16);
        p.selectedItem = 0;
        if (Id is "life" or "life-id") p.inventory[0] = new Item(ItemID.LifeCrystal);
        if (Id == "fruit") p.inventory[0] = new Item(ItemID.LifeFruit);
        if (Id == "melee") p.inventory[0] = new Item(ItemID.IronBroadsword);
        if (Id == "disk-reload")
        {
            p.inventory[0] = new Item(ItemID.LifeCrystal);
            p.inventory[1] = new Item(ItemID.Wood, 17);
            p.armor[0] = new Item(ItemID.WoodHelmet);
            p.miscEquips[4] = new Item(ItemID.GrapplingHook);
            p.ConsumedManaCrystals = 1;
            if (!WorldGen.PlaceObject(X + 3, Y - 1, TileID.WorkBenches, mute: true))
            { Finish("BLOCKED", "Station unavailable"); return; }
            FacilityMemory.Current.Survey(p);
            FacilityMemory.Current.Exploration.Clear();
            for (int y = Y - 5; y < Y; y++) Main.tile[X - 7, y].ResetToType(TileID.Stone);
            Main.tile[X + 17, Y].ResetToType(TileID.Iron);
            p.inventory[2] = new Item(ItemID.CopperShortsword);
            p.inventory[3] = new Item(ItemID.CopperPickaxe);
            diskSurveySent = false;
        }
        Equipment(p);
        PreparePhysics(p);
        PrepareDialogue(p);
        try
        {
            PrepareWorld(p);
            PrepareRecovery(p);
            if (Handler == "special") PrepareSpecial(p);
            if (Handler == "extended") PrepareExtended(p);
            if (Handler == "mp2") PrepareMp2(p);
        }
        catch (InvalidOperationException ex) { Finish("BLOCKED", ex.Message); return; }
        received = false;
        pending = "";
        stopped = moving = damage = 0;
        stopX = 0;
        phase = "settle";
        age = 0;
    }

    private object Sample(Player p) => new
    {
        x = p.Center.X,
        y = p.Bottom.Y,
        tileX = p.Center.X / 16,
        tileY = p.Bottom.Y / 16,
        vx = p.velocity.X,
        vy = p.velocity.Y,
        p.direction,
        p.jump,
        grounded = LocalTerrain.Grounded(p),
        life = p.statLife,
        p.dead,
        max = p.statLifeMax,
        mana = p.statMana,
        p.ConsumedLifeCrystals,
        p.ConsumedLifeFruit,
        p.selectedItem,
        mount = p.mount.Type,
        mounted = p.mount.Active,
        bag = p.inventory.Select((i, s) => new { s, i.type, i.stack }).Where(i => i.stack > 0).ToArray(),
        hidden = (byte)p.hideMisc,
        intent = Tasks.LiveIntent,
        gear = p.miscEquips.Select(i => i.type).ToArray(),
        Tasks.CurrentGoalId,
        Tasks.Activity,
        Tasks.CompanionMovement,
        Demo.MovementBlockedReason,
        Demo.StopRevision,
        conditions = Conditions(p),
        name = p.name,
        p.hair,
        role = Demo.RoleMode.ToString(),
        held = p.HeldItem.type,
        stability = Case.suite == "soak" ? Stability : null,
        entities = Main.projectile.Where(q => q.active && q.owner == p.whoAmI).Take(20).Select(q => new { q.type, q.identity, q.bobber, q.minion, q.sentry }).ToArray(),
        world = WorldSample(),
        armor = p.armor.Take(3).Select(i => i.type).ToArray(),
        physics = Physics,
        p.potionDelay,
        ctrlDead = Controller.dead,
        debuffs = ActiveDebuffs(p),
        activityWithHistory = Tasks.DescribeActivity(),
        enemyLife = enemy?.life,
        enemyX = enemy?.Center.X,
        damage
    };

    private void Server()
    {
        gameThread = Environment.CurrentManagedThreadId;
        if (phase == "shutdown") return;
        if (spawnFailed) { spawnFailed = false; Finish("BLOCKED", "Spawn not available on game thread"); return; }
        if (phase == "join" && Case.requires is { } prerequisite && !passed.Contains(prerequisite))
        { Finish("SKIP", "Requires " + prerequisite); return; }
        if (++age > 1200 && phase == "join") { Finish("BLOCKED", "No authenticated controller"); return; }
        if (phase == "remove" || phase == "restore")
        {
            if (age > 300) { Finish("TIMEOUT", "Restore did not finish"); return; }
            if (phase == "remove" && Demo.Actor == null && !Probe.ControllerValid)
            {
                phase = "restore";
                Send("action", "spawn");
            }
            else if (phase == "restore" && Probe.ControllerValid && Demo.Actor is { } restored &&
                     Demo.ActorGeneration > generation && restored.ConsumedLifeCrystals == 1 && restored.statLifeMax == 120 &&
                     Count(restored, ItemID.LifeCrystal) == 0) Pass();
            return;
        }
        if (phase == "join" && Demo.Actor == null && replies.Contains("尚无队友档案") && !sentCreate)
        {
            sentCreate = true;
            Send("action", "spawn_new");
        }
        if (Demo.Actor is not { } p || !Probe.ControllerValid)
        {
            if (phase != "join") throw new InvalidOperationException("Lost actor or controller");
            return;
        }
        if (!MultiplayerProbe.IsLocalHostClient(Probe.ControllerSlot)) throw new InvalidOperationException("Local client required");
        if (HandleCheckpointReload(p)) return;
        if (suffix != "" && Id == "disk-reload")
        {
            if (age < 90) return;
            phase = "reload";
            inputTick = ulong.Parse(File.ReadAllText(PathOf("restart")));
            Log("reloaded", ProfileState(p));
            int restoredBox = Chest.FindChest(X - 5, Y - 2);
            Log("after-reconnect", new { Tasks.LiveGrantCount, Tasks.LiveIntent, restoredBox });
            if (File.ReadAllText(PathOf("checkpoint.json")) == JsonSerializer.Serialize(ProfileState(p)) &&
               p.statLifeMax == 120 && p.statManaMax == 40 && restoredBox >= 0 &&
               Main.tile[X + 17, Y].HasTile && Main.tile[X + 17, Y].TileType == TileID.Iron &&
               SurveyRestored() &&
               Main.chest[restoredBox].item[0].type == ItemID.Wood && Main.chest[restoredBox].item[0].stack == 20 &&
               Tasks.LiveGrantCount == 0 && Tasks.LatestGoalId == null && Tasks.LiveIntent == "none" &&
               Main.tile[X + 3, Y - 1].HasTile && Main.tile[X + 3, Y - 1].TileType == TileID.WorkBenches)
                Pass();
            else Finish("FAIL", "Profile or world changed after reboot");
            return;
        }
        if (phase == "revive")
        {
            if (age > 180) { Finish("BLOCKED", "Actor did not respawn before reset"); return; }
            if (!p.dead && p.statLife > 0 && age >= 10) { phase = "join"; age = 0; }
            return;
        }
        if (phase == "join")
        {
            if (Controller.dead)
            {
                if (age >= 1190) Finish("BLOCKED", "Controller still awaiting native respawn");
                return;
            }
            File.WriteAllText(PathOf("current-case"), RunKey);
            Log("controller", new { Probe.ControllerSlot, Demo.ActorGeneration, actor = p.whoAmI, Main.maxTilesX, Main.maxTilesY, Main.GameMode, Main.expertMode, Main.masterMode });
            if (enemy != null && ReferenceEquals(Main.npc[enemy.whoAmI], enemy)) enemy.active = false;
            enemy = null;
            if (p.dead)
            {
                Send("action", "test_respawn");
                phase = "revive";
                age = 0;
                return;
            }
            revision = Demo.StopRevision;
            Send("action", "stop");
            phase = "reset";
            age = 0;
            return;
        }
        if (phase == "reset")
        {
            if (p.dead)
            {
                Send("action", "test_respawn");
                phase = "revive";
                age = 0;
                return;
            }
            if (age > 180) { Finish("BLOCKED", $"Stop not acknowledged (rev={Demo.StopRevision}/{revision}, anim={p.itemAnimation}, time={p.itemTime})"); return; }
            if (Demo.StopRevision > revision && age >= 15 && p.itemAnimation == 0 && p.itemTime == 0) Prepare(p);
            return;
        }
        if (phase == "settle")
        {
            if (age < 10) return;
            if (!LocalTerrain.Grounded(p) || p.dead || Case.setup == "slime" && !p.mount.Active) { Finish("BLOCKED", "Invalid start"); return; }
            if (!PhysicsReady(p)) return;
            replies = "";
            start = p.Center.X;
            revision = Demo.StopRevision;
            inventoryBefore = Inventory(p);
            Log("before", Sample(p));
            Send(Case.entry, Command, "initial");
            phase = "delivery";
            age = 0;
            return;
        }
        if (!received)
        {
            if (age > 120) Finish("ERROR", "No matching packet");
            return;
        }
        phase = "execution";
        Stage(p);
        if (Restart(p)) return;
        int sampleEvery = SampleInterval;
        if (sampleEvery > 0 && (Handler == "soak" ? age % sampleEvery == 0 : Main.GameUpdateCount % (ulong)sampleEvery == 0))
            Log("sample", Sample(p));
        int posEvery = PositionInterval;
        if (posEvery > 0 && Main.GameUpdateCount % (ulong)posEvery == 0)
            Log("position", new { x = p.Center.X, y = p.Bottom.Y, p.statLife, p.statMana, p.dead, p.hair, role = Demo.RoleMode.ToString() });
        float dx = p.Center.X - start;
        if (p.velocity.X > .1f) moving++;
        TrackPhysics(p);
        if (DispatchVerdict(p, dx)) return;
        if (age >= 45 && replies.Contains("请指定普通背包里唯一")) { phase = "item-resolution"; Finish("FAIL", "Unique item rejected"); return; }
        if (Case.limit > 0 && age >= Case.limit) Finish("TIMEOUT", pending != "" ? "Pending: " + pending : "Expected change absent");
    }

    private bool DispatchVerdict(Player p, float dx) => Handler switch
    {
        "soak" => Soak(p),
        "sync" => Sync(p),
        "protocol" => ModelConversation(p, TrackProposal()),
        "dialogue" => ObserveDialogue(p),
        "motion" => ObserveMotion(p),
        "boss" => ObserveBoss(p),
        "battle" => ObserveBattle(p),
        "fishing" => ObserveFishing(p),
        "physics" => ObservePhysicsOnly(p),
        "recovery" => ObserveRecovery(p) || AutoConfirm(p),
        "special" => AutoConfirm(p) || ObserveSpecial(p),
        "world" => AutoConfirm(p) || ObserveWorld(p),
        "extended" => ObserveExtended(p),
        "mp2" => ObserveMp2(p),
        "core" => ObserveCore(p, dx),
        _ => ObserveInteraction(p)
    };

    private bool ObserveCore(Player p, float dx)
    {
        switch (Id)
        {
            case "restore" when age >= 45 && p.ConsumedLifeCrystals == 1 && p.statLifeMax == 120 && Count(p, ItemID.LifeCrystal) == 0:
                phase = "remove";
                Send("action", "remove");
                return true;
            case "life" or "life-id" or "life-msg" when p.ConsumedLifeCrystals == 1 && p.statLifeMax == 120 && p.inventory.All(i => i.type != ItemID.LifeCrystal):
                Pass();
                return true;
            case "fruit" when age >= 60:
                if (replies.Contains("生命果需要") && p.ConsumedLifeFruit == 0 && p.inventory[0].type == ItemID.LifeFruit && p.inventory[0].stack == 1) Pass();
                else Finish("FAIL", "Expected prerequisite rejection and unchanged fruit");
                return true;
            case "cancel":
                if (stopped == 0 && dx > 70 && moving > 15)
                {
                    revision = Demo.StopRevision;
                    Send("action", "stop");
                    stopped = age;
                }
                if (stopped > 0 && Demo.StopRevision > revision)
                {
                    if (age >= stopped + 30 && stopX == 0) stopX = p.Center.X;
                    if (age > stopped + 30 && (Math.Abs(p.Center.X - stopX) > 2 || Math.Abs(p.velocity.X) > .1f))
                    { Finish("FAIL", "Movement resumed"); return true; }
                    if (age >= stopped + 135 && dx < 240) { Pass(); return true; }
                }
                return WaitFor($"cancel: dx={dx:F1}, stopped={stopped}, rev={Demo.StopRevision}/{revision}, vx={p.velocity.X:F2}");
        }
        return false;
    }

    private void Pass() => Finish("PASS", "");
    private void Finish(string status, string reason)
    {
        object? after = Demo.Actor is { } p ? Sample(p) : null;
        if (status == "PASS") { passed.Add(RunKey); passed.Add(Id); }
        string? pendingNote = status == "PASS" || pending == "" ? null : pending;
        EmitEntityNames();
        Log("result", new { status, reason, pending = pendingNote, after });
        File.WriteAllText(PathOf(RunKey + ".pending"), JsonSerializer.Serialize(new { status, reason, pending = pendingNote, phase, age, replies, after, boundGoal, inputTick, moving, accepted, confirmed, outcome, skill, receipt = ReferenceEquals(priorReceipt, Tasks.LiveReceipt) ? null : Tasks.LiveReceipt }));

        File.Move(PathOf(RunKey + ".pending"), PathOf(RunKey + ".json"));
        if (CheckpointEnabled && status == "PASS" && Demo.Actor is { } actor && index == tests.Length - 1)
        {
            SaveCheckpointVictory(actor);
            return;
        }
        if (Id == "sync-role" && conversationStep is 1 or 2) Send("edit", "restore");
        if (Id == "night-eye" && received && accepted == true && Eye)
            foreach (var npc in Main.ActiveNPCs)
                if (npc.type == NPCID.EyeofCthulhu) npc.active = false;
        if (Handler == "boss") EndBoss();
        if (Handler == "special") EndSpecial();
        if (Handler == "extended") EndExtended();
        if (Handler == "mp2") EndMp2();
        EndPhysics();
        string? nextBaseId = index + 1 < tests.Length ? (tests[index + 1].baseId ?? tests[index + 1].id) : null;
        CleanupWorldAfterCase(nextBaseId == "event-supply");
        if (restoreSessionTerrain != null && nextBaseId != "event-supply")
        {
            restoreSessionTerrain.Invoke();
            restoreSessionTerrain = null;
        }
        if (Environment.GetEnvironmentVariable("TPA_LIVE_FAIL_FAST") == "1" && status != "PASS")
        {
            Done();
            return;
        }
        if (++index == tests.Length) { Done(); return; }
        replies = "";
        pending = "";
        phase = "join";
        age = 0;
    }
}
