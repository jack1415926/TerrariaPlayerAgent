using System;
using System.Globalization;
using Terraria;
using Terraria.ID;

namespace TerrariaPlayerAgent.Common;

// One short model action at a time. MultiplayerTasks verifies goal ownership and
// authorization before dispatch. Clearing this state never clears another action's inputs.
internal sealed class ModelInputSession
{
    private long? issuedSequence;
    private int attackSequence, attempts, attackDirection;
    private bool retreatStarted;
    private float originX;
    internal bool Interrupted { get; private set; }
    internal object? Hit { get; private set; }

    internal void Reset(float origin = 0)
    {
        issuedSequence = null;
        attackSequence = attempts = attackDirection = 0;
        retreatStarted = Interrupted = false;
        originX = origin;
        Hit = null;
    }

    internal bool Active(DemoPlayerSystem demo) => issuedSequence == demo.InputSequence &&
        (demo.MovementInputActive || demo.AttackInputActive ||
         attackSequence != 0 && attackSequence == demo.AttackSequence &&
         demo.Actor is { } actor && (actor.itemAnimation > 0 || actor.itemTime > 0));

    private void RecordInput(DemoPlayerSystem demo)
    {
        issuedSequence = demo.MovementInputActive || demo.AttackInputActive ? demo.InputSequence : null;
        Interrupted = false;
    }

    internal void YieldToSurvival(DemoPlayerSystem demo)
    {
        Interrupted |= Active(demo);
        Release();
        demo.Stop();
    }

    internal void Release() => issuedSequence = null;

    internal void Stop(DemoPlayerSystem demo, bool interrupted = false)
    {
        if (Active(demo))
        {
            Interrupted |= interrupted;
            demo.Stop();
        }
        Release();
    }

    // Native hit hooks can report a killing blow after the NPC has gone inactive.
    internal bool RecordHit(int sequence, int itemType, int? weapon, int damage, object hit)
    {
        if (Hit != null || attempts == 0 || damage <= 0 || sequence != attackSequence || itemType != weapon)
            return false;
        Hit = hit;
        return true;
    }

    internal string Execute(string command, DemoPlayerSystem demo, MultiplayerProbe probe,
        CombatSession combat, int? attackWeapon, bool holdFire, int? protectedNpc)
    {
        if (command == "/tpa stop") { Stop(demo); return "Input stopped."; }
        bool slimeGoal = combat.Target?.Type == NPCID.BlueSlime;
        if (command == "/tpa retreat")
        {
            if (!slimeGoal || Hit == null || retreatStarted || demo.Actor is not { } actor ||
                !NativeCombat.IsAuthoritativeActor(actor))
                throw new InvalidOperationException("退避仅在命中指定蓝史莱姆后可执行一次。");
            if (actor.itemAnimation > 0) throw new InvalidOperationException("请等待当前攻击动画结束后再退避。");
            int toward = combat.Resolve() is { } slime && Math.Abs(slime.Center.X - actor.Center.X) > 4f ?
                Math.Sign(slime.Center.X - actor.Center.X) : attackDirection;
            float retreatX = actor.position.X - 48f * toward;
            if (Math.Abs(retreatX - originX) > 288f)
                throw new InvalidOperationException("退避终点已超出本次战斗范围。");
            if (!demo.MoveTo(retreatX, 90, out string message)) throw new InvalidOperationException(message);
            RecordInput(demo);
            retreatStarted = true;
            probe.NotifyController("[TPA] 命中后正在退避。");
            return message;
        }
        if (combat.Lost || Hit != null) throw new InvalidOperationException("该战斗目标已结束出招。");
        if (command == "/tpa approach")
        {
            if (!demo.Role.AllowCombat)
                throw new InvalidOperationException("当前角色定位为后勤助手，不允许执行战斗接近动作。");
            if (combat.Resolve() is not { } npc || demo.Actor is not { } player ||
                !NativeCombat.IsAuthoritativeActor(player) ||
                Math.Abs(slimeGoal ? npc.Bottom.Y - player.Bottom.Y : npc.Center.Y - player.Center.Y) > 24f)
                throw new InvalidOperationException("靠近需要同层的指定目标。");
            float offset = npc.Center.X - player.Center.X;
            float standOff = attackWeapon == ItemID.WoodenBow ? 96 : 20;
            float step = offset - Math.Clamp(offset, -standOff, standOff);
            if (slimeGoal)
                step = Math.Clamp(step, -96f, 96f);
            float targetX = player.position.X + step;
            if (slimeGoal && Math.Abs(targetX - originX) > 240f)
                throw new InvalidOperationException("蓝史莱姆已超出本次战斗范围。");
            if (!demo.MoveTo(targetX, slimeGoal ? 90 : 180, out string message)) throw new InvalidOperationException(message);
            RecordInput(demo);
            probe.NotifyController(slimeGoal ? "[TPA] 正在靠近蓝史莱姆。" : "[TPA] 正在靠近傀儡。");
            return message;
        }
        string[] parts = command.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts is ["/tpa", "select", var slotText])
        {
            if (attackWeapon is not int weapon || demo.Actor is not { itemAnimation: 0 } player ||
                !NativeCombat.IsAuthoritativeActor(player))
                throw new InvalidOperationException("换装需要有效的战斗目标，且须等待攻击动画结束。");
            if (!int.TryParse(slotText, NumberStyles.None, CultureInfo.InvariantCulture, out int slot) ||
                slot is < 0 or >= 50 || player.inventory[slot].type != weapon ||
                !NativeCombat.IsSupportedServerWeapon(player.inventory[slot]))
                throw new InvalidOperationException($"该槽位没有本目标指定的{MultiplayerTasks.WeaponName(weapon)}。");
            if (!demo.SelectItem(slot)) throw new InvalidOperationException("无法选中该槽位。");
            return $"已选中{MultiplayerTasks.WeaponName(weapon)}（槽位 {slot}）。";
        }
        if (parts.Length >= 2 && parts[0] == "/tpa" && parts[1] == "attack")
        {
            if (!demo.Role.AllowCombat)
                throw new InvalidOperationException("当前角色定位为后勤助手，不允许执行战斗攻击。");
            if (combat.Resolve() is not { } npc || attempts >= 3 ||
                demo.Actor is not { itemAnimation: 0 } actor || actor.HeldItem.type != attackWeapon ||
                !NativeCombat.IsSupportedServerWeapon(actor.HeldItem) ||
                !MultiplayerAttackPolicy.TryParseCommand(parts[1..], out string action, out int duration) ||
                !MultiplayerAttackPolicy.TryDirection(action, out int direction))
                throw new InvalidOperationException("攻击需要指定目标、已就绪的指定武器和剩余次数。");
            if (holdFire && (!protectedNpc.HasValue || protectedNpc == npc.netID ||
                protectedNpc == NPCID.TargetDummy && npc.type == NPCID.TargetDummy))
                throw new InvalidOperationException("当前禁攻限制禁止攻击该目标。");
            float dx = npc.Center.X - actor.Center.X;
            bool bow = NativeCombat.IsWoodenBow(actor.HeldItem);
            if (!bow && slimeGoal && (Math.Abs(actor.position.X - originX) > 240f ||
                Math.Abs(npc.Bottom.Y - actor.Bottom.Y) > 24f || Math.Abs(dx) > 44f || dx * direction < -4f))
                throw new InvalidOperationException("请根据蓝史莱姆的当前位置调整距离或攻击方向。");
            string? invalid = MultiplayerAttackPolicy.Validate(probe.ControllerValid, true, !actor.dead,
                NativeCombat.IsAuthoritativeActor(actor), actor.HeldItem.type, direction, duration);
            if (invalid != null) throw new InvalidOperationException(invalid);
            if (bow && !NativeCombat.HasWoodenArrow(actor, actor.HeldItem))
                throw new InvalidOperationException("木弓缺少原生优先选中的木箭。");
            if (bow && (actor.itemTime > 0 || !CanBowShot(actor, npc, direction)))
                throw new InvalidOperationException("请等武器冷却，并确认目标在射击距离内、方向正确且无遮挡。");
            int ticks = bow ? 1 : duration * 60;
            demo.Attack(direction, ticks, bow ? npc.Center : null,
                bow ? () => combat.Resolve() == npc && CanBowShot(actor, npc, direction) : null);
            attempts++;
            attackSequence = demo.AttackSequence;
            attackDirection = direction;
            RecordInput(demo);
            demo.RecordAttackStart(direction, ticks);
            return $"开始使用{MultiplayerTasks.WeaponName(actor.HeldItem.type)}攻击。";
        }
        if (slimeGoal) throw new InvalidOperationException("蓝史莱姆目标使用 approach、attack 和 retreat 控制战斗范围。");
        if (!TryMovement(command, out string side, out double seconds))
            throw new InvalidOperationException("Only /tpa left/right [0-3 seconds] and /tpa stop are supported.");
        demo.Move(side == "left" ? -1 : 1, (int)Math.Ceiling(seconds * 60));
        RecordInput(demo);
        probe.NotifyController($"[TPA] 正在向{(side == "left" ? "左" : "右")}移动，最多 {seconds:F1} 秒。");
        return $"Moving {side} for {seconds:F2}s.";
    }

    internal static bool TryMovement(string command, out string side, out double seconds)
    {
        string[] parts = command.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        seconds = 2;
        side = "";
        if (parts.Length is < 2 or > 3 || parts[0] != "/tpa" || parts[1] is not ("left" or "right") ||
            (parts.Length == 3 && !double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out seconds)) ||
            !double.IsFinite(seconds) || seconds <= 0 || seconds > 3)
            return false;
        side = parts[1];
        return true;
    }

    private static bool CanBowShot(Player actor, NPC target, int direction) =>
        LocalCombat.CanAimAt(actor, target, actor.HeldItem.type, direction);
}
