using System;
using System.Collections.Generic;
using System.Linq;
using Terraria;
using Terraria.ID;
using I = Terraria.ID.ItemID;

namespace TerrariaPlayerAgent.Common;

public sealed partial class LiveTest
{
    private enum ArenaStyle { Sky, Cavern, WofBridge }

    // Single reviewed declarative specification for every Boss / Pillar scenario.
    // Both PrepareBoss and CheckBossFixture derive from this table, while CheckBossFixture
    // additionally enforces independent semantic invariants (world progress, slot legality,
    // no duplicate accessories, <=1 wing, and engine-derived passive equipment buffs).
    private sealed record BossKitSpec(
        int Life,
        bool Hardmode,
        bool Reforged,
        int[] Armor,
        int[] Accessories,
        int Weapon,
        int WeaponPrefix,
        int Secondary,
        int Ammo,
        int AmmoStacks,
        int AmmoStackSize,
        int ExtraAmmoSlot56,
        int HealingPotion,
        int HealingCount,
        int[] PreAppliedSupplies,
        int[] BagSupplies,
        int FloorTile,
        bool DayTime,
        int NpcType,
        int SpawnDx = 160,
        int SpawnDy = -100,
        ArenaStyle Arena = ArenaStyle.Sky,
        ushort BiomeBorderTile = 0);

    private BossKitSpec ResolveBossSpec(string id)
    {
        bool crimson = IsCrimsonKit(id);
        int evilAcc = crimson ? I.BrainOfConfusion : I.WormScarf;
        bool pillar = IsPillarId(id);
        bool late = IsLateBossId(id);
        bool pillarBow = IsPillarBowKit(id);
        int[] platinum = [I.PlatinumHelmet, I.PlatinumChainmail, I.PlatinumGreaves];
        int[] hallowed = [I.HallowedHelmet, I.HallowedPlateMail, I.HallowedGreaves];
        int[] shroomMask = [I.ShroomiteMask, I.ShroomiteBreastplate, I.ShroomiteLeggings];
        int[] shroomHeadgear = [I.ShroomiteHeadgear, I.ShroomiteBreastplate, I.ShroomiteLeggings];
        int[] molten = [I.MoltenHelmet, I.MoltenBreastplate, I.MoltenGreaves];

        return id switch
        {
            "boss-king-slime" => new(
                Life: 300, Hardmode: false, Reforged: false,
                Armor: [I.GoldHelmet, I.GoldChainmail, I.GoldGreaves],
                Accessories: [I.HermesBoots, I.CloudinaBottle, I.ShinyRedBalloon, I.BandofRegeneration, I.Aglet, 0, I.AnkletoftheWind],
                Weapon: I.GoldBow, WeaponPrefix: 0, Secondary: 0,
                Ammo: I.FrostburnArrow, AmmoStacks: 1, AmmoStackSize: 999, ExtraAmmoSlot56: 0,
                HealingPotion: I.HealingPotion, HealingCount: 8,
                PreAppliedSupplies: [], BagSupplies: PreHmBagSupplies,
                FloorTile: TileID.Platforms, DayTime: true, NpcType: NPCID.KingSlime, SpawnDx: 240, SpawnDy: -48),

            "boss-eye-long" => new(
                Life: 400, Hardmode: false, Reforged: false,
                Armor: platinum,
                Accessories: [I.HermesBoots, I.CloudinaBottle, I.ShinyRedBalloon, I.BandofRegeneration, I.Aglet, 0, I.AnkletoftheWind],
                Weapon: I.PlatinumBow, WeaponPrefix: 0, Secondary: 0,
                Ammo: I.FrostburnArrow, AmmoStacks: 1, AmmoStackSize: 999, ExtraAmmoSlot56: 0,
                HealingPotion: I.HealingPotion, HealingCount: 8,
                PreAppliedSupplies: [], BagSupplies: PreHmBagSupplies,
                FloorTile: TileID.Platforms, DayTime: false, NpcType: NPCID.EyeofCthulhu),

            "boss-eow" => new(
                Life: 400, Hardmode: false, Reforged: false,
                Armor: platinum,
                Accessories: [I.EoCShield, I.HermesBoots, I.CloudinaBottle, I.ShinyRedBalloon, I.BandofRegeneration, 0, I.AnkletoftheWind],
                Weapon: I.DemonBow, WeaponPrefix: 0, Secondary: 0,
                Ammo: I.JestersArrow, AmmoStacks: 1, AmmoStackSize: 999, ExtraAmmoSlot56: 0,
                HealingPotion: I.HealingPotion, HealingCount: 10,
                PreAppliedSupplies: ArcheryArenaSupplies, BagSupplies: [],
                FloorTile: TileID.Platforms, DayTime: true, NpcType: NPCID.EaterofWorldsHead, SpawnDx: 160, SpawnDy: 140,
                Arena: ArenaStyle.Cavern, BiomeBorderTile: TileID.Ebonstone),

            "boss-boc" => new(
                Life: 400, Hardmode: false, Reforged: false,
                Armor: platinum,
                Accessories: [I.EoCShield, I.HermesBoots, I.CloudinaBottle, I.ShinyRedBalloon, I.BandofRegeneration, 0, I.SharkToothNecklace],
                Weapon: I.TendonBow, WeaponPrefix: 0, Secondary: 0,
                Ammo: I.JestersArrow, AmmoStacks: 1, AmmoStackSize: 999, ExtraAmmoSlot56: 0,
                HealingPotion: I.HealingPotion, HealingCount: 10,
                PreAppliedSupplies: ArcheryArenaSupplies, BagSupplies: [],
                FloorTile: TileID.Platforms, DayTime: true, NpcType: NPCID.BrainofCthulhu,
                Arena: ArenaStyle.Cavern, BiomeBorderTile: TileID.Crimstone),

            "boss-bee" => new(
                Life: 400, Hardmode: false, Reforged: true,
                Armor: [I.CrimsonHelmet, I.CrimsonScalemail, I.CrimsonGreaves],
                Accessories: [I.EoCShield, I.LightningBoots, I.CloudinaBalloon, I.BrainOfConfusion, I.Bezoar, 0, I.SharkToothNecklace],
                Weapon: I.MoltenFury, WeaponPrefix: PrefixID.Unreal, Secondary: 0,
                Ammo: I.UnholyArrow, AmmoStacks: 1, AmmoStackSize: 999, ExtraAmmoSlot56: 0,
                HealingPotion: I.HealingPotion, HealingCount: 10,
                PreAppliedSupplies: ArcheryArenaSupplies, BagSupplies: [],
                FloorTile: TileID.Platforms, DayTime: true, NpcType: NPCID.QueenBee,
                Arena: ArenaStyle.Cavern, BiomeBorderTile: TileID.JungleGrass),

            "boss-skull-long" => new(
                Life: 400, Hardmode: false, Reforged: true,
                Armor: molten,
                Accessories: [I.EoCShield, I.LightningBoots, I.CloudinaBalloon, I.CreativeWings, I.BrainOfConfusion, 0, I.StingerNecklace],
                Weapon: I.MoltenFury, WeaponPrefix: PrefixID.Unreal, Secondary: 0,
                Ammo: I.UnholyArrow, AmmoStacks: 1, AmmoStackSize: 999, ExtraAmmoSlot56: 0,
                HealingPotion: I.HealingPotion, HealingCount: 10,
                PreAppliedSupplies: ArcheryArenaSupplies, BagSupplies: [],
                FloorTile: TileID.Platforms, DayTime: false, NpcType: NPCID.SkeletronHead),

            "boss-wof" => new(
                Life: 400, Hardmode: false, Reforged: true,
                Armor: [I.NecroHelmet, I.NecroBreastplate, I.NecroGreaves],
                Accessories: [I.EoCShield, I.TerrasparkBoots, I.ObsidianShield, I.CreativeWings, I.BrainOfConfusion, 0, I.StingerNecklace],
                Weapon: I.PhoenixBlaster, WeaponPrefix: PrefixID.Unreal, Secondary: 0,
                Ammo: I.MeteorShot, AmmoStacks: 1, AmmoStackSize: 999, ExtraAmmoSlot56: 0,
                HealingPotion: I.HealingPotion, HealingCount: 10,
                PreAppliedSupplies: ArenaSupplies, BagSupplies: [],
                FloorTile: TileID.Ash, DayTime: true, NpcType: NPCID.WallofFlesh,
                Arena: ArenaStyle.WofBridge),

            "boss-destroyer" => new(
                Life: 400, Hardmode: true, Reforged: true,
                Armor: [I.AdamantiteMask, I.AdamantiteBreastplate, I.AdamantiteLeggings],
                Accessories: [I.AmphibianBoots, I.ObsidianShield, I.FrozenWings, I.WormScarf, I.CharmofMyths, I.EoCShield, I.CrossNecklace],
                Weapon: I.DaedalusStormbow, WeaponPrefix: PrefixID.Unreal, Secondary: I.ClockworkAssaultRifle,
                Ammo: I.HolyArrow, AmmoStacks: 2, AmmoStackSize: 999, ExtraAmmoSlot56: I.CrystalBullet,
                HealingPotion: I.GreaterHealingPotion, HealingCount: 10,
                PreAppliedSupplies: HardmodeArcherySupplies, BagSupplies: [],
                FloorTile: TileID.Platforms, DayTime: false, NpcType: NPCID.TheDestroyer, SpawnDx: 0, SpawnDy: 280),

            "boss-prime" or "boss-prime-post" or "boss-prime-long" or "boss-twins-dual" or "boss-laser" or "boss-flame" => new(
                Life: id is "boss-prime" or "boss-prime-post" ? 500 : 400, Hardmode: true, Reforged: true,
                Armor: hallowed,
                Accessories: [I.AmphibianBoots, I.ObsidianShield, I.HarpyWings,
                    id is "boss-prime" or "boss-prime-post" ? I.CrossNecklace : I.RangerEmblem,
                    I.CharmofMyths, id == "boss-prime-post" ? I.FrozenTurtleShell : I.EoCShield, I.WormScarf],
                Weapon: I.Megashark, WeaponPrefix: PrefixID.Unreal, Secondary: 0,
                Ammo: I.CrystalBullet, AmmoStacks: 2, AmmoStackSize: 999, ExtraAmmoSlot56: 0,
                HealingPotion: I.GreaterHealingPotion, HealingCount: 10,
                PreAppliedSupplies: HardmodeSupplies, BagSupplies: [],
                FloorTile: id is "boss-prime-long" or "boss-twins-dual" ? TileID.Asphalt : TileID.Platforms,
                DayTime: false,
                NpcType: id switch
                {
                    "boss-laser" => NPCID.Retinazer,
                    "boss-flame" or "boss-twins-dual" => NPCID.Spazmatism,
                    _ => NPCID.SkeletronPrime
                }),

            "boss-plantera" => new(
                Life: 500, Hardmode: true, Reforged: true,
                Armor: hallowed,
                Accessories: [I.AmphibianBoots, I.ObsidianShield, I.FlameWings, I.MagicQuiver, I.CharmofMyths,
                    crimson ? I.CrossNecklace : I.EoCShield, evilAcc],
                Weapon: I.ChlorophyteShotbow, WeaponPrefix: PrefixID.Unreal, Secondary: 0,
                Ammo: I.IchorArrow, AmmoStacks: 2, AmmoStackSize: 999, ExtraAmmoSlot56: 0,
                HealingPotion: I.GreaterHealingPotion, HealingCount: 10,
                PreAppliedSupplies: HardmodeArcherySupplies, BagSupplies: [],
                FloorTile: TileID.Platforms, DayTime: true, NpcType: NPCID.Plantera,
                Arena: ArenaStyle.Cavern, BiomeBorderTile: TileID.JungleGrass),

            "boss-golem" => new(
                Life: 500, Hardmode: true, Reforged: true,
                Armor: shroomMask,
                Accessories: [I.AmphibianBoots, I.FrozenShield, I.Hoverboard, I.RangerEmblem, I.CharmofMyths, I.MasterNinjaGear, evilAcc],
                Weapon: I.TacticalShotgun, WeaponPrefix: PrefixID.Unreal, Secondary: 0,
                Ammo: I.ChlorophyteBullet, AmmoStacks: 2, AmmoStackSize: 999, ExtraAmmoSlot56: 0,
                HealingPotion: I.GreaterHealingPotion, HealingCount: 10,
                PreAppliedSupplies: HardmodeSupplies, BagSupplies: [],
                FloorTile: TileID.Platforms, DayTime: false, NpcType: NPCID.Golem,
                Arena: ArenaStyle.Cavern, BiomeBorderTile: TileID.JungleGrass),

            "boss-duke-long" or "boss-empress" or "boss-cultist" => new(
                Life: 500, Hardmode: true, Reforged: true,
                Armor: shroomMask,
                Accessories: [id == "boss-cultist" && NPC.downedEmpressOfLight ? I.EmpressFlightBooster : I.AmphibianBoots,
                    I.FrozenShield, I.BetsyWings, I.SniperScope, I.CharmofMyths, I.MasterNinjaGear, evilAcc],
                Weapon: I.ChainGun, WeaponPrefix: PrefixID.Rapid, Secondary: 0,
                Ammo: I.ChlorophyteBullet, AmmoStacks: 3, AmmoStackSize: 999, ExtraAmmoSlot56: 0,
                HealingPotion: I.GreaterHealingPotion, HealingCount: 10,
                PreAppliedSupplies: HardmodeSupplies, BagSupplies: [],
                FloorTile: TileID.Platforms, DayTime: false,
                NpcType: id switch
                {
                    "boss-duke-long" => NPCID.DukeFishron,
                    "boss-empress" => NPCID.HallowBoss,
                    _ => NPCID.CultistBoss
                }),

            _ when pillar => ResolvePillarSpec(id, pillarBow, evilAcc, shroomHeadgear, shroomMask),

            "boss-moon-lord" => new(
                Life: 500, Hardmode: true, Reforged: true,
                Armor: shroomMask,
                Accessories: [NPC.downedEmpressOfLight ? I.EmpressFlightBooster : I.AmphibianBoots,
                    I.FrozenShield, I.BetsyWings, I.CelestialShell, I.CharmofMyths, I.MasterNinjaGear, evilAcc],
                Weapon: I.VortexBeater, WeaponPrefix: PrefixID.Unreal, Secondary: 0,
                Ammo: I.ChlorophyteBullet, AmmoStacks: 4, AmmoStackSize: 999, ExtraAmmoSlot56: 0,
                HealingPotion: I.SuperHealingPotion, HealingCount: 10,
                PreAppliedSupplies: HardmodeSupplies, BagSupplies: [],
                FloorTile: TileID.Platforms, DayTime: false, NpcType: NPCID.MoonLordCore),

            "boss-duke" => new(
                Life: 500, Hardmode: true, Reforged: true,
                Armor: hallowed,
                Accessories: [I.LightningBoots, I.ObsidianShield, I.Hoverboard, I.RangerEmblem, I.CharmofMyths, I.MasterNinjaGear, evilAcc],
                Weapon: I.TacticalShotgun, WeaponPrefix: PrefixID.Unreal, Secondary: 0,
                Ammo: I.ChlorophyteBullet, AmmoStacks: 1, AmmoStackSize: 999, ExtraAmmoSlot56: 0,
                HealingPotion: I.GreaterHealingPotion, HealingCount: 6,
                PreAppliedSupplies: HardmodeSupplies, BagSupplies: [],
                FloorTile: TileID.Platforms, DayTime: true, NpcType: NPCID.DukeFishron),

            "boss-skull" => new(
                Life: 400, Hardmode: false, Reforged: true,
                Armor: molten,
                Accessories: [I.EoCShield, I.LightningBoots, I.CloudinaBalloon, I.CreativeWings, I.BrainOfConfusion, 0, I.StingerNecklace],
                Weapon: I.TheUndertaker, WeaponPrefix: PrefixID.Unreal, Secondary: I.FieryGreatsword,
                Ammo: I.MusketBall, AmmoStacks: 1, AmmoStackSize: 200, ExtraAmmoSlot56: 0,
                HealingPotion: I.HealingPotion, HealingCount: 6,
                PreAppliedSupplies: ArenaSupplies, BagSupplies: [],
                FloorTile: TileID.Platforms, DayTime: false, NpcType: NPCID.SkeletronHead),

            "boss-eye" => new(
                Life: 400, Hardmode: false, Reforged: false,
                Armor: platinum,
                Accessories: [I.HermesBoots, I.CloudinaBottle, I.ShinyRedBalloon, I.BandofRegeneration, I.Aglet, 0, I.AnkletoftheWind],
                Weapon: I.Musket, WeaponPrefix: 0, Secondary: I.PlatinumBroadsword,
                Ammo: I.MusketBall, AmmoStacks: 1, AmmoStackSize: 200, ExtraAmmoSlot56: 0,
                HealingPotion: I.HealingPotion, HealingCount: 4,
                PreAppliedSupplies: ArenaSupplies, BagSupplies: [],
                FloorTile: TileID.Platforms, DayTime: false, NpcType: NPCID.EyeofCthulhu),

            _ => throw new InvalidOperationException($"Unknown boss fixture spec: {id}")
        };
    }

    private static BossKitSpec ResolvePillarSpec(string id, bool pillarBow, int evilAcc, int[] shroomHeadgear, int[] shroomMask)
    {
        int weapon = NPC.downedTowerVortex
            ? (pillarBow ? I.Phantasm : I.VortexBeater)
            : (pillarBow ? I.Tsunami : I.ChainGun);
        return new(
            Life: 500, Hardmode: true, Reforged: true,
            Armor: pillarBow ? shroomHeadgear : shroomMask,
            Accessories: [NPC.downedEmpressOfLight ? I.EmpressFlightBooster : I.AmphibianBoots,
                I.FrozenShield, I.BetsyWings, I.CelestialShell, I.CharmofMyths, I.MasterNinjaGear, evilAcc],
            Weapon: weapon,
            WeaponPrefix: weapon == I.ChainGun ? PrefixID.Rapid : PrefixID.Unreal,
            Secondary: 0,
            Ammo: pillarBow ? I.HolyArrow : I.ChlorophyteBullet,
            AmmoStacks: 4, AmmoStackSize: 999, ExtraAmmoSlot56: 0,
            HealingPotion: I.GreaterHealingPotion, HealingCount: 10,
            PreAppliedSupplies: pillarBow ? HardmodeArcherySupplies : HardmodeSupplies,
            BagSupplies: [],
            FloorTile: id == "boss-pillar-solar" ? TileID.WoodBlock : TileID.Platforms,
            DayTime: false,
            NpcType: PillarNpcType(id));
    }

    // Derive legal passive equipment & arena station buffs from actual Player flags instead of per-item hardcoding.
    private static HashSet<int> AllowedPassiveBuffs(Player p)
    {
        var allowed = new HashSet<int> { BuffID.Campfire, BuffID.HeartLamp, BuffID.CatBast, BuffID.Sunflower, BuffID.PeaceCandle };
        bool hasWolf = p.wolfAcc || p.armor.Skip(3).Take(7).Any(i => i.type is I.CelestialShell or I.MoonCharm or I.MoonShell);
        bool hasMerfolk = p.accMerman || p.armor.Skip(3).Take(7).Any(i => i.type is I.CelestialShell or I.NeptunesShell or I.MoonShell);
        if (hasWolf && !Main.dayTime) allowed.Add(BuffID.Werewolf);
        if (hasMerfolk) allowed.Add(BuffID.Merfolk);
        if (p.iceBarrier) allowed.Add(BuffID.IceBarrier);
        bool hasPaladin = p.hasPaladinShield || p.armor.Skip(3).Take(7).Any(i => i.type is I.PaladinsShield or I.FrozenShield or I.HeroShield);
        if (hasPaladin) allowed.Add(BuffID.PaladinsShield);
        if (p.shadowDodge) allowed.Add(BuffID.ShadowDodge);
        return allowed;
    }

    // Semantic invariant & fixture audit before any Boss encounter may start.
    private string? CheckBossFixture(Player p)
    {
        if (!WorldProgressCompatible(Id, out string? why))
            return why ?? $"world progress incompatible with {Id} kit";

        BossKitSpec spec = ResolveBossSpec(Id);
        if (spec.Armor.Length != 3 || spec.Accessories.Length != 7 || p.statLifeMax != spec.Life || p.extraAccessory != spec.Hardmode)
            return "unknown tier, life or accessory unlock";

        // Enforce independent slot & progression invariants (no duplicates, <=1 wing, no Demon Heart slot pre-HM).
        var seenAcc = new HashSet<int>();
        int wings = 0;
        if (!spec.Hardmode && !p.armor[8].IsAir)
            return "pre-hardmode kit cannot use Demon Heart slot 8";
        int slot = 0;
        foreach (int type in spec.Armor.Concat(spec.Accessories))
        {
            var item = p.armor[slot];
            if (item.type != type || item.prefix != (slot >= 3 && type != 0 && spec.Reforged ? PrefixID.Warding : 0))
                return $"armor/accessory {slot} expected {type}";
            if (slot >= 3 && !item.IsAir)
            {
                if (!item.accessory) return $"slot {slot} item {item.type} is not an accessory";
                if (!seenAcc.Add(item.type)) return $"duplicate accessory {item.type}";
                if (item.wingSlot > 0 && ++wings > 1) return "multiple wings equipped";
            }
            slot++;
        }

        for (int s = 0; s < p.inventory.Length; s++)
        {
            int expected = s switch
            {
                0 => spec.Weapon,
                1 => spec.Secondary,
                2 => spec.HealingPotion,
                >= 3 when s < 3 + spec.BagSupplies.Length => spec.BagSupplies[s - 3],
                >= 54 and <= 57 when s < 54 + spec.AmmoStacks => spec.Ammo,
                56 when spec.ExtraAmmoSlot56 > 0 => spec.ExtraAmmoSlot56,
                _ => 0
            };
            int quantity = expected == 0 ? 0 : s switch
            {
                2 => spec.HealingCount,
                >= 54 => spec.AmmoStackSize,
                >= 3 => 2,
                _ => 1
            };
            var item = p.inventory[s];
            if (item.type != expected || item.prefix != (s == 0 ? spec.WeaponPrefix : 0) ||
                expected != 0 && item.stack != quantity)
                return $"bag {s} expected {expected} x{quantity}, got {item.type}/{item.prefix} x{item.stack}";
        }

        for (int x = X - 4; x <= X + 4; x++)
            if (!Main.tile[x, Y].HasUnactuatedTile || Main.tile[x, Y].TileType != spec.FloorTile)
                return $"floor {x} expected {spec.FloorTile}";
        if (Collision.SolidCollision(p.position, p.width, p.height) || Controller.dead)
            return "obstructed start or dead controller";

        bool crimson = CrimsonKit;
        var required = spec.PreAppliedSupplies.Select(t => new Item(crimson && t == I.WrathPotion ? I.RagePotion : t).buffType).ToHashSet();
        foreach (int type in required)
            if (!p.HasBuff(type)) return $"missing buff {type}";
        var passive = AllowedPassiveBuffs(p);
        foreach (int type in p.buffType)
            if (type != 0 && !required.Contains(type) && !passive.Contains(type))
                return $"unexpected buff {type}";
        return null;
    }
}
