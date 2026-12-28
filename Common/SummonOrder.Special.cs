using System;
using System.Linq;
using System.Runtime.CompilerServices;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace TerrariaPlayerAgent.Common;

internal sealed partial class SummonOrder
{
    private readonly SpecialTrigger? special;
    private TerrainRoute? approach;
    private Vector2? stand;
    private NPC? altarSpawn;
    private NPC? released;
    private object? releasedSpawn;
    internal MultiplayerTasks.CombatTarget? ConfirmedBoss { get; private set; }
    private bool swung;
    private bool butterflyHit;
    internal void RecordButterflyHit() => butterflyHit = true;
    private int swingSequence;

    internal bool MatchesButterfly(NPC npc, Item weapon) =>
        swung && ReferenceEquals(npc, released) && ReferenceEquals(releasedSpawn, SpecialTrigger.Identity(npc)) &&
        npc.type == NPCID.EmpressButterfly && npc.active && npc.life > 0 && !Main.dayTime &&
        !Actor.dontHurtCritters && !NPC.AnyNPCs(NPCID.HallowBoss) && NativeCombat.CanActorFight(Actor) &&
        ModContent.GetInstance<DemoPlayerSystem>().AttackSequence == swingSequence &&
        ReferenceEquals(weapon, Actor.HeldItem) && weapon.shoot <= ProjectileID.None && CombatWeapon.Form(weapon) == AttackForm.Swing;

    internal SummonOrder(string id, Player actor, SpecialTrigger trigger)
        : this(id, actor, trigger.Slot, trigger.Source, trigger.Descriptor, true, SummonWaitTarget.Night)
    {
        special = trigger;
        waitStatus = "检查" + descriptor.TargetName;
    }

    // tML 1.4.4.9. TileInteractionsUse performs the native altar inventory scan,
    // ConsumeItem hook and spawn, or invokes Sundialing/Moondialing with world sync.
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "TileInteractionsUse")]
    private static extern void Interact(Player player, int x, int y);

    private WorldWorkResult? AdvanceSpecial(DemoPlayerSystem demo, Func<bool> owns, SpecialTrigger trigger)
    {
        bool Authorized() => owns() && !Expired && NativeCombat.IsAuthoritativeActor(Actor) && !Actor.dead &&
            (trigger.Dial || demo.Role.AllowCombat && !ModContent.GetInstance<MultiplayerTasks>().HoldFire);
        if (!Authorized()) return new("cancelled", "authorization_lost", "特殊触发授权失效");
        if (pressed)
        {
            bool traceable = trigger.Type switch
            {
                ItemID.LihzahrdPowerCell => altarSpawn is { active: true, type: NPCID.Golem } &&
                    ReferenceEquals(Main.npc[altarSpawn.whoAmI], altarSpawn),
                ItemID.EmpressButterfly => butterflyHit,
                ItemID.GuideVoodooDoll => trigger.Guide is { active: false } or { life: <= 0 },
                _ => true
            };
            if (traceable && ObserveOutcome(out var seen)) return seen;
            if (Main.GameUpdateCount >= confirmDeadline)
                return new("partial", "trigger_unconfirmed", $"未确认{descriptor.TargetName}生成，不重复触发", true);
            if (released != null && !swung && !Main.dayTime && !Actor.dontHurtCritters &&
                !demo.AttackInputActive && Actor.itemAnimation == 0 && Actor.itemTime == 0)
            {
                int blade = SpecialTrigger.Blade(Actor);
                if (blade < 0 || !released.active || !ReferenceEquals(releasedSpawn, SpecialTrigger.Identity(released))) return null;
                int side = released.Center.X < Actor.Center.X ? -1 : 1;
                Item weapon = Actor.inventory[blade];
                bool Ready() => Authorized() && !Main.dayTime && !Actor.dontHurtCritters &&
                    released.active && released.life > 0 && released.type == NPCID.EmpressButterfly &&
                    ReferenceEquals(Main.npc[released.whoAmI], released) &&
                    ReferenceEquals(SpecialTrigger.Identity(released), releasedSpawn) &&
                    !NPC.AnyNPCs(NPCID.HallowBoss) && ReferenceEquals(Actor.HeldItem, weapon) &&
                    LocalCombat.InStrikeRange(Actor, released, weapon, side);
                if ((Actor.selectedItem == blade || demo.SelectItem(blade)) && Ready())
                {
                    swung = true;
                    demo.Attack(side, 1, ready: Ready);
                    swingSequence = demo.AttackSequence;
                    demo.RecordAttackStart(side, 1);
                }
            }
            return null;
        }
        if (trigger.Invalid(Actor) is string failure) return new("failed", "conditions_changed", failure);
        if (trigger.WaitNight && Main.dayTime)
        {
            waitStatus = "等待自然入夜，不改变时间";
            return null;
        }
        if (!trigger.InReach(Actor) && trigger.Site is Point site)
        {
            waitStatus = $"前往{descriptor.TargetName}触发点";
            stand ??= WorldChest.StandingAt(site, Actor).Where(v => !Collision.LavaCollision(v - new Vector2(Actor.width / 2f, Actor.height),
                Actor.width, Actor.height)).OrderBy(v => Vector2.DistanceSquared(Actor.Bottom, v)).Cast<Vector2?>().FirstOrDefault();
            if (stand == null || (approach ??= new()).Advance(demo, Actor, stand.Value, 6, 12, findDetour: true) != RouteProgress.Moving)
                return new("failed", "site_unreachable", "无法到达安全交互位置");
            return null;
        }
        if (Actor.itemTime > 0 || Actor.itemAnimation > 0 || Actor.reuseDelay > 0 || demo.AttackInputActive) return null;
        demo.Stop();
        if (trigger.Invalid(Actor, true) is string changed) return new("failed", "conditions_changed", changed);
        if (!Authorized() || !trigger.InReach(Actor)) return new("cancelled", "authorization_lost", "提交前授权或位置变化");
        before = CaptureWorld();
        pressed = true;
        confirmDeadline = Main.GameUpdateCount + 120;
        waitStatus = "核对" + descriptor.TargetName + "触发结果";
        if (trigger.Type == ItemID.GuideVoodooDoll) return OfferDoll(trigger.Site!.Value);
        if (trigger.Type == ItemID.EmpressButterfly) return ReleaseButterfly();
        Point tile = trigger.Site!.Value;
        bool release = Actor.releaseUseTile, attempt = Actor.tileInteractAttempted, happened = Actor.tileInteractionHappened;
        try
        {
            Actor.releaseUseTile = Actor.tileInteractAttempted = true;
            Interact(Actor, tile.X, tile.Y);
        }
        finally
        {
            Actor.releaseUseTile = release;
            Actor.tileInteractAttempted = attempt;
            Actor.tileInteractionHappened = happened;
        }
        // The native altar spawns synchronously. Require its immediate result,
        // then verify that same NPC on the following world update.
        if (!trigger.Dial)
        {
            altarSpawn = Main.npc.FirstOrDefault(n => n.active && n.life > 0 && n.type == NPCID.Golem);
            return altarSpawn != null ? null :
                new("partial", "altar_unconfirmed", "已交互，未确认石巨人生成", ConsumedAmount() > 0);
        }
        bool sun = trigger.Type == ItemID.Sundial;
        int cooldown = sun ? Main.sundialCooldown : Main.moondialCooldown;
        bool fast = sun ? Main.fastForwardTimeToDawn : Main.fastForwardTimeToDusk;
        return fast && cooldown > 0
            ? new("succeeded", "time_accelerating", $"已确认世界开始快进至{(sun ? "黎明" : "黄昏")}，冷却 {cooldown}", true,
                new { tile.X, tile.Y, fast, cooldown, sun })
            : new("failed", "time_unchanged", "未确认世界快进，未重试");
    }

    private WorldWorkResult? OfferDoll(Point p)
    {
        if (!Main.item.Take(Main.maxItems).Any(i => !i.active) || Main.item.Any(i => i.active &&
            i.type == itemType && i.WithinRange(p.ToWorldCoordinates(), 128)))
            return new("failed", "unsafe_drop", "掉落槽已满或附近另有娃娃，拒绝合堆风险");
        Item remainder = boundItem.Clone();
        Item one = ItemLoader.TransferWithLimit(remainder, 1);
        if (one.type != itemType || one.stack != 1 || remainder.stack != boundItem.stack - 1)
            return new("failed", "split_changed", "无法安全拆分单个娃娃");
        int index = Item.NewItem(Actor.GetSource_Misc("TPA lava offering"), new Rectangle(p.X * 16 + 8, p.Y * 16 + 8, 1, 1),
            one, noBroadcast: true);
        if (index < 0 || index >= Main.maxItems || !Main.item[index].active)
            return new("unknown", "drop_unknown", "未确认娃娃投放，请核对", null);
        Actor.inventory[slot] = remainder.IsAir ? new Item() : remainder;
        Main.item[index].noGrabDelay = 100;
        NetMessage.SendData(MessageID.SyncItem, number: index);
        // Item.UpdateItem owns the actual lava collision and Guide death.
        return null;
    }

    private WorldWorkResult? ReleaseButterfly()
    {
        Vector2 point = Actor.Center + new Vector2(Actor.direction * 18, 0);
        if (WorldGen.SolidTile(point.ToTileCoordinates().X, point.ToTileCoordinates().Y) ||
            boundItem.makeNPC != NPCID.EmpressButterfly)
            return new("failed", "release_blocked", "没有安全释放空间");
        int index = NPC.ReleaseNPC((int)point.X, (int)point.Y, boundItem.makeNPC, boundItem.placeStyle, Actor.whoAmI);
        if (index < 0 || index >= Main.maxNPCs || Main.npc[index] is not { active: true, type: NPCID.EmpressButterfly } butterfly)
            return new("failed", "release_failed", "未确认草蛉释放");
        released = butterfly;
        releasedSpawn = SpecialTrigger.Identity(butterfly);
        if (ItemLoader.ConsumeItem(boundItem, Actor) && --boundItem.stack == 0) boundItem.TurnToAir();
        butterfly.netUpdate = true;
        return null;
    }
}
