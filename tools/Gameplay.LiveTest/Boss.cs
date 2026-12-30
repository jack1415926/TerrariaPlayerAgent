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

public sealed partial class LiveTest
{
    private int bossHits, bodyDamage, handDamage, dotDamage, envDamage, starDamage, injuries, projInjuries, lostLife, closeTicks, observedTicks;
    private int zeroInputTicks, jumpLockTicks, bossShots, controllerDeaths;
    private int prevEnemyLife, prevSecondLife, tickAiBodyDmg, tickAiSecondDmg;
    private bool controllerWasDead, sawAutoBuff, eowSegmentsSpawned;
    private int eowTotalMaxLife;
    private readonly HashSet<object> eowSeen = [];
    private float rangeSum;
    private bool PrimeArena => Id is "boss-prime" or "boss-prime-post" or "boss-prime-long";
    private bool PreHmFullBoss => Id is "boss-king-slime" or "boss-eye-long" or "boss-eow" or "boss-boc" or "boss-bee" or "boss-skull-long" or "boss-wof";
    private bool HardmodeFullBoss => Id is "boss-prime-long" or "boss-twins-dual" or "boss-destroyer" or "boss-plantera";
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

    private static bool PrimaryKillAttributed(int aiDmg, int dotDmg, int envDmg, int starDmg, int maxHp, double minRatio = 0.90)
    {
        int total = aiDmg + dotDmg + envDmg + starDmg;
        int effectiveMax = Math.Max(1, maxHp - starDmg);
        return total >= maxHp && aiDmg + dotDmg >= (int)(effectiveMax * minRatio) &&
            envDmg <= Math.Max(200, (int)(maxHp * 0.12));
    }

    private static bool HasAiDotDebuff(NPC n) =>
        n.onFire || n.onFire3 || n.onFrostBurn || n.onFrostBurn2 || n.poisoned || n.venom || n.shadowFlame || n.oiled || n.betsysCurse;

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
        return changedPhase ? "p2" : "p1";
    }

    private static void ApplySupplies(Player p, int[] supplies)
    {
        foreach (int type in supplies)
        {
            var item = new Item(type);
            p.AddBuff(item.buffType, item.buffTime);
        }
    }

    private static void PlaceArenaStations(int centerX, int platformY, int spanX, bool enclosedCavern, bool asphaltFloor = false)
    {
        // Place standard vanilla arena station buffs (Campfire + Heart Lantern + Bast Statue) completely outside
        // the flight corridor: pass-through Campfire & Bast Statue sit directly on the floor/platform, and Heart Lantern
        // hangs from the existing cavern ceiling (Y-20) or high above the open-sky flight ceiling (Y-34).
        int[] offsets = spanX >= 200 ? [-180, -90, 0, 90, 180] : spanX >= 100 ? [-90, -45, 0, 45, 90] : spanX >= 55 ? [-45, 0, 45] : [-25, 25];
        int floorY = enclosedCavern || asphaltFloor ? platformY : platformY + 10;
        int lanternRoofY = enclosedCavern ? platformY - 20 : platformY - 34;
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
        int spanX = asphaltFloor ? 220 : FullArena ? 110 : 75;
        int bottomY = Id == "boss-destroyer" ? Y + 38 : Y + 28;
        for (int x = X - spanX; x <= X + spanX; x++)
        for (int y = Y - 36; y < bottomY; y++)
        {
            var tile = Main.tile[x, y];
            tile.ClearEverything();
            if (Id == "boss-destroyer" && y >= Y + 34 && y < Y + 38) tile.ResetToType(TileID.Stone);
            else if (asphaltFloor && y == Y) tile.ResetToType(TileID.Asphalt);
            else if (asphaltFloor && (y == Y - 10 || y == Y - 20)) tile.ResetToType(TileID.Platforms);
            else if (!asphaltFloor && (y == Y || y == Y - 10 || y == Y + 10)) tile.ResetToType(TileID.Platforms);
        }
        PlaceArenaStations(X, Y, spanX, enclosedCavern: false, asphaltFloor: asphaltFloor);
        if (applyBuffs) ApplySupplies(p, supplies ?? ArenaSupplies);
        NativeFishing.RefreshServerBiomes(p);
    }

    private void PrepareBiomeArena(Player p, ushort borderTile, int[]? supplies = null)
    {
        // Underground biome cavern (wider 124-tile cavern + deeper ThornBall pit for Plantera) surrounded by thick biome blocks.
        int halfOuter = Id == "boss-plantera" ? 68 : 56;
        int halfInner = Id == "boss-plantera" ? 62 : 50;
        int pitBottom = Id == "boss-plantera" ? 32 : 27;
        int floorBorder = Id == "boss-plantera" ? 26 : 19;
        for (int x = X - halfOuter; x <= X + halfOuter; x++)
        for (int y = Y - 27; y <= Y + pitBottom; y++)
        {
            var tile = Main.tile[x, y];
            tile.ClearEverything();
            bool border = x <= X - halfInner || x >= X + halfInner || y <= Y - 20 || y >= Y + floorBorder;
            if (border)
                tile.ResetToType(borderTile);
            else if (y == Y || y == Y - 10 || y == Y + 10)
                tile.ResetToType(TileID.Platforms);
        }
        PlaceArenaStations(X, Y, halfInner, enclosedCavern: true);
        ApplySupplies(p, supplies ?? ArenaSupplies);
        NativeFishing.RefreshServerBiomes(p);
    }

    private void PrepareWofBridge(Player p, int[]? supplies = null)
    {
        // Long Underworld ash bridge (+1400 tiles right from X=500) with open 22-tile vertical corridor
        // and a dodge platform row at Y-10 so WoF Eyes track cleanly inside line of sight.
        int left = Math.Max(48, X - 80);
        int right = Math.Min(Main.maxTilesX - 48, X + 1400);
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
        oldTime = Main.time;
        oldDay = Main.dayTime;
        Main.dayTime = Id is "boss-king-slime" or "boss-bee" or "boss-eow" or "boss-boc" or "boss-wof" or "boss-plantera" or "boss-duke";
        Main.time = Main.dayTime ? 18000 : 1200;
        bossHits = bodyDamage = handDamage = dotDamage = envDamage = starDamage = injuries = projInjuries = lostLife = closeTicks = observedTicks = 0;
        zeroInputTicks = jumpLockTicks = bossShots = controllerDeaths = 0;
        prevEnemyLife = prevSecondLife = tickAiBodyDmg = tickAiSecondDmg = 0;
        controllerWasDead = sawAutoBuff = eowSegmentsSpawned = false;
        eowTotalMaxLife = 0;
        eowSeen.Clear();
        secondBoss = null; secondIdentity = null; secondInitialLife = secondDamage = secondDotDamage = secondEnvDamage = secondStarDamage = 0;
        spazFocusedFirst = sawProbes = false;
        rangeSum = 0;
        changedPhase = sawRush = sawHands = false;
        spinExit = damageAtExit = 0;

        p.ConsumedLifeCrystals = 15;
        p.statLife = p.statLifeMax = p.statLifeMax2 = 400;

        switch (Id)
        {
            case "boss-king-slime":
                // Early Pre-Hardmode (0 bosses killed): Gold armor, Gold Bow + Frostburn Arrows, 6 chest accessories.
                // Buff potions placed directly in bag (NOT pre-applied) to live-prove auto in-combat buffing.
                p.ConsumedLifeCrystals = 10;
                p.statLife = p.statLifeMax = p.statLifeMax2 = 300;
                p.armor[0] = new Item(ItemID.GoldHelmet);
                p.armor[1] = new Item(ItemID.GoldChainmail);
                p.armor[2] = new Item(ItemID.GoldGreaves);
                EquipPreHmAccessories(p, ItemID.HermesBoots, ItemID.CloudinaBottle, ItemID.ShinyRedBalloon,
                    ItemID.BandofRegeneration, ItemID.Aglet, ItemID.AnkletoftheWind);
                p.inventory[0] = new Item(ItemID.GoldBow);
                p.inventory[2] = new Item(ItemID.HealingPotion, 8);
                for (int i = 0; i < PreHmBagSupplies.Length; i++) p.inventory[3 + i] = new Item(PreHmBagSupplies[i], 2);
                p.inventory[54] = new Item(ItemID.FrostburnArrow, 999);
                PrepareArena(p, applyBuffs: false);
                break;

            case "boss-eye-long":
                // Pre-EoC tier: Platinum armor, Platinum Bow + Frostburn Arrows, 6 pre-boss accessories.
                // Buff potions in bag (NOT pre-applied) to live-prove auto in-combat buffing & non-blocking drinking.
                p.armor[0] = new Item(ItemID.PlatinumHelmet);
                p.armor[1] = new Item(ItemID.PlatinumChainmail);
                p.armor[2] = new Item(ItemID.PlatinumGreaves);
                EquipPreHmAccessories(p, ItemID.HermesBoots, ItemID.CloudinaBottle, ItemID.ShinyRedBalloon,
                    ItemID.BandofRegeneration, ItemID.Aglet, ItemID.AnkletoftheWind);
                p.inventory[0] = new Item(ItemID.PlatinumBow);
                p.inventory[2] = new Item(ItemID.HealingPotion, 8);
                for (int i = 0; i < PreHmBagSupplies.Length; i++) p.inventory[3 + i] = new Item(PreHmBagSupplies[i], 2);
                p.inventory[54] = new Item(ItemID.FrostburnArrow, 999);
                PrepareArena(p, applyBuffs: false);
                break;

            case "boss-eow":
                // Post-EoC / Pre-EoW: Platinum armor, Demon Bow + Jester's Arrows (piercing), EoC Shield.
                p.armor[0] = new Item(ItemID.PlatinumHelmet);
                p.armor[1] = new Item(ItemID.PlatinumChainmail);
                p.armor[2] = new Item(ItemID.PlatinumGreaves);
                EquipPreHmAccessories(p, ItemID.EoCShield, ItemID.HermesBoots, ItemID.CloudinaBottle,
                    ItemID.ShinyRedBalloon, ItemID.BandofRegeneration, ItemID.AnkletoftheWind);
                p.inventory[0] = new Item(ItemID.DemonBow);
                p.inventory[2] = new Item(ItemID.HealingPotion, 10);
                p.inventory[54] = new Item(ItemID.JestersArrow, 999);
                PrepareBiomeArena(p, TileID.Ebonstone, ArcheryArenaSupplies);
                break;

            case "boss-boc":
                // Post-EoC / Pre-BoC: Platinum armor, Tendon Bow + Jester's Arrows (pierces Creepers + knocks back Phase 2), EoC Shield.
                p.armor[0] = new Item(ItemID.PlatinumHelmet);
                p.armor[1] = new Item(ItemID.PlatinumChainmail);
                p.armor[2] = new Item(ItemID.PlatinumGreaves);
                EquipPreHmAccessories(p, ItemID.EoCShield, ItemID.HermesBoots, ItemID.CloudinaBottle,
                    ItemID.ShinyRedBalloon, ItemID.BandofRegeneration, ItemID.SharkToothNecklace);
                p.inventory[0] = new Item(ItemID.TendonBow);
                p.inventory[2] = new Item(ItemID.HealingPotion, 10);
                p.inventory[54] = new Item(ItemID.JestersArrow, 999);
                PrepareBiomeArena(p, TileID.Crimstone, ArcheryArenaSupplies);
                break;

            case "boss-bee":
                // Post-EoW/BoC/Goblin / Pre-Queen Bee: Crimson armor, Unreal Molten Fury + Unholy Arrows, Warding accessories.
                p.armor[0] = new Item(ItemID.CrimsonHelmet);
                p.armor[1] = new Item(ItemID.CrimsonScalemail);
                p.armor[2] = new Item(ItemID.CrimsonGreaves);
                EquipPreHmAccessories(p, ItemID.EoCShield, ItemID.LightningBoots, ItemID.CloudinaBalloon,
                    ItemID.BrainOfConfusion, ItemID.Bezoar, ItemID.SharkToothNecklace, PrefixID.Warding);
                p.inventory[0] = Gear(ItemID.MoltenFury, PrefixID.Unreal);
                p.inventory[2] = new Item(ItemID.HealingPotion, 10);
                p.inventory[54] = new Item(ItemID.UnholyArrow, 999);
                PrepareBiomeArena(p, TileID.JungleGrass, ArcheryArenaSupplies);
                break;

            case "boss-skull-long":
                // Post-EoW/BoC/Queen Bee / Pre-Skeletron: Molten armor, Unreal Molten Fury + Unholy Arrows, Warding accessories.
                p.armor[0] = new Item(ItemID.MoltenHelmet);
                p.armor[1] = new Item(ItemID.MoltenBreastplate);
                p.armor[2] = new Item(ItemID.MoltenGreaves);
                EquipPreHmAccessories(p, ItemID.EoCShield, ItemID.LightningBoots, ItemID.CloudinaBalloon,
                    ItemID.CreativeWings, ItemID.BrainOfConfusion, ItemID.StingerNecklace, PrefixID.Warding);
                p.inventory[0] = Gear(ItemID.MoltenFury, PrefixID.Unreal);
                p.inventory[2] = new Item(ItemID.HealingPotion, 10);
                p.inventory[54] = new Item(ItemID.UnholyArrow, 999);
                PrepareArena(p, applyBuffs: true, supplies: ArcheryArenaSupplies);
                break;

            case "boss-wof":
                // Post-Skeletron / Pre-Hardmode finale: Necro ranged armor, Unreal Phoenix Blaster + Meteor Shot, Warding accessories.
                p.armor[0] = new Item(ItemID.NecroHelmet);
                p.armor[1] = new Item(ItemID.NecroBreastplate);
                p.armor[2] = new Item(ItemID.NecroGreaves);
                EquipPreHmAccessories(p, ItemID.EoCShield, ItemID.TerrasparkBoots, ItemID.ObsidianShield,
                    ItemID.CreativeWings, ItemID.BrainOfConfusion, ItemID.StingerNecklace, PrefixID.Warding);
                p.inventory[0] = Gear(ItemID.PhoenixBlaster, PrefixID.Unreal);
                p.inventory[2] = new Item(ItemID.HealingPotion, 10);
                p.inventory[54] = new Item(ItemID.MeteorShot, 999);
                PrepareWofBridge(p, ArenaSupplies);
                break;

            case "boss-destroyer":
                // 1st Hardmode Mech: Adamantite Ranged (Mask), Unreal Daedalus Stormbow + Holy Arrows,
                // Unreal Clockwork Assault Rifle + Crystal Bullets sidearm for close Probes, Warding accessories + Cross Necklace.
                p.armor[0] = new Item(ItemID.AdamantiteMask);
                p.armor[1] = new Item(ItemID.AdamantiteBreastplate);
                p.armor[2] = new Item(ItemID.AdamantiteLeggings);
                EquipHardmodeAccessories(p, ItemID.AmphibianBoots, ItemID.ObsidianShield, ItemID.HarpyWings,
                    ItemID.RangerEmblem, ItemID.CharmofMyths, ItemID.EoCShield, ItemID.CrossNecklace);
                p.inventory[0] = Gear(ItemID.DaedalusStormbow, PrefixID.Unreal);
                p.inventory[1] = Gear(ItemID.ClockworkAssaultRifle, PrefixID.Unreal);
                p.inventory[2] = new Item(ItemID.GreaterHealingPotion, 10);
                p.inventory[54] = new Item(ItemID.HolyArrow, 999);
                p.inventory[55] = new Item(ItemID.HolyArrow, 999);
                p.inventory[56] = new Item(ItemID.CrystalBullet, 999);
                PrepareArena(p, applyBuffs: true, supplies: HardmodeArcherySupplies);
                break;

            case "boss-prime" or "boss-prime-post" or "boss-prime-long" or "boss-twins-dual" or "boss-laser" or "boss-flame":
                // Post-Destroyer Mech tier: Hallowed Ranged (Holy Protection ShadowDodge), Unreal Megashark + Crystal Bullets, 7 Warding slots.
                p.armor[0] = new Item(ItemID.HallowedHelmet);
                p.armor[1] = new Item(ItemID.HallowedPlateMail);
                p.armor[2] = new Item(ItemID.HallowedGreaves);
                EquipHardmodeAccessories(p, ItemID.AmphibianBoots, ItemID.ObsidianShield, ItemID.HarpyWings,
                    ItemID.RangerEmblem, ItemID.CharmofMyths, ItemID.EoCShield, ItemID.WormScarf);
                p.inventory[0] = Gear(ItemID.Megashark, PrefixID.Unreal);
                p.inventory[2] = new Item(ItemID.GreaterHealingPotion, 10);
                p.inventory[54] = new Item(ItemID.CrystalBullet, 999);
                p.inventory[55] = new Item(ItemID.CrystalBullet, 999);
                PrepareArena(p, applyBuffs: true, supplies: HardmodeSupplies);
                break;

            case "boss-plantera":
                // Post-Mech / Pre-Plantera: 500 HP (20 Life Fruit), Hallowed Ranged (ShadowDodge), Flame Wings, Unreal Megashark + Chlorophyte Bullets, 7 Warding slots.
                p.ConsumedLifeFruit = 20;
                p.statLife = p.statLifeMax = p.statLifeMax2 = 500;
                p.armor[0] = new Item(ItemID.HallowedHelmet);
                p.armor[1] = new Item(ItemID.HallowedPlateMail);
                p.armor[2] = new Item(ItemID.HallowedGreaves);
                EquipHardmodeAccessories(p, ItemID.AmphibianBoots, ItemID.ObsidianShield, ItemID.FlameWings,
                    ItemID.RangerEmblem, ItemID.CharmofMyths, ItemID.EoCShield, ItemID.WormScarf);
                p.inventory[0] = Gear(ItemID.Megashark, PrefixID.Unreal);
                p.inventory[2] = new Item(ItemID.GreaterHealingPotion, 10);
                p.inventory[54] = new Item(ItemID.ChlorophyteBullet, 999);
                p.inventory[55] = new Item(ItemID.ChlorophyteBullet, 999);
                PrepareBiomeArena(p, TileID.JungleGrass, HardmodeSupplies);
                break;

            case "boss-duke":
                // Post-Plantera Ocean observation: 500 HP, Hallowed Ranged, Master Ninja Gear + Hoverboard, Megashark.
                p.ConsumedLifeFruit = 20;
                p.statLife = p.statLifeMax = p.statLifeMax2 = 500;
                p.armor[0] = new Item(ItemID.HallowedHelmet);
                p.armor[1] = new Item(ItemID.HallowedPlateMail);
                p.armor[2] = new Item(ItemID.HallowedGreaves);
                EquipHardmodeAccessories(p, ItemID.LightningBoots, ItemID.ObsidianShield, ItemID.Hoverboard,
                    ItemID.RangerEmblem, ItemID.CharmofMyths, ItemID.MasterNinjaGear, ItemID.BrainOfConfusion);
                p.inventory[0] = new Item(ItemID.Megashark);
                p.inventory[2] = new Item(ItemID.GreaterHealingPotion, 6);
                p.inventory[54] = new Item(ItemID.CrystalBullet, 999);
                PrepareArena(p, applyBuffs: true, supplies: HardmodeSupplies);
                break;

            case "boss-skull":
                // Short-phase Pre-Skeletron Master stand-ground spin defense check.
                p.armor[0] = new Item(ItemID.MoltenHelmet);
                p.armor[1] = new Item(ItemID.MoltenBreastplate);
                p.armor[2] = new Item(ItemID.MoltenGreaves);
                EquipPreHmAccessories(p, ItemID.EoCShield, ItemID.LightningBoots, ItemID.CloudinaBalloon,
                    ItemID.CreativeWings, ItemID.BrainOfConfusion, ItemID.StingerNecklace);
                p.inventory[0] = new Item(ItemID.Musket);
                p.inventory[1] = new Item(ItemID.FieryGreatsword);
                p.inventory[2] = new Item(ItemID.HealingPotion, 6);
                p.inventory[54] = new Item(ItemID.MusketBall, 200);
                PrepareArena(p, applyBuffs: true, supplies: ArenaSupplies);
                break;

            default:
                // Short-phase Pre-EoC Master check (boss-eye).
                p.armor[0] = new Item(ItemID.PlatinumHelmet);
                p.armor[1] = new Item(ItemID.PlatinumChainmail);
                p.armor[2] = new Item(ItemID.PlatinumGreaves);
                EquipPreHmAccessories(p, ItemID.HermesBoots, ItemID.CloudinaBottle, ItemID.ShinyRedBalloon,
                    ItemID.BandofRegeneration, ItemID.Aglet, ItemID.AnkletoftheWind);
                p.inventory[0] = new Item(ItemID.Musket);
                p.inventory[1] = new Item(ItemID.FieryGreatsword);
                p.inventory[2] = new Item(ItemID.HealingPotion, 4);
                p.inventory[54] = new Item(ItemID.MusketBall, 200);
                PrepareArena(p, applyBuffs: true, supplies: ArenaSupplies);
                break;
        }
    }

    private bool SpawnBoss(Player p)
    {
        if (Id is "boss-plantera" or "boss-eow" or "boss-boc" or "boss-bee" or "boss-wof")
            NativeFishing.RefreshServerBiomes(p);
        if (p.statLifeMax2 > p.statLife) p.statLife = p.statLifeMax2;
        Log("arena", new
        {
            gear = p.armor.Take(10).Select(i => i.type).ToArray(),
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

        bool HasArenaBuff(int itemType)
        {
            int bt = new Item(itemType).buffType;
            return p.HasBuff(bt) || bt == BuffID.WellFed2 && p.HasBuff(BuffID.WellFed3);
        }
        bool bagBuffCase = Id is "boss-king-slime" or "boss-eye-long";
        if (PrimeArena || ExtendedBoss || Id is "boss-laser" or "boss-flame" or "boss-duke")
        {
            if (!p.noKnockback || p.wingsLogic == 0 || ArenaSupplies.Any(type => !HasArenaBuff(type)) ||
                Id == "boss-plantera" && !p.ZoneJungle)
            { Finish("BLOCKED", "Missing native hardmode arena preparation"); return false; }
        }
        else if (PreHmFullBoss)
        {
            if (bagBuffCase && Count(p, ItemID.IronskinPotion) < 1)
            { Finish("BLOCKED", "Missing bag combat buffs"); return false; }
            if (!bagBuffCase && ArenaSupplies.Any(type => !HasArenaBuff(type)))
            { Finish("BLOCKED", "Missing native pre-hardmode buffs"); return false; }
            if (Id == "boss-eow" && !p.ZoneCorrupt || Id == "boss-boc" && !p.ZoneCrimson ||
                Id == "boss-bee" && !p.ZoneJungle || Id == "boss-wof" && !p.ZoneUnderworldHeight)
            { Finish("BLOCKED", $"Missing native biome for {Id}"); return false; }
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
        int type = Id switch
        {
            "boss-king-slime" => NPCID.KingSlime,
            "boss-eye" or "boss-eye-long" => NPCID.EyeofCthulhu,
            "boss-eow" => NPCID.EaterofWorldsHead,
            "boss-boc" => NPCID.BrainofCthulhu,
            "boss-bee" => NPCID.QueenBee,
            "boss-skull" or "boss-skull-long" => NPCID.SkeletronHead,
            "boss-duke" => NPCID.DukeFishron,
            "boss-laser" => NPCID.Retinazer,
            "boss-flame" or "boss-twins-dual" => NPCID.Spazmatism,
            "boss-destroyer" => NPCID.TheDestroyer,
            "boss-plantera" => NPCID.Plantera,
            "boss-prime" or "boss-prime-post" or "boss-prime-long" => NPCID.SkeletronPrime,
            _ => NPCID.EyeofCthulhu
        };
        if (NPC.AnyNPCs(type)) { Finish("BLOCKED", "Boss already present"); return false; }
        int spawnDx = Id switch
        {
            "boss-destroyer" => 0,
            "boss-eow" => 160,
            "boss-king-slime" => 240,
            _ => 160
        };
        int spawnDy = Id switch
        {
            "boss-destroyer" => 280,
            "boss-eow" => 140,
            "boss-king-slime" => -48,
            _ => -100
        };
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
        if (eyeShort || type == NPCID.DukeFishron) enemy.life = enemy.lifeMax * 45 / 100;
        else if (Id is "boss-laser" or "boss-flame") enemy.life = enemy.lifeMax / 3;
        else if (Id == "boss-skull") enemy.ai[2] = 720;
        initialLife = enemy.life;
        prevEnemyLife = initialLife;
        prevSecondLife = secondInitialLife;
        Log("boss-start", new { slot, enemy.type, initialLife, secondSlot = secondBoss?.whoAmI, secondInitialLife, Main.GameMode, Main.expertMode, Main.masterMode });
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
            injuries++;
            if (projType > 0) projInjuries++;
            lostLife += dmg;
            Log("boss-hurt", new
            {
                age,
                damage = dmg,
                life = p.statLife,
                npc = e.TryGetProperty("npc", out var npcEl) ? npcEl.GetInt32() : -1,
                projectile = projType,
                x = MathF.Round(p.Center.X / 16f, 1),
                y = MathF.Round(p.Bottom.Y / 16f, 1),
                vx = MathF.Round(p.velocity.X, 2),
                vy = MathF.Round(p.velocity.Y, 2),
                L = p.controlLeft,
                R = p.controlRight,
                J = p.controlJump,
                wing = MathF.Round(p.wingTime, 1),
                dashCd = p.dashDelay,
                asphalt = IsOnAsphaltTile(p),
                phase = BossPhaseTag(),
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
                if (age <= 15) eowTotalMaxLife += n.lifeMax;
                prevEnemyLife += n.life;
            }
            if (n.life <= 0) continue;
            activeSegments++;
            total += n.life;
            float d = Vector2.DistanceSquared(p.Center, n.Center);
            if (d < bestDist) { bestDist = d; nearestSegment = n; }
        }
        return total;
    }

    private void TrackBossTick(Player p)
    {
        observedTicks++;
        if (!p.controlLeft && !p.controlRight && !p.controlJump) zeroInputTicks++;
        if (LocalTerrain.Grounded(p) && p.controlJump && !p.releaseJump && Math.Abs(p.velocity.Y) < 0.05f) jumpLockTicks++;
        if (p.HasBuff(BuffID.Ironskin)) sawAutoBuff = true;
        bool cDead = Controller.dead;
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
            int curLife = enemy.active ? Math.Max(0, enemy.life) : 0;
            int drop = Math.Max(0, prevEnemyLife - curLife);
            if (drop > tickAiBodyDmg)
            {
                int extra = drop - tickAiBodyDmg;
                if (!Main.dayTime && extra >= 500) starDamage += extra;
                else if (HasAiDotDebuff(enemy) && extra <= 45) dotDamage += extra;
                else envDamage += extra;
            }
            prevEnemyLife = curLife;
        }
        tickAiBodyDmg = 0;
        if (secondBoss != null)
        {
            int curLife2 = secondBoss.active ? Math.Max(0, secondBoss.life) : 0;
            int drop2 = Math.Max(0, prevSecondLife - curLife2);
            if (drop2 > tickAiSecondDmg)
            {
                int extra2 = drop2 - tickAiSecondDmg;
                if (!Main.dayTime && extra2 >= 500) secondStarDamage += extra2;
                else if (HasAiDotDebuff(secondBoss) && extra2 <= 45) secondDotDamage += extra2;
                else secondEnvDamage += extra2;
            }
            prevSecondLife = curLife2;
        }
        tickAiSecondDmg = 0;
    }

    private int CurrentAmmoType => Id switch
    {
        "boss-king-slime" or "boss-eye-long" => ItemID.FrostburnArrow,
        "boss-eow" or "boss-boc" => ItemID.JestersArrow,
        "boss-wof" => ItemID.MeteorShot,
        "boss-bee" or "boss-skull-long" => ItemID.UnholyArrow,
        "boss-destroyer" => ItemID.HolyArrow,
        "boss-plantera" => ItemID.ChlorophyteBullet,
        "boss-prime" or "boss-prime-post" or "boss-prime-long" or "boss-twins-dual"
            or "boss-laser" or "boss-flame" or "boss-duke" => ItemID.CrystalBullet,
        _ => ItemID.MusketBall
    };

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
                Log("boss-state", new
                {
                    age,
                    hp = p.statLife,
                    e1 = Id == "boss-eow" ? eowLife : enemy.life,
                    e2 = secondBoss?.life,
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
                    wing = MathF.Round(p.wingTime, 1),
                    ground = LocalTerrain.Grounded(p),
                    asphalt = IsOnAsphaltTile(p),
                    phase = BossPhaseTag(),
                    range = trackNpc != null ? MathF.Round(p.Distance(trackNpc.Center), 1) : -1f
                });
            bool done = p.dead || (primaryDead && secondaryDead) || age > 60 && Tasks.CurrentGoalId == null || age >= Case.limit - 30;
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
                initialLife = targetInitialLife,
                secondInitialLife,
                injuries,
                projInjuries,
                lostLife,
                closeTicks,
                observedTicks,
                elapsedTicks = age,
                bossShots,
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
                potions = Count(p, ItemID.HealingPotion) + Count(p, ItemID.GreaterHealingPotion)
            });
            bool ok = Id switch
            {
                "boss-king-slime" => !p.dead && accepted == true && sawAutoBuff &&
                    PrimaryKillAttributed(bodyDamage, dotDamage, envDamage, starDamage, initialLife, minRatio: 0.72) && primaryDead,
                "boss-eye-long" => !p.dead && accepted == true && sawAutoBuff && changedPhase &&
                    PrimaryKillAttributed(bodyDamage, dotDamage, envDamage, starDamage, initialLife, minRatio: 0.72) && primaryDead,
                "boss-eow" => !p.dead && accepted == true && eowSegmentsSpawned &&
                    PrimaryKillAttributed(bodyDamage, dotDamage, envDamage, starDamage, targetInitialLife, minRatio: 0.65) && primaryDead,
                "boss-boc" => !p.dead && accepted == true && sawHands && changedPhase &&
                    PrimaryKillAttributed(bodyDamage, dotDamage, envDamage, starDamage, initialLife) && primaryDead,
                "boss-bee" => !p.dead && accepted == true && p.Bottom.Y > Main.worldSurface * 16 &&
                    PrimaryKillAttributed(bodyDamage, dotDamage, envDamage, starDamage, initialLife) && primaryDead,
                "boss-skull-long" => !p.dead && accepted == true && sawHands &&
                    PrimaryKillAttributed(bodyDamage, dotDamage, envDamage, starDamage, initialLife) && primaryDead,
                "boss-wof" => !p.dead && accepted == true && p.ZoneUnderworldHeight &&
                    PrimaryKillAttributed(bodyDamage, dotDamage, envDamage, starDamage, initialLife) && primaryDead,
                "boss-twins-dual" => !p.dead && accepted == true && spazFocusedFirst &&
                    PrimaryKillAttributed(bodyDamage, dotDamage, envDamage, starDamage, initialLife) && enemy is { life: <= 0 } &&
                    PrimaryKillAttributed(secondDamage, secondDotDamage, secondEnvDamage, secondStarDamage, secondInitialLife) && secondBoss is { life: <= 0 },
                "boss-destroyer" => !p.dead && accepted == true &&
                    PrimaryKillAttributed(bodyDamage, dotDamage, envDamage, starDamage, initialLife) && enemy is { life: <= 0 },
                "boss-plantera" => !p.dead && accepted == true && changedPhase &&
                    PrimaryKillAttributed(bodyDamage, dotDamage, envDamage, starDamage, initialLife) && enemy is { life: <= 0 } &&
                    p.Bottom.Y > Main.worldSurface * 16,
                _ => !p.dead && accepted == true &&
                    PrimaryKillAttributed(bodyDamage, dotDamage, envDamage, starDamage, initialLife) && enemy is { life: <= 0 } defeated &&
                    ReferenceEquals(identity, defeated.GetGlobalNPC<CombatHitProbe>().SpawnIdentity)
            };
            if (ok) Pass();
            else Finish("FAIL", $"Defeat not confirmed: dead={p.dead}, e1={(Id == "boss-eow" ? eowLife : enemy?.life)}, e2={secondBoss?.life}, dmg={bodyDamage}+{secondDamage}, env={envDamage}+{secondEnvDamage}, buff={sawAutoBuff}, phase={changedPhase}, hands={sawHands}, age={age}");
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
            projInjuries,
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
            ammo = Count(p, CurrentAmmoType),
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
        enemy.active = false;
    }
}
