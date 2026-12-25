using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace TerrariaPlayerAgent.Common;

internal enum EngineeringKind
{
    HorizontalTunnel,
    FlatPassage,
    VerticalShaft,
    Hellevator,
    MinecartTrack,
    CleanupTempFacilities
}

internal sealed record EngineeringSpec(
    EngineeringKind Kind,
    (int X, int Y)? Start = null,
    (int X, int Y)? End = null,
    (int X, int Y, int Width, int Height)? Area = null,
    int Direction = 0,
    int Length = 0,
    int Width = 3,
    int Height = 3,
    int Depth = 0,
    string MaterialPreference = "",
    bool AllowDig = true,
    bool AllowTempFacilities = true,
    bool CleanupTempAfter = false,
    bool AllowCraft = false,
    string SourceChestName = "",
    bool UseMagicStorage = false,
    bool AllowRisk = false);

// Pure C# engineering request parser, grade validator, and segmented path planner (zero game dependency).
internal static class EngineeringPolicy
{
    private static readonly Regex LengthMatch = new(
        $@"(?:延伸|长|长度|挖|修|铺)\s*(?<n>{WoodCollectionPolicy.QuantityPattern})\s*格");
    private static readonly Regex WidthMatch = new(
        $@"(?:(?<n>{WoodCollectionPolicy.QuantityPattern})\s*格宽|宽\s*(?<n2>{WoodCollectionPolicy.QuantityPattern})\s*格?)");
    private static readonly Regex HeightMatch = new(
        $@"(?:(?<n>{WoodCollectionPolicy.QuantityPattern})\s*格高|高\s*(?<n2>{WoodCollectionPolicy.QuantityPattern})\s*格?)");
    private static readonly Regex DepthMatch = new(
        $@"(?:深\s*(?<n>{WoodCollectionPolicy.QuantityPattern})\s*格?|向下(?:挖|打)?\s*(?<n2>{WoodCollectionPolicy.QuantityPattern})\s*格)");

    internal static EngineeringSpec? TryParse(string raw, string normalized)
    {
        if (raw.Contains('?') || raw.Contains('？')) return null;

        if (raw == "engineer" || raw.StartsWith("engineer ", StringComparison.OrdinalIgnoreCase))
            return ParseStructured(raw);

        // Extract optional authorization clauses (comma-separated, reusing 13th-batch conventions)
        string[] clauses = normalized.Split(['，', ','], StringSplitOptions.TrimEntries);
        string main = clauses[0];
        bool allowCraft = false;
        bool useMagicStorage = false;
        string sourceChest = "";
        bool allowTemp = true;
        bool cleanupAfter = false;
        bool allowRisk = false;
        bool allowDig = true;

        foreach (string clause in clauses)
        {
            if (clause.Contains("允许制作")) allowCraft = true;
            if (clause.Contains("魔法存储取料")) useMagicStorage = true;
            if (clause.StartsWith("取料 ", StringComparison.Ordinal) && clause.Length > 3)
                sourceChest = clause[3..].Trim();
            if (clause.Contains("不要临时设施") || clause.Contains("禁用临时设施") || clause.Contains("不搭脚手架"))
                allowTemp = false;
            if (clause.Contains("回收临时") || clause.Contains("拆除临时") || clause.Contains("完工清理"))
                cleanupAfter = true;
            if (clause.Contains("允许风险") || clause.Contains("允许岩浆"))
                allowRisk = true;
            if (clause.Contains("不挖") || clause.Contains("仅铺设"))
                allowDig = false;
        }

        // Cleanup temporary facilities only
        if ((main.Contains("临时设施") || main.Contains("临时平台") || main.Contains("临时脚手架") || main.Contains("脚手架") || main.Contains("临时绳索")) &&
            (main.Contains("回收") || main.Contains("拆除") || main.Contains("清理") || main.Contains("收掉")))
        {
            return new EngineeringSpec(EngineeringKind.CleanupTempFacilities);
        }

        // Hellevator ("地狱直通车")
        if (main.Contains("地狱直通车") || main.Contains("直通地狱"))
        {
            int width = ParseNamedDim(main, WidthMatch, 3, 2, 5);
            return new EngineeringSpec(EngineeringKind.Hellevator, Width: width, Depth: 0,
                AllowDig: true, AllowTempFacilities: allowTemp, CleanupTempAfter: cleanupAfter,
                AllowCraft: allowCraft, SourceChestName: sourceChest, UseMagicStorage: useMagicStorage, AllowRisk: allowRisk);
        }

        // Minecart track ("矿车轨道" / "轨道线路" / "用轨道连接")
        if ((main.Contains("轨道") || main.Contains("矿车轨") || main.Contains("铁轨")) &&
            (main.Contains("铺") || main.Contains("修") || main.Contains("连") || main.Contains("建") || main.Contains("架")))
        {
            int dir = main.Contains("向左") || main.Contains("往左") ? -1 : main.Contains("向右") || main.Contains("往右") ? 1 : 0;
            int length = ParseLength(main, 0);
            string mat = main.Contains("加速轨道") ? "加速轨道" : main.Contains("压力板轨道") ? "压力板轨道" : "矿车轨道";
            return new EngineeringSpec(EngineeringKind.MinecartTrack, Direction: dir, Length: length,
                MaterialPreference: mat, AllowDig: allowDig, AllowTempFacilities: allowTemp, CleanupTempAfter: cleanupAfter,
                AllowCraft: allowCraft, SourceChestName: sourceChest, UseMagicStorage: useMagicStorage, AllowRisk: allowRisk);
        }

        // Vertical shaft ("竖井" / "垂直通道" / "竖直通道")
        if (main.Contains("竖井") || main.Contains("垂直通道") || main.Contains("竖直通道") || main.Contains("垂直竖井"))
        {
            int width = ParseNamedDim(main, WidthMatch, 3, 2, 5);
            int depth = ParseNamedDim(main, DepthMatch, 0, 0, 2000);
            return new EngineeringSpec(EngineeringKind.VerticalShaft, Width: width, Depth: depth,
                AllowDig: true, AllowTempFacilities: allowTemp, CleanupTempAfter: cleanupAfter,
                AllowCraft: allowCraft, SourceChestName: sourceChest, UseMagicStorage: useMagicStorage, AllowRisk: allowRisk);
        }

        // Flat passage ("平整通道")
        if (main.Contains("平整通道") || (main.Contains("修") && main.Contains("平整") && main.Contains("通道")))
        {
            int dir = main.Contains("向左") || main.Contains("往左") ? -1 : main.Contains("向右") || main.Contains("往右") ? 1 : 0;
            int length = ParseLength(main, 0);
            int height = ParseNamedDim(main, HeightMatch, 3, 3, 6);
            return new EngineeringSpec(EngineeringKind.FlatPassage, Direction: dir, Length: length, Height: height,
                AllowDig: true, AllowTempFacilities: allowTemp, CleanupTempAfter: cleanupAfter,
                AllowCraft: allowCraft, SourceChestName: sourceChest, UseMagicStorage: useMagicStorage, AllowRisk: allowRisk);
        }

        // Horizontal tunnel / passage ("挖一条...通道/隧道" / "把这两个标记之间打通")
        if (main.Contains("隧道") || main.Contains("打通") ||
            (main.Contains("通道") && (main.Contains("挖") || main.Contains("修") || main.Contains("开") || main.Contains("打"))))
        {
            int dir = main.Contains("向左") || main.Contains("往左") ? -1 : main.Contains("向右") || main.Contains("往右") ? 1 : 0;
            int length = ParseLength(main, 0);
            int height = ParseNamedDim(main, HeightMatch, 3, 3, 6);
            return new EngineeringSpec(EngineeringKind.HorizontalTunnel, Direction: dir, Length: length, Height: height,
                AllowDig: true, AllowTempFacilities: allowTemp, CleanupTempAfter: cleanupAfter,
                AllowCraft: allowCraft, SourceChestName: sourceChest, UseMagicStorage: useMagicStorage, AllowRisk: allowRisk);
        }

        return null;
    }

    private static EngineeringSpec? ParseStructured(string raw)
    {
        string[] parts = raw.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) return null;
        string op = parts[1].ToLowerInvariant();
        if (op == "cleanup") return new EngineeringSpec(EngineeringKind.CleanupTempFacilities);

        bool allowCraft = Array.Exists(parts, p => p.Equals("craft", StringComparison.OrdinalIgnoreCase));
        bool allowTemp = !Array.Exists(parts, p => p.Equals("no-temp", StringComparison.OrdinalIgnoreCase));
        bool cleanupAfter = Array.Exists(parts, p => p.Equals("cleanup", StringComparison.OrdinalIgnoreCase));
        bool allowRisk = Array.Exists(parts, p => p.Equals("allow-risk", StringComparison.OrdinalIgnoreCase));
        bool allowDig = !Array.Exists(parts, p => p.Equals("no-dig", StringComparison.OrdinalIgnoreCase));

        int dir = Array.Exists(parts, p => p.Equals("left", StringComparison.OrdinalIgnoreCase)) ? -1 :
            Array.Exists(parts, p => p.Equals("right", StringComparison.OrdinalIgnoreCase)) ? 1 : 0;

        var nums = new List<int>();
        for (int i = 2; i < parts.Length; i++)
            if (int.TryParse(parts[i], out int n)) nums.Add(n);

        switch (op)
        {
            case "tunnel":
            {
                (int X, int Y)? start = nums.Count >= 2 ? (nums[0], nums[1]) : null;
                int len = nums.Count >= 3 ? nums[2] : 20;
                int height = nums.Count >= 4 ? Math.Clamp(nums[3], 3, 6) : 3;
                return new EngineeringSpec(EngineeringKind.HorizontalTunnel, Start: start, Direction: dir == 0 ? 1 : dir,
                    Length: Math.Max(1, len), Height: height, AllowDig: allowDig, AllowTempFacilities: allowTemp,
                    CleanupTempAfter: cleanupAfter, AllowCraft: allowCraft, AllowRisk: allowRisk);
            }
            case "passage":
            {
                (int X, int Y, int W, int H)? area = nums.Count >= 4 ? (nums[0], nums[1], nums[2], nums[3]) : null;
                return new EngineeringSpec(EngineeringKind.FlatPassage, Area: area, Height: 3,
                    AllowDig: allowDig, AllowTempFacilities: allowTemp, CleanupTempAfter: cleanupAfter,
                    AllowCraft: allowCraft, AllowRisk: allowRisk);
            }
            case "connect":
            {
                (int X, int Y)? p1 = nums.Count >= 2 ? (nums[0], nums[1]) : null;
                (int X, int Y)? p2 = nums.Count >= 4 ? (nums[2], nums[3]) : null;
                int height = nums.Count >= 5 ? Math.Clamp(nums[4], 3, 6) : 3;
                return new EngineeringSpec(EngineeringKind.HorizontalTunnel, Start: p1, End: p2, Height: height,
                    AllowDig: allowDig, AllowTempFacilities: allowTemp, CleanupTempAfter: cleanupAfter,
                    AllowCraft: allowCraft, AllowRisk: allowRisk);
            }
            case "shaft":
            {
                (int X, int Y)? start = nums.Count >= 2 ? (nums[0], nums[1]) : null;
                int width = nums.Count >= 3 ? Math.Clamp(nums[2], 2, 5) : 3;
                int depth = nums.Count >= 4 ? Math.Max(0, nums[3]) : 0;
                return new EngineeringSpec(EngineeringKind.VerticalShaft, Start: start, Width: width, Depth: depth,
                    AllowDig: true, AllowTempFacilities: allowTemp, CleanupTempAfter: cleanupAfter,
                    AllowCraft: allowCraft, AllowRisk: allowRisk);
            }
            case "hellevator":
            {
                (int X, int Y)? start = nums.Count >= 2 ? (nums[0], nums[1]) : null;
                int width = nums.Count >= 3 ? Math.Clamp(nums[2], 2, 5) : 3;
                return new EngineeringSpec(EngineeringKind.Hellevator, Start: start, Width: width, Depth: 0,
                    AllowDig: true, AllowTempFacilities: allowTemp, CleanupTempAfter: cleanupAfter,
                    AllowCraft: allowCraft, AllowRisk: allowRisk);
            }
            case "track":
            {
                (int X, int Y)? p1 = nums.Count >= 2 ? (nums[0], nums[1]) : null;
                (int X, int Y)? p2 = nums.Count >= 4 ? (nums[2], nums[3]) : null;
                return new EngineeringSpec(EngineeringKind.MinecartTrack, Start: p1, End: p2, Direction: dir,
                    Length: p2 == null && nums.Count >= 3 ? nums[2] : 0,
                    AllowDig: allowDig, AllowTempFacilities: allowTemp, CleanupTempAfter: cleanupAfter,
                    AllowCraft: allowCraft, AllowRisk: allowRisk);
            }
            default:
                return null;
        }
    }

    private static int ParseLength(string text, int fallback)
    {
        Match m = LengthMatch.Match(text);
        if (!m.Success) return fallback;
        int v = WoodCollectionPolicy.ParseQuantity(m.Groups["n"].Value);
        return v > 0 ? v : fallback;
    }

    private static int ParseNamedDim(string text, Regex pattern, int fallback, int min, int max)
    {
        Match m = pattern.Match(text);
        if (!m.Success) return fallback;
        string raw = m.Groups["n"].Success ? m.Groups["n"].Value : m.Groups["n2"].Value;
        int v = WoodCollectionPolicy.ParseQuantity(raw);
        return v > 0 ? Math.Clamp(v, min, max) : fallback;
    }

    // Plans a continuous Terraria minecart track line from start to end respecting the native 1:1 (45-degree) max slope.
    internal static List<(int X, int Y)>? PlanTrackPath((int X, int Y) start, (int X, int Y) end, out string? error)
    {
        error = null;
        int dx = end.X - start.X;
        int dy = end.Y - start.Y;
        int absX = Math.Abs(dx);
        int absY = Math.Abs(dy);
        if (absX == 0 && absY == 0)
        {
            return [start];
        }
        if (absY > absX)
        {
            error = $"起点与终点的纵横高差为 {absY}:{absX}，超过泰拉瑞亚矿车轨道原生最大 1:1（45°）坡度限制";
            return null;
        }
        var path = new List<(int X, int Y)>(absX + 1);
        int stepX = Math.Sign(dx);
        int stepY = Math.Sign(dy);
        int curY = start.Y;
        // Distribute vertical slope steps evenly across horizontal run (Bresenham-like), guaranteeing |deltaY| <= 1 per column.
        int acc = 0;
        for (int i = 0; i <= absX; i++)
        {
            int x = start.X + i * stepX;
            path.Add((x, curY));
            if (i == absX) break;
            acc += absY;
            if (acc >= absX)
            {
                curY += stepY;
                acc -= absX;
            }
        }
        return path;
    }
}
