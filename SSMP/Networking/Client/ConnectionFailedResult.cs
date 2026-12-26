// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changes:
// 2026-12-19: Added the username taken failure reason
// 2026-12-20: Added the version mismatch reason and a result carrying the server version

using System.Collections.Generic;
using SSMP.Networking.Packet.Data;

namespace SSMP.Networking.Client;

/// <summary>
/// Class that encapsulates the result of a failed connection.
/// </summary>
internal class ConnectionFailedResult {
    /// <summary>
    /// The reason that the connection failed.
    /// </summary>
    public ConnectionFailedReason Reason { get; init; }
}

/// <summary>
/// Specialization class of <seealso cref="ConnectionFailedResult"/> for invalid addons.
/// </summary>
internal class ConnectionInvalidAddonsResult : ConnectionFailedResult {
    /// <summary>
    /// The list of addon data that the server uses to compare against for clients.
    /// </summary>
    public required List<AddonData> AddonData { get; init; }
}

/// <summary>
/// Specialization class of <seealso cref="ConnectionFailedResult"/> for a version mismatch.
/// </summary>
internal class ConnectionVersionMismatchResult : ConnectionFailedResult {
    /// <summary>
    /// The SSMP version of the server.
    /// </summary>
    public required string ServerVersion { get; init; }
}

/// <summary>
/// Specialization class of <seealso cref="ConnectionFailedResult"/> for a generic failed connection with message.
/// </summary>
internal class ConnectionFailedMessageResult : ConnectionFailedResult {
    /// <summary>
    /// The string message that describes the reason the connection failed.
    /// </summary>
    public required string Message { get; init; }
}

/// <summary>
/// Enumeration of reasons why the connection failed.
/// </summary>
internal enum ConnectionFailedReason {
    /// <summary>
    /// The client and server addon do not match.
    /// </summary>
    InvalidAddons,
    /// <summary>
    /// The connection timed out (took too long to establish).
    /// </summary>
    TimedOut,
    /// <summary>
    /// A socket exception occurred while trying to establish the connection.
    /// </summary>
    SocketException,
    /// <summary>
    /// An IO exception occurred while trying to establish the connection.
    /// </summary>
    IOException,
    /// <summary>
    /// The reason is miscellaneous.
    /// </summary>
    Other,
    /// <summary>
    /// Another connected player already uses the requested username.
    /// </summary>
    UsernameTaken,
    /// <summary>
    /// The server runs a different SSMP version than the client.
    /// </summary>
    InvalidVersion,
}
