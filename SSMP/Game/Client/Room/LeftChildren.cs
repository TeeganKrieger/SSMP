using System.Collections.Generic;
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
