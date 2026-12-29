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
    internal const int ObservationRange = 30 * 16;
    private const int DefaultMaxHorizontalTravel = 480;
    private const int SustainedBossHorizontalTravel = 1056;
    private const float DefaultEngageRange = 544f;
    private const float SustainedBossEngageRange = 960f;
    private static readonly Regex HitCountPattern = new(@"(?<count>[+\-−－]?(?:[0-9０-９]+|[零〇一二两三四五六七八九十百千万亿]+))\s*次",
        RegexOptions.CultureInvariant);
    private readonly TerrainRoute route = new() { PreserveCombat = true };
    private readonly Vector2 origin = actor.Bottom;
    // A player explicitly asking for a boss defeat can span multiple attack
    // cycles. Keep the original target, leash, stop revision and outer goal lifetime.
    internal static bool Sustained(NPC npc, string instruction, int? hits) =>
        npc.boss && npc.ModNPC == null && hits == null && instruction.StartsWith("击败", StringComparison.Ordinal);
    private readonly bool sustainedBoss = Sustained(target, instruction, requestedHits);
    private int MaxHorizontalTravel => sustainedBoss ? SustainedBossHorizontalTravel : DefaultMaxHorizontalTravel;
    private float EngageRange => sustainedBoss ? SustainedBossEngageRange : DefaultEngageRange;
    internal static ulong BossDuration(NPC npc, string instruction) =>
        npc.type == NPCID.TheDestroyer ? 10800UL :
        instruction.Contains("双子") || npc.type == NPCID.Plantera ? 7200UL : 4800UL;
    private readonly ulong deadline = Main.GameUpdateCount + (Sustained(target, instruction, requestedHits) ? BossDuration(target, instruction) : 1200UL);
    internal ulong Deadline => deadline;
    internal bool IsSustainedBoss => sustainedBoss;
    internal int BoundType => target.type;
    internal int SelectedWeapon => selectedWeapon;
    internal bool Flexible => flexible;
    internal int? RequestedHits => hitLimit;
    internal string Instruction => instruction;
    internal bool IsRepeat => repeat;

    internal static LocalCombat TransferSibling(Player actor, NPC sibling, LocalCombat previous, int weapon)
    {
        var next = new LocalCombat(actor, sibling, weapon, previous.Instruction, previous.IsRepeat, previous.Flexible, previous.RequestedHits)
        {
            HitCount = previous.HitCount,
            lastDamage = previous.lastDamage
        };
        next.overrideDeadline = previous.EffectiveDeadline;
        return next;
    }
    private ulong? overrideDeadline;
    private ulong EffectiveDeadline => overrideDeadline ?? deadline;

    internal static bool HasBoundSegmentInRange(Player actor, NPC head, float range)
    {
        if (actor.WithinRange(head.Center, range)) return true;
        if (head.type != NPCID.TheDestroyer) return false;
        for (int i = 0; i < Main.maxNPCs; i++)
        {
            NPC seg = Main.npc[i];
            if (seg.active && seg.life > 0 && seg.realLife == head.whoAmI && !seg.dontTakeDamage &&
                actor.WithinRange(seg.Center, range))
                return true;
        }
        return false;
    }

    internal static NPC ResolveAimTarget(Player actor, NPC current, Item item, bool extended, bool checkResources)
    {
        if (current.type != NPCID.TheDestroyer)
            return current;
        // During a Destroyer fight, clear close swarming Probes first (they fire laser barrages and drop 20 HP hearts).
        NPC? bestProbe = null;
        float bestProbeDist = 300f;
        for (int i = 0; i < Main.maxNPCs; i++)
        {
            NPC probe = Main.npc[i];
            if (!probe.active || probe.life <= 0 || probe.type != NPCID.Probe || probe.dontTakeDamage) continue;
            float d = Vector2.Distance(actor.Center, probe.Center);
            if (d >= bestProbeDist) continue;
            int pDir = probe.Center.X < actor.Center.X ? -1 : 1;
            if (!TryAim(actor, probe, item, pDir, extended, out _, checkResources)) continue;
            bestProbeDist = d;
            bestProbe = probe;
        }
        if (bestProbe != null) return bestProbe;
        // Prefer an unobstructed coil cluster arching near or below our platform for maximum multi-hit / star rain value.
        NPC? best = null;
        float bestScore = float.PositiveInfinity;
        void Consider(NPC candidate)
        {
            if (!candidate.active || candidate.life <= 0 || candidate.dontTakeDamage) return;
            float d = Vector2.Distance(actor.Center, candidate.Center);
            if (d > SustainedBossEngageRange) return;
            int segDir = candidate.Center.X < actor.Center.X ? -1 : 1;
            if (!TryAim(actor, candidate, item, segDir, extended, out _, checkResources)) return;
            int nearbyCoils = 0;
            for (int j = 0; j < Main.maxNPCs; j++)
            {
                NPC other = Main.npc[j];
                if (other.active && other.life > 0 && other.realLife == current.whoAmI &&
                    Vector2.DistanceSquared(other.Center, candidate.Center) <= 96f * 96f)
                    nearbyCoils++;
            }
            // Reward dense coil clusters and closer unobstructed segments near/below platform level.
            float score = d - Math.Min(nearbyCoils, 8) * 32f + (candidate.Center.Y < actor.Center.Y - 120f ? 120f : 0f);
            if (score < bestScore) { bestScore = score; best = candidate; }
        }
        Consider(current);
        for (int i = 0; i < Main.maxNPCs; i++)
        {
            NPC seg = Main.npc[i];
            if (seg.realLife == current.whoAmI) Consider(seg);
        }
        return best ?? current;
    }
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
    private int? pendingSummon;
    private readonly Dictionary<int, int> pendingHits = new();
    private ulong confirmUntil, blockedSince, repositionAfter, manaWaitUntil;
    private CombatRisk.Escape? repositionGoal;
    private Vector2? failedStation;
    internal bool Evading => repositionGoal.HasValue;
    private ulong retryStationAfter;
    private ulong? criticalSince, outsideSince;
    internal bool WaitingForTarget => outsideSince.HasValue;
    private int attackDirection, runwayDirection;
    private int autofireSequence = -1;
    private CombatRisk.KiteState kiteState;
    private bool kitingActive;
    private ulong nextArmJump;
    private bool positioned, equipped;
    private Vector2? retreatFrom;
    internal int HitCount { get; private set; }

    private bool CanContinuousAutofire(Item item, AttackForm form) =>
        !hitLimit.HasValue && !retreatBeforeShot && !item.channel && !form.Summon() &&
        form is AttackForm.Shot or AttackForm.Swing or AttackForm.Thrust or AttackForm.Spear or AttackForm.Whip &&
        actor.CanAutoReuseItem(item);

    private bool UsesAgileKite(NPC current, Item item, AttackForm form) =>
        !retreatBeforeShot && current.type != NPCID.TargetDummy &&
        (form == AttackForm.Shot || sustainedBoss) &&
        (current.boss || BossTactics.Read(current).Known);

    // An explicit weapon order still waits for the requested spell. For an
    // open loadout only, let the normal selector use a ready alternative first.
    internal bool HasReadyAlternative()
    {
        if (!flexible || retreatBeforeShot || !target.active || target.life <= 0) return false;
        int slot = SurvivalEquipment.WeaponSlot(actor, target);
        return slot >= 0 && actor.inventory[slot].mana == 0 && LocalCombat.InStrikeRange(actor, target,
            actor.inventory[slot], target.Center.X < actor.Center.X ? -1 : 1);
    }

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

    internal static bool IsHostile(NPC npc) => npc.active && npc.life > 0 && npc.type != NPCID.TargetDummy &&
        npc.CanBeChasedBy() && (npc.damage > 0 || npc.defDamage > 0);

    // Only compare already authorized, nearby candidates. NPC.target indicates attention, not a proven hit.
    internal static float TargetScore(Player actor, Player owner, NPC npc, int weapon = 0)
    {
        Vector2 delta = npc.Center - actor.Center;
        float distance = delta.Length();
        float closing = Vector2.Dot(actor.velocity - npc.velocity, delta) / Math.Max(1, distance);
        bool focused = npc.target == actor.whoAmI ||
            (!owner.dead && npc.target == owner.whoAmI && owner.WithinRange(npc.Center, 160));
        bool visible = Collision.CanHitLine(actor.position, actor.width, actor.height, npc.position, npc.width, npc.height);
        // Stop at the first feasible weapon. Full loadout ranking runs only for the winner.
        bool ready = false;
        for (int i = 0; visible && i < 50; i++)
        {
            Item item = actor.inventory[i];
            if (item.IsAir || weapon != 0 && item.type != weapon || !NativeCombat.IsSupportedServerWeapon(item)) continue;
            if (!InStrikeRange(actor, npc, item, delta.X < 0 ? -1 : 1)) continue;
            ready = true;
            break;
        }
        return WorldEvents.Priority(npc, owner) + BossTactics.Read(npc).Priority(owner, npc, ready) + (ready ? 110 : visible ? 0 : -160) + (focused ? 48 : 0) +
            Math.Clamp(closing * 9, -36, 54) + Math.Min(60, npc.damage) - distance - Math.Abs(delta.Y) * 0.35f;
    }

    private static bool IsRetreatOrder(string text) => text.Contains("退避") || text.Contains("然后后退");

    internal void ObserveHit(int attackSequence, int itemType, int damage)
    {
        if (damage <= 0) return;
        if (pendingHits.TryGetValue(attackSequence, out int weaponType) && weaponType == itemType)
        {
            if (hitLimit.HasValue) pendingHits.Remove(attackSequence);
            HitCount++;
            lastDamage = damage;
            return;
        }
        if (!hitLimit.HasValue && attackSequence == autofireSequence && itemType == selectedWeapon)
        {
            HitCount++;
            lastDamage = damage;
        }
    }

    internal void ObserveSummon(int sequence)
    {
        if (pendingSummon == sequence) pendingSummon = null;
    }

    internal bool AcceptsSummon(int type) => flexible || type == selectedWeapon;

    internal void ObserveSummonHit(int damage)
    {
        if (damage <= 0) return;
        HitCount++;
        lastDamage = damage;
    }

    internal string? Advance(DemoPlayerSystem demo, NPC? current, CombatRisk risk)
    {
        ulong now = Main.GameUpdateCount;
        string HitSummary() => $"已命中 {HitCount} 次（上次 {lastDamage} 点伤害）。";
        string Fail(string why) => (equipped ? $"已选中{actor.HeldItem.Name}。" : "") +
            (HitCount > 0 ? HitSummary() : "") + why;

        if (!demo.Role.AllowCombat) return Fail("当前角色定位为「后勤助手」，已终止战斗任务。");
        if (now >= EffectiveDeadline) return Fail(retreatFrom.HasValue ? "撤退超时，未确认拉开距离。" : "战斗超时，未完成目标。");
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
        if (current == null || current.life <= 0 || current.type != NPCID.TargetDummy && !IsHostile(current))
        {
            if (target.life > 0 || HitCount == 0) return Fail("目标已失效，无法继续攻击。");
            return hitLimit is int count ? Fail($"目标已击败，未达到指定的 {count} 次命中。") : HitSummary() + "目标已击败。";
        }
        if (Math.Abs(actor.Bottom.X - origin.X) > MaxHorizontalTravel)
            return Fail("目标离开本次战斗范围。");
        if (!HasBoundSegmentInRange(actor, current, EngageRange))
        {
            // A boss can briefly fly beyond sight while turning. Release the old
            // input, never pursue outside the original range or refresh the deadline.
            if (!sustainedBoss || outsideSince is ulong left && now - left >= 120)
                return Fail("目标离开本次战斗范围。");
            if (outsideSince == null)
            {
                outsideSince = now;
                demo.Stop();
                route.Clear();
                repositionGoal = null;
                kitingActive = false;
            }
            if (risk.Imminent || risk.CloseArmThreat) Reposition(demo, risk, now);
            return null;
        }
        outsideSince = null;
        var tactics = BossTactics.Read(current);
        if (tactics.Pattern == AttackPattern.Leaving) return Fail("目标正在脱离战斗，已停止追击。");
        if (actor.MinionAttackTargetNPC != current.whoAmI && NativeCombat.HasSummon(actor))
            NativeCombat.FocusSummons(actor, current);
        if (risk.Critical(actor) && risk.Overlapping)
        {
            criticalSince ??= now;
            if (now - criticalSince.Value >= 180) return Fail("危险持续，生命不足，我得先停止追击，请帮我脱险。");
        }
        else criticalSince = null;
        bool TryAgileKite(Item held)
        {
            AttackForm heldForm = CombatWeapon.Form(held);
            if (!UsesAgileKite(current, held, heldForm) ||
                !risk.TryEvaluateKite(demo, actor, current, origin, MaxHorizontalTravel, EngageRange, ref kiteState, out var kite))
            {
                kitingActive = false;
                return false;
            }
            if (route.OwnsInput(demo)) route.Clear();
            repositionGoal = null;
            demo.SetRouteInput(horizontal: kite.Horizontal, vertical: kite.Vertical, jump: kite.Jump, dash: kite.Dash);
            kitingActive = true;
            return true;
        }
        bool Space() => !retreatBeforeShot && current.type != NPCID.TargetDummy &&
            (TryAgileKite(actor.HeldItem) || Reposition(demo, risk, now) || KeepDistance(demo, current, risk));
        if (actor.itemAnimation > 0 || actor.itemTime > 0 || actor.reuseDelay > 0 || demo.AttackInputActive)
        {
            bool moving = false;
            if (actor.HeldItem.type == selectedWeapon)
            {
                if (demo.AttackInputActive && actor.HeldItem.channel)
                {
                    if (risk.Critical(actor)) demo.StopCombatOnly();
                    else if (risk.Imminent && now >= repositionAfter && risk.Choose(demo, actor, null) is { Press: > 0 } escape &&
                        escape.Feet == actor.Bottom && demo.TryGroundJump(escape.Press))
                        repositionAfter = now + 30;
                }
                else
                {
                    moving = Space();
                    if (!moving && now >= nextArmJump && !retreatBeforeShot &&
                        !actor.HeldItem.channel && (!demo.MovementInputActive || route.OwnsInput(demo)) &&
                        risk.JumpArm(demo, actor, current, origin.X, MaxHorizontalTravel))
                        nextArmJump = now + 30;
                    if (!moving && risk.BossRush && !actor.HeldItem.channel &&
                        now >= repositionAfter && !demo.MovementInputActive &&
                        risk.Choose(demo, actor, null) is { Press: > 0 } jump && demo.TryGroundJump(jump.Press))
                        repositionAfter = now + 24;
                }
                // Sustain native auto-reuse weapons seamlessly across TaskInterval ticks so fast guns
                // fire at their full native useTime without 3-tick polling gaps.
                Item held = actor.HeldItem;
                AttackForm heldForm = CombatWeapon.Form(held);
                if (CanContinuousAutofire(held, heldForm) && demo.OwnsWeaponUse(held))
                {
                    NPC liveAimTarget = ResolveAimTarget(actor, current, held, !retreatBeforeShot, checkResources: true);
                    int liveDir = liveAimTarget.Center.X < actor.Center.X ? -1 : 1;
                    if (!liveAimTarget.reflectsProjectiles &&
                        TryAim(actor, liveAimTarget, held, liveDir, !retreatBeforeShot, out Vector2 nextAim, checkResources: true))
                    {
                        var liveSpawn = current.GetGlobalNPC<CombatHitProbe>().SpawnIdentity;
                        bool StillReady()
                        {
                            if (current.type != NPCID.TargetDummy && !IsHostile(current) ||
                                !ReferenceEquals(Main.npc[current.whoAmI], current) ||
                                !ReferenceEquals(current.GetGlobalNPC<CombatHitProbe>().SpawnIdentity, liveSpawn) ||
                                !ReferenceEquals(held, actor.HeldItem)) return false;
                            NPC seg = ResolveAimTarget(actor, current, held, !retreatBeforeShot, !demo.OwnsWeaponUse(held));
                            int f = seg.Center.X < actor.Center.X ? -1 : 1;
                            if (!TryAim(actor, seg, held, f, !retreatBeforeShot, out Vector2 updated, !demo.OwnsWeaponUse(held)))
                                return false;
                            if (NativeCombat.IsAimed(held)) demo.RefreshAttackAim(updated, f);
                            return true;
                        }
                        demo.ContinueAttack(liveDir, MultiplayerAgentBridge.TaskInterval + 2,
                            NativeCombat.IsAimed(held) ? nextAim : null, StillReady);
                    }
                    else demo.StopCombatOnly();
                }
            }
            return null;
        }
        if (pendingSummon.HasValue)
            return Fail("未确认召唤物生成，已停止重复施法。");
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
        if (slot < 0 && NativeCombat.HasSummon(actor, AcceptsSummon))
        {
            Space();
            return null;
        }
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
                    Item staff = actor.inventory[magic];
                    if (!CombatWeapon.HasRoom(actor, staff, CombatWeapon.Form(staff)))
                        return Fail("当前召唤容量不足，未替换已有召唤物。");
                    if (manaWaitUntil == 0) manaWaitUntil = now + 240;
                    if (now < manaWaitUntil)
                    {
                        if (actor.selectedItem != magic) demo.SelectItem(magic);
                        return null;
                    }
                }
            }
            return Fail("没有满足弹药、魔力或使用条件的可用武器。");
        }
        manaWaitUntil = 0;
        if (actor.selectedItem != slot)
        {
            repositionGoal = null;
            if (!demo.SelectItem(slot)) return Fail("背包里没有可用的指定武器。");
            equipped = true;
            route.Clear();
        }
        selectedWeapon = actor.HeldItem.type;
        Item item = actor.HeldItem;
        AttackForm form = CombatWeapon.Form(item);
        bool ranged = form == AttackForm.Shot;
        bool repositioning = Space();
        if (current.reflectsProjectiles && item.shoot > ProjectileID.None)
            return Fail("目标正在反弹射弹，已停止使用这件武器。");
        if (!form.Summon() && hitLimit is int requested && attacks >= requested * (ranged ? 1 : 3))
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
        bool ReadyToFire(out Vector2 aim, out int facing)
        {
            NPC aimTarget = ResolveAimTarget(actor, current, item, !retreatBeforeShot, !demo.OwnsWeaponUse(item));
            facing = aimTarget.Center.X < actor.Center.X ? -1 : 1;
            return TryAim(actor, aimTarget, item, facing, !retreatBeforeShot, out aim, !demo.OwnsWeaponUse(item));
        }
        if ((minimumShotDistance == 0 || positioned && Math.Abs(dx) >= minimumShotDistance) && ReadyToFire(out Vector2 aim, out int aimDir))
        {
            if (repositioning && !kitingActive && (!route.OwnsInput(demo) || repositionGoal is { ChangeLevel: true })) return null;
            bool preserveMotion = repositioning || kitingActive || !LocalTerrain.Grounded(actor);
            if (!preserveMotion) route.Clear();
            blockedSince = 0;
            attackDirection = aimDir;
            var spawn = current.GetGlobalNPC<CombatHitProbe>().SpawnIdentity;
            bool ReadyAtUse()
            {
                if (current.type != NPCID.TargetDummy && !IsHostile(current) ||
                    !ReferenceEquals(Main.npc[current.whoAmI], current) ||
                    !ReferenceEquals(current.GetGlobalNPC<CombatHitProbe>().SpawnIdentity, spawn) ||
                    !ReferenceEquals(item, actor.HeldItem) ||
                    (minimumShotDistance > 0 && Math.Abs(current.Center.X - actor.Center.X) < minimumShotDistance) ||
                    !ReadyToFire(out Vector2 updatedAim, out int updatedDir)) return false;
                if (NativeCombat.IsAimed(item)) demo.RefreshAttackAim(updatedAim, updatedDir);
                return true;
            }
            Vector2? shotAim = NativeCombat.IsAimed(item) ? aim : null;
            bool autofire = CanContinuousAutofire(item, form);
            int pressTicks = autofire ? MultiplayerAgentBridge.TaskInterval + 2 : CombatWeapon.PressTicks(form);
            if (preserveMotion) demo.AttackWhileMoving(aimDir, pressTicks, shotAim, ReadyAtUse);
            else demo.Attack(aimDir, pressTicks, shotAim, ReadyAtUse);
            NativeCombat.FocusSummons(actor, current);
            if (form.Summon()) pendingSummon = demo.AttackSequence;
            else
            {
                pendingHits[demo.AttackSequence] = selectedWeapon;
                if (autofire) autofireSequence = demo.AttackSequence;
                attacks++;
            }
            confirmUntil = now + (form == AttackForm.Swing ? 12u : 90u);
            demo.RecordAttackStart(aimDir, pressTicks);
            return null;
        }

        if (repositioning) return null;
        if (risk.Critical(actor) || tactics.Pressure &&
            (risk.BossRush || Vector2.Dot(current.velocity, current.Center - actor.Center) > 0 ||
                form is AttackForm.Swing or AttackForm.Thrust or AttackForm.Spear))
        {
            if (route.OwnsInput(demo)) demo.StopMovement();
            route.Clear();
            return null;
        }
        float standOff = retreatBeforeShot ? retreatStandOff : StandOff(actor, item);
        int side = minimumShotDistance > 0 && !positioned ? initialDirection : direction;
        Vector2 goal = retreatBeforeShot ? LocalTerrain.GroundNear(current.Bottom - new Vector2(side * standOff, 0)) :
            AttackStation(actor, current, item, now < retryStationAfter ? failedStation : null) ??
                LocalTerrain.GroundNear(current.Bottom - new Vector2(side * standOff, 0));
        if (retreatBeforeShot && !positioned && (goal.X - origin.X) * -initialDirection < minimumRetreat + retreatTolerance)
            goal.X = origin.X - initialDirection * (minimumRetreat + retreatTolerance);
        if (Math.Abs(goal.X - origin.X) > MaxHorizontalTravel || !BossTactics.AllowsStation(actor, current, goal))
            return Fail("安全站位超出本次战斗范围或首领场地，停止追击。");
        RouteProgress progress = route.Advance(demo, actor, goal, retreatBeforeShot ? retreatTolerance : 8, 16);
        if (progress == RouteProgress.Moving) blockedSince = 0;
        else
        {
            if (!retreatBeforeShot && !route.Planning)
            {
                failedStation = goal;
                retryStationAfter = now + 45;
            }
            if (blockedSince == 0) blockedSince = now;
            if (now - blockedSince >= 150) return Fail(minimumShotDistance > 0 && !positioned ?
                "无法拉开到要求的站位，未射击。" : "找不到能接近目标并出招的路线。");
        }
        return null;
    }

    // Sample cheap geometry first. Only the winning destination goes to TerrainRoute.
    internal static Vector2? AttackStation(Player actor, NPC npc, Item item, Vector2? avoid = null, Player? leash = null)
    {
        int side = npc.Center.X < actor.Center.X ? -1 : 1;
        float standOff = StandOff(actor, item);
        float lead = Math.Clamp(npc.velocity.X * 6, -standOff / 2, standOff / 2);
        float best = float.PositiveInfinity;
        Vector2? station = null;
        ReadOnlySpan<float> offsets = [standOff, standOff * 0.6f, standOff * 1.3f, -standOff, -standOff * 0.6f];
        // A flying target need not have a platform underneath it. Also sample our current elevation.
        int levels = Math.Abs(npc.Bottom.Y - actor.Bottom.Y) > 16 ? 2 : 1;
        for (int level = 0; level < levels; level++)
        foreach (float offset in offsets)
        {
            float y = level == 0 ? npc.Bottom.Y : actor.Bottom.Y;
            Vector2 feet = LocalTerrain.GroundNear(new Vector2(npc.Center.X + lead - side * offset, y));
            if (avoid.HasValue && Vector2.DistanceSquared(feet, avoid.Value) < 16 * 16 ||
                leash != null && Vector2.DistanceSquared(feet, leash.Bottom) > 96 * 96 ||
                !TerrainRoute.Standable(actor, feet) || !BossTactics.AllowsStation(actor, npc, feet)) continue;
            float cost = Vector2.Distance(feet, actor.Bottom) * 0.25f + Math.Abs(offset - standOff);
            if (cost >= best) continue;
            Vector2 center = feet - new Vector2(0, actor.height / 2f);
            if (!TryAim(actor, npc, item, npc.Center.X < center.X ? -1 : 1, true, out _, from: center)) continue;
            best = cost;
            station = feet;
        }
        return station;
    }

    private bool Reposition(DemoPlayerSystem demo, CombatRisk risk, ulong now)
    {
        if (repositionGoal is { } previous)
        {
            if ((risk.Imminent || previous.ChangeLevel) && now < repositionAfter && (route.OwnsInput(demo) || route.Planning) &&
                route.Evade(demo, actor, previous) == RouteProgress.Moving) return true;
            if (route.OwnsInput(demo)) demo.StopMovement();
            route.Clear();
            repositionGoal = null;
        }
        if (now < repositionAfter) return false;
        var layer = WaitingForTarget ? null : risk.PlatformExit(actor, target, origin.X, MaxHorizontalTravel);
        if (layer == null && (!risk.Imminent ||
            !risk.BossRush && !risk.IncomingShot && risk.Contacts == 1 && !risk.Critical(actor) &&
                CombatWeapon.Form(actor.HeldItem) != AttackForm.Shot)) return false;
        float escapeLimit = MaxHorizontalTravel > 128 ? MaxHorizontalTravel - 64 : MaxHorizontalTravel;
        if ((layer ?? risk.Choose(demo, actor, null)) is not { } escape ||
            Math.Abs(escape.Feet.X - origin.X) > escapeLimit ||
            WaitingForTarget && !escape.ChangeLevel && escape.Feet != actor.Bottom) return false;
        if (escape.Brake)
        {
            if (route.OwnsInput(demo)) demo.StopMovement();
            route.Clear();
            return true;
        }
        repositionAfter = now + (escape.ChangeLevel ? 75u : 30u);
        if (route.OwnsInput(demo)) demo.StopMovement();
        route.Clear();
        if (route.Evade(demo, actor, escape) != RouteProgress.Moving) return false;
        repositionGoal = escape;
        return true;
    }

    private bool KeepDistance(DemoPlayerSystem demo, NPC target, CombatRisk risk)
    {
        Item item = actor.HeldItem;
        if (CombatWeapon.Form(item) != AttackForm.Shot) return false;
        float dx = target.Center.X - actor.Center.X;
        int side = dx < 0 ? -1 : 1;
        float gap = Math.Abs(dx);
        float preferred = StandOff(actor, item);
        var tactics = BossTactics.Read(target);
        if (target.type == NPCID.SkeletronPrime && tactics.Known &&
            tactics.Pattern is AttackPattern.Hover or AttackPattern.Windup or AttackPattern.Pursuit &&
            LocalTerrain.IsPlatform(actor, actor.Bottom) && InStrikeRange(actor, target, item, side))
        {
            if (actor.itemAnimation > 0 || demo.AttackInputActive) return route.OwnsInput(demo);
            // Regain runway during hover. Once the head is spinning, hold the
            // crossing direction instead of reversing each time it passes overhead.
            float displacement = actor.Bottom.X - origin.X;
            const int margin = 96;
            if (runwayDirection == 0 || displacement * runwayDirection > MaxHorizontalTravel - margin ||
                gap > 320 && side != runwayDirection)
                runwayDirection = Math.Abs(displacement) > margin ? -Math.Sign(displacement) : -side;
            if (risk.Strafe(demo, actor, target, route, origin.X, MaxHorizontalTravel - 32, runwayDirection))
                return true;
        }
        if (tactics.Pattern == AttackPattern.Transform && InStrikeRange(actor, target, item, side))
            return false;
        if (tactics.Pressure && InStrikeRange(actor, target, item, side))
        {
            // Cross an overhead windup before the dash locks in. Never run after a passing charge.
            if (actor.itemAnimation > 0 || demo.AttackInputActive) return route.OwnsInput(demo);
            bool closing = Vector2.Dot(target.Center - actor.Center, target.velocity) < 0;
            bool barrage = tactics.Pattern == AttackPattern.Barrage;
            return (barrage || tactics.Pattern == AttackPattern.Windup || closing) &&
                gap < preferred * (barrage ? 1.5f : 1f) &&
                risk.Strafe(demo, actor, target, route, origin.X, MaxHorizontalTravel);
        }
        bool retreating = gap < preferred * 0.70f && Math.Abs(target.Center.Y - actor.Center.Y) < preferred;
        if (!retreating && gap <= preferred * 1.35f ||
            !InStrikeRange(actor, target, item, side)) return false;

        if (actor.itemAnimation > 0)
        {
            if (route.WalkingAway(demo, actor.Bottom, actor.Center.X + (retreating ? -side : side)))
            {
                demo.StopMovement();
                route.Clear();
            }
            return route.OwnsInput(demo);
        }
        if (AttackStation(actor, target, item, Main.GameUpdateCount < retryStationAfter ? failedStation : null)
            is not Vector2 station || (station.X - actor.Center.X) * (retreating ? -side : side) < 16 ||
            Math.Abs(station.X - origin.X) > MaxHorizontalTravel) return false;
        var progress = route.Advance(demo, actor, station, 12, 16);
        if (progress == RouteProgress.Blocked)
        {
            failedStation = station;
            retryStationAfter = Main.GameUpdateCount + 45;
        }
        return progress == RouteProgress.Moving;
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
        AttackForm.Minion or AttackForm.Sentry => ObservationRange,
        AttackForm.Flail => 160,
        AttackForm.Guided or AttackForm.Charge => ObservationRange,
        // AI_099_2 applies string before attack speed. Keep a margin for a moving target.
        AttackForm.Yoyo => (ProjectileID.Sets.YoyosMaximumRange[item.shoot] * (player.yoyoString ? 1.25f : 1f) +
            (player.yoyoString ? 30 : 0)) * 4 / (1 + 3 / player.GetTotalAttackSpeed(Terraria.ModLoader.DamageClass.Melee)) * 0.85f,
        AttackForm.Whip => Math.Clamp(item.shootSpeed * item.useAnimation * player.whipRangeMultiplier *
            (CombatWeapon.Defaults(item.shoot)?.WhipSettings.RangeMultiplier ?? 1f) * 0.65f, 48, 240),
        AttackForm.Shot when CombatWeapon.TryResources(player, item, out _, out int type, out float speed) =>
            CombatWeapon.Estimate(type, speed, false, !player.wet).Distance,
        _ => 0
    };

    internal static float StandOff(Player player, Item item)
    {
        AttackForm form = CombatWeapon.Form(item);
        return Math.Clamp(Reach(player, item, form) * (form == AttackForm.Shot ? 0.65f : 0.55f), 20, 176);
    }

    internal static bool TryAim(Player player, NPC npc, Item item, int direction, bool extended, out Vector2 aim,
        bool checkResources = true, Vector2? from = null)
    {
        aim = npc.Center;
        Vector2 center = from ?? player.Center;
        Vector2 start = center + (player.MountedCenter - player.Center);
        if (!npc.active || npc.life <= 0 || player.dead ||
            (npc.Center.X - center.X) * direction < -2 ||
            !Collision.CanHitLine(center - player.Size / 2, player.width, player.height, npc.position, npc.width, npc.height))
            return false;

        AttackForm form = CombatWeapon.Form(item);
        if (form == AttackForm.None || npc.reflectsProjectiles && item.shoot > ProjectileID.None) return false;
        int projectile = item.shoot;
        float speed = item.shootSpeed;
        if (checkResources && !CombatWeapon.TryResources(player, item, out _, out projectile, out speed)) return false;
        Vector2 offset = npc.Center - start;
        float range = form == AttackForm.Shot ? 0 : Reach(player, item, form);
        if (form.Summon())
        {
            if (offset.LengthSquared() > range * range) return false;
            aim = npc.Center - new Vector2(0, 16);
            if (form == AttackForm.Sentry)
            {
                // Prefer a clear patch of ground between the actor and the target.
                aim = Vector2.Lerp(center, npc.Center, 0.5f);
                var tile = aim.ToTileCoordinates();
                if (!WorldGen.InWorld(tile.X, tile.Y, 2)) return false;
                int y = tile.Y;
                while (y < Main.maxTilesY - 2 && y < tile.Y + 16 && !WorldGen.SolidTile(tile.X, y)) y++;
                if (y == tile.Y || y >= tile.Y + 16 || y >= Main.maxTilesY - 2) return false;
                aim.Y = y * 16 - 24;
            }
            return !Collision.SolidCollision(aim - new Vector2(8), 16, 16);
        }
        if (form == AttackForm.Swing)
            return Math.Abs(offset.X) <= range && Math.Abs(npc.Bottom.Y - (center.Y + player.height / 2f)) <=
                Math.Clamp(item.height * player.GetAdjustedItemScale(item), 28, 70);
        if (form != AttackForm.Shot)
            return offset.LengthSquared() <= range * range;
        if (!checkResources && item.useAmmo != AmmoID.None &&
            CombatWeapon.TryResources(player, item, out _, out int loaded, out float loadedSpeed))
            (projectile, speed) = (loaded, loadedSpeed);
        var path = CombatWeapon.Estimate(projectile, speed, extended, !player.wet && !npc.wet);
        if (path.Speed <= 0 || offset.LengthSquared() > path.Distance * path.Distance) return false;
        Vector2 velocity = npc.type == NPCID.TargetDummy ? Vector2.Zero : npc.velocity;
        float flight = InterceptTime(offset, velocity, path.Speed);
        if (path.Model is not (CombatWeapon.Path.Direct or CombatWeapon.Path.WoodenArrow))
        {
            // Aim near the observed hitbox. Do not project an unknown AI over the full flight.
            float lead = path.Model switch
            {
                CombatWeapon.Path.Homing => 0,
                CombatWeapon.Path.Returning => 2,
                // The intact crystal bullet flies straight at constant velocity before splitting on impact.
                CombatWeapon.Path.Splitting => 18,
                _ => 4
            };
            Vector2 nearby = aim + velocity * Math.Min(flight, lead);
            if (Collision.CanHitLine(start, 1, 1, nearby, 1, 1)) aim = nearby;
            aim = ClearInterveningAppendage(start, npc, aim, Math.Min(flight, lead));
            return true;
        }
        bool arrow = path.Model == CombatWeapon.Path.WoodenArrow;
        if (!float.IsFinite(flight) || flight * path.Speed > path.Distance) return false;
        aim += velocity * Math.Min(flight, 36);
        if (arrow) aim.Y -= WoodenArrowDrop(flight * path.Updates);
        else aim = ClearInterveningAppendage(start, npc, aim, Math.Min(flight, 18));
        if (!path.Collides) return true;
        // Sample the predicted path itself. Short CanHitLine segments near the floor
        // can reject a clear shot because an adjacent tile is solid.
        int steps = Math.Clamp((int)MathF.Ceiling(Vector2.Distance(start, aim) / 6), 1, 128);
        for (int step = 1; step <= steps; step++)
        {
            float fraction = (float)step / steps;
            Vector2 point = Vector2.Lerp(start, aim, fraction);
            if (arrow) point.Y += WoodenArrowDrop(flight * fraction * path.Updates);
            if (Collision.SolidCollision(point - new Vector2(2), 4, 4)) return false;
        }
        return true;
    }

    // When aiming at a large boss (e.g. Skeletron Prime's head), lower/front appendages can sit directly
    // on the ray to npc.Center. Pick the interior point of the bound target's hitbox with the widest
    // clearance around intervening hostile NPCs (accounting for projectile spread and arm velocity).
    private static Vector2 ClearInterveningAppendage(Vector2 start, NPC target, Vector2 aim, float flight)
    {
        if (!target.boss || target.width < 48 && target.height < 48) return aim;
        float RayClearance(Vector2 end)
        {
            Vector2 delta = end - start;
            float lenSq = delta.LengthSquared();
            if (lenSq < 1f) return float.PositiveInfinity;
            float minClearance = float.PositiveInfinity;
            for (int i = 0; i < Main.maxNPCs; i++)
            {
                NPC other = Main.npc[i];
                if (!other.active || other.life <= 0 || other.friendly || ReferenceEquals(other, target) ||
                    other.realLife >= 0 && other.realLife == target.whoAmI || other.dontTakeDamage) continue;
                Vector2 relNow = other.Center - start;
                float t = Vector2.Dot(relNow, delta) / lenSq;
                if (t is <= 0.02f or >= 1.05f) continue;
                float dt = Math.Clamp(flight * Math.Clamp(t, 0f, 1f), 0f, 8f);
                Vector2 predicted = other.Center + other.velocity * dt;
                Vector2 closest = start + delta * Math.Clamp(Vector2.Dot(predicted - start, delta) / lenSq, 0f, 1f);
                float clearance = Math.Max(Math.Abs(closest.X - predicted.X) - other.width * 0.5f,
                    Math.Abs(closest.Y - predicted.Y) - other.height * 0.5f);
                if (clearance < minClearance) minClearance = clearance;
            }
            return minClearance;
        }
        float centerClear = RayClearance(aim);
        if (centerClear >= 12f) return aim;
        float dx = target.width * 0.34f;
        float dy = target.height * 0.34f;
        ReadOnlySpan<Vector2> offsets =
        [
            new(0, -dy * 0.7f), new(-dx * 0.7f, -dy * 0.5f), new(dx * 0.7f, -dy * 0.5f),
            new(0, -dy), new(-dx, -dy * 0.7f), new(dx, -dy * 0.7f),
            new(-dx, 0), new(dx, 0), new(0, dy * 0.75f)
        ];
        Vector2 best = aim;
        float bestClear = centerClear;
        foreach (Vector2 offset in offsets)
        {
            Vector2 candidate = aim + offset;
            if (!Collision.CanHitLine(start, 1, 1, candidate, 1, 1)) continue;
            float clear = RayClearance(candidate);
            if (clear > bestClear + 2f)
            {
                bestClear = clear;
                best = candidate;
                if (bestClear >= 24f) break;
            }
        }
        return best;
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
        return c == 0 ? 0 : float.PositiveInfinity;
    }

    private static float WoodenArrowDrop(float flightTicks)
    {
        // Terraria 1.4.4.9 plain arrow AI adds 0.1 px/tick to Y velocity from its 15th update.
        float fallingTicks = Math.Max(0, flightTicks - 14);
        return 0.05f * fallingTicks * (fallingTicks + 1);
    }
}
