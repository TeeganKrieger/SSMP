using System;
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
