using System;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace TerrariaPlayerAgent.Common;

// Server-side movement and short defensive reactions while following the controller.
internal sealed class MultiplayerCompanion
{
    private const float MaxDistance = 480f;
    private const float MaxHeightDifference = 112f;
    private MultiplayerLocalGoal command;
    private string? controllerToken;
    private long stopRevision;
    private int generation;
    private float? waypoint;
    private ulong? platformDropUntil;
    private readonly FollowMovement movement = new();
    private ulong nextDefenseTick;
    private long nextDefenseNotice;
    private (NPC Target, object? Spawn, int Sequence, int Weapon)? defenseAttack;
    internal string DefenseDecision { get; private set; } = "inactive";
    internal string MovementDecision { get; private set; } = "inactive";

    internal bool Active => controllerToken != null;
    internal string Status => !Active ? "待命" : command == MultiplayerLocalGoal.Return ? "正在返回" : "跟随中";

    internal string Start(MultiplayerLocalGoal requested, DemoPlayerSystem demo, string token)
    {
        command = requested;
        if (requested == MultiplayerLocalGoal.Wait)
            return "[TPA] 已停止行动，原地等候。";
        controllerToken = token;
        generation = demo.ActorGeneration;
        stopRevision = demo.StopRevision;
        return requested == MultiplayerLocalGoal.Return ? "[TPA] 正在回到你身边。" : "[TPA] 开始跟随你。";
    }

    internal void Clear()
    {
        controllerToken = null;
        waypoint = null;
        platformDropUntil = null;
        movement.Clear();
        MovementDecision = "inactive";
        nextDefenseTick = 0;
        defenseAttack = null;
        DefenseDecision = "inactive";
    }

    internal void Update(DemoPlayerSystem demo, MultiplayerProbe probe)
    {
        if (!Active) return;
        if (controllerToken != probe.ControllerToken || generation != demo.ActorGeneration ||
            stopRevision != demo.StopRevision || demo.Actor is not { dead: false } actor ||
            !NativeCombat.IsAuthoritativeActor(actor))
        {
            Clear();
            return;
        }

        Player owner = Main.player[probe.ControllerSlot];
        Vector2 offset = owner.Bottom - actor.Bottom;
        bool returning = command == MultiplayerLocalGoal.Return;
        if (owner.dead || offset.LengthSquared() > MaxDistance * MaxDistance ||
            Math.Abs(offset.Y) > MaxHeightDifference)
        {
            Finish(demo, probe, "你已离开可跟随范围，AI 已停下等候。");
            return;
        }
        if (platformDropUntil is ulong until)
        {
            if (Main.GameUpdateCount < until && Math.Abs(offset.Y) > 12) return;
            if (Math.Abs(offset.Y) > 24)
            {
                Finish(demo, probe, "下方平台未能通行，AI 已停下等候。");
                return;
            }
            platformDropUntil = null;
            demo.Stop();
        }
        if (actor.itemAnimation == 0 && LocalTerrain.CanDropThroughPlatform(actor, owner))
        {
            demo.Drop(12);
            waypoint = null;
            platformDropUntil = Main.GameUpdateCount + 36;
            MovementDecision = "dropping_platform";
            return;
        }

        NPC? threat = null;
        int slot = -1;
        if (returning) DefenseDecision = "returning";
        else if (actor.itemAnimation > 0 || actor.itemTime > 0) DefenseDecision = "item_cooldown";
        else if (Main.GameUpdateCount < nextDefenseTick) DefenseDecision = "cooldown";
        else if (offset.LengthSquared() > 144f * 144f) DefenseDecision = "controller_too_far";
        else if (DefenseSlot(actor) is not int supportedSlot) DefenseDecision = "no_weapon";
        else
        {
            slot = supportedSlot;
            threat = FindThreat(actor, actor.inventory[slot].type);
            DefenseDecision = threat != null ? "target_found" : "no_eligible_threat";
        }
        if (threat != null && (slot == actor.selectedItem || demo.SelectItem(slot)))
        {
            // One native use press. Re-evaluate the threat before each subsequent press.
            int attackDirection = threat.Center.X < actor.Center.X ? -1 : 1;
            var identity = threat.GetGlobalNPC<CombatHitProbe>().SpawnIdentity;
            int weapon = actor.HeldItem.type;
            demo.Attack(attackDirection, 1, ready: () =>
                ReferenceEquals(Main.npc[threat.whoAmI], threat) &&
                ReferenceEquals(threat.GetGlobalNPC<CombatHitProbe>().SpawnIdentity, identity) &&
                CanCounter(actor, threat, weapon) &&
                (threat.Center.X - actor.Center.X) * attackDirection >= 0);
            defenseAttack = (threat, identity, demo.AttackSequence, weapon);
            demo.RecordAttackStart(attackDirection, 1);
            waypoint = null;
            nextDefenseTick = Main.GameUpdateCount + 60;
            return;
        }
        if (!returning && actor.itemAnimation > 0) return;

        float distanceX = Math.Abs(offset.X);
        bool clear = distanceX <= FollowMovement.ChaseDistance && Math.Abs(offset.Y) <= 24f &&
            Collision.CanHitLine(actor.position, actor.width, actor.height,
            owner.position, owner.width, owner.height);
        if (!movement.ShouldChase(distanceX, clear, returning) || distanceX <= GroundNavigation.Tolerance)
        {
            if (waypoint.HasValue) demo.Stop();
            waypoint = null;
            MovementDecision = clear ? "in_range" : "aligned";
            if (returning && clear)
                Finish(demo, probe, "已回到你身边，原地等候。");
            else if (distanceX <= GroundNavigation.Tolerance && !clear &&
                LocalTerrain.Grounded(owner) && LocalTerrain.Grounded(actor))
                Finish(demo, probe, "当前位置无法走到你身边，AI 已停下等候。");
            return;
        }

        int direction = Math.Sign(offset.X);
        if (!movement.AllowDirection(direction, Main.GameUpdateCount, returning))
        {
            if (waypoint.HasValue) demo.Stop();
            waypoint = null;
            MovementDecision = "waiting_for_turn";
            return;
        }
        MovementDecision = "chasing";
        float step = Math.Min(clear || distanceX > FollowMovement.ChaseDistance ? distanceX - 36f : distanceX, 96f);
        float targetX = actor.position.X + direction * step;
        if (waypoint is float currentTarget && demo.NavigationActive)
        {
            // The settle band can stop us early, so keep a step that still ends on the owner's side.
            float oldStep = (currentTarget - actor.position.X) * direction;
            if (oldStep >= -GroundNavigation.Tolerance && oldStep <= distanceX + GroundNavigation.Tolerance)
            {
                // A moving controller should not make the AI stop at an endpoint that has fallen behind.
                if (step - oldStep >= 24f && demo.ExtendMoveTo(targetX, 90)) waypoint = targetX;
                return;
            }
        }
        if (waypoint.HasValue && demo.NavigationFailed)
        {
            string reason = demo.MovementBlockedReason switch
            {
                "blocked_with_low_ceiling" => "头顶空间不足",
                "no_progress_after_jump_attempts" => "跳跃后仍未越过障碍",
                "target_move_time_limit" => "接近超时",
                _ => "地形受阻"
            };
            Finish(demo, probe, $"{reason}，AI 已停下等候。");
            return;
        }
        if (demo.MoveTo(targetX, 90, out _)) waypoint = targetX;
        else Finish(demo, probe, "找不到可走的位置，AI 已停下等候。");
    }

    private static int? DefenseSlot(Player actor)
    {
        static bool IsDefenseWeapon(Item item) =>
            !item.IsAir && (item.type == ItemID.CopperShortsword || NativeCombat.IsSwingWeapon(item));
        if (IsDefenseWeapon(actor.HeldItem)) return actor.selectedItem;
        int slot = Array.FindIndex(actor.inventory, 0, 50, IsDefenseWeapon);
        return slot < 0 ? null : slot;
    }

    private static NPC? FindThreat(Player actor, int weapon)
        => Main.npc.Where(npc => CanCounter(actor, npc, weapon))
            .OrderBy(npc => Vector2.DistanceSquared(npc.Center, actor.Center)).FirstOrDefault();

    private static bool CanCounter(Player actor, NPC npc, int weapon)
    {
        float reachX = weapon == StartingKit.CopperShortsword ? 34f : 42f;
        return npc.active && !npc.friendly && !npc.dontTakeDamage && npc.life > 0 && npc.damage > 0 &&
            Math.Abs(npc.Center.X - actor.Center.X) <= reachX && Math.Abs(npc.Bottom.Y - actor.Bottom.Y) <= 28f &&
            (npc.Hitbox.Intersects(actor.Hitbox) || Vector2.Dot(actor.Center - npc.Center, npc.velocity) > 0f) &&
            Collision.CanHitLine(actor.position, actor.width, actor.height, npc.position, npc.width, npc.height);
    }

    internal void ObserveHit(DemoPlayerSystem demo, MultiplayerProbe probe, NPC npc, int sequence, int weapon, int damage)
    {
        if (!Active || command != MultiplayerLocalGoal.Follow || stopRevision != demo.StopRevision ||
            controllerToken != probe.ControllerToken || generation != demo.ActorGeneration ||
            damage <= 0 || defenseAttack is not { } attack || attack.Sequence != sequence || attack.Weapon != weapon ||
            !ReferenceEquals(attack.Target, npc) || !ReferenceEquals(attack.Spawn, npc.GetGlobalNPC<CombatHitProbe>().SpawnIdentity))
            return;
        defenseAttack = null;
        DefenseDecision = "confirmed_hit";
        long now = Environment.TickCount64;
        if (now < nextDefenseNotice) return;
        nextDefenseNotice = now + 5000;
        probe.NotifyController($"[TPA] 跟随时反击命中 {npc.FullName}，造成 {damage} 点伤害。");
    }

    private void Finish(DemoPlayerSystem demo, MultiplayerProbe probe, string message)
    {
        Clear();
        demo.Stop();
        probe.NotifyController("[TPA] " + message);
    }
}
