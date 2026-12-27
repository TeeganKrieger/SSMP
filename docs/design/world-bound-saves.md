# World-bound saves (design recommendation)

Status: **decided by the project owner on 2026-12-24, being built.** Replaces the save part of
`own-saves-world-sync.md` (own save per player plus merge-back). Still valid from that document: the world/personal
classification (`save-field-classes.json`, `save-item-classes.csv`), the host-authoritative live sync, bench resets of
semi-persistent items, and `boss-rewards.md`. Quest handling: see `quest-audit.md`.

## 1. The design in plain words

A multiplayer world is **one file, `save.json`**, holding the shared world and the character of every player who has
joined it. The server (an in-game host or the standalone server) is the authority. Every player who joins gets a full
copy (the **mirror**), so anyone can host that world later. A character belongs to exactly one world. Nothing from a
world is ever merged into a player's single-player save; multiplayer and single-player saves are fully separate. A
copy can leave a world only through an explicit **Import from Multiplayer** into an empty single-player slot.

This matches how the game itself saves (one world + one character per file) and removes the merge of two worlds,
which caused the save problems that rules could not fix (a guest past an act boss that is alive at home, one save
visited by two hosts, a guest's story drifting from the host's).

### Why the other options lost

| Option | Why not |
|---|---|
| A. Own saves merged with the host's world (today) | The guest save mixes two worlds; the act-boss and two-host cases have no consistent answer, every new flag needs a merge rule. |
| B. Server holds everything, no copies | One disk holds everyone's progress; players own nothing. |
| C. World on server, portable character on each PC | Silksong items and abilities only make sense with the story that produced them; one character in two worlds mismatches, and allows collecting in one world for another. |
| D. B plus export/import | Import of an advanced character brings the C mismatch back; still a single copy. |
| E. Today with a save per server on each PC | Still merges; only the two-host case is fixed. |

## 2. Rules

### Data

```
save.json
  meta:       worldId (stable for every copy), name ("Playthrough with Jax"), saveCounter, formatVersion,
              created, lastPlayed, act, players [{username, lastSeen, act/progress summary}]
  world:      world values only (classification "world"), stored as changes from a new game
  characters: { <characterId>: { name, createdBy, lastPlayedBy, lastPlayed, summary,
                                 save: the character's complete game save (as the game serialises it) } }
```

* **World** is stored as *changes since a new game*, so a standalone server can create a brand-new world (an empty
  `world`) without game files; each player's game fills in the defaults.
* **Characters** are stored as the game's own complete save, not field by field. When it is loaded, the world is laid
  over it exactly as today (`ApplyHostWorld`). This avoids encoding every personal type and covers the 194 PlayerData
  fields that are not in `save-data.json`.

| Data | Lives in | Written by | Saved when | Conflict |
|---|---|---|---|---|
| World | `save.json` on the server; mirror on every player | Server only, from the live sync (room authority player reports) | On change (debounced) and at every bench save of any player | Server wins |
| Character | `save.json` on the server; mirror + local cache slot on the player | That player's game; the server only adds granted rewards | Every time that player's game saves (upload of the whole save) | Server copy wins; a reconnect upload is accepted if it builds on the server's saveCounter |
| Boss-direct rewards, NPC story items | The character | Granted on next join (or live if online) | With the character | n/a |
| Ground pickups | The character | Picked up manually by each player | With the character | n/a |
| Backups | Server: temp file + rename, last 5 + one per day; every mirror | Server | Every world save | n/a |

### Identity: the player picks a character (owner, 2026-12-24, replaces "username = character")

A character has its own ID and a name; the username is only what others see online.

1. The joiner connects. The server sends the list of the world's characters (no limit): name, last played by, last
   played, progress (health, play time, area), in use or not.
2. The joiner picks one or creates a new one (name field, filled in with the username). The character this player used
   last in this world is selected already (remembered on the PC per world ID).
3. A character that is in use cannot be picked; the server decides, also when two players pick at the same moment.
   Picking a character that somebody else played last asks first: "Last played by Jax. Continue?"
4. Only then the server sends the character's save and the player's game loads.

The host picks from the same list after choosing the world, and the import into single player uses it too. Host only:
rename and delete a character. The server still refuses a username that is already online.

### Mirrors and the newer copy

* The worldId is the same for every copy of a world; "newer" means a higher `saveCounter`, never a clock time.
* The player who hosts decides: the save they select is used, whatever its counter. Picking the furthest progress is
  the players' job.
* A joiner whose own copy of that world is newer than the server's sees: *"The server you are connecting to has an
  older version of a save file you have. Your newer save will be preserved."* Their newer copy is kept, and the
  server's older copy is stored as a second, separately labelled entry of the same world. A mirror that is further
  along is never overwritten. Only the newest copy on the joiner's PC counts for this notice.
* **The own character of a joiner goes on.** Often the only thing newer in a joiner's copy is their own character: they
  hosted and went on alone for a minute after the others had left. A joiner whose newest copy has something the server's
  lacks offers it before picking a character (`CopyOffer`), and `WorldMerge` decides:
  * A copy has parts: the world part (values, boss rewards, quests) and each character. Each part carries the save that
    last changed it (`version` = line of copies + counter), each copy the last save it knows of every line (`hosts`). If
    the other copy knows a part's last change, the part has not changed since the two went apart. `savedAt`, `savedBy` and
    `ownSince` alone cannot tell: two copies reach the same number with different contents.
  * Taken is only the character last played by the joining player (`savedBy`), if the server's version is the one it was
    made from and nobody is playing it. Before, the server's file goes to its backups.
  * The world part is never taken: the save the host selects is used. If the world part or anybody else's character is
    newer in the joiner's copy, or the own character was changed on both sides, nothing at all is taken and the two are a
    fork as above. All or nothing, so that what a player has and what is gone from the world always fit together.
  * The name of the server's copy counts. A character deleted on the server stays deleted.
  * A line of copies is one folder on one computer (`line.txt` in it, not sent). A folder that was copied, or in which an
    older state was put back, starts a new line, so no number ever stands for two different saves. In saves from before,
    `hosts` has computers and the parts have no version; there only the very same save or content counts as known.
  * **Open question for the owner:** should the world part (and the characters of others) be taken too if only the joiner's
    copy went on with it? It would leave a fork only where both sides changed the same part, but friends who go back to an
    older copy on purpose could be pushed forward by the first joiner with the newer one. Built and tested, but off
    (`ServerWorldManager.TakesWorldOfJoiners`); on, it still does nothing if the host has a newer copy and chose the older.
* Several copies of a world in the list: the one played last **on this PC** is on top and marked "Newest", the others
  "Older copy" (a world with one copy has no mark). A copy of which another has everything and more is never the newest.
  Hosting an older one asks once, with No selected. The time is written on this PC (`played-here.txt` in the folder of
  the world, not part of what is sent), as `lastPlayed` in the world comes from the clock of whoever served it.
* `saveCounter` only goes up for a save with progress (`SaveProgress`). The game also saves on quitting; if only play
  time and the random bystanders of a rest changed, the file is written but the copy stays equal to those of the players
  who left before. Everything that is not on the list of such fields counts as progress: rosaries, tools, bench, silk,
  opened objects, quests, and what a rest starts once.
* Multiplayer saves are a list on the PC, not fixed slots.

### Story and cutscenes

* Story (acts, act-gate bosses) is world. A fresh character joining an Act 3 world simply is in Act 3.
* Missed cutscenes are **not replayed** for anyone (joiners and players online elsewhere); a message is enough.
  Side effects of a story cutscene on personal data (items given/taken) must still be applied silently (to audit).
* Replaced/removed: `WorldMerge`, `FinalizeWorld`, boss groups "counts for own", `Act2OwnData`/`Act3OwnData`,
  `OwedOpening`/`StoryWake`, "only bosses beaten during the visit".

### Characters

* Fresh characters only, for hosts and guests. No import of existing characters.
* A new character gets all boss-direct rewards and NPC story items of the world on join; anything that can be
  picked up must be picked up.
* Steel Soul is not supported in multiplayer at first.

### UI

* Single-player slot selection is unchanged, except for one added choice below an empty slot (see the import).
* Multiplayer: **host first, then select or create a save** from a list showing name, players who joined, act, last
  played. Rename and delete (delete removes only the local copy).
* Joiners never pick a save; the server provides it.
* **Import from Multiplayer** stands on the game's own save selection, below the selected slot if that one is empty:
  world, character, one question, then the character is copied into the slot. The multiplayer character stays as it is,
  and the copy never comes back.
  * **A single-player save can never be replaced**, not even after a question. A slot is empty only if the game shows it
    as empty (not loading, damaged or incompatible) *and* nothing of it is on disk in the real single-player folder:
    `userN.dat`, its backups `userN.dat.bak*`, `.del` and `.new`, saves of older versions `userN_*.dat`, any other name
    beginning with `userN`, restore points in `Restore_PointsN`. A folder that cannot be read counts as used.
  * This is checked when the choice is offered, when it is pressed and again right before the file gets its name. The
    save is written to a temporary file first; its move to `userN.dat` fails if there is a file. `EmptySlot` is the only
    code that writes there.
  * The game's own "Clear Save" leaves the backups `userN.dat.bak*` behind, so a cleared slot gets no choice until the
    player moves those files elsewhere. A line in the place of the choice says so; it is only a text and cannot be
    selected. It is not shown if the folder cannot be read.
  * The game's slots are only read. After an import the game reads that slot again (`SaveSlotButton.ResetButton`). The
    save folder is not switched.
* Standalone server: the save is chosen in its text config (later in its UI); it can create a new world itself.

## Story items of NPCs: the list

Given to everybody by the way of the boss rewards (`boss-rewards.json`, flags `story:<field>`, or as a reward of a
shared quest in `quests.json`). Sources: the field map of 588 scenes, the quest assets, the decompiled code and script
dumps of the NPCs (24 Dec 2026).

| Item | Giver | Proof that it was had | How sure | State |
|---|---|---|---|---|
| Needle Strike | Pinstress (Room_Pinstress) | own `hasChargeSlash` | script dump | shared |
| Conductor's / Vaultkeeper's Melody | Hang_12, Library_08 | own `HasMelody*` (set by the sub quest their talk gives) | script dump | shared |
| Architect's Melody | Under_17 | own `HasMelodyArchitect` | scene data; his giving script was not found | shared |
| Elegy of the Deep | Snail Shamans (Tut_04) | wish "Spell Seeker" (`hasNeedolinMemoryPowerup`) | script dump | shared |
| Silk Soar | shrine in Abyss_08 | wish "Return to Pharloom" (`hasSuperJump`) | scene data, code | shared |
| Hero's Memento | dying Garmond (Coral_33) | item `Memento Garmond`, held or on the desk | script dump | shared |
| Dock Key (Diving Bell) | Ballow (Dock_12) | `BallowGivenKey`, which stays when the key is used | script dump | shared |
| Hornet Statuette | Flick, after the wish "An Icon of Hope" (Bonetown) | `fixerStatueConvo`, which stays when it is broken | script dump, code | shared |
| Spool Fragment | Sherma, at the end of "Balm for the Wounded" (Ward_09) | the number of pieces (`SpoolPiece`) | script dump, code | shared |
| Bedroom Key, Reelbug Memento, Lava Lure | Bay Mansion attendant | `BayMansionAttendantGave*`, `hasLavaLure` | script dump | personal: they hang on the player's own number of reelbugs |
| Bay flag | Bay greeter (Bay_01, "Hermit Man") | `bayTownGreeter_gaveFlag` | what is handed over is not known | open, off |
| Pale Oil (wish "Flea Games") | the closing celebration's pinata in Aqueduct_05 | the pickup's own persistent bool | script and component dump | each player's own celebration; the festival itself is the world's |
| Everbloom (wish of the fifth act 3 heart) | in no script dumped, the memory rooms were not loaded | | | open, off |
| Seafarer Crest and its evolution | shrine | | the grant alone would leave the shrine's state unset | open, off |

The spool fragment needs no record of its own: every piece a character can have leaves a mark (thirteen lie in the
world, four are bought, one is this wish's; `PlayerDataFixer.FixSilkSpools` counts them), so a character with the wish
completed and no more pieces than its other marks has not had it. The reward waits in Ward_09, where Sherma may still
hand it over, and in the rooms with a piece in them, whose mark is written on leaving. The statuette waits in Bonetown,
where Flick's script has already read the flag.

Left to each player: shop goods, pickups (slab keys, ward keys, fort keys), prizes of games and collections (flea games
memento, Nuu's memento, Boatbug game, the Mansion's rewards) and what is part of a personal wish (Drifter's Cloak,
mandrake).

**The Architect** leaves with his shop only for a player who has himself bought from it: his script asks for the three
tools (Cogwork Saw, Brolly Spike, Scuttlebrace), the tool kit, the Toolmaster crest and his melody, all from the own
save, and only then sets the own `ArchitectWillLeave`; `ArchitectLeft` follows from that on the next transition outside
Under_17. Neither is shared between players. So a melody that was given to a player changes nothing for his shop, and no
rule is needed.

Decisions of the owner, 24 Dec 2026:

* **Needle Strike is learned by everyone together.**
* **Prizes of minigames and collections stay personal.**

Needle Strike in the game: her lesson sets `hasChargeSlash`, `InvNailHasNew` and `InvPaneHasNew`, no wish and no
other progress (script dump: no price and no item). For a player
who was given it, her room goes by the same field as after a lesson, and the game derives the rest from it on the next
transitions (`pinstressStoppedResting`, `pinstressInsideSitting`, in Act 3 `pinstressQuestReady`, which leads to her
wish "Fatal Resolve"). Not tested live.

## World values and the scene host (#310)

The 86 PlayerData values with merge `session` (74 of the class table and, set in code, eleven more shared rolls, plus
the Bell Beast's place) were only sent by a player who is scene host at that moment. A change is
noticed once, so one that was held back (often because the role is not determined yet while a room loads, which is when
`GameManager.TimePasses` writes) was lost. No PlayerData value asks for the scene role any more; persistent room items
still do, both games are in their room and their progress always passes.

| Values | Who writes them | Who may change the world's |
|---|---|---|
| `FastTravelNPCLocation` | one player's act: calling or riding the Bell Beast, teleporting | anybody (`free`) |
| the twelve shared rolls (`skullKingWillInvade`, crowds, ...) | every game rolls for itself | the hosting player, as before |
| the other 73: battles done, enemies returned, ambushes, woken bosses (bools) | room scripts and `TimePasses` of each game | the hosting player in both directions; everybody else only sets them (as before) |

The 73: `ant04_battleCompleted`, `ant04_enemiesReturn`, `ant21_ExtraBattleAdded`, `ant21_InitBattleCompleted`,
`aspid06_battleComplete`, `aspid06_cloverStagsReturned`, `aspid07_cloverStagsReturned`, `aspid_04b_battleCompleted`,
`aspid_04b_wildlifeReturned`, `bellCentipedeAppeared`, `boneEastJailerClearedOut`, `citadelWoken`,
`citadel_encounteredFencers`, `cloverDancerRegrowth`, `cog7_automatonRepairing`, `cog7_automatonRepairingComplete`,
`cog7_automaton_defeated`, `collectorEggsHatched`, `completedGrandStageBattle`, `completedGreymoor17Battle`,
`completedLibraryAcolyteBattle`, `completedLibraryEntryBattle`, `coral19_clearedOut`,
`coralDrillerSoloEnemiesReturned`, `coralDrillerSoloReady`, `coralKingHeartAppeared`, `creaturesReturnedToBone10`, `docksBomberAmbush`, `dust01_battleCompleted`,
`dust01_returnReady`, `dust03_battleCompleted`, `dust03_returnReady`, `dust05EnemyClearedOut`,
`encounteredLibraryEntryBattle`, `flowerQueenHeartAppeared`, `greymoor05_clearedOut`, `greymoor_04_battleCompleted`,
`greymoor_05_centipedeArrives`, `hang04Battle`, `hunterInfestationBoneForest`, `laceCorpseAddedEffects`,
`lavaSpittersEmerge`, `libraryStatueWoken`, `library_14_ambush`, `roachkeeperChefCorpsePrepared`,
`scholarAmbushReady`, `shakraAidForumBattle`, `shellwood14_ambushed`, `shellwoodSlabflyDefeated`,
`silkFarmAbyssCoresCleared`, `silkFarmBattle1_complete`, `skullKingAwake`, `skullKingInvaded`,
`slab_cloak_battle_completed`, `slab_cloak_battle_encountered`, `song05MarchGroupReady`, `song_04_battleCompleted`,
`song_17_clearedOut`, `splinterQueenSproutGrewLarge`, `swampMuckmanTallInvades`, `thievesReturnedToShadow28`,
`tinyBroodMotherAppeared`, `under07_battleCompleted`, `under07_heavyWorkerReturned`, `wardWoken`,
`wisp02_enemiesReturned`, `wokeMossEvolver`, `wokeSongChevalier`, `enemiesReturnedToBay_Cave_08`,
`bayFort08_battleCompleted`, `Bay_Fort_04_completedBattle`, `Bay_Fort_04_enemiesReturned`,
`bayCrashedAirshipBattleCompleted`.

`crashingIntoGreymoor` and `crashedIntoGreymoor` are personal since 2026-12-27: every hero crashes into Greymoor herself.
Shared, they launched the next player from Bone_East_11 into a room that no longer caught her (#493).

The twelve rolls are `SaveDataMapping.SharedRolls`.

A guest's own transition can still set one of these (an "enemies returned" from the guest's own conditions): that is
progress and passes, as before. Only the hosting player can take one back (the resets of `greymoor05_clearedOut`,
`coral19_clearedOut`, `song_17_clearedOut`, the Cogwork repair cycle). Nothing received is sent back, so there is no
echo. A dedicated server has no hosting player, so there nobody takes one back.

**The Bell Beast** has one place. A station reads it once, as its room loads: whoever stands in a room keeps what that
room shows (a beast that was called away stays ridable until the room is loaded again), and a call works everywhere. The
station a player rides to plays her arrival only if the place is still that one, so a place from another player waits
until the own ride is over (`BeastPlace`). Two calls at the very same moment can leave two games with each other's place
until the next call or ride.

## 3. The five cases

| Case | Result |
|---|---|
| Two friends start fresh and only play together | One world, two characters, no merging. |
| The host plays alone in between | The shared world moves on; the guest joins the newer world and gets the missed boss rewards and story items. |
| A guest joins two different hosts | Two worlds, two separate characters. |
| A newcomer visits an Act 3 world | Fresh character in Act 3, rewards granted, no cutscene replay; must pick up what can be picked up. |
| The host quits for good after 40 hours | Anyone hosts from their mirror; nothing is lost. |

## 4. Existing saves and going back

* Our current multiplayer test saves are converted once: the host's multiplayer slot becomes `world` + the host's
  character; each guest's multiplayer slot becomes their character in that world. (Only the dev team has the mod.)
* Single-player saves are never touched. The new design uses a new folder; the old multiplayer folder is left as it
  is, so an older mod build can still use it. Any character can also be imported into an empty single-player slot.

## 5. Plan

Build order (play test only after everything is built):

1. `save.json` format, storage, temp-file write and backups (shared by game and standalone).
2. Guests: upload own save on every game save; on join build a cache slot from the server's copy (or a new game),
   load it, lay the world over it; remove merge-back. Character list on join, with its UI. No more cutscene replay. NPC
   story items on join.
3. Host as a character: the world comes from `save.json`, not from the host's slot.
4. Mirrors (send on join and at save points, newer-copy rule), the multiplayer save list UI, import into single player.
5. Standalone server: new world, config, saving to disk.
6. Convert our test saves, adapt the test harness (slot selection, boss-test worlds via a dev-only tool), retest.

Rough estimate from reading the code: about 8-11 working days including testing. Already there: `ServerSaveData` /
`ModSaveFile` hold world + per-player data, the world ID (`SaveUpdate.WorldIdIndex`), chunked transfer for large
payloads (`ChunkAddonPacketBuilder`), the world overlay on join, the standalone save code (commented out in
`ConsoleServerManager`).

## 6. Open questions and the biggest risk

* **Biggest risk:** quests and personal items that become impossible once the shared world has moved on (NPC gone,
  quest vanished after an act change), and quests whose completion changes the shared world. See `quest-audit.md`.
* Whether some or all quest progress should be shared (owner's idea; may need rebalancing and new mechanics).
* Which story cutscenes change personal data (they must still apply when the scene is skipped).
* Size of a character save and of the full mirror (send on join and at save points only).
