using System.Collections.Generic;

namespace SSMP.Game.Client.Reward;

/// <summary>
/// The bosses a defeat message names, by defeat flag. A flag that is not here gets no message: a room fight without a
/// named boss, or a boss whose name is not known. A flag name is never shown.
/// </summary>
internal static class BossNames {
    internal readonly struct Entry {
        public Entry(string name, string titleKey = "", bool won = false) {
            Name = name;
            TitleKey = titleKey;
            Won = won;
        }

        /// <summary>English name as it stands inside a sentence, with its article where it takes one.</summary>
        public string Name { get; }

        /// <summary>Key of the game's boss title card (sheet "Titles"), empty where it was never seen.</summary>
        public string TitleKey { get; }

        /// <summary>A fight that does not end in a death.</summary>
        public bool Won { get; }
    }

    public static readonly IReadOnlyDictionary<string, Entry> ByFlag = new Dictionary<string, Entry> {
        ["defeatedMossMother"] = new("Moss Mother", "MOSSBONE_MOTHER"),
        ["defeatedBellBeast"] = new("the Bell Beast"),
        ["defeatedBoneFlyerGiant"] = new("the Savage Beastfly"),
        ["defeatedBoneFlyerGiantGolemScene"] = new("the Savage Beastfly"),
        ["defeatedSongGolem"] = new("the Fourth Chorus"),
        ["defeatedLace1"] = new("Lace"),
        ["defeatedLaceTower"] = new("Lace"),
        ["defeatedAntTrapper"] = new("Gurr the Outcast"),
        ["skullKingDefeated"] = new("the Skull Tyrant", "SKULL_KING"),
        ["skullKingDefeatedBlackThreaded"] = new("the Skull Tyrant", "SKULL_KING"),
        ["defeatedAntQueen"] = new("Skarrsinger Karmelita"),
        ["defeatedAntQueenAfterRedMemory"] = new("Skarrsinger Karmelita"),
        ["defeatedDockForemen"] = new("Signis and Gron"),
        ["defeatedVampireGnatBoss"] = new("Moorwing"),
        ["defeatedSplinterQueen"] = new("Sister Splinter"),
        ["defeatedSeth"] = new("Shrine Guardian Seth"),
        ["defeatedRoachkeeperChef"] = new("Disgraced Chef Lugoli"),
        ["defeatedFirstWeaver"] = new("the First Sinner"),
        ["defeatedBroodMother"] = new("the Broodmother"),
        ["defeatedWispPyreEffigy"] = new("the Father of the Flame", "WICKER_BUG"),
        ["spinnerDefeated"] = new("Widow"),
        ["defeatedCoralDrillerSolo"] = new("the Raging Conchfly"),
        ["defeatedCoralDrillers"] = new("the Great Conchflies"),
        ["defeatedZapCoreEnemy"] = new("Voltvyrm"),
        ["garmondBlackThreadDefeated"] = new("Lost Garmond"),
        ["defeatedGreyWarrior"] = new("the Watcher at the Edge"),
        ["defeatedLastJudge"] = new("the Last Judge", "LAST_JUDGE"),
        ["DefeatedSwampShaman"] = new("Groal the Great"),
        ["defeatedSongChevalierBoss"] = new("the Second Sentinel", "SONG_KNIGHT"),
        ["defeatedTormentedTrobbio"] = new("Tormented Trobbio"),
        ["defeatedTrobbio"] = new("Trobbio"),
        ["defeatedCogworkDancers"] = new("the Cogwork Dancers"),
        ["defeatedCloverDancers"] = new("the Clover Dancers"),
        ["defeatedWhiteCloverstag"] = new("Palestag"),
        ["defeatedCrowCourt"] = new("Crawfather"),
        ["defeatedPhantom"] = new("Phantom"),
        ["wardBossDefeated"] = new("the Unravelled"),
        ["defeatedFlowerQueen"] = new("Nyleth", "FLOWER_QUEEN"),
        ["defeatedCoralKing"] = new("Crust King Khann"),
        ["defeatedBayGull"] = new("the Huge Bay Gull"),
        ["bayPirateBossDefeated_posX"] = new("Captain Blueblood"),
        ["tamedGiantFlea"] = new("the Huge Flea", won: true),
        ["pinstressDuel"] = new("Pinstress", won: true)
    };
}
