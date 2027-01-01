using System;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace TerrariaPlayerAgent.Common;

// Server-side companion movement and independent self-defense.
internal sealed class MultiplayerCompanion
{
    private MultiplayerLocalGoal command;
    private string? controllerToken;
    private long stopRevision;
    private int generation;
    private float? waypoint;
    private long waypointSequence;
    private ulong waitForPathUntil, nextPathCheck;
    private readonly FollowMovement movement = new();
    private readonly TerrainRoute terrainRoute = new();
    private readonly TerrainRoute defenseRoute = new();
    private readonly TerrainRoute retreatRoute = new() { PreserveCombat = true };
    internal CombatRisk Risk { get; } = new();
    private CombatRisk.KiteState eventKiteState;
    private bool eventKiting;
    private CombatRisk.Escape? retreatGoal;
    private ulong retreatUntil, nextRetreat, lastDanger;
    private int retreats;
    private Vector2? guardPoint;
    private bool stationary;
    private bool allowFallDamage;
    private (NPC Target, object? Spawn, ulong Review)? focus;
    private int? defenseInputSequence;
    private long defenseInputEpoch;
    private (NPC Target, object? Spawn, int Sequence, int Weapon, int Generation, long Revision, string? Controller)? defenseAttack;
    internal string DefenseDecision { get; private set; } = "inactive";
    internal string MovementDecision { get; private set; } = "inactive";

    internal bool Active => controllerToken != null;
    internal bool HasOrder => Active || stationary || guardPoint.HasValue;
    internal int? ProtectedNpc { get; set; }
    internal string? EventSupport { get; private set; }
    private Player? eventActor;
    private bool awaitingRespawn;
    private Vector2? eventPost;
    private ulong retryEventRoute;
    internal Vector2 SupportCenter(Player owner) => eventPost ?? owner.Bottom;

    internal void StartEvent(string kind, DemoPlayerSystem demo, string token)
    {
        Start(MultiplayerLocalGoal.Follow, demo, token);
        EventSupport = kind;
        eventActor = demo.Actor;
    }
    private int observedWave;
    internal bool Assisting { get; private set; }
    internal void AssistFollow(DemoPlayerSystem demo, string token)
    {
        Start(MultiplayerLocalGoal.Follow, demo, token);
        Assisting = true;
    }

    internal bool Following => Active && command == MultiplayerLocalGoal.Follow;
    internal bool Returning => Active && command == MultiplayerLocalGoal.Return;
    internal string Status => stationary ? "原地不动" : guardPoint.HasValue ? "原地等候" :
        !Active ? "待命" : waitForPathUntil != 0 ? "跟随受阻，等你开路" :
        command == MultiplayerLocalGoal.Return ? "正在返回" : "跟随中";

    internal bool OwnsDefenseInput(DemoPlayerSystem demo) => demo.Actor is { dead: false } actor &&
        (defenseRoute.OwnsInput(demo) || defenseInputEpoch == demo.InputSequence && defenseInputSequence == demo.AttackSequence &&
         (demo.AttackInputActive || actor.controlUseItem || actor.itemAnimation > 0 || actor.itemTime > 0 || actor.reuseDelay > 0));

    internal bool OwnsRetreatInput(DemoPlayerSystem demo) => retreatRoute.OwnsInput(demo);

    internal string Start(MultiplayerLocalGoal requested, DemoPlayerSystem demo, string token, bool allowFallDamage = false)
    {
        Assisting = false;
        waitForPathUntil = 0;
        command = requested;
        this.allowFallDamage = allowFallDamage;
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

    internal void EndFollow()
    {
        EventSupport = null;
        eventActor = null;
        awaitingRespawn = false;
        eventPost = null;
        retryEventRoute = 0;
        observedWave = 0;
        eventKiteState = default;
        eventKiting = false;
        Assisting = false;
        controllerToken = null;
        waitForPathUntil = 0;
        waypoint = null;
        movement.Clear();
        terrainRoute.Clear();
        allowFallDamage = false;
        MovementDecision = "inactive";
    }

    internal void Clear()
    {
        EndFollow();
        defenseRoute.Clear();
        retreatRoute.Clear();
        retreatGoal = null;
        eventKiteState = default;
        eventKiting = false;
        retreats = 0;
        nextRetreat = 0;
        focus = null;
        defenseInputSequence = null;
        guardPoint = null;
        stationary = false;
        DefenseDecision = "inactive";
    }

    internal void ClearDefense()
    {
        defenseAttack = null;
        focus = null;
        defenseInputSequence = null;
        defenseRoute.Clear();
        retreatRoute.Clear();
        retreatGoal = null;
        eventKiteState = default;
        eventKiting = false;
        retreats = 0;
        nextRetreat = 0;
        guardPoint = null;
        stationary = allowFallDamage = false;
        DefenseDecision = "inactive";
    }

    internal void ClearCombatOnly(DemoPlayerSystem demo)
    {
        defenseAttack = null;
        focus = null;
        defenseInputSequence = null;
        if (defenseRoute.OwnsInput(demo)) demo.StopMovement();
        defenseRoute.Clear();
        if (DefenseDecision is "approaching_threat" or "target_found" or "approach_blocked")
            DefenseDecision = "inactive";
    }

    internal readonly record struct Perception(NPC? Target, bool TargetUrgent, bool Hostile, bool Environment);
    internal readonly record struct DefenseOption(BehaviorCandidate Candidate, NPC? Target = null, int Slot = -1,
        Vector2? Approach = null);

    internal Perception Observe(Player actor, Player owner, bool rank)
    {
        Risk.Observe(actor);
        NPC? held = rank && focus is { } previous && previous.Target.netID != ProtectedNpc &&
            ReferenceEquals(Main.npc[previous.Target.whoAmI], previous.Target) && CanEngage(actor, previous.Target, owner) &&
            ReferenceEquals(previous.Target.GetGlobalNPC<CombatHitProbe>().SpawnIdentity, previous.Spawn)
            ? previous.Target : null;
        bool locked = held != null && Main.GameUpdateCount < focus!.Value.Review;
        NPC? target = locked ? held : null;
        bool bestUrgent = target != null && CombatRisk.Urgent(actor, target);
        float best = float.NegativeInfinity;
        foreach (NPC npc in Main.npc)
        {
            bool urgent = Risk.ObserveBody(actor, npc);
            if (!CanEngage(actor, npc, owner)) continue;
            if (npc.netID == ProtectedNpc || bestUrgent && !urgent ||
                locked && (bestUrgent || !urgent)) continue;
            float score = rank ? LocalCombat.TargetScore(actor, owner, npc) + (npc == held ? 40 : 0) :
                -Vector2.DistanceSquared(npc.Center, actor.Center);
            // Prefer a reachable event boss over distant fodder, never over an urgent interception.
            if (rank && Following && EventSupport != null && !urgent && WorldEvents.MoonBoss(npc.type) &&
                actor.WithinRange(npc.Center, 360f) && DefenseSlot(actor, npc) is int slot &&
                LocalCombat.InStrikeRange(actor, npc, actor.inventory[slot], npc.Center.X < actor.Center.X ? -1 : 1))
                score += 120;
            if (target != null && urgent == bestUrgent && score <= best) continue;
            target = npc;
            bestUrgent = urgent;
            best = score;
        }
        if (!rank || target == null) focus = null;
        else if (!locked || held != target)
            focus = (target, target.GetGlobalNPC<CombatHitProbe>().SpawnIdentity, Main.GameUpdateCount + 12);
        return new(target, bestUrgent, Risk.Imminent, NativeSurvival.EnvironmentalDanger(actor));
    }

    internal DefenseOption ConsiderDefense(DemoPlayerSystem demo, Player actor, Player owner,
        Perception sense, bool enabled, bool urgentOnly, float gap)
    {
        DefenseOption Rejected(string why) => new(new(LocalBehavior.Defend, 0, why, false));
        if (!demo.Role.AllowCombat) return Rejected("logistics_role_no_combat");
        if (!enabled) return Rejected("blocked_by_owner_or_task");
        if ((!Active && demo.MovementInputActive && !defenseRoute.OwnsInput(demo) && !retreatRoute.OwnsInput(demo) &&
            !terrainRoute.OwnsInput(demo)) ||
            terrainRoute.Dropping || demo.AttackInputActive || actor.itemAnimation > 0 || actor.itemTime > 0 || actor.reuseDelay > 0)
            return Rejected("native_or_manual_input_busy");

        NPC? threat = sense.Target;
        if (threat == null || urgentOnly && !sense.TargetUrgent) return Rejected("no_eligible_threat");
        if (DefenseSlot(actor, threat) is not int slot)
            return Rejected("no_weapon");
        int direction = threat.Center.X < actor.Center.X ? -1 : 1;
        bool urgent = sense.TargetUrgent;
        if (LocalCombat.InStrikeRange(actor, threat, actor.inventory[slot], direction))
        {
            int cost = Active ? (int)Math.Clamp((gap - 40) / 3, 0, 25) : 0;
            // In the event combat area, a feasible shot at a wave member
            // outranks ordinary follow (max 76), never urgent escape.
            bool wave = Following && EventSupport != null && gap <= 320f &&
                (Main.pumpkinMoon && NPC.GetNPCInvasionGroup(threat.type) == -2 ||
                 Main.snowMoon && NPC.GetNPCInvasionGroup(threat.type) == -1);
            return new(new(LocalBehavior.Defend, urgent ? 90 : wave ? 80 : 40 - cost,
                urgent ? "imminent_strike" : "strike_in_place", Urgent: urgent), threat, slot);
        }
        if (BossTactics.Read(threat).Pressure) return Rejected("avoid_rush");
        if (!Following || owner.dead || gap > 96 || !threat.WithinRange(owner.Center, 128) ||
            LocalTerrain.UnsupportedGroundMovement(actor) != null)
            return Rejected("holding_position");
        if (LocalCombat.AttackStation(actor, threat, actor.inventory[slot], leash: owner) is not Vector2 feet)
            return Rejected("unsafe_approach");
        return new(new(LocalBehavior.Pursue, urgent ? 72 : 18, urgent ? "close_defensive_gap" : "low_threat_leash",
            Urgent: urgent), threat, slot, feet);
    }

    internal void TrackDanger(bool hostile, ulong tick)
    {
        if (hostile) lastDanger = tick;
        else if (tick - lastDanger >= 90) retreats = 0;
    }

    internal bool ExecuteDefense(DemoPlayerSystem demo, MultiplayerProbe probe, Player actor, DefenseOption option)
    {
        if (!demo.Role.AllowCombat || option.Target is not { } threat || !option.Candidate.Allowed || !probe.ControllerValid ||
            !NativeCombat.IsAuthoritativeActor(actor) || actor.dead || threat.netID == ProtectedNpc ||
            actor.itemAnimation > 0 || actor.itemTime > 0 || actor.reuseDelay > 0 || !CanEngage(actor, threat, Main.player[probe.ControllerSlot])) return false;
        Player ownerPlayer = Main.player[probe.ControllerSlot];
        bool preserveRetreat = option.Approach == null &&
            (Following && EventSupport != null && (retreatRoute.OwnsInput(demo) || eventKiting) ||
             guardPoint.HasValue && !stationary && threat.boss && retreatRoute.OwnsInput(demo));
        if (!preserveRetreat) EndRetreat(demo);
        if (option.Approach is Vector2 feet)
        {
            if (defenseRoute.Advance(demo, actor, feet) != RouteProgress.Moving)
            {
                EndPursuit(demo);
                DefenseDecision = "approach_blocked";
                return false;
            }
            waypoint = null;
            terrainRoute.Clear();
            DefenseDecision = "approaching_threat";
            return true;
        }
        int slot = option.Slot, weapon = actor.inventory[slot].type;
        int direction = threat.Center.X < actor.Center.X ? -1 : 1;
        Item item = actor.inventory[slot];
        if (!LocalCombat.TryAim(actor, threat, item, direction, true, out Vector2 aim)) return false;
        if (slot != actor.selectedItem && !demo.SelectItem(slot)) return false;
        CombatRisk.KiteCommand kite = default;
        bool eventKited = Following && EventSupport != null &&
            (Risk.Imminent || Risk.IncomingShot || threat.boss || MoonPressure(actor, threat)) &&
            Risk.TryEvaluateKite(demo, actor, threat, SupportCenter(ownerPlayer), 320f, LocalCombat.ObservationRange, ref eventKiteState, out kite);
        if (eventKited)
        {
            defenseRoute.Clear();
            retreatRoute.Clear();
            demo.SetRouteInput(horizontal: kite.Horizontal, vertical: kite.Vertical, jump: kite.Jump, dash: kite.Dash);
            eventKiting = true;
        }
        else eventKiting = false;
        bool strafe = !eventKited && !preserveRetreat && guardPoint is Vector2 post && !stationary && CombatWeapon.Form(item) == AttackForm.Shot &&
            BossTactics.Read(threat).Rush && Vector2.Dot(threat.velocity, actor.Center - threat.Center) > 0 &&
            Risk.Strafe(demo, actor, threat, defenseRoute, post.X, 112);
        if (!strafe) defenseRoute.Clear();
        var identity = threat.GetGlobalNPC<CombatHitProbe>().SpawnIdentity;
        long revision = demo.StopRevision;
        string? owner = probe.ControllerToken;
        AttackForm form = CombatWeapon.Form(item);
        bool autofire = EventSupport != null && !item.channel && !form.Summon() &&
            form is AttackForm.Shot or AttackForm.Swing or AttackForm.Thrust or AttackForm.Spear or AttackForm.Whip &&
            actor.CanAutoReuseItem(item);
        int pressTicks = autofire ? MultiplayerAgentBridge.TaskInterval + 2 : CombatWeapon.PressTicks(form);
        bool Ready()
        {
            if (!probe.ControllerValid || probe.ControllerToken != owner || demo.StopRevision != revision ||
                !NativeCombat.IsAuthoritativeActor(actor) || !ReferenceEquals(actor.HeldItem, item) ||
                !ReferenceEquals(Main.npc[threat.whoAmI], threat) ||
                !ReferenceEquals(threat.GetGlobalNPC<CombatHitProbe>().SpawnIdentity, identity) ||
                threat.netID == ProtectedNpc || !CanEngage(actor, threat, Main.player[probe.ControllerSlot]) ||
                !LocalCombat.TryAim(actor, threat, item, direction, true, out Vector2 refreshed, !demo.OwnsWeaponUse(item))) return false;
            if (NativeCombat.IsAimed(item)) demo.RefreshAttackAim(refreshed);
            return true;
        }
        Vector2? shotAim = NativeCombat.IsAimed(item) ? aim : null;
        if (eventKited || strafe || preserveRetreat || !LocalTerrain.Grounded(actor)) demo.AttackWhileMoving(direction, pressTicks, shotAim, Ready);
        else demo.Attack(direction, pressTicks, shotAim, Ready);
        NativeCombat.FocusSummons(actor, threat);
        defenseAttack = (threat, identity, demo.AttackSequence, weapon, demo.ActorGeneration, demo.StopRevision, probe.ControllerToken);
        defenseInputSequence = demo.AttackSequence;
        defenseInputEpoch = demo.InputSequence;
        demo.RecordAttackStart(direction, pressTicks, "defense");
        if (!eventKited) TryDefenseJump(demo, actor);
        waypoint = null;
        terrainRoute.Clear();
        DefenseDecision = "target_found";
        return true;
    }

    private static bool MoonPressure(Player actor, NPC threat) =>
        (Main.pumpkinMoon && NPC.GetNPCInvasionGroup(threat.type) == -2 ||
         Main.snowMoon && NPC.GetNPCInvasionGroup(threat.type) == -1) &&
        (WorldEvents.MoonBoss(threat.type) || actor.WithinRange(threat.Center, 224f));

    // Guard may jump in place, but Stay, idle and a later input owner must remain untouched.
    internal void TryDefenseJump(DemoPlayerSystem demo, Player actor)
    {
        if (!demo.Role.AllowCombat) return;
        if (Following && EventSupport != null && defenseAttack is { Target: { active: true, life: > 0 } threat } &&
            ModContent.GetInstance<MultiplayerProbe>() is { ControllerValid: true } probe &&
            (eventKiting || Risk.Imminent || Risk.IncomingShot || threat.boss || MoonPressure(actor, threat)))
        {
            if (Risk.TryEvaluateKite(demo, actor, threat, SupportCenter(Main.player[probe.ControllerSlot]), 320f,
                LocalCombat.ObservationRange, ref eventKiteState, out var kite))
            {
                demo.SetRouteInput(horizontal: kite.Horizontal, vertical: kite.Vertical, jump: kite.Jump, dash: kite.Dash);
                eventKiting = true;
                return;
            }
            eventKiting = false;
        }
        if (!Risk.BossRush || stationary || !(Following || Returning || guardPoint.HasValue) ||
            defenseInputEpoch != demo.InputSequence || defenseInputSequence != demo.AttackSequence ||
            demo.MovementInputActive || actor.HeldItem.channel || !actor.releaseJump || !LocalTerrain.Grounded(actor)) return;
        if (Risk.Choose(demo, actor, null) is { Press: > 0 } escape) demo.TryGroundJump(escape.Press);
    }

    internal BehaviorCandidate ConsiderRetreat(DemoPlayerSystem demo, Player actor, Player owner, Perception sense,
        bool workPaused, bool defenseAvailable, out CombatRisk.Escape destination, Vector2? returnAnchor = null)
    {
        destination = default;
        ulong now = Main.GameUpdateCount;
        BehaviorCandidate Reject(string why) => new(LocalBehavior.Retreat, 0, why, false);
        bool defendPost = !stationary && guardPoint.HasValue && (Risk.BossRush || Risk.IncomingShot) &&
            (!demo.MovementInputActive || defenseRoute.OwnsInput(demo) || retreatRoute.OwnsInput(demo));
        if (!sense.Hostile || !(Following || Returning || workPaused || defendPost)) return Reject("retreat_not_applicable");
        bool urgent = Risk.BossRush || Risk.IncomingShot || Risk.Contacts > 1 || Risk.Critical(actor);
        if (!returnAnchor.HasValue && defenseAvailable && !Risk.BossRush && !Risk.IncomingShot && Risk.Contacts <= 1) return Reject("prefer_defense");
        if (retreatGoal is { } previous && now < retreatUntil &&
            (OwnsRetreatInput(demo) || retreatRoute.Planning))
        {
            destination = previous;
            return new(LocalBehavior.Retreat, 96, "continue_retreat", Urgent: true);
        }
        if (now < nextRetreat || retreats >= 3 && !urgent) return Reject("retreat_budget");
        if (Risk.ChooseEscape(demo, actor, (Following || Returning) && !owner.dead ? owner : null, defendPost ? guardPoint : eventPost, returnAnchor) is not { } escape)
            return Reject("no_safer_station");
        destination = escape;
        return new(LocalBehavior.Retreat, urgent ? 96 : 66, Risk.IncomingShot ? "evade_shot" : "avoid_contact", Urgent: true);
    }

    internal bool ExecuteRetreat(DemoPlayerSystem demo, Player actor, CombatRisk.Escape destination)
    {
        EndPursuit(demo);
        if (destination.Brake)
        {
            EndRetreat(demo);
            if (terrainRoute.OwnsInput(demo) || waypoint.HasValue && waypointSequence == demo.InputSequence)
                demo.StopMovement();
            waypoint = null;
            terrainRoute.Clear();
            DefenseDecision = "braking";
            return true;
        }
        if (retreatGoal != destination)
        {
            EndRetreat(demo);
            retreatGoal = destination;
            retreatUntil = Main.GameUpdateCount + 36;
            nextRetreat = retreatUntil + 6;
            retreats++;
        }
        if (retreatRoute.Evade(demo, actor, destination) == RouteProgress.Moving)
        {
            waypoint = null;
            terrainRoute.Clear();
            DefenseDecision = "retreating";
            return true;
        }
        EndRetreat(demo);
        DefenseDecision = "retreat_finished_or_blocked";
        return false;
    }

    private void EndRetreat(DemoPlayerSystem demo)
    {
        if (retreatRoute.OwnsInput(demo)) demo.Stop();
        retreatRoute.Clear();
        retreatGoal = null;
    }

    internal void YieldSafety(DemoPlayerSystem demo, string reason)
    {
        EndPursuit(demo);
        EndRetreat(demo);
        DefenseDecision = reason;
    }

    private void ResetFollowRoute(DemoPlayerSystem demo)
    {
        if (terrainRoute.OwnsInput(demo) || waypoint.HasValue && waypointSequence == demo.InputSequence)
            demo.StopMovement();
        terrainRoute.Clear();
        movement.Clear();
        waypoint = null;
        retryEventRoute = 0;
    }

    // Only the event order may span a native death. Never transfer input or work to a new actor.
    internal void CheckEvent(DemoPlayerSystem demo, MultiplayerProbe probe)
    {
        if (EventSupport is not { } kind) return;
        if (!probe.ControllerValid || controllerToken != probe.ControllerToken || stopRevision != demo.StopRevision ||
            demo.Actor is not { } actor || !ReferenceEquals(actor, eventActor) || !NativeCombat.IsAuthoritativeActor(actor) ||
            generation != demo.ActorGeneration && !(awaitingRespawn && !actor.dead && demo.ActorGeneration == generation + 1))
        {
            Clear();
            return;
        }
        if (!WorldEvents.Active(kind) || !demo.Role.AllowCombat)
        {
            ResetFollowRoute(demo);
            ClearDefense();
            EndFollow();
            probe.NotifyController($"[TPA] 已结束{kind}协防。");
            return;
        }
        if (actor.dead)
        {
            if (!awaitingRespawn)
            {
                ResetFollowRoute(demo);
                ClearDefense();
                eventPost = null;
                awaitingRespawn = true;
            }
            return;
        }
        if (awaitingRespawn)
        {
            if (generation == demo.ActorGeneration) { Clear(); return; }
            generation = demo.ActorGeneration;
            awaitingRespawn = false;
        }
        bool down = Main.player[probe.ControllerSlot].dead;
        if (down != eventPost.HasValue)
        {
            ResetFollowRoute(demo);
            eventPost = down ? actor.Bottom : null;
            eventKiteState = default;
            eventKiting = false;
            focus = null;
        }
        int wave = WorldEvents.Wave(kind);
        if (wave <= observedWave) return;
        focus = null;
        if (observedWave > 0)
            probe.NotifyController($"[TPA] {kind}第 {wave} 波。{GrowthAdvisor.CombatReadiness(actor)}");
        observedWave = wave;
    }

    internal void Update(DemoPlayerSystem demo, MultiplayerProbe probe, bool hostile)
    {
        if (guardPoint is Vector2 post)
        {
            if (!probe.ControllerValid || generation != demo.ActorGeneration || demo.Actor is not { dead: false } guard ||
                !NativeCombat.IsAuthoritativeActor(guard))
            {
                Clear();
                return;
            }
            if (guard.itemAnimation > 0 || demo.AttackInputActive || hostile) return;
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
            if (EventSupport != null) MovementDecision = "defending_event_site";
            else Finish(demo, probe, "你已倒下，AI 已停下等候。");
            return;
        }
        if (Main.GameUpdateCount < retryEventRoute) return;
        float distanceX = Math.Abs(offset.X);
        Vector2 followGoal = owner.Bottom;
        if (Following && EventSupport != null && LocalTerrain.Grounded(owner))
        {
            // An event defender can hold nearby instead of routing inside a
            // shelter. Keep the existing leash, visibility checks and route safety.
            // A moon defender on a platform above the shelter is already inside the
            // 320px support radius. Don't path through its solid roof between swings.
            bool aboveShelter = (Main.pumpkinMoon || Main.snowMoon) && offset.Y >= 48f &&
                offset.LengthSquared() <= 320f * 320f && LocalTerrain.IsPlatform(actor, actor.Bottom) &&
                !Collision.CanHitLine(actor.position, actor.width, actor.height, owner.position, owner.width, owner.height);
            if (!terrainRoute.Dropping && (aboveShelter || offset.LengthSquared() <= 144f * 144f) && LocalTerrain.Grounded(actor) &&
                !NativeSurvival.EnvironmentalDanger(actor))
            {
                if (terrainRoute.OwnsInput(demo) || waypoint.HasValue && waypointSequence == demo.InputSequence)
                    demo.StopMovement();
                waypoint = null;
                terrainRoute.Clear();
                movement.Clear();
                MovementDecision = "in_range";
                return;
            }
            if (offset.Y >= 48f && !Collision.CanHitLine(actor.position, actor.width, actor.height,
                    owner.position, owner.width, owner.height))
            {
                Vector2 roof = LocalTerrain.GroundNear(owner.Bottom - new Vector2(0, 96));
                if (roof.Y < owner.Bottom.Y && TerrainRoute.Standable(actor, roof))
                    followGoal = roof;
            }
        }
        if (waitForPathUntil != 0)
        {
            ulong now = Main.GameUpdateCount;
            if (now >= waitForPathUntil)
            {
                EndFollow();
                probe.NotifyController("[TPA] 通道仍未打通，已停下等候。开路后可以再叫我跟随。");
                return;
            }
            MovementDecision = "waiting_for_path";
            if (now < nextPathCheck || demo.MovementInputActive) return;
            nextPathCheck = now + 15;
            if (!FlatFollowCandidate() || !TerrainRoute.CanWalkStraight(actor, actor.Bottom, offset.X)) return;
            waitForPathUntil = 0;
        }
        // Keep the probe bounded to 64 half-tile samples, with no new search or fall permission.
        bool FlatFollowCandidate() => distanceX <= 32 * 16 && Math.Abs(offset.Y) <= 2 &&
            !actor.wet && !actor.mount.Active && !actor.pulley && LocalTerrain.Grounded(actor) &&
            LocalTerrain.Grounded(owner) && LocalTerrain.UnsupportedGroundMovement(actor) == null;
        if (terrainRoute.InProgress || actor.pulley || actor.wet || actor.mount.Active ||
            owner.wet && distanceX <= 96 ||
            distanceX > 144f && (NativeMinecart.FindNearestTrackTile(actor.Bottom).HasValue ||
                NativeDash.CanStartNow(actor) && LocalTerrain.Grounded(actor)) ||
            LocalTerrain.Grounded(owner) && (Math.Abs(offset.Y) >= 24f && distanceX <= 96 ||
                waypoint.HasValue && demo.NavigationFailed))
        {
            bool failedWalk = waypoint.HasValue && demo.NavigationFailed;
            waypoint = null;
            RouteProgress route = terrainRoute.Advance(demo, actor, followGoal, 16, 16, failedWalk, allowFallDamage);
            if (route == RouteProgress.Moving)
            {
                MovementDecision = terrainRoute.Dropping ? "dropping_platform" : "routing_terrain";
                return;
            }
            if (route == RouteProgress.Blocked)
            {
                string reason = terrainRoute.DescribeFailure("附近地形未找到可通行的路线");
                if (Following && !Assisting && EventSupport == null && !allowFallDamage &&
                    terrainRoute.LastFailure is "local_search_budget" or "no_local_path" &&
                    FlatFollowCandidate() && !TerrainRoute.CanWalkStraight(actor, actor.Bottom, offset.X))
                {
                    if (terrainRoute.OwnsInput(demo)) demo.StopMovement();
                    terrainRoute.Clear();
                    movement.Clear();
                    waitForPathUntil = Main.GameUpdateCount + 300;
                    nextPathCheck = Main.GameUpdateCount + 15;
                    MovementDecision = "waiting_for_path";
                    probe.NotifyController($"[TPA] {reason}，我等 5 秒，平路打通后继续跟随。");
                    return;
                }
                Finish(demo, probe, $"{reason}，AI 已停下等候。");
                return;
            }
            if (route == RouteProgress.Arrived)
            {
                movement.Clear();
                MovementDecision = "in_range";
                if (returning)
                {
                    Finish(demo, probe, "已回到你身边，原地等候。");
                    guardPoint = actor.Bottom;
                }
                return;
            }
        }
        if (LocalTerrain.UnsupportedGroundMovement(actor) != null)
        {
            Finish(demo, probe, "当前环境不支持普通地表导航，AI 已停下等候。");
            return;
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
        bool paceOnFlatGround = !returning && owner.velocity.X * direction >= 0.25f && Math.Abs(offset.Y) < 2f &&
            LocalTerrain.Grounded(owner) && LocalTerrain.Grounded(actor) &&
            TerrainRoute.CanWalkStraight(actor, actor.Bottom, Math.Min(distanceX, 96f) * direction);
        float targetVelocity = paceOnFlatGround ? owner.velocity.X : 0;
        // Leave room for native braking if the controller stops abruptly.
        float safeGap = FollowMovement.SettleDistance + GroundNavigation.BrakingDistance(actor,
            Math.Min(Math.Abs(targetVelocity), actor.accRunSpeed));
        float step = paceOnFlatGround ? Math.Clamp(distanceX - safeGap, 0, 96f) :
            Math.Min(clear || distanceX > FollowMovement.ChaseDistance
                ? chaseDistance - (FollowMovement.SettleDistance - GroundNavigation.Tolerance) : distanceX, 96f);
        float targetX = actor.position.X + direction * step;
        if (waypoint is float currentTarget && demo.NavigationActive)
        {
            // The settle band can stop us early, so keep a step that still ends on the owner's side.
            float oldStep = (currentTarget - actor.position.X) * direction;
            if (oldStep >= -GroundNavigation.Tolerance && oldStep <= distanceX + GroundNavigation.Tolerance)
            {
                // Refresh the moving destination every tick, including the first tick it stops.
                if ((paceOnFlatGround || demo.NavigationTracksMotion || step - oldStep >= 24f ||
                    step < 96 && step - oldStep > GroundNavigation.Tolerance) &&
                    demo.ExtendMoveTo(targetX, 90, targetVelocity))
                    waypoint = targetX;
                if (waypointSequence == demo.InputSequence && !paceOnFlatGround &&
                    Math.Abs(offset.Y) < 2 && actor.releaseJump && LocalTerrain.Grounded(owner) &&
                    demo.CurrentMotion(actor) is { } motion)
                {
                    int press = TerrainRoute.RunningJumpPress(actor, direction,
                        distanceX - FollowMovement.SettleDistance, motion);
                    if (press > 0) demo.TryGroundJump(press);
                }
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
        if (demo.MoveTo(targetX, 90, out _, targetVelocity: targetVelocity))
        {
            waypoint = targetX;
            waypointSequence = demo.InputSequence;
        }
        else Finish(demo, probe, "找不到可走的位置，AI 已停下等候。");
    }

    private static int? DefenseSlot(Player actor, NPC threat) =>
        SurvivalEquipment.WeaponSlot(actor, threat, conserveArrows: !CombatRisk.Urgent(actor, threat) &&
            Vector2.Dot(threat.velocity, threat.Center - actor.Center) >= 0) is int slot and >= 0 ? slot : null;

    // Passive self-defense strictly keeps the 160px boundary. Only an explicitly ordered
    // active EventSupport defense (e.g. Pumpkin Moon / Frost Moon / Blood Moon) may engage
    // visible incoming event enemies across LocalCombat.ObservationRange (480px) without expanding movement leash.
    private bool CanEngage(Player actor, NPC npc, Player? owner = null)
    {
        if (Eligible(actor, npc, owner)) return true;
        if (!Following || EventSupport is not { } kind || !WorldEvents.Active(kind) || owner == null)
            return false;
        return npc.active && actor.WithinRange(npc.Center, LocalCombat.ObservationRange) &&
            LocalCombat.IsHostile(npc) && (owner.dead || WorldEvents.Priority(npc, owner) > 0) &&
            Collision.CanHitLine(actor.position, actor.width, actor.height, npc.position, npc.width, npc.height);
    }

    private static bool Eligible(Player actor, NPC npc, Player? owner = null) =>
        npc.active && actor.WithinRange(npc.Center, 160) && LocalCombat.IsHostile(npc) &&
        (npc.Hitbox.Intersects(actor.Hitbox) ||
         Vector2.Dot(npc.Center - actor.Center, npc.velocity) <= 0 ||
         owner is { active: true, dead: false } && npc.target == owner.whoAmI &&
         owner.WithinRange(npc.Center, 128) && Vector2.Dot(npc.Center - owner.Center, npc.velocity) < 0) &&
        Collision.CanHitLine(actor.position, actor.width, actor.height, npc.position, npc.width, npc.height);

    internal static bool InDanger(Player actor) => Main.npc.Any(n => Eligible(actor, n) && CombatRisk.Urgent(actor, n));

    private void EndPursuit(DemoPlayerSystem demo)
    {
        if (defenseRoute.OwnsInput(demo)) demo.Stop();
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
        // A failed approach ends this route, not the ongoing event. Retry after a short
        // cooldown while leaving defense and survival available to arbitration.
        if (EventSupport != null && Following)
        {
            ResetFollowRoute(demo);
            retryEventRoute = Main.GameUpdateCount + 60;
            MovementDecision = "event_route_blocked";
            return;
        }
        Clear();
        demo.Stop();
        probe.NotifyController("[TPA] " + message);
    }
}
