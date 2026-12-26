// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using MonoMod.RuntimeDetour;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client.Room;

/// <summary>
/// The plate of the Architect's melody (Cog_09) is each player's own: who stands on it plays the melody, and the game
/// holds that one until it is played. Nobody else is pulled in: they learn it as the other shared melodies, and their
/// puzzle then stands as that of somebody who has it.
/// </summary>
internal class MelodyPlate {
    private const string PuzzleFsm = "Cylinder States";
    private const string Known = "Has Melody";

    /// <summary>The states of the puzzle before it takes hold of the player.</summary>
    private static readonly HashSet<string> NotYet = [
        "Wait For Notify", "All Complete?", "All Complete? 2", "Set Complete", "Just Complete", "Pressure Plate Raise"
    ];

    private readonly Func<bool> _connected;
    private readonly List<Hook> _hooks = [];

    /// <summary>The puzzle of the room, found once after entering it.</summary>
    private PlayMakerFSM? _puzzle;

    private bool _looked;

    public MelodyPlate(Func<bool> connected) {
        _connected = connected;
    }

    public static bool Is(Component plate) =>
        plate.GetComponentsInParent<PlayMakerFSM>(true).Any(f => f.FsmName == PuzzleFsm);

    public void RegisterHooks() {
        try {
            _hooks.Add(new Hook(
                typeof(PressurePlateBase).GetMethod("OnTouchStart", BindingFlags.Instance | BindingFlags.NonPublic),
                (Action<Action<PressurePlateBase, GameObject>, PressurePlateBase, GameObject>) ((orig, self, other) => {
                    // Without a needolin the game would hold this player for good
                    if (_connected() && PlayerData.instance is { hasNeedolin: false } && Is(self)) return;

                    orig(self, other);
                })
            ));
        } catch (Exception e) {
            Logger.Warn($"Could not hook the pressure plates: {e.Message}");
        }
    }

    public void DeregisterHooks() {
        foreach (var hook in _hooks) hook.Dispose();
        _hooks.Clear();
        Clear();
    }

    public void Clear() {
        _puzzle = null;
        _looked = false;
    }

    public void Update(float sinceEntry) {
        if (!_looked) {
            if (sinceEntry < 0.5f) return;

            _looked = true;
            _puzzle = Object.FindObjectsByType<PlayMakerFSM>(FindObjectsSortMode.None)
                            .FirstOrDefault(f => f.FsmName == PuzzleFsm);
        }

        if (!_puzzle || PlayerData.instance is not { HasMelodyArchitect: true } ||
            !NotYet.Contains(_puzzle!.ActiveStateName)) return;

        TestEventLog.Log("melody_known", ("state", _puzzle.ActiveStateName));
        _puzzle.SetState(Known);
    }
}
