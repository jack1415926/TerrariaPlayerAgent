using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text.Json;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

// Run from the repository root after building the Debug mod DLL. No world or network is started.
string tml = Path.GetFullPath(Environment.GetEnvironmentVariable("TML_PATH")!);
var files = Directory.GetFiles(tml + "/Libraries", "*.dll", SearchOption.AllDirectories);
AssemblyLoadContext.Default.Resolving += (_, name) =>
{
    string? path = files.FirstOrDefault(p => Path.GetFileNameWithoutExtension(p) == name.Name);
    return path == null ? null : AssemblyLoadContext.Default.LoadFromAssemblyPath(path);
};
Run();

[MethodImpl(MethodImplOptions.NoInlining)]
static void Run()
{
    const BindingFlags all = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    Terraria.Program.SavePath = Path.GetFullPath(".local/test-mailbox");
    Terraria.Main.dedServ = true;
    Terraria.Main.netMode = NetmodeID.Server;
    Terraria.Main.myPlayer = 255;
    Terraria.Main.rand = new Terraria.Utilities.UnifiedRandom(1);
    Terraria.Main.SceneMetrics = new SceneMetrics();
    typeof(Lang).GetMethod("InitializeLegacyLocalization", all)!.Invoke(null, null);
    Terraria.Main.maxTilesX = Terraria.Main.maxTilesY = 128;
    Terraria.Main.tile = (Tilemap)Activator.CreateInstance(typeof(Tilemap), all, null, new object[] {(ushort)128, (ushort)128}, null)!;
    Terraria.Main.tileAxe[TileID.Trees] = true;
    Terraria.Main.tileSolid[TileID.Grass] = true;
    for (int i = 0; i < Terraria.Main.projectile.Length; i++) Terraria.Main.projectile[i] = new Projectile { whoAmI = i };
    for (int i = 0; i < Terraria.Main.item.Length; i++) Terraria.Main.item[i] = new Item();
    for (int i = 0; i < Terraria.Main.player.Length; i++) Terraria.Main.player[i] = new Player {whoAmI = i};
    for (int i = 0; i < 257; i++)
    {
        Terraria.NetMessage.buffer[i] ??= new MessageBuffer();
        if (i < 256) Netplay.Clients[i] ??= new RemoteClient();
    }
    var owner = Terraria.Main.player[0]; owner.active = true;
    var actor = Terraria.Main.player[254]; actor.active = true; actor.width = 20; actor.height = 42; actor.releaseJump = true;
    actor.position = new Vector2(30 * 16 - 38, 41 * 16 - 42);
    actor.inventory[0].SetDefaults(ItemID.WoodenSword);
    actor.inventory[2] = new Item(ItemID.CopperPickaxe);
    actor.inventory[3] = new Item(ItemID.CopperAxe);
    actor.inventory[1].SetDefaults(ItemID.Wood); actor.inventory[1].stack = 17;
    owner.inventory[0].SetDefaults(ItemID.Wood); owner.inventory[0].stack = 100;

    var asm = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFullPath("bin/Debug/net8.0/TerrariaPlayerAgent.dll"));
    object New(string name) => Activator.CreateInstance(asm.GetType("TerrariaPlayerAgent.Common." + name)!)!;
    object? Call(object target, string name, params object?[] args) => target.GetType().GetMethod(name, all)!.Invoke(target,args);
    void Field(object target, string name, object? value) => target.GetType().GetField(name, all)!.SetValue(target,value);
    var register = typeof(Terraria.ModLoader.ModContent).Assembly.GetType("Terraria.ModLoader.ContentInstance")!.GetMethod("Register", all)!;
    var gameMod = Activator.CreateInstance(asm.GetType("TerrariaPlayerAgent.TerrariaPlayerAgentMod")!)!;
    var loggerField = typeof(Terraria.ModLoader.Mod).GetField("<Logger>k__BackingField", all)!;
    loggerField.SetValue(gameMod, loggerField.FieldType.Assembly.GetType("log4net.LogManager")!
        .GetMethod("GetLogger", new[]{typeof(string)})!.Invoke(null,new object[]{"Gameplay.SelfCheck"}));
    typeof(Terraria.ModLoader.Mod).GetField("netID", all)!.SetValue(gameMod,(short)1);
    typeof(Terraria.ModLoader.Mod).Assembly.GetType("Terraria.ModLoader.ModNet")!.GetField("netMods", all)!
        .SetValue(null, new[] { (Terraria.ModLoader.Mod)gameMod, (Terraria.ModLoader.Mod)gameMod });
    var demo = New("DemoPlayerSystem"); var mining = New("NativeMining"); var tasks = New("MultiplayerTasks"); var bridge = New("MultiplayerAgentBridge");
    var profile = New("MultiplayerProfile");
    var world = New("WorldSession"); var probe = New("MultiplayerProbe");
    var scalingSystem = New("CompanionDifficultyScaling");
    var fishingSystem = New("NativeFishing");
    var dashSystem = New("NativeDash");
    var minecartSystem = New("NativeMinecart");
    var summonSystem = New("NativeSummon");
    var tempFacilitiesSystem = New("TemporaryFacilities");
    foreach (var system in new[] {demo, mining, tasks, bridge, world, probe, profile, scalingSystem, fishingSystem, dashSystem, minecartSystem, summonSystem, tempFacilitiesSystem, New("FacilityMemory"), New("MultiplayerGoalAcceptance"), New("AmbientReactions")})
    {
        typeof(Terraria.ModLoader.ModType).GetField("<Mod>k__BackingField", all)!.SetValue(system,gameMod);
        register.Invoke(null,new[]{system});
    }
    Field(demo, "<Actor>k__BackingField", actor); Field(demo,"<ActorGeneration>k__BackingField",1);
    Netplay.Clients[0].State=10; Netplay.Clients[0].Socket=new Terraria.Net.Sockets.TcpSocket();
    Field(probe,"controller",0); Field(probe,"controllerPlayer",owner);
    Field(probe,"controllerSocket",Netplay.Clients[0].Socket); Field(probe,"controllerToken","fixture");
    Call(world,"OnWorldLoad");
    string host = Guid.NewGuid().ToString("N");

    var lease = tasks.GetType().GetProperty("HostLease", all)!.GetValue(tasks)!;
    Check((bool)Call(lease, "Renew", host, Environment.TickCount64)!, "native fixture host lease accepted");

    Environment.SetEnvironmentVariable("TPA_MP_READONLY_BRIDGE","1");
    Environment.SetEnvironmentVariable("TPA_MP_AGENT","1");
    ((Terraria.ModLoader.ModSystem)New("NativeCombat")).Load();
    ((Terraria.ModLoader.ModSystem)New("NativeSurvival")).Load();
    ((Terraria.ModLoader.ModSystem)mining).Load();
    var autoDoorPackets = new List<(int Type, int Number, int X, int Y)>();
    On_NetMessage.SendData += (orig, type, client, ignore, text, number, n2, n3, n4, n5, n6, n7) =>
    {
        if (type == MessageID.ToggleDoorState || type == MessageID.PlayerControls && number == Terraria.Main.myPlayer)
            autoDoorPackets.Add((type, number, (int)n2, (int)n3));
        orig(type, client, ignore, text, number, n2, n3, n4, n5, n6, n7);
    };
    ((Terraria.ModLoader.ModSystem)New("NativePlayerInteractions")).Load();
    ((Terraria.ModLoader.ModSystem)fishingSystem).Load();
    ((Terraria.ModLoader.ModSystem)dashSystem).Load();
    ((Terraria.ModLoader.ModSystem)minecartSystem).Load();
    ((Terraria.ModLoader.ModSystem)summonSystem).Load();
    ((Terraria.ModLoader.ModSystem)demo).Load();
    ((Terraria.ModLoader.ModSystem)scalingSystem).Load();

    foreach (var loader in new[]{"TileLoader","WallLoader","ItemLoader","PlayerLoader","BuffLoader","ProjectileLoader"})
    {
        var loaderType=typeof(Terraria.ModLoader.Mod).Assembly.GetType("Terraria.ModLoader."+loader)!;
        foreach (var field in loaderType.GetFields(all))
            if (field.IsStatic && !field.IsInitOnly && field.FieldType.IsArray && field.Name.StartsWith("Hook") &&
                field.GetValue(null)==null)
                field.SetValue(null, Array.CreateInstance(field.FieldType.GetElementType()!,0));
    }
    var itemLoader = typeof(Terraria.ModLoader.ItemLoader);
    var dropHook = (Terraria.ModLoader.GlobalItem)New("WoodDropProbe");
    typeof(Terraria.ModLoader.GlobalType<Terraria.ModLoader.GlobalItem>).GetProperty("PerEntityIndex", all)!.SetValue(dropHook, (short)-1);
    foreach (string hookName in new[] {"HookOnSpawn", "HookOnStack"})
    {
        var hook = itemLoader.GetField(hookName, all)!.GetValue(null)!;
        var perType = new Terraria.ModLoader.GlobalItem[Terraria.ModLoader.ItemLoader.ItemCount][];
        Array.Fill(perType, Array.Empty<Terraria.ModLoader.GlobalItem>());
        perType[ItemID.Wood] = perType[ItemID.StoneBlock] = perType[ItemID.DirtBlock] = new[] {dropHook};
        hook.GetType().GetField("hookGlobals", all)!.SetValue(hook, new[] {dropHook});
        hook.GetType().GetField("hookGlobalsByType", all)!.SetValue(hook, perType);
    }

    object? Goal(string goal, out string reply)
    {
        object?[] call = [0, goal, null];
        object? accepted = Call(tasks, "QueueGoal", call);
        reply = (string)call[2]!;
        return accepted;
    }

    foreach (int i in Enumerable.Range(0, Terraria.Main.npc.Length)) Terraria.Main.npc[i] = new NPC { whoAmI = i };
    typeof(Terraria.ModLoader.ModLoader).GetField("<Mods>k__BackingField", all)!
        .SetValue(null, Array.Empty<Terraria.ModLoader.Mod>());
    for (int slot = 0; slot < Terraria.Main.recipe.Length; slot++)
        Terraria.Main.recipe[slot] = (Recipe)Activator.CreateInstance(typeof(Recipe), all, null, new object?[] { null }, null)!;
    typeof(Recipe).GetMethod("SetupRecipes", all)!.Invoke(null, null);
    Check(Recipe.numRecipes > 1000, $"loaded {Recipe.numRecipes} native recipes via Terraria.Recipe.SetupRecipes");

    object? Property(object target, string name) => target.GetType().GetProperty(name, all)!.GetValue(target);
    string Activity() => (string)Property(tasks, "Activity")!;
    void Order(string command)
    {
        if (Goal(command, out var message) is not true)
            throw new Exception(command + " was refused: " + message);
    }
    var gameTick = typeof(Terraria.Main).GetField("_gameUpdateCount", all)!;
    void Step(uint ticks = 1)
    {
        gameTick.SetValue(null, Terraria.Main.GameUpdateCount + ticks);
        Call(tasks, "UpdateOwnershipAndCompanion");
        Call(tasks, "Advance");
        Call(demo, "PreUpdatePlayers");
    }
    JsonElement Pipe(string command, JsonElement goal = default, string? status = null,
        Dictionary<string, object?>? extra = null)
    {
        var envelope = new Dictionary<string, object?> {
            ["id"] = Guid.NewGuid(), ["command"] = command, ["hostSession"] = host,
            ["agentMode"] = "multiplayer_server", ["status"] = status
        };
        if (goal.ValueKind == JsonValueKind.Object)
        {
            envelope["goalId"] = goal.GetProperty("id");
            envelope["expectedStopRevision"] = goal.GetProperty("stopRevision");
            foreach (string key in new[] { "worldSession", "actorGeneration", "controllerToken" })
                envelope[key] = goal.GetProperty(key);
        }
        if (extra != null)
            foreach (var field in extra) envelope.Add(field.Key, field.Value);
        return JsonSerializer.SerializeToElement(Call(bridge, "ProcessRequest", JsonSerializer.SerializeToElement(envelope)));
    }
    bool Accepted(JsonElement response) => response.GetProperty("accepted").GetBoolean();
    JsonElement Poll() => Pipe("host-poll").GetProperty("goal");
    JsonElement Skill(string name, JsonElement goal, object arguments) => Pipe("skill-call", goal, extra: new()
    {
        ["version"] = 1, ["skill"] = name, ["arguments"] = arguments
    });
    JsonElement SkillTask(string command, JsonElement goal) => Pipe(command, goal, extra: new()
    {
        ["version"] = 1, ["task_id"] = goal.GetProperty("id")
    });
    JsonElement TaskState() => Pipe("status").GetProperty("state");

    actor.gravDir = owner.gravDir = 1;
    owner.position = actor.position - new Vector2(110, 0);
    for (int x = 10; x <= 60; x++)
    {
        Tile floor = Terraria.Main.tile[x, 41];
        floor.HasTile = true;
        floor.TileType = TileID.Grass;
    }
    var threat = Terraria.Main.npc[1] = new NPC {
        whoAmI = 1, active = true, width = 20, height = 20, type = NPCID.BlueSlime,
        netID = NPCID.BlueSlime, life = 50, lifeMax = 50, damage = 7, velocity = new Vector2(3, 0),
        position = new Vector2(actor.position.X + 80, actor.Bottom.Y - 20)
    };
    var combat = (Terraria.ModLoader.GlobalNPC)New("CombatHitProbe");
    typeof(Terraria.ModLoader.GlobalType<Terraria.ModLoader.GlobalNPC>).GetProperty("PerEntityIndex", all)!
        .SetValue(combat, (short)0);
    register.Invoke(null, new[] {combat});
    Field(threat, "_globals", new[] {combat});
    Call(combat, "OnSpawn", threat, null);

    Order("等候");
    Step();
    Check(!actor.controlRight && !actor.controlUseItem, "guard ignores retreating enemy");
    Order("跟随我");
    Step();
    Check(actor.controlLeft && !actor.controlRight, "follow owner instead of pursuing retreating enemy");
    Order("换上木剑");
    Check(Activity().Contains("跟随"), "inventory selection preserves follow");
    Check(Goal("你能攻击蓝史莱姆吗？", out _) is false && Activity().Contains("跟随"), "question preserves follow");
    threat.position.X = actor.position.X + 30;
    threat.velocity.X = -3;
    Order("不要攻击蓝史莱姆");
    Step();
    Check(!actor.controlUseItem && Activity().Contains("禁攻"), "negative order inhibits defense");
    threat.netID = threat.type = NPCID.Zombie;
    Step();
    Check(actor.controlUseItem, "named restriction leaves defense against other threats available");
    threat.netID = threat.type = NPCID.BlueSlime;
    Order("停手");
    Order("停止");
    Step();
    Check(!actor.controlUseItem && Goal("攻击蓝史莱姆", out _) is false, "ordinary stop cannot lift a global restriction");
    Order("允许攻击");
    Order("停止");
    Step();
    Check(actor.controlUseItem, "cancel leaves proactive defense enabled");
    Order("用木剑攻击蓝史莱姆一次");
    Check(((string)Call(bridge, "QueueChat", 0, "你现在在做什么")!).Contains("战斗"), "chat reports foreground combat");
    Order("停止");
    Order("挖土块");
    Order("停止");
    Order("收集10个木材");
    Order("停止");
    Order("继续采集");
    Check(Activity().Contains("木材"), "resume cannot select an older mining order");
    var harvestId = Property(tasks, "CurrentGoalId");
    actor.statLife = 5;
    Step();
    Check(harvestId != null && Equals(Property(tasks, "CurrentGoalId"), harvestId) &&
        Activity().Contains("暂停") && actor.controlUseItem &&
        actor.HeldItem.type == ItemID.WoodenSword && (int)Property(mining, "Ticks")! == 0,
        "imminent threat pauses the same harvest before another tool press");
    Order("停止");
    Step();
    Check(actor.controlUseItem && Property(tasks, "CurrentGoalId") == null, "stop cancels paused work and still allows defense");
    threat.active = false;
    Step(100);
    Check(!actor.controlUseItem && Property(tasks, "CurrentGoalId") == null, "cancelled harvest stays closed after danger clears");
    actor.position.X += 96;
    Check(Goal("继续采集", out _) is false, "resume cannot silently relocate a harvest");
    actor.position.X -= 96;
    for (int y = 36; y <= 40; y++)
    {
        Tile tree = Terraria.Main.tile[30, y];
        tree.HasTile = true;
        tree.TileType = TileID.Trees;
    }
    Order("收集10个木材");
    Step();
    Check((int)Property(mining, "Ticks")! > 0 && actor.HeldItem.type == ItemID.CopperAxe,
        "work proceeds without an imminent threat");
    var harvest = tasks.GetType().GetField("woodCollection", all)!.GetValue(tasks)!;
    var start = JsonSerializer.SerializeToElement(Property(harvest, "Outcome"));
    var trunk = (Point)harvest.GetType().GetField("tree", all)!.GetValue(harvest)!;
    const int dropIndex = 3;
    var drop = new Item(ItemID.Wood) { stack = 4, active = true };
    Terraria.Main.item[dropIndex] = drop;
    Call(tasks, "ObserveWoodDrop", drop, trunk);
    for (int y = 36; y <= 40; y++)
    {
        Tile harvested = Terraria.Main.tile[30, y];
        harvested.HasTile = false;
        Tile next = Terraria.Main.tile[31, y];
        next.HasTile = true;
        next.TileType = TileID.Trees;
    }
    actor.itemAnimation = actor.itemTime = 2;
    threat.active = true;
    Step();
    Check((int)Property(mining, "Ticks")! == 0 && !actor.controlUseItem,
        "working tool yields without overriding the native cooldown");
    actor.itemAnimation = actor.itemTime = 0;
    Step();
    Check(actor.controlUseItem && actor.HeldItem.type == ItemID.WoodenSword, "defense follows cooldown");
    Check(ReferenceEquals(Call(tasks, "TrackWoodPickup", actor, drop, drop.stack), harvest),
        "the paused harvest still tracks its own drop");
    Call(actor, "PickupItem", actor.whoAmI, dropIndex, drop);
    Terraria.Main.item[dropIndex] = new Item();
    threat.active = false;
    Step();
    Step(60);
    threat.active = true;
    Step();
    threat.active = false;
    Step();
    Step(89);
    Check(Activity().Contains("暂停") && (int)Property(mining, "Ticks")! == 0, "returning threat resets the safety window");
    Step();
    Step();
    Step();
    var resumed = JsonSerializer.SerializeToElement(Property(harvest, "Outcome"));
    Check(resumed.GetProperty("status").GetString() == "running" &&
        resumed.GetProperty("id").GetString() == start.GetProperty("id").GetString() &&
        resumed.GetProperty("deadlineTick").GetUInt64() == start.GetProperty("deadlineTick").GetUInt64() &&
        resumed.GetProperty("acquired").GetInt32() == 4 && actor.inventory[1].stack == 21 &&
        (int)Property(mining, "Ticks")! > 0,
        "same job resumes on remaining resources with exactly the native pickup and original deadline");
    actor.inventory[1].stack = 17;

    var retiredDrop = new Item(ItemID.Wood) { stack = 2, active = true };
    Terraria.Main.item[dropIndex] = retiredDrop;
    Call(tasks, "ObserveWoodDrop", retiredDrop, (Point)harvest.GetType().GetField("tree", all)!.GetValue(harvest)!);
    Check(ReferenceEquals(Call(tasks, "TrackWoodPickup", actor, retiredDrop, 2), harvest),
        "the dropped stack is attributable before retiring its collection");
    threat.active = true;
    Step();
    Order("跟随我");
    threat.active = false;
    Step(100);
    Check(Activity().Contains("跟随") && (int)Property(mining, "Ticks")! == 0, "a replacement order retires paused work");

    Order("收集10个木材");
    Check(Call(tasks, "TrackWoodPickup", actor, retiredDrop, 2) == null,
        "a new collection cannot claim the previous goal's still-existing drop");
    Call(harvest, "ConfirmPickup", retiredDrop, new Item(), 2, 17, 19, dropIndex);
    Check(JsonSerializer.SerializeToElement(Property(harvest, "Outcome")).GetProperty("acquired").GetInt32() == 4,
        "a late pickup callback cannot update a retired collection");
    Terraria.Main.item[dropIndex] = new Item();
    threat.active = true;
    Step();
    threat.active = false;
    actor.inventory[3] = new Item();
    Step();
    Step(90);
    Check(Property(tasks, "CurrentGoalId") == null && ((string)Call(tasks, "DescribeActivity")!).Contains("没有可用斧头"),
        "missing tool prevents resuming");
    actor.inventory[3] = new Item(ItemID.CopperAxe);

    Order("收集10个木材");
    threat.active = true;
    Step();
    Step(7200);
    Check(Property(tasks, "CurrentGoalId") == null && ((string)Call(tasks, "DescribeActivity")!).Contains("避险期间已达到任务时限"),
        "persistent danger ends the harvest on its original budget");

    Order("让模型收集10个木材");
    var woodGoal = Poll();
    threat.active = false;
    Step();
    Check(!Accepted(Skill("collect_wood", woodGoal, new { quantity = 11 })) &&
        Accepted(Skill("collect_wood", woodGoal, new { quantity = 10 })),
        "structured harvesting accepts only the quantity granted by the player");
    Check(Pipe("collect-wood 10", woodGoal).GetProperty("skill").GetProperty("id").GetString() ==
        woodGoal.GetProperty("id").GetString(), "legacy harvesting observes the same structured invocation");
    threat.active = true;
    Step();
    Check(Activity().Contains("暂停"), "authorized model harvest pauses");
    Field(lease, "lastHeartbeat", Environment.TickCount64 - 15000);
    Check(Accepted(Pipe("host-heartbeat")), "host reconnects with a new lease");
    threat.active = false;
    Step(100);
    Check(Property(tasks, "CurrentGoalId") == null && ((string)Call(tasks, "DescribeActivity")!).Contains("租约失效") &&
        !Accepted(Pipe("collect-wood 10", woodGoal)), "revoked authorization cannot resume paused work");

    for (int y = 36; y <= 40; y++)
    {
        Tile tree = Terraria.Main.tile[31, y];
        tree.HasTile = false;
    }
    actor.inventory[54] = new Item(ItemID.WoodenArrow);
    Check(Goal("给我1个木箭", out var ammo) is true && ammo.Contains("弹药栏"), "explain reserved ammo");
    actor.inventory[4] = new Item(ItemID.WoodenBow);
    threat.active = true;
    threat.position.X = actor.position.X + 145;
    threat.velocity.X = -6;
    Step();
    Check(actor.controlUseItem && actor.HeldItem.type == ItemID.WoodenBow, "ranged defense can see beyond held melee range");
    threat.active = false;
    threat.position.X = actor.position.X + 30;
    Order("停止");
    actor.selectedItem = 0;

    Order("让模型向右走三秒");
    var waitingOnModel = Poll();
    Check(Accepted(Pipe("goal-ack", waitingOnModel, "accepted")), "idle model request is acknowledged");
    threat.active = true;
    threat.velocity.X = -3;
    Step();
    Check(actor.controlUseItem && Property(tasks, "CurrentGoalId") == null,
        "waiting for the first model action leaves idle self-defense available");
    threat.active = false;
    Order("停止");

    Order("跟随我");
    Order("让模型向右走三秒");
    var pending = Poll();
    Check(!Accepted(Pipe("/tpa approach", pending)) && Activity().Contains("跟随"),
        "invalid first action does not claim local inputs");
    Order("停止");
    Order("让模型向右走三秒");
    var stale = Poll();
    Field(lease, "lastHeartbeat", Environment.TickCount64 - 15000);
    Check(Accepted(Pipe("host-heartbeat")) && !Accepted(Pipe("/tpa right 1", stale)),
        "same host cannot recover expired control before the update");
    Step();
    Order("让模型向右走三秒");
    var movement = Poll();
    Check(!Accepted(Pipe("goal-ack", movement, "duplicate")) && Poll().ValueKind == JsonValueKind.Object,
        "premature duplicate does not consume unread goal");
    Check(Accepted(Pipe("goal-ack", movement, "accepted")) && Accepted(Pipe("goal-ack", movement, "accepted")),
        "ack retry is idempotent");
    Check(Property(tasks, "CurrentGoalId") == null && Accepted(Pipe("/tpa right 1", movement)),
        "model acknowledgment does not claim inputs before its first action");
    Order("让模型向左走三秒");
    var modelReplacement = Poll();
    Check(!Accepted(Pipe("/tpa right 1", movement)) && Property(tasks, "CurrentGoalId") == null &&
        Accepted(Pipe("/tpa left 1", modelReplacement)), "replacement retires old model input before the next takeover");
    Order("让模型制作木剑");
    var newerCraft = Poll();
    var running = tasks.GetType().GetField("activeGoal", all)!.GetValue(tasks)!;
    running.GetType().GetProperty("Deadline", all)!.SetValue(running, Environment.TickCount64 - 1);
    Step();
    Check(Property(tasks, "CurrentGoalId") == null, "lost final report cannot retain control forever");
    Check(Accepted(Pipe("goal-ack", newerCraft, "rejected")), "an older model timeout preserves the newer pending request");

    Order("让模型向右走三秒");
    var modelWithDefense = Poll();
    var firstModelInput = Pipe("/tpa right 0.01", modelWithDefense);
    Check(Accepted(firstModelInput) && firstModelInput.GetProperty("state").GetProperty("inputOwner").GetString() == "model",
        "an authorized model action claims input for the actual movement");
    threat.active = true;
    Step();
    Check(actor.controlRight && !actor.controlUseItem, "a currently executing model movement keeps its input for the bounded action");
    Step();
    var modeledWait = TaskState();
    Check(actor.controlUseItem && modeledWait.GetProperty("inputOwner").GetString() == "defense" &&
        !modeledWait.GetProperty("modelInputActive").GetBoolean() &&
        modeledWait.GetProperty("goalId").GetString() == modelWithDefense.GetProperty("id").GetString(),
        $"urgent defense takes input between model actions without retiring the goal " +
        $"(using={actor.controlUseItem}, owner={modeledWait.GetProperty("inputOwner")})");
    actor.itemAnimation = actor.itemTime = 5;
    Check(!Accepted(Pipe("/tpa left 1", modelWithDefense)) && Accepted(Pipe("/tpa stop", modelWithDefense)) &&
        actor.controlUseItem && TaskState().GetProperty("inputOwner").GetString() == "defense",
        "model writes and cleanup do not cut off a native defense action");
    actor.itemAnimation = actor.itemTime = 0;
    threat.active = false;
    Step();
    Check(Accepted(Pipe("/tpa left 1", modelWithDefense)) &&
        TaskState().GetProperty("inputOwner").GetString() == "model", "the same model goal may act again after defense releases input");
    Order("停止");
    Check(!Accepted(Pipe("/tpa right 1", modelWithDefense)), "player stop still rejects late model actions after local defense");

    Tile bench = Terraria.Main.tile[(int)(actor.Center.X / 16) + 2, (int)(actor.Bottom.Y / 16) - 1];
    bench.TileType = TileID.WorkBenches;
    bench.HasTile = true;
    actor.inventory[1].favorited = true;
    Check(Goal("制作木剑", out _) is false && actor.inventory[1].stack == 17, "reserved materials are not consumed");
    actor.inventory[1].favorited = false;
    Order("让模型制作木剑");
    var craft = Poll();
    Check(!Accepted(Pipe("goal-result", craft, "succeeded")) && actor.inventory[1].stack == 17,
        "cannot report a craft before commit");
    var output = Skill("craft_item", craft, new { item_id = ItemID.WoodenSword, quantity = 1 });
    Check(Accepted(output) && output.GetProperty("skill").GetProperty("completed").GetBoolean(),
        "authorized craft commits");
    int newSlot = output.GetProperty("skill").GetProperty("output").GetProperty("inventorySlot").GetInt32();
    int balance = actor.inventory[1].stack;
    Check(balance < 17 && Accepted(Pipe("wooden-sword-craft", craft)) && actor.inventory[1].stack == balance &&
        Pipe("status", craft).GetProperty("state").GetProperty("craftResult").GetProperty("completed").GetBoolean(),
        "duplicate and status recover the same transaction without double debit");
    Check(Accepted(Pipe("goal-result", craft, "failed")) && actor.inventory[newSlot].type == ItemID.WoodenSword,
        "failed transport report cannot undo the committed output");
    Check(Pipe("goal-result", craft, "failed").GetProperty("recorded").GetBoolean(),
        "repeat result finds the receipt without changing inventory");
    Check(SkillTask("skill-status", craft).GetProperty("task").GetProperty("output")
        .GetProperty("inventorySlot").GetInt32() == newSlot && actor.inventory[1].stack == balance,
        "a structured status read reconciles the committed craft after its goal has closed");
    Order("换上木剑");
    Check(newSlot != 0 && actor.selectedItem == newSlot, "select crafted sword over older copy");
    actor.selectedItem = 0;
    threat.active = true;
    Order("用木剑攻击蓝史莱姆一次");
    Step();
    Check(actor.selectedItem == newSlot && actor.controlUseItem, "combat uses actual new sword");
    Order("停止");

    Terraria.Main.ActiveWorldFileData = new Terraria.IO.WorldFileData { UniqueId = Guid.NewGuid() };
    Terraria.Main.WorldFileMetadata = Terraria.IO.FileMetadata.FromCurrentSettings(Terraria.IO.FileType.World);
    Field(profile, "actorId", Guid.NewGuid());
    actor.dead = true;
    actor.respawnTimer = 321;
    var tag = new Terraria.ModLoader.IO.TagCompound();
    Call(profile, "SaveWorldData", tag);
    using var bytes = new MemoryStream();
    Terraria.ModLoader.IO.TagIO.ToStream(tag, bytes, false);
    bytes.Position = 0;
    Call(profile, "ClearWorld");
    Call(profile, "LoadWorldData", Terraria.ModLoader.IO.TagIO.FromStream(bytes, false));
    var restored = new Player();
    var data = (Terraria.ModLoader.IO.TagCompound)profile.GetType().GetField("checkpoint", all)!.GetValue(profile)!;
    Call(profile, "Restore", restored, data);
    Check(restored.dead && restored.respawnTimer == 321 && restored.statLife == 0 &&
        restored.inventory[newSlot].type == ItemID.WoodenSword, "world checkpoint preserves death timer and equipment");
    Check(data.GetList<int>("craftedSlots").Contains(newSlot), "crafted slot remains identifiable in the saved inventory");
    data.Remove("respawnTicks");
    data.Remove("craftedSlots");
    Call(profile, "Restore", restored, data);
    Check(!restored.dead && restored.respawnTimer == 0, "legacy profiles without new fields still load");

    // Drive the normal goal entry and server phases on the native assembly fixture.
    const string equipmentOrder = "给你自己做一把木剑并换上";
    JsonElement Equipment() => Pipe("status").GetProperty("state").GetProperty("craftAndEquip");
    int Swords() => actor.inventory.Count(item => item.type == ItemID.WoodenSword);
    actor.dead = false;
    threat.active = false;
    Field(lease, "lastHeartbeat", Environment.TickCount64 - 15000);
    bench.HasTile = false;
    Vector2 workPosition = actor.position;
    int benchX = (int)(actor.Center.X / 16) + 12;
    Tile farBench = Terraria.Main.tile[benchX, 40];
    farBench.TileType = TileID.WorkBenches;
    farBench.HasTile = true;
    actor.inventory[1] = new Item(ItemID.Wood) { stack = 8 };
    Item oldSword = actor.inventory[0];
    actor.selectedItem = 0;
    int oldSwords = Swords();
    Check(Goal(equipmentOrder + "？", out _) is false && Property(tasks, "CurrentGoalId") == null,
        "a question does not authorize a combination task");
    Order(equipmentOrder);
    long equipmentRevision = (long)Property(demo, "StopRevision")!;
    Step();
    Step();
    Check(actor.controlRight && actor.inventory[1].stack == 8 &&
        Equipment().GetProperty("harvest").ValueKind == JsonValueKind.Null,
        "enough materials skip harvesting and approach a visible distant station");
    actor.position.X = benchX * 16 - 32; // Stand where the live route would be adjacent.
    Step();
    var recipeOutput = Equipment().GetProperty("craft").GetProperty("output");
    int producedSlot = recipeOutput.GetProperty("inventorySlot").GetInt32();
    var produced = actor.inventory[producedSlot];
    Check(Swords() == oldSwords + 1 && actor.inventory[1].stack == 1 &&
        ReferenceEquals(actor.HeldItem, oldSword) && (long)Property(demo, "StopRevision")! == equipmentRevision,
        "the authorized recipe commits once under the parent revision before equipment");
    var postCraftGoal = Property(tasks, "CurrentGoalId");
    threat.active = true;
    threat.velocity = Vector2.Zero;
    threat.position = actor.Center - threat.Size / 2;
    Step();
    Check(Activity().Contains("暂停") && Equals(postCraftGoal, Property(tasks, "CurrentGoalId")) &&
        actor.inventory[1].stack == 1 && Swords() == oldSwords + 1, "16E danger after recipe commit holds the existing equipment step");
    threat.active = false;
    Step(89);
    Check(Activity().Contains("暂停"), "16E equipment waits for the whole safety interval");
    (actor.inventory[producedSlot], actor.inventory[49]) = (actor.inventory[49], produced);
    Step();
    Step();
    Step();
    Check(Equipment().GetProperty("status").GetString() == "succeeded" && Swords() == oldSwords + 1 &&
        actor.selectedItem == 49 && ReferenceEquals(actor.HeldItem, produced) &&
        produced.prefix == recipeOutput.GetProperty("prefix").GetInt32() && owner.inventory[0].stack == 100,
        "success requires the exact newly made instance after it moves slots");

    actor.position = workPosition;
    farBench.HasTile = false;
    bench.HasTile = true;
    actor.inventory[1].stack = 3;
    for (int y = 36; y <= 40; y++)
    {
        Tile tree = Terraria.Main.tile[29, y];
        tree.HasTile = true;
        tree.TileType = TileID.Trees;
    }
    Order(equipmentOrder + "，用附近普通木材，不要动我的库存");
    string equipmentId = (string)Property(tasks, "CurrentGoalId")!;
    Step();
    Step();
    var child = tasks.GetType().GetField("woodCollection", all)!.GetValue(tasks)!;
    var childStart = JsonSerializer.SerializeToElement(Property(child, "Outcome"));
    Check(childStart.GetProperty("requested").GetInt32() == 4 && childStart.GetProperty("id").GetString() != equipmentId &&
        (int)Property(mining, "Ticks")! > 0, "child harvest requests exactly the registered recipe deficit");
    var childDrop = new Item(ItemID.Wood) { stack = 4, active = true };
    Terraria.Main.item[dropIndex] = childDrop;
    Call(tasks, "ObserveWoodDrop", childDrop, (Point)child.GetType().GetField("tree", all)!.GetValue(child)!);
    threat.position.X = actor.position.X + 30;
    threat.velocity = Vector2.Zero;
    threat.active = true;
    Step();
    Call(actor, "PickupItem", actor.whoAmI, dropIndex, childDrop);
    Terraria.Main.item[dropIndex] = new Item();
    Step();
    Check(Activity().Contains("采集暂停") && Equals(Property(tasks, "CurrentGoalId"), equipmentId) &&
        Swords() == oldSwords + 1 && actor.inventory[1].stack == 7,
        "danger pauses the child and parent even when the last drop enters inventory");
    threat.active = false;
    Step();
    Step(90);
    for (int i = 0; i < 4; i++) Step();
    JsonElement collected = Equipment().GetProperty("harvest");
    Check(Equipment().GetProperty("status").GetString() == "succeeded" && Swords() == oldSwords + 2 &&
        collected.GetProperty("acquired").GetInt32() == 4 && actor.HeldItem.type == ItemID.WoodenSword,
        "parent resumes, rechecks the actual balance, and completes once after harvest");

    const int materialsSlot = 48;
    actor.inventory[materialsSlot] = new Item(ItemID.Wood) { stack = 8 };
    bench.HasTile = false;
    farBench.HasTile = true;
    for (int x = benchX - 4; x <= benchX + 4; x++)
    {
        Tile ground = Terraria.Main.tile[x, 41];
        ground.HasTile = false;
    }
    Order(equipmentOrder);
    Step();
    Step();
    Check(Equipment().GetProperty("status").GetString() == "failed" && actor.inventory[materialsSlot].stack == 8 &&
        Equipment().GetProperty("reason").GetString()!.Contains("可达"), "unreachable station preserves materials");
    farBench.HasTile = false;
    bench.HasTile = true;
    var emptySlots = Enumerable.Range(0, 50).Where(slot => actor.inventory[slot].IsAir).ToArray();
    foreach (int slot in emptySlots) actor.inventory[slot] = new Item(ItemID.DirtBlock);
    Order(equipmentOrder);
    Step();
    Step();
    Check(Equipment().GetProperty("craft").GetProperty("code").GetString() == "inventory_full" &&
        Swords() == oldSwords + 2 && actor.inventory[materialsSlot].stack == 8, "failed craft preserves inventory and does not equip an old copy");
    foreach (int slot in emptySlots) actor.inventory[slot] = new Item();

    Order(equipmentOrder);
    Step();
    Step();
    int committedSlot = Equipment().GetProperty("craft").GetProperty("output").GetProperty("inventorySlot").GetInt32();
    var committed = actor.inventory[committedSlot];
    Order("跟随我");
    Step();
    Check(Activity().Contains("跟随") && Equipment().GetProperty("status").GetString() == "cancelled" &&
        ReferenceEquals(actor.inventory[committedSlot], committed) && !ReferenceEquals(actor.HeldItem, committed) &&
        actor.inventory[materialsSlot].stack == 1, "replacement after commit retains the new item and cancels equipment");

    actor.inventory[materialsSlot].stack = 8;
    Order(equipmentOrder);
    Step();
    Step();
    int lostInstanceSlot = Equipment().GetProperty("craft").GetProperty("output").GetProperty("inventorySlot").GetInt32();
    actor.inventory[lostInstanceSlot] = actor.inventory[lostInstanceSlot].Clone();
    int swordsAfterCommit = Swords();
    Step();
    Step();
    Check(Equipment().GetProperty("status").GetString() == "partial" && Swords() == swordsAfterCommit &&
        actor.inventory[materialsSlot].stack == 1 && actor.selectedItem != lostInstanceSlot,
        "unverifiable item identity reports partial completion without crafting again");

    Order(equipmentOrder);
    Step();
    threat.active = true;
    Step();
    Order("停止");
    threat.active = false;
    Step(100);
    Check(Property(tasks, "CurrentGoalId") == null && Equipment().GetProperty("status").GetString() == "cancelled" &&
        !actor.controlUseItem && actor.inventory[materialsSlot].stack == 1, "stop cancels both the paused child and its parent");

    Order(equipmentOrder);
    Step();
    actor.dead = true;
    actor.respawnTimer = 200;
    Step();
    Check(Property(tasks, "CurrentGoalId") == null && Equipment().GetProperty("status").GetString() == "cancelled" &&
        Equipment().GetProperty("reason").GetString()!.Contains("死亡"), "death retires the entire combination task");

    actor.dead = false;
    actor.itemAnimation = actor.itemTime = 0;
    owner.chest = -1;
    for (int x = 20; x <= 70; x++)
    {
        var ground = Terraria.Main.tile[x, 72];
        ground.TileType = TileID.Grass;
        ground.HasTile = true;
    }
    Chest PlaceChest(int x, int index, int style = 0)
    {
        for (int dx = 0; dx < 2; dx++)
        for (int dy = 0; dy < 2; dy++)
        {
            var tile = Terraria.Main.tile[x + dx, 70 + dy];
            tile.HasTile = true;
            tile.TileType = TileID.Containers;
            tile.TileFrameX = (short)(style * 36 + dx * 18);
            tile.TileFrameY = (short)(dy * 18);
        }
        var chest = new Chest { x = x, y = 70, name = index == 0 ? "fixture supplies" : "" };
        Array.Fill(chest.item, new Item());
        return Terraria.Main.chest[index] = chest;
    }
    var supplies = PlaceChest(44, 0);
    var locked = PlaceChest(49, 1, style: 2);
    supplies.item[0] = new Item(ItemID.Wood) { stack = 5 };
    supplies.item[1] = new Item(ItemID.Wood) { stack = 6 };
    supplies.item[2] = new Item(ItemID.Wood) { stack = 7, favorited = true };
    supplies.item[3] = new Item(ItemID.WoodenSword) { prefix = PrefixID.Legendary };
    for (int slot = 0; slot < 50; slot++) actor.inventory[slot] = new Item();
    actor.inventory[0] = new Item(ItemID.Wood) { stack = 9996 };
    actor.inventory[1] = new Item(ItemID.Wood) { stack = 2, favorited = true };
    actor.position = new Vector2(33 * 16, 72 * 16 - actor.height);
    Vector2 distant = actor.position;
    string View(int type) => $"chest view 44 70 {type}";
    string Take(int type, int count, int id) => $"chest take 44 70 {type} {count} {id}";
    string Put(int type, int count, int id) => $"chest put 44 70 {type} {count} {id}";
    Check(Goal(View(ItemID.Wood), out _) is false &&
        Goal("chest list", out var found) is true && found.Contains("(44, 70)") && found.Contains("(49, 70)") && !found.Contains("可取"),
        "chest discovery reports distinct targets without exposing contents");
    Order(View(ItemID.Wood));
    Step();
    Check(Activity().Contains("正在前往宝箱") && actor.controlRight, "chest order advances native route before reading distant contents");
    actor.position.X = 42 * 16;
    Step();
    Check(((string)Call(tasks, "DescribeActivity")!).Contains("可取 11"), "authorized inquiry excludes protected stacks from available count");
    Order("chest view 49 70");
    Step();
    Check(Chest.IsLocked(locked.x, locked.y) && ((string)Call(tasks, "DescribeActivity")!).Contains("宝箱已锁定"),
        "native locked chest access is refused");

    Order(Take(ItemID.Wood, 8, 1));
    object? chestGoalId = Property(tasks, "CurrentGoalId");
    Check(TaskState().GetProperty("worldWork").GetProperty("status").GetString() == "accepted" &&
        supplies.item[0].stack > 0, "accepted chest work does not claim a completed transfer");
    Pipe("host-heartbeat");
    Order("让模型向右走三秒");
    var chestPending = Poll();
    Check(Equals(Property(tasks, "CurrentGoalId"), chestGoalId) && Accepted(Pipe("/tpa stop", chestPending)) &&
        Accepted(Pipe("goal-ack", chestPending, "rejected")), "failed model startup leaves the active chest order intact");
    Step();
    Check(actor.inventory[0].stack == 9999 && actor.inventory[2].stack == 5 &&
        supplies.item[0].IsAir && supplies.item[1].stack == 3 && supplies.item[2].stack == 7 && actor.inventory[1].stack == 2,
        "take merges and splits multiple slots without touching favorites");
    Check(Goal(Take(ItemID.Wood, 8, 1), out var receipt) is true && receipt.Contains("已取出 8") &&
        Goal(Take(ItemID.Wood, 1, 1), out _) is false && supplies.item[1].stack == 3,
        "duplicate requests replay the receipt and conflicting reuse cannot transfer");
    var chestResult = TaskState().GetProperty("lastWorldWork");
    Check(chestResult.GetProperty("reasonCode").GetString() == "transfer_confirmed" &&
        chestResult.GetProperty("committed").GetBoolean() &&
        chestResult.GetProperty("evidence").GetProperty("transferred").GetInt32() == 8,
        "shared terminal result records actual receipt and transfer amount");
    Order(Take(ItemID.WoodenSword, 1, 2));
    Step();
    Order(Put(ItemID.WoodenSword, 1, 3));
    Step();
    Check(supplies.item[0].prefix == PrefixID.Legendary && actor.inventory.Take(50).All(i => i.type != ItemID.WoodenSword),
        "take and deposit round-trip an item prefix");
    Order(Put(ItemID.Wood, 4, 4));
    Step();
    Check(supplies.item[1].stack == 7 && actor.inventory[0].stack == 9995 && owner.inventory[0].stack == 100,
        "deposit consistently debits only the AI inventory");

    for (int slot = 4; slot < supplies.item.Length; slot++) supplies.item[slot] = new Item(ItemID.StoneBlock);
    supplies.item[3] = new Item(ItemID.Wood) { stack = 9998 };
    supplies.item[1].stack = 9999;
    Order(Put(ItemID.Wood, 2, 5));
    Step();
    Check(supplies.item[3].stack == 9998 && actor.inventory[0].stack == 9995 &&
        Goal(Put(ItemID.Wood, 2, 5), out receipt) is true && receipt.Contains("容量不足"),
        "capacity failure cannot publish a partially merged deposit");

    Order(Take(ItemID.Wood, 1, 6));
    owner.chest = 0;
    Step();
    owner.chest = -1;
    Check(supplies.item[1].stack == 9999 && Goal(Take(ItemID.Wood, 1, 6), out receipt) is true && receipt.Contains("真人"),
        "native open-chest ownership blocks even a previously accepted order");

    actor.position = distant;
    Order(Take(ItemID.Wood, 1, 7));
    Step();
    Order("停止");
    actor.position.X = 42 * 16;
    Step();
    Check(supplies.item[1].stack == 9999 && Goal(Take(ItemID.Wood, 1, 7), out receipt) is true && receipt.Contains("取消"),
        "revoked chest authorization never commits after movement");
    Order(Take(ItemID.Wood, 1, 8));
    var replacement = PlaceChest(44, 0);
    replacement.item[0] = new Item(ItemID.Wood) { stack = 12 };
    Step();
    Check(replacement.item[0].stack == 12 && Goal(Take(ItemID.Wood, 1, 8), out receipt) is true && receipt.Contains("移除或改变"),
        "target replacement at the same coordinates cannot inherit the order");

    var from = new[] { new Item(ItemID.Wood) { stack = 3 } };
    var to = new[] { new Item(ItemID.Wood) { stack = 2 } };
    var transfer = asm.GetType("TerrariaPlayerAgent.Common.WorldChest")!.GetMethod("Transfer", all)!;
    var refused = transfer.Invoke(null, [from, 1, to, 1, ItemID.Wood, 1, (Func<bool>)(() => false)]);
    Check(refused is string && from[0].stack == 3 && to[0].stack == 2,
        "authorization revoked at final commit leaves both staged inventories unchanged");

    replacement.name = "补给箱";
    replacement.item[0].stack = 11;
    locked.name = "补给箱";
    Check(Goal("附近有哪些宝箱？", out var list) is true && list.Contains("第1个") &&
        Goal("从补给箱取八个木材", out var ambiguous) is false && ambiguous.Contains("多个"),
        "natural chest discovery numbers targets and same-name transfer is refused");
    Check(Goal("从第一个宝箱取八个木材？", out _) is false && replacement.item[0].stack == 11,
        "a natural transfer question does not authorize moving items");
    var builtIn = New("BuiltInAgent.BuiltInAgentSystem");
    var fixtureCore = RuntimeHelpers.GetUninitializedObject(asm.GetType("TerrariaPlayerAgent.Common.BuiltInAgent.BuiltInAgentCore")!);
    Field(fixtureCore, "<HostSession>k__BackingField", host);
    Field(builtIn, "core", fixtureCore);
    register.Invoke(null, [builtIn]);

    JsonElement ClaimIntent() => Pipe("intent-poll").GetProperty("intent");
    JsonElement IntentResult(JsonElement intent, string outcome, string skill = "", object? parameters = null, string reason = "") =>
        Pipe("intent-result", extra: new()
        {
            ["goalId"] = intent.GetProperty("id"), ["round"] = intent.GetProperty("round"),
            ["outcome"] = outcome, ["skill"] = skill, ["arguments"] = parameters, ["reason"] = reason
        });
    string ConfirmIntent(JsonElement intent) => "确认 " + intent.GetProperty("id").GetString()![..8];

    Check(Goal("跟我走", out _) is true && !Accepted(Pipe("intent-poll")) &&
        Goal("可以把木材给我吗？", out _) is false && !Accepted(Pipe("intent-poll")) &&
        Goal("别把木材给我", out _) is false && !Accepted(Pipe("intent-poll")) &&
        Goal("拾取 #999999", out _) is false && !Accepted(Pipe("intent-poll")),
        "fixed commands, questions and negations stay off the interpreter");
    Order("帮我拿一下箱子里的木材");
    var firstIntent = ClaimIntent();
    Check(Poll().ValueKind == JsonValueKind.Null && !Accepted(Pipe("/tpa right 1")) &&
        Accepted(IntentResult(firstIntent, "clarify", reason: "chest")) && replacement.item[0].stack == 11,
        "interpreter does not grant the model a writable goal or a transfer");
    Order("左边那个，拿一个");
    var clarifiedIntent = ClaimIntent();
    int chestChoice = clarifiedIntent.GetProperty("facts").GetProperty("chests").EnumerateArray()
        .Single(entry => entry.GetProperty("X").GetInt32() == 44).GetProperty("Choice").GetInt32();
    var proposedTake = new { chest = chestChoice, item = $"#{ItemID.Wood}", quantity = 1 };
    Check(clarifiedIntent.GetProperty("round").GetInt32() == 1 &&
        !Accepted(IntentResult(firstIntent, "propose", "take_chest", proposedTake)) &&
        Accepted(IntentResult(clarifiedIntent, "propose", "take_chest", proposedTake)) &&
        replacement.item[0].stack == 11 && Goal("确认", out _) is false,
        "clarification preserves goal identity and an exact confirmation token is required");
    Order(ConfirmIntent(clarifiedIntent));
    Check(replacement.item[0].stack == 11 && Goal(ConfirmIntent(clarifiedIntent), out _) is false,
        "confirmation accepts once and awaits actual execution");
    var inventoryBeforeIntent = actor.inventory.Select(item => item.Clone()).ToArray();
    int priorWood = actor.inventory.Where(item => item.type == ItemID.Wood).Sum(item => item.stack);
    Step();
    Check(replacement.item[0].stack == 10 &&
        actor.inventory.Where(item => item.type == ItemID.Wood).Sum(item => item.stack) == priorWood + 1,
        "confirmed proposal commits through the chest executor");
    replacement.item[0].stack++;
    Array.Copy(inventoryBeforeIntent, actor.inventory, actor.inventory.Length);

    Order("劳驾把刚框好的地方铺成木板");
    var unmarked = ClaimIntent();
    Check(Accepted(IntentResult(unmarked, "propose", "fill_selection", new { item = $"#{ItemID.Wood}" })) &&
        Goal(ConfirmIntent(unmarked), out _) is false && Property(tasks, "CurrentGoalId") == null,
        "the model cannot authorize construction without a player's selection");
    Order("劳驾做点装备");
    var invalidCraft = ClaimIntent();
    Check(Accepted(IntentResult(invalidCraft, "propose", "craft_item",
        new { item = $"#{ItemID.WoodenSword}", quantity = -1 })) &&
        Goal(ConfirmIntent(invalidCraft), out _) is false && actor.inventory[0].stack == inventoryBeforeIntent[0].stack,
        "an invalid craft parameter cannot produce a confirmable order or spend materials");

    foreach (string replacementCommand in new[] { "原地等候", "停止" })
    {
        Order("劳驾把木头拿来");
        var staleIntent = ClaimIntent();
        Order(replacementCommand);
        Check(!Accepted(IntentResult(staleIntent, "propose", "take_chest", proposedTake)),
            "replacement or stop invalidates a delayed interpretation");
    }
    Order("劳驾把木头拿来");
    var deadIntent = ClaimIntent();
    actor.dead = true;
    Check(!Accepted(IntentResult(deadIntent, "propose", "take_chest", proposedTake)), "death invalidates interpretation before dispatch");
    Step();
    actor.dead = false;
    Order("劳驾把木头拿来");
    var timedIntent = ClaimIntent();
    var pendingIntent = tasks.GetType().GetField("pendingModel", all)!.GetValue(tasks)!;
    var intentScope = Property(pendingIntent, "goal")!;
    intentScope.GetType().GetProperty("Deadline", all)!.SetValue(intentScope, Environment.TickCount64 - 1);
    Check(!Accepted(IntentResult(timedIntent, "propose", "take_chest", proposedTake)), "expired interpretation cannot publish a proposal");
    Order("停止");
    Field(builtIn, "core", null);
    Check(Goal("劳驾把木头拿来", out _) is false && Goal("等候", out _) is true &&
        Goal("向右走三秒", out _) is true && Poll().ValueKind == JsonValueKind.Null,
        "model offline keeps fixed local commands usable");
    Order("停止");
    Pipe("host-disconnect");
    var selectionType14P = asm.GetType("TerrariaPlayerAgent.Common.IntentSelection")!;
    var emptySelection14P = Activator.CreateInstance(selectionType14P)!;
    string Speak14P(string message, string token = "") =>
        (string)Call(tasks, "RouteCompanionMessage", 0, message, actor, emptySelection14P, token)!;
    string OfferToken14P()
    {
        var pending = tasks.GetType().GetField("pendingModel", all)!.GetValue(tasks)!;
        return (string)Property(Property(pending, "goal")!, "id")!;
    }
    var address14P = asm.GetType("TerrariaPlayerAgent.Common.CompanionInput")!.GetMethod("TryAddress", all)!;
    bool Address14P(string input, bool enabled, out string text)
    {
        object?[] args = [input, enabled, "Agent Demo", null];
        bool accepted = (bool)address14P.Invoke(null, args)!;
        text = (string)args[3]!;
        return accepted;
    }
    Check(!Address14P("跟我来", false, out _) && !Address14P("@同伴 跟我来", true, out _) &&
        !Address14P("/tpamp stop", true, out _) &&
        Address14P("@队友：跟我来", false, out var addressed) && addressed == "跟我来" &&
        Address14P("@Agent Demo 等候", false, out addressed) && addressed == "等候",
        "private routing accepts only mode or exact companion mentions, with commands and other addresses untouched");
    Check(Speak14P("跟我来。").Length > 0 && Activity().Contains("跟随") &&
        Speak14P("你还剩多少血？").Contains("生命") && !Accepted(Pipe("host-poll")) &&
        Speak14P("你能把木材给我吗？").Contains("未连接模型") && Activity().Contains("跟随"),
        "automatic offline entry executes follow, reads health and sends questions to read-only chat");
    Item previousTool14P = actor.inventory[4];
    actor.inventory[4] = new Item(ItemID.CopperAxe);
    Check(Speak14P("帮我砍二十个木材。").Contains("开始收集 20") && Property(tasks, "CurrentGoalId") != null,
        "a bounded spoken wood order starts the native collection without a model or confirmation");
    Speak14P("算了，先别挖了。");
    actor.inventory[4] = previousTool14P;
    Item previousDrop14P = Terraria.Main.item[173];
    Terraria.Main.item[173] = new Item(ItemID.Wood) { active = true, stack = 4, position = actor.Center - new Vector2(56, 16) };
    Check(Speak14P("帮我捡一下左边那堆木头。").Contains("开始拾取"),
        "an unambiguous spoken pickup reaches the existing drop executor without confirmation");
    Order("停止");
    Terraria.Main.item[173] = previousDrop14P;
    Vector2 beforeChestChoice14P = actor.position;
    actor.position.X = 46 * 16;
    Check(Speak14P("帮我拿一个木材").Contains("宝箱") &&
        Speak14P("左边那个箱子。").Contains("前往") && replacement.item[0].stack == 11,
        "a local chest answer binds the choice and accepts once without a confirmation code");
    actor.position = beforeChestChoice14P;
    Step();
    Check(replacement.item[0].stack == 10, "spoken chest clarification uses the normal native transfer");
    replacement.item[0].stack++;
    Array.Copy(inventoryBeforeIntent, actor.inventory, actor.inventory.Length);
    Terraria.Main.chest[1] = null!;
    Check(Speak14P("帮我整理一下仓库。").Contains("回复「确认」") && Property(tasks, "CurrentGoalId") == null,
        "automatic warehouse work makes a local offer before touching stock");
    string oldOffer14P = OfferToken14P();
    Speak14P("算了，先别整理了。");
    Speak14P("帮我整理一下仓库。");
    string newOffer14P = OfferToken14P();
    Check(oldOffer14P != newOffer14P && Speak14P("确认", oldOffer14P).Contains("失效") &&
        Speak14P("确认？", newOffer14P).Contains("未连接模型") && Property(tasks, "CurrentGoalId") == null &&
        Speak14P("好的", newOffer14P).Contains("未连接模型") && Property(tasks, "CurrentGoalId") == null &&
        Speak14P("确认", newOffer14P).Contains("已接收") && Speak14P("确认", newOffer14P).Contains("失效"),
        "cancelled, replaced and replayed confirmation tokens do not execute");
    Order("停止");
    Speak14P("整理一下仓库");
    string expiredOffer14P = OfferToken14P();
    var localPending14P = tasks.GetType().GetField("pendingModel", all)!.GetValue(tasks)!;
    object localScope14P = Property(localPending14P, "goal")!;
    localScope14P.GetType().GetProperty("Deadline", all)!.SetValue(localScope14P, Environment.TickCount64 - 1);
    Check(Speak14P("确认", expiredOffer14P).Contains("失效") && Property(tasks, "CurrentGoalId") == null,
        "an expired offline proposal cannot be authorized by a late confirmation");
    Order("停止");
    Terraria.Main.chest[1] = locked;
    void SendCompanionPacket14P(long sequence, string message)
    {
        using var packet = new MemoryStream();
        using var writer = new BinaryWriter(packet);
        writer.Write((byte)9);
        writer.Write(sequence);
        writer.Write(message);
        writer.Write("");
        writer.Write(false);
        writer.Write(false);
        packet.Position = 0;
        using var reader = new BinaryReader(packet);
        Call(probe, "Receive", reader, 0);
    }
    SendCompanionPacket14P(91, "跟我来");
    SendCompanionPacket14P(91, "取消任务");
    Check(Activity().Contains("跟随"), "the shared panel and native chat packet consumes one sequence only");
    Order("停止");
    Pipe("host-heartbeat");

    locked.name = "上锁的箱子";
    Call(tasks, "ClearChestState");
    Order("看看补给箱里有什么");
    Step();
    string visibleStock = (string)Call(tasks, "DescribeActivity")!;
    Check(visibleStock.Contains("×11") && !visibleStock.Contains("prefix") && !visibleStock.Contains("(44, 70)"),
        "natural inquiry resolves a named chest without a prior scan and hides internal fields");
    Check(Goal("拆除补给箱", out var loadedChest) is false && loadedChest.Contains("物品"),
        "named chest removal reaches native container protection without a model");
    Order("附近有哪些宝箱？");
    Order("看看补给箱里有多少木材");
    Step();
    Check(((string)Call(tasks, "DescribeActivity")!).Contains("可取 11"), "natural inquiry resolves the Chinese item name");
    int WoodTotal() => actor.inventory.Take(50).Where(item => item.type == ItemID.Wood).Sum(item => item.stack);
    int before = WoodTotal();
    Order("从第一个宝箱取八个木材");
    Step();
    Order("把四个木材存回补给箱");
    Step();
    Check(WoodTotal() == before + 4 && replacement.item.Where(item => item.type == ItemID.Wood).Sum(item => item.stack) == 7 &&
        Goal("把四个木材存回补给箱", out var replay) is true && replay.Contains("已存入 4") &&
        Property(tasks, "CurrentGoalId") == null, "natural take and put commit once and duplicate text returns the receipt");
    Order("再把四个木材存回补给箱");
    Step();
    Check(WoodTotal() == before && replacement.item.Where(item => item.type == ItemID.Wood).Sum(item => item.stack) == 11 &&
        Goal("查看背包", out var backpack) is true && !backpack.Contains("宝箱"),
        "explicit repeat authorizes a fresh transfer and backpack commands are unaffected");

    Terraria.ObjectData.TileObjectData.Initialize();
    typeof(Framing).GetMethod("Initialize", all)!.Invoke(null, null);
    foreach (int type in new[] { TileID.Dirt, TileID.Stone, TileID.WoodBlock, TileID.ClosedDoor })
        Terraria.Main.tileSolid[type] = true;
    foreach (int type in new[] { TileID.WorkBenches, TileID.Tables, TileID.Chairs, TileID.ClosedDoor,
        TileID.OpenDoor, TileID.Containers, TileID.Containers2, TileID.Furnaces, TileID.Anvils, TileID.Platforms, TileID.Torches })
        Terraria.Main.tileFrameImportant[type] = true;
    Terraria.Main.tileSolidTop[TileID.Platforms] = true;
    Terraria.Main.tileSolidTop[TileID.WorkBenches] = true;
    Terraria.Main.tileSolidTop[TileID.Tables] = true;
    Terraria.Main.tileContainer[TileID.Containers] = true;
    var buildPackets = new List<(int Type, int Number, int X, int Y, int Index)>();
    On_NetMessage.SendData += (orig, type, client, ignore, text, number, n2, n3, n4, n5, n6, n7) =>
    {
        if (type is MessageID.TileSquare or MessageID.ChestUpdates or MessageID.ChestName)
            buildPackets.Add((type, number, (int)n2, (int)n3, n5));
        orig(type, client, ignore, text, number, n2, n3, n4, n5, n6, n7);
    };
    void ConstructionTile(int x, int y, ushort type)
    {
        var tile = Terraria.Main.tile[x, y];
        tile.HasTile = true;
        tile.TileType = type;
    }
    for (int x = 19; x <= 85; x++) ConstructionTile(x, 105, TileID.Stone);
    void Stand(int x) => actor.position = new Vector2(x * 16, 105 * 16 - actor.height);
    Stand(36);
    long revisionBeforeCursorOrder = (long)Property(demo, "StopRevision")!;
    foreach (string obsolete in new[] { "在光标处放置木材", "自主制作四个木墙，允许在光标处放置工作台" })
        Check(Goal(obsolete, out string wandHint) is false && wandHint.Contains("施工魔杖") &&
            (long)Property(demo, "StopRevision")! == revisionBeforeCursorOrder,
            $"an obsolete cursor order points to the construction wand without taking over: {obsolete}");
    var redirected = New("TerrainRoute");
    Check(Call(redirected, "Advance", demo, actor, actor.Bottom + new Vector2(80, 0), 10f, 16f, false, false)?.ToString() == "Moving" &&
        (bool)Property(demo, "NavigationActive")!, "a ground route owns the old horizontal input");
    Check(Call(redirected, "Advance", demo, actor, actor.Bottom, 10f, 16f, false, false)?.ToString() == "Arrived" &&
        !(bool)Property(demo, "NavigationActive")!, "arrival at a changed goal releases the old route input");
    actor.itemAnimation = actor.itemTime = 0;
    for (int slot = 0; slot < 50; slot++) actor.inventory[slot] = new Item();
    actor.inventory[3] = new Item(ItemID.Wood) { stack = 5 };
    actor.inventory[4] = new Item(ItemID.CopperPickaxe);
    actor.inventory[5] = new Item(ItemID.WoodWall) { stack = 3 };
    actor.inventory[6] = new Item(ItemID.WoodenHammer);
    JsonElement Construction() => Pipe("status").GetProperty("state").GetProperty("construction");
    string BuildStatus() => Construction().GetProperty("status").GetString()!;
    void CompleteConstruction(string command, string expected = "succeeded")
    {
        for (int i = 0; i < 16 && Property(tasks, "CurrentGoalId") != null; i++) Step(34);
        if (BuildStatus() != expected)
            throw new InvalidOperationException($"{command}: {Construction()}, actor={actor.position}, {Player.tileRangeX}/{Player.tileRangeY}");
    }
    void Work(string command)
    {
        Order(command);
        CompleteConstruction(command);
    }
    bool Has(int x, int y, int type) => Terraria.Main.tile[x, y] is { HasTile: true } t && t.TileType == type;
    Order($"build place 39 104 {ItemID.Wood}");
    object? buildGoalId = Property(tasks, "CurrentGoalId");
    Pipe("host-heartbeat");
    Order("让模型向右走三秒");
    var buildPending = Poll();
    Check(Equals(Property(tasks, "CurrentGoalId"), buildGoalId) &&
        !Accepted(Pipe("/tpa approach", buildPending)) &&
        Accepted(Pipe("/tpa right 1", buildPending)), "construction yields only to a valid model action");
    Step(100);
    Check(BuildStatus() == "cancelled" && actor.inventory[3].stack == 5 && !Has(39, 104, TileID.WoodBlock),
        "cancelled construction cannot edit or debit after takeover");
    void CheckConstructionPresentation(string command, int heldType)
    {
        Order(command);
        Step(3);
        for (int i = 0; i < 10 && actor.HeldItem.type != heldType && Property(tasks, "CurrentGoalId") != null; i++) Step(3);
        using var state = new MemoryStream();
        using var writer = new BinaryWriter(state);
        Call(probe, "WriteState", writer);
        state.Position = 0;
        using var reader = new BinaryReader(state);
        var replica = New("MultiplayerProbe");
        Terraria.Main.player[actor.whoAmI] = new Player { whoAmI = actor.whoAmI };
        Terraria.Main.netMode = NetmodeID.MultiplayerClient;
        Terraria.Main.myPlayer = 0;
        try
        {
            Call(replica, "Receive", reader, 256);
            Player mirror = Terraria.Main.player[actor.whoAmI];
            Check(mirror.HeldItem.type == heldType && mirror.lastVisualizedSelectedItem.type == heldType &&
                mirror.itemAnimation > 0 && !mirror.controlUseItem && !actor.controlUseItem && actor.itemAnimation == 0,
                $"construction presents the selected item and native animation to the mirror without a second use: {command}");
            Item visualItem = mirror.lastVisualizedSelectedItem;
            mirror.itemLocation = Vector2.Zero;
            Terraria.Main.dedServ = false;
            mirror.ItemCheck_ApplyUseStyle(0, visualItem, new Rectangle(0, 0, visualItem.width, visualItem.height));
            Check(Vector2.Distance(mirror.itemLocation, mirror.Center) < 80,
                $"native client use style positions the construction item beside the mirror: {command}");
        }
        finally
        {
            Call(replica, "ClearMirror");
            Terraria.Main.player[actor.whoAmI] = actor;
            Terraria.Main.dedServ = true;
            Terraria.Main.netMode = NetmodeID.Server;
            Terraria.Main.myPlayer = 255;
        }
    }

    CheckConstructionPresentation("在 39 104 放置木材", ItemID.Wood);
    Check(!Has(39, 104, TileID.WoodBlock) && actor.inventory[3].stack == 5 &&
        !Construction().GetProperty("started").GetBoolean(),
        "seeing the held material does not claim the construction has committed");
    Order("停止");
    Step(60);
    Check(BuildStatus() == "cancelled" && !Has(39, 104, TileID.WoodBlock) && actor.inventory[3].stack == 5 &&
        (ValueTuple<int, int>)Property(tasks, "ConstructionAnimation")! == default,
        "stopping during the displayed swing clears the pose and prevents any later edit or debit");
    actor.direction = -1;
    CheckConstructionPresentation("在 39 104 放置木材", ItemID.Wood);
    CompleteConstruction("在 39 104 放置木材");
    Check(actor.direction == 1, "placing a block on the right turns an actor that was facing left");
    Check(Has(39, 104, TileID.WoodBlock) && actor.inventory[3].stack == 4 &&
        Construction().GetProperty("used").GetInt32() == 1 &&
        buildPackets.Contains((MessageID.TileSquare, 38, 103, 3, 0)) &&
        Goal("在 39 104 放置木材", out _) is false && actor.inventory[3].stack == 4,
        "native block placement consumes exactly one and duplicate placement cannot debit again");
    Check(Goal($"build place 38 104 {ItemID.StoneBlock}", out _) is false &&
        Goal($"build place 99999 104 {ItemID.Wood}", out _) is false,
        "construction rejects absent material and out-of-world coordinates");
    Stand(67);
    ConstructionTile(69, 104, TileID.Grass);
    ConstructionTile(71, 104, TileID.Grass);
    for (int x = 69; x <= 71; x++) ConstructionTile(x, 103, TileID.Stone);
    Order("在 70 104 放置木材");
    CompleteConstruction("sealed one-tile pocket", "failed");
    Check(!Has(70, 104, TileID.WoodBlock) && actor.inventory[3].stack == 4,
        "a fully sealed pocket remains unreachable and cannot debit material");
    for (int x = 69; x <= 71; x++)
    {
        Tile cap = Terraria.Main.tile[x, 103];
        cap.HasTile = false;
    }
    Work("在 70 104 放置木材");
    Check(Has(70, 104, TileID.WoodBlock) && actor.inventory[3].stack == 3,
        "a one-tile pocket with a clear opening above can be filled from the nearby floor");
    for (int x = 69; x <= 71; x++)
    {
        Tile pocket = Terraria.Main.tile[x, 104];
        pocket.HasTile = false;
    }
    actor.inventory[3].stack = 4;
    ConstructionTile(71, 103, TileID.TargetDummy);
    Check(Goal("在 70 103 放置木材", out string supportHint) is false && supportHint.Contains("相邻支撑") &&
        actor.inventory[3].stack == 4 && !Terraria.Main.tile[70, 103].HasTile,
        "a target dummy does not provide block support and the unsupported order is rejected before approach");
    Tile dummyTile = Terraria.Main.tile[71, 103];
    dummyTile.HasTile = false;
    Stand(36);
    CheckConstructionPresentation("拆除 39 104 的方块", ItemID.CopperPickaxe);
    CompleteConstruction("拆除 39 104 的方块");
    Check(!Terraria.Main.tile[39, 104].HasTile && actor.inventory[3].stack == 4 &&
        Construction().GetProperty("used").GetInt32() == 0 &&
        Construction().GetProperty("drops").EnumerateArray().Any(d => d.GetProperty("type").GetInt32() == ItemID.Wood &&
            d.GetProperty("count").GetInt32() == 1),
        "exact native pick removes the tile and observes its native wood drop without consuming material");
    actor.inventory[6].favorited = true;
    Work("在 39 104 放置背景墙木墙");
    Check(Terraria.Main.tile[39, 104].WallType == WallID.Wood && actor.inventory[5].stack == 2 &&
        Goal("拆除 39 104 的背景墙", out _) is false, "wall placement uses the background layer and removal requires a usable hammer");
    actor.inventory[6].favorited = false;
    CheckConstructionPresentation("拆除 39 104 的背景墙", ItemID.WoodenHammer);
    CompleteConstruction("拆除 39 104 的背景墙");
    Check(Terraria.Main.tile[39, 104].WallType == WallID.None && !Terraria.Main.tile[39, 104].HasTile,
        "native hammer removes the authorized background without changing foreground");

    void PlaceFurniture(int x, int itemType, int type, int bottom = 104)
    {
        actor.inventory[7] = new Item(itemType);
        var data = Terraria.ObjectData.TileObjectData.GetTileData(type, actor.inventory[7].placeStyle);
        int y = bottom - data.Height + 1 + data.Origin.Y;
        Work($"build place {x} {y} {itemType}");
        var top = Terraria.ObjectData.TileObjectData.TopLeft(x, y);
        Check(Enumerable.Range(0, data.Width).All(dx => Enumerable.Range(0, data.Height).All(dy => Has(top.X + dx, top.Y + dy, type))) &&
            actor.inventory[7].IsAir, $"native furniture {type} footprint confirmed with one item consumed");
    }
    Stand(44);
    actor.direction = 1;
    PlaceFurniture(41, ItemID.WorkBench, TileID.WorkBenches);
    Check(actor.direction == -1, "placing a workbench on the left turns an actor that was facing right");
    Stand(19);
    PlaceFurniture(22, ItemID.WoodenTable, TileID.Tables);
    Stand(23);
    PlaceFurniture(26, ItemID.Furnace, TileID.Furnaces);
    Stand(29);
    PlaceFurniture(32, ItemID.IronAnvil, TileID.Anvils);
    Stand(37);
    PlaceFurniture(35, ItemID.WoodPlatform, TileID.Platforms);
    PlaceFurniture(39, ItemID.Torch, TileID.Torches);
    Stand(46);
    PlaceFurniture(48, ItemID.WoodenChair, TileID.Chairs);
    Stand(52);
    PlaceFurniture(54, ItemID.Chest, TileID.Containers);
    var placedChestIndex = Construction().GetProperty("chestIndex").GetInt32();
    Chest placedChest = Terraria.Main.chest[placedChestIndex];
    Check(Chest.FindChest(placedChest.x, placedChest.y) == placedChestIndex && placedChest.item.All(i => i.IsAir) &&
        buildPackets.Contains((MessageID.ChestUpdates, 0, placedChest.x, placedChest.y + 1, placedChestIndex)),
        "native chest registers the correct slots and emits a placement packet with the same index");
    string RemoveChest = $"拆除 {placedChest.x} {placedChest.y} 的宝箱";
    placedChest.item[0] = new Item(ItemID.Wood);
    Check(Goal(RemoveChest, out _) is false && placedChest.item[0].type == ItemID.Wood, "construction refuses a nonempty chest");
    placedChest.item[0].TurnToAir();
    owner.chest = placedChestIndex;
    Check(Goal(RemoveChest, out _) is false, "construction refuses a chest open by a real player");
    owner.chest = -1;
    Work(RemoveChest);
    Check(Chest.FindChest(placedChest.x, placedChest.y) == -1 &&
        buildPackets.Contains((MessageID.ChestUpdates, 1, placedChest.x, placedChest.y, placedChestIndex)),
        "native empty chest removal clears its registry and emits the matching removal packet");

    Stand(61);
    ConstructionTile(64, 101, TileID.Stone);
    PlaceFurniture(64, ItemID.WoodenDoor, TileID.ClosedDoor);
    Work("打开 64 103 的门");
    Check(Has(64, 103, TileID.OpenDoor), "door executes native open state transition");
    Work("关闭 64 103 的门");
    Check(Has(64, 103, TileID.ClosedDoor), "door executes native close state transition");

    Vector2 actorAtDoor = new(64 * 16 - actor.width, 105 * 16 - actor.height);
    Vector2 ownerBeyondDoor = new(69 * 16, 105 * 16 - owner.height);
    owner.position = new Vector2(64 * 16 - owner.width, ownerBeyondDoor.Y);
    owner.controlRight = true;
    owner.doorHelper.Update(owner);
    Check(Has(64, 103, TileID.OpenDoor), "native player door helper opens the supported door from walking input");
    owner.controlRight = false;
    owner.position = ownerBeyondDoor;
    owner.doorHelper.Update(owner);
    Check(Has(64, 103, TileID.ClosedDoor) && autoDoorPackets.Any(packet => packet.Type == MessageID.PlayerControls),
        "the unadapted native helper closes after exit and sends local player controls");

    autoDoorPackets.Clear();
    actor.position = actorAtDoor;
    actor.velocity = owner.velocity = Vector2.Zero;
    Order("跟随我");
    Step();
    Check(actor.controlRight && !actor.controlJump && Has(64, 103, TileID.OpenDoor) &&
        Collision.TileCollision(actor.position, new Vector2(4, 0), actor.width, actor.height).X == 4,
        "server companion opens a closed door from the normal follow input without jumping");
    Order("停止");
    actor.position = new Vector2(64 * 16, actorAtDoor.Y);
    Step();
    Check(Has(64, 103, TileID.OpenDoor), "automatic closure waits while the companion occupies the doorway");
    actor.position = ownerBeyondDoor + new Vector2(32, 0);
    Step();
    Check(Has(64, 103, TileID.ClosedDoor), "the native server door closes after the companion leaves a clear doorway");
    Check(autoDoorPackets.Count(packet => packet is (MessageID.ToggleDoorState, 0, 64, _)) == 1 &&
        autoDoorPackets.Count(packet => packet is (MessageID.ToggleDoorState, 1, 64, _)) == 1 &&
        autoDoorPackets.All(packet => packet.Type != MessageID.PlayerControls),
        "server automatic doors broadcast their open and close states without a local player controls packet");

    Vector2 actorAtRightOfDoor = new(65 * 16, actorAtDoor.Y);
    Vector2 ownerLeftOfDoor = new(60 * 16, ownerBeyondDoor.Y);
    actor.position = actorAtRightOfDoor;
    owner.position = ownerLeftOfDoor;
    Order("跟随我");
    Step();
    Check(actor.controlLeft && !actor.controlJump && Has(64, 103, TileID.OpenDoor) &&
        Collision.TileCollision(actor.position, new Vector2(-4, 0), actor.width, actor.height).X == -4,
        "server companion also opens and can walk through the door from right to left");
    Order("停止");
    actor.position = ownerLeftOfDoor - new Vector2(32, 0);
    owner.position = new Vector2(64 * 16, ownerBeyondDoor.Y);
    Step();
    Check(Has(64, 103, TileID.OpenDoor), "automatic closure does not close a door occupied by a real player");
    owner.position = ownerBeyondDoor;
    Stand(61);
    Work("关闭 64 103 的门");

    ConstructionTile(65, 103, TileID.Stone);
    Order("打开 64 103 的门");
    Step(34);
    Check(BuildStatus() == "failed" && Has(64, 103, TileID.ClosedDoor) && Has(65, 103, TileID.Stone),
        "a blocked door preserves both the door and its obstruction");

    Stand(61);
    Order($"build place 73 104 {ItemID.Wood}");
    Step();
    for (int tick = 0; tick < 180 && TaskState().GetProperty("actor").GetProperty("route")
        .GetProperty("status").GetString() == "planning"; tick++) Step();
    Check(Property(tasks, "CurrentGoalId") != null && !Terraria.Main.tile[73, 104].HasTile && actor.controlRight,
        $"distant construction first produces normal movement input ({TaskState().GetProperty("actor").GetProperty("route")})");
    Order("停止");
    Stand(71);
    Step();
    Check(BuildStatus() == "cancelled" && !Terraria.Main.tile[73, 104].HasTile && actor.inventory[3].stack == 4,
        "cancelling while moving prevents a late world edit and material debit");
    Order($"build place 73 104 {ItemID.Wood}");
    ConstructionTile(73, 104, TileID.Stone);
    Step();
    Check(BuildStatus() == "failed" && Has(73, 104, TileID.Stone) && actor.inventory[3].stack == 4,
        "a foreground change after authorization cannot be overwritten or debited");
    Order($"build place 75 104 {ItemID.Wood}");
    Order("跟随我");
    Step();
    Check(BuildStatus() == "cancelled" && !Terraria.Main.tile[75, 104].HasTile && actor.inventory[3].stack == 4,
        "replacement by a follow order revokes the previous construction edit");

    actor.inventory[8] = new Item(ItemID.StoneBlock) { stack = 2 };
    actor.inventory[9] = new Item(ItemID.DirtBlock) { stack = 2 };
    Stand(77);
    Order($"build place 77 104 {ItemID.StoneBlock}");
    Step();
    Check(Property(tasks, "CurrentGoalId") != null && !Terraria.Main.tile[77, 104].HasTile &&
        actor.inventory[8].stack == 2 && (actor.controlLeft || actor.controlRight),
        "the worker moves clear of its own placement instead of placing inside its body");
    Stand(75);
    CompleteConstruction("placing the stored stone after stepping aside");
    Order($"build place 78 104 {ItemID.DirtBlock}");
    Stand(80); // Use the side where the newly placed stone does not block the sightline.
    Step();
    Check(Has(77, 104, TileID.Stone) && actor.inventory[8].stack == 1 && !Terraria.Main.tile[78, 104].HasTile,
        "a new construction order does not commit during its initial swing");
    CompleteConstruction("placing dirt after the stone edit");
    Check(Has(78, 104, TileID.Dirt) && actor.inventory[9].stack == 1,
        "stone and dirt use their own registered block types and one material per edit");

    Stand(80);
    Order("拆除 78 104 的方块");
    var unfinishedEdit = Property(tasks, "construction")!;
    unfinishedEdit.GetType().GetProperty("NextEdit", all)!.SetValue(unfinishedEdit, Terraria.Main.GameUpdateCount + 34);
    Order($"build place 82 104 {ItemID.DirtBlock}");
    Step();
    Check(Has(78, 104, TileID.Dirt) && !Has(82, 104, TileID.Dirt) && actor.inventory[9].stack == 1,
        "replacing an unfinished edit carries its native tool interval into the new order");
    Order("停止");

    // The standalone harness does not populate the native content sample dictionaries.
    foreach (int item in new[] {ItemID.Wood, ItemID.StoneBlock, ItemID.WoodenSword, ItemID.IronBroadsword})
    {
        ContentSamples.ItemsByType.TryAdd(item, new Item(item));
        ContentSamples.ItemPersistentIdsByNetIds.TryAdd(item, $"Fixture/{item}");
    }
    ContentSamples.ItemsByType.TryAdd(ItemID.WoodWall, new Item(ItemID.WoodWall));
    actor.inventory[5] = new Item(ItemID.WoodWall, 3);
    Check(Goal("批量施工 81 104 4 1 铺满木墙", out string missing13) is false && missing13.Contains("×1"),
        "batch checks missing wall quantity before takeover");
    Order("批量施工 81 104 3 1 铺满木墙");
    for (int i = 0; i < 6 && actor.inventory[5].stack == 3; i++) Step(35);
    Check(actor.inventory[5].stack == 2 && Terraria.Main.tile[81, 104].WallType == WallID.Wood &&
        Terraria.Main.tile[82, 104].WallType == WallID.None, "one committed batch action per tick");
    Order("停止施工");
    Step(90);
    Check(actor.inventory[5].stack == 2 && Terraria.Main.tile[82, 104].WallType == WallID.None &&
        Construction().GetProperty("used").GetInt32() == 1, "cancel retains completed wall and clears pending edits");
    Work("批量施工 81 104 3 1 铺满木墙");
    Check(actor.inventory[5].IsAir && Terraria.Main.tile[83, 104].WallType == WallID.Wood,
        "reissued batch skips already confirmed walls");
    Order("批量施工 49 104 30 1 拆除泥土");
    Order("停止");
    for (int x = 24; x <= 58; x++) ConstructionTile(x, 87, TileID.Stone);
    int NewBox(int x, string name, int type, int count)
    {
        int index = WorldGen.PlaceChest(x, 86);
        Terraria.Main.chest[index].name = name;
        Terraria.Main.chest[index].item[0] = new Item(type) { stack = count };
        return index;
    }
    Chest woodBox = Terraria.Main.chest[NewBox(34, "工料箱", ItemID.Wood, 2)];
    Chest stoneBox = Terraria.Main.chest[NewBox(40, "石料箱", ItemID.StoneBlock, 10)];
    actor.position = new Vector2(37 * 16, 87 * 16 - actor.height);
    actor.itemAnimation = actor.itemTime = 0;
    for (int i = 0; i < 50; i++) actor.inventory[i] = new Item();
    int Stock(int item) => actor.inventory.Take(50).Where(i => i.type == item).Sum(i => i.stack);
    JsonElement Auto() => Pipe("status").GetProperty("state").GetProperty("autonomousCraft");
    void DriveAuto(string command, string status = "succeeded")
    {
        Order(command);
        for (int i = 0; i < 80 && Property(tasks, "CurrentGoalId") != null; i++) Step(36);
        if (Auto().GetProperty("status").GetString() != status) throw new InvalidOperationException($"{command}: {Auto()}");
    }
    Order("附近有哪些宝箱");
    Check(Goal("记忆库存 木材", out var unseen) is true && !unseen.Contains("工料箱"),
        "discovery alone does not disclose or snapshot a new chest's contents");
    Order("看看工料箱里有什么");
    Step();
    var savedFacilities = new Terraria.ModLoader.IO.TagCompound();
    Call(profile, "SaveWorldData", savedFacilities);
    using var facilityBytes = new MemoryStream();
    Terraria.ModLoader.IO.TagIO.ToStream(savedFacilities, facilityBytes, false);
    facilityBytes.Position = 0;
    var facilityRoundTrip = Terraria.ModLoader.IO.TagIO.FromStream(facilityBytes, false);
    var worldGuid = Terraria.Main.ActiveWorldFileData.UniqueId;
    Terraria.Main.ActiveWorldFileData.UniqueId = Guid.NewGuid();
    Call(profile, "LoadWorldData", facilityRoundTrip);
    Check(Goal("记忆库存 木材", out var wrongWorld) is true && !wrongWorld.Contains("工料箱"),
        "a different world cannot load the facility and stock memory");
    Terraria.Main.ActiveWorldFileData.UniqueId = worldGuid;
    Call(profile, "ClearWorld");
    Call(profile, "LoadWorldData", facilityRoundTrip);
    Check(Goal("记忆库存 木材", out var restoredStock) is true && restoredStock.Contains("工料箱") && restoredStock.Contains("历史可取 2"),
        "profile tag round-trip restores legally observed historical stock");

    Check(WorldGen.PlaceObject(36, 86, TileID.WorkBenches, mute: true), "native fixture installs a known workbench");
    Check(Terraria.Main.recipe.Take(Recipe.numRecipes).Any(recipe => recipe.createItem.type == ItemID.WoodWall &&
        recipe.createItem.stack == 4 && recipe.requiredTile.Contains(TileID.WorkBenches) &&
        recipe.requiredItem.Any(item => item.type == ItemID.Wood && item.stack == 1)),
        "the installed workbench recipe spends one wood for a batch of four walls");
    actor.inventory[0] = new Item(ItemID.Wood);
    const string wallSupplyOrder = "批量施工 37 86 3 1 铺满木墙，取料 工料箱";
    Order(wallSupplyOrder);
    CompleteConstruction(wallSupplyOrder, "failed");
    string noCraftReply = (string)Call(tasks, "DescribeActivity")!;
    Check(noCraftReply.Contains("允许制作") && Stock(ItemID.Wood) == 1 && woodBox.item[0].stack == 2 &&
        Enumerable.Range(37, 3).All(x => Terraria.Main.tile[x, 86].WallType == WallID.None),
        $"a raw-material-only construction explains the missing craft permission without spending stock ({noCraftReply})");
    Work(wallSupplyOrder + "，允许制作");
    Check(Stock(ItemID.Wood) == 0 && Stock(ItemID.WoodWall) == 1 && woodBox.item[0].stack == 2 &&
        Enumerable.Range(37, 3).All(x => Terraria.Main.tile[x, 86].WallType == WallID.Wood),
        "the same authorized construction uses three walls from a whole native batch of four");
    foreach (Item item in actor.inventory.Take(50).Where(item => item.type == ItemID.WoodWall)) item.TurnToAir();
    DriveAuto("autocraft 24 1", "failed");
    Check(woodBox.item[0].stack == 2 && Stock(ItemID.Wood) == 0,
        "historical stock conveys no autonomous transfer permission");
    Order("授权从工料箱取最多两个木材");
    Order("授权从石料箱取最多两个石块");
    actor.inventory[0] = new Item(ItemID.Wood);
    woodBox.item[0].TurnToAir(); // Simulate a change made after the last legal view.
    DriveAuto($"autocraft {ItemID.WoodenArrow} 50", "failed");
    Check(Stock(ItemID.Wood) == 1 && stoneBox.item[0].stack == 10 &&
        Goal("记忆库存 木材", out var refreshed) is true && !refreshed.Contains("工料箱"),
        "a stale snapshot cannot debit a chest and a legal revisit refreshes its contents");
    woodBox.item[0] = new Item(ItemID.Wood);
    DriveAuto($"autocraft {ItemID.WoodenArrow} 50");
    Check(Stock(ItemID.WoodenArrow) == 50 && woodBox.item[0].IsAir && stoneBox.item[0].stack == 8 &&
        Stock(ItemID.Wood) == 0 && Stock(ItemID.StoneBlock) == 0,
        "stale stock is refreshed and two authorized chests plus own balance settle a multi-material batch");
    Check(Goal("共享授权", out var allowance) is true && allowance.Contains("工料箱") &&
        allowance.Contains("剩余额度 1") && allowance.Contains("石料箱") && allowance.Contains("剩余额度 0"),
        "shared allowances debit only successful takes");
    Order("撤销共享授权");
    Check(Goal("共享授权", out var revoked) is true && revoked.Contains("无共享"), "explicit revocation clears live grants");
    woodBox.item[0] = new Item(ItemID.BorealWood);
    actor.inventory[10] = new Item(ItemID.Wood);
    actor.inventory[11] = new Item(ItemID.StoneBlock) { stack = 2 };
    Order($"share take {woodBox.x} {woodBox.y} {ItemID.BorealWood} 1");
    DriveAuto($"autocraft {ItemID.WoodenArrow} 50");
    Check(Stock(ItemID.WoodenArrow) == 100 && Stock(ItemID.Wood) == 0 && Stock(ItemID.BorealWood) == 0 &&
        woodBox.item[0].IsAir, "one recipe-group demand can mix owned wood with a shared variant");
    Order("撤销共享授权");

    actor.position = new Vector2(52 * 16, 87 * 16 - actor.height);
    Check(WorldGen.PlaceObject(49, 86, TileID.Furnaces, mute: true) &&
        WorldGen.PlaceObject(54, 86, TileID.Anvils, mute: true), "native fixture installs furnace and anvil");
    actor.inventory[0] = new Item(ItemID.IronOre) { stack = 24 };
    DriveAuto($"autocraft {ItemID.IronBroadsword} 1 equip");
    Check(Stock(ItemID.IronOre) == 0 && Stock(ItemID.IronBar) == 0 &&
        actor.HeldItem.type == ItemID.IronBroadsword && Auto().GetProperty("completed").GetArrayLength() == 2,
        "recursive plan smelts native intermediate bars and equips the actual final sword");

    for (int x = 105; x <= 120; x++) ConstructionTile(x, 95, TileID.Stone);
    actor.position = new Vector2(112 * 16, 95 * 16 - actor.height);
    actor.inventory[0] = new Item(ItemID.Wood) { stack = 11 };
    DriveAuto("自主制作四个木墙，允许在 115 94 放置工作台");
    Check(Has(115, 94, TileID.WorkBenches) && Has(116, 94, TileID.WorkBenches) &&
        Stock(ItemID.WoodWall) == 4 && Stock(ItemID.WorkBench) == 0 && Stock(ItemID.Wood) == 0,
        "authorized deployment crafts and installs a native bench, then uses actual adjacency");

    for (int i = 0; i < 50; i++) actor.inventory[i] = new Item();
    DriveAuto($"autocraft {ItemID.Wood} 1", "failed");
    Check(Auto().GetProperty("completed").GetArrayLength() == 0 && Stock(ItemID.Wood) == 0,
        "reversible recipes cannot make wood from cyclic empty inputs");

    woodBox.item[0] = new Item(ItemID.Wood) { stack = 7 };
    actor.position = new Vector2(37 * 16, 87 * 16 - actor.height);
    Order("附近有哪些宝箱");
    Order("授权从工料箱取最多七个木材");
    Order("自主制作一把木剑");
    Step();
    Order("撤销共享授权");
    Step(50);
    Check(Auto().GetProperty("status").GetString() == "cancelled" && woodBox.item[0].stack == 7 && Stock(ItemID.Wood) == 0,
        "revocation during an autonomous visit prevents all old transfers");

    actor.position = workPosition;
    actor.inventory[0] = new Item(ItemID.CopperAxe);
    actor.inventory[1] = new Item(ItemID.Wood) { stack = 3 };
    for (int y = 36; y <= 40; y++) ConstructionTile(29, y, TileID.Trees);
    ConstructionTile(29, 41, TileID.Grass);
    bench.HasTile = true;
    Order("自主制作一把木剑并装备");
    object? autoGoalId = Property(tasks, "CurrentGoalId");
    Pipe("host-heartbeat");
    Order("让模型向右走三秒");
    var autoPending = Poll();
    Check(Equals(Property(tasks, "CurrentGoalId"), autoGoalId) && Accepted(Pipe("goal-ack", autoPending, "accepted")),
        "autonomous crafting retains the goal through model acknowledgment");
    Step();
    Step();
    var autoHarvest = tasks.GetType().GetField("woodCollection", all)!.GetValue(tasks)!;
    var autoRequest = JsonSerializer.SerializeToElement(Property(autoHarvest, "Outcome"));
    var childHarvest = JsonSerializer.SerializeToElement(Call(autoHarvest, "Snapshot"));
    Check(childHarvest.GetProperty("parentTaskId").GetString() == (string?)Property(tasks, "CurrentGoalId") &&
        childHarvest.GetProperty("deadlineTick").GetUInt64() <= Auto().GetProperty("deadline").GetUInt64() &&
        autoRequest.GetProperty("id").GetString() != childHarvest.GetProperty("parentTaskId").GetString(),
        "a harvest subtask has its own identity and a deadline bounded by its actual parent");
    Check(autoRequest.GetProperty("requested").GetInt32() == 4, "autonomous material preparation starts a bounded native wood subtask");
    var autoDrop = new Item(ItemID.Wood) { stack = 4, active = true };
    Terraria.Main.item[dropIndex] = autoDrop;
    Call(tasks, "ObserveWoodDrop", autoDrop, (Point)autoHarvest.GetType().GetField("tree", all)!.GetValue(autoHarvest)!);
    Call(actor, "PickupItem", actor.whoAmI, dropIndex, autoDrop);
    Terraria.Main.item[dropIndex] = new Item();
    for (int i = 0; i < 12 && Property(tasks, "CurrentGoalId") != null; i++) Step(36);
    Check(Auto().GetProperty("status").GetString() == "succeeded" && Stock(ItemID.Wood) == 0 &&
        actor.HeldItem.type == ItemID.WoodenSword && Auto().GetProperty("completed").GetArrayLength() == 2,
        "actual native pickup settles the wood subtask before the parent crafts and equips");
    Order("停止");
    Check(!Accepted(Pipe("/tpa right 1", autoPending)), "player stop invalidates a model waiting across local completion");

    actor.inventory[1] = new Item(ItemID.Wood) { stack = 7 };
    int previousSwords = Swords();
    long revisionBeforeQuestion = (long)Property(demo, "StopRevision")!;
    Order("木剑怎么做？");
    Check(Goal("制作木剑？", out _) is false && Goal("让模型制作木剑?", out _) is false &&
        Swords() == previousSwords && Stock(ItemID.Wood) == 7 &&
        (long)Property(demo, "StopRevision")! == revisionBeforeQuestion,
        "plain and delegated crafting questions leave inventory and task authority unchanged");

    actor.position = new Vector2(24 * 16, 41 * 16 - actor.height);
    actor.statLife = 5;
    actor.inventory[0] = new Item(ItemID.WoodenSword);
    actor.selectedItem = 0;
    Terraria.Main.npc[1] = threat;
    threat.active = true;
    threat.position = new Vector2(actor.position.X + 28, actor.position.Y + 12);
    threat.velocity = new Vector2(-3, 0);
    Order("在 22 40 放置木材");
    Step();
    var suspendedBuild = TaskState().GetProperty("worldWork");
    Check(Activity().Contains("暂停") && !Has(22, 40, TileID.WoodBlock) &&
        Stock(ItemID.Wood) == 7 && actor.controlUseItem && actor.HeldItem.type == ItemID.WoodenSword,
        "construction yields to imminent defense before touching the world or materials");
    Check(suspendedBuild.GetProperty("status").GetString() == "paused" &&
        suspendedBuild.GetProperty("reasonCode").GetString() == "hostile",
        "shared task status identifies a paused construction and its interruption cause");
    threat.active = false;
    Step(89);
    Check(!Has(22, 40, TileID.WoodBlock), "construction waits for the safe window");
    threat.active = true;
    Step();
    var secondDanger = TaskState().GetProperty("worldWork");
    Check(secondDanger.GetProperty("deadlineTick").GetUInt64() == suspendedBuild.GetProperty("deadlineTick").GetUInt64() &&
        secondDanger.GetProperty("safeAfterTick").GetUInt64() > suspendedBuild.GetProperty("safeAfterTick").GetUInt64(),
        "repeated danger restarts the safe window without extending the standalone work deadline");
    threat.active = false;
    Step(89);
    Check(!Has(22, 40, TileID.WoodBlock), "the second danger cannot leave the old resume time valid");
    Step();
    Check(!Has(22, 40, TileID.WoodBlock), "construction starts a fresh swing before editing when the safe window ends");
    CompleteConstruction("construction after the safe window");
    Check(Has(22, 40, TileID.WoodBlock) && Stock(ItemID.Wood) == 6 && BuildStatus() == "succeeded",
        "construction resumes the same edit once after the safe window");
    var buildTerminal = TaskState().GetProperty("lastWorldWork");
    Order("停止");
    Check(Has(22, 40, TileID.WoodBlock) && Stock(ItemID.Wood) == 6 &&
        buildTerminal.GetProperty("id").GetString() == suspendedBuild.GetProperty("id").GetString() &&
        TaskState().GetProperty("lastWorldWork").GetProperty("reasonCode").GetString() == "edit_confirmed",
        "stopping after the commit preserves the tile, material cost and terminal result");

    actor.position = new Vector2(37 * 16, 87 * 16 - actor.height);
    Order("附近有哪些宝箱");
    Order("授权从工料箱取最多七个木材");
    Order("授权从石料箱取最多两个石块");
    woodBox.item[0].TurnToAir();
    int oldX = woodBox.x, oldY = woodBox.y;
    WorldGen.KillTile(oldX, oldY);
    Check(Chest.FindChest(oldX, oldY) == -1, "old shared chest is removed by the game");
    Chest rebuiltBox = Terraria.Main.chest[NewBox(oldX, "重建箱", ItemID.Wood, 9)];
    Order("附近有哪些宝箱");
    Check(Goal($"share refresh {rebuiltBox.x} {rebuiltBox.y}", out _) is false &&
        Goal("授权从重建箱取最多七个木材", out var newGrant) is true && newGrant.Contains("已授权") &&
        Goal("共享授权", out var remainingGrants) is true && remainingGrants.Contains("石料箱"),
        "replacement chest needs and can receive its own grant without revoking other chests");

    for (int i = 0; i < 50; i++) actor.inventory[i] = new Item();
    actor.position = new Vector2(38 * 16, 87 * 16 - actor.height);
    Order("自主制作一把木剑");
    Step();
    Check(Auto().GetProperty("activity").GetString()!.Contains("复查共享箱"), "shared chest visit starts before danger");
    threat.active = true;
    threat.velocity = Vector2.Zero;
    threat.position = new Vector2(actor.position.X + 10, actor.position.Y + 4);
    Step();
    Step(1200);
    Check(Activity().Contains("暂停") && rebuiltBox.item[0].stack == 9, "paused shared visit makes no transfer");
    threat.active = false;
    Step(90);
    for (int i = 0; i < 12 && Property(tasks, "CurrentGoalId") != null; i++) Step(36);
    Check(Auto().GetProperty("status").GetString() == "succeeded" && rebuiltBox.item[0].stack == 2 &&
        Swords() == 1 && Stock(ItemID.Wood) == 0, "shared visit keeps its time budget through danger and settles once");
    Check(Goal("授权从重建箱取最多七个木材", out var repeatedGrant) is true && repeatedGrant.Contains("剩余额度 0"),
        "retries of a grant for the same live chest do not refill a spent allowance");

    actor.inventory[4] = new Item(ItemID.Wood) { stack = 2 };
    threat.active = true;
    Order("把两个木材存回重建箱");
    Step();
    Check(Activity().Contains("暂停") && rebuiltBox.item[0].stack == 2 && Stock(ItemID.Wood) == 2,
        "standalone chest transfer also yields before editing inventory");
    Order("停止");
    threat.active = false;
    Step(100);
    Check(rebuiltBox.item[0].stack == 2 && Stock(ItemID.Wood) == 2,
        "stop revokes a paused chest transfer before the safe window");
    Check(TaskState().GetProperty("lastWorldWork").GetProperty("status").GetString() == "cancelled",
        "stopping paused chest work records one terminal result");

    threat.active = true;
    Order("把一个木材存回重建箱");
    Step();
    Step(1200);
    var timedOutChest = TaskState().GetProperty("lastWorldWork");
    threat.active = false;
    Step(90);
    Check(timedOutChest.GetProperty("reasonCode").GetString() == "deadline" &&
        TaskState().GetProperty("worldWork").ValueKind == JsonValueKind.Null &&
        rebuiltBox.item[0].stack == 2 && Stock(ItemID.Wood) == 2,
        "standalone chest work expires even under continuous danger and cannot resume later");
    Order("把两个木材存回重建箱");
    actor.dead = true;
    Step();
    actor.dead = false;
    Step(90);
    Check(TaskState().GetProperty("lastWorldWork").GetProperty("reasonCode").GetString() == "actor_dead" &&
        rebuiltBox.item[0].stack == 2 && Stock(ItemID.Wood) == 2 && !actor.controlUseItem,
        "death releases the world order before it can edit either inventory");

    Order("撤销共享授权");
    Order("授权从重建箱取最多两个木材");
    actor.inventory[4].stack = 5;
    owner.chest = Chest.FindChest(rebuiltBox.x, rebuiltBox.y);
    DriveAuto("自主制作一把木剑", "failed");
    Check(Auto().GetProperty("reason").GetString()!.Contains("真人正在操作该宝箱") &&
        rebuiltBox.item[0].stack == 2 && Stock(ItemID.Wood) == 5 && Swords() == 1,
        "a failed shared visit preserves its reason and commits no additional craft");
    owner.chest = -1;

    Order("撤销共享授权");
    // Batch 11A. Use the same server goal, clock, storage objects and recipe table.
    actor.position = new Vector2(37 * 16, 87 * 16 - actor.height);
    for (int i = 0; i < 50; i++) actor.inventory[i] = new Item();
    foreach (var box in new[] { rebuiltBox, stoneBox })
        for (int i = 0; i < box.item.Length; i++) box.item[i] = new Item();
    JsonElement WarehouseResult() => TaskState().GetProperty("lastWorldWork");
    JsonElement SortWarehouse(string command, string expected = "succeeded")
    {
        Order(command);
        for (int k = 0; k < 140 && Property(tasks, "CurrentGoalId") != null; k++) Step(30);
        var result = WarehouseResult();
        if (Property(tasks, "CurrentGoalId") != null || result.GetProperty("status").GetString() != expected)
            throw new Exception($"{command}: {result} / {Activity()}");
        return result.GetProperty("evidence");
    }
    const string sort = "整理仓库 区域 33 84 10 4";
    rebuiltBox.item[1] = new Item(ItemID.Wood, 7);
    rebuiltBox.item[3] = new Item(ItemID.StoneBlock, 3);
    rebuiltBox.item[4] = new Item(ItemID.WoodenSword) { prefix = PrefixID.Legendary };
    stoneBox.item[2] = new Item(ItemID.Wood, 5);
    stoneBox.item[3] = new Item(ItemID.IronBroadsword);
    stoneBox.item[6] = new Item(ItemID.WoodenSword);
    stoneBox.item[9] = new Item(ItemID.Wood, 2) { favorited = true };
    Check(Goal(sort + "？", out _) is false && Goal(sort + " 允许仓库取料", out _) is false,
        "warehouse questions and unscoped spending do not grant write access");
    Order(sort);
    for (int k = 0; k < 6 && actor.inventory[49].IsAir; k++) Step();
    Check(!actor.inventory[49].IsAir && Goal("仓库进度", out var progress) is true && progress.Contains("已查"),
        "warehouse uses a real backpack slot and exposes progress");
    Order("停止");
    Step();
    Check(WarehouseResult().GetProperty("status").GetString() == "cancelled" &&
        WarehouseResult().GetProperty("description").GetString()!.Contains("第 50 格") && !actor.inventory[49].IsAir,
        "cancelling between chests preserves and reports the actual load");
    var cargoBox = actor.inventory[49].type == ItemID.Wood ? stoneBox : rebuiltBox;
    (cargoBox.item[12], actor.inventory[49]) = (actor.inventory[49], cargoBox.item[12]);
    var sorted = SortWarehouse(sort);
    Check(sorted.GetProperty("moved").GetInt32() == 2 && rebuiltBox.item.Any(i => i.type == ItemID.Wood && i.stack == 12) &&
        stoneBox.item.Count(i => i.type == ItemID.WoodenSword) == 2 && stoneBox.item.Any(i => i.prefix == PrefixID.Legendary) &&
        stoneBox.item[9].favorited && stoneBox.item[9].stack == 2 && actor.inventory[49].IsAir,
        "mixed chests consolidate compatible stacks, preserve prefixes and leave protected items in place");
    Check(rebuiltBox.name == "建筑材料" && buildPackets.Any(p => p.Type == MessageID.ChestName && p.X == rebuiltBox.x) &&
        Goal("记忆库存 木材", out var remembered) is true && remembered.Contains("历史可取 12"),
        "warehouse updates native name, outgoing packet and stock memory");
    var repeated = SortWarehouse(sort);
    Check(repeated.GetProperty("moved").GetInt32() == 0 && repeated.GetProperty("renamed").GetInt32() == 0,
        "second pass requires no transport or rename");
    Order(sort);
    owner.chest = Chest.FindChest(rebuiltBox.x, rebuiltBox.y);
    Step();
    owner.chest = -1;
    Check(WarehouseResult().GetProperty("description").GetString()!.Contains("真人") && Stock(ItemID.Wood) == 0,
        "a player opening an accepted chest prevents the visit");

    actor.inventory[1] = new Item(ItemID.Wood, 4) { material = true };
    actor.inventory[2] = new Item(ItemID.Wood, 2) { material = true, favorited = true };
    Check(SortWarehouse(sort + " 存入材料").GetProperty("deposited").GetInt32() == 1 &&
        actor.inventory[1].IsAir && actor.inventory[2].stack == 2 && rebuiltBox.item.Any(i => i.type == ItemID.Wood && i.stack == 16),
        "explicit material deposit uses compatible storage and keeps favorites");

    for (int i = 0; i < rebuiltBox.item.Length; i++) rebuiltBox.item[i] = new Item();
    for (int i = 0; i < stoneBox.item.Length - 1; i++) stoneBox.item[i] = new Item(ItemID.Wood) { favorited = true };
    stoneBox.item[^1] = new Item();
    for (int i = 0; i < 3; i++) rebuiltBox.item[i] = new Item(ItemID.CopperPickaxe);
    rebuiltBox.item[3] = new Item(ItemID.WoodenSword);
    rebuiltBox.item[4] = new Item(ItemID.WoodenBow);
    var compact = SortWarehouse(sort);
    Check(compact.GetProperty("moved").GetInt32() == 0 &&
        rebuiltBox.item.Count(item => item.type is ItemID.WoodenSword or ItemID.WoodenBow) == 2 &&
        stoneBox.item.Take(stoneBox.item.Length - 1).All(item => item.type == ItemID.Wood && item.favorited && item.stack == 1) &&
        stoneBox.item[^1].IsAir,
        $"a one-slot secondary box does not split a category that fits together in the current box ({compact})");

    for (int i = 0; i < 49; i++) actor.inventory[i] = new Item(ItemID.WoodenSword);
    for (int i = 0; i < rebuiltBox.item.Length; i++)
    {
        rebuiltBox.item[i] = new Item(i == 0 ? ItemID.WoodenSword : ItemID.CopperPickaxe);
        stoneBox.item[i] = new Item(i == 0 ? ItemID.CopperPickaxe : ItemID.WoodenSword);
    }
    Check(SortWarehouse(sort).GetProperty("moved").GetInt32() == 2 && actor.inventory[49].IsAir &&
        rebuiltBox.item.All(i => i.type == ItemID.CopperPickaxe) && stoneBox.item.All(i => i.type == ItemID.WoodenSword),
        "two full containers exchange through a single available backpack slot");
    for (int i = 0; i < 50; i++) actor.inventory[i] = new Item();

    Item MarkedWood(int mark)
    {
        var modItem = new WarehouseSample { Mark = mark };
        typeof(Terraria.ModLoader.ModType).GetField("<Mod>k__BackingField", all)!.SetValue(modItem, new WarehouseSampleMod());
        var wood = new Item(ItemID.Wood, 3);
        typeof(Item).GetProperty("ModItem", all)!.SetValue(wood, modItem);
        return wood;
    }
    Item[] marked = [MarkedWood(1)], otherMark = [MarkedWood(2)];
    Check(transfer.Invoke(null, [marked, 1, otherMark, 1, ItemID.Wood, 3, (Func<bool>)(() => true)]) is string &&
        marked[0].stack == 3 && otherMark[0].stack == 3,
        "identical type and prefix with distinct serialized ModItem data cannot merge");

    for (int i = 0; i < rebuiltBox.item.Length; i++) rebuiltBox.item[i] = new Item();
    for (int i = 0; i < 8; i++)
    {
        rebuiltBox.item[i] = new Item(ItemID.WoodenSword);
        rebuiltBox.item[i + 8] = new Item(ItemID.CopperPickaxe);
    }
    actor.position = new Vector2(36 * 16, 87 * 16 - actor.height);
    const string grow = "整理仓库 区域 31 84 5 4 扩容";
    SortWarehouse("整理仓库 区域 34 85 2 2 扩容", "partial");
    Check(WarehouseResult().GetProperty("description").GetString()!.Contains("位置"), "no space is reported without spending");
    SortWarehouse(grow, "partial");
    Check(WarehouseResult().GetProperty("description").GetString()!.Contains("缺少"), "no materials produces a partial result");
    rebuiltBox.item[20] = new Item(ItemID.Wood, 8);
    actor.inventory[0] = new Item(ItemID.IronBar, 2);
    var grown = SortWarehouse(grow + " 允许仓库取料");
    Check(grown.GetProperty("built").GetInt32() == 1 && grown.GetProperty("made").GetInt32() == 1 &&
        Stock(ItemID.IronBar) == 0 && Stock(ItemID.Wood) == 0 && Stock(ItemID.Chest) == 0 &&
        rebuiltBox.item.Count(i => !i.IsAir) == 8 && Terraria.Main.chest.Any(b => b != null && b.x < 34 && b.y == 85 &&
            b.item.Count(i => !i.IsAir) == 8 && b.name != rebuiltBox.name),
        "real chest recipe consumes authorized wood and own bars, registers, names and uses the new container");
    Check(SortWarehouse(grow).GetProperty("built").GetInt32() == 0, "stable warehouse does not expand again");
    // 11B uses the live recipe table and real game objects. The synthetic recipes
    // below occupy unused registry slots only for this isolated fixture.
    void BatchChecks()
    {
        void EmptyPack()
        {
            for (int i = 0; i < 50; i++) actor.inventory[i] = new Item();
        }
        JsonElement Batch(string command, string status = "succeeded")
        {
            Order(command);
            for (int tick = 0; tick < 180 && Property(tasks, "CurrentGoalId") != null; tick++) Step(12);
            var work = WarehouseResult();
            if (Property(tasks, "CurrentGoalId") != null || work.GetProperty("status").GetString() != status)
                throw new Exception($"{command} {Activity()} {work.GetProperty("description").GetString()} {work.GetProperty("status")}");
            return work.GetProperty("evidence");
        }
        (JsonElement Evidence, List<string> Replies, List<string> Speech) CaptureBatch(string command, string status = "succeeded")
        {
            var socket = new RecordingSocket();
            var remote = Netplay.Clients[owner.whoAmI];
            var before = remote.Socket;
            var ambientType = asm.GetType("TerrariaPlayerAgent.Common.AmbientReactions")!;
            var ambient = typeof(Terraria.ModLoader.ModContent).GetMethods().Single(method =>
                method.Name == "GetInstance" && method.IsGenericMethodDefinition)
                .MakeGenericMethod(ambientType).Invoke(null, null)!;
            Call(ambient, "OnWorldUnload");
            remote.Socket = socket;
            Field(probe, "controllerSocket", socket);
            try
            {
                JsonElement evidence = Batch(command, status);
                var replies = new List<string>();
                var speech = new List<string>();
                foreach (byte[] packet in socket.Packets)
                {
                    if (packet.Length < 5 || packet[2] != 250 || packet[3] != 1) continue;
                    using var reader = new BinaryReader(new MemoryStream(packet));
                    reader.BaseStream.Position = 4;
                    switch (reader.ReadByte())
                    {
                        case 3: replies.Add(reader.ReadString()); break;
                        case 8:
                            reader.ReadByte(); // channel
                            reader.ReadByte(); // presentation flags
                            speech.Add(reader.ReadString());
                            break;
                    }
                }
                return (evidence, replies, speech);
            }
            finally
            {
                remote.Socket = before;
                Field(probe, "controllerSocket", before);
            }
        }
        int originalCount = Recipe.numRecipes;
        var saved = Terraria.Main.recipe.Skip(originalCount).Take(24).ToArray();
        Recipe Register(Item result, params Item[] ingredients)
        {
            var recipe = (Recipe)Activator.CreateInstance(typeof(Recipe), all, null, new object?[] { null }, null)!;
            recipe.createItem = result;
            recipe.requiredItem.AddRange(ingredients);
            Terraria.Main.recipe[Recipe.numRecipes++] = recipe;
            return recipe;
        }
        EmptyPack();
        actor.position = new Vector2(36 * 16, 87 * 16 - actor.height);
        var outbox = Terraria.Main.chest.Single(b => b != null && b.x < 34 && b.y == 85);
        foreach (var b in new[] { rebuiltBox, stoneBox, outbox })
            for (int slot = 0; slot < b.item.Length; slot++) b.item[slot] = new Item();
        rebuiltBox.name = "原木箱";
        stoneBox.name = "备用箱";
        outbox.name = "交付箱";
        rebuiltBox.item[0] = new Item(ItemID.Wood, 7);
        stoneBox.item[0] = new Item(ItemID.Wood, 10);
        var delivery = CaptureBatch("批量制作 木剑、木弓，取料 原木箱、备用箱，存入 交付箱");
        var receipt = delivery.Evidence;
        Check(receipt.GetProperty("made").GetInt32() == 2 && receipt.GetProperty("deposited").GetInt32() == 2 &&
            rebuiltBox.item[0].stack + stoneBox.item[0].stack == 0 && outbox.item.Any(i => i.type == ItemID.WoodenSword) &&
            outbox.item.Any(i => i.type == ItemID.WoodenBow), "two authorized sources supply a batch and exact equipment reaches its destination");
        string deliveredSword = Lang.GetItemNameValue(ItemID.WoodenSword) + "×1";
        string deliveredBow = Lang.GetItemNameValue(ItemID.WoodenBow) + "×1";
        bool Details(string text) => text.Contains("交付箱") && text.Contains(deliveredSword) && text.Contains(deliveredBow);
        Check(delivery.Speech.Count == 1 && Details(delivery.Speech[0]) && delivery.Replies.Any(Details),
            $"the completed batch tells the player what reached the named box (speech={string.Join("|", delivery.Speech)})");
        var boxDelivery = receipt.GetProperty("boxDelivery");
        Check(boxDelivery.GetProperty("Name").GetString() == outbox.name && boxDelivery.GetProperty("x").GetInt32() == outbox.x &&
            boxDelivery.GetProperty("y").GetInt32() == outbox.y && boxDelivery.GetProperty("items").EnumerateArray()
                .Select(item => (item.GetProperty("itemType").GetInt32(), item.GetProperty("quantity").GetInt32()))
                .SequenceEqual(new[] { ((int)ItemID.WoodenSword, 1), ((int)ItemID.WoodenBow, 1) }),
            "the named delivery receipt records the actual box coordinates and both committed quantities");
        actor.inventory[0] = new Item(ItemID.Wood, 10);
        var partial = Batch("批量制作 木剑、木剑", "partial");
        Check(partial.GetProperty("made").GetInt32() == 1 && Stock(ItemID.WoodenSword) == 1 && Stock(ItemID.Wood) == 3,
            "a partial order cannot promise the same ten wood to two swords");
        EmptyPack();
        actor.inventory[0] = new Item(ItemID.Wood, 14);
        Order("批量制作 木剑、木剑");
        for (int k = 0; k < 6 && Stock(ItemID.WoodenSword) == 0; k++) Step();
        Order("停止");
        Step(60);
        Check(Stock(ItemID.WoodenSword) == 1 && Stock(ItemID.Wood) == 7 &&
            WarehouseResult().GetProperty("status").GetString() == "cancelled", "stop keeps the first output and cancels all remaining debits");

        EmptyPack();
        var oldPosition = owner.position;
        owner.position = actor.position;
        int held = owner.inventory[0].stack;
        actor.inventory[0] = new Item(ItemID.Wood, 7);
        int ground = Terraria.Main.item.Count(i => i.active && i.type == ItemID.WoodenSword);
        var handoff = Batch("帮我制作一把木剑，交给我", "partial");
        Check(handoff.GetProperty("dropped").GetInt32() == 1 && Stock(ItemID.WoodenSword) == 0 &&
            Terraria.Main.item.Count(i => i.active && i.type == ItemID.WoodenSword) == ground + 1 &&
            owner.inventory[0].stack == held, "recipient handoff confirms a physical drop without writing human inventory");
        owner.position = oldPosition;
        EmptyPack();
        for (int slot = 0; slot < 50; slot++) actor.inventory[slot] = new Item(ItemID.Wood, 8);
        Batch("批量制作 木剑", "failed");
        Check(Stock(ItemID.Wood) == 400, "a full backpack cannot lose a partial ingredient stack");
        EmptyPack();

        actor.inventory[0] = new Item(ItemID.Wood, 100);
        Batch("帮我制作一套木甲");
        Check(Stock(ItemID.WoodHelmet) == 1 && Stock(ItemID.WoodBreastplate) == 1 && Stock(ItemID.WoodGreaves) == 1,
            "unique armor family expands to three actual registered recipes");
        EmptyPack();
        // Real Night's Edge chain, including the volcanic sword precursor.
        Check(WorldGen.PlaceObject(38, 86, TileID.Anvils, mute: true), "install native anvil adjacent to the workbench");
        ConstructionTile(36, 84, TileID.DemonAltar);
        actor.inventory[0] = new Item(ItemID.Muramasa);
        actor.inventory[1] = new Item(ItemID.LightsBane);
        actor.inventory[2] = new Item(ItemID.BladeofGrass);
        actor.inventory[3] = new Item(ItemID.HellstoneBar, 20);
        Batch("批量制作 永夜刃，只用备料", "failed");
        Check(Stock(ItemID.HellstoneBar) == 20 && Stock(ItemID.FieryGreatsword) == 0,
            "prepared-only order cannot spend ingots on missing prerequisites");
        Batch("批量制作 永夜刃");
        Check(Stock(ItemID.NightsEdge) == 1 && Stock(ItemID.HellstoneBar) == 0 && Stock(ItemID.FieryGreatsword) == 0,
            "registered Night's Edge consumes a real crafted prerequisite and three available swords");

        EmptyPack();
        Item sample = new(ItemID.SlimeStaff);
        var custom = new WarehouseSample();
        typeof(Terraria.ModLoader.ModType).GetField("<Mod>k__BackingField", all)!.SetValue(custom, new WarehouseSampleMod());
        typeof(Item).GetProperty("ModItem", all)!.SetValue(sample, custom);
        var special = Register(sample, new Item(ItemID.Wood, 5));
        special.AddOnCraftCallback(WarehouseSample.Crafted).AddConsumeIngredientCallback(WarehouseSample.Consume);
        special.requiredTile.AddRange([TileID.WorkBenches, TileID.Anvils]);
        special.Conditions.Add(Condition.Hardmode);
        bool wasHard = Terraria.Main.hardMode;
        Terraria.Main.hardMode = false;
        actor.inventory[0] = new Item(ItemID.Wood, 5);
        string request = $"craft-list #{ItemID.SlimeStaff}*1";
        Batch(request, "failed");
        Check(Stock(ItemID.Wood) == 5 && WarehouseResult().GetProperty("description").GetString()!.Contains("条件"),
            "world condition refuses the registered recipe before ingredient hooks");
        Terraria.Main.hardMode = true;
        special.Conditions.Add(Condition.NearWater);
        Batch(request, "failed");
        Check(Stock(ItemID.Wood) == 5, "dry server actor cannot borrow another player's liquid adjacency");
        ConstructionTile(35, 84, TileID.Sinks);
        Batch(request);
        Check(actor.inventory.Any(i => i.type == ItemID.SlimeStaff && i.ModItem is WarehouseSample { Mark: 91 } &&
            i.value == 4321) && custom.Mark == 0 && Stock(ItemID.Wood) == 2,
            "two stations and sink permit a cloned ModItem with native consume, craft and OnCreated hooks");
        Terraria.Main.hardMode = wasHard;
        special.Conditions.Clear();
        special.Conditions.Add(new Condition("Fixture.LocalOnly", () => Terraria.Main.LocalPlayer.active));
        Batch(request, "failed");
        Check(WarehouseResult().GetProperty("description").GetString()!.Contains("unsupported_condition"),
            "unknown LocalPlayer condition is not invoked");
        special.Conditions.Clear();
        special.AddOnCraftCallback(WarehouseSample.External);
        Batch(request, "failed");
        Check(WarehouseSample.Calls == 0 && WarehouseResult().GetProperty("description").GetString()!.Contains("unsupported_recipe_hook"),
            "an external writing callback is rejected before any side effect");

        EmptyPack();
        var existing = Terraria.Main.recipe.Take(Recipe.numRecipes).Select(r => r.createItem.type).ToHashSet();
        var ids = Enumerable.Range(1, 500).Where(i => !existing.Contains(i) && i != ItemID.Wood &&
            new Item(i) is { maxStack: >= 3, healLife: 0, healMana: 0, buffType: 0 }).Take(9).ToArray();
        for (int i = 0; i < ids.Length; i++)
            Register(new Item(ids[i], i == 0 ? 3 : 1), new Item(i == 0 ? ItemID.Wood : ids[i - 1]));
        rebuiltBox.item[0] = new Item(ItemID.Wood, 1);
        var deep = Batch($"批量制作 #{ids[^1]}，取料 原木箱，余料归还");
        Check(Stock(ids[^1]) == 1 && deep.GetProperty("returned").GetInt32() == 2 &&
            rebuiltBox.item.Any(i => i.type == ids[0] && i.stack == 2), "nine registered dependency levels return only the two surplus intermediates");
        EmptyPack();
        // First recipe would spend the last wood. The second leaves it for the sword.
        Register(new Item(ids[^1]), new Item(ItemID.Wood, 7));
        Register(new Item(ids[^1]), new Item(ItemID.StoneBlock, 2));
        actor.inventory[0] = new Item(ItemID.Wood, 7);
        actor.inventory[1] = new Item(ItemID.StoneBlock, 2);
        var alternate = Batch($"批量制作 #{ids[^1]}、木剑，只用备料");
        Check(alternate.GetProperty("made").GetInt32() == 2 && Stock(ItemID.WoodenSword) == 1 &&
            Stock(ItemID.StoneBlock) == 0 && Stock(ItemID.Wood) == 0,
            "candidate selection reserves common materials across the ordered batch");
        EmptyPack();
        actor.inventory[0] = new Item(ItemID.Wood, 7);
        for (int s = 0; s < outbox.item.Length; s++) outbox.item[s] = new Item(ItemID.CopperPickaxe);
        var blockedDelivery = CaptureBatch("批量制作 木剑，存入 交付箱", "partial");
        Check(Stock(ItemID.WoodenSword) == 1 && Stock(ItemID.Wood) == 0 &&
            outbox.item.All(i => i.type == ItemID.CopperPickaxe) && blockedDelivery.Speech.Count == 0 &&
            blockedDelivery.Evidence.GetProperty("deposited").GetInt32() == 0,
            "full delivery box keeps the crafted product in AI inventory and sends no success speech");
        EmptyPack();
        actor.inventory[0] = new Item(ItemID.Wood, 17);
        outbox.item[0] = new Item();
        var incompleteDelivery = CaptureBatch("批量制作 木剑、木弓，存入 交付箱", "partial");
        var recorded = incompleteDelivery.Evidence.GetProperty("boxDelivery").GetProperty("items").EnumerateArray().Single();
        Check(outbox.item[0].type == ItemID.WoodenSword && Stock(ItemID.WoodenBow) == 1 &&
            incompleteDelivery.Speech.Count == 0 && recorded.GetProperty("itemType").GetInt32() == ItemID.WoodenSword &&
            recorded.GetProperty("quantity").GetInt32() == 1 && incompleteDelivery.Replies.Any(reply =>
                reply.Contains("仍有 1 堆未交付") && reply.Contains("已存入「交付箱」") && reply.Contains(deliveredSword)),
            "partial delivery reports the sword actually stored and keeps the undelivered bow in the backpack");
        Array.Copy(saved, 0, Terraria.Main.recipe, originalCount, saved.Length);
        Recipe.numRecipes = originalCount;
        EmptyPack();
    }
    BatchChecks();
    Terraria.Main.maxTilesX = Terraria.Main.maxTilesY = 256;
    Terraria.Main.tile = (Tilemap)Activator.CreateInstance(typeof(Tilemap), all, null, new object[] {(ushort)256, (ushort)256}, null)!;
    object facilities = asm.GetType("TerrariaPlayerAgent.Common.FacilityMemory")!.GetProperty("Current", all)!.GetValue(null)!;
    Call(facilities, "ClearWorld");
    for (int x = 10; x <= 120; x++) ConstructionTile(x, 87, TileID.Stone);
    Check(WorldGen.PlaceObject(84, 86, TileID.Furnaces, mute: true) &&
        WorldGen.PlaceObject(16, 86, TileID.Anvils, mute: true), "native fixture installs distant stations");
    Call(facilities, "ObserveStation", new Point(83, 85));
    Call(facilities, "ObserveStation", new Point(16, 86));
    actor.position = new Vector2(50 * 16, 87 * 16 - actor.height);
    for (int i = 0; i < 50; i++) actor.inventory[i] = new Item();
    actor.inventory[0] = new Item(ItemID.IronOre) { stack = 24 };
    Order($"autocraft {ItemID.IronBroadsword} 1 equip");
    Step();
    actor.position = new Vector2(87 * 16, 87 * 16 - actor.height);
    Step(36);
    Step(36);
    Check(Stock(ItemID.IronBar) == 8 && Property(tasks, "CurrentGoalId") != null && actor.controlLeft,
        "moving to the furnace keeps the remembered anvil in the original task range");
    actor.position = new Vector2(19 * 16, 87 * 16 - actor.height);
    for (int i = 0; i < 12 && Property(tasks, "CurrentGoalId") != null; i++) Step(36);
    Check(Auto().GetProperty("status").GetString() == "succeeded" && Stock(ItemID.IronBar) == 0 &&
        actor.HeldItem.type == ItemID.IronBroadsword, "separated workstations complete one craft and equip order");

    foreach (int type in new[] { ItemID.LesserHealingPotion, ItemID.LesserManaPotion, ItemID.IronskinPotion, ItemID.Apple,
        ItemID.LifeCrystal, ItemID.ManaCrystal, ItemID.LifeFruit, ItemID.WoodHelmet, ItemID.WoodBreastplate, ItemID.WoodGreaves,
        ItemID.Shackle, ItemID.AmethystStaff, ItemID.FlamingArrow })
    {
        ContentSamples.ItemsByType.TryAdd(type, new Item(type));
        ContentSamples.ItemPersistentIdsByNetIds.TryAdd(type, $"Fixture/{type}");
    }
    actor.statLifeMax = actor.statLifeMax2 = 100;
    actor.statManaMax = actor.statManaMax2 = 20;
    actor.statLife = 42;
    actor.statMana = 0;
    actor.potionDelay = 0;
    for (int i = 0; i < 50; i++) actor.inventory[i] = new Item();
    actor.inventory[0] = new Item(ItemID.WoodenSword);
    actor.inventory[1] = new Item(ItemID.LesserHealingPotion) { stack = 2 };
    actor.selectedItem = 0;
    void FinishItemUse()
    {
        actor.itemAnimation = actor.itemTime = actor.reuseDelay = 0;
        Step();
    }
    void PressItemUse()
    {
        Step();
        Check(actor.controlUseItem, "authorized survival order produces native use input");
        Call(actor, "ItemCheck_Inner");
    }
    Terraria.Main.projHook[ProjectileID.Hook] = true;
    for (int i = 0; i < Terraria.Main.dust.Length; i++) Terraria.Main.dust[i] ??= new Dust();
    Item hook12 = actor.inventory[7] = new Item(ItemID.GrapplingHook);
    Order("装备抓钩");
    Check(ReferenceEquals(actor.miscEquips[4], hook12) && actor.inventory[7].IsAir, "functional hook uses the original item");
    Item otherHook = actor.inventory[7] = new Item(ItemID.GrapplingHook);
    Order("gear equip 7");
    Check(ReferenceEquals(actor.miscEquips[4], otherHook) && ReferenceEquals(actor.inventory[7], hook12),
        "functional replacement returns the exact old item");
    otherHook.favorited = true;
    Check(Goal("卸下抓钩", out _) is false && ReferenceEquals(actor.miscEquips[4], otherHook), "protected hook cannot be removed");
    otherHook.favorited = false;
    Order("卸下抓钩");
    Check(actor.miscEquips[4].IsAir && actor.inventory.Count(i => ReferenceEquals(i, otherHook)) == 1,
        "unequip conserves hook");
    actor.inventory[2] = new Item();
    actor.inventory[7] = new Item(ItemID.RecallPotion, 2);
    actor.selectedItem = 7;
    var beforeRecall = actor.position;
    Order("使用回忆药水");
    PressItemUse();
    Check(actor.itemAnimation > 0 && actor.position == beforeRecall, "return waits for native animation");
    Order("停止");
    for (int t = 0; t < 50; t++) Call(actor, "ItemCheck_Inner");
    Check(actor.position == beforeRecall && actor.inventory[7].stack == 2, "stopping a selected recall cancels delayed spawn and debit");
    actor.inventory[7] = new Item();
    actor.selectedItem = 0;
    FinishItemUse();
    int humanLife = owner.statLife, humanMana = owner.statMana;
    Check(Goal($"use {ItemID.LesserHealingPotion}?", out _) is false, "consumable question is read-only");
    Order($"use {ItemID.LesserHealingPotion}");
    PressItemUse();
    Check(actor.statLife == 92 && actor.inventory[1].stack == 1 && actor.potionDelay > 0 &&
        actor.HasBuff(BuffID.PotionSickness), "native potion heals, consumes one and starts potion sickness");
    FinishItemUse();
    Check(actor.selectedItem == 0 && Goal($"use {ItemID.LesserHealingPotion}", out _) is false,
        "healing restores selection and respects potion cooldown");

    actor.statManaMax2 = 100;
    actor.inventory[2] = new Item(ItemID.LesserManaPotion) { stack = 2 };
    Order($"use {ItemID.LesserManaPotion}");
    PressItemUse();
    Check(actor.statMana > 0 && actor.inventory[2].stack == 1 && actor.HasBuff(BuffID.ManaSickness),
        "native mana potion consumes one and applies mana sickness");
    FinishItemUse();
    actor.inventory[3] = new Item(ItemID.IronskinPotion);
    Order($"use {ItemID.IronskinPotion}");
    PressItemUse();
    Check(actor.inventory[3].IsAir && actor.HasBuff(BuffID.Ironskin), "native buff potion applies its registered buff");
    FinishItemUse();
    int ironSkinSlot = actor.FindBuffIndex(BuffID.Ironskin);
    int ironSkinTicks = actor.buffTime[ironSkinSlot];
    Call(actor, "UpdateBuffs", actor.whoAmI);
    Check(actor.buffTime[ironSkinSlot] == ironSkinTicks - 1, "virtual player's buff duration advances through native tick logic");
    actor.inventory[3] = new Item(ItemID.Apple);
    Order($"use {ItemID.Apple}");
    PressItemUse();
    Check(actor.inventory[3].IsAir && actor.HasBuff(ContentSamples.ItemsByType[ItemID.Apple].buffType), "native food consumes and applies fed state");
    FinishItemUse();

    actor.ConsumedLifeCrystals = actor.ConsumedManaCrystals = actor.ConsumedLifeFruit = 0;
    actor.inventory[3] = new Item(ItemID.LifeFruit);
    Check(Goal($"use {ItemID.LifeFruit}", out _) is false && actor.inventory[3].type == ItemID.LifeFruit,
        "life fruit keeps the native life crystal prerequisite");
    actor.inventory[3] = new Item(ItemID.LifeCrystal);
    Order("使用生命水晶");
    PressItemUse();
    Check(actor.inventory[3].IsAir && actor.ConsumedLifeCrystals == 1 && actor.statLifeMax == 120 &&
        owner.statLife == humanLife, "native life crystal consumes once and only changes the AI's growth");
    FinishItemUse();
    actor.inventory[3] = new Item(ItemID.ManaCrystal);
    Order($"use {ItemID.ManaCrystal}");
    PressItemUse();
    Check(actor.inventory[3].IsAir && actor.ConsumedManaCrystals == 1 && actor.statManaMax == 40 &&
        owner.statMana == humanMana, "native mana crystal consumes once and only changes the AI's growth");
    FinishItemUse();

    actor.inventory[3] = new Item(ItemID.LesserHealingPotion) { stack = 2 };
    actor.potionDelay = 0;
    actor.DelBuff(actor.FindBuffIndex(BuffID.PotionSickness));
    actor.statLife = 110; actor.statLifeMax2 = actor.statLifeMax;
    Step(65);
    Check(!actor.controlUseItem && actor.inventory[3].stack == 2, "automatic recovery saves potions for a meaningful deficit");
    actor.statLife = 22;
    actor.inventory[1].favorited = true;
    actor.position = new Vector2(64 * 16, 87 * 16 - actor.height);
    actor.inventory[4] = new Item(ItemID.Wood) { stack = 3 };
    Order("在 62 86 放置木材");
    Step(13);
    Check(actor.controlUseItem && actor.HeldItem == actor.inventory[3] && !Has(62, 86, TileID.WoodBlock),
        "emergency healing takes precedence over authorized construction and skips protected stock");
    Call(actor, "ItemCheck_Inner");
    Check(actor.statLife == 72 && actor.inventory[3].stack == 1 && actor.inventory[1].stack == 1,
        "automatic recovery commits exactly one native potion");
    FinishItemUse();
    Step(90);
    CompleteConstruction("construction after emergency recovery");
    Check(Has(62, 86, TileID.WoodBlock) && actor.inventory[4].stack == 2,
        "construction resumes after emergency recovery");
    actor.inventory[6] = new Item(ItemID.LesserManaPotion);
    actor.statMana = 0;
    Order($"use {ItemID.LesserManaPotion}");
    Order("停止");
    Step();
    Check(!actor.controlUseItem && actor.inventory[6].type == ItemID.LesserManaPotion && actor.statMana == 0,
        "stop cancels an unpressed consumable order");
    int handBeforePotion = actor.selectedItem;
    Order($"use {ItemID.LesserManaPotion}");
    Step();
    int potionSlot = actor.selectedItem;
    int potionCount = actor.HeldItem.stack;
    Pipe("host-heartbeat");
    Order("让模型向右走三秒");
    var duringPotion = Poll();
    Check(potionSlot != handBeforePotion && actor.controlUseItem && actor.HeldItem.type == ItemID.LesserManaPotion &&
        !Accepted(Pipe("/tpa right 1", duringPotion)),
        "model takeover waits while a consumable owns the selected slot");
    Order("停止");
    Step();
    Check(actor.selectedItem == handBeforePotion && !actor.controlUseItem && !actor.controlRight &&
        actor.inventory[potionSlot].type == ItemID.LesserManaPotion && actor.inventory[potionSlot].stack == potionCount &&
        !Accepted(Pipe("/tpa right 1", duringPotion)),
        "stop restores selection before invalidating authority and rejects late model input");

    int previousLife = actor.statLife, previousPotionDelay = actor.potionDelay;
    actor.statLife = 22;
    actor.potionDelay = 0;
    Field(tasks, "nextSurvivalCheck", Terraria.Main.GameUpdateCount);
    Pipe("host-heartbeat");
    Order("让模型向右走三秒");
    var interruptedMove = Poll();
    Check(Accepted(Pipe("/tpa right 1", interruptedMove)), "model movement starts before the healing safety check");
    Step();
    var healingPreemption = TaskState();
    Check(healingPreemption.GetProperty("modelActionInterrupted").GetBoolean() &&
        !healingPreemption.GetProperty("modelInputActive").GetBoolean() &&
        healingPreemption.GetProperty("inputOwner").GetString() == "survival" && actor.controlUseItem && !actor.controlRight &&
        healingPreemption.GetProperty("goalId").GetString() == interruptedMove.GetProperty("id").GetString(),
        "emergency healing preempts model movement without falsely finalizing the goal");
    Order("停止");
    actor.statLife = previousLife;
    actor.potionDelay = previousPotionDelay;

    for (int i = 0; i < 10; i++) actor.armor[i] = new Item();
    var helmet = new Item(ItemID.WoodHelmet);
    var ward = new Item(ItemID.Shackle);
    ward.Prefix(PrefixID.Warding);
    actor.inventory[7] = helmet;
    actor.inventory[8] = ward;
    void ApplyNativeEquipment()
    {
        Call(actor, "ResetEffects");
        Call(actor, "UpdateEquips", actor.whoAmI);
        Call(actor, "UpdateArmorSets", actor.whoAmI);
        Step();
    }
    Check(Goal("gear equip 7 1", out _) is false, "helmet cannot occupy the chest slot");
    Order("gear equip 7 0");
    ApplyNativeEquipment();
    Check(ReferenceEquals(actor.armor[0], helmet) && (int)actor.statDefense >= helmet.defense &&
        ((string)Call(tasks, "DescribeActivity")!).Contains("已确认穿戴"),
        "native character update verifies the equipped helmet and its defense");
    var ironHelmet = new Item(ItemID.IronHelmet);
    actor.inventory[7] = ironHelmet;
    Order("gear equip 7 0");
    ApplyNativeEquipment();
    Check(ReferenceEquals(actor.armor[0], ironHelmet) && ReferenceEquals(actor.inventory[7], helmet),
        "replacing armor returns the actual previous item to the source slot");
    Order("gear equip 8 3");
    ApplyNativeEquipment();
    Check(ReferenceEquals(actor.armor[3], ward) && ward.prefix == PrefixID.Warding &&
        (int)actor.statDefense >= ironHelmet.defense + ward.defense + 4,
        "native accessory update applies the actual Warding item and its prefix bonus");
    actor.inventory[9] = new Item(ItemID.Shackle);
    Check(Goal("gear equip 9 4", out _) is false && Goal("gear equip 9 8", out _) is false,
        "duplicate accessories and locked slots cannot be equipped");
    for (int i = 0; i < 50; i++)
        if (actor.inventory[i].IsAir) actor.inventory[i] = new Item(ItemID.Wood);
    Check(Goal("gear remove 3", out _) is false && ReferenceEquals(actor.armor[3], ward),
        "full ordinary inventory prevents unequipping without loss");
    actor.inventory[49].TurnToAir();
    Order("gear remove 3");
    ApplyNativeEquipment();
    Check(actor.armor[3].IsAir && ReferenceEquals(actor.inventory[49], ward) &&
        (int)actor.statDefense < ironHelmet.defense + ward.defense + 4, "unequip preserves the exact accessory and removes the effect");

    for (int i = 0; i < 50; i++) actor.inventory[i] = new Item();
    actor.inventory[0] = new Item(ItemID.WoodenSword);
    actor.inventory[1] = new Item(ItemID.Wood) { stack = 40 };
    Check(WorldGen.PlaceObject(65, 86, TileID.WorkBenches, mute: true), "survival fixture installs a native workbench");
    Order($"autocraft {ItemID.WoodBreastplate} 1 equip");
    for (int i = 0; i < 10 && Property(tasks, "CurrentGoalId") != null; i++) { Step(15); ApplyNativeEquipment(); }
    Check(Auto().GetProperty("status").GetString() == "succeeded" &&
        actor.armor[1].type == ItemID.WoodBreastplate && Stock(ItemID.WoodBreastplate) == 0,
        "registered crafting equips the exact newly made armor after native refresh");

    Chest aid = Terraria.Main.chest[NewBox(59, "整备箱", ItemID.LesserHealingPotion, 5)];
    actor.position = new Vector2(57 * 16, 87 * 16 - actor.height);
    actor.inventory[2] = new Item(ItemID.LesserHealingPotion);
    Order("附近有哪些宝箱");
    Check(Goal("附近有哪些宝箱", out var restockList) is true && restockList.Contains("整备箱"),
        "restock fixture discovers the supply chest from a clear standing position");
    DriveAuto($"restock {ItemID.LesserHealingPotion} 3", "failed");
    Check(aid.item[0].stack == 5, "restocking cannot infer permission from a visible chest");
    DriveAuto("补给 次级治疗药水 3，授权从整备箱取最多两瓶弱效治疗药水");
    Check(aid.item[0].stack == 3 && Stock(ItemID.LesserHealingPotion) == 3,
        "one-order Chinese authorization takes exactly the deficit without a separate grant");
    Check(Goal("共享授权", out var grantsAfterRestock) is true && grantsAfterRestock.Contains("当前无"),
        "one-order restock authorization does not survive the order");
    DriveAuto($"restock {ItemID.LesserHealingPotion} 3");
    Check(aid.item[0].stack == 3 && Auto().GetProperty("completed").GetArrayLength() == 0,
        "restocking twice to the same target spends nothing after the first order");
    actor.position = new Vector2(65 * 16, 87 * 16 - actor.height);
    actor.inventory[3] = new Item(ItemID.StoneBlock) { stack = 5 };
    DriveAuto($"restock {ItemID.WoodenArrow} 30");
    Check(Stock(ItemID.WoodenArrow) >= 30 && Auto().GetProperty("completed").GetArrayLength() == 1,
        "one bounded restock uses the registered arrow recipe when there is no shared ammo");

    actor.inventory[5] = new Item(ItemID.WoodenBow);
    actor.inventory[6] = new Item(ItemID.FlamingArrow) { stack = 3 };
    actor.inventory[7] = new Item(ItemID.AmethystStaff);
    for (int i = 54; i <= 57; i++) actor.inventory[i] = new Item();
    Order("gear ammo 6 54");
    var combatType = asm.GetType("TerrariaPlayerAgent.Common.NativeCombat")!;
    var canAttack = combatType.GetMethod("CanAttack", all, [typeof(Player), typeof(Item)])!;
    bool CanAttack(Item item) => (bool)canAttack.Invoke(null, [actor, item])!;
    Check(actor.ChooseAmmo(actor.inventory[5]).type == ItemID.FlamingArrow && CanAttack(actor.inventory[5]),
        "bow resource check follows native ammo slot precedence and admits flaming arrows");
    actor.inventory[54].favorited = true;
    actor.statMana = 0;
    Check(!CanAttack(actor.inventory[5]) && !CanAttack(actor.inventory[7]) && CanAttack(actor.inventory[0]),
        "protected native ammo and empty mana leave melee as the viable fallback");
    actor.inventory[54].favorited = false;
    actor.statMana = actor.statManaMax2 = 40;
    Check(CanAttack(actor.inventory[7]), "staff is eligible again after actual mana is available");

    Call(demo, "SelectItem", 5);
    Call(demo, "Attack", 1, 1, actor.Center + new Vector2(120, 0), null);
    Step();
    Call(actor, "ItemCheck_Inner");
    var findShot = combatType.GetMethod("FindWeaponShot", all)!;
    Check(actor.inventory[54].stack == 2 && Terraria.Main.projectile.Any(p =>
        p.active && p.owner == actor.whoAmI && p.type == ProjectileID.FireArrow && findShot.Invoke(null, new object[] {p}) != null),
        "native bow shot consumes the priority flaming arrow and spawns its projectile");
    FinishItemUse();
    Call(demo, "SelectItem", 7);
    int manaBeforeShot = actor.statMana;
    Call(demo, "Attack", 1, 1, actor.Center + new Vector2(120, 0), null);
    Step();
    Call(actor, "ItemCheck_Inner");
    Check(actor.statMana < manaBeforeShot && Terraria.Main.projectile.Any(p =>
        p.active && p.owner == actor.whoAmI && p.type == actor.HeldItem.shoot && findShot.Invoke(null, new object[] {p}) != null),
        "native gem staff pays its actual mana cost and spawns its projectile");
    FinishItemUse();

    actor.statMana = 0;
    if (actor.FindBuffIndex(BuffID.ManaSickness) is int manaSickness and >= 0) actor.DelBuff(manaSickness);
    actor.inventory[8] = new Item(ItemID.LesserManaPotion);
    threat.active = true;
    threat.position = new Vector2(actor.position.X + 20, actor.position.Y + 8);
    threat.velocity = new Vector2(-3, 0);
    Step(65);
    Check(actor.controlUseItem && actor.HeldItem.type == ItemID.LesserManaPotion,
        "threatened staff user recovers mana before attempting another attack");
    Call(actor, "ItemCheck_Inner");
    Check(actor.statMana > 0 && actor.inventory[8].IsAir && actor.HasBuff(BuffID.ManaSickness),
        "automatic mana recovery uses the normal potion and sickness");
    threat.active = false;
    FinishItemUse();

    var characterSave = new Terraria.ModLoader.IO.TagCompound();
    Call(profile, "SaveWorldData", characterSave);
    using var characterBytes = new MemoryStream();
    Terraria.ModLoader.IO.TagIO.ToStream(characterSave, characterBytes, false);
    characterBytes.Position = 0;
    var characterCopy = new Player();
    Call(profile, "Restore", characterCopy, Terraria.ModLoader.IO.TagIO.FromStream(characterBytes, false).GetCompound("profile"));
    Check(characterCopy.ConsumedLifeCrystals == 1 && characterCopy.ConsumedManaCrystals == 1 &&
        characterCopy.statLifeMax == 120 && characterCopy.statManaMax == 40 &&
        characterCopy.armor[1].type == ItemID.WoodBreastplate && characterCopy.inventory[54].type == ItemID.FlamingArrow &&
        characterCopy.potionDelay == actor.potionDelay && characterCopy.HasBuff(BuffID.ManaSickness) &&
        owner.ConsumedLifeCrystals == 0 && owner.ConsumedManaCrystals == 0,
        "native growth, armor and ammunition survive the existing isolated tag checkpoint");

    actor.inventory[8] = new Item(ItemID.LifeCrystal);
    Order($"use {ItemID.LifeCrystal}");
    Field(probe, "controllerToken", "fixture replacement");
    Step();
    Check(!actor.controlUseItem && actor.ConsumedLifeCrystals == 1 && actor.inventory[8].type == ItemID.LifeCrystal,
        "changing controllers invalidates a queued permanent growth use");
    Field(probe, "controllerToken", "fixture");
    actor.dead = true;
    actor.respawnTimer = 27;
    var deathSave = new Terraria.ModLoader.IO.TagCompound();
    Call(profile, "SaveWorldData", deathSave);
    Call(profile, "Restore", characterCopy, deathSave.GetCompound("profile"));
    Check(characterCopy.dead && characterCopy.respawnTimer == 27 && characterCopy.ConsumedLifeCrystals == 1 &&
        characterCopy.ConsumedManaCrystals == 1 && characterCopy.armor[1].type == ItemID.WoodBreastplate,
        "death checkpoint keeps grown stats and equipped items for the restored player");

    Call(demo, "Stop");
    actor.dead = false;
    actor.gravDir = 1;
    actor.releaseJump = true;
    actor.velocity = Vector2.Zero;
    const int groundRow = 111, platformRow = groundRow - 6, testColumn = 103;
    Terraria.Main.tileSolid[TileID.Dirt] = true;
    Terraria.Main.tileSolid[TileID.Platforms] = true;
    Terraria.Main.tileSolidTop[TileID.Platforms] = true;
    for (int x = testColumn - 2; x <= testColumn + 2; x++)
    {
        Tile ground = Terraria.Main.tile[x, groundRow];
        ground.HasTile = true;
        ground.TileType = TileID.Dirt;
        Tile platform = Terraria.Main.tile[x, platformRow];
        platform.HasTile = true;
        platform.TileType = TileID.Platforms;
        platform.TileFrameY = 0;
    }
    Vector2 groundFeet = new(testColumn * 16 + 8, groundRow * 16);
    Vector2 platformFeet = new(groundFeet.X, platformRow * 16);
    void PutFeet(Vector2 feet) => actor.position = feet - new Vector2(actor.width / 2f, actor.height);
    var route = New("TerrainRoute");
    PutFeet(groundFeet);
    string? up = Call(route, "Advance", demo, actor, platformFeet, 10f, 16f, false, false)?.ToString();
    Call(demo, "PreUpdatePlayers");
    bool upInput = actor.controlJump;
    Call(demo, "Stop");
    Call(route, "Clear");
    PutFeet(platformFeet);
    string? down = Call(route, "Advance", demo, actor, groundFeet, 10f, 16f, false, false)?.ToString();
    Call(demo, "PreUpdatePlayers");
    Check(up == "Moving" && upInput && down == "Moving" && actor.controlDown,
        $"aligned six-tile platform routes request native jump and down inputs (up={up}/{upInput}, down={down}/{actor.controlDown})");

    for (int x = testColumn - 2; x <= testColumn + 2; x++)
    {
        Tile previousGround = Terraria.Main.tile[x, groundRow];
        previousGround.HasTile = false;
        Tile ground = Terraria.Main.tile[x, groundRow + 1];
        ground.HasTile = true;
        ground.TileType = TileID.Dirt;
    }
    Call(demo, "Stop");
    Call(route, "Clear");
    PutFeet(platformFeet);
    Vector2 lowerFeet = groundFeet + new Vector2(0, 16);
    owner.position = lowerFeet - new Vector2(owner.width / 2f, owner.height);
    owner.velocity = Vector2.Zero;
    Order("跟随我");
    Step();
    var descent = TaskState().GetProperty("actor").GetProperty("route");
    Check(actor.controlDown && !actor.controlJump && descent.GetProperty("motion").GetString() == "Drop",
        $"follow descends through a dry platform with a clear seven-tile landing (route={descent})");
    Vector2 falling = new(0, 2);
    Vector2 floorPosition = lowerFeet - new Vector2(actor.width / 2f, actor.height);
    Check(Collision.TileCollision(actor.position, falling, actor.width, actor.height).Y == 0 &&
        Collision.TileCollision(actor.position, falling, actor.width, actor.height, actor.controlDown, actor.controlDown).Y > 0 &&
        Collision.TileCollision(floorPosition, falling, actor.width, actor.height, true, true).Y == 0,
        "the native collision path lets Down through the platform while the solid landing still stops the player");
    Order("停止");
    for (int x = testColumn - 2; x <= testColumn + 2; x++)
    {
        Tile lowerGround = Terraria.Main.tile[x, groundRow + 1];
        lowerGround.HasTile = false;
        Tile ground = Terraria.Main.tile[x, groundRow];
        ground.HasTile = true;
    }

    Call(demo, "Stop");
    actor.velocity.Y = -2;
    Check((bool)Call(demo, "TryGroundJump", 18)! == false, "automatic route jump cannot start during ascent");
    actor.velocity.Y = 0;
    PutFeet(groundFeet);
    Check((bool)Call(demo, "TryGroundJump", 18)!, "automatic route jump can start from a dry floor");
    actor.releaseJump = false;
    actor.jump = 0;
    actor.velocity.Y = -2;
    Call(demo, "PreUpdatePlayers");
    Check(!actor.controlJump, "automatic jump releases input once the engine's jump counter is exhausted");

    Call(demo, "Stop");
    Call(route, "Clear");
    actor.velocity = Vector2.Zero;
    actor.releaseJump = true;
    PutFeet(groundFeet);
    string? walk = Call(route, "Advance", demo, actor, groundFeet + new Vector2(32, 0), 10f, 16f, true, false)?.ToString();
    Call(demo, "PreUpdatePlayers");
    Check(walk == "Moving" && actor.controlRight && !actor.controlJump,
        "detour planning keeps a supported flat route on the ground");

    Call(demo, "Move", -1, 30);
    Check(Call(route, "Advance", demo, actor, groundFeet + new Vector2(32, 0), 10f, 16f, true, false)?.ToString() == "Moving",
        "an invalidated route yields to the replacement input");
    Call(demo, "PreUpdatePlayers");
    Check(actor.controlLeft && !actor.controlRight, "the old route cannot stop or change a newer movement");
    Call(demo, "Stop");

    Call(route, "Clear");
    PutFeet(groundFeet - new Vector2(0, 4));
    actor.velocity.Y = 1;
    Check(Call(route, "Advance", demo, actor, groundFeet, 10f, 16f, false, false)?.ToString() == "Moving",
        "matching X and Y tolerance while airborne is not arrival");
    Step(75);
    Check(Call(route, "Advance", demo, actor, groundFeet, 10f, 16f, false, false)?.ToString() == "Blocked" &&
        Property(route, "LastFailure")?.ToString() == "waiting_for_ground_no_progress",
        "an unsettled approach has a bounded wait for landing");
    PutFeet(groundFeet);
    actor.velocity = Vector2.Zero;
    actor.wet = actor.honeyWet = true;
    Tile sensedLiquid = Terraria.Main.tile[testColumn + 2, groundRow - 1];
    sensedLiquid.LiquidType = LiquidID.Honey;
    sensedLiquid.LiquidAmount = 200;
    Check(Call(route, "Advance", demo, actor, groundFeet + new Vector2(32, 0), 10f, 16f, false, false)?.ToString() == "Blocked" &&
        Property(route, "LastFailure")?.ToString() == "liquid_movement" &&
        TaskState().GetProperty("actor").GetProperty("terrain").GetProperty("rows").EnumerateArray()
            .Any(row => row.GetString()!.Contains('H')),
        "honey is identified by the local observation and yields a bounded unsupported result");
    sensedLiquid.LiquidAmount = 0;
    actor.wet = actor.honeyWet = false;

    Player.jumpHeight = 15;
    Player.jumpSpeed = 5.01f;
    Call(actor, "JumpMovement");
    owner.jumpBoost = true;
    Call(owner, "UpdateJumpHeight");
    Call(owner, "JumpMovement");
    owner.jumpBoost = false;
    var movementSample = TaskState().GetProperty("actor").GetProperty("movement");
    Check(Player.jumpHeight != 15 && movementSample.GetProperty("jumpHoldTicks").GetInt32() == 15 &&
        movementSample.GetProperty("jumpSpeed").GetSingle() == 5.01f,
        "the native jump hook samples the AI and ignores the following human update");
    Step(2);
    Check(TaskState().GetProperty("actor").GetProperty("movement").GetProperty("jumpHoldTicks").ValueKind == JsonValueKind.Null,
        "an old jump sample does not supply a current capability");

    typeof(Terraria.ModLoader.ExtraJumpLoader).GetMethod("ResizeArrays", all)!.Invoke(null, null);
    (float Peak, int HeldTicks, bool Landed) TracePlatformJump(int riseTiles, bool boost = false)
    {
        const int column = 111;
        int destinationRow = groundRow - riseTiles;
        ConstructionTile(column, groundRow, TileID.Dirt);
        ConstructionTile(column, destinationRow, TileID.Platforms);
        Tile destination = Terraria.Main.tile[column, destinationRow];
        Vector2 startFeet = new(column * 16 + 8, groundRow * 16);
        float destinationY = destinationRow * 16;
        PutFeet(startFeet);
        owner.position = new Vector2(startFeet.X - owner.width / 2f, destinationY - owner.height);
        actor.velocity = owner.velocity = Vector2.Zero;
        actor.jump = 0;
        actor.gravity = 0.4f;
        actor.releaseJump = true;
        Player.jumpSpeed = 5.01f;
        Player.jumpHeight = 15;
        if (boost)
        {
            actor.jumpBoost = true;
            Call(actor, "UpdateJumpHeight");
            actor.jumpBoost = false;
        }
        Call(actor, "JumpMovement");
        Order("跟随我");
        float peak = 0;
        int held = 0;
        for (int i = 0; i < 60; i++)
        {
            Step();
            if (actor.controlJump) held++;
            Call(actor, "JumpMovement");
            actor.velocity.Y += actor.gravity;
            actor.velocity = Collision.TileCollision(actor.position, actor.velocity, actor.width, actor.height);
            actor.position += actor.velocity;
            peak = Math.Max(peak, startFeet.Y - actor.Bottom.Y);
            if (peak > 0 && actor.velocity.Y == 0) break;
        }
        bool landed = Math.Abs(actor.Bottom.Y - destinationY) < 0.01f && actor.velocity.Y == 0;
        Order("停止");
        destination.HasTile = false;
        Tile floor = Terraria.Main.tile[column, groundRow];
        floor.HasTile = false;
        return (peak, held, landed);
    }

    var lowestRise = TracePlatformJump(2);
    var shortRise = TracePlatformJump(3);
    var tallRise = TracePlatformJump(6);
    var ordinaryHigh = TracePlatformJump(8);
    var boostedHigh = TracePlatformJump(8, boost: true);
    Check(!ordinaryHigh.Landed && boostedHigh.Landed,
        $"a same-column eight-tile landing depends on the sampled native jump boost ({ordinaryHigh} vs {boostedHigh})");
    Check(tallRise.Landed && tallRise.Peak >= 96, $"normal follow can still land on a six-tile platform ({tallRise})");
    Check(shortRise.Landed && shortRise.Peak is >= 48 and <= 64 && shortRise.HeldTicks < tallRise.HeldTicks,
        $"normal follow lets go earlier for a three-tile platform and still lands ({shortRise}, six tiles={tallRise})");
    Check(lowestRise.Landed && lowestRise.Peak is >= 32 and <= 48 && lowestRise.HeldTicks < shortRise.HeldTicks,
        $"normal follow uses a shorter hop for a two-tile platform ({lowestRise})");

    const int contactColumn = 111, contactRow = groundRow - 3;
    ConstructionTile(contactColumn, contactRow, TileID.Platforms);
    ConstructionTile(contactColumn, contactRow - 3, TileID.Platforms);
    Vector2 nearPlatformFeet = new(contactColumn * 16 + 8, contactRow * 16);
    PutFeet(nearPlatformFeet - Vector2.UnitY);
    owner.position = nearPlatformFeet - new Vector2(owner.width / 2f, owner.height + 48);
    actor.velocity = owner.velocity = Vector2.Zero;
    actor.jump = 0;
    actor.releaseJump = true;
    Order("跟随我");
    Step();
    Call(actor, "JumpMovement");
    Check(actor.velocity.Y == 0 && !actor.controlJump,
        $"follow cannot start another ordinary jump while still one pixel above a platform (vy={actor.velocity.Y}, input={actor.controlJump})");
    actor.velocity = Collision.TileCollision(actor.position, new Vector2(0, 2), actor.width, actor.height);
    actor.position += actor.velocity;
    actor.velocity = Collision.TileCollision(actor.position, new Vector2(0, 2), actor.width, actor.height);
    Step();
    Call(actor, "JumpMovement");
    Check(actor.Bottom.Y == nearPlatformFeet.Y && actor.velocity.Y < 0 && actor.controlJump,
        "the same follow order can jump again after native collision lands on the platform");
    Order("停止");

    actor.velocity = Vector2.Zero;
    actor.jump = 0;
    actor.releaseJump = true;
    Order("跟随我");
    Step();
    bool queuedJump = actor.controlJump;
    PutFeet(nearPlatformFeet - Vector2.UnitY);
    Call(actor, "JumpMovement");
    Check(queuedJump && actor.jump == 0 && actor.velocity.Y == 0 && !actor.controlJump,
        "native jump entry drops a prepared follow press if the AI is no longer in contact");
    Order("停止");

    Tile contactPlatform = Terraria.Main.tile[contactColumn, contactRow];
    contactPlatform.HasTile = false;
    Tile contactDestination = Terraria.Main.tile[contactColumn, contactRow - 3];
    contactDestination.HasTile = false;

    var groundedCheck = asm.GetType("TerrariaPlayerAgent.Common.LocalTerrain")!.GetMethod("Grounded", all)!;
    const int slopeColumn = 117, slopeRow = 115;
    ConstructionTile(slopeColumn, slopeRow, TileID.Dirt);
    Tile slopeTile = Terraria.Main.tile[slopeColumn, slopeRow];
    slopeTile.Slope = SlopeType.SlopeDownRight;
    Vector2 slopeTop = new(slopeColumn * 16 + 16, slopeRow * 16);
    PutFeet(slopeTop + new Vector2(0, 6));
    actor.velocity = Vector2.Zero;
    actor.velocity.Y += actor.gravity;
    Call(actor, "DryCollision", false, false);
    Call(actor, "SlopingCollision", false, false);
    Check(actor.velocity.Y == 0 && (bool)groundedCheck.Invoke(null, [actor])!,
        $"original slope contact still counts as grounded (offset={actor.Bottom.Y - slopeTop.Y}, vy={actor.velocity.Y})");
    slopeTile.Slope = SlopeType.Solid;
    slopeTile.HasTile = false;
    PutFeet(groundFeet);
    actor.velocity = Vector2.Zero;

    const int ledgeEdge = 93, ledgeRow = 114;
    for (int x = ledgeEdge - 2; x <= ledgeEdge + 4; x++)
    {
        ConstructionTile(x, x <= ledgeEdge ? ledgeRow : ledgeRow + 2, TileID.Dirt);
        if (x > ledgeEdge) ConstructionTile(x, ledgeRow - 5, TileID.Platforms);
    }
    Vector2 ledgeStart = new(ledgeEdge * 16 + 8, ledgeRow * 16);
    Vector2 ledgeGoal = ledgeStart + new Vector2(48, 32);
    PutFeet(ledgeStart);
    owner.position = ledgeGoal - new Vector2(owner.width / 2f, owner.height);
    actor.velocity = owner.velocity = Vector2.Zero;
    actor.jump = 0;
    actor.releaseJump = true;
    Order("跟随我");
    bool walkedDown = true;
    for (int i = 0; i < 90; i++)
    {
        Step();
        walkedDown &= !actor.controlJump && !actor.controlDown;
        if (!walkedDown) break;
        Call(actor, "JumpMovement");
        Call(actor, "HorizontalMovement");
        actor.velocity.Y += actor.gravity;
        Call(actor, "DryCollision", false, false);
        Call(actor, "SlopingCollision", false, false);
        if (actor.Bottom.Y == ledgeGoal.Y && actor.velocity.Y == 0) break;
    }
    var ledgeRoute = TaskState().GetProperty("actor").GetProperty("route");
    Check(walkedDown && actor.Bottom.Y == ledgeGoal.Y && actor.velocity.Y == 0,
        $"follow walks off the two-tile ledge and lands below the platform without jumping (feet={actor.Bottom}, route={ledgeRoute})");
    Order("停止");

    Tile gapLeft = Terraria.Main.tile[ledgeEdge + 1, ledgeRow + 2];
    Tile gapRight = Terraria.Main.tile[ledgeEdge + 2, ledgeRow + 2];
    gapLeft.HasTile = gapRight.HasTile = false;
    PutFeet(ledgeStart);
    actor.velocity = Vector2.Zero;
    actor.releaseJump = true;
    Order("跟随我");
    Step();
    Check(actor.controlJump && TaskState().GetProperty("actor").GetProperty("route").GetProperty("motion").GetString() == "Jump",
        "follow keeps a jump route when the downhill corridor has a gap and only the far ledge supports landing");
    Order("停止");
    for (int x = ledgeEdge - 2; x <= ledgeEdge + 4; x++)
    {
        Tile floor = Terraria.Main.tile[x, x <= ledgeEdge ? ledgeRow : ledgeRow + 2];
        floor.HasTile = false;
        if (x > ledgeEdge)
        {
            Tile overhead = Terraria.Main.tile[x, ledgeRow - 5];
            overhead.HasTile = false;
        }
    }
    PutFeet(groundFeet);
    actor.velocity = Vector2.Zero;

    var priorMotion = (actor.maxRunSpeed, actor.accRunSpeed, actor.runAcceleration,
        actor.runSlowdown, actor.gfxOffY, actor.stepSpeed);
    (int Leaps, Vector2 Feet, bool Crossed) TraceTorchFollow(int riseTiles, bool withTorch)
    {
        const int obstacleColumn = 96, floorRow = 67;
        int direction = riseTiles == 2 ? -1 : 1;
        int torchColumn = obstacleColumn + (riseTiles == 2 ? -5 : 0);
        for (int x = obstacleColumn - 12; x <= obstacleColumn + 12; x++)
        {
            ConstructionTile(x, floorRow, TileID.Dirt);
            if ((x - obstacleColumn) * direction < 0) continue;
            for (int y = floorRow - riseTiles; y < floorRow; y++) ConstructionTile(x, y, TileID.Grass);
        }
        if (riseTiles == 2) ConstructionTile(obstacleColumn, floorRow - 1, TileID.Vines);
        if (withTorch) ConstructionTile(torchColumn, floorRow - riseTiles - 1, TileID.Torches);

        float stepX = (obstacleColumn + (direction < 0 ? 1 : 0)) * 16;
        Vector2 startFeet = new(stepX - direction * 20, floorRow * 16);
        Vector2 ownerFeet = new(stepX + direction * 160, (floorRow - riseTiles) * 16);
        PutFeet(startFeet);
        owner.position = ownerFeet - new Vector2(owner.width / 2f, owner.height);
        actor.velocity = owner.velocity = Vector2.Zero;
        actor.jump = 0;
        actor.releaseJump = true;
        actor.maxRunSpeed = actor.accRunSpeed = 3f;
        actor.runAcceleration = 0.08f;
        actor.runSlowdown = 0.2f;
        actor.gfxOffY = actor.stepSpeed = 0;
        Order("跟随我");
        int leaps = 0;
        bool crossed = false;
        for (int i = 0; i < 100; i++)
        {
            Step();
            if (actor.controlJump && actor.releaseJump) leaps++;
            Call(actor, "JumpMovement");
            Call(actor, "HorizontalMovement");
            if (actor.velocity.Y == 0)
                Collision.StepUp(ref actor.position, ref actor.velocity, actor.width, actor.height,
                    ref actor.stepSpeed, ref actor.gfxOffY, 1);
            actor.velocity.Y += actor.gravity;
            Call(actor, "DryCollision", false, false);
            Call(actor, "SlopingCollision", false, false);
            crossed = (actor.Bottom.X - stepX) * direction >= 24 &&
                actor.Bottom.Y == ownerFeet.Y && actor.velocity.Y == 0;
            if (crossed) break;
        }
        Order("停止");
        for (int x = obstacleColumn - 12; x <= obstacleColumn + 12; x++)
        for (int y = floorRow - 3; y <= floorRow; y++)
        {
            Tile tile = Terraria.Main.tile[x, y];
            tile.HasTile = false;
        }
        return (leaps, actor.Bottom, crossed);
    }

    var flatTorch = TraceTorchFollow(0, true);
    var flatBare = TraceTorchFollow(0, false);
    Check(flatTorch == flatBare && flatTorch is { Leaps: 0, Crossed: true },
        $"flat follow crosses identically with the torch placed or removed ({flatTorch}, {flatBare})");
    var ledgeTorch = TraceTorchFollow(1, true);
    var ledgeBare = TraceTorchFollow(1, false);
    Check(ledgeTorch == ledgeBare && ledgeTorch.Crossed,
        $"one-tile rise has identical native movement and jump input with or without the torch ({ledgeTorch}, {ledgeBare})");
    var highTorch = TraceTorchFollow(2, true);
    var highBare = TraceTorchFollow(2, false);
    Check(highTorch == highBare && highTorch is { Leaps: 1, Crossed: true },
        $"the logged two-tile rise above vines still needs the same jump with or without the torch ({highTorch}, {highBare})");
    Check(ledgeTorch.Leaps == 0, $"follow gives native StepUp time to walk the one-tile rise ({ledgeTorch})");
    PutFeet(groundFeet);
    actor.velocity = Vector2.Zero;
    (actor.maxRunSpeed, actor.accRunSpeed, actor.runAcceleration,
        actor.runSlowdown, actor.gfxOffY, actor.stepSpeed) = priorMotion;

    Player Runner(bool shoes)
    {
        // Defaults are those initialized by Player.Update before functional equipment is applied.
        var runner = new Player { gravDir = 1, maxRunSpeed = 3, accRunSpeed = 3, runAcceleration = 0.08f,
            runSlowdown = 0.2f, controlRight = true, position = actor.position };
        if (shoes) Call(runner, "ApplyEquipFunctional", new Item(ItemID.HermesBoots), false);
        return runner;
    }
    var barefoot = Runner(false);
    var boots = Runner(true);
    Call(barefoot, "HorizontalMovement");
    Call(boots, "HorizontalMovement");
    Check(boots.velocity.X == barefoot.velocity.X && boots.velocity.X > 0, "Hermes Boots retain native acceleration from rest");
    for (int i = 0; i < 120; i++)
    {
        Call(barefoot, "HorizontalMovement");
        Call(boots, "HorizontalMovement");
    }
    Check(boots.accRunSpeed > barefoot.accRunSpeed && boots.velocity.X > barefoot.velocity.X,
        "native functional equipment and horizontal movement produce the equipped running speed");
    int DirectionAt(Player runner, float remaining, float tolerance = 8)
    {
        var navigation = New("GroundNavigation");
        Call(navigation, "Start", runner, runner.position.X + remaining, tolerance, 0f);
        return (int)Call(navigation, "Direction", runner)!;
    }
    Check(DirectionAt(barefoot, 36) > 0 && DirectionAt(boots, 36) == 0,
        "measured shoe speed releases the direction earlier while barefoot continues");
    boots.controlRight = false;
    float fast = boots.velocity.X;
    Call(boots, "HorizontalMovement");
    Check(boots.velocity.X > 0 && boots.velocity.X < fast, "the released input hands braking back to native slowdown");
    barefoot.velocity = Vector2.Zero;
    Check(DirectionAt(barefoot, 7, 6) > 0, "a tight approach still advances inside the default horizontal tolerance");

    // Walk owns no task here. The actual companion entry should request the same route on a platform.
    owner.position = platformFeet - new Vector2(owner.width / 2f, owner.height);
    owner.velocity = Vector2.Zero;
    actor.releaseJump = true;
    Order("跟随我");
    Step();
    Check(actor.controlJump && TaskState().GetProperty("actor").GetProperty("route").GetProperty("motion").GetString() == "Jump",
        "the follow entry uses the shared platform route rather than a separate jump controller");
    Order("停止");

    const int platformTestLeft = 109, platformTestRight = 117;
    int lowPlatformRow = groundRow - 3;
    for (int x = platformTestLeft; x <= platformTestRight; x++)
    {
        ConstructionTile(x, groundRow, TileID.Dirt);
        if (x <= 112 || x >= 115)
            ConstructionTile(x, x <= 112 ? lowPlatformRow : platformRow, TileID.Platforms);
    }
    Vector2 highFeet = new(116 * 16 + 8, platformRow * 16);
    Vector2 lowFeet = new(112 * 16 + 8, lowPlatformRow * 16);
    owner.position = lowFeet - new Vector2(owner.width / 2f, owner.height);
    PutFeet(highFeet);
    actor.velocity = owner.velocity = Vector2.Zero;
    actor.releaseJump = true;
    Order("跟随我");
    Step();
    JsonElement CurrentRoute() => TaskState().GetProperty("actor").GetProperty("route");
    Check(CurrentRoute().GetProperty("motion").GetString() == "Jump" && actor.controlJump,
        $"follow starts a jump from the six-tile platform toward the left three-tile platform ({CurrentRoute()})");
    void LandInPlatformGap()
    {
        PutFeet(new Vector2(114 * 16 + 8, highFeet.Y + 24));
        actor.velocity = new Vector2(0, 4);
        Step();
        for (int i = 0; i < 24 && actor.velocity.Y != 0; i++)
        {
            actor.velocity = Collision.TileCollision(actor.position, new Vector2(0, 4), actor.width, actor.height);
            actor.position += actor.velocity;
        }
        Check(actor.Bottom.Y == groundRow * 16 && actor.velocity.Y == 0,
            "native collision lands the missed jump on solid ground in the platform gap");
        actor.releaseJump = true;
        Step();
    }
    LandInPlatformGap();
    Check(CurrentRoute().GetProperty("motion").GetString() == "Jump" && actor.controlJump,
        $"the original follow replans from the actual grounded landing toward the lower platform ({CurrentRoute()})");
    LandInPlatformGap();
    Check(CurrentRoute().GetProperty("reason").GetString() == "landing_missed" && !actor.controlJump,
        "a repeated miss stops the original route instead of starting an endless jump loop");
    Order("停止");
    for (int x = platformTestLeft; x <= platformTestRight; x++)
    {
        Tile floor = Terraria.Main.tile[x, groundRow];
        floor.HasTile = false;
        if (x <= 112 || x >= 115)
        {
            Tile platform = Terraria.Main.tile[x, x <= 112 ? lowPlatformRow : platformRow];
            platform.HasTile = false;
        }
    }

    // Saved terrain: two empty columns between three lower and eight upper platform tiles.
    const int lowerStart = 107, upperRow = 41;
    for (int x = 0; x <= 12; x++)
    {
        ConstructionTile(lowerStart + x, upperRow + 5, TileID.Dirt);
        if (x < 3 || x >= 5)
            ConstructionTile(lowerStart + x, x < 3 ? upperRow + 2 : upperRow, TileID.Platforms);
    }
    float ledgeOrigin = lowerStart * 16;
    Vector2 initialUpperFeet = new(ledgeOrigin + 112, upperRow * 16);
    Vector2 destinationFeet = new(ledgeOrigin + 24, (upperRow + 2) * 16);
    var savedRun = (actor.maxRunSpeed, actor.accRunSpeed, actor.runAcceleration,
        actor.runSlowdown, actor.gfxOffY, actor.stepSpeed);
    actor.maxRunSpeed = actor.accRunSpeed = 3;
    actor.runAcceleration = 0.08f;
    actor.runSlowdown = 0.2f;
    (Vector2 Landing, int Held, float Peak, bool WalkedFirst) TracePlatformCrossing(Vector2 origin, Vector2 target, float speed = 0)
    {
        PutFeet(origin);
        owner.position = target - new Vector2(owner.width / 2f, owner.height);
        owner.velocity = Vector2.Zero;
        actor.velocity = new Vector2(speed, 0);
        actor.jump = 0;
        actor.releaseJump = true;
        actor.gravity = 0.4f;
        Player.jumpSpeed = 5.01f;
        Player.jumpHeight = 15;
        Call(actor, "JumpMovement");
        Order("跟随我");
        Step();
        bool walkedFirst = actor.controlLeft && !actor.controlJump && CurrentRoute().GetProperty("motion").GetString() == "Walk";
        int held = 0;
        float peak = 0;
        bool leftOrigin = false;
        for (int tick = 0; tick < 160; tick++)
        {
            if (actor.controlJump) held++;
            Call(actor, "JumpMovement");
            Call(actor, "HorizontalMovement");
            actor.velocity.Y += actor.gravity;
            Call(actor, "DryCollision", false, false);
            Call(actor, "SlopingCollision", false, false);
            peak = Math.Max(peak, origin.Y - actor.Bottom.Y);
            leftOrigin |= actor.velocity.Y != 0;
            if (leftOrigin && actor.velocity.Y == 0) break;
            Step();
        }
        Order("停止");
        return (actor.Bottom, held, peak, walkedFirst);
    }
    bool OnLowerPlatform(Vector2 feet) => feet.Y == destinationFeet.Y && feet.X >= ledgeOrigin && feet.X < ledgeOrigin + 48;
    var walkOff = TracePlatformCrossing(initialUpperFeet, destinationFeet);
    Check(OnLowerPlatform(walkOff.Landing) && walkOff.Held == 0 && walkOff.Peak == 0,
        $"the saved two-tile gap allows a native walk off the upper platform ({walkOff})");
    var turnFirst = TracePlatformCrossing(initialUpperFeet, destinationFeet, speed: 3);
    Check(turnFirst.WalkedFirst && OnLowerPlatform(turnFirst.Landing),
        $"cross-platform follow turns on the upper platform before crossing when moving away from the ledge ({turnFirst})");
    var climb = TracePlatformCrossing(destinationFeet + new Vector2(16, 0), initialUpperFeet - new Vector2(24, 0));
    Check(climb.Landing.Y == initialUpperFeet.Y && climb.Landing.X >= ledgeOrigin + 80 &&
        climb.Held > 0 && climb.Peak >= 32,
        $"the reverse crossing lands on the right platform two tiles above the left ({climb})");
    Tile leadingPlatform = Terraria.Main.tile[lowerStart + 5, upperRow];
    leadingPlatform.HasTile = false;
    var shortCrossing = TracePlatformCrossing(initialUpperFeet - new Vector2(16, 0), destinationFeet + new Vector2(16, 0));
    Check(OnLowerPlatform(shortCrossing.Landing) && shortCrossing.Held > 0 && shortCrossing.Peak is > 0 and < 64,
        $"a wider gap still needs a jump and lands below with a short hold ({shortCrossing})");
    (actor.maxRunSpeed, actor.accRunSpeed, actor.runAcceleration, actor.runSlowdown, actor.gfxOffY, actor.stepSpeed) = savedRun;
    for (int x = 0; x <= 12; x++)
    {
        Tile floor = Terraria.Main.tile[lowerStart + x, upperRow + 5];
        floor.HasTile = false;
        if (x < 3 || x >= 5)
        {
            Tile platform = Terraria.Main.tile[lowerStart + x, x < 3 ? upperRow + 2 : upperRow];
            platform.HasTile = false;
        }
    }
    PutFeet(groundFeet);
    owner.position = platformFeet - new Vector2(owner.width / 2f, owner.height);

    int chosenDrop = 175;
    Item DropAt(int slot, Vector2 position) => Terraria.Main.item[slot] = new Item(ItemID.Wood) { active = true, stack = 4,
        position = position, width = 12, height = 12, playerIndexTheItemIsReservedFor = actor.whoAmI };
    Tile halfBrick = Terraria.Main.tile[testColumn + 1, groundRow - 1];
    halfBrick.HasTile = true;
    halfBrick.TileType = TileID.Dirt;
    halfBrick.IsHalfBlock = true;
    Vector2 raisedFeet = groundFeet + new Vector2(16, -8);
    DropAt(chosenDrop, raisedFeet + new Vector2(-6, -12));
    var countPickup = asm.GetType("TerrariaPlayerAgent.Common.MultiplayerPickup")!.GetMethod("Count", all)!;
    int WoodCount(Player player) => (int)countPickup.Invoke(null, [player, ItemID.Wood])!;

    const int pickupRow = 76, pickupBench = 100;
    for (int x = 87; x <= 113; x++) ConstructionTile(x, pickupRow, TileID.Dirt);
    Vector2 pickupStart = new(pickupBench * 16 - 100, pickupRow * 16);
    var oldMovement = (actor.maxRunSpeed, actor.accRunSpeed, actor.runAcceleration, actor.runSlowdown);
    void ResetPickupRun()
    {
        Order("停止");
        PutFeet(pickupStart);
        actor.velocity = Vector2.Zero;
        actor.maxRunSpeed = actor.accRunSpeed = 3;
        actor.runAcceleration = 0.08f;
        actor.runSlowdown = 0.2f;
        actor.itemAnimation = actor.itemTime = 0;
    }
    Item GroundWood(float x) => DropAt(chosenDrop, new Vector2(pickupStart.X + x - 6, pickupStart.Y - 12));
    bool DriveNativePickup(Item drop)
    {
        bool jumped = false;
        for (int i = 0; i < 160 && TaskState().GetProperty("worldWork").ValueKind != JsonValueKind.Null; i++)
        {
            Step();
            jumped |= actor.controlJump;
            Call(actor, "JumpMovement");
            Call(actor, "HorizontalMovement");
            actor.velocity.Y += actor.gravity;
            Call(actor, "DryCollision", false, false);
            Call(actor, "SlopingCollision", false, false);
            Call(actor, "GrabItems", actor.whoAmI);
            if (drop.active && ReferenceEquals(drop, Terraria.Main.item[chosenDrop])) drop.UpdateItem(chosenDrop);
        }
        return jumped;
    }
    ResetPickupRun();
    Item leftWood = GroundWood(-48);
    Item rightWood = DropAt(chosenDrop + 1, new Vector2(pickupStart.X + 42, pickupStart.Y - 12));
    rightWood.stack = 6;
    Check(Goal("帮我把左边那堆木材捡起来", out string spokenPickup) is true &&
        TaskState().GetProperty("pickup").GetProperty("slot").GetInt32() == chosenDrop,
        $"spoken direction uniquely selects the left pile ({spokenPickup})");
    Order("停止");
    Check(Goal("捡木材", out string whichPile) is false &&
        whichPile.Contains("第1堆") && whichPile.Contains("第2堆") && whichPile.Contains("左") && whichPile.Contains("右"),
        $"an ambiguous request lists directly answerable piles ({whichPile})");
    Order("第2堆");
    Check(TaskState().GetProperty("pickup").GetProperty("slot").GetInt32() == chosenDrop + 1,
        "a short clarification binds only the selected ground item");
    int beforeClarifiedPickup = WoodCount(actor);
    rightWood.position = actor.position;
    Call(actor, "GrabItems", actor.whoAmI);
    Step();
    Check(WoodCount(actor) == beforeClarifiedPickup + 6 && leftWood.active && leftWood.stack == 4,
        "native pickup credits only the chosen pile and leaves the other one in place");
    DropAt(chosenDrop + 1, new Vector2(pickupStart.X + 42, pickupStart.Y - 12));
    Check(Goal("捡木材", out _) is false, "a new ambiguity takes a fresh observation");
    var newDrop = DropAt(chosenDrop + 1, new Vector2(pickupStart.X + 42, pickupStart.Y - 12));
    Check(Goal("第2堆", out _) is false && newDrop.active && TaskState().GetProperty("worldWork").ValueKind == JsonValueKind.Null,
        "the answer cannot authorize a replacement item in the same ground slot");
    Check(Goal("捡木材", out _) is false, "the replaced pile can appear in a new clarification");
    Order("停止");
    Check(Goal("第2堆", out _) is false && newDrop.active, "stopping invalidates the pending choice");
    Check(Goal("捡木材", out _) is false, "ambiguous pickup can be asked again after a stop");
    Step(1800);
    Check(Goal("第2堆", out _) is false && newDrop.active, "expired clarification cannot start a pickup");
    Terraria.Main.item[chosenDrop + 1] = new Item();

    ResetPickupRun();
    ConstructionTile(pickupBench, pickupRow - 1, TileID.WorkBenches);
    ConstructionTile(pickupBench + 1, pickupRow - 1, TileID.WorkBenches);
    Item shiftedWood = GroundWood(124);
    Order("拾取木材");
    Step();
    shiftedWood.position.X += 20;
    Step();
    var shiftedPickup = TaskState().GetProperty("pickup");
    Check(shiftedPickup.GetProperty("approaches").GetInt32() == 1,
        $"a small shift out from beneath the bench stays on the same ground approach ({shiftedPickup})");

    ResetPickupRun();
    Item bait = GroundWood(100);
    int woodBeforeWalk = WoodCount(actor);
    Order("拾取木材");
    bool jumpedForWood = DriveNativePickup(bait);
    var walkedPickup = TaskState().GetProperty("lastWorldWork");
    Check(WoodCount(actor) == woodBeforeWalk + 4 && !jumpedForWood &&
        walkedPickup.GetProperty("evidence").GetProperty("approaches").GetInt32() == 1,
        $"ground wood beneath a workbench is picked up with one walking approach (jumped={jumpedForWood}, {walkedPickup})");
    Tile firstBench = Terraria.Main.tile[pickupBench, pickupRow - 1];
    Tile secondBench = Terraria.Main.tile[pickupBench + 1, pickupRow - 1];
    firstBench.HasTile = secondBench.HasTile = false;

    ResetPickupRun();
    Item driftingWood = GroundWood(188);
    int woodBeforeDrift = WoodCount(actor);
    Order("拾取木材");
    Step();
    driftingWood.position.X += 12;
    DriveNativePickup(driftingWood);
    var edgePickup = TaskState().GetProperty("lastWorldWork");
    Check(WoodCount(actor) == woodBeforeDrift + 4 &&
        edgePickup.GetProperty("reasonCode").GetString() == "pickup_confirmed",
        $"a small drift past the discovery boundary preserves pickup of the same drop ({edgePickup})");

    ResetPickupRun();
    Item escapedWood = GroundWood(188);
    Order("拾取木材");
    Step();
    escapedWood.position.X += 80;
    Step();
    Check(TaskState().GetProperty("lastWorldWork").GetProperty("reasonCode").GetString() == "drop_out_of_range",
        "the accepted drop still fails if it moves outside the bounded local approach");
    Order("停止");
    (actor.maxRunSpeed, actor.accRunSpeed, actor.runAcceleration, actor.runSlowdown) = oldMovement;
    for (int x = 87; x <= 113; x++)
    {
        Tile pickupFloor = Terraria.Main.tile[x, pickupRow];
        pickupFloor.HasTile = false;
    }
    PutFeet(groundFeet);
    actor.velocity = Vector2.Zero;
    DropAt(chosenDrop, raisedFeet + new Vector2(-6, -12));

    int beforeGrab = WoodCount(actor);
    actor.itemAnimation = actor.itemTime = 0;
    Order($"拾取 #{chosenDrop}");
    Step();
    Check(TaskState().GetProperty("worldWork").GetProperty("kind").GetString() == "pickup" &&
        TaskState().GetProperty("pickup").GetProperty("received").GetInt32() == 0,
        "raised loot starts the shared lifecycle without credit before a native pickup");
    PutFeet(raisedFeet);
    Call(actor, "GrabItems", actor.whoAmI);
    Order("停止");
    var collectedDrop = TaskState().GetProperty("lastWorldWork");
    Check(WoodCount(actor) == beforeGrab + 4 && collectedDrop.GetProperty("status").GetString() == "succeeded" &&
        collectedDrop.GetProperty("evidence").GetProperty("received").GetInt32() == 4,
        "native grab on a half-brick confirms the transfer even when stop arrives before the next task update");

    DropAt(chosenDrop, actor.Center);
    Order($"拾取 #{chosenDrop}");
    DropAt(chosenDrop, actor.Center);
    Step();
    Check(TaskState().GetProperty("lastWorldWork").GetProperty("reasonCode").GetString() == "drop_changed" &&
        WoodCount(actor) == beforeGrab + 4, "a reused drop slot with the same item type cannot inherit an order");

    var contestedLoot = DropAt(chosenDrop, actor.Center);
    int humanWood = WoodCount(owner);
    Order($"拾取 #{chosenDrop}");
    Terraria.Main.item[chosenDrop] = (Item)Call(owner, "PickupItem", owner.whoAmI, chosenDrop, contestedLoot)!;
    Step();
    Check(WoodCount(owner) == humanWood + 4 && WoodCount(actor) == beforeGrab + 4 &&
        TaskState().GetProperty("lastWorldWork").GetProperty("evidence").GetProperty("received").GetInt32() == 0,
        "a human pickup never supplies AI progress");

    var relocatedLoot = DropAt(chosenDrop, actor.Center);
    Order($"拾取 #{chosenDrop}");
    Step();
    relocatedLoot.position.X -= 36;
    Step();
    Check(TaskState().GetProperty("pickup").GetProperty("approaches").GetInt32() == 2,
        "the same relocated drop is replanned within the original order");
    Order("等候");
    relocatedLoot.position = actor.Center;
    Call(actor, "GrabItems", actor.whoAmI);
    Check(TaskState().GetProperty("lastWorldWork").GetProperty("status").GetString() == "cancelled" &&
        TaskState().GetProperty("lastWorldWork").GetProperty("evidence").GetProperty("received").GetInt32() == 0,
        "natural loot after replacement cannot change the cancelled pickup result");

    var inventoryBeforeFull = (Item[])actor.inventory.Clone();
    for (int i = 0; i < 50; i++) actor.inventory[i] = new Item(ItemID.StoneBlock) { stack = 9999 };
    DropAt(chosenDrop, actor.Center);
    Order($"拾取 #{chosenDrop}");
    Step();
    Check(TaskState().GetProperty("lastWorldWork").GetProperty("reasonCode").GetString() == "inventory_full" &&
        Terraria.Main.item[chosenDrop].stack == 4, "full inventory leaves the drop intact");
    Array.Copy(inventoryBeforeFull, actor.inventory, actor.inventory.Length);

    PutFeet(groundFeet);
    Terraria.Main.item[chosenDrop].position = actor.Center;
    Terraria.Main.npc[1] = threat;
    threat.active = true;
    threat.life = 50;
    threat.damage = 7;
    threat.position = actor.Center - threat.Size / 2;
    threat.velocity = Vector2.Zero;
    Order($"拾取 #{chosenDrop}");
    Step();
    var threatenedPickup = TaskState().GetProperty("lastWorldWork");
    Check(threatenedPickup.GetProperty("reasonCode").GetString() == "hostile" &&
        Terraria.Main.item[chosenDrop].stack == 4, "impending contact ends pickup without silently resuming after defense");
    threat.active = false;
    Terraria.Main.item[chosenDrop] = new Item();
    Order("停止");
    PutFeet(groundFeet);

    Pipe("host-heartbeat");
    Order("跟随我");
    Order("让模型拾取木材");
    var delegatedPickup = Poll();
    var catalog = Pipe("skill-list", delegatedPickup, extra: new() { ["version"] = 1 });
    Check(Accepted(catalog) && catalog.GetProperty("skills").EnumerateArray().Count(entry =>
        entry.GetProperty("allowed").GetBoolean() && entry.GetProperty("mode").GetString() != "read") == 1 &&
        delegatedPickup.GetProperty("pickupItemType").GetInt32() == ItemID.Wood,
        "skill discovery exposes only the write operation scoped to the player goal");
    Check(!Accepted(Pipe("skill-list", delegatedPickup, extra: new() { ["version"] = 2 })) &&
        !Accepted(Skill("unknown", delegatedPickup, new { })) &&
        !Accepted(Skill("query_recipe", delegatedPickup, new { item_id = true })) &&
        !Accepted(Skill("query_recipe", delegatedPickup, new { item_id = int.MaxValue })) &&
        !Accepted(Skill("query_state", delegatedPickup, new { extra = true })) &&
        !Accepted(Skill("craft_item", delegatedPickup, new { item_id = ItemID.WoodenSword, quantity = 1 })),
        "unsupported versions, unknown skills, malformed arguments and unauthorized writes are refused");
    Check(Accepted(Skill("query_state", delegatedPickup, new { })) &&
        Accepted(Skill("query_inventory", delegatedPickup, new { })) &&
        Accepted(Skill("query_recipe", delegatedPickup, new { item_id = ItemID.WoodenSword })) &&
        !Skill("query_facilities", delegatedPickup, new { }).GetProperty("data").GetRawText().Contains("stock") &&
        Activity().Contains("跟随"), "structured reads preserve local work and do not disclose chest contents");

    JsonElement ObserveDrops() => Skill("query_nearby_items", delegatedPickup, new { }).GetProperty("data");
    for (int i = 0; i < 12; i++)
        Terraria.Main.item[chosenDrop + 1 + i] = new Item(ItemID.Gel) { stack = 2, active = true, position = actor.Center };
    var emptyObservation = ObserveDrops();
    Check(!emptyObservation.GetProperty("hasAuthorizedDrop").GetBoolean() &&
        emptyObservation.GetProperty("items").GetArrayLength() == 12 && Activity().Contains("跟随"),
        "a full list of unrelated drops still proves absence without taking over follow");
    Check(Accepted(Pipe("goal-result", delegatedPickup, "failed", new() { ["summary"] = "附近没有找到掉落的木材。" })) &&
        Activity().Contains("跟随") && TaskState().GetProperty("worldWork").ValueKind == JsonValueKind.Null,
        "a non-applied pickup report closes only the pending goal and preserves follow");
    Order("让模型拾取木材");
    delegatedPickup = Poll();
    JsonElement pickupState = Pipe("status", delegatedPickup).GetProperty("state");
    Check(delegatedPickup.TryGetProperty("actorSlot", out JsonElement pickupActorSlot) &&
        pickupActorSlot.GetInt32() == pickupState.GetProperty("actor").GetProperty("slot").GetInt32() &&
        delegatedPickup.GetProperty("actorGeneration").GetInt32() == pickupState.GetProperty("actor").GetProperty("generation").GetInt32() &&
        delegatedPickup.GetProperty("stopRevision").GetInt64() == pickupState.GetProperty("stopRevision").GetInt64(),
        "the built-in host can match the delegated pickup poll to the real server status before asking the model");
    DropAt(chosenDrop, actor.Center + new Vector2(24, 0));
    var boundedObservation = ObserveDrops();
    Check(boundedObservation.GetProperty("hasAuthorizedDrop").GetBoolean() &&
        boundedObservation.GetProperty("items").EnumerateArray().All(item => item.GetProperty("type").GetInt32() != ItemID.Wood),
        "an authorized drop beyond the twelve references still counts as present");
    for (int i = 1; i < 12; i++) Terraria.Main.item[chosenDrop + 1 + i] = new Item();
    Terraria.Main.item[chosenDrop + 1] = new Item(ItemID.Gel) { stack = 2, active = true, position = actor.Center };
    JsonElement Nearby() => Skill("query_nearby_items", delegatedPickup, new { }).GetProperty("data").GetProperty("items");
    string Target(JsonElement list, int type) => list.EnumerateArray().First(item => item.GetProperty("type").GetInt32() == type)
        .GetProperty("target_id").GetString()!;
    var nearby = Nearby();
    string staleTarget = Target(nearby, ItemID.Wood);
    Check(Skill("pickup_item", delegatedPickup, new { target_id = Target(nearby, ItemID.Gel) })
        .GetProperty("reasonCode").GetString() == "not_authorized", "an observed drop cannot expand pickup authorization");
    DropAt(chosenDrop, actor.Center);
    Check(Skill("pickup_item", delegatedPickup, new { target_id = staleTarget }).GetProperty("reasonCode").GetString() == "stale_target",
        "server references reject a new object reusing the same slot and type");
    string expiredTarget = Target(Nearby(), ItemID.Wood);
    Step(1800);
    Check(Skill("pickup_item", delegatedPickup, new { target_id = expiredTarget }).GetProperty("reasonCode").GetString() == "stale_target",
        "an expired reference is rejected even while the same object still exists");
    string authorizedTarget = Target(Nearby(), ItemID.Wood);
    int pickupBalance = WoodCount(actor);
    var acceptedPickup = Skill("pickup_item", delegatedPickup, new { target_id = authorizedTarget });
    Check(Accepted(acceptedPickup) && acceptedPickup.GetProperty("task").GetProperty("status").GetString() == "accepted" &&
        Accepted(Skill("pickup_item", delegatedPickup, new { target_id = authorizedTarget })) &&
        !Accepted(Pipe("goal-result", delegatedPickup, "succeeded")) && WoodCount(actor) == pickupBalance,
        "a repeated pickup start returns acceptance without another task or a fabricated commit");
    Call(actor, "GrabItems", actor.whoAmI);
    Order("停止");
    var settledPickup = SkillTask("skill-status", delegatedPickup).GetProperty("task");
    Check(settledPickup.GetProperty("status").GetString() == "succeeded" &&
        settledPickup.GetProperty("evidence").GetProperty("received").GetInt32() == 4 && WoodCount(actor) == pickupBalance + 4 &&
        Accepted(SkillTask("skill-cancel", delegatedPickup)) &&
        !Accepted(Skill("pickup_item", delegatedPickup, new { target_id = authorizedTarget })),
        "a player stop after native entry leaves the exact pickup receipt and rejects write replay");
    Field(lease, "lastHeartbeat", Environment.TickCount64 - 15000);
    Check(Accepted(Pipe("host-heartbeat")) && !Accepted(SkillTask("skill-status", delegatedPickup)),
        "a renewed host with identical session text cannot retrieve old structured receipts");
    Terraria.Main.item[chosenDrop + 1] = new Item();

    var requestType = asm.GetType("TerrariaPlayerAgent.Common.CraftingRequest")!;
    int[] ResolveItem(string name) => (int[])requestType.GetMethod("ResolveItem", all)!.Invoke(null, [name])!;
    var surfaceType = asm.GetType("TerrariaPlayerAgent.Common.SurfaceMining")!;
    object? Ore(string text) => surfaceType.GetMethod("Parse", all)!.Invoke(null, [text, new Point(testColumn, groundRow)]);
    object? iron = Ore("挖铁矿石");
    var pickups = asm.GetType("TerrariaPlayerAgent.Common.MultiplayerPickup")!;
    int raisedDropIndex = 174;
    Terraria.Main.item[raisedDropIndex] = new Item(ItemID.Wood) { active = true, stack = 4,
        position = actor.Center + new Vector2(170, -20) };
    int pickup = (int)pickups.GetMethod("Resolve", all)!.Invoke(null, [actor, "捡起地上的木材", null, null])!;
    Check(ResolveItem("次级治疗药水") is [ItemID.LesserHealingPotion] &&
        ResolveItem("生命水晶") is [ItemID.LifeCrystal] &&
        iron != null && (int)Property(iron, "ItemType")! == ItemID.IronOre && pickup == raisedDropIndex,
        $"Chinese survival and ore names resolve against native item IDs and nearby wood is found (pickup={pickup})");

    TerrainTestSideOre();
    void TerrainTestSideOre()
    {
        Terraria.Main.worldSurface = groundRow;
        Terraria.Main.tileSolid[TileID.Iron] = true;
        Tile ore = Terraria.Main.tile[testColumn + 5, groundRow];
        ore.TileType = TileID.Iron;
        ore.HasTile = true;
        ore.WallType = WallID.DirtUnsafe;
        Tile cap = Terraria.Main.tile[testColumn + 5, groundRow - 1];
        cap.TileType = TileID.Stone;
        cap.HasTile = true;
        Check((bool)Call(iron!, "Allows", testColumn + 5, groundRow)!,
            "a side-exposed iron vein under stone with a natural dirt wall is a mining candidate");
        ore.RedWire = true;
        Check(!(bool)Call(iron!, "Allows", testColumn + 5, groundRow)!,
            "mining still protects wired terrain");
    }

    var fightType = asm.GetType("TerrariaPlayerAgent.Common.LocalCombat")!;
    var farDummy = new NPC { active = true, life = 1000, width = 20, height = 42 };
    actor.position = new Vector2(20 * 16, 116 * 16 - 42);
    farDummy.position = actor.position + new Vector2(192, -64);
    bool Aimed(int weapon) => (bool)fightType.GetMethod("CanAimAt", all)!.Invoke(null, [actor, farDummy, weapon, 1])!;
    Check(Aimed(ItemID.WoodenBow) && Aimed(ItemID.AmethystStaff),
        "an unobstructed twelve-tile ranged target with a four-tile height difference remains eligible");

    for (int x = 18; x <= 48; x++) ConstructionTile(x, 116, TileID.Dirt);
    const int rangedDummySlot = 70;
    farDummy.whoAmI = rangedDummySlot;
    farDummy.type = farDummy.netID = NPCID.TargetDummy;
    Terraria.Main.npc[rangedDummySlot] = farDummy;
    var dummyCombat = (Terraria.ModLoader.GlobalNPC)New("CombatHitProbe");
    typeof(Terraria.ModLoader.GlobalType<Terraria.ModLoader.GlobalNPC>).GetProperty("PerEntityIndex", all)!
        .SetValue(dummyCombat, (short)0);
    Field(farDummy, "_globals", new[] { dummyCombat });
    Call(dummyCombat, "OnSpawn", farDummy, null);
    actor.position = new Vector2(28 * 16, 116 * 16 - actor.height);
    Vector2 beforeRetreat = actor.position;
    farDummy.position = actor.position + new Vector2(232, 0);
    actor.inventory[5] = new Item(ItemID.WoodenBow);
    actor.inventory[54] = new Item(ItemID.WoodenArrow) { stack = 3 };
    actor.selectedItem = 5;
    actor.velocity = Vector2.Zero;
    actor.itemAnimation = actor.itemTime = 0;
    actor.releaseUseItem = true;
    Order("站远一点，再用木弓射击傀儡");
    Step();
    Check(actor.controlLeft && !actor.controlUseItem,
        $"a bow command near the range cap starts a shorter retreat before shooting ({Activity()})");
    for (int i = 0; i < 35 && !actor.controlUseItem; i++)
    {
        Vector2 move = new(actor.controlLeft ? -2 : actor.controlRight ? 2 : 0, 0);
        actor.velocity = Collision.TileCollision(actor.position, move, actor.width, actor.height);
        actor.position += actor.velocity;
        Step();
    }
    Check(actor.controlUseItem && beforeRetreat.X - actor.position.X is >= 8 and < 32 && Aimed(ItemID.WoodenBow),
        "the bow releases its shot only after actual retreat to a legal station");
    foreach (var projectile in Terraria.Main.projectile) projectile.active = false;
    Call(actor, "ItemCheck_Inner");
    Check(actor.inventory[54].stack == 2 && Terraria.Main.projectile.Any(p => p.active && p.owner == actor.whoAmI &&
        p.type == ProjectileID.WoodenArrowFriendly && p.velocity.X > 0),
        "the retreat is followed by a native shot in the correct direction and spends one arrow");
    FinishItemUse();
    Order("停止");
    actor.position = beforeRetreat;
    actor.velocity = Vector2.Zero;
    farDummy.position = actor.position + new Vector2(250, 0);
    Order("站远一点，再用木弓射击傀儡");
    Step();
    Check(!actor.controlLeft && !actor.controlRight && !actor.controlUseItem && actor.inventory[54].stack == 2 &&
        ((string)Call(tasks, "DescribeActivity")!).Contains("超出当前远程武器的尝试距离"),
        "a bow command with no room for a meaningful retreat stops without moving or spending arrows");

    for (int x = 49; x <= 58; x++) ConstructionTile(x, 116, TileID.Dirt);
    void SetupOrdinaryShot(int weapon, int distance)
    {
        Order("停止");
        actor.position = beforeRetreat;
        actor.velocity = Vector2.Zero;
        actor.statMana = 40;
        actor.itemAnimation = actor.itemTime = 0;
        actor.releaseUseItem = true;
        actor.inventory[5] = new Item(weapon);
        actor.inventory[54] = new Item(ItemID.WoodenArrow) { stack = 3 };
        actor.selectedItem = 5;
        farDummy.position = actor.position + new Vector2(distance, 0);
        farDummy.life = farDummy.lifeMax = 1000;
        farDummy.immune[actor.whoAmI] = 0;
        foreach (var projectile in Terraria.Main.projectile) projectile.active = false;
    }
    bool FireAndAdvanceNativeProjectile()
    {
        Call(actor, "ItemCheck_Inner");
        var projectile = Terraria.Main.projectile.First(p => p.active && p.owner == actor.whoAmI);
        for (int tick = 0; tick < 75 && projectile.active && farDummy.immune[actor.whoAmI] == 0; tick++)
            projectile.Update(projectile.whoAmI);
        return farDummy.immune[actor.whoAmI] > 0 || farDummy.life < 1000;
    }

    var observedCombat = (List<object>)demo.GetType().GetField("combatEvents", all)!.GetValue(demo)!;
    var hitHook = typeof(Terraria.ModLoader.NPCLoader).GetField("HookOnHitByProjectile", all)!.GetValue(null)!;
    var hitGlobals = hitHook.GetType().GetField("hookGlobals", all)!;
    var hitGlobalsByType = hitHook.GetType().GetField("hookGlobalsByType", all)!;
    object? originalHitGlobals = hitGlobals.GetValue(hitHook), originalHitGlobalsByType = hitGlobalsByType.GetValue(hitHook);
    var dummyHitGlobals = new Terraria.ModLoader.GlobalNPC[NPCID.Count][];
    Array.Fill(dummyHitGlobals, Array.Empty<Terraria.ModLoader.GlobalNPC>());
    dummyHitGlobals[NPCID.TargetDummy] = [dummyCombat];
    hitGlobals.SetValue(hitHook, new[] { dummyCombat });
    hitGlobalsByType.SetValue(hitHook, dummyHitGlobals);
    int CopperHitsAfter(int sequence) => observedCombat.Select(entry => JsonSerializer.SerializeToElement(entry))
        .Count(entry => entry.GetProperty("kind").GetString() == "projectile-hit" &&
            entry.GetProperty("npc").GetInt32() == farDummy.whoAmI &&
            entry.GetProperty("item").GetInt32() == ItemID.CopperShortsword &&
            entry.GetProperty("attackSequence").GetInt32() > sequence);
    int CombatSequence() => (int)Property(demo, "AttackSequence")!;
    var copperLaunches = new List<(ulong Tick, int Animation, int Cooldown)>();
    void StepCopperCombat()
    {
        int previousSequence = CombatSequence();
        Step();
        bool ordered = CombatSequence() != previousSequence;
        if (ordered) Check(actor.controlUseItem && actor.itemAnimation == 0 && actor.itemTime == 0,
            "each counted copper short sword press waits for the native animation and cooldown");
        Call(actor, "ItemCheck_Inner");
        if (ordered)
        {
            Check(actor.itemAnimation > 0 && actor.itemTime > 0 && Terraria.Main.projectile.Any(p =>
                p.active && p.owner == actor.whoAmI && p.type == actor.HeldItem.shoot &&
                findShot.Invoke(null, [p]) is { } shot && (int)Property(shot, "AttackSequence")! == CombatSequence()),
                "a counted copper short sword press starts a real native stab and item timers");
            copperLaunches.Add((Terraria.Main.GameUpdateCount, actor.itemAnimation, actor.itemTime));
        }
        // The rest of NPC.Update is outside this fixed-target fixture. Preserve its per-update immunity decay.
        if (farDummy.immune[actor.whoAmI] > 0) farDummy.immune[actor.whoAmI]--;
        foreach (var projectile in Terraria.Main.projectile)
            if (projectile.active && projectile.owner == actor.whoAmI) projectile.Update(projectile.whoAmI);
    }

    SetupOrdinaryShot(ItemID.CopperShortsword, 16);
    int beforeThreeStabs = CombatSequence();
    Order("用铜短剑攻击傀儡三次");
    object? countedCombatId = Property(tasks, "CurrentGoalId");
    Check(Goal("用铜短剑攻击傀儡0次", out _) is false && Goal("用铜短剑攻击傀儡二十一次", out _) is false &&
        Equals(Property(tasks, "CurrentGoalId"), countedCombatId),
        "invalid requested hit counts do not take over an accepted combat order");
    for (int i = 0; i < 180; i++) StepCopperCombat();
    string threeStabResult = (string)Call(tasks, "DescribeActivity")!;
    Check(copperLaunches.Count == 3 && CopperHitsAfter(beforeThreeStabs) == 3 &&
        Property(tasks, "CurrentGoalId") == null && threeStabResult.Contains("已命中 3 次"),
        $"the Chinese three-hit order completes exactly three native copper stabs ({copperLaunches.Count} stabs, {CopperHitsAfter(beforeThreeStabs)} hits, {threeStabResult})");
    Check(copperLaunches.Zip(copperLaunches.Skip(1)).All(pair =>
        pair.Second.Tick - pair.First.Tick >= (ulong)Math.Max(pair.First.Animation, pair.First.Cooldown)),
        "consecutive counted stabs consume the native item animation and cooldown between presses");

    SetupOrdinaryShot(ItemID.CopperShortsword, 16);
    copperLaunches.Clear();
    int beforeStoppedStabs = CombatSequence();
    Order("用铜短剑攻击傀儡3次");
    for (int i = 0; i < 60 && CopperHitsAfter(beforeStoppedStabs) == 0; i++) StepCopperCombat();
    Check(copperLaunches.Count == 1 && CopperHitsAfter(beforeStoppedStabs) == 1 && actor.itemAnimation > 0 &&
        Property(tasks, "CurrentGoalId") != null, "stop fixture reaches the first confirmed hit while a three-hit goal and animation remain active");
    Order("停止");
    for (int i = 0; i < 100; i++) StepCopperCombat();
    Check(copperLaunches.Count == 1 && CopperHitsAfter(beforeStoppedStabs) == 1 &&
        !actor.controlUseItem && actor.itemAnimation == 0 && Property(tasks, "CurrentGoalId") == null,
        "stopping mid-command leaves the completed stab intact and never launches the next two");
    hitGlobals.SetValue(hitHook, originalHitGlobals);
    hitGlobalsByType.SetValue(hitHook, originalHitGlobalsByType);

    SetupOrdinaryShot(ItemID.WoodenBow, 20 * 16);
    Call(demo, "Attack", 1, 1, farDummy.Center, null);
    Step();
    Check(!FireAndAdvanceNativeProjectile(), "a native wooden arrow aimed straight drops short of the dummy at twenty tiles");
    foreach (var (weapon, distance) in new[] { (ItemID.WoodenBow, 24 * 16), (ItemID.AmethystStaff, 26 * 16) })
    {
        SetupOrdinaryShot(weapon, distance);
        Order(weapon == ItemID.WoodenBow ? "用木弓攻击傀儡一次" : "用紫晶法杖攻击傀儡一次");
        Step();
        Check(actor.controlUseItem && !actor.controlRight && !actor.controlLeft && FireAndAdvanceNativeProjectile(),
            $"ordinary ordered weapon {weapon} fires and lands its native hit from {distance / 16} tiles");
        Check(weapon == ItemID.WoodenBow ? actor.inventory[54].stack == 2 : actor.statMana < 40,
            "the native ranged hit still consumes the correct weapon resource");
    }
    SetupOrdinaryShot(ItemID.WoodenBow, 24 * 16);
    ConstructionTile(40, 113, TileID.Stone);
    Order("用木弓攻击傀儡一次");
    Step();
    Check(!actor.controlUseItem && actor.inventory[54].stack == 3,
        "an obstruction along the compensated arrow arc prevents a long shot");
    Tile arrowObstruction = Terraria.Main.tile[40, 113];
    arrowObstruction.HasTile = false;
    // Cross the normal goal entry, input arbitration, native item use and projectile update.
    foreach (var (weapon, ammoType, distance) in new[]
    {
        (ItemID.IronShortsword, ItemID.None, 27),
        (ItemID.Spear, ItemID.None, 48),
        (ItemID.EnchantedSword, ItemID.None, 112),
        (ItemID.CobaltRepeater, ItemID.JestersArrow, 128),
        (ItemID.Minishark, ItemID.MusketBall, 128),
        (ItemID.Handgun, ItemID.SilverBullet, 128),
        (ItemID.Shuriken, ItemID.None, 112),
        (ItemID.SpaceGun, ItemID.None, 144),
        (ItemID.BeeGun, ItemID.None, 92),
        (ItemID.BlandWhip, ItemID.None, 52),
        (ItemID.WoodYoyo, ItemID.None, 76)
    })
    {
        SetupOrdinaryShot(weapon, distance);
        ContentSamples.ItemsByType.TryAdd(weapon, new Item(weapon));
        actor.inventory[5].stack = actor.inventory[5].consumable ? 3 : 1;
        actor.inventory[54] = ammoType == ItemID.None ? new Item() : new Item(ammoType) { stack = 20 };
        int itemCount = actor.inventory[5].stack;
        int mana = actor.statMana;
        int cost = actor.GetManaCost(actor.inventory[5]);
        var humanItem = owner.HeldItem;
        Order($"用 #{weapon} 攻击傀儡一次");
        Step();
        Check(actor.controlUseItem, $"goal arms native weapon {weapon} ({Activity()})");
        Call(actor, "ItemCheck_Inner");
        var initialShots = Terraria.Main.projectile.Where(p => p.active && p.owner == actor.whoAmI).ToArray();
        Check(initialShots.Length > 0 && initialShots.All(p => findShot.Invoke(null, [p]) != null),
            $"native weapon {weapon} spawns attributed projectiles");
        for (int tick = 0; tick < 90 && farDummy.life == 1000; tick++)
        {
            Step();
            Call(actor, "ItemCheck_Inner");
            foreach (var projectile in Terraria.Main.projectile)
                if (projectile.active && projectile.owner == actor.whoAmI) projectile.Update(projectile.whoAmI);
        }
        Check(farDummy.life < 1000, $"native projectile from {weapon} damages the bound target");
        if (weapon == ItemID.BlandWhip)
            Check(actor.MinionAttackTargetNPC == farDummy.whoAmI, "the native whip hit sets the actor minion target");
        Check((ammoType == ItemID.None || actor.inventory[54].stack is >= 19 and <= 20) &&
            (cost == 0 || actor.statMana == mana - cost) &&
            (itemCount == 1 || actor.inventory[5].stack == itemCount - 1) &&
            ReferenceEquals(humanItem, owner.HeldItem) && Terraria.Main.myPlayer == 255,
            $"native weapon {weapon} observes resource and actor boundaries");
    }

    SetupOrdinaryShot(ItemID.Handgun, 128);
    actor.inventory[54] = new Item(ItemID.WoodenArrow);
    Check(Goal($"用 #{ItemID.Handgun} 攻击傀儡一次", out _) is false && !actor.controlUseItem,
        "wrong ammo rejects a requested gun without substituting another weapon");
    actor.inventory[54] = new Item(ItemID.MusketBall);
    Order($"用 #{ItemID.Handgun} 攻击傀儡一次");
    Step();
    Call(actor, "ItemCheck_Inner");
    var lastBullet = Terraria.Main.projectile.Single(p => p.active && p.owner == actor.whoAmI);
    Check(actor.inventory[54].IsAir && findShot.Invoke(null, [lastBullet]) != null,
        "the final round remains attributed after native ammo consumption");
    Order("停止");
    actor.itemAnimation = actor.itemTime = 0;
    actor.inventory[54] = new Item(ItemID.SilverBullet) { stack = 3 };
    Order($"用 #{ItemID.Handgun} 攻击傀儡一次");
    Step();
    int beforeOldHit = farDummy.life;
    for (int tick = 0; tick < 60 && lastBullet.active && farDummy.life == beforeOldHit; tick++)
        lastBullet.Update(lastBullet.whoAmI);
    Check(farDummy.life < beforeOldHit && Activity().Contains("已命中 0 次"),
        "an old native bullet may hit but cannot complete a replacement goal");
    Order("停止");
    Check(!actor.controlUseItem, "stop releases the next press before it commits");

    SetupOrdinaryShot(ItemID.Grenade, 96);
    Check(Goal($"用 #{ItemID.Grenade} 攻击傀儡一次", out _) is false &&
        !CanAttack(new Item(ItemID.Dynamite)) && !CanAttack(new Item(ItemID.Sandgun)),
        "native explosive and terrain-placement families never receive an ordinary attack press");

    Projectile StartSpecial(int weapon, int distance, int mana = 100)
    {
        SetupOrdinaryShot(weapon, distance);
        ContentSamples.ItemsByType.TryAdd(weapon, new Item(weapon));
        actor.statMana = mana;
        actor.channel = false;
        actor.reuseDelay = 0;
        Order($"用 #{weapon} 攻击傀儡一次");
        Step();
        Check(actor.controlUseItem, $"17AB native press {weapon} ({Activity()})");
        Call(actor, "ItemCheck_Inner");
        var spawned = Terraria.Main.projectile.FirstOrDefault(p => p.active && p.owner == actor.whoAmI);
        Check(spawned != null && findShot.Invoke(null, [spawned]) != null,
            $"17AB attributed spawn {weapon}, mana={actor.statMana}, buff={actor.HasBuff(actor.HeldItem.buffType)}");
        return spawned!;
    }

    void AdvanceSpecial()
    {
        Step();
        Call(actor, "ItemCheck_Inner");
        actor.slotsMinions = 0;
        actor.numMinions = 0;
        foreach (var p in Terraria.Main.projectile)
            if (p.active && p.owner == actor.whoAmI) p.Update(p.whoAmI);
    }

    // A full world normally creates the shared static immunity rows at startup.
    for (int i = 0; i < Projectile.perIDStaticNPCImmunity.Length; i++)
        Projectile.perIDStaticNPCImmunity[i] ??= new uint[Terraria.Main.maxNPCs];
    int oldMinions = actor.maxMinions, oldTurrets = actor.maxTurrets;
    actor.maxMinions = actor.maxTurrets = 1;
    hitGlobals.SetValue(hitHook, new[] { dummyCombat });
    hitGlobalsByType.SetValue(hitHook, dummyHitGlobals);
    var baby = StartSpecial(ItemID.SlimeStaff, 64, 10);
    Check(baby.minion && actor.HasBuff(actor.HeldItem.buffType) && actor.statMana == 0 &&
        actor.MinionAttackTargetNPC == farDummy.whoAmI && farDummy.life == 1000,
        "17A summon cast has native buff, exact mana debit and target without claiming a hit");
    actor.statMana = 40;
    for (int tick = 0; tick < 120 && farDummy.life == 1000; tick++)
    {
        // No Main.Update in this fixture. Refresh the native buff input from live projectiles.
        actor.ownedProjectileCounts[baby.type] = Terraria.Main.projectile.Count(p =>
            p.active && p.owner == actor.whoAmI && p.type == baby.type);
        actor.UpdateBuffs(actor.whoAmI);
        AdvanceSpecial();
    }
    Check(farDummy.life < 1000 && actor.statMana == 40, $"17A slime hits through native AI ({baby.active}, {baby.Center}, {farDummy.Center}, {actor.slime})");
    Step();
    Check(Property(tasks, "CurrentGoalId") == null && actor.slime && baby.active,
        "17A only the native minion hit completes the bound order");
    hitGlobals.SetValue(hitHook, originalHitGlobals);
    hitGlobalsByType.SetValue(hitHook, originalHitGlobalsByType);
    actor.ownedProjectileCounts[baby.type] = 0;
    Order("停止");
    Check(baby.active && actor.MinionAttackTargetNPC == -1, "17A ordinary stop clears focus but retains the minion");
    int slimeBuff = actor.HeldItem.buffType;
    actor.itemAnimation = actor.itemTime = actor.reuseDelay = 0;
    actor.inventory[5] = new Item(ItemID.BlandWhip);
    farDummy.position = actor.position + new Vector2(52, 0);
    farDummy.immune[actor.whoAmI] = 0;
    Order($"用 #{ItemID.BlandWhip} 攻击傀儡一次");
    Step();
    Call(actor, "ItemCheck_Inner");
    var whip = Terraria.Main.projectile.Single(p => p.active && p.owner == actor.whoAmI && ProjectileID.Sets.IsAWhip[p.type]);
    // Clear the tactical designation so only the native whip hit can restore it.
    actor.MinionAttackTargetNPC = -1;
    int lifeBeforeWhip = farDummy.life;
    for (int tick = 0; tick < 40 && whip.active && farDummy.life == lifeBeforeWhip; tick++)
    {
        Call(actor, "ItemCheck_Inner");
        whip.Update(whip.whoAmI);
    }
    Check(farDummy.life < lifeBeforeWhip && baby.active && baby.OwnerMinionAttackTargetNPC == farDummy,
        "17A native whip hit restores the living minion's focus");
    Order("停手");
    Check(!baby.active && !actor.HasBuff(slimeBuff), "17A cease fire removes the minion and buff");
    Order("允许攻击");
    _ = StartSpecial(ItemID.OpticStaff, 80);
    var twins = Terraria.Main.projectile.Where(p => p.active && p.minion && p.owner == actor.whoAmI).ToArray();
    Check(twins.Length == 2 && twins.All(p => p.minionSlots == 0.5f), "17A optic pair occupies two native half slots");
    actor.maxMinions = 0;
    AdvanceSpecial();
    Check(twins.All(p => !p.active), "17A native update retires over-capacity twins");
    actor.maxMinions = 1;
    actor.ClearBuff(actor.HeldItem.buffType);
    var turret = StartSpecial(ItemID.StaffoftheFrostHydra, 240);
    Check(turret.sentry && actor.statMana == 80, "17A sentry consumes native mana");
    bool fired = false;
    for (int tick = 0; tick < 140; tick++)
    {
        AdvanceSpecial();
        fired |= Terraria.Main.projectile.Any(p => p.active && p.type == ProjectileID.FrostBlastFriendly &&
            p.owner == actor.whoAmI && findShot.Invoke(null, [p]) != null);
    }
    Check(fired, $"17A hydra fires an attributed projectile ({turret.Center}, {turret.ai[0]})");
    Check(turret.active && actor.statMana == 80, "17A full turret capacity prevents recasting");
    Order("停手");
    Check(!turret.active, "17A cease fire retires sentry");
    Order("允许攻击");
    var switched = StartSpecial(ItemID.SlimeStaff, 64);
    Call(tasks, "RevokeCombatForLogisticsSwitch", actor);
    Check(!switched.active && !actor.HasBuff(actor.HeldItem.buffType) && Property(tasks, "CurrentGoalId") == null,
        "17A logistics revocation removes active minion, buff and task");
    var dismissed = StartSpecial(ItemID.SlimeStaff, 64);
    Order("解除召唤");
    Check(!dismissed.active && !(bool)Property(tasks, "HoldFire")!, "17A dismissal does not impose cease fire");
    var abandoned = StartSpecial(ItemID.SlimeStaff, 64);
    Netplay.Clients[0].State = 0;
    Call(demo, "PreUpdatePlayers");
    Netplay.Clients[0].State = 10;
    Check(!abandoned.active && !actor.HasBuff(actor.HeldItem.buffType), "17A controller loss retires summon and buff");

    var claimedMinion = StartSpecial(ItemID.SlimeStaff, 64);
    var realPet = Terraria.Main.projectile[12];
    realPet.SetDefaults(ProjectileID.Puppy);
    realPet.owner = owner.whoAmI;
    realPet.active = true;
    Netplay.Clients[actor.whoAmI].State = 1;
    Call(demo, "PreUpdatePlayers");
    Netplay.Clients[actor.whoAmI].State = 0;
    Check(!claimedMinion.active && realPet.active, "17A slot takeover retires only AI summons");
    realPet.active = false;
    actor.maxMinions = oldMinions;
    actor.maxTurrets = oldTurrets;

    var flail = StartSpecial(ItemID.BallOHurt, 108);
    for (int tick = 0; tick < 10; tick++) AdvanceSpecial();
    Check(!actor.channel && flail.ai[0] != 0, "17B flail spins then launches on release");
    for (int tick = 0; tick < 90 && flail.active; tick++) AdvanceSpecial();
    Check(!flail.active, "17B native flail returns");
    var missile = StartSpecial(ItemID.MagicMissile, 192);
    AdvanceSpecial();
    Check(actor.channel && missile.velocity.X > 0, "17B guided missile follows actor aim");
    Order("原地等我");
    Check(!actor.channel && !missile.active, "17B canceled guidance cannot fire on release");
    var cannon = StartSpecial(ItemID.ChargedBlasterCannon, 192, 400);
    for (int tick = 0; tick < 35; tick++) AdvanceSpecial();
    Check(actor.channel && cannon.ai[0] >= 30 && actor.statMana < 400, "17B cannon charges on native AI clock and pays mana");
    Order("停止");
    AdvanceSpecial();
    Check(!actor.channel && !Terraria.Main.projectile.Any(p => p.active && p.owner == actor.whoAmI),
        "17B cancel leaves no armed cannon or fragments");
    cannon = StartSpecial(ItemID.ChargedBlasterCannon, 192, 400);
    farDummy.life = farDummy.lifeMax = 100000;
    bool laser = false;
    for (int tick = 0; tick < 220 && cannon.active; tick++)
    {
        AdvanceSpecial();
        laser |= Terraria.Main.projectile.Any(p => p.active && p.type == ProjectileID.ChargedBlasterLaser &&
            p.owner == actor.whoAmI && findShot.Invoke(null, [p]) != null);
    }
    Check(laser && !actor.channel && !cannon.active, $"17B native full charge produces beam then ends ({laser}, {cannon.ai[0]}, {actor.channel})");
    var tornado = StartSpecial(ItemID.BookStaff, 160);
    Check(actor.altFunctionUse == 2 && tornado.type != actor.HeldItem.shoot, "17B native BookStaff alternate produces the tornado");
    actor.altFunctionUse = 0;

    actor.yoyoGlove = true;
    var primaryYoyo = StartSpecial(ItemID.WoodYoyo, 76);
    for (int tick = 0; tick < 45 && farDummy.life == 1000; tick++) AdvanceSpecial();
    Check(farDummy.life < 1000 && Terraria.Main.projectile.Any(p => p.active && p != primaryYoyo &&
        p.type == primaryYoyo.type && p.owner == actor.whoAmI && findShot.Invoke(null, [p]) != null),
        "17B native glove creates a second attributed yoyo on hit");
    actor.yoyoGlove = false;

    // Yoyo AI_099_2 gets the live per-actor cursor and performs its own return on stop.
    SetupOrdinaryShot(ItemID.WoodYoyo, 80);
    Order($"用 #{ItemID.WoodYoyo} 攻击傀儡一次");
    Step();
    Call(actor, "ItemCheck_Inner");
    var yoyo = Terraria.Main.projectile.Single(p => p.active && p.owner == actor.whoAmI);
    yoyo.Update(yoyo.whoAmI);
    Check(actor.channel && actor.controlUseItem && findShot.Invoke(null, [yoyo]) != null &&
        Math.Abs(yoyo.ai[0] - farDummy.Center.X) < 2, "the native yoyo follows the held actor cursor");
    farDummy.position.Y -= 16;
    Step();
    Call(actor, "ItemCheck_Inner");
    yoyo.Update(yoyo.whoAmI);
    Check(actor.channel && Math.Abs(yoyo.ai[1] - farDummy.Center.Y) < 2,
        "a held yoyo updates its aim after the target changes height");
    Order("停止");
    Step();
    Call(actor, "ItemCheck_Inner");
    yoyo.Update(yoyo.whoAmI);
    Check(!actor.channel && !actor.controlUseItem && yoyo.ai[0] < 0 && Terraria.Main.myPlayer == 255,
        "stop releases the authorized yoyo into native retraction");
    for (int tick = 0; tick < 60 && yoyo.active; tick++) yoyo.Update(yoyo.whoAmI);
    Check(!yoyo.active, "the stopped yoyo returns and retires through native AI");

    SetupOrdinaryShot(ItemID.WoodYoyo, 80);
    Order($"用 #{ItemID.WoodYoyo} 攻击傀儡一次");
    Step();
    Call(actor, "ItemCheck_Inner");
    var supersededYoyo = Terraria.Main.projectile.Single(p => p.active && p.owner == actor.whoAmI);
    var actorClient = Netplay.Clients[actor.whoAmI];
    int savedState = actorClient.State;
    actorClient.State = 10;
    try
    {
        supersededYoyo.Update(supersededYoyo.whoAmI);
        Check(!supersededYoyo.active, "a connection claiming the old actor slot cannot inherit a controlled yoyo");
    }
    finally { actorClient.State = savedState; }

    SetupOrdinaryShot(ItemID.Shuriken, 96);
    Terraria.Main.blockMouse = false;
    Order($"用 #{ItemID.Shuriken} 攻击傀儡一次");
    Step();
    Call(actor, "ItemCheck_Inner");
    Check(actor.inventory[5].stack == 0 && !Terraria.Main.blockMouse &&
        Terraria.Main.projectile.Any(p => p.active && p.type == ProjectileID.Shuriken && findShot.Invoke(null, [p]) != null),
        "the final throwing item is debited without writing the human mouse gate");

    SetupOrdinaryShot(ItemID.Handgun, 152);
    farDummy.type = farDummy.netID = NPCID.BlueSlime;
    farDummy.damage = 12;
    farDummy.velocity = new Vector2(2, -1);
    actor.inventory[54] = new Item(ItemID.MusketBall) { stack = 20 };
    Order($"用 #{ItemID.Handgun} 攻击蓝史莱姆");
    Step();
    Check(actor.controlUseItem && Property(demo, "AttackAim") is Vector2 lead &&
        lead.X > farDummy.Center.X && lead.Y < farDummy.Center.Y,
        "a moving and rising target gets horizontal and vertical lead through the public goal");
    int launchTick = -1, secondTick = -1;
    int rounds = actor.inventory[54].stack;
    for (int tick = 0; tick < 60 && secondTick < 0; tick++)
    {
        Call(actor, "ItemCheck_Inner");
        if (actor.inventory[54].stack < rounds)
        {
            if (launchTick < 0) launchTick = tick;
            else secondTick = tick;
            rounds = actor.inventory[54].stack;
        }
        if (secondTick < 0) Step();
    }
    Check(launchTick == 0 && secondTick >= actor.HeldItem.useTime && secondTick < 60,
        $"sustained combat repeats at native readiness without waiting for the first hit ({secondTick} ticks)");
    Order("停止");
    for (int tick = 0; tick < 35; tick++)
    {
        Step();
        Call(actor, "ItemCheck_Inner");
    }
    Check(actor.inventory[54].stack == rounds && !actor.controlUseItem,
        "stop releases native repeated attacks without spending another round");

    SetupOrdinaryShot(ItemID.Handgun, 38);
    farDummy.velocity = new Vector2(-4, 0);
    actor.inventory[54] = new Item(ItemID.MusketBall) { stack = 5 };
    Order($"用 #{ItemID.Handgun} 攻击蓝史莱姆");
    Step();
    Check(actor.controlLeft && actor.controlUseItem,
        $"a close advancing enemy produces an owned retreat route and attack input on the same update (L={actor.controlLeft}, R={actor.controlRight}, use={actor.controlUseItem}, {Activity()})");
    Call(actor, "ItemCheck_Inner");
    Check(actor.inventory[54].stack == 4 && Terraria.Main.projectile.Any(p => p.active && p.velocity.X > 0),
        "the native gun fires toward the enemy while movement input points away");
    var savedHumanSlot = owner.selectedItem;
    var savedHumanAmmo = owner.inventory[54];
    Vector2 savedHumanPosition = owner.position;
    int localPlayer = Terraria.Main.myPlayer, mouseX = Terraria.Main.mouseX, mouseY = Terraria.Main.mouseY;
    var humanGun = new Item(ItemID.Handgun);
    try
    {
        Terraria.Main.myPlayer = owner.whoAmI;
        owner.position = actor.position;
        owner.inventory[54] = new Item(ItemID.MusketBall) { stack = 3 };
        Terraria.Main.mouseX = (int)(owner.Center.X - 100 - Terraria.Main.screenPosition.X);
        Terraria.Main.mouseY = (int)(owner.Center.Y - Terraria.Main.screenPosition.Y);
        Call(owner, "ItemCheck_Shoot", owner.whoAmI, humanGun, owner.GetWeaponDamage(humanGun));
        var humanBullet = Terraria.Main.projectile.Single(p => p.active && p.owner == owner.whoAmI);
        Check(owner.inventory[54].stack == 2 && humanBullet.velocity.X < 0 && findShot.Invoke(null, [humanBullet]) == null,
            "a native human gun still aims at its own cursor and consumes its own ammo");
        humanBullet.active = false;
    }
    finally
    {
        Terraria.Main.myPlayer = localPlayer;
        Terraria.Main.mouseX = mouseX;
        Terraria.Main.mouseY = mouseY;
        owner.position = savedHumanPosition;
        owner.selectedItem = savedHumanSlot;
        owner.inventory[54] = savedHumanAmmo;
    }
    Order("停止");
    Check(!actor.controlUseItem && !actor.controlLeft, "stop clears both coordinated inputs");

    SetupOrdinaryShot(ItemID.WoodenBow, 90);
    actor.inventory[54] = new Item(ItemID.WoodenArrow) { stack = 20 };
    Order("用木弓攻击蓝史莱姆");
    bool bowFiredWhileRetreating = false;
    void StepCombatMotion(float targetSpeed)
    {
        farDummy.velocity = new Vector2(targetSpeed, 0);
        farDummy.position += Collision.TileCollision(farDummy.position, farDummy.velocity, farDummy.width, farDummy.height);
        Step();
        Call(actor, "HorizontalMovement");
        actor.velocity.Y = Math.Min(10, actor.velocity.Y + actor.gravity);
        Call(actor, "DryCollision", false, false);
        Call(actor, "SlopingCollision", false, false);
        int previousArrows = actor.inventory[54].stack;
        Call(actor, "ItemCheck_Inner");
        bowFiredWhileRetreating |= actor.controlLeft && actor.inventory[54].stack < previousArrows &&
            Terraria.Main.projectile.Any(p => p.active && p.owner == actor.whoAmI && p.type == ProjectileID.WoodenArrowFriendly && p.velocity.X > 0);
        if (farDummy.immune[actor.whoAmI] > 0) farDummy.immune[actor.whoAmI]--;
        foreach (var projectile in Terraria.Main.projectile)
            if (projectile.active && projectile.owner == actor.whoAmI) projectile.Update(projectile.whoAmI);
    }
    float beforeBowRetreat = actor.Center.X;
    float beforeBowGap = farDummy.Center.X - actor.Center.X;
    for (int tick = 0; tick < 32; tick++) StepCombatMotion(-0.75f);
    float bowRetreat = beforeBowRetreat - actor.Center.X;
    float afterBowGap = farDummy.Center.X - actor.Center.X;
    bool firedOnRetreat = bowFiredWhileRetreating;
    farDummy.position = actor.position + new Vector2(300, 0);
    float beforeBowApproach = actor.Center.X;
    int arrowsBeforeApproach = actor.inventory[54].stack;
    for (int tick = 0; tick < 105; tick++) StepCombatMotion(0.5f);
    float bowApproach = actor.Center.X - beforeBowApproach;
    float finalBowGap = farDummy.Center.X - actor.Center.X;
    Check(bowRetreat >= 24 && afterBowGap > beforeBowGap && firedOnRetreat,
        $"a wooden bow backs out while firing at a moving enemy before contact range (retreat={bowRetreat:F1}px, gap={beforeBowGap:F1}->{afterBowGap:F1}px, fired={firedOnRetreat})");
    Check(bowApproach >= 48 && finalBowGap < 284 &&
        actor.inventory[54].stack < arrowsBeforeApproach && farDummy.life < 1000,
        $"the same wooden bow goal closes a widening gap while launching native arrows and hitting its target (approach={bowApproach:F1}px, gap=300->{finalBowGap:F1}px, arrows={arrowsBeforeApproach}->{actor.inventory[54].stack}, target life={farDummy.life})");
    Order("停止");
    Check(!actor.controlUseItem && !actor.controlLeft && !actor.controlRight, "stopping the bow goal releases its spacing and attack input");

    SetupOrdinaryShot(ItemID.WoodenBow, 300);
    Check(Goal("用木弓攻击蓝史莱姆", out _) is true, "a named wooden bow target can be acquired inside the dry aiming distance");
    Order("停止");
    farDummy.position = actor.position + new Vector2(400, 0);
    Check(Goal("用木弓攻击蓝史莱姆", out _) is true, "local observation can acquire a target beyond the current shot envelope");
    Step();
    Check(!actor.controlUseItem && actor.controlRight, "a distant target requires approach before release");
    Order("停止");
    farDummy.position = actor.position + new Vector2(500, 0);
    Check(Goal("用木弓攻击蓝史莱姆", out _) is false, "named target acquisition stays within local observation");

    SetupOrdinaryShot(ItemID.Handgun, 300);
    actor.inventory[54] = new Item(ItemID.MusketBall) { stack = 3 };
    farDummy.position.Y -= 128;
    farDummy.velocity = Vector2.Zero;
    Order($"用 #{ItemID.Handgun} 攻击蓝史莱姆");
    Step();
    Check(actor.controlRight && actor.controlUseItem && Property(demo, "AttackAim") is Vector2 highAim &&
        highAim.Y < actor.Center.Y - 100, "a high target permits a ground-level firing station and simultaneous gun approach");

    SetupOrdinaryShot(ItemID.CopperShortsword, 120);
    float chaseStart = actor.Center.X;
    dummyHitGlobals[NPCID.BlueSlime] = [dummyCombat];
    hitGlobals.SetValue(hitHook, new[] { dummyCombat });
    hitGlobalsByType.SetValue(hitHook, dummyHitGlobals);
    int beforePursuit = CombatSequence();
    Order("用铜短剑攻击蓝史莱姆一次");
    for (int tick = 0; tick < 150 && CopperHitsAfter(beforePursuit) == 0; tick++) StepCombatMotion(0.5f);
    Check(actor.Center.X > chaseStart + 60 && farDummy.life < 1000 && CopperHitsAfter(beforePursuit) == 1,
        $"a moving slime is pursued and hit by the native short sword (travel={actor.Center.X - chaseStart:F1}, life={farDummy.life}, hits={CopperHitsAfter(beforePursuit)})");
    hitGlobals.SetValue(hitHook, originalHitGlobals);
    hitGlobalsByType.SetValue(hitHook, originalHitGlobalsByType);
    Order("停止");

    // Keep the same public order while native use depletes the last round.
    SetupOrdinaryShot(ItemID.Handgun, 148);
    var storedLoadout = actor.inventory.Take(58).ToArray();
    for (int i = 0; i < storedLoadout.Length; i++) actor.inventory[i] = new Item();
    actor.inventory[0] = new Item(ItemID.CopperShortsword);
    actor.inventory[1] = new Item(ItemID.AmethystStaff);
    actor.inventory[5] = new Item(ItemID.Handgun);
    actor.inventory[54] = new Item(ItemID.MusketBall);
    actor.statMana = 0;
    farDummy.velocity = Vector2.Zero;
    Order("攻击蓝史莱姆");
    var resourceGoal = Property(tasks, "CurrentGoalId");
    StepCombatMotion(0);
    Check(actor.inventory[54].IsAir && actor.HeldItem.type == ItemID.Handgun,
        "flexible combat spends the last native bullet while the staff lacks mana");
    for (int i = 0; i < 40 && actor.selectedItem == 5; i++) StepCombatMotion(0);
    Check(actor.selectedItem == 0 && actor.controlRight && !actor.controlUseItem &&
        Equals(resourceGoal, Property(tasks, "CurrentGoalId")), "empty gun and depleted mana cause a melee approach under the same order");
    actor.statMana = 40;
    StepCombatMotion(0);
    Check(actor.selectedItem == 1 && actor.statMana < 40 && Equals(resourceGoal, Property(tasks, "CurrentGoalId")),
        "restored mana enables a native staff shot without replacing the order");
    Order("停止");
    Array.Copy(storedLoadout, actor.inventory, storedLoadout.Length);

    SetupOrdinaryShot(ItemID.Handgun, 100);
    actor.inventory[54] = new Item(ItemID.MusketBall) { stack = 20 };
    farDummy.target = actor.whoAmI;
    farDummy.velocity = new Vector2(-2, 0);
    threat.active = true;
    threat.target = 255;
    threat.position = actor.position - new Vector2(86, 0);
    threat.velocity = Vector2.Zero;
    threat.damage = 7;
    threat.life = 50;
    NPC? DefenseTarget() => (NPC?)Property(tasks.GetType().GetField("localRisk", all)!.GetValue(tasks)!, "Target");
    Step();
    Check(DefenseTarget() == farDummy, "defense favors an incoming focused enemy over a closer idle one");
    farDummy.target = 255;
    farDummy.velocity = Vector2.Zero;
    bool stableDefense = true;
    for (int i = 0; i < 28; i++)
    {
        threat.position.X += i % 2 == 0 ? 2 : -2;
        Step();
        stableDefense &= DefenseTarget() == farDummy;
    }
    Check(stableDefense, "small distance changes do not flip defense across multiple review intervals");
    threat.position.X = actor.position.X - 22;
    Step();
    Check(DefenseTarget() == threat, "imminent contact interrupts the defense hold");
    threat.active = false;
    Step();
    Check(DefenseTarget() == farDummy, "lost focus is discarded immediately");
    var priorOwnerPosition = owner.position;
    owner.position = actor.position + new Vector2(156, 0);
    farDummy.target = owner.whoAmI;
    farDummy.velocity = new Vector2(2, 0);
    Step();
    Check(DefenseTarget() == farDummy, "a hostile leaving the agent toward its targeted nearby teammate remains eligible");
    owner.position = priorOwnerPosition;
    farDummy.velocity = Vector2.Zero;
    Order($"用 #{ItemID.Handgun} 攻击蓝史莱姆");
    threat.active = true;
    Step();
    Check(Property(demo, "AttackAim") is Vector2 pinned && pinned.X > actor.Center.X,
        "a closer identical enemy cannot replace the bound spawn");
    farDummy.friendly = true;
    Step();
    Check(Property(tasks, "CurrentGoalId") == null && !actor.controlUseItem && !actor.controlRight && !actor.controlLeft,
        "a newly friendly target retires the order and clears its inputs");
    farDummy.friendly = false;
    threat.active = false;
    Order("停止");
    farDummy.type = farDummy.netID = NPCID.TargetDummy;
    farDummy.active = false;
    actor.position = new Vector2(20 * 16, 116 * 16 - 42);

    Order("停止");
    Terraria.Main.worldSurface = 116;
    for (int x = 18; x <= 36; x++) ConstructionTile(x, 116, TileID.Dirt);
    ConstructionTile(34, 115, TileID.Iron);
    actor.inventory[0] = new Item(ItemID.CopperPickaxe);
    actor.itemAnimation = actor.itemTime = 0;
    actor.velocity = Vector2.Zero;
    actor.releaseJump = true;
    Order("收集1个铁矿石");
    Step();
    Check(Property(tasks, "CurrentGoalId") != null && actor.controlRight,
        "a distant ore starts moving toward one of its visible standing positions");
    Step(211);
    Step();
    Check(Property(tasks, "CurrentGoalId") == null && ((string)Call(tasks, "DescribeActivity")!).Contains("超时"),
        "mining abandons a stalled standing position without resetting the approach forever");

    actor.inventory[5] = new Item(ItemID.WoodenSword);
    Check(Goal($"panel item hand 5 {ItemID.IronBroadsword} 0", out _) is false && actor.selectedItem == 0,
        "a stale inventory panel selection cannot act on a replacement item");
    Check(Goal($"panel item hand 5 {ItemID.WoodenSword} 0", out _) is true && actor.selectedItem == 5,
        "the inventory panel can select the item in its matching server-side slot");

    var areaType = asm.GetType("TerrariaPlayerAgent.Common.ConstructionArea")!;
    object?[] corners = [new Point(93, 109), new Point(90, 109), null];
    Check((bool)areaType.GetMethod("TryFromCorners", all)!.Invoke(null, corners)! &&
        corners[2] is Rectangle { X: 90, Y: 109, Width: 4, Height: 1 },
        "wand corners are inclusive and work in reverse click order");
    object?[] oversized = ["施工选区 90 109 25 1 工作台", null, null];
    Check(!(bool)areaType.GetMethod("TryParse", all)!.Invoke(null, oversized)!,
        "the server rejects an oversized wand selection");

    var wandSelection = New("ConstructionWandSelection");
    (Rectangle Bounds, string? Label, bool CanLock)? WandVisual(Point mouse) =>
        ((Rectangle, string?, bool)?)Call(wandSelection, "GetVisualSelection", mouse);
    foreach (var (first, last, size, action) in new[]
    {
        (new Point(90, 108), new Point(96, 108), new Point(7, 1), "搭平台"),
        (new Point(104, 113), new Point(92, 107), new Point(13, 7), "建木屋")
    })
    {
        Call(wandSelection, "OnEnterWorld");
        Call(wandSelection, "Click", true, first);
        Call(wandSelection, "Click", false, first);
        Rectangle expected = new(Math.Min(first.X, last.X), Math.Min(first.Y, last.Y), size.X, size.Y);
        string label = $"{size.X} × {size.Y}";
        var preview = WandVisual(last);
        Check(preview == (expected, label, true) && expected.Contains(first) && expected.Contains(last) &&
            Property(wandSelection, "Area") == null,
            $"the unlocked wand follows the cursor with both endpoints and a live {label} label ({preview})");
        Check(WandVisual(first) is { Label: "1 × 1", CanLock: true }, "the first wand corner counts as its own cell");
        Call(wandSelection, "Click", false, last);
        Check(WandVisual(last + new Point(4, 4)) == preview && Equals(Property(wandSelection, "Area"), expected),
            $"the locked {label} wand stays put and keeps its label after moving the mouse");
        string command = (string)areaType.GetMethod("SelectionCommand", all)!.Invoke(null, [expected, action])!;
        object?[] payload = [command, null, null];
        Check(areaType.GetMethod("TryParse", all)!.Invoke(null, payload) is true && Equals(payload[1], expected) && Equals(payload[2], action),
            $"the displayed {label} matches the actual server selection for {action}");
    }
    Call(wandSelection, "OnEnterWorld");
    Call(wandSelection, "Click", true, new Point(70, 100));
    Call(wandSelection, "Click", false, new Point(70, 100));
    Point tooFar = new(94, 100);
    Check(WandVisual(tooFar) is { Label: "25 × 1", CanLock: false }, "an oversized preview still shows its real dimensions as invalid");
    Call(wandSelection, "Click", false, tooFar);
    Check(Property(wandSelection, "Area") == null && WandVisual(new Point(76, 100)) is { Label: "7 × 1", CanLock: true },
        "an invalid second corner keeps the first corner available for another selection");

    for (int x = 88; x <= 95; x++) ConstructionTile(x, 110, TileID.Stone);
    actor.position = new Vector2(88 * 16, 110 * 16 - actor.height);
    var benchItem = actor.inventory[6] = new Item(ItemID.WorkBench);
    var find = areaType.GetMethod("FindPlacement", all)!;
    Check(find.Invoke(null, [actor, benchItem, new Rectangle(90, 109, 1, 1)]) == null,
        "a workbench cannot extend outside a one-tile wand selection");
    object? request = find.Invoke(null, [actor, benchItem, corners[2]]);
    Check(request != null, "an open selection with native support yields a valid furniture target");
    var worldConstruction = asm.GetType("TerrariaPlayerAgent.Common.WorldConstruction")!;
    object? placed = worldConstruction.GetMethod("Place", all)!.Invoke(null, [actor, request, benchItem, 6, (Func<bool>)(() => true)]);
    Check(placed != null && (string)Property(placed, "Status")! == "succeeded" && actor.inventory[6].IsAir &&
        Enumerable.Range(90, 4).Count(x => Has(x, 109, TileID.WorkBenches)) == 2 &&
        !Has(89, 109, TileID.WorkBenches) && !Has(94, 109, TileID.WorkBenches),
        "the registered workbench placement consumes one item wholly within the selected tiles");

    void PreparePlanFixture(int wood)
    {
        Order("停止");
        PutFeet(new Vector2(88 * 16 + 8, 110 * 16));
        actor.velocity = Vector2.Zero;
        actor.statLife = actor.statLifeMax2;
        actor.itemTime = actor.itemAnimation = 0;
        actor.releaseJump = true;
        for (int i = 0; i < 50; i++) actor.inventory[i] = new Item();
        actor.inventory[0] = new Item(ItemID.CopperAxe);
        if (wood > 0) actor.inventory[1] = new Item(ItemID.Wood) { stack = wood };
        Pipe("host-heartbeat");
    }

    JsonElement ReadPlan(JsonElement goal) =>
        Pipe("plan-status", goal, extra: new() { ["version"] = 1 }).GetProperty("plan");
    JsonElement Propose(JsonElement goal, JsonElement before, string invocation, params object[] steps) =>
        Pipe("plan-submit", goal, extra: new()
        {
            ["version"] = 1, ["expected_version"] = before.GetProperty("version"),
            ["observation_tick"] = before.GetProperty("observationTick"),
            ["submission_id"] = invocation, ["steps"] = steps
        });
    object Collect(int quantity) => new { skill = "collect_wood", arguments = new { quantity } };
    object Pick(string target) => new { skill = "pickup_item", arguments = new { target_id = target } };
    object Craft(int type = ItemID.WoodenSword) => new { skill = "craft_item", arguments = new { item_id = type, quantity = 1 } };
    string NewSubmission() => Guid.NewGuid().ToString("N");
    void TickPlan(int count) { for (int i = 0; i < count; i++) Step(); }

    PreparePlanFixture(7);
    Order("plan craft 24 1 6");
    var craftPlan = Poll();
    var draft = ReadPlan(craftPlan);
    Check(!Accepted(Propose(craftPlan, draft, NewSubmission(), Collect(7), Craft())) &&
        !Accepted(Propose(craftPlan, draft, NewSubmission(), Craft(ItemID.WoodenBow))) &&
        !Accepted(Skill("craft_item", craftPlan, new { item_id = 24, quantity = 1 })),
        "the plan budget and item scope cannot be expanded by steps or a direct skill");
    string firstSubmission = NewSubmission();
    Check(Accepted(Propose(craftPlan, draft, firstSubmission, Collect(6), Craft())) &&
        Accepted(Propose(craftPlan, draft, firstSubmission, Collect(6), Craft())) &&
        !Accepted(Propose(craftPlan, draft, firstSubmission, Craft())),
        "a duplicate plan is read-only and a reused id with a changed proposal is rejected");
    TickPlan(4);
    var craftedPlan = ReadPlan(craftPlan);
    Check(craftedPlan.GetProperty("status").GetString() == "succeeded" &&
        craftedPlan.GetProperty("receipts")[0].GetProperty("reasonCode").GetString() == "already_supplied" &&
        craftedPlan.GetProperty("receipts")[1].GetProperty("committed").GetBoolean() &&
        Swords() == 1 && WoodCount(actor) == 0,
        "execution skips an unnecessary harvest and settles one actual native recipe");
    Check(Accepted(Propose(craftPlan, draft, firstSubmission, Collect(6), Craft())) && Swords() == 1,
        "lost plan write response reconciles after the parent finishes without duplicating the craft");

    PreparePlanFixture(7);
    ConstructionTile(104, 110, TileID.Stone);
    PutFeet(new Vector2(104 * 16 + 8, 110 * 16));
    var hiddenBenches = new List<Tile>();
    for (int x = 56; x < 121; x++)
    for (int y = 90; y < 126; y++)
    {
        Tile tile = Terraria.Main.tile[x, y];
        if (!tile.HasTile || tile.TileType != TileID.WorkBenches || tile.IsActuated) continue;
        tile.IsActuated = true;
        hiddenBenches.Add(tile);
    }
    Order("plan craft 24 1 8");
    var distantBenchPlan = Poll();
    Check(Accepted(Propose(distantBenchPlan, ReadPlan(distantBenchPlan), NewSubmission(), Craft())),
        "the workbench failure check starts a real recipe plan");
    Step();
    var missingBench = ReadPlan(distantBenchPlan);
    Check(missingBench.GetProperty("status").GetString() == "replanning" &&
        missingBench.GetProperty("reasonCode").GetString() == "missing_station",
        "native station adjacency rejects crafting before the agent reaches the workbench");
    Check(Accepted(Pipe("goal-result", distantBenchPlan, "unconfirmed")), "the host may end unsuccessful replanning");
    var endedBench = ReadPlan(distantBenchPlan);
    Check(endedBench.GetProperty("status").GetString() == "failed" &&
        endedBench.GetProperty("description").GetString() == missingBench.GetProperty("description").GetString() &&
        WoodCount(actor) == 7 && Swords() == 0,
        "ending a failed replan preserves the native workbench explanation without touching the inventory");
    foreach (Tile hiddenBench in hiddenBenches) hiddenBench.IsActuated = false;

    for (int x = 80; x < 88; x++) ConstructionTile(x, 110, TileID.Stone);
    Vector2 craftStart = new(82 * 16 + 8, 110 * 16);
    JsonElement CraftReceipt(JsonElement goal) => Pipe("skill-status", goal,
        extra: new() { ["version"] = 1, ["task_id"] = goal.GetProperty("id").GetString() }).GetProperty("task");
    void WalkToCraft()
    {
        for (int tick = 0; tick < 100 && Swords() == 0 && Property(tasks, "CurrentGoalId") != null; tick++)
        {
            Step();
            Vector2 input = new(actor.controlRight ? 2 : actor.controlLeft ? -2 : 0, 0);
            actor.velocity = Collision.TileCollision(actor.position, input, actor.width, actor.height);
            actor.position += actor.velocity;
        }
    }

    PreparePlanFixture(7);
    PutFeet(craftStart);
    Order("让模型制作一把木剑");
    var naturalCraft = Poll();
    var craftArguments = new { item_id = 24, quantity = 1 };
    Check(Skill("query_recipe", naturalCraft, new { item_id = 24 }).GetProperty("skill").GetProperty("recipes")[0]
        .GetProperty("availability").GetString() == "missing_station", "the player starts within sight but outside native workbench adjacency");
    var enRoute = Skill("craft_item", naturalCraft, craftArguments);
    Check(Accepted(enRoute) && enRoute.GetProperty("skill").GetProperty("code").GetString() == "approaching_station" &&
        WoodCount(actor) == 7 && Swords() == 0, "the natural model craft accepts travel without committing prematurely");
    WalkToCraft();
    Check(actor.Bottom.X > craftStart.X && Swords() == 1 && WoodCount(actor) == 0 &&
        CraftReceipt(naturalCraft).GetProperty("completed").GetBoolean(),
        "model recipe movement reaches a native workbench and receipts one actual craft");

    PreparePlanFixture(7);
    PutFeet(craftStart);
    Order("让模型制作一把木剑");
    var stoppedCraft = Poll();
    Check(Accepted(Skill("craft_item", stoppedCraft, craftArguments)), "a second delegated craft starts its own approach");
    Step();
    Order("停止");
    PutFeet(new Vector2(88 * 16 + 8, 110 * 16));
    Step(40);
    Check(WoodCount(actor) == 7 && Swords() == 0 && CraftReceipt(stoppedCraft).GetProperty("code").GetString() == "cancelled",
        "stopping before reaching the workbench prevents the old craft even after the actor arrives");

    PreparePlanFixture(7);
    PutFeet(craftStart);
    Order("plan craft 24 1 8");
    var walkingPlan = Poll();
    Check(Accepted(Propose(walkingPlan, ReadPlan(walkingPlan), NewSubmission(), Craft())), "a composite craft can use the same station path");
    WalkToCraft();
    Check(ReadPlan(walkingPlan).GetProperty("status").GetString() == "succeeded" &&
        WoodCount(actor) == 0 && Swords() == 1, "the plan's craft child walks to the station and commits once");

    PreparePlanFixture(0);
    PutFeet(craftStart);
    for (int y = 105; y < 110; y++) ConstructionTile(84, y, TileID.Trees);
    ConstructionTile(84, 110, TileID.Grass);
    Field(lease, "lastHeartbeat", Environment.TickCount64 - 15000);
    Check(Goal("最多砍六个木材，然后做一把木剑", out var budgetReply) is false && budgetReply.Contains("还缺 7") &&
        Goal("最多砍10个木材，然后做两把木剑", out _) is false && Property(tasks, "CurrentGoalId") == null,
        "natural compound crafting rejects insufficient permission and multiple outputs before taking over");
    Order("最多砍10个木材，然后做一把木剑");
    var localPlanId = Property(tasks, "CurrentGoalId");
    Check(localPlanId != null && TaskState().GetProperty("hostSession").GetString() == "" &&
        TaskState().GetProperty("planAuthorization").GetProperty("woodBudget").GetInt32() == 10 &&
        OrderMatchesActiveLocalPlan(), "the natural two-part order installs a local plan without a model host");
    bool OrderMatchesActiveLocalPlan()
    {
        Order("先最多采集十个木材，再制作一把木剑");
        return Equals(localPlanId, Property(tasks, "CurrentGoalId"));
    }
    TickPlan(3);
    var localHarvest = tasks.GetType().GetField("woodCollection", all)!.GetValue(tasks)!;
    Check(localHarvest != null && (int)Property(mining, "Ticks")! > 0 && Swords() == 0,
        "the authorized natural plan starts the existing native chop before crafting");
    var localDrop = DropAt(dropIndex, actor.Center);
    localDrop.stack = 12;
    Call(tasks, "ObserveWoodDrop", localDrop, (Point)localHarvest!.GetType().GetField("tree", all)!.GetValue(localHarvest)!);
    Call(actor, "PickupItem", actor.whoAmI, dropIndex, localDrop);
    Call(actor, "PickupItem", actor.whoAmI, dropIndex, localDrop);
    Check(WoodCount(actor) == 7 && localDrop.stack == 5 && ReferenceEquals(Terraria.Main.item[dropIndex], localDrop),
        "the native pickup consumes only the recipe deficit and leaves five in the original ground pile");
    WalkToCraft();
    TickPlan(2);
    var localPlanReceipt = tasks.GetType().GetField("planReceipt", all)!.GetValue(tasks)!;
    var localResult = JsonSerializer.SerializeToElement(Property(localPlanReceipt, "Evidence"));
    Check(actor.Bottom.X > craftStart.X && Swords() == 1 && WoodCount(actor) == 0 &&
        localResult.GetProperty("status").GetString() == "succeeded" &&
        localResult.GetProperty("receipts")[0].GetProperty("skill").GetString() == "collect_wood" &&
        localResult.GetProperty("receipts")[1].GetProperty("skill").GetString() == "craft_item" &&
        localDrop.playerIndexTheItemIsReservedFor == owner.whoAmI,
        "the local plan walks to the workbench after native wood intake and makes exactly one sword");
    Terraria.Main.item[dropIndex] = new Item();
    for (int y = 105; y < 110; y++)
    {
        Tile naturalPlanTree = Terraria.Main.tile[84, y];
        naturalPlanTree.HasTile = false;
    }

    PreparePlanFixture(7);
    Order("最多砍十个木材，然后做一把木剑");
    TickPlan(4);
    localPlanReceipt = tasks.GetType().GetField("planReceipt", all)!.GetValue(tasks)!;
    Check(Swords() == 1 && WoodCount(actor) == 0 && JsonSerializer.SerializeToElement(Property(localPlanReceipt, "Evidence"))
        .GetProperty("receipts")[0].GetProperty("reasonCode").GetString() == "already_supplied",
        "the natural plan uses existing wood before asking the native harvester for more");

    PreparePlanFixture(7);
    PutFeet(craftStart);
    Order("先最多收集十个木材，再制作一把木剑");
    TickPlan(3);
    Check(TaskState().GetProperty("worldWork").GetProperty("kind").GetString() == "recipe_craft",
        "a second natural plan can be stopped while walking to the station");
    Order("停止");
    PutFeet(new Vector2(88 * 16 + 8, 110 * 16));
    Step(40);
    Check(Swords() == 0 && WoodCount(actor) == 7, "stopping the natural compound plan prevents a late craft");

    PreparePlanFixture(3);
    for (int y = 105; y < 110; y++) ConstructionTile(86, y, TileID.Trees);
    ConstructionTile(86, 110, TileID.Grass);
    Order("plan craft 24 1 8");
    var materialPlan = Poll();
    var harvestDraft = ReadPlan(materialPlan);
    Check(Accepted(Propose(materialPlan, harvestDraft, NewSubmission(), Collect(4), Craft())),
        "the same planner accepts a native collection step before crafting for a real deficit");
    TickPlan(3);
    var planHarvest = tasks.GetType().GetField("woodCollection", all)!.GetValue(tasks)!;
    var activeHarvest = ReadPlan(materialPlan);
    var planWoodReceipt = JsonSerializer.SerializeToElement(Property(planHarvest, "Outcome"));
    Check(activeHarvest.GetProperty("taskId").GetString() == planWoodReceipt.GetProperty("id").GetString() &&
        !Equals(activeHarvest.GetProperty("taskId").GetString(), Property(tasks, "CurrentGoalId")) &&
        (int)Property(mining, "Ticks")! > 0,
        "native collection owns a distinct child task while its parent retains the active goal");
    var planDrop = DropAt(dropIndex, actor.Center);
    Call(tasks, "ObserveWoodDrop", planDrop, (Point)planHarvest.GetType().GetField("tree", all)!.GetValue(planHarvest)!);
    Call(actor, "PickupItem", actor.whoAmI, dropIndex, planDrop);
    Terraria.Main.item[dropIndex] = new Item();
    TickPlan(4);
    Check(ReadPlan(materialPlan).GetProperty("status").GetString() == "succeeded" &&
        Swords() == 1 && WoodCount(actor) == 0 && ReadPlan(materialPlan).GetProperty("receipts").GetArrayLength() == 2,
        "native harvest and craft advance locally in sequence without another model response");

    PreparePlanFixture(3);
    Order("plan wood 7 4");
    var lootPlan = Poll();
    const int firstPlanDrop = 181, secondPlanDrop = 182;
    JsonElement PlanDrops() => Skill("query_nearby_items", lootPlan, new { }).GetProperty("data").GetProperty("items");
    DropAt(firstPlanDrop, actor.Center).stack = 2;
    DropAt(secondPlanDrop, actor.Center + new Vector2(22, 0)).stack = 2;
    string[] refs = PlanDrops().EnumerateArray().Where(i => i.GetProperty("matchesAuthorization").GetBoolean()).Take(2)
        .Select(i => i.GetProperty("target_id").GetString()!).ToArray();
    var lootDraft = ReadPlan(lootPlan);
    Check(!AcceptsLegacyDuringPlan(lootPlan) &&
        Accepted(Propose(lootPlan, lootDraft, NewSubmission(), Pick(refs[0]), Pick(refs[1]))),
        "wood stock plans can contain multiple authorized pickup steps and block model raw input");
    bool AcceptsLegacyDuringPlan(JsonElement g) => Accepted(Pipe("/tpa right 1", g));
    Terraria.Main.item[firstPlanDrop] = new Item();
    Step();
    var replanning = ReadPlan(lootPlan);
    Check(replanning.GetProperty("status").GetString() == "replanning" &&
        replanning.GetProperty("reasonCode").GetString() == "stale_target" &&
        replanning.GetProperty("woodRemaining").GetInt32() == 4,
        "a lost drop requires a bounded replan before any wood budget is spent");
    DropAt(firstPlanDrop, actor.Center).stack = 2;
    refs = PlanDrops().EnumerateArray().Where(i => i.GetProperty("matchesAuthorization").GetBoolean()).Take(2)
        .Select(i => i.GetProperty("target_id").GetString()!).ToArray();
    Check(Accepted(Propose(lootPlan, replanning, NewSubmission(), Pick(refs[0]), Pick(refs[1]))) &&
        !Accepted(Propose(lootPlan, replanning, NewSubmission(), Pick(refs[1]))),
        "updating a plan versions the suffix and rejects delayed writes from its older version");
    Step();
    Call(actor, "PickupItem", actor.whoAmI, firstPlanDrop, Terraria.Main.item[firstPlanDrop]);
    Terraria.Main.item[firstPlanDrop] = new Item();
    Step();
    Call(actor, "PickupItem", actor.whoAmI, secondPlanDrop, Terraria.Main.item[secondPlanDrop]);
    Terraria.Main.item[secondPlanDrop] = new Item();
    TickPlan(2);
    var lootResult = ReadPlan(lootPlan);
    var lootReceipts = lootResult.GetProperty("receipts");
    Check(lootResult.GetProperty("status").GetString() == "succeeded" && WoodCount(actor) == 7 &&
        lootReceipts.GetArrayLength() == 3 && lootReceipts[1].GetProperty("taskId").GetString() !=
        lootReceipts[2].GetProperty("taskId").GetString() && lootResult.GetProperty("woodRemaining").GetInt32() == 0,
        "replanned pickup steps settle with separate IDs and preserve cumulative budget");

    PreparePlanFixture(0);
    Order("plan wood 8 8");
    var cancelledPlan = Poll();
    var cancellationDraft = ReadPlan(cancelledPlan);
    Check(Accepted(Propose(cancelledPlan, cancellationDraft, NewSubmission(), Collect(4), Collect(4))),
        "a valid plan can repeat a bounded collection skill");
    Step();
    Order("停止");
    Step();
    Check(ReadPlan(cancelledPlan).GetProperty("status").GetString() == "cancelled" &&
        !Accepted(Propose(cancelledPlan, cancellationDraft, NewSubmission(), Collect(4))) &&
        Property(tasks, "CurrentGoalId") == null && (int)Property(mining, "Ticks")! == 0,
        "player stop cancels the running child and a late proposal cannot restore it");

    PreparePlanFixture(3);
    Order("plan craft 24 1 8");
    var partialPlan = Poll();
    Check(Accepted(Propose(partialPlan, ReadPlan(partialPlan), NewSubmission(), Collect(4), Craft())),
        "a planned harvest can observe a partial supply before crafting");
    TickPlan(3);
    var partialHarvest = tasks.GetType().GetField("woodCollection", all)!.GetValue(tasks)!;
    var part = DropAt(dropIndex, actor.Center);
    part.stack = 2;
    Call(tasks, "ObserveWoodDrop", part, (Point)partialHarvest.GetType().GetField("tree", all)!.GetValue(partialHarvest)!);
    Call(actor, "PickupItem", actor.whoAmI, dropIndex, part);
    Terraria.Main.item[dropIndex] = new Item();
    Step(7300);
    var partialReceipt = ReadPlan(partialPlan);
    Check(partialReceipt.GetProperty("status").GetString() == "replanning" &&
        partialReceipt.GetProperty("receipts")[0].GetProperty("status").GetString() == "partial" &&
        partialReceipt.GetProperty("woodRemaining").GetInt32() == 4 && WoodCount(actor) == 5 && Swords() == 0,
        "a partial acquisition survives replanning without resetting the budget or committing the recipe");
    Order("停止");
    Check(WoodCount(actor) == 5, "cancelling a partial plan leaves the acquired resources in the real inventory");

    PreparePlanFixture(7);
    Order("plan craft 24 1 0");
    var missingStation = Poll();
    var stationDraft = ReadPlan(missingStation);
    for (int x = 90; x <= 93; x++) { Tile tile = Terraria.Main.tile[x, 109]; tile.HasTile = false; }
    bool admittedWithoutStation = Accepted(Propose(missingStation, stationDraft, NewSubmission(), Craft()));
    Step();
    var stationReceipt = ReadPlan(missingStation);
    Check(admittedWithoutStation && stationReceipt.GetProperty("status").GetString() == "replanning" &&
        stationReceipt.GetProperty("reasonCode").GetString() == "missing_station" && WoodCount(actor) == 7 && Swords() == 0,
        "a facility disappearing after observation cannot bypass the native station check");

    PreparePlanFixture(0);
    Order("plan wood 8 4");
    var exhaustedPlan = Poll();
    for (int i = 0; i < 3; i++)
    {
        Propose(exhaustedPlan, ReadPlan(exhaustedPlan), NewSubmission());
        Step();
    }
    var limit = ReadPlan(exhaustedPlan);
    Check(limit.GetProperty("status").GetString() == "failed" && limit.GetProperty("reasonCode").GetString() == "replan_limit" &&
        Property(tasks, "CurrentGoalId") == null && !actor.controlUseItem,
        "the third unsuccessful version ends the goal without extending its lifetime");

    Order("plan wood 8 8");
    var disconnectedPlan = Poll();
    Propose(disconnectedPlan, ReadPlan(disconnectedPlan), NewSubmission(), Collect(8));
    Step();
    Field(lease, "lastHeartbeat", Environment.TickCount64 - 15000);
    Pipe("host-heartbeat");
    Step();
    Check(!Accepted(Pipe("plan-status", disconnectedPlan, extra: new() { ["version"] = 1 })) &&
        Property(tasks, "CurrentGoalId") == null && (int)Property(mining, "Ticks")! == 0,
        "reconnecting cannot reuse an expired plan lease or its active input");

    Order("plan wood 8 8");
    var priorWorld = Poll();
    var oldDraft = ReadPlan(priorWorld);
    Call(world, "OnWorldLoad");
    Step();
    Check(!Accepted(Propose(priorWorld, oldDraft, NewSubmission(), Collect(8))) &&
        Property(tasks, "LatestGoalId") == null, "world changes invalidate a pending plan and its observation");

    for (int x = 78; x <= 110; x++)
    {
        ConstructionTile(x, 110, TileID.Grass);
        for (int y = 106; y < 110; y++) { Tile tile = Terraria.Main.tile[x, y]; tile.HasTile = false; }
    }
    void SetThreat(float dx)
    {
        Terraria.Main.npc[1] = threat;
        threat.active = true;
        threat.life = 50;
        threat.damage = 7;
        threat.position = actor.Center + new Vector2(dx, 0) - threat.Size / 2;
        threat.velocity = Vector2.Zero;
    }
    JsonElement Decision() => TaskState().GetProperty("decision").GetProperty("selection");
    PreparePlanFixture(0);
    owner.position = actor.position - new Vector2(64, 0);
    var arrowRisk = new Projectile { whoAmI = 12 };
    arrowRisk.SetDefaults(ProjectileID.WoodenArrowHostile);
    arrowRisk.active = true;
    arrowRisk.damage = 45;
    arrowRisk.Center = actor.Center + new Vector2(108, 0);
    arrowRisk.velocity = new Vector2(9, 0);
    Terraria.Main.projectile[12] = arrowRisk;
    Order("跟随我");
    Step();
    Check(!TaskState().GetProperty("decision").GetProperty("incomingShot").GetBoolean(),
        "16D a departing arrow does not interrupt follow");
    Order("停止");
    actor.velocity = Vector2.Zero;
    actor.gravity = 0.4f;
    actor.releaseJump = true;
    actor.controlJump = false;
    Player.jumpHeight = 15;
    Player.jumpSpeed = 5.01f;
    Call(actor, "JumpMovement");
    arrowRisk.velocity.X = -9;
    arrowRisk.ai[0] = 19;
    Vector2 arrowBefore = arrowRisk.position;
    Order("跟随我");
    Step();
    Check(Decision().GetProperty("behavior").GetString() == "Retreat" && actor.controlJump &&
        arrowRisk.position == arrowBefore && arrowRisk.velocity.Y == 0 && arrowRisk.ai[0] == 19,
        "16D predicted crossing selects a native jump without advancing the hostile arrow");
    Rectangle stationaryHitbox = actor.Hitbox;
    bool standingHit = false, dodgingHit = false;
    for (int frame = 0; frame < 15; frame++)
    {
        if (frame > 0) Step();
        Call(actor, "JumpMovement");
        actor.velocity.Y += actor.gravity;
        actor.velocity = Collision.TileCollision(actor.position, actor.velocity, actor.width, actor.height);
        actor.position += actor.velocity;
        arrowRisk.Update(arrowRisk.whoAmI);
        standingHit |= arrowRisk.Hitbox.Intersects(stationaryHitbox);
        dodgingHit |= arrowRisk.Hitbox.Intersects(actor.Hitbox);
    }
    Check(standingHit && !dodgingHit && arrowRisk.velocity.Y > 0 && actor.Bottom.Y < stationaryHitbox.Bottom,
        $"16D native arrow crosses the original body but misses the jumping player (rise={stationaryHitbox.Bottom - actor.Bottom.Y:F1}, shotY={arrowRisk.velocity.Y:F2})");
    arrowRisk.active = false;
    Order("停止");
    actor.jump = 0;
    actor.releaseJump = true;
    PreparePlanFixture(0);
    owner.position = actor.position - new Vector2(120, 0);
    actor.inventory[1] = new Item(ItemID.WoodenBow);
    actor.inventory[54] = new Item(ItemID.WoodenArrow) { stack = 20 };
    SetThreat(84);
    Order("跟随我");
    Step();
    Check(actor.controlLeft && !actor.controlUseItem && Decision().GetProperty("behavior").GetString() == "Follow" &&
        Decision().GetProperty("fixedPriority").GetString() == "Defend",
        "a low-threat available shot yields to costly separation from the following player");
    SetThreat(26);
    Step();
    Check(!actor.controlLeft && actor.controlUseItem && Decision().GetProperty("behavior").GetString() == "Defend",
        "urgent defense preempts following even during the switching hold");
    actor.itemAnimation = actor.itemTime = 3;
    Step();
    Check(!actor.controlLeft && !actor.controlUseItem && Decision().GetProperty("behavior").GetString() == "NativeAction",
        "native animation and cooldown retain control without another item press");
    actor.itemAnimation = actor.itemTime = 0;
    Order("停手");
    Step();
    Check(!actor.controlUseItem && !Decision().GetProperty("candidates")[1].GetProperty("Allowed").GetBoolean(),
        "the player's no-attack instruction excludes defense regardless of urgency");
    Order("允许攻击");
    threat.active = false;

    var localPolicy = New("LocalDecision");
    var candidateType = asm.GetType("TerrariaPlayerAgent.Common.BehaviorCandidate")!;
    var choiceType = asm.GetType("TerrariaPlayerAgent.Common.LocalBehavior")!;
    object Candidate(string name, int score, bool allowed = true, bool urgent = false) =>
        Activator.CreateInstance(candidateType, Enum.Parse(choiceType, name), score, "fixture", allowed, urgent)!;
    string? SelectAt(ulong tick, int defense, bool urgent = false) => Call(localPolicy, "Choose",
        Candidate("Follow", 40), Candidate("Defend", defense, true, urgent), Candidate("Retreat", 0, false), tick)?.ToString();
    Check(SelectAt(100, 38) == "Follow" && SelectAt(103, 44) == "Follow" && SelectAt(119, 44) == "Defend",
        "close ordinary candidates keep the incumbent only during the finite hold window");
    Check(SelectAt(122, 1) == "Follow" && SelectAt(123, 1, true) == "Defend",
        "an emergency interrupts a newly chosen ordinary behavior even at a lower numeric score");

    PreparePlanFixture(0);
    owner.position = actor.position - new Vector2(64, 0);
    actor.inventory[0] = new Item();
    SetThreat(26);
    Order("跟随我");
    Step();
    Check(actor.controlLeft && !actor.controlUseItem && TaskState().GetProperty("inputOwner").GetString() == "retreat",
        "with no legal weapon a nearby threat can trigger one bounded ground retreat");
    Order("停止");
    Step();
    Check(!actor.controlLeft && !actor.controlRight && !actor.controlUseItem,
        "stopping a retreat does not restore the previous follow route");
    threat.active = false;

    PreparePlanFixture(0);
    actor.lavaWet = true;
    actor.lavaImmune = false;
    Order("plan wood 8 8");
    var lavaPlan = Poll();
    Propose(lavaPlan, ReadPlan(lavaPlan), NewSubmission(), Collect(8));
    Step();
    Step(180);
    var lavaResult = ReadPlan(lavaPlan);
    Check(lavaResult.GetProperty("status").GetString() == "failed" &&
        lavaResult.GetProperty("reasonCode").GetString() == "environment_unsupported" && WoodCount(actor) == 0,
        "unhandled environmental danger ends a plan within the safety window without a fake escape");
    actor.lavaWet = false;

    PreparePlanFixture(0);
    actor.inventory[1] = new Item(ItemID.WoodenSword);
    for (int y = 105; y < 110; y++) ConstructionTile(86, y, TileID.Trees);
    Order("plan wood 8 8");
    var interruptedPlan = Poll();
    Propose(interruptedPlan, ReadPlan(interruptedPlan), NewSubmission(), Collect(8));
    TickPlan(3);
    string? plannedHarvestId = ReadPlan(interruptedPlan).GetProperty("taskId").GetString();
    SetThreat(26);
    Step();
    var underThreat = ReadPlan(interruptedPlan);
    Check(underThreat.GetProperty("status").GetString() == "paused" &&
        underThreat.GetProperty("taskId").GetString() == plannedHarvestId &&
        (int)Property(mining, "Ticks")! == 0 && actor.controlUseItem && Decision().GetProperty("behavior").GetString() == "Defend",
        "danger releases the plan child's tool input for defense while preserving its identity");
    threat.active = false;
    Step();
    Step(62);
    SetThreat(26);
    Step();
    threat.active = false;
    Step();
    Step(89);
    Check(ReadPlan(interruptedPlan).GetProperty("status").GetString() == "paused" &&
        (int)Property(mining, "Ticks")! == 0, "a second threat renews the window before the plan can regain the tool");
    Step();
    TickPlan(3);
    var resumedPlan = ReadPlan(interruptedPlan);
    Check(resumedPlan.GetProperty("status").GetString() == "executing" &&
        resumedPlan.GetProperty("taskId").GetString() == plannedHarvestId &&
        (int)Property(mining, "Ticks")! > 0 && TaskState().GetProperty("inputOwner").GetString() == "local_task",
        $"after the safety window the same version and native child regain the tool ({resumedPlan}, mining={Property(mining, "Ticks")})");
    Order("停止");

    // Replay a server state packet, then let Terraria recalculate the client mirror's derived stats.
    var displayProbe = New("MultiplayerProbe");
    const short mirrorSlot = 253;
    Terraria.Main.netMode = NetmodeID.MultiplayerClient;
    Terraria.Main.myPlayer = 0;
    try
    {
        using var packet = new MemoryStream();
        using var writer = new BinaryWriter(packet);
        writer.Write((byte)5); // StateKind
        writer.Write(mirrorSlot);
        writer.Write(actor.position.X);
        writer.Write(actor.position.Y);
        writer.Write(0f);
        writer.Write(0f);
        writer.Write((sbyte)1);
        writer.Write((byte)0);
        writer.Write(120);
        writer.Write(1u);
        writer.Write((long)Terraria.Main.GameUpdateCount);
        writer.Write((byte)0);
        void WriteEmptyItem(int slot) => Call(Activator.CreateInstance(asm.GetType("TerrariaPlayerAgent.Common.HeldItemWire")!,
            slot, ItemID.None, 0, 0)!, "Write", writer);
        WriteEmptyItem(0);
        writer.Write(0);
        writer.Write(0);
        writer.Write((short)0);
        writer.Write(120);
        writer.Write(0);
        writer.Write(false);
        Call(New("AvatarPoseWire"), "Write", writer);
        writer.Write("待命");
        writer.Write(37);
        writer.Write(40);
        for (int i = 0; i < 14; i++) WriteEmptyItem(i);
        Call(Activator.CreateInstance(asm.GetType("TerrariaPlayerAgent.Common.HeldItemWire")!,
            14, (int)ItemID.GrapplingHook, 0, 1)!, "Write", writer);
        writer.Write(-1); // dismounted
        writer.Write((byte)0); // no active pets
        writer.Write(0); // appearanceRevision
        packet.Position = 0;
        using var reader = new BinaryReader(packet);
        Call(displayProbe, "Receive", reader, 256);
        var clientActor = Terraria.Main.player[mirrorSlot];
        Check(clientActor.miscEquips[4].type == ItemID.GrapplingHook, "functional hook arrives in mirror slot");
        Check((int)Property(displayProbe, "PanelMana")! == 37 && (int)Property(displayProbe, "PanelMaxMana")! == 40,
            "the client receives current and maximum mana from the server snapshot");
        Call(clientActor, "ResetEffects");
        Check(clientActor.statManaMax2 == 20, "the native mirror update derives mana capacity from the local default");
        Check((int)Property(displayProbe, "PanelMana")! == 37 && (int)Property(displayProbe, "PanelMaxMana")! == 40,
            "panel mana survives a native client update before the next state packet");

        const int stepColumn = 105, stepRow = 45;
        for (int x = stepColumn - 4; x <= stepColumn + 4; x++)
        {
            ConstructionTile(x, stepRow, TileID.Dirt);
            if (x >= stepColumn) ConstructionTile(x, stepRow - 1, TileID.Dirt);
        }
        bool InDirt(Vector2 position) => Collision.SolidCollision(position, actor.width, actor.height);
        var serverSteps = new List<(Vector2 Position, Vector2 Velocity, float DrawOffset)>();
        Vector2 beforeMovement = actor.position;
        Vector2 beforeVelocity = actor.velocity;
        Terraria.Main.netMode = NetmodeID.Server;
        actor.position = new Vector2(stepColumn * 16 - 44, stepRow * 16 - actor.height);
        actor.gfxOffY = 0;
        for (int tick = 0; tick < 20; tick++)
        {
            // Native step-up and dry collision run on the authoritative player.
            actor.velocity = new Vector2(3, 0);
            Collision.StepUp(ref actor.position, ref actor.velocity, actor.width, actor.height,
                ref actor.stepSpeed, ref actor.gfxOffY, 1);
            actor.velocity.Y += 0.4f;
            Call(actor, "DryCollision", false, false);
            serverSteps.Add((actor.position, actor.velocity, actor.gfxOffY));
        }
        Check(serverSteps.All(step => !InDirt(step.Position)) && serverSteps[^1].Position.Y < serverSteps[0].Position.Y,
            "authoritative native player crosses the dirt step without entering a solid tile");
        var clip = (from i in Enumerable.Range(0, serverSteps.Count - 6)
                    from j in Enumerable.Range(1, 5)
                    let candidate = Vector2.Lerp(serverSteps[i].Position, serverSteps[i + 6].Position, j / 6f)
                    where InDirt(candidate)
                    select (i, j, candidate)).First();
        Terraria.Main.netMode = NetmodeID.MultiplayerClient;
        var playback = displayProbe.GetType().GetField("display", all)!.GetValue(displayProbe)!;
        void AddDisplaySample(uint seq, long tick, double receivedAt, Vector2 pos, Vector2 velocity)
        {
            var snapshot = New("SyncSnapshot");
            Field(snapshot, "Sequence", seq);
            Field(snapshot, "ServerTick", tick);
            Field(snapshot, "ReceivedAt", receivedAt);
            Field(snapshot, "X", pos.X);
            Field(snapshot, "Y", pos.Y);
            Field(snapshot, "VelocityX", velocity.X);
            Field(snapshot, "VelocityY", velocity.Y);
            Call(playback, "Add", snapshot);
        }
        Call(playback, "Reset");
        var beforeStep = serverSteps[clip.i];
        var afterStep = serverSteps[clip.i + 6];
        AddDisplaySample(1, 100, 1, beforeStep.Position, beforeStep.Velocity);
        AddDisplaySample(2, 106, 1.1, afterStep.Position, afterStep.Velocity);
        Call(displayProbe, "ApplyDisplay", 1.12 + clip.j / 60.0);
        Check(!InDirt(clientActor.position) && clientActor.position.X > beforeStep.Position.X,
            $"client interpolation across a native dirt step stays outside dirt without freezing (raw={clip.candidate}, shown={clientActor.position})");

        Call(playback, "Reset");
        var onStep = serverSteps[^1];
        clientActor.gfxOffY = onStep.DrawOffset;
        Check(clientActor.gfxOffY > 0 && InDirt(onStep.Position + Vector2.UnitY * clientActor.gfxOffY),
            "the native step draw offset can overlap dirt even with a clear hitbox");
        AddDisplaySample(1, 110, 2, onStep.Position, onStep.Velocity);
        Call(displayProbe, "ApplyDisplay", 2.12);
        Check(clientActor.position == onStep.Position && clientActor.gfxOffY == 0,
            "the client clears a native draw offset that would hide the mirror inside the step");

        Call(playback, "Reset");
        Vector2 aboveLanding = onStep.Position - new Vector2(0, 2);
        AddDisplaySample(1, 120, 3, aboveLanding, new Vector2(2, 3));
        Call(displayProbe, "ApplyDisplay", 3.17);
        Check(!InDirt(clientActor.position) && clientActor.position.X > aboveLanding.X,
            "short client prediction stays above solid ground while moving horizontally");

        Call(playback, "Reset");
        const int rampColumn = 117;
        ConstructionTile(rampColumn, stepRow, TileID.Dirt);
        Tile ramp = Terraria.Main.tile[rampColumn, stepRow];
        ramp.Slope = SlopeType.SlopeDownRight;
        Vector2 aboveRamp = new(rampColumn * 16 - actor.width + 6, stepRow * 16 - actor.height + 2);
        Check(InDirt(aboveRamp), "the broad collision check includes the open part of a slope");
        AddDisplaySample(1, 130, 4, aboveRamp - new Vector2(1, 4), Vector2.Zero);
        AddDisplaySample(2, 136, 4.1, aboveRamp + new Vector2(1, 4), Vector2.Zero);
        Call(displayProbe, "ApplyDisplay", 4.17);
        Check(Vector2.Distance(clientActor.position, aboveRamp) < 0.01f,
            $"client smoothing accepts an unobstructed position in the open part of a slope (expected={aboveRamp}, shown={clientActor.position})");

        Tilemap beforeDoorTiles = Terraria.Main.tile;
        Vector2 ownerBeforeDoorTrace = owner.position;
        try
        {
            Terraria.Main.tile = (Tilemap)Activator.CreateInstance(typeof(Tilemap), all, null,
                new object[] { (ushort)Terraria.Main.maxTilesX, (ushort)Terraria.Main.maxTilesY }, null)!;
            const int column = 90, floor = 65;
            float hinge = column * 16;
            for (int x = column - 12; x <= column + 12; x++) ConstructionTile(x, floor, TileID.Dirt);
            ConstructionTile(column, floor - 4, TileID.Dirt);
            Check(WorldGen.PlaceObject(column, floor - 1, TileID.ClosedDoor, mute: true), "native wooden door with floor and lintel for visual replay");
            double delay = (double)playback.GetType().GetField("InterpolationDelay")!.GetValue(playback)!;
            foreach (int direction in new[] { 1, -1 })
            {
                Terraria.Main.netMode = NetmodeID.Server;
                Terraria.Main.myPlayer = 255;
                Order("停止");
                actor.position = new Vector2(hinge + 8 - actor.width / 2f - direction * 65, floor * 16 - actor.height);
                owner.position = new Vector2(hinge + 8 - owner.width / 2f + direction * 100, floor * 16 - owner.height);
                actor.velocity = owner.velocity = Vector2.Zero;
                actor.maxRunSpeed = actor.accRunSpeed = 3;
                autoDoorPackets.Clear();
                Order("跟随我");
                var crossing = new List<(Vector2 Position, Vector2 Velocity, bool Open)>();
                float serverMaxStep = 0;
                bool continuousServer = true, stalledInDoor = false;
                for (int tick = 0; tick < 96; tick++)
                {
                    Vector2 previous = actor.position;
                    Step();
                    Call(actor, "HorizontalMovement");
                    actor.velocity.Y += actor.gravity;
                    Call(actor, "DryCollision", false, false);
                    Call(actor, "SlopingCollision", false, false);
                    float delta = direction * (actor.position.X - previous.X);
                    serverMaxStep = Math.Max(delta, serverMaxStep);
                    continuousServer &= actor.position.Y == previous.Y && delta >= 0 && !actor.controlJump &&
                        !Collision.SolidCollision(actor.position, actor.width, actor.height);
                    stalledInDoor |= actor.position.X + actor.width > hinge && actor.position.X < hinge + 16 && delta <= 0;
                    crossing.Add((actor.position, actor.velocity, Has(column, floor - 2, TileID.OpenDoor)));
                }
                Check(continuousServer && !stalledInDoor && serverMaxStep <= 3.2f && direction * (actor.Center.X - hinge - 8) > 40 &&
                    autoDoorPackets.Count(p => p.Type == MessageID.ToggleDoorState && p.X == column && p.Number == 0) == 1 &&
                    autoDoorPackets.Count(p => p.Type == MessageID.ToggleDoorState && p.X == column && p.Number == 1) == 1,
                    $"server crosses continuously and opens/closes the supported door once (direction={direction}, peak={serverMaxStep:F2}, clear={continuousServer}, X={actor.Center.X}, packets={string.Join(",", autoDoorPackets)})");
                Order("停止");

                Terraria.Main.netMode = NetmodeID.MultiplayerClient;
                Terraria.Main.myPlayer = 0;
                Call(playback, "Reset");
                bool openOnClient = false;
                float shownPeak = 0, maxDisplayError = 0;
                Vector2 previousDisplay = crossing[0].Position;
                for (int tick = 0; tick < crossing.Count; tick++)
                {
                    var frame = crossing[tick];
                    if (frame.Open != openOnClient)
                    {
                        if (frame.Open) Check(WorldGen.OpenDoor(column, floor - 2, direction), "client applies the native door open");
                        else Check(WorldGen.CloseDoor(column, floor - 2, forced: true), "client applies the native door close");
                        openOnClient = frame.Open;
                    }
                    double time = 10 + tick / 60.0;
                    if (tick % 6 == 0) AddDisplaySample((uint)(tick / 6 + 1), tick, time, frame.Position, frame.Velocity);
                    Call(displayProbe, "ApplyDisplay", time);
                    float renderTick = Math.Max(0, tick - (float)(delay * 60));
                    int beforeTick = (int)renderTick / 6 * 6;
                    int afterTick = Math.Min(beforeTick + 6, tick / 6 * 6);
                    Vector2 expected = Vector2.Lerp(crossing[beforeTick].Position, crossing[afterTick].Position,
                        (renderTick - beforeTick) / 6);
                    maxDisplayError = Math.Max(maxDisplayError, Vector2.Distance(clientActor.position, expected));
                    shownPeak = Math.Max(shownPeak, Vector2.Distance(previousDisplay, clientActor.position));
                    previousDisplay = clientActor.position;
                }
                Check(shownPeak <= 3.2f && maxDisplayError < 0.01f,
                    $"client playback crosses continuously when the door closes ahead of the delayed mirror (direction={direction}, peak={shownPeak:F2}, correction={maxDisplayError:F2})");
            }
            Call(playback, "Reset");
            Vector2 beforeClosedDoor = new(hinge - clientActor.width - 1, floor * 16 - clientActor.height);
            Vector2 towardClosedDoor = new(3, 0);
            AddDisplaySample(1, 0, 20, beforeClosedDoor, towardClosedDoor);
            Call(displayProbe, "ApplyDisplay", 20 + delay + 0.05);
            Check(Has(column, floor - 2, TileID.ClosedDoor) &&
                Collision.SolidCollision(beforeClosedDoor + towardClosedDoor * 3, clientActor.width, clientActor.height) &&
                clientActor.position == beforeClosedDoor,
                "a predicted step without authoritative doorway passage still stops outside the closed door");
        }
        finally
        {
            Terraria.Main.tile = beforeDoorTiles;
            owner.position = ownerBeforeDoorTrace;
        }
        actor.position = beforeMovement;
        actor.velocity = beforeVelocity;
        Call(displayProbe, "ClearMirror");
        Check((int)Property(displayProbe, "PanelMana")! == 0 && (int)Property(displayProbe, "PanelMaxMana")! == 0,
            "clearing the mirror also clears the displayed mana snapshot");
    }
    finally
    {
        Call(displayProbe, "ClearMirror");
        Terraria.Main.netMode = NetmodeID.Server;
        Terraria.Main.myPlayer = 255;
    }

    const int flatRow = 54;
    for (int x = 16; x <= 110; x++) ConstructionTile(x, flatRow, TileID.Dirt);
    void AdvanceFlatFollow()
    {
        Step();
        Call(actor, "HorizontalMovement");
        actor.velocity.Y += actor.gravity;
        Call(actor, "DryCollision", false, false);
    }
    foreach ((int direction, float speed) in new[] { (1, 1f), (-1, 2f) })
    {
        Order("停止");
        actor.position = new Vector2(60 * 16, flatRow * 16 - actor.height);
        owner.position = new Vector2(actor.position.X + direction * 65, flatRow * 16 - owner.height);
        actor.velocity = Vector2.Zero;
        owner.velocity = new Vector2(direction * speed, 0);
        actor.maxRunSpeed = actor.accRunSpeed = 3;
        actor.runAcceleration = 0.08f;
        actor.runSlowdown = 0.2f;
        actor.itemAnimation = actor.itemTime = 0;
        Order("跟随我");
        float smallestStride = float.PositiveInfinity;
        for (int tick = 0; tick < 240; tick++)
        {
            owner.position.X += owner.velocity.X;
            float previousX = actor.position.X;
            AdvanceFlatFollow();
            if (tick >= 45) smallestStride = Math.Min(smallestStride, (actor.position.X - previousX) * direction);
        }
        Check(smallestStride >= speed - 0.25f && !actor.controlJump,
            $"flat follow keeps native forward stride at controller speed {speed} (direction={direction}, minimum={smallestStride:F2})");
        owner.velocity = Vector2.Zero;
        for (int tick = 0; tick < 90; tick++) AdvanceFlatFollow();
        float finalGap = (owner.Bottom.X - actor.Bottom.X) * direction;
        Check(Math.Abs(actor.velocity.X) <= 0.15f && finalGap is >= 24 and <= 64,
            $"flat follow settles on the same side when the controller stops (gap={finalGap:F2})");
    }
    owner.velocity.X = -2;
    for (int tick = 0; tick < 50; tick++)
    {
        owner.position.X += owner.velocity.X;
        AdvanceFlatFollow();
    }
    Check(actor.controlLeft || actor.velocity.X < -0.15f, "flat follow resumes when the controller walks away");
    Order("停止");
    AdvanceFlatFollow();
    Check(!actor.controlLeft && !actor.controlRight && !(bool)Property(demo, "NavigationActive")!,
        "stop cancels the moving follow waypoint without later direction input");

    // A column outside the other fixtures. Drive the normal follow entry and
    // use native tile collision for each recorded fall, with a controlled gravity step.
    Terraria.Main.tile = (Tilemap)Activator.CreateInstance(typeof(Tilemap), all, null,
        new object[] { (ushort)Terraria.Main.maxTilesX, (ushort)Terraria.Main.maxTilesY }, null)!;
    const int shaftX = 120, shaftTop = 13, shaftMiddle = 26, shaftBottom = 99;
    Vector2 ShaftFeet(int row) => new(shaftX * 16 + 8, row * 16);
    for (int x = shaftX - 1; x <= shaftX + 1; x++)
    {
        ConstructionTile(x, shaftTop, TileID.Platforms);
        ConstructionTile(x, shaftMiddle, TileID.Platforms);
        ConstructionTile(x, shaftBottom, TileID.Dirt);
    }
    void ShaftGoal(int start)
    {
        PutFeet(ShaftFeet(start));
        actor.velocity = owner.velocity = Vector2.Zero;
        owner.position = ShaftFeet(shaftBottom) - new Vector2(owner.width / 2f, owner.height);
        Order("跟随我");
    }
    int FallTo(int row)
    {
        for (int ticks = 1; ticks <= 210; ticks++)
        {
            Step();
            actor.velocity.Y = Math.Min(10, actor.velocity.Y + 0.4f);
            actor.velocity = Collision.TileCollision(actor.position, actor.velocity, actor.width, actor.height,
                actor.controlDown, actor.controlDown);
            actor.position += actor.velocity;
            if (actor.Bottom.Y == ShaftFeet(row).Y && actor.velocity.Y == 0) return ticks;
        }
        return 0;
    }
    bool previousFallProtection = actor.noFallDmg;
    Item? previousWings = actor.equippedWings;
    actor.noFallDmg = false;
    actor.equippedWings = null;
    ShaftGoal(shaftTop);
    Check(FallTo(shaftMiddle) > 0 && !actor.controlDown,
        "follow drops thirteen tiles, releases Down and lands on the first intervening platform");
    Step();
    for (int tick = 0; tick < 180 && TaskState().GetProperty("actor").GetProperty("route")
        .GetProperty("status").GetString() == "planning"; tick++) Step();
    var blockedDrop = TaskState().GetProperty("actor").GetProperty("route");
    Check(!actor.controlDown && blockedDrop.GetProperty("reason").GetString() == "fall_damage_risk",
        $"a deeper drop from the intermediate platform reports damage risk and remains on the platform ({blockedDrop})");
    Order("停止");
    actor.noFallDmg = true;
    ShaftGoal(shaftMiddle);
    Step();
    Check(actor.controlDown, "the protected deep drop initially owns Down");
    actor.velocity = Collision.TileCollision(actor.position, Vector2.UnitY, actor.width, actor.height, true, true);
    actor.position += actor.velocity;
    Order("停止");
    Step();
    Check(!actor.controlDown && !actor.controlJump && !actor.controlLeft && !actor.controlRight,
        "stopping the protected drop in flight clears old movement input");
    ShaftGoal(shaftMiddle);
    int longFall = FallTo(shaftBottom);
    Check(longFall > 75 && !actor.controlDown, $"fall-protected follow reaches the bottom after a long native collision trace ({longFall} ticks)");
    Step();
    Check(TaskState().GetProperty("actor").GetProperty("route").GetProperty("status").GetString() == "arrived",
        "a long protected fall records arrival only after actual landing");
    Order("停止");
    Call(route, "Clear");
    Vector2 beyondSearch = ShaftFeet(shaftBottom - 36);
    string? SearchUntil(Vector2 target, int limit, out int cycles, out double peakMs)
    {
        string? result = null;
        peakMs = 0;
        for (cycles = 0; cycles < limit; cycles++)
        {
            Step();
            Call(actor, "JumpMovement");
            long routeClock = System.Diagnostics.Stopwatch.GetTimestamp();
            result = Call(route, "Advance", demo, actor, target, 8f, 8f, true, false)?.ToString();
            peakMs = Math.Max(peakMs, System.Diagnostics.Stopwatch.GetElapsedTime(routeClock).TotalMilliseconds);
            if (result != "Moving" || !(bool)Property(route, "Planning")!) break;
        }
        return result;
    }
    string? distantResult = SearchUntil(beyondSearch, 181, out int distantCycles, out double distantPeak);
    Check(distantResult == "Blocked" && (string?)Property(route, "LastFailure") == "local_search_window" && distantCycles > 0,
        $"a local search window that cannot reach a distant higher target reports its boundary after {distantCycles + 1} slices (peak {distantPeak:F3} ms)");
    Call(route, "Clear");

    const int cliffX = 137, cliffTop = 86, cliffBottom = 99;
    for (int x = cliffX - 2; x <= cliffX + 6; x++)
        ConstructionTile(x, x <= cliffX ? cliffTop : cliffBottom, TileID.Dirt);
    Vector2 cliffStart = new(cliffX * 16 + 8, cliffTop * 16);
    Vector2 cliffGoal = cliffStart + new Vector2(48, (cliffBottom - cliffTop) * 16);
    actor.noFallDmg = false;
    actor.velocity = owner.velocity = Vector2.Zero;
    PutFeet(cliffStart);
    owner.position = cliffGoal - new Vector2(owner.width / 2f, owner.height);
    Order("跟随我");
    bool walkedOff = true;
    for (int ticks = 0; ticks < 100 && (actor.Bottom.Y != cliffGoal.Y || actor.velocity.Y != 0); ticks++)
    {
        Step();
        walkedOff &= !actor.controlJump && !actor.controlDown;
        Call(actor, "HorizontalMovement");
        actor.velocity.Y = Math.Min(10, actor.velocity.Y + 0.4f);
        Call(actor, "DryCollision", false, false);
        Call(actor, "SlopingCollision", false, false);
    }
    Check(walkedOff && actor.Bottom.Y == cliffGoal.Y && actor.velocity.Y == 0 &&
        Math.Abs(actor.Bottom.X - cliffGoal.X) <= 20,
        $"follow walks off a thirteen-tile solid ledge and lands without Jump or Down (feet={actor.Bottom}, vy={actor.velocity.Y}, walked={walkedOff})");
    Order("停止");
    actor.noFallDmg = previousFallProtection;
    actor.equippedWings = previousWings;
    // Each fixture uses player input selected through the ordinary follow command.
    JsonElement MovementRoute() => TaskState().GetProperty("actor").GetProperty("route");
    void StepToMotion()
    {
        Step();
        for (int tick = 0; tick < 179 && MovementRoute().GetProperty("status").GetString() == "planning"; tick++)
        {
            Call(actor, "JumpMovement");
            Step();
        }
    }
    void PlaceForFollow(Vector2 start, Vector2 destination)
    {
        PutFeet(start);
        owner.position = destination - new Vector2(owner.width / 2f, owner.height);
        actor.velocity = owner.velocity = Vector2.Zero;
        actor.jump = 0;
        actor.releaseJump = true;
        Order("跟随我");
    }
    void NativeJumpAndCollision()
    {
        Call(actor, "JumpMovement");
        Call(actor, "HorizontalMovement");
        actor.velocity.Y = Math.Min(10, actor.velocity.Y + actor.gravity);
        Call(actor, "DryCollision", false, false);
        Call(actor, "SlopingCollision", false, false);
    }

    const int edgeColumn = 123, edgeRow = 76, edgeFloor = 80;
    for (int x = edgeColumn - 8; x <= edgeColumn + 8; x++) ConstructionTile(x, edgeFloor, TileID.Dirt);
    ConstructionTile(edgeColumn, edgeRow, TileID.Dirt);
    Tile edgeTile = Terraria.Main.tile[edgeColumn, edgeRow];
    foreach (int side in new[] { -1, 1 })
    {
        SlopeType shape = side < 0 ? SlopeType.SlopeDownRight : SlopeType.SlopeDownLeft;
        edgeTile.Slope = shape;
        float center = edgeColumn * 16 + 8;
        Vector2 nearEdge = new(center + side * (8 + actor.width / 2f - 5), edgeRow * 16 - 2);
        foreach (int targetSide in new[] { side, -side })
        {
            Order("停止");
            Vector2 goal = new(center + targetSide * 60, edgeFloor * 16);
            PutFeet(nearEdge);
            actor.velocity = Vector2.Zero;
            for (int tick = 0; tick < 18; tick++) NativeJumpAndCollision();
            Vector2 edgeStart = actor.Bottom;
            Check(edgeStart.X == nearEdge.X && edgeStart.Y == edgeRow * 16 + 11 &&
                (bool)groundedCheck.Invoke(null, [actor])!,
                $"native dry and slope collision supports a player overhanging the tile with only five pixels of overlap ({shape})");
            PlaceForFollow(edgeStart, goal);
            bool usedJumpOrDrop = false;
            for (int tick = 0; tick < 160; tick++)
            {
                Step();
                usedJumpOrDrop |= actor.controlJump || actor.controlDown;
                if (MovementRoute().GetProperty("status").GetString() == "blocked") break;
                NativeJumpAndCollision();
            }
            Check(edgeTile.HasTile && edgeTile.Slope == shape && actor.Bottom.Y == goal.Y &&
                Math.Abs(actor.Bottom.X - goal.X) <= 20 && actor.velocity.Y == 0 &&
                MovementRoute().GetProperty("status").GetString() == "arrived" && (targetSide != side || !usedJumpOrDrop),
                $"follow leaves the narrow {shape} edge with its tile intact (target side {targetSide}, feet={actor.Bottom}, route={MovementRoute()})");
        }
    }
    Order("停止");
    Vector2 stopEdge = new(edgeColumn * 16 + 16 + actor.width / 2f - 5, edgeRow * 16 + 11);
    PlaceForFollow(stopEdge, new Vector2(edgeColumn * 16 + 68, edgeFloor * 16));
    bool leftSlopeContact = false;
    for (int tick = 0; tick < 20; tick++)
    {
        Step();
        NativeJumpAndCollision();
        if (actor.Bottom.Y > stopEdge.Y && actor.Bottom.Y < edgeRow * 16 + 16 && actor.velocity.Y > 0)
        {
            leftSlopeContact = true;
            break;
        }
    }
    Order("停止");
    bool resumedSlopeInput = false;
    for (int tick = 0; tick < 45; tick++)
    {
        Step();
        resumedSlopeInput |= actor.controlLeft || actor.controlRight || actor.controlJump || actor.controlDown;
        NativeJumpAndCollision();
    }
    Check(leftSlopeContact && !resumedSlopeInput && edgeTile.HasTile,
        $"stop interrupts a brief loss of contact at the slope edge without resuming movement (loss observed={leftSlopeContact})");
    edgeTile.HasTile = false;
    for (int x = edgeColumn - 8; x <= edgeColumn + 8; x++)
    {
        Tile floor = Terraria.Main.tile[x, edgeFloor];
        floor.HasTile = false;
    }

    const int ropeX = 152, ropeFloor = 93, ropeExit = 84;
    Terraria.Main.tileRope[TileID.Rope] = true;
    for (int y = ropeExit - 5; y < ropeFloor; y++) ConstructionTile(ropeX, y, TileID.Rope);
    for (int x = ropeX - 3; x <= ropeX + 3; x++) ConstructionTile(x, ropeFloor, TileID.Dirt);
    for (int x = ropeX + 1; x <= ropeX + 4; x++) ConstructionTile(x, ropeExit, TileID.Platforms);
    Vector2 ropeStart = new(ropeX * 16 + 8, ropeFloor * 16);
    Vector2 ropeLanding = ropeStart + new Vector2(32, (ropeExit - ropeFloor) * 16);
    PlaceForFollow(ropeStart, ropeLanding);
    StepToMotion();
    Check(actor.controlUp && MovementRoute().GetProperty("motion").GetString() == "Rope",
        $"follow selects a rope edge and presses native Up ({MovementRoute()})");
    Call(actor, "FindPulley");
    Check(actor.pulley, "the installed Player enters its native pulley state from route input");
    Step();
    Check(actor.controlUp && !actor.controlJump, "attached rope movement continues with Up and leaves Jump released");
    PutFeet(ropeStart with { Y = ropeLanding.Y });
    actor.velocity = Vector2.Zero;
    actor.releaseJump = true;
    Step();
    Check(actor.controlRight && actor.controlJump,
        "a wide rope exit requests the native pulley jump and steers toward the intermediate landing");
    Order("停止");
    Step();
    Check(!actor.controlUp && !actor.controlDown && !actor.controlJump, "stopping a rope route releases active controls");
    actor.pulley = false;
    PlaceForFollow(ropeStart with { Y = ropeLanding.Y }, ropeStart);
    Step();
    Call(actor, "FindPulley");
    Check(actor.controlDown && actor.pulley, "descending follow selects Down and can enter the native pulley from above");
    Order("停止");
    actor.pulley = false;
    PlaceForFollow(ShaftFeet(shaftMiddle), ShaftFeet(shaftBottom));
    Order("跟随我，允许摔伤");
    Step();
    Check(actor.controlDown && MovementRoute().GetProperty("motion").GetString() == "Drop",
        "a controller-authorized follow may start the same deep fall that ordinary follow refused");
    Order("停止");

    const int multiX = 164, multiGround = 81, multiUpper = multiGround - 10;
    for (int x = multiX - 1; x <= multiX + 1; x++)
    {
        ConstructionTile(x, multiGround, TileID.Dirt);
        ConstructionTile(x, multiUpper, TileID.Platforms);
    }
    Vector2 multiStart = new(multiX * 16 + 8, multiGround * 16);
    Vector2 multiGoal = multiStart with { Y = multiUpper * 16 };
    for (int i = 0; i < Terraria.Main.gore.Length; i++) Terraria.Main.gore[i] ??= new Gore();
    var cloud = Terraria.ModLoader.ExtraJump.CloudInABottle;
    actor.GetJumpState(cloud).Enable();
    Call(actor, "RefreshDoubleJumps");
    PlaceForFollow(multiStart, multiGoal);
    actor.gravity = 0.4f;
    Player.jumpHeight = 15;
    Player.jumpSpeed = 5.01f;
    Call(actor, "JumpMovement");
    bool selectedExtra = false, consumedExtra = false;
    for (int tick = 0; tick < 150; tick++)
    {
        Step();
        selectedExtra |= MovementRoute().GetProperty("motion").GetString() == "ExtraJump";
        NativeJumpAndCollision();
        consumedExtra |= !actor.GetJumpState(cloud).Available;
        if (actor.Bottom.Y == multiGoal.Y && actor.velocity.Y == 0) break;
    }
    Check(selectedExtra && consumedExtra && actor.Bottom.Y == multiGoal.Y && actor.velocity.Y == 0,
        $"follow consumes the native cloud jump and lands ten tiles up (feet={actor.Bottom}, route={MovementRoute()}, consumed={consumedExtra})");
    Call(actor, "RefreshDoubleJumps");
    Check(actor.GetJumpState(cloud).Available, "native landing refresh restores the cloud jump resource");
    Order("停止");

    PlaceForFollow(ShaftFeet(shaftMiddle), ShaftFeet(shaftBottom));
    bool brakeConsumed = false;
    for (int tick = 0; tick < 170; tick++)
    {
        Step();
        bool pressedWhileFalling = actor.controlJump && actor.velocity.Y > 0;
        Call(actor, "JumpMovement");
        if (pressedWhileFalling && !actor.GetJumpState(cloud).Available && actor.velocity.Y < 0)
            brakeConsumed = true;
        actor.velocity.Y = Math.Min(10, actor.velocity.Y + actor.gravity);
        actor.velocity = Collision.TileCollision(actor.position, actor.velocity, actor.width, actor.height,
            actor.controlDown, actor.controlDown);
        actor.position += actor.velocity;
        if (actor.Bottom.Y == ShaftFeet(shaftBottom).Y && actor.velocity.Y == 0) break;
    }
    Check(brakeConsumed && actor.Bottom.Y == ShaftFeet(shaftBottom).Y && actor.velocity.Y == 0,
        "follow spends an available native extra jump late in the shaft and obtains a second landing");
    Order("停止");


    const int hookX = 178, hookGround = 84, hookUpper = hookGround - 11;
    for (int x = hookX - 2; x <= hookX + 2; x++) ConstructionTile(x, hookGround, TileID.Dirt);
    ConstructionTile(hookX + 2, hookUpper, TileID.Platforms);
    ConstructionTile(hookX, hookUpper - 9, TileID.Dirt);
    Vector2 hookStart = new(hookX * 16 + 8, hookGround * 16);
    Vector2 hookGoal = new(hookStart.X + 32, hookUpper * 16);
    actor.GetJumpState(cloud).Available = false;
    Terraria.Main.projHook[ProjectileID.Hook] = true;
    actor.miscEquips[4] = new Item(ItemID.GrapplingHook);
    PlaceForFollow(hookStart, hookGoal);
    StepToMotion();
    var routeHook = Terraria.Main.projectile.FirstOrDefault(p => p.active && p.owner == actor.whoAmI && p.type == ProjectileID.Hook);
    Check(routeHook != null && routeHook.velocity.Y < 0 && MovementRoute().GetProperty("motion").GetString() == "Grapple",
        $"normal follow launches the equipped native grapple under the AI slot ({MovementRoute()})");
    for (int tick = 0; tick < 60 && routeHook!.ai[0] != 2; tick++)
    {
        Call(routeHook, "AI_007_GrapplingHooks");
        routeHook.position += routeHook.velocity;
    }
    Check(routeHook!.ai[0] == 2 && actor.grapCount > 0, "native hook AI attaches to the planned solid world tile on the server");
    Call(actor, "GrappleMovement");
    Check(actor.velocity.Y < 0, "the installed GrappleMovement pulls the AI towards the real hook");
    Order("停止");
    Step();
    Check(!routeHook.active && actor.grapCount == 0 && !actor.controlHook, "stop releases the native hook and clears its route input");
    PlaceForFollow(hookStart, hookGoal);
    StepToMotion();
    var travelHook = Terraria.Main.projectile.First(p => p.active && p.owner == actor.whoAmI && p.type == ProjectileID.Hook);
    bool didAttach = false;
    for (int tick = 0; tick < 150; tick++)
    {
        if (travelHook.active && !didAttach)
        {
            Call(travelHook, "AI_007_GrapplingHooks");
            travelHook.position += travelHook.velocity;
            didAttach = travelHook.ai[0] == 2;
        }
        if (actor.grapCount > 0)
            Call(actor, "GrappleMovement");
        else
        {
            Call(actor, "HorizontalMovement");
            actor.velocity.Y = Math.Min(10, actor.velocity.Y + actor.gravity);
        }
        Call(actor, "DryCollision", false, false);
        Call(actor, "SlopingCollision", false, false);
        Step();
        if (MovementRoute().GetProperty("status").GetString() == "arrived") break;
    }
    Check(didAttach && !travelHook.active && actor.grapCount == 0 && actor.Bottom.Y == hookGoal.Y &&
        MovementRoute().GetProperty("status").GetString() == "arrived",
        $"the grapple route releases near its anchor and continues to a verified landing ({MovementRoute()}, feet={actor.Bottom})");
    Order("停止");
    actor.miscEquips[4] = new Item();

    const int poolX = 192, poolFloor = 93;
    for (int x = poolX - 3; x <= poolX + 5; x++)
    {
        ConstructionTile(x, poolFloor, TileID.Dirt);
        for (int y = poolFloor - 7; y < poolFloor; y++)
        {
            Tile liquid = Terraria.Main.tile[x, y];
            liquid.LiquidType = LiquidID.Water;
            liquid.LiquidAmount = byte.MaxValue;
        }
    }
    Vector2 poolStart = new(poolX * 16 + 8, (poolFloor - 1) * 16);
    Vector2 poolGoal = poolStart - new Vector2(0, 48);
    PlaceForFollow(poolStart, poolGoal);
    actor.wet = Collision.WetCollision(actor.position, actor.width, actor.height);
    owner.wet = Collision.WetCollision(owner.position, owner.width, owner.height);
    actor.accFlipper = true;
    var flipperJump = Terraria.ModLoader.ExtraJump.Flipper;
    actor.GetJumpState(flipperJump).Enable();
    Call(actor, "RefreshDoubleJumps");
    actor.velocity.Y = 1;
    StepToMotion();
    bool swimInput = MovementRoute().GetProperty("motion").GetString() == "Swim" && actor.controlJump;
    Call(actor, "JumpMovement");
    Check(swimInput && actor.velocity.Y < 0, "ordinary water follow uses the original flipper's native upward jump");
    Order("停止");
    Step();
    Check(!actor.controlJump && !actor.controlUp && !actor.controlDown, "stopping a swim clears the old movement input");
    actor.accFlipper = actor.wet = owner.wet = false;
    actor.GetJumpState(flipperJump).Disable();

    // A one-tile bank beside shallow water is a grounded jump for a player without flippers.
    const int shallowX = 182, shallowFloor = 93;
    for (int x = shallowX - 1; x <= shallowX + 6; x++)
    {
        ConstructionTile(x, shallowFloor, TileID.Dirt);
        if (x >= shallowX + 1) ConstructionTile(x, shallowFloor - 1, TileID.Dirt);
        else
        {
            Tile liquid = Terraria.Main.tile[x, shallowFloor - 1];
            liquid.LiquidType = LiquidID.Water;
            liquid.LiquidAmount = byte.MaxValue;
        }
    }
    Vector2 shallowStart = new(shallowX * 16 + 4, shallowFloor * 16);
    Vector2 bankGoal = new((shallowX + 3) * 16 + 8, (shallowFloor - 1) * 16);
    PutFeet(shallowStart);
    actor.velocity = Vector2.Zero;
    actor.jump = 0;
    actor.wet = Collision.WetCollision(actor.position, actor.width, actor.height);
    Check(actor.wet && (bool)groundedCheck.Invoke(null, [actor])!, "native contact detects a supported shallow-water start");
    actor.releaseJump = actor.controlJump = true;
    Call(actor, "UpdateJumpHeight");
    Call(actor, "JumpMovement");
    Check(actor.velocity.Y < 0, "a native player without flippers jumps from the floor of shallow water");
    PlaceForFollow(shallowStart, bankGoal);
    bool shallowJump = false;
    for (int tick = 0; tick < 240; tick++)
    {
        Call(actor, "UpdateJumpHeight");
        Step();
        if (MovementRoute().GetProperty("status").GetString() == "arrived") break;
        bool launch = actor.controlJump && actor.wet && actor.velocity.Y == 0;
        Call(actor, "JumpMovement");
        shallowJump |= launch && actor.velocity.Y < 0;
        Call(actor, "HorizontalMovement");
        actor.velocity.Y = Math.Min(10, actor.velocity.Y + actor.gravity);
        Call(actor, actor.wet ? "WaterCollision" : "DryCollision", false, false);
        Call(actor, "SlopingCollision", false, false);
        actor.wet = Collision.WetCollision(actor.position, actor.width, actor.height);
    }
    Check(shallowJump && !actor.wet && actor.Bottom.Y == bankGoal.Y && Math.Abs(actor.Bottom.X - bankGoal.X) <= 16 &&
        MovementRoute().GetProperty("status").GetString() == "arrived",
        $"follow takes a native jump from shallow water and reaches the dry bank without flippers ({MovementRoute()}, feet={actor.Bottom})");
    Order("停止");
    actor.wet = false;

    const int deepX = 202, deepTop = 14, deepBottom = 155;
    for (int x = deepX - 1; x <= deepX + 1; x++)
    {
        ConstructionTile(x, deepTop, TileID.Platforms);
        ConstructionTile(x, deepBottom, TileID.Dirt);
    }
    Vector2 deepStart = new(deepX * 16 + 8, deepTop * 16);
    Vector2 deepGoal = deepStart with { Y = deepBottom * 16 };
    actor.noFallDmg = true;
    PlaceForFollow(deepStart, deepGoal);
    Step();
    bool pendingShaft = !actor.controlDown && MovementRoute().GetProperty("reason").GetString() == "vertical_search_pending";
    Step();
    Check(pendingShaft && actor.controlDown,
        "a shaft beyond the per-tick collision budget resumes its scan before asking for Down");
    Order("停止");
    actor.noFallDmg = previousFallProtection;

    const int flightX = 209, flightFloor = 90, flightTop = flightFloor - 10;
    for (int x = flightX - 1; x <= flightX + 1; x++)
    {
        ConstructionTile(x, flightFloor, TileID.Dirt);
        ConstructionTile(x, flightTop, TileID.Platforms);
    }
    Vector2 flightStart = new(flightX * 16 + 8, flightFloor * 16);
    Vector2 flightGoal = flightStart with { Y = flightTop * 16 };
    var bootsItem = new Item(ItemID.RocketBoots);
    actor.ApplyEquipFunctional(bootsItem, false);
    actor.rocketTime = 7; // Native starting fuel for the controlled in-air fixture.
    actor.GetJumpState(cloud).Available = false;
    actor.GetJumpState(flipperJump).Available = false;
    PlaceForFollow(flightStart, flightGoal);
    Call(actor, "JumpMovement");
    StepToMotion();
    Check(actor.rocketBoots > 0 && actor.controlJump && MovementRoute().GetProperty("motion").GetString() == "Flight",
        $"the rocket boot's equipped effect provides a flight route and native Jump ({MovementRoute()})");
    PutFeet(flightStart - new Vector2(0, 52));
    actor.velocity.Y = 1;
    actor.rocketTime = 0;
    actor.jump = 0;
    Step();
    Check(!actor.controlJump, "flight stops requesting rocket thrust when the live reservoir is exhausted");
    Order("停止");
    actor.rocketBoots = 0;

    Terraria.Initializers.WingStatsInitializer.Load();
    var wingItem = new Item(ItemID.AngelWings);
    actor.ApplyEquipFunctional(wingItem, false);
    actor.wingTime = actor.wingTimeMax;
    PlaceForFollow(flightStart, flightGoal);
    Call(actor, "JumpMovement");
    StepToMotion();
    PutFeet(flightStart - new Vector2(0, 52));
    actor.velocity.Y = 1;
    actor.jump = 0;
    Step();
    float beforeWing = actor.velocity.Y;
    Call(actor, "WingMovement");
    Check(actor.wingsLogic == wingItem.wingSlot && actor.wingTimeMax > 0 && actor.controlJump &&
        actor.velocity.Y < beforeWing && MovementRoute().GetProperty("motion").GetString() == "Flight",
        "wing follow uses equipped native wings and the installed WingMovement changes vertical velocity");
    Order("停止");
    Step();
    Check(!actor.controlJump && !actor.controlLeft && !actor.controlRight, "stopping flight clears Jump and aerial steering");


    // A high shelf is only reachable using the equipped cloud after a walk.
    // The planner must discover intermediate actions before pressing any input.
    const int mixedFloor = 101, mixedShelf = 91;
    Vector2 MixedFeet(int column, int row) => new(column * 16 + 8, row * 16);
    for (int x = 218; x <= 230; x++) ConstructionTile(x, mixedFloor, TileID.Dirt);
    for (int x = 228; x <= 240; x++) ConstructionTile(x, mixedShelf, TileID.Platforms);
    actor.miscEquips[4].TurnToAir();
    actor.wingsLogic = 0;
    actor.wingTime = 0;
    actor.equippedWings = null;
    actor.rocketBoots = 0;
    actor.GetJumpState(cloud).Enable();
    actor.GetJumpState(flipperJump).Available = false;
    Call(actor, "RefreshDoubleJumps");
    actor.GetJumpState(flipperJump).Available = false;
    Vector2 mixedStart = MixedFeet(223, mixedFloor), mixedGoal = MixedFeet(238, mixedShelf);
    PutFeet(mixedStart);
    actor.velocity = Vector2.Zero;
    actor.releaseJump = true;
    Call(route, "Clear");
    var plannedMotions = new List<string>();
    string[]? initialPlanModes = null;
    int planningCycles = 0;
    bool noInputWhilePlanning = true, mixedArrived = false, spentBeforeLanding = false, requestedSpentJump = false;
    double peakRouteAdvance = 0;
    string? mixedProgress = null;
    for (int tick = 0; tick < 520; tick++)
    {
        Step();
        long routeClock = System.Diagnostics.Stopwatch.GetTimestamp();
        mixedProgress = Call(route, "Advance", demo, actor, mixedGoal, 8f, 8f, true, false)?.ToString();
        peakRouteAdvance = Math.Max(peakRouteAdvance, System.Diagnostics.Stopwatch.GetElapsedTime(routeClock).TotalMilliseconds);
        Call(demo, "PreUpdatePlayers");
        JsonElement sample = MovementRoute();
        if (sample.GetProperty("status").GetString() == "planning")
        {
            planningCycles++;
            noInputWhilePlanning &= !actor.controlLeft && !actor.controlRight && !actor.controlJump && !actor.controlDown;
        }
        if (sample.GetProperty("motion").GetString() is { } motionName)
        {
            if (plannedMotions.Count == 0 || plannedMotions[^1] != motionName) plannedMotions.Add(motionName);
            if (initialPlanModes == null && sample.GetProperty("plan").GetString() == "complete")
            {
                var queued = (System.Collections.IEnumerable)route.GetType().GetField("remaining", all)!.GetValue(route)!;
                initialPlanModes = queued.Cast<object>().Select(edge => Property(edge, "Motion")!.ToString()!)
                    .Prepend(motionName).ToArray();
            }
        }
        if (mixedProgress == "Arrived") { mixedArrived = true; break; }
        if (mixedProgress == "Blocked") break;
        bool wasSpent = !actor.GetJumpState(cloud).Available;
        if (wasSpent && actor.velocity.Y > 0 && actor.controlJump) requestedSpentJump = true;
        NativeJumpAndCollision();
        spentBeforeLanding |= !actor.GetJumpState(cloud).Available && actor.Bottom.Y != mixedShelf * 16;
    }
    Check(planningCycles > 0 && noInputWhilePlanning,
        $"mixed route pauses across {planningCycles} planning cycles without owning input (Advance peak {peakRouteAdvance:F3} ms)");
    int airborneEdge = Array.IndexOf(initialPlanModes ?? Array.Empty<string>(), "ExtraJump");
    Check(airborneEdge > 0 && initialPlanModes!.Skip(airborneEdge + 1).Contains("Walk"),
        "the initial search stores walking and extra jump edges together before the first takeoff");
    Check(mixedArrived && plannedMotions.SequenceEqual(new[] { "Walk", "ExtraJump", "Walk" }),
        $"the same route executes Walk, ExtraJump and Walk through native movement ({string.Join(", ", plannedMotions)}, {mixedProgress}, feet={actor.Bottom}, {MovementRoute()})");
    Check(spentBeforeLanding && !requestedSpentJump,
        "the mixed route observes the cloud jump consumption and does not request another jump with the spent resource");

    // On this floor the only entry onto the higher shelf is to the actor's left.
    // The solid roof on the right makes the straight approach impossible.
    const int detourFloor = 125, detourShelf = 115;
    for (int x = 218; x <= 240; x++) ConstructionTile(x, detourFloor, TileID.Dirt);
    for (int x = 221; x <= 246; x++) ConstructionTile(x, detourShelf, x <= 226 ? TileID.Platforms : TileID.Dirt);
    for (int y = detourShelf + 1; y < detourFloor - 3; y++)
        ConstructionTile(232, y, TileID.Dirt);
    Vector2 detourStart = MixedFeet(233, detourFloor), detourGoal = MixedFeet(239, detourShelf);
    Call(demo, "Stop");
    Call(route, "Clear");
    PutFeet(detourStart);
    actor.velocity = Vector2.Zero;
    actor.releaseJump = true;
    Call(actor, "RefreshDoubleJumps");
    actor.GetJumpState(flipperJump).Available = false;
    Call(actor, "JumpMovement");
    string? detourResult = SearchUntil(detourGoal, 180, out int detourCycles, out double detourPeak);
    Call(demo, "PreUpdatePlayers");
    Check(detourResult == "Moving" && detourCycles > 0 && actor.controlLeft &&
        MovementRoute().GetProperty("plan").GetString() == "complete",
        $"a route can initially walk away from the target ({detourCycles + 1} slices, peak {detourPeak:F3} ms, {MovementRoute()})");

    // Remove the entry platforms before reaching the planned airborne edge.
    for (int x = 221; x <= 226; x++)
    {
        Tile removedPlatform = Terraria.Main.tile[x, detourShelf];
        removedPlatform.HasTile = false;
    }
    bool editedReplanned = false, issuedStaleJump = false;
    string? editedResult = null;
    for (int tick = 0; tick < 360; tick++)
    {
        Step();
        editedResult = Call(route, "Advance", demo, actor, detourGoal, 8f, 8f, true, false)?.ToString();
        Call(demo, "PreUpdatePlayers");
        editedReplanned |= (bool)Property(route, "Planning")!;
        var editedSample = MovementRoute();
        int jumpColumn = (int)(editedSample.GetProperty("stepOrObservedX").GetSingle() / 16);
        issuedStaleJump |= actor.controlJump && jumpColumn is >= 221 and <= 226 &&
            editedSample.GetProperty("stepOrObservedY").GetSingle() == detourShelf * 16;
        if (editedResult != "Moving") break;
        NativeJumpAndCollision();
    }
    Check(editedReplanned && !issuedStaleJump && editedResult == "Blocked" && actor.Bottom.Y == detourFloor * 16,
        $"removing a queued takeoff destination causes a fresh search without the obsolete jump ({editedResult}, replanned={editedReplanned}, staleJump={issuedStaleJump}, {MovementRoute()})");
    for (int x = 221; x <= 226; x++) ConstructionTile(x, detourShelf, TileID.Platforms);

    Call(demo, "Stop");
    Call(route, "Clear");
    PutFeet(mixedStart);
    actor.velocity = Vector2.Zero;
    Call(actor, "RefreshDoubleJumps");
    actor.GetJumpState(flipperJump).Available = false;
    string? planningResult = SearchUntil(mixedGoal + new Vector2(0, -400), 1, out _, out _);
    var searchField = route.GetType().GetField("search", all)!;
    object? searchBefore = searchField.GetValue(route);
    string? retargeted = SearchUntil(mixedGoal + new Vector2(4, -400), 1, out _, out _);
    Check(planningResult == "Moving" && retargeted == "Moving" && searchBefore != null &&
        ReferenceEquals(searchBefore, searchField.GetValue(route)),
        "a small goal movement reuses the frontier and the unfinished expansion");
    Call(demo, "Move", -1, 30);
    SearchUntil(mixedGoal + new Vector2(4, -400), 1, out _, out _);
    Call(demo, "PreUpdatePlayers");
    Check(searchField.GetValue(route) == null && actor.controlLeft && !actor.controlRight &&
        !actor.controlJump, "a replacement input discards an unfinished search without taking over movement");
    Call(demo, "RequestStop");
    Call(route, "Clear");

    PutFeet(detourStart);
    actor.velocity = Vector2.Zero;
    string? deadlinePending = SearchUntil(detourGoal, 1, out _, out _);
    Step(180);
    Call(actor, "JumpMovement");
    string? deadline = Call(route, "Advance", demo, actor, detourGoal, 8f, 8f, true, false)?.ToString();
    Check(deadlinePending == "Moving" && deadline == "Blocked" &&
        (string?)Property(route, "LastFailure") == "local_search_budget",
        "the overall search deadline ends an unfinished in-window search with a budget result");

    // The goal is outside the horizontal and vertical search window.
    // A supported forward boundary is available even though the rest is outside this search.
    const int prefixFloor = 140;
    for (int x = 156; x <= 199; x++) ConstructionTile(x, prefixFloor, TileID.Dirt);
    Call(route, "Clear");
    PutFeet(MixedFeet(177, prefixFloor));
    actor.velocity = Vector2.Zero;
    string? prefixResult = SearchUntil(MixedFeet(218, 105), 181, out int prefixCycles, out double prefixPeak);
    Call(demo, "PreUpdatePlayers");
    Check(prefixResult == "Moving" && actor.controlRight && MovementRoute().GetProperty("plan").GetString() == "partial",
        $"an out-of-window request can yield a supported route prefix ({prefixCycles + 1} slices, peak {prefixPeak:F3} ms, {MovementRoute()})");

    int searchCount = MovementRoute().GetProperty("searches").GetInt32();
    var flatTimes = new List<double>();
    for (int trial = 0; trial < 24; trial++)
    {
        Call(demo, "Stop");
        Call(route, "Clear");
        PutFeet(MixedFeet(177, prefixFloor));
        actor.velocity = Vector2.Zero;
        SearchUntil(MixedFeet(183, prefixFloor), 1, out _, out double flatMs);
        flatTimes.Add(flatMs);
    }
    flatTimes.Sort();
    Check(MovementRoute().GetProperty("searches").GetInt32() == searchCount &&
        MovementRoute().GetProperty("motion").GetString() == "Walk",
        $"24 flat advances retain the walking shortcut without a search slice (median {flatTimes[12]:F3} ms, peak {flatTimes[^1]:F3} ms)");
    Call(demo, "RequestStop");




    // The left end of the roof lies outside the original 256 px radius.
    // Both destinations are unreachable from the lower corridor until the roof is climbed.
    Terraria.Main.maxTilesX = 1024;
    Terraria.Main.maxTilesY = 256;
    Terraria.Main.tile = (Tilemap)Activator.CreateInstance(typeof(Tilemap), all, null,
        new object[] { (ushort)Terraria.Main.maxTilesX, (ushort)Terraria.Main.maxTilesY }, null)!;
    const int corridorFloor = 155, roof = 151;
    for (int x = 94; x <= 139; x++) ConstructionTile(x, corridorFloor, TileID.Dirt);
    for (int x = 100; x <= 155; x++) ConstructionTile(x, roof, TileID.Dirt);
    Vector2 corridorStart = MixedFeet(122, corridorFloor);
    var lastSearchProperty = route.GetType().GetProperty("LastSearch", all)!;
    (int Nodes, int Expansions, int Work) RouteSearchStats() =>
        ((int, int, int))lastSearchProperty.GetValue(route)!;
    string? AdvanceFixtureRoute(Vector2 destination)
    {
        gameTick.SetValue(null, Terraria.Main.GameUpdateCount + 1);
        string? result = Call(route, "Advance", demo, actor, destination, 8f, 8f, true, false)?.ToString();
        Call(demo, "PreUpdatePlayers");
        return result;
    }

    PutFeet(corridorStart);
    actor.velocity = Vector2.Zero;
    actor.releaseJump = true;
    Call(route, "Clear");
    AdvanceFixtureRoute(MixedFeet(128, roof));
    object? vacantSearch = searchField.GetValue(route);
    actor.miscEquips[4] = new Item(ItemID.GrapplingHook);
    AdvanceFixtureRoute(MixedFeet(128, roof));
    Check(vacantSearch != null && searchField.GetValue(route) is { } equippedSearch &&
        !ReferenceEquals(vacantSearch, equippedSearch),
        "equipping a native grapple replaces the frontier built for the previous movement capabilities");
    actor.miscEquips[4].TurnToAir();

    (bool Arrived, bool FirstLeft, float MinX, int Expansions, int Nodes, int Work, int PlanningTicks,
        double PlanningMs, double PeakMs) TraverseRoof(int destinationColumn)
    {
        Call(demo, "RequestStop");
        Call(route, "Clear");
        PutFeet(corridorStart);
        actor.velocity = Vector2.Zero;
        actor.releaseJump = true;
        actor.equippedWings = null;
        actor.wingsLogic = actor.rocketBoots = 0;
        actor.GetJumpState(cloud).Available = false;
        actor.GetJumpState(flipperJump).Available = false;
        Call(actor, "JumpMovement");
        bool firstLeft = false, directionObserved = false;
        int expansions = 0, nodes = 0, work = 0, planningTicks = 0;
        float minX = actor.Bottom.X;
        double planningMs = 0, peakMs = 0;
        string? result = null;
        Vector2 destination = MixedFeet(destinationColumn, roof);
        for (int tick = 0; tick < 1750; tick++)
        {
            long timer = System.Diagnostics.Stopwatch.GetTimestamp();
            result = AdvanceFixtureRoute(destination);
            double ms = System.Diagnostics.Stopwatch.GetElapsedTime(timer).TotalMilliseconds;
            peakMs = Math.Max(peakMs, ms);
            if ((bool)Property(route, "Planning")!)
            {
                planningTicks++;
                planningMs += ms;
            }
            var searchStats = RouteSearchStats();
            expansions = Math.Max(expansions, searchStats.Expansions);
            nodes = Math.Max(nodes, searchStats.Nodes);
            work = Math.Max(work, searchStats.Work);
            if (!directionObserved && (actor.controlLeft || actor.controlRight))
            {
                firstLeft = actor.controlLeft;
                directionObserved = true;
            }
            if (result != "Moving") break;
            NativeJumpAndCollision();
            minX = Math.Min(minX, actor.Bottom.X);
        }
        Console.WriteLine($"ROOF column={destinationColumn}, result={result}, feet={actor.Bottom}, route={MovementRoute()}");
        return (result == "Arrived" && LocalFeetMatch(destination), firstLeft, minX, expansions, nodes, work,
            planningTicks, planningMs, peakMs);
    }

    bool LocalFeetMatch(Vector2 destination) => actor.Bottom.Y == destination.Y &&
        Math.Abs(actor.Bottom.X - destination.X) <= 8 && actor.velocity.Y == 0;
    var interiorDetour = TraverseRoof(128);
    Check(interiorDetour.Arrived && interiorDetour.FirstLeft && corridorStart.X - interiorDetour.MinX > 256 &&
        interiorDetour.Expansions > 0,
        $"an in-window roof destination requires a native crossing outside the original region ({interiorDetour})");
    var exteriorDetour = TraverseRoof(147);
    Check(exteriorDetour.Arrived && exteriorDetour.FirstLeft && corridorStart.X - exteriorDetour.MinX > 256,
        $"an out-of-window route starts away from the destination and later arrives across windows ({exteriorDetour})");

    // One tile column occludes the ground shot. Rising past it opens a line of
    // sight to the anchor. The rest is native projectile attachment and pull.
    const int airStartColumn = 79, airFloor = 109, airGoalRow = 101;
    for (int x = 78; x <= 79; x++) ConstructionTile(x, airFloor, TileID.Dirt);
    for (int y = 102; y <= 106; y++) ConstructionTile(81, y, TileID.Dirt);
    ConstructionTile(84, 93, TileID.Dirt);
    ConstructionTile(82, airGoalRow, TileID.Platforms);
    actor.miscEquips[4] = new Item(ItemID.GrapplingHook);
    actor.GetJumpState(cloud).Available = false;
    Vector2 airStart = MixedFeet(airStartColumn, airFloor), airGoal = MixedFeet(82, airGoalRow);
    Call(demo, "RequestStop");
    Call(route, "Clear");
    PutFeet(airStart);
    actor.velocity = Vector2.Zero;
    actor.releaseJump = true;
    Call(actor, "JumpMovement");
    bool shotAboveFloor = false, nativeLatch = false, releasedAfterLatch = false, resourcesAtRelease = false;
    (bool Cloud, float Wing, int Rocket) AirResources() => (actor.GetJumpState(cloud).Available,
        actor.wingsLogic > 0 ? actor.wingTime : 0, actor.rocketBoots > 0 ? actor.rocketTime : 0);
    (bool Cloud, float Wing, int Rocket)? resourcesAtShot = null;
    int airPlanningTicks = 0;
    double airPlanningMs = 0, airPeakMs = 0;
    (int Nodes, int Expansions, int Work) airPlanStats = default;
    List<string> executedAirModes = new();
    string[]? plannedAirModes = null;
    Projectile? airHook = null;
    string? airborneResult = null;
    for (int tick = 0; tick < 400; tick++)
    {
        long airClock = System.Diagnostics.Stopwatch.GetTimestamp();
        airborneResult = AdvanceFixtureRoute(airGoal);
        double airMs = System.Diagnostics.Stopwatch.GetElapsedTime(airClock).TotalMilliseconds;
        airPeakMs = Math.Max(airPeakMs, airMs);
        if ((bool)Property(route, "Planning")!) { airPlanningTicks++; airPlanningMs += airMs; }
        if (RouteSearchStats().Nodes > airPlanStats.Nodes) airPlanStats = RouteSearchStats();
        JsonElement sample = MovementRoute();
        if (sample.GetProperty("motion").GetString() is { } chosen)
        {
            if (executedAirModes.Count == 0 || executedAirModes[^1] != chosen)
            {
                executedAirModes.Add(chosen);
                Console.WriteLine($"AIR tick={tick} mode={chosen} feet={actor.Bottom} velocity={actor.velocity} grapples={actor.grapCount}, {sample}");
            }
            if (plannedAirModes == null && sample.GetProperty("plan").GetString() == "complete")
            {
                var queued = (System.Collections.IEnumerable)route.GetType().GetField("remaining", all)!.GetValue(route)!;
                plannedAirModes = queued.Cast<object>().Select(edge => Property(edge, "Motion")!.ToString()!)
                    .Prepend(chosen).ToArray();
            }
        }
        if (airborneResult != "Moving") break;
        if (airHook == null || !airHook.active)
        {
            if (nativeLatch && airHook is { active: false } && actor.grapCount == 0)
            {
                releasedAfterLatch = true;
                resourcesAtRelease = resourcesAtShot == AirResources();
            }
            airHook = Terraria.Main.projectile.FirstOrDefault(p => p.active && p.owner == actor.whoAmI && p.type == ProjectileID.Hook);
            if (airHook != null)
            {
                shotAboveFloor |= actor.Bottom.Y < airStart.Y - 24 && actor.velocity.Y < 0;
                resourcesAtShot = AirResources();
            }
        }
        if (airHook is { active: true } && airHook.ai[0] != 2)
        {
            Call(airHook, "AI_007_GrapplingHooks");
            airHook.position += airHook.velocity;
            nativeLatch |= airHook.ai[0] == 2 && actor.grapCount > 0;
        }
        releasedAfterLatch |= nativeLatch && airHook is { active: false } && actor.grapCount == 0;
        if (actor.grapCount > 0)
        {
            Call(actor, "GrappleMovement");
            Call(actor, "DryCollision", false, false);
            Call(actor, "SlopingCollision", false, false);
        }
        else NativeJumpAndCollision();
    }
    string[] airSequence = ["AirLaunch", "HookAttach", "HookRelease"];
    Check(plannedAirModes != null && plannedAirModes.SkipWhile(m => m == "Walk").SequenceEqual(airSequence),
        $"the unified planner stores an airborne launch, attachment and release as one path ({string.Join(", ", plannedAirModes ?? [])}, {MovementRoute()})");
    Check(airborneResult == "Arrived" && executedAirModes.SkipWhile(m => m == "Walk").SequenceEqual(airSequence) && shotAboveFloor &&
        nativeLatch && releasedAfterLatch && LocalFeetMatch(airGoal),
        $"the planned airborne grapple runs through a real shot, latch, release and landing (result={airborneResult}, " +
        $"modes={string.Join(", ", executedAirModes)}, shot={shotAboveFloor}, latch={nativeLatch}, release={releasedAfterLatch}, feet={actor.Bottom})");
    Check(resourcesAtRelease,
        $"airborne hook transitions preserve live jump and propulsion resources (wait={airPlanningTicks}, " +
        $"search+input={airPlanningMs:F3} ms, Advance peak={airPeakMs:F3} ms, nodes={airPlanStats.Nodes}, work={airPlanStats.Work})");
    Call(demo, "RequestStop");
    Call(route, "Clear");

    // Compare node keys at identical live position and velocity before and after
    // the native process consumes a jump, without running any landing update.
    object AirNode()
    {
        Type routeType = route.GetType();
        Type contactType = routeType.GetNestedType("Contact", all)!;
        Type stateType = routeType.GetNestedType("AirState", all)!;
        object airState = stateType.GetMethod("Observe", all)!.Invoke(null, [actor])!;
        return Activator.CreateInstance(routeType.GetNestedType("Node", all)!, all, null,
            [actor.Bottom, Enum.Parse(contactType, "Air"), airState], null)!;
    }
    PutFeet(airStart - new Vector2(0, 36));
    actor.velocity = new Vector2(0, 1);
    actor.GetJumpState(cloud).Enable();
    Call(actor, "RefreshDoubleJumps");
    actor.GetJumpState(flipperJump).Available = false;
    Call(actor, "JumpMovement");
    object chargedKey = AirNode();
    var capType = route.GetType().GetNestedType("Capabilities", all)!;
    object chargedCapabilities = capType.GetMethod("Read", all)!.Invoke(null,
        [actor, Call(demo, "CurrentMotion", actor)])!;
    actor.controlJump = actor.releaseJump = true;
    Call(actor, "JumpMovement");
    Check(!actor.GetJumpState(cloud).Available && actor.velocity.Y < 0,
        "native JumpMovement consumes the airborne cloud charge");
    // Match the sampling velocity for the key comparison. No movement is simulated here.
    actor.velocity = new Vector2(0, 1);
    object spentKey = AirNode();
    Check(!chargedKey.Equals(spentKey), "the same airborne position and velocity produce distinct charged and spent search states");
    var airEntries = route.GetType().GetMethod("AirEntries", all)!;
    object[] BoostCandidates(object node) => ((System.Collections.IEnumerable)airEntries.Invoke(null,
        [actor, node, chargedCapabilities])!).Cast<object>().Where(step =>
            step != null && Property(step, "Motion")!.ToString() == "AirBoost").ToArray();
    var chargedBoost = BoostCandidates(chargedKey);
    Check(chargedBoost.Length == 1 && (int)Property(Property(chargedBoost[0], "Air")!, "Jumps")! == 0 &&
        BoostCandidates(spentKey).Length == 0,
        "an airborne boost label spends one jump and cannot borrow from the search's initial capability snapshot");
    Call(demo, "RequestStop");
    actor.miscEquips[4].TurnToAir();

    // Start the public follow route with a platform rise. Then keep the owner
    // ahead on the shelf so one terrain route keeps owning movement.
    const int longFloor = 205, longShelf = 199;
    for (int x = 24; x <= 1000; x++)
    {
        ConstructionTile(x, longFloor, TileID.Dirt);
        ConstructionTile(x, longShelf, TileID.Platforms);
    }
    Vector2 longStart = MixedFeet(30, longFloor);
    PlaceForFollow(longStart, MixedFeet(30, longShelf));
    for (int tick = 0; tick < 110 && (actor.Bottom.Y != longShelf * 16 || actor.velocity.Y != 0); tick++)
    {
        Step();
        NativeJumpAndCollision();
    }
    Check(actor.Bottom.Y == longShelf * 16 && actor.velocity.Y == 0,
        "the long public follow fixture reaches its shelf through the ordinary terrain route");
    const int longTicks = 3720;
    bool terrainFollowKept = true;
    float longX = actor.Bottom.X;
    for (int tick = 0; tick < longTicks; tick++)
    {
        owner.position.X = actor.Bottom.X + 82 - owner.width / 2f;
        Step();
        terrainFollowKept &= MovementRoute().GetProperty("status").GetString() == "moving";
        NativeJumpAndCollision();
    }
    Check(terrainFollowKept && actor.Bottom.X - longX > 3000 && actor.Bottom.Y == longShelf * 16,
        $"public terrain follow remains active after {longTicks} ticks with actual travel {actor.Bottom.X - longX:F0} px");
    Order("停止");
    Step();
    Check(!actor.controlLeft && !actor.controlRight && !actor.controlJump,
        "stopping a sustained terrain route clears its actual input");

    Call(route, "Clear");
    ConstructionTile(410, 175, TileID.Dirt);
    PutFeet(MixedFeet(410, 175));
    actor.velocity = Vector2.Zero;
    string? stuck = null;
    int stalledUpdates;
    for (stalledUpdates = 0; stalledUpdates <= 920; stalledUpdates++)
    {
        stuck = AdvanceFixtureRoute(MixedFeet(stalledUpdates % 2 == 0 ? 400 : 421, 163));
        if (stuck != "Moving") break;
    }
    Check(stuck == "Blocked" && (string?)Property(route, "LastFailure") == "route_no_progress" &&
        stalledUpdates == 900 && actor.Bottom == MixedFeet(410, 175),
        $"repeated new search roots without physical travel still end after {stalledUpdates} consecutive updates");

    // Use the public collection order and the installed ItemCheck/toolTime, tile drop and GrabItems paths.
    void ResetHarvest(int tool, int column = 100)
    {
        Order("停止");
        Terraria.Main.tile = (Tilemap)Activator.CreateInstance(typeof(Tilemap), all, null,
            new object[] { (ushort)Terraria.Main.maxTilesX, (ushort)Terraria.Main.maxTilesY }, null)!;
        Terraria.Main.worldSurface = 48;
        Terraria.Main.rockLayer = 90;
        foreach (var enemy in Terraria.Main.npc) enemy.active = false;
        foreach (var projectile in Terraria.Main.projectile) projectile.active = false;
        for (int i = 0; i < Terraria.Main.projectile.Length; i++) Terraria.Main.projectile[i] = new Projectile { whoAmI = i };
    for (int i = 0; i < Terraria.Main.item.Length; i++) Terraria.Main.item[i] = new Item();
        for (int i = 0; i < 58; i++) actor.inventory[i] = new Item();
        actor.inventory[0] = new Item(tool);
        actor.selectedItem = 0;
        actor.itemAnimation = actor.itemTime = actor.reuseDelay = 0;
        Field(actor, "toolTime", 0);
        actor.channel = actor.wet = actor.noBuilding = false;
        actor.releaseUseItem = true;
        actor.pickSpeed = 1;
        actor.releaseJump = true;
        actor.jump = 0;
        actor.gravity = 0.4f;
        actor.velocity = Vector2.Zero;
        PutFeet(MixedFeet(column, 142));
        owner.position = actor.position - new Vector2(48, 0);
        for (int x = column - 12; x <= column + 12; x++) ConstructionTile(x, 142, TileID.Dirt);
    }

    foreach (string hookName in new[] { "HookOnSpawn", "HookOnStack" })
    {
        var hook = itemLoader.GetField(hookName, all)!.GetValue(null)!;
        var perType = (Terraria.ModLoader.GlobalItem[][])hook.GetType().GetField("hookGlobalsByType", all)!.GetValue(hook)!;
        foreach (int type in new[] { ItemID.CobaltOre, ItemID.IronOre, ItemID.BorealWood, ItemID.RichMahogany, ItemID.PalmWood,
            ItemID.Daybloom, ItemID.DaybloomSeeds, ItemID.Mushroom, ItemID.Cactus, ItemID.SandBlock })
            perType[type] = [dropHook];
    }

    (bool Press, bool ToolProjectile, int Attempts) TickHarvest(int count, bool collect = true, bool move = false)
    {
        bool press = false, toolProjectile = false;
        int attempts = 0;
        for (int tick = 0; tick < count; tick++)
        {
            Step();
            press |= actor.controlUseItem;
            if (move) NativeJumpAndCollision();
            Call(actor, "ItemCheck_Inner");
            if (Property(mining, "Result") is "active" or "broken")
            {
                var snapshot = JsonSerializer.SerializeToElement(Call(mining, "Snapshot"));
                attempts = Math.Max(attempts, snapshot.GetProperty("attempts").GetInt32());
            }
            foreach (var projectile in Terraria.Main.projectile)
            {
                if (!projectile.active || projectile.owner != actor.whoAmI) continue;
                toolProjectile |= projectile.type == actor.HeldItem.shoot;
                projectile.Update(projectile.whoAmI);
            }
            Call(mining, "PostUpdatePlayers");
            if (!collect) continue;
            // Keep the item instance, stack, reservation and native transfer intact.
            // This fixture has no full world-item physics, so bring nearby drops into grab range.
            for (int index = 0; index < Terraria.Main.maxItems; index++)
            {
                Item drop = Terraria.Main.item[index];
                if (!drop.active || Vector2.DistanceSquared(drop.Center, actor.Center) >= 100 * 100) continue;
                drop.Center = actor.Center;
                drop.noGrabDelay = 0;
                drop.FindOwner(index);
            }
            Call(actor, "GrabItems", actor.whoAmI);
        }
        return (press, toolProjectile, attempts);
    }

    ResetHarvest(ItemID.CopperPickaxe);
    Terraria.Main.tileSolid[TileID.Cobalt] = true;
    for (int x = 102; x <= 103; x++) ConstructionTile(x, 141, TileID.Cobalt);
    Order($"向右挖2块#{ItemID.CobaltOre}");
    var weak = TickHarvest(45);
    Check(!weak.Press && Has(102, 141, TileID.Cobalt) && Has(103, 141, TileID.Cobalt) && Stock(ItemID.CobaltOre) == 0,
        "the native cobalt pick threshold prevents a copper tool press underground");
    actor.inventory[1] = new Item(ItemID.CobaltDrill);
    Order($"向右挖2块#{ItemID.CobaltOre}");
    var drilled = TickHarvest(210);
    Check(drilled.Press && drilled.ToolProjectile && !Has(102, 141, TileID.Cobalt) && !Has(103, 141, TileID.Cobalt) &&
        Stock(ItemID.CobaltOre) == 2 && Terraria.Main.myPlayer == 255,
        $"the scoped drill shoots natively and mines the underground cobalt vein into real inventory ({drilled})");
    Check(!actor.channel && !Terraria.Main.projectile.Any(p => p.active && p.owner == actor.whoAmI),
        "completing a channel-tool order releases the drill projectile");
    Call(actor, "ItemCheck_Shoot", actor.whoAmI, actor.HeldItem, actor.GetWeaponDamage(actor.HeldItem));
    Check(!Terraria.Main.projectile.Any(p => p.active && p.owner == actor.whoAmI),
        "a drill cannot shoot through the same hook without a matching mining action");

    foreach (var (tool, trunkType, substrate, product, resource) in new[]
    {
        (ItemID.CopperAxe, TileID.Trees, TileID.Grass, ItemID.Wood, "木材"),
        (ItemID.CobaltChainsaw, TileID.Trees, TileID.SnowBlock, ItemID.BorealWood, "雪地木材"),
        (ItemID.Picksaw, TileID.Trees, TileID.JungleGrass, ItemID.RichMahogany, "丛林木材"),
        (ItemID.CopperAxe, TileID.PalmTree, TileID.Sand, ItemID.PalmWood, "棕榈木材")
    })
    {
        ResetHarvest(tool);
        Terraria.Main.tileAxe[trunkType] = true;
        Terraria.Main.tileSolid[substrate] = true;
        ConstructionTile(102, 142, substrate);
        for (int y = 135; y <= 141; y++)
        {
            ConstructionTile(102, y, trunkType);
            Tile harvestTrunk = Terraria.Main.tile[102, y];
            harvestTrunk.TileFrameX = 0;
            harvestTrunk.TileFrameY = (short)(trunkType == TileID.PalmTree ? 0 : 22);
        }
        Order($"收集1个{resource}");
        var felled = TickHarvest(450);
        Check(!Has(102, 141, trunkType) && Stock(product) >= 1 && felled.Press &&
            (tool != ItemID.CobaltChainsaw || felled.ToolProjectile),
            $"native tool {tool} yields the expected trunk resource {product} and actual intake ({felled})");
    }

    ResetHarvest(ItemID.GoldPickaxe);
    Terraria.Main.tileFrameImportant[TileID.MatureHerbs] = Terraria.Main.tileFrameImportant[TileID.ImmatureHerbs] =
        Terraria.Main.tileFrameImportant[TileID.Plants] = true;
    ConstructionTile(101, 141, TileID.ImmatureHerbs);
    ConstructionTile(102, 141, TileID.MatureHerbs);
    Tile mature = Terraria.Main.tile[102, 141];
    mature.TileFrameX = 0;
    Order($"采集1个#{ItemID.Daybloom}");
    TickHarvest(120);
    Check(Has(101, 141, TileID.ImmatureHerbs) && !Has(102, 141, TileID.MatureHerbs) && Stock(ItemID.Daybloom) == 1,
        "mature herb harvest uses its native item drop and leaves the immature plant");
    ConstructionTile(102, 141, TileID.Plants);
    Tile mushroom = Terraria.Main.tile[102, 141];
    mushroom.TileFrameX = 144;
    Order($"采集1个#{ItemID.Mushroom}");
    TickHarvest(120);
    Check(!Has(102, 141, TileID.Plants) && Stock(ItemID.Mushroom) == 1, "the surface mushroom frame gives a native harvest receipt");

    ResetHarvest(ItemID.GoldPickaxe);
    ConstructionTile(103, 139, TileID.Iron);
    foreach (var point in new[] { new Point(102, 139), new Point(104, 139), new Point(103, 138), new Point(103, 140) })
    {
        ConstructionTile(point.X, point.Y, TileID.Stone);
        Tile covering = Terraria.Main.tile[point.X, point.Y];
        covering.WallType = WallID.CaveUnsafe;
    }
    Order($"挖1块#{ItemID.IronOre}");
    TickHarvest(40);
    Check(Has(102, 139, TileID.Stone) && Has(103, 139, TileID.Iron) && Stock(ItemID.StoneBlock) == 0,
        "an ordinary ore order never removes its surrounding cover");
    Check(Goal($"挖1块#{ItemID.IronOre}，允许开路5块", out _) is false, "the explicit cover allowance has an upper bound");
    Tile wireCover = Terraria.Main.tile[102, 139];
    wireCover.RedWire = true;
    Order($"挖1块#{ItemID.IronOre}，允许开路1块");
    TickHarvest(40);
    Check(Has(102, 139, TileID.Stone) && Has(103, 139, TileID.Iron),
        "an explicit cover allowance cannot authorize a wired site");
    wireCover.RedWire = false;
    Order($"挖1块#{ItemID.IronOre}，允许开路1块");
    TickHarvest(220);
    int coversLeft = new[] { new Point(102, 139), new Point(104, 139), new Point(103, 138), new Point(103, 140) }
        .Count(tile => Has(tile.X, tile.Y, TileID.Stone));
    Check(coversLeft == 3 && !Has(103, 139, TileID.Iron) && Stock(ItemID.IronOre) == 1,
        $"an explicit bounded cover edit opens one face and credits only the mined ore (covers left {coversLeft})");

    // Match the original desert test: solid bare dirt caps a three-wide iron vein surrounded by sand.
    ResetHarvest(ItemID.CopperPickaxe);
    Terraria.Main.tileSolid[TileID.Sand] = true;
    for (int x = 101; x <= 105; x++)
    for (int y = 142; y <= 145; y++)
        ConstructionTile(x, y, x is >= 102 and <= 104 && y <= 144 ? TileID.Iron : TileID.Sand);
    for (int x = 102; x <= 104; x++) ConstructionTile(x, 141, TileID.Dirt);
    Order("挖1块铁矿石");
    Check(!TickHarvest(45).Press && Has(102, 141, TileID.Dirt) && Stock(ItemID.IronOre) == 0,
        "ordinary digging leaves the bare surface cap over the desert vein intact");
    Vector2 beforeStandingOnCap = owner.Bottom;
    owner.Bottom = MixedFeet(102, 141);
    Order("挖1块铁矿石，区域 102 141 102 142，允许开路1块");
    Check(!TickHarvest(60).Press && Has(102, 141, TileID.Dirt) && Has(102, 142, TileID.Iron),
        "an opening allowance cannot remove a bare cap supporting the controlling player");
    owner.Bottom = beforeStandingOnCap;
    ConstructionTile(102, 140, TileID.Sand);
    Order("挖1块铁矿石，区域 102 141 102 142，允许开路1块");
    Check(!TickHarvest(60).Press && Has(102, 140, TileID.Sand) && Has(102, 141, TileID.Dirt),
        "a bare cap supporting falling sand is still excluded from the opening allowance");
    Tile supportedSand = Terraria.Main.tile[102, 140];
    supportedSand.HasTile = false;
    Order("挖1块铁矿石，允许开路1块");
    TickHarvest(200, move: true);
    int desertCapsLeft = Enumerable.Range(102, 3).Count(x => Has(x, 141, TileID.Dirt));
    int desertOreLeft = Enumerable.Range(102, 3).Count(x => Has(x, 142, TileID.Iron));
    Check(desertCapsLeft == 2 && desertOreLeft == 2 && Stock(ItemID.IronOre) == 1 &&
        Has(101, 142, TileID.Sand) && Has(105, 142, TileID.Sand),
        $"one explicit opening removes one bare dirt cap and collects iron with the native copper pick ({desertCapsLeft} caps, {Stock(ItemID.IronOre)} ore)");

    ResetHarvest(ItemID.CopperAxe);
    Terraria.Main.tileAxe[TileID.Cactus] = true;
    Terraria.Main.tileSolid[TileID.Sand] = true;
    ConstructionTile(102, 142, TileID.Sand);
    ConstructionTile(102, 141, TileID.Cactus);
    ConstructionTile(102, 140, TileID.Cactus);
    Tile protectedStem = Terraria.Main.tile[102, 140];
    protectedStem.BlueWire = true;
    Order($"采集1个#{ItemID.Cactus}");
    Check(!TickHarvest(40).Press && Has(102, 141, TileID.Cactus),
        "a protected upper cactus segment prevents cutting its base");
    protectedStem.BlueWire = false;
    Order($"采集1个#{ItemID.Cactus}");
    TickHarvest(180);
    Check(!Has(102, 141, TileID.Cactus) && Stock(ItemID.Cactus) >= 1,
        "the native axe harvests a desert cactus rooted on sand");

    ResetHarvest(ItemID.GoldPickaxe);
    ConstructionTile(99, 141, TileID.Iron);
    ConstructionTile(103, 141, TileID.Iron);
    Check(Goal($"挖1块#{ItemID.IronOre}，区域 103 141 101 141", out _) is false,
        "a reversed rectangular mining selection is rejected");
    Order($"挖1块#{ItemID.IronOre}，区域 103 141 103 141");
    TickHarvest(150);
    Check(Has(99, 141, TileID.Iron) && !Has(103, 141, TileID.Iron) && Stock(ItemID.IronOre) == 1,
        "a bounded rectangle leaves a closer matching ore outside the authorized cell");

    ResetHarvest(ItemID.CobaltDrill);
    ConstructionTile(102, 141, TileID.Cobalt);
    Order($"挖1块#{ItemID.CobaltOre}");
    TickHarvest(1);
    Check(Has(102, 141, TileID.Cobalt) && actor.channel, "starting the drill applies only the first native hit");
    Order("停止");
    TickHarvest(60);
    Check(Has(102, 141, TileID.Cobalt) && !actor.channel && !actor.controlUseItem && Stock(ItemID.CobaltOre) == 0,
        "stopping an in-progress drill does not apply its next native hit");

    ResetHarvest(ItemID.GoldPickaxe);
    ConstructionTile(104, 141, TileID.Dirt);
    ConstructionTile(108, 141, TileID.Iron);
    float beforeApproach = actor.Center.X;
    Order($"挖1块#{ItemID.IronOre}");
    TickHarvest(250, move: true);
    Check(actor.Center.X > beforeApproach + 40 && !Has(108, 141, TileID.Iron) && Stock(ItemID.IronOre) == 1,
        $"native movement takes the shared terrain route past a step to mine and collect ore ({actor.Center.X - beforeApproach:F0}px, {Call(tasks, "DescribeActivity")})");

    ResetHarvest(ItemID.GoldPickaxe);
    ConstructionTile(102, 141, TileID.Iron);
    Order($"挖1块#{ItemID.IronOre}");
    var capturePose = probe.GetType().GetMethod("CapturePose", all)!;
    object? ToolSwing() => Property(capturePose.Invoke(null, [actor, actor.HeldItem])!, "Swing");
    bool sawMiningPose = false;
    for (int tick = 0; tick < 150 && Has(102, 141, TileID.Iron); tick++)
    {
        TickHarvest(1);
        sawMiningPose |= ToolSwing() != null;
    }
    Check(sawMiningPose && !Has(102, 141, TileID.Iron) && Stock(ItemID.IronOre) == 1 &&
        (int)Property(mining, "Ticks")! == 0 && !actor.controlUseItem && actor.itemAnimation > 0,
        "the last native pick hit releases mining input before its original animation ends");
    Check(ToolSwing() != null,
        $"the server keeps publishing the last pick swing during its native animation tail (remaining={actor.itemAnimation})");
    Check(Property(capturePose.Invoke(null, [actor, new Item(ItemID.GoldPickaxe)])!, "Swing") == null,
        "the mining animation tail belongs to the original held pickaxe instance");
    byte[] HarvestDisplayPacket()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        Call(probe, "WriteState", writer);
        return stream.ToArray();
    }
    byte[] finalSwingPacket = HarvestDisplayPacket();
    TickHarvest(60);
    Check(actor.itemAnimation == 0 && ToolSwing() == null && Stock(ItemID.IronOre) == 1,
        "the native pick animation reaches idle and its display pose expires without another hit");
    byte[] idlePickPacket = HarvestDisplayPacket();
    var miningReplica = New("MultiplayerProbe");
    void ReceivePickPacket(byte[] packet)
    {
        using var reader = new BinaryReader(new MemoryStream(packet));
        Call(miningReplica, "Receive", reader, 256);
    }
    uint beforeMirrorTick = Terraria.Main.GameUpdateCount;
    Terraria.Main.player[actor.whoAmI] = new Player { whoAmI = actor.whoAmI };
    Terraria.Main.netMode = NetmodeID.MultiplayerClient;
    Terraria.Main.myPlayer = owner.whoAmI;
    try
    {
        ReceivePickPacket(finalSwingPacket);
        Player mirror = Terraria.Main.player[actor.whoAmI];
        Check(mirror.itemAnimation > 0 && !mirror.controlUseItem && mirror.itemLocation != mirror.Center,
            "the final pick pose reaches the client without creating a use input");
        gameTick.SetValue(null, beforeMirrorTick + (uint)mirror.itemAnimation);
        Call(miningReplica, "ApplyMirrorAnimation");
        Check(mirror.itemAnimation == 0 && mirror.itemTime == 0 && mirror.itemRotation == 0 && mirror.itemLocation == mirror.Center,
            "the last snapshot's pick hand pose clears on expiry even before the next idle snapshot");
        ReceivePickPacket(idlePickPacket);
        Check(mirror.itemAnimation == 0 && mirror.itemLocation == mirror.Center && !mirror.controlUseItem,
            "the idle pick snapshot keeps the mirror at rest without issuing a tool press");
    }
    finally
    {
        Call(miningReplica, "ClearMirror");
        gameTick.SetValue(null, beforeMirrorTick);
        Terraria.Main.player[actor.whoAmI] = actor;
        Terraria.Main.netMode = NetmodeID.Server;
        Terraria.Main.myPlayer = 255;
    }

    foreach (var (tileType, product) in new[]
    {
        (TileID.Dirt, ItemID.DirtBlock), (TileID.Stone, ItemID.StoneBlock), (TileID.Sand, ItemID.SandBlock)
    })
    {
        ResetHarvest(ItemID.GoldPickaxe);
        Terraria.Main.tileSolid[tileType] = true;
        ConstructionTile(102, 141, tileType);
        Order($"挖1块#{product}，区域 102 141 102 141");
        TickHarvest(120);
        Check(!Has(102, 141, tileType) && Stock(product) == 1,
            $"native break and pickup confirm the ordinary terrain drop {product}");
    }

    ResetHarvest(ItemID.BugNet);
    foreach (string hookName in new[] { "HookOnSpawn", "HookOnStack" })
    {
        var hook = itemLoader.GetField(hookName, all)!.GetValue(null)!;
        var perType = (Terraria.ModLoader.GlobalItem[][])hook.GetType().GetField("hookGlobalsByType", all)!.GetValue(hook)!;
        perType[ItemID.Bunny] = [dropHook];
    }
    NPC SpawnFixtureBunny(int slot, float dx, int type = NPCID.Bunny)
    {
        var bunny = new NPC { whoAmI = slot };
        bunny.SetDefaults(type);
        bunny.active = true;
        bunny.Bottom = actor.Bottom + new Vector2(dx, 0);
        var probe = (Terraria.ModLoader.GlobalNPC)New("CombatHitProbe");
        typeof(Terraria.ModLoader.GlobalType<Terraria.ModLoader.GlobalNPC>).GetProperty("PerEntityIndex", all)!
            .SetValue(probe, (short)0);
        Field(bunny, "_globals", new[] { probe });
        Call(probe, "OnSpawn", bunny, null);
        return Terraria.Main.npc[slot] = bunny;
    }
    NPC rabbit = SpawnFixtureBunny(31, 14), otherRabbit = SpawnFixtureBunny(32, 19);
    Order("捕捉兔子");
    TickHarvest(90);
    Check(!rabbit.active && otherRabbit.active && Stock(ItemID.Bunny) == 1 &&
        ((string)Call(tasks, "DescribeActivity")!).Contains("已捕捉并入包"),
        $"the native bug net catches only the bound NPC and confirms the real catch item ({Call(tasks, "DescribeActivity")})");
    actor.itemAnimation = actor.itemTime = 0;
    Order("捕捉兔子");
    Step();
    Order("停止");
    TickHarvest(35);
    Check(!actor.controlUseItem && otherRabbit.active && Stock(ItemID.Bunny) == 1,
        "stopping a capture cancels the net input and cannot catch another creature");

    ResetHarvest(ItemID.BugNet);
    for (int x = 113; x <= 122; x++) ConstructionTile(x, 142, TileID.Dirt);
    NPC visibleRabbit = SpawnFixtureBunny(31, 248);
    NPC fartherRabbit = SpawnFixtureBunny(32, 270);
    Check(Goal("捕捉兔子", out string visibleBunnyReply) is true,
        $"the public capture order can select a normal bunny at the captured scene's gap ({visibleBunnyReply})");
    TickHarvest(320, move: true);
    Check(!visibleRabbit.active && fartherRabbit.active && Stock(ItemID.Bunny) == 1,
        "the native route and bug net catch just the selected bunny starting about sixteen tiles away");

    ResetHarvest(ItemID.BugNet);
    NPC distantRabbit = SpawnFixtureBunny(31, 400);
    Check(Goal("捕捉兔兔", out string distantReply) is false && distantReply.Contains("24 格") && distantRabbit.active,
        "capture reports the AI-centered search boundary without pursuing farther creatures");
    distantRabbit.active = false;
    NPC statueRabbit = SpawnFixtureBunny(31, 14);
    statueRabbit.SpawnedFromStatue = true;
    Check(Goal("捕捉兔子", out string statueReply) is false && statueReply.Contains("雕像") && statueRabbit.active,
        "the public order explains the original statue restriction without swinging the net");
    NPC townRabbit = SpawnFixtureBunny(32, 14, NPCID.TownBunny);
    Check(Goal($"捕捉#{NPCID.TownBunny}", out string townReply) is false && townReply.Contains("不支持") && townRabbit.active,
        "a town bunny with no native catch item cannot be captured even by exact type");
    NPC goldRabbit = SpawnFixtureBunny(33, 12, NPCID.GoldBunny);
    NPC costumedRabbit = SpawnFixtureBunny(34, 19, NPCID.BunnyXmas);
    Check(costumedRabbit.catchItem == ItemID.Bunny && goldRabbit.catchItem == ItemID.GoldBunny,
        "native defaults distinguish a costumed ordinary bunny from a gold bunny");
    Order("捕捉兔兔");
    TickHarvest(100);
    Check(!costumedRabbit.active && statueRabbit.active && goldRabbit.active && townRabbit.active && Stock(ItemID.Bunny) == 1,
        "the Chinese rabbit alias catches the native costume variant without substituting a gold, town or statue bunny");

    ResetHarvest(ItemID.GoldPickaxe);
    actor.inventory[1] = new Item(ItemID.WoodWall, 30);
    for (int x = 113; x <= 138; x++) ConstructionTile(x, 142, TileID.Dirt);
    Order("批量施工 102 141 30 1 铺满木墙");
    for (int tick = 0; tick < 2400 && Property(tasks, "CurrentGoalId") != null; tick++)
    {
        Step();
        NativeJumpAndCollision();
    }
    Check(Enumerable.Range(102, 30).All(x => Terraria.Main.tile[x, 141].WallType == WallID.Wood) &&
        actor.inventory[1].IsAir && actor.Center.X > 124 * 16,
        $"batch crosses initial construction window via native motion ({actor.Center.X / 16}, {Call(tasks, "DescribeActivity")})");

    ResetHarvest(ItemID.GoldPickaxe);
    const int bridgeRow = 136, bridgeStart = 106, bridgeWidth = 7;
    ContentSamples.ItemsByType.TryAdd(ItemID.WoodPlatform, new Item(ItemID.WoodPlatform));
    for (int x = 99; x < bridgeStart; x++) ConstructionTile(x, bridgeRow, TileID.WoodBlock);
    for (int y = bridgeRow + 1; y < 142; y++) ConstructionTile(bridgeStart - 1, y, TileID.WoodBlock);
    actor.Bottom = MixedFeet(104, bridgeRow);
    Check(TileObject.CanPlace(bridgeStart, bridgeRow, TileID.Platforms, 0, 1, out _) &&
        WorldGen.PlaceObject(bridgeStart, bridgeRow, TileID.Platforms, mute: true) &&
        WorldGen.PlaceObject(bridgeStart + 1, bridgeRow, TileID.Platforms, mute: true),
        "vanilla permits a seven-cell bridge beside the roof and preserves the two initial wooden platforms");
    actor.inventory[1] = new Item(ItemID.WoodPlatform, 5);
    Check(Goal($"批量施工 {bridgeStart} {bridgeRow} {bridgeWidth} 1 搭桥", out _) is true,
        "the canonical single-row roof bridge is accepted with only the five missing platforms");
    Order("停止施工");
    const string floatingBridge = "批量施工 112 136 1 1 搭桥";
    Order(floatingBridge);
    CompleteConstruction(floatingBridge, "failed");
    Check(Stock(ItemID.WoodPlatform) == 5 && !Has(112, 136, TileID.Platforms) &&
        ((string)Call(tasks, "DescribeActivity")!).Contains("平台需要邻近"),
        "a lone platform without a neighbor or background wall does not spend stock");
    string WandBridgeOrder(string instruction, int height)
    {
        object?[] corners = [new Point(bridgeStart, bridgeRow), new Point(bridgeStart + bridgeWidth - 1, bridgeRow + height - 1), null];
        object?[] action = [instruction, null];
        if (areaType.GetMethod("TryFromCorners", all)!.Invoke(null, corners) is not true ||
            areaType.GetMethod("TryReadSelectionAction", all)!.Invoke(null, action) is not true)
            throw new InvalidOperationException($"the wand did not recognize {instruction}");
        return (string)areaType.GetMethod("SelectionCommand", all)!.Invoke(null, [corners[2], action[1]])!;
    }
    string bridgeOrder = WandBridgeOrder("在选区搭平台", 1);
    Check(bridgeOrder == $"批量施工 {bridgeStart} {bridgeRow} {bridgeWidth} 1 搭平台" &&
        WandBridgeOrder("在选区里搭平台", 1) == bridgeOrder &&
        Goal(WandBridgeOrder("在选区内搭平台桥", 2), out string tallBridgeReply) is false && tallBridgeReply.Contains("单行"),
        "the wand preserves the one-row selection and routes bridge aliases to the same height check");
    Check(Goal(bridgeOrder, out string bridgeReply) is true,
        $"the natural platform-bridge wording reaches the same batch plan ({bridgeReply})");
    int BridgePlatforms() => Enumerable.Range(bridgeStart, bridgeWidth).Count(x => Has(x, bridgeRow, TileID.Platforms));
    void StepBridge()
    {
        Step();
        NativeJumpAndCollision();
    }
    for (int tick = 0; tick < 480 && BridgePlatforms() < 4 && Property(tasks, "CurrentGoalId") != null; tick++) StepBridge();
    Check(BridgePlatforms() == 4 && Stock(ItemID.WoodPlatform) == 3 &&
        Enumerable.Range(bridgeStart, 4).All(x => Has(x, bridgeRow, TileID.Platforms)) && Property(tasks, "CurrentGoalId") != null,
        $"the native bridge extends from the roof before stopping ({Call(tasks, "DescribeActivity")})");
    bool pendingBridgeSwing = false;
    for (int tick = 0; tick < 125 && BridgePlatforms() == 4; tick++)
    {
        StepBridge();
        if (((ValueTuple<int, int>)Property(tasks, "ConstructionAnimation")!).Item1 > 0)
        {
            pendingBridgeSwing = true;
            break;
        }
    }
    Check(pendingBridgeSwing && BridgePlatforms() == 4, "the next uncommitted platform swing is visible before stopping");
    Order("停止施工");
    for (int tick = 0; tick < 60; tick++) StepBridge();
    Check(BridgePlatforms() == 4 && Stock(ItemID.WoodPlatform) == 3 && BuildStatus() == "cancelled" &&
        Construction().GetProperty("used").GetInt32() == 2,
        "stopping a bridge keeps the two new edits and does not spend another platform");
    Order(bridgeOrder);
    for (int tick = 0; tick < 560 && Property(tasks, "CurrentGoalId") != null; tick++) StepBridge();
    Check(BridgePlatforms() == bridgeWidth && Stock(ItemID.WoodPlatform) == 0 && BuildStatus() == "succeeded" &&
        Construction().GetProperty("used").GetInt32() == 3 && Construction().GetProperty("changed").GetInt32() == 3,
        $"reissuing the roof bridge lays only the three remaining platforms ({Call(tasks, "DescribeActivity")})");

    typeof(Terraria.Main).GetMethod("Initialize_TileAndNPCData1_Part2", all)!.Invoke(null, null);
    Item fairyBell = actor.inventory[9] = new Item(ItemID.FairyBell);
    Check(fairyBell.buffType == BuffID.FairyBlue && Terraria.Main.lightPet[fairyBell.buffType],
        "the installed Fairy Bell has the native light-pet slot and blue-family buff");
    Order("gear equip 9");
    Check(ReferenceEquals(actor.miscEquips[1], fairyBell) && actor.hideMisc[1],
        "the public equipment command moves the original Fairy Bell to the light-pet slot");
    Check(Goal("召唤照明宠物", out string summonFairyReply) is true,
        $"the equipped Fairy Bell is accepted by the public summon command ({summonFairyReply})");

    (int Buff, int Projectile)[] fairyColors = [(BuffID.FairyBlue, ProjectileID.BlueFairy),
        (BuffID.FairyRed, ProjectileID.PinkFairy), (BuffID.FairyGreen, ProjectileID.GreenFairy)];
    var survivalEquipment = asm.GetType("TerrariaPlayerAgent.Common.SurvivalEquipment")!;
    var updatePets = survivalEquipment.GetMethod("UpdatePets", all)!;
    bool IsOwnedFairy(Projectile p) =>
        p.active && p.owner == actor.whoAmI && fairyColors.Any(color => color.Projectile == p.type);
    var syncedFairies = new HashSet<int>();
    On_NetMessage.hook_SendData captureFairySync = (next, type, remote, ignore, message, number, n2, n3, n4, n5, n6, n7) =>
    {
        if (type == MessageID.SyncProjectile && IsOwnedFairy(Terraria.Main.projectile[number]))
            syncedFairies.Add(Terraria.Main.projectile[number].type);
        next(type, remote, ignore, message, number, n2, n3, n4, n5, n6, n7);
    };
    On_NetMessage.SendData += captureFairySync;
    try
    {
        var observedFairyColors = new HashSet<int>();
        for (int variant = 0; variant < fairyColors.Length; variant++)
        {
            if (variant > 0) Order("召唤照明宠物");
            int seed = Enumerable.Range(0, 32).First(i => new Terraria.Utilities.UnifiedRandom(i).Next(3) == variant);
            Terraria.Main.rand = new Terraria.Utilities.UnifiedRandom(seed);
            actor.position = new Vector2(110 * 16, 110 * 16 - actor.height);
            actor.velocity = Vector2.Zero;
            updatePets.Invoke(null, [actor]);
            actor.UpdateBuffs(actor.whoAmI);
            int activeBuff = fairyColors.Single(color => actor.HasBuff(color.Buff)).Buff;
            Projectile fairy = Terraria.Main.projectile.Single(IsOwnedFairy);
            Call(tasks, "ObserveEquipmentUpdate", actor);
            var acknowledgement = tasks.GetType().GetField("equipmentCheck", all)!.GetValue(tasks)!;
            Check(fairy.type == fairyColors.Single(color => color.Buff == activeBuff).Projectile &&
                syncedFairies.Contains(fairy.type) && (bool)Property(acknowledgement, "Confirmed")!,
                $"native Fairy Bell color {activeBuff} spawns one matching projectile under the AI slot and broadcasts it");
            observedFairyColors.Add(activeBuff);

            Vector2 previousFairy = fairy.Center;
            actor.position.X += 112;
            float initialGap = Vector2.Distance(actor.Center, fairy.Center);
            for (int tick = 0; tick < 65 && fairy.active; tick++) fairy.Update(fairy.whoAmI);
            Check(fairy.active && fairy.Center.X > previousFairy.X + 40 &&
                Vector2.Distance(actor.Center, fairy.Center) < initialGap,
                $"native Fairy Bell projectile {fairy.type} follows the authority after the AI moves");

            using var state = new MemoryStream();
            using var stateWriter = new BinaryWriter(state);
            Call(probe, "WriteState", stateWriter);
            state.Position = 0;
            using var stateReader = new BinaryReader(state);
            var fairyReplica = New("MultiplayerProbe");
            var lightField = typeof(Lighting).GetField("_activeEngine", all)!;
            object? previousLighting = lightField.GetValue(null);
            try
            {
                Terraria.Main.netMode = NetmodeID.MultiplayerClient;
                Terraria.Main.myPlayer = owner.whoAmI;
                Call(fairyReplica, "Receive", stateReader, 256);
                Player fairyMirror = Terraria.Main.player[actor.whoAmI];
                Call(fairyReplica, "ApplyDisplay", (double)probe.GetType().GetProperty("Now", all)!.GetValue(null)!);
                fairyMirror.UpdateBuffs(fairyMirror.whoAmI);
                Check(fairyColors.Count(color => fairyMirror.HasBuff(color.Buff)) == 1 && fairyMirror.HasBuff(activeBuff),
                    $"state packet mirrors only the active Fairy Bell color {activeBuff}");

                var lighting = new Terraria.Graphics.Light.LightingEngine();
                lightField.SetValue(null, lighting);
                fairy.Update(fairy.whoAmI);
                var lights = (System.Collections.IEnumerable)lighting.GetType().GetField("_perFrameLights", all)!.GetValue(lighting)!;
                object lamp = lights.Cast<object>().First();
                Point tile = (Point)lamp.GetType().GetField("Position", all)!.GetValue(lamp)!;
                Vector3 rgb = (Vector3)lamp.GetType().GetField("Color", all)!.GetValue(lamp)!;
                var map = (Terraria.Graphics.Light.LightMap)lighting.GetType().GetField("_workingLightMap", all)!.GetValue(lighting)!;
                map.SetSize(17, 17);
                map.LightDecayThroughAir = 0.9f;
                Field(lighting, "_workingProcessedArea", new Rectangle(tile.X - 8, tile.Y - 8, 17, 17));
                Call(lighting, "ApplyPerFrameLights");
                map.Blur();
                Check(rgb.LengthSquared() > 0 && Vector2.Distance(tile.ToWorldCoordinates(), fairy.Center) < 32 &&
                    map[8, 8].LengthSquared() > 0 && map[9, 8].LengthSquared() > 0,
                    $"native client lighting receives Fairy Bell projectile {fairy.type} and lights a neighboring tile ({rgb})");
            }
            finally
            {
                Call(fairyReplica, "ClearMirror");
                lightField.SetValue(null, previousLighting);
                Terraria.Main.netMode = NetmodeID.Server;
                Terraria.Main.myPlayer = 255;
            }

            Order("解除照明宠物");
            actor.ResetEffects();
            actor.UpdateBuffs(actor.whoAmI);
            for (int tick = 0; tick < 15 && fairy.active; tick++) fairy.Update(fairy.whoAmI);
            Call(tasks, "ObserveEquipmentUpdate", actor);
            Check(fairyColors.All(color => !actor.HasBuff(color.Buff)) && !Terraria.Main.projectile.Any(IsOwnedFairy) &&
                actor.hideMisc[1], $"dismiss clears Fairy Bell color {activeBuff} and lets the native projectile expire");
        }
        Check(observedFairyColors.Count == fairyColors.Length, "the native Fairy Bell exercised all three colors");
        Order("卸下照明宠物");
        Check(actor.miscEquips[1].IsAir && actor.inventory.Count(item => ReferenceEquals(item, fairyBell)) == 1,
            "unequip returns the same Fairy Bell without another fairy");
    }
    finally { On_NetMessage.SendData -= captureFairySync; }

    // --- Batch 15: 14.1P chat-preservation fix + 15A NPC/Shop + 15B Containers + 15C Native Teleports ---
    {
        // Restore built-in host stub for Batch 15 checks.
        Field(builtIn, "core", fixtureCore);
        Check((bool)Call(lease, "Renew", host, Environment.TickCount64)!, "batch 15 host lease active");
        var b15SelectionType = asm.GetType("TerrariaPlayerAgent.Common.IntentSelection")!;
        var b15EmptySel = Activator.CreateInstance(b15SelectionType)!;
        string Speak15(string message, string token = "") =>
            (string)Call(tasks, "RouteCompanionMessage", 0, message, actor, b15EmptySel, token)!;
        object? Pending15() => tasks.GetType().GetField("pendingModel", all)!.GetValue(tasks);
        string? PendingId15() => Pending15() is { } p ? (string)Property(Property(p, "goal")!, "id")! : null;

        // Clear any leftover world state and build a clean flat ground row at y=60.
        Order("停止");
        for (int i = 0; i < Terraria.Main.maxNPCs; i++) Terraria.Main.npc[i] = new NPC { whoAmI = i };
        for (int i = 0; i < Terraria.Main.maxItems; i++) Terraria.Main.item[i] = new Item();
        Array.Fill(Terraria.Main.chest, null!);
        for (int x = 15; x < 95; x++)
        {
            for (int y = 40; y < 65; y++)
            {
                var tile = Terraria.Main.tile[x, y];
                tile.ClearEverything();
                if (y >= 60) { tile.HasTile = true; tile.TileType = TileID.Dirt; }
            }
        }
        Terraria.Main.tileSolid[TileID.Dirt] = true;
        Terraria.Main.tileSolid[TileID.Stone] = true;
        Terraria.Main.tileSolid[TileID.Sand] = true;
        Terraria.Main.tileSolid[TileID.Ash] = true;
        actor.dead = false; actor.statLife = actor.statLifeMax2 = 100;
        owner.dead = false; owner.statLife = owner.statLifeMax2 = 100;
        actor.position = new Vector2(40 * 16, 60 * 16 - actor.height);
        actor.velocity = Vector2.Zero;
        owner.position = new Vector2(42 * 16, 60 * 16 - owner.height);
        owner.velocity = Vector2.Zero;
        for (int i = 0; i < 58; i++) actor.inventory[i] = new Item();

        // 1) 14.1P residual bugfix: ordinary chat and read-only queries must NOT clear pending confirmation/clarification.
        void PutTestChest15(int slot, int cx, int cy, string name)
        {
            var chest = new Chest { x = cx, y = cy, name = name };
            for (int k = 0; k < chest.item.Length; k++) chest.item[k] = new Item();
            Terraria.Main.chest[slot] = chest;
            for (int dx = 0; dx < 2; dx++)
                for (int dy = 0; dy < 2; dy++)
                {
                    var ct = Terraria.Main.tile[cx + dx, cy + dy];
                    ct.HasTile = true; ct.TileType = TileID.Containers;
                    ct.TileFrameX = (short)(dx * 18); ct.TileFrameY = (short)(dy * 18);
                }
        }
        PutTestChest15(0, 38, 58, "左箱");
        Terraria.Main.chest[0].item[0] = new Item(ItemID.Wood) { stack = 15 };
        PutTestChest15(1, 44, 58, "右箱");
        Terraria.Main.chest[1].item[0] = new Item(ItemID.IronBar) { stack = 20 };

        // Offline model: unrecognized chat preserves pending confirmation.
        Field(builtIn, "core", null);
        Check(Speak15("整理一下仓库").Contains("回复「确认」"), "14.1P fix setup: offline warehouse confirmation created");
        string keepTokenOffline = PendingId15()!;
        string offlineChatReply = Speak15("今天这片草原风景真不错啊");
        Check(offlineChatReply.Contains("仍保留") && PendingId15() == keepTokenOffline,
            "14.1P fix: unrecognized chat while model offline preserves pending confirmation");
        Check(Speak15("你还剩多少血？").Contains("生命") && PendingId15() == keepTokenOffline,
            "14.1P fix: health query preserves pending confirmation");
        Check(Speak15("确认", keepTokenOffline).Contains("已接收"),
            "14.1P fix: preserved confirmation still executes after offline chat and status query");
        Order("停止");

        // Online model: unrecognized chat classified as 'chat' or 'no_action' restores pending confirmation.
        Field(builtIn, "core", fixtureCore);
        Check(Speak15("整理一下仓库").Contains("回复「确认」"), "14.1P fix setup: online warehouse confirmation created");
        string keepTokenOnline = PendingId15()!;
        Check(Speak15("刚才那只史莱姆蹦得真高").Contains("核对"), "14.1P fix: online unrecognized chat enters model classification");
        var chatIntent = ClaimIntent();
        Check(Accepted(IntentResult(chatIntent, "chat")) && PendingId15() == keepTokenOnline,
            "14.1P fix: model 'chat' classification restores pending confirmation without loss");
        Check(Speak15("嗯哼好像天要黑了").Contains("核对"), "14.1P fix: second unrecognized chat enters classification");
        var noActionIntent = ClaimIntent();
        Check(Accepted(IntentResult(noActionIntent, "no_action")) && PendingId15() == keepTokenOnline,
            "14.1P fix: model 'no_action' classification restores pending confirmation");
        Check(Speak15("确认", keepTokenOnline).Contains("已接收"),
            "14.1P fix: restored confirmation token executes cleanly");
        Order("停止");

        // Expired pending confirmation must NOT be resurrected when chat returns.
        Check(Speak15("整理一下仓库").Contains("回复「确认」"), "14.1P fix setup: expirable confirmation created");
        var expPending = Pending15()!;
        var expGoal = Property(expPending, "goal")!;
        Check(Speak15("随便聊聊今天天气").Contains("核对"), "14.1P fix: chat enters classification while confirmation pending");
        expGoal.GetType().GetProperty("Deadline", all)!.SetValue(expGoal, Environment.TickCount64 - 1);
        var expChatIntent = ClaimIntent();
        Check(Accepted(IntentResult(expChatIntent, "chat")) && Pending15() == null,
            "14.1P fix: expired confirmation is never resurrected after chat classification");
        Order("停止");

        // 2) 15A: Native NPC discovery, talk, shop browse, buy, sell & failure boundaries.
        Terraria.GameContent.UI.CustomCurrencyManager.Initialize();
        for (int id = 0; id < ItemID.Count; id++)
            if (!ContentSamples.ItemsByType.ContainsKey(id))
                ContentSamples.ItemsByType[id] = new Item(id);
        if (!Terraria.ModLoader.NPCShopDatabase.AllShops.Any())
        {
            typeof(Terraria.ModLoader.NPCShopDatabase).GetMethod("Initialize", all)!.Invoke(null, null);
            typeof(Terraria.ModLoader.NPCShopDatabase).GetMethod("FinishSetup", all)!.Invoke(null, null);
        }
        Terraria.Main.ShopHelper ??= new Terraria.GameContent.ShopHelper();
        Call(Terraria.Main.ShopHelper, "ReinitializePersonalityDatabase");
        Terraria.Main.BestiaryTracker ??= new Terraria.GameContent.Bestiary.BestiaryUnlocksTracker();

        // Spawn Merchant at x=49 (outside immediate reach so AI walks via TerrainRoute), Nurse at x=36, Travelling Merchant at x=42.
        NPC merchant = Terraria.Main.npc[10] = new NPC { whoAmI = 10 };
        merchant.SetDefaults(NPCID.Merchant);
        merchant.active = true; merchant.friendly = true; merchant.townNPC = true; merchant.life = merchant.lifeMax = 250;
        merchant.GivenName = "阿尔弗雷德";
        merchant.position = new Vector2(49 * 16, 60 * 16 - merchant.height);

        NPC nurse = Terraria.Main.npc[11] = new NPC { whoAmI = 11 };
        nurse.SetDefaults(NPCID.Nurse);
        nurse.active = true; nurse.friendly = true; nurse.townNPC = true; nurse.life = nurse.lifeMax = 250;
        nurse.GivenName = "汉娜";
        nurse.position = new Vector2(38 * 16, 60 * 16 - nurse.height);

        NPC traveler = Terraria.Main.npc[12] = new NPC { whoAmI = 12 };
        traveler.SetDefaults(NPCID.TravellingMerchant);
        traveler.active = true; traveler.friendly = true; traveler.townNPC = true; traveler.life = traveler.lifeMax = 250;
        traveler.GivenName = "旅行者";
        traveler.position = new Vector2(41 * 16, 60 * 16 - traveler.height);
        Array.Clear(Terraria.Main.travelShop);
        Terraria.Main.travelShop[0] = ItemID.Stopwatch;
        Terraria.Main.travelShop[1] = ItemID.DynastyWood;

        // Also register a third-party style custom shop for Guide? Better: register a custom NPCShop on a modded-like unused NPC type or test Tavernkeep special currency.
        NPC bartender = Terraria.Main.npc[13] = new NPC { whoAmI = 13 };
        bartender.SetDefaults(NPCID.DD2Bartender);
        bartender.active = true; bartender.friendly = true; bartender.townNPC = true; bartender.life = bartender.lifeMax = 250;
        bartender.position = new Vector2(42 * 16, 60 * 16 - bartender.height);

        // Read-only NPC discovery does not clear pending confirmation.
        Check(Speak15("整理一下仓库").Contains("回复「确认」"), "15A setup: confirmation pending before NPC query");
        string tokenBeforeNpcRead = PendingId15()!;
        string nearbyNpcsReply = Speak15("附近有哪些NPC？");
        Check(nearbyNpcsReply.Contains("阿尔弗雷德") && nearbyNpcsReply.Contains("汉娜") &&
            PendingId15() == tokenBeforeNpcRead,
            "15A: read-only nearby NPC discovery lists friendly NPCs without clearing pending confirmation");
        Order("停止");

        // Travelling Merchant shop query uses real Main.travelShop stock.
        string travelShopReply = Speak15("看看旅商今天卖什么");
        Check(travelShopReply.Contains(Lang.GetItemNameValue(ItemID.Stopwatch)) &&
            travelShopReply.Contains(Lang.GetItemNameValue(ItemID.DynastyWood)),
            "15A: Travelling Merchant browse reads real native Main.travelShop stock and prices");

        // Nurse has no shop -> rejected for buy, allowed for talk.
        Check(Goal("去护士那里买5个火把", out string nurseBuyErr) is false && nurseBuyErr.Contains("不提供商店"),
            "15A: buying from a non-shop NPC (Nurse) is cleanly refused");
        Check(Goal("跟护士对话", out string nurseChat) is true && nurseChat.Contains("汉娜"),
            "15A: talking to a friendly NPC in reach returns native dialogue");

        // Special currency item (Tavernkeep's Defender Medals item) is refused clearly.
        Check(Goal($"去酒馆老板那里买1个#{ItemID.DD2FlameburstTowerT1Popper}", out _) is true,
            "15A: Tavernkeep special-currency order accepted for reach check");
        for (int t = 0; t < 15 && Property(tasks, "CurrentGoalId") != null; t++) Step();
        string tavernResult = (string?)tasks.GetType().GetField("lastResult", all)!.GetValue(tasks) ?? "";
        Check(tavernResult.Contains("特殊货币"),
            $"15A: special-currency shop item is cleanly refused with reason (got={tavernResult})");

        // Give AI 2 Silver Coins (200 copper) and buy 20 Torches (vanilla 50 copper each -> 1000 copper -> insufficient!).
        actor.inventory[50] = new Item(ItemID.SilverCoin) { stack = 2 };
        Check(Goal("去商人那里买20个火把", out _) is true, "15A: distant merchant buy order accepted");
        for (int t = 0; t < 240 && Property(tasks, "CurrentGoalId") != null; t++)
        {
            Call(demo, "PreUpdatePlayers");
            actor.position += actor.velocity;
            if (actor.controlRight) actor.position.X += 3f;
            if (actor.controlLeft) actor.position.X -= 3f;
            Step();
        }
        int torchesAfterLowFunds = actor.inventory.Take(50).Where(i => i.type == ItemID.Torch).Sum(i => i.stack);
        Check(torchesAfterLowFunds > 0 && torchesAfterLowFunds < 20 &&
            ((string?)tasks.GetType().GetField("lastResult", all)!.GetValue(tasks) ?? "").Contains("货币不足"),
            $"15A: AI walks to Merchant, buys only what coins afford ({torchesAfterLowFunds}/20) and reports insufficient coins");

        // Give AI 1 Gold Coin (10,000 copper) and buy 20 Torches -> native payment + change + exact 20 torches.
        for (int i = 0; i < 58; i++) actor.inventory[i] = new Item();
        actor.inventory[50] = new Item(ItemID.GoldCoin) { stack = 1 };
        long coinsBeforeBuy = (long)asm.GetType("TerrariaPlayerAgent.Common.WorldNpcShop")!
            .GetMethod("CountCoins", all)!.Invoke(null, [actor])!;
        Check(Goal("从护士以外的商人那里买20个火把", out _) is true, "15A: buy 20 torches from Merchant (excluding Nurse) accepted");
        for (int t = 0; t < 60 && Property(tasks, "CurrentGoalId") != null; t++) Step();
        int torchesBought = actor.inventory.Take(50).Where(i => i.type == ItemID.Torch).Sum(i => i.stack);
        long coinsAfterBuy = (long)asm.GetType("TerrariaPlayerAgent.Common.WorldNpcShop")!
            .GetMethod("CountCoins", all)!.Invoke(null, [actor])!;
        Check(torchesBought == 20 && coinsAfterBuy < coinsBeforeBuy && coinsAfterBuy > 0,
            $"15A: native BuyItem deducts coins with change (before={coinsBeforeBuy}, after={coinsAfterBuy}) and grants 20 torches");

        // Full inventory refuses buy without spending coins.
        for (int i = 0; i < 50; i++) actor.inventory[i] = new Item(ItemID.WoodenSword);
        long coinsBeforeFull = (long)asm.GetType("TerrariaPlayerAgent.Common.WorldNpcShop")!
            .GetMethod("CountCoins", all)!.Invoke(null, [actor])!;
        Check(Goal("去商人那里买1个火把", out _) is true, "15A: buy with full bag starts order");
        for (int t = 0; t < 20 && Property(tasks, "CurrentGoalId") != null; t++) Step();
        long coinsAfterFull = (long)asm.GetType("TerrariaPlayerAgent.Common.WorldNpcShop")!
            .GetMethod("CountCoins", all)!.Invoke(null, [actor])!;
        Check(coinsAfterFull == coinsBeforeFull &&
            ((string?)tasks.GetType().GetField("lastResult", all)!.GetValue(tasks) ?? "").Contains("容量不足"),
            "15A: full inventory refuses purchase without spending coins");

        // Native SellItem: sell 3 unfavorited Wooden Swords while protecting favorited Wooden Sword and equipped armor.
        for (int i = 0; i < 58; i++) actor.inventory[i] = new Item();
        actor.inventory[0] = new Item(ItemID.WoodenSword) { favorited = true };
        actor.inventory[1] = new Item(ItemID.WoodenSword);
        actor.inventory[2] = new Item(ItemID.WoodenSword);
        actor.inventory[3] = new Item(ItemID.WoodenSword);
        actor.armor[0] = new Item(ItemID.WoodHelmet);
        // Spoken companion sell requires confirmation first.
        Check(Speak15("把背包里3个木剑卖给商人").Contains("回复「确认」") &&
            actor.inventory.Take(50).Count(i => i.type == ItemID.WoodenSword) == 4,
            "15A: companion spoken sell creates confirmation proposal before selling");
        string sellToken = PendingId15()!;
        Check(Speak15("确认", sellToken).Contains("前往"), "15A: confirmed sell starts NpcShopOrder");
        for (int t = 0; t < 30 && Property(tasks, "CurrentGoalId") != null; t++) Step();
        long coinsAfterSell = (long)asm.GetType("TerrariaPlayerAgent.Common.WorldNpcShop")!
            .GetMethod("CountCoins", all)!.Invoke(null, [actor])!;
        Check(actor.inventory[0].type == ItemID.WoodenSword && actor.inventory[0].favorited &&
            actor.inventory.Take(50).Count(i => i.type == ItemID.WoodenSword) == 1 &&
            actor.armor[0].type == ItemID.WoodHelmet && coinsAfterSell > 0,
            $"15A: native SellItem sells 3 unfavorited swords for {coinsAfterSell} copper, preserving favorited and equipped items");

        // Stop mid-order cancels NPC interaction cleanly.
        actor.position = new Vector2(20 * 16, 60 * 16 - actor.height);
        Check(Goal("去商人那里买5个火把", out _) is true && Property(tasks, "CurrentGoalId") != null, "15A: distant buy starts");
        Order("停止");
        Check(Property(tasks, "CurrentGoalId") == null, "15A: stop cancels in-progress NPC shop order");

        // 3) 15B: Native container items (Boss Bag, Fishing Crate, Present, LockBox, overflow, favorites, stop).
        Terraria.Main.ItemDropsDB ??= new Terraria.GameContent.ItemDropRules.ItemDropDatabase();
        if (Terraria.Main.ItemDropsDB.GetRulesForItemID(ItemID.EyeOfCthulhuBossBag).Count == 0)
            Terraria.Main.ItemDropsDB.Populate();
        Terraria.Main.ItemDropSolver = new Terraria.GameContent.ItemDropRules.ItemDropResolver(Terraria.Main.ItemDropsDB);
        Terraria.Main.GameMode = GameModeID.Expert;
        actor.position = new Vector2(40 * 16, 60 * 16 - actor.height);
        for (int i = 0; i < 58; i++) actor.inventory[i] = new Item();
        for (int i = 0; i < Terraria.Main.maxItems; i++) Terraria.Main.item[i] = new Item();

        // Boss Bag via spoken companion input requires confirmation; direct execution grants real native loot.
        actor.inventory[0] = new Item(ItemID.EyeOfCthulhuBossBag) { stack = 2 };
        Check(Speak15("打开一个克苏鲁之眼的宝藏袋").Contains("回复「确认」") && actor.inventory[0].stack == 2,
            "15B: opening Boss Bag via companion chat asks for confirmation first");
        string bagToken = PendingId15()!;
        Check(Speak15("确认", bagToken).Contains("开始开启"), "15B: confirmed Boss Bag opening starts ContainerOrder");
        for (int t = 0; t < 20 && Property(tasks, "CurrentGoalId") != null; t++) Step();
        bool gotEocShield = actor.inventory.Take(50).Any(i => i.type == ItemID.EoCShield);
        int totalBagLoot = actor.inventory.Take(58).Count(i => !i.IsAir && i.type != ItemID.EyeOfCthulhuBossBag);
        string bagLast = (string?)tasks.GetType().GetField("lastResult", all)!.GetValue(tasks) ?? "";
        Check(actor.inventory[0].stack == 1 && gotEocShield && totalBagLoot >= 2,
            $"15B: native Boss Bag consumed 1 and yielded real drops including Shield of Cthulhu (stack={actor.inventory[0].stack}, slots={totalBagLoot}, last={bagLast})");

        // Fishing Crates: open 3 Wooden Crates and test stop after first crate preserves partial progress.
        for (int i = 0; i < 58; i++) actor.inventory[i] = new Item();
        for (int i = 0; i < Terraria.Main.maxItems; i++) Terraria.Main.item[i] = new Item();
        actor.inventory[0] = new Item(ItemID.WoodenCrate) { stack = 5 };
        Check(Speak15("把背包里的三个木匣打开").Contains("开始开启"), "15B: ordinary wooden crate runs directly without extra confirmation");
        Step(); // Opens 1st crate and enters cooldown.
        Order("停止"); // Cancel before 2nd crate.
        Check(actor.inventory[0].stack == 4 &&
            ((string?)tasks.GetType().GetField("lastResult", all)!.GetValue(tasks) ?? "").Contains("已开启"),
            "15B: stopping multi-crate order preserves 1st opened crate and does not open remaining");

        // Full 3-crate run completes cleanly.
        Check(Goal("把背包里的三个木匣打开", out _) is true, "15B: opening 3 wooden crates accepted");
        for (int t = 0; t < 80 && Property(tasks, "CurrentGoalId") != null; t++) Step();
        Check(actor.inventory[0].stack == 1, "15B: 3 wooden crates consumed exactly 3 stacks");

        // Present opens natively.
        for (int i = 0; i < 58; i++) actor.inventory[i] = new Item();
        actor.inventory[0] = new Item(ItemID.Present) { stack = 1 };
        Check(Goal("打开一个礼物，然后告诉我获得了什么", out _) is true, "15B: Present open command accepted");
        for (int t = 0; t < 20 && Property(tasks, "CurrentGoalId") != null; t++) Step();
        Check(!actor.inventory.Any(i => i.type == ItemID.Present) &&
            actor.inventory.Take(58).Any(i => !i.IsAir),
            "15B: Present consumed and rewards attributed from real game state");

        // Golden Lock Box requires Golden Key; without key it fails without consuming Lock Box.
        for (int i = 0; i < 58; i++) actor.inventory[i] = new Item();
        actor.inventory[0] = new Item(ItemID.LockBox) { stack = 1 };
        Check(Goal($"打开一个#{ItemID.LockBox}", out string lockNoKey) is false && lockNoKey.Contains("金钥匙") &&
            actor.inventory[0].stack == 1, "15B: Lock Box without Golden Key is refused without consuming item");
        actor.inventory[1] = new Item(ItemID.GoldenKey) { stack = 1 };
        Check(Goal($"打开一个#{ItemID.LockBox}", out _) is true, "15B: Lock Box with Golden Key accepted");
        for (int t = 0; t < 20 && Property(tasks, "CurrentGoalId") != null; t++) Step();
        Check(!actor.inventory.Any(i => i.type is ItemID.LockBox or ItemID.GoldenKey) &&
            actor.inventory.Take(58).Any(i => !i.IsAir),
            "15B: Lock Box consumes Golden Key and opens natively");

        // Full backpack causes genuine ground overflow reported honestly.
        for (int i = 0; i < 58; i++) actor.inventory[i] = new Item();
        for (int i = 0; i < Terraria.Main.maxItems; i++) Terraria.Main.item[i] = new Item();
        for (int i = 0; i < 49; i++) actor.inventory[i] = new Item(ItemID.WoodenSword);
        actor.inventory[49] = new Item(ItemID.EyeOfCthulhuBossBag) { stack = 2 };
        Check(Goal($"打开一个#{ItemID.EyeOfCthulhuBossBag}", out _) is true, "15B: opening Boss Bag with full backpack accepted");
        for (int t = 0; t < 20 && Property(tasks, "CurrentGoalId") != null; t++) Step();
        bool hasOverflowOnGround = Terraria.Main.item.Any(i => i is { active: true, IsAir: false, stack: > 0 });
        Check(actor.inventory[49].stack == 1 && hasOverflowOnGround &&
            ((string?)tasks.GetType().GetField("lastResult", all)!.GetValue(tasks) ?? "").Contains("溢出到地面"),
            "15B: full backpack leaves overflow rewards on ground and reports ground overflow");

        // Favorited container and non-container Boss summon item are refused.
        for (int i = 0; i < 58; i++) actor.inventory[i] = new Item();
        actor.inventory[0] = new Item(ItemID.WoodenCrate) { stack = 1, favorited = true };
        actor.inventory[1] = new Item(ItemID.SuspiciousLookingEye) { stack = 1 };
        Check(Goal("打开一个木匣", out string favBagErr) is false && favBagErr.Contains("收藏") && actor.inventory[0].stack == 1,
            "15B: favorited container is protected");
        Check(Goal("打开一个#43", out string summonErr) is false && summonErr.Contains("不属于") && actor.inventory[1].stack == 1,
            "15B: Boss summon item is refused as non-container");

        // 4) 15C: Native teleports (Magic Conch, Demon Conch, Shellphone modes, Teleportation Potion, Wormhole Potion).
        var savedTileMap = Terraria.Main.tile;
        int savedMaxX = Terraria.Main.maxTilesX, savedMaxY = Terraria.Main.maxTilesY;
        double savedSurface = Terraria.Main.worldSurface, savedRock = Terraria.Main.rockLayer;
        int savedSpawnX = Terraria.Main.spawnTileX, savedSpawnY = Terraria.Main.spawnTileY;
        try
        {
            Terraria.Main.maxTilesX = 420;
            Terraria.Main.maxTilesY = 300;
            Terraria.Main.worldSurface = 80;
            Terraria.Main.rockLayer = 120;
            Terraria.Main.spawnTileX = 210;
            Terraria.Main.spawnTileY = 60;
            Terraria.Main.tile = (Tilemap)Activator.CreateInstance(typeof(Tilemap), all, null, [(ushort)420, (ushort)300], null)!;
            // Surface ground across beaches and spawn at y=60.
            for (int x = 10; x < 410; x++)
            {
                for (int y = 60; y < 65; y++) { var t = Terraria.Main.tile[x, y]; t.HasTile = true; t.TileType = x is < 100 or > 320 ? TileID.Sand : TileID.Dirt; }
            }
            // Underground floor for TeleportationPotion (y=110).
            for (int x = 100; x < 220; x++)
            {
                var t = Terraria.Main.tile[x, 110]; t.HasTile = true; t.TileType = TileID.Stone;
            }
            // Underworld floor for DemonConch (UnderworldLayer = 300 - 200 = 100 -> target range y=120..200).
            for (int x = 105; x < 315; x++)
            {
                for (int y = 155; y < 160; y++) { var t = Terraria.Main.tile[x, y]; t.HasTile = true; t.TileType = TileID.Ash; }
            }

            void RunSurvivalUseTicks(int maxTicks)
            {
                for (int tick = 0; tick < maxTicks; tick++)
                {
                    gameTick.SetValue(null, Terraria.Main.GameUpdateCount + 1);
                    Call(demo, "PreUpdatePlayers");
                    actor.ItemCheck();
                    Call(tasks, "UpdateOwnershipAndCompanion");
                    if (tasks.GetType().GetField("survivalUse", all)!.GetValue(tasks) == null) break;
                }
            }

            // Magic Conch: teleports to ocean beach natively without consuming item.
            for (int i = 0; i < 58; i++) actor.inventory[i] = new Item();
            actor.inventory[0] = new Item(ItemID.MagicConch);
            actor.position = new Vector2(180 * 16, 60 * 16 - actor.height);
            Vector2 beforeConch = actor.position;
            Check(Goal("使用魔法海螺", out _) is true, "15C: Magic Conch order accepted");
            RunSurvivalUseTicks(120);
            Check(actor.position != beforeConch && (actor.position.X > 300 * 16 || actor.position.X < 100 * 16) &&
                actor.inventory[0].type == ItemID.MagicConch && actor.inventory[0].stack == 1,
                $"15C: Magic Conch natively teleports AI to ocean beach (x={actor.position.X / 16:F1}) without consuming item");

            // Demon Conch: teleports to Underworld natively without consuming item (and companion chat requires confirm).
            actor.inventory[0] = new Item(ItemID.DemonConch);
            actor.position = new Vector2(210 * 16, 60 * 16 - actor.height);
            Check(Speak15("使用恶魔海螺").Contains("回复「确认」"), "15C: Demon Conch via companion chat asks confirmation");
            string demonToken = PendingId15()!;
            Check(Speak15("确认", demonToken).Contains("正在使用"), "15C: confirmed Demon Conch starts native item use");
            RunSurvivalUseTicks(120);
            Check(actor.position.Y / 16f >= Terraria.Main.UnderworldLayer &&
                actor.inventory[0].type == ItemID.DemonConch,
                $"15C: Demon Conch natively teleports AI to Underworld (y={actor.position.Y / 16:F1})");

            // Shellphone: switch from Dummy -> Spawn mode and teleport to world spawn natively.
            actor.inventory[0] = new Item(ItemID.ShellphoneDummy);
            actor.position = new Vector2(140 * 16, 60 * 16 - actor.height);
            Check(Speak15("切换贝壳电话到世界出生点").Contains("出生点") && actor.inventory[0].type == ItemID.ShellphoneSpawn,
                "15C: Shellphone switches mode natively via ChangeItemType");
            Check(Goal("使用贝壳电话去世界出生点", out _) is true, "15C: Shellphone Spawn mode accepted");
            RunSurvivalUseTicks(120);
            Check(MathF.Abs(actor.Center.X - 210 * 16) < 48f && actor.inventory[0].type == ItemID.ShellphoneSpawn,
                $"15C: Shellphone Spawn mode natively teleports AI to world spawn (x={actor.Center.X / 16:F1})");

            // Teleportation Potion: native random teleport consumes 1 potion; stopping mid-animation cancels without spending.
            actor.inventory[0] = new Item(ItemID.TeleportationPotion) { stack = 3 };
            actor.position = new Vector2(210 * 16, 60 * 16 - actor.height);
            Vector2 beforeTpPot = actor.position;
            Check(Goal("使用传送药水", out _) is true, "15C: Teleportation Potion accepted");
            // Advance 2 ticks then stop before itemTime reaches 2.
            RunSurvivalUseTicks(2);
            Order("停止");
            RunSurvivalUseTicks(30);
            Check(actor.position == beforeTpPot && actor.inventory[0].stack == 3,
                "15C: stopping Teleportation Potion mid-animation cancels teleport and preserves stack");
            Check(Goal("使用传送药水", out _) is true, "15C: Teleportation Potion re-accepted");
            RunSurvivalUseTicks(60);
            Check(actor.position != beforeTpPot && actor.inventory[0].stack == 2,
                $"15C: Teleportation Potion natively teleports AI (to {actor.position.X / 16:F1},{actor.position.Y / 16:F1}) and consumes 1 bottle (stack={actor.inventory[0].stack})");

            // Wormhole Potion: checks team, favorite protection, native TakeUnityPotion, and teleports to teammate.
            actor.inventory[0] = new Item(ItemID.WormholePotion) { stack = 1, favorited = true };
            actor.team = 0; owner.team = 0;
            actor.position = new Vector2(120 * 16, 60 * 16 - actor.height);
            owner.position = new Vector2(260 * 16, 60 * 16 - owner.height);
            Check(Goal("使用虫洞药水", out string noTeamErr) is false && noTeamErr.Contains("同一队伍") &&
                actor.inventory[0].stack == 1,
                "15C: Wormhole Potion refuses when not in a shared non-zero team");
            actor.team = 1; owner.team = 1;
            Check(Goal("使用虫洞药水", out string favPotErr) is false && favPotErr.Contains("收藏") &&
                actor.inventory[0].stack == 1,
                "15C: Wormhole Potion protects favorited stack");
            actor.inventory[1] = new Item(ItemID.WormholePotion) { stack = 2 };
            Check(Speak15("用虫洞药水传送到我身边").Contains("虫洞药水传送到") &&
                actor.inventory[0].stack == 1 && actor.inventory[0].favorited &&
                actor.inventory[1].stack == 1 &&
                Vector2.Distance(actor.position, owner.position) < 4f,
                "15C: Wormhole Potion consumes 1 unfavorited bottle, preserves favorited stack, and teleports to same-team player");
        }
        finally
        {
            Terraria.Main.tile = savedTileMap;
            Terraria.Main.maxTilesX = savedMaxX;
            Terraria.Main.maxTilesY = savedMaxY;
            Terraria.Main.worldSurface = savedSurface;
            Terraria.Main.rockLayer = savedRock;
            Terraria.Main.spawnTileX = savedSpawnX;
            Terraria.Main.spawnTileY = savedSpawnY;
            actor.team = 0; owner.team = 0;
        }

        // 5) Unified Intent Skills for 15A/15B/15C via intent-poll / intent-result.
        actor.position = new Vector2(40 * 16, 60 * 16 - actor.height);
        for (int i = 0; i < 58; i++) actor.inventory[i] = new Item();
        actor.inventory[0] = new Item(ItemID.Present) { stack = 2 };
        actor.inventory[50] = new Item(ItemID.SilverCoin) { stack = 5 };
        Order("劳驾帮我问问旅行者卖啥");
        var npcIntent = ClaimIntent();
        var intentFacts = npcIntent.GetProperty("facts");
        Check(intentFacts.GetProperty("npcs").GetArrayLength() >= 2 &&
            intentFacts.GetProperty("containers").GetArrayLength() >= 1 &&
            intentFacts.GetProperty("coins").GetString()!.Contains("银"),
            "15 unified intent-poll exports live npcs, containers and coins facts");
        int travelChoice = intentFacts.GetProperty("npcs").EnumerateArray()
            .Single(n => n.GetProperty("name").GetString()!.Contains("旅行者")).GetProperty("choice").GetInt32();
        Check(Accepted(IntentResult(npcIntent, "propose", "query_npc_shop", new { npc = travelChoice, mode = "browse" })),
            "15 unified intent-result accepts query_npc_shop proposal");
        Order(ConfirmIntent(npcIntent));
        Check(Property(tasks, "CurrentGoalId") == null, "15 unified query_npc_shop in reach completes immediately");

        Order("劳驾把礼盒拆一个看看");
        var containerIntent = ClaimIntent();
        Check(Accepted(IntentResult(containerIntent, "propose", "open_container",
            new { item = $"#{ItemID.Present}", quantity = 1 })),
            "15 unified intent-result accepts open_container proposal");
        Order(ConfirmIntent(containerIntent));
        for (int t = 0; t < 20 && Property(tasks, "CurrentGoalId") != null; t++) Step();
        Check(actor.inventory[0].stack == 1, "15 unified open_container executes via ContainerOrder after confirmation");
        Order("停止");
    }

    // 15.1P: Native character creation reuse, isolated preview/randomization, in-place appearance editing,
    // legacy & v1 profile persistence, versioned multiplayer sync (spawn/edit/reconnect/out-of-order/equipment),
    // human player isolation, and post-rename natural language + @mention routing.
    {
        var appearanceType = asm.GetType("TerrariaPlayerAgent.Common.CompanionAppearance")!;
        var rgbType = asm.GetType("TerrariaPlayerAgent.Common.RgbColor")!;
        var nativeAppType = asm.GetType("TerrariaPlayerAgent.Common.CompanionAppearanceNative")!;
        object Rgb(byte r, byte g, byte b) => Activator.CreateInstance(rgbType, r, g, b)!;
        object MakeAppearance(string name, int skinVariant, int hair,
            (byte, byte, byte) hairC, (byte, byte, byte) eyeC, (byte, byte, byte) skinC,
            (byte, byte, byte) shirtC, (byte, byte, byte) underC, (byte, byte, byte) pantsC, (byte, byte, byte) shoeC) =>
            Activator.CreateInstance(appearanceType, name, skinVariant, hair,
                Rgb(hairC.Item1, hairC.Item2, hairC.Item3),
                Rgb(eyeC.Item1, eyeC.Item2, eyeC.Item3),
                Rgb(skinC.Item1, skinC.Item2, skinC.Item3),
                Rgb(shirtC.Item1, shirtC.Item2, shirtC.Item3),
                Rgb(underC.Item1, underC.Item2, underC.Item3),
                Rgb(pantsC.Item1, pantsC.Item2, pantsC.Item3),
                Rgb(shoeC.Item1, shoeC.Item2, shoeC.Item3))!;

        var captureApp = nativeAppType.GetMethod("CaptureFrom", all)!;
        var applyApp = nativeAppType.GetMethod("ApplyTo", all)!;
        var createPreview = nativeAppType.GetMethod("CreatePreviewPlayer", all)!;
        var randomizeApp = nativeAppType.GetMethod("RandomizeAppearance", all)!;
        var getHairs = nativeAppType.GetMethod("GetCreationHairstyles", all)!;
        var validStyles = (int[])appearanceType.GetField("ValidClothStyles", all)!.GetValue(null)!;

        // 1. Human player snapshot before any 15.1P operations (verifies complete isolation).
        owner.name = "HumanHero";
        owner.skinVariant = 3;
        owner.hair = 12;
        owner.hairColor = new Color(11, 22, 33);
        owner.eyeColor = new Color(44, 55, 66);
        owner.skinColor = new Color(220, 170, 130);
        owner.shirtColor = new Color(77, 88, 99);
        owner.underShirtColor = new Color(101, 102, 103);
        owner.pantsColor = new Color(111, 112, 113);
        owner.shoeColor = new Color(121, 122, 123);
        object ownerSnapshotBefore = captureApp.Invoke(null, [owner])!;

        // 2. Isolated preview player & native randomization (no Main.player[] pollution, no .plr files).
        var defaultApp = appearanceType.GetField("Default", all)!.GetValue(null)!;
        var preview = (Player)createPreview.Invoke(null, [defaultApp])!;
        Check(!ReferenceEquals(preview, owner) && !ReferenceEquals(preview, actor) &&
            !Terraria.Main.player.Any(p => ReferenceEquals(p, preview)),
            "15.1P preview player is completely isolated from Main.player[] and human owner");
        var creationHairs = (List<int>)getHairs.Invoke(null, null)!;
        Check(creationHairs.Count >= 70, "15.1P creation hairstyle list loads all 70 vanilla creation hairstyles in-game");
        bool sawDifferentHair = false, sawDifferentVariant = false;
        bool allValidVariants = true, allValidHairs = true, allValidEyes = true;
        int firstHair = preview.hair, firstVariant = preview.skinVariant;
        for (int trial = 0; trial < 30; trial++)
        {
            randomizeApp.Invoke(null, [preview, creationHairs]);
            if (Array.IndexOf(validStyles, preview.skinVariant) < 0) allValidVariants = false;
            if (!creationHairs.Contains(preview.hair)) allValidHairs = false;
            if (preview.eyeColor.R + preview.eyeColor.G + preview.eyeColor.B > 300) allValidEyes = false;
            if (preview.hair != firstHair) sawDifferentHair = true;
            if (preview.skinVariant != firstVariant) sawDifferentVariant = true;
        }
        Check(allValidVariants && allValidHairs && allValidEyes,
            "15.1P 30 randomization trials stay within valid creation cloth styles, hairstyles, and vanilla eye darkness cap");
        Check(sawDifferentHair && sawDifferentVariant, "15.1P randomization varies hairstyles and body styles across rolls");

        // 3. Cancellation leaves server actor and profile completely untouched.
        object actorAppearanceBeforeCancel = captureApp.Invoke(null, [actor])!;
        preview = null!; // simulate Cancel closing modal without sending any packet
        Check(Equals(captureApp.Invoke(null, [actor]), actorAppearanceBeforeCancel),
            "15.1P cancelling preview leaves existing AI appearance unchanged");

        // 4. In-place appearance edit preserves Player identity, ActorId, ActorGeneration, inventory, armor, growth, and facility memory.
        var editedAppearance = MakeAppearance(
            "星尘", 7, 42,
            (235, 190, 80), (40, 120, 210), (245, 180, 140),
            (90, 160, 120), (240, 240, 250), (60, 70, 95), (110, 80, 55));
        var profWorldGuid = Guid.NewGuid();
        var worldFileData = new Terraria.IO.WorldFileData();
        worldFileData.UniqueId = profWorldGuid;
        Terraria.Main.ActiveWorldFileData = worldFileData;
        Terraria.Main.WorldFileMetadata = Terraria.IO.FileMetadata.FromCurrentSettings(Terraria.IO.FileType.World);
        Terraria.Main.WorldFileMetadata.Revision = 7;

        // Seed authoritative AI with non-default inventory, equipped armor, growth crystals, and profile identity.
        actor.inventory[0] = new Item(ItemID.IronBroadsword) { stack = 1 };
        actor.inventory[1] = new Item(ItemID.Wood) { stack = 42 };
        actor.armor[1] = new Item(ItemID.WoodBreastplate) { stack = 1 };
        actor.miscEquips[4] = new Item(ItemID.GrapplingHook) { stack = 1 };
        actor.ConsumedLifeCrystals = 5;
        actor.ConsumedManaCrystals = 3;
        actor.statLifeMax = actor.statLifeMax2 = 200;
        actor.statLife = 185;
        actor.statManaMax = actor.statManaMax2 = 80;
        actor.statMana = 64;
        Guid originalProfileActorId = Guid.NewGuid();
        Field(profile, "actorId", originalProfileActorId);
        Field(profile, "problem", null);
        int originalGeneration = (int)Property(demo, "ActorGeneration")!;
        Player originalActorRef = actor;

        // Apply via server packet path (EditAppearanceKind = 13).
        var serverSock = new RecordingSocket();
        Netplay.Clients[0].Socket = serverSock;
        Field(probe, "controllerSocket", serverSock);
        using (var editMs = new MemoryStream())
        {
            using (var w = new BinaryWriter(editMs, System.Text.Encoding.UTF8, leaveOpen: true))
            {
                w.Write((byte)13); // EditAppearanceKind
                w.Write((byte)1);  // AppearanceProtocolVersion
                Call(editedAppearance, "Write", w);
            }
            editMs.Position = 0;
            using var rd = new BinaryReader(editMs);
            Call(probe, "Receive", rd, 0);
        }
        Check(ReferenceEquals(Property(demo, "Actor"), originalActorRef) &&
            (int)Property(demo, "ActorGeneration")! == originalGeneration &&
            (string?)Property(profile, "ActorId") == originalProfileActorId.ToString("N"),
            "15.1P in-place appearance edit preserves Player instance, ActorGeneration, and ActorId");
        Check(actor.name == "星尘" && actor.skinVariant == 7 && actor.hair == 42 &&
            actor.hairColor == new Color(235, 190, 80) && actor.shirtColor == new Color(90, 160, 120),
            "15.1P EditAppearanceKind applies all appearance fields on authoritative server actor");
        Check(actor.inventory[0].type == ItemID.IronBroadsword && actor.inventory[1].stack == 42 &&
            actor.armor[1].type == ItemID.WoodBreastplate && actor.miscEquips[4].type == ItemID.GrapplingHook &&
            actor.ConsumedLifeCrystals == 5 && actor.ConsumedManaCrystals == 3 &&
            actor.statLifeMax == 200 && actor.statLife == 185 && actor.statManaMax == 80 && actor.statMana == 64,
            "15.1P editing appearance preserves inventory, equipped armor/hook, and life/mana growth");

        // Reject unauthorized non-controller edit and invalid DisplayDoll edit.
        Terraria.Main.player[1].active = true;
        Netplay.Clients[1].Socket = new LocalhostTestSocket();
        Netplay.Clients[1].State = 10;
        var unauthorizedEdit = MakeAppearance("入侵者", 0, 1, (1, 1, 1), (1, 1, 1), (1, 1, 1), (1, 1, 1), (1, 1, 1), (1, 1, 1), (1, 1, 1));
        using (var ms = new MemoryStream())
        {
            using (var w = new BinaryWriter(ms, System.Text.Encoding.UTF8, leaveOpen: true))
            {
                w.Write((byte)13); w.Write((byte)1); Call(unauthorizedEdit, "Write", w);
            }
            ms.Position = 0;
            using var rd = new BinaryReader(ms);
            Call(probe, "Receive", rd, 1);
        }
        Check(actor.name == "星尘", "15.1P rejects EditAppearanceKind from non-controller player");
        Terraria.Main.player[1].active = false;
        Netplay.Clients[1].State = 0;
        Netplay.Clients[1].Socket = null;

        var badDollEdit = MakeAppearance("木偶", 10, 0, (1, 1, 1), (1, 1, 1), (1, 1, 1), (1, 1, 1), (1, 1, 1), (1, 1, 1), (1, 1, 1));
        using (var ms = new MemoryStream())
        {
            using (var w = new BinaryWriter(ms, System.Text.Encoding.UTF8, leaveOpen: true))
            {
                w.Write((byte)13); w.Write((byte)1); Call(badDollEdit, "Write", w);
            }
            ms.Position = 0;
            using var rd = new BinaryReader(ms);
            Call(probe, "Receive", rd, 0);
        }
        Check(actor.name == "星尘" && actor.skinVariant == 7, "15.1P server rejects invalid DisplayDoll skinVariant");

        // 5. Save & reload profile persistence roundtrip (full custom appearance + inventory + growth).
        var savedWorldTag = new Terraria.ModLoader.IO.TagCompound();
        Call(profile, "SaveWorldData", savedWorldTag);
        Call(profile, "ClearWorld");
        Call(profile, "LoadWorldData", savedWorldTag);
        var restoredActor = new Player { whoAmI = 254, active = true };
        Netplay.Clients[0].Socket = new LocalhostTestSocket();
        string? restoreErr = (string?)Call(profile, "Prepare", owner, restoredActor, false);
        Check(restoreErr == null &&
            restoredActor.name == "星尘" && restoredActor.skinVariant == 7 && restoredActor.hair == 42 &&
            restoredActor.hairColor == new Color(235, 190, 80) && restoredActor.shoeColor == new Color(110, 80, 55) &&
            restoredActor.inventory[0].type == ItemID.IronBroadsword && restoredActor.inventory[1].stack == 42 &&
            restoredActor.armor[1].type == ItemID.WoodBreastplate &&
            restoredActor.ConsumedLifeCrystals == 5 && restoredActor.statLifeMax == 200,
            "15.1P SaveWorldData -> LoadWorldData -> Restore roundtrips custom appearance alongside inventory and growth");

        // 6. Legacy v1 profile compatibility (no "appearance" key) + first edit saves appearance cleanly.
        var legacyWorldTag = (Terraria.ModLoader.IO.TagCompound)savedWorldTag.Clone();
        legacyWorldTag.GetCompound("profile").Remove("appearance");
        Call(profile, "ClearWorld");
        Call(profile, "LoadWorldData", legacyWorldTag);
        var legacyActor = new Player { whoAmI = 254, active = true };
        string? legacyErr = (string?)Call(profile, "Prepare", owner, legacyActor, false);
        Check(legacyErr == null &&
            legacyActor.name == "Agent Demo" && legacyActor.skinVariant == 0 && legacyActor.hair == 0 &&
            legacyActor.shirtColor == new Color(60, 150, 230) &&
            legacyActor.inventory[0].type == ItemID.IronBroadsword && legacyActor.ConsumedLifeCrystals == 5,
            "15.1P legacy profile without appearance key restores cleanly with default look and full inventory/growth");
        // Unloaded modded hair ID falls back to 0 without failing restore.
        var moddedHairTag = (Terraria.ModLoader.IO.TagCompound)savedWorldTag.Clone();
        moddedHairTag.GetCompound("profile").GetCompound("appearance")["hair"] = 9999;
        Call(profile, "ClearWorld");
        Call(profile, "LoadWorldData", moddedHairTag);
        var fallbackHairActor = new Player { whoAmI = 254, active = true };
        Check(Call(profile, "Prepare", owner, fallbackHairActor, false) == null &&
            fallbackHairActor.name == "星尘" && fallbackHairActor.hair == 0,
            "15.1P unloaded modded hair ID in profile falls back gracefully to hair 0");

        // 7. Custom creation via CreateCustomKind (fresh world with no profile) preserves starting kit & applies custom look.
        Field(demo, "<Actor>k__BackingField", null);
        Field(probe, "controller", -1);
        Field(probe, "controllerPlayer", null);
        Field(probe, "controllerSocket", null);
        Field(probe, "appearanceRevision", 0);
        Terraria.Main.player[254] = new Player { whoAmI = 254 };
        Call(profile, "ClearWorld");
        owner.position = new Vector2(40 * 16, 40 * 16);
        for (int tx = 30; tx <= 55; tx++)
            for (int ty = 35; ty <= 45; ty++)
                Terraria.Main.tile[tx, ty].ClearTile();
        var createdLook = MakeAppearance(
            "Star Knight", 4, 15,
            (250, 120, 160), (60, 180, 90), (240, 195, 165),
            (180, 60, 90), (245, 235, 225), (35, 45, 75), (85, 65, 50));
        using (var createMs = new MemoryStream())
        {
            using (var w = new BinaryWriter(createMs, System.Text.Encoding.UTF8, leaveOpen: true))
            {
                w.Write((byte)12); // CreateCustomKind
                w.Write((byte)1);  // AppearanceProtocolVersion
                Call(createdLook, "Write", w);
            }
            createMs.Position = 0;
            using var rd = new BinaryReader(createMs);
            Call(probe, "Receive", rd, 0);
        }
        var spawnedCustom = (Player?)Property(demo, "Actor");
        Check(spawnedCustom != null && spawnedCustom.name == "Star Knight" &&
            spawnedCustom.skinVariant == 4 && spawnedCustom.hair == 15 &&
            spawnedCustom.hairColor == new Color(250, 120, 160) &&
            spawnedCustom.inventory[0].type == ItemID.CopperShortsword &&
            spawnedCustom.statLifeMax == 100 && spawnedCustom.statMana == 20 &&
            (string?)Property(profile, "ActorId") != null,
            "15.1P CreateCustomKind spawns authoritative AI with custom appearance and intact starting kit/stats");

        // 8. Client mirror sync: initial sync, edit sync, reconnect/late-join sync, out-of-order sync, and equipment overlay.
        spawnedCustom!.armor[1] = new Item(ItemID.WoodBreastplate) { stack = 1 };
        spawnedCustom.miscEquips[4] = new Item(ItemID.GrapplingHook) { stack = 1 };
        using var syncStateMs = new MemoryStream();
        using (var w = new BinaryWriter(syncStateMs, System.Text.Encoding.UTF8, leaveOpen: true))
            Call(probe, "WriteState", w);
        using var syncAppMs = new MemoryStream();
        using (var w = new BinaryWriter(syncAppMs, System.Text.Encoding.UTF8, leaveOpen: true))
            Call(probe, "WriteAppearance", w, spawnedCustom);

        // 8a. Reconnect / late-join order: StateKind arrives first (revision mismatch), then AppearanceSyncKind arrives.
        var clientProbe = New("MultiplayerProbe");
        int customSlot = spawnedCustom.whoAmI;
        Player savedServerSlot = Terraria.Main.player[customSlot];
        Terraria.Main.player[customSlot] = new Player { whoAmI = customSlot };
        Terraria.Main.netMode = NetmodeID.MultiplayerClient;
        Terraria.Main.myPlayer = 0;
        try
        {
            syncStateMs.Position = 0;
            using (var rd = new BinaryReader(syncStateMs, System.Text.Encoding.UTF8, leaveOpen: true))
                Call(clientProbe, "Receive", rd, 256);
            Check((int)Property(clientProbe, "MirrorAppearanceRevision")! == 0,
                "15.1P StateKind does not embed full appearance; reconnecting client starts with revision 0");

            syncAppMs.Position = 0;
            using (var rd = new BinaryReader(syncAppMs, System.Text.Encoding.UTF8, leaveOpen: true))
                Call(clientProbe, "Receive", rd, 256);
            Player clientMirror = Terraria.Main.player[customSlot];
            Check(clientMirror.name == "Star Knight" && clientMirror.skinVariant == 4 && clientMirror.hair == 15 &&
                clientMirror.hairColor == new Color(250, 120, 160) &&
                clientMirror.armor[1].type == ItemID.WoodBreastplate &&
                clientMirror.miscEquips[4].type == ItemID.GrapplingHook &&
                (int)Property(clientProbe, "MirrorAppearanceRevision")! >= 1,
                "15.1P AppearanceSyncKind restores full custom appearance alongside functional equipment overlay");

            // 8b. Out-of-order: AppearanceSyncKind arrives BEFORE StateKind on a brand-new mirror.
            Call(clientProbe, "ClearMirror");
            Terraria.Main.player[customSlot] = new Player { whoAmI = customSlot };
            syncAppMs.Position = 0;
            using (var rd = new BinaryReader(syncAppMs, System.Text.Encoding.UTF8, leaveOpen: true))
                Call(clientProbe, "Receive", rd, 256);
            syncStateMs.Position = 0;
            using (var rd = new BinaryReader(syncStateMs, System.Text.Encoding.UTF8, leaveOpen: true))
                Call(clientProbe, "Receive", rd, 256);
            Player oooMirror = Terraria.Main.player[customSlot];
            Check(oooMirror.name == "Star Knight" && oooMirror.skinVariant == 4 && oooMirror.hair == 15 &&
                (int)Property(clientProbe, "MirrorAppearanceRevision")! >= 1,
                "15.1P AppearanceSyncKind arriving before StateKind is buffered and applied cleanly");

            // 9. Post-rename @mention & natural language routing on renamed mirror.
            var tryAddress = asm.GetType("TerrariaPlayerAgent.Common.CompanionInput")!.GetMethod("TryAddress", all)!;
            bool CheckMention(string msg, bool priv, string expected)
            {
                object?[] args = [msg, priv, oooMirror.name, null];
                return (bool)tryAddress.Invoke(null, args)! && (string)args[3]! == expected;
            }
            Check(CheckMention("@Star Knight 跟我来", false, "跟我来") &&
                CheckMention("@队友 原地等候", false, "原地等候") &&
                CheckMention("@Agent Demo 回来", false, "回来") &&
                CheckMention("跟我来", true, "跟我来"),
                "15.1P renamed mirror routes @newName, @队友, @Agent Demo, and private chat cleanly");
        }
        finally
        {
            Call(clientProbe, "ClearMirror");
            Terraria.Main.player[customSlot] = savedServerSlot;
            Terraria.Main.netMode = NetmodeID.Server;
            Terraria.Main.myPlayer = 255;
        }

        // Verify human player appearance was NEVER mutated across all 15.1P operations.
        Check(Equals(captureApp.Invoke(null, [owner]), ownerSnapshotBefore),
            "15.1P human player appearance remains completely untouched across create/randomize/edit/sync");

        // Restore original fixture actor cleanly.
        Field(demo, "<Actor>k__BackingField", actor);
        Terraria.Main.player[actor.whoAmI] = actor;
    }

    // =========================================================================
    // 15.2P: AI Companion Role (Combat / Logistics) & Native Multiplayer Scaling
    // =========================================================================
    {
        var roleConfigType = asm.GetType("TerrariaPlayerAgent.Common.CompanionRoleConfig")!;
        var roleCombat = roleConfigType.GetField("Combat", all)!.GetValue(null)!;
        var roleLogistics = roleConfigType.GetField("Logistics", all)!.GetValue(null)!;
        var appType = asm.GetType("TerrariaPlayerAgent.Common.CompanionAppearance")!;
        var appDefault = appType.GetField("Default", all)!.GetValue(null)!;
        var appNative = asm.GetType("TerrariaPlayerAgent.Common.CompanionAppearanceNative")!;
        var captureApp = appNative.GetMethod("CaptureFrom", all)!;

        // Ensure clean server & player state for scaling matrix.
        Terraria.Main.netMode = NetmodeID.Server;
        Terraria.Main.myPlayer = 255;
        Terraria.Main.invasionType = 0;
        Terraria.Main.invasionSize = 0;
        Terraria.Main.invasionSizeStart = 0;
        Terraria.Main.invasionDelay = 0;
        Terraria.Main.pumpkinMoon = false;
        Terraria.Main.snowMoon = false;
        Terraria.Main.getGoodWorld = false;
        Terraria.Main.hardMode = false;
        Terraria.NPC.MoonLordCountdown = 0;
        Terraria.NPC.LunarApocalypseIsUp = false;
        Terraria.Main.CurrentFrameFlags.AnyActiveBossNPC = false;
        for (int i = 0; i < Terraria.Main.maxNPCs; i++) Terraria.Main.npc[i] = new NPC();
        for (int i = 0; i < Terraria.Main.maxProjectiles; i++) Terraria.Main.projectile[i] = new Projectile();
        for (int i = 0; i < 255; i++)
        {
            Terraria.Main.player[i] = new Player { whoAmI = i, active = false };
            Netplay.Clients[i] ??= new RemoteClient();
            Netplay.Clients[i].State = 0;
        }
        Terraria.Main.player[0] = owner;
        owner.active = true;
        owner.dead = false;
        owner.ConsumedLifeCrystals = 5; // 200 HP -> eligible for invasions
        Netplay.Clients[0].State = 10;
        Netplay.Clients[0].Socket = new LocalhostTestSocket();
        Field(probe, "controller", 0);
        Field(probe, "controllerPlayer", owner);
        Field(probe, "controllerSocket", Netplay.Clients[0].Socket);
        Field(probe, "controllerToken", "role-fixture");
        actor.active = true;
        actor.dead = false;
        actor.statLifeMax = actor.statLifeMax2 = 100;
        actor.statLife = 100;
        actor.ConsumedLifeCrystals = 0;
        Terraria.Main.player[actor.whoAmI] = actor;
        Field(demo, "<Actor>k__BackingField", actor);
        Field(demo, "<Role>k__BackingField", roleCombat);

        // Hook a sample GlobalNPC into NPCLoader.HookApplyDifficultyAndPlayerScaling to verify 3rd-party Mod hooks receive adjusted counts.
        var scalingProbeGlobal = new RoleScalingGlobalNpcProbe();
        typeof(Terraria.ModLoader.GlobalType<Terraria.ModLoader.GlobalNPC>).GetProperty("PerEntityIndex", all)!.SetValue(scalingProbeGlobal, (short)-1);
        var npcLoaderType = typeof(Terraria.ModLoader.NPCLoader);
        var scalingHookList = npcLoaderType.GetField("HookApplyDifficultyAndPlayerScaling", all)!.GetValue(null)!;
        var prevHookGlobals = scalingHookList.GetType().GetField("hookGlobals", all)!.GetValue(scalingHookList);
        var prevHookByType = scalingHookList.GetType().GetField("hookGlobalsByType", all)!.GetValue(scalingHookList);
        var perNpcType = new Terraria.ModLoader.GlobalNPC[Terraria.ModLoader.NPCLoader.NPCCount][];
        Array.Fill(perNpcType, new Terraria.ModLoader.GlobalNPC[] { scalingProbeGlobal });
        scalingHookList.GetType().GetField("hookGlobals", all)!.SetValue(scalingHookList, new Terraria.ModLoader.GlobalNPC[] { scalingProbeGlobal });
        scalingHookList.GetType().GetField("hookGlobalsByType", all)!.SetValue(scalingHookList, perNpcType);

        int savedGameMode = Terraria.Main.GameMode;
        (int LifeMax, int ScaledFor, int ModHookPlayers, float ModHookBalance) SampleNpc(int npcType, int gameMode)
        {
            Terraria.Main.GameMode = gameMode;
            scalingProbeGlobal.Reset();
            var sample = new NPC();
            sample.SetDefaults(npcType);
            return (sample.lifeMax, sample.statsAreScaledForThisManyPlayers,
                scalingProbeGlobal.LastNumPlayers, scalingProbeGlobal.LastBalance);
        }
        int SampleInvasion(int invasionType)
        {
            Terraria.Main.invasionType = 0;
            Terraria.Main.invasionSize = 0;
            Terraria.Main.invasionSizeStart = 0;
            Terraria.Main.invasionDelay = 0;
            Terraria.Main.StartInvasion(invasionType);
            int size = Terraria.Main.invasionSize;
            Terraria.Main.invasionType = 0;
            Terraria.Main.invasionSize = 0;
            Terraria.Main.invasionSizeStart = 0;
            return size;
        }

        try
        {
            // Scenario 1: 1 real player, no AI
            Field(demo, "<Actor>k__BackingField", null);
            actor.active = false;
            var s1_eoc_norm = SampleNpc(NPCID.EyeofCthulhu, GameModeID.Normal);
            var s1_eoc_exp = SampleNpc(NPCID.EyeofCthulhu, GameModeID.Expert);
            var s1_eoc_mst = SampleNpc(NPCID.EyeofCthulhu, GameModeID.Master);
            var s1_ks_exp = SampleNpc(NPCID.KingSlime, GameModeID.Expert);
            var s1_sk_exp = SampleNpc(NPCID.SkeletronHead, GameModeID.Expert);
            var s1_slime_exp = SampleNpc(NPCID.BlueSlime, GameModeID.Expert);
            int s1_goblin = SampleInvasion(InvasionID.GoblinArmy);
            int s1_pirate = SampleInvasion(InvasionID.PirateInvasion);
            int s1_martian = SampleInvasion(InvasionID.MartianMadness);
            int s1_count = Terraria.NPC.GetActivePlayerCount();

            // Scenario 4: 2 real players, no AI (exact vanilla 2-player baseline)
            var human2 = new Player { whoAmI = 1, active = true, ConsumedLifeCrystals = 5 };
            Terraria.Main.player[1] = human2;
            Netplay.Clients[1].State = 10;
            var s4_eoc_norm = SampleNpc(NPCID.EyeofCthulhu, GameModeID.Normal);
            var s4_eoc_exp = SampleNpc(NPCID.EyeofCthulhu, GameModeID.Expert);
            var s4_eoc_mst = SampleNpc(NPCID.EyeofCthulhu, GameModeID.Master);
            var s4_ks_exp = SampleNpc(NPCID.KingSlime, GameModeID.Expert);
            var s4_sk_exp = SampleNpc(NPCID.SkeletronHead, GameModeID.Expert);
            var s4_slime_exp = SampleNpc(NPCID.BlueSlime, GameModeID.Expert);
            int s4_goblin = SampleInvasion(InvasionID.GoblinArmy);
            int s4_pirate = SampleInvasion(InvasionID.PirateInvasion);
            int s4_martian = SampleInvasion(InvasionID.MartianMadness);
            int s4_count = Terraria.NPC.GetActivePlayerCount();
            Terraria.Main.player[1] = new Player { whoAmI = 1, active = false };
            Netplay.Clients[1].State = 0;

            // Scenario 2: 1 real player + Combat AI
            actor.active = true;
            Terraria.Main.player[actor.whoAmI] = actor;
            Field(demo, "<Actor>k__BackingField", actor);
            Field(demo, "<Role>k__BackingField", roleCombat);
            actor.ConsumedLifeCrystals = 0; // Fresh AI (<200 HP)
            int s2_goblin_fresh = SampleInvasion(InvasionID.GoblinArmy);
            actor.ConsumedLifeCrystals = 5; // Grown AI (>=200 HP)
            var s2_eoc_norm = SampleNpc(NPCID.EyeofCthulhu, GameModeID.Normal);
            var s2_eoc_exp = SampleNpc(NPCID.EyeofCthulhu, GameModeID.Expert);
            var s2_eoc_mst = SampleNpc(NPCID.EyeofCthulhu, GameModeID.Master);
            var s2_ks_exp = SampleNpc(NPCID.KingSlime, GameModeID.Expert);
            var s2_sk_exp = SampleNpc(NPCID.SkeletronHead, GameModeID.Expert);
            var s2_slime_exp = SampleNpc(NPCID.BlueSlime, GameModeID.Expert);
            int s2_goblin = SampleInvasion(InvasionID.GoblinArmy);
            int s2_pirate = SampleInvasion(InvasionID.PirateInvasion);
            int s2_martian = SampleInvasion(InvasionID.MartianMadness);
            int s2_count = Terraria.NPC.GetActivePlayerCount();

            // Scenario 3: 1 real player + Logistics AI (actor stays active=true AND has 5 Life Crystals!)
            Field(demo, "<Role>k__BackingField", roleLogistics);
            var s3_eoc_norm = SampleNpc(NPCID.EyeofCthulhu, GameModeID.Normal);
            var s3_eoc_exp = SampleNpc(NPCID.EyeofCthulhu, GameModeID.Expert);
            var s3_eoc_mst = SampleNpc(NPCID.EyeofCthulhu, GameModeID.Master);
            var s3_ks_exp = SampleNpc(NPCID.KingSlime, GameModeID.Expert);
            var s3_sk_exp = SampleNpc(NPCID.SkeletronHead, GameModeID.Expert);
            var s3_slime_exp = SampleNpc(NPCID.BlueSlime, GameModeID.Expert);
            int s3_goblin = SampleInvasion(InvasionID.GoblinArmy);
            int s3_pirate = SampleInvasion(InvasionID.PirateInvasion);
            int s3_martian = SampleInvasion(InvasionID.MartianMadness);
            int s3_count = Terraria.NPC.GetActivePlayerCount();

            // CanStartInvasion check when ONLY AI has 5 Life Crystals (human has 0):
            owner.ConsumedLifeCrystals = 0;
            bool canStartLogisticsOnly = Terraria.Main.CanStartInvasion(InvasionID.GoblinArmy, true);
            Field(demo, "<Role>k__BackingField", roleCombat);
            bool canStartCombatOnly = Terraria.Main.CanStartInvasion(InvasionID.GoblinArmy, true);
            owner.ConsumedLifeCrystals = 5;

            // Scenario 5: 2 real players + Combat AI (3 counted) vs 2 real players + Logistics AI (2 counted)
            Terraria.Main.player[1] = human2;
            Netplay.Clients[1].State = 10;
            Field(demo, "<Role>k__BackingField", roleCombat);
            var s5c_eoc_exp = SampleNpc(NPCID.EyeofCthulhu, GameModeID.Expert);
            var s5c_eoc_mst = SampleNpc(NPCID.EyeofCthulhu, GameModeID.Master);
            int s5c_goblin = SampleInvasion(InvasionID.GoblinArmy);
            int s5c_count = Terraria.NPC.GetActivePlayerCount();

            Field(demo, "<Role>k__BackingField", roleLogistics);
            var s5l_eoc_exp = SampleNpc(NPCID.EyeofCthulhu, GameModeID.Expert);
            var s5l_eoc_mst = SampleNpc(NPCID.EyeofCthulhu, GameModeID.Master);
            int s5l_goblin = SampleInvasion(InvasionID.GoblinArmy);
            int s5l_count = Terraria.NPC.GetActivePlayerCount();

            // 3 real players baseline (no AI) to compare with Scenario 5 Combat AI
            Field(demo, "<Actor>k__BackingField", null);
            actor.active = false;
            var human3 = new Player { whoAmI = 2, active = true, ConsumedLifeCrystals = 5 };
            Terraria.Main.player[2] = human3;
            Netplay.Clients[2].State = 10;
            var b3_eoc_exp = SampleNpc(NPCID.EyeofCthulhu, GameModeID.Expert);
            var b3_eoc_mst = SampleNpc(NPCID.EyeofCthulhu, GameModeID.Master);
            int b3_goblin = SampleInvasion(InvasionID.GoblinArmy);
            Terraria.Main.player[2] = new Player { whoAmI = 2, active = false };
            Netplay.Clients[2].State = 0;
            Terraria.Main.player[1] = new Player { whoAmI = 1, active = false };
            Netplay.Clients[1].State = 0;
            actor.active = true;
            Field(demo, "<Actor>k__BackingField", actor);

            Console.WriteLine($"[15.2P-Matrix] 1P(noAI): count={s1_count} EoC(N/E/M)={s1_eoc_norm.LifeMax}/{s1_eoc_exp.LifeMax}/{s1_eoc_mst.LifeMax} KS(E)={s1_ks_exp.LifeMax} Skel(E)={s1_sk_exp.LifeMax} Slime(E)={s1_slime_exp.LifeMax} Inv(G/P/M)={s1_goblin}/{s1_pirate}/{s1_martian}");
            Console.WriteLine($"[15.2P-Matrix] 1P+Combat: count={s2_count} EoC(N/E/M)={s2_eoc_norm.LifeMax}/{s2_eoc_exp.LifeMax}/{s2_eoc_mst.LifeMax} KS(E)={s2_ks_exp.LifeMax} Skel(E)={s2_sk_exp.LifeMax} Slime(E)={s2_slime_exp.LifeMax} Inv(G0/G5/P/M)={s2_goblin_fresh}/{s2_goblin}/{s2_pirate}/{s2_martian}");
            Console.WriteLine($"[15.2P-Matrix] 1P+Logistics: count={s3_count} EoC(N/E/M)={s3_eoc_norm.LifeMax}/{s3_eoc_exp.LifeMax}/{s3_eoc_mst.LifeMax} KS(E)={s3_ks_exp.LifeMax} Skel(E)={s3_sk_exp.LifeMax} Slime(E)={s3_slime_exp.LifeMax} Inv(G/P/M)={s3_goblin}/{s3_pirate}/{s3_martian}");
            Console.WriteLine($"[15.2P-Matrix] 2P(noAI): count={s4_count} EoC(N/E/M)={s4_eoc_norm.LifeMax}/{s4_eoc_exp.LifeMax}/{s4_eoc_mst.LifeMax} KS(E)={s4_ks_exp.LifeMax} Skel(E)={s4_sk_exp.LifeMax} Slime(E)={s4_slime_exp.LifeMax} Inv(G/P/M)={s4_goblin}/{s4_pirate}/{s4_martian}");
            Console.WriteLine($"[15.2P-Matrix] 2P+Combat(3): count={s5c_count} EoC(E/M)={s5c_eoc_exp.LifeMax}/{s5c_eoc_mst.LifeMax} InvG={s5c_goblin} | 3P(noAI): EoC(E/M)={b3_eoc_exp.LifeMax}/{b3_eoc_mst.LifeMax} InvG={b3_goblin}");
            Console.WriteLine($"[15.2P-Matrix] 2P+Logistics(2): count={s5l_count} EoC(E/M)={s5l_eoc_exp.LifeMax}/{s5l_eoc_mst.LifeMax} InvG={s5l_goblin}");

            Check(s1_count == 1 && s4_count == 2 && s2_count == 2 && s3_count == 1 && actor.active,
                "15.2P NPC.GetActivePlayerCount counts Combat AI once (no double count) and excludes Logistics AI while Player.active stays true");
            Check(s2_eoc_exp.LifeMax == s4_eoc_exp.LifeMax && s2_eoc_exp.LifeMax > s1_eoc_exp.LifeMax &&
                s2_eoc_mst.LifeMax == s4_eoc_mst.LifeMax && s2_eoc_mst.LifeMax > s1_eoc_mst.LifeMax &&
                s2_ks_exp.LifeMax == s4_ks_exp.LifeMax && s2_sk_exp.LifeMax == s4_sk_exp.LifeMax &&
                s2_eoc_exp.ScaledFor == 2 && s2_eoc_exp.ModHookPlayers == 2 && MathF.Abs(s2_eoc_exp.ModHookBalance - 1.35f) < 0.001f,
                "15.2P Combat AI Expert & Master Boss HP and Mod GlobalNPC scaling hooks match 2 real players exactly");
            Check(s3_eoc_exp.LifeMax == s1_eoc_exp.LifeMax && s3_eoc_mst.LifeMax == s1_eoc_mst.LifeMax &&
                s3_ks_exp.LifeMax == s1_ks_exp.LifeMax && s3_sk_exp.LifeMax == s1_sk_exp.LifeMax &&
                s3_eoc_exp.ScaledFor == 1 && s3_eoc_exp.ModHookPlayers == 1 && MathF.Abs(s3_eoc_exp.ModHookBalance - 1.0f) < 0.001f,
                "15.2P Logistics AI Expert & Master Boss HP and Mod GlobalNPC scaling hooks match 1 real player exactly");
            Check(s1_eoc_norm.LifeMax == s2_eoc_norm.LifeMax && s1_eoc_norm.LifeMax == s3_eoc_norm.LifeMax &&
                s1_eoc_norm.LifeMax == s4_eoc_norm.LifeMax,
                "15.2P Classic (Normal) mode Boss HP receives no erroneous multiplayer scaling in any mode");
            Check(s1_slime_exp.LifeMax == s2_slime_exp.LifeMax && s1_slime_exp.LifeMax == s3_slime_exp.LifeMax &&
                s1_slime_exp.LifeMax == s4_slime_exp.LifeMax,
                "15.2P vanilla ordinary enemy (Blue Slime) HP is not erroneously player-scaled");
            Check(s1_goblin == 120 && s4_goblin == 160 && s2_goblin_fresh == 120 && s2_goblin == 160 && s3_goblin == 120 &&
                s1_pirate == 180 && s4_pirate == 240 && s2_pirate == 240 && s3_pirate == 180 &&
                s1_martian == 200 && s4_martian == 240 && s2_martian == 240 && s3_martian == 200 &&
                !canStartLogisticsOnly && canStartCombatOnly,
                "15.2P Invasion sizes & CanStartInvasion follow vanilla LifeCrystal rules for Combat AI and exclude Logistics AI");
            Check(s5c_count == 3 && s5c_eoc_exp.LifeMax == b3_eoc_exp.LifeMax && s5c_eoc_mst.LifeMax == b3_eoc_mst.LifeMax && s5c_goblin == b3_goblin &&
                s5l_count == 2 && s5l_eoc_exp.LifeMax == s4_eoc_exp.LifeMax && s5l_eoc_mst.LifeMax == s4_eoc_mst.LifeMax && s5l_goblin == s4_goblin,
                "15.2P 2-real-player + Combat AI matches 3 players; 2-real-player + Logistics AI matches 2 players");
        }
        finally
        {
            Terraria.Main.GameMode = savedGameMode;
            scalingHookList.GetType().GetField("hookGlobals", all)!.SetValue(scalingHookList, prevHookGlobals);
            scalingHookList.GetType().GetField("hookGlobalsByType", all)!.SetValue(scalingHookList, prevHookByType);
        }

        // --- Unified combat permissions, survival/retreat, and non-combat retention in Logistics mode ---
        Field(demo, "<Role>k__BackingField", roleLogistics);
        for (int x = 78; x <= 112; x++)
        {
            ConstructionTile(x, 110, TileID.Grass);
            for (int y = 104; y < 110; y++) { Tile tile = Terraria.Main.tile[x, y]; tile.HasTile = false; }
        }
        actor.position = new Vector2(92 * 16, 110 * 16 - actor.height);
        owner.position = actor.position - new Vector2(64, 0);
        actor.velocity = Vector2.Zero;
        actor.statLifeMax = actor.statLifeMax2 = 200;
        actor.statLife = 200;
        actor.inventory[0] = new Item(ItemID.WoodenSword);
        actor.inventory[1] = new Item(ItemID.CopperAxe);
        actor.inventory[2] = new Item(ItemID.Wood) { stack = 20 };
        actor.inventory[3] = new Item(ItemID.LesserHealingPotion) { stack = 5 };
        actor.selectedItem = 0;

        // Place hostile Blue Slime right next to Logistics AI
        var logSlime = new NPC();
        logSlime.SetDefaults(NPCID.BlueSlime);
        logSlime.whoAmI = 1;
        logSlime.active = true;
        logSlime.life = logSlime.lifeMax = 50;
        logSlime.damage = 10;
        logSlime.position = actor.Center + new Vector2(26, 0) - logSlime.Size / 2;
        Terraria.Main.npc[1] = logSlime;

        // Direct local combat commands & AllowFire must be denied without auto-switching mode
        Check(!(bool)Goal("攻击蓝史莱姆一次", out string logAtkReply)! && logAtkReply.Contains("后勤助手") &&
            Equals(Property(demo, "Role"), roleLogistics),
            "15.2P Logistics mode rejects targeted attack order and never auto-switches mode");
        Check(!(bool)Goal("允许攻击", out string logAllowReply)! && logAllowReply.Contains("后勤助手") &&
            Equals(Property(demo, "Role"), roleLogistics),
            "15.2P Logistics mode rejects AllowFire command without switching mode");

        // Debug /tpamp attack_right must be denied in Logistics mode
        using (var atkMs = new MemoryStream())
        {
            using (var w = new BinaryWriter(atkMs, System.Text.Encoding.UTF8, leaveOpen: true))
            {
                w.Write((byte)1); // RequestKind
                w.Write("attack_right");
                w.Write(1);
            }
            atkMs.Position = 0;
            using var rd = new BinaryReader(atkMs);
            Call(probe, "Receive", rd, 0);
        }
        Check(!(bool)Property(demo, "AttackInputActive")! && !actor.controlUseItem,
            "15.2P Logistics mode blocks /tpamp attack debug command");

        // Auto-defense & combat pursuit disabled; Logistics AI retreats instead!
        Order("跟随我");
        Step();
        Check(!actor.controlUseItem && !(bool)Property(demo, "AttackInputActive")! &&
            TaskState().GetProperty("companionDefense").GetString() != "target_found" &&
            TaskState().GetProperty("companionDefense").GetString() != "approaching_threat" &&
            (actor.controlLeft || TaskState().GetProperty("inputOwner").GetString() == "retreat"),
            "15.2P Logistics mode suppresses auto-counterattack/pursuit and retains danger avoidance retreat");

        // Logistics AI still heals when hurt
        Array.Clear(actor.buffType);
        Array.Clear(actor.buffTime);
        Field(tasks, "nextSurvivalCheck", 0UL);
        actor.statLife = 50;
        actor.potionDelay = 0;
        Step(15);
        Check(tasks.GetType().GetField("survivalUse", all)!.GetValue(tasks) != null || actor.statLife > 50 || actor.inventory[3].stack < 5,
            "15.2P Logistics AI retains native survival healing when injured");
        Order("停止");
        logSlime.active = false;
        actor.statLife = 200;

        // Non-combat gathering, crafting, warehousing, and construction continue working normally in Logistics mode
        for (int y = 105; y < 110; y++) ConstructionTile(95, y, TileID.Trees);
        Check((bool)Goal("收集5个木材", out _)!, "15.2P Logistics AI accepts wood gathering normally");
        object? logisticsWork = Property(tasks, "CurrentGoalId");
        int logisticsSequence = CombatSequence();
        logSlime.active = true;
        logSlime.damage = 90;
        actor.statLife = 140;
        actor.potionDelay = 0;
        Field(tasks, "nextSurvivalCheck", 0UL);
        Step();
        Check(Activity().Contains("暂停") && CombatSequence() == logisticsSequence,
            "16E logistics holds gathering without issuing an attack");
        Check(actor.controlUseItem && actor.HeldItem.type == ItemID.LesserHealingPotion && Activity().Contains("治疗"),
            "16D high exposure triggers healing above the ordinary threatened threshold");
        Call(actor, "ItemCheck_Inner");
        Check(actor.statLife == 190 && actor.inventory[3].stack == 4 && actor.potionDelay > 0 &&
            CombatSequence() == logisticsSequence, "16DE logistics heals once through native use without an attack");
        logSlime.active = false;
        FinishItemUse();
        Step(91);
        Check(Equals(logisticsWork, Property(tasks, "CurrentGoalId")) && !Activity().Contains("暂停") &&
            CombatSequence() == logisticsSequence, $"16E logistics resumes the original gathering job after danger ({Activity()})");
        Order("停止");
        ConstructionTile(92, 109, TileID.WorkBenches);
        actor.adjTile[TileID.WorkBenches] = true;
        int woodBeforeCraft = WoodCount(actor);
        Check((bool)Goal("制作木剑", out string logCraftReply)! && WoodCount(actor) < woodBeforeCraft,
            $"15.2P Logistics AI completes crafting normally ({logCraftReply})");
        // Construction & chest in Logistics mode
        int logChestIndex = Terraria.WorldGen.PlaceChest(90, 109, TileID.Containers, false, 0);
        if (logChestIndex >= 0)
        {
            Terraria.Main.chest[logChestIndex].name = "后勤箱";
            Terraria.Main.chest[logChestIndex].item[0] = new Item(ItemID.IronBar) { stack = 5 };
        }
        Check(logChestIndex >= 0 && (bool)Goal("查看「后勤箱」", out _)!,
            "15.2P Logistics AI accepts warehousing/chest work order normally");
        Order("停止");
        if (logChestIndex >= 0)
        {
            Terraria.Main.chest[logChestIndex] = null;
            for (int cx = 90; cx <= 91; cx++) for (int cy = 108; cy <= 109; cy++) Terraria.Main.tile[cx, cy].ClearTile();
        }
        Terraria.Main.tile[94, 109].ClearTile();
        Check((bool)Goal("build place 94 109 9", out _)!,
            "15.2P Logistics AI accepts construction work order normally");
        Order("停止");

        // Model cannot bypass Logistics combat permission via intent-poll / intent-result or /tpa attack
        var builtInField = typeof(Terraria.ModLoader.ModContent).Assembly.GetType("Terraria.ModLoader.ContentInstance")!;
        var intentEnemiesCheck = new NPC();
        intentEnemiesCheck.SetDefaults(NPCID.BlueSlime);
        intentEnemiesCheck.whoAmI = 2;
        intentEnemiesCheck.active = true;
        intentEnemiesCheck.life = intentEnemiesCheck.lifeMax = 50;
        intentEnemiesCheck.damage = 7;
        intentEnemiesCheck.position = actor.Center + new Vector2(48, 0);
        Field(intentEnemiesCheck, "_globals", new[] { combat });
        Terraria.Main.npc[2] = intentEnemiesCheck;
        // Inject a pending intent directly and verify intent-poll excludes "attack" and intent-result rejects "attack"
        var intentGoal = Call(tasks, "CreateGoal", "去打那只史莱姆", host, null, null, null, null)!;
        var intentRunType = tasks.GetType().GetNestedType("IntentRun", all)!;
        var intentSelType = asm.GetType("TerrariaPlayerAgent.Common.IntentSelection")!;
        var intentRun = Activator.CreateInstance(intentRunType, all, null, [Activator.CreateInstance(intentSelType)!, true], null)!;
        intentGoal.GetType().GetProperty("Intent", all)!.SetValue(intentGoal, intentRun);
        object?[] submitArgs = [intentGoal, null, null];
        Call(tasks, "SubmitModelGoal", submitArgs);
        var polledIntent = ClaimIntent();
        var skillIds = polledIntent.GetProperty("skills").EnumerateArray()
            .Select(s => s.GetProperty("id").GetString()).ToArray();
        Check(!skillIds.Contains("attack") &&
            polledIntent.GetProperty("facts").GetProperty("role").GetProperty("mode").GetString() == "logistics" &&
            !polledIntent.GetProperty("facts").GetProperty("role").GetProperty("allowCombat").GetBoolean(),
            "15.2P intent-poll exposes Logistics role facts and hides attack skill from LLM");
        var attackProposal = IntentResult(polledIntent, "propose", "attack", new { enemy = 1, hits = 1 });
        Check(tasks.GetType().GetField("pendingModel", all)!.GetValue(tasks) is not { } pmAfter ||
            pmAfter.GetType().GetProperty("goal", all)!.GetValue(pmAfter)!.GetType().GetProperty("Intent", all)!.GetValue(
                pmAfter.GetType().GetProperty("goal", all)!.GetValue(pmAfter)!) is { } irAfter &&
            irAfter.GetType().GetProperty("Offer", all)!.GetValue(irAfter) == null,
            "15.2P server refuses model-proposed attack intent in Logistics mode");
        Call(tasks, "ClearPending", true);
        intentEnemiesCheck.active = false;

        // --- Natural language queries across all entrypoints (do not clear active tasks) ---
        Check((bool)Goal("收集5个木材", out _)!, "15.2P start non-combat task before role queries");
        string? runningWoodGoalId = (string?)Property(tasks, "CurrentGoalId");
        Check((bool)Goal("你现在是什么模式？", out string q1)! && q1.Contains("后勤助手") &&
            (string?)Property(tasks, "CurrentGoalId") == runningWoodGoalId,
            "15.2P /tpamp goal answers mode query accurately without interrupting active task");
        Check((bool)Goal("你现在会主动打怪吗？", out string q2)! && q2.Contains("不会主动打怪"),
            "15.2P answers active combat capability query in Logistics mode");
        Check((bool)Goal("你会被计入 Boss 战人数吗？", out string q3)! && q3.Contains("排除"),
            "15.2P answers Boss scaling count query in Logistics mode");
        Check((bool)Goal("切换为战斗模式", out string q4)! && q4.Contains("角色设置") &&
            Equals(Property(demo, "Role"), roleLogistics),
            "15.2P chat/goal mode switch command is refused and never changes role");
        string chatModeReply = (string)Call(bridge, "QueueChat", 0, "你会被计入 Boss 战人数吗？")!;
        Check(chatModeReply.Contains("后勤助手") && chatModeReply.Contains("排除"),
            "15.2P /tpamp chat answers mode & scaling query directly from server truth");
        string companionModeReply = (string)Call(tasks, "RouteCompanionMessage", 0, "你现在会主动打怪吗？", actor,
            Activator.CreateInstance(intentSelType)!, "")!;
        Check(companionModeReply.Contains("后勤助手") && companionModeReply.Contains("不会主动打怪"),
            "15.2P 14.1P private chat / panel entrypoint answers mode query directly");
        string companionDenyAtk = (string)Call(tasks, "RouteCompanionMessage", 0, "攻击蓝史莱姆一次", actor,
            Activator.CreateInstance(intentSelType)!, "")!;
        Check(companionDenyAtk.Contains("后勤助手") && Equals(Property(demo, "Role"), roleLogistics),
            "15.2P 14.1P private chat / panel entrypoint refuses direct attack command without switching mode");
        Order("停止");

        // --- Mode switching rules: Boss block, Invasion block, sustained attack block, Combat->Logistics cleanup ---
        void SendEditPacket(object appearanceObj, object roleObj)
        {
            using var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms, System.Text.Encoding.UTF8, leaveOpen: true))
            {
                w.Write((byte)13); // EditAppearanceKind
                w.Write((byte)1);  // AppearanceProtocolVersion
                Call(appearanceObj, "Write", w);
                Call(roleObj, "Write", w);
            }
            ms.Position = 0;
            using var rd = new BinaryReader(ms);
            Call(probe, "Receive", rd, 0);
        }

        // Start in Combat mode
        Field(demo, "<Role>k__BackingField", roleCombat);
        var currentLook = captureApp.Invoke(null, [actor])!;

        // 1. Blocked during active Boss fight; existing Boss HP untouched; appearance-only edit still allowed!
        var activeBoss = new NPC();
        Terraria.Main.GameMode = GameModeID.Expert;
        activeBoss.SetDefaults(NPCID.EyeofCthulhu);
        activeBoss.whoAmI = 5;
        activeBoss.active = true;
        activeBoss.boss = true;
        int bossLifeBefore = activeBoss.lifeMax;
        Terraria.Main.npc[5] = activeBoss;

        SendEditPacket(currentLook, roleLogistics);
        Check(Equals(Property(demo, "Role"), roleCombat) && activeBoss.lifeMax == bossLifeBefore,
            "15.2P blocks mode switch during active Boss fight and never mutates existing Boss HP");

        var rgbType = asm.GetType("TerrariaPlayerAgent.Common.RgbColor")!;
        object Rgb(byte r, byte g, byte b) => Activator.CreateInstance(rgbType, r, g, b)!;
        var renamedLook = Activator.CreateInstance(appType,
            "星辰守卫", 0, 0,
            Rgb(215, 90, 55), Rgb(105, 90, 75), Rgb(255, 125, 90),
            Rgb(60, 150, 230), Rgb(220, 230, 240), Rgb(45, 55, 85), Rgb(70, 65, 55))!;
        SendEditPacket(renamedLook, roleCombat);
        Check(actor.name == "星辰守卫" && Equals(Property(demo, "Role"), roleCombat),
            "15.2P allows appearance-only edit (same mode) even while a Boss is active");
        activeBoss.active = false;
        Terraria.Main.npc[5] = new NPC();

        // 2. Blocked during active Invasion
        Terraria.Main.invasionType = InvasionID.GoblinArmy;
        Terraria.Main.invasionSize = 120;
        SendEditPacket(renamedLook, roleLogistics);
        Check(Equals(Property(demo, "Role"), roleCombat),
            "15.2P blocks mode switch during active Invasion");
        Terraria.Main.invasionType = 0;
        Terraria.Main.invasionSize = 0;

        // 3. Blocked during unfinished sustained attack
        actor.selectedItem = 0;
        Call(demo, "Attack", 1, 30, null, null);
        SendEditPacket(renamedLook, roleLogistics);
        Check(Equals(Property(demo, "Role"), roleCombat),
            "15.2P blocks mode switch during unfinished sustained attack");
        Call(demo, "Stop");

        // 4. Allowed Combat -> Logistics switch: clears combat projectiles, preserves pet projectile & non-combat task!
        Check((bool)Goal("收集5个木材", out _)!, "15.2P start non-combat wood task before Combat->Logistics switch");
        string? woodTaskBeforeSwitch = (string?)Property(tasks, "CurrentGoalId");
        var combatProj = new Projectile { whoAmI = 10, active = true, owner = actor.whoAmI, type = ProjectileID.WoodenArrowFriendly, friendly = true, damage = 12 };
        var petProj = new Projectile { whoAmI = 11, active = true, owner = actor.whoAmI, type = ProjectileID.Puppy, friendly = true, damage = 0 };
        Terraria.Main.projPet[ProjectileID.Puppy] = true;
        Terraria.Main.projectile[10] = combatProj;
        Terraria.Main.projectile[11] = petProj;
        SendEditPacket(renamedLook, roleLogistics);
        Check(Equals(Property(demo, "Role"), roleLogistics) &&
            !combatProj.active && petProj.active &&
            (string?)Property(tasks, "CurrentGoalId") == woodTaskBeforeSwitch,
            "15.2P Combat->Logistics switch clears combat projectiles while preserving non-combat pet and ongoing gathering task");
        // Newly spawned Boss after Combat->Logistics switch immediately uses 1-player HP while pre-switch Boss was untouched
        int postSwitchSavedMode = Terraria.Main.GameMode;
        Terraria.Main.GameMode = GameModeID.Expert;
        var postSwitchBoss = new NPC();
        postSwitchBoss.SetDefaults(NPCID.EyeofCthulhu);
        Terraria.Main.GameMode = postSwitchSavedMode;
        Check(postSwitchBoss.lifeMax == 3640 && postSwitchBoss.statsAreScaledForThisManyPlayers == 1 && bossLifeBefore == 4914,
            "15.2P post-switch Boss uses updated Logistics scaling (3640) while pre-switch Boss stayed at Combat scaling (4914)");
        Order("停止");
        Terraria.Main.projectile[10] = new Projectile();
        Terraria.Main.projectile[11] = new Projectile();

        // --- Profile save/reload & legacy compatibility (no "role" tag -> Combat) & CreateCustomKind Logistics + mirror sync ---
        var roleWorldTag = new Terraria.ModLoader.IO.TagCompound();
        Call(profile, "Capture", actor);
        Call(profile, "SaveWorldData", roleWorldTag);
        Call(profile, "ClearWorld");
        Call(profile, "LoadWorldData", roleWorldTag);
        var restoredLogActor = new Player { whoAmI = 254, active = true };
        string? prepErr = (string?)Call(profile, "Prepare", owner, restoredLogActor, false);
        Check(prepErr == null && Equals(Property(profile, "RestoredRole"), roleLogistics),
            "15.2P SaveWorldData -> LoadWorldData -> Prepare roundtrips Logistics role");

        var legacyNoRoleTag = (Terraria.ModLoader.IO.TagCompound)roleWorldTag.Clone();
        legacyNoRoleTag.GetCompound("profile").Remove("role");
        Call(profile, "ClearWorld");
        Call(profile, "LoadWorldData", legacyNoRoleTag);
        string? legacyPrepErr = (string?)Call(profile, "Prepare", owner, new Player { whoAmI = 254, active = true }, false);
        Check(legacyPrepErr == null && Equals(Property(profile, "RestoredRole"), roleCombat),
            "15.2P legacy profile without role compound defaults cleanly to Combat mode");

        // CreateCustomKind with Logistics role + client mirror StateKind & AppearanceSyncKind sync
        Field(demo, "<Actor>k__BackingField", null);
        Field(probe, "controller", -1);
        Field(probe, "controllerPlayer", null);
        Field(probe, "controllerSocket", null);
        Field(probe, "appearanceRevision", 0);
        Terraria.Main.player[254] = new Player { whoAmI = 254 };
        Call(profile, "ClearWorld");
        owner.position = new Vector2(40 * 16, 40 * 16);
        for (int tx = 30; tx <= 55; tx++)
            for (int ty = 35; ty <= 45; ty++)
                Terraria.Main.tile[tx, ty].ClearTile();
        using (var createLogMs = new MemoryStream())
        {
            using (var w = new BinaryWriter(createLogMs, System.Text.Encoding.UTF8, leaveOpen: true))
            {
                w.Write((byte)12); // CreateCustomKind
                w.Write((byte)1);  // AppearanceProtocolVersion
                Call(appDefault, "Write", w);
                Call(roleLogistics, "Write", w);
            }
            createLogMs.Position = 0;
            using var rd = new BinaryReader(createLogMs);
            Call(probe, "Receive", rd, 0);
        }
        var spawnedLog = (Player?)Property(demo, "Actor");
        Check(spawnedLog != null && Equals(Property(demo, "Role"), roleLogistics) && spawnedLog.active,
            "15.2P CreateCustomKind spawns Logistics AI with active=true and Logistics role");

        using var stateLogMs = new MemoryStream();
        using (var w = new BinaryWriter(stateLogMs, System.Text.Encoding.UTF8, leaveOpen: true))
            Call(probe, "WriteState", w);
        var roleClientProbe = New("MultiplayerProbe");
        int logSlot = spawnedLog!.whoAmI;
        Player savedLogSlot = Terraria.Main.player[logSlot];
        Terraria.Main.player[logSlot] = new Player { whoAmI = logSlot };
        Terraria.Main.netMode = NetmodeID.MultiplayerClient;
        Terraria.Main.myPlayer = 0;
        try
        {
            stateLogMs.Position = 0;
            using var rd = new BinaryReader(stateLogMs);
            Call(roleClientProbe, "Receive", rd, 256);
            Check(Equals(Property(roleClientProbe, "MirrorRole"), roleLogistics) &&
                !(bool)Property(roleClientProbe, "MirrorModeSwitchBlocked")!,
                "15.2P StateKind syncs MirrorRole=Logistics and MirrorModeSwitchBlocked to client");
        }
        finally
        {
            Call(roleClientProbe, "ClearMirror");
            Terraria.Main.player[logSlot] = savedLogSlot;
            Terraria.Main.netMode = NetmodeID.Server;
            Terraria.Main.myPlayer = 255;
        }

        // Restore original fixture actor cleanly.
        Field(demo, "<Actor>k__BackingField", actor);
        Field(demo, "<Role>k__BackingField", roleCombat);
        Terraria.Main.player[actor.whoAmI] = actor;
    }

    // --- 17C: Native fishing & continuous fishing tasks (real tML fishing hooks & bobber lifecycle) ---
    {
        var roleConfigType = asm.GetType("TerrariaPlayerAgent.Common.CompanionRoleConfig")!;
        var roleCombat = roleConfigType.GetField("Combat", all)!.GetValue(null)!;
        var roleLogistics = roleConfigType.GetField("Logistics", all)!.GetValue(null)!;
        Field(demo, "<Actor>k__BackingField", actor);
        Field(demo, "<Role>k__BackingField", roleCombat);
        Terraria.Main.player[actor.whoAmI] = actor;
        actor.active = true;
        actor.dead = false;
        actor.statLife = actor.statLifeMax = actor.statLifeMax2 = 100;
        actor.statMana = actor.statManaMax = actor.statManaMax2 = 20;
        owner.active = true;
        owner.dead = false;
        Field(probe, "controller", 0);
        Field(probe, "controllerPlayer", owner);
        Field(probe, "controllerSocket", Netplay.Clients[0].Socket);
        Field(probe, "controllerToken", "fixture");
        Order("停止");
        Call(tasks, "ClearWorldState");
        Field(tasks, "holdFireGeneration", -1);
        Field(tasks, "protectedNpc", null);

        // Initialize minimal Main.instance + ChumBucketProjectileHelper + worldSurface + anglerQuestItemNetIDs
        // so Terraria's REAL Projectile.GetFishingPondState & Projectile.FishingCheck run unmodified.
        if (Terraria.Main.instance == null)
            Terraria.Main.instance = (Terraria.Main)RuntimeHelpers.GetUninitializedObject(typeof(Terraria.Main));
        var chumField = typeof(Terraria.Main).GetField("ChumBucketProjectileHelper", all);
        if (chumField != null && chumField.GetValue(Terraria.Main.instance) == null)
            chumField.SetValue(Terraria.Main.instance, new Terraria.GameContent.ChumBucketProjectileHelper());
        Terraria.Main.worldSurface = 80;
        Terraria.Main.rockLayer = 100;
        Terraria.Main.hardMode = false;
        Terraria.Main.dayTime = true;
        Terraria.Main.time = 10000;
        Terraria.Main.raining = false;
        Terraria.Main.bloodMoon = false;
        Terraria.Main.anglerQuestFinished = false;
        Terraria.Main.anglerQuest = 0;
        if (Terraria.Main.anglerQuestItemNetIDs == null || Terraria.Main.anglerQuestItemNetIDs.Length == 0)
            Terraria.Main.anglerQuestItemNetIDs = new int[] { ItemID.Batfish };

        // Clear NPCs, projectiles, ground items, chests
        for (int i = 0; i < Terraria.Main.maxNPCs; i++) Terraria.Main.npc[i] = new NPC { whoAmI = i };
        for (int i = 0; i < Terraria.Main.maxProjectiles; i++) Terraria.Main.projectile[i] = new Projectile { whoAmI = i };
        for (int i = 0; i < Terraria.Main.maxItems; i++) Terraria.Main.item[i] = new Item();
        for (int i = 0; i < Terraria.Main.maxChests; i++) Terraria.Main.chest[i] = null!;

        // Helper to build a dry shore (x=25..42, y=42) and configurable pond (x=43..43+w-1, y=42..42+h-1)
        void BuildFishingArena(int pondWidth, int pondHeight, int liquidType)
        {
            for (int x = 15; x <= 75; x++)
            for (int y = 25; y <= 65; y++)
            {
                Terraria.Main.tile[x, y].ClearEverything();
            }
            // Dry shore floor at y = 42, x = 20..42
            for (int x = 20; x <= 42; x++)
            for (int y = 42; y <= 60; y++)
            {
                var t = Terraria.Main.tile[x, y];
                t.HasTile = true;
                t.TileType = TileID.Dirt;
            }
            // Basin walls & bottom around pond x = 43..43+pondWidth-1, y = 42..42+pondHeight-1
            int rightWall = 43 + pondWidth;
            int bottomFloor = 42 + pondHeight;
            for (int x = 43; x < rightWall; x++)
            {
                for (int y = 42; y < bottomFloor; y++)
                {
                    var t = Terraria.Main.tile[x, y];
                    t.LiquidAmount = 255;
                    t.LiquidType = liquidType;
                }
                var b = Terraria.Main.tile[x, bottomFloor];
                b.HasTile = true;
                b.TileType = TileID.Dirt;
            }
            for (int y = 42; y <= bottomFloor; y++)
            {
                var rw = Terraria.Main.tile[rightWall, y];
                rw.HasTile = true;
                rw.TileType = TileID.Dirt;
            }
            actor.position = new Vector2(40 * 16f, 42 * 16f - actor.height);
            actor.velocity = Vector2.Zero;
            owner.position = new Vector2(36 * 16f, 42 * 16f - owner.height);
            owner.velocity = Vector2.Zero;
        }

        void ClearActorBag()
        {
            for (int i = 0; i < 58; i++) actor.inventory[i] = new Item();
            actor.selectedItem = 0;
            actor.itemAnimation = 0;
            actor.itemTime = 0;
            actor.reuseDelay = 0;
            actor.fishingSkill = 0;
            actor.accFishingLine = false;
            actor.accTackleBox = false;
            actor.accLavaFishing = false;
            actor.cratePotion = false;
            actor.sonarPotion = false;
            actor.usedGummyWorm = false;
            actor.overrideFishingBobber = -1;
            for (int b = 0; b < actor.buffType.Length; b++) { actor.buffType[b] = 0; actor.buffTime[b] = 0; }
        }

        void TickFishingFrame()
        {
            gameTick.SetValue(null, Terraria.Main.GameUpdateCount + 1);
            Call(tasks, "UpdateOwnershipAndCompanion");
            Call(tasks, "Advance");
            Call(demo, "PreUpdatePlayers");
            // Advance native ItemCheck + cooldowns on actor
            if (actor.itemAnimation > 0) actor.itemAnimation--;
            if (actor.itemTime > 0) actor.itemTime--;
            if (actor.reuseDelay > 0) actor.reuseDelay--;
            actor.ItemCheck();
            if (!actor.controlUseItem) actor.releaseUseItem = true;
            // Advance all active projectiles via native Projectile.Update (runs real AI_061_FishingBobber, wet, FishingCheck, Kill -> GiveItemToPlayer!)
            for (int i = 0; i < Terraria.Main.maxProjectiles; i++)
            {
                Projectile p = Terraria.Main.projectile[i];
                if (p.active) p.Update(i);
            }
            // Keep actor grounded on dry shore if no horizontal/vertical move is active
            if (actor.velocity != Vector2.Zero)
            {
                actor.velocity = Collision.TileCollision(actor.position, actor.velocity, actor.width, actor.height);
                actor.position += actor.velocity;
                actor.velocity.X *= 0.8f;
                if (MathF.Abs(actor.velocity.X) < 0.05f) actor.velocity.X = 0f;
                actor.velocity.Y = 0f;
            }
        }

        // --- 17C.A: Resource, bait, pond size, lava capability, and deterministic target pre-checks ---
        BuildFishingArena(12, 10, LiquidID.Water); // 120 water tiles >= 75
        ClearActorBag();
        // Use reflection helper with out string
        bool TryFishGoal(string text, out string reply)
        {
            object?[] a = [0, text, ""];
            bool ok = (bool)tasks.GetType().GetMethod("QueueGoal", all)!.Invoke(tasks, a)!;
            reply = (string)a[2]!;
            return ok;
        }
        object? ReadField(object target, string name) => target.GetType().GetField(name, all)!.GetValue(target);
        Check(!TryFishGoal("去附近的水池钓鱼", out string rNoRod) && rNoRod.Contains("鱼竿"),
            "17C no fishing rod rejected with clear reason");

        actor.inventory[0].SetDefaults(ItemID.WoodFishingPole);
        Check(!TryFishGoal("去附近的水池钓鱼", out string rNoBait) && rNoBait.Contains("鱼饵"),
            "17C rod without bait rejected with clear reason");

        actor.inventory[54].SetDefaults(ItemID.TruffleWorm);
        actor.inventory[54].stack = 1;
        Check(!TryFishGoal("去附近的水池钓鱼", out string rTruffle) && rTruffle.Contains("松露虫"),
            "17C Truffle Worm in first bait slot rejected for normal fishing");

        actor.inventory[54].SetDefaults(ItemID.MasterBait);
        actor.inventory[54].stack = 20;
        Check(TryFishGoal("钓鱼状态", out string rStatus) && rStatus.Contains("有效渔力") && rStatus.Contains("水"),
            "17C read-only 钓鱼状态 reports rod, bait, effective power, and liquid");

        // Too-small pond (< 75 tiles)
        BuildFishingArena(6, 5, LiquidID.Water); // 30 tiles < 75
        Check(!TryFishGoal("去附近的水池钓鱼", out string rSmallPond) && rSmallPond.Contains("过小"),
            "17C pond below native 75-tile threshold rejected");

        // Lava-only pond: rejected without lava gear, accepted with accLavaFishing!
        BuildFishingArena(12, 10, LiquidID.Lava);
        Check(!TryFishGoal("去附近的水池钓鱼", out string rLavaDenied) && rLavaDenied.Contains("岩浆"),
            "17C lava pond without lava fishing capability rejected");
        actor.accLavaFishing = true;
        Check(TryFishGoal("去附近的水池钓鱼", out string rLavaAllowed) && rLavaAllowed.Contains("岩浆"),
            "17C lava pond accepted when native accLavaFishing is active");
        Order("停止");
        actor.accLavaFishing = false;

        // Deterministic infeasible targets: quest fish without Angler, Hardmode crate in Pre-Hardmode
        BuildFishingArena(12, 10, LiquidID.Water);
        Check(!TryFishGoal("帮我钓1条蝙蝠鱼", out string rQuestNoAngler) && rQuestNoAngler.Contains("渔夫"),
            "17C quest fish rejected deterministically when no Angler exists");
        Check(!TryFishGoal("帮我钓1个珍珠木匣", out string rHardCrate) && rHardCrate.Contains("困难模式"),
            "17C Hardmode crate rejected deterministically in Pre-Hardmode");

        // --- 17C.B: Full native Cast -> Wet -> Bite -> Reel -> Catch Settlement + Multi-catch ---
        BuildFishingArena(12, 10, LiquidID.Water);
        ClearActorBag();
        actor.inventory[0].SetDefaults(ItemID.GoldenFishingRod);
        actor.inventory[54].SetDefaults(ItemID.MasterBait);
        actor.inventory[54].stack = 20;
        actor.accFishingLine = true; // prevent random 1/7 line snap during basic lifecycle test
        actor.accTackleBox = true;   // test native bait saving probability!
        int baitBefore = actor.inventory[54].stack;
        Check(TryFishGoal("帮我钓3件渔获", out string rStart3), "17C accepted multi-catch goal 帮我钓3件渔获");

        bool sawRealBobber = false;
        bool sawWetBobber = false;
        bool sawNativeBite = false;
        for (int tick = 0; tick < 8000; tick++)
        {
            TickFishingFrame();
            for (int i = 0; i < Terraria.Main.maxProjectiles; i++)
            {
                Projectile p = Terraria.Main.projectile[i];
                if (p.active && p.bobber && p.owner == actor.whoAmI)
                {
                    sawRealBobber = true;
                    if (p.wet) sawWetBobber = true;
                    if (p.ai[0] == 0f && p.ai[1] < 0f && p.localAI[1] != 0f) sawNativeBite = true;
                }
            }
            if (Property(tasks, "CurrentGoalId") == null) break;
        }
        int totalCaughtInBag = 0;
        for (int i = 1; i < 50; i++)
            if (!actor.inventory[i].IsAir && actor.inventory[i].stack > 0)
                totalCaughtInBag += actor.inventory[i].stack;
        int baitAfter = actor.inventory[54].stack;
        int baitConsumed = baitBefore - baitAfter;
        var lastWorkJson = JsonSerializer.Serialize(ReadField(tasks, "lastWorldWork"));
        Check(sawRealBobber && sawWetBobber && sawNativeBite,
            "17C real native bobber spawned via ItemCheck_Shoot, entered water, and got native FishingCheck bite");
        Check(Property(tasks, "CurrentGoalId") == null && totalCaughtInBag >= 3 && lastWorkJson.Contains("\"status\":\"succeeded\""),
            $"17C 3-catch fishing task completed natively with real items in backpack (caught={totalCaughtInBag})");
        Check(baitConsumed >= 0 && baitConsumed <= 3,
            $"17C bait consumption followed native PickAndConsumeBait rules (consumed={baitConsumed}/3)");

        // Also verify bait consumption occurs naturally with low-power Worm without Tackle Box
        ClearActorBag();
        actor.inventory[0].SetDefaults(ItemID.GoldenFishingRod);
        actor.inventory[54].SetDefaults(ItemID.Worm); // 25% bait power, no Tackle Box -> ~1/5.17 chance per catch
        actor.inventory[54].stack = 20;
        actor.accFishingLine = true;
        actor.accTackleBox = false;
        int wormBefore = actor.inventory[54].stack;
        Check(TryFishGoal("帮我钓8件渔获", out _), "17C accepted 8-catch Worm bait consumption check");
        for (int tick = 0; tick < 20000 && Property(tasks, "CurrentGoalId") != null; tick++)
            TickFishingFrame();
        int wormConsumed = wormBefore - actor.inventory[54].stack;
        Check(Property(tasks, "CurrentGoalId") == null && wormConsumed >= 1 && wormConsumed < 8,
            $"17C Worm bait consumed probabilistically via native PickAndConsumeBait (consumed={wormConsumed}/8, neither 0 nor forced 8/8)");

        // --- 17C.C: Chest delivery after fishing (deposits only caught items, preserves favorited items) ---
        BuildFishingArena(12, 10, LiquidID.Water);
        ClearActorBag();
        actor.inventory[0].SetDefaults(ItemID.GoldenFishingRod);
        actor.inventory[1].SetDefaults(ItemID.Wood);
        actor.inventory[1].stack = 10;
        actor.inventory[1].favorited = true; // Must NOT be deposited!
        actor.inventory[54].SetDefaults(ItemID.MasterBait);
        actor.inventory[54].stack = 10;
        actor.accFishingLine = true;
        // Place a real 2x2 chest on the shore at (38, 40)
        for (int cx = 0; cx < 2; cx++)
        for (int cy = 0; cy < 2; cy++)
        {
            var ct = Terraria.Main.tile[38 + cx, 40 + cy];
            ct.HasTile = true;
            ct.TileType = TileID.Containers;
            ct.TileFrameX = (short)(cx * 18);
            ct.TileFrameY = (short)(cy * 18);
        }
        Terraria.Main.chest[0] = new Chest { x = 38, y = 40, name = "材料箱" };
        for (int s = 0; s < 40; s++) Terraria.Main.chest[0].item[s] = new Item();

        Check(TryFishGoal("fish any 1 chest 材料箱", out string rChestStart),
            "17C accepted fishing + chest delivery goal");
        for (int tick = 0; tick < 5000 && Property(tasks, "CurrentGoalId") != null; tick++)
            TickFishingFrame();
        int depositedInChest = 0;
        for (int s = 0; s < 40; s++)
            if (!Terraria.Main.chest[0].item[s].IsAir)
                depositedInChest += Terraria.Main.chest[0].item[s].stack;
        Check(Property(tasks, "CurrentGoalId") == null && depositedInChest >= 1 &&
            actor.inventory[1].type == ItemID.Wood && actor.inventory[1].stack == 10 && actor.inventory[1].favorited,
            $"17C fishing catches deposited into 材料箱 (count={depositedInChest}) while favorited Wood stayed untouched");
        Terraria.Main.chest[0] = null!;

        // --- 17C.D: Full backpack native ground overflow ---
        BuildFishingArena(12, 10, LiquidID.Water);
        ClearActorBag();
        actor.inventory[0].SetDefaults(ItemID.GoldenFishingRod);
        for (int i = 1; i < 50; i++) { actor.inventory[i].SetDefaults(ItemID.StoneBlock); actor.inventory[i].stack = 9999; }
        actor.inventory[54].SetDefaults(ItemID.MasterBait);
        actor.inventory[54].stack = 10;
        actor.accFishingLine = true;
        for (int i = 0; i < Terraria.Main.maxItems; i++) Terraria.Main.item[i] = new Item();
        Check(TryFishGoal("帮我钓1件渔获", out _), "17C accepted fishing with full backpack");
        for (int tick = 0; tick < 5000 && Property(tasks, "CurrentGoalId") != null; tick++)
            TickFishingFrame();
        int groundOverflowCount = 0;
        for (int i = 0; i < Terraria.Main.maxItems; i++)
            if (Terraria.Main.item[i] is { active: true, IsAir: false, stack: > 0 })
                groundOverflowCount += Terraria.Main.item[i].stack;
        var overflowWorkJson = JsonSerializer.Serialize(ReadField(tasks, "lastWorldWork"));
        Check(groundOverflowCount >= 1 && overflowWorkJson.Contains("\"totalOverflowItems\":"),
            $"17C full backpack produced native ground overflow (ground={groundOverflowCount}) and recorded overflow evidence");
        for (int i = 0; i < Terraria.Main.maxItems; i++) Terraria.Main.item[i] = new Item();

        // --- 17C.E: Stop mid-bite cancels bobber, prevents late settlement, preserves completed catches ---
        BuildFishingArena(12, 10, LiquidID.Water);
        ClearActorBag();
        actor.inventory[0].SetDefaults(ItemID.GoldenFishingRod);
        actor.inventory[54].SetDefaults(ItemID.MasterBait);
        actor.inventory[54].stack = 10;
        actor.accFishingLine = true;
        Check(TryFishGoal("先钓鱼，等我叫你再停止", out _), "17C accepted continuous fishing task");
        Projectile? midBiteBobber = null;
        for (int tick = 0; tick < 4000; tick++)
        {
            TickFishingFrame();
            for (int i = 0; i < Terraria.Main.maxProjectiles; i++)
            {
                Projectile p = Terraria.Main.projectile[i];
                if (p.active && p.bobber && p.owner == actor.whoAmI && p.wet)
                {
                    midBiteBobber = p;
                    break;
                }
            }
            if (midBiteBobber != null) break;
        }
        Check(midBiteBobber != null && midBiteBobber.active, "17C continuous fishing launched wet bobber");
        // Simulate an un-reeled catch waiting on bobber, then player says 停止!
        midBiteBobber!.ai[1] = ItemID.Bass;
        int bassBeforeStop = Enumerable.Range(0, 50).Where(s => actor.inventory[s].type == ItemID.Bass).Sum(s => actor.inventory[s].stack);
        Order("停止");
        int bassAfterStop = Enumerable.Range(0, 50).Where(s => actor.inventory[s].type == ItemID.Bass).Sum(s => actor.inventory[s].stack);
        // Attempt a stale/late GiveItemToPlayer on the cancelled bobber: must be blocked!
        typeof(Projectile).GetMethod("AI_061_FishingBobber_GiveItemToPlayer", all)!
            .Invoke(midBiteBobber, new object[] { actor, ItemID.Bass });
        int bassAfterLate = Enumerable.Range(0, 50).Where(s => actor.inventory[s].type == ItemID.Bass).Sum(s => actor.inventory[s].stack);
        Check(!midBiteBobber.active && bassAfterStop == bassBeforeStop && bassAfterLate == bassBeforeStop,
            "17C player stop clears bobber without awarding unhooked catch and blocks stale/duplicate settlement");

        // --- 17C.F: 16DE safety pause on enemy approach -> retract bobber -> resume same order -> finish ---
        BuildFishingArena(12, 10, LiquidID.Water);
        ClearActorBag();
        actor.inventory[0].SetDefaults(ItemID.GoldenFishingRod);
        actor.inventory[1].SetDefaults(ItemID.WoodenSword);
        actor.inventory[54].SetDefaults(ItemID.MasterBait);
        actor.inventory[54].stack = 15;
        actor.accFishingLine = true;
        Check(TryFishGoal("帮我钓2件渔获", out _), "17C started 2-catch order for 16DE safety pause/resume test");
        string? fishingGoalId = (string?)Property(tasks, "CurrentGoalId");
        // Wait until first bobber enters water
        Projectile? pausedBobber = null;
        for (int tick = 0; tick < 600 && pausedBobber == null; tick++)
        {
            TickFishingFrame();
            for (int i = 0; i < Terraria.Main.maxProjectiles; i++)
                if (Terraria.Main.projectile[i] is { active: true, bobber: true, wet: true } p && p.owner == actor.whoAmI)
                { pausedBobber = p; break; }
        }
        Check(pausedBobber != null, "17C bobber active in water before enemy appears");
        NPC CreateFixtureSlime(int slot, Vector2 pos, Vector2 velocity)
        {
            var s = new NPC { whoAmI = slot };
            s.SetDefaults(NPCID.BlueSlime);
            s.active = true;
            s.life = s.lifeMax = 50;
            s.damage = 10;
            s.position = pos;
            s.velocity = velocity;
            var hitProbe = (Terraria.ModLoader.GlobalNPC)New("CombatHitProbe");
            typeof(Terraria.ModLoader.GlobalType<Terraria.ModLoader.GlobalNPC>).GetProperty("PerEntityIndex", all)!
                .SetValue(hitProbe, (short)0);
            Field(s, "_globals", new[] { hitProbe });
            Call(hitProbe, "OnSpawn", s, null);
            return Terraria.Main.npc[slot] = s;
        }
        // Spawn approaching hostile BlueSlime right next to AI
        CreateFixtureSlime(0, actor.Center + new Vector2(-28f, 0f) - new Vector2(16f, 12f), new Vector2(2f, 0f));
        TickFishingFrame();
        Check(!pausedBobber!.active && (string?)Property(tasks, "CurrentGoalId") == fishingGoalId,
            "17C enemy approach paused fishing via 16DE SafetyPause, retracted waiting bobber, and kept order alive");
        // Clear enemy and advance past 90-tick safety window -> order resumes and finishes 2/2!
        Terraria.Main.npc[0] = new NPC { whoAmI = 0 };
        for (int tick = 0; tick < 8000 && Property(tasks, "CurrentGoalId") != null; tick++)
            TickFishingFrame();
        var resumedWorkJson = JsonSerializer.Serialize(ReadField(tasks, "lastWorldWork"));
        Check(Property(tasks, "CurrentGoalId") == null && resumedWorkJson.Contains("\"status\":\"succeeded\""),
            "17C after danger cleared, same fishing order resumed and completed natively");

        // --- 17C.G: Logistics mode fishes normally AND never gains attack permission when enemy approaches ---
        BuildFishingArena(12, 10, LiquidID.Water);
        ClearActorBag();
        Field(demo, "<Role>k__BackingField", roleLogistics);
        actor.inventory[0].SetDefaults(ItemID.GoldenFishingRod);
        actor.inventory[1].SetDefaults(ItemID.WoodenSword);
        actor.inventory[54].SetDefaults(ItemID.MasterBait);
        actor.inventory[54].stack = 10;
        actor.accFishingLine = true;
        Check(TryFishGoal("帮我钓1件渔获", out _), "17C Logistics role accepted fishing goal");
        Projectile? logBobber = null;
        for (int tick = 0; tick < 600 && logBobber == null; tick++)
        {
            TickFishingFrame();
            for (int i = 0; i < Terraria.Main.maxProjectiles; i++)
                if (Terraria.Main.projectile[i] is { active: true, bobber: true, wet: true } p && p.owner == actor.whoAmI)
                { logBobber = p; break; }
        }
        Check(logBobber != null, "17C Logistics role cast bobber into water");
        // Spawn approaching enemy near Logistics AI while fishing -> must pause & retract bobber, NEVER attack!
        CreateFixtureSlime(0, actor.Center + new Vector2(-28f, 0f) - new Vector2(16f, 12f), new Vector2(2f, 0f));
        bool logisticsAttacked = false;
        for (int tick = 0; tick < 20; tick++)
        {
            TickFishingFrame();
            if ((bool)Property(demo, "AttackInputActive")!) logisticsAttacked = true;
        }
        Check(!logBobber!.active && !logisticsAttacked && !(bool)Property(demo, "CanParticipateInCombat")!,
            "17C Logistics AI paused fishing and retracted bobber on enemy approach without ever gaining attack permission");
        // Clear enemy -> Logistics AI resumes and completes the 1-catch fishing task!
        Terraria.Main.npc[0] = new NPC { whoAmI = 0 };
        for (int tick = 0; tick < 5000 && Property(tasks, "CurrentGoalId") != null; tick++)
            TickFishingFrame();
        var logWorkJson = JsonSerializer.Serialize(ReadField(tasks, "lastWorldWork"));
        Check(Property(tasks, "CurrentGoalId") == null && logWorkJson.Contains("\"status\":\"succeeded\""),
            "17C Logistics AI resumed and completed native fishing catch after danger cleared");

        // Restore Combat role cleanly
        Field(demo, "<Role>k__BackingField", roleCombat);
        Order("停止");
    }

    // ==================== MP1: Multi-Human Architecture, Permissions, Late-Join Sync & Slot Reuse Safety ====================
    {
        Console.WriteLine("--- MP1 Multi-Human & Slot Reuse Regression ---");
        var roleCombat = Activator.CreateInstance(asm.GetType("TerrariaPlayerAgent.Common.CompanionRoleConfig")!,
            Enum.Parse(asm.GetType("TerrariaPlayerAgent.Common.CompanionRoleMode")!, "Combat"), true, true)!;
        var roleLogistics = Activator.CreateInstance(asm.GetType("TerrariaPlayerAgent.Common.CompanionRoleConfig")!,
            Enum.Parse(asm.GetType("TerrariaPlayerAgent.Common.CompanionRoleMode")!, "Logistics"), false, false)!;

        // Clean helper for reading private fields and sending RequestKind packets
        object? GetField(object target, string name) => target.GetType().GetField(name, all)!.GetValue(target);

        void SendProbeRequest(int senderSlot, string action, int value = 0)
        {
            using var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms, System.Text.Encoding.UTF8, leaveOpen: true))
            {
                w.Write((byte)1); // RequestKind
                w.Write(action);
                w.Write(value);
            }
            ms.Position = 0;
            using var rd = new BinaryReader(ms);
            Call(probe, "Receive", rd, senderSlot);
        }

        List<string> ReadReplyPackets(List<byte[]> packets)
        {
            var replies = new List<string>();
            foreach (byte[] raw in packets)
            {
                if (raw.Length < 5) continue;
                using var ms = new MemoryStream(raw);
                using var r = new BinaryReader(ms);
                r.ReadUInt16(); // packet length
                byte msgType = r.ReadByte();
                if (msgType != MessageID.ModPacket) continue;
                r.ReadByte(); // mod netID (1 byte when NetModCount < 256)
                byte kind = r.ReadByte();
                if (kind == 3) // ReplyKind
                    replies.Add(r.ReadString());
            }
            return replies;
        }

        List<byte> ReadModPacketKinds(List<byte[]> packets)
        {
            var kinds = new List<byte>();
            foreach (byte[] raw in packets)
            {
                if (raw.Length < 5) continue;
                using var ms = new MemoryStream(raw);
                using var r = new BinaryReader(ms);
                r.ReadUInt16();
                byte msgType = r.ReadByte();
                if (msgType != MessageID.ModPacket) continue;
                r.ReadByte();
                kinds.Add(r.ReadByte());
            }
            return kinds;
        }

        // Save original player[0..2] & client states to keep fixture clean
        var hostSock = new RecordingLocalhostSocket();
        var guestSock = new RecordingRemoteSocket("198.51.100.20");
        var remoteHostSock = new RecordingRemoteSocket("198.51.100.10");

        var human0 = Terraria.Main.player[0];
        human0.active = true; human0.dead = false; human0.name = "HostPlayer";
        human0.position = new Vector2(40 * 16, 40 * 16);
        var human1 = Terraria.Main.player[1];
        human1.active = true; human1.dead = false; human1.name = "GuestPlayer";
        human1.position = new Vector2(44 * 16, 40 * 16);
        for (int tx = 30; tx <= 55; tx++)
            for (int ty = 35; ty <= 45; ty++)
                Terraria.Main.tile[tx, ty].ClearTile();

        // Clear any active actor & profile to test fresh 2-human Host & Play spawn
        Call(demo, "Remove");
        Call(probe, "ResetController");
        Call(profile, "ClearWorld");
        Netplay.Clients[0].State = 10; Netplay.Clients[0].IsActive = true; Netplay.Clients[0].Socket = hostSock;
        Netplay.Clients[1].State = 10; Netplay.Clients[1].IsActive = true; Netplay.Clients[1].Socket = guestSock;
        Netplay.Clients[2].State = 0; Netplay.Clients[2].IsActive = false; Netplay.Clients[2].Socket = null;

        // --- MP1.1: Host & Play 2-human permissions (guest cannot spawn or inspect llm.json; host can spawn with 2 humans connected) ---
        guestSock.Packets.Clear();
        SendProbeRequest(1, "llm_status");
        var guestLlmReplies = ReadReplyPackets(guestSock.Packets);
        Check(guestLlmReplies.Any(r => r.Contains("仅房主或服务端本机管理员")) &&
              !guestLlmReplies.Any(r => r.Contains("llm.json")),
            "MP1.1 Host & Play guest cannot inspect server llm.json config or paths");

        guestSock.Packets.Clear();
        SendProbeRequest(1, "spawn_new");
        Check(Property(demo, "Actor") == null &&
              ReadReplyPackets(guestSock.Packets).Any(r => r.Contains("仅房主或服务端本机管理员")),
            "MP1.1 Host & Play guest cannot hijack AI spawn before host");

        hostSock.Packets.Clear();
        SendProbeRequest(0, "spawn_new");
        var mpActor = (Player?)Property(demo, "Actor");
        Check(mpActor != null && mpActor.active && mpActor.whoAmI == 254 &&
              (int)Property(probe, "ControllerSlot")! == 0 &&
              (string?)Property(profile, "ActorId") != null,
            "MP1.1 Host & Play host spawns AI profile even with 2 active humans connected");

        // --- MP1.2: Multi-human access control, read-only status/chat, and concurrent commands ---
        object?[] hostGoalArgs = [0, "原地等候", null];
        Check((bool)tasks.GetType().GetMethod("QueueGoal", all)!.Invoke(tasks, hostGoalArgs)!,
            "MP1.2 controller accepts task in 2-human world");
        long revBeforeGuest = (long)Property(demo, "StopRevision")!;
        string? statusBeforeGuest = (string?)Property(tasks, "CompanionStatus");

        // Guest attempts goal write, stop, team change, remove, edit appearance -> ALL rejected on server
        object?[] guestGoalArgs = [1, "跟随我", null];
        bool guestGoalAccepted = (bool)tasks.GetType().GetMethod("QueueGoal", all)!.Invoke(tasks, guestGoalArgs)!;
        Check(!guestGoalAccepted && (long)Property(demo, "StopRevision")! == revBeforeGuest &&
              (string?)Property(tasks, "CompanionStatus") == statusBeforeGuest,
            "MP1.2 unauthorized guest goal rejected without touching controller task or StopRevision");

        guestSock.Packets.Clear();
        SendProbeRequest(1, "stop");
        SendProbeRequest(1, "team", 3);
        SendProbeRequest(1, "remove");
        Check(Property(demo, "Actor") != null && mpActor!.team == 0 &&
              (long)Property(demo, "StopRevision")! == revBeforeGuest &&
              (string?)Property(tasks, "CompanionStatus") == statusBeforeGuest,
            "MP1.2 unauthorized guest stop/team/remove packets rejected on server");

        // Guest status query works read-only and reports controller name
        guestSock.Packets.Clear();
        SendProbeRequest(1, "status");
        var guestStatusReplies = ReadReplyPackets(guestSock.Packets);
        Check(guestStatusReplies.Any(r => r.Contains("HostPlayer") && r.Contains("原地等候")),
            "MP1.2 guest /tpamp status works read-only and reports current controller without interrupting task");

        // Guest read-only role/status chat query works; ordinary chat refused politely without touching LLM/conversation
        object? convBeforeGuestChat = GetField(bridge, "conversation");
        string guestRoleChat = (string)Call(bridge, "QueueChat", 1, "你现在是什么模式？")!;
        string guestOrdinaryChat = (string)Call(bridge, "QueueChat", 1, "你好呀")!;
        Check(guestRoleChat.Contains("战斗队友") && guestOrdinaryChat.Contains("HostPlayer") &&
              ReferenceEquals(GetField(bridge, "conversation"), convBeforeGuestChat) &&
              (string?)Property(tasks, "CompanionStatus") == statusBeforeGuest,
            $"MP1.2 guest chat answers read-only mode query and politely declines ordinary LLM chat without interfering with controller (role={guestRoleChat}, ord={guestOrdinaryChat})");

        // --- MP1.3: Late-join SyncOnePlayer protection & multi-client mirror sync ---
        bool playerDisconnectFired = false;
        var origSyncOneHook = new On_NetMessage.hook_SyncOnePlayer((orig, plr, toWho, fromWho) =>
            Call(probe, "ProtectVirtualSlotSync", orig, plr, toWho, fromWho));
        On_NetMessage.SyncOnePlayer += origSyncOneHook;
        try
        {
            hostSock.Packets.Clear();
            guestSock.Packets.Clear();
            // Simulate vanilla SyncConnectedPlayer calling SyncOnePlayer(aiSlot, guestSlot=1, -1)
            typeof(NetMessage).GetMethod("SyncOnePlayer", all)!.Invoke(null, [mpActor!.whoAmI, 1, -1]);
            var guestJoinKinds = ReadModPacketKinds(guestSock.Packets);
            bool hostGotPlayerActiveZero = hostSock.Packets.Any(raw =>
                raw.Length >= 5 && raw[2] == MessageID.PlayerActive && raw[3] == (byte)mpActor.whoAmI && raw[4] == 0);
            Check(!hostGotPlayerActiveZero && !playerDisconnectFired &&
                  guestJoinKinds.Contains(11) && guestJoinKinds.Contains(5),
                "MP1.3 late-join SyncOnePlayer suppresses bogus PlayerActive(false)/PlayerDisconnect and pushes Appearance+State directly to joining client");
        }
        finally
        {
            On_NetMessage.SyncOnePlayer -= origSyncOneHook;
        }

        // Verify both Controller (client 0) and Observer (client 1) build active mirrors with proper CanControlActor
        var client0Probe = New("MultiplayerProbe");
        var client1Probe = New("MultiplayerProbe");
        using var mpStateMs = new MemoryStream();
        using (var w = new BinaryWriter(mpStateMs, System.Text.Encoding.UTF8, leaveOpen: true))
            Call(probe, "WriteState", w);
        using var mpAppMs = new MemoryStream();
        using (var w = new BinaryWriter(mpAppMs, System.Text.Encoding.UTF8, leaveOpen: true))
            Call(probe, "WriteAppearance", w, mpActor!);

        Player savedServerAiSlot = Terraria.Main.player[mpActor!.whoAmI];
        int savedNetMode = Terraria.Main.netMode;
        int savedMyPlayer = Terraria.Main.myPlayer;
        try
        {
            Terraria.Main.netMode = NetmodeID.MultiplayerClient;

            // Client 0 (controller)
            Terraria.Main.myPlayer = 0;
            Terraria.Main.player[mpActor.whoAmI] = new Player { whoAmI = mpActor.whoAmI };
            mpStateMs.Position = 0;
            using (var r = new BinaryReader(mpStateMs, System.Text.Encoding.UTF8, leaveOpen: true))
                Call(client0Probe, "Receive", r, 255);
            mpAppMs.Position = 0;
            using (var r = new BinaryReader(mpAppMs, System.Text.Encoding.UTF8, leaveOpen: true))
                Call(client0Probe, "Receive", r, 255);
            Check((bool)Property(client0Probe, "HasActor")! && (bool)Property(client0Probe, "CanControlActor")! &&
                  Terraria.Main.player[mpActor.whoAmI].active,
                "MP1.3 controller client mirror is active with CanControlActor=true");

            // Client 1 (observer)
            Terraria.Main.myPlayer = 1;
            Terraria.Main.player[mpActor.whoAmI] = new Player { whoAmI = mpActor.whoAmI };
            mpStateMs.Position = 0;
            using (var r = new BinaryReader(mpStateMs, System.Text.Encoding.UTF8, leaveOpen: true))
                Call(client1Probe, "Receive", r, 255);
            mpAppMs.Position = 0;
            using (var r = new BinaryReader(mpAppMs, System.Text.Encoding.UTF8, leaveOpen: true))
                Call(client1Probe, "Receive", r, 255);
            Check((bool)Property(client1Probe, "HasActor")! && !(bool)Property(client1Probe, "CanControlActor")! &&
                  Terraria.Main.player[mpActor.whoAmI].active,
                "MP1.3 observer client mirror is active with CanControlActor=false");
        }
        finally
        {
            Terraria.Main.netMode = savedNetMode;
            Terraria.Main.myPlayer = savedMyPlayer;
            Terraria.Main.player[mpActor.whoAmI] = savedServerAiSlot;
        }

        // --- MP1.3b: Controller disconnect -> cleanup + profile capture; reconnect in DIFFERENT slot (slot 2) -> restores same AI ---
        string savedActorId = (string)Property(profile, "ActorId")!;
        int revBeforeDisconnect = (int)GetField(probe, "appearanceRevision")!;
        Netplay.Clients[0].State = 0;
        Netplay.Clients[0].IsActive = false;
        human0.active = false;
        Call(probe, "PreUpdatePlayers");
        Check(Property(demo, "Actor") == null && !(bool)Property(probe, "ControllerValid")! &&
              (int)Property(probe, "ControllerSlot")! == -1 &&
              GetField(probe, "controllerToken") == null &&
              (bool)Property(profile, "HasSavedProfile")!,
            "MP1.3b controller disconnect cleanly cancels tasks, captures profile, removes AI, and clears controller bindings");

        // Reconnect host in slot 2 (new slot + new socket) while guest is still online in slot 1!
        var reconnectedHostSock = new RecordingLocalhostSocket();
        var human2 = Terraria.Main.player[2];
        human2.active = true; human2.dead = false; human2.name = "HostPlayer";
        human2.position = new Vector2(40 * 16, 40 * 16);
        Netplay.Clients[2].State = 10; Netplay.Clients[2].IsActive = true; Netplay.Clients[2].Socket = reconnectedHostSock;
        SendProbeRequest(2, "spawn");
        var restoredActor = (Player?)Property(demo, "Actor");
        Check(restoredActor != null && (int)Property(probe, "ControllerSlot")! == 2 &&
              (string?)Property(profile, "ActorId") == savedActorId &&
              (int)GetField(probe, "appearanceRevision")! > revBeforeDisconnect,
            "MP1.3b reconnected host in new slot restores same AI profile with strictly higher appearanceRevision");

        // --- MP1.4: Dedicated Server mode (remote clients only, no localhost host) ---
        Call(demo, "Remove");
        Call(probe, "ResetController");
        Netplay.Clients[2].State = 0; Netplay.Clients[2].IsActive = false; Netplay.Clients[2].Socket = null; human2.active = false;
        Netplay.Clients[0].State = 10; Netplay.Clients[0].IsActive = true; Netplay.Clients[0].Socket = remoteHostSock; human0.active = true;
        Netplay.Clients[1].State = 10; Netplay.Clients[1].IsActive = true; Netplay.Clients[1].Socket = guestSock; human1.active = true;

        remoteHostSock.Packets.Clear();
        SendProbeRequest(0, "llm_status");
        Check(ReadReplyPackets(remoteHostSock.Packets).Any(r => r.Contains("仅房主或服务端本机管理员")) &&
              !ReadReplyPackets(remoteHostSock.Packets).Any(r => r.Contains("llm.json")),
            "MP1.4 Dedicated Server denies llm.json status to remote non-admin clients");

        SendProbeRequest(0, "spawn");
        var dedActor = (Player?)Property(demo, "Actor");
        Check(dedActor != null && (int)Property(probe, "ControllerSlot")! == 0,
            "MP1.4 Dedicated Server allows remote player to restore AI and become bound controller");
        guestSock.Packets.Clear();
        SendProbeRequest(1, "spawn");
        Check((int)Property(probe, "ControllerSlot")! == 0 &&
              ReadReplyPackets(guestSock.Packets).Any(r => r.Contains("Only the player who spawned")),
            "MP1.4 Dedicated Server prevents second remote player from hijacking active AI");

        // --- MP1.4b: Virtual slot claimed by incoming real player -> AI yields without clobbering human ---
        int claimedSlot = dedActor!.whoAmI;
        var incomingHuman = new Player { whoAmI = claimedSlot, active = true, name = "LateHumanInSlot254" };
        Netplay.Clients[claimedSlot].IsActive = true; // Even if State is still 0!
        Check((bool)asm.GetType("TerrariaPlayerAgent.Common.NativeCombat")!
            .GetMethod("IsVirtualSlotClaimed", all)!.Invoke(null, [claimedSlot])!,
            "MP1.4b IsVirtualSlotClaimed detects active/connected human client even before State advances");
        Terraria.Main.player[claimedSlot] = incomingHuman;
        Call(probe, "PreUpdatePlayers");
        Check(Property(demo, "Actor") == null && ReferenceEquals(Terraria.Main.player[claimedSlot], incomingHuman) &&
              incomingHuman.active,
            "MP1.4b AI yields cleanly when virtual slot is claimed and never clobbers incoming human Player");
        Netplay.Clients[claimedSlot].IsActive = false;
        Terraria.Main.player[claimedSlot] = new Player { whoAmI = claimedSlot };

        // Restore host controller in slot 0 for remaining MP1 checks
        Netplay.Clients[0].Socket = hostSock;
        SendProbeRequest(0, "spawn");
        mpActor = (Player?)Property(demo, "Actor");
        Check(mpActor != null, "MP1.5 re-spawned AI for entity/slot reuse & shared resource checks");

        // --- MP1.5: Entity & Slot Reuse Safety (Fishing Bobber, SceneMetrics, WeaponShot, CombatHitProbe) ---
        // 1.5a: SceneMetrics isolation during RefreshServerBiomes
        var sentinelMetrics = new SceneMetrics();
        typeof(SceneMetrics).GetProperty("SandTileCount", all)!.SetValue(sentinelMetrics, 777);
        Terraria.Main.SceneMetrics = sentinelMetrics;
        Call(fishingSystem, "RefreshServerBiomes", mpActor!);
        Check(ReferenceEquals(Terraria.Main.SceneMetrics, sentinelMetrics) &&
              Terraria.Main.SceneMetrics.SandTileCount == 777,
            "MP1.5a RefreshServerBiomes isolates temporary SceneMetrics and never mutates global Main.SceneMetrics");

        // 1.5b: Fishing bobber slot recycled by human player -> CancelBobber / ClearActorBobbers MUST NOT kill human's bobber!
        int bobSlot = 40;
        var recycledProj = Terraria.Main.projectile[bobSlot];
        recycledProj.SetDefaults(ProjectileID.BobberWooden);
        recycledProj.whoAmI = bobSlot;
        recycledProj.owner = mpActor!.whoAmI;
        recycledProj.identity = 501;
        recycledProj.active = true;
        // Manually attach a TrackedBobber as if AI owned bobSlot, then simulate human reusing bobSlot via SetDefaults!
        var trackedCtor = asm.GetType("TerrariaPlayerAgent.Common.NativeFishing+TrackedBobber")!
            .GetConstructors(all)[0];
        var oldTracked = trackedCtor.Invoke([mpActor, (int)Property(demo, "ActorGeneration")!, "old-order", 1, 501]);
        var trackedTable = asm.GetType("TerrariaPlayerAgent.Common.NativeFishing")!
            .GetField("trackedBobbers", all)!.GetValue(null)!;
        trackedTable.GetType().GetMethod("AddOrUpdate")!.Invoke(trackedTable, [recycledProj, oldTracked]);
        // Human player (slot 1) reuses that exact Projectile object in Main.projectile[bobSlot]!
        recycledProj.SetDefaults(ProjectileID.BobberWooden);
        recycledProj.whoAmI = bobSlot;
        recycledProj.owner = 1;
        recycledProj.identity = 999;
        recycledProj.active = true;
        recycledProj.ai[1] = 2300f; // human has a fish on the line!
        bool killedHumanBobber = (bool)asm.GetType("TerrariaPlayerAgent.Common.NativeFishing")!
            .GetMethod("CancelBobber", all)!.Invoke(null, [recycledProj, oldTracked])!;
        int clearedCount = (int)asm.GetType("TerrariaPlayerAgent.Common.NativeFishing")!
            .GetMethod("ClearActorBobbers", all)!.Invoke(null, [mpActor, null])!;
        Check(!killedHumanBobber && clearedCount == 0 && recycledProj.active && recycledProj.owner == 1 && recycledProj.ai[1] == 2300f,
            "MP1.5b recycled Projectile slot owned by human player is completely untouched by AI bobber cleanup");

        // 1.5c: Human takes over AI's old Player slot and casts bobber -> ClearActorBobbers(oldAiActor) MUST NOT touch human bobber!
        var fakeOldAi = new Player { whoAmI = 1, active = true };
        Check((int)asm.GetType("TerrariaPlayerAgent.Common.NativeFishing")!
            .GetMethod("ClearActorBobbers", all)!.Invoke(null, [fakeOldAi, null])! == 0 && recycledProj.active,
            "MP1.5c ClearActorBobbers on retired AI Player ref never touches human bobber sharing the slot");
        recycledProj.active = false;

        // 1.5d: WeaponShot Identity & SetDefaults invalidation + CombatHitProbe SpawnIdentity rotation
        int projSlot = 41;
        var weaponProj = Terraria.Main.projectile[projSlot];
        weaponProj.SetDefaults(ProjectileID.WoodenArrowFriendly);
        weaponProj.whoAmI = projSlot;
        weaponProj.owner = mpActor.whoAmI;
        weaponProj.identity = 601;
        weaponProj.active = true;
        var weaponShotType = asm.GetType("TerrariaPlayerAgent.Common.NativeCombat+WeaponShot")!;
        var attackFormShot = Enum.Parse(asm.GetType("TerrariaPlayerAgent.Common.AttackForm")!, "Shot");
        var aiShot = Activator.CreateInstance(weaponShotType,
            [mpActor, (int)Property(demo, "ActorGeneration")!, 1, ItemID.WoodenBow, attackFormShot, Property(probe, "ControllerToken"), 0, "g1", 601])!;
        var projOwnersTable = asm.GetType("TerrariaPlayerAgent.Common.NativeCombat")!
            .GetField("projectileOwners", all)!.GetValue(null)!;
        projOwnersTable.GetType().GetMethod("AddOrUpdate")!.Invoke(projOwnersTable, [weaponProj, aiShot]);
        var findShotMethod = asm.GetType("TerrariaPlayerAgent.Common.NativeCombat")!.GetMethod("FindWeaponShot", all)!;
        Check(findShotMethod.Invoke(null, [weaponProj]) != null, "MP1.5d FindWeaponShot matches exact projectile identity");
        weaponProj.identity = 602; // Slot reused with different identity without even calling SetDefaults
        Check(findShotMethod.Invoke(null, [weaponProj]) == null, "MP1.5d FindWeaponShot rejects mismatched projectile identity");
        weaponProj.active = false;

        var hitProbeNpc = new NPC { whoAmI = 12, active = true };
        var probeInstance = (Terraria.ModLoader.GlobalNPC)New("CombatHitProbe");
        object? id0 = Property(probeInstance, "SpawnIdentity");
        probeInstance.SetDefaults(hitProbeNpc);
        object? id1 = Property(probeInstance, "SpawnIdentity");
        Check(id0 != null && id1 != null && !ReferenceEquals(id0, id1),
            "MP1.5e CombatHitProbe SpawnIdentity is non-null by default and rotates on SetDefaults");

        // --- MP1.6: Multi-human damage isolation & live join/leave difficulty scaling ---
        Terraria.Main.GameMode = GameModeID.Expert;
        Field(demo, "<Role>k__BackingField", roleCombat);
        int count2HumanCombat = NPC.GetActivePlayerCount();
        human1.active = false; // Human 2 leaves
        int count1HumanCombat = NPC.GetActivePlayerCount();
        human1.active = true; // Human 2 rejoins
        Field(demo, "<Role>k__BackingField", roleLogistics);
        int count2HumanLogistics = NPC.GetActivePlayerCount();
        Check(count2HumanCombat == 3 && count1HumanCombat == 2 && count2HumanLogistics == 2,
            $"MP1.6 multiplayer difficulty count tracks human join/leave & AI role accurately (2P+C={count2HumanCombat}, 1P+C={count1HumanCombat}, 2P+L={count2HumanLogistics})");
        Field(demo, "<Role>k__BackingField", roleCombat);
        Terraria.Main.GameMode = GameModeID.Normal;

        // Human projectile hitting AI's bound enemy target must NOT credit AI hitCount
        int hitCountBeforeHumanShot = (int)GetField(demo, "hitCount")!;
        var humanArrow = new Projectile { whoAmI = 42, owner = 1, active = true, identity = 700, type = ProjectileID.WoodenArrowFriendly };
        var targetSlime = new NPC { whoAmI = 15, active = true, type = NPCID.BlueSlime, life = 50 };
        probeInstance.OnHitByProjectile(targetSlime, humanArrow, new NPC.HitInfo { Damage = 12 }, 12);
        Check((int)GetField(demo, "hitCount")! == hitCountBeforeHumanShot,
            "MP1.6 human player's projectile hit is never credited to AI combat hit count");

        // --- MP1.7: Multi-human shared chest concurrency protection (non-controller Human 2 opening chest blocks AI) ---
        int sharedChestIdx = 5;
        Terraria.Main.chest[sharedChestIdx] = new Chest { x = 42, y = 40, name = "共享箱" };
        for (int s = 0; s < 40; s++) Terraria.Main.chest[sharedChestIdx].item[s] = new Item();
        Terraria.Main.chest[sharedChestIdx].item[0].SetDefaults(ItemID.Wood);
        Terraria.Main.chest[sharedChestIdx].item[0].stack = 20;
        for (int dx = 0; dx < 2; dx++)
            for (int dy = 0; dy < 2; dy++)
            {
                Tile t = Terraria.Main.tile[42 + dx, 40 + dy];
                t.HasTile = true; t.TileType = TileID.Containers;
                t.TileFrameX = (short)(dx * 18); t.TileFrameY = (short)(dy * 18);
            }
        var worldChestRead = asm.GetType("TerrariaPlayerAgent.Common.WorldChest")!.GetMethod("Read", all)!;
        var sharedBox = worldChestRead.Invoke(null, [new Point(42, 40)])!;
        human0.chest = -1; // Controller has chest closed
        human1.chest = sharedChestIdx; // Guest (Human 2) has chest open!
        Check((bool)Property(sharedBox, "Busy")!, "MP1.7 non-controller human opening chest marks WorldChest.Busy=true");
        human1.chest = -1;
        Check(!(bool)Property(sharedBox, "Busy")!, "MP1.7 closing chest by Human 2 clears WorldChest.Busy");
        Terraria.Main.chest[sharedChestIdx] = null;
        for (int dx = 0; dx < 2; dx++)
            for (int dy = 0; dy < 2; dy++)
                Terraria.Main.tile[42 + dx, 40 + dy].ClearTile();

        // Clean up MP1 fixture state
        Call(demo, "Remove");
        Call(probe, "ResetController");
        human1.active = false;
        Netplay.Clients[1].State = 0; Netplay.Clients[1].IsActive = false; Netplay.Clients[1].Socket = null;
    }

    // =========================================================================
    // Batch 18A & 18B: Special Movement Capabilities + Boss/Event Trigger Items
    // =========================================================================
    {
        var nativeDashType = asm.GetType("TerrariaPlayerAgent.Common.NativeDash")!;
        var nativeMinecartType = asm.GetType("TerrariaPlayerAgent.Common.NativeMinecart")!;
        var nativeMotionType = asm.GetType("TerrariaPlayerAgent.Common.NativeMotion")!;
        var survivalEquipType = asm.GetType("TerrariaPlayerAgent.Common.SurvivalEquipment")!;
        var terrainRouteType = asm.GetType("TerrariaPlayerAgent.Common.TerrainRoute")!;
        var combatRiskType = asm.GetType("TerrariaPlayerAgent.Common.CombatRisk")!;
        var nativeSummonType = asm.GetType("TerrariaPlayerAgent.Common.NativeSummon")!;
        var nativeContainerType = asm.GetType("TerrariaPlayerAgent.Common.NativeContainer")!;
        var nativeSurvivalType = asm.GetType("TerrariaPlayerAgent.Common.NativeSurvival")!;
        var roleConfigType = asm.GetType("TerrariaPlayerAgent.Common.CompanionRoleConfig")!;
        var roleModeType = asm.GetType("TerrariaPlayerAgent.Common.CompanionRoleMode")!;

        // Initialize native Mount & Minecart lookup tables
        Mount.Initialize();
        Minecart.Initialize();

        // Re-bind clean controller + actor on flat dry terrain
        Terraria.Main.maxTilesX = 128;
        Terraria.Main.maxTilesY = 128;
        Terraria.Main.tile = (Tilemap)Activator.CreateInstance(typeof(Tilemap), all, null, new object[] { (ushort)128, (ushort)128 }, null)!;
        Terraria.Main.tileSolid[TileID.Dirt] = true;
        Terraria.Main.tileSolid[TileID.Platforms] = true;
        Terraria.Main.tileSolidTop[TileID.Platforms] = true;
        Terraria.Main.tileRope[TileID.Rope] = true;
        Terraria.Main.tileRope[TileID.VineRope] = true;
        for (int x = 10; x < 115; x++)
        {
            var t = Terraria.Main.tile[x, 50];
            t.HasTile = true;
            t.TileType = TileID.Dirt;
        }
        for (int i = 0; i < Terraria.Main.npc.Length; i++) Terraria.Main.npc[i] = new NPC { whoAmI = i };
        for (int i = 0; i < Terraria.Main.projectile.Length; i++) Terraria.Main.projectile[i] = new Projectile { whoAmI = i };

        var hostSock18 = new LocalhostTestSocket();
        Netplay.Clients[0].State = 10; Netplay.Clients[0].IsActive = true; Netplay.Clients[0].Socket = hostSock18;
        owner = Terraria.Main.player[0];
        owner.active = true; owner.dead = false; owner.statLife = 400; owner.statLifeMax = 400; owner.statLifeMax2 = 400;
        owner.ConsumedLifeCrystals = 10;
        owner.position = new Vector2(30 * 16f, 50 * 16f - 42);
        Field(probe, "controller", 0);
        Field(probe, "controllerPlayer", owner);
        Field(probe, "controllerSocket", hostSock18);
        Field(probe, "controllerToken", "batch18-host");

        var actor18 = new Player
        {
            whoAmI = 254, active = true, dead = false, width = 20, height = 42,
            statLife = 200, statLifeMax = 200, statLifeMax2 = 200,
            ConsumedLifeCrystals = 5, releaseJump = true, releaseLeft = true, releaseRight = true,
            gravDir = 1f, gravity = 0.4f, maxFallSpeed = 10f, maxRunSpeed = 3f, accRunSpeed = 3f,
            runAcceleration = 0.15f, runSlowdown = 0.2f, direction = 1,
            position = new Vector2(20 * 16f, 50 * 16f - 42)
        };
        for (int i = 0; i < actor18.inventory.Length; i++) actor18.inventory[i] = new Item();
        for (int i = 0; i < actor18.armor.Length; i++) actor18.armor[i] = new Item();
        for (int i = 0; i < actor18.miscEquips.Length; i++) actor18.miscEquips[i] = new Item();
        Terraria.Main.player[254] = actor18;
        Field(demo, "<Actor>k__BackingField", actor18);
        Field(demo, "<ActorGeneration>k__BackingField", 18);
        Call(demo, "ApplyRole", roleConfigType.GetField("Default", all)!.GetValue(null));
        Call(dashSystem, "Reset");

        var dashMovementMethod = typeof(Player).GetMethod("DashMovement", all)!;
        var horizMovementMethod = typeof(Player).GetMethod("HorizontalMovement", all)!;
        var dryCollisionMethod = typeof(Player).GetMethod("DryCollision", all)!;
        var grappleMovementMethod = typeof(Player).GetMethod("GrappleMovement", all)!;
        var itemCheckInnerMethod = typeof(Player).GetMethod("ItemCheck_Inner", all)!;
        var ai007Method = typeof(Projectile).GetMethod("AI_007_GrapplingHooks", all)!;

        // --- 18A.1: Native Dash (Tabi vs Shield of Cthulhu vs Unequipped + Logistics Safety + Stop) ---
        actor18.dashType = 1; // Tabi / Master Ninja Gear
        actor18.dash = 1;
        actor18.dashDelay = 0;
        actor18.dashTime = 0;
        Check((bool)nativeDashType.GetMethod("HasDash", all)!.Invoke(null, [actor18])!,
            "18A dash: recognizes equipped Tabi dashType=1");
        Check((bool)nativeDashType.GetMethod("CanStartNow", all)!.Invoke(null, [actor18])!,
            "18A dash: ready when dashDelay==0 and unmounted");
        Check(!(bool)nativeDashType.GetMethod("DealsContactDamage", all)!.Invoke(null, [actor18])!,
            "18A dash: Tabi dash does not deal contact damage");

        float dashStartX = actor18.position.X;
        bool dashStarted = (bool)Call(demo, "TryStartDash", 1, 10)!;
        Check(dashStarted, "18A dash: TryStartDash accepted through DemoPlayerSystem");
        bool sawNativeDash = false;
        bool sawCooldown = false;
        float peakDashVx = 0f;
        for (int tick = 0; tick < 100; tick++)
        {
            gameTick.SetValue(null, Terraria.Main.GameUpdateCount + 1);
            Call(demo, "PreUpdatePlayers");
            horizMovementMethod.Invoke(actor18, null);
            dashMovementMethod.Invoke(actor18, null);
            actor18.position += actor18.velocity;
            actor18.releaseRight = !actor18.controlRight;
            actor18.releaseLeft = !actor18.controlLeft;
            if (actor18.dashDelay < 0) sawNativeDash = true;
            if (actor18.dashDelay > 0) sawCooldown = true;
            peakDashVx = Math.Max(peakDashVx, Math.Abs(actor18.velocity.X));
        }
        Check(sawNativeDash && sawCooldown && peakDashVx >= 10f && actor18.position.X - dashStartX > 80f,
            $"18A dash: genuine double-tap triggered native DashMovement (peakVx={peakDashVx:F2}, dx={actor18.position.X - dashStartX:F1})");
        var tabiProfile = Call(dashSystem, "CurrentProfile", actor18, 18);
        Check(tabiProfile != null && (int)tabiProfile.GetType().GetProperty("Samples", all)!.GetValue(tabiProfile)! >= 1,
            "18A dash: runtime profile sampled real dash speed and cooldown");

        // Equip Shield of Cthulhu (dashType=2) & verify 15.2P Logistics collision-damage guard
        actor18.dashType = 2;
        actor18.dash = 2;
        actor18.dashDelay = 0;
        actor18.dashTime = 0;
        actor18.velocity = Vector2.Zero;
        actor18.position = new Vector2(20 * 16f, 50 * 16f - 42);
        Check((bool)nativeDashType.GetMethod("DealsContactDamage", all)!.Invoke(null, [actor18])!,
            "18A dash: Shield of Cthulhu (dashType=2) recognized as contact-damaging dash");
        var slime18 = Terraria.Main.npc[5];
        slime18.SetDefaults(NPCID.BlueSlime);
        slime18.active = true;
        slime18.position = new Vector2(24 * 16f, 50 * 16f - slime18.height);
        Check((bool)Call(dashSystem, "CanDashSafely", actor18, 1, 18, true, null)!,
            "18A dash: EoC dash allowed in Combat mode when combat permitted");
        Check(!(bool)Call(dashSystem, "CanDashSafely", actor18, 1, 18, false, null)!,
            "18A dash: EoC dash blocked toward hostile NPC in Logistics/HoldFire mode");
        Check((bool)Call(dashSystem, "CanDashSafely", actor18, -1, 18, false, null)!,
            "18A dash: EoC dash away from NPCs remains safe in Logistics mode");

        // Unequip dash -> capability disappears immediately
        actor18.dashType = 0;
        actor18.dash = 0;
        Check(!(bool)nativeDashType.GetMethod("HasDash", all)!.Invoke(null, [actor18])!,
            "18A dash: unequipping accessory immediately disables dash capability");

        // Stop mid-dash clears pending double-tap input
        actor18.dashType = 1; actor18.dash = 1; actor18.dashDelay = 0;
        Call(demo, "TryStartDash", 1, 10);
        Call(demo, "RequestStop");
        Call(demo, "PreUpdatePlayers");
        Check(!actor18.controlRight && !actor18.controlLeft && !(bool)demo.GetType().GetProperty("MovementInputActive", all)!.GetValue(demo)!,
            "18A dash: RequestStop immediately clears pending dash inputs");
        slime18.active = false;

        // --- 18A.2: CombatRisk Dash Evasion ---
        actor18.dashType = 1; actor18.dash = 1; actor18.dashDelay = 0; actor18.velocity = Vector2.Zero;
        actor18.position = new Vector2(30 * 16f, 50 * 16f - 42);
        var hostArrow = Terraria.Main.projectile[12];
        hostArrow.SetDefaults(ProjectileID.WoodenArrowHostile);
        hostArrow.active = true; hostArrow.hostile = true; hostArrow.damage = 25; hostArrow.timeLeft = 120;
        hostArrow.Center = actor18.Center + new Vector2(72f, 0f);
        hostArrow.velocity = new Vector2(-10f, 0f);
        var risk18 = Activator.CreateInstance(combatRiskType)!;
        Call(risk18, "Observe", actor18);
        var escape18 = Call(risk18, "Choose", demo, actor18, null);
        Check(escape18 != null, "18A combat evasion: CombatRisk proposes escape for incoming projectile with dash equipped");
        hostArrow.active = false;

        // --- 18A.3: Native Minecart Equipment, Track Topology, Boarding, Riding & Dismounting ---
        actor18.dashType = 0; actor18.dash = 0; actor18.velocity = Vector2.Zero;
        Check((int)nativeMinecartType.GetMethod("ResolveCartMountType", all)!.Invoke(null, [actor18])! == MountID.MinecartWood,
            "18A minecart: defaults to built-in Wooden Minecart (MountID.MinecartWood) when miscEquips[2] empty");
        actor18.miscEquips[Player.miscSlotCart] = new Item(ItemID.MinecartMech);
        int mechCartMount = (int)nativeMinecartType.GetMethod("ResolveCartMountType", all)!.Invoke(null, [actor18])!;
        float baseCartSpeed = (float)nativeMinecartType.GetMethod("CartRunSpeed", all)!.Invoke(null, [actor18, MountID.MinecartWood])!;
        float mechCartSpeed = (float)nativeMinecartType.GetMethod("CartRunSpeed", all)!.Invoke(null, [actor18, mechCartMount])!;
        Check(mechCartMount == MountID.MinecartMech && mechCartSpeed > baseCartSpeed,
            $"18A minecart: recognizes equipped Mechanical Cart with higher real speed ({mechCartSpeed:F1} > {baseCartSpeed:F1})");

        // Lay a real continuous track from x=22..56 at y=48 (2 tiles above dirt floor y=50)
        for (int x = 22; x <= 56; x++)
        {
            var tr = Terraria.Main.tile[x, 48];
            tr.HasTile = true;
            tr.TileType = TileID.MinecartTrack;
            tr.TileFrameX = 1; // horizontal track
            tr.TileFrameY = -1;
        }
        actor18.position = new Vector2(23 * 16f, 50 * 16f - 42);
        actor18.velocity = Vector2.Zero;
        Check((bool)nativeMinecartType.GetMethod("CanBoardAt", all)!.Invoke(null, [actor18, actor18.Bottom, new Point(23, 48), mechCartMount])!,
            "18A minecart: detects legal nearby boarding track tile");
        var traced = nativeMinecartType.GetMethod("TraceTrack", all)!.Invoke(null, [actor18, new Point(23, 48), 1, 24, 0, mechCartMount]);
        Check(traced != null && (int)traced.GetType().GetProperty("Length", all)!.GetValue(traced)! == 24,
            "18A minecart: traces connected real track topology across 24 tiles");

        // Trigger genuine native TrackHook (403) -> AI_007 -> GrappleMovement -> Minecart.GetOnTrack -> Mount.SetMount
        Check((bool)nativeMinecartType.GetMethod("TryTriggerNativeBoard", all)!.Invoke(null, [actor18, new Point(23, 48), 1])!,
            "18A minecart: LaunchMinecartHook spawns native TrackHook (403)");
        Projectile? trackHookProj = Terraria.Main.projectile.FirstOrDefault(p => p.active && p.type == ProjectileID.TrackHook && p.owner == actor18.whoAmI);
        Check(trackHookProj != null, "18A minecart: TrackHook projectile exists in Main.projectile[]");
        for (int t = 0; t < 5 && !actor18.mount.Active; t++)
        {
            if (trackHookProj!.active) ai007Method.Invoke(trackHookProj, null);
            grappleMovementMethod.Invoke(actor18, null);
        }
        Check(actor18.mount.Active && actor18.mount.Cart && actor18.mount.Type == MountID.MinecartMech,
            $"18A minecart: native TrackHook+GrappleMovement mounted Mechanical Cart (active={actor18.mount.Active}, type={actor18.mount.Type})");

        // Ride along real track via TerrainRoute + native Minecart.TrackCollision and dismount at destination
        var cartRoute = Activator.CreateInstance(terrainRouteType)!;
        Vector2 cartGoal = new(44 * 16f + 8f, 50 * 16f);
        bool rodeRight = false;
        bool dismounted = false;
        float cartStartX = actor18.position.X;
        for (int t = 0; t < 240; t++)
        {
            gameTick.SetValue(null, Terraria.Main.GameUpdateCount + 1);
            var cartProgress = Call(cartRoute, "Advance", demo, actor18, cartGoal, 20f, 20f, false, false)!;
            Call(demo, "PreUpdatePlayers");
            if (actor18.mount.Active && actor18.mount.Cart)
            {
                if (actor18.controlRight) actor18.velocity.X = Math.Min(mechCartSpeed, actor18.velocity.X + 0.4f);
                else if (actor18.controlLeft) actor18.velocity.X = Math.Max(-mechCartSpeed, actor18.velocity.X - 0.4f);
                else actor18.velocity.X *= 0.96f;
                var pos = actor18.position;
                var vel = actor18.velocity;
                var boost = actor18.lastBoost;
                Minecart.TrackCollision(actor18, ref pos, ref vel, ref boost, actor18.width, actor18.height,
                    actor18.controlDown, actor18.controlUp, actor18.fallStart2, false, actor18.mount.Delegations);
                actor18.position = pos + vel;
                actor18.velocity = vel;
                if (actor18.position.X > cartStartX + 96f) rodeRight = true;
            }
            else
            {
                if (rodeRight) dismounted = true;
                horizMovementMethod.Invoke(actor18, null);
                actor18.velocity.Y = Math.Min(actor18.velocity.Y + actor18.gravity, actor18.maxFallSpeed);
                dryCollisionMethod.Invoke(actor18, [false, false]);
                actor18.position += actor18.velocity;
                if (actor18.Bottom.Y >= 50 * 16f) { actor18.position.Y = 50 * 16f - actor18.height; actor18.velocity.Y = 0; }
            }
            if (cartProgress.ToString() == "Arrived") break;
        }
        Check(rodeRight && dismounted && !actor18.mount.Active && Math.Abs(actor18.Bottom.X - cartGoal.X) <= 32f,
            $"18A minecart: TerrainRoute rode real track and dismounted cleanly near goal (rode={rodeRight}, dismounted={dismounted}, x={actor18.Bottom.X:F1})");

        // Minecart Logistics hostile-ahead safety check & stop/clear behavior
        actor18.position = new Vector2(26 * 16f, 48 * 16f - 42);
        actor18.mount.SetMount(MountID.MinecartMech, actor18);
        var trackSlime = Terraria.Main.npc[6];
        trackSlime.SetDefaults(NPCID.BlueSlime);
        trackSlime.active = true;
        trackSlime.position = new Vector2(29 * 16f, 48 * 16f - trackSlime.height);
        Check((bool)nativeMinecartType.GetMethod("HasRestrictedNpcAheadOnTrack", all)!.Invoke(null, [actor18, 1, 96f, true, null])!,
            "18A minecart: detects hostile NPC ahead on track for Logistics/HoldFire safety brake");
        Check(!(bool)nativeMinecartType.GetMethod("HasRestrictedNpcAheadOnTrack", all)!.Invoke(null, [actor18, -1, 96f, true, null])!,
            "18A minecart: opposite track direction remains clear");
        trackSlime.active = false;
        Call(demo, "RequestStop");
        Call(demo, "PreUpdatePlayers");
        Check(!actor18.controlRight && !actor18.controlLeft && !(bool)demo.GetType().GetProperty("MovementInputActive", all)!.GetValue(demo)!,
            "18A minecart: RequestStop clears minecart directional input cleanly");
        actor18.mount.Dismount(actor18);

        // --- 18A.4: Flight, Infinite Flight, Flying Mounts & Rope Climbing ---
        actor18.wingsLogic = 32; // high-tier wings
        actor18.wingTime = 360f;
        actor18.wingTimeMax = 360;
        Check((int)nativeMotionType.GetMethod("PropulsionTicks", all)!.Invoke(null, [actor18])! == 360,
            "18A flight: PropulsionTicks reads real wingTime=360 without artificial 240 cap");
        actor18.empressBrooch = true;
        Check((bool)nativeMotionType.GetMethod("HasInfiniteFlight", all)!.Invoke(null, [actor18])!,
            "18A flight: Soaring Insignia (empressBrooch) enables infinite flight detection");
        actor18.empressBrooch = false;
        actor18.wingsLogic = 0; actor18.wingTime = 0;
        Check(!(bool)nativeMotionType.GetMethod("HasInfiniteFlight", all)!.Invoke(null, [actor18])!,
            "18A flight: removing Soaring Insignia immediately disables infinite flight");

        // Flying mount (UFO / Cosmic Car Key)
        var ufoKey = new Item(ItemID.CosmicCarKey);
        Check((bool)survivalEquipType.GetMethod("Rideable", all)!.Invoke(null, [ufoKey])!,
            "18A mount: SurvivalEquipment.Rideable supports flying mounts (Cosmic Car Key UFO)");
        actor18.mount.SetMount(MountID.UFO, actor18);
        Check((bool)nativeMotionType.GetMethod("CanHoverMount", all)!.Invoke(null, [actor18])! &&
            (bool)nativeMotionType.GetMethod("HasInfiniteFlight", all)!.Invoke(null, [actor18])!,
            "18A mount: active UFO mount detected as infinite hover-flying mount");
        actor18.mount.Dismount(actor18);

        // Rope descending onto rope below ledge (open vertical shaft with rope at x=30, y=50..56)
        for (int y = 50; y <= 56; y++)
        {
            var rt = Terraria.Main.tile[30, y];
            rt.HasTile = true;
            rt.TileType = TileID.Rope;
        }
        var ropeLedgeTile = Terraria.Main.tile[30, 50];
        ropeLedgeTile.TileType = TileID.Rope;
        for (int x = 28; x <= 32; x++) { var fl = Terraria.Main.tile[x, 57]; fl.HasTile = true; fl.TileType = TileID.Dirt; }
        for (int y = 51; y <= 56; y++) { var sp = Terraria.Main.tile[29, y]; sp.HasTile = false; var sp2 = Terraria.Main.tile[31, y]; sp2.HasTile = false; }
        actor18.position = new Vector2(28 * 16f, 50 * 16f - 42);
        actor18.velocity = Vector2.Zero;
        actor18.pulley = false;
        var ropeRoute = Activator.CreateInstance(terrainRouteType)!;
        var ropeStep = Call(ropeRoute, "Advance", demo, actor18, new Vector2(30 * 16f + 8f, 57 * 16f), 20f, 20f, false, false)!;
        Check(ropeStep.ToString() != "Blocked",
            $"18A rope: TerrainRoute plans descent onto rope shaft below ledge ({ropeStep})");
        // Clean rope & shaft tiles
        for (int y = 50; y <= 56; y++) { var rt = Terraria.Main.tile[30, y]; rt.HasTile = false; }
        var restoreDirt = Terraria.Main.tile[30, 50]; restoreDirt.HasTile = true; restoreDirt.TileType = TileID.Dirt;
        for (int x = 28; x <= 32; x++) { var fl = Terraria.Main.tile[x, 57]; fl.HasTile = false; }

        // Clean track tiles for 18B
        for (int x = 22; x <= 56; x++) { var tr = Terraria.Main.tile[x, 48]; tr.HasTile = false; }

        // =====================================================================
        // 18B: Boss Summon Items & Event Trigger Items
        // =====================================================================
        bool Goal18(int who, string text, out string reply)
        {
            object?[] p = [who, text, null];
            bool ok = (bool)tasks.GetType().GetMethod("QueueGoal", all)!.Invoke(tasks, p)!;
            reply = (string)p[2]!;
            return ok;
        }
        void StepSummonTick()
        {
            gameTick.SetValue(null, Terraria.Main.GameUpdateCount + 1);
            if (actor18.reuseDelay > 0) actor18.reuseDelay--;
            Call(tasks, "UpdateOwnershipAndCompanion");
            Call(tasks, "Advance");
            Call(demo, "PreUpdatePlayers");
            itemCheckInnerMethod.Invoke(actor18, null);
        }

        // Clear all inventory & world events
        for (int i = 0; i < actor18.inventory.Length; i++) actor18.inventory[i] = new Item();
        for (int i = 0; i < Terraria.Main.npc.Length; i++) Terraria.Main.npc[i] = new NPC { whoAmI = i };
        Terraria.Main.dayTime = true;
        Terraria.Main.time = 27000; // noon
        Terraria.Main.invasionType = 0;
        Terraria.Main.invasionSize = 0;
        Terraria.Main.pumpkinMoon = false;
        Terraria.Main.snowMoon = false;
        Terraria.Main.eclipse = false;
        Terraria.Main.bloodMoon = false;
        NPC.MoonLordCountdown = 0;

        // 18B.1: Classification & Protection against accidental container/consumable trigger
        var eyeItem = new Item(ItemID.SuspiciousLookingEye); eyeItem.stack = 2;
        var skullItem = new Item(ItemID.MechanicalSkull); skullItem.stack = 2;
        var goblinItem = new Item(ItemID.GoblinBattleStandard); goblinItem.stack = 2;
        var bloodTear = new Item(ItemID.BloodMoonStarter); bloodTear.stack = 2;
        var solarTab = new Item(ItemID.SolarTablet); solarTab.stack = 2;
        var pumpkinMed = new Item(ItemID.PumpkinMoonMedallion); pumpkinMed.stack = 2;
        var truffleWorm = new Item(ItemID.TruffleWorm);
        Check((bool)nativeSummonType.GetMethod("IsUsableSummonItem", all)!.Invoke(null, [eyeItem])! &&
            (bool)nativeSummonType.GetMethod("IsUsableSummonItem", all)!.Invoke(null, [goblinItem])! &&
            !(bool)nativeSummonType.GetMethod("IsUsableSummonItem", all)!.Invoke(null, [truffleWorm])!,
            "18B classify: identifies vanilla Boss/Event summons and distinguishes special non-handheld triggers (TruffleWorm)");
        Check(!(bool)nativeContainerType.GetMethod("IsStandardContainer", all)!.Invoke(null, [eyeItem])! &&
            nativeSurvivalType.GetMethod("CannotUse", all)!.Invoke(null, [actor18, eyeItem, true]) != null,
            "18B safety: NativeContainer and NativeSurvival both reject Boss summon items from accidental use");

        // 18B.1b: Name-only guessing strictly forbidden; ModItem recognition relies on SortingPriorityBossSpawns + custom adapter registry
        var fakeNamed = new Item(ItemID.DirtBlock);
        fakeNamed.SetNameOverride("Boss Summon Eye of Cthulhu");
        Check(nativeSummonType.GetMethod("Classify", all)!.Invoke(null, [fakeNamed]) == null,
            "18B safety: never guesses summon behavior from item name alone");
        var modSummonItem = new Item { type = ItemID.Gel, stack = 1, useStyle = ItemUseStyleID.HoldUp, useAnimation = 45, useTime = 45, damage = -1, createTile = -1, createWall = -1 };
        modSummonItem.SetNameOverride("Calamity Boss Summon");
        var fakeModItem = (Terraria.ModLoader.ModItem)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(SampleModBossSummon));
        typeof(Item).GetProperty("ModItem", all)!.SetValue(modSummonItem, fakeModItem);
        Check(nativeSummonType.GetMethod("Classify", all)!.Invoke(null, [modSummonItem]) == null,
            "18B mod-compat: ModItem without SortingPriorityBossSpawns is not guessed from name");
        int origGelBossVal = ItemID.Sets.SortingPriorityBossSpawns[ItemID.Gel];
        try
        {
            ItemID.Sets.SortingPriorityBossSpawns[ItemID.Gel] = 1;
            var modLike = nativeSummonType.GetMethod("Classify", all)!.Invoke(null, [modSummonItem]);
            Check(modLike != null && (bool)nativeSummonType.GetMethod("IsUsableSummonItem", all)!.Invoke(null, [modSummonItem])!,
                "18B mod-compat: recognizes ModItem via native ItemID.Sets.SortingPriorityBossSpawns");
        }
        finally
        {
            ItemID.Sets.SortingPriorityBossSpawns[ItemID.Gel] = origGelBossVal;
        }

        // 18B.2: Daytime query & direct daytime rejection (0 consumption)
        actor18.inventory[0] = eyeItem;
        actor18.selectedItem = 0;
        Check(Goal18(0, "现在能不能召唤克苏鲁之眼？", out string queryDayReply) && queryDayReply.Contains("白天") && eyeItem.stack == 2,
            $"18B query: daytime readiness query reports night requirement without consuming ({queryDayReply})");
        Check(!Goal18(0, "帮我召唤克苏鲁之眼", out string rejectDayReply) && rejectDayReply.Contains("白天") && eyeItem.stack == 2,
            $"18B precheck: daytime direct summon rejected with 0 consumption ({rejectDayReply})");

        // 18B.3: Wait for night -> cancel mid-wait -> switch to night -> must NOT trigger!
        Check(Goal18(0, "等到晚上再召唤克苏鲁之眼", out string waitCancelReply) && waitCancelReply.Contains("等待"),
            $"18B wait-cancel: accepted wait-for-night task ({waitCancelReply})");
        for (int t = 0; t < 5; t++) StepSummonTick();
        Check(eyeItem.stack == 2 && !NPC.AnyNPCs(NPCID.EyeofCthulhu), "18B wait-cancel: no premature consumption during day");
        Check(Goal18(0, "停止", out _), "18B wait-cancel: stop accepted");
        Terraria.Main.dayTime = false; Terraria.Main.time = 5000;
        for (int t = 0; t < 10; t++) StepSummonTick();
        Check(eyeItem.stack == 2 && !NPC.AnyNPCs(NPCID.EyeofCthulhu),
            "18B wait-cancel: stopped wait order never fires when night arrives");

        // 18B.4: Wait for night -> night arrives -> native ItemCheck spawns REAL Eye of Cthulhu & consumes 1
        Terraria.Main.dayTime = true; Terraria.Main.time = 27000;
        Check(Goal18(0, "等到晚上再使用这个召唤物", out string waitRealReply),
            $"18B wait-real: accepted generic wait-for-night summon ({waitRealReply})");
        for (int t = 0; t < 5; t++) StepSummonTick();
        Check(eyeItem.stack == 2 && !NPC.AnyNPCs(NPCID.EyeofCthulhu), "18B wait-real: waits non-blockingly during day");
        Terraria.Main.dayTime = false; Terraria.Main.time = 5000;
        for (int t = 0; t < 60; t++) StepSummonTick();
        Check(NPC.AnyNPCs(NPCID.EyeofCthulhu) && eyeItem.stack == 1,
            $"18B wait-real: native ItemCheck spawned real Eye of Cthulhu and consumed 1 (stack={eyeItem.stack})");

        // 18B.5: Conflict check while Eye of Cthulhu is already active
        Check(!Goal18(0, "帮我召唤克苏鲁之眼", out string conflictReply) && eyeItem.stack == 1,
            $"18B conflict: rejects duplicate Eye of Cthulhu summon while boss active ({conflictReply})");
        for (int i = 0; i < Terraria.Main.npc.Length; i++) Terraria.Main.npc[i].active = false;

        // 18B.6: Mechanical Skull ("用背包里的召唤物召唤机械骷髅王") at night
        actor18.inventory[0] = new Item();
        actor18.inventory[1] = skullItem;
        actor18.itemAnimation = 0; actor18.itemTime = 0;
        Check(Goal18(0, "用背包里的召唤物召唤机械骷髅王", out string mechReply),
            $"18B boss: accepted Skeletron Prime summon ({mechReply})");
        for (int t = 0; t < 60; t++) StepSummonTick();
        Check(NPC.AnyNPCs(NPCID.SkeletronPrime) && skullItem.stack == 1,
            $"18B boss: native ItemCheck spawned real Skeletron Prime and consumed 1 (stack={skullItem.stack})");
        for (int i = 0; i < Terraria.Main.npc.Length; i++) Terraria.Main.npc[i].active = false;

        // 18B.7: Ambiguity clarification when multiple different summon items are in backpack
        actor18.inventory[0] = new Item(ItemID.SlimeCrown);
        actor18.inventory[1] = new Item(ItemID.SuspiciousLookingEye);
        Check(!Goal18(0, "使用这个召唤物", out string ambigReply) && ambigReply.Contains("多个"),
            $"18B ambiguity: asks player to clarify when multiple summon items exist ({ambigReply})");

        // 18B.8: Real Event Triggers on Dedicated Server (Goblin Army, Pumpkin Moon, Blood Moon, Solar Eclipse)
        actor18.inventory[0] = goblinItem;
        actor18.inventory[1] = new Item();
        actor18.itemAnimation = 0; actor18.itemTime = 0;
        Check(Goal18(0, "召唤哥布林入侵", out string gobReply), $"18B event: accepted Goblin Invasion ({gobReply})");
        for (int t = 0; t < 60; t++) StepSummonTick();
        Check(Terraria.Main.invasionType == 1 && Terraria.Main.invasionSize > 0 && goblinItem.stack == 1,
            $"18B event: native Goblin Battle Standard started Goblin Invasion (size={Terraria.Main.invasionSize}, stack={goblinItem.stack})");
        Terraria.Main.invasionType = 0; Terraria.Main.invasionSize = 0;

        actor18.inventory[0] = pumpkinMed;
        actor18.itemAnimation = 0; actor18.itemTime = 0;
        Terraria.Main.dayTime = false;
        Check(Goal18(0, "触发南瓜月", out _), "18B event: accepted Pumpkin Moon");
        for (int t = 0; t < 60; t++) StepSummonTick();
        Check(Terraria.Main.pumpkinMoon && pumpkinMed.stack == 1,
            $"18B event: native Pumpkin Moon Medallion started Pumpkin Moon (stack={pumpkinMed.stack})");
        Terraria.Main.pumpkinMoon = false;

        actor18.inventory[0] = bloodTear;
        actor18.itemAnimation = 0; actor18.itemTime = 0;
        Terraria.Main.dayTime = false; Terraria.Main.bloodMoon = false;
        Check(Goal18(0, "触发血月", out _), "18B event: accepted Blood Moon");
        for (int t = 0; t < 60; t++) StepSummonTick();
        Check(Terraria.Main.bloodMoon && bloodTear.stack == 1,
            $"18B event: native Bloody Tear started Blood Moon on dedicated server netMode=2 (stack={bloodTear.stack})");
        Terraria.Main.bloodMoon = false;

        actor18.inventory[0] = solarTab;
        actor18.itemAnimation = 0; actor18.itemTime = 0; actor18.reuseDelay = 0;
        Terraria.Main.dayTime = true; Terraria.Main.eclipse = false;
        bool savedHardMode = Terraria.Main.hardMode;
        Terraria.Main.hardMode = false;
        Check(!Goal18(0, "使用日耀碑牌", out string preHardSolarReply) && preHardSolarReply.Contains("困难模式") && solarTab.stack == 2,
            $"18B progression: Solar Tablet rejected in pre-Hardmode with 0 consumption ({preHardSolarReply})");
        Terraria.Main.hardMode = true;
        Check(Goal18(0, "使用日耀碑牌", out _), "18B event: accepted Solar Eclipse in Hardmode");
        for (int t = 0; t < 60; t++) StepSummonTick();
        Check(Terraria.Main.eclipse && solarTab.stack == 1,
            $"18B event: native Solar Tablet started Solar Eclipse on dedicated server netMode=2 (stack={solarTab.stack})");
        Terraria.Main.eclipse = false;
        Terraria.Main.hardMode = savedHardMode;

        // 18B.9: Logistics Role, HoldFire & MP1 Non-Controller Permission Enforcement
        Terraria.Main.dayTime = false;
        var eyePerm = new Item(ItemID.SuspiciousLookingEye); eyePerm.stack = 2;
        actor18.inventory[0] = eyePerm;
        actor18.itemAnimation = 0; actor18.itemTime = 0;

        // Non-controller player (slot 1) cannot trigger boss or event
        var visitor18 = Terraria.Main.player[1]; visitor18.active = true;
        Check(!Goal18(1, "帮我召唤克苏鲁之眼", out string nonCtrlReply) && eyePerm.stack == 2,
            $"18B MP1 auth: non-controller player rejected from boss summon ({nonCtrlReply})");
        visitor18.active = false;

        // HoldFire rejects boss summon
        Check(Goal18(0, "停手", out _), "18B holdfire: HoldFire activated");
        Check(!Goal18(0, "帮我召唤克苏鲁之眼", out string hfReply) && hfReply.Contains("禁攻") && eyePerm.stack == 2,
            $"18B holdfire: boss summon rejected while HoldFire active ({hfReply})");
        Check(Goal18(0, "允许攻击", out _), "18B holdfire: HoldFire lifted");

        // Logistics role rejects boss & combat event summon and does NOT auto-switch role
        var logisticsRole18 = roleConfigType.GetField("Logistics", all)!.GetValue(null)!;
        var combatRole18 = roleConfigType.GetField("Combat", all)!.GetValue(null)!;
        Field(demo, "<Role>k__BackingField", logisticsRole18);
        Check(!Goal18(0, "帮我召唤克苏鲁之眼", out string logBossReply) && logBossReply.Contains("后勤助手") &&
            !(bool)demo.GetType().GetProperty("Role", all)!.GetValue(demo)!.GetType().GetProperty("AllowCombat", all)!.GetValue(demo.GetType().GetProperty("Role", all)!.GetValue(demo)!)! && eyePerm.stack == 2,
            $"18B logistics: Boss summon rejected without auto-switching role ({logBossReply})");
        actor18.inventory[0] = new Item(ItemID.BloodMoonStarter);
        Check(!Goal18(0, "触发血月", out string logEventReply) && logEventReply.Contains("后勤助手") && !Terraria.Main.bloodMoon,
            $"18B logistics: Blood Moon rejected in Logistics mode ({logEventReply})");
        var summonFacts18 = (Array)Call(tasks, "DescribeSummonFacts", actor18)!;
        Check(summonFacts18.Length == 1,
            "18B intent facts: DescribeSummonFacts exposes verified backpack summon items for intent-poll");
        var intentGoal18 = Call(tasks, "CreateGoal", "召唤血月", "", null, null, null, null)!;
        var intentRunType18 = tasks.GetType().GetNestedType("IntentRun", all)!;
        var intentSelType18 = asm.GetType("TerrariaPlayerAgent.Common.IntentSelection")!;
        var intentRun18 = Activator.CreateInstance(intentRunType18, all, null, [Activator.CreateInstance(intentSelType18)!, true], null)!;
        var summonArgsJson = System.Text.Json.JsonDocument.Parse("{\"item\":\"血泪\",\"wait\":\"none\"}").RootElement;
        object?[] prepArgs18 = ["summon_boss_or_event", intentGoal18, intentRun18, actor18, 0, summonArgsJson, null];
        var prepOffer18 = tasks.GetType().GetMethod("PrepareCheckedIntent", all)!.Invoke(tasks, prepArgs18);
        Check(prepOffer18 == null && ((string?)prepArgs18[6] ?? "").Contains("后勤助手"),
            $"18B logistics: PrepareCheckedIntent rejects model-proposed summon_boss_or_event in Logistics mode ({prepArgs18[6]})");

        // Clean up 18AB state
        Field(demo, "<Role>k__BackingField", combatRole18);
        Call(demo, "Remove");
        Call(probe, "ResetController");
    }

    // ==================== 18CD: Native Wiring, Mechanisms, Liquids & Complex Engineering ====================
    {
        Console.WriteLine("=== 18CD: Native Wiring, Mechanisms, Liquids & Complex Engineering ===");
        Terraria.Main.dayTime = true;
        Terraria.Main.hardMode = false;
        Terraria.NPC.downedGolemBoss = false;
        for (int i = 0; i < Terraria.Main.npc.Length; i++) Terraria.Main.npc[i].active = false;
        for (int i = 0; i < Terraria.Main.projectile.Length; i++) Terraria.Main.projectile[i].active = false;
        for (int i = 0; i < Terraria.Main.item.Length; i++) Terraria.Main.item[i].TurnToAir();

        void SetSolid(int x, int y, ushort tileType)
        {
            Tile t = Terraria.Main.tile[x, y];
            t.HasTile = true;
            t.TileType = tileType;
        }
        void SetLiquid(int x, int y, int liquidType, byte amount)
        {
            Tile t = Terraria.Main.tile[x, y];
            t.LiquidType = liquidType;
            t.LiquidAmount = amount;
        }

        // Prepare clean test arena (x: 10..110, y: 10..115) with solid ground at y=60
        for (int x = 10; x <= 110; x++)
        for (int y = 10; y <= 115; y++)
        {
            Terraria.Main.tile[x, y].ClearEverything();
            if (y >= 60) SetSolid(x, y, TileID.Dirt);
        }
        Terraria.Main.tileSolid[TileID.Dirt] = true;
        Terraria.Main.tileSolid[TileID.Stone] = true;
        Terraria.Main.tileSolid[TileID.WoodBlock] = true;
        Terraria.Main.tileSolid[TileID.LihzahrdBrick] = true;
        Terraria.Main.tileSolid[TileID.Platforms] = true;
        Terraria.Main.tileSolidTop[TileID.Platforms] = true;
        Terraria.Main.tileRope[TileID.Rope] = true;
        Terraria.Main.tileFrameImportant[TileID.Switches] = true;
        Terraria.Main.tileFrameImportant[TileID.Torches] = true;
        Terraria.Main.tileFrameImportant[TileID.Traps] = true;
        Terraria.Main.tileFrameImportant[TileID.MinecartTrack] = true;
        Terraria.Main.tileFrameImportant[TileID.Containers] = true;
        Terraria.Main.tileContainer[TileID.Containers] = true;
        Terraria.Wiring.Initialize();
        Terraria.Minecart.Initialize();

        var roleConfigType18cd = asm.GetType("TerrariaPlayerAgent.Common.CompanionRoleConfig")!;
        var combatRole18cd = roleConfigType18cd.GetField("Combat", all)!.GetValue(null)!;
        var logisticsRole18cd = roleConfigType18cd.GetField("Logistics", all)!.GetValue(null)!;

        // Bind controller=0 and create authoritative actor at (40, 60)
        owner.active = true; owner.dead = false; owner.position = new Vector2(36 * 16, 60 * 16 - 42);
        Netplay.Clients[0].State = 10; Netplay.Clients[0].Socket = new LocalhostTestSocket();
        Field(probe, "controller", 0); Field(probe, "controllerPlayer", owner);
        Field(probe, "controllerSocket", Netplay.Clients[0].Socket); Field(probe, "controllerToken", "t18cd");
        var actor18cd = new Player
        {
            whoAmI = 254, active = true, dead = false, width = 20, height = 42,
            statLife = 400, statLifeMax = 400, statLifeMax2 = 400,
            ConsumedLifeCrystals = 15, releaseJump = true, releaseLeft = true, releaseRight = true,
            gravDir = 1f, gravity = 0.4f, maxFallSpeed = 10f, maxRunSpeed = 3f, accRunSpeed = 3f,
            runAcceleration = 0.15f, runSlowdown = 0.2f, direction = 1,
            position = new Vector2(40 * 16, 60 * 16 - 42)
        };
        for (int i = 0; i < actor18cd.inventory.Length; i++) actor18cd.inventory[i] = new Item();
        for (int i = 0; i < actor18cd.armor.Length; i++) actor18cd.armor[i] = new Item();
        for (int i = 0; i < actor18cd.miscEquips.Length; i++) actor18cd.miscEquips[i] = new Item();
        Terraria.Main.player[254] = actor18cd;
        Field(demo, "<Actor>k__BackingField", actor18cd);
        Field(demo, "<ActorGeneration>k__BackingField", 19);
        Field(demo, "<Role>k__BackingField", combatRole18cd);
        var horizMove18cd = typeof(Player).GetMethod("HorizontalMovement", all)!;
        var dryColl18cd = typeof(Player).GetMethod("DryCollision", all)!;

        var intentSelType = asm.GetType("TerrariaPlayerAgent.Common.IntentSelection")!;
        object MakeSelection(Point? mark = null, Rectangle? area = null, Point[]? wps = null) =>
            Activator.CreateInstance(intentSelType, [mark, area, wps])!;

        bool GoalSel(int senderSlot, string text, object? sel, out string reply)
        {
            object?[] call = [senderSlot, text, sel ?? MakeSelection(), null, false];
            bool ok = (bool)tasks.GetType().GetMethod("QueueGoalWithSelection", all)!.Invoke(tasks, call)!;
            reply = (string)call[3]!;
            return ok;
        }

        void Step18cd(int ticks = 1)
        {
            for (int t = 0; t < ticks; t++)
            {
                gameTick.SetValue(null, Terraria.Main.GameUpdateCount + 1);
                Call(tasks, "UpdateOwnershipAndCompanion");
                Call(tasks, "Advance");
                Call(demo, "PreUpdatePlayers");
                horizMove18cd.Invoke(actor18cd, null);
                actor18cd.velocity.Y = Math.Min(actor18cd.velocity.Y + actor18cd.gravity, actor18cd.maxFallSpeed);
                dryColl18cd.Invoke(actor18cd, [false, false]);
            }
        }

        bool WorkIdle() => tasks.GetType().GetField("worldWork", all)!.GetValue(tasks) == null;

        // ---- 18C.1: Native wire placement, color separation, redundancy skip, removal & actuators ----
        var redWrench = new Item(ItemID.Wrench);
        var grandDesign = new Item(ItemID.WireKite);
        var cutter = new Item(ItemID.WireCutter);
        var wireStack = new Item(ItemID.Wire); wireStack.stack = 50;
        var actStack = new Item(ItemID.Actuator); actStack.stack = 10;
        var pickaxe = new Item(ItemID.CopperPickaxe);
        actor18cd.inventory[0] = redWrench;
        actor18cd.inventory[1] = wireStack;
        actor18cd.inventory[2] = cutter;
        actor18cd.inventory[3] = actStack;
        actor18cd.inventory[4] = pickaxe;

        // Connect (39, 59) to (42, 59) with Red wire (4 cells)
        Check(GoalSel(0, "wire connect red 39 59 42 59", null, out string w1Reply), $"18C wire: accepted red connect ({w1Reply})");
        Step18cd(80);
        Check(WorkIdle() && Terraria.Main.tile[39, 59].RedWire && Terraria.Main.tile[42, 59].RedWire && wireStack.stack == 46,
            $"18C wire: native Red wire placed 4 tiles and consumed 4 wire (stack={wireStack.stack})");

        // Re-running on already-wired path skips redundant placement with 0 wire consumed
        Check(!GoalSel(0, "wire place red 40 59", null, out string dupWireReply) && wireStack.stack == 46,
            $"18C wire: skips already-wired cell without wasting wire ({dupWireReply})");

        // Multicolor tool (WireKite) places Blue wire alongside existing Red wire
        actor18cd.inventory[5] = grandDesign;
        Check(GoalSel(0, "wire connect blue 39 59 41 59", null, out string wBlueReply), $"18C wire: accepted blue connect ({wBlueReply})");
        Step18cd(80);
        Check(WorkIdle() && Terraria.Main.tile[40, 59].BlueWire && Terraria.Main.tile[40, 59].RedWire && wireStack.stack == 43,
            $"18C wire: native Blue wire layered with Red wire via WireKite (stack={wireStack.stack})");

        // Remove ONLY Red wire in 39..42; Blue wire stays intact
        Check(GoalSel(0, "wire remove-area red 39 59 4 1", null, out string remRedReply), $"18C wire: accepted red removal ({remRedReply})");
        Step18cd(80);
        Check(WorkIdle() && !Terraria.Main.tile[40, 59].RedWire && Terraria.Main.tile[40, 59].BlueWire,
            "18C wire: native WireCutter removed only Red wire while preserving Blue wire");

        // Ordinary construction removal STILL refuses wired tiles
        { Tile t = Terraria.Main.tile[40, 60]; t.RedWire = true; }
        Check(!GoalSel(0, "build remove 40 60", null, out string wiredProtReply) && wiredProtReply.Contains("线路"),
            $"18C protection: ordinary build remove still protects wired tile ({wiredProtReply})");
        { Tile t = Terraria.Main.tile[40, 60]; t.RedWire = false; }

        // Place & remove Actuator on solid tile (41, 60)
        Check(GoalSel(0, "wire actuator 41 60", null, out _), "18C actuator: accepted actuator placement");
        Step18cd(40);
        Check(WorkIdle() && Terraria.Main.tile[41, 60].HasActuator && actStack.stack == 9,
            $"18C actuator: native PlaceActuator succeeded and consumed 1 actuator (stack={actStack.stack})");
        Check(GoalSel(0, "wire remove-actuator 41 60", null, out _), "18C actuator: accepted actuator removal");
        Step18cd(40);
        Check(WorkIdle() && !Terraria.Main.tile[41, 60].HasActuator,
            "18C actuator: native KillActuator removed actuator");

        // Jungle Temple wall protection before Golem
        { Tile t = Terraria.Main.tile[42, 58]; t.WallType = WallID.LihzahrdBrickUnsafe; }
        Check(GoalSel(0, "wire place red 42 58", null, out _), "18C temple: queued pre-Golem wire attempt");
        Step18cd(40);
        Check(WorkIdle() && !Terraria.Main.tile[42, 58].RedWire,
            "18C temple: native CanDoWireStuffHere blocked wiring in pre-Golem Lihzahrd Temple");
        { Tile t = Terraria.Main.tile[42, 58]; t.WallType = WallID.None; }

        // ---- 18C.2: Real mechanism circuit activation & hazard/role boundaries ----
        // Place Switch at (39, 59) and Torch at (42, 59), connect via Red wire, trigger and verify real Torch frame toggle!
        Terraria.Main.tile[39, 59].ClearEverything();
        Terraria.Main.tile[40, 59].ClearEverything();
        Terraria.Main.tile[41, 59].ClearEverything();
        Terraria.Main.tile[42, 59].ClearEverything();
        SetSolid(39, 59, TileID.Switches);
        SetSolid(42, 59, TileID.Torches);
        { Tile t = Terraria.Main.tile[42, 59]; t.TileFrameX = 0; }
        Check(GoalSel(0, "wire connect red 39 59 42 59 test", null, out string connTestReply),
            $"18C circuit: accepted connect + test ({connTestReply})");
        Step18cd(100);
        Check(WorkIdle() && Terraria.Main.tile[39, 59].RedWire && Terraria.Main.tile[42, 59].RedWire &&
            Terraria.Main.tile[42, 59].TileFrameX != 0,
            $"18C circuit: native Wiring.HitSwitchAndSync toggled connected Torch via real wire (frameX={Terraria.Main.tile[42, 59].TileFrameX})");

        // Actuated block connected to switch toggles natively
        { Tile t = Terraria.Main.tile[41, 60]; t.HasActuator = true; t.RedWire = true; t.IsActuated = false; }
        { Tile t = Terraria.Main.tile[41, 59]; t.RedWire = true; }
        Check(GoalSel(0, "wire trigger 39 59", null, out _), "18C circuit: accepted switch trigger for actuated block");
        Step18cd(40);
        Check(WorkIdle() && Terraria.Main.tile[41, 60].IsActuated,
            "18C circuit: native Wiring.TripWire actuated wired block");
        { Tile t = Terraria.Main.tile[41, 60]; t.IsActuated = false; t.HasActuator = false; t.RedWire = false; }

        // Hazard trap connected to switch: refused without allow-hazard, and refused in Logistics mode!
        SetSolid(42, 59, TileID.Traps);
        Check(!GoalSel(0, "wire trigger 39 59", null, out string trapDenyReply) && trapDenyReply.Contains("陷阱"),
            $"18C hazard: wired trap refused without explicit hazard auth ({trapDenyReply})");
        Field(demo, "<Role>k__BackingField", logisticsRole18cd);
        Check(!GoalSel(0, "wire trigger 39 59 allow-hazard", null, out string logTrapReply) && logTrapReply.Contains("后勤"),
            $"18C logistics: wired trap refused in Logistics mode even with allow-hazard ({logTrapReply})");
        Field(demo, "<Role>k__BackingField", combatRole18cd);

        // Clean test wire area
        for (int x = 38; x <= 43; x++) { Terraria.Main.tile[x, 59].ClearEverything(); }

        // ---- 18C.3: Native liquid containers (Bucket, Bottomless, Sponge, Shimmer, Lava safety) ----
        // Build enclosed stone basin at x=42..44, y=58..59 (walls at 41,45; floor at 60)
        for (int y = 58; y <= 59; y++)
        {
            SetSolid(41, y, TileID.Stone);
            SetSolid(45, y, TileID.Stone);
        }
        SetLiquid(42, 59, LiquidID.Water, 255);
        actor18cd.position = new Vector2(40 * 16, 60 * 16 - 42);
        actor18cd.inventory[6] = new Item(ItemID.EmptyBucket);
        Check(GoalSel(0, "liquid scoop water 42 59", null, out string scoopReply), $"18C liquid: accepted native scoop ({scoopReply})");
        Step18cd(40);
        bool gotWaterBucket = actor18cd.inventory.Take(50).Any(it => !it.IsAir && it.type == ItemID.WaterBucket);
        Check(WorkIdle() && Terraria.Main.tile[42, 59].LiquidAmount == 0 && gotWaterBucket,
            "18C liquid: native Player.ItemCheck_UseBuckets scooped water and converted EmptyBucket -> WaterBucket");

        // Pour WaterBucket into (43, 59) -> water appears and EmptyBucket returns!
        Check(GoalSel(0, "liquid pour water 43 59", null, out string pourReply), $"18C liquid: accepted native pour ({pourReply})");
        Step18cd(40);
        bool gotEmptyBack = actor18cd.inventory.Take(50).Any(it => !it.IsAir && it.type == ItemID.EmptyBucket);
        Check(WorkIdle() && Terraria.Main.tile[43, 59].LiquidAmount == 255 && Terraria.Main.tile[43, 59].LiquidType == LiquidID.Water && gotEmptyBack,
            "18C liquid: native WaterBucket poured real water and returned EmptyBucket");

        // Bottomless Water Bucket pours without turning into EmptyBucket
        var bottomless = new Item(ItemID.BottomlessBucket);
        actor18cd.inventory[7] = bottomless;
        Check(GoalSel(0, "liquid pour water 44 59", null, out _), "18C liquid: accepted BottomlessBucket pour");
        Step18cd(40);
        Check(WorkIdle() && Terraria.Main.tile[44, 59].LiquidAmount == 255 && bottomless.type == ItemID.BottomlessBucket,
            "18C liquid: native BottomlessBucket poured water and stayed infinite");

        // Shimmer native rules: cannot pour without BottomlessShimmerBucket; EmptyBucket cannot scoop shimmer
        Check(!GoalSel(0, "liquid pour shimmer 42 59", null, out string noShimReply) && noShimReply.Contains("无底微光桶"),
            $"18C shimmer: refused shimmer pour without BottomlessShimmerBucket ({noShimReply})");
        actor18cd.inventory[8] = new Item(ItemID.BottomlessShimmerBucket);
        Check(GoalSel(0, "liquid pour shimmer 42 59", null, out _), "18C shimmer: accepted BottomlessShimmerBucket pour");
        Step18cd(40);
        Check(WorkIdle() && Terraria.Main.tile[42, 59].LiquidAmount == 255 && Terraria.Main.tile[42, 59].LiquidType == LiquidID.Shimmer,
            "18C shimmer: native BottomlessShimmerBucket placed real Shimmer");
        Check(!GoalSel(0, "liquid scoop shimmer 42 59", null, out string noScoopShim) && noScoopShim.Contains("终极吸收绵"),
            $"18C shimmer: EmptyBucket refused to scoop Shimmer ({noScoopShim})");
        actor18cd.inventory[9] = new Item(ItemID.UltraAbsorbantSponge);
        Check(GoalSel(0, "liquid drain shimmer 42 59 1 1", null, out _), "18C shimmer: accepted UltraAbsorbantSponge drain");
        Step18cd(40);
        Check(WorkIdle() && Terraria.Main.tile[42, 59].LiquidAmount == 0,
            "18C shimmer: native UltraAbsorbantSponge drained Shimmer");

        // Lava safety check: refused without protection/allow-risk, allowed with lavaImmune
        actor18cd.inventory[10] = new Item(ItemID.LavaBucket);
        Check(!GoalSel(0, "liquid pour lava 42 59", null, out string lavaWarn) && lavaWarn.Contains("岩浆"),
            $"18C lava safety: refused lava pour without protection ({lavaWarn})");
        actor18cd.lavaImmune = true;
        Check(GoalSel(0, "liquid pour lava 42 59", null, out _), "18C lava safety: allowed lava pour with lavaImmune");
        Step18cd(40);
        Check(WorkIdle() && Terraria.Main.tile[42, 59].LiquidAmount == 255 && Terraria.Main.tile[42, 59].LiquidType == LiquidID.Lava,
            "18C lava safety: native LavaBucket placed real Lava when protected");
        actor18cd.lavaImmune = false;

        // Uncontained overflow safety refusal
        Check(!GoalSel(0, "liquid fill water 47 58 2 2", null, out string overflowWarn) && overflowWarn.Contains("外溢"),
            $"18C liquid safety: refused pouring into unenclosed area ({overflowWarn})");

        // Clean basin
        for (int x = 41; x <= 46; x++)
        for (int y = 57; y <= 59; y++) Terraria.Main.tile[x, y].ClearEverything();

        // ---- 18D.1: Horizontal tunnel with real pickaxe, protection & pick power checks ----
        // Build solid dirt wall at x=42..46, y=56..59
        for (int x = 42; x <= 46; x++)
        for (int y = 56; y <= 59; y++)
            SetSolid(x, y, TileID.Dirt);
        actor18cd.position = new Vector2(40 * 16, 60 * 16 - 42);
        actor18cd.inventory[4] = new Item(ItemID.CopperPickaxe);
        Check(GoalSel(0, "engineer tunnel 42 60 right 4 3", null, out string tunReply),
            $"18D tunnel: accepted 4-tile horizontal tunnel ({tunReply})");
        Step18cd(400);
        bool tunnelClear = true;
        for (int x = 42; x <= 45; x++)
        for (int y = 57; y <= 59; y++)
            if (Terraria.Main.tile[x, y].HasTile) tunnelClear = false;
        Check(WorkIdle() && tunnelClear && Terraria.Main.tile[42, 56].HasTile && Terraria.Main.tile[46, 58].HasTile,
            "18D tunnel: dug exact 4x3 passable horizontal tunnel via real native PickTile without bulk clearing outside bounds");

        // Protected wired block stops tunnel cleanly without destroying wire
        { Tile t = Terraria.Main.tile[46, 59]; t.RedWire = true; }
        actor18cd.position = new Vector2(44 * 16, 60 * 16 - 42);
        Check(GoalSel(0, "engineer tunnel 46 60 right 2 3", null, out _), "18D protection: queued tunnel toward wired block");
        Step18cd(120);
        Check(WorkIdle() && Terraria.Main.tile[46, 59].HasTile && Terraria.Main.tile[46, 59].RedWire,
            "18D protection: tunnel stopped before breaking protected wired block");
        { Tile t = Terraria.Main.tile[46, 59]; t.RedWire = false; }

        // Insufficient pickaxe power (Lihzahrd Brick needs 210% pick power; Copper Pickaxe is 35%)
        SetSolid(46, 59, TileID.LihzahrdBrick);
        Check(GoalSel(0, "engineer tunnel 46 60 right 1 3", null, out _), "18D pick power: queued tunnel toward Lihzahrd Brick");
        Step18cd(120);
        Check(WorkIdle() && Terraria.Main.tile[46, 59].HasTile && Terraria.Main.tile[46, 59].TileType == TileID.LihzahrdBrick,
            "18D pick power: Copper Pickaxe cleanly refused high-hardness Lihzahrd Brick");

        // Clean tunnel area
        for (int x = 42; x <= 48; x++)
        for (int y = 55; y <= 59; y++) Terraria.Main.tile[x, y].ClearEverything();

        // ---- 18D.2: Vertical shaft & hellevator continuous excavation + lava safety ----
        for (int x = 50; x <= 54; x++)
        for (int y = 60; y <= 68; y++)
            SetSolid(x, y, TileID.Dirt);
        actor18cd.position = new Vector2(51 * 16, 60 * 16 - 42);
        actor18cd.noFallDmg = true;
        Check(GoalSel(0, "engineer shaft 51 60 3 3", null, out string shaftReply),
            $"18D shaft: accepted 3x3 vertical shaft ({shaftReply})");
        Step18cd(360);
        bool shaftDug = true;
        for (int x = 51; x <= 53; x++)
        for (int y = 60; y <= 62; y++)
            if (Terraria.Main.tile[x, y].HasTile) shaftDug = false;
        Check(WorkIdle() && shaftDug && Terraria.Main.tile[51, 63].HasTile,
            "18D shaft: dug 3-wide vertical shaft continuously via real PickTile");

        // Lava directly below stops shaft cleanly when actor lacks lava immunity
        Terraria.Main.tile[52, 64].ClearEverything();
        SetLiquid(52, 64, LiquidID.Lava, 255);
        actor18cd.lavaImmune = false;
        actor18cd.position = new Vector2(51 * 16, 63 * 16 - 42);
        Check(GoalSel(0, "engineer shaft 51 63 3 3", null, out _), "18D shaft lava: queued shaft above lava");
        Step18cd(80);
        Check(WorkIdle() && Terraria.Main.tile[52, 63].HasTile,
            "18D shaft lava: halted safely above lava pocket without opening into lava");
        Terraria.Main.tile[52, 64].ClearEverything();
        SetSolid(52, 64, TileID.Dirt);

        // ---- 18D.3: Minecart track infrastructure + slope validation + real TraceTrack verification ----
        Check(!GoalSel(0, "engineer track 60 58 62 50", null, out string steepTrackReply) && steepTrackReply.Contains("45°"),
            $"18D track slope: rejected track steeper than 45 degrees ({steepTrackReply})");

        // Flat + sloped track from (60, 59) to (65, 57): 6 tiles, slope <= 1:1, with one dirt obstacle at (62, 58)
        for (int x = 58; x <= 68; x++)
        for (int y = 52; y <= 59; y++) Terraria.Main.tile[x, y].ClearEverything();
        SetSolid(62, 58, TileID.Dirt);
        var trackStack = new Item(ItemID.MinecartTrack); trackStack.stack = 20;
        actor18cd.inventory[11] = trackStack;
        actor18cd.position = new Vector2(60 * 16, 60 * 16 - 42);
        Check(GoalSel(0, "engineer track 60 59 65 57", null, out string trackReply),
            $"18D track: accepted sloped track build ({trackReply})");
        Step18cd(450);
        var lastWork18cd = tasks.GetType().GetField("lastConstruction", all)!.GetValue(tasks);
        string trackEvidenceJson = JsonSerializer.Serialize(lastWork18cd);
        Check(WorkIdle() && trackEvidenceJson.Contains("\"trackVerified\":true") && trackStack.stack == 14 &&
            !Terraria.Main.tile[62, 58].HasTile,
            $"18D track: built continuous sloped track, cleared obstacle, consumed 6 tracks (stack={trackStack.stack}), and passed native TraceTrack verification");

        // Material exhaustion preserves partial progress cleanly
        for (int x = 70; x <= 76; x++)
        for (int y = 54; y <= 59; y++) Terraria.Main.tile[x, y].ClearEverything();
        var shortTracks = new Item(ItemID.MinecartTrack); shortTracks.stack = 2;
        actor18cd.inventory[11] = shortTracks;
        actor18cd.position = new Vector2(70 * 16, 60 * 16 - 42);
        Check(GoalSel(0, "engineer track 70 59 74 59", null, out _), "18D track shortage: queued 5-tile track with only 2 tracks");
        Step18cd(200);
        Check(WorkIdle() && shortTracks.IsAir && Terraria.Main.tile[70, 59].TileType == TileID.MinecartTrack &&
            Terraria.Main.tile[71, 59].TileType == TileID.MinecartTrack && !Terraria.Main.tile[72, 59].HasTile,
            "18D track shortage: stopped cleanly with partial progress preserved when tracks ran out");

        // ---- 18D.4: Temporary facilities tracking & safe recycling ----
        var tempTracker = tempFacilitiesSystem;
        // Pre-existing player platform at (78, 59) — NOT tracked!
        Terraria.Main.tile[78, 59].ClearEverything();
        SetSolid(78, 59, TileID.Platforms);
        // AI temporary platform #1 at (80, 59) — unmodified, safe to recycle
        Terraria.Main.tile[80, 59].ClearEverything();
        SetSolid(80, 59, TileID.Platforms);
        Call(tempTracker, "RecordPlaced", new Point(80, 59), (int)TileID.Platforms, (int)ItemID.WoodPlatform, 0, "proj1", "t18cd");
        // AI temporary platform #2 at (81, 59) — modified by another player (wired!), must be SKIPPED!
        Terraria.Main.tile[81, 59].ClearEverything();
        SetSolid(81, 59, TileID.Platforms);
        { Tile t = Terraria.Main.tile[81, 59]; t.RedWire = true; }
        Call(tempTracker, "RecordPlaced", new Point(81, 59), (int)TileID.Platforms, (int)ItemID.WoodPlatform, 0, "proj1", "t18cd");

        actor18cd.position = new Vector2(80 * 16, 60 * 16 - 42);
        Check(GoalSel(0, "回收本次临时设施", null, out string cleanReply), $"18D temp: accepted cleanup ({cleanReply})");
        Step18cd(120);
        Check(WorkIdle() && !Terraria.Main.tile[80, 59].HasTile &&
            Terraria.Main.tile[81, 59].HasTile && Terraria.Main.tile[78, 59].HasTile,
            "18D temp: recycled unmodified AI temporary platform, skipped player-wired platform, preserved pre-existing player platform");

        // ---- 18D.5: 16DE SafetyPause & Resume without double consumption + MP1 non-controller rejection ----
        var visitor18cd = Terraria.Main.player[1]; visitor18cd.active = true;
        Check(!GoalSel(1, "engineer tunnel 85 60 right 3 3", null, out _),
            "18CD MP1 auth: non-controller player rejected from engineering construction");
        visitor18cd.active = false;

        // Start wiring 4 tiles, inject hostile slime mid-way -> pauses cleanly -> remove slime -> resumes and consumes exact 4 wires total!
        for (int x = 85; x <= 88; x++) Terraria.Main.tile[x, 59].ClearEverything();
        var pauseWires = new Item(ItemID.Wire); pauseWires.stack = 20;
        actor18cd.inventory[1] = pauseWires;
        actor18cd.position = new Vector2(85 * 16, 60 * 16 - 42);
        Check(GoalSel(0, "wire connect red 85 59 88 59", null, out _), "18CD 16DE: started wiring before hostile pause");
        Step18cd(2); // places 1 wire
        int wiresBeforePause = pauseWires.stack;
        var slime = new NPC { whoAmI = 0 };
        slime.SetDefaults(NPCID.BlueSlime);
        slime.active = true; slime.life = slime.lifeMax = 25; slime.damage = 10;
        slime.position = actor18cd.position + new Vector2(36, 0);
        slime.velocity = new Vector2(-2f, 0f);
        var slimeHitProbe = (Terraria.ModLoader.GlobalNPC)New("CombatHitProbe");
        typeof(Terraria.ModLoader.GlobalType<Terraria.ModLoader.GlobalNPC>).GetProperty("PerEntityIndex", all)!
            .SetValue(slimeHitProbe, (short)0);
        Field(slime, "_globals", new[] { slimeHitProbe });
        Call(slimeHitProbe, "OnSpawn", slime, null);
        Terraria.Main.npc[0] = slime;
        Step18cd(6); // triggers 16DE SafetyPause
        Check(!WorkIdle() && pauseWires.stack == wiresBeforePause,
            $"18CD 16DE: paused wiring on hostile encounter without consuming extra wire (stack={pauseWires.stack})");
        slime.active = false;
        Step18cd(160); // 90-tick safety window + remaining 3 wire placements
        Check(WorkIdle() && Terraria.Main.tile[85, 59].RedWire && Terraria.Main.tile[88, 59].RedWire && pauseWires.stack == 16,
            $"18CD 16DE: resumed after safe window and finished with exact 4 wires total consumed (stack={pauseWires.stack})");

        // Stop mid-engineering preserves completed tiles and prevents further edits
        for (int x = 90; x <= 93; x++)
        for (int y = 57; y <= 59; y++)
            SetSolid(x, y, TileID.Dirt);
        actor18cd.position = new Vector2(89 * 16, 60 * 16 - 42);
        Check(GoalSel(0, "engineer tunnel 90 60 right 4 3", null, out _), "18D stop: started tunnel before mid-way stop");
        Step18cd(40);
        Check(GoalSel(0, "停止施工", null, out _), "18D stop: stopped construction mid-way");
        bool afterStopUntouched = Terraria.Main.tile[93, 58].HasTile;
        Step18cd(40);
        Check(WorkIdle() && afterStopUntouched && Terraria.Main.tile[93, 58].HasTile,
            "18D stop: halted immediately preserving completed tiles and making no further edits");

        Call(demo, "Remove");
        Call(probe, "ResetController");
    }

    // ==================== 18.1P: Dash Capability/Routing Decoupling & Circuit Inspection Completeness ====================
    {
        Console.WriteLine("=== 18.1P: Dash Decoupling & Incremental Circuit Risk Inspection ===");
        var nativeDashType = asm.GetType("TerrariaPlayerAgent.Common.NativeDash")!;
        var terrainRouteType = asm.GetType("TerrariaPlayerAgent.Common.TerrainRoute")!;
        var nativeWiringType = asm.GetType("TerrariaPlayerAgent.Common.NativeWiring")!;
        var circuitInspectorType = nativeWiringType.GetNestedType("CircuitInspector", all)!;
        var wireConnSessionType = nativeWiringType.GetNestedType("WireConnectivitySession", all)!;
        var wireColorType = asm.GetType("TerrariaPlayerAgent.Common.WireColor")!;
        var roleConfigType181 = asm.GetType("TerrariaPlayerAgent.Common.CompanionRoleConfig")!;
        var combatRole181 = roleConfigType181.GetField("Combat", all)!.GetValue(null)!;
        var logisticsRole181 = roleConfigType181.GetField("Logistics", all)!.GetValue(null)!;
        var redWireEnum = Enum.Parse(wireColorType, "Red");

        Terraria.Main.maxTilesX = 128;
        Terraria.Main.maxTilesY = 128;
        Terraria.Main.tile = (Tilemap)Activator.CreateInstance(typeof(Tilemap), all, null, new object[] { (ushort)128, (ushort)128 }, null)!;
        Terraria.Main.tileSolid[TileID.Dirt] = true;
        Terraria.Main.tileSolid[TileID.Stone] = true;
        Terraria.Main.tileSolid[TileID.Platforms] = true;
        Terraria.Main.tileSolidTop[TileID.Platforms] = true;
        for (int x = 4; x < 124; x++)
        {
            Tile t = Terraria.Main.tile[x, 50];
            t.HasTile = true; t.TileType = TileID.Dirt;
        }
        for (int i = 0; i < Terraria.Main.npc.Length; i++) Terraria.Main.npc[i] = new NPC { whoAmI = i };
        for (int i = 0; i < Terraria.Main.projectile.Length; i++) Terraria.Main.projectile[i] = new Projectile { whoAmI = i };

        var sock181 = new LocalhostTestSocket();
        Netplay.Clients[0].State = 10; Netplay.Clients[0].IsActive = true; Netplay.Clients[0].Socket = sock181;
        owner = Terraria.Main.player[0];
        owner.active = true; owner.dead = false; owner.statLife = 400; owner.statLifeMax = 400; owner.statLifeMax2 = 400;
        owner.position = new Vector2(15 * 16f, 50 * 16f - 42);
        Field(probe, "controller", 0); Field(probe, "controllerPlayer", owner);
        Field(probe, "controllerSocket", sock181); Field(probe, "controllerToken", "t181p");

        var actor181 = new Player
        {
            whoAmI = 254, active = true, dead = false, width = 20, height = 42,
            statLife = 200, statLifeMax = 200, statLifeMax2 = 200,
            releaseJump = true, releaseLeft = true, releaseRight = true,
            gravDir = 1f, gravity = 0.4f, maxFallSpeed = 10f, maxRunSpeed = 3f, accRunSpeed = 3f,
            runAcceleration = 0.15f, runSlowdown = 0.2f, direction = 1,
            position = new Vector2(12 * 16f, 50 * 16f - 42)
        };
        for (int i = 0; i < actor181.inventory.Length; i++) actor181.inventory[i] = new Item();
        for (int i = 0; i < actor181.armor.Length; i++) actor181.armor[i] = new Item();
        for (int i = 0; i < actor181.miscEquips.Length; i++) actor181.miscEquips[i] = new Item();
        Terraria.Main.player[254] = actor181;
        Field(demo, "<Actor>k__BackingField", actor181);
        Field(demo, "<ActorGeneration>k__BackingField", 181);
        Call(demo, "ApplyRole", combatRole181);
        Call(dashSystem, "Reset");

        var dashMove181 = typeof(Player).GetMethod("DashMovement", all)!;
        var horizMove181 = typeof(Player).GetMethod("HorizontalMovement", all)!;
        var dryColl181 = typeof(Player).GetMethod("DryCollision", all)!;

        // ---- 18.1P-A.1: Unsampled & sampled dash reach exceed old 224px/320px caps ----
        actor181.dashType = 1; actor181.dash = 1; actor181.dashDelay = 0; actor181.dashTime = 0;
        actor181.maxRunSpeed = 12f; actor181.accRunSpeed = 12f; // fast modded/buffed unsampled speed
        var fastUnsampledCap = Call(dashSystem, "EvaluateCapability", actor181, 181)!;
        float fastUnsampledReach = (float)fastUnsampledCap.GetType().GetProperty("EstimatedReach", all)!.GetValue(fastUnsampledCap)!;
        float fastUnsampledSafety = (float)fastUnsampledCap.GetType().GetProperty("SafetyCorridorReach", all)!.GetValue(fastUnsampledCap)!;
        bool fastUnsampledFlag = (bool)fastUnsampledCap.GetType().GetProperty("Sampled", all)!.GetValue(fastUnsampledCap)!;
        Check(!fastUnsampledFlag && fastUnsampledReach > 224f && fastUnsampledSafety > fastUnsampledReach,
            $"18.1P-A unsampled: high-speed unsampled dash exceeds old 224px cap (reach={fastUnsampledReach:F1}, safety={fastUnsampledSafety:F1})");

        // Restore vanilla base run speed and perform genuine Tabi double-tap dash sampling
        actor181.maxRunSpeed = 3f; actor181.accRunSpeed = 3f; actor181.velocity = Vector2.Zero;
        actor181.position = new Vector2(12 * 16f, 50 * 16f - 42);
        float tabiStartX = actor181.position.X;
        Check((bool)Call(demo, "TryStartDash", 1, 10)!, "18.1P-A dash: started genuine Tabi double-tap");
        for (int tick = 0; tick < 100; tick++)
        {
            gameTick.SetValue(null, Terraria.Main.GameUpdateCount + 1);
            Call(demo, "PreUpdatePlayers");
            horizMove181.Invoke(actor181, null);
            dashMove181.Invoke(actor181, null);
            actor181.position += actor181.velocity;
            actor181.releaseRight = !actor181.controlRight;
            actor181.releaseLeft = !actor181.controlLeft;
        }
        float tabiDisp = actor181.position.X - tabiStartX;
        var tabiCap = Call(dashSystem, "EvaluateCapability", actor181, 181)!;
        float tabiReach = (float)tabiCap.GetType().GetProperty("EstimatedReach", all)!.GetValue(tabiCap)!;
        float tabiSafety = (float)tabiCap.GetType().GetProperty("SafetyCorridorReach", all)!.GetValue(tabiCap)!;
        bool tabiSampled = (bool)tabiCap.GetType().GetProperty("Sampled", all)!.GetValue(tabiCap)!;
        Check(tabiSampled && tabiDisp > 320f && tabiReach > 320f && tabiSafety > tabiReach,
            $"18.1P-A sampled: Tabi sampled reach exceeds old 320px cap without truncation (actual={tabiDisp:F1}, reach={tabiReach:F1}, safety={tabiSafety:F1})");

        // ---- 18.1P-A.2: Long-distance (>240px old cap, >256px SearchHalfWidth) dash candidate generation ----
        // Carve a 19-tile (304px) chasm from x=24..42 so walking/normal jump cannot cross; landing at x=43..70 (dx=336px!)
        for (int x = 24; x <= 42; x++) Terraria.Main.tile[x, 50].ClearEverything();
        actor181.position = new Vector2(22 * 16f, 50 * 16f - 42); // feet.X = 362
        actor181.velocity = Vector2.Zero; actor181.dashDelay = 0; actor181.dashTime = 0;
        var route181 = Activator.CreateInstance(terrainRouteType)!;
        Vector2 longDashGoal = new Vector2(43 * 16f + 8f, 50 * 16f); // feet.X = 696, dx = 334px > 240px & > 256px!
        bool plannedLongDash = false;
        for (int tick = 0; tick < 30; tick++)
        {
            gameTick.SetValue(null, Terraria.Main.GameUpdateCount + 1);
            var prog = Call(route181, "Advance", demo, actor181, longDashGoal, 10f, 16f, false, false)!;
            var runningStep = terrainRouteType.GetField("running", all)!.GetValue(route181);
            if (runningStep != null)
            {
                string mot = runningStep.GetType().GetProperty("Motion", all)!.GetValue(runningStep)!.ToString()!;
                Vector2 stepFeet = (Vector2)runningStep.GetType().GetProperty("Feet", all)!.GetValue(runningStep)!;
                if (mot == "Dash" && stepFeet.X - actor181.Bottom.X > 240f)
                {
                    plannedLongDash = true;
                    break;
                }
            }
            if (prog.ToString() == "Blocked") break;
        }
        Check(plannedLongDash, "18.1P-A routing: TerrainRoute generated long-distance Dash candidate (>240px old cap, across 304px chasm)");
        Call(demo, "Stop");
        Call(route181, "Clear");
        for (int x = 24; x <= 42; x++) { Tile t = Terraria.Main.tile[x, 50]; t.HasTile = true; t.TileType = TileID.Dirt; }

        // ---- 18.1P-A.3: Equipment change invalidates cached dash profile ----
        actor181.armor[4] = new Item(ItemID.HermesBoots);
        actor181.accRunSpeed = 6f;
        var afterEquipProfile = Call(dashSystem, "CurrentProfile", actor181, 181);
        var afterEquipCap = Call(dashSystem, "EvaluateCapability", actor181, 181)!;
        Check(afterEquipProfile == null && !(bool)afterEquipCap.GetType().GetProperty("Sampled", all)!.GetValue(afterEquipCap)!,
            "18.1P-A equip invalidation: equipping speed accessory invalidates prior dash sample cache");
        actor181.armor[4] = new Item();
        actor181.accRunSpeed = 3f;

        // ---- 18.1P-A.4: Safety detection — obstacle, unsafe landing, far NPC beyond old cap, unknown third-party dash, unverified range ----
        actor181.position = new Vector2(20 * 16f, 50 * 16f - 42); // feet = (330, 800)
        actor181.dashType = 1; actor181.dash = 1; actor181.dashDelay = 0; actor181.velocity = Vector2.Zero;
        for (int y = 47; y <= 49; y++) { Tile t = Terraria.Main.tile[28, y]; t.HasTile = true; t.TileType = TileID.Stone; }
        var wallAssess = Call(dashSystem, "AssessDashSafety", actor181, actor181.Bottom, new Vector2(36 * 16f, 50 * 16f), 1, 181, true, null, null, false)!;
        Check(!(bool)wallAssess.GetType().GetProperty("IsSafe", all)!.GetValue(wallAssess)! &&
            wallAssess.GetType().GetProperty("Status", all)!.GetValue(wallAssess)!.ToString() == "BlockedByObstacle",
            "18.1P-A safety: obstacle wall in dash corridor detected as BlockedByObstacle");
        for (int y = 47; y <= 49; y++) Terraria.Main.tile[28, y].ClearEverything();

        // Unsafe landing (3-tile pit with no floor support under the 20px player hitbox)
        for (int x = 35; x <= 37; x++) Terraria.Main.tile[x, 50].ClearEverything();
        var badLandingAssess = Call(dashSystem, "AssessDashSafety", actor181, actor181.Bottom, new Vector2(36 * 16f + 8f, 50 * 16f), 1, 181, true, null, null, false)!;
        Check(!(bool)badLandingAssess.GetType().GetProperty("IsSafe", all)!.GetValue(badLandingAssess)! &&
            badLandingAssess.GetType().GetProperty("Status", all)!.GetValue(badLandingAssess)!.ToString() == "UnsafeLanding",
            "18.1P-A safety: unstandable dash landing rejected as UnsafeLanding");
        for (int x = 35; x <= 37; x++) { Tile t = Terraria.Main.tile[x, 50]; t.HasTile = true; t.TileType = TileID.Dirt; }

        // Contact-damaging dash (EoC dashType=2) with hostile NPC at dx=280px (beyond old 224/240px cap!) in Logistics mode
        actor181.dashType = 2; actor181.dash = 2; actor181.dashDelay = 0;
        var farSlime = Terraria.Main.npc[8];
        farSlime.SetDefaults(NPCID.BlueSlime);
        farSlime.active = true; farSlime.life = farSlime.lifeMax = 25;
        farSlime.position = new Vector2(actor181.position.X + 280f, 50 * 16f - farSlime.height);
        var farNpcAssess = Call(dashSystem, "AssessDashSafety", actor181, actor181.Bottom, new Vector2(actor181.Bottom.X + 160f, 50 * 16f), 1, 181, false, null, null, false)!;
        Check(!(bool)farNpcAssess.GetType().GetProperty("IsSafe", all)!.GetValue(farNpcAssess)! &&
            farNpcAssess.GetType().GetProperty("Status", all)!.GetValue(farNpcAssess)!.ToString() == "BlockedByRestrictedNpc",
            "18.1P-A safety: Logistics contact-dash check covers full safety reach beyond old 224px/240px cap (NPC at 280px blocked)");
        farSlime.active = false;

        // Unknown third-party dash mechanism (dashType=9) explicitly reports uncertainty and never defaults to safe
        actor181.dashType = 9; actor181.dash = 9; actor181.dashDelay = 0;
        var modCap = Call(dashSystem, "EvaluateCapability", actor181, 181)!;
        var modAssessCombat = Call(dashSystem, "AssessDashSafety", actor181, actor181.Bottom, new Vector2(actor181.Bottom.X + 120f, 50 * 16f), 1, 181, true, null, null, false)!;
        var modAssessLog = Call(dashSystem, "AssessDashSafety", actor181, actor181.Bottom, new Vector2(actor181.Bottom.X + 120f, 50 * 16f), 1, 181, false, null, null, false)!;
        Check((bool)modCap.GetType().GetProperty("IsUncertain", all)!.GetValue(modCap)! &&
            modCap.GetType().GetProperty("Confidence", all)!.GetValue(modCap)!.ToString() == "UnverifiedMod" &&
            !(bool)modAssessCombat.GetType().GetProperty("IsSafe", all)!.GetValue(modAssessCombat)! &&
            modAssessCombat.GetType().GetProperty("Status", all)!.GetValue(modAssessCombat)!.ToString() == "UncertainMechanism" &&
            !(bool)modAssessLog.GetType().GetProperty("IsSafe", all)!.GetValue(modAssessLog)! &&
            modAssessLog.GetType().GetProperty("Status", all)!.GetValue(modAssessLog)!.ToString() == "UncertainMechanism",
            "18.1P-A third-party uncertainty: unknown dashType=9 reports UnverifiedMod/UncertainMechanism instead of defaulting safe");

        // Truncated safety check range explicitly reports UncertainUnverifiedRange
        actor181.dashType = 1; actor181.dash = 1; actor181.dashDelay = 0;
        var shortRangeAssess = Call(dashSystem, "AssessDashSafety", actor181, actor181.Bottom, new Vector2(actor181.Bottom.X + 80f, 50 * 16f), 1, 181, true, null, 80f, false)!;
        Check(!(bool)shortRangeAssess.GetType().GetProperty("IsSafe", all)!.GetValue(shortRangeAssess)! &&
            shortRangeAssess.GetType().GetProperty("Status", all)!.GetValue(shortRangeAssess)!.ToString() == "UncertainUnverifiedRange",
            "18.1P-A unverified range: truncated safety scan reports UncertainUnverifiedRange instead of Safe");

        // ---- 18.1P-A.5: Continuous search with high-reach dash stays strictly within compute budget ----
        for (int y = 44; y <= 50; y++)
        {
            Tile tL = Terraria.Main.tile[16, y]; tL.HasTile = true; tL.TileType = TileID.Stone;
            Tile tR = Terraria.Main.tile[24, y]; tR.HasTile = true; tR.TileType = TileID.Stone;
        }
        for (int x = 16; x <= 24; x++) { Tile tTop = Terraria.Main.tile[x, 44]; tTop.HasTile = true; tTop.TileType = TileID.Stone; }
        actor181.position = new Vector2(20 * 16f, 50 * 16f - 42);
        actor181.velocity = Vector2.Zero;
        actor181.maxRunSpeed = 10f; actor181.accRunSpeed = 10f;
        Call(route181, "Clear");
        string budgetResult = "Moving";
        for (int tick = 0; tick < 250; tick++)
        {
            gameTick.SetValue(null, Terraria.Main.GameUpdateCount + 1);
            budgetResult = Call(route181, "Advance", demo, actor181, new Vector2(90 * 16f, 50 * 16f), 10f, 16f, true, false)!.ToString()!;
            if (budgetResult == "Blocked") break;
        }
        var lastSearch = ((int Nodes, int Expansions, int Work))terrainRouteType.GetProperty("LastSearch", all)!.GetValue(route181)!;
        Check(budgetResult == "Blocked" && lastSearch.Work <= 72_000 && lastSearch.Nodes <= 1024,
            $"18.1P-A budget: continuous unreachable dash search stayed bounded (result={budgetResult}, nodes={lastSearch.Nodes}, work={lastSearch.Work})");

        // ---- 18.1P-B: Circuit Risk Inspection Completeness & Incremental Traversal ----
        Terraria.Main.tile = (Tilemap)Activator.CreateInstance(typeof(Tilemap), all, null, new object[] { (ushort)128, (ushort)128 }, null)!;
        Terraria.Main.tileSolid[TileID.Dirt] = true;
        Terraria.Main.tileSolid[TileID.Stone] = true;
        Terraria.Main.tileSolid[TileID.Traps] = true;
        Terraria.Main.tileFrameImportant[TileID.Switches] = true;
        Terraria.Main.tileFrameImportant[TileID.Torches] = true;
        Wiring.Initialize();

        void SetTile181(int x, int y, ushort type)
        {
            Tile t = Terraria.Main.tile[x, y];
            t.HasTile = true; t.TileType = type; t.IsActuated = false;
        }
        // Actor platform near (10, 60)
        for (int x = 6; x <= 16; x++) SetTile181(x, 61, TileID.Dirt);
        actor181.position = new Vector2(10 * 16f, 61 * 16f - 42);
        actor181.velocity = Vector2.Zero; actor181.dashType = 0; actor181.dash = 0;
        actor181.maxRunSpeed = 3f; actor181.accRunSpeed = 3f;
        Call(demo, "Stop");
        Call(demo, "ApplyRole", combatRole181);

        var intentSelType181 = asm.GetType("TerrariaPlayerAgent.Common.IntentSelection")!;
        bool Goal181(int sender, string text, out string reply)
        {
            object sel = Activator.CreateInstance(intentSelType181, [null, null, null])!;
            object?[] p = [sender, text, sel, null, false];
            bool ok = (bool)tasks.GetType().GetMethod("QueueGoalWithSelection", all)!.Invoke(tasks, p)!;
            reply = (string)p[3]!;
            return ok;
        }
        void Step181(int ticks = 1)
        {
            for (int i = 0; i < ticks; i++)
            {
                gameTick.SetValue(null, Terraria.Main.GameUpdateCount + 1);
                Call(tasks, "UpdateOwnershipAndCompanion");
                Call(tasks, "Advance");
                Call(demo, "PreUpdatePlayers");
                horizMove181.Invoke(actor181, null);
                actor181.velocity.Y = Math.Min(actor181.velocity.Y + actor181.gravity, actor181.maxFallSpeed);
                dryColl181.Invoke(actor181, [false, false]);
            }
        }
        bool WorkIdle181() => tasks.GetType().GetField("worldWork", all)!.GetValue(tasks) == null;

        // 18.1P-B.1: Small safe circuit
        SetTile181(8, 59, TileID.Switches);
        SetTile181(12, 59, TileID.Torches);
        { Tile t = Terraria.Main.tile[12, 59]; t.TileFrameX = 0; }
        for (int x = 8; x <= 12; x++) { Tile t = Terraria.Main.tile[x, 59]; t.RedWire = true; }
        var smallRep = nativeWiringType.GetMethod("InspectCircuit", all)!.Invoke(null, [new Point(8, 59), null, 2048])!;
        Check(smallRep.GetType().GetProperty("Status", all)!.GetValue(smallRep)!.ToString() == "CompleteSafe" &&
            (bool)smallRep.GetType().GetProperty("ConfirmedSafe", all)!.GetValue(smallRep)! &&
            (int)smallRep.GetType().GetProperty("PendingFrontierCount", all)!.GetValue(smallRep)! == 0,
            "18.1P-B small circuit: InspectCircuit returns CompleteSafe with ConfirmedSafe=true");
        Check(Goal181(0, "wire trigger 8 59", out _), "18.1P-B small circuit: accepted switch trigger");
        Step181(30);
        Check(WorkIdle181() && Terraria.Main.tile[12, 59].TileFrameX != 0,
            "18.1P-B small circuit: native trigger toggled Torch");
        for (int x = 8; x <= 12; x++) Terraria.Main.tile[x, 59].ClearEverything();

        // 18.1P-B.2: Large serpentine circuit (>2,048 old budget = 2,729 wire tiles!) with far Dart Trap past tile 2,700
        int expectedLargeTiles = 0;
        for (int rowIdx = 0; rowIdx < 26; rowIdx++)
        {
            int y = 60 + rowIdx * 2;
            for (int x = 10; x <= 113; x++)
            {
                Tile t = Terraria.Main.tile[x, y];
                t.RedWire = true;
                expectedLargeTiles++;
            }
            if (rowIdx < 25)
            {
                int connX = rowIdx % 2 == 0 ? 113 : 10;
                Tile conn = Terraria.Main.tile[connX, y + 1];
                conn.RedWire = true;
                expectedLargeTiles++;
            }
        }
        Point largeSw = new Point(10, 60);
        Point largeFarEnd = new Point(10, 110);
        SetTile181(largeSw.X, largeSw.Y, TileID.Switches);
        SetTile181(largeFarEnd.X, largeFarEnd.Y, TileID.Traps);

        // Single-shot InspectCircuit (budget 2048) MUST report Incomplete (never CompleteSafe!)
        var truncRep = nativeWiringType.GetMethod("InspectCircuit", all)!.Invoke(null, [largeSw, null, 2048])!;
        Check(truncRep.GetType().GetProperty("Status", all)!.GetValue(truncRep)!.ToString() == "Incomplete" &&
            !(bool)truncRep.GetType().GetProperty("IsComplete", all)!.GetValue(truncRep)! &&
            !(bool)truncRep.GetType().GetProperty("ConfirmedSafe", all)!.GetValue(truncRep)! &&
            (int)truncRep.GetType().GetProperty("PendingFrontierCount", all)!.GetValue(truncRep)! > 0,
            $"18.1P-B large circuit: single-shot 2048-budget InspectCircuit explicitly reports Incomplete (total={expectedLargeTiles})");

        // Single-shot AreConnectedByWire (budget 2048) MUST report Incomplete (never Disconnected!)
        var truncConn = nativeWiringType.GetMethod("AreConnectedByWire", all)!.Invoke(null, [largeSw, largeFarEnd, redWireEnum, 2048])!;
        Check(truncConn.GetType().GetProperty("Status", all)!.GetValue(truncConn)!.ToString() == "Incomplete" &&
            (bool)truncConn.GetType().GetProperty("IsIncomplete", all)!.GetValue(truncConn)! &&
            !(bool)truncConn.GetType().GetProperty("IsConfirmedDisconnected", all)!.GetValue(truncConn)!,
            "18.1P-B connectivity: single-shot 2048-budget AreConnectedByWire returns Incomplete instead of Disconnected");

        // Single-shot TriggerMechanism on incomplete large circuit: refused in Logistics (even with allowHazardous=true) & Combat without auth
        Func<bool> alwaysOwns = () => true;
        var trigIncLog = nativeWiringType.GetMethod("TriggerMechanism", all)!.Invoke(null, [actor181, largeSw, true, false, alwaysOwns, null, null])!;
        var trigIncCombat = nativeWiringType.GetMethod("TriggerMechanism", all)!.Invoke(null, [actor181, largeSw, false, true, alwaysOwns, null, null])!;
        Check(trigIncLog.GetType().GetProperty("Status", all)!.GetValue(trigIncLog)!.ToString() == "failed" &&
            trigIncCombat.GetType().GetProperty("Status", all)!.GetValue(trigIncCombat)!.ToString() == "failed",
            "18.1P-B incomplete trigger: single-shot TriggerMechanism refuses incomplete circuit in Logistics (even allowHazardous) and Combat (no auth)");

        // Incremental WiringAndLiquidOrder detects far Trap beyond old 2048 limit in BOTH Combat (no auth) and Logistics (even with allow-hazard)!
        Check(Goal181(0, "wire trigger 10 60", out _), "18.1P-B incremental trap: accepted large-circuit inspection task in Combat");
        Step181(40);
        var jsonOpts181 = new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        var lastWorkCombatTrap = tasks.GetType().GetField("lastWorldWork", all)!.GetValue(tasks);
        string combatTrapJson = JsonSerializer.Serialize(lastWorkCombatTrap, jsonOpts181);
        Check(WorkIdle181() && combatTrapJson.Contains("hazard_confirmation_required") && combatTrapJson.Contains("陷阱"),
            $"18.1P-B far trap (Combat): incremental inspection discovered Dart Trap past 2048 tiles and refused untriggered ({combatTrapJson})");

        Call(demo, "ApplyRole", logisticsRole181);
        Check(Goal181(0, "wire trigger 10 60 allow-hazard", out _), "18.1P-B incremental trap (Logistics): accepted inspection before trigger");
        Step181(40);
        var lastWorkLogTrap = tasks.GetType().GetField("lastWorldWork", all)!.GetValue(tasks);
        string logTrapJson = JsonSerializer.Serialize(lastWorkLogTrap, jsonOpts181);
        Check(WorkIdle181() && logTrapJson.Contains("logistics_combat_hazard"),
            $"18.1P-B far trap (Logistics): incremental inspection discovered Dart Trap past 2048 tiles and hard-denied even with allow-hazard ({logTrapJson})");

        // 18.1P-B.3: Pause, Resume, Cancel, and Live Circuit Modification Invalidation (direct wire edit + adjacent branch addition)
        var inspPause = Activator.CreateInstance(circuitInspectorType, all, null, [largeSw, null], null)!;
        var pStep1 = Call(inspPause, "Step", 256, 512)!;
        int visitedBeforePause = (int)pStep1.GetType().GetProperty("WireTiles", all)!.GetValue(pStep1)!;
        Call(inspPause, "Pause");
        var pStepPaused = Call(inspPause, "Step", 256, 512)!;
        Check((int)pStepPaused.GetType().GetProperty("WireTiles", all)!.GetValue(pStepPaused)! == visitedBeforePause &&
            pStepPaused.GetType().GetProperty("Status", all)!.GetValue(pStepPaused)!.ToString() == "Incomplete",
            "18.1P-B pause: CircuitInspector preserves frontier with zero work while paused");
        Call(inspPause, "Resume");
        var pStepResumed = Call(inspPause, "Step", 256, 512)!;
        Check((int)pStepResumed.GetType().GetProperty("WireTiles", all)!.GetValue(pStepResumed)! > visitedBeforePause,
            "18.1P-B resume: CircuitInspector resumes cleanly from preserved frontier");

        // Mutate an already-visited wire tile mid-inspection -> rolling check / verification detects Invalidated before completion!
        { Tile mut = Terraria.Main.tile[15, 60]; mut.RedWire = false; }
        object? pStepInv1 = null;
        for (int s = 0; s < 30; s++)
        {
            pStepInv1 = Call(inspPause, "Step", 256, 512)!;
            if ((bool)pStepInv1.GetType().GetProperty("IsInvalidated", all)!.GetValue(pStepInv1)!) break;
        }
        Check(pStepInv1 != null &&
            pStepInv1.GetType().GetProperty("Status", all)!.GetValue(pStepInv1)!.ToString() == "Invalidated" &&
            (bool)pStepInv1.GetType().GetProperty("IsInvalidated", all)!.GetValue(pStepInv1)!,
            "18.1P-B invalidation: cutting an already-visited wire invalidates ongoing inspection before completion");
        { Tile mut = Terraria.Main.tile[15, 60]; mut.RedWire = true; }

        // Add a NEW adjacent wire branch off an already-visited wire tile mid-inspection -> NeighborWireMask detects Invalidated!
        var inspBranch = Activator.CreateInstance(circuitInspectorType, all, null, [largeSw, null], null)!;
        Call(inspBranch, "Step", 256, 512);
        { Tile adj = Terraria.Main.tile[15, 59]; adj.RedWire = true; }
        object? invBranchRep = null;
        for (int s = 0; s < 30; s++)
        {
            invBranchRep = Call(inspBranch, "Step", 256, 512)!;
            if ((bool)invBranchRep.GetType().GetProperty("IsInvalidated", all)!.GetValue(invBranchRep)!) break;
        }
        Check(invBranchRep != null && invBranchRep.GetType().GetProperty("Status", all)!.GetValue(invBranchRep)!.ToString() == "Invalidated",
            "18.1P-B invalidation: adding adjacent wire branch off visited tile invalidates inspection");
        { Tile adj = Terraria.Main.tile[15, 59]; adj.RedWire = false; }

        // Cancel stops inspection cleanly
        var inspCancel = Activator.CreateInstance(circuitInspectorType, all, null, [largeSw, null], null)!;
        Call(inspCancel, "Step", 128, 512);
        Call(inspCancel, "Cancel");
        var cancelRep = Call(inspCancel, "Step", 256, 512)!;
        Check((bool)circuitInspectorType.GetProperty("IsCancelled", all)!.GetValue(inspCancel)! &&
            cancelRep.GetType().GetProperty("Status", all)!.GetValue(cancelRep)!.ToString() == "Invalidated",
            "18.1P-B cancel: cancelling CircuitInspector halts further traversal cleanly");

        // 18.1P-B.4: After removing far Trap -> large safe circuit (>2,700 tiles) completes & triggers normally even in Logistics mode!
        SetTile181(largeFarEnd.X, largeFarEnd.Y, TileID.Torches);
        { Tile farTorch = Terraria.Main.tile[largeFarEnd.X, largeFarEnd.Y]; farTorch.TileFrameX = 0; }
        var connSession = Activator.CreateInstance(wireConnSessionType, all, null, [largeSw, largeFarEnd, redWireEnum], null)!;
        object? connFinal = null;
        int connSlices = 0;
        for (int s = 0; s < 30; s++)
        {
            connSlices++;
            connFinal = Call(connSession, "Step", 256, 512)!;
            if (!(bool)connFinal.GetType().GetProperty("IsIncomplete", all)!.GetValue(connFinal)!) break;
        }
        Check(connSlices > 1 && connFinal != null && (bool)connFinal.GetType().GetProperty("IsConnected", all)!.GetValue(connFinal)!,
            $"18.1P-B large connectivity: incremental WireConnectivitySession confirmed Connected across {expectedLargeTiles} tiles in {connSlices} slices");

        // Trigger the 2,729-tile safe circuit via WiringAndLiquidOrder in Logistics mode!
        Call(demo, "ApplyRole", logisticsRole181);
        Check(Goal181(0, "wire trigger 10 60", out _), "18.1P-B large safe (Logistics): accepted large safe circuit trigger");
        Step181(60);
        Check(WorkIdle181() && Terraria.Main.tile[largeFarEnd.X, largeFarEnd.Y].TileFrameX != 0,
            $"18.1P-B large safe (Logistics): incremental check finished all {expectedLargeTiles} tiles and natively toggled far Torch (frameX={Terraria.Main.tile[largeFarEnd.X, largeFarEnd.Y].TileFrameX})");

        // 18.1P-B.5: Closed loops, multi-branch & multi-color channel isolation
        // Build a 4x4 closed Red wire ring (20..23, 20..23) + branch (24..25, 20) with Torch at (25, 20), Switch at (20, 20)
        void SetRedWire181(int x, int y) { Tile t = Terraria.Main.tile[x, y]; t.RedWire = true; }
        void SetBlueWire181(int x, int y) { Tile t = Terraria.Main.tile[x, y]; t.BlueWire = true; }
        for (int x = 20; x <= 23; x++) { SetRedWire181(x, 20); SetRedWire181(x, 23); }
        for (int y = 20; y <= 23; y++) { SetRedWire181(20, y); SetRedWire181(23, y); }
        SetRedWire181(24, 20); SetRedWire181(25, 20);
        SetTile181(20, 20, TileID.Switches);
        SetTile181(25, 20, TileID.Torches);
        // Crossing Blue wire (22, 18..25) with Trap at (22, 25) — NOT on Switch (20, 20)
        for (int y = 18; y <= 25; y++) SetBlueWire181(22, y);
        SetTile181(22, 25, TileID.Traps);

        var loopRep = nativeWiringType.GetMethod("InspectCircuit", all)!.Invoke(null, [new Point(20, 20), null, 2048])!;
        int loopTiles = (int)loopRep.GetType().GetProperty("WireTiles", all)!.GetValue(loopRep)!;
        int loopLights = ((System.Collections.ICollection)loopRep.GetType().GetProperty("Lights", all)!.GetValue(loopRep)!).Count;
        int loopTraps = ((System.Collections.ICollection)loopRep.GetType().GetProperty("Traps", all)!.GetValue(loopRep)!).Count;
        Check(loopRep.GetType().GetProperty("Status", all)!.GetValue(loopRep)!.ToString() == "CompleteSafe" &&
            loopTiles == 14 && loopLights == 1 && loopTraps == 0,
            $"18.1P-B loop & color isolation: closed loop + branch visited exact 14 Red tiles, 1 Torch, 0 Blue Trap leakage");

        // Now connect Blue wire to Switch (20, 20) -> inspects both Red and Blue channels independently
        SetBlueWire181(20, 20);
        SetBlueWire181(21, 20);
        var dualColorRep = nativeWiringType.GetMethod("InspectCircuit", all)!.Invoke(null, [new Point(20, 20), null, 2048])!;
        int dualLights = ((System.Collections.ICollection)dualColorRep.GetType().GetProperty("Lights", all)!.GetValue(dualColorRep)!).Count;
        int dualTraps = ((System.Collections.ICollection)dualColorRep.GetType().GetProperty("Traps", all)!.GetValue(dualColorRep)!).Count;
        int dualColorCount = ((Array)dualColorRep.GetType().GetProperty("Colors", all)!.GetValue(dualColorRep)!).Length;
        Check(dualColorRep.GetType().GetProperty("Status", all)!.GetValue(dualColorRep)!.ToString() == "HazardFound" &&
            (bool)dualColorRep.GetType().GetProperty("IsComplete", all)!.GetValue(dualColorRep)! &&
            dualColorCount == 2 && dualLights == 1 && dualTraps == 1,
            "18.1P-B multi-color: switch carrying both Red and Blue wires discovers both Torch and Blue-channel Trap without duplication");

        Call(demo, "Remove");
        Call(probe, "ResetController");
    }

}

static void Check(bool passed, string label)
{
    if (!passed) throw new InvalidOperationException(label);
    Console.WriteLine("PASS " + label);
}

internal sealed class WarehouseSampleMod : Terraria.ModLoader.Mod
{
    public override string Name => "WarehouseFixture";
}

internal sealed class SampleModBossSummon : Terraria.ModLoader.ModItem
{
}

internal sealed class RecordingSocket : Terraria.Net.Sockets.TcpSocket, Terraria.Net.Sockets.ISocket
{
    internal List<byte[]> Packets { get; } = [];

    void Terraria.Net.Sockets.ISocket.AsyncSend(byte[] data, int offset, int size,
        Terraria.Net.Sockets.SocketSendCallback callback, object state)
    {
        Packets.Add(data.AsSpan(offset, size).ToArray());
        callback(state);
    }
}

internal sealed class LocalhostTestSocket : Terraria.Net.Sockets.TcpSocket, Terraria.Net.Sockets.ISocket
{
    Terraria.Net.RemoteAddress Terraria.Net.Sockets.ISocket.GetRemoteAddress() =>
        new Terraria.Net.TcpAddress(System.Net.IPAddress.Loopback, 7777);
    void Terraria.Net.Sockets.ISocket.AsyncSend(byte[] data, int offset, int size,
        Terraria.Net.Sockets.SocketSendCallback callback, object state) => callback(state);
}

internal sealed class RecordingLocalhostSocket : Terraria.Net.Sockets.TcpSocket, Terraria.Net.Sockets.ISocket
{
    internal List<byte[]> Packets { get; } = [];
    Terraria.Net.RemoteAddress Terraria.Net.Sockets.ISocket.GetRemoteAddress() =>
        new Terraria.Net.TcpAddress(System.Net.IPAddress.Loopback, 7777);
    void Terraria.Net.Sockets.ISocket.AsyncSend(byte[] data, int offset, int size,
        Terraria.Net.Sockets.SocketSendCallback callback, object state)
    {
        Packets.Add(data.AsSpan(offset, size).ToArray());
        callback(state);
    }
}

internal sealed class RecordingRemoteSocket(string ip) : Terraria.Net.Sockets.TcpSocket, Terraria.Net.Sockets.ISocket
{
    internal List<byte[]> Packets { get; } = [];
    Terraria.Net.RemoteAddress Terraria.Net.Sockets.ISocket.GetRemoteAddress() =>
        new Terraria.Net.TcpAddress(System.Net.IPAddress.Parse(ip), 7777);
    void Terraria.Net.Sockets.ISocket.AsyncSend(byte[] data, int offset, int size,
        Terraria.Net.Sockets.SocketSendCallback callback, object state)
    {
        Packets.Add(data.AsSpan(offset, size).ToArray());
        callback(state);
    }
}

internal sealed class RoleScalingGlobalNpcProbe : Terraria.ModLoader.GlobalNPC
{
    internal int LastNumPlayers;
    internal float LastBalance;
    internal float LastBossAdjustment;

    internal void Reset()
    {
        LastNumPlayers = -1;
        LastBalance = -1f;
        LastBossAdjustment = -1f;
    }

    public override void ApplyDifficultyAndPlayerScaling(NPC npc, int numPlayers, float balance, float bossAdjustment)
    {
        LastNumPlayers = numPlayers;
        LastBalance = balance;
        LastBossAdjustment = bossAdjustment;
    }
}

internal sealed class WarehouseSample : Terraria.ModLoader.ModItem
{
    internal int Mark;
    internal static int Calls;
    public override void OnCreated(Terraria.DataStructures.ItemCreationContext context) => Mark = 91;
    internal static void Consume(Recipe recipe, int type, ref int quantity, bool decraft) => quantity = 3;
    internal static void Crafted(Recipe recipe, Item item, List<Item> consumed, Item other) => item.value = 4321;
    internal static void External(Recipe recipe, Item item, List<Item> consumed, Item other) => Calls++;
    public override void SaveData(Terraria.ModLoader.IO.TagCompound tag) => tag["mark"] = Mark;
}
