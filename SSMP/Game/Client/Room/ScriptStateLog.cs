// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Room;

/// <summary>
/// Play-test log only: the steps of scripted lifts and toll machines, which have no sync of their own yet. A recording
/// then shows which script a player's game ran and when.
/// </summary>
internal class ScriptStateLog {
    private static readonly string[] Words = ["lift", "toll"];

    /// <summary>Whether an FSM is one of them, by instance id: names are read once.</summary>
    private readonly Dictionary<int, bool> _watched = new();

    public void Clear() => _watched.Clear();

    public void OnState(PlayMakerFSM fsm, string from, string to) {
        if (!fsm) return;

        var id = fsm.GetInstanceID();
        if (!_watched.TryGetValue(id, out var watched)) _watched[id] = watched = IsWatched(fsm.transform);
        if (!watched) return;

        TestEventLog.Log(
            "room_script_state", ("scene", SceneUtil.GetCurrentSceneName()), ("object", RoomSync.PathOf(fsm.transform)),
            ("fsm", fsm.FsmName), ("from", from), ("state", to)
        );
    }

    private static bool IsWatched(Transform? transform) {
        for (; transform; transform = transform!.parent) {
            var name = transform!.name;
            foreach (var word in Words) {
                if (name.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
        }

        return false;
    }
}
