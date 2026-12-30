using System;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace TerrariaPlayerAgent.Common;

// Client-only input for the actual localhost controller, armed by a test request.
// The virtual player still receives all of its inputs from production code.
public sealed class LiveRunner : ModPlayer
{
    internal int Remaining;
    internal bool Left;

    public override void SetControls()
    {
        if (Remaining <= 0 || Main.netMode != NetmodeID.MultiplayerClient || Player.whoAmI != Main.myPlayer) return;
        Remaining--;
        Player.controlLeft = Left && Remaining > 0;
        Player.controlRight = !Left && Remaining > 0;
    }
}

public sealed partial class MultiplayerTasks
{
    internal bool LiveFollowing => companion.Following;
}

public sealed partial class LiveTest
{
    private static void ControlRunner(string cmd)
    {
        var input = Main.LocalPlayer.GetModPlayer<LiveRunner>();
        input.Left = cmd == "left";
        input.Remaining = cmd is "start" or "left" ? 100 : 1;
    }

    private int followLeg, followLegStart;
    private float controllerLegX, followerLegX;

    private bool enteredPool, jumpedAfterPool, sawGrapple;
    private bool followingCase, ownerMoving, fixtureChanged, discontinuity, sawDash, sawRope, sawCart, sawFlight;
    private int settleTicks, elapsedMotion, searchesAtStart, searchesAtWait, desiredMount, rightPresses, firstNear, legSamples;
    private float maxBeyond, movingGap, legDistance;
    private Vector2 ownerStart, originalOwner, previousFeet;
    private Vector2 caveStart, caveEnd;

    // Select a dry section of the copied world's existing rock layer, outside the fixture arenas.
    private bool FindCaveFloor()
    {
        static bool Floor(int x, int y, bool landing = false)
        {
            var ground = Main.tile[x, y];
            if (!ground.HasTile || !Main.tileSolid[ground.TileType] || landing && !WorldGen.SolidTile(x, y)) return false;
            for (int i = 1; i <= 3; i++)
            {
                var tile = Main.tile[x, y - i];
                if (tile.LiquidAmount != 0 || tile.HasTile && Main.tileSolid[tile.TileType]) return false;
            }
            return true;
        }
        const int span = 18;
        for (int y = (int)Main.rockLayer + 12; y < Math.Min(Main.maxTilesY - 64, (int)Main.rockLayer + 360); y++)
        for (int x = Math.Max(48, X - 960); x < X - 160; x++)
        {
            if (!Floor(x, y, true) || !Floor(x - 1, y) || !Floor(x + 1, y)) continue;
            int h = y, i = 1;
            for (; i <= span; i++)
            {
                if (Floor(x + i, h)) continue;
                if (Floor(x + i, h - 1)) h--;
                else if (Floor(x + i, h + 1)) h++;
                else if (Floor(x + i, h - 2)) h -= 2;
                else if (Floor(x + i, h + 2)) h += 2;
                else break;
            }
            if (i <= span || Math.Abs(y - h) < 2 || !Floor(x + span, h, true) ||
                !Floor(x + span - 1, h) || !Floor(x + span + 1, h)) continue;
            caveStart = new Vector2(x * 16 + 8, y * 16);
            caveEnd = new Vector2((x + span) * 16 + 8, h * 16);
            Log("cave-floor", new { x, y, span, endY = h });
            return true;
        }
        return false;
    }
    private Player? runner;
    private object MotionTrace => new
    {
        ownerX = runner?.Center.X,
        ownerY = runner?.Bottom.Y,
        ownerVx = runner?.velocity.X,
        ownerDx = runner?.Center.X - ownerStart.X,
        ownerMoving,
        movingGap,
        fixtureChanged,
        desiredMount,
        firstNear,
        settleTicks,
        sawDash,
        sawRope,
        sawCart,
        sawFlight,
        sawGrapple,
        enteredPool,
        jumpedAfterPool,
        discontinuity,
        rightPresses,
        maxBeyond,
        distanceTiles = distance / 16f,
        meanPxPerTick = distance / Math.Max(1, elapsedMotion),
        movingMean = legDistance / Math.Max(1, legSamples),
        searchCalls = Demo.LiveSearches - searchesAtStart,
        route = Demo.LiveRoute,
        Tasks.LiveFollowing
    };

    private static void RepositionController(Player owner, Vector2 position)
    {
        owner.velocity = Vector2.Zero;
        owner.Teleport(position, TeleportationStyleID.TeleportationPotion);
        NetMessage.SendData(MessageID.TeleportEntity, -1, -1, null, 0, owner.whoAmI, position.X, position.Y, TeleportationStyleID.TeleportationPotion);
    }

    private void PrepareMotion(Player p)
    {
        enteredPool = jumpedAfterPool = sawGrapple = false;
        followingCase = Case.setup == "follow";
        rightPresses = settleTicks = elapsedMotion = firstNear = legSamples = 0;
        legDistance = maxBeyond = movingGap = 0;
        desiredMount = -1;
        ownerMoving = fixtureChanged = discontinuity = sawDash = sawRope = sawCart = sawFlight = false;
        searchesAtStart = Demo.LiveSearches;
        followLeg = followLegStart = 0;
        previousFeet = p.Bottom;
        if (Id is "handoff-msg" or "event-supply" or "guard-night" or "mp2-defense" or "guard-pumpkin" or "pumpkin-field" or "frost-field" or "pumpkin-waves")
        {
            // Put the real client within pickup range before work starts. Delivery is still native.
            runner = Main.player[Probe.ControllerSlot];
            originalOwner = runner.position;
            ownerStart = new Vector2((X + 2) * 16 + 8, Y * 16);
            NetMessage.SendTileSquare(runner.whoAmI, X - 5, Y - 8, 18, 12);
            RepositionController(runner, ownerStart - new Vector2(runner.width * .5f, runner.height));
        }
        if (Id.StartsWith("dash-work"))
        {
            p.armor[3] = new Item(Id == "dash-work-shield" ? ItemID.EoCShield : ItemID.Tabi);
            p.dashDelay = 0;
        }
        if (!followingCase) return;
        int end = Id switch
        {
            "follow-moving" or "slime-moving" => 16,
            "follow-long" or "dash-shield" or "dash-tabi" or "dash-stop" => 68,
            "rail" or "rail-mech" => 44,
            "follow-mixed" => 58,
            "rope-near" => 4,
            "grapple-ledge" => 12,
            "rope-up" or "wings" or "soaring" or "ufo" => 14,
            _ => 32
        };
        int rise = 0;
        void Pillar(int x, int height)
        {
            for (int k = 1; k <= height; k++) Main.tile[X + x, Y - k].ResetToType(TileID.Stone);
        }
        switch (Id)
        {
            case "follow-mixed":
                for (int x = 6; x <= 10; x++) Pillar(x, 1);
                var up = Main.tile[X + 6, Y - 1];
                var down = Main.tile[X + 10, Y - 1];
                up.Slope = SlopeType.SlopeDownLeft;
                down.Slope = SlopeType.SlopeDownRight;
                for (int x = 15; x <= 24; x++)
                {
                    var pool = Main.tile[X + x, Y];
                    pool.ClearEverything();
                    pool.LiquidType = LiquidID.Water;
                    pool.LiquidAmount = 255;
                }
                Pillar(36, 3);
                for (int x = 45; x <= 49; x++)
                    Main.tile[X + x, Y].ResetToType(TileID.Platforms);
                break;
            case "follow-steps":
                for (int x = 7; x < 19; x++) Pillar(x, 1 + (x - 7) / 4);
                break;
            case "follow-low":
                for (int x = 8; x < 20; x++) Main.tile[X + x, Y - 4].ResetToType(TileID.Stone);
                break;
            case "follow-hole":
                foreach (int x in new[] { 8, 9, 10, 20, 21 })
                    for (int k = 0; k < 5; k++) Main.tile[X + x, Y + k].ClearEverything();
                break;
            case "follow-wall": Pillar(10, 3); break;
            case "follow-wait-replace":
            case "follow-craft":
            case "follow-reopen":
            case "follow-sealed": Pillar(10, 27); break;
            case "slime-equipped":
            case "slime-follow":
            case "slime-moving":
            case "slime-replace":
            case "bunny-follow":
            case "ufo":
                p.miscEquips[3] = new Item(Id == "bunny-follow" ? ItemID.FuzzyCarrot : Id == "ufo" ? ItemID.CosmicCarKey : ItemID.SlimySaddle);
                if (Id != "slime-equipped")
                {
                    desiredMount = p.miscEquips[3].mountType;
                    p.mount.SetMount(desiredMount, p);
                }
                break;
            case "rail":
            case "rail-mech":
                if (Id == "rail-mech") p.miscEquips[2] = new Item(ItemID.MinecartMech);
                for (int x = -2; x <= end; x++)
                {
                    Tile t = Main.tile[X + x, Y - 2];
                    t.ResetToType(TileID.MinecartTrack);
                    t.TileFrameX = 1; t.TileFrameY = -1;
                }
                break;
            case "dash-tabi":
            case "dash-stop":
            case "dash-shield":
                p.armor[3] = new Item(Id == "dash-shield" ? ItemID.EoCShield : ItemID.Tabi);
                p.dashDelay = 0;
                break;
            case "wings":
            case "soaring":
                p.armor[3] = new Item(ItemID.AngelWings);
                if (Id == "soaring") p.armor[4] = new Item(ItemID.EmpressFlightBooster);
                break;
            case "grapple-ledge":
                p.miscEquips[4] = new Item(ItemID.GrapplingHook);
                break;
        }
        if (Id == "rope-near")
        {
            rise = 11;
            for (int x = 3; x <= 6; x++) Pillar(x, rise);
            for (int k = 1; k <= rise + 4; k++) Main.tile[X + 1, Y - k].ResetToType(TileID.Rope);
        }
        if (Id == "grapple-ledge")
        {
            rise = 9;
            for (int x = 10; x <= 16; x++) Main.tile[X + x, Y - rise].ResetToType(TileID.Platforms);
            Main.tile[X + 11, Y - rise - 8].ResetToType(TileID.Stone);
        }
        if (Id is "rope-up" or "wings" or "soaring" or "ufo")
        {
            rise = Id == "soaring" ? 21 : 11;
            for (int x = 10; x <= 20; x++) Pillar(x, rise);
            if (Id == "rope-up")
                for (int k = 1; k <= rise + 4; k++) Main.tile[X + 9, Y - k].ResetToType(TileID.Rope);
        }
        runner = Main.player[Probe.ControllerSlot];
        originalOwner = runner.position;
        ownerStart = Id == "follow-cave" ? caveEnd : new Vector2((X + end) * 16 + 8, (Y - rise) * 16);
        if (Id != "follow-cave") NetMessage.SendTileSquare(runner.whoAmI, X - 5, Y - 28, 90, 36);
        RepositionController(runner, ownerStart - new Vector2(runner.width * .5f, runner.height));
    }

    private bool PhysicsReady(Player p)
    {
        if ((followingCase || Id is "handoff-msg" or "event-supply" or "guard-night" or "mp2-defense" or "guard-pumpkin" or "pumpkin-field" or "frost-field" or "pumpkin-waves"
            or "teleport-wormhole" or "assist-mode-readonly" or "assist-supply-arrows" or "assist-sort-chest") &&
            (runner == null || runner.dead || Vector2.Distance(runner.Bottom, ownerStart) > 12 ||
            desiredMount >= 0 && (!p.mount.Active || p.mount.Type != desiredMount)))
        {
            if (age == 40 && runner != null && !runner.dead && Vector2.Distance(runner.Bottom, ownerStart) > 12)
            {
                // A late controller update from the previous case may arrive after teleport.
                // Re-align only before sending the command, never move the AI during execution.
                RepositionController(runner, ownerStart - new Vector2(runner.width * .5f, runner.height));
                Log("fixture-realign", new { ownerStart.X, ownerStart.Y });
            }
            if (age >= 120) Finish("BLOCKED", "Controller position or initial mount not confirmed");
            return false;
        }
        previousFeet = p.Bottom;
        return BattleReady(p);
    }

    private void EndPhysics()
    {
        if (runner != null)
        {
            if (ownerMoving) Send("runner", "stop");
            if (runner.active && !runner.dead) RepositionController(runner, originalOwner);
            runner = null;
        }
        EndBattle();
    }

    private bool ObserveMotion(Player p)
    {
        if (!followingCase || runner == null) return false;
        bool dynamicTarget = Id is "follow-moving" or "slime-moving";
        if (dynamicTarget && !ownerMoving && age >= 12)
        {
            ownerMoving = true;
            Send("runner", "start");
        }
        float gap = runner.Center.X - p.Center.X;
        if (runner.velocity.X > .25f) movingGap = Math.Max(gap, movingGap);
        if (gap > FollowMovement.ChaseDistance)
        {
            legSamples++;
            legDistance += Math.Abs(p.velocity.X);
        }
        maxBeyond = Math.Max(maxBeyond, -gap);
        sawDash |= p.dashDelay < 0;
        sawRope |= p.pulley;
        sawGrapple |= p.grapCount > 0 || Main.projectile.Any(q => q.active && q.owner == p.whoAmI && q.aiStyle == ProjAIStyleID.Hook);
        if (Id == "follow-mixed")
        {
            enteredPool |= p.wet;
            jumpedAfterPool |= enteredPool && !p.wet && p.Center.X > (X + 26) * 16 &&
                p.controlJump && p.velocity.Y < 0;
        }
        sawCart |= p.mount.Active && p.mount.Cart && p.mount.Type == (Id == "rail-mech" ? MountID.MinecartMech : MountID.MinecartWood);
        // Player.WingMovement refills wingTime before the end of every
        // Soaring Insignia frame. Require powered ascent above native jump reach.
        sawFlight |= p.wingsLogic > 0 && p.wingTimeMax > 0 && p.controlJump && p.velocity.Y < 0 &&
            (p.wingTime < p.wingTimeMax || p.empressBrooch && p.jump == 0 && !p.mount.Active &&
                Demo.CurrentMotion(p) is { CanPredictJump: true } sample &&
                Y * 16 - p.Bottom.Y > sample.PeakRise(sample.MaximumPress));
        lostMount |= desiredMount >= 0 && (!p.mount.Active || p.mount.Type != desiredMount);
        if (accepted == false) { Finish("FAIL", "Follow order rejected"); return true; }
        if (Id == "follow-edit" && !fixtureChanged && p.Center.X - start > 64)
        {
            for (int k = 1; k <= 2; k++) Main.tile[X + 17, Y - k].ResetToType(TileID.Stone);
            NetMessage.SendTileSquare(runner.whoAmI, X + 17, Y - 1, 5);
            fixtureChanged = true;
            Log("terrain-change", new { x = X + 17, height = 2 });
        }
        if (Id == "dash-stop" && !sawDash && age >= Case.limit)
        { Finish("INCONCLUSIVE", "Follow never entered a dash to interrupt"); return true; }
        if (Id is "slime-replace" or "dash-stop")
        {
            if (stopped == 0 && (Id == "dash-stop" ? sawDash : age > 60 && moving >= 10 && p.Center.X > start + 3))
            {
                stopped = age; revision = Demo.StopRevision;
                if (Id == "dash-stop") Send("action", "stop"); else Send("goal", "向左走三秒");
            }
            if (stopped > 0 && age >= stopped + 90 && Demo.StopRevision > revision && !Tasks.LiveFollowing)
            {
                if (discontinuity || lostMount || (Id == "dash-stop" ? Math.Abs(p.velocity.X) > .05f || p.controlRight :
                    p.velocity.X >= -.2f || turns < 1 || p.Center.X >= start)) Finish("FAIL", "Replacement input not maintained");
                else Pass();
                return true;
            }
            return WaitFor($"interrupt: sawDash={sawDash}, stopped={stopped}, rev={Demo.StopRevision}/{revision}, following={Tasks.LiveFollowing}");
        }
        if (Id == "follow-craft" && conversationStep >= 3)
        {
            if (Tasks.LiveIntent == "confirmation" || discontinuity || runner.dead)
            { Finish("FAIL", "Unexpected confirmation or invalid follow handoff"); return true; }
            if (Tasks.CurrentGoalId == null && Receipt("list_complete", out var proof))
            {
                if (Tasks.LiveFollowing || Tasks.LiveIntent != "none" || Number(proof, "made") != 3 ||
                    Count(p, ItemID.Wood) != 25 || Count(p, ItemID.WoodHelmet) != 1 ||
                    Count(p, ItemID.WoodBreastplate) != 1 || Count(p, ItemID.WoodGreaves) != 1)
                { Finish("FAIL", "Craft receipt, inventory or foreground mismatch"); return true; }
                if (conversationStep == 3) Turn("补充 只用备料");
                else if (age - lastTurn >= 30 && replies.Contains("已失效")) { Pass(); return true; }
            }
            return WaitFor("Waiting for craft receipt and stale reply rejection");
        }
        if (Id is "follow-reopen" or "follow-wait-replace" or "follow-sealed" or "follow-craft")
        {
            if (!fixtureChanged && p.Center.X > (X + 10) * 16) { Finish("FAIL", "Crossed sealed wall"); return true; }
            if (stopped == 0 && Tasks.CompanionMovement == "waiting_for_path")
            {
                stopped = age;
                revision = Demo.StopRevision;
                stopX = p.Center.X;
                searchesAtWait = Demo.LiveSearches;
                Log("blocked-follow", new { age, Tasks.LiveFollowing, route = Demo.LiveRoute });
                if (Id == "follow-wait-replace") Send("goal", "向左走两秒");
                if (Id == "follow-craft") Turn("帮我制作一套木甲");
            }
            if (stopped == 0) return WaitFor("Waiting for blocked follow");
            if (Id == "follow-craft")
            {
                if (!Tasks.LiveFollowing || Demo.StopRevision != revision || discontinuity ||
                    Tasks.CurrentGoalId != null || Count(p, ItemID.Wood) != 100 || proposals != 0)
                { Finish("FAIL", "Question changed follow or consumed materials"); return true; }
                if (conversationStep == 1 && Tasks.LiveIntent == "clarification" && replies.Contains("材料来源"))
                    Turn("你怎么还没弄好？");
                if (conversationStep != 2 || !replies.Contains("跟随受阻，等你开路 · 等你补充信息"))
                    return WaitFor("Waiting for progress during blocked follow");
                if (Tasks.LiveIntent != "clarification")
                { Finish("FAIL", "Lost source question while following"); return true; }
            }
            if (!fixtureChanged && Demo.LiveSearches != searchesAtWait)
            { Finish("FAIL", "Repeated searches while waiting"); return true; }
            if (Id == "follow-sealed")
            {
                if (!Tasks.LiveFollowing)
                {
                    if (age - stopped is >= 297 and <= 306 && accepted == true && !discontinuity &&
                        Math.Abs(p.velocity.X) < .05f && replies.Contains("停下等候")) Pass();
                    else Finish("FAIL", "Unbounded or premature follow termination");
                    return true;
                }
                return WaitFor("Waiting for sealed follow expiry");
            }
            if (age - stopped < 60) return WaitFor("Waiting for passage");
            if (!fixtureChanged)
            {
                for (int k = 1; k <= 3; k++) Main.tile[X + 10, Y - k].ClearEverything();
                NetMessage.SendTileSquare(-1, X + 10, Y - 2, 5);
                fixtureChanged = true;
                Log("passage-open", new { age, Tasks.LiveFollowing });
            }
            if (Id == "follow-wait-replace")
            {
                if (Tasks.LiveFollowing || Demo.StopRevision <= revision || p.Center.X > stopX - 32 || discontinuity)
                { Finish("FAIL", "Replacement lost or old follow resumed"); return true; }
                if (age - stopped >= 330) { Pass(); return true; }
                return WaitFor("Observing replacement past the old deadline");
            }
            if (!Tasks.LiveFollowing || Demo.StopRevision != revision)
            { Finish("FAIL", "Follow changed while waiting"); return true; }
        }
        if (age >= 30 && !Tasks.LiveFollowing && Id != "return-to-player" && replies.Contains("停下等候"))
        { Finish("FAIL", "Follow stopped before arrival"); return true; }
        if (dynamicTarget && runner.Center.X - ownerStart.X < 100)
        {
            if (age > 180) { Finish("BLOCKED", "Controller failed to move 100 pixels"); return true; }
            return false;
        }
        bool near = Math.Abs(gap) <= FollowMovement.ChaseDistance && Math.Abs(p.Bottom.Y - runner.Bottom.Y) <= 24;
        if (near && firstNear == 0) firstNear = age;
        settleTicks = near && Math.Abs(p.velocity.X) < .1f && Math.Abs(runner.velocity.X) < .1f ? settleTicks + 1 : 0;
        if (Id == "follow-craft" && settleTicks >= 15)
        {
            if (!fixtureChanged || p.Center.X - start < 320 || runner.dead)
            { Finish("FAIL", "Did not reach the workbench under original follow"); return true; }
            Turn("改成只用备料");
            return true;
        }
        if (Id == "follow-shuttle")
        {
            if (age > 30 && (!Tasks.LiveFollowing || p.dead || runner.dead || discontinuity ||
                followLeg > 0 && Demo.StopRevision != revision))
            { Finish("FAIL", "Lost continuous follow or observed a position correction"); return true; }
            if (age - followLegStart > 420)
            { Finish("FAIL", $"Follow leg {followLeg} failed to settle, gap={gap:F1}"); return true; }
            if (settleTicks < 15 || age - followLegStart < 165) return WaitFor($"shuttle leg {followLeg}");
            if (followLeg > 0)
            {
                int direction = followLeg % 2 == 1 ? 1 : -1;
                float ownerTravel = (runner.Center.X - controllerLegX) * direction;
                float travel = (p.Center.X - followerLegX) * direction;
                Log("follow-leg", new { followLeg, ownerTravel, travel, gap, age });
                if (ownerTravel < 160) { Finish("BLOCKED", "Controller did not complete the test leg"); return true; }
                if (travel < 64) { Finish("FAIL", "Companion did not follow the reversal"); return true; }
                if (followLeg == 24) { Pass(); return true; }
            }
            else revision = Demo.StopRevision;
            ownerMoving = true;
            controllerLegX = runner.Center.X;
            followerLegX = p.Center.X;
            followLegStart = age;
            settleTicks = 0;
            Send("runner", ++followLeg % 2 == 1 ? "start" : "left");
            return true;
        }
        if (age >= Case.limit && Id is "slime-follow" or "slime-moving" or "bunny-follow" &&
            !lostMount && !discontinuity && Tasks.LiveFollowing && rightPresses >= 30 && distance < 100 && runner.active && !runner.dead)
        { Finish("FAIL", "Mounted follow under 100 px after full window with directional input"); return true; }
        if (Id == "return-to-player" && settleTicks >= 240 && Tasks.Activity.Contains("正在返回") && !replies.Contains("已回到"))
        { Finish("FAIL", "Return stationary for 240 ticks without terminal receipt"); return true; }
        if (settleTicks < 15 || Id == "return-to-player" && !replies.Contains("已回到"))
            return WaitFor($"motion settle: gap={gap:F1}, dy={p.Bottom.Y - runner.Bottom.Y:F1}, vx={p.velocity.X:F2}, settle={settleTicks}/15, following={Tasks.LiveFollowing}");
        bool exercised = Id switch
        {
            "dash-shield" or "dash-tabi" => sawDash,
            "rope-up" or "rope-near" => sawRope,
            "rail" or "rail-mech" => sawCart,
            "wings" => sawFlight,
            "grapple-ledge" => sawGrapple && Y * 16 - p.Bottom.Y >= 120,
            "follow-mixed" => jumpedAfterPool && !p.wet && LocalTerrain.Grounded(p),
            "soaring" => sawFlight && p.empressBrooch,
            "slime-equipped" => !p.mount.Active && p.miscEquips[3].type == ItemID.SlimySaddle,
            "follow-edit" or "follow-reopen" => fixtureChanged,
            _ => true
        };
        if (discontinuity || runner.dead) Finish("INCONCLUSIVE", "Position correction or controller death");
        else if (!exercised) Finish("INCONCLUSIVE", "Arrived without observing the requested mode");
        else if (accepted != true || lostMount || (Id == "rope-near" ? !sawRope || Y * 16 - p.Bottom.Y < 170 : p.Center.X - start < 100 || moving < 8) || maxBeyond > 64 ||
            (Id == "return-to-player" ? !replies.Contains("已回到") : !Tasks.LiveFollowing))
            Finish("FAIL", "Arrival or persistent follow invariant violated");
        else Pass();
        return true;
    }
}
