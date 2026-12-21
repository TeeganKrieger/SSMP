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
    /// How many corpse emissions are running (the game runs on the main thread, nesting is possible only through
    /// callbacks of the corpse itself).
    /// </summary>
    private static int _emitDepth;

    /// <summary>
    /// Whether a corpse is being emitted right now. A recyclable corpse is taken from the global object pool by
    /// <c>ObjectPool.Spawn</c>, which the entity system hooks. The entity registry matches by name part (<c>Contains</c>),
    /// so "Corpse Bone Crawler(Clone)" matches the Kilik entry: the scene client recycled the corpse at once as a
    /// "local summon" and the scene host registered it as a new entity. The pool spawn hook ignores spawns while this is
    /// set (through <see cref="EntitySpawner.IsSpawning"/>).
    /// </summary>
    public static bool IsEmittingCorpse => _emitDepth > 0;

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
        _emitDepth++;
        try {
            var corpse = orig(
                self, attackDirection, flingMultiplier, attackType, nailElement, damageSource, onCorpseBegin,
                out didCallCorpseBegin
            );
            if (self != null && self.IsCorpseRecyclable) {
                SSMP.Util.TestEventLog.Log(
                    "corpse_emitted",
                    ("object", self.name),
                    ("corpse", corpse != null ? corpse.name : null),
                    ("active", corpse != null && corpse.activeInHierarchy),
                    ("recyclable", true)
                );
            }

            return corpse;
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
        } finally {
            _emitDepth--;
        }
    }
}
