// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using Mono.Cecil.Cil;
using MonoMod.Cil;
using MonoMod.RuntimeDetour;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

// ReSharper disable UnusedMember.Local
// ReSharper disable UnusedParameter.Local
#pragma warning disable CS0618
#pragma warning disable CS8600
#pragma warning disable CS8618

namespace SSMP.Game.Client.Entity.Action;

/// <summary>
/// Replay of the spawn actions that spawn repeatedly while their state is active (the "over time" and "time" variants).
/// These roll random positions, velocities and amounts on every tick, so the scene host sends the end result of
/// every tick that spawned something: the clients never roll their own values.
/// </summary>
internal static partial class EntityFsmActions {
    /// <summary>
    /// Maximum number of spawned objects that is sent for one tick.
    /// </summary>
    private const int MaxTickSpawns = 32;

    /// <summary>
    /// The action types that spawn repeatedly and are synced per tick instead of with an OnEnter packet.
    /// </summary>
    private static readonly HashSet<Type> TimedSpawnActionTypes = [
        typeof(FlingObjectsFromGlobalPoolTime),
        typeof(FlingObjectsFromGlobalPoolVelTime),
        typeof(FlingObjectsFromGlobalPoolTimeActive),
        typeof(SpawnObjectFromGlobalPoolOverTime),
        typeof(SpawnObjectFromGlobalPoolOverTimeV2),
        typeof(SpawnRandomObjectsOverTime),
        typeof(SpawnRandomObjectsOverTimeV2),
        // Acts when the state is left, not on enter
        typeof(SendEventToRegisterOnExit),
        typeof(SendEventByNameOnExit),
        typeof(StopParticleEmitterOnExit),
        typeof(FlipScaleOnExit),
        // Sends after its delay, and not at all if the state is left before that
        typeof(SendMessageDelay)
    ];

    /// <summary>
    /// The hooks that record the spawned objects of a tick.
    /// </summary>
    private static readonly List<ILHook> TimedSpawnILHooks = [];

    /// <summary>
    /// The hooks around the update method of the timed spawn actions.
    /// </summary>
    private static readonly List<Hook> TimedSpawnHooks = [];

    /// <summary>
    /// The objects that an action spawned during its current update.
    /// </summary>
    private static readonly ConditionalWeakTable<FsmStateAction, List<GameObject>> TickSpawnedObjects = new();

    /// <summary>
    /// The callbacks (of the owning host entity) that send the data of a tick.
    /// </summary>
    private static readonly ConditionalWeakTable<FsmStateAction, System.Action<FsmStateAction>> TickCallbacks = new();

    /// <summary>
    /// Whether the given action spawns repeatedly and is networked per tick (has no OnEnter data).
    /// </summary>
    public static bool IsTimedSpawnAction(FsmStateAction action) {
        return TimedSpawnActionTypes.Contains(action.GetType());
    }

    /// <summary>
    /// Registers the callback that is called when the given timed spawn action spawned objects during an update.
    /// </summary>
    public static void RegisterTickCallback(FsmStateAction action, System.Action<FsmStateAction> callback) {
        TickCallbacks.Remove(action);
        TickCallbacks.Add(action, callback);
    }

    /// <summary>
    /// Registers the hooks that record the spawns of the timed spawn actions. Called from the static constructor.
    /// </summary>
    private static void RegisterTimedSpawnHooks() {
        RegisterTimedSpawn<FlingObjectsFromGlobalPoolTime>();
        RegisterTimedSpawn<FlingObjectsFromGlobalPoolVelTime>();
        RegisterTimedSpawn<FlingObjectsFromGlobalPoolTimeActive>();
        RegisterTimedSpawn<SpawnObjectFromGlobalPoolOverTime>();
        RegisterTimedSpawn<SpawnObjectFromGlobalPoolOverTimeV2>();
        RegisterTimedSpawn<SpawnRandomObjectsOverTime>();
        RegisterTimedSpawn<SpawnRandomObjectsOverTimeV2>();
        RegisterExitSend();
    }

    private static void RegisterExitSend() {
        foreach (var type in new[] { typeof(SendEventToRegisterOnExit), typeof(SendEventByNameOnExit),
                     typeof(StopParticleEmitterOnExit), typeof(FlipScaleOnExit) }) {
            var method = type.GetMethod(
                "OnExit", BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly
            );
            if (method != null) {
                TimedSpawnHooks.Add(new Hook(method, OnExitSend));
            }
        }

        var send = typeof(SendMessageDelay).GetMethod("DoSendMessage", BindingFlags.NonPublic | BindingFlags.Instance);
        if (send != null) {
            TimedSpawnHooks.Add(new Hook(send, OnExitSend));
        } else {
            Logger.Warn("Could not find DoSendMessage of SendMessageDelay to sync its delayed messages");
        }
    }

    private static void OnExitSend(System.Action<FsmStateAction> orig, FsmStateAction self) {
        orig(self);

        if (!TickCallbacks.TryGetValue(self, out var callback)) {
            return;
        }

        try {
            callback(self);
        } catch (Exception e) {
            Logger.Error($"Exception in exit callback for {self.GetType().FullName}:\n{e}");
        }
    }

    private static void RegisterTimedSpawn<T>() where T : FsmStateAction {
        const BindingFlags flags =
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly;

        try {
            foreach (var methodName in new[] { "OnUpdate", "DoSpawn" }) {
                var method = typeof(T).GetMethod(methodName, flags);
                if (method != null) {
                    TimedSpawnILHooks.Add(new ILHook(method, CollectSpawnedObjects<T>));
                }
            }

            var update = typeof(T).GetMethod("OnUpdate", flags);
            if (update == null) {
                Logger.Warn($"Could not find OnUpdate of {typeof(T).Name} to sync its timed spawns");
                return;
            }

            TimedSpawnHooks.Add(new Hook(update, OnTimedSpawnUpdate));
        } catch (Exception e) {
            Logger.Error($"Could not hook timed spawn for {typeof(T).Name}:\n{e}");
        }
    }

    /// <summary>
    /// IL edit that stores every object that the action spawns (pool spawn or instantiate).
    /// </summary>
    private static void CollectSpawnedObjects<T>(ILContext il) where T : FsmStateAction {
        var c = new ILCursor(il);

        while (c.TryGotoNext(
                   MoveType.After,
                   i => i.MatchCall(out var m) && (
                       (m.Name == "Spawn" && m.DeclaringType.Name == "ObjectPoolExtensions") ||
                       (m.Name == "Instantiate" && m.DeclaringType.FullName == "UnityEngine.Object")
                   )
               )) {
            c.Emit(OpCodes.Ldarg_0);
            c.EmitDelegate<Func<GameObject, T, GameObject>>((spawned, instance) => {
                if (spawned != null) {
                    if (!TickSpawnedObjects.TryGetValue(instance, out var list)) {
                        list = [];
                        TickSpawnedObjects.Add(instance, list);
                    }

                    if (list.Count < MaxTickSpawns) {
                        list.Add(spawned);
                    }
                }

                return spawned;
            });
        }
    }

    /// <summary>
    /// Wraps the update of a timed spawn action: after an update that spawned objects the owning entity sends them.
    /// </summary>
    private static void OnTimedSpawnUpdate(System.Action<FsmStateAction> orig, FsmStateAction self) {
        List<GameObject>? list = null;
        if (TickSpawnedObjects.TryGetValue(self, out list)) {
            list.Clear();
        }

        orig(self);

        if (list != null || TickSpawnedObjects.TryGetValue(self, out list)) {
            if (list.Count > 0 && TickCallbacks.TryGetValue(self, out var callback)) {
                try {
                    callback(self);
                } catch (Exception e) {
                    Logger.Error($"Exception in timed spawn callback for {self.GetType().FullName}:\n{e}");
                }
            }

            list.Clear();
        }
    }

    /// <summary>
    /// Writes the end result (transform and velocity) of the objects that the action spawned in its last update.
    /// </summary>
    private static bool WriteTimedSpawns(EntityNetworkData data, FsmStateAction action, FsmGameObject? prefabVar) {
        var prefab = prefabVar?.Value;
        if (prefab == null || IsObjectInRegistry(prefab)) {
            return false;
        }

        if (!TickSpawnedObjects.TryGetValue(action, out var list) || list.Count == 0) {
            return false;
        }

        var valid = new List<GameObject>(list.Count);
        foreach (var spawned in list) {
            if (spawned != null) {
                valid.Add(spawned);
            }
        }

        if (valid.Count == 0) {
            return false;
        }

        data.Packet.Write((byte) valid.Count);
        foreach (var spawned in valid) {
            var t = spawned.transform;
            var position = t.position;
            var rotation = t.rotation;
            var scale = t.localScale;

            data.Packet.Write(position.x);
            data.Packet.Write(position.y);
            data.Packet.Write(position.z);
            data.Packet.Write(rotation.x);
            data.Packet.Write(rotation.y);
            data.Packet.Write(rotation.z);
            data.Packet.Write(rotation.w);
            data.Packet.Write(scale.x);
            data.Packet.Write(scale.y);
            data.Packet.Write(scale.z);

            var rigidBody = spawned.GetComponent<Rigidbody2D>();
            data.Packet.Write(rigidBody != null);
            if (rigidBody != null) {
                var velocity = rigidBody.velocity;
                data.Packet.Write(velocity.x);
                data.Packet.Write(velocity.y);
            }

            SharedRolls.WriteSpawn(data, spawned);
            HomingShots.Write(data, spawned, action.Fsm.GameObject);
        }

        return true;
    }

    /// <summary>
    /// Spawns the objects that the scene host spawned in one tick. Ignores packets without tick data.
    /// </summary>
    private static void ApplyTimedSpawns(
        EntityNetworkData data, FsmStateAction action, FsmGameObject? prefabVar, bool pooled
    ) {
        if (data == null || data.Packet.Remaining < 1) {
            return;
        }

        var count = data.Packet.ReadByte();
        var prefab = prefabVar?.Value;

        for (var i = 0; i < count; i++) {
            var position = new Vector3(data.Packet.ReadFloat(), data.Packet.ReadFloat(), data.Packet.ReadFloat());
            var rotation = new Quaternion(
                data.Packet.ReadFloat(), data.Packet.ReadFloat(), data.Packet.ReadFloat(), data.Packet.ReadFloat()
            );
            var scale = new Vector3(data.Packet.ReadFloat(), data.Packet.ReadFloat(), data.Packet.ReadFloat());
            var hasVelocity = data.Packet.ReadBool();
            var velocity = hasVelocity ? new Vector2(data.Packet.ReadFloat(), data.Packet.ReadFloat()) : Vector2.zero;
            var seed = SharedRolls.ReadSpawn(data);

            if (prefab == null) {
                HomingShots.Read(data, null);
                continue;
            }

            var spawned = pooled ? prefab.Spawn(position, rotation) : Object.Instantiate(prefab, position, rotation);
            spawned.transform.localScale = scale;
            // The game does this for what it takes from the pool, and after the size is set
            if (pooled) ThreadSpawn(action, spawned);
            SharedRolls.SeedSpawn(spawned, seed);
            HomingShots.Read(data, spawned);

            if (hasVelocity) {
                var rigidBody = spawned.GetComponent<Rigidbody2D>();
                if (rigidBody != null) {
                    rigidBody.velocity = velocity;
                }
            }
        }
    }

    #region Timed spawn actions

    private static bool GetNetworkDataFromAction(EntityNetworkData data, FlingObjectsFromGlobalPoolTime action) =>
        WriteTimedSpawns(data, action, action.gameObject);

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, FlingObjectsFromGlobalPoolTime action) =>
        ApplyTimedSpawns(data, action, action.gameObject, true);

    private static bool GetNetworkDataFromAction(EntityNetworkData data, FlingObjectsFromGlobalPoolVelTime action) =>
        WriteTimedSpawns(data, action, action.gameObject);

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, FlingObjectsFromGlobalPoolVelTime action) =>
        ApplyTimedSpawns(data, action, action.gameObject, true);

    private static bool GetNetworkDataFromAction(EntityNetworkData data, FlingObjectsFromGlobalPoolTimeActive action) =>
        WriteTimedSpawns(data, action, action.gameObject);

    private static void ApplyNetworkDataFromAction(
        EntityNetworkData data,
        FlingObjectsFromGlobalPoolTimeActive action
    ) => ApplyTimedSpawns(data, action, action.gameObject, true);

    private static bool GetNetworkDataFromAction(EntityNetworkData data, SpawnObjectFromGlobalPoolOverTime action) =>
        WriteTimedSpawns(data, action, action.gameObject);

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, SpawnObjectFromGlobalPoolOverTime action) =>
        ApplyTimedSpawns(data, action, action.gameObject, true);

    private static bool GetNetworkDataFromAction(EntityNetworkData data, SpawnObjectFromGlobalPoolOverTimeV2 action) =>
        WriteTimedSpawns(data, action, action.gameObject);

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, SpawnObjectFromGlobalPoolOverTimeV2 action) =>
        ApplyTimedSpawns(data, action, action.gameObject, true);

    private static bool GetNetworkDataFromAction(EntityNetworkData data, SpawnRandomObjectsOverTime action) =>
        WriteTimedSpawns(data, action, action.gameObject);

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, SpawnRandomObjectsOverTime action) =>
        ApplyTimedSpawns(data, action, action.gameObject, false);

    private static bool GetNetworkDataFromAction(EntityNetworkData data, SpawnRandomObjectsOverTimeV2 action) =>
        WriteTimedSpawns(data, action, action.gameObject);

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, SpawnRandomObjectsOverTimeV2 action) =>
        ApplyTimedSpawns(data, action, action.gameObject, false);

    #endregion
}
