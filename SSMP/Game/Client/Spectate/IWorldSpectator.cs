// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using UnityEngine;

namespace SSMP.Game.Client.Spectate;

/// <summary>A place that can be watched.</summary>
/// <param name="Slot">Which of the places it is, so that the choice stays with it when another one goes: 0 to 3.</param>
internal record WatchPlace(string Scene, float X, float Y, string Label, int Slot = 0);

/// <summary>
/// Watching a living player anywhere in the world: the own game follows them from room to room. The own hero is not
/// seen, hit or targeted, touches nothing and changes nothing.
/// </summary>
internal interface IWorldSpectator {
    bool IsActive { get; }

    /// <summary>Who is watched right now, null for nobody.</summary>
    ushort? Target { get; }

    /// <summary>Whether the place is watched, not a player.</summary>
    bool AtPlace { get; }

    /// <summary>
    /// Start watching. The hero is dead or lying at this moment and the caller has already kept the game's own death
    /// from running; from here on the spectator owns hero, camera, sound and rooms.
    /// </summary>
    /// <param name="targets">The players who may be watched, asked again all the time.</param>
    /// <param name="places">Places that can be chosen like a player (the own cocoon and body).</param>
    /// <param name="blackWhenAlone">What to show while there is neither a player nor a place: black, or else after a
    /// moment the room that is loaded (where the hero lay).</param>
    void Begin(
        Func<IReadOnlyCollection<ushort>> targets, Func<IReadOnlyList<WatchPlace>>? places = null,
        bool blackWhenAlone = false
    );

    /// <summary>
    /// Stop watching under a black screen. The hero is still hidden and without control: the caller loads the room
    /// where they wake, or lets the player leave. Does nothing if not active.
    /// </summary>
    void End(Action ended);

    /// <summary>As <see cref="End"/>, but under this color instead of black.</summary>
    void EndBehind(Color veil, Action ended);
}
