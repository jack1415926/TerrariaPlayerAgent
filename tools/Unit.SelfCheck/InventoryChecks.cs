using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Terraria;
using Terraria.ModLoader;
using TerrariaPlayerAgent.Common;

namespace TerrariaPlayerAgent.UnitSelfCheck;

// Offline wire-format and starting-inventory checks using the local TerrariaShim.
internal static class InventoryChecks
{
    public static void Run(CheckRunner r)
    {
        RoundTrip(r, 0, 3507, 0, 1);
        RoundTrip(r, 49, 3509, 82, 999);
        RoundTrip(r, 0, 0, 0, 0);
        RoundTrip(r, 255, short.MaxValue, 255, short.MaxValue);

        var truncated = new MemoryStream(new byte[] { 7, 0 });
        using (var reader = new BinaryReader(truncated))
            r.Check("truncated held-item payload is rejected", ThrowsEndOfStream(() => HeldItemWire.Read(reader)));

        CheckWireCompatibility(r);
        CheckAvatarPose(r);
        CheckStartingInventoryApply(r);
        CheckStartingInventoryFailure(r);
        CheckStartingInventoryExtension(r);
    }

    private static void CheckWireCompatibility(CheckRunner r)
    {
        var buffer = new MemoryStream();
        using (var writer = new BinaryWriter(buffer, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            new HeldItemWire(7, 3506, 12, 3).Write(writer);
            writer.Write((byte)0xAA);
        }
        r.Check("wire keeps 6-byte slot/type/prefix/stack layout",
            buffer.Length == 7 && BitConverter.ToString(buffer.ToArray(), 0, 6).Replace("-", "") == "07B20D0C0300");
        buffer.Position = 0;
        using var reader = new BinaryReader(buffer);
        HeldItemWire read = HeldItemWire.Read(reader);
        r.Check("wire reads six bytes and leaves trailing data intact",
            read.Slot == 7 && read.Type == 3506 && read.Prefix == 12 && read.Stack == 3 &&
            buffer.Position == 6 && reader.ReadByte() == 0xAA);
    }

    private static void CheckAvatarPose(CheckRunner r)
    {
        var head = new CorpsePartWire(1, 2, -3, -4, 0.5f);
        var body = new CorpsePartWire(6, 7, 8, 9, -0.5f);
        var legs = new CorpsePartWire(10, -11, 12, -13, 1.5f);
        var poses = new (string Label, AvatarPoseWire Pose, int Bytes)[]
        {
            ("idle", default, 1),
            ("swing", new(null, new SwingPoseWire(12, -4, 0.75f)), 13),
            ("corpse", new(new CorpsePoseWire(head, body, legs), null), 61)
        };
        foreach (var (label, pose, bytes) in poses)
        {
            using var buffer = new MemoryStream();
            using (var writer = new BinaryWriter(buffer, System.Text.Encoding.UTF8, leaveOpen: true))
            {
                pose.Write(writer);
                writer.Write((byte)0xAA);
            }
            buffer.Position = 0;
            using var reader = new BinaryReader(buffer);
            r.Check($"{label} avatar pose round-trips and leaves later fields intact",
                AvatarPoseWire.Read(reader) == pose && buffer.Position == bytes && reader.ReadByte() == 0xAA);
        }
    }

    private static void CheckStartingInventoryApply(CheckRunner r)
    {
        ResetLoader();
        var player = new Player();
        Exception? failure = StartingInventory.TryApply(player);
        r.Check("classic apply succeeds with three tools in slot 0",
            failure == null && OccupiedTypes(player) == "3507,3509,3506" && player.selectedItem == 0);
        r.Check("apply invokes loader hooks once and rolls -1 prefixes",
            PlayerLoader.GetStartingItemsCalls == 1 && PlayerLoader.SetStartInventoryCalls == 1 &&
            string.Join(";", PlayerLoader.PrefixCalls.Select(call => $"{call.Type}:{call.Prefix}")) ==
            "3507:-1;3509:-1;3506:-1");
    }

    private static void CheckStartingInventoryFailure(CheckRunner r)
    {
        ResetLoader();
        PlayerLoader.GetStartingItemsHook = (_, _, _) => throw new InvalidOperationException("injected");
        var player = new Player();
        Exception? failure = StartingInventory.TryApply(player);
        r.Check("failed apply reports exception without partial items",
            failure is InvalidOperationException && OccupiedTypes(player) == "" && player.selectedItem == 0);
    }

    private static void CheckStartingInventoryExtension(CheckRunner r)
    {
        ResetLoader();
        PlayerLoader.GetStartingItemsHook = (_, vanilla, _) =>
        {
            var items = new List<Item>(vanilla);
            var extra = new Item();
            extra.SetDefaults(24);
            items.Add(extra);
            return items;
        };
        var player = new Player();
        Exception? failure = StartingInventory.TryApply(player);
        r.Check("mod starting item is kept", failure == null && player.inventory[3].type == 24);
    }

    private static void ResetLoader()
    {
        PlayerLoader.GetStartingItemsHook = null;
        PlayerLoader.PrefixCalls.Clear();
        PlayerLoader.GetStartingItemsCalls = 0;
        PlayerLoader.SetStartInventoryCalls = 0;
    }

    private static string OccupiedTypes(Player player) =>
        string.Join(",", player.inventory.Where(item => !item.IsAir).Select(item => item.type));

    private static void RoundTrip(CheckRunner r, int slot, int type, int prefix, int stack)
    {
        var buffer = new MemoryStream();
        using (var writer = new BinaryWriter(buffer, System.Text.Encoding.UTF8, leaveOpen: true))
            new HeldItemWire(slot, type, prefix, stack).Write(writer);
        buffer.Position = 0;
        using var reader = new BinaryReader(buffer);
        HeldItemWire read = HeldItemWire.Read(reader);
        r.Check($"held-item roundtrip ({slot},{type},{prefix},{stack})",
            read.Slot == slot && read.Type == type && read.Prefix == prefix && read.Stack == stack);
    }

    private static bool ThrowsEndOfStream(Action action)
    {
        try { action(); return false; }
        catch (EndOfStreamException) { return true; }
    }
}
