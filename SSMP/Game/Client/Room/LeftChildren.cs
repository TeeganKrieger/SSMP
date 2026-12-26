// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using HutongGames.PlayMaker.Actions;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Room;

/// <summary>
/// A room script may count the children of a folder to see how many of its enemies are back (the husks of The
/// Unravelled). For enemies that the scene host runs, only the copy is taken out of the folder: the original stays in
/// it, so everybody else would count all of them at once and their script would run ahead of the fight.
/// </summary>
internal static class LeftChildren {
    /// <summary>Per folder the copies whose entity the scene host has taken out of it.</summary>
    private static readonly ConditionalWeakTable<GameObject, HashSet<GameObject>> Left = new();

    /// <summary>The scene host's entity left the folder of its original, or came back to it.</summary>
    /// <param name="copy">The client copy of the entity.</param>
    /// <param name="folder">The parent of its original.</param>
    /// <param name="home">Whether the entity has a parent now; taken out means that it has none.</param>
    public static void Note(GameObject copy, GameObject folder, bool home) {
        if (home) {
            if (Left.TryGetValue(folder, out var copies)) copies.Remove(copy);
            return;
        }

        if (Left.GetOrCreateValue(folder).Add(copy)) {
            TestEventLog.Log("folder_child_left", ("folder", folder.name), ("object", copy.name));
        }
    }

    /// <summary>
    /// This player becomes the scene host and runs the original of an enemy that leaves a folder of the room and comes
    /// back to it. The original never moved and never ran the state that notes the folder: it gets the folder, so that
    /// it can come back (the Slammers of The Unravelled would stay outside for good), and it is taken out if the enemy
    /// is out now, so that it is not counted as back.
    /// </summary>
    /// <param name="fsm">An FSM of the original.</param>
    /// <param name="folder">The parent that the original has in the room.</param>
    /// <param name="state">The state that the previous scene host's enemy is in, or empty.</param>
    public static void TakeOver(PlayMakerFSM fsm, GameObject folder, string state) {
        // An arena wave counts its children itself and has its own handling
        if (folder.GetComponentInParent<BattleWave>(true) != null) return;

        var leaving = new HashSet<string>();
        var returning = new List<(string State, SetParent Action)>();
        foreach (var fsmState in fsm.FsmStates) {
            foreach (var action in fsmState.Actions) {
                if (action is not SetParent { Enabled: true } move ||
                    fsm.Fsm.GetOwnerDefaultTarget(move.gameObject) != fsm.gameObject) continue;

                if (!string.IsNullOrEmpty(move.parent.Name)) returning.Add((fsmState.Name, move));
                else if (move.parent.Value == null) leaving.Add(fsmState.Name);
            }
        }

        if (leaving.Count == 0 || returning.Count == 0) return;

        // Before it is switched on, which reads a save's note that it was killed
        if (fsm.TryGetComponent<HealthManager>(out var health)) HuskWatch.Revive(health);

        var filled = 0;
        foreach (var (_, move) in returning) {
            if (move.parent.Value != null) continue;

            move.parent.Value = folder;
            filled++;
        }

        // Also what was noted beside the folder, like the room script that a dying husk reports to
        foreach (var action in fsm.FsmStates.SelectMany(s => s.Actions)) {
            var (store, value) = action switch {
                GetParent get when fsm.Fsm.GetOwnerDefaultTarget(get.gameObject) == fsm.gameObject =>
                    (get.storeResult, folder),
                GetGrandParent get when fsm.Fsm.GetOwnerDefaultTarget(get.gameObject) == fsm.gameObject =>
                    (get.storeResult, folder.transform.parent ? folder.transform.parent.gameObject : null),
                _ => (null, null)
            };
            if (store == null || store.Value != null || value == null) continue;

            store.Value = value;
            filled++;
        }

        // Home: in the states from the return on, up to where the enemy leaves again
        var home = new HashSet<string>();
        var next = new Stack<string>(returning.Select(r => r.State));
        while (next.Count > 0) {
            var name = next.Pop();
            if (leaving.Contains(name) || !home.Add(name)) continue;

            foreach (var transition in fsm.FsmStates.FirstOrDefault(s => s.Name == name)?.Transitions ?? []) {
                next.Push(transition.ToState);
            }
        }

        var isHome = string.IsNullOrEmpty(state) || home.Contains(state);
        fsm.transform.SetParent(isHome ? folder.transform : null, true);
        TestEventLog.Log(
            "folder_child_taken_over", ("object", fsm.gameObject.name), ("folder", folder.name), ("state", state),
            ("home", isHome), ("filled", filled)
        );
    }

    /// <summary>
    /// A children count was taken: leave out those that are away. A scene host runs the originals and counts them as
    /// they are, and forgets what was noted before it took over.
    /// </summary>
    public static void Correct(GetChildCount action, bool sceneHost) {
        var folder = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        if (folder == null || !Left.TryGetValue(folder, out var copies)) return;

        if (sceneHost) {
            Left.Remove(folder);
            return;
        }

        copies.RemoveWhere(copy => copy == null);
        if (copies.Count == 0 || action.storeResult.IsNone) return;

        var counted = action.storeResult.Value;
        action.storeResult.Value = System.Math.Max(0, counted - copies.Count);
        TestEventLog.Log(
            "folder_count_corrected", ("folder", folder.name), ("counted", counted),
            ("result", action.storeResult.Value)
        );
    }
}
