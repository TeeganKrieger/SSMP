# Own saves and host-authoritative world sync (design, phase 1)

> **Superseded for saves (2026-12-24):** the own-save + merge-back part is replaced by `world-bound-saves.md`. The
> world/personal classification and the live world sync below still apply.

Status: steps 1-4 and 6 implemented (class table, own slot at join, world overlay, personal data no longer synced); steps 5-10
not yet. Decided by the project owner: every player keeps and loads their own save slot;
the world state is synced and the host's world is the source of truth while connected; personal progress is never
synced; world changes made in a session are written into each player's own save; on conflict the host wins while
connected, but a player's own save never loses world progress.

Companion files (generated, see `docs/design/tools/classify_save_fields.py`):

* `docs/design/save-field-classes.json` - every PlayerData field of the game DLL (1521, of which 1327 are in
  `save-data.json`), class, category, reason, merge rule, plus the persistent item rules and counts.
* `docs/design/save-item-classes.csv` - every persistent bool/int/geo rock item of `save-data.json` (4471) with its class.

Game build checked: 1.1.33404 (`game-ref/Managed/Assembly-CSharp.dll`, inspected with Mono.Cecil, nothing of it is
committed).

## 1. How the current system works

### 1.1 Data model

* `SSMP/Resource/save-data.json` (`SaveDataMapping`, `SSMP/Game/Client/Save/SaveDataMapping.cs`) maps what is synced.
  Sections: `playerData` (1327 fields), `geoRocks` (33), `persistentBoolItems` (3441), `persistentIntItems` (464) and the
  list-typed variable names. Each entry has `Sync`, `SyncType` (`Player` or `Server`), `IgnoreSceneHost`, `VarType`,
  `Additive` and optionally `InitialValue`. The save data index (ushort) is the position in the file, assigned in
  `SaveDataMapping.Initialize` (PlayerData first, then geo rocks, persistent bools, persistent ints).
* Today almost everything in `playerData` is `SyncType: Player, IgnoreSceneHost: true` (1314 of 1327). Only 9 are
  `Server`: `FisherWalkerDirection`, `bossRushMode`, `newDatTraitorLord`, `permadeathMode`, `unlockedNewBossStatue` and the
  four string sets `scenesEncounteredBench`, `scenesEncounteredCocoon`, `scenesMapped`, `scenesVisited` (additive).
  All 3441 + 464 + 33 scene items are `Server` (shared), none `Player`.
  So today "world state" in the sense of this design (`defeated*`, `opened*`, bellway unlocks, ...) is per player
  and travels in `ServerSaveData.PlayerSaveData[authKey]`, while collectibles in scenes are shared.
* Server side: `ServerSaveData` (`SSMP/Game/Server/Save/ServerSaveData.cs`) has `GlobalSaveData` (index -> encoded
  value, `Server` entries) and `PlayerSaveData[authKey]` (`Player` entries). `GetCurrentSaveData(authKey)` merges both and
  sets `CurrentSave.NewForPlayer` when the auth key has no entry yet.
* Persistence of the server data: `ModServerManager` (host's game). On start (`ModServerManager.cs` ~l.139-175)
  `GlobalSaveData = SaveManager.GetCurrentSaveData(true)` (from the host's loaded slot), then
  `<config>/user<slot>.modsav` (`ModSaveFile`, JSON) is read: `PlayerSaveData` of the remote players, and its
  `GlobalSaveData` merged over the host's. The host's own player entry is `GetCurrentSaveData(false)`. On every native
  save (`EventHooks.GameManagerSaveGame` -> `OnGameSave`) the file is written without the host's auth key. The standalone
  `SSMPServer` has no persistence (its save file code is commented out).

### 1.2 Client send path (`SaveManager`)

* `OnUpdatePlayerDataChecks` (every 0.1 s) diffs the synced simple PlayerData fields against `_lastPlayerData`, compound
  fields (string/int lists, hash sets) by hash (`OnUpdateCompounds`), JSON-typed game objects (Tools, Collectables, ...)
  once per second (`OnUpdateJsonFields`). All go through `CheckSendSaveUpdate`: not connected or `permadeathMode == 2`
  -> nothing; `IgnoreSceneHost == false` and not scene host -> only bool `true` is sent ("progress").
* `OnSceneChanged` (l.339) collects `GeoRock`, `PersistentBoolItem`, `PersistentIntItem` of the new scene into
  `_persistentFsmData`. `OnUpdatePersistents` polls them after the server told the client its scene role
  (`EntityManager.IsSceneRoleDetermined`) and `TrySendPersistentUpdate` (l.767) applies the rules: equal to the last
  server value -> skip; equal to what the game's own `SceneData` stores -> "loaded from local save", skip, or, if the
  server has another value, re-apply the server value (`save_stale_local_value`); during the 1.5 s load window only the
  scene host sends and only values the server lacks; afterwards the scene host sends everything and others only
  progress (bool true, int increased, geo rock fewer hits).

### 1.3 Server receive path (`ServerManager.OnSaveUpdate`, l.2015)

Finds the key (geo rock / PlayerData / persistent bool / persistent int), validates and re-encodes the value, checks
`IgnoreSceneHost`/scene host and `IsProgressUpdate` (l.2620; items additionally need the sender to be in the item's
scene). `SyncType.Player` -> stored in `PlayerSaveData[sender]`, and for `defeated*` flags `ShareDefeatFlag` (l.2573,
`boss_defeat_shared`) also stores/sends them to the other players in the same scene. `SyncType.Server` -> additive merge
(`Additive`: int delta, string list/hash set union), `GlobalSaveData[index] = value`, broadcast to the others.
`/worlddata` (`TryGetPersistentWorldData`, `TrySetPlayerDataWorldData`) reads/writes the same stores for tests.

### 1.4 Join flow today

`UiManager.OnConnectRequested` -> `RunWithMultiplayerSaves` (waits for the `<save dir>/ssmp` folder swap,
`MultiplayerSaveLocation`) -> `ClientManager.Connect` -> server replies with `ServerInfo` (`CurrentSave` =
`GetCurrentSaveData(authKey)`) -> `ClientManager.OnClientConnect` (l.753): with full synchronisation and no auto
connect `SaveManager.SetSaveWithData` applies every value to the live `PlayerData`/`SceneData` (`UpdateSaveWithData`,
which also writes persistent items into `SceneData`) and `UiManager.EnterGameFromMultiplayerMenu(NewForPlayer)` calls
`GM.RunStartNewGame()` (new player: the applied save is re-applied at the first non-menu scene, `_newGameSave`) or
`GM.ContinueGame()`. No save slot is ever chosen, so `GameManager.profileID` stays 0; the game's saves go to slot 0
(`user.dat`), which `EventHooks.OnGameManagerSaveGame` blocks in the multiplayer folder (`save_slot0_blocked`). Without
full synchronisation the same method opens `UiManager.OpenSaveSlotSelection` (the game's own slot screen, hooks on
`GameManager.StartNewGame`/`ContinueGame`) - the infrastructure for "pick a local slot while connected" already exists.
The host uses the same slot selection before starting its server (`OnStartHostRequested`), and `IsHostingServer` makes
its game ignore `Player` data and the full save from its own server.

### 1.5 Recent non-host progress changes (kept or replaced)

`save_update_sent/received/relayed/skipped` (observability, keep), non-host progress accepted (`IsProgressUpdate`, keep for
world keys), `/worlddata` (keep, extend with class), `boss_defeat_shared` (replaced by world sync of `defeated*`),
`save_stale_local_value` (becomes the generic "host re-asserts world value", see 3.5), `save_slot0_blocked` (should
disappear for joiners).

## 2. Field classification

### 2.1 Method

Names + types from the DLL (`PlayerData` has 1521 public fields) classified by the rules in
`tools/classify_save_fields.py`: exact lists (abilities such as `hasWalljump`/`hasDash`/`hasDoubleJump`/`hasSuperJump`/
`hasHarpoonDash`/`hasNeedolin`..., stats `health*`/`silk*`/`heartPieces`, currency `geo`/`ShellShards`/`Temp*Store`, inventory
types `Tools`/`ToolEquips`/`Collectables`/`Relics`/`MateriumCollected`/`MementosDeposited`/`QuestCompletionData`/
`EnemyJournalKillData`/`StoryEvents`, map `scenes*`/`placedMarkers`/`Has*Map`/`hasPin*`/`hasMarker*`/`visited*`, respawn
`respawn*`/`HeroCorpse*`/`atBench`), prefix patterns for NPC/dialogue/shop/quest state (`Met*`, `Seen*`, `*Convo*`, `*Dlg*`,
`*Offered`, `Purchased*`, `Collected*`, NPC name prefixes), and world patterns (`defeated*`, `encountered*` with a boss,
`opened*`, `*_oneWay`, `*shortcut*`, `*gate*`, `*break/broke/broken`, `explodeWall*`, `*battleComplete*`, `*clearedOut*`,
`Unlocked*Station/Tube`, `bellShrine*`, `blackThreadWorld`, `act2Started`, `act3_*`, `fixerBridge*`). Then about 100
manual overrides after reading the results (listed at the end of the script).

### 2.2 Counts

PlayerData fields in `save-data.json` (1327):

| Class | Count | Main categories |
| --- | --- | --- |
| world | 297 | boss 98 (`defeated*`, boss `encountered*`), gate 71, arena 54, fast_travel 30, world_event 24, breakable 16, act 4 |
| personal | 1001 | npc/quest/dialogue 515, ui/seen 133, map 127, collectible 85, inventory 31, ability 31, stats 14, respawn 20, currency 12, mode 12, maze 10, shop 9, cheat 2 |
| unsure | 29 | recommendation in the file: 17 world, 12 personal (see 5.1) |

PlayerData fields in the game DLL but **not** in `save-data.json`: 194 (world 41, personal 152, unsure 1), all from the
Bay/Seafarers content (`bay*`, `Bay*`, `Boatbug*`, `tavern*`, `smeebug*`, `DiscoveredLocation_*`, `UnlockedBaySubmersible`,
`tempRespawn*`, `nonLethalRespawn*`, `hazardRespawnLocation`, `disablePause`, ...). They are not synced today at all. They are
classified in the JSON with `inSaveData: false`; step 1 adds them to the mapping (world ones are the ones that matter).

Scene items (`save-item-classes.csv` now has 4471 rows: 2490 world, 1981 personal; the table below is the breakdown of
the first classification):

| Class | Count | Categories |
| --- | --- | --- |
| world | 2130 | gate/lever/wall/plate/lift/bridge/breakable 875, arena (`Battle Scene*`) 36, black thread 68, default (enemy kill flags and other objects without a personal pattern, **unverified**) 1151 |
| personal | 1572 | visual (Remasker/Secret Mask/hints) 548, currency (geo, rosary strings/caches, shell shard fossils, geo rocks) 475, pickups (`Collectable Item Pickup*`, chests, heart piece, silk spool) 227, silk (silkcatcher plant, silk grub cocoon, health cocoon) 137, NPC state 135, memory orbs 50 |
| unsure | 236 | loot breakables (`break_spool_*`, sacks, junk piles) 214, summons pins 11, cutscene triggers 11 |

World PlayerData merge rules in the JSON (`merge`): `or` 240 (bool), `session` 82 (non-monotonic: arena/respawn flags,
floats, enums, strings: the value of the session wins), `max` 3, `bundle` (story bundle, D1).

Transient state is personal (`TRANSIENT` in `classify_save_fields.py`, category `transient`): timers and float counters
(`CrawbellTimer`, `GrowstoneTimer`, `splinterQueenSproutTimer`), the per-tick enemy counter
`enemyGroupAnt04` and the toggling `CrawbellCrawsInside`. Clients that are not the hosting player send world PlayerData
only as monotonic progress (`SaveManager.IsMonotonicProgress`: bool true, `max` int that increased, `union` collections);
floats/enums/strings of the world are sent by the host only.

Notable consequences of the new classes: all 297 world PlayerData flags change from per-player (`Player`) to shared
(`Server`); the 4 `scenes*` sets, `FisherWalkerDirection`... become personal / not synced (map exploration is personal);
1572 persistent items that are shared today (pickups, currency) become personal.

### 2.3 Persistent items: component types (verified in the DLL) and detection

Types that hold a `PersistentBoolItem` (field, `GetComponent` or `AddComponent`) in `Assembly-CSharp`:
`Lever`, `Lever_tk2d`, `JoinedLevers`, `Gate`, `TempGate`, `TimelineGate`, `Trapdoor`, `SmashableTile`, `CrankPlat`, `DialDoorBridge`,
`TrapBridgeExtend`, `ExtenderPlatsController`, `HarpoonRingSlideLock`, `ItemReceptacle`, `LiftControl`, `ManualLift`, `WeaverLift`,
`WeaverLiftButton`, `SuspendedPlatformBase`, `PersistentActivator`, `PersistentPressurePlate`, `BattleScene`, `BellBench`,
`BlackThreadCore`, `BlackThreadImpacter`, `CogCylinderPuzzle`, `TriggerEnterEvent`, `TriggerActivateGameObject` (activate once),
`HealthManager`/`EnemyDeathEffects` (persistent enemy kill), `Breakable` (`persistent`, `silkDropsPersistent`),
`LifebloodState`/`LifebloodPustule`, `GrassCut`, `Remasker`, `Unmasker`, `CollectableItemPickup`, `CurrencyObjectBase`
(`CurrencyObject<T>`), `SilkGrubCocoon`, `SilkcatcherPlant`, `HealthCocoon`, `HazardRespawnRestore`, `DreamPlant`/`DreamPlantOrb`,
`MemoryOrbGroup`, `InspectDoor.promptPersistent`, `ReelbugSource`. `PersistentIntItem` holders: `RosaryCache`, `BreakableHolder`,
`Lever.persistentDirection`, `LiftControl`, `HitSlidePlatform`, `StateChangeSequence`, `BouncePodSequence`, `ThreadSpinner`,
`BasicNPC`/`BasicNPCBoolTest`/`RandomSpeechNPC` (`stateTracker`), `SilkRationMachine`, `ShellFossilMimicSpawn`,
`ActivateRandomObjectsPersistent`; `GeoRock` (own `GeoRockData`). `PersistentItem<T>` also has `saveCondition`
(`PlayerDataTest`) and `dontSave`, which the existing code does not look at.
`Breakable` has the drop fields `smallGeoDrops`, `mediumGeoDrops`, `largeGeoDrops`, `largeSmoothGeoDrops`, `shellShardDrops`,
`silkDrops`, `itemDropGroups`, `flingObjectRegister`; `BreakableHolder` has `payoutPerHit`/`finalPayout`/`totalHits`.
The scene assets are not available offline, so the per-item table can only use the object name. Detection plan:

1. **Table**: `(scene, id)` -> class from `save-data.json` (the generated `Class` column). Authoritative, also usable by the
   standalone server (no Unity).
2. **Runtime component probe** for items not in the table (new content, renamed objects): at the same place
   `OnSceneChanged` already inspects `Breakable`/`VinePlatform`/`DreamPlant` on the owner: personal when the owner has
   `CollectableItemPickup`, `CurrencyObjectBase`, `RosaryCache`, `SilkGrubCocoon`, `SilkcatcherPlant`, `HealthCocoon`,
   `Remasker`/`Unmasker`, `BasicNPC`/`RandomSpeechNPC`/`ThreadSpinner`, `MemoryOrbGroup`, `BreakableHolder`, or a `Breakable` that
   has geo/shell shard/silk/item drops and no gate role; world when it has `Lever`, `Gate`/`TempGate`/`TimelineGate`,
   `BattleScene`, `Black Thread*`, `PersistentActivator`/`PersistentPressurePlate`, lifts, bridges, `HealthManager` (enemy kill
   flags follow the scene host, who owns the entity).
3. **Name fallback** (the regex rules in the script), then **default world** with a once-per-item log
   `persistent_item_class` (`basis:"default"`) so unverified items show up in the harness.
4. A harness audit event (`scene_items_classified`, per scene, lists id, class, basis, component names) lets the harness walk
   all scenes once and regenerate/confirm the table; items whose probe disagrees with the table are logged.

Enemies are world on purpose: enemy entities are owned and simulated by the scene host, so their persistent kill flag has to
follow the host's world (otherwise the joiner's save says "dead" while the host's enemy exists). The 214 loot breakables
are the unsure bulk (5.1, D3).

## 3. The new join flow

### 3.1 Choosing the slot (client)

Reuse what exists. After the server accepted the connection (`ClientManager.OnClientConnect`), for full
synchronisation, in place of `SetSaveWithData` + `EnterGameFromMultiplayerMenu`, call the same
`UiManager.OpenSaveSlotSelection` the non-full-sync path and the host path use. The game's own save slot screen is shown
(it reads `<save dir>/ssmp`, since `MultiplayerSaveLocation` is already active for the connect), the player picks
or creates a slot, the game loads it (`GameManager.LoadGameFromUI(int)` / `UIManager.UIContinueGame(int)` /
`UIStartNewGame`) and the existing hooks `GameManagerContinueGame`/`GameManagerStartNewGame` fire the callback. Back
button -> disconnect (as in the non-full-sync path). `profileID` is now 1-4, so the save to slot 0 never happens and
`save_slot0_blocked` is expected to stay silent for joiners.

Harness friendliness: the host path is already scripted through the slot screen. Add a client setting / launch argument
`--ssmp-join-slot=<n>` (env `SSMP_JOIN_SLOT`, same style as `--ssmp-instance`): when set, `OnClientConnect` skips the
screen and calls `GameManager.LoadGameFromUI(n)` + continue, or starts a new game in slot n when the slot file does not
exist. Log `join_slot_selected` either way. The "slots 0/1/2" of the harness stay SSMP instances; save slots 1-4 become the
harness's own saves (copies of the personal 100% save for boss tests, as agreed).

### 3.2 The world snapshot

`ServerInfo.CurrentSave` keeps its wire format (`CurrentSave`: `SaveData` dictionary, `NewForPlayer`) but its content
becomes the **world snapshot**: `GlobalSaveData` filtered to world keys. `NewForPlayer` is dropped from the logic
(the field can stay for protocol stability until the next protocol bump). The server never sends
personal values and never stores them.

The client keeps the snapshot in `SaveManager` as `_hostWorld` (key -> encoded value) and handles it in the slot-selection
callback, **after** the slot is loaded:

1. `CaptureOwnWorld()`: for every world key present in the snapshot (and every world PlayerData key for the merge, see 4)
   record the player's own loaded value in `_ownBaseline` (PlayerData fields, `SceneData.persistentBools/Ints` entries).
   Done before anything is overwritten. Event `world_baseline_captured`.
2. `ApplyHostWorld()`: the existing `ApplySaveData`/`UpdateSaveWithData` machinery, filtered to world keys, writes the
   host values into the live `PlayerData` and `SceneData`. A new game starts from `SetupNewPlayerData`, which resets
   things, so, as `_newGameSave` does today, the overlay is (re)applied at the first non-menu scene change. Events
   `world_overlay_applied` (counts) and a rate-limited `world_overlay_diff` per key where own and host differ.

World keys absent from the snapshot are not touched (lenient rule, decision D4): the host only knows items of scenes
it visited; absent means unknown, not default.

### 3.3 Late joiners and scene transitions

* A late joiner gets the snapshot at connect (`GlobalSaveData` is the live world, including everything other players
  changed so far). The server broadcasts every accepted world change (`save_update_relayed outcome:"broadcast"`), so the
  snapshot of a later joiner is complete.
* Scene transitions: the persistent items of the next scene are read by the game from `SceneData`, which already contains
  the host values for every key of the snapshot (written at join and by each received update). Items the host has no entry
  for load from the player's own `SceneData` (D4). Receiving a world update for a scene the player is not in only needs the
  `SceneData` write, which `UpdateSaveWithData` already does.
* Scene entry check (replaces `save_stale_local_value` for world keys): after the scene role is known, items whose current
  value differs from the host value although the change is not from gameplay (equal to the own `SceneData`/baseline value)
  are overwritten with the host value (`world_item_overridden`). The existing 1.5 s load window logic is reused.
* The same check applies to PlayerData world keys: game code that re-asserts the player's own value (an FSM that sets a
  flag from local state) must not be sent; compare against `_knownServerValues` for PlayerData too (today only persistent
  items have this check).

### 3.4 Bosses and arenas

`defeated*` (and boss `encountered*`) are world keys. Boss and arena logic runs on the scene host (the existing
`EntityManager` model) and reads the host game's `PlayerData`. With world flags host-authoritative and overlaid on every
joiner, the scene host's flags equal the world's, whoever the scene host is: when the host leaves the scene and the joiner
becomes scene host, her flags are the world's flags and the fight/skip decision is unchanged. A boss killed in a scene sets
`defeatedX` on the scene host (`IgnoreSceneHost: true`, sent at once), the server stores it in `GlobalSaveData` and
broadcasts it to everyone, in the scene or not; `ShareDefeatFlag`/`boss_defeat_shared` become unnecessary (kept as a
shim until step 5, then replaced by `boss_defeat_world`). Battle scene items (`Battle Scene*`, world/arena) already work
the same way. Rewards are personal: killing a boss gives each player in the scene their own pickups (the heart/mask item
after a boss is a `CollectableItemPickup`, personal) and abilities must be picked up by each player (example: Sister
Splinter dies for everyone; `hasWalljump` and the pickup scene are personal, so every player has to collect the wall climb
herself). The unlocking of the area is the shared world state, collecting the ability is not.

Exception (decision after the Widow test): a reward that the defeat or bind sequence grants **directly** (no pickup on
the ground, e.g. Needolin from Widow's bind) is given to all players, also those not in the arena or offline at that
time, because the defeat flag is world state and the reward would otherwise be unobtainable. Only the scene host can
bind/interact with the dying boss (killing-blow player would be nicer but needs a host transfer, possible later); the
others see the sequence. Pickups stay personal. See `docs/design/boss-rewards.md`.

### 3.5 Host-wins while connected (live)

Receiving a world update always applies it (existing). A player's own write to a world key is sent only if it is progress
(bool true, int increased) and, for non-monotonic keys (`session` merge), only by the scene host (existing
`IgnoreSceneHost` semantics, to be set per key from the class table). If the player's value differs from the host value
without a gameplay change (the load case above), the host value is re-applied.

## 4. Save writing

### 4.1 What each side saves

* **Host**: saves its slot exactly as in single player. The world changes of joiners arrive through the same update
  path and modify the host's `PlayerData`/`SceneData`, so they are in the host's own save. The host does not store anything
  for others any more (no `PlayerSaveData`, no `.modsav`).
* **Joiner**: saves her own slot through the game's normal save (`GameManager.SaveGame`, auto saves, return to menu).
  The live `PlayerData`/`SceneData` contain the host's values for the overlaid world keys. The file written must be
  `merged = f(own baseline, session value)` per world key:

| Merge rule | Applies to | Written value |
| --- | --- | --- |
| `or` | world bools that only turn true | `own || session` |
| `max` | world ints where larger = progress | `max(own, session)` |
| `union` | string lists, hash sets, int lists | union |
| `session` | non-monotonic world values (arena respawn flags, positions, enums) | the session value if it was changed during the session, otherwise own |
| `bundle` | story bundle (D1) | `own` unless "Adopt host's story progress" is on, then `own || session` for all bundle keys together |
| personal | everything else | the live value (unchanged by the host) |

  Scene items: bool `own || session`, int `max` (persistent ints encode `-1` as 255, use the decoded value). Items that
  are in the own save but not in the snapshot are not touched.
* **How**: `GameManager.SaveGame(int, ...)` runs `SaveLevelState` and `PreparePlayerDataForSave` and then queues the actual
  serialisation with `SaveDataUtility.AddTaskToAsyncQueue`; `SaveGameData` holds **references** to the live `PlayerData` and
  `SceneData` (`SaveGameData(PlayerData, SceneData)`, also built by `CreateSaveGameData`/`GetSaveGameData` for restore
  points). So mutating the live objects around the save would race with the async serialisation, and swapping values back
  would be visible to the game in between. Proposal: hook the `SaveGameData(PlayerData, SceneData)` constructor (the common
  sink of all callers, to be confirmed with the ilcheck tool in step 6) and hand it a **merged shallow clone**: a copy of the
  `PlayerData` public fields (the way `ResetLastPlayerData` already clones) with the world fields replaced by merged values
  (new list/set objects), and a copy of the `SceneData` persistent collections with merged items. Live objects keep showing
  the host world. Restore points use the same constructor, so they are consistent.
* **End of the session** (disconnect, host leaves, quit to menu): `FinalizeWorld()` once, before the game's return-to-menu
  save: write the merged values into the live objects (`or` of own and session) and clear `_ownBaseline`. After that the
  player keeps the session's world progress and her own extras are back. If the client crashes, the last periodic save
  already contained the merge; only changes since then are lost, as in single player.
* Personal keys are never overwritten by the host and never sent, so the player's own tools, crests, abilities, quests, map
  and currency are exactly what she earned, including in the session.

### 4.2 What the server stores

Only `GlobalSaveData` (world keys) in memory, seeded from the host's loaded slot (`GetCurrentSaveData(world only)`) and
updated by accepted updates. Two things stop being stored: `PlayerSaveData` of other players, and the host's own
`PlayerSaveData` entry. `ModServerManager` no longer writes `user<slot>.modsav`.

### 4.3 Existing `.modsav` data

Ignore by default: the file is not read after the switch, not deleted or rewritten (`legacy_modsav_ignored` logged once with
the player count). Its `globalSaveData` is a subset of what the host's own save already holds (the host saved those through
the game), so nothing of the world is lost. The players' personal progress in it is the one thing that is "lost":
players who played only through a host's server have their personal progress there and in the slot 0 file in their
`ssmp` folder. Optional migration (step 9, off by default): the server offers the legacy blob of an auth key once;
the client, when it creates a **new** slot while connected, can accept "import progress from this server" and the blob is
applied with the existing `_newGameSave` mechanism (personal keys only, world keys of the blob are dropped). No automatic
merge into existing slots.

## 5. Decisions and edge cases

### 5.1 Decisions of the owner

All decisions are made; the class table (`save-field-classes.json`, `Class`/`Merge`/`StoryBundle` in `save-data.json`)
reflects them and has no `unsure` rows any more.

| # | Question | Decision |
| --- | --- | --- |
| D1 | Host in Act 3, joiner in Act 1 (superseded by world-bound saves: the setting and its UI toggle are removed) | **Story bundle** (below): world while connected (overlay), but at save time the bundle is **not** merged into the joiner's save unless she turns on "Adopt host's story progress", and then the whole bundle is merged together (all-or-nothing). Save-time behaviour is step 6; the class table flag, the setting, the UI toggle and the overlay event are implemented. |
| D2 | Boss `encountered*` flags | **World** (shared). The joiner skips the first-encounter intro. (Two `encountered*` flags are no boss encounter but a creature that is seen once and leaves, and are personal: `encounteredVampireGnat_07`, `encounteredWhiteCloverstagMid`. The area intro flags `encounteredPharloomEdge`, `encounteredSurfaceEdge` are personal, D9; `encounteredSilk` and `encounteredPharloomEdgeAct3` are in the story bundle.) |
| D3 | Loot breakables, enemy kill flags, geo rocks | Loot breakables (`break_spool_*`, sacks, junk piles, 214 items), summons pins and cutscene triggers **personal**; persistent enemy kill flags **world**; geo/rosary rocks **personal** (all 33 geo rocks). The runtime probe (2.3, step 7) decides new items by their drop fields. |
| D4 | Host lacks an entry for an item | **Lenient**: the joiner keeps her own value (the overlay only writes keys the host has a value for). |
| D5 | `permadeathMode`/`bossRushMode`/boss statue fields | **Personal**. `ServerSaveData.IsSteelSoul`, the death wipe in `ServerManager.OnPlayerDeath` and the `permadeathMode == 2` send guard lose their purpose. TODO in code (step 8): the server wipe can no longer trigger (the field is not on the server); a Steel Soul joiner who dies loses her own save on her own client. Nothing was removed that would break it. |
| D6 | Legacy `.modsav` | **Ignored**, no import now (`legacy_modsav_ignored`). The file is left untouched. |
| D7 | Soft-lock protection | `/return` command and safe respawn (step 10, **implemented**, see 5.3). |
| D8 | Standalone `SSMPServer` world persistence | **Out of scope.** |
| D9 | The 29 `unsure` PlayerData fields | The `recommend` column was taken (17 world, 12 personal; the story ones that belong to the bundle are world, see below). |

#### The story bundle (D1)

The bundle is a small explicit set of story-critical keys (`StoryBundle: true`, merge rule `bundle`):

* PlayerData, act flags (verified in the game build 1.1.33404): `blackThreadWorld`, `act2Started`, `act3_wokeUp`,
  `act3_enclaveWakeSceneCompleted`. These are the only `act*`/`blackThread*` world-phase fields of `PlayerData`.
* Act transition story events: `completedAbyssAscent`, `CompletedRedMemory`, `completedCog10_abyssBattle`,
  `EncounteredLostLace`.
* Act-gate bosses and their encounter flags, so that the gate boss is never dead without the act change:
  `encounteredSilk` (the Silk Mother encounter, the fight that leads into Act 3), `encounteredPharloomEdgeAct3`,
  `encounteredLastJudge`/`defeatedLastJudge`, `encounteredPhantom`/`defeatedPhantom`,
  `encounteredLaceTower`/`defeatedLaceTower`.
* Scene items: all 68 `black_thread` items (`Black_Thread_Core*`, `black_thread_impacter*`, `pustule_set*`), Act 3 world state.

**This list is derived from the PlayerData names and the owner's description, not from running the game.** There is no
`defeatedSilk` field in the game build (the final Silk Mother fight and the endings are tracked through scene items and
`CompletedEndings`, which is personal). The act-2 transition boss and the act-3 start flag therefore need a confirmation
with the harness: play the transition and check with `story_bundle_overlay`/`/worlddata` which keys flip together with
`act2Started`/`blackThreadWorld`, then adjust `STORY_BUNDLE` in `docs/design/tools/classify_save_fields.py` and re-run
`apply_class_table.py` (the list lives in the script only; the mapping reads the flag).

Behaviour: while connected the bundle is world state like the rest (host overlay, host wins, synced both ways).
At save time (step 6): by default `FinalizeWorld` and the save-time merge keep the joiner's **own value for every bundle
key**; with the per-player setting **Adopt host's story progress** (`ModSettings.AdoptStoryProgress`, default off;
checkbox row in the difficulty panel of the multiplayer connect menu, launch argument `--ssmp-adopt-story` or
`SSMP_ADOPT_STORY=1` for the harness) the whole bundle is merged (`or`) into her save together. Never partially. In this
round only the overlay while connected exists (`story_bundle_overlay`); nothing of the bundle is persisted or reverted yet,
so until step 6 the joiner's save file contains the overlaid bundle values like all other world values.

Waking up in Act 3 (`act3_wokeUp`) is the exception (`StoryWake`): a joined save that still has to wake up keeps its own
value in an Act 3 world and plays the cutscene of Song_Tower_Destroyed; every other joiner gets true there, so the
host's state never starts it. An own save already in Act 3 keeps a wake-up done in the session. A respawn point in that
room that would not run the cutscene is moved to a bench (`safe_respawn` reason `act3_intro_point`).

### 5.2 Edge cases

* **Different act**: see D1 (story bundle). Overlay applies in memory; `blackThreadWorld`-dependent persistent items follow the host.
* **Joiner lacks abilities** to reach places the host is in: no gating is added (she travels with the existing teleport
  feature to a player, which does not check abilities). She can be placed where she cannot leave (no wall climb/dash).
  Mitigation (D7): a self-service return command that uses her own respawn point and does not count as death; the
  server-side `MayTeleport` already refuses memory scenes. Her pickups there are personal, she can still collect abilities
  that are in the host's world.
* **Death/respawn**: respawn markers, `HeroCorpse*`, `hazardRespawn*` are personal and come from her own save. A bench she
  sits at in the host's world becomes her respawn point; if that is in a scene her save never visited (exploration is
  personal), she could load into an unreachable area solo. Rule: at `FinalizeWorld`, if `respawnScene` is not in
  the baseline `scenesVisited` and not in the merged world, restore the baseline respawn.
* **Benches / fast travel**: bellway/ventrica station and tube unlocks, `bellShrine*`, Bay `DiscoveredLocation_*` and the
  submersible are world (shared network). A bench is "unlocked" when she sits at it (map pin and `scenesEncounteredBench`
  are personal, so her map shows only her benches).
* **Host leaves**: the host's server ends, all clients disconnect: `FinalizeWorld()` runs, the live world is the merge
  of own and session. There is no host migration (the server is the host's process).
* **Key pickup that is also a gate**: the key (`Collectables`, `collectedWardKey`, `HasSlabKey*`, items from
  `CollectableItemPickup`) is personal; the door/lock (`Gate`, `ItemReceptacle`, `opened*`) is world. Whoever has the key
  opens the door for everyone; the other players do not need the key. A world door the host already opened cannot be
  "re-locked" for a player who has no key. Toll gates: the gate is world, the rosaries paid are personal.
* **Pickups the host collected in a world gated area**: personal items stay in the joiner's scene (visible, collectable by
  her) even if the host already took them; that is intended.
* **Persistent ints that decrease or reset** (arena/enemy respawn): `session` merge, scene host only.
* **Joiner connects to different hosts**: her save accumulates the union of the worlds she has been in (OR rule). Intended.
* **Item in `SceneData` and a PlayerData bool for the same event** (e.g. `Lever.playerDataBool`, `CollectableItemPickup.
  playerDataBool`): both are classified by their own key; a lever (world item) with a personal PlayerData bool would split
  state. The table check in step 1 flags such pairs (class mismatch between an item and the PlayerData bool its component
  names).
* **Cheat/debug fields** (`isInvincible`, `infiniteAirJump`) stay `Sync:false`.

### 5.3 Soft-lock mitigations: `/return` and safe respawn (D7, step 10, implemented)

The design was thin, so the following was decided.

* **`/return`** (alias `/home`, `/return force`): a **client** command (`ClientReturnManager`), because everything it needs
  is local and it must also work for the host. It uses the game's own `GameManager.ReadyForRespawn(false)`, the
  scene transition that the death sequence makes after the hero died, towards the respawn point (temporary respawn
  if set, otherwise the saved bench). The hero is alive, so no death handling runs: geo, silk and health are kept,
  nothing is saved, the death counter and corpse (`HeroCorpse*`) are untouched. If the saved respawn point is invalid
  a bench from `scenesEncounteredBench` is written to the respawn fields first (the game would send her to `Tut_01`).
* **Permission**: server setting `AllowReturn` (default true, synced to the clients with the other settings); the host
  is always allowed. Authorized players are not exempt (the client does not know the flag), which is acceptable
  because the default is on.
* **Safety**: 15 s cooldown; refused in scene transitions (hint: `/unstick`), memories, at a bench and while dead or
  respawning; refused in a boss fight (the client's reported `InBossFight`, the same flag the server uses for `/tp`),
  in cutscenes, dialogue and while paused. `/return force` skips the boss fight/cutscene/pause checks and also works
  when dead (stuck death) so a player stuck in a locked arena can leave; every use is logged (`reason:"force_boss_fight"`).
* **Safe respawn** (`SaveManager.EnsureSafeRespawn`): in `OnJoinSlotLoaded`, after the host's world was overlaid and
  before the game respawns the hero (existing saves only). Unsafe if the respawn point is not valid for the game
  (empty, memory, not in the scene teleport map), or the overlay found a persistent world bool in that scene that the
  own save had ahead of the host (a gate she opened that is closed in the host's world, "own extra"). Then the respawn
  moves to another bench from `scenesEncounteredBench` (sorted by name, excluding conflicting scenes; the marker is
  the scene's first respawn point with `bench` in its name, otherwise the first respawn point). If none exists the
  respawn is left and logged `no_alternative`. Limits: only persistent bools are compared by scene (world PlayerData
  flags have no scene), and a host-closed gate in a scene other than the bench's is not detected; `/return` remains the
  general escape. The respawn at `FinalizeWorld` (rule in 5.2, restore the baseline respawn) is still not implemented.

### 5.4 Semi-persistent items: shared, reset by any bench rest (decision of the owner)

Scene items the game flags `isSemiPersistent` (respawning enemies, cages, breakables) stay in the shared,
host-authoritative world. When any player rests at a bench they are reset for everyone.

* Flag: `SaveUpdate` carries it in bit 15 of the written index (indices are below 0x8000, no extra byte). The sender knows it
  from the component (`GetIsSemiPersistent`, `SemiPersistentKeys`) or its scene data entry. The server keeps
  `ServerSaveData.SemiPersistentIndices`, relays the flag, and sends it with the join snapshot (`CurrentSave.SemiPersistentIndices`,
  appended after the value dictionary) so a joiner flags the items before she visited their scenes. `ModSaveFile` items have an
  optional `"semi": true` (missing = false).
* Trigger: `GameManager.ResetSemiPersistentItems` (hooked in `SaveManager`). The DLL calls it only from `GameManager.PlayerDead` (twice:
  at death start and after the respawn wait); the bench rest calls it from an FSM action in the scene (not visible in the DLL).
  Scene transitions never call it. Deaths are told apart by a wrapper around the `PlayerDead` coroutine and `cState.dead`; a death reset
  stays local (event `semi_reset_skipped`, reason `death`).
* Packet: `SemiReset` (server update id 18, client update id 21, a `ushort` removed count). The server removes all semi items
  from its world store, sends the reset to every other player in any scene (`semi_reset_server`: player, scene, removed, recipients).
* Receiver (`SaveManager.ApplyRemoteSemiReset`): runs `GameManager.ResetSemiPersistentItems` under a guard flag, so it is not sent
  again; no healing or respawn point change (those are other FSM actions of the bench). Every client does the full reset including
  loaded components; enemies are followed through entity sync as for a rest in the same scene, and the reset happens at
  once everywhere, so what the scene host respawns is what the others see. Event `semi_reset_applied` (scene, items, removedOnServer).
* The resting client sends `semi_reset_sent` (scene, items). The component reset sets items back to their default; a semi item going
  back to default is never sent as a value.
* Late joiners: the removed items are gone from the snapshot. The own save's semi entries are stale and are reset when the slot is
  loaded (`ResetOwnSemiPersistent`), otherwise a scene host would upload them as loaded values. The own world baseline and merge never
  contain semi items, the host seed (`SeedWorldFromHost`, server start) does and flags them.
* Edge cases: a death resets only the dying player's own scene data (the server still has the items; the other players keep them).
  A reset while a join is pending only clears local data and the known values.

Enemy death flags (#113): 39 semi-persistent enemies of the Bay rooms were added as world items from a room survey.
Not listed: 32 that belong to arena waves (a death resets them only for the player who died, a half empty wave could
not be finished), 5 of `Bay_01_boss` (not loaded in the survey, semi flag unknown; the game would save them under `Bay_01`) and
48 names that are only prefab references without an object in their scene, so there is no item to read or write.

Shared rolls (#160): twelve values that `GameManager.TimePasses` rolls and that decide who is in a room (e.g.
`skullKingWillInvade`) are world values with merge `session`, set in code (`SaveDataMapping.SharedRolls`), not in the
class table. Only the hosting player sends them; a guest's own roll is replaced by the host's. On a dedicated server
nobody hosts, so every player keeps their own roll.

### Boss presence follows the host (`BossPresence`)

Some boss objects ask a personal value (Lace 1 is switched off by `laceLeftDocks` / `visitedCitadel`, the First Sinner by
`hasSilkBomb`), so a guest further along than the host saw no gates and no boss, and as scene host nobody got a fight.
The fields stay personal. The hosting player sends the values of a fixed list of them apart from the world (save update
index `0x7FFF`; the server keeps them in memory and adds them to the join data), and for a fixed table of boss objects
the tests of the game answer with those values. Nothing is written to any PlayerData. NPCs, quests, map and shops keep
asking the own values. A dedicated server has no hosting player, so everybody keeps the own values there. A room that was
already loaded when the values arrived is not evaluated again.

## 6. Implementation plan

Each step is independently testable and keeps the Release build at 0 errors. New events are documented in
`docs/test-events.md` when the step is implemented (not now). Harness mode: two or three instances, flows over
screenshots, status checks by log events.

| # | Step | Key code | Events the harness asserts |
| --- | --- | --- | --- |
| 1 | **Class table, no behaviour change.** Generate `Class`/`Merge` columns into `save-data.json` (script in `docs/design/tools`), add the 194 missing DLL fields, load them in `SaveDataMapping` (`VarProperties.Class`, item class lookup, new `SceneItemClass` for scene items). A check (extend `tools/ilcheck`) fails if a PlayerData field of the game is missing from the mapping or an item pair (item/PlayerData bool) has mismatching classes. | `SaveDataMapping`, JSON | `save_class_table` (client and server, once at start: `world`, `personal`, `unsure`, `items`, `missingFromGame`, `unclassified`) must show `unclassified:0`. |
| 2 | **Own slot at join.** Full sync joiners open the slot selection, `--ssmp-join-slot`; no server save is applied any more; `NewForPlayer` ignored. Personal sync still runs, server still stores it (harmless, will be removed in 4). | `ClientManager.OnClientConnect`, `UiManager.OpenSaveSlotSelection`, `SaveManager.SetSaveWithData` removal | `join_slot_selected` (`slot`, `newGame`, `source:"ui"/"argument"`), `ssmp_info` (extended with `profileID`) shows slot 1-4, no `save_slot0_blocked`, the file `ssmp/user<n>.dat` is written after a save. |
| 3 | **World snapshot overlay.** `GetCurrentSaveData(world only)` from the server, `CaptureOwnWorld` then `ApplyHostWorld` after the slot loaded and again at the first non-menu scene; `_ownBaseline`. | `ServerSaveData`, `SaveManager` | `world_baseline_captured` (`playerData`, `items`), `world_overlay_applied` (`applied`, `differs`, `ownExtra`), rate-limited `world_overlay_diff` (`key`,`scene`,`own`,`host`); `save_current_received` now counts only world keys. Test: host with a door closed, joiner save with it open -> `ownExtra>=1`, door closed in game. |
| 4 | **Stop syncing personal.** Client send filter by class, server rejects personal (`save_update_relayed outcome:"rejected_personal"`), `PlayerSaveData` and `.modsav` writing removed, `legacy_modsav_ignored`; `/worlddata` shows the class. | `CheckSendSaveUpdate`, `TrySendPersistentUpdate`, `ServerManager.OnSaveUpdate`, `ModServerManager.OnGameSave` | No `save_update_sent` with a personal key (assert on a pickup and on `geo`), `world_snapshot_sent` (`player`, `count`, `personalExcluded:0`), `legacy_modsav_ignored` (`players`). `remote_save_skipped` is retired. |
| 5 | **World propagation semantics.** World PlayerData keys become `Server` sync with per-key `IgnoreSceneHost` from the merge rule; additive/union handling for sets; `ShareDefeatFlag` replaced by plain world sync. Host-wins re-assert for PlayerData keys. | `OnSaveUpdate`, `IsProgressUpdate`, `SaveManager` | `save_update_relayed outcome:"broadcast"` for `defeated*`, `boss_defeat_world` (`flag`, `from`, `to`: everyone online), `world_item_overridden` (`key`,`scene`,`own`,`host`). Test: boss killed by the scene host stays dead for a player in another scene and for a late joiner. |
| 6 | **Save-time merge and finalize.** Hook of `SaveGameData(PlayerData, SceneData)` building a merged clone; `FinalizeWorld` on disconnect. Verify the constructor callers with `ilcheck`. | new `WorldMerge` in `Game/Client/Save`, hook in `EventHooks` | `save_world_merged` (`slot`, `orKept`, `maxKept`, `unionAdded`, `sessionOnlyReverted`, `total`), `world_finalized` (`reason`: `disconnect`/`quit`/`host_left`). Test: join (door closed on host, open in her save), play, quit: the file has the door open; boss killed together is dead in a solo reload. |
| 7 | **Scene entry application and class probe.** Component probe and `persistent_item_class` / `scene_items_classified` audit; scene-entry overwrite for items the host has; late-join consistency. | `SaveManager.OnSceneChanged` | `scene_items_classified` (`scene`, `world`, `personal`, `unsure`, `unknown`), `persistent_item_class` (`basis:"table"/"probe"/"name"/"default"`). Test: harness walks scenes, `unknown` drops to 0 in the table. |
| 8 | **Act and mode handling (D1, D5).** Bundle handling in the save-time merge (done in step 6), Steel Soul rules. | `WorldMerge`, `ServerManager.OnPlayerDeath` | `save_world_merged.bundleKept`/`bundleAdopted` when host is in another act; Steel Soul joiner death does not touch the server. |
| 9 | **Legacy import (optional).** Server offers legacy blob, client new-slot dialog. | `ServerManager`, `UiManager` | `legacy_import_offered`, `legacy_import_applied` (`keys`). |
| 10 | **Soft-lock mitigations (D7).** `/return` command and safe respawn (implemented, see 5.3). | `ClientReturnManager`, `RespawnHelper`, `SaveManager.EnsureSafeRespawn` | `player_return` (`from`, `to`, `reason`), `player_return_refused`, `safe_respawn` (`outcome`, `reason`, `to`). The planned `respawn_reverted` (restore of the baseline respawn at `FinalizeWorld`) is not part of this step. |

Steps 1-4 can ship as one release (the minimum for "own saves"); 5-6 are the world semantics; 7-10 are hardening.

### 6.1 Risks

1. **Save hook correctness** (step 6): `SaveGameData` is built in the async save lambda and the live objects are mutated by
   the game; the merged clone must be taken at construction without holding stale lists. If the constructor hook is not the
   sink of every save path (restore points, autosave), a save could write the overlay unmerged. Mitigation: `ilcheck`
   verifies the callers, a debug assertion compares the file to the expectation (`save_world_merged` counts), and the
   `FinalizeWorld` on disconnect still repairs the live objects.
2. **Overlay vs. new game and scene start order**: `SetupNewPlayerData` resets values; `activeSceneChanged` runs before
   some `Start` of persistent items. The current join already relies on applying at the first non-menu scene change;
   keep that and add a re-apply after the first scene settles (the 1.5 s window).
3. **Classification errors** (1151 default-world items, 236 unsure, names only): a world item classified personal
   desyncs a door; a personal one classified world takes pickups from the joiner. Mitigation: table + probe audit events,
   `/worlddata` with the class, conservative defaults (unknown = world, because a desynced pickup is milder than a
   desynced door), and the owner's D3 decision.
4. **Mismatched pairs** (item and PlayerData bool for the same event, e.g. levers with `playerDataBool`): check in step 1.
5. **Session-only act flags** hide parts of the host's world logic (Act 3 NPC variants run on the host's game; the joiner
   sees them because host entities are synced, but her local FSMs read her own flags when she is scene host). Needs a
   test with the joiner as scene host in a different act.
6. **Soft locks** (no abilities, bench in unvisited area), see 5.2.
7. **Steel Soul**: server-side wipes assume per-player data on the server.
8. **Protocol**: `CurrentSave` shape stays, but old clients joining a new host would apply the world snapshot as before
   and miss personal data; the version/addon check must reject mixed versions (not designed here).
9. **Performance**: baseline capture and merge touch about 300 PlayerData fields and a few thousand items once per save
   and join; the JSON-typed fields (`Tools`, ...) are personal and untouched, so no big serialisation.
10. **Generated data drift**: the game DLL had 194 fields that the mapping lacks; the check in step 1 must run on every
    game update (`ilcheck` extension), otherwise new fields are silently unsynced (acceptable only for personal ones).

## 7. File reference

| Topic | Location |
| --- | --- |
| Mapping and indices | `SSMP/Game/Client/Save/SaveDataMapping.cs`, `SSMP/Resource/save-data.json` |
| Client send/receive, persistent item polling | `SSMP/Game/Client/Save/SaveManager.cs` (`OnSceneChanged` l.339, `CheckSendSaveUpdate` l.488, `TrySendPersistentUpdate` l.767, `SetSaveWithData` l.1009, `UpdateSaveWithData` l.1049, `GetCurrentSaveData` l.1414) |
| Server store and receive | `SSMP/Game/Server/ServerManager.cs` (`OnSaveUpdate` l.2015, `ShareDefeatFlag` l.2573, `IsProgressUpdate` l.2620, join data l.1773), `SSMP/Game/Server/Save/ServerSaveData.cs` |
| `.modsav` | `SSMP/Game/Server/ModServerManager.cs` (l.139-175, `OnGameSave` l.241), `SSMP/Game/Server/Save/ModSaveFile.cs` |
| Join and slot UI | `SSMP/Game/Client/ClientManager.cs` (`OnClientConnect` l.753), `SSMP/Ui/UiManager.cs` (`OpenSaveSlotSelection` l.778, `EnterGameFromMultiplayerMenu` l.704, `OnStartHostRequested` l.580) |
| Save folder | `SSMP/Game/Client/Save/MultiplayerSaveLocation.cs`, `SSMP/Hooks/EventHooks.cs` (`OnGameManagerSaveGame`) |
| Game types used above | `GameManager.SaveGame/LoadGameFromUI/ContinueGame/CreateSaveGameData/PreparePlayerDataForSave`, `SaveGameData(PlayerData, SceneData)`, `SceneData.persistentBools/persistentInts/geoRocks`, `PersistentItem<T>`, `CollectableItemPickup`, `CurrencyObjectBase`, `RosaryCache`, `Breakable`, `BreakableHolder`, `BattleScene`, `Lever`, `Gate`, `HealthManager` |

## 8. Implementation status (steps 1-4)

| Step | Status | Notes |
| --- | --- | --- |
| 1 | done | `Class`/`Merge`/`StoryBundle` in `save-data.json` (generated by `tools/classify_save_fields.py` + `tools/apply_class_table.py`), 194 missing fields added (`Sync: false`, world ones become synced by the class policy), `save_class_table`. |
| 2 | done | `UiManager.OpenJoinSaveSlot`, `--ssmp-join-slot` / `SSMP_JOIN_SLOT`, `/joinslot <1-4|ask>` (`ModSettings.JoinSlot`, `join_slot_set`), `/adoptstory on|off`, `join_slot_selected`. Real slot 0 saves in the multiplayer folder stay blocked. |
| 3 | done | `SaveManager.BeginJoin/OnJoinSlotLoaded/CaptureOwnWorld/ApplyHostWorld`; world PlayerData is `Server` sync, class-derived in `SaveDataMapping.ApplyClassPolicy`. No save-time merge yet (step 6). |
| 4 | done | Personal keys are not synced by clients and rejected by the server (`rejected_personal`); no `PlayerSaveData`, no `.modsav` writing. |
| 6 | done (needs live test) | `WorldMerge` (merge computation, clones, apply), `SaveManager.OnSaveGameDataConstructed` (hook of the `SaveGameData(PlayerData, SceneData)` constructor, the only constructor call used by `SaveGame`, `GetSaveGameData`, `CreateSaveGameData`), `SaveManager.FinalizeWorld` (disconnect, host left, quit). Events `save_world_merged`, `world_finalized`. The story bundle is kept own unless `AdoptStoryProgress`, then merged whole. Items that the own save lacked and that the server announced after the join are written with the session value (no baseline exists for them). |
| D1 setting | done | `ModSettings.AdoptStoryProgress`, difficulty panel row, `--ssmp-adopt-story`, `story_bundle_overlay`; persisting (own kept unless adopted) is step 6, done. |
