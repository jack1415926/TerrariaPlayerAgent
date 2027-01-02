using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace TerrariaPlayerAgent.GameplaySelfCheck;

internal sealed partial class GameplayFixture
{
    internal void RunBoss()
    {
        for (int x = 20; x <= 72; x++) ConstructionTile(x, 87, TileID.Stone);
        PutFeet(new Vector2(45 * 16 + 8, 87 * 16));
        owner.position = actor.position - new Vector2(32, 0);
        actor.velocity = Vector2.Zero;
        for (int i = 0; i < 58; i++) actor.inventory[i] = new Item();
        actor.inventory[0] = new Item(ItemID.Handgun);
        actor.inventory[1] = new Item(ItemID.FieryGreatsword);
        actor.inventory[2] = new Item(ItemID.AmethystStaff);
        actor.inventory[54] = new Item(ItemID.MusketBall, 20);
        actor.statMana = 0;
        NPC Spawn(int slot, int type, int style, int x)
        {
            var n = Terraria.Main.npc[slot] = new NPC { active = true, whoAmI = slot, type = type, netID = type,
                aiStyle = style, target = actor.whoAmI, life = 300, lifeMax = 600, damage = 35, defDamage = 35,
                width = 44, height = 44, noTileCollide = true };
            n.Center = actor.Center + new Vector2(x, 0);
            var probe = (GlobalNPC)New("CombatHitProbe");
            typeof(GlobalType<GlobalNPC>).GetProperty("PerEntityIndex", all)!.SetValue(probe, (short)0);
            Field(n, "_globals", new[] { probe });
            Call(probe, "OnSpawn", n, null);
            return n;
        }
        var read = asm.GetType("TerrariaPlayerAgent.Common.BossTactics")!.GetMethod("Read", all)!;
        string Pattern(NPC n) => Property(read.Invoke(null, [n])!, "Pattern")!.ToString()!;
        var eye = Spawn(72, NPCID.EyeofCthulhu, 4, 100);
        Check(Pattern(eye) == "Hover", "health alone does not decide the phase");
        eye.ai[0] = 2;
        Check(Pattern(eye) == "Transform", "native transformation window");
        eye.ai[0] = 3;
        eye.ai[2] = 180;
        Check(Pattern(eye) == "Windup", "second form hover warning");
        eye.ai[1] = 4;
        eye.velocity = new Vector2(-12, 0);
        var danger = New("CombatRisk");
        Check(Pattern(eye) == "Charge" && (bool)Call(danger, "ObserveBody", actor, eye)! &&
            (bool)Property(danger, "BossRush")!, "incoming expert chain intersects the actor");
        Call(danger, "Clear");
        eye.velocity *= -1;
        Check(!(bool)Call(danger, "ObserveBody", actor, eye)! && !(bool)Property(danger, "BossRush")!,
            "departing charge does not leave stale pressure");
        eye.aiStyle = 5;
        Check(Pattern(eye) == "Generic", "unknown AI style falls back");
        eye.active = false;
        var head = Spawn(73, NPCID.SkeletronHead, 11, 105);
        var hand = Spawn(74, NPCID.SkeletronHand, 12, -112);
        hand.ai[1] = head.whoAmI;
        hand.ai[2] = 1;
        Check(Pattern(hand) == "Windup", "linked hand windup");
        Order("攻击附近的怪");
        Step();
        Check(Property(demo, "AttackAim") is Vector2 aim && aim.X < actor.Center.X, "free selection favors winding-up hand");
        Order("停止");
        Order("攻击骷髅王头部");
        Step();
        Check(Property(demo, "AttackAim") is Vector2 pinned && pinned.X > actor.Center.X,
            "a named head stays bound despite an exposed hand");
        Order("攻击骷髅王的手2次");
        Step();
        Check(Property(demo, "AttackAim") is Vector2 replaced && replaced.X < actor.Center.X,
            "replacement order binds the hand");
        Order("停止");
        hand.dontTakeDamage = true;
        Check(Goal("攻击骷髅王的手", out _) is false && Property(tasks, "CurrentGoalId") == null,
            "a protected hand does not authorize the head");
        head.ai[1] = 1;
        Order("攻击附近的怪");
        Step();
        Check(Pattern(head) == "Pursuit" && Property(demo, "AttackAim") is Vector2 target && target.X > actor.Center.X,
            "invulnerable hand excluded and spinning head acquired");
        Order("停止");
        hand.dontTakeDamage = false;
        head.active = false;
        Check(Pattern(hand) == "Generic", "lost parent invalidates hand tactics");
        hand.active = false;
        eye.active = true;
        eye.aiStyle = 4;
        eye.ai[1] = 2;
        eye.velocity = new Vector2(-6, 0);
        eye.reflectsProjectiles = true;
        var weapon = asm.GetType("TerrariaPlayerAgent.Common.SurvivalEquipment")!.GetMethod("WeaponSlot", all)!;
        int Best() => (int)weapon.Invoke(null, [actor, eye, false])!;
        Check(Best() == 1, "reflecting target excludes projectile use");
        eye.reflectsProjectiles = false;
        actor.inventory[54].TurnToAir();
        Check(Best() == 1, "depleted ammo and mana cannot fund a shot");
        actor.statMana = 40;
        Check(Best() == 2, "available mana enables a safer ranged cast");
        var skull = Terraria.Main.projectile[66] = new Projectile { active = true, type = ProjectileID.Skull,
            hostile = true, damage = 16, timeLeft = 60, width = 12, height = 12, tileCollide = false,
            velocity = new Vector2(-10, 0), Center = actor.Center + new Vector2(82, 0) };
        Call(danger, "Observe", actor);
        Check((bool)Property(danger, "IncomingShot")!, "incoming skull enters the short forecast");
        skull.velocity *= -1;
        Call(danger, "Observe", actor);
        Check(!(bool)Property(danger, "IncomingShot")!, "outgoing skull is not a continued threat");
        // Fill the broad phase with near misses that skim above the actor.
        for (int i = 100; i <= 116; i++)
            Terraria.Main.projectile[i] = new Projectile
            {
                active = true, type = ProjectileID.DeathLaser, hostile = true, damage = 20, timeLeft = 60,
                width = 8, height = 8, tileCollide = false, velocity = new Vector2(-10, 0),
                Center = actor.Center + (i == 116 ? new Vector2(115, 0) : new Vector2(18, -31))
            };
        Call(danger, "Observe", actor);
        Check((bool)Property(danger, "IncomingShot")!, "sixteen near misses cannot hide an incoming laser");
        for (int i = 100; i <= 116; i++) Terraria.Main.projectile[i].active = false;
        foreach (var (id, style) in new[] { (NPCID.Retinazer, 30), (NPCID.Spazmatism, 31) })
        {
            var twin = Spawn(76, id, style, 130);
            twin.ai[1] = 2;
            Check(Pattern(twin) == "Charge", $"twin initial charge {id}");
            twin.ai[0] = 1;
            Check(Pattern(twin) == "Transform", "transform takes precedence over stale dash state");
            twin.ai[0] = 3;
            twin.ai[1] = 0;
            Check(Pattern(twin) == "Barrage", "second form sustained fire");
            twin.ai[1] = 1;
            Check(Pattern(twin) == (id == NPCID.Retinazer ? "Barrage" : "Windup"), "distinct second-form attacks");
            twin.aiStyle = 5;
            Check(Pattern(twin) == "Generic", "unrecognized replacement AI is not a mechanical eye attack");
            twin.active = false;
        }
        eye.active = false;
        var shortLaser = Spawn(76, NPCID.Retinazer, NPCAIStyleID.Retinazer, 130);
        shortLaser.boss = true;
        shortLaser.ai[0] = 3;
        Order("攻击附近的怪");
        var laserGoal = Property(tasks, "CurrentGoalId");
        shortLaser.Center = actor.Center + new Vector2(560, 0);
        Step(5);
        Check(laserGoal != null && Equals(laserGoal, Property(tasks, "CurrentGoalId")) && !actor.controlUseItem,
            "second-form laser briefly outside range keeps its original order without attacking");
        shortLaser.Center = actor.Center + new Vector2(130, 0);
        Step();
        Check(Equals(laserGoal, Property(tasks, "CurrentGoalId")), "returning laser retains the original order");
        shortLaser.Center = actor.Center + new Vector2(560, 0);
        Step();
        Step(120);
        Check(Property(tasks, "CurrentGoalId") == null, "laser outside range for two seconds ends the short attack");
        shortLaser.active = false;
        eye.active = true;
        var duke = Spawn(77, NPCID.DukeFishron, 69, 112);
        duke.ai[0] = 4;
        Check(Pattern(duke) == "Transform", "Duke transform");
        duke.ai[0] = 6;
        Check(Pattern(duke) == "Charge", "Duke second form dash");
        duke.ai[0] = 8;
        Check(Pattern(duke) == "Barrage", "Duke tornado launch");
        duke.ai[0] = 11;
        Check(Pattern(duke) == "Charge", "Duke expert dash");
        var station = read.DeclaringType!.GetMethod("AllowsStation", all)!;
        bool Allowed(Vector2 feet) => (bool)station.Invoke(null, [actor, duke, feet])!;
        double surface = Terraria.Main.worldSurface;
        Terraria.Main.worldSurface = 100;
        Check(Allowed(actor.Bottom) && !Allowed(actor.Bottom + Vector2.UnitY * 400) &&
            !Allowed(new Vector2(800, 700)), "Duke chase stations stay in the native ocean height band");
        Terraria.Main.worldSurface = surface;
        duke.active = false;
        var prime = Spawn(76, NPCID.SkeletronPrime, 32, 128);
        prime.boss = true;
        prime.ai[2] = 551;
        Check(Pattern(prime) == "Hover", "Prime does not anticipate too early");
        prime.ai[2]++;
        Check(Pattern(prime) == "Windup", "Prime anticipates its own rotation timer");
        prime.ai[1] = 1;
        Check(Pattern(prime) == "Pursuit", "Prime tracks active spin");
        Order("攻击机械骷髅王");
        Check(Property(tasks, "CurrentGoalId") != null, "explicit Prime command binds the active mechanical head");
        prime.Center = actor.Center + new Vector2(560, 0);
        Step();
        Check(Property(tasks, "CurrentGoalId") == null && ((string)Call(tasks, "DescribeActivity")!).Contains("离开本次战斗范围"),
            "ordinary short boss attack still enforces the 544px combat boundary");
        prime.Center = actor.Center + new Vector2(128, 0);
        Order("攻击机械骷髅王");
        var shortGoal = Property(tasks, "CurrentGoalId");
        var linkedArm = Spawn(77, NPCID.PrimeLaser, 35, 145);
        linkedArm.ai[1] = prime.whoAmI;
        prime.Center = actor.Center + new Vector2(560, 0);
        Step();
        Check(shortGoal != null && Equals(shortGoal, Property(tasks, "CurrentGoalId")),
            "Prime attack stays bound while its own arm remains within 544px");
        linkedArm.ai[1] = prime.whoAmI + 1;
        Step();
        Check(Property(tasks, "CurrentGoalId") == null, "another head's arm cannot sustain a Prime attack");
        linkedArm.active = false;
        prime.Center = actor.Center + new Vector2(128, 0);
        Order("击败机械骷髅王");
        var sustained = Property(tasks, "CurrentGoalId");
        Step(1210);
        prime.Center = actor.Center + new Vector2(980, 0);
        Step();
        Check(Activity().Contains("等待原目标") && !actor.controlUseItem && !actor.controlRight,
            "out-of-range boss does not receive attack or chase input");
        prime.Center = actor.Center + new Vector2(128, 0);
        Step(30);
        Check(!Activity().Contains("等待原目标") && sustained != null && Equals(sustained, Property(tasks, "CurrentGoalId")),
            "explicit boss defeat continues beyond one short engagement");
        Order("停止");
        Step();
        Check(Property(tasks, "CurrentGoalId") == null, "stop cancels sustained combat without banning independent defense");
        Order("击败机械骷髅王");
        prime.Center = actor.Center + new Vector2(970, 0);
        Step();
        Step(120);
        Check(Property(tasks, "CurrentGoalId") == null && ((string)Call(tasks, "DescribeActivity")!).Contains("离开本次战斗范围"),
            "out-of-range wait expires and does not substitute another hostile");
        prime.ai[1] = 3;
        Check(Pattern(prime) == "Leaving", "Prime withdrawal stops pursuit");
        prime.active = false;
        eye.aiStyle = 5;
        eye.reflectsProjectiles = true;
        Check(Best() == 1, "reflection overrides damage ranking even for unknown AI");
        eye.aiStyle = 4;
        eye.reflectsProjectiles = false;
        Call(danger, "Clear");
        for (int i = 0; i < 30; i++)
        {
            var contact = Spawn(80 + i, NPCID.BlueSlime, 1, i == 25 ? 8 : 140);
            contact.damage = i == 25 ? 99 : 5;
            Call(danger, "ObserveBody", actor, contact);
            contact.active = false;
        }
        var hazards = (Array)danger.GetType().GetField("nearby", all)!.GetValue(danger)!;
        Check(hazards.Cast<object>().Any(h => (int)Property(h, "Damage")! == 99),
            "late close body retained despite additional distant NPC slots");
        Call(danger, "Clear");
        var burst = asm.GetType("TerrariaPlayerAgent.Common.CombatWeapon")!.GetMethod("BurstUses", all)!;
        var rifle = new Item(ItemID.ClockworkAssaultRifle);
        var round = new Item(ItemID.MusketBall);
        int Uses() => (int)burst.Invoke(null, [actor, rifle, round])!;
        Check(Uses() == 3 && round.stack == 1, "clockwork rifle uses one ammo for three native shots in the ranking preview");
        rifle.consumeAmmoOnFirstShotOnly = rifle.consumeAmmoOnLastShotOnly = false;
        Check(Uses() == 1 && round.stack == 1, "ordinary burst preview limited by available ammo without debit");
        var gear = asm.GetType("TerrariaPlayerAgent.Common.SurvivalEquipment")!;
        actor.inventory[7] = new Item(ItemID.Shackle);
        actor.inventory[8] = new Item(ItemID.ObsidianShield);
        actor.inventory[10] = new Item(ItemID.WoodHelmet);
        actor.inventory[11] = new Item(ItemID.IronHelmet);
        int Accessory() => (int)gear.GetMethod("AccessoryUpgrade", all)!.Invoke(null, [actor, false])!;
        Check(Accessory() == 8, "combat preparation prefers knockback protection in an empty legal slot");
        actor.inventory[8].favorited = true;
        Check(Accessory() == 7, "protected shield is unavailable for automatic preparation");
        Check((int)gear.GetMethod("ArmorUpgrade", all)!.Invoke(null, [actor])! == 11,
            "select the larger armor gain instead of the first inventory improvement");
        Order("停手");
        Check(Goal("攻击附近的怪", out _) is false, "hold fire still vetoes boss combat");
        Order("允许攻击");
        actor.itemAnimation = actor.itemTime = 0;
        Check(Goal("攻击克眼", out _) is true, "short eye name binds an existing boss without a summon");
        Order("停止");
        Check(Property(tasks, "CurrentGoalId") == null && !actor.controlUseItem, "stop releases the explicit order");

        // Phase 2 P1 Boss & Event deepening checks: Twins focus-fire, Destroyer multi-segment + Probes,
        // Plantera phase & underground station bounds, and Moon mini-boss priority.
        var spaz = Spawn(78, NPCID.Spazmatism, NPCAIStyleID.Spaazmatism, 140);
        var ret = Spawn(79, NPCID.Retinazer, NPCAIStyleID.Retinazer, -140);
        spaz.boss = ret.boss = true;
        var priorityMethod = read.DeclaringType!.GetMethod("Priority", all)!;
        float BossPrio(NPC n) => (float)priorityMethod.Invoke(read.Invoke(null, [n])!, [owner, n, true])!;
        Check(BossPrio(spaz) > BossPrio(ret), "dual Twins in Phase 1 prioritize Spazmatism over Retinazer");
        ret.ai[0] = 3;
        Check(BossPrio(ret) > BossPrio(spaz), "dual Twins finish an already-transformed Retinazer before transforming Spazmatism");
        ret.ai[0] = 0;
        Order("击败双子魔眼");
        Step();
        Check(Property(tasks, "CurrentGoalId") != null && Property(demo, "AttackAim") is Vector2 twinAim && twinAim.X > actor.Center.X,
            "explicit dual Twins command binds and aims at Spazmatism first");
        var twinGoal = Property(tasks, "CurrentGoalId");
        var engagement = tasks.GetType().GetField("combatSession", all)!.GetValue(tasks)!;
        var twinCombat = Property(engagement, "Local")!;
        var twinDeadline = (ulong)Property(twinCombat, "Deadline")!;
        uint savedTick = Terraria.Main.GameUpdateCount;
        try
        {
            gameTick.SetValue(null, (uint)twinDeadline - 1);
            Call(twinCombat, "ObserveSummonHit", 0);
            Check(Equals(twinDeadline, Property(twinCombat, "Deadline")), "zero damage cannot extend combat");
            Call(twinCombat, "ObserveSummonHit", 10);
            ulong renewed = (ulong)Property(twinCombat, "Deadline")!;
            Check(renewed > twinDeadline, "confirmed boss hit sustains combat beyond the initial window");
            gameTick.SetValue(null, (uint)renewed);
            Call(twinCombat, "ObserveSummonHit", 10);
            Check(Equals(renewed, Property(twinCombat, "Deadline")), "late damage cannot revive expired combat");
            twinDeadline = renewed;
        }
        finally { gameTick.SetValue(null, savedTick); }
        spaz.life = 0;
        spaz.active = false;
        Step();
        Check(Equals(twinGoal, Property(tasks, "CurrentGoalId")) && ReferenceEquals(Call(engagement, "Resolve"), ret) &&
            Equals(twinDeadline, Property(Property(engagement, "Local")!, "Deadline")),
            "sibling handoff preserves the original goal and combat deadline");
        Order("停止");
        var reusedSlot = Spawn(79, NPCID.Retinazer, NPCAIStyleID.Retinazer, -140);
        reusedSlot.boss = true;
        Check(Property(engagement, "Local") == null && Property(engagement, "Target") == null &&
            Goal("再次攻击", out string staleTarget) is false && staleTarget.Contains("已失效") &&
            Property(tasks, "CurrentGoalId") == null, "stop clears active combat and repeat refuses a reused NPC slot");
        reusedSlot.active = false;
        spaz.active = ret.active = false;

        var dest = Spawn(80, NPCID.TheDestroyer, NPCAIStyleID.TheDestroyer, 400);
        dest.boss = true;
        dest.Center = actor.Center + new Vector2(800, 320); // Burrowed far away
        var body = Spawn(81, NPCID.TheDestroyerBody, NPCAIStyleID.TheDestroyer, 120);
        body.realLife = dest.whoAmI;
        var probe = Spawn(82, NPCID.Probe, 5, -100);
        Check(Pattern(dest) == "Barrage" && Pattern(probe) == "Barrage", "Destroyer and Probe tactics recognized");
        var segInRange = asm.GetType("TerrariaPlayerAgent.Common.LocalCombat")!.GetMethod("HasBoundSegmentInRange", all)!;
        var resolveAim = asm.GetType("TerrariaPlayerAgent.Common.LocalCombat")!.GetMethod("ResolveAimTarget", all)!;
        Check((bool)segInRange.Invoke(null, [actor, dest, 544f])!, "exposed Destroyer body segment keeps bound worm in range");
        var probeChoice = (NPC)resolveAim.Invoke(null, [actor, dest, actor.inventory[0], true, false, ""])!;
        Check(ReferenceEquals(probeChoice, probe), "Destroyer aiming clears close swarming Probe first for survival and heart drops");
        probe.active = false;
        var aimChoice = (NPC)resolveAim.Invoke(null, [actor, dest, actor.inventory[0], true, false, ""])!;
        Check(ReferenceEquals(aimChoice, body), "Destroyer aiming switches to unobstructed bound body segment when head is far");
        dest.Center = actor.Center + new Vector2(120, 0);
        Order("击败毁灭者");
        var wormOrder = Property(tasks, "CurrentGoalId");
        var wormCombat = Property(engagement, "Local")!;
        var idleDeadline = Property(wormCombat, "Deadline");
        dest.Center = body.Center = actor.Center + new Vector2(1300, 320);
        Step();
        Step(180);
        Check(Activity().Contains("等待原目标") && !actor.controlUseItem && !actor.controlRight &&
            Equals(idleDeadline, Property(wormCombat, "Deadline")), "Destroyer dive waits in place without renewing the deadline");
        body.Center = actor.Center + new Vector2(128, 0);
        Step();
        Check(!Activity().Contains("等待原目标") && wormOrder != null && Equals(wormOrder, Property(tasks, "CurrentGoalId")),
            "original Destroyer segment returns after more than two seconds");
        body.Center = dest.Center;
        Step();
        Step(480);
        Check(Property(tasks, "CurrentGoalId") == null, "Destroyer dive wait remains bounded");
        dest.active = body.active = false;

        var plantera = Spawn(83, NPCID.Plantera, NPCAIStyleID.Plantera, 130);
        plantera.boss = true;
        plantera.life = plantera.lifeMax = 30000;
        Check(Pattern(plantera) == "Barrage", "Plantera Phase 1 recognized as Barrage");
        plantera.life = 14000;
        Check(Pattern(plantera) == "Pursuit", "Plantera Phase 2 recognized as Pursuit");
        double oldSurface = Terraria.Main.worldSurface;
        Terraria.Main.worldSurface = 100;
        Check(!((bool)station.Invoke(null, [actor, plantera, new Vector2(actor.Bottom.X, 90 * 16)])!) &&
            (bool)station.Invoke(null, [actor, plantera, new Vector2(actor.Bottom.X, 120 * 16)])!,
            "Plantera station guard rejects surface tiles and keeps combat underground");
        var tentacle = Spawn(86, NPCID.PlanterasTentacle, 0, 96);
        var tentacleChoice = (NPC)resolveAim.Invoke(null, [actor, plantera, actor.inventory[0], true, false, ""])!;
        Check(ReferenceEquals(tentacleChoice, tentacle), "Plantera Phase 2 clears crowding close Tentacle first");
        tentacle.Center = actor.Center + new Vector2(300, 0);
        Check(ReferenceEquals(resolveAim.Invoke(null, [actor, plantera, actor.inventory[0], true, false, ""]), plantera),
            "a peripheral tentacle does not divert shots away from Plantera");
        tentacle.Center = actor.Center + new Vector2(224, 0);
        tentacle.velocity = actor.velocity - new Vector2(15, 0);
        Check(ReferenceEquals(resolveAim.Invoke(null, [actor, plantera, actor.inventory[0], true, false, ""]), tentacle),
            "intercept an incoming Plantera tentacle before it enters close range");
        tentacle.velocity = actor.velocity + new Vector2(15, 0);
        Check(ReferenceEquals(resolveAim.Invoke(null, [actor, plantera, actor.inventory[0], true, false, ""]), plantera),
            "a retreating distant tentacle leaves fire on Plantera");
        tentacle.active = false;
        Terraria.Main.worldSurface = oldSurface;
        plantera.active = false;

        bool oldPumpkin = Terraria.Main.pumpkinMoon;
        Terraria.Main.pumpkinMoon = true;
        var eventsType = asm.GetType("TerrariaPlayerAgent.Common.WorldEvents")!;
        var eventPrio = eventsType.GetMethod("Priority", all)!;
        var woodBoss = Spawn(84, NPCID.MourningWood, 0, 120);
        var scarecrow = Spawn(85, NPCID.Scarecrow1, 0, 120);
        Check((int)eventPrio.Invoke(null, [woodBoss, owner])! > (int)eventPrio.Invoke(null, [scarecrow, owner])!,
            "Pumpkin Moon event priority ranks Mourning Wood mini-boss above basic Scarecrow");
        woodBoss.active = scarecrow.active = false;
        Terraria.Main.pumpkinMoon = oldPumpkin;

        // Master Mode Stage 1 checks: full Pre-Hardmode roster tactics, Master risk math,
        // server-side hostile projectile damage, native dodges, non-blocking QuickHeal/combat buffs, and Master 6-7 slots.
        int savedMode = Terraria.Main.GameMode;
        bool savedExtraAcc = actor.extraAccessory;
        try
        {
            Terraria.Main.GameMode = GameModeID.Master;
            actor.statLife = actor.statLifeMax = actor.statLifeMax2 = 400;
            actor.ResetEffects();
            actor.statLife = actor.statLifeMax = actor.statLifeMax2 = 400;
            actor.statDefense += 40;
            actor.endurance = 0.17f;

            // 1. Master Mode hostile projectile 2x damage & 1.0x defense risk valuation + EyeFire inflate.
            var laser = Terraria.Main.projectile[67] = new Projectile
            {
                active = true, whoAmI = 67, type = ProjectileID.DeathLaser, hostile = true, friendly = false,
                damage = 50, timeLeft = 60, width = 8, height = 8, tileCollide = false,
                velocity = new Vector2(-10, 0), Center = actor.Center + new Vector2(40, 0)
            };
            Call(danger, "Observe", actor);
            int expectedLoss = (int)Property(danger, "ExpectedLoss")!;
            // 50 * 2 = 100 raw, - 40*1.0 defense = 60, * (1 - 0.17) ~= 50.
            Check(expectedLoss is >= 45 and <= 55, $"Master risk valuation applies 2x hostile proj, 1.0x defense and endurance (got {expectedLoss})");
            laser.active = false;

            // 2. Server-side hostile projectile ACTUALLY damages the authoritative AI and applies debuffs.
            Terraria.Main.netMode = NetmodeID.Server;
            Terraria.Main.myPlayer = 255;
            actor.immune = false;
            actor.immuneTime = 0;
            for (int b = 0; b < Player.MaxBuffs; b++) { actor.buffType[b] = 0; actor.buffTime[b] = 0; }
            var flame = Terraria.Main.projectile[68] = new Projectile
            {
                active = true, whoAmI = 68, owner = 255, type = ProjectileID.CursedFlameHostile,
                hostile = true, friendly = false, damage = 60, timeLeft = 60, width = 16, height = 16,
                tileCollide = false, velocity = new Vector2(-4, 0), Center = actor.Center
            };
            int hpBeforeProj = actor.statLife;
            flame.Damage();
            Check(actor.statLife < hpBeforeProj, $"dedicated-server hostile projectile actually hurts authoritative AI ({hpBeforeProj} -> {actor.statLife})");
            flame.active = false;

            // 3. Native Hallowed ShadowDodge works on server-side authoritative AI.
            actor.immune = false;
            actor.immuneTime = 0;
            actor.shadowDodge = true;
            actor.shadowDodgeTimer = 0;
            actor.AddBuff(BuffID.ShadowDodge, 600, quiet: true);
            int hpBeforeDodge = actor.statLife;
            actor.Hurt(Terraria.DataStructures.PlayerDeathReason.ByNPC(0), 200, 1, dodgeable: true);
            Check(actor.statLife == hpBeforeDodge && actor.immune, "native Hallowed ShadowDodge blocks damage on server-side AI");
            actor.shadowDodge = false;
            actor.immune = false;
            actor.immuneTime = 0;

            // 4. Master 6th accessory slot (slot 9) & Demon Heart 7th slot (slot 8) legality.
            var equipType = asm.GetType("TerrariaPlayerAgent.Common.SurvivalEquipment")!;
            var legalMethod = equipType.GetMethod("Legal", all)!;
            var eocShield = new Item(ItemID.EoCShield);
            var wormScarf = new Item(ItemID.WormScarf);
            actor.extraAccessory = false;
            Check((bool)legalMethod.Invoke(null, [actor, eocShield, 9])! &&
                !(bool)legalMethod.Invoke(null, [actor, wormScarf, 8])!,
                "Master Mode unlocks slot 9 by default while slot 8 requires Demon Heart extraAccessory");
            actor.extraAccessory = true;
            Check((bool)legalMethod.Invoke(null, [actor, wormScarf, 8])!,
                "Master Mode + Demon Heart extraAccessory unlocks 7th accessory slot 8");

            // 5. Stage 1 Pre-Hardmode Boss tactics & multi-part targeting.
            var ks = Spawn(87, NPCID.KingSlime, NPCAIStyleID.KingSlime, 120);
            ks.boss = true;
            ks.velocity = new Vector2(0, -8);
            Check(Pattern(ks) == "Charge", "King Slime airborne jump recognized as Charge");
            ks.ai[1] = 5;
            Check(Pattern(ks) == "Transform", "King Slime teleport recognized as Transform");
            ks.active = false;

            var qb = Spawn(88, NPCID.QueenBee, NPCAIStyleID.QueenBee, 140);
            qb.boss = true;
            qb.ai[0] = 0; qb.ai[1] = 1;
            Check(Pattern(qb) == "Charge", "Queen Bee horizontal dash recognized as Charge");
            qb.ai[0] = 3;
            Check(Pattern(qb) == "Barrage", "Queen Bee stinger volley recognized as Barrage");
            qb.active = false;

            var brain = Spawn(89, NPCID.BrainofCthulhu, NPCAIStyleID.BrainOfCthulhu, 150);
            brain.boss = true;
            brain.dontTakeDamage = true;
            var creeper = Spawn(90, NPCID.Creeper, 0, 110);
            var activeEnc = asm.GetType("TerrariaPlayerAgent.Common.LocalCombat")!.GetMethod("IsBossEncounterActive", all)!;
            Check((bool)activeEnc.Invoke(null, [brain])! && Pattern(brain) == "Transform",
                "Brain of Cthulhu Phase 1 remains active bound encounter while Creepers shield it");
            var creeperPick = (NPC)resolveAim.Invoke(null, [actor, brain, actor.inventory[0], true, false, ""])!;
            Check(ReferenceEquals(creeperPick, creeper), "Brain of Cthulhu Phase 1 resolves aim onto Creepers first");
            creeper.active = brain.active = false;

            var skHead = Spawn(91, NPCID.SkeletronHead, NPCAIStyleID.SkeletronHead, 140);
            skHead.boss = true;
            var skHand = Spawn(92, NPCID.SkeletronHand, NPCAIStyleID.SkeletronHand, 120);
            skHand.ai[1] = skHead.whoAmI;
            var masterHandPick = (NPC)resolveAim.Invoke(null, [actor, skHead, actor.inventory[0], true, false, "击败骷髅王"])!;
            var pinnedHeadPick = (NPC)resolveAim.Invoke(null, [actor, skHead, actor.inventory[0], true, false, "攻击骷髅王头部"])!;
            Check(ReferenceEquals(masterHandPick, skHand) && ReferenceEquals(pinnedHeadPick, skHead),
                "Master Skeletron clears hands first on general defeat order while respecting explicit head pin");
            skHead.active = skHand.active = false;

            var wof = Spawn(93, NPCID.WallofFlesh, NPCAIStyleID.WallOfFleshMouth, 180);
            wof.boss = true;
            var wofEye = Spawn(94, NPCID.WallofFleshEye, NPCAIStyleID.WallOfFleshEye, 160);
            wofEye.realLife = wof.whoAmI;
            var hungry = Spawn(95, NPCID.TheHungry, 0, 120);
            Check(Pattern(wof) == "Pursuit", "Wall of Flesh recognized as continuous Pursuit");
            Check(ReferenceEquals(resolveAim.Invoke(null, [actor, wof, actor.inventory[0], true, false, "击败血肉墙"]), hungry),
                "Wall of Flesh clears close crowding Hungry first");
            hungry.active = false;
            Check(ReferenceEquals(resolveAim.Invoke(null, [actor, wof, actor.inventory[0], true, false, "击败血肉墙"]), wofEye),
                "Wall of Flesh prefers 0-defense Eye over 12-defense Mouth");
            wof.active = wofEye.active = false;

            var eowHead = Spawn(96, NPCID.EaterofWorldsHead, NPCAIStyleID.Worm, 140);
            var eowSpit = Spawn(97, NPCID.VileSpitEaterOfWorlds, 0, 100);
            Check(ReferenceEquals(resolveAim.Invoke(null, [actor, eowHead, actor.inventory[0], true, false, "击败世界吞噬怪"]), eowSpit),
                "Eater of Worlds clears incoming close Vile Spit");
            eowSpit.active = eowHead.active = false;

            // 6. Non-blocking in-combat QuickHeal & auto combat buffing preserve movement and selectedItem.
            eye.active = false;
            var bossTarget = Spawn(98, NPCID.EyeofCthulhu, NPCAIStyleID.EyeOfCthulhu, 150);
            bossTarget.boss = true;
            bossTarget.life = bossTarget.lifeMax = 6265;
            actor.inventory[0] = new Item(ItemID.Handgun);
            actor.inventory[54] = new Item(ItemID.MusketBall, 100);
            actor.inventory[3] = new Item(ItemID.GreaterHealingPotion, 2);
            actor.inventory[4] = new Item(ItemID.IronskinPotion, 1);
            actor.inventory[5] = new Item(ItemID.SpelunkerPotion, 1);
            actor.inventory[6] = new Item(ItemID.RegenerationPotion, 1) { favorited = true };
            actor.selectedItem = 0;
            actor.statLife = 220;
            actor.potionDelay = 0;
            for (int b = 0; b < Player.MaxBuffs; b++) { actor.buffType[b] = 0; actor.buffTime[b] = 0; }
            Order("击败克苏鲁之眼");
            Call(demo, "Move", 1, 30);
            actor.itemAnimation = 8;
            Field(tasks, "nextSurvivalCheck", Terraria.Main.GameUpdateCount);
            Step();
            Check(actor.statLife == 370 && actor.inventory[3].stack == 1 && actor.potionDelay > 0 &&
                actor.selectedItem == 0 && (bool)Property(demo, "MovementInputActive")!,
                $"in-combat Master QuickHeal heals mid-animation without stopping movement or swapping weapon (hp={actor.statLife}/{actor.statLifeMax2}, stack={actor.inventory[3].stack}, cd={actor.potionDelay}, sel={actor.selectedItem}, mov={Property(demo, "MovementInputActive")}, goal={Property(tasks, "CurrentGoalId")})");
            actor.statLife = 400;
            Field(tasks, "nextSurvivalCheck", Terraria.Main.GameUpdateCount);
            Step(6);
            Check(actor.HasBuff(BuffID.Ironskin) && actor.inventory[4].IsAir &&
                actor.inventory[5].stack == 1 && actor.inventory[6].stack == 1,
                "sustained Boss combat auto-drinks unfavorited combat buffs while skipping non-combat and favorited potions");
            Order("停止");
            bossTarget.active = false;
            actor.itemAnimation = actor.itemTime = 0;

            // 7. Millisecond combat-physics invariants (guard against regressions that previously cost full LiveTest runs).
            // 7a. Long-horizon direct projectile hit (t=24 > Horizon=16) must yield strictly positive Cost, never negative.
            var costMethod = danger.GetType().GetMethod("Cost", all)!;
            var longShot = Terraria.Main.projectile[14];
            longShot.SetDefaults(ProjectileID.CursedFlameHostile);
            longShot.active = true;
            longShot.hostile = true;
            longShot.damage = 50;
            longShot.timeLeft = 180;
            longShot.Center = actor.Center + new Vector2(360f, 0f);
            longShot.velocity = new Vector2(-15f, 0f); // Direct hit at t = 24 ticks (> Horizon = 16)
            actor.velocity = Vector2.Zero;
            Call(danger, "Observe", actor);
            float directCost = (float)costMethod.Invoke(danger, [Vector2.Zero])!;
            float dodgeCost = (float)costMethod.Invoke(danger, [new Vector2(0f, -140f)])!;
            Check(directCost > 100f && directCost > dodgeCost + 100f,
                $"long-horizon direct projectile hit (t=24 > Horizon) stays strictly positive and penalizes collision (direct={directCost:F0}, dodge={dodgeCost:F0})");
            longShot.active = false;
            Call(danger, "Clear");

            // 7b. Grounded releaseJump == false with VerticalMode == 1 must pulse Jump=false for 1 tick, then jump cleanly.
            var kiteType = danger.GetType().GetNestedType("KiteState", all)!;
            var evalKite = danger.GetType().GetMethod("TryEvaluateKite", all)!;
            var king = Spawn(98, NPCID.KingSlime, NPCAIStyleID.KingSlime, 240);
            king.boss = true;
            king.Center = actor.Center + new Vector2(240, 0);
            object kingState = Activator.CreateInstance(kiteType)!;
            kiteType.GetField("Horizontal", all)!.SetValue(kingState, 1);
            object?[] kingArgs = [demo, actor, king, actor.Bottom, 1600f, 960f, kingState, null];
            Check((bool)evalKite.Invoke(danger, kingArgs)! &&
                (int)kingArgs[7]!.GetType().GetProperty("Horizontal", all)!.GetValue(kingArgs[7])! == -1,
                "King Slime leaves braking room instead of running into the boss");
            king.active = false;
            var kiteBoss = Spawn(99, NPCID.Spazmatism, NPCAIStyleID.Spaazmatism, 520);
            kiteBoss.boss = true;
            kiteBoss.ai[0] = 0; kiteBoss.ai[1] = 0;
            int prevWings = actor.wingsLogic;
            float prevWingTime = actor.wingTime;
            bool prevReleaseJump = actor.releaseJump;
            actor.wingsLogic = 7;
            actor.wingTime = 100;
            actor.releaseJump = false;
            object kiteState = Activator.CreateInstance(kiteType)!;
            kiteType.GetField("Horizontal", all)!.SetValue(kiteState, 1);
            kiteType.GetField("VerticalMode", all)!.SetValue(kiteState, 1);
            kiteType.GetField("VerticalUntil", all)!.SetValue(kiteState, Terraria.Main.GameUpdateCount + 40);
            object?[] kiteArgs1 = [demo, actor, kiteBoss, actor.Bottom, 1600f, 960f, kiteState, null];
            bool ok1 = (bool)evalKite.Invoke(danger, kiteArgs1)!;
            bool jump1 = (bool)kiteArgs1[7]!.GetType().GetProperty("Jump", all)!.GetValue(kiteArgs1[7])!;
            actor.releaseJump = true;
            object?[] kiteArgs2 = [demo, actor, kiteBoss, actor.Bottom, 1600f, 960f, kiteArgs1[6]!, null];
            bool ok2 = (bool)evalKite.Invoke(danger, kiteArgs2)!;
            bool jump2 = (bool)kiteArgs2[7]!.GetType().GetProperty("Jump", all)!.GetValue(kiteArgs2[7])!;
            Check(ok1 && !jump1 && ok2 && jump2,
                $"grounded releaseJump=false pulses Jump=false for 1 tick then launches immediately (tick1={jump1}, tick2={jump2})");

            bool CrossLowerLane(int life, int offsetX = 460)
            {
                plantera.life = life;
                plantera.Center = actor.Center + new Vector2(offsetX, -100);
                object orbit = Activator.CreateInstance(kiteType)!;
                kiteType.GetField("Horizontal", all)!.SetValue(orbit, -1);
                object?[] args = [demo, actor, plantera, actor.Bottom - new Vector2(0, 160), 1600f, 960f, orbit, null];
                if (!(bool)evalKite.Invoke(danger, args)!) throw new InvalidOperationException("No Plantera orbit");
                return (bool)args[7]!.GetType().GetProperty("Jump", all)!.GetValue(args[7])!;
            }
            try
            {
                plantera.active = true;
                Terraria.Main.worldSurface = 0;
                Check(CrossLowerLane(plantera.lifeMax) && !CrossLowerLane(plantera.lifeMax / 2),
                    "Plantera breaks the lower seed lane in phase one, keeps running when pursued from behind");
                Check(CrossLowerLane(plantera.lifeMax / 2, -300),
                    "Plantera phase two climbs before a head-on lower lane crossing");
            }
            finally { plantera.active = false; Terraria.Main.worldSurface = oldSurface; }

            // 7c. Native TileID.Asphalt runway hugs Asphalt on calm barrage while hopping over close head-on Twin.
            int floorTx = (int)(actor.Center.X / 16f);
            int floorTy = (int)(actor.Bottom.Y / 16f);
            var savedFloor = new ushort[21];
            for (int dx = -10; dx <= 10; dx++)
            {
                savedFloor[dx + 10] = Terraria.Main.tile[floorTx + dx, floorTy].TileType;
                Terraria.Main.tile[floorTx + dx, floorTy].ResetToType(TileID.Asphalt);
            }
            object asphState = Activator.CreateInstance(kiteType)!;
            kiteType.GetField("Horizontal", all)!.SetValue(asphState, 1);
            kiteBoss.ai[0] = 3; kiteBoss.ai[1] = 0; // Barrage pattern
            kiteBoss.Center = actor.Center + new Vector2(-460f, 0f);
            kiteBoss.velocity = new Vector2(6f, 0f);
            actor.velocity = new Vector2(14f, 0f);
            object?[] asphCalm = [demo, actor, kiteBoss, actor.Bottom, 3200f, 2200f, asphState, null];
            bool okCalm = (bool)evalKite.Invoke(danger, asphCalm)!;
            bool jumpCalm = (bool)asphCalm[7]!.GetType().GetProperty("Jump", all)!.GetValue(asphCalm[7])!;
            kiteBoss.Center = actor.Center + new Vector2(200f, 0f);
            kiteBoss.velocity = new Vector2(-8f, 0f);
            object?[] asphHeadOn = [demo, actor, kiteBoss, actor.Bottom, 3200f, 2200f, asphCalm[6]!, null];
            bool okHeadOn = (bool)evalKite.Invoke(danger, asphHeadOn)!;
            bool jumpHeadOn = (bool)asphHeadOn[7]!.GetType().GetProperty("Jump", all)!.GetValue(asphHeadOn[7])!;
            for (int dx = -10; dx <= 10; dx++)
                Terraria.Main.tile[floorTx + dx, floorTy].ResetToType(savedFloor[dx + 10]);
            Check(okCalm && !jumpCalm && okHeadOn && jumpHeadOn,
                $"native TileID.Asphalt hugs runway during calm barrage and hops over head-on Twin (calmJump={jumpCalm}, headOnJump={jumpHeadOn})");

            // 7d. Non-blocking arena station geometry: Campfire & CatBast on floor + HeartLantern high overhead keep corridor clear & grant buffs.
            bool corridorClear = !Terraria.Collision.SolidCollision(actor.position - new Vector2(160f, 240f), 320, 224);
            Terraria.Main.tile[floorTx - 2, floorTy - 1].ResetToType(TileID.Campfire);
            Terraria.Main.tile[floorTx + 2, floorTy - 1].ResetToType(TileID.CatBast);
            Terraria.Main.tile[floorTx, floorTy - 24].ResetToType(TileID.WoodBlock);
            var lanternTile = Terraria.Main.tile[floorTx, floorTy - 23];
            lanternTile.ResetToType(TileID.HangingLanterns);
            lanternTile.TileFrameY = 9 * 36;
            for (int b = 0; b < Player.MaxBuffs; b++) { actor.buffType[b] = 0; actor.buffTime[b] = 0; }
            int savedNetMode = Terraria.Main.netMode;
            bool gotAuras;
            try
            {
                Terraria.Main.netMode = NetmodeID.Server;
                var refreshBiomes = asm.GetType("TerrariaPlayerAgent.Common.NativeFishing")!.GetMethod("RefreshServerBiomes", all)!;
                refreshBiomes.Invoke(null, [actor]);
                gotAuras = actor.HasBuff(BuffID.Campfire) && actor.HasBuff(BuffID.HeartLamp) && actor.HasBuff(BuffID.CatBast);
            }
            finally
            {
                Terraria.Main.netMode = savedNetMode;
                for (int dx = -4; dx <= 4; dx++)
                    for (int dy = 1; dy <= 24; dy++)
                        Terraria.Main.tile[floorTx + dx, floorTy - dy].ClearEverything();
            }
            Check(corridorClear && gotAuras,
                $"arena stations keep flight corridor obstacle-free and mirror Campfire/HeartLamp/CatBast buffs natively (clear={corridorClear}, auras={gotAuras})");

            kiteBoss.active = false;

            // 8. Late-game Master Boss tactics, part focus, and custom-collision beam/trail hazards.
            var golemBody = Spawn(100, NPCID.Golem, NPCAIStyleID.GolemBody, 220);
            golemBody.boss = true;
            golemBody.dontTakeDamage = true;
            var golemHead = Spawn(101, NPCID.GolemHead, NPCAIStyleID.GolemHead, 220);
            var golemFist = Spawn(102, NPCID.GolemFistLeft, NPCAIStyleID.GolemFist, 90);
            Check(ReferenceEquals(resolveAim.Invoke(null, [actor, golemBody, actor.inventory[0], true, false, "击败石巨人"]), golemHead),
                "Golem Phase 1 focuses GolemHead over closer extending fists instead of splitting fire");
            golemBody.velocity = new Vector2(0, -8f);
            Check(Pattern(golemBody) == "Charge", "leaping Golem body recognized as Charge");
            golemBody.active = golemHead.active = golemFist.active = false;

            var dukeMain = Spawn(103, NPCID.DukeFishron, NPCAIStyleID.DukeFishron, 340);
            dukeMain.boss = true;
            dukeMain.chaseable = false;
            dukeMain.dontTakeDamage = false;
            Check((bool)activeEnc.Invoke(null, [dukeMain])!,
                "Duke Fishron Phase 3 unchaseable teleport keeps bound boss encounter active");
            dukeMain.chaseable = true;
            var bubble = Spawn(104, NPCID.DetonatingBubble, 0, 360);
            bubble.velocity = new Vector2(-10f, 0f);
            bubble.damage = 100;
            Check(Pattern(bubble) == "Charge" &&
                ReferenceEquals(resolveAim.Invoke(null, [actor, dukeMain, actor.inventory[0], true, false, "击败猪龙鱼公爵"]), bubble),
                "Duke Fishron intercepts approaching Detonating Bubble within 420px before contact");
            bubble.active = false;
            var sharkron = Spawn(112, NPCID.Sharkron, 0, 380);
            sharkron.velocity = new Vector2(-12f, 0f);
            Check(ReferenceEquals(resolveAim.Invoke(null, [actor, dukeMain, actor.inventory[0], true, false, "击败猪龙鱼公爵"]), sharkron),
                "Duke Fishron intercepts approaching Sharkron within 440px before contact");
            // Multi-segment Cthulunado merges into a full-height vertical column without starving regular shots.
            for (int seg = 0; seg < 6; seg++)
            {
                var nado = Terraria.Main.projectile[20 + seg];
                nado.SetDefaults(ProjectileID.Cthulunado);
                nado.active = true;
                nado.hostile = true;
                nado.damage = 70;
                nado.timeLeft = 200;
                nado.width = 200;
                nado.height = 56;
                nado.velocity = Vector2.Zero;
                nado.Center = actor.Center + new Vector2(180f, -seg * 52f);
            }
            actor.velocity = new Vector2(10f, 0f);
            Call(danger, "Observe", actor);
            float nadoInto = (float)costMethod.Invoke(danger, [new Vector2(160f, 0f)])!;
            float nadoAway = (float)costMethod.Invoke(danger, [new Vector2(-160f, 0f)])!;
            Check((bool)Property(danger, "TornadoThreat")! && nadoInto > nadoAway + 200f,
                $"Cthulunado column merged and penalized on forward flight (into={nadoInto:F0}, away={nadoAway:F0})");
            for (int seg = 0; seg < 6; seg++) Terraria.Main.projectile[20 + seg].active = false;
            actor.velocity = Vector2.Zero;
            Call(danger, "Clear");
            sharkron.active = dukeMain.active = false;

            // 8e. Native Hoverboard (wingsLogic=22) emits Down + Jump during calm Empress hover,
            // climbs when Empress dashes level/below, and drops away (never climbs into her) when Empress is above.
            actor.wingsLogic = ArmorIDs.Wing.Hoverboard;
            actor.wingTime = 140;
            actor.position.Y -= 48f; // airborne
            actor.velocity = new Vector2(6f, 0f);
            var empressHover = Spawn(108, NPCID.HallowBoss, NPCAIStyleID.EmpressOfLight, 480);
            empressHover.boss = true;
            empressHover.ai[0] = 1; // Hover/idle
            object hoverState = Activator.CreateInstance(kiteType)!;
            kiteType.GetField("Horizontal", all)!.SetValue(hoverState, -1);
            object?[] hoverArgs = [demo, actor, empressHover, actor.Bottom + new Vector2(0, 48f), 1600f, 2200f, hoverState, null];
            bool okHover = (bool)evalKite.Invoke(danger, hoverArgs)!;
            int hoverVert = (int)hoverArgs[7]!.GetType().GetProperty("Vertical", all)!.GetValue(hoverArgs[7])!;
            bool hoverJump = (bool)hoverArgs[7]!.GetType().GetProperty("Jump", all)!.GetValue(hoverArgs[7])!;
            empressHover.ai[0] = 8; empressHover.ai[1] = 40; // Empress horizontal dash below actor -> climb!
            empressHover.Center = new Vector2(empressHover.Center.X, actor.Center.Y + 48f);
            object dashEvadeState = Activator.CreateInstance(kiteType)!;
            kiteType.GetField("Horizontal", all)!.SetValue(dashEvadeState, -1);
            object?[] dashEvadeArgs = [demo, actor, empressHover, actor.Bottom + new Vector2(0, 48f), 1600f, 2200f, dashEvadeState, null];
            bool okDashEvade = (bool)evalKite.Invoke(danger, dashEvadeArgs)!;
            int dashVert = (int)dashEvadeArgs[7]!.GetType().GetProperty("Vertical", all)!.GetValue(dashEvadeArgs[7])!;
            bool dashJump = (bool)dashEvadeArgs[7]!.GetType().GetProperty("Jump", all)!.GetValue(dashEvadeArgs[7])!;
            // Now place dashing Empress 80px ABOVE actor: must drop away (Jump=false), never climb up into her!
            empressHover.Center = new Vector2(empressHover.Center.X, actor.Center.Y - 80f);
            object dashBelowState = Activator.CreateInstance(kiteType)!;
            kiteType.GetField("Horizontal", all)!.SetValue(dashBelowState, -1);
            kiteType.GetField("VerticalMode", all)!.SetValue(dashBelowState, 1); // even if previously climbing
            object?[] dashBelowArgs = [demo, actor, empressHover, actor.Bottom + new Vector2(0, 48f), 1600f, 2200f, dashBelowState, null];
            bool okDashBelow = (bool)evalKite.Invoke(danger, dashBelowArgs)!;
            bool dashBelowJump = (bool)dashBelowArgs[7]!.GetType().GetProperty("Jump", all)!.GetValue(dashBelowArgs[7])!;
            actor.position.Y += 48f;
            actor.velocity = Vector2.Zero;
            empressHover.active = false;
            Check(okHover && hoverVert == 1 && hoverJump && okDashEvade && dashVert == 0 && dashJump && okDashBelow && !dashBelowJump,
                $"Hoverboard boosts on calm Empress hover, climbs over low dash, and drops under overhead dash (hover={hoverVert}/{hoverJump}, low={dashVert}/{dashJump}, belowJump={dashBelowJump})");

            var empress = Spawn(105, NPCID.HallowBoss, NPCAIStyleID.EmpressOfLight, 380);
            empress.boss = true;
            empress.ai[0] = 0; Check(Pattern(empress) == "Transform", "Empress spawn recognized as Transform");
            empress.ai[0] = 1; Check(Pattern(empress) == "Hover", "Empress idle transition recognized as Hover");
            empress.ai[0] = 8; empress.ai[1] = 10; Check(Pattern(empress) == "Windup", "Empress dash alignment recognized as Windup");
            empress.ai[0] = 8; empress.ai[1] = 40; Check(Pattern(empress) == "Charge", "Empress horizontal dash recognized as Charge");
            empress.ai[0] = 6; Check(Pattern(empress) == "Barrage", "Empress Sun Dance recognized as Barrage");
            empress.ai[0] = 13; Check(Pattern(empress) == "Leaving", "Empress despawn recognized as Leaving");
            // 8a. FairyQueenSunDance (923) sweeping beam anchored 450px away pointing straight through actor.
            var sunBeam = Terraria.Main.projectile[15];
            sunBeam.SetDefaults(ProjectileID.FairyQueenSunDance);
            sunBeam.active = true;
            sunBeam.hostile = true;
            sunBeam.damage = 60;
            sunBeam.timeLeft = 120;
            sunBeam.scale = 1f;
            sunBeam.localAI[0] = 65f;
            sunBeam.ai[0] = MathF.PI;
            sunBeam.ai[1] = empress.whoAmI;
            sunBeam.rotation = MathF.PI; // points left straight through actor
            sunBeam.Center = actor.Center + new Vector2(450f, 0f);
            actor.velocity = Vector2.Zero;
            Call(danger, "Observe", actor);
            float beamStay = (float)costMethod.Invoke(danger, [Vector2.Zero])!;
            float beamDodge = (float)costMethod.Invoke(danger, [new Vector2(0f, -140f)])!;
            Check((bool)Property(danger, "IncomingShot")! && beamStay > beamDodge + 100f,
                $"Empress Sun Dance (923) beam detected from 450px away and vertical dodge lowers cost (stay={beamStay:F0}, dodge={beamDodge:F0})");
            sunBeam.active = false;

            // 8b. HallowBossLastingRainbow (872) lingering oldPos trail detected even when head is far away.
            var rainbow = Terraria.Main.projectile[16];
            rainbow.SetDefaults(ProjectileID.HallowBossLastingRainbow);
            rainbow.active = true;
            rainbow.hostile = true;
            rainbow.damage = 60;
            rainbow.timeLeft = 180;
            rainbow.Center = actor.Center + new Vector2(900f, 0f); // head is far outside 760px
            rainbow.oldPos = new Vector2[80];
            rainbow.oldPos[20] = actor.position + new Vector2(48f, 0f); // trail sits directly ahead
            actor.velocity = new Vector2(6f, 0f);
            Call(danger, "Observe", actor);
            float trailInto = (float)costMethod.Invoke(danger, [new Vector2(96f, 0f)])!;
            float trailAway = (float)costMethod.Invoke(danger, [new Vector2(-96f, 0f)])!;
            Check((bool)Property(danger, "IncomingShot")! && trailInto > trailAway + 100f,
                $"Empress Everlasting Rainbow (872) oldPos trail detected and penalizes running into wall (into={trailInto:F0}, away={trailAway:F0})");
            rainbow.active = false;

            // 8c. FairyQueenLance (919) telegraphing lance (localAI[0]=45, velocity=0) detected along ai[0].
            var lance = Terraria.Main.projectile[17];
            lance.SetDefaults(ProjectileID.FairyQueenLance);
            lance.active = true;
            lance.hostile = true;
            lance.damage = 60;
            lance.timeLeft = 300;
            lance.localAI[0] = 45f;
            lance.ai[0] = MathF.PI;
            lance.velocity = Vector2.Zero;
            lance.Center = actor.Center + new Vector2(600f, 0f);
            actor.velocity = Vector2.Zero;
            Call(danger, "Observe", actor);
            float lanceStay = (float)costMethod.Invoke(danger, [Vector2.Zero])!;
            float lanceDodge = (float)costMethod.Invoke(danger, [new Vector2(0f, -120f)])!;
            Check((bool)Property(danger, "IncomingShot")! && lanceStay > lanceDodge + 100f,
                $"Empress Ethereal Lance (919) telegraph predicted before launch (stay={lanceStay:F0}, dodge={lanceDodge:F0})");
            lance.active = false;

            // 8d. Moon Lord core/parts targeting & Phantasmal Deathray (455) beam detection.
            var mlCore = Spawn(106, NPCID.MoonLordCore, NPCAIStyleID.MoonLordCore, 260);
            mlCore.boss = true;
            mlCore.damage = mlCore.defDamage = 0;
            mlCore.dontTakeDamage = true;
            var mlHead = Spawn(107, NPCID.MoonLordHead, NPCAIStyleID.MoonLordHead, 260);
            Check(Pattern(mlCore) == "Transform" &&
                ReferenceEquals(resolveAim.Invoke(null, [actor, mlCore, actor.inventory[0], true, false, "击败月球领主"]), mlHead),
                "Moon Lord targets open forehead eye while core is closed");
            mlCore.dontTakeDamage = false;
            Check((bool)activeEnc.Invoke(null, [mlCore])!,
                "Moon Lord open core with zero contact damage keeps bound boss encounter active");
            mlCore.dontTakeDamage = true;
            var ray = Terraria.Main.projectile[18];
            ray.SetDefaults(ProjectileID.PhantasmalDeathray);
            ray.active = true;
            ray.hostile = true;
            ray.damage = 100;
            ray.timeLeft = 100;
            ray.scale = 1f;
            ray.localAI[1] = 1600f;
            ray.ai[0] = 0f;
            ray.ai[1] = mlHead.whoAmI;
            ray.velocity = new Vector2(-1f, 0f);
            ray.Center = actor.Center + new Vector2(600f, 0f);
            Call(danger, "Observe", actor);
            Check((bool)Property(danger, "IncomingShot")!, "Moon Lord Phantasmal Deathray (455) beam detected from 600px away");
            ray.active = false;
            mlCore.active = mlHead.active = empress.active = false;

            // 8e. Celestial Pillar shield minion clearing, Selenian reflection skip, and Solar low-altitude Crawltipede guard.
            var solar = Spawn(113, NPCID.LunarTowerSolar, NPCAIStyleID.CelestialPillar, 360);
            solar.boss = false;
            solar.damage = solar.defDamage = 0;
            solar.dontTakeDamage = true;
            Check((bool)activeEnc.Invoke(null, [solar])!,
                "shielded Celestial Pillar with boss=false and damage=0 keeps combat encounter active");
            var selenian = Spawn(114, NPCID.SolarSolenian, 0, 120);
            selenian.reflectsProjectiles = true;
            var corite = Spawn(115, NPCID.SolarCorite, 0, 260);
            Check(ReferenceEquals(resolveAim.Invoke(null, [actor, solar, actor.inventory[0], true, false, "击败日耀柱"]), corite),
                "shielded Solar Pillar skips spinning reflecting Selenian and focuses vulnerable Corite minion");
            solar.dontTakeDamage = false;
            corite.Center = actor.Center + new Vector2(400f, 0f);
            Check(ReferenceEquals(resolveAim.Invoke(null, [actor, solar, actor.inventory[0], true, false, "击败日耀柱"]), solar),
                "exposed Solar Pillar focuses the Pillar directly when minions are outside close range");
            // Solar Pillar low-altitude guard: Hoverboard must NOT hover or climb at/above 12 tiles above ground
            // (Crawltipede AI_006_Worms aggros when no solid tile exists within 15 tiles below player center).
            actor.wingsLogic = ArmorIDs.Wing.Hoverboard;
            actor.wingTime = 140;
            actor.position.Y -= 192f;
            object solarKiteState = Activator.CreateInstance(kiteType)!;
            kiteType.GetField("Horizontal", all)!.SetValue(solarKiteState, 1);
            object?[] solarArgs = [demo, actor, solar, actor.Bottom + new Vector2(0, 192f), 1600f, 2200f, solarKiteState, null];
            bool okSolarKite = (bool)evalKite.Invoke(danger, solarArgs)!;
            bool solarJump = (bool)solarArgs[7]!.GetType().GetProperty("Jump", all)!.GetValue(solarArgs[7])!;
            int solarVert = (int)solarArgs[7]!.GetType().GetProperty("Vertical", all)!.GetValue(solarArgs[7])!;
            actor.position.Y += 192f;
            Check(okSolarKite && !solarJump && solarVert == 0,
                $"Solar Pillar enforces low-altitude Crawltipede guard (jump={solarJump}, vert={solarVert})");
            selenian.active = corite.active = solar.active = false;
            Call(danger, "Clear");

            // 8f. Fast multi-update swept-segment Cost() anti-tunneling (VortexLaser 48 px/tick passes between integer ticks).
            var vLaser = Terraria.Main.projectile[19];
            vLaser.SetDefaults(ProjectileID.VortexLaser);
            vLaser.active = true;
            vLaser.hostile = true;
            vLaser.damage = 60;
            vLaser.timeLeft = 600;
            vLaser.extraUpdates = 2; // MaxUpdates = 3 -> 48 px/tick
            vLaser.velocity = new Vector2(-16f, 0f);
            vLaser.Center = actor.Center + new Vector2(216f, 0f); // At t=4 -> +24px, at t=5 -> -24px (straddles actor!)
            actor.velocity = Vector2.Zero;
            Call(danger, "Observe", actor);
            float laserStay = (float)costMethod.Invoke(danger, [Vector2.Zero])!;
            float laserDodge = (float)costMethod.Invoke(danger, [new Vector2(0f, -160f)])!;
            Check((bool)Property(danger, "IncomingShot")! && laserStay > 1000f && laserDodge < 200f && laserStay > laserDodge + 2000f,
                $"swept-segment Cost() detects fast 48px/t VortexLaser between integer ticks (stay={laserStay:F0}, dodge={laserDodge:F0})");
            vLaser.active = false;

            // 8g. Vortex Lightning portal telegraph (damage==0), VortexLightning oldPos[] trail, and VortexAcid gravity arc.
            var vPortal = Terraria.Main.projectile[20];
            vPortal.SetDefaults(ProjectileID.VortexVortexLightning);
            vPortal.active = true;
            vPortal.hostile = true;
            vPortal.damage = 0;
            vPortal.timeLeft = 100;
            vPortal.ai[0] = 72f;
            vPortal.ai[1] = MathF.PI; // Aiming left straight at actor
            vPortal.Center = actor.Center + new Vector2(400f, 0f);
            Call(danger, "Observe", actor);
            Check((bool)Property(danger, "IncomingShot")!,
                "zero-damage VortexVortexLightning (578) portal telegraph triggers beam avoidance before firing");
            vPortal.active = false;

            var vAcid = Terraria.Main.projectile[21];
            vAcid.SetDefaults(ProjectileID.VortexAcid);
            vAcid.active = true;
            vAcid.hostile = true;
            vAcid.damage = 50;
            vAcid.timeLeft = 300;
            vAcid.ai[0] = 15f; // Gravity (+0.1f/tick) already active
            vAcid.velocity = new Vector2(-10f, -1.2f);
            vAcid.Center = actor.Center + new Vector2(240f, -10f); // Over 24 ticks: dx=-240, dy=-28.8 + 0.05*24*25 = +1.2 -> hits actor!
            Call(danger, "Observe", actor);
            Check((bool)Property(danger, "IncomingShot")!,
                "VortexAcid (581) upward-launched parabolic arc (+0.1f/tick gravity) is detected before drop-in");
            vAcid.active = false;

            // 8h. Moon Lord synchronized 3-eye focus & Phantasmal Deathray tangent over-the-head orbit.
            mlCore.active = true;
            mlCore.dontTakeDamage = true;
            mlHead.active = true;
            mlHead.dontTakeDamage = false;
            mlHead.lifeMax = 100000;
            mlHead.life = 80000;
            mlHead.Center = actor.Center + new Vector2(500f, -120f);
            var mlHandL = Spawn(116, NPCID.MoonLordHand, NPCAIStyleID.MoonLordHand, 220);
            mlHandL.dontTakeDamage = false;
            mlHandL.lifeMax = 60000;
            mlHandL.life = 6000; // <= 15% HP
            var mlHandR = Spawn(117, NPCID.MoonLordHand, NPCAIStyleID.MoonLordHand, 360);
            mlHandR.dontTakeDamage = false;
            mlHandR.lifeMax = 60000;
            mlHandR.life = 45000;
            Check(ReferenceEquals(resolveAim.Invoke(null, [actor, mlCore, actor.inventory[0], true, false, "击败月球领主"]), mlHead),
                "Moon Lord open Forehead Eye takes priority over closer weakened Hands");
            mlHead.dontTakeDamage = true;
            Check(ReferenceEquals(resolveAim.Invoke(null, [actor, mlCore, actor.inventory[0], true, false, "击败月球领主"]), mlHandR),
                "while Forehead Eye is healthy and closed, Moon Lord softens the higher-HP Hand instead of popping a <=15% Hand early");
            ray.SetDefaults(ProjectileID.PhantasmalDeathray);
            ray.active = true;
            ray.hostile = true;
            ray.damage = 100;
            ray.timeLeft = 140;
            ray.scale = 1f;
            ray.localAI[1] = 1600f;
            ray.ai[0] = 0.015f; // Sweeping clockwise (upward from below-left toward top)
            ray.ai[1] = mlHead.whoAmI;
            ray.velocity = new Vector2(-0.8f, 0.6f); // Pointing down-left; actor is left of mlHead
            ray.Center = actor.Center + new Vector2(500f, -60f);
            Call(danger, "Observe", actor);
            Check((bool)Property(danger, "DeathrayActive")!,
                "sweeping PhantasmalDeathray approaching actor activates Deathray orbit tracking");
            actor.wingsLogic = ArmorIDs.Wing.BetsyWings;
            actor.wingTime = 150;
            object mlKiteState = Activator.CreateInstance(kiteType)!;
            kiteType.GetField("Horizontal", all)!.SetValue(mlKiteState, -1);
            object?[] mlArgs = [demo, actor, mlCore, actor.Bottom, 3200f, 2200f, mlKiteState, null];
            bool okMlKite = (bool)evalKite.Invoke(danger, mlArgs)!;
            int mlDir = (int)mlArgs[7]!.GetType().GetProperty("Horizontal", all)!.GetValue(mlArgs[7])!;
            bool mlJump = (bool)mlArgs[7]!.GetType().GetProperty("Jump", all)!.GetValue(mlArgs[7])!;
            Check(okMlKite && mlDir == 1 && mlJump,
                $"PhantasmalDeathray tangent orbit arcs up & over Forehead Eye (dir={mlDir}, jump={mlJump})");
            ray.active = false;
            mlCore.active = mlHead.active = mlHandL.active = mlHandR.active = false;
            Call(danger, "Clear");

            actor.wingsLogic = prevWings;
            actor.wingTime = prevWingTime;
            actor.releaseJump = prevReleaseJump;
            actor.velocity = Vector2.Zero;
        }
        finally
        {
            Terraria.Main.GameMode = savedMode;
            actor.extraAccessory = savedExtraAcc;
        }
    }
}
