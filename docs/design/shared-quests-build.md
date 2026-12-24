# Shared quests: how it is built

Rules: `quest-audit.md` (sections 3 and 6). Base: world-bound saves (`feat/worlds`).

## Data

One table in the mod (`SSMP/Resource/quests.json`, by quest asset name): `group` (A-E), `shared` (A, B, C), `rewards`
(what everybody gets when the world completes it, same IDs as `boss-rewards.json`), `worldResult` (mixed quests: world
fields set by the first turn-in), `pooled` (B). A quest that is not in the table stays personal and is logged once.

The world's quests live in the world file, not in the index mapping: `WorldSave.Quests`, name to
`{seen, accepted, completed, everCompleted, count}`. A character's own `QuestCompletionData` stays complete in its save;
for shared quests it is a copy that is laid over at joining and kept equal while playing.

## Messages (normal reliable packet, both directions)

* Client: `QuestChange {name, seen, accepted, completed, everCompleted, countAdded}`, when a shared quest of the own
  game differs from what the server is known to have.
* Server: `QuestState {name, seen, accepted, completed, everCompleted, count, by}` to everybody. Flags only ever go up
  (a repeatable quest is not shared). `countAdded` is added, never set: two donations at once both count, and no more
  than the price is taken; what is over goes back to the giver (`QuestRefund`).
* The game reads quest state anew only after `QuestManager.IncrementVersion()`.

## Rules for the client

* Detecting: compare the shared quests a few times per second and at every save; no hooks in every dialogue.
* Received while a dialogue, board or cutscene of the same quest is open: applied when it is closed.
* Never touched while `BossDeathManager.IsDown` (applied afterwards) and never in the middle of a memory's own quests.
* Shared quest rewards arrive as boss rewards with flag `quest:<name>`; who turned the quest in gets them only at the
  next joining.
* Mixed quests: the server keeps `WorldDone` (first turn-in) apart from `Completed`, which stays unset.
* Fields that `GameManager.TimePasses` derives from shared quests (towns, NPC places) are class world. The world goes by
  the server's value; the own game's derived value is only sent as progress.
* Rewards by the way of the boss rewards: only what the character does not have, message without item animation, also at
  joining. A completed quest whose reward the giver hands out by hand must not give it twice.

## Donations

How the game does it (read from `QuestItemBoard`, `QuestBoardInteractable`, `FullQuestBase`, `QuestTargetCurrency`):

* A donation quest has one target: a `QuestTargetCurrency` (Money or Shard) with `Count` = the price.
* Only the whole price at once: the board's "yes" button works only if `CanComplete` (own currency >= `Count`).
* Then: board closes, `TakeDonateCurrency` -> `ConsumeTarget()` takes exactly `Count`. The completion itself is not in
  the C# code; it is the board's hand-in FSM (`DONATE`), most likely through `TryEndQuest` (not seen).
* The board lists a quest while it is neither accepted nor completed. The cost shown is `Targets[0].Count`.

What the client has to do (server: the pool, `ServerQuestManager`):

* Price = `QuestTable.Price(quest, DonationPriceMultiplier)`; remaining = price - `count` of the quest state.
* Let the game work with what is to be given: set `Targets[0].Count` to `min(remaining, own currency)` (at least 1) when
  the board is open or a state arrives. Button, shown cost and taking then follow. The quest asset is shared by all
  saves of the running game: put the old value back on leaving the session.
* When the currency is taken: send `QuestChange {name, flags = Seen, countAdded = amount taken}`.
* The own game must not complete a pooled quest by itself (block `TryEndQuest` for it, or take the flags back):
  only `QuestState` with `Completed` does that. Client "completed" flags are ignored by the server.
* `QuestRefund {id, ...}` is sent again at every joining until `QuestRefundAck {id}`: credit an id once (marker in the
  save), confirm after the save that holds it. Add the amount with `CurrencyManager.AddCurrency`. Shards have an upper limit; check that nothing is
  cut off.
* Show the pool on the board (given / price).
* What the NPC hands over by hand afterwards (statuette, key) stays with the game; see the rewards in `quests.json`.

Price setting: `DonationPriceMultiplier` (0.1 - 10, default 1; `/set donationprice 1.5`, also `serversettings.json`).
What is in a pool stays when it changes. A lower price that the pool already reaches completes the quest; what is over
goes back to the last givers, at once or when their character is next played.

## Parts

| Part | Branch | Owns |
|---|---|---|
| Server: table, world file, messages, pool, price setting, rewards for everybody | `feat/quests-server` | `Game/Server/**`, `Game/World/**`, `Resource/quests.json`, packets |
| Client: laying over, detecting, applying, towns, turn-in of mixed quests, Silk and Soul points, one house, Huntress | `feat/quests-client` | new `Game/Client/Quest/**`, `Game/Client/Save/**` |
| Rooms: what appears only with an accepted quest, one-off targets | `feat/quests-rooms` | new `Game/Client/Quest/Rooms/**`, `Game/Client/Room/**` |
