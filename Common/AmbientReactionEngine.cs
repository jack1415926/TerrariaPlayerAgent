using System;
using System.Collections.Generic;
using System.Text;

namespace TerrariaPlayerAgent.Common;

public sealed class AmbientReactionEngine
{
    public const long GlobalAmbientCooldownMs = 22_000;
    public const long GlobalAlertCooldownMs = 6_000;
    public const long LowHealthCooldownMs = 12_000;
    public const long BiomeCooldownMs = 240_000;
    public const long WeatherTimeCooldownMs = 120_000;
    public const long DarkCooldownMs = 180_000;
    public const long IdleCooldownMs = 240_000;
    public const long BiomeDwellMs = 2_500;
    public const long DarknessDwellMs = 8_000;
    public const long IdleDwellMs = 90_000;
    public const long DebuffDwellMs = 2_500;
    public const long PlayerFarDwellMs = 6_000;
    public const long SurroundedDwellMs = 2_000;
    public const float PlayerFarDistancePx = 1200f;
    public const float PlayerNearRearmPx = 720f;

    private readonly Random rng;
    private readonly Dictionary<AmbientEvent, long> lastEventAt = new();
    private readonly Dictionary<AmbientEvent, Queue<int>> recentLineIndices = new();
    private readonly Queue<string> recentLines = new();

    private bool initialized;
    private AmbientSnapshot prev;
    private AmbientBiome stableBiome;
    private AmbientBiome pendingBiome;
    private long pendingBiomeSinceMs;
    private AmbientDepth stableDepth;
    private AmbientDepth pendingDepth;
    private long pendingDepthSinceMs;
    private long darknessSinceMs;
    private long idleSinceMs;
    private long actorDebuffSinceMs;
    private long playerDebuffSinceMs;
    private long playerFarSinceMs;
    private long playerRespawnedAtMs = long.MinValue / 4;
    private long surroundedSinceMs;
    private bool lowHealthArmed = true;
    private bool wasLowHealth;
    private bool playerLowHealthArmed = true;
    private bool inventoryFullArmed = true;
    private bool playerFarArmed = true;
    private long lastBossKilledAtMs = long.MinValue / 4;
    private long lastAmbientAtMs = long.MinValue / 4;
    private long lastAlertAtMs = long.MinValue / 4;
    private string lastAnnouncedQuest = "";

    public AmbientReactionEngine(int? seed = null)
    {
        rng = seed.HasValue ? new Random(seed.Value) : new Random();
    }

    public IReadOnlyCollection<string> RecentLines => recentLines;

    public void Reset()
    {
        initialized = false;
        prev = default;
        stableBiome = pendingBiome = AmbientBiome.Forest;
        pendingBiomeSinceMs = 0;
        stableDepth = pendingDepth = AmbientDepth.Surface;
        pendingDepthSinceMs = 0;
        darknessSinceMs = 0;
        idleSinceMs = 0;
        actorDebuffSinceMs = 0;
        playerDebuffSinceMs = 0;
        playerFarSinceMs = 0;
        playerRespawnedAtMs = long.MinValue / 4;
        surroundedSinceMs = 0;
        lowHealthArmed = true;
        wasLowHealth = false;
        playerLowHealthArmed = true;
        inventoryFullArmed = true;
        playerFarArmed = true;
        lastBossKilledAtMs = long.MinValue / 4;
        lastAmbientAtMs = long.MinValue / 4;
        lastAlertAtMs = long.MinValue / 4;
        lastAnnouncedQuest = "";
        lastEventAt.Clear();
        recentLines.Clear();
    }

    public bool Evaluate(in AmbientSnapshot snap, long nowMs, out AmbientSpeech speech)
    {
        speech = default;
        if (!initialized)
        {
            initialized = true;
            prev = snap;
            stableBiome = pendingBiome = snap.Biome;
            pendingBiomeSinceMs = nowMs;
            stableDepth = pendingDepth = snap.Depth;
            pendingDepthSinceMs = nowMs;
            darknessSinceMs = snap.InDarkness ? nowMs : 0;
            idleSinceMs = snap.PeacefulIdle ? nowMs : 0;
            lowHealthArmed = snap.MaxLife <= 0 || snap.Life * 4 > snap.MaxLife;
            wasLowHealth = !lowHealthArmed;
            playerLowHealthArmed = !snap.HasPlayer || snap.PlayerMaxLife <= 0 || snap.PlayerLife * 4 > snap.PlayerMaxLife;
            inventoryFullArmed = !snap.HasInventoryInfo || snap.FreeInventorySlots > 2;
            playerFarArmed = !snap.HasPlayer || snap.PlayerDistancePx < PlayerFarDistancePx;
            lastAnnouncedQuest = snap.AnglerQuestAvailable ? (snap.AnglerQuestName ?? "") : "";

            // Only emit urgent danger if spawned straight into active Boss or critical HP.
            if (!snap.Dead && snap.BossActive)
                return TryEmit(AmbientEvent.BossAppeared, snap, nowMs, out speech);
            if (!snap.Dead && IsLowHealth(snap))
            {
                lowHealthArmed = false;
                wasLowHealth = true;
                return TryEmit(AmbientEvent.LowHealth, snap, nowMs, out speech);
            }
            if (!snap.Dead && IsPlayerLowHealth(snap))
            {
                playerLowHealthArmed = false;
                return TryEmit(AmbientEvent.PlayerLowHealth, snap, nowMs, out speech);
            }
            return false;
        }

        AmbientSnapshot old = prev;
        prev = snap;

        if (snap.Dead)
        {
            darknessSinceMs = 0;
            idleSinceMs = 0;
            actorDebuffSinceMs = 0;
            surroundedSinceMs = 0;
            return false;
        }

        // Respawn edge
        if (old.Dead && !snap.Dead)
        {
            lowHealthArmed = true;
            wasLowHealth = false;
            darknessSinceMs = 0;
            idleSinceMs = 0;
            actorDebuffSinceMs = 0;
            surroundedSinceMs = 0;
            stableBiome = pendingBiome = snap.Biome;
            pendingBiomeSinceMs = nowMs;
            stableDepth = pendingDepth = snap.Depth;
            pendingDepthSinceMs = nowMs;
            return TryEmit(AmbientEvent.Respawned, snap, nowMs, out speech);
        }

        // 1. High-priority alerts: human player safety, self critical safety, world alerts
        if (snap.HasPlayer)
        {
            if (snap.PlayerDead && !old.PlayerDead)
            {
                playerLowHealthArmed = true;
                playerDebuffSinceMs = 0;
                playerFarSinceMs = 0;
                if (TryEmit(AmbientEvent.PlayerDied, snap, nowMs, out speech)) return true;
            }
            else if (!snap.PlayerDead && old.PlayerDead)
            {
                playerLowHealthArmed = true;
                playerDebuffSinceMs = 0;
                playerFarSinceMs = 0;
                playerRespawnedAtMs = nowMs;
                if (TryEmit(AmbientEvent.PlayerRespawned, snap, nowMs, out speech)) return true;
            }
            else if (!snap.PlayerDead)
            {
                if (snap.PlayerMaxLife > 0 && snap.PlayerLife * 2 > snap.PlayerMaxLife)
                    playerLowHealthArmed = true;
                if (playerLowHealthArmed && IsPlayerLowHealth(snap))
                {
                    if (TryEmit(AmbientEvent.PlayerLowHealth, snap, nowMs, out speech))
                    {
                        playerLowHealthArmed = false;
                        return true;
                    }
                }
                if (snap.PlayerDrowning && !old.PlayerDrowning)
                    if (TryEmit(AmbientEvent.PlayerDrowning, snap, nowMs, out speech)) return true;
            }
        }

        if (snap.ActorDrowning && !old.ActorDrowning)
            if (TryEmit(AmbientEvent.ActorDrowning, snap, nowMs, out speech)) return true;
        if (snap.MaxLife > 0 && snap.Life * 2 > snap.MaxLife)
        {
            if (wasLowHealth)
            {
                wasLowHealth = false;
                lowHealthArmed = true;
                if (TryEmit(AmbientEvent.RecoveredHealth, snap, nowMs, out speech)) return true;
            }
            else
            {
                lowHealthArmed = true;
            }
        }
        if (lowHealthArmed && IsLowHealth(snap))
        {
            if (TryEmit(AmbientEvent.LowHealth, snap, nowMs, out speech))
            {
                lowHealthArmed = false;
                wasLowHealth = true;
                return true;
            }
        }

        if (snap.BossActive && !old.BossActive)
            if (TryEmit(AmbientEvent.BossAppeared, snap, nowMs, out speech)) return true;
        if (snap.BloodMoon && !old.BloodMoon)
            if (TryEmit(AmbientEvent.BloodMoon, snap, nowMs, out speech)) return true;
        if (snap.Eclipse && !old.Eclipse)
            if (TryEmit(AmbientEvent.SolarEclipse, snap, nowMs, out speech)) return true;
        if (snap.PumpkinMoon && !old.PumpkinMoon)
            if (TryEmit(AmbientEvent.PumpkinMoon, snap, nowMs, out speech)) return true;
        if (snap.FrostMoon && !old.FrostMoon)
            if (TryEmit(AmbientEvent.FrostMoon, snap, nowMs, out speech)) return true;
        if (snap.SlimeRain && !old.SlimeRain)
            if (TryEmit(AmbientEvent.SlimeRain, snap, nowMs, out speech)) return true;
        if (snap.InvasionType > 0 && snap.InvasionType != old.InvasionType)
        {
            AmbientEvent invasionEvent = snap.InvasionType switch
            {
                1 => AmbientEvent.GoblinArmy,
                3 => AmbientEvent.PirateInvasion,
                4 => AmbientEvent.MartianMadness,
                _ => AmbientEvent.InvasionOther
            };
            if (TryEmit(invasionEvent, snap, nowMs, out speech)) return true;
        }
        if (snap.Hardmode && !old.Hardmode)
            if (TryEmit(AmbientEvent.HardmodeUnlocked, snap, nowMs, out speech)) return true;
        if (snap.OldOnesArmy && !old.OldOnesArmy)
            if (TryEmit(AmbientEvent.OldOnesArmy, snap, nowMs, out speech)) return true;
        if (snap.LunarPillarsActive && !old.LunarPillarsActive)
            if (TryEmit(AmbientEvent.LunarPillars, snap, nowMs, out speech)) return true;

        // 2. Boss despawned without a confirmed kill milestone (avoid false "we defeated it!" celebrations)
        if (!snap.BossActive && old.BossActive && nowMs - lastBossKilledAtMs > 5_000)
            if (TryEmit(AmbientEvent.BossEscaped, snap, nowMs, out speech)) return true;

        // 2b. Major world event ended (relief reaction)
        string? endedEvent = DetectEndedMajorEvent(old, snap);
        if (endedEvent != null)
        {
            AmbientSnapshot endedSnap = snap with { EndedEventName = endedEvent };
            if (TryEmit(AmbientEvent.EventEnded, endedSnap, nowMs, out speech)) return true;
        }

        // 2c. Party & daily Angler quest refresh
        if (snap.PartyActive && !old.PartyActive)
            if (TryEmit(AmbientEvent.BirthdayParty, snap, nowMs, out speech)) return true;
        if (snap.AnglerQuestAvailable && !string.IsNullOrWhiteSpace(snap.AnglerQuestName))
        {
            bool questChanged = !string.Equals(snap.AnglerQuestName, lastAnnouncedQuest, StringComparison.Ordinal);
            bool rearmedAtDawn = snap.DayTime && !old.DayTime && !old.AnglerQuestAvailable;
            if ((questChanged || rearmedAtDawn) &&
                TryEmit(AmbientEvent.AnglerQuestRefreshed, snap, nowMs, out speech))
            {
                lastAnnouncedQuest = snap.AnglerQuestName;
                return true;
            }
        }

        // 3. Time & weather transitions (only when outdoors / on surface so underground actors don't comment on sky weather)
        bool skyVisible = snap.Depth is AmbientDepth.Surface or AmbientDepth.Space;
        bool onSurface = snap.Depth == AmbientDepth.Surface;
        if (skyVisible && snap.DayTime != old.DayTime)
        {
            AmbientEvent timeEvt = snap.DayTime ? AmbientEvent.Dawn : AmbientEvent.Nightfall;
            if (TryEmit(timeEvt, snap, nowMs, out speech)) return true;
        }
        if (onSurface)
        {
            if (snap.LanternNight && !old.LanternNight)
                if (TryEmit(AmbientEvent.LanternNight, snap, nowMs, out speech)) return true;
            if (snap.Thunderstorm && !old.Thunderstorm)
                if (TryEmit(AmbientEvent.Thunderstorm, snap, nowMs, out speech)) return true;
            if (snap.Sandstorm && !old.Sandstorm)
                if (TryEmit(AmbientEvent.Sandstorm, snap, nowMs, out speech)) return true;
            if (snap.Raining && !old.Raining && !snap.Thunderstorm)
                if (TryEmit(AmbientEvent.RainStart, snap, nowMs, out speech)) return true;
            if (snap.Windy && !old.Windy && !snap.Raining && !snap.Sandstorm)
                if (TryEmit(AmbientEvent.WindyDay, snap, nowMs, out speech)) return true;
        }

        // 4. Depth & biome transitions with dwell hysteresis to prevent border-crossing spam
        if (snap.Depth != pendingDepth)
        {
            pendingDepth = snap.Depth;
            pendingDepthSinceMs = nowMs;
        }
        else if (snap.Depth != stableDepth && nowMs - pendingDepthSinceMs >= BiomeDwellMs)
        {
            stableDepth = snap.Depth;
            AmbientEvent depthEvt = snap.Depth switch
            {
                AmbientDepth.Underworld => AmbientEvent.DepthUnderworld,
                AmbientDepth.Underground => AmbientEvent.DepthUnderground,
                AmbientDepth.Space => AmbientEvent.DepthSpace,
                _ => AmbientEvent.None
            };
            if (depthEvt != AmbientEvent.None && TryEmit(depthEvt, snap, nowMs, out speech))
                return true;
        }

        if (snap.Biome != pendingBiome)
        {
            pendingBiome = snap.Biome;
            pendingBiomeSinceMs = nowMs;
        }
        else if (snap.Biome != stableBiome && nowMs - pendingBiomeSinceMs >= BiomeDwellMs)
        {
            stableBiome = snap.Biome;
            AmbientEvent biomeEvt = snap.Biome switch
            {
                AmbientBiome.Snow => AmbientEvent.BiomeSnow,
                AmbientBiome.Desert => AmbientEvent.BiomeDesert,
                AmbientBiome.Jungle => AmbientEvent.BiomeJungle,
                AmbientBiome.Corruption => AmbientEvent.BiomeCorruption,
                AmbientBiome.Crimson => AmbientEvent.BiomeCrimson,
                AmbientBiome.Hallow => AmbientEvent.BiomeHallow,
                AmbientBiome.Ocean => AmbientEvent.BiomeOcean,
                AmbientBiome.GlowingMushroom => AmbientEvent.BiomeGlowingMushroom,
                AmbientBiome.Graveyard => AmbientEvent.BiomeGraveyard,
                AmbientBiome.Dungeon => AmbientEvent.BiomeDungeon,
                AmbientBiome.Temple => AmbientEvent.BiomeTemple,
                AmbientBiome.Shimmer => AmbientEvent.BiomeShimmer,
                AmbientBiome.Meteor => AmbientEvent.BiomeMeteor,
                _ => AmbientEvent.BiomeForest
            };
            // Avoid announcing "back to forest" while underground/underworld.
            if ((biomeEvt != AmbientEvent.BiomeForest || snap.Depth == AmbientDepth.Surface) &&
                TryEmit(biomeEvt, snap, nowMs, out speech))
                return true;
        }

        // 5. Player debuff, separation, self debuff, bag space, and surrounding threats
        if (snap.HasPlayer && !snap.PlayerDead)
        {
            if (!string.IsNullOrWhiteSpace(snap.PlayerDebuff))
            {
                if (playerDebuffSinceMs == 0) playerDebuffSinceMs = nowMs;
                else if (nowMs - playerDebuffSinceMs >= DebuffDwellMs &&
                         TryEmit(AmbientEvent.PlayerDebuffed, snap, nowMs, out speech))
                {
                    playerDebuffSinceMs = 0;
                    return true;
                }
            }
            else playerDebuffSinceMs = 0;

            if (snap.PlayerDistancePx <= PlayerNearRearmPx)
            {
                playerFarArmed = true;
                playerFarSinceMs = 0;
            }
            else if (playerFarArmed && snap.PlayerDistancePx >= PlayerFarDistancePx &&
                     nowMs - playerRespawnedAtMs > 10_000)
            {
                if (playerFarSinceMs == 0) playerFarSinceMs = nowMs;
                else if (nowMs - playerFarSinceMs >= PlayerFarDwellMs &&
                         TryEmit(AmbientEvent.PlayerFarAway, snap, nowMs, out speech))
                {
                    playerFarArmed = false;
                    playerFarSinceMs = 0;
                    return true;
                }
            }
        }
        else
        {
            playerDebuffSinceMs = 0;
            playerFarSinceMs = 0;
        }

        if (!string.IsNullOrWhiteSpace(snap.ActorDebuff))
        {
            if (actorDebuffSinceMs == 0) actorDebuffSinceMs = nowMs;
            else if (nowMs - actorDebuffSinceMs >= DebuffDwellMs &&
                     TryEmit(AmbientEvent.ActorDebuffed, snap, nowMs, out speech))
            {
                actorDebuffSinceMs = 0;
                return true;
            }
        }
        else actorDebuffSinceMs = 0;

        if (!snap.BossActive && snap.NearbyHostiles >= 5)
        {
            if (surroundedSinceMs == 0) surroundedSinceMs = nowMs;
            else if (nowMs - surroundedSinceMs >= SurroundedDwellMs &&
                     TryEmit(AmbientEvent.SurroundedByHostiles, snap, nowMs, out speech))
            {
                surroundedSinceMs = 0;
                return true;
            }
        }
        else surroundedSinceMs = 0;

        if (snap.HasInventoryInfo)
        {
            if (snap.FreeInventorySlots >= 6) inventoryFullArmed = true;
            else if (inventoryFullArmed && snap.FreeInventorySlots <= 2 &&
                     TryEmit(AmbientEvent.InventoryAlmostFull, snap, nowMs, out speech))
            {
                inventoryFullArmed = false;
                return true;
            }
        }

        // 6. Sustained darkness
        if (snap.InDarkness && snap.NearbyHostiles == 0)
        {
            if (darknessSinceMs == 0) darknessSinceMs = nowMs;
            else if (nowMs - darknessSinceMs >= DarknessDwellMs &&
                     TryEmit(AmbientEvent.TooDark, snap, nowMs, out speech))
            {
                darknessSinceMs = 0;
                return true;
            }
        }
        else
        {
            darknessSinceMs = 0;
        }

        // 6. Peaceful idle companionship
        if (snap.PeacefulIdle && snap.NearbyHostiles == 0 && !snap.BossActive)
        {
            if (idleSinceMs == 0) idleSinceMs = nowMs;
            else if (nowMs - idleSinceMs >= IdleDwellMs &&
                     TryEmit(AmbientEvent.IdleCompanion, snap, nowMs, out speech))
            {
                idleSinceMs = nowMs;
                return true;
            }
        }
        else
        {
            idleSinceMs = 0;
        }

        return false;
    }

    public bool TryTriggerMilestone(AmbientEvent evt, in AmbientSnapshot snap, long nowMs, out AmbientSpeech speech)
    {
        speech = default;
        if (evt == AmbientEvent.BossDefeated)
            lastBossKilledAtMs = nowMs;
        if (snap.Dead) return false;
        return TryEmit(evt, snap, nowMs, out speech);
    }

    public string BuildContextSummary(in AmbientSnapshot snap)
    {
        var sb = new StringBuilder(192);
        sb.Append(snap.DayTime ? "白天" : "夜晚");
        if (snap.Depth == AmbientDepth.Surface)
        {
            if (snap.Thunderstorm) sb.Append("、雷暴");
            else if (snap.Raining) sb.Append("、下雨");
            if (snap.Sandstorm) sb.Append("、沙尘暴");
            else if (snap.Windy) sb.Append("、大风");
            if (snap.LanternNight) sb.Append("、灯笼夜");
        }

        if (snap.BloodMoon) sb.Append("、血月");
        if (snap.Eclipse) sb.Append("、日食");
        if (snap.PumpkinMoon) sb.Append("、南瓜月");
        if (snap.FrostMoon) sb.Append("、霜月");
        if (snap.SlimeRain) sb.Append("、史莱姆雨");
        if (snap.InvasionType == 1) sb.Append("、哥布林军队入侵");
        else if (snap.InvasionType == 2) sb.Append("、雪人军团");
        else if (snap.InvasionType == 3) sb.Append("、海盗入侵");
        else if (snap.InvasionType == 4) sb.Append("、火星暴乱");
        else if (snap.InvasionType > 0) sb.Append("、入侵事件进行中");
        if (snap.OldOnesArmy) sb.Append("、旧日军团");
        if (snap.LunarPillarsActive) sb.Append("、天界柱事件");
        if (snap.PartyActive) sb.Append("、派对");
        if (snap.BossActive)
            sb.Append($"、正在遭遇{(string.IsNullOrWhiteSpace(snap.BossName) ? "Boss" : snap.BossName)}");
        if (snap.Hardmode) sb.Append("（困难模式）");

        sb.Append($"；位置：{AmbientDialogue.DepthName(snap.Depth)}/{AmbientDialogue.BiomeName(snap.Biome)}");
        if (snap.Dead) sb.Append("；我已死亡等待重生");
        else sb.Append($"；我生命 {snap.Life}/{snap.MaxLife}，魔力 {snap.Mana}/{snap.MaxMana}");
        if (!string.IsNullOrWhiteSpace(snap.ActorDebuff) && !snap.Dead) sb.Append($"（{snap.ActorDebuff}）");
        if (snap.HasInventoryInfo) sb.Append($"，背包空余 {snap.FreeInventorySlots} 格");
        if (snap.InDarkness && !snap.Dead) sb.Append("，周围较黑");
        if (snap.NearbyHostiles > 0) sb.Append($"，附近有 {snap.NearbyHostiles} 个敌怪");

        if (snap.HasPlayer)
        {
            if (snap.PlayerDead) sb.Append("；玩家已死亡等待重生");
            else
            {
                int tiles = Math.Max(0, (int)Math.Round(snap.PlayerDistancePx / 16f));
                sb.Append($"；玩家生命 {snap.PlayerLife}/{snap.PlayerMaxLife}，距我约 {tiles} 格");
                if (!string.IsNullOrWhiteSpace(snap.PlayerDebuff)) sb.Append($"（{snap.PlayerDebuff}）");
            }
        }
        if (!string.IsNullOrWhiteSpace(snap.NearbyHighlights))
            sb.Append($"；附近可见：{snap.NearbyHighlights}");
        if (snap.AnglerQuestAvailable && !string.IsNullOrWhiteSpace(snap.AnglerQuestName))
            sb.Append($"；今日渔夫任务鱼：{snap.AnglerQuestName}");
        if (!string.IsNullOrWhiteSpace(snap.Activity)) sb.Append($"；当前状态：{snap.Activity}");
        if (recentLines.Count > 0)
            sb.Append($"；刚才说过：「{string.Join("」「", recentLines)}」");
        return sb.ToString();
    }

    private bool TryEmit(AmbientEvent evt, in AmbientSnapshot snap, long nowMs, out AmbientSpeech speech)
    {
        speech = default;
        IReadOnlyList<string> pool = AmbientDialogue.LinesFor(evt);
        if (pool.Count == 0) return false;

        bool alert = IsAlert(evt);
        long globalCooldown = alert ? GlobalAlertCooldownMs : GlobalAmbientCooldownMs;
        long lastGlobal = alert ? lastAlertAtMs : Math.Max(lastAmbientAtMs, lastAlertAtMs);
        if (nowMs - lastGlobal < globalCooldown) return false;

        long eventCooldown = CooldownFor(evt);
        if (lastEventAt.TryGetValue(evt, out long prevAt) && nowMs - prevAt < eventCooldown)
            return false;

        string template = PickLine(evt, pool, snap.LogisticsMode);
        string text = AmbientDialogue.FormatLine(template, snap);
        lastEventAt[evt] = nowMs;
        if (alert) lastAlertAtMs = nowMs;
        else lastAmbientAtMs = nowMs;

        recentLines.Enqueue(text);
        while (recentLines.Count > 2) recentLines.Dequeue();

        speech = new AmbientSpeech(
            evt,
            alert ? SpeechChannel.Alert : SpeechChannel.Ambient,
            text,
            MirrorToChat: alert,
            ShowBubble: true);
        return true;
    }

    private string PickLine(AmbientEvent evt, IReadOnlyList<string> pool, bool logisticsMode)
    {
        if (pool.Count == 1) return pool[0];
        if (!recentLineIndices.TryGetValue(evt, out var history))
        {
            history = new Queue<int>();
            recentLineIndices[evt] = history;
        }
        bool Allowed(int idx) => !logisticsMode || !IsAggressiveCombatLine(pool[idx]);
        int allowedCount = 0;
        for (int i = 0; i < pool.Count; i++)
            if (Allowed(i)) allowedCount++;
        bool enforceFilter = logisticsMode && allowedCount > 0;

        int maxRemember = Math.Min(Math.Max(1, (enforceFilter ? allowedCount : pool.Count) - 1), Math.Max(4, pool.Count / 2));
        int chosen = -1;
        for (int attempt = 0; attempt < 24; attempt++)
        {
            int candidate = rng.Next(pool.Count);
            if ((!enforceFilter || Allowed(candidate)) && !history.Contains(candidate))
            {
                chosen = candidate;
                break;
            }
        }
        if (chosen < 0)
        {
            for (int i = 0; i < pool.Count; i++)
                if ((!enforceFilter || Allowed(i)) && !history.Contains(i)) { chosen = i; break; }
        }
        if (chosen < 0)
        {
            for (int i = 0; i < pool.Count; i++)
                if (!enforceFilter || Allowed(i)) { chosen = i; break; }
        }
        if (chosen < 0) chosen = 0;
        history.Enqueue(chosen);
        while (history.Count > maxRemember) history.Dequeue();
        return pool[chosen];
    }

    private static bool IsAggressiveCombatLine(string line) =>
        line.Contains("抄家伙", StringComparison.Ordinal) ||
        line.Contains("跟它们拼了", StringComparison.Ordinal) ||
        line.Contains("稳着清", StringComparison.Ordinal) ||
        line.Contains("挑一根顺手的先拆", StringComparison.Ordinal) ||
        line.Contains("左右轮流拦着点", StringComparison.Ordinal) ||
        line.Contains("顺手打下来", StringComparison.Ordinal) ||
        line.Contains("去刷点", StringComparison.Ordinal) ||
        line.Contains("手里武器捏紧", StringComparison.Ordinal) ||
        line.Contains("全力输出", StringComparison.Ordinal) ||
        line.Contains("持续输出", StringComparison.Ordinal) ||
        line.Contains("准备开清", StringComparison.Ordinal) ||
        line.Contains("咱们顶上去", StringComparison.Ordinal) ||
        line.Contains("把场子找回来", StringComparison.Ordinal);

    private static bool IsLowHealth(in AmbientSnapshot snap) =>
        snap.MaxLife > 0 && snap.Life > 0 && snap.Life * 4 <= snap.MaxLife;

    private static bool IsPlayerLowHealth(in AmbientSnapshot snap) =>
        snap.HasPlayer && !snap.PlayerDead && snap.PlayerMaxLife > 0 && snap.PlayerLife > 0 &&
        snap.PlayerLife * 4 <= snap.PlayerMaxLife;

    private static string? DetectEndedMajorEvent(in AmbientSnapshot old, in AmbientSnapshot snap)
    {
        if (old.BloodMoon && !snap.BloodMoon) return "血月";
        if (old.Eclipse && !snap.Eclipse) return "日食";
        if (old.PumpkinMoon && !snap.PumpkinMoon) return "南瓜月";
        if (old.FrostMoon && !snap.FrostMoon) return "霜月";
        if (old.SlimeRain && !snap.SlimeRain) return "史莱姆雨";
        if (old.OldOnesArmy && !snap.OldOnesArmy) return "旧日军团";
        // Do not emit "things calmed down" when Lunar Pillars end: Moon Lord countdown starts immediately.
        if (old.InvasionType > 0 && snap.InvasionType == 0)
            return old.InvasionType switch
            {
                1 => "哥布林入侵",
                2 => "雪人军团",
                3 => "海盗入侵",
                4 => "火星暴乱",
                _ => "入侵事件"
            };
        return null;
    }

    private static bool IsAlert(AmbientEvent evt) => evt is
        AmbientEvent.LowHealth or
        AmbientEvent.PlayerLowHealth or
        AmbientEvent.PlayerDied or
        AmbientEvent.PlayerDrowning or
        AmbientEvent.ActorDrowning or
        AmbientEvent.BossAppeared or
        AmbientEvent.BloodMoon or
        AmbientEvent.SolarEclipse or
        AmbientEvent.SlimeRain or
        AmbientEvent.PumpkinMoon or
        AmbientEvent.FrostMoon or
        AmbientEvent.GoblinArmy or
        AmbientEvent.PirateInvasion or
        AmbientEvent.MartianMadness or
        AmbientEvent.InvasionOther or
        AmbientEvent.OldOnesArmy or
        AmbientEvent.LunarPillars or
        AmbientEvent.HardmodeUnlocked;

    private static long CooldownFor(AmbientEvent evt) => evt switch
    {
        AmbientEvent.LowHealth or AmbientEvent.PlayerLowHealth => LowHealthCooldownMs,
        AmbientEvent.PlayerDied or AmbientEvent.PlayerRespawned => 15_000,
        AmbientEvent.PlayerDrowning or AmbientEvent.ActorDrowning => 20_000,
        AmbientEvent.PlayerDebuffed or AmbientEvent.ActorDebuffed => 75_000,
        AmbientEvent.PlayerFarAway => 180_000,
        AmbientEvent.InventoryAlmostFull => 300_000,
        AmbientEvent.SurroundedByHostiles => 90_000,
        AmbientEvent.FoundLifeCrystal or AmbientEvent.FoundBoundNpc or
            AmbientEvent.FoundTravelingMerchant or AmbientEvent.FoundRareCreature or
            AmbientEvent.FoundTreasureChest => 35_000,
        AmbientEvent.BossAppeared => 25_000,
        AmbientEvent.BossDefeated => 45_000,
        AmbientEvent.BossEscaped => 45_000,
        AmbientEvent.Respawned => 15_000,
        AmbientEvent.HouseBuilt or AmbientEvent.WarehouseSorted or AmbientEvent.CraftingDone or
            AmbientEvent.FishingRareCatch => 30_000,
        AmbientEvent.EventEnded => 45_000,
        AmbientEvent.BirthdayParty or AmbientEvent.AnglerQuestRefreshed => WeatherTimeCooldownMs,
        AmbientEvent.RecoveredHealth => 60_000,
        AmbientEvent.TooDark => DarkCooldownMs,
        AmbientEvent.IdleCompanion => IdleCooldownMs,
        AmbientEvent.Dawn or AmbientEvent.Nightfall or AmbientEvent.RainStart or
            AmbientEvent.Thunderstorm or AmbientEvent.Sandstorm or
            AmbientEvent.WindyDay or AmbientEvent.LanternNight => WeatherTimeCooldownMs,
        AmbientEvent.BloodMoon or AmbientEvent.SolarEclipse or AmbientEvent.SlimeRain or
            AmbientEvent.PumpkinMoon or AmbientEvent.FrostMoon or
            AmbientEvent.GoblinArmy or AmbientEvent.PirateInvasion or
            AmbientEvent.MartianMadness or AmbientEvent.InvasionOther or
            AmbientEvent.OldOnesArmy or AmbientEvent.LunarPillars or
            AmbientEvent.HardmodeUnlocked => WeatherTimeCooldownMs,
        _ => BiomeCooldownMs
    };
}
