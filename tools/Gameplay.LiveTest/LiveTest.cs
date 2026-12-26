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
    private record Test(string id, string suite, string command, string entry, string setup, int limit, string? requires = null);
    private readonly System.Collections.Generic.HashSet<string> passed = [];
    private static LiveTest? current;
    private string root = "";
    private Test[] tests = [];
    private int serial, index, ticks, age, stopped, moving, damage;
    private long revision;
    private float start, stopX;
    private bool received, sentCreate;
    private string replies = "", phase = "join";
    private NPC? enemy;
    private int initialLife;
    private Test Case => tests[index];
    private string Id => Case.id;
    private static MultiplayerProbe Probe => ModContent.GetInstance<MultiplayerProbe>();
    private static DemoPlayerSystem Demo => ModContent.GetInstance<DemoPlayerSystem>();
    private static MultiplayerTasks Tasks => ModContent.GetInstance<MultiplayerTasks>();
    private string PathOf(string file) => Path.Combine(root, file);

    public override void OnWorldLoad()
    {
        string? dir = Environment.GetEnvironmentVariable("TPA_LIVE_DIR");
        if (dir == null || !Program.LaunchParameters.ContainsKey("-tpatest") ||
            !File.Exists(Path.Combine(dir, "cases.json"))) return;
        string expected = Main.dedServ ? "TerrariaPlayerAgent/.local/tModLoader" : "client";
        if (!Path.GetFullPath(Path.Combine(dir, expected)).Equals(Path.GetFullPath(Main.SavePath), StringComparison.OrdinalIgnoreCase)) return;
        root = dir;
        tests = JsonSerializer.Deserialize<Test[]>(File.ReadAllText(PathOf("cases.json")))!;
        if (Main.dedServ)
        {
            current = this;
            File.WriteAllText(PathOf("ready"), Main.versionNumber);
        }
    }

    public override void OnWorldUnload() { current = null; root = ""; }
    public override void Unload() => current = null;

    private void Log(string kind, object data) =>
        File.AppendAllText(PathOf("events.jsonl"), JsonSerializer.Serialize(new
        {
            tick = Main.GameUpdateCount,
            time = DateTime.UtcNow,
            id = Id,
            phase,
            kind,
            data
        }) + "\n");

    internal static void Reply(string text)
    {
        if (current is not { } run) return;
        run.replies += text + "\n";
        run.Log("reply", text);
    }

    internal static void Received(string text, bool automatic)
    {
        if (current is not { } run) return;
        run.Log("received", new { text, automatic });
        bool matches = text == run.Command;
        if (!automatic && run.Case.setup is "house" or "bridge" &&
            ConstructionArea.TryReadSelectionAction(run.Command, out var action))
        {
            Rectangle area = run.Case.setup == "house" ? new(run.TargetX, run.TargetY - 6, 12, 7) : new(run.TargetX, run.TargetY, 9, 1);
            matches = text == ConstructionArea.SelectionCommand(area, action);
        }
        if (matches && automatic == (run.Case.entry != "goal")) run.received = true;
    }

    internal static void Combat(object entry)
    {
        if (current is not { } run) return;
        run.Log("combat", entry);
        var hit = JsonSerializer.SerializeToElement(entry);
        if (run.received && run.enemy is { } target && hit.TryGetProperty("npc", out var n) && n.GetInt32() == target.whoAmI &&
            hit.GetProperty("kind").GetString() is "item-hit" or "projectile-hit")
        {
            run.damage += hit.GetProperty("damage").GetInt32();
            run.projectileHit |= hit.GetProperty("kind").GetString() == "projectile-hit";
        }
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
        if (++ticks == 45) Probe.Request("spawn");
        string request = PathOf($"request-{serial + 1}");
        if (ticks % 2 != 0 || !File.Exists(request)) return;
        string[] cmd;
        try { cmd = File.ReadAllLines(request); }
        catch (IOException) { return; } // transient sharing violation, retry on a later tick
        serial++;
        if (cmd.Length > 2 && cmd[2] is "bridge" or "house" or "stale" or "changed") SelectArea(cmd[2], int.Parse(cmd[3]), int.Parse(cmd[4]));
        if (cmd[0] == "action") Probe.Request(cmd[1]);
        else if (cmd[0] is "mention" or "private")
        {
            bool whisper = cmd[0] == "private";
            if (Probe.CompanionChatMode != whisper) Probe.ToggleCompanionChat();
            Terraria.Chat.ChatHelper.SendChatMessageFromClient(new Terraria.Chat.ChatMessage((whisper ? "" : "@队友 ") + cmd[1]));
            if (whisper) Probe.ToggleCompanionChat();
        }
        else if (cmd[0] == "message") Probe.RequestCompanionMessage(cmd[1]);
        else
        {
            string input = "/tpamp goal " + cmd[1];
            ModContent.GetInstance<Commands.MultiplayerProbeCommand>().Action(new Caller(), input, input.Split(' ')[1..]);
        }
    }

    private void Send(string entry, string command)
    {
        Log("send", new { entry, command });
        File.WriteAllLines(PathOf("next"), [entry, command, command == Command ? Case.setup : Id == "stale" && command == "确认" ? "changed" : "", TargetX.ToString(), TargetY.ToString()]);
        File.Move(PathOf("next"), PathOf($"request-{++serial}"));
    }

    private int X => Main.spawnTileX;
    private int Y => Main.spawnTileY - 40;

    private void Prepare(Player p)
    {
        foreach (int slot in boxes) Main.chest[slot] = null!;
        boxes.Clear();
        for (int x = X - 16; x <= X + 90; x++)
            for (int y = Y - 12; y <= Y + 11; y++)
            {
                var t = Main.tile[x, y];
                t.ClearEverything();
                if (y >= Y) t.ResetToType(TileID.Stone);
            }
        p.Bottom = new Vector2(X * 16 + 8, Y * 16);
        p.velocity = Vector2.Zero;
        p.fallStart = p.fallStart2 = Y;
        foreach (var item in p.inventory.Concat(p.armor).Concat(p.miscEquips)) item.TurnToAir();
        p.mount.Dismount(p);
        p.ConsumedLifeCrystals = p.ConsumedLifeFruit = p.ConsumedManaCrystals = 0;
        p.statLife = p.statLifeMax = 100;
        p.selectedItem = 0;
        if (Id is "life" or "life-id") p.inventory[0] = new Item(ItemID.LifeCrystal);
        if (Id == "fruit") p.inventory[0] = new Item(ItemID.LifeFruit);
        if (Id == "melee") p.inventory[0] = new Item(ItemID.IronBroadsword);
        Equipment(p);
        PreparePhysics(p);
        try { PrepareWorld(p); PrepareRecovery(p); }
        catch (InvalidOperationException ex) { Finish("BLOCKED", ex.Message); return; }
        received = false;
        stopped = moving = damage = 0;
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
        world = WorldSample(),
        armor = p.armor.Take(3).Select(i => i.type).ToArray(),
        physics = Physics,
        p.potionDelay,
        activityWithHistory = Tasks.DescribeActivity(),
        enemyLife = enemy?.life,
        enemyX = enemy?.Center.X,
        damage
    };

    private void Server()
    {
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
        if (phase == "join")
        {
            Log("controller", new { Probe.ControllerSlot, Demo.ActorGeneration, actor = p.whoAmI, Main.maxTilesX, Main.maxTilesY });
            if (enemy != null && ReferenceEquals(Main.npc[enemy.whoAmI], enemy)) enemy.active = false;
            enemy = null;
            revision = Demo.StopRevision;
            Send("action", "stop");
            phase = "reset";
            age = 0;
            return;
        }
        if (phase == "reset")
        {
            if (age > 180) { Finish("BLOCKED", "Stop not acknowledged"); return; }
            if (Demo.StopRevision > revision && age >= 45 && p.itemAnimation == 0) Prepare(p);
            return;
        }
        if (phase == "settle")
        {
            if (age < 15) return;
            if (!LocalTerrain.Grounded(p) || p.dead || Case.setup == "slime" && !p.mount.Active) { Finish("BLOCKED", "Invalid start"); return; }
            if (Id is "melee" or "ranged")
            {
                int slot = NPC.NewNPC(new EntitySource_Misc("LiveTest"), (X + (Id == "ranged" ? 14 : 6)) * 16, Y * 16, NPCID.BlueSlime);
                if (slot >= Main.maxNPCs) { Finish("BLOCKED", "No NPC slot"); return; }
                enemy = Main.npc[slot];
                initialLife = enemy.life;
            }
            replies = "";
            start = p.Center.X;
            revision = Demo.StopRevision;
            Log("before", Sample(p));
            Send(Case.entry, Command);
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
        if (age % 15 == 0) Log("sample", Sample(p));
        float dx = p.Center.X - start;
        if (p.velocity.X > .1f) moving++;
        if (ObservePhysics(p) || ObserveRecovery(p) || Interaction(p) || ObserveWorld(p)) return;
        switch (Id)
        {
            case "restore" when age >= 45 && p.ConsumedLifeCrystals == 1 && p.statLifeMax == 120 && Count(p, ItemID.LifeCrystal) == 0:
                phase = "remove";
                Send("action", "remove");
                return;
            case "flat" when dx >= 320 && moving >= 60: Pass(); return;
            case "life" or "life-id" or "life-msg" when p.ConsumedLifeCrystals == 1 && p.statLifeMax == 120 && p.inventory.All(i => i.type != ItemID.LifeCrystal): Pass(); return;
            case "fruit" when age >= 60:
                if (replies.Contains("生命果需要") && p.ConsumedLifeFruit == 0 && p.inventory[0].type == ItemID.LifeFruit && p.inventory[0].stack == 1) Pass();
                else Finish("FAIL", "Expected prerequisite rejection and unchanged fruit");
                return;
            case "melee" when accepted == true && !projectileHit && damage > 0 && enemy!.life < initialLife: Pass(); return;
            case "cancel":
                if (stopped == 0 && dx > 70 && moving > 15)
                {
                    revision = Demo.StopRevision;
                    Send("action", "stop");
                    stopped = age;
                }
                if (stopped > 0 && Demo.StopRevision > revision)
                {
                    if (age == stopped + 30) stopX = p.Center.X;
                    if (age > stopped + 30 && (Math.Abs(p.Center.X - stopX) > 2 || Math.Abs(p.velocity.X) > .1f))
                    { Finish("FAIL", "Movement resumed"); return; }
                    if (age >= stopped + 135 && dx < 240) { Pass(); return; }
                }
                break;
        }
        if (age >= 45 && replies.Contains("请指定普通背包里唯一")) { phase = "item-resolution"; Finish("FAIL", "Unique item rejected"); return; }
        if (age >= Case.limit) Finish("TIMEOUT", "Expected change absent");
    }

    private void Pass() => Finish("PASS", "");
    private void Finish(string status, string reason)
    {
        object? after = Demo.Actor is { } p ? Sample(p) : null;
        if (status == "PASS") passed.Add(Id);
        Log("result", new { status, reason, after });
        File.WriteAllText(PathOf(Id + ".json"), JsonSerializer.Serialize(new { status, reason, phase, age, replies, after, moving, accepted, confirmed, outcome, skill, receipt = ReferenceEquals(priorReceipt, Tasks.LiveReceipt) ? null : Tasks.LiveReceipt }));

        if (Id == "night-eye" && received && accepted == true && Eye)
            foreach (var npc in Main.ActiveNPCs)
                if (npc.type == NPCID.EyeofCthulhu) npc.active = false;
        if (++index == tests.Length) { Done(); return; }
        phase = "join";
        age = 0;
    }
}
