// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

namespace SSMP.Game.Client.BossDeath;

/// <summary>The looks for reviving a downed player by a Bind (docs/design/downed.md).</summary>
internal enum ReviveLook {
    /// <summary>The game's own Bind, then the slow get-up.</summary>
    Standard,
    Thread,
    Song,
    Weave,
    Rally,

    /// <summary>Loose threads lift her, set her down weakened, and she stands up (<see cref="ReviveRaise"/>).</summary>
    Lift
}

internal static class ReviveLooks {
    /// <summary>The look of everybody: no setting.</summary>
    public static readonly ReviveLook InUse = ReviveLook.Lift;
}
