// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

namespace SSMP.Game.Settings;

/// <summary>
/// What happens to a player who dies in a boss fight while others are still in it. See
/// <see cref="ServerSettings.BossDeathMode"/>.
/// </summary>
public enum BossDeathMode : byte {
    /// <summary>Respawn at the bench as in the unmodded game.</summary>
    Normal = 0,
    /// <summary>
    /// Go down instead of dying: lie there and watch, get up when the fight is won, die when it is lost
    /// (docs/design/downed.md). The number of the old default, so that a stored setting follows.
    /// </summary>
    Downed = 1,
    /// <summary>Respawn at once, but stay out of the fight until it is over.</summary>
    RespawnOutside = 2,
    /// <summary>Die at once, watch the living players until the fight is over, then respawn.</summary>
    Spectate = 3
}
