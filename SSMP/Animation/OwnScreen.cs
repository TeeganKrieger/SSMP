using System;
using System.Collections.Generic;
using System.Reflection;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using MonoMod.RuntimeDetour;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Animation;

/// <summary>
/// The hero's own effects are made for the screen and the controller of who plays him: tints and vignettes, camera
/// shakes, hit stop, vibration, the audio mix. On a copy for another player all of that is left out, and only what is
/// seen in the world at that player stays.
/// </summary>
internal static class OwnScreen {
    /// <summary>
    /// The components that act on the local screen, controller or audio mix.
    /// </summary>
    private static readonly Type?[] Components = [
        Find("CameraControlAnimationEvents"), Find("CameraShakeOnEnable"), Find("CameraShakeWhileEnabled"),
        Find("CameraShakeAnimator"), Find("FreezeMomentOnEnable"), Find("VibrationPlayer"),
        Find("ScreenFlashAnimator"), Find("SnapshotOnActivation")
    ];

    /// <summary>
    /// FSM actions that act on the local screen, controller, audio mix or hero.
    /// </summary>
    private static readonly HashSet<string> Actions = [
        "DoCameraShake", "DoCameraShakeV2", "DoCameraShakeV3", "DoCameraShakeV4", "DoCameraShakeRepeating",
        "DoCameraShakeRepeatingV2", "CameraRumbleSequence", "FreezeMoment", "FreezeMomentV2", "ScreenFlash",
        "ScreenFlashBomb", "ScreenFlashLifeblood", "ScreenFlashTrobbio", "PlayVibration", "PlayVibrationDelayed",
        "PlayVibrationV2", "PlayVibrationV3", "PlayVibrationV4", "DeviceVibrate", "DeviceShakeEvent",
        "AddStatusVignetteStatus", "AddTempStatusVignette", "SetFrostVignette", "FadeHeroLightAlpha",
        "ScreenFaderAlpha", "ScreenFader", "ScreenFaderCurveWait", "ScreenFaderPreset", "CameraFadeIn",
        "CameraFadeInWithDelay", "CameraFadeOut", "CameraFreezeInPlace", "DrawFullscreenColor",
        "TransitionToAudioSnapshot"
    ];

    private static readonly List<Hook> Hooks = [];

    /// <summary>
    /// Copies of what the FSM of a copy spawns, by the instance id of the original.
    /// </summary>
    private static readonly Dictionary<int, GameObject> Templates = new();

    private static readonly HashSet<string> Logged = [];

    /// <summary>
    /// Take everything off a copy that would act on the local screen or controller. Safe to call again.
    /// </summary>
    /// <param name="copy">The copy of an object of the hero.</param>
    public static void Strip(GameObject copy) {
        foreach (var type in Components) {
            if (type == null) continue;

            foreach (var component in copy.GetComponentsInChildren(type, true)) {
                Log(type.Name, component.name);
                // Kept and switched off: its animation events would log an error without a receiver
                if (component is CameraControlAnimationEvents events) {
                    events.IsActive = false;
                } else {
                    Object.DestroyImmediate(component);
                }
            }
        }

        if (copy.GetComponentInChildren<SpriteRenderer>(true) != null) {
            copy.AddComponentIfNotPresent<Guard>().Check();
        }
    }

    /// <summary>
    /// Register the hooks on the FSM actions of copies.
    /// </summary>
    public static void Register() {
        Deregister();

        var hooked = new HashSet<RuntimeMethodHandle>();
        foreach (var assembly in new HashSet<Assembly> { typeof(RandomFloat).Assembly, typeof(HeroController).Assembly }) {
            foreach (var type in assembly.GetTypes()) {
                if (!type.IsSubclassOf(typeof(FsmStateAction))) continue;

                if (Actions.Contains(type.Name)) {
                    Add(type, OnScreenAction, hooked);
                } else if (type.Name is "SendEventByName" or "SendEventByNameV2") {
                    Add(type, OnSendEvent, hooked);
                } else if (type.Name == "SpawnObjectFromGlobalPool") {
                    Add(type, OnSpawn, hooked);
                }
            }
        }
    }

    /// <summary>
    /// Remove the hooks.
    /// </summary>
    public static void Deregister() {
        foreach (var hook in Hooks) {
            hook.Dispose();
        }

        Hooks.Clear();
    }

    private static Type? Find(string name) => typeof(HeroController).Assembly.GetType(name);

    private static void Add(
        Type type,
        Action<Action<FsmStateAction>, FsmStateAction> detour,
        HashSet<RuntimeMethodHandle> hooked
    ) {
        var method = type.GetMethod("OnEnter", BindingFlags.Public | BindingFlags.Instance);
        // Inherited methods are hooked once
        if (method == null || method.IsAbstract || !hooked.Add(method.MethodHandle)) return;

        try {
            Hooks.Add(new Hook(method, detour));
        } catch (Exception e) {
            Logger.Error($"Could not hook {type.Name}.OnEnter:\n{e}");
        }
    }

    private static bool OnCopy(FsmStateAction action) =>
        action.Fsm != null && RemoteAttackComponent.IsRemoteAttack(action.Fsm.GameObject);

    private static void OnScreenAction(Action<FsmStateAction> orig, FsmStateAction self) {
        // An inherited OnEnter is shared with actions that are not listed
        if (!Actions.Contains(self.GetType().Name) || !OnCopy(self)) {
            orig(self);
            return;
        }

        Log(self.GetType().Name, self.Fsm.GameObject.name);
        self.Finish();
    }

    private static void OnSendEvent(Action<FsmStateAction> orig, FsmStateAction self) {
        var sent = self switch {
            SendEventByName send => send.sendEvent?.Value,
            SendEventByNameV2 send => send.sendEvent?.Value,
            _ => null
        };

        // The shakes that are sent to the camera by name, like 'EnemyKillShake'
        if (sent == null || !(sent.EndsWith("Shake") || sent.EndsWith("Rumble")) || !OnCopy(self)) {
            orig(self);
            return;
        }

        Log(sent, self.Fsm.GameObject.name);
        self.Finish();
    }

    /// <summary>
    /// What a copy spawns, like the explosion of a thrown bomb, comes from a copy of its own. The pool of the original
    /// is the one the local hero's attacks come from, so it cannot be changed.
    /// </summary>
    private static void OnSpawn(Action<FsmStateAction> orig, FsmStateAction self) {
        if (self is not SpawnObjectFromGlobalPool spawn || !OnCopy(self) || spawn.gameObject?.Value == null) {
            orig(self);
            return;
        }

        var original = spawn.gameObject;
        var template = Template(original.Value);
        spawn.gameObject = new FsmGameObject { Value = template };
        try {
            orig(self);
        } finally {
            spawn.gameObject = original;
        }

        // The handlers that undo its damage to enemies are not copied from the template with it
        if (spawn.storeObject?.Value is { } spawned && spawned != null) {
            DamageAnimationEffect.FixRemoteAttack(spawned);
        }
    }

    private static GameObject Template(GameObject original) {
        // Already a copy
        if (original.GetComponent<RemoteAttackComponent>() != null) return original;
        if (Templates.TryGetValue(original.GetInstanceID(), out var cached) && cached != null) return cached;

        // Under an inactive holder nothing of it runs before it is stripped
        var holder = new GameObject("Remote Template");
        holder.SetActive(false);

        var copy = Object.Instantiate(original, holder.transform);
        copy.name = "REMOTE " + original.name.ToUpperInvariant();
        DamageAnimationEffect.FixRemoteAttack(copy);
        foreach (var limiter in copy.GetComponentsInChildren<ToolItemLimiter>(true)) {
            Object.DestroyImmediate(limiter);
        }

        copy.SetActive(false);
        copy.transform.SetParent(null, false);
        Object.DontDestroyOnLoad(copy);
        Object.Destroy(holder);

        Templates[original.GetInstanceID()] = copy;
        return copy;
    }

    private static void Log(string what, string on) {
        if (Logged.Add(what + "|" + on)) {
            TestEventLog.Log("remote_own_screen_removed", ("what", what), ("object", on));
        }
    }

    /// <summary>
    /// Keeps the sprites of a copy that cover the screen from being drawn: vignettes, faders and huge tints, also
    /// those that only an animation makes huge.
    /// </summary>
    private sealed class Guard : MonoBehaviour {
        /// <summary>
        /// World units in both directions. The screen is about 29 by 16.
        /// </summary>
        private const float ScreenSize = 30f;

        private SpriteRenderer[]? _renderers;

        public void Check() {
            _renderers ??= GetComponentsInChildren<SpriteRenderer>(true);
            foreach (var renderer in _renderers) {
                if (renderer == null || renderer.sprite == null) continue;

                var size = Vector3.Scale(renderer.sprite.bounds.size, renderer.transform.lossyScale);
                if (renderer.name.IndexOf("vignette", StringComparison.OrdinalIgnoreCase) < 0 &&
                    renderer.sprite.name != "white_fader" &&
                    (Mathf.Abs(size.x) < ScreenSize || Mathf.Abs(size.y) < ScreenSize)) {
                    continue;
                }

                Log("sprite " + renderer.sprite.name, renderer.name);
                renderer.sprite = null;
            }
        }

        // After the animators
        private void LateUpdate() => Check();
    }
}
