using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace TerrariaPlayerAgent.GameplaySelfCheck;

internal sealed partial class GameplayFixture
{
    internal void RunNavigation()
    {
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

        // Simulate an input that moves part of a stride and then sticks on apparently clear ground.
        PutFeet(MixedFeet(102, roof));
        actor.velocity = Vector2.Zero;
        actor.releaseJump = true;
        Call(route, "Clear");
        var stalledGoal = MixedFeet(108, roof);
        AdvanceFixtureRoute(stalledGoal);
        PutFeet(MixedFeet(104, roof));
        bool switched = false;
        for (int i = 0; i < 70 && !switched; i++)
        {
            AdvanceFixtureRoute(stalledGoal);
            switched = actor.controlJump && MovementRoute().GetProperty("motion").GetString() == "Jump";
        }
        Check(switched, $"stalled stride switches to a validated jump after partial travel: {MovementRoute()}");
        Call(demo, "RequestStop");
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

        // A fixed work/exploration target spans several straight walking strides.
        Call(route, "Clear");
        PutFeet(longStart);
        actor.velocity = Vector2.Zero;
        Vector2 walkGoal = MixedFeet(54, longFloor);
        int stops = 0, walkTicks = 0;
        string? walking = null;
        for (; walkTicks < 400; walkTicks++)
        {
            walking = AdvanceFixtureRoute(walkGoal);
            if (walking != "Moving") break;
            NativeJumpAndCollision();
            if (actor.Bottom.X > longStart.X + 16 && actor.Bottom.X < walkGoal.X - 32 &&
                Math.Abs(actor.velocity.X) < .15f) stops++;
        }
        Check(walking == "Arrived" && stops == 0 && Vector2.Distance(actor.Bottom, walkGoal) <= 8,
            $"level work route keeps moving between strides ({walking}, {walkTicks} ticks, {stops} stopped frames)");

        // Approach from the right to exercise the opposite leading edge from LiveTest.
        for (int h = 1; h <= 3; h++) ConstructionTile(43, longFloor - h, TileID.Dirt);
        PlaceForFollow(walkGoal, longStart);
        bool jumpedRunning = false;
        for (int tick = 0; tick < 100 && actor.Bottom.X > 44 * 16; tick++)
        {
            Step();
            NativeJumpAndCollision();
            if (actor.velocity.Y < 0)
            {
                jumpedRunning = actor.velocity.X < -1 && actor.position.X > 44 * 16;
                break;
            }
        }
        Check(jumpedRunning, "leftward follow jumps before wall contact with horizontal momentum");
        Order("停止");
        Step();
        Check(!actor.controlLeft && !actor.controlJump, "stop releases a running jump and its horizontal input");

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

    }
}
