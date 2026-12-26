// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Work dated 2026-12-16 or earlier comes from the original project's entity-sync branch.
// Changes:
// 2026-09-17: Removed the commented-out Collector spawn jar code
// 2026-12-19: Replaced the unimplemented spawn method with generic prefab lookup by name or spawner FSM
// 2026-12-19: Added prefab caches, an own-spawn flag, spawn position and rotation and a Grass Ball fallback

using System;
using System.Collections.Generic;
using System.Reflection;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Entity;

#nullable enable


/// <summary>
/// Static class that has implementations for spawning entities that are usually spawned by other entities in-game.
/// </summary>
internal static class EntitySpawner {
    /// <summary>
    /// Provider for the setting that enables the generic spawn resolution (<c>ModSettings.GenericEntitySpawn</c>).
    /// Defaults to enabled until the client manager sets it.
    /// </summary>
    public static Func<bool> GenericSpawnEnabled { get; set; } = () => true;

    /// <summary>
    /// Cache of resolved prefabs per (spawning type, spawned type). Cleared on scene change since prefab references
    /// of destroyed scene FSMs are not valid anymore.
    /// </summary>
    private static readonly Dictionary<(EntityType, EntityType), (GameObject Prefab, string Mechanism)> PrefabCache =
        new();

    /// <summary>
    /// Fields that can hold the prefab(s) of a spawning FSM action, per action type.
    /// </summary>
    private static readonly Dictionary<Type, FieldInfo[]> PrefabFields = new();

    /// <summary>Names of the action fields (case-insensitive) that hold a prefab or an array of prefabs.</summary>
    private static readonly string[] PrefabFieldNames = ["gameobject", "prefab", "gameobjects", "prefabs"];

    /// <summary>
    /// Whether this class is currently creating a spawned entity object. The pool spawn hook ignores spawns made
    /// while this is true, so our own spawns are not treated as local spawns of the client.
    /// </summary>
    public static bool IsSpawning { get; private set; }

    /// <summary>
    /// Cache of prefabs found by name (the prefab name sent by the scene host). Cleared on scene change.
    /// </summary>
    private static readonly Dictionary<string, GameObject> PrefabByNameCache = new();

    /// <summary>
    /// Clear the resolved prefab cache.
    /// </summary>
    public static void ClearCache() {
        PrefabCache.Clear();
        PrefabByNameCache.Clear();
    }

    /// <summary>
    /// Spawn the game object for an entity with the given type that is spawned from the other given type.
    /// The prefab is found by the name the scene host sent (global pool prefabs and loaded prefab assets), or, if
    /// that fails, resolved from the spawning entity's own FSM actions (any action with a prefab field whose prefab
    /// matches the registry entry of the spawned type). The object is spawned in the same way as the action does
    /// (global pool or plain instantiate). No per-type cases are needed.
    /// </summary>
    /// <param name="spawningType">The type of the entity that spawns the new entity.</param>
    /// <param name="spawnedType">The type of the spawned entity.</param>
    /// <param name="clientObject">The client game object from the spawning entity, or null if the spawner is not an
    /// entity.</param>
    /// <param name="clientFsms">The list of client FSMs from the spawning entity.</param>
    /// <param name="prefabName">The name of the prefab as sent by the scene host, or empty.</param>
    /// <param name="position">The world position to spawn at.</param>
    /// <param name="rotationZ">The Z rotation in degrees to spawn with.</param>
    /// <param name="mechanism">The name of the action type or mechanism that was used.</param>
    /// <param name="reason">The reason of the failure if the result is null.</param>
    /// <returns>The game object for the spawned entity or null if it could not be created.</returns>
    public static GameObject? SpawnEntityGameObject(
        EntityType spawningType,
        EntityType spawnedType,
        GameObject? clientObject,
        List<PlayMakerFSM>? clientFsms,
        string prefabName,
        Vector3 position,
        float rotationZ,
        out string mechanism,
        out string reason
    ) {
        mechanism = "none";
        reason = "";

        if (!GenericSpawnEnabled()) {
            if (spawnedType == EntityType.GrassBall) {
                mechanism = "grass_ball_legacy";
                var legacy = SpawnGrassBall(clientObject, clientFsms ?? []);
                if (legacy == null) reason = "grass_ball_prefab_not_found";
                return legacy;
            }

            reason = "generic_spawn_disabled";
            return null;
        }

        (GameObject Prefab, string Mechanism) resolved = default;
        var found = false;

        if (!string.IsNullOrEmpty(prefabName) && TryFindPrefabByName(prefabName, out var byName)) {
            resolved = (byName, "ObjectPool");
            found = true;
        }

        if (!found && PrefabCache.TryGetValue((spawningType, spawnedType), out resolved) && resolved.Prefab != null) {
            found = true;
        }

        if (!found && (clientObject != null || clientFsms != null)) {
            IEnumerable<PlayMakerFSM> sourceFsms = clientObject != null
                ? clientObject.GetComponentsInChildren<PlayMakerFSM>(true)
                : clientFsms!;

            if (TryResolvePrefab(sourceFsms, spawnedType, out resolved)) {
                PrefabCache[(spawningType, spawnedType)] = resolved;
                found = true;
            }
        }

        if (!found) {
            if (spawnedType == EntityType.GrassBall) {
                mechanism = "grass_ball_fallback";
                var fallback = SpawnGrassBall(clientObject, clientFsms ?? []);
                if (fallback == null) reason = "prefab_not_found";
                return fallback;
            }

            reason = clientObject == null && clientFsms == null
                ? "prefab_not_found_by_name"
                : "prefab_not_found_in_spawner_fsms";
            return null;
        }

        mechanism = resolved.Mechanism;
        IsSpawning = true;
        try {
            var rotation = Quaternion.Euler(0, 0, rotationZ);
            return IsPoolMechanism(resolved.Mechanism)
                ? resolved.Prefab.Spawn(position, rotation)
                : UnityEngine.Object.Instantiate(resolved.Prefab, position, rotation);
        } catch (Exception e) {
            reason = $"spawn_exception:{e.GetType().Name}";
            Logger.Warn($"Exception while spawning '{resolved.Prefab.name}' ({resolved.Mechanism}): {e}");
            return null;
        } finally {
            IsSpawning = false;
        }
    }

    /// <summary>
    /// Find a prefab (not a scene object) by exact name among the global pool prefabs and the loaded assets.
    /// </summary>
    private static bool TryFindPrefabByName(string name, out GameObject prefab) {
        if (PrefabByNameCache.TryGetValue(name, out prefab) && prefab != null) return true;

        prefab = null!;
        var pool = ObjectPool.instance;
        if (pool != null && pool.pooledObjects != null) {
            foreach (var key in pool.pooledObjects.Keys) {
                if (key != null && key.name == name) {
                    prefab = key;
                    break;
                }
            }
        }

        if (prefab == null) {
            foreach (var candidate in Resources.FindObjectsOfTypeAll<GameObject>()) {
                if (candidate.scene.IsValid() || candidate.name != name) continue;
                prefab = candidate;
                break;
            }
        }

        if (prefab == null) return false;

        PrefabByNameCache[name] = prefab;
        return true;
    }

    /// <summary>
    /// Whether the given spawning action type spawns from the global object pool (as opposed to instantiating).
    /// </summary>
    private static bool IsPoolMechanism(string actionTypeName) =>
        actionTypeName.Contains("Pool", StringComparison.Ordinal);

    /// <summary>
    /// Find the prefab for the spawned type in the actions of the given FSMs.
    /// </summary>
    private static bool TryResolvePrefab(
        IEnumerable<PlayMakerFSM> fsms,
        EntityType spawnedType,
        out (GameObject Prefab, string Mechanism) resolved
    ) {
        resolved = default;

        foreach (var fsm in fsms) {
            foreach (var state in fsm.FsmStates) {
                foreach (var action in state.Actions) {
                    var fields = GetPrefabFields(action.GetType());
                    if (fields.Length == 0) continue;

                    foreach (var field in fields) {
                        foreach (var prefab in GetPrefabs(field.GetValue(action))) {
                            if (prefab == null) continue;
                            if (!EntityRegistry.TryGetEntry(prefab, out var entry) || entry.Type != spawnedType) {
                                continue;
                            }

                            resolved = (prefab, action.GetType().Name);
                            return true;
                        }
                    }
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Get the (cached) fields of an action type that can hold prefab references.
    /// </summary>
    private static FieldInfo[] GetPrefabFields(Type actionType) {
        if (PrefabFields.TryGetValue(actionType, out var cached)) return cached;

        var list = new List<FieldInfo>();
        foreach (var field in actionType.GetFields(BindingFlags.Public | BindingFlags.Instance)) {
            if (Array.IndexOf(PrefabFieldNames, field.Name.ToLowerInvariant()) < 0) continue;
            if (field.FieldType == typeof(FsmGameObject) || field.FieldType == typeof(FsmArray)) list.Add(field);
        }

        return PrefabFields[actionType] = list.ToArray();
    }

    /// <summary>
    /// Get the prefabs held by an FSM variable value.
    /// </summary>
    private static IEnumerable<GameObject?> GetPrefabs(object? value) {
        switch (value) {
            case FsmGameObject fsmGameObject:
                yield return fsmGameObject.Value;
                break;
            case FsmArray { Values: { } values }:
                foreach (var item in values) {
                    if (item is GameObject go) yield return go;
                }

                break;
        }
    }

    /// <summary>
    /// Original GrassBall spawning that looks up the prefab by name. Used as fallback.
    /// </summary>
    private static GameObject? SpawnGrassBall(GameObject? clientObject, List<PlayMakerFSM> clientFsms) {
        IEnumerable<PlayMakerFSM> sourceFsms = clientObject != null
            ? clientObject.GetComponentsInChildren<PlayMakerFSM>(true)
            : clientFsms;

        foreach (var fsm in sourceFsms) {
            foreach (var state in fsm.FsmStates) {
                foreach (var action in state.Actions) {
                    var prefab = action switch {
                        SpawnObjectFromGlobalPool spawnAction => spawnAction.gameObject?.Value,
                        FlingObjectsFromGlobalPool flingAction => flingAction.gameObject?.Value,
                        FlingObjectsFromGlobalPoolVel flingAction => flingAction.gameObject?.Value,
                        FlingObjectsFromGlobalPoolTime flingAction => flingAction.gameObject?.Value,
                        _ => null
                    };

                    if (prefab != null && prefab.name.Equals("Grass Ball", StringComparison.OrdinalIgnoreCase)) {
                        return prefab.Spawn(Vector3.zero, Quaternion.identity);
                    }
                }
            }
        }

        foreach (var prefab in Resources.FindObjectsOfTypeAll<GameObject>()) {
            if (prefab.scene.IsValid() || !prefab.name.Equals("Grass Ball", StringComparison.OrdinalIgnoreCase)) {
                continue;
            }

            return prefab.Spawn(Vector3.zero, Quaternion.identity);
        }

        return null;
    }

    // Legacy Hollow Knight per-type cases, kept for reference of the original mechanisms. Superseded by the generic
    // resolution above (see docs/design/summon-sync.md).
        // Logger.Info($"Trying to spawn entity game object for: {spawningType}, {spawnedType}");
        //
        // if (spawningType == EntityType.ElderBaldur && spawnedType == EntityType.Baldur) {
        //     return SpawnBaldurGameObject(clientFsms[0]);
        // } 
        //
        // if (spawningType == EntityType.VengeflyKing) {
        //     if (spawnedType == EntityType.VengeflySummon) {
        //         return SpawnVengeflySummonObject(clientFsms[0]);
        //     }
        //
        //     if (spawnedType == EntityType.Vengefly) {
        //         return SpawnVengeflyFromKing(clientFsms[0]);
        //     }
        // }
        //
        // if (spawningType == EntityType.VengeflySummon && spawnedType == EntityType.Vengefly) {
        //     return SpawnVengeflyObjectFromSummon(clientObject);
        // }
        //
        // if (spawningType == EntityType.Sporg && spawnedType == EntityType.SporgSpore) {
        //     return SpawnSporgSpore(clientFsms[0]);
        // }
        //
        // if (spawningType == EntityType.OomaCorpse && spawnedType == EntityType.OomaCore) {
        //     return SpawnOomaCoreObject(clientFsms[0]);
        // }
        //
        // if (spawnedType == EntityType.SoulOrb) {
        //     if (spawningType == EntityType.SoulTwister) {
        //         return SpawnSoulTwisterOrbObject(clientFsms[0]);
        //     }
        //     if (spawningType == EntityType.SoulWarrior) {
        //         return SpawnSoulWarriorOrbObject(clientFsms[0]);
        //     }
        //     if (spawningType is EntityType.SoulMaster or EntityType.SoulTyrant) {
        //         return SpawnSoulMasterOrbObject(clientFsms[0]);
        //     }
        //     if (spawningType == EntityType.SoulMasterOrbSpinner) {
        //         return SpawnOrbSpinnerOrbObject(clientFsms[2]);
        //     }
        //
        //     if (spawningType is EntityType.SoulMasterPhase2 or EntityType.SoulTyrantPhase2) {
        //         return SpawnSoulMaster2OrbObject(clientFsms[0]);
        //     }
        // }
        //
        // if (spawningType == EntityType.DungDefender) {
        //     return SpawnDungBallObject(clientFsms[0], spawnedType);
        // }
        //
        // if (spawningType == EntityType.Nosk && spawnedType == EntityType.NoskBlob) {
        //     return SpawnNoskBlobObject(clientFsms[0]);
        // }
        //
        // if (spawningType == EntityType.BrokenVessel && spawnedType == EntityType.InfectedBalloon) {
        //     return SpawnBrokenVesselBalloonObject(clientFsms[7]);
        // }
        //
        // if (spawningType == EntityType.LostKin && spawnedType == EntityType.InfectedBalloon) {
        //     return SpawnBrokenVesselBalloonObject(clientFsms[2]);
        // }
        //
        // if (spawningType == EntityType.MantisPetra && spawnedType == EntityType.MantisPetraScythe) {
        //     return SpawnMantisPetraScytheObject(clientFsms[0]);
        // }
        //
        // if (spawningType == EntityType.Galien && spawnedType == EntityType.GalienMiniScythe) {
        //     // The reason we do not use a hardcoded index from the FSMs is because the Shield Attack FSM is indexed
        //     // differently depending on whether Markoth is in Godhome or not
        //     return SpawnGalienMiniScytheObject(clientFsms.Find(fsm => fsm.Fsm.Name.Equals("Summon Minis")));
        // }
        //
        // if (spawningType == EntityType.Markoth && spawnedType == EntityType.MarkothShield) {
        //     // The reason we do not use a hardcoded index from the FSMs is because the Shield Attack FSM is indexed
        //     // differently depending on whether Markoth is in Godhome or not
        //     return SpawnMarkothShieldObject(clientFsms.Find(fsm => fsm.Fsm.Name.Equals("Shield Attack")));
        // }
        //
        // if (spawningType == EntityType.Kingsmould && spawnedType == EntityType.KingsmouldBlade) {
        //     return SpawnKingsmouldBladeObject(clientFsms[0]);
        // }
        //
        // if (spawningType == EntityType.HornetSentinelSpikes && spawnedType == EntityType.HornetSentinelSpike) {
        //     return SpawnHornetSentinelSpikeObject(clientFsms[0]);
        // }
        //
        // if (spawningType == EntityType.GrimmkinSpawner) {
        //     return SpawnGrimmkinObject(clientFsms[0]);
        // }
        //
        // if (spawningType is EntityType.Grimm or EntityType.NightmareKingGrimm) {
        //     if (spawnedType == EntityType.GrimmFireball) {
        //         return SpawnGrimmFireballObject(clientFsms[0]);
        //     }
        //     
        //     if (spawnedType is EntityType.GrimmBat or EntityType.NightmareKingGrimmBat) {
        //         return SpawnGrimmFirebatObject(clientFsms[0]);
        //     }
        // }
        //
        // if (spawningType is EntityType.Radiance or EntityType.AbsoluteRadiance) {
        //     if (spawnedType == EntityType.RadianceOrb) {
        //         return SpawnRadianceOrb(clientFsms[3]);
        //     }
        //     
        //     if (spawnedType == EntityType.RadianceNail) {
        //         return SpawnRadianceNail(clientFsms[3]);
        //     }
        //
        //     if (spawnedType == EntityType.RadianceNailComb) {
        //         return SpawnRadianceNailComb(clientFsms[3]);
        //     }
        // }
        //
        // if (spawningType == EntityType.RadianceNailComb && spawnedType == EntityType.RadianceNail) {
        //     return SpawnRadianceNailFromComb(clientFsms[0]);
        // }
        //
        // if (spawningType == EntityType.WingedNosk) {
        //     if (spawnedType == EntityType.InfectedBalloon) {
        //         return SpawnInfectedBalloonWingedNoskObject(clientFsms[0]);
        //     }
        //     
        //     if (spawnedType == EntityType.NoskBlob) {
        //         return SpawnWingedNoskBlobObject(clientFsms[0]);
        //     }
        // }
        //
        // if (spawningType == EntityType.WingedNoskGlobDropper && spawnedType == EntityType.NoskBlob) {
        //     return SpawnWingedNoskGlobDropper(clientFsms[0]);
        // }
        //


    // private static GameObject SpawnFromCreateObject(CreateObject action) {
    //     var gameObject = action.gameObject.Value;
    //
    //     var position = Vector3.zero;
    //     var euler = Vector3.zero;
    //     if (action.spawnPoint.Value != null) {
    //         position = action.spawnPoint.Value.transform.position;
    //
    //         if (!action.position.IsNone) {
    //             position += action.position.Value;
    //         }
    //
    //         if (!action.rotation.IsNone) {
    //             euler = action.rotation.Value;
    //         } else {
    //             euler = action.spawnPoint.Value.transform.eulerAngles;
    //         }
    //     } else {
    //         if (!action.position.IsNone) {
    //             position = action.position.Value;
    //         }
    //
    //         if (!action.rotation.IsNone) {
    //             euler = action.rotation.Value;
    //         }
    //     }
    //
    //     var createdObject = Object.Instantiate(gameObject, position, Quaternion.Euler(euler));
    //
    //     return createdObject;
    // }
    //
    // private static GameObject SpawnFromGlobalPool(SpawnObjectFromGlobalPool action, GameObject gameObject) {
    //     var position = Vector3.zero;
    //     var euler = Vector3.up;
    //     if (action.spawnPoint.Value != null) {
    //         position = action.spawnPoint.Value.transform.position;
    //         if (!action.position.IsNone) {
    //             position += action.position.Value;
    //         }
    //
    //         if (action.rotation.IsNone) {
    //             euler = action.spawnPoint.Value.transform.eulerAngles;
    //         } else {
    //             euler = action.rotation.Value;
    //         }
    //     } else {
    //         if (!action.position.IsNone) {
    //             position = action.position.Value;
    //         }
    //
    //         if (!action.rotation.IsNone) {
    //             euler = action.rotation.Value;
    //         }
    //     }
    //
    //     var spawnedObject = gameObject.Spawn(position, Quaternion.Euler(euler));
    //
    //     return spawnedObject;
    // }
    //
    // private static GameObject SpawnFromFlingGlobalPool(FlingObjectsFromGlobalPool action, GameObject gameObject) {
    //     var position = Vector3.zero;
    //     var zero = Vector3.zero;
    //     if (action.spawnPoint.Value != null) {
    //         position = action.spawnPoint.Value.transform.position;
    //         if (!action.position.IsNone) {
    //             position += action.position.Value;
    //         }
    //     } else {
    //         if (!action.position.IsNone) {
    //             position = action.position.Value;
    //         }
    //     }
    //
    //     var spawnedObject = gameObject.Spawn(position, Quaternion.Euler(zero));
    //     return spawnedObject;
    // }
    //
    // private static GameObject SpawnFromFlingGlobalPoolTime(
    //     FlingObjectsFromGlobalPoolTime action, 
    //     GameObject gameObject
    // ) {
    //     var position = Vector3.zero;
    //     var zero = Vector3.zero;
    //     if (action.spawnPoint.Value != null) {
    //         position = action.spawnPoint.Value.transform.position;
    //         if (!action.position.IsNone) {
    //             position += action.position.Value;
    //         }
    //     } else {
    //         if (!action.position.IsNone) {
    //             position = action.position.Value;
    //         }
    //     }
    //
    //     var spawnedObject = gameObject.Spawn(position, Quaternion.Euler(zero));
    //     return spawnedObject;
    // }

    // private static GameObject SpawnBaldurGameObject(PlayMakerFSM fsm) {
    //     var setGameObjectAction = fsm.GetFirstAction<SetGameObject>("Roller");
    //     var spawnAction = fsm.GetFirstAction<SpawnObjectFromGlobalPool>("Fire");
    //
    //     var gameObject = setGameObjectAction.gameObject.Value;
    //
    //     return SpawnFromGlobalPool(spawnAction, gameObject);
    // }
    //
    // private static GameObject SpawnVengeflySummonObject(PlayMakerFSM fsm) {
    //     var action = fsm.GetFirstAction<CreateObject>("Summon");
    //
    //     return SpawnFromCreateObject(action);
    // }
    //
    // private static GameObject SpawnVengeflyObjectFromSummon(GameObject spawningObject) {
    //     var enemySpawner = spawningObject.GetComponent<EnemySpawner>();
    //     if (enemySpawner == null) {
    //         Logger.Error("Could not create Vengefly object from summon because EnemySpawner component is null");
    //         return null;
    //     }
    //
    //     // We check if the object has been created already in the Awake() of the EnemySpawner
    //     // If not, we have to instantiate a new object and return that instead
    //     var spawnedEnemy = enemySpawner.spawnedEnemy;
    //     if (spawnedEnemy == null) {
    //         spawnedEnemy = Object.Instantiate(enemySpawner.enemyPrefab);
    //     }
    //
    //     spawnedEnemy.SetActive(true);
    //     
    //     return spawnedEnemy;
    // }
    //
    // private static GameObject SpawnVengeflyFromKing(PlayMakerFSM fsm) {
    //     var action = fsm.GetFirstAction<PreSpawnGameObjects>("Set GG");
    //     if (action == null) {
    //         return null;
    //     }
    //     
    //     if (action.prefab.Value == null) {
    //         return null;
    //     }
    //     
    //     // Check if the store array exists and needs to be resized
    //     if (!action.storeArray.IsNone) {
    //         var length = action.spawnAmount.Value * action.spawnAmountMultiplier.Value;
    //         if (action.storeArray.Values.Length != length) {
    //             action.storeArray.Resize(length);
    //         }
    //     }
    //
    //     var go = Object.Instantiate(action.prefab.Value);
    //
    //     // Find a space in the store array to store this object in case we are host transferred
    //     // That way, the pre-spawning of objects is already done
    //     if (!action.storeArray.IsNone) {
    //         var arr = action.storeArray.Values;
    //         for (var i = 0; i < arr.Length; i++) {
    //             if (arr[i] == null) {
    //                 arr[i] = go;
    //                 break;
    //             }
    //         }
    //     }
    //
    //     return go;
    // }
    //
    // private static GameObject SpawnOomaCoreObject(PlayMakerFSM fsm) {
    //     var action = fsm.GetAction<CreateObject>("Explode", 3);
    //
    //     return SpawnFromCreateObject(action);
    // }
    //
    // private static GameObject SpawnSporgSpore(PlayMakerFSM fsm) {
    //     var spawnAction = fsm.GetFirstAction<SpawnObjectFromGlobalPool>("Fire");
    //     var gameObject = spawnAction.gameObject.Value;
    //
    //     return SpawnFromGlobalPool(spawnAction, gameObject);
    // }
    //
    // private static GameObject SpawnSoulTwisterOrbObject(PlayMakerFSM fsm) {
    //     var spawnAction = fsm.GetFirstAction<SpawnObjectFromGlobalPool>("Fire");
    //     var gameObject = spawnAction.gameObject.Value;
    //
    //     return SpawnFromGlobalPool(spawnAction, gameObject);
    // }
    //
    // private static GameObject SpawnSoulWarriorOrbObject(PlayMakerFSM fsm) {
    //     var spawnAction = fsm.GetFirstAction<SpawnObjectFromGlobalPool>("Shoot");
    //     var gameObject = spawnAction.gameObject.Value;
    //
    //     return SpawnFromGlobalPool(spawnAction, gameObject);
    // }
    //
    // private static GameObject SpawnSoulMasterOrbObject(PlayMakerFSM fsm) {
    //     var spawnAction = fsm.GetFirstAction<SpawnObjectFromGlobalPool>("Shot");
    //     var gameObject = spawnAction.gameObject.Value;
    //
    //     return SpawnFromGlobalPool(spawnAction, gameObject);
    // }
    //
    // private static GameObject SpawnOrbSpinnerOrbObject(PlayMakerFSM fsm) {
    //     var spawnAction = fsm.GetFirstAction<SpawnObjectFromGlobalPool>("Spawn");
    //     var gameObject = spawnAction.gameObject.Value;
    //
    //     return SpawnFromGlobalPool(spawnAction, gameObject);
    // }
    //
    // private static GameObject SpawnSoulMaster2OrbObject(PlayMakerFSM fsm) {
    //     var spawnAction = fsm.GetFirstAction<SpawnObjectFromGlobalPool>("Spawn Fireball");
    //     var gameObject = spawnAction.gameObject.Value;
    //
    //     return SpawnFromGlobalPool(spawnAction, gameObject);
    // }
    //
    // private static GameObject SpawnDungBallObject(PlayMakerFSM fsm, EntityType spawnedType) {
    //     SpawnObjectFromGlobalPool action;
    //     GameObject gameObject;
    //     
    //     if (spawnedType == EntityType.LargeDungBall) {
    //         action = fsm.GetFirstAction<SpawnObjectFromGlobalPool>("Throw 1");
    //         gameObject = action.gameObject.Value;
    //     } else if (spawnedType == EntityType.SmallDungBall) {
    //         action = fsm.GetFirstAction<SpawnObjectFromGlobalPool>("Erupt Out");
    //         gameObject = action.gameObject.Value;
    //     } else {
    //         throw new InvalidOperationException($"Could not spawn spawned type from Dung Defender: {spawnedType}");
    //     }
    //
    //     return SpawnFromGlobalPool(action, gameObject);
    // }
    //
    // private static GameObject SpawnNoskBlobObject(PlayMakerFSM fsm) {
    //     var action = fsm.GetFirstAction<FlingObjectsFromGlobalPoolTime>("Roof Drop");
    //     var gameObject = action.gameObject.Value;
    //
    //     return SpawnFromFlingGlobalPoolTime(action, gameObject);
    // }
    //
    // private static GameObject SpawnBrokenVesselBalloonObject(PlayMakerFSM fsm) {
    //     var action = fsm.GetFirstAction<SpawnObjectFromGlobalPool>("Spawn");
    //     var gameObject = action.gameObject.Value;
    //
    //     return SpawnFromGlobalPool(action, gameObject);
    // }
    //
    // private static GameObject SpawnMantisPetraScytheObject(PlayMakerFSM fsm) {
    //     var action = fsm.GetFirstAction<SpawnObjectFromGlobalPool>("Shoot");
    //     var gameObject = action.gameObject.Value;
    //
    //     return SpawnFromGlobalPool(action, gameObject);
    // }
    //
    // private static GameObject SpawnGalienMiniScytheObject(PlayMakerFSM fsm) {
    //     var action = fsm.GetFirstAction<CreateObject>("Summon");
    //
    //     return SpawnFromCreateObject(action);
    // }
    //
    // private static GameObject SpawnMarkothShieldObject(PlayMakerFSM fsm) {
    //     var action = fsm.GetFirstAction<CreateObject>("Init");
    //
    //     return SpawnFromCreateObject(action);
    // }
    //
    // private static GameObject SpawnKingsmouldBladeObject(PlayMakerFSM fsm) {
    //     var action = fsm.GetFirstAction<CreateObject>("Throw");
    //
    //     return SpawnFromCreateObject(action);
    // }
    //
    // private static GameObject SpawnHornetSentinelSpikeObject(PlayMakerFSM fsm) {
    //     var action = fsm.GetFirstAction<SpawnObjectFromGlobalPool>("Spawn 1");
    //     var gameObject = action.gameObject.Value;
    //
    //     return SpawnFromGlobalPool(action, gameObject);
    // }
    //
    // private static GameObject SpawnGrimmkinObject(PlayMakerFSM fsm) {
    //     var action = fsm.GetFirstAction<CreateObject>("Level 3");
    //
    //     return SpawnFromCreateObject(action);
    // }
    //
    // private static GameObject SpawnGrimmFireballObject(PlayMakerFSM fsm) {
    //     var action = fsm.GetFirstAction<SpawnObjectFromGlobalPool>("Fire Low R");
    //     var gameObject = action.gameObject.Value;
    //
    //     return SpawnFromGlobalPool(action, gameObject);
    // }
    //
    // private static GameObject SpawnGrimmFirebatObject(PlayMakerFSM fsm) {
    //     var action = fsm.GetFirstAction<SpawnObjectFromGlobalPool>("Firebat 1");
    //     var gameObject = action.gameObject.Value;
    //
    //     return SpawnFromGlobalPool(action, gameObject);
    // }
    //
    // private static GameObject SpawnRadianceOrb(PlayMakerFSM fsm) {
    //     var action = fsm.GetFirstAction<SpawnObjectFromGlobalPool>("Spawn Fireball");
    //     var gameObject = action.gameObject.Value;
    //
    //     return SpawnFromGlobalPool(action, gameObject);
    // }
    //
    // private static GameObject SpawnRadianceNail(PlayMakerFSM fsm) {
    //     var action = fsm.GetFirstAction<SpawnObjectFromGlobalPool>("CW Spawn");
    //     var gameObject = action.gameObject.Value;
    //
    //     return SpawnFromGlobalPool(action, gameObject);
    // }
    //
    // private static GameObject SpawnRadianceNailComb(PlayMakerFSM fsm) {
    //     var action = fsm.GetFirstAction<SpawnObjectFromGlobalPool>("Comb Top");
    //     var gameObject = action.gameObject.Value;
    //
    //     return SpawnFromGlobalPool(action, gameObject);
    // }
    //
    // private static GameObject SpawnRadianceNailFromComb(PlayMakerFSM fsm) {
    //     var action = fsm.GetFirstAction<SpawnObjectFromGlobalPool>("RG1");
    //     var gameObject = action.gameObject.Value;
    //
    //     return SpawnFromGlobalPool(action, gameObject);
    // }
    //
    // private static GameObject SpawnInfectedBalloonWingedNoskObject(PlayMakerFSM fsm) {
    //     var action = fsm.GetFirstAction<SpawnObjectFromGlobalPool>("Summon");
    //     var gameObject = action.gameObject.Value;
    //
    //     return SpawnFromGlobalPool(action, gameObject);
    // }
    //
    // private static GameObject SpawnWingedNoskBlobObject(PlayMakerFSM fsm) {
    //     var action = fsm.GetFirstAction<FlingObjectsFromGlobalPool>("Spit 1");
    //     var gameObject = action.gameObject.Value;
    //
    //     return SpawnFromFlingGlobalPool(action, gameObject);
    // }
    //
    // private static GameObject SpawnWingedNoskGlobDropper(PlayMakerFSM fsm) {
    //     var action = fsm.GetFirstAction<FlingObjectsFromGlobalPool>("Drop");
    //     var gameObject = action.gameObject.Value;
    //
    //     return SpawnFromFlingGlobalPool(action, gameObject);
    // }
}
