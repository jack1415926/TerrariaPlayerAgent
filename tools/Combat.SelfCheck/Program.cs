using System;
using System.IO;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using TerrariaPlayerAgent.Common;

namespace TerrariaPlayerAgent.SelfCheck;

// Offline checks for the manual multiplayer attack policy and its lifecycle contracts.
// The source checks prove call order; they do not execute Terraria or simulate a hit.
internal static class Program
{
    private static int failures, checks;

    private static int Main(string[] args)
    {
        if (args is ["--pipe-smoke", var directory] && OperatingSystem.IsWindows()) return RunPipeSmoke(directory);
        CheckCommandParsing();
        CheckDirectionsAndValidation();
        CheckTestEquipGate();
        CheckDemoLifecycleContracts();
        CheckProbeAndNativeContracts();
        CheckCollectionPolicy();
        CheckHostLease();
        CheckFollowMovement();
        Check("a question, quote or condition does not authorize an attack",
            MultiplayerLocalGoals.IsCombatDiscussion("你能攻击蓝史莱姆吗？") &&
            MultiplayerLocalGoals.IsCombatDiscussion("他说“攻击蓝史莱姆”") &&
            MultiplayerLocalGoals.IsCombatDiscussion("如果蓝史莱姆来了就攻击") &&
            !MultiplayerLocalGoals.IsCombatDiscussion("用木剑攻击蓝史莱姆一次"));
        Check("stop, stay, cease fire and permission are separate intents",
            MultiplayerLocalGoals.Parse("停止") == MultiplayerLocalGoal.Stop &&
            MultiplayerLocalGoals.Parse("别动") == MultiplayerLocalGoal.Stay &&
            MultiplayerLocalGoals.Parse("停手") == MultiplayerLocalGoal.HoldFire &&
            MultiplayerLocalGoals.IsCeaseFire("不要攻击蓝史莱姆") &&
            MultiplayerLocalGoals.Parse("允许攻击") == MultiplayerLocalGoal.AllowFire);
        Check("a negated weapon constraint is not positive authorization",
            MultiplayerLocalGoals.AmbiguousCombat("不要用弓，攻击傀儡") &&
            !MultiplayerLocalGoals.AmbiguousCombat("用铜短剑攻击傀儡"));
        CheckDeferredModelTakeover();
        Check("common local phrases stay local despite trailing punctuation",
            MultiplayerLocalGoals.Parse("跟随我，") == MultiplayerLocalGoal.Follow &&
            MultiplayerLocalGoals.Parse("停下！") == MultiplayerLocalGoal.Stop &&
            MultiplayerLocalGoals.Parse("STOP.") == MultiplayerLocalGoal.Stop);
        Check("composite local commands and unimplemented actions have explicit feedback",
            MultiplayerLocalGoals.Unsupported("回来，跟随我") != null &&
            MultiplayerLocalGoals.Unsupported("砍这颗树") != null &&
            MultiplayerLocalGoals.Unsupported("向挖掘10个土块") != null &&
            MultiplayerLocalGoals.Unsupported("靠近傀儡，用铜短剑打中一次，然后停下告诉我结果") == null);

        Console.WriteLine(failures == 0
            ? $"SELF-CHECK OK ({checks} checks)"
            : $"SELF-CHECK FAILED ({failures}/{checks})");
        return failures == 0 ? 0 : 1;
    }

    private static void CheckHostLease()
    {
        var lease = new AgentHostLease();
        string first = Guid.NewGuid().ToString("N"), second = Guid.NewGuid().ToString("N");
        Check("host lease rejects other sessions and ignores their disconnects",
            lease.Renew(first, 100) && !lease.Renew(second, 101));
        lease.Disconnect(second);
        Check("heartbeat extends only the active host lease",
            lease.Current(5000) == first && lease.Renew(first, 6000) && lease.Current(20999) == first);
        long generation = lease.Generation;
        Check("same session renewal preserves a live generation",
            lease.Renew(first, 20999) && lease.Generation == generation);
        Check("a heartbeat on the expiry boundary cannot revive a prior generation",
            lease.Renew(first, 35999) && lease.Generation != generation);
        generation = lease.Generation;
        lease.Disconnect(first);
        Check("reconnect invalidates ownership even with identical session text",
            lease.Renew(first, 36000) && lease.Generation != generation);
        Check("expired host can be replaced without replaying its ownership",
            lease.Current(51000) == null && lease.Renew(second, 51001) && !lease.Renew(first, 51002));
    }

    private static void CheckFollowMovement()
    {
        var follow = new FollowMovement();
        Check("follow enters and exits pursuit at different distances",
            !follow.ShouldChase(56, true, false) &&
            follow.ShouldChase(65, true, false) &&
            follow.ShouldChase(56, true, false) &&
            !follow.ShouldChase(40, true, false) &&
            !follow.ShouldChase(50, true, false));
        Check("an obstruction cannot count as arrival",
            follow.ShouldChase(36, false, false) && follow.ShouldChase(20, false, true));
        Check("short reversal releases the old input without immediately starting the reverse leg",
            follow.AllowDirection(1, 20, false) &&
            !follow.AllowDirection(-1, 30, false) &&
            follow.AllowDirection(1, 39, false) &&
            !follow.AllowDirection(-1, 40, false) &&
            !follow.AllowDirection(-1, 51, false) &&
            follow.AllowDirection(-1, 52, false));
        Check("return can turn immediately and clearing erases previous turn state",
            follow.AllowDirection(1, 53, true));
        follow.Clear();
        Check("a new follow accepts its first heading immediately",
            follow.AllowDirection(-1, 54, false));
    }

    private static void CheckDeferredModelTakeover()
    {
        string? root = FindRepoRoot();
        if (root == null) return;
        string tasks = File.ReadAllText(Path.Combine(root, "Common", "Multiplayer", "MultiplayerTasks.cs"));
        int queue = tasks.IndexOf("private bool SubmitModelGoal(", StringComparison.Ordinal);
        int queueAssignment = queue < 0 ? -1 : tasks.IndexOf("pendingModel = new PendingModel(goal", queue, StringComparison.Ordinal);
        string queueCondition = queueAssignment < 0 ? "" : tasks[queue..queueAssignment];
        int pending = tasks.IndexOf("if (pending is { } next)", StringComparison.Ordinal);
        int cleanup = pending < 0 ? -1 :
            tasks.IndexOf("if (command == \"/tpa stop\")", pending, StringComparison.Ordinal);
        int activate = tasks.IndexOf("ActivateModelGoal(next.goal", StringComparison.Ordinal);
        Check("model submission preserves active local behavior until the model issues an action",
            queueCondition.Contains("companion.HasOrder", StringComparison.Ordinal) &&
            queueCondition.Contains("craftAndEquip != null", StringComparison.Ordinal) &&
            queueCondition.Contains("woodCollection != null", StringComparison.Ordinal) &&
            queueCondition.Contains("pickup != null", StringComparison.Ordinal) &&
            queueCondition.Contains("localCombat != null", StringComparison.Ordinal));
        Check("pre-takeover model cleanup cannot stop local input",
            cleanup >= 0 && activate > cleanup && tasks[cleanup..activate].Contains("return new", StringComparison.Ordinal) &&
            !tasks[cleanup..activate].Contains("Demo.Stop", StringComparison.Ordinal));
    }

    [SupportedOSPlatform("windows")]
    private static int RunPipeSmoke(string directory)
    {
        using var pipe = new WindowsAgentPipe(WindowsAgentPipe.NameFor(directory));
        var lease = new AgentHostLease();
        long until = Environment.TickCount64 + 15000, pauseUntil = 0;
        int actions = 0;
        while (Environment.TickCount64 < until)
        {
            if (Environment.TickCount64 >= pauseUntil)
                pipe.Dispatch(order =>
                {
                    var now = Environment.TickCount64;
                    string id = order.GetProperty("id").GetString()!;
                    string command = order.GetProperty("command").GetString()!;
                    string? session = order.TryGetProperty("hostSession", out var value) ? value.GetString() : null;
                    bool accepted = true;
                    switch (command)
                    {
                        case "host-heartbeat": accepted = lease.Renew(session, now); break;
                        case "host-disconnect": lease.Disconnect(session); break;
                        case "test-action":
                            accepted = session != null && lease.Current(now) == session;
                            if (accepted) actions++;
                            break;
                        case "pause-dispatch": pauseUntil = now + 450; break;
                    }
                    return new { id, ok = true, accepted, actions, statusText = "联机快照" };
                });
            Thread.Sleep(4);
        }
        return 0;
    }

    private static void CheckCollectionPolicy()
    {
        Check("resource goal recognizes a requested wood quantity",
            WoodCollectionPolicy.Parse("请帮我收集 10 个木材。") == 10);
        Check("resource goal supports common Chinese number forms",
            WoodCollectionPolicy.Parse("采集二十三个木材") == 23 &&
            WoodCollectionPolicy.Parse("帮我收集十个木材") == 10);
        Check("explicit delivery quantities parse Arabic and Chinese counts consistently",
            WoodCollectionPolicy.ParseQuantity("2") == 2 && WoodCollectionPolicy.ParseQuantity("二") == 2 &&
            WoodCollectionPolicy.ParseQuantity("两") == 2 && WoodCollectionPolicy.ParseQuantity("二十三") == 23 &&
            WoodCollectionPolicy.ParseQuantity("零十") == 0 && WoodCollectionPolicy.ParseQuantity("十零") == 0 &&
            WoodCollectionPolicy.ParseQuantity("999999999999") == 0);
        Check("ordinary short goals are unaffected",
            WoodCollectionPolicy.Parse("跟随我") == null && WoodCollectionPolicy.Parse("攻击蓝史莱姆") == null);
        Check("ambiguous or out-of-budget collection cannot fall through to a model goal",
            WoodCollectionPolicy.Parse("收集 10 个木材然后返回") == 0 &&
            WoodCollectionPolicy.Parse("采集 0 个木材") == 0 &&
            WoodCollectionPolicy.Parse("采集 201 个木材") == 0 &&
            WoodCollectionPolicy.Parse("收集十十个木材") == 0);
        Check("a pickup is bounded by both actual ground removal and inventory gain",
            WoodCollectionPolicy.Credit(8, 5, 7, 14) == 3 &&
            WoodCollectionPolicy.Credit(8, 0, 7, 9) == 2);
        Check("pre-existing inventory or a consumed world item gives no progress",
            WoodCollectionPolicy.Credit(8, 0, 20, 20) == 0 &&
            WoodCollectionPolicy.Credit(8, 8, 20, 30) == 0);
        Check("stacked drops only credit definitely originating in this task",
            WoodCollectionPolicy.OwnInTransfer(10, 6, 10) == 6 &&
            WoodCollectionPolicy.OwnInTransfer(10, 6, 5) == 1 &&
            WoodCollectionPolicy.OwnInTransfer(10, 6, 4) == 0 &&
            WoodCollectionPolicy.OwnInTransfer(6, 6, 3) == 3);
        var first = WoodCollectionPolicy.AssessPickup(10, 6, 5, 17, 22);
        var second = WoodCollectionPolicy.AssessPickup(5, first.ownLeft, 0, 22, 27);
        Check("taking an entire mixed stack in two native pickups credits all task wood exactly once",
            first == (1, 5) && second == (5, 0));
        Check("wood removed without entering the inventory cannot be credited later",
            WoodCollectionPolicy.AssessPickup(10, 6, 5, 17, 17) == (0, 1));
        Check("partial inventory gain and unverified removal keep at most the remaining wood",
            WoodCollectionPolicy.AssessPickup(10, 6, 4, 17, 22) == (1, 4));
    }

    private static void CheckCommandParsing()
    {
        Check("attack left defaults to one second",
            MultiplayerAttackPolicy.TryParseCommand(new[] { "attack", "left" }, out string left, out int leftSeconds) &&
            left == "attack_left" && leftSeconds == 1);
        Check("attack right 1 is accepted",
            MultiplayerAttackPolicy.TryParseCommand(new[] { "attack", "right", "1" }, out string right, out int rightSeconds) &&
            right == "attack_right" && rightSeconds == 1);
        Check("attack duration 2 is rejected",
            !MultiplayerAttackPolicy.TryParseCommand(new[] { "attack", "left", "2" }, out _, out _));
        Check("attack duration 0 is rejected",
            !MultiplayerAttackPolicy.TryParseCommand(new[] { "attack", "left", "0" }, out _, out _));
        Check("attack direction is required",
            !MultiplayerAttackPolicy.TryParseCommand(new[] { "attack" }, out _, out _));
        Check("attack direction must be left or right",
            !MultiplayerAttackPolicy.TryParseCommand(new[] { "attack", "up", "1" }, out _, out _));
        Check("attack rejects extra arguments",
            !MultiplayerAttackPolicy.TryParseCommand(new[] { "attack", "left", "1", "x" }, out _, out _));
        Check("non-attack action is rejected",
            !MultiplayerAttackPolicy.TryParseCommand(new[] { "left", "1" }, out _, out _));
    }

    private static void CheckDirectionsAndValidation()
    {
        Check("attack_left maps to -1",
            MultiplayerAttackPolicy.TryDirection("attack_left", out int left) && left == -1);
        Check("attack_right maps to 1",
            MultiplayerAttackPolicy.TryDirection("attack_right", out int right) && right == 1);
        Check("unknown action has no direction",
            !MultiplayerAttackPolicy.TryDirection("left", out _));

        Check("valid controller, AI, item and range are accepted",
            MultiplayerAttackPolicy.Validate(true, true, true, true, StartingKit.CopperShortsword, -1, 1) == null);
        Check("iron broadsword swing is accepted",
            MultiplayerAttackPolicy.Validate(true, true, true, true, MultiplayerAttackPolicy.IronBroadsword, 1, 1) == null);
        Check("named iron broadsword requirement overrides the selected copper shortsword",
            MultiplayerAttackPolicy.ResolveGoalWeapon("切换铁阔剑，然后攻击傀儡", StartingKit.CopperShortsword) ==
            MultiplayerAttackPolicy.IronBroadsword);
        Check("unqualified goal uses the selected supported weapon",
            MultiplayerAttackPolicy.ResolveGoalWeapon("攻击最近的傀儡", MultiplayerAttackPolicy.IronBroadsword) ==
            MultiplayerAttackPolicy.IronBroadsword);
        Check("named copper shortsword requirement is recognized",
            MultiplayerAttackPolicy.ResolveGoalWeapon("用手上的铜短剑打中傀儡一次", StartingKit.CopperShortsword) ==
            StartingKit.CopperShortsword);
        Check("wooden sword overrides the selected copper shortsword",
            MultiplayerAttackPolicy.ResolveGoalWeapon("换成木剑，然后攻击傀儡", StartingKit.CopperShortsword) ==
            MultiplayerAttackPolicy.WoodenSword);
        Check("wooden bow binds a distinct weapon, while a mixed request is refused",
            MultiplayerAttackPolicy.ResolveGoalWeapon("用木弓射中傀儡", StartingKit.CopperShortsword) ==
                MultiplayerAttackPolicy.WoodenBow &&
            MultiplayerAttackPolicy.ResolveGoalWeapon("先用木剑再用木弓攻击傀儡", StartingKit.CopperShortsword) == 0);
        Check("unsupported and ambiguous weapon requests are rejected",
            MultiplayerAttackPolicy.ResolveGoalWeapon("换成银短剑，然后攻击傀儡", StartingKit.CopperShortsword) == 0 &&
            MultiplayerAttackPolicy.ResolveGoalWeapon("用乌木剑攻击傀儡", StartingKit.CopperShortsword) == 0 &&
            MultiplayerAttackPolicy.ResolveGoalWeapon("换武器后攻击傀儡", StartingKit.CopperShortsword) == 0 &&
            MultiplayerAttackPolicy.ResolveGoalWeapon("先用铜短剑，再换铁阔剑打傀儡", StartingKit.CopperShortsword) == 0);
        Check("unsupported attack item is rejected",
            MultiplayerAttackPolicy.Validate(true, true, true, true, 1, 1, 1) != null);
        Check("non-controller is rejected",
            MultiplayerAttackPolicy.Validate(false, true, true, true, StartingKit.CopperShortsword, 1, 1) != null);
        Check("controller mismatch is rejected",
            MultiplayerAttackPolicy.Validate(true, false, true, true, StartingKit.CopperShortsword, 1, 1) != null);
        Check("dead or missing AI is rejected",
            MultiplayerAttackPolicy.Validate(true, true, false, true, StartingKit.CopperShortsword, 1, 1) != null);
        Check("non-authoritative actor is rejected",
            MultiplayerAttackPolicy.Validate(true, true, true, false, StartingKit.CopperShortsword, 1, 1) != null);
        Check("non-copper item is rejected",
            MultiplayerAttackPolicy.Validate(true, true, true, true, 0, 1, 1) != null);
        Check("invalid direction is rejected",
            MultiplayerAttackPolicy.Validate(true, true, true, true, StartingKit.CopperShortsword, 0, 1) != null);
        Check("invalid duration is rejected",
            MultiplayerAttackPolicy.Validate(true, true, true, true, StartingKit.CopperShortsword, 1, 2) != null);
    }

    private static void CheckTestEquipGate()
    {
        string name = MultiplayerTestEquipPolicy.EnvironmentVariable;
        string? previous = Environment.GetEnvironmentVariable(name);
        try
        {
            Environment.SetEnvironmentVariable(name, null);
            Check("test equipment defaults off", !MultiplayerTestEquipPolicy.Enabled);
            Environment.SetEnvironmentVariable(name, "0");
            Check("test equipment is off for value 0", !MultiplayerTestEquipPolicy.Enabled);
            Environment.SetEnvironmentVariable(name, "1");
            Check("test equipment is on only for value 1", MultiplayerTestEquipPolicy.Enabled);
        }
        finally
        {
            Environment.SetEnvironmentVariable(name, previous);
        }

        string? root = FindRepoRoot();
        Check("repository root is reachable for the test gate", root != null);
        if (root == null) return;

        string probe = File.ReadAllText(Path.Combine(root, "Common", "MultiplayerProbe.cs"));
        int start = probe.IndexOf("action is \"equip_iron\" or \"equip_wood\"", StringComparison.Ordinal);
        int end = start < 0 ? -1 : probe.IndexOf("else if (action is \"attack_left\"", start, StringComparison.Ordinal);
        string section = start >= 0 && end > start ? probe[start..end] : "";
        int gate = section.IndexOf("MultiplayerTestEquipPolicy.Enabled", StringComparison.Ordinal);
        int cancel = section.IndexOf("CancelGoal();", StringComparison.Ordinal);
        int equip = section.IndexOf("Demo.Equip(", StringComparison.Ordinal);
        Check("server rejects equip before controller or inventory work", gate >= 0 && gate < cancel && gate < equip);
        Check("disabled equip uses the explicit server message",
            section.Contains("MultiplayerTestEquipPolicy.DisabledMessage", StringComparison.Ordinal));

        string command = File.ReadAllText(Path.Combine(root, "Commands", "MultiplayerProbeCommand.cs"));
        Check("client command does not read the server test flag",
            !command.Contains("TPA_MP_TEST_EQUIP", StringComparison.Ordinal));
        string play = File.ReadAllText(Path.Combine(root, "scripts", "play.ps1"));
        Check("play.ps1 exposes an explicit test-equip switch",
            play.Contains("[switch]$MultiplayerTestEquip", StringComparison.Ordinal));
        int condition = play.IndexOf("if ($MultiplayerTestEquip)", StringComparison.Ordinal);
        int environment = play.IndexOf("TPA_MP_TEST_EQUIP", StringComparison.Ordinal);
        Check("play.ps1 enables test equip only under its switch", condition >= 0 && environment > condition);
        Check("normal MultiplayerAgent alone does not enable test equip",
            !play.Contains("if ($MultiplayerAgent) { $environment.TPA_MP_TEST_EQUIP", StringComparison.Ordinal));
    }

    private static void CheckDemoLifecycleContracts()
    {
        string? root = FindRepoRoot();
        Check("repository root is reachable", root != null);
        if (root == null) return;
        string demo = File.ReadAllText(Path.Combine(root, "Common", "DemoPlayerSystem.cs"));

        string attack = MethodBody(demo, "internal void Attack(int direction, int ticks,");
        int attackStop = attack.IndexOf("Stop();", StringComparison.Ordinal);
        int attackSet = attack.IndexOf("attackTicks = ticks;", StringComparison.Ordinal);
        Check("Attack clears prior input before setting a new attack", attackStop >= 0 && attackSet > attackStop);

        string stop = MethodBody(demo, "internal void Stop()");
        Check("Stop clears attack ticks", stop.Contains("attackTicks", StringComparison.Ordinal) &&
            stop.Contains("ClearInput", StringComparison.Ordinal));
        string requestStop = MethodBody(demo, "internal void RequestStop()");
        Check("RequestStop clears current input", requestStop.Contains("Stop();", StringComparison.Ordinal));
        string remove = MethodBody(demo, "internal void Remove()");
        Check("Remove stops current input", remove.Contains("RequestStop();", StringComparison.Ordinal));
        Check("Death stops current input",
            MethodBody(demo, "internal void RecordDeath(PlayerDeathReason reason)").Contains("Stop();", StringComparison.Ordinal));
        Check("Respawn stops current input",
            MethodBody(demo, "internal void RecordRespawn()").Contains("Stop();", StringComparison.Ordinal));

        string update = MethodBody(demo, "public override void PreUpdatePlayers()");
        Check("only positive attackTicks produce attack input",
            update.Contains("attackTicks > 0", StringComparison.Ordinal) &&
            update.Contains("controlUseItem = true", StringComparison.Ordinal));
        string itemHit = MethodBody(demo, "public override void OnHitNPCWithItem(Item item, NPC target, NPC.HitInfo hit, int damageDone)");
        Check("item hit recording uses the authoritative actor check",
            itemHit.Contains("NativeCombat.IsAuthoritativeActor(Player)", StringComparison.Ordinal));

        string projectileHit = MethodBody(demo, "internal void RecordProjectileHit(Projectile projectile, NPC npc, int damage)");
        Check("projectile hit records the held item at hit, not as source",
            projectileHit.Contains("heldItemAtHit = Actor.HeldItem.type", StringComparison.Ordinal) &&
            !projectileHit.Contains("item = Actor.HeldItem.type", StringComparison.Ordinal));
        Check("projectile hit records owner and projectile type",
            projectileHit.Contains("projectileOwner = projectile.owner", StringComparison.Ordinal) &&
            projectileHit.Contains("projectile = projectile.type", StringComparison.Ordinal));
        Check("attack input, item hit and projectile hit remain distinct events",
            demo.Contains("kind = \"attack-input\"", StringComparison.Ordinal) &&
            demo.Contains("kind = \"item-hit\"", StringComparison.Ordinal) &&
            demo.Contains("kind = \"projectile-hit\"", StringComparison.Ordinal));
    }

    private static void CheckProbeAndNativeContracts()
    {
        string? root = FindRepoRoot();
        if (root == null) return;
        string probe = File.ReadAllText(Path.Combine(root, "Common", "MultiplayerProbe.cs"));
        int start = probe.IndexOf("action is \"attack_left\" or \"attack_right\"", StringComparison.Ordinal);
        int end = start < 0 ? -1 : probe.IndexOf("else if (action == \"stop\")", start, StringComparison.Ordinal);
        string section = start >= 0 && end > start ? probe[start..end] : "";
        Check("probe validates the attack policy", section.Contains("MultiplayerAttackPolicy.Validate(", StringComparison.Ordinal));
        int cancel = section.IndexOf("CancelGoal();", StringComparison.Ordinal);
        int stop = section.IndexOf("Demo.RequestStop();", StringComparison.Ordinal);
        int attack = section.IndexOf("Demo.Attack(", StringComparison.Ordinal);
        int record = section.IndexOf("Demo.RecordAttackStart(", StringComparison.Ordinal);
        Check("accepted attack cancels the old goal first", cancel >= 0 && cancel < stop);
        Check("accepted attack clears input before applying attack", stop >= 0 && stop < attack);
        Check("accepted attack records its input event", attack >= 0 && attack < record);

        string command = File.ReadAllText(Path.Combine(root, "Commands", "MultiplayerProbeCommand.cs"));
        Check("command routes attack through the probe",
            command.Contains("MultiplayerAttackPolicy.TryParseCommand(args", StringComparison.Ordinal) &&
            command.Contains("Request(attackAction, seconds)", StringComparison.Ordinal));
        Check("equip iron and wood are explicit test fixtures",
            command.Contains("args[1] is \"iron\" or \"wood\"", StringComparison.Ordinal) &&
            command.Contains("Request($\"equip_{args[1]}\")", StringComparison.Ordinal));
        Check("server equip fixture validates controller and authority",
            probe.Contains("action is \"equip_iron\" or \"equip_wood\"", StringComparison.Ordinal) &&
            probe.Contains("NativeCombat.IsAuthoritativeActor(Demo.Actor)", StringComparison.Ordinal) &&
            probe.Contains("Demo.Equip(action == \"equip_wood\" ? \"wood\" : \"iron\")", StringComparison.Ordinal));

        string combat = File.ReadAllText(Path.Combine(root, "Common", "NativeCombat.cs"));
        Check("server projectile guard is hooked",
            combat.Contains("IL_Player.ItemCheck_Shoot += ProjectileStart;", StringComparison.Ordinal) &&
            combat.Contains("IL_Player.ItemCheck_Shoot -= ProjectileStart;", StringComparison.Ordinal));
        Check("client mirrors are not authoritative",
            combat.Contains("Main.netMode is NetmodeID.SinglePlayer or NetmodeID.Server", StringComparison.Ordinal));
        Check("server copper shortsword is the ranged rule",
            combat.Contains("ItemID.CopperShortsword", StringComparison.Ordinal) &&
            combat.Contains("OwnerRule.Ranged", StringComparison.Ordinal));
        Check("server supports wooden sword and iron broadsword with native swing fields",
            combat.Contains("IsServerSwing", StringComparison.Ordinal) &&
            combat.Contains("ItemID.IronBroadsword", StringComparison.Ordinal) &&
            combat.Contains("ItemUseStyleID.Swing", StringComparison.Ordinal) &&
            combat.Contains("!item.noMelee", StringComparison.Ordinal) &&
            combat.Contains("item.shoot <= ProjectileID.None", StringComparison.Ordinal));
        Check("server swing is allowed by both input and melee owner rules",
            combat.Contains("OwnerRule.Melee => IsSinglePlayerMelee(player) || IsServerSwing(player)", StringComparison.Ordinal) &&
            combat.Contains("OwnerRule.Supported => IsSinglePlayerMelee(player) || IsServerSwing(player)", StringComparison.Ordinal));
        Check("single-player melee and mining rules remain",
            combat.Contains("IsSinglePlayerMelee", StringComparison.Ordinal) &&
            combat.Contains("ItemID.WoodenSword or ItemID.IronBroadsword", StringComparison.Ordinal) &&
            combat.Contains("NativeMining.Active(player)", StringComparison.Ordinal));
        Check("authority requires object ownership and an unclaimed slot",
            combat.Contains("ReferenceEquals(Main.player[player.whoAmI], player)", StringComparison.Ordinal) &&
            combat.Contains("Netplay.Clients[player.whoAmI].State == 0", StringComparison.Ordinal));

        string hitProbe = File.ReadAllText(Path.Combine(root, "Common", "CombatHitProbe.cs"));
        Check("server projectile hits are recorded on the authoritative side",
            hitProbe.Contains("OnHitByProjectile", StringComparison.Ordinal) &&
            hitProbe.Contains("Main.netMode != NetmodeID.Server", StringComparison.Ordinal) &&
            hitProbe.Contains("RecordProjectileHit", StringComparison.Ordinal));
    }

    private static string? FindRepoRoot()
    {
        for (DirectoryInfo? dir = new(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "TerrariaPlayerAgent.csproj")))
                return dir.FullName;
        return null;
    }

    private static string MethodBody(string source, string signature)
    {
        int start = source.IndexOf(signature, StringComparison.Ordinal);
        if (start < 0) return "";
        int open = source.IndexOf('{', start);
        if (open < 0) return "";
        int depth = 0;
        for (int i = open; i < source.Length; i++)
        {
            if (source[i] == '{') depth++;
            else if (source[i] == '}' && --depth == 0) return source[start..(i + 1)];
        }
        return "";
    }

    private static void Check(string name, bool ok)
    {
        checks++;
        Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name}");
        if (!ok) failures++;
    }
}
