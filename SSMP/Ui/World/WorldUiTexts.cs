// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using SSMP.Game.Settings;
using SSMP.Game.World;
using TeamCherry.Localization;
using CharacterInfo = SSMP.Game.World.CharacterInfo;
using SSMP.Util;

namespace SSMP.Ui.World;

/// <summary>Every text of the world and character menus.</summary>
internal static class WorldUiTexts {
    public static string Back => Texts.Get("buttons.back");
    public static string Yes => Texts.Get("buttons.yes");
    public static string No => Texts.Get("buttons.no");
    public static string Ok => Texts.Get("buttons.ok");
    public static string Cancel => Texts.Get("buttons.cancel");
    public static string Rename => Texts.Get("buttons.rename");
    public static string Delete => Texts.Get("buttons.delete");
    public static string Space => Texts.Get("buttons.space");
    public static string Erase => Texts.Get("buttons.erase");
    public static string Shift => Texts.Get("buttons.shift");
    public static string Wait => Texts.Get("buttons.wait");
    public static string Hidden => Texts.Get("buttons.hidden");

    public static string WorldsTitle => Texts.Get("worlds.title");
    public static string NewWorld => Texts.Get("worlds.new");
    public static string NewWorldHelp => Texts.Get("worlds.new_help");
    public static string NewWorldTitle => Texts.Get("worlds.new_name_title");
    public static string RenameWorldTitle => Texts.Get("worlds.rename_title");
    public static string FromBackupNotice => Texts.Get("worlds.from_backup");
    public static string DeleteWorldTitle => Texts.Get("worlds.delete_title");
    public static string OwnWorld => Texts.Get("worlds.own");
    public static string OwnCopy => Texts.Get("worlds.own_copy");
    public static string NewestCopy => Texts.Get("worlds.newest");
    public static string OlderCopy => Texts.Get("worlds.older");
    public static string OlderCopyTitle => Texts.Get("worlds.older_title");

    public static string StoreFailed => Texts.Get("worlds.store_failed");

    public static string CharactersTitle => Texts.Get("characters.title");
    public static string NewCharacter => Texts.Get("characters.new");
    public static string NewCharacterHelp => Texts.Get("characters.new_help");
    public static string NewCharacterTitle => Texts.Get("characters.new_name_title");
    public static string RenameCharacterTitle => Texts.Get("characters.rename_title");
    public static string InUse => Texts.Get("characters.in_use");
    public static string NotPlayed => Texts.Get("characters.not_played");
    public static string DeleteCharacterTitle => Texts.Get("characters.delete_title");
    public static string TakeOverTitle => Texts.Get("characters.take_over_title");
    public static string ErrorInUse => Texts.Get("characters.error_in_use");
    public static string ErrorUnknown => Texts.Get("characters.error_unknown");
    public static string ErrorBadName => Texts.Get("characters.error_bad_name");
    public static string ErrorNoWorld => Texts.Get("characters.error_no_world");

    public static string ErrorNoDifficulty => Texts.Get("characters.error_no_difficulty");
    public static string ErrorDifficulty => Texts.Get("characters.error_difficulty");
    public static string ErrorOwnDead => Texts.Get("characters.error_own_dead");

    public static string ModeTitle => Texts.Get("new_world.gamemode_title");
    public static string StandardHelp => Texts.Get("new_world.standard_help");
    public static string SteelSoulHelp => Texts.Get("new_world.steel_soul_help");
    public static string ManhuntHelp => Texts.Get("new_world.manhunt_help");
    public static string ChangeInLobby => Texts.Get("new_world.change_in_lobby");
    public static string PresetTitle => Texts.Get("new_world.preset_title");
    public static string Custom => Texts.Get("new_world.custom");
    public static string CustomHelp => Texts.Get("new_world.custom_help");
    public static string RulesTitle => Texts.Get("new_world.rules_title");
    public static string WorldRulesTitle => Texts.Get("new_world.world_rules_title");
    public static string SettingsTitle => Texts.Get("new_world.settings_title");
    public static string SettingsNotice => Texts.Get("new_world.settings_notice");
    public static string Next => Texts.Get("buttons.next");
    public static string Continue => Texts.Get("buttons.continue");
    public static string Create => Texts.Get("buttons.create");
    public static string CreateWorld => Texts.Get("buttons.create_world");
    public static string Rules => Texts.Get("new_world.rules");
    public static string Gamemode => Texts.Get("new_world.gamemode");
    public static string Preset => Texts.Get("new_world.preset");
    public static string WorldGroup => Texts.Get("new_world.world_group");
    public static string NoLaterChange => Texts.Get("new_world.no_later_change");
    public static string RunOver => Texts.Get("new_world.run_over");
    public static string RunOverNotice => Texts.Get("new_world.run_over_notice");

    public static string DifficultyTitle => Texts.Get("new_world.difficulty_title");
    public static string DifficultyFixed => Texts.Get("new_world.difficulty_fixed");
    public static string DifficultyAdmin => Texts.Get("new_world.difficulty_admin");

    public static string Fallen => Texts.Get("characters.fallen");
    public static string Bound => Texts.Get("characters.bound");
    public static string FallenTitle => Texts.Get("characters.fallen_title");
    public static string BoundTitle => Texts.Get("characters.bound_title");

    public static string Import => Texts.Get("import.button");
    public static string ImportFilesLeft => Texts.Get("import.files_left");
    public static string ImportWorldTitle => Texts.Get("import.world_title");
    public static string ImportCharacterTitle => Texts.Get("import.character_title");
    public static string ImportEmpty => Texts.Get("import.empty");
    public static string ImportNoCharacters => Texts.Get("import.no_characters");
    public static string ImportQuestionTitle => Texts.Get("import.question_title");
    public static string Importing => Texts.Get("import.importing");
    public static string ImportFailedTitle => Texts.Get("import.failed_title");

    public static string FallenQuestion(string name) => Texts.Get("characters.fallen_question", ("name", name));

    public static string BoundQuestion(string name) => Texts.Get("characters.bound_question", ("name", name));

    public static string CopyFrom(string host) =>
        host.Length > 0 ? Texts.Get("worlds.copy_from", ("host", host)) : Texts.Get("worlds.copy_from_other");

    public static string WorldDeleteQuestion(string name) =>
        Texts.Get("worlds.delete_question", ("name", name));

    public static string OlderCopyQuestion(DateTime newerPlayed) =>
        Texts.Get("worlds.older_question", ("date", Day(newerPlayed)));

    public static string CharacterDeleteQuestion(string name) =>
        Texts.Get("characters.delete_question", ("name", name));

    public static string TakeOverQuestion(string player) => Texts.Get("characters.take_over_question", ("player", player));

    public static string ImportNotice(int slot) =>
        Texts.Get("import.notice", ("slot", slot));

    public static string ImportQuestion(string name, int slot) => Texts.Get("import.question", ("name", name), ("slot", slot));

    public static string WorldHelp(int act, string origin, DateTime lastPlayed, int characters) {
        var count = characters switch {
            0 => Texts.Get("worlds.help_no_characters"),
            1 => Texts.Get("worlds.help_one_character"),
            _ => Texts.Get("worlds.help_characters", ("count", characters))
        };
        return Texts.Get("worlds.help", ("act", act), ("origin", origin), ("lastPlayed", When(lastPlayed)), ("characters", count));
    }

    public static string CharacterLine(CharacterSummary summary) {
        var minutes = (int) (summary.PlayTime / 60f);
        var parts = new List<string>();
        parts.Add(minutes >= 60 ? Texts.Get("characters.play_hours", ("hours", minutes / 60), ("minutes", $"{minutes % 60:00}")) : Texts.Get("characters.play_minutes", ("minutes", minutes)));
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
        if (character.Difficulty is { } difficulty) parts.Add(Texts.Get("characters.help_difficulty", ("difficulty", DifficultyRows.Name(difficulty))));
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
        : lastPlayedBy.Length == 0 ? Texts.Get("characters.help_last_played", ("date", When(lastPlayed)))
        : lastPlayed == default ? Texts.Get("characters.help_last_player", ("player", lastPlayedBy))
        : Texts.Get("characters.help_last_played_by", ("date", When(lastPlayed)), ("player", lastPlayedBy));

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
            0 => Texts.Get("dates.today_in_sentence", ("time", time)),
            1 => Texts.Get("dates.yesterday_in_sentence", ("time", time)),
            _ => On(local.ToString("d MMM yyyy", CultureInfo.InvariantCulture))
        };
    }

    private static string On(string date) => Texts.Get("dates.on_date", ("date", date));

    private static string When(DateTime utc) {
        var local = Local(utc);
        var days = (DateTime.Now.Date - local.Date).Days;
        var time = local.ToString("HH:mm", CultureInfo.InvariantCulture);
        if (days == 0) return Texts.Get("dates.today", ("time", time));
        if (days == 1) return Texts.Get("dates.yesterday", ("time", time));
        return local.ToString("d MMM yyyy", CultureInfo.InvariantCulture);
    }
}
