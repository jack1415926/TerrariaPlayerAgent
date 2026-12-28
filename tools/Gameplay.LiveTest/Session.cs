using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.ModLoader.IO;

namespace TerrariaPlayerAgent.Common;

public sealed partial class LiveTest
{
    private static LiveTest? client;
    private string clientCase = "";
    private TagCompound? memory;
    private ulong inputTick;
    private string? boundGoal;
    private string lastStage = "";
    private int samples;
    private string suffix => Environment.GetEnvironmentVariable("TPA_LIVE_RELOAD") == "1" ? "-reload" : "";

    private static object DeliveryInventory(Player p) => new
    {
        bows = Count(p, ItemID.WoodenBow),
        arrows = Count(p, ItemID.WoodenArrow),
        slots = p.inventory.Select((i, slot) => new { slot, i.type, i.stack })
            .Where(i => i.type is ItemID.WoodenBow or ItemID.WoodenArrow).ToArray()
    };

    private void ClientEvent(string kind, object data)
    {
        if (clientCase == "") return;
        File.AppendAllText(PathOf("client-events.jsonl"), JsonSerializer.Serialize(new
        {
            id = clientCase,
            time = DateTime.UtcNow,
            tick = Main.GameUpdateCount,
            kind,
            data
        }) + "\n");
    }

    internal static void Sent(long sequence, string text, bool automatic) =>
        client?.ClientEvent("sent", new { sequence, text, automatic });

    private void Mirror()
    {
        if (clientCase == "" || ticks % (clientCase == "soak-motion" ? 120 : 6) != 0) return;
        if (clientCase == "handoff-msg") ClientEvent("inventory", DeliveryInventory(Main.LocalPlayer));
        var p = Probe.LiveMirror;
        ClientEvent("mirror", new
        {
            serverTick = Probe.LiveTick,
            exists = p != null,
            x = p?.Center.X,
            y = p?.Bottom.Y,
            mount = p?.mount.Type,
            mounted = p?.mount.Active,
            life = Probe.PanelLife,
            mana = Probe.PanelMana,
            max = Probe.PanelMaxLife,
            dead = Probe.PanelDead,
            name = Probe.ActorName,
            role = Probe.MirrorRole.ModeKey,
            activity = Probe.PanelActivity,
            gear = p?.miscEquips.Select(i => i.type).ToArray(),
            armor = p?.armor.Take(3).Select(i => i.type).ToArray(),
            held = p?.HeldItem.type,
            animation = p?.itemAnimation,
            hair = p?.hair,
            hairRgb = Probe.MirrorAppearance.HairColor.ToHex(),
            entities = p == null ? null : Main.projectile.Where(q => q.active && q.owner == p.whoAmI)
                .Take(20).Select(q => new { q.type, q.bobber, q.minion, q.sentry, q.identity }).ToArray()
        });
    }

    private void ResetFixture(Player p)
    {
        // Only after a genuine stop acknowledgement. Clear cached world/receipt state between tests.
        if (Tasks.LatestGoalId != null || Tasks.LiveIntent != "none")
            throw new InvalidOperationException("Previous command still pending after stop");
        Tasks.ClearWorldState();
        memory ??= FacilityMemory.Current.Save();
        FacilityMemory.Current.Restore(memory);
        Main.dayTime = true;
        Main.time = 18000;
        Main.raining = false;
        Main.rainTime = 0;
        // The dependent delivery case uses the real invasion from the preceding banner.
        if (Id != "event-supply") Main.invasionType = Main.invasionSize = 0;
        Main.bloodMoon = Main.eclipse = false;
        foreach (var q in Main.ActiveProjectiles)
            if (q.owner == p.whoAmI || q.hostile && InArena(q.Center)) q.active = false;
        foreach (var n in Main.ActiveNPCs)
            if (!n.friendly && InArena(n.Center)) n.active = false;
        foreach (var i in Main.ActiveItems)
            if (InArena(i.Center)) i.active = false;
        p.mount.Dismount(p);
        Array.Clear(p.buffType);
        Array.Clear(p.buffTime);
        p.immune = false;
        p.immuneTime = 0;
        p.statMana = p.statManaMax = 20;
        p.manaRegenDelay = 0;
        p.direction = 1;
        p.releaseUseItem = true;
        p.itemTime = p.itemAnimation = p.reuseDelay = 0;
        p.ClearBuff(BuffID.PotionSickness);
        boundGoal = null;
        lastStage = "";
        samples = 0;
        received = false;
        inputTick = 0;
    }

    private bool InArena(Microsoft.Xna.Framework.Vector2 point) =>
        Math.Abs(point.X / 16 - X) < 120 && Math.Abs(point.Y / 16 - Y) < 36;

    private void Stage(Player p)
    {
        string? goal = Tasks.CurrentGoalId;
        boundGoal ??= goal;
        bool controls = p.controlLeft || p.controlRight || p.controlJump || p.controlUseItem;
        string stage = $"{goal}/{Tasks.LiveIntent}/{controls}/{Tasks.Activity}";
        if (lastStage != stage && samples++ < 100)
        {
            lastStage = stage;
            Log("stage", new { goal, intent = Tasks.LiveIntent, activity = Tasks.Activity, controls, p.controlLeft, p.controlRight, p.controlJump, p.controlUseItem });
        }
    }

    private bool Receipt(string code, out JsonElement evidence)
    {
        evidence = default;
        if (Tasks.LiveReceipt is not { } receipt || ReferenceEquals(receipt, priorReceipt)) return false;
        var result = JsonSerializer.SerializeToElement(receipt);
        return result.GetProperty("acceptedTick").GetUInt64() >= inputTick &&
            result.GetProperty("id").GetString() == boundGoal && boundGoal != null &&
            result.GetProperty("reasonCode").GetString() == code &&
            result.GetProperty("status").GetString() == "succeeded" &&
            result.TryGetProperty("evidence", out evidence);
    }

    private bool ContainerSettled(Player p)
    {
        if (!Receipt("container_opened", out var e) || e.GetProperty("opened").GetInt32() != 3 ||
           e.GetProperty("consumed").GetInt32() != 3 || e.GetProperty("itemType").GetInt32() != ItemID.WoodenCrate ||
           e.GetProperty("overflow").GetArrayLength() != 0) return false;
        var gains = e.GetProperty("received").EnumerateArray().GroupBy(i => i.GetProperty("Type").GetInt32()).ToArray();
        return gains.Length > 0 && gains.All(g => Count(p, g.Key) == g.Sum(i => i.GetProperty("Stack").GetInt32()));
    }

    private bool PurchaseSettled(Player p) => Receipt("shop_buy_confirmed", out var e) && merchant != null &&
        e.GetProperty("npcSlot").GetInt32() == merchant.whoAmI && e.GetProperty("itemType").GetInt32() == ItemID.Torch &&
        e.GetProperty("completed").GetInt32() == 5 && Coins(p) - 10000 == e.GetProperty("coinsDeltaCopper").GetInt32();

    private object ProfileState(Player p) => new
    {
        actor = ModContent.GetInstance<MultiplayerProfile>().ActorId,
        p.name,
        p.hair,
        hairColor = p.hairColor.PackedValue,
        role = Demo.Role.ModeKey,
        p.ConsumedLifeCrystals,
        p.ConsumedManaCrystals,
        wood = Count(p, ItemID.Wood),
        hook = p.miscEquips[4].type,
        armor = p.armor[0].type,
        station = Main.tile[X + 3, Y - 1].TileType,
        known = FacilityMemory.Current.Known.Any(e => e.Tile.X == X + 3)
    };

    private bool Restart(Player p)
    {
        if (Id != "disk-reload" || age < 60) return false;
        if (p.ConsumedLifeCrystals != 1 || Count(p, ItemID.LifeCrystal) != 0 ||
            p.ConsumedManaCrystals != 1 || !FacilityMemory.Current.Known.Any(e => e.Tile.X == X + 3)) return false;
        if (age >= Case.limit)
        {
            Finish("BLOCKED", "Did not establish pending proposal and grant before saving");
            return true;
        }
        if (conversationStep == 0) Turn("授权从补给箱取最多十个木材", "goal");
        else if (conversationStep == 1 && Tasks.LiveGrant(Main.chest[boxes[0]])) Turn("整理仓库");
        if (conversationStep != 2 || Tasks.LiveIntent != "confirmation" || !Tasks.LiveGrant(Main.chest[boxes[0]])) return true;
        Log("before-exit", new { Tasks.LiveGrantCount, Tasks.LiveIntent, box = Stock(0, ItemID.Wood) });
        Log("checkpoint", ProfileState(p));
        File.WriteAllText(PathOf("checkpoint.json"), JsonSerializer.Serialize(ProfileState(p)));
        phase = "shutdown";
        File.WriteAllText(PathOf("restart"), inputTick.ToString());
        // Same native save-on-exit branch as Main.ExecuteCommand (tML 2026.10.3.1).
        Netplay.SaveOnServerExit = true;
        Netplay.Disconnect = true;
        return true;
    }
}
