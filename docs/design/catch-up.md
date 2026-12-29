# Catch-up for players who are behind, and /give

Owner (29 Dec 2026): players are awarded personal items and progress if a majority of the other players have completed
or gotten the item; commands for this and for setting personal flags (admin required).

## Rule

- Compared: the characters of the world in `save.json`, without the picked one and without those that have no save.
- Given: what more than half of them have (`have * 2 > others`). With one other character: what that one has.
- When: at every pick of a character, new or old. Never in the middle of a session (except by an admin).
- Only adds. Per single thing, not per count.
- The server computes the list from the JSON (`Game/World/CatchUp.cs`) and sends it with `CharacterPickResult`. The
  client gives it once the character is loaded and free to move (`Game/Client/Reward/CatchUpApplier.cs`). Nothing is
  stored about it: what the character has already is skipped, so a lost grant comes again at the next pick.
- Setting "Catch-up for players": Off / Abilities only / Everything (default). Fixed Off in Steel Soul and Manhunt.

## What is given

All fields below are class `personal` in `docs/design/save-field-classes.json`.

| What | Source in the save | Proof | Given as |
|---|---|---|---|
| Movement, needle arts, silk skill flags, Needolin, Elegy (`CatchUp.Abilities`) | PlayerData bool | field class `ability` | the bool |
| Tools and silk skill tools | `Tools` list, `IsUnlocked` | decomp `ToolItemsData`, `ToolItem.Unlock` | `Unlock`, no popup; a tool that a better one replaced is not given back |
| Crests (not Cursed, Cloakless, Hunter) | `ToolEquips` list, `IsUnlocked` | decomp `ToolCrest.Unlock` (handles the older form) | `Unlock` |
| Crest memories and chapels (`completedMemory_*`, `chapelClosed_*`, `upgradedSeafarerCrest`) | PlayerData bool | field class; note in `quests.json` on Seafarer | the bool |
| Quill, journal, extra crest slots | PlayerData bool (`QuillState`: counter) | field class | bool / raised |
| Maps (`Has*Map`), map pins (`hasPin*`), markers | PlayerData bool | field class `map` | the bool |
| Slab keys, Ward keys, Fort cell key, Dust cage key | PlayerData bool | field class | the bool |
| Other keys | `Collectables` with "Key" in the name and an amount | game's item list | `Get`, no popup |
| Needle upgrades, Silk Hearts | `nailUpgrades`, `silkRegenMax` | decomp `HeroController.AddToMaxSilkRegen` | raised to what most have, max 4 and 3 |
| Mask shards | 14 `Heart Piece` objects, 3 shop bools, wishes Beastfly Hunt and Ant Trapper | `save-item-classes.csv`, field list, `quest-audit.md` (wishes: audit only, not proven by code) | source marked done, one shard, at most 10 masks |
| Spool fragments | 13 `Silk Spool` objects, 4 shop bools | decomp `PlayerDataFixer.FixSilkSpools` (complete) | source marked done, one fragment, at most 18 silk |
| Crafting Kit upgrades | 3 shop bools, wish Crow Feathers | field list, `quest-audit.md` | source marked done, +1, max 4 |
| Tool Pouch upgrades | shop bools Pilgrim's Rest and Bellhart | field list | source marked done, +1, max 4 |

"Abilities only" is the first row and the silk skill tools (tool type `Skill`).

A source in the room the player stands in is skipped (the thing lies there). Marking a wish done also ends its other
rewards for this player.

## Left out

- One of the 20 mask shards and two Tool Pouch upgrades: their source is not known to us (no game assets here).
- Rosaries, shell shards, consumables, Craftmetal, Pale Oil, Memory Lockets (and the slots opened with them), relics,
  mementos, wish items and counters: currency, used up, or part of a wish.
- Lures (`hasLavaLure`, `HasLocketLure`), Godfinder: what they open is not clear.
- Melodies, Needle Strike's lesson, Dock Key, Everbloom, the Spool Fragment of Sherma and other story items and wish
  rewards: already shared (`boss-rewards.json`, `quests.json`).
- Deaths, statistics, map exploration (visited rooms), dialogue state, everything of the world.
- Shop entries for keys stay open to buy (another key does no harm).

## Commands (host and admins)

- `/give <player> <item>`: names of `/give list`, a personal PlayerData bool, or `tool:`, `crest:`, `item:` with the
  game's name. `mask` is a whole mask, `shard` one shard, `spool` a whole spool notch, `fragment` one fragment.
- `/give <player> catchup`: the rule above, now. Standard worlds only; with the setting Off it gives everything.
- `/wd get|set pd <name> [value] <player>` for personal variables: carried out and answered by that player's game.
- The receiving game does it only while connected with a loaded world character (never a single player save).
- Wire: world messages `PersonalRequest` (12) and `PersonalAnswer` (13).
