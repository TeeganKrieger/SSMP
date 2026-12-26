// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

namespace SSMP.Networking.Packet.Data;

/// <summary>
/// Server-bound: the sending player watches others anywhere in the world, or stops. Holds the whole state, so only the
/// newest one counts.
/// </summary>
internal class SpectateData : IPacketData {
    /// <inheritdoc />
    public bool IsReliable => true;

    /// <inheritdoc />
    public bool DropReliableDataIfNewerExists => true;

    public bool Active { get; set; }

    public bool HasTarget { get; set; }

    /// <summary>The watched player.</summary>
    public ushort Target { get; set; }

    /// <summary>The room that is loaded for watching, empty while there is none.</summary>
    public string Loaded { get; set; } = "";

    /// <summary>Counted up with every load, so that the same room loaded again is told what is in it.</summary>
    public ushort Load { get; set; }

    /// <summary>Whether the game has the room fresh and needs to be told who and what is in it.</summary>
    public bool NeedsRoom { get; set; }

    /// <inheritdoc />
    public void WriteData(IPacket packet) {
        packet.Write(Active);
        packet.Write(HasTarget);
        packet.Write(Target);
        packet.Write(Loaded);
        packet.Write(Load);
        packet.Write(NeedsRoom);
    }

    /// <inheritdoc />
    public void ReadData(IPacket packet) {
        Active = packet.ReadBool();
        HasTarget = packet.ReadBool();
        Target = packet.ReadUShort();
        Loaded = packet.ReadString();
        Load = packet.ReadUShort();
        NeedsRoom = packet.ReadBool();
    }
}

/// <summary>
/// Client-bound: where the watched player is.
/// </summary>
internal class SpectateViewData : IPacketData {
    /// <inheritdoc />
    public bool IsReliable => true;

    /// <inheritdoc />
    public bool DropReliableDataIfNewerExists => true;

    public ushort Target { get; set; }

    /// <summary>The room of the watched player, empty between rooms and in cutscenes.</summary>
    public string Scene { get; set; } = "";

    /// <summary>
    /// Counted up with every room the watched player enters: a change in the same room means that they left and came
    /// back, even if that was never seen.
    /// </summary>
    public ushort Visit { get; set; }

    /// <inheritdoc />
    public void WriteData(IPacket packet) {
        packet.Write(Target);
        packet.Write(Scene);
        packet.Write(Visit);
    }

    /// <inheritdoc />
    public void ReadData(IPacket packet) {
        Target = packet.ReadUShort();
        Scene = packet.ReadString();
        Visit = packet.ReadUShort();
    }
}
