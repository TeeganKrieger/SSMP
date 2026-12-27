// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;

namespace SSMP.Game.World;

/// <summary>
/// The game marks some bosses as gone and ends some wishes when it sets up Act 3 for a save (GameManager.StartAct3): that is after the
/// ending, in every game that loads into it, and nobody defeated them. Grand Mother Silk is not among them; her win
/// has no flag and is told by who saw it.
/// </summary>
internal static class ActThreeSetup {
    /// <summary>The flags that the setup sets, with the room in which each boss is really fought.</summary>
    private static readonly Dictionary<string, string> Rooms = new() {
        ["spinnerDefeated"] = "Belltown_Shrine",
        ["defeatedSongGolem"] = "Bone_East_08",
        ["defeatedTrobbio"] = "Library_13"
    };

    /// <summary>Wishes that the setup ends without anybody doing anything for them.</summary>
    private static readonly HashSet<string> Wishes = ["Grand Gate Bellshrines", "Silk Defeat Snare"];

    /// <summary>Whether a wish that just counts as completed was ended by that setup.</summary>
    public static bool EndsWish(string quest, bool actThree) => actThree && Wishes.Contains(quest);

    /// <summary>Whether a new defeat flag comes from that setup and not from a fight.</summary>
    /// <param name="flag">The defeat flag.</param>
    /// <param name="scene">The room of the player whose game sent it.</param>
    /// <param name="actThree">Whether the world is in Act 3.</param>
    public static bool Is(string flag, string? scene, bool actThree) =>
        actThree && Rooms.TryGetValue(flag, out var room) && !(scene?.StartsWith(room, StringComparison.Ordinal) ?? false);
}
