// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace SSMP.Game.Client.Room;

/// <summary>
/// The arena floor that a battle breaks (Under_10, FSM "Break" on "Battle Floor"). Only who was in the room saw it go;
/// who comes later loads it whole. The scene host says that it is gone, and it is then taken away as it ends up,
/// without the breaking itself.
/// </summary>
internal static class BrokenFloor {
    /// <summary>The name of the message about it, among the room's state.</summary>
    public const string Type = "floor";

    private const string Object = "Battle Floor";
    private const string Fsm = "Break";
    private const string Intact = "State 1";

    private static IEnumerable<PlayMakerFSM> Floors() =>
        UnityEngine.Object.FindObjectsByType<PlayMakerFSM>(FindObjectsInactive.Include, FindObjectsSortMode.None)
                   .Where(f => f.gameObject.name == Object && f.FsmName == Fsm &&
                               f.FsmStates.Any(s => s.Transitions.Any(t => t.EventName == "FLOOR BREAKER")));

    /// <summary>The room's floors that are broken or breaking right now.</summary>
    public static IEnumerable<Transform> Broken() => Floors()
        // Switched off by itself at its end; before its battle it has not even started
        .Where(f => !f.gameObject.activeSelf || !string.IsNullOrEmpty(f.ActiveStateName) && f.ActiveStateName != Intact)
        .Select(f => f.transform);

    /// <summary>
    /// Take away a floor that is gone for the scene host: "applied", "not_needed", or "later" while it has not started.
    /// Empty if this is no such floor.
    /// </summary>
    public static string Apply(Transform? floor) {
        var fsm = floor != null
            ? floor.GetComponents<PlayMakerFSM>().FirstOrDefault(f => f.FsmName == Fsm)
            : null;
        if (floor == null || fsm == null || floor.name != Object) return "";
        if (!floor.gameObject.activeSelf) return "not_needed";
        if (!fsm.isActiveAndEnabled || string.IsNullOrEmpty(fsm.ActiveStateName)) return "later";
        // Breaking here as well: it ends by itself
        if (fsm.ActiveStateName != Intact) return "not_needed";

        // What the states after the break leave behind
        Switch(fsm, "Cog Audio - After", true);
        Switch(fsm, "Cog Audio - Before", false);
        Switch(fsm, "Pre-Break Camlock", false);
        EventRegister.SendEvent("FLOOR BREAK");
        floor.gameObject.SetActive(false);
        return "applied";
    }

    private static void Switch(PlayMakerFSM fsm, string variable, bool on) {
        var target = fsm.FsmVariables.FindFsmGameObject(variable)?.Value;
        if (target != null) target.SetActive(on);
    }
}
