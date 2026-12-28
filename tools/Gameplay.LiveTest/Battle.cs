using System;
using System.Linq;
using System.Collections.Generic;
using System.Text.Json;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.DataStructures;

namespace TerrariaPlayerAgent.Common;

public sealed partial class MultiplayerTasks
{
    internal bool LivePaused => workPause.Active;
}

public sealed partial class LiveTest
{
    private readonly HashSet<int> attackInputs = new();
    private int weaponType, battleGeneration, hitCount, manaBefore, manaLow, summonTick, enemyStep, firstDamage;
    private bool observedSummon, observedProjectile, observedChannel, alternateWeapon, defense, contact, workPaused, workResumed;
    private object? identity;
    private string? interruptedWork;
    private int battleOffset;
    private object BattleTrace => new
    {
        weaponType,
        attackInputs = attackInputs.Count,
        hitCount,
        firstDamage,
        manaBefore,
        manaLow,
        observedProjectile,
        observedSummon,
        observedChannel,
        alternateWeapon,
        defense,
        contact,
        workPaused,
        workResumed,
        enemyStep,
        enemyY = enemy?.Center.Y,
        enemyVy = enemy?.velocity.Y,
        enemyId = enemy?.whoAmI
    };

    private void PrepareBattle(Player p)
    {
        attackInputs.Clear();
        if (Case.setup == "boss") PrepareBoss(p);
        identity = interruptedWork = null;
        observedSummon = observedProjectile = observedChannel = alternateWeapon = defense = contact = workPaused = workResumed = false;
        hitCount = summonTick = firstDamage = enemyStep = 0;
        battleGeneration = Demo.ActorGeneration;
        battleOffset = Id switch
        {
            "ranged" => 14,
            "ranged-retreat" or "whip" => 4,
            "ranged-chase" => 24,
            "ranged-cover" => 15,
            "melee-step" => 11,
            "sentry" or "channel" or "charge" or "missile" => 10,
            "melee" or "yoyo" or "flail" or "minion" or "single-hit" or "no-ammo" => 6,
            _ => 0
        };
        if (Id == "fish-defense") { Main.dayTime = false; Main.time = 1200; }
        weaponType = Id switch
        {
            "melee" or "melee-step" or "single-hit" => ItemID.IronBroadsword,
            "ranged" or "ranged-retreat" or "ranged-chase" or "ranged-cover" or "no-ammo" => ItemID.WoodenBow,
            "minion" => ItemID.SlimeStaff,
            "sentry" => ItemID.StaffoftheFrostHydra,
            "whip" => ItemID.BlandWhip,
            "yoyo" => ItemID.WoodYoyo,
            "flail" => ItemID.BallOHurt,
            "missile" => ItemID.MagicMissile,
            "charge" => ItemID.ChargedBlasterCannon,
            "channel" => ItemID.BookStaff,
            "fish-defense" => ItemID.FieryGreatsword,
            _ => 0
        };
        if (weaponType != 0)
        {
            Item w = new Item(weaponType);
            p.inventory[Id == "fish-defense" ? 1 : 0] = w;
            if (w.mana > 0) { p.ConsumedManaCrystals = 9; p.statMana = p.statManaMax = 200; }
            if (Id == "no-ammo") p.inventory[1] = new Item(ItemID.IronBroadsword);
            else if (weaponType == ItemID.WoodenBow) p.inventory[54] = new Item(ItemID.WoodenArrow, 40);
        }
        manaLow = manaBefore = p.statMana;
        if (Id is "ranged-cover" or "melee-step")
            for (int j = 1; j <= (Id == "ranged-cover" ? 3 : 1); j++) Main.tile[X + 7, Y - j].ResetToType(TileID.Stone);
        if (Id is "auto-heal" or "heal-cooldown" or "no-potion")
        {
            p.statLife = 44;
            if (Id != "no-potion") p.inventory[1] = new Item(ItemID.LesserHealingPotion, 2);
            if (Id == "heal-cooldown")
            {
                p.potionDelay = 600;
                p.AddBuff(BuffID.PotionSickness, 600);
            }
        }
    }

    private bool SpawnTarget(Player p, int offset)
    {
        int slot = NPC.NewNPC(new EntitySource_Misc("LiveTest"), (int)p.Center.X + offset * 16, (int)p.Bottom.Y, NPCID.BlueSlime);
        if (slot >= Main.maxNPCs || !Main.npc[slot].active || Main.npc[slot].type != NPCID.BlueSlime)
        { if (Id != "minion") Finish("BLOCKED", "No Blue Slime spawn"); return false; }
        enemy = Main.npc[slot];
        identity = enemy.GetGlobalNPC<CombatHitProbe>().SpawnIdentity;
        initialLife = enemy.life;
        Log("spawn", new { slot, enemy.type, initialLife, x = enemy.Center.X, y = enemy.Center.Y });
        return true;
    }

    private bool BattleReady(Player p) => Case.setup == "boss" ? SpawnBoss(p) : Id == "minion" || battleOffset == 0 || SpawnTarget(p, battleOffset);

    private void BattleEvent(JsonElement e)
    {
        if (Case.setup == "boss" && received) BossEvent(e);
        if (!received || enemy is not { } target || Demo.Actor is not { } p || Demo.ActorGeneration != battleGeneration ||
            !ReferenceEquals(target, Main.npc[target.whoAmI]) || !ReferenceEquals(identity, target.GetGlobalNPC<CombatHitProbe>().SpawnIdentity)) return;
        string? kind = e.GetProperty("kind").GetString();
        if (kind == "hurt" && e.GetProperty("npc").GetInt32() == target.whoAmI && e.GetProperty("damage").GetInt32() > 0)
        {
            contact = true;
            return;
        }
        if (kind is not ("attack-input" or "item-hit" or "projectile-hit" or "summon-spawn")) return;
        int sequence = e.GetProperty("attackSequence").GetInt32();
        if (kind == "attack-input")
        {
            if (e.GetProperty("attacker").GetInt32() != p.whoAmI) return;
            bool defensive = e.GetProperty("source").GetString() == "defense";
            defense |= defensive;
            if (!defensive && e.GetProperty("item").GetInt32() != weaponType) alternateWeapon = true;
            if (defensive == (Id == "fish-defense") && e.GetProperty("item").GetInt32() == weaponType)
                attackInputs.Add(sequence);
            return;
        }
        if (!attackInputs.Contains(sequence) || e.GetProperty("item").GetInt32() != weaponType) return;
        if (kind == "summon-spawn") { observedSummon = true; return; }
        if (e.GetProperty("attacker").GetInt32() != p.whoAmI || e.GetProperty("npc").GetInt32() != target.whoAmI ||
            e.GetProperty("npcType").GetInt32() != NPCID.BlueSlime || e.GetProperty("damage").GetInt32() <= 0 ||
            e.GetProperty("targetLifeAfter").GetInt32() >= initialLife ||
            kind == "projectile-hit" && e.GetProperty("projectileOwner").GetInt32() != p.whoAmI) return;
        damage += e.GetProperty("damage").GetInt32();
        if (hitCount++ == 0) firstDamage = age;
        projectileHit |= kind == "projectile-hit";
    }

    private bool ObserveBattle(Player p)
    {
        if (Case.setup == "boss") return ObserveBoss(p);
        if (Id is "auto-heal" or "heal-cooldown" or "no-potion")
        {
            // Only introduce the threat after the order has entered the server.
            if (age >= 12 && enemy == null && !SpawnTarget(p, 1)) return true;
            int left = Count(p, ItemID.LesserHealingPotion);
            if (Id == "auto-heal" && age > 45 && p.potionDelay > 0 && left == 1 && p.statLife > 44 &&
                replies.Contains("治疗药水")) { Pass(); return true; }
            if (Id != "auto-heal" && age > 90 && contact)
            {
                if (Id == "heal-cooldown" ? left == 2 && p.potionDelay is > 0 and < 600 : left == 0 && p.statLife < 44 && p.potionDelay == 0) Pass();
                else Finish("FAIL", "Unexpected use or healing after contact");
                return true;
            }
            if (age >= Case.limit && !contact) { Finish("INCONCLUSIVE", "No contact injury observed"); return true; }
            return false;
        }
        if (weaponType == 0) return false;
        if (enemy is { active: true } n && Math.Abs(n.velocity.X) + Math.Abs(n.velocity.Y) > .1f) enemyStep++;
        manaLow = Math.Min(manaLow, p.statMana);
        observedChannel |= p.channel;
        bool minion = false, originalMinion = false;
        foreach (var q in Main.ActiveProjectiles)
        {
            if (q.owner != p.whoAmI) continue;
            minion |= q.minion;
            if (NativeCombat.FindWeaponShot(q) is { } shot && shot.ItemType == weaponType &&
                shot.Generation == battleGeneration && attackInputs.Contains(shot.AttackSequence))
            {
                observedProjectile = true;
                originalMinion |= q.minion;
            }
        }
        if (Id == "fish-defense")
        {
            if (wet && enemy == null && Tasks.CurrentGoalId is { } goal)
            {
                interruptedWork = goal;
                if (!SpawnTarget(p, -2)) return true;
            }
            if (interruptedWork != null && Tasks.CurrentGoalId == interruptedWork)
            {
                workPaused |= Tasks.LivePaused;
                if (workPaused && !Tasks.LivePaused && defense && damage > 0)
                {
                    foreach (var b in Main.ActiveProjectiles)
                        if (b.bobber && b.wet && b.owner == p.whoAmI) workResumed = true;
                    if (workResumed && stopped == 0) { stopped = age; revision = Demo.StopRevision; Send("action", "stop"); }
                }
            }
            return false;
        }
        if (Id == "no-ammo")
        {
            if (age < 75) return false;
            if (accepted == false && !alternateWeapon && attackInputs.Count == 0 && (replies.Contains("弹药") || replies.Contains("箭"))) Pass();
            else Finish("FAIL", "Expected ammunition refusal without changing the ordered weapon");
            return true;
        }
        if (accepted == false) { Finish("FAIL", "Equipped combat order rejected"); return true; }
        if (alternateWeapon) { Finish("FAIL", "Unrequested weapon used"); return true; }
        if (accepted != true || enemy == null || damage == 0 || enemy.life >= initialLife) return false;
        if (weaponType == ItemID.IronBroadsword && projectileHit) return false;
        if (weaponType == ItemID.WoodenBow && (!projectileHit || Count(p, ItemID.WoodenArrow) >= 40)) return false;
        if (Id == "melee-step" && p.Center.X - start < 48 || Id == "ranged-retreat" && start - p.Center.X < 16 ||
            Id == "ranged-chase" && p.Center.X - start < 16) return false;
        if (Id == "single-hit")
        {
            if (Tasks.CurrentGoalId != null || age < firstDamage + 30) return false;
            if (hitCount != 1) { Finish("FAIL", "Ordered one hit but observed additional command hits"); return true; }
        }
        if (Case.suite == "special")
        {
            if (!projectileHit || !observedProjectile || p.inventory[0].mana > 0 && manaLow >= manaBefore) return false;
            if (Id is "minion" or "sentry" && !observedSummon) return false;
            if (Id is "charge" or "missile" or "yoyo" && !observedChannel) return false;
            if (Id == "minion")
            {
                if (summonTick == 0) { summonTick = age; revision = Demo.StopRevision; Send("action", "stop"); return false; }
                if (age < summonTick + 45 || Demo.StopRevision <= revision) return false;
                if (!interrupted)
                {
                    if (!originalMinion) { Finish("FAIL", "Ordinary stop removed minion"); return true; }
                    interrupted = true; Send("goal", "解除召唤");
                    return false;
                }
                if (originalMinion || !replies.Contains("已解除召唤") || age < summonTick + 90) return false;
                if (minion) Log("independent-resummon", new { defense, originalMinion });
            }
        }
        Pass();
        return true;
    }

    private void EndBattle()
    {
        identity = null;
    }
}
