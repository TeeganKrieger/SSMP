// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Reflection;
using MonoMod.RuntimeDetour;
using SSMP.Util;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SSMP.Animation.Effects.Tools;

/// <summary>
/// The Cogfly of another player. The game's flier follows the local hero and reacts to what happens to it, so these
/// parts are redirected to the figure of the thrower or switched off for the copies.
/// </summary>
internal class RemoteFlier : MonoBehaviour {
    private static readonly List<RemoteFlier> Fliers = [];

    private static readonly List<Hook> Hooks = [];

    /// <summary>How often the own fliers are counted.</summary>
    private const float CountSeconds = 0.5f;

    private static float _nextCount;
    private static int _ownCount;

    /// <summary>
    /// The figure of the player who threw this flier.
    /// </summary>
    private GameObject? _owner;

    private Scene _scene;

    /// <summary>
    /// Make a freshly spawned copy of a flier belong to the given player.
    /// </summary>
    public static void Attach(GameObject flier, GameObject owner) {
        var component = flier.AddComponentIfNotPresent<RemoteFlier>();
        component._owner = owner;
        component._scene = SceneManager.GetActiveScene();
        if (!Fliers.Contains(component)) Fliers.Add(component);

        TestEventLog.Log("remote_flier", ("action", "attached"));
    }

    /// <summary>
    /// Report when the own hero has fewer fliers than before. A flier ends for reasons that a copy does not know of,
    /// such as another tool being equipped or the hits it took.
    /// </summary>
    /// <param name="send">Sends the number that is left.</param>
    public static void Tick(Action<byte> send) {
        if (Time.unscaledTime < _nextCount) return;
        _nextCount = Time.unscaledTime + CountSeconds;

        var count = 0;
        foreach (var flier in FindObjectsByType<ClockworkHatchling>(FindObjectsSortMode.None)) {
            if (flier.isActiveAndEnabled && !IsRemote(flier) && flier.hpCurrent > 0 && !flier.willBreak &&
                !flier.isClearingEffects) {
                count++;
            }
        }

        if (count < _ownCount) {
            TestEventLog.Log("own_fliers_left", ("count", count));
            send((byte) count);
        }

        _ownCount = count;
    }

    /// <summary>Take away the copies of a player beyond the number that player still has, the oldest first.</summary>
    public static void Keep(GameObject owner, int count) {
        var copies = Fliers.FindAll(flier => flier && flier._owner == owner);
        for (var i = 0; i < copies.Count - count; i++) {
            copies[i].Away("thrower_has_fewer");
        }
    }

    /// <summary>
    /// Take away the fliers of a player.
    /// </summary>
    public static void Remove(GameObject owner, string reason) {
        for (var i = Fliers.Count - 1; i >= 0; i--) {
            var flier = Fliers[i];
            if (flier && flier._owner == owner) flier.Away(reason);
        }
    }

    private void OnDisable() => Fliers.Remove(this);

    private void Update() {
        if (!_owner || !_owner!.activeInHierarchy) {
            Away("owner_gone");
        } else if (_scene != SceneManager.GetActiveScene()) {
            Away("scene");
        }
    }

    private void Away(string reason) {
        Fliers.Remove(this);
        _owner = null;
        TestEventLog.Log("remote_flier", ("action", "removed"), ("reason", reason));
        gameObject.Recycle();
    }

    private static bool IsRemote(ClockworkHatchling flier) => flier.TryGetComponent<RemoteFlier>(out _);

    public static void Register() {
        Add(
            nameof(ClockworkHatchling.DoChase),
            (Action<Action<ClockworkHatchling, Transform, float, float, float, float, float, Vector2>,
                ClockworkHatchling, Transform, float, float, float, float, float, Vector2>) ((orig, self, target,
                distance, speed, acceleration, radius, deceleration, offset) => {
                var hero = HeroController.SilentInstance;
                if (self.TryGetComponent<RemoteFlier>(out var remote) && remote._owner && hero &&
                    target == hero!.transform) {
                    target = remote._owner!.transform;
                }

                orig(self, target, distance, speed, acceleration, radius, deceleration, offset);
            })
        );
        Add(
            nameof(ClockworkHatchling.GetHeroDistance),
            (Func<Func<ClockworkHatchling, float>, ClockworkHatchling, float>) ((orig, self) =>
                self.TryGetComponent<RemoteFlier>(out var remote) && remote._owner
                    ? Vector2.Distance(self.transform.position, remote._owner!.transform.position)
                    : orig(self))
        );

        // What the local hero does is nothing to the flier of another player
        Skip(nameof(ClockworkHatchling.OnEquippedStateChanged));
        Skip(nameof(ClockworkHatchling.OnHeroLeavingScene));
        Skip(nameof(ClockworkHatchling.FsmBenchRestStart));
        Skip(nameof(ClockworkHatchling.FsmBenchRestEnd));
        Skip(nameof(ClockworkHatchling.FsmHazardReload));
        Skip(nameof(ClockworkHatchling.ClearEffects));
        SkipWithFlag(nameof(ClockworkHatchling.OnPreHeroInPosition));
        SkipWithFlag(nameof(ClockworkHatchling.OnHeroInPosition));

        Add(
            nameof(ClockworkHatchling.Break),
            (Action<Action<ClockworkHatchling>, ClockworkHatchling>) ((orig, self) => {
                var hero = HeroController.SilentInstance;
                if (IsRemote(self) && hero && hero!.cState.dead) return;
                orig(self);
            })
        );
    }

    public static void Deregister() {
        foreach (var hook in Hooks) hook.Dispose();
        Hooks.Clear();
        Fliers.Clear();
    }

    private static void Skip(string method) => Add(
        method,
        (Action<Action<ClockworkHatchling>, ClockworkHatchling>) ((orig, self) => {
            if (!IsRemote(self)) orig(self);
        })
    );

    private static void SkipWithFlag(string method) => Add(
        method,
        (Action<Action<ClockworkHatchling, bool>, ClockworkHatchling, bool>) ((orig, self, flag) => {
            if (!IsRemote(self)) orig(self, flag);
        })
    );

    /// <summary>
    /// Hook the method of the flier with the parameters that the given hook expects, there are overloads.
    /// </summary>
    private static void Add(string name, Delegate hook) {
        var parameters = hook.Method.GetParameters();
        var types = new Type[parameters.Length - 2];
        for (var i = 0; i < types.Length; i++) {
            types[i] = parameters[i + 2].ParameterType;
        }

        var method = typeof(ClockworkHatchling).GetMethod(
            name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, types, null);
        if (method == null) {
            Logging.Logger.Warn($"ClockworkHatchling has no method '{name}', copies of fliers keep following");
            return;
        }

        Hooks.Add(new Hook(method, hook));
    }
}
