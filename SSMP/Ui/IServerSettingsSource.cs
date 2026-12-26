// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using SSMP.Game.Settings;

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
}
