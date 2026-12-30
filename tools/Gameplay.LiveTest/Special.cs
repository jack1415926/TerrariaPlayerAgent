using System;
using System.Linq;
using System.Text.Json;
using Terraria;
using Terraria.ID;

namespace TerrariaPlayerAgent.Common;

public sealed partial class MultiplayerTasks
{
    internal object? TriggerReceipt(string? id) => planReceipt is { } r && r.Goal.id == id &&
        r.Goal.Plan?.Trigger != null ? r.Evidence : null;
    internal bool Fighting(int type) => combatSession.Local != null && combatSession.Resolve()?.type == type;
}

public sealed partial class LiveTest
{
    private int specialBoss, ingredient;
    private NPC? originalGuide, wild;
    private bool preparedTrigger;
    private int oldSun, oldMoon;

    private void PrepareSpecial(Player p)
    {
        preparedTrigger = false;
        originalGuide = wild = null;
        (specialBoss, ingredient) = Case.setup switch
        {
            "duke" => (NPCID.DukeFishron, ItemID.TruffleWorm),
            "queen" => (NPCID.HallowBoss, ItemID.EmpressButterfly),
            "wall" => (NPCID.WallofFlesh, ItemID.GuideVoodooDoll),
            "altar" => (NPCID.Golem, ItemID.LihzahrdPowerCell),
            _ => (0, 0)
        };
        if (specialBoss != 0 && NPC.AnyNPCs(specialBoss)) throw new InvalidOperationException("Target already exists");
        oldDay = Main.dayTime;
        oldTime = Main.time;
        oldSun = Main.sundialCooldown;
        oldMoon = Main.moondialCooldown;
        if (Case.setup is "sun" or "moon" && (Main.fastForwardTimeToDawn || Main.fastForwardTimeToDusk))
            throw new InvalidOperationException("World already accelerating");
        preparedTrigger = true;
        Main.dayTime = Case.setup is not ("queen" or "capture");
        Main.time = 1200;
        if (ingredient > 0) p.inventory[Case.setup == "duke" ? 54 : 1] = new Item(ingredient, 2);
        switch (Case.setup)
        {
            case "duke":
                p.inventory[0] = new Item(ItemID.GoldenFishingRod);
                for (int x = X + 4; x < X + 90; x++)
                for (int y = Y; y < Y + 18; y++)
                {
                    Tile t = Main.tile[x,y];
                    t.ClearEverything();
                    t.LiquidType = LiquidID.Water;
                    t.LiquidAmount = 255;
                }
                break;
            case "capture":
            case "queen":
                p.inventory[0] = new Item(ItemID.IronBroadsword);
                p.inventory[2] = new Item(ItemID.Handgun);
                p.inventory[54] = new Item(ItemID.MusketBall, 25);
                for (int x = X - 20; x < X + 30; x++)
                for (int y = Y; y < Y + 15; y++) Main.tile[x,y].ResetToType(TileID.Pearlstone);
                if (Case.setup == "capture")
                {
                    p.inventory[0] = new Item(ItemID.BugNet);
                    p.inventory[2].TurnToAir();
                    int id = NPC.NewNPC(new Terraria.DataStructures.EntitySource_Misc("LiveTest"), (int)p.Center.X + 22,
                        (int)p.Center.Y, NPCID.EmpressButterfly);
                    if (id >= Main.maxNPCs) throw new InvalidOperationException("No critter slot");
                    wild = Main.npc[id];
                }
                break;
            case "wall":
                originalGuide = Main.npc.FirstOrDefault(n => n.active && n.type == NPCID.Guide);
                if (originalGuide == null) throw new InvalidOperationException("Requires a living Guide in the copied world");
                for (int x = X + 2; x <= X + 5; x++)
                for (int y = Y; y <= Y + 3; y++)
                {
                    Tile t = Main.tile[x,y];
                    t.ClearEverything();
                    t.LiquidType = LiquidID.Lava;
                    t.LiquidAmount = 255;
                }
                break;
            default:
                if (Case.setup == "altar" && (!Main.hardMode || !NPC.downedPlantBoss))
                    throw new InvalidOperationException("Requires an existing post-Plantera test world");
                if (!WorldGen.PlaceObject(X + 3, TargetY, Case.setup == "altar" ? TileID.LihzahrdAltar :
                    Case.setup == "sun" ? TileID.Sundial : TileID.Moondial, mute: true))
                    throw new InvalidOperationException("Cannot place trigger");
                break;
        }
    }

    private bool ObserveSpecial(Player p)
    {
        NoteWorkGoal();
        if (Case.setup == "capture")
        {
            if (Receipt("catch_received", out _) && Count(p, ItemID.EmpressButterfly) == 1 &&
                !NPC.AnyNPCs(NPCID.HallowBoss) && !confirmed) Pass();
            else if (age >= Case.limit || age > 60 && Tasks.CurrentGoalId == null)
                Finish("FAIL", "No capture receipt or unexpected boss");
            return true;
        }
        if (Tasks.TriggerReceipt(workId) is { } receipt)
        {
            Log("special-receipt", receipt);
            var evidence = JsonSerializer.SerializeToElement(receipt);
            bool ok = confirmed && confirmations == 1 && Field(evidence, "status") == "succeeded";
            if (specialBoss != 0)
                ok &= NPC.AnyNPCs(specialBoss) && Count(p, ingredient) == 1 &&
                    (originalGuide == null || !originalGuide.active || originalGuide.life <= 0) &&
                    (Case.setup != "queen" || Tasks.Fighting(specialBoss));
            else ok &= Case.setup == "sun" ? Main.fastForwardTimeToDawn && Main.sundialCooldown > 0 :
                Main.fastForwardTimeToDusk && Main.moondialCooldown > 0;
            if (ok) Pass(); else Finish("FAIL", "Trigger, inventory or handoff evidence mismatch");
        }
        else if (age > 90 && !confirmed && Tasks.LiveIntent == "none") Finish("FAIL", "No scoped trigger proposal");
        else if (age >= Case.limit) Finish("TIMEOUT", "No bound parent receipt");
        return true;
    }

    private void EndSpecial()
    {
        if (!preparedTrigger) return;
        if (wild is { active: true, type: NPCID.EmpressButterfly }) wild.active = false;
        if (Case.setup is "sun" or "moon")
        {
            // Restore the isolated fixture only after recording the native result.
            Main.fastForwardTimeToDawn = Main.fastForwardTimeToDusk = false;
            Main.sundialCooldown = oldSun;
            Main.moondialCooldown = oldMoon;
        }
        Main.dayTime = oldDay;
        Main.time = oldTime;
        if (specialBoss == 0) return;
        foreach (NPC n in Main.ActiveNPCs)
            if (n.type == specialBoss) n.active = false;
    }
}
