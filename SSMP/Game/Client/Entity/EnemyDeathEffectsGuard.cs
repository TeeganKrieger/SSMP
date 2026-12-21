using System;
using System.Reflection;
using MonoMod.RuntimeDetour;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Entity;

/// <summary>
/// Makes the corpse emission of enemy death effects tolerant against errors. An exception inside
/// <c>EnemyDeathEffects.EmitCorpse</c> (for example a corpse set that was already destroyed) aborted the whole death of
/// the entity: no destroy or deactivate, and the exception surfaced in the hit that killed it. The death continues
/// without a corpse instead.
/// </summary>
internal static class EnemyDeathEffectsGuard {
    /// <summary>
    /// Signature of <c>EmitCorpse</c> as seen by the hook.
    /// </summary>
    private delegate GameObject? EmitCorpseOrig(
        EnemyDeathEffects self,
        float? attackDirection,
        float flingMultiplier,
        AttackTypes attackType,
        NailElements nailElement,
        GameObject? damageSource,
        Action<Transform>? onCorpseBegin,
        out bool didCallCorpseBegin
    );

    /// <summary>
    /// The hook on <c>EnemyDeathEffects.EmitCorpse</c>.
    /// </summary>
    private static Hook? _hook;

    /// <summary>
    /// Register the hook.
    /// </summary>
    public static void RegisterHooks() {
        if (_hook != null) {
            return;
        }

        var method = typeof(EnemyDeathEffects).GetMethod(
            "EmitCorpse",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
        );
        if (method == null) {
            Logger.Warn("Could not find EnemyDeathEffects.EmitCorpse, corpse emission is not guarded");
            return;
        }

        _hook = new Hook(method, OnEmitCorpse);
    }

    /// <summary>
    /// Deregister the hook.
    /// </summary>
    public static void DeregisterHooks() {
        _hook?.Dispose();
        _hook = null;
    }

    private static GameObject? OnEmitCorpse(
        EmitCorpseOrig orig,
        EnemyDeathEffects self,
        float? attackDirection,
        float flingMultiplier,
        AttackTypes attackType,
        NailElements nailElement,
        GameObject? damageSource,
        Action<Transform>? onCorpseBegin,
        out bool didCallCorpseBegin
    ) {
        try {
            return orig(
                self, attackDirection, flingMultiplier, attackType, nailElement, damageSource, onCorpseBegin,
                out didCallCorpseBegin
            );
        } catch (Exception e) {
            Logger.Error($"Exception while emitting the corpse of {(self != null ? self.name : "null")}, " +
                         $"continuing the death without corpse:\n{e}");
            didCallCorpseBegin = false;
            return null;
        }
    }
}
