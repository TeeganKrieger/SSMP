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
* Fields that `GameManager.TimePasses` derives from shared quests (towns, NPC places) are class world. The world goes by
  the server's value; the own game's derived value is only sent as progress.
* Rewards by the way of the boss rewards: only what the character does not have, message without item animation, also at
  joining. A completed quest whose reward the giver hands out by hand must not give it twice.

## Parts

| Part | Branch | Owns |
|---|---|---|
| Server: table, world file, messages, pool, price setting, rewards for everybody | `feat/quests-server` | `Game/Server/**`, `Game/World/**`, `Resource/quests.json`, packets |
| Client: laying over, detecting, applying, towns, turn-in of mixed quests, Silk and Soul points, one house, Huntress | `feat/quests-client` | new `Game/Client/Quest/**`, `Game/Client/Save/**` |
| Rooms: what appears only with an accepted quest, one-off targets | `feat/quests-rooms` | new `Game/Client/Quest/Rooms/**`, `Game/Client/Room/**` |
