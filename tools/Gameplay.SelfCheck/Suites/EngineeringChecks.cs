using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace TerrariaPlayerAgent.GameplaySelfCheck;

internal sealed partial class GameplayFixture
{
    internal void RunEngineering()
    {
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

            Check(!GoalSel(0, "wire place red", MakeSelection(new Point(39, 59)), out string wandError)
                && wandError.Contains("魔杖"), "wire rejects selection without wand");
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

            SetSolid(40, 59, TileID.InletPump);
            Check(!GoalSel(0, "liquid pump 39 59", null, out string mixed) && mixed.Contains("危险"),
                $"pump cannot authorize a wired trap ({mixed})");

            Terraria.Main.tile[42, 59].ClearEverything();
            Check(GoalSel(0, "liquid pump 39 59", null, out string dryReply), $"dry pump trigger ({dryReply})");
            Step18cd(40);
            Check(WorkIdle() && JsonSerializer.Serialize(tasks.GetType().GetField("lastWorldWork", all)!.GetValue(tasks))
                .Contains("pump_unverified"), "dry inlet alone cannot confirm transfer");

            for (int x = 40; x < 44; x++)
            for (int y = 58; y < 60; y++)
            {
                SetSolid(x, y, x < 42 ? TileID.InletPump : TileID.OutletPump);
                var pump = Terraria.Main.tile[x, y];
                pump.TileFrameX = (short)((x % 2) * 18);
                pump.TileFrameY = (short)((y - 58) * 18);
                pump.RedWire = y == 59;
                pump.LiquidType = LiquidID.Water;
                pump.LiquidAmount = (byte)(x < 42 ? 255 : 0);
            }
            Check(GoalSel(0, "liquid pump 39 59", null, out _), "accept isolated pump pair");
            Step18cd(40);
            Check(WorkIdle() && Terraria.Main.tile[42, 59].LiquidAmount == 255 && Terraria.Main.tile[40, 58].LiquidAmount == 0 &&
                JsonSerializer.Serialize(tasks.GetType().GetField("lastWorldWork", all)!.GetValue(tasks)).Contains("pump_operated"),
                "real water moves through isolated pump pair");
            for (int x = 40; x < 44; x++) Terraria.Main.tile[x, 58].ClearEverything();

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

            actor18cd.inventory[7] = new Item(ItemID.BottomlessLavaBucket);
            Check(!GoalSel(0, "liquid transfer lava 43 59 42 59", null, out _), "reject wrong requested source type");
            Check(GoalSel(0, "liquid transfer 43 59 42 59", null, out _), "transfer actual source liquid");
            Step18cd(60);
            Check(WorkIdle() && Terraria.Main.tile[43, 59].LiquidAmount == 0 &&
                Terraria.Main.tile[42, 59].LiquidAmount == 255 && Terraria.Main.tile[42, 59].LiquidType == LiquidID.Water &&
                actor18cd.inventory[7].type == ItemID.BottomlessLavaBucket, "transfer ignores bottomless lava bucket");
            Check(GoalSel(0, "liquid transfer 42 59 43 59", null, out _), "accept return transfer");
            Step18cd(3);
            int transferSlot = Array.FindIndex(actor18cd.inventory, it => it.type == ItemID.WaterBucket);
            Check(transferSlot >= 0, "source produced a full bucket");
            actor18cd.inventory[transferSlot] = actor18cd.inventory[transferSlot].Clone();
            Step18cd(40);
            Check(WorkIdle() && Terraria.Main.tile[43, 59].LiquidAmount == 0 &&
                actor18cd.inventory[transferSlot].type == ItemID.WaterBucket, "same-type bucket replacement stops pour");
            actor18cd.inventory[transferSlot] = new Item(ItemID.EmptyBucket);
            actor18cd.inventory[7] = new Item();
            SetLiquid(42, 59, LiquidID.Water, 0);
            SetLiquid(43, 59, LiquidID.Water, 255);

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

            SetSolid(42, 57, TileID.Dirt);
            Check(!GoalSel(0, "engineer passage 42 57 1 2", null, out _), "reject area shorter than three cells");
            Check(GoalSel(0, "engineer passage 42 57 1 3", null, out _), "accept three-cell selected headroom");
            Step18cd(100);
            Check(WorkIdle() && Terraria.Main.tile[42, 56].HasTile && !Terraria.Main.tile[42, 57].HasTile &&
                Terraria.Main.tile[42, 60].HasTile, "selected passage preserves roof and floor outside selection");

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
                $"18D track: built continuous sloped track, cleared obstacle, consumed 6 tracks (stack={trackStack.stack}), and passed native frame verification");

            // The same six cells with a hammered horizontal frame cannot connect to the upward slope.
            var slope = Terraria.Main.tile[62, 59];
            short originalFrame = slope.TileFrameX;
            slope.TileFrameX = 1;
            Check(GoalSel(0, "engineer track 60 59 65 57", null, out _), "recheck existing track with broken slope");
            Step18cd(40);
            Check(WorkIdle() && JsonSerializer.Serialize(tasks.GetType().GetField("lastWorldWork", all)!.GetValue(tasks))
                .Contains("track_not_traversable"), "equal-length adjacent rails with incompatible frames are not connected");
            slope.TileFrameX = originalFrame;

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
}
