// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections.Generic;
using SSMP.Game.Settings;
using SSMP.Game.World;

namespace SSMP.Ui;

/// <summary>Where the server settings menu gets the settings from and sends its changes to.</summary>
internal interface IServerSettingsSource {
    bool Connected { get; }

    /// <summary>Whether this player may change the settings: the host and server admins.</summary>
    bool Allowed { get; }

    /// <summary>The settings as the server last sent them.</summary>
    ServerSettings Settings { get; }

    /// <summary>The last refusal of the server, and how many there have been.</summary>
    string Refusal { get; }

    int Refusals { get; }

    /// <summary>Change one setting, see <see cref="SettingCatalog"/>.</summary>
    void Change(string id, string value);

    /// <summary>The gamemode of the world, Standard without one.</summary>
    Gamemode Gamemode { get; }

    /// <summary>The rules of the world, null in a Standard world and without a world.</summary>
    WorldRules? Rules { get; }

    /// <summary>The characters of the world as the server last sent them, null without a world.</summary>
    IReadOnlyList<CharacterInfo>? Characters { get; }

    /// <summary>Ask the server for the characters again.</summary>
    void AskCharacters();

    /// <summary>Change the difficulty of a character. The server only takes it in a Standard world.</summary>
    void SetDifficulty(string id, DifficultyProfile difficulty);
}
