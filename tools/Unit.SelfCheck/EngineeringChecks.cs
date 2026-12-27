using System;
using TerrariaPlayerAgent.Common;

namespace TerrariaPlayerAgent.UnitSelfCheck;

internal static class EngineeringChecks
{
    internal static void Run(CheckRunner r)
    {
        // 18C: WiringPolicy parsing & color detection
        r.Check("negative hazard clause cannot authorize traps",
            WiringPolicy.TryParseWiring("按下开关，不要触发陷阱", "按下开关，不要触发陷阱") is { AllowHazardous: false });
        r.Check("negative risk and test clauses do not grant permissions",
            !WiringPolicy.AllowsLiquidRisk("注水，不允许风险") && !WiringPolicy.AllowsTest("接线，不要测试"));
        r.Check("positive permissions remain explicit",
            WiringPolicy.AllowsLiquidRisk("注水，允许风险") && WiringPolicy.AllowsHazard("按下开关，授权触发"));
        r.Check("wiring query recognized", WiringPolicy.IsWiringQuery("电路状态") && WiringPolicy.IsWiringQuery("能布线吗"));
        r.Check("liquid query recognized", WiringPolicy.IsLiquidQuery("液体状态") && WiringPolicy.IsLiquidQuery("能装水吗"));

        var lampSwitch = WiringPolicy.TryParseWiring("帮我把这盏灯接到开关上", "帮我把这盏灯接到开关上");
        r.Check("connect lamp to switch parsed", lampSwitch is { Action: WiringAction.ConnectDeviceToSwitch, DeviceHint: "light" });

        var doorSwitch = WiringPolicy.TryParseWiring("在这扇门上接一个控制开关", "在这扇门上接一个控制开关");
        r.Check("connect door with switch parsed", doorSwitch is { Action: WiringAction.ConnectDoorWithSwitch, PlaceSwitch: true });

        var removeRed = WiringPolicy.TryParseWiring("把这段红色电线拆掉", "把这段红色电线拆掉");
        r.Check("remove red wire parsed", removeRed is { Action: WiringAction.RemoveWire, Color: WireColor.Red, ExplicitColor: true });

        var removeAny = WiringPolicy.TryParseWiring("拆除选区里的电线", "拆除选区里的电线");
        r.Check("remove unspecified wire defaults to Any", removeAny is { Action: WiringAction.RemoveWire, Color: WireColor.Any, ExplicitColor: false });

        var connectTwo = WiringPolicy.TryParseWiring("帮我连通这两个指定的位置", "帮我连通这两个指定的位置");
        r.Check("connect two points parsed", connectTwo is { Action: WiringAction.ConnectPoints });

        var placeBlue = WiringPolicy.TryParseWiring("在选区里布置蓝色电线", "在选区里布置蓝色电线");
        r.Check("place blue wire parsed", placeBlue is { Action: WiringAction.PlaceWire, Color: WireColor.Blue, ExplicitColor: true });

        var placeAct = WiringPolicy.TryParseWiring("放置制动器", "放置制动器");
        r.Check("place actuator parsed", placeAct is { Action: WiringAction.PlaceActuator });

        var remAct = WiringPolicy.TryParseWiring("拆除制动器", "拆除制动器");
        r.Check("remove actuator parsed", remAct is { Action: WiringAction.RemoveActuator });

        var trigSwitch = WiringPolicy.TryParseWiring("打开开关", "打开开关");
        r.Check("trigger switch without hazard auth", trigSwitch is { Action: WiringAction.TriggerMechanism, AllowHazardous: false });

        var trigHazard = WiringPolicy.TryParseWiring("启动传送装置", "启动传送装置");
        r.Check("trigger teleporter carries explicit hazard auth", trigHazard is { Action: WiringAction.TriggerMechanism, AllowHazardous: true, DeviceHint: "teleporter" });

        var structWire = WiringPolicy.TryParseWiring("wire connect green 10 20 15 24 test", "wire connect green 10 20 15 24 test");
        r.Check("structured wire connect parsed", structWire is { Action: WiringAction.ConnectPoints, Color: WireColor.Green, Target: (10, 20), SecondTarget: (15, 24), AllowTest: true });

        // 18C: Multi-point wire route builder
        var route2 = WiringPolicy.BuildWireRoute([(10, 20), (14, 23)]);
        r.Check("wire route 2 points exact Manhattan count", route2.Count == 8 && route2[0] == (10, 20) && route2[^1] == (14, 23));
        var route3 = WiringPolicy.BuildWireRoute([(10, 20), (12, 20), (12, 22), (10, 22)]);
        r.Check("wire route 4 points deduplicated and ordered", route3.Count == 7 && route3[0] == (10, 20) && route3[^1] == (10, 22));

        // 18C: Hazard classification
        r.Check("lights/doors do not require hazard auth", !WiringPolicy.RequiresHazardAuthorization(false, false, false, false, false));
        r.Check("traps require hazard auth", WiringPolicy.RequiresHazardAuthorization(true, false, false, false, false));
        r.Check("teleporters require hazard auth", WiringPolicy.RequiresHazardAuthorization(false, false, true, false, false));
        r.Check("unknown mod devices require hazard auth", WiringPolicy.RequiresHazardAuthorization(false, false, false, false, true));

        // 18C: LiquidPolicy parsing
        var scoopWater = WiringPolicy.TryParseLiquid("用空桶装水", "用空桶装水");
        r.Check("scoop water parsed", scoopWater is { Action: LiquidAction.Scoop, Liquid: LiquidKind.Water });

        var pourLava = WiringPolicy.TryParseLiquid("倒岩浆", "倒岩浆");
        r.Check("pour lava parsed without risk auth", pourLava is { Action: LiquidAction.Pour, Liquid: LiquidKind.Lava, AllowRisk: false });

        var drainArea = WiringPolicy.TryParseLiquid("清理指定积水区域", "清理指定积水区域");
        r.Check("drain area parsed", drainArea is { Action: LiquidAction.DrainArea });

        var basin = WiringPolicy.TryParseLiquid("修建蓄水池后注水", "修建蓄水池后注水");
        r.Check("build basin and fill parsed", basin is { Action: LiquidAction.BuildBasinAndFill, Liquid: LiquidKind.Water });

        var pond = WiringPolicy.TryParseLiquid("为钓鱼点补充水体", "为钓鱼点补充水体");
        r.Check("top up fishing pond parsed", pond is { Action: LiquidAction.TopUpFishingPond, Liquid: LiquidKind.Water });

        var pump = WiringPolicy.TryParseLiquid("用水泵转移液体", "用水泵转移液体");
        r.Check("operate pump parsed", pump is { Action: LiquidAction.OperatePump });

        var shimmerPour = WiringPolicy.TryParseLiquid("倒微光", "倒微光");
        r.Check("pour shimmer parsed", shimmerPour is { Action: LiquidAction.Pour, Liquid: LiquidKind.Shimmer });

        // 18D: EngineeringPolicy parsing
        var tunnel50 = EngineeringPolicy.TryParse("帮我在这里挖一条向右延伸50格的通道", "帮我在这里挖一条向右延伸50格的通道");
        r.Check("tunnel 50 right parsed", tunnel50 is { Kind: EngineeringKind.HorizontalTunnel, Direction: 1, Length: 50, Height: 3 });

        var connectMarks = EngineeringPolicy.TryParse("把这两个标记之间打通", "把这两个标记之间打通");
        r.Check("connect marks parsed", connectMarks is { Kind: EngineeringKind.HorizontalTunnel });

        var flatPassage = EngineeringPolicy.TryParse("在这片区域修一条平整通道", "在这片区域修一条平整通道");
        r.Check("flat passage parsed", flatPassage is { Kind: EngineeringKind.FlatPassage });

        var shaft3 = EngineeringPolicy.TryParse("从这里向下挖一条三格宽的竖井", "从这里向下挖一条三格宽的竖井");
        r.Check("shaft width 3 parsed", shaft3 is { Kind: EngineeringKind.VerticalShaft, Width: 3 });

        var hellevator = EngineeringPolicy.TryParse("帮我修一条地狱直通车", "帮我修一条地狱直通车");
        r.Check("hellevator parsed with unbounded depth=0", hellevator is { Kind: EngineeringKind.Hellevator, Width: 3, Depth: 0 });

        var trackConnect = EngineeringPolicy.TryParse("帮我把这两个地方用轨道连接起来", "帮我把这两个地方用轨道连接起来");
        r.Check("track connect parsed", trackConnect is { Kind: EngineeringKind.MinecartTrack, AllowDig: true });

        var trackNoTemp = EngineeringPolicy.TryParse("沿这条通道铺设矿车轨道，不要临时设施，允许制作", "沿这条通道铺设矿车轨道，不要临时设施，允许制作");
        r.Check("track clauses parsed", trackNoTemp is { Kind: EngineeringKind.MinecartTrack, AllowTempFacilities: false, AllowCraft: true });

        var cleanupTemp = EngineeringPolicy.TryParse("回收本次临时设施", "回收本次临时设施");
        r.Check("cleanup temp facilities parsed", cleanupTemp is { Kind: EngineeringKind.CleanupTempFacilities });

        // 18D: Track grade validation & path planning
        var flatTrack = EngineeringPolicy.PlanTrackPath((20, 40), (30, 40), out string? flatErr);
        r.Check("flat track path 11 tiles", flatErr == null && flatTrack is { Count: 11 } && flatTrack[0] == (20, 40) && flatTrack[^1] == (30, 40));

        var slopedTrack = EngineeringPolicy.PlanTrackPath((20, 40), (28, 36), out string? slopeErr);
        bool validStep = slopedTrack != null && slopedTrack.Count == 9;
        if (slopedTrack != null)
        {
            for (int i = 1; i < slopedTrack.Count; i++)
                if (Math.Abs(slopedTrack[i].X - slopedTrack[i - 1].X) != 1 || Math.Abs(slopedTrack[i].Y - slopedTrack[i - 1].Y) > 1)
                    validStep = false;
        }
        r.Check("sloped track path stays within 1:1 grade", slopeErr == null && validStep && slopedTrack![^1] == (28, 36));

        var tooSteep = EngineeringPolicy.PlanTrackPath((20, 40), (23, 30), out string? steepErr);
        r.Check("track steeper than 45 degrees rejected", tooSteep == null && steepErr != null && steepErr.Contains("45°"));

        // Questions must never trigger write actions
        r.Check("question does not trigger wiring write", WiringPolicy.TryParseWiring("要不要把红线拆掉？", "要不要把红线拆掉") == null);
        r.Check("question does not trigger engineering write", EngineeringPolicy.TryParse("可以修一条地狱直通车吗？", "可以修一条地狱直通车吗") == null);

        // 18.1P-B: Mechanism trigger decision matrix (completeness, hazards, invalidation, Logistics vs Combat)
        r.Check("18.1P complete safe allows trigger in combat",
            WiringPolicy.EvaluateMechanismTrigger(CircuitInspectionStatus.CompleteSafe, true, false, false, false, true, false)
            == MechanismTriggerDecision.AllowTrigger);
        r.Check("18.1P complete safe allows trigger in logistics",
            WiringPolicy.EvaluateMechanismTrigger(CircuitInspectionStatus.CompleteSafe, true, false, false, false, false, false)
            == MechanismTriggerDecision.AllowTrigger);
        r.Check("18.1P incomplete continues when incremental supported (combat)",
            WiringPolicy.EvaluateMechanismTrigger(CircuitInspectionStatus.Incomplete, false, false, false, false, true, true)
            == MechanismTriggerDecision.ContinueInspection);
        r.Check("18.1P incomplete continues when incremental supported (logistics)",
            WiringPolicy.EvaluateMechanismTrigger(CircuitInspectionStatus.Incomplete, false, false, false, true, false, true)
            == MechanismTriggerDecision.ContinueInspection);
        r.Check("18.1P incomplete denied in logistics single-shot even with allowHazardous",
            WiringPolicy.EvaluateMechanismTrigger(CircuitInspectionStatus.Incomplete, false, false, false, true, false, false)
            == MechanismTriggerDecision.DenyIncompleteLogistics);
        r.Check("18.1P incomplete requires confirmation in combat single-shot without auth",
            WiringPolicy.EvaluateMechanismTrigger(CircuitInspectionStatus.Incomplete, false, false, false, false, true, false)
            == MechanismTriggerDecision.RequireConfirmation);
        r.Check("18.1P incomplete allowed in combat single-shot when explicitly authorized",
            WiringPolicy.EvaluateMechanismTrigger(CircuitInspectionStatus.Incomplete, false, false, false, true, true, false)
            == MechanismTriggerDecision.AllowTrigger);
        r.Check("18.1P combat hazard hard-denied in logistics even mid-scan with allowHazardous",
            WiringPolicy.EvaluateMechanismTrigger(CircuitInspectionStatus.HazardFound, false, true, true, true, false, true)
            == MechanismTriggerDecision.DenyCombatRestriction);
        r.Check("18.1P non-combat hazard mid-scan with allowHazardous in logistics must continue checking for traps",
            WiringPolicy.EvaluateMechanismTrigger(CircuitInspectionStatus.HazardFound, false, false, true, true, false, true)
            == MechanismTriggerDecision.ContinueInspection);
        r.Check("18.1P non-combat hazard complete with allowHazardous allowed in logistics",
            WiringPolicy.EvaluateMechanismTrigger(CircuitInspectionStatus.HazardFound, true, false, true, true, false, false)
            == MechanismTriggerDecision.AllowTrigger);
        r.Check("18.1P invalidated restarts when incremental supported",
            WiringPolicy.EvaluateMechanismTrigger(CircuitInspectionStatus.Invalidated, false, false, false, false, true, true)
            == MechanismTriggerDecision.RestartInspection);
        r.Check("18.1P invalidated denied when single-shot",
            WiringPolicy.EvaluateMechanismTrigger(CircuitInspectionStatus.Invalidated, false, false, false, true, true, false)
            == MechanismTriggerDecision.DenyInvalidated);
    }
}
