// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Reflection;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Entity;

/// <summary>
/// The original of a synced enemy is switched off before it starts for a player who is not the scene host. It listens
/// for the room being saved but has not read what was saved, so it wrote "alive" over this player's own note of the
/// enemy's death. What never started has nothing to say: a noted death stays.
/// </summary>
internal static class UnstartedItems {
    private static readonly FieldInfo? StartedField = typeof(PersistentItem<bool>).GetField(
        "started", BindingFlags.Instance | BindingFlags.NonPublic
    );

    /// <summary>
    /// Save the room, and put back the saved "true" of the items of these objects that never started.
    /// </summary>
    /// <param name="originals">The originals of the synced enemies.</param>
    /// <param name="save">The game's save of the room.</param>
    public static void KeepOver(IEnumerable<GameObject> originals, System.Action save) {
        var kept = new List<(string Object, string Scene, string Id, bool Semi)>();
        var sceneData = SceneData.instance;
        foreach (var original in originals) {
            if (original == null || sceneData == null) continue;

            foreach (var item in original.GetComponentsInChildren<PersistentBoolItem>(true)) {
                if (StartedField?.GetValue(item) is not false) continue;

                var data = item.ItemData;
                var id = string.IsNullOrEmpty(data.ID) ? item.name : data.ID;
                var scene = string.IsNullOrEmpty(data.SceneName)
                    ? global::GameManager.GetBaseSceneName(item.gameObject.scene.name)
                    : data.SceneName;
                if (sceneData.PersistentBools.TryGetValue(scene, id, out var saved) && saved.Value) {
                    kept.Add((item.name, scene, id, saved.IsSemiPersistent));
                }
            }
        }

        save();

        foreach (var (name, scene, id, semi) in kept) {
            if (sceneData!.PersistentBools.TryGetValue(scene, id, out var now) && now.Value) continue;

            sceneData.PersistentBools.SetValue(
                new PersistentItemData<bool> { ID = id, SceneName = scene, Value = true, IsSemiPersistent = semi }
            );
            TestEventLog.Log("unstarted_item_kept", ("scene", scene), ("id", id), ("object", name));
        }
    }
}
