// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changes:
// 2026-12-20: added the ClientVersion packet ID
// 2026-12-24: added the World packet ID

namespace SSMP.Networking.Packet.Connection;

/// <summary>
/// Enumeration of packet IDs for connection-phase packets for client-to-server communication.
/// </summary>
/// <remarks>
/// These packets are used for handshake traffic and, by deliberate design choice,
/// for chunked addon payload transport.
/// </remarks>
internal enum ServerConnectionPacketId {
    /// <summary>
    /// Information about the client that the server can use to determine whether to accept the connection.
    /// </summary>
    ClientInfo = 0,

    /// <summary>
    /// Chunk-only large addon payload sent over the connection chunk path.
    /// </summary>
    ChunkAddonData = 1,

    /// <summary>
    /// The SSMP version of the client. Separate from <see cref="ClientInfo"/> because that data is followed by the
    /// addon data section in the packet, so appending to it can not be detected reliably.
    /// </summary>
    ClientVersion = 2,

    /// <summary>
    /// A <see cref="SSMP.Game.World.WorldMessage"/>: the picked character or its save.
    /// </summary>
    World = 3,
}
