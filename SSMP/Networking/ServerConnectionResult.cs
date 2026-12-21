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
