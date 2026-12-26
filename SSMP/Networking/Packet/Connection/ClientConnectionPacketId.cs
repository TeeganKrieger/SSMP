// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changes:
// 2026-12-24: Added the World packet ID

namespace SSMP.Networking.Packet.Connection;

/// <summary>
/// Enumeration of packet IDs for connection-phase packets for server-to-client communication.
/// </summary>
/// <remarks>
/// These packets are used for handshake traffic and, by deliberate design choice,
/// for chunked addon payload transport.
/// </remarks>
internal enum ClientConnectionPacketId {
    /// <summary>
    /// Information about the server meant for the client detailing whether the connection was accepted.
    /// </summary>
    ServerInfo = 0,

    /// <summary>
    /// Chunk-only large addon payload sent over the connection chunk path.
    /// </summary>
    ChunkAddonData = 1,

    /// <summary>
    /// A <see cref="SSMP.Game.World.WorldMessage"/>: the character list, a character's save or a copy of the world.
    /// </summary>
    World = 2,
}
