using System;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace TerrariaPlayerAgent.Common;

public sealed partial class MultiplayerTasks
{
    internal FishingOrder? ActiveFishingOrder(Player player) =>
        worldWork is { Order: FishingOrder fishing } work && ReferenceEquals(fishing.Actor, player) &&
        work.Authorized() ? fishing : null;

    internal FishingOrder? UsingFishing(Player player, Item item) =>
        worldWork is { Order: FishingOrder fishing } work && !workPause.Active && survivalUse == null &&
        fishing.Using(Demo, player, item) && work.Authorized() ? fishing : null;

    internal void PrepareFishing(Player player) =>
        UsingFishing(player, player.HeldItem)?.Prepare(Demo, player);

    private static object DescribeFishingFact(Player actor)
    {
        var p = FishingInspector.Inspect(actor);
        return new
        {
            hasRod = p.BestRod != null,
            rod = p.BestRod?.Name,
            hasBait = p.ActiveBait != null,
            bait = p.ActiveBait?.Name,
            baitCount = p.ActiveBait?.Stack ?? 0,
            effectivePower = p.EffectivePower,
            canFishInWater = p.CanFishInWater,
            canFishInHoney = p.CanFishInHoney,
            canFishInLava = p.CanFishInLava,
            blockingReason = p.BlockingReason
        };
    }

    private bool? QueueFishing(string original, string normalized, int sender, Player actor,
        IntentSelection selection, out string message, out bool unresolved)
    {
        unresolved = false;
        message = "";
        FishingRequest? request = FishingPolicy.TryParse(original, normalized, out string? parseError);
        if (request == null)
        {
            if (parseError != null)
            {
                message = $"[TPA] {parseError}";
                return false;
            }
            return null;
        }

        if (request.IsQuery)
        {
            message = request.IsAnglerQuest
                ? FishingInspector.DescribeAnglerQuest(actor)
                : FishingInspector.DescribeStatus(actor);
            return true;
        }

        if (!CanOrderChest(sender, actor))
        {
            message = "[TPA] 请在你和队友都存活时下达钓鱼任务。";
            return false;
        }

        return StartValidatedFishingOrder(original, sender, actor, request, selection, out message, out unresolved);
    }

    private bool StartValidatedFishingOrder(
        string originalText,
        int sender,
        Player actor,
        FishingRequest request,
        IntentSelection selection,
        out string message,
        out bool unresolved)
    {
        unresolved = false;
        message = "";

        // 1. Inspect native fishing equipment, bait, effective power, and liquid capabilities.
        var profile = FishingInspector.Inspect(actor, request.PreferredRodName);
        if (profile.BlockingReason != null)
        {
            message = $"[TPA] 无法开始钓鱼：{profile.BlockingReason}。";
            return false;
        }

        // 2. Resolve specific target item if requested (e.g., "木匣", "鲈鱼", mod fish, or today's angler quest fish).
        int targetItemType = 0;
        string? resolvedTargetName = null;
        if (request.IsAnglerQuest)
        {
            var quest = FishingInspector.InspectAnglerQuest(actor);
            if (!quest.HasAngler)
            {
                message = "[TPA] 无法钓取任务鱼：当前世界还没有渔夫 NPC。";
                return false;
            }
            if (quest.Finished)
            {
                message = $"[TPA] 无法钓取任务鱼：今日渔夫任务（{quest.ItemName}）已完成，需等到明天凌晨 4:30 刷新。";
                return false;
            }
            if (quest.ItemType <= ItemID.None)
            {
                message = "[TPA] 无法钓取任务鱼：当前未读取到今日渔夫任务目标。";
                return false;
            }
            targetItemType = quest.ItemType;
            resolvedTargetName = quest.ItemName;
        }
        else if (request.Mode == FishingGoalMode.SpecificItem)
        {
            string rawName = request.TargetItemName ?? "";
            int[] resolved = CraftingRequest.ResolveItem(rawName);
            if (resolved.Length == 0)
            {
                unresolved = true;
                message = $"[TPA] 无法识别要钓取的物品「{rawName}」，请写游戏内完整名称（如「木匣」「鲈鱼」）。";
                return false;
            }
            if (resolved.Length > 1)
            {
                unresolved = true;
                message = $"[TPA] 「{rawName}」匹配到多个物品：{string.Join("、", resolved.Take(6).Select(WeaponName))}，请写完整名称。";
                return false;
            }
            targetItemType = resolved[0];
            resolvedTargetName = WeaponName(targetItemType);
        }

        // 3. Resolve spatial anchor reusing existing spatial target / selection system (no wand required).
        Point anchor;
        Rectangle? area = null;
        switch (request.Anchor)
        {
            case FishingAreaAnchor.TileCoordinates when request.TileTarget is { } pt:
                if (!WorldGen.InWorld(pt.X, pt.Y, 10))
                {
                    message = "[TPA] 指定的钓鱼图格坐标超出世界范围。";
                    return false;
                }
                anchor = new Point(pt.X, pt.Y);
                if (Vector2.Distance(actor.Center, new Vector2(pt.X * 16f, pt.Y * 16f)) > 64 * 16f)
                {
                    message = "[TPA] 指定的钓鱼坐标距离 AI 过远（超过本地已观察范围 64 格），请先让 AI 靠近。";
                    return false;
                }
                break;
            case FishingAreaAnchor.SelectionMark:
                IntentSelection validatedMark = ValidateIntentSelection(sender, selection);
                if (validatedMark.Mark is not { } mark)
                {
                    message = "[TPA] 未检测到有效的施工魔杖标记点；也可以直接说「在这里钓鱼」或「去附近的水池钓鱼」。";
                    return false;
                }
                anchor = mark;
                break;
            case FishingAreaAnchor.SelectionArea:
                IntentSelection validatedArea = ValidateIntentSelection(sender, selection);
                if (validatedArea.Area is not { } box)
                {
                    message = "[TPA] 未检测到有效的施工魔杖选区；也可以直接说「在这里钓鱼」或「去附近的水池钓鱼」。";
                    return false;
                }
                area = box;
                anchor = new Point(box.X + box.Width / 2, box.Y + box.Height / 2);
                break;
            case FishingAreaAnchor.NearController:
                Player controller = Main.player[sender];
                anchor = Vector2.Distance(actor.Center, controller.Center) <= 48 * 16f
                    ? controller.Center.ToTileCoordinates()
                    : actor.Center.ToTileCoordinates();
                break;
            default:
                anchor = actor.Center.ToTileCoordinates();
                break;
        }

        // 4. Resolve optional deposit chest using existing WorldChest authorization & visibility.
        WorldChest? depositChest = null;
        if (request.PostAction == FishingPostAction.DepositToChest && !string.IsNullOrWhiteSpace(request.DepositChestName))
        {
            string chestName = UnquoteChestName(request.DepositChestName);
            WorldChest[] nearbyChests = WorldChest.Nearby(actor)
                .Where(c => chestName is "箱子" or "宝箱" ||
                    string.Equals(c.Name, chestName, StringComparison.OrdinalIgnoreCase))
                .ToArray();
            if (nearbyChests.Length == 0)
            {
                message = $"[TPA] 附近没有找到名为「{chestName}」的可见普通宝箱。";
                return false;
            }
            if (nearbyChests.Length > 1)
            {
                message = $"[TPA] 附近有多个名为「{chestName}」的宝箱，请为目标箱设置唯一名称后再下令。";
                return false;
            }
            depositChest = nearbyChests[0];
            if (depositChest.Locked)
            {
                message = $"[TPA] 目标宝箱「{depositChest.Name}」已锁定，无法存入。";
                return false;
            }
            if (depositChest.Busy)
            {
                message = $"[TPA] 目标宝箱「{depositChest.Name}」正被占用，请关闭后再试。";
                return false;
            }
        }

        // 5. Check backpack capacity upfront if stopWhenFull is already satisfied.
        if (request.StopWhenInventoryFull && !FishingInspector.HasInventoryRoom(actor))
        {
            message = "[TPA] AI 普通背包已满，无法继续收集渔获。";
            return false;
        }

        // 6. Discover native valid fishing spots in bounded local range.
        FishingSpot.LiquidKind? preferredLiquid = targetItemType is ItemID.Obsidifish or ItemID.FlarefinKoi or ItemID.LavaCrate
            or ItemID.LavaCrateHard or ItemID.DemonConch or ItemID.BottomlessLavaBucket or ItemID.LavaAbsorbantSponge
            or ItemID.SuperheatedBlood or ItemID.LavaCharm or ItemID.ObsidianSwordfish
            ? FishingSpot.LiquidKind.Lava
            : targetItemType == ItemID.Honeyfin ? FishingSpot.LiquidKind.Honey : null;

        var spots = FishingSpot.FindCandidates(actor, anchor, area, profile, preferredLiquid: preferredLiquid);

        // 7. Reliable pre-check for deterministically impossible specific fish/crates.
        if (targetItemType > ItemID.None &&
            FishingInspector.CheckSpecificTargetFeasibility(actor, targetItemType, profile, spots) is { } infeasible)
        {
            message = $"[TPA] 无法开始钓鱼：{infeasible}。";
            return false;
        }

        if (spots.Length == 0)
        {
            message = $"[TPA] 无法开始钓鱼：{FishingSpot.ExplainNoSpot(actor, anchor, area, profile)}。";
            return false;
        }

        // 8. Start FishingOrder on the shared WorldWorkOrder lifecycle.
        var goal = CreateGoal(originalText, "");
        var order = new FishingOrder(
            goal.id, actor, sender, request, targetItemType, resolvedTargetName,
            anchor, area, depositChest, spots);
        StartWorldWork(goal, order, (finished, result, _) =>
        {
            if (!Probe.ControllerValid || finished.controllerToken != Probe.ControllerToken) return;
            Remember(result.Description);
            Probe.NotifyController($"[TPA] {result.Description}。");
        });

        var first = spots[0];
        Mod.Logger.Info($"[TPA-Fishing] goal={goal.id}, mode={request.Mode}, count={request.TargetCount}, target={targetItemType}, " +
            $"rod={profile.BestRod?.Name}, bait={profile.ActiveBait?.Name}, power={profile.EffectivePower}, " +
            $"spot=({first.SurfaceTile.X},{first.SurfaceTile.Y}), liquid={first.Liquid}, waters={first.EffectiveTiles}/{first.WaterNeeded}");

        string desc = FishingPolicy.DescribeGoal(request, resolvedTargetName);
        message = $"[TPA {goal.id[..6]}] 开始{desc}（{profile.BestRod!.Name} + {profile.ActiveBait!.Name}，有效渔力 {profile.EffectivePower}%，{FishingSpot.DescribeLiquid(first.Liquid)}池 {first.EffectiveTiles} 格）。";
        return true;
    }
}
