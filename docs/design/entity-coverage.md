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

## Which fights are boss fights

Decided 2026-12-28: a mini boss is not treated like a boss unless it locks you in the room.

* A boss with a title card or a defeat flag is a boss, whether or not its room shuts (Moorwing, Lugoli, Seth, Skull
  Tyrant).
* A mini boss or elite is none. Where its battle has waves and doors of its own it counts as a gauntlet
  (`GauntletRooms`), which gives going down, joining and the boss health factor without a registry entry.
* `BossRegistry.IsBoss` also decides how carefully an entity is synced. A type that has neither title nor flag and locks
  nothing stays in it and is listed in `MiniBosses`, so that `IsFoughtAsBoss` is false. Only the Gargant Gloom is.

| Fight | Room shuts | Counts |
| --- | --- | --- |
| Skarrgard guard (Ant_02) | yes, one battle gate | as a gauntlet |
| Skarrgard guard (Bone_East_25) | no door that closes (one that only opens, not tried) | no |
| Rock Rollers (Bone_01, Bone_06, Bone_07) | no (Bone_01 has a battle of waves without doors) | no |
| Jailers (Bone_East_04c, Greymoor_05) | no | no |
| Rosary pilgrims (Bonegrave, Shellgrave) | no | no |
| Church Rhino, Roof Crab | no | no |
| Dice pilgrim (Coral_33) | a dice game, no fight | no |
| Gargant Gloom (Abyss_02b) | no | no (was a boss) |

Coral bridge guards, zap guard, Moss Evolver and roosting crowman: no room writes their flags in the scene dumps, so
their rooms are not known. None of them is in the registry, so only a battle with doors would make one count.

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

`Bay Defeat NPC` and `Final Defeat NPC` (children of `Bay Pirate Boss`, FSM `Control`, no health) are registered as
`BayPirateBossDefeatNpc` / `BayPirateBossFinalDefeatNpc`, so that their active state (set by the host's boss FSM at the
end of the fight) reaches the clients. They are `"local_fsm": true` entries: the client copy keeps its own FSMs enabled
(the player must be able to talk to Captain Blueblood and get the Seafarer Crest upgrade and the ending cutscene
themselves), only the activation of the host object is mirrored (never the deactivation, the copy ends its own
conversation), and position, scale, animation and host FSM data are not synced. The boss death interaction block
(`BossDeathTracker`) exempts interactions below such objects. `Final Defeat NPC` is a child entry of `BayPirateBoss`: it
stays part of the boss's client copy, where its reference to the crest shrine (and the shrine itself) is the copy's own. As
a copy of its own it showed the shrine below the switched-off original, so a client got no Seafarer Crest.

`Silk Boss` (Grand Mother Silk) has the component `SilkBlades` for `Hand L|R` and their `Finger Blade L|M|R`. They are not
entities of their own: child entries are matched by name (the blade names repeat under both hands), the parts leave the
hierarchy at run time, and damage, renderer, tint and effect children are not part of the entity data.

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

### Boss sync gaps pass (harness boss table)

Registry fixes:

- `Dancer A`/`Dancer B` were typed `CogworkDancers`. The census puts them in `Clover_10` (`Boss Scene/Dancer Control/Dancer A`,
  580 HP, FSMs `Control`, `Check Corner`, `Check Height`), so they are `CloverDancers` now. `CogworkDancers` has no
  registry entry: `Cog_Dancers` / `Cog_Dancers_boss` are not in the census (no entity list), and the object names are not
  known. Needs a live look at `Cog_Dancers_boss`.
- `RagingConchfly`: entries `Driller A`/`Driller B` with FSM `Death Checker` (placed before the `Conchfly` entries of the
  same name, which win ties otherwise). Coral_11 `Boss Scene/Driller A` (400 HP, `Control` + `Death Checker`) is the
  boss; the Coral_27 drillers (45 HP, only `Control`) stay `Conchfly`. Moderate confidence: the flag (`defeatedCoralDrillers`)
  is inferred from the name, check live in Coral_11.
- `BlueAngel` (new type, appended to `EntityType`): `Blue Angel` (1750 HP, `Control`, `Stun Control`, `Ambient Heatseekers`,
  Bay_Cave_10 `Boss Scene`). The `Blue Angel Bubble` (100 HP, only FSM `Zero HP`) does not match (the entry needs `Control`).
- `BossRegistry` gained `BayPirateHulkKelp` (Kelp Pirate Crew wave boss, `defeatedKelpPirateCrew`, Bay_Cave_11) and `BlueAngel`.

Mini bosses are not new types: their flags are kills of normal enemies that are already registered (Rock Roller =
`Flintbeetle`, Roof Crab = `Craggler`, Rosary Pilgrim = `CovetousPilgrim`, Rhino = `Rhinogrund`, Crowman = `Tallcraw`). The
kill flags sync as world state (and fire `boss_defeat_shared`), the entities already sync as ordinary enemies. Not
registered (not identifiable from the census): Bay town assault (`Bay_01_boss` is not in the census), Bay Island Basement
boss (`Bay_Island_Basement_boss` is not in the census; the basement `Woodtock` enemies are registered), Bonetown boss, the
jailers (Greymoor_05, Bone East), Bone_East_25 / Ant_02 guards, the coral bridge guards, the zap guard, Moss Evolver, dice
pilgrim, roosting crowman (scene and object unknown, or only inactive pool clones). They need a live scene check.
Kelp Pirate Crew has no own type: it is the already registered `BayPirateHulkKelp`.

Flags: all 62 boss defeat flags of the harness table are world class (`Merge: or`, except the marker below); the 4 DLC flags
and the 36 other DLC fields were already class world but `Sync: false` in `save-data.json` (corrected; the loader synced
them anyway). Captain Blueblood's `bayPirateBossDefeated_posX` is a world float with merge `setonce`, category boss.
Story bundle: unchanged. The bundle holds act gates (flags that decide which world variant loads: Last Judge, Phantom, Lace
tower, black thread). The DLC bosses (including Blueblood) gate no act or world variant of the base game, and Mother Silk
(the base game final boss) has no defeat flag and is not in the bundle either, so Blueblood stays plain world state:
a joiner who has not beaten him gets his defeat as the host's world while connected, merged into the save as set once.
