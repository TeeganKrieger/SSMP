// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

namespace SSMP.Ui;

/// <summary>What the page of the player's own settings shows and changes, in the title menu and while playing.</summary>
internal interface IOwnSettingsSource {
    /// <summary>The player's name. While connected, setting it asks the server.</summary>
    string Name { get; set; }

    int BossFightOpacity { get; set; }

    bool NewsInChat { get; set; }
}

/// <summary>The same while connected, where the server may refuse a name.</summary>
internal interface ISessionSettingsSource : IOwnSettingsSource {
    /// <summary>Why the last name was not taken, or empty.</summary>
    string NameStatus { get; }

    /// <summary>Forget an old answer, the page is opened anew.</summary>
    void ClearNameStatus();
}
