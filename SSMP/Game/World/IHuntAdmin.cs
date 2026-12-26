// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

namespace SSMP.Game.World;

/// <summary>
/// What the web page of a standalone server needs of a Manhunt world. The server's side of the match implements it on
/// the server manager or the world manager.
/// </summary>
internal interface IHuntAdmin {
    /// <summary>
    /// The state of the match as a manager who is not in it sees it: without places, with the server settings in the
    /// lobby and with the last recap. Null if the open world is no Manhunt world.
    /// </summary>
    HuntStatus? AdminHuntStatus();

    /// <summary>Do what a manager's game would ask for.</summary>
    /// <param name="action">The action.</param>
    /// <param name="by">Who asked, for the log.</param>
    /// <returns>Null, or a sentence on why it was refused.</returns>
    string? AdminHuntAction(HuntAction action, string by);
}
