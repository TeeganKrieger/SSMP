// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections;
using System.Collections.Generic;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;
using Object = UnityEngine.Object;

// ReSharper disable UnusedMember.Local
// ReSharper disable UnusedParameter.Local
#pragma warning disable CS0618
#pragma warning disable CS8600
#pragma warning disable CS8602
#pragma warning disable CS8618

namespace SSMP.Game.Client.Entity.Action;

/// <summary>
/// Replay of the camera shake, world force and vibration actions of synced entities. The scene host sends the
/// OnEnter of the action (no payload); the client plays the effect through the game's own camera and vibration API
/// with the references of the action, so the local player's shake and rumble settings apply. Hit stop (freeze
/// frames) is never replayed.
/// Everything that can outlive the call (delayed and repeating shakes, looping rumble, shakes that are cancelled on
/// exit) is tracked by <see cref="EffectReplay"/>.
/// </summary>
internal static partial class EntityFsmActions {
    /// <summary>
    /// Start tracking a replayed effect and, if wanted, end it when the FSM leaves the state of the action.
    /// </summary>
    private static EffectReplay.Tracked TrackEffect(
        FsmStateAction action,
        bool stopOnStateExit,
        float maxSeconds,
        System.Action<string> stop
    ) {
        var tracked = EffectReplay.Add(action, maxSeconds, stop);

        if (stopOnStateExit && action.State != null) {
            var exiting = false;
            var inState = new ActionInState {
                Fsm = action.Fsm,
                StateName = action.State.Name,
                ExitAction = () => {
                    // RegisterStateChange removes the entry itself, so it must not be removed again during the exit
                    exiting = true;
                    tracked.End("state_exit");
                }
            };
            inState.Register();
            tracked.OnEnded = () => {
                if (!exiting) {
                    ActionsInState.Remove(inState);
                }
            };
        }

        return tracked;
    }

    #region Camera shake

    /// <summary>Safety limit for a shake of a dying boss, in seconds.</summary>
    private const float DyingShakeSeconds = 900f;

    /// <summary>
    /// Replay a camera shake action.
    /// </summary>
    /// <param name="action">The action.</param>
    /// <param name="cameraRef">The camera manager reference of the action.</param>
    /// <param name="profileRef">The shake profile of the action.</param>
    /// <param name="delay">Delay before the first shake.</param>
    /// <param name="cancelOnExit">Whether the shake is cancelled when the state is left.</param>
    /// <param name="vibrate">Whether the shake also rumbles the controller.</param>
    /// <param name="rangeTarget">The object whose position is used for the range check, or null for no range.</param>
    /// <param name="range">The maximum distance of the local camera from the object.</param>
    /// <param name="repeating">Whether the shake repeats while the state is active.</param>
    /// <param name="repeatDelay">The delay between repeats.</param>
    private static void ReplayCameraShake(
        FsmStateAction action,
        FsmObject cameraRef,
        FsmObject profileRef,
        float delay,
        bool cancelOnExit,
        bool vibrate,
        GameObject rangeTarget,
        Vector2 range,
        bool repeating,
        float repeatDelay
    ) {
        var camera = cameraRef?.Value as CameraManagerReference;
        var profile = profileRef?.Value as CameraShakeProfile;
        if (camera == null || profile == null) {
            EffectReplay.LogReplayed(action, "skipped_no_profile");
            return;
        }

        var source = action.Owner;
        var detail = profile.name + (rangeTarget != null ? " range" : "");

        void Fire() {
            EffectReplay.Replaying(() => {
                if (rangeTarget != null) {
                    // The game compares the position of the LOCAL camera with the object
                    camera.DoShakeInRange(profile, source, range, rangeTarget.transform.position, false, vibrate);
                } else {
                    camera.DoShake(profile, source, false, vibrate);
                }
            });
        }

        var oneShot = !repeating && !cancelOnExit && delay <= 0f && profile.CanFinish;
        if (oneShot) {
            Fire();
            EffectReplay.LogReplayed(action, "replayed", detail);
            return;
        }

        var started = false;
        var tracked = TrackEffect(
            action,
            cancelOnExit || repeating || delay > 0f,
            // The rumble of a dying boss lasts as long as the player who binds it waits
            BossDeathTracker.IsDying(source) ? DyingShakeSeconds : EffectReplay.MaxShakeSeconds,
            reason => {
                // A shake that never finishes on its own must not outlive the effect, whatever ended it
                var cancel = cancelOnExit || (!profile.CanFinish && reason != "state_exit");
                if (started && cancel && reason != "done") {
                    camera.CancelShake(profile);
                }
            }
        );

        IEnumerator Run() {
            if (delay > 0f) {
                yield return new WaitForSeconds(delay);
            }

            Fire();
            started = true;

            if (!repeating) {
                if (!cancelOnExit && profile.CanFinish) {
                    tracked.End("done");
                }

                yield break;
            }

            while (repeatDelay > 0f) {
                yield return new WaitForSeconds(repeatDelay);
                Fire();
            }

            if (profile.CanFinish) {
                tracked.End("done");
            }
        }

        EffectReplay.StartRoutine(tracked, Run());
        EffectReplay.LogReplayed(action, "replayed", detail + (delay > 0f ? " delayed" : "") + (repeating ? " repeating" : ""));
    }

    /// <summary>
    /// Whether the renderer that an action wants visible is not visible for the local camera.
    /// </summary>
    private static bool IsRendererHidden(FsmStateAction action, FsmOwnerDefault target) {
        var go = action.Fsm.GetOwnerDefaultTarget(target);
        if (go == null) {
            return false;
        }

        var renderer = go.GetComponent<Renderer>();
        return renderer != null && !renderer.isVisible;
    }

    /// <summary>
    /// For the test events: where the object that is not visible stands, seen from the local camera. Tells a shake that
    /// is skipped off the screen, as the game does, from one of a copy that should be seen.
    /// </summary>
    private static string? WhereHidden(FsmStateAction action, FsmOwnerDefault target) {
        var go = action.Fsm.GetOwnerDefaultTarget(target);
        var camera = Camera.main;
        if (go == null || camera == null) {
            return null;
        }

        var offset = go.transform.position - camera.transform.position;
        var renderer = go.GetComponent<Renderer>();
        return $"dx {offset.x:F0} dy {offset.y:F0} enabled {renderer != null && renderer.enabled}";
    }

    /// <summary>
    /// Get the object and range of an action with a range, or null if the action has no (usable) range.
    /// </summary>
    private static GameObject GetRangeTarget(FsmStateAction action, FsmOwnerDefault target, FsmVector2 range) {
        if (range == null || range.IsNone) {
            return null;
        }

        return action.Fsm.GetOwnerDefaultTarget(target);
    }

    private static float FloatValue(FsmFloat value) {
        return value == null || value.IsNone ? 0f : value.Value;
    }

    private static bool BoolValue(FsmBool value, bool fallback = false) {
        return value == null || value.IsNone ? fallback : value.Value;
    }

    #region SimulateDeath

    // A boss with a death sequence gets the burst of its death (shake, rumble, particles) from an FSM action while its
    // object stays. Its client copy never dies, so it has to be told. No corpse and no journal entry here

    private static bool GetNetworkDataFromAction(EntityNetworkData data, EnemyDeathEffectsRegular.SimulateDeath action) {
        return true;
    }

    private static void ApplyNetworkDataFromAction(
        EntityNetworkData data,
        EnemyDeathEffectsRegular.SimulateDeath action
    ) => ReplayDeathEffects(data, action, action.target);

    private static bool GetNetworkDataFromAction(
        EntityNetworkData data,
        EnemyDeathEffectsRegular.SimulateDeathV2 action
    ) {
        return true;
    }

    private static void ApplyNetworkDataFromAction(
        EntityNetworkData data,
        EnemyDeathEffectsRegular.SimulateDeathV2 action
    ) => ReplayDeathEffects(data, action, action.Target);

    private static bool GetNetworkDataFromAction(
        EntityNetworkData data,
        EnemyDeathEffectsRegular.SimulateDeathNoCorpse action
    ) {
        return true;
    }

    private static void ApplyNetworkDataFromAction(
        EntityNetworkData data,
        EnemyDeathEffectsRegular.SimulateDeathNoCorpse action
    ) => ReplayDeathEffects(data, action, action.Target);

    private static readonly System.Reflection.MethodInfo? EmitDeathEffectsMethod =
        typeof(EnemyDeathEffectsRegular).GetMethod(
            "EmitEffects",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public |
            System.Reflection.BindingFlags.NonPublic
        );

    private static void ReplayDeathEffects(EntityNetworkData data, FsmStateAction action, FsmOwnerDefault ownerDefault) {
        if (!EffectReplay.ShouldReplay(data, action)) {
            return;
        }

        var target = action.Fsm.GetOwnerDefaultTarget(ownerDefault);
        var effects = target == null ? null : target.GetComponent<EnemyDeathEffectsRegular>();
        var health = target == null ? null : target.GetComponent<HealthManager>();
        if (effects == null || health == null || EmitDeathEffectsMethod == null) {
            EffectReplay.LogReplayed(action, "skipped_no_target");
            return;
        }

        // Any other copy dies itself with the death packet and has its effects from that
        if (!Component.HealthManagerComponent.CopyOutlivesDeath(health)) {
            EffectReplay.LogReplayed(action, "skipped_copy_dies");
            return;
        }

        effects.OnAwake();
        EffectReplay.Replaying(() => EmitDeathEffectsMethod.Invoke(effects, [null]));
        EffectReplay.LogReplayed(action, "replayed", target!.name);
    }

    #endregion

    #region DoCameraShake

    private static bool GetNetworkDataFromAction(EntityNetworkData data, DoCameraShake action) {
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, DoCameraShake action) {
        if (!EffectReplay.ShouldReplay(data, action)) {
            return;
        }

        if (IsRendererHidden(action, action.VisibleRenderer)) {
            EffectReplay.LogReplayed(action, "skipped_not_visible", WhereHidden(action, action.VisibleRenderer));
            return;
        }

        ReplayCameraShake(
            action, action.Camera, action.Profile, FloatValue(action.Delay), action.cancelOnExit, true,
            null, default, false, 0f
        );
    }

    #endregion

    #region DoCameraShakeV3

    private static bool GetNetworkDataFromAction(EntityNetworkData data, DoCameraShakeV3 action) {
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, DoCameraShakeV3 action) {
        if (!EffectReplay.ShouldReplay(data, action)) {
            return;
        }

        if (IsRendererHidden(action, action.VisibleRenderer)) {
            EffectReplay.LogReplayed(action, "skipped_not_visible", WhereHidden(action, action.VisibleRenderer));
            return;
        }

        ReplayCameraShake(
            action, action.Camera, action.Profile, FloatValue(action.Delay), action.cancelOnExit,
            BoolValue(action.Vibrate, true), null, default, false, 0f
        );
    }

    #endregion

    #region DoCameraShakeV2

    private static bool GetNetworkDataFromAction(EntityNetworkData data, DoCameraShakeV2 action) {
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, DoCameraShakeV2 action) {
        if (!EffectReplay.ShouldReplay(data, action)) {
            return;
        }

        ReplayCameraShake(
            action, action.Camera, action.Profile, FloatValue(action.Delay), action.CancelOnExit, true,
            GetRangeTarget(action, action.Target, action.MaxCameraDistance),
            action.MaxCameraDistance == null || action.MaxCameraDistance.IsNone
                ? default
                : action.MaxCameraDistance.Value,
            false, 0f
        );
    }

    #endregion

    #region DoCameraShakeV4

    private static bool GetNetworkDataFromAction(EntityNetworkData data, DoCameraShakeV4 action) {
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, DoCameraShakeV4 action) {
        if (!EffectReplay.ShouldReplay(data, action)) {
            return;
        }

        ReplayCameraShake(
            action, action.Camera, action.Profile, FloatValue(action.Delay), action.CancelOnExit,
            BoolValue(action.vibrate, true),
            GetRangeTarget(action, action.Target, action.MaxCameraDistance),
            action.MaxCameraDistance == null || action.MaxCameraDistance.IsNone
                ? default
                : action.MaxCameraDistance.Value,
            false, 0f
        );
    }

    #endregion

    #region DoCameraShakeRepeating

    private static bool GetNetworkDataFromAction(EntityNetworkData data, DoCameraShakeRepeating action) {
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, DoCameraShakeRepeating action) {
        if (!EffectReplay.ShouldReplay(data, action)) {
            return;
        }

        ReplayCameraShake(
            action, action.Camera, action.Profile, FloatValue(action.Delay), false, true,
            GetRangeTarget(action, action.Target, action.MaxCameraDistance),
            action.MaxCameraDistance == null || action.MaxCameraDistance.IsNone
                ? default
                : action.MaxCameraDistance.Value,
            true, FloatValue(action.RepeatDelay)
        );
    }

    #endregion

    #region DoCameraShakeRepeatingV2

    private static bool GetNetworkDataFromAction(EntityNetworkData data, DoCameraShakeRepeatingV2 action) {
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, DoCameraShakeRepeatingV2 action) {
        if (!EffectReplay.ShouldReplay(data, action)) {
            return;
        }

        ReplayCameraShake(
            action, action.Camera, action.Profile, FloatValue(action.Delay), false,
            BoolValue(action.vibrate, true),
            GetRangeTarget(action, action.Target, action.MaxCameraDistance),
            action.MaxCameraDistance == null || action.MaxCameraDistance.IsNone
                ? default
                : action.MaxCameraDistance.Value,
            true, FloatValue(action.RepeatDelay)
        );
    }

    #endregion

    #region CancelCameraShake

    private static bool GetNetworkDataFromAction(EntityNetworkData data, CancelCameraShake action) {
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, CancelCameraShake action) {
        if (!EffectReplay.ShouldReplay(data, action)) {
            return;
        }

        var camera = action.Camera?.Value as CameraManagerReference;
        var profile = action.Profile?.Value as CameraShakeProfile;
        // The game cancels every shake for a missing profile; a client never cancels its own shakes for that
        if (camera == null || profile == null) {
            EffectReplay.LogReplayed(action, "skipped_no_profile");
            return;
        }

        camera.CancelShake(profile);
        EffectReplay.LogReplayed(action, "replayed", profile.name);
    }

    #endregion

    #region CameraRumbleSequence

    private static bool GetNetworkDataFromAction(EntityNetworkData data, CameraRumbleSequence action) {
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, CameraRumbleSequence action) {
        if (!EffectReplay.ShouldReplay(data, action)) {
            return;
        }

        var rumbleCamera = action.Rumble?.Camera?.Value as CameraManagerReference;
        var rumbleProfile = action.Rumble?.Profile?.Value as CameraShakeProfile;
        var endCamera = action.EndShake?.Camera?.Value as CameraManagerReference;
        var endProfile = action.EndShake?.Profile?.Value as CameraShakeProfile;
        var delay = FloatValue(action.StartDelay);
        var source = action.Owner;

        var started = false;
        var tracked = TrackEffect(
            action,
            true,
            EffectReplay.MaxShakeSeconds,
            reason => {
                if (rumbleCamera != null && rumbleProfile != null) {
                    rumbleCamera.CancelShake(rumbleProfile);
                }

                // The end shake belongs to leaving the state, not to the safety stops
                if (reason == "state_exit" && endCamera != null && endProfile != null) {
                    EffectReplay.Replaying(() => endCamera.DoShake(endProfile, source, false));
                }
            }
        );

        IEnumerator Run() {
            if (delay > 0f) {
                yield return new WaitForSeconds(delay);
            }

            if (rumbleCamera != null && rumbleProfile != null) {
                EffectReplay.Replaying(() => rumbleCamera.DoShake(rumbleProfile, source, false));
            }

            started = true;
        }

        EffectReplay.StartRoutine(tracked, Run());
        EffectReplay.LogReplayed(action, "replayed", rumbleProfile == null ? null : rumbleProfile.name);
    }

    #endregion

    #region SendCameraShakeWorldForce

    private static bool GetNetworkDataFromAction(EntityNetworkData data, SendCameraShakeWorldForce action) {
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, SendCameraShakeWorldForce action) {
        if (!EffectReplay.ShouldReplay(data, action)) {
            return;
        }

        var camera = action.Camera?.Value as CameraManagerReference;
        if (camera == null || action.WorldForce == null || action.WorldForce.IsNone) {
            EffectReplay.LogReplayed(action, "skipped_no_camera");
            return;
        }

        var force = (CameraShakeWorldForceIntensities) action.WorldForce.Value;
        camera.SendWorldForce(force);
        EffectReplay.LogReplayed(action, "replayed", force.ToString());
    }

    #endregion

    #region SendCameraShakeWorldForceV2

    private static bool GetNetworkDataFromAction(EntityNetworkData data, SendCameraShakeWorldForceV2 action) {
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, SendCameraShakeWorldForceV2 action) {
        if (!EffectReplay.ShouldReplay(data, action)) {
            return;
        }

        var camera = action.Camera?.Value as CameraManagerReference;
        if (camera == null || action.WorldForce == null || action.WorldForce.IsNone) {
            EffectReplay.LogReplayed(action, "skipped_no_camera");
            return;
        }

        var force = (CameraShakeWorldForceIntensities) action.WorldForce.Value;
        camera.SendWorldForce(force);

        if (BoolValue(action.EveryFrame)) {
            // The action reports the shaking every frame while its state is active; that is local, no network
            var tracked = TrackEffect(action, true, EffectReplay.MaxShakeSeconds, _ => { });

            IEnumerator Run() {
                while (true) {
                    yield return null;
                    camera.SendWorldShaking(force);
                }
            }

            EffectReplay.StartRoutine(tracked, Run());
        }

        EffectReplay.LogReplayed(action, "replayed", force.ToString());
    }

    #endregion

    #region TriggerWorldRumble

    private static bool GetNetworkDataFromAction(EntityNetworkData data, TriggerWorldRumble action) {
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, TriggerWorldRumble action) {
        if (!EffectReplay.ShouldReplay(data, action)) {
            return;
        }

        var cameras = GameCameras.instance;
        var manager = cameras == null ? null : cameras.worldRumbleManager;
        if (manager == null) {
            EffectReplay.LogReplayed(action, "skipped_no_manager");
            return;
        }

        EffectReplay.Replaying(() => manager.ForceRumble());
        EffectReplay.LogReplayed(action, "replayed");
    }

    #endregion

    #endregion

    #region Roar

    /// <summary>
    /// Safety limit for a roar wave that nothing ends.
    /// </summary>
    private const float MaxRoarSeconds = 15f;

    /// <summary>
    /// Get one of the roar wave emitters of the local camera.
    /// </summary>
    private static GameObject GetRoarEmitter(bool small) {
        var cameras = GameCameras.instance;
        var emitter = cameras == null
            ? null
            : cameras.transform.Find(small ? "Roar Wave Emitter Small" : "Roar Wave Emitter");
        return emitter == null ? null : emitter.gameObject;
    }

    /// <summary>
    /// Show a roar of the scene host's enemy: the wave on the local camera (with its own shake, rumble and sound),
    /// and hold the local hero as the game does, see <see cref="RoarStun"/>.
    /// </summary>
    private static void ReplayRoar(
        FsmStateAction action,
        FsmOwnerDefault spawnPoint,
        float delay,
        bool burst,
        bool small,
        bool noVisual,
        bool stopOnExit,
        bool stun,
        bool noRecoil
    ) {
        if (noVisual && !stun) {
            EffectReplay.LogReplayed(action, "skipped_no_visual");
            return;
        }

        var emitter = noVisual ? null : GetRoarEmitter(small);
        var source = action.Fsm.GetOwnerDefaultTarget(spawnPoint);
        if ((emitter == null && !noVisual) || source == null) {
            EffectReplay.LogReplayed(action, "skipped_no_emitter");
            return;
        }

        var tracked = TrackEffect(action, stopOnExit, MaxRoarSeconds, reason => {
            if (stun) {
                RoarStun.Release(reason);
            }

            RoarStun.NotifyEnded();

            if (emitter != null) {
                FSMUtility.SendEventToGameObject(emitter, "END");
            }
        });

        IEnumerator Run() {
            if (delay > 0f) {
                yield return new WaitForSeconds(delay);
            }

            if (source == null) {
                yield break;
            }

            var position = source.transform.position;
            if (emitter != null) {
                emitter.transform.position = new Vector3(position.x, position.y, 0f);
                EffectReplay.Replaying(() => FSMUtility.SendEventToGameObject(emitter, burst ? "BURST" : "START"));
            }

            if (stun) {
                RoarStun.Start(position, burst, noRecoil);
            }
        }

        EffectReplay.StartRoutine(tracked, Run());
        EffectReplay.LogReplayed(action, "replayed", burst ? "burst" : "start");
    }

    private static bool GetNetworkDataFromAction(EntityNetworkData data, StartRoarEmitter action) {
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, StartRoarEmitter action) {
        if (!EffectReplay.ShouldReplay(data, action)) {
            return;
        }

        ReplayRoar(
            action, action.spawnPoint, FloatValue(action.delay), BoolValue(action.roarBurst),
            BoolValue(action.isSmall), BoolValue(action.noVisualEffect), action.stopOnExit,
            BoolValue(action.stunHero), false
        );
    }

    private static bool GetNetworkDataFromAction(EntityNetworkData data, StartRoarEmitterV2 action) {
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, StartRoarEmitterV2 action) {
        if (!EffectReplay.ShouldReplay(data, action)) {
            return;
        }

        ReplayRoar(
            action, action.spawnPoint, FloatValue(action.delay), BoolValue(action.roarBurst),
            BoolValue(action.isSmall), BoolValue(action.noVisualEffect), action.stopOnExit,
            BoolValue(action.stunHero), BoolValue(action.noRecoil)
        );
    }

    private static bool GetNetworkDataFromAction(EntityNetworkData data, StopRoarEmitter action) {
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, StopRoarEmitter action) {
        if (!EffectReplay.ShouldReplay(data, action)) {
            return;
        }

        var delay = FloatValue(action.delay);

        void Stop() {
            RoarStun.Release("stop_action");
            RoarStun.NotifyEnded();
            foreach (var small in new[] { false, true }) {
                var emitter = GetRoarEmitter(small);
                if (emitter != null) {
                    FSMUtility.SendEventToGameObject(emitter, "END");
                }
            }
        }

        IEnumerator Run() {
            yield return new WaitForSeconds(delay);
            Stop();
        }

        if (delay > 0f) {
            MonoBehaviourUtil.Instance.StartCoroutine(Run());
        } else {
            Stop();
        }

        EffectReplay.LogReplayed(action, "replayed");
    }

    #endregion

    #region Vibration

    /// <summary>
    /// Get the motors of a vibration action.
    /// </summary>
    private static VibrationMotors GetVibrationMotors(FsmEnum motors, bool hasGamepadData) {
        var result = VibrationMotors.All;
        if (motors != null && !motors.IsNone) {
            result = (VibrationMotors) motors.Value;
            if (result == VibrationMotors.None && hasGamepadData) {
                result = VibrationMotors.All;
            }
        }

        return result;
    }

    /// <summary>
    /// Replay a vibration action.
    /// </summary>
    /// <param name="action">The action.</param>
    /// <param name="play">Starts the vibration for a given loop flag and returns the emission.</param>
    /// <param name="delay">Delay before the first vibration.</param>
    /// <param name="loopTime">Time between repeated vibrations, or 0.</param>
    /// <param name="loopAuto">Whether the vibration itself loops until it is stopped.</param>
    /// <param name="stopOnExit">Whether the vibration is stopped when the state is left.</param>
    private static void ReplayVibration(
        FsmStateAction action,
        System.Func<bool, VibrationEmission> play,
        float delay,
        float loopTime,
        bool loopAuto,
        bool stopOnExit
    ) {
        var emissions = new List<VibrationEmission>();

        void PlayOnce(bool loop) {
            EffectReplay.Replaying(() => {
                var emission = play(loop);
                if (emission != null) {
                    emissions.Add(emission);
                    EffectReplay.ReplayedEmissions.RemoveAll(e => e == null || !e.IsPlaying);
                    EffectReplay.ReplayedEmissions.Add(emission);
                }
            });
        }

        var repeating = !loopAuto && loopTime > Mathf.Epsilon;
        if (delay <= 0f && !repeating && !loopAuto && !stopOnExit) {
            PlayOnce(false);
            EffectReplay.LogReplayed(action, "replayed");
            return;
        }

        var tracked = TrackEffect(
            action,
            true,
            EffectReplay.MaxShakeSeconds,
            reason => {
                // A finished one-shot is left alone; a loop or a vibration that is bound to the state is stopped
                if (reason == "done") {
                    return;
                }

                if (reason != "state_exit" || stopOnExit || loopAuto) {
                    foreach (var emission in emissions) {
                        emission?.Stop();
                    }
                }

                emissions.Clear();
            }
        );

        IEnumerator Run() {
            if (delay > 0f) {
                yield return new WaitForSeconds(delay);
            }

            PlayOnce(loopAuto);

            if (!repeating) {
                if (!stopOnExit && !loopAuto) {
                    tracked.End("done");
                }

                yield break;
            }

            while (true) {
                yield return new WaitForSeconds(loopTime);
                PlayOnce(false);
            }
        }

        EffectReplay.StartRoutine(tracked, Run());
        EffectReplay.LogReplayed(
            action,
            "replayed",
            (delay > 0f ? "delayed " : "") + (repeating ? "repeating " : "") + (loopAuto ? "loop" : "")
        );
    }

    /// <summary>
    /// Get the data of a vibration data asset reference. Returns false if there is no asset.
    /// </summary>
    private static bool TryGetVibrationAsset(FsmObject reference, out VibrationData data) {
        data = default;
        if (reference?.Value is VibrationDataAsset asset && asset != null) {
            data = asset;
            return true;
        }

        return false;
    }

    #region PlayVibration

    private static bool GetNetworkDataFromAction(EntityNetworkData data, PlayVibration action) {
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, PlayVibration action) {
        if (!EffectReplay.ShouldReplay(data, action) || ObjectPool.IsCreatingPool) {
            return;
        }

        var vibration = VibrationData.Create(
            (LowFidelityVibrations) action.lowFidelityVibration.Value,
            action.highFidelityVibration.Value as TextAsset,
            action.gamepadVibration.Value as GamepadVibration
        );
        var motors = GetVibrationMotors(action.motors, false);
        var tag = action.tag?.Value ?? "";

        ReplayVibration(
            action,
            loop => VibrationManager.PlayVibrationClipOneShot(vibration, new VibrationTarget(motors), loop, tag),
            0f,
            FloatValue(action.loopTime),
            false,
            false
        );
    }

    #endregion

    #region PlayVibrationDelayed

    private static bool GetNetworkDataFromAction(EntityNetworkData data, PlayVibrationDelayed action) {
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, PlayVibrationDelayed action) {
        if (!EffectReplay.ShouldReplay(data, action) || ObjectPool.IsCreatingPool) {
            return;
        }

        VibrationData vibration = action.vibrationData;
        if (TryGetVibrationAsset(action.vibrationDataAsset, out var assetData)) {
            vibration = assetData;
        }

        var motors = GetVibrationMotors(action.motors, false);
        var tag = action.tag?.Value ?? "";
        var strength = action.strength;

        ReplayVibration(
            action,
            loop => {
                var emission = VibrationManager.PlayVibrationClipOneShot(vibration, new VibrationTarget(motors), loop, tag);
                if (strength != null && !strength.IsNone) {
                    emission?.SetStrength(strength.Value);
                }

                return emission;
            },
            FloatValue(action.delay),
            FloatValue(action.loopTime),
            false,
            BoolValue(action.stopOnStateExit)
        );
    }

    #endregion

    #region PlayVibrationV2

    private static bool GetNetworkDataFromAction(EntityNetworkData data, PlayVibrationV2 action) {
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, PlayVibrationV2 action) {
        if (!EffectReplay.ShouldReplay(data, action) || ObjectPool.IsCreatingPool) {
            return;
        }

        VibrationData vibration = action.vibrationData;
        if (TryGetVibrationAsset(action.vibrationDataAsset, out var assetData)) {
            vibration = assetData;
        }

        var motors = GetVibrationMotors(action.motors, vibration.GamepadVibration != null);
        var tag = action.tag?.Value ?? "";

        ReplayVibration(
            action,
            loop => VibrationManager.PlayVibrationClipOneShot(vibration, new VibrationTarget(motors), loop, tag),
            0f,
            FloatValue(action.loopTime),
            BoolValue(action.loopAuto),
            BoolValue(action.stopOnStateExit)
        );
    }

    #endregion

    #region PlayVibrationV3

    private static bool GetNetworkDataFromAction(EntityNetworkData data, PlayVibrationV3 action) {
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, PlayVibrationV3 action) {
        if (!EffectReplay.ShouldReplay(data, action) || ObjectPool.IsCreatingPool) {
            return;
        }

        if (!TryGetVibrationAsset(action.vibrationDataAsset, out var vibration)) {
            EffectReplay.LogReplayed(action, "skipped_no_data");
            return;
        }

        var motors = GetVibrationMotors(action.motors, vibration.GamepadVibration != null);
        var tag = action.tag?.Value ?? "";

        ReplayVibration(
            action,
            loop => VibrationManager.PlayVibrationClipOneShot(vibration, new VibrationTarget(motors), loop, tag),
            0f,
            FloatValue(action.loopTime),
            BoolValue(action.loopAuto),
            BoolValue(action.stopOnStateExit)
        );
    }

    #endregion

    #region PlayVibrationV4

    private static bool GetNetworkDataFromAction(EntityNetworkData data, PlayVibrationV4 action) {
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, PlayVibrationV4 action) {
        if (!EffectReplay.ShouldReplay(data, action) || ObjectPool.IsCreatingPool) {
            return;
        }

        if (!TryGetVibrationAsset(action.vibrationDataAsset, out var vibration)) {
            EffectReplay.LogReplayed(action, "skipped_no_data");
            return;
        }

        var motors = GetVibrationMotors(action.motors, vibration.GamepadVibration != null);
        var tag = action.tag?.Value ?? "";
        var strength = action.strength;
        var loop = BoolValue(action.loop);

        ReplayVibration(
            action,
            _ => {
                var emission = VibrationManager.PlayVibrationClipOneShot(vibration, new VibrationTarget(motors), loop, tag);
                if (strength != null && !strength.IsNone) {
                    emission?.SetStrength(strength.Value);
                }

                return emission;
            },
            0f,
            0f,
            loop,
            BoolValue(action.stopOnStateExit)
        );
    }

    #endregion

    #region StopVibration

    private static bool GetNetworkDataFromAction(EntityNetworkData data, StopVibration action) {
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, StopVibration action) {
        if (!EffectReplay.ShouldReplay(data, action)) {
            return;
        }

        // The tag field of this action is private, so it stops everything that the replays started, never the
        // vibrations of the local player
        StopReplayedVibrations(null);
        EffectReplay.LogReplayed(action, "replayed");
    }

    #endregion

    #region StopVibrationV2

    private static bool GetNetworkDataFromAction(EntityNetworkData data, StopVibrationV2 action) {
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, StopVibrationV2 action) {
        if (!EffectReplay.ShouldReplay(data, action)) {
            return;
        }

        var tag = action.tag == null || action.tag.IsNone ? null : action.tag.Value;
        var fade = FloatValue(action.fadeTime);
        if (fade > 0f) {
            var targets = new List<VibrationEmission>();
            foreach (var emission in EffectReplay.ReplayedEmissions) {
                if (emission != null && emission.IsPlaying && (string.IsNullOrEmpty(tag) || emission.Tag == tag)) {
                    targets.Add(emission);
                }
            }

            IEnumerator Fade() {
                var t = 0f;
                while (t < 1f) {
                    t += Time.deltaTime / fade;
                    var strength = Mathf.Clamp01(1f - t);
                    foreach (var emission in targets) {
                        if (emission != null && emission.IsPlaying) {
                            emission.SetStrength(strength);
                        }
                    }

                    yield return null;
                }

                foreach (var emission in targets) {
                    emission?.Stop();
                }
            }

            MonoBehaviourUtil.Instance.StartCoroutine(Fade());
        } else {
            StopReplayedVibrations(tag);
        }

        EffectReplay.LogReplayed(action, "replayed", tag);
    }

    #endregion

    /// <summary>
    /// Stop the vibrations that replays started, optionally only those with the given tag.
    /// </summary>
    private static void StopReplayedVibrations(string tag) {
        var list = EffectReplay.ReplayedEmissions;
        for (var i = list.Count - 1; i >= 0; i--) {
            var emission = list[i];
            if (emission == null || !emission.IsPlaying) {
                list.RemoveAt(i);
                continue;
            }

            if (string.IsNullOrEmpty(tag) || emission.Tag == tag) {
                emission.Stop();
                list.RemoveAt(i);
            }
        }
    }

    #endregion
}
