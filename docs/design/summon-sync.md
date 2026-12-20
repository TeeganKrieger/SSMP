# Summon (spawned entity) sync

Status: research plus a first generic implementation (`EntitySpawner`, setting `GenericEntitySpawn`, default on).
Not yet verified live: the three proof of concept targets below need a harness run.

## Host side: how a spawn is detected

Only the scene host detects spawns; scene clients ignore local spawns of registry objects
(`EntityManager.OnGameObjectSpawned`, counter `_ignoredClientSpawns`).

| Mechanism | Hook | Reaches `EntitySpawnEvent` |
| --- | --- | --- |
| `FlingObjectsFromGlobalPool`, `...Vel` | IL hook after `ObjectPoolExtensions.Spawn` (`EntityFsmActions.cs`) | yes, action = the fling action |
| `FlingObjectsFromGlobalPoolTime` | IL hook in `OnUpdate` after `Spawn` | yes |
| `SpawnObjectFromGlobalPool`, `CreateObject` | no IL hook, network data getter (`GetNetworkDataFromAction`) calls the event with `storeObject` | only when the action stores the object |
| `PreSpawnGameObjects` | network data getter checks `storeArray` | yes, per pre-spawned object |
| `EnemySpawner` component | `OnEnemySpawned` in `EnemySpawnerComponent` | yes, `SpawningGameObject` set |
| Not covered | `SpawnObjectFromGlobalPoolV2/Delay/OverTime/OverTimeV2`, `CreateObjectV2`, `SpawnFromPool(V2)`, `FlingObjectsFromGlobalPoolV2/V3/VelTime/TimeActive`, `SpawnRandomObjects*`, `SpawnProjectile(V2)`, `CreateObjectsRandom`, code (`Object.Instantiate` in components, e.g. the Song Automaton Tiny clones) | no |

The Silksong V2 actions are the main hole: most new summons use them. A single choke point exists instead of one hook per
action: every pooled spawn goes through `ObjectPool.Spawn(prefab, parent, position, rotation)`
(`ObjectPoolExtensions.Spawn` forwards to it), every instantiate through `Object.Instantiate`. Hooking `ObjectPool.Spawn`
(pooled) covers all `*GlobalPool*` actions, including V2/V3, with the prefab as argument and the calling action found
through `FsmState.ActiveAction` of the running FSM. This is the recommended next step (not done: it changes hot path
performance and needs a live check).

`OnGameObjectSpawned` flow: already an entity (pool reuse) -> returns true, nothing sent (the entity just gets an Active
update, this is how recycled pool objects stay cheap); scene client -> ignored; otherwise `EntityProcessor` registers the
object (registry match by name, FSM names, parent) with a fresh ID, then `SetEntitySpawn(id, spawnerType, spawnedType)`
is sent (reliable `EntitySpawn` packet: id, spawning type, spawned type; the server forwards it to the other clients in
the scene and replays it in `PlayerEnterScene.EntitySpawnList` for late joiners).

Pooling consequences: a spawned object is only a new entity the first time. The pool clone keeps its entity ID for
reuse. Prewarmed clones (`(Clone)` under `GlobalPool`, census: 3949 pooled objects) are inactive and are not registered
until the game spawns them. Objects that are registered but inactive on the host and activated by an FSM
(pre-placed sets, e.g. `MossBone Crawler Summon` under `Battle Scene`, Bay wave enemies under `Wave N`) are scene
entities with a stable scene ID on all clients, they need no spawn packet, only the Active update.

## Client side: what is needed per mechanism

The client receives (id, spawningType, spawnedType) and must produce a GameObject, which `EntityProcessor` then registers
with `SpawnedId = id`. Per mechanism:

| Mechanism | Client creates the object by |
| --- | --- |
| Global pool spawn (`SpawnObjectFromGlobalPool*`, fling variants) | `prefab.Spawn(pos, rot)` with the prefab from the spawner action |
| `CreateObject(V2)`, `Object.Instantiate` | `Object.Instantiate(prefab)` |
| `PreSpawnGameObjects` | instantiate the prefab inactive (already done by `ApplyNetworkDataFromAction`) and register |
| `EnemySpawner` | `Instantiate(enemyPrefab)` (field on the component) |
| Pre-placed set | nothing, the object exists, only registry coverage is needed |
| Custom code | needs a case in `EntitySpawner` or a hook that emits the prefab |

The prefab is always a serialized reference inside an FSM action of the spawner (or a component field), so the client
can read it from its own copy of the spawner. Per-type cases (the commented Hollow Knight code in `EntitySpawner`) just
hardcode which state/action holds the prefab.

## Chained summons and ID assignment

IDs: scene objects use stable IDs (hash of name and position, collisions probed identically on all clients, see
`entity_id_collision`); spawned objects use the host's counter `_lastId` (first free ID, reset on scene change) and the
ID travels in the packet, so clients never allocate IDs for top-level spawns. A summon that summons works the same way:
the second spawn is detected by the (host) FSM of the first summon, which is an entity, so it gets its own ID and
packet. The spawner is identified only by type; the client takes the first entity of that type as the template, which
is correct while all instances of a type share their FSMs (true for prefab clones). Known weak spots:

- child entities of a spawned entity (registry `children`) get IDs from each side's own `_lastId`, not from the packet:
  they can diverge if the sides allocated a different number of IDs before. Fix: derive child IDs from the parent ID
  (e.g. parent id plus child index in a reserved range) or send them in the packet.
- the spawner ID is not in the packet. If two spawners of the same type have different prefab lists (different FSM data
  on instances), the template is ambiguous. Fix: add the spawner ID (ushort) to `EntitySpawn`.
- spawn position is not sent: the object appears at the origin until the first position update. Fix: add position and
  rotation to `EntitySpawn` (and the parent for children) so the first frame is right.

## Despawn and death

A spawned entity is a normal entity: death goes through `HealthManager`/`EnemyDeathEffects` handling (client object
deactivated, death effects), pool recycling shows as an Active=false update from the host, the next spawn of the same
pool object reuses the entity ID (no packet). Objects the host destroys outright (`Object.Destroy` of a summon) are not
seen as despawn today: `Entity.Destroy` is only called for scene change/clear. A destroyed host object should send
Active=false and the client object should be released; recommended with the `ObjectPool.Spawn`/`Recycle` hook pair.

## Generic implementation (done)

`EntitySpawner.SpawnEntityGameObject` resolves the prefab instead of switching per type:

1. take all FSMs of the spawner template entity (client object, children included);
2. for every action, look at public fields named `gameObject`, `prefab`, `GameObjects`, `prefabs` of type `FsmGameObject`
   or `FsmArray` (reflection, cached per action type);
3. the first prefab for which `EntityRegistry.TryGetEntry(prefab)` returns the spawned type wins; cache per
   (spawning type, spawned type), cleared on scene change;
4. create it like the action would: action type name contains `Pool` -> `prefab.Spawn(...)`, otherwise
   `Object.Instantiate`; the old Grass Ball by name lookup stays as fallback.

Setting `GenericEntitySpawn` in `modsettings*.json` (default true). Off: only the Grass Ball case exists, everything else
fails with `generic_spawn_disabled`. The `NotImplementedException` is gone: failures are logged, not thrown.

Events (`docs/test-events.md`): `entity_spawn_sent` (host: `id`, `spawner`, `spawned`, `mechanism` = action type or
`EnemySpawner`, `object`), `entity_spawn_applied` (client: same plus `mechanism` of the resolved action),
`entity_spawn_failed` (client: `reason`: `prefab_not_found_in_spawner_fsms`, `generic_spawn_disabled`,
`not_in_registry_after_spawn`, `spawn_exception:*`, `exception:*`).

Not covered by the generic path: spawners that are not entities (no registry entry, e.g. DLC enemies registered only
now), prefabs coming from components or a runtime variable (`SetGameObject` before the spawn action fills the field at
run time, so the client sees `null` unless the FSM already ran), `SpawnFromPool` (children of a pool object, scene
objects), and spawn actions without an `EntitySpawnEvent` (see the table above).

## Proof of concept targets

1. Moss Mother (`Mossbone Mother`, Tut_03, type `MossMother`, 120 HP). The census shows pre-placed
   `MossBone Crawler Summon` / `(1)` under `Battle Scene` plus prewarmed `(Clone)` copies (10 HP, FSMs `Summon Control`,
   `Noise Reaction`), and 16 `MossBone Cocoon` (1 HP, `Control`). The registry entry `MossBone Crawler` (`Mossgrub`,
   FSMs `Noise Reaction`/`Summon Control`) matches the crawler summons by rule, yet the census lists them unregistered;
   to check live (was the census taken before the black thread state activated them, or are they filtered as pooled
   clones). Expected mechanism: pre-placed set or global pool spawn, covered by Active updates plus the generic path.
2. Captain Blueblood: not in the census (no entity named blueblood/captain; the only `BlueBlood` objects are the
   `Bone Worm BlueBlood` plasmids in Crawl_*). The DLC scenes `Bay_Fort_06` and `Bay_Fort_16` failed to load (30 s
   timeout) in the census and are the likely location; `Bay_Cave_10` has the `Blue Angel` boss (1750 HP,
   `Ambient Heatseekers` FSM) with `Blue Angel Bubble`. Needs a census of those scenes (load with longer timeout) to list
   its summon actions; then register the boss and run with `mechanism` events.
3. DLC self cloning enemy: not identified from census data alone. Candidates: `Bay Jelly Giant` (11) next to
   `Bay Jelly Tiny` (51, `Jelly Remnants` parent, an `EggHatch Variant` under `Bay Pirate Hulk Kelp Egg Summoner`),
   `Bay Pirate Hulk Kelp Variant` (1100 HP, FSMs `Spawn Bombs`). Tiny jellies are registered since this change, so a
   split or hatch now produces an entity_spawn_sent line when the host spawns them from a registered spawner.

Next steps in order: live run of the three targets with the three events; the `ObjectPool.Spawn` choke point hook;
spawner ID, position and rotation in `EntitySpawn`; child ID derivation; despawn on destroy.


## Implemented: ObjectPool.Spawn hook and packet v2

`EntityManager` hooks `ObjectPool.Spawn(prefab, parent, position, rotation, stealActiveSpawned)`, the one method every
pooled spawn passes through (`ObjectPoolExtensions.Spawn`, all `*GlobalPool*`/`SpawnRandomObjects*`/`Fling*` V1-V3
actions, code). After the original runs:

- prefab ID in the negative cache -> return (effects, chunks and projectiles cost one set lookup);
- `EntityRegistry.TryGetEntry(result)` fails -> add to the negative cache (cleared per scene), return;
- scene host: `OnGameObjectSpawned` with `EntitySpawnType.ObjectPool`; the spawner is the entity that owns the FSM of
  `FsmExecutionStack.ExecutingAction` (or a child of it), otherwise none (battle director FSMs, scene scripts);
- scene client: when `SuppressClientSummons` is on, a not yet registered entity-type object is recycled and
  `client_spawn_suppressed` logged (client entity FSMs are disabled anyway; this catches non-entity scripts running on
  every machine, the Moss Mother and Bay wave directors).

`EntitySpawn` packet (reliable, also in `PlayerEnterScene.EntitySpawnList`, server stores the whole packet per entity):
`Id, SpawningType, SpawnedType` (unchanged) + `SpawnerId` (ushort, `0xFFFF` none) + `Position` (Vector3) + `RotationZ` +
`PrefabName` (string) + `ChildIds` (byte count + ushorts, registration order of child entities). The format changed,
so host, server and clients must run the same build (the addon version check already enforces this).

Client (`EntityManager.SpawnEntity`): prefab is found by `PrefabName` (global pool prefabs, then loaded prefab assets),
falling back to the spawner entity's FSM actions (`SpawnerId` picks the exact instance), spawned at the sent position
under `EntitySpawner.IsSpawning` (so the hook ignores it), registered with the sent ID and child IDs
(`EntityProcessor.SpawnedChildIds`). The "child IDs diverge", "spawner ID missing" and "position not sent" weak spots
above are fixed. Not done: destroy/despawn of host objects that are `Object.Destroy`ed, `Object.Instantiate` summons
from code.
