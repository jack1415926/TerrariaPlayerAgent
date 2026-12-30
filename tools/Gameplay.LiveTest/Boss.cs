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
    private int bossHits, bodyDamage, handDamage, envDamage, injuries, lostLife, closeTicks, observedTicks;
    private int zeroInputTicks, bossShots, controllerDeaths;
    private int prevEnemyLife, prevSecondLife, tickAiBodyDmg, tickAiSecondDmg;
    private bool controllerWasDead;
    private float rangeSum;
    private bool PrimeArena => Id is "boss-prime" or "boss-prime-post" or "boss-prime-long";
    private bool FullArena => PrimeArena || Id is "boss-twins-dual" or "boss-destroyer";
    private bool ExtendedBoss => Id is "boss-twins-dual" or "boss-destroyer" or "boss-plantera";
    private NPC? secondBoss;
    private object? secondIdentity;
    private int secondInitialLife, secondDamage, secondEnvDamage;
    private bool spazFocusedFirst, sawProbes;
    private int damageAtExit, spinExit;
    private static readonly int[] ArenaSupplies = [ItemID.IronskinPotion, ItemID.RegenerationPotion,
        ItemID.SwiftnessPotion, ItemID.EndurancePotion, ItemID.PumpkinPie];

    private static bool PrimaryKillAttributed(int aiDmg, int envDmg, int maxHp, double minRatio = 0.90) =>
        aiDmg + envDmg >= maxHp && aiDmg >= (int)(maxHp * minRatio);

    private void PrepareArena(Player p)
    {
        // Start on the middle runway with a lower catch platform.
        // For The Destroyer, keep the solid ground ~22 tiles below the middle platform (standard Terraria arena height).
        int bottomY = Id == "boss-destroyer" ? Y + 22 : Y + 20;
        for (int x = X - 75; x <= X + 75; x++)
        for (int y = Y - 36; y < bottomY; y++)
        {
            var tile = Main.tile[x, y];
            tile.ClearEverything();
            if (Id == "boss-destroyer" && y >= Y + 16) tile.ResetToType(TileID.Stone);
            else if (y == Y || y == Y - 10 || y == Y + 10) tile.ResetToType(TileID.Platforms);
        }
        // Isolated test starts after preparation. Use vanilla buff IDs and durations.
        foreach (int type in ArenaSupplies)
        {
            var item = new Item(type);
            p.AddBuff(item.buffType, item.buffTime);
        }
    }

    private void PreparePlanteraArena(Player p)
    {
        // Underground Jungle cavern (81x45 tiles) surrounded by thick JungleGrass so native ZoneJungle stays true.
        for (int x = X - 46; x <= X + 46; x++)
        for (int y = Y - 26; y <= Y + 26; y++)
        {
            var tile = Main.tile[x, y];
            tile.ClearEverything();
            bool border = x <= X - 40 || x >= X + 40 || y <= Y - 20 || y >= Y + 18;
            if (border)
                tile.ResetToType(TileID.JungleGrass);
            else if (y == Y || y == Y - 10 || y == Y + 10)
                tile.ResetToType(TileID.Platforms);
        }
        foreach (int type in ArenaSupplies)
        {
            var item = new Item(type);
            p.AddBuff(item.buffType, item.buffTime);
        }
        NativeFishing.RefreshServerBiomes(p);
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
        bossHits = bodyDamage = handDamage = envDamage = injuries = lostLife = closeTicks = observedTicks = 0;
        zeroInputTicks = bossShots = controllerDeaths = 0;
        prevEnemyLife = prevSecondLife = tickAiBodyDmg = tickAiSecondDmg = 0;
        controllerWasDead = false;
        secondBoss = null; secondIdentity = null; secondInitialLife = secondDamage = secondEnvDamage = 0;
        spazFocusedFirst = sawProbes = false;
        rangeSum = 0;
        changedPhase = sawRush = sawHands = false;
        p.ConsumedLifeCrystals = 15;
        p.statLife = p.statLifeMax = 400;
        p.inventory[0] = new Item(ItemID.Musket);
        p.inventory[1] = new Item(ItemID.FieryGreatsword);
        p.inventory[54] = new Item(ItemID.MusketBall, 60);
        p.inventory[2] = new Item(ItemID.HealingPotion, 2);
        if (PrimeArena || ExtendedBoss || Id == "boss-duke")
        {
            p.armor[0] = new Item(Id == "boss-plantera" ? ItemID.HallowedMask : ItemID.AdamantiteMask);
            p.armor[1] = new Item(Id == "boss-plantera" ? ItemID.HallowedPlateMail : ItemID.AdamantiteBreastplate);
            p.armor[2] = new Item(Id == "boss-plantera" ? ItemID.HallowedGreaves : ItemID.AdamantiteLeggings);
            p.armor[3] = new Item(ItemID.HermesBoots);
            p.armor[4] = new Item(ItemID.ObsidianShield);
            p.inventory[2] = new Item(ItemID.GreaterHealingPotion, ExtendedBoss ? 3 : 2);
        }
        if (PrimeArena || ExtendedBoss)
        {
            spinExit = damageAtExit = 0;
            bool destroyer = Id == "boss-destroyer";
            p.inventory[0] = new Item(destroyer ? ItemID.DaedalusStormbow : ItemID.Megashark);
            p.inventory[1].TurnToAir();
            p.inventory[54] = new Item(destroyer ? ItemID.HolyArrow : ItemID.CrystalBullet, 999);
            p.armor[3] = new Item(ItemID.LightningBoots);
            p.armor[5] = new Item(ItemID.HarpyWings);
            p.armor[6] = new Item(ItemID.RangerEmblem);
            p.armor[7] = new Item(ItemID.CharmofMyths);
            if (Id == "boss-plantera") PreparePlanteraArena(p);
            else PrepareArena(p);
        }
    }

    private bool SpawnBoss(Player p)
    {
        if (PrimeArena || ExtendedBoss)
        {
            if (Id == "boss-plantera") NativeFishing.RefreshServerBiomes(p);
            Log("arena", new { gear = p.armor.Take(8).Select(i => i.type).ToArray(), p.statDefense,
                p.wingsLogic, p.noKnockback, p.ZoneJungle, buffs = p.buffType.Where(i => i > 0).ToArray() });
            if (!p.noKnockback || p.wingsLogic == 0 || ArenaSupplies.Any(type => !p.HasBuff(new Item(type).buffType)) ||
                Id == "boss-plantera" && !p.ZoneJungle)
            { Finish("BLOCKED", "Missing native arena preparation"); return false; }
        }
        bool eye = Id == "boss-eye";
        int type = Id switch
        {
            "boss-duke" => NPCID.DukeFishron,
            "boss-laser" => NPCID.Retinazer,
            "boss-flame" or "boss-twins-dual" => NPCID.Spazmatism,
            "boss-destroyer" => NPCID.TheDestroyer,
            "boss-plantera" => NPCID.Plantera,
            "boss-prime" or "boss-prime-post" or "boss-prime-long" => NPCID.SkeletronPrime,
            _ => eye ? NPCID.EyeofCthulhu : NPCID.SkeletronHead
        };
        if (NPC.AnyNPCs(type)) { Finish("BLOCKED", "Boss already present"); return false; }
        int spawnDx = Id == "boss-destroyer" ? 0 : 128;
        int spawnDy = Id == "boss-destroyer" ? 280 : -100;
        int slot = NPC.NewNPC(new EntitySource_Misc("LiveTest"), (int)p.Center.X + spawnDx,
            (int)p.Center.Y + spawnDy, type, Target: p.whoAmI);
        if (slot >= Main.maxNPCs || Main.npc[slot].type != type)
        { Finish("BLOCKED", "Boss unavailable"); return false; }
        enemy = Main.npc[slot];
        identity = enemy.GetGlobalNPC<CombatHitProbe>().SpawnIdentity;
        if (Id == "boss-twins-dual")
        {
            int slot2 = NPC.NewNPC(new EntitySource_Misc("LiveTest"), (int)p.Center.X - 160,
                (int)p.Center.Y - 100, NPCID.Retinazer, Target: p.whoAmI);
            if (slot2 >= Main.maxNPCs || Main.npc[slot2].type != NPCID.Retinazer)
            { Finish("BLOCKED", "Retinazer unavailable"); return false; }
            secondBoss = Main.npc[slot2];
            secondIdentity = secondBoss.GetGlobalNPC<CombatHitProbe>().SpawnIdentity;
            secondInitialLife = secondBoss.life;
        }
        // Seed only the starting condition. Native AI owns transformation, hand spawns and rushes.
        if (eye || type == NPCID.DukeFishron) enemy.life = enemy.lifeMax * 45 / 100;
        else if (Id is "boss-laser" or "boss-flame") enemy.life = enemy.lifeMax / 3;
        else if (!PrimeArena && !ExtendedBoss) enemy.ai[2] = 720;
        initialLife = enemy.life;
        prevEnemyLife = initialLife;
        prevSecondLife = secondInitialLife;
        Log("boss-start", new { slot, enemy.type, initialLife, secondSlot = secondBoss?.whoAmI, secondInitialLife, Main.expertMode });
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
        if (kind == "attack-input" && e.TryGetProperty("attacker", out var atk) && atk.GetInt32() == p.whoAmI)
        {
            bossShots++;
            return;
        }
        if (kind == "hurt" && e.GetProperty("victim").GetInt32() == p.whoAmI)
        {
            int dmg = e.GetProperty("damage").GetInt32();
            injuries++;
            lostLife += dmg;
            Log("boss-hurt", new
            {
                age,
                damage = dmg,
                life = p.statLife,
                npc = e.TryGetProperty("npc", out var npcEl) ? npcEl.GetInt32() : -1,
                x = MathF.Round(p.Center.X / 16f, 1),
                y = MathF.Round(p.Bottom.Y / 16f, 1),
                vx = MathF.Round(p.velocity.X, 2),
                vy = MathF.Round(p.velocity.Y, 2),
                L = p.controlLeft,
                R = p.controlRight,
                J = p.controlJump,
                range = enemy.active ? MathF.Round(p.Distance(enemy.Center), 1) : -1f,
                edgeDist = MathF.Round(Math.Abs(p.Center.X - X * 16f), 1)
            });
        }
        if (kind is not ("item-hit" or "projectile-hit") || e.GetProperty("attacker").GetInt32() != p.whoAmI ||
            kind == "projectile-hit" && e.GetProperty("projectileOwner").GetInt32() != p.whoAmI) return;
        int slot = e.GetProperty("npc").GetInt32(), dealt = e.GetProperty("damage").GetInt32();
        NPC hitNpc = Main.npc[slot];
        if (slot == enemy.whoAmI && ReferenceEquals(identity, enemy.GetGlobalNPC<CombatHitProbe>().SpawnIdentity) ||
            enemy.type == NPCID.TheDestroyer && hitNpc.realLife == enemy.whoAmI)
        {
            bodyDamage += dealt;
            tickAiBodyDmg += dealt;
            if (Id == "boss-twins-dual" && bodyDamage > 0 && secondDamage == 0) spazFocusedFirst = true;
        }
        else if (secondBoss != null && slot == secondBoss.whoAmI && ReferenceEquals(secondIdentity, secondBoss.GetGlobalNPC<CombatHitProbe>().SpawnIdentity))
        {
            secondDamage += dealt;
            tickAiSecondDmg += dealt;
        }
        else if (Hand(hitNpc) || enemy.type == NPCID.TheDestroyer && hitNpc.type == NPCID.Probe ||
            enemy.type == NPCID.Plantera && hitNpc.type == NPCID.PlanterasTentacle)
            handDamage += dealt;
        else return;
        bossHits++;
    }

    private void TrackBossTick(Player p)
    {
        observedTicks++;
        if (!p.controlLeft && !p.controlRight && !p.controlJump) zeroInputTicks++;
        bool cDead = Controller.dead;
        if (cDead && !controllerWasDead) controllerDeaths++;
        controllerWasDead = cDead;
        if (enemy != null)
        {
            int curLife = enemy.active ? Math.Max(0, enemy.life) : 0;
            int drop = Math.Max(0, prevEnemyLife - curLife);
            if (drop > tickAiBodyDmg) envDamage += drop - tickAiBodyDmg;
            prevEnemyLife = curLife;
        }
        tickAiBodyDmg = 0;
        if (secondBoss != null)
        {
            int curLife2 = secondBoss.active ? Math.Max(0, secondBoss.life) : 0;
            int drop2 = Math.Max(0, prevSecondLife - curLife2);
            if (drop2 > tickAiSecondDmg) secondEnvDamage += drop2 - tickAiSecondDmg;
            prevSecondLife = curLife2;
        }
        tickAiSecondDmg = 0;
    }

    private bool ObserveBoss(Player p)
    {
        TrackBossTick(p);
        if (Id is "boss-prime-long" or "boss-twins-dual" or "boss-destroyer" or "boss-plantera")
        {
            bool primaryDead = enemy is not { active: true } || enemy.life <= 0;
            bool secondaryDead = secondBoss == null || !secondBoss.active || secondBoss.life <= 0;
            if (Id == "boss-plantera" && enemy is { active: true } pl) changedPhase |= pl.life * 2 <= pl.lifeMax;
            if (Id == "boss-destroyer") sawProbes |= Main.npc.Any(x => x.active && x.type == NPCID.Probe);
            if (enemy is { active: true })
            {
                float r = p.Distance(enemy.Center);
                rangeSum += r;
                if (r < 96) closeTicks++;
            }
            if (age % 24 == 0 && enemy != null)
                Log("boss-state", new
                {
                    age,
                    hp = p.statLife,
                    e1 = enemy.life,
                    e2 = secondBoss?.life,
                    bodyDamage,
                    secondDamage,
                    handDamage,
                    envDamage,
                    injuries,
                    x = MathF.Round(p.Center.X / 16f, 1),
                    y = MathF.Round(p.Bottom.Y / 16f, 1),
                    vx = MathF.Round(p.velocity.X, 2),
                    vy = MathF.Round(p.velocity.Y, 2),
                    L = p.controlLeft,
                    R = p.controlRight,
                    J = p.controlJump,
                    range = enemy.active ? MathF.Round(p.Distance(enemy.Center), 1) : -1f
                });
            bool done = p.dead || (primaryDead && secondaryDead) || age > 45 && Tasks.CurrentGoalId == null || age >= Case.limit - 30;
            if (!done) return WaitFor($"{Id}: e1={enemy?.life}, e2={secondBoss?.life}, hp={p.statLife}, dmg={bodyDamage + secondDamage}, env={envDamage}");
            Log("boss-metrics", new
            {
                bossHits,
                bodyDamage,
                secondDamage,
                handDamage,
                envDamage,
                secondEnvDamage,
                initialLife,
                secondInitialLife,
                injuries,
                lostLife,
                closeTicks,
                observedTicks,
                elapsedTicks = age,
                bossShots,
                zeroInputPct = Math.Round(100.0 * zeroInputTicks / Math.Max(1, observedTicks), 1),
                meanRange = Math.Round(rangeSum / Math.Max(1, observedTicks), 1),
                controllerDeaths,
                turns,
                distance,
                airborne,
                changedPhase,
                sawRush,
                sawHands,
                spazFocusedFirst,
                sawProbes,
                spinExit,
                remaining = enemy?.life,
                remaining2 = secondBoss?.life,
                ammo = Count(p, Id == "boss-destroyer" ? ItemID.HolyArrow : ItemID.CrystalBullet),
                potions = Count(p, ItemID.GreaterHealingPotion)
            });
            bool ok = Id switch
            {
                "boss-twins-dual" => !p.dead && accepted == true && spazFocusedFirst &&
                    PrimaryKillAttributed(bodyDamage, envDamage, initialLife) && enemy is { life: <= 0 } &&
                    PrimaryKillAttributed(secondDamage, secondEnvDamage, secondInitialLife) && secondBoss is { life: <= 0 },
                "boss-destroyer" => !p.dead && accepted == true &&
                    PrimaryKillAttributed(bodyDamage, envDamage, initialLife) && enemy is { life: <= 0 },
                "boss-plantera" => !p.dead && accepted == true && changedPhase &&
                    PrimaryKillAttributed(bodyDamage, envDamage, initialLife) && enemy is { life: <= 0 } &&
                    p.Bottom.Y > Main.worldSurface * 16,
                _ => !p.dead && accepted == true &&
                    PrimaryKillAttributed(bodyDamage, envDamage, initialLife) && enemy is { life: <= 0 } defeated &&
                    ReferenceEquals(identity, defeated.GetGlobalNPC<CombatHitProbe>().SpawnIdentity)
            };
            if (ok) Pass();
            else Finish("FAIL", $"Defeat not confirmed: dead={p.dead}, e1={enemy?.life}, e2={secondBoss?.life}, dmg={bodyDamage}+{secondDamage}, env={envDamage}+{secondEnvDamage}, age={age}");
            return true;
        }
        if (enemy is not { active: true } n || !ReferenceEquals(n.GetGlobalNPC<CombatHitProbe>().SpawnIdentity, identity) ||
            p.dead || accepted == false)
        { Finish("FAIL", "Rejected, dead or encounter lost"); return true; }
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
        Log("boss-metrics", new
        {
            bossHits,
            bodyDamage,
            handDamage,
            envDamage,
            initialLife,
            injuries,
            lostLife,
            closeTicks,
            observedTicks,
            elapsedTicks = age,
            bossShots,
            zeroInputPct = Math.Round(100.0 * zeroInputTicks / Math.Max(1, observedTicks), 1),
            controllerDeaths,
            meanRange = rangeSum / Math.Max(1, observedTicks),
            turns,
            distance,
            airborne,
            changedPhase,
            sawRush,
            sawHands,
            spinExit,
            damageAtExit,
            ammo = Count(p, PrimeArena ? ItemID.CrystalBullet : ItemID.MusketBall),
            potions = Count(p, ItemID.HealingPotion) + Count(p, ItemID.GreaterHealingPotion)
        });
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
        if (secondBoss != null && ReferenceEquals(secondIdentity, secondBoss.GetGlobalNPC<CombatHitProbe>().SpawnIdentity))
            secondBoss.active = false;
        secondBoss = null;
        if (enemy == null || !ReferenceEquals(identity, enemy.GetGlobalNPC<CombatHitProbe>().SpawnIdentity)) return;
        if (enemy.type is NPCID.SkeletronHead or NPCID.SkeletronPrime)
            foreach (NPC n in Main.npc.Where(Hand)) n.active = false;
        if (enemy.type == NPCID.TheDestroyer)
            foreach (NPC n in Main.npc.Where(x => x.active && (x.realLife == enemy.whoAmI || x.type == NPCID.Probe))) n.active = false;
        if (enemy.type == NPCID.Plantera)
            foreach (NPC n in Main.npc.Where(x => x.active && x.type is NPCID.PlanterasHook or NPCID.PlanterasTentacle)) n.active = false;
        enemy.active = false;
    }
}
