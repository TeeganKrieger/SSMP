// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client.Arena;

/// <summary>
/// A safety net for the gates of a room whose boss died. They are opened by whatever the game has waiting for that
/// death (the boss, its corpse, a scene FSM), which on a scene client may never hear of it. So the scene host reports
/// which of the gates that were shut at the death are open now, and a client on which one of those stays shut opens it.
/// </summary>
internal partial class ArenaSync {
    /// <summary>Seconds a gate that the scene host has open may stay shut here (the game's own way has its chance).</summary>
    private const float ForceOpenSeconds = 6f;

    private const float BossGateInterval = 0.5f;

    private static bool _bossDead;

    /// <summary>
    /// A boss that the game never marks dead finished dying. Only its gates are watched then: whoever asks for a boss
    /// that died for real gets that from elsewhere.
    /// </summary>
    private static bool _scriptedDeath;

    /// <summary>The gates that got their open event and stayed shut.</summary>
    private readonly HashSet<string> _askedToOpen = [];

    private class BossGate {
        public GameObject Object = null!;
        public bool Reported;
        public bool WasOpen;
    }

    private Dictionary<string, BossGate>? _bossGates;
    private readonly Dictionary<string, float> _shutSince = new();
    private readonly Dictionary<string, GameObject> _foundGates = new();
    private readonly Dictionary<string, int> _gateLookups = new();
    private float _nextBossGateTick;

    /// <summary>A boss of the current scene died (on the scene host and on its clients).</summary>
    public static void NoteBossDead(ushort id) {
        _bossDead = true;
        BossDying?.Invoke(id);
    }

    /// <summary>A boss that is never marked dead finished dying (on the scene host).</summary>
    public static void NoteScriptedDeath(HealthManager boss) {
        _scriptedDeath = true;
        ScriptedDead.Add(boss);
    }

    /// <summary>Bosses that finished dying without being marked dead (Phantom's body stays where it fell).</summary>
    private static readonly HashSet<HealthManager> ScriptedDead = [];

    /// <summary>
    /// A boss dies, with its entity ID. Its object still exists, which the game may destroy at the end of the frame.
    /// </summary>
    public static event System.Action<ushort>? BossDying;

    /// <summary>Whether a boss of the current scene died for real.</summary>
    public static bool BossDied => _bossDead;

    private void ClearBossGates() {
        _shutArea = null;
        _bossDead = false;
        _scriptedDeath = false;
        ScriptedDead.Clear();
        _overruledDeathLogged = null;
        _askedToOpen.Clear();
        _bossGates = null;
        _shutSince.Clear();
        _foundGates.Clear();
        _gateLookups.Clear();
        _roomEndTried = false;
        _beatenSince = -1f;
        _heldForReward = false;
        _rewardCheck = 0f;
    }

    private static bool IsShut(GameObject gate) =>
        gate.activeInHierarchy && gate.GetComponentsInChildren<Collider2D>().Any(c => c.enabled && !c.isTrigger);

    private void TickBossGates(bool host) {
        if (Time.unscaledTime < _nextBossGateTick) return;

        _nextBossGateTick = Time.unscaledTime + BossGateInterval;
        if (_muted) return;

        if (host) {
            ReportBossGates();
        } else {
            OpenLeftBehindGates();
        }
    }

    private void ReportBossGates() {
        if (!_bossDead && !_scriptedDeath) return;

        // Right after the death: what is shut now is what the death should open
        if (_bossGates == null) {
            _bossGates = new Dictionary<string, BossGate>();
            foreach (var collider in Object.FindObjectsByType<Collider2D>(FindObjectsSortMode.None)) {
                var gameObject = collider.gameObject;
                if (collider.isTrigger || !collider.enabled || gameObject.scene.name == "DontDestroyOnLoad" ||
                    gameObject.name.IndexOf("gate", StringComparison.OrdinalIgnoreCase) < 0 ||
                    gameObject.GetComponent<TransitionPoint>() != null) continue;

                _bossGates[PathOf(gameObject.transform)] = new BossGate { Object = gameObject };
            }
        }

        foreach (var pair in _bossGates) {
            var gate = pair.Value;
            var open = gate.Object == null || !IsShut(gate.Object);
            // Twice in a row, and only news: a gate that never opened needs no report
            var steady = open == gate.WasOpen;
            gate.WasOpen = open;
            if (!steady || open == gate.Reported) continue;

            gate.Reported = open;
            var state = open ? ArenaGateState.Open : ArenaGateState.Closed;
            Send(ArenaDataKind.DeadBossGate, pair.Key, (byte) state, 0);
            TestEventLog.Log(
                "boss_gate_sent", ("scene", CurrentScene), ("key", pair.Key), ("state", state.ToString())
            );
        }
    }

    private void OpenLeftBehindGates() {
        // The scene host took its heart first: ours is still to take
        if (RewardKeepsDoors()) {
            _shutSince.Clear();
            return;
        }

        foreach (var pair in _received) {
            if (pair.Key.Item1 != ArenaDataKind.DeadBossGate) continue;

            var key = pair.Key.Item2;
            var gate = FindBossGate(key);
            if (pair.Value.State != (byte) ArenaGateState.Open || gate == null || !IsShut(gate)) {
                _shutSince.Remove(key);
                continue;
            }

            if (!_shutSince.TryGetValue(key, out var since)) {
                _shutSince[key] = Time.unscaledTime;
                continue;
            }

            if (Time.unscaledTime - since < ForceOpenSeconds) continue;

            _shutSince.Remove(key);
            var fsm = gate.GetComponents<PlayMakerFSM>().FirstOrDefault(f => IsGateFsm(f.Fsm));
            // One that does not react to the event in the state it is in goes the second time
            if (fsm != null && !_askedToOpen.Add(key)) fsm = null;
            if (fsm != null) {
                fsm.SendEvent(GateOpen);
            } else {
                gate.SetActive(false);
            }

            TestEventLog.Log(
                "boss_gate_forced_open", ("scene", CurrentScene), ("key", key), ("by", fsm != null ? "event" : "inactive")
            );
        }
    }

    private GameObject? FindBossGate(string key) {
        if (_foundGates.TryGetValue(key, out var found) && found != null) return found;

        // A gate that is already open is not found (only an active one can be shut): give up after a while
        _gateLookups.TryGetValue(key, out var lookups);
        if (lookups >= 30) return null;

        _gateLookups[key] = lookups + 1;
        var last = key.Substring(key.LastIndexOf('/') + 1);
        foreach (var collider in Object.FindObjectsByType<Collider2D>(FindObjectsSortMode.None)) {
            if (!last.StartsWith(collider.name, StringComparison.Ordinal) || PathOf(collider.transform) != key) {
                continue;
            }

            return _foundGates[key] = collider.gameObject;
        }

        return null;
    }
}
