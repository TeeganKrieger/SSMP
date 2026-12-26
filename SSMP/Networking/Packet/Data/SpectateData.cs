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

/// <summary>What the display of a player shows: masks, lifeblood, silk, spool and the frame of the crest.</summary>
internal record HudValues(
    ushort Health,
    ushort MaxHealth,
    ushort Blue,
    ushort Silk,
    ushort SilkParts,
    ushort SilkMax,
    bool SpoolBroken,
    string Crest
) {
    public void Write(IPacket packet) {
        packet.Write(Health);
        packet.Write(MaxHealth);
        packet.Write(Blue);
        packet.Write(Silk);
        packet.Write(SilkParts);
        packet.Write(SilkMax);
        packet.Write(SpoolBroken);
        packet.Write(Crest);
    }

    public static HudValues Read(IPacket packet) => new(
        packet.ReadUShort(),
        packet.ReadUShort(),
        packet.ReadUShort(),
        packet.ReadUShort(),
        packet.ReadUShort(),
        packet.ReadUShort(),
        packet.ReadBool(),
        packet.ReadString()
    );

    public static readonly HudValues Empty = new(0, 0, 0, 0, 0, 0, false, "");
}

/// <summary>Client-bound: somebody watches the receiving player, or nobody does any more.</summary>
internal class SpectateHudWantedData : IPacketData {
    /// <inheritdoc />
    public bool IsReliable => true;

    /// <inheritdoc />
    public bool DropReliableDataIfNewerExists => true;

    public bool Wanted { get; set; }

    /// <inheritdoc />
    public void WriteData(IPacket packet) => packet.Write(Wanted);

    /// <inheritdoc />
    public void ReadData(IPacket packet) => Wanted = packet.ReadBool();
}

/// <summary>Server-bound: the display of the sending player, only while somebody watches them.</summary>
internal class SpectateHudData : IPacketData {
    /// <inheritdoc />
    public bool IsReliable => true;

    /// <inheritdoc />
    public bool DropReliableDataIfNewerExists => true;

    public HudValues Values { get; set; } = HudValues.Empty;

    /// <inheritdoc />
    public void WriteData(IPacket packet) => Values.Write(packet);

    /// <inheritdoc />
    public void ReadData(IPacket packet) => Values = HudValues.Read(packet);
}

/// <summary>Client-bound: the display of the watched player.</summary>
internal class SpectateHudViewData : IPacketData {
    /// <inheritdoc />
    public bool IsReliable => true;

    /// <inheritdoc />
    public bool DropReliableDataIfNewerExists => true;

    public ushort Target { get; set; }

    public HudValues Values { get; set; } = HudValues.Empty;

    /// <inheritdoc />
    public void WriteData(IPacket packet) {
        packet.Write(Target);
        Values.Write(packet);
    }

    /// <inheritdoc />
    public void ReadData(IPacket packet) {
        Target = packet.ReadUShort();
        Values = HudValues.Read(packet);
    }
}
