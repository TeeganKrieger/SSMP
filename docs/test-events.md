# SSMP test events and commands

This document lists the structured log lines (test events) and chat commands added for the per-player
difficulty, teleport and enemy health scaling features. It is meant for automated test harnesses that drive the
game, submit chat commands and read the log.

## Log line format

Every test event is a single log line written through SSMP's `Logger.Info`, consisting of the exact prefix
`[SSMP-TEST] ` followed by a compact (single-line) JSON object. The object always has an `event` field first:

```
[SSMP-TEST] {"event":"damage_taken","raw":2,"applied":1,"hazard":"ENEMY","protected":false,"hpBefore":5,"hpAfter":4}
```

All of this is produced by `SSMP/Util/TestEventLog.cs`. Floats are invariant-culture JSON numbers. Positions are
logged as `{"scene":"<name>","x":<float>,"y":<float>}` with x/y rounded to 2 decimals.

Where an event is logged matters: *server* events are logged by the process running the server (the in-game host
or the standalone `SSMPServer`), *client* events by the game client of the affected player. With an in-game hosted
server, server and client events of the host end up in the same log (BepInEx `LogOutput.log`).

## Commands

All commands are typed in the SSMP chat (or submitted to SSMP's chat input handler, which is what a harness should
do). Server commands are sent to the server as chat and executed there; the replies come back as chat messages.

### `/difficulty` (aliases `/diff`, `/assist`) — client command (changed)

> **Changed in the client-owned difficulty redesign:** the profile is now chosen by each player for themselves on
> the client and stored in the client's `modsettings.json` (property `Difficulty`). The server no longer owns,
> persists (`difficulty.json` is gone) or changes profiles. The admin forms `/difficulty <player> <preset|reset|set>`,
> the `AllowSelfDifficulty` server setting and the per-player `teleport` setting were removed.

Processed locally by the client (not sent to the server), except for the read-only player view:

| Syntax | Effect |
| --- | --- |
| `/difficulty` | Show your own profile. |
| `/difficulty presets` (or `list`, `help`) | List presets, settings and usage. |
| `/difficulty <preset>` | Apply a preset (`normal`, `easy`, `assist`, `story`). |
| `/difficulty reset` | Same as preset `normal`. |
| `/difficulty set <setting> <value>` | Change one setting. The preset name becomes the matching preset, or `custom`. The chat echoes the resulting value, e.g. `damagedealt set to 200% (2x)`, and mentions when the value was clamped (`(requested 2000% (20x), clamped to the allowed range)`). |
| `/difficulty <player>` | Read-only view of another online player's profile. Anything that is not a keyword or preset is forwarded as is to the server command below (requires being connected). Keywords and preset names take precedence over player names. |

Every change is saved to `modsettings.json` immediately (logs `difficulty_set` with `source:"command"`) and works
offline too. While connected, it is applied right away and re-sent to the server (`difficulty_applied` on the
client, `difficulty_synced` on the server), and the chat shows "Your difficulty is now: <preset>".

The same profile can be edited in the main menu: **Multiplayer menu → Difficulty**. Saving there logs
`difficulty_set` with `source:"ui"`.

On connect the client applies the stored profile (logs `difficulty_set` with `source:"connect"` and
`difficulty_applied`) and sends it to the server in a `DifficultyProfile` packet (server-bound packet ID 16). On
disconnect the client stops applying it, so single player is never affected.

### `/difficulty` (aliases `/diff`, `/assist`) — server command (read-only, changed)

| Syntax | Effect |
| --- | --- |
| `/difficulty` | List the profile of every online player (useful from the standalone server console). From an in-game client, this form is handled by the client command instead. |
| `/difficulty <player>` | Show the profile of the online player `<player>` (case-insensitive). |

The reply comes back as normal server chat lines (`Difficulty of '<player>': preset: ...` and the setting lines).
**New:** the server logs `difficulty_view` for `/difficulty <player>`, and the client command logs
`difficulty_view_request` when it forwards the request.

The server only knows a profile after the client sent it (right after connecting); until then it shows `normal`.
Profiles are kept on the player's session data only.

Settings (names are case-insensitive, `_`/`-` ignored; values are clamped).

**Changed:** multiplier settings (`damagetaken`, `damagedealt`, `invuln`) take **percentages** like the UI shows
them: `200` and `200%` both mean 200 % (2x). An explicit multiplier needs an `x` suffix: `2x`, `0.5x`. (Previously a
plain number was a multiplier, so `200` was clamped to the maximum.) The chat profile view also shows percentages.
Profile objects in events still contain multipliers (`"damageDealt":2.0`).

| Setting (aliases) | Type / range | Meaning |
| --- | --- | --- |
| `damagetaken` (`taken`, `damagetakenmultiplier`) | percent 10–400 (0.1x–4x) | Multiplier for damage taken ("damage resistance"; shown as "Damage taken" in %). Rounded **down**, minimum 1 mask for any hit that would deal damage. |
| `maxhit` (`maxdamage`, `maxdamageperhit`) | int 0–10 | Cap on masks lost per hit after the multiplier. `0` = no cap. |
| `damagedealt` (`dealt`) | percent 10–1000 (0.1x–10x) | Multiplier for damage of the player's own hits on enemies. Rounded to nearest, minimum 1. |
| `hazardprotection` (`hazard`, `hazards`) | bool | Spikes/acid/lava/pits/sink/coal spikes still respawn the player but cost no health. |
| `invuln` (`invulnerability`, `iframes`) | percent 50–1000 (0.5x–10x) | Multiplier for invulnerability time after being hit (`HeroController.INVUL_TIME`). |

Presets:

| Preset | damagetaken | maxhit | damagedealt | hazardprotection | invuln |
| --- | --- | --- | --- | --- | --- |
| `normal` | 1 | 0 (none) | 1 | false | 1 |
| `easy` | 1 | 1 | 1.25 | false | 1.5 |
| `assist` | 0.5 | 1 | 1.5 | true | 2 |
| `story` | 0.5 | 1 | 2 | true | 3 |

Difficulty page (multiplayer menu): the preset (cycles through the presets and replaces all values) and one row per
setting: Damage taken (10–400 %), Max damage per hit (No limit, 1–10 masks), Damage dealt (10–1000 %), Hazard
protection (On/Off), Invulnerability time (50–1000 %). Left and right step through fixed lists, so invalid input is
impossible; values set by command that lie between steps step to the next listed value. Values that differ from normal
are orange. Buttons: `Back` (discards), `Reset` (normal values, not saved yet), `Save`.

### `/tp` (aliases `/goto`, `/teleport`) — server command

| Syntax | Effect |
| --- | --- |
| `/tp <target>` | Teleport yourself to the online player `<target>` (username, case-insensitive). |
| `/tp <player> <target>` | Teleport `<player>` to `<target>`. Authorized only. Also usable from the standalone server console. |

Who may teleport themselves (changed): authorized players always, everyone else only if the server setting
`AllowTeleport` is `true`. The per-player profile flag was removed because profiles are now self-assigned.

Flow: the server checks permissions and its own knowledge (both players are in a scene, target position known, and
the target is not in an active boss arena unless both are already in the same scene), logs `teleport_request` and
sends a `Teleport` packet to the player being teleported. That client re-checks its local state and either refuses
(`teleport` with `ok:false`) or teleports:

* Same scene: the hero is moved to the target's position (the live position of the target's player object if it
  is visible, otherwise the server's last known position), velocity is cleared and the camera snapped.
  Logs `teleport` (`mode:"same_scene"`) immediately.
* Different scene: logs `teleport_started`, then runs `GameManager.BeginSceneTransition` into the target scene with
  the special entry gate `dreamGate` (no transition point is used), places the hero at the target position when the
  scene becomes active, when the hero is "in position", and finally once the transition finished. **Changed:** the
  game's initial placement at the scene entrance (`GameManager.PositionHeroAtSceneEntrance`) is replaced by the
  target position while the teleport is pending, so the game no longer logs `Couldn't find transition point
  "dreamGate", falling back to first available` and never puts the hero at an arbitrary gate. When the hero is in
  position, the hazard respawn point is also set to the target position. Logs `teleport`
  (`mode:"scene_transition"`) on completion, or with `ok:false` on failure/timeout (30 s).

Client-side refusal reasons: dead/respawning, in a scene transition, not in `GameState.PLAYING` or paused, at a bench,
not accepting input (cutscene, dialogue, other interaction), recoiling from a hit, another teleport in progress.

Boss arena detection: every second the client checks whether any registered entity of a boss type (see
`SSMP/Game/Client/Entity/BossRegistry.cs`) is active with HP > 0 in its scene, and reports changes to the server
(`PlayerStatus` packet, `boss_status` event). This needs full synchronisation (entity sync); without it nobody is
ever considered to be in a boss fight. Note this is "living boss present in the scene", so it also triggers before a
boss is engaged if the boss object is already active.

### `/return` (alias `/home`) — client command (new, D7)

Sends the local player back to their last bench (their respawn point: temporary respawn if set, otherwise the saved
bench) without a death: the game's own `ReadyForRespawn` scene transition is used, the hero is alive, so no
currency, silk or health is lost and nothing is written to the save. Processed locally, so it also works for the
host and, apart from the setting, without a server round trip. Used when stuck (desync, scene state that differs
from the host, behind a door closed by the host world).

| Syntax | Effect |
| --- | --- |
| `/return` | Return to the last bench. Refused during a boss fight (arena locked), a cutscene/dialogue, a pause, at a bench, in a scene transition, in a memory, while dead/respawning, and for 15 s after the last return. |
| `/return force` | Skips the boss fight, pause and cutscene checks, and also works when dead or `RespawningHero` is stuck. In the room of the own bench it goes to another visited bench (a way out when the room is closed in the host's world). Still obeys `AllowReturn`, the cooldown, memory and transition checks. |

Permission: the server setting `AllowReturn` (default `true`, `/set AllowReturn false`); the host may always use it.
(Authorized non-host players are not exempt, the client does not know it.) If the saved respawn point is invalid, a
bench from `scenesEncounteredBench` is used, otherwise the game's start (`Tut_01`).

### `/enemyhp` (alias `/hpscale`) — client command

Processed locally (not sent to the server). Writes a one-line summary to chat and logs a `health_scale_state` event
with the scaling state of every tracked entity in the current scene.

### Enemy health scaling

Requires full synchronisation (entity sync). Each client tracks the HP factor applied to every registered entity
that has a `HealthManager` on both its host and client object (damage proxies with `sendDamageTo` are skipped):

```
factor = 1 + percent / 100 * (1 - r^n) / (1 - r)     n = min(playersInScene, cap) - 1, r = 1 - falloff / 100; n shares if falloff is 0
```

`percent` is `BossHealthScalingPercent` for entity types in `BossRegistry`, otherwise `EnemyHealthScalingPercent`;
`falloff` is `HealthScalingFalloffPercent`, `cap` is `EnemyHealthScalingMaxPlayers` (0 = no cap). `playersInScene` counts the local player plus every remote
player currently in the local scene, as seen by that client.

Only the scene host changes HP (`hp = max(1, round(hp * newFactor / oldFactor))`, so the current/max ratio is kept;
`initHp` is set to `round(originalInitHp * factor)`); the change reaches the other clients through the normal
entity health sync. Non-host clients only track the factor, so after a host transfer the new host does not scale
again. Changes are checked every 0.25 s.

* Player enters the scene: the host scales up (`reason:"players_changed"`).
* Entity registered/spawned while several players are present: the host scales it from 1 (`reason:"register"`).
* Player leaves (including dying and respawning elsewhere): scaled down with the ratio preserved, minimum 1 HP,
  if `EnemyHealthScaleDown` is `true` (default). With `false` the factor never decreases while the entity lives.
* `EnemyHealthScaling` turned off: everything is scaled back to factor 1 (`reason:"disabled"`).
* Dead entities (HP ≤ 0) are never changed.

Boss phase thresholds: the HP-related FSM actions `SetHP`, `AddHP`, `SubtractHP`, `GetHP`, `GetHPEveryFrame`,
`CompareHP` and `CompareHPBool` are hooked so that FSMs operate in unscaled HP space (writes ×factor, reads ÷factor,
compare thresholds ×factor). Thresholds checked in C# boss scripts or through other actions are NOT handled.

### `/mpsaves` (alias `/mpsave`) — client command (new)

| Syntax | Effect |
| --- | --- |
| `/mpsaves` | Show the active save folder (`multiplayer` or `default`) and the multiplayer folder path in chat; logs `save_location`. |
| `/mpsaves import` | Copy every existing single-player save slot into the multiplayer folder, never overwriting files that already exist there; logs `save_import` with `source:"command"`. |

### Separate multiplayer save folder (new)

While in SSMP's multiplayer flow, the game's save slots live in `<save dir>/ssmp` (the folder that already holds
SSMP's `modsettings.json`; slot file names do not collide). On Windows/Steam the save dir is typically
`%USERPROFILE%\AppData\LocalLow\Team Cherry\Hollow Knight Silksong\<steam user id>`, so multiplayer slots are
in `...\<steam user id>\ssmp\`. `SSMP/Game/Client/Save/MultiplayerSaveLocation.cs` swaps
`DesktopPlatform.saveDirPath` and installs a second `DesktopSaveRestoreHandler` for that folder (restore points and
version backups), then clears the main menu's cached slot previews.

* Swap to multiplayer (`reason:"multiplayer_menu"`): when the multiplayer menu is shown (from the main menu, or
  coming back from the save slot screen), i.e. before any save slot selection for hosting or joining.
* Swap back: the requested folder is re-evaluated every frame while the game is at the main menu (changed). The
  player is in the multiplayer flow while the multiplayer menu is open or opening, SSMP's save slot selection is
  active, the client is connecting or connected, or a connect/host waits for the swap; otherwise the default folder
  is requested (`reason:"multiplayer_flow_ended"`, or `"multiplayer_flow"` when it becomes required again). This
  covers e.g. disconnecting while sitting in the main menu. Leaving the multiplayer menu with pause/escape still
  requests it immediately (`"left_multiplayer_menu"`). A hosted server that keeps running without a connected local
  client does not keep the multiplayer folder active. Outside the main menu the folder never changes.
* Swaps are only applied in `GameState.MAIN_MENU` with no scene load, no queued/visible save and no running
  asynchronous save task; otherwise they stay pending and are retried every frame (logged once as "postponed").
* Every connect and host is gated on the swap (all paths end in `UiManager`'s connect/host handlers, including
  Steam invites and rich presence joins that never open the multiplayer menu): the multiplayer folder is requested
  and the connect/host only proceeds once it is active (waiting up to 15 s for a pending swap). If the game is not at
  the main menu (e.g. a Steam invite accepted during a single-player game), the request is refused with "Return to
  the main menu to join multiplayer." (chat and connect menu feedback), a joined Steam lobby is left again, and no
  swap stays pending. Logs `save_swap_required`.
* The multiplayer menu (on whatever page) is hidden whenever a session starts (client
  connected, by any path) and whenever the active scene is not `Menu_Title`. An unanswered import dialog is closed
  without answering (no `save_import_prompt` answer is logged and the flag stays unset, so it is shown again the next
  time the multiplayer menu opens).
* SSMP's save slot selection (hosting, and joining without full sync) waits with the menus hidden until the
  multiplayer folder is active before showing the slots; after 15 s it aborts back to the multiplayer menu.
* There is no setting to switch the swap off; only an unsupported, non-desktop platform has none.
* One-time import prompt: the first time the multiplayer menu is opened (`MultiplayerSaveImportPrompted` is
  `false`) and single-player slot files exist, a Yes/No dialog asks "Copy your existing save files for use in
  multiplayer? Your single-player saves will not be changed." Either answer sets the flag. Without single-player
  saves the flag is set without a dialog. Closing the menu without answering shows the dialog again next time.
* Import copies, per valid slot index: the primary slot file and its `.bak` backup (names from the game's
  `GetSaveSlotPath`), plus the slot's restore point folder and version backup (from the restore handlers). Never
  overwrites; existing targets are reported as `skipped`.

### Multiple game instances on one machine (new)

Every game process claims an **SSMP instance slot** at startup by creating the named mutex
`Local\SSMP_Instance_<n>` (held until the process exits); the lowest free slot 0–15 is used. The slot can be forced
with the launch argument `--ssmp-instance=<n>` or the environment variable `SSMP_INSTANCE=<n>` (0–99; the argument
wins). If named mutexes are unavailable, slot 0 is used (`source:"fallback"`).

* Slot 0 uses `<config>/ssmp/modsettings.json`, exactly as before.
* Slot n > 0 uses `<config>/ssmp/modsettings.instance<n>.json`. If that file does not exist, it is created from slot
  0's `modsettings.json` (username, keybinds, difficulty, save import flag, ... are carried over) with a **freshly
  generated `AuthKey`**, so servers treat each instance as a different player. All client settings of that process
  (auth key, difficulty, username, flags) are saved to its own file from then on.

`/ssmpinfo` (alias `/instance`, client command) shows the slot, the settings file, the username and the active save
folder, and logs `ssmp_info`. `/mpsaves` also shows the slot.

Files that are still shared between instances (concurrency notes):

* `whitelist.json`, `banned.json`, `authorized.json` and the TLS `key.pem`/`cert.cer` in the plugin folder: every
  instance adds its own auth key to the authorized list (and writes the file) at startup, and hosting instances may
  write the lists. Writes are whole-file and last-writer-wins, so a key written by one instance can be dropped from
  the file by another; each process keeps its own key in memory, so hosting is not affected.
* The multiplayer save folder (`<save dir>/ssmp`, which also holds the settings files) and `user<slot>.modsav`: shared. Only the
  hosting instance writes `.modsav`, but if two instances play the same save slot number locally, the game's own
  saves of both go to the same file. Use different slots per instance.
* The BepInEx config and log are BepInEx's business; BepInEx 5 normally switches to a numbered log file when
  `LogOutput.log` is locked by another process.

### Server settings (via `/set <name> <value>`, authorized only)

(The `AllowSelfDifficulty` setting was removed in the client-owned difficulty redesign.) All settings are persisted:
the standalone server writes them to `serversettings.json` after every `/set`; an in-game host keeps them in the
`ServerSettings` section of `modsettings.json`.

| Setting (aliases) | Type | Default | Meaning |
| --- | --- | --- | --- |
| `AllowTeleport` (`teleport`, `tp`) | bool | `false` | All players may use `/tp`. Off by default (false-safe); authorized players can always teleport. |
| `AllowReturn` (`return`, `allowreturn`) | bool | `true` | All players may use `/return`. The host can always use it. See `/return` below. |
| `EnemyHealthScaling` (`enemyhpscaling`, `hpscaling`) | bool | `true` | Scale enemy HP by the number of players in the scene. |
| `EnemyHealthScalingPercent` (`enemyhppercent`, `enemyhpscale`) | ushort 0–1000 (changed, was byte) | `50` | Extra HP % per additional player for normal enemies. Larger values are clamped to 1000. |
| `BossHealthScalingPercent` (`bosshppercent`, `bosshpscale`) | ushort 0–1000 (changed, was byte) | `75` | Extra HP % per additional player for bosses. Larger values are clamped to 1000. |
| `EnemyHealthScalingMaxPlayers` (`hpscalingmaxplayers`, `hpscalingcap`) | byte | `0` | Max players counted (0 = no cap). |
| `HealthScalingFalloffPercent` (`hpfalloff`, `hpscalingfalloff`) | byte 0–100 | `20` | Each extra player adds this much less than the one before. |
| `EnemyHealthScaleDown` (`hpscaledown`) | bool | `true` | Scale HP down again (ratio preserved) when players leave. |
| `EnemyAggroMode` (`aggro`, `aggromode`) | byte | `0` | Enemy/boss targeting: `0` Hybrid, `1` Closest, `2` LastAttacker, `3` Vanilla. See `docs/design/aggro.md`. |
| `AggroLastHitSeconds` (`aggrolasthit`, `aggroseconds`) | byte | `4` | Hybrid mode: seconds after a hit during which the enemy targets the last attacker. |
| `ShareBossRewards` (`bossrewards`, `sharerewards`) | bool | `true` | Direct boss rewards (Needolin from Widow's bind, ...) go to all players, also later joiners. See `docs/design/boss-rewards.md`. |
| `BossJoinMode` (`bossjoin`, `joinboss`) | byte | `1` | Offer to join a running boss fight: `0`/`off`, `1`/`ask`, `2`/`auto`. See `docs/design/boss-join.md`. |

## Events

### `difficulty_set` (client, changed)

> **Changed:** was a server event with a `by` field; now logged by the client whose profile changed.

| Field | Type | Meaning |
| --- | --- | --- |
| `player` | string | Local username (from the mod settings). |
| `source` | string | `"ui"` (saved on the difficulty page), `"command"` (`/difficulty` client command) or `"connect"` (stored profile applied when connecting to a server). |
| `profile` | object | The profile, see *Profile object*. |

### `difficulty_synced` (server, new)

Logged by the server whenever it receives a client's profile (after connecting and after every change while
connected). **Changed:** a profile identical to the one the server already has for that player is ignored (it can
only be a duplicate delivery of the same update, e.g. resent reliable data), so each change is logged once.

| Field | Type | Meaning |
| --- | --- | --- |
| `player` | string | Username of the sending player. |
| `id` | int | Player ID. |
| `profile` | object | The received (clamped) profile, see *Profile object*. |

### `difficulty_applied` (client)

Logged by the client whenever it applies its profile locally: when connecting, and after every change while
connected (changed: previously on receipt from the server).

| Field | Type | Meaning |
| --- | --- | --- |
| `player` | string | Local username. |
| `profile` | object | The applied profile, see *Profile object*. |

*Profile object* (changed: `allowTeleport` was removed):
`{"preset":"assist","damageTaken":0.5,"maxHit":1,"damageDealt":1.5,"hazardProtection":true,"invuln":2.0}`

### `damage_taken` (client)

Logged when the local hero is hit through `HeroController.TakeDamage` while the profile is **not** `normal`-equivalent
and the hero could take damage at that moment (`HeroController.CanTakeDamage()` was true before the hit).
**Changed:** a hazard hit absorbed by hazard protection is also logged (`protected:true`, `applied:0`) when the hero
was invulnerable from an earlier hit, since the game still processes hazards then; it is only skipped if a hazard
death/respawn was already in progress. With a
default profile nothing is logged (the hook passes through untouched).

| Field | Type | Meaning |
| --- | --- | --- |
| `raw` | int | Damage the game wanted to deal (masks). |
| `applied` | int | Damage passed to the game after multiplier/cap (`0` when hazard protection absorbed it). |
| `hazard` | string | `HazardType` name, e.g. `ENEMY`, `SPIKES`, `ACID`, `PIT`, `NON_HAZARD`. |
| `protected` | bool | Whether hazard protection suppressed the health loss. |
| `hpBefore` | int | `PlayerData.health` before the hit. |
| `hpAfter` | int | `PlayerData.health` right after `TakeDamage` returned (synchronous; a deferred health loss would not be reflected). |

### `hazard_protected` (client, new)

Logged whenever hazard protection actually suppresses a health loss (`PlayerData.TakeHealth`) after a protected
hazard hit, in addition to `damage_taken`.

| Field | Type | Meaning |
| --- | --- | --- |
| `hazard` | string | `HazardType` of the protected hit. |
| `amount` | int | Health that the game tried to take. |
| `deferred` | bool | `false` if suppressed during the `TakeDamage` call, `true` if within the short window after it. |
| `hp` | int | `PlayerData.health` (unchanged). |

### `damage_dealt` (client)

Logged for every hit of the local hero on an enemy `HealthManager` while `damagedealt` ≠ 1 (nothing is logged at 1).

| Field | Type | Meaning |
| --- | --- | --- |
| `target` | string | Name of the enemy game object. |
| `raw` | int | Original `HitInstance.DamageDealt`. |
| `applied` | int | Damage after the multiplier. |
| `hpBefore` | int | Enemy HP before the hit. |
| `hpAfter` | int | Enemy HP after the hit. |

### `teleport_request` (server)

Logged when the server accepted a teleport and sent it to the client.

| Field | Type | Meaning |
| --- | --- | --- |
| `requestId` | int | Server-assigned request ID, also in the client events. |
| `player` | string | Username of the player being teleported. |
| `target` | string | Username of the player teleported to. |
| `by` | string | Who ran the command (username or `"console"`). |
| `to` | position | Target scene and last known position on the server. |

### `teleport_refused` (server)

Logged when the server refuses a teleport. **Changed:** now also logged for an unknown player or target (`reason`
`"player not found"`, chat: `Cannot teleport: there is no online player named '<name>'`) and for an unauthorized
`/tp <player> <target>` (`reason` `"not authorized"`).

| Field | Type | Meaning |
| --- | --- | --- |
| `player` | string | Username of the player that would be teleported. |
| `target` | string | Target username (as typed if permission was denied before lookup). |
| `by` | string | Who ran the command. |
| `side` | string | Always `"server"`. |
| `reason` | string | Reason: `"player not found"`, `"not authorized"`, or otherwise the human-readable text sent in chat. |

### `teleport_started` (client)

Logged by the teleported client when a cross-scene teleport starts the scene transition.

| Field | Type | Meaning |
| --- | --- | --- |
| `requestId` | int | Request ID. |
| `target` | string | Target username. |
| `from` | position | Scene and hero position before teleporting. |
| `to` | position | Target scene and position as sent by the server. |

### `teleport` (client)

Logged by the teleported client when a teleport finished, failed or was refused locally.

| Field | Type | Meaning |
| --- | --- | --- |
| `requestId` | int | Request ID. |
| `target` | string | Target username. |
| `mode` | string | `"same_scene"`, `"scene_transition"` or `"none"` (refused before starting). |
| `ok` | bool | Whether the hero was teleported. |
| `reason` | string | Only when `ok` is false. |
| `forcedFinish` | bool | Only for successful `scene_transition`: whether `HeroController.FinishedEnteringScene` had to be forced because the game did not finish entering the scene by itself within 3 s. |
| `from` | position or null | Scene/position before teleporting (null for local refusals). |
| `to` | position | Only when `ok` is true: final scene/position the hero was placed at. |

### `teleport_stage`, `teleport_aborted`, `transition_recovered` and `/unstick` (client, new)

A cross-scene teleport is watched stage by stage (`requested`, `begin_called`, `transition_running`, `faded_out`,
`fetch_allowed`, `fetch_complete`, `activation_allowed`, `scene_active`, `hero_in_position`, `finished`). Each stage
logs `teleport_stage` with `requestId`, `stage`, `elapsedMs` and a state snapshot (`scene`, `timeScale`, `gameState`,
`inTransition`, `isLoading`, `waitManual`, `collectingGarbage`, `paused`, `checkpointSprite`, `heroTransition`,
`heroNoInput`, `heroRelinquished`, `bossTransitioning`, `sceneLoad`, `fetchAllowed`, `activationAllowed`,
`waitForFade`, `loadFinished`, `handleValid/Done/Status/Percent`). While a stage is not left, `teleport_stage` is
repeated every 4 s with `stalledMs`.

Watchdog: if the game did not start the transition within 3 s (`transition_not_started`), or a stage before
`scene_active` is not left within 12 s (`stalled_<stage>`), or the teleport takes longer than 30 s (`timeout`), the
client logs `teleport_aborted` (`requestId`, `stage`, `reason`, `elapsedMs`, `state`), blocks the activation of the
target scene, runs the recovery and logs `teleport` with `ok:false`, `reason` and `recovered`.

`transition_recovered` (`reason`, `source` = `watchdog`/`command`, `scene`, `targetScene`, `steps`, `before`, `after`)
is logged by the recovery: it releases a fetched but not activated scene, clears the game's transition flags
(`sceneLoad`, `IsInSceneTransition`, `isLoading`, `waitForManualLevelStart`, `IsWaitingForSceneReady`,
`IsCollectingGarbage`), restores `Time.timeScale` if it is 0 while not paused, runs the game's own
`OnNextLevelReady`/`FinishedEnteringScene` and gives the hero control back in the scene it is still in.
The client command `/unstick` runs the same recovery on demand (harness: send `/unstick` when `teleport` fails or the
hero is stuck in `EXITING_LEVEL`); it says "No stuck scene transition" and logs nothing if the game is not in a
transition state.

`hero_stranded` (`state`, the snapshot above; 2026-12-27) is logged when the hero has been entering a room for 8 s with no
scene load running (e.g. flung up by an entrance that nothing catches). From then on the chat can be opened, `/unstick`,
`/return` and `/return force` give the body back (`transition_recovered` with `reason` = `stranded`, `source` = `return`)
and send the player to her bench (`player_return`), also where `/return` is off.

`hazard_respawn_forced` (`scene`, `stillRespawning`, `health`; 2026-12-27): the hero was in a hazard death for 5 s with no
respawn (a second death while the first respawn still ran), the respawn was run again.

Struck parts (2026-12-27): a fused wall that is hit sends `room_device_sent` with `type` = `strike`, the others log
`room_device_applied` `strike` (`how`); a later entrant gets `room_state_received` `struck`. The rocks a spawner drops
from its "Rock Pool" are the scene host's: the others log `room_device_applied` `rockdrop`.

* `teleport_moved_inside` (teleported player): the target spot was beyond a gate of the room (the target walked out),
  the player is put at that gate's respawn spot instead. `gate`, `fromX`, `fromY`, `x`, `y`.

* `pause_stopped` (a player who opens the pause menu in a session): Hornet is stopped where she is. `x`, `y`. While the menu stays open a dash or double jump that
  was under way gets no sideways speed back.

### `boss_status` (client)

Logged when the client's "in boss fight" status changes (also re-sent when the scene changes while true).

| Field | Type | Meaning |
| --- | --- | --- |
| `scene` | string | Active scene. |
| `inBossFight` | bool | Whether a living, active boss entity is registered in the scene. |

### `health_scaled` (client, scene host only)

Logged by the scene host whenever it changes an entity's HP because of scaling.

| Field | Type | Meaning |
| --- | --- | --- |
| `entity` | int | Entity ID (same on all clients in the scene). |
| `type` | string | `EntityType` name. |
| `scene` | string | Active scene. |
| `players` | int | Players counted in the scene (before the cap). |
| `boss` | bool | Whether the boss percentage was used. |
| `oldFactor` | float | Factor applied before. |
| `factor` | float | Factor applied now. |
| `baseHp` | int | Original (unscaled) `initHp` of the host health manager when registered. |
| `oldHp` | int | HP before scaling. |
| `newHp` | int | HP after scaling. |
| `reason` | string | `"register"`, `"players_changed"` or `"disabled"`. |

### `health_fsm_scaled` (client)

Logged when an FSM `SetHP` action on a scaled health manager was translated (the FSM value multiplied by the factor).
Reads/compares are translated silently (they can run every frame).

| Field | Type | Meaning |
| --- | --- | --- |
| `action` | string | `"SetHP"`. |
| `target` | string | Game object name of the health manager. |
| `fsmValue` | int | HP value the FSM wanted to set. |
| `factor` | float | Applied factor. |
| `hp` | int | Resulting real HP. |

### `health_scale_state` (client)

Logged by the `/enemyhp` command.

| Field | Type | Meaning |
| --- | --- | --- |
| `scene` | string | Active scene. |
| `isHost` | bool | Whether this client is the scene host. |
| `roleDetermined` | bool | Whether the scene host role is known yet (no scaling happens before). |
| `players` | int | Players counted in the scene. |
| `enabled` | bool | `EnemyHealthScaling` setting. |
| `enemyFactor` | float | Target factor for normal enemies with the current player count. |
| `bossFactor` | float | Target factor for bosses with the current player count. |
| `entities` | array | `[{"entity":id,"type":"...","boss":bool,"factor":float,"hp":int,"initHp":int}]` for every tracked entity with health (HP of the locally active object). |

### `enemy_target_changed` (client, scene host, new)

Logged on the scene host when the approved target of an enemy or boss changes (see `docs/design/aggro.md`).
Rate limited (20 per second) and deduplicated.

```
[SSMP-TEST] {"event":"enemy_target_changed","object":"Crawler","ssmpId":12,"newTargetPlayer":"Bob","newTargetId":3,"previousTargetPlayer":"Alice","reason":"lastHit","mode":"Hybrid","distance":4.2}
```

`newTargetId` is the player ID, or `-1` for the local (host) player, whose `newTargetPlayer` is the local username.
`reason` is `acquire` (no previous target; alert range, line of sight or an enemy without alert ranges),
`closest` (closest valid player, with hysteresis, or previous target became invalid) or `lastHit` (the last player
that hit the enemy within `AggroLastHitSeconds`). Not logged in `Vanilla` mode except for acquisitions by the
vanilla hooks.

### `save_location_changed` (client, new)

Logged whenever the save folder is actually swapped.

| Field | Type | Meaning |
| --- | --- | --- |
| `active` | string | `"multiplayer"` or `"default"`. |
| `path` | string | The now active save directory. |
| `reason` | string | Why the swap was requested (see *Separate multiplayer save folder*). |

### `save_location` (client, new)

Logged by `/mpsaves`.

| Field | Type | Meaning |
| --- | --- | --- |
| `active` | string | `"multiplayer"` or `"default"`. |
| `path` | string | The active save directory. |
| `multiplayerPath` | string | The multiplayer save directory. |

### `save_import` (client, new)

Logged after copying single-player saves into the multiplayer folder.

| Field | Type | Meaning |
| --- | --- | --- |
| `source` | string | `"prompt"` (Yes in the dialog) or `"command"` (`/mpsaves import`). |
| `copied` | string[] | Copied files, relative to the default save dir (e.g. `"user1.dat"`; restore point files keep their folder). |
| `skipped` | string[] | Files not copied because the target already exists. |
| `ok` | bool | False if any required copy failed or the platform is unsupported. |

### `save_swap_required` (client, new)

Logged when a connect, host or save slot selection needed the multiplayer save folder.

| Field | Type | Meaning |
| --- | --- | --- |
| `action` | string | `"connect"`, `"host"` or `"save_slot_selection"`. |
| `ok` | bool | True if the action proceeded with the multiplayer folder active, false if it was refused/aborted. |
| `waited` | bool | Only when `ok` is true: whether it had to wait for a pending swap. |
| `reason` | string | Only when `ok` is false: `"not_at_main_menu"` or `"timeout"`. |

### `ssmp_instance` (client, new)

Logged once at startup, after the instance slot was claimed and the settings were loaded.

| Field | Type | Meaning |
| --- | --- | --- |
| `slot` | int | The instance slot of this process. |
| `source` | string | `"auto"` (mutex), `"arg"` (`--ssmp-instance`), `"env"` (`SSMP_INSTANCE`) or `"fallback"`. |
| `settingsFile` | string | Full path of the settings file of this process. |
| `createdFromDefault` | bool | Whether the settings file was just created from slot 0's settings (with a new auth key). |

### `ssmp_info` (client, new)

Logged by `/ssmpinfo`: `slot`, `source`, `settingsFile` as above, `username` and `saveFolder` (`"multiplayer"` or
`"default"`). `save_location` (from `/mpsaves`) now also has `instanceSlot`.

### `local_server_stopped` (server side of the host, new)

Logged when a hosting game stops its local server because its own client left the session for any reason other than
the normal quit-to-menu (timeout, kick, ban, shutdown, session replaced by another connection with the same auth
key, error) and the game reached the main menu. The server is stopped the same way as when quitting to the menu
(remote players get a `Shutdown` disconnect); this happens after the game's return-to-menu save, so remote players'
save data is still written. Not logged if the local client connected again in the meantime.

| Field | Type | Meaning |
| --- | --- | --- |
| `reason` | string | `"local_client_left"`. |
| `remotePlayers` | int | Number of other players still connected when the server was stopped. |

### `remote_save_skipped` (server side of the host, new)

Logged when the host intercepts a native game save but does **not** write remote players' save data
(`user<slot>.modsav`), because separate multiplayer saves are on and the active save folder is the default
(single-player) one.

| Field | Type | Meaning |
| --- | --- | --- |
| `slot` | int | The save slot of the intercepted save. |
| `reason` | string | `"default_save_folder_active"`. |
| `path` | string | The active save folder. |

### `difficulty_view` (server, new)

Logged when `/difficulty <player>` is executed on the server.

| Field | Type | Meaning |
| --- | --- | --- |
| `by` | string | Username of the requesting player, or `"console"`. |
| `target` | string | Username of the viewed player (as typed if not found). |
| `found` | bool | Whether the player is online. |
| `profile` | object/null | The viewed profile, see *Profile object*; null if not found. |

### `difficulty_view_request` (client, new)

Logged by the client command when `/difficulty <player>` is forwarded to the server.

| Field | Type | Meaning |
| --- | --- | --- |
| `target` | string | The typed player name. |
| `sent` | bool | False if not connected (then an error is shown in chat instead). |

## Other behaviour changes

* Entity sync: a scene client no longer registers entities for objects that were spawned locally (by an FSM or
  spawner running on the client). Only the scene host's `EntitySpawn` decides about spawned entities; previously the
  client registered them with a locally chosen ID (which could collide with the host's IDs) and logged the warning
  `Game object was spawned while not scene host, this shouldn't happen`. Now this is a debug log
  `Ignoring local spawn of '<object>' by <spawner> while not scene host (<n> so far)`.
* Entity registry: `Song Automaton Tiny` and `Aspid Hatchling` are now synchronised (their types were missing).
  `Mapper Spar NPC` (an NPC with dialogue) is still ignored at startup with a warning. Black Thread enemies (objects
  with the game's `BlackThreadState`, e.g. `Black_Thread_Core` in `Black Thread States ...`) are not supported: they
  have no registry entry, so they run unsynchronised on each client.
* Name tags reset their world rotation and make their world scale positive in `LateUpdate`, so they are no longer
  mirrored while the hero sits on a bench or lies down.
* Scene host transfer: when a client becomes scene host while in the scene, a host object that sits inside a
  container that is inactive on that client (e.g. `Pilgrims/Pilgrim Folder`, activated by game logic that only ran
  on the previous host) is moved to the scene root before it takes over from its clone, so it is actually active.
  The new host also reports the resulting active state of every entity. A client that is demoted while staying in
  the scene now hands each entity back to its clone (position, scale, animation, active state) instead of keeping
  its host objects running. The same bug exists in upstream `entity-sync` (identical `Entity.MakeHost`).

### `scene_host_transfer` (client, new)

Logged after a scene host transfer packet was applied (becoming host or being demoted in the current scene).

| Field | Type | Meaning |
| --- | --- | --- |
| `scene` | string | The scene. |
| `becameHost` | bool | True if this client became the scene host, false if it was demoted. |
| `entities` | array | One object per registered entity: `{"id":<int>,"type":"<EntityType>","activeHost":<bool>,"activeClient":<bool>}` (active in hierarchy). After becoming host, active enemies should have `activeHost:true, activeClient:false`; after demotion the opposite. |

### `promoted_fsm_reloaded` (client)

Logged when an entity takes over as scene host and switching its original on made FSMs anew (an original that was
never awake here, seen with template FSMs): their variables and states were restored once more. `ssmpId`, `object`,
`states` (per FSM, `name:state of the previous host>state now`).

### `promoted_walk_back_restarted` (client)

Logged when a new scene host takes over Garmond on his way back from a duel, or waiting to be asked: the way is gone
again from its first state (`Citadel Unalart Idle`), which looks up where to. `ssmpId`, `from` (the previous host's
state).

### `promoted_boss_state` (client)

Logged when a boss entity takes over as scene host: `ssmpId`, `type`, `object`, `clientActiveUsed` (active state used
for the original), `restoredFromLeaveDeactivation`, `deactivatedAgo`, `hostActiveSelf`, `hostActiveInHierarchy`,
`inactiveParent`, `hasParent`, `hp`, `isDead`, `fsmStates` (`<fsm>:<state>` list). `promoted_boss_inactive` follows
when the alive boss was shown by the previous host but is still inactive afterwards.

### `promoted_boss_deactivator_disabled` (client, new)

A boss that is alive and active on the previous host got its `DeactivateIfPlayerdataTrue` components disabled when it
took over, because the new host's own save has the flag set (boss defeated before) and the component would deactivate
the boss as soon as it is enabled. Fields: `ssmpId`, `type`, `object`, `boolName`, `flagValue`, `deactivatorObject`.
Before this, the boss was inactive on the new host (`promoted_boss_inactive`).

### `promoted_fsm_stuck` (client, changed)

A promoted boss FSM stayed in one state for 20 s while the state has transitions. Now logged once per FSM (max 6 per
boss, before: once per boss, which hid the main FSM behind a benign sub FSM). New fields: `constraints`, `grounded`
(terrain directly below), `position`, `layer`, `colliders` (`name[on|off,trigger,layer n,active]`), `transitions`
(`EVENT->State`), `actions` (`index:Type[EAF]`: E enabled, A active, F finished; lower case = not), `variables`
(FSM variables `name=value`, max 80), `animation` (tk2d clip, playing, frame). Existing: `velocity`, `bodyType`,
`awake`, `simulated`, `gravityScale`, `contacts`, `started`, `finished`, `active`, `handleFixedUpdate`,
`handleCollisionEnter2D`, `handleCollisionExit2D`, `enterProxy`, `stayProxy`, `fixedUpdateProxy`, `activeActions`.
Benign sub FSMs (for example `Stun Control: Idle`, `Protect From Below: Can Attack`) also log it.

### `promoted_fsm_recovery` (client, new)

A promoted boss FSM was stuck and was nudged. Only for an alive boss whose body has been at rest for 5 s, at most 4
times per boss and once per state entry. Fields: `object`, `ssmpId`, `fsm`, `state`, `action`, `detail`,
`secondsInState`, `secondsAtRest`, `grounded`, `sincePromotion`. `action`:
`send_land` (state with a collision check, 12 s in state, body on terrain: the state's own bottom-hit event
`detail` was sent) or `reenter_state` (main FSM floats at rest for 20 s in a state with only polling actions and no
spawn/reward/save action: the state was entered again, so its setup actions such as velocity and gravity run).

### `promoted_fsm_resume` (client, new)

A promoted boss FSM was not continued in its state but put into the nearest resting or decision state (name with
Idle/Choice/Choose/Decide, or a `SendRandomEvent*` action; entered completely), found by following the transitions
(not through intro, phase, death, spawn, save states). `reason`: `promotion` (the state at takeover waits for a
landing with `CheckCollisionSide*`, whose entry velocity never ran on this copy) or `watch` (8 s in such a state, or in
an animation-wait state, body at rest). Fields: `object`, `ssmpId`, `fsm`, `from`, `to`, `path`, `reason`, `velocity`,
`gravityScale`, `position`, `grounded`, `sincePromotion`. `promoted_fsm_resume_none` (`fsm`, `state`, `reason`):
no resting state found, nothing changed. Never for a dead boss.

`promoted_fsm_recovery` has a new `action`: `send_animation_complete` (3 s in a state whose tk2d clip action waits for
its completion event while the clip is not playing: the completion event was sent). `send_animation_marker`: the clip
repeats its end section and its marker was passed before the takeover (Lost Lace 'Tendril A Antic'): the event of the
marker was sent.

`promoted_fsm_stuck` is now logged after 6 s (instead of 20 s) for states with a collision check or an animation wait,
and has the extra fields `activeActionNames`, `body` (mass, sleepMode, sleeping, interpolation, collision detection,
autoMass, collider count, inertia, drag), `secondsSinceMoved`, `fixedUpdateCycle`, `secondsSinceFixedCycleChange` (a
stuck value means FixedUpdate does not run), `time` (timeScale, fixedDeltaTime, Physics2D simulation mode, gravity),
`touchingTerrain`; `animation` now also has paused, frame count, wrap mode, fps, clipTime, enabled, clipFps.

### `chat` (client, new)

Logged for every line added to the local chat box (command replies, server messages, player chat), since the
existing `[ChatLine]` log is Debug level.

| Field | Type | Meaning |
| --- | --- | --- |
| `text` | string | The line as shown (may contain Unity rich text tags). |

## Death of the scene host (new)

When the scene host dies while other players are in the scene (full synchronisation), the server transfers the
scene host to another player in that scene immediately (upstream behaviour) and now **also demotes the dead player**,
who is still in the scene until the game respawns them elsewhere. Before, the dead player kept simulating the
scene's entities as well, so two clients acted as scene host. The dead player logs `scene_host_transfer` with
`becameHost:false` and hands every entity back to its clone. When the dead player re-enters the same scene later,
the usual "returning previous host" rule applies (it becomes host again and the other player is demoted).

Other players in the scene now handle the forwarded `PlayerDeath` packet (previously an error
`There is no client update packet handler registered for ID: PlayerDeath`); the death itself is shown through the
player's death animation as before.

The entity log lines `Received health manager update`, `Received collider update for ...` and `Entity was not
controlled` are now Debug level.

### `player_death` (client, new)

Logged when another player in the same scene died: `id`, `player` (username).

### `local_death` (client, new)

Logged when the local hero dies while connected: `scene`, `nonLethal`, `deathType`, `respawnScene`,
`respawnMarker`, `timeScale`.

### `death_respawn_stuck` (client, new)

Diagnostics only. Logged 20 s and 60 s (unscaled) after a lethal death if the hero still has no health or is still in the death scene (a scene change no longer ends the watch); extra fields `activeScene`, `inSceneTransition`, `heroDead`. The game's
respawn (`GameManager.PlayerDead`) waits for the save callback and for a scaled-time delay before loading
`respawnScene`, so this logs what it could be waiting on:

| Field | Type | Meaning |
| --- | --- | --- |
| `scene` | string | The scene of the death. |
| `seconds` | float | The timeout (20). |
| `timeScale` | float | `Time.timeScale` (0 blocks the scaled delay). |
| `gameState`, `uiState` | string | `GameManager.GameState`, `UIManager.uiState`. |
| `isPaused` | bool | `GameManager.isPaused`. |
| `saveRunning`, `saveQueue` | bool, int | Whether a save task is still running / queued (the respawn waits for the save). |
| `respawnScene`, `respawnMarker` | string | Where the game will respawn the hero. |
| `hp` | int | `PlayerData.health`. |

## Application quit (new)

On `Application.Quit` (including closing the window), SSMP logs `app_quit` first and then, with every step guarded
so that nothing can throw out of the quit handler: tells the server that the client disconnects and stops the
network client (no UI/player-object cleanup, since the game is being torn down), stops a locally hosted server
(remote players get a `Shutdown` disconnect), shuts down Steam if initialised, and releases the instance slot mutex.
Waiting for the network send thread is limited to 1 s. The client's network receive threads no longer let an
exception escape when the connection is closed underneath them (an exception escaping a background thread
terminates the process). The save folder is not swapped during quit.

### `app_quit` (client, new)

`{"event":"app_quit","initialized":true}` — `initialized` is false if SSMP was never initialised (quit before the
main menu).

### Time control leak guard (new)

The game's `TimeManager.TimeControlInstance` (created by `GameManager.FreezeMoment` and `BattleScene.EndBattle`,
released in the `finally` block of those coroutines) stays registered if its coroutine is stopped, e.g. when the
`GameManager` is destroyed on quit during a hit-stop. Its finalizer then sets `Time.timeScale` from the GC finalizer
thread during shutdown, which crashes the player (`Crash!!!` with `TimeControlInstance:Finalize` on the stack). This
is vanilla behaviour that a quit at the wrong moment triggers; SSMP does not create time controls. SSMP now releases
all remaining time controls on the main thread at the start of quit (after `app_quit`), and detours the finalizer so
that off the main thread it only unregisters the instance without touching Unity.

### `time_control_leak` (client, new)

| Field | Type | Meaning |
| --- | --- | --- |
| `when` | string | `"quit"` (released at quit) or `"finalizer"` (an unreleased instance was finalized while the game was running). |
| `count` | int | `quit` only: number of released instances. |
| `timeScale` | float | `quit` only: `Time.timeScale` at that moment. |
| `scale`, `type` | float, string | `finalizer` only: the instance's time scale and control type. |


## Scene host on disconnect and with several players (new)

When a player leaves a scene, disconnects or times out while being scene host (full synchronisation), the server
transfers the scene host to one of the remaining players in that scene: the new host gets a promote transfer and every
other remaining player a demote transfer (a no-op for them). The departed player is not sent anything. This was
already upstream behaviour; it is now logged. With several remaining players the new host is the one with the
**lowest player ID** (before: whatever the dictionary enumerated first). The same choice is used when the host dies.

Safety net: if a player enters a scene that has players but none of them is scene host (should not happen), the
entering player becomes host (`reason:"no_host_in_scene"`, warning in the log) instead of nobody simulating the
scene.

Enemy health scaling (`factor = 1 + pct/100 * (min(players, cap) - 1)`) and the boss-fight teleport block (per
target player) do not assume two players; no change needed.

### `scene_host_transfer` (server, new)

Same event name as the client event, distinguished by `side:"server"`.

| Field | Type | Meaning |
| --- | --- | --- |
| `side` | string | Always `"server"`. |
| `scene` | string | The scene. |
| `newHostId`, `newHostName` | int, string | The new scene host. |
| `previousHostId` | int or null | The previous host (null for `first_in_scene` / `no_host_in_scene`). |
| `epoch` | int | Scene host epoch after the transfer. |
| `reason` | string | `first_in_scene`, `previous_host_returned`, `leave_scene`, `disconnect`, `timeout`, `death`, `no_host_in_scene`. |
| `scenePlayers` | int | Players currently in that scene according to the server. |

### `player_disconnect` (server, new)

Logged after the server processed a player's disconnect (after the host transfer).

| Field | Type | Meaning |
| --- | --- | --- |
| `id`, `name` | int, string | The player. |
| `reason` | string | `disconnect` (client said so), `timeout`, `replaced_session` (same player connected again), or `server:<DisconnectReason>` (kick/ban/shutdown by the server). |
| `scene` | string | The player's scene at that moment (empty if loading). |
| `wasSceneHost` | bool | Whether the player was scene host of that scene. |
| `newHostId` | int or null | The player that took over as scene host, null if none (not host or scene empty). |
| `remainingPlayers` | int | Players still connected. |

## World state sync observability (new)

Save (world state) updates are logged as rate limited test events: at most **20 per second per event name**, and
an event identical to the previous one within the same second is dropped. When events were dropped, a summary
`test_events_suppressed` is written at the end of that second. The per-item Info logs (`Received persistent int/bool
save update`, `Received geo rock save update`, `Received save update (...)`, `Found persistent ... in scene`,
`Value for ... changed to`, `Sending persistent ... as save update`, the "not sending" reasons) are now Debug, so
joining no longer floods the log. The full save that is applied on joining is not logged per item; it logs one
`save_current_received` instead.

A world change made by one client (breakable, lever, pickup, geo rock, PlayerData flag) shows up as
`save_update_sent` on that client, `save_update_relayed` with `outcome:"broadcast"` on the server, and
`save_update_received` with the same `key`/`scene` on the other clients. Persistent items (`scene` set) and most
world flags are only sent by the scene host (`isSceneHost`).

### `save_update_sent` (client, new)

| Field | Type | Meaning |
| --- | --- | --- |
| `index` | int | Save data index. |
| `key` | string | PlayerData variable name, or the persistent item ID (game object name). |
| `scene` | string or null | Scene of a persistent item; null for PlayerData. |
| `value` | any | The new value (collections as `"TypeName[count]"`, long strings truncated). For additive values the full value, although a delta is sent. |
| `syncType` | string | `Server` (shared world state) or `Player` (per player). |
| `additive` | bool | Whether a delta was sent. |
| `isSceneHost` | bool | Whether this client is scene host. |

### `save_update_received` (client, new)

Fields `index`, `key`, `scene`, `value`, `syncType` as above, and `from`, which is always null: the packet does not
carry the sender (see `save_update_relayed`).

### `save_update_relayed` (server, new)

Fields `index`, `key`, `scene`, `value`, `syncType` as above, plus:

| Field | Type | Meaning |
| --- | --- | --- |
| `from` | int | ID of the player that sent the update. |
| `outcome` | string | `broadcast` (stored globally and sent to the others), `stored_for_player` (`Player` sync type), `rejected_not_scene_host`. |
| `recipients` | int | Number of clients it was sent to. |

### `save_current_received` (client, new)

`count`: number of values in the full save received when joining.

### `test_events_suppressed` (client/server, new)

`name` (the event that was limited), `rateLimited` (dropped over the limit), `duplicates` (dropped as identical),
`maxPerSecond`.

## Network statistics (new)

Every connection counts its traffic with a few interlocked increments per datagram (sent datagrams and bytes in the
update manager's send path, received update packets and bytes in the receive path, plus whether an update packet
carried entity data: `EntitySpawn`, `EntityUpdate` or `ReliableEntityUpdate`). Rates are computed from the
difference between two reports. RTT is the update manager's smoothed RTT.

### `/netstats` (alias `/net`) — client command (new)

Prints RTT, send interval, packets/bytes per second in and out, entity update packets per second, the number of
synced entities in the current scene, the scene host role and the player counts, and logs `net_stats` with
`trigger:"command"`. Rates are measured since the last periodic report (none in the first 5 s after connecting).

### `net_stats` (client, new)

Logged every 5 s (unscaled) while connected (`trigger:"timer"`) and by `/netstats` (`trigger:"command"`).

| Field | Type | Meaning |
| --- | --- | --- |
| `role` | string | `host` (this game also hosts the server) or `client`. |
| `trigger` | string | `timer` or `command`. |
| `rtt` | int | Smoothed RTT to the server in ms. |
| `pktIn`, `pktOut` | float or null | Update packets received / datagrams sent per second (null in the first report). |
| `bytesIn`, `bytesOut` | float or null | Bytes per second. |
| `entityIn`, `entityOut` | float or null | Update packets with entity data per second. |
| `scene` | string | Active scene. |
| `entities` | int | Synced entities registered in the current scene. |
| `isSceneHost` | bool | Whether this client is scene host. |
| `players`, `scenePlayers` | int | Connected players including this one / players in the current scene including this one. |
| `sendRateMs` | int | Current interval between sent update packets (congestion control). |

### `net_stats` (server, new)

Logged every 5 s while the server runs (also by the server inside a hosting game).

| Field | Type | Meaning |
| --- | --- | --- |
| `role` | string | Always `server`. |
| `players` | int | Number of players in `clients`. |
| `clients` | array | Per player: `id`, `name`, `scene`, `isSceneHost`, `rtt` (ms), `pktIn`, `pktOut`, `bytesIn`, `bytesOut`, `entityIn`, `entityOut` (per second from the server's view of that connection, null in the first report for a player), `sceneEntities` (entities the server stores for the player's scene), `delayed`, `dropped` (datagrams of this connection that the network simulator held back / threw away, both directions, since the connection began). |

### `netsim_changed` (server, new)

The network simulator was switched on, changed or off by `/netsim` or a test tool (see `network-simulator.md`). Fields:
`on`, `settings` (the rule that was set, or `off`).

## Black thread HP (new)

In the black thread world (act 3) the game's `BlackThreadState.SetupThreaded` multiplies an enemy's HP by 2 (or a
per-enemy custom multiplier such as 4) when the enemy starts. Two problems are fixed:

- **Takeover:** a scene client never starts its host objects. When it became scene host, the host object started
  then and the game multiplied the synced HP (which already had the multiplier) again (80 → 320). HP that came from
  the network is now kept across `SetupThreaded` (once for host objects, always for client objects).
- **Initial HP:** if the host object's HP changed before the scene host was determined (the multiplier at start),
  no health update was sent, so clients kept the unmultiplied HP (200 vs 100). On becoming scene host, the difference
  between the client object (still at its created HP) and the host object is now sent as a health update.

The visual black thread state and its attacks are still not synced.

`HealthManager Die was called on host/client entity` is now Debug.

### `black_thread_hp_kept` (client, new)

Logged when the multiplier was undone: `object`, `hp` (kept), `gameHp` (what the game set), `isFirst`.

## World state changes by any player (new)

- **Players that are not scene host** can now change the world. The client sends a persistent item change that is
  progress (bool becomes true: lever pulled, wall broken, item picked up; persistent int increases; geo rock has fewer
  hits left) and a PlayerData bool that becomes true. The server accepts such an update from a player that is not
  scene host if the player is in the item's scene and the value is new for the server (stored value absent or less
  progressed). Other non-host updates are still rejected (`save_update_relayed` `outcome:"rejected_not_scene_host"`).
- **No bulk send on scene entry.** Persistent item changes are only evaluated after the server told the client its
  role in the scene (the scene host flag of the previous scene was used before, which caused rejected sends). Changes
  in the first 1.5 s after that are the scene loading its saved state: only the scene host sends them, and only for
  items the server has no value for yet (the first visit still shares the host's state). A value equal to the last
  value known from the server (received or sent) is never sent.

## Boss defeat flags in co-op (new)

`defeated*` PlayerData flags are per player (`SyncType: Player`), and only the scene host runs the boss logic that
sets them, so the player who was scene host got the defeat and the others did not. Now, when a player reports a
`defeated*` flag becoming true, the server also stores it for every other player in the same scene at that moment and
sends it to them (a hosting player's game applies it too, although it otherwise ignores player-specific data from its
own server). Arena state (`Battle Scene` persistent bools, `SyncType: Server`) is shared world state; a non-host
player's arena completion is now accepted as progress (see above), so the arena stays cleared for everyone.

### `boss_defeat_shared` (server, new)

`flag`, `from` (reporting player ID), `scene`, `to` (IDs that newly got the flag; empty if all had it).

## `/door` (alias `/doors`) and `/flags` — server commands, authorized only

`/door list [page]`, `/door open|close <number|name|all> [--save]`, `/flags [filter] [page]`. Only for a player in a
room. The server sends a `SceneEffect` of kind `RoomAdmin` (`list`, `flags`: to the sender; `open`, `close`: to
everybody in the room, the others also get a chat line). Each game acts on its own room; the scene host's gate and
entity sync carry on from there. Numbers are by path in the room, the same in every game. Without `--save` the
persistent items on a forced door are left alone (`dontSave`, not sent) until the room is loaded again. A forced-open
gate is not shut again by the mod in that visit.

Client events: `admin_doors` (`scene`, `doors`), `admin_door` (`scene`, `shut`, `save`, `doors`), `admin_flags`
(`scene`, `filter`, `lines`).

## `/worlddata` (alias `/wd`) — server command, authorized only (new)

Reads and changes the world state stored by the server, for tests. IDs with spaces must be quoted.

- `/worlddata get <scene> <id>` / `/worlddata set <scene> <id> <value>` — persistent items by base scene name and
  object name: bools (`true`/`false`), ints (-1 to 254), geo rocks (hits left). Stored and sent to all clients (Player
  items: to every online player).
- `/worlddata get pd <name> [player]` / `/worlddata set pd <name> <value> [player]` — PlayerData (bool, int, float,
  string). Per player variables such as `defeated*` need the player name. Note: the hosting player's game ignores
  player-specific values from its own server (except a shared defeat flag becoming true), so setting such a value
  for the hosting player only changes the server's copy.

Example: `/worlddata set Bone_04 "Bone Lever" false`, `/worlddata set pd defeatedMossMother false Saltymate8`.

### `world_data` (server, new)

`action` (`get`/`set`), `kind` (`persistent`/`playerData`), `scene`, `id`, `value`, `previous` (set only), `syncType`,
`player` (PlayerData per player), `by`, `ok`, `message`.

A player's own variables (abilities, maps, keys, ...) need the player: `/wd get pd hasDash Ben`,
`/wd set pd hasDash true Ben`. That player's game reads or writes it and answers, the host's game too; the server
stores nothing (docs/design/catch-up.md). Events: `world_data` (server, with the game's answer), `personal_set`
(client).

## `/give` and the catch-up

`/give <player> <item|catchup>`, `/give list [filter]` (admins). Events: `give_command`, `catchup_command` (server),
`catchup_applied` (client: asked, given, names, failed, by).

## Teleport and memory scenes (new)

Memory scenes (`Memory_*`) are entered and left through the game's own memory sequences; a plain scene load out of
one left the game stuck in `EXITING_LEVEL`. Teleports are now refused when the teleported player is in a memory
(server: by scene name; client: also by `MapZone.MEMORY`) and when the target is in a memory
(`teleport_refused` reasons `'<player>' is in a memory, teleporting out of memories is not supported`,
`'<target>' is in a memory, teleporting into memories is not supported`, client: `Cannot teleport out of a memory,
leave it first`, `Cannot teleport into a memory`).

### `entity_revived` and `entity_revive_applied` (new, rate limited 20/s)

Enemy revive sync, see `docs/design/death-sync.md`. `entity_revived` (scene host): `object`, `ssmpId`, `hp`; the host
object came back alive (isDead false, hp > 0, active) after its Death packet was sent. `entity_revive_applied` (scene
client): `object`, `ssmpId`, `hp`, `active` (client copy active after applying).

### Boss rewards and dying bosses (new, `docs/design/boss-rewards.md`)

* `boss_reward_table` (client): `source` (`embedded` or the config file path), `bosses`, `enabled`.
* `boss_reward_window` (scene host): `flag`, `state` `open`|`closed`, on close `reported`.
* `boss_reward_candidate` (scene host): a personal grant in a defeat window: `flag`, `reward`, `inTable`, `enabled`,
  `shared`, `scene`, `secondsAfterFlag`.
* `boss_reward_sent` (scene host): `flag`, `reward`, `boss`.
* `boss_reward_relayed` (server): `flag`, `rewards`, `from`, `to`. `boss_reward_catchup_sent` (server): `player`, `flags`.
* `boss_defeat_announced` (server): `flag`, `names`, `present` (IDs of the players in the room at the defeat; they
  get no message). `boss_message` (client): `flag`, `text`, the chat line shown. `boss_message_unnamed`: a flag without
  a boss name, no message. `boss_reward_unnamed`: a reward without a name, not said.
* `boss_reward_icon` (client): `reward`, `sprite` (name of the game sprite put beside the reward's name, empty where
  none was found). `boss_message` has `icons`, the number shown.
* `boss_defeat_announced` also has `record` (journal record of the boss, empty if unknown; the message then uses the
  table name). Its `flag` is `boss:<EntityType>` for a boss without a defeat flag. `boss_win_seen` (scene host):
  `scene`, `boss`, `record`, such a boss is beaten. `boss_won` (server): `scene`, `boss`, `by`, once until the room was
  empty or the scene host started a new fight there; each Gargant Gloom has its own.
* `boss_fight_ended` has the reason `boss_won` when a boss without a defeat flag ends the fight; nothing starts in that
  room again until it was empty, except what the scene host starts (its boss is back). A Gargant Gloom's win does not
  hold up the next fight.
* `boss_reward_granted` also has `present`: false means no screen, popup or hero reaction.
* `boss_reward_granted` (every client that applies one): `flag`, `reward`, `player`, `reason` `live`|`catchup`
  (`table` as player for the table catch-up), `applied`, `alreadyOwned` when it was owned. `boss_reward_unsupported`: id
  that cannot be granted.
* `hero_anim_named` (client): a clip without an `AnimationClip` value, sent by name. `side` `sent` (`wrapMode`) or
  `played` (`library`). `hero_clips_by_name` (once per game): `library`, `count`, `clips` (joined by `|`) of the hero's
  libraries that would go this way.
* `hero_anim_unmapped` (client): `clip`, `reason` `name_too_long`|`wrap_mode`, `wrapMode`, `frames`, `count`, `relinquished`,
  `scene`. `hero_anim_clip_missing` / `hero_anim_clip_fallback`: remote player object lacks a clip / found in another library.
* `remote_move_sound` (watcher): `sound` `run_start`|`grunt`|`attack_voice`|`bonk_voice`|`fsm` (slide, wall bonk), `clip`, `player`; the mover logs
  `sound` `sent` with the FSM `state`. Sounds of another
  player's movement taken from its clip; grunts and attack voice only by the game's own chance. Footsteps are one-shots
  on the object `SSMP Steps` and have no event.
* `boss_death_follow` (scene host): `object`, `mode` `none`|`object`|`corpse`, `corpse`, `corpseInteraction`.
  `boss_death_follow_applied` (client): `object`, `mode`, and for corpse `corpse`, `fsmsDisabled`, `fsmsRunning` (FSMs that only stage the death keep running on the client),
  `unsafeAction` (first action type that kept an FSM off), `interactionsDisabled`, `pickupsDisabled`, `bodiesFrozen` (rigidbodies of the corpse made kinematic with zero velocity: the corpse only
  moves to the position the host sends, ~10 packets per second, smoothed; before, its own physics slid it away from the host
  corpse once the host corpse stopped).
  `boss_corpse_thawed` (client that becomes scene host while following a corpse): `object`, `corpse`, `bodies`, `components`;
  body types, FSMs, interactions and pickups of the corpse are given back at its position. No packet format change.
  `boss_corpse_state_applied` (client, first packet and every 20th): `corpse`, `count`, `x`, `y`. `boss_corpse_follow_ended` (scene host): `object`, `corpse`, `reason` `destroyed`|`inactive`|`timeout`, `statesSent`, `hostObjectGone`. A host corpse that moves while the client corpse stays put with no `boss_corpse_state_applied` after the first means the packets are not sent or arrive late; `boss_corpse_thawed` also has `statesApplied`.
  `boss_interaction_blocked` (scene client): `object`, `scene`.

### `host_corpse_emitted` and `special_death_entity` (new)

Diagnostics for a corpse that exists on the scene host but never on the client (Furm 'Bell Goomba': hasSpecialDeath, never
marked dead, so no Death packet, no `client_corpse_probe`). `special_death_entity` (every client, once per entity with
`hasSpecialDeath`): `object`, `ssmpId`, `hostDeathEffects`, `clientDeathEffects`, `hostFsms`. `host_corpse_emitted`
(scene host, each `EnemyDeathEffects.CorpseEmitted`): `object`, `ssmpId`, `corpse`, `insideDie` (emitted by the
`HealthManager.Die` hook), `isDead`, `hp`, `hasSpecialDeath`, `deathSent`. Kill a Furm on the host: no `host_corpse_emitted`
while `Corpse Bell Goomba(Clone)` appears means the corpse is spawned by an FSM action; `host_corpse_emitted` with
`isDead=false` means the death effects emit it without a kill and a corpse packet is needed.

### `standalone_corpse_sent`, `standalone_corpse_suppressed`, `standalone_corpse_applied` (new)

A corpse the scene host emits without the entity dying (Furm: `SimulateDeath` in FSM state 'Die', the entity revives
after 8 s) is sent as a Death component packet of kind 3 and emitted on the clients; the client copy is not marked dead.
The corpse waits 0.35 s on the host: a Death packet in that time (or within 1 s before the emission) carries the corpse
instead, so there is no second one. The packet is not stored for late joiners (the server keeps no Death data).
`standalone_corpse_sent` (scene host): `object`, `ssmpId`, `variant` (corpse prefab name), `x`, `y`, `flipped`, `count`.
`standalone_corpse_suppressed` (scene host): `object`, `ssmpId`, `reason` (`after_death_packet`).
`standalone_corpse_applied` (client): `object`, `ssmpId`, `variant`, `prefab` (the prefab the copy has now), `corpse`
(null: nothing emitted, the variant prefab was not found in the FSMs or `doNotSpawnCorpse`), `x`, `y`, `flipped`,
`clientIsDead` (must be false). Kill Furm on the host and on a client: one sent + one applied per `host_corpse_emitted`
with `isDead=false`, `corpse` non-null, and `Corpse Bell Goomba(Clone)` active near the host corpse position on the
client; a boss kill must give no `standalone_corpse_sent` for its own corpse.

### `entity_client_position_deviation` (client, new)

Diagnostics for a client copy that stays more than 1.5 units from the last position received from the scene host for
0.4 s (Lost Lace in 'Tendril A Whip': 6 to 8 units too low). Once per episode, at most 5 per entity: `ssmpId`, `type`,
`object`, `x`/`y` (copy), `lastReceivedX`/`lastReceivedY`, `distance`, `lastReceivedAge` (s), `receivedTotal`,
`interpolation` (init/data/settled/rest/server position), `bodyType`, `parent`, `enabledBehaviours`. Last received equal to
the host position while the copy is elsewhere: something on the client moves it (see `enabledBehaviours`, `bodyType`).
Last received equal to the copy position: the host position never arrived (compare the host's own position).

### `entity_repeated_death` (client, new)

Diagnostics. Logged once when `Die` was called 10 times on the same host entity object (the per-call log is Debug):
`object`, `count`, `hp`, `isDead`, `active`, `y`.

## Coverage sweep fixes (new)

- **`NullReferenceException ... PersistentBoolItem.LookForMyFSM`**: SSMP read the value of persistent items every
  frame, also after the item was destroyed (broken wall, collected pickup); the game's `GetCurrentValue` then threw,
  every frame, and the exception stopped the check of all following items in the scene. Destroyed items are now
  skipped (also when applying received values) and one failing item no longer stops the others.
- **`Stable entity ID collision`**: the 16-bit scene ID hash can collide (also two objects with the same name and
  position, e.g. spawned clones). The second object now gets the next free ID instead of not being synced; every
  client processes the scene in the same order, so they agree on it. Logged as `entity_id_collision` (Info).
- **`Cannot set the parent of the GameObject 'X' while activating or deactivating the parent GameObject 'Enemy'`**:
  SSMP deactivates entity objects when registering them and activates them again when the scene role is known.
  Enemies that detach a child (patrol point, home, alert range) in `OnEnable`/FSM start did that inside the
  `SetActive` call, which Unity refuses, so the child stayed attached and moved with the enemy. Entity objects are
  now activated with their behaviours disabled, and the behaviours are enabled right after, outside of the
  activation. This may also explain position differences of flyers that return to a "home" child.
- hp ×2 differences (Roachkeeper, Song Creeper) are the black thread multiplier, see "Black thread HP".

Not done: syncing `Black_Thread_Core`, `MossBone Cocoon` and the `Shellwood Wasp` in Shellwood_01 (needs their
behaviour analysed), and the host-only IDs in Dock_03.

### `entity_id_collision` (client, new)

`stableId` (hash), `id` (used), `existing` (object that has the hash), `object`.

## Remote damage diagnostics (new)

Not reproduced from code: a client's 1-damage hit reached its client object (60 → 59) but not the scene host (60).
The damage-dealt multiplier never rounds a hit to 0 (minimum 1), the server forwards non-healing health updates from
any player, and the host applies the delta. The only drop path is a stale health epoch, so the host now logs:

### `entity_health_remote` (client, scene host, rate limited 20/s, new)

Health update from another player: `object`, `previousHp`, `newHp`, `epoch` (sender's), `localEpoch`, `result`
(`applied` or `dropped_stale_epoch`), `hp` (host HP after applying, or current HP when dropped).

## Save slot 0 (new)

`user.dat`, `user.dat.bak1` and `user0_<version>.dat` are the game's files for save slot 0 (`GameManager.profileID`
0), which is never a loaded profile (profiles are 1-4): the game saved without a loaded profile, e.g. while stuck
after the memory-scene teleport or a failed return to the menu. While the multiplayer save folder is active, a save
to slot 0 is now skipped (its callback reports success, so e.g. the death sequence continues) and logged.

### `save_slot0_blocked` (client, new)

`slot`, `scene`, `gameState`, `autoSave`, `stack` (short call stack, to find the caller).

## Server stall and simultaneous timeouts (new)

All server connections share one processing thread (packet parsing and all server packet handlers), and a
connection's timeout (5 s) was only reset when that thread processed a packet. So if that thread was stuck or ended
(an exception outside the packet handlers ended it for good), every player timed out at the same moment, the
hosting game's own client included. The root cause of the stall in the Song_05 case is not known from code; changes:

- The timeout of a server connection is reset when data **arrives** (transport receive thread), not when it is
  processed, so a busy processing thread no longer times out connections that are still sending.
- The processing loop catches and logs exceptions per datagram instead of ending.
- If a send loop itself did not run for over 1 s (process-wide stall: long GC, overloaded machine), the connection
  gets the full timeout again instead of being timed out before the receive threads catch up (`net_loop_stall`).
- Partial packet data is now kept per client; before, the server joined leftover bytes of one client with the next
  datagram of any client (a source of `Invalid packet length read` warnings).

### `server_tick_stall` (server, new)

Logged when processing a single received datagram takes over 1 s: once while it is still stuck (`ongoing:true`, from a
watchdog) and once when it finishes (`ongoing:false`). Fields: `durationMs`, `ongoing`, `activity` (`client <id>:
<packet ids>` being handled), `queued` (datagrams waiting).

### `net_loop_stall` (client and server, new)

`durationMs`, `side` (`ClientUpdateManager` / `ServerUpdateManager`): a send loop did not run for that long.

## Stale local world values (new)

A persistent value that equals what the game's own scene data stores for the item was loaded from the local save,
not changed by gameplay: the game writes scene data only when the scene is saved or left, so a gameplay change
differs from it at the moment it happens. Such values are no longer sent, also after the 1.5 s load window (items
that load late, e.g. arenas). If the server has another value (e.g. reset with `/worlddata`), the server value is
applied to the item and the scene data again (`save_stale_local_value`). `/worlddata set` already sends the new value
to every connected player; players that join later get it with the full save.

### `item_key_differs` (client, `SceneItemKeys`)

A scene object is saved by the game under other names than its own name and room (e.g. both sides of a wall, one item).
`object`, `room`, `saved` (`scene|id` the game uses), `used` (`scene|id` the mod syncs under: the saved one, or the
object name and room where only that one is in the save mapping). Once per object and run. Two objects of one item in a
room show each other's changes; while they load, a `save_update_skipped` with reason "loading, another object of the
item is further" keeps one from taking the other back.

### `save_stale_local_value` (client, new)

`key`, `scene`, `local` (the stale local value that was replaced by the server value).

### `save_update_skipped` (client, rate limited 20/s, new)

A persistent item changed after the scene loaded but was not sent: `key`, `scene`, `value`, `reason` (`not scene host
and not progress`, `loaded from local scene data`), `isSceneHost`. Use it with `save_update_sent` to see whether an
arena's `Battle Scene` item changed at all on the scene host.

## Arena completion (investigation, new)

Not resolved from code. A `BattleScene` reports its persistent value as its `completed` flag, set when its waves are
empty; waves count their enemies as **child objects of the wave**. Arenas that set a PlayerData bool on completion
(`setPDBoolOnEnd`) destroy their persistent item, so it never changes (SSMP skips destroyed items). Boss arenas driven
by an FSM use the FSM bool `Activated`. One SSMP bug found on this path: when a client took over as scene host, a host
enemy inside an inactive parent was moved to the scene root; inside a battle wave that removed it from the wave's
children and could end the wave early. Enemies in battle waves now stay in the wave and the inactive parents are
activated instead. `save_update_skipped`/`save_update_sent` on the scene host show whether the arena item changed.

## Boss and battle gating in co-op (behaviour, new)

Enemies, bosses and their FSMs run on the scene host, using the scene host's PlayerData (e.g. `encountered*`,
`defeated*`, quest and story flags) to decide whether a fight starts, is skipped or plays its first-encounter intro.
These flags are per player (`SyncType: Player`). So the fight follows the scene host's progress: a host with a fresh
save may see a different intro or trigger path than a host that already fought the boss, and a boss that the scene host
defeated does not appear even if another player has not defeated it. Not changed: making these flags world state
would change single-player-save semantics for everyone; a per-arena override would need each boss's FSM conditions.
Shared defeat flags (see "Boss defeat flags in co-op") keep the players who fought together consistent.

## Cheat fields not synced (new)

The PlayerData fields `isInvincible` and `infiniteAirJump` (set by debug/cheat tools such as the harness godmode) are
no longer synced (`"Sync": false` in `save-data.json`).

## `damage_taken` with the normal profile (changed)

`damage_taken` is now also logged when the difficulty profile does not modify anything (then `raw == applied`), and
every `damage_taken` has a `preset` field with the active profile's preset name (`normal`, `custom`, ...).

## Joining clients and save slot 0 (behaviour, changed by own saves)

Joining clients (full synchronisation) now choose their own save slot 1-4, see "Own saves" below. The game saves into
that slot of the multiplayer save folder (`<save dir>/ssmp/user<n>.dat`), so `GameManager.profileID` is 1-4 and
`save_slot0_blocked` (a save to real slot 0 in the multiplayer folder, which stays blocked) is not expected for
joiners any more. The "slots 0/1/2" of the harness are SSMP instances (`--ssmp-instance`), not save slots.

## Boss and battle gating in co-op (behaviour, new)

Enemies, bosses and their FSMs run on the scene host, using the scene host's PlayerData (e.g. `encountered*`,
`defeated*`, quest and story flags) to decide whether a fight starts, is skipped or plays its first-encounter intro.
These flags are per player (`SyncType: Player`). So the fight follows the scene host's progress: a host with a fresh
save may see a different intro or trigger path than a host that already fought the boss, and a boss that the scene host
defeated does not appear even if another player has not defeated it. Not changed: making these flags world state
would change single-player-save semantics for everyone; a per-arena override would need each boss's FSM conditions.
Shared defeat flags (see "Boss defeat flags in co-op") keep the players who fought together consistent.

## Cheat fields not synced (new)

The PlayerData fields `isInvincible` and `infiniteAirJump` (set by debug/cheat tools such as the harness godmode) are
no longer synced (`"Sync": false` in `save-data.json`).

## `damage_taken` with the normal profile (changed)

`damage_taken` is now also logged when the difficulty profile does not modify anything (then `raw == applied`), and
every `damage_taken` has a `preset` field with the active profile's preset name (`normal`, `custom`, ...).

## Joining clients and save slot 0 (behaviour, new)

With full synchronisation a joining client does not select a save slot: it enters the game directly with the save
data the server sends (`SetSaveWithData` + `EnterGameFromMultiplayerMenu`), so `GameManager.profileID` stays 0. The
"slots 0/1/2" of the harness are SSMP instance slots (`--ssmp-instance`), not save slots. A joining client's progress
is stored by the server (per auth key in the host's `user<slot>.modsav`, written when the host saves) and sent back
on the next join, so the local slot 0 file was only a copy that the next join overwrites. That is why
`save_slot0_blocked` fires for a joining client (e.g. from `ReturnToMainMenu`); nothing is lost by skipping it.
Not changed.

## Own saves and world sync (design: `docs/design/own-saves-world-sync.md`)

### Class table (step 1, no behaviour change)

`SSMP/Resource/save-data.json` now has a `Class` (`world`/`personal`) for every PlayerData field and persistent
item, `Merge` for world PlayerData (`or`, `max`, `session`, `bundle`) and `StoryBundle` (decision D1). The 194 PlayerData
fields of the game that the mapping lacked are added with `Sync: false` (their sync follows from the class in step 3).
Generated by `docs/design/tools/classify_save_fields.py` + `apply_class_table.py`. Nothing reads the class yet.

#### `save_class_table` (client and server, once at start)

`side` (`client`/`server`), `world`, `personal` (PlayerData fields per class), `unsure` (always 0, every field is
decided), `storyBundle` (PlayerData + items in the story bundle), `items` (`world`, `personal`, `geoRocks`),
`unclassified` (entries without a `Class`, must be 0). Client only: `missingFromGame` (PlayerData fields of the game
that are not in the mapping, must be 0) and `missing` (first 10 names).

The `PlayerData` JSON-typed fields (`System.Byte[]`) are only polled for changes when they are synced.

### Joining with an own save slot (step 2)

After the connection is accepted, a joining client (not the host's own client, not without full synchronisation) opens
the game's slot screen (`UiManager.OpenJoinSaveSlot`, reads the multiplayer save folder), loads or creates the slot and
enters the game with its own save. The server's save is no longer applied.

Harness: set `--ssmp-join-slot=<1-4>` (launch argument) or the environment variable `SSMP_JOIN_SLOT`. Then no slot
screen is shown after the connect: an existing slot is continued, an empty slot starts a new game (like pressing the
slot button). Works with the multiplayer menu join (Join a Game -> Direct Connection -> Connect) without extra clicks. Invalid values are
ignored with a warning. Without the option the slot screen is shown (the host path through the slot screen is unchanged).

#### `join_slot_selected` (client, new)

`slot` (the `GameManager.profileID`, 1-4), `newGame` (bool), `source` (`ui`, `argument` or `setting`, see `/joinslot`). Logged when the slot's game
start was triggered (the save itself is loaded asynchronously). `ssmp_info` has the new field `profileID`.

#### `/joinslot` — client command, work offline (main menu)

For when the game is started through a mod manager and no launch argument can be set.

| Command | Effect |
| --- | --- |
| `/joinslot` | Show the join slot setting (also logs `join_slot_set`, `changed:false`). |
| `/joinslot <1-4>` | Join with that save slot without the slot screen. Stored per instance in `modsettings*.json` (`JoinSlot`), survives restarts. Slot 0 and anything else is refused (usage message, no event). |
| `/joinslot ask` | Clear the setting: the slot screen is shown after connecting. |

The launch argument `--ssmp-join-slot` / `SSMP_JOIN_SLOT` still wins over the setting.

##### `join_slot_set` (client, new)

`slot` (effective slot 1-4, or null for ask), `source` (`argument` launch option, `setting`, or `ui` = ask), `setting` (the
stored value, null for ask), `changed` (false when the command only showed the state).

### World snapshot overlay

World PlayerData (class `world`) is now `SyncType: Server` (stored in the server's global save data, synced to everybody;
set in `SaveDataMapping.Initialize` from the class: `IgnoreSceneHost` unless the merge rule is `session`). The server's
`CurrentSave` in `ServerInfo` is the **world snapshot**: global save data restricted to world keys. A joining client
(`BeginJoin`) records the snapshot, holds back its own change sending and ignores live world updates (they are recorded)
until its character is loaded. Then it takes world values that the server does not have back to those of a new game
(`world_value_reset`), applies the server's world (`world_overlay_applied`), resets its change baseline, and repeats the
overlay at the first non-menu scene (a new game resets the values in between).

#### `world_overlay_applied` (client, new)

`phase` (`slot_loaded` or `first_scene`), `applied` (world values written), `differs` (own value differed from the
host's), `ownExtra` (own value was further along: bool true vs false, larger int, i.e. progress that is hidden while
connected).

#### `world_overlay_diff` (client, new, rate limited)

`key` (PlayerData name or item id), `scene` (items), `own`, `host`, `storyBundle`. **Changed:** one line per counted
difference (`differs` of `world_overlay_applied` = number of lines before rate limiting), story bundle diffs are
logged first so the rate limit only drops ordinary ones, and values are compared decoded (an int item with the same
value but a different byte encoding is no difference any more, no `51->51` lines).

`fast_travel_state` (host and client, one per stage): where fast travel (`DiscoveredLocations`) gets lost. `stage` = `host_seeded` (server world seeded from the host's save), `snapshot_received` (joiner got the world snapshot), `overlay_slot_loaded` / `overlay_first_scene` (host world applied to the joiner's save). Fields: `index`, `inValues` (the value is part of the values at that stage), `hostLocations` (number of locations in the host's value, -1 if absent), `ownLocations` (client: the live `PlayerData.DiscoveredLocations` count), `sync` (the mapping's Sync flag after the class policy), `jsonField` (registered as JSON field). `FastTravelLocationData` is always serialised with Newtonsoft (the serialiser the game's own saves use; its list is filled by an `OnSerializing` callback) in the same `{"value":{"savedData":[...]}}` layout, never with JsonUtility.

`entity_client_die_suppressed` (client, rate limited): `object`, `scene`; the game called Die on a client entity (replaces the debug log flood).

`death_respawn_scene_changed` (client): `from`, `to`, `seconds` while waiting for a respawn.

`menu_return` (client): `stage` (`gm_return_hook` = start of every `GameManager.ReturnToMainMenu`, `ui_return_hook`, `start`, `skipped_already_returning`, `game_manager_returned`, `main_menu_reached`, `main_menu_timeout`, `preload_skipped` = the death sequence's respawn scene preload was not started because the game is returning to the menu (extra `scene`, `activeScene`), `leave_session` = the return was not started by the pause menu (ending, credits) and the player was still connected: the session is left now, `title_reached` = Menu_Title is active after a return started by the mod, `transition_held_back` / `transition_released` = a scene transition (respawn, exit) requested during the return was not started / was started after all because the return ended in the game (extra `scene`), `preload_ended` = a scene preload was still pending after the save and is ended with the game's own ForceEndPendingOperations, `stuck` = still not in Menu_Title 15 s after the return began (extra `seconds`, `activeScene`, `sceneCount`, `gameManager`, `heroExists`)) plus `gameState`, `uiState`, `isLoading`, `inSceneTransition`, `saveQueued`, `saveTaskRunning`, `saveTaskQueue`, `saveFolder`, `connection`, `timeScale`, `preloadPending` (a scene preload of the game is still pending). Only one return to the menu runs at a time. A hero death while returning to the menu used to leave a pending respawn preload that blocked the Menu_Title load (stuck in Quit_To_Menu).

#### `world_snapshot_sent` (server, new)

`player` (username), `count` (values in the snapshot), `personalExcluded` (stored values left out because they are not
world; 0 once step 4 is in).

#### `save_current_received` (client, changed)

Now `count` (values in the snapshot) and `world` (the world keys of it that were recorded).

#### `boss_defeat_shared` (server, changed)

`defeated*` flags are world state: logged when a `defeated*` flag becomes true and is broadcast, `to` is every other
player (not only the scene), `world: true`.

### Personal data is not synced any more (step 4)

* `SaveDataMapping.Initialize` sets `Sync = false` for every personal PlayerData field and persistent item, and for all
  geo rocks (personal, decision D3). Clients therefore never send them (`save_update_sent` has no personal key: not a
  pickup, not `geo`), and their change polling (also of JSON fields and string lists) is skipped.
* The server rejects a save update for a personal key (an old or modified client): `save_update_relayed` with
  `outcome: "rejected_personal"`; nothing is stored or relayed. `ServerSaveData.PlayerSaveData` is no longer written
  (the `SyncType.Player` branch and `ShareDefeatFlag` are gone; `defeated*` are world flags, see `boss_defeat_shared`).
  `/copysave` finds no stored data any more and is obsolete. `/worlddata` does not store personal PlayerData variables.
* The host does not read or write `<config>/user<slot>.modsav` any more (decision D6, no import).
* Steel Soul (decision D5): `permadeathMode`, `bossRushMode` and the boss statue fields are personal. The server side
  wipe of per-player data on death (`ServerSaveData.IsSteelSoul`) can no longer trigger and has a TODO (step 8).

#### `save_update_relayed` (server, changed)

New `outcome` value `rejected_personal`.

#### `remote_save_skipped` (retired)

No longer logged: the host does not write `.modsav` files.

#### `connect_rejected` (server and client, new)

`reason` (`username_taken`), `side` (`server` or `client`), server also `name`. A second player that connects with the
username (case-insensitive) of a connected player is rejected in the server info (`ServerConnectionResult.UsernameTaken`,
message "Username already in use") instead of timing out. The client logs the event when the response arrives, shows the
error in the connect menu and writes a chat line. A reconnect with the same auth key still replaces the old session
(`player_disconnect` reason `replaced_session`); the transport identifier (IP) no longer counts as the same player, so two
players on one machine or NAT are not kicked off each other.

#### `entity_spawn_sent`, `entity_spawn_applied`, `entity_spawn_failed` (new)

Generic spawned entity sync, see `docs/design/summon-sync.md`. `entity_spawn_sent` (scene host): `id`, `spawner`,
`spawned` (entity types), `mechanism` (spawning action type, or `EnemySpawner`), `object`. `entity_spawn_applied` (scene
client that created the object): same fields, `mechanism` is the action type the prefab was resolved from.
`entity_spawn_failed` (scene client): `id`, `spawner`, `spawned`, `mechanism`, `reason` (`prefab_not_found_in_spawner_fsms`,
`generic_spawn_disabled`, `not_in_registry_after_spawn`, `spawn_exception:*`, `exception:*`). Setting `GenericEntitySpawn`
in `modsettings*.json`, default true.

Update (ObjectPool.Spawn hook): `entity_spawn_sent` now also fires for pooled spawns of every Silksong action (V1, V2,
V3) and code. Extra fields: `spawnerId` (entity ID of the spawner, or `none` when a plain scene script / director
spawned it; then `spawner` is `none:<fsm object name>`), `childIds` (IDs of child entities, sent in the packet), `pool`
(true when detected at the pool choke point), `prefab`. `mechanism` is the spawning action type (e.g.
`SpawnRandomObjectsRadialV2`), the action found through `FsmExecutionStack.ExecutingAction`. `entity_spawn_applied` has
`spawnerId` and `childIds` as well, and `scene`: the scene the copy's original is in, always the room (never
`DontDestroyOnLoad`, where the pool keeps its objects). New `entity_spawn_failed` reasons: `no_spawner_template_and_no_prefab_name`,
`prefab_not_found_by_name`.

#### `fsm_loop_limit` (new)

Written when PlayMaker disables an FSM for entering more than 1000 states in one frame (Unity log "<object> : <fsm> :
Loop count exceeded limit: 1000"), at most 6 times per run. Fields: `message` (the Unity log line), `fsm`, `object`,
`activeState`, `ringEntries` (state entries of this FSM still in the 256 entry ring buffer), `frames` ([oldest, newest
entry, current frame]), `distinctStates` (state name -> number of entries in the ring), `lastTransitions` (the last 30
`EVENT -> State` entries, chronological; `-` when no event), `floats` (the FSM's float variables, max 40), `hero` (hero
position or null). The ring buffer is filled for every state entry of every FSM (a few stores, no allocation).

#### `enemy_hero_read_redirected`, `fsm_retry_clamped` (new)

`enemy_hero_read_redirected` (scene host): a read-only FSM action (GetXDistance, GetYDistance, GetPosition, GetPosition2d,
CheckXPosition, ChaseObjectVertical, CheckFacingTarget, CheckPassedTarget, FindClosest, MatchScaleSign,
SetPositionToObject(2D), Tk2DAnimationByDirection, FaceObjectV3/V4, DistanceFlyHorizontal) of an enemy read the position
of the approved target (another player) instead of the host's own hero. Fields: `action`, `state`, `fsm`, `object`,
`target`, `targetPlayerId`, `targetPlayer`, `suppressed` (redirects since the previous event). At most once per 10 s per
object/FSM/state/action. `fsm_retry_clamped`: Groal's `Dive Up Antic` / `Retry Frame` loop (more than 12 retries in one
frame) was cut short by clamping `Entry X`; fields `fsm`, `object`, `state`, `retries`, `from`, `to`.

#### `client_corpse_set_rebuilt` and `client_corpse_probe` (new)

Scene client, death of an ordinary enemy whose host emitted a corpse. `client_corpse_set_rebuilt` (`object`, `hostCorpse`):
the copy's corpse set existed but its corpse object had been destroyed (Lavalug: "Corpse Tar Slug Expl(Clone)"), so it was
rebuilt before the death; without it the copy emitted no corpse. `client_corpse_probe` (twice per death, 0.3 s and 1.5 s
after it): `object`, `corpse` (null and `destroyed` when it is gone), `active`, `y`, `hostY` (host corpse y at its
emission), `bodyType`, `simulated`, `gravityScale`, `vy`, `colliders` (name:on|off[:trigger]:Llayer), `components`. A
client corpse whose `y` keeps falling far below `hostY` fell through the floor (seen for Kilik, Beastfly, Skarrlid,
Splinter: the host corpse stays, the client corpse is at y -500 after 4 s).

#### `client_spawn_suppressed` (new)

Scene client: an entity-type object (matches the entity registry) was spawned from the global pool by a local script
and was recycled immediately, because the scene host's copy arrives through `EntitySpawn`. Fields: `prefab`, `object`,
`fsm`, `fsmObject`, `action`, `total`. Setting `SuppressClientSummons` (default true) turns it off. Expect it on clients
during a battle whose director FSM is not an entity (Moss Mother summons, Bay waves); if a fight stalls on a client,
turn the setting off to compare.

#### `boss_defeat_shared` (server, changed again: boss flag list)

Fires for every boss defeat flag, not only `defeated*`: `SaveDataMapping.BossDefeatFlags` is a list copied from the
harness boss table (`defeatedFlags` of `data/bosses.json`, 62 flags) and contains the irregular names (`skullKingDefeated`,
`skullKingDefeatedBlackThreaded`, `spinnerDefeated` (Widow), `DefeatedSwampShaman` (Groal), `wardBossDefeated` (The
Unravelled), `DefeatedBonetownBoss`, `garmondBlackThreadDefeated`, the rock roller, jailer, guard, pilgrim and roof crab
flags). The `defeated*` prefix rule stays as a fallback for flags not in the list. A float flag counts when its value is
not 0: `bayPirateBossDefeated_posX` (Captain Blueblood, the x position of the kill) logs `flag: bayPirateBossDefeated_posX`
when it is set. Same fields as before (`flag`, `from`, `scene`, `to`, `world`). The harness `boss-defeat-shared` check
for the 4 DLC flags (`defeatedBayTownAssault`, `defeatedBayGull`, `defeatedBlueAngel`, `defeatedKelpPirateCrew`) and
the marker now has an event to wait for.

#### `setonce` merge rule (new, save-field-classes.json)

`bayPirateBossDefeated_posX` (float) has merge `setonce`: any player may send it once when it goes from 0 to a value and
the server has none (`IsMonotonicProgress`), the host's value wins at save time, the own value stays if the host has none
(`WorldMerge`, counted as `fromHost`/`keptOwn`/`mixed` in `save_world_merged`). The 40 DLC PlayerData rows that were
`Sync: false` in `save-data.json` are `Sync: true` now (no runtime change, the class policy already synced them).

## Session 15 fixes

#### `boss_defeat_shared` (server, changed: only real defeats)

Logged only when the flag goes from not defeated to defeated on the server (a flag the server already had as defeated is
stored and relayed as before, but not logged again), and not for a bulk update: the event is held back 400 ms, and when
more than 3 defeat flags from the same player arrive inside that window (a save restore/reset, e.g. the harness
`playerdata/restore`, flips dozens at once) none of them is logged (`Debug` line `Ignoring bulk update of N boss defeat
flags`). Delay of the event: about 0.4 s.

#### `/worlddata reset entities <scene|all>` (server command, new)

Clears the entity state (hp, last status) the server stores for the entities of a scene (exact scene name) or of all
scenes. The server keeps it while anybody is in the scene, so a fight restarted in the same scene would otherwise start
with the old state (e.g. Captain Blueblood at -650 hp). Players in the scene keep their live objects; the cleared state
applies to the next player that enters (or to the scene host after everybody left). `world_data` event with
`action: "reset"`, `kind: "entities"`, `scene`, `value` = number of cleared entities.

#### `entity_die_deferred` (client, new, rate limited)

Host `HealthManager.Die` ran but the entity is not dead afterwards (`object`, `hp`, `hasSpecialDeath`). Once per entity;
repeated non-fatal calls are throttled to one per 0.25 s and send no packet (see `docs/design/death-sync.md`).

#### `entity_late_rescan` (client, new)

A scene client got updates for unknown entity IDs and rescanned the scene (`scene`, `attempt` 1-3, `registered` = newly
registered entities, `unknownPending` = buffered updates still waiting). Enemies with a
special death only get a `ZERO HP` event and their FSM decides when they die (candidates for the Slubberlug, Clam, Wraith,
Bell Eater kills that never completed).

#### Client FSMs stay disabled

An entity copy on a non-scene-host client re-disables any of its FSMs that the game enabled again (logged once per entity:
`Client FSM '<name>' of entity (...) was enabled by the game, disabled`).

#### Cogwork Dancers vs Clover Dancers

The registry has one `Dancer A/B` entry (type `CloverDancers`); objects in a `Cog_Dancers*` scene are registered as
`CogworkDancers` (`EntityRegistry.ResolveType`).

## `/return` and safe respawn (new, D7)

### `player_return` (client, new)

The player was sent back to their respawn point. Fields: `from` (position object `scene`,`x`,`y`), `to`
(`{"scene","marker"}` of the respawn point), `reason` (`command`, `force`, `force_boss_fight` or `dead`), `host`
(bool), `geo`, `silk`, `health` (values at the time of the command, they must be unchanged after arriving; the
chat shows `Returning to your last bench (<scene>)`). The scene transition itself shows as the usual scene change
events.

### `player_return_refused` (client, new)

`/return` was refused. Fields: `reason` (`disabled`, `not_in_game`, `cooldown`, `respawning`, `transition`, `memory`,
`not_playing`, `at_bench`, `boss_fight`, `busy`), `from` (position).

### `safe_respawn` (client, new)

Once per join with an existing save (not for new games), after the host's world was applied on top of the own save
and before the game respawns the hero (not for a save inside a memory, see `memory_resumed`). Fields: `outcome`, `reason`, `scene`/`marker` (the own respawn point),
`candidates` (alternative benches considered), `to` (`{"scene","marker"}` or null).

* `outcome:"ok"`: the respawn point is valid and the overlay changed nothing in its scene.
* `outcome:"moved"`: unsafe, `to` is the alternative bench (from `scenesEncounteredBench`, not in a scene with
  conflicts). `reason` is `invalid_respawn` (empty, or not in the game's scene teleport map: the game would
  fall back to the start of the game) or `host_state_differs` (the overlay found a persistent world item in the
  respawn scene that the own save has ahead of the host, e.g. a gate she opened that is closed in the host's world).
* `outcome:"no_alternative"`: unsafe but no other bench known; the respawn point is left as it is (`/return` and
  `/unstick` remain).

### Quitting inside a memory

* `boss_win_recorded` (client): `flag`, `scene`. A Silk Heart boss is beaten: its flag is set at once, not only
  after the heart or the talk, and goes to the world.
* `boss_special_death_held` (client): `ssmpId`, `object`, `states`. The safety net would force the death of a boss
  whose own FSM still has its ending to run (a heart, or a defeat flag stored together with an ability: Phantom,
  Widow): it waits. With a defeat flag it forces the death after 120 s more and stores the flag
  (`boss_flag_after_forced_death`), which brings the ability as the reward; a heart is always waited for.
* `boss_flag_after_forced_death` (client): `object`, `flag`. After `boss_special_death_forced`, a defeat flag that a
  skipped state of the boss would have stored is stored.
* `quest_started_by_world` (server): `quest`. Lace in the Cradle is beaten, nobody is in her room or her memory and
  nobody has started the wish "Pale Monarch", which the game only starts on the way back from that memory.
* `memory_resumed` (client): `memory`, `marker`. The character's save is inside a memory: the player wakes there and
  plays it, as when the game loads such a save by itself. Replaces `memory_borrowed` and the move to a bench.
* `memory_entry_saved` (client): `memory`, `marker`. The first moment of play in a memory that holds the respawn point:
  the game is saved, so that a crash or a killed game still wakes the character there.
* `memory_flag_held` / `memory_flag_released` (client): `flag`, `memory` or `scene`. Another player finished the Bell
  Beast while this one is in (or wakes in) its Silk Heart memory: `defeatedBellBeast` stays out of this player's data
  until the way back is over, since `Bone_05` loads the script of that way back only while the flag is not set.
* `memory_left` / `memory_kept` (client, session end): `reason`, `memory`, `scene`, `marker`, `mapZone`, `granted`.

#### `login_version_mismatch` (server and client, new)

`side` (`server` or `client`), `serverVersion`, `clientVersion` (null on the server when an old client sent no version),
server also `name`. All players must run the exact same SSMP build: the version string is the assembly informational
version `<version>+<short git commit>` (for example `0.3.2.0+e321891`; `-dirty` is appended to the commit for builds with
uncommitted changes, and without git only `<version>` remains). The client sends it in the connection packet
(`ServerConnectionPacketId.ClientVersion`); the server compares it by exact match after the ban and whitelist checks and
answers with `ServerConnectionResult.InvalidVersion` plus its own version. The client shows "Version mismatch" in the
connect menu and a chat line. Server setting `EnforceVersion` (default true, alias `enforceversion`) turns the check off.

`semi_reset_recovered`: one object threw during a semi-persistent reset (bench rest); the reset was finished for the others (`handlers`, `failed`, `fieldFound`).

`promoted_boss_trace`: movement of a promoted boss for 1.5 s after its takeover, a resume or a recovery: `reason`, `samples` (`seconds:x,y vX,Y gGravity tTouchingTerrain`), `states`, `behaviours` (enabled components of the boss object), `parent`.

`entity_client_body_kinematic`: the rigidbody of a client copy had become dynamic (gravity would pull it away from the host's position) and was made kinematic again (`ssmpId`, `type`, `object`, `gravityScale`; once per entity).

## Effect sync: camera shake, vibration, particles (new)

The scene host sends the OnEnter of camera shake, world force, vibration and particle FSM actions of synced entities
(no payload, once per action entry, never per frame); a client in the same scene replays them through the game's own
camera / vibration / particle API (`EntityFsmActions.Effects.cs`, `EntityFsmActions.Particles.cs`,
`EffectReplay.cs`). Hit stop (freeze frames) is never replayed. All events below are rate limited (20/s, duplicates
dropped; every event carries a running `seq`).

### `entity_switch_state_sent` / `_applied` / `_taken_over`

What the FSMs of an entity switched (active state of children and scene objects, renderers, colliders, looping particles; those only from the entry packet) is recorded by
the scene host and stored by the server, so players who enter later get it (Moss Mother: `Cocoon`, `Cocoon Mound`,
`Trap Cocoons`). `_sent` (scene host, on change): `ssmpId`, `object`, `targets` (`path:Kind=0|1, ...`). `_applied`
(client): `ssmpId`, `object`, `onEntry` (from the scene entry packet), `changed` (only what differed), `missing` (paths
not found). `_taken_over` (new scene host): `ssmpId`, `object`, `targets`, `changed` (applied to the original object).
For a boss, a room object that was switched along with its parent (all below an object at once) is only recorded once
it differs from how the room was loaded (Widow: `Ground Bells/Holder N/Bells N/set1`..`set4` and `thread` are not in
`targets`).

### `effect_sent` (scene host, rate limited, new)

`kind` (`camera_shake`, `camera_shake_repeating`, `camera_shake_cancel`, `camera_rumble`, `world_force`,
`world_rumble`, `vibration`, `vibration_stop`, `particle`, `particle_stop`, `particle_setting`), `action` (type name),
`entity` (id), `fsm`, `state`, `object`, `seq`.

### `effect_replayed` (client, rate limited, new)

Same `kind`/`action`/`fsm`/`state`/`object`/`seq`, plus `outcome`: `replayed` or `skipped_<reason>` (`no_profile`,
`not_visible` = the action's own VisibleRenderer is not visible for the local camera, `no_target`, `condition`,
`local_fsm` = the FSM runs on this client itself, so replaying would double it, `no_manager`, `no_data`, `no_camera`)
and `detail` (profile / object name, `range` when the game's own range check against the local camera applies,
`delayed`, `repeating`, `loop`). Compare the `seq`-less counts per `action`+`state` with `effect_sent` of the host.

### `effect_stopped` (client, rate limited, new)

A replayed effect that lasts (repeating shake, looping rumble, particles while a state is active) ended: `kind`,
`action`, `reason` (`state_exit`, `owner_gone`, `owner_inactive`, `owner_dead`, `scene_change`, `became_host`,
`disconnect`, `entity_destroyed`, `restarted`, `timeout` = 120 s safety limit for shakes and rumble, `done`),
`object`, `ageMs`, `seq`. After the host leaves the state, `state_exit` must follow; an effect without a stop event
is still running.

### `camera_shake_started` (host and client, rate limited, new)

Every shake a camera manager starts, whatever the source (FSM action, script, animation event, damage): `profile`,
`source`, `sourceType`, `freeze`, `vibrate`, `canFinish`, `replayed` (true when it came from an effect replay).
Host and client logs can be compared: a shake that is on the host but missing on the client is unsynced; `replayed:true`
shakes must not be followed by a locally produced one of the same profile (double effect).

### `vibration_started` (host and client, rate limited, new)

Every controller vibration that starts: `data` (gamepad / high fidelity asset name), `tag`, `loop`, `replayed`.

## Boss title card sync (new)

The `DisplayBossTitle` action (boss intro title) is hooked on every client (`SceneEffectSync`). The scene host sends the
language key and the side in a `SceneEffect` packet (server-bound id 19, client-bound id 22, reliable); the server
relays it only to the players in the sender's scene at that moment and stores nothing. A title is shown at most once per
scene visit of a player.

### `boss_title_sent` (scene host, new)

`scene`, `key` (language key, for example `SKULL_KING`), `displayRight`, `source` (object name), `fsm`, `seq`.

### `boss_title_shown` (host and client, new)

`scene`, `key`, `displayRight`, `via` (`local` = the player's own FSM action showed it, `remote` = shown because of the
scene host's message), `seq`; local also `source`, `fsm`, `sceneHost`. In a test, every player in the scene must log
exactly one `boss_title_shown` per title (host `via:local`, others `via:remote`, or `via:local` for scene FSMs that run
on every client).

### `boss_title_skipped` (host and client, new)

The title was not shown: `reason` `already_shown` (second time in this scene visit: own FSM and message, or a new scene
host running the boss state again), `other_scene` (the player left the scene before the message arrived; also
`sentScene`), `is_scene_host`, `no_area_title`.

`client_nail_immunity`: the nail immunity of a client copy changed because the local player entered or left the range in which the boss can be hit (Skull Tyrant): `object`, `immune`, `range`, `rangeFound`.

### Arena synchronisation (`arena_*`)

Keys are the hierarchy path of the BattleScene (gates: path plus FSM name). `scene` is in all of them.

- Scene host: `arena_started` (`key`), `arena_state_sent` (`key`, `phase` Locked/Started/Completed, `wave`),
  `arena_gate_sent` (`key`, `state`, `event`), `arena_start_request_applied` (`key`, `result`), `arena_host_takeover`
  (`key`, `phase`, `wave`), `arena_recount` (`key`, `wave`, `alive`, `removed`), `arena_gate_released` (`key`), `arena_trigger_restored` (`key`),
  `arena_gauntlet_revived` (`key`, `wave`, `enemies` switched on again after 15 s with nothing to fight),
  `arena_gauntlet_recovered` (`key`, `wave`, `enemies` killed after 30 s as that did not help, `count` the battle had;
  empty `enemies` = only the count was off).
  `arena_mapper_kept` (`scene`, `how` = `on_load` (`Ant_04_mid` or `Ant_20`) a player who had not met her after the gauntlet now counts as having done so, or
  `arrived` she came to a player who was in the room as the gauntlet ended, with `x`, `y`, or
  `settled` she had arrived but still fought or had not come down, as happens to a player who is not the scene
  host, and was put to rest in her seat; `fought`).
- `promoted_marker_replayed` (`ssmpId`, `object`, `clip`, `frame`): the resumed state of a new scene host waits for a
  marker or the end of a clip that the copy had already got past; the clip goes back to just before it.
- `entity_parked_move_skipped` (`scene`, `object`, `y`): a far move of an enemy that already waits for its wave far
  outside the room was left out, so it is not parked twice.
* Last Judge's entrance (`Coral_Judge_Arena`, `key` = `Boss Scene/Gate L`), a door without gate events: `arena_door_held` (the room shut it, this player is outside and it stays open for him), `arena_door_shut` (he walked in), `arena_door_opened` (`why` = `won`).
* Room intros (Last Judge, Phantom): `boss_intro_asked` (client, walked in or played first), `boss_intro_joined` (`from`, `to`: this
  room's script was moved into the intro), `boss_intro_skipped` (the joined intro did not finish by itself).
- Any: `arena_start_pending` (`key`, `role` unknown/client/expired: a start that is kept up for 30 s), `arena_reset`
  (the server forgot the scene's arenas; server: `arena_scene_reset`).
- Others: `arena_start_requested` (`key`), `arena_state_applied` (`key`, `phase`, `wave`, `from` local phase, `host`),
  `arena_gate_applied` (`key`, `closed`, `fsmState` after), `arena_wave_end_blocked` (`key`).
- All clients: `arena_state_received` (`kind`, `key`, `state`, `wave`, `seq`), `arena_doors_closed` /
  `arena_doors_deferred` (`key`, `heroX`, `heroY`, `inside` = xMin, yMin, xMax, yMax), `arena_membership` (`key`,
  `state` None/Outside/Inside/Dead).
- Any: `arena_room_not_beaten` (`boss`, once per room): a boss death was seen here, but a switched on boss whose defeat flag is not set
  still lives (a gauntlet's enemy that counts as a boss, the first of a pair), so the room does not count as beaten and
  its shut doors stay a fight.
- Server: `arena_server_state`, `arena_state_stored_sent`, `arena_start_relayed`, `arena_member`, `arena_scene_cleared`.

## What a boss tells its room (client)

The scene host's boss FSM sends register events and events by name to other objects. On a scene client its copy
replays them. A register event only reaches listeners of the room that can do no harm (see `RegisterRelay`).

### `placeholder_followed` (client)

The copy of a boss from an extra scene followed its placeholder to the real object in the room, while it was set up.
Fields: `object`, `placeholder`, `target` (empty: not loaded yet, filled in later from the original).

### `register_delivered` (client, new)

Fields: `scene`, `event`, `object` (name of the listener).

### `register_skipped` (client, new)

A listener in the room that did not get the event. Fields: `scene`, `event`, `object`, `reason`: `not_room`, `entity`,
`death_synced`, `battle_gate`, `no_reaction`, `denied_alias`, `script:<type>`, `action:<name>`,
`target_outside_room:<action>`, `pickup:<action>`, `responder:<what>` (an `EventResponder` that does more than move or
sound its own object: `register`, `fsm`, `nothing`, `unknown` or the refused `Type.Method`). Inactive listeners are not
logged. Loose floor debris (`Crown Part`, `Fling Beak`) must now be `register_delivered`.

### `register_relayed` (client, new)

After every replayed register event. Fields: `scene`, `event`, `delivered` (number of listeners).

### `register_denied` (client, new)

The event is about the local hero or their progress and is never replayed. Fields: `scene`, `event`.

### `scene_signal_replayed` (client, new)

Fields: `scene`, `action` (`SendEventByNameV3` or `CallMethodProper`), `event` (event or method name), `target` (object
name, null if the copy could not resolve it).

### `boss_gate_sent` (client, scene host, new)

After a boss of the room died: a gate that was shut at the death opened (or shut again). Fields: `scene`, `key` (object
path), `state` (`Open`, `Closed`).

### `boss_gate_forced_open` (client, new)

The safety net opened a gate that the scene host has open and that stayed shut here for 6 s. Fields: `scene`, `key`,
`by` (`event` = `BG OPEN`, `inactive` = object switched off). Seeing it means the game's own way did not work.

### `entity_switch_state_dropped` (client, scene host, new)

A boss died: its switches of room objects left the record that later entrants get. Fields: `ssmpId`, `targets`.

`boss_death_follow_applied` also has `actionsDisabled`: actions of the client's corpse that only the scene host may run.
The rest of its FSM runs now.

### Boss state on the hidden original (client)

* `entity_original_follows_copy` (client, once per enemy): `object`, `ssmpId`. The switched off original was moved after its copy, more than a unit from where it stood; room objects that read it see the copy's place.
* `entity_child_made` (client, or the new scene host): `object`, `ssmpId`, `child`. An object the enemy made at runtime was missing on this copy or original and was made or moved there.
* `entity_switch_state_full` (scene host, once per enemy): `object`, `ssmpId`, `dropped`. More switched room objects than are recorded; the named one and later ones do not reach the others. Expected: none.
* `entity_enemy_damage_ignored` (client, rate limited, branch fix/s60-garmond): `object`, `cause` (the damager,
  attack type, damage; the damager as `root/../name`), `hp`.
  A damager that belongs to an enemy (the copy's own, or another enemy's) hit a copy and was not this player's: it is
  left out, as enemies hurt each other in the scene host's game.
* `entity_kill_refused` (client, rate limited, branch fix/s60-garmond): `object`, `ssmpId`, `hp`, `restored`, `cause`
  (what last damaged the copy, or `no damage call`). The copy's HP fell to 0 or below by something other than this
  player's hit, tool or damage over time: the HP is put back and the scene host is not told.
* `save_room_part_watched` (every player, branch fix/s88-rooms): `scene`, `items`. A room part loaded beside the room
  (a boss scene) has items that are saved; they are watched like the room's own.
* `entity_original_hp` (client, rate limited): `object`, `ssmpId`, `hp`. A local HP change of the copy was mirrored to the original, which scene scripts poll.
* `entity_original_woken` (client): `object`, `ssmpId`, and `source` (the update of the scene host that did it) or `clip` (found switched on in the entity update, at most every 5 s). The switched off original was on and is off again; its FSMs started over. Expected: none.
* `entity_fsm_rehooked` (scene host): `ssmpId`, `object`, `fsm`, `state`, `action`. The game loaded the actions of an enemy's FSM anew after they were hooked; they are hooked again.
* `entity_original_kept_off` (client, once per enemy): `object`, `ssmpId`. A damager update of the scene host named the enemy object itself as active; the original stays off.
* `boss_original_marked_dead` (client): `object`, `ssmpId`, `hp`. The synced boss died; the original is dead for `GetIsDead` and can not die again after a takeover.
* `client_item_drop` (client): `id` (saved under the original's name), `collected` (true: this player has it already, no drop).
* `client_item_drop_fired` (client): `object`, `ssmpId`. Drop spawned for a boss whose copy stays alive (bind sequence).

## Joining a boss fight (docs/design/boss-join.md)

### `boss_fight_running`, `boss_fight_ended` (server, new)

A boss fight that can be joined started or ended, in every death mode. `running`: `scene`, `source` (`arena`, `hit`,
`walls`: walls that are not gates stand, somebody is between them), `starter`. `ended`: `scene`, `reason` (`boss_dead`, `arena_stopped`, `scene_empty`, `nobody_alive`, `no_boss`, `quiet`).
`boss_fight_busy` (client, at most every 30 s): `scene`, `what` (`hit_enemy`, `hit_by_enemy`, `enemy_alive`): the
fight without doors goes on without a hit on its boss, and the server is told.
`boss_fight_handover` (`scene`): an arena took over a fight that had started without doors.

### `boss_scripted_death` (client, scene host)

A special death boss with no HP that is never marked dead has finished dying. Fields: `object`, `by` (`journal`,
`end_state`, `at_rest`). Once per boss.

### `boss_dying` (client)

A boss that is dead for everybody while its death plays (`boss`, `state` of its script; the Bell Eater). From then on
it is no fight to join and hits or walls start none.

### `boss_hit_reported` (client, new)

A boss and the player hit each other while no arena fight was known (in a running fight from hits: at most every 5 s).
Fields: `scene`, `what` (`hit_boss`, `hit_by_boss`), `doors` (doors of the room may still shut: the offer waits),
`fatal` (the blow killed the player: it starts the fight although the server hears of the death first).

### `boss_damage_unmatched` (client)

The player was hurt while a boss was on the screen and no fight was known, by something that is no part of a living boss.
Fields: `scene`, `source` (object name), `hazard`, `fatal`.

### `boss_walls_reported` (client, scene host, new)

The walls of a boss's own body stand in a fight that runs (`BodyWalls`, the Bell Eater) and no fight was known to the
server: it was told to start one. Field: `scene`.

### `boss_join_state` (client, new)

Fields: `scene`, `running`, `open` (fight without doors).

### `boss_join_offer` (client, new)

The offer appeared (`shown` true, `boss`, `mode`) or went (`shown` false, `reason`: `no_fight`, `off`, `dead`,
`spectating`, `locked_out`, `memory`, `inside`, `close` (no doors or no known arena: the boss, or an enemy of such an
arena, is on the screen or was within 30 units of here), `no_hero`). Fields: `scene`. `inside` also: started the fight,
hit or was hit in it, where there are no doors or no known arena.

### `join_prompt_source`, `join_prompt`, `join_prompt_missing` (client, new)

The offer in the look of the game's button prompts. `join_prompt_source`: the game's prompt object was copied
(`object`, `layer`, `prompts`: the game's own prompts, `FIRST BIND: Bind [CAST]` among them). `join_prompt`: `state`
(`large`, `small`, `hidden`), for a shown one `prompt`, `text`, `button` (the Needolin button's picture belongs to it)
and `hud` (false: the HUD is away and nothing is drawn). `join_prompt_missing`: the object was not found (`why`), the
offer is the plain text; logged once.

### `boss_join_input`, `boss_join_waiting`, `boss_join_request`, `boss_join_cancelled` (client, new)

`input`: `source` (`DoubleTap`, `Hold`, `Auto`). `waiting`: the hero is not controllable yet (`reason`). `request`:
sent to the server (`source`). `cancelled`: given up or refused (`reason`).

### `boss_join_granted`, `boss_join_refused` (server, new)

`granted`: `scene`, `player`, `target`, `to`. `refused`: `scene`, `player`, `reason`.

### `boss_joined`, `boss_join_protection_ended` (client, new)

`joined`: `scene`, `target`, `to`. The protection lasts 1.5 s.
### Boss starter objects (client)

* `boss_starter_lock`: `object`, `locked`, `reason` (`fight_started`|`defeated`|`has_reward`|`open`|`disconnected`).
* `boss_starter_started` (scene host): `scene`, `object`. The fight record was sent.
* `boss_starter_room` (a player who did not start the fight): `scene`, `objects` (room objects switched).
* `boss_starter_released` (a player other than the scene host who started the fight at a shrine): the boss's roar did
  not let them go, so control was given back: `scene`, `object`.
* `boss_starter_stuck_released`: `scene`, `object`, `state`. The intro held the player for 20 s; control given back.

### Scene effects (music, roar hold)

* `fight_music_sent` (scene host): `scene`, `key`, `reason` (`fsm`|`player_entered`).
* `fight_music_applied` (client): `scene`, `key`, `applied`.
* `fight_music_kept` (client): `mixer`, `reason` (`boss_dead`|`no_fight_cue`|`left_after_win`). The silence is not ended by time after a boss's defeat, nor when no fight music runs in the room (a talk before a fight).
* `fight_music_restored` (client): `mixer`, `reason` (`timeout`|`left_scene`|`disconnect`), `found`.
* `roar_stun_started` (client): `burst`. `roar_stun_ended`: `reason`. `roar_stun_skipped`: `reason`, `own` (the scene host's own boss, in range rules for the host).

## Room objects changed by another player (client)

### `room_state_applied`

A received world value was shown on an object of the current room. Fields: `scene`, `kind` (`item` persistent bool,
`item_int` persistent int of a script, `flag` PlayerData bool), `object`, `how`: `live` (with animation and sound), `opening` (the outer door of the Halfway House: a picture
of it slides up),
`loaded` (silently, as when the room loads: within 3 s of entering or with the join overlay); for an FSM object:
`fsm_live` (its own break or unlock plays from the start, as for who did it: breakable wall, blast wall, collapsing
floor, moss vines, jail door, pay machine of a bench), `fsm_done` (put into the state it takes when it finds itself
activated), `fsm_setting_up` (its variable was set before its check), `fsm_restart` (no such state known: its first
states ran again), `hero_near` (sliding platform not moved under or into the hero; it already saves the new place),
`hero_left` (that platform moved now that the hero is away), `riding` (lift the local player stands on), `waiting` (lock or
toll held back until the local player has finished talking or paying), `failed`. `item` also covers moss cocoons and
black thread cores (things with hit points): `live` they die as from a hit, with drops for this player too.
`item_int` with `how=live` is also a step of a shrine (`StateChangeSequence`) run as for who set it off; `flag` with
`how=loaded` also a gate that is gone once its flag is set, for a player who has just come in.
`kind=flag_fsm` is an FSM of the room brought to a world flag; for a Bellway station another player bought, `how` is
the state it was put into (`Sequence Animation` plays it, `Map Up` shows it built), and `beast_told` when the Bell
Beast was told that it may be called.

* `client_pickup_physics_kept` (client, `EntityInitializer`): `object`. Something to collect that an enemy carries (a
  Mossberry) keeps its physics on the copy, so that it falls there too and each player picks up their own.

* `crest_shrine_show_sent` (`CrestShrineShow`, the player at the shrine): `state`, `phase`, `binds`. The others draw
  the binding on that player's copy, on the body of their own shrine (`downed_fall_shown` with `variant` 6 to 10 there).

* `carried_berry_left` (`CarriedBerryLeft`): the Mossberry of a carrier that is not there was put at its place, for a
  player who has not had it. Fields: `x`, `y`.

* `shrine_gate_opened_late` (`ShrineGateLate`): this player came into a Bellshrine while its sequence ran for the
  others, and its gate was opened once theirs had ended. Fields: `object`, `state`.

* `door_opening_sound` (`RoomLiveState`, with the outer door of the Halfway House): `found`, whether the sound of the
  inner door could be had.

## What a room picks with the scene seed (`SceneSeeds`)

* `scene_seed` (client): `scene`, `session`, `kept`, `fresh` (the rounds the room's numbers are derived from), once per
  loaded room.

## The Architect's melody (`MelodyPlate`)

* `melody_known` (client): `state`; this player learned the melody elsewhere, the puzzle stands as known.

## The flea festival (`FleaFestival`)

* `flea_festival_open` (client): on loading, the game had called the festival over for a player who has not had its
  celebration yet; it is open again.

## The maze of the Mist (`MazeSync`)

* `maze_followed` (client): `scene`, `changed` (doors), `way_back`, `right` (the right doors).
* `maze_count` (client): `correct`, `incorrect` (taken over from another player).

## A boss woken by a player who is not the scene host (`BossWakeSync`)

A room FSM that sends an event straight to a synced boss (e.g. `BATTLE START` of Bell Beast, Sister Splinter, Widow).
`scene` on all.

* `boss_wake_asked` (client): `ssmpId`, `fsmEvent`. The own room told the own copy; the scene host was asked.
* `boss_wake_applied` (scene host): `ssmpId`, `fsmEvent`, `how`: `sent`, `not_waiting` (no state of the boss waits for it,
  after 5 s), `harmed` (lost HP or dead: a fight runs or ran), `takes_hero` (a first meeting whose scene would hold the
  scene host, who may be elsewhere), `host_busy` (Lace 1 and the Trobbios, whose first meeting the scene host gets where
  they stand: after 5 s still dead, in a menu, on a bench, held or away), `already`, `no_boss`.
* `boss_wake_room_stopped`: `object`, `state`. The boss died and this player had not walked in: the room FSM does not
  start the fight any more.
* `boss_wake_released`: `reason` (`roar_over`, `timeout`), `seconds`. The room held the player who started the fight and the
  boss of the scene host gives control back only there: given back here.
* `boss_wake_cleanup`: `fsmEvent`. The register event about gates or spikes of the room's end, played for that player.
  With `object` it is a door that the end of the room opens by telling it.
* `boss_wake_room_ended`: `object`. The boss died and the room this player started still waited to hear it, so it
  was told (`BATTLE END`). Not expected while the boss's own message arrives.

Ranges of the boss's own FSM (`Trigger2dEvent` of the active state), tested by the scene host for the other players:

* `boss_range_wake` (scene host): `ssmpId`, `type`, `state`, `fsmEvent`, `range`. Another player touched the range; the
  event was sent to the boss.
* `boss_range_skipped` (scene host, once per boss and state): `ssmpId`, `state`, `fsmEvent`, `takesHeroIn`. The event was
  not sent, because that state takes the control of the hero or talks to them.
* `boss_meet_waits` (scene host, once per boss and reason): `ssmpId`, `why`. Another player stands in the range of a
  Trobbio and the scene host can not be given the meeting yet; asked again while they stand there.

## Talks that start a fight (`IntroTalkSync`)

The NPCs of `BossStarterTable.TalkIntros` (Captain Blueblood's `Final Intro NPC`, Garmond's `Citadel Library NPC`,
Pinstress's `NPC`).
`scene` on all.

* `intro_talk_asked` (client): `npc`. Its talk ended; the scene host was asked to start the fight.
* `intro_talk_started` (scene host): `by` (`scene_host`: its own talk, `other_player`: asked for).
* `intro_talk_refused` (scene host): `reason` (`boss_not_waiting` for 10 s).
* `intro_talk_unanswered` (client): `npc`. No fight 12 s after asking; the talk can be set off again.
* `intro_talk_unstuck` (client): `npc`, `from`. The turn of the boss did not finish on the copy; the talk was ended.
* `intro_talk_closed`: `npc`, `from` (FSM state), `talking`. The fight runs; this player's NPC was ended and switched off
  (a repeatable fight: put where the accepter's is, and left on).
* `intro_talk_fight_over` (scene host): `boss`. A repeatable fight ended without a winner, it can be accepted again.
* `intro_talk_box_closed`: `npc`, `why` (`hurt`, `time`). The safety net closed a box left open in a running fight.
* `intro_talk_lost`: `npc`, `sceneHost`. The scene host changed during a talk with an NPC on an enemy, so its copy went away; the box was closed and control given back.
* `intro_talk_range_restored`: `npc`, `range`. The range that starts the talk was still off after a lost talk and is on again.
* `intro_talk_arrival_asked` (client): `npc`. This player walked up to a boss that has yet to come; the scene host was told.
* `intro_talk_arrived` (scene host): `by` (`other_player`). Its room was sent the walk up, and the boss comes.
* `intro_talk_non_lethal` (every player): `marker`, the place in the room to wake up at. Logged by a client as the
  duel starts, and by anybody whose death in it was spared.
* `intro_talk_death_spared` (every player): `scene`. This player died in the room while the duel's record runs,
  duellist or bystander: the death does not kill, whatever dealt it. `local_death` then says `nonLethal` true.
* `intro_talk_stuck_released` (client): `npc` (with its parent), `destroyed`. The safety net: the NPC of a talk on an enemy whose script runs elsewhere was switched off or destroyed and held the player for 5 s; it was ended and control given back. Always a fault to look into.
* `intro_talk_duel_over` (scene host, branch fix/s44-garmond): the duel ended without a winner and can be asked for
  again. `why` (`left`: the boss gave up, `lost`: it beat the player, `all_lost`: everybody in the room had lost,
  `gone`: the duel still counted as running but the scene host's boss was off or back in `Dormant` for 3 s; every
  player in the room is told so in the chat; `nobody_near`, branch fix/s60-garmond: no living player had been in the
  duel's range for 10 s, whatever the boss was doing; after a change of scene host the 10 s start anew).
* `intro_talk_boss_met_again` (scene host, branch fix/s88-rooms): `scene`, `boss`. The room had met the boss before,
  the boss had not heard of it for 1 s (it was switched off when the room told it): it was told again.
* `intro_talk_duel_resumed` (scene host): the boss had given up on one player while somebody else had not lost; it was
* `entity_prompts_sent` (scene host, `InteractableComponent`): `ssmpId`, `object`, `off` (prompts below the enemy that its scripts have switched off, empty name: the enemy object itself; empty list: none). `entity_prompts_applied` (the others): the same with `changed`, the number of prompts switched off or back on here. So no 'Speak' stays over a boss whose script switched it off (Seth, Trobbio), also for a late entrant.
* `intro_talk_boss_brought_home` (scene host, `IntroTalkSync`): `from` (state of the boss's `Control` FSM, empty: switched off), `x`, `y` (where it was). A duel was over and Garmond did not get back to where he is talked to by himself (fell below the walkway, `fsm_loop_limit` stopped his script, or he is 'Dormant' after a takeover): he is set on his spot and can be asked. After a fighter is gone, the duel does not end as `left` for 10 s while a living player is anywhere in the room.
  put back into the fight.
* `intro_talk_late` (client): `npc`. A talk ended while a fight still counted as running; control given back.
* `defeated_boss_hidden`: `object`. Blueblood waits for his last talk at the scene host, but this player had it and their room went on: the copy is hidden.
* `shared_room_opened` / `shared_room_gate` (`SharedRoomOpening`): `seconds` (how long ago it began for the other player; the animation starts from there). Another player started Grand Mother Silk (the cocoon bursts here too; the way out collapses once this player is past it) or Lost Lace (the darkness goes, the silk figure screams).
* `shared_room_held` / `shared_room_released` (`SharedRoomOpening`): `scene`. Who entered while others were in the room waits with the own opening (Lost Lace) until they said whether it is open; released: it is not, the own one may start.
* `shared_room_view` (`SilkRoomSync`): `scene`, `zone`. The camera zone of the intro was switched on for a player who did not challenge.
* `shared_room_part` (`SharedRoomOpening`): `scene`, `part`. A later part of the opening was shown here too: Grand Mother Silk's 'Intro Shake' (rumble) and 'Silk Enter' (big shake).
* `shared_room_door` (`KitchenGongSync`): `scene`, `x`. Disgraced Chef Lugoli, for a player whose gong was struck by somebody else (`shared_room_opened` with `scene` Dust_Chef): the gate that only the gong closes falls now, because this player is inside (or may not join). Not there for who hit the gong themselves (their own FSM does it).
* `nyleth_room_dropped` (`NylethRoomSync`): `from` (state of the own `Boss Scene` FSM), `heroX`. Another player broke the floor under Nyleth's sleeping place and this player stood on it: their own intro runs from 'Scream', so they fall into the arena too. `shared_room_opened` with `scene` Shellwood_11b_Memory precedes it.
* `nyleth_room_opened_below` (`NylethRoomSync`): `from`, `heroX`. This player reached the arena through the join offer with the floor still whole in their game: floor and intro camera are off, the roof is on and their room FSM is in 'Boss Down', without any intro for the hero.
* `room_state_received` with `type` `O` (`RoomLooks`): `object` (path), `how` = `on`, `off`, `faded` (fade group), `played` (music or sound snapshot), `solid` (a wall that is left off, so that it shuts nobody out), `kept` (not switched off: it holds a pickup), `missing`. A player who entered while a boss is alive gets what the scene host's room FSMs switched, faded or played since the room was loaded. Nothing is logged for what already matched. In `entity_switch_state_*`, the kind `Alpha` is an enemy's fade group (perch lights of Crawfather's jurors); it is written on entry only.
* `room_state_received` with `type` `broken` (`RoomBroken`): `object` (path), `how` = `broken`, `missing`. For a player who enters a room that somebody else runs: a lamp, pole, jar, vine or grass that is broken for the scene host is shown broken (no sound, pieces or drops). Only what no save remembers and what drops no rosaries or items; at most 96.
* `room_needed_sent` (`RoomNeeds`, scene host): `count`, `objects` (each with a mark before the path: `b` a parent of the living boss, `1` on, `0` off). The parents of the boss, what the room FSMs on those parents can switch (every branch), and the switched on objects the boss's FSMs address. Sent when the list changes and for a player who enters; an entrant gets them as `room_state_received` type `O` too.
* `room_needed_applied` (`RoomNeeds`): `object`, `how` = as in `room_state_received` type `O`, once per change of `how`. A scene client on whom a parent of the boss is off (its own save chose a variant of the room without the fight) switches the listed objects as the scene host has them; who becomes scene host switches on the listed ones that are off.
* `room_volume_sent` (`RoomVolumes`, scene host): `object`, `level`, `playing`, `muted`, `volume`. A listed sound bed of the
  room (Bone Bottom's crowd during the Skull Tyrant's attack) changed how loud it is, or somebody asked how the room is.
* `room_volume_followed` (`RoomVolumes`): `object`, `level`, `was`. A player who is not the scene host set their source to
  the host's volume.
* `room_collapse_closed` (`CentipedeRoom`): `scene`, `x`. A late player at the Bell Eater is between the body walls (past the inner side of the left one) and the collapse behind the arena fell behind them; never before that, so a player outside the walls can leave (`room_state_received` type `bell`, `how=waiting` before). Type `bell` with `how=state`: a body wall segment that was never woken was woken. `room_state_received` type `F` with `how=inactive`: the FSM's object stayed switched off.
* `entity_animation_stop_sent` (scene host) / `entity_animation_stopped` (`Tk2dStopAnimation` replayed on a client copy): `object`, `clip`, `frame`, and on the client `applied` and `current` (the copy's clip; `applied` false: it plays another one and is left alone). The scene host's enemy stopped its animation, so the copy stands at the same frame (Lugoli's background cooks stop working at the gong).
* `silk_hair_follows` (`SilkHairSync`): `target`, `count`, `fields`. Grand Mother Silk's loose hair now follows her copy (or her original, for a new scene host).
* `room_follow_moved` (`FollowSync`): `scene`, `object`, `target`. A room object that follows an enemy was pointed at the copy (scene client) or back at the original (new scene host). Every room.
* `defeat_npc_attached` (`IntroTalkSync`): `scene`, `object`. Scene client in Bay_01: the talk after the fight now moves the visible captain.
* `defeat_npc_jump_finished` (`IntroTalkSync`): `scene`, `object`. The captain's jump hung for 5 s (his body went away) and was ended, so that the player is let go.
* `saviour_room_started` (`SaviourRoomSync`): `from`, `state`. The scene host's Summoned Saviour fights: the room FSM that waits for that, or never had the talk, goes on.

## Fight conductors (`ConductorSync`)

A room FSM that runs a fight and is no synced entity (`Conductors`: the `Dancer Control` of the Cogwork Dancers, started
by walking in, and of the Clover Dancers in `Clover_10`, started by the talk with the Green Prince).

* `conductor_signal_sent` (scene host): `scene`, `receiver` (object name, `registers`, or the conductor), `event` (event,
  `variable=value`, or state name), `kind` (`event`, `variable`, `register`, `state`). Only with others in the room.
* `conductor_signal_applied` (client; scene host for what its own room missed): `scene`, `receiver`, `event`, `how`:
  `sent`, `sent_late` (entry answer), `forced_state` (the room did not know the event, put into its target),
  `waiting_gates` (the doors wait until the player is inside), `ignored_<state>` (past it, or done), `variable`,
  `busy_timeout`, `no_receiver`, `no_receiver_timeout`.
* `conductor_state_replayed` (client): `scene`, `state`, `actions` (sights and sounds replayed). `sequence`: the actions wait for each other as in the game, so the later ones still come after this event.
* `conductor_start_asked` (client): the own hero walked into the start range, or ended the starting talk; only the scene
  host starts the fight. With `again` (also on a new scene host): the fight had not started after 3 s, asked again.
* `conductor_talk_followed`: `npc`, `from` (its state), `talking` (this player's box was closed). The fight started
  without this player's talk: their NPC leaves as in a rematch and their doors close (`waiting_gates` while outside).
* `conductor_resumed` (new scene host): `scene`, `from` (last state of the old host), `state`, `phase`.
* `conductor_dancer_placed` (new scene host): `dancer`, `at`. A dancer that never danced here was told its position.
* `conductor_stunned_dancer_filled` (new scene host of a dancer fight): `dancer`, `state`. The conductor did not know
  which dancer is stunned, so it could not order a death.

## Room devices and room state (`RoomSync`)

Traps and platforms (`trap`, `drop`, `flip`, `land`, `turn`, `fall`, `crumble`) are only shared with the world's
setting `SharedTraps` on, or while a boss fight runs.

### `memory_platform_hit_ignored`

Another player's strike at a platform that is raised by striking it, in a memory, where each player climbs alone.
Field: `platform`. Traps and platforms are never shared in memories outside a fight.

### `flea_freed_here`

A flea's flag turned true while the local player was in its room, so the flea here was freed too. Fields: `scene`,
`object`, `state` (the state it was freed with).

### `flea_credit_held`

The enemy that carried a flea was struck down by someone else, so this game sends the flag (`flag`) a little later and
the history names the player who struck it: the scene host when another player struck, any other player who did not.

### `room_device_sent` / `room_device_applied`

A device the local player set off was reported, or another player's was played. Fields: `scene`, `type` (`plate`
timed pressure plate, `lever`/`oldlever` lever that saves nothing, `trap` trap plate, `drop` flipping platform,
`land`/`turn` turning spike platform, `flip` flipping mine platform, `crumble` crumbling platform, lava
platform, trap plate or trip wire run by an FSM, `bird` a little bird that flew off (which birds sit in a room is rolled alike for everybody in the room), `beast` a
`contact` a trigger was passed that switches enemies or gates of the room on, run by the scene host alone, `liftat`
where the scene host's lift arrived, see `room_lift_follow`, `beast` a
station's Bell Beast was struck (its picture or the own one; `played` where the own beast is up and
reacts), `timed` timed switch, `lift` ride of a lift by its cage or button), `object`
(sent), `how` (applied: `played`, `not_needed`, `riding` not turned round under the local player).

### `room_lift_follow`

A player who is not the scene host took over where its lift arrived. Fields: `scene`, `object`, `stop`, `how`
(`played` rode there, `not_needed` there already, `after_ride` waits for the own ride to end).

### `room_state_sent` / `room_state_received`

The scene host answered a player who entered, or that player applied one entry. Fields: `scene`, `count` (sent);
`type` (`T` ticker, `L` looping movement, `C` conveyor, `F` room object FSM,
`V` curve animation, `R` turning hazard, `P` pendulum side, `A` looping animation, `H` hazard FSM that only waits in a
circle), `object` (path), `how` (`applied`, `waiting` until the hero is away, `state`,
`objects`, `state_unsafe`, `hero_near`).

* `additive_scene_dead_loaders`: `removed`. Entries of rooms that were left while their extra scene loaded; the game would have thrown on
  them at this change of rooms (black screen).

### `additive_scene_followed` / `additive_scene_loaded` / `additive_scene_orphan_unloaded` (`AdditiveSceneSync`)

Extra scenes of a room that depend on a player's own progress. `followed`: `scene`, `loaded`, `loader`, `how`
(`instead_of_nothing` / `instead_of_<scene>` decided while loading, `late` loaded after entering,
`world_differs` not followed because a world value differs, with `field`,
`seen_already` not followed: a first visit that this player has seen, with the value in `field`,
`kept_own` something
else is loaded here and stays). `loaded`: `scene`, `loaded`, `loader`, `own` (what the own test gave, empty for
nothing). `orphan_unloaded`: `loaded` (the room was left while it loaded).

### `followed_test` / `followed_test_again` (`FollowedTests`)

A player who has an extra scene only because of another player passes the same tests of that room. `followed_test`:
`object`, `state`, `test` (action type), `event` (sent). `followed_test_again`: `object`, `state` (entered again after
the scene was loaded late).

### `boss_presence_sent` / `boss_presence_relayed` / `boss_presence_received` / `boss_presence_test` (`BossPresence`)

Whether a boss is there follows the save host's world. `sent` (client that hosts): `mask` (one bit per field of
`BossPresence.Fields`), on connect and on change. `relayed` (server): `recipients`. `received` (guest): `mask`, on join
and on change. `boss_presence_test` (guest): a test of a boss object was answered with the host's value where the own one
differs: `room`, `object`, `field`, `own`, `used`. Once per object and field until the host's values change. No event
means the own values gave the same. These objects also log `followed_test` where an FSM asked.

### `start_signal_local` / `start_signal_applied` (`StartSignalSync`)

A boss set off by a player who is not the scene host. `local`: `scene`, `signal`. `applied` (scene host): `scene`,
`signal`, `how` (`sent`, `not_waiting` its own room no longer waits, `no_receiver`), `state` (of its room FSM).

### Shakra's duel (`ShakraDuelSync`)

`shakra_phase` (scene host): `phase` (`Away`, `Ready`, `Fight`), `defeated`. `shakra_asked` (other player said yes),
`shakra_started` (`by`: `other_player`), `shakra_refused` (scene host: `talk`, `attack` states), `shakra_unanswered`
(`state`), `shakra_joined` (`from`: the talk state the player was in when another's fight began), `shakra_restored`
(new scene host: `state`). The pole is `start_signal_local` / `start_signal_applied` with `signal` `MAPPER CALL`.

### `room_payment` (`PayGuard`)

Two players at one toll or lock of the shared world. Fields: `scene`, `object` (`item:<path>`, `flag:<name>` or the
lock's name), `how` (`closed` an open prompt was closed as cancelled, `cancelled` a lock did not take the item,
`refund_already_open` / `refund_concurrent` the payment is given back 5 s later or when leaving the room).

### Act 3 wake-up and black screen (client)

* `safe_respawn` with `reason` `act3_intro_point`: the respawn point was moved out of the wake-up room.
* `screen_restored`: `what` (`black`|`hud`), `scene`, `fixes`. The safety net faded in or brought the HUD back.

## Failed and lost sessions

`host_failed` (`stage` `port_check`: nothing loaded, the player stays in the menu; `start`: the server threw while the
save was loading; `port`, `message`), `connect_failed` (`reason`, `hosting`), `session_lost` (gameplay without a
connection, return to the menu), `slot_selection_cancelled` (disconnected while choosing a slot). `menu_return` has the
new stages `wait_for_load` and `skipped_at_menu`.

`scene_handler_failed` and `update_handler_failed` (rate limited): one of the mod's scene change or update handlers threw.
The other handlers still ran. Never expected: always report the handler and the error.

## Grand Mother Silk's hands and finger blades (new)

Only the scene host's FSMs run them; the others' copies are placed by the `SilkBlades` entity data (at most 20/s, only
on change).

* `silk_blades_bound` (all): `ssmpId`, `host`, `client` (parts found on the original and on the copy, 8 each).
* `silk_blades_driven` (scene client): `ssmpId`. The first data was applied.
* `silk_blade_state` (scene client): `ssmpId`, `part`, `state`, `x`, `y`, `damage` (the `Damager` is on), `renderer`.
  The scene host's blade entered another state.
* `silk_blades_takeover` (new scene host): `ssmpId`, `part`, `was`, `state`. A blade that was visible to this player is
  brought out of `Dormant`.

### `entity_flock_clips` (new)

Logged by each game when it registers an entity with a random look (FlockFlyer, Brushflit): `object`, `ssmpId`,
`libraries` (appearance libraries found), `clips` (distinct clip names). `libraries` and `clips` must be equal on
all machines; animation IDs are built from those names.

### `root_body_bound` (new)

Logged by each game when it registers the Blueblood Whale (`Head`, type `BlueWhale`): `ssmpId`, `root` (the object
two levels above the head that its FSM moves, expected `Blue Whale Boss`). The scene host sends that object's
position, rotation and scale to the other players.

Father of the Flame (Belltown_08), whose lantern arms and core count hits in FSMs:

* `core_hit`: `core`, `damage`, `hp`. This player hit a black thread core.
* `core_hp_applied`: `core`, `hp`. The damage of other players was taken from this player's core (0 breaks it).
* `pyre_hit_sent`: `arm` (0-3 BL, BR, TL, TR; -1 the core), `damage`, `left`. A player who is not the scene host hit a
  part; told to the scene host.
* `pyre_hit_applied` (scene host): `arm`, `damage`, `taken` (false: the part was not waiting for a hit within 3 s).
* `pyre_arm_followed`: `arm`, `hp`, `was`. An arm was brought to the HP it has at the scene host (0 breaks it); also
  on a new scene host, for the arms the one before had.
* `pyre_remote_hit_ignored`: `part`. The replica of another player's attack reached Father of the Flame and was not counted: that player's hit comes through `pyre_hit_sent`.
* `pyre_core_open`: the core of this player's copy takes hits from now on.

## Camera zones and send limit

* `camera_zone`: `scene`, `object`, `what`, `heroX`. A camera zone whose picture does not show this player, while
  another player is in the room: `waits` (not locked), `lets_go` (the player walked out of its picture), `locks` (the
  player is in the picture now).
* `entity_action_over_limit` (scene host): `ssmpId`, `object`, `state`, `action`. An enemy did one action more than 20
  times in a frame (logged every 5 s at most); after that only the last one is sent. Moves of itself: after 2.
* `defeated_boss_left_to_player` (scene client): `scene`, `object`. The beaten captain of Bay Town stays for the talk
  of this player, whatever the scene host does.
* `pyre_pod_followed` (scene client, Father of the Flame): `pod`, `active`: a hanging pod was switched on or off as the scene host has it.
* `promoted_walk_resumed` (new scene host): `ssmpId`, `object`, `state`, `x`, `scaleX`. An enemy that walks to and fro goes on doing so.
* `save_item_gone`: `key`, `scene`, `value`. A saved object was destroyed in the frame it changed; its last value was read from the scene data.
* `ending_control_held` (follower): `state`, `x`, `y`. The own hero had got control back during the sequence; it was taken again.
* `flock_variant_taken` (scene client): `ssmpId`, `object`, `variant`, `corpse`. A Brushflit's copy had picked another body
  than the scene host's and leaves the host's.
* `entity_heal_flushed` (scene host): `ssmpId`, `from`, `to`. A heal that had not been sent yet was sent before another player's HP update was applied on it.
* `entity_hp_refilled` (scene client): `ssmpId`, `from`, `to`. A beaten enemy went back to its normal HP; not sent as a hit.
* `ending_rise_restored` (leader or follower): `y`, `speed`, `gravity`, `body`. The own hero had lost the speed of the rise.
* `ending_rise_ended` (leader after the longest rise, or follower): `leaderAtTop`, `y`. The rise was ended before the own hero was at the top.
* `ending_state_added` (follower): `state`. A step of the Lost Lace ending that is over at once for the leader was run here too.
* `shakra_leftover` (scene client): `phase`. Their copy of Shakra's talk was still in the duel that is over and was put on.
* `shakra_prompt_off` (every player): `state` (of their copy's talk). The duel runs and the talk prompt on Shakra was still on; it was switched off.
* `cogwork_gates_opened`: `gates`, `quest_completed`. After the Cogwork Dancers, for a player who has the quest of the lectern already: their gates open without it.
* `pyre_pod_anchored` (scene client, Father of the Flame): `pod`. The joint a pod hangs on was taken out of the switched off boss, so the pod hangs as on the scene host.
* `wisp_shot_replayed`: a fireball in the flame wave of Father of the Flame was launched on a client: start position (`x`, `y`), velocity (`vx`, `vy`) and bending force (`cx`, `cy`) of the scene host.
* `wisp_shot_missing`: the launch of such a fireball arrived, but the client has no fireball for it.
* `entity_copy_stopped`: the copy of an enemy still had a speed (`speed`) from a replayed action while the scene host's enemy stands still, and was stopped (at most once per second and enemy).
* `wisp_attack`: a hovering flame ('Wisp Fireball') started its attack (`clip` "Fire") or exploded ("Impact"): `ssmpId`, `x`, `y`, `sceneHost`. Each game logs its own, so the two can be compared.
* `wisp_target` (scene host): a flame picked whom it follows and attacks: `ssmpId`, `remote` (another player than the scene host).
* `wisp_hit_sent` (scene client): `ssmpId`, `kind`: "heavy" (own hit that puts the flame out), "light" (own hit that only shows) or "hero" (the flame damaged this player).
* `wisp_hit_applied` (scene host): such a message arrived: `ssmpId`, `kind`, `taken` (false: the flame was gone or in a state without that event).
* `wisp_returned_to_pool` (new scene host): `ssmpId` of a flame that was out at the takeover, given back to the game's pool.

## Lost Lace ending

The player who takes Lace leads, the others of Abyss_Cocoon follow. Ranks of the cutscene scenes: 1
`Cinematic_Ending_E`, 2 `Cinematic_MrMushroom`, 3 `End_Credits_Scroll`, 4 `End_Game_Completion`.

* `ending_leader_chosen`: `leader`, `own`. This player took her (`own` true, with `alone`) or heard that another did.
  When two take her at once the first name (ordinal) leads.
* `ending_leader_yielded`: `to`. This player took her at the same time as a player with an earlier name and follows.
* `ending_follower_started`: `leader`, `spectator` (dead and held by the boss death mode), `from` (own state of the
  sequence before), `x`, `y` (where the leader took her).
* `ending_follower_skipped`: `leader`, `reason` (`not_ready`: could not follow within 12 s or left the room).
* `ending_follower_ended`: `leader`, `reason`: `leader_left`, `leader_gone`, `leader_silent` (8 s without a message),
  `disconnect`, `error`, `left_scene` (with `scene`; also logged by a leader who leaves early), `leader_died` (logged by
  a leader who dies while still holding her). There is no time limit while the leader is heard.
* `ending_lace_raised`: `from`. This player came into the room after she fell; a player of the room said so, and she
  rises here too (about 15 s until `Take`, none while somebody else has her).
* `ending_held`: `leader`. Another player has her and this one does not follow (came in since): no `Take` prompt here.
* `ending_released`: `leader`, `reason` (`leader_left`, `leader_gone`, `leader_silent`): `Take` is free again.
* `ending_joined`: `player`, `leader`. Another player takes part; the cutscenes wait for them.
* `ending_committed`: `leader`, `spectator`. The needle is thrown: from here the own sequence runs by itself.
* `ending_recorded`: `scene`, `type` (`Act2Regular`, `Act2Cursed`, `Act2SoulSnare`, `Act3Ending`, ...), `object`,
  `fsm`, `state` (where the game recorded it). The own save got an ending; the way back replaces the main menu then.
* `ending_hero_reset`: `blockDamage`, `takeNoDamage`, `tools`, `invincible`. What of the sequence still kept the hero from
  losing health on the way back, before it was switched off.
* `ending_silk_reset`: `before`, `silk`. The silk of Grand Mother Silk's sequence ended (before the save of the way
  back): the value is at most the real maximum again.
* `ending_hud_restored`: `spool`, `hud`. On the way back: the spool was drawn anew (`spool`), the look of the ending was
  taken off the HUD (`hud`). Also written with both `false` if the sequence only still holds the bind orb (Soul Snare).
* `ending_hud_reappeared`: `parts`. The HUD's parts were told to appear again, at once or, if the HUD was not shown,
  when the player is in the game again.
* `ending_way_back_act3`: `from`, `saved`. The ending begins Act 3: the game goes on with its opening cutscene, as
  loading the save would, instead of going back to the entrance.
* `ending_together`: `rank`, `waited` (seconds), `timeout`. The wait for the others before the scene of this rank is
  over (20 s at most, 240 s while one of them is in the Mr Mushroom cutscene).
* `ending_cutscene_started`: `scene`, `players` (how many take part).
* `ending_skip_sent` (leader): `scene`. `ending_skip_applied` (follower): `scene`, the leader's skip.
  `ending_skip_ignored` (follower): `scene`, the own skip does nothing in the cutscene and credits.
* `ending_completion_timeout`: `scene`. Nobody pressed a key on the completion screen for 60 s: the way back starts by
  itself. A leader's press takes the followers along (`ending_skip_applied`), a follower's press only themselves.
* `ending_way_back_started`: `from`. Instead of the main menu.
* `ending_way_back_finished`: `scene`, `x`, `y`, `target`, `wantedScene`, `wantedGate`, `saved`. Back in the game.
  `target` is `outside` (in front of the entrance to the boss room) or `own_respawn` (last resort). `wantedGate` is
  `none` when the leader's recorded spot is used, else `left1` of `Abyss_05`. The save's respawn point stays.
* `ending_way_back_failed`: `scene`, `saved`. The game did not get back within 60 s, it goes to the main menu.
* `ending_entrance`: `recorded`, `scene`, `x`, `y`, `gate`. This player came into `Abyss_Cocoon`. `recorded` is true
  after the dive (`gate` is `door_entry`) from an Abyss scene, then `scene`, `x`, `y` are where they stood before it.
  False after a teleport: the way back then uses `Abyss_05`, gate `left1`.

## Pharloom Bay

* `arena_copy_drops_cleared`: `object`, `ssmpId`. The copy of an enemy of an arena wave that drops nothing had its beads,
  shards and items taken away, like the original has them taken when the wave starts.
* `room_state_received` of type `V` (a looping mover) now says `how` = `applied` (set at once) or `blending` (the hero
  is near: brought in step gradually). While others are in the room these movers are never culled and run in real time.
* `effect_replayed` with kind `death_effects` (scene client): the burst of a boss death (shake, rumble, particles) that
  an FSM action of the scene host makes while the object stays (`SimulateDeath`: Widow, First Sinner, Coral King).
  `skipped_copy_dies`: the copy of this object dies itself and has the effects from that.
* `hero_hidden_sent` (a player whose own Hornet is hidden: grab, boss bind, cutscene): `scene`.
* `avatar_hidden` (the others of the room): `player`, `scene`. `avatar_shown`: `player`, `reason`: `told` (their Hornet
  is shown again), `silent` (nothing heard for 3 s), `avatar_gone`, `room_changed`.
* `cutscene_title_shown_again`: `scene`, `area`. A cutscene scene loads while the player counts as being in its area
  already; that is forgotten, so the area's name comes and the cutscene script, which waits for it, goes on.
* `together_bind_started` (player who binds Widow or the First Sinner): `scene`, `state`. `together_held` (another
  player who is in the room then): `scene`. `together_bind_leaving` (binder): `scene`, `memory`.
  `together_followed` (the others): `scene`, `memory`; they load the memory too. `together_not_followed`: they left
  the room first or could not be moved in time. `together_bound_along`: they had their own bind prompt open and bind
  too instead: `scene`, `memory`. `together_memory_end` (in the memory): `scene`; another player used
  the thing that ends it, so it starts for this player too.
* `bind_bench_held` / `bind_bench_released` (player who does not bind Widow): the benches of Belltown_Shrine cannot be
  used until the binder is done. `binder`; `reason`: `binder_back`, `binder_gone` (disconnected), `binder_away`,
  `left_room`, `timeout`, `disconnect`.
* `bind_gates_opened` (player who does not bind Widow): the battle gates and camera lock were opened after the binder
  left. `gates` (number of gates told to open), `defeated` (false: Widow does not count as defeated for this player, so
  the room is not loaded again).
* `bind_room_reload` (same player, after it): the room is loaded again, as the memory does for the binder
  (`teleport_started` and `teleport` follow). `watched` (saw the death; false: entered during the bind), `binderGone`.
* `bind_boss_put_away` (new scene host): `ssmpId`. The binder left for the memory, the body of Widow is not shown
  again by the player who takes the room over.
* `ability_screen`: `state` (`shown`, `closed`, `no_prefab`), `ability`, `reason` of a close (`button`, `timeout` after
  60 s, `dead`, `scene_change`, `destroyed`, `reset`). The Needolin screen of a player who got it as a shared reward.
* `random_part_sent` (scene host) / `random_part_shown` (scene client): `part`, `index`. A timer of the room switched one
  of its parts on by chance (`cannonballs` in Bay_01): the same part comes on for everybody.
* `room_roll`: `key` (scene, path, chooser, state), `options`, `mask` (which are on; 0/1 for a yes or no), `shared`, `first` (name of the first option, not for a yes or no).
  A room chose a layout by chance. `shared` false: only decoration, every game keeps its own.
* `room_roll_sent` (scene host) / `room_roll_applied` (scene client): `key`, `mask`.
* `room_roll_unshared`: `scene`, `path`, `fsm`, `actions`. An FSM of the room rolls something else by chance at its start,
  which is not shared (logged once per room, about a second after entering).
* `room_darkness_sent` (scene host): `scene`, `level`. A player entered a room whose darkness an FSM had changed (a fight).
* `room_darkness_followed` (entrant): `level`. Set again once the entry is over, since the own scene sets its level then.
* `room_uncovered`: `scene`, `part`, `alpha`. A covering that the opened room no longer has was faded out for a player who entered later (Lost Lace: `intro_darkness`).
* `act3_elsewhere`: `scene`. `blackThreadWorld` turned true live for a player outside the ending.
  `act3_message`: `text`, the line in chat 3 s later (with `history_recorded` of kind `World`, once per character).
* `ending_way_back_repeated`: `from`. The completion screen asked for the menu a second time while the way back already runs; nothing happens.
* Grand Mother Silk (`Cradle_03`, `Boss Scene/Death Sequence`) is shared with the same events. Every game runs the
  sequence by itself; whoever presses bind or needolin first leads (cursed: the first name), the others follow.
  * `ending_leader_chosen`, `ending_leader_yielded`, `ending_joined`, `ending_recorded`, `ending_together`, the skips
    and the way back: as above.
  * `ending_follower_started`: `leader`, `spectator`, `from`. `ending_follower_ended`: `leader`, `reason`
    (`leader_left`, `leader_gone`, `leader_silent`, `leader_died`, `error`, `disconnect`, `left_scene`).
  * `ending_leader_released`: `leader`, `reason`: `let_go` (needolin released before any bind), `leader_died` or
    `error`. Without a leader everybody is back at the prompt with the binds that were done.
  * `ending_room_exit`: `gate`, `scene`, `entry`. The gate of the room by which a player comes back out if no
    participant walked in; `ending_way_back_finished` then has `wantedScene`/`wantedGate` of it.
  * `ending_sequence_raised`: `from`. This player came in after the boss died; the sequence was started here.
* `room_state_received` of type `M`: an object that a seeded random flip mirrors (the vine parents of Blueblood Whale)
  was faced as the scene host has it, for a player who entered.
* `room_entrant_let_go`: `scene`. A player who entered a running fight got control and HUD back; the way in had left that to the intro (Lost Lace).
* `homing_shot_target` (each game, rate limited): a shot that steers at the hero (the Blueblood Whale's swarm, or any
  spawned object whose FSM steers at the hero) was bound to the player it steers at. `object`, `player` (`local` or id).
  The two games must name the same player for the same shot.
* `entity_attack_object_replayed` with `action` = `AnimatorPlay`: a clip of an object's animator that the scene host's
  enemy started was started on this client (the water of Blueblood Whale's emerge).

## Bad connections

- `net_stale_dropped` (client and server): a value arrived after a newer one of the same kind was applied and was left
  out. Fields: `field` (for example `PlayerPosition`, `Save`, `EntityActive`), `behind` (packets), `count` (dropped since
  the last such event of this connection). At most one per connection every 5 s.
- `net_early_applied` (client and server): a packet with reliable data that arrived before the connection was accepted
  (client: before its packet handlers were registered) is handled now. Fields: `side`, `left`.
- `net_early_entity_applied` (client): reliable entity data that arrived before the scene host was known is applied
  after the scene snapshot. Field: `ssmpId`.
- `net_late_original` (client and server): a packet arrived after its own resend; its reliable data is left to the
  resends.
- `save_update_relayed` with `outcome: "rejected_lower"` (server): a world PlayerData value from a player who is not
  hosting would have taken back stored progress (a flag back to false, a counter going down).
- `scene_host_transfer` with `reason: "leave_scene"` can come when the player enters the next room, before its leave
  message arrived.
- `net_stale_snapshot` (client): a scene snapshot for another room than the current one arrived late and was
  ignored. Field: `scene`.

## Heart endings of the memory fights

* `heart_ending_started`: `scene`, `object`, `template`, `heard`, `runs`, `states`. A boss here runs the shared heart
  ending. `heard` false: by itself (the scene host), true: played with the own copy after the message. `runs` false: the
  template was not there to run.
* `heart_ending_heard`: `scene`, `object`. Another player's boss started the ending (also told to a late entrant).
* `heart_ending_skipped`: `object`, `reason` (`not_found`, `not_an_enemy`, `runs_itself`).
* `heart_ending_failed`: `object`, `state`. The own copy was set into the state and no template started.
* `heart_ending_exit`: `scene`, `object`, `state`, `waited`, `heard`. The safety net: a player with control stood in a
  memory with a dead boss and no ending running (10 s after a heard ending that did not start, else 30 s), so the room's
  own way out was taken. The flags of the room's heart ending (defeated, heart appeared) are set first.
* `shared_roll_target_found`: `path`, `scene`. A client found the room object a replayed send goes to, which its copy
  did not hold (also in an extra scene loaded on top of the room: the floors of the Savage Beastfly arena).
  `shared_roll_no_target` for them means the send was lost.
* `followed_quest_test`: `object`, `state`, `test`, `quest`, `event`. A quest question of a room that the player only has
  an extra scene of because of another player was answered as for who has the quest, in a state that switches objects.
* `followed_quest_activator`: `object`. The same for an activator that switches ground.
* `promoted_range_check_restarted` (new scene host): `object`, `ssmpId`, `fsm`, `from`, `start`, `to`, `states` (all
  states with their transitions). A range check of a boss was started over at the takeover.
* `entity_hp_raised` (scene host, max 2 per second): `object`, `ssmpId`, `from`, `to`, `states` (FSM:state). A boss's HP
  went up.
* `black_thread_sent` (scene host) / `black_thread_received` (scene client): `ssmpId`, `object`, `what` (`threaded`,
  `turned`, `wind_up`, `attack`, `attack_end`, `attack_cancelled`, `not_threaded`), `attack` (place in the enemy's attack
  list, 255 none), `sequence` (one more per attack), `target` (`host` = the scene host, else a player id), `seed`. Only
  for enemies that are black threaded (act 3); one event per change.
* `black_thread_taken_over` (new scene host): `ssmpId`, `object`, `threaded`, `visible`, `attack`. The previous host's
  black thread was put on the original; a running attack is cut.
* `black_thread_skipped` (scene client): `ssmpId`, `reason` (`no_attack_object`: the copy has no such attack, e.g. this
  game is not in act 3).
* While an ending is known, the scene host repeats it every 2 s (no event), so a player who enters later gets it.
  `heart_ending_exit` also comes for a player whose own defeat flag is set and whose memory has the dead boss of that
  ending.
* `room_state_asked`: `scene`, `after`. An entrant asked the scene host how the room is. `room_state_request`: `scene`,
  `sceneHost`. The question arrived (answered with `room_state_sent` by the scene host).
* `heart_ending_on_corpse`: `object`, `late`. The heard ending is on a corpse. It runs by itself here, or after 3 s of
  being kept off it is played (`heart_ending_started` with `heard` true follows). `heart_ending_exit` for such a room
  comes 60 s after the others left (a late entrant gets the corpse that was stored under its boss, played like a kept off one; without any, 5 s, 10 s after a corpse that did not start).

## Boss that stops after a host change (branch fix/s31-bossfreeze)

* `promoted_state_restarted` (new scene host): `object`, `ssmpId`, `fsm`, `state`, `reason`.
  `still`: a state in the middle of a move, without movement or running timer for 8 s (12 s with a landing or animation
  wait), was entered again (`secondsInState`). `hero_dead_flag_cleared`: a "Hornet Dead" flag taken over from the
  previous host was cleared while a player lives (`flag`).
* `promoted_watch_beaten` (new scene host, once): `object`, `ssmpId`, `target`. A boss body that passes its damage on to
  a beaten one is beaten: it is not restarted or pushed on any more.
* `promoted_state_stuck_left` (new scene host): `object`, `ssmpId`, `fsm`, `state`, `reason`, `via`, `to`, `position`,
  `sincePromotion`. `reason` `still`: still no movement 6 s after the restart (at once if the state spawns things and is
  not restarted); `via` is `event <name>` (the state's own exit) or `resting_state` (then `promoted_fsm_resume` follows).
  `reason` `hero_dead_state`: a "player is dead" state was left while a player lives (`via` `set_state`).
* `hero_death_ignored` has a new form with `flag`: the register event "HERO DEATH" did not set that flag on a boss FSM
  because another player fights on. The old form also covers events the register itself sends now.

## Setup fields, unhandled special deaths, gates on return (branch fix/s31-specialdeath)

* `setup_fields_sent` (scene host, on change and once after becoming host) / `setup_fields_applied` (scene client) /
  `setup_fields_taken_over` (new scene host): `ssmpId`, `object`, `values` (`specialDeath`, `deathReset`, `bits`: 0 special
  death, 1 death reset, 2 damage override, 3 no invincible effect, 4 recoil freeze, 5-8 recoil blocked up/down/left/right,
  9 no corpse, 10 nail bounce switch; `drops` geo small/medium/large/large smooth/shards; `recoilSpeed`).
* `boss_zero_hp_offered` (scene host): `ssmpId`, `object`, `hp`. A boss at zero HP whose FSM never took `ZERO HP` is in a
  state that reacts to it now; `Die` is called again.
* `boss_special_death_forced` (scene host): `ssmpId`, `object`, `hp`, `seconds` (at zero HP while killable), `cycling`,
  `states` (FSM:state), `reason`: `no_handler` (no FSM reacts to `ZERO HP`, 5 s), `waits_in_death_state` (the same, but
  an FSM sits in a state that sounds like dying, "Death Checker: Ready To Die", 25 s), `never_taken` (one reacts but
  never was in such a state, 25 s), `taken_not_ending` (the taker never moved on, or the main FSM goes on attacking,
  25 s). Each new state that sounds like dying starts the time over while the boss does not go round its attacks. Also
  for enemies with a "Death Checker" FSM; while that one has not decided (`Init`, `Idle`, `Count HP`: the two Conchflies
  share their HP) nothing is counted.
* `arena_gate_inactive` (scene client, once per gate): `scene`, `key`, `closed`, `inactive`. The host's state of a gate
  cannot be applied because the gate is off here; `inactive` is the topmost object that is off, null if all are on and
  only the FSM is disabled.
* `arena_gate_waiting` (scene client): `scene`, `key`, `fsmState`. A gate is to close but a player stands where it may not.
* `arena_gate_reapplied` (scene client): `scene`, `key`, `fromState`, `fsmState`. A gate that was told to close was still
  open 3 s later and got `BG QUICK CLOSE`.
* `arena_gate_kept` (new scene host): `scene`, `key`, `reason` (`arena_running`, `fight`). A gate the previous host
  reported shut, which this player's room never closed, stays shut for all while the fight goes on.
* `arena_gate_released` (changed, has `reason`): `boss_dead` / `arena_completed` (6 s after, if the game did not open it),
  `own_event` (the gate's normal open event came), `no_living_boss` (10 s without a living awake boss or running arena),
  `nobody_fights` (10 s without a living player in the area between the gates), `no_gate` (not found in this room).
* `setup_fields_applied`: the scene client's copy now only gets recoil, nail bounce and effect origin; the rest is put on
  the hidden original only.

## Hits and decisions that must reach the scene host (branch fix/s31-specialdeath2)

* `entity_hit_forwarded` (scene client, 5 per second): `ssmpId`, `object`, `passedOn`. A hit of this player that left the
  copy's HP as it was (at the floor, or passed on to another object) is sent on its own.
* `entity_hit_applied` (scene host, 5 per second): `ssmpId`, `object`, `passedOn`, `hp`, `targetHp`. `HIT`,
  `TOOK DAMAGE`, the passed on damage and, at zero HP, `ZERO HP` as for an own hit.
* `boss_decision_delivered` (scene host): `ssmpId`, `object`, `target`, `fsm`, `from`, `state`, `event`. 2 s after
  "Death Checker" told the room's object and it was not listening, its FSM was put into the listening state ahead and
  told again.
* `entity_random_applied` (scene client): `action`, `object`, `state`, `value`. A replayed random choice took the
  scene host's result: a pick from an array or list (`ArrayGetRandom`, `ArrayListGetRandom`), a rotation or offset
  (`SetRandomRotation`, `TranslateRandom`) or flung debris (`FlingObjects`, `FlingObjectsV2`).
* `entity_children_animated` (scene client): `object`, `clip`, `children`. A replayed `Tk2dPlayAnimationChildren`
  played a clip on every child of an object (Voltvyrm's ceiling tendrils).
* `entity_copy_kept_at_root` (scene client): `object`, `parent`. A replayed `SetParent` would have put an enemy's copy
  under a parent; it stays without one, so that the synced world positions place it.

## The other player's looks (branch fix/s31-looks)

* `map_icons_shown` (client): `players`, the other players' icons switched on with the opened map (world or quick map).
  After a player joins, the others report their icon and position again.
* `map_state_sent` (server): `player` joins and is told about the map icon of `of`.
* `map_icon_state` (client): `player` (id), `hasIcon`, `hasPosition` (true in what a joining player is told). Another
  player's map icon state arrived.
* `name_tags` (client): `hidden`. The own screen began or ended a cutscene, the shared ending or a scene with hidden HUD
  and held hero; name tags are not drawn during it.
* `remote_death_burst` (client): `player`, `parts` (child of the game's death prefab `@` delay in seconds, shown at the
  dead player; empty if none was found).
* `remote_tool_fsm` (client): `tool`, `spawns`. The Silk Snare copy is no longer set down here, see `remote_snare`.
## Takeover, part 2: stragglers, captures, stuck invulnerability

* `promoted_enemy_returned` (new scene host): `ssmpId`, `object`, `from`, `to`. An arena enemy hung motionless for
  10 s beyond the fight's doors (or behind terrain), far from every player, and was put back.
* `promoted_capture_rewound` (new scene host): `ssmpId`, `object`, `from`, `to`, `now`. A capture that was under way
  for the leaving host (Slab jailers) was ended and the jailer put back into the fight.
* `tools_state_restored`: `scene`, `state` (always `Cutscene`), `setBy` (object/FSM:state or `code`), `setScene`.
  A player had full control for 5 s while hits took no health and tools were off; they are active again. It points at
  a sequence that was left mid-way.
* `tools_state_left`: same data, `state` `Disabled` (no tools, health is lost as usual): only logged, never changed.
* `hero_invulnerability_removed` (any client): `scene`, `playerDataFlag`, `damageMode`, `flag`, `sources`,
  `invincibilitySources`. The player had control but could not be hurt for 20 s.
* `hero_invulnerability_source_gone` (any client): `scene`. An invulnerability source was destroyed without being
  taken back.
* `pinstress_duel_ended` (every player who saw it): her fall was seen in Peak_07. `pinstress_talk_opened`: `object`
  (copy or original), `from` (the state her talk script was stuck in).
* `final_parry_prompt` (not the scene host): Phantom waits for the parry, this player is asked too.
  `final_parry_pressed`: this player pressed it. `final_parry_remote` (scene host): another player's press was given to
  the boss; `state`.

## Bosses with a death decider (Conchflies)

Such a boss is never killed by force (no `boss_special_death_forced`).

* `boss_decider_pushed` (scene host): `ssmpId`, `object`, `hp`, `fsm`, `state`. 5 s of killable time in one state at
  zero HP without a hit: the decider was sent `TOOK DAMAGE`.
* `boss_decision_delivered` (scene host): the room had not heard the report: its FSM was put into the listening state
  and the decider entered its reporting state again.
* `boss_decider_stuck` (scene host): `ssmpId`, `object`, `hp`, `fsm`, `state`. Still not dead after 60 s; nothing more
  is done.

## Fall protection after a takeover (rolling and jumping enemies)

* `promoted_part_placed`: `ssmpId`, `object`, `part`, `attached`, `from`, `to`. A new scene host put something the enemy leaves behind in the room when it starts (home, alert range) back where the room had it; `attached`: it still hung on the enemy.
* `promoted_boss_rescued` now also covers an enemy that fell through a floor above y 0 or went far out of reach; the
  place it goes back to is the last one it stood on. From the third rescue on the body is only held for 1.5 s.
* `promoted_boss_floor_rescued` also: a solid body that took over with its middle inside the floor was stood on top.
* `shared_roll_spawn` (both sides, at most 2 per second): `object`, `seed`. A spawned projectile whose FSM rolls on
  its way (Nyleth's pollen shots) got the same seed in every game; its rolls then log `shared_roll`.
* `shared_roll_started`/`shared_roll_received` with `event: activate`: the boss switched on an object that rolls on its
  own instead of sending it an event (the heavy vomit of the Summoned Saviour); both sides must show the same `seed`.
* `delayed_message_replayed`: `object`, `function`. A client got a message that the scene host's boss sends after a
  delay (the fade out of Lost Lace's whip light), at the time the host sent it.

## A capture's raised HP

* `promoted_capture_rewound` also carries `hpFrom`, `hp` and `hpSource`: `action` (the amount of the FSM's own `AddHP`
  taken off), `seen` (the value before the raise), `full` or `none` (not raised). With them `hpSeen`, `initHp` (after
  the repair) and `wasInvincible` (before it was taken off).
* `enemy_sing_forced` (scene client): `object`, `state`. A replayed sing that the black thread forced on the scene
  host: no threads, lyrics or shake, as in the host's game. `effect_replayed` with `skipped_not_visible` now says in
  `detail` where the object stands from the camera (`dx`, `dy`) and whether its renderer is enabled.

## Attacks of other players stay away from the own hero (branch fix/s32-players)

* `remote_attack_local_ref` (client): `removed`, once per name. Something a copied attack of another player would have
  done to the own hero (an FSM of the Seafarer hook, a hit event) and that was taken off it.

## Arena areas that are not used

- `arena_found` (client) also has `trigger` (its corners), `triggerOn` and `cameras`.
- `arena_trapdoor_floor` (client, `key`, `y`): the battle is fought on top of a trapdoor (Greymoor_20c); the shaft
  below it counts as outside and the arena camera areas are cut off at its height.
- `arena_area_ignored` (client): `scene`, `key`, `reason`. `off`: the trigger is switched off and lies away from the
  doors, cameras and enemies. `boss_elsewhere`: a running fight without doors whose living bosses are all away from
  the area. Without any other measure the area is unknown, so nobody counts as outside.

## Rooms with one door

- `arena_gate_side` (client): `scene`, `boss`, `x`, `y`, `door` (its corners). The doors of the fight stand at one
  spot; the side of the door on which this boss is counts as inside. Behind a door in a side wall a player is a
  member only up to 60 units from it and not more than 5 below its lower edge, unless they have fought (started it, hit
  the boss, were hit or joined).

## Join offer and connection (session 32)

- `boss_join_offer` can be shown near the boss after a respawn in the room behind the doors of a known arena. A fight
  without doors or known bounds offers only to who is away from it (`close` otherwise). The server refuses only a player who lies dead.
- `net_client_restarted` (server): a connected Steam client started its handshake again; the old connection is ended.
  Field: `id`.
- `connect_unanswered` (client): no answer to the connection attempt after 20 s; it fails as timed out.
- `shared_room_held` has a field `wait`: seconds the room waits for the others' answer (longer on a slow connection).

* `wish_credited` (any player): an accepted wish was ended because its boss is beaten and the game's own script only ran for another player: `quest`, `scene`.
* `unheld_wish_passed` (any player): the script of a room or a body came to the end of a wish this player never accepted and would have waited for its banner; the wish is left alone and the script goes on: `quest`, `object`, `state`.
* `final_parry_prompt_hidden` (any player whose reminder was asked for by the scene host): `reason`: `pressed`, `over` (parried by anyone, failed, or a new scene host), `timeout`, `cannot_parry` (dead or spectating), `left` (room or session left).
* `cores_credited` (any player): the own journal had fewer black thread cores than the world has broken (without
  their own room), and got the rest, without popup: `added`, `count` (in the journal now), `scene`.
* `wish_item_credited` (any player): an accepted wish was given an item of a dead boss that this player can no longer take: `quest`, `item` (how many are held now), `scene`.

## Thrown tools and the Silk Snare on the other screen

* `remote_tool_throw` (watcher): `tool`, `right`, `wall`, `x`, `y`. Direction and spawn point of a thrown tool copy.
* `snare_placed` (thrower): `name`, `x`, `y`. The own Silk Snare stands; sent to the others.
* `remote_snare` (watcher): `name`, `x`, `y`, `placed`. The copy set down at that place.

## Sound sources of a boss

* `entity_audio_resumed` (scene client): `ssmpId`, `object`, `source`, `oneShot`. A loop that the scene host has running did
  not run on the copy (stopped by a replayed voice line) and was started again; `oneShot` = the source still played a
  one-shot.
* `entity_audio_sent` (scene host): `ssmpId`, `object`, `changed` (`path:[off] [playing] [loop] v= p=` per source; the
  path is empty for the boss object itself). Sent when a source changed, at most once in
  1.5 s per enemy (of ordinary enemies only the looping sources; a loop that stopped or started is told at once; a short gap in a loop is no stop); a fading volume or pitch once it has arrived, and only if it moved by 0.1 or to or from silence.
* `sound_spawn_point_gone` (scene client): `object`, `fsm`, `state`. A sound without a place from the scene host is played at an object that the copy
  does not have (an entity of its own); it comes from the copy itself.
* `entity_audio_applied` (scene client): the same with `onEntry`. Only loops are started or stopped, never one-shots.
* `entity_audio_taken_over` (new scene host): `changed`: what had to be set on the original.
* `daze_shown` (scene client): `ssmpId`, `object`, `effect`. A player who came in while the boss is stunned gets the stars
  and the ringing.

## A player who cannot be hurt (#82)

* `hero_parry_state_cleared`: the parry flags stayed on with full control for 3 s and were taken back; fields `scene`,
  `parrying`, `parryAttack`.
* `hero_hits_ignored`: enemy hits reached the hero for 5 s without costing health; once per spell, with every value the
  game drops a hit for (`parryAttack`, `damageMode`, `tools`, `takeNoDamage`, `blockDamage`, `sources`, ...).
* `hero_box_off`: the hit box stayed switched off with full control; only said.

## The place of the Bell Beast (#310)

* `beast_place_waits`: another player moved the beast while the own player rides or teleports; fields `travelling`,
  `teleporting`. Applied when the ride is over (`save_update_received` of `FastTravelNPCLocation`).

## The Bell Beast on the other screen

* `beast_shown` (owner): `clip`, empty when the own beast is hidden. Sent to the others.
* `remote_beast` (watcher): `clip`, `x`, `y` when the picture takes a new clip; empty `clip` when it is removed.
* `remote_beast_missing` (watcher): the room of the own game has no beast to take the sprites from.
## Silk Heart in the room of the boss

* `silk_heart_offered`: `scene`. Scene host: its heart is there, said every 2 s (logged once per visit).
* `silk_heart_shown`: `scene`, `object`, `active`. Another player: the own heart was switched on. `active` false: its
  parent is off.
* `silk_heart_taken`: `scene`. This player touched the heart; it is not switched on for them again.

## Black thread on what a copy spawns (branch fix/s38-effects)

* `black_thread_spawn` (scene client, rate limited): a replayed spawn of a black threaded enemy got the black effect
  and void damage, as on the scene host. Fields: `object`, `owner`.
* `effect_replayed` also for `RandomlyFlipScale` (kind `effect`): the side the scene host rolled for a child of an
  enemy, like the blades of the Clover Dancers' spin.

## Map icons on the overview of all areas

* `map_overview_icons_shown` (client): `players`, icons of other players put on the overview.
## Enemies that go back into a folder of the room (The Unravelled, branch fix/s39-unravelled)

* `folder_child_left` (scene client): the scene host's entity was taken out of the folder of its original. `folder`,
  `object` (the copy).
* `folder_count_corrected` (scene client): an own room script counted the children of that folder and those that are
  away were left out. `folder`, `counted` (with the originals), `result` (as on the scene host).
* `client_corpse_left_out` (client): the death packet said that the scene host's special death left no corpse, so the
  copy left none either. `object`, `ssmpId`.

## Change of scene host in the husk phases (The Unravelled, branch fix/s40-unravelled)

* `folder_child_taken_over` (new scene host): the original of an enemy that leaves a folder and comes back to it got
  the folder, and was taken out of it if the enemy is out. `object`, `folder`, `state`, `home`, `filled` (variables
  that were empty).
* `boss_script_resumed` (new scene host): the own room script was taken to where the previous scene host's was, or
  entered again to repeat its order. `scene`, `own`, `host` (null: never heard), `to`. The Conchflies' `Boss Scene`
  logs a second one for its `Boss AI`, which orders the attacks (`to` = `Wait For Ready`).
* `husk_revived` (branch fix/s43-unravelled): a husk was noted as killed although it has health left (the note of an
  earlier death, read from a save); it is alive again. `object`, `hp`. Husk deaths are no longer synced or stored.
* `husk_sent_home` (scene host): a husk that was neither out and hittable nor home was put back into its folder.
  `object`, `script`.
* `husks_stuck` (scene host): the last resort of the room. The fight's script waited 12 s with a husk away and none to
  hit. `state`, `sentHome`, `home` (husks in the folder after). Always look into it. The husk gauntlet beside the fight
  is left alone.
## The own screen of a player stays his (branch fix/s40-ownscreen)

* `remote_templates_dropped` (watcher): `dropped`, `kept`. Copies of spawned objects whose original left with its scene were destroyed.
* `remote_own_screen_removed` (watcher, once per kind and object): something of another player's effect that would have
  acted on the own screen, controller, audio mix or hero and was left out. Fields: `what` (a component, an FSM action, a
  shake event or `sprite <name>` for a sprite that covers the screen), `object`.
* `boss_headpiece_hidden` (The Unravelled, branch fix/s41-unravelled-late): the own room script had not pulled the
  headpiece away although the fight is past that, or won; it was switched off. `scene`, `own`, `host` (null on the
  scene host or when never heard).

## What the copies of tools spawn (branch fix/s41-toolspawns)

* No new events. Everything a spawn or fling action of another player's tool takes from the pool is a copy named
  `REMOTE <original>`; `remote_own_screen_removed` lists what was taken off it. The cached tool prefabs have the
  recycler of their original again, so no `REMOTE ...(Clone)` stays active after its own time.
- `shared_room_opened` / `shared_room_gate` / `shared_room_won` with `scene=Bay_Cave_10` (Blue Angel): another player
  hooked her and this game turns the cave into the arena (`seconds` below 4: with the cliff break, else finished); the way
  out closed behind a player who was outside; the corpse's signal was missing and the room ended the fight itself.

## Tool poses and the flier of others

| Event | Fields | When |
| --- | --- | --- |
| `tool_pose` | `clip`, `side` = `sent` | A tool plays a pose on a child of the own hero (rate limited). |
| `remote_tool_pose` | `clip` | The pose was shown on another player's figure. |
| `remote_flier` | `action` = `attached`/`removed`, `reason` = `death`/`left`/`owner_gone`/`scene` | Another player's Cogfly was bound to that player or taken away. |

## Speed of tool copies

* `remote_tool_fsm` also has `moved`: copies that were given the speed the tool FSM sets after spawning them.
* `enemy_target_out_of_reach` (scene host, at most one per 10 s): a teleport state that retries reads its target outside
  its own range and takes the nearest end of it instead. `object`, `state`, `from`, `to` (x). Blue Angel: kill the only
  fighter while the other player stands at x 70; the boss must go on attacking and, 5 s later, the server logs
  `boss_reset` (`kind` forced) and the other player `boss_reset_reload`.

## The History page of the inventory

A sixth pane, "History", after the Map. Server events come from the server, the others from the player's own game.
Files are in SSMP's config folder under `history/` (never among the game's save files).

| Event | Fields | When |
| --- | --- | --- |
| `history_server_loaded` | `entries`, `dropped` | The host read the file of its save slot; `dropped` are entries from later than the save. |
| `history_server_recorded` | `kind`, `subject`, `players` | The server noted a shared entry (boss, station, join, leave). |
| `history_list_sent` | `player`, `entries` | The list went to a player that joined. |
| `history_loaded` | `entries`, `dropped`, `path` | The player's own entries of the save slot were read. |
| `history_recorded` | `kind`, `subject` | The player got something that is noted. |
| `history_bulk_skipped` | `count` | More than 6 new things at once: taken for a restored save, not noted. |
| `history_pane_attached` | `panes` | The pane was added to the inventory (6). |
| `history_pane_opened` | `lines` | The pane was opened; headings count as lines. |
| `history_pane_leave` | `direction` (-1 left, 1 right), `state` | Left or right was pressed on the History page; the inventory changes pane if `state` is Opened. |
| `history_pane_failed` | `error` or `stage`, `message` | The page failed and is switched off; the inventory goes on without it. |
| `history_inv_pane_clamped` | `from`, `to` | The inventory noted pane 5 as the open one; the save keeps a pane of the game. |
| `history_file_damaged` / `history_file_write_failed` | `path`, `error` | A history file could not be read (starts empty) or written. |
| `history_file_retired` | `path` | The slot was cleared or got a new game; the file was renamed to `.old`. |

* Blue Angel (#140, #146): on a scene client `boss_death_follow_applied` has `ownHolders` 1 and the bubble floats down to
  y 10.5 for both. With no hit dealt, `boss_fight_running` (`source` walls) is logged once her fight is on with somebody
  in the cave. `boss_defeat_announced` for `defeatedBlueAngel` has `record` `Blueblood Angel`.

## News in the chat

| Event | Fields | When |
| --- | --- | --- |
| `news_reported` | `kind`, `subject` | The player's game told the server of a gain of its own (`Wish`: its own turn-in of a personal or mixed wish). |
| `news_sent` | `kind`, `subject`, `players` | The server sent a line to everybody in the game (bosses go by `boss_message`). |
| `news_shared_reward` | `subject` | A reported gain is a shared boss reward; the boss message says it, no line. |
| `news_rate_limited` | `player`, `subject` | More than 5 reports of one player in a minute. |
| `boss_defeat_act_setup` | `from`, `flag` | A defeat flag that the game's Act 3 setup set (world in Act 3, sender not in that boss's room): no boss line, not in the history. |
| `news_granted` | `kind`, `subject` | A gain that the mod gave the player (a boss reward): not reported. |
| `news_off` | `kind`, `subject` | A line the server's "Notifications" settings leave out (bosses: `boss_defeat_announced` with `said` false). |
| `news_shown` | `text`, `icons` | A line appeared in the chat (boss lines too). |
| `news_setting_set` | `on` | "News in the chat" was changed. |

## One use of a tool, one copy (branch fix/s48-rod)

* `tool_use_counted` (client, thrower): `tool`. The tool FSM took the ammo of a use that was already sent at the
  button press (the Silk Snare counts first, then the press is the second report); nothing is sent again. Lightning Rod, Rosary Cannon (first shot), Delver's Drill, Silk Snare. The
  watcher logs one `remote_tool_fsm` per use; a further shot (Quickswing rod, more cannon shots) has one each.

## Effects of a frozen corpse

* `boss_corpse_effects` (scene client): `corpse`, `state`, `actions`. A corpse with a talk or a pickup keeps its FSMs
  off; the blasts, smoke, sounds and shake of the states the host's corpse went through were run on it.
* Blue Angel's grab: `blue_angel_grab_skipped` (`object`, `event`) for a player outside the cave, whose lens and cutscene
  do not react. `blue_angel_grab_ended_for_boss` (`state`, scene host): the boss waited for a catch that this player is
  not in (the previous host's). Test: host fights, client on the far ledge (x 70) through several lens grabs: only the
  host is caught. Then the client fights too: each is caught by their own lens only. Kill or quit the caught scene host:
  the boss comes back for the other.

## Shared rolls (`SaveDataMapping.SharedRolls`)

* `world_rolls_restored` (guest): `count`. The own game rolled who is where (`TimePasses`); the hosting player's values were put back.
* `save_update_relayed` with `outcome: "rejected_roll"` (server): a roll from a player who is not hosting.

## Rides, and hits (branch fix/s55-rides)

* `ride_hidden`: `hidden`, `side` = `sent` (the traveller, with `scene` when hidden) or `shown_to_me` (the watcher).
  In a Bellway, Ventrica or submarine room, or while `travelling`, the own hero is not drawn and has no control: the
  others hide its figure and name until it is drawn again, or 2 s without a report.
* `hero_hurt_sent` (client): `lost` (masks incl. lifeblood gone when the game reported the hit; 0 if none, or if they go after it), `health`, `hazard`. One per
  `remote_hero_hurt` on each watcher.


## The Linecaster of others

* `tool_lure` (thrower): what is out changed. `pieces` is a bit set: 1 lure, 2 reelbug, 4 taut thread, 8 silk at the
  hand, 16 loose thread; 0 all taken away.
* `remote_tool_lure` (watcher): a picture of another player's Linecaster appeared or was removed. `shown`.

## Lookups filled at a takeover

* `entity_variable_filled` (new scene host): an empty object variable of an entity's FSM was given its value, either
  from the copy or by doing the lookup of the FSM's first states again (parent, grandparent, child). `ssmpId`, `object`,
  `fsm`, `variable`, `value`. For the Fourth Chorus: `SG_head`, `Phase Control`, `Waist` and `Golem`.
* `remote_tool_throw` and `remote_tool_fsm` carry `poison`: the thrower's Poison Pouch, which the copy is drawn with.
* `tool_pose` / `remote_tool_pose` also name the Silkshot and Delver's Drill bursts (`Screw ...`, `WebShot ... S`).
* `own_fliers_left` (client): `count` of own Cogflies after one ended; the others then log `remote_flier` `removed` with reason `thrower_has_fewer`.

## Room scripts and empty arenas

* `own_death_note_ignored` (new scene host): `ssmpId`, `object`. The own save noted a living enemy dead; the note is not
  applied, so it does not vanish.
* `arena_gate_no_enemy` (any player): `scene`, `key`. A door of a boss room shut this player in for 30 s with no living
  enemy, and was opened.

## Sounds of room scripts

* `script_sound_played` (scene client): `object`, `fsm`, `state`, `clip`. The scene host's room script played a sound at
  an enemy (the Conchflies' screams from `Boss AI`) and it is played here.

- `intro_talk_started` with `by=boss` (scene host): the boss left the state in which it waits for the talk and no talk
  had ended for 4 seconds (for example `BATTLE START` sent by hand). Everybody's talk ends as for the other values.
- `shared_room_opened` with `scene=Bay_Island_Basement` (client): the Blueblood Whale was already dead; this player's
  room goes into its escape and the boss music stops.
## Rare sounds, fades and rumbles of enemies (branch fix/s91-effects)

* `effect_replayed` also for `AudioPlayRandomVoiceFromTableBool`, `PlayAudioEventRandomBool`, `PlayEnemySingAudio`,
  `AudioPause`, `SetAudioLoop`, `RandomiseAudioPosition`, `FadeAudioV2`, `ActivateWorldRumble`, `ObjectJitterOnRender`
  and `Tk2dPlayAnimationDelay` (kind `animation`).
* `boss_corpse_effects` now counts camera shakes, world rumble, vibration and sprite tints of a frozen corpse too.
## Turns that go with effects

* `entity_turn_sent_with_action` (scene host): `ssmpId`, `object`, `action`. An enemy flipped in the same frame as an
  action that is replayed to the others (Nyleth's `Leap Land`); the flip was sent before it, not at the next update.

## Shots that end by touching a hero (fix/s100-blobs)

- `shot_hit_hero` (object, x, y): a shot this screen flies itself (goo blob, enemy bullet) touched the local hero, and the others were told.
- `shot_ended` (object, x, y, off): the same shot was ended here with its splat; `off` is how far from that place it had flown.
- `shot_end_missed` (object, x, y): no shot here had flown through that place (already over here, or not the same way).

## Start sting of an arena (fix/s104-sting)

- `arena_start_sting` (key, clip): this client, which follows the scene host's battle, played the battle's start sting.

## Takeover during a move (fix/s107-takeoverleap)

- `promoted_movement_resumed` (ssmpId, object, state, actions, speed): the one-time body actions (speed, gravity, kinematic) of the state the new scene host resumed were run again, after the previous host's body state was put on the original.
- `promoted_speed_stopped` (ssmpId, object, speed): a boss without gravity was handed a speed in a state that only waits on a timer or an animation and sets none; it was stopped.

- `register_delivered` with `event=START ESCAPE`, `object=Escape Scene` (client): the Blueblood Whale's escape (shaking,
  falling rocks) starts in this player's room, from the dying whale or, for a late player, with `shared_room_opened`.
  Before, it was `register_skipped` with `reason=action:ActivateGameObjectDelay`.

## Enemies a game makes by itself

* `client_spawn_suppressed` with `action` `CreateObject` (scene client): a room FSM made a living enemy (the wasps of a
  broken hive); it is removed, the scene host's arrives through `EntitySpawn`. The scene host logs `entity_spawn_sent`.
* `client_twin_removed` (scene client): `object`, `total`. An enemy that waited switched off (the gnat in a goomba's
  corpse) was let out and is not a synced one; it is removed, the scene host decides which living enemies there are.
  The scene host announces one that its room scan did not find: `entity_spawn_sent` with `mechanism` `LetOut`.

## Light of a player set down near a grade marker (fix/s112-fightlight)

- `grade_factor_applied` (scene, from, to): the hero was moved past a grade marker's ring (teleport, joining a fight) and the light and colour mix for that place was written to the screen.

- `whale_cave_lit` (client): `scene`. A late player's room did not run the start of the Blueblood Whale's fight; the
  animation that lights the cave was played, with `shared_room_opened`.

## Sounds of startles and turns (fix/s122-bosssounds)

- `entity_sound_sent` (scene host): `ssmpId`, `object`, `kind` (`startle`, `turn`), `tables`. An enemy was startled by a noise, or a facing action turned it with a turn sound.
- `entity_sound_played` (scene client): `ssmpId`, `object`, `kind`, `tables` (those played), `missing` (tables not loaded here).

## Boss stuck after a takeover (fix/s123-bluebloodfreeze)

- `promoted_talker_off` (ssmpId, object, npc): the talk NPC of a fight that had started was on the new scene host's original; it was switched off before it could talk again.
- `promoted_body_derived` (ssmpId, object, changed): kinematic, gravity or collider were set as the states before the current one set them.
- `promoted_fsm_recovery` with `action=complete_looping_clip` (detail: the clip): a looping clip played over the one the state waits for.
- `promoted_boss_rescued` (ssmpId, object, reason `outside`, `restarts` or `still`, from, to, fromPosition, toPosition, sincePromotion): the boss was put back where it last stood and into a resting state.

## Spectator sound (fix/s124)

| Event | Fields | Meaning |
|---|---|---|
| `watch_sound` | `action` (`started`/`ended`), `cue`, `mixers` | `started` with `spectate_started`: the mixers the death sequence had set (`Actors,Atmos,Music`) are back on the room's sound, `cue` is the room's music. `ended` right before the respawn: the death's own sound is set again, `cue` is `None`. Not sent when the spectator was taken to another scene. |

## Gates around a takeover (fix/s126, diagnosis only)

| Event | Fields | Meaning |
|---|---|---|
| `arena_gates_at_takeover` | `scene`, `gates` | A player became scene host in a room with battle gates. `gates`: per gate `name:fsmState:shut\|open:x=..:closed=..,local=..,was=..`, joined by `;`. `shut` means an enabled solid collider. |
| `promoted_boss_rescued` | new `gates`, `bodyWas` | The same gate list, and the boss's body type and collider, as they were before the rescue moved it. |

## A promoted boss stays between shut gates (fix/s128)

| Event | Fields | Meaning |
|---|---|---|
| `promoted_body_derived` | `changed` may now hold `speed_x=0`, `speed_y=0` | The states before the current one had stopped the body, the handed-over speed was older. |
| `promoted_boss_kept_inside` | `object`, `ssmpId`, `from`, `to`, `state`, `sincePromotion` | A boss that took over was behind a shut gate with its collider on and was set back just inside (x only, state kept). At most 20 per boss and takeover. |

## fix/s130-npcstartle

- `entity_sound_sent` / `entity_sound_played` with `kind` `startle` now also cover the startle of a talk character below an enemy (state `Startle` of its `Dialogue` FSM, e.g. Garmond before the fight). No new events.

## fix/s132-watchdetails

- `watch_sound` with `action` `resumed`: `cue`, `position` (seconds into the first channel), `passed` (seconds added to the position at the death). The music of a spectator goes on where it would be.

## fix/s134-losttalk

- `promoted_talk_ended` (new scene host): `ssmpId`, `object`, `from`, `to`. The previous scene host left during a talk that is a state of the boss; the boss went to the state that follows the last line.
* `promoted_animation_wait_finished` (`PromotedBossWatch`): `object`, `ssmpId`, `fsm`, `state`, `clip` (waited for),
  `target` (whose animator), `playing`, `sincePromotion`. A wait for the end of a clip on a promoted boss could not end
  (another clip or a looping one for as long as the wanted one lasts) and was ended.
* `promoted_intro_pushed` (`PromotedBossWatch`): `object`, `ssmpId`, `fsm`, `state`, `seconds`, `actions`. After a talk
  ended by the takeover, the state after it stood for 20 s; its `FINISHED` was let through, once.

## fix/s137-endingmusic

- `ending_sound_checked` (every player, 4 s after `ending_way_back_finished`): `scene`, `room` (the cue of the room itself, `none` if it has none), `played` (the cue found), `inRegion` (the hero stands in a part with its own music, then nothing is changed), `changed`. A cue is only stopped in a room without one if it was heard in the boss room.

## fix/s138-silkfollow

- `ending_bind_caught_up` (follower of Silk's ending): `state` (the "To Bind" state entered or made up), `wanted`, `own`.
- `boss_hit_reported` now also counts what has left a boss (finger blades); no `boss_damage_unmatched` for those.
- `entity_attack_object_replayed` also with `action` `Translate` (a particle emitter that sweeps out, Last Judge's stomp).
- `entity_damage_switch_replayed` (`action` = `SetDamageHero`, `SetDamageHeroAndRecord`, `SetDamageHeroAmount` or
  `SetDamageHeroDelay`, `state`, `object`, `target`, `value`): a copy made the scene host's switch of an attack object's
  damage, in the order of the state and so before the object is shown. `target` null: the copy did not find the object.
- `damage_taken` also has `source` (parent/object that hurt) and `layer`.

## fix/s140-judgeembers

- `entity_active_sent_first` (scene host): `ssmpId`, `object`, `state`, `action`. A synced object started an effect while it was being switched on (an object from the pool); the switch is sent before the effect.

## fix/s151-phantomgates

- `boss_script_resumed` also for Phantom (`Organ_01`): a new scene host takes its room script to `Start Battle`.
- `arena_gates_forced` (a player inside, 10 s after a boss died with nothing alive and no wave fight open): `scene`, `by` (`room_event`: BATTLE END sent to the room script; `room_state`: the script put into the state after BATTLE END, with `own` and `to`; `gate_event`: `key` got its open event).

## World and character menus

`watch_display` (server: `player`, `target`, 0 for none): a player watching in a boss fight gets this player's masks
and silk. `watch_display_save` (client: `health`, `silk`): a save while watching, taken with the own values.
`watch_display_kept` (`maxHealth`, `silkMax`): the own maximum changed while watching and stays.

`menu_text_entry` (client): a text of the multiplayer menu is being entered (`field`: `Your Name`, `Server Address`,
`Port`, `Lobby Code`).

Multiplayer menu (client): `multiplayer_menu` (`page`) for each page that opens: `Main`, `Host`, `HostSteam`, `HostLobby`,
`HostAddress`, `Join`, `JoinLobby`, `JoinPublic`, `JoinAddress`, `Settings`. `multiplayer_menu_message` (`message`,
`error`, `open`): a message was set. An error stays until the player goes on, anything else for 10 s; with `open` false
it is shown when the menu opens within a minute. `multiplayer_menu_fit` (`result`) from `Measure()`.
`menu_look_missing` (`part`, `scene`): a part of the game's menus that is copied was not found, a plain one is used.
`save_slot_look` (`found`, `problem`): whether the lists of worlds and characters could be drawn as the game's save
slots; with `found` false they are plain.
`menu_fade` (`from`: page ID): on the title screen what was on show started to fade out and the next page, question or
entry fades in after it. Input is ignored until it has.
`menu_taken_over` (`page`): another menu of the mod opened and closed this one. Only one is ever open and reads input.
`menu_closed_for_title`: something other than the mod's own way back went to the title while a menu of the mod was open;
that menu was closed. `title_repaired` (`subtitle`): the title scene was loaded again and the game had lost its subtitle, which would have
kept the entries of the title away; empty if none was found and a stand-in is used.

Debug calls (reflection only), class `SSMP.Ui.MultiplayerMenuDebug`, all static and returning text. Open the
multiplayer menu first. With the example data nothing is saved, hosted or joined; what would be done is logged as
`multiplayer_menu_debug` (`action`).

| Call | Effect |
|---|---|
| `Show(page, count)` | A page (names as above) with example data; `count` public lobbies. |
| `Set(what, value)` | Change the example: `state` (`Checking`, `Ready`, `Unavailable`, `Outdated`), `steam` and `connecting` (`true`/`false`), `name`, `address`, `code` (text, may be empty). |
| `Say(message, error)` | Show a message; `\n` in it is a new line. |
| `Select(key)`, `Press()` | Select a row (`host`, `join`, `settings`, `name`, `preset`, `steam`, `code`, `public`, `address`, `port`, `who`), press what is selected. |
| `Measure()` | Check that all fixed texts fit: `checked=.. smaller=..`. Nothing is ever cut off. |
| `State()` | `page=.. row=.. value=.. buttons=.. asking=.. message=..` or `closed`. |
| `Close()` | Back to the real data, on the first page. |

`world_ui` (client): `screen` (`worlds`, `characters`, `import`) and `action`: `shown`/`updated` (with `count`),
`picked` (`new` for a new character), `back`, `created`/`renamed`/`deleted` (worlds,
with `ok`), `rename`/`delete` (characters, as sent to the server),
`given_up` (another menu came in its place, counts as back), `error`, `take_over_question`
(with `answer`), `older_copy_question` (`answer`: an older copy was to be hosted), `closed`, `disconnected`; for the import `opened` (`slot`), `worlds` (`count`), `question` (`answer`,
`slot`), `result` (`ok`).

Import on the game's save selection (client): `slot_import_offered` (`slot`), `slot_import_refused` (`slot`, `file` = what
of the slot is still on disk; the line that says so is shown in place of the choice), `slot_import` (`slot`, `error`; without an error the save was written). The tools cannot
operate that screen: it lies in the single-player folder.

Pictures with made-up entries: `reflect/call` of `WorldUiDebug.Show(screen, count)` with `screen` one of `worlds`,
`characters`, `joiner`, `error`, `import` (3 entries: the copying fails), and `Hide()`. Nothing is read or written; what
is chosen there is logged as `world_ui_debug`. `DescribeSlots()`, with a list open, returns the parts of the game's save slot that the lists are
drawn after. `MeasureSlots()`, with a list open and one frame after it was drawn, returns the slots on show as they were
built: `canvas=.. screen=.. slots=.. visible=.. first=.. card=WxH step=.. source=WxH spacing=..` (the last two measured
on the game's slot; `spacing` is the distance of two slots in widths), then per slot its look (`game`/`plain`), place and
size, and place and size of each picture and text as drawn, from the middle of the slot, in units of the canvas (1080
high). A text that leaves its slot is marked `OUTSIDE`; `textsOutside=` counts them. The name of a world that is too
long for three lines is marked `SHORTENED`. The icons of a world are the images `Icon act`, `Icon own` or `Icon copy`,
and `Icon warning`; below them, with several copies of a world, `Icon newest` or `Icon older`. `LoadedSprites(part)` lists the pictures of the game that are loaded and have `part` in their name. The harness refuses the call while the default save folder is active, so open the multiplayer menu
first.

## World-bound saves (client)

Launch options that stand in for the menus: `--ssmp-world=NAME` (`SSMP_WORLD`), `--ssmp-character=NAME`
(`SSMP_CHARACTER`); or `World` / `Character` in `modsettings*.json`. With any of them, or a join slot set, no world menu is shown (world
`Test world`, character = user name if not named).

* `world_auto_pick` (`world`, `folder`), `world_auto_character` (`name`, `new`, `notice`), `world_auto_refused`
  (`error`).
* `world_client_refused` (`message`), `world_client_timeout` (`state`), `world_client_error` (`message`).
* Server: `world_written` (`counter`, `progress`, `ms`) and `world_upload_stored` have `progress`; false: only play time
  and the like changed, the counter stayed.
* `world_older_on_server` (`world`, `counter`): the own copy has something the server's has not, it is offered. The notice
  about the older version is only shown if the server does not take it (`world_auto_character` has `notice`).
* Server: `world_copy_offered` (`player`, `taken`, `refused`, `world` = the world part was taken (never, see `TakesWorldOfJoiners`), `characters` = IDs taken,
  `counter`). `refused`: `fork:world` or `fork:ID` (what is newer in the copy and not taken), `changed_meanwhile`, `not_now`,
  `not_saved`, `invalid`.
* `world_cache_offered` (`character`, `basedOn`): a save that never arrived is offered before loading.
* `world_character_loaded` (`character`, `new`), followed by `world_value_reset` (`name`, `scene`, `old`; one per
  world value of the loaded save that the server's world does not have) and `world_overlay_applied`.
* `world_gap_sent` (`name`, `scene`, `own`, `server`): a world value that live sync had not delivered to the server,
  sent with a save. **A healthy session has none.** `world_gap_check` (`sent`, `refused`, `ms` = main thread time, `slowestMs`, `frames`; spread over frames at about
  2 ms each, except on quitting) follows every check;
  `refused` = differs but may not be sent (lower than the server's, or not this player's room). Not compared: each
  game's own rolls, `act3_wokeUp`, semi-persistent items, lists other than fast travel, values while in a memory.
* `world_upload` (`number`, `length`, `sent`, `final`), `world_stored` (`number`, `counter`, `refused`),
  `world_upload_refused_here` (`character`), `world_left` (`stored`, `number`): the last save on quitting.
* `world_mirror_stored` (`folder`, `counter`).
* `act3_personal_applied` (`scene`) / `act3_personal_failed` (`message`).
* Developer conversion of the old multiplayer slots: `reflect` `SSMP.Game.Client.World.WorldConvert.Run(worldName,
  hostSlot, hostCharacter, guestSlot, guestCharacter, replace)` at the main menu without a session (`guestSlot` 0 =
  none); returns the folder or `error: ...`. Events `world_converted` (`folder`, `name`, `act`, `values`, `semi`,
  `bossRewards`, `characters`, `replaced`, `hostVersion`, `guestVersion`), `world_convert_reward` (`character`, `flag`,
  `reward`: a boss reward this character does not have and will be given on joining), `world_convert_failed`.

### Shared quests (client)

| Event | Fields | When |
|---|---|---|
| `quest_sent` | `quest`, `flags`, `added` | The own game was ahead of the world (flags: 1 seen, 2 accepted, 4 completed, 8 ever completed; `added`: counter). |
| `quest_applied` | `quest`, `flags`, `count`, `by` | The world was laid over an own quest and changed it. |
| `quest_donated` | `quest`, `amount` | Currency taken for a donation quest. |
| `quest_completion_held` | `quest`, `missing` | The game wanted to end a donation quest whose pool is not full. |
| `title_notice` | `message` | The line at the top of the title screen, or the message of the multiplayer menu, was set: why the player is back at the title screen, or could not join. |
| `title_input_held` | | A menu of the mod opened on the title scene: the game's own menu takes no controller or keyboard input. |
| `title_input_released` | `folder` | That menu is closed and the buttons were let go: the game's menu listens again. `folder` should be `default`, or `multiplayer` on the way to a multiplayer save slot. |
| `title_selection_moved` | `from` (name of the entry, or `nothing`) | Back on the title screen, the selection was put on the multiplayer button. |
| `title_under_multiplayer_menu` | | The game's title menu came up under the multiplayer menu, or the list of worlds or characters (opened while it was still appearing) and was faded out again. |
| `name_tag_height` | `name`, `height`, `figureTop` | A name tag moved by a quarter unit or more (at most once a second): the middle of the name and the top of the drawn player, in units above the player's origin. `figureTop` 0: no figure to measure, the usual height. |
| `name_tag_under_prompt` | `name` | Another player's name would lie over a prompt of the game ("Take", "Listen", ...) and fades out until the prompt is gone. |
| `quest_board_done` | `quest`, `action` | Another player completed a wish of the open board. `removed`: it left the list; `closed`: the frame was on it, so the board closed; `closed_confirm`: its confirm view was open, nothing was taken. |
| `quest_board_kept` | `quest`, `board` | A wish with a partly filled pool was put back into the list the board remembers. `board` is its scene. |
| `quest_board_pool` | `quest`, `given`, `price`, `give`, `label` | The board wrote or changed what it says about a pool; `give` is what this player would give now, `label` whether the word "Donation" was found to take the pool's numbers. |
| `story_step_set` | `name` | Server: a world flag set because of the state of a shared wish (`StorySteps`), live or for a world from before. |
| `caravan_spool_granted` | | The world's caravan is in Fleatopia and this character never met its leader at the Blasted Steps: it got his spool piece. |
| `quest_refund_applied` | `quest`, `amount` | A part of a donation came back. |
| `quest_huntress_kept` | `by` | Somebody else fed the Huntress, so she lives here too. |
## Quest rooms (`RoomQuests`)

* `room_quests_sent`: `scene`, `quests` (own accepted and unfinished, `;` separated), `ask`. Told to the others of the
  room on meeting them (`ask`, they answer with theirs) and when the own list changes.
* `room_quests_received`: `scene`, `added`. Active quests of others that were not known in this room yet; activators
  that ask for one of them are evaluated again.
* `room_quest_gate`: `scene`, `quest`, `own` (the game's own answer), `others` (somebody else of this room has it
  active; what was heard in a room that is being left does not count for the next one). Every
  quest a gate of the room asks for, once per room: the live list of what hangs on a quest.
* `room_quest_for_others`: `scene`, `quest`, and `own`, `room` (activator or loader) or `object`, `fsm`, `state` (FSM).
  A gate was answered as for a player with the quest active because another player of the room has it.
* `room_quest_gate_reopened`: `scene`, `object`. An object that its own quest gate had switched off is asked again,
  because another player brought the quest (the Flintbeetle for a scene host without it).
* `unstarted_item_kept`: `scene`, `id`, `object`. The room was saved and the switched off original of a synced enemy,
  which never read its saved state, had written "alive" over a noted death; the death was put back. Expected on a
  scene client who leaves a room with a dead enemy that stays dead.
* `entity_copy_gate_removed`: `ssmpId`, `object`. The copy of an enemy lost the gate with which the enemy switches
  itself off, so only the scene host says whether it is there. Expected on every registration of such an enemy.
* `room_quest_fsm_restarted` / `room_quest_fsm_left` (scene of an FSM that was told "no quest" before another player
  brought it): `scene`, `quest`, `object`, `fsm`, `state`, `why` (left alone: `switched_off`, `moved_on`, `not_ended`,
  `unsafe`).
* `additive_scene_followed` with `how` = `quest` (`AdditiveSceneSync`): a loader that had loaded nothing loads its
  scene late because the quests of the room now pass its test.


### Story items (client)

| Event | Fields | When |
|---|---|---|
| `story_item_reported` | `flag` (`story:<field>`), `reward` | This character has a story item the world did not know of; the server stores and relays it like a boss reward (`boss_reward_relayed`, `boss_reward_catchup_sent`, `boss_reward_granted`). |

## Colliders of an enemy

* `entity_collider_sent` (scene host) / `entity_collider_applied` (client), at most 5 per second: `ssmpId`, `object`,
  `enabled` (one bit per collider of the entity object), `count`. The last value of both must match.

## Downed in a boss fight (docs/design/downed.md)

* Client: `downed`, `downed_skipped`, `got_up`, `downed_lost`, `downed_left`. `got_up` reason `disconnect_beaten` or
  `server_lost_beaten`: the session ended without this player's doing after the boss was beaten.
* `downed_spool_redrawn`: `broken`, `silk`. The living values are back after being down and the silk spool was drawn
  again; `broken` if it showed the broken spool.
* Server: `downed_accepted`, `downed_refused`, `downed_got_up`, `downed_hopeless` (nobody could help for 60 s).
* Server: `downed_safety_up` (`scene`, `player`, `won`): who still lay 10 s in a room in which no fight runs any more
  was told to get up.
* Client `boss_shut_in` (`scene`, `shut`): a fight's doors are shut on this player, or no longer.
* Client `downed_show` (`step` = `fall` with `variant`, `black`, `watch` with `faded` and `seconds`, `black_before_rise`),
  `downed_fall_shown` (`variant`, `player`: another player's fall), `downed_demo` (`variant`, `seconds`),
  `downed_fall_clip_missing` (`clip`).
* Client `after_win_spared` (`scene`, `source`, `hazard`), at most one a second: a hit of kind `ENEMY` or `EXPLOSION`
  was dropped within 10 s of standing up after a win (leftovers of the boss). A hit that the beaten boss still gives
  somebody else is reported as before, but starts no new fight on the server.
* Server `late_win_waiting` (`scene`, `flag`): the scene host's boss is past losing and its flag still to come (Phantom
  after the landed parry; Blue Angel, Kelp Pirate, Bay Gull, Bell Beast and Lace on the corpse's way to it, the
  Unravelled from her death to the heart; Last Judge through her long death; Forebrothers once both have fallen; White Cloverstag on her corpse's way; Tormented Trobbio, Second Sentinel (only with shared boss rewards) and the Bay town captain from the kill, though their talk is still to come). `late_win_stored` (`scene`,
  `flag`, `reason` = `nobody_left` or `server_stop`): nobody was left to write it, so the server did. Silent when the
  game wrote the flag itself.
* Server `boss_beaten_limit` (`scene`, `seconds`): somebody still lay 15 s after the defeat flag or the end of the fight's
  script. A fight without doors then ends (`boss_fight_ended` reason `beaten_limit`), `boss_fight_over` is `Won`. A fight
  that ends by a rule of its own (`quiet`, `no_boss`, arena stopped) after it was beaten is `Won`, not `Ended`. Also
  15 s after a boss that is only seen dead, with no boss and no wave enemy alive all that time.
* Client `downed_prompts` (`hidden`): the game's button prompts ("Bind" and the like) are hidden while the player lies
  there, and back afterwards.
* Server `boss_fight_wave` (`scene`, `alive`): the scene host's word changed on whether an enemy of a running wave
  lives (sent while somebody lies there).
* Server `boss_fight_beaten` (`scene`, `by` = `boss_dead`, `finisher` or the defeat flag): from here on the fight can only be won;
  whatever ends it (last living player leaves, quits, is lost or dies) gives `boss_fight_over` result `Won`, no `boss_wipe`.

## Own settings while connected (pause menu)

The page is the group `Your Settings` of the server settings menu (`server_settings_menu` with `page`). Its rows are
`name`, `opacity` and `news`. The pause entry is `SSMP_OwnSettingsEntry` for players who are not admins.

| Event | Fields | Meaning |
|---|---|---|
| `player_renamed` (server) | `id`, `from`, `to` | A connected player has a new name. |
| `rename_refused` (server) | `player`, `name`, `reason` | A new name was not taken. |
| `name_changed` (client) | `player` | The own name changed. |
| `player_name_changed` (client) | `id`, `from`, `to` | Another player's name changed. |

## Server settings menu (pause menu, host and admins)

| Event | Fields | When |
|---|---|---|
| `server_settings_access` (client) | `allowed` | The server says whether this player may change the settings: on joining if allowed, and on `/auth` / `/deauth`. |
| `server_settings_menu` (client) | `action` = `entry_added` (`layout`), `entry_removed`, `open` (`page`), `page` (`page`), `close` (`reason`) | The pause menu entry and its pages. `reason`: `back`, `hit`, `died`, `no_pause`, `unpaused`, `menu_changed`, `room_changed`, `disconnected`, `not_admin`, `debug`. |
| `game_question` (client) | `source`, `copied` | A yes/no question in the game's style opened; `copied` false means the game's dialog could not be used and it was drawn by the mod. |
| `server_settings_fit` (client) | `result` | From `Measure()`: names and values checked, the room they have, and those drawn smaller; after a bar, the help texts that two lines of full size do not hold (`smallerHelp`), and the share of their size that the headings' name/note keep. |
| `server_settings_assets` (client) | `cursors`, `topFleur`, `bottomFleur`, `scrollbar`, `stackedAnswers`, `titleFont`, `entryFont` | What of the game's own menu looks was found when this or any other menu of the mod opened. |
| `server_settings_change` (client) | `id`, `value` | A change is sent. |
| `server_settings_refused` (client) | `message` | The server refused a change. |
| `server_setting_change` (server) | `by`, `id`, `value`, `ok`, `message` | A change from a menu arrived. |

Debug calls (reflection only), class `SSMP.Ui.ServerSettingsUiDebug`, all static and returning text. Pause the game
first, to see the menu as a player does.

| Call | Effect |
|---|---|
| `Open(source, group)` | `source`: `live` (the server's settings, needs the right), `fake` (made-up, reach no server), `refuse` (made-up, every change refused). `group`: `""` for the list of groups, or `Bosses`, `Enemies`, `Players`, `World and server`, `Player versus player`. |
| `Select(id)` | Select a setting (ID as in `/set`, e.g. `BossHealthScalingPercent`) or a group by name, opening its page. |
| `Set(id, value)` | Change a setting as the menu does (`true`/`false` or a number). |
| `AskResetAll()` | Show the question of "Reset All". |
| `Measure()` | Check that all names, choice, help and heading texts fit (menu open): `checked=.. smaller=.. \| help=.. smallerHelp=.. \| headings: ..`. Nothing is ever cut off. |
| `State()` | `page=.. row=.. value=.. buttons=.. asking=.. status=..` or `closed`. |
| `Close()` | Close the menu. |

## Map of the web page

| Event | Fields | When |
|---|---|---|
| `map_whereabouts` (server) | `player`, `scene`, `mapRoom`, `zone`, `mapZone`, `x`, `y` | A player told their place in another scene than before. `x`/`y` are units of the game's map from the middle of Bonetown, empty if the room is not on the map. Moves within a scene are not logged. |
| `web_picture` (server) | `player`, `result`, `bytes` | Hornet's face for the web page: `taken`, or why not (`no answer`, `has none`, `bad part`, `no good picture`). |
| `web_picture_sent` (client) | `bytes` | The server asked for the face and the first part was sent; 0 if it could not be drawn. |

## The rising sea under Captain Blueblood's island

- `ocean_rise`: `what` (`taken_over`: this player got the scene host's sea; `raised_for_other`, `fast_for_other`: the
  scene host's sea rose or hurried because another player got there; `lowered`: the scene host's sea is low again),
  `y`, `stage` (`None`, `Stopped`, `Rising`, `Fast`, `Top`).
* `arena_target_restricted` (scene host): an arena runs with a living player inside, and an enemy of it that had no
  permitted target was given one inside. `scene`, `object`, `targetPlayer`, `targetPlayerId` (absent for the local
  player). Logged when the stand-in changes.
* `arena_enemy_held_inside` (scene host, at most one per 5 s): the body of an enemy of a running arena went into a
  side door that stands open in this game and was put back. `scene`, `object`, `from`, `to` (x).
* `boss_talk_skipped` / `boss_talk_passed` (a player who is not at the boss: the scene host at a wake by another, any
  player at Tormented Trobbio's last words);
  the parts of its script that act on the hero were left out (`object`, `actions`), and the event of a left out talk
  was sent (`state`, `event`).
  A talk of another player with a boss that is talked to itself (Second Sentinel) is a `boss_wake_asked` with
  `fsmEvent` `talk:INTERACT`: the scene host's boss hears it and its player is left out wherever they stand.
* `boss_starter_asked` (a player other than the scene host who started a fight at its shrine) / `boss_starter_joined`
  (the scene host's shrine runs the intro too, `from`, `to`).
* `view_answered` (scene host): another player's view decided what the game asks the camera (at most one per kind in
  10 s). `what` (`camera_distance`|`out_of_camera`|`visible`|`child_off_screen`|`walker_start`|`void_range`), `object`.
* `arena_helper_added` (scene host): an enemy that appeared during a fight behind doors is a fighter of it from now
  on. `object`.
* `boss_room_started` (scene host): another player stood in the start range of a room that runs its fight itself
  (The Unravelled, the Forebrothers, Savage Beastfly), so the scene host's room was started. `scene`, `state`, `fsmEvent`.
* `boss_room_talk_left`: the fight runs, so this player's room went past the talk that calls the boss out (Widow).
  `scene`, `from` (the room's state), `talking` (a talk was closed), `challenging` (their own challenge was cut off).
* `boss_room_walls` (scene host): a room was started while its doors may not close for this player, so unseen walls
  that this player passes through stand for them (`up` true, `walls`). Gone again (`up` false) when the fight is over
  (`over` true) or when the player is inside and the doors close (`over` false).
* `hunt_boss_area` (server): a player came into or left a boss area in Manhunt. `player`, `scene`, `inside`.
* `hunt_put_back` (a hunter's game): put out of a boss room that is shut for them. `scene`, `way`
  (`outside_area`|`last_room`|`bench`).
* `hunt_start_refused` (a hunter's game): their step into a battle trigger started nothing. `scene`, `key`.
* `hunt_protected` (a runner's game): no damage for a moment. `why` (`boss_won`|`memory_left`), `scene`.
* `hunt_area` (the game of who is in a listed boss room): where the boss area is from. `scene`, `source`
  (`table`|`battle`|`camera`|`walls`|`room`|`unknown`).
* `hunt_area_unknown` (server, once per room): no game could tell the area, the room is not shut. `scene`.

Taking a cocoon (`TakeShow`): `take_step` (`step`, `seconds`), `take_end` (`why`: `done`, or what interrupted it;
`step`, `seconds`), `take_effect` (every game that shows the threads; `full`, `figure`: the picture of the dark Hornet,
null where none was found; `x`, `y`).

The aura of a carrier: `run_aura` (the outline was made for `player`), `run_aura_burst` (`source`, `systems`). The
infested bar: `run_infest` (`on`, `watching`, `silk`), `run_infest_bind` (`way`: `button`), `run_infest_metal`
(`pieces`, `mb`, `ms`, `frames`).

Bodies of the dead: `body_shown` (`character`, `scene`, `x`, `y`), `body_gone` (`character`, `revived`).
`run_sights` (hunters of a match, whenever their view of a room changes; `scene`, `cocoons` as
`character:scene:bodyScene:carrier`, empty parts for what is not in that room).
Binding a body: `bind_body` (`step`: `start` with `character`; `Jump`, `Stab`, `Land`, `Ready`, `Bind`, `Burst`,
`Final`, `Down` with `binds_left`, `seconds`; `end` with `reason`, `at`, `sent`; `refused` with `reason`).
`take_place` (`way`: `below`, `near`, `own`, `respawn`, `none`; `distance`, `x`, `y`), `take_voice` (`sound`, `used`:
the table played, another than asked for is the stand-in; `whose`: `own`, `other`), `take_voice_search` (once a session;
`bundles` looked into, `known`: the known bundle was there, `seconds`, `found` tables), `take_voice_bundle` (`table`, `bundle`).

The game's art: `bundle_catalog` (the catalogue was read once: `bundles`, `frames`, `seconds`,
`longest_slice_ms`), `chapel_art` (once a
session per asset of the binding's art: `item`, `ok`, `why` if not), `chapel_art_done` (`own_ms`: the longest our own call took, `longest_frame_ms`: of
the frames in flight outside room changes, with whatever the game did in them), `chapel_effect` (`name`, `angle`,
`scale`, `ms` for making the copy).

`others_opacity` (client: `faded` true, `percent`: the other players and their attacks start to fade for a boss fight;
`faded` false, `sprites`: all are solid again and that many sprites were given their own alpha back),
`others_opacity_set` (`percent`: the setting was changed), `others_opacity_failed` (`error`).
`others_hit_faded` (`object` that was hit, `effects`: the effects of another player's hit that are shown with `factor`;
the first few only, the enemy's flash is weaker by the same factor).

`inventory_tab` (`direction` 1 next, -1 previous; `sent`: false while something in the inventory has the input; `state`
of "Inventory Control"; `via` `key` or `call`): Tab in the open inventory. A test without a keyboard calls
`SSMP.Game.Client.InventoryTab.Request(1)`. `inventory_tab_failed` (`error`).

Reviving in boss fights (setting `ReviveInBossFights`): `revive_bind` (client: `step` `start` with `player`: a Bind was
begun next to a downed player; `asked` with `masks`: it went through; `taken` or `refused`: the server's answer, after
`refused` the Bind heals the binder; `normal` with `reason`: it is an ordinary Bind after all; `too_far` with `player`: the Bind began 3 to 5 units beside a downed player, who is told to stand closer). `downed_revive` (server:
`by`, `player`, `masks` (setting `ReviveMasks`, whatever the Bind heals), `refused`: empty if taken, else `off`, `mode`, `no_fight`, `other_scene`, `not_fighting`,
`not_downed`, `too_far`). The revived player logs `got_up` with `reason` `revived`.
`revive_raise` (every game that draws the lift): `step` `start` with `own` (it is the own hero), `lift` (how high, units)
and `missing` (clips not found); `heal` or `abort` with `t` (seconds after the start); `down` with `up` (she stands, or
lies again).

## Ground that is gone later (fix/pt-gauntlets)

* `spot_off_lost_floor` (the player concerned): `use` (`arrival`, `arrival_respawn`, `got_up`, `body_wake`,
  `take_place`, `respawn_spot`), `why` (`no_ground`: nothing below the spot; `battle_floor`: only ground that belongs to
  a battle and can be broken by it, for hazard respawn points), `x`, `y`, `toX`, `toY`: the room's nearest hazard spot
  with lasting ground was taken instead.
* `downed_moved` (the downed player): `scene`, `fromX`, `fromY`, `x`, `y`. The floor under the lying hero went away
  and the body was moved.
* `room_state_received` with `type` `floor` (who entered later): the scene host has the arena floor broken (Under_10);
  `how` `applied`, `not_needed` or `inactive`.

## Join offer beyond a shut gate (fix/pt-gauntlets)

* `boss_beyond_gate` (each player in a boss room, on change): `scene`, `beyond`: a shut gate stands between the hero
  and every boss, so that a boss in sight does not count and the join offer is not withheld as `close`.

## Bell shrines (the toll for everybody)

- `bell_loaded` `{ok, bundle, looked}`: the clip of the last toll was loaded ahead, from which bundle, after how many.
- `bell_rung` `{flag}`: the bell of this player's room rang its last toll; told to the server.
- `bell_sent` `{flag, player, to}` (server): the first ring of a shrine passed on to `to` players.
- `bell_played` `{flag, how}`: `far` (another room: quieter, low-pass, echo and reverb) or `room` (the own bell did not ring).
- `bell_skipped` `{flag, why}`: `rang_here` (the own bell rang, not twice) or `no_clip`.

## Manhunt presentation (start, spawn, end)

* `hunt_start_countdown` (server): the shared start is set. `all` (every game had reported itself loaded), `seconds`.
* `hunt_prepare` (server): a waiting hunter's station is promised for the next spawn. `player`, `station` (null: the
  start).
* `hunt_decided` (server): the match has a winner, it ends some seconds later. `end`, `winner`, `what` (the boss's
  defeat flag of a goal by a kill). Each game logs `hunt_decided` with `winner` as it shields its hero.
* `hunt_show` (a game): what the show does. `what`: `curtain` (black for the start), `number` (`number` of a
  countdown), `start` (`team`; the curtain lifts), `late` (`team`; joined a running match), `end` (`quiet`, `team`),
  `speed_back` (`timeScale`; the slow motion is undone), `recap` (the black gives way to it), `end_dropped` (the
  session ended otherwise than by the match's own way back: nothing stays over the title), `under_menu` (`under`,
  `alpha`; the black goes below the game's pause menu, or back over everything).
* `hunt_ticks` (a game): whether the bells of the countdowns were loaded. `ok`, `why`.
* `hunt_tick` (a game): a countdown sound. `number` (0: the end), `clip`, `pitch`.
* `hunt_sting_loaded` (a game): a sound of the end was found. `clip`, `bundle`, `seconds`.
* `hunt_stings` (a game): their loading ended. `found` (of 4).
* `hunt_sting` (a game): VICTORY or DEFEAT sounded. `victory`, `clip`.
* `hunt_preparing` (a hunter's game): black, on the way to the room of the spawn. `station`, `left` (seconds).
* `hunt_ready` (a hunter's game): in that room, waiting for the time. `scene`.
* `hunt_station_refused` (a hunter's game): the chosen station closed meanwhile, the choice opens again. `station`.

### `authored_positions`

Fields: `scene`, `objects`, `ms`. The positions of a loaded room's objects were recorded before its scripts ran
(the stable entity IDs are made from them). `ms` is the time that took in the frame the room loaded in.

### `arena_wave_end_deferred`, `arena_runaway_returned`, `entity_tint_carried`, `entity_battle_wait_restored`

`arena_wave_end_deferred` (scene host): a wave was about to end while a new host had not recounted its enemies yet.
`arena_runaway_returned`: an enemy of a gauntlet that moved further out of the room was put back (`object`, `x`, `y`,
`kinematic`, FSM states). `entity_tint_carried`: the sprite colours of one object were taken over to the other at a
change of the scene host. `entity_battle_wait_restored` (scene host): a hidden arena enemy was put back to
"Battle Wait" (`ssmpId`, `object`). `arena_found` also has `unknownDoors` for a room without a known gate.

### `entity_script_state_sent`, `entity_script_state_applied`

The object variables that an entity's scripts reassigned (Last Judge's flame wheel) and the sprite colours that differ
from the start. `entity_script_state_sent` (scene host, on a change): `ssmpId`, `object`, `variables`
(`target=source`), `tints` (number of sprites). `entity_script_state_applied` (client): `ssmpId`, `object`, `onEntry`,
`variables` (those that changed), `sprites` (recoloured), `missing` (variables without a value on the copy).

### `entity_loose_part_brought_back`

A loose part that was switched off when its object was put away is on again, because the object is used again.
`ssmpId`, `part`, `side` (`original` or `copy`).
