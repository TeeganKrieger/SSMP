// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using SSMP.Game.Client.Entity;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Arena;

/// <summary>
/// The gates that the previous scene host reported shut and that this player's own room never closed: nothing here
/// would open them by itself. While the fight goes on they stay shut for everybody and this scene host owns them; they
/// are opened for all when it ends, so that no gate stays shut for ever.
/// </summary>
internal partial class ArenaSync {
    /// <summary>Seconds without a living, awake boss (or anybody inside) after which the gates open.</summary>
    private const float FightOverSeconds = 10f;

    /// <summary>Seconds after a boss death or a completed arena in which the game's own way opens the gate.</summary>
    private const float OwnOpeningSeconds = 6f;

    /// <summary>Boss states in which it does not fight.</summary>
    private static readonly System.Text.RegularExpressions.Regex AsleepState = new(
        @"dormant|sleep|\binit\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase
    );

    /// <summary>The held gates by key, with the time of the next try to shut them here.</summary>
    private readonly Dictionary<string, float> _heldGates = new();

    /// <summary>Whether a fight goes on right now (only then is a held gate shut here).</summary>
    private bool _fighting;

    private float _fightSeen;
    private float _insideSeen;
    private float _endSeen;

    private static ArenaSync? _current;

    /// <summary>The area between the shut doors of the current fight, null when it cannot be told.</summary>
    public static Rect? FightArea() => _current?.GateArenaArea();

    /// <summary>
    /// The gates this room knows, as they stand right now: name, FSM state, whether solid, place and what this mod
    /// takes them for. For test events that must show whether a boss had walls.
    /// </summary>
    public static string DescribeGates() {
        if (_current is not { } sync) return "";

        foreach (var key in sync._received.Keys.Where(k => k.Item1 == ArenaDataKind.Gate).ToList()) {
            sync.FindGate(key.Item2);
        }

        return string.Join(
            ";", sync._gates.Values.Where(g => g.Fsm != null).Select(g => FormattableString.Invariant(
                $"{g.Fsm.name}:{g.Fsm.ActiveStateName}:{(IsShut(g.Fsm.gameObject) ? "shut" : "open")}:x={g.Fsm.transform.position.x:0.#}:closed={g.Closed},local={g.LocalClose},was={g.WasClosed}"
            ))
        );
    }

    /// <summary>
    /// The inner sides of the two solid gates that shut the current fight in to the left and right. False unless both
    /// are known and solid.
    /// </summary>
    public static bool ShutSides(out float left, out float right) {
        left = right = 0f;
        if (_current is not { } sync || sync.GateArenaArea() is not { } area) return false;

        Rect? SideAt(float x) => sync._gates.Values
            .Where(g => g.Fsm != null && g.Footprint is { } f && Mathf.Abs(f.center.x - x) < 0.5f &&
                        f.height >= f.width && IsShut(g.Fsm.gameObject))
            .Select(g => g.Footprint)
            .FirstOrDefault();

        if (SideAt(area.xMin) is not { } west || SideAt(area.xMax) is not { } east) return false;

        left = west.xMax;
        right = east.xMin;
        return left < right;
    }

    private void ClearHeldGates() {
        _heldGates.Clear();
        _endSeen = 0f;
    }

    /// <summary>Scene host: keep or release the closed gates of the previous host.</summary>
    private void ReleaseGates() {
        List<(ArenaDataKind, string)>? done = null;
        var reason = _received.Keys.Any(k => k.Item1 == ArenaDataKind.Gate) ? FightOverReason() : null;
        foreach (var pair in _received) {
            if (pair.Key.Item1 != ArenaDataKind.Gate) continue;

            var key = pair.Key.Item2;
            if (pair.Value.State != (byte) ArenaGateState.Closed) {
                (done ??= []).Add(pair.Key);
                continue;
            }

            var gate = FindGate(key);
            // The own FSMs closed it: they run that fight and open it
            if (gate is { LocalClose: true }) {
                gate.WasClosed = true;
                _heldGates.Remove(key);
                (done ??= []).Add(pair.Key);
                continue;
            }

            var held = _heldGates.TryGetValue(key, out var nextTry);
            // Opened by its own FSM's normal event, which was reported then (OnProcessEvent): not a second time
            if (held && gate is { WasClosed: false }) {
                (done ??= []).Add(pair.Key);
                TestEventLog.Log("arena_gate_released", ("scene", CurrentScene), ("key", key), ("reason", "own_event"));
                continue;
            }

            if (gate == null || reason != null) {
                ReleaseGate(key, gate, reason ?? "no_gate");
                (done ??= []).Add(pair.Key);
                continue;
            }

            if (!held) {
                // Ours now: the game's open event on it is reported like that of any gate of the scene host
                gate.WasClosed = true;
                _heldGates[key] = 0f;
                TestEventLog.Log(
                    "arena_gate_kept",
                    ("scene", CurrentScene), ("key", key), ("reason", ArenaRuns() ? "arena_running" : "fight")
                );
            }

            // Shut it here too, unless this player stands outside or in it (then later). Never once nothing fights: the
            // room may have opened it already
            if (_fighting && Time.unscaledTime >= nextTry && gate.Fsm.isActiveAndEnabled && !IsShut(gate.Fsm.gameObject) &&
                !ForcedOpen(gate) &&
                (gate.Footprint == null || MayClose(gate, gate.Footprint.Value))) {
                _heldGates[key] = Time.unscaledTime + GateVerifySeconds;
                _applyingGate = gate;
                gate.Fsm.SendEvent(held && gate.Closed ? GateQuickClose : GateClose);
                _applyingGate = null;
            }
        }

        if (done == null) return;

        foreach (var key in done) {
            _received.Remove(key);
            _heldGates.Remove(key.Item2);
        }
    }

    private void ReleaseGate(string key, Gate? gate, string reason) {
        if (gate != null) {
            gate.WasClosed = false;
            if ((gate.Closed || IsShut(gate.Fsm.gameObject)) && gate.Fsm.isActiveAndEnabled) {
                _applyingGate = gate;
                gate.Fsm.SendEvent(GateOpen);
                _applyingGate = null;
            }
        }

        Send(ArenaDataKind.Gate, key, (byte) ArenaGateState.Open, 0);
        TestEventLog.Log("arena_gate_released", ("scene", CurrentScene), ("key", key), ("reason", reason));
    }

    private bool ArenaRuns() => _arenas.Values.Any(
        a => a.Scene != null && a.Phase is ArenaPhase.Locked or ArenaPhase.Started
    );

    /// <summary>How far from a player a boss is on their screen, to the side and up or down.</summary>
    private const float ScreenHalfWidth = 16f, ScreenHalfHeight = 10f;

    /// <summary>
    /// Whether a boss of this room lives, is awake and is on the screen of a player here: one that fights or is about
    /// to. A boss without doors that was left alone waits somewhere out of sight, in one of many states. A fight that
    /// goes on further away is known by the blows of it, not by this.
    /// </summary>
    public bool IsBossAwakeNear => _entityManager.ActiveEntities.Any(entity =>
        BossRegistry.IsLivingActiveBoss(entity, IsHost) &&
        !(entity.StateOfFirstFsm(IsHost) is { } state && AsleepState.IsMatch(state)) &&
        IsOnAScreen((IsHost ? entity.Object.Host : entity.Object.Client).transform.position)
    );

    private static bool IsOnAScreen(Vector3 at) {
        bool Sees(Vector3 player) =>
            Mathf.Abs(player.x - at.x) < ScreenHalfWidth && Mathf.Abs(player.y - at.y) < ScreenHalfHeight;

        var hero = HeroController.SilentInstance;
        return hero != null && Sees(hero.transform.position) || PlayerTargetRegistry.RemotePlayers.Any(
            p => p != null && p.activeInHierarchy && !PlayerTargetRegistry.IsPlayerDead(p) && Sees(p.transform.position)
        );
    }

    private bool IsBossFighting() => _entityManager.ActiveEntities.Any(entity =>
        BossRegistry.IsLivingActiveBoss(entity, true) &&
        !(entity.Object.Host.GetComponent<PlayMakerFSM>() is { } fsm && AsleepState.IsMatch(fsm.ActiveStateName ?? ""))
    );

    /// <summary>Why the held gates have to open now, null while the fight goes on (or may still start again).</summary>
    private string? FightOverReason() {
        var now = Time.unscaledTime;
        // First gate since the takeover or scene load: the boss gets the same time to wake up
        if (_heldGates.Count == 0) {
            _fightSeen = _insideSeen = now;
            _endSeen = 0f;
        }

        _fighting = ArenaRuns() || IsBossFighting();
        if (!_fighting && IsBeatenAndQuiet()) return "beaten";

        if (_fighting) {
            _fightSeen = now;
            _endSeen = 0f;
        } else {
            var died = (BossDied || _scriptedDeath) &&
                       !(PlayerData.instance is { } data && UnbeatenBossStands(data));
            var ended = died ? "boss_dead" :
                _arenas.Values.Any(a => a.Scene != null && a.Phase == ArenaPhase.Completed) ? "arena_completed" : null;
            if (ended != null) {
                if (_endSeen <= 0f) _endSeen = now;
                if (now - _endSeen >= OwnOpeningSeconds) return ended;
            }

            if (now - _fightSeen >= FightOverSeconds) return "no_living_boss";
        }

        // A boss that nobody is inside with any more (all who fought died or left) is no fight
        if (GateArenaArea() is not { } area || PlayerTargetRegistry.GetTrackedPlayers().Any(
                p => !PlayerTargetRegistry.IsPlayerDead(p) && area.Contains((Vector2) p.transform.position))) {
            _insideSeen = now;
        }

        return now - _insideSeen >= FightOverSeconds ? "nobody_fights" : null;
    }
}
