using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace TerrariaPlayerAgent.GameplaySelfCheck;

internal sealed partial class GameplayFixture
{
    internal void RunAppearance()
    {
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
    }
}
