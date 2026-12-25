using System;
using System.Linq;

namespace SSMP.Game.World;

/// <summary>
/// The bosses whose defeat flag the game writes some seconds after the fight can no longer be lost, and which need
/// nothing more from the player until then. Who quits, crashes or walks out in between would lose the win: the scene
/// host tells the server when its script gets to one of these states, and the server stores the flag if the game is
/// left no time to (see ServerLateWins). Not here: a win that still takes an input (Widow's bind), or a talk.
/// </summary>
internal static class LateWins {
    /// <summary>
    /// The scene, the flag, the script and its object, and the states that only follow the win. Phantom: the states
    /// after the parry that lands, none of the missed one (which fights on) or of the parries within the fight. The
    /// others: the corpse's own way to the state that writes the flag.
    /// </summary>
    private static readonly (string Scene, string Flag, string Fsm, string Object, string[] States)[] All = [
        ("Organ_01", "defeatedPhantom", "Control", "Phantom", [
            "Parry Facing", "Hornet Face L", "Hornet Face R", "Hornet Parry", "Raise Phantom", "Cross Slash",
            "Cross Slash End", "Blood Stream", "Death Steam", "Death Explode", "Fade To Black"
        ]),
        ("Bay_Cave_10", "defeatedBlueAngel", "Death", "Corpse Blue Angel", CorpseStates()),
        ("Bay_Cave_11", "defeatedKelpPirateCrew", "Death", "Corpse Bay Pirate Hulk Kelp", CorpseStates()),
        ("Bay_Island_Pillars", "defeatedBayGull", "Death", "Corpse Bay Gull Huge New", CorpseStates()),
        ("Bay_Island_Tavern", "defeatedBayGull", "Death", "Corpse Bay Gull Huge New", CorpseStates())
    ];

    private static string[] CorpseStates() => ["Stagger", "Steam", "Blow"];

    /// <summary>The flag of the late win of a scene, null if it has none.</summary>
    public static string? FlagOf(string scene) => All.FirstOrDefault(win => win.Scene == scene).Flag;

    /// <summary>Whether this script in this state says that the boss of the scene is beaten.</summary>
    public static bool Shows(string scene, string fsm, string objectName, string state) =>
        All.Any(
            win => win.Scene == scene && win.Fsm == fsm && win.States.Contains(state) &&
                   (objectName == win.Object || objectName.StartsWith(win.Object + "(", StringComparison.Ordinal))
        );
}
