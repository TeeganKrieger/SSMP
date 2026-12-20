using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using Mono.Cecil;
using Mono.Cecil.Cil;
using MonoMod.Cil;
using MonoMod.RuntimeDetour;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;
using Random = UnityEngine.Random;

// ReSharper disable UnusedMember.Local
// ReSharper disable UnusedParameter.Local
// ReSharper disable ConditionIsAlwaysTrueOrFalseAccordingToNullableAPIContract
#pragma warning disable CS0618
#pragma warning disable CS8600
#pragma warning disable CS8618

namespace SSMP.Game.Client.Entity.Action;

/// <summary>
/// Replay of the spawn actions that are not covered by the original Get/Apply pairs (V2/V3 variants, timed variants,
/// random spawners and projectiles). Actions with random values record the results of their <c>Random.Range</c>
/// calls on the scene host (IL hook) and send them, so every client reproduces the same spawns.
/// </summary>
internal static partial class EntityFsmActions {
    /// <summary>
    /// Maximum number of recorded random values that is sent for one action execution.
    /// </summary>
    private const int MaxRandomValues = 255;

    /// <summary>
    /// The IL hooks that record random values for the spawn actions.
    /// </summary>
    private static readonly List<ILHook> SpawnRandomHooks = [];

    /// <summary>
    /// Cached reflection field for the private timer of <see cref="SpawnObjectFromGlobalPoolDelay"/>.
    /// </summary>
    private static readonly FieldInfo? DelayTimerField = typeof(SpawnObjectFromGlobalPoolDelay).GetField(
        "timer", BindingFlags.Instance | BindingFlags.NonPublic
    );

    #region Random recording

    /// <summary>
    /// Registers the IL hooks that record the random values of the spawn actions. Called from the static constructor.
    /// </summary>
    private static void RegisterSpawnRandomHooks() {
        RegisterRandomRecording<FlingObjectsFromGlobalPoolV2>("OnEnter");
        RegisterRandomRecording<FlingObjectsFromGlobalPoolV3>("OnEnter", "DoSpawn");
        RegisterRandomRecording<SpawnRandomObjects>("OnEnter");
        RegisterRandomRecording<SpawnRandomObjectsV2>("OnEnter");
    }

    /// <summary>
    /// Registers an IL hook for the given methods of an action, so each <c>Random.Range</c> result is stored.
    /// </summary>
    private static void RegisterRandomRecording<T>(params string[] methodNames) where T : FsmStateAction {
        foreach (var methodName in methodNames) {
            try {
                var method = typeof(T).GetMethod(
                    methodName,
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly
                );
                if (method == null) {
                    Logger.Warn($"Could not find method {typeof(T).Name}.{methodName} to record random values");
                    continue;
                }

                var clearAtStart = methodName == "OnEnter";
                SpawnRandomHooks.Add(new ILHook(method, il => RecordRandomCalls<T>(il, clearAtStart)));
            } catch (Exception e) {
                Logger.Error($"Could not hook random recording for {typeof(T).Name}.{methodName}:\n{e}");
            }
        }
    }

    /// <summary>
    /// IL edit that stores the result of every <c>Random.Range</c> call in <see cref="RandomActionValues"/>.
    /// </summary>
    private static void RecordRandomCalls<T>(ILContext il, bool clearAtStart) where T : FsmStateAction {
        var c = new ILCursor(il);

        if (clearAtStart) {
            c.Emit(OpCodes.Ldarg_0);
            c.EmitDelegate<System.Action<T>>(instance => {
                if (RandomActionValues.TryGetValue(instance, out var queue)) {
                    queue.Clear();
                }
            });
        }

        while (c.TryGotoNext(
                   MoveType.After,
                   i => i.MatchCall(out var m) && m.Name == "Range" && m.DeclaringType.FullName == "UnityEngine.Random"
               )) {
            var returnsInt = ((MethodReference) c.Previous.Operand).ReturnType.FullName == "System.Int32";

            c.Emit(OpCodes.Ldarg_0);
            if (returnsInt) {
                c.EmitDelegate<Func<int, T, int>>((value, instance) => {
                    EnqueueRandomValue(instance, value);
                    return value;
                });
            } else {
                c.EmitDelegate<Func<float, T, float>>((value, instance) => {
                    EnqueueRandomValue(instance, value);
                    return value;
                });
            }
        }
    }

    /// <summary>
    /// Stores a random value for the given action instance.
    /// </summary>
    private static void EnqueueRandomValue(FsmStateAction instance, object value) {
        if (!RandomActionValues.TryGetValue(instance, out var queue)) {
            queue = new Queue<object>();
            RandomActionValues.Add(instance, queue);
        }

        // Queues of actions that never get sent (e.g. no host entity) must not grow without bounds
        if (queue.Count < 4096) {
            queue.Enqueue(value);
        }
    }

    /// <summary>
    /// Writes the recorded random values of the action to the packet and clears the record. Never fails.
    /// </summary>
    private static void WriteRecordedRandoms(EntityNetworkData data, FsmStateAction action) {
        if (!RandomActionValues.TryGetValue(action, out var queue)) {
            data.Packet.Write((byte) 0);
            return;
        }

        var count = System.Math.Min(queue.Count, MaxRandomValues);
        data.Packet.Write((byte) count);

        var written = 0;
        foreach (var value in queue) {
            if (written++ >= count) {
                break;
            }

            data.Packet.Write(Convert.ToSingle(value));
        }

        queue.Clear();
    }

    /// <summary>
    /// Source of random numbers for a spawn replay: either the values recorded on the scene host or local ones.
    /// </summary>
    private interface ISpawnRandom {
        int Int(int min, int maxExclusive);
        float Float(float min, float max);
    }

    /// <summary>
    /// Random source that uses the local Unity random generator.
    /// </summary>
    private sealed class LocalSpawnRandom : ISpawnRandom {
        public static readonly LocalSpawnRandom Instance = new();

        public int Int(int min, int maxExclusive) => Random.Range(min, maxExclusive);
        public float Float(float min, float max) => Random.Range(min, max);
    }

    /// <summary>
    /// Random source that replays the values recorded on the scene host, in call order. Falls back to local random
    /// numbers if the recording is exhausted.
    /// </summary>
    private sealed class ReplaySpawnRandom : ISpawnRandom {
        private readonly float[] _values;
        private int _index;

        public ReplaySpawnRandom(float[] values) {
            _values = values;
        }

        public int Int(int min, int maxExclusive) =>
            _index < _values.Length ? (int) _values[_index++] : Random.Range(min, maxExclusive);

        public float Float(float min, float max) =>
            _index < _values.Length ? _values[_index++] : Random.Range(min, max);
    }

    /// <summary>
    /// Reads the recorded random values written by <see cref="WriteRecordedRandoms"/>.
    /// </summary>
    private static ISpawnRandom ReadRecordedRandoms(EntityNetworkData data) {
        var count = data.Packet.ReadByte();
        var values = new float[count];
        for (var i = 0; i < count; i++) {
            values[i] = data.Packet.ReadFloat();
        }

        return new ReplaySpawnRandom(values);
    }

    #endregion

    #region Helpers

    /// <summary>
    /// Resolves the spawn position the way the spawn actions do: the spawn point position plus the (offset) position.
    /// </summary>
    private static Vector3 ResolveSpawnPosition(FsmGameObject spawnPoint, FsmVector3 position) {
        var result = Vector3.zero;

        var point = spawnPoint?.Value;
        if (point != null) {
            result = point.transform.position;
            if (!position.IsNone) {
                result += position.Value;
            }
        } else if (!position.IsNone) {
            result = position.Value;
        }

        return result;
    }

    /// <summary>
    /// Resolves position and rotation like the SpawnObjectFromGlobalPool family: a rotation overrides the spawn point's.
    /// </summary>
    private static void ResolveSpawnPositionAndEuler(
        FsmGameObject spawnPoint,
        FsmVector3 position,
        FsmVector3 rotation,
        Vector3 defaultEuler,
        out Vector3 resultPosition,
        out Vector3 resultEuler
    ) {
        resultPosition = Vector3.zero;
        resultEuler = defaultEuler;

        var point = spawnPoint?.Value;
        if (point != null) {
            resultPosition = point.transform.position;
            if (!position.IsNone) {
                resultPosition += position.Value;
            }

            resultEuler = !rotation.IsNone ? rotation.Value : point.transform.eulerAngles;
        } else {
            if (!position.IsNone) {
                resultPosition = position.Value;
            }

            if (!rotation.IsNone) {
                resultEuler = rotation.Value;
            }
        }
    }

    /// <summary>
    /// Whether any of the prefabs in the given Playmaker array is an entity that the system manages itself.
    /// </summary>
    private static bool AnyPrefabInRegistry(IEnumerable<GameObject> prefabs) {
        foreach (var prefab in prefabs) {
            if (prefab != null && IsObjectInRegistry(prefab)) {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Gets the non-null prefabs of a Playmaker array.
    /// </summary>
    private static List<GameObject> GetPrefabs(FsmArray array) {
        var result = new List<GameObject>();
        if (array?.Values == null) {
            return result;
        }

        foreach (var value in array.Values) {
            if (value is GameObject go && go != null) {
                result.Add(go);
            }
        }

        return result;
    }

    /// <summary>
    /// Sets the velocity of the given spawned object from a speed and an angle in degrees (if it has a rigidbody).
    /// </summary>
    private static void SetVelocityFromAngle(GameObject spawned, float speed, float angle) {
        var rigidBody = spawned.GetComponent<Rigidbody2D>();
        if (rigidBody == null) {
            return;
        }

        var radians = angle * ((float) System.Math.PI / 180f);
        rigidBody.velocity = new Vector2(speed * Mathf.Cos(radians), speed * Mathf.Sin(radians));
    }

    /// <summary>
    /// Starts a coroutine that is stopped when the FSM leaves the state of the given action.
    /// </summary>
    private static void StartCoroutineInState(FsmStateAction action, IEnumerator routine) {
        var coroutine = MonoBehaviourUtil.Instance.StartCoroutine(routine);

        new ActionInState {
            Fsm = action.Fsm,
            StateName = action.State.Name,
            Coroutine = coroutine
        }.Register();
    }

    #endregion

    #region SpawnObjectFromGlobalPoolV2

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, SpawnObjectFromGlobalPoolV2 action) {
        var prefab = action.gameObject.Value;
        if (prefab == null || IsObjectInRegistry(prefab)) {
            return false;
        }

        ResolveSpawnPositionAndEuler(
            action.spawnPoint, action.position, action.rotation, Vector3.zero, out var position, out var euler
        );

        data.Packet.Write(position.x);
        data.Packet.Write(position.y);
        data.Packet.Write(position.z);
        data.Packet.Write(euler.x);
        data.Packet.Write(euler.y);
        data.Packet.Write(euler.z);
        data.Packet.Write((byte) Mathf.Clamp(action.amount.Value, 0, 255));

        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, SpawnObjectFromGlobalPoolV2 action) {
        if (data == null) {
            return;
        }

        var position = new Vector3(data.Packet.ReadFloat(), data.Packet.ReadFloat(), data.Packet.ReadFloat());
        var euler = new Vector3(data.Packet.ReadFloat(), data.Packet.ReadFloat(), data.Packet.ReadFloat());
        var amount = data.Packet.ReadByte();

        var prefab = action.gameObject.Value;
        if (prefab == null) {
            return;
        }

        for (var i = 0; i < amount; i++) {
            var spawned = prefab.Spawn(position);
            spawned.transform.eulerAngles = euler;
            action.storeObject.Value = spawned;

            if (action.setParent != null && !action.setParent.IsNone) {
                var parent = action.setParent.Value;
                if (parent != null) {
                    spawned.transform.parent = parent.transform;
                }
            }
        }
    }

    #endregion

    #region CreateObjectV2

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, CreateObjectV2 action) {
        // Entities that are created this way are announced with an EntitySpawn packet instead
        if (EntitySpawnEvent?.Invoke(
                new EntitySpawnDetails {
                    Type = EntitySpawnType.FsmAction,
                    Action = action,
                    GameObject = action.storeObject.Value
                }
            ) == true) {
            return false;
        }

        if (action.gameObject.Value == null) {
            return false;
        }

        ResolveSpawnPositionAndEuler(
            action.spawnPoint, action.position, action.rotation, Vector3.zero, out var position, out var euler
        );

        data.Packet.Write(position.x);
        data.Packet.Write(position.y);
        data.Packet.Write(position.z);
        data.Packet.Write(euler.x);
        data.Packet.Write(euler.y);
        data.Packet.Write(euler.z);

        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, CreateObjectV2 action) {
        if (data == null) {
            return;
        }

        var position = new Vector3(data.Packet.ReadFloat(), data.Packet.ReadFloat(), data.Packet.ReadFloat());
        var euler = new Vector3(data.Packet.ReadFloat(), data.Packet.ReadFloat(), data.Packet.ReadFloat());

        var prefab = action.gameObject.Value;
        if (prefab == null) {
            return;
        }

        action.storeObject.Value = Object.Instantiate(prefab, position, Quaternion.Euler(euler));
    }

    #endregion

    #region SpawnObjectFromGlobalPoolDelay

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, SpawnObjectFromGlobalPoolDelay action) {
        var prefab = action.gameObject.Value;
        if (prefab == null || IsObjectInRegistry(prefab) || DelayTimerField == null) {
            return false;
        }

        // The action rolled its delay in OnEnter, which already ran
        data.Packet.Write((float) DelayTimerField.GetValue(action));
        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, SpawnObjectFromGlobalPoolDelay action) {
        if (data == null) {
            return;
        }

        var delay = data.Packet.ReadFloat();
        StartCoroutineInState(action, Behaviour());
        return;

        IEnumerator Behaviour() {
            if (delay > 0f) {
                yield return new WaitForSeconds(delay);
            }

            var prefab = action.gameObject.Value;
            if (prefab == null) {
                yield break;
            }

            ResolveSpawnPositionAndEuler(
                action.spawnPoint, action.position, action.rotation, Vector3.zero, out var position, out var euler
            );

            var spawned = prefab.Spawn();
            spawned.transform.position = position;
            spawned.transform.eulerAngles = euler;
            action.storeObject.Value = spawned;
        }
    }

    #endregion

    #region SpawnObjectFromGlobalPoolOverTime

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, SpawnObjectFromGlobalPoolOverTime action) {
        var prefab = action.gameObject.Value;
        return prefab != null && !IsObjectInRegistry(prefab);
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, SpawnObjectFromGlobalPoolOverTime action) {
        if (data == null) {
            return;
        }

        StartCoroutineInState(action, Behaviour());
        return;

        IEnumerator Behaviour() {
            while (true) {
                yield return new WaitForSeconds(Mathf.Max(action.frequency.Value, 0.01f));

                var prefab = action.gameObject.Value;
                if (prefab == null) {
                    yield break;
                }

                ResolveSpawnPositionAndEuler(
                    action.spawnPoint, action.position, action.rotation, Vector3.up, out var position, out var euler
                );

                prefab.Spawn(position, Quaternion.Euler(euler));
            }
        }
    }

    #endregion

    #region FlingObjectsFromGlobalPoolV2

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, FlingObjectsFromGlobalPoolV2 action) {
        var prefabs = GetPrefabs(action.GameObjects);
        if (prefabs.Count == 0 || AnyPrefabInRegistry(prefabs)) {
            return false;
        }

        var position = ResolveSpawnPosition(action.SpawnPoint, action.Position);
        data.Packet.Write(position.x);
        data.Packet.Write(position.y);
        data.Packet.Write(position.z);

        WriteRecordedRandoms(data, action);
        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, FlingObjectsFromGlobalPoolV2 action) {
        if (data == null) {
            return;
        }

        var position = new Vector3(data.Packet.ReadFloat(), data.Packet.ReadFloat(), data.Packet.ReadFloat());
        var random = ReadRecordedRandoms(data);

        FlingFromPrefabArray(
            random, GetPrefabs(action.GameObjects), position,
            action.SpawnMin, action.SpawnMax, action.SpeedMin, action.SpeedMax, action.AngleMin, action.AngleMax,
            action.OriginVariationX, action.OriginVariationY
        );
    }

    /// <summary>
    /// Replays the spawn loop of FlingObjectsFromGlobalPoolV2 and V3 (in the order in which the game rolls values).
    /// </summary>
    private static void FlingFromPrefabArray(
        ISpawnRandom random,
        List<GameObject> prefabs,
        Vector3 position,
        FsmInt spawnMin,
        FsmInt spawnMax,
        FsmFloat speedMin,
        FsmFloat speedMax,
        FsmFloat angleMin,
        FsmFloat angleMax,
        FsmFloat? originVariationX,
        FsmFloat? originVariationY
    ) {
        if (prefabs.Count == 0) {
            return;
        }

        var count = random.Int(spawnMin.Value, spawnMax.Value + 1);
        FlingFromPrefabArrayLoop(
            random, prefabs, position, count, speedMin, speedMax, angleMin, angleMax, originVariationX, originVariationY
        );
    }

    /// <summary>
    /// Spawn loop shared by the V2 and V3 replays.
    /// </summary>
    private static void FlingFromPrefabArrayLoop(
        ISpawnRandom random,
        List<GameObject> prefabs,
        Vector3 position,
        int count,
        FsmFloat speedMin,
        FsmFloat speedMax,
        FsmFloat angleMin,
        FsmFloat angleMax,
        FsmFloat? originVariationX,
        FsmFloat? originVariationY
    ) {
        for (var i = 0; i < count; i++) {
            var prefab = prefabs[prefabs.Count > 1 ? random.Int(0, prefabs.Count) : 0];

            var variationX = 0f;
            var variationY = 0f;
            if (originVariationX != null) {
                variationX = random.Float(-originVariationX.Value, originVariationX.Value);
            }

            if (originVariationY != null) {
                variationY = random.Float(-originVariationY.Value, originVariationY.Value);
            }

            var spawned = prefab.Spawn(
                new Vector3(position.x + variationX, position.y + variationY, position.z),
                Quaternion.Euler(Vector3.zero)
            );

            var speed = random.Float(speedMin.Value, speedMax.Value);
            var angle = random.Float(angleMin.Value, angleMax.Value);
            SetVelocityFromAngle(spawned, speed, angle);
        }
    }

    #endregion

    #region FlingObjectsFromGlobalPoolV3

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, FlingObjectsFromGlobalPoolV3 action) {
        var prefabs = GetPrefabs(action.GameObjects);
        if (prefabs.Count == 0 || AnyPrefabInRegistry(prefabs)) {
            return false;
        }

        var position = ResolveSpawnPosition(action.SpawnPoint, action.Position);
        data.Packet.Write(position.x);
        data.Packet.Write(position.y);
        data.Packet.Write(position.z);

        // With spreadFrames > 1 the game spawns over several frames in OnUpdate. Those randoms are not known yet at
        // this point, so the client rolls its own
        var exact = action.spreadFrames == null || action.spreadFrames.Value <= 1;
        data.Packet.Write(exact);
        if (exact) {
            WriteRecordedRandoms(data, action);
        }

        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, FlingObjectsFromGlobalPoolV3 action) {
        if (data == null) {
            return;
        }

        var position = new Vector3(data.Packet.ReadFloat(), data.Packet.ReadFloat(), data.Packet.ReadFloat());
        var exact = data.Packet.ReadBool();
        var random = exact ? ReadRecordedRandoms(data) : LocalSpawnRandom.Instance;

        FlingFromPrefabArray(
            random, GetPrefabs(action.GameObjects), position,
            action.SpawnMin, action.SpawnMax, action.SpeedMin, action.SpeedMax, action.AngleMin, action.AngleMax,
            action.OriginVariationX, action.OriginVariationY
        );
    }

    #endregion

    #region FlingObjectsFromGlobalPoolVelTime

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, FlingObjectsFromGlobalPoolVelTime action) {
        var prefab = action.gameObject.Value;
        return prefab != null && !IsObjectInRegistry(prefab);
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, FlingObjectsFromGlobalPoolVelTime action) {
        if (data == null) {
            return;
        }

        StartCoroutineInState(action, Behaviour());
        return;

        IEnumerator Behaviour() {
            if (action.startDelay != null && action.startDelay.Value > 0f) {
                yield return new WaitForSeconds(action.startDelay.Value);
            }

            while (true) {
                yield return new WaitForSeconds(Mathf.Max(action.frequency.Value, 0.01f));

                var prefab = action.gameObject.Value;
                if (prefab == null) {
                    yield break;
                }

                var position = ResolveSpawnPosition(action.spawnPoint, action.position);
                var count = Random.Range(action.spawnMin.Value, action.spawnMax.Value + 1);
                for (var i = 0; i < count; i++) {
                    var spawnPosition = position;
                    if (action.originVariationX != null) {
                        spawnPosition.x += Random.Range(-action.originVariationX.Value, action.originVariationX.Value);
                    }

                    if (action.originVariationY != null) {
                        spawnPosition.y += Random.Range(-action.originVariationY.Value, action.originVariationY.Value);
                    }

                    var spawned = prefab.Spawn(spawnPosition, Quaternion.Euler(Vector3.zero));

                    var rigidBody = spawned.GetComponent<Rigidbody2D>();
                    if (rigidBody != null) {
                        rigidBody.velocity = new Vector2(
                            Random.Range(action.speedMinX.Value, action.speedMaxX.Value),
                            Random.Range(action.speedMinY.Value, action.speedMaxY.Value)
                        );
                    }
                }
            }
        }
    }

    #endregion

    #region FlingObjectsFromGlobalPoolTimeActive

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, FlingObjectsFromGlobalPoolTimeActive action) {
        var prefab = action.gameObject.Value;
        return prefab != null && !IsObjectInRegistry(prefab);
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(
        EntityNetworkData data,
        FlingObjectsFromGlobalPoolTimeActive action
    ) {
        if (data == null) {
            return;
        }

        StartCoroutineInState(action, Behaviour());
        return;

        IEnumerator Behaviour() {
            if (action.startDelay != null && action.startDelay.Value > 0f) {
                yield return new WaitForSeconds(action.startDelay.Value);
            }

            while (true) {
                yield return new WaitForSeconds(Mathf.Max(action.frequency.Value, 0.01f));

                // The active flag is an FSM variable that the host FSM toggles; it is only mirrored if the client
                // FSM variable is kept up to date, otherwise this spawns whenever the variable's default allows it
                if (!action.active.Value) {
                    continue;
                }

                var prefab = action.gameObject.Value;
                if (prefab == null) {
                    yield break;
                }

                var position = ResolveSpawnPosition(action.spawnPoint, action.position);
                var count = Random.Range(action.spawnMin.Value, action.spawnMax.Value + 1);
                for (var i = 0; i < count; i++) {
                    var spawnPosition = position;
                    if (action.originVariationX != null) {
                        spawnPosition.x += Random.Range(-action.originVariationX.Value, action.originVariationX.Value);
                    }

                    if (action.originVariationY != null) {
                        spawnPosition.y += Random.Range(-action.originVariationY.Value, action.originVariationY.Value);
                    }

                    var spawned = prefab.Spawn(spawnPosition, Quaternion.Euler(Vector3.zero));
                    SetVelocityFromAngle(
                        spawned,
                        Random.Range(action.speedMin.Value, action.speedMax.Value),
                        Random.Range(action.angleMin.Value, action.angleMax.Value)
                    );
                }
            }
        }
    }

    #endregion

    #region SpawnRandomObjects

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, SpawnRandomObjects action) {
        var prefab = action.gameObject.Value;
        if (prefab == null || IsObjectInRegistry(prefab)) {
            return false;
        }

        var position = ResolveSpawnPosition(action.spawnPoint, action.position);
        data.Packet.Write(position.x);
        data.Packet.Write(position.y);
        data.Packet.Write(position.z);

        WriteRecordedRandoms(data, action);
        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, SpawnRandomObjects action) {
        if (data == null) {
            return;
        }

        var position = new Vector3(data.Packet.ReadFloat(), data.Packet.ReadFloat(), data.Packet.ReadFloat());
        var random = ReadRecordedRandoms(data);

        var prefab = action.gameObject.Value;
        if (prefab == null) {
            return;
        }

        var count = random.Int(action.spawnMin.Value, action.spawnMax.Value + 1);
        for (var i = 0; i < count; i++) {
            var spawned = Object.Instantiate(prefab, position, Quaternion.Euler(Vector3.zero));

            if (action.originVariation != null) {
                var x = spawned.transform.position.x +
                        random.Float(-action.originVariation.Value, action.originVariation.Value);
                var y = spawned.transform.position.y +
                        random.Float(-action.originVariation.Value, action.originVariation.Value);
                spawned.transform.position = new Vector3(x, y, spawned.transform.position.z);
            }

            var speed = random.Float(action.speedMin.Value, action.speedMax.Value);
            var angle = random.Float(action.angleMin.Value, action.angleMax.Value);
            SetVelocityFromAngle(spawned, speed, angle);
        }
    }

    #endregion

    #region SpawnRandomObjectsV2

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, SpawnRandomObjectsV2 action) {
        var prefab = action.gameObject.Value;
        if (prefab == null || IsObjectInRegistry(prefab)) {
            return false;
        }

        var position = ResolveSpawnPosition(action.spawnPoint, action.position);
        data.Packet.Write(position.x);
        data.Packet.Write(position.y);
        data.Packet.Write(position.z);

        WriteRecordedRandoms(data, action);
        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, SpawnRandomObjectsV2 action) {
        if (data == null) {
            return;
        }

        var position = new Vector3(data.Packet.ReadFloat(), data.Packet.ReadFloat(), data.Packet.ReadFloat());
        var random = ReadRecordedRandoms(data);

        var prefab = action.gameObject.Value;
        if (prefab == null) {
            return;
        }

        var count = random.Int(action.spawnMin.Value, action.spawnMax.Value + 1);
        for (var i = 0; i < count; i++) {
            var spawned = Object.Instantiate(prefab, position, Quaternion.Euler(Vector3.zero));

            var x = spawned.transform.position.x;
            var y = spawned.transform.position.y;
            if (action.originVariationX != null) {
                x += random.Float(-action.originVariationX.Value, action.originVariationX.Value);
            }

            if (action.originVariationY != null) {
                y += random.Float(-action.originVariationY.Value, action.originVariationY.Value);
            }

            spawned.transform.position = new Vector3(x, y, spawned.transform.position.z);

            // The game only rolls speed and angle when the spawned object has a rigidbody
            if (spawned.GetComponent<Rigidbody2D>() != null) {
                var speed = random.Float(action.speedMin.Value, action.speedMax.Value);
                var angle = random.Float(action.angleMin.Value, action.angleMax.Value);
                SetVelocityFromAngle(spawned, speed, angle);
            }
        }
    }

    #endregion

    #region SpawnProjectile

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, SpawnProjectile action) {
        var spawned = action.StoreSpawned.Value;
        if (spawned == null || action.Prefab.Value == null || IsObjectInRegistry(action.Prefab.Value)) {
            return false;
        }

        var safe = action.Fsm.GetOwnerDefaultTarget(action.SpawnPoint);
        var impulse = action.ImpulseForce.Value;
        if (action.Space != Space.World && safe != null) {
            impulse = safe.transform.TransformVector(impulse);
        }

        var position = spawned.transform.position;
        var rotation = spawned.transform.rotation;
        data.Packet.Write(position.x);
        data.Packet.Write(position.y);
        data.Packet.Write(position.z);
        data.Packet.Write(rotation.x);
        data.Packet.Write(rotation.y);
        data.Packet.Write(rotation.z);
        data.Packet.Write(rotation.w);
        data.Packet.Write(impulse.x);
        data.Packet.Write(impulse.y);

        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, SpawnProjectile action) {
        if (data == null) {
            return;
        }

        var position = new Vector3(data.Packet.ReadFloat(), data.Packet.ReadFloat(), data.Packet.ReadFloat());
        var rotation = new Quaternion(
            data.Packet.ReadFloat(), data.Packet.ReadFloat(), data.Packet.ReadFloat(), data.Packet.ReadFloat()
        );
        var impulse = new Vector2(data.Packet.ReadFloat(), data.Packet.ReadFloat());

        var prefab = action.Prefab.Value;
        if (prefab == null) {
            return;
        }

        var spawned = prefab.Spawn(position, rotation);
        action.StoreSpawned.Value = spawned;

        var rigidBody = spawned.GetComponent<Rigidbody2D>();
        if (rigidBody != null) {
            rigidBody.AddForce(impulse, ForceMode2D.Impulse);
        }
    }

    #endregion

    #region SpawnProjectileV2

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, SpawnProjectileV2 action) {
        var spawned = action.StoreSpawned.Value;
        if (spawned == null || action.Prefab.Value == null || IsObjectInRegistry(action.Prefab.Value)) {
            return false;
        }

        // The action rolls a random angle and may flip the projectile. Send the end result of the host spawn
        var position = spawned.transform.position;
        var rotation = spawned.transform.rotation;
        var scale = spawned.transform.localScale;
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

        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, SpawnProjectileV2 action) {
        if (data == null) {
            return;
        }

        var position = new Vector3(data.Packet.ReadFloat(), data.Packet.ReadFloat(), data.Packet.ReadFloat());
        var rotation = new Quaternion(
            data.Packet.ReadFloat(), data.Packet.ReadFloat(), data.Packet.ReadFloat(), data.Packet.ReadFloat()
        );
        var scale = new Vector3(data.Packet.ReadFloat(), data.Packet.ReadFloat(), data.Packet.ReadFloat());
        var hasRigidBody = data.Packet.ReadBool();
        var velocity = hasRigidBody ? new Vector2(data.Packet.ReadFloat(), data.Packet.ReadFloat()) : Vector2.zero;

        var prefab = action.Prefab.Value;
        if (prefab == null) {
            return;
        }

        var spawned = prefab.Spawn(position, rotation);
        action.StoreSpawned.Value = spawned;
        spawned.transform.localScale = scale;

        if (hasRigidBody) {
            var rigidBody = spawned.GetComponent<Rigidbody2D>();
            if (rigidBody != null) {
                rigidBody.velocity = velocity;
                spawned.GetComponent<IProjectile>()?.VelocityWasSet();
            }
        }
    }

    #endregion
}
