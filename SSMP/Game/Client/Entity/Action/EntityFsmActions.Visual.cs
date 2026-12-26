// Part of SSMP. First written by contributors of the original project on its entity-sync branch,
// modified in this fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Work dated 2026-12-16 or earlier comes from the original project's entity-sync branch.
// Changes:
// 2026-12-21: Rewrote particle replays to share target lookup, end-of-state cleanup and logging
// 2026-12-21: Added screen flash and fade, sprite colour, jitter, glow, light and darkness replays
// 2026-12-22: Added stop-emitter-on-exit, flip-scale-on-exit and stopped tk2d animation replays
// 2026-12-22: The darkness level set by a fight is remembered for later entrants
// 2026-12-23: Added replay of random scale flips using the scene host's result
// 2026-12-24: Object activation takes the scene host's random rolls

using System.Collections;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using Random = UnityEngine.Random;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;

// ReSharper disable UnusedMember.Local
// ReSharper disable UnusedParameter.Local
#pragma warning disable CS0618
#pragma warning disable CS8600
#pragma warning disable CS8618

namespace SSMP.Game.Client.Entity.Action;

internal static partial class EntityFsmActions {
    #region SetParticleEmission

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, SetParticleEmission action) {
        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, SetParticleEmission action) {
        if (action.emission == null || !TryGetParticleSystem(data, action, action.gameObject, out var particleSystem)) {
            return;
        }

        var emission = action.emission.Value;
        // Before the value is set: a tracked one of the same action is ended first
        if (data != null && action.resetOnExit) {
            TrackParticles(action, () => {
                if (particleSystem != null) {
                    var module = particleSystem.emission;
                    module.enabled = !emission;
                }
            });
        }

#pragma warning disable CS0618
        particleSystem.enableEmission = emission;
#pragma warning restore CS0618
        LogParticle(data, action, particleSystem.gameObject);
    }

    #endregion

    #region SetParticleEmissionRate

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, SetParticleEmissionRate action) {
        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, SetParticleEmissionRate action) {
        if (!TryGetParticleSystem(data, action, action.gameObject, out var particleSystem)) {
            return;
        }

        void Set() {
#pragma warning disable CS0618
            particleSystem.emissionRate = action.emissionRate.Value;
#pragma warning restore CS0618
        }

        Set();
        if (action.everyFrame) {
            TrackParticleSetting(action, particleSystem, Set);
        }

        LogParticle(data, action, particleSystem.gameObject);
    }

    #endregion

    #region SetParticleEmissionSpeed

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, SetParticleEmissionSpeed action) {
        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, SetParticleEmissionSpeed action) {
        if (!TryGetParticleSystem(data, action, action.gameObject, out var particleSystem)) {
            return;
        }

        void Set() {
#pragma warning disable CS0618
            particleSystem.startSpeed = action.emissionSpeed.Value;
#pragma warning restore CS0618
        }

        Set();
        if (action.everyFrame) {
            TrackParticleSetting(action, particleSystem, Set);
        }

        LogParticle(data, action, particleSystem.gameObject);
    }

    #endregion

    #region PlayParticleEmitter

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, PlayParticleEmitter action) {
        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, PlayParticleEmitter action) {
        if (!TryGetParticleSystem(data, action, action.gameObject, out var particleSystem)) {
            return;
        }

        var emit = action.emit == null ? 0 : action.emit.Value;
        if (emit <= 0) {
            if (action.resetIfPlaying && particleSystem.isPlaying) {
                particleSystem.Stop();
            }

            particleSystem.Play();
        } else {
            particleSystem.Emit(emit);
        }

        LogParticle(data, action, particleSystem.gameObject);
    }

    #endregion

    #region PlayParticleEmitterInState

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, PlayParticleEmitterInState action) {
        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, PlayParticleEmitterInState action) {
        if (!TryGetParticleSystem(data, action, action.gameObject, out var particleSystem)) {
            return;
        }

        particleSystem.Play();

        // Initialization of the copy (no data): nothing to end later
        if (data != null) {
            TrackParticles(action, () => {
                if (particleSystem != null && particleSystem.isPlaying) {
                    particleSystem.Stop();
                }
            });
        }

        LogParticle(data, action, particleSystem.gameObject);
    }

    #endregion

    #region StopParticleEmitter

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, StopParticleEmitter action) {
        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, StopParticleEmitter action) {
        if (!TryGetParticleSystem(data, action, action.gameObject, out var particleSystem)) {
            return;
        }

        if (particleSystem.isPlaying) {
            particleSystem.Stop();
        }

        LogParticle(data, action, particleSystem.gameObject);
    }

    #endregion

    #region StopParticleEmitterOnExit

    /// <summary>Builds network data from the FSM action. Sent when the state is left.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, StopParticleEmitterOnExit action) {
        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, StopParticleEmitterOnExit action) {
        // Without data the copy is only being set up: the state is not left
        if (data == null || !TryGetParticleSystem(data, action, action.gameObject, out var particleSystem)) {
            return;
        }

        if (particleSystem.isPlaying) {
            particleSystem.Stop();
        }

        LogParticle(data, action, particleSystem.gameObject);
    }

    #endregion

    #region FlipScaleOnExit

    /// <summary>Builds network data from the FSM action. Sent when the state is left.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, FlipScaleOnExit action) {
        var target = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        // The scale of the enemy object itself is synced. An FSM that is stopped because its enemy is switched off
        // leaves its state too: that is not for the others
        if (target == null || target == action.Fsm.GameObject || !action.Fsm.GameObject.activeInHierarchy) {
            return false;
        }

        // The result and not the flip, so that the copy cannot end up the other way round
        var scale = target.transform.localScale;
        data.Packet.Write(scale.x);
        data.Packet.Write(scale.y);
        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, FlipScaleOnExit action) {
        if (data == null) {
            return;
        }

        var x = data.Packet.ReadFloat();
        var y = data.Packet.ReadFloat();
        var target = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        if (target != null) {
            target.transform.localScale = new Vector3(x, y, target.transform.localScale.z);
            EffectReplay.LogReplayed(action, "replayed", target.name);
        }
    }

    #endregion

    #region RandomlyFlipScale

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, HutongGames.PlayMaker.Actions.RandomlyFlipScale action) {
        var target = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        // The scale of the enemy object itself is synced
        if (target == null || target == action.Fsm.GameObject) {
            return false;
        }

        // The side and not the flip: the size may be animated, and flips add up over the attacks
        data.Packet.Write(target.transform.localScale.x < 0f);
        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, HutongGames.PlayMaker.Actions.RandomlyFlipScale action) {
        // Without data the copy is only being set up
        if (data == null) {
            return;
        }

        var mirrored = data.Packet.ReadBool();
        var target = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        if (target != null) {
            var scale = target.transform.localScale;
            scale.x = mirrored ? -Mathf.Abs(scale.x) : Mathf.Abs(scale.x);
            target.transform.localScale = scale;
            EffectReplay.LogReplayed(action, "replayed", target.name);
        }
    }

    #endregion

    #region SetMeshRenderer

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, SetMeshRenderer action) {
        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, SetMeshRenderer action) {
        var gameObject = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        if (gameObject == null) {
            return;
        }

        var meshRenderer = gameObject.GetComponent<MeshRenderer>();
        if (meshRenderer == null) {
            return;
        }

        meshRenderer.enabled = action.active.Value;
    }

    #endregion

    #region ActivateGameObject

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, ActivateGameObject action) {
        var gameObject = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        if (gameObject == null) {
            return false;
        }

        if (IsObjectInRegistry(gameObject)) {
            return false;
        }

        SharedRolls.Write(data, action);
        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, ActivateGameObject action) {
        var gameObject = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        if (gameObject == null) {
            return;
        }

        void SetActiveRecursively(GameObject go, bool state) {
            go.SetActive(state);

            foreach (UnityEngine.Component component in go.transform) {
                SetActiveRecursively(component.gameObject, state);
            }
        }

        SharedRolls.ReadActivation(data, action, gameObject);

        if (action.recursive.Value) {
            SetActiveRecursively(gameObject, action.activate.Value);
        } else {
            gameObject.SetActive(action.activate.Value);
        }
    }

    #endregion

    #region Tk2dPlayAnimation

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, Tk2dPlayAnimation action) {
        var gameObject = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        if (gameObject == null) {
            return false;
        }

        return !IsObjectInRegistry(gameObject);
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, Tk2dPlayAnimation action) {
        var gameObject = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        if (gameObject == null) {
            return;
        }

        var animator = gameObject.GetComponent<tk2dSpriteAnimator>();
        if (animator == null) {
            return;
        }

        animator.Play(action.clipName.Value);
    }

    #endregion

    #region Tk2dStopAnimation

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, Tk2dStopAnimation action) {
        // Also for the entity itself, unlike a play: the animation synchronisation carries the clips that are played,
        // not that one was stopped
        var gameObject = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        var animator = gameObject == null ? null : gameObject.GetComponent<tk2dSpriteAnimator>();
        if (animator == null || animator.CurrentClip == null) {
            return false;
        }

        var clip = animator.CurrentClip.name;
        var frame = (byte) Mathf.Clamp(animator.CurrentFrame, 0, byte.MaxValue);
        data.Packet.Write(clip);
        data.Packet.Write(frame);
        TestEventLog.Log(
            "entity_animation_stop_sent", ("object", gameObject!.name), ("clip", clip), ("frame", (int) frame)
        );
        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, Tk2dStopAnimation action) {
        // Never while a copy is set up: which clip it stops is only known from the scene host
        if (data == null) {
            return;
        }

        var clip = data.Packet.ReadString();
        var frame = data.Packet.ReadByte();

        var gameObject = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        var animator = gameObject == null ? null : gameObject.GetComponent<tk2dSpriteAnimator>();
        var current = animator == null || animator.CurrentClip == null ? null : animator.CurrentClip.name;
        // Only the clip that the scene host stopped: the stop must not freeze a clip that was started after it
        var applies = current == clip;
        if (applies) {
            if (frame < animator!.CurrentClip.frames.Length) {
                animator.SetFrame(frame);
            }

            animator.Stop();
        }

        TestEventLog.Log(
            "entity_animation_stopped",
            ("object", gameObject == null ? null : gameObject.name), ("clip", clip), ("frame", (int) frame),
            ("applied", applies), ("current", current)
        );
    }

    #endregion

    #region Tk2dPlayFrame

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, Tk2dPlayFrame action) {
        var gameObject = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        if (gameObject == null) {
            return false;
        }

        return !IsObjectInRegistry(gameObject);
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, Tk2dPlayFrame action) {
        var gameObject = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        if (gameObject == null) {
            return;
        }

        var animator = gameObject.GetComponent<tk2dSpriteAnimator>();
        if (animator == null) {
            return;
        }

        animator.PlayFromFrame(action.frame.Value);
    }

    #endregion

    #region Tk2dPlayAnimationWithEvents

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, Tk2dPlayAnimationWithEvents action) {
        var gameObject = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        if (gameObject == null) {
            return false;
        }

        return !IsObjectInRegistry(gameObject);
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, Tk2dPlayAnimationWithEvents action) {
        var gameObject = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        if (gameObject == null) {
            return;
        }

        var animator = gameObject.GetComponent<tk2dSpriteAnimator>();
        if (animator == null) {
            return;
        }

        animator.Play(action.clipName.Value);
    }

    #endregion

    #region SpawnBlood

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, SpawnBlood action) {
        // if (GlobalPref.Instance == null) {
        //     return false;
        // }
        //
        // data.Packet.Write((short) action.spawnMin.Value);
        // data.Packet.Write((short) action.spawnMax.Value);
        //
        // data.Packet.Write(action.speedMin.Value);
        // data.Packet.Write(action.speedMax.Value);
        // data.Packet.Write(action.angleMin.Value);
        // data.Packet.Write(action.angleMax.Value);
        //
        // return true;
        return false;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, SpawnBlood action) {
        // var spawnMin = data.Packet.ReadShort();
        // var spawnMax = data.Packet.ReadShort();
        //
        // var speedMin = data.Packet.ReadFloat();
        // var speedMax = data.Packet.ReadFloat();
        //
        // var angleMin = data.Packet.ReadFloat();
        // var angleMax = data.Packet.ReadFloat();
        //
        // var position = action.position.Value;
        // if (action.spawnPoint.Value != null) {
        //     position += action.spawnPoint.Value.transform.position;
        // }
        //
        // GlobalPrefabDefaults.Instance.SpawnBlood(
        //     position,
        //     spawnMin,
        //     spawnMax,
        //     speedMin,
        //     speedMax,
        //     angleMin,
        //     angleMax,
        //     action.colorOverride.IsNone ? new Color?() : action.colorOverride.Value
        // );
    }

    #endregion

    #region SpawnBloodTime

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, SpawnBloodTime action) {
        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, SpawnBloodTime action) {
        // var position = action.position.Value;
        // if (action.spawnPoint.Value != null) {
        //     position += action.spawnPoint.Value.transform.position;
        // }
        //
        // var spawnMin = (short) action.spawnMin.Value;
        // var spawnMax = (short) action.spawnMax.Value;
        //
        // var speedMin = action.speedMin.Value;
        // var speedMax = action.speedMax.Value;
        //
        // var angleMin = action.angleMin.Value;
        // var angleMax = action.angleMax.Value;
        //
        // var color = action.colorOverride.IsNone ? new Color?() : action.colorOverride.Value;
        //
        // var coroutine = MonoBehaviourUtil.Instance.StartCoroutine(Behaviour());
        //
        // new ActionInState {
        //     Fsm = action.Fsm,
        //     StateName = action.State.Name,
        //     Coroutine = coroutine
        // }.Register();
        //
        // IEnumerator Behaviour() {
        //     while (true) {
        //         yield return new WaitForSeconds(action.delay.Value);
        //
        //         if (GlobalPrefabDefaults.Instance == null) {
        //             break;
        //         }
        //
        //         GlobalPrefabDefaults.Instance.SpawnBlood(
        //             position,
        //             spawnMin,
        //             spawnMax,
        //             speedMin,
        //             speedMax,
        //             angleMin,
        //             angleMax,
        //             color
        //         );
        //     }
        // }
    }

    #endregion

    #region SetSpriteRenderer

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, SetSpriteRenderer action) {
        return action.gameObject != null;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, SetSpriteRenderer action) {
        var gameObject = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        if (gameObject == null) {
            return;
        }

        var spriteRenderer = gameObject.GetComponent<SpriteRenderer>();
        if (spriteRenderer != null) {
            spriteRenderer.enabled = action.active.Value;
        }
    }

    #endregion

    #region SetAnimatorTrigger

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, SetAnimatorTrigger action) {
        data.Packet.Write(action.trigger.Value);
        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, SetAnimatorTrigger action) {
        var trigger = data.Packet.ReadString();
        var animator = GetAnimator(action.Fsm, action.gameObject);
        if (animator != null) {
            animator.SetTrigger(trigger);
        }
    }

    #endregion

    #region ResetAnimatorTrigger

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, ResetAnimatorTrigger action) {
        data.Packet.Write(action.trigger.Value);
        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, ResetAnimatorTrigger action) {
        var trigger = data.Packet.ReadString();
        var animator = GetAnimator(action.Fsm, action.gameObject);
        if (animator != null) {
            animator.ResetTrigger(trigger);
        }
    }

    #endregion

    #region ScreenFlash

    private static bool GetNetworkDataFromAction(EntityNetworkData data, ScreenFlash action) {
        data.Packet.Write(PackColor(action.flashColour.Value));
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, ScreenFlash action) {
        if (data == null) {
            return;
        }

        var color = UnpackColor(data.Packet.ReadUInt());
        if (!EffectReplay.ShouldReplay(data, action)) {
            return;
        }

        var gameManager = global::GameManager.instance;
        if (gameManager != null && gameManager.cameraCtrl != null) {
            gameManager.cameraCtrl.ScreenFlash(color);
            EffectReplay.LogReplayed(action, "replayed");
        }
    }

    #endregion

    #region ScreenFader

    // A boss's cutscene fades the scene host's screen. The other players see it too, but never for longer than this
    // after the fade itself, because the fade back may come from a part of the cutscene that they do not have

    private const float MaxFadeHoldSeconds = 4f;

    private const float FadeBackSeconds = 0.5f;

    private static EffectReplay.Tracked _screenFade;

    private static bool IsHeroGone() {
        var hero = HeroController.SilentInstance;
        return hero == null || hero.cState.dead || hero.cState.hazardDeath;
    }

    private static bool IsScreenColour(Color colour) {
        var current = ScreenFaderUtils.GetColour();
        return current.a > 0.01f && Mathf.Abs(current.r - colour.r) < 0.05f &&
               Mathf.Abs(current.g - colour.g) < 0.05f && Mathf.Abs(current.b - colour.b) < 0.05f;
    }

    private static void FadeScreenBack(Color from) {
        ScreenFaderUtils.Fade(ScreenFaderUtils.GetColour(), new Color(from.r, from.g, from.b, 0f), FadeBackSeconds);
    }

    private static bool GetNetworkDataFromAction(EntityNetworkData data, ScreenFader action) {
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, ScreenFader action) {
        if (!EffectReplay.ShouldReplay(data, action)) {
            return;
        }

        var gameManager = global::GameManager.instance;
        if (gameManager == null || gameManager.IsInSceneTransition || IsHeroGone()) {
            EffectReplay.LogReplayed(action, "skipped_hero_gone");
            return;
        }

        var end = action.endColour.Value;
        var duration = FloatValue(action.duration);
        var start = action.startColour.IsNone ? ScreenFaderUtils.GetColour() : action.startColour.Value;

        // A later fade takes over from the one that is guarded
        _screenFade?.End("replaced");
        _screenFade = null;
        ScreenFaderUtils.Fade(start, end, duration);

        if (end.a > 0.01f) {
            _screenFade = TrackEffect(action, false, duration + MaxFadeHoldSeconds, reason => {
                if (reason == "replaced" || reason == "restarted") {
                    return;
                }

                if (reason != "scene_change") {
                    FadeScreenBack(end);
                    return;
                }

                // The new scene fades in on its own; only a colour that is still there afterwards is cleared
                IEnumerator Check() {
                    yield return new WaitForSecondsRealtime(3f);
                    if (IsScreenColour(end)) {
                        FadeScreenBack(end);
                    }
                }

                MonoBehaviourUtil.Instance.StartCoroutine(Check());
            });
            _screenFade.Abort = () => IsHeroGone() ? "hero_gone" : null;
        }

        EffectReplay.LogReplayed(action, "replayed");
    }

    #endregion

    #region Sprite tints

    // The colour is sent, because it can come from an FSM variable that the client's copy does not have

    private static uint PackColor(Color color) {
        Color32 c = color;
        return (uint) (c.r << 24 | c.g << 16 | c.b << 8 | c.a);
    }

    private static Color UnpackColor(uint value) {
        return new Color32((byte) (value >> 24), (byte) (value >> 16), (byte) (value >> 8), (byte) value);
    }

    private static bool GetNetworkDataFromAction(EntityNetworkData data, Tk2dSpriteSetColor action) {
        // A colour that is applied every frame is animated by other actions and cannot be followed like this
        if (action.everyframe) {
            return false;
        }

        data.Packet.Write(PackColor(action.color.Value));
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, Tk2dSpriteSetColor action) {
        if (data == null) {
            return;
        }

        var color = UnpackColor(data.Packet.ReadUInt());
        var gameObject = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        var sprite = gameObject == null ? null : gameObject.GetComponent<tk2dBaseSprite>();
        if (sprite != null) {
            sprite.color = color;
            EffectReplay.LogReplayed(action, "replayed");
        }
    }

    private static bool GetNetworkDataFromAction(EntityNetworkData data, Tk2dSpriteTweenColor action) {
        data.Packet.Write(PackColor(action.color.Value));
        data.Packet.Write(action.duration.Value);
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, Tk2dSpriteTweenColor action) {
        if (data == null) {
            return;
        }

        var color = UnpackColor(data.Packet.ReadUInt());
        var duration = data.Packet.ReadFloat();
        var gameObject = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        var sprite = gameObject == null ? null : gameObject.GetComponent<tk2dBaseSprite>();
        if (sprite == null) {
            return;
        }

        var tracked = TrackEffect(action, true, EffectReplay.MaxShakeSeconds, _ => {
            if (sprite != null) {
                sprite.color = color;
            }
        });

        IEnumerator Run() {
            var start = sprite.color;
            for (var elapsed = 0f; elapsed < duration && sprite != null; elapsed += Time.deltaTime) {
                sprite.color = Color.Lerp(start, color, elapsed / duration);
                yield return null;
            }

            tracked.End("done");
        }

        EffectReplay.StartRoutine(tracked, Run());
        EffectReplay.LogReplayed(action, "replayed");
    }

    private static bool GetNetworkDataFromAction(EntityNetworkData data, SetSpriteColor action) {
        var gameObject = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        var renderer = gameObject == null ? null : gameObject.GetComponent<SpriteRenderer>();
        if (renderer == null) {
            return false;
        }

        // Sent after the action ran, so this is its result
        data.Packet.Write(PackColor(renderer.color));
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, SetSpriteColor action) {
        if (data == null) {
            return;
        }

        var color = UnpackColor(data.Packet.ReadUInt());
        var gameObject = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        var renderer = gameObject == null ? null : gameObject.GetComponent<SpriteRenderer>();
        if (renderer == null) {
            return;
        }

        var original = renderer.color;
        if (action.resetOnExit != null && action.resetOnExit.Value) {
            TrackEffect(action, true, EffectReplay.MaxShakeSeconds, _ => {
                if (renderer != null) {
                    renderer.color = original;
                }
            });
            // Read again: ending the one before has put the colour back
            original = renderer.color;
        }

        renderer.color = color;

        EffectReplay.LogReplayed(action, "replayed");
    }

    private static bool GetNetworkDataFromAction(EntityNetworkData data, SetSpriteRendererSprite action) {
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, SetSpriteRendererSprite action) {
        if (data == null) {
            return;
        }

        var gameObject = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        var renderer = gameObject == null ? null : gameObject.GetComponent<SpriteRenderer>();
        if (renderer != null) {
            renderer.sprite = action.sprite.Value as Sprite;
            EffectReplay.LogReplayed(action, "replayed");
        }
    }

    private static bool GetNetworkDataFromAction(EntityNetworkData data, EaseSpriteColor action) {
        var renderer = action.target.Value == null ? null : action.target.Value.GetComponent<SpriteRenderer>();
        if (renderer == null) {
            return false;
        }

        // Sent after the action was entered, so the renderer has the start colour
        data.Packet.Write(PackColor(renderer.color));
        data.Packet.Write(PackColor(action.toValue.Value));
        data.Packet.Write(FloatValue(action.time));
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, EaseSpriteColor action) {
        if (data == null) {
            return;
        }

        var from = UnpackColor(data.Packet.ReadUInt());
        var to = UnpackColor(data.Packet.ReadUInt());
        var duration = data.Packet.ReadFloat();
        var renderer = action.target.Value == null ? null : action.target.Value.GetComponent<SpriteRenderer>();
        if (renderer == null) {
            return;
        }

        renderer.color = from;
        renderer.enabled = true;

        var tracked = TrackEffect(action, false, EffectReplay.MaxShakeSeconds, _ => {
            if (renderer != null) {
                renderer.color = to;
                if (action.disableSpriteRendererIfTransparent && to.a == 0f) {
                    renderer.enabled = false;
                }
            }
        });

        IEnumerator Run() {
            for (var elapsed = 0f; elapsed < duration && renderer != null; elapsed += Time.deltaTime) {
                renderer.color = Color.Lerp(from, to, elapsed / duration);
                yield return null;
            }

            tracked.End("done");
        }

        EffectReplay.StartRoutine(tracked, Run());
        EffectReplay.LogReplayed(action, "replayed");
    }

    #endregion

    #region Jitter

    // The position of the entity itself follows the scene host; only its parts are shaken here

    /// <summary>
    /// Shake a part of an entity around where it is, until the state of the action is left.
    /// </summary>
    private static void ReplayJitter(
        EntityNetworkData data,
        FsmStateAction action,
        FsmOwnerDefault targetReference,
        Vector3 amount,
        float limitFps,
        bool restore
    ) {
        if (!EffectReplay.ShouldReplay(data, action)) {
            return;
        }

        var target = action.Fsm.GetOwnerDefaultTarget(targetReference);
        if (target == null || target == action.Fsm.GameObject) {
            return;
        }

        var transform = target.transform;
        var start = transform.localPosition;
        var tracked = TrackEffect(action, true, EffectReplay.MaxShakeSeconds, _ => {
            if (restore && transform != null) {
                transform.localPosition = start;
            }
        });

        IEnumerator Run() {
            var next = 0f;
            var wait = new WaitForFixedUpdate();
            while (transform != null) {
                yield return wait;
                if (Time.time < next) {
                    continue;
                }

                next = limitFps > 0f ? Time.time + 1f / limitFps : 0f;
                transform.localPosition = start + new Vector3(
                    Random.Range(-amount.x, amount.x),
                    Random.Range(-amount.y, amount.y),
                    Random.Range(-amount.z, amount.z)
                );
            }
        }

        EffectReplay.StartRoutine(tracked, Run());
        EffectReplay.LogReplayed(action, "replayed");
    }

    private static bool GetNetworkDataFromAction(EntityNetworkData data, ObjectJitter action) {
        var target = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        return target != null && target != action.Fsm.GameObject;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, ObjectJitter action) {
        ReplayJitter(
            data, action, action.gameObject,
            new Vector3(FloatValue(action.x), FloatValue(action.y), FloatValue(action.z)),
            FloatValue(action.limitFps), !BoolValue(action.allowMovement)
        );
    }

    private static bool GetNetworkDataFromAction(EntityNetworkData data, ObjectJitterLocal action) {
        var target = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        return target != null && target != action.Fsm.GameObject;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, ObjectJitterLocal action) {
        ReplayJitter(
            data, action, action.gameObject,
            new Vector3(FloatValue(action.x), FloatValue(action.y), FloatValue(action.z)),
            FloatValue(action.limitFps), action.resetPosOnStateExit
        );
    }

    #endregion

    #region Glows, fades, flashes and darkness

    private static bool GetNetworkDataFromAction(EntityNetworkData data, FadeNestedFadeGroup action) {
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, FadeNestedFadeGroup action) {
        if (!EffectReplay.ShouldReplay(data, action)) {
            return;
        }

        // The action only starts the fade of the group; the group runs it on its own
        action.OnEnter();
        EffectReplay.LogReplayed(action, "replayed");
    }

    private static bool GetNetworkDataFromAction(EntityNetworkData data, FadeGroupDown action) {
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, FadeGroupDown action) {
        if (!EffectReplay.ShouldReplay(data, action)) {
            return;
        }

        var gameObject = action.Fsm.GetOwnerDefaultTarget(action.target);
        var group = gameObject == null ? null : gameObject.GetComponent<FadeGroup>();
        if (group == null) {
            return;
        }

        if (action.fast.Value) {
            group.FadeDownFast();
        } else {
            group.FadeDown();
        }

        EffectReplay.LogReplayed(action, "replayed");
    }

    private static bool GetNetworkDataFromAction(EntityNetworkData data, RendererFloatRamp action) {
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, RendererFloatRamp action) {
        if (!EffectReplay.ShouldReplay(data, action)) {
            return;
        }

        var target = action.Target.GetSafe(action);
        if (target == null) {
            return;
        }

        var renderers = action.UseChildren.Value
            ? target.GetComponentsInChildren<Renderer>(true)
            : target.GetComponents<Renderer>();
        var property = Shader.PropertyToID(action.PropertyName.Value);
        var from = action.From.Value;
        var to = action.To.Value;
        var duration = action.Duration.Value;
        var curve = action.Curve.curve;
        var block = new MaterialPropertyBlock();

        void Set(float t) {
            var value = Mathf.Lerp(from, to, curve.Evaluate(t));
            foreach (var renderer in renderers) {
                if (renderer != null) {
                    renderer.GetPropertyBlock(block);
                    block.SetFloat(property, value);
                    renderer.SetPropertyBlock(block);
                }
            }
        }

        var tracked = TrackEffect(action, false, EffectReplay.MaxShakeSeconds, _ => Set(1f));

        IEnumerator Run() {
            for (var elapsed = 0f; elapsed < duration; elapsed += Time.deltaTime) {
                Set(elapsed / duration);
                yield return null;
            }

            tracked.End("done");
        }

        EffectReplay.StartRoutine(tracked, Run());
        EffectReplay.LogReplayed(action, "replayed");
    }

    private static bool GetNetworkDataFromAction(EntityNetworkData data, CharacterAmbientLightLerp action) {
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, CharacterAmbientLightLerp action) {
        if (!EffectReplay.ShouldReplay(data, action)) {
            return;
        }

        var target = action.Target.GetSafe(action);
        var sprite = target == null ? null : target.GetComponent<tk2dSprite>();
        var renderer = target == null ? null : target.GetComponent<MeshRenderer>();
        if (sprite == null || renderer == null) {
            return;
        }

        sprite.EnableKeyword("CAN_LERP_AMBIENT");
        var block = new MaterialPropertyBlock();
        renderer.GetPropertyBlock(block);
        block.SetFloat(Shader.PropertyToID("_AmbientLerp"), action.EnableAmbientColor.Value ? 1f : 0f);
        renderer.SetPropertyBlock(block);
        EffectReplay.LogReplayed(action, "replayed");
    }

    private static bool GetNetworkDataFromAction(EntityNetworkData data, DoSpriteFlash action) {
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, DoSpriteFlash action) {
        if (!EffectReplay.ShouldReplay(data, action)) {
            return;
        }

        var flash = action.Target.GetSafe<SpriteFlash>(action);
        if (flash == null) {
            return;
        }

        var handle = flash.PlayFlashing(action.FlashMethod.Value);
        if (action.IsRepeating.Value && action.CancelOnExit.Value && handle.HasValue) {
            TrackEffect(action, true, EffectReplay.MaxShakeSeconds, _ => {
                if (flash != null) {
                    flash.CancelRepeatingFlash(handle.Value);
                }
            });
        }

        EffectReplay.LogReplayed(action, "replayed");
    }

    private static bool GetNetworkDataFromAction(EntityNetworkData data, SetDarknessLevel action) {
        return !action.SetLevel.IsNone;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, SetDarknessLevel action) {
        // Every scene sets its own level again, so this cannot outlive the room
        if (!EffectReplay.ShouldReplay(data, action)) {
            return;
        }

        DarknessRegion.SetDarknessLevel(action.SetLevel.Value);
        SceneEffectSync.RememberDarkness(action.SetLevel.Value, true);
        EffectReplay.LogReplayed(action, "replayed");
    }

    private static bool GetNetworkDataFromAction(EntityNetworkData data, SetAudioSource action) {
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, SetAudioSource action) {
        var gameObject = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        var source = gameObject == null ? null : gameObject.GetComponent<AudioSource>();
        if (source != null) {
            source.enabled = action.active.Value;
        }
    }

    #endregion

    /// <summary>Gets the Animator on the action's target object, or null if it has none.</summary>
    private static Animator? GetAnimator(HutongGames.PlayMaker.Fsm? fsm, HutongGames.PlayMaker.FsmOwnerDefault target) {
        var gameObject = fsm?.GetOwnerDefaultTarget(target);
        return gameObject == null ? null : gameObject.GetComponent<Animator>();
    }
}
