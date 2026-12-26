// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changes:
// 2026-12-19: Added the username taken rejection
// 2026-12-20: Added the invalid version rejection

namespace SSMP.Networking;

/// <summary>
/// Enumeration of connection result values.
/// </summary>
internal enum ServerConnectionResult {
    /// <summary>
    /// The client was accepted.
    /// </summary>
    Accepted = 0,
    /// <summary>
    /// The client is using different addons to the server.
    /// </summary>
    InvalidAddons,
    /// <summary>
    /// The client was rejected for other reasons.
    /// </summary>
    RejectedOther,

    /// <summary>
    /// The connection was rejected because another connected player already uses the username.
    /// </summary>
    UsernameTaken,

    /// <summary>
    /// The connection was rejected because the client runs a different SSMP version than the server.
    /// </summary>
    InvalidVersion
}
