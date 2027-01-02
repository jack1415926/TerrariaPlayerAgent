using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text.Json;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace TerrariaPlayerAgent.GameplaySelfCheck;

internal sealed partial class GameplayFixture
{
    internal const BindingFlags all = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    internal readonly Assembly asm;
    internal readonly object gameMod;
    internal readonly MethodInfo register;
    internal readonly FieldInfo gameTick;
    internal readonly Type itemLoader = typeof(Terraria.ModLoader.ItemLoader);
    internal readonly Type areaType;
    internal readonly MethodInfo countPickup;
    internal readonly MethodInfo findShot;
    internal readonly MethodInfo canAttackMethod;
    internal readonly MethodInfo transfer;
    internal const int dropIndex = 3;

    internal readonly object demo;
    internal readonly object mining;
    internal readonly object tasks;
    internal readonly object bridge;
    internal readonly object profile;
    internal readonly object world;
    internal readonly object probe;
    internal readonly object scalingSystem;
    internal readonly object fishingSystem;
    internal readonly object dashSystem;
    internal readonly object minecartSystem;
    internal readonly object summonSystem;
    internal readonly object tempFacilitiesSystem;
    internal readonly object facilities;
    internal readonly object builtIn;
    internal readonly object fixtureCore;
    internal readonly object lease;
    internal readonly Terraria.ModLoader.GlobalItem dropHook;
    internal readonly Terraria.ModLoader.GlobalNPC combat;

    internal Player owner = null!;
    internal Player actor = null!;
    internal NPC threat = null!;
    internal string host;

    internal readonly List<(int Type, int Number, int X, int Y)> autoDoorPackets = [];
    internal readonly List<(int Type, int Number, int X, int Y, int Index)> buildPackets = [];

    internal int TotalChecks { get; private set; }
    internal int SuiteChecks { get; private set; }

    internal GameplayFixture()
    {
        Terraria.Program.SavePath = Path.GetFullPath(".local/test-mailbox");
        Terraria.Main.dedServ = true;
        Terraria.Main.netMode = NetmodeID.Server;
        Terraria.Main.myPlayer = 255;
        Terraria.Main.rand = new Terraria.Utilities.UnifiedRandom(1);
        Terraria.Main.SceneMetrics = new SceneMetrics();
        typeof(Lang).GetMethod("InitializeLegacyLocalization", all)!.Invoke(null, null);
        Terraria.ObjectData.TileObjectData.Initialize();
        typeof(Framing).GetMethod("Initialize", all)!.Invoke(null, null);
        typeof(Terraria.Main).GetMethod("Initialize_TileAndNPCData1_Part2", all)!.Invoke(null, null);
        typeof(Terraria.ModLoader.ExtraJumpLoader).GetMethod("ResizeArrays", all)!.Invoke(null, null);
        Terraria.Initializers.WingStatsInitializer.Load();
        Terraria.GameContent.UI.CustomCurrencyManager.Initialize();
        Terraria.Mount.Initialize();
        Terraria.Minecart.Initialize();
        Terraria.Wiring.Initialize();

        InitializeStaticTileTables();
        AllocateTiles(128, 128);

        for (int i = 0; i < Terraria.Main.projectile.Length; i++) Terraria.Main.projectile[i] = new Projectile { whoAmI = i };
        for (int i = 0; i < Terraria.Main.item.Length; i++) Terraria.Main.item[i] = new Item();
        for (int i = 0; i < Terraria.Main.player.Length; i++) Terraria.Main.player[i] = new Player { whoAmI = i };
        for (int i = 0; i < Terraria.Main.npc.Length; i++) Terraria.Main.npc[i] = new NPC { whoAmI = i };
        for (int i = 0; i < Terraria.Main.dust.Length; i++) Terraria.Main.dust[i] ??= new Dust();
        for (int i = 0; i < Terraria.Main.gore.Length; i++) Terraria.Main.gore[i] ??= new Gore();
        Terraria.Main.projHook[ProjectileID.Hook] = true;
        for (int i = 0; i < 257; i++)
        {
            Terraria.NetMessage.buffer[i] ??= new MessageBuffer();
            if (i < 256) Netplay.Clients[i] ??= new RemoteClient();
        }

        string asmPath = Environment.GetEnvironmentVariable("TPA_SELFCHECK_ASSEMBLY") is { Length: > 0 } custom
            ? Path.GetFullPath(custom)
            : Path.GetFullPath("bin/Debug/net8.0/TerrariaPlayerAgent.dll");
        asm = AssemblyLoadContext.Default.LoadFromAssemblyPath(asmPath);
        areaType = asm.GetType("TerrariaPlayerAgent.Common.ConstructionArea")!;
        countPickup = asm.GetType("TerrariaPlayerAgent.Common.MultiplayerPickup")!.GetMethod("Count", all)!;
        var nativeCombatType = asm.GetType("TerrariaPlayerAgent.Common.NativeCombat")!;
        findShot = nativeCombatType.GetMethod("FindWeaponShot", all)!;
        canAttackMethod = nativeCombatType.GetMethod("CanAttack", all, [typeof(Player), typeof(Item)])!;
        transfer = asm.GetType("TerrariaPlayerAgent.Common.WorldChest")!.GetMethod("Transfer", all)!;
        gameTick = typeof(Terraria.Main).GetField("_gameUpdateCount", all)!;

        register = typeof(Terraria.ModLoader.ModContent).Assembly.GetType("Terraria.ModLoader.ContentInstance")!.GetMethod("Register", all)!;
        gameMod = Activator.CreateInstance(asm.GetType("TerrariaPlayerAgent.TerrariaPlayerAgentMod")!)!;
        var loggerField = typeof(Terraria.ModLoader.Mod).GetField("<Logger>k__BackingField", all)!;
        loggerField.SetValue(gameMod, loggerField.FieldType.Assembly.GetType("log4net.LogManager")!
            .GetMethod("GetLogger", new[] { typeof(string) })!.Invoke(null, new object[] { "Gameplay.SelfCheck" }));
        typeof(Terraria.ModLoader.Mod).GetField("netID", all)!.SetValue(gameMod, (short)1);
        typeof(Terraria.ModLoader.Mod).Assembly.GetType("Terraria.ModLoader.ModNet")!.GetField("netMods", all)!
            .SetValue(null, new[] { (Terraria.ModLoader.Mod)gameMod, (Terraria.ModLoader.Mod)gameMod });

        demo = New("DemoPlayerSystem");
        mining = New("NativeMining");
        tasks = New("MultiplayerTasks");
        bridge = New("MultiplayerAgentBridge");
        profile = New("MultiplayerProfile");
        world = New("WorldSession");
        probe = New("MultiplayerProbe");
        scalingSystem = New("CompanionDifficultyScaling");
        fishingSystem = New("NativeFishing");
        dashSystem = New("NativeDash");
        minecartSystem = New("NativeMinecart");
        summonSystem = New("NativeSummon");
        tempFacilitiesSystem = New("TemporaryFacilities");
        var facilitySystem = New("FacilityMemory");
        var ambientSystem = New("AmbientReactions");

        foreach (var system in new[] { demo, mining, tasks, bridge, world, probe, profile, scalingSystem, fishingSystem, dashSystem, minecartSystem, summonSystem, tempFacilitiesSystem, facilitySystem, ambientSystem })
        {
            typeof(Terraria.ModLoader.ModType).GetField("<Mod>k__BackingField", all)!.SetValue(system, gameMod);
            register.Invoke(null, new[] { system });
        }

        host = Guid.NewGuid().ToString("N");
        lease = tasks.GetType().GetProperty("HostLease", all)!.GetValue(tasks)!;

        builtIn = New("BuiltInAgent.BuiltInAgentSystem");
        fixtureCore = RuntimeHelpers.GetUninitializedObject(asm.GetType("TerrariaPlayerAgent.Common.BuiltInAgent.BuiltInAgentCore")!);
        Field(fixtureCore, "<HostSession>k__BackingField", host);
        Field(builtIn, "core", fixtureCore);
        register.Invoke(null, [builtIn]);

        Environment.SetEnvironmentVariable("TPA_MP_READONLY_BRIDGE", "1");
        Environment.SetEnvironmentVariable("TPA_MP_AGENT", "1");

        ((Terraria.ModLoader.ModSystem)New("NativeCombat")).Load();
        ((Terraria.ModLoader.ModSystem)New("NativeSurvival")).Load();
        ((Terraria.ModLoader.ModSystem)mining).Load();

        On_NetMessage.SendData += (orig, type, client, ignore, text, number, n2, n3, n4, n5, n6, n7) =>
        {
            if (type == MessageID.ToggleDoorState || type == MessageID.PlayerControls && number == Terraria.Main.myPlayer)
                autoDoorPackets.Add((type, number, (int)n2, (int)n3));
            if (type is MessageID.TileSquare or MessageID.ChestUpdates or MessageID.ChestName)
                buildPackets.Add((type, number, (int)n2, (int)n3, n5));
            orig(type, client, ignore, text, number, n2, n3, n4, n5, n6, n7);
        };

        ((Terraria.ModLoader.ModSystem)New("NativePlayerInteractions")).Load();
        ((Terraria.ModLoader.ModSystem)fishingSystem).Load();
        ((Terraria.ModLoader.ModSystem)dashSystem).Load();
        ((Terraria.ModLoader.ModSystem)minecartSystem).Load();
        ((Terraria.ModLoader.ModSystem)summonSystem).Load();
        ((Terraria.ModLoader.ModSystem)demo).Load();
        ((Terraria.ModLoader.ModSystem)scalingSystem).Load();

        foreach (var loader in new[] { "TileLoader", "WallLoader", "ItemLoader", "PlayerLoader", "BuffLoader", "ProjectileLoader" })
        {
            var loaderType = typeof(Terraria.ModLoader.Mod).Assembly.GetType("Terraria.ModLoader." + loader)!;
            foreach (var field in loaderType.GetFields(all))
                if (field.IsStatic && !field.IsInitOnly && field.FieldType.IsArray && field.Name.StartsWith("Hook") &&
                    field.GetValue(null) == null)
                    field.SetValue(null, Array.CreateInstance(field.FieldType.GetElementType()!, 0));
        }

        dropHook = (Terraria.ModLoader.GlobalItem)New("WoodDropProbe");
        typeof(Terraria.ModLoader.GlobalType<Terraria.ModLoader.GlobalItem>).GetProperty("PerEntityIndex", all)!.SetValue(dropHook, (short)-1);
        InstallDropProbe();

        combat = (Terraria.ModLoader.GlobalNPC)New("CombatHitProbe");
        typeof(Terraria.ModLoader.GlobalType<Terraria.ModLoader.GlobalNPC>).GetProperty("PerEntityIndex", all)!.SetValue(combat, (short)0);
        register.Invoke(null, new[] { combat });

        typeof(Terraria.ModLoader.ModLoader).GetField("<Mods>k__BackingField", all)!
            .SetValue(null, Array.Empty<Terraria.ModLoader.Mod>());
        for (int slot = 0; slot < Terraria.Main.recipe.Length; slot++)
            Terraria.Main.recipe[slot] = (Recipe)Activator.CreateInstance(typeof(Recipe), all, null, new object?[] { null }, null)!;
        typeof(Recipe).GetMethod("SetupRecipes", all)!.Invoke(null, null);

        facilities = asm.GetType("TerrariaPlayerAgent.Common.FacilityMemory")!.GetProperty("Current", all)!.GetValue(null)!;

        EnsureContentSamples(
            ItemID.Wood, ItemID.StoneBlock, ItemID.WoodWall, ItemID.WoodPlatform, ItemID.WoodenSword,
            ItemID.IronBroadsword, ItemID.WoodenBow, ItemID.AmethystStaff, ItemID.CopperPickaxe, ItemID.CopperAxe,
            ItemID.WorkBench, ItemID.WoodenChair, ItemID.Torch, ItemID.WoodenDoor, ItemID.Chest,
            ItemID.Apple, ItemID.LesserHealingPotion, ItemID.LesserManaPotion, ItemID.LifeCrystal,
            ItemID.ManaCrystal, ItemID.WoodBreastplate, ItemID.Shackle, ItemID.FlamingArrow, ItemID.WoodenArrow,
            ItemID.MagicMirror, ItemID.RecallPotion, ItemID.SlimySaddle, ItemID.ShadowOrb, ItemID.FairyBell,
            ItemID.BugNet, ItemID.Batfish, ItemID.WoodenCrateHard);
    }

    private static void InitializeStaticTileTables()
    {
        Terraria.Main.tileAxe[TileID.Trees] = true;
        Terraria.Main.tileAxe[TileID.Cactus] = true;
        foreach (int type in new[]
        {
            TileID.Grass, TileID.Dirt, TileID.Stone, TileID.WoodBlock, TileID.ClosedDoor,
            TileID.Sand, TileID.Ash, TileID.Iron, TileID.Cobalt, TileID.LihzahrdBrick,
            TileID.Platforms, TileID.Traps
        })
            Terraria.Main.tileSolid[type] = true;

        foreach (int type in new[]
        {
            TileID.WorkBenches, TileID.Tables, TileID.Chairs, TileID.ClosedDoor, TileID.OpenDoor,
            TileID.Containers, TileID.Containers2, TileID.Furnaces, TileID.Anvils, TileID.Platforms,
            TileID.Torches, TileID.Switches, TileID.Traps, TileID.MinecartTrack,
            TileID.MatureHerbs, TileID.ImmatureHerbs, TileID.BloomingHerbs, TileID.Plants
        })
            Terraria.Main.tileFrameImportant[type] = true;

        Terraria.Main.tileSolidTop[TileID.Platforms] = true;
        Terraria.Main.tileSolidTop[TileID.WorkBenches] = true;
        Terraria.Main.tileSolidTop[TileID.Tables] = true;
        Terraria.Main.tileContainer[TileID.Containers] = true;
        Terraria.Main.tileRope[TileID.Rope] = true;
        Terraria.Main.tileRope[TileID.VineRope] = true;
    }

    internal void ResetForSuite()
    {
        SuiteChecks = 0;

        Terraria.Main.dedServ = true;
        Terraria.Main.netMode = NetmodeID.Server;
        Terraria.Main.myPlayer = 255;
        Terraria.Main.GameMode = GameModeID.Normal;
        Terraria.Main.hardMode = false;
        Terraria.Main.dayTime = true;
        Terraria.Main.time = 27000;
        Terraria.Main.raining = false;
        Terraria.Main.bloodMoon = false;
        Terraria.Main.eclipse = false;
        Terraria.Main.pumpkinMoon = false;
        Terraria.Main.snowMoon = false;
        Terraria.Main.invasionType = 0;
        Terraria.Main.invasionSize = 0;
        Terraria.Main.invasionSizeStart = 0;
        Terraria.Main.worldSurface = 120;
        Terraria.Main.rockLayer = 180;
        Terraria.Main.SceneMetrics = new SceneMetrics();
        Terraria.Main.rand = new Terraria.Utilities.UnifiedRandom(1);
        Terraria.Main.ActiveWorldFileData = new Terraria.IO.WorldFileData { UniqueId = Guid.NewGuid() };
        Terraria.Main.WorldFileMetadata = Terraria.IO.FileMetadata.FromCurrentSettings(Terraria.IO.FileType.World);

        AllocateTiles(256, 256);

        for (int i = 0; i < Terraria.Main.projectile.Length; i++) Terraria.Main.projectile[i] = new Projectile { whoAmI = i };
        for (int i = 0; i < Terraria.Main.item.Length; i++) Terraria.Main.item[i] = new Item();
        for (int i = 0; i < Terraria.Main.npc.Length; i++) Terraria.Main.npc[i] = new NPC { whoAmI = i };
        for (int i = 0; i < Terraria.Main.chest.Length; i++) Terraria.Main.chest[i] = null;
        for (int i = 0; i < Terraria.Main.player.Length; i++) Terraria.Main.player[i] = new Player { whoAmI = i };
        for (int i = 0; i < 256; i++)
        {
            Netplay.Clients[i] = new RemoteClient();
        }

        owner = Terraria.Main.player[0];
        owner.active = true;
        owner.gravDir = 1;
        owner.statLife = owner.statLifeMax = owner.statLifeMax2 = 100;
        owner.inventory[0].SetDefaults(ItemID.Wood);
        owner.inventory[0].stack = 100;
        Call(owner, "ResetEffects");

        actor = Terraria.Main.player[254];
        actor.active = true;
        actor.width = 20;
        actor.height = 42;
        actor.releaseJump = true;
        actor.gravDir = 1;
        actor.gravity = 0.4f;
        actor.maxFallSpeed = 10f;
        actor.statLife = actor.statLifeMax = actor.statLifeMax2 = 100;
        actor.statMana = actor.statManaMax = actor.statManaMax2 = 20;
        actor.position = new Vector2(30 * 16 - 38, 41 * 16 - 42);
        actor.inventory[0].SetDefaults(ItemID.WoodenSword);
        actor.inventory[1].SetDefaults(ItemID.Wood);
        actor.inventory[1].stack = 17;
        actor.inventory[2] = new Item(ItemID.CopperPickaxe);
        actor.inventory[3] = new Item(ItemID.CopperAxe);
        Call(actor, "ResetEffects");
        actor.gravity = 0.4f;
        actor.maxFallSpeed = 10f;

        owner.position = actor.position - new Vector2(110, 0);

        Field(demo, "<Actor>k__BackingField", actor);
        Field(demo, "<ActorGeneration>k__BackingField", 1);
        var roleConfigType = asm.GetType("TerrariaPlayerAgent.Common.CompanionRoleConfig")!;
        Call(demo, "ApplyRole", roleConfigType.GetField("Default", all)!.GetValue(null));

        Netplay.Clients[0].State = 10;
        Netplay.Clients[0].IsActive = true;
        Netplay.Clients[0].Socket = new Terraria.Net.Sockets.TcpSocket();
        Field(probe, "controller", 0);
        Field(probe, "controllerPlayer", owner);
        Field(probe, "controllerSocket", Netplay.Clients[0].Socket);
        Field(probe, "controllerToken", "fixture");

        Call(world, "OnWorldLoad");
        Call(profile, "ClearWorld");
        Field(profile, "actorId", Guid.NewGuid());
        Call(tasks, "OnWorldLoad");
        Call(facilities, "ClearWorld");
        Call(tempFacilitiesSystem, "ClearWorld");
        Call(dashSystem, "Reset");
        Call(demo, "Stop");

        Call(lease, "Renew", host, Environment.TickCount64);
        Field(fixtureCore, "<HostSession>k__BackingField", host);
        Field(builtIn, "core", fixtureCore);

        InstallDropProbe();
        autoDoorPackets.Clear();
        buildPackets.Clear();

        threat = Terraria.Main.npc[1] = new NPC
        {
            whoAmI = 1, active = false, width = 20, height = 20, type = NPCID.BlueSlime,
            netID = NPCID.BlueSlime, life = 50, lifeMax = 50, damage = 7, velocity = new Vector2(3, 0),
            position = new Vector2(actor.position.X + 80, actor.Bottom.Y - 20)
        };
        Field(threat, "_globals", new[] { combat });
        Call(combat, "OnSpawn", threat, null);
    }

    internal void AllocateTiles(int width, int height)
    {
        Terraria.Main.maxTilesX = width;
        Terraria.Main.maxTilesY = height;
        Terraria.Main.tile = (Tilemap)Activator.CreateInstance(typeof(Tilemap), all, null, new object[] { (ushort)width, (ushort)height }, null)!;
    }

    internal void InstallDropProbe()
    {
        foreach (string hookName in new[] { "HookOnSpawn", "HookOnStack" })
        {
            var hook = itemLoader.GetField(hookName, all)!.GetValue(null)!;
            var perType = new Terraria.ModLoader.GlobalItem[Terraria.ModLoader.ItemLoader.ItemCount][];
            Array.Fill(perType, Array.Empty<Terraria.ModLoader.GlobalItem>());
            perType[ItemID.Wood] = perType[ItemID.StoneBlock] = perType[ItemID.DirtBlock] = new[] { dropHook };
            hook.GetType().GetField("hookGlobals", all)!.SetValue(hook, new[] { dropHook });
            hook.GetType().GetField("hookGlobalsByType", all)!.SetValue(hook, perType);
        }
    }

    internal void EnsureContentSamples(params int[] items)
    {
        foreach (int item in items)
        {
            ContentSamples.ItemsByType.TryAdd(item, new Item(item));
            ContentSamples.ItemPersistentIdsByNetIds.TryAdd(item, $"Fixture/{item}");
        }
    }

    internal void Check(bool passed, string label)
    {
        if (!passed) throw new InvalidOperationException(label);
        TotalChecks++;
        SuiteChecks++;
        Console.WriteLine("PASS " + label);
    }

    internal object New(string name) => Activator.CreateInstance(asm.GetType("TerrariaPlayerAgent.Common." + name)!)!;

    internal object? Call(object target, string name, params object?[] args) =>
        target.GetType().GetMethod(name, all)!.Invoke(target, args);

    internal void Field(object target, string name, object? value) =>
        target.GetType().GetField(name, all)!.SetValue(target, value);

    internal object? Property(object target, string name) =>
        target.GetType().GetProperty(name, all)!.GetValue(target);

    internal object? Goal(string goal, out string reply)
    {
        object?[] call = [0, goal, null];
        object? accepted = Call(tasks, "QueueGoal", call);
        reply = (string)call[2]!;
        return accepted;
    }

    internal string Activity() => (string)Property(tasks, "Activity")!;

    internal void Order(string command)
    {
        if (Goal(command, out var message) is not true)
            throw new Exception(command + " was refused: " + message);
    }

    internal void Step(uint ticks = 1)
    {
        gameTick.SetValue(null, Terraria.Main.GameUpdateCount + ticks);
        Call(tasks, "UpdateOwnershipAndCompanion");
        Call(tasks, "Advance");
        Call(demo, "PreUpdatePlayers");
    }

    internal JsonElement Pipe(string command, JsonElement goal = default, string? status = null,
        Dictionary<string, object?>? extra = null)
    {
        var envelope = new Dictionary<string, object?>
        {
            ["id"] = Guid.NewGuid(),
            ["command"] = command,
            ["hostSession"] = host,
            ["agentMode"] = "multiplayer_server",
            ["status"] = status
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

    internal bool Accepted(JsonElement response) => response.GetProperty("accepted").GetBoolean();
    internal JsonElement Poll() => Pipe("host-poll").GetProperty("goal");
    internal JsonElement Skill(string name, JsonElement goal, object arguments) => Pipe("skill-call", goal, extra: new()
    {
        ["version"] = 1, ["skill"] = name, ["arguments"] = arguments
    });
    internal JsonElement SkillTask(string command, JsonElement goal) => Pipe(command, goal, extra: new()
    {
        ["version"] = 1, ["task_id"] = goal.GetProperty("id")
    });
    internal JsonElement TaskState() => Pipe("status").GetProperty("state");

    internal void ConstructionTile(int x, int y, ushort type)
    {
        var tile = Terraria.Main.tile[x, y];
        tile.HasTile = true;
        tile.TileType = type;
    }

    internal bool Has(int x, int y, int type) =>
        Terraria.Main.tile[x, y] is { HasTile: true } t && t.TileType == type;

    internal void PutFeet(Vector2 feet) =>
        actor.position = feet - new Vector2(actor.width / 2f, actor.height);

    internal int Stock(int item) =>
        actor.inventory.Take(50).Where(i => i.type == item).Sum(i => i.stack);

    internal void EmptyPack()
    {
        for (int i = 0; i < 50; i++) actor.inventory[i] = new Item();
    }

    internal int WoodCount(Player player) => (int)countPickup.Invoke(null, [player, ItemID.Wood])!;

    internal JsonElement Construction() => Pipe("status").GetProperty("state").GetProperty("construction");
    internal string BuildStatus() => Construction().GetProperty("status").GetString()!;

    internal void CompleteConstruction(string command, string expected = "succeeded")
    {
        for (int i = 0; i < 16 && Property(tasks, "CurrentGoalId") != null; i++) Step(34);
        if (BuildStatus() != expected)
            throw new InvalidOperationException($"{command}: {Construction()}, actor={actor.position}, {Player.tileRangeX}/{Player.tileRangeY}");
    }

    internal void Work(string command)
    {
        Order(command);
        CompleteConstruction(command);
    }

    internal void NativeJumpAndCollision()
    {
        Call(actor, "JumpMovement");
        Call(actor, "HorizontalMovement");
        actor.velocity.Y = Math.Min(10, actor.velocity.Y + actor.gravity);
        Call(actor, "DryCollision", false, false);
        Call(actor, "SlopingCollision", false, false);
    }

    internal Chest PlaceChest(int x, int index, int style = 0)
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

    internal int Swords() => actor.inventory.Count(item => item.type == ItemID.WoodenSword);

    internal void FinishItemUse()
    {
        actor.itemAnimation = actor.itemTime = actor.reuseDelay = 0;
        Step();
    }

    internal bool CanAttack(Item item) => (bool)canAttackMethod.Invoke(null, [actor, item])!;

    internal int CombatSequence() => (int)Property(demo, "AttackSequence")!;

    internal JsonElement ClaimIntent() => Pipe("intent-poll").GetProperty("intent");

    internal JsonElement IntentResult(JsonElement intent, string outcome, string skill = "", object? parameters = null, string reason = "") =>
        Pipe("intent-result", extra: new()
        {
            ["goalId"] = intent.GetProperty("id"),
            ["round"] = intent.GetProperty("round"),
            ["outcome"] = outcome,
            ["skill"] = skill,
            ["arguments"] = parameters,
            ["reason"] = reason
        });

    internal string ConfirmIntent(JsonElement intent) => "确认 " + intent.GetProperty("id").GetString()![..8];

    internal JsonElement Auto() => Pipe("status").GetProperty("state").GetProperty("autonomousCraft");

    internal void DriveAuto(string command, string status = "succeeded")
    {
        Order(command);
        for (int i = 0; i < 80 && Property(tasks, "CurrentGoalId") != null; i++) Step(36);
        if (Auto().GetProperty("status").GetString() != status)
            throw new InvalidOperationException($"{command}: {Auto()}");
    }

    internal int NewBox(int x, string name, int type, int count)
    {
        int index = WorldGen.PlaceChest(x, 86);
        Terraria.Main.chest[index].name = name;
        Terraria.Main.chest[index].item[0] = new Item(type) { stack = count };
        return index;
    }

    internal Vector2 MixedFeet(int column, int row) => new(column * 16 + 8, row * 16);

    internal Item DropAt(int slot, Vector2 position) => Terraria.Main.item[slot] = new Item(ItemID.Wood)
    {
        active = true,
        stack = 4,
        position = position,
        width = 12,
        height = 12,
        playerIndexTheItemIsReservedFor = actor.whoAmI
    };
}
