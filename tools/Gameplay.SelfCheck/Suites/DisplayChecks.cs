using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace TerrariaPlayerAgent.GameplaySelfCheck;

internal sealed partial class GameplayFixture
{
    internal void RunDisplay()
    {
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

    }
}
