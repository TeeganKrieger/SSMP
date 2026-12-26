// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HutongGames.PlayMaker;
using MonoMod.RuntimeDetour;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;
using UnityEngine.SceneManagement;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

#pragma warning disable CS8618 // Non-nullable field must contain a non-null value when exiting constructor.

namespace SSMP.Game.Client.Entity.Action;

/// <summary>
/// Bookkeeping for the camera shake, vibration and particle effects that a client replays for the scene host's FSM
/// actions (see EntityFsmActions.Effects.cs and EntityFsmActions.Particles.cs). Every effect that can outlive the
/// replayed action call (repeating shakes, looping rumble, particles that play while a state is active) is tracked
/// here, so it can be ended when the host leaves the state, when its object dies or is deactivated, on a scene change
/// and when this client becomes the scene host. Also writes the test events that compare host and client.
/// </summary>
internal static class EffectReplay {
    /// <summary>
    /// Safety limit in seconds after which a tracked shake or rumble is ended even if nothing ended it before. No
    /// vanilla repeating or looping effect of an enemy state lasts longer than this.
    /// </summary>
    public const float MaxShakeSeconds = 120f;

    /// <summary>
    /// Kind of effect per action type name. Used for the test events and to decide what is an effect action.
    /// </summary>
    private static readonly Dictionary<string, string> KindByActionType = new() {
        { "DoCameraShake", "camera_shake" },
        { "DoCameraShakeV2", "camera_shake" },
        { "DoCameraShakeV3", "camera_shake" },
        { "DoCameraShakeV4", "camera_shake" },
        { "DoCameraShakeRepeating", "camera_shake_repeating" },
        { "DoCameraShakeRepeatingV2", "camera_shake_repeating" },
        { "CancelCameraShake", "camera_shake_cancel" },
        { "CameraRumbleSequence", "camera_rumble" },
        { "SendCameraShakeWorldForce", "world_force" },
        { "SendCameraShakeWorldForceV2", "world_force" },
        { "TriggerWorldRumble", "world_rumble" },
        { "PlayVibration", "vibration" },
        { "PlayVibrationDelayed", "vibration" },
        { "PlayVibrationV2", "vibration" },
        { "PlayVibrationV3", "vibration" },
        { "PlayVibrationV4", "vibration" },
        { "StopVibration", "vibration_stop" },
        { "StopVibrationV2", "vibration_stop" },
        { "ParticleSystemPlay", "particle" },
        { "PlayParticleEffectsInState", "particle" },
        { "PlayParticleEmitterBool", "particle" },
        { "PlayParticleEmitterChildren", "particle" },
        { "PlayParticleEmitterChildrenConditional", "particle" },
        { "PlayParticleEmitterConditional", "particle" },
        { "PlayParticleEmitterInStateV2", "particle" },
        { "PlayParticleSystemPool", "particle" },
        { "StopParticleEmittersInChildren", "particle_stop" },
        { "StopParticleEmittersInChildrenV2", "particle_stop" },
        { "StopParticleSystemPool", "particle_stop" },
        { "StopPlayParticleEffectsInChildren", "particle_stop" },
        { "SetParticleEmissionChildren", "particle_setting" },
        { "SetParticleEmissionTemp", "particle_setting" },
        { "SetParticleColour", "particle_setting" },
        { "SetParticleForceOverTime", "particle_setting" },
        { "SetParticleMaterial", "particle_setting" },
        { "SetParticleEmitterUVFlip", "particle_setting" },
        // Handled before this change
        { "SetParticleEmission", "particle_setting" },
        { "SetParticleEmissionRate", "particle_setting" },
        { "SetParticleEmissionSpeed", "particle_setting" },
        { "PlayParticleEmitter", "particle" },
        { "PlayParticleEmitterInState", "particle" },
        { "StopParticleEmitter", "particle_stop" },
        { "StopParticleEmitterOnExit", "particle_stop" },
        { "FlipScaleOnExit", "flip" },
        { "LoopAudioClipInState", "sound" },
        { "AudioPlayInStateConditional", "sound" },
        { "PlayAudioEvent", "sound" },
        { "PlayAudioEventRandom", "sound" },
        { "AudioPlayRandomVoice", "sound" },
        { "AudioPlayRandomVoiceFromTable", "sound" },
        { "AudioPlayRandomVoiceFromTableV2", "sound" },
        { "PlayRandomAudioClipTable", "sound" },
        { "PlayRandomAudioClipTableV2", "sound" },
        { "PlayRandomAudioClipTableV3", "sound" },
        { "SetRandomAudioClipFromTable", "sound" },
        { "AudioPlayV2", "sound" },
        { "AudioPlaySimpleV2", "sound" },
        { "AudioPlayRandomSingle", "sound" },
        { "AudioPlayerOneShotSingleV2", "sound" },
        { "AudioStopV2", "sound_stop" },
        { "FadeAudio", "sound_fade" },
        { "StartRoarEmitter", "roar" },
        { "StartRoarEmitterV2", "roar" },
        { "StopRoarEmitter", "roar_stop" },
        { "ScreenFlash", "screen_flash" },
        { "SimulateDeath", "death_effects" },
        { "SimulateDeathV2", "death_effects" },
        { "SimulateDeathNoCorpse", "death_effects" },
        { "Tk2dSpriteSetColor", "tint" },
        { "Tk2dSpriteTweenColor", "tint" },
        { "SetSpriteColor", "tint" },
        { "SetSpriteRendererSprite", "sprite" },
        { "EaseSpriteColor", "tint" },
        { "ObjectJitter", "jitter" },
        { "ObjectJitterLocal", "jitter" },
        { "FadeNestedFadeGroup", "fade_group" },
        { "FadeGroupDown", "fade_group" },
        { "RendererFloatRamp", "renderer_ramp" },
        { "CharacterAmbientLightLerp", "tint" },
        { "DoSpriteFlash", "sprite_flash" },
        { "SetDarknessLevel", "darkness" },
        { "SetAudioSource", "sound_setting" },
        { "ScreenFader", "screen_fade" },
        { "AudioPlayRandomVoiceFromTableBool", "sound" },
        { "PlayAudioEventRandomBool", "sound" },
        { "PlayEnemySingAudio", "sound" },
        { "AudioPause", "sound_stop" },
        { "SetAudioLoop", "sound_setting" },
        { "RandomiseAudioPosition", "sound_setting" },
        { "FadeAudioV2", "sound_fade" },
        { "ActivateWorldRumble", "world_rumble" },
        { "ObjectJitterOnRender", "jitter" },
        { "Tk2dPlayAnimationDelay", "animation" }
    };

    /// <summary>
    /// A replayed effect that has to be ended again.
    /// </summary>
    public class Tracked {
        public FsmStateAction Action;
        public string Kind;
        public string Name;
        public GameObject? Owner;
        public HealthManager? Health;
        public float Started;
        /// <summary>Time (unscaled) at which the effect is ended by the safety limit, or 0 for none.</summary>
        public float Deadline;
        public Coroutine? Routine;
        public bool Ended;

        /// <summary>Ends the effect. Gets the reason (state_exit, owner_gone, ...).</summary>
        public System.Action<string>? Stop;

        /// <summary>Checked every frame: a reason to end the effect early, or null.</summary>
        public System.Func<string?>? Abort;

        /// <summary>Called once when the effect ended, to forget the state exit registration.</summary>
        public System.Action? OnEnded;

        /// <summary>
        /// Ends the effect (once).
        /// </summary>
        public void End(string reason) {
            if (Ended) {
                return;
            }

            Ended = true;
            Active.Remove(this);
            if (Routine != null && MonoBehaviourUtil.Instance != null) {
                MonoBehaviourUtil.Instance.StopCoroutine(Routine);
            }

            Routine = null;

            try {
                Stop?.Invoke(reason);
            } catch (Exception e) {
                Logger.Warn($"Effect '{Name}' threw while ending ({reason}): {e.Message}");
            }

            try {
                OnEnded?.Invoke();
            } catch (Exception) {
                // Nothing to do
            }

            EndedLog.Log(
                ("kind", Kind),
                ("action", Name),
                ("reason", reason),
                ("object", Owner == null ? null : Owner.name),
                ("ageMs", (int) ((Time.unscaledTime - Started) * 1000f)),
                ("seq", ++_endedCount)
            );

            if (Active.Count == 0) {
                UpdateSubscription();
            }
        }
    }

    private static readonly List<Tracked> Active = [];
    private static bool _subscribed;
    private static bool _registered;
    private static int _sentCount;
    private static int _replayedCount;
    private static int _endedCount;

    /// <summary>
    /// The number of replays that are executing right now. Camera and vibration hooks report the effects they see
    /// as replayed when this is above zero.
    /// </summary>
    private static int _replayDepth;

    /// <summary>
    /// Vibration emissions that were started by a replay, so a replayed stop action only touches those and never the
    /// local player's own vibrations.
    /// </summary>
    public static readonly List<VibrationEmission> ReplayedEmissions = [];

    private static Hook? _shakeHook;
    private static Hook? _vibrationHook;

    private static readonly RateLimitedEventLog SentLog = new("effect_sent", 20);
    private static readonly RateLimitedEventLog ReplayedLog = new("effect_replayed", 20);
    private static readonly RateLimitedEventLog EndedLog = new("effect_stopped", 20);
    private static readonly RateLimitedEventLog ShakeLog = new("camera_shake_started", 20);
    private static readonly RateLimitedEventLog VibrationLog = new("vibration_started", 20);

    /// <summary>
    /// Whether a replay is executing.
    /// </summary>
    public static bool InReplay => _replayDepth > 0;

    /// <summary>
    /// Run the given replay and mark effects started by it as replayed for the test events.
    /// </summary>
    public static void Replaying(System.Action action) {
        _replayDepth++;
        try {
            action();
        } finally {
            _replayDepth--;
        }
    }

    /// <summary>
    /// Get the kind of effect of an action, or null if the action is not an effect action.
    /// </summary>
    public static string? GetKind(FsmStateAction action) {
        return KindByActionType.TryGetValue(action.GetType().Name, out var kind) ? kind : null;
    }

    /// <summary>
    /// Register the hooks and callbacks.
    /// </summary>
    public static void Register() {
        if (_registered) {
            return;
        }

        _registered = true;
        SSMP.Util.SceneEvents.ActiveSceneChanged += OnSceneChanged;

        try {
            _shakeHook = new Hook(
                typeof(CameraShakeManager).GetMethod(
                    nameof(CameraShakeManager.DoShake),
                    BindingFlags.Public | BindingFlags.Instance
                ),
                OnShakeManagerDoShake
            );
        } catch (Exception e) {
            Logger.Warn($"Could not hook CameraShakeManager.DoShake (test events only): {e.Message}");
        }

        try {
            _vibrationHook = new Hook(
                typeof(VibrationManager).GetMethod(
                    nameof(VibrationManager.PlayVibrationClipOneShot),
                    BindingFlags.Public | BindingFlags.Static,
                    null,
                    [typeof(VibrationData), typeof(VibrationTarget?), typeof(bool), typeof(string), typeof(bool)],
                    null
                ),
                OnPlayVibration
            );
        } catch (Exception e) {
            Logger.Warn($"Could not hook VibrationManager.PlayVibrationClipOneShot (test events only): {e.Message}");
        }
    }

    /// <summary>
    /// Deregister the hooks and callbacks and end everything that is running.
    /// </summary>
    public static void Deregister() {
        if (!_registered) {
            return;
        }

        _registered = false;
        SSMP.Util.SceneEvents.ActiveSceneChanged -= OnSceneChanged;
        StopAll("disconnect");

        _shakeHook?.Dispose();
        _shakeHook = null;
        _vibrationHook?.Dispose();
        _vibrationHook = null;
    }

    private static void OnSceneChanged(Scene oldScene, Scene newScene) {
        StopAll("scene_change");
    }

    /// <summary>
    /// Ends all running replayed effects (scene change, this client became the scene host, disconnect).
    /// </summary>
    public static void StopAll(string reason) {
        for (var i = Active.Count - 1; i >= 0; i--) {
            if (i < Active.Count) {
                Active[i].End(reason);
            }
        }

        ReplayedEmissions.Clear();
    }

    /// <summary>
    /// Ends the running replayed effects of the given object (the entity is destroyed).
    /// </summary>
    public static void StopFor(GameObject? owner, string reason) {
        if (owner == null) {
            return;
        }

        for (var i = Active.Count - 1; i >= 0; i--) {
            if (i < Active.Count && Active[i].Owner == owner) {
                Active[i].End(reason);
            }
        }
    }

    /// <summary>
    /// Whether the action should be replayed on this client: real network data, and the FSM of the action is not
    /// running on its own (a local-FSM entity produces its effects itself, replaying would double them).
    /// </summary>
    public static bool ShouldReplay(EntityNetworkData? data, FsmStateAction action) {
        if (data == null || action.Fsm == null) {
            return false;
        }

        var component = action.Fsm.FsmComponent;
        if (component != null && component.enabled && action.Fsm.ActiveState != null) {
            LogReplayed(action, "skipped_local_fsm");
            return false;
        }

        return true;
    }

    /// <summary>
    /// Start tracking an effect. A previous effect of the same action instance is ended first (the host entered the
    /// same state again).
    /// </summary>
    public static Tracked Add(FsmStateAction action, float maxSeconds, System.Action<string> stop) {
        for (var i = Active.Count - 1; i >= 0; i--) {
            if (Active[i].Action == action) {
                Active[i].End("restarted");
            }
        }

        var owner = action.Fsm?.GameObject;
        // An effect of a death state starts on a dead object and must not be ended by that death
        var health = owner == null ? null : owner.GetComponent<HealthManager>();
        if (health != null && health.isDead) {
            health = null;
        }

        var tracked = new Tracked {
            Action = action,
            Kind = GetKind(action) ?? "effect",
            Name = action.GetType().Name,
            Owner = owner,
            Health = health,
            Started = Time.unscaledTime,
            Deadline = maxSeconds > 0f ? Time.unscaledTime + maxSeconds : 0f,
            Stop = stop
        };
        Active.Add(tracked);
        UpdateSubscription();
        return tracked;
    }

    /// <summary>
    /// Start a coroutine that belongs to a tracked effect.
    /// </summary>
    public static void StartRoutine(Tracked tracked, IEnumerator routine) {
        if (MonoBehaviourUtil.Instance != null) {
            tracked.Routine = MonoBehaviourUtil.Instance.StartCoroutine(routine);
        }
    }

    private static void UpdateSubscription() {
        if (MonoBehaviourUtil.Instance == null) {
            return;
        }

        if (Active.Count > 0 && !_subscribed) {
            MonoBehaviourUtil.Instance.OnUpdateEvent += OnUpdate;
            _subscribed = true;
        } else if (Active.Count == 0 && _subscribed) {
            MonoBehaviourUtil.Instance.OnUpdateEvent -= OnUpdate;
            _subscribed = false;
        }
    }

    /// <summary>
    /// Checks the tracked effects: the owner must still exist, be active and alive, and the safety limit must not
    /// have passed.
    /// </summary>
    private static void OnUpdate() {
        var now = Time.unscaledTime;
        for (var i = Active.Count - 1; i >= 0; i--) {
            if (i >= Active.Count) {
                continue;
            }

            var tracked = Active[i];
            string? reason = null;
            if (tracked.Owner == null) {
                reason = "owner_gone";
            } else if (!tracked.Owner.activeInHierarchy) {
                reason = "owner_inactive";
            } else if (tracked.Health != null && tracked.Health.isDead) {
                reason = "owner_dead";
            } else if (tracked.Deadline > 0f && now > tracked.Deadline) {
                reason = "timeout";
            } else if (tracked.Abort != null) {
                reason = tracked.Abort();
            }

            if (reason != null) {
                tracked.End(reason);
            }
        }
    }

    /// <summary>
    /// Test event on the scene host: the effect action was sent to the clients.
    /// </summary>
    public static void LogSent(FsmStateAction action, ushort entityId) {
        var kind = GetKind(action);
        if (kind == null) {
            return;
        }

        SentLog.Log(
            ("kind", kind),
            ("action", action.GetType().Name),
            ("entity", entityId),
            ("fsm", action.Fsm?.Name),
            ("state", action.State?.Name),
            ("object", action.Fsm?.GameObject == null ? null : action.Fsm.GameObject.name),
            ("seq", ++_sentCount)
        );
    }

    /// <summary>
    /// Test event on a client: what the replay of an effect action did. The outcome is "replayed" or
    /// "skipped_<reason>".
    /// </summary>
    public static void LogReplayed(FsmStateAction action, string outcome, string? detail = null) {
        var kind = GetKind(action) ?? "effect";
        ReplayedLog.Log(
            ("kind", kind),
            ("action", action.GetType().Name),
            ("outcome", outcome),
            ("detail", detail),
            ("fsm", action.Fsm?.Name),
            ("state", action.State?.Name),
            ("object", action.Fsm?.GameObject == null ? null : action.Fsm.GameObject.name),
            ("seq", ++_replayedCount)
        );
    }

    /// <summary>
    /// Test event hook: every shake that a camera manager starts, whatever its source, so a test can compare the
    /// shakes of the scene host and a client.
    /// </summary>
    private static void OnShakeManagerDoShake(
        System.Action<CameraShakeManager, ICameraShake, Object, bool, bool, bool> orig,
        CameraShakeManager self,
        ICameraShake shake,
        Object source,
        bool doFreeze,
        bool vibrate,
        bool sendWorldForce
    ) {
        orig(self, shake, source, doFreeze, vibrate, sendWorldForce);

        try {
            var profile = shake as Object;
            ShakeLog.Log(
                ("profile", profile == null ? shake?.GetType().Name : profile.name),
                ("source", source == null ? null : source.name),
                ("sourceType", source == null ? null : source.GetType().Name),
                ("freeze", doFreeze),
                ("vibrate", vibrate),
                ("canFinish", shake?.CanFinish),
                ("replayed", InReplay)
            );
        } catch (Exception) {
            // Test event only
        }
    }

    /// <summary>
    /// Test event hook: every vibration that is started.
    /// </summary>
    private static VibrationEmission OnPlayVibration(
        System.Func<VibrationData, VibrationTarget?, bool, string, bool, VibrationEmission> orig,
        VibrationData data,
        VibrationTarget? target,
        bool isLooping,
        string tag,
        bool isRealtime
    ) {
        var emission = orig(data, target, isLooping, tag, isRealtime);

        try {
            string? name = null;
            if (data.GamepadVibration != null) {
                name = data.GamepadVibration.name;
            } else if (data.HighFidelityVibration != null) {
                name = data.HighFidelityVibration.name;
            } else {
                name = data.LowFidelityVibration.ToString();
            }

            VibrationLog.Log(
                ("data", name),
                ("tag", tag),
                ("loop", isLooping),
                ("replayed", InReplay)
            );
        } catch (Exception) {
            // Test event only
        }

        return emission;
    }
}
