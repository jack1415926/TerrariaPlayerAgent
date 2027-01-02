using System;
using System.Linq;
using Terraria;
using Terraria.ID;
using I = Terraria.ID.ItemID;

namespace TerrariaPlayerAgent.Common;

public sealed partial class LiveTest
{
    // Independent of PrepareBoss. Only explicitly reviewed first-encounter kits may start.
    private string? CheckBossFixture(Player p)
    {
        if (Id == "boss-destroyer" && (!Main.masterMode || !Main.hardMode || WorldGen.crimson || NPC.downedMechBossAny))
            return "requires Master Corruption Hardmode before the first mechanical boss";
        if (PillarBoss)
        {
            bool pillarOk = Main.masterMode && Main.hardMode && NPC.downedPlantBoss && NPC.downedGolemBoss &&
                NPC.downedAncientCultist && NPC.LunarApocalypseIsUp && Id switch
                {
                    "boss-pillar-vortex" => NPC.TowerActiveVortex && !NPC.downedTowerVortex,
                    "boss-pillar-stardust" => NPC.TowerActiveStardust && !NPC.downedTowerStardust,
                    "boss-pillar-nebula" => NPC.TowerActiveNebula && !NPC.downedTowerNebula,
                    "boss-pillar-solar" => NPC.TowerActiveSolar && !NPC.downedTowerSolar,
                    _ => false
                };
            if (!pillarOk) return $"world progress incompatible with {Id} pillar kit";
        }
        if (LateBoss)
        {
            bool progressOk = Main.masterMode && Main.hardMode && NPC.downedPlantBoss && Id switch
            {
                "boss-golem" => !NPC.downedGolemBoss,
                "boss-duke-long" => NPC.downedGolemBoss && !NPC.downedFishron,
                "boss-empress" => NPC.downedGolemBoss && !NPC.downedEmpressOfLight,
                "boss-cultist" => NPC.downedGolemBoss && !NPC.downedAncientCultist,
                "boss-moon-lord" => NPC.downedGolemBoss && NPC.downedAncientCultist && !NPC.downedMoonlord &&
                    NPC.downedTowerSolar && NPC.downedTowerVortex && NPC.downedTowerNebula && NPC.downedTowerStardust,
                _ => false
            };
            if (!progressOk) return $"world progress incompatible with {Id} first-encounter kit";
        }
        bool bag = Id is "boss-king-slime" or "boss-eye-long";
        bool mech = Id is "boss-prime" or "boss-prime-post" or "boss-prime-long" or "boss-twins-dual" or "boss-laser" or "boss-flame";
        bool hard = LateBoss || PillarBoss || mech || Id is "boss-destroyer" or "boss-plantera" or "boss-duke";
        bool reforged = hard || Id is "boss-bee" or "boss-skull" or "boss-skull-long" or "boss-wof";
        int[] platinum = [I.PlatinumHelmet, I.PlatinumChainmail, I.PlatinumGreaves];
        int[] armor = Id switch
        {
            "boss-king-slime" => [I.GoldHelmet, I.GoldChainmail, I.GoldGreaves],
            "boss-eye" or "boss-eye-long" or "boss-eow" or "boss-boc" => platinum,
            "boss-bee" => [I.CrimsonHelmet, I.CrimsonScalemail, I.CrimsonGreaves],
            "boss-skull" or "boss-skull-long" => [I.MoltenHelmet, I.MoltenBreastplate, I.MoltenGreaves],
            "boss-wof" => [I.NecroHelmet, I.NecroBreastplate, I.NecroGreaves],
            "boss-destroyer" => [I.AdamantiteMask, I.AdamantiteBreastplate, I.AdamantiteLeggings],
            _ when PillarBowKit => [I.ShroomiteHeadgear, I.ShroomiteBreastplate, I.ShroomiteLeggings],
            _ when LateBoss || PillarBoss => [I.ShroomiteMask, I.ShroomiteBreastplate, I.ShroomiteLeggings],
            _ when hard => [I.HallowedHelmet, I.HallowedPlateMail, I.HallowedGreaves],
            _ => []
        };
        int[] accessories = Id switch
        {
            "boss-king-slime" or "boss-eye" or "boss-eye-long" => [I.HermesBoots, I.CloudinaBottle, I.ShinyRedBalloon, I.BandofRegeneration, I.Aglet, 0, I.AnkletoftheWind],
            "boss-eow" or "boss-boc" => [I.EoCShield, I.HermesBoots, I.CloudinaBottle, I.ShinyRedBalloon, I.BandofRegeneration, 0, Id == "boss-eow" ? I.AnkletoftheWind : I.SharkToothNecklace],
            "boss-bee" => [I.EoCShield, I.LightningBoots, I.CloudinaBalloon, I.BrainOfConfusion, I.Bezoar, 0, I.SharkToothNecklace],
            "boss-skull" or "boss-skull-long" => [I.EoCShield, I.LightningBoots, I.CloudinaBalloon, I.CreativeWings, I.BrainOfConfusion, 0, I.StingerNecklace],
            "boss-wof" => [I.EoCShield, I.TerrasparkBoots, I.ObsidianShield, I.CreativeWings, I.BrainOfConfusion, 0, I.StingerNecklace],
            "boss-destroyer" => [I.AmphibianBoots, I.ObsidianShield, I.FrozenWings, I.WormScarf, I.CharmofMyths, I.EoCShield, I.CrossNecklace],
            "boss-plantera" => [I.AmphibianBoots, I.ObsidianShield, I.FlameWings, I.MagicQuiver, I.CharmofMyths,
                CrimsonKit ? I.CrossNecklace : I.EoCShield, CrimsonKit ? I.BrainOfConfusion : I.WormScarf],
            "boss-golem" => [I.AmphibianBoots, I.FrozenShield, I.Hoverboard, I.RangerEmblem, I.CharmofMyths, I.MasterNinjaGear, CrimsonKit ? I.BrainOfConfusion : I.WormScarf],
            "boss-cultist" => [NPC.downedEmpressOfLight ? I.EmpressFlightBooster : I.AmphibianBoots, I.FrozenShield, I.BetsyWings, I.SniperScope, I.CharmofMyths, I.MasterNinjaGear, CrimsonKit ? I.BrainOfConfusion : I.WormScarf],
            "boss-moon-lord" => [NPC.downedEmpressOfLight ? I.EmpressFlightBooster : I.AmphibianBoots, I.FrozenShield, I.BetsyWings, I.CelestialShell, I.CharmofMyths, I.MasterNinjaGear, CrimsonKit ? I.BrainOfConfusion : I.WormScarf],
            _ when PillarBoss => [NPC.downedEmpressOfLight ? I.EmpressFlightBooster : I.AmphibianBoots, I.FrozenShield, I.BetsyWings,
                I.CelestialShell, I.CharmofMyths, I.MasterNinjaGear, CrimsonKit ? I.BrainOfConfusion : I.WormScarf],
            _ when LateBoss => [I.AmphibianBoots, I.FrozenShield, I.BetsyWings, I.SniperScope, I.CharmofMyths, I.MasterNinjaGear, CrimsonKit ? I.BrainOfConfusion : I.WormScarf],
            "boss-duke" => [I.LightningBoots, I.ObsidianShield, I.Hoverboard, I.RangerEmblem, I.CharmofMyths, I.MasterNinjaGear, CrimsonKit ? I.BrainOfConfusion : I.WormScarf],
            _ when mech => [I.AmphibianBoots, I.ObsidianShield, I.HarpyWings, Id is "boss-prime" or "boss-prime-post" ? I.CrossNecklace : I.RangerEmblem, I.CharmofMyths, Id == "boss-prime-post" ? I.FrozenTurtleShell : I.EoCShield, I.WormScarf],
            _ => []
        };
        int life = LateBoss || PillarBoss ? 500 : Id switch { "boss-king-slime" => 300, "boss-prime" or "boss-prime-post" or "boss-plantera" or "boss-duke" => 500, _ => 400 };
        if (armor.Length != 3 || p.statLifeMax != life || p.extraAccessory != hard) return "unknown tier, life or accessory unlock";
        int slot = 0;
        foreach (int type in armor.Concat(accessories))
        {
            var item = p.armor[slot];
            if (item.type != type || item.prefix != (slot >= 3 && type != 0 && reforged ? PrefixID.Warding : 0))
                return $"armor/accessory {slot} expected {type}";
            slot++;
        }
        (int weapon, int secondary, int ammo) = Id switch
        {
            "boss-king-slime" => (I.GoldBow, 0, I.FrostburnArrow),
            "boss-eye-long" => (I.PlatinumBow, 0, I.FrostburnArrow),
            "boss-eye" => (I.Musket, I.PlatinumBroadsword, I.MusketBall),
            "boss-eow" => (I.DemonBow, 0, I.JestersArrow),
            "boss-boc" => (I.TendonBow, 0, I.JestersArrow),
            "boss-bee" or "boss-skull-long" => (I.MoltenFury, 0, I.UnholyArrow),
            "boss-skull" => (I.TheUndertaker, I.FieryGreatsword, I.MusketBall),
            "boss-wof" => (I.PhoenixBlaster, 0, I.MeteorShot),
            "boss-destroyer" => (I.DaedalusStormbow, I.ClockworkAssaultRifle, I.HolyArrow),
            "boss-plantera" => (I.ChlorophyteShotbow, 0, I.IchorArrow),
            "boss-golem" or "boss-duke" => (I.TacticalShotgun, 0, I.ChlorophyteBullet),
            "boss-moon-lord" => (I.VortexBeater, 0, I.ChlorophyteBullet),
            _ when PillarBoss => (NPC.downedTowerVortex ? (PillarBowKit ? I.Phantasm : I.VortexBeater) : (PillarBowKit ? I.Tsunami : I.ChainGun), 0, PillarBowKit ? I.HolyArrow : I.ChlorophyteBullet),
            _ when LateBoss => (I.ChainGun, 0, I.ChlorophyteBullet),
            _ => (I.Megashark, 0, I.CrystalBullet)
        };
        int healing = Id == "boss-moon-lord" ? I.SuperHealingPotion : hard ? I.GreaterHealingPotion : I.HealingPotion;
        int ammoStacks = Id switch
        {
            "boss-moon-lord" => 4,
            _ when PillarBoss => 4,
            "boss-duke-long" or "boss-empress" or "boss-cultist" => 3,
            _ when hard && Id != "boss-duke" => 2,
            _ => 1
        };
        int weaponPrefix = reforged ? (weapon == I.ChainGun ? PrefixID.Rapid : PrefixID.Unreal) : 0;
        int[] potions = [I.IronskinPotion, I.RegenerationPotion, I.SwiftnessPotion, I.ArcheryPotion, I.PumpkinPie];
        for (int s = 0; s < p.inventory.Length; s++)
        {
            int expected = s switch {
                0 => weapon, 1 => secondary, 2 => healing,
                >= 3 and <= 7 when bag => potions[s - 3],
                >= 54 and <= 57 when s < 54 + ammoStacks => ammo,
                56 when Id == "boss-destroyer" => I.CrystalBullet, _ => 0
            };
            int quantity = expected == 0 ? 0 : s switch
            {
                2 when bag => 8, 2 when Id == "boss-eye" => 4, 2 when Id is "boss-duke" or "boss-skull" => 6,
                2 => 10, >= 54 => Id is "boss-eye" or "boss-skull" ? 200 : 999, >= 3 => 2, _ => 1
            };
            var item = p.inventory[s];
            if (item.type != expected || item.prefix != (s == 0 ? weaponPrefix : 0) ||
                expected != 0 && item.stack != quantity) return $"bag {s} expected {expected} x{quantity}, got {item.type}/{item.prefix} x{item.stack}";
        }
        int floor = Id switch { "boss-wof" => TileID.Ash, "boss-prime-long" or "boss-twins-dual" => TileID.Asphalt, "boss-pillar-solar" => TileID.WoodBlock, _ => TileID.Platforms };
        for (int x = X - 4; x <= X + 4; x++)
            if (!Main.tile[x, Y].HasUnactuatedTile || Main.tile[x, Y].TileType != floor) return $"floor {x} expected {floor}";
        if (Collision.SolidCollision(p.position, p.width, p.height) || Controller.dead) return "obstructed start or dead controller";

        int[] buffs = bag ? [] : hard ? (Id is "boss-plantera" or "boss-destroyer" || PillarBowKit ? HardmodeArcherySupplies : HardmodeSupplies)
            : Id is "boss-eow" or "boss-boc" or "boss-bee" or "boss-skull-long" ? ArcheryArenaSupplies : ArenaSupplies;
        bool crimson = CrimsonKit;
        var required = buffs.Select(t => new Item(crimson && t == I.WrathPotion ? I.RagePotion : t).buffType).ToHashSet();
        foreach (int type in required)
            if (!p.HasBuff(type)) return $"missing buff {type}";
        bool hasShell = accessories.Contains(I.CelestialShell);
        foreach (int type in p.buffType)
            if (type != 0 && !required.Contains(type) && type != BuffID.Campfire && type != BuffID.HeartLamp &&
                type != BuffID.CatBast && type != BuffID.Sunflower && !(hasShell && type == BuffID.Werewolf))
                return $"unexpected buff {type}";
        return null;
    }
}
