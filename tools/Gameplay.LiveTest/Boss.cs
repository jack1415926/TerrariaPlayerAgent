using System;
using System.Linq;
using System.Text.Json;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ModLoader;

namespace TerrariaPlayerAgent.Common;

public sealed partial class LiveTest
{
    private int bossHits, bodyDamage, handDamage, injuries, lostLife, closeTicks, observedTicks;
    private float rangeSum;
    private bool changedPhase, sawRush, sawHands;
    private double oldTime;
    private bool oldDay;

    private void PrepareBoss(Player p)
    {
        oldTime = Main.time;
        oldDay = Main.dayTime;
        Main.dayTime = false;
        Main.time = 1200;
        bossHits = bodyDamage = handDamage = injuries = lostLife = closeTicks = observedTicks = 0;
        rangeSum = 0;
        changedPhase = sawRush = sawHands = false;
        p.ConsumedLifeCrystals = 15;
        p.statLife = p.statLifeMax = 400;
        p.inventory[0] = new Item(ItemID.Musket);
        p.inventory[1] = new Item(ItemID.FieryGreatsword);
        p.inventory[54] = new Item(ItemID.MusketBall, 60);
        p.inventory[2] = new Item(ItemID.HealingPotion, 2);
    }

    private bool SpawnBoss(Player p)
    {
        bool eye = Id == "boss-eye";
        int type = eye ? NPCID.EyeofCthulhu : NPCID.SkeletronHead;
        if (NPC.AnyNPCs(type)) { Finish("BLOCKED", "Boss already present"); return false; }
        int slot = NPC.NewNPC(new EntitySource_Misc("LiveTest"), (int)p.Center.X + 128,
            (int)p.Center.Y - 100, type, Target: p.whoAmI);
        if (slot >= Main.maxNPCs || Main.npc[slot].type != type)
        { Finish("BLOCKED", "Boss unavailable"); return false; }
        enemy = Main.npc[slot];
        identity = enemy.GetGlobalNPC<CombatHitProbe>().SpawnIdentity;
        // Seed only the starting condition. Native AI owns transformation, hand spawns and rushes.
        if (eye) enemy.life = enemy.lifeMax * 45 / 100;
        else enemy.ai[2] = 720;
        initialLife = enemy.life;
        Log("boss-start", new { slot, enemy.type, initialLife, Main.expertMode });
        return true;
    }

    private bool Hand(NPC n) => n.active && n.type == NPCID.SkeletronHand && n.ai[1] == enemy?.whoAmI;

    private void BossEvent(JsonElement e)
    {
        if (enemy == null || Demo.Actor is not { } p || Demo.ActorGeneration != battleGeneration) return;
        string? kind = e.GetProperty("kind").GetString();
        if (kind == "hurt" && e.GetProperty("victim").GetInt32() == p.whoAmI)
        {
            injuries++;
            lostLife += e.GetProperty("damage").GetInt32();
        }
        if (kind is not ("item-hit" or "projectile-hit") || e.GetProperty("attacker").GetInt32() != p.whoAmI ||
            kind == "projectile-hit" && e.GetProperty("projectileOwner").GetInt32() != p.whoAmI) return;
        int slot = e.GetProperty("npc").GetInt32(), dealt = e.GetProperty("damage").GetInt32();
        if (slot == enemy.whoAmI && ReferenceEquals(identity, enemy.GetGlobalNPC<CombatHitProbe>().SpawnIdentity))
            bodyDamage += dealt;
        else if (Hand(Main.npc[slot])) handDamage += dealt;
        else return;
        bossHits++;
    }

    private bool ObserveBoss(Player p)
    {
        if (enemy is not { active: true } n || !ReferenceEquals(n.GetGlobalNPC<CombatHitProbe>().SpawnIdentity, identity) ||
            p.dead || accepted == false)
        { Finish("FAIL", "Rejected, dead or encounter lost"); return true; }
        observedTicks++;
        float range = p.Distance(n.Center);
        rangeSum += range;
        if (range < 96) closeTicks++;
        bool eye = n.type == NPCID.EyeofCthulhu;
        changedPhase |= eye ? n.ai[0] == 3 : n.ai[1] == 1;
        sawRush |= eye ? n.ai[0] == 3 && n.ai[1] is 2 or 4 : n.ai[1] == 1 && n.velocity.LengthSquared() > 1;
        sawHands |= !eye && Main.npc.Any(Hand);
        if (age % 12 == 0) Log("boss-state", new { n.ai, range, n.damage, n.defense, p.selectedItem, p.statLife,
            targetsActor = n.target == p.whoAmI, pattern = BossTactics.Read(n).Pattern.ToString(), p.controlLeft, p.controlRight, p.controlJump });
        if (age < Case.limit - 30) return true;
        Log("boss-metrics", new { bossHits, bodyDamage, handDamage, injuries, lostLife, closeTicks, observedTicks,
            meanRange = rangeSum / observedTicks, turns, distance, airborne, changedPhase, sawRush, sawHands,
            ammo = Count(p, ItemID.MusketBall), potions = Count(p, ItemID.HealingPotion) });
        if (!changedPhase || !sawRush || !eye && !sawHands) Finish("INCONCLUSIVE", "Missing native phases");
        else if (accepted != true || bossHits == 0 || bodyDamage + handDamage <= 0) Finish("FAIL", "No attributed damage");
        else Pass();
        return true;
    }

    private void EndBoss()
    {
        Main.dayTime = oldDay;
        Main.time = oldTime;
        if (enemy == null || !ReferenceEquals(identity, enemy.GetGlobalNPC<CombatHitProbe>().SpawnIdentity)) return;
        if (enemy.type == NPCID.SkeletronHead)
            foreach (NPC n in Main.npc.Where(Hand)) n.active = false;
        enemy.active = false;
    }
}
