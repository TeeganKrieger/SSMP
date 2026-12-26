// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changes:
// 2026-12-23: Can carry a position and map zone for a player who has just joined

using SSMP.Math;

namespace SSMP.Networking.Packet.Data;

/// <summary>
/// Packet data for the player map update.
/// </summary>
internal class PlayerMapUpdate : GenericClientData {
    /// <summary>
    /// Whether the player has an active icon. If false, then there is no map position
    /// transmit anymore.
    /// </summary>
    public bool HasIcon { get; set; }

    /// <summary>
    /// Whether the position and zone come with it: from the server to a player who joins, who has no position of the
    /// others yet. It comes here because this data is sent again when lost, unlike a position update.
    /// </summary>
    public bool HasPosition { get; set; }

    public Vector2 Position { get; set; } = Vector2.Zero;

    public byte Zone { get; set; }

    public PlayerMapUpdate() {
        IsReliable = true;
        DropReliableDataIfNewerExists = true;
    }

    /// <inheritdoc />
    public override void WriteData(IPacket packet) {
        packet.Write(Id);

        packet.Write(HasIcon);
        packet.Write(HasPosition);
        if (HasPosition) {
            packet.Write(Position);
            packet.Write(Zone);
        }
    }

    /// <inheritdoc />
    public override void ReadData(IPacket packet) {
        Id = packet.ReadUShort();

        HasIcon = packet.ReadBool();
        HasPosition = packet.ReadBool();
        if (HasPosition) {
            Position = packet.ReadVector2();
            Zone = packet.ReadByte();
        }
    }
}
