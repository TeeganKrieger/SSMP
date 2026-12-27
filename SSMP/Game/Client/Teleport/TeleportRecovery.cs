// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changes:
// 2026-12-27: a hero whose room entry never ends (no load running) is found and released, see IsStranded

using System;
using System.Collections.Generic;
using System.Reflection;
using GlobalEnums;
using SSMP.Util;
using UnityEngine;
using UnityEngine.SceneManagement;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Teleport;

/// <summary>
/// Diagnostics and recovery for scene transitions that never finish (the game stays in EXITING_LEVEL with the hero in
/// no_input). The game's <c>BeginSceneTransitionRoutine</c> sets <c>sceneLoad</c>/<c>IsInSceneTransition</c> before it
/// starts loading and only clears them in the load's <c>Finish</c> callback. If the coroutine dies (exception in
/// the game or another mod), or waits for something that never happens (camera fade timer running on scaled time,
/// the checkpoint sprite, the addressable scene load, a boss scene unload), nothing resets them and a following
/// transition is silently ignored because <c>sceneLoad != null</c>.
/// </summary>
internal static class TeleportRecovery {
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public |
                                     BindingFlags.NonPublic;

    private static readonly FieldInfo? SceneLoadField = typeof(global::GameManager).GetField("sceneLoad", Any);
    private static readonly FieldInfo? IsLoadingField = typeof(global::GameManager).GetField("isLoading", Any);

    private static readonly FieldInfo? WaitManualField =
        typeof(global::GameManager).GetField("waitForManualLevelStart", Any);

    private static readonly PropertyInfo? InTransitionProperty =
        typeof(global::GameManager).GetProperty("IsInSceneTransition", Any);

    private static readonly PropertyInfo? WaitingForSceneReadyProperty =
        typeof(global::GameManager).GetProperty("IsWaitingForSceneReady", Any);

    /// <summary>
    /// The scene load the game is currently running, or null.
    /// </summary>
    internal static SceneLoad? GetSceneLoad() {
        var gm = global::GameManager.SilentInstance;
        return gm == null ? null : SceneLoadField?.GetValue(gm) as SceneLoad;
    }

    /// <summary>
    /// Whether the game looks stuck in a scene transition right now (not necessarily for long).
    /// </summary>
    internal static bool IsTransitionState() {
        var gm = global::GameManager.SilentInstance;
        if (gm == null) {
            return false;
        }

        var hc = HeroController.SilentInstance;
        return gm.IsInSceneTransition ||
               GetSceneLoad() != null ||
               gm.GameState == GameState.EXITING_LEVEL ||
               (hc != null && hc.transitionState == HeroTransitionState.EXITING_SCENE);
    }

    /// <summary>
    /// Seconds after which a room entry that has not ended counts as one that never will. A real one takes a few.
    /// </summary>
    private const float StrandedSeconds = 8f;

    /// <summary>
    /// Unscaled time since which the hero has not finished entering the room, negative while all is well.
    /// </summary>
    private static float _unreadySince = -1f;

    /// <summary>
    /// Whether <c>hero_stranded</c> was logged for the current case.
    /// </summary>
    private static bool _strandedLogged;

    /// <summary>
    /// Called every frame: follows how long the hero has been in a room entry. No scene load is running then, so
    /// nothing else in this class sees it (e.g. a hero flung up by an entrance that nothing catches).
    /// </summary>
    internal static void WatchStranded() {
        var gm = global::GameManager.SilentInstance;
        var hc = HeroController.SilentInstance;
        if (gm == null || hc == null || gm.IsInSceneTransition ||
            gm.GameState != GameState.ENTERING_LEVEL && !(gm.GameState == GameState.PLAYING &&
                                                          IsEntering(hc.transitionState))) {
            _unreadySince = -1f;
            _strandedLogged = false;
            return;
        }

        if (_unreadySince < 0f) {
            _unreadySince = Time.unscaledTime;
        } else if (!_strandedLogged && IsStranded()) {
            _strandedLogged = true;
            TestEventLog.Log("hero_stranded", ("state", ToDictionary(Snapshot())));
        }
    }

    /// <summary>
    /// Whether the hero has been entering the room for far too long.
    /// </summary>
    internal static bool IsStranded() => _unreadySince >= 0f && Time.unscaledTime - _unreadySince >= StrandedSeconds;

    private static bool IsEntering(HeroTransitionState state) =>
        state is HeroTransitionState.ENTERING_SCENE or HeroTransitionState.DROPPING_DOWN
            or HeroTransitionState.WAITING_TO_ENTER_LEVEL;

    /// <summary>
    /// Give a stranded hero the body and the game state back, where she is. The caller moves her to a safe place.
    /// </summary>
    /// <param name="source">Who asked for it, for the log.</param>
    /// <returns>Whether the hero was stranded.</returns>
    internal static bool ReleaseStranded(string source) {
        var gm = global::GameManager.SilentInstance;
        var hc = HeroController.SilentInstance;
        if (gm == null || hc == null || !IsStranded()) {
            return false;
        }

        var before = Snapshot();
        var steps = new List<string>();

        void Step(string name, Action action) {
            try {
                action();
                steps.Add(name);
            } catch (Exception e) {
                steps.Add(name + "!" + e.GetType().Name);
                Logger.Debug($"Stranded release step {name} failed: {e.Message}");
            }
        }

        // A scripted launch turns the body kinematic and leaves gravity to the room that catches it
        Step("body", () => {
            hc.rb2d.isKinematic = false;
            hc.rb2d.linearVelocity = Vector2.zero;
        });
        Step("hero_transition", () => hc.transitionState = HeroTransitionState.WAITING_TO_TRANSITION);
        Step("game_state", () => gm.SetState(GameState.PLAYING));
        Step("hero_finish_entering", () => hc.FinishedEnteringScene(setHazardMarker: false, preventRunBob: true));
        Step("hero_gravity", () => hc.AffectedByGravity(true));
        Step("hero_control", () => hc.RegainControl());
        Step("hero_idle", () => hc.SetState(ActorStates.idle));
        Step("hero_animation", () => hc.StartAnimationControl());
        Step("camera", () => gm.cameraCtrl.StopFreeze(true));
        Step("fade_in", () => gm.FadeSceneIn());

        _unreadySince = -1f;
        TestEventLog.Log(
            "transition_recovered",
            ("reason", "stranded"),
            ("source", source),
            ("scene", SceneManager.GetActiveScene().name),
            ("steps", steps),
            ("before", ToDictionary(before)),
            ("after", ToDictionary(Snapshot()))
        );
        return true;
    }

    /// <summary>
    /// Collect the state that decides whether a scene transition can progress.
    /// </summary>
    internal static List<(string, object?)> Snapshot() {
        var list = new List<(string, object?)>();
        try {
            var gm = global::GameManager.SilentInstance;
            var hc = HeroController.SilentInstance;
            list.Add(("scene", SceneManager.GetActiveScene().name));
            list.Add(("timeScale", Time.timeScale));
            if (gm != null) {
                list.Add(("gameState", gm.GameState.ToString()));
                list.Add(("inTransition", gm.IsInSceneTransition));
                list.Add(("isLoading", IsLoadingField?.GetValue(gm)));
                list.Add(("waitManual", WaitManualField?.GetValue(gm)));
                list.Add(("collectingGarbage", global::GameManager.IsCollectingGarbage));
                list.Add(("paused", gm.IsGamePaused()));
                var checkpoint = gm.ui != null ? gm.ui.checkpointSprite : null;
                list.Add(("checkpointSprite", checkpoint == null ? "none" : checkpoint.State.ToString()));
            }

            if (hc != null) {
                list.Add(("heroTransition", hc.transitionState.ToString()));
                list.Add(("heroNoInput", !hc.acceptingInput));
                list.Add(("heroRelinquished", hc.controlReqlinquished));
            }

            list.Add(("bossTransitioning", BossSceneController.IsTransitioning));

            var load = GetSceneLoad();
            list.Add(("sceneLoad", load == null ? "none" : load.TargetSceneName));
            if (load != null) {
                list.Add(("fetchAllowed", load.IsFetchAllowed));
                list.Add(("activationAllowed", load.IsActivationAllowed));
                list.Add(("waitForFade", load.WaitForFade));
                list.Add(("loadFinished", load.IsFinished));
                var handle = load.OperationHandle;
                var valid = handle.IsValid();
                list.Add(("handleValid", valid));
                if (valid) {
                    list.Add(("handleDone", handle.IsDone));
                    list.Add(("handleStatus", handle.Status.ToString()));
                    list.Add(("handlePercent", handle.PercentComplete));
                }
            }
        } catch (Exception e) {
            list.Add(("snapshotError", e.Message));
        }

        return list;
    }

    /// <summary>
    /// Reset a stuck scene transition: clears the game's transition flags, releases a scene that was fetched but not
    /// activated, and gives the hero control back in the current scene. Every step is individually guarded.
    /// </summary>
    /// <param name="reason">Why the recovery runs, for the log.</param>
    /// <param name="source">Who asked for it (<c>watchdog</c>, <c>command</c>).</param>
    /// <returns>Whether the recovery ran (false if the game was not in a transition state).</returns>
    internal static bool Recover(string reason, string source) {
        var gm = global::GameManager.SilentInstance;
        var hc = HeroController.SilentInstance;
        if (gm == null || !IsTransitionState()) {
            return false;
        }

        var before = Snapshot();
        var steps = new List<string>();
        var activeScene = SceneManager.GetActiveScene().name;

        void Step(string name, Action action) {
            try {
                action();
                steps.Add(name);
            } catch (Exception e) {
                steps.Add(name + "!" + e.GetType().Name);
                Logger.Debug($"Teleport recovery step {name} failed: {e.Message}");
            }
        }

        var load = GetSceneLoad();
        var targetActive = load != null && load.TargetSceneName == activeScene;

        if (load != null && !targetActive) {
            // Fetched but never activated: release the scene so it does not stay in memory. Activation is also
            // blocked by the SceneLoadInfo of our teleport (IsReadyToActivate) while the coroutine still waits
            Step("release_scene", () => {
                var handle = load.OperationHandle;
                if (handle.IsValid() && handle.IsDone && handle.Status ==
                    UnityEngine.ResourceManagement.AsyncOperations.AsyncOperationStatus.Succeeded) {
                    UnityEngine.AddressableAssets.Addressables.UnloadSceneAsync(handle);
                }
            });
        }

        Step("clear_scene_load", () => SceneLoadField?.SetValue(gm, null));
        Step("clear_is_loading", () => IsLoadingField?.SetValue(gm, false));
        Step("clear_wait_manual", () => WaitManualField?.SetValue(gm, false));
        Step("clear_in_transition", () => InTransitionProperty?.GetSetMethod(true)?.Invoke(gm, [false]));
        Step("clear_waiting_ready", () => WaitingForSceneReadyProperty?.GetSetMethod(true)?.Invoke(null, [false]));
        Step("clear_garbage", () => global::GameManager.IsCollectingGarbage = false);
        Step("platform_load_state", () => Platform.Current.SetSceneLoadState(isInProgress: false));
        Step("time_scale", () => {
            // Not only at exactly 0: stacked freeze moments multiply to a tiny time scale
            Hooks.TimeControlGuard.ReleaseStalledClock(source);
        });
        Step("level_ready", () => gm.OnNextLevelReady());
        Step("game_state", () => gm.SetState(GameState.PLAYING));
        Step("camera", () => gm.cameraCtrl.StopFreeze(true));
        Step("fade_in", () => gm.FadeSceneIn());

        if (hc != null) {
            Step("hero_transition", () => hc.transitionState = HeroTransitionState.WAITING_TO_TRANSITION);
            Step("hero_finish_entering", () => hc.FinishedEnteringScene());
            Step("hero_gravity", () => hc.AffectedByGravity(true));
            Step("hero_damage", () => hc.SetDamageMode(DamageMode.FULL_DAMAGE));
            Step("hero_control", () => hc.RegainControl());
            Step("hero_idle", () => hc.SetState(ActorStates.idle));
            Step("hero_animation", () => hc.StartAnimationControl());
        }

        TestEventLog.Log(
            "transition_recovered",
            ("reason", reason),
            ("source", source),
            ("scene", activeScene),
            ("targetScene", load?.TargetSceneName),
            ("steps", steps),
            ("before", ToDictionary(before)),
            ("after", ToDictionary(Snapshot()))
        );
        return true;
    }

    /// <summary>
    /// Convert snapshot entries to a dictionary for logging.
    /// </summary>
    internal static Dictionary<string, object?> ToDictionary(List<(string, object?)> snapshot) {
        var dict = new Dictionary<string, object?>();
        foreach (var (key, value) in snapshot) {
            dict[key] = value;
        }

        return dict;
    }
}
