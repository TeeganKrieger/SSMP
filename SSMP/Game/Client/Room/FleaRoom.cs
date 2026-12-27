// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Linq;
using SSMP.Game.History;
using SSMP.Util;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client.Room;

/// <summary>
/// A flea that another player rescued leaves this room too. The flag is the world's and arrives with the save sync,
/// but the room only asks it when it is loaded. So when it turns true under the local player's eyes, the flea here is
/// freed the way the game does it: cage, barrel or branches break, or it wakes, and it flies off.
/// </summary>
internal class FleaRoom {
    /// <summary>The state with which each kind of flea is freed, the first one an FSM has.</summary>
    private static readonly string[] Free = ["Cut Loose", "Cut", "Break", "Rescue 1", "Save", "Set Flea Dir"];

    /// <summary>States in which one still waits to be rescued.</summary>
    private static readonly string[] Waiting = [
        "Idle", "Hit", "Hit L", "Hit R", "Check", "Check Heavy", "Topple Back", "Alert", "To Alert", "To Idle",
        "Check Range", "Sleeping", "Range Check", "Check LOS", "Wriggle", "Ready To Save", "Pause", "Idle Bliz", "Cry",
        "Heavy Hit"
    ];

    /// <summary>The child that flies off; it is switched on by whoever frees the flea.</summary>
    private const string Flight = "Flea Rescue Activation";

    /// <summary>Kratt, the caravan's leader, is a flea too, strung up in one room and with a flag of his own.</summary>
    private const string KrattScene = "Greymoor_24";

    private const string KrattName = "Caravan Lech Strung Up";

    private string? _scene;
    private string _flag = "";
    private bool _saved;
    private float _next;

    public void Clear() => _scene = null;

    public void Update() {
        if (Time.unscaledTime < _next) return;

        _next = Time.unscaledTime + 0.25f;
        var gameManager = global::GameManager.instance;
        var data = PlayerData.instance;
        if (!gameManager || data == null || gameManager.IsInSceneTransition || !HeroController.instance) return;

        var scene = gameManager.GetSceneNameString();
        var first = scene != _scene;
        if (first) {
            _scene = scene;
            _flag = scene == KrattScene ? "CaravanLechSaved" : "SavedFlea_" + scene;
        }

        // Most rooms have no flea, and no flag
        if (!WorldEvents.Fleas.ContainsKey(_flag)) return;

        var was = _saved;
        _saved = data.GetBool(_flag);
        // True from the start: the room hid it by itself
        if (first || was || !_saved) return;

        try {
            FreeAll(scene);
        } catch (Exception e) {
            Logging.Logger.Warn($"Could not let the flea of this room go:\n{e}");
        }
    }

    private static void FreeAll(string scene) {
        foreach (var fsm in Object.FindObjectsByType<PlayMakerFSM>(FindObjectsSortMode.None)) {
            var name = fsm.gameObject.name;
            if (name == Flight || !name.StartsWith("Flea Rescue", StringComparison.Ordinal) &&
                !name.StartsWith("Flea Slab Cage", StringComparison.Ordinal) && name != KrattName &&
                !name.StartsWith("Snowflake Chunk - Flea", StringComparison.Ordinal)) continue;

            var states = fsm.FsmStates;
            var free = Free.FirstOrDefault(f => states.Any(s => s.Name == f));
            if (free == null || !fsm.gameObject.activeInHierarchy || !Waiting.Contains(fsm.ActiveStateName)) continue;

            // Freed here already: it is on its way
            if (fsm.GetComponentsInChildren<Transform>(true).Any(t => t.name == Flight && t.gameObject.activeSelf)) {
                continue;
            }

            // The snow that holds one switches its FSM off until it is struck
            fsm.enabled = true;
            fsm.SetState(free);
            TestEventLog.Log("flea_freed_here", ("scene", scene), ("object", name), ("state", free));
        }
    }
}
