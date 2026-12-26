// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Work dated 2026-12-16 or earlier comes from the original project's entity-sync branch.
// Changes:
// 2026-08-01: remote attacks show enemy hit reactions but restore enemy HP and cannot kill
// 2026-12-21: remote attacks no longer freeze the game or report hits to the local hero; safe scene hook
// 2026-12-23: hit FSMs, listeners and hook FSMs that act on the local hero removed; screen effects stripped

using System;
using System.Collections.Generic;
using HutongGames.PlayMaker.Actions;
using SSMP.Internals;
using SSMP.Util;
using UnityEngine;
using UnityEngine.Events;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Animation;

/// <summary>
/// Abstract base class for animation effects that can deal damage to other players.
/// </summary>
internal abstract class DamageAnimationEffect : AnimationEffect {
    /// <summary>
    /// The object layer for attacks.
    /// </summary>
    protected const int AttackLayer = (int) GlobalEnums.PhysLayers.HERO_ATTACK;

    /// <summary>
    /// Whether this effect should deal damage.
    /// </summary>
    protected bool ShouldDoDamage;

    /// <summary>
    /// Stores HP values before remote visual-only enemy hits so the hit pipeline can run without allowing remote attack
    /// replicas to directly apply PvE damage.
    /// </summary>
    private static readonly Dictionary<int, int> RemoteVisualHitHpBefore = new();

    /// <summary>
    /// Cached delegate to store enemy HP before applying remote visual-only damage.
    /// </summary>
    private static readonly Action<HealthManager, HitInstance> WillDamageEnemyOptionsDelegate =
        StoreHpBeforeRemoteVisualHit;

    /// <summary>
    /// Cached delegate to restore enemy HP after applying remote visual-only damage.
    /// </summary>
    private static readonly Action<HealthManager> DamagedEnemyHealthManagerDelegate = RestoreHpAfterRemoteVisualHit;

    /// <summary>
    /// Initializes static fields of the <see cref="DamageAnimationEffect"/> class and registers scene transition hooks to prevent memory leaks.
    /// </summary>
    static DamageAnimationEffect() {
        SSMP.Util.SceneEvents.ActiveSceneChanged += (_, _) => RemoteVisualHitHpBefore.Clear();
    }

    /// <inheritdoc/>
    public abstract override void Play(GameObject playerObject, CrestType crestType, byte[]? effectInfo);

    /// <inheritdoc/>
    public abstract override byte[]? GetEffectInfo();

    /// <summary>
    /// Sets whether this animation effect should deal damage.
    /// </summary>
    /// <param name="shouldDoDamage">The new boolean value.</param>
    public void SetShouldDoDamage(bool shouldDoDamage) {
        ShouldDoDamage = shouldDoDamage;
    }

    /// <summary>
    /// Adds a <see cref="DamageHero"/> component to the given game object that deals the given damage when the player
    /// collides with it. Also adds a <see cref="EffectOwnerComponent"/> component that indicates the owner of this
    /// object.
    /// </summary>
    /// <param name="target">The target game object to attach the component to.</param>
    /// <param name="damage">The number of mask of damage it should deal.</param>
    /// <returns>The <see cref="DamageHero"/> component that was added to the game object</returns>
    protected static DamageHero AddDamageHeroComponent(GameObject target, int damage = 1) {
        var damageHero = target.AddComponentIfNotPresent<DamageHero>();
        damageHero.damageDealt = damage;
        damageHero.OnDamagedHero = new UnityEvent();

        var identifier = target.AddComponentIfNotPresent<EffectOwnerComponent>();
        identifier.Owner = target;

        return damageHero;
    }

    /// <summary>
    /// Removes a <see cref="DamageHero"/> component from the given game object.
    /// </summary>
    /// <param name="target">The target game object to detach the component from.</param>
    private static void RemoveDamageHeroComponent(GameObject target) {
        target.DestroyComponent<DamageHero>();
    }

    /// <summary>
    /// Adds or removes a <see cref="DamageHero"/> component from the given game object,
    /// depending on the PVP and team settings.
    /// </summary>
    /// <param name="target">The target game object to attach or remove the component from.</param>
    /// <param name="damage">The number of mask of damage it should deal.</param>
    /// <returns>The <see cref="DamageHero"/> component that was added if PVP was turned on</returns>
    protected DamageHero? SetDamageHeroState(GameObject target, int damage = 1) {
        return SetDamageHeroState(target, ServerSettings.IsPvpEnabled && ShouldDoDamage, damage);
    }

    /// <summary>
    /// Adds or removes a <see cref="DamageHero"/> component from the given game object,
    /// depending on the PVP and team settings.
    /// </summary>
    /// <param name="target">The target game object to attach or remove the component from.</param>
    /// <param name="damage">The number of mask of damage it should deal.</param>
    /// <param name="doDamage">If the damager should be enabled or not</param>
    /// <returns>The <see cref="DamageHero"/> component that was added if PVP was turned on</returns>
    public static DamageHero? SetDamageHeroState(GameObject target, bool doDamage, int damage = 1) {
        if (doDamage && damage > 0) {
            return AddDamageHeroComponent(target, damage);
        }

        RemoveDamageHeroComponent(target);
        return null;
    }

    /// <summary>
    /// Fixes a remote attack by marking it as remote and by letting its <see cref="DamageEnemies"/> components play
    /// visual enemy hit reactions without directly applying PvE damage or lethal enemy side effects.
    /// </summary>
    /// <param name="target">The object that may contain one or more <see cref="DamageEnemies"/> components.</param>
    protected internal static void FixRemoteAttack(GameObject target) {
        // Mark the attack as belonging to a remote player, so that GamePatcher can keep interactable objects from
        // knocking back the local player when a remote player hits them
        target.AddComponentIfNotPresent<RemoteAttackComponent>();

        var damageEnemiesComponents = target.GetComponentsInChildren<DamageEnemies>(true);

        foreach (var damageEnemies in damageEnemiesComponents) {
            damageEnemies.doesNotTink = true;
            damageEnemies.doesNotTinkThroughWalls = true;
            damageEnemies.doesNotParry = true;
            damageEnemies.silkGeneration = HitSilkGeneration.None;

            damageEnemies.nonLethal = true;
            damageEnemies.deathEndDamage = false;
            // A teammate's hit must not freeze the local game or report back to the local hero's FSMs
            damageEnemies.firstHitFreeze = GlobalEnums.FreezeMomentTypes.None;
            // Whatever a hit does outside of the copy belongs to the local player (e.g. the hero's FSMs)
            if (damageEnemies.dealtDamageFSM != null && IsOutside(damageEnemies.dealtDamageFSM, target)) {
                LogLocalReference(damageEnemies.dealtDamageFSM.FsmName);
                damageEnemies.dealtDamageFSM = null;
            }

            SwitchOffOutsideListeners(damageEnemies.DealtDamage, target);
            SwitchOffOutsideListeners(damageEnemies.Tinked, target);

            damageEnemies.deathEventTarget = null;
            damageEnemies.deathEvent = string.Empty;

            damageEnemies.WillDamageEnemyOptions -= WillDamageEnemyOptionsDelegate;
            damageEnemies.WillDamageEnemyOptions += WillDamageEnemyOptionsDelegate;

            damageEnemies.DamagedEnemyHealthManager -= DamagedEnemyHealthManagerDelegate;
            damageEnemies.DamagedEnemyHealthManager += DamagedEnemyHealthManagerDelegate;
        }

        RemoveHookFsms(target, false);
        OwnScreen.Strip(target);
    }

    private static bool IsOutside(Object reference, GameObject copy) {
        var transform = reference switch {
            Component component => component.transform,
            GameObject gameObject => gameObject.transform,
            _ => null
        };
        return transform != null && !transform.IsChildOf(copy.transform);
    }

    private static void SwitchOffOutsideListeners(UnityEvent? unityEvent, GameObject copy) {
        if (unityEvent == null) return;

        for (var i = 0; i < unityEvent.GetPersistentEventCount(); i++) {
            var listener = unityEvent.GetPersistentTarget(i);
            if (listener == null || !IsOutside(listener, copy)) continue;

            LogLocalReference($"{listener.name}.{unityEvent.GetPersistentMethodName(i)}");
            unityEvent.SetPersistentListenerState(i, UnityEventCallState.Off);
        }
    }

    /// <summary>
    /// Remove the FSMs of a copied attack that would move the local hero: those of the Seafarer crests' hook, which
    /// on a hit plays "Slash Hook" on the own hero and pulls it after the enemy.
    /// </summary>
    /// <param name="target">The copy of the attack.</param>
    /// <param name="all">Whether to remove all FSMs, for an attack of a crest that is known to have the hook.</param>
    protected internal static void RemoveHookFsms(GameObject target, bool all) {
        foreach (var fsm in target.GetComponentsInChildren<PlayMakerFSM>(true)) {
            if (!all && !HasHookAction(fsm)) continue;

            LogLocalReference("FSM " + fsm.FsmName + " of " + fsm.gameObject.name);
            Object.DestroyImmediate(fsm);
        }
    }

    private static bool HasHookAction(PlayMakerFSM fsm) {
        try {
            foreach (var state in fsm.FsmStates) {
                foreach (var action in state.Actions) {
                    if (action is SeafarerHookFollow or CheckSeafarerHookCondition) return true;
                }
            }
        } catch (Exception e) {
            Logger.Warn($"Could not check the FSM of an attack copy: {e.Message}");
        }

        return false;
    }

    private static readonly HashSet<string> LoggedReferences = [];

    private static void LogLocalReference(string what) {
        if (LoggedReferences.Add(what)) {
            TestEventLog.Log("remote_attack_local_ref", ("removed", what));
        }
    }

    /// <summary>
    /// Stores the enemy HP before a remote visual-only hit applies damage.
    /// </summary>
    /// <param name="healthManager">The health manager that is about to be damaged.</param>
    /// <param name="hitInstance">The hit instance that is about to be applied.</param>
    private static void StoreHpBeforeRemoteVisualHit(HealthManager healthManager, HitInstance hitInstance) {
        RemoteVisualHitHpBefore[healthManager.GetInstanceID()] = healthManager.hp;
    }

    /// <summary>
    /// Restores enemy HP after a remote visual-only hit so visual reactions can play without applying PvE damage.
    /// </summary>
    /// <param name="healthManager">The health manager that was damaged by the remote visual-only hit.</param>
    private static void RestoreHpAfterRemoteVisualHit(HealthManager healthManager) {
        var instanceId = healthManager.GetInstanceID();
        if (!RemoteVisualHitHpBefore.Remove(instanceId, out var hpBeforeHit)) {
            return;
        }

        healthManager.hp = hpBeforeHit;
    }
}
