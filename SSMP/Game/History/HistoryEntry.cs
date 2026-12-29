// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// 2026-12-27: Rescued fleas

namespace SSMP.Game.History;

/// <summary>What a line of the History page is about. Numbers are stored in files and sent over the network.</summary>
internal enum HistoryKind : byte {
    Boss = 0,
    World = 1,
    Joined = 2,
    Left = 3,
    Tool = 4,
    Crest = 5,
    Item = 6,
    Ability = 7,
    Upgrade = 8,
    Wish = 9,
    Flea = 10,
    /// <summary>The mod gave the player what most others had; the subject is the whole line.</summary>
    CaughtUp = 11,

    /// <summary>Only on the network: the shared entry with this ID is taken back.</summary>
    Removed = 255
}

/// <summary>Where the reading player was when a shared entry happened.</summary>
internal enum HistoryMark : byte {
    Here = 0,
    Elsewhere = 1,
    Away = 2,
    BeforeYouJoined = 3
}

/// <summary>
/// One line of history. Holds only keys (flags, object names); the page turns them into words in the player's language.
/// </summary>
internal class HistoryEntry {
    /// <summary>ID of a shared entry, given by the server. 0 for a personal one.</summary>
    public uint Id { get; set; }

    /// <summary>Unix time in seconds (UTC).</summary>
    public long Time { get; set; }

    public HistoryKind Kind { get; set; }

    /// <summary>Flag or object name: what was defeated, opened or received.</summary>
    public string Subject { get; set; } = "";

    /// <summary>Names of the players concerned, ready to stand at the start of a sentence.</summary>
    public string Players { get; set; } = "";

    /// <summary>Journal record of a boss, empty where not known.</summary>
    public string Record { get; set; } = "";

    public HistoryMark Mark { get; set; }

    /// <summary>
    /// Play time of the save (in seconds) when the entry was stored. An entry with a later play time than the loaded
    /// save has was not saved by that save, or belongs to another character.
    /// </summary>
    public float Play { get; set; }
}
