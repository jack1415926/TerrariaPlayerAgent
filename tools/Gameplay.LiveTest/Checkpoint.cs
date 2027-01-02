using System;
using System.IO;
using System.Reflection;
using System.Text.Json;
using Terraria;
using Terraria.ModLoader;
using Terraria.ModLoader.IO;

namespace TerrariaPlayerAgent.Common;

public sealed partial class LiveTest
{
    private bool CheckpointEnabled => Environment.GetEnvironmentVariable("TPA_LIVE_CHECKPOINT") == "1";
    private TagCompound? checkpointActor;
    private Action? restoreCheckpointTerrain;
    private Action? restoreSessionTerrain;

    internal void GetCaseTerrainBounds(out int left, out int right, out int top, out int bottom)
    {
        int rawLeft, rawRight, rawTop, rawBottom;
        if (Id == "boss-wof")
        {
            rawLeft = X - 88;
            rawRight = X + 2808;
            rawTop = Y - 32;
            rawBottom = Y + 12;
        }
        else if (FullNight)
        {
            rawLeft = X - 120;
            rawRight = X + 120;
            rawTop = Y - 56;
            rawBottom = Y + 54;
        }
        else if (PillarBoss || Id is "boss-empress" or "boss-moon-lord" or "boss-twins-dual" or "boss-prime-long")
        {
            rawLeft = X - 230;
            rawRight = X + 230;
            rawTop = Y - 80;
            rawBottom = Y + 50;
        }
        else if (Id == "survey-long")
        {
            rawLeft = X - 36;
            rawRight = X + 150;
            rawTop = Y - 36;
            rawBottom = Y + 32;
        }
        else
        {
            rawLeft = X - 125;
            rawRight = X + 125;
            rawTop = Y - 70;
            rawBottom = Y + 40;
        }
        left = Math.Clamp(rawLeft, 2, Main.maxTilesX - 3);
        right = Math.Clamp(rawRight, left, Main.maxTilesX - 3);
        top = Math.Clamp(rawTop, 2, Main.maxTilesY - 3);
        bottom = Math.Clamp(rawBottom, top, Main.maxTilesY - 3);
    }

    private Action CaptureCaseTerrain()
    {
        GetCaseTerrainBounds(out int left, out int right, out int top, out int bottom);
        int width = right - left + 1;
        int height = bottom - top + 1;

        Action Capture<T>() where T : unmanaged, ITileData
        {
            var data = new T[width, height];
            for (int i = 0; i < width; i++)
            for (int j = 0; j < height; j++)
                data[i, j] = Main.tile[left + i, top + j].Get<T>();
            return () =>
            {
                for (int i = 0; i < width; i++)
                for (int j = 0; j < height; j++)
                    Main.tile[left + i, top + j].Get<T>() = data[i, j];
            };
        }

        return Capture<TileTypeData>() +
            Capture<WallTypeData>() +
            Capture<TileWallWireStateData>() +
            Capture<LiquidData>() +
            Capture<TileWallBrightnessInvisibilityData>();
    }

    private string CheckpointState(Player p) => JsonSerializer.Serialize(new
    {
        Main.ActiveWorldFileData.UniqueId,
        Main.worldName,
        Main.hardMode,
        WorldGen.crimson,
        Main.GameMode,
        NPC.downedBoss1,
        NPC.downedBoss2,
        NPC.downedBoss3,
        NPC.downedQueenBee,
        NPC.downedSlimeKing,
        NPC.downedMechBoss1,
        NPC.downedMechBoss2,
        NPC.downedMechBoss3,
        NPC.downedPlantBoss,
        NPC.downedGolemBoss,
        NPC.downedFishron,
        NPC.downedEmpressOfLight,
        NPC.downedAncientCultist,
        NPC.downedTowerSolar,
        NPC.downedTowerVortex,
        NPC.downedTowerNebula,
        NPC.downedTowerStardust,
        NPC.TowerActiveSolar,
        NPC.TowerActiveVortex,
        NPC.TowerActiveNebula,
        NPC.TowerActiveStardust,
        NPC.LunarApocalypseIsUp,
        NPC.downedMoonlord,
        actorId = ModContent.GetInstance<MultiplayerProfile>().ActorId,
        p.statLifeMax,
        bag = Inventory(p)
    });

    private void PreserveCheckpoint(Player p)
    {
        var profile = ModContent.GetInstance<MultiplayerProfile>();
        var raw = (TagCompound?)typeof(MultiplayerProfile)
            .GetField("checkpoint", BindingFlags.NonPublic | BindingFlags.Instance)
            ?.GetValue(profile);
        if (raw == null)
            throw new InvalidOperationException("Checkpoint requires an initialized MultiplayerProfile checkpoint");
        checkpointActor = (TagCompound)raw.Clone();
        restoreCheckpointTerrain = CaptureCaseTerrain();
        Log("checkpoint-before", JsonSerializer.Deserialize<JsonElement>(CheckpointState(p)));
    }

    private void SaveCheckpointVictory(Player p)
    {
        if (Handler == "boss") EndBoss();
        if (PillarBoss && !NPC.LunarApocalypseIsUp) NPC.MoonLordCountdown = 0;
        CleanupWorldAfterCase(preserveInvasion: (Id == "boss-cultist" || PillarBoss) && NPC.LunarApocalypseIsUp);
        restoreCheckpointTerrain?.Invoke();
        restoreCheckpointTerrain = null;
        if (checkpointActor != null)
        {
            typeof(MultiplayerProfile)
                .GetMethod("Restore", BindingFlags.NonPublic | BindingFlags.Static)!
                .Invoke(null, [p, checkpointActor]);
        }
        if (memory != null) FacilityMemory.Current.Restore(memory);
        string expected = CheckpointState(p);
        Log("checkpoint-saving", JsonSerializer.Deserialize<JsonElement>(expected));
        File.WriteAllText(PathOf("expected-state"), expected);
        phase = "shutdown";
        File.WriteAllText(PathOf("restart"), inputTick.ToString());
        Netplay.SaveOnServerExit = true;
        Netplay.Disconnect = true;
    }

    private bool HandleCheckpointReload(Player p)
    {
        if (suffix == "" || !CheckpointEnabled) return false;
        if (age < 90) return true;
        phase = "checkpoint-reload";
        string actual = CheckpointState(p);
        string expectedPath = PathOf("expected-state");
        string expected = File.Exists(expectedPath) ? File.ReadAllText(expectedPath) : "";
        bool hasSaved = ModContent.GetInstance<MultiplayerProfile>().HasSavedProfile;
        bool matched = expected != "" && actual == expected && hasSaved;
        AppendLineShared(PathOf("events.jsonl"), JsonSerializer.Serialize(new
        {
            tick = Main.GameUpdateCount,
            time = DateTime.UtcNow,
            id = "_checkpoint",
            phase,
            kind = "checkpoint-verified",
            data = new { caseId = RunKey, matched, hasSaved, state = JsonSerializer.Deserialize<JsonElement>(actual) }
        }) + "\n");
        if (matched)
            File.WriteAllText(PathOf("verified-checkpoint.json"), actual);
        else
            File.WriteAllText(PathOf("checkpoint-mismatch.txt"), $"hasSaved={hasSaved}\nexpected={expected}\nactual={actual}\n");
        Done();
        return true;
    }
}
