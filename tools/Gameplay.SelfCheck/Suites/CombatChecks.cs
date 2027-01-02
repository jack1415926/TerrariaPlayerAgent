using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace TerrariaPlayerAgent.GameplaySelfCheck;

internal sealed partial class GameplayFixture
{
    internal void RunCombat()
    {
        actor.inventory[54] = new Item(ItemID.WoodenArrow) { stack = 10 };
        var fightType = asm.GetType("TerrariaPlayerAgent.Common.LocalCombat")!;
        var farDummy = new NPC { active = true, life = 1000, width = 20, height = 42 };
        actor.position = new Vector2(20 * 16, 116 * 16 - 42);
        farDummy.position = actor.position + new Vector2(192, -64);
        bool Aimed(int weapon) => (bool)fightType.GetMethod("CanAimAt", all)!.Invoke(null, [actor, farDummy, weapon, 1])!;
        Check(Aimed(ItemID.WoodenBow) && Aimed(ItemID.AmethystStaff),
            "an unobstructed twelve-tile ranged target with a four-tile height difference remains eligible");

        for (int x = 18; x <= 48; x++) ConstructionTile(x, 116, TileID.Dirt);
        const int rangedDummySlot = 70;
        farDummy.whoAmI = rangedDummySlot;
        farDummy.type = farDummy.netID = NPCID.TargetDummy;
        Terraria.Main.npc[rangedDummySlot] = farDummy;
        var dummyCombat = (Terraria.ModLoader.GlobalNPC)New("CombatHitProbe");
        typeof(Terraria.ModLoader.GlobalType<Terraria.ModLoader.GlobalNPC>).GetProperty("PerEntityIndex", all)!
            .SetValue(dummyCombat, (short)0);
        Field(farDummy, "_globals", new[] { dummyCombat });
        Call(dummyCombat, "OnSpawn", farDummy, null);
        actor.position = new Vector2(28 * 16, 116 * 16 - actor.height);
        Vector2 beforeRetreat = actor.position;
        farDummy.position = actor.position + new Vector2(232, 0);
        actor.inventory[5] = new Item(ItemID.WoodenBow);
        actor.inventory[54] = new Item(ItemID.WoodenArrow) { stack = 3 };
        actor.selectedItem = 5;
        actor.velocity = Vector2.Zero;
        actor.itemAnimation = actor.itemTime = 0;
        actor.releaseUseItem = true;
        Order("站远一点，再用木弓射击傀儡");
        Step();
        Check(actor.controlLeft && !actor.controlUseItem,
            $"a bow command near the range cap starts a shorter retreat before shooting ({Activity()})");
        for (int i = 0; i < 35 && !actor.controlUseItem; i++)
        {
            Vector2 move = new(actor.controlLeft ? -2 : actor.controlRight ? 2 : 0, 0);
            actor.velocity = Collision.TileCollision(actor.position, move, actor.width, actor.height);
            actor.position += actor.velocity;
            Step();
        }
        Check(actor.controlUseItem && beforeRetreat.X - actor.position.X is >= 8 and < 32 && Aimed(ItemID.WoodenBow),
            "the bow releases its shot only after actual retreat to a legal station");
        foreach (var projectile in Terraria.Main.projectile) projectile.active = false;
        Call(actor, "ItemCheck_Inner");
        Check(actor.inventory[54].stack == 2 && Terraria.Main.projectile.Any(p => p.active && p.owner == actor.whoAmI &&
            p.type == ProjectileID.WoodenArrowFriendly && p.velocity.X > 0),
            "the retreat is followed by a native shot in the correct direction and spends one arrow");
        FinishItemUse();
        Order("停止");
        actor.position = beforeRetreat;
        actor.velocity = Vector2.Zero;
        farDummy.position = actor.position + new Vector2(250, 0);
        Order("站远一点，再用木弓射击傀儡");
        Step();
        Check(!actor.controlLeft && !actor.controlRight && !actor.controlUseItem && actor.inventory[54].stack == 2 &&
            ((string)Call(tasks, "DescribeActivity")!).Contains("超出当前远程武器的尝试距离"),
            "a bow command with no room for a meaningful retreat stops without moving or spending arrows");

        for (int x = 49; x <= 58; x++) ConstructionTile(x, 116, TileID.Dirt);
        void SetupOrdinaryShot(int weapon, int distance)
        {
            Order("停止");
            actor.position = beforeRetreat;
            actor.velocity = Vector2.Zero;
            actor.statMana = 40;
            actor.itemAnimation = actor.itemTime = 0;
            actor.releaseUseItem = true;
            actor.inventory[5] = new Item(weapon);
            actor.inventory[54] = new Item(ItemID.WoodenArrow) { stack = 3 };
            actor.selectedItem = 5;
            farDummy.position = actor.position + new Vector2(distance, 0);
            farDummy.life = farDummy.lifeMax = 1000;
            farDummy.immune[actor.whoAmI] = 0;
            foreach (var projectile in Terraria.Main.projectile) projectile.active = false;
        }
        bool FireAndAdvanceNativeProjectile()
        {
            Call(actor, "ItemCheck_Inner");
            var projectile = Terraria.Main.projectile.First(p => p.active && p.owner == actor.whoAmI);
            for (int tick = 0; tick < 75 && projectile.active && farDummy.immune[actor.whoAmI] == 0; tick++)
                projectile.Update(projectile.whoAmI);
            return farDummy.immune[actor.whoAmI] > 0 || farDummy.life < 1000;
        }

        var observedCombat = (List<object>)demo.GetType().GetField("combatEvents", all)!.GetValue(demo)!;
        var hitHook = typeof(Terraria.ModLoader.NPCLoader).GetField("HookOnHitByProjectile", all)!.GetValue(null)!;
        var hitGlobals = hitHook.GetType().GetField("hookGlobals", all)!;
        var hitGlobalsByType = hitHook.GetType().GetField("hookGlobalsByType", all)!;
        object? originalHitGlobals = hitGlobals.GetValue(hitHook), originalHitGlobalsByType = hitGlobalsByType.GetValue(hitHook);
        var dummyHitGlobals = new Terraria.ModLoader.GlobalNPC[NPCID.Count][];
        Array.Fill(dummyHitGlobals, Array.Empty<Terraria.ModLoader.GlobalNPC>());
        dummyHitGlobals[NPCID.TargetDummy] = [dummyCombat];
        hitGlobals.SetValue(hitHook, new[] { dummyCombat });
        hitGlobalsByType.SetValue(hitHook, dummyHitGlobals);
        int CopperHitsAfter(int sequence) => observedCombat.Select(entry => JsonSerializer.SerializeToElement(entry))
            .Count(entry => entry.GetProperty("kind").GetString() == "projectile-hit" &&
                entry.GetProperty("npc").GetInt32() == farDummy.whoAmI &&
                entry.GetProperty("item").GetInt32() == ItemID.CopperShortsword &&
                entry.GetProperty("attackSequence").GetInt32() > sequence);
        int CombatSequence() => (int)Property(demo, "AttackSequence")!;
        var copperLaunches = new List<(ulong Tick, int Animation, int Cooldown)>();
        void StepCopperCombat()
        {
            int previousSequence = CombatSequence();
            Step();
            bool ordered = CombatSequence() != previousSequence;
            if (ordered) Check(actor.controlUseItem && actor.itemAnimation == 0 && actor.itemTime == 0,
                "each counted copper short sword press waits for the native animation and cooldown");
            Call(actor, "ItemCheck_Inner");
            if (ordered)
            {
                Check(actor.itemAnimation > 0 && actor.itemTime > 0 && Terraria.Main.projectile.Any(p =>
                    p.active && p.owner == actor.whoAmI && p.type == actor.HeldItem.shoot &&
                    findShot.Invoke(null, [p]) is { } shot && (int)Property(shot, "AttackSequence")! == CombatSequence()),
                    "a counted copper short sword press starts a real native stab and item timers");
                copperLaunches.Add((Terraria.Main.GameUpdateCount, actor.itemAnimation, actor.itemTime));
            }
            // The rest of NPC.Update is outside this fixed-target fixture. Preserve its per-update immunity decay.
            if (farDummy.immune[actor.whoAmI] > 0) farDummy.immune[actor.whoAmI]--;
            foreach (var projectile in Terraria.Main.projectile)
                if (projectile.active && projectile.owner == actor.whoAmI) projectile.Update(projectile.whoAmI);
        }

        SetupOrdinaryShot(ItemID.CopperShortsword, 16);
        int beforeThreeStabs = CombatSequence();
        Order("用铜短剑攻击傀儡三次");
        object? countedCombatId = Property(tasks, "CurrentGoalId");
        Check(Goal("用铜短剑攻击傀儡0次", out _) is false && Goal("用铜短剑攻击傀儡二十一次", out _) is false &&
            Equals(Property(tasks, "CurrentGoalId"), countedCombatId),
            "invalid requested hit counts do not take over an accepted combat order");
        for (int i = 0; i < 180; i++) StepCopperCombat();
        string threeStabResult = (string)Call(tasks, "DescribeActivity")!;
        Check(copperLaunches.Count == 3 && CopperHitsAfter(beforeThreeStabs) == 3 &&
            Property(tasks, "CurrentGoalId") == null && threeStabResult.Contains("已命中 3 次"),
            $"the Chinese three-hit order completes exactly three native copper stabs ({copperLaunches.Count} stabs, {CopperHitsAfter(beforeThreeStabs)} hits, {threeStabResult})");
        Check(copperLaunches.Zip(copperLaunches.Skip(1)).All(pair =>
            pair.Second.Tick - pair.First.Tick >= (ulong)Math.Max(pair.First.Animation, pair.First.Cooldown)),
            "consecutive counted stabs consume the native item animation and cooldown between presses");

        SetupOrdinaryShot(ItemID.CopperShortsword, 16);
        copperLaunches.Clear();
        int beforeStoppedStabs = CombatSequence();
        Order("用铜短剑攻击傀儡3次");
        for (int i = 0; i < 60 && CopperHitsAfter(beforeStoppedStabs) == 0; i++) StepCopperCombat();
        Check(copperLaunches.Count == 1 && CopperHitsAfter(beforeStoppedStabs) == 1 && actor.itemAnimation > 0 &&
            Property(tasks, "CurrentGoalId") != null, "stop fixture reaches the first confirmed hit while a three-hit goal and animation remain active");
        Order("停止");
        for (int i = 0; i < 100; i++) StepCopperCombat();
        Check(copperLaunches.Count == 1 && CopperHitsAfter(beforeStoppedStabs) == 1 &&
            !actor.controlUseItem && actor.itemAnimation == 0 && Property(tasks, "CurrentGoalId") == null,
            "stopping mid-command leaves the completed stab intact and never launches the next two");
        hitGlobals.SetValue(hitHook, originalHitGlobals);
        hitGlobalsByType.SetValue(hitHook, originalHitGlobalsByType);

        SetupOrdinaryShot(ItemID.WoodenBow, 20 * 16);
        Call(demo, "Attack", 1, 1, farDummy.Center, null);
        Step();
        Check(!FireAndAdvanceNativeProjectile(), "a native wooden arrow aimed straight drops short of the dummy at twenty tiles");
        foreach (var (weapon, distance) in new[] { (ItemID.WoodenBow, 24 * 16), (ItemID.AmethystStaff, 26 * 16) })
        {
            SetupOrdinaryShot(weapon, distance);
            Order(weapon == ItemID.WoodenBow ? "用木弓攻击傀儡一次" : "用紫晶法杖攻击傀儡一次");
            Step();
            Check(actor.controlUseItem && !actor.controlRight && !actor.controlLeft && FireAndAdvanceNativeProjectile(),
                $"ordinary ordered weapon {weapon} fires and lands its native hit from {distance / 16} tiles");
            Check(weapon == ItemID.WoodenBow ? actor.inventory[54].stack == 2 : actor.statMana < 40,
                "the native ranged hit still consumes the correct weapon resource");
        }
        SetupOrdinaryShot(ItemID.WoodenBow, 24 * 16);
        ConstructionTile(40, 113, TileID.Stone);
        Order("用木弓攻击傀儡一次");
        Step();
        Check(!actor.controlUseItem && actor.inventory[54].stack == 3,
            "an obstruction along the compensated arrow arc prevents a long shot");
        Tile arrowObstruction = Terraria.Main.tile[40, 113];
        arrowObstruction.HasTile = false;
        // Cross the normal goal entry, input arbitration, native item use and projectile update.
        foreach (var (weapon, ammoType, distance) in new[]
        {
            (ItemID.IronShortsword, ItemID.None, 27),
            (ItemID.Spear, ItemID.None, 48),
            (ItemID.EnchantedSword, ItemID.None, 112),
            (ItemID.CobaltRepeater, ItemID.JestersArrow, 128),
            (ItemID.Minishark, ItemID.MusketBall, 128),
            (ItemID.Handgun, ItemID.SilverBullet, 128),
            (ItemID.Shuriken, ItemID.None, 112),
            (ItemID.SpaceGun, ItemID.None, 144),
            (ItemID.BeeGun, ItemID.None, 92),
            (ItemID.BlandWhip, ItemID.None, 52),
            (ItemID.WoodYoyo, ItemID.None, 76)
        })
        {
            SetupOrdinaryShot(weapon, distance);
            ContentSamples.ItemsByType.TryAdd(weapon, new Item(weapon));
            actor.inventory[5].stack = actor.inventory[5].consumable ? 3 : 1;
            actor.inventory[54] = ammoType == ItemID.None ? new Item() : new Item(ammoType) { stack = 20 };
            int itemCount = actor.inventory[5].stack;
            int mana = actor.statMana;
            int cost = actor.GetManaCost(actor.inventory[5]);
            var humanItem = owner.HeldItem;
            Order($"用 #{weapon} 攻击傀儡一次");
            Step();
            Check(actor.controlUseItem, $"goal arms native weapon {weapon} ({Activity()})");
            Call(actor, "ItemCheck_Inner");
            var initialShots = Terraria.Main.projectile.Where(p => p.active && p.owner == actor.whoAmI).ToArray();
            Check(initialShots.Length > 0 && initialShots.All(p => findShot.Invoke(null, [p]) != null),
                $"native weapon {weapon} spawns attributed projectiles");
            for (int tick = 0; tick < 90 && farDummy.life == 1000; tick++)
            {
                Step();
                Call(actor, "ItemCheck_Inner");
                foreach (var projectile in Terraria.Main.projectile)
                    if (projectile.active && projectile.owner == actor.whoAmI) projectile.Update(projectile.whoAmI);
            }
            Check(farDummy.life < 1000, $"native projectile from {weapon} damages the bound target");
            if (weapon == ItemID.BlandWhip)
                Check(actor.MinionAttackTargetNPC == farDummy.whoAmI, "the native whip hit sets the actor minion target");
            Check((ammoType == ItemID.None || actor.inventory[54].stack is >= 19 and <= 20) &&
                (cost == 0 || actor.statMana == mana - cost) &&
                (itemCount == 1 || actor.inventory[5].stack == itemCount - 1) &&
                ReferenceEquals(humanItem, owner.HeldItem) && Terraria.Main.myPlayer == 255,
                $"native weapon {weapon} observes resource and actor boundaries");
        }

        SetupOrdinaryShot(ItemID.Handgun, 128);
        actor.inventory[54] = new Item(ItemID.WoodenArrow);
        Check(Goal($"用 #{ItemID.Handgun} 攻击傀儡一次", out _) is false && !actor.controlUseItem,
            "wrong ammo rejects a requested gun without substituting another weapon");
        actor.inventory[54] = new Item(ItemID.MusketBall);
        Order($"用 #{ItemID.Handgun} 攻击傀儡一次");
        Step();
        Call(actor, "ItemCheck_Inner");
        var lastBullet = Terraria.Main.projectile.Single(p => p.active && p.owner == actor.whoAmI);
        Check(actor.inventory[54].IsAir && findShot.Invoke(null, [lastBullet]) != null,
            "the final round remains attributed after native ammo consumption");
        Order("停止");
        actor.itemAnimation = actor.itemTime = 0;
        actor.inventory[54] = new Item(ItemID.SilverBullet) { stack = 3 };
        Order($"用 #{ItemID.Handgun} 攻击傀儡一次");
        Step();
        int beforeOldHit = farDummy.life;
        for (int tick = 0; tick < 60 && lastBullet.active && farDummy.life == beforeOldHit; tick++)
            lastBullet.Update(lastBullet.whoAmI);
        Check(farDummy.life < beforeOldHit && Activity().Contains("已命中 0 次"),
            "an old native bullet may hit but cannot complete a replacement goal");
        Order("停止");
        Check(!actor.controlUseItem, "stop releases the next press before it commits");

        SetupOrdinaryShot(ItemID.Grenade, 96);
        Check(Goal($"用 #{ItemID.Grenade} 攻击傀儡一次", out _) is false &&
            !CanAttack(new Item(ItemID.Dynamite)) && !CanAttack(new Item(ItemID.Sandgun)),
            "native explosive and terrain-placement families never receive an ordinary attack press");

        Projectile StartSpecial(int weapon, int distance, int mana = 100)
        {
            SetupOrdinaryShot(weapon, distance);
            ContentSamples.ItemsByType.TryAdd(weapon, new Item(weapon));
            actor.statMana = mana;
            actor.channel = false;
            actor.reuseDelay = 0;
            Order($"用 #{weapon} 攻击傀儡一次");
            Step();
            Check(actor.controlUseItem, $"17AB native press {weapon} ({Activity()})");
            Call(actor, "ItemCheck_Inner");
            var spawned = Terraria.Main.projectile.FirstOrDefault(p => p.active && p.owner == actor.whoAmI);
            Check(spawned != null && findShot.Invoke(null, [spawned]) != null,
                $"17AB attributed spawn {weapon}, mana={actor.statMana}, buff={actor.HasBuff(actor.HeldItem.buffType)}");
            return spawned!;
        }

        void AdvanceSpecial()
        {
            Step();
            Call(actor, "ItemCheck_Inner");
            actor.slotsMinions = 0;
            actor.numMinions = 0;
            foreach (var p in Terraria.Main.projectile)
                if (p.active && p.owner == actor.whoAmI) p.Update(p.whoAmI);
        }

        // A full world normally creates the shared static immunity rows at startup.
        for (int i = 0; i < Projectile.perIDStaticNPCImmunity.Length; i++)
            Projectile.perIDStaticNPCImmunity[i] ??= new uint[Terraria.Main.maxNPCs];
        int oldMinions = actor.maxMinions, oldTurrets = actor.maxTurrets;
        actor.maxMinions = actor.maxTurrets = 1;
        hitGlobals.SetValue(hitHook, new[] { dummyCombat });
        hitGlobalsByType.SetValue(hitHook, dummyHitGlobals);
        var baby = StartSpecial(ItemID.SlimeStaff, 64, 10);
        Check(baby.minion && actor.HasBuff(actor.HeldItem.buffType) && actor.statMana == 0 &&
            actor.MinionAttackTargetNPC == farDummy.whoAmI && farDummy.life == 1000,
            "17A summon cast has native buff, exact mana debit and target without claiming a hit");
        actor.statMana = 40;
        for (int tick = 0; tick < 120 && farDummy.life == 1000; tick++)
        {
            // No Main.Update in this fixture. Refresh the native buff input from live projectiles.
            actor.ownedProjectileCounts[baby.type] = Terraria.Main.projectile.Count(p =>
                p.active && p.owner == actor.whoAmI && p.type == baby.type);
            actor.UpdateBuffs(actor.whoAmI);
            AdvanceSpecial();
        }
        Check(farDummy.life < 1000 && actor.statMana == 40, $"17A slime hits through native AI ({baby.active}, {baby.Center}, {farDummy.Center}, {actor.slime})");
        Step();
        Check(Property(tasks, "CurrentGoalId") == null && actor.slime && baby.active,
            "17A only the native minion hit completes the bound order");
        hitGlobals.SetValue(hitHook, originalHitGlobals);
        hitGlobalsByType.SetValue(hitHook, originalHitGlobalsByType);
        actor.ownedProjectileCounts[baby.type] = 0;
        Order("停止");
        Check(baby.active && actor.MinionAttackTargetNPC == -1, "17A ordinary stop clears focus but retains the minion");
        int slimeBuff = actor.HeldItem.buffType;
        actor.itemAnimation = actor.itemTime = actor.reuseDelay = 0;
        actor.inventory[5] = new Item(ItemID.BlandWhip);
        farDummy.position = actor.position + new Vector2(52, 0);
        farDummy.immune[actor.whoAmI] = 0;
        Order($"用 #{ItemID.BlandWhip} 攻击傀儡一次");
        Step();
        Call(actor, "ItemCheck_Inner");
        var whip = Terraria.Main.projectile.Single(p => p.active && p.owner == actor.whoAmI && ProjectileID.Sets.IsAWhip[p.type]);
        // Clear the tactical designation so only the native whip hit can restore it.
        actor.MinionAttackTargetNPC = -1;
        int lifeBeforeWhip = farDummy.life;
        for (int tick = 0; tick < 40 && whip.active && farDummy.life == lifeBeforeWhip; tick++)
        {
            Call(actor, "ItemCheck_Inner");
            whip.Update(whip.whoAmI);
        }
        Check(farDummy.life < lifeBeforeWhip && baby.active && baby.OwnerMinionAttackTargetNPC == farDummy,
            "17A native whip hit restores the living minion's focus");
        Order("停手");
        Check(!baby.active && !actor.HasBuff(slimeBuff), "17A cease fire removes the minion and buff");
        Order("允许攻击");
        _ = StartSpecial(ItemID.OpticStaff, 80);
        var twins = Terraria.Main.projectile.Where(p => p.active && p.minion && p.owner == actor.whoAmI).ToArray();
        Check(twins.Length == 2 && twins.All(p => p.minionSlots == 0.5f), "17A optic pair occupies two native half slots");
        actor.maxMinions = 0;
        AdvanceSpecial();
        Check(twins.All(p => !p.active), "17A native update retires over-capacity twins");
        actor.maxMinions = 1;
        actor.ClearBuff(actor.HeldItem.buffType);
        var turret = StartSpecial(ItemID.StaffoftheFrostHydra, 240);
        Check(turret.sentry && actor.statMana == 80, "17A sentry consumes native mana");
        bool fired = false;
        for (int tick = 0; tick < 140; tick++)
        {
            AdvanceSpecial();
            fired |= Terraria.Main.projectile.Any(p => p.active && p.type == ProjectileID.FrostBlastFriendly &&
                p.owner == actor.whoAmI && findShot.Invoke(null, [p]) != null);
        }
        Check(fired, $"17A hydra fires an attributed projectile ({turret.Center}, {turret.ai[0]})");
        Check(turret.active && actor.statMana == 80, "17A full turret capacity prevents recasting");
        Order("停手");
        Check(!turret.active, "17A cease fire retires sentry");
        Order("允许攻击");
        var switched = StartSpecial(ItemID.SlimeStaff, 64);
        Call(tasks, "RevokeCombatForLogisticsSwitch", actor);
        Check(!switched.active && !actor.HasBuff(actor.HeldItem.buffType) && Property(tasks, "CurrentGoalId") == null,
            "17A logistics revocation removes active minion, buff and task");
        var dismissed = StartSpecial(ItemID.SlimeStaff, 64);
        Order("解除召唤");
        Check(!dismissed.active && !(bool)Property(tasks, "HoldFire")!, "17A dismissal does not impose cease fire");
        var abandoned = StartSpecial(ItemID.SlimeStaff, 64);
        Netplay.Clients[0].State = 0;
        Call(demo, "PreUpdatePlayers");
        Netplay.Clients[0].State = 10;
        Check(!abandoned.active && !actor.HasBuff(actor.HeldItem.buffType), "17A controller loss retires summon and buff");

        var claimedMinion = StartSpecial(ItemID.SlimeStaff, 64);
        var realPet = Terraria.Main.projectile[12];
        realPet.SetDefaults(ProjectileID.Puppy);
        realPet.owner = owner.whoAmI;
        realPet.active = true;
        Netplay.Clients[actor.whoAmI].State = 1;
        Call(demo, "PreUpdatePlayers");
        Netplay.Clients[actor.whoAmI].State = 0;
        Check(!claimedMinion.active && realPet.active, "17A slot takeover retires only AI summons");
        realPet.active = false;
        actor.maxMinions = oldMinions;
        actor.maxTurrets = oldTurrets;

        var flail = StartSpecial(ItemID.BallOHurt, 108);
        for (int tick = 0; tick < 10; tick++) AdvanceSpecial();
        Check(!actor.channel && flail.ai[0] != 0, "17B flail spins then launches on release");
        for (int tick = 0; tick < 90 && flail.active; tick++) AdvanceSpecial();
        Check(!flail.active, "17B native flail returns");
        var missile = StartSpecial(ItemID.MagicMissile, 192);
        AdvanceSpecial();
        Check(actor.channel && missile.velocity.X > 0, "17B guided missile follows actor aim");
        Order("原地等我");
        Check(!actor.channel && !missile.active, "17B canceled guidance cannot fire on release");
        var cannon = StartSpecial(ItemID.ChargedBlasterCannon, 192, 400);
        for (int tick = 0; tick < 35; tick++) AdvanceSpecial();
        Check(actor.channel && cannon.ai[0] >= 30 && actor.statMana < 400, "17B cannon charges on native AI clock and pays mana");
        Order("停止");
        AdvanceSpecial();
        Check(!actor.channel && !Terraria.Main.projectile.Any(p => p.active && p.owner == actor.whoAmI),
            "17B cancel leaves no armed cannon or fragments");
        cannon = StartSpecial(ItemID.ChargedBlasterCannon, 192, 400);
        farDummy.life = farDummy.lifeMax = 100000;
        bool laser = false;
        for (int tick = 0; tick < 220 && cannon.active; tick++)
        {
            AdvanceSpecial();
            laser |= Terraria.Main.projectile.Any(p => p.active && p.type == ProjectileID.ChargedBlasterLaser &&
                p.owner == actor.whoAmI && findShot.Invoke(null, [p]) != null);
        }
        Check(laser && !actor.channel && !cannon.active, $"17B native full charge produces beam then ends ({laser}, {cannon.ai[0]}, {actor.channel})");
        var tornado = StartSpecial(ItemID.BookStaff, 160);
        Check(actor.altFunctionUse == 2 && tornado.type != actor.HeldItem.shoot, "17B native BookStaff alternate produces the tornado");
        actor.altFunctionUse = 0;

        actor.yoyoGlove = true;
        var primaryYoyo = StartSpecial(ItemID.WoodYoyo, 76);
        for (int tick = 0; tick < 45 && farDummy.life == 1000; tick++) AdvanceSpecial();
        Check(farDummy.life < 1000 && Terraria.Main.projectile.Any(p => p.active && p != primaryYoyo &&
            p.type == primaryYoyo.type && p.owner == actor.whoAmI && findShot.Invoke(null, [p]) != null),
            "17B native glove creates a second attributed yoyo on hit");
        actor.yoyoGlove = false;

        // Yoyo AI_099_2 gets the live per-actor cursor and performs its own return on stop.
        SetupOrdinaryShot(ItemID.WoodYoyo, 80);
        Order($"用 #{ItemID.WoodYoyo} 攻击傀儡一次");
        Step();
        Call(actor, "ItemCheck_Inner");
        var yoyo = Terraria.Main.projectile.Single(p => p.active && p.owner == actor.whoAmI);
        yoyo.Update(yoyo.whoAmI);
        Check(actor.channel && actor.controlUseItem && findShot.Invoke(null, [yoyo]) != null &&
            Math.Abs(yoyo.ai[0] - farDummy.Center.X) < 2, "the native yoyo follows the held actor cursor");
        farDummy.position.Y -= 16;
        Step();
        Call(actor, "ItemCheck_Inner");
        yoyo.Update(yoyo.whoAmI);
        Check(actor.channel && Math.Abs(yoyo.ai[1] - farDummy.Center.Y) < 2,
            "a held yoyo updates its aim after the target changes height");
        Order("停止");
        Step();
        Call(actor, "ItemCheck_Inner");
        yoyo.Update(yoyo.whoAmI);
        Check(!actor.channel && !actor.controlUseItem && yoyo.ai[0] < 0 && Terraria.Main.myPlayer == 255,
            "stop releases the authorized yoyo into native retraction");
        for (int tick = 0; tick < 60 && yoyo.active; tick++) yoyo.Update(yoyo.whoAmI);
        Check(!yoyo.active, "the stopped yoyo returns and retires through native AI");

        SetupOrdinaryShot(ItemID.WoodYoyo, 80);
        Order($"用 #{ItemID.WoodYoyo} 攻击傀儡一次");
        Step();
        Call(actor, "ItemCheck_Inner");
        var supersededYoyo = Terraria.Main.projectile.Single(p => p.active && p.owner == actor.whoAmI);
        var actorClient = Netplay.Clients[actor.whoAmI];
        int savedState = actorClient.State;
        actorClient.State = 10;
        try
        {
            supersededYoyo.Update(supersededYoyo.whoAmI);
            Check(!supersededYoyo.active, "a connection claiming the old actor slot cannot inherit a controlled yoyo");
        }
        finally { actorClient.State = savedState; }

        SetupOrdinaryShot(ItemID.Shuriken, 96);
        Terraria.Main.blockMouse = false;
        Order($"用 #{ItemID.Shuriken} 攻击傀儡一次");
        Step();
        Call(actor, "ItemCheck_Inner");
        Check(actor.inventory[5].stack == 0 && !Terraria.Main.blockMouse &&
            Terraria.Main.projectile.Any(p => p.active && p.type == ProjectileID.Shuriken && findShot.Invoke(null, [p]) != null),
            "the final throwing item is debited without writing the human mouse gate");

        SetupOrdinaryShot(ItemID.Handgun, 152);
        farDummy.type = farDummy.netID = NPCID.BlueSlime;
        farDummy.damage = 12;
        farDummy.velocity = new Vector2(2, -1);
        actor.inventory[54] = new Item(ItemID.MusketBall) { stack = 20 };
        Order($"用 #{ItemID.Handgun} 攻击蓝史莱姆");
        Step();
        Check(actor.controlUseItem && Property(demo, "AttackAim") is Vector2 lead &&
            lead.X > farDummy.Center.X && lead.Y < farDummy.Center.Y,
            "a moving and rising target gets horizontal and vertical lead through the public goal");
        int launchTick = -1, secondTick = -1;
        int rounds = actor.inventory[54].stack;
        for (int tick = 0; tick < 60 && secondTick < 0; tick++)
        {
            Call(actor, "ItemCheck_Inner");
            if (actor.inventory[54].stack < rounds)
            {
                if (launchTick < 0) launchTick = tick;
                else secondTick = tick;
                rounds = actor.inventory[54].stack;
            }
            if (secondTick < 0) Step();
        }
        Check(launchTick == 0 && secondTick >= actor.HeldItem.useTime && secondTick < 60,
            $"sustained combat repeats at native readiness without waiting for the first hit ({secondTick} ticks)");
        Order("停止");
        for (int tick = 0; tick < 35; tick++)
        {
            Step();
            Call(actor, "ItemCheck_Inner");
        }
        Check(actor.inventory[54].stack == rounds && !actor.controlUseItem,
            "stop releases native repeated attacks without spending another round");

        SetupOrdinaryShot(ItemID.Handgun, 38);
        farDummy.velocity = new Vector2(-4, 0);
        actor.inventory[54] = new Item(ItemID.MusketBall) { stack = 5 };
        Order($"用 #{ItemID.Handgun} 攻击蓝史莱姆");
        Step();
        Check(actor.controlLeft && actor.controlUseItem,
            $"a close advancing enemy produces an owned retreat route and attack input on the same update (L={actor.controlLeft}, R={actor.controlRight}, use={actor.controlUseItem}, {Activity()})");
        Call(actor, "ItemCheck_Inner");
        Check(actor.inventory[54].stack == 4 && Terraria.Main.projectile.Any(p => p.active && p.velocity.X > 0),
            "the native gun fires toward the enemy while movement input points away");
        var savedHumanSlot = owner.selectedItem;
        var savedHumanAmmo = owner.inventory[54];
        Vector2 savedHumanPosition = owner.position;
        int localPlayer = Terraria.Main.myPlayer, mouseX = Terraria.Main.mouseX, mouseY = Terraria.Main.mouseY;
        var humanGun = new Item(ItemID.Handgun);
        try
        {
            Terraria.Main.myPlayer = owner.whoAmI;
            owner.position = actor.position;
            owner.inventory[54] = new Item(ItemID.MusketBall) { stack = 3 };
            Terraria.Main.mouseX = (int)(owner.Center.X - 100 - Terraria.Main.screenPosition.X);
            Terraria.Main.mouseY = (int)(owner.Center.Y - Terraria.Main.screenPosition.Y);
            Call(owner, "ItemCheck_Shoot", owner.whoAmI, humanGun, owner.GetWeaponDamage(humanGun));
            var humanBullet = Terraria.Main.projectile.Single(p => p.active && p.owner == owner.whoAmI);
            Check(owner.inventory[54].stack == 2 && humanBullet.velocity.X < 0 && findShot.Invoke(null, [humanBullet]) == null,
                "a native human gun still aims at its own cursor and consumes its own ammo");
            humanBullet.active = false;
        }
        finally
        {
            Terraria.Main.myPlayer = localPlayer;
            Terraria.Main.mouseX = mouseX;
            Terraria.Main.mouseY = mouseY;
            owner.position = savedHumanPosition;
            owner.selectedItem = savedHumanSlot;
            owner.inventory[54] = savedHumanAmmo;
        }
        Order("停止");
        Check(!actor.controlUseItem && !actor.controlLeft, "stop clears both coordinated inputs");

        SetupOrdinaryShot(ItemID.WoodenBow, 90);
        actor.inventory[54] = new Item(ItemID.WoodenArrow) { stack = 20 };
        Order("用木弓攻击蓝史莱姆");
        bool bowFiredWhileRetreating = false;
        void StepCombatMotion(float targetSpeed)
        {
            farDummy.velocity = new Vector2(targetSpeed, 0);
            farDummy.position += Collision.TileCollision(farDummy.position, farDummy.velocity, farDummy.width, farDummy.height);
            Step();
            Call(actor, "HorizontalMovement");
            actor.velocity.Y = Math.Min(10, actor.velocity.Y + actor.gravity);
            Call(actor, "DryCollision", false, false);
            Call(actor, "SlopingCollision", false, false);
            int previousArrows = actor.inventory[54].stack;
            Call(actor, "ItemCheck_Inner");
            bowFiredWhileRetreating |= actor.controlLeft && actor.inventory[54].stack < previousArrows &&
                Terraria.Main.projectile.Any(p => p.active && p.owner == actor.whoAmI && p.type == ProjectileID.WoodenArrowFriendly && p.velocity.X > 0);
            if (farDummy.immune[actor.whoAmI] > 0) farDummy.immune[actor.whoAmI]--;
            foreach (var projectile in Terraria.Main.projectile)
                if (projectile.active && projectile.owner == actor.whoAmI) projectile.Update(projectile.whoAmI);
        }
        float beforeBowRetreat = actor.Center.X;
        float beforeBowGap = farDummy.Center.X - actor.Center.X;
        for (int tick = 0; tick < 32; tick++) StepCombatMotion(-0.75f);
        float bowRetreat = beforeBowRetreat - actor.Center.X;
        float afterBowGap = farDummy.Center.X - actor.Center.X;
        bool firedOnRetreat = bowFiredWhileRetreating;
        farDummy.position = actor.position + new Vector2(300, 0);
        float beforeBowApproach = actor.Center.X;
        int arrowsBeforeApproach = actor.inventory[54].stack;
        for (int tick = 0; tick < 105; tick++) StepCombatMotion(0.5f);
        float bowApproach = actor.Center.X - beforeBowApproach;
        float finalBowGap = farDummy.Center.X - actor.Center.X;
        Check(bowRetreat >= 24 && afterBowGap > beforeBowGap && firedOnRetreat,
            $"a wooden bow backs out while firing at a moving enemy before contact range (retreat={bowRetreat:F1}px, gap={beforeBowGap:F1}->{afterBowGap:F1}px, fired={firedOnRetreat})");
        Check(bowApproach >= 48 && finalBowGap < 284 &&
            actor.inventory[54].stack < arrowsBeforeApproach && farDummy.life < 1000,
            $"the same wooden bow goal closes a widening gap while launching native arrows and hitting its target (approach={bowApproach:F1}px, gap=300->{finalBowGap:F1}px, arrows={arrowsBeforeApproach}->{actor.inventory[54].stack}, target life={farDummy.life})");
        Order("停止");
        Check(!actor.controlUseItem && !actor.controlLeft && !actor.controlRight, "stopping the bow goal releases its spacing and attack input");

        SetupOrdinaryShot(ItemID.WoodenBow, 300);
        Check(Goal("用木弓攻击蓝史莱姆", out _) is true, "a named wooden bow target can be acquired inside the dry aiming distance");
        Order("停止");
        farDummy.position = actor.position + new Vector2(400, 0);
        Check(Goal("用木弓攻击蓝史莱姆", out _) is true, "local observation can acquire a target beyond the current shot envelope");
        Step();
        Check(!actor.controlUseItem && actor.controlRight, "a distant target requires approach before release");
        Order("停止");
        farDummy.position = actor.position + new Vector2(500, 0);
        Check(Goal("用木弓攻击蓝史莱姆", out _) is false, "named target acquisition stays within local observation");

        SetupOrdinaryShot(ItemID.Handgun, 300);
        actor.inventory[54] = new Item(ItemID.MusketBall) { stack = 3 };
        farDummy.position.Y -= 128;
        farDummy.velocity = Vector2.Zero;
        Order($"用 #{ItemID.Handgun} 攻击蓝史莱姆");
        Step();
        Check(actor.controlRight && actor.controlUseItem && Property(demo, "AttackAim") is Vector2 highAim &&
            highAim.Y < actor.Center.Y - 100, "a high target permits a ground-level firing station and simultaneous gun approach");

        SetupOrdinaryShot(ItemID.CopperShortsword, 120);
        float chaseStart = actor.Center.X;
        dummyHitGlobals[NPCID.BlueSlime] = [dummyCombat];
        hitGlobals.SetValue(hitHook, new[] { dummyCombat });
        hitGlobalsByType.SetValue(hitHook, dummyHitGlobals);
        int beforePursuit = CombatSequence();
        Order("用铜短剑攻击蓝史莱姆一次");
        for (int tick = 0; tick < 150 && CopperHitsAfter(beforePursuit) == 0; tick++) StepCombatMotion(0.5f);
        Check(actor.Center.X > chaseStart + 60 && farDummy.life < 1000 && CopperHitsAfter(beforePursuit) == 1,
            $"a moving slime is pursued and hit by the native short sword (travel={actor.Center.X - chaseStart:F1}, life={farDummy.life}, hits={CopperHitsAfter(beforePursuit)})");
        hitGlobals.SetValue(hitHook, originalHitGlobals);
        hitGlobalsByType.SetValue(hitHook, originalHitGlobalsByType);
        Order("停止");

        // Keep the same public order while native use depletes the last round.
        SetupOrdinaryShot(ItemID.Handgun, 148);
        var storedLoadout = actor.inventory.Take(58).ToArray();
        for (int i = 0; i < storedLoadout.Length; i++) actor.inventory[i] = new Item();
        actor.inventory[0] = new Item(ItemID.CopperShortsword);
        actor.inventory[1] = new Item(ItemID.AmethystStaff);
        actor.inventory[5] = new Item(ItemID.Handgun);
        actor.inventory[54] = new Item(ItemID.MusketBall);
        actor.statMana = 0;
        farDummy.velocity = Vector2.Zero;
        Order("攻击蓝史莱姆");
        var resourceGoal = Property(tasks, "CurrentGoalId");
        StepCombatMotion(0);
        Check(actor.inventory[54].IsAir && actor.HeldItem.type == ItemID.Handgun,
            "flexible combat spends the last native bullet while the staff lacks mana");
        for (int i = 0; i < 40 && actor.selectedItem == 5; i++) StepCombatMotion(0);
        Check(actor.selectedItem == 0 && actor.controlRight && !actor.controlUseItem &&
            Equals(resourceGoal, Property(tasks, "CurrentGoalId")), "empty gun and depleted mana cause a melee approach under the same order");
        actor.statMana = 40;
        StepCombatMotion(0);
        Check(actor.selectedItem == 1 && actor.statMana < 40 && Equals(resourceGoal, Property(tasks, "CurrentGoalId")),
            "restored mana enables a native staff shot without replacing the order");
        actor.statMana = 0;
        actor.inventory[54] = new Item(ItemID.MusketBall, 10);
        var session = tasks.GetType().GetField("combatSession", all)!.GetValue(tasks)!;
        var runningCombat = Property(session, "Local")!;
        Check((bool)Call(runningCombat, "HasReadyAlternative")!, "loaded gun can defer a mana potion on flexible orders");
        actor.inventory[54].TurnToAir();
        Check(!(bool)Call(runningCombat, "HasReadyAlternative")!, "unreachable melee cannot replace mana recovery");
        Order("停止");
        Array.Copy(storedLoadout, actor.inventory, storedLoadout.Length);

        SetupOrdinaryShot(ItemID.Handgun, 100);
        actor.inventory[54] = new Item(ItemID.MusketBall) { stack = 20 };
        farDummy.target = actor.whoAmI;
        farDummy.velocity = new Vector2(-2, 0);
        threat.active = true;
        threat.target = 255;
        threat.position = actor.position - new Vector2(86, 0);
        threat.velocity = Vector2.Zero;
        threat.damage = 7;
        threat.life = 50;
        NPC? DefenseTarget() => (NPC?)Property(tasks.GetType().GetField("localRisk", all)!.GetValue(tasks)!, "Target");
        Step();
        Check(DefenseTarget() == farDummy, "defense favors an incoming focused enemy over a closer idle one");
        farDummy.target = 255;
        farDummy.velocity = Vector2.Zero;
        bool stableDefense = true;
        for (int i = 0; i < 28; i++)
        {
            threat.position.X += i % 2 == 0 ? 2 : -2;
            Step();
            stableDefense &= DefenseTarget() == farDummy;
        }
        Check(stableDefense, "small distance changes do not flip defense across multiple review intervals");
        threat.position.X = actor.position.X - 22;
        Step();
        Check(DefenseTarget() == threat, "imminent contact interrupts the defense hold");
        threat.active = false;
        Step();
        Check(DefenseTarget() == farDummy, "lost focus is discarded immediately");
        var priorOwnerPosition = owner.position;
        owner.position = actor.position + new Vector2(156, 0);
        farDummy.target = owner.whoAmI;
        farDummy.velocity = new Vector2(2, 0);
        Step();
        Check(DefenseTarget() == farDummy, "a hostile leaving the agent toward its targeted nearby teammate remains eligible");
        owner.position = priorOwnerPosition;
        farDummy.velocity = Vector2.Zero;
        Order($"用 #{ItemID.Handgun} 攻击蓝史莱姆");
        threat.active = true;
        Step();
        Check(Property(demo, "AttackAim") is Vector2 pinned && pinned.X > actor.Center.X,
            "a closer identical enemy cannot replace the bound spawn");
        farDummy.friendly = true;
        Step();
        Check(Property(tasks, "CurrentGoalId") == null && !actor.controlUseItem && !actor.controlRight && !actor.controlLeft,
            "a newly friendly target retires the order and clears its inputs");
        farDummy.friendly = false;
        threat.active = false;
        Order("停止");
        farDummy.type = farDummy.netID = NPCID.TargetDummy;
        farDummy.active = false;
        actor.position = new Vector2(20 * 16, 116 * 16 - 42);

        Order("停止");
        Terraria.Main.worldSurface = 116;
        for (int x = 18; x <= 36; x++) ConstructionTile(x, 116, TileID.Dirt);
        ConstructionTile(34, 115, TileID.Iron);
        actor.inventory[0] = new Item(ItemID.CopperPickaxe);
        actor.itemAnimation = actor.itemTime = 0;
        actor.velocity = Vector2.Zero;
        actor.releaseJump = true;
        Order("收集1个铁矿石");
        Step();
        Check(Property(tasks, "CurrentGoalId") != null && actor.controlRight,
            "a distant ore starts moving toward one of its visible standing positions");
        Step(211);
        Step();
        Check(Property(tasks, "CurrentGoalId") == null && ((string)Call(tasks, "DescribeActivity")!).Contains("超时"),
            "mining abandons a stalled standing position without resetting the approach forever");

        actor.inventory[5] = new Item(ItemID.WoodenSword);
        Check(Goal($"panel item hand 5 {ItemID.IronBroadsword} 0", out _) is false && actor.selectedItem == 0,
            "a stale inventory panel selection cannot act on a replacement item");
        Check(Goal($"panel item hand 5 {ItemID.WoodenSword} 0", out _) is true && actor.selectedItem == 5,
            "the inventory panel can select the item in its matching server-side slot");

        // Phase 2 P0 checks: server-authoritative secondary spawns (CrystalBullet -> CrystalShard,
        // HolyArrow -> HallowStar), continuous autoReuse firing, and heal preemption during autofire.
        var ironTile = Terraria.Main.tile[34, 115];
        ironTile.HasTile = false;
        farDummy.active = true;
        SetupOrdinaryShot(ItemID.Megashark, 128);
        actor.inventory[54] = new Item(ItemID.CrystalBullet, 20);
        ContentSamples.ItemsByType.TryAdd(ItemID.Megashark, new Item(ItemID.Megashark));
        ContentSamples.ItemsByType.TryAdd(ItemID.CrystalBullet, new Item(ItemID.CrystalBullet));
        Order($"用 #{ItemID.Megashark} 攻击傀儡一次");
        Step();
        Call(actor, "ItemCheck_Inner");
        var crystal = Terraria.Main.projectile.FirstOrDefault(p => p.active && p.owner == actor.whoAmI && p.type == ProjectileID.CrystalBullet);
        Check(crystal != null && findShot.Invoke(null, [crystal]) != null, "Megashark fires an attributed CrystalBullet");
        if (crystal != null)
        {
            crystal.Kill();
            var shards = Terraria.Main.projectile.Where(p => p.active && p.owner == actor.whoAmI && p.type == ProjectileID.CrystalShard).ToArray();
            Check(shards.Length >= 2 && shards.All(p => findShot.Invoke(null, [p]) != null),
                $"CrystalBullet.Kill spawns attributed CrystalShards on dedicated server (found {shards.Length})");
        }
        foreach (var p in Terraria.Main.projectile) p.active = false;
        SetupOrdinaryShot(ItemID.CobaltRepeater, 128);
        actor.inventory[54] = new Item(ItemID.HolyArrow, 20);
        ContentSamples.ItemsByType.TryAdd(ItemID.HolyArrow, new Item(ItemID.HolyArrow));
        Order($"用 #{ItemID.CobaltRepeater} 攻击傀儡一次");
        Step();
        Call(actor, "ItemCheck_Inner");
        var holy = Terraria.Main.projectile.FirstOrDefault(p => p.active && p.owner == actor.whoAmI && p.type == ProjectileID.HolyArrow);
        Check(holy != null && findShot.Invoke(null, [holy]) != null, "Repeater fires an attributed HolyArrow");
        if (holy != null)
        {
            holy.Kill();
            var stars = Terraria.Main.projectile.Where(p => p.active && p.owner == actor.whoAmI && p.type == ProjectileID.HallowStar).ToArray();
            Check(stars.Length >= 1 && stars.All(p => findShot.Invoke(null, [p]) != null),
                $"HolyArrow.Kill spawns attributed HallowStars on dedicated server (found {stars.Length})");
        }
        foreach (var p in Terraria.Main.projectile) p.active = false;
        Order("停止");

        // Channeled ammo ranged launchers (Vortex Beater & Phantasm via AI_075):
        // verify native held projectile, live bullet/rocket/arrow firing, attribution, ranking, and clean stop/depletion release.
        var weaponFormMethod = asm.GetType("TerrariaPlayerAgent.Common.CombatWeapon")!.GetMethod("Form", all)!;
        var weaponSlotMethod = asm.GetType("TerrariaPlayerAgent.Common.SurvivalEquipment")!.GetMethod("WeaponSlot", all)!;

        SetupOrdinaryShot(ItemID.VortexBeater, 140);
        farDummy.type = farDummy.netID = NPCID.BlueSlime;
        farDummy.damage = farDummy.defDamage = 7;
        farDummy.life = farDummy.lifeMax = 50000;
        ContentSamples.ItemsByType.TryAdd(ItemID.VortexBeater, new Item(ItemID.VortexBeater));
        ContentSamples.ItemsByType.TryAdd(ItemID.ChlorophyteBullet, new Item(ItemID.ChlorophyteBullet));
        actor.inventory[54] = new Item(ItemID.ChlorophyteBullet, 40);
        Check(weaponFormMethod.Invoke(null, [actor.inventory[5]])!.ToString() == "ChannelShot",
            "Vortex Beater recognized as ChannelShot on dedicated server");
        actor.inventory[6] = new Item(ItemID.Megashark);
        Check((int)weaponSlotMethod.Invoke(null, [actor, farDummy, false])! == 5,
            "free weapon ranking prefers Vortex Beater over Megashark");
        actor.inventory[6] = new Item();
        Order($"用 #{ItemID.VortexBeater} 攻击蓝史莱姆");
        bool sawVortexHeld = false, sawVortexBullet = false, sawVortexRocket = false;
        int vortexAmmoBefore = actor.inventory[54].stack;
        for (int tick = 0; tick < 120; tick++)
        {
            Step();
            Call(actor, "ItemCheck_Inner");
            if (farDummy.immune[actor.whoAmI] > 0) farDummy.immune[actor.whoAmI]--;
            foreach (var p in Terraria.Main.projectile)
            {
                if (!p.active || p.owner != actor.whoAmI) continue;
                if (p.type == ProjectileID.VortexBeater && findShot.Invoke(null, [p]) != null) sawVortexHeld = true;
                if (p.type == ProjectileID.ChlorophyteBullet && findShot.Invoke(null, [p]) != null && p.velocity.X > 0) sawVortexBullet = true;
                if (p.type == ProjectileID.VortexBeaterRocket && findShot.Invoke(null, [p]) != null) sawVortexRocket = true;
                p.Update(p.whoAmI);
            }
        }
        Check(sawVortexHeld && sawVortexBullet && sawVortexRocket && actor.inventory[54].stack < vortexAmmoBefore && farDummy.life < 50000 && actor.channel,
            $"Vortex Beater channels AI_075 on dedicated server and fires attributed bullets + homing rockets (held={sawVortexHeld}, bullet={sawVortexBullet}, rocket={sawVortexRocket}, ammo={vortexAmmoBefore}->{actor.inventory[54].stack}, life={farDummy.life}, ch={actor.channel})");
        Order("停止");
        Check(!actor.channel && !actor.controlUseItem &&
            !Terraria.Main.projectile.Any(p => p.active && p.owner == actor.whoAmI && p.type == ProjectileID.VortexBeater),
            "stopping Vortex Beater releases channel and retires held AI_075 launcher immediately");
        foreach (var p in Terraria.Main.projectile) p.active = false;

        SetupOrdinaryShot(ItemID.Phantasm, 140);
        farDummy.type = farDummy.netID = NPCID.BlueSlime;
        farDummy.damage = farDummy.defDamage = 7;
        farDummy.life = farDummy.lifeMax = 50000;
        ContentSamples.ItemsByType.TryAdd(ItemID.Phantasm, new Item(ItemID.Phantasm));
        ContentSamples.ItemsByType.TryAdd(ItemID.IchorArrow, new Item(ItemID.IchorArrow));
        actor.inventory[54] = new Item(ItemID.IchorArrow, 40);
        Check(weaponFormMethod.Invoke(null, [actor.inventory[5]])!.ToString() == "ChannelShot",
            "Phantasm recognized as ChannelShot on dedicated server");
        actor.inventory[6] = new Item(ItemID.ChlorophyteShotbow);
        Check((int)weaponSlotMethod.Invoke(null, [actor, farDummy, false])! == 5,
            "free weapon ranking prefers Phantasm over Chlorophyte Shotbow");
        actor.inventory[6] = new Item();
        Order($"用 #{ItemID.Phantasm} 攻击蓝史莱姆");
        bool sawPhantasmHeld = false, sawPhantasmVolley = false, sawPhantasmGhost = false;
        int phantasmAmmoBefore = actor.inventory[54].stack;
        for (int tick = 0; tick < 240; tick++)
        {
            Step();
            Call(actor, "ItemCheck_Inner");
            if (farDummy.immune[actor.whoAmI] > 0) farDummy.immune[actor.whoAmI]--;
            foreach (var p in Terraria.Main.projectile)
            {
                if (!p.active || p.owner != actor.whoAmI) continue;
                if (p.type == ProjectileID.Phantasm && findShot.Invoke(null, [p]) != null) sawPhantasmHeld = true;
                if (p.type == ProjectileID.IchorArrow && findShot.Invoke(null, [p]) != null && p.velocity.X > 0) sawPhantasmVolley = true;
                if (p.type == ProjectileID.PhantasmArrow && findShot.Invoke(null, [p]) != null) sawPhantasmGhost = true;
                p.Update(p.whoAmI);
            }
        }
        Check(sawPhantasmHeld && sawPhantasmVolley && sawPhantasmGhost && actor.inventory[54].stack < phantasmAmmoBefore && farDummy.life < 50000 && actor.phantasmTime > 0,
            $"Phantasm channels AI_075 on dedicated server and fires attributed arrow volleys + ghost arrows (held={sawPhantasmHeld}, volley={sawPhantasmVolley}, ghost={sawPhantasmGhost}, ammo={phantasmAmmoBefore}->{actor.inventory[54].stack}, life={farDummy.life}, phantasmTime={actor.phantasmTime})");
        actor.inventory[54].TurnToAir();
        Step();
        Check(!actor.channel && !actor.controlUseItem,
            "ammo depletion cleanly releases Phantasm channel");
        Order("停止");
        foreach (var p in Terraria.Main.projectile) p.active = false;
    }
}
