// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using HutongGames.PlayMaker;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client;

/// <summary>
/// A boss that teleports near its target picks spots inside its own range (<c>Tele X Min</c>..<c>Tele X Max</c>) and
/// sends <c>RETRY</c> until one is at the right distance from the target. In the plain game the target can not leave
/// the arena. In multiplayer it can stand outside (Blue Angel, the other player never went in): then no spot ever
/// fits, the FSM loops in the same frames until PlayMaker stops it for good. Such a retrying state reads the target
/// as if it stood at the nearest end of the range.
/// </summary>
internal partial class GamePatcher {
    private const string RetryEvent = "RETRY";

    /// <summary>Stands in for a target that is out of reach, only while one action reads it.</summary>
    private static GameObject? _reachStandIn;

    /// <summary>
    /// Substitutes the field of a retrying teleport state that reads a player outside the teleport range.
    /// </summary>
    /// <returns>Whether a field was substituted (the caller must then restore).</returns>
    private static bool TrySubstituteOutOfReach(FsmStateAction action, ref HeroReadSwap swap) {
        var fsm = action.Fsm;
        if (fsm == null || action.State == null || !HeroReadFields.TryGetValue(action.GetType(), out var fields)) {
            return false;
        }

        var min = fsm.Variables.FindFsmFloat("Tele X Min");
        var max = fsm.Variables.FindFsmFloat("Tele X Max");
        if (min == null || max == null || min.Value >= max.Value || !HasRetry(action.State) || !IsAggroSceneHost()) {
            return false;
        }

        foreach (var field in fields) {
            var value = field.Info.GetValue(action);
            var read = field.IsOwnerDefault
                ? value is FsmOwnerDefault { OwnerOption: OwnerDefaultOption.SpecifyGameObject } owner
                    ? owner.gameObject?.Value
                    : null
                : (value as FsmGameObject)?.Value;
            if (read == null || PlayerTargetRegistry.GetTrackedPlayerRoot(read) != read) continue;

            var position = read.transform.position;
            if (position.x >= min.Value && position.x <= max.Value) continue;

            if (_reachStandIn == null) {
                _reachStandIn = new GameObject("SSMP Reach Stand-In");
                Object.DontDestroyOnLoad(_reachStandIn);
            }

            var x = Mathf.Clamp(position.x, min.Value, max.Value);
            _reachStandIn.transform.position = new Vector3(x, position.y, position.z);
            var replacement = new FsmGameObject { Value = _reachStandIn };

            swap.Action = action;
            swap.Field0 = field.Info;
            if (field.IsOwnerDefault) {
                swap.Owner0 = (FsmOwnerDefault) value!;
                swap.Original0 = swap.Owner0.gameObject;
                swap.Owner0.gameObject = replacement;
            } else {
                swap.Original0 = (FsmGameObject) value!;
                field.Info.SetValue(action, replacement);
            }

            NoteOutOfReach(action, position.x, x);
            return true;
        }

        return false;
    }

    private static bool HasRetry(FsmState state) {
        foreach (var transition in state.Transitions) {
            if (transition.EventName == RetryEvent) return true;
        }

        return false;
    }

    private static float _nextReachEvent;

    private static void NoteOutOfReach(FsmStateAction action, float from, float to) {
        if (Time.unscaledTime < _nextReachEvent) return;

        _nextReachEvent = Time.unscaledTime + RedirectEventIntervalSeconds;
        TestEventLog.Log(
            "enemy_target_out_of_reach",
            ("object", action.Fsm.GameObject?.name), ("state", action.State?.Name), ("from", from), ("to", to)
        );
    }
}
