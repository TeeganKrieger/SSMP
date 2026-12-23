using System.Collections.Generic;

namespace SSMP.Game.Client.Reward;

/// <summary>
/// The bosses a defeat message is for, by defeat flag (or <c>boss:EntityType</c> without one). A flag that is not here
/// gets no message: a room fight without a named boss. The name comes from the game's journal where the server knows
/// the boss's record, else from here. A flag name is never shown.
/// </summary>
internal static class BossNames {
    internal readonly struct Entry {
        public Entry(string name, bool won = false) {
            Name = name;
            Won = won;
        }

        /// <summary>
        /// English name as it stands inside a sentence, for a boss whose journal record is not known. Empty where only
        /// the journal can name it.
        /// </summary>
        public string Name { get; }

        /// <summary>A fight that does not end in a death.</summary>
        public bool Won { get; }
    }

    public static readonly IReadOnlyDictionary<string, Entry> ByFlag = new Dictionary<string, Entry> {
        ["defeatedMossMother"] = new("Moss Mother"),
        ["defeatedBellBeast"] = new("the Bell Beast"),
        ["defeatedBoneFlyerGiant"] = new("the Savage Beastfly"),
        ["defeatedBoneFlyerGiantGolemScene"] = new("the Savage Beastfly"),
        ["defeatedSongGolem"] = new("the Fourth Chorus"),
        ["defeatedLace1"] = new("Lace"),
        ["defeatedLaceTower"] = new("Lace"),
        ["defeatedAntTrapper"] = new("Gurr the Outcast"),
        ["skullKingDefeated"] = new("the Skull Tyrant"),
        ["skullKingDefeatedBlackThreaded"] = new("the Skull Tyrant"),
        ["defeatedAntQueen"] = new("Skarrsinger Karmelita"),
        ["defeatedAntQueenAfterRedMemory"] = new("Skarrsinger Karmelita"),
        ["defeatedDockForemen"] = new("Signis and Gron"),
        ["defeatedVampireGnatBoss"] = new("Moorwing"),
        ["defeatedSplinterQueen"] = new("Sister Splinter"),
        ["defeatedSeth"] = new("Shrine Guardian Seth"),
        ["defeatedRoachkeeperChef"] = new("Disgraced Chef Lugoli"),
        ["defeatedFirstWeaver"] = new("the First Sinner"),
        ["defeatedBroodMother"] = new("the Broodmother"),
        ["defeatedWispPyreEffigy"] = new("the Father of the Flame"),
        ["spinnerDefeated"] = new("Widow"),
        ["defeatedCoralDrillerSolo"] = new("the Raging Conchfly"),
        ["defeatedCoralDrillers"] = new("the Great Conchflies"),
        ["defeatedZapCoreEnemy"] = new("Voltvyrm"),
        ["garmondBlackThreadDefeated"] = new("Lost Garmond"),
        ["defeatedGreyWarrior"] = new("the Watcher at the Edge"),
        ["defeatedLastJudge"] = new("the Last Judge"),
        ["DefeatedSwampShaman"] = new("Groal the Great"),
        ["defeatedSongChevalierBoss"] = new("the Second Sentinel"),
        ["defeatedTormentedTrobbio"] = new("Tormented Trobbio"),
        ["defeatedTrobbio"] = new("Trobbio"),
        ["defeatedCogworkDancers"] = new("the Cogwork Dancers"),
        ["defeatedCloverDancers"] = new("the Clover Dancers"),
        ["defeatedWhiteCloverstag"] = new("Palestag"),
        ["defeatedCrowCourt"] = new("Crawfather"),
        ["defeatedPhantom"] = new("Phantom"),
        ["wardBossDefeated"] = new("the Unravelled"),
        ["defeatedFlowerQueen"] = new("Nyleth"),
        ["defeatedCoralKing"] = new("Crust King Khann"),
        ["defeatedBayGull"] = new("the Huge Bay Gull"),
        ["bayPirateBossDefeated_posX"] = new("Captain Blueblood"),
        ["tamedGiantFlea"] = new("the Huge Flea", won: true),
        ["pinstressDuel"] = new("Pinstress", won: true),
        // Named by the journal or not at all
        ["defeatedBlueAngel"] = new(""),
        ["defeatedBayTownAssault"] = new(""),
        ["defeatedKelpPirateCrew"] = new(""),
        // Bosses without a defeat flag (BossWinWatch)
        ["boss:SummonedSaviour"] = new("the Summoned Saviour"),
        ["boss:BellEater"] = new("the Bell Eater"),
        ["boss:GarmondAndZaza"] = new("Garmond and Zaza", won: true),
        ["boss:PlasmifiedZango"] = new("Plasmified Zango"),
        ["boss:GargantGloom"] = new("the Gargant Gloom"),
        ["boss:GrandMotherSilk"] = new("Grand Mother Silk"),
        ["boss:LostLace"] = new("Lost Lace"),
        ["boss:LastClaw"] = new("Last Claw"),
        ["boss:SkarrsingerKarmelita"] = new("Skarrsinger Karmelita"),
        ["boss:Shakra"] = new("Shakra", won: true),
        // Her duel is fought by the NPC's own object
        ["boss:MapperSparNPC"] = new("Shakra", won: true)
    };
}
