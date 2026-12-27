// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using SSMP.Game.History;

namespace SSMP.Networking.Packet.Data;

/// <summary>
/// News for the chat: from a player's game a gain of its own (without names), from the server a line for everybody.
/// </summary>
internal class NewsData : IPacketData {
    /// <inheritdoc />
    public bool IsReliable => true;

    /// <inheritdoc />
    public bool DropReliableDataIfNewerExists => false;

    public NewsKind Kind { get; set; }

    public string Subject { get; set; } = "";

    /// <summary>Names of the players concerned; empty from a client.</summary>
    public string Players { get; set; } = "";

    /// <inheritdoc />
    public void WriteData(IPacket packet) {
        packet.Write((byte) Kind);
        packet.Write(Subject);
        packet.Write(Players);
    }

    /// <inheritdoc />
    public void ReadData(IPacket packet) {
        Kind = (NewsKind) packet.ReadByte();
        Subject = packet.ReadString();
        Players = packet.ReadString();
    }
}
