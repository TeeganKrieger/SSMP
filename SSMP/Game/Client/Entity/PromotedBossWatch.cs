// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SSMP.Util;
using SSMP.Game.Client.BossDeath;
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

    /// <summary>Seconds in a state that waits for a landing or an animation before it is logged as stuck.</summary>
    private const float WaitingStuckLogSeconds = 6f;

    /// <summary>Seconds in a state that waits for an animation to complete, with the clip stopped, before the completion is sent.</summary>
    private const float AnimationRecoverySeconds = 0.75f;

    /// <summary>Seconds in a state that waits for the end of a clip while a looping one plays.</summary>
    private const float LoopingClipSeconds = 3f;

    /// <summary>Seconds in a state that waits for a landing or an animation before the FSM resumes in a resting state.</summary>
    private const float ResumeSeconds = 8f;

    /// <summary>Maximum number of states a search for a resting state follows.</summary>
    private const int ResumeSearchDepth = 10;

    /// <summary>Seconds the body must have been at rest without interruption for a recovery.</summary>
    private const float RestSeconds = 5f;

    /// <summary>Speed (units/s) under which the body counts as at rest.</summary>
    private const float RestSpeed = 0.1f;

    /// <summary>
    /// Maximum number of missed animation events sent per boss and promotion: a combo can have one in each of its states.
    /// </summary>
    private const int MaxAnimationRecoveries = 12;

    /// <summary>Maximum number of recoveries per boss and promotion.</summary>
    private const int MaxRecoveries = 4;

    /// <summary>Maximum number of <c>promoted_fsm_stuck</c> events per boss.</summary>
    private const int MaxStuckEvents = 6;

    /// <summary>Seconds in a state without any movement before the state is entered again.</summary>
    private const float StillRestartSeconds = 8f;

    /// <summary>The same, for states that the landing and animation recoveries above get to try first.</summary>
    private const float StillWaitingRestartSeconds = 12f;

    /// <summary>Seconds after the state was entered again, still without movement, before it is left.</summary>
    private const float StillLeaveSeconds = 6f;

    /// <summary>Maximum number of still states restarted or left per boss and promotion.</summary>
    private const int MaxStillRecoveries = 8;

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
    private readonly bool[] _completeSent;
    private readonly bool[] _resumed;
    private readonly float _promotedAt;

    private float _restSince = -1f;
    private float _nextCheck;
    private int _stuckEvents;
    private int _recoveries;
    private int _animationRecoveries;
    private int _stillRecoveries;
    private readonly float[] _restartedAt;
    private readonly bool[] _left;
    private readonly float[] _waitLostAt;
    private int _waitsFinished;

    /// <summary>The FSM whose talk the takeover ended and the state it was put into, until it was pushed on.</summary>
    private (PlayMakerFSM Fsm, string State)? _endedTalk;

    public void OnTalkEnded(PlayMakerFSM fsm, string state) => _endedTalk = (fsm, state);

    public PromotedBossWatch(
        ushort id, GameObject host, List<PlayMakerFSM> fsms, BossGoodSpot spot, bool keptByGates
    ) {
        _spot = spot;
        _keptByGates = keptByGates;
        _id = id;
        _host = host;
        _fsms = fsms;
        _promotedAt = Time.unscaledTime;
        _states = new string[fsms.Count];
        _stateSince = new float[fsms.Count];
        _landSent = new bool[fsms.Count];
        _reentered = new bool[fsms.Count];
        _logged = new bool[fsms.Count];
        _completeSent = new bool[fsms.Count];
        _resumed = new bool[fsms.Count];
        _restartedAt = new float[fsms.Count];
        _left = new bool[fsms.Count];
        _waitLostAt = new float[fsms.Count];
        _lastPosition = host.transform.position;
        _lastMoved = Time.unscaledTime;
    }

    /// <summary>
    /// Seconds between the samples of the movement trace, and the number of samples.
    /// </summary>
    private const float TraceInterval = 0.05f;
    private const int TraceSamples = 30;

    private readonly List<string> _trace = [];
    private float _traceStart = -1f;
    private float _nextTrace;
    private string _traceReason = "";
    private int _traces;

    /// <summary>
    /// Record the movement of the body for a moment after the FSM was moved on: a body that jumps and is put back at
    /// once is held by something, one that never leaves the ground got no velocity. Logs <c>promoted_boss_trace</c>.
    /// </summary>
    private void StartTrace(string reason) {
        if (_traceStart >= 0f || _traces >= 4) {
            return;
        }

        _traces++;
        _trace.Clear();
        _traceStart = Time.unscaledTime;
        _nextTrace = 0f;
        _traceReason = reason;
    }

    private void TickTrace() {
        var now = Time.unscaledTime;
        if (_traceStart < 0f || now < _nextTrace) {
            return;
        }

        _nextTrace = now + TraceInterval;
        var body = _host.GetComponent<Rigidbody2D>();
        var position = _host.transform.position;
        var velocity = body != null ? body.linearVelocity : Vector2.zero;
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        _trace.Add(string.Format(
            culture, "{0:0.00}:{1:0.00},{2:0.00} v{3:0.0},{4:0.0} g{5:0.0} t{6}",
            now - _traceStart, position.x, position.y, velocity.x, velocity.y,
            body != null ? body.gravityScale : 0f,
            body != null && body.IsTouchingLayers(TerrainMask) ? 1 : 0
        ));
        if (_trace.Count < TraceSamples) {
            return;
        }

        _traceStart = -1f;
        TestEventLog.Log(
            "promoted_boss_trace",
            ("object", (object?) _host.name), ("ssmpId", _id), ("reason", _traceReason),
            ("samples", string.Join(";", _trace)),
            ("states", string.Join(",", _fsms.Where(f => f != null).Select(f => $"{f.FsmName}:{f.ActiveStateName}"))),
            ("behaviours", string.Join(",", _host.GetComponents<Behaviour>()
                .Where(b => b != null && b.enabled).Select(b => b.GetType().Name))),
            ("parent", _host.transform.parent != null ? _host.transform.parent.name : null)
        );
    }

    private readonly bool _keptByGates;
    private float _nextGateCheck;
    private bool _seenInside;
    private int _keptLogs;

    /// <summary>
    /// A boss that fights between two shut gates and shows up behind one of them, with its collider on, is put back
    /// just inside at once: the gates that should hold it would now keep it out (Trobbio rolled away down the room).
    /// Sideways only, and its state is left as it is.
    /// </summary>
    private void KeepInside() {
        if (!_host.TryGetComponent<Collider2D>(out var collider) || !collider.enabled || collider.isTrigger) return;
        // A kinematic body goes where its script puts it, walls or not
        if (!_host.TryGetComponent<Rigidbody2D>(out var body) || body.bodyType != RigidbodyType2D.Dynamic) return;
        if (!Arena.ArenaSync.ShutSides(out var left, out var right)) return;

        var bounds = collider.bounds;
        var x = bounds.center.x;
        if (x >= left && x <= right) {
            _seenInside = true;
            return;
        }

        var half = bounds.extents.x;
        if (right - left < 2f * half || !(_seenInside || _spot.SeenBetween(left, right)) || !IsAlive() ||
            !AnyPlayerAlive() || _fsms.Any(f => f != null && f.FsmName == "Control" &&
                                               f.Fsm.ActiveState is { } state && WaitsForOrder(state))) {
            return;
        }

        var pastLeft = x < left;
        var from = _host.transform.position;
        _host.transform.position = from + new Vector3((pastLeft ? left + half : right - half) - x, 0f, 0f);
        var speed = body.linearVelocity;
        if (pastLeft ? speed.x < 0f : speed.x > 0f) {
            speed.x = 0f;
            body.linearVelocity = speed;
        }

        if (_keptLogs++ < 20) {
            TestEventLog.Log(
                "promoted_boss_kept_inside",
                ("object", (object?)_host.name), ("ssmpId", _id), ("from", from.ToString()),
                ("to", _host.transform.position.ToString()), ("state", _fsms.FirstOrDefault()?.ActiveStateName),
                ("sincePromotion", System.Math.Round(Time.unscaledTime - _promotedAt, 1))
            );
        }
    }

    private Vector3 _lastPosition;
    private float _lastMoved;
    private int _lastFixedCycle = -1;
    private float _fixedCycleSince;

    /// <summary>Called every frame while the entity is simulated by this client.</summary>
    public void Tick() {
        if (_host == null || !_host.activeInHierarchy) {
            return;
        }

        TickTrace();

        if (IsBackFromDuel()) return;

        var now = Time.unscaledTime;
        if (_keptByGates && now >= _nextGateCheck) {
            _nextGateCheck = now + 0.1f;
            KeepInside();
        }

        if (now < _nextCheck) {
            return;
        }

        _nextCheck = now + 0.5f;

        var position = _host.transform.position;
        if ((position - _lastPosition).sqrMagnitude > 0.0001f) {
            _lastPosition = position;
            _lastMoved = now;
        }

        if (CustomPlayerLoop.FixedUpdateCycle != _lastFixedCycle) {
            _lastFixedCycle = CustomPlayerLoop.FixedUpdateCycle;
            _fixedCycleSince = now;
        }

        var body = _host.GetComponent<Rigidbody2D>();
        if (body != null && body.simulated && body.bodyType == RigidbodyType2D.Dynamic &&
            body.linearVelocity.sqrMagnitude < RestSpeed * RestSpeed) {
            if (_restSince < 0f) {
                _restSince = now;
            }
        } else {
            _restSince = -1f;
        }

        if (TryRescue(now)) return;

        for (var i = 0; i < _fsms.Count; i++) {
            var fsm = _fsms[i];
            if (fsm == null || !fsm.enabled) {
                continue;
            }

            var stateName = fsm.ActiveStateName;
            if (GamePatcher.HeroDeadName.IsMatch(stateName) && LeaveHeroDeadState(fsm)) {
                continue;
            }

            if (stateName != _states[i]) {
                _states[i] = stateName;
                _stateSince[i] = now;
                _landSent[i] = false;
                _reentered[i] = false;
                _logged[i] = false;
                _completeSent[i] = false;
                _resumed[i] = false;
                _restartedAt[i] = 0f;
                _left[i] = false;
                _waitLostAt[i] = 0f;
                continue;
            }

            var state = fsm.Fsm.ActiveState;
            if (state == null || state.Transitions.Length == 0) {
                continue;
            }

            if (TryFinishAnimationWait(i, fsm, state, now)) {
                continue;
            }

            var inState = now - _stateSince[i];
            if (inState >= StuckLogSeconds && TryPushIntro(fsm, state, inState)) {
                continue;
            }

            var waiting = IsPhysicsWait(state) || GetAnimationCompleteEvent(state) != null;
            var logAfter = waiting ? WaitingStuckLogSeconds : StuckLogSeconds;
            if (inState >= logAfter && !_logged[i] && _stuckEvents < MaxStuckEvents) {
                _logged[i] = true;
                _stuckEvents++;
                LogStuck(fsm, state, body, inState, now);
            }

            if (waiting && TryResume(i, fsm, state, body, inState, now)) {
                continue;
            }

            if (TryUnstickStill(i, fsm, state, inState, waiting, now)) {
                continue;
            }

            if (_recoveries < MaxRecoveries) {
                TryRecover(i, fsm, state, body, inState, now);
            }
        }
    }

    private bool _duelRestLogged;

    /// <summary>
    /// Whether this is the boss of a duel that stands where it is talked to, or is on the way there. It stands still on
    /// purpose, and rescued from that it would fight with no duel accepted: nothing would spare who it beats. The way
    /// back has its own watch (<c>IntroTalkSync</c>).
    /// </summary>
    private bool IsBackFromDuel() {
        var duel = BossStarterTable.TalkIntros.FirstOrDefault(
            i => i.Duel != null && i.Boss == _host.name && i.Scene == SceneUtil.GetCurrentSceneName()
        )?.Duel;
        if (duel == null) return false;

        var state = _fsms.FirstOrDefault(f => f != null && f.FsmName == "Control")?.ActiveStateName;
        if (state == null) return false;

        var home = duel.Home;
        // With no duel accepted there is nothing to rescue, wherever it stands
        var back = Room.DuelLossSync.Running.TryGetValue(SceneUtil.GetCurrentSceneName(), out var running) &&
                   !running() ||
                   state == home.Resting || state == home.Appear || state == home.Cleanup ||
                   home.Underway.Contains(state) && state.StartsWith("Cit", StringComparison.Ordinal);
        if (back && !_duelRestLogged) {
            _duelRestLogged = true;
            TestEventLog.Log("promoted_duel_boss_left_at_rest", ("object", _host.name), ("state", state));
        }

        return back;
    }

    /// <summary>Most animation waits that are ended per boss and promotion.</summary>
    private const int MaxFinishedWaits = 30;

    /// <summary>
    /// A wait for the end of a clip that this takeover keeps from ever ending: the wanted clip is not the one playing,
    /// or it repeats. Lace's talk ends with a wait for a clip of the hero, whose own animation control takes it over
    /// unless the talk had stopped it, which only happened on the previous scene host. Ended once that has been so for
    /// as long as the wanted clip lasts.
    /// </summary>
    private bool TryFinishAnimationWait(int index, PlayMakerFSM fsm, FsmState state, float now) {
        var wait = state.ActiveActions?.OfType<Tk2dPlayAnimationWait>().FirstOrDefault(a => !a.Finished);
        var target = wait == null ? null : fsm.Fsm.GetOwnerDefaultTarget(wait.Target);
        var animator = target == null ? null : target.GetComponent<tk2dSpriteAnimator>();
        var wanted = wait?.ClipName?.Value;
        var current = animator == null ? null : animator.CurrentClip;
        if (wait == null || animator == null || string.IsNullOrEmpty(wanted) || !IsAlive() || IsPhysicsWait(state) ||
            animator.Playing && current?.name == wanted &&
            current.wrapMode == tk2dSpriteAnimationClip.WrapMode.Once) {
            _waitLostAt[index] = 0f;
            return false;
        }

        if (_waitLostAt[index] <= 0f) {
            _waitLostAt[index] = now;
            return false;
        }

        var hero = target!.GetComponent<IHeroAnimationController>();
        var clip = hero != null ? hero.GetClip(wanted) : animator.GetClipByName(wanted);
        var length = clip is { fps: > 0f } ? clip.frames.Length / clip.fps : 1f;
        if (now - _waitLostAt[index] < length + 0.5f || _waitsFinished >= MaxFinishedWaits) {
            return false;
        }

        _waitLostAt[index] = 0f;
        _waitsFinished++;
        TestEventLog.Log(
            "promoted_animation_wait_finished",
            ("object", (object?)_host.name), ("ssmpId", _id), ("fsm", fsm.FsmName), ("state", state.Name),
            ("clip", wanted), ("target", target.name), ("playing", current?.name),
            ("sincePromotion", System.Math.Round(now - _promotedAt, 1))
        );

        // As the action does when its clip ends
        if (wait.AnimationCompleteEvent != null) {
            fsm.Fsm.Event(wait.AnimationCompleteEvent);
        }

        wait.Finish();
        return true;
    }

    private static readonly Regex WaitingForHeroName = new(
        @"idle|sleep|dormant|wait|ready|\brest\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled
    );

    /// <summary>
    /// The safety net of a boss behind shut gates: the talk was ended by the takeover and the state that ends it has
    /// not led on to the fight. Its FINISHED is let through, once. Never a state that waits for the hero.
    /// </summary>
    private bool TryPushIntro(PlayMakerFSM fsm, FsmState state, float inState) {
        if (_endedTalk is not { } talk || talk.Fsm != fsm || !IsAlive() || !AnyPlayerAlive() ||
            WaitingForHeroName.IsMatch(state.Name) ||
            state.Name != talk.State && !state.Actions.Any(a => a.GetType().Name == "EndDialogue") ||
            state.Actions.Any(a => a.Enabled && (a.GetType().Name.StartsWith("RunDialogue") ||
                                                 a.GetType().Name.StartsWith("DialogueYesNo"))) ||
            state.Transitions.All(t => t.EventName != "FINISHED")) {
            return false;
        }

        _endedTalk = null;
        TestEventLog.Log(
            "promoted_intro_pushed",
            ("object", (object?)_host.name), ("ssmpId", _id), ("fsm", fsm.FsmName), ("state", state.Name),
            ("seconds", System.Math.Round(inState, 1)), ("actions", DescribeActions(state))
        );
        fsm.Fsm.Event(FsmEvent.Finished);
        return true;
    }

    /// <summary>
    /// First line of defence, at promotion: an FSM that took over in a state that waits for a landing (collision check)
    /// would continue a move whose entry (velocity, jump) never ran on this copy, and the landing never comes. Such an
    /// FSM resumes in the nearest resting or decision state instead, entered completely. Never for a dead boss.
    /// </summary>
    public void ResumeAtPromotion() {
        if (_host == null || !_host.activeInHierarchy || !IsAlive()) {
            return;
        }

        StartTrace("promotion");
        ClearHeroDeath();
        for (var i = 0; i < _fsms.Count; i++) {
            var fsm = _fsms[i];
            if (fsm == null || !fsm.enabled || !fsm.Fsm.Started) {
                continue;
            }

            if (IsRangeCheck(fsm)) {
                RestartRangeCheck(fsm);
                continue;
            }

            var state = fsm.Fsm.ActiveState;
            if (state != null && IsPhysicsWait(state) && !IsNoResumeState(state.Name)) {
                ResumeAtRest(i, fsm, state, "promotion");
            }
        }
    }

    /// <summary>
    /// An FSM that watches whether the player is still there, and puts the boss back to sleep otherwise (Pinstress'
    /// "Battle Range Check"). Its state is about the player of the previous host.
    /// </summary>
    private static bool IsRangeCheck(PlayMakerFSM fsm) =>
        fsm.FsmName != "Control" && fsm.FsmName.IndexOf("Range Check", StringComparison.OrdinalIgnoreCase) >= 0;

    /// <summary>
    /// Start the check over with all its actions, so it asks about this player: taken over while the leaving host was
    /// out of range, it runs out and the fight ends under the player who is in the middle of it.
    /// </summary>
    private void RestartRangeCheck(PlayMakerFSM fsm) {
        var from = fsm.Fsm.ActiveStateName;
        var start = fsm.Fsm.StartState;
        if (string.IsNullOrEmpty(start)) {
            return;
        }

        fsm.SetState(start);
        TestEventLog.Log(
            "promoted_range_check_restarted",
            ("object", (object?) _host.name), ("ssmpId", _id), ("fsm", fsm.FsmName), ("from", from),
            ("start", start), ("to", fsm.Fsm.ActiveStateName),
            ("states", string.Join(";", fsm.FsmStates.Select(s =>
                $"{s.Name}[{string.Join(",", s.Transitions.Select(t => $"{t.EventName}->{t.ToState}"))}]")))
        );
    }

    /// <summary>Whether any player in this room is alive: the fight goes on.</summary>
    private static bool AnyPlayerAlive() =>
        PlayerTargetRegistry.GetTrackedPlayers().Any(p => !PlayerTargetRegistry.IsPlayerDead(p));

    /// <summary>
    /// Takes over nothing that only fits a dead player: the flags the previous host's copy set for its own death
    /// ("Hornet Dead") are cleared and a state entered because of them is left, while a player still fights.
    /// </summary>
    private void ClearHeroDeath() {
        if (!AnyPlayerAlive()) {
            return;
        }

        foreach (var fsm in _fsms) {
            if (fsm == null) {
                continue;
            }

            foreach (var flag in fsm.FsmVariables.BoolVariables) {
                if (!flag.Value || !GamePatcher.HeroDeadName.IsMatch(flag.Name)) {
                    continue;
                }

                flag.Value = false;
                TestEventLog.Log(
                    "promoted_state_restarted",
                    ("object", (object?)_host.name), ("ssmpId", _id), ("fsm", fsm.FsmName),
                    ("state", fsm.ActiveStateName), ("reason", "hero_dead_flag_cleared"), ("flag", flag.Name)
                );
            }

            if (fsm.enabled && fsm.Fsm.Started && GamePatcher.HeroDeadName.IsMatch(fsm.ActiveStateName)) {
                LeaveHeroDeadState(fsm);
            }
        }
    }

    /// <summary>
    /// Leaves a "player is dead" state for the state that led into it (the boss's choice or idle state), after clearing
    /// the flag it decided on. Such a state has no exit of its own.
    /// </summary>
    private bool LeaveHeroDeadState(PlayMakerFSM fsm) {
        var from = fsm.ActiveStateName;
        if (!IsAlive() || !AnyPlayerAlive()) {
            return false;
        }

        var target = fsm.FsmStates
                         .Where(s => s.Transitions.Any(t => t.ToState == from) && !GamePatcher.HeroDeadName.IsMatch(s.Name))
                         .Where(s => !IsNoResumeState(s.Name) && !IsUnsafeState(s))
                         .OrderByDescending(IsRestingState)
                         .FirstOrDefault()
                     ?? fsm.FsmStates.FirstOrDefault(s => !IsNoResumeState(s.Name) && IsRestingState(s));
        if (target == null) {
            return false;
        }

        foreach (var flag in fsm.FsmVariables.BoolVariables) {
            if (GamePatcher.HeroDeadName.IsMatch(flag.Name)) {
                flag.Value = false;
            }
        }

        LogStillLeft(fsm, from, "hero_dead_state", "set_state", target.Name);
        fsm.SetState(target.Name);
        return true;
    }

    private static readonly Regex RestsOnPurposeName = new(
        @"wait|await|ready|hidden|inactive|pause|convo|title|\brest\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled
    );

    private static readonly Regex HitEventName = new(
        @"HIT|DAMAGE|PARRY|STUN|DEAD|DEATH|HERO|HORNET|BLOCK|CLASH",
        RegexOptions.IgnoreCase | RegexOptions.Compiled
    );

    private static readonly Regex EndEventName = new(
        @"END|LAND|FINISH|COMPLETE|DONE|STOP", RegexOptions.IgnoreCase | RegexOptions.Compiled
    );

    /// <summary>Action types (by name part) with a lasting effect.</summary>
    private static readonly string[] PermanentActionParts = [
        "Reward", "Collect", "Pickup", "PlayerData", "Save", "Death", "Kill", "Corpse", "Currency", "GiveItem"
    ];

    /// <summary>Action types (by name part) of a state that is in the middle of a move.</summary>
    private static readonly string[] MovingActionParts = [
        "Velocity", "Accelerate", "Decelerate", "Chase", "Tween", "Translate", "MoveTowards", "MoveBy",
        "AnimatePosition", "AnimateX", "AnimateY", "AnimateRigidBody", "CheckCollision", "RayCast", "FlyTo"
    ];

    /// <summary>
    /// Last line of defence, for a move that cannot end here (its tween, coroutine or cached values were left behind):
    /// the body has not moved and the state has not changed for a while, no timer runs, and the state is one that ends
    /// by itself. It is entered again first; if that does not help, its own exit event is sent, so the states that
    /// clean up after the move run as usual.
    /// </summary>
    private bool TryUnstickStill(
        int index, PlayMakerFSM fsm, FsmState state, float inState, bool waiting, float now
    ) {
        var after = waiting ? StillWaitingRestartSeconds : StillRestartSeconds;
        if (_stillRecoveries >= MaxStillRecoveries || _left[index] || inState < after || now - _lastMoved < after ||
            Time.timeScale <= 0f || !IsAlive() || !IsMidMove(state) || IsTimerRunning(fsm, state, inState)) {
            return false;
        }

        if (_restartedAt[index] <= 0f && !IsUnsafeState(state)) {
            _restartedAt[index] = now;
            _stillRecoveries++;
            _restartsOf[state.Name] = _restartsOf.TryGetValue(state.Name, out var count) ? count + 1 : 1;
            TestEventLog.Log(
                "promoted_state_restarted",
                ("object", (object?)_host.name), ("ssmpId", _id), ("fsm", fsm.FsmName), ("state", state.Name),
                ("reason", "still"), ("secondsInState", System.Math.Round(inState, 1))
            );
            fsm.SetState(state.Name);
            StartTrace("restart");
            return true;
        }

        if (now - _restartedAt[index] < StillLeaveSeconds) {
            return false;
        }

        _left[index] = true;
        _stillRecoveries++;
        var exit = FindExit(fsm, state);
        if (exit != null) {
            LogStillLeft(fsm, state.Name, "still", "event " + exit.EventName, exit.ToState);
            fsm.Fsm.Event(exit.FsmEvent);
            return true;
        }

        LogStillLeft(fsm, state.Name, "still", "resting_state", "");
        return ResumeAtRest(index, fsm, state, "still");
    }

    /// <summary>
    /// Whether the state ends by itself in normal play. States that rest on purpose (idle, stunned, talking, dormant,
    /// phase change) and states that only wait for something to happen are not.
    /// </summary>
    private static bool IsMidMove(FsmState state) {
        if (IsNoResumeState(state.Name) || RestsOnPurposeName.IsMatch(state.Name) || RestingName.IsMatch(state.Name) ||
            WaitsForOrder(state)) {
            return false;
        }

        return state.Transitions.Any(t => t.EventName == "FINISHED") ||
               GetAnimationCompleteEvent(state) != null ||
               state.Actions.Any(a => a.Enabled && MovingActionParts.Any(p => a.GetType().Name.Contains(p)));
    }

    /// <summary>Whether a delayed event or a wait of the state is still due.</summary>
    private static bool IsTimerRunning(PlayMakerFSM fsm, FsmState state, float inState) {
        if (fsm.Fsm.DelayedEvents is { Count: > 0 }) {
            return true;
        }

        foreach (var action in state.ActiveActions) {
            var type = action.GetType();
            if (!type.Name.StartsWith("Wait") && !type.Name.Contains("Delay") && !type.Name.Contains("Timer")) {
                continue;
            }

            foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Instance)) {
                if (field.FieldType == typeof(FsmFloat) && field.GetValue(action) is FsmFloat time &&
                    (field.Name.IndexOf("time", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     field.Name.IndexOf("delay", StringComparison.OrdinalIgnoreCase) >= 0) &&
                    time.Value >= inState) {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// The transition by which the state normally ends: finished, else an "end" or "land" event, else the first one
    /// that does not report a hit or a death and is no attack order. Never into a state that must not be entered this way.
    /// </summary>
    private static FsmTransition? FindExit(PlayMakerFSM fsm, FsmState state) =>
        state.Transitions
            .Where(t => t.FsmEvent != null && !HitEventName.IsMatch(t.EventName) && !IsAttackOrder(t.EventName))
            // Spawning is part of a normal move; deaths, rewards and saved data are not
            .Where(t => fsm.GetStateOrNull(t.ToState) is { } to && !IsNoResumeState(to.Name) && !IsPermanentState(to))
            .OrderBy(t => t.EventName == "FINISHED" ? 0 : EndEventName.IsMatch(t.EventName) ? 1 : 2)
            .FirstOrDefault();

    private static bool IsPermanentState(FsmState state) => HasActionNamed(state, PermanentActionParts);

    private static bool HasActionNamed(FsmState state, string[] parts) =>
        // "SetSpecialDeath" is no death: it only says how one would go, and Nyleth's every way out of her leap has it
        state.Actions.Any(a => a.GetType().Name is var name && name != "SetSpecialDeath" && parts.Any(name.Contains));

    private void LogStillLeft(PlayMakerFSM fsm, string state, string reason, string via, string to) {
        TestEventLog.Log(
            "promoted_state_stuck_left",
            ("object", (object?)_host.name), ("ssmpId", _id), ("fsm", fsm.FsmName), ("state", state),
            ("reason", reason), ("via", via), ("to", to),
            ("position", _host.transform.position.ToString()),
            ("sincePromotion", System.Math.Round(Time.unscaledTime - _promotedAt, 1))
        );
    }

    /// <summary>
    /// Second line of defence: a state that waits for an animation or a landing for too long. A stopped clip that
    /// should have completed sends its completion event; otherwise the FSM resumes in a resting state.
    /// </summary>
    private bool TryResume(int index, PlayMakerFSM fsm, FsmState state, Rigidbody2D? body, float inState, float now) {
        if (!IsAlive()) {
            return false;
        }

        var animator = _host.GetComponent<tk2dSpriteAnimator>();
        var completeEvent = GetAnimationCompleteEvent(state);
        if (completeEvent != null && !_completeSent[index] && _animationRecoveries < MaxAnimationRecoveries && inState >= AnimationRecoverySeconds &&
            animator != null && !animator.Playing) {
            // The clip has stopped (at its last frame) but the state never got the completion: it is complete
            _completeSent[index] = true;
            _animationRecoveries++;
            LogRecovery(fsm, "send_animation_complete", completeEvent.Name, inState, 0f, IsGrounded());
            fsm.Fsm.Event(completeEvent);
            return true;
        }

        // Something else has put a looping clip over the one the state waits for: that one never completes
        var loopEvent = GetAnimationEvent(state, "Complete");
        if (loopEvent != null && !_completeSent[index] && _animationRecoveries < MaxAnimationRecoveries &&
            inState >= LoopingClipSeconds && IsLoopingWithoutMarker(animator) && !IsTimerRunning(fsm, state, inState)) {
            _completeSent[index] = true;
            _animationRecoveries++;
            LogRecovery(fsm, "complete_looping_clip", animator!.CurrentClip.name, inState, 0f, IsGrounded());
            fsm.Fsm.Event(loopEvent);
            return true;
        }

        var markerEvent = GetAnimationEvent(state, "TriggerEvent");
        if (markerEvent != null && !_completeSent[index] && _animationRecoveries < MaxAnimationRecoveries &&
            inState >= AnimationRecoverySeconds && IsLoopingPastMarker(animator)) {
            _completeSent[index] = true;
            _animationRecoveries++;
            LogRecovery(fsm, "send_animation_marker", markerEvent.Name, inState, 0f, IsGrounded());
            fsm.Fsm.Event(markerEvent);
            return true;
        }

        if (_recoveries >= MaxRecoveries || _resumed[index] || inState < ResumeSeconds || IsNoResumeState(state.Name)) {
            return false;
        }

        // A body that still moves is in a legitimate jump or fall
        var restFor = _restSince >= 0f ? now - _restSince : 0f;
        if (IsPhysicsWait(state) && restFor < 3f && body != null) {
            return false;
        }

        return ResumeAtRest(index, fsm, state, "watch");
    }

    /// <summary>Puts the FSM into the nearest resting or decision state reachable from its state.</summary>
    private bool ResumeAtRest(int index, PlayMakerFSM fsm, FsmState from, string reason) {
        var path = FindRestingState(fsm, from);
        if (path == null || path.Count == 0) {
            TestEventLog.Log(
                "promoted_fsm_resume_none",
                ("object", (object?)_host.name), ("ssmpId", _id), ("fsm", fsm.FsmName), ("state", from.Name),
                ("reason", reason)
            );
            _resumed[index] = true;
            return false;
        }

        var target = path[path.Count - 1];
        var body = _host.GetComponent<Rigidbody2D>();
        TestEventLog.Log(
            "promoted_fsm_resume",
            ("object", (object?)_host.name), ("ssmpId", _id), ("fsm", fsm.FsmName), ("from", from.Name),
            ("to", target), ("path", string.Join(">", path)), ("reason", reason),
            ("velocity", (object?)(body != null ? body.linearVelocity.ToString() : null)),
            ("gravityScale", (object?)(body != null ? body.gravityScale : null)),
            ("position", _host.transform.position.ToString()), ("grounded", IsGrounded()),
            ("sincePromotion", System.Math.Round(Time.unscaledTime - _promotedAt, 1))
        );

        _resumed[index] = true;
        if (reason == "watch") {
            _recoveries++;
        }

        if (body != null && body.bodyType == RigidbodyType2D.Dynamic) {
            body.linearVelocity = Vector2.zero;
        }

        fsm.SetState(target);
        StartTrace("resume");
        return true;
    }

    /// <summary>
    /// Breadth-first search along the transitions for the nearest resting or decision state. States that are intros,
    /// phase changes, deaths or that spawn things or touch saved data are neither targets nor crossed.
    /// </summary>
    private static List<string>? FindRestingState(PlayMakerFSM fsm, FsmState from) {
        var previous = new Dictionary<string, string?> { [from.Name] = null };
        var queue = new Queue<(FsmState State, int Depth)>();
        queue.Enqueue((from, 0));
        while (queue.Count > 0) {
            var (current, depth) = queue.Dequeue();
            if (depth >= ResumeSearchDepth) {
                continue;
            }

            foreach (var transition in current.Transitions) {
                var name = transition.ToState;
                if (string.IsNullOrEmpty(name) || previous.ContainsKey(name)) {
                    continue;
                }

                var next = fsm.GetStateOrNull(name);
                if (next == null || IsNoResumeState(name) || IsUnsafeState(next)) {
                    continue;
                }

                previous[name] = current.Name;
                if (IsRestingState(next)) {
                    var path = new List<string>();
                    for (var n = name; n != null; n = previous[n]) {
                        if (n != from.Name) {
                            path.Insert(0, n);
                        }
                    }

                    return path;
                }

                queue.Enqueue((next, depth + 1));
            }
        }

        return null;
    }

    private static readonly Regex RestingName = new(
        @"(^|\s)(idle)(\s|$|\d)|choice|choose|decide|decision",
        RegexOptions.IgnoreCase | RegexOptions.Compiled
    );

    private static readonly Regex NoResumeNamePattern = new(
        @"intro|roar|wake|appear|enter|start|phase|death|die|dead|stagger|stun|transform|rage|defeat|corpse|heal|bind|" +
        @"cutscene|dialogue|talk|spawn|init|dormant|sleep|invade|respawn|restore|explode",
        RegexOptions.IgnoreCase | RegexOptions.Compiled
    );

    // "Idle Start" is where Captain Blueblood's attacks end, not an intro
    private static bool IsNoResumeState(string name) =>
        NoResumeNamePattern.IsMatch(name.StartsWith("Idle Start", StringComparison.Ordinal) ? "Idle" : name);

    private static bool IsRestingState(FsmState state) {
        if (IsPhysicsWait(state)) {
            return false;
        }

        return RestingName.IsMatch(state.Name) ||
               state.Actions.Any(a => a.GetType().Name.StartsWith("SendRandomEvent"));
    }

    private static bool IsUnsafeState(FsmState state) => HasActionNamed(state, UnsafeActionParts);

    /// <summary>Whether the state waits for a collision check (landing) to send its event.</summary>
    private static bool IsPhysicsWait(FsmState state) =>
        state.Actions.Any(a => a.GetType().Name.StartsWith("CheckCollisionSide"));

    /// <summary>
    /// The animation-complete event of an animation action of the state that has a transition. Also of a finished one:
    /// Tk2dWatchAnimationEvents finishes when the clip has stopped, even if its marker in the clip was missed.
    /// </summary>
    private static FsmEvent? GetAnimationCompleteEvent(FsmState state) =>
        GetAnimationEvent(state, "Complete", "TriggerEvent");

    /// <summary>
    /// Whether the clip repeats its end section and its marker lies before that section: the marker was passed before
    /// this copy took over and never comes again, while the clip never stops (Lost Lace 'Tendril A Antic').
    /// </summary>
    private static bool IsLoopingPastMarker(tk2dSpriteAnimator? animator) {
        var clip = animator == null || !animator.Playing ? null : animator.CurrentClip;
        if (clip is not { wrapMode: tk2dSpriteAnimationClip.WrapMode.LoopSection }) return false;

        return animator!.CurrentFrame >= clip.loopStart &&
               clip.frames.Take(clip.loopStart).Any(f => f.triggerEvent) &&
               !clip.frames.Skip(clip.loopStart).Any(f => f.triggerEvent);
    }

    private static bool IsLoopingWithoutMarker(tk2dSpriteAnimator? animator) =>
        animator != null && animator.Playing && animator.CurrentClip is {
            wrapMode: tk2dSpriteAnimationClip.WrapMode.Loop or tk2dSpriteAnimationClip.WrapMode.LoopSection
        } clip && !clip.frames.Any(f => f.triggerEvent);

    /// <summary>The first event of an animation action, by part of its field name, that has a transition.</summary>
    private static FsmEvent? GetAnimationEvent(FsmState state, params string[] parts) {
        var active = state.Actions.Where(a => a.Enabled);

        // A clip can also move the FSM on by an event frame inside it (Bell Beast 'Leap Land', First Sinner 'Slice Charge
        // Antic'). The callers only use it once the clip has stopped, so that frame was missed
        foreach (var part in parts)
        foreach (var action in active) {
            var type = action.GetType();
            if (!type.Name.StartsWith("Tk2d") || !type.Name.Contains("Animation")) {
                continue;
            }

            foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Instance)) {
                if (field.FieldType != typeof(FsmEvent) ||
                    field.Name.IndexOf(part, StringComparison.OrdinalIgnoreCase) < 0) {
                    continue;
                }

                if (field.GetValue(action) is FsmEvent fsmEvent &&
                    state.Transitions.Any(t => t.FsmEvent == fsmEvent)) {
                    return fsmEvent;
                }
            }
        }

        return null;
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
            StartTrace("reenter");
        }
    }

    private bool IsAlive() {
        var health = _host.GetComponent<HealthManager>();
        if (health == null || health.isDead || health.hp <= 0) {
            return false;
        }

        // A body that passes its damage on (the second Conchfly) keeps its own HP when the fight is over
        var target = health.SendDamageTo;
        if (ReferenceEquals(target, null) || target != null && !target.isDead && target.hp > 0) {
            return true;
        }

        if (!_beatenLogged) {
            _beatenLogged = true;
            TestEventLog.Log(
                "promoted_watch_beaten",
                ("object", (object?)_host.name), ("ssmpId", _id), ("target", target != null ? target.name : null)
            );
        }

        return false;
    }

    private bool _beatenLogged;

    /// <summary>Seconds outside of the arena, in one state, before the boss is put back.</summary>
    private const float OutsideRescueSeconds = 8f;

    /// <summary>Seconds without any movement, after the other recoveries, before the boss is put back.</summary>
    private const float StillRescueSeconds = 15f;

    private const int MaxRescues = 3;

    /// <summary>States to start over from, in order of preference.</summary>
    private static readonly string[] RescueStates = ["Idle", "Idle Start", "Choice"];

    private readonly BossGoodSpot _spot;
    private readonly Dictionary<string, int> _restartsOf = new();
    private float _outsideSince = -1f;
    private float _rescuedAt;
    private int _rescues;

    /// <summary>
    /// The last safety net, so that the fight can always be finished: a boss that has left the arena, or that still
    /// stands after its state was entered again twice or after another recovery, is put where it last stood and into
    /// the state it chooses its next move from.
    /// </summary>
    private bool TryRescue(float now) {
        var outside = _spot.IsOutside(_host.transform.position);
        if (!outside) _outsideSince = -1f;
        else if (_outsideSince < 0f) _outsideSince = now;

        if (_rescues >= MaxRescues || now - _rescuedAt < StillRescueSeconds || Time.timeScale <= 0f || !IsAlive() ||
            !AnyPlayerAlive()) {
            return false;
        }

        var index = _fsms.FindIndex(f => f != null && f.FsmName == "Control");
        if (index < 0 || !_fsms[index].enabled || _fsms[index].Fsm.ActiveState is not { } state) return false;

        var inState = now - _stateSince[index];
        // Stunned, dead, talking, changing phase or waiting off the stage for its turn: it stays there on purpose
        if (IsNoResumeState(state.Name) || WaitsForOrder(state) || IsTimerRunning(_fsms[index], state, inState)) return false;

        string reason;
        if (outside && now - _outsideSince >= OutsideRescueSeconds && inState >= OutsideRescueSeconds) {
            reason = "outside";
        } else if (_restartsOf.TryGetValue(state.Name, out var restarts) && restarts >= 2 &&
                   now - _lastMoved >= StillRestartSeconds) {
            reason = "restarts";
        } else if (_stillRecoveries + _recoveries + _animationRecoveries > 0 &&
                   now - _lastMoved >= StillRescueSeconds && inState >= StillRescueSeconds) {
            reason = "still";
        } else {
            return false;
        }

        var target = RescueStates.Select(n => _fsms[index].GetStateOrNull(n))
            .FirstOrDefault(s => s != null && !IsUnsafeState(s));
        if (target == null) return false;

        _rescues++;
        _rescuedAt = now;
        _lastMoved = now;
        _outsideSince = -1f;
        var from = state.Name;
        var at = _host.transform.position;

        // As they were when it was found: whether the gates were solid and the body one that they can stop
        var gates = Arena.ArenaSync.DescribeGates();
        var bodyWas = _host.TryGetComponent<Rigidbody2D>(out var body)
            ? $"{body.bodyType},collider={_host.GetComponent<Collider2D>() is { enabled: true }}"
            : "";

        _host.transform.position = _spot.Spot;
        if (body != null) {
            body.bodyType = RigidbodyType2D.Dynamic;
            body.gravityScale = _spot.Gravity;
            body.linearVelocity = Vector2.zero;
        }

        foreach (var collider in _host.GetComponents<Collider2D>()) collider.enabled = true;
        if (_host.TryGetComponent<MeshRenderer>(out var renderer)) renderer.enabled = true;
        _fsms[index].SetState(target.Name);
        // Where the states before this one need another body than the usual
        StateBodySetup.Apply(_host, _fsms);
        StartTrace("rescue");

        TestEventLog.Log(
            "promoted_boss_rescued",
            ("object", (object?)_host.name), ("ssmpId", _id), ("reason", reason), ("from", from), ("to", target.Name),
            ("fromPosition", at.ToString()), ("toPosition", _spot.Spot.ToString()), ("gates", gates),
            ("bodyWas", bodyWas),
            ("sincePromotion", System.Math.Round(now - _promotedAt, 1))
        );
        return true;
    }

    /// <summary>
    /// Whether the state waits for an attack order from the room or another body (the Conchflies' "Away"): it rests on
    /// purpose, and may do so for good once the fight is over.
    /// </summary>
    private static bool WaitsForOrder(FsmState state) =>
        GetAnimationCompleteEvent(state) == null &&
        state.Transitions.All(t => t.EventName != "FINISHED") &&
        state.Transitions.Any(t => IsAttackOrder(t.EventName));

    private static bool IsAttackOrder(string eventName) => eventName.StartsWith("ATTACK", StringComparison.Ordinal);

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
                ("animation", DescribeAnimation()),
                ("activeActionNames", string.Join(",", state.ActiveActions.Select(a => a.GetType().Name))),
                ("body", DescribeBody(body)),
                ("secondsSinceMoved", System.Math.Round(now - _lastMoved, 1)),
                ("fixedUpdateCycle", CustomPlayerLoop.FixedUpdateCycle),
                ("secondsSinceFixedCycleChange", System.Math.Round(now - _fixedCycleSince, 1)),
                ("time", $"scale={Time.timeScale} fixedDt={Time.fixedDeltaTime} sim={Physics2D.simulationMode} gravity={Physics2D.gravity}"),
                ("touchingTerrain", (object?)(body != null && body.IsTouchingLayers(TerrainMask)))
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

        var clip = animator.CurrentClip;
        return $"{clip.name} playing={animator.Playing} paused={animator.Paused} frame={animator.CurrentFrame}/" +
               $"{clip.frames.Length} wrap={clip.wrapMode} fps={clip.fps} clipTime={animator.ClipTimeSeconds:0.00} " +
               $"enabled={animator.enabled} clipFps={animator.ClipFps}";
    }

    private static string DescribeBody(Rigidbody2D? body) {
        if (body == null) {
            return "none";
        }

        return $"mass={body.mass} sleepMode={body.sleepMode} sleeping={body.IsSleeping()} " +
               $"interpolation={body.interpolation} collision={body.collisionDetectionMode} " +
               $"autoMass={body.useAutoMass} colliders={body.attachedColliderCount} " +
               $"inertia={body.inertia} drag={body.linearDamping}";
    }
}
