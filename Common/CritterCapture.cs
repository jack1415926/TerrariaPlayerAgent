using System;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.Localization;

namespace TerrariaPlayerAgent.Common;

internal sealed class CritterCapture(string id, Player actor, NPC target) : WorldWorkOrder(actor, 600)
{
    private const int SearchRange = 24 * 16, ChaseRange = SearchRange + 2 * 16;
    private readonly int slot = target.whoAmI;
    private readonly object? spawn = target.GetGlobalNPC<CombatHitProbe>().SpawnIdentity;
    private readonly int product = target.catchItem;
    private readonly string name = target.FullName;
    private readonly TerrainRoute route = new();
    private Item? net;
    private Item? catchDrop;
    private MultiplayerPickup? pickup;
    private long inputSequence;
    private bool pressPending;

    internal override string Kind => "capture";
    internal override string Activity => pickup?.Progress ?? $"捕捉{name}";
    internal override string TimeoutReason => "捕捉超时，未确认入包。";
    internal override void ResetRoute()
    {
        route.Clear();
        pressPending = false;
        net = null;
    }

    internal static bool Net(Item item) => !item.IsAir && item.ModItem == null && ItemID.Sets.CatchingTool[item.type];

    internal static NPC? Choose(Player actor, string name, out string reason)
    {
        bool ordinaryBunny = name is "兔子" or "兔兔";
        int species = name switch { "七彩草蛉" or "彩虹草蛉" => NPCID.EmpressButterfly, "松鼠" => NPCID.Squirrel, "青蛙" => NPCID.Frog, _ => -1 };
        if (name.StartsWith('#') && int.TryParse(name.AsSpan(1), out int id)) species = id;
        bool MatchesName(NPC npc) => species >= 0 ? npc.type == species : ordinaryBunny
            // The original game gives these costume variants the same ordinary Bunny item.
            ? npc.type == NPCID.Bunny || npc.type < NPCID.Count && npc.catchItem == ItemID.Bunny
            : name.Equals(npc.FullName, StringComparison.OrdinalIgnoreCase);

        reason = $"AI 周围 {SearchRange / 16} 格内找不到「{name}」，请让 AI 走近后重试。";
        NPC? rejected = null;
        foreach (NPC npc in Main.npc.Where(npc => npc.active && npc.life > 0 &&
            actor.WithinRange(npc.Center, SearchRange) && MatchesName(npc)).OrderBy(npc => actor.DistanceSQ(npc.Center)))
        {
            if (Eligible(npc)) return npc;
            rejected ??= npc;
        }
        if (rejected != null)
            reason = rejected.SpawnedFromStatue ? $"附近的{rejected.FullName}由雕像生成，原生虫网无法捕捉。" :
                $"找到了{rejected.FullName}，但当前捕捉任务不支持它。";
        return null;
    }

    private static bool Eligible(NPC npc) => npc.active && npc.life > 0 && npc.catchItem > ItemID.None &&
        npc.catchItem < ItemID.Count && npc.type < NPCID.Count && npc.type != NPCID.BoundTownSlimeYellow &&
        !npc.SpawnedFromStatue && !ItemID.Sets.IsLavaBait[npc.catchItem];

    internal bool Matches(NPC npc) => ReferenceEquals(target, npc) && ReferenceEquals(Main.npc[slot], npc) &&
        ReferenceEquals(npc.GetGlobalNPC<CombatHitProbe>().SpawnIdentity, spawn) && npc.catchItem == product && Eligible(npc);

    internal bool Using(DemoPlayerSystem demo, Player player, Item item) =>
        ReferenceEquals(Actor, player) && ReferenceEquals(net, item) && demo.InputSequence == inputSequence &&
        catchDrop == null && Matches(target) && Actor.WithinRange(target.Center, 72);

    internal void Prepare(DemoPlayerSystem demo, Player player)
    {
        if (!pressPending || !Using(demo, player, player.HeldItem)) return;
        pressPending = false;
        player.direction = target.Center.X < player.Center.X ? -1 : 1;
        player.controlUseItem = true;
        player.releaseUseItem = true;
    }

    internal void ObserveDrop(Item item)
    {
        if (catchDrop == null && item.type == product && item.stack == 1) catchDrop = item;
    }

    private MultiplayerPickup? ResolveDrop()
    {
        if (pickup != null || catchDrop == null) return pickup;
        int index = Array.IndexOf(Main.item, catchDrop, 0, Main.maxItems);
        if (index >= 0) pickup = new MultiplayerPickup(id, Actor, index) { QuantityLimit = 1 };
        return pickup;
    }

    internal MultiplayerPickup? Track(Player player, Item item, int index) =>
        ReferenceEquals(item, catchDrop) && ResolveDrop() is { } candidate && candidate.Tracks(player, item, index)
            ? candidate : null;

    internal override WorldWorkResult? AdvanceWork(DemoPlayerSystem demo, Func<bool> authorized)
    {
        if (catchDrop != null)
        {
            var result = ResolveDrop()?.AdvanceWork(demo, authorized);
            return result == null && catchDrop.active ? null : result == null ?
                new("failed", "catch_drop_lost", "已捕获，掉落物已失效，未确认入包", true) : ConfirmOutcome(result);
        }
        if (!Matches(target)) return new("failed", "critter_changed", "原生捕捉目标已移动出范围或失效");
        if (!Actor.WithinRange(target.Center, ChaseRange)) return new("failed", "out_of_range", "捕捉目标已离开本次范围");
        int toolSlot = Array.FindIndex(Actor.inventory, 0, 50, Net);
        if (toolSlot < 0) return new("failed", "no_net", "背包没有可用的原生捕虫网");
        if (!Actor.ItemSpace(new Item(product)).CanTakeItemToPersonalInventory)
            return new("failed", "inventory_full", "背包没有捕获物的容量");
        if (Actor.itemTime > 0 || Actor.itemAnimation > 0) return null;
        if (Actor.selectedItem != toolSlot && !demo.SelectItem(toolSlot))
            return new("failed", "net_changed", "捕虫网已变化");
        if (Actor.WithinRange(target.Center, 48) && Collision.CanHitLine(Actor.position, Actor.width, Actor.height,
            target.position, target.width, target.height))
        {
            demo.Stop();
            route.Clear();
            net = Actor.HeldItem;
            inputSequence = demo.InputSequence;
            pressPending = true;
            return null;
        }
        Vector2 feet = MultiplayerPickup.FindApproach(Actor, target.Bottom);
        return route.Advance(demo, Actor, feet, 24, 12, findDetour: true) == RouteProgress.Blocked
            ? new("failed", "critter_route_blocked", route.DescribeFailure("捕捉目标不可达")) : null;
    }

    internal override WorldWorkResult ConfirmOutcome(WorldWorkResult result) =>
        pickup is { Received: > 0 } ? new("succeeded", "catch_received", $"已捕捉并入包 1 个{Lang.GetItemNameValue(product)}", true) :
        catchDrop != null ? result with { Committed = true } : result;

    internal override object Evidence(WorldWorkResult result) =>
        new { id, npc = slot, item = product, captured = catchDrop != null, received = pickup?.Received ?? 0 };
}
