// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using HutongGames.PlayMaker;
using MonoMod.RuntimeDetour;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Fsm;

/// <summary>
/// Diagnostics for PlayMaker's loop limit. PlayMaker disables an FSM that enters more than 1000 states within one
/// frame (log line "&lt;object&gt; : &lt;fsm&gt; : Loop count exceeded limit: 1000"), which is permanent for that FSM.
/// To find out which states looped, every state entry writes to a small fixed ring buffer (no allocation, a few
/// stores per state change, nothing per frame). When the loop limit message shows up in the Unity log, the last
/// transitions of that FSM and its float variables are written as the <c>fsm_loop_limit</c> test event.
/// </summary>
internal static class FsmLoopDiagnostics {
    /// <summary>
    /// Marker of the PlayMaker error message.
    /// </summary>
    private const string LoopMessage = "Loop count exceeded limit";

    /// <summary>
    /// Size of the ring buffer of state entries (all FSMs).
    /// </summary>
    private const int RingSize = 256;

    /// <summary>
    /// The number of transitions that is written to the event.
    /// </summary>
    private const int ReportedTransitions = 30;

    /// <summary>
    /// The maximum number of loop events written per run, so a flood of loop errors cannot flood the log.
    /// </summary>
    private const int MaxReports = 6;

    private static readonly HutongGames.PlayMaker.Fsm?[] RingFsm = new HutongGames.PlayMaker.Fsm?[RingSize];
    private static readonly string?[] RingState = new string?[RingSize];
    private static readonly string?[] RingEvent = new string?[RingSize];
    private static readonly int[] RingFrame = new int[RingSize];

    /// <summary>
    /// Index where the next entry is written.
    /// </summary>
    private static int _next;

    /// <summary>
    /// The number of loop events written so far.
    /// </summary>
    private static int _reports;

    /// <summary>
    /// The state entry detour, kept so that it is not collected.
    /// </summary>
    // ReSharper disable once NotAccessedField.Local
    private static Hook? _enterStateHook;

    /// <summary>
    /// The FSM that last entered the state <c>Retry Frame</c>, the frame of that and the number of entries in it.
    /// </summary>
    private static HutongGames.PlayMaker.Fsm? _retryFsm;
    private static int _retryFrame;
    private static int _retryCount;

    /// <summary>
    /// Gets how often the FSM entered a state named <c>Retry Frame</c> in the current frame. Such states have no
    /// actions and finish at once, so a retry through them does not wait a frame.
    /// </summary>
    public static int RetryFrameCount(HutongGames.PlayMaker.Fsm? fsm) {
        return fsm != null && fsm == _retryFsm && _retryFrame == Time.frameCount ? _retryCount : 0;
    }

    private delegate void EnterStateOrig(HutongGames.PlayMaker.Fsm self, FsmState state);

    /// <summary>
    /// Install the state entry detour and the log listener. Must be called on the main thread.
    /// </summary>
    public static void Initialize() {
        try {
            // Public in the publicized reference assembly only, not in the game
            var enterState = typeof(HutongGames.PlayMaker.Fsm).GetMethod(
                nameof(HutongGames.PlayMaker.Fsm.EnterState),
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public |
                System.Reflection.BindingFlags.NonPublic,
                null, new[] { typeof(FsmState) }, null
            );
            if (enterState == null) {
                Logger.Warn("Could not find Fsm#EnterState, FSM loop diagnostics not installed");
                return;
            }

            _enterStateHook = new Hook(enterState, OnEnterState);
            Application.logMessageReceived += OnLogMessage;
        } catch (Exception e) {
            Logger.Warn($"Could not install FSM loop diagnostics: {e.Message}");
        }
    }

    private static void OnEnterState(EnterStateOrig orig, HutongGames.PlayMaker.Fsm self, FsmState state) {
        try {
            var i = _next;
            _next = (i + 1) % RingSize;
            RingFsm[i] = self;
            RingState[i] = state?.Name;
            RingEvent[i] = self.LastTransition?.EventName;
            RingFrame[i] = Time.frameCount;

            if (state?.Name == "Retry Frame") {
                if (_retryFsm == self && _retryFrame == Time.frameCount) {
                    _retryCount++;
                } else {
                    _retryFsm = self;
                    _retryFrame = Time.frameCount;
                    _retryCount = 1;
                }
            }
        } catch (Exception) {
            // Diagnostics must never break the game's FSM
        }

        orig(self, state!);
    }

    private static void OnLogMessage(string condition, string stackTrace, LogType type) {
        if (type != LogType.Error || _reports >= MaxReports || !condition.Contains(LoopMessage)) return;

        _reports++;
        try {
            Report(condition);
        } catch (Exception e) {
            Logger.Warn($"Could not write FSM loop event: {e.Message}");
        }
    }

    private static void Report(string message) {
        // Message: "<object> : <fsm> : [<state> :] Loop count exceeded limit: 1000. ..."
        // Find the FSM of the newest ring entry whose "<object> : <fsm> : " prefix starts the message
        HutongGames.PlayMaker.Fsm? fsm = null;
        for (var n = 1; n <= RingSize && fsm == null; n++) {
            var candidate = RingFsm[(_next - n + RingSize) % RingSize];
            if (candidate == null) continue;

            var key = $"{candidate.GameObjectName} : {candidate.Name} : ";
            if (message.StartsWith(key, StringComparison.Ordinal)) fsm = candidate;
        }

        var transitions = new List<string>(ReportedTransitions);
        var distinct = new Dictionary<string, int>();
        var total = 0;
        var firstFrame = 0;
        var lastFrame = 0;
        for (var n = 1; n <= RingSize; n++) {
            var index = (_next - n + RingSize) % RingSize;
            if (RingFsm[index] == null || RingFsm[index] != fsm) continue;

            var state = RingState[index] ?? "?";
            if (transitions.Count < ReportedTransitions) {
                transitions.Add($"{RingEvent[index] ?? "-"} -> {state}");
            }

            distinct[state] = distinct.TryGetValue(state, out var count) ? count + 1 : 1;
            total++;
            if (total == 1) lastFrame = RingFrame[index];
            firstFrame = RingFrame[index];
        }

        // Newest first in the ring, reverse into chronological order
        transitions.Reverse();

        var floats = new Dictionary<string, float>();
        if (fsm != null) {
            foreach (var variable in fsm.Variables.FloatVariables) {
                if (floats.Count >= 40) break;
                floats[variable.Name] = variable.Value;
            }
        }

        object? hero = null;
        var heroController = HeroController.instance;
        if (heroController != null) {
            var position = heroController.transform.position;
            hero = new { x = position.x, y = position.y };
        }

        TestEventLog.Log(
            "fsm_loop_limit",
            ("message", message),
            ("fsm", fsm?.Name),
            ("object", fsm?.GameObjectName),
            ("activeState", fsm?.ActiveStateName),
            ("ringEntries", total),
            ("frames", new[] { firstFrame, lastFrame, Time.frameCount }),
            ("distinctStates", distinct),
            ("lastTransitions", transitions),
            ("floats", floats),
            ("hero", hero)
        );
    }
}
