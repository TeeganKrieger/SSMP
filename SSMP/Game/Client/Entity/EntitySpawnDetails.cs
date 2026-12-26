// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Work dated 2026-12-16 or earlier comes from the original project's entity-sync branch.
// Changes:
// 2026-08-05 to 2026-09-17: Added spawning game object for component spawns and removed the spawn jar type
// 2026-12-19: Added object pool spawn type with prefab and position; FSM action is now optional
// 2026-12-24: Added spawn type for a waiting enemy let out by a corpse

using HutongGames.PlayMaker;
using UnityEngine;
#pragma warning disable CS8618 // Non-nullable field must contain a non-null value when exiting constructor. Consider adding the 'required' modifier or declaring as nullable.

namespace SSMP.Game.Client.Entity; 

/// <summary>
/// Class that holds the details for how an entity was spawned on the host client. 
/// </summary>
internal class EntitySpawnDetails {
    /// <summary>
    /// The type of the spawn.
    /// </summary>
    public EntitySpawnType Type { get; init; }
    
    /// <summary>
    /// The FSM action responsible for spawning the entity, when the spawn came from an FSM action.
    /// </summary>
    public FsmStateAction? Action { get; init; }

    /// <summary>
    /// The game object responsible for spawning the entity, when the spawn came from an entity component.
    /// </summary>
    public GameObject? SpawningGameObject { get; init; }
    
    /// <summary>
    /// The game object that was spawned.
    /// </summary>
    public GameObject GameObject { get; init; }

    /// <summary>
    /// The prefab the object was spawned from (global pool spawns only).
    /// </summary>
    public GameObject? Prefab { get; init; }

    /// <summary>
    /// The world position at spawn time (global pool spawns only, otherwise read from the object).
    /// </summary>
    public Vector3? Position { get; init; }
}

/// <summary>
/// Enumeration of types of possible spawns for the entity.
/// </summary>
internal enum EntitySpawnType {
    FsmAction,
    EnemySpawnerComponent,

    /// <summary>
    /// Detected at the <c>ObjectPool.Spawn</c> choke point; the spawner (if any) is the executing FSM action.
    /// </summary>
    ObjectPool,

    /// <summary>An enemy that waited switched off and was let out by a corpse.</summary>
    LetOut

}
