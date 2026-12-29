// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// 2026-12-29: Where the bell shrines are

using System.Collections.Generic;
using System.Text.RegularExpressions;
using SSMP.Game.Settings;
using SSMP.Game.World;
using SSMP.Util;

namespace SSMP.Game.History;

/// <summary>What a line of news in the chat is about. Sent over the network.</summary>
internal enum NewsKind : byte {
    Wish = 0,
    Flea = 1,
    World = 2,
    Gauntlet = 3,
    Act = 4,
    Ability = 5,
    Crest = 6,
    Upgrade = 7,
    Tool = 8,

    /// <summary>A bell shrine was rung: no line, its toll is heard.</summary>
    Bell = 9
}

/// <summary>
/// The keys the news may be about. A game reports only its own gains (abilities, crests, tools, upgrades, its own turn-in of a
/// personal wish, an act, a gauntlet);
/// the server takes nothing that is not in these tables, the client words them. No game code: the standalone server
/// reads them too.
/// </summary>
internal static class NewsTables {
    /// <summary>The bell shrines by their room: the PlayerData flag of each.</summary>
    public static readonly IReadOnlyDictionary<string, string> BellShrines = new Dictionary<string, string> {
        ["Bellshrine"] = "bellShrineBoneForest",
        ["Bellshrine_02"] = "bellShrineGreymoor",
        ["Bellshrine_03"] = "bellShrineShellwood",
        ["Bellshrine_05"] = "bellShrineWilds",
        ["Bellshrine_Enclave"] = "bellShrineEnclave",
        ["Belltown_Shrine"] = "bellShrineBellhart"
    };

    /// <summary>Where the bell shrines are, by flag: each completes "... rang the bell shrine in ...".</summary>
    public static readonly IReadOnlyDictionary<string, string> BellPlaces = Texts.Table(
        "news.bell_places", "bellShrineBoneForest", "bellShrineGreymoor", "bellShrineShellwood", "bellShrineWilds",
        "bellShrineEnclave", "bellShrineBellhart"
    );

    /// <summary>The abilities by PlayerData flag; the silk skills are tools.</summary>
    public static readonly IReadOnlyDictionary<string, string> Abilities = Texts.Table(
        "news.abilities", "hasDash", "hasBrolly", "hasWalljump", "hasDoubleJump", "hasHarpoonDash", "hasChargeSlash",
        "hasSuperJump", "hasNeedolin", "hasNeedolinMemoryPowerup", "HasMelodyArchitect",
        "HasMelodyConductor", "HasMelodyLibrarian"
    );

    /// <summary>The crests a player can come to have, by the game's name of them.</summary>
    public static readonly HashSet<string> Crests = [
        "Hunter_v2", "Hunter_v3", "Reaper", "Wanderer", "Warrior", "Witch", "Toolmaster", "Spell", "Cursed",
        "Seafarer", "Seafarer_v2"
    ];

    public static readonly IReadOnlyDictionary<string, string> Acts = Texts.Table(
        "news.acts", "act2Started", "blackThreadWorld"
    );

    /// <summary>A name with the place of its picture: directly before it, after its article, so no line breaks between.</summary>
    public static string Marked(string name, char picture) {
        var at = name.StartsWith("the ", System.StringComparison.Ordinal) ? 4
            : name.StartsWith("an ", System.StringComparison.Ordinal) ? 3
            : name.StartsWith("a ", System.StringComparison.Ordinal) ? 2 : 0;
        return name.Insert(at, picture.ToString());
    }

    /// <summary>Map zones of the game, as they stand in "won a gauntlet in ...".</summary>
    public static readonly IReadOnlyDictionary<string, string> Areas = Texts.Table(
        "news.areas", "PATH_OF_BONE", "GREYMOOR", "SHELLWOOD_THICKET", "RED_CORAL_GORGE", "CITY_OF_SONG",
        "THE_SLAB", "DUSTPENS", "BELLTOWN", "HUNTERS_NEST", "BONETOWN", "MOSS_CAVE", "DOCKS",
        "WILDS", "WEAVER_SHRINE", "BONECHURCH", "MOSSTOWN", "LIBRARY", "CLOVER", "UNDERSTORE",
        "COG_CORE", "PEAK", "DUST_MAZE", "WARD", "HANG", "ARBORIUM", "CRADLE", "JUDGE_STEPS",
        "CRAWLSPACE", "WISP", "SWAMP", "ABYSS", "AQUEDUCT", "SURFACE", "FRONT_GATE", "CORAL_CAVERNS",
        "PHARLOOM_BAY"
    );

    private static readonly Regex Upgrade = new(@"^(masks|spool|heart|needle):\d{1,3}:\d{1,3}$");

    /// <summary>A scene name and a map zone, for a gauntlet.</summary>
    private static readonly Regex Gauntlet = new(@"^[A-Za-z0-9_ ]{1,60}\|[A-Z_]{1,30}$");

    /// <summary>A tool or silk skill by the game's name of it.</summary>
    private static readonly Regex Tool = new(@"^[A-Za-z0-9_' .\-]{1,60}$");

    /// <summary>Whether the server's settings want this told.</summary>
    public static bool IsWanted(NewsKind kind, ServerSettings settings) => kind switch {
        NewsKind.Wish => settings.NotifyWishes,
        NewsKind.Flea => settings.NotifyFleas,
        NewsKind.World => settings.NotifyStations,
        NewsKind.Gauntlet => settings.NotifyGauntlets,
        NewsKind.Act => settings.NotifyActs,
        NewsKind.Ability or NewsKind.Crest => settings.NotifyAbilities,
        NewsKind.Upgrade => settings.NotifyUpgrades,
        NewsKind.Tool => settings.NotifyTools,
        _ => true
    };

    /// <summary>Whether a player's game may report this.</summary>
    public static bool IsReport(NewsKind kind, string subject) => kind switch {
        // The wishes of the world are told by the server, which sees them completed
        NewsKind.Wish => QuestTable.ByName.TryGetValue(subject, out var quest) && !quest.IsShared,
        NewsKind.Ability => Abilities.ContainsKey(subject),
        NewsKind.Crest => Crests.Contains(subject),
        NewsKind.Upgrade => Upgrade.IsMatch(subject),
        NewsKind.Act => Acts.ContainsKey(subject),
        NewsKind.Tool => Tool.IsMatch(subject),
        NewsKind.Gauntlet => Gauntlet.IsMatch(subject) && Areas.ContainsKey(subject.Substring(subject.IndexOf('|') + 1)),
        _ => false
    };

    /// <summary>The ID under which a shared boss reward gives the same thing, null where none does.</summary>
    public static string? RewardId(NewsKind kind, string subject) => kind switch {
        NewsKind.Ability => "pd:" + subject,
        NewsKind.Crest => "crest:" + subject,
        NewsKind.Tool => "tool:" + subject,
        NewsKind.Upgrade when subject.StartsWith("heart:", System.StringComparison.Ordinal) => "pdint:silkRegenMax",
        _ => null
    };
}
