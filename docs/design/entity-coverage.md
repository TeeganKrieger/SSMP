# Entity coverage (500-scene census)

Source: harness census of 500 scenes (492 ok, 8 failed to load), 6524 entities, 6234 registered, 290 unregistered
(51 of them active). All census scenes had SSMP connected and the census instance as scene host.

How candidates are found (`EntityManager.CollectEntityCandidates`): objects with an active `EnemyDeathEffects`, every
object with a `PlayMakerFSM` (inactive included) plus its children, and `Climber`/`Walker`/`BigCentipede`/
`CameraLockArea`/`DreamPlatform`. A candidate becomes an entity when `EntityRegistry` has a matching entry (name
substring, FSM names, parent name). Objects spawned later are only registered through the spawn hooks (FSM spawn
actions, `EnemySpawnerComponent`).

## Result

239 of the 290 unregistered objects are inactive: pool prewarm clones (`GlobalPool(Clone)`, `(Clone)` at the scene
root) and the inactive variant branches of the black thread / normal world switch. They are not a gap, they become
entities when the game spawns or activates them through a hooked path. The real gaps are the 51 active objects and
the types without a registry entry.

| Type | Count (active) | Scenes | Cause | Action |
| --- | --- | --- | --- | --- |
| Brushflit (`Fields Flock Flyer`) | 82 (2) | Bone_East_02/02b/07/14/14b/15/17/24 | no FSM and no registered ancestor; 68 sit in the inactive black thread variant, 12 are pool clones; the 2 active ones were activated by the black thread world state after the scene scan | not a gap for the inactive ones. The 2 active ones need a late activation rescan (not done, see follow ups) |
| ShellwoodGnat | 22 (0) | Arborium_05, Mosstown_03, Shellwood_* | inactive pool clones | none |
| Gloomsac | 8 (0) | Abyss_02b/05/13 | inactive pool clones | none |
| Mossgrub, Marrowmaw | 6 + 2 (0) | Arborium_04 | inactive clones in `GlobalPool(Clone)` | none |
| Choristor | 1 (0) | Library_09 | `Song Pilgrim Target`, scripted target dummy (5 HP, no FSM) | ignore |
| SongAutomatonTiny | 9 (9) | Hang_02, Hang_13 | active clones stacked at one position: spawned by code that is not an FSM spawn action or `EnemySpawnerComponent`, so no spawn hook fired | follow up: needs the spawning component identified in the live scene |
| WoodWasp | 2 (2) | Shellwood_02, Shellwood_26 | clones spawned by the Shellwood Hive, which was not an entity, so the spawn hook found no spawning entry (`Could not find registry entry for spawning type`) | hive registered (below), re-check live |
| Clawmaiden | 1 (1) | Song_17 | clone parked at x=-100 under `Rest Pivot` (inactive pool slot that is active) | ignore |
| ?Enemy (`Lilypad Plat*/Enemy`) | 36 (0) | Arborium_09, Clover_* | real enemy (70 HP, `Control` FSM) with no registry entry; ambiguous name, matched with the parent | registered as `LilypadEnemy` (parent `Lilypad Plat`) |
| ?Control (`Shellwood Hive*/Control`) | 3 (0) | Shellwood_01/02/26 | armoured hive (50 HP, `Control` + `DAMAGE EFFECTS`) that spawns the wasps, no registry entry | registered as `ShellwoodHive` (parent `Shellwood Hive`) |
| ?Slab Alarm Prisoner | 7 (0) | Slab_14, Slab_15 | normal enemy (12 HP, `Control`, `Chain In Place`), no registry entry | registered as `SlabAlarmPrisoner` |
| ?Slab Alarm Prisoner Fly | 4 (0) | Slab_14, Slab_15 | normal enemy (9 HP), no registry entry | registered as `SlabAlarmPrisonerFly` |
| ?Black_Thread_Core | 37 (26) | 36 scenes | black thread shade (190 HP, `DamageHero`, `BlackThreadCore`), `PersistentBoolItem`; HealthManager object but a world switch, not an enemy | world state. The 47 persistent bool items (`Black_Thread_Core`, per scene) are world class and part of the story bundle, so the destroyed state is shared. No entity: live HP sync would need a boss-like fight sync for an optional object |
| ?Black_Thread_Core_Citadel | 10 (1) | Bone_East_26, Hang_03, Library_04/06, Song_* | same as above | world state, no entity |
| ?MossBone Cocoon | 39 (10) | Arborium_04, Tut_02, Tut_03, Weave_03 | 1 HP breakable, no death effects, `PersistentBoolItem` (14 world, 31 personal items); the active ones in Arborium_04 are `(Clone)`s of an `Enemy Respawner` | no entity: persistent bool covers the world ones, the clones reset by design (`PersistentFolderReset`) |
| ?Music Box Bell 1-7, Music Box Bell | 14 + 7 (0) | Arborium_10, Library_16, Song_26 | 0 HP puzzle bells (`BouncePod`, `HarpoonHook`, `TagDamageTaker`), not enemies | ignore here; the music box puzzle state is a separate world sync topic |

## Implemented

- Entity types `SlabAlarmPrisoner`, `SlabAlarmPrisonerFly`, `LilypadEnemy`, `ShellwoodHive` (appended to `EntityType`,
  numbering of existing types unchanged) and their registry entries. No registered type was changed.

### DLC Bay enemies (second census, 605 scenes)

The second census (558 scenes ok) found 19 more active unregistered types in `Bay_*`; all have `Control` as FSM and a
`HealthManager`/`DamageHero` object, they are registered like the other enemies (base name, FSM `Control`, component
`Rotation`; the longest base name wins so `Bay Gull Small Call Variant` beats `Bay Gull Small`): `BayJellyTiny` (51),
`BayJellyGiant`, `BayPrawn`, `BayPrawnKelp`, `BayGullSmall`, `BayGullSmallCall`, `BayGullLarge`, `BaySquid`,
`BayPirateHookshot`, `BayPirateHookFly` (`Bay Pirate Hook Fly Variant`), `BayPirateCannon`, `BayPirateBomber`,
`BayPirateCrab`, the Kelp variants `BayPirateHookFlyKelp`/`BayPirateCannonKelp`/`BayPirateHookshotKelp`, `ClamGoomba`,
`BayPirateCannonReturn`, `BayPirateHookshotReturn`. Inactive only variants (`Bay Pirate Hulk`, `Hulk Kelp Variant`,
`Crab Kelp Variant`, `Cannon - Shard Reactor`, `Jelly Tiny EggHatch Variant`) are not registered on their own: Crab, Cannon
and Jelly Tiny match through the substring rule, Hulk has no entry yet (it is the wave boss like pirate, needs its own
check once active).

Re-check of the earlier registrations against the census data: the `Lilypad Fly` objects (34, 15 active) are
already `LeafGlider` (name `Lilypad Fly`, FSM `Control`), `LilypadEnemy` requires the base name `Enemy` and the parent
`Lilypad Plat`, so the fly cannot match it (its name has no `Enemy`). `Slab Alarm Prisoner` and `... Fly` appear only
inactive (`Slab Prisoner Set (1)`), FSMs `Control` and `Chain In Place`; the entries match name plus `Control` and the
longer `... Fly` name wins over the plain one. The census build predates these entries (`registryType` empty), so no rule
had to change.

## Follow ups (need a live scene)

- Late activation rescan for scene objects that are active only after the black thread world state switches (the 2
  Brushflit); must skip pool clones and only register objects with a stable scene id.
- Song Automaton Tiny clones (Hang_02, Hang_13): find the spawner and hook it.
- Verify that hive spawned wasps in Shellwood_02/26 register through the spawn hook now that the hive is an entity.

### Third pass (census2, 614 scenes): registered types and decisions

Registered (Control or Behaviour FSM, `HealthManager`, `DamageHero`, 25 to 1600 HP): `BayFisherTall`, `BayFisherFly`,
`BayFisherLong` (64/55/64 HP), `BayPirateHulk` (170), `BayPirateHulkKelp` (1100 wave boss, FSMs `Control`,
`Spawn Bombs`, spawns bombs), `BayPirateBoss` (1600, boss), `BayGullHuge` (1000, boss), `ClamAir`, `ClamGround`
(`Behaviour`, 50/25), `WoodtockAdult`, `WoodtockChild` (80/43, `Behaviour`). `BayPirateBoss` and `BayGullHuge` are in
`BossRegistry`. The longest base name wins, so `Bay Pirate Hulk Kelp Variant` beats `Bay Pirate Hulk`.

Already matched by an existing entry, the census build only predates it: `Bay Gull Small Summon Variant`
(`BayGullSmall`), `Bay Jelly Tiny Recycle Variant` (`BayJellyTiny`), the Hulk summoner objects.

Skipped:

| Object | Why |
| --- | --- |
| `Black_Thread_Core`, `Black_Thread_Core_Citadel` | world switch (190 HP shade, `BlackThreadCore`, `PersistentBoolItem`), not an enemy; the destroyed state is a world bool item |
| `MossBone Cocoon` | 1 HP breakable, `EnemyDeathEffectsNoEffect`, persistent bool covers it; the active ones are `Enemy Respawner` clones that reset by design |
| `Brushflit`, `Gloomsac`, `Mossgrub`, `ShellwoodGnat`, `Marrowmaw` | the registry already has them; the unregistered instances are inactive pool clones or sit in the inactive black thread variant; Brushflit has no FSM and is only found through a registered ancestor |
| `Music Box Bell *`, `barnacle_hammocks__*` | 0 HP puzzle objects, not enemies |
| `Blue Angel`, `Blue Angel Bubble` | inactive in the census (Bay_Cave_10 boss), needs a live check of its FSM before registering |

### Stable scene ID (Wraith, Splinter, Cogworker, Slubberlug, Bell Eater)

The entity checks showed different IDs on host and client for five moving enemies (Wraith 48215 vs 2740). The stable
ID hashed the exact bits of every local position in the hierarchy; an enemy that flies or walks from the first frame
sits at a slightly different place when each client registers it, so the hash differed and the client had no entity
with the host's ID (every later check on that type then failed: hp, damage, kill). Positions are now rounded to a 4
unit grid before hashing (`EntityProcessor.StableIdPositionStep`). An enemy that is exactly on a grid boundary can
still differ; objects that move further than the grid between registrations are not covered.
