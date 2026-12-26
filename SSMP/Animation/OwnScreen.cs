// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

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

    /// <summary>
    /// The starts of the names of the FSM actions that take objects from the pool.
    /// </summary>
    private static readonly string[] SpawnActions = [
        "SpawnObjectFromGlobalPool", "SpawnRandomObjects", "FlingObjectsFromGlobalPool", "SpawnProjectile"
    ];

    private static readonly List<Hook> Hooks = [];

    /// <summary>
    /// How many spawn actions of copies are running.
    /// </summary>
    private static int _spawningForCopy;

    /// <summary>
    /// Copies of what the FSM of a copy spawns, by the instance id of the original. They outlive the scene, see
    /// <see cref="DropOrphanedTemplates"/>.
    /// </summary>
    private static readonly Dictionary<int, (GameObject Original, GameObject Copy)> Templates = new();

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

        // A rosary shot of another player would leave a rosary to pick up where it breaks
        foreach (var projectile in copy.GetComponentsInChildren<SimpleProjectile>(true)) {
            projectile.spawnFlingOnBreak = null;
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
                    Add(type, "OnEnter", OnScreenAction, hooked);
                } else if (type.Name is "SendEventByName" or "SendEventByNameV2") {
                    Add(type, "OnEnter", OnSendEvent, hooked);
                } else if (type.Name == "CreateObject") {
                    Add(type, "OnEnter", OnCreate, hooked);
                } else if (Array.Exists(SpawnActions, start => type.Name.StartsWith(start))) {
                    // The timed ones spawn while they are updated
                    Add(type, "OnEnter", OnSpawnAction, hooked);
                    Add(type, "OnUpdate", OnSpawnAction, hooked);
                }
            }
        }

        var spawn = typeof(ObjectPool).GetMethod(
            "Spawn", BindingFlags.Public | BindingFlags.Static, null,
            [typeof(GameObject), typeof(Transform), typeof(Vector3), typeof(Quaternion), typeof(bool)], null
        );
        if (spawn == null) {
            Logger.Error("Could not hook ObjectPool.Spawn: method does not exist");
        } else {
            Hooks.Add(new Hook(spawn, OnPoolSpawn));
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
        string name,
        Action<Action<FsmStateAction>, FsmStateAction> detour,
        HashSet<RuntimeMethodHandle> hooked
    ) {
        var method = type.GetMethod(name, BindingFlags.Public | BindingFlags.Instance);
        // Inherited methods are hooked once, and those that every action has not at all
        if (method == null || method.IsAbstract || method.DeclaringType == typeof(FsmStateAction) ||
            !hooked.Add(method.MethodHandle)) return;

        try {
            Hooks.Add(new Hook(method, detour));
        } catch (Exception e) {
            Logger.Error($"Could not hook {type.Name}.{name}:\n{e}");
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
    /// A spawn or fling action of a copy, like the one that throws the explosion of a bomb or the barbs of a shard. All
    /// it takes from the pool while it runs comes from copies, see <see cref="OnPoolSpawn"/>.
    /// </summary>
    private static void OnSpawnAction(Action<FsmStateAction> orig, FsmStateAction self) {
        if (!OnCopy(self)) {
            orig(self);
            return;
        }

        _spawningForCopy++;
        try {
            orig(self);
        } finally {
            _spawningForCopy--;
        }
    }

    /// <summary>
    /// The pool of the original is the one the local hero's attacks come from, so it cannot be changed: what is spawned
    /// for a copy comes from a pool of its own. The handlers that undo its damage to enemies are not copied from the
    /// template with it, nor do they stay on an object that waits in the pool, so they are put on every spawn.
    /// </summary>
    private static GameObject OnPoolSpawn(
        Func<GameObject, Transform, Vector3, Quaternion, bool, GameObject> orig,
        GameObject prefab,
        Transform parent,
        Vector3 position,
        Quaternion rotation,
        bool stealActiveSpawned
    ) {
        if (_spawningForCopy == 0 || prefab == null) {
            return orig(prefab!, parent, position, rotation, stealActiveSpawned);
        }

        var spawned = orig(Template(prefab), parent, position, rotation, stealActiveSpawned);
        if (spawned != null) {
            DamageAnimationEffect.FixRemoteAttack(spawned);
        }

        return spawned!;
    }

    /// <summary>
    /// CreateObject does not use the pool: what it makes is new and can be changed where it is.
    /// </summary>
    private static void OnCreate(Action<FsmStateAction> orig, FsmStateAction self) {
        orig(self);

        if (self is CreateObject create && OnCopy(self) && create.storeObject?.Value is { } created &&
            created != null) {
            DamageAnimationEffect.FixRemoteAttack(created);
        }
    }

    private static GameObject Template(GameObject original) {
        // Already a copy
        if (original.GetComponent<RemoteAttackComponent>() != null) return original;
        if (Templates.TryGetValue(original.GetInstanceID(), out var cached) && cached.Copy != null) return cached.Copy;

        DropOrphanedTemplates();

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

        Templates[original.GetInstanceID()] = (original, copy);
        return copy;
    }

    /// <summary>
    /// The original of a template can be an object of a scene. Once it is gone its id never comes again, and the copy
    /// would stay loaded until the game is closed. One the pool still holds objects of is left until the pool is emptied.
    /// </summary>
    private static void DropOrphanedTemplates() {
        List<int>? orphaned = null;
        foreach (var pair in Templates) {
            var (original, copy) = pair.Value;
            if (original != null) continue;
            if (copy != null && ObjectPool.instance != null && ObjectPool.instance.pooledObjects.ContainsKey(copy)) {
                continue;
            }

            if (copy != null) Object.Destroy(copy);
            (orphaned ??= []).Add(pair.Key);
        }

        if (orphaned == null) return;

        foreach (var id in orphaned) Templates.Remove(id);
        TestEventLog.Log("remote_templates_dropped", ("dropped", orphaned.Count), ("kept", Templates.Count));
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
