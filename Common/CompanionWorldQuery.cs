using System;
using System.Collections.Generic;

namespace TerrariaPlayerAgent.Common;

public enum WorldSituationQueryKind : byte
{
    None = 0,
    Time,
    Weather,
    Events,
    Location,
    Nearby
}

public readonly struct WorldSituationSnapshot
{
    public AmbientSnapshot Ambient { get; init; }
    public double GameTime { get; init; }
    public int InvasionProgress { get; init; }
    public int InvasionProgressMax { get; init; }
    public int RemainingPillars { get; init; }
    public string PillarNames { get; init; }
    public int TileX { get; init; }
    public int TileY { get; init; }
    public int FriendlyNpcCount { get; init; }
}

// Pure-C# offline situational query matcher and formatter for time, weather, world events, location, and visible discoveries.
public static class CompanionWorldQuery
{
    public static WorldSituationQueryKind Classify(string normalized)
    {
        string t = normalized.Trim().ToLowerInvariant().TrimEnd('?', '？', '!', '！', '。', '吗', '么', '呢', '呀', '啊');
        if (t.Length == 0) return WorldSituationQueryKind.None;

        if (t is "现在几点" or "现在几点了" or "几点了" or "现在什么时间" or "什么时间" or "现在是白天还是晚上" or "白天还是晚上" or
            "天快黑了" or "快天黑了" or "还有多久天黑" or "离天黑还有多久" or "天快亮了" or "快天亮了" or
            "还有多久天亮" or "离天亮还有多久" or "查看时间" or "时间")
            return WorldSituationQueryKind.Time;

        if (t is "现在什么天气" or "什么天气" or "天气怎么样" or "查看天气" or "天气" or
            "外面下雨了" or "在下雨" or "下雨了" or "起沙尘暴了" or "刮大风了" or "大风天" or "今晚是灯笼夜" or "灯笼夜")
            return WorldSituationQueryKind.Weather;

        if (t is "现在有什么事件" or "当前事件" or "世界事件" or "事件状态" or "现在有事件" or
            "入侵进度" or "入侵打到多少了" or "哥布林打到多少了" or "海盗打到多少了" or "火星打到多少了" or
            "血月了" or "现在是血月" or "日食了" or "现在是日食" or "史莱姆雨" or "南瓜月" or "霜月" or
            "派对开始了" or "今天有派对" or "旧日军团" or "四柱还剩几个" or "天界柱进度" or
            "现在是困难模式" or "肉后了" or "进肉后了" or "打完肉山了" or "世界进度")
            return WorldSituationQueryKind.Events;

        if (t is "我们在哪" or "现在在哪" or "你在哪" or "你在哪里" or "我们在哪里" or
            "我们在什么群系" or "现在在什么群系" or "这是什么群系" or "什么群系" or "什么环境" or
            "现在在什么深度" or "当前位置" or "所在位置" or "这里是什么地方")
            return WorldSituationQueryKind.Location;

        if (t is "附近有什么发现" or "附近有什么" or "周围有什么" or "附近有生命水晶" or "附近有水晶" or
            "附近有旅商" or "旅商来了" or "附近有稀有怪" or "附近有被困npc" or "附近有被困的npc" or
            "看看周围" or "观察周围")
            return WorldSituationQueryKind.Nearby;

        return WorldSituationQueryKind.None;
    }

    public static string Format(WorldSituationQueryKind kind, in WorldSituationSnapshot data)
    {
        AmbientSnapshot a = data.Ambient;
        return kind switch
        {
            WorldSituationQueryKind.Time => FormatTime(a.DayTime, data.GameTime),
            WorldSituationQueryKind.Weather => FormatWeather(a),
            WorldSituationQueryKind.Events => FormatEvents(data),
            WorldSituationQueryKind.Location => FormatLocation(data),
            WorldSituationQueryKind.Nearby => FormatNearby(data),
            _ => ""
        };
    }

    private static string FormatTime(bool dayTime, double gameTime)
    {
        double clamped = Math.Max(0, gameTime);
        // Terraria: day starts 04:30 (54000 ticks = 15h); night starts 19:30 (32400 ticks = 9h).
        double totalHours = dayTime ? 4.5 + clamped / 3600.0 : 19.5 + clamped / 3600.0;
        if (totalHours >= 24.0) totalHours -= 24.0;
        int hour = (int)Math.Floor(totalHours) % 24;
        int minute = (int)Math.Floor((totalHours - Math.Floor(totalHours)) * 60.0) % 60;
        double remainingTicks = Math.Max(0, (dayTime ? 54000.0 : 32400.0) - clamped);
        int realMinutes = (int)Math.Round(remainingTicks / 3600.0);
        string phase = dayTime ? "白天" : "夜晚";
        string next = dayTime ? "天黑" : "天亮";
        string remain = realMinutes <= 0 ? $"不到 1 分钟就要{next}" : $"距离{next}约 {realMinutes} 分钟";
        return $"[TPA] 当前时间：{phase} {hour:00}:{minute:00}（{remain}）。";
    }

    private static string FormatWeather(in AmbientSnapshot a)
    {
        var tags = new List<string>(4);
        if (a.Thunderstorm) tags.Add("雷暴");
        else if (a.Raining) tags.Add("下雨");
        if (a.Sandstorm) tags.Add("沙尘暴");
        else if (a.Windy) tags.Add("大风天");
        if (a.SlimeRain) tags.Add("史莱姆雨");
        if (a.LanternNight) tags.Add("灯笼夜（幸运加成）");

        string weather = tags.Count == 0 ? (a.DayTime ? "晴朗白天" : "平静夜晚") : string.Join("、", tags);
        string extra = a.Raining || a.Thunderstorm ? "（雨天钓鱼有渔力加成）" : "";
        string depthNote = a.Depth is AmbientDepth.Underground or AmbientDepth.Underworld
            ? $"；当前位于{AmbientDialogue.DepthName(a.Depth)}，实际体感以地表天气为准"
            : "";
        return $"[TPA] 当前天气：{weather}{extra}{depthNote}。";
    }

    private static string FormatEvents(in WorldSituationSnapshot data)
    {
        AmbientSnapshot a = data.Ambient;
        var active = new List<string>(6);
        if (a.BossActive)
            active.Add($"Boss 战（{(string.IsNullOrWhiteSpace(a.BossName) ? "Boss" : a.BossName)}）");
        if (a.BloodMoon) active.Add("血月");
        if (a.Eclipse) active.Add("日食");
        if (a.PumpkinMoon) active.Add("南瓜月");
        if (a.FrostMoon) active.Add("霜月");
        if (a.SlimeRain) active.Add("史莱姆雨");
        if (a.InvasionType > 0)
        {
            string name = a.InvasionType switch
            {
                1 => "哥布林军队入侵",
                2 => "雪人军团",
                3 => "海盗入侵",
                4 => "火星暴乱",
                _ => "入侵事件"
            };
            if (data.InvasionProgressMax > 0)
            {
                int pct = Math.Clamp((int)Math.Round(100.0 * data.InvasionProgress / data.InvasionProgressMax), 0, 100);
                active.Add($"{name}（进度 {pct}%）");
            }
            else
            {
                active.Add(name);
            }
        }
        if (a.OldOnesArmy) active.Add("旧日军团");
        if (a.LunarPillarsActive)
        {
            string detail = !string.IsNullOrWhiteSpace(data.PillarNames)
                ? $"剩余 {data.RemainingPillars} 座：{data.PillarNames}"
                : $"剩余 {Math.Max(1, data.RemainingPillars)} 座";
            active.Add($"天界柱事件（{detail}）");
        }
        if (a.PartyActive) active.Add("派对");
        if (a.LanternNight) active.Add("灯笼夜");

        string mode = a.Hardmode ? "困难模式（肉后）" : "困难模式前（肉前）";
        if (active.Count == 0)
            return $"[TPA] 当前没有正在进行的大型世界事件（世界阶段：{mode}，{(a.DayTime ? "白天" : "夜晚")}）。";
        return $"[TPA] 当前进行中的事件：{string.Join("、", active)}（世界阶段：{mode}）。";
    }

    private static string FormatLocation(in WorldSituationSnapshot data)
    {
        AmbientSnapshot a = data.Ambient;
        string dark = a.InDarkness ? "，周围偏暗" : "";
        string threat = a.NearbyHostiles > 0 ? $"，附近有 {a.NearbyHostiles} 个敌怪" : "";
        return $"[TPA] 当前位置：{AmbientDialogue.DepthName(a.Depth)} / {AmbientDialogue.BiomeName(a.Biome)}，图格坐标 ({data.TileX}, {data.TileY}){dark}{threat}。";
    }

    private static string FormatNearby(in WorldSituationSnapshot data)
    {
        AmbientSnapshot a = data.Ambient;
        string highlights = string.IsNullOrWhiteSpace(a.NearbyHighlights) ? "暂无特别亮点" : a.NearbyHighlights;
        string npcs = data.FriendlyNpcCount > 0 ? $"附近可见友好 NPC {data.FriendlyNpcCount} 位" : "附近暂无可见友好 NPC";
        string hostiles = a.NearbyHostiles > 0 ? $"，附近敌怪 {a.NearbyHostiles} 个" : "，附近暂无敌怪";
        return $"[TPA] 视野内发现：{highlights}；{npcs}{hostiles}。";
    }
}
