using System.Collections;
using HutongGames.PlayMaker.Actions;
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

#pragma warning disable CS0618
        particleSystem.enableEmission = action.emission.Value;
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

        return !IsObjectInRegistry(gameObject);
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
        renderer.color = color;
        if (action.resetOnExit != null && action.resetOnExit.Value) {
            TrackEffect(action, true, EffectReplay.MaxShakeSeconds, _ => {
                if (renderer != null) {
                    renderer.color = original;
                }
            });
        }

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

    #endregion

    /// <summary>Gets the Animator on the action's target object, or null if it has none.</summary>
    private static Animator? GetAnimator(HutongGames.PlayMaker.Fsm? fsm, HutongGames.PlayMaker.FsmOwnerDefault target) {
        var gameObject = fsm?.GetOwnerDefaultTarget(target);
        return gameObject == null ? null : gameObject.GetComponent<Animator>();
    }
}
