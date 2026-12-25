using System;
using Terraria;
using Terraria.GameContent;
using Terraria.ID;
using Terraria.ModLoader;

namespace TerrariaPlayerAgent.Common;

internal enum AttackForm { None, Swing, Thrust, Spear, Whip, Yoyo, Shot }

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
            return Main.netMode == NetmodeID.Server && melee && ItemID.Sets.Yoyo[item.type] &&
                CombatProjectile(item.shoot) && ProjectileID.Sets.YoyosMaximumRange[item.shoot] > 0
                ? AttackForm.Yoyo : AttackForm.None;
        if (item.shoot <= ProjectileID.None)
            return melee && item.useStyle == ItemUseStyleID.Swing && !item.noMelee ? AttackForm.Swing : AttackForm.None;
        if (!CombatProjectile(item.shoot)) return AttackForm.None;
        if (ProjectileID.Sets.IsAWhip[item.shoot]) return AttackForm.Whip;
        if (melee && item.useStyle == ItemUseStyleID.Rapier) return AttackForm.Thrust;
        if (melee && ItemID.Sets.Spears[item.type]) return AttackForm.Spear;
        if (item.useAmmo != AmmoID.None && item.useAmmo != AmmoID.Arrow && item.useAmmo != AmmoID.Bullet &&
            item.useAmmo != AmmoID.Dart && item.useAmmo != AmmoID.Gel && item.useAmmo != AmmoID.Stake)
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

    internal static bool TryResources(Player actor, Item item, out Item? ammo, out int projectile, out float speed)
    {
        ammo = null;
        projectile = item.shoot;
        speed = item.shootSpeed;
        if (Form(item) == AttackForm.None || item.mana > 0 && !actor.CheckMana(item, pay: false, blockQuickMana: true))
            return false;
        if (item.useAmmo == AmmoID.None) return true;

        ammo = actor.ChooseAmmo(item);
        return ammo is { stack: > 0, favorited: false } &&
            actor.PickAmmo(item, out projectile, out speed, out _, out _, out _, dontConsume: true) &&
            CombatProjectile(projectile);
    }

    // Native hooks still own the actual use. These estimates only rank weapons and plan movement.
    internal static int Cycle(Player actor, Item item) => Math.Max(
        CombinedHooks.TotalUseTime(item.useTime, actor, item),
        CombinedHooks.TotalAnimationTime(item.useAnimation, actor, item)) + Math.Max(0, item.reuseDelay);

    internal enum Path { Unmodeled, Direct, WoodenArrow }
    internal readonly record struct Flight(Path Model, float Speed, float Distance, int Updates, bool Collides);

    internal static Flight Estimate(int type, float speed, bool extended, bool dry)
    {
        var sample = Defaults(type);
        if (sample == null || !float.IsFinite(speed) || speed <= 0) return default;
        int updates = sample.MaxUpdates;
        // aiStyle alone does not identify a trajectory. Custom AI may turn, accelerate or split.
        Path model = type switch
        {
            ProjectileID.WoodenArrowFriendly when dry => Path.WoodenArrow,
            ProjectileID.Bullet or ProjectileID.SilverBullet => Path.Direct,
            _ when sample.aiStyle == ProjAIStyleID.GemStaffBolt && sample.ModProjectile == null => Path.Direct,
            _ => Path.Unmodeled
        };
        float horizon = model switch
        {
            Path.WoodenArrow => extended ? 43 : 28,
            Path.Direct when dry && extended && sample.aiStyle == ProjAIStyleID.GemStaffBolt => 72,
            Path.Direct => 40,
            _ => 36
        };
        float distance = speed * Math.Min(sample.timeLeft, horizon * updates);
        return new(model, speed * updates, distance, updates, sample.tileCollide);
    }

    // One bounded hold. Native yoyo lifetime, early return and cooldown still apply.
    internal static int PressTicks(AttackForm form) => form == AttackForm.Yoyo ? 90 : 1;

    internal static bool UsesMeleeHitbox(Item item) =>
        !item.noMelee && Form(item) is AttackForm.Swing or AttackForm.Shot;
}
