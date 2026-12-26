// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections.Generic;
using System.Linq;

namespace SSMP.Game.World;

/// <summary>
/// The boss rooms of Manhunt, by hand: the rooms that are shut for hunters before a runner is there. A room that is
/// missing here is open before its fight and only counts while a fight runs in it. Where no area is given, the game of
/// whoever is there works it out, and a room whose area it cannot tell stays open.
/// </summary>
internal static class HuntBossRooms {
    /// <param name="Scene">The room.</param>
    /// <param name="Flag">The PlayerData field that says the boss is beaten. Null where the game has none: then the room
    /// is only shut while a boss is to be seen in it.</param>
    /// <param name="Act3Flag">The same for the other boss that the room has in the third act, null for none.</param>
    /// <param name="Area">The arena as left, bottom, right, top, null where only the room as a whole is known.</param>
    internal sealed record Room(string Scene, string? Flag, string? Act3Flag = null, float[]? Area = null);

    /// <summary>
    /// The areas are those that the game's own arenas had in recorded runs. "Guess": the pair of room and flag was not
    /// seen in a run or in the code.
    /// </summary>
    public static readonly IReadOnlyList<Room> All = [
        new("Tut_03", "defeatedMossMother", Area: [44.4f, 13.6f, 69.6f, 38.9f]),
        new("Bone_05", "defeatedBellBeast"),
        new("Ant_19", "defeatedBoneFlyerGiant"),
        new("Bone_East_08", "defeatedSongGolem"),
        new("Bone_East_12", "defeatedLace1"),
        new("Bone_15", "skullKingDefeated"), // Guess
        new("Dock_09", "defeatedDockForemen"),
        new("Greymoor_05", "defeatedVampireGnatBoss"),
        new("Belltown_Shrine", "spinnerDefeated"),
        new("Shellwood_18", "defeatedSplinterQueen"),
        new("Slab_10b", "defeatedFirstWeaver"),
        new("Slab_16b", "defeatedBroodMother", Area: [47.8f, 0.3f, 85.3f, 18.7f]),
        new("Dust_Chef", "defeatedRoachkeeperChef", Area: [22.4f, 25.1f, 81.4f, 48.9f]),
        new("Shadow_18", "DefeatedSwampShaman"), // Guess
        new("Hang_07", "defeatedSongChevalierBoss"),
        new("Hang_17b", "defeatedSongChevalierBoss"),
        new("Coral_11", "defeatedCoralDrillers"),
        new("Coral_27", "defeatedCoralDrillerSolo"),
        new("Coral_Judge_Arena", "defeatedLastJudge"),
        new("Cog_Dancers", "defeatedCogworkDancers"),
        new("Library_13", "defeatedTrobbio", "defeatedTormentedTrobbio"),
        new("Room_CrowCourt_02", "defeatedCrowCourt", Area: [19.3f, 18.8f, 48.8f, 41.4f]),
        new("Organ_01", "defeatedPhantom"),
        new("Ward_02", "wardBossDefeated"),
        new("Song_Tower_01", "defeatedLaceTower"),
        new("Clover_19", "defeatedWhiteCloverstag"),
        new("Clover_10", "defeatedCloverDancers"), // Guess
        new("Bay_Cave_10", "defeatedBlueAngel"),
        new("Bay_Cave_11", "defeatedKelpPirateCrew"),
        new("Bay_Island_Pillars", "defeatedBayGull"),
        new("Bay_Island_Tavern", "defeatedBayGull"),
        // Bosses seen in these rooms in recorded runs; the flag is the one of the boss's type
        new("Bone_East_18b", "defeatedAntTrapper"),
        new("Shellwood_22", "defeatedSeth"),
        new("Coral_39", "defeatedGreyWarrior"),
        new("Belltown_08", "defeatedWispPyreEffigy"),
        // No field of the game says that these are beaten
        new("Abyss_02b", null),
        new("Bellway_Centipede_Arena", null),
        new("Cradle_03", null),
        new("Abyss_Cocoon", null),
        new("Bay_Treasure_Island", null),
        new("Bone_Steel_Servant", null),
        new("Peak_07", null)
    ];

    public static Room? Find(string scene) => All.FirstOrDefault(r => r.Scene == scene);
}
