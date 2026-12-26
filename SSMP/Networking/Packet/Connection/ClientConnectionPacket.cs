// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changes:
// 2026-12-24: Reads the world message

using SSMP.Networking.Packet.Data;

namespace SSMP.Networking.Packet.Connection;

/// <summary>
/// Packet that contains connection information for server to client communication.
/// </summary>
internal class ClientConnectionPacket : BasePacket<ClientConnectionPacketId> {
    /// <inheritdoc />
    protected override IPacketData InstantiatePacketDataFromId(ClientConnectionPacketId packetId) {
        return packetId switch {
            ClientConnectionPacketId.ServerInfo => new ServerInfo(),
            ClientConnectionPacketId.ChunkAddonData => new ChunkAddonData(),
            ClientConnectionPacketId.World => new SSMP.Game.World.WorldMessage(),
            _ => new EmptyData()
        };
    }
}
