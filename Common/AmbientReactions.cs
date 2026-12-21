using System;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.GameContent.Events;
using Terraria.ID;
using Terraria.ModLoader;

namespace TerrariaPlayerAgent.Common;

// Thin server-side Terraria adapter over AmbientReactionEngine.
// Reads authoritative server world/actor state only; never writes to world or player inputs.
public sealed class AmbientReactions : ModSystem
{
    private readonly AmbientReactionEngine engine = new();
    private int boundGeneration = -1;
    private string boundWorld = "";

    private DemoPlayerSystem Demo => ModContent.GetInstance<DemoPlayerSystem>();
    private MultiplayerProbe Probe => ModContent.GetInstance<MultiplayerProbe>();
    private MultiplayerTasks Tasks => ModContent.GetInstance<MultiplayerTasks>();

    public override void OnWorldUnload() => Reset();

    internal void Reset()
    {
        engine.Reset();
        boundGeneration = -1;
        boundWorld = "";
    }

    internal void Tick()
    {
        if (Main.netMode != NetmodeID.Server || !MultiplayerTasks.ActionsEnabled || !Probe.ControllerValid ||
            Demo.Actor is not { active: true } actor || !NativeCombat.IsAuthoritativeActor(actor))
            return;

        EnsureBound();
        AmbientSnapshot snap = Capture(actor);
        if (engine.Evaluate(snap, Environment.TickCount64, out AmbientSpeech speech))
            Probe.SendSpeech(speech.Channel, speech.Text, speech.MirrorToChat, speech.ShowBubble);
    }

    internal void TriggerMilestone(AmbientEvent evt)
    {
        if (Main.netMode != NetmodeID.Server || !MultiplayerTasks.ActionsEnabled || !Probe.ControllerValid ||
            Demo.Actor is not { active: true } actor || !NativeCombat.IsAuthoritativeActor(actor))
            return;

        EnsureBound();
        AmbientSnapshot snap = Capture(actor);
        if (engine.TryTriggerMilestone(evt, snap, Environment.TickCount64, out AmbientSpeech speech))
            Probe.SendSpeech(speech.Channel, speech.Text, speech.MirrorToChat, speech.ShowBubble);
    }

    internal object? BuildChatContext()
    {
        if (Main.netMode != NetmodeID.Server || !Probe.ControllerValid ||
            Demo.Actor is not { active: true } actor || !NativeCombat.IsAuthoritativeActor(actor))
            return null;

        AmbientSnapshot snap = Capture(actor);
        return new
        {
            summary = engine.BuildContextSummary(snap),
            dayTime = snap.DayTime,
            biome = AmbientDialogue.BiomeName(snap.Biome),
            depth = AmbientDialogue.DepthName(snap.Depth),
            life = snap.Life,
            maxLife = snap.MaxLife,
            mana = snap.Mana,
            maxMana = snap.MaxMana,
            dead = snap.Dead,
            boss = snap.BossActive ? snap.BossName : "",
            nearbyHostiles = snap.NearbyHostiles,
            activity = snap.Activity
        };
    }

    private void EnsureBound()
    {
        string world = MultiplayerTasks.WorldId;
        if (boundGeneration == Demo.ActorGeneration && boundWorld == world) return;
        engine.Reset();
        boundGeneration = Demo.ActorGeneration;
        boundWorld = world;
    }

    private AmbientSnapshot Capture(Player actor)
    {
        bool bossActive = false;
        string bossName = "";
        int nearbyHostiles = 0;
        for (int i = 0; i < Main.maxNPCs; i++)
        {
            NPC npc = Main.npc[i];
            if (!npc.active) continue;
            if (!bossActive && IsTrackedBoss(npc))
            {
                bossActive = true;
                bossName = npc.GivenOrTypeName;
            }
            if (!npc.friendly && npc.damage > 0 && !npc.CountsAsACritter &&
                Vector2.DistanceSquared(npc.Center, actor.Center) <= 640f * 640f)
                nearbyHostiles++;
        }

        AmbientDepth depth = ResolveDepth(actor);
        AmbientBiome biome = ResolveBiome(actor);

        // Server does not run full client lighting; approximate darkness from depth + night + no nearby torch/light pet.
        bool inDarkness = !actor.dead && IsLikelyDark(actor, depth);
        string activity = Tasks.Activity;
        bool peacefulIdle = !actor.dead &&
            Tasks.CurrentGoalId == null &&
            (activity.StartsWith("原地等候", StringComparison.Ordinal) ||
             activity.StartsWith("待命", StringComparison.Ordinal) ||
             activity.StartsWith("跟随", StringComparison.Ordinal)) &&
            actor.velocity.LengthSquared() < 0.25f;

        return new AmbientSnapshot
        {
            DayTime = Main.dayTime,
            Raining = Main.raining,
            Thunderstorm = Main.IsItStorming,
            Sandstorm = Sandstorm.Happening && depth == AmbientDepth.Surface && actor.ZoneDesert,
            Windy = Main.IsItAHappyWindyDay,
            LanternNight = LanternNight.LanternsUp,
            BloodMoon = Main.bloodMoon,
            Eclipse = Main.eclipse,
            SlimeRain = Main.slimeRain,
            PumpkinMoon = Main.pumpkinMoon,
            FrostMoon = Main.snowMoon,
            InvasionType = Main.invasionType,
            BossActive = bossActive,
            BossName = bossName,
            Biome = biome,
            Depth = depth,
            Life = actor.statLife,
            MaxLife = actor.statLifeMax2,
            Mana = actor.statMana,
            MaxMana = actor.statManaMax2,
            Dead = actor.dead,
            InDarkness = inDarkness,
            PeacefulIdle = peacefulIdle,
            NearbyHostiles = nearbyHostiles,
            Activity = activity
        };
    }

    internal static bool IsTrackedBoss(NPC npc) =>
        npc.boss || npc.type is NPCID.EaterofWorldsHead or NPCID.BrainofCthulhu;

    private static AmbientDepth ResolveDepth(Player actor)
    {
        if (actor.ZoneUnderworldHeight) return AmbientDepth.Underworld;
        if (actor.ZoneSkyHeight) return AmbientDepth.Space;
        if (actor.ZoneDirtLayerHeight || actor.ZoneRockLayerHeight) return AmbientDepth.Underground;
        return AmbientDepth.Surface;
    }

    private static AmbientBiome ResolveBiome(Player actor)
    {
        if (actor.ZoneShimmer) return AmbientBiome.Shimmer;
        if (actor.ZoneLihzhardTemple) return AmbientBiome.Temple;
        if (actor.ZoneDungeon) return AmbientBiome.Dungeon;
        if (actor.ZoneMeteor) return AmbientBiome.Meteor;
        if (actor.ZoneGraveyard) return AmbientBiome.Graveyard;
        if (actor.ZoneGlowshroom) return AmbientBiome.GlowingMushroom;
        if (actor.ZoneCorrupt) return AmbientBiome.Corruption;
        if (actor.ZoneCrimson) return AmbientBiome.Crimson;
        if (actor.ZoneHallow) return AmbientBiome.Hallow;
        if (actor.ZoneJungle) return AmbientBiome.Jungle;
        if (actor.ZoneBeach) return AmbientBiome.Ocean;
        if (actor.ZoneSnow) return AmbientBiome.Snow;
        if (actor.ZoneDesert || actor.ZoneUndergroundDesert) return AmbientBiome.Desert;
        return AmbientBiome.Forest;
    }

    private static bool IsLikelyDark(Player actor, AmbientDepth depth)
    {
        if (depth == AmbientDepth.Underworld) return false;
        bool ambientDark = depth == AmbientDepth.Underground || (!Main.dayTime && depth == AmbientDepth.Surface);
        if (!ambientDark) return false;
        if (actor.HasBuff(BuffID.Shine) || actor.HasBuff(BuffID.NightOwl) ||
            actor.HasBuff(BuffID.ShadowOrb) || actor.HasBuff(BuffID.Wisp) ||
            actor.HasBuff(BuffID.CrimsonHeart) || actor.HasBuff(BuffID.FairyBlue) ||
            actor.HasBuff(BuffID.FairyGreen) || actor.HasBuff(BuffID.FairyRed))
            return false;
        if (actor.HeldItem.type > ItemID.None && ItemID.Sets.Torches[actor.HeldItem.type])
            return false;

        Point center = actor.Center.ToTileCoordinates();
        for (int dx = -8; dx <= 8; dx++)
        for (int dy = -6; dy <= 6; dy++)
        {
            int x = center.X + dx, y = center.Y + dy;
            if (!WorldGen.InWorld(x, y, 1)) continue;
            Tile tile = Main.tile[x, y];
            if (tile.HasTile && (tile.TileType == TileID.Torches || tile.TileType == TileID.Campfire ||
                tile.TileType == TileID.HangingLanterns || tile.TileType == TileID.Candelabras ||
                tile.TileType == TileID.Candles || tile.TileType == TileID.Chandeliers ||
                tile.TileType == TileID.Lamps || tile.TileType == TileID.WaterCandle ||
                tile.TileType == TileID.PeaceCandle))
                return false;
        }
        return true;
    }
}

// Observes confirmed native Boss kills so despawns never trigger false victory lines.
public sealed class AmbientBossKillObserver : GlobalNPC
{
    public override void OnKill(NPC npc)
    {
        if (Main.netMode != NetmodeID.Server) return;
        bool isEow = npc.type is NPCID.EaterofWorldsHead or NPCID.EaterofWorldsBody or NPCID.EaterofWorldsTail;
        if (!isEow && !AmbientReactions.IsTrackedBoss(npc)) return;

        for (int i = 0; i < Main.maxNPCs; i++)
        {
            if (i == npc.whoAmI) continue;
            NPC other = Main.npc[i];
            if (!other.active) continue;
            if (isEow && other.type is NPCID.EaterofWorldsHead or NPCID.EaterofWorldsBody or NPCID.EaterofWorldsTail)
                return;
            if (!isEow && AmbientReactions.IsTrackedBoss(other))
                return;
        }
        ModContent.GetInstance<AmbientReactions>().TriggerMilestone(AmbientEvent.BossDefeated);
    }
}
