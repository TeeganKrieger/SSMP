// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections.Generic;
using System.Linq;
using SSMP.Game.Settings;
using SSMP.Game.World;
using CharacterInfo = SSMP.Game.World.CharacterInfo;

namespace SSMP.Ui;

/// <summary>
/// Opens the server settings menu and moves in it, to test it from the harness (reflection only, no command of a
/// player). Open it while the game is paused to see it as a player does.
/// </summary>
internal static class ServerSettingsUiDebug {
    /// <summary>Set by the UI manager.</summary>
    internal static ServerSettingsMenu? Menu;

    /// <param name="source"><c>live</c>: the server's settings, if this player may change them. <c>fake</c>: made-up
    /// ones that reach no server, of a Standard world. <c>steel</c>: the same of a Steel Soul world. <c>refuse</c>:
    /// made-up ones whose every change is refused.</param>
    /// <param name="group">A group of the catalogue to open at once, or empty for the list of groups.</param>
    public static string Open(string source, string group) {
        if (Menu == null) return "no ui";

        var from = source switch {
            "live" => Menu.Source is { Connected: true, Allowed: true } ? Menu.Source : null,
            "fake" => new FakeSource(false, Gamemode.Standard),
            "steel" => new FakeSource(false, Gamemode.SteelSoul),
            "refuse" => new FakeSource(true, Gamemode.Standard),
            _ => null
        };
        if (from == null) return "not available";

        Menu.Close("debug");
        Menu.Open(from, string.IsNullOrEmpty(group) ? null : group);
        return Menu.State();
    }

    /// <summary>Select a setting by its ID, or a group by its name, opening the page it is on. Also a character (by name
    /// or ID, then <see cref="Press"/> "confirm" opens it) or a row of the page on show.</summary>
    public static string Select(string id) => Menu?.Select(id) ?? "no ui";

    /// <summary>Change a setting as the menu does, the value as text (true/false or a number).</summary>
    public static string Set(string id, string value) => Menu?.SetValue(id, value) ?? "no ui";

    /// <summary>Show the question of "Reset all".</summary>
    public static string AskResetAll() => Menu?.AskReset() ?? "no ui";

    /// <summary>Measure all names and values of the open menu: which ones had to be drawn smaller.</summary>
    public static string Measure() => Menu?.Measure() ?? "no ui";

    public static string State() => Menu?.State() ?? "no ui";

    /// <summary>Everything on the page as text.</summary>
    public static string Describe() => Menu?.Describe() ?? "no ui";

    /// <summary><c>left</c>, <c>right</c>, <c>confirm</c>, <c>back</c> or <c>button</c> (the second one).</summary>
    public static string Press(string key) => Menu?.Press(key) ?? "no ui";

    public static string Close() {
        Menu?.Close("debug");
        return "closed";
    }

    private class FakeSource(bool refuse, Gamemode mode) : IServerSettingsSource {
        public bool Connected => true;
        public bool Allowed => true;
        public ServerSettings Settings { get; } = Start(mode);
        public string Refusal { get; private set; } = "";
        public int Refusals { get; private set; }
        public Gamemode Gamemode => mode;
        public WorldRules? Rules { get; } = mode == Gamemode.Standard ? null : new WorldRules();

        private readonly List<CharacterInfo> _characters = [
            new() { Id = "c0", Name = "Jax", Difficulty = new DifficultyProfile(), LastPlayedBy = "Jax" },
            new() {
                Id = "c1", Name = "Playthrough with a very long name WWWWWWW", Life = LifeState.Fallen,
                Difficulty = DifficultyProfile.TryCreateFromPreset("assist", out var assist) ? assist : null
            },
            new() { Id = "c2", Name = "Sam" }
        ];

        public IReadOnlyList<CharacterInfo>? Characters => _characters;

        public void AskCharacters() { }

        public void SetDifficulty(string id, DifficultyProfile difficulty) {
            var character = _characters.FirstOrDefault(c => c.Id == id);
            if (character != null && !refuse) character.Difficulty = difficulty;
        }

        public void Change(string id, string value) {
            if (refuse) {
                Refusal = "You are not an admin.";
                Refusals++;
                return;
            }

            SettingCatalog.Find(id)?.Write(Settings, value);
        }

        private static ServerSettings Start(Gamemode mode) {
            var settings = new ServerSettings();
            RuleCatalog.ApplyFixed(mode, settings);
            return settings;
        }
    }
}
