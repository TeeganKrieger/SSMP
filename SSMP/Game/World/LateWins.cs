using System;
using System.Linq;

namespace SSMP.Game.World;

/// <summary>
/// The bosses whose defeat flag the game writes some seconds after the fight can no longer be lost, and which need
/// nothing more from the player until then. Who quits, crashes or walks out in between would lose the win: the scene
/// host tells the server when its script gets to one of these states, and the server stores the flag if the game is
/// left no time to (see ServerLateWins). Not here: a win that still takes an input (Widow's bind). A talk after the
/// kill is here only where what it gives still reaches the players once the flag is stored.
/// </summary>
internal static class LateWins {
    /// <summary>
    /// The scene, the flag, the script and its object, and the states that only follow the win. Phantom: the states
    /// after the parry that lands, none of the missed one (which fights on) or of the parries within the fight. The
    /// others: the corpse's own way to the state that writes the flag.
    /// </summary>
    private static readonly (string Scene, string Flag, string Fsm, string Object, string[] States)[] All = [
        // The heart bosses: their own record (HeartBossWin) only comes with the heart, for Bell Beast some 10 s after
        // the kill. These are her corpse's and the Unravelled's way there, and Lace's corpse for the same
        ("Bone_05", "defeatedBellBeast", "Death", "Bone Beast Corpse",
            ["Stagger", "Steam", "Blow", "Submerge", "End Pause", "End"]),
        ("Ward_02", "wardBossDefeated", "Control", "Conductor Boss", ["Die", "Death Steam", "Death Blow"]),
        ("Ward_02", "wardBossDefeated", "Control", "Boss Scene", ["Death Steam", "Death Explode"]),
        ("Song_Tower_01", "defeatedLaceTower", "Control", "Corpse Lace2",
            ["Start", "Constrain X?", "Stagger", "Steam", "Blow", "Air", "Land"]),
        ("Organ_01", "defeatedPhantom", "Control", "Phantom", [
            "Parry Facing", "Hornet Face L", "Hornet Face R", "Hornet Parry", "Raise Phantom", "Cross Slash",
            "Cross Slash End", "Blood Stream", "Death Steam", "Death Explode", "Fade To Black"
        ]),
        ("Bay_Cave_10", "defeatedBlueAngel", "Death", "Corpse Blue Angel", CorpseStates()),
        ("Bay_Cave_11", "defeatedKelpPirateCrew", "Death", "Corpse Bay Pirate Hulk Kelp", CorpseStates()),
        ("Bay_Island_Pillars", "defeatedBayGull", "Death", "Corpse Bay Gull Huge New", CorpseStates()),
        ("Bay_Island_Tavern", "defeatedBayGull", "Death", "Corpse Bay Gull Huge New", CorpseStates()),
        // Her long death, some 14 s of it. The game itself drops the win if its player dies before the end; here it
        // stays won, as after every boss that is beaten
        ("Coral_Judge_Arena", "defeatedLastJudge", "Control", "Corpse Last Judge", [
            "Death Start", "Fall", "Land", "Start Chant", "Steam 1", "Steam 2", "Dots", "Spark", "Flame",
            "Damager Check", "Explode", "Final Blow", "Break 1", "Break 2", "Break 3", "Break 4"
        ]),
        // Only the flag is the world's: the room shows its memory orbs to whoever comes after, too
        ("Clover_19", "defeatedWhiteCloverstag", "Disappear", "Corpse White Cloverstag", [
            "Wait Frame", "Stagger", "Tele Out", "Tele Out Effect", "Tele In", "Steam", "Blow", "Disappear Start",
            "Disappear"
        ]),
        // The corpse waits for its talk to be clicked through. The mirror then lies in the room for the flag
        ("Library_13", "defeatedTormentedTrobbio", "Control", "Corpse Tormented Trobbio", [
            "Stagger", "Steam", "Blow", "Air", "Land", "Spin To Centre?", "Spin L", "Spin R", "Do Spin",
            "Check Talk Pos", "L", "R", "Interactable", "Dialogue", "End Dialogue", "Death Pose 2", "Death Stream",
            "Leave Shake", "Leave", "Leave End", "Take Control", "Hero Facing", "Hero Is L", "Hero Is R",
            "Capture Hero", "Outro Shake", "Outro Convo", "End Dialogue 1", "Dialogue Pause"
        ]),
        // The dying knight waits to be talked to. His Reserve Bind is a shared reward, see NeedsSharedRewards
        ("Hang_07", "defeatedSongChevalierBoss", "Death", "Corpse Song Knight", KnightStates()),
        ("Hang_17b", "defeatedSongChevalierBoss", "Death", "Corpse Song Knight", KnightStates()),
        // The beaten captain waits to be talked to, and the talk gives nothing. Only the assault of the town: on the
        // island her script goes another way
        ("Bay_01", "defeatedBayTownAssault", "Control", "Bay Pirate Boss", [
            "Bay Death Start", "Bay Death Air", "Bay Death Land", "Death Facing", "Death L", "Death R", "Activate NPC"
        ])
    ];

    /// <summary>
    /// Where no single state says it: the switches of a script that are all set once the fight is won. Forebrothers:
    /// each brother sets his on the hit that fells him, so both together mean the second is down too.
    /// </summary>
    private static readonly (string Scene, string Flag, string Fsm, string Object, string[] Switches)[] AllSet = [
        ("Dock_09", "defeatedDockForemen", "Music End", "Boss Scene", ["Slasher Defeated", "Thrower Defeated"])
    ];

    private static string[] CorpseStates() => ["Stagger", "Steam", "Blow"];

    private static string[] KnightStates() => [
        "Death Hit", "Steam", "Blow", "Death Air", "Force Facing?", "Face L", "Face R", "Land", "Activate NPC",
        "Set Talk Pos L", "Set Talk Pos R", "NPC Idle", "Convo A 1", "Convo A 2", "Convo A 3", "Stand Up",
        "Complete Quest", "Convo B"
    ];

    /// <summary>
    /// Whether the talk that sets the flag gives something that reaches the others only as a shared boss reward.
    /// With those off a stored flag would take it away from everybody, so the boss comes back instead.
    /// </summary>
    public static bool NeedsSharedRewards(string scene) => FlagOf(scene) == "defeatedSongChevalierBoss";

    /// <summary>What the game sets together with a flag and has to be stored with it, null for nothing.</summary>
    public static string? AlsoSet(string flag) => flag == "defeatedBellBeast" ? "bonebottomQuestBoardFixed" : null;

    /// <summary>The flag of the late win of a scene, null if it has none.</summary>
    public static string? FlagOf(string scene) =>
        All.FirstOrDefault(win => win.Scene == scene).Flag ?? AllSet.FirstOrDefault(win => win.Scene == scene).Flag;

    /// <summary>Whether the switches of this script say that the boss of the scene is beaten.</summary>
    public static bool ShowsSwitches(string scene, string fsm, string objectName, Func<string, bool> isSet) =>
        AllSet.Any(
            win => win.Scene == scene && win.Fsm == fsm && objectName == win.Object && win.Switches.All(isSet)
        );

    /// <summary>Whether this script in this state says that the boss of the scene is beaten.</summary>
    public static bool Shows(string scene, string fsm, string objectName, string state) =>
        All.Any(
            win => win.Scene == scene && win.Fsm == fsm && win.States.Contains(state) &&
                   (objectName == win.Object || objectName.StartsWith(win.Object + "(", StringComparison.Ordinal))
        );
}
