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
    private bool PrimeArena => Id is "boss-prime" or "boss-prime-post" or "boss-prime-long";
    private int damageAtExit, spinExit;
    private static readonly int[] ArenaSupplies = [ItemID.IronskinPotion, ItemID.RegenerationPotion,
        ItemID.SwiftnessPotion, ItemID.EndurancePotion, ItemID.PumpkinPie];

    private void PrepareArena(Player p)
    {
        // Start on the middle runway with a lower catch platform.
        for (int x = X - 75; x <= X + 75; x++)
        for (int y = Y - 36; y < Y + 20; y++)
        {
            var tile = Main.tile[x, y];
            tile.ClearEverything();
            if (y == Y || y == Y - 10 || y == Y + 10) tile.ResetToType(TileID.Platforms);
        }
        // Isolated test starts after preparation. Use vanilla buff IDs and durations.
        foreach (int type in ArenaSupplies)
        {
            var item = new Item(type);
            p.AddBuff(item.buffType, item.buffTime);
        }
    }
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
        if (PrimeArena || Id == "boss-duke")
        {
            p.armor[0] = new Item(ItemID.AdamantiteMask);
            p.armor[1] = new Item(ItemID.AdamantiteBreastplate);
            p.armor[2] = new Item(ItemID.AdamantiteLeggings);
            p.armor[3] = new Item(ItemID.HermesBoots);
            p.armor[4] = new Item(ItemID.ObsidianShield);
            p.inventory[2] = new Item(ItemID.GreaterHealingPotion, 2);
        }
        if (PrimeArena)
        {
            spinExit = damageAtExit = 0;
            p.inventory[0] = new Item(ItemID.Megashark);
            p.inventory[1].TurnToAir();
            p.inventory[54] = new Item(ItemID.CrystalBullet, 999);
            p.armor[3] = new Item(ItemID.LightningBoots);
            p.armor[5] = new Item(ItemID.HarpyWings);
            p.armor[6] = new Item(ItemID.RangerEmblem);
            p.armor[7] = new Item(ItemID.CharmofMyths);
            PrepareArena(p);
        }
    }

    private bool SpawnBoss(Player p)
    {
        if (PrimeArena)
        {
            Log("arena", new { gear = p.armor.Take(8).Select(i => i.type).ToArray(), p.statDefense,
                p.wingsLogic, p.noKnockback, buffs = p.buffType.Where(i => i > 0).ToArray() });
            if (!p.noKnockback || p.wingsLogic == 0 || ArenaSupplies.Any(type => !p.HasBuff(new Item(type).buffType)))
            { Finish("BLOCKED", "Missing native arena preparation"); return false; }
        }
        bool eye = Id == "boss-eye";
        int type = Id switch
        {
            "boss-duke" => NPCID.DukeFishron,
            "boss-laser" => NPCID.Retinazer,
            "boss-flame" => NPCID.Spazmatism,
            "boss-prime" or "boss-prime-post" or "boss-prime-long" => NPCID.SkeletronPrime,
            _ => eye ? NPCID.EyeofCthulhu : NPCID.SkeletronHead
        };
        if (NPC.AnyNPCs(type)) { Finish("BLOCKED", "Boss already present"); return false; }
        int slot = NPC.NewNPC(new EntitySource_Misc("LiveTest"), (int)p.Center.X + 128,
            (int)p.Center.Y - 100, type, Target: p.whoAmI);
        if (slot >= Main.maxNPCs || Main.npc[slot].type != type)
        { Finish("BLOCKED", "Boss unavailable"); return false; }
        enemy = Main.npc[slot];
        identity = enemy.GetGlobalNPC<CombatHitProbe>().SpawnIdentity;
        // Seed only the starting condition. Native AI owns transformation, hand spawns and rushes.
        if (eye || type == NPCID.DukeFishron) enemy.life = enemy.lifeMax * 45 / 100;
        else if (type is NPCID.Retinazer or NPCID.Spazmatism) enemy.life = enemy.lifeMax / 3;
        else if (!PrimeArena) enemy.ai[2] = 720;
        initialLife = enemy.life;
        Log("boss-start", new { slot, enemy.type, initialLife, Main.expertMode });
        return true;
    }

    private bool Hand(NPC n) => n.active && n.ai[1] == enemy?.whoAmI && (enemy?.type switch
    {
        NPCID.SkeletronHead => n.type == NPCID.SkeletronHand,
        NPCID.SkeletronPrime => n.type is NPCID.PrimeCannon or NPCID.PrimeLaser or NPCID.PrimeSaw or NPCID.PrimeVice,
        _ => false
    });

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
        if (Id == "boss-prime-long" && (p.dead || enemy is not { active: true } || age > 30 && Tasks.CurrentGoalId == null || age >= Case.limit - 30))
        {
            Log("boss-metrics", new { bossHits, bodyDamage, handDamage, injuries, lostLife, closeTicks, observedTicks,
                turns, distance, airborne, changedPhase, sawRush, sawHands, spinExit, remaining = enemy?.life,
                ammo = Count(p, ItemID.CrystalBullet), potions = Count(p, ItemID.GreaterHealingPotion) });
            if (!p.dead && accepted == true && bodyDamage >= initialLife && enemy is { life: <= 0 } defeated &&
                ReferenceEquals(identity, defeated.GetGlobalNPC<CombatHitProbe>().SpawnIdentity)) Pass();
            else Finish("FAIL", $"Defeat not confirmed: dead={p.dead}, remaining={enemy?.life}, age={age}");
            return true;
        }
        if (enemy is not { active: true } n || !ReferenceEquals(n.GetGlobalNPC<CombatHitProbe>().SpawnIdentity, identity) ||
            p.dead || accepted == false)
        { Finish("FAIL", "Rejected, dead or encounter lost"); return true; }
        observedTicks++;
        float range = p.Distance(n.Center);
        rangeSum += range;
        if (range < 96) closeTicks++;
        bool twin = n.type is NPCID.Retinazer or NPCID.Spazmatism;
        bool eye = twin || n.type == NPCID.EyeofCthulhu;
        bool duke = n.type == NPCID.DukeFishron;
        changedPhase |= duke ? n.ai[0] >= 5 : eye ? n.ai[0] == 3 : n.ai[1] == 1;
        sawRush |= duke ? n.ai[0] == 6 && n.velocity.LengthSquared() > 1 : eye ? n.ai[0] == 3 && n.ai[1] is 2 or 4 : n.ai[1] == 1 && n.velocity.LengthSquared() > 1;
        if (PrimeArena && sawRush && n.ai[1] == 0 && spinExit == 0)
        {
            spinExit = age;
            damageAtExit = bodyDamage;
        }
        bool barrage = twin && BossTactics.Read(n).Pattern == AttackPattern.Barrage;
        sawHands |= !eye && Main.npc.Any(Hand);
        if (age % 12 == 0) Log("boss-state", new { n.ai, range, n.damage, n.defense, p.selectedItem, p.statLife,
            targetsActor = n.target == p.whoAmI, pattern = BossTactics.Read(n).Pattern.ToString(), p.controlLeft, p.controlRight, p.controlJump });
        if (age < Case.limit - 30) return true;
        Log("boss-metrics", new { bossHits, bodyDamage, handDamage, injuries, lostLife, closeTicks, observedTicks,
            meanRange = rangeSum / observedTicks, turns, distance, airborne, changedPhase, sawRush, sawHands,
            spinExit, damageAtExit, ammo = Count(p, PrimeArena ? ItemID.CrystalBullet : ItemID.MusketBall), potions = Count(p, ItemID.HealingPotion) + Count(p, ItemID.GreaterHealingPotion) });
        if (!changedPhase || !(sawRush || barrage) || !duke && !eye && !sawHands) Finish("INCONCLUSIVE", "Missing native phases");
        else if (PrimeArena && (spinExit == 0 || Id == "boss-prime" && bodyDamage <= damageAtExit))
            Finish("FAIL", "No completed spin or no renewed head damage");
        else if (accepted != true || bossHits == 0 || bodyDamage + handDamage <= 0) Finish("FAIL", "No attributed damage");
        else Pass();
        return true;
    }

    private void EndBoss()
    {
        Main.dayTime = oldDay;
        Main.time = oldTime;
        if (enemy == null || !ReferenceEquals(identity, enemy.GetGlobalNPC<CombatHitProbe>().SpawnIdentity)) return;
        if (enemy.type is NPCID.SkeletronHead or NPCID.SkeletronPrime)
            foreach (NPC n in Main.npc.Where(Hand)) n.active = false;
        enemy.active = false;
    }
}
