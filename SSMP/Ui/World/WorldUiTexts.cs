using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using SSMP.Game.World;
using TeamCherry.Localization;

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
    public const string FromBackup = "Loaded from a backup";
    public const string FromBackupNotice =
        "A world marked \"Loaded from a backup\" could not be read and may be missing your latest progress.";
    public const string DeleteWorldTitle = "Delete world?";
    // The words of the notice about an older server, so that the two are recognised
    public const string OwnNewer = "Your own copy";
    public const string OwnOlder = "Your own copy";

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

    public const string ExportWorldTitle = "Export: choose a World";
    public const string ExportCharacterTitle = "Export: choose a Character";
    public const string ExportSlotTitle = "Export: choose a single player slot";
    public const string ExportNotice = "Copies a character and its world into a single player save.";
    public const string ExportEmpty = "You have no worlds yet.";
    public const string ExportNoCharacters = "This world has no characters yet.";
    public const string SlotEmptyHelp = "This slot is empty.";
    public const string SlotUsedHelp = "This slot has a save. You will be asked before it is replaced.";
    public const string OverwriteTitle = "Are you sure?";
    public const string ExportFailed = "The export did not work. The game's log says why.";
    public const string Exporting = "Exporting...";
    public const string ExportFailedTitle = "Not exported";

    public static string CopyFrom(string host) =>
        host.Length > 0 ? $"From {host}'s server" : "From another server";

    public static string WorldDeleteQuestion(string name) =>
        $"\"{name}\" and all its characters will be removed from this computer.";

    public static string CharacterDeleteQuestion(string name) =>
        $"\"{name}\" and everything this character has will be removed from the world.";

    public static string TakeOverQuestion(string player) => $"Last played by {player}. Continue?";

    public static string OverwriteQuestion(int slot, string description) =>
        $"Slot {slot} already has a save ({description}). Replace it?";

    public static string ExportDone(string name, int slot) => $"{name} was copied to single player slot {slot}.";

    public static string Slot(int slot) => $"Slot {slot}";

    public static string EmptySlot(int slot) => $"Slot {slot} (empty)";

    public static string WorldLine(int act, DateTime lastPlayed) => $"Act {act}\nLast played {When(lastPlayed)}";

    /// <summary>The names of a world's characters, one per line, as many as fit in a slot.</summary>
    public static string CharacterNames(IReadOnlyList<WorldCharacter> characters) {
        const int shown = 3;
        if (characters.Count == 0) return "No characters yet";

        var names = string.Join("\n", characters.OrderByDescending(c => c.LastPlayed).Take(shown).Select(c => c.Name));
        return characters.Count > shown ? $"{names}\nand {characters.Count - shown} more" : names;
    }

    public static string WorldHelp(IReadOnlyList<WorldCharacter> characters) {
        if (characters.Count == 0) return "No characters yet";

        var count = characters.Count == 1 ? "1 character" : $"{characters.Count} characters";
        var players = characters.Select(c => c.LastPlayedBy).Where(n => n.Length > 0).Distinct().ToList();
        return players.Count > 0
            ? $"{count}   Players: {string.Join(", ", players)}"
            : $"{count}   Nobody has played yet";
    }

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

    private static string When(DateTime utc) {
        var local = utc.Kind == DateTimeKind.Local ? utc : DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToLocalTime();
        var days = (DateTime.Now.Date - local.Date).Days;
        var time = local.ToString("HH:mm", CultureInfo.InvariantCulture);
        if (days == 0) return $"today {time}";
        if (days == 1) return $"yesterday {time}";
        return local.ToString("d MMM yyyy", CultureInfo.InvariantCulture);
    }
}
