// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections.Generic;
using System.Globalization;

namespace SSMP.Game.Server.Hunt;

/// <summary>What a Manhunt match knows of the game's map. Only names of the game.</summary>
internal static class HuntPlaces {
    /// <summary>
    /// The Bellway stations: the PlayerData field that is true when one is open, its room and its map zone. Not Bone
    /// Bottom, which has no field of its own.
    /// </summary>
    public static readonly (string Id, string Scene, string Area)[] Stations = [
        ("defeatedBellBeast", "Bone_05", "PATH_OF_BONE"),
        ("UnlockedDocksStation", "Bellway_02", "DOCKS"),
        ("UnlockedBoneforestEastStation", "Bellway_03", "WILDS"),
        ("UnlockedGreymoorStation", "Bellway_04", "GREYMOOR"),
        ("UnlockedBelltownStation", "Belltown_basement", "BELLTOWN"),
        ("UnlockedCoralTowerStation", "Bellway_08", "JUDGE_STEPS"),
        ("UnlockedCityStation", "Bellway_City", "CITY_OF_SONG"),
        ("UnlockedPeakStation", "Slab_06", "THE_SLAB"),
        ("UnlockedShellwoodStation", "Shellwood_19", "SHELLWOOD_THICKET"),
        ("UnlockedShadowStation", "Bellway_Shadow", "SWAMP"),
        ("UnlockedAqueductStation", "Bellway_Aqueduct", "AQUEDUCT")
    ];

    private static readonly Dictionary<string, string> Zones = new() {
        ["PATH_OF_BONE"] = "The Marrow", ["GREYMOOR"] = "Greymoor", ["SHELLWOOD_THICKET"] = "Shellwood",
        ["RED_CORAL_GORGE"] = "Sands of Karak", ["CITY_OF_SONG"] = "Choral Chambers", ["THE_SLAB"] = "The Slab",
        ["DUSTPENS"] = "Sinner's Road", ["BELLTOWN"] = "Bellhart", ["HUNTERS_NEST"] = "Hunter's March",
        ["BONETOWN"] = "Bone Bottom", ["MOSS_CAVE"] = "Moss Grotto", ["DOCKS"] = "Deep Docks",
        ["WILDS"] = "Far Fields", ["LIBRARY"] = "Whispering Vaults", ["CLOVER"] = "Verdania",
        ["UNDERSTORE"] = "Underworks", ["COG_CORE"] = "Cogwork Core", ["PEAK"] = "Mount Fay",
        ["DUST_MAZE"] = "The Mist", ["WARD"] = "Whiteward", ["HANG"] = "High Halls", ["ARBORIUM"] = "Memorium",
        ["CRADLE"] = "The Cradle", ["JUDGE_STEPS"] = "Blasted Steps", ["CRAWLSPACE"] = "Wormways",
        ["SWAMP"] = "Bilewater", ["ABYSS"] = "The Abyss", ["AQUEDUCT"] = "Putrified Ducts",
        ["BAY_FORT"] = "Scourer's Fort", ["MOSSTOWN"] = "Mosshome", ["BONECHURCH"] = "Ruined Chapel"
    };

    /// <summary>A map zone as people read it, empty without one.</summary>
    public static string ZoneName(string? zone) {
        if (zone is null or "" or "NONE") return "";
        if (Zones.TryGetValue(zone, out var name)) return name;

        return CultureInfo.InvariantCulture.TextInfo.ToTitleCase(zone.Replace('_', ' ').ToLowerInvariant());
    }
}
