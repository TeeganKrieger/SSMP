// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changes:
// 2026-12-20: Handle the client version data
// 2026-12-24: Handle the world message data

using SSMP.Networking.Packet.Data;

namespace SSMP.Networking.Packet.Connection;

/// <summary>
/// Packet that contains connection information for client to server communication.
/// </summary>
internal class ServerConnectionPacket : BasePacket<ServerConnectionPacketId> {
    /// <inheritdoc />
    protected override IPacketData InstantiatePacketDataFromId(ServerConnectionPacketId packetId) {
        return packetId switch {
            ServerConnectionPacketId.ClientInfo => new ClientInfo(),
            ServerConnectionPacketId.ChunkAddonData => new ChunkAddonData(),
            ServerConnectionPacketId.ClientVersion => new ClientVersionData(),
            ServerConnectionPacketId.World => new SSMP.Game.World.WorldMessage(),
            _ => new EmptyData()
        };
    }
}
