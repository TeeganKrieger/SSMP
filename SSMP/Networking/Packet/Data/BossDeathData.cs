using System.Collections.Generic;

namespace SSMP.Networking.Packet.Data;

/// <summary>
/// What a <see cref="BossDeathData"/> instance is about.
/// </summary>
internal enum BossDeathKind : byte {
    /// <summary>State of the boss fight of a scene (server to client).</summary>
    Fight = 0,
    /// <summary>The sender started or stopped spectating (client to server).</summary>
    Spectate = 1,
    /// <summary>The fight was reset: load the scene again (server to client).</summary>
    Reload = 2
}

/// <summary>
/// Phase of a boss fight as the death modes see it.
/// </summary>
internal enum BossFightPhase : byte {
    /// <summary>No fight (also: the death modes were turned off).</summary>
    None = 0,
    Running = 1,
    Won = 2,
    Wiped = 3,
    Ended = 4
}

/// <summary>
/// Packet data of the boss fight death modes, in both directions.
/// </summary>
internal class BossDeathData : IPacketData {
    /// <inheritdoc />
    public bool IsReliable => true;

    /// <inheritdoc />
    public bool DropReliableDataIfNewerExists => false;

    public BossDeathKind Kind { get; set; }
    public string Scene { get; set; } = "";
    public BossFightPhase Phase { get; set; }

    /// <summary>Kind Spectate: whether the sender spectates now.</summary>
    public bool Spectating { get; set; }

    /// <summary>Whether the receiver has been inside this fight.</summary>
    public bool Participant { get; set; }

    /// <summary>Whether the receiver may not get back into this fight.</summary>
    public bool LockedOut { get; set; }

    /// <summary>The living members of the fight other than the receiver.</summary>
    public List<ushort> Alive { get; set; } = [];

    /// <summary>The players who are spectating.</summary>
    public List<ushort> Spectators { get; set; } = [];

    public uint Sequence { get; set; }

    /// <inheritdoc />
    public void WriteData(IPacket packet) {
        packet.Write((byte) Kind);
        packet.Write(Scene);
        packet.Write((byte) Phase);
        packet.Write(Spectating);
        packet.Write(Participant);
        packet.Write(LockedOut);
        WriteIds(packet, Alive);
        WriteIds(packet, Spectators);
        packet.Write(Sequence);
    }

    /// <inheritdoc />
    public void ReadData(IPacket packet) {
        Kind = (BossDeathKind) packet.ReadByte();
        Scene = packet.ReadString();
        Phase = (BossFightPhase) packet.ReadByte();
        Spectating = packet.ReadBool();
        Participant = packet.ReadBool();
        LockedOut = packet.ReadBool();
        Alive = ReadIds(packet);
        Spectators = ReadIds(packet);
        Sequence = packet.ReadUInt();
    }

    private static void WriteIds(IPacket packet, List<ushort> ids) {
        var count = (byte) System.Math.Min(ids.Count, byte.MaxValue);
        packet.Write(count);
        for (var i = 0; i < count; i++) {
            packet.Write(ids[i]);
        }
    }

    private static List<ushort> ReadIds(IPacket packet) {
        var count = packet.ReadByte();
        var ids = new List<ushort>(count);
        for (var i = 0; i < count; i++) {
            ids.Add(packet.ReadUShort());
        }

        return ids;
    }
}
