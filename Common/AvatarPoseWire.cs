using System.IO;

namespace TerrariaPlayerAgent.Common;

internal readonly record struct CorpsePartWire(float X, float Y, float VelocityX, float VelocityY, float Rotation)
{
    internal void Write(BinaryWriter writer)
    {
        writer.Write(X);
        writer.Write(Y);
        writer.Write(VelocityX);
        writer.Write(VelocityY);
        writer.Write(Rotation);
    }

    internal static CorpsePartWire Read(BinaryReader reader) =>
        new(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
}

internal readonly record struct CorpsePoseWire(CorpsePartWire Head, CorpsePartWire Body, CorpsePartWire Legs);
internal readonly record struct SwingPoseWire(float OffsetX, float OffsetY, float Rotation);

// Only dead actors and native swings need extra pose data.
internal readonly record struct AvatarPoseWire(CorpsePoseWire? Corpse, SwingPoseWire? Swing)
{
    internal void Write(BinaryWriter writer)
    {
        if (Corpse is { } corpse)
        {
            writer.Write((byte)1);
            corpse.Head.Write(writer);
            corpse.Body.Write(writer);
            corpse.Legs.Write(writer);
        }
        else if (Swing is { } swing)
        {
            writer.Write((byte)2);
            writer.Write(swing.OffsetX);
            writer.Write(swing.OffsetY);
            writer.Write(swing.Rotation);
        }
        else writer.Write((byte)0);
    }

    internal static AvatarPoseWire Read(BinaryReader reader) => reader.ReadByte() switch
    {
        0 => default,
        1 => new(new CorpsePoseWire(CorpsePartWire.Read(reader), CorpsePartWire.Read(reader),
            CorpsePartWire.Read(reader)), null),
        2 => new(null, new SwingPoseWire(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle())),
        _ => throw new InvalidDataException("Invalid multiplayer avatar pose.")
    };
}
