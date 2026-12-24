using System;
using System.Collections.Generic;
using System.Linq;

namespace SSMP.Game.Client.Save;

/// <summary>
/// In a guest's own save only the fights count that were won before (in the own save) or while the guest was connected.
/// What the host's world had beaten at the join stays unbeaten in the own save, with everything that belongs to the
/// fight: its flags, its arena and the enemies of the arena. Story bosses are in the story bundle and not listed here,
/// and the game's mixed "cleared out" values have their own rule (<c>session</c>). Not used with "adopt host's story
/// progress".
/// </summary>
internal static class BossGroups {
    /// <summary>
    /// One fight. A proof is a PlayerData field or an arena item ("scene/id") whose value says that it is won; the
    /// proofs, members and items are all taken over or none of them.
    /// </summary>
    private record Group(
        string Name,
        string[] Proofs,
        string[]? Members = null,
        (string Scene, string Id)[]? Items = null
    );

    private static readonly Group[] Bosses = [
        new("Moss Mother", ["defeatedMossMother"], ["encounteredMossMother"], Items: [("Weave_03", "Boss Scene")]),
        new("Bell Beast", ["defeatedBellBeast"], ["encounteredBellBeast"]),
        new("Lace 1", ["defeatedLace1"], ["encounteredLace1"]),
        new("Widow", ["spinnerDefeated"], ["encounteredSpinner", "bellShrineBellhart"], Items: [("Belltown_Shrine", "Bellshrine Sequence Bellhart")]),
        new("Fourth Chorus", ["defeatedSongGolem"], ["encounteredSongGolem", "destroyedSongGolemRock"]),
        new("Cogwork Dancers", ["defeatedCogworkDancers"], ["encounteredCogworkDancers", "UnlockedMelodyLift"], Items: [("Cog_Dancers", "cog_lever")]),
        new("Clover Dancers", ["defeatedCloverDancers"], ["encounteredCloverDancers"], Items: [("Clover_10", "Dancer A"), ("Clover_10", "Dancer B")]),
        new("Second Sentinel", ["defeatedSongChevalierBoss"], ["encounteredSongChevalierBoss"]),
        new("First Sinner", ["defeatedFirstWeaver"], ["encounteredFirstWeaver"]),
        new("Seth", ["defeatedSeth"], ["encounteredSeth"]),
        new("Sister Splinter", ["defeatedSplinterQueen"], ["encounteredSplinterQueen"]),
        new("Nyleth", ["defeatedFlowerQueen"], ["encounteredFlowerQueen"]),
        new("Crust King Khann", ["defeatedCoralKing"], ["encounteredCoralKing"]),
        new("Trobbio", ["defeatedTrobbio"], ["encounteredTrobbio"]),
        new("Tormented Trobbio", ["defeatedTormentedTrobbio"], ["encounteredTormentedTrobbio", "tormentedTrobbioLurking"]),
        new("Moorwing", ["defeatedVampireGnatBoss"], ["encounteredVampireGnatBoss", "encounteredVampireGnat_05", "encounteredVampireGnat_07"]),
        new("Palestag", ["defeatedWhiteCloverstag"], ["encounteredWhiteCloverstag", "encounteredWhiteCloverstagMid", "whiteCloverPos"]),
        new("The Unravelled", ["wardBossDefeated"], ["wardBossEncountered"]),
        new("Watcher at the Edge", ["defeatedGreyWarrior"], ["wokeGreyWarrior", "greyWarriorDeathX"]),
        new("Skull Tyrant", ["skullKingDefeated"]),
        new("Skull Tyrant (town)", ["skullKingKilled"]),
        new("Skull Tyrant (Black Thread)", ["skullKingDefeatedBlackThreaded"]),
        new("Bonetown boss", ["DefeatedBonetownBoss"], ["EncounteredBonetownBoss"]),
        new("Swamp Shaman", ["DefeatedSwampShaman"]),
        new("Savage Beastfly", ["defeatedBoneFlyerGiant"]),
        new("Beastfly (golem room)", ["defeatedBoneFlyerGiantGolemScene"]),
        new("Broodmother", ["defeatedBroodMother", "Slab_16b/Battle Scene Broodmother"], Items: [("Slab_16b", "Battle Scene Broodmother")]),
        new("Great Conchflies", ["defeatedCoralDrillers"], ["encounteredCoralDrillers"], Items: [("Coral_11", "Driller A"), ("Coral_11", "Driller B")]),
        new("Raging Conchfly", ["defeatedCoralDrillerSolo", "Coral_27/Battle Scene"], ["encounteredCoralDrillerSolo"], Items: [("Coral_27", "Battle Scene")]),
        new("Signis and Gron", ["defeatedDockForemen"], ["encounteredDockForemen"], Items: [("Dock_09", "Dock Guard Thrower"), ("Dock_09", "Shield Dockworker")]),
        new("Disgraced Chef Lugoli", ["defeatedRoachkeeperChef", "Dust_Chef/Battle Scene"], Items: [("Dust_Chef", "Battle Scene")]),
        new("Father of the Flame", ["defeatedWispPyreEffigy"]),
        new("Voltvyrm", ["defeatedZapCoreEnemy"]),
        new("Zap guard", ["defeatedZapGuard1"]),
        new("Moss Evolver", ["defeatedMossEvolver"]),
        new("Skarrsinger Karmelita", ["defeatedAntQueen"]),
        new("Karmelita after the red memory", ["defeatedAntQueenAfterRedMemory"]),
        new("Ant Trapper", ["defeatedAntTrapper"], ["encounteredAntTrapper"]),
        new("Ant guard", ["ant02GuardDefeated", "Ant_02/Battle Scene"], Items: [("Ant_02", "Battle Scene")]),
        new("Ant merchant", ["antMerchantKilled"]),
        new("Church rhino", ["churchRhinoKilled"]),
        new("Jailer (Bone East)", ["boneEastJailerKilled"]),
        new("Jailer (Greymoor)", ["greymoor05_killedJailer"]),
        new("Roosting Crowman", ["killedRoostingCrowman"]),
        new("Crawfather", ["defeatedCrowCourt", "Room_CrowCourt/Battle Scene"], ["encounteredCrowCourt", "CrowCourtInSession"], Items: [("Room_CrowCourt", "Battle Scene")]),
        new("Coral bridge guard 1", ["defeatedCoralBridgeGuard1"]),
        new("Coral bridge guard 2", ["defeatedCoralBridgeGuard2"]),
        new("Guard (Bone East 25)", ["defeatedGuardBoneEast25", "Bone_East_25/Battle Scene"], Items: [("Bone_East_25", "Battle Scene")]),
        new("Rosary pilgrim (Bonegrave)", ["bonegraveRosaryPilgrimDefeated", "Bonegrave/Battle Scene"], Items: [("Bonegrave", "Battle Scene")]),
        new("Rosary pilgrim (Shellwood)", ["defeatedShellwoodRosaryPilgrim", "Shellgrave/Battle Scene"], Items: [("Shellgrave", "Battle Scene")]),
        new("Dice pilgrim", ["dicePilgrimDefeated"]),
        new("Lost Garmond", ["garmondBlackThreadDefeated"]),
        new("Rock Roller (Bone_01)", ["rockRollerDefeated_bone01"]),
        new("Rock Roller (Bone_06)", ["rockRollerDefeated_bone06"]),
        new("Rock Roller (Bone_07)", ["rockRollerDefeated_bone07"]),
        new("Roof crab", ["roofCrabDefeated"], ["roofCrabEncountered"]),
        new("Slab rubbish", ["slab_03_rubbishCleared"]),
        new("Bay town assault", ["defeatedBayTownAssault"], ["BayTownAssaultIsActive"]),
        new("Bay pirate captain", ["bayPirateBossDefeated_posX"], ["bayPirateBossFinalEncountered"], Items: [("Bay_Treasure_Island", "Bay Pirate Cannon A"), ("Bay_Treasure_Island", "Bay Pirate Cannon B")]),
        new("Giant gull", ["defeatedBayGull"], ["bayHugeGullAttackingTavern", "bayHugeGullChasedFromTavern", "bayTavernUpperGuardrailBroken", "bayTavernLowerPlatBroken", "bayTavernMiddlePlatBroken", "bayTavernUpperPlatBroken", "hugeGullPlumeState"], Items: [("Bay_Island_Pillars", "Bay Gull Large")]),
        new("Kelp pirate crew", ["defeatedKelpPirateCrew", "Bay_Cave_11/Battle Scene"], ["encounteredKelpPirateCrew"], Items: [("Bay_Cave_11", "Battle Scene")]),
        new("Blue Angel", ["defeatedBlueAngel"], ["encounteredBlueAngel"])
    ];

    /// <summary>
    /// The saved enemies (and other saved objects) inside an arena. Every world item with "Battle" and "Scene" in its ID
    /// is a fight of its own if no boss above has it.
    /// </summary>
    private static readonly Dictionary<(string Scene, string Arena), string[]> ArenaItems = new() {
        [("Ant_02", "Battle Scene")] = ["Bone Hunter Throw"],
        [("Ant_04_mid", "Battle Scene Black Thread")] = ["Bone Hunter", "Bone Hunter Child", "Bone Hunter Fly (1)", "Bone Hunter Fly (5)", "Bone Hunter Fly (6)"],
        [("Ant_05b", "Battle Scene")] = ["Bone Hunter Child", "Bone Hunter Child (1)", "Bone Hunter Child (3)"],
        [("Ant_21", "Battle Scene Extra")] = ["Bone Hunter Fly", "Bone Hunter Fly (1)"],
        [("Arborium_07", "Battle Scene")] = ["Arborium Keeper", "Arborium Keeper (1)"],
        [("Bay_Raft", "Battle Scene")] = ["Bay Fisher Fly", "Bay Fisher Long", "Bay Fisher Tall (1)", "Bay Fisher Tall (2)", "Bay Squid"],
        [("Bay_Ship_06", "Battle Scene")] = ["Bay Pirate Bomber", "Bay Pirate Cannon", "Bay Pirate Crab", "Bay Pirate Hook Fly Variant", "Bay Pirate Hookshot", "Bay Pirate Hookshot (1)"],
        [("Bone_01", "Battle Scene")] = ["Bone Goomba Large (1)", "Collapser Small (1)"],
        [("Chapel_Wanderer", "Battle Scene")] = ["Pilgrim 01", "Pilgrim 02", "Pilgrim 03", "Pilgrim 04", "Pilgrim Fly", "Pilgrim StaffWielder"],
        [("Dock_03c", "Battle Scene")] = ["Dock Bomber", "Dock Bomber (1)", "Dock Charger", "Dock Flyer", "Dock Worker", "Shield Dockworker", "Shield Dockworker (1)"],
        [("Dock_08", "Battle Scene")] = ["Dock Flyer", "Dock Flyer (1)", "Pilgrim 02", "Shield Dockworker"],
        [("Dust_03", "Battle Scene")] = ["Dustroach", "Roachfeeder Short"],
        [("Greymoor_04", "Black Thread Battle Scene")] = ["Farmer Catcher (1)", "Farmer Catcher (2)", "Farmer Catcher (3)", "Farmer Centipede", "Farmer Centipede (1)", "Roachfeeder Short"],
        [("Greymoor_20c", "Battle Scene")] = ["Farmer Catcher", "Farmer Catcher (1)", "Farmer Centipede", "Farmer Scissors", "Farmer Scissors (1)"],
        [("Shellgrave", "Battle Scene")] = ["Pilgrim 02", "Pilgrim 02 (1)", "Pilgrim BellThrower"],
        [("Shellwood_01b", "Battle Scene")] = ["Stick Insect", "Stick Insect Charger"],
        [("Slab_16", "Battle Cloaked Scene")] = ["Slab Fly Mid (1)", "Slab Fly Mid (2)", "Start Inspect"],
        [("Slab_16b", "Battle Scene Broodmother")] = ["Slab Fly Mid"],
        [("Slab_23", "Battle Scene")] = ["Slab Fly Mid", "Slab Fly Mid (1)"],
        [("Under_10", "Battle Scene")] = ["Pilgrim 03 Understore", "Pilgrim Staff Understore", "Understore Heavy (1)", "Understore Poker", "Understore Poker (1)", "Understore Small", "Understore Thrower", "Understore Thrower (1)"],
        [("Under_18", "Battle Scene")] = ["Pilgrim 03 Understore", "Pilgrim Staff Understore", "Understore Automaton EX", "Understore Automaton EX (1)", "Understore Heavy", "Understore Poker", "Understore Thrower"]
    };

    /// <summary>
    /// Values that the game sets by itself when it sees a won fight (<c>GameManager.TimePasses</c>, the invasion of the
    /// Skull Tyrant), with the defeat flags it looks at. In a guest's session it sees the host's, so these keep the own
    /// value unless one of those fights counts. The game sets them again once the own fight is won.
    /// </summary>
    private static readonly (string Value, string[] Flags)[] Followers = [
        ("skullKingWillInvade", ["skullKingDefeated"]),
        ("nuuVisiting_skullKing", ["skullKingDefeated"]),
        ("skullKingInvaded", ["skullKingKilled"]),
        ("skullKingAwake", ["skullKingKilled"]),
        ("skullKingBenchMended", ["skullKingKilled"]),
        ("skullKingPlatMended", ["skullKingKilled"]),
        ("boneBottomFuneral", ["skullKingKilled"]),
        ("shermaAtSteps", ["spinnerDefeated"]),
        ("MapperAppearInBellhart", ["spinnerDefeated"]),
        ("IsPinGallerySetup", ["spinnerDefeated"]),
        ("SpinnerDefeatedTimePassed", ["spinnerDefeated"]),
        ("belltownCrowdsReady", ["spinnerDefeated"]),
        ("coralDrillerSoloReady", ["defeatedCoralDrillers"]),
        ("nuuVisiting_coralDrillers", ["defeatedCoralDrillers"]),
        ("coralDrillerSoloEnemiesReturned", ["defeatedCoralDrillerSolo"]),
        ("nuuVisiting_splinterQueen", ["defeatedSplinterQueen"]),
        ("nuuVisiting_zapNest", ["defeatedZapCoreEnemy"]),
        ("bonegravePilgrimCrowdsCanReturn", ["bonegraveRosaryPilgrimDefeated"]),
        ("boneEastJailerClearedOut", ["boneEastJailerKilled"]),
        ("cloverDancerRegrowth", ["defeatedCloverDancers"]),
        ("wisp02_enemiesReturned", ["defeatedWispPyreEffigy"]),
        ("littleCrabsAppeared", ["roofCrabDefeated"]),
        ("wardWoken", ["wardBossDefeated"]),
        ("roachkeeperChefCorpsePrepared", ["defeatedRoachkeeperChef"]),
        ("swampMuckmanTallInvades", ["DefeatedSwampShaman"]),
        ("ShakraFinalQuestAppear", ["DefeatedSwampShaman"]),
        ("trobbioCleanedUp", ["defeatedTrobbio"]),
        ("dicePilgrimState", ["dicePilgrimDefeated", "defeatedCogworkDancers"]),
        ("citadelHalfwayComplete", ["defeatedCogworkDancers"]),
        ("garmondInSong01", ["defeatedCogworkDancers"]),
        ("garmondInSong02", ["defeatedCogworkDancers"]),
        ("garmondInSong13", ["defeatedCogworkDancers"]),
        ("garmondInSong17", ["defeatedCogworkDancers"])
    ];

    /// <summary>The own values of these are needed, they are no world values.</summary>
    public static IEnumerable<ushort> FollowerIndices =>
        Followers.Select(f => SaveDataMapping.Instance.PlayerDataIndices.TryGetValue(f.Value, out var i)
                     ? i
                     : (ushort?) null)
                 .Where(i => i != null)
                 .Select(i => i!.Value);

    /// <summary>The <see cref="Followers"/> that keep their own value.</summary>
    public static IEnumerable<(string Value, string[] Flags)> HeldFollowers(
        Func<ushort, bool> own,
        Func<ushort, bool> joined,
        Func<ushort, bool> live
    ) => Followers.Where(f => !f.Flags.Any(flag => Counts(flag, own, joined, live)));

    /// <summary>A fight with its values resolved to sync indices.</summary>
    internal record Fight(string Name, List<ushort> Proofs, List<ushort> Members);

    private static List<Fight>? _fights;

    private static List<Fight> Fights => _fights ??= Build();

    private static List<Fight> Build() {
        var mapping = SaveDataMapping.Instance;
        var items = mapping.PersistentBoolIndices.Concat(mapping.PersistentIntIndices).Select(kv => kv.Key)
                           .Where(key => mapping.IsWorldIndex(Index(key)!.Value))
                           .ToList();
        var arenas = items.Where(k => k.Id.Contains("Battle") && k.Id.Contains("Scene"))
                          .Select(k => (Scene: k.SceneName, Arena: k.Id))
                          .Where(a => !Bosses.Any(b => b.Items?.Contains(a) == true))
                          .Select(a => new Group(a.Scene + "/" + a.Arena, [a.Scene + "/" + a.Arena], null, [a]));

        var fights = new List<Fight>();
        foreach (var group in Bosses.Concat(arenas)) {
            var proofs = group.Proofs.Select(Resolve).Where(i => i != null).Select(i => i!.Value).ToList();
            var members = new List<string>(group.Members ?? []);
            members.AddRange(group.Proofs.Where(p => !p.Contains('/')));
            var indices = members.Select(Resolve).ToList();
            foreach (var item in group.Items ?? []) {
                indices.Add(Resolve(item.Scene + "/" + item.Id));
                if (ArenaItems.TryGetValue(item, out var inside)) {
                    indices.AddRange(inside.Select(id => Resolve(item.Scene + "/" + id)));
                }
            }

            fights.Add(
                new Fight(group.Name, proofs, indices.Where(i => i != null).Select(i => i!.Value).Distinct().ToList())
            );
        }

        return fights;
    }

    /// <summary>The sync index of a world value: a PlayerData field or "scene/id"; null if it is not one.</summary>
    private static ushort? Resolve(string name) {
        var slash = name.IndexOf('/');
        ushort? index;
        if (slash < 0) {
            index = SaveDataMapping.Instance.PlayerDataIndices.TryGetValue(name, out var pd) ? pd : null;
        } else {
            index = Index(new PersistentItemKey { SceneName = name.Substring(0, slash), Id = name.Substring(slash + 1) });
        }

        return index is { } i && SaveDataMapping.Instance.IsWorldIndex(i) ? i : null;
    }

    private static ushort? Index(PersistentItemKey key) {
        var mapping = SaveDataMapping.Instance;
        if (mapping.PersistentBoolIndices.TryGetValue(key, out var b)) return b;

        return mapping.PersistentIntIndices.TryGetValue(key, out var i) ? i : null;
    }

    /// <summary>The saved items of all fights: the own values of these are needed even if the host has none.</summary>
    public static IEnumerable<ushort> ItemIndices =>
        Fights.SelectMany(f => f.Members).Where(i => !SaveDataMapping.Instance.PlayerDataIndices.ContainsSecond(i));

    /// <summary>A value that says "happened": anything but false, zero or nothing.</summary>
    public static bool IsSet(byte[]? value) => value != null && value.Any(b => b != 0);

    private static bool IsProven(Fight fight, Func<ushort, bool> own, Func<ushort, bool> joined, Func<ushort, bool> live)
        => fight.Proofs.Any(i => own(i) || live(i) && !joined(i));

    /// <summary>
    /// The values that do not go into the own save: those of fights that the guest has not won (see the class), with the
    /// fights of each.
    /// </summary>
    public static Dictionary<ushort, List<Fight>> Held(
        Func<ushort, bool> own,
        Func<ushort, bool> joined,
        Func<ushort, bool> live
    ) {
        var held = new Dictionary<ushort, List<Fight>>();
        var taken = new HashSet<ushort>();
        foreach (var fight in Fights) {
            if (IsProven(fight, own, joined, live)) {
                taken.UnionWith(fight.Members);
                continue;
            }

            foreach (var member in fight.Members) {
                if (!held.TryGetValue(member, out var fights)) held[member] = fights = [];
                fights.Add(fight);
            }
        }

        foreach (var member in taken) held.Remove(member);
        return held;
    }

    /// <summary>
    /// Whether the guest counts the fight of this PlayerData flag as won. True for a flag that is no fight here.
    /// </summary>
    public static bool Counts(string flag, Func<ushort, bool> own, Func<ushort, bool> joined, Func<ushort, bool> live) {
        if (Resolve(flag) is not { } index) return true;

        var fights = Fights.Where(f => f.Proofs.Contains(index)).ToList();
        return fights.Count == 0 || fights.Any(f => IsProven(f, own, joined, live));
    }
}
