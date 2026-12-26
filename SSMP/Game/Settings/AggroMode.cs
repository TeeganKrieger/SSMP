// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

namespace SSMP.Game.Settings;

/// <summary>
/// How enemies and bosses choose which player to target. Stored as a byte in
/// <see cref="ServerSettings.EnemyAggroMode"/>.
/// </summary>
public enum AggroMode : byte {
    /// <summary>
    /// Target the last player that hit the enemy within <see cref="ServerSettings.AggroLastHitSeconds"/> seconds,
    /// otherwise the closest valid player.
    /// </summary>
    Hybrid = 0,

    /// <summary>
    /// Always target the closest valid player (with hysteresis).
    /// </summary>
    Closest = 1,

    /// <summary>
    /// Target the last player that hit the enemy for as long as that player is valid; closest player otherwise.
    /// </summary>
    LastAttacker = 2,

    /// <summary>
    /// The original behaviour: acquisition by alert ranges only, switching only to clearly closer candidates.
    /// </summary>
    Vanilla = 3
}
