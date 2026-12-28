// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Work dated 2026-12-16 or earlier comes from the original project's entity-sync branch.
// Changes:
// 2026-08-01 to 2026-09-17: host epochs, update buffers, corpse filter, inactive finds; cage, jar code removed
// 2026-12-18 to 2026-12-19: host transfer log, local spawns ignored on clients, pool spawn hook and spawn packet
// 2026-12-20 to 2026-12-21: late entity rescans, per-entity error guards, effect replay, shared rolls, grabs
// 2026-12-21 to 2026-12-22: safe handler hookup, black thread sync, unstored spawns, inactive enemy find on host
// 2026-12-24: no doubled living enemies, spawns stay in room, reaction sounds, quest rooms, deaths kept
// 2026-12-25: client grab's list of switched off hero damage is cleared on scene change
// 2026-12-27: a next room with a longer name of this one is no longer taken for an add-on scene
// 2026-12-28: The positions of a loaded room are recorded before its scripts run, for the stable entity IDs

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using SSMP.Util;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SSMP.Game.Client.Entity.Action;
using SSMP.Game.Client.Entity.Component;
using SSMP.Game.Client.Quest.Rooms;
using SSMP.Networking.Client;
using SSMP.Networking.Packet.Data;
using MonoMod.RuntimeDetour;
using UnityEngine;
using UnityEngine.SceneManagement;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

#pragma warning disable CS8604 // Possible null reference argument.
#pragma warning disable CS8625 // Cannot convert null literal to non-nullable reference type.
#pragma warning disable CS0618 // Type or member is obsolete

namespace SSMP.Game.Client.Entity;

/// <summary>
/// Manager class that handles entity creation, updating, networking and destruction.
/// </summary>
internal partial class EntityManager {
    /// <summary>
    /// The net client for networking.
    /// </summary>
    private readonly NetClient _netClient;

    /// <summary>
    /// Dictionary mapping entity IDs to their respective entity instances.
    /// </summary>
    private readonly Dictionary<ushort, Entity> _entities;

    /// <summary>
    /// Latest buffered unreliable update for each entity, waiting on entity registration or role assignment.
    /// </summary>
    private readonly Dictionary<ushort, EntityUpdate> _pendingEntityUpdates;

    /// <summary>
    /// Buffered reliable updates waiting on entity registration or role assignment.
    /// </summary>
    private readonly Queue<ReliableEntityUpdate> _pendingReliableUpdates;

    /// <summary>
    /// Maximum reliable updates that can be buffered because packet collections encode their item count as a ushort.
    /// </summary>
    private const int MaxPendingReliableUpdates = ushort.MaxValue;

    /// <summary>
    /// Detour hook for intercepting FSM queries targeting inactive game objects.
    /// </summary>
    private Hook? _findGameObjectHook;

    /// <summary>
    /// Provider for the setting that makes a scene client deactivate locally spawned entity objects
    /// (<c>ModSettings.SuppressClientSummons</c>).
    /// </summary>
    public static Func<bool> SuppressClientSummons { get; set; } = () => true;

    /// <summary>
    /// Detour hook on <c>ObjectPool.Spawn</c>, the choke point of all global pool spawns of FSM actions (V1, V2, V3).
    /// </summary>
    private Hook? _poolSpawnHook;

    /// <summary>
    /// Instance IDs of prefabs that are known not to be entity types (effects, chunks, projectiles), so the hot
    /// spawn path costs a set lookup only. Cleared on scene change.
    /// </summary>
    private readonly HashSet<int> _nonEntityPrefabs = [];

    /// <summary>
    /// Number of local entity spawns deactivated on this scene client.
    /// </summary>
    private int _suppressedClientSpawns;

    private delegate GameObject PoolSpawnOrig(
        GameObject prefab,
        Transform parent,
        Vector3 position,
        Quaternion rotation,
        bool stealActiveSpawned
    );

    // Both flags are set together in InitializeSceneHost / InitializeSceneClient.
    public bool IsSceneHost { get; private set; }

    /// <summary>
    /// Whether the client's role (host vs client) has been determined for the current scene.
    /// </summary>
    private bool _sceneRoleDetermined;

    /// <summary>
    /// Maximum number of rescans for unregistered entities per scene.
    /// </summary>
    private const int MaxLateRescans = 3;

    /// <summary>
    /// Minimum time between two rescans, in unscaled seconds.
    /// </summary>
    private const float LateRescanIntervalSeconds = 2f;

    /// <summary>
    /// Whether an update for an unregistered entity ID arrived and a rescan of the scene is wanted.
    /// </summary>
    private bool _lateRescanWanted;

    /// <summary>
    /// Number of rescans done in the current scene.
    /// </summary>
    private int _lateRescanCount;

    /// <summary>
    /// Unscaled time of the earliest next rescan.
    /// </summary>
    private float _nextLateRescanTime;

    /// <summary>
    /// Whether the client's role (host vs client) has been determined for the current scene.
    /// </summary>
    public bool IsSceneRoleDetermined => _sceneRoleDetermined;

    /// <summary>
    /// Gets all currently registered active entities.
    /// </summary>
    public Dictionary<ushort, Entity>.ValueCollection ActiveEntities => _entities.Values;

    public EntityManager(NetClient netClient) {
        // Before the hooks of RegisterHooks, which register the entities of a loaded scene
        AuthoredPositions.Install();
        _netClient = netClient;
        _entities = new Dictionary<ushort, Entity>();
        _pendingEntityUpdates = new Dictionary<ushort, EntityUpdate>();
        _pendingReliableUpdates = new Queue<ReliableEntityUpdate>();

        RegisterRelay.IsSyncedEntity = gameObject =>
            _entities.Values.Any(e => e.Object.Host == gameObject || e.Object.Client == gameObject);
        SharedRolls.IsHostEntity = gameObject =>
            IsSceneHost && _entities.Values.Any(e => e.Object.Host == gameObject);
        RoomQuests.IsHeldOff = gameObject =>
            !IsSceneHost && _entities.Values.Any(e => e.Object.Host == gameObject);
    }

    /// <summary>
    /// Initialize the entity manager by initializing the processor and action hooks.
    /// </summary>
    public void Initialize() {
        EntityProcessor.Initialize(_entities, _netClient);
    }

    /// <summary>
    /// Register the hooks for entity-related operations.
    /// </summary>
    public void RegisterHooks() {
        FsmActionHooks.RegisterHooks();
        MusicComponent.RegisterHooks();
        BlackThreadHpGuard.RegisterHooks();
        Component.BlackThreadComponent.RegisterHooks();
        Component.ReactionSoundComponent.RegisterHooks();
        EnemyDeathEffectsGuard.RegisterHooks();
        EffectReplay.Register();
        ClientGrab.Register(() => _sceneRoleDetermined && !IsSceneHost);

        EntityFsmActions.EntitySpawnEvent += OnGameObjectSpawned;
        SSMP.Util.SceneEvents.SceneLoaded += OnSceneLoaded;
        SSMP.Util.SceneEvents.ActiveSceneChanged += OnSceneChanged;
        _saveRoomHook = new Hook(
            typeof(global::GameManager).GetMethod(nameof(global::GameManager.SaveLevelState))!,
            OnSaveLevelState
        );
        if (MonoBehaviourUtil.Instance != null) MonoBehaviourUtil.Instance.OnUpdateEvent += OnUpdateLateRescan;

        _findGameObjectHook = new Hook(
            typeof(FindGameObject).GetMethod(
                nameof(FindGameObject.OnEnter),
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance
            ),
            OnFindGameObject
        );

        _poolSpawnHook = new Hook(
            typeof(ObjectPool).GetMethod(
                nameof(ObjectPool.Spawn),
                BindingFlags.Public | BindingFlags.Static,
                null,
                [typeof(GameObject), typeof(Transform), typeof(Vector3), typeof(Quaternion), typeof(bool)],
                null
            ),
            OnPoolSpawn
        );

        RegisterLocalSpawnHooks();
    }

    /// <summary>
    /// Deregister the hooks for entity-related operations.
    /// </summary>
    public void DeregisterHooks() {
        FsmActionHooks.DeregisterHooks();
        MusicComponent.DeregisterHooks();
        BlackThreadHpGuard.DeregisterHooks();
        Component.BlackThreadComponent.DeregisterHooks();
        Component.ReactionSoundComponent.DeregisterHooks();
        EnemyDeathEffectsGuard.DeregisterHooks();
        EffectReplay.Deregister();
        ClientGrab.Deregister();

        EntityFsmActions.EntitySpawnEvent -= OnGameObjectSpawned;
        SSMP.Util.SceneEvents.SceneLoaded -= OnSceneLoaded;
        SSMP.Util.SceneEvents.ActiveSceneChanged -= OnSceneChanged;
        _saveRoomHook?.Dispose();
        _saveRoomHook = null;
        if (MonoBehaviourUtil.Instance != null) MonoBehaviourUtil.Instance.OnUpdateEvent -= OnUpdateLateRescan;

        _findGameObjectHook?.Dispose();
        _findGameObjectHook = null;

        _poolSpawnHook?.Dispose();
        _poolSpawnHook = null;

        DeregisterLocalSpawnHooks();
        ClearEntities();
    }

    /// <summary>The hook on the game's save of the room.</summary>
    private Hook? _saveRoomHook;

    private void OnSaveLevelState(Action<global::GameManager> orig, global::GameManager self) =>
        UnstartedItems.KeepOver(_entities.Values.Select(e => e.Object.Host), () => orig(self));

    /// <summary>
    /// Initializes the entity manager if we are the scene host.
    /// </summary>
    public void InitializeSceneHost(uint sceneHostEpoch = 0) {
        Logger.Info($"We are scene host, releasing control of all registered entities (epoch {sceneHostEpoch})");
        IsSceneHost = true;
        EntityProcessor.CurrentSceneHostEpoch = sceneHostEpoch;
        foreach (var entity in _entities.Values.ToList()) {
            try {
                entity.InitializeHost(sceneHostEpoch);
            } catch (Exception e) {
                Logger.Error($"Entity ({entity.Id}, {entity.Type}) failed in InitializeHost: {e}");
            }
        }
        _sceneRoleDetermined = true;
        DrainPendingUpdates();
    }

    /// <summary>
    /// Initializes the entity manager if we are a scene client.
    /// </summary>
    public void InitializeSceneClient(uint sceneHostEpoch = 0) {
        Logger.Info($"We are scene client, taking control of all registered entities (epoch {sceneHostEpoch})");
        IsSceneHost = false;
        EntityProcessor.CurrentSceneHostEpoch = sceneHostEpoch;
        foreach (var entity in _entities.Values.ToList()) {
            try {
                entity.InitializeClient(sceneHostEpoch);
            } catch (Exception e) {
                Logger.Error($"Entity ({entity.Id}, {entity.Type}) failed in InitializeClient: {e}");
            }
        }
        _sceneRoleDetermined = true;
        DrainPendingUpdates();
    }

    /// <summary>
    /// Log the test event <c>scene_host_transfer</c> with the active state of all registered entities.
    /// </summary>
    /// <param name="scene">The name of the scene.</param>
    /// <param name="becameHost">Whether this client became the scene host (false: demoted).</param>
    public void LogSceneHostTransfer(string scene, bool becameHost) {
        TestEventLog.Log(
            "scene_host_transfer",
            ("scene", scene),
            ("becameHost", becameHost),
            ("entities", _entities.Values.OrderBy(e => e.Id).Select(e => e.ToLogObject()).ToList())
        );
    }

    /// <summary>
    /// Updates the entity manager if we become the scene host.
    /// </summary>
    public void BecomeSceneHost(uint sceneHostEpoch = 0) {
        Logger.Info($"Becoming scene host (epoch {sceneHostEpoch})");
        IsSceneHost = true;
        EntityProcessor.CurrentSceneHostEpoch = sceneHostEpoch;
        ClientGrab.Stop();
        SharedRolls.OnBecomeHost();
        foreach (var entity in _entities.Values.ToList()) {
            try {
                entity.MakeHost(sceneHostEpoch);
            } catch (Exception e) {
                Logger.Error($"Entity ({entity.Id}, {entity.Type}) failed in MakeHost: {e}");
            }
        }

        // Immediately refresh targeting fields for all active enemies
        GamePatcher.ForceImmediateRetarget();
    }

    /// <summary>
    /// Attempts to spawn a networked entity. No-ops if the ID is already registered (assumed spawned by action).
    /// </summary>
    public void SpawnEntity(EntitySpawn spawn) {
        var id = spawn.Id;
        var spawningType = spawn.SpawningType;
        var spawnedType = spawn.SpawnedType;
        var spawnerName = spawn.SpawnerId == EntitySpawn.NoSpawner ? "none" : spawningType.ToString();
        Logger.Info(
            $"Trying to spawn entity with ID {id} with types: {spawningType}, {spawnedType} " +
            $"(spawner id {spawn.SpawnerId}, prefab '{spawn.PrefabName}')"
        );

        if (_entities.ContainsKey(id)) {
            Logger.Info($"  Entity with ID {id} already exists, assuming it has been spawned by action");
            return;
        }

        // The spawner instance is the template (its FSMs hold the prefab references). Without a spawner ID (older
        // sender) any entity of the same type works, because FSMs and components are identical across instances.
        // A spawner that is not an entity has no template, the prefab is found by name then.
        Entity? templateEntity = null;
        if (spawn.SpawnerId != EntitySpawn.NoSpawner) {
            if (!_entities.TryGetValue(spawn.SpawnerId, out templateEntity)) {
                templateEntity = _entities.Values.FirstOrDefault(e => e.Type == spawningType);
            }
        }

        if (templateEntity == null && string.IsNullOrEmpty(spawn.PrefabName)) {
            Logger.Warn("Could not find entity with same type for spawning");
            TestEventLog.Log(
                "entity_spawn_failed",
                ("id", id),
                ("spawner", spawnerName),
                ("spawned", spawnedType.ToString()),
                ("mechanism", "none"),
                ("reason", "no_spawner_template_and_no_prefab_name")
            );
            return;
        }

        GameObject? spawnedObject = null;
        string mechanism;
        string reason;
        try {
            spawnedObject = EntitySpawner.SpawnEntityGameObject(
                spawningType,
                spawnedType,
                templateEntity?.Object.Client,
                templateEntity?.GetClientFsms(),
                spawn.PrefabName,
                new Vector3(spawn.Position.X, spawn.Position.Y, spawn.Position.Z),
                spawn.RotationZ,
                out mechanism,
                out reason
            );
        } catch (Exception e) {
            mechanism = "none";
            reason = $"exception:{e.GetType().Name}";
            Logger.Warn($"Exception while resolving spawned entity {id}: {e}");
        }

        if (spawnedObject == null) {
            TestEventLog.Log(
                "entity_spawn_failed",
                ("id", id),
                ("spawner", spawnerName),
                ("spawned", spawnedType.ToString()),
                ("mechanism", mechanism),
                ("reason", reason)
            );
            return;
        }

        KeepInRoom(spawnedObject);

        var processor = new EntityProcessor {
            GameObject = spawnedObject,
            IsSceneHost = IsSceneHost,
            IsSceneHostDetermined = _sceneRoleDetermined,
            LateLoad = true,
            SpawnedId = id,
            SpawnedChildIds = spawn.ChildIds
        }.Process();

        if (!processor.Success) {
            Logger.Warn($"Could not process game object of spawned entity: {spawnedObject.name}");
            TestEventLog.Log(
                "entity_spawn_failed",
                ("id", id),
                ("spawner", spawnerName),
                ("spawned", spawnedType.ToString()),
                ("mechanism", mechanism),
                ("reason", "not_in_registry_after_spawn")
            );
            return;
        }

        TestEventLog.Log(
            "entity_spawn_applied",
            ("id", id),
            ("spawner", spawnerName),
            ("spawned", spawnedType.ToString()),
            ("spawnerId", spawn.SpawnerId == EntitySpawn.NoSpawner ? (object) "none" : spawn.SpawnerId),
            ("childIds", spawn.ChildIds),
            ("mechanism", mechanism),
            ("object", spawnedObject.name),
            ("scene", spawnedObject.scene.name)
        );
    }

    /// <summary>
    /// The pool hands out objects that outlive the room (the first of a prefab it did not have yet, and its stock).
    /// The game recycles its own; nothing does that for ours, and after a takeover one walked on through every room,
    /// unsynced. In the room it goes with the room, and recycling still returns it to the pool.
    /// </summary>
    private static void KeepInRoom(GameObject spawned) {
        var room = SceneManager.GetActiveScene();
        if (spawned.scene == room || spawned.transform.parent != null) return;

        SceneManager.MoveGameObjectToScene(spawned, room);
    }

    /// <summary>
    /// Applies an unreliable entity update (position, scale, animation).
    /// Returns false and buffers the update if the entity isn't ready yet.
    /// </summary>
    public bool HandleEntityUpdate(EntityUpdate update, bool alreadyInSceneUpdate = false) {
        // Scene host owns entity state; updates from peers are ignored.
        if (IsSceneHost) return true;

        if (!_entities.TryGetValue(update.Id, out var entity) || !_sceneRoleDetermined) {
            _lateRescanWanted |= _sceneRoleDetermined;
            BufferEntityUpdate(update);
            return false;
        }

        if (update.UpdateTypes.Contains(EntityUpdateType.Position)) {
            entity.UpdatePosition(update.Position);
        }

        if (update.UpdateTypes.Contains(EntityUpdateType.Scale)) {
            entity.UpdateScale(update.Scale);
        }

        if (update.UpdateTypes.Contains(EntityUpdateType.Animation)) {
            entity.UpdateAnimation(
                update.AnimationId,
                (tk2dSpriteAnimationClip.WrapMode) update.AnimationWrapMode,
                alreadyInSceneUpdate
            );
        }

        return true;
    }

    /// <summary>
    /// Applies a reliable entity update (active state, host FSM data, generic data).
    /// Returns false and buffers the update if the entity isn't ready yet.
    /// </summary>
    public bool HandleReliableEntityUpdate(ReliableEntityUpdate update, bool alreadyInSceneUpdate = false) {
        if (!_entities.TryGetValue(update.Id, out var entity) || !_sceneRoleDetermined) {
            _lateRescanWanted |= _sceneRoleDetermined;
            if (_pendingReliableUpdates.Count >= MaxPendingReliableUpdates) {
                Logger.Error(
                    $"Could not buffer reliable entity update for unknown or undetermined entity {update.Id}: " +
                    $"pending limit of {MaxPendingReliableUpdates} reached; rejecting update"
                );
                return true;
            }

            _pendingReliableUpdates.Enqueue(update);
            return false;
        }

        // Active state and host FSM are driven by the scene host; clients are consumers only.
        if (!IsSceneHost) {
            if (update.UpdateTypes.Contains(EntityUpdateType.Active))
                entity.UpdateIsActive(update.IsActive);

            if (update.UpdateTypes.Contains(EntityUpdateType.HostFsm))
                entity.UpdateHostFsmData(update.HostFsmData);
        }

        if (update.UpdateTypes.Contains(EntityUpdateType.Data))
            entity.UpdateData(update.GenericData, alreadyInSceneUpdate);

        return true;
    }

    /// <summary>
    /// Callback method for when the scene changes. Will clear existing entities and start checking for
    /// new entities.
    /// </summary>
    /// <param name="oldScene">The old scene.</param>
    /// <param name="newScene">The new scene.</param>
    private void OnSceneChanged(Scene oldScene, Scene newScene) {
        Logger.Info("Scene changed, clearing registered entities");
        EntitySpawner.ClearCache();
        _nonEntityPrefabs.Clear();
        ClearEntities();
        ClientGrab.Forget();

        if (!_netClient.IsConnected) return;

        _sceneRoleDetermined = false;
        _lateRescanWanted = false;
        _lateRescanCount = 0;
        _nextLateRescanTime = 0f;
        FindEntitiesInScene(newScene, lateLoad: false);
        DrainPendingUpdates();
    }

    /// <summary>
    /// Callback method for when a scene is loaded.
    /// </summary>
    /// <param name="scene">The scene that is loaded.</param>
    /// <param name="mode">The load scene mode.</param>
    private void OnSceneLoaded(Scene scene, LoadSceneMode mode) {
        var activeScene = SceneManager.GetActiveScene().name;

        // Only the add-on scenes of this room (e.g. "_boss"), by the game's own list of suffixes. A name prefix is
        // not enough: the next room can be "Shellwood_01b", loaded while "Shellwood_01" is still the active scene
        if (scene.name == activeScene || global::GameManager.GetBaseSceneName(scene.name) != activeScene) return;

        Logger.Info($"Additional scene loaded ({scene.name}), looking for entities");
        FindEntitiesInScene(scene, lateLoad: true);
        DrainPendingUpdates();
    }

    /// <summary>
    /// Registers entity objects that were not registered when the scene was entered. A client that enters a scene
    /// while its fight is running gets updates for entity IDs it does not know (the object was not a registered
    /// entity when the scene loaded, e.g. a boss that the fight created or reconfigured since), so those updates
    /// request a bounded number of rescans. Objects that are (part of) a registered entity are skipped.
    /// </summary>
    private void OnUpdateLateRescan() {
        if (!_lateRescanWanted || !_sceneRoleDetermined || IsSceneHost || Time.unscaledTime < _nextLateRescanTime) {
            return;
        }

        _lateRescanWanted = false;
        if (_lateRescanCount >= MaxLateRescans) {
            return;
        }

        _lateRescanCount++;
        _nextLateRescanTime = Time.unscaledTime + LateRescanIntervalSeconds;

        var registered = new HashSet<GameObject>();
        foreach (var entity in _entities.Values) {
            if (entity.Object.Host != null) registered.Add(entity.Object.Host);
            if (entity.Object.Client != null) registered.Add(entity.Object.Client);
        }

        var before = _entities.Count;
        foreach (var obj in CollectEntityCandidates(SceneManager.GetActiveScene())) {
            if (obj == null || IsPartOfRegistered(obj, registered)) continue;

            new EntityProcessor {
                GameObject = obj,
                IsSceneHost = IsSceneHost,
                IsSceneHostDetermined = _sceneRoleDetermined,
                LateLoad = true,
                UseStableSceneId = true
            }.Process();
        }

        var added = _entities.Count - before;
        TestEventLog.Log(
            "entity_late_rescan",
            ("scene", SceneManager.GetActiveScene().name),
            ("attempt", _lateRescanCount),
            ("registered", added),
            ("unknownPending", _pendingEntityUpdates.Count + _pendingReliableUpdates.Count)
        );

        if (added > 0) {
            DrainPendingUpdates();
        }
    }

    private static bool IsPartOfRegistered(GameObject obj, HashSet<GameObject> registered) {
        for (var t = obj.transform; t != null; t = t.parent) {
            if (registered.Contains(t.gameObject)) return true;
        }

        return false;
    }

    /// <summary>
    /// Find entities to register in the given scene.
    /// </summary>
    /// <param name="scene">The scene to find entities in.</param>
    /// <param name="lateLoad">Whether this scene was loaded late.</param>
    private void FindEntitiesInScene(Scene scene, bool lateLoad) {
        var objects = CollectEntityCandidates(scene);

        foreach (var obj in objects) {
            new EntityProcessor {
                GameObject = obj,
                IsSceneHost = IsSceneHost,
                IsSceneHostDetermined = _sceneRoleDetermined,
                LateLoad = lateLoad,
                UseStableSceneId = true
            }.Process();
        }
    }

    /// <summary>
    /// Gathers all GameObjects in the scene that are candidates for entity registration.
    /// Handles EnemyDeathEffects owners and several component-driven object types
    /// (Climber, Walker, BigCentipede, CameraLockArea, DreamPlatform).
    /// </summary>
    private static IEnumerable<GameObject> CollectEntityCandidates(Scene scene) {
        var fromDeathEffects = Object.FindObjectsOfType<EnemyDeathEffects>()
                                     .Where(e => e.gameObject.scene == scene)
                                     .SelectMany(ExpandDeathEffects);

        var fromFsms = Object.FindObjectsOfType<PlayMakerFSM>(true)
                             .Where(fsm => fsm.gameObject.scene == scene)
                             .Select(fsm => fsm.gameObject);

        var fromComponents = new[] {
            Object.FindObjectsOfType<Climber>(true).Select(c => c.gameObject),
            Object.FindObjectsOfType<Walker>(true).Select(c => c.gameObject),
            Object.FindObjectsOfType<BigCentipede>(true).Select(c => c.gameObject),
            Object.FindObjectsOfType<CameraLockArea>(true).Select(c => c.gameObject),
            Object.FindObjectsOfType<DreamPlatform>(true).Select(c => c.gameObject),
        }.SelectMany(x => x);

        return fromDeathEffects
               // Expand each object to itself and all children
               .Concat(fromFsms)
               .SelectMany(obj => obj == null ? [] : obj.GetChildren().Prepend(obj))
               .Concat(fromComponents)
               .Where(obj => obj.scene == scene && !IsCorpseObject(obj))
               .Distinct();
    }

    internal static bool IsCorpseObject(GameObject gameObject) {
        return gameObject.name.StartsWith("corpse", StringComparison.OrdinalIgnoreCase) ||
               gameObject.GetComponent<Corpse>() != null ||
               gameObject.GetComponent<ActiveCorpse>() != null ||
               gameObject.GetComponent<CorpseItems>() != null ||
               gameObject.GetComponentInParent<Corpse>() != null ||
               gameObject.GetComponentInParent<ActiveCorpse>() != null ||
               gameObject.GetComponentInParent<CorpseItems>() != null;
    }

    /// <summary>
    /// Pre-instantiates death effects and returns only their owning game object as an entity candidate.
    /// </summary>
    private static IEnumerable<GameObject> ExpandDeathEffects(EnemyDeathEffects deathEffects) {
        try {
            deathEffects.PreInstantiate();
        } catch (Exception) {
            // PersonalObjectPool objects cannot be pre-instantiated this early.
        }

        return [deathEffects.gameObject];
    }

    /// <summary>
    /// The number of local spawns of entity objects that were ignored because this client is not the scene host.
    /// </summary>
    private int _ignoredClientSpawns;

    /// <summary>
    /// Hook on <c>ObjectPool.Spawn</c>. Runs after the original spawn and forwards entity-type objects to
    /// <see cref="HandlePooledSpawn"/>. Never throws into the game.
    /// </summary>
    private GameObject OnPoolSpawn(
        PoolSpawnOrig orig,
        GameObject prefab,
        Transform parent,
        Vector3 position,
        Quaternion rotation,
        bool stealActiveSpawned
    ) {
        var result = orig(prefab, parent, position, rotation, stealActiveSpawned);

        if (result == null || prefab == null || !_sceneRoleDetermined || EntitySpawner.IsSpawning ||
            !_netClient.IsConnected) {
            return result;
        }

        try {
            HandlePooledSpawn(prefab, result, position, rotation);
        } catch (Exception e) {
            Logger.Warn($"Exception in pool spawn hook for '{prefab.name}': {e}");
        }

        return result;
    }

    /// <summary>
    /// Handle a global pool spawn of the given prefab. Scene host: register and announce entity types. Scene client:
    /// deactivate entity types spawned by local scripts (the host's copy arrives through EntitySpawn).
    /// </summary>
    private void HandlePooledSpawn(GameObject prefab, GameObject result, Vector3 position, Quaternion rotation) {
        var prefabId = prefab.GetInstanceID();
        if (_nonEntityPrefabs.Contains(prefabId)) return;

        if (!EntityRegistry.TryGetEntry(result, out _)) {
            _nonEntityPrefabs.Add(prefabId);
            return;
        }

        var action = FsmExecutionStack.ExecutingAction;

        if (IsSceneHost) {
            OnGameObjectSpawned(
                new EntitySpawnDetails {
                    Type = EntitySpawnType.ObjectPool,
                    Action = action,
                    GameObject = result,
                    Prefab = prefab,
                    Position = position
                }
            );
            return;
        }

        if (!SuppressClientSummons()) return;

        // Already an entity (reused pool object that we created from an EntitySpawn): leave it alone
        foreach (var entity in _entities.Values) {
            if (entity.Object.Host == result || entity.Object.Client == result) return;
        }

        _suppressedClientSpawns++;
        TestEventLog.Log(
            "client_spawn_suppressed",
            ("prefab", prefab.name),
            ("object", result.name),
            ("fsm", action?.Fsm?.Name ?? "none"),
            ("fsmObject", action?.Fsm?.GameObject?.name ?? "none"),
            ("action", action?.GetType().Name ?? "none"),
            ("total", _suppressedClientSpawns)
        );
        ObjectPool.Recycle(result);
    }

    /// <summary>
    /// Find the entity that owns the given spawning object (the object itself or one of its children).
    /// </summary>
    private Entity? FindEntityOfObject(GameObject? spawningObject) {
        if (spawningObject == null) return null;

        foreach (var entity in _entities.Values) {
            var host = entity.Object.Host;
            if (host != null && (host == spawningObject || spawningObject.transform.IsChildOf(host.transform))) {
                return entity;
            }
        }

        return null;
    }

    /// <summary>
    /// Callback method for when a game object is spawned from an existing entity or script.
    /// </summary>
    /// <param name="details">The entity spawn details containing how the entity was spawned.</param>
    /// <returns>Whether an entity was registered from this spawn.</returns>
    private bool OnGameObjectSpawned(EntitySpawnDetails details) {
        // Many spawn actions do not store what they made: never an entity, so its effect must still reach the others
        if (details.GameObject == null) return false;

        if (_entities.Values.Any(e => e.Object.Host == details.GameObject)) {
            Logger.Debug("Spawned object was already a registered entity");
            return true;
        }

        // A scene client must not register entities for objects spawned locally: only the scene host decides on
        // spawned entities and sends them with their ID (see SpawnEntity). Registering here would take a locally
        // chosen ID that can collide with the ID the scene host sends for its own spawn. This happens when a spawning
        // FSM or spawner that is not (or not yet) controlled by the entity system runs locally on a scene client.
        if (_sceneRoleDetermined && !IsSceneHost) {
            if (details.GameObject != null && EntityRegistry.TryGetEntry(details.GameObject, out _)) {
                _ignoredClientSpawns++;
                var spawner = details.Type == EntitySpawnType.EnemySpawnerComponent
                    ? $"spawner '{details.SpawningGameObject?.name}'"
                    : $"FSM '{details.Action?.Fsm?.Name}' on '{details.Action?.Fsm?.GameObject?.name}'";
                Logger.Debug(
                    $"Ignoring local spawn of '{details.GameObject.name}' by {spawner} while not scene host " +
                    $"({_ignoredClientSpawns} so far)"
                );
            }

            return false;
        }

        var processor = new EntityProcessor {
            GameObject = details.GameObject,
            IsSceneHost = IsSceneHost,
            IsSceneHostDetermined = _sceneRoleDetermined,
            LateLoad = true
        }.Process();

        if (!processor.Success) return false;

        if (!IsSceneHost) {
            // Scene role not determined yet: keep the entity registered so that it is initialized correctly once
            // the role is known
            Logger.Debug("Game object was spawned before the scene role was determined");
            return false;
        }

        var spawningGameObject = details.Type switch {
            EntitySpawnType.EnemySpawnerComponent => details.SpawningGameObject,
            _ => details.Action?.Fsm?.GameObject
        };

        // The spawner is an entity (type and ID are sent so clients use that instance as template) or a plain
        // script/director, then the client finds the prefab by name
        var spawnerEntity = FindEntityOfObject(spawningGameObject);

        var topLevel = processor.Entities[0];
        var spawnData = new EntitySpawn {
            Id = topLevel.Id,
            SpawningType = spawnerEntity?.Type ?? topLevel.Type,
            SpawnedType = topLevel.Type,
            SpawnerId = spawnerEntity?.Id ?? EntitySpawn.NoSpawner,
            Position = new Math.Vector3(
                (details.Position ?? details.GameObject.transform.position).x,
                (details.Position ?? details.GameObject.transform.position).y,
                (details.Position ?? details.GameObject.transform.position).z
            ),
            RotationZ = details.GameObject.transform.eulerAngles.z,
            PrefabName = details.Prefab != null ? details.Prefab.name : StripClone(details.GameObject.name)
        };
        for (var i = 1; i < processor.Entities.Count; i++) {
            spawnData.ChildIds.Add(processor.Entities[i].Id);
        }

        var spawnerLabel = spawnerEntity != null
            ? spawnerEntity.Type.ToString()
            : $"none:{spawningGameObject?.name ?? "code"}";
        Logger.Info(
            $"Notifying server of spawner ({spawnerLabel}) spawning entity ({details.GameObject.name}, " +
            $"{topLevel.Type}) with ID {topLevel.Id}"
        );
        _netClient.UpdateManager.SetEntitySpawn(spawnData);
        TestEventLog.Log(
            "entity_spawn_sent",
            ("id", topLevel.Id),
            ("spawner", spawnerLabel),
            ("spawnerId", spawnerEntity != null ? (object) spawnerEntity.Id : "none"),
            ("spawned", topLevel.Type.ToString()),
            ("childIds", spawnData.ChildIds),
            ("mechanism", details.Type switch {
                EntitySpawnType.EnemySpawnerComponent => "EnemySpawner",
                _ => details.Action?.GetType().Name ?? details.Type.ToString()
            }),
            ("pool", details.Type == EntitySpawnType.ObjectPool),
            ("prefab", spawnData.PrefabName),
            ("object", details.GameObject.name)
        );

        return true;
    }

    /// <summary>
    /// Remove the "(Clone)" suffix the game adds to pooled copies.
    /// </summary>
    private static string StripClone(string name) {
        const string suffix = "(Clone)";
        return name.EndsWith(suffix, StringComparison.Ordinal) ? name.Substring(0, name.Length - suffix.Length) : name;
    }

    /// <summary>
    /// Replays buffered updates for entities that are now registered and whose scene role is known.
    /// Updates that still can't be applied remain owned by their respective pending store.
    /// </summary>
    private void DrainPendingUpdates() {
        var pendingEntityUpdates = _pendingEntityUpdates.Values.ToArray();
        _pendingEntityUpdates.Clear();

        foreach (var update in pendingEntityUpdates) {
            if (!HandleEntityUpdate(update)) continue;
            ReleaseUpdate(update);
        }

        // Iterate a snapshot count; newly buffered reliable updates stay in the queue.
        var count = _pendingReliableUpdates.Count;
        for (var i = 0; i < count; i++) {
            var update = _pendingReliableUpdates.Dequeue();
            if (!HandleReliableEntityUpdate(update)) continue;
            ReleaseUpdate(update);
        }
    }

    /// <summary>
    /// Clears all the registered entities, and resets static components.
    /// </summary>
    private void ClearEntities() {
        foreach (var entity in _entities.Values) entity.Destroy();
        _entities.Clear();

        foreach (var pendingUpdate in _pendingEntityUpdates.Values) {
            ReleaseUpdate(pendingUpdate);
        }

        _pendingEntityUpdates.Clear();

        foreach (var pendingUpdate in _pendingReliableUpdates) {
            ReleaseUpdate(pendingUpdate);
        }

        _pendingReliableUpdates.Clear();
        MusicComponent.ClearInstance();
    }

    /// <summary>
    /// Buffers an unreliable update, retaining only the latest value for each update type of an entity.
    /// </summary>
    private void BufferEntityUpdate(EntityUpdate update) {
        if (!_pendingEntityUpdates.TryGetValue(update.Id, out var pending)) {
            _pendingEntityUpdates.Add(update.Id, update);
            return;
        }

        if (update.UpdateTypes.Contains(EntityUpdateType.Position)) {
            pending.UpdateTypes.Add(EntityUpdateType.Position);
            pending.Position = update.Position;
        }

        if (update.UpdateTypes.Contains(EntityUpdateType.Scale)) {
            pending.UpdateTypes.Add(EntityUpdateType.Scale);
            pending.Scale.Merge(update.Scale);
        }

        if (update.UpdateTypes.Contains(EntityUpdateType.Animation)) {
            pending.UpdateTypes.Add(EntityUpdateType.Animation);
            pending.AnimationId = update.AnimationId;
            pending.AnimationWrapMode = update.AnimationWrapMode;
        }

        ReleaseUpdate(update);
    }

    // Once an update is buffered, the pending store owns its lifetime until it is applied or discarded.
    /// <summary>
    /// Discards and returns the buffered entity update packet to the object pool.
    /// </summary>
    /// <param name="update">The update packet to release.</param>
    private static void ReleaseUpdate(BaseEntityUpdate update) {
        switch (update) {
            case EntityUpdate entityUpdate:
                ObjectPool<EntityUpdate>.Return(entityUpdate);
                break;
            case ReliableEntityUpdate reliableEntityUpdate:
                ObjectPool<ReliableEntityUpdate>.Return(reliableEntityUpdate);
                break;
        }
    }

    // Patch: intercept FindGameObject.OnEnter so that entities the system has made inactive are still findable.
    /// <summary>
    /// Detour hook for <c>FindGameObject.OnEnter</c>. Resolves inactive entities by matching their name against registered host objects.
    /// </summary>
    /// <param name="orig">The original method.</param>
    /// <param name="self">The action instance.</param>
    private void OnFindGameObject(Action<FindGameObject> orig, FindGameObject self) {
        orig(self);

        if (self.store.Value != null) return;

        // This particular FSM state finds a Roller via tag; letting our code handle it breaks Blocker Control logic.
        if (self.State.Name == "Can Roller?" && self.Fsm.Name == "Blocker Control") return;

        Logger.Debug($"OnFindGameObject, find failed: looking for '{self.objectName.Value}'");

        // Tag-based finds won't match our entities by name.
        if (self.withTag.Value != "Untagged") return;

        foreach (var entity in _entities.Values) {
            var host = entity.Object.Host;
            // The scene host runs the originals: an inactive one is gone (dead, not spawned), as for the game. A scene
            // client has all of them inactive
            if (host != null && host.name == self.objectName.Value && (!IsSceneHost || host.activeInHierarchy)) {
                self.store.Value = host;
                Logger.Debug($"  Name matches host object of entity: ({entity.Id}, {entity.Type})");
                return;
            }
        }

        Logger.Debug("  Name did not match any entity");
    }
}
