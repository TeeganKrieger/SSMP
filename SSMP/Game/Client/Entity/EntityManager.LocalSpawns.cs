// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using HutongGames.PlayMaker.Actions;
using MonoMod.RuntimeDetour;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client.Entity;

/// <summary>
/// Living enemies that a game makes by itself, not through the object pool and not from an entity's FSM. A living
/// enemy exists because the scene host has it: the host announces what its room made or let out, a scene client removes
/// its own.
/// </summary>
internal partial class EntityManager {
    private Hook? _createObjectHook;
    private Hook? _preInstantiateHook;

    /// <summary>
    /// What the room made, decided at the next update at which it is known who runs the scene: a room FSM can start
    /// before the scene change is seen, when the role is still the one of the room before.
    /// </summary>
    private readonly List<(CreateObject Action, GameObject Object, GameObject Prefab)> _undecidedSpawns = [];

    /// <summary>Enemies that were let out, decided like <see cref="_undecidedSpawns"/>.</summary>
    private readonly List<GameObject> _letOut = [];

    /// <summary>
    /// On an enemy that waits switched off for a corpse to let it out (the gnat of a Shellwood goomba). The room scan
    /// finds only those that exist at that moment, and each game's corpse lets out its own.
    /// </summary>
    private class LocalTwin : MonoBehaviour {
        public EntityManager? Manager;

        private void OnEnable() => Manager?.OnLocalTwin(gameObject);
    }

    private void RegisterLocalSpawnHooks() {
        if (MonoBehaviourUtil.Instance != null) MonoBehaviourUtil.Instance.OnUpdateEvent += DecideRoomSpawns;

        _createObjectHook = new Hook(
            typeof(CreateObject).GetMethod(nameof(CreateObject.OnEnter)),
            (Action<Action<CreateObject>, CreateObject>) ((orig, self) => {
                orig(self);
                try {
                    OnCreateObject(self);
                } catch (Exception e) {
                    Logger.Warn($"Exception in CreateObject hook: {e}");
                }
            })
        );

        var awake = typeof(PreInstantiateGameObject).GetMethod(
            "Awake", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic
        );
        if (awake == null) {
            Logger.Warn("No PreInstantiateGameObject.Awake to hook, corpses may let out unsynced enemies");
            return;
        }

        _preInstantiateHook = new Hook(
            awake,
            (Action<Action<PreInstantiateGameObject>, PreInstantiateGameObject>) ((orig, self) => {
                orig(self);
                var made = self.InstantiatedGameObject;
                if (made && IsLivingEnemy(made!)) made!.AddComponent<LocalTwin>().Manager = this;
            })
        );
    }

    private void DeregisterLocalSpawnHooks() {
        if (MonoBehaviourUtil.Instance != null) MonoBehaviourUtil.Instance.OnUpdateEvent -= DecideRoomSpawns;
        _createObjectHook?.Dispose();
        _createObjectHook = null;
        _preInstantiateHook?.Dispose();
        _preInstantiateHook = null;
        _undecidedSpawns.Clear();
        _letOut.Clear();
    }

    private static bool IsLivingEnemy(GameObject gameObject) =>
        gameObject.GetComponent<HealthManager>() && EntityRegistry.TryGetEntry(gameObject, out _);

    private bool IsOfEntity(GameObject gameObject) => _entities.Values.Any(entity =>
        entity.Object.Host != null && gameObject.transform.IsChildOf(entity.Object.Host.transform) ||
        entity.Object.Client != null && gameObject.transform.IsChildOf(entity.Object.Client.transform));

    /// <summary>
    /// A room FSM that made an enemy, such as a broken wasp hive that lets one or two out, each game by its own roll.
    /// Entity FSMs are not handled here: their spawns are hooked as entity actions.
    /// </summary>
    private void OnCreateObject(CreateObject action) {
        if (!_netClient.IsConnected || EntitySpawner.IsSpawning) return;

        var made = action.storeObject?.Value;
        var prefab = action.gameObject?.Value;
        var owner = action.Fsm?.GameObject;
        if (!made || !prefab || !owner || !IsLivingEnemy(made!) || IsOfEntity(owner!)) return;

        _undecidedSpawns.Add((action, made!, prefab!));
    }

    private void DecideRoomSpawns() {
        if (!_sceneRoleDetermined) return;

        // Not at the moment of letting out: it cannot be switched off then, and the corpse has not yet placed and
        // pushed it
        if (_letOut.Count > 0) {
            var letOut = _letOut.ToArray();
            _letOut.Clear();
            foreach (var made in letOut) {
                if (made && made.activeSelf) DecideLetOut(made);
            }
        }

        if (_undecidedSpawns.Count == 0) return;

        foreach (var (action, made, prefab) in _undecidedSpawns) {
            if (made) DecideRoomSpawn(action, made, prefab);
        }

        _undecidedSpawns.Clear();
    }

    private void DecideRoomSpawn(CreateObject action, GameObject made, GameObject prefab) {
        if (_entities.Values.Any(e => e.Object.Host == made || e.Object.Client == made)) return;

        if (IsSceneHost) {
            OnGameObjectSpawned(
                new EntitySpawnDetails {
                    Type = EntitySpawnType.FsmAction,
                    Action = action,
                    GameObject = made,
                    Prefab = prefab,
                    Position = made.transform.position
                }
            );
            return;
        }

        if (!SuppressClientSummons()) return;

        _suppressedClientSpawns++;
        TestEventLog.Log(
            "client_spawn_suppressed",
            ("prefab", prefab.name),
            ("object", made.name),
            ("fsm", action.Fsm?.Name ?? "none"),
            ("fsmObject", action.Fsm?.GameObject ? action.Fsm!.GameObject.name : "none"),
            ("action", nameof(CreateObject)),
            ("total", _suppressedClientSpawns)
        );
        // At the end of the frame, so that the rest of the state still finds it
        Object.Destroy(made);
    }

    /// <summary>
    /// A waiting enemy is let out. On a scene client one that is not synced goes again at once, whether or not the
    /// synced one it doubles is known yet: the scene host decides which living enemies there are.
    /// </summary>
    private void OnLocalTwin(GameObject made) {
        if (!_netClient.IsConnected || IsRegistered(made)) return;

        if (_sceneRoleDetermined && !IsSceneHost) {
            RemoveLocalTwin(made);
        } else {
            _letOut.Add(made);
        }
    }

    /// <summary>
    /// The scene host announces one that the room scan did not find, so that the others have it too.
    /// </summary>
    private void DecideLetOut(GameObject made) {
        if (IsRegistered(made)) return;

        if (!IsSceneHost) {
            RemoveLocalTwin(made);
            return;
        }

        // Registering switches it off and on again: it keeps its state and the push of the corpse
        var fsms = made.GetComponents<PlayMakerFSM>();
        var restart = fsms.Select(fsm => fsm.Fsm.RestartOnEnable).ToArray();
        foreach (var fsm in fsms) fsm.Fsm.RestartOnEnable = false;
        var body = made.GetComponent<Rigidbody2D>();
        var velocity = body ? body.linearVelocity : Vector2.zero;

        try {
            OnGameObjectSpawned(
                new EntitySpawnDetails {
                    Type = EntitySpawnType.LetOut,
                    GameObject = made,
                    Position = made.transform.position
                }
            );
        } finally {
            for (var i = 0; i < fsms.Length; i++) fsms[i].Fsm.RestartOnEnable = restart[i];
            if (body) body.linearVelocity = velocity;
        }
    }

    private bool IsRegistered(GameObject made) =>
        _entities.Values.Any(e => e.Object.Host == made || e.Object.Client == made);

    private void RemoveLocalTwin(GameObject made) {
        if (!SuppressClientSummons()) return;

        _suppressedClientSpawns++;
        TestEventLog.Log("client_twin_removed", ("object", made.name), ("total", _suppressedClientSpawns));
        Object.Destroy(made);
    }
}
