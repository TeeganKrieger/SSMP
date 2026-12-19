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

### `/difficulty` (aliases `/diff`, `/assist`) — server command

| Syntax | Effect |
| --- | --- |
| `/difficulty` | Show your own profile. |
| `/difficulty presets` (or `list`, `help`) | List presets, settings and usage. |
| `/difficulty <player>` | Show the profile of `<player>`. |
| `/difficulty <player> <preset>` | Apply a preset (`normal`, `easy`, `assist`, `story`). |
| `/difficulty <player> reset` | Same as preset `normal`. |
| `/difficulty <player> set <setting> <value>` | Change one setting (the preset becomes `custom`). |
| `/difficulty <preset>` / `/difficulty set <setting> <value>` | Shorthand for the sender themselves. |

`<player>` is an online username (case-insensitive), `me`/`self`, or an auth key (works for offline players too).

Permissions: viewing or changing someone else's profile requires being authorized (`/auth`). A non-authorized
player may view their own profile, and may change it only if the server setting `AllowSelfDifficulty` is `true`;
they can never grant themselves `teleport`.

Settings (names are case-insensitive, `_`/`-` ignored; floats accept `0.5` or `50%`; values are clamped):

| Setting (aliases) | Type / range | Meaning |
| --- | --- | --- |
| `damagetaken` (`taken`, `damagetakenmultiplier`) | float 0.1–4 | Multiplier for damage taken. Rounded **down**, minimum 1 mask for any hit that would deal damage. |
| `maxhit` (`maxdamage`, `maxdamageperhit`) | int 0–10 | Cap on masks lost per hit after the multiplier. `0` = no cap. |
| `damagedealt` (`dealt`) | float 0.1–10 | Multiplier for damage of the player's own hits on enemies. Rounded to nearest, minimum 1. |
| `hazardprotection` (`hazard`, `hazards`) | bool | Spikes/acid/lava/pits/sink/coal spikes still respawn the player but cost no health. |
| `invuln` (`invulnerability`, `iframes`) | float 0.5–10 | Multiplier for invulnerability time after being hit (`HeroController.INVUL_TIME`). |
| `teleport` (`allowteleport`, `tp`) | bool | Allow this player to `/tp` even when server-wide teleport is off. Not changed by presets. |

Presets:

| Preset | damagetaken | maxhit | damagedealt | hazardprotection | invuln |
| --- | --- | --- | --- | --- | --- |
| `normal` | 1 | 0 (none) | 1 | false | 1 |
| `easy` | 1 | 1 | 1.25 | false | 1.5 |
| `assist` | 0.5 | 1 | 1.5 | true | 2 |
| `story` | 0.5 | 1 | 2 | true | 3 |

Profiles are persisted on the server in `difficulty.json` (next to `authorized.json`), keyed by auth key. A profile
is sent to the player the first time they enter a scene after connecting, and immediately whenever it changes.
On disconnect the client resets to the `normal` profile, so single player is never affected.

### `/tp` (aliases `/goto`, `/teleport`) — server command

| Syntax | Effect |
| --- | --- |
| `/tp <target>` | Teleport yourself to the online player `<target>` (username, case-insensitive). |
| `/tp <player> <target>` | Teleport `<player>` to `<target>`. Authorized only. Also usable from the standalone server console. |

Who may teleport themselves: authorized players always; everyone if the server setting `AllowTeleport` is `true`;
otherwise only players whose difficulty profile has `teleport` = `true` (`/difficulty <player> set teleport true`).

Flow: the server checks permissions and its own knowledge (both players are in a scene, target position known, and
the target is not in an active boss arena unless both are already in the same scene), logs `teleport_request` and
sends a `Teleport` packet to the player being teleported. That client re-checks its local state and either refuses
(`teleport` with `ok:false`) or teleports:

* Same scene: the hero is moved to the target's position (the live position of the target's player object if it
  is visible, otherwise the server's last known position), velocity is cleared and the camera snapped.
  Logs `teleport` (`mode:"same_scene"`) immediately.
* Different scene: logs `teleport_started`, then runs `GameManager.BeginSceneTransition` into the target scene with
  the special entry gate `dreamGate` (no transition point is used), places the hero at the target position when the
  scene becomes active, when the hero is "in position", and finally once the transition finished. Logs `teleport`
  (`mode:"scene_transition"`) on completion, or with `ok:false` on failure/timeout (30 s).

Client-side refusal reasons: dead/respawning, in a scene transition, not in `GameState.PLAYING` or paused, at a bench,
not accepting input (cutscene, dialogue, other interaction), recoiling from a hit, another teleport in progress.

Boss arena detection: every second the client checks whether any registered entity of a boss type (see
`SSMP/Game/Client/Entity/BossRegistry.cs`) is active with HP > 0 in its scene, and reports changes to the server
(`PlayerStatus` packet, `boss_status` event). This needs full synchronisation (entity sync); without it nobody is
ever considered to be in a boss fight. Note this is "living boss present in the scene", so it also triggers before a
boss is engaged if the boss object is already active.

### Server settings (via `/set <name> <value>`, authorized only)

| Setting (aliases) | Type | Default | Meaning |
| --- | --- | --- | --- |
| `AllowSelfDifficulty` (`selfdifficulty`, `selfassist`) | bool | `false` | Non-authorized players may change their own difficulty. |
| `AllowTeleport` (`teleport`, `tp`) | bool | `false` | All players may use `/tp`. Off by default (false-safe); authorized players and players with the profile flag can always teleport. |

## Events

### `difficulty_set` (server)

Logged when a profile is changed through `/difficulty`.

| Field | Type | Meaning |
| --- | --- | --- |
| `player` | string | Username of the target (or `"offline player"` if set by auth key for an offline player). |
| `by` | string | Username of the player who ran the command, or `"console"`. |
| `profile` | object | The new profile, see *Profile object*. |

### `difficulty_applied` (client)

Logged by the affected client whenever it receives its profile (first scene entered after connecting, and on every
change).

| Field | Type | Meaning |
| --- | --- | --- |
| `player` | string | Local username. |
| `profile` | object | The applied profile, see *Profile object*. |

*Profile object*: `{"preset":"assist","damageTaken":0.5,"maxHit":1,"damageDealt":1.5,"hazardProtection":true,"invuln":2.0,"allowTeleport":false}`

### `damage_taken` (client)

Logged when the local hero is hit through `HeroController.TakeDamage` while the profile is **not** `normal`-equivalent
and the hero could take damage at that moment (`HeroController.CanTakeDamage()` was true before the hit). With a
default profile nothing is logged (the hook passes through untouched).

| Field | Type | Meaning |
| --- | --- | --- |
| `raw` | int | Damage the game wanted to deal (masks). |
| `applied` | int | Damage passed to the game after multiplier/cap (`0` when hazard protection absorbed it). |
| `hazard` | string | `HazardType` name, e.g. `ENEMY`, `SPIKES`, `ACID`, `PIT`, `NON_HAZARD`. |
| `protected` | bool | Whether hazard protection suppressed the health loss. |
| `hpBefore` | int | `PlayerData.health` before the hit. |
| `hpAfter` | int | `PlayerData.health` right after `TakeDamage` returned (synchronous; a deferred health loss would not be reflected). |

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

Logged when the server refuses a teleport.

| Field | Type | Meaning |
| --- | --- | --- |
| `player` | string | Username of the player that would be teleported. |
| `target` | string | Target username (as typed if permission was denied before lookup). |
| `by` | string | Who ran the command. |
| `side` | string | Always `"server"`. |
| `reason` | string | Human-readable reason (same text as sent in chat). |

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

### `boss_status` (client)

Logged when the client's "in boss fight" status changes (also re-sent when the scene changes while true).

| Field | Type | Meaning |
| --- | --- | --- |
| `scene` | string | Active scene. |
| `inBossFight` | bool | Whether a living, active boss entity is registered in the scene. |
