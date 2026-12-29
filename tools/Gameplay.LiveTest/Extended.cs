using System;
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
    private int extStep, extDropSlot = -1;
    private bool extTeamChanged;
    private NPC? extNpc;

    private void PrepareExtended(Player p)
    {
        extStep = 0;
        extDropSlot = -1;
        extTeamChanged = false;
        if (extNpc != null && ReferenceEquals(extNpc, Main.npc[extNpc.whoAmI])) extNpc.active = false;
        extNpc = null;

        switch (Id)
        {
            case "assist-mode-readonly":
            case "assist-supply-arrows":
                if (!WorldGen.PlaceObject(X - 2, TargetY, TileID.WorkBenches, mute: true))
                    throw new InvalidOperationException("No workbench");
                p.inventory[0] = new Item(ItemID.WoodenBow);
                p.inventory[1] = new Item(ItemID.Wood, 10);
                p.inventory[2] = new Item(ItemID.StoneBlock, 10);
                PlaceControllerNear(4);
                break;
            case "assist-sort-chest":
                Box(3, "箭箱", 0);
                Main.chest[boxes[0]].item[2] = new Item(ItemID.Wood, 4);
                Main.chest[boxes[0]].item[5] = new Item(ItemID.Wood, 6);
                Box(-4, "备用箱", 0);
                Main.chest[boxes[1]].item[1] = new Item(ItemID.Wood, 10);
                PlaceControllerNear(5);
                break;
            case "prep-wood-sword-local":
                if (!WorldGen.PlaceObject(X - 2, TargetY, TileID.WorkBenches, mute: true))
                    throw new InvalidOperationException("No workbench");
                p.inventory[0] = new Item(ItemID.Wood, 20);
                break;
            case "prep-already-have":
                if (!WorldGen.PlaceObject(X - 2, TargetY, TileID.WorkBenches, mute: true))
                    throw new InvalidOperationException("No workbench");
                p.inventory[0] = new Item(ItemID.WoodenSword);
                p.inventory[1] = new Item(ItemID.Wood, 20);
                break;
            case "prep-buy-and-craft":
            {
                int slot = NPC.NewNPC(new EntitySource_Misc("LiveTest"), (X + 6) * 16, Y * 16, NPCID.Merchant);
                if (slot >= Main.maxNPCs) throw new InvalidOperationException("No merchant slot");
                extNpc = Main.npc[slot];
                p.inventory[0] = new Item(ItemID.SilverCoin, 1);
                p.inventory[1] = new Item(ItemID.Wood, 5);
                p.inventory[2] = new Item(ItemID.Gel, 5);
                break;
            }
            case "shop-sell":
            {
                int slot = NPC.NewNPC(new EntitySource_Misc("LiveTest"), (X + 6) * 16, Y * 16, NPCID.Merchant);
                if (slot >= Main.maxNPCs) throw new InvalidOperationException("No merchant slot");
                extNpc = Main.npc[slot];
                p.inventory[0] = new Item(ItemID.WoodenSword);
                p.inventory[1] = new Item(ItemID.WoodenSword);
                p.inventory[2] = new Item(ItemID.WoodenSword);
                p.inventory[3] = new Item(ItemID.WoodenSword) { favorited = true };
                break;
            }
            case "shop-wrong-npc":
            {
                int slot = NPC.NewNPC(new EntitySource_Misc("LiveTest"), (X + 6) * 16, Y * 16, NPCID.Nurse);
                if (slot >= Main.maxNPCs) throw new InvalidOperationException("No nurse slot");
                extNpc = Main.npc[slot];
                p.inventory[0] = new Item(ItemID.GoldCoin, 1);
                break;
            }
            case "container-boss-bag":
                p.inventory[0] = new Item(ItemID.EyeOfCthulhuBossBag, 1);
                break;
            case "container-lockbox-denied":
                p.inventory[0] = new Item(ItemID.LockBox, 1);
                break;
            case "container-overflow":
                p.inventory[0] = new Item(ItemID.EyeOfCthulhuBossBag, 2);
                for (int i = 1; i < 50; i++) p.inventory[i] = new Item(ItemID.WoodenSword);
                break;
            case "teleport-mirror":
                p.inventory[0] = new Item(ItemID.MagicMirror, 1);
                break;
            case "teleport-shellphone":
                p.inventory[0] = new Item(ItemID.Shellphone, 1);
                break;
            case "teleport-conch-offer":
                p.inventory[0] = new Item(ItemID.DemonConch, 1);
                break;
            case "teleport-wormhole":
                p.inventory[0] = new Item(ItemID.WormholePotion, 2);
                runner = Main.player[Probe.ControllerSlot];
                originalOwner = runner.position;
                ownerStart = new Vector2((X + 40) * 16 + 8, Y * 16);
                NetMessage.SendTileSquare(runner.whoAmI, X - 5, Y - 12, 60, 20);
                RepositionController(runner, ownerStart - new Vector2(runner.width * .5f, runner.height));
                runner.team = 0;
                p.team = 0;
                extTeamChanged = true;
                break;
            case "engineer-recycle":
            {
                p.inventory[0] = new Item(ItemID.CopperPickaxe);
                var tracker = ModContent.GetInstance<TemporaryFacilities>();
                string token = Probe.ControllerToken ?? throw new InvalidOperationException("Missing controller token");
                for (int dx = 2; dx <= 4; dx++)
                {
                    Tile t = Main.tile[X + dx, Y - 2];
                    t.ResetToType(TileID.Platforms);
                }
                tracker.RecordPlaced(new Point(X + 2, Y - 2), TileID.Platforms, ItemID.WoodPlatform, 0, "live-recycle", token);
                tracker.RecordPlaced(new Point(X + 3, Y - 2), TileID.Platforms, ItemID.WoodPlatform, 0, "live-recycle", token);
                Tile wired = Main.tile[X + 3, Y - 2];
                wired.RedWire = true; // Simulate player wiring on temp platform -> must skip
                break;
            }
            case "pickup-drop":
            {
                int slot = Item.NewItem(new EntitySource_Misc("LiveTest"), new Vector2((X + 5) * 16, (Y - 1) * 16), 16, 16, ItemID.Wood, 12, noBroadcast: false);
                if (slot < 0 || slot >= Main.maxItems) throw new InvalidOperationException("No item slot for drop");
                Item drop = Main.item[slot];
                drop.velocity = Vector2.Zero;
                drop.noGrabDelay = 0;
                drop.playerIndexTheItemIsReservedFor = p.whoAmI;
                extDropSlot = slot;
                break;
            }
        }
    }

    private bool ObserveExtended(Player p)
    {
        NoteWorkGoal();
        switch (Id)
        {
            case "assist-mode-readonly":
                if (extStep == 0 && age >= 120)
                {
                    if (Count(p, ItemID.WoodenArrow) != 0 || Count(p, ItemID.Wood) != 10 || Tasks.CurrentGoalId != null)
                    { Finish("FAIL", "Assist mode consumed materials or started goal without grant"); return true; }
                    extStep = 1;
                    Send("message", "自主诊断");
                }
                if (extStep == 1 && age >= 160)
                {
                    if (replies.Contains("自主协助") && replies.Contains("待用授权：无") && Count(p, ItemID.WoodenArrow) == 0)
                        Pass();
                    else Finish("FAIL", "Missing expected read-only assistance status");
                    return true;
                }
                return WaitFor($"assist-readonly: step={extStep}, age={age}, arrows={Count(p, ItemID.WoodenArrow)}");

            case "assist-supply-arrows":
                if (extStep == 0 && age >= 25 && replies.Contains("自主协助"))
                {
                    extStep = 1;
                    Send("message", "自主授权 补箭");
                    return WaitFor("assist-supply: sent grant");
                }
                if (extStep == 1 && Count(p, ItemID.WoodenArrow) == 100 && Count(p, ItemID.Wood) == 6 &&
                    Count(p, ItemID.StoneBlock) == 6 && Tasks.CurrentGoalId == null)
                {
                    Pass();
                    return true;
                }
                return WaitFor($"assist-supply: step={extStep}, arrows={Count(p, ItemID.WoodenArrow)}, wood={Count(p, ItemID.Wood)}, goal={Tasks.CurrentGoalId ?? "none"}");

            case "assist-sort-chest":
                TrackProposal();
                if (extStep == 0 && age >= 25 && replies.Contains("自主协助"))
                {
                    extStep = 1;
                    Send("message", "自主授权 整理 箭箱");
                    return WaitFor("assist-sort: sent grant");
                }
                if (extStep == 1 && !confirmed && Tasks.LiveIntent == "confirmation" && age >= 50)
                {
                    confirmed = true;
                    extStep = 2;
                    Send("message", "确认");
                    return WaitFor("assist-sort: sent confirmation");
                }
                if (extStep == 2 && Tasks.CurrentGoalId == null && Tasks.LiveIntent == "none")
                {
                    var box0 = Main.chest[boxes[0]].item;
                    var box1 = Main.chest[boxes[1]].item;
                    int nonEmpty0 = box0.Count(i => !i.IsAir);
                    if (Stock(0, ItemID.Wood) == 10 && nonEmpty0 == 1 && box1[1].type == ItemID.Wood && box1[1].stack == 10)
                    { Pass(); return true; }
                }
                return WaitFor($"assist-sort: step={extStep}, intent={Tasks.LiveIntent}, goal={Tasks.CurrentGoalId ?? "none"}, stock0={Stock(0, ItemID.Wood)}");

            case "prep-wood-sword-local":
                if (proposals > 0 || confirmations > 0) { Finish("FAIL", "Unexpected confirmation on local preparation"); return true; }
                if (Count(p, ItemID.WoodenSword) == 1 && Count(p, ItemID.Wood) == 13 && Tasks.CurrentGoalId == null && age >= 20)
                { Pass(); return true; }
                return WaitFor($"prep-local: sword={Count(p, ItemID.WoodenSword)}, wood={Count(p, ItemID.Wood)}, goal={Tasks.CurrentGoalId ?? "none"}");

            case "prep-already-have":
                if (proposals > 0 || confirmations > 0) { Finish("FAIL", "Unexpected confirmation when item already present"); return true; }
                if (age >= 60 && Tasks.CurrentGoalId == null)
                {
                    if (Count(p, ItemID.WoodenSword) == 1 && Count(p, ItemID.Wood) == 20) Pass();
                    else Finish("FAIL", "Consumed materials despite already having target");
                    return true;
                }
                return WaitFor($"prep-already: sword={Count(p, ItemID.WoodenSword)}, wood={Count(p, ItemID.Wood)}");

            case "prep-buy-and-craft":
                if (AutoConfirm(p)) return true;
                if (confirmed && Tasks.CurrentGoalId == null && Count(p, ItemID.Torch) >= 5 && Coins(p) < 100 && Count(p, ItemID.Gel) < 5)
                { Pass(); return true; }
                return WaitFor($"prep-buy-craft: confirmed={confirmed}, torches={Count(p, ItemID.Torch)}, coins={Coins(p)}, gel={Count(p, ItemID.Gel)}, goal={Tasks.CurrentGoalId ?? "none"}");

            case "shop-sell":
                if (AutoConfirm(p)) return true;
                if (confirmed && Tasks.CurrentGoalId == null && Count(p, ItemID.WoodenSword) == 1 &&
                    p.inventory[3].type == ItemID.WoodenSword && p.inventory[3].favorited && Coins(p) > 0)
                { Pass(); return true; }
                return WaitFor($"shop-sell: confirmed={confirmed}, swords={Count(p, ItemID.WoodenSword)}, coins={Coins(p)}, fav={p.inventory[3].favorited}");

            case "shop-wrong-npc":
                if (age >= 45)
                {
                    if (accepted == false && Coins(p) == 10000 && Count(p, ItemID.Torch) == 0) Pass();
                    else Finish("FAIL", "Expected refusal when buying from Nurse");
                    return true;
                }
                return WaitFor($"shop-wrong-npc: accepted={accepted}");

            case "container-boss-bag":
                if (AutoConfirm(p)) return true;
                if (confirmed && Tasks.CurrentGoalId == null && Count(p, ItemID.EyeOfCthulhuBossBag) == 0 &&
                    Receipt("container_opened", out var bagEv) && Number(bagEv, "consumed") == 1 &&
                    p.inventory.Take(50).Count(i => !i.IsAir) >= 2)
                { Pass(); return true; }
                return WaitFor($"boss-bag: confirmed={confirmed}, bags={Count(p, ItemID.EyeOfCthulhuBossBag)}, goal={Tasks.CurrentGoalId ?? "none"}");

            case "container-lockbox-denied":
                if (age >= 45)
                {
                    if (accepted == false && Count(p, ItemID.LockBox) == 1 && replies.Contains("金钥匙")) Pass();
                    else Finish("FAIL", "Expected golden key refusal for LockBox");
                    return true;
                }
                return WaitFor($"lockbox: accepted={accepted}");

            case "container-overflow":
                if (Tasks.CurrentGoalId == null && Count(p, ItemID.EyeOfCthulhuBossBag) == 1 &&
                    Receipt("container_opened", out var ovEv) && Number(ovEv, "consumed") == 1 &&
                    ovEv.TryGetProperty("overflow", out var ovArr) && ovArr.GetArrayLength() > 0)
                { Pass(); return true; }
                return WaitFor($"overflow: bags={Count(p, ItemID.EyeOfCthulhuBossBag)}, goal={Tasks.CurrentGoalId ?? "none"}");

            case "teleport-mirror":
                if (Count(p, ItemID.MagicMirror) == 1 && Math.Abs(p.Center.X / 16 - Main.spawnTileX) < 10 &&
                    Math.Abs(p.Bottom.Y / 16 - Main.spawnTileY) < 10 && age >= 20)
                { Pass(); return true; }
                return WaitFor($"mirror: pos=({p.Center.X / 16:F1},{p.Bottom.Y / 16:F1}) vs spawn=({Main.spawnTileX},{Main.spawnTileY})");

            case "teleport-shellphone":
                if (age >= 20 && accepted == true && p.inventory[0].type == ItemID.ShellphoneOcean && replies.Contains("海洋"))
                { Pass(); return true; }
                return WaitFor($"shellphone: accepted={accepted}, item={p.inventory[0].type}");

            case "teleport-conch-offer":
            {
                bool asking = TrackProposal();
                if (age >= 45)
                {
                    if (asking && proposals == 1 && confirmations == 0 && Count(p, ItemID.DemonConch) == 1 &&
                        Math.Abs(p.Center.X - start) < 16)
                        Pass();
                    else Finish("FAIL", "Expected confirmation offer without teleporting");
                    return true;
                }
                return WaitFor($"conch-offer: asking={asking}, proposals={proposals}");
            }

            case "teleport-wormhole":
                if (extStep == 0 && age >= 30)
                {
                    if (accepted != false || !replies.Contains("同一队伍") || Count(p, ItemID.WormholePotion) != 2 || Math.Abs(p.Center.X - start) > 16)
                    { Finish("FAIL", "Expected no-team wormhole refusal"); return true; }
                    extStep = 1;
                    Controller.team = 1;
                    p.team = 1;
                    NetMessage.SendData(MessageID.PlayerTeam, -1, -1, null, Controller.whoAmI);
                    Send("goal", "使用虫洞药水");
                    return WaitFor("wormhole: sent same-team request");
                }
                if (extStep == 1 && Count(p, ItemID.WormholePotion) == 1 && runner != null &&
                    Vector2.Distance(p.Center, runner.Center) < 96)
                { Pass(); return true; }
                return WaitFor($"wormhole: step={extStep}, potions={Count(p, ItemID.WormholePotion)}, dist={(runner == null ? -1 : Vector2.Distance(p.Center, runner.Center)):F1}");

            case "engineer-recycle":
                if (Tasks.CurrentGoalId == null && age >= 30 && WorkReceipt() is { ValueKind: JsonValueKind.Object } rec &&
                    Field(rec, "status") == "succeeded")
                {
                    bool recycled = !Main.tile[X + 2, Y - 2].HasTile;
                    bool wiredKept = Main.tile[X + 3, Y - 2].HasTile && Main.tile[X + 3, Y - 2].RedWire;
                    bool existingKept = Main.tile[X + 4, Y - 2].HasTile && Main.tile[X + 4, Y - 2].TileType == TileID.Platforms;
                    if (recycled && wiredKept && existingKept) Pass();
                    else Finish("FAIL", $"Recycle check mismatch: recycled={recycled}, wiredKept={wiredKept}, existingKept={existingKept}");
                    return true;
                }
                return WaitFor($"recycle: goal={Tasks.CurrentGoalId ?? "none"}, tile2={Main.tile[X + 2, Y - 2].HasTile}");

            case "pickup-drop":
                if (Tasks.CurrentGoalId == null && Count(p, ItemID.Wood) == 12 && Dropped(ItemID.Wood) == 0 &&
                    WorkReceipt() is { ValueKind: JsonValueKind.Object } pickRec && Field(pickRec, "status") == "succeeded")
                { Pass(); return true; }
                return WaitFor($"pickup-drop: wood={Count(p, ItemID.Wood)}, ground={Dropped(ItemID.Wood)}, goal={Tasks.CurrentGoalId ?? "none"}");
        }
        return false;
    }

    private void PlaceControllerNear(int tileOffset)
    {
        runner = Main.player[Probe.ControllerSlot];
        originalOwner = runner.position;
        ownerStart = new Vector2((X + tileOffset) * 16 + 8, Y * 16);
        NetMessage.SendTileSquare(runner.whoAmI, X - 6, Y - 10, 24, 16);
        RepositionController(runner, ownerStart - new Vector2(runner.width * .5f, runner.height));
    }

    private void EndExtended()
    {
        if (Id == "engineer-recycle")
        {
            var tracker = ModContent.GetInstance<TemporaryFacilities>();
            tracker.Forget(new Point(X + 2, Y - 2));
            tracker.Forget(new Point(X + 3, Y - 2));
        }
        if (extNpc != null && ReferenceEquals(extNpc, Main.npc[extNpc.whoAmI])) extNpc.active = false;
        extNpc = null;
        if (extDropSlot >= 0 && extDropSlot < Main.maxItems) Main.item[extDropSlot].active = false;
        extDropSlot = -1;
        if (extTeamChanged)
        {
            if (Probe.ControllerValid)
            {
                Controller.team = 0;
                NetMessage.SendData(MessageID.PlayerTeam, -1, -1, null, Controller.whoAmI);
            }
            if (Demo.Actor is { } p) p.team = 0;
            extTeamChanged = false;
        }
    }
}
