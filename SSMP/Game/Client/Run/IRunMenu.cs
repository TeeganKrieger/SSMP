// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

namespace SSMP.Game.Client.Run;

/// <summary>
/// What the pause menu offers a dead player of a Steel Soul world or a dead runner of a match. Implemented by
/// <see cref="RunManager"/>.
/// </summary>
internal interface IRunMenu {
    /// <summary>Whether the own character is dead and can still be brought back.</summary>
    bool CanGiveUp { get; }

    /// <summary>Give up for good.</summary>
    void GiveUp();

    /// <summary>Whether this is the host and the run waits for somebody who is away.</summary>
    bool CanEndRun { get; }

    /// <summary>End the run that waits.</summary>
    void EndRun();
}
