using System;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace TerrariaPlayerAgent.Common;

public sealed partial class LiveTest
{
    private int stalls, turns, sign, shots;
    private float peak, distance, lastX;
    private bool wet, bite, airborne, lostMount, projectileHit;
    private object Physics => new { stalls, turns, shots, peak, distance, wet, bite, airborne, lostMount, projectileHit, motion = MotionTrace, battle = BattleTrace };

    private void PreparePhysics(Player p)
    {
        stalls = turns = sign = shots = 0;
        peak = distance = 0;
        lastX = p.Center.X;
        wet = bite = airborne = lostMount = projectileHit = false;
        p.potionDelay = 0;
        p.ClearBuff(BuffID.PotionSickness);
        if (Id == "potion") { p.statLife = 60; p.inventory[0] = new Item(ItemID.LesserHealingPotion); }
        if (Id == "step")
            for (int i = 6; i < 10; i++) Main.tile[X + i, Y - 1].ResetToType(TileID.Stone);
        if (Id == "ranged")
        {
            p.inventory[0] = new Item(ItemID.WoodenBow);
            p.inventory[54] = new Item(ItemID.WoodenArrow, 40);
        }
        PrepareMotion(p);
        PrepareBattle(p);
        if (Case.suite != "fishing") return;
        for (int x = X + 4; x < X + 24; x++)
            for (int y = Y; y < Y + 10; y++)
            {
                var tile = Main.tile[x, y];
                tile.ClearEverything();
                tile.LiquidType = LiquidID.Water;
                tile.LiquidAmount = 255;
            }
        p.inventory[0] = new Item(ItemID.GoldenFishingRod);
        if (Id != "fish-no-bait") p.inventory[54] = new Item(Id == "fish-protect" ? ItemID.TruffleWorm : ItemID.MasterBait, 20);
    }

    private bool FishingCancelled()
    {
        if (Tasks.LiveReceipt is not { } receipt || ReferenceEquals(receipt, priorReceipt)) return false;
        var state = System.Text.Json.JsonSerializer.SerializeToElement(receipt);
        return state.GetProperty("id").GetString() == boundGoal && boundGoal != null &&
            state.GetProperty("acceptedTick").GetUInt64() >= inputTick && state.GetProperty("status").GetString() == "cancelled";
    }

    private bool FishingSettled(Player p)
    {
        if (!Receipt("goal_reached", out var evidence) || evidence.GetProperty("successfulCatches").GetInt32() < 1) return false;
        var catches = evidence.GetProperty("catches").EnumerateArray().Where(c => c.GetProperty("Received").GetInt32() > 0)
            .GroupBy(c => c.GetProperty("Type").GetInt32()).ToArray();
        return catches.Length > 0 && catches.All(group => Count(p, group.Key) == group.Sum(c => c.GetProperty("Received").GetInt32()));
    }

    private void TrackPhysics(Player p)
    {
        float vx = p.velocity.X;
        int now = Math.Abs(vx) < .05f ? 0 : Math.Sign(vx);
        if (now == 0) stalls++;
        else { if (sign != 0 && sign != now) turns++; sign = now; }
        distance += Math.Abs(p.Center.X - lastX);
        lastX = p.Center.X;
        peak = Math.Max(peak, Math.Abs(vx));
        airborne |= !LocalTerrain.Grounded(p);
        lostMount |= Case.setup == "slime" && !p.mount.Active;
        elapsedMotion++;
        if (p.controlRight) rightPresses++;
        if (Vector2.Distance(previousFeet, p.Bottom) > 48) discontinuity = true;
        previousFeet = p.Bottom;
        sawDash |= NativeDash.IsDashing(p);
        if (Id == "dash-work-stop" && sawDash && stopped == 0)
        { stopped = age; revision = Demo.StopRevision; Send("action", "stop"); }
    }

    private bool ObservePhysicsOnly(Player p)
    {
        if (Id is "flat" or "walk-speed" or "mount-slime-movement" or "step" && age >= 175)
        {
            if (discontinuity || accepted != true || rightPresses < 60) Finish("INCONCLUSIVE", "Movement input or continuity not observed");
            else if (Id == "mount-slime-movement" && (lostMount || peak < 2.99f || p.mount.Type != MountID.Slime))
                Finish("FAIL", "Mount lost or peak below walking reference");
            else if (p.Center.X - start < 320 || moving < 90 || !LocalTerrain.Grounded(p))
                Finish("FAIL", "Insufficient sustained travel or no landing");
            else Pass();
            return true;
        }
        if (Id == "potion" && accepted == true && p.statLife >= 95 && p.potionDelay > 0 && Count(p, ItemID.LesserHealingPotion) == 0)
        { Pass(); return true; }
        return WaitFor($"physics: age={age}, dx={p.Center.X - start:F1}, moving={moving}, life={p.statLife}");
    }

    private bool ObserveFishing(Player p)
    {
        if (Id == "fish-defense" && ObserveBattle(p)) return true;
        bool active = false;
        foreach (Projectile b in Main.ActiveProjectiles)
        {
            if (b.owner != p.whoAmI || !b.bobber) continue;
            active = true;
            if (b.wet && !wet) Log("wet", new { b.identity, b.type });
            wet |= b.wet;
            if (b.ai[0] == 0 && b.ai[1] < 0 && b.localAI[1] != 0 && !bite)
            { bite = true; Log("bite", new { b.identity, b.type }); }
        }
        if (active) shots++;
        if (Id is "fish-no-bait" or "fish-protect" && age >= 60)
        {
            if (accepted == false && shots == 0 && (Id == "fish-no-bait" ? replies.Contains("鱼饵") :
                replies.Contains("松露虫") && Count(p, ItemID.TruffleWorm) == 20)) Pass();
            else Finish("FAIL", "Expected refusal without bait consumption");
            return true;
        }
        if ((Id == "fish-stop" && wet || Id == "fish-defense" && workResumed) && accepted == true)
        {
            if (stopped == 0) { stopped = age; revision = Demo.StopRevision; Send("action", "stop"); }
            if (age > stopped + 30 && active) { Finish("FAIL", "Bobber remained after stop"); return true; }
            if (age >= stopped + 90 && Demo.StopRevision > revision && Tasks.CurrentGoalId == null && FishingCancelled()) { Pass(); return true; }
        }
        if (Id == "fish-catch" && wet && bite && !active && p.inventory.Skip(1).Take(49).Any(i => !i.IsAir) &&
            Tasks.CurrentGoalId == null && accepted == true && FishingSettled(p)) { Pass(); return true; }
        if (age >= Case.limit && wet && !bite && Id == "fish-catch")
        { Finish("INCONCLUSIVE", "No bite observed"); return true; }
        return WaitFor($"fishing: wet={wet}, bite={bite}, active={active}, stopped={stopped}, workResumed={workResumed}");
    }
}
