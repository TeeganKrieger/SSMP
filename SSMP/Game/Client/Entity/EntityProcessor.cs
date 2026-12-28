// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Work dated 2026-12-16 or earlier comes from the original project's entity-sync branch.
// Changes:
// 2026-08-01: Stable entity IDs from scene, hierarchy names and position
// 2026-12-19: Child IDs from spawns, ID collision probing, rounded positions, entity type resolved per object
// 2026-12-20: Late-loaded host entities get the current health epoch; flock flyer IDs ignore position
// 2026-12-21: Scene change handler moved to SceneEvents, which runs every handler
// 2026-12-28: Stable IDs use the positions a room was loaded with, not where its scripts have moved things since

using System;
using System.Collections.Generic;
using System.Linq;
using SSMP.Networking.Client;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

// ReSharper disable ConditionIsAlwaysTrueOrFalseAccordingToNullableAPIContract
// ReSharper disable NullCoalescingConditionIsAlwaysNotNullAccordingToAPIContract
#pragma warning disable CS8618 // Non-nullable field must contain a non-null value when exiting constructor. Consider
// adding the 'required' modifier or declaring as nullable.
#pragma warning disable CS8625 // Cannot convert null literal to non-nullable reference type.

namespace SSMP.Game.Client.Entity;

/// <summary>
/// Data processing class that receives a set of parameters and processing a given game object into an entity if
/// applicable. Will recursively process children of the game object as well and report success and the list of
/// entities created.
/// </summary>
internal class EntityProcessor {
    /// <summary>
    /// Reference to the dictionary of entities from the entity manager.
    /// </summary>
    private static Dictionary<ushort, Entity> _entities;

    /// <summary>
    /// The net client used to pass onto constructed entities.
    /// </summary>
    private static NetClient _netClient;

    /// <summary>
    /// The last used entity ID.
    /// </summary>
    private static ushort _lastId;

    /// <summary>
    /// The scene host epoch most recently assigned to this client by the server, used to initialize late-loaded
    /// entities (which are registered after the role was determined) with the current epoch instead of 0.
    /// </summary>
    public static uint CurrentSceneHostEpoch { get; set; }

    /// <summary>
    /// The game object to process.
    /// </summary>
    public GameObject GameObject { get; init; }

    /// <summary>
    /// Whether the local client is the scene host.
    /// </summary>
    public bool IsSceneHost { get; init; }

    /// <summary>
    /// Whether the scene host is determined for this scene locally.
    /// </summary>
    public bool IsSceneHostDetermined { get; init; }

    /// <summary>
    /// Whether the processing of this entity should happen under the assumption that was a late load of the
    /// game object.
    /// </summary>
    public bool LateLoad { get; init; }

    /// <summary>
    /// Whether IDs should be derived from stable scene object data instead of discovery order.
    /// </summary>
    public bool UseStableSceneId { get; init; }

    /// <summary>
    /// Whether the game object was spawned and should have the designated ID.
    /// </summary>
    public ushort? SpawnedId { get; init; }

    /// <summary>
    /// The IDs the scene host assigned to the child entities of a spawned entity, in registration order. When set,
    /// children take these IDs instead of the local counter so both sides agree.
    /// </summary>
    public IReadOnlyList<ushort>? SpawnedChildIds { get; init; }

    /// <summary>
    /// Index of the next entry of <see cref="SpawnedChildIds"/> to use.
    /// </summary>
    private int _childIdIndex;

    /// <summary>
    /// The list of entities that were created during the processing.
    /// </summary>
    public List<Entity> Entities { get; } = new();

    /// <summary>
    /// Whether the processing of the entity was a success.
    /// </summary>
    public bool Success => Entities.Count > 0;

    /// <summary>
    /// Initialize the entity processor with a reference to the entity dict and the net client.
    /// </summary>
    /// <param name="entities">A reference to the dictionary of entities from the entity manager.</param>
    /// <param name="netClient">The net client instance to pass onto constructed entities.</param>
    public static void Initialize(Dictionary<ushort, Entity> entities, NetClient netClient) {
        _entities = entities;
        _netClient = netClient;

        SSMP.Util.SceneEvents.ActiveSceneChanged += (_, _) => { _lastId = 0; };
    }

    /// <summary>
    /// Process the game object set in this instance with the parameter set in this instance.
    /// </summary>
    /// <returns>The instance of this class for convenience.</returns>
    public EntityProcessor Process() {
        Process(GameObject);
        return this;
    }

    /// <summary>
    /// Process the given game object to (potentially) become an entity. Check for child objects as well and will
    /// recursively process those.
    /// </summary>
    /// <param name="gameObject">The game object to process.</param>
    /// <param name="entries">Entity registry entries to check against for the entity or null to use all
    /// top-level entries.</param>
    /// <param name="parentClientObject">The client object of the parent entity for this entity or null if no such
    /// parent exists.</param>
    private void Process(
        GameObject gameObject,
        IEnumerable<EntityRegistryEntry> entries = null,
        GameObject parentClientObject = null
    ) {
        EntityRegistryEntry foundEntry;

        // If the given entries are null, query the entity registry for all top-level entries
        // Otherwise only use the given entries (used for child entities)
        if (entries == null) {
            if (!EntityRegistry.TryGetEntry(gameObject, out foundEntry)) {
                return;
            }
        } else {
            if (!EntityRegistry.TryGetEntry(entries, gameObject, out foundEntry)) {
                return;
            }
        }

        ushort id;

        // If a spawned ID is defined we check whether an entity with the given ID already exists
        // Otherwise we find a new ID that isn't used yet
        if (SpawnedId.HasValue && gameObject == GameObject) {
            id = SpawnedId.Value;

            if (_entities.ContainsKey(id)) {
                Logger.Warn(
                    $"Tried registering entity with forced ID ({id}), but an entity with the ID already exists"
                );
                return;
            }
        } else if (SpawnedChildIds != null && _childIdIndex < SpawnedChildIds.Count &&
                   !_entities.ContainsKey(SpawnedChildIds[_childIdIndex])) {
            id = SpawnedChildIds[_childIdIndex++];
        } else if (UseStableSceneId) {
            id = GetStableSceneId(gameObject, !PositionlessIdTypes.Contains(foundEntry.Type));

            if (_entities.TryGetValue(id, out var existingEntity)) {
                if (existingEntity.Object.Host == gameObject) {
                    return;
                }

                // A 16-bit hash collides now and then (two objects with the same name and position, or simply the
                // hash). Probe for the next free ID; every client processes the scene in the same order, so they
                // resolve the collision the same way.
                var stableId = id;
                var otherName = existingEntity.Object.Host != null ? existingEntity.Object.Host.name : "destroyed";
                do {
                    id++;
                } while (_entities.ContainsKey(id) && id != stableId);

                if (id == stableId) {
                    Logger.Error("Could not register entity because ID space is full!");
                    return;
                }

                Logger.Info(
                    $"Stable entity ID collision ({stableId}) between '{otherName}' and '{gameObject.name}', using {id}"
                );
                TestEventLog.Log(
                    "entity_id_collision",
                    ("stableId", stableId),
                    ("id", id),
                    ("existing", otherName),
                    ("object", gameObject.name)
                );
            }
        } else {
            if (_entities.Count >= ushort.MaxValue) {
                Logger.Error("Could not register entity because ID space is full!");
                return;
            }

            // First find a usable ID that is not registered to an entity already
            while (_entities.ContainsKey(_lastId)) {
                _lastId++;
            }

            id = _lastId;
            _lastId++;
        }

        // Get the array of component types for the entity or create an empty one if it is null
        var componentTypes = foundEntry.ComponentTypes ?? [];
        var entityType = EntityRegistry.ResolveType(foundEntry, gameObject);

        // Depending on whether a parent object was given we create the entity with this parent object
        Entity entity;
        if (parentClientObject == null) {
            Logger.Info($"Registering entity ({entityType}) '{gameObject.name}' with ID '{id}'");

            entity = new Entity(
                _netClient,
                id,
                entityType,
                gameObject,
                types: componentTypes
            );
        } else {
            Logger.Info(
                $"Registering entity ({entityType}) '{gameObject.name}' with ID '{id}' with parent: {parentClientObject.name}"
            );

            // Find the correct child of the client object of the parent entity
            var clientObject = parentClientObject.GetChildren()
                                                 .FirstOrDefault(c => {
                                                         if (Entities.Any(processedEntity =>
                                                                 processedEntity.Object.Client == c
                                                             )) {
                                                             return false;
                                                         }

                                                         return c.name.Contains(foundEntry.BaseObjectName);
                                                     }
                                                 );
            if (clientObject == null) {
                Logger.Warn("Could not find child of client object of parent entity");
                return;
            }

            Logger.Debug(
                $"Found child of client object of parent entity: {clientObject.name}, {clientObject.GetInstanceID()}"
            );

            entity = new Entity(
                _netClient,
                id,
                entityType,
                gameObject,
                clientObject,
                componentTypes
            );
        }

        _entities[id] = entity;

        Entities.Add(entity);

        // If this entry has child entries, we recursively check the children of the object as well
        if (foundEntry.Children != null) {
            foreach (var childObj in gameObject.GetChildren()) {
                Process(childObj, foundEntry.Children, entity.Object.Client);
            }
        }

        if (LateLoad && IsSceneHostDetermined) {
            if (IsSceneHost) {
                // Since this is a late load it needs to be initialized as host if we are the scene host
                entity.InitializeHost(CurrentSceneHostEpoch);
            } else {
                // Since this is a late load we need to update the 'active' state of the entity
                entity.UpdateIsActive(true);
            }
        }
    }

    /// <summary>
    /// Grid size (world units) the object positions are rounded to when deriving a stable scene ID.
    /// </summary>
    private const float StableIdPositionStep = 4f;

    /// <summary>
    /// Types whose objects move away from their start position before every client has registered them (the flock
    /// flyers of Brushflit scatter at random as soon as the scene loads), so the quantised position gave each client a
    /// different ID and the client had no copy of the host's entity. Their scene names are unique ("Fields Flock Flyer
    /// (2)"), so the hierarchy names alone identify them.
    /// </summary>
    private static readonly HashSet<EntityType> PositionlessIdTypes = [EntityType.Brushflit];

    /// <summary>
    /// Creates the same ID for a static scene object even when another client has a different set or discovery order.
    /// </summary>
    private static ushort GetStableSceneId(GameObject gameObject, bool includePosition = true) {
        const uint offset = 2166136261;
        const uint prime = 16777619;
        var hash = offset;
        var hierarchy = new Stack<Transform>();

        for (var current = gameObject.transform; current != null; current = current.parent) {
            hierarchy.Push(current);
        }

        AddString(gameObject.scene.name);
        while (hierarchy.Count > 0) {
            var current = hierarchy.Pop();
            AddString(current.name);
            // Quantised: enemies that fly or walk from the moment the scene loads sit at slightly different
            // positions when each client registers them, so exact bits gave different IDs per client (Wraith,
            // Splinter, Cogworker, Slubberlug, Bell Eater in the entity checks)
            if (!includePosition) {
                continue;
            }

            // As the room was loaded: its scripts may already have moved the object, and not for every player alike
            var position = AuthoredPositions.Of(current);
            AddInt(Quantise(position.x));
            AddInt(Quantise(position.y));
            AddInt(Quantise(position.z));
        }

        return (ushort) (hash ^ hash >> 16);

        static int Quantise(float value) => (int) System.Math.Round(value / StableIdPositionStep);

        void AddString(string value) {
            foreach (var character in value) {
                hash = (hash ^ character) * prime;
            }
        }

        void AddInt(int value) {
            unchecked {
                hash = (hash ^ (byte) value) * prime;
                hash = (hash ^ (byte) (value >> 8)) * prime;
                hash = (hash ^ (byte) (value >> 16)) * prime;
                hash = (hash ^ (byte) (value >> 24)) * prime;
            }
        }
    }
}
