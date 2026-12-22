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

    /// <summary>Not shut ever since the room loaded (Widow's gates are), or nothing is known yet.</summary>
    private static bool MayStillClose(GateWatch watch) =>
        watch.Fsm != null && (watch.SeenOpen || !IsInClosedState(watch.Fsm));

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
                ("scene", CurrentScene), ("key", gate.Key), ("state", state.ToString()), ("event", "state")
            );
        }
    }
}
