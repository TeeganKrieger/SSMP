// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// 2026-12-27: Rescued fleas

using System.Collections.Generic;
using System.Linq;
using SSMP.Util;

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
    public static IReadOnlyDictionary<string, (string Scene, string Area)> Fleas =>
        FleaRooms.ToDictionary(f => f.Key, f => (f.Value.Scene, Texts.Get(f.Value.AreaKey)));

    /// <summary>Each flea's room, and the key of its area in texts.json.</summary>
    private static readonly Dictionary<string, (string Scene, string AreaKey)> FleaRooms = FleaTable();

    private static Dictionary<string, (string, string)> FleaTable() {
        var fleas = new Dictionary<string, (string, string)> {
            ["CaravanLechSaved"] = ("Greymoor_24", "news.areas.GREYMOOR")
        };
        In("news.areas.HUNTERS_NEST", "Ant_03");
        In("news.areas.PATH_OF_BONE", "Bone_06");
        In("news.areas.WILDS", "Bone_East_05", "Bone_East_10_Church", "Bone_East_17b");
        In("news.areas.DOCKS", "Dock_03d", "Dock_16");
        In("news.areas.GREYMOOR", "Greymoor_06", "Greymoor_15b");
        In("news.areas.BELLTOWN", "Belltown_04");
        In("news.areas.SHELLWOOD_THICKET", "Shellwood_03");
        In("news.areas.JUDGE_STEPS", "Coral_35");
        In("news.areas.RED_CORAL_GORGE", "Coral_24");
        In("news.areas.CRAWLSPACE", "Crawl_06");
        In("news.areas.DUSTPENS", "Dust_09", "Dust_12");
        In("news.areas.SWAMP", "Shadow_10", "Shadow_28");
        In("news.areas.THE_SLAB", "Slab_06", "Slab_Cell");
        In("news.areas.PEAK", "Peak_05c");
        In("news.areas.LIBRARY", "Library_01", "Library_09");
        In("news.areas_fleas_only.CHORAL_CHAMBERS", "Song_11", "Song_14");
        In("news.areas.UNDERSTORE", "Under_21", "Under_23");
        return fleas;

        void In(string area, params string[] scenes) {
            foreach (var scene in scenes) fleas["SavedFlea_" + scene] = (scene, area);
        }
    }

    public static IReadOnlyDictionary<string, string> Opened => Texts.Table(
        "news.opened", "UnlockedDocksStation", "UnlockedBoneforestEastStation", "UnlockedGreymoorStation",
        "UnlockedBelltownStation", "UnlockedCoralTowerStation", "UnlockedCityStation",
        "UnlockedPeakStation", "UnlockedShellwoodStation", "UnlockedShadowStation",
        "UnlockedAqueductStation", "UnlockedSongTube", "UnlockedUnderTube",
        "UnlockedCityBellwayTube", "UnlockedHangTube", "UnlockedEnclaveTube", "UnlockedArboriumTube"
    );
}
