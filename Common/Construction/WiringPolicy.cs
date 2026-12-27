using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace TerrariaPlayerAgent.Common;

internal enum WireColor { None = 0, Red = 1, Blue = 2, Green = 3, Yellow = 4, Any = 5 }

internal enum CircuitInspectionStatus
{
    CompleteSafe,
    HazardFound,
    Incomplete,
    Invalidated
}

internal enum WireConnectivityStatus
{
    Connected,
    Disconnected,
    Incomplete,
    Invalidated
}

internal enum MechanismTriggerDecision
{
    AllowTrigger,
    ContinueInspection,
    RestartInspection,
    RequireConfirmation,
    DenyCombatRestriction,
    DenyIncompleteLogistics,
    DenyInvalidated
}

internal enum WiringAction
{
    Query,
    PlaceWire,
    RemoveWire,
    ConnectPoints,
    PlaceActuator,
    RemoveActuator,
    ToggleActuator,
    TriggerMechanism,
    ConnectDeviceToSwitch,
    ConnectDoorWithSwitch
}

internal enum LiquidKind { Any = 0, Water = 1, Lava = 2, Honey = 3, Shimmer = 4 }

internal enum LiquidAction
{
    Query,
    Scoop,
    Pour,
    FillArea,
    DrainArea,
    Transfer,
    OperatePump,
    BuildBasinAndFill,
    TopUpFishingPond
}

internal sealed record WiringRequest(
    WiringAction Action,
    WireColor Color = WireColor.Red,
    (int X, int Y)? Target = null,
    (int X, int Y)? SecondTarget = null,
    (int X, int Y, int Width, int Height)? Area = null,
    string DeviceHint = "",
    bool AllowTest = false,
    bool AllowHazardous = false,
    bool PlaceSwitch = false,
    bool ExplicitColor = false);

internal sealed record LiquidRequest(
    LiquidAction Action,
    LiquidKind Liquid = LiquidKind.Any,
    (int X, int Y)? Target = null,
    (int X, int Y)? SecondTarget = null,
    (int X, int Y, int Width, int Height)? Area = null,
    int TargetAmount = 0,
    bool AllowRisk = false);

// Pure C# policy & command parsing for 18C wiring, mechanisms, and native liquids (zero game dependency).
internal static class WiringPolicy
{
    private static readonly Regex CoordsPair = new(
        @"(?<x1>[0-9]{1,5})\s+(?<y1>[0-9]{1,5})\s+(?<x2>[0-9]{1,5})\s+(?<y2>[0-9]{1,5})");
    private static readonly Regex CoordsSingle = new(@"(?<x>[0-9]{1,5})\s+(?<y>[0-9]{1,5})");

    internal static string ColorName(WireColor color) => color switch
    {
        WireColor.Red => "红色电线",
        WireColor.Blue => "蓝色电线",
        WireColor.Green => "绿色电线",
        WireColor.Yellow => "黄色电线",
        WireColor.Any => "电线",
        _ => "无电线"
    };

    internal static string LiquidName(LiquidKind kind) => kind switch
    {
        LiquidKind.Water => "水",
        LiquidKind.Lava => "岩浆",
        LiquidKind.Honey => "蜂蜜",
        LiquidKind.Shimmer => "微光",
        _ => "液体"
    };

    internal static WireColor ParseColor(string text, out bool explicitColor)
    {
        explicitColor = true;
        if (text.Contains("红线") || text.Contains("红色") || text.Contains("red", StringComparison.OrdinalIgnoreCase))
            return WireColor.Red;
        if (text.Contains("蓝线") || text.Contains("蓝色") || text.Contains("blue", StringComparison.OrdinalIgnoreCase))
            return WireColor.Blue;
        if (text.Contains("绿线") || text.Contains("绿色") || text.Contains("green", StringComparison.OrdinalIgnoreCase))
            return WireColor.Green;
        if (text.Contains("黄线") || text.Contains("黄色") || text.Contains("yellow", StringComparison.OrdinalIgnoreCase))
            return WireColor.Yellow;
        explicitColor = false;
        return WireColor.Red;
    }

    internal static LiquidKind ParseLiquidKind(string text)
    {
        if (text.Contains("微光") || text.Contains("shimmer", StringComparison.OrdinalIgnoreCase)) return LiquidKind.Shimmer;
        if (text.Contains("岩浆") || text.Contains("熔岩") || text.Contains("lava", StringComparison.OrdinalIgnoreCase)) return LiquidKind.Lava;
        if (text.Contains("蜂蜜") || text.Contains("honey", StringComparison.OrdinalIgnoreCase)) return LiquidKind.Honey;
        if (text.Contains("水") || text.Contains("water", StringComparison.OrdinalIgnoreCase)) return LiquidKind.Water;
        return LiquidKind.Any;
    }

    internal static bool IsWiringQuery(string normalized) =>
        normalized is "电路状态" or "布线状态" or "查看电路" or "查看电线" or "检查电路" or "有什么布线工具" or "能布线吗";

    internal static bool IsLiquidQuery(string normalized) =>
        normalized is "液体状态" or "查看水桶" or "有什么水桶" or "液体工具" or "能装水吗" or "能抽水吗";

    // Only affirmative player instructions grant optional side effects.
    private static bool Affirmative(string text) =>
        !Regex.IsMatch(text, "不|别|勿|禁|无需|未|拒绝|取消|如果|假如|是否|能否|吗|么|[?？]");

    internal static bool AllowsTest(string text) => Affirmative(text) &&
        Regex.IsMatch(text, "测试|试一下|并触发|并打开");

    internal static bool AllowsHazard(string text) => Affirmative(text) &&
        Regex.IsMatch(text, "允许危险|授权触发|强制触发|触发陷阱|启动机关|使用传送|启动传送");

    internal static bool AllowsLiquidRisk(string text) => Affirmative(text) &&
        Regex.IsMatch(text, "允许风险|允许岩浆|允许溢出|确认风险");

    internal static WiringRequest? TryParseWiring(string raw, string normalized)
    {
        if (IsWiringQuery(normalized))
            return new WiringRequest(WiringAction.Query);

        // Structured command: wire <op> [args...]
        if (raw == "wire" || raw.StartsWith("wire ", StringComparison.OrdinalIgnoreCase))
        {
            return ParseStructuredWire(raw);
        }

        if (raw.Contains('?') || raw.Contains('？')) return null;

        WireColor color = ParseColor(normalized, out bool explicitColor);
        bool allowTest = AllowsTest(normalized);
        bool allowHazard = AllowsHazard(normalized);

        // Door + switch shortcut: "在这扇门上接一个控制开关"
        if ((normalized.Contains("门") && (normalized.Contains("接一个") || normalized.Contains("接上") || normalized.Contains("连上") || normalized.Contains("配一个")) &&
            (normalized.Contains("开关") || normalized.Contains("拉杆") || normalized.Contains("压力板"))) ||
            normalized.Contains("门接开关"))
        {
            string dev = normalized.Contains("拉杆") ? "lever" : normalized.Contains("压力板") ? "plate" : "switch";
            return new WiringRequest(WiringAction.ConnectDoorWithSwitch, color, DeviceHint: dev,
                AllowTest: allowTest, AllowHazardous: allowHazard, PlaceSwitch: true, ExplicitColor: explicitColor);
        }

        // Device to switch shortcut: "帮我把这盏灯接到开关上" / "把这扇门接到拉杆上"
        if ((normalized.Contains("接到") || normalized.Contains("连到") || normalized.Contains("连接到") || normalized.Contains("接上")) &&
            (normalized.Contains("开关") || normalized.Contains("拉杆") || normalized.Contains("压力板") || normalized.Contains("计时器")) &&
            (normalized.Contains("灯") || normalized.Contains("火把") || normalized.Contains("门") || normalized.Contains("活板门") ||
             normalized.Contains("传送") || normalized.Contains("水泵") || normalized.Contains("机关") || normalized.Contains("陷阱") ||
             normalized.Contains("吊灯") || normalized.Contains("蜡烛")))
        {
            string dev = normalized.Contains("门") ? "door" :
                normalized.Contains("传送") ? "teleporter" :
                normalized.Contains("水泵") ? "pump" :
                normalized.Contains("机关") || normalized.Contains("陷阱") ? "trap" : "light";
            return new WiringRequest(WiringAction.ConnectDeviceToSwitch, color, DeviceHint: dev,
                AllowTest: allowTest, AllowHazardous: allowHazard, ExplicitColor: explicitColor);
        }

        // Remove actuator: "拆除制动器" / "把选区里的制动器拆掉"
        if ((normalized.Contains("制动器") || normalized.Contains("致动器")) &&
            (normalized.Contains("拆") || normalized.Contains("移除") || normalized.Contains("清")))
        {
            return new WiringRequest(WiringAction.RemoveActuator, WireColor.Any);
        }

        // Toggle actuator with actuation rod: "切换制动器" / "虚化方块"
        if ((normalized.Contains("制动器") || normalized.Contains("致动器")) &&
            (normalized.Contains("切换") || normalized.Contains("虚化") || normalized.Contains("实化") || normalized.Contains("制动魔杖")))
        {
            return new WiringRequest(WiringAction.ToggleActuator, WireColor.None);
        }

        // Place actuator: "放置制动器" / "铺设制动器" / "给这片区域装上制动器"
        if ((normalized.Contains("制动器") || normalized.Contains("致动器")) &&
            (normalized.Contains("放") || normalized.Contains("铺") || normalized.Contains("装") || normalized.Contains("布")))
        {
            return new WiringRequest(WiringAction.PlaceActuator, WireColor.None);
        }

        // Remove wire: "把这段红色电线拆掉" / "拆除选区里的电线" / "拆掉蓝线"
        if ((normalized.Contains("电线") || normalized.Contains("红线") || normalized.Contains("蓝线") ||
             normalized.Contains("绿线") || normalized.Contains("黄线") || normalized.Contains("线路")) &&
            (normalized.Contains("拆") || normalized.Contains("剪") || normalized.Contains("移除") || normalized.Contains("清除")))
        {
            return new WiringRequest(WiringAction.RemoveWire, explicitColor ? color : WireColor.Any, ExplicitColor: explicitColor);
        }

        // Connect two/multiple marked positions: "帮我连通这两个指定的位置" / "用蓝线把这两个标记连起来"
        if ((normalized.Contains("连通") || normalized.Contains("连起来") || normalized.Contains("连接起来") || normalized.Contains("接线") ||
             normalized.Contains("接通")) &&
            (normalized.Contains("位置") || normalized.Contains("标记") || normalized.Contains("点") || normalized.Contains("电路") ||
             normalized.Contains("电线") || normalized.Contains("红线") || normalized.Contains("蓝线") || normalized.Contains("绿线") || normalized.Contains("黄线")))
        {
            return new WiringRequest(WiringAction.ConnectPoints, color, AllowTest: allowTest, AllowHazardous: allowHazard, ExplicitColor: explicitColor);
        }

        // Place wire in area or at mark: "在选区里布置红色电线" / "铺设蓝线" / "布线"
        if ((normalized.Contains("电线") || normalized.Contains("布线") || normalized.Contains("红线") ||
             normalized.Contains("蓝线") || normalized.Contains("绿线") || normalized.Contains("黄线")) &&
            (normalized.Contains("布") || normalized.Contains("铺") || normalized.Contains("放") || normalized.Contains("接") || normalized.Contains("拉")))
        {
            return new WiringRequest(WiringAction.PlaceWire, color, AllowTest: allowTest, ExplicitColor: explicitColor);
        }

        // Trigger/use switch, lever, teleporter, mechanism: "打开开关" / "拉下拉杆" / "触发机关" / "测试电路" / "使用传送机"
        if ((normalized.Contains("开关") || normalized.Contains("拉杆") || normalized.Contains("压力板") ||
             normalized.Contains("机关") || normalized.Contains("传送机") || normalized.Contains("传送装置") ||
             normalized.Contains("电路")) &&
            (normalized.Contains("触发") || normalized.Contains("按下") || normalized.Contains("按一下") ||
             normalized.Contains("拉下") || normalized.Contains("拨动") || normalized.Contains("切换") ||
             normalized.Contains("打开") || normalized.Contains("关闭") || normalized.Contains("测试") ||
             normalized.Contains("使用") || normalized.Contains("启动") || normalized.Contains("激活")))
        {
            string hint = normalized.Contains("传送") ? "teleporter" :
                normalized.Contains("拉杆") ? "lever" :
                normalized.Contains("压力板") ? "plate" : "switch";
            return new WiringRequest(WiringAction.TriggerMechanism, WireColor.Any, DeviceHint: hint,
                AllowTest: true, AllowHazardous: allowHazard);
        }

        return null;
    }

    private static WiringRequest? ParseStructuredWire(string raw)
    {
        string[] parts = raw.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) return new WiringRequest(WiringAction.Query);
        string op = parts[1].ToLowerInvariant();
        if (op is "status" or "query") return new WiringRequest(WiringAction.Query);

        WireColor color = WireColor.Red;
        bool explicitColor = false;
        foreach (string p in parts)
        {
            if (p.Equals("red", StringComparison.OrdinalIgnoreCase)) { color = WireColor.Red; explicitColor = true; }
            else if (p.Equals("blue", StringComparison.OrdinalIgnoreCase)) { color = WireColor.Blue; explicitColor = true; }
            else if (p.Equals("green", StringComparison.OrdinalIgnoreCase)) { color = WireColor.Green; explicitColor = true; }
            else if (p.Equals("yellow", StringComparison.OrdinalIgnoreCase)) { color = WireColor.Yellow; explicitColor = true; }
            else if (p.Equals("any", StringComparison.OrdinalIgnoreCase) || p.Equals("all", StringComparison.OrdinalIgnoreCase))
            { color = WireColor.Any; explicitColor = true; }
        }
        bool allowHazard = Array.Exists(parts, p => p.Equals("allow-hazard", StringComparison.OrdinalIgnoreCase) || p.Equals("force", StringComparison.OrdinalIgnoreCase));
        bool allowTest = Array.Exists(parts, p => p.Equals("test", StringComparison.OrdinalIgnoreCase));

        var nums = new List<int>();
        for (int i = 2; i < parts.Length; i++)
            if (int.TryParse(parts[i], out int n)) nums.Add(n);

        (int X, int Y)? p1 = nums.Count >= 2 ? (nums[0], nums[1]) : null;
        (int X, int Y)? p2 = nums.Count >= 4 ? (nums[2], nums[3]) : null;
        (int X, int Y, int W, int H)? area = nums.Count >= 4 && op is "fill" or "remove-area" or "actuator-area" or "remove-actuator-area"
            ? (nums[0], nums[1], nums[2], nums[3]) : null;

        return op switch
        {
            "place" => new WiringRequest(WiringAction.PlaceWire, color, Target: p1, ExplicitColor: explicitColor),
            "fill" => new WiringRequest(WiringAction.PlaceWire, color, Area: area, ExplicitColor: explicitColor),
            "connect" => new WiringRequest(WiringAction.ConnectPoints, color, Target: p1, SecondTarget: p2, AllowTest: allowTest, AllowHazardous: allowHazard, ExplicitColor: explicitColor),
            "remove" => new WiringRequest(WiringAction.RemoveWire, explicitColor ? color : WireColor.Any, Target: p1, ExplicitColor: explicitColor),
            "remove-area" => new WiringRequest(WiringAction.RemoveWire, explicitColor ? color : WireColor.Any, Area: area, ExplicitColor: explicitColor),
            "actuator" => new WiringRequest(WiringAction.PlaceActuator, WireColor.None, Target: p1),
            "actuator-area" => new WiringRequest(WiringAction.PlaceActuator, WireColor.None, Area: area),
            "remove-actuator" => new WiringRequest(WiringAction.RemoveActuator, WireColor.None, Target: p1),
            "remove-actuator-area" => new WiringRequest(WiringAction.RemoveActuator, WireColor.None, Area: area),
            "actuate" => new WiringRequest(WiringAction.ToggleActuator, WireColor.None, Target: p1),
            "trigger" or "switch" => new WiringRequest(WiringAction.TriggerMechanism, WireColor.Any, Target: p1, AllowTest: true, AllowHazardous: allowHazard),
            _ => null
        };
    }

    internal static LiquidRequest? TryParseLiquid(string raw, string normalized)
    {
        if (IsLiquidQuery(normalized))
            return new LiquidRequest(LiquidAction.Query);

        if (raw == "liquid" || raw.StartsWith("liquid ", StringComparison.OrdinalIgnoreCase))
            return ParseStructuredLiquid(raw);

        if (raw.Contains('?') || raw.Contains('？')) return null;

        LiquidKind kind = ParseLiquidKind(normalized);
        bool allowRisk = AllowsLiquidRisk(normalized);

        // Build basin and fill: "修建蓄水池后注水" / "造一个蓄水池并注水"
        if ((normalized.Contains("蓄水池") || normalized.Contains("水池")) &&
            (normalized.Contains("修") || normalized.Contains("建") || normalized.Contains("造")) &&
            (normalized.Contains("注水") || normalized.Contains("加水") || normalized.Contains("放水") || normalized.Contains("灌水")))
        {
            return new LiquidRequest(LiquidAction.BuildBasinAndFill, kind == LiquidKind.Any ? LiquidKind.Water : kind, AllowRisk: allowRisk);
        }

        // Top up fishing pond: "为钓鱼点补充水体" / "给水池补水"
        if ((normalized.Contains("钓鱼") || normalized.Contains("鱼池") || normalized.Contains("水池")) &&
            (normalized.Contains("补充水") || normalized.Contains("补水") || normalized.Contains("注满")))
        {
            return new LiquidRequest(LiquidAction.TopUpFishingPond, kind == LiquidKind.Any ? LiquidKind.Water : kind, AllowRisk: allowRisk);
        }

        // Pump operation: "用水泵抽水" / "启动水泵" / "用水泵转移液体"
        if (normalized.Contains("水泵") &&
            (normalized.Contains("抽") || normalized.Contains("转移") || normalized.Contains("启动") || normalized.Contains("用") || normalized.Contains("运")))
        {
            return new LiquidRequest(LiquidAction.OperatePump, kind, AllowRisk: allowRisk);
        }

        // Transfer liquid: "把水转移到" / "把岩浆搬到"
        if ((normalized.Contains("转移") || normalized.Contains("搬运") || normalized.Contains("抽到")) &&
            (normalized.Contains("水") || normalized.Contains("岩浆") || normalized.Contains("熔岩") || normalized.Contains("蜂蜜") || normalized.Contains("微光") || normalized.Contains("液体")))
        {
            return new LiquidRequest(LiquidAction.Transfer, kind, AllowRisk: allowRisk);
        }

        // Drain / clear liquid: "清理指定积水区域" / "排干选区里的水" / "吸干岩浆" / "排水"
        if ((normalized.Contains("排水") || normalized.Contains("排干") || normalized.Contains("吸干") || normalized.Contains("抽干") ||
             normalized.Contains("清干") || normalized.Contains("清理积水") || normalized.Contains("清理指定积水") ||
             (normalized.Contains("清理") && (normalized.Contains("积水") || normalized.Contains("水") || normalized.Contains("岩浆") || normalized.Contains("蜂蜜") || normalized.Contains("液体"))) ||
             (normalized.Contains("排掉") && (normalized.Contains("水") || normalized.Contains("岩浆") || normalized.Contains("蜂蜜") || normalized.Contains("液体")))))
        {
            return new LiquidRequest(LiquidAction.DrainArea, kind, AllowRisk: allowRisk);
        }

        // Scoop liquid with bucket: "装一桶水" / "装取岩浆" / "用空桶舀水" / "取水"
        if ((normalized.Contains("装") || normalized.Contains("舀") || normalized.Contains("捞") || normalized.Contains("汲")) &&
            (normalized.Contains("桶") || normalized.Contains("水") || normalized.Contains("岩浆") || normalized.Contains("熔岩") || normalized.Contains("蜂蜜") || normalized.Contains("微光") || normalized.Contains("液体")) &&
            !normalized.Contains("装备") && !normalized.Contains("装上"))
        {
            return new LiquidRequest(LiquidAction.Scoop, kind, AllowRisk: allowRisk);
        }

        // Fill area / pour liquid: "注水" / "放水" / "倒一桶水" / "倒岩浆" / "倒蜂蜜" / "倒微光" / "灌水"
        if (normalized.Contains("注水") || normalized.Contains("灌水") || normalized.Contains("放水") ||
            ((normalized.Contains("倒") || normalized.Contains("倾倒") || normalized.Contains("放出") || normalized.Contains("注入")) &&
             (normalized.Contains("水") || normalized.Contains("岩浆") || normalized.Contains("熔岩") || normalized.Contains("蜂蜜") || normalized.Contains("微光") || normalized.Contains("液体"))))
        {
            bool areaFill = normalized.Contains("选区") || normalized.Contains("区域") || normalized.Contains("注满") || normalized.Contains("灌满") || normalized.Contains("注水");
            return new LiquidRequest(areaFill ? LiquidAction.FillArea : LiquidAction.Pour,
                kind == LiquidKind.Any ? LiquidKind.Water : kind, AllowRisk: allowRisk);
        }

        return null;
    }

    private static LiquidRequest? ParseStructuredLiquid(string raw)
    {
        string[] parts = raw.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) return new LiquidRequest(LiquidAction.Query);
        string op = parts[1].ToLowerInvariant();
        if (op is "status" or "query") return new LiquidRequest(LiquidAction.Query);

        LiquidKind kind = LiquidKind.Any;
        foreach (string p in parts)
        {
            if (p.Equals("water", StringComparison.OrdinalIgnoreCase)) kind = LiquidKind.Water;
            else if (p.Equals("lava", StringComparison.OrdinalIgnoreCase)) kind = LiquidKind.Lava;
            else if (p.Equals("honey", StringComparison.OrdinalIgnoreCase)) kind = LiquidKind.Honey;
            else if (p.Equals("shimmer", StringComparison.OrdinalIgnoreCase)) kind = LiquidKind.Shimmer;
        }
        bool allowRisk = Array.Exists(parts, p => p.Equals("allow-risk", StringComparison.OrdinalIgnoreCase) || p.Equals("force", StringComparison.OrdinalIgnoreCase));

        var nums = new List<int>();
        for (int i = 2; i < parts.Length; i++)
            if (int.TryParse(parts[i], out int n)) nums.Add(n);

        (int X, int Y)? p1 = nums.Count >= 2 ? (nums[0], nums[1]) : null;
        (int X, int Y)? p2 = nums.Count >= 4 ? (nums[2], nums[3]) : null;
        (int X, int Y, int W, int H)? area = nums.Count >= 4 && op is "fill" or "drain" or "basin"
            ? (nums[0], nums[1], nums[2], nums[3]) : null;

        return op switch
        {
            "scoop" => new LiquidRequest(LiquidAction.Scoop, kind, Target: p1, AllowRisk: allowRisk),
            "pour" => new LiquidRequest(LiquidAction.Pour, kind == LiquidKind.Any ? LiquidKind.Water : kind, Target: p1, AllowRisk: allowRisk),
            "fill" => new LiquidRequest(LiquidAction.FillArea, kind == LiquidKind.Any ? LiquidKind.Water : kind, Area: area, Target: area == null ? p1 : null, AllowRisk: allowRisk),
            "drain" => new LiquidRequest(LiquidAction.DrainArea, kind, Area: area, Target: area == null ? p1 : null, AllowRisk: allowRisk),
            "transfer" => new LiquidRequest(LiquidAction.Transfer, kind, Target: p1, SecondTarget: p2, AllowRisk: allowRisk),
            "pump" => new LiquidRequest(LiquidAction.OperatePump, kind, Target: p1, AllowRisk: allowRisk),
            "basin" => new LiquidRequest(LiquidAction.BuildBasinAndFill, kind == LiquidKind.Any ? LiquidKind.Water : kind, Area: area, AllowRisk: allowRisk),
            "pond" => new LiquidRequest(LiquidAction.TopUpFishingPond, LiquidKind.Water, Target: p1, AllowRisk: allowRisk),
            _ => null
        };
    }

    // Builds an ordered, duplicate-free Manhattan L-path connecting two or more tile coordinates.
    internal static List<(int X, int Y)> BuildWireRoute(IReadOnlyList<(int X, int Y)> waypoints, int maxTiles = 512)
    {
        var result = new List<(int X, int Y)>();
        if (waypoints == null || waypoints.Count == 0) return result;
        var seen = new HashSet<(int X, int Y)>();

        void Add(int x, int y)
        {
            if (result.Count >= maxTiles) return;
            if (seen.Add((x, y))) result.Add((x, y));
        }

        Add(waypoints[0].X, waypoints[0].Y);
        for (int i = 0; i < waypoints.Count - 1 && result.Count < maxTiles; i++)
        {
            (int x, int y) = waypoints[i];
            (int tx, int ty) = waypoints[i + 1];
            int stepX = Math.Sign(tx - x);
            while (x != tx && result.Count < maxTiles)
            {
                x += stepX;
                Add(x, y);
            }
            int stepY = Math.Sign(ty - y);
            while (y != ty && result.Count < maxTiles)
            {
                y += stepY;
                Add(x, y);
            }
        }
        return result;
    }

    // Pure classification of whether a connected circuit requires explicit hazard authorization.
    internal static bool RequiresHazardAuthorization(bool hasTraps, bool hasExplosives, bool hasTeleporters,
        bool hasPumps, bool hasUnknownModDevices) =>
        hasTraps || hasExplosives || hasTeleporters || hasPumps || hasUnknownModDevices;

    // Pure decision matrix coupling circuit inspection completeness, discovered risks, and mode permissions.
    // Never equates budget exhaustion with safety, and never allows Logistics/HoldFire to trigger unverified circuits.
    internal static MechanismTriggerDecision EvaluateMechanismTrigger(
        CircuitInspectionStatus status,
        bool isComplete,
        bool hasCombatHazard,
        bool hasHazardous,
        bool allowHazardous,
        bool allowCombat,
        bool canContinueInspection)
    {
        if (status == CircuitInspectionStatus.Invalidated)
            return canContinueInspection
                ? MechanismTriggerDecision.RestartInspection
                : MechanismTriggerDecision.DenyInvalidated;

        // Traps and explosives are always hard-denied in Logistics / HoldFire mode, even if discovered mid-scan.
        if (hasCombatHazard && !allowCombat)
            return MechanismTriggerDecision.DenyCombatRestriction;

        // Any known hazardous device without explicit authorization requires confirmation immediately.
        if (hasHazardous && !allowHazardous)
            return MechanismTriggerDecision.RequireConfirmation;

        // Inspection incomplete: never treat unchecked wire branches as confirmed safe.
        if (!isComplete || status == CircuitInspectionStatus.Incomplete)
        {
            if (canContinueInspection)
                return MechanismTriggerDecision.ContinueInspection;
            if (!allowCombat)
                return MechanismTriggerDecision.DenyIncompleteLogistics;
            return allowHazardous
                ? MechanismTriggerDecision.AllowTrigger
                : MechanismTriggerDecision.RequireConfirmation;
        }

        return MechanismTriggerDecision.AllowTrigger;
    }
}
