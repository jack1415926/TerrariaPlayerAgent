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
    private int nextGroup, lastHit, waveHits, targetWave;
    private bool MoonField => Id is "pumpkin-field" or "frost-field" or "pumpkin-waves";
    private int fieldHits, fieldDamage, fieldHurt, fieldDeaths, fieldCtrlDeaths, fieldBossHits, fieldReengageTick;
    private bool fieldWasDead, fieldCtrlWasDead, fieldAccepted;
    private bool? fieldFollowing;
    private int FieldGroup => Id == "frost-field" ? -1 : -2;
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

    // Only the local TCP client in LiveTest's disposable save directory.
    // Equip once on entering the case, never heal in combat or after respawn.
    private Action? restoreObserver;
    private void PrepareEventObserver(Player observer)
    {
        restoreObserver?.Invoke();
        restoreObserver = null;
        if (ClientBaseCase is not ("pumpkin-field" or "frost-field" or "guard-pumpkin")) return;
        var armor = observer.armor.Take(8).ToArray();
        int crystals = observer.ConsumedLifeCrystals, fruit = observer.ConsumedLifeFruit;
        int life = observer.statLife, max = observer.statLifeMax;
        restoreObserver = () =>
        {
            armor.CopyTo(observer.armor, 0);
            observer.ConsumedLifeCrystals = crystals;
            observer.ConsumedLifeFruit = fruit;
            observer.statLifeMax = max;
            observer.statLife = life;
        };
        observer.ConsumedLifeCrystals = 15;
        observer.ConsumedLifeFruit = 20;
        observer.statLife = observer.statLifeMax = 500;
        observer.armor[0] = new Item(ItemID.BeetleHelmet);
        observer.armor[1] = new Item(ItemID.BeetleShell);
        observer.armor[2] = new Item(ItemID.BeetleLeggings);
        observer.armor[3] = Gear(ItemID.FrozenShield, PrefixID.Warding);
        observer.armor[4] = Gear(ItemID.CrossNecklace, PrefixID.Warding);
        observer.armor[5] = Gear(ItemID.CharmofMyths, PrefixID.Warding);
        observer.armor[6] = Gear(ItemID.ShinyStone, PrefixID.Warding);
        observer.armor[7] = Gear(ItemID.CelestialShell, PrefixID.Warding);
        ClientEvent("observer-kit", new { observer.statLife, armor = observer.armor.Take(8).Select(i => i.type).ToArray() });
    }

    private void PrepareEventPost()
    {
        // A normal stone shelter below the fighting surface keeps the passive
        // controller out of direct contact. No immunity or health changes.
        runner = Controller;
        originalOwner = runner.position;
        ownerStart = new Vector2((X + 2) * 16 + 8, (Y + 4) * 16);
        for (int x = X; x <= X + 4; x++)
        for (int y = Y; y <= Y + 4; y++)
        {
            Tile tile = Main.tile[x, y];
            tile.ClearEverything();
            if (x == X || x == X + 4 || y == Y || y == Y + 4)
                tile.ResetToType(TileID.Stone);
        }
        NetMessage.SendTileSquare(runner.whoAmI, X - 5, Y - 8, 18, 16);
        RepositionController(runner, ownerStart - new Vector2(runner.width * .5f, runner.height));
    }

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
            "throw-star" => 12,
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
            "guard-pumpkin" or "pumpkin-field" or "frost-field" or "pumpkin-waves" => ItemID.TerraBlade,
            "throw-star" => ItemID.Shuriken,
            "survey-defense" => ItemID.IronBroadsword,
            "mp2-defense" or "guard-night" or "fish-defense" => ItemID.FieryGreatsword,
            _ => 0
        };
        if (weaponType != 0)
        {
            Item w = new Item(weaponType);
            p.inventory[Id == "fish-defense" ? 1 : 0] = w;
            if (Id == "throw-star") w.stack = 10;
            if (MoonField || Id == "guard-pumpkin")
            {
                Main.dayTime = false;
                Main.time = 1200;
                if (Id == "frost-field") Main.startSnowMoon();
                else Main.startPumpkinMoon();
                if (MoonField)
                {
                    fieldHits = fieldDamage = fieldHurt = fieldDeaths = fieldCtrlDeaths = fieldBossHits = fieldReengageTick = 0;
                    fieldWasDead = fieldCtrlWasDead = fieldAccepted = false;
                    fieldFollowing = null;
                    PrepareArena(p, supplies: HardmodeSupplies);
                    // Solid surface for natural wave spawns, two rows of platforms above.
                    for (int x = X - 100; x <= X + 100; x++)
                    {
                        Main.tile[x, Y].ResetToType(TileID.Stone);
                        Main.tile[x, Y - 20].ResetToType(TileID.Platforms);
                    }
                    p.ConsumedLifeFruit = 20;
                }
                else NPC.waveKills = NPC.MoonEventRequiredPointsPerWaveLookup[1] - 2;
                Log("wave-start", new { NPC.waveNumber, NPC.waveKills });
                waveHits = 0;
                p.ConsumedLifeCrystals = 15;
                p.statLife = p.statLifeMax = MoonField ? 500 : 400;
                p.inventory[1] = new Item(ItemID.GreaterHealingPotion, Id == "pumpkin-waves" ? 5 : 3);
                p.armor[0] = new Item(ItemID.BeetleHelmet);
                p.armor[1] = new Item(ItemID.BeetleShell);
                p.armor[2] = new Item(ItemID.BeetleLeggings);
                EquipHardmodeAccessories(p, ItemID.FrozenShield, ItemID.TerrasparkBoots, ItemID.Hoverboard,
                    ItemID.FireGauntlet, ItemID.CharmofMyths, ItemID.CelestialShell, ItemID.MasterNinjaGear);
                p.inventory[0] = Gear(ItemID.TerraBlade, PrefixID.Legendary);
            }
            if (Id is "guard-night" or "mp2-defense")
            {
                Main.dayTime = false;
                Main.time = 1200;
                Main.bloodMoon = true;
                nextGroup = 90;
                lastHit = 0;
                p.inventory[1] = new Item(ItemID.HealingPotion, 3);
                p.ConsumedLifeCrystals = 15;
                p.statLife = p.statLifeMax = 400;
            }
            if (Id == "guard-night")
            {
                p.armor[0] = new Item(ItemID.MoltenHelmet);
                p.armor[1] = new Item(ItemID.MoltenBreastplate);
                p.armor[2] = new Item(ItemID.MoltenGreaves);
                EquipPreHmAccessories(p, ItemID.HermesBoots, ItemID.CloudinaBottle, ItemID.BandofRegeneration,
                    ItemID.SharkToothNecklace, ItemID.WormScarf, ItemID.FeralClaws);
                ApplySupplies(p, ArenaSupplies);
            }
            if (MoonField || Id is "guard-pumpkin" or "guard-night") PrepareEventPost();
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
        int type = Id == "guard-pumpkin" ? NPCID.Scarecrow1 : NPCID.BlueSlime;
        int slot = NPC.NewNPC(new EntitySource_Misc("LiveTest"), (int)p.Center.X + offset * 16, (int)p.Bottom.Y, type);
        if (slot >= Main.maxNPCs || !Main.npc[slot].active || Main.npc[slot].type != type)
        { if (Id != "minion") Finish("BLOCKED", "No combat target spawn"); return false; }
        targetWave = NPC.waveNumber;
        enemy = Main.npc[slot];
        identity = enemy.GetGlobalNPC<CombatHitProbe>().SpawnIdentity;
        initialLife = enemy.life;
        Log("spawn", new { slot, enemy.type, initialLife, x = enemy.Center.X, y = enemy.Center.Y });
        return true;
    }

    private string SupportLoss(Player p) =>
        $"aiDead={p.dead}, controllerDead={Controller.dead}, following={Tasks.LiveFollowing}, accepted={accepted}, hits={hitCount}, damage={damage}";

    private bool BattleReady(Player p) => Case.setup == "boss" ? SpawnBoss(p) : Id == "minion" || battleOffset == 0 || SpawnTarget(p, battleOffset);

    private void BattleEvent(JsonElement e)
    {
        if (Case.setup == "boss" && received) BossEvent(e);
        if (Id is "mp2-boss-coop" or "mp2-class-switch" && received) Mp2Event(e);
        if (MoonField && received && Demo.Actor is { } fighter && (Id == "pumpkin-waves" || battleGeneration == Demo.ActorGeneration))
        {
            var action = e.GetProperty("kind").GetString();
            if (action == "hurt" && e.GetProperty("victim").GetInt32() == fighter.whoAmI)
                fieldHurt += e.GetProperty("damage").GetInt32();
            if (action is "item-hit" or "projectile-hit" && e.GetProperty("attacker").GetInt32() == fighter.whoAmI &&
                (action != "projectile-hit" || e.GetProperty("projectileOwner").GetInt32() == fighter.whoAmI) &&
                NPC.GetNPCInvasionGroup(e.GetProperty("npcType").GetInt32()) == FieldGroup &&
                e.GetProperty("damage").GetInt32() is int dealt and > 0)
            {
                fieldHits++;
                fieldDamage += dealt;
                int nt = e.GetProperty("npcType").GetInt32();
                if (nt is NPCID.MourningWood or NPCID.Pumpking or NPCID.Everscream or NPCID.SantaNK1 or NPCID.IceQueen)
                    fieldBossHits++;
            }
            return;
        }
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
            if (defensive == (Id is "fish-defense" or "survey-defense" or "mp2-defense" or "guard-night" or "guard-pumpkin") && e.GetProperty("item").GetInt32() == weaponType)
                attackInputs.Add(sequence);
            return;
        }
        if (!attackInputs.Contains(sequence) || e.GetProperty("item").GetInt32() != weaponType) return;
        if (kind == "summon-spawn") { observedSummon = true; return; }
        if (e.GetProperty("attacker").GetInt32() != p.whoAmI || e.GetProperty("npc").GetInt32() != target.whoAmI ||
            e.GetProperty("npcType").GetInt32() != target.type || e.GetProperty("damage").GetInt32() <= 0 ||
            e.GetProperty("targetLifeAfter").GetInt32() >= initialLife ||
            kind == "projectile-hit" && e.GetProperty("projectileOwner").GetInt32() != p.whoAmI) return;
        damage += e.GetProperty("damage").GetInt32();
        if (Id == "guard-pumpkin") waveHits |= targetWave == 1 ? 1 : 2;
        lastHit = age;
        if (hitCount++ == 0) firstDamage = age;
        projectileHit |= kind == "projectile-hit";
    }

    private bool ObserveBattle(Player p)
    {
        if (Case.setup == "boss") return ObserveBoss(p);
        if (MoonField)
        {
            if (accepted == true) fieldAccepted = true;
            if (fieldAccepted && fieldFollowing != Tasks.LiveFollowing)
            {
                fieldFollowing = Tasks.LiveFollowing;
                Log("support-change", new { following = fieldFollowing, p.dead, controllerDead = Controller.dead });
            }
            if (p.dead && !fieldWasDead) fieldDeaths++;
            fieldWasDead = p.dead;
            if (Controller.dead && !fieldCtrlWasDead) fieldCtrlDeaths++;
            fieldCtrlWasDead = Controller.dead;
            // In extended multi-wave Moon runs, if the 100-HP AFK test controller died and respawned,
            // return them to the arena and re-issue the Moon support order to verify post-death re-engagement.
            if (Id == "pumpkin-waves" && fieldAccepted && runner != null && !runner.dead && runner.statLife > 0 &&
                !p.dead && !Tasks.LiveFollowing && age > 90 && age >= fieldReengageTick)
            {
                if (Vector2.Distance(runner.Bottom, ownerStart) > 48)
                {
                    RepositionController(runner, ownerStart - new Vector2(runner.width * .5f, runner.height));
                    Log("fixture-action", new { action = "return-controller" });
                }
                fieldReengageTick = age + 180;
                Send("goal", Command, "support-reissue");
            }
            var rule = Case.contract;
            int targetTicks = Id == "pumpkin-waves" ? rule!.observationTicks : 3600;
            bool terminal = Id == "pumpkin-waves"
                ? (!fieldAccepted && accepted == false) || age >= targetTicks
                : p.dead || Controller.dead || accepted == false || age >= targetTicks;
            if (terminal || age % 600 == 0)
                Log("field", new { age, NPC.waveNumber, NPC.waveKills, NPC.totalInvasionPoints, fieldHits, fieldBossHits, fieldDamage,
                    fieldHurt, fieldDeaths, controllerDeaths = fieldCtrlDeaths, p.dead, controllerLife = Controller.statLife, playerDead = Controller.dead, p.statLife, potions = Count(p, ItemID.GreaterHealingPotion) });
            if (!terminal) return WaitFor($"wave={NPC.waveNumber}, score={NPC.totalInvasionPoints}, hits={fieldHits}, deaths={fieldDeaths}");
            if (Id == "pumpkin-waves")
            {
                if (fieldAccepted && fieldHits >= rule!.minFieldHits && NPC.totalInvasionPoints >= rule.minWavePoints &&
                    NPC.waveNumber >= rule.minWave) Pass();
                else Finish("FAIL", $"Extended moon insufficient progress: wave={NPC.waveNumber}, score={NPC.totalInvasionPoints}, hits={fieldHits}, dmg={fieldDamage}");
                return true;
            }
            if (p.dead || Controller.dead) Finish("INCONCLUSIVE", "Death cut observation short, see field score");
            else if (accepted != true || !Tasks.LiveFollowing) Finish("FAIL", "Lost active support");
            else if (fieldHits == 0 || NPC.totalInvasionPoints <= 0) Finish("INCONCLUSIVE", "No attributable hits or wave progress");
            else Pass();
            return true;
        }
        if (Id == "guard-pumpkin")
        {
            if (age % 60 == 0) Log("wave", new { NPC.waveNumber, NPC.waveKills, Main.invasionProgressWave, hitCount, waveHits });
            if (p.dead || Controller.dead || accepted == false || age > 90 && !Tasks.LiveFollowing)
            { Finish("FAIL", "Pumpkin support lost: " + SupportLoss(p)); return true; }
            // A wave may advance on a natural kill while our first scarecrow
            // is still alive. Keep it in play and bind a fresh second-wave target.
            bool nextWave = waveHits == 1 && targetWave == 1 && NPC.waveNumber >= 2;
            if (age > 60 && (nextWave || enemy is not { active: true }) && !SpawnTarget(p, -4)) return true;
            if (waveHits == 3 && NPC.waveNumber >= 2 && replies.Contains("第 2 波") && Tasks.LiveFollowing) Pass();
            else if (age >= Case.limit) Finish("INCONCLUSIVE", "No confirmed second-wave hit");
            return true;
        }
        if (Id == "guard-night")
        {
            if (p.dead || Controller.dead || accepted == false || age is > 90 and < 5400 && !Tasks.LiveFollowing)
            { Finish("FAIL", "Support lost before end of event: " + SupportLoss(p)); return true; }
            if (age >= nextGroup && age < 5400 && enemy is not { active: true })
            {
                if (!SpawnTarget(p, nextGroup / 240 % 2 == 0 ? -2 : 2)) return true;
                nextGroup += 240;
            }
            if (age == 5400) Main.bloodMoon = false;
            if (age >= 5430)
            {
                Log("guard-metrics", new { hitCount, lastHit, damage, p.statLife, potions = Count(p, ItemID.HealingPotion) });
                if (accepted == true && !Tasks.LiveFollowing && hitCount >= 12 && lastHit > 4800 && defense) Pass();
                else Finish("FAIL", "Missing sustained attributed defense or event cleanup");
            }
            return true;
        }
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
        // Exploration must also resume and return. Its receipt check owns the verdict.
        if (weaponType == 0 || Id == "survey-defense") return false;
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
        if (accepted != true) return WaitFor("waiting combat order acceptance");
        if (enemy == null || damage == 0 || enemy.life >= initialLife)
            return WaitFor($"waiting attributed hit (damage={damage}, hits={hitCount}, inputs={attackInputs.Count}, enemy={enemy?.life}/{initialLife})");
        if (Id == "throw-star" && (!projectileHit || Count(p, ItemID.Shuriken) != 9))
            return WaitFor($"throw-star: projectileHit={projectileHit}, shuriken={Count(p, ItemID.Shuriken)} (expected 9)");
        if (weaponType == ItemID.IronBroadsword && projectileHit)
            return WaitFor("melee: unexpected projectileHit");
        if (weaponType == ItemID.WoodenBow && (!projectileHit || Count(p, ItemID.WoodenArrow) >= 40))
            return WaitFor($"ranged: projectileHit={projectileHit}, arrows={Count(p, ItemID.WoodenArrow)} (expected <40)");
        if (Id == "melee-step" && p.Center.X - start < 48 || Id == "ranged-retreat" && start - p.Center.X < 16 ||
            Id == "ranged-chase" && p.Center.X - start < 16)
            return WaitFor($"combat positioning: dx={p.Center.X - start:F1}");
        if (Id == "single-hit")
        {
            if (Tasks.CurrentGoalId != null || age < firstDamage + 30)
                return WaitFor($"single-hit settle: goal={Tasks.CurrentGoalId ?? "none"}, hits={hitCount}, age={age}/{firstDamage + 30}");
            if (hitCount != 1) { Finish("FAIL", "Ordered one hit but observed additional command hits"); return true; }
        }
        if (Case.suite == "special")
        {
            if (!projectileHit || !observedProjectile || p.inventory[0].mana > 0 && manaLow >= manaBefore)
                return WaitFor($"special shot: projHit={projectileHit}, obsProj={observedProjectile}, mana={manaLow}/{manaBefore}");
            if (Id is "minion" or "sentry" && !observedSummon) return WaitFor("waiting summon-spawn event");
            if (Id is "charge" or "missile" or "yoyo" && !observedChannel) return WaitFor("waiting channel state");
            if (Id == "minion")
            {
                if (summonTick == 0) { summonTick = age; revision = Demo.StopRevision; Send("action", "stop"); return WaitFor("minion: sent ordinary stop"); }
                if (age < summonTick + 45 || Demo.StopRevision <= revision) return WaitFor($"minion: stop ack rev={Demo.StopRevision}/{revision}");
                if (!interrupted)
                {
                    if (!originalMinion) { Finish("FAIL", "Ordinary stop removed minion"); return true; }
                    interrupted = true; Send("goal", "解除召唤");
                    return WaitFor("minion: sent dismiss");
                }
                if (originalMinion || !replies.Contains("已解除召唤") || age < summonTick + 90)
                    return WaitFor($"minion: dismiss original={originalMinion}, reply={replies.Contains("已解除召唤")}");
                if (minion) Log("independent-resummon", new { defense, originalMinion });
            }
        }
        Pass();
        return true;
    }

    private void EndBattle()
    {
        if (Id == "mp2-defense") Main.bloodMoon = false;
        if (Id == "guard-pumpkin" || MoonField)
        {
            Main.pumpkinMoon = Main.snowMoon = false;
            Main.dayTime = true;
            Main.time = 18000;
            for (int i = 0; i < Main.maxNPCs; i++)
                if (Main.npc[i].active && !Main.npc[i].friendly && !Main.npc[i].townNPC) Main.npc[i].active = false;
            if (runner != null && !runner.dead && originalOwner != Vector2.Zero)
                RepositionController(runner, originalOwner);
        }
        identity = null;
    }
}
