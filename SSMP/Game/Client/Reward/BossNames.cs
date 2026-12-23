using System;
using System.Collections.Generic;
using System.Linq;
using TeamCherry.Localization;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Reward;

/// <summary>
/// The bosses a defeat message is for, by defeat flag (or <c>boss:EntityType</c> without one). A flag that is not here
/// gets no message: a room fight without a named boss. The name comes from the game's journal where the server knows
/// the boss's record, else from here. A flag name is never shown.
/// </summary>
internal static class BossNames {
    internal readonly struct Entry {
        public Entry(string name, bool won = false, string title = "") {
            Name = name;
            Won = won;
            Title = title;
        }

        /// <summary>
        /// Key of the boss's title card in the game's <c>Titles</c> sheet (<c>_SUPER</c>, <c>_MAIN</c>, <c>_SUB</c>),
        /// empty where none is known to be its own.
        /// </summary>
        public string Title { get; }

        /// <summary>
        /// The name where the journal has none: the title card's in the player's language. <see cref="Name"/> where
        /// there is no title, or where it says the same, as it has the article that a sentence needs.
        /// </summary>
        public string Shown() {
            if (Title.Length == 0) return Name;

            var key = Title;
            try {
                var parts = new[] { "_SUPER", "_MAIN", "_SUB" }
                            .Select(part => key + part)
                            .Where(key => Language.Has(key, "Titles"))
                            .Select(key => Language.Get(key, "Titles").Trim())
                            .Where(text => text.Length > 0);
                var title = string.Join(" ", parts);
                var own = Name.StartsWith("the ", StringComparison.OrdinalIgnoreCase) ? Name.Substring(4) : Name;
                return title.Length == 0 || title.Equals(own, StringComparison.OrdinalIgnoreCase) ||
                       title.Equals(Name, StringComparison.OrdinalIgnoreCase)
                    ? Name
                    : title;
            } catch (Exception e) {
                Logger.Debug($"No title for {Title}: {e.Message}");
                return Name;
            }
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
        ["defeatedMossMother"] = new("Moss Mother", title: "MOSSBONE_MOTHER"),
        ["defeatedBellBeast"] = new("the Bell Beast", title: "BELLBEAST"),
        ["defeatedBoneFlyerGiant"] = new("the Savage Beastfly"),
        ["defeatedBoneFlyerGiantGolemScene"] = new("the Savage Beastfly"),
        ["defeatedSongGolem"] = new("the Fourth Chorus", title: "SONG_GOLEM"),
        ["defeatedLace1"] = new("Lace", title: "LACE"),
        ["defeatedLaceTower"] = new("Lace", title: "LACE"),
        ["defeatedAntTrapper"] = new("Gurr the Outcast"),
        ["skullKingDefeated"] = new("the Skull Tyrant", title: "SKULL_KING"),
        ["skullKingDefeatedBlackThreaded"] = new("the Skull Tyrant", title: "SKULL_KING"),
        ["defeatedAntQueen"] = new("Skarrsinger Karmelita", title: "HUNTER_QUEEN"),
        ["defeatedAntQueenAfterRedMemory"] = new("Skarrsinger Karmelita", title: "HUNTER_QUEEN"),
        ["defeatedDockForemen"] = new("Signis and Gron"),
        ["defeatedVampireGnatBoss"] = new("Moorwing", title: "VAMPIRE_GNAT"),
        ["defeatedSplinterQueen"] = new("Sister Splinter", title: "SPLINTER_QUEEN"),
        ["defeatedSeth"] = new("Shrine Guardian Seth", title: "SETH"),
        ["defeatedRoachkeeperChef"] = new("Disgraced Chef Lugoli", title: "CHEF"),
        ["defeatedFirstWeaver"] = new("the First Sinner", title: "FIRST_WEAVER"),
        ["defeatedBroodMother"] = new("the Broodmother", title: "BROODMOTHER"),
        ["defeatedWispPyreEffigy"] = new("the Father of the Flame"),
        ["spinnerDefeated"] = new("Widow", title: "SPINNER"),
        ["defeatedCoralDrillerSolo"] = new("the Raging Conchfly"),
        ["defeatedCoralDrillers"] = new("the Great Conchflies"),
        ["defeatedZapCoreEnemy"] = new("Voltvyrm", title: "ZAPNEST_BOSS"),
        ["garmondBlackThreadDefeated"] = new("Lost Garmond", title: "GARMOND_BT"),
        ["defeatedGreyWarrior"] = new("the Watcher at the Edge"),
        ["defeatedLastJudge"] = new("the Last Judge", title: "LAST_JUDGE"),
        ["DefeatedSwampShaman"] = new("Groal the Great", title: "SWAMP_SHAMAN"),
        ["defeatedSongChevalierBoss"] = new("the Second Sentinel", title: "SONG_KNIGHT"),
        ["defeatedTormentedTrobbio"] = new("Tormented Trobbio", title: "TORMENTED_TROBBIO"),
        ["defeatedTrobbio"] = new("Trobbio", title: "TROBBIO"),
        ["defeatedCogworkDancers"] = new("the Cogwork Dancers", title: "COGWORK_DANCERS"),
        ["defeatedCloverDancers"] = new("the Clover Dancers", title: "CLOVER_DANCERS"),
        ["defeatedWhiteCloverstag"] = new("Palestag", title: "WHITE_CLOVERSTAG"),
        ["defeatedCrowCourt"] = new("Crawfather"),
        ["defeatedPhantom"] = new("Phantom", title: "PHANTOM"),
        ["wardBossDefeated"] = new("the Unravelled", title: "WARD_BOSS"),
        ["defeatedFlowerQueen"] = new("Nyleth", title: "FLOWER_QUEEN"),
        ["defeatedCoralKing"] = new("Crust King Khann", title: "CORAL_KING"),
        ["defeatedBayGull"] = new("the Huge Bay Gull"),
        ["bayPirateBossDefeated_posX"] = new("Captain Blueblood", title: "BAY_PIRATE_BOSS"),
        ["tamedGiantFlea"] = new("the Huge Flea", won: true),
        ["pinstressDuel"] = new("Pinstress", won: true, title: "PINSTRESS"),
        // Named by the journal or not at all
        ["defeatedBlueAngel"] = new(""),
        ["defeatedBayTownAssault"] = new(""),
        ["defeatedKelpPirateCrew"] = new(""),
        // Bosses without a defeat flag (BossWinWatch)
        ["boss:SummonedSaviour"] = new("the Summoned Saviour", title: "ABYSS_MASS"),
        ["boss:BellEater"] = new("the Bell Eater", title: "BIG_CENTIPEDE"),
        ["boss:GarmondAndZaza"] = new("Garmond and Zaza", won: true, title: "GARMOND"),
        ["boss:PlasmifiedZango"] = new("Plasmified Zango", title: "BLUE_ASSISTANT"),
        ["boss:GargantGloom"] = new("the Gargant Gloom"),
        ["boss:GrandMotherSilk"] = new("Grand Mother Silk", title: "SILK"),
        ["boss:LostLace"] = new("Lost Lace", title: "LOST_LACE"),
        ["boss:LastClaw"] = new("Last Claw"),
        ["boss:SkarrsingerKarmelita"] = new("Skarrsinger Karmelita", title: "HUNTER_QUEEN"),
        ["boss:Shakra"] = new("Shakra", won: true, title: "MAPPER"),
        // Her duel is fought by the NPC's own object
        ["boss:MapperSparNPC"] = new("Shakra", won: true, title: "MAPPER")
    };
}
