// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// 2026-12-27: Rescued fleas

using System.Collections.Generic;

namespace SSMP.Game.History;

/// <summary>
/// The changes of the shared world that the History page tells of, by PlayerData flag: the server records them, the
/// client words them. Each completes "{player} opened ...".
/// </summary>
internal static class WorldEvents {
    /// <summary>
    /// The fleas by the PlayerData flag that says they were saved: the room in which that happens, and its area.
    /// Each entry completes "{player} rescued a flea in ...". The Huge Flea has a boss entry of its own.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, (string Scene, string Area)> Fleas = FleaTable();

    private static Dictionary<string, (string, string)> FleaTable() {
        var fleas = new Dictionary<string, (string, string)> {
            ["CaravanLechSaved"] = ("Greymoor_24", "Greymoor")
        };
        In("Hunter's March", "Ant_03");
        In("the Marrow", "Bone_06");
        In("the Far Fields", "Bone_East_05", "Bone_East_10_Church", "Bone_East_17b");
        In("the Deep Docks", "Dock_03d", "Dock_16");
        In("Greymoor", "Greymoor_06", "Greymoor_15b");
        In("Bellhart", "Belltown_04");
        In("Shellwood", "Shellwood_03");
        In("the Blasted Steps", "Coral_35");
        In("the Sands of Karak", "Coral_24");
        In("the Wormways", "Crawl_06");
        In("Sinner's Road", "Dust_09", "Dust_12");
        In("Bilewater", "Shadow_10", "Shadow_28");
        In("the Slab", "Slab_06", "Slab_Cell");
        In("Mount Fay", "Peak_05c");
        In("the Whispering Vaults", "Library_01", "Library_09");
        In("the Choral Chambers", "Song_11", "Song_14");
        In("the Underworks", "Under_21", "Under_23");
        return fleas;

        void In(string area, params string[] scenes) {
            foreach (var scene in scenes) fleas["SavedFlea_" + scene] = (scene, area);
        }
    }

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
