// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// 2026-12-29: The names of the places are in texts.json

using System.Collections.Generic;
using System.Globalization;
using SSMP.Util;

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

    /// <summary>The zones that have a name in texts.json.</summary>
    private static readonly HashSet<string> Zones = [
        "PATH_OF_BONE", "GREYMOOR", "SHELLWOOD_THICKET", "RED_CORAL_GORGE", "CITY_OF_SONG", "THE_SLAB",
        "DUSTPENS", "BELLTOWN", "HUNTERS_NEST", "BONETOWN", "MOSS_CAVE", "DOCKS", "WILDS", "LIBRARY",
        "CLOVER", "UNDERSTORE", "COG_CORE", "PEAK", "DUST_MAZE", "WARD", "HANG", "ARBORIUM", "CRADLE",
        "JUDGE_STEPS", "CRAWLSPACE", "SWAMP", "ABYSS", "AQUEDUCT", "BAY_FORT", "MOSSTOWN", "BONECHURCH"
    ];

    /// <summary>A map zone as people read it, empty without one.</summary>
    public static string ZoneName(string? zone) {
        if (zone is null or "" or "NONE") return "";
        if (Zones.Contains(zone)) return Texts.Get("places." + zone);

        return CultureInfo.InvariantCulture.TextInfo.ToTitleCase(zone.Replace('_', ' ').ToLowerInvariant());
    }
}
