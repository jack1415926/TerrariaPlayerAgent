using Terraria;
using Terraria.ModLoader;

namespace TerrariaPlayerAgent.GameplaySelfCheck;

internal sealed class WarehouseSampleMod : Mod
{
    public override string Name => "WarehouseFixture";
}

internal sealed class SampleModBossSummon : ModItem
{
}

internal sealed class SampleModeSwitch : ModItem
{
    public override bool CanRightClick() => true;
}

internal sealed class RecordingSocket : Terraria.Net.Sockets.TcpSocket, Terraria.Net.Sockets.ISocket
{
    internal List<byte[]> Packets { get; } = [];

    void Terraria.Net.Sockets.ISocket.AsyncSend(byte[] data, int offset, int size,
        Terraria.Net.Sockets.SocketSendCallback callback, object state)
    {
        Packets.Add(data.AsSpan(offset, size).ToArray());
        callback(state);
    }
}

internal sealed class LocalhostTestSocket : Terraria.Net.Sockets.TcpSocket, Terraria.Net.Sockets.ISocket
{
    Terraria.Net.RemoteAddress Terraria.Net.Sockets.ISocket.GetRemoteAddress() =>
        new Terraria.Net.TcpAddress(System.Net.IPAddress.Loopback, 7777);
    void Terraria.Net.Sockets.ISocket.AsyncSend(byte[] data, int offset, int size,
        Terraria.Net.Sockets.SocketSendCallback callback, object state) => callback(state);
}

internal sealed class RecordingLocalhostSocket : Terraria.Net.Sockets.TcpSocket, Terraria.Net.Sockets.ISocket
{
    internal List<byte[]> Packets { get; } = [];
    Terraria.Net.RemoteAddress Terraria.Net.Sockets.ISocket.GetRemoteAddress() =>
        new Terraria.Net.TcpAddress(System.Net.IPAddress.Loopback, 7777);
    void Terraria.Net.Sockets.ISocket.AsyncSend(byte[] data, int offset, int size,
        Terraria.Net.Sockets.SocketSendCallback callback, object state)
    {
        Packets.Add(data.AsSpan(offset, size).ToArray());
        callback(state);
    }
}

internal sealed class RecordingRemoteSocket(string ip) : Terraria.Net.Sockets.TcpSocket, Terraria.Net.Sockets.ISocket
{
    internal List<byte[]> Packets { get; } = [];
    Terraria.Net.RemoteAddress Terraria.Net.Sockets.ISocket.GetRemoteAddress() =>
        new Terraria.Net.TcpAddress(System.Net.IPAddress.Parse(ip), 7777);
    void Terraria.Net.Sockets.ISocket.AsyncSend(byte[] data, int offset, int size,
        Terraria.Net.Sockets.SocketSendCallback callback, object state)
    {
        Packets.Add(data.AsSpan(offset, size).ToArray());
        callback(state);
    }
}

internal sealed class RoleScalingGlobalNpcProbe : GlobalNPC
{
    internal int LastNumPlayers;
    internal float LastBalance;
    internal float LastBossAdjustment;

    internal void Reset()
    {
        LastNumPlayers = -1;
        LastBalance = -1f;
        LastBossAdjustment = -1f;
    }

    public override void ApplyDifficultyAndPlayerScaling(NPC npc, int numPlayers, float balance, float bossAdjustment)
    {
        LastNumPlayers = numPlayers;
        LastBalance = balance;
        LastBossAdjustment = bossAdjustment;
    }
}

internal sealed class WarehouseSample : ModItem
{
    internal int Mark;
    internal static int Calls;
    public override void OnCreated(Terraria.DataStructures.ItemCreationContext context) => Mark = 91;
    internal static void Consume(Recipe recipe, int type, ref int quantity, bool decraft) => quantity = 3;
    internal static void Crafted(Recipe recipe, Item item, List<Item> consumed, Item other) => item.value = 4321;
    internal static void External(Recipe recipe, Item item, List<Item> consumed, Item other) => Calls++;
    public override void SaveData(Terraria.ModLoader.IO.TagCompound tag) => tag["mark"] = Mark;
}
