// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using SSMP.Game.Settings;
using SSMP.Game.World;
using TeamCherry.Localization;
using CharacterInfo = SSMP.Game.World.CharacterInfo;

namespace SSMP.Ui.World;

/// <summary>Every text of the world and character menus.</summary>
internal static class WorldUiTexts {
    public const string Back = "Back";
    public const string Yes = "Yes";
    public const string No = "No";
    public const string Ok = "OK";
    public const string Cancel = "Cancel";
    public const string Rename = "Rename";
    public const string Delete = "Delete";
    public const string Space = "Space";
    public const string Erase = "Erase";
    public const string Shift = "Aa";
    public const string Wait = "Please wait...";
    public const string Hidden = "Hidden";

    public const string WorldsTitle = "Choose a World";
    public const string NewWorld = "New World";
    public const string NewWorldHelp = "Starts a new game. Everyone who joins plays in this world.";
    public const string NewWorldTitle = "Name of the new world";
    public const string RenameWorldTitle = "New name of the world";
    public const string FromBackupNotice =
        "Loaded from a backup: this world could not be read and may be missing your latest progress.";
    public const string DeleteWorldTitle = "Delete world?";
    public const string OwnWorld = "Your own world";
    public const string OwnCopy = "Your own copy";
    public const string NewestCopy = "Newest";
    public const string OlderCopy = "Older copy";
    public const string OlderCopyTitle = "Older copy";

    public const string StoreFailed = "That did not work. The game's log says why.";

    public const string CharactersTitle = "Choose a Character";
    public const string NewCharacter = "New Character";
    public const string NewCharacterHelp = "Starts from the beginning, in this world.";
    public const string NewCharacterTitle = "Name of the new character";
    public const string RenameCharacterTitle = "New name of the character";
    public const string InUse = "In use";
    public const string NotPlayed = "Not played yet";
    public const string DeleteCharacterTitle = "Delete character?";
    public const string TakeOverTitle = "Continue?";
    public const string ErrorInUse = "Someone else is using that character.";
    public const string ErrorUnknown = "That character does not exist any more.";
    public const string ErrorBadName = "That name cannot be used.";
    public const string ErrorNoWorld = "The world is not ready. Go back and try again.";

    public const string ErrorNoDifficulty = "That character needs a difficulty first.";
    public const string ErrorDifficulty = "This world does not allow that difficulty.";
    public const string ErrorOwnDead = "Your character here is dead. You cannot make a new one.";

    public const string ModeTitle = "Choose a Gamemode";
    public const string StandardHelp = "Explore Pharloom together. Death costs what it costs in the game.";
    public const string SteelSoulHelp = "Death is for good unless the living bring you back.";
    public const string ManhuntHelp = "Runners try to reach a goal. Hunters try to stop them.";
    public const string ChangeInLobby = "The rules can be changed in the lobby.";
    public const string PresetTitle = "Choose the Rules";
    public const string Custom = "Custom";
    public const string CustomHelp = "Set every rule yourself.";
    public const string RulesTitle = "Custom Rules";
    public const string WorldRulesTitle = "World Rules";
    public const string SettingsTitle = "Locked Settings";
    public const string SettingsNotice = "These stay for as long as the world does, except notifications.";
    public const string Next = "Next";
    public const string Continue = "Continue";
    public const string Create = "Create";
    public const string CreateWorld = "Create World";
    public const string Rules = "Rules";
    public const string Gamemode = "Gamemode";
    public const string Preset = "Rules";
    public const string WorldGroup = "World";
    public const string NoLaterChange = "The rules cannot be changed later.";
    public const string RunOver = "Run over";
    public const string RunOverNotice = "The run is over. This world can only be looked at.";

    public const string DifficultyTitle = "Difficulty";
    public const string DifficultyFixed = "This cannot be changed later.";
    public const string DifficultyAdmin = "Only an admin can change this later.";

    public const string Fallen = "Dead for good";
    public const string Bound = "Dead";
    public const string FallenTitle = "Dead for good";
    public const string BoundTitle = "Dead";

    public const string Import = "Import from\nMultiplayer";
    public const string ImportFilesLeft =
        "No import from Multiplayer: files of an old save are still in this slot.";
    public const string ImportWorldTitle = "Import: choose a World";
    public const string ImportCharacterTitle = "Import: choose a Character";
    public const string ImportEmpty = "You have no multiplayer worlds yet.";
    public const string ImportNoCharacters = "This world has no characters yet.";
    public const string ImportQuestionTitle = "Import?";
    public const string Importing = "Importing...";
    public const string ImportFailedTitle = "Not imported";

    public static string FallenQuestion(string name) => $"{name} cannot play again. Watch the others?";

    public static string BoundQuestion(string name) => $"{name} is dead for now. Watch until revived?";

    public static string CopyFrom(string host) =>
        host.Length > 0 ? $"Copy from {host}'s server" : "Copy from another server";

    public static string WorldDeleteQuestion(string name) =>
        $"\"{name}\" and all its characters will be removed from this computer.";

    public static string OlderCopyQuestion(DateTime newerPlayed) =>
        $"You played a newer copy of this world {Day(newerPlayed)}. Open the older one?";

    public static string CharacterDeleteQuestion(string name) =>
        $"\"{name}\" and everything this character has will be removed from the world.";

    public static string TakeOverQuestion(string player) => $"Last played by {player}. Continue?";

    public static string ImportNotice(int slot) =>
        $"Copies a character with its world into the empty slot {slot}. The multiplayer character stays as it is.";

    public static string ImportQuestion(string name, int slot) => $"Copy \"{name}\" into the empty slot {slot}?";

    public static string WorldHelp(int act, string origin, DateTime lastPlayed, int characters) =>
        $"Act {act}. {origin}. Last played {When(lastPlayed)}. " + characters switch {
            0 => "No characters yet.",
            1 => "1 character.",
            _ => $"{characters} characters."
        };

    public static string CharacterLine(CharacterSummary summary) {
        var minutes = (int) (summary.PlayTime / 60f);
        var parts = new List<string>();
        parts.Add(minutes >= 60 ? $"{minutes / 60}h {minutes % 60:00}m" : $"{minutes}m");
        if (summary.Completion > 0f) {
            parts.Add(summary.Completion.ToString("0.#", CultureInfo.InvariantCulture) + "%");
        }

        var line = string.Join("   ", parts);
        return summary.Area.Length > 0 ? $"{Area(summary.Area)}\n{line}" : line;
    }

    /// <summary>The help line of a character in the list to pick from.</summary>
    public static string CharacterHelp(CharacterInfo character) {
        var parts = new List<string>();
        if (character.Life == LifeState.Fallen) parts.Add(Fallen);
        else if (character.Life == LifeState.Bound) parts.Add(Bound);
        if (character.Difficulty is { } difficulty) parts.Add($"Difficulty: {DifficultyRows.Name(difficulty)}");
        var played = CharacterHelp(character.LastPlayedBy, character.LastPlayed);
        if (played.Length > 0) parts.Add(played);
        return string.Join(". ", parts);
    }

    /// <summary>The word above the name on a card: only what is not the usual.</summary>
    public static string CharacterTag(CharacterInfo character) {
        var life = character.Life switch { LifeState.Fallen => Fallen, LifeState.Bound => Bound, _ => "" };
        var difficulty = character.Difficulty is { Preset: not DifficultyProfile.NormalPresetName } profile
            ? DifficultyRows.Name(profile)
            : "";
        return life.Length == 0 ? difficulty : difficulty.Length == 0 ? life : $"{life}, {difficulty}";
    }

    public static string CharacterHelp(string lastPlayedBy, DateTime lastPlayed) =>
        lastPlayedBy.Length == 0 && lastPlayed == default ? ""
        : lastPlayedBy.Length == 0 ? $"Last played {When(lastPlayed)}"
        : lastPlayed == default ? $"Last played by {lastPlayedBy}"
        : $"Last played {When(lastPlayed)} by {lastPlayedBy}";

    /// <summary>
    /// The game's own name of a map zone such as <c>MOSS_CAVE</c>, in the game's language; its ID made readable where
    /// the game has none.
    /// </summary>
    private static string Area(string zone) => Language.Has(zone, "Map Zones")
        ? Language.Get(zone, "Map Zones").Replace("<br>", " ").Trim()
        : CultureInfo.InvariantCulture.TextInfo.ToTitleCase(zone.Replace('_', ' ').ToLowerInvariant());

    private static DateTime Local(DateTime utc) =>
        utc.Kind == DateTimeKind.Local ? utc : DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToLocalTime();

    /// <summary>The day inside a sentence; with the time if it was lately.</summary>
    private static string Day(DateTime utc) {
        var local = Local(utc);
        var days = (DateTime.Now.Date - local.Date).Days;
        var time = local.ToString("HH:mm", CultureInfo.InvariantCulture);
        return days switch {
            0 => $"today at {time}",
            1 => $"yesterday at {time}",
            _ => $"on {local.ToString("d MMM yyyy", CultureInfo.InvariantCulture)}"
        };
    }

    private static string When(DateTime utc) {
        var local = Local(utc);
        var days = (DateTime.Now.Date - local.Date).Days;
        var time = local.ToString("HH:mm", CultureInfo.InvariantCulture);
        if (days == 0) return $"today {time}";
        if (days == 1) return $"yesterday {time}";
        return local.ToString("d MMM yyyy", CultureInfo.InvariantCulture);
    }
}
