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
        Order("停止");
        Order("击败机械骷髅王");
        var sustained = Property(tasks, "CurrentGoalId");
        Step(1210);
        prime.Center = actor.Center + new Vector2(570, 0);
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
        prime.Center = actor.Center + new Vector2(560, 0);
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
    }
}
