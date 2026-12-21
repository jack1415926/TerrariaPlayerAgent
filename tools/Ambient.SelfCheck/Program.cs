using System;
using System.Collections.Generic;
using TerrariaPlayerAgent.Common;

namespace TerrariaPlayerAgent.AmbientSelfCheck;

// Deterministic offline self-check for Common/AmbientDialogue.cs. No game, no network, no packages.
internal static class Program
{
    private static int checks, failures;

    private static int Main()
    {
        AllPoolsRichUniqueAndAccurate();
        BaselineDoesNotSpamRoutineEvents();
        BaselineEmitsUrgentBossOrLowHealth();
        AlertsPreemptAmbientCooldown();
        WeatherOnlyFiresWhenSkyVisible();
        BossDefeatVsBossEscapeDistinguished();
        BiomeRequiresDwellAndCooldown();
        LowHealthHysteresisAndRecovery();
        RespawnAndMilestoneTriggers();
        DarknessAndIdleDwell();
        LinePickerAvoidsConsecutiveRepeats();
        ContextSummaryIncludesWorldAndRecentLines();

        Console.WriteLine(failures == 0
            ? $"AMBIENT SELF-CHECK OK ({checks} checks)"
            : $"AMBIENT SELF-CHECK FAILED ({failures}/{checks})");
        return failures == 0 ? 0 : 1;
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

    private static void AllPoolsRichUniqueAndAccurate()
    {
        var globalSeen = new HashSet<string>(StringComparer.Ordinal);
        int totalLines = 0;
        string[] forbiddenTerms = ["眼球", "滚石", "火枪手", "丢黑球", "气球史莱姆", "孢子怪"];
        foreach (AmbientEvent evt in Enum.GetValues<AmbientEvent>())
        {
            if (evt == AmbientEvent.None) continue;
            IReadOnlyList<string> lines = AmbientDialogue.LinesFor(evt);
            Check($"pool rich (>=6 lines) for {evt} (got {lines.Count})", lines.Count >= 6);
            totalLines += lines.Count;
            foreach (string line in lines)
            {
                Check($"non-empty line in {evt}", !string.IsNullOrWhiteSpace(line));
                Check($"globally unique line in {evt}: {line}", globalSeen.Add(line));
                Check($"concise length (<=46) in {evt}: {line}", line.Length <= 46);
                foreach (string bad in forbiddenTerms)
                    Check($"no '{bad}' in {evt}", !line.Contains(bad, StringComparison.Ordinal));
            }
        }
        Check($"total handcrafted lines >= 300 (got {totalLines})", totalLines >= 300);
    }

    private static void BaselineDoesNotSpamRoutineEvents()
    {
        var engine = new AmbientReactionEngine(seed: 1);
        Check("baseline forest/day stays quiet", !engine.Evaluate(Base(), 1000, out _));
        Check("unchanged state stays quiet", !engine.Evaluate(Base(), 50_000, out _));
    }

    private static void BaselineEmitsUrgentBossOrLowHealth()
    {
        var bossEngine = new AmbientReactionEngine(seed: 2);
        Check("baseline active boss emits alert", bossEngine.Evaluate(Base(boss: true, bossName: "克苏鲁之眼"), 1000, out var speech));
        Check("boss speech is Alert", speech.Channel == SpeechChannel.Alert && speech.MirrorToChat && speech.ShowBubble);
        Check("boss name formatted", speech.Text.Contains("克苏鲁之眼", StringComparison.Ordinal));

        var hpEngine = new AmbientReactionEngine(seed: 3);
        Check("baseline low hp emits alert", hpEngine.Evaluate(Base(life: 20, maxLife: 100), 1000, out var hpSpeech));
        Check("low hp formatted", hpSpeech.Channel == SpeechChannel.Alert && hpSpeech.Text.Contains("20/100", StringComparison.Ordinal));
    }

    private static void AlertsPreemptAmbientCooldown()
    {
        var engine = new AmbientReactionEngine(seed: 4);
        long t = 10_000;
        engine.Evaluate(Base(day: true), t, out _);
        t += 1_000;
        Check("nightfall triggers ambient", engine.Evaluate(Base(day: false), t, out var night));
        Check("nightfall is bubble-only ambient", night.Channel == SpeechChannel.Ambient && !night.MirrorToChat && night.ShowBubble);

        t += 7_000;
        Check("blood moon preempts ambient cooldown", engine.Evaluate(Base(day: false, bloodMoon: true), t, out var bm));
        Check("blood moon is alert mirrored to chat", bm.Channel == SpeechChannel.Alert && bm.MirrorToChat);

        t += 2_000;
        Check("immediate second alert rate-limited", !engine.Evaluate(Base(day: false, bloodMoon: true, boss: true, bossName: "克苏鲁之眼"), t, out _));
    }

    private static void WeatherOnlyFiresWhenSkyVisible()
    {
        var engine = new AmbientReactionEngine(seed: 11);
        long t = 10_000;
        engine.Evaluate(Base(day: true, rain: false, depth: AmbientDepth.Underground), t, out _);
        Check("rain underground does not fire", !engine.Evaluate(Base(day: true, rain: true, depth: AmbientDepth.Underground), t + 1000, out _));
        Check("nightfall underground does not fire", !engine.Evaluate(Base(day: false, rain: true, depth: AmbientDepth.Underground), t + 2000, out _));

        var surfaceEngine = new AmbientReactionEngine(seed: 12);
        surfaceEngine.Evaluate(Base(day: true, rain: false, depth: AmbientDepth.Surface), t, out _);
        Check("rain on surface fires", surfaceEngine.Evaluate(Base(day: true, rain: true, depth: AmbientDepth.Surface), t + 1000, out var rainSpeech));
        Check("rain event matched", rainSpeech.Event == AmbientEvent.RainStart);
    }

    private static void BossDefeatVsBossEscapeDistinguished()
    {
        // Case 1: Boss disappears without OnKill -> BossEscaped (never false BossDefeated!)
        var escapedEngine = new AmbientReactionEngine(seed: 13);
        long t = 10_000;
        escapedEngine.Evaluate(Base(boss: true, bossName: "克苏鲁之眼"), t, out _);
        t += 30_000;
        Check("despawn triggers BossEscaped", escapedEngine.Evaluate(Base(boss: false), t, out var escaped));
        Check("despawn is BossEscaped not BossDefeated", escaped.Event == AmbientEvent.BossEscaped);

        // Case 2: Confirmed OnKill milestone -> BossDefeated, followed by !BossActive stays silent
        var killEngine = new AmbientReactionEngine(seed: 14);
        t = 10_000;
        killEngine.Evaluate(Base(boss: true, bossName: "克苏鲁之眼"), t, out _);
        t += 30_000;
        Check("confirmed kill triggers BossDefeated", killEngine.TryTriggerMilestone(AmbientEvent.BossDefeated, Base(boss: false), t, out var killed));
        Check("confirmed kill event", killed.Event == AmbientEvent.BossDefeated);
        Check("subsequent BossActive=false does not trigger BossEscaped", !killEngine.Evaluate(Base(boss: false), t + 100, out _));
    }

    private static void BiomeRequiresDwellAndCooldown()
    {
        var engine = new AmbientReactionEngine(seed: 5);
        long t = 100_000;
        engine.Evaluate(Base(biome: AmbientBiome.Forest), t, out _);

        Check("instant border hop does not trigger", !engine.Evaluate(Base(biome: AmbientBiome.Snow), t + 500, out _));
        Check("border hop <2.5s does not trigger", !engine.Evaluate(Base(biome: AmbientBiome.Snow), t + 2000, out _));
        Check("retreat to forest resets dwell", !engine.Evaluate(Base(biome: AmbientBiome.Forest), t + 2200, out _));

        Check("enter snow starts dwell", !engine.Evaluate(Base(biome: AmbientBiome.Snow), t + 3000, out _));
        Check("sustained snow triggers", engine.Evaluate(Base(biome: AmbientBiome.Snow), t + 5600, out var snow));
        Check("snow event matched", snow.Event == AmbientEvent.BiomeSnow);

        t += 40_000;
        engine.Evaluate(Base(biome: AmbientBiome.Forest), t, out _);
        engine.Evaluate(Base(biome: AmbientBiome.Forest), t + 3000, out _);
        t += 30_000;
        engine.Evaluate(Base(biome: AmbientBiome.Snow), t, out _);
        Check("re-enter snow within cooldown blocked", !engine.Evaluate(Base(biome: AmbientBiome.Snow), t + 3000, out _));
    }

    private static void LowHealthHysteresisAndRecovery()
    {
        var engine = new AmbientReactionEngine(seed: 6);
        long t = 50_000;
        engine.Evaluate(Base(life: 100, maxLife: 100), t, out _);

        t += 1_000;
        Check("drop to 25% triggers low hp", engine.Evaluate(Base(life: 25, maxLife: 100), t, out var low));
        Check("low hp event", low.Event == AmbientEvent.LowHealth);

        t += 30_000;
        Check("staying at 40% stays disarmed", !engine.Evaluate(Base(life: 40, maxLife: 100), t, out _));

        t += 30_000;
        Check("recover above 50% triggers recovery", engine.Evaluate(Base(life: 70, maxLife: 100), t, out var rec));
        Check("recovery event", rec.Event == AmbientEvent.RecoveredHealth);

        t += 15_000;
        Check("dropping again re-fires low hp", engine.Evaluate(Base(life: 20, maxLife: 100), t, out var low2));
        Check("second low hp event", low2.Event == AmbientEvent.LowHealth);
    }

    private static void RespawnAndMilestoneTriggers()
    {
        var engine = new AmbientReactionEngine(seed: 7);
        long t = 50_000;
        engine.Evaluate(Base(dead: true), t, out _);
        Check("dead does not trigger house milestone", !engine.TryTriggerMilestone(AmbientEvent.HouseBuilt, Base(dead: true), t + 1000, out _));

        t += 5_000;
        Check("respawn edge triggers", engine.Evaluate(Base(dead: false), t, out var respawn));
        Check("respawn event", respawn.Event == AmbientEvent.Respawned);

        t += 35_000;
        Check("house built milestone triggers", engine.TryTriggerMilestone(AmbientEvent.HouseBuilt, Base(), t, out var house));
        Check("house event", house.Event == AmbientEvent.HouseBuilt);
    }

    private static void DarknessAndIdleDwell()
    {
        var engine = new AmbientReactionEngine(seed: 8);
        long t = 100_000;
        engine.Evaluate(Base(dark: false), t, out _);
        Check("darkness start waits", !engine.Evaluate(Base(dark: true), t + 1000, out _));
        Check("darkness 5s still waits", !engine.Evaluate(Base(dark: true), t + 6000, out _));
        Check("darkness 8s triggers", engine.Evaluate(Base(dark: true), t + 9500, out var dark));
        Check("dark event", dark.Event == AmbientEvent.TooDark);

        t += 40_000;
        engine.Evaluate(Base(idle: true), t, out _);
        Check("idle <90s waits", !engine.Evaluate(Base(idle: true), t + 60_000, out _));
        Check("idle >=90s triggers", engine.Evaluate(Base(idle: true), t + 91_000, out var idle));
        Check("idle event", idle.Event == AmbientEvent.IdleCompanion);
    }

    private static void LinePickerAvoidsConsecutiveRepeats()
    {
        var engine = new AmbientReactionEngine(seed: 9);
        long t = 10_000;
        engine.Evaluate(Base(), t, out _);
        var window = new Queue<string>();
        for (int i = 0; i < 10; i++)
        {
            t += 200_000;
            Check($"milestone #{i}", engine.TryTriggerMilestone(AmbientEvent.HouseBuilt, Base(), t, out var s));
            Check($"no repeat inside 4-item window #{i}", !window.Contains(s.Text));
            window.Enqueue(s.Text);
            if (window.Count > 4) window.Dequeue();
        }
    }

    private static void ContextSummaryIncludesWorldAndRecentLines()
    {
        var engine = new AmbientReactionEngine(seed: 10);
        var snap = Base(day: false, rain: true, biome: AmbientBiome.Corruption, depth: AmbientDepth.Surface,
            life: 65, maxLife: 100, hostiles: 2, activity: "正在挖矿");
        engine.Evaluate(Base(day: true, depth: AmbientDepth.Surface), 10_000, out _);
        engine.Evaluate(snap, 20_000, out var emitted);
        string summary = engine.BuildContextSummary(snap);
        Check("summary has night+rain on surface", summary.Contains("夜晚", StringComparison.Ordinal) && summary.Contains("下雨", StringComparison.Ordinal));
        Check("summary has biome+depth", summary.Contains("地表/腐化之地", StringComparison.Ordinal));
        Check("summary has vitals+hostiles", summary.Contains("65/100", StringComparison.Ordinal) && summary.Contains("2 个敌怪", StringComparison.Ordinal));
        Check("summary includes recent spoken line", summary.Contains(emitted.Text, StringComparison.Ordinal));

        string undergroundSummary = engine.BuildContextSummary(Base(day: false, rain: true, biome: AmbientBiome.Dungeon, depth: AmbientDepth.Underground));
        Check("underground summary omits surface rain", !undergroundSummary.Contains("下雨", StringComparison.Ordinal));
        Check("underground summary has dungeon", undergroundSummary.Contains("地下洞穴/地牢", StringComparison.Ordinal));
    }

    private static void Check(string name, bool condition)
    {
        checks++;
        if (condition) return;
        failures++;
        Console.Error.WriteLine($"FAIL: {name}");
    }
}
