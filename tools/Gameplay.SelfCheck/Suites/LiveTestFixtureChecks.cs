using System.Reflection;
using System.Text.Json;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace TerrariaPlayerAgent.GameplaySelfCheck;

internal sealed partial class GameplayFixture
{
    internal void RunLiveTestFixtures()
    {
        Type? liveTestType = asm.GetType("TerrariaPlayerAgent.Common.LiveTest");
        Check(liveTestType != null, "fixtures suite requires TPA_LIVE assembly (set TPA_SELFCHECK_ASSEMBLY)");

        Type combatWeaponType = asm.GetType("TerrariaPlayerAgent.Common.CombatWeapon")!;
        MethodInfo formMethod = combatWeaponType.GetMethod("Form", all)!;
        MethodInfo readResourcesMethod = combatWeaponType.GetMethod("ReadResources", all)!;
        MethodInfo prepareBossMethod = liveTestType!.GetMethod("PrepareBoss", all)!;
        MethodInfo checkBossFixtureMethod = liveTestType.GetMethod("CheckBossFixture", all)!;
        MethodInfo worldCompatMethod = liveTestType.GetMethod("WorldProgressCompatible", all)!;
        MethodInfo getTerrainBoundsMethod = liveTestType.GetMethod("GetCaseTerrainBounds", all)!;
        MethodInfo prepareBattleMethod = liveTestType.GetMethod("PrepareBattle", all)!;
        PropertyInfo xProp = liveTestType.GetProperty("X", all)!;
        PropertyInfo yProp = liveTestType.GetProperty("Y", all)!;
        FieldInfo arenaBoundsField = liveTestType.GetField("arenaBounds", all)!;
        Type testRecordType = liveTestType.GetNestedType("Test", all)!;

        // Load every setup == "boss" case from tools/Gameplay.LiveTest/*.json
        string liveDir = Path.GetFullPath("tools/Gameplay.LiveTest");
        var bossCases = new List<string>();
        foreach (string jsonFile in Directory.GetFiles(liveDir, "*.json").OrderBy(p => p))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(jsonFile));
            if (doc.RootElement.ValueKind != JsonValueKind.Array) continue;
            foreach (var row in doc.RootElement.EnumerateArray())
            {
                if (row.TryGetProperty("setup", out var setup) && setup.GetString() == "boss" &&
                    row.TryGetProperty("id", out var idEl) && idEl.GetString() is string cid)
                    bossCases.Add(cid);
            }
        }
        Check(bossCases.Count >= 18, $"expected >= 18 boss cases in LiveTest catalog, found {bossCases.Count}");

        // Allocate a headless tilemap large enough for every boss arena (including 2800-tile WoF bridge and 440-tile skybridge).
        Terraria.Main.tileSolid[TileID.Asphalt] = true;
        Terraria.Main.tileSolid[TileID.Ebonstone] = true;
        Terraria.Main.tileSolid[TileID.Crimstone] = true;
        Terraria.Main.tileSolid[TileID.JungleGrass] = true;
        AllocateTiles(3500, 360);
        Terraria.Main.spawnTileX = 1200;
        Terraria.Main.spawnTileY = 140;
        Terraria.Main.worldSurface = 150;
        Terraria.Main.rockLayer = 190;

        object lt = Activator.CreateInstance(liveTestType)!;

        void SetProgress(string id, bool crimson)
        {
            Terraria.Main.GameMode = GameModeID.Master;
            WorldGen.crimson = crimson;
            bool isPreHm = id is "boss-king-slime" or "boss-eye" or "boss-eye-long" or "boss-eow" or "boss-boc"
                or "boss-bee" or "boss-skull" or "boss-skull-long" or "boss-wof";
            Terraria.Main.hardMode = !isPreHm;
            NPC.downedMechBoss1 = NPC.downedMechBoss2 = NPC.downedMechBoss3 = NPC.downedMechBossAny = false;
            NPC.downedPlantBoss = NPC.downedGolemBoss = NPC.downedFishron = NPC.downedEmpressOfLight =
                NPC.downedAncientCultist = NPC.downedMoonlord = false;
            NPC.downedTowerSolar = NPC.downedTowerVortex = NPC.downedTowerNebula = NPC.downedTowerStardust = false;
            NPC.TowerActiveSolar = NPC.TowerActiveVortex = NPC.TowerActiveNebula = NPC.TowerActiveStardust = false;
            NPC.LunarApocalypseIsUp = false;

            if (id is "boss-prime" or "boss-prime-post" or "boss-prime-long" or "boss-twins-dual" or "boss-laser" or "boss-flame")
                NPC.downedMechBoss1 = NPC.downedMechBossAny = true;
            else if (id is "boss-plantera" or "boss-duke" or "boss-golem")
            {
                NPC.downedMechBoss1 = NPC.downedMechBoss2 = NPC.downedMechBoss3 = NPC.downedMechBossAny = true;
                if (id is "boss-duke" or "boss-golem") NPC.downedPlantBoss = true;
            }
            else if (id is "boss-duke-long" or "boss-empress" or "boss-cultist")
            {
                NPC.downedMechBoss1 = NPC.downedMechBoss2 = NPC.downedMechBoss3 = NPC.downedMechBossAny = true;
                NPC.downedPlantBoss = NPC.downedGolemBoss = true;
            }
            else if (id is "boss-pillar-vortex" or "boss-pillar-stardust" or "boss-pillar-nebula" or "boss-pillar-solar")
            {
                NPC.downedMechBoss1 = NPC.downedMechBoss2 = NPC.downedMechBoss3 = NPC.downedMechBossAny = true;
                NPC.downedPlantBoss = NPC.downedGolemBoss = NPC.downedAncientCultist = true;
                NPC.LunarApocalypseIsUp = true;
                NPC.TowerActiveVortex = NPC.TowerActiveStardust = NPC.TowerActiveNebula = NPC.TowerActiveSolar = true;
            }
            else if (id == "boss-moon-lord")
            {
                NPC.downedMechBoss1 = NPC.downedMechBoss2 = NPC.downedMechBoss3 = NPC.downedMechBossAny = true;
                NPC.downedPlantBoss = NPC.downedGolemBoss = NPC.downedAncientCultist = true;
                NPC.downedTowerSolar = NPC.downedTowerVortex = NPC.downedTowerNebula = NPC.downedTowerStardust = true;
            }
        }

        void ResetActorForFixture(Player p, int x, int y)
        {
            foreach (Item item in p.inventory.Concat(p.armor).Concat(p.miscEquips)) item.TurnToAir(true);
            Array.Clear(p.buffType);
            Array.Clear(p.buffTime);
            p.dead = false;
            p.extraAccessory = false;
            p.ConsumedLifeCrystals = p.ConsumedLifeFruit = p.ConsumedManaCrystals = 0;
            p.statLife = p.statLifeMax = p.statLifeMax2 = 100;
            p.statMana = p.statManaMax = p.statManaMax2 = 20;
            p.selectedItem = 0;
            p.Bottom = new Vector2(x * 16 + 8, y * 16);
            p.velocity = Vector2.Zero;
            owner.dead = false;
        }

        bool EvalWorldCompat(string id)
        {
            object?[] callArgs = [id, null];
            return (bool)worldCompatMethod.Invoke(null, callArgs)!;
        }

        foreach (string cid in bossCases)
        {
            bool[] evils = cid is "boss-plantera" or "boss-golem" or "boss-duke-long" or "boss-empress" or "boss-cultist" or "boss-moon-lord"
                or "boss-pillar-vortex" or "boss-pillar-stardust" or "boss-pillar-nebula" or "boss-pillar-solar"
                ? [false, true]
                : [false];
            foreach (bool crimson in evils)
            {
                SetProgress(cid, crimson);
                string tag = $"{cid}({(crimson ? "crimson" : "corrupt")})";

                // Bind Tests array & index on LiveTest instance so Id, X, Y, LateBoss, CrimsonKit resolve natively.
                object testObj = Activator.CreateInstance(testRecordType, [cid, "combat", "击败测试", "goal", "boss", 0, null, "boss", null, 0, 0, null])!;
                Array testsArr = Array.CreateInstance(testRecordType, 1);
                testsArr.SetValue(testObj, 0);
                Field(lt, "tests", testsArr);
                Field(lt, "index", 0);

                int tx = (int)xProp.GetValue(lt)!;
                int ty = (int)yProp.GetValue(lt)!;
                ResetActorForFixture(actor, tx, ty);

                Check(EvalWorldCompat(cid), $"{tag}: expected WorldProgressCompatible == true");
                prepareBossMethod.Invoke(lt, [actor]);
                actor.Bottom = new Vector2(tx * 16 + 8, ty * 16);

                string? invalid = (string?)checkBossFixtureMethod.Invoke(lt, [actor]);
                Check(invalid == null, $"{tag}: CheckBossFixture mismatch after PrepareBoss: {invalid}");

                // Verify checkpoint/session dirty-rect terrain bounds completely contain the generated arenaBounds.
                object?[] boundsArgs = [0, 0, 0, 0];
                getTerrainBoundsMethod.Invoke(lt, boundsArgs);
                int snapLeft = (int)boundsArgs[0]!, snapRight = (int)boundsArgs[1]!,
                    snapTop = (int)boundsArgs[2]!, snapBottom = (int)boundsArgs[3]!;
                object? ab = arenaBoundsField.GetValue(lt);
                Check(ab != null, $"{tag}: missing arenaBounds after PrepareBoss");
                int abLeft = (int)ab!.GetType().GetProperty("leftX")!.GetValue(ab)!;
                int abRight = (int)ab.GetType().GetProperty("rightX")!.GetValue(ab)!;
                int abTop = (int)ab.GetType().GetProperty("topY")!.GetValue(ab)!;
                int abBottom = (int)ab.GetType().GetProperty("bottomY")!.GetValue(ab)!;
                Check(snapLeft <= abLeft && snapRight >= abRight && snapTop <= abTop && snapBottom >= abBottom,
                    $"{tag}: GetCaseTerrainBounds [{snapLeft}..{snapRight}, {snapTop}..{snapBottom}] does not contain arena [{abLeft}..{abRight}, {abTop}..{abBottom}]");

                // Verify primary weapon (and optional secondary) are natively supported by CombatWeapon & have valid resources.
                Item primary = actor.inventory[0];
                Check(!primary.IsAir, $"{tag}: missing primary weapon");
                object primaryForm = formMethod.Invoke(null, [primary])!;
                Check(primaryForm.ToString() != "None", $"{tag}: primary weapon #{primary.type} unsupported by CombatWeapon.Form");
                object?[] resArgs = [actor, primary, null, 0, 0f, 0, false];
                bool hasRes = (bool)readResourcesMethod.Invoke(null, resArgs)!;
                Check(hasRes, $"{tag}: primary weapon #{primary.type} failed CombatWeapon.ReadResources (missing/invalid ammo?)");

                if (!actor.inventory[1].IsAir)
                {
                    Item sec = actor.inventory[1];
                    object secForm = formMethod.Invoke(null, [sec])!;
                    Check(secForm.ToString() != "None", $"{tag}: secondary weapon #{sec.type} unsupported by CombatWeapon.Form");
                    object?[] secRes = [actor, sec, null, 0, 0f, 0, false];
                    Check((bool)readResourcesMethod.Invoke(null, secRes)!, $"{tag}: secondary weapon #{sec.type} failed ReadResources");
                }

                // Verify healing potion in slot 2.
                Item heal = actor.inventory[2];
                Check(!heal.IsAir && heal.potion && heal.healLife > 0 && heal.stack >= 4,
                    $"{tag}: invalid healing potion in slot 2 (type={heal.type}, heal={heal.healLife}, stack={heal.stack})");

                // Verify accessories: valid accessory items, no duplicates, at most one wing.
                var seenAcc = new HashSet<int>();
                int wingCount = 0;
                actor.ResetEffects();
                for (int s = 0; s < 3; s++)
                {
                    Check(!actor.armor[s].IsAir, $"{tag}: empty armor slot {s}");
                    actor.GrantArmorBenefits(actor.armor[s]);
                }
                for (int s = 3; s < 10; s++)
                {
                    Item acc = actor.armor[s];
                    if (acc.IsAir) continue;
                    Check(acc.accessory, $"{tag}: slot {s} item #{acc.type} is not an accessory");
                    Check(seenAcc.Add(acc.type), $"{tag}: duplicate accessory #{acc.type}");
                    if (acc.wingSlot > 0) wingCount++;
                    actor.ApplyEquipFunctional(acc, false);
                }
                Check(wingCount <= 1, $"{tag}: multiple wings equipped ({wingCount})");
                if (actor.extraAccessory)
                {
                    Check(actor.wingsLogic > 0, $"{tag}: hardmode kit missing active wings");
                    Check(actor.noKnockback, $"{tag}: hardmode kit missing knockback immunity");
                }
                if (cid is "boss-golem" or "boss-duke-long" or "boss-empress" or "boss-cultist" or "boss-moon-lord")
                {
                    var ws = actor.GetWingStats(actor.wingsLogic);
                    Check(ws.HasDownHoverStats, $"{tag}: LateBoss wing slot {actor.wingsLogic} expected hover capability");
                }

                // Simulate day & night passive equipment buffs (e.g., CelestialShell -> BuffID.Werewolf at night)
                // so passive accessory buffs never surprise CheckBossFixture in live dedicated server runs.
                if (actor.wolfAcc && !Terraria.Main.dayTime)
                {
                    actor.AddBuff(BuffID.Werewolf, 180);
                    string? nightInv = (string?)checkBossFixtureMethod.Invoke(lt, [actor]);
                    Check(nightInv == null, $"{tag}: CheckBossFixture rejected native night passive buff (Werewolf): {nightInv}");
                }
                if (actor.accMerman)
                {
                    actor.AddBuff(BuffID.Merfolk, 180);
                    string? waterInv = (string?)checkBossFixtureMethod.Invoke(lt, [actor]);
                    Check(waterInv == null, $"{tag}: CheckBossFixture rejected native water passive buff (Merfolk): {waterInv}");
                }
            }
        }

        // Non-boss battle & event fixture checks (ensures weapons, ammo, mana & accessories stay valid offline).
        foreach (string battleId in new[]
        {
            "melee", "ranged", "throw-star", "minion", "sentry", "whip", "yoyo", "flail",
            "missile", "charge", "channel", "cave-water-fire", "cave-water-volley", "combat-heal-ctrl-dead"
        })
        {
            Terraria.Main.GameMode = GameModeID.Master;
            Terraria.Main.hardMode = true;
            object testObj = Activator.CreateInstance(testRecordType, [battleId, "combat", "攻击测试", "goal", "flat", 360, null, "battle", null, 0, 0, null])!;
            Array testsArr = Array.CreateInstance(testRecordType, 1);
            testsArr.SetValue(testObj, 0);
            Field(lt, "tests", testsArr);
            Field(lt, "index", 0);
            int tx = (int)xProp.GetValue(lt)!;
            int ty = (int)yProp.GetValue(lt)!;
            ResetActorForFixture(actor, tx, ty);
            prepareBattleMethod.Invoke(lt, [actor]);
            Item primary = actor.inventory[0];
            Check(!primary.IsAir, $"{battleId}: missing primary weapon");
            object form = formMethod.Invoke(null, [primary])!;
            Check(form.ToString() != "None", $"{battleId}: weapon #{primary.type} unsupported by CombatWeapon.Form");
            object?[] resArgs = [actor, primary, null, 0, 0f, 0, false];
            Check((bool)readResourcesMethod.Invoke(null, resArgs)!, $"{battleId}: weapon #{primary.type} failed ReadResources");
        }

        // Verify Post-Empress snowball upgrade equips Soaring Insignia (infinite flight) on Cultist & Moon Lord.
        foreach (string insigId in new[] { "boss-cultist", "boss-moon-lord" })
        {
            SetProgress(insigId, crimson: false);
            NPC.downedEmpressOfLight = true;
            object testObj = Activator.CreateInstance(testRecordType, [insigId, "combat", "击败测试", "goal", "boss", 0, null, "boss", null, 0, 0, null])!;
            Array testsArr = Array.CreateInstance(testRecordType, 1);
            testsArr.SetValue(testObj, 0);
            Field(lt, "tests", testsArr);
            Field(lt, "index", 0);
            int tx = (int)xProp.GetValue(lt)!;
            int ty = (int)yProp.GetValue(lt)!;
            ResetActorForFixture(actor, tx, ty);
            prepareBossMethod.Invoke(lt, [actor]);
            actor.Bottom = new Vector2(tx * 16 + 8, ty * 16);
            string? inv = (string?)checkBossFixtureMethod.Invoke(lt, [actor]);
            Check(inv == null && actor.armor[3].type == ItemID.EmpressFlightBooster,
                $"{insigId}(post-empress): expected valid Soaring Insignia kit, got inv={inv}, slot3={actor.armor[3].type}");
        }

        // Verify Post-Duke Tsunami on Vortex Pillar and Post-Vortex Phantasm / Vortex Beater on remaining Pillars.
        {
            SetProgress("boss-pillar-vortex", crimson: false);
            NPC.downedFishron = true;
            NPC.downedEmpressOfLight = true;
            object testObj = Activator.CreateInstance(testRecordType, ["boss-pillar-vortex", "combat", "击败测试", "goal", "boss", 0, null, "boss", null, 0, 0, null])!;
            Array testsArr = Array.CreateInstance(testRecordType, 1);
            testsArr.SetValue(testObj, 0);
            Field(lt, "tests", testsArr);
            Field(lt, "index", 0);
            int tx = (int)xProp.GetValue(lt)!;
            int ty = (int)yProp.GetValue(lt)!;
            ResetActorForFixture(actor, tx, ty);
            prepareBossMethod.Invoke(lt, [actor]);
            actor.Bottom = new Vector2(tx * 16 + 8, ty * 16);
            string? inv = (string?)checkBossFixtureMethod.Invoke(lt, [actor]);
            Check(inv == null && actor.inventory[0].type == ItemID.Tsunami && actor.armor[0].type == ItemID.ShroomiteHeadgear &&
                actor.armor[3].type == ItemID.EmpressFlightBooster,
                $"boss-pillar-vortex(post-duke): expected valid Tsunami + Soaring Insignia kit, got inv={inv}, w={actor.inventory[0].type}");
        }
        foreach (string pilId in new[] { "boss-pillar-stardust", "boss-pillar-nebula", "boss-pillar-solar" })
        {
            SetProgress(pilId, crimson: false);
            NPC.downedFishron = true;
            NPC.downedEmpressOfLight = true;
            NPC.downedTowerVortex = true;
            NPC.TowerActiveVortex = false;
            object testObj = Activator.CreateInstance(testRecordType, [pilId, "combat", "击败测试", "goal", "boss", 0, null, "boss", null, 0, 0, null])!;
            Array testsArr = Array.CreateInstance(testRecordType, 1);
            testsArr.SetValue(testObj, 0);
            Field(lt, "tests", testsArr);
            Field(lt, "index", 0);
            int tx = (int)xProp.GetValue(lt)!;
            int ty = (int)yProp.GetValue(lt)!;
            ResetActorForFixture(actor, tx, ty);
            prepareBossMethod.Invoke(lt, [actor]);
            actor.Bottom = new Vector2(tx * 16 + 8, ty * 16);
            string? inv = (string?)checkBossFixtureMethod.Invoke(lt, [actor]);
            int expectedWeapon = pilId == "boss-pillar-stardust" ? ItemID.Phantasm : ItemID.VortexBeater;
            Check(inv == null && actor.inventory[0].type == expectedWeapon && actor.armor[3].type == ItemID.EmpressFlightBooster,
                $"{pilId}(post-vortex): expected valid weapon #{expectedWeapon} + Soaring Insignia kit, got inv={inv}, w={actor.inventory[0].type}, slot3={actor.armor[3].type}");
        }

        // Strict negative progression checks: ensure cross-progression / already-downed worlds are rejected.
        SetProgress("boss-destroyer", crimson: true);
        Check(!EvalWorldCompat("boss-destroyer"), "boss-destroyer must reject Crimson worlds");
        SetProgress("boss-destroyer", crimson: false);
        NPC.downedMechBossAny = true;
        Check(!EvalWorldCompat("boss-destroyer"), "boss-destroyer must reject post-mech worlds");

        SetProgress("boss-golem", crimson: false);
        NPC.downedPlantBoss = false;
        Check(!EvalWorldCompat("boss-golem"), "boss-golem must reject pre-Plantera worlds");
        SetProgress("boss-golem", crimson: false);
        NPC.downedGolemBoss = true;
        Check(!EvalWorldCompat("boss-golem"), "boss-golem must reject already-downed Golem");

        foreach (string postGolemId in new[] { "boss-duke-long", "boss-empress", "boss-cultist" })
        {
            SetProgress(postGolemId, crimson: false);
            NPC.downedGolemBoss = false;
            Check(!EvalWorldCompat(postGolemId), $"{postGolemId} must reject Pre-Golem worlds (SniperScope/BetsyWings gate)");
        }
        SetProgress("boss-duke-long", crimson: false);
        NPC.downedFishron = true;
        Check(!EvalWorldCompat("boss-duke-long"), "boss-duke-long must reject already-downed Duke");
        SetProgress("boss-empress", crimson: false);
        NPC.downedEmpressOfLight = true;
        Check(!EvalWorldCompat("boss-empress"), "boss-empress must reject already-downed Empress");
        SetProgress("boss-cultist", crimson: false);
        NPC.downedAncientCultist = true;
        Check(!EvalWorldCompat("boss-cultist"), "boss-cultist must reject already-downed Cultist");

        SetProgress("boss-pillar-vortex", crimson: false);
        NPC.LunarApocalypseIsUp = false;
        Check(!EvalWorldCompat("boss-pillar-vortex"), "boss-pillar-vortex must reject worlds without active Lunar Apocalypse");
        SetProgress("boss-pillar-vortex", crimson: false);
        NPC.downedTowerVortex = true;
        Check(!EvalWorldCompat("boss-pillar-vortex"), "boss-pillar-vortex must reject already-downed Vortex Pillar");

        SetProgress("boss-moon-lord", crimson: false);
        NPC.downedTowerVortex = false;
        Check(!EvalWorldCompat("boss-moon-lord"), "boss-moon-lord must reject incomplete 4 Pillars");

        SetProgress("boss-moon-lord", crimson: false);
        NPC.downedMoonlord = true;
        Check(!EvalWorldCompat("boss-moon-lord"), "boss-moon-lord must reject already-downed Moon Lord");
    }
}
