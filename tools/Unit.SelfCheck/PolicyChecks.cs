using System;
using TerrariaPlayerAgent.Common;

namespace TerrariaPlayerAgent.UnitSelfCheck;

// Behavioral unit checks for pure policy/parsing/lease/movement modules.
internal static class PolicyChecks
{
    public static void Run(CheckRunner r)
    {
        CheckAttackPolicy(r);
        CheckTestEquipEnvFlag(r);
        CheckCollectionPolicy(r);
        CheckHostLease(r);
        CheckFollowMovement(r);
        CheckLocalGoals(r);
    }

    private static void CheckHostLease(CheckRunner r)
    {
        var lease = new AgentHostLease();
        string first = Guid.NewGuid().ToString("N"), second = Guid.NewGuid().ToString("N");
        r.Check("host lease rejects other sessions and ignores their disconnects",
            lease.Renew(first, 100) && !lease.Renew(second, 101));
        lease.Disconnect(second);
        r.Check("heartbeat extends only the active host lease",
            lease.Current(5000) == first && lease.Renew(first, 6000) && lease.Current(20999) == first);
        long generation = lease.Generation;
        r.Check("same session renewal preserves a live generation",
            lease.Renew(first, 20999) && lease.Generation == generation);
        r.Check("heartbeat on expiry boundary cannot revive a prior generation",
            lease.Renew(first, 35999) && lease.Generation != generation);
        generation = lease.Generation;
        lease.Disconnect(first);
        r.Check("reconnect invalidates ownership even with identical session text",
            lease.Renew(first, 36000) && lease.Generation != generation);
        r.Check("expired host can be replaced without replaying its ownership",
            lease.Current(51000) == null && lease.Renew(second, 51001) && !lease.Renew(first, 51002));
    }

    private static void CheckFollowMovement(CheckRunner r)
    {
        var follow = new FollowMovement();
        r.Check("follow enters and exits pursuit at different distances",
            !follow.ShouldChase(56, true, false) &&
            follow.ShouldChase(65, true, false) &&
            follow.ShouldChase(56, true, false) &&
            !follow.ShouldChase(40, true, false) &&
            !follow.ShouldChase(50, true, false));
        r.Check("an obstruction cannot count as arrival",
            follow.ShouldChase(36, false, false) && follow.ShouldChase(20, false, true));
        r.Check("short reversal releases old input before starting reverse leg",
            follow.AllowDirection(1, 20, false) &&
            !follow.AllowDirection(-1, 30, false) &&
            follow.AllowDirection(1, 39, false) &&
            !follow.AllowDirection(-1, 40, false) &&
            !follow.AllowDirection(-1, 51, false) &&
            follow.AllowDirection(-1, 52, false));
        r.Check("return turns immediately and clear resets state", follow.AllowDirection(1, 53, true));
        follow.Clear();
        r.Check("new follow accepts its first heading immediately", follow.AllowDirection(-1, 54, false));
    }

    private static void CheckCollectionPolicy(CheckRunner r)
    {
        r.Check("resource goal recognizes requested wood quantity and Chinese numbers",
            WoodCollectionPolicy.Parse("请帮我收集 10 个木材。") == 10 &&
            WoodCollectionPolicy.Parse("采集二十三个木材") == 23 &&
            WoodCollectionPolicy.Parse("帮我收集十个木材") == 10);
        r.Check("explicit delivery quantities parse Arabic and Chinese counts consistently",
            WoodCollectionPolicy.ParseQuantity("2") == 2 && WoodCollectionPolicy.ParseQuantity("二") == 2 &&
            WoodCollectionPolicy.ParseQuantity("两") == 2 && WoodCollectionPolicy.ParseQuantity("二十三") == 23 &&
            WoodCollectionPolicy.ParseQuantity("零十") == 0 && WoodCollectionPolicy.ParseQuantity("十零") == 0 &&
            WoodCollectionPolicy.ParseQuantity("999999999999") == 0);
        r.Check("ordinary short goals are unaffected",
            WoodCollectionPolicy.Parse("跟随我") == null && WoodCollectionPolicy.Parse("攻击蓝史莱姆") == null);
        r.Check("ambiguous or out-of-budget collection cannot fall through to a model goal",
            WoodCollectionPolicy.Parse("收集 10 个木材然后返回") == 0 &&
            WoodCollectionPolicy.Parse("采集 0 个木材") == 0 &&
            WoodCollectionPolicy.Parse("采集 201 个木材") == 0 &&
            WoodCollectionPolicy.Parse("收集十十个木材") == 0);
        r.Check("pickup is bounded by actual ground removal and inventory gain",
            WoodCollectionPolicy.Credit(8, 5, 7, 14) == 3 &&
            WoodCollectionPolicy.Credit(8, 0, 7, 9) == 2 &&
            WoodCollectionPolicy.Credit(8, 0, 20, 20) == 0 &&
            WoodCollectionPolicy.Credit(8, 8, 20, 30) == 0);
        r.Check("stacked drops only credit definitely originating in this task",
            WoodCollectionPolicy.OwnInTransfer(10, 6, 10) == 6 &&
            WoodCollectionPolicy.OwnInTransfer(10, 6, 5) == 1 &&
            WoodCollectionPolicy.OwnInTransfer(10, 6, 4) == 0 &&
            WoodCollectionPolicy.OwnInTransfer(6, 6, 3) == 3);
        var first = WoodCollectionPolicy.AssessPickup(10, 6, 5, 17, 22);
        var second = WoodCollectionPolicy.AssessPickup(5, first.ownLeft, 0, 22, 27);
        r.Check("taking a mixed stack in two native pickups credits task wood once",
            first == (1, 5) && second == (5, 0));
        r.Check("unentered or partial removals do not over-credit",
            WoodCollectionPolicy.AssessPickup(10, 6, 5, 17, 17) == (0, 1) &&
            WoodCollectionPolicy.AssessPickup(10, 6, 4, 17, 22) == (1, 4));
    }

    private static void CheckAttackPolicy(CheckRunner r)
    {
        r.Check("attack left/right parsing accepts bounded durations",
            MultiplayerAttackPolicy.TryParseCommand(["attack", "left"], out string left, out int leftSec) &&
            left == "attack_left" && leftSec == 1 &&
            MultiplayerAttackPolicy.TryParseCommand(["attack", "right", "1"], out string right, out int rightSec) &&
            right == "attack_right" && rightSec == 1);
        r.Check("invalid attack commands are rejected",
            !MultiplayerAttackPolicy.TryParseCommand(["attack", "left", "2"], out _, out _) &&
            !MultiplayerAttackPolicy.TryParseCommand(["attack", "left", "0"], out _, out _) &&
            !MultiplayerAttackPolicy.TryParseCommand(["attack"], out _, out _) &&
            !MultiplayerAttackPolicy.TryParseCommand(["attack", "up", "1"], out _, out _) &&
            !MultiplayerAttackPolicy.TryParseCommand(["attack", "left", "1", "x"], out _, out _) &&
            !MultiplayerAttackPolicy.TryParseCommand(["left", "1"], out _, out _));

        r.Check("attack directions map cleanly",
            MultiplayerAttackPolicy.TryDirection("attack_left", out int lDir) && lDir == -1 &&
            MultiplayerAttackPolicy.TryDirection("attack_right", out int rDir) && rDir == 1 &&
            !MultiplayerAttackPolicy.TryDirection("left", out _));

        r.Check("goal weapon resolution picks explicit weapon or current supported weapon",
            MultiplayerAttackPolicy.ResolveGoalWeapon("切换铁阔剑，然后攻击傀儡", StartingKit.CopperShortsword) == MultiplayerAttackPolicy.IronBroadsword &&
            MultiplayerAttackPolicy.ResolveGoalWeapon("攻击最近的傀儡", MultiplayerAttackPolicy.IronBroadsword) == MultiplayerAttackPolicy.IronBroadsword &&
            MultiplayerAttackPolicy.ResolveGoalWeapon("用手上的铜短剑打中傀儡一次", StartingKit.CopperShortsword) == StartingKit.CopperShortsword &&
            MultiplayerAttackPolicy.ResolveGoalWeapon("换成木剑，然后攻击傀儡", StartingKit.CopperShortsword) == MultiplayerAttackPolicy.WoodenSword &&
            MultiplayerAttackPolicy.ResolveGoalWeapon("用木弓射中傀儡", StartingKit.CopperShortsword) == MultiplayerAttackPolicy.WoodenBow);
        r.Check("unsupported and mixed weapon requests are rejected",
            MultiplayerAttackPolicy.ResolveGoalWeapon("先用木剑再用木弓攻击傀儡", StartingKit.CopperShortsword) == 0 &&
            MultiplayerAttackPolicy.ResolveGoalWeapon("换成银短剑，然后攻击傀儡", StartingKit.CopperShortsword) == 0 &&
            MultiplayerAttackPolicy.ResolveGoalWeapon("用乌木剑攻击傀儡", StartingKit.CopperShortsword) == 0 &&
            MultiplayerAttackPolicy.ResolveGoalWeapon("换武器后攻击傀儡", StartingKit.CopperShortsword) == 0 &&
            MultiplayerAttackPolicy.ResolveGoalWeapon("先用铜短剑，再换铁阔剑打傀儡", StartingKit.CopperShortsword) == 0);

        r.Check("valid attack parameters are accepted",
            MultiplayerAttackPolicy.Validate(true, true, true, true, StartingKit.CopperShortsword, -1, 1) == null &&
            MultiplayerAttackPolicy.Validate(true, true, true, true, MultiplayerAttackPolicy.IronBroadsword, 1, 1) == null);
        r.Check("invalid ownership, actor state, item, direction or duration is rejected",
            MultiplayerAttackPolicy.Validate(false, true, true, true, StartingKit.CopperShortsword, 1, 1) != null &&
            MultiplayerAttackPolicy.Validate(true, false, true, true, StartingKit.CopperShortsword, 1, 1) != null &&
            MultiplayerAttackPolicy.Validate(true, true, false, true, StartingKit.CopperShortsword, 1, 1) != null &&
            MultiplayerAttackPolicy.Validate(true, true, true, false, StartingKit.CopperShortsword, 1, 1) != null &&
            MultiplayerAttackPolicy.Validate(true, true, true, true, 1, 1, 1) != null &&
            MultiplayerAttackPolicy.Validate(true, true, true, true, 0, 1, 1) != null &&
            MultiplayerAttackPolicy.Validate(true, true, true, true, StartingKit.CopperShortsword, 0, 1) != null &&
            MultiplayerAttackPolicy.Validate(true, true, true, true, StartingKit.CopperShortsword, 1, 2) != null);
    }

    private static void CheckTestEquipEnvFlag(CheckRunner r)
    {
        string name = MultiplayerTestEquipPolicy.EnvironmentVariable;
        string? previous = Environment.GetEnvironmentVariable(name);
        try
        {
            Environment.SetEnvironmentVariable(name, null);
            bool offDefault = !MultiplayerTestEquipPolicy.Enabled;
            Environment.SetEnvironmentVariable(name, "0");
            bool offZero = !MultiplayerTestEquipPolicy.Enabled;
            Environment.SetEnvironmentVariable(name, "1");
            bool onOne = MultiplayerTestEquipPolicy.Enabled;
            r.Check("test equipment flag is enabled only when set to 1", offDefault && offZero && onOne);
        }
        finally
        {
            Environment.SetEnvironmentVariable(name, previous);
        }
    }

    private static void CheckLocalGoals(CheckRunner r)
    {
        r.Check("a question, quote or condition does not authorize an attack",
            MultiplayerLocalGoals.IsCombatDiscussion("你能攻击蓝史莱姆吗？") &&
            MultiplayerLocalGoals.IsCombatDiscussion("他说“攻击蓝史莱姆”") &&
            MultiplayerLocalGoals.IsCombatDiscussion("如果蓝史莱姆来了就攻击") &&
            !MultiplayerLocalGoals.IsCombatDiscussion("用木剑攻击蓝史莱姆一次"));
        r.Check("stop, stay, cease fire and permission are separate intents",
            MultiplayerLocalGoals.Parse("停止") == MultiplayerLocalGoal.Stop &&
            MultiplayerLocalGoals.Parse("别动") == MultiplayerLocalGoal.Stay &&
            MultiplayerLocalGoals.Parse("停手") == MultiplayerLocalGoal.HoldFire &&
            MultiplayerLocalGoals.IsCeaseFire("不要攻击蓝史莱姆") &&
            MultiplayerLocalGoals.Parse("允许攻击") == MultiplayerLocalGoal.AllowFire);
        r.Check("a negated weapon constraint is not positive authorization",
            MultiplayerLocalGoals.AmbiguousCombat("不要用弓，攻击傀儡") &&
            !MultiplayerLocalGoals.AmbiguousCombat("用铜短剑攻击傀儡"));
        r.Check("common local phrases stay local despite trailing punctuation",
            MultiplayerLocalGoals.Parse("跟随我，") == MultiplayerLocalGoal.Follow &&
            MultiplayerLocalGoals.Parse("停下！") == MultiplayerLocalGoal.Stop &&
            MultiplayerLocalGoals.Parse("STOP.") == MultiplayerLocalGoal.Stop);
        r.Check("composite local commands and unimplemented actions have explicit feedback",
            MultiplayerLocalGoals.Unsupported("回来，跟随我") != null &&
            MultiplayerLocalGoals.Unsupported("砍这颗树") != null &&
            MultiplayerLocalGoals.Unsupported("向挖掘10个土块") != null &&
            MultiplayerLocalGoals.Unsupported("靠近傀儡，用铜短剑打中一次，然后停下告诉我结果") == null);
    }
}
