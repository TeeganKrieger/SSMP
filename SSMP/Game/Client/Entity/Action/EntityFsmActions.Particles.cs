// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;

// ReSharper disable UnusedMember.Local
// ReSharper disable UnusedParameter.Local
#pragma warning disable CS0618
#pragma warning disable CS8600
#pragma warning disable CS8602
#pragma warning disable CS8618

namespace SSMP.Game.Client.Entity.Action;

/// <summary>
/// Replay of the particle actions that were not handled before. Effects that last while the state is active are
/// tracked by <see cref="EffectReplay"/> and ended when the host leaves the state, the object dies or is
/// deactivated, on a scene change and when this client becomes the scene host. A client entity copy runs no FSM of
/// its own, so these particles only exist on a client when they are replayed. StopParticleEmitterOnExit has no
/// OnEnter, it is sent from its OnExit (see EntityFsmActions.Timed.cs).
/// </summary>
internal static partial class EntityFsmActions {
    /// <summary>
    /// Get the target object of a particle action or null.
    /// </summary>
    private static GameObject ParticleTarget(FsmStateAction action, FsmOwnerDefault target) {
        return target == null ? null : action.Fsm.GetOwnerDefaultTarget(target);
    }

    /// <summary>
    /// Get the particle system of an action's target, or false (with a test event) if there is nothing to replay.
    /// Without data the copy is being initialized: the action is executed and not reported.
    /// </summary>
    private static bool TryGetParticleSystem(
        EntityNetworkData data,
        FsmStateAction action,
        FsmOwnerDefault target,
        out ParticleSystem system
    ) {
        system = null;
        if (action.Fsm == null || data != null && !EffectReplay.ShouldReplay(data, action)) {
            return false;
        }

        var go = ParticleTarget(action, target);
        system = go == null ? null : go.GetComponent<ParticleSystem>();
        if (system != null) {
            return true;
        }

        if (data != null) {
            EffectReplay.LogReplayed(action, "skipped_no_target", go == null ? null : go.name);
        }

        return false;
    }

    /// <summary>
    /// Test event for a replayed particle action. An inactive target shows nothing, so it is named.
    /// </summary>
    private static void LogParticle(EntityNetworkData data, FsmStateAction action, GameObject go) {
        if (data != null) {
            EffectReplay.LogReplayed(action, "replayed", go.activeInHierarchy ? go.name : go.name + " inactive");
        }
    }

    /// <summary>
    /// Repeat a particle setting every frame until the state is left or the object is gone.
    /// </summary>
    private static void TrackParticleSetting(FsmStateAction action, ParticleSystem system, System.Action set) {
        var tracked = TrackEffect(action, true, 0f, reason => { });

        IEnumerator Poll() {
            while (system != null) {
                yield return null;
                if (system != null) {
                    set();
                }
            }
        }

        EffectReplay.StartRoutine(tracked, Poll());
    }

    /// <summary>
    /// Call the given function for the particle system on each direct child of the object.
    /// </summary>
    private static void ForChildSystems(GameObject go, System.Action<ParticleSystem> act) {
        foreach (Transform child in go.transform) {
            var system = child.GetComponent<ParticleSystem>();
            if (system != null) {
                act(system);
            }
        }
    }

    /// <summary>
    /// Track a particle effect that ends with the state. No time limit: a particle that stays is only cosmetic.
    /// </summary>
    private static void TrackParticles(FsmStateAction action, System.Action stop) {
        TrackEffect(action, true, 0f, reason => {
            // The same action again: what it started just now must not be ended
            if (reason != "restarted") {
                stop();
            }
        });
    }

    #region PlayParticleEmitterChildren

    private static bool GetNetworkDataFromAction(EntityNetworkData data, PlayParticleEmitterChildren action) {
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, PlayParticleEmitterChildren action) {
        if (!EffectReplay.ShouldReplay(data, action)) {
            return;
        }

        var go = ParticleTarget(action, action.gameObject);
        if (go == null) {
            EffectReplay.LogReplayed(action, "skipped_no_target");
            return;
        }

        ForChildSystems(go, system => {
            system.Play();
            if (action.resetTimeIfPlaying) {
                system.time = 0f;
            }
        });

        if (action.stopOnStateExit) {
            TrackParticles(action, () => {
                if (go != null) {
                    ForChildSystems(go, system => system.Stop());
                }
            });
        }

        LogParticle(data, action, go);
    }

    #endregion

    #region PlayParticleEmitterChildrenConditional

    private static bool GetNetworkDataFromAction(EntityNetworkData data, PlayParticleEmitterChildrenConditional action) {
        data.Packet.Write(BoolValue(action.isActive));
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, PlayParticleEmitterChildrenConditional action) {
        if (!EffectReplay.ShouldReplay(data, action)) {
            return;
        }

        TakeCondition(data, action.isActive);

        var go = ParticleTarget(action, action.gameObject);
        if (go == null) {
            EffectReplay.LogReplayed(action, "skipped_no_target");
            return;
        }

        var emitting = false;

        void DoEmit() {
            if (go == null) {
                return;
            }

            var active = BoolValue(action.isActive);
            if (!emitting && active) {
                ForChildSystems(go, system => {
                    system.Play();
                    if (action.resetTimeIfPlaying) {
                        system.time = 0f;
                    }
                });
                emitting = true;
            } else if (emitting && !active) {
                ForChildSystems(go, system => system.Stop());
                emitting = false;
            }
        }

        DoEmit();

        if (action.checkEveryFrame || action.stopOnStateExit) {
            var tracked = TrackEffect(action, true, 0f, reason => {
                if (action.stopOnStateExit && go != null && reason != "restarted") {
                    ForChildSystems(go, system => system.Stop());
                }
            });

            if (action.checkEveryFrame) {
                IEnumerator Poll() {
                    while (true) {
                        yield return null;
                        DoEmit();
                    }
                }

                EffectReplay.StartRoutine(tracked, Poll());
            }
        }

        LogParticle(data, action, go);
    }

    #endregion

    /// <summary>
    /// Take over the scene host's answer to the condition of an effect. The variable of the copy (the second phase of a
    /// boss) may never have been set.
    /// </summary>
    private static void TakeCondition(EntityNetworkData data, FsmBool condition) {
        var value = data.Packet.ReadBool();
        if (condition != null) condition.Value = value;
    }

    #region PlayParticleEmitterBool

    private static bool GetNetworkDataFromAction(EntityNetworkData data, PlayParticleEmitterBool action) {
        data.Packet.Write(BoolValue(action.CheckBool));
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, PlayParticleEmitterBool action) {
        if (!EffectReplay.ShouldReplay(data, action)) {
            return;
        }

        TakeCondition(data, action.CheckBool);

        var go = ParticleTarget(action, action.gameObject);
        var system = go == null ? null : go.GetComponent<ParticleSystem>();
        if (system == null || !BoolValue(action.CheckBool)) {
            EffectReplay.LogReplayed(action, "skipped_condition");
            return;
        }

        var emit = action.emit == null ? 0 : action.emit.Value;
        if (emit <= 0) {
            if (action.resetIfPlaying && system.isPlaying) {
                system.Stop();
            }

            system.Play();
        } else {
            system.Emit(emit);
        }

        LogParticle(data, action, go);
    }

    #endregion

    #region PlayParticleEmitterConditional

    private static bool GetNetworkDataFromAction(EntityNetworkData data, PlayParticleEmitterConditional action) {
        data.Packet.Write(BoolValue(action.conditionalBool));
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, PlayParticleEmitterConditional action) {
        if (!EffectReplay.ShouldReplay(data, action)) {
            return;
        }

        TakeCondition(data, action.conditionalBool);

        var go = ParticleTarget(action, action.gameObject);
        var system = go == null ? null : go.GetComponent<ParticleSystem>();
        if (system == null) {
            EffectReplay.LogReplayed(action, "skipped_no_target");
            return;
        }

        var tracked = TrackEffect(action, true, 0f, reason => {
            if (action.stopOnExit && system != null && reason != "restarted") {
                system.Stop();
            }
        });

        IEnumerator Poll() {
            while (system != null) {
                var playing = system.isPlaying;
                var wanted = BoolValue(action.conditionalBool);
                if (!playing && wanted) {
                    system.Play();
                } else if (playing && !wanted) {
                    system.Stop();
                }

                yield return null;
            }
        }

        EffectReplay.StartRoutine(tracked, Poll());
        LogParticle(data, action, go);
    }

    #endregion

    #region PlayParticleEmitterInStateV2

    private static bool GetNetworkDataFromAction(EntityNetworkData data, PlayParticleEmitterInStateV2 action) {
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, PlayParticleEmitterInStateV2 action) {
        if (!EffectReplay.ShouldReplay(data, action)) {
            return;
        }

        var go = ParticleTarget(action, action.gameObject);
        var system = go == null ? null : go.GetComponent<ParticleSystem>();
        if (system == null) {
            EffectReplay.LogReplayed(action, "skipped_no_target");
            return;
        }

        system.Play();
        TrackParticles(action, () => {
            if (system != null && system.isPlaying) {
                var behaviour = action.stopAction == null || action.stopAction.IsNone
                    ? ParticleSystemStopBehavior.StopEmitting
                    : (ParticleSystemStopBehavior) action.stopAction.Value;
                system.Stop(BoolValue(action.withChildren), behaviour);
            }
        });
        LogParticle(data, action, go);
    }

    #endregion

    #region ParticleSystemPlay

    private static bool GetNetworkDataFromAction(EntityNetworkData data, ParticleSystemPlay action) {
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, ParticleSystemPlay action) {
        if (!EffectReplay.ShouldReplay(data, action)) {
            return;
        }

        var go = ParticleTarget(action, action.gameObject);
        var system = go == null ? null : go.GetComponent<ParticleSystem>();
        if (system == null) {
            EffectReplay.LogReplayed(action, "skipped_no_target");
            return;
        }

        // destroyOnFinish is not replayed: the client copy of an entity is never destroyed by a particle
        var withChildren = BoolValue(action.withChildren);
        system.Play(withChildren);

        if (BoolValue(action.stopOnExit)) {
            TrackParticles(action, () => {
                if (system != null) {
                    system.Stop(withChildren);
                }
            });
        }

        LogParticle(data, action, go);
    }

    #endregion

    #region PlayParticleEffectsInState

    private static bool GetNetworkDataFromAction(EntityNetworkData data, PlayParticleEffectsInState action) {
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, PlayParticleEffectsInState action) {
        if (!EffectReplay.ShouldReplay(data, action)) {
            return;
        }

        var go = ParticleTarget(action, action.Target);
        var effects = go == null ? null : go.GetComponent<PlayParticleEffects>();
        if (effects == null) {
            EffectReplay.LogReplayed(action, "skipped_no_target");
            return;
        }

        var delay = FloatValue(action.StartDelay);
        var tracked = TrackEffect(action, true, 0f, reason => {
            if (effects != null) {
                effects.StopParticleSystems();
            }
        });

        IEnumerator Run() {
            if (delay > 0f) {
                yield return new WaitForSeconds(delay);
            }

            if (effects != null) {
                effects.PlayParticleSystems();
            }
        }

        EffectReplay.StartRoutine(tracked, Run());
        LogParticle(data, action, go);
    }

    #endregion

    #region PlayParticleSystemPool

    private static bool GetNetworkDataFromAction(EntityNetworkData data, PlayParticleSystemPool action) {
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, PlayParticleSystemPool action) {
        if (!EffectReplay.ShouldReplay(data, action)) {
            return;
        }

        var go = ParticleTarget(action, action.Target);
        var pool = go == null ? null : go.GetComponent<ParticleSystemPool>();
        if (pool == null) {
            EffectReplay.LogReplayed(action, "skipped_no_target");
            return;
        }

        pool.PlayParticles();
        LogParticle(data, action, go);
    }

    #endregion

    #region StopParticleSystemPool

    private static bool GetNetworkDataFromAction(EntityNetworkData data, StopParticleSystemPool action) {
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, StopParticleSystemPool action) {
        if (!EffectReplay.ShouldReplay(data, action)) {
            return;
        }

        var go = ParticleTarget(action, action.Target);
        var pool = go == null ? null : go.GetComponent<ParticleSystemPool>();
        if (pool == null) {
            EffectReplay.LogReplayed(action, "skipped_no_target");
            return;
        }

        pool.StopParticles();
        LogParticle(data, action, go);
    }

    #endregion

    #region StopParticleEmittersInChildren

    private static bool GetNetworkDataFromAction(EntityNetworkData data, StopParticleEmittersInChildren action) {
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, StopParticleEmittersInChildren action) {
        if (!EffectReplay.ShouldReplay(data, action)) {
            return;
        }

        var go = ParticleTarget(action, action.gameObject);
        if (go == null) {
            EffectReplay.LogReplayed(action, "skipped_no_target");
            return;
        }

        foreach (var system in go.GetComponentsInChildren<ParticleSystem>()) {
            if (system.isPlaying) {
                system.Stop();
            }
        }

        LogParticle(data, action, go);
    }

    #endregion

    #region StopParticleEmittersInChildrenV2

    private static bool GetNetworkDataFromAction(EntityNetworkData data, StopParticleEmittersInChildrenV2 action) {
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, StopParticleEmittersInChildrenV2 action) {
        if (!EffectReplay.ShouldReplay(data, action)) {
            return;
        }

        var go = ParticleTarget(action, action.Target);
        if (go == null) {
            EffectReplay.LogReplayed(action, "skipped_no_target");
            return;
        }

        foreach (var system in go.GetComponentsInChildren<ParticleSystem>()) {
            if (system.isPlaying) {
                system.Stop(true, action.StopBehaviour);
            }
        }

        LogParticle(data, action, go);
    }

    #endregion

    #region StopPlayParticleEffectsInChildren

    private static bool GetNetworkDataFromAction(EntityNetworkData data, StopPlayParticleEffectsInChildren action) {
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, StopPlayParticleEffectsInChildren action) {
        if (!EffectReplay.ShouldReplay(data, action)) {
            return;
        }

        var go = ParticleTarget(action, action.Target);
        if (go == null) {
            EffectReplay.LogReplayed(action, "skipped_no_target");
            return;
        }

        foreach (var effects in go.GetComponentsInChildren<PlayParticleEffects>()) {
            effects.StopParticleSystems();
        }

        LogParticle(data, action, go);
    }

    #endregion

    #region SetParticleEmissionChildren

    private static bool GetNetworkDataFromAction(EntityNetworkData data, SetParticleEmissionChildren action) {
        data.Packet.Write(BoolValue(action.SetEmission));
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, SetParticleEmissionChildren action) {
        if (!EffectReplay.ShouldReplay(data, action)) {
            return;
        }

        TakeCondition(data, action.SetEmission);

        var go = ParticleTarget(action, action.Target);
        if (go == null) {
            EffectReplay.LogReplayed(action, "skipped_no_target");
            return;
        }

        var systems = go.GetComponentsInChildren<ParticleSystem>(true);

        void Set(bool enabled) {
            foreach (var system in systems) {
                if (system != null) {
                    var emission = system.emission;
                    emission.enabled = enabled;
                }
            }
        }

        Set(BoolValue(action.SetEmission));

        if (action.EveryFrame || action.stopOnExit) {
            var tracked = TrackEffect(action, true, 0f, reason => {
                if (action.stopOnExit && reason != "restarted") {
                    Set(false);
                }
            });

            if (action.EveryFrame) {
                IEnumerator Poll() {
                    while (true) {
                        yield return null;
                        Set(BoolValue(action.SetEmission));
                    }
                }

                EffectReplay.StartRoutine(tracked, Poll());
            }
        }

        LogParticle(data, action, go);
    }

    #endregion

    #region SetParticleEmissionTemp

    private static bool GetNetworkDataFromAction(EntityNetworkData data, SetParticleEmissionTemp action) {
        data.Packet.Write(BoolValue(action.emission));
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, SetParticleEmissionTemp action) {
        if (!EffectReplay.ShouldReplay(data, action)) {
            return;
        }

        TakeCondition(data, action.emission);

        var go = ParticleTarget(action, action.gameObject);
        var system = go == null ? null : go.GetComponent<ParticleSystem>();
        if (system == null) {
            EffectReplay.LogReplayed(action, "skipped_no_target");
            return;
        }

        var value = BoolValue(action.emission);
        var time = FloatValue(action.time);

        void Set(bool enabled) {
            if (system != null) {
                var emission = system.emission;
                emission.enabled = enabled;
            }
        }

        Set(value);

        var tracked = TrackEffect(action, true, 0f, reason => {
            if (reason != "done") {
                Set(!value);
            }
        });

        IEnumerator Run() {
            yield return new WaitForSeconds(time);
            Set(!value);
            tracked.End("done");
        }

        EffectReplay.StartRoutine(tracked, Run());
        LogParticle(data, action, go);
    }

    #endregion

    #region SetParticleColour

    private static bool GetNetworkDataFromAction(EntityNetworkData data, SetParticleColour action) {
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, SetParticleColour action) {
        if (!EffectReplay.ShouldReplay(data, action)) {
            return;
        }

        var go = ParticleTarget(action, action.gameObject);
        var system = go == null ? null : go.GetComponent<ParticleSystem>();
        if (system == null || action.colour == null) {
            return;
        }

        var main = system.main;
        main.startColor = action.colour.Value;
        LogParticle(data, action, go);
    }

    #endregion

    #region SetParticleForceOverTime

    private static bool GetNetworkDataFromAction(EntityNetworkData data, SetParticleForceOverTime action) {
        data.Packet.Write(BoolValue(action.enabled));
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, SetParticleForceOverTime action) {
        if (!EffectReplay.ShouldReplay(data, action)) {
            return;
        }

        TakeCondition(data, action.enabled);

        var go = ParticleTarget(action, action.gameObject);
        var system = go == null ? null : go.GetComponent<ParticleSystem>();
        if (system == null) {
            return;
        }

        var value = BoolValue(action.enabled);
        var force = system.forceOverLifetime;
        force.enabled = value;

        if (action.resetOnExit) {
            TrackParticles(action, () => {
                if (system != null) {
                    var f = system.forceOverLifetime;
                    f.enabled = !value;
                }
            });
        }

        LogParticle(data, action, go);
    }

    #endregion

    #region SetParticleMaterial

    private static bool GetNetworkDataFromAction(EntityNetworkData data, SetParticleMaterial action) {
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, SetParticleMaterial action) {
        if (!EffectReplay.ShouldReplay(data, action)) {
            return;
        }

        var go = ParticleTarget(action, action.gameObject);
        var particleRenderer = go == null ? null : go.GetComponent<ParticleSystemRenderer>();
        if (particleRenderer == null || action.material == null) {
            return;
        }

        particleRenderer.material = action.material.Value;
        LogParticle(data, action, go);
    }

    #endregion

    #region SetParticleEmitterUVFlip

    private static bool GetNetworkDataFromAction(EntityNetworkData data, SetParticleEmitterUVFlip action) {
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, SetParticleEmitterUVFlip action) {
        if (!EffectReplay.ShouldReplay(data, action)) {
            return;
        }

        var go = ParticleTarget(action, action.gameObject);
        var system = go == null ? null : go.GetComponent<ParticleSystem>();
        if (system == null) {
            return;
        }

        var sheet = system.textureSheetAnimation;
        if (action.flipU != null && !action.flipU.IsNone) {
            sheet.flipU = action.flipU.Value;
        }

        if (action.flipV != null && !action.flipV.IsNone) {
            sheet.flipV = action.flipV.Value;
        }

        LogParticle(data, action, go);
    }

    #endregion
}
