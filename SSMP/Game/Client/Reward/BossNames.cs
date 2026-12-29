// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using SSMP.Game.Client.Entity;
using TeamCherry.Localization;
using Logger = SSMP.Logging.Logger;
using SSMP.Util;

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
        /// The name to say: the journal's, else the title card's, in the player's language. <see cref="Name"/> where
        /// that says the same or there is neither, as it has the article that a sentence needs.
        /// </summary>
        /// <param name="journal">The name in the journal, null where the record is not known.</param>
        public string Shown(string? journal = null) {
            if (journal != null) {
                return Name.Equals("the " + journal, StringComparison.OrdinalIgnoreCase) ? Text : journal;
            }

            if (Title.Length == 0) return Text;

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
                    ? Text
                    : title;
            } catch (Exception e) {
                Logger.Debug($"No title for {Title}: {e.Message}");
                return Text;
            }
        }

        /// <summary>
        /// English name as it stands inside a sentence, for a boss whose journal record is not known. Empty where only
        /// the journal can name it.
        /// </summary>
        public string Name { get; }

        /// <summary><see cref="Name"/> as texts.json words it; <see cref="Name"/> is what the code knows it by.</summary>
        public string Text => Name.Length == 0 ? "" : Texts.Get("bosses." + Slug(Name));

        private static string Slug(string name) {
            if (name.StartsWith("the ", StringComparison.Ordinal)) name = name.Substring(4);
            return name.ToLowerInvariant().Replace(' ', '_');
        }

        /// <summary>A fight that does not end in a death.</summary>
        public bool Won { get; }
    }

    /// <summary>
    /// The entry of <see cref="ByFlag"/> of a boss that is only known by its type, as in a running fight. A type that
    /// is not here (Blue Angel, the Kelp Pirate Hulk, the Blueblood Whale) is named by the journal or not at all.
    /// </summary>
    private static readonly IReadOnlyDictionary<EntityType, string> FlagByType = new Dictionary<EntityType, string> {
        [EntityType.MossMother] = "defeatedMossMother",
        [EntityType.BellBeast] = "defeatedBellBeast",
        [EntityType.SavageBeastfly] = "defeatedBoneFlyerGiant",
        [EntityType.ForebrothersSignisAndGron] = "defeatedDockForemen",
        [EntityType.FourthChorus] = "defeatedSongGolem",
        [EntityType.SkullTyrant] = "skullKingDefeated",
        [EntityType.GurrTheOutcast] = "defeatedAntTrapper",
        [EntityType.LastClaw] = "boss:LastClaw",
        [EntityType.SkarrsingerKarmelita] = "defeatedAntQueen",
        [EntityType.Moorwing] = "defeatedVampireGnatBoss",
        [EntityType.FatherOfTheFlame] = "defeatedWispPyreEffigy",
        [EntityType.Crawfather] = "defeatedCrowCourt",
        [EntityType.DisgracedChefLugoli] = "defeatedRoachkeeperChef",
        [EntityType.GroalTheGreat] = "DefeatedSwampShaman",
        [EntityType.SisterSplinter] = "defeatedSplinterQueen",
        [EntityType.ShrineGuardianSeth] = "defeatedSeth",
        [EntityType.Nyleth] = "defeatedFlowerQueen",
        [EntityType.LastJudge] = "defeatedLastJudge",
        [EntityType.GreatConchflies] = "defeatedCoralDrillers",
        [EntityType.RagingConchfly] = "defeatedCoralDrillerSolo",
        [EntityType.CrustKingKhann] = "defeatedCoralKing",
        [EntityType.WatcherAtTheEdge] = "defeatedGreyWarrior",
        [EntityType.Voltvyrm] = "defeatedZapCoreEnemy",
        [EntityType.SecondSentinel] = "defeatedSongChevalierBoss",
        [EntityType.TheUnravelled] = "wardBossDefeated",
        [EntityType.CogworkDancers] = "defeatedCogworkDancers",
        [EntityType.Trobbio] = "defeatedTrobbio",
        [EntityType.TormentedTrobbio] = "defeatedTormentedTrobbio",
        [EntityType.Broodmother] = "defeatedBroodMother",
        [EntityType.PlasmifiedZango] = "boss:PlasmifiedZango",
        [EntityType.Palestag] = "defeatedWhiteCloverstag",
        [EntityType.CloverDancers] = "defeatedCloverDancers",
        [EntityType.GargantGloom] = "boss:GargantGloom",
        [EntityType.SummonedSaviour] = "boss:SummonedSaviour",
        [EntityType.BellEater] = "boss:BellEater",
        [EntityType.Shakra] = "boss:Shakra",
        [EntityType.GarmondAndZaza] = "boss:GarmondAndZaza",
        [EntityType.LostGarmond] = "garmondBlackThreadDefeated",
        [EntityType.Pinstress] = "pinstressDuel",
        [EntityType.Widow] = "spinnerDefeated",
        [EntityType.FirstSinner] = "defeatedFirstWeaver",
        [EntityType.Phantom] = "defeatedPhantom",
        [EntityType.Lace] = "defeatedLace1",
        [EntityType.GrandMotherSilk] = "boss:GrandMotherSilk",
        [EntityType.LostLace] = "boss:LostLace",
        [EntityType.BayPirateBoss] = "bayPirateBossDefeated_posX",
        [EntityType.BayGullHuge] = "defeatedBayGull"
    };

    /// <summary>The defeat flag of a boss by its type, null where none is known.</summary>
    public static string? FlagOf(EntityType type) => FlagByType.TryGetValue(type, out var flag) ? flag : null;

    /// <summary>
    /// Whether a boss of one of these entity types can be the one of this defeat flag; null where that cannot be told.
    /// Uses no game code, the server asks. Flags of one boss share its name.
    /// </summary>
    public static bool? CanBe(IReadOnlyCollection<string> types, string flag) {
        if (types.Count == 0 || !ByFlag.TryGetValue(flag, out var boss) || boss.Name.Length == 0) return null;

        // Both fights of Coral_11: the pair is listed as the Raging Conchfly and the single one as the Great Conchflies
        if (flag is "defeatedCoralDrillers" or "defeatedCoralDrillerSolo") {
            return types.Any(t => t is nameof(EntityType.RagingConchfly) or nameof(EntityType.GreatConchflies));
        }

        return types.Any(
            t => Enum.TryParse(t, out EntityType type) && FlagByType.TryGetValue(type, out var own) &&
                 ByFlag[own].Name == boss.Name
        );
    }

    /// <summary>
    /// The name of a boss by its type, the same as in the messages; null where none is certain.
    /// </summary>
    /// <param name="type">The boss.</param>
    /// <param name="journal">The name in the journal, null where the record is not known.</param>
    public static string? Of(EntityType type, string? journal) {
        var name = FlagByType.TryGetValue(type, out var flag) ? ByFlag[flag].Shown(journal) : journal;
        return string.IsNullOrEmpty(name) ? null : name;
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
