using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ModLoader;

namespace TerrariaPlayerAgent.Common;

public sealed class LiveBossKillProbe : GlobalNPC
{
    public override void OnHitByProjectile(NPC npc, Projectile projectile, NPC.HitInfo hit, int damageDone)
    {
        if (projectile.type == ProjectileID.FallingStar) LiveTest.NoteFallingStar(npc, damageDone);
    }

    public override void OnKill(NPC npc)
    {
        LiveTest.NoteBossKill(npc);
        LiveTest.NoteMoonKill(npc);
    }
}

public sealed partial class LiveTest
{
    private bool killedPrimary, killedSecondary, frostArrowHit;
    private int tickStar, tickSecondStar;

    internal static void NoteBossKill(NPC npc)
    {
        if (current is not { phase: "execution" } run || !run.FullKillBoss) return;
        object spawn = npc.GetGlobalNPC<CombatHitProbe>().SpawnIdentity;
        if (run.Id == "boss-eow")
        {
            if (npc.boss && LocalCombat.IsWormBoss(npc.type) && run.eowSeen.Contains(spawn))
                run.killedPrimary = true;
        }
        else if (ReferenceEquals(npc, run.enemy) && ReferenceEquals(run.identity, spawn))
            run.killedPrimary = true;
        else if (ReferenceEquals(npc, run.secondBoss) && ReferenceEquals(run.secondIdentity, spawn))
            run.killedSecondary = true;
    }

    private int bossHits, bodyDamage, handDamage, dotDamage, envDamage, starDamage, injuries, projInjuries, lostLife, closeTicks, observedTicks;
    private int zeroInputTicks, jumpLockTicks, bossShots, controllerDeaths, firingTicks, missedHealTicks, missedHealCtrlDeadTicks;
    private int prevEnemyLife, prevSecondLife, tickAiBodyDmg, tickAiSecondDmg;
    private bool controllerWasDead, sawAutoBuff, eowSegmentsSpawned;
    private int eowTotalMaxLife;
    private readonly HashSet<object> eowSeen = [];
    private float rangeSum;
    private bool PrimeArena => Id is "boss-prime" or "boss-prime-post" or "boss-prime-long";
    private bool PreHmFullBoss => Id is "boss-king-slime" or "boss-eye-long" or "boss-eow" or "boss-boc" or "boss-bee" or "boss-skull-long" or "boss-wof";
    private static string? NpcName(int type) => ResolveNpcName(type);

    private static string? ProjName(int type) => ResolveProjName(type);

    private object? arenaBounds;

    private static bool IsLateBossId(string id) =>
        id is "boss-golem" or "boss-duke-long" or "boss-empress" or "boss-cultist" or "boss-moon-lord";

    private static bool IsPillarId(string id) =>
        id is "boss-pillar-vortex" or "boss-pillar-stardust" or "boss-pillar-nebula" or "boss-pillar-solar";

    private static int PillarNpcType(string id) => id switch
    {
        "boss-pillar-vortex" => NPCID.LunarTowerVortex,
        "boss-pillar-stardust" => NPCID.LunarTowerStardust,
        "boss-pillar-nebula" => NPCID.LunarTowerNebula,
        "boss-pillar-solar" => NPCID.LunarTowerSolar,
        _ => 0
    };

    private static int PillarShield(int towerType) => towerType switch
    {
        NPCID.LunarTowerSolar => NPC.ShieldStrengthTowerSolar,
        NPCID.LunarTowerVortex => NPC.ShieldStrengthTowerVortex,
        NPCID.LunarTowerNebula => NPC.ShieldStrengthTowerNebula,
        NPCID.LunarTowerStardust => NPC.ShieldStrengthTowerStardust,
        _ => 0
    };

    private bool ResolvePillarAnchor()
    {
        int type = PillarNpcType(Id);
        NPC? tower = Main.npc.FirstOrDefault(n => n != null && n.active && n.type == type);
        if (tower == null) return false;
        pillarX = Math.Clamp((int)(tower.Center.X / 16f), 230, Main.maxTilesX - 230);
        pillarY = Math.Clamp((int)(tower.Center.Y / 16f) + 14, 90, Main.maxTilesY - 90);
        return true;
    }

    private static bool WorldProgressCompatible(string id, out string? reason)
    {
        reason = null;
        if (id == "boss-destroyer")
        {
            if (!Main.masterMode || !Main.hardMode || WorldGen.crimson || NPC.downedMechBossAny)
            {
                reason = "requires Master Corruption Hardmode before the first mechanical boss";
                return false;
            }
            return true;
        }
        if (IsPillarId(id))
        {
            bool pillarOk = Main.masterMode && Main.hardMode && NPC.downedPlantBoss && NPC.downedGolemBoss &&
                NPC.downedAncientCultist && NPC.LunarApocalypseIsUp && id switch
                {
                    "boss-pillar-vortex" => NPC.TowerActiveVortex && !NPC.downedTowerVortex,
                    "boss-pillar-stardust" => NPC.TowerActiveStardust && !NPC.downedTowerStardust,
                    "boss-pillar-nebula" => NPC.TowerActiveNebula && !NPC.downedTowerNebula,
                    "boss-pillar-solar" => NPC.TowerActiveSolar && !NPC.downedTowerSolar,
                    _ => false
                };
            if (!pillarOk) reason = "World progress incompatible with active Celestial Pillar challenge, see progress";
            return pillarOk;
        }
        if (!IsLateBossId(id)) return true;
        bool ok = Main.masterMode && Main.hardMode && NPC.downedPlantBoss && id switch
        {
            "boss-golem" => !NPC.downedGolemBoss,
            "boss-duke-long" => NPC.downedGolemBoss && !NPC.downedFishron,
            "boss-empress" => NPC.downedGolemBoss && !NPC.downedEmpressOfLight,
            "boss-cultist" => NPC.downedGolemBoss && !NPC.downedAncientCultist,
            "boss-moon-lord" => NPC.downedGolemBoss && NPC.downedAncientCultist && !NPC.downedMoonlord &&
                NPC.downedTowerSolar && NPC.downedTowerVortex && NPC.downedTowerNebula && NPC.downedTowerStardust,
            _ => false
        };
        if (!ok) reason = "World progress incompatible with first challenge, see progress";
        return ok;
    }

    private bool LateBoss => IsLateBossId(Id);
    private bool PillarBoss => IsPillarId(Id);
    // Snowball progression: Post-Duke unlocks Unreal Tsunami + Holy Arrows on pre-Vortex Pillars,
    // and Post-Vortex unlocks Unreal Phantasm (Stardust) and Unreal Vortex Beater (Nebula / Solar / Moon Lord).
    private static bool IsPillarBowKit(string id) => IsPillarId(id) && (id == "boss-pillar-stardust"
        ? NPC.downedTowerVortex
        : !NPC.downedTowerVortex && NPC.downedFishron);
    private bool PillarBowKit => IsPillarBowKit(Id);
    private static bool IsCrimsonKit(string id) =>
        IsLateBossId(id) || IsPillarId(id) || id == "boss-plantera" ? WorldGen.crimson : id is "boss-boc" or "boss-bee" or "boss-skull-long" or "boss-duke";
    private bool CrimsonKit => IsCrimsonKit(Id);

    private object ProgressSnapshot() => new
    {
        Main.hardMode, WorldGen.crimson, Main.GameMode, NPC.downedMechBossAny, NPC.downedPlantBoss,
        NPC.downedGolemBoss, NPC.downedFishron, NPC.downedEmpressOfLight, NPC.downedAncientCultist,
        NPC.downedMoonlord, NPC.downedTowerSolar, NPC.downedTowerVortex, NPC.downedTowerNebula, NPC.downedTowerStardust,
        NPC.TowerActiveSolar, NPC.TowerActiveVortex, NPC.TowerActiveNebula, NPC.TowerActiveStardust, NPC.LunarApocalypseIsUp
    };

    private bool LateBossReady()
    {
        Log("progress", ProgressSnapshot());
        return WorldProgressCompatible(Id, out _);
    }

    private bool HardmodeFullBoss => LateBoss || PillarBoss || Id is "boss-prime-long" or "boss-twins-dual" or "boss-destroyer" or "boss-plantera";
    private bool FullKillBoss => PreHmFullBoss || HardmodeFullBoss;
    private bool FullArena => PrimeArena || PreHmFullBoss || HardmodeFullBoss || Id is "boss-laser" or "boss-flame";
    private bool ExtendedBoss => Id is "boss-twins-dual" or "boss-destroyer" or "boss-plantera";
    private NPC? secondBoss;
    private object? secondIdentity;
    private int secondInitialLife, secondDamage, secondDotDamage, secondEnvDamage, secondStarDamage;
    private bool spazFocusedFirst, sawProbes;
    private int damageAtExit, spinExit;
    private static readonly int[] ArenaSupplies = [ItemID.IronskinPotion, ItemID.RegenerationPotion,
        ItemID.SwiftnessPotion, ItemID.EndurancePotion, ItemID.PumpkinPie];
    private static readonly int[] ArcheryArenaSupplies = [ItemID.IronskinPotion, ItemID.RegenerationPotion,
        ItemID.SwiftnessPotion, ItemID.EndurancePotion, ItemID.WrathPotion, ItemID.ArcheryPotion, ItemID.SeafoodDinner];
    private static readonly int[] HardmodeSupplies = [ItemID.IronskinPotion, ItemID.RegenerationPotion,
        ItemID.SwiftnessPotion, ItemID.EndurancePotion, ItemID.LifeforcePotion, ItemID.WrathPotion,
        ItemID.HeartreachPotion, ItemID.SeafoodDinner];
    private static readonly int[] HardmodeArcherySupplies = [ItemID.IronskinPotion, ItemID.RegenerationPotion,
        ItemID.SwiftnessPotion, ItemID.EndurancePotion, ItemID.LifeforcePotion, ItemID.WrathPotion,
        ItemID.HeartreachPotion, ItemID.ArcheryPotion, ItemID.SeafoodDinner];
    private static readonly int[] PreHmBagSupplies = [ItemID.IronskinPotion, ItemID.RegenerationPotion,
        ItemID.SwiftnessPotion, ItemID.ArcheryPotion, ItemID.PumpkinPie];

    private bool PrimaryKillAttributed(int direct, int dot, int unknown, int star, int hp)
    {
        var rule = Case.contract ?? throw new InvalidOperationException("Missing kill contract");
        int effective = hp - star;
        return effective > 0 && direct > 0 && rule.minPrimaryDamageRatio > 0 &&
            direct + dot + unknown >= effective &&
            direct + dot >= Math.Ceiling(effective * rule.minPrimaryDamageRatio) &&
            unknown <= Math.Max(rule.envDamageFloor, (int)(hp * rule.maxEnvDamageRatio));
    }

    // Only native falling-star hits may reduce effective HP. Other unexplained
    // losses count against the external damage allowance, including worm splits.
    internal static void NoteFallingStar(NPC npc, int damage)
    {
        if (current is not { phase: "execution" } run || !run.FullKillBoss || damage <= 0) return;
        object spawn = npc.GetGlobalNPC<CombatHitProbe>().SpawnIdentity;
        if (run.Id != "boss-eow" && ReferenceEquals(npc, run.enemy) && ReferenceEquals(spawn, run.identity))
            run.tickStar += damage;
        else if (ReferenceEquals(npc, run.secondBoss) && ReferenceEquals(spawn, run.secondIdentity))
            run.tickSecondStar += damage;
        else return;
        run.Log("falling-star", new { secondary = ReferenceEquals(npc, run.secondBoss), damage });
    }

    private static void AccountLoss(NPC npc, int loss, int falling, bool frostArrow, ref int star, ref int dot, ref int unknown)
    {
        if (loss <= 0) return;
        int confirmed = Math.Min(loss, falling);
        star += confirmed;
        loss -= confirmed;
        // Frostburn is inferred, never a direct hit. Only credit small ticks
        // while the debuff from an observed AI frost arrow is active.
        int inferred = frostArrow && npc.onFrostBurn && loss <= 1 ? loss : 0;
        dot += inferred;
        unknown += loss - inferred;
    }

    private static bool IsOnAsphaltTile(Player p)
    {
        if (!LocalTerrain.Grounded(p)) return false;
        int tx = (int)(p.Center.X / 16f);
        int ty = (int)((p.Bottom.Y + 2f) / 16f);
        return WorldGen.InWorld(tx, ty, 2) && Main.tile[tx, ty].HasUnactuatedTile && Main.tile[tx, ty].TileType == TileID.Asphalt;
    }

    private string BossPhaseTag()
    {
        if (secondBoss != null && (enemy is not { active: true } || enemy.life <= 0))
            return secondBoss.ai[0] >= 3f ? "t2-p2" : "t2-p1";
        if (Id == "boss-twins-dual" && enemy is { active: true } sp && sp.ai[0] >= 3f) return "p2";
        if (enemy is { active: true } e)
        {
            if (e.type == NPCID.DukeFishron)
                return e.ai[0] >= 10f ? "p3" : e.ai[0] >= 5f ? "p2" : "p1";
            if (e.type == NPCID.Golem)
                return !e.dontTakeDamage || Main.npc.Any(n => n.active && n.type == NPCID.GolemHeadFree) ? "p2" : "p1";
            if (e.type is NPCID.HallowBoss or NPCID.CultistBoss)
                return e.life * 2 <= e.lifeMax ? "p2" : "p1";
            if (e.type == NPCID.MoonLordCore)
                return e.dontTakeDamage ? "eyes" : "core";
            if (LocalCombat.IsLunarPillar(e.type))
                return e.dontTakeDamage ? "shield" : "exposed";
        }
        return changedPhase ? "p2" : "p1";
    }

    private int? BossProgressTag()
    {
        if (enemy is not { active: true } e) return null;
        if (LocalCombat.IsLunarPillar(e.type)) return PillarShield(e.type);
        if (e.type == NPCID.MoonLordCore && e.dontTakeDamage)
            return Main.npc.Count(n => n != null && n.active && n.life > 0 && n.type is NPCID.MoonLordHead or NPCID.MoonLordHand);
        return null;
    }

    private void ApplySupplies(Player p, int[] supplies)
    {
        foreach (int type in supplies)
        {
            // Use the native fish of the same evil as the bow, boss drops and ammo.
            bool crimson = CrimsonKit;
            var item = new Item(crimson && type == ItemID.WrathPotion ? ItemID.RagePotion : type);
            p.AddBuff(item.buffType, item.buffTime);
        }
    }

    private static void PlaceArenaStations(int centerX, int platformY, int spanX, bool enclosedCavern, bool asphaltFloor = false, int roof = 42)
    {
        // Place standard vanilla arena station buffs (Campfire + Heart Lantern + Bast Statue) completely outside
        // the flight corridor: pass-through Campfire & Bast Statue sit directly on the floor/platform, and Heart Lantern
        // hangs from the existing cavern ceiling or high above the open-sky flight ceiling (Y-42, well inside ±62 buff scan).
        int[] offsets = spanX >= 200 ? [-180, -90, 0, 90, 180] : spanX >= 100 ? [-90, -45, 0, 45, 90] : spanX >= 55 ? [-45, 0, 45] : [-25, 25];
        int floorY = enclosedCavern || asphaltFloor ? platformY : platformY + 10;
        int lanternRoofY = platformY - roof;
        foreach (int dx in offsets)
        {
            int sx = centerX + dx;
            if (!enclosedCavern)
                Main.tile[sx, lanternRoofY].ResetToType(TileID.WoodBlock);
            WorldGen.PlaceObject(sx - 2, floorY - 1, TileID.Campfire, mute: true);
            WorldGen.PlaceObject(sx + 2, floorY - 1, TileID.CatBast, mute: true);
            WorldGen.PlaceObject(sx, lanternRoofY + 1, TileID.HangingLanterns, mute: true, style: 9);
        }
    }

    private void PrepareArena(Player p, bool applyBuffs = true, int[]? supplies = null)
    {
        // Standard Master skybridge arena (440-tile Asphalt skybridge for Post-1-Mech Twins/Prime,
        // 220-tile platform arena for other full-kill bosses, 150 tiles for short checks).
        bool asphaltFloor = Id is "boss-twins-dual" or "boss-prime-long";
        bool solarFloor = Id == "boss-pillar-solar";
        bool wideSkybridge = Id is "boss-empress" or "boss-moon-lord" || PillarBoss;
        int spanX = asphaltFloor || wideSkybridge ? 220 : FullArena ? 110 : 75;
        // Leave the natural surface below the elevated Destroyer platforms.
        // A solid layer directly underneath gives worms another takeoff surface.
        int bottomY = Y + 28;
        int skyRoof = PillarBoss ? 72 : Id == "boss-moon-lord" ? 64 : Id is "boss-destroyer" or "boss-duke-long" ? 54 : 44;
        for (int x = X - spanX; x <= X + spanX; x++)
        for (int y = Y - skyRoof; y < bottomY; y++)
        {
            var tile = Main.tile[x, y];
            tile.ClearEverything();
            if (solarFloor)
            {
                if (y == Y) tile.ResetToType(TileID.WoodBlock);
                else if (y > Y) tile.ResetToType(TileID.Stone);
            }
            else if (PillarBoss)
            {
                if (y == Y || y == Y - 10 || y == Y + 10) tile.ResetToType(TileID.Platforms);
                else if (y == Y + 18) tile.ResetToType(TileID.WoodBlock);
                else if (y > Y + 18) tile.ResetToType(TileID.Stone);
            }
            else if (asphaltFloor && y == Y) tile.ResetToType(TileID.Asphalt);
            else if (asphaltFloor && (y == Y - 10 || y == Y - 20)) tile.ResetToType(TileID.Platforms);
            else if (!asphaltFloor && (y == Y || y == Y - 10 || y == Y + 10)) tile.ResetToType(TileID.Platforms);
        }
        // Long event fixtures finish their solid fighting surface after this terrain pass.
        if (!FullNight)
            PlaceArenaStations(X, Y, spanX, enclosedCavern: false, asphaltFloor: asphaltFloor || solarFloor, roof: skyRoof - 2);
        // Place passive test observer in a vanilla stone shelter below open-sky/surface full-kill arenas
        // (skipping boss-destroyer which deliberately leaves natural air beneath platforms for worm physics).
        if (!FullNight && (PillarBoss || Id is "boss-empress" or "boss-cultist" or "boss-moon-lord" or "boss-duke-long" or "boss-prime-long" or "boss-twins-dual"))
            PrepareEventPost(offsetY: solarFloor ? 4 : 20);
        arenaBounds = new
        {
            kind = solarFloor ? "solar-ground" : asphaltFloor ? "asphalt" : "sky",
            originX = X,
            originY = Y,
            leftX = X - spanX,
            rightX = X + spanX,
            topY = Y - skyRoof,
            bottomY = bottomY - 1,
            enclosed = false,
            platforms = solarFloor ? new[] { Y } : asphaltFloor ? new[] { Y - 20, Y - 10, Y } : new[] { Y - 10, Y, Y + 10 }
        };
        if (applyBuffs) ApplySupplies(p, supplies ?? ArenaSupplies);
        NativeFishing.RefreshServerBiomes(p);
    }

    private void PrepareBiomeArena(Player p, ushort borderTile, int[]? supplies = null)
    {
        // Underground biome cavern (wider 124-tile cavern + deeper ThornBall pit for Plantera) surrounded by thick biome blocks.
        int halfOuter = Id == "boss-plantera" ? 68 : 56;
        int halfInner = Id == "boss-plantera" ? 62 : 50;
        int roof = Id == "boss-plantera" ? 56 : Id == "boss-golem" ? 44 : 20;
        int pitBottom = Id == "boss-plantera" ? 32 : 27;
        int floorBorder = Id == "boss-plantera" ? 26 : 19;
        for (int x = X - halfOuter; x <= X + halfOuter; x++)
        for (int y = Y - roof - 7; y <= Y + pitBottom; y++)
        {
            var tile = Main.tile[x, y];
            tile.ClearEverything();
            bool border = x <= X - halfInner || x >= X + halfInner || y <= Y - roof || y >= Y + floorBorder;
            if (border)
                tile.ResetToType(borderTile);
            else
            {
                if (Id == "boss-golem") tile.WallType = WallID.Wood;
                if (y == Y || y == Y - 10 || y == Y + 10 ||
                    Id == "boss-plantera" && (y == Y - 44 || y == Y - 33 || y == Y - 22))
                    tile.ResetToType(TileID.Platforms);
            }
        }
        PlaceArenaStations(X, Y, halfInner, enclosedCavern: true, roof: roof);
        arenaBounds = new
        {
            kind = "cavern",
            originX = X,
            originY = Y,
            leftX = X - halfInner,
            rightX = X + halfInner,
            topY = Y - roof,
            bottomY = Y + floorBorder,
            enclosed = true,
            platforms = Id == "boss-plantera"
                ? new[] { Y - 44, Y - 33, Y - 22, Y - 10, Y, Y + 10 }
                : new[] { Y - 10, Y, Y + 10 }
        };
        ApplySupplies(p, supplies ?? ArenaSupplies);
        NativeFishing.RefreshServerBiomes(p);
    }

    private void PrepareWofBridge(Player p, int[]? supplies = null)
    {
        // Long Underworld ash bridge (+2800 tiles right from X=500) with open 22-tile vertical corridor
        // and a dodge platform row at Y-10 so WoF Eyes track cleanly inside line of sight.
        int left = Math.Max(48, X - 80);
        int right = Math.Min(Main.maxTilesX - 48, X + 2800);
        for (int x = left; x <= right; x++)
        for (int y = Y - 26; y <= Y + 4; y++)
        {
            var tile = Main.tile[x, y];
            tile.ClearEverything();
            if (y >= Y || y <= Y - 23) tile.ResetToType(TileID.Ash);
            else if (y == Y - 10) tile.ResetToType(TileID.Platforms);
        }
        for (int sx = left + 40; sx <= right - 40; sx += 110)
        {
            WorldGen.PlaceObject(sx - 2, Y - 1, TileID.Campfire, mute: true);
            WorldGen.PlaceObject(sx + 2, Y - 1, TileID.CatBast, mute: true);
            WorldGen.PlaceObject(sx, Y - 22, TileID.HangingLanterns, mute: true, style: 9);
        }
        arenaBounds = new
        {
            kind = "bridge",
            originX = X,
            originY = Y,
            leftX = left,
            rightX = right,
            topY = Y - 23,
            bottomY = Y,
            enclosed = false,
            platforms = new[] { Y - 10, Y }
        };
        ApplySupplies(p, supplies ?? ArenaSupplies);
        NativeFishing.RefreshServerBiomes(p);
    }

    private bool changedPhase, sawRush, sawHands;
    private double oldTime;
    private bool oldDay;

    private static Item Gear(int type, int prefix = 0)
    {
        var item = new Item(type);
        if (prefix > 0) item.Prefix(prefix);
        return item;
    }

    private static void EquipPreHmAccessories(Player p, int a3, int a4, int a5, int a6, int a7, int a9, int prefix = 0)
    {
        p.extraAccessory = false;
        p.armor[3] = Gear(a3, prefix);
        p.armor[4] = Gear(a4, prefix);
        p.armor[5] = Gear(a5, prefix);
        p.armor[6] = Gear(a6, prefix);
        p.armor[7] = Gear(a7, prefix);
        p.armor[9] = Gear(a9, prefix); // Master Mode 6th accessory slot
    }

    private static void EquipHardmodeAccessories(Player p, int a3, int a4, int a5, int a6, int a7, int a8, int a9, int prefix = PrefixID.Warding)
    {
        p.extraAccessory = true; // Expert/Master Demon Heart slot 8
        p.armor[3] = Gear(a3, prefix);
        p.armor[4] = Gear(a4, prefix);
        p.armor[5] = Gear(a5, prefix);
        p.armor[6] = Gear(a6, prefix);
        p.armor[7] = Gear(a7, prefix);
        p.armor[8] = Gear(a8, prefix);
        p.armor[9] = Gear(a9, prefix); // Master Mode 7th accessory slot
    }

    private void PrepareBoss(Player p)
    {
        BossKitSpec spec = ResolveBossSpec(Id);
        killedPrimary = killedSecondary = frostArrowHit = false;
        tickStar = tickSecondStar = 0;
        oldTime = Main.time;
        oldDay = Main.dayTime;
        Main.dayTime = spec.DayTime;
        Main.time = Main.dayTime ? 18000 : 1200;
        bossHits = bodyDamage = handDamage = dotDamage = envDamage = starDamage = injuries = projInjuries = lostLife = closeTicks = observedTicks = 0;
        zeroInputTicks = jumpLockTicks = bossShots = controllerDeaths = firingTicks = missedHealTicks = missedHealCtrlDeadTicks = 0;
        prevEnemyLife = prevSecondLife = tickAiBodyDmg = tickAiSecondDmg = 0;
        controllerWasDead = sawAutoBuff = eowSegmentsSpawned = false;
        eowTotalMaxLife = 0;
        eowSeen.Clear();
        secondBoss = null; secondIdentity = null; secondInitialLife = secondDamage = secondDotDamage = secondEnvDamage = secondStarDamage = 0;
        spazFocusedFirst = sawProbes = false;
        rangeSum = 0;
        changedPhase = sawRush = sawHands = false;
        spinExit = damageAtExit = 0;

        p.ConsumedLifeCrystals = Math.Min(15, Math.Max(0, (spec.Life - 100) / 20));
        p.ConsumedLifeFruit = spec.Life > 400 ? Math.Min(20, (spec.Life - 400) / 5) : 0;
        p.statLife = p.statLifeMax = p.statLifeMax2 = spec.Life;
        p.extraAccessory = spec.Hardmode;

        for (int i = 0; i < 3; i++) p.armor[i] = new Item(spec.Armor[i]);
        int accPrefix = spec.Reforged ? PrefixID.Warding : 0;
        for (int i = 0; i < 7; i++)
            p.armor[3 + i] = spec.Accessories[i] > 0 ? Gear(spec.Accessories[i], accPrefix) : new Item();

        p.inventory[0] = Gear(spec.Weapon, spec.WeaponPrefix);
        if (spec.Secondary > 0) p.inventory[1] = new Item(spec.Secondary);
        p.inventory[2] = new Item(spec.HealingPotion, spec.HealingCount);
        for (int i = 0; i < spec.BagSupplies.Length; i++) p.inventory[3 + i] = new Item(spec.BagSupplies[i], 2);
        for (int i = 0; i < spec.AmmoStacks; i++) p.inventory[54 + i] = new Item(spec.Ammo, spec.AmmoStackSize);
        if (spec.ExtraAmmoSlot56 > 0) p.inventory[56] = new Item(spec.ExtraAmmoSlot56, spec.AmmoStackSize);

        switch (spec.Arena)
        {
            case ArenaStyle.Cavern:
                PrepareBiomeArena(p, spec.BiomeBorderTile, spec.PreAppliedSupplies);
                break;
            case ArenaStyle.WofBridge:
                PrepareWofBridge(p, spec.PreAppliedSupplies);
                break;
            default:
                PrepareArena(p, applyBuffs: spec.PreAppliedSupplies.Length > 0, supplies: spec.PreAppliedSupplies);
                break;
        }
    }

    private bool SpawnBoss(Player p)
    {
        if (Id is "boss-plantera" or "boss-golem" or "boss-eow" or "boss-boc" or "boss-bee" or "boss-wof")
            NativeFishing.RefreshServerBiomes(p);
        if (p.statLifeMax2 > p.statLife) p.statLife = p.statLifeMax2;
        string? invalid = CheckBossFixture(p);
        Log("arena", new
        {
            invalid, p.statLifeMax, floor = Main.tile[X, Y].TileType,
            bounds = arenaBounds,
            bag = p.inventory.Select((i, slot) => new { slot, i.type, i.stack, i.prefix }).Where(i => i.stack > 0).ToArray(),
            gear = p.armor.Take(10).Select(i => i.type).ToArray(),
            prefixes = p.armor.Take(10).Select(i => i.prefix).ToArray(),
            accCount = p.armor.Skip(3).Take(7).Count(i => !i.IsAir),
            p.extraAccessory,
            p.statDefense,
            p.wingsLogic,
            p.noKnockback,
            p.ZoneCorrupt,
            p.ZoneCrimson,
            p.ZoneJungle,
            p.ZoneUnderworldHeight,
            buffs = p.buffType.Where(i => i > 0).ToArray()
        });

        if (invalid != null) { Finish("BLOCKED", $"Fixture invalid: {invalid}"); return false; }
        if (p.extraAccessory && (!p.noKnockback || p.wingsLogic == 0 || (Id is "boss-plantera" or "boss-golem") && !p.ZoneJungle))
        { Finish("BLOCKED", "Missing native hardmode arena preparation"); return false; }
        if (PreHmFullBoss)
        {
            if (Id == "boss-eow" && !p.ZoneCorrupt || Id == "boss-boc" && !p.ZoneCrimson ||
                Id == "boss-bee" && !p.ZoneJungle || Id == "boss-wof" && !p.ZoneUnderworldHeight)
            { Finish("BLOCKED", $"Missing native biome for {Id}"); return false; }
        }

        if (PillarBoss)
        {
            int towerType = PillarNpcType(Id);
            NPC? tower = Main.npc.FirstOrDefault(n => n != null && n.active && n.type == towerType);
            if (tower == null) { Finish("BLOCKED", $"Native pillar #{towerType} not active"); return false; }
            enemy = tower;
            identity = enemy.GetGlobalNPC<CombatHitProbe>().SpawnIdentity;
            initialLife = enemy.life;
            prevEnemyLife = initialLife;
            Log("boss-start", new { slot = enemy.whoAmI, enemy.type, initialLife, enemy.lifeMax, shield = PillarShield(towerType), Main.GameMode, Main.expertMode, Main.masterMode });
            return true;
        }

        if (Id == "boss-wof")
        {
            if (NPC.AnyNPCs(NPCID.WallofFlesh))
            { Finish("BLOCKED", "Wall of Flesh already present"); return false; }
            NPC.SpawnWOF(p.Center);
            // Terraria NPC.SpawnWOF spawns NPCID.WallofFlesh immediately, while Main.wofNPCIndex is assigned on its first AI tick.
            NPC? wof = Main.npc.FirstOrDefault(n => n != null && n.active && n.type == NPCID.WallofFlesh);
            if (wof == null)
            { Finish("BLOCKED", "Wall of Flesh spawn failed"); return false; }
            enemy = wof;
            identity = enemy.GetGlobalNPC<CombatHitProbe>().SpawnIdentity;
            initialLife = enemy.life;
            prevEnemyLife = initialLife;
            Log("boss-start", new { slot = enemy.whoAmI, enemy.type, initialLife, wofX = enemy.Center.X, playerX = p.Center.X, Main.GameMode, Main.expertMode, Main.masterMode });
            return true;
        }

        bool eyeShort = Id == "boss-eye";
        BossKitSpec spec = ResolveBossSpec(Id);
        int type = spec.NpcType;
        if (NPC.AnyNPCs(type)) { Finish("BLOCKED", "Boss already present"); return false; }
        int spawnDx = spec.SpawnDx;
        int spawnDy = spec.SpawnDy;
        int slot = NPC.NewNPC(new EntitySource_Misc("LiveTest"), (int)p.Center.X + spawnDx,
            (int)p.Center.Y + spawnDy, type, Target: p.whoAmI);
        if (slot >= Main.maxNPCs || Main.npc[slot].type != type)
        { Finish("BLOCKED", "Boss unavailable"); return false; }
        enemy = Main.npc[slot];
        identity = enemy.GetGlobalNPC<CombatHitProbe>().SpawnIdentity;
        if (Id == "boss-eow")
        {
            eowSeen.Add(identity);
            eowTotalMaxLife = enemy.lifeMax;
        }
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
        // Seed only the starting condition for short-phase observation cases. Full-kill cases start 100% full HP.
        if (eyeShort || Id == "boss-duke") enemy.life = enemy.lifeMax * 45 / 100;
        else if (Id is "boss-laser" or "boss-flame") enemy.life = enemy.lifeMax / 3;
        else if (Id == "boss-skull") enemy.ai[2] = 720;
        initialLife = enemy.life;
        prevEnemyLife = initialLife;
        prevSecondLife = secondInitialLife;
        Log("boss-start", new { slot, enemy.type, initialLife, enemy.lifeMax, secondSlot = secondBoss?.whoAmI, secondInitialLife, Main.GameMode, Main.expertMode, Main.masterMode });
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
            int projType = e.TryGetProperty("projectile", out var projEl) ? projEl.GetInt32() : 0;
            int npcSlot = e.TryGetProperty("npc", out var npcEl) ? npcEl.GetInt32() : -1;
            int npcType = e.TryGetProperty("npcType", out var npcTypeEl) ? npcTypeEl.GetInt32()
                : npcSlot >= 0 && npcSlot < Main.maxNPCs ? Main.npc[npcSlot].type : -1;
            injuries++;
            if (projType > 0) projInjuries++;
            lostLife += dmg;
            NoteEntityIds(npcType: npcType, projType: projType);
            int[] debuffs = ActiveDebuffs(p);
            Log("boss-hurt", new
            {
                age,
                damage = dmg,
                life = p.statLife,
                potionCd = p.potionDelay,
                potions = HealingPotionCount(p),
                ctrlDead = Controller.dead,
                debuffs,
                npc = npcSlot,
                npcType,
                npcName = NpcName(npcType),
                projectile = projType,
                projName = ProjName(projType),
                x = MathF.Round(p.Center.X / 16f, 1),
                y = MathF.Round(p.Bottom.Y / 16f, 1),
                vx = MathF.Round(p.velocity.X, 2),
                vy = MathF.Round(p.velocity.Y, 2),
                targetX = enemy.active ? MathF.Round(enemy.Center.X / 16f, 1) : (float?)null,
                targetY = enemy.active ? MathF.Round(enemy.Center.Y / 16f, 1) : (float?)null,
                hpPct = enemy.active && initialLife > 0 ? MathF.Round(100f * Math.Max(0, enemy.life) / initialLife, 1) : (float?)null,
                L = p.controlLeft,
                R = p.controlRight,
                J = p.controlJump,
                D = p.controlDown,
                wing = MathF.Round(p.wingTime, 1),
                wingMax = MathF.Round(p.wingTimeMax, 1),
                dashCd = p.dashDelay,
                asphalt = IsOnAsphaltTile(p),
                phase = BossPhaseTag(),
                progress = BossProgressTag(),
                range = enemy.active ? MathF.Round(p.Distance(enemy.Center), 1) : -1f,
                edgeDist = MathF.Round(Math.Abs(p.Center.X - X * 16f), 1)
            });
        }
        if (kind is not ("item-hit" or "projectile-hit") || e.GetProperty("attacker").GetInt32() != p.whoAmI ||
            kind == "projectile-hit" && e.GetProperty("projectileOwner").GetInt32() != p.whoAmI) return;
        int slot = e.GetProperty("npc").GetInt32(), dealt = e.GetProperty("damage").GetInt32();
        NPC hitNpc = Main.npc[slot];
        if (Id == "boss-eow")
        {
            if (LocalCombat.IsWormBoss(hitNpc.type))
            {
                bodyDamage += dealt;
                tickAiBodyDmg += dealt;
                bossHits++;
            }
            else if (hitNpc.type == NPCID.VileSpitEaterOfWorlds)
            {
                handDamage += dealt;
                bossHits++;
            }
            return;
        }
        if (slot == enemy.whoAmI && ReferenceEquals(identity, enemy.GetGlobalNPC<CombatHitProbe>().SpawnIdentity) ||
            enemy.type is NPCID.TheDestroyer or NPCID.WallofFlesh && hitNpc.realLife == enemy.whoAmI)
        {
            if (kind == "projectile-hit" && e.GetProperty("projectile").GetInt32() == ProjectileID.FrostburnArrow)
                frostArrowHit = true;
            bodyDamage += dealt;
            tickAiBodyDmg += dealt;
            if (Id == "boss-twins-dual" && bodyDamage > 0 && secondDamage == 0) spazFocusedFirst = true;
        }
        else if (secondBoss != null && slot == secondBoss.whoAmI && ReferenceEquals(secondIdentity, secondBoss.GetGlobalNPC<CombatHitProbe>().SpawnIdentity))
        {
            secondDamage += dealt;
            tickAiSecondDmg += dealt;
        }
        else if (Hand(hitNpc) ||
            enemy.type == NPCID.Golem && hitNpc.type is NPCID.GolemHead or NPCID.GolemFistLeft or NPCID.GolemFistRight ||
            enemy.type == NPCID.DukeFishron && hitNpc.type is NPCID.DetonatingBubble or NPCID.Sharkron or NPCID.Sharkron2 ||
            enemy.type == NPCID.CultistBoss && hitNpc.type is NPCID.AncientLight or NPCID.AncientDoom or NPCID.AncientCultistSquidhead ||
            enemy.type == NPCID.MoonLordCore && hitNpc.type is NPCID.MoonLordHand or NPCID.MoonLordHead or NPCID.MoonLordLeechBlob ||
            LocalCombat.IsLunarPillar(enemy.type) && LocalCombat.IsPillarMinion(enemy.type, hitNpc.type) ||
            enemy.type == NPCID.TheDestroyer && hitNpc.type == NPCID.Probe ||
            enemy.type == NPCID.Plantera && hitNpc.type == NPCID.PlanterasTentacle ||
            enemy.type == NPCID.BrainofCthulhu && hitNpc.type == NPCID.Creeper ||
            enemy.type == NPCID.WallofFlesh && hitNpc.type is NPCID.TheHungry or NPCID.TheHungryII or NPCID.LeechHead or NPCID.LeechBody or NPCID.LeechTail ||
            enemy.type == NPCID.KingSlime && hitNpc.type is NPCID.SlimeSpiked or NPCID.BlueSlime ||
            enemy.type == NPCID.QueenBee && hitNpc.type is NPCID.Bee or NPCID.BeeSmall)
            handDamage += dealt;
        else return;
        bossHits++;
    }

    private int CountEowLife(out int activeSegments, out NPC? nearestSegment, Player p)
    {
        int total = 0;
        activeSegments = 0;
        nearestSegment = null;
        float bestDist = float.MaxValue;
        for (int i = 0; i < Main.maxNPCs; i++)
        {
            NPC n = Main.npc[i];
            if (!n.active || !LocalCombat.IsWormBoss(n.type)) continue;
            if (n.type == NPCID.EaterofWorldsBody) eowSegmentsSpawned = true;
            object segId = n.GetGlobalNPC<CombatHitProbe>().SpawnIdentity;
            if (eowSeen.Add(segId))
            {
                // Splits replace a body with a head/tail in an existing slot. Its HP
                // was already present in the previous frame, unlike initial spawn.
                if (age <= 15)
                {
                    eowTotalMaxLife += n.lifeMax;
                    prevEnemyLife += n.life;
                }
                else Log("worm-split", new { age, n.whoAmI, n.type, n.life, n.lifeMax });
            }
            if (n.life <= 0) continue;
            activeSegments++;
            total += n.life;
            float d = Vector2.DistanceSquared(p.Center, n.Center);
            if (d < bestDist) { bestDist = d; nearestSegment = n; }
        }
        return total;
    }

    private static bool InNativeDeathAnimation(NPC npc) =>
        npc.type == NPCID.MoonLordCore && npc.ai[0] == 2f ||
        LocalCombat.IsLunarPillar(npc.type) && npc.ai[2] == 1f;

    private void TrackBossTick(Player p)
    {
        observedTicks++;
        if (!p.controlLeft && !p.controlRight && !p.controlJump) zeroInputTicks++;
        if (LocalTerrain.Grounded(p) && p.controlJump && !p.releaseJump && Math.Abs(p.velocity.Y) < 0.05f) jumpLockTicks++;
        if (p.controlUseItem || p.channel || p.itemAnimation > 0) firingTicks++;
        bool cDead = Controller.dead;
        if (!p.dead && p.statLifeMax2 > 0 && p.statLife * 100 <= p.statLifeMax2 * 45 && p.potionDelay == 0 && HealingPotionCount(p) > 0)
        {
            missedHealTicks++;
            if (cDead) missedHealCtrlDeadTicks++;
        }
        if (p.HasBuff(BuffID.Ironskin)) sawAutoBuff = true;
        if (cDead && !controllerWasDead) controllerDeaths++;
        controllerWasDead = cDead;
        if (Id == "boss-eow")
        {
            int curLife = CountEowLife(out _, out _, p);
            int drop = Math.Max(0, prevEnemyLife - curLife);
            if (drop > tickAiBodyDmg) envDamage += drop - tickAiBodyDmg;
            prevEnemyLife = curLife;
        }
        else if (enemy != null)
        {
            int curLife = InNativeDeathAnimation(enemy) ? 0 : Math.Max(0, enemy.life);
            int drop = Math.Max(0, prevEnemyLife - curLife);
            AccountLoss(enemy, drop - tickAiBodyDmg, tickStar, frostArrowHit, ref starDamage, ref dotDamage, ref envDamage);
            if (!enemy.onFrostBurn && tickAiBodyDmg == 0) frostArrowHit = false;
            prevEnemyLife = curLife;
        }
        tickAiBodyDmg = 0;
        if (secondBoss != null)
        {
            int curLife2 = Math.Max(0, secondBoss.life);
            int drop2 = Math.Max(0, prevSecondLife - curLife2);
            AccountLoss(secondBoss, drop2 - tickAiSecondDmg, tickSecondStar, false,
                ref secondStarDamage, ref secondDotDamage, ref secondEnvDamage);
            prevSecondLife = curLife2;
        }
        tickAiSecondDmg = tickStar = tickSecondStar = 0;
    }

    private int CurrentAmmoType => ResolveBossSpec(Id).Ammo;

    private bool ObserveBoss(Player p)
    {
        TrackBossTick(p);
        if (FullKillBoss)
        {
            int eowLife = Id == "boss-eow" ? CountEowLife(out int eowSegs, out NPC? nearestSeg, p) : 0;
            bool primaryDead = Id == "boss-eow"
                ? eowSegmentsSpawned && eowLife <= 0
                : enemy is not { active: true } || enemy.life <= 0;
            bool secondaryDead = secondBoss == null || !secondBoss.active || secondBoss.life <= 0;

            if (Id == "boss-plantera" && enemy is { active: true } pl) changedPhase |= pl.life * 2 <= pl.lifeMax;
            if (Id == "boss-eye-long" && enemy is { active: true } eoc) changedPhase |= eoc.ai[0] >= 3f;
            if (Id == "boss-boc" && enemy is { active: true } boc)
            {
                sawHands |= Main.npc.Any(x => x.active && x.type == NPCID.Creeper);
                changedPhase |= !boc.dontTakeDamage;
            }
            if (Id == "boss-skull-long") sawHands |= Main.npc.Any(Hand);
            if (Id == "boss-destroyer") sawProbes |= Main.npc.Any(x => x.active && x.type == NPCID.Probe);

            NPC? trackNpc = Id == "boss-eow"
                ? (Id == "boss-eow" ? (CountEowLife(out _, out var ns, p) > 0 ? ns : null) : null)
                : (enemy is { active: true } ? enemy : null);
            if (trackNpc != null)
            {
                float r = p.Distance(trackNpc.Center);
                rangeSum += r;
                if (r < 96) closeTicks++;
            }
            if (age % 24 == 0 && enemy != null)
            {
                NoteEntityIds(npcType: enemy.type);
                Log("boss-state", new
                {
                    age,
                    Main.dayTime, Main.time,
                    hp = p.statLife,
                    potionCd = p.potionDelay,
                    ctrlDead = Controller.dead,
                    firing = p.controlUseItem || p.channel || p.itemAnimation > 0,
                    debuffs = ActiveDebuffs(p),
                    e1 = Id == "boss-eow" ? eowLife : enemy.life,
                    e2 = secondBoss?.life,
                    targetX = trackNpc?.Center.X / 16f,
                    targetY = trackNpc?.Center.Y / 16f,
                    targetVx = trackNpc != null ? MathF.Round(trackNpc.velocity.X, 2) : (float?)null,
                    targetVy = trackNpc != null ? MathF.Round(trackNpc.velocity.Y, 2) : (float?)null,
                    hpPct = initialLife > 0 ? MathF.Round(100f * Math.Max(0, Id == "boss-eow" ? eowLife : enemy.life) / Math.Max(1, Id == "boss-eow" ? Math.Max(initialLife, eowTotalMaxLife) : initialLife), 1) : (float?)null,
                    bodyDamage,
                    secondDamage,
                    handDamage,
                    dotDamage,
                    envDamage,
                    starDamage,
                    injuries,
                    projInjuries,
                    x = MathF.Round(p.Center.X / 16f, 1),
                    y = MathF.Round(p.Bottom.Y / 16f, 1),
                    vx = MathF.Round(p.velocity.X, 2),
                    vy = MathF.Round(p.velocity.Y, 2),
                    L = p.controlLeft,
                    R = p.controlRight,
                    J = p.controlJump,
                    D = p.controlDown,
                    wing = MathF.Round(p.wingTime, 1),
                    wingMax = MathF.Round(p.wingTimeMax, 1),
                    ground = LocalTerrain.Grounded(p),
                    asphalt = IsOnAsphaltTile(p),
                    phase = BossPhaseTag(),
                    progress = BossProgressTag(),
                    range = trackNpc != null ? MathF.Round(p.Distance(trackNpc.Center), 1) : -1f
                });
            }
            bool escaped = primaryDead && !killedPrimary || secondBoss != null && secondaryDead && !killedSecondary;
            bool killed = killedPrimary && (secondBoss == null || killedSecondary);
            bool stopped = boundGoal == null ? age > 60 : Tasks.CurrentGoalId != boundGoal;
            bool done = p.dead || escaped || killed || stopped;
            string terminal = p.dead ? "ai-death" : escaped ? "boss-despawn" : killed ? "native-kill" : "goal-stopped";
            if (!done) return WaitFor($"{Id}: e1={(Id == "boss-eow" ? eowLife : enemy?.life)}, e2={secondBoss?.life}, hp={p.statLife}, dmg={bodyDamage + secondDamage}, env={envDamage}");
            int targetInitialLife = Id == "boss-eow" ? Math.Max(initialLife, eowTotalMaxLife) : initialLife;
            Log("boss-metrics", new
            {
                bossHits,
                bodyDamage,
                secondDamage,
                handDamage,
                dotDamage,
                secondDotDamage,
                envDamage,
                secondEnvDamage,
                starDamage,
                secondStarDamage,
                terminal, killedPrimary, killedSecondary, Main.dayTime, Main.time,
                originalGoal = boundGoal, finalGoal = Tasks.CurrentGoalId,
                initialLife = targetInitialLife,
                secondInitialLife,
                injuries,
                projInjuries,
                lostLife,
                closeTicks,
                observedTicks,
                elapsedTicks = age,
                bossShots,
                firingPct = Math.Round(100.0 * firingTicks / Math.Max(1, observedTicks), 1),
                missedHealTicks,
                missedHealCtrlDeadTicks,
                zeroInputPct = Math.Round(100.0 * zeroInputTicks / Math.Max(1, observedTicks), 1),
                jumpLockTicks,
                meanRange = Math.Round(rangeSum / Math.Max(1, observedTicks), 1),
                controllerDeaths,
                turns,
                distance,
                airborne,
                changedPhase,
                sawRush,
                sawHands,
                sawAutoBuff,
                spazFocusedFirst,
                sawProbes,
                spinExit,
                remaining = Id == "boss-eow" ? eowLife : enemy?.life,
                remaining2 = secondBoss?.life,
                ammo = Count(p, CurrentAmmoType),
                potions = Count(p, ItemID.HealingPotion) + Count(p, ItemID.GreaterHealingPotion) + Count(p, ItemID.SuperHealingPotion)
            });
            bool phaseOk = Id switch
            {
                "boss-king-slime" => sawAutoBuff,
                "boss-eye-long" => sawAutoBuff && changedPhase,
                "boss-eow" => eowSegmentsSpawned,
                "boss-boc" => sawHands && changedPhase,
                "boss-bee" => p.Bottom.Y > Main.worldSurface * 16,
                "boss-skull-long" => sawHands,
                "boss-wof" => p.ZoneUnderworldHeight,
                "boss-twins-dual" => spazFocusedFirst,
                "boss-plantera" => changedPhase && p.Bottom.Y > Main.worldSurface * 16,
                "boss-prime-long" => enemy != null && ReferenceEquals(identity, enemy.GetGlobalNPC<CombatHitProbe>().SpawnIdentity),
                _ => true
            };
            bool attributed = PrimaryKillAttributed(bodyDamage, dotDamage, envDamage, starDamage, targetInitialLife) &&
                (secondBoss == null || PrimaryKillAttributed(secondDamage, secondDotDamage, secondEnvDamage, secondStarDamage, secondInitialLife));
            bool noLifeRemaining = (Id == "boss-eow" ? eowLife <= 0 : enemy is { life: <= 0 }) &&
                (secondBoss == null || secondBoss.life <= 0);
            if (killed && noLifeRemaining && primaryDead && secondaryDead && !p.dead && accepted == true && boundGoal != null && !stopped &&
                phaseOk && attributed) Pass();
            else Finish("FAIL", $"{terminal}: defeat not confirmed: dead={p.dead}, stopped={stopped}, phaseOk={phaseOk}, attributed={attributed}, e1={(Id == "boss-eow" ? eowLife : enemy?.life)}, e2={secondBoss?.life}, dmg={bodyDamage}+{secondDamage}, env={envDamage}+{secondEnvDamage}, buff={sawAutoBuff}, phase={changedPhase}, hands={sawHands}, age={age}");
            return true;
        }
        if (enemy is not { active: true } n || !ReferenceEquals(n.GetGlobalNPC<CombatHitProbe>().SpawnIdentity, identity) ||
            p.dead || accepted == false)
        { Finish("FAIL", "Rejected, dead or encounter lost"); return true; }
        if (Case.contract?.requireOriginalGoal == true && (boundGoal == null ? age > 60 : Tasks.CurrentGoalId != boundGoal))
        { Finish("FAIL", "Original attack order ended before observation completed"); return true; }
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
            potionCd = p.potionDelay, ctrlDead = Controller.dead, firing = p.controlUseItem || p.channel || p.itemAnimation > 0, debuffs = ActiveDebuffs(p),
            x = p.Center.X / 16f, y = p.Bottom.Y / 16f, vx = MathF.Round(p.velocity.X, 2), vy = MathF.Round(p.velocity.Y, 2),
            targetX = n.Center.X / 16f, targetY = n.Center.Y / 16f, targetVx = MathF.Round(n.velocity.X, 2), targetVy = MathF.Round(n.velocity.Y, 2),
            e1 = n.life, hp = p.statLife, phase = BossPhaseTag(), progress = BossProgressTag(), L = p.controlLeft, R = p.controlRight, J = p.controlJump, D = p.controlDown,
            wing = MathF.Round(p.wingTime, 1), wingMax = MathF.Round(p.wingTimeMax, 1), ground = LocalTerrain.Grounded(p),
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
            projInjuries,
            lostLife,
            closeTicks,
            observedTicks,
            elapsedTicks = age,
            bossShots,
            firingPct = Math.Round(100.0 * firingTicks / Math.Max(1, observedTicks), 1),
            missedHealTicks,
            missedHealCtrlDeadTicks,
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
            ammo = Count(p, CurrentAmmoType),
            potions = Count(p, ItemID.HealingPotion) + Count(p, ItemID.GreaterHealingPotion) + Count(p, ItemID.SuperHealingPotion)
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
        if (runner != null && !runner.dead && originalOwner != Vector2.Zero)
        {
            RepositionController(runner, originalOwner);
            runner = null;
            originalOwner = Vector2.Zero;
        }
        if (secondBoss != null && ReferenceEquals(secondIdentity, secondBoss.GetGlobalNPC<CombatHitProbe>().SpawnIdentity))
            secondBoss.active = false;
        secondBoss = null;
        if (Id == "boss-eow")
            foreach (NPC n in Main.npc.Where(x => x.active && (LocalCombat.IsWormBoss(x.type) || x.type == NPCID.VileSpitEaterOfWorlds))) n.active = false;
        if (Id == "boss-boc")
            foreach (NPC n in Main.npc.Where(x => x.active && x.type is NPCID.BrainofCthulhu or NPCID.Creeper)) n.active = false;
        if (Id == "boss-king-slime")
            foreach (NPC n in Main.npc.Where(x => x.active && x.type is NPCID.KingSlime or NPCID.SlimeSpiked or NPCID.BlueSlime)) n.active = false;
        if (Id == "boss-bee")
            foreach (NPC n in Main.npc.Where(x => x.active && x.type is NPCID.QueenBee or NPCID.Bee or NPCID.BeeSmall)) n.active = false;
        if (Id == "boss-wof")
        {
            foreach (NPC n in Main.npc.Where(x => x.active && x.type is NPCID.WallofFlesh or NPCID.WallofFleshEye
                or NPCID.TheHungry or NPCID.TheHungryII or NPCID.LeechHead or NPCID.LeechBody or NPCID.LeechTail))
                n.active = false;
            Main.wofNPCIndex = -1;
        }
        if (enemy == null || !ReferenceEquals(identity, enemy.GetGlobalNPC<CombatHitProbe>().SpawnIdentity)) return;
        if (enemy.type is NPCID.SkeletronHead or NPCID.SkeletronPrime)
            foreach (NPC n in Main.npc.Where(Hand)) n.active = false;
        if (enemy.type == NPCID.TheDestroyer)
            foreach (NPC n in Main.npc.Where(x => x.active && (x.realLife == enemy.whoAmI || x.type == NPCID.Probe))) n.active = false;
        if (enemy.type == NPCID.Plantera)
            foreach (NPC n in Main.npc.Where(x => x.active && x.type is NPCID.PlanterasHook or NPCID.PlanterasTentacle)) n.active = false;
        if (enemy.type == NPCID.Golem)
            foreach (NPC n in Main.npc.Where(x => x.active && x.type is NPCID.GolemHead or NPCID.GolemHeadFree or NPCID.GolemFistLeft or NPCID.GolemFistRight)) n.active = false;
        if (enemy.type == NPCID.DukeFishron)
            foreach (NPC n in Main.npc.Where(x => x.active && x.type is NPCID.DetonatingBubble or NPCID.Sharkron or NPCID.Sharkron2)) n.active = false;
        if (enemy.type == NPCID.CultistBoss)
            foreach (NPC n in Main.npc.Where(x => x.active && x.type is NPCID.CultistBossClone or NPCID.AncientLight or NPCID.AncientDoom or NPCID.AncientCultistSquidhead or NPCID.CultistDragonHead or NPCID.CultistDragonBody1 or NPCID.CultistDragonBody2 or NPCID.CultistDragonBody3 or NPCID.CultistDragonBody4 or NPCID.CultistDragonTail)) n.active = false;
        if (enemy.type == NPCID.MoonLordCore)
            foreach (NPC n in Main.npc.Where(x => x.active && x.type is NPCID.MoonLordHead or NPCID.MoonLordHand or NPCID.MoonLordFreeEye or NPCID.MoonLordLeechBlob)) n.active = false;
        if (LocalCombat.IsLunarPillar(enemy.type))
            foreach (NPC n in Main.npc.Where(x => x.active && LocalCombat.IsPillarMinion(enemy.type, x.type))) n.active = false;
        enemy.active = false;
    }
}
