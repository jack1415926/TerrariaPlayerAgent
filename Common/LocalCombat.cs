using System;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace TerrariaPlayerAgent.Common;

// Tracks one accepted combat instruction against the latest authoritative target state.
internal sealed class LocalCombat(Player actor, NPC target, int weapon, string instruction, bool repeat, bool flexible = false)
{
    private readonly TerrainRoute route = new();
    private readonly Vector2 origin = actor.Bottom;
    private readonly ulong deadline = Main.GameUpdateCount + 1200;
    private readonly bool single = target.type == NPCID.TargetDummy || repeat && instruction != "继续攻击" ||
        instruction.Contains("一次") || instruction.Contains("一箭") || IsRetreatOrder(instruction);
    private readonly bool retreat = IsRetreatOrder(instruction);
    private readonly float minimumShotDistance = (weapon == ItemID.WoodenBow ||
        actor.inventory.Take(50).Any(item => item.type == weapon && NativeCombat.IsAimed(item))) &&
        (instruction.Contains("远一点") || instruction.Contains("先退") || instruction.Contains("退远") ||
         instruction.Contains("拉开距离") || instruction.Contains("后退") && instruction.Contains("再"))
            ? Math.Abs(target.Center.X - actor.Center.X) + 32 : 0;
    private readonly int initialDirection = target.Center.X < actor.Center.X ? -1 : 1;
    private int selectedWeapon = weapon;
    private int attackWeapon, sequence, hitSequence, lastDamage, attacks;
    private ulong confirmUntil, blockedSince;
    private int attackDirection;
    private bool positioned, equipped;
    private Vector2? retreatFrom;
    internal int HitCount { get; private set; }

    internal static bool IsHostile(NPC npc) => npc.active && npc.life > 0 && npc.damage > 0 &&
        !npc.friendly && !npc.dontTakeDamage && npc.type != NPCID.TargetDummy;

    private static bool IsRetreatOrder(string text) => text.Contains("退避") || text.Contains("然后后退");

    internal void ObserveHit(int attackSequence, int itemType, int damage)
    {
        if (sequence == 0 || sequence != attackSequence || hitSequence == sequence || attackWeapon != itemType || damage <= 0) return;
        hitSequence = sequence;
        HitCount++;
        lastDamage = damage;
    }

    internal string? Advance(DemoPlayerSystem demo, NPC? current)
    {
        ulong now = Main.GameUpdateCount;
        string HitSummary() => $"已命中 {HitCount} 次（上次 {lastDamage} 点伤害）。";
        string Fail(string why) => (equipped ? $"已选中{actor.HeldItem.Name}。" : "") +
            (HitCount > 0 ? HitSummary() : "") + why;

        if (now >= deadline) return Fail(retreatFrom.HasValue ? "撤退超时，未确认拉开距离。" : "战斗超时，未完成目标。");
        if (single && HitCount > 0)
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
            return target.life <= 0 && HitCount > 0 && !single ? HitSummary() + "目标已击败。" : Fail("目标已失效，无法继续攻击。");
        if (Math.Abs(actor.Bottom.X - origin.X) > 480 || !actor.WithinRange(current.Center, 544))
            return Fail("目标离开本次战斗范围。");
        if (minimumShotDistance > ShotRange(selectedWeapon) - 12) return Fail("再退远会超出当前远程武器的尝试距离。");
        if (actor.itemAnimation > 0 || actor.itemTime > 0 || demo.AttackInputActive) return null;
        if (sequence != hitSequence && now < confirmUntil) return null;
        int craftedSlot = demo.CraftedSlot(actor, selectedWeapon);
        int slot = flexible && minimumShotDistance == 0
            ? SurvivalEquipment.WeaponSlot(actor, current)
            : craftedSlot >= 0 && NativeCombat.CanAttack(actor, actor.inventory[craftedSlot]) ? craftedSlot :
                Array.FindIndex(actor.inventory, 0, 50, item => item.type == selectedWeapon && NativeCombat.CanAttack(actor, item));
        if (slot < 0) return Fail("没有满足弹药、魔力或使用条件的可用武器。");
        if (actor.selectedItem != slot)
        {
            if (!demo.SelectItem(slot)) return Fail("背包里没有可用的指定武器。");
            equipped = true;
            route.Clear();
        }
        selectedWeapon = actor.HeldItem.type;
        bool bow = NativeCombat.IsAimed(actor.HeldItem);
        if (single && attacks >= (bow ? 1 : 3)) return Fail("出招后没有确认命中指定目标。");

        float dx = current.Center.X - actor.Center.X;
        int direction = dx < 0 ? -1 : 1;
        if (minimumShotDistance > 0 && (actor.Bottom.X - origin.X) * -initialDirection >= 24 && Math.Abs(dx) >= minimumShotDistance)
            positioned = true;
        if ((minimumShotDistance == 0 || positioned && Math.Abs(dx) >= minimumShotDistance) && CanStrike(actor, current, selectedWeapon, direction))
        {
            route.Clear();
            blockedSince = 0;
            attackDirection = direction;
            var spawn = current.GetGlobalNPC<CombatHitProbe>().SpawnIdentity;
            demo.Attack(direction, 1, bow ? current.Center : null, () =>
                ReferenceEquals(Main.npc[current.whoAmI], current) &&
                ReferenceEquals(current.GetGlobalNPC<CombatHitProbe>().SpawnIdentity, spawn) &&
                (minimumShotDistance == 0 || Math.Abs(current.Center.X - actor.Center.X) >= minimumShotDistance) &&
                CanStrike(actor, current, selectedWeapon, direction));
            sequence = demo.AttackSequence;
            attackWeapon = selectedWeapon;
            attacks++;
            confirmUntil = now + (bow ? 75u : 12u);
            demo.RecordAttackStart(direction, 1);
            return null;
        }

        float standOff = bow ? Math.Max(ShotRange(selectedWeapon) * 0.65f, minimumShotDistance + 8) : 20;
        int side = minimumShotDistance > 0 && !positioned ? initialDirection : direction;
        Vector2 goal = LocalTerrain.GroundNear(current.Bottom - new Vector2(side * standOff, 0));
        if (minimumShotDistance > 0 && !positioned && (goal.X - origin.X) * -initialDirection < 32)
            goal.X = origin.X - initialDirection * 32;
        RouteProgress progress = route.Advance(demo, actor, goal, 8, 16);
        if (progress == RouteProgress.Moving) blockedSince = 0;
        else
        {
            if (blockedSince == 0) blockedSince = now;
            if (now - blockedSince >= 150) return Fail(minimumShotDistance > 0 && !positioned ?
                "无法拉开到要求的站位，未射击。" : "找不到能接近目标并出招的路线。");
        }
        return null;
    }

    internal static bool CanStrike(Player player, NPC npc, int weapon, int direction)
    {
        return player.HeldItem.type == weapon && NativeCombat.CanAttack(player, player.HeldItem) &&
            InStrikeRange(player, npc, weapon, direction);
    }

    internal static bool InStrikeRange(Player player, NPC npc, int weapon, int direction)
    {
        if (!npc.active || npc.life <= 0 || player.dead) return false;
        Vector2 offset = npc.Center - player.Center;
        bool bow = weapon == ItemID.WoodenBow || player.inventory.Take(50)
            .Any(item => item.type == weapon && NativeCombat.IsAimed(item));
        return bow ? CanAimAt(player, npc, weapon, direction) :
            (offset.X * direction >= -2 && Math.Abs(offset.X) <= (weapon == ItemID.CopperShortsword ? 34f : 42f) &&
            Math.Abs(npc.Bottom.Y - player.Bottom.Y) <= 28) &&
            Collision.CanHitLine(player.position, player.width, player.height, npc.position, npc.width, npc.height);
    }

    // Attempt budgets for native projectiles, not a replacement for their actual trajectory or hit checks.
    private static float ShotRange(int weapon) => weapon == ItemID.WoodenBow ? 16 * 16 : 15 * 16;

    internal static bool CanAimAt(Player player, NPC npc, int weapon, int direction)
    {
        Vector2 offset = npc.Center - player.Center;
        float range = ShotRange(weapon);
        return offset.X * direction >= 0 && offset.LengthSquared() <= range * range &&
            Collision.CanHitLine(player.position, player.width, player.height, npc.position, npc.width, npc.height);
    }
}
