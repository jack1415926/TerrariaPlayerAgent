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
        Order("停手");
        Check(Goal("攻击附近的怪", out _) is false, "hold fire still vetoes boss combat");
        Order("允许攻击");
        actor.itemAnimation = actor.itemTime = 0;
        Check(Goal("攻击克眼", out _) is true, "short eye name binds an existing boss without a summon");
        Order("停止");
        Check(Property(tasks, "CurrentGoalId") == null && !actor.controlUseItem, "stop releases the explicit order");
    }
}
