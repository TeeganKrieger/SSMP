# Boss rewards (shared direct rewards, bind sequence, dying bosses)

Status: implemented, not yet verified live. Companion of `own-saves-world-sync.md` 3.4 and `death-sync.md`.

## Problem (owner observation, Widow)

Widow (internal `Spinner Boss`, flag `spinnerDefeated`, scene `Belltown_Shrine`) dies into a bind sequence: one player gets
the bind prompt, binds her and receives Needolin. For the other player she just disappears and the binder floats in
place. Because `defeated*` flags are world state, a player who was not there would never get the reward (soft-lock).

## Decisions (owner)

* Only the **scene host** may interact with the dying boss (the FSM runs there). Possible later improvement: the player
  who landed the killing blow (needs a host transfer).
* The others **see** the sequence: the dying boss stays visible on clients and the binder's hero animation is synced.
* Rewards a boss gives **directly** (ability, skill, tool, crest, item granted by the death/bind sequence) go to **all
  players**, also those not in the arena or not online. Ground pickups stay personal (3.4).

## 1. Shared direct rewards

Code: `Game/Client/Reward/BossRewardManager.cs`, `BossRewardTable.cs`, `Game/Server/Reward/ServerBossRewardManager.cs`,
packet `BossRewardData` (`ServerUpdatePacketId.BossReward` 17, `ClientUpdatePacketId.BossReward` 20), setting
`ShareBossRewards` (default on, alias `bossrewards`, `sharerewards`).

### Detection (scene host only)

Every 0.25 s (game PLAYING, connected) the manager diffs the personal state against a baseline:

* PlayerData bool fields with a reward-like prefix (`has`, `Collected`, `unlocked`, `upgraded`, `got`), minus map pins,
  markers, journal, seen/visited/... prefixes; a few int fields (`silkRegenMax`, `silkMax`, `heartPieces`,
  `maxHealthBase`; detection only);
* unlocked tools and crests (`ToolItemManager`), collected items and amounts (`CollectableItemManager`).

A **window** opens for a defeat flag (any `defeated*`/`*Defeated` bool and every table flag) when it turns true on the
scene host (more than 3 flags at once is a save restore/overlay and ignored). The window lasts 90 s, is extended by 30 s
every poll in which the hero is in relinquished control (the bind sequence), at most 300 s in total. Grants up to 60 s
**before** the flag count too (the reward may come first). Each grant in a window is reported:

* in the table and `enabled`: sent to the server (`boss_reward_sent`), everybody gets it;
* otherwise only logged as `boss_reward_candidate` (`inTable`, `enabled`, `shared`, seconds after the flag). Nothing
  unknown is ever granted.

The baseline is rebuilt when the PlayerData instance or profile changes (loading a slot is not a grant). Rewards that the
manager applied itself are removed from the grants, so a received reward is never re-reported.

### Table (`SSMP/Resource/boss-rewards.json`, data driven)

Keyed by the defeat flag. Reward ids: `pd:<bool PlayerData field>`, `tool:<name>`, `crest:<name>`, `item:<name>`;
`pdint:<field>` is detection only (additive, no ledger yet). Per reward: `enabled`, `confidence`, `note`. **A file
`boss-rewards.json` in the SSMP config folder replaces the embedded table**, so a live session can confirm and enable
entries without a rebuild (`boss_reward_table` logs the source). Seed (see also `data-exports/boss-rewards-wiki.md`):

| flag | boss | reward | enabled | confidence |
| --- | --- | --- | --- | --- |
| `spinnerDefeated` | Widow | `pd:hasNeedolin` | yes | confirmed (owner observation, guides agree; no C# sets `hasNeedolin`, the bind FSM does) |
| `tamedGiantFlea` | Huge Flea (the flag is the reward; no death) | `pd:tamedGiantFlea`, `pd:uncagedGiantFlea` | yes | observed live |
| `defeatedSongChevalierBoss` | Second Sentinel | `tool:Reserve Bind` | yes | corpse script dump |
| `defeatedPhantom` | Phantom | `pd:hasParry`, `tool:Parry` (Cross Stitch), `pd:hasSilkSpecial` | yes | observed live |
| `defeatedFirstWeaver` | First Sinner | `pd:hasSilkBomb`, `tool:Silk Bomb`, `pd:hasSilkSpecial` (Rune Rage) | yes | bool observed live, tool inferred |
| `defeatedBellBeast` | Bell Beast | `pdint:silkRegenMax` (Silk Heart) | yes | counted, see Silk Hearts |
| `defeatedLaceTower` | Lace (Tower) | `pdint:silkRegenMax` | yes | counted, see Silk Hearts |
| `wardBossDefeated` | The Unravelled | `pdint:silkRegenMax` | yes | counted, see Silk Hearts |

Not seeded: Captain Blueblood's Seafarer crest (`upgradedSeafarerCrest`, the defeat flag is unknown: only
`bayPirateBossDefeated_pos*` floats exist), hearts (`CollectedHeart*`, very likely ground pickups, personal), tools of
Trobbio, Voltvyrm, Father of the Flame, etc. (id and directness unknown). Game code research: `hasNeedolin` is only read
in C# (`HeroController.HasNeedolin`, `PlayerData`), the grant is an FSM `SetPlayerDataBool` (+ `PowerUpGetMsg`
popup, an enum of Sprint, WallJump, HarpoonDash, Needolin, SuperJump, EvaHeal); the harness should dump the FSM actions.

### Server

`ServerBossRewardManager`: on `BossReward` from a client (only when `ShareBossRewards`), stores `flag -> reward ids` in
`ServerSaveData.BossRewards` (in memory for the server session, like the world store, which is re-seeded from the host's
save; not written to a file), relays only new ids to every other player (`reason live`, `boss_reward_relayed`) and sends
the whole store to a player once after they entered their first scene (`reason catchup`, `boss_reward_catchup_sent`).
A restarted server has an empty store; the client side table catch-up covers that.

### Client apply

Received rewards queue until the game is PLAYING with a hero. Apply uses the game's API: `PlayerData.SetBool` (+
`InvPaneHasNew`), `ToolItem.Get()`, `ToolCrest.Unlock()`, `CollectableItem.Get()`; a chat line announces it. Already owned
rewards are skipped (`alreadyOwned`). The player's own save keeps it (personal field). **Table catch-up**: every 2 s each
**enabled** table entry whose defeat flag the player has (own save or world overlay) but whose reward is missing is
queued with `reason catchup`; this fixes a joiner whose save lacks the ability although the world says the boss is gone.
Event `boss_reward_granted`: `flag`, `reward`, `player`, `reason` (`live`|`catchup`), `applied`.
Only players who were in the room of the boss (at the defeat, or when the reward was reported) see anything the game
shows for a reward. Everybody else gets it silently (`ToolItem.Unlock` without popup flags, `CollectableItem.Get(false)`,
no ability screen) and the chat line of `BossNews.cs`: "A and B defeated Widow. You received the Needolin."

A player in the room who gets Needolin this way also gets the game's own screen (`AbilityScreen.cs`): once, when nothing is in the
way (playing, on the ground, no menu, message, cutscene, memory, spectating or boss fight), in the boss room not before
the 10 s the binder's own screen needs, and it closes by itself after 60 s. The screen's prefab is only loaded with
rooms that give an ability; a player who never was in one gets the chat line and the screen waits (not saved).

## Everybody in the room goes into the memory

Widow's bind and the First Sinner's bind end in a memory that the game gives to the binder only. `MemoryTogether.cs`:
who is in the room when the bind starts loads the memory when the binder leaves for it, and the cutscene at the end of
the memory starts for all of them when one reaches it, so they come out together with the ability. The others are put
beside the thing that ends it: the cutscene is there, and the camera stays with the hero. Who comes later or is
elsewhere gets it by the sharing above. If the binder's game ends during the bind, the others stay in the room. At
the First Sinner a player whose own bind prompt is open binds along, so the game itself takes them in. A player who has
the reward already stays in the room when somebody who came late binds.

## Bench and body while another player binds

* `BindSequence.cs`: on the players who do not bind, the benches of Belltown_Shrine are blocked from the death until the
  binder is back in the room (plus 8 s to wake up).
* The room of the others was loaded for the fight, and only the memory loads it anew, for the binder alone (gates,
  camera lock, darkness stayed). 2 s after the binder left the scene or the game, their gates open and the room is loaded
  again with the hero where it stands. A player who is dead or in a menu gets it once they can move. A player who entered
  during the bind does it when somebody leaves, or 60 s after the defeat.
* A player who takes the room over after the binder left does not show the body of Widow again (`Entity.MakeHost`).

## Pinstress

Any player of the room can accept the duel (`BossStarterTable.TalkIntros`): the scene host's boss starts, and the
talk of the others goes where the accepter's is. A duel that ends without a winner ends its record once she sleeps
again, so it can be accepted once more. Each game keeps her drawn as its own talk script stands her, sits her or lays
her down.

Only the accepter's talk script hears that the duel ended; for the others she stays in `Snow Sleep`
(`PinstressDuel.cs`). Who saw her stand and fall in Peak_07 has her talk script put into `Set Battle Ended` 8 s later,
and again on coming back while their quest is open (kept in memory only, not across a restart of the game). Talking to
her then runs the game's own end: quest ended, reward given, once per save.

## Wishes of a boss that others killed

Quests are personal (`QuestCompletionData`), a boss's death is world state. Rule: **a player who accepted the wish gets
it ended** once the boss's flag is in their PlayerData (live, or on joining), in the room or not (`WishCredit.cs`,
`wish_credited`). Chosen over bringing the boss back for one player: that would undo the shared kill. A wish that was not
accepted is never touched; accepting it later ends it at once.

| wish | how the game ends it | player who did not run that script |
| --- | --- | --- |
| Tormented Trobbio | `EndQuest` in the corpse script (`Complete Quest`), no board or NPC | credited (flag `defeatedTormentedTrobbio`) |
| The Threadspun Town (Widow, main quest) | `EndQuest` at the end of the bind | credited (`spinnerDefeated`), after leaving the shrine and memory |
| Pinstress Battle | talk to her after the duel | `PinstressDuel.cs`; absent players still have their own duel |
| Song Knight (Second Sentinel) | talk with the dying knight (`TryEndQuest`, then Reserve Bind) | credited (`defeatedSongChevalierBoss`) after leaving Hang_07/17b; Reserve Bind is a shared reward |
| Rock Rollers (three items) | each roller drops one in each game (`PersistentEnemyItemDrop`), gone with the room | missing items given for the dead rollers (`wish_item_credited`) |
| Ant Trapper (one item) | item of the boss room | missing item given (`defeatedAntTrapper`) after leaving the room |
| Beastfly Hunt, Broodmother Hunt, Skull King | boss remains, handed in at a board | the room keeps a pickup for who comes later (scene data) |
| Giant Gull Hunt | boss remains | shared reward `item:Giant Gull Remains` |

Garmond Black Threaded needs nothing: it ends at the memento in "Garmond Defeated Scene", shown by the shared flag.
Not checked yet: the other main quests.

## Phantom: the final parry

Only the scene host runs the boss. While its script waits in `Parry Ready`, the others in the room get the reminder and
a chat line; a Quick Cast press of any of them is given to the boss (`FinalParry.cs`, `ArenaDataKind.FinalParry`). The
boss keeps its own 1.5 s limit (in slowed time).

## 2. Binder hero animation

Reading the code, the hero clip hook (`AnimationManager.OnSpriteAnimatorWarpClipToLocalTime`) and the position update
(`ClientManager.OnHeroControllerUpdate`) do not depend on relinquished control or cutscenes, so those are not the cause.
Candidates: clips that are not in `ClipEnumNames`, clips with another wrap mode than Loop/LoopSection/Once (dropped), or
clips of a library the remote player object does not have. Instrumented:

* `hero_anim_unmapped`: `clip`, `reason` (`not_mapped`|`wrap_mode`), `wrapMode`, `frames`, `count`, `relinquished`,
  `scene`; once per clip and reason, then every 50th time. Run the bind and read the clip names, then add them to the
  `AnimationClip` enum and `ClipEnumNames`.
* Receiving side: a clip missing in the player's libraries is now searched in every loaded `tk2dSpriteAnimation`
  (`hero_anim_clip_fallback`); if none has it, `hero_anim_clip_missing`.

Existing mapping already has Needolin (Prompted) clips, `Bind*`, `Collect*`, `Weaver Pray*`; no bind-specific clip of
this sequence could be identified from game code (the clips live in assets/FSMs), hence the events.

## 3. Dying boss stays visible, 4. no duplicate interaction

Cause (hypothesis, by code reading): a special death boss dies for real when its FSM calls `Die(override)`; the client
copy then ran `Die` and its `EnemyDeathEffects` ended the copy, while on the host the sequence continues either in the
host object itself (death effects do not disable it) or in the corpse that the death effects emitted (the corpse prefab
runs the bind FSM and prompt). `HealthManagerComponent` now sends a **follow mode** byte with the Death packet (bosses
only, `BossRegistry`):

* `object`: the host object is still active after `Die` (not Destroy/Recycle death type): the client copy is not killed,
  the normal entity sync (active, position, animation, children) mirrors it until the host ends it;
* `corpse`: the emitted host corpse is active and contains an `InteractableBase` or a PlayMaker FSM: the client corpse is
  frozen (its FSMs and interactables are disabled) and mirrors the host corpse (position, facing, first 16 child
  active flags, up to 4 animator clips) at 10 Hz while it changes, at most 300 s;
* `none`: unchanged.

Death payload kinds are now a byte (0 death, 1 revive, 2 corpse state). Events: `boss_death_follow` (host: `mode`,
`corpse`, `corpseInteraction`), `boss_death_follow_applied` (client), `boss_interaction_blocked`.

Interactions: while a follow is active a scene client blocks `InteractableBase.Activate` of the interactables on the
dying boss or its corpse for 300 s (`BossDeathTracker`, hook in `GamePatcher`), so only the scene host gets the prompt.
Not covered: a prompt that is not an `InteractableBase` (a plain FSM waiting for a button) on a scene object; client
FSMs of the boss never run (its Host copy is inactive on clients), so only objects spawned by client side death
effects or event broadcasts could produce one.

## Silk Hearts

A player only has a number of hearts (`silkRegenMax`), so there is no list of who got which. Rule (`SilkHearts.cs`): a
player has as many as heart bosses are beaten, in the world or in their own save before the world was applied. Fewer:
the catch-up adds one (`silk_heart_added shared=true`), but not in a room of a heart boss, in a heart memory or while
the hero is not in control: Bell Beast leaves a heart for every player, who should take it themselves. A heart of the game that would be one too many is
left out (`silk_heart_already_owned`). Never sent over the network.

The heart in the room of the boss: the room FSM of The Unravelled and Lace only switches it on for the scene host, which
repeats a room message while its heart is there; the others switch on their own (`SilkHeartOfferSync.cs`), so each takes
it with their own memory, as with Bell Beast. Leaving without taking it gives the heart by the catch-up, not the memory.

## Room objects that start a fight or give the reward

`BossStarterGuard` (table `BossStarterTable`): the First Sinner shrine can only be used by the scene host, by nobody
once the fight started (record `ArenaDataKind.FightStarted`, kept by the server while the room is occupied) or the boss
is defeated; other players get the room break-out from their own FSM. The reward NPC is off for a player who has the
ability; while the NPC can still be used in this room (`Boss Scene` active) the catch-up waits, so the game's own
memory is not skipped by a grant. A player held in such an intro for 20 s gets control back.

## What needs live verification

1. Widow: does the client copy stay now, which `boss_death_follow.mode` is logged, is the mirrored corpse correct.
2. `hero_anim_unmapped` names during the bind; do they explain the floating binder.
3. `boss_reward_candidate` lines of the Widow window: which fields turned on (`hasNeedolin` expected), anything else.
4. Needolin on the other player without the popup: is the ability usable at once, inventory marker, tutorial.
5. Join catch-up with a fresh save into a world where `spinnerDefeated` is set.
6. Whether the bind prompt on a client is an `InteractableBase` (`boss_interaction_blocked`).

## Harness probes to complete the table

For every boss with a reward in the guides: snapshot PlayerData bool/int fields, Tools, Crests, Collectables before and
after the kill and bind, with the scene host `boss_reward_candidate` events; dump the FSM actions (`SetPlayerDataBool`,
`SetPlayerDataInt`, `GetToolItem`/`GiveItem`/`AddCollectable` style actions, `PowerUpGetMsg` spawns) in the boss death
and bind states and the corpse prefab FSMs. Then set `enabled: true` in the config folder copy of the table.
