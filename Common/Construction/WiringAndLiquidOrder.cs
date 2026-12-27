using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;

namespace TerrariaPlayerAgent.Common;

// Unified WorldWorkOrder for 18C wiring, mechanism interaction, and native liquid operations.
// Reuses TerrainRoute, WorldConstruction, NativeWiring, NativeLiquid, and 16DE SafetyPause.
internal sealed class WiringAndLiquidOrder : WorldWorkOrder
{
    private readonly string id;
    private readonly WiringRequest? wiringReq;
    private readonly LiquidRequest? liquidReq;
    private readonly bool allowCombat;
    private readonly List<Point> wirePlan = [];
    private readonly List<Point> liquidTargets = [];
    private readonly TerrainRoute route = new();
    private readonly List<object> receipts = [];
    private Vector2[]? approaches;
    private int approachIdx;
    private ulong approachDeadline;
    private ulong nextActionTick;
    private ulong settleUntilTick;
    private int stepIndex;
    private int changedCount;
    private int wiresUsed;
    private int actuatorsUsed;
    private int liquidOps;
    private Point? switchToPlace;
    private int switchItemType;
    private Point? triggerAfterConnect;
    private Point? transferSource;
    private Point? transferDest;
    private LiquidKind transferKind;
    private (int Slot, Item Item, int Stack)? filledBucket;
    private Rectangle? basinArea;
    private readonly List<Point> basinBlocks = [];
    private int basinBlockIndex;
    private int basinMaterialType;
    private int pondTargetTiles;
    private Point? pondAnchor;
    private bool testedAfterConnect;
    private NativeWiring.CircuitInspector? circuitInspector;
    private Point? inspectedSwitch;
    private int inspectionRestarts;
    private NativeWiring.WireConnectivitySession? connectivitySession;
    private int connectivityRestarts;
    private bool connectivityVerified;
    private const int MaxInvalidationRestarts = 3;

    internal override string Kind => wiringReq != null ? "wiring" : "liquid";
    internal override string Activity =>
        circuitInspector is { IsComplete: false } ci
            ? $"增量检查电路风险（已查 {ci.VisitedTileCount} 格，待查 {ci.PendingFrontierCount}）"
            : connectivitySession != null && !connectivityVerified
                ? $"增量验证线路连通性（已查 {connectivitySession.VisitedTileCount} 格，待查 {connectivitySession.PendingFrontierCount}）"
                : wiringReq != null
                    ? $"电路施工 {stepIndex}/{Math.Max(1, wirePlan.Count)}（已变 {changedCount}，耗线 {wiresUsed}）"
                    : $"液体作业（已操作 {liquidOps} 次）";
    internal override string TimeoutReason => wiringReq != null ? "电路与机关作业超时" : "液体作业超时";

    private WiringAndLiquidOrder(string id, Player actor, WiringRequest? wiring, LiquidRequest? liquid, bool allowCombat, ulong budget)
        : base(actor, budget)
    {
        this.id = id;
        wiringReq = wiring;
        liquidReq = liquid;
        this.allowCombat = allowCombat;
    }

    internal override void ResetRoute()
    {
        route.Clear();
        approaches = null;
        approachIdx = 0;
        approachDeadline = 0;
    }

    internal static WiringAndLiquidOrder? PrepareWiring(string id, Player actor, WiringRequest req,
        IntentSelection selection, bool allowCombat, out string reason)
    {
        reason = "请先用施工魔杖标记目标点、起止点或选区。";
        WireColor color = req.Color;
        if (!req.ExplicitColor && req.Action is WiringAction.PlaceWire or WiringAction.ConnectPoints or WiringAction.ConnectDeviceToSwitch or WiringAction.ConnectDoorWithSwitch)
            color = NativeWiring.InferAvailableColor(actor);

        var order = new WiringAndLiquidOrder(id, actor, req with { Color = color }, null, allowCombat, 24000);

        switch (req.Action)
        {
            case WiringAction.PlaceWire:
            {
                if (NativeWiring.FindPlacementTool(actor, color) < 0)
                { reason = $"背包缺少放置{WiringPolicy.ColorName(color)}的扳手或综合布线工具。"; return null; }
                if (req.Area is { } a)
                    order.wirePlan.AddRange(WorldConstruction.Cells(new Rectangle(a.X, a.Y, a.Width, a.Height)));
                else if (selection.Area is { } sa)
                    order.wirePlan.AddRange(WorldConstruction.Cells(sa));
                else if (req.Target is { } t)
                    order.wirePlan.Add(new Point(t.X, t.Y));
                else if (selection.Points.Length >= 2)
                {
                    var path = WiringPolicy.BuildWireRoute(selection.Points.Select(p => (p.X, p.Y)).ToArray());
                    order.wirePlan.AddRange(path.Select(p => new Point(p.X, p.Y)));
                }
                else if (selection.Mark is { } m)
                    order.wirePlan.Add(m);
                else return null;

                int needed = order.wirePlan.Count(pt => WorldGen.InWorld(pt.X, pt.Y, 3) && !NativeWiring.HasWire(pt, color));
                if (needed == 0) { reason = $"指定位置已存在{WiringPolicy.ColorName(color)}，无需重复布线。"; return null; }
                if (NativeWiring.CountWire(actor) < 1) { reason = $"背包缺少未收藏的电线材料（预计需要 {needed} 根）。"; return null; }
                return order;
            }
            case WiringAction.RemoveWire:
            {
                if (NativeWiring.FindCutterTool(actor) < 0)
                { reason = "背包缺少未收藏的钢丝钳或综合拆线工具。"; return null; }
                if (req.Area is { } a)
                    order.wirePlan.AddRange(WorldConstruction.Cells(new Rectangle(a.X, a.Y, a.Width, a.Height)));
                else if (selection.Area is { } sa)
                    order.wirePlan.AddRange(WorldConstruction.Cells(sa));
                else if (req.Target is { } t)
                    order.wirePlan.Add(new Point(t.X, t.Y));
                else if (selection.Points.Length >= 2)
                {
                    var path = WiringPolicy.BuildWireRoute(selection.Points.Select(p => (p.X, p.Y)).ToArray());
                    order.wirePlan.AddRange(path.Select(p => new Point(p.X, p.Y)));
                }
                else if (selection.Mark is { } m)
                    order.wirePlan.Add(m);
                else return null;

                order.wirePlan.RemoveAll(pt => !WorldGen.InWorld(pt.X, pt.Y, 3) || !NativeWiring.HasWire(pt, color));
                if (order.wirePlan.Count == 0) { reason = $"指定范围内没有可拆除的{WiringPolicy.ColorName(color)}。"; return null; }
                return order;
            }
            case WiringAction.ConnectPoints:
            {
                if (NativeWiring.FindPlacementTool(actor, color) < 0)
                { reason = $"背包缺少放置{WiringPolicy.ColorName(color)}的扳手或综合布线工具。"; return null; }
                var pts = new List<(int X, int Y)>();
                if (req.Target is { } p1 && req.SecondTarget is { } p2) { pts.Add(p1); pts.Add(p2); }
                else if (selection.Points.Length >= 2) pts.AddRange(selection.Points.Select(p => (p.X, p.Y)));
                else if (selection.Area is { } sa) { pts.Add((sa.Left, sa.Top)); pts.Add((sa.Right - 1, sa.Bottom - 1)); }
                else { reason = "请先用施工魔杖标记至少两个位置（单点连点两次、起止点模式或框选），再要求连通电路。"; return null; }

                var routePts = WiringPolicy.BuildWireRoute(pts);
                if (routePts.Count == 0) { reason = "无法规划有效的布线路径。"; return null; }
                order.wirePlan.AddRange(routePts.Select(p => new Point(p.X, p.Y)));
                int needed = order.wirePlan.Count(pt => !NativeWiring.HasWire(pt, color));
                if (needed > 0 && NativeWiring.CountWire(actor) < 1)
                { reason = $"背包缺少电线材料（连通路径预计需要 {needed} 根）。"; return null; }
                if (req.AllowTest)
                {
                    Point first = order.wirePlan[0], last = order.wirePlan[^1];
                    order.triggerAfterConnect = NativeWiring.IsTriggerableMechanism(first) ? first :
                        NativeWiring.IsTriggerableMechanism(last) ? last : null;
                }
                return order;
            }
            case WiringAction.ConnectDeviceToSwitch:
            case WiringAction.ConnectDoorWithSwitch:
            {
                if (NativeWiring.FindPlacementTool(actor, color) < 0)
                { reason = $"背包缺少放置{WiringPolicy.ColorName(color)}的扳手或综合布线工具。"; return null; }

                Point anchor = req.Target is { } t ? new Point(t.X, t.Y) :
                    selection.Mark ?? (selection.Area is { } sa ? sa.Center : actor.Center.ToTileCoordinates());
                Point? device = null;
                Point? sw = null;

                if (selection.Points.Length >= 2)
                {
                    Point a = selection.Points[0], b = selection.Points[^1];
                    if (NativeWiring.IsTriggerableMechanism(a)) { sw = a; device = b; }
                    else if (NativeWiring.IsTriggerableMechanism(b)) { sw = b; device = a; }
                    else { device = a; sw = b; }
                }
                else
                {
                    string devHint = req.Action == WiringAction.ConnectDoorWithSwitch ? "door" :
                        (req.DeviceHint.Length > 0 ? req.DeviceHint : "light");
                    device = selection.Mark is { } m && !NativeWiring.IsTriggerableMechanism(m)
                        ? m : NativeWiring.FindNearbyDevice(anchor, devHint);
                    if (device == null) { reason = "附近未找到要连接的灯具、门或机关，请先用施工魔杖标记。"; return null; }

                    sw = NativeWiring.FindNearbyDevice(device.Value, "switch", radiusX: 12, radiusY: 8, exclude: device);
                    if (sw == null && req.PlaceSwitch)
                    {
                        int swItem = req.DeviceHint == "lever" ? ItemID.Lever :
                            req.DeviceHint == "plate" ? ItemID.GrayPressurePlate : ItemID.Switch;
                        if (!actor.inventory.Take(WorldChest.InventorySlots).Any(i => WorldChest.Available(i) && i.type == swItem))
                        {
                            // Fallback to any switch/lever in backpack
                            int[] candidates = [ItemID.Switch, ItemID.Lever, ItemID.GrayPressurePlate, ItemID.BrownPressurePlate, ItemID.RedPressurePlate];
                            swItem = candidates.FirstOrDefault(cid => actor.inventory.Take(WorldChest.InventorySlots).Any(i => WorldChest.Available(i) && i.type == cid));
                        }
                        if (swItem <= 0) { reason = "附近没有现成开关，且背包缺少开关/拉杆/压力板。"; return null; }

                        Point? spot = FindSwitchSpotNear(actor, device.Value, swItem);
                        if (spot == null) { reason = "目标附近没有可合法放置开关的墙面或地面位置。"; return null; }
                        order.switchToPlace = spot.Value;
                        order.switchItemType = swItem;
                        sw = spot.Value;
                    }
                    if (sw == null) { reason = "附近未找到开关或拉杆，请先放置或用施工魔杖标记两个位置。"; return null; }
                }

                var path = WiringPolicy.BuildWireRoute([(sw.Value.X, sw.Value.Y), (device.Value.X, device.Value.Y)]);
                order.wirePlan.AddRange(path.Select(p => new Point(p.X, p.Y)));
                if (order.wirePlan.Count(pt => !NativeWiring.HasWire(pt, color)) > 0 && NativeWiring.CountWire(actor) < 1)
                { reason = "背包缺少电线材料，无法连通开关与目标。"; return null; }
                if (req.AllowTest) order.triggerAfterConnect = sw.Value;
                return order;
            }
            case WiringAction.PlaceActuator:
            {
                if (NativeWiring.FindActuatorSlot(actor) < 0)
                { reason = "背包缺少未收藏的制动器。"; return null; }
                if (req.Area is { } a)
                    order.wirePlan.AddRange(WorldConstruction.Cells(new Rectangle(a.X, a.Y, a.Width, a.Height)));
                else if (selection.Area is { } sa)
                    order.wirePlan.AddRange(WorldConstruction.Cells(sa));
                else if (req.Target is { } t)
                    order.wirePlan.Add(new Point(t.X, t.Y));
                else if (selection.Mark is { } m)
                    order.wirePlan.Add(m);
                else return null;
                order.wirePlan.RemoveAll(pt => !WorldGen.InWorld(pt.X, pt.Y, 3) || !Main.tile[pt.X, pt.Y].HasTile || NativeWiring.HasActuator(pt));
                if (order.wirePlan.Count == 0) { reason = "指定位置没有需要安装制动器的方块。"; return null; }
                return order;
            }
            case WiringAction.RemoveActuator:
            {
                if (NativeWiring.FindCutterTool(actor) < 0)
                { reason = "背包缺少未收藏的钢丝钳或综合拆线工具。"; return null; }
                if (req.Area is { } a)
                    order.wirePlan.AddRange(WorldConstruction.Cells(new Rectangle(a.X, a.Y, a.Width, a.Height)));
                else if (selection.Area is { } sa)
                    order.wirePlan.AddRange(WorldConstruction.Cells(sa));
                else if (req.Target is { } t)
                    order.wirePlan.Add(new Point(t.X, t.Y));
                else if (selection.Mark is { } m)
                    order.wirePlan.Add(m);
                else return null;
                order.wirePlan.RemoveAll(pt => !WorldGen.InWorld(pt.X, pt.Y, 3) || !NativeWiring.HasActuator(pt));
                if (order.wirePlan.Count == 0) { reason = "指定范围内没有可拆除的制动器。"; return null; }
                return order;
            }
            case WiringAction.ToggleActuator:
            {
                if (NativeWiring.FindActuationRodSlot(actor) < 0)
                { reason = "背包缺少未收藏的致动魔杖。"; return null; }
                Point? target = req.Target is { } t ? new Point(t.X, t.Y) : selection.Mark;
                if (target == null) return null;
                order.wirePlan.Add(target.Value);
                return order;
            }
            case WiringAction.TriggerMechanism:
            {
                Point? target = req.Target is { } t ? new Point(t.X, t.Y) :
                    selection.Mark is { } m && NativeWiring.IsTriggerableMechanism(m) ? m : null;
                if (target == null)
                {
                    Point anchor = selection.Mark ?? actor.Center.ToTileCoordinates();
                    if (req.DeviceHint == "teleporter")
                    {
                        Point? tp = NativeWiring.FindNearbyDevice(anchor, "teleporter");
                        if (tp != null) target = NativeWiring.FindNearbyDevice(tp.Value, "switch", 6, 4);
                    }
                    target ??= NativeWiring.FindNearbyDevice(anchor, req.DeviceHint.Length > 0 ? req.DeviceHint : "switch");
                }
                if (target == null || !NativeWiring.IsTriggerableMechanism(target.Value))
                { reason = "未找到可触发的开关、拉杆或压力板，请先用施工魔杖标记。"; return null; }
                // Run an initial bounded inspection slice upfront: small circuits settle immediately,
                // while large circuits attach the live CircuitInspector and continue incrementally across frames.
                var inspector = new NativeWiring.CircuitInspector(target.Value);
                var circuit = inspector.Step(NativeWiring.DefaultSliceBudget, NativeWiring.DefaultVerifySliceBudget);
                var preDecision = WiringPolicy.EvaluateMechanismTrigger(
                    circuit.Status, circuit.IsComplete, circuit.HasCombatHazard, circuit.HasHazardous,
                    req.AllowHazardous, allowCombat, canContinueInspection: true);
                if (preDecision == MechanismTriggerDecision.DenyCombatRestriction)
                { reason = "当前处于后勤助手或禁攻状态，不允许触发连接陷阱或炸药的电路。"; return null; }
                if (preDecision == MechanismTriggerDecision.RequireConfirmation)
                {
                    reason = $"该电路连接了带明显副作用的装置（{NativeWiring.DescribeHazards(circuit)}），请在指令中明确授权触发（例如「授权触发」或「启动传送」）。";
                    return null;
                }
                order.circuitInspector = inspector;
                order.inspectedSwitch = target.Value;
                order.wirePlan.Add(target.Value);
                return order;
            }
            default:
                return null;
        }
    }

    internal static WiringAndLiquidOrder? PrepareLiquid(string id, Player actor, LiquidRequest req,
        IntentSelection selection, bool allowCombat, out string reason)
    {
        reason = "请先用施工魔杖标记目标位置或选区。";
        var order = new WiringAndLiquidOrder(id, actor, null, req, allowCombat, 24000);

        switch (req.Action)
        {
            case LiquidAction.Scoop:
            {
                Point? target = req.Target is { } t ? new Point(t.X, t.Y) : selection.Mark ?? FindNearestLiquid(actor, req.Liquid);
                if (target == null || !WorldGen.InWorld(target.Value.X, target.Value.Y, 3) || Main.tile[target.Value.X, target.Value.Y].LiquidAmount == 0)
                { reason = "指定位置或附近没有可装取的液体。"; return null; }
                LiquidKind actualKind = NativeLiquid.ReadKind(Main.tile[target.Value.X, target.Value.Y]);
                if (req.Liquid != LiquidKind.Any && actualKind != req.Liquid)
                { reason = $"目标位置的液体是{WiringPolicy.LiquidName(actualKind)}，与指定的{WiringPolicy.LiquidName(req.Liquid)}不符。"; return null; }
                if (actualKind == LiquidKind.Shimmer && NativeLiquid.FindScoopOrDrainTool(actor, LiquidKind.Shimmer, false) < 0)
                { reason = "原版空桶无法装取微光，吸收微光需要终极吸收绵。"; return null; }
                if (NativeLiquid.FindScoopOrDrainTool(actor, actualKind, preferBucketForTransfer: true) < 0 &&
                    NativeLiquid.FindScoopOrDrainTool(actor, actualKind, preferBucketForTransfer: false) < 0)
                { reason = $"背包缺少可装取{WiringPolicy.LiquidName(actualKind)}的空桶或对应吸收绵。"; return null; }
                var safety = NativeLiquid.AssessSafety(actor, target.Value, null, actualKind, pouring: false);
                if (!safety.Safe && !req.AllowRisk)
                { reason = $"液体安全检查提醒：{safety.Warning}。如需继续请追加「允许风险」。"; return null; }
                order.liquidTargets.Add(target.Value);
                return order;
            }
            case LiquidAction.Pour:
            {
                Point? target = req.Target is { } t ? new Point(t.X, t.Y) : selection.Mark;
                if (target == null) return null;
                if (req.Liquid == LiquidKind.Shimmer && NativeLiquid.FindPourTool(actor, LiquidKind.Shimmer) < 0)
                { reason = "放置微光必须实际持有无底微光桶，不可凭空放置。"; return null; }
                if (NativeLiquid.FindPourTool(actor, req.Liquid) < 0)
                { reason = $"背包缺少可放出{WiringPolicy.LiquidName(req.Liquid)}的桶或无底桶。"; return null; }
                var safety = NativeLiquid.AssessSafety(actor, target.Value, null, req.Liquid, pouring: true);
                if (!safety.Safe && !req.AllowRisk)
                { reason = $"液体安全检查提醒：{safety.Warning}。如需继续请追加「允许风险」。"; return null; }
                order.liquidTargets.Add(target.Value);
                return order;
            }
            case LiquidAction.FillArea:
            {
                Rectangle? box = req.Area is { } a ? new Rectangle(a.X, a.Y, a.Width, a.Height) : selection.Area;
                if (box == null && req.Target is { } pt) box = new Rectangle(pt.X, pt.Y, 1, 1);
                if (box == null && selection.Mark is { } m) box = new Rectangle(m.X, m.Y, 1, 1);
                if (box == null) return null;
                if (NativeLiquid.FindPourTool(actor, req.Liquid) < 0)
                { reason = $"背包缺少可注入{WiringPolicy.LiquidName(req.Liquid)}的容器工具。"; return null; }
                var safety = NativeLiquid.AssessSafety(actor, new Point(box.Value.Center.X, box.Value.Top), box, req.Liquid, pouring: true);
                if (!safety.Safe && !req.AllowRisk)
                { reason = $"注液安全检查未通过：{safety.Warning}。请先封闭边界、准备防护或追加「允许风险」。"; return null; }
                // Fill from bottom rows upward so native liquid settles cleanly.
                foreach (Point cell in WorldConstruction.Cells(box.Value).OrderByDescending(p => p.Y).ThenBy(p => p.X))
                    if (NativeLiquid.CanTargetLiquidCell(cell) && Main.tile[cell.X, cell.Y].LiquidAmount < 200)
                        order.liquidTargets.Add(cell);
                if (order.liquidTargets.Count == 0) { reason = "目标区域内没有需要注入液体的空格。"; return null; }
                return order;
            }
            case LiquidAction.DrainArea:
            {
                Rectangle? box = req.Area is { } a ? new Rectangle(a.X, a.Y, a.Width, a.Height) : selection.Area;
                if (box == null && req.Target is { } pt) box = new Rectangle(pt.X - 2, pt.Y - 2, 5, 5);
                if (box == null && selection.Mark is { } m) box = new Rectangle(m.X - 2, m.Y - 2, 5, 5);
                if (box == null) return null;
                foreach (Point cell in WorldConstruction.Cells(box.Value).OrderBy(p => p.Y).ThenBy(p => p.X))
                {
                    if (!WorldGen.InWorld(cell.X, cell.Y, 3)) continue;
                    Tile t = Main.tile[cell.X, cell.Y];
                    if (t.LiquidAmount == 0) continue;
                    LiquidKind k = NativeLiquid.ReadKind(t);
                    if (req.Liquid != LiquidKind.Any && k != req.Liquid) continue;
                    order.liquidTargets.Add(cell);
                }
                if (order.liquidTargets.Count == 0) { reason = "指定区域内没有需要清理的液体。"; return null; }
                LiquidKind firstKind = NativeLiquid.ReadKind(Main.tile[order.liquidTargets[0].X, order.liquidTargets[0].Y]);
                if (NativeLiquid.FindScoopOrDrainTool(actor, firstKind, preferBucketForTransfer: false) < 0)
                { reason = $"背包缺少可清理{WiringPolicy.LiquidName(firstKind)}的吸收绵或空桶。"; return null; }
                var safety = NativeLiquid.AssessSafety(actor, order.liquidTargets[0], box, firstKind, pouring: false);
                if (!safety.Safe && !req.AllowRisk)
                { reason = $"排水安全检查提醒：{safety.Warning}。请准备防护或追加「允许风险」。"; return null; }
                return order;
            }
            case LiquidAction.Transfer:
            {
                Point? src = req.Target is { } t1 ? new Point(t1.X, t1.Y) : selection.Start;
                Point? dst = req.SecondTarget is { } t2 ? new Point(t2.X, t2.Y) : selection.End;
                if (src == null || dst == null || src == dst)
                { reason = "请先用施工魔杖标记源液体位置和目标倒入位置两个点。"; return null; }
                if (!WorldGen.InWorld(src.Value.X, src.Value.Y, 3) || Main.tile[src.Value.X, src.Value.Y].LiquidAmount == 0)
                { reason = "源位置没有液体可转移。"; return null; }
                LiquidKind kind = NativeLiquid.ReadKind(Main.tile[src.Value.X, src.Value.Y]);
                if (kind == LiquidKind.Shimmer)
                { reason = "原生空桶无法装取微光，无法通过普通水桶转移微光。"; return null; }
                if (NativeLiquid.FindScoopOrDrainTool(actor, kind, preferBucketForTransfer: true) < 0)
                { reason = "转移液体需要背包里有未收藏的空桶。"; return null; }
                var safety = NativeLiquid.AssessSafety(actor, src.Value, null, kind, pouring: false);
                if (!safety.Safe && !req.AllowRisk)
                { reason = $"液体安全检查提醒：{safety.Warning}。如需继续请追加「允许风险」。"; return null; }
                if (req.Liquid != LiquidKind.Any && req.Liquid != kind)
                { reason = "源液体与指定种类不一致。"; return null; }
                if (TransferDestinationError(actor, dst.Value, kind, req.AllowRisk) is { } error)
                { reason = error; return null; }
                order.transferKind = kind;
                order.transferSource = src.Value;
                order.transferDest = dst.Value;
                order.liquidTargets.Add(src.Value);
                return order;
            }
            case LiquidAction.OperatePump:
            {
                Point anchor = req.Target is { } t ? new Point(t.X, t.Y) : selection.Mark ?? actor.Center.ToTileCoordinates();
                Point? sw = NativeWiring.IsTriggerableMechanism(anchor) ? anchor : NativeWiring.FindNearbyDevice(anchor, "switch");
                if (sw == null)
                {
                    Point? pump = NativeWiring.FindNearbyDevice(anchor, "pump");
                    if (pump != null) sw = NativeWiring.FindNearbyDevice(pump.Value, "switch");
                }
                if (sw == null) { reason = "附近未找到连接水泵的开关或拉杆，请用施工魔杖标记水泵开关。"; return null; }
                var inspector = new NativeWiring.CircuitInspector(sw.Value);
                var circuit = inspector.Step(NativeWiring.DefaultSliceBudget, NativeWiring.DefaultVerifySliceBudget);
                if (circuit.HasCombatHazard && !allowCombat)
                { reason = "当前处于后勤助手或禁攻状态，不允许触发连接陷阱或炸药的水泵电路。"; return null; }
                if (circuit.HasNonPumpHazard)
                { reason = "水泵电路连接其他危险装置，请单独检查并明确授权触发机关。"; return null; }
                if (circuit.IsComplete && circuit.Pumps.Count == 0)
                { reason = "该开关未通过真实电线连接到水泵。"; return null; }
                order.circuitInspector = inspector;
                order.inspectedSwitch = sw.Value;
                order.liquidTargets.Add(sw.Value);
                return order;
            }
            case LiquidAction.BuildBasinAndFill:
            {
                Rectangle? box = req.Area is { } a ? new Rectangle(a.X, a.Y, a.Width, a.Height) : selection.Area;
                if (box == null || box.Value.Width < 3 || box.Value.Height < 2)
                { reason = "修建蓄水池请用施工魔杖框选至少 3×2 的选区。"; return null; }
                // Pick any solid plain block in AI inventory (prefer Wood or Stone).
                int matType = FindBasinBlockType(actor);
                if (matType <= 0) { reason = "背包缺少可用于修建蓄水池壁的实心方块（如木材或石块）。"; return null; }
                if (NativeLiquid.FindPourTool(actor, req.Liquid) < 0)
                { reason = $"背包缺少可注水的容器工具（{WiringPolicy.LiquidName(req.Liquid)}桶或无底桶）。"; return null; }

                Rectangle b = box.Value;
                order.basinArea = b;
                order.basinMaterialType = matType;
                // Bottom floor + left wall + right wall
                for (int x = b.Left; x < b.Right; x++) order.basinBlocks.Add(new Point(x, b.Bottom - 1));
                for (int y = b.Bottom - 2; y >= b.Top; y--)
                {
                    order.basinBlocks.Add(new Point(b.Left, y));
                    order.basinBlocks.Add(new Point(b.Right - 1, y));
                }
                for (int y = b.Bottom - 2; y >= b.Top; y--)
                for (int x = b.Left + 1; x < b.Right - 1; x++)
                    order.liquidTargets.Add(new Point(x, y));
                if (order.liquidTargets.Count == 0) { reason = "蓄水池内部没有注水空间。"; return null; }
                return order;
            }
            case LiquidAction.TopUpFishingPond:
            {
                Point? target = req.Target is { } t ? new Point(t.X, t.Y) : selection.Mark ?? FindNearestLiquid(actor, LiquidKind.Water);
                if (target == null) { reason = "附近未找到需要补水的钓鱼池，请先用施工魔杖标记水面。"; return null; }
                if (NativeLiquid.FindPourTool(actor, LiquidKind.Water) < 0)
                { reason = "背包缺少水桶或无底水桶，无法为钓鱼点补水。"; return null; }
                order.pondAnchor = target.Value;
                order.pondTargetTiles = req.TargetAmount > 0 ? req.TargetAmount : 75;
                order.liquidTargets.Add(target.Value);
                return order;
            }
            default:
                return null;
        }
    }

    internal override WorldWorkResult? AdvanceWork(DemoPlayerSystem demo, Func<bool> owns)
    {
        if (!owns()) return new("cancelled", "authorization_lost", "作业授权已失效");
        if (Expired) return new("failed", "deadline", TimeoutReason);
        if (Actor.noBuilding) return new("failed", "no_building", "角色当前禁止建筑或交互操作");
        if (Main.GameUpdateCount < nextActionTick || Main.GameUpdateCount < settleUntilTick) return null;
        if (Actor.itemAnimation > 0 || Actor.itemTime > 0) return null;

        return wiringReq != null ? AdvanceWiring(demo, owns) : AdvanceLiquid(demo, owns);
    }

    private WorldWorkResult? AdvanceWiring(DemoPlayerSystem demo, Func<bool> owns)
    {
        WiringRequest req = wiringReq!;

        // Optional first step: place switch/lever/plate when requested ("在这扇门上接一个控制开关").
        if (switchToPlace is Point swSpot)
        {
            var placeReq = new ConstructionRequest(ConstructionAction.PlaceTile, swSpot, switchItemType);
            int slot = Array.FindIndex(Actor.inventory, 0, WorldChest.InventorySlots, i => WorldChest.Available(i) && i.type == switchItemType);
            if (slot < 0) return new("failed", "missing_switch", "背包已无可用开关或拉杆");
            if (!WorldConstruction.InReach(Actor, placeReq, Actor.inventory[slot]))
            {
                if (Approach(demo, swSpot)) return null;
                return new("failed", "unreachable", $"无法到达开关放置点 ({swSpot.X},{swSpot.Y})");
            }
            demo.Stop();
            var edit = WorldConstruction.Place(Actor, placeReq, Actor.inventory[slot], slot, owns);
            receipts.Add(new { step = "place_switch", swSpot.X, swSpot.Y, edit.Status, edit.Reason });
            if (edit.Status != "succeeded") return new(edit.Status, "switch_place_failed", edit.Reason, edit.Changed);
            changedCount++;
            switchToPlace = null;
            nextActionTick = Main.GameUpdateCount + 8;
            ResetRoute();
            return null;
        }

        // Main wire/actuator/trigger steps
        while (stepIndex < wirePlan.Count)
        {
            Point pt = wirePlan[stepIndex];
            // Skip cells already in target state so we avoid meaningless redundant work.
            if (req.Action is WiringAction.PlaceWire or WiringAction.ConnectPoints or WiringAction.ConnectDeviceToSwitch or WiringAction.ConnectDoorWithSwitch
                && NativeWiring.HasWire(pt, req.Color))
            { stepIndex++; continue; }
            if (req.Action == WiringAction.RemoveWire && !NativeWiring.HasWire(pt, req.Color))
            { stepIndex++; continue; }
            if (req.Action == WiringAction.PlaceActuator && NativeWiring.HasActuator(pt))
            { stepIndex++; continue; }
            if (req.Action == WiringAction.RemoveActuator && !NativeWiring.HasActuator(pt))
            { stepIndex++; continue; }

            int toolSlot = req.Action switch
            {
                WiringAction.PlaceWire or WiringAction.ConnectPoints or WiringAction.ConnectDeviceToSwitch or WiringAction.ConnectDoorWithSwitch
                    => NativeWiring.FindPlacementTool(Actor, req.Color),
                WiringAction.RemoveWire or WiringAction.RemoveActuator => NativeWiring.FindCutterTool(Actor),
                WiringAction.PlaceActuator => NativeWiring.FindActuatorSlot(Actor),
                WiringAction.ToggleActuator => NativeWiring.FindActuationRodSlot(Actor),
                _ => -1
            };
            Item? tool = toolSlot >= 0 ? Actor.inventory[toolSlot] : null;
            if (req.Action != WiringAction.TriggerMechanism && tool == null)
                return new(changedCount > 0 ? "partial" : "failed", "missing_tool", "缺少所需的布线工具或制动器", changedCount > 0);

            if (req.Action == WiringAction.TriggerMechanism)
            {
                if (AdvanceCircuitInspection(pt, req.AllowHazardous, out WorldWorkResult? inspectDone, out var verifiedInspector))
                    return inspectDone;
                if (verifiedInspector == null) return null; // still incrementally inspecting this frame

                if (!Actor.IsInTileInteractionRange(pt.X, pt.Y, TileReachCheckSettings.Simple))
                {
                    if (Approach(demo, pt)) return null;
                    return new(changedCount > 0 ? "partial" : "failed", "unreachable", $"无法到达合法布线/操作站位 ({pt.X},{pt.Y})", changedCount > 0);
                }
                demo.Stop();
                Actor.direction = pt.X * 16 + 8 >= Actor.Center.X ? 1 : -1;
                if (!verifiedInspector.ValidateSnapshot())
                {
                    if (++inspectionRestarts <= MaxInvalidationRestarts)
                    {
                        circuitInspector = new NativeWiring.CircuitInspector(pt);
                        inspectedSwitch = pt;
                        receipts.Add(new { step = "circuit_recheck", pt.X, pt.Y, restart = inspectionRestarts });
                        return null;
                    }
                    return new("failed", "circuit_invalidated", "触发前电路状态再次变化，原检测结果已失效，已安全中止");
                }
                var trigRes = NativeWiring.TriggerMechanism(Actor, pt, req.AllowHazardous, allowCombat, owns,
                    preVerifiedInspector: verifiedInspector);
                receipts.Add(new { pt.X, pt.Y, action = req.Action.ToString(), trigRes.Status, trigRes.Reason, trigRes.Changed, trigRes.AffectedDevices });
                if (trigRes.Status != "succeeded")
                    return new(changedCount > 0 ? "partial" : trigRes.Status, "wiring_step_failed", $"({pt.X}, {pt.Y}) {trigRes.Reason}", changedCount > 0);
                if (trigRes.Changed) changedCount++;
                stepIndex++;
                circuitInspector = null;
                inspectedSwitch = null;
                ResetRoute();
                nextActionTick = Main.GameUpdateCount + 4;
                return null;
            }

            bool inReach = tool != null
                ? NativeWiring.InWireReach(Actor, tool, pt)
                : Actor.IsInTileInteractionRange(pt.X, pt.Y, TileReachCheckSettings.Simple);
            if (!inReach)
            {
                if (Approach(demo, pt)) return null;
                return new(changedCount > 0 ? "partial" : "failed", "unreachable", $"无法到达合法布线/操作站位 ({pt.X},{pt.Y})", changedCount > 0);
            }

            demo.Stop();
            if (toolSlot >= 0) demo.SelectItem(toolSlot);
            Actor.direction = pt.X * 16 + 8 >= Actor.Center.X ? 1 : -1;

            NativeWiring.WireActionResult res = req.Action switch
            {
                WiringAction.PlaceWire or WiringAction.ConnectPoints or WiringAction.ConnectDeviceToSwitch or WiringAction.ConnectDoorWithSwitch
                    => NativeWiring.PlaceWire(Actor, pt, req.Color, toolSlot, owns),
                WiringAction.RemoveWire => NativeWiring.RemoveWire(Actor, pt, req.Color, toolSlot, owns),
                WiringAction.PlaceActuator => NativeWiring.PlaceActuator(Actor, pt, toolSlot, owns),
                WiringAction.RemoveActuator => NativeWiring.RemoveActuator(Actor, pt, toolSlot, owns),
                WiringAction.ToggleActuator => NativeWiring.ToggleActuator(Actor, pt, toolSlot, owns),
                _ => new("failed", "不支持的电路操作")
            };

            receipts.Add(new { pt.X, pt.Y, action = req.Action.ToString(), res.Status, res.Reason, res.Changed, res.WireConsumed, res.ActuatorConsumed });
            if (res.Status != "succeeded")
                return new(changedCount > 0 ? "partial" : res.Status, "wiring_step_failed", $"({pt.X}, {pt.Y}) {res.Reason}", changedCount > 0);

            if (res.Changed) changedCount++;
            wiresUsed += res.WireConsumed;
            actuatorsUsed += res.ActuatorConsumed;
            stepIndex++;
            ResetRoute();
            nextActionTick = Main.GameUpdateCount + 4;
            return null;
        }

        // Verify connectivity incrementally for connect actions (never treat incomplete budget as disconnected).
        if (req.Action is WiringAction.ConnectPoints or WiringAction.ConnectDeviceToSwitch or WiringAction.ConnectDoorWithSwitch &&
            wirePlan.Count >= 2 && !connectivityVerified)
        {
            connectivitySession ??= new NativeWiring.WireConnectivitySession(wirePlan[0], wirePlan[^1], req.Color);
            var conn = connectivitySession.Step(NativeWiring.DefaultSliceBudget, NativeWiring.DefaultVerifySliceBudget);
            if (conn.IsIncomplete) return null;
            if (conn.IsInvalidated)
            {
                if (++connectivityRestarts <= MaxInvalidationRestarts)
                {
                    connectivitySession = new NativeWiring.WireConnectivitySession(wirePlan[0], wirePlan[^1], req.Color);
                    return null;
                }
                return new("partial", "connection_invalidated", "连通性检查期间电路持续变化，无法确认两端连通状态", changedCount > 0);
            }
            if (!conn.IsConnected)
                return new("partial", "connection_unverified", "电线已铺设但确认两端并未连通", changedCount > 0);
            connectivityVerified = true;
            connectivitySession = null;
        }

        // Optional authorized test trigger after wiring (uses incremental inspection first).
        if (triggerAfterConnect is Point triggerPt && !testedAfterConnect)
        {
            if (AdvanceCircuitInspection(triggerPt, req.AllowHazardous, out WorldWorkResult? inspectDone, out var verifiedInspector))
            {
                if (inspectDone != null)
                    return new("partial", "test_blocked", $"已完成布线连通；测试未执行：{inspectDone.Description}", true);
                return null;
            }
            if (verifiedInspector == null) return null;

            if (!Actor.IsInTileInteractionRange(triggerPt.X, triggerPt.Y, TileReachCheckSettings.Simple))
            {
                if (Approach(demo, triggerPt)) return null;
                return new("partial", "test_unreachable", "已完成布线连通，但无法靠近开关进行测试", true);
            }
            demo.Stop();
            if (!verifiedInspector.ValidateSnapshot())
            {
                if (++inspectionRestarts <= MaxInvalidationRestarts)
                {
                    circuitInspector = new NativeWiring.CircuitInspector(triggerPt);
                    inspectedSwitch = triggerPt;
                    return null;
                }
                return new("partial", "test_blocked", "已完成布线连通；测试前电路状态发生变化，原检测结果已失效", true);
            }
            var trigRes = NativeWiring.TriggerMechanism(Actor, triggerPt, req.AllowHazardous, allowCombat, owns,
                preVerifiedInspector: verifiedInspector);
            receipts.Add(new { step = "test_trigger", triggerPt.X, triggerPt.Y, trigRes.Status, trigRes.Reason, trigRes.AffectedDevices });
            testedAfterConnect = true;
            circuitInspector = null;
            inspectedSwitch = null;
            if (trigRes.Status != "succeeded")
                return new("partial", "test_blocked", $"已完成布线连通；测试未执行：{trigRes.Reason}", true);
            return new("succeeded", "wired_and_tested", $"已完成布线连通（耗线 {wiresUsed}）并验证原生触发：{trigRes.Reason}", true);
        }

        string doneMsg = req.Action switch
        {
            WiringAction.RemoveWire => $"已完成拆线，共清理 {changedCount} 格{WiringPolicy.ColorName(req.Color)}",
            WiringAction.PlaceActuator => $"已完成制动器安装，共安装 {changedCount} 格（消耗 {actuatorsUsed}）",
            WiringAction.RemoveActuator => $"已完成制动器拆除，共移除 {changedCount} 格",
            WiringAction.ToggleActuator => "已完成原生致动切换",
            WiringAction.TriggerMechanism => "已通过原生电路触发目标机关",
            _ => $"已完成原生布线连通，共铺设 {changedCount} 格{WiringPolicy.ColorName(req.Color)}（耗线 {wiresUsed}）"
        };
        return new("succeeded", "wiring_complete", doneMsg, changedCount > 0);
    }

    private static string? TransferDestinationError(Player actor, Point dest, LiquidKind kind, bool allowRisk)
    {
        if (!WorldGen.InWorld(dest.X, dest.Y, 3) || !NativeLiquid.CanTargetLiquidCell(dest))
            return "目标位置越界或受阻。";
        Tile tile = Main.tile[dest.X, dest.Y];
        if (tile.LiquidAmount >= 200 || tile.LiquidAmount > 0 && NativeLiquid.ReadKind(tile) != kind)
            return "目标已满或存在不同液体。";
        var safety = NativeLiquid.AssessSafety(actor, dest, null, kind, pouring: true);
        return !allowRisk && !safety.Safe ? safety.Warning : null;
    }

    // A wire can touch any one quadrant. Snapshot the native 2x2 pump once,
    // before TripWire reframes tiles, including unwired cells at both ends.
    private static IEnumerable<Point> PumpCells(Point wired)
    {
        Tile pump = Main.tile[wired.X, wired.Y];
        int x = wired.X - pump.TileFrameX / 18 % 2;
        int y = wired.Y - pump.TileFrameY / 18 % 2;
        return WorldConstruction.Cells(new Rectangle(x, y, 2, 2));
    }

    private static (int Inlet, int Outlet) PumpAmounts(Point[] cells)
    {
        int inlet = 0, outlet = 0;
        foreach (Point p in cells)
        {
            Tile tile = Main.tile[p.X, p.Y];
            if (tile.TileType == TileID.InletPump) inlet += tile.LiquidAmount;
            if (tile.TileType == TileID.OutletPump) outlet += tile.LiquidAmount;
        }
        return (inlet, outlet);
    }

    private WorldWorkResult? AdvanceLiquid(DemoPlayerSystem demo, Func<bool> owns)
    {
        LiquidRequest req = liquidReq!;

        // Combined Basin construction phase before pouring
        if (req.Action == LiquidAction.BuildBasinAndFill && basinBlockIndex < basinBlocks.Count)
        {
            Point pt = basinBlocks[basinBlockIndex];
            var cell = WorldConstruction.Read(pt);
            if (cell.Present && !cell.Actuated && Main.tileSolid[cell.Type] && !Main.tileSolidTop[cell.Type])
            { basinBlockIndex++; return null; }
            int slot = Array.FindIndex(Actor.inventory, 0, WorldChest.InventorySlots, i => WorldChest.Available(i) && i.type == basinMaterialType);
            if (slot < 0) return new(changedCount > 0 ? "partial" : "failed", "missing_basin_blocks", "蓄水池建筑方块已耗尽", changedCount > 0);
            var placeReq = new ConstructionRequest(ConstructionAction.PlaceTile, pt, basinMaterialType) { AllowedArea = basinArea };
            if (!WorldConstruction.InReach(Actor, placeReq, Actor.inventory[slot]))
            {
                if (Approach(demo, pt)) return null;
                return new(changedCount > 0 ? "partial" : "failed", "unreachable", $"无法到达蓄水池施工点 ({pt.X},{pt.Y})", changedCount > 0);
            }
            demo.Stop();
            var edit = WorldConstruction.Place(Actor, placeReq, Actor.inventory[slot], slot, owns);
            if (edit.Status != "succeeded") return new(changedCount > 0 ? "partial" : edit.Status, "basin_place_failed", edit.Reason, changedCount > 0);
            changedCount++;
            basinBlockIndex++;
            ResetRoute();
            nextActionTick = Main.GameUpdateCount + 4;
            return null;
        }

        // Pump operation via real switch trigger (with incremental circuit inspection for large networks).
        if (req.Action == LiquidAction.OperatePump)
        {
            Point sw = liquidTargets[0];
            if (AdvanceCircuitInspection(sw, allowHazardous: false, out WorldWorkResult? inspectDone, out var verifiedInspector))
                return inspectDone;
            if (verifiedInspector == null) return null;

            var report = verifiedInspector.CurrentReport();
            if (report.Pumps.Count == 0)
                return new("failed", "no_connected_pump", "完整检查后确认该开关未通过真实电线连接到水泵");

            if (!Actor.IsInTileInteractionRange(sw.X, sw.Y, TileReachCheckSettings.Simple))
            {
                if (Approach(demo, sw)) return null;
                return new("failed", "unreachable", "无法靠近水泵开关");
            }
            demo.Stop();
            if (!verifiedInspector.ValidateSnapshot())
            {
                if (++inspectionRestarts <= MaxInvalidationRestarts)
                {
                    circuitInspector = new NativeWiring.CircuitInspector(sw);
                    inspectedSwitch = sw;
                    return null;
                }
                return new("failed", "circuit_invalidated", "触发水泵前电路状态持续变化，原检测结果已失效");
            }
            var cells = report.Pumps.SelectMany(PumpCells).Distinct().ToArray();
            var beforePump = PumpAmounts(cells);
            var trig = NativeWiring.TriggerMechanism(Actor, sw, allowHazardous: !report.HasNonPumpHazard, allowCombat, owns,
                preVerifiedInspector: verifiedInspector);
            var afterPump = PumpAmounts(cells);
            int removed = beforePump.Inlet - afterPump.Inlet;
            int added = afterPump.Outlet - beforePump.Outlet;
            receipts.Add(new { step = "pump_trigger", removed, added, sw.X, sw.Y, trig.Status, trig.Reason, trig.AffectedDevices });
            circuitInspector = null;
            inspectedSwitch = null;
            if (trig.Status != "succeeded") return new(trig.Status, "pump_failed", trig.Reason, false);
            liquidOps++;
            if (removed <= 0 || removed != added)
                return new("partial", "pump_unverified", $"已触发开关，未确认液体转移（入口减少 {removed}，出口增加 {added}）。", true);
            return new("succeeded", "pump_operated", $"已通过原生水泵电路执行液体转移（{trig.Reason}）", true);
        }

        // Transfer (scoop at source -> move -> pour at dest)
        if (req.Action == LiquidAction.Transfer && transferSource is Point src && transferDest is Point dst)
        {
            if (filledBucket is not { } bound)
            {
                LiquidKind kind = NativeLiquid.ReadKind(Main.tile[src.X, src.Y]);
                if (kind == LiquidKind.Any) return new(liquidOps > 0 ? "succeeded" : "failed", "source_empty",
                    liquidOps > 0 ? $"源区域液体已转移完毕，共操作 {liquidOps} 次" : "源位置已无液体", liquidOps > 0);
                if (kind != transferKind || !req.AllowRisk && !NativeLiquid.AssessSafety(Actor, src, null, kind, false).Safe)
                    return new("failed", "source_changed", "源液体或安全条件已变化，未装取。");
                if (TransferDestinationError(Actor, dst, kind, req.AllowRisk) is { } error)
                    return new("failed", "destination_changed", error);
                int bucketSlot = NativeLiquid.FindScoopOrDrainTool(Actor, kind, preferBucketForTransfer: true);
                if (bucketSlot < 0) return new(liquidOps > 0 ? "partial" : "failed", "missing_bucket", "背包缺少空桶", liquidOps > 0);
                if (!NativeMining.InItemRange(Actor, Actor.inventory[bucketSlot], src.X, src.Y))
                {
                    if (Approach(demo, src)) return null;
                    return new(liquidOps > 0 ? "partial" : "failed", "unreachable", "无法接近液体源位置", liquidOps > 0);
                }
                demo.Stop();
                int[] before = Actor.inventory.Take(WorldChest.InventorySlots)
                    .Select(i => NativeLiquid.IsSinglePourBucket(i.type, kind) ? i.stack : 0).ToArray();
                var res = NativeLiquid.ExecuteNativeBucket(Actor, src, bucketSlot, pouring: false, owns);
                receipts.Add(new { step = "transfer_scoop", src.X, src.Y, res.Status, res.Reason, res.DeltaLiquid });
                if (res.Status != "succeeded") return new(liquidOps > 0 ? "partial" : res.Status, "scoop_failed", res.Reason, liquidOps > 0);
                liquidOps++;
                for (int i = 0; i < before.Length; i++)
                {
                    Item item = Actor.inventory[i];
                    if (!WorldChest.Available(item) || !NativeLiquid.IsSinglePourBucket(item.type, kind) ||
                        item.stack != before[i] + 1) continue;
                    if (filledBucket != null) return new("partial", "ambiguous_bucket", "无法唯一确认满桶，已停止转移。", true);
                    filledBucket = (i, item, item.stack);
                }
                if (filledBucket == null || res.DeltaLiquid >= 0)
                    return new("partial", "unverified_scoop", "无法确认装取及满桶变化，已停止转移。", true);
                ResetRoute();
                settleUntilTick = Main.GameUpdateCount + 8;
                return null;
            }
            else
            {
                int filledSlot = bound.Slot;
                Item item = Actor.inventory[filledSlot];
                if (!ReferenceEquals(item, bound.Item) || !WorldChest.Available(item) ||
                    item.stack != bound.Stack || !NativeLiquid.IsSinglePourBucket(item.type, transferKind))
                    return new("partial", "bucket_changed", "装取的满桶已变化，未倒入。", true);
                if (TransferDestinationError(Actor, dst, transferKind, req.AllowRisk) is { } error)
                    return new("partial", "destination_changed", error + "，未倒入。", true);
                if (!NativeMining.InItemRange(Actor, Actor.inventory[filledSlot], dst.X, dst.Y))
                {
                    if (Approach(demo, dst)) return null;
                    return new("partial", "unreachable", "已装取液体，但无法接近目标倒入位置", true);
                }
                demo.Stop();
                var res = NativeLiquid.ExecuteNativeBucket(Actor, dst, filledSlot, pouring: true, owns);
                receipts.Add(new { step = "transfer_pour", dst.X, dst.Y, res.Status, res.Reason, res.DeltaLiquid });
                if (res.Status != "succeeded") return new("partial", "pour_failed", res.Reason, true);
                liquidOps++;
                if (res.DeltaLiquid <= 0 || NativeLiquid.ReadKind(Main.tile[dst.X, dst.Y]) != transferKind)
                    return new("partial", "unverified_pour", "已使用满桶，未确认目标液体增加。", true);
                filledBucket = null;
                ResetRoute();
                return new("succeeded", "liquid_transferred", $"已完成原生桶装液体转移（共 {liquidOps} 次容器操作）", true);
            }
        }

        // Top up fishing pond: check real water count iteratively
        if (req.Action == LiquidAction.TopUpFishingPond && pondAnchor is Point pAnchor)
        {
            var scanArea = new Rectangle(Math.Max(3, pAnchor.X - 12), Math.Max(3, pAnchor.Y - 4), 25, 14);
            var (waterTiles, _) = NativeLiquid.MeasureAreaLiquid(scanArea, LiquidKind.Water);
            if (waterTiles >= pondTargetTiles)
                return new("succeeded", "pond_topped_up", $"钓鱼池水量已达标（当前实测 {waterTiles} 格，本次注水 {liquidOps} 次）", liquidOps > 0);
            int pourSlot = NativeLiquid.FindPourTool(Actor, LiquidKind.Water);
            if (pourSlot < 0)
                return new(liquidOps > 0 ? "partial" : "failed", "out_of_water_buckets",
                    $"水桶已用完，当前实测水量 {waterTiles}/{pondTargetTiles} 格（本次已注水 {liquidOps} 次）", liquidOps > 0);
            Point pourPt = FindPourSpotInPond(pAnchor);
            if (!NativeMining.InItemRange(Actor, Actor.inventory[pourSlot], pourPt.X, pourPt.Y))
            {
                if (Approach(demo, pourPt)) return null;
                return new(liquidOps > 0 ? "partial" : "failed", "unreachable", "无法接近钓鱼池注水位置", liquidOps > 0);
            }
            demo.Stop();
            var res = NativeLiquid.ExecuteNativeBucket(Actor, pourPt, pourSlot, pouring: true, owns);
            receipts.Add(new { step = "pond_pour", pourPt.X, pourPt.Y, res.Status, res.DeltaLiquid, waterTiles });
            if (res.Status != "succeeded")
                return new(liquidOps > 0 ? "partial" : res.Status, "pond_pour_failed", res.Reason, liquidOps > 0);
            liquidOps++;
            // Wait briefly for native liquid settling before re-evaluating pond size.
            settleUntilTick = Main.GameUpdateCount + 12;
            if (liquidOps >= 120)
                return new("partial", "pond_op_budget", $"已达到单轮注水上限（{liquidOps} 次），当前实测 {waterTiles} 格", true);
            return null;
        }

        // Scoop / Pour / FillArea / DrainArea
        bool pouring = req.Action is LiquidAction.Pour or LiquidAction.FillArea or LiquidAction.BuildBasinAndFill;
        while (stepIndex < liquidTargets.Count)
        {
            Point pt = liquidTargets[stepIndex];
            Tile tile = Main.tile[pt.X, pt.Y];
            if (pouring && (!NativeLiquid.CanTargetLiquidCell(pt) || tile.LiquidAmount >= 200))
            { stepIndex++; continue; }
            if (!pouring && tile.LiquidAmount == 0)
            { stepIndex++; continue; }

            LiquidKind cellKind = pouring ? (req.Liquid == LiquidKind.Any ? LiquidKind.Water : req.Liquid) : NativeLiquid.ReadKind(tile);
            int toolSlot = pouring
                ? NativeLiquid.FindPourTool(Actor, cellKind)
                : NativeLiquid.FindScoopOrDrainTool(Actor, cellKind, preferBucketForTransfer: req.Action == LiquidAction.Scoop);
            if (toolSlot < 0)
            {
                string msg = pouring ? $"缺少更多可注入{WiringPolicy.LiquidName(cellKind)}的容器" : $"缺少可清理{WiringPolicy.LiquidName(cellKind)}的吸收绵或空桶";
                return new(liquidOps > 0 ? "partial" : "failed", "missing_liquid_tool", $"{msg}（已完成 {liquidOps} 次操作）", liquidOps > 0);
            }
            if (!NativeMining.InItemRange(Actor, Actor.inventory[toolSlot], pt.X, pt.Y))
            {
                if (Approach(demo, pt)) return null;
                return new(liquidOps > 0 ? "partial" : "failed", "unreachable", $"无法到达液体作业位置 ({pt.X},{pt.Y})", liquidOps > 0);
            }
            demo.Stop();
            var res = NativeLiquid.ExecuteNativeBucket(Actor, pt, toolSlot, pouring, owns);
            receipts.Add(new { pt.X, pt.Y, pouring, res.Status, res.Reason, res.DeltaLiquid, res.CreatedMergeTile });
            if (res.Status != "succeeded")
                return new(liquidOps > 0 ? "partial" : res.Status, "liquid_step_failed", $"({pt.X}, {pt.Y}) {res.Reason}", liquidOps > 0);

            liquidOps++;
            stepIndex++;
            ResetRoute();
            // Step-by-step settlement window for native Liquid.UpdateLiquid flow before evaluating next cell.
            settleUntilTick = Main.GameUpdateCount + 10;
            return null;
        }

        string summary = req.Action switch
        {
            LiquidAction.BuildBasinAndFill => $"已完成蓄水池修筑（放置 {changedCount} 块）并注液 {liquidOps} 次",
            LiquidAction.DrainArea => $"已完成区域排水/吸液，共通过原生工具操作 {liquidOps} 次",
            LiquidAction.FillArea => $"已完成区域注液，共通过原生容器注入 {liquidOps} 次",
            LiquidAction.Scoop => $"已通过原生容器装取液体（{liquidOps} 次）",
            _ => $"已通过原生容器放出液体（{liquidOps} 次）"
        };
        return new("succeeded", "liquid_complete", summary, liquidOps > 0 || changedCount > 0);
    }

    // Advances the incremental circuit inspector for a switch target.
    // Returns true if the order should terminate immediately with terminalResult;
    // returns false with verifiedInspector == null if inspection is still in progress (yield tick);
    // returns false with verifiedInspector != null when inspection passed and triggering is authorized.
    private bool AdvanceCircuitInspection(Point sw, bool allowHazardous,
        out WorldWorkResult? terminalResult, out NativeWiring.CircuitInspector? verifiedInspector)
    {
        terminalResult = null;
        verifiedInspector = null;

        if (circuitInspector == null || inspectedSwitch != sw)
        {
            circuitInspector = new NativeWiring.CircuitInspector(sw);
            inspectedSwitch = sw;
        }

        NativeWiring.CircuitReport report = circuitInspector.IsComplete
            ? circuitInspector.CurrentReport()
            : circuitInspector.Step(NativeWiring.DefaultSliceBudget, NativeWiring.DefaultVerifySliceBudget);

        if (liquidReq?.Action == LiquidAction.OperatePump)
            allowHazardous = !report.HasNonPumpHazard;

        var decision = WiringPolicy.EvaluateMechanismTrigger(
            report.Status, report.IsComplete, report.HasCombatHazard, report.HasHazardous,
            allowHazardous, allowCombat, canContinueInspection: true);

        switch (decision)
        {
            case MechanismTriggerDecision.ContinueInspection:
                return false;
            case MechanismTriggerDecision.RestartInspection:
                if (++inspectionRestarts <= MaxInvalidationRestarts)
                {
                    receipts.Add(new { step = "circuit_invalidated_restart", sw.X, sw.Y, reason = report.InvalidationReason, restart = inspectionRestarts });
                    circuitInspector = new NativeWiring.CircuitInspector(sw);
                    inspectedSwitch = sw;
                    return false;
                }
                terminalResult = new("failed", "circuit_invalidated",
                    $"检查期间电路持续被修改（{report.InvalidationReason ?? "拓扑变化"}），原结果已失效，已安全中止");
                return true;
            case MechanismTriggerDecision.DenyCombatRestriction:
                terminalResult = new("failed", "logistics_combat_hazard",
                    "当前角色处于禁攻或后勤模式，不允许触发连接陷阱或炸药的电路");
                return true;
            case MechanismTriggerDecision.DenyIncompleteLogistics:
                terminalResult = new("failed", "incomplete_circuit_logistics",
                    "电路检查尚未完成，后勤或禁攻模式下禁止将其视为安全电路");
                return true;
            case MechanismTriggerDecision.RequireConfirmation:
                terminalResult = new("failed", "hazard_confirmation_required",
                    report.HasHazardous
                        ? $"该电路连接了带明显副作用的装置（{NativeWiring.DescribeHazards(report)}），请在指令中明确授权触发（例如「授权触发」或「启动机关」）"
                        : "电路风险检查尚未完成，请在确认安全后明确授权触发");
                return true;
            case MechanismTriggerDecision.AllowTrigger:
                verifiedInspector = circuitInspector;
                return false;
            default:
                terminalResult = new("failed", "circuit_invalidated", "电路检测结果无效，已中止触发");
                return true;
        }
    }

    private bool Approach(DemoPlayerSystem demo, Point target)
    {
        approaches ??= FindStandingPositions(target).Distinct().OrderBy(f => Vector2.DistanceSquared(f, Actor.Bottom)).Take(10).ToArray();
        while (approachIdx < approaches.Length)
        {
            if (approachDeadline == 0) approachDeadline = Main.GameUpdateCount + 240;
            Vector2 feet = approaches[approachIdx];
            if (Main.GameUpdateCount < approachDeadline && TerrainRoute.Standable(Actor, feet) &&
                route.Advance(demo, Actor, feet, findDetour: true) == RouteProgress.Moving)
                return true;
            demo.Stop();
            route.Clear();
            approachDeadline = 0;
            approachIdx++;
        }
        return false;
    }

    private IEnumerable<Vector2> FindStandingPositions(Point target)
    {
        Vector2 center = target.ToWorldCoordinates();
        foreach (int dx in new[] { -64, -48, -32, -16, 16, 32, 48, 64 })
        foreach (int dy in new[] { -48, -16, 16, 48 })
        {
            Vector2 feet = LocalTerrain.GroundNear(center + new Vector2(dx, dy));
            if (Math.Abs(feet.Y - center.Y) <= 112 && TerrainRoute.Standable(Actor, feet))
                yield return feet;
        }
    }

    private static Point? FindSwitchSpotNear(Player actor, Point device, int switchItemType)
    {
        Item sample = new(switchItemType);
        foreach (int dx in new[] { -2, 2, -1, 1, -3, 3 })
        foreach (int dy in new[] { 0, -1, 1, -2 })
        {
            Point pt = new(device.X + dx, device.Y + dy);
            if (!WorldGen.InWorld(pt.X, pt.Y, 4)) continue;
            if (WorldConstruction.Read(pt).Present) continue;
            var req = new ConstructionRequest(ConstructionAction.PlaceTile, pt, switchItemType);
            if (WorldConstruction.PlacementSupportFailure(req, sample) == null &&
                TileObject.CanPlace(pt.X, pt.Y, sample.createTile, sample.placeStyle, 1, out _))
                return pt;
        }
        return null;
    }

    private static Point? FindNearestLiquid(Player actor, LiquidKind filter)
    {
        Point c = actor.Center.ToTileCoordinates();
        int nativeId = NativeLiquid.ToNativeLiquidId(filter);
        Point? best = null;
        int bestDist = int.MaxValue;
        for (int dx = -16; dx <= 16; dx++)
        for (int dy = -10; dy <= 10; dy++)
        {
            int x = c.X + dx, y = c.Y + dy;
            if (!WorldGen.InWorld(x, y, 3)) continue;
            Tile t = Main.tile[x, y];
            if (t.LiquidAmount == 0) continue;
            if (filter != LiquidKind.Any && t.LiquidType != nativeId) continue;
            int d = Math.Abs(dx) + Math.Abs(dy);
            if (d < bestDist) { bestDist = d; best = new Point(x, y); }
        }
        return best;
    }

    private static Point FindPourSpotInPond(Point anchor)
    {
        for (int dy = -3; dy <= 2; dy++)
        {
            Point pt = new(anchor.X, anchor.Y + dy);
            if (WorldGen.InWorld(pt.X, pt.Y, 3) && NativeLiquid.CanTargetLiquidCell(pt) && Main.tile[pt.X, pt.Y].LiquidAmount < 200)
                return pt;
        }
        return anchor;
    }

    private static int FindBasinBlockType(Player actor)
    {
        int[] preferred = [ItemID.Wood, ItemID.StoneBlock, ItemID.GrayBrick, ItemID.DirtBlock];
        foreach (int id in preferred)
            if (actor.inventory.Take(WorldChest.InventorySlots).Any(i => WorldChest.Available(i) && i.type == id))
                return id;
        for (int i = 0; i < WorldChest.InventorySlots; i++)
        {
            Item it = actor.inventory[i];
            if (WorldChest.Available(it) && it.consumable && it.createTile >= TileID.Dirt &&
                Main.tileSolid[it.createTile] && !Main.tileSolidTop[it.createTile] && !Main.tileFrameImportant[it.createTile] &&
                !TileID.Sets.Falling[it.createTile])
                return it.type;
        }
        return 0;
    }

    internal override object Evidence(WorldWorkResult result) => new
    {
        id, kind = Kind, status = result.Status, reason = result.Description,
        changed = changedCount, wiresUsed, actuatorsUsed, liquidOps,
        stepsDone = stepIndex, totalSteps = wiringReq != null ? wirePlan.Count : liquidTargets.Count,
        receipts = receipts.TakeLast(64).ToArray()
    };
}
