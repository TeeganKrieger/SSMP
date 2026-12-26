// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using SSMP.Util;

namespace SSMP.Game.Client.Arena;

/// <summary>
/// The enemies of most arena waves drop nothing: the game clears their beads, shards and items when the wave starts
/// (<c>BattleWave.clearDeathDrops</c>). The copy of an enemy on another player's game is made before that and would
/// still drop them, on that screen only.
/// </summary>
internal static class ArenaDrops {
    /// <summary>Take away what an enemy drops.</summary>
    public static void Clear(HealthManager health) {
        health.SetGeoSmall(0);
        health.SetGeoMedium(0);
        health.SetGeoLarge(0);
        health.SetShellShards(0);
        health.ClearItemDropsBattleScene();
    }

    /// <summary>Give the copy of an enemy of a wave without drops none either.</summary>
    /// <param name="original">The health of the object in the room.</param>
    /// <param name="copy">The health of the client copy.</param>
    /// <param name="entityId">For the test event.</param>
    public static void MatchCopy(HealthManager original, HealthManager copy, ushort entityId) {
        var parent = original.transform.parent;
        if (parent == null) return;

        var wave = parent.GetComponent<BattleWave>();
        if (wave == null || !wave.clearDeathDrops) return;

        Clear(copy);
        TestEventLog.Log("arena_copy_drops_cleared", ("object", original.gameObject.name), ("ssmpId", entityId));
    }
}
