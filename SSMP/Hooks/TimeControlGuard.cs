// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using MonoMod.RuntimeDetour;
using SSMP.Util;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Hooks;

/// <summary>
/// Protects against a native crash on quit caused by the game's <c>TimeManager.TimeControlInstance</c>.
/// <para>
/// Time controls are created by <c>GameManager.FreezeMoment</c> and <c>BattleScene.EndBattle</c> and released in the
/// <c>finally</c> block of those coroutines. A coroutine that is stopped (e.g. because its MonoBehaviour is destroyed
/// when the application quits) never runs its <c>finally</c> block, so the instance stays in the static list of
/// active time controls. At shutdown Mono finalizes all objects; the instance's finalizer calls <c>Release</c>, which
/// sets <c>Time.timeScale</c> from the finalizer thread and crashes the player.
/// </para>
/// <para>
/// This guard (1) releases all remaining time controls on the main thread when the application quits, and
/// (2) detours the finalizer so that it never calls into Unity from a thread other than the main thread.
/// </para>
/// </summary>
internal static class TimeControlGuard {
    /// <summary>
    /// The managed thread ID of the Unity main thread.
    /// </summary>
    private static int _mainThreadId = -1;

    /// <summary>
    /// Whether the application is quitting.
    /// </summary>
    private static volatile bool _quitting;

    /// <summary>
    /// The finalizer detour, kept so that it is not collected.
    /// </summary>
    // ReSharper disable once NotAccessedField.Local
    private static Hook? _finalizeHook;

    /// <summary>
    /// Record the main thread and install the finalizer detour. Must be called on the main thread.
    /// </summary>
    public static void Initialize() {
        _mainThreadId = Thread.CurrentThread.ManagedThreadId;

        try {
            var finalize = typeof(TimeManager.TimeControlInstance).GetMethod(
                "Finalize",
                BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly
            );
            if (finalize == null) {
                Logger.Warn("Could not find TimeManager.TimeControlInstance#Finalize, finalizer guard not installed");
                return;
            }

            _finalizeHook = new Hook(
                finalize,
                (Action<Action<TimeManager.TimeControlInstance>, TimeManager.TimeControlInstance>) OnFinalize
            );
        } catch (Exception e) {
            Logger.Error($"Could not hook TimeManager.TimeControlInstance#Finalize:\n{e}");
        }
    }

    /// <summary>
    /// Time scale below which the game does not progress anymore. The game's slow motion effects that last longer than
    /// a moment stay well above it.
    /// </summary>
    private const float StalledTimeScale = 0.01f;

    /// <summary>
    /// Real time in seconds the clock has to be stalled before the stall watch releases it. The longest freeze of the
    /// game (<see cref="global::GameManager.FreezeMoment(GlobalEnums.FreezeMomentTypes, Action)"/>) takes under 4 seconds.
    /// </summary>
    private const float StallSeconds = 8f;

    /// <summary>
    /// The most recent freeze moments and what started them, to find the source of a stalled clock.
    /// </summary>
    private static readonly Queue<string> RecentFreezes = new();

    /// <summary>
    /// The freeze moment detour, kept so that it is not collected.
    /// </summary>
    // ReSharper disable once NotAccessedField.Local
    private static Hook? _freezeMomentHook;

    /// <summary>
    /// Unscaled time since when the clock is stalled, or a negative value if it is not.
    /// </summary>
    private static float _stalledSince = -1f;

    /// <summary>
    /// Record the sources of freeze moments and check for a stalled clock every frame. Must be called once, after
    /// <see cref="MonoBehaviourUtil"/> was added.
    /// </summary>
    public static void InstallStallWatch() {
        try {
            var freezeMoment = typeof(global::GameManager).GetMethod(
                nameof(global::GameManager.FreezeMoment),
                BindingFlags.Instance | BindingFlags.Public,
                null,
                [typeof(GlobalEnums.FreezeMomentTypes), typeof(Action)],
                null
            );
            if (freezeMoment == null) {
                Logger.Warn("Could not find GameManager#FreezeMoment, sources of freeze moments are not recorded");
            } else {
                _freezeMomentHook = new Hook(
                    freezeMoment,
                    (Action<Action<global::GameManager, GlobalEnums.FreezeMomentTypes, Action>, global::GameManager,
                        GlobalEnums.FreezeMomentTypes, Action>) OnFreezeMoment
                );
            }
        } catch (Exception e) {
            Logger.Error($"Could not hook GameManager#FreezeMoment:\n{e}");
        }

        MonoBehaviourUtil.Instance.OnUpdateEvent += CheckStall;
    }

    private static void OnFreezeMoment(
        Action<global::GameManager, GlobalEnums.FreezeMomentTypes, Action> orig,
        global::GameManager self,
        GlobalEnums.FreezeMomentTypes type,
        Action onFinish
    ) {
        try {
            var fsm = HutongGames.PlayMaker.FsmExecutionStack.ExecutingFsm;
            var source = fsm == null ? "code" : $"{fsm.GameObjectName}/{fsm.Name}/{fsm.ActiveStateName}";
            RecentFreezes.Enqueue($"{UnityEngine.Time.unscaledTime:F2} {type} {source}");
            while (RecentFreezes.Count > 20) {
                RecentFreezes.Dequeue();
            }
        } catch (Exception) {
            // Diagnostics must never prevent the freeze
        }

        orig(self, type, onFinish);
    }

    private static void CheckStall() {
        // Outside multiplayer the game's clock is its own business
        if (!SessionState.IsActive || UnityEngine.Time.timeScale >= StalledTimeScale || !IsStalled()) {
            _stalledSince = -1f;
            return;
        }

        var now = UnityEngine.Time.unscaledTime;
        if (_stalledSince < 0f) {
            _stalledSince = now;
        } else if (now - _stalledSince >= StallSeconds) {
            _stalledSince = -1f;
            ReleaseStalledClock("watch");
        }
    }

    /// <summary>
    /// Whether the clock (nearly) stands still although the game is not paused.
    /// </summary>
    private static bool IsStalled() {
        var gm = global::GameManager.SilentInstance;
        return gm != null && !gm.IsGamePaused() && !TimeManager.IsCheatMenuOpen &&
               UnityEngine.Time.timeScale < StalledTimeScale;
    }

    /// <summary>
    /// Release all time controls and restore the time scale if the clock (nearly) stands still although the game is
    /// not paused. Scene transitions wait for a camera fade that uses the scaled time, so they never finish otherwise.
    /// </summary>
    /// <param name="source">Who asked for it, for the log.</param>
    /// <returns>Whether the clock was stalled.</returns>
    public static bool ReleaseStalledClock(string source) {
        if (!IsStalled()) {
            return false;
        }

        var before = UnityEngine.Time.timeScale;
        var controls = TimeManager._timeControlInstances.ToArray();
        // A freeze moment that is still running releases its control again later, which does nothing then
        foreach (var control in controls) {
            control.Release();
        }

        if (UnityEngine.Time.timeScale < StalledTimeScale) {
            TimeManager.Reset();
        }

        Logger.Warn($"Released {controls.Length} time control(s), the game clock was stalled at {before}");
        TestEventLog.Log(
            "time_stall_released",
            ("source", source),
            ("timeScaleBefore", before),
            ("timeScale", UnityEngine.Time.timeScale),
            ("controls", controls.Length),
            ("recentFreezes", RecentFreezes.ToList())
        );
        return true;
    }

    /// <summary>
    /// Release all time controls that are still active. Called on the main thread when the application quits, so
    /// that their finalizers have nothing left to do. Never throws.
    /// </summary>
    public static void ReleaseAllOnQuit() {
        _quitting = true;

        try {
            var instances = TimeManager._timeControlInstances;
            if (instances == null || instances.Count == 0) {
                return;
            }

            var leaked = instances.ToArray();
            Logger.Info($"Releasing {leaked.Length} unreleased time control(s) on quit");
            TestEventLog.Log(
                "time_control_leak",
                ("when", "quit"),
                ("count", leaked.Length),
                ("timeScale", UnityEngine.Time.timeScale)
            );

            foreach (var instance in leaked) {
                instance.Release();
            }
        } catch (Exception e) {
            Logger.Warn($"Could not release time controls on quit: {e.GetType().Name}: {e.Message}");
        }
    }

    /// <summary>
    /// Detour for the finalizer. On the main thread the original runs; on any other thread (the GC finalizer
    /// thread) the instance is only removed from the list, without touching Unity.
    /// </summary>
    private static void OnFinalize(
        Action<TimeManager.TimeControlInstance> orig,
        TimeManager.TimeControlInstance self
    ) {
        try {
            if (Thread.CurrentThread.ManagedThreadId == _mainThreadId) {
                orig(self);
                return;
            }

            var instances = TimeManager._timeControlInstances;
            if (instances == null || !instances.Contains(self)) {
                // Already released, the original finalizer would not do anything either
                return;
            }

            instances.Remove(self);

            if (!_quitting) {
                Logger.Debug($"Unreleased time control (scale {self.TimeScale}) finalized off the main thread");
                TestEventLog.Log(
                    "time_control_leak",
                    ("when", "finalizer"),
                    ("scale", self.TimeScale),
                    ("type", self.ControlType.ToString())
                );
            }
        } catch (Exception) {
            // A finalizer must never throw
        }
    }
}
