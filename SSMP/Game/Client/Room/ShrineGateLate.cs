// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using SSMP.Util;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client.Room;

/// <summary>
/// Who comes into a Bellshrine while its sequence runs for the others gets the room as done at once, but with its gate
/// shut: it was loaded before the shrine counted as done, and the quick way to the end does not open it. Who still runs
/// the sequence says so; their gate is opened for the late one when that stops, with its animation and sound.
/// </summary>
internal class ShrineGateLate {
    public const string PulseType = "shrinerun";

    private const string ScenePrefix = "Bellshrine";
    private const string OpenEvent = "BELLBENCH APPEARED";
    private const string ShutState = "State 1";

    /// <summary>Longer than the time between two messages of who runs the sequence.</summary>
    private const float QuietSeconds = 3f;

    private static readonly FieldInfo? StepField =
        typeof(StateChangeSequence).GetField("stateValue", BindingFlags.Instance | BindingFlags.NonPublic);

    private readonly Action<string> _send;

    private StateChangeSequence? _sequence;
    private PlayMakerFSM? _bench;
    private List<PlayMakerFSM> _gates = [];
    private bool _looked;
    private float _nextCheck, _ranAt, _shutSince;

    public ShrineGateLate(Action<string> send) => _send = send;

    public void Clear() {
        _sequence = null;
        _bench = null;
        _gates = [];
        _looked = false;
        _nextCheck = Time.unscaledTime + 1f;
        _ranAt = _shutSince = 0f;
    }

    /// <summary>Somebody in the room runs the sequence.</summary>
    public void OnMessage() => _ranAt = Time.unscaledTime;

    public void Update() {
        if (Time.unscaledTime < _nextCheck) return;

        _nextCheck = Time.unscaledTime + 1f;
        if (!_looked) Look();
        if (_sequence == null || _bench == null || StepField?.GetValue(_sequence) is not int step) return;

        var shut = _gates.Where(g => g != null && g.isActiveAndEnabled && g.ActiveStateName == ShutState).ToList();
        if (shut.Count == 0 || step < 2) {
            _shutSince = 0f;
            return;
        }

        // The sequence itself ends this FSM only after it opened the gate, the quick way ends it with the gate shut
        if (_bench.ActiveStateName != "End") {
            _shutSince = 0f;
            _send(PulseType);
            return;
        }

        if (_shutSince <= 0f) _shutSince = Time.unscaledTime;
        if (Time.unscaledTime - _shutSince < QuietSeconds || Time.unscaledTime - _ranAt < QuietSeconds) return;

        foreach (var gate in shut) {
            gate.SendEvent(OpenEvent);
            TestEventLog.Log("shrine_gate_opened_late", ("object", gate.name), ("state", gate.ActiveStateName));
        }

        _shutSince = 0f;
    }

    private void Look() {
        _looked = true;
        if (!SceneManager.GetActiveScene().name.StartsWith(ScenePrefix, StringComparison.Ordinal)) return;

        _sequence = Object.FindObjectsByType<StateChangeSequence>(FindObjectsSortMode.None).FirstOrDefault();
        if (_sequence == null) return;

        var fsms = Object.FindObjectsByType<PlayMakerFSM>(FindObjectsSortMode.None);
        _bench = fsms.FirstOrDefault(f => f.FsmName == "Bench Appear");
        _gates = fsms.Where(
            f => f.FsmStates.Any(s => s.Name == ShutState && s.Transitions.Any(t => t.EventName == OpenEvent))
        ).Where(f => f.FsmName == "Open").ToList();
    }
}
