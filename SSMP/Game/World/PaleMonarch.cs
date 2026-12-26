// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections.Generic;
using System.Linq;

namespace SSMP.Game.World;

/// <summary>
/// The main wish "Pale Monarch" ("Citadel Ascent Silk Defeat"). The game starts it in one place only: on the way back
/// from the Silk Heart memory of Lace in the Cradle (her "Silk Heart Memory Return"; the other hearts' returns do not).
/// A heart can be had here without that memory (the win is stored at the kill, the heart is caught up), so nobody in
/// a world may ever go that way, and the main story would have no wish for its end. The server then starts it.
/// </summary>
internal static class PaleMonarch {
    public const string Quest = "Citadel Ascent Silk Defeat";

    /// <summary>The boss whose memory starts the wish.</summary>
    public const string BossFlag = "defeatedLaceTower";

    /// <summary>Where a player still can get it from the game itself.</summary>
    private static readonly HashSet<string> Places = ["Song_Tower_01", "Memory_Silk_Heart_LaceTower"];

    /// <summary>
    /// Whether the world has to start the wish now.
    /// </summary>
    /// <param name="beaten">Whether the world has Lace in the Cradle beaten.</param>
    /// <param name="further">Whether the world is past the wish (Act 3).</param>
    /// <param name="state">The world's state of the wish, null if it has none.</param>
    /// <param name="scenes">The scenes of the players who are connected.</param>
    public static bool Due(bool beaten, bool further, WorldQuest? state, IEnumerable<string> scenes) =>
        beaten && !further &&
        (state == null || !state.Accepted && !state.Completed && !state.EverCompleted) &&
        !scenes.Any(Places.Contains);
}
