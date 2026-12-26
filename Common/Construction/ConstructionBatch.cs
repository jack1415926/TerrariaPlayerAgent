using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.ObjectData;

namespace TerrariaPlayerAgent.Common;

// A finite list of authorized cells. Only ConstructionOrder commits an edit.
internal sealed class ConstructionBatch : WorldWorkOrder
{
    private const string CraftPermissionHint = "本单只使用已有成品。若要按原生配方补料，请在施工指令末尾加「，允许制作」";
    private readonly string id;
    private readonly Rectangle area;
    private readonly bool house;
    private readonly bool craftAllowed;
    private readonly List<ConstructionRequest> steps = [];
    private readonly List<object> receipts = [];
    private CraftBatchOrder? supply;
    private int index, changed, used, deferred;
    private bool reorder;
    private bool supplied;
    private object? materials;
    private string? housing;
    private bool checkedHouse;
    internal Point? Target => index < steps.Count ? steps[index].Target : null;
    internal ConstructionOrder? Current { get; private set; }
    internal ulong NextEdit { get; private set; }
    internal string Estimate { get; private set; } = "";
    internal override string Kind => "construction";
    internal override string Activity => $"施工 {index}/{steps.Count}，已耗 {used}，{supply?.Activity ?? Current?.Activity ?? "复核"}";
    internal override string TimeoutReason => "批量施工达到总时限";
    internal override void ResetRoute()
    {
        Current?.ResetRoute();
        supply?.ResetRoute();
    }

    private ConstructionBatch(string id, Player actor, Rectangle area, bool house, bool craftAllowed, ulong next) : base(actor, 54000)
    {
        this.id = id;
        this.area = area;
        this.house = house;
        this.craftAllowed = craftAllowed;
        NextEdit = next;
    }

    internal static ConstructionBatch? Plan(string id, Player actor, Rectangle area, string task, ulong next,
        WorldChest[] boxes, MagicNetwork? network, bool craft, out string reason)
    {
        bool house = task is "建木屋" or "建造一个基础木屋" or "建造木屋";
        var plan = new ConstructionBatch(id, actor, area, house, craft, next);
        reason = "选区或施工目标无效";
        if (!WorldConstruction.InBounds(area) || area.Width is < 1 or > 80 || area.Height is < 1 or > 16 ||
            area.Width * area.Height > 320) return null;
        string? error = house ? plan.House() : plan.Fill(task);
        if (error != null) { reason = error; return null; }
        foreach (var r in plan.steps)
        {
            if (r.ItemType > 0)
            {
                if (!WorldConstruction.CanUse(r, ContentSamples.ItemsByType[r.ItemType]))
                { reason = "不支持这种材料的原生放置行为"; return null; }
            }
            else if (!actor.inventory.Take(50).Any(i => WorldConstruction.CanUse(r, i)))
            { reason = r.Action == ConstructionAction.RemoveWall ? "需要可用的锤子" : "需要可用的镐"; return null; }
        }
        var needs = plan.steps.Where(r => r.ItemType > 0 && !Matches(r)).GroupBy(r => r.ItemType)
            .Select(g => new CraftPlan.Target(g.Key, g.Count())).OrderBy(t => t.Type == ItemID.Wood).ToArray();
        plan.Estimate = string.Join("、", needs.Select(t => $"{Lang.GetItemNameValue(t.Type)}×{t.Count}"));
        int Missing(CraftPlan.Target t) => t.Count - actor.inventory.Take(50)
            .Where(i => i.type == t.Type && WorldChest.Available(i)).Sum(i => i.stack);
        var gaps = needs.Where(t => Missing(t) > 0).ToArray();
        if (gaps.Length > 0)
        {
            if (!craft && boxes.Length == 0 && network == null)
            {
                reason = "背包缺少 " + string.Join("、", gaps.Select(t => $"{Lang.GetItemNameValue(t.Type)}×{Missing(t)}")) +
                    "。" + CraftPermissionHint;
                return null;
            }
            plan.supply = new(id, actor, needs, boxes, null, null, false, false, !craft, network, replenish: true);
            plan.supply.BindChild(Guid.NewGuid().ToString("N"), id, plan.Deadline);
        }
        return plan;
    }

    private void Place(Point p, int type, bool wall = false) =>
        steps.Add(new(wall ? ConstructionAction.PlaceWall : ConstructionAction.PlaceTile, p, type) { AllowedArea = area });

    private string? House()
    {
        if (area.Width is < 12 or > 18 || area.Height is < 6 or > 7)
            return "木屋外框请选择宽 12–18 格、高 6–7 格";
        int left = area.Left, right = area.Right - 1, floor = area.Bottom - 1;
        for (int x = left; x <= right; x++)
        {
            Point p = new(x, floor);
            var tile = WorldConstruction.Read(p);
            if (!tile.Present) Place(p, ItemID.Wood);
            else if (!Foundation(p)) return "地基需要完整实心方块或可铺木材的空格";
        }
        for (int y = floor - 1; y > area.Top; y--)
            Place(new(right, y), ItemID.Wood);
        for (int x = right; x >= left; x--) Place(new(x, area.Top), ItemID.Wood);
        for (int y = area.Top + 1; y < floor - 3; y++) Place(new(left, y), ItemID.Wood);
        for (int y = floor - 1; y > area.Top; y--)
        for (int x = left + 1; x < right; x++) Place(new(x, y), ItemID.WoodWall, true);

        void Furniture(int x, int bottom, int type)
        {
            var item = new Item(type);
            var data = TileObjectData.GetTileData(item.createTile, item.placeStyle);
            Place(data == null ? new(x, bottom) : new(x + data.Origin.X, bottom - data.Height + 1 + data.Origin.Y), type);
        }
        Furniture(right - 3, floor - 1, ItemID.WorkBench);
        Furniture(right - 4, floor - 1, ItemID.WoodenChair);
        Furniture(right - 1, floor - 2, ItemID.Torch);
        Furniture(left, floor - 1, ItemID.WoodenDoor);
        foreach (var r in steps)
        {
            var cell = WorldConstruction.Read(r.Target);
            if ((r.Action == ConstructionAction.PlaceWall ? cell.Wall != 0 : cell.Present) && !Matches(r))
                return $"模板位置 ({r.Target.X}, {r.Target.Y}) 有其他材料，未授权拆除";
        }
        return null;
    }

    private static bool Foundation(Point p) => WorldConstruction.Read(p) is { Present: true, Actuated: false, Shape: 0 } c &&
        Main.tileSolid[c.Type] && !Main.tileSolidTop[c.Type];

    private string? Fill(string task)
    {
        task = ConstructionArea.NormalizeBatchTask(task);
        if (task == "摆放桌椅")
        {
            if (area.Width < 3 || area.Height < 2) return "桌椅至少需要 3×2 的室内净空";
            Place(new(area.Left, area.Bottom - 1), ItemID.WorkBench);
            Place(new(area.Left + 2, area.Bottom - 1), ItemID.WoodenChair);
            return null;
        }
        int type = task switch
        {
            "铺满木墙" => ItemID.WoodWall, "搭桥" or "铺设平台" => ItemID.WoodPlatform,
            "铺设木材" => ItemID.Wood, "放置绳索" => ItemID.Rope, "拆除泥土" or "泥土换木材" or "拆除背景墙" => 0,
            _ => -1
        };
        if (type < 0 && task.StartsWith("铺满 ", StringComparison.Ordinal) && CraftingRequest.ResolveItem(task[3..].Trim()) is [int item])
            type = item;
        if (type < 0) return $"无法识别施工方案「{task}」。可用「搭桥」或「搭平台」铺设单行平台桥";
        if (task == "搭桥" && area.Height != 1 || task == "放置绳索" && area.Width != 1)
            return "桥请选择单行，绳索请选择单列";
        Item? sample = type > 0 ? new Item(type) : null;
        bool wall = sample?.createWall > 0;
        if (sample != null && (!sample.consumable || !wall && sample.createTile < TileID.Dirt ||
            !wall && WorldConstruction.Furniture(sample.createTile) && sample.createTile != TileID.Platforms))
            return "批量铺设仅接受单格建材";
        reorder = task != "泥土换木材";
        bool fromRight = Actor.Center.X > area.Center.X * 16;
        if (task == "搭桥")
        {
            // Start at the supported bank if only one end is connected.
            bool Bank(int x) => WorldConstruction.Read(new Point(x, area.Top)) is { Present: true, Actuated: false } edge &&
                (Main.tileSolid[edge.Type] || Main.tileSolidTop[edge.Type]);
            if (Bank(area.Left - 1) != Bank(area.Right)) fromRight = Bank(area.Right);
        }
        var cells = WorldConstruction.Cells(area).OrderBy(p => type == ItemID.Rope ? p.Y : -p.Y)
            .ThenBy(p => fromRight ? -p.X : p.X);
        foreach (Point p in cells)
        {
            var cell = WorldConstruction.Read(p);
            if (type > 0) Place(p, type, wall);
            else if (task == "拆除背景墙")
            {
                if (cell.Wall != 0) steps.Add(new(ConstructionAction.RemoveWall, p) { AllowedArea = area, ExpectedType = cell.Wall });
            }
            else if (cell.Present && cell.Type == TileID.Dirt)
            {
                steps.Add(new(ConstructionAction.RemoveTile, p, TargetKind: "方块") { AllowedArea = area, ExpectedType = TileID.Dirt });
                if (task == "泥土换木材") Place(p, ItemID.Wood);
            }
        }
        return steps.Count == 0 ? "区域内无对应目标" : null;
    }

    private static bool Matches(ConstructionRequest r)
    {
        var c = WorldConstruction.Read(r.Target);
        if (r.Action == ConstructionAction.RemoveTile) return !c.Present;
        if (r.Action == ConstructionAction.RemoveWall) return c.Wall == 0;
        Item item = ContentSamples.ItemsByType[r.ItemType];
        if (r.Action == ConstructionAction.PlaceWall) return c.Wall == item.createWall;
        if (!c.Present || c.Actuated || c.Type != item.createTile) return false;
        if (!Main.tileFrameImportant[c.Type]) return c.Shape == 0;
        var footprint = WorldConstruction.ExistingFootprint(r.Target);
        return r.AllowedArea!.Value.Contains(footprint) && WorldConstruction.Cells(footprint).All(p =>
            WorldConstruction.Read(p) is { Present: true, Actuated: false } t && t.Type == c.Type &&
            TileObjectData.GetTileStyle(Main.tile[p.X, p.Y]) == item.placeStyle);
    }

    internal override WorldWorkResult? AdvanceWork(DemoPlayerSystem demo, Func<bool> owns)
    {
        if (!owns() || Expired) return new("cancelled", "authorization_lost", "施工授权失效");
        if (supply != null)
        {
            if (supply.AdvanceWork(demo, owns) is not { } outcome) return null;
            var result = supply.ConfirmOutcome(outcome);
            materials = supply.Evidence(result);
            supplied = result.Committed == true;
            supply = null;
            if (!craftAllowed && result.ReasonCode == "material_gap")
                result = result with { Description = result.Description.TrimEnd('。') + "。" + CraftPermissionHint };
            return result.Status == "succeeded" ? null : result;
        }
        if (index == steps.Count)
        {
            if (steps.AsEnumerable().Reverse().DistinctBy(r => (r.Target, Wall: r.Action == ConstructionAction.PlaceWall)).Any(r => !Matches(r)))
                return new("failed", "changed", "已施工目标发生变化");
            if (!house) return new("succeeded", "complete", "批量施工完成");
            for (int x = area.Left; x < area.Right; x++)
                if (!Foundation(new(x, area.Bottom - 1))) return new("failed", "foundation", "地基发生变化");
            housing = CheckHousing();
            checkedHouse = true;
            return housing == null ? new("succeeded", "housing_valid", "结构完成，原生住房检查通过，未指派 NPC") :
                new("partial", "housing_failed", $"结构完成，住房检查未通过，{housing}");
        }
        var request = steps[index];
        if (Matches(request))
        {
            if (Current != null) demo.Stop();
            Current = null;
            index++;
            deferred = 0;
            return null;
        }
        if (Current == null)
        {
            // One probe per tick. Rotate only independent actions before any native call.
            if (reorder && deferred < steps.Count - index - 1 &&
                (request.Action == ConstructionAction.RemoveWall && !Player.CanPlayerSmashWall(request.Target.X, request.Target.Y) ||
                 request.ItemType > 0 && WorldConstruction.PlacementSupportFailure(request,
                     ContentSamples.ItemsByType[request.ItemType]) != null))
            {
                steps.RemoveAt(index);
                steps.Add(request);
                deferred++;
                return null;
            }
            Current = ConstructionOrder.Prepare(id, Actor, request, NextEdit, out string? error);
            if (Current == null) return new("failed", "blocked", $"({request.Target.X}, {request.Target.Y}) {error}");
            Current.BindChild(Guid.NewGuid().ToString("N"), id, Deadline);
        }
        if (Current.Advance(demo, owns) is not { } edit) return null;
        NextEdit = Current.NextEdit;
        receipts.Add(Current.Snapshot(edit));
        used += edit.Used;
        if (edit.Changed) changed++;
        Current = null;
        if (edit.Status != "succeeded") return new(edit.Status, "edit_incomplete", $"({request.Target.X}, {request.Target.Y}) {edit.Reason}",
            edit.Status == "unknown" ? null : edit.Changed);
        index++;
        deferred = 0;
        return null;
    }

    private string? CheckHousing()
    {
        // These diagnostics are private in 2026.10.3.1. Read only during this synchronous check.
        static bool Flag(string name) => typeof(WorldGen).GetField(name, System.Reflection.BindingFlags.Static |
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)?.GetValue(null) is true;
        if (!WorldGen.StartRoomCheck(area.Left + 2, area.Bottom - 3)) return WorldGen.roomCheckFailureReason.ToString();
        if (!WorldGen.RoomNeeds(NPCID.Guide))
            return "缺少" + string.Join("、", new[] { Flag("roomChair") ? "" : "座椅", Flag("roomTable") ? "" : "桌面",
                Flag("roomTorch") ? "" : "光源", Flag("roomDoor") ? "" : "入口" }.Where(s => s != ""));
        WorldGen.ScoreRoom(-1, NPCID.Guide);
        return Flag("roomEvil") ? "附近邪恶环境" : Flag("roomOccupied") ? "房间已被占用" :
            WorldGen.hiScore <= 0 ? "没有合法居住点" : null;
    }

    internal override WorldWorkResult ConfirmOutcome(WorldWorkResult result)
    {
        bool progress = changed > 0 || supplied || supply?.ConfirmOutcome(result).Committed == true;
        return result with { Status = result.Status == "failed" && progress ? "partial" : result.Status,
            Description = $"{result.Description}，完成 {index}/{steps.Count}，耗材 {used}",
            Committed = result.Committed == null ? null : progress, Evidence = Evidence(result) };
    }

    internal override object Evidence(WorldWorkResult result) => new { id, status = result.Status, reason = result.Description, index, total = steps.Count, changed, used,
        housingChecked = checkedHouse, housing, craftAllowed, materials = materials ?? supply?.Evidence(result),
        receipts = result.Status == "running" ? null : receipts.ToArray(), current = Current?.Snapshot() };
}
