using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using HutongGames.PlayMaker;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Entity;

/// <summary>
/// Watches the FSMs of a boss that took over as scene host mid-fight. Logs <c>promoted_fsm_stuck</c> (with enough data to
/// find out why) for every FSM that stays in one state too long, and carefully recovers a stuck state that can only be
/// left by a landing: <c>promoted_fsm_recovery</c>.
/// </summary>
/// <remarks>
/// Recovery never skips a phase: it only (1) sends the exact "bottom hit" event that the state's own collision check
/// would send, and only while the body rests on terrain (which is the situation that event reports), or (2) re-enters
/// the same state (the state's own setup actions, e.g. velocity and gravity, run again) when the body floats at rest
/// in a state that has no timer or animation wait. Both are tried at most once per state entry and at most
/// <see cref="MaxRecoveries"/> times per boss, never for a dead or dying boss, and never in a state that spawns
/// things, grants rewards or touches saved data.
/// </remarks>
internal class PromotedBossWatch {
    /// <summary>Seconds an FSM may stay in one state before it is logged as possibly stuck.</summary>
    private const float StuckLogSeconds = 20f;

    /// <summary>Seconds in one state, at rest on terrain, before the landing event is sent.</summary>
    private const float LandRecoverySeconds = 12f;

    /// <summary>Seconds in one state, at rest, before the state is re-entered.</summary>
    private const float ReenterRecoverySeconds = 20f;

    /// <summary>Seconds the body must have been at rest without interruption for a recovery.</summary>
    private const float RestSeconds = 5f;

    /// <summary>Speed (units/s) under which the body counts as at rest.</summary>
    private const float RestSpeed = 0.1f;

    /// <summary>Maximum number of recoveries per boss and promotion.</summary>
    private const int MaxRecoveries = 4;

    /// <summary>Maximum number of <c>promoted_fsm_stuck</c> events per boss.</summary>
    private const int MaxStuckEvents = 6;

    /// <summary>Terrain layers that <c>CheckCollisionSide</c> checks (layers 8 and 25).</summary>
    private const int TerrainMask = 33554688;

    /// <summary>Action types (by name part) that make a state unsafe to re-enter.</summary>
    private static readonly string[] UnsafeActionParts = [
        "Spawn", "Create", "Instantiate", "Pool", "Reward", "Collect", "Pickup", "PlayerData", "Save", "Death", "Kill",
        "Corpse", "Currency", "Geo", "Shards", "GiveItem"
    ];

    /// <summary>Action types (by name part) that are timers or animation waits and so legitimately wait.</summary>
    private static readonly string[] WaitingActionParts = ["Wait", "WatchAnimation", "WithEvents", "Timer", "Delay"];

    private readonly ushort _id;
    private readonly GameObject _host;
    private readonly List<PlayMakerFSM> _fsms;
    private readonly string[] _states;
    private readonly float[] _stateSince;
    private readonly bool[] _landSent;
    private readonly bool[] _reentered;
    private readonly bool[] _logged;
    private readonly float _promotedAt;

    private float _restSince = -1f;
    private float _nextCheck;
    private int _stuckEvents;
    private int _recoveries;

    public PromotedBossWatch(ushort id, GameObject host, List<PlayMakerFSM> fsms) {
        _id = id;
        _host = host;
        _fsms = fsms;
        _promotedAt = Time.unscaledTime;
        _states = new string[fsms.Count];
        _stateSince = new float[fsms.Count];
        _landSent = new bool[fsms.Count];
        _reentered = new bool[fsms.Count];
        _logged = new bool[fsms.Count];
    }

    /// <summary>Called every frame while the entity is simulated by this client.</summary>
    public void Tick() {
        if (_host == null || !_host.activeInHierarchy) {
            return;
        }

        var now = Time.unscaledTime;
        if (now < _nextCheck) {
            return;
        }

        _nextCheck = now + 0.5f;

        var body = _host.GetComponent<Rigidbody2D>();
        if (body != null && body.simulated && body.bodyType == RigidbodyType2D.Dynamic &&
            body.linearVelocity.sqrMagnitude < RestSpeed * RestSpeed) {
            if (_restSince < 0f) {
                _restSince = now;
            }
        } else {
            _restSince = -1f;
        }

        for (var i = 0; i < _fsms.Count; i++) {
            var fsm = _fsms[i];
            if (fsm == null || !fsm.enabled) {
                continue;
            }

            var stateName = fsm.ActiveStateName;
            if (stateName != _states[i]) {
                _states[i] = stateName;
                _stateSince[i] = now;
                _landSent[i] = false;
                _reentered[i] = false;
                _logged[i] = false;
                continue;
            }

            var state = fsm.Fsm.ActiveState;
            if (state == null || state.Transitions.Length == 0) {
                continue;
            }

            var inState = now - _stateSince[i];
            if (inState >= StuckLogSeconds && !_logged[i] && _stuckEvents < MaxStuckEvents) {
                _logged[i] = true;
                _stuckEvents++;
                LogStuck(fsm, state, body, inState, now);
            }

            if (_recoveries < MaxRecoveries) {
                TryRecover(i, fsm, state, body, inState, now);
            }
        }
    }

    private void TryRecover(int index, PlayMakerFSM fsm, FsmState state, Rigidbody2D? body, float inState, float now) {
        var restFor = _restSince >= 0f ? now - _restSince : 0f;
        if (body == null || restFor < RestSeconds || !IsAlive()) {
            return;
        }

        var grounded = IsGrounded();

        // 1. A state that waits for a landing while the body rests on the ground: send that landing
        if (!_landSent[index] && grounded && inState >= LandRecoverySeconds) {
            var landEvent = GetLandEvent(state);
            if (landEvent != null && state.Transitions.Any(t => t.FsmEvent == landEvent)) {
                _landSent[index] = true;
                _recoveries++;
                LogRecovery(fsm, "send_land", landEvent.Name, inState, restFor, grounded);
                fsm.Fsm.Event(landEvent);
                return;
            }
        }

        // 2. The main FSM floats at rest in a state that has nothing to wait for but physics: run its setup again
        if (index == 0 && !_reentered[index] && !grounded && inState >= ReenterRecoverySeconds &&
            restFor >= RestSeconds + 3f && IsSafeToReenter(state)) {
            _reentered[index] = true;
            _recoveries++;
            LogRecovery(fsm, "reenter_state", state.Name, inState, restFor, grounded);
            fsm.SetState(state.Name);
        }
    }

    private bool IsAlive() {
        var health = _host.GetComponent<HealthManager>();
        return health != null && !health.isDead && health.hp > 0;
    }

    private static bool IsSafeToReenter(FsmState state) {
        var active = state.ActiveActions;
        if (active == null || active.Count == 0) {
            return false;
        }

        foreach (var action in state.Actions) {
            var name = action.GetType().Name;
            if (UnsafeActionParts.Any(p => name.Contains(p))) {
                return false;
            }
        }

        // A timer or animation wait that is still running is a legitimate reason to stay
        return !active.Any(a => WaitingActionParts.Any(p => a.GetType().Name.Contains(p)));
    }

    /// <summary>The event a collision check of the state sends when the body touches the ground, if any.</summary>
    private static FsmEvent? GetLandEvent(FsmState state) {
        foreach (var action in state.Actions) {
            if (!action.Enabled || !action.GetType().Name.StartsWith("CheckCollisionSide")) {
                continue;
            }

            var field = action.GetType().GetField("bottomHitEvent", BindingFlags.Public | BindingFlags.Instance);
            if (field?.GetValue(action) is FsmEvent fsmEvent) {
                return fsmEvent;
            }
        }

        return null;
    }

    /// <summary>Whether terrain is directly under one of the (non-trigger) colliders of the boss.</summary>
    private bool IsGrounded() {
        foreach (var collider in _host.GetComponents<Collider2D>()) {
            if (!collider.enabled || collider.isTrigger) {
                continue;
            }

            var bounds = collider.bounds;
            foreach (var x in new[] { bounds.min.x + 0.05f, bounds.center.x, bounds.max.x - 0.05f }) {
                var hit = Physics2D.Raycast(new Vector2(x, bounds.min.y + 0.05f), Vector2.down, 0.3f, TerrainMask);
                if (hit.collider != null) {
                    return true;
                }
            }
        }

        return false;
    }

    private void LogRecovery(PlayMakerFSM fsm, string action, string detail, float inState, float restFor, bool grounded) {
        TestEventLog.Log(
            "promoted_fsm_recovery",
            ("object", (object?)_host.name), ("ssmpId", _id), ("fsm", fsm.FsmName), ("state", fsm.ActiveStateName),
            ("action", action), ("detail", detail),
            ("secondsInState", System.Math.Round(inState, 1)), ("secondsAtRest", System.Math.Round(restFor, 1)),
            ("grounded", grounded), ("sincePromotion", System.Math.Round(Time.unscaledTime - _promotedAt, 1))
        );
    }

    private void LogStuck(PlayMakerFSM fsm, FsmState state, Rigidbody2D? body, float inState, float now) {
        try {
            var collider = _host.GetComponent<Collider2D>();
            var f = fsm.Fsm;
            TestEventLog.Log(
                "promoted_fsm_stuck",
                ("object", (object?)_host.name), ("ssmpId", _id), ("fsm", fsm.FsmName), ("state", fsm.ActiveStateName),
                ("seconds", System.Math.Round(inState, 1)),
                ("sincePromotion", System.Math.Round(now - _promotedAt, 1)),
                ("velocity", (object?)(body != null ? body.linearVelocity.ToString() : null)),
                ("bodyType", (object?)(body != null ? body.bodyType.ToString() : null)),
                ("awake", (object?)(body != null ? body.IsAwake() : null)),
                ("simulated", (object?)(body != null ? body.simulated : null)),
                ("gravityScale", (object?)(body != null ? body.gravityScale : null)),
                ("constraints", (object?)(body != null ? body.constraints.ToString() : null)),
                ("contacts", (object?)(body != null && collider != null ? collider.GetContacts(new ContactPoint2D[8]) : null)),
                ("grounded", IsGrounded()),
                ("position", _host.transform.position.ToString()),
                ("layer", _host.layer),
                ("colliders", DescribeColliders()),
                ("started", f.Started), ("finished", f.Finished), ("active", f.Active),
                ("handleFixedUpdate", f.HandleFixedUpdate),
                ("handleCollisionEnter2D", f.HandleCollisionEnter2D),
                ("handleCollisionExit2D", f.HandleCollisionExit2D),
                ("enterProxy", _host.GetComponent<PlayMakerCollisionEnter2D>() != null),
                ("stayProxy", _host.GetComponent<CustomPlayMakerCollisionStay2D>() != null),
                ("fixedUpdateProxy", _host.GetComponent<PlayMakerFixedUpdate>() != null),
                ("activeActions", state.ActiveActions.Count),
                ("transitions", string.Join(",", state.Transitions.Select(t =>
                    (t.FsmEvent != null ? t.FsmEvent.Name : "?") + "->" + t.ToState))),
                ("actions", DescribeActions(state)),
                ("variables", DescribeVariables(f)),
                ("animation", DescribeAnimation())
            );
        } catch (Exception e) {
            Logger.Warn($"Could not log promoted_fsm_stuck for entity {_id}: {e.Message}");
        }
    }

    /// <summary>One entry per action: index:Type[E enabled, A active, F finished].</summary>
    private static string DescribeActions(FsmState state) {
        var sb = new StringBuilder();
        for (var i = 0; i < state.Actions.Length; i++) {
            var a = state.Actions[i];
            if (i > 0) {
                sb.Append(';');
            }

            sb.Append(i).Append(':').Append(a.GetType().Name).Append('[')
                .Append(a.Enabled ? 'E' : 'e').Append(a.Active ? 'A' : 'a').Append(a.Finished ? 'F' : 'f').Append(']');
        }

        return sb.ToString();
    }

    private string DescribeColliders() {
        return string.Join(";", _host.GetComponentsInChildren<Collider2D>(true).Take(12).Select(c =>
            $"{c.name}[{(c.enabled ? "on" : "off")}{(c.isTrigger ? ",trigger" : "")},layer {c.gameObject.layer}," +
            $"{(c.gameObject.activeInHierarchy ? "active" : "inactive")}]"));
    }

    private static string DescribeVariables(HutongGames.PlayMaker.Fsm fsm) {
        var v = fsm.Variables;
        var parts = new List<string>();
        parts.AddRange(v.FloatVariables.Select(x => $"{x.Name}={x.Value:0.##}"));
        parts.AddRange(v.IntVariables.Select(x => $"{x.Name}={x.Value}"));
        parts.AddRange(v.BoolVariables.Select(x => $"{x.Name}={x.Value}"));
        parts.AddRange(v.GameObjectVariables.Select(x => $"{x.Name}={(x.Value != null ? x.Value.name : "null")}"));
        parts.AddRange(v.Vector2Variables.Select(x => $"{x.Name}={x.Value}"));
        return string.Join(";", parts.Take(80));
    }

    private string? DescribeAnimation() {
        var animator = _host.GetComponent<tk2dSpriteAnimator>();
        if (animator == null || animator.CurrentClip == null) {
            return null;
        }

        return $"{animator.CurrentClip.name} playing={animator.Playing} frame={animator.CurrentFrame}";
    }
}
