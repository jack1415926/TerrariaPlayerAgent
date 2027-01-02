using System;
using Terraria;
using Terraria.GameContent;
using Terraria.ID;
using Terraria.ModLoader;

namespace TerrariaPlayerAgent.Common;

internal enum AttackForm { None, Swing, Thrust, Spear, Whip, Yoyo, Shot, ChannelShot, Minion, Sentry, Flail, Guided, Charge }

internal static class CombatWeapon
{
    internal static AttackForm Form(Item item)
    {
        if (item.IsAir || item.damage <= 0 || item.useTime <= 0 ||
            item.useAnimation <= 0 || item.consumable && item.favorited || item.tileWand > 0 ||
            item.pick != 0 || item.axe != 0 || item.hammer != 0 ||
            item.createTile >= TileID.Dirt || item.createWall > 0 || item.ammo != AmmoID.None ||
            ItemID.Sets.ItemsThatCountAsBombsForDemolitionistToSpawn[item.type])
            return AttackForm.None;

        bool melee = item.DamageType.CountsAsClass(DamageClass.Melee);
        if (item.channel)
        {
            if (Main.netMode != NetmodeID.Server || item.consumable ||
                Defaults(item.shoot) is not { friendly: true, hostile: false } held) return AttackForm.None;
            // Vanilla Terraria 1.4.4.9 AI_075 held ranged launchers that consume ammo continuously while channeled.
            if (item.type == ItemID.VortexBeater && held.type == ProjectileID.VortexBeater && item.useAmmo == AmmoID.Bullet ||
                item.type == ItemID.Phantasm && held.type == ProjectileID.Phantasm && item.useAmmo == AmmoID.Arrow)
                return AttackForm.ChannelShot;
            if (item.useAmmo != AmmoID.None) return AttackForm.None;
            if (item.type == ItemID.ChargedBlasterCannon && held.type == ProjectileID.ChargedBlasterCannon)
                return AttackForm.Charge;
            if (!CombatProjectile(item.shoot)) return AttackForm.None;
            if (melee && ItemID.Sets.Yoyo[item.type] && ProjectileID.Sets.YoyosMaximumRange[item.shoot] > 0)
                return AttackForm.Yoyo;
            if (held.ModProjectile == null && held.aiStyle == ProjAIStyleID.Flail && melee) return AttackForm.Flail;
            if (held.type is ProjectileID.MagicMissile or ProjectileID.Flamelash or ProjectileID.RainbowRodBullet)
                return AttackForm.Guided;
            return AttackForm.None;
        }
        if (item.shoot <= ProjectileID.None)
            return melee && item.useStyle == ItemUseStyleID.Swing && !item.noMelee ? AttackForm.Swing : AttackForm.None;
        if (Main.netMode == NetmodeID.Server && item.DamageType.CountsAsClass(DamageClass.Summon) &&
            !item.consumable && item.useAmmo == AmmoID.None && Defaults(item.shoot) is { hostile: false } summon &&
            !ProjectileID.Sets.Explosive[item.shoot] && !ProjectileID.Sets.IsAnNPCAttachedExplosive[item.shoot])
        {
            // DD2 towers may consume event currency. Segmented and rank-based minions need separate adapters.
            if (summon.sentry && summon.aiStyle is not (130 or 134 or 137 or 138)) return AttackForm.Sentry;
            if (summon.minion && summon.aiStyle != ProjAIStyleID.DesertTigerBall && summon.minionSlots > 0 && item.buffType > 0)
                return AttackForm.Minion;
        }
        if (!CombatProjectile(item.shoot)) return AttackForm.None;
        if (ProjectileID.Sets.IsAWhip[item.shoot]) return AttackForm.Whip;
        if (melee && item.useStyle == ItemUseStyleID.Rapier) return AttackForm.Thrust;
        if (melee && ItemID.Sets.Spears[item.type]) return AttackForm.Spear;
        if (item.useAmmo != AmmoID.None && item.useAmmo != AmmoID.Arrow && item.useAmmo != AmmoID.Bullet &&
            item.useAmmo != AmmoID.Dart && item.useAmmo != AmmoID.Gel && item.useAmmo != AmmoID.Stake &&
            item.useAmmo != AmmoID.FallenStar)
            return AttackForm.None;
        if (item.useStyle is not (ItemUseStyleID.Swing or ItemUseStyleID.Shoot) ||
            !melee && !item.DamageType.CountsAsClass(DamageClass.Ranged) &&
            !item.DamageType.CountsAsClass(DamageClass.Magic) && !item.DamageType.CountsAsClass(DamageClass.Throwing))
            return AttackForm.None;
        return AttackForm.Shot;
    }

    internal static Projectile? Defaults(int type)
    {
        if (type <= ProjectileID.None || type >= ProjectileLoader.ProjectileCount) return null;
        if (ContentSamples.ProjectilesByType.TryGetValue(type, out Projectile? sample)) return sample;
        if (type >= ProjectileID.Count) return null; // Require registered mod samples.
        // Native defaults remain available before the content sample cache is populated.
        var projectile = new Projectile();
        projectile.SetDefaults(type);
        return projectile;
    }

    internal static bool CombatProjectile(int type)
    {
        if (type <= ProjectileID.None || type >= ProjectileLoader.ProjectileCount || ProjectileID.Sets.Explosive[type] ||
            ProjectileID.Sets.IsAnNPCAttachedExplosive[type]) return false;
        return Defaults(type) is { friendly: true, hostile: false, minion: false, sentry: false } projectile &&
            // Bomb behavior, grapples, falling/placing tiles, pets and unsupported held projectiles.
            projectile.aiStyle is not (7 or 10 or 16 or 26 or 75 or 146);
    }

    internal static bool Summon(this AttackForm form) => form is AttackForm.Minion or AttackForm.Sentry;
    internal static bool Controlled(this AttackForm form) =>
        form is AttackForm.Flail or AttackForm.Guided or AttackForm.Charge or AttackForm.ChannelShot;

    internal static float SlotCost(Item item, Projectile sample) =>
        Math.Max(sample.minionSlots, ItemID.Sets.StaffMinionSlotsRequired[item.type]);

    internal static bool HasRoom(Player actor, Item item, AttackForm form)
    {
        if (!form.Summon()) return true;
        float slots = 0;
        int turrets = 0;
        foreach (Projectile p in Main.ActiveProjectiles)
        {
            if (p.owner != actor.whoAmI) continue;
            if (p.minion) slots += p.minionSlots;
            if (p.sentry && !p.TurretShouldPersist()) turrets++;
        }
        return form == AttackForm.Sentry ? turrets < actor.maxTurrets :
            slots + SlotCost(item, Defaults(item.shoot)!) <= actor.maxMinions;
    }

    internal static bool TryResources(Player actor, Item item, out Item? ammo, out int projectile, out float speed, bool paid = false) =>
        ReadResources(actor, item, out ammo, out projectile, out speed, out _, paid);

    internal static bool ReadResources(Player actor, Item item, out Item? ammo, out int projectile, out float speed,
        out int ammoDamage, bool paid = false)
    {
        ammoDamage = 0;
        ammo = null;
        projectile = item.shoot;
        speed = item.shootSpeed;
        var form = Form(item);
        if (form == AttackForm.None || !HasRoom(actor, item, form) || !paid && item.mana > 0 && !actor.CheckMana(item, pay: false, blockQuickMana: true))
            return false;
        if (item.useAmmo == AmmoID.None) return true;

        ammo = actor.ChooseAmmo(item);
        return ammo is { stack: > 0, favorited: false } &&
            actor.PickAmmo(item, out projectile, out speed, out ammoDamage, out _, out _, dontConsume: true) &&
            CombatProjectile(projectile);
    }

    // Native hooks still own the actual use. These estimates only rank weapons and plan movement.
    internal static int Cycle(Player actor, Item item) => Math.Max(
        CombinedHooks.TotalUseTime(item.useTime, actor, item),
        CombinedHooks.TotalAnimationTime(item.useAnimation, actor, item)) + Math.Max(0, item.reuseDelay);

    internal static int BurstUses(Player actor, Item item, Item? ammo)
    {
        int interval = Math.Max(1, CombinedHooks.TotalUseTime(item.useTime, actor, item));
        int animation = CombinedHooks.TotalAnimationTime(item.useAnimation, actor, item);
        int uses = Math.Min(1 + (animation - 1) / interval, item.useLimitPerAnimation ?? int.MaxValue);
        if (ammo is { consumable: true } && !item.consumeAmmoOnFirstShotOnly && !item.consumeAmmoOnLastShotOnly)
            uses = Math.Min(uses, ammo.stack);
        if (item.consumable) uses = Math.Min(uses, item.stack);
        if (item.mana > 0 && actor.GetManaCost(item) is int cost and > 0)
            uses = Math.Min(uses, actor.statMana / cost);
        return Math.Max(1, uses);
    }

    internal enum Path { Unmodeled, Direct, WoodenArrow, Returning, Homing, Splitting }
    internal readonly record struct Flight(Path Model, float Speed, float Distance, int Updates, bool Collides);

    internal static Flight Estimate(int type, float speed, bool extended, bool dry)
    {
        var sample = Defaults(type);
        if (sample == null || !float.IsFinite(speed) || speed <= 0) return default;
        int updates = sample.MaxUpdates;
        // aiStyle alone does not identify a trajectory. Custom AI may turn, accelerate or split.
        Path model = type switch
        {
            ProjectileID.ChlorophyteBullet or ProjectileID.Bee or ProjectileID.GiantBee or
                ProjectileID.VortexBeaterRocket or ProjectileID.PhantasmArrow => Path.Homing,
            ProjectileID.CrystalBullet => Path.Splitting,
            _ when sample.aiStyle == ProjAIStyleID.Boomerang => Path.Returning,
            ProjectileID.WoodenArrowFriendly or ProjectileID.FlamingArrow or ProjectileID.UnholyArrow or
                ProjectileID.HellfireArrow or ProjectileID.HolyArrow or ProjectileID.FrostburnArrow or
                ProjectileID.IchorArrow or ProjectileID.CursedArrow or ProjectileID.VenomArrow or
                ProjectileID.BoneArrow or ProjectileID.BoneArrowFromMerchant or ProjectileID.BeeArrow or
                ProjectileID.CursedDart or ProjectileID.IchorDart when dry => Path.WoodenArrow,
            ProjectileID.Bullet or ProjectileID.SilverBullet or ProjectileID.MeteorShot or
                ProjectileID.CursedBullet or ProjectileID.IchorBullet or ProjectileID.VenomBullet or
                ProjectileID.BulletHighVelocity or ProjectileID.PartyBullet or ProjectileID.GoldenBullet or
                ProjectileID.NanoBullet or ProjectileID.JestersArrow or ProjectileID.Hellwing or
                ProjectileID.FallingStar or ProjectileID.StarCannonStar or
                ProjectileID.WaterBolt or ProjectileID.GreenLaser or ProjectileID.DemonScythe or
                ProjectileID.ShadowFlameKnife or ProjectileID.SkyFracture or ProjectileID.GoldenShowerFriendly or
                ProjectileID.TerraBeam or ProjectileID.TerraBlade2 or ProjectileID.TerraBlade2Shot => Path.Direct,
            _ when sample.aiStyle == ProjAIStyleID.GemStaffBolt && sample.ModProjectile == null => Path.Direct,
            _ => Path.Unmodeled
        };
        // Bound wet wooden-arrow attempts to the short arc. Longer shots lose
        // horizontal travel in water and should use the normal approach route.
        if (!dry && type == ProjectileID.WoodenArrowFriendly)
            return new(Path.WoodenArrow, speed * updates * .5f, speed * updates * 20f, updates, sample.tileCollide);
        float horizon = model switch
        {
            Path.WoodenArrow => extended ? (type == ProjectileID.WoodenArrowFriendly ? 43 : 68) : 28,
            Path.Direct when dry && extended && sample.aiStyle == ProjAIStyleID.GemStaffBolt => 72,
            Path.Direct => extended ? 56 : 40,
            Path.Homing or Path.Splitting => extended ? 52 : 36,
            Path.Returning => 20,
            _ => extended ? 44 : 36
        };
        float distance = speed * Math.Min(sample.timeLeft, horizon * updates);
        return new(model, speed * updates, distance, updates, sample.tileCollide);
    }

    // One bounded hold. Native yoyo lifetime, early return and cooldown still apply.
    internal static int PressTicks(AttackForm form) => form switch
    {
        AttackForm.Yoyo => 90,
        // Watchdogs only. Native state and target proximity drive normal release.
        AttackForm.Flail => 45,
        AttackForm.Guided => 120,
        AttackForm.Charge => 240,
        AttackForm.ChannelShot => 18,
        _ => 1
    };

    internal static bool UsesMeleeHitbox(Item item) =>
        !item.noMelee && Form(item) is AttackForm.Swing or AttackForm.Shot;
}
