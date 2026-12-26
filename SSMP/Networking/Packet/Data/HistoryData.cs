// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using SSMP.Game.History;

namespace SSMP.Networking.Packet.Data;

/// <summary>
/// Entries of the shared history, from the server to one player: all of them on joining, then each new one.
/// </summary>
internal class HistoryData : IPacketData {
    /// <inheritdoc />
    public bool IsReliable => true;

    /// <inheritdoc />
    public bool DropReliableDataIfNewerExists => false;

    public HistoryEntry Entry { get; set; } = new();

    /// <summary>The first entry of a full list: what the client had before is dropped.</summary>
    public bool First { get; set; }

    /// <inheritdoc />
    public void WriteData(IPacket packet) {
        packet.Write(First);
        packet.Write(Entry.Id);
        packet.Write(Entry.Time);
        packet.Write((byte) Entry.Kind);
        packet.Write(Entry.Subject);
        packet.Write(Entry.Players);
        packet.Write(Entry.Record);
        packet.Write((byte) Entry.Mark);
    }

    /// <inheritdoc />
    public void ReadData(IPacket packet) {
        First = packet.ReadBool();
        Entry = new HistoryEntry {
            Id = packet.ReadUInt(),
            Time = packet.ReadLong(),
            Kind = (HistoryKind) packet.ReadByte(),
            Subject = packet.ReadString(),
            Players = packet.ReadString(),
            Record = packet.ReadString(),
            Mark = (HistoryMark) packet.ReadByte()
        };
    }
}
