using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace TerrariaPlayerAgent.GameplaySelfCheck;

internal sealed partial class GameplayFixture
{
    internal void RunMobility()
    {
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

            var terrain = asm.GetType("TerrariaPlayerAgent.Common.LocalTerrain")!;
            var recover = terrain.GetMethods(all).Single(m => m.Name == "RecoveryPress" && m.GetParameters().Length == 3);
            int Recovery(float speed) => (int)recover.Invoke(null, [actor18, 1,
                Activator.CreateInstance(nativeMotionType, [0UL, 18, 15, speed, .4f, 10f, 1f, false, -1, false, 3f, .15f, .2f])])!;
            for (int y = 48; y < 50; y++) ConstructionTile(22, y, TileID.Dirt);
            Check(Recovery(5f) is > 0 and < 16 && Recovery(1f) == 0,
                "recovery uses sampled jump speed and a short press for a reachable lip");
            ConstructionTile(20, 46, TileID.Dirt);
            Check(Recovery(5f) == 0, "recovery rejects a low ceiling before issuing jump input");
            foreach (var cell in new[] { new Point(22, 48), new Point(22, 49), new Point(20, 46) })
            {
                var t = Terraria.Main.tile[cell.X, cell.Y];
                t.HasTile = false;
            }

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

        }
    }
}
