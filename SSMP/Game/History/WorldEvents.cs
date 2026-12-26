// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections.Generic;

namespace SSMP.Game.History;

/// <summary>
/// The changes of the shared world that the History page tells of, by PlayerData flag: the server records them, the
/// client words them. Each completes "{player} opened ...".
/// </summary>
internal static class WorldEvents {
    public static readonly IReadOnlyDictionary<string, string> Opened = new Dictionary<string, string> {
        ["UnlockedDocksStation"] = "the Bellway station in the Deep Docks",
        ["UnlockedBoneforestEastStation"] = "the Bellway station in the Far Fields",
        ["UnlockedGreymoorStation"] = "the Bellway station in Greymoor",
        ["UnlockedBelltownStation"] = "the Bellway station in Bellhart",
        ["UnlockedCoralTowerStation"] = "the Bellway station in the Blasted Steps",
        ["UnlockedCityStation"] = "the Grand Bellway station",
        ["UnlockedPeakStation"] = "the Bellway station in the Slab",
        ["UnlockedShellwoodStation"] = "the Bellway station in Shellwood",
        ["UnlockedShadowStation"] = "the Bellway station in Bilewater",
        ["UnlockedAqueductStation"] = "the Bellway station in the Putrified Ducts",
        ["UnlockedSongTube"] = "the Ventrica station in the Choral Chambers",
        ["UnlockedUnderTube"] = "the Ventrica station in the Underworks",
        ["UnlockedCityBellwayTube"] = "the Ventrica station at the Grand Bellway",
        ["UnlockedHangTube"] = "the Ventrica station in the High Halls",
        ["UnlockedEnclaveTube"] = "the Ventrica station in the First Shrine",
        ["UnlockedArboriumTube"] = "the Ventrica station in the Memorium"
    };
}
