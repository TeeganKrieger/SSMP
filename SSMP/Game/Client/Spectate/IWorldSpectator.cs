// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;

namespace SSMP.Game.Client.Spectate;

/// <summary>
/// Watching a living player anywhere in the world: the own game follows them from room to room. The own hero is not
/// seen, hit or targeted, touches nothing and changes nothing.
/// </summary>
internal interface IWorldSpectator {
    bool IsActive { get; }

    /// <summary>Who is watched right now, null for nobody (or not told).</summary>
    ushort? Target => null;

    /// <summary>
    /// Start watching. The hero is dead or lying at this moment and the caller has already kept the game's own death
    /// from running; from here on the spectator owns hero, camera, sound and rooms.
    /// </summary>
    /// <param name="targets">The players who may be watched, asked again all the time. Empty for a while: keep still.</param>
    void Begin(Func<IReadOnlyCollection<ushort>> targets);

    /// <summary>
    /// Stop watching under a black screen. The hero is still hidden and without control: the caller loads the room
    /// where they wake, or lets the player leave. Does nothing if not active.
    /// </summary>
    void End(Action ended);
}
