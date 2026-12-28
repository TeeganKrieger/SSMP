// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections.Generic;
using SSMP.Networking.Packet.Data;
using SSMP.Util;

namespace SSMP.Game.Client.Arena;

/// <summary>Gates that an admin forced open or shut (/door).</summary>
internal partial class ArenaSync {
    /// <summary>The forced gates of this room by key: whether they were forced shut.</summary>
    private readonly Dictionary<string, bool> _forced = new();

    /// <summary>Whether this mod must not shut the gate again on its own.</summary>
    private bool ForcedOpen(Gate gate) => _forced.TryGetValue(gate.Key, out var shut) && !shut;

    /// <summary>
    /// Send a gate its event and let it count as the room's own: the scene host reports it, and nothing held or
    /// received from before acts on it again. A gate of a BattleScene is not reported, every game forces its own.
    /// </summary>
    public void ForceGate(PlayMakerFSM fsm, bool shut) {
        var gate = GetGate(fsm);
        _forced[gate.Key] = shut;
        _heldGates.Remove(gate.Key);
        _received.Remove((ArenaDataKind.Gate, gate.Key));
        gate.Pending = false;
        gate.VerifyAt = 0f;

        var was = gate.WasClosed;
        _applyingGate = gate;
        fsm.SendEvent(shut ? GateClose : GateOpen);
        _applyingGate = null;

        gate.Closed = shut;
        gate.LocalClose = shut;
        if (!IsHost || IsBattleSceneGate(fsm)) return;

        // The event did not report it if the gate counted so already
        if (gate.WasClosed == was) {
            var state = shut ? ArenaGateState.Closed : ArenaGateState.Open;
            Send(ArenaDataKind.Gate, gate.Key, (byte) state, 0);
        }

        gate.WasClosed = shut;
    }
}
