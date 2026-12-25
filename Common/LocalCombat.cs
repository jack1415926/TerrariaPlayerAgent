using System;
using System.Linq;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace TerrariaPlayerAgent.Common;

// Tracks one accepted combat instruction against the latest authoritative target state.
internal sealed class LocalCombat(Player actor, NPC target, int weapon, string instruction, bool repeat, bool flexible, int? requestedHits)
{
    internal const int MaxRequestedHits = 20;
    internal const int WoodenArrowAimRange = 24 * 16;
    private const int MaxHorizontalTravel = 480;
    private static readonly Regex HitCountPattern = new(@"(?<count>[+\-−－]?(?:[0-9０-９]+|[零〇一二两三四五六七八九十百千万亿]+))\s*次",
        RegexOptions.CultureInvariant);
    private readonly TerrainRoute route = new();
    private readonly Vector2 origin = actor.Bottom;
    private readonly ulong deadline = Main.GameUpdateCount + 1200;
    private readonly int? hitLimit = requestedHits ?? (target.type == NPCID.TargetDummy || repeat && instruction != "继续攻击" ||
        instruction.Contains("一箭") || IsRetreatOrder(instruction) ? 1 : (int?)null);
    private readonly bool retreat = IsRetreatOrder(instruction);
    private readonly bool retreatBeforeShot = actor.inventory.Take(50).Any(item => item.type == weapon && CombatWeapon.Form(item) == AttackForm.Shot) &&
        (instruction.Contains("远一点") || instruction.Contains("先退") || instruction.Contains("退远") ||
         instruction.Contains("拉开距离") || instruction.Contains("后退") && instruction.Contains("再"));
    private readonly float initialShotDistance = Math.Abs(target.Center.X - actor.Center.X);
    private readonly int initialDirection = target.Center.X < actor.Center.X ? -1 : 1;
    private int selectedWeapon = weapon;
    private int lastDamage, attacks;
    private readonly Dictionary<int, int> pendingHits = new();
    private ulong confirmUntil, blockedSince, repositionAfter, manaWaitUntil;
    private Vector2? repositionGoal;
    private int attackDirection;
    private bool positioned, equipped;
    private Vector2? retreatFrom;
    internal int HitCount { get; private set; }

    internal static bool TryParseHitCount(string instruction, out int? requested)
    {
        requested = null;
        Match match = HitCountPattern.Match(instruction);
        if (!match.Success) return true;
        int count = WoodCollectionPolicy.ParseQuantity(match.Groups["count"].Value.Normalize(System.Text.NormalizationForm.FormKC));
        if (count is < 1 or > MaxRequestedHits || match.NextMatch().Success) return false;
        requested = count;
        return true;
    }

    internal static bool IsHostile(NPC npc) => npc.active && npc.life > 0 && npc.damage > 0 &&
        !npc.friendly && !npc.dontTakeDamage && npc.type != NPCID.TargetDummy;

    private static bool IsRetreatOrder(string text) => text.Contains("退避") || text.Contains("然后后退");

    internal void ObserveHit(int attackSequence, int itemType, int damage)
    {
        if (damage <= 0 || !pendingHits.TryGetValue(attackSequence, out int weaponType) || weaponType != itemType) return;
        pendingHits.Remove(attackSequence);
        HitCount++;
        lastDamage = damage;
    }

    internal string? Advance(DemoPlayerSystem demo, NPC? current)
    {
        ulong now = Main.GameUpdateCount;
        string HitSummary() => $"已命中 {HitCount} 次（上次 {lastDamage} 点伤害）。";
        string Fail(string why) => (equipped ? $"已选中{actor.HeldItem.Name}。" : "") +
            (HitCount > 0 ? HitSummary() : "") + why;

        if (!demo.Role.AllowCombat) return Fail("当前角色定位为「后勤助手」，已终止战斗任务。");
        if (now >= deadline) return Fail(retreatFrom.HasValue ? "撤退超时，未确认拉开距离。" : "战斗超时，未完成目标。");
        if (hitLimit is int limit && HitCount >= limit)
        {
            if (!retreat) return HitSummary();
            if (actor.itemAnimation > 0) return null;
            if (!retreatFrom.HasValue)
            {
                demo.Stop();
                route.Clear();
                retreatFrom = actor.Bottom;
            }
            Vector2 start = retreatFrom.Value;
            var retreatGoal = LocalTerrain.GroundNear(start - new Vector2(attackDirection * 48, 0));
            return route.Advance(demo, actor, retreatGoal) switch
            {
                RouteProgress.Arrived when (actor.Bottom.X - start.X) * -attackDirection >= 32 => HitSummary() + "已实际退避。",
                RouteProgress.Arrived or RouteProgress.Blocked => Fail("没有走到退避位置。"),
                _ => null
            };
        }
        if (current == null)
        {
            if (target.life > 0 || HitCount == 0) return Fail("目标已失效，无法继续攻击。");
            return hitLimit is int count ? Fail($"目标已击败，未达到指定的 {count} 次命中。") : HitSummary() + "目标已击败。";
        }
        if (Math.Abs(actor.Bottom.X - origin.X) > MaxHorizontalTravel || !actor.WithinRange(current.Center, 544))
            return Fail("目标离开本次战斗范围。");
        bool repositioning = !retreatBeforeShot && current.type != NPCID.TargetDummy &&
            (Reposition(demo, current, now) || KeepBowDistance(demo, current));
        if (actor.itemAnimation > 0 || actor.itemTime > 0 || demo.AttackInputActive) return null;
        if (hitLimit.HasValue && pendingHits.Count > 0)
        {
            if (now < confirmUntil) return null;
            pendingHits.Clear();
        }
        int craftedSlot = demo.CraftedSlot(actor, selectedWeapon);
        int slot = flexible && !retreatBeforeShot
            ? SurvivalEquipment.WeaponSlot(actor, current)
            : craftedSlot >= 0 && NativeCombat.CanAttack(actor, actor.inventory[craftedSlot]) ? craftedSlot :
                Array.FindIndex(actor.inventory, 0, 50, item => item.type == selectedWeapon && NativeCombat.CanAttack(actor, item));
        if (slot < 0)
        {
            // Equip an explicitly requested magic weapon so the existing survival task can restore mana.
            if (!flexible)
            {
                int magic = Array.FindIndex(actor.inventory, 0, 50,
                    candidate => candidate.type == selectedWeapon && candidate.mana > 0 &&
                        candidate.useAmmo == AmmoID.None && NativeCombat.IsSupportedServerWeapon(candidate));
                if (magic >= 0)
                {
                    if (manaWaitUntil == 0) manaWaitUntil = now + 240;
                    if (now < manaWaitUntil)
                    {
                        if (!repositioning && actor.selectedItem != magic) demo.SelectItem(magic);
                        return null;
                    }
                }
            }
            return Fail("没有满足弹药、魔力或使用条件的可用武器。");
        }
        manaWaitUntil = 0;
        if (actor.selectedItem != slot)
        {
            if (repositioning) return null;
            if (!demo.SelectItem(slot)) return Fail("背包里没有可用的指定武器。");
            equipped = true;
            route.Clear();
        }
        selectedWeapon = actor.HeldItem.type;
        Item item = actor.HeldItem;
        AttackForm form = CombatWeapon.Form(item);
        bool ranged = form == AttackForm.Shot;
        if (hitLimit is int requested && attacks >= requested * (ranged ? 1 : 3))
            return Fail($"出招后未确认达到指定的 {requested} 次命中。");

        float dx = current.Center.X - actor.Center.X;
        int direction = dx < 0 ? -1 : 1;
        const float retreatTolerance = 4;
        float minimumShotDistance = 0, minimumRetreat = 0, retreatStandOff = 0;
        if (retreatBeforeShot)
        {
            float range = Reach(actor, item, form);
            float height = current.Center.Y - actor.Center.Y;
            float horizontalRange = MathF.Sqrt(Math.Max(0, range * range - height * height));
            retreatStandOff = Math.Min(initialShotDistance + 32, horizontalRange - retreatTolerance);
            minimumRetreat = Math.Min(24, retreatStandOff - initialShotDistance - retreatTolerance);
            if (minimumRetreat < 8) return Fail("再退远会超出当前远程武器的尝试距离。");
            minimumShotDistance = initialShotDistance + minimumRetreat;
        }
        if (retreatBeforeShot && (actor.Bottom.X - origin.X) * -initialDirection >= minimumRetreat && Math.Abs(dx) >= minimumShotDistance)
            positioned = true;
        bool ReadyToFire(out Vector2 aim)
        {
            int facing = form == AttackForm.Yoyo ? (current.Center.X < actor.Center.X ? -1 : 1) : direction;
            return TryAim(actor, current, item, facing, !retreatBeforeShot, out aim);
        }
        if ((minimumShotDistance == 0 || positioned && Math.Abs(dx) >= minimumShotDistance) && ReadyToFire(out Vector2 aim))
        {
            if (repositioning && !route.OwnsInput(demo)) return null;
            if (!repositioning) route.Clear();
            blockedSince = 0;
            attackDirection = direction;
            var spawn = current.GetGlobalNPC<CombatHitProbe>().SpawnIdentity;
            bool ReadyAtUse()
            {
                if (!ReferenceEquals(Main.npc[current.whoAmI], current) ||
                    !ReferenceEquals(current.GetGlobalNPC<CombatHitProbe>().SpawnIdentity, spawn) ||
                    !ReferenceEquals(item, actor.HeldItem) ||
                    (minimumShotDistance > 0 && Math.Abs(current.Center.X - actor.Center.X) < minimumShotDistance) ||
                    !ReadyToFire(out Vector2 updatedAim)) return false;
                if (NativeCombat.IsAimed(item)) demo.RefreshAttackAim(updatedAim);
                return true;
            }
            Vector2? shotAim = NativeCombat.IsAimed(item) ? aim : null;
            int pressTicks = CombatWeapon.PressTicks(form);
            if (repositioning) demo.AttackWhileMoving(direction, pressTicks, shotAim, ReadyAtUse);
            else demo.Attack(direction, pressTicks, shotAim, ReadyAtUse);
            pendingHits.Add(demo.AttackSequence, selectedWeapon);
            attacks++;
            confirmUntil = now + (form == AttackForm.Swing ? 12u : 90u);
            demo.RecordAttackStart(direction, pressTicks);
            return null;
        }

        if (repositioning) return null;
        float standOff = retreatBeforeShot ? retreatStandOff : StandOff(actor, item);
        int side = minimumShotDistance > 0 && !positioned ? initialDirection : direction;
        Vector2 goal = retreatBeforeShot ? LocalTerrain.GroundNear(current.Bottom - new Vector2(side * standOff, 0)) :
            AttackStation(current, item, form, side, standOff);
        if (retreatBeforeShot && !positioned && (goal.X - origin.X) * -initialDirection < minimumRetreat + retreatTolerance)
            goal.X = origin.X - initialDirection * (minimumRetreat + retreatTolerance);
        RouteProgress progress = route.Advance(demo, actor, goal, retreatBeforeShot ? retreatTolerance : 8, 16);
        if (progress == RouteProgress.Moving) blockedSince = 0;
        else
        {
            if (blockedSince == 0) blockedSince = now;
            if (now - blockedSince >= 150) return Fail(minimumShotDistance > 0 && !positioned ?
                "无法拉开到要求的站位，未射击。" : "找不到能接近目标并出招的路线。");
        }
        return null;
    }

    private Vector2 AttackStation(NPC npc, Item item, AttackForm form, int side, float standOff)
    {
        Vector2 preferred = LocalTerrain.GroundNear(npc.Bottom - new Vector2(side * standOff, 0));
        float range = Reach(actor, item, form);
        Vector2 size = actor.Size;
        Vector2 fromFeet = new(size.X / 2f, size.Y);
        // The route checks reachability. Sample geometry and line of sight before choosing a destination.
        ReadOnlySpan<float> offsets = [standOff, standOff * 0.65f, standOff * 1.25f, -standOff];
        foreach (float offset in offsets)
        {
            Vector2 feet = LocalTerrain.GroundNear(npc.Bottom - new Vector2(side * offset, 0));
            Vector2 center = feet - new Vector2(0, size.Y / 2f);
            if (Vector2.DistanceSquared(center, npc.Center) <= range * range &&
                TerrainRoute.Standable(actor, feet) &&
                Collision.CanHitLine(feet - fromFeet, actor.width, actor.height, npc.position, npc.width, npc.height))
                return feet;
        }
        return preferred;
    }

    private bool Reposition(DemoPlayerSystem demo, NPC target, ulong now)
    {
        if (repositionGoal is Vector2 destination)
        {
            long inputSequence = demo.InputSequence;
            bool owned = route.OwnsInput(demo);
            if (now < repositionAfter && route.Advance(demo, actor, destination) == RouteProgress.Moving)
                return true;
            if (owned && demo.InputSequence == inputSequence) demo.StopMovement();
            route.Clear();
            repositionGoal = null;
        }
        if (now < repositionAfter || demo.AttackInputActive || actor.itemAnimation > 0 || !LocalTerrain.Grounded(actor))
            return false;

        AttackForm form = CombatWeapon.Form(actor.HeldItem);
        if (form == AttackForm.None) return false;
        bool ranged = form == AttackForm.Shot;
        bool contact = ranged && Incoming(actor, target.Center, target.velocity, target.Size, 10);
        Projectile? incoming = Main.projectile.FirstOrDefault(p => p is { active: true, hostile: true, damage: > 0 } &&
            Incoming(actor, p.Center, p.velocity * p.MaxUpdates, p.Size, 9));
        if (!contact && incoming == null) return false;

        float threatX = incoming?.Center.X ?? target.Center.X;
        int side = threatX < actor.Center.X ? 1 : -1;
        Vector2 offset = new(side * 56, 0);
        Vector2 feet = LocalTerrain.GroundNear(actor.Bottom + offset);
        if (incoming != null)
        {
            Vector2 raised = LocalTerrain.GroundNear(actor.Bottom + offset - new Vector2(0, 80));
            if (feet.Y - raised.Y >= actor.height && TerrainRoute.Standable(actor, raised)) feet = raised;
        }
        repositionAfter = now + 42;
        if ((feet.X - actor.Bottom.X) * side < 32 || !TerrainRoute.Standable(actor, feet)) return false;
        route.Clear();
        if (route.Advance(demo, actor, feet) != RouteProgress.Moving) return false;
        repositionGoal = feet;
        return true;
    }

    private bool KeepBowDistance(DemoPlayerSystem demo, NPC target)
    {
        Item bow = actor.HeldItem;
        if (bow.type != ItemID.WoodenBow || !NativeCombat.CanAttack(actor, bow) ||
            Math.Abs(target.Bottom.Y - actor.Bottom.Y) > 48 ||
            !Collision.CanHitLine(actor.position, actor.width, actor.height, target.position, target.width, target.height))
            return false;

        float offset = target.Center.X - actor.Center.X;
        float gap = Math.Abs(offset);
        float preferred = StandOff(actor, bow);
        // Leave room for target motion without asking for a new route for small distance changes.
        bool retreating = gap < preferred * 0.70f;
        if (!retreating && gap <= preferred * 1.35f) return false;

        int side = offset < 0 ? -1 : 1;
        Vector2 station = AttackStation(target, bow, AttackForm.Shot, side, preferred);
        int moveDirection = retreating ? -side : side;
        if ((station.X - actor.Center.X) * moveDirection < 16 || Math.Abs(station.X - origin.X) > MaxHorizontalTravel)
            return false;
        return route.Advance(demo, actor, station, 12, 16) == RouteProgress.Moving;
    }

    private static bool Incoming(Player actor, Vector2 center, Vector2 velocity, Vector2 size, float horizon)
    {
        Vector2 offset = center - actor.Center;
        Vector2 relative = velocity - actor.velocity;
        if (offset.LengthSquared() > 192 * 192 || !Collision.CanHitLine(actor.position, actor.width, actor.height,
            center - size / 2, Math.Max(1, (int)size.X), Math.Max(1, (int)size.Y))) return false;
        float closest = Math.Clamp(-Vector2.Dot(offset, relative) / Math.Max(1f, relative.LengthSquared()), 0, horizon);
        Vector2 gap = offset + relative * closest;
        Vector2 overlap = (actor.Size + size) / 2 + new Vector2(6, 3);
        return Math.Abs(gap.X) <= overlap.X && Math.Abs(gap.Y) <= overlap.Y;
    }

    internal static bool InStrikeRange(Player player, NPC npc, Item item, int direction) =>
        TryAim(player, npc, item, direction, true, out _);

    internal static bool CanAimAt(Player player, NPC npc, int weapon, int direction) =>
        TryAim(player, npc, player.HeldItem.type == weapon ? player.HeldItem : new Item(weapon), direction, false, out _,
            checkResources: false);

    // These are approach/attempt distances. The native hitboxes and projectile AI decide the actual hit.
    private static float Reach(Player player, Item item, AttackForm form) => form switch
    {
        AttackForm.Swing => Math.Clamp(Math.Max(item.width, item.height) * player.GetAdjustedItemScale(item) + 16, 28, 100),
        AttackForm.Thrust => Math.Clamp(18 + item.shootSpeed * 5, 32, 70),
        AttackForm.Spear => Math.Clamp(44 + item.shootSpeed * 4 * player.GetTotalAttackSpeed(item.DamageType), 48, 118),
        AttackForm.Yoyo => ProjectileID.Sets.YoyosMaximumRange[item.shoot] * (player.yoyoString ? 1.25f : 1f) * 0.85f,
        AttackForm.Whip => Math.Clamp(item.shootSpeed * item.useAnimation * player.whipRangeMultiplier *
            (CombatWeapon.Defaults(item.shoot)?.WhipSettings.RangeMultiplier ?? 1f) * 0.65f, 48, 240),
        AttackForm.Shot => item.useAmmo == AmmoID.Arrow ? 256 : Math.Clamp(item.shootSpeed * 36, 240, 416),
        _ => 0
    };

    internal static float StandOff(Player player, Item item)
    {
        AttackForm form = CombatWeapon.Form(item);
        return Math.Clamp(Reach(player, item, form) * (form == AttackForm.Shot ? 0.65f : 0.55f), 20, 176);
    }

    internal static bool TryAim(Player player, NPC npc, Item item, int direction, bool extended, out Vector2 aim,
        bool checkResources = true)
    {
        aim = npc.Center;
        if (!npc.active || npc.life <= 0 || player.dead ||
            (npc.Center.X - player.Center.X) * direction < -2 ||
            !Collision.CanHitLine(player.position, player.width, player.height, npc.position, npc.width, npc.height))
            return false;

        AttackForm form = CombatWeapon.Form(item);
        if (form == AttackForm.None) return false;
        int projectile = item.shoot;
        float speed = item.shootSpeed;
        if (checkResources && !CombatWeapon.TryResources(player, item, out _, out projectile, out speed)) return false;
        Vector2 offset = npc.Center - player.MountedCenter;
        float range = Reach(player, item, form);
        float ordinaryRange = range;
        if (form == AttackForm.Swing)
            return Math.Abs(offset.X) <= range && Math.Abs(npc.Bottom.Y - player.Bottom.Y) <=
                Math.Clamp(item.height * player.GetAdjustedItemScale(item), 28, 70);
        if (form != AttackForm.Shot)
            return offset.LengthSquared() <= range * range;
        if (!float.IsFinite(speed) || speed <= 0) return false;

        bool woodenArrow = projectile == ProjectileID.WoodenArrowFriendly;
        bool dry = !player.wet && !npc.wet;
        if (extended && dry && woodenArrow) range = WoodenArrowAimRange;
        else if (extended && dry && item.mana > 0) range = Math.Max(range, 416);
        if (offset.LengthSquared() > range * range) return false;

        var sample = CombatWeapon.Defaults(projectile);
        float flightSpeed = speed * (sample?.MaxUpdates ?? 1);
        Vector2 velocity = npc.type == NPCID.TargetDummy ? Vector2.Zero : npc.velocity;
        float flight = InterceptTime(offset, velocity, flightSpeed);
        // Unknown trajectories use a limited lead. Native homing/acceleration still runs normally.
        aim += velocity * Math.Min(flight, 36);
        if (!woodenArrow || !dry) return true;
        if (flight > 70) return false;
        aim.Y -= WoodenArrowDrop(flight);
        // Check the lifted trajectory so a low ceiling does not invite a long shot.
        Vector2 start = player.MountedCenter;
        Vector2 previous = start;
        Vector2 inset = new(2, 2);
        for (int step = 1; step <= 4; step++)
        {
            float fraction = step / 4f;
            Vector2 point = Vector2.Lerp(start, aim, fraction) + new Vector2(0, WoodenArrowDrop(flight * fraction));
            if (!Collision.CanHitLine(previous - inset, 4, 4, point - inset, 4, 4))
            {
                // A moving target can hit terrain before the predicted intercept. Keep the direct
                // shot at ordinary distance when there is a clear line to the observed hitbox.
                aim = npc.Center;
                return offset.LengthSquared() <= ordinaryRange * ordinaryRange;
            }
            previous = point;
        }
        return true;
    }

    private static float InterceptTime(Vector2 offset, Vector2 targetVelocity, float speed)
    {
        float a = speed * speed - targetVelocity.LengthSquared();
        float b = Vector2.Dot(offset, targetVelocity);
        float c = offset.LengthSquared();
        float discriminant = b * b + a * c;
        if (discriminant > 0)
        {
            float denominator = MathF.Sqrt(discriminant) - b;
            if (denominator > 0.001f) return c / denominator;
        }
        return MathF.Sqrt(c) / speed;
    }

    private static float WoodenArrowDrop(float flightTicks)
    {
        // Terraria 1.4.4.9 plain arrow AI adds 0.1 px/tick to Y velocity from its 15th update.
        float fallingTicks = Math.Max(0, flightTicks - 14);
        return 0.05f * fallingTicks * (fallingTicks + 1);
    }
}
