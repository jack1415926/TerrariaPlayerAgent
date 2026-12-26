using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.GameContent.Events;
using Terraria.ID;
using Terraria.ModLoader;

namespace TerrariaPlayerAgent.Common;

// Thin server-side Terraria adapter over AmbientReactionEngine.
// Reads authoritative server world, actor, and human controller state only; never writes to world or inputs.
public sealed class AmbientReactions : ModSystem
{
    private const int DiscoveryScanIntervalTicks = 30;
    private const int MaxRememberedPoints = 256;
    private const int MaxRememberedNpcs = 128;

    private readonly AmbientReactionEngine engine = new();
    private readonly HashSet<Point> reportedTiles = new();
    private readonly HashSet<string> reportedNpcKeys = new();
    private int boundGeneration = -1;
    private string boundWorld = "";
    private ulong nextDiscoveryScanTick;
    private string cachedHighlights = "";

    private DemoPlayerSystem Demo => ModContent.GetInstance<DemoPlayerSystem>();
    private MultiplayerProbe Probe => ModContent.GetInstance<MultiplayerProbe>();
    private MultiplayerTasks Tasks => ModContent.GetInstance<MultiplayerTasks>();

    public override void OnWorldUnload() => Reset();

    internal void Reset()
    {
        engine.Reset();
        reportedTiles.Clear();
        reportedNpcKeys.Clear();
        boundGeneration = -1;
        boundWorld = "";
        nextDiscoveryScanTick = 0;
        cachedHighlights = "";
    }

    internal void Tick()
    {
        if (Main.netMode != NetmodeID.Server || !MultiplayerTasks.ActionsEnabled || !Probe.ControllerValid ||
            Demo.Actor is not { active: true } actor || !NativeCombat.IsAuthoritativeActor(actor))
            return;

        EnsureBound();
        long nowMs = Environment.TickCount64;
        AmbientSnapshot snap = Capture(actor, includeHighlights: false);
        if (engine.Evaluate(snap, nowMs, out AmbientSpeech speech))
        {
            Probe.SendSpeech(speech.Channel, speech.Text, speech.MirrorToChat, speech.ShowBubble);
            return;
        }

        if (!actor.dead && Main.GameUpdateCount >= nextDiscoveryScanTick)
        {
            nextDiscoveryScanTick = Main.GameUpdateCount + DiscoveryScanIntervalTicks;
            TryEmitLocalDiscovery(actor, snap, nowMs);
        }
    }

    internal void TriggerMilestone(AmbientEvent evt, string? catchLabel = null)
    {
        if (Main.netMode != NetmodeID.Server || !MultiplayerTasks.ActionsEnabled || !Probe.ControllerValid ||
            Demo.Actor is not { active: true } actor || !NativeCombat.IsAuthoritativeActor(actor))
            return;

        EnsureBound();
        AmbientSnapshot snap = Capture(actor, includeHighlights: false);
        if (!string.IsNullOrWhiteSpace(catchLabel))
            snap = snap with { CatchLabel = catchLabel };
        if (engine.TryTriggerMilestone(evt, snap, Environment.TickCount64, out AmbientSpeech speech))
            Probe.SendSpeech(speech.Channel, speech.Text, speech.MirrorToChat, speech.ShowBubble);
    }

    internal string DescribeWorldSituation(Player actor, WorldSituationQueryKind kind)
    {
        AmbientSnapshot ambient = Capture(actor, includeHighlights: kind == WorldSituationQueryKind.Nearby);
        var pillars = new List<string>(4);
        if (NPC.TowerActiveSolar) pillars.Add("日耀柱");
        if (NPC.TowerActiveVortex) pillars.Add("星旋柱");
        if (NPC.TowerActiveNebula) pillars.Add("星云柱");
        if (NPC.TowerActiveStardust) pillars.Add("星尘柱");

        int friendlyNpcs = 0;
        if (kind == WorldSituationQueryKind.Nearby)
        {
            for (int i = 0; i < Main.maxNPCs; i++)
            {
                NPC npc = Main.npc[i];
                if (npc.active && npc.friendly && !npc.CountsAsACritter &&
                    Vector2.DistanceSquared(npc.Center, actor.Center) <= 560f * 560f &&
                    Collision.CanHitLine(actor.Center, 1, 1, npc.Center, 1, 1))
                    friendlyNpcs++;
            }
        }

        Point tile = actor.Center.ToTileCoordinates();
        var situation = new WorldSituationSnapshot
        {
            Ambient = ambient,
            GameTime = Main.time,
            InvasionProgress = Main.invasionProgress,
            InvasionProgressMax = Main.invasionProgressMax,
            RemainingPillars = pillars.Count,
            PillarNames = string.Join("、", pillars),
            TileX = tile.X,
            TileY = tile.Y,
            FriendlyNpcCount = friendlyNpcs
        };
        return CompanionWorldQuery.Format(kind, situation);
    }

    internal object? BuildChatContext()
    {
        if (Main.netMode != NetmodeID.Server || !Probe.ControllerValid ||
            Demo.Actor is not { active: true } actor || !NativeCombat.IsAuthoritativeActor(actor))
            return null;

        AmbientSnapshot snap = Capture(actor, includeHighlights: true);
        CompanionRoleConfig role = Demo.Role;
        return new
        {
            companionName = actor.name,
            roleMode = role.ModeKey,
            roleLabel = role.DisplayName,
            allowCombat = role.AllowCombat,
            countInDifficultyScaling = role.CountInDifficultyScaling,
            summary = engine.BuildContextSummary(snap) +
                $"；角色定位：{role.DisplayName}（{(role.AllowCombat ? "可战斗与自卫，计入适用多人难度人数" : "禁止攻击与反击，排除多人难度人数，仅后勤与避险")}）",
            dayTime = snap.DayTime,
            biome = AmbientDialogue.BiomeName(snap.Biome),
            depth = AmbientDialogue.DepthName(snap.Depth),
            life = snap.Life,
            maxLife = snap.MaxLife,
            mana = snap.Mana,
            maxMana = snap.MaxMana,
            dead = snap.Dead,
            freeInventorySlots = snap.FreeInventorySlots,
            boss = snap.BossActive ? snap.BossName : "",
            nearbyHostiles = snap.NearbyHostiles,
            playerLife = snap.HasPlayer ? snap.PlayerLife : 0,
            playerMaxLife = snap.HasPlayer ? snap.PlayerMaxLife : 0,
            playerDead = snap.HasPlayer && snap.PlayerDead,
            playerDistanceTiles = snap.HasPlayer ? (int)Math.Round(snap.PlayerDistancePx / 16f) : -1,
            nearbyHighlights = snap.NearbyHighlights,
            activity = snap.Activity
        };
    }

    private void EnsureBound()
    {
        string world = MultiplayerTasks.WorldId;
        if (boundGeneration == Demo.ActorGeneration && boundWorld == world) return;
        bool worldChanged = boundWorld != world;
        engine.Reset();
        if (worldChanged)
        {
            reportedTiles.Clear();
            reportedNpcKeys.Clear();
        }
        boundGeneration = Demo.ActorGeneration;
        boundWorld = world;
        nextDiscoveryScanTick = 0;
        cachedHighlights = "";
    }

    private AmbientSnapshot Capture(Player actor, bool includeHighlights)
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

        bool inDarkness = !actor.dead && IsLikelyDark(actor, depth);
        string activity = Tasks.Activity;
        bool peacefulIdle = !actor.dead &&
            Tasks.CurrentGoalId == null &&
            (activity.StartsWith("原地等候", StringComparison.Ordinal) ||
             activity.StartsWith("待命", StringComparison.Ordinal) ||
             activity.StartsWith("跟随", StringComparison.Ordinal)) &&
            actor.velocity.LengthSquared() < 0.25f;

        int freeSlots = CountFreeBagSlots(actor);
        bool actorDrowning = !actor.dead && actor.wet && actor.breathMax > 0 && actor.breath * 3 < actor.breathMax;
        string actorDebuff = actor.dead ? "" : DetectHarmfulDebuff(actor);

        bool hasPlayer = false;
        int playerLife = 0, playerMaxLife = 0;
        bool playerDead = false, playerDrowning = false;
        string playerDebuff = "";
        float playerDistancePx = 0f;
        int controllerSlot = Probe.ControllerSlot;
        if (controllerSlot >= 0 && controllerSlot < Main.maxPlayers && Main.player[controllerSlot] is { active: true } human)
        {
            hasPlayer = true;
            playerLife = human.statLife;
            playerMaxLife = human.statLifeMax2;
            playerDead = human.dead;
            playerDrowning = !human.dead && human.wet && human.breathMax > 0 && human.breath * 3 < human.breathMax;
            playerDebuff = human.dead ? "" : DetectHarmfulDebuff(human);
            playerDistancePx = Vector2.Distance(actor.Center, human.Center);
        }

        string highlights = includeHighlights ? ScanHighlightsText(actor, depth, biome) : cachedHighlights;
        var anglerQuest = FishingInspector.InspectAnglerQuest(actor);
        bool lunarPillars = NPC.TowerActiveSolar || NPC.TowerActiveVortex || NPC.TowerActiveNebula || NPC.TowerActiveStardust;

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
            PartyActive = BirthdayParty.PartyIsUp,
            OldOnesArmy = DD2Event.Ongoing,
            LunarPillarsActive = lunarPillars,
            Hardmode = Main.hardMode,
            LogisticsMode = !Demo.Role.AllowCombat,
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
            Activity = activity,
            FreeInventorySlots = freeSlots,
            HasInventoryInfo = true,
            ActorDrowning = actorDrowning,
            ActorDebuff = actorDebuff,
            HasPlayer = hasPlayer,
            PlayerLife = playerLife,
            PlayerMaxLife = playerMaxLife,
            PlayerDead = playerDead,
            PlayerDrowning = playerDrowning,
            PlayerDebuff = playerDebuff,
            PlayerDistancePx = playerDistancePx,
            NearbyHighlights = highlights,
            AnglerQuestAvailable = anglerQuest.HasAngler && !anglerQuest.Finished && anglerQuest.ItemType > ItemID.None,
            AnglerQuestName = anglerQuest.ItemName
        };
    }

    private void TryEmitLocalDiscovery(Player actor, in AmbientSnapshot baseSnap, long nowMs)
    {
        var visibleHighlights = new List<string>(4);

        // 1. Scan nearby visible NPCs (within 560 px) for bound NPCs, merchants, and rare creatures
        for (int i = 0; i < Main.maxNPCs; i++)
        {
            NPC npc = Main.npc[i];
            if (!npc.active || Vector2.DistanceSquared(npc.Center, actor.Center) > 560f * 560f) continue;
            if (!TryClassifyNotableNpc(npc, out AmbientEvent evt, out string label)) continue;
            if (!Collision.CanHitLine(actor.Center, 1, 1, npc.Center, 1, 1)) continue;

            if (visibleHighlights.Count < 4 && !visibleHighlights.Contains(label))
                visibleHighlights.Add(label);

            string key = $"{npc.whoAmI}:{npc.type}:{npc.GivenName}";
            if (reportedNpcKeys.Contains(key)) continue;

            AmbientSnapshot discoverySnap = baseSnap with { DiscoveryLabel = label };
            if (engine.TryTriggerMilestone(evt, discoverySnap, nowMs, out AmbientSpeech speech))
            {
                RememberNpc(key);
                Probe.SendSpeech(speech.Channel, speech.Text, speech.MirrorToChat, speech.ShowBubble);
                cachedHighlights = string.Join("、", visibleHighlights);
                return;
            }
        }

        // 2. Scan nearby visible tiles (±20x12 tiles, strict line-of-sight) for life crystals/fruits and adventure chests
        Point center = actor.Center.ToTileCoordinates();
        bool allowWildChests = baseSnap.Depth != AmbientDepth.Surface ||
            baseSnap.Biome is AmbientBiome.Ocean or AmbientBiome.Dungeon or AmbientBiome.Temple;

        for (int dx = -20; dx <= 20; dx++)
        for (int dy = -12; dy <= 12; dy++)
        {
            int x = center.X + dx, y = center.Y + dy;
            if (!WorldGen.InWorld(x, y, 2)) continue;
            Tile tile = Main.tile[x, y];
            if (!tile.HasTile) continue;

            AmbientEvent tileEvent = AmbientEvent.None;
            string label = "";
            Point anchor = new(x, y);

            if (tile.TileType == TileID.Heart)
            {
                anchor = new Point(x - (tile.TileFrameX % 36) / 18, y - (tile.TileFrameY % 36) / 18);
                tileEvent = AmbientEvent.FoundLifeCrystal;
                label = "生命水晶";
            }
            else if (tile.TileType == TileID.LifeFruit)
            {
                anchor = new Point(x - (tile.TileFrameX % 36) / 18, y - (tile.TileFrameY % 36) / 18);
                tileEvent = AmbientEvent.FoundLifeCrystal;
                label = "生命果";
            }
            else if (allowWildChests && tile.TileType is TileID.Containers or TileID.Containers2 &&
                     tile.TileFrameX % 36 == 0 && tile.TileFrameY % 36 == 0 &&
                     TryClassifyAdventureChest(tile, x, y, out string chestLabel))
            {
                anchor = new Point(x, y);
                tileEvent = AmbientEvent.FoundTreasureChest;
                label = chestLabel;
            }
            else
            {
                continue;
            }

            Vector2 worldTarget = new((anchor.X + 1) * 16f, (anchor.Y + 1) * 16f);
            if (!Collision.CanHitLine(actor.Center, 1, 1, worldTarget, 1, 1)) continue;

            if (visibleHighlights.Count < 4 && !visibleHighlights.Contains(label))
                visibleHighlights.Add(label);

            if (reportedTiles.Contains(anchor)) continue;

            AmbientSnapshot discoverySnap = baseSnap with { DiscoveryLabel = label };
            if (engine.TryTriggerMilestone(tileEvent, discoverySnap, nowMs, out AmbientSpeech speech))
            {
                RememberTile(anchor);
                Probe.SendSpeech(speech.Channel, speech.Text, speech.MirrorToChat, speech.ShowBubble);
                cachedHighlights = string.Join("、", visibleHighlights);
                return;
            }
        }

        cachedHighlights = string.Join("、", visibleHighlights);
    }

    private string ScanHighlightsText(Player actor, AmbientDepth depth, AmbientBiome biome)
    {
        var items = new List<string>(4);
        for (int i = 0; i < Main.maxNPCs && items.Count < 4; i++)
        {
            NPC npc = Main.npc[i];
            if (!npc.active || Vector2.DistanceSquared(npc.Center, actor.Center) > 560f * 560f) continue;
            if (TryClassifyNotableNpc(npc, out _, out string label) &&
                Collision.CanHitLine(actor.Center, 1, 1, npc.Center, 1, 1) &&
                !items.Contains(label))
                items.Add(label);
        }

        Point center = actor.Center.ToTileCoordinates();
        bool allowWildChests = depth != AmbientDepth.Surface ||
            biome is AmbientBiome.Ocean or AmbientBiome.Dungeon or AmbientBiome.Temple;
        for (int dx = -18; dx <= 18 && items.Count < 4; dx++)
        for (int dy = -10; dy <= 10 && items.Count < 4; dy++)
        {
            int x = center.X + dx, y = center.Y + dy;
            if (!WorldGen.InWorld(x, y, 2)) continue;
            Tile tile = Main.tile[x, y];
            if (!tile.HasTile) continue;
            string? label = null;
            if (tile.TileType == TileID.Heart && tile.TileFrameX % 36 == 0 && tile.TileFrameY % 36 == 0) label = "生命水晶";
            else if (tile.TileType == TileID.LifeFruit && tile.TileFrameX % 36 == 0 && tile.TileFrameY % 36 == 0) label = "生命果";
            else if (allowWildChests && tile.TileType is TileID.Containers or TileID.Containers2 &&
                     tile.TileFrameX % 36 == 0 && tile.TileFrameY % 36 == 0 &&
                     TryClassifyAdventureChest(tile, x, y, out string chestLabel))
                label = chestLabel;
            if (label != null && !items.Contains(label) &&
                Collision.CanHitLine(actor.Center, 1, 1, new Vector2((x + 1) * 16f, (y + 1) * 16f), 1, 1))
                items.Add(label);
        }
        return string.Join("、", items);
    }

    private void RememberTile(Point p)
    {
        if (reportedTiles.Count >= MaxRememberedPoints) reportedTiles.Clear();
        reportedTiles.Add(p);
    }

    private void RememberNpc(string key)
    {
        if (reportedNpcKeys.Count >= MaxRememberedNpcs) reportedNpcKeys.Clear();
        reportedNpcKeys.Add(key);
    }

    private static bool TryClassifyNotableNpc(NPC npc, out AmbientEvent evt, out string label)
    {
        evt = AmbientEvent.None;
        label = "";
        switch (npc.type)
        {
            case NPCID.BoundGoblin: evt = AmbientEvent.FoundBoundNpc; label = "被绑住的哥布林工匠"; return true;
            case NPCID.BoundMechanic: evt = AmbientEvent.FoundBoundNpc; label = "被绑住的机械师"; return true;
            case NPCID.BoundWizard: evt = AmbientEvent.FoundBoundNpc; label = "被绑住的巫师"; return true;
            case NPCID.WebbedStylist: evt = AmbientEvent.FoundBoundNpc; label = "被蛛网缠住的发型师"; return true;
            case NPCID.BartenderUnconscious: evt = AmbientEvent.FoundBoundNpc; label = "昏迷的酒馆老板"; return true;
            case NPCID.GolferRescue: evt = AmbientEvent.FoundBoundNpc; label = "被困的高尔夫球手"; return true;
            case NPCID.TravellingMerchant: evt = AmbientEvent.FoundTravelingMerchant; label = "旅商"; return true;
            case NPCID.SkeletonMerchant: evt = AmbientEvent.FoundTravelingMerchant; label = "骷髅商人"; return true;
            case NPCID.LostGirl: evt = AmbientEvent.FoundRareCreature; label = "伪装成迷失女孩的宁芙"; return true;
            case NPCID.Nymph: evt = AmbientEvent.FoundRareCreature; label = "宁芙"; return true;
            case NPCID.Pinky: evt = AmbientEvent.FoundRareCreature; label = "粉史莱姆"; return true;
            case NPCID.DungeonSlime: evt = AmbientEvent.FoundRareCreature; label = "地牢史莱姆"; return true;
            case NPCID.Tim: evt = AmbientEvent.FoundRareCreature; label = "蒂姆"; return true;
            case NPCID.RuneWizard: evt = AmbientEvent.FoundRareCreature; label = "符文巫师"; return true;
        }
        if (npc.CountsAsACritter && npc.rarity >= 2)
        {
            evt = AmbientEvent.FoundRareCreature;
            label = string.IsNullOrWhiteSpace(npc.GivenOrTypeName) ? "稀有金色小动物" : npc.GivenOrTypeName;
            return true;
        }
        return false;
    }

    private static bool TryClassifyAdventureChest(Tile tile, int x, int y, out string label)
    {
        label = "";
        int chestIndex = Chest.FindChest(x, y);
        if (chestIndex < 0 || chestIndex >= Main.maxChests || Main.chest[chestIndex] is not { } chest)
            return false;
        // Skip player-named base chests and already-emptied chests.
        if (!string.IsNullOrWhiteSpace(chest.name)) return false;
        bool hasAnyItem = false;
        for (int i = 0; i < chest.item.Length; i++)
            if (chest.item[i] is { IsAir: false }) { hasAnyItem = true; break; }
        if (!hasAnyItem) return false;

        int style = tile.TileFrameX / 36;
        if (tile.TileType == TileID.Containers)
        {
            label = style switch
            {
                1 => "金箱",
                2 => "上锁的金箱",
                3 => "暗影箱",
                4 => "上锁的暗影箱",
                10 => "常春藤箱",
                11 => "冰冻箱",
                12 => "生命木箱",
                13 => "天域箱",
                15 => "蛛丝箱",
                16 => "丛林蜥蜴箱",
                17 => "水中箱",
                18 => "丛林生物群系箱",
                19 => "腐化生物群系箱",
                20 => "猩红生物群系箱",
                21 => "神圣生物群系箱",
                22 => "冰雪生物群系箱",
                23 => "上锁的丛林生物群系箱",
                24 => "上锁的腐化生物群系箱",
                25 => "上锁的猩红生物群系箱",
                26 => "上锁的神圣生物群系箱",
                27 => "上锁的冰雪生物群系箱",
                _ => ""
            };
            return label.Length > 0;
        }
        if (tile.TileType == TileID.Containers2)
        {
            label = style switch
            {
                10 => "沙岩宝箱",
                12 => "沙漠生物群系箱",
                13 => "上锁的沙漠生物群系箱",
                _ => ""
            };
            return label.Length > 0;
        }
        return false;
    }

    private static int CountFreeBagSlots(Player actor)
    {
        int free = 0;
        for (int i = 0; i < 50 && i < actor.inventory.Length; i++)
            if (actor.inventory[i].IsAir) free++;
        return free;
    }

    private static string DetectHarmfulDebuff(Player player)
    {
        if (player.HasBuff(BuffID.OnFire3)) return "狱火";
        if (player.HasBuff(BuffID.OnFire)) return "着火";
        if (player.HasBuff(BuffID.CursedInferno)) return "诅咒地狱";
        if (player.HasBuff(BuffID.Frostburn2)) return "冻伤";
        if (player.HasBuff(BuffID.Frostburn)) return "霜冻";
        if (player.HasBuff(BuffID.Venom)) return "酸性毒液";
        if (player.HasBuff(BuffID.Poisoned)) return "中毒";
        if (player.HasBuff(BuffID.Bleeding)) return "流血";
        return "";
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
