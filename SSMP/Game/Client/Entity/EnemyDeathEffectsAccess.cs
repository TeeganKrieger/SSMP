// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Entity;

/// <summary>
/// Reflection access to the private corpse bookkeeping of <see cref="EnemyDeathEffects"/> and to the owner of
/// <see cref="TagDamageTaker"/>, for the client copies of entities. A client copy is an <c>Instantiate</c> clone of the
/// host object, so everything the game keeps in non-serialized fields (corpse sets, <c>didFire</c>, the owner of a
/// tag damage taker) is not carried over from the host object and has to be checked on the copy itself.
/// </summary>
internal static class EnemyDeathEffectsAccess {
    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    private static readonly FieldInfo? JournalRecord =
        typeof(EnemyDeathEffects).GetField("journalRecord", Flags);
    private static readonly FieldInfo? DidFire = typeof(EnemyDeathEffects).GetField("didFire", Flags);
    private static readonly FieldInfo? PreInstantiated = typeof(EnemyDeathEffects).GetField("preInstantiated", Flags);
    private static readonly FieldInfo? ActiveSet = typeof(EnemyDeathEffects).GetField("activeCorpseSet", Flags);
    private static readonly FieldInfo? DefaultSet = typeof(EnemyDeathEffects).GetField("defaultSet", Flags);
    private static readonly FieldInfo? CorpseSets = typeof(EnemyDeathEffects).GetField("corpseSets", Flags);
    private static readonly MethodInfo? EmitCorpse = typeof(EnemyDeathEffects).GetMethod("EmitCorpse", Flags);

    private static readonly FieldInfo? TakerOwner = typeof(TagDamageTaker).GetField("owner", Flags);
    private static readonly FieldInfo? HealthManagerTaker = typeof(HealthManager).GetField("tagDamageTaker", Flags);

    /// <summary>The journal entry that a death of this enemy is entered under, null if it has none.</summary>
    public static EnemyJournalRecord? JournalRecordOf(EnemyDeathEffects effects) =>
        JournalRecord?.GetValue(effects) as EnemyJournalRecord;

    /// <summary>
    /// Whether <c>ReceiveDeathEvent</c> already ran on the death effects.
    /// </summary>
    public static bool HasFired(EnemyDeathEffects effects) => DidFire?.GetValue(effects) is true;

    /// <summary>
    /// Allow <c>ReceiveDeathEvent</c> to run again (it returns at once when <c>didFire</c> is set).
    /// </summary>
    public static void ClearFired(EnemyDeathEffects effects) => DidFire?.SetValue(effects, false);

    /// <summary>
    /// The first corpse object of the active corpse set, null when there is no set.
    /// </summary>
    private static GameObject?[]? SetCorpses(EnemyDeathEffects effects) {
        var set = ActiveSet?.GetValue(effects);
        return set?.GetType().GetField("instantiatedCorpses", Flags)?.GetValue(set) as GameObject?[];
    }

    /// <summary>
    /// Whether the active corpse set exists and its first corpse was not destroyed.
    /// </summary>
    public static bool HasUsableSet(EnemyDeathEffects effects) {
        var corpses = SetCorpses(effects);
        return corpses is { Length: > 0 } && corpses[0] != null;
    }

    /// <summary>
    /// Make sure a corpse set that can be emitted exists. A set that is missing although the death effects claim to be
    /// pre-instantiated (or whose corpse object was destroyed) is rebuilt. Does nothing for recyclable corpses (they are
    /// spawned from the pool), for <c>doNotSpawnCorpse</c> or without a corpse prefab.
    /// </summary>
    /// <returns>Whether the set was rebuilt.</returns>
    public static bool EnsureUsableSet(EnemyDeathEffects effects) {
        if (effects.IsCorpseRecyclable || effects.doNotSpawnCorpse || effects.CorpsePrefab == null) {
            return false;
        }

        if (HasUsableSet(effects)) {
            return false;
        }

        PreInstantiated?.SetValue(effects, false);
        ActiveSet?.SetValue(effects, null);
        DefaultSet?.SetValue(effects, null);
        (CorpseSets?.GetValue(effects) as IDictionary)?.Clear();
        effects.PreInstantiate();
        return true;
    }

    /// <summary>
    /// The corpse prefab with the given name that an FSM of the object (or of its children) hands to its death effects
    /// (<c>SetPropertyV2</c> of <c>CorpsePrefab</c>, <c>SetCorpsePrefab</c>, <c>SetCorpsePrefabV2</c>), for a client copy
    /// whose FSMs never ran the state that sets it (Furm: state 'Normal' sets the normal corpse, 'Silver' the shiny one).
    /// </summary>
    public static GameObject? FindCorpsePrefab(GameObject root, string name) {
        if (root == null) {
            return null;
        }

        foreach (var fsm in root.GetComponentsInChildren<PlayMakerFSM>(true)) {
            var states = fsm != null && fsm.Fsm != null ? fsm.Fsm.States : null;
            if (states == null) {
                continue;
            }

            foreach (var state in states) {
                if (state?.Actions == null) {
                    continue;
                }

                foreach (var action in state.Actions) {
                    var prefab = action switch {
                        SetPropertyV2 { TargetProperty: { PropertyName: "CorpsePrefab" } property } =>
                            property.GameObjectParameter?.Value,
                        SetCorpsePrefab setPrefab => setPrefab.corpsePrefab?.Value,
                        SetCorpsePrefabV2 setPrefabV2 => setPrefabV2.CorpsePrefab?.Value,
                        _ => null
                    };
                    if (prefab != null && prefab.name == name) {
                        return prefab;
                    }
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Make the effects of a client copy emit the corpse variant with the given prefab name: find the prefab in the
    /// FSMs of the copy (or of the host object, a clone of the same prefab), set it and make sure the corpse set exists.
    /// </summary>
    /// <returns>Whether the effects have a corpse prefab with that name now.</returns>
    public static bool PrepareVariant(EnemyDeathEffects effects, GameObject? hostObject, string? name) {
        if (effects.doNotSpawnCorpse) {
            return false;
        }

        if (!string.IsNullOrEmpty(name) && (effects.CorpsePrefab == null || effects.CorpsePrefab.name != name)) {
            var prefab = FindCorpsePrefab(effects.gameObject, name!) ??
                         (hostObject != null ? FindCorpsePrefab(hostObject, name!) : null);
            if (prefab != null) {
                effects.CorpsePrefab = prefab;
            }
        }

        if (effects.CorpsePrefab == null) {
            return false;
        }

        try {
            effects.PreInstantiate();
        } catch (Exception e) {
            Logger.Error($"Exception while pre-instantiating the corpse of {effects.name}:\n{e}");
        }

        EnsureUsableSet(effects);
        return string.IsNullOrEmpty(name) || effects.CorpsePrefab.name == name;
    }

    /// <summary>
    /// Run only the corpse emission of the death effects (no journal entry, no destroy), for a death whose own
    /// emission produced no corpse.
    /// </summary>
    public static GameObject? TryEmitCorpse(EnemyDeathEffects effects, float? attackDirection, AttackTypes attackType) {
        if (EmitCorpse == null) {
            return null;
        }

        try {
            var args = new object?[] { attackDirection, 1f, attackType, NailElements.None, null, null, false };
            return EmitCorpse.Invoke(effects, args) as GameObject;
        } catch (Exception e) {
            Logger.Error($"Exception in fallback corpse emission of {effects.name}:\n{(e.InnerException ?? e)}");
            return null;
        }
    }

    /// <summary>
    /// The state that decides whether <c>EmitCorpse</c> produces a corpse, for the test events.
    /// </summary>
    public static (string Key, object? Value)[] Describe(EnemyDeathEffects? effects) {
        if (effects == null) {
            return [("effects", "none")];
        }

        var corpses = SetCorpses(effects);
        return [
            ("didFire", HasFired(effects)),
            ("preInstantiated", PreInstantiated?.GetValue(effects)),
            ("recyclable", effects.IsCorpseRecyclable),
            ("doNotSpawnCorpse", effects.doNotSpawnCorpse),
            ("prefab", effects.CorpsePrefab != null ? effects.CorpsePrefab.name : null),
            ("hasSet", ActiveSet?.GetValue(effects) != null),
            ("setCorpses", corpses?.Length),
            ("setCorpseAlive", corpses is { Length: > 0 } && corpses[0] != null),
            ("corpseChildren", effects.transform.Cast<Transform>()
                .Count(t => t.name.StartsWith("Corpse", StringComparison.OrdinalIgnoreCase))),
            ("active", effects.gameObject.activeInHierarchy)
        ];
    }

    /// <summary>
    /// A client copy carries a copy of the <see cref="TagDamageTaker"/> that the host object added in its Awake. The
    /// copy has no owner (private, not serialized), so a <c>TagDamager</c> (Dustpilo and other tag tools) that finds it
    /// first with <c>GetComponent</c> throws in <c>DamageTag.OnBegin</c>. Remove the copies once the health manager of
    /// the client object has made its own taker, give them the health manager as owner before that.
    /// </summary>
    /// <returns>Whether the client object has a single taker owned by its own health manager now.</returns>
    public static bool FixTagDamageTakers(GameObject client, HealthManager healthManager) {
        if (TakerOwner == null || HealthManagerTaker == null || client == null || healthManager == null) {
            return true;
        }

        var own = HealthManagerTaker.GetValue(healthManager) as TagDamageTaker;
        var takers = client.GetComponents<TagDamageTaker>();
        var changed = 0;
        foreach (var taker in takers) {
            if (taker == null || taker == own) {
                continue;
            }

            if (own != null) {
                UnityEngine.Object.Destroy(taker);
            } else if (TakerOwner.GetValue(taker) == null) {
                TakerOwner.SetValue(taker, healthManager);
            } else {
                continue;
            }

            changed++;
        }

        if (changed > 0) {
            TestEventLog.Log(
                "tag_damage_taker_fixed",
                ("object", client.name), ("takers", takers.Length), ("changed", changed), ("ownTaker", own != null)
            );
        }

        return own != null;
    }
}
