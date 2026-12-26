// Part of SSMP. Modified from the original by Extremelyd1 and contributors on their entity-sync branch,
// which this fork includes; not edited further in this fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changes:
// 2026-08-01: Client and Host properties can only be set at creation

#pragma warning disable CS8618 // Non-nullable field must contain a non-null value when exiting constructor. Consider adding the 'required' modifier or declaring as nullable.
namespace SSMP.Game.Client.Entity; 

/// <summary>
/// Simple generic class for a pair of objects that are shared by the client and host.
/// </summary>
/// <typeparam name="T">The type of the objects.</typeparam>
internal class HostClientPair<T> {
    /// <summary>
    /// The client object.
    /// </summary>
    public T Client { get; init; }
    /// <summary>
    /// The host object.
    /// </summary>
    public T Host { get; init; }
}
