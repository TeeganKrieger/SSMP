// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client.Arena;

/// <summary>
/// Some fights have gates that never get a close event: they are inactive until the fight activates them, and their FSM
/// starts in a closed state (Widow in Belltown_Shrine). So the state of the gate FSMs is watched as well.
/// </summary>
internal partial class ArenaSync {
    private const string GateFsmName = "BG Control";

    /// <summary>Seconds after the scene change before a gate counts as seen open: many objects start inactive.</summary>
    private const float GateWatchDelay = 2f;

    private class GateWatch {
        public PlayMakerFSM Fsm = null!;
        /// <summary>It was away or open before. A door that is always shut says nothing about a fight.</summary>
        public bool SeenOpen;
        /// <summary>The state differed from the known one in the last tick already.</summary>
        public bool Differs;
        /// <summary>It closed without an event, so it may also go without one.</summary>
        public bool ByState;
        /// <summary>Kept, because a destroyed gate is open too.</summary>
        public Gate? Gate;
    }

    private readonly List<GateWatch> _gateWatches = [];

    private void ScanGateWatches() {
        foreach (var fsm in Object.FindObjectsByType<PlayMakerFSM>(
                     FindObjectsInactive.Include, FindObjectsSortMode.None
                 )) {
            if (fsm.FsmName == GateFsmName && !_gateWatches.Exists(w => w.Fsm == fsm) && !IsBattleSceneGate(fsm)) {
                _gateWatches.Add(new GateWatch { Fsm = fsm });
            }
        }
    }

    private static bool IsInClosedState(PlayMakerFSM fsm) =>
        fsm.isActiveAndEnabled && fsm.ActiveStateName is "Close 1" or "Close 2" or "Quick Close" or "Double Close";

    /// <summary>Shut ever since the room loaded (Widow's gates are).</summary>
    private static bool ShutSinceLoad(GateWatch watch) =>
        watch.Fsm != null && !watch.SeenOpen && IsInClosedState(watch.Fsm);

    /// <summary>
    /// Whether a shut gate stands between two spots, at the height of the first: from there the second cannot be walked
    /// to. Widow's gates shut who comes later out of her fight, and as gates shut since the room loaded they count as no
    /// doors.
    /// </summary>
    public bool IsBehindShutGate(Vector2 from, Vector2 to) {
        var left = Mathf.Min(from.x, to.x);
        var right = Mathf.Max(from.x, to.x);
        foreach (var watch in _gateWatches) {
            if (watch.Fsm == null || !IsInClosedState(watch.Fsm)) continue;

            foreach (var collider in watch.Fsm.GetComponentsInChildren<Collider2D>()) {
                if (!collider.enabled || collider.isTrigger) continue;

                var bounds = collider.bounds;
                if (bounds.min.x > left && bounds.max.x < right && from.y >= bounds.min.y - 1f &&
                    from.y <= bounds.max.y + 1f) return true;
            }
        }

        return false;
    }

    /// <summary>Seconds a gate that was shut must stand open before that is reported without an event.</summary>
    private const float OpenedSteadySeconds = 2f;

    /// <summary>
    /// Scene host: a room may open its gates without a gate event (Crawfather's does after the win). The reported state
    /// then stays closed, and whoever enters later is told to shut the doors. So report what stands open.
    /// </summary>
    private void ReportOpenedGates() {
        if (_muted) return;

        foreach (var gate in _gates.Values) {
            // Only one that can be looked at: a room part that is switched off says nothing
            if (!gate.WasClosed || gate.Fsm == null || !gate.Fsm.isActiveAndEnabled) {
                gate.SeenShut &= gate.WasClosed;
                gate.OpenSince = 0f;
                continue;
            }

            var shut = IsShut(gate.Fsm.gameObject);
            gate.SeenShut |= shut;
            if (shut || !gate.SeenShut || IsInClosedState(gate.Fsm)) {
                gate.OpenSince = 0f;
                continue;
            }

            if (gate.OpenSince <= 0f) gate.OpenSince = Time.unscaledTime;
            if (Time.unscaledTime - gate.OpenSince < OpenedSteadySeconds) continue;

            gate.Closed = gate.LocalClose = gate.WasClosed = gate.SeenShut = false;
            gate.OpenSince = 0f;
            Send(ArenaDataKind.Gate, gate.Key, (byte) ArenaGateState.Open, 0);
            TestEventLog.Log(
                "arena_gate_sent",
                ("scene", CurrentScene), ("key", gate.Key), ("state", nameof(ArenaGateState.Open)),
                ("by", "stands_open"), ("fsmState", gate.Fsm.ActiveStateName)
            );
        }
    }

    private void TickGateWatches() {
        foreach (var watch in _gateWatches) {
            var closed = watch.Fsm != null && IsInClosedState(watch.Fsm);
            if (!closed && !watch.ByState) {
                watch.SeenOpen |= Time.unscaledTime - _sceneLoadedAt > GateWatchDelay;
                watch.Differs = false;
                continue;
            }

            if (!watch.SeenOpen) continue;

            var gate = watch.Fsm != null ? watch.Gate = GetGate(watch.Fsm) : watch.Gate;
            if (gate == null) continue;

            if (gate.Closed == closed) {
                watch.Differs = false;
                if (!closed) watch.ByState = false;
                continue;
            }

            // Twice in a row: the event that belongs to it may still be on its way
            if (!watch.Differs) {
                watch.Differs = true;
                continue;
            }

            watch.Differs = false;
            watch.ByState = closed;
            gate.Closed = closed;
            gate.LocalClose = closed;
            if (_muted || !IsHost || gate.WasClosed == closed) continue;

            gate.WasClosed = closed;
            var state = closed ? ArenaGateState.Closed : ArenaGateState.Open;
            Send(ArenaDataKind.Gate, gate.Key, (byte) state, 0);
            TestEventLog.Log(
                "arena_gate_sent",
                ("scene", CurrentScene), ("key", gate.Key), ("state", state.ToString()), ("by", "state")
            );
        }
    }
}
