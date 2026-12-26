// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Linq;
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

    private static readonly BindingFlags Fields = BindingFlags.Instance | BindingFlags.NonPublic;

    /// <summary>
    /// The state of the death effects that decides which part of <c>EmitCorpse</c> runs, for the error log: the stack
    /// trace of a hooked method has no line numbers, so the null cannot be located without it.
    /// </summary>
    private static string Describe(EnemyDeathEffects? self) {
        if (self == null) {
            return "no death effects";
        }

        try {
            return $"recyclable={self.IsCorpseRecyclable}, corpsePrefab={(self.CorpsePrefab != null ? self.CorpsePrefab.name : "null")}, " +
                   $"preInstantiated={typeof(EnemyDeathEffects).GetField("preInstantiated", Fields)?.GetValue(self)}, " +
                   $"activeCorpseSet={(typeof(EnemyDeathEffects).GetField("activeCorpseSet", Fields)?.GetValue(self) != null)}, " +
                   $"healthManager={self.GetComponent<HealthManager>() != null}, sprite={self.GetComponent<tk2dSprite>() != null}, " +
                   $"tagDamageTaker={self.GetComponent<TagDamageTaker>() != null}, active={self.gameObject.activeInHierarchy}";
        } catch (Exception) {
            return "state unavailable";
        }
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
                         $"continuing the death without corpse ({Describe(self)}):\n{e}");
            didCallCorpseBegin = false;
            SSMP.Util.TestEventLog.Log(
                "corpse_emit_failed",
                [("object", self != null ? self.name : null), ("exception", e.GetType().Name), ("message", e.Message),
                 ..EnemyDeathEffectsAccess.Describe(self).Select(b => (b.Key, b.Value))]
            );
            return null;
        }
    }
}
