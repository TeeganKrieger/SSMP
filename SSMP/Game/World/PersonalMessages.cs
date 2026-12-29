// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections.Generic;

namespace SSMP.Game.World;

/// <summary>
/// An admin command for one player's character, carried out by that player's game. Exactly one of the three is set:
/// grants to give (see <see cref="CatchUp"/>), a PlayerData field to read, or one to write (with <see cref="Value"/>).
/// </summary>
internal class PersonalRequest {
    public int Number { get; set; }
    public List<string>? Grants { get; set; }
    public string? Get { get; set; }
    public string? Set { get; set; }
    public string Value { get; set; } = "";

    /// <summary>Who asked, for the player's chat line.</summary>
    public string By { get; set; } = "";
}

internal class PersonalAnswer {
    public int Number { get; set; }
    public string Text { get; set; } = "";
}
