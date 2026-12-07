using System;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace TerrariaPlayerAgent.Common;

// Server-side companion movement and independent self-defense.
internal sealed class MultiplayerCompanion
{
    private MultiplayerLocalGoal command;
    private string? controllerToken;
    private long stopRevision;
    private int generation;
    private float? waypoint;
    private ulong? platformDropUntil;
    private readonly FollowMovement movement = new();
    private readonly TerrainRoute terrainRoute = new();
    private readonly TerrainRoute defenseRoute = new();
    private (NPC Target, object? Spawn, Vector2 Origin)? pursuit;
    private (NPC Target, Vector2 Feet)? blockedThreat;
    private bool pursuitSuspended;
    private long nextDefenseNotice;
    private (NPC Target, object? Spawn, int Sequence, int Weapon, int Generation, long Revision, string? Controller)? defenseAttack;
    internal string DefenseDecision { get; private set; } = "inactive";
    internal string MovementDecision { get; private set; } = "inactive";

    internal bool Active => controllerToken != null;
    internal string Status => !Active ? "待命" : command == MultiplayerLocalGoal.Return ? "正在返回" : "跟随中";

    internal string Start(MultiplayerLocalGoal requested, DemoPlayerSystem demo, string token)
    {
        command = requested;
        pursuitSuspended = false;
        if (requested == MultiplayerLocalGoal.Wait)
            return "[TPA] 正在原地等候。";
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
        terrainRoute.Clear();
        defenseRoute.Clear();
        pursuit = null;
        blockedThreat = null;
        MovementDecision = "inactive";
    }

    internal void ClearDefense()
    {
        defenseAttack = null;
        nextDefenseNotice = 0;
        pursuitSuspended = false;
        DefenseDecision = "inactive";
    }

    internal void SuspendPursuit() => pursuitSuspended = true;

    internal bool TryDefend(DemoPlayerSystem demo, MultiplayerProbe probe, bool enabled)
    {
        if (!probe.ControllerValid || demo.Actor is not { dead: false } actor || !NativeCombat.IsAuthoritativeActor(actor))
        {
            ClearDefense();
            return false;
        }
        if (!enabled || (!Active && demo.MovementInputActive && !defenseRoute.InProgress) || platformDropUntil.HasValue ||
            demo.AttackInputActive || actor.itemAnimation > 0 || actor.itemTime > 0)
        {
            DefenseDecision = "busy";
            return false;
        }
        if (DefenseSlot(actor) is not int slot)
        {
            DefenseDecision = "no_weapon";
            return false;
        }
        int weapon = actor.inventory[slot].type;
        NPC? threat = FindThreat(actor, weapon);
        if (threat == null)
        {
            DefenseDecision = "no_eligible_threat";
            EndPursuit(demo);
            pursuitSuspended = false;
            return false;
        }
        if (slot != actor.selectedItem && !demo.SelectItem(slot)) return false;

        int direction = threat.Center.X < actor.Center.X ? -1 : 1;
        var identity = threat.GetGlobalNPC<CombatHitProbe>().SpawnIdentity;
        if (!LocalCombat.CanStrike(actor, threat, weapon, direction))
        {
            if (pursuitSuspended || Active && command == MultiplayerLocalGoal.Return ||
                blockedThreat is { } blocked && blocked.Target == threat && Vector2.DistanceSquared(blocked.Feet, threat.Bottom) < 20 * 20)
                return false;
            if (pursuit is not { } old || old.Target != threat || !ReferenceEquals(old.Spawn, identity))
            {
                pursuit = (threat, identity, actor.Bottom);
                defenseRoute.Clear();
            }
            bool withinLeash = Vector2.DistanceSquared(actor.Bottom, pursuit!.Value.Origin) < 144 * 144;
            float distance = weapon == ItemID.WoodenBow ? 96 : 20;
            Vector2 feet = LocalTerrain.GroundNear(threat.Bottom - new Vector2(direction * distance, 0));
            if (withinLeash && defenseRoute.Advance(demo, actor, feet) == RouteProgress.Moving)
            {
                waypoint = null;
                terrainRoute.Clear();
                DefenseDecision = "approaching_threat";
                return true;
            }
            blockedThreat = (threat, threat.Bottom);
            EndPursuit(demo);
            return false;
        }
        defenseRoute.Clear();
        demo.Attack(direction, 1, ready: () =>
            ReferenceEquals(Main.npc[threat.whoAmI], threat) &&
            ReferenceEquals(threat.GetGlobalNPC<CombatHitProbe>().SpawnIdentity, identity) &&
            LocalCombat.IsHostile(threat) && LocalCombat.CanStrike(actor, threat, weapon, direction));
        defenseAttack = (threat, identity, demo.AttackSequence, weapon, demo.ActorGeneration, demo.StopRevision, probe.ControllerToken);
        demo.RecordAttackStart(direction, 1);
        waypoint = null;
        terrainRoute.Clear();
        DefenseDecision = "target_found";
        return true;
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

        if (demo.AttackInputActive || actor.itemAnimation > 0) return;
        Player owner = Main.player[probe.ControllerSlot];
        Vector2 offset = owner.Bottom - actor.Bottom;
        bool returning = command == MultiplayerLocalGoal.Return;
        if (owner.dead)
        {
            Finish(demo, probe, "你已倒下，AI 已停下等候。");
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
        if (LocalTerrain.CanDropThroughPlatform(actor, owner))
        {
            demo.Drop(12);
            waypoint = null;
            platformDropUntil = Main.GameUpdateCount + 36;
            MovementDecision = "dropping_platform";
            return;
        }

        float distanceX = Math.Abs(offset.X);
        if (terrainRoute.InProgress || LocalTerrain.Grounded(owner) &&
            (Math.Abs(offset.Y) > 24f && distanceX <= 96 || waypoint.HasValue && demo.NavigationFailed))
        {
            bool failedWalk = waypoint.HasValue && demo.NavigationFailed;
            waypoint = null;
            RouteProgress route = terrainRoute.Advance(demo, actor, owner.Bottom, 16, 16, failedWalk);
            if (route == RouteProgress.Moving)
            {
                MovementDecision = "routing_terrain";
                return;
            }
            if (route == RouteProgress.Blocked)
            {
                Finish(demo, probe, "附近地形没有可通行的路线，AI 已停下等候。");
                return;
            }
        }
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
        bool IsDefenseWeapon(Item item) => NativeCombat.IsSupportedServerWeapon(item) &&
            (!NativeCombat.IsWoodenBow(item) || NativeCombat.HasWoodenArrow(actor, item));
        if (IsDefenseWeapon(actor.HeldItem)) return actor.selectedItem;
        int slot = Array.FindIndex(actor.inventory, 0, 50, IsDefenseWeapon);
        return slot < 0 ? null : slot;
    }

    private static NPC? FindThreat(Player actor, int weapon) => Main.npc.Where(npc => LocalCombat.IsHostile(npc) &&
        actor.WithinRange(npc.Center, weapon == ItemID.WoodenBow ? 160 : 128) &&
        Collision.CanHitLine(actor.position, actor.width, actor.height, npc.position, npc.width, npc.height))
        .OrderBy(npc => Vector2.DistanceSquared(npc.Center, actor.Center)).FirstOrDefault();

    private void EndPursuit(DemoPlayerSystem demo)
    {
        if (defenseRoute.InProgress) demo.Stop();
        defenseRoute.Clear();
        pursuit = null;
    }

    internal void ObserveHit(DemoPlayerSystem demo, MultiplayerProbe probe, NPC npc, int sequence, int weapon, int damage)
    {
        if (!probe.ControllerValid || damage <= 0 || defenseAttack is not { } attack ||
            attack.Generation != demo.ActorGeneration || attack.Revision != demo.StopRevision ||
            attack.Controller != probe.ControllerToken || attack.Sequence != sequence || attack.Weapon != weapon ||
            !ReferenceEquals(attack.Target, npc) || !ReferenceEquals(attack.Spawn, npc.GetGlobalNPC<CombatHitProbe>().SpawnIdentity))
            return;
        defenseAttack = null;
        DefenseDecision = "confirmed_hit";
        long now = Environment.TickCount64;
        if (now < nextDefenseNotice) return;
        nextDefenseNotice = now + 5000;
        probe.NotifyController($"[TPA] 自卫命中 {npc.FullName}，造成 {damage} 点伤害。");
    }

    private void Finish(DemoPlayerSystem demo, MultiplayerProbe probe, string message)
    {
        Clear();
        demo.Stop();
        probe.NotifyController("[TPA] " + message);
    }
}
