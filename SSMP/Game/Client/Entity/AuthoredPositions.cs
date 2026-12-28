// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections.Generic;
using System.Diagnostics;
using SSMP.Util;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SSMP.Game.Client.Entity;

/// <summary>
/// Where every object of a loaded room stood before any of its scripts ran. An entity is known to all players by an ID
/// made from the names and positions of its object, and a room moves some of them as soon as it starts, depending on
/// what has happened: a player who comes into the running fight of Skull Tyrant finds it already up in the roof. With
/// the position of that moment their ID differed from everyone else's, so nothing the scene host sent reached their copy
/// of the boss: it stayed switched off while the unseen one kept hurting them.
/// </summary>
internal static class AuthoredPositions {
    /// <summary>Local positions by instance ID, per loaded scene (by its handle).</summary>
    private static readonly Dictionary<int, Dictionary<int, Vector3>> Scenes = new();

    private static bool _installed;

    /// <summary>
    /// Starts recording. Unity reports a loaded scene after Awake and before the first Start, so before the first state
    /// of any FSM. Recorded whether or not connected: a player may join while standing in the room.
    /// </summary>
    public static void Install() {
        if (_installed) return;

        _installed = true;
        SSMP.Util.SceneEvents.SceneLoaded += (scene, _) => Record(scene);
        SceneManager.sceneUnloaded += scene => Scenes.Remove(scene.handle);
    }

    /// <summary>The local position the object had when its room was loaded, its current one for a later object.</summary>
    public static Vector3 Of(Transform transform) =>
        Scenes.TryGetValue(transform.gameObject.scene.handle, out var positions) &&
        positions.TryGetValue(transform.GetInstanceID(), out var position)
            ? position
            : transform.localPosition;

    private static void Record(Scene scene) {
        var watch = Stopwatch.StartNew();
        var positions = new Dictionary<int, Vector3>();
        foreach (var root in scene.GetRootGameObjects()) {
            foreach (var transform in root.GetComponentsInChildren<Transform>(true)) {
                positions[transform.GetInstanceID()] = transform.localPosition;
            }
        }

        Scenes[scene.handle] = positions;
        // Runs in the frame the room loads in: watched so that it never grows into a stutter
        TestEventLog.Log(
            "authored_positions",
            ("scene", scene.name), ("objects", positions.Count), ("ms", System.Math.Round(watch.Elapsed.TotalMilliseconds, 1))
        );
    }
}
