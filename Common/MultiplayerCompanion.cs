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
    private Vector2? guardPoint;
    private bool stationary;
    private int? defenseInputSequence;
    private (NPC Target, object? Spawn, int Sequence, int Weapon, int Generation, long Revision, string? Controller)? defenseAttack;
    internal string DefenseDecision { get; private set; } = "inactive";
    internal string MovementDecision { get; private set; } = "inactive";

    internal bool Active => controllerToken != null;
    internal bool HasOrder => Active || stationary || guardPoint.HasValue;
    internal int? ProtectedNpc { get; set; }
    internal bool Following => Active && command == MultiplayerLocalGoal.Follow;
    internal string Status => stationary ? "原地不动" : guardPoint.HasValue ? "原地等候" :
        !Active ? "待命" : command == MultiplayerLocalGoal.Return ? "正在返回" : "跟随中";

    internal bool OwnsDefenseInput(DemoPlayerSystem demo) => demo.Actor is { dead: false } actor &&
        (defenseRoute.InProgress || defenseInputSequence == demo.AttackSequence &&
         (demo.AttackInputActive || actor.controlUseItem || actor.itemAnimation > 0 || actor.itemTime > 0));

    internal string Start(MultiplayerLocalGoal requested, DemoPlayerSystem demo, string token)
    {
        command = requested;
        if (requested == MultiplayerLocalGoal.Stay)
        {
            stationary = true;
            return "[TPA] 已停止主动移动。";
        }
        if (requested == MultiplayerLocalGoal.Wait)
        {
            guardPoint = demo.Actor?.Bottom;
            generation = demo.ActorGeneration;
            return "[TPA] 在这里等候，不追离岗位。";
        }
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
        defenseInputSequence = null;
        guardPoint = null;
        stationary = false;
        DefenseDecision = "inactive";
        MovementDecision = "inactive";
    }

    internal void ClearDefense()
    {
        defenseAttack = null;
        defenseInputSequence = null;
        defenseRoute.Clear();
        guardPoint = null;
        stationary = false;
        DefenseDecision = "inactive";
    }

    internal bool TryDefend(DemoPlayerSystem demo, MultiplayerProbe probe, bool enabled, bool urgentOnly)
    {
        if (!probe.ControllerValid || demo.Actor is not { dead: false } actor || !NativeCombat.IsAuthoritativeActor(actor))
        {
            ClearDefense();
            return false;
        }
        DefenseDecision = "busy";
        if (!enabled || (!Active && demo.MovementInputActive && !defenseRoute.InProgress && !terrainRoute.InProgress) ||
            platformDropUntil.HasValue || demo.AttackInputActive || actor.itemAnimation > 0 || actor.itemTime > 0)
            return false;

        NPC? threat = FindThreat(actor, urgentOnly);
        if (threat == null)
        {
            DefenseDecision = "no_eligible_threat";
            EndPursuit(demo);
            return false;
        }
        if (DefenseSlot(actor, threat) is not int slot)
        {
            DefenseDecision = "no_weapon";
            EndPursuit(demo);
            return false;
        }
        int weapon = actor.inventory[slot].type;
        int direction = threat.Center.X < actor.Center.X ? -1 : 1;
        bool bow = NativeCombat.IsAimed(actor.inventory[slot]);
        var identity = threat.GetGlobalNPC<CombatHitProbe>().SpawnIdentity;
        if (!LocalCombat.InStrikeRange(actor, threat, weapon, direction))
        {
            // Never let a chain of new targets move the leash away from the owner.
            Player owner = Main.player[probe.ControllerSlot];
            if (!Following || owner.dead || !actor.WithinRange(owner.Center, 96) ||
                Vector2.DistanceSquared(threat.Center, owner.Center) > 128 * 128)
            {
                DefenseDecision = "holding_position";
                EndPursuit(demo);
                return false;
            }
            Vector2 feet = LocalTerrain.GroundNear(threat.Bottom - new Vector2(direction * (bow ? 96 : 20), 0));
            if (Vector2.DistanceSquared(feet, owner.Bottom) <= 96 * 96 &&
                defenseRoute.Advance(demo, actor, feet) == RouteProgress.Moving)
            {
                waypoint = null;
                terrainRoute.Clear();
                DefenseDecision = "approaching_threat";
                return true;
            }
            DefenseDecision = "approach_blocked";
            EndPursuit(demo);
            return false;
        }
        if (slot != actor.selectedItem && !demo.SelectItem(slot)) return false;
        defenseRoute.Clear();
        demo.Attack(direction, 1, bow ? threat.Center : null, ready: () =>
            ReferenceEquals(Main.npc[threat.whoAmI], threat) &&
            ReferenceEquals(threat.GetGlobalNPC<CombatHitProbe>().SpawnIdentity, identity) &&
            threat.netID != ProtectedNpc && Eligible(actor, threat) && LocalCombat.CanStrike(actor, threat, weapon, direction));
        defenseAttack = (threat, identity, demo.AttackSequence, weapon, demo.ActorGeneration, demo.StopRevision, probe.ControllerToken);
        defenseInputSequence = demo.AttackSequence;
        demo.RecordAttackStart(direction, 1, "defense");
        waypoint = null;
        terrainRoute.Clear();
        DefenseDecision = "target_found";
        return true;
    }

    internal void Update(DemoPlayerSystem demo, MultiplayerProbe probe)
    {
        if (guardPoint is Vector2 post)
        {
            if (!probe.ControllerValid || generation != demo.ActorGeneration || demo.Actor is not { dead: false } guard ||
                !NativeCombat.IsAuthoritativeActor(guard))
            {
                Clear();
                return;
            }
            if (guard.itemAnimation > 0 || demo.AttackInputActive || InDanger(guard)) return;
            if (Vector2.DistanceSquared(guard.Bottom, post) > 128 * 128 ||
                terrainRoute.Advance(demo, guard, post, 16, 16) == RouteProgress.Blocked)
                Finish(demo, probe, "无法安全回到等候位置，已就近待命。");
            return;
        }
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
        int direction = Math.Sign(offset.X);
        // Keep walking while the owner is moving away on clear ground, then settle at the normal gap.
        float lead = !returning && clear && LocalTerrain.Grounded(owner)
            ? Math.Clamp(owner.velocity.X * direction * 10f, 0f, 20f) : 0f;
        float chaseDistance = distanceX + lead;
        if (!movement.ShouldChase(chaseDistance, clear, returning) || distanceX <= GroundNavigation.Tolerance)
        {
            if (waypoint.HasValue) demo.Stop();
            waypoint = null;
            MovementDecision = clear ? "in_range" : "aligned";
            if (returning && clear)
            {
                Finish(demo, probe, "已回到你身边，原地等候。");
                guardPoint = actor.Bottom;
            }
            else if (distanceX <= GroundNavigation.Tolerance && !clear &&
                LocalTerrain.Grounded(owner) && LocalTerrain.Grounded(actor))
                Finish(demo, probe, "当前位置无法走到你身边，AI 已停下等候。");
            return;
        }

        if (!movement.AllowDirection(direction, Main.GameUpdateCount, returning))
        {
            if (waypoint.HasValue) demo.Stop();
            waypoint = null;
            MovementDecision = "waiting_for_turn";
            return;
        }
        MovementDecision = "chasing";
        float step = Math.Min(clear || distanceX > FollowMovement.ChaseDistance ? chaseDistance - 36f : distanceX, 96f);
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

    private static int? DefenseSlot(Player actor, NPC threat) =>
        SurvivalEquipment.WeaponSlot(actor, threat, conserveArrows: !Urgent(actor, threat) &&
            Vector2.Dot(threat.velocity, threat.Center - actor.Center) >= 0) is int slot and >= 0 ? slot : null;

    private static bool Eligible(Player actor, NPC npc) =>
        LocalCombat.IsHostile(npc) && actor.WithinRange(npc.Center, 160) &&
        (npc.Hitbox.Intersects(actor.Hitbox) ||
         Vector2.Dot(npc.Center - actor.Center, npc.velocity) <= 0) &&
        Collision.CanHitLine(actor.position, actor.width, actor.height, npc.position, npc.width, npc.height);

    private static bool Urgent(Player actor, NPC npc)
    {
        Vector2 delta = npc.Center - actor.Center;
        if (npc.Hitbox.Intersects(actor.Hitbox)) return true;
        float gap = Math.Abs(delta.X) - (npc.width + actor.width) / 2f;
        float closing = (actor.velocity.X - npc.velocity.X) * Math.Sign(delta.X);
        return Math.Abs(delta.Y) <= (npc.height + actor.height) / 2f + 8 &&
            gap <= Math.Max(16, closing * 16);
    }

    internal static bool InDanger(Player actor) => Main.npc.Any(n => Eligible(actor, n) && Urgent(actor, n));

    private NPC? FindThreat(Player actor, bool urgentOnly) =>
        Main.npc.Where(n => n.netID != ProtectedNpc && Eligible(actor, n) && (!urgentOnly || Urgent(actor, n)))
        .OrderByDescending(n => Urgent(actor, n))
        .ThenBy(n => Vector2.DistanceSquared(n.Center, actor.Center)).FirstOrDefault();

    private void EndPursuit(DemoPlayerSystem demo)
    {
        if (defenseRoute.InProgress) demo.Stop();
        defenseRoute.Clear();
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
        demo.Mod.Logger.Info($"[TPA-MP] Defense hit sequence={sequence}, target={npc.whoAmI}, damage={damage}");
    }

    private void Finish(DemoPlayerSystem demo, MultiplayerProbe probe, string message)
    {
        Clear();
        demo.Stop();
        probe.NotifyController("[TPA] " + message);
    }
}
