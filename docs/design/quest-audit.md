# Quest audit for world-bound saves (2026-12-24)

Status: **five-group split decided by the owner on 2026-12-24 (see section 6), not built.** Context: `world-bound-saves.md` (one world, one character
per player, fresh characters only, boss-direct rewards and NPC story items granted on join, pickups manual). The
owner asked whether quest progress should be shared and what each quest needs.

Sources (raw data, keep for reference):

* `data-exports/quests-game.json` + `quests-game-notes.md`: all **101 quest assets** of the game's master quest list
  (23 main quests, 78 wishes), read live from game 1.1.33502 and the decompiled code: targets, rewards in the asset,
  conditions, chains, PlayerData the code reads/writes, how the mod classifies those fields.
* `data-exports/quests-wiki.md`: public guides (21 main quests, 53 base wishes, 10 DLC wishes): givers, rewards,
  missables, world effects, choices. Wikis refused automated reading; marked uncertain cells as `?`.

Gaps: quest givers and rewards handed out by scene FSMs (all main quests, "Pre" steps) are not in the assets; only
the Songclave board was read; the field classes were built for game 1.1.33404. Everything marked *(test)* must be
confirmed in game.

## 1. How quests work in the save

* All quest state is personal today: `PlayerData.QuestCompletionData` (per quest: seen, accepted, count, completed,
  ever completed), `QuestRumourData`, `BelltownCouriersGenericQuests`, plus ~65 `...Offered` NPC dialogue flags.
* Completing a quest does **not** give the reward; the NPC or board FSM does. Progress is read from the inventory,
  wallet, PlayerData or a kill counter.
* `GameManager.TimePasses` derives PlayerData from the player's own quest state, e.g. town upgrades
  (`enclaveLevel`, `BelltownHouseState`, `boneBottomAddition_RagLine`, `enclaveAddition_*`), NPC positions
  (`garmondInEnclave`, `sherma*`, `songChevalier*`, `SethNpcLocation`) and five **world** fields
  (`fixerBridgeConstructed`, `fixerStatueConstructed`, `tinyBroodMotherAppeared`,
  `bone03_openedTrapdoorForRockRoller`, `skullKingWillInvade`).
* `GameManager.StartAct3` changes personal quest data: resets unfinished Garb of the Pilgrims, Terrible Tyrant,
  Roach Guts, Volatile Flintbeetles and converts their items; force-completes Grand Gate and Soul Snare; breaks
  carried deliveries.

## 2. Findings that matter regardless of what we decide

1. **Towns look different per player today.** Songclave's level, Bellhart's rebuild, Bone Bottom's additions and
   several NPC positions are classed personal, because they are derived from personal quests. Two players in
   Songclave can see two different towns, against the rule "two players in one room see the same place".
2. **Act 3 must be applied to every character, not only to the player who triggers it.** The `StartAct3` changes
   above run once on the triggering game. A character who was offline, or who joins an Act 3 world fresh, must get
   them on join. This belongs with "apply cutscene side effects silently" in `world-bound-saves.md`.
3. **Quest-gated spawns break sync.** Some enemies and NPCs exist only if the *local* player has accepted the quest
   (Volatile Flintbeetles, Shakra in Bilewater, Pilgrim Shawl drops, likely the hunt bosses). The room's scene host
   decides what exists; if the host has not accepted the quest, the others see nothing to fight *(test)*.
4. **Unique targets.** Hunts that count one-off world objects (Dark Hearts: 12 Void Masses; Flintbeetles; enemy kill
   flags are world) cannot be finished by the second player once the first has done them *(test)*.
5. **The Act 3 gate is personal.** Silk and Soul needs 17 personal wish points plus six required wishes. Only a
   player who meets it can start Soul Snare. Acceptable (anyone may trigger the act for the world) but worth stating.
6. **Good news on missables:** the game itself moves most Act 3 losses elsewhere (Memory Locket to Survivor's Camp,
   Tacks in the hut, Broodfeast becomes Runtfeast). Only rosary rewards are really lost for an Act 3 newcomer.

## 3. Proposal: share by what the quest changes, not all quests

Sharing every quest would let players split up and finish each other's hunts and gathers, which hands out tools,
crests and Drifter's Cloak for free and breaks the "no collecting for each other" rule. Keeping every quest personal
leaves towns and NPCs different per player (finding 1). Proposal, in five groups:

| Group | Quest progress | Completion | Rewards |
|---|---|---|---|
| **A. Main story** | World (one log for all) | World | Story/boss-direct rewards granted to all (existing rule); rewards still lying in the world stay pickups *(test each)* |
| **B. Community donations** | World, **pooled**: any player can donate, contributions add up | World | Given to all (granted on join) |
| **C. NPC rescue / relocation / world change** | World: anyone can do the steps | World, done once for everyone | Given to all (granted on join) |
| **D. Boss hunts** | Personal acceptance, boss kill is world | Personal turn-in | Boss trophy granted to everyone (boss-direct); quest reward on personal turn-in |
| **E. Personal collection** | Personal (as today) | Personal | Personal; must be done by each player |

Plus two cross-cutting rules: **quest-gated spawns appear if any player in the room has the quest active**, and
**unique world targets count for everyone** (credit all players' counters).

### A. Main story (23 assets) - world

The Great Citadel; The Threadspun Town (Needolin, already a boss reward); Grand Gate; Silent Halls; Pharloom's Crown
(+ Melodies, Lift); Pale Monarch; Soul Snare; After the Fall; Awaiting the End; Beast in the Bells (Beastling Call);
The Dark Below (+ Diving Bell Pt1-3); Return to Pharloom (Silk Soar); Spell Seeker (Elegy of the Deep); The Old Hearts
(Everbloom; choice of 3 of 4 hearts); Last Dive; DLC: Strength of the Sea Pt1-3 (Seafarer Crest).

* Needed: share the main-quest keys of `QuestCompletionData` as world.
* Per reward decide grant vs pickup *(test)*: Beastling Call, Silk Soar, Elegy, Everbloom, Seafarer Crest. Rule: if
  the source is still reachable for a second player, it stays a pickup; if it is a one-off scene, grant it.

### B. Community donations (10 assets) - world, pooled

Bone Bottom Repairs; A Lifesaving Bridge; An Icon of Hope (Hornet Statuette from Flick); Restoration of Bellhart;
Bellhart's Glory (Bellhome Key, player house); Building Up Songclave; Strengthening Songclave; Mercy for the Scoured
(DLC); Rebuilding the Bay (DLC, seems unobtainable).

* New mechanic: a shared donation counter on the server; the board shows the pooled total.
* Reclassify the derived town fields to world: `enclaveLevel`, `enclaveDonation2_Available`, `BelltownHouseState`,
  `boneBottomAddition_RagLine`, `enclaveAddition_CloakLine`, `enclaveAddition_PinRack` (and check the Bay's).
* The player house (Bellhome) becomes one shared house *(decide)*.

### C. NPC rescue / relocation / world change (about 20 assets) - world

The Wandering Merchant; The Lost Merchant; My Missing Courier; My Missing Brother; Balm for the Wounded (Spool
Fragment; Whiteward door); The Lost Fleas (+ Pre; Flea Brew; caravan moves; fleas are world objects); Ecstasy of the
End (+ Pre; Pale Oil; festival); Final Audience (Reserve Bind; Sentinel roams); Hero's Call (Hero's Memento; Garmond's
story ends); Trail's End (Throwing Ring; Shakra appears/moves); The Forgotten Sea (+ Pre, Pt2; Bay shortcut); Bugs
Adrift (boat route); Sea of Sorrow (+ Pre, 2, Final; Evolved Seafarer Crest, Bay raid); Queen's Egg (one-time delivery,
changes the Silkeater nest); Crawbug Clearing (+ Pre; Crafting Kit; scarecrow - the 25 Ragpelts could stay personal,
see question 3).

* Needed: share these quest keys and their NPC fields as world (`garmondInEnclave`, `sherma*`, `songChevalier*`,
  `SethNpcLocation`, courier/merchant location flags).
* Reward table: who receives what when the world completes the quest (granted on join, like boss rewards).

### D. Boss hunts (9 assets) - boss world, turn-in personal

The Terrible Tyrant (Crown Fragment); Savage Beastfly (Horn Fragment, Mask Shard); The Wailing Mother (Broodmother's
Eye); The Hidden Hunter (Grass Doll, Mask Shard); Abersham the Insatiable (+ Pre; Groll Plume); Pain, Anguish and
Misery (Dark Mirror); Fatal Resolve (+ Pre; Pin Badge). (A Vassal Lost x2: Steel Soul only, not supported.)

* The trophy is boss-direct, so everyone gets it (existing rule); each player turns in for the reward.
* Some hunt bosses only appear once the quest is accepted *(test)*: covered by the "any player has it active" rule.
* Later accepters (tested 2026-12-27): once a hunt's boss is beaten in the world it stays beaten, and whoever accepts
  the wish afterwards finds the trophy lying there, one for each player, to take by hand (Terrible Tyrant, The Wailing
  Mother, Savage Beastfly). In the Beastfly's arena a player without the wish who stands there with somebody who has
  it sees the trophy too and can take it: both have the same room on purpose.

### E. Personal collection (about 39 assets) - unchanged

Garb of the Pilgrims; Berry Picking (+ Pre); Silver Bells; Volatile Flintbeetles; Flexile Spines (Drifter's Cloak);
Bugs of Pharloom; Rite of the Pollip; Alchemist's Assistant; Advanced Alchemy; Roach Guts; Fine Pins; Cloaks of the
Choir; Broodfeast; Runtfeast; Great Taste of Pharloom; Egg Gathering; Retrieve Squib Jigs; Reeler's Rite; Dark Hearts;
Fastest in Pharloom (+ Pre); Passing of the Age; Pinmaster's Oil; Infestation Operation; Rite of Rebirth (curse);
Silk and Soul (+ Pre); the courier deliveries (Bone Bottom, Pilgrim's Rest, Songclave, Fleatopia, Bay, Liquid
Lacquer, Survivor's Camp).

* Needed: unique targets (Dark Hearts, Flintbeetles) credit everyone; quest-gated spawns (Flintbeetles, shawl drops).
* World side effects inside this group to share separately: Broodfeast unfinished at Act 3 kills the Huntress
  (world NPC state; whose quest decides? *decide*), Fastest in Pharloom's bridge lever (world already).

## 4. Work list (rough, on top of `world-bound-saves.md`)

| Item | Size |
|---|---|
| Per-key class for `QuestCompletionData` (world keys for groups A-C) and the derived town/NPC fields | 1 day |
| Act 3 personal changes applied to each character on join (finding 2) | 0.5 day |
| Pooled donation counter (server + board display) | 1-1.5 days |
| Reward table for groups A-D, granted on join (extends the boss reward table) | 1 day + tests |
| Quest-gated spawns "any player active" and unique-target credit | 1-2 days, riskiest (*test each*) |
| In-game verification of the *(test)* items with the harness | 1-2 days |

About 6-8 days, best done after the save change itself (it relies on world-bound characters). Not needed for a first
play test if we accept per-player towns for now.

## 5. Questions for the owner

1. Is the five-group split right, instead of sharing all quest progress?
2. Pooled donations: keep the game's prices, or scale them with the number of players?
3. Mixed quests such as Crawbug Clearing: should the collecting part stay personal, while the world result
   (scarecrow) is shared once the first player finishes?
4. Rewards of shared quests (groups B and C): should everyone get them, only the players who took part, or
   everyone, claimed by talking to the giver?
5. One shared player house in Bellhart, or keep it personal?
6. Huntress (Broodfeast): if any player fed her, does she live for everyone?
7. Should the 17 points for Silk and Soul stay personal, or be counted from the shared and personal wishes together?

## 6. Decisions (owner, 2026-12-24)

* The five-group split (A-E) and the two cross-cutting rules are accepted.
* Pooled donations scale with a **server setting** (price multiplier).
* Rewards of shared quests go to **everyone** (granted on join).
* **One shared player house** in Bellhart for now.
* **The Huntress lives for everyone** if any player fed her.
* **Mixed quests** (Crawbug Clearing, Bugs of Pharloom, Fastest in Pharloom and similar): collecting and turn-in stay
  personal, each player gets their own reward; the world result (e.g. the scarecrow) is built by the first turn-in
  for everyone. Fallback: if a test shows that the world result removes what others still need to collect, that
  quest moves to group C.
* **Silk and Soul points** (17 points + required wishes + Bellhome Key): completed shared wishes (groups A-C) count
  for every player, personal wishes for their owner. Any player who qualifies can start Silk and Soul and open
  Act 3 for the world.

## 7. What a talk does besides the shared wish (2026-12-25)

A shared wish reaches every player, so the talk that starts or ends it is not offered to the others. What that talk
does besides the wish and is personal is then missing for them. Sources: FSM dumps (about 50 wish scripts, not all
givers), the flag map (all scenes: who writes and reads each field), decompiled code, `quests-game.json`.

Fixed:

| Wish | Missing for the others | Fix |
|---|---|---|
| Diving Bell Pt2 (Ballow's talk in the forge) | `BallowMovedToDivingBell`: no Ballow at the bell, no Dock Key unless somebody takes it | World value; `StorySteps` sets it from the wish |
| The Old Hearts (Snail Shamans' ritual) | the ritual and its memory: no Everbloom (`White Flower`) | Quest reward `item:White Flower` |
| The Forgotten Sea Pt2 (courier's talk) | `BelltownCouriersOpenedBay`: the Bay delivery is never offered | World value; `StorySteps` |

Judged harmless (the others lose a talk, a line or nothing):

* Diving Bell: `ForgeDaughterMentionedDivingBell`, `BallowTalkedPostRepair(Gramaphone)`, `AbyssBellSeenDocks(Repaired)`,
  `SeenDivingBellGoneAbyss` only pick dialogue or a map mark.
* Spell Seeker: the Elegy is a quest reward already. Return to Pharloom: Silk Soar too.
* Great Citadel: `visitedCitadel` is set by `QuestSync.KeepCitadelVisit`. Pale Monarch: `PaleMonarch`.
* Pharloom's Crown: the lift is world (`UnlockedMelodyLift`); a melody is only needed to open it.
* Grand Gate, Threadspun Town, Beast in the Bells: what matters is world (bell shrines, lift, bellway).
* Queen's Egg: the own grub farm does not take the delivery's step (`grubFarmLevel`); looks only, as far as the dump
  shows.
* Offer conditions (`smeebugSentQuest`, `garmondFinalQuestReady`, `ShakraFinalQuestAppear`, `shermaQuestActive`,
  `songChevalierQuestReady`, `BelltownRelicDealerGaveRelic`, `cityMerchantCanLeaveForBridge`, `FleaGamesCanStart`):
  only decide whether the wish is offered; the others have it without the offer, and most are derived by every game
  from its own state.
* Shared rewards already cover: Flea Brew, Hornet Statuette, Bellhome, Spool Fragment, Reserve Bind, Throwing Ring,
  Hero's Memento, Dock Key, Needle Strike, the Conductor's melody.

Judged from the second set of dumps:

| Wish | What the others would miss | Result |
|---|---|---|
| Bugs Adrift | the boat takes the Lightning Bulb (`Bay Lightning Shield`) from each player before its first trip to the blue island; the bulb comes from the end of the reelers' raft, which ends the wish | Quest reward `item:Bay Lightning Shield` (`usedFlag` `Boatbug_gaveLightningShield`). That the raft hands out exactly this item is inferred |
| The Lost Fleas | the talk that ends it moves the caravan (`CaravanTroupeLocation`, one writer: Quest End Sequence); a game left at the Marrow could not end the wish again | World value (max). Fleatopia means the caravan left the Blasted Steps arena, whose leader gives a spool piece: a character that never met him gets it (`caravan_spool_granted`) |
| Last Dive | nothing: the dive's script in Abyss_05 asks only for the curse (and `EncounteredLostLace` picks the version) | harmless, as far as the object's two FSMs show |
| Ecstasy of the End | the game itself sets `FleaGamesEnded` from the wish, so the others come to a festival that is over (mini games stay); the Pale Oil is not shared | stops nothing. The festival's scripts (host NPC, `Caravan_States`) hand out no Pale Oil; where it comes from is not found, so whether the others can still have it is to be tried |
| Strength of the Sea | the shrine in Bay_Fort_08 asks only whether the character has the crest, not for the wish | harmless if the shrine appears for somebody who did not fight; it follows the world's `bayFort08_battleCompleted` (not dumped, to be tried) |
