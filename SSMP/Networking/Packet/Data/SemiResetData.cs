// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

namespace SSMP.Networking.Packet.Data;

/// <summary>
/// Packet data for a bench rest reset of the semi-persistent scene items (respawning enemies, cages, breakables).
/// Sent by the player that rested to the server, and from the server to every other player. See
/// docs/design/own-saves-world-sync.md.
/// </summary>
internal class SemiResetData : IPacketData {
    /// <inheritdoc />
    public bool IsReliable => true;

    /// <inheritdoc />
    public bool DropReliableDataIfNewerExists => false;

    /// <summary>
    /// The number of semi-persistent items the server removed from its world store. Set by the server for
    /// client-bound data, 0 when sent by a client.
    /// </summary>
    public ushort Removed { get; set; }

    /// <summary>
    /// Semi-persistent values that were sent after this reset but arrived before it, to be applied again after it; not
    /// part of the packet.
    /// </summary>
    public System.Collections.Generic.List<SaveUpdate> Newer { get; } = [];

    /// <inheritdoc />
    public void WriteData(IPacket packet) {
        packet.Write(Removed);
    }

    /// <inheritdoc />
    public void ReadData(IPacket packet) {
        Removed = packet.ReadUShort();
    }
}
