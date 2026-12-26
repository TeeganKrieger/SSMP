// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Linq;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Animation.Effects;

/// <summary>
/// The effect objects that the FSMs of the local hero keep in their variables, and remote copies of them.
/// </summary>
internal static class HeroObjects {
    /// <summary>
    /// Find an FSM on the local hero by name.
    /// </summary>
    public static PlayMakerFSM? Fsm(string fsmName) =>
        HeroController.instance.GetComponents<PlayMakerFSM>().FirstOrDefault(fsm => fsm.FsmName == fsmName);

    /// <summary>
    /// The object in the given variable of a hero FSM.
    /// </summary>
    public static GameObject? Get(string fsmName, string variable) {
        var fsm = Fsm(fsmName);
        return fsm ? fsm!.FsmVariables.FindFsmGameObject(variable)?.Value : null;
    }

    /// <summary>
    /// Show a copy of a hero effect object at a remote player, at the place it has on the hero. A copy of the same name
    /// is replaced.
    /// </summary>
    /// <returns>The copy, or null if the hero has no such object.</returns>
    public static GameObject? Show(
        GameObject parent,
        string fsmName,
        string variable,
        float lifetime
    ) {
        Hide(parent, variable);

        var source = Get(fsmName, variable);
        if (!source) {
            return null;
        }

        var hero = HeroController.instance.transform;
        var copy = RemoteCopy.Create(source!, parent.transform);
        copy.name = "SSMP " + variable;
        // Objects the hero has let go of (needles) are placed like on the hero by their original local position
        if (source!.transform.IsChildOf(hero)) {
            copy.transform.localPosition = hero.InverseTransformPoint(source.transform.position);
        }

        copy.DestroyAfterTime(lifetime);
        return copy;
    }

    /// <summary>
    /// Remove a copy that <see cref="Show"/> made.
    /// </summary>
    public static void Hide(GameObject parent, string variable) {
        var existing = parent.FindGameObjectInChildren("SSMP " + variable);
        if (existing) {
            // Destroy is deferred: rename so that nothing finds it again in this frame
            existing!.name = "Removed";
            Object.Destroy(existing);
        }
    }
}
