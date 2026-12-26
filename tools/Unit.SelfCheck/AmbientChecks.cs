using System;
using System.Collections.Generic;
using TerrariaPlayerAgent.Common;

namespace TerrariaPlayerAgent.UnitSelfCheck;

internal static class AmbientChecks
{
    public static void Run(CheckRunner r)
    {
        AllPoolsRichUniqueAndAccurate(r);
        BaselineDoesNotSpamRoutineEvents(r);
        BaselineEmitsUrgentBossOrLowHealth(r);
        AlertsPreemptAmbientCooldown(r);
        WeatherOnlyFiresWhenSkyVisible(r);
        BossDefeatVsBossEscapeDistinguished(r);
        BiomeRequiresDwellAndCooldown(r);
        LowHealthHysteresisAndRecovery(r);
        RespawnAndMilestoneTriggers(r);
        DarknessAndIdleDwell(r);
        PlayerCareReactionsAndGracePeriods(r);
        SelfStateAndInventoryHysteresis(r);
        DiscoveriesAndLogisticsMilestones(r);
        LinePickerAvoidsConsecutiveRepeats(r);
        ContextSummaryIncludesWorldAndRecentLines(r);
        ExtendedEventsAnglerAndWorldQueries(r);
    }

    private static AmbientSnapshot Base(
        bool day = true, bool rain = false, bool bloodMoon = false, bool boss = false, string bossName = "",
        AmbientBiome biome = AmbientBiome.Forest, AmbientDepth depth = AmbientDepth.Surface,
        int life = 100, int maxLife = 100, bool dead = false, bool dark = false, bool idle = false,
        int hostiles = 0, string activity = "跟随中") =>
        new()
        {
            DayTime = day, Raining = rain, BloodMoon = bloodMoon, BossActive = boss, BossName = bossName,
            Biome = biome, Depth = depth, Life = life, MaxLife = maxLife, Mana = 20, MaxMana = 20,
            Dead = dead, InDarkness = dark, PeacefulIdle = idle, NearbyHostiles = hostiles, Activity = activity
        };

    private static void AllPoolsRichUniqueAndAccurate(CheckRunner r)
    {
        var globalSeen = new HashSet<string>(StringComparer.Ordinal);
        int totalLines = 0;
        string[] forbiddenTerms = ["眼球", "滚石", "火枪手", "丢黑球", "气球史莱姆", "孢子怪"];
        var thinPools = new List<string>();
        var emptyLines = new List<string>();
        var duplicateLines = new List<string>();
        var longLines = new List<string>();
        var forbiddenHits = new List<string>();

        foreach (AmbientEvent evt in Enum.GetValues<AmbientEvent>())
        {
            if (evt == AmbientEvent.None) continue;
            IReadOnlyList<string> lines = AmbientDialogue.LinesFor(evt);
            if (lines.Count < 6) thinPools.Add($"{evt}({lines.Count})");
            totalLines += lines.Count;
            foreach (string line in lines)
            {
                if (string.IsNullOrWhiteSpace(line)) emptyLines.Add(evt.ToString());
                if (!globalSeen.Add(line)) duplicateLines.Add($"{evt}:{line}");
                if (line.Length > 46) longLines.Add($"{evt}({line.Length}):{line}");
                foreach (string bad in forbiddenTerms)
                    if (line.Contains(bad, StringComparison.Ordinal))
                        forbiddenHits.Add($"{evt}:'{bad}' in {line}");
            }
        }

        r.Check($"all pools rich (>=6 lines) [{string.Join(", ", thinPools)}]", thinPools.Count == 0);
        r.Check($"all lines non-empty [{string.Join(", ", emptyLines)}]", emptyLines.Count == 0);
        r.Check($"all lines globally unique [{string.Join(", ", duplicateLines)}]", duplicateLines.Count == 0);
        r.Check($"all lines concise (<=46 chars) [{string.Join(", ", longLines)}]", longLines.Count == 0);
        r.Check($"no forbidden terms across all pools [{string.Join(", ", forbiddenHits)}]", forbiddenHits.Count == 0);
        r.Check($"total handcrafted lines >= 430 (got {totalLines})", totalLines >= 430);
    }

    private static void BaselineDoesNotSpamRoutineEvents(CheckRunner r)
    {
        var engine = new AmbientReactionEngine(seed: 1);
        r.Check("baseline forest/day stays quiet", !engine.Evaluate(Base(), 1000, out _));
        r.Check("unchanged state stays quiet", !engine.Evaluate(Base(), 50_000, out _));
    }

    private static void BaselineEmitsUrgentBossOrLowHealth(CheckRunner r)
    {
        var bossEngine = new AmbientReactionEngine(seed: 2);
        r.Check("baseline active boss emits alert", bossEngine.Evaluate(Base(boss: true, bossName: "克苏鲁之眼"), 1000, out var speech));
        r.Check("boss speech is Alert", speech.Channel == SpeechChannel.Alert && speech.MirrorToChat && speech.ShowBubble);
        r.Check("boss name formatted", speech.Text.Contains("克苏鲁之眼", StringComparison.Ordinal));

        var hpEngine = new AmbientReactionEngine(seed: 3);
        r.Check("baseline low hp emits alert", hpEngine.Evaluate(Base(life: 20, maxLife: 100), 1000, out var hpSpeech));
        r.Check("low hp formatted", hpSpeech.Channel == SpeechChannel.Alert && hpSpeech.Text.Contains("20/100", StringComparison.Ordinal));
    }

    private static void AlertsPreemptAmbientCooldown(CheckRunner r)
    {
        var engine = new AmbientReactionEngine(seed: 4);
        long t = 10_000;
        engine.Evaluate(Base(day: true), t, out _);
        t += 1_000;
        r.Check("nightfall triggers ambient", engine.Evaluate(Base(day: false), t, out var night));
        r.Check("nightfall is bubble-only ambient", night.Channel == SpeechChannel.Ambient && !night.MirrorToChat && night.ShowBubble);

        t += 7_000;
        r.Check("blood moon preempts ambient cooldown", engine.Evaluate(Base(day: false, bloodMoon: true), t, out var bm));
        r.Check("blood moon is alert mirrored to chat", bm.Channel == SpeechChannel.Alert && bm.MirrorToChat);

        t += 2_000;
        r.Check("immediate second alert rate-limited", !engine.Evaluate(Base(day: false, bloodMoon: true, boss: true, bossName: "克苏鲁之眼"), t, out _));
    }

    private static void WeatherOnlyFiresWhenSkyVisible(CheckRunner r)
    {
        var engine = new AmbientReactionEngine(seed: 11);
        long t = 10_000;
        engine.Evaluate(Base(day: true, rain: false, depth: AmbientDepth.Underground), t, out _);
        r.Check("rain underground does not fire", !engine.Evaluate(Base(day: true, rain: true, depth: AmbientDepth.Underground), t + 1000, out _));
        r.Check("nightfall underground does not fire", !engine.Evaluate(Base(day: false, rain: true, depth: AmbientDepth.Underground), t + 2000, out _));

        var surfaceEngine = new AmbientReactionEngine(seed: 12);
        surfaceEngine.Evaluate(Base(day: true, rain: false, depth: AmbientDepth.Surface), t, out _);
        r.Check("rain on surface fires", surfaceEngine.Evaluate(Base(day: true, rain: true, depth: AmbientDepth.Surface), t + 1000, out var rainSpeech));
        r.Check("rain event matched", rainSpeech.Event == AmbientEvent.RainStart);
    }

    private static void BossDefeatVsBossEscapeDistinguished(CheckRunner r)
    {
        var escapedEngine = new AmbientReactionEngine(seed: 13);
        long t = 10_000;
        escapedEngine.Evaluate(Base(boss: true, bossName: "克苏鲁之眼"), t, out _);
        t += 30_000;
        r.Check("despawn triggers BossEscaped", escapedEngine.Evaluate(Base(boss: false), t, out var escaped));
        r.Check("despawn is BossEscaped not BossDefeated", escaped.Event == AmbientEvent.BossEscaped);

        var killEngine = new AmbientReactionEngine(seed: 14);
        t = 10_000;
        killEngine.Evaluate(Base(boss: true, bossName: "克苏鲁之眼"), t, out _);
        t += 30_000;
        r.Check("confirmed kill triggers BossDefeated", killEngine.TryTriggerMilestone(AmbientEvent.BossDefeated, Base(boss: false), t, out var killed));
        r.Check("confirmed kill event", killed.Event == AmbientEvent.BossDefeated);
        r.Check("subsequent BossActive=false does not trigger BossEscaped", !killEngine.Evaluate(Base(boss: false), t + 100, out _));
    }

    private static void BiomeRequiresDwellAndCooldown(CheckRunner r)
    {
        var engine = new AmbientReactionEngine(seed: 5);
        long t = 100_000;
        engine.Evaluate(Base(biome: AmbientBiome.Forest), t, out _);

        r.Check("instant border hop does not trigger", !engine.Evaluate(Base(biome: AmbientBiome.Snow), t + 500, out _));
        r.Check("border hop <2.5s does not trigger", !engine.Evaluate(Base(biome: AmbientBiome.Snow), t + 2000, out _));
        r.Check("retreat to forest resets dwell", !engine.Evaluate(Base(biome: AmbientBiome.Forest), t + 2200, out _));

        r.Check("enter snow starts dwell", !engine.Evaluate(Base(biome: AmbientBiome.Snow), t + 3000, out _));
        r.Check("sustained snow triggers", engine.Evaluate(Base(biome: AmbientBiome.Snow), t + 5600, out var snow));
        r.Check("snow event matched", snow.Event == AmbientEvent.BiomeSnow);

        t += 40_000;
        engine.Evaluate(Base(biome: AmbientBiome.Forest), t, out _);
        engine.Evaluate(Base(biome: AmbientBiome.Forest), t + 3000, out _);
        t += 30_000;
        engine.Evaluate(Base(biome: AmbientBiome.Snow), t, out _);
        r.Check("re-enter snow within cooldown blocked", !engine.Evaluate(Base(biome: AmbientBiome.Snow), t + 3000, out _));
    }

    private static void LowHealthHysteresisAndRecovery(CheckRunner r)
    {
        var engine = new AmbientReactionEngine(seed: 6);
        long t = 50_000;
        engine.Evaluate(Base(life: 100, maxLife: 100), t, out _);

        t += 1_000;
        r.Check("drop to 25% triggers low hp", engine.Evaluate(Base(life: 25, maxLife: 100), t, out var low));
        r.Check("low hp event", low.Event == AmbientEvent.LowHealth);

        t += 30_000;
        r.Check("staying at 40% stays disarmed", !engine.Evaluate(Base(life: 40, maxLife: 100), t, out _));

        t += 30_000;
        r.Check("recover above 50% triggers recovery", engine.Evaluate(Base(life: 70, maxLife: 100), t, out var rec));
        r.Check("recovery event", rec.Event == AmbientEvent.RecoveredHealth);

        t += 15_000;
        r.Check("dropping again re-fires low hp", engine.Evaluate(Base(life: 20, maxLife: 100), t, out var low2));
        r.Check("second low hp event", low2.Event == AmbientEvent.LowHealth);
    }

    private static void RespawnAndMilestoneTriggers(CheckRunner r)
    {
        var engine = new AmbientReactionEngine(seed: 7);
        long t = 50_000;
        engine.Evaluate(Base(dead: true), t, out _);
        r.Check("dead does not trigger house milestone", !engine.TryTriggerMilestone(AmbientEvent.HouseBuilt, Base(dead: true), t + 1000, out _));

        t += 5_000;
        r.Check("respawn edge triggers", engine.Evaluate(Base(dead: false), t, out var respawn));
        r.Check("respawn event", respawn.Event == AmbientEvent.Respawned);

        t += 35_000;
        r.Check("house built milestone triggers", engine.TryTriggerMilestone(AmbientEvent.HouseBuilt, Base(), t, out var house));
        r.Check("house event", house.Event == AmbientEvent.HouseBuilt);
    }

    private static void DarknessAndIdleDwell(CheckRunner r)
    {
        var engine = new AmbientReactionEngine(seed: 8);
        long t = 100_000;
        engine.Evaluate(Base(dark: false), t, out _);
        r.Check("darkness start waits", !engine.Evaluate(Base(dark: true), t + 1000, out _));
        r.Check("darkness 5s still waits", !engine.Evaluate(Base(dark: true), t + 6000, out _));
        r.Check("darkness 8s triggers", engine.Evaluate(Base(dark: true), t + 9500, out var dark));
        r.Check("dark event", dark.Event == AmbientEvent.TooDark);

        t += 40_000;
        engine.Evaluate(Base(idle: true), t, out _);
        r.Check("idle <90s waits", !engine.Evaluate(Base(idle: true), t + 60_000, out _));
        r.Check("idle >=90s triggers", engine.Evaluate(Base(idle: true), t + 91_000, out var idle));
        r.Check("idle event", idle.Event == AmbientEvent.IdleCompanion);
    }

    private static void PlayerCareReactionsAndGracePeriods(CheckRunner r)
    {
        var engine = new AmbientReactionEngine(seed: 20);
        long t = 100_000;
        engine.Evaluate(Base() with { HasPlayer = true, PlayerLife = 100, PlayerMaxLife = 100, PlayerDistancePx = 100f }, t, out _);

        t += 1_000;
        r.Check("player low hp alerts", engine.Evaluate(Base() with { HasPlayer = true, PlayerLife = 24, PlayerMaxLife = 100 }, t, out var pLow));
        r.Check("player low hp event+format", pLow.Event == AmbientEvent.PlayerLowHealth && pLow.Channel == SpeechChannel.Alert && pLow.Text.Contains("24/100", StringComparison.Ordinal));

        t += 8_000;
        r.Check("player death alerts", engine.Evaluate(Base() with { HasPlayer = true, PlayerDead = true, PlayerLife = 0, PlayerMaxLife = 100 }, t, out var pDead));
        r.Check("player died event", pDead.Event == AmbientEvent.PlayerDied && pDead.Channel == SpeechChannel.Alert);

        t += 25_000;
        r.Check("player respawned fires", engine.Evaluate(Base() with { HasPlayer = true, PlayerDead = false, PlayerLife = 100, PlayerMaxLife = 100, PlayerDistancePx = 2000f }, t, out var pResp));
        r.Check("player respawned event", pResp.Event == AmbientEvent.PlayerRespawned);
        r.Check("far away suppressed right after respawn", !engine.Evaluate(Base() with { HasPlayer = true, PlayerLife = 100, PlayerMaxLife = 100, PlayerDistancePx = 2000f }, t + 7_000, out _));

        t += 30_000;
        engine.Evaluate(Base() with { HasPlayer = true, PlayerLife = 100, PlayerMaxLife = 100, PlayerDistancePx = 1500f }, t, out _);
        r.Check("far away fires after dwell", engine.Evaluate(Base() with { HasPlayer = true, PlayerLife = 100, PlayerMaxLife = 100, PlayerDistancePx = 1500f }, t + 6_500, out var pFar));
        r.Check("far away event", pFar.Event == AmbientEvent.PlayerFarAway);

        t += 8_000;
        r.Check("player drowning alerts", engine.Evaluate(Base() with { HasPlayer = true, PlayerLife = 100, PlayerMaxLife = 100, PlayerDrowning = true }, t, out var pDrown));
        r.Check("player drowning event", pDrown.Event == AmbientEvent.PlayerDrowning && pDrown.Channel == SpeechChannel.Alert);

        t += 30_000;
        r.Check("debuff start waits", !engine.Evaluate(Base() with { HasPlayer = true, PlayerLife = 100, PlayerMaxLife = 100, PlayerDebuff = "中毒" }, t, out _));
        r.Check("debuff fires after dwell", engine.Evaluate(Base() with { HasPlayer = true, PlayerLife = 100, PlayerMaxLife = 100, PlayerDebuff = "中毒" }, t + 3_000, out var pDeb));
        r.Check("debuff event+name", pDeb.Event == AmbientEvent.PlayerDebuffed && pDeb.Text.Contains("中毒", StringComparison.Ordinal));
    }

    private static void SelfStateAndInventoryHysteresis(CheckRunner r)
    {
        var engine = new AmbientReactionEngine(seed: 21);
        long t = 100_000;
        engine.Evaluate(Base() with { HasInventoryInfo = true, FreeInventorySlots = 15 }, t, out _);

        t += 1_000;
        r.Check("inventory <=2 triggers", engine.Evaluate(Base() with { HasInventoryInfo = true, FreeInventorySlots = 2 }, t, out var bag));
        r.Check("inventory event+count", bag.Event == AmbientEvent.InventoryAlmostFull && bag.Text.Contains("2", StringComparison.Ordinal));

        t += 400_000;
        r.Check("inventory disarmed at 4 slots", !engine.Evaluate(Base() with { HasInventoryInfo = true, FreeInventorySlots = 4 }, t, out _));
        engine.Evaluate(Base() with { HasInventoryInfo = true, FreeInventorySlots = 8 }, t + 1_000, out _);
        r.Check("inventory re-triggers at 1 slot", engine.Evaluate(Base() with { HasInventoryInfo = true, FreeInventorySlots = 1 }, t + 2_000, out var bag2));
        r.Check("inventory second trigger", bag2.Event == AmbientEvent.InventoryAlmostFull);

        t += 10_000;
        r.Check("actor drowning alerts", engine.Evaluate(Base() with { ActorDrowning = true }, t, out var drown));
        r.Check("actor drowning event", drown.Event == AmbientEvent.ActorDrowning && drown.Channel == SpeechChannel.Alert);

        t += 30_000;
        engine.Evaluate(Base(hostiles: 5), t, out _);
        r.Check("surrounded fires after 2s dwell", engine.Evaluate(Base(hostiles: 6), t + 2_500, out var surr));
        r.Check("surrounded event", surr.Event == AmbientEvent.SurroundedByHostiles);
    }

    private static void DiscoveriesAndLogisticsMilestones(CheckRunner r)
    {
        var engine = new AmbientReactionEngine(seed: 22);
        long t = 100_000;
        engine.Evaluate(Base(), t, out _);

        t += 25_000;
        r.Check("life crystal discovery", engine.TryTriggerMilestone(AmbientEvent.FoundLifeCrystal, Base() with { DiscoveryLabel = "生命水晶" }, t, out var lc));
        r.Check("life crystal formatted", lc.Event == AmbientEvent.FoundLifeCrystal && lc.Text.Contains("生命水晶", StringComparison.Ordinal));

        t += 25_000;
        r.Check("bound npc discovery", engine.TryTriggerMilestone(AmbientEvent.FoundBoundNpc, Base() with { DiscoveryLabel = "被绑住的哥布林工匠" }, t, out var npc));
        r.Check("bound npc formatted", npc.Event == AmbientEvent.FoundBoundNpc && npc.Text.Contains("哥布林工匠", StringComparison.Ordinal));

        t += 25_000;
        r.Check("warehouse sorted milestone", engine.TryTriggerMilestone(AmbientEvent.WarehouseSorted, Base(), t, out var wh));
        r.Check("warehouse event", wh.Event == AmbientEvent.WarehouseSorted);

        t += 25_000;
        r.Check("crafting done milestone", engine.TryTriggerMilestone(AmbientEvent.CraftingDone, Base(), t, out var cr));
        r.Check("crafting event", cr.Event == AmbientEvent.CraftingDone);
    }

    private static void LinePickerAvoidsConsecutiveRepeats(CheckRunner r)
    {
        var engine = new AmbientReactionEngine(seed: 9);
        long t = 10_000;
        engine.Evaluate(Base(), t, out _);
        var window = new Queue<string>();
        for (int i = 0; i < 10; i++)
        {
            t += 200_000;
            r.Check($"milestone #{i}", engine.TryTriggerMilestone(AmbientEvent.HouseBuilt, Base(), t, out var s));
            r.Check($"no repeat inside 4-item window #{i}", !window.Contains(s.Text));
            window.Enqueue(s.Text);
            if (window.Count > 4) window.Dequeue();
        }
    }

    private static void ContextSummaryIncludesWorldAndRecentLines(CheckRunner r)
    {
        var engine = new AmbientReactionEngine(seed: 10);
        var snap = Base(day: false, rain: true, biome: AmbientBiome.Corruption, depth: AmbientDepth.Surface,
            life: 65, maxLife: 100, hostiles: 2, activity: "正在挖矿") with
        {
            HasInventoryInfo = true,
            FreeInventorySlots = 3,
            HasPlayer = true,
            PlayerLife = 40,
            PlayerMaxLife = 100,
            PlayerDistancePx = 160f,
            NearbyHighlights = "生命水晶、旅商"
        };
        engine.Evaluate(Base(day: true, depth: AmbientDepth.Surface), 10_000, out _);
        engine.Evaluate(snap, 20_000, out var emitted);
        string summary = engine.BuildContextSummary(snap);
        r.Check("summary has night+rain on surface", summary.Contains("夜晚", StringComparison.Ordinal) && summary.Contains("下雨", StringComparison.Ordinal));
        r.Check("summary has biome+depth", summary.Contains("地表/腐化之地", StringComparison.Ordinal));
        r.Check("summary has vitals+hostiles", summary.Contains("65/100", StringComparison.Ordinal) && summary.Contains("2 个敌怪", StringComparison.Ordinal));
        r.Check("summary has bag+player+highlights", summary.Contains("背包空余 3 格", StringComparison.Ordinal) &&
            summary.Contains("玩家生命 40/100", StringComparison.Ordinal) && summary.Contains("生命水晶、旅商", StringComparison.Ordinal));
        r.Check("summary includes recent spoken line", summary.Contains(emitted.Text, StringComparison.Ordinal));

        string undergroundSummary = engine.BuildContextSummary(Base(day: false, rain: true, biome: AmbientBiome.Dungeon, depth: AmbientDepth.Underground));
        r.Check("underground summary omits surface rain", !undergroundSummary.Contains("下雨", StringComparison.Ordinal));
        r.Check("underground summary has dungeon", undergroundSummary.Contains("地下洞穴/地牢", StringComparison.Ordinal));
    }

    private static void ExtendedEventsAnglerAndWorldQueries(CheckRunner r)
    {
        var engine = new AmbientReactionEngine(seed: 31);
        long t = 10_000;
        var baseline = Base() with { AnglerQuestAvailable = true, AnglerQuestName = "蝙蝠鱼" };
        r.Check("baseline with existing angler quest stays quiet", !engine.Evaluate(baseline, t, out _));

        // Hardmode unlocked alert
        t += 10_000;
        r.Check("hardmode unlocked alerts", engine.Evaluate(baseline with { Hardmode = true }, t, out var hm));
        r.Check("hardmode event+alert", hm.Event == AmbientEvent.HardmodeUnlocked && hm.Channel == SpeechChannel.Alert);

        // Old One's Army start & end
        t += 10_000;
        r.Check("old ones army alerts", engine.Evaluate(baseline with { Hardmode = true, OldOnesArmy = true }, t, out var ooa));
        r.Check("ooa event", ooa.Event == AmbientEvent.OldOnesArmy && ooa.Channel == SpeechChannel.Alert);

        t += 30_000;
        r.Check("ooa end emits EventEnded", engine.Evaluate(baseline with { Hardmode = true, OldOnesArmy = false }, t, out var ooaEnd));
        r.Check("ooa end formatted", ooaEnd.Event == AmbientEvent.EventEnded && ooaEnd.Text.Contains("旧日军团", StringComparison.Ordinal));

        // Lunar pillars start & end
        t += 30_000;
        r.Check("lunar pillars alerts", engine.Evaluate(baseline with { Hardmode = true, LunarPillarsActive = true }, t, out var pillars));
        r.Check("lunar pillars event", pillars.Event == AmbientEvent.LunarPillars && pillars.Channel == SpeechChannel.Alert);

        t += 30_000;
        r.Check("lunar pillars end does NOT emit relaxing EventEnded", !engine.Evaluate(baseline with { Hardmode = true, LunarPillarsActive = false }, t, out _));

        // Logistics mode never emits aggressive combat lines on BloodMoon / OldOnesArmy / LunarPillars
        var logEngine = new AmbientReactionEngine(seed: 32);
        logEngine.Evaluate(Base() with { LogisticsMode = true }, 10_000, out _);
        for (int i = 0; i < 12; i++)
        {
            long ts = 100_000 + i * 200_000L;
            logEngine.Evaluate(Base() with { LogisticsMode = true, BloodMoon = false }, ts, out _);
            if (logEngine.Evaluate(Base() with { LogisticsMode = true, BloodMoon = true }, ts + 1000, out var lbm))
            {
                r.Check($"logistics bloodmoon line #{i} non-aggressive",
                    !lbm.Text.Contains("抄家伙", StringComparison.Ordinal) && !lbm.Text.Contains("跟它们拼了", StringComparison.Ordinal));
            }
        }

        // Party start
        t += 30_000;
        r.Check("birthday party ambient", engine.Evaluate(baseline with { Hardmode = true, PartyActive = true }, t, out var party));
        r.Check("party event+ambient", party.Event == AmbientEvent.BirthdayParty && party.Channel == SpeechChannel.Ambient);

        // Angler quest refresh (quest name changes)
        t += 30_000;
        r.Check("angler quest refresh emits", engine.Evaluate(baseline with { Hardmode = true, PartyActive = true, AnglerQuestName = "泥鱼" }, t, out var quest));
        r.Check("angler quest formatted", quest.Event == AmbientEvent.AnglerQuestRefreshed && quest.Text.Contains("泥鱼", StringComparison.Ordinal));

        // Fishing rare catch milestone
        t += 30_000;
        r.Check("fishing rare catch milestone", engine.TryTriggerMilestone(AmbientEvent.FishingRareCatch, baseline with { CatchLabel = "金匣" }, t, out var catchSpeech));
        r.Check("fishing rare catch formatted", catchSpeech.Event == AmbientEvent.FishingRareCatch && catchSpeech.Text.Contains("金匣", StringComparison.Ordinal));

        // Context summary includes new world states & angler quest
        string richSummary = engine.BuildContextSummary(baseline with
        {
            Hardmode = true,
            PartyActive = true,
            OldOnesArmy = true,
            LunarPillarsActive = true,
            AnglerQuestAvailable = true,
            AnglerQuestName = "泥鱼"
        });
        r.Check("rich summary includes hardmode/party/ooa/pillars/angler",
            richSummary.Contains("困难模式", StringComparison.Ordinal) &&
            richSummary.Contains("派对", StringComparison.Ordinal) &&
            richSummary.Contains("旧日军团", StringComparison.Ordinal) &&
            richSummary.Contains("天界柱事件", StringComparison.Ordinal) &&
            richSummary.Contains("泥鱼", StringComparison.Ordinal));

        // CompanionWorldQuery classification & non-hijack
        r.Check("world query: time", CompanionWorldQuery.Classify("现在几点了？") == WorldSituationQueryKind.Time);
        r.Check("world query: weather", CompanionWorldQuery.Classify("外面下雨了吗？") == WorldSituationQueryKind.Weather);
        r.Check("world query: events", CompanionWorldQuery.Classify("哥布林打到多少了？") == WorldSituationQueryKind.Events);
        r.Check("world query: pillars", CompanionWorldQuery.Classify("四柱还剩几个") == WorldSituationQueryKind.Events);
        r.Check("world query: location", CompanionWorldQuery.Classify("我们在什么群系？") == WorldSituationQueryKind.Location);
        r.Check("world query: nearby", CompanionWorldQuery.Classify("附近有什么发现") == WorldSituationQueryKind.Nearby);
        r.Check("world query: nearby uppercase NPC", CompanionWorldQuery.Classify("附近有被困NPC？") == WorldSituationQueryKind.Nearby);
        r.Check("summary includes frost legion (InvasionType==2)", engine.BuildContextSummary(Base() with { InvasionType = 2 }).Contains("雪人军团", StringComparison.Ordinal));
        r.Check("world query no hijack chests", CompanionWorldQuery.Classify("附近有什么宝箱") == WorldSituationQueryKind.None);
        r.Check("world query no hijack npcs", CompanionWorldQuery.Classify("附近有哪些npc") == WorldSituationQueryKind.None);
        r.Check("world query no hijack action", CompanionWorldQuery.Classify("打开木匣") == WorldSituationQueryKind.None);

        var worldSnap = new WorldSituationSnapshot
        {
            Ambient = Base(day: true, rain: true, biome: AmbientBiome.Jungle, depth: AmbientDepth.Surface, hostiles: 3) with
            {
                InvasionType = 1,
                Hardmode = true,
                LunarPillarsActive = true,
                NearbyHighlights = "生命水晶"
            },
            GameTime = 21600, // 04:30 + 6h = 10:30
            InvasionProgress = 45,
            InvasionProgressMax = 100,
            RemainingPillars = 2,
            PillarNames = "日耀柱、星旋柱",
            TileX = 123,
            TileY = 456,
            FriendlyNpcCount = 2
        };
        string timeReply = CompanionWorldQuery.Format(WorldSituationQueryKind.Time, worldSnap);
        string weatherReply = CompanionWorldQuery.Format(WorldSituationQueryKind.Weather, worldSnap);
        string eventsReply = CompanionWorldQuery.Format(WorldSituationQueryKind.Events, worldSnap);
        string locReply = CompanionWorldQuery.Format(WorldSituationQueryKind.Location, worldSnap);
        string nearReply = CompanionWorldQuery.Format(WorldSituationQueryKind.Nearby, worldSnap);
        r.Check("time format has 10:30", timeReply.Contains("白天 10:30", StringComparison.Ordinal));
        r.Check("weather format has rain bonus", weatherReply.Contains("下雨", StringComparison.Ordinal) && weatherReply.Contains("渔力加成", StringComparison.Ordinal));
        r.Check("events format has goblin % and pillars", eventsReply.Contains("45%", StringComparison.Ordinal) && eventsReply.Contains("日耀柱、星旋柱", StringComparison.Ordinal) && eventsReply.Contains("困难模式", StringComparison.Ordinal));
        r.Check("location format has biome+coords", locReply.Contains("丛林", StringComparison.Ordinal) && locReply.Contains("(123, 456)", StringComparison.Ordinal));
        r.Check("nearby format has highlights+npcs", nearReply.Contains("生命水晶", StringComparison.Ordinal) && nearReply.Contains("2 位", StringComparison.Ordinal));
    }
}
