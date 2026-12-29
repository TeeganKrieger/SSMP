// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Reflection;
using HutongGames.PlayMaker;
using MonoMod.RuntimeDetour;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client;

/// <summary>
/// What a hit of another player makes on this screen beside his attack: the white flash of the enemy, the sparks, blood
/// and other effects at the enemy, camera shake and hit stop. The effects and the flash follow "Others in boss fights"
/// as <see cref="OtherPlayersFade"/> gives it, shake and hit stop are left out while it is below 100. Who hit is known
/// from the source of the hit, which is part of a copy of another player's attack.
///
/// Own hits are not touched. Neither is what the enemy does in answer to a hit: its FSMs run outside of this, so their
/// attacks and warnings stay as they are.
/// </summary>
internal static class HitEffectFade {
    private static readonly List<Hook> Hooks = [];

    /// <summary>How solid the effects of the hit that is being processed are, 1 outside of another player's hit.</summary>
    private static float _factor = 1f;

    /// <summary>What the hit that is being processed has spawned.</summary>
    private static readonly List<GameObject> Spawned = [];

    private static readonly RateLimitedEventLog Faded = new("others_hit_faded", 5);

    private static bool Fading => _factor < 1f;

    public static void Register() {
        if (Hooks.Count > 0) return;

        Add(typeof(HealthManager), "Hit", [typeof(HitInstance)],
            new Func<Func<HealthManager, HitInstance, IHitResponder.HitResponse>, HealthManager, HitInstance,
                IHitResponder.HitResponse>(OnHit));
        Add(typeof(TinkEffect), "Hit", [typeof(HitInstance)],
            new Func<Func<TinkEffect, HitInstance, IHitResponder.HitResponse>, TinkEffect, HitInstance,
                IHitResponder.HitResponse>(OnHit));
        Add(typeof(ObjectPool), "Spawn",
            [typeof(GameObject), typeof(Transform), typeof(Vector3), typeof(Quaternion), typeof(bool)],
            new Func<Func<GameObject, Transform, Vector3, Quaternion, bool, GameObject>, GameObject, Transform, Vector3,
                Quaternion, bool, GameObject>(OnSpawn));
        Add(typeof(SpriteFlash), "FlashEnemyHit", [typeof(Color)],
            new Action<Action<SpriteFlash, Color>, SpriteFlash, Color>(OnFlash));
        Add(typeof(FSMUtility), "SendEventToGameObject", [typeof(GameObject), typeof(FsmEvent), typeof(bool)],
            new Action<Action<GameObject, FsmEvent, bool>, GameObject, FsmEvent, bool>(OnFsmEvent));
        Add(typeof(CameraManagerReference), "DoShake",
            [typeof(ICameraShake), typeof(UnityEngine.Object), typeof(bool), typeof(bool), typeof(bool)],
            new Action<Action<CameraManagerReference, ICameraShake, UnityEngine.Object, bool, bool, bool>,
                CameraManagerReference, ICameraShake, UnityEngine.Object, bool, bool, bool>(OnShake));
        Add(typeof(global::GameManager), "FreezeMoment", [typeof(GlobalEnums.FreezeMomentTypes), typeof(Action)],
            new Action<Action<global::GameManager, GlobalEnums.FreezeMomentTypes, Action>, global::GameManager,
                GlobalEnums.FreezeMomentTypes, Action>(OnFreeze));
    }

    private static void Add(Type type, string name, Type[] parameters, Delegate detour) {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance |
                                   BindingFlags.Static;
        try {
            var method = type.GetMethod(name, flags, null, parameters, null);
            if (method == null) {
                Logger.Error($"Could not hook {type.Name}#{name}: method does not exist");
                return;
            }

            Hooks.Add(new Hook(method, detour));
        } catch (Exception e) {
            Logger.Error($"Could not hook {type.Name}#{name}:\n{e}");
        }
    }

    private static IHitResponder.HitResponse OnHit<T>(
        Func<T, HitInstance, IHitResponder.HitResponse> orig, T self, HitInstance hit
    ) where T : Component {
        var percent = OtherPlayersFade.HitFactor;
        var outer = _factor;
        // An own hit inside of another player's is full
        _factor = percent < 1f && RemoteAttackComponent.IsRemoteAttack(hit.Source) ? percent : 1f;
        var from = Spawned.Count;
        try {
            return orig(self, hit);
        } finally {
            // Here, as colours are set after the spawn (blood)
            if (Fading) Arm(from, self);
            _factor = outer;
        }
    }

    private static void Arm(int from, Component hitObject) {
        var count = 0;
        for (var i = from; i < Spawned.Count; i++) {
            var spawned = Spawned[i];
            // What can hurt is never made fainter
            if (spawned == null || spawned.GetComponentInChildren<DamageHero>(true) != null ||
                spawned.GetComponentInChildren<HealthManager>(true) != null) continue;

            spawned.AddComponentIfNotPresent<RemoteHitEffect>().Arm(_factor);
            count++;
        }

        Spawned.RemoveRange(from, Spawned.Count - from);
        Faded.Log(("object", hitObject.name), ("effects", count), ("factor", _factor));
    }

    private static GameObject OnSpawn(
        Func<GameObject, Transform, Vector3, Quaternion, bool, GameObject> orig,
        GameObject prefab, Transform parent, Vector3 position, Quaternion rotation, bool stealActiveSpawned
    ) {
        var spawned = orig(prefab, parent, position, rotation, stealActiveSpawned);
        if (spawned == null) return spawned!;

        // One that the pool takes while it is still out gets its colours back first
        if (spawned.TryGetComponent<RemoteHitEffect>(out var old) && old.enabled) old.Disarm();
        if (Fading) Spawned.Add(spawned);
        return spawned;
    }

    private static void OnFlash(Action<SpriteFlash, Color> orig, SpriteFlash self, Color color) {
        if (!Fading) {
            orig(self, color);
            return;
        }

        // As the original, with less of the colour
        self.Flash(color, 0.85f * _factor, 0f, 0.07f, 0.05f);
    }

    private static void OnFsmEvent(Action<GameObject, FsmEvent, bool> orig, GameObject go, FsmEvent ev, bool recursive) {
        var held = _factor;
        _factor = 1f;
        try {
            orig(go, ev, recursive);
        } finally {
            _factor = held;
        }
    }

    private static void OnShake(
        Action<CameraManagerReference, ICameraShake, UnityEngine.Object, bool, bool, bool> orig,
        CameraManagerReference self, ICameraShake shake, UnityEngine.Object source, bool doFreeze, bool vibrate,
        bool sendWorldForce
    ) {
        if (!Fading) orig(self, shake, source, doFreeze, vibrate, sendWorldForce);
    }

    private static void OnFreeze(
        Action<global::GameManager, GlobalEnums.FreezeMomentTypes, Action> orig, global::GameManager self,
        GlobalEnums.FreezeMomentTypes type, Action onFinish
    ) {
        if (!Fading) orig(self, type, onFinish);
        else onFinish?.Invoke();
    }

    /// <summary>
    /// On an effect of another player's hit. The objects come from pools that own hits use as well, so all colours go
    /// back as soon as it is switched off.
    /// </summary>
    private sealed class RemoteHitEffect : MonoBehaviour {
        private readonly AlphaFade _fade = new();
        private float _factor = 1f;

        public void Arm(float factor) {
            _factor = factor;
            enabled = true;
            _fade.Apply(gameObject, factor);
        }

        public void Disarm() => enabled = false;

        // After the animators
        private void LateUpdate() => _fade.Apply(gameObject, _factor);

        private void OnDisable() {
            _fade.Restore();
            enabled = false;
        }
    }
}
