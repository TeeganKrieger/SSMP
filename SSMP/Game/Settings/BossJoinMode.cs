// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

namespace SSMP.Game.Settings;

/// <summary>
/// Whether players in the scene of a running boss fight are offered to join it, see
/// <see cref="ServerSettings.BossJoinMode"/>.
/// </summary>
public enum BossJoinMode : byte {
    /// <summary>No offer.</summary>
    Off = 0,
    /// <summary>The player decides (default).</summary>
    Ask = 1,
    /// <summary>The player is teleported a few seconds after the offer appeared.</summary>
    Auto = 2
}
