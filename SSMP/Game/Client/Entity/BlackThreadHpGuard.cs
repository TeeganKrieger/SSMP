// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Reflection;
using MonoMod.RuntimeDetour;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Entity;

/// <summary>
/// Keeps the game's black thread HP multiplier from being applied to HP that already came from the network.
/// <para>
/// In the black thread world (act 3) <c>BlackThreadState.SetupThreaded</c> multiplies the enemy's HP by 2 (or a custom
/// multiplier, e.g. 4) when the enemy starts. A scene client never starts its host objects, so when it becomes scene
/// host the host object starts only then, and the game multiplies the HP that was synced from the previous host (which
/// already contains the multiplier) again. Health managers registered here keep their HP across
/// <c>SetupThreaded</c>.
/// </para>
/// </summary>
internal static class BlackThreadHpGuard {
    /// <summary>
    /// Health managers whose HP is driven by the network, mapped to whether the protection should be removed after
    /// it was used once.
    /// </summary>
    private static readonly Dictionary<HealthManager, bool> Protected = new();

    /// <summary>
    /// The hook on <c>BlackThreadState.SetupThreaded</c>.
    /// </summary>
    private static Hook? _hook;

    /// <summary>
    /// Register the hook.
    /// </summary>
    public static void RegisterHooks() {
        if (_hook != null) {
            return;
        }

        var method = typeof(BlackThreadState).GetMethod(
            "SetupThreaded",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
        );
        if (method == null) {
            Logger.Warn("Could not find BlackThreadState.SetupThreaded, black thread HP is not guarded");
            return;
        }

        _hook = new Hook(method, OnSetupThreaded);
    }

    /// <summary>
    /// Deregister the hook and forget all protected health managers.
    /// </summary>
    public static void DeregisterHooks() {
        _hook?.Dispose();
        _hook = null;
        Protected.Clear();
    }

    /// <summary>
    /// Protect the HP of the given health manager from the black thread multiplier.
    /// </summary>
    /// <param name="healthManager">The health manager.</param>
    /// <param name="once">Whether the protection is removed after it prevented a multiplication once.</param>
    public static void Protect(HealthManager? healthManager, bool once) {
        if (healthManager == null) {
            return;
        }

        // A permanent protection is not downgraded to a single use
        if (Protected.TryGetValue(healthManager, out var existingOnce) && !existingOnce) {
            return;
        }

        Protected[healthManager] = once;
    }

    /// <summary>
    /// Remove the protection of the given health manager.
    /// </summary>
    /// <param name="healthManager">The health manager.</param>
    public static void Unprotect(HealthManager? healthManager) {
        if (healthManager != null) {
            Protected.Remove(healthManager);
        }
    }

    /// <summary>
    /// Hook for <c>BlackThreadState.SetupThreaded</c> that restores the HP of protected health managers.
    /// </summary>
    private static void OnSetupThreaded(Action<BlackThreadState, bool> orig, BlackThreadState self, bool isFirst) {
        var healthManager = self != null ? self.GetComponent<HealthManager>() : null;
        if (healthManager == null || !Protected.TryGetValue(healthManager, out var once)) {
            orig(self!, isFirst);
            return;
        }

        var hp = healthManager.hp;
        orig(self!, isFirst);

        if (healthManager.hp == hp) {
            return;
        }

        TestEventLog.Log(
            "black_thread_hp_kept",
            ("object", healthManager.gameObject.name),
            ("hp", hp),
            ("gameHp", healthManager.hp),
            ("isFirst", isFirst)
        );

        healthManager.hp = hp;

        if (once) {
            Protected.Remove(healthManager);
        }
    }
}
