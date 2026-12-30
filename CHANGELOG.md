# Changes in this fork of SSMP

This is a modified version of [SSMP (Silksong Multiplayer)](https://github.com/Extremelyd1/SSMP) by Extremelyd1 and
contributors, licensed under the GNU Lesser General Public License, version 2.1 or later (see `LICENSE`).
The source code of this version is at <https://github.com/TeeganKrieger/SSMP>. The version a build shows ends in the
commit it was made from (`+<commit>`); that commit is the source of the build, whatever branch it is on.

## Starting point

* The fork starts from the original project's `main` branch at commit `85f2247` (version 0.3.2.0, 2026-12-16).
* It includes the original project's `entity-sync` branch up to commit `f1bddec` (2026-12-16), which was not part of
  that `main`. That work, dated 2026-08-01 to 2026-12-16, is by the original project's contributors.
* Everything after `f1bddec`, from 2026-12-18 on, was changed in this fork.

Each modified C# and project file of the original carries its own dated list of changes at its top. The files that
cannot carry one are listed [below](#modified-files-without-a-notice-of-their-own), as are the
[deleted files](#deleted-files). The git history has every single change.

## Overview

### From the original project's entity-sync branch

* 2026-08-01 to 2026-09-17: early entity synchronisation for Silksong, scene host epochs, fewer and smaller updates
* 2026-10-13 to 2026-11-15: boss host transfer, merge of world synchronisation (save data, music)
* 2026-11-19 to 2026-12-04: simplification of entity, animation, server and interface code, inventory sync,
  round trip time tracking and movement prediction
* 2026-12-16: version 0.3.2.0 of the main branch merged in

### In this fork

Playing together

* 2026-12-18: teleport to a player, difficulty profile for each player, enemy health scaling by player count
* 2026-12-20: enemy target choice, `/return`, shared boss rewards, same version required to join
* 2026-12-21 to 2026-12-23: joining boss fights, death in boss fights, history of bosses and items
* 2026-12-24 to 2026-12-25: downed instead of dead in boss fights, shared quests and donations
* 2026-12-27: gauntlets work like boss fights, shared fleas, setting for shared traps and crumbling platforms, setting for
  getting downed players up during a boss fight, other players see-through in boss fights, fixes from the first long session
* 2026-12-27: news in the chat (bosses, gauntlets, fleas, wishes, stations, acts and each player's new abilities, crests,
  tools and upgrades), with pictures; each kind can be switched off in the server settings, all of it by every player
* 2026-12-27: the picture stands before the name it belongs to; the news also in Manhunt, off there unless chosen
* 2026-12-27: the quests of players in the room just left no longer count for the next room (they could bring up a
  quest's arena and its boss for a player without the quest)
* 2026-12-28: a friend revived in a boss fight is lifted by silk threads, gets up with 2 masks by default, and can be
  reached from a little further away, with a hint when just too far
* 2026-12-28: everybody in the room goes into the memory after Widow and First Sinner together; the bell of a shrine is
  heard by all, as from afar in other rooms; own settings (name, others in boss fights, news) in the pause menu; `/door`
  and `/flags` for admins; Steam joins get 30 seconds instead of 5
* 2026-12-28: a boss already awake is seen by who comes in late (Skull Tyrant); First Sinner, Pinstress, Phantom and
  Second Sentinel can be started by any player; a hit with the pause menu open no longer stops the game; a won fight
  always gets the downed players up; mini bosses count as boss fights only if they shut the players in
* 2026-12-29: catch-up for who joins behind the others; `/give`, and `/worlddata` for values of one player
* 2026-12-29: going down outside boss fights too, with a way to give up (off by default); effects of other players' hits
  follow "Others in boss fights"; bell shrines in the history, all four rings heard everywhere
* 2026-12-29: Last Judge: health for the number of players, fire and thrown censer the same for all; who runs a fight and
  goes down no longer sees an outdated boss that cannot be hit
* 2026-12-29: gauntlets: join offer outside the locked door in Craw Lake, colors of enemies, no early end or late wave, no
  attacks on downed players; lift and paid benches of the Underworks shared; who leaves by Bellway is gone for the others
* 2026-12-29: setting for who gets the catch-up: all players or new characters only
* 2026-12-29: each extra player adds 20 % less health to enemies and bosses than the one before (a setting); no player cap
* 2026-12-29: every text players read is in `SSMP/Resource/texts.json`; a `texts.json` beside the mod or the server replaces
  single texts (docs/texts.md)
* 2026-12-29: menus, settings and messages reworded throughout; some settings have new names (the names for `/set` stay)
* 2026-12-29: no lobby codes and public lobbies, as their server belongs to the original project; nothing is sent there
* 2026-12-29: own plugin ID (`ssmp_resynced`), does not load beside the original; add-ons made for the original are refused;
  version numbers of its own from 0.4.0; packages for Thunderstore and GitHub, checks in `tests/`

Gamemodes

* 2026-12-25: gamemode and rules chosen for each world, with locked server settings and difficulty
* 2026-12-25: Steel Soul: cocoons, carrying and reviving, watching the others, end of a run
* 2026-12-25: Manhunt: lobby, runners and hunters, match with goals, pause and recap
* 2026-12-26: a full cocoon is brought back to the body and bound into it; infested silk bar while carrying
* 2026-12-26: looks and animations for carrying, taking and binding; several fixes to Manhunt and Steel Soul
* 2026-12-27: Manhunt: hunters see the bodies and cocoons of runners in their room, and can do nothing with them
* 2026-12-27: who binds a body is seen by those without the shrine's art too, and by hunters like by runners
* 2026-12-28: Manhunt: countdown at the start and before a hunter spawns, slow motion with Victory or Defeat at the end,
  recap with a timeline

Saves and worlds

* 2026-12-18: own save folder for multiplayer
* 2026-12-19 to 2026-12-23: own save for each player with a world run by the host, many more shared world values and
  scene items
* 2026-12-24 to 2026-12-25: saved worlds with their characters kept by the server, import of a character into a
  single player save slot

Enemies, bosses, rooms and players

* 2026-12-19 to 2026-12-20: spawned and summoned enemies, host transfer, special and boss deaths, visual-only copies of
  other players' tools and attacks
* 2026-12-21 to 2026-12-23: arenas, room devices, boss introductions and endings, the Act 3 opening, sounds, effects
  and animations of enemies and of other players
* 2026-12-24 to 2026-12-25: many single bosses, rooms and quests, fights started by any player, late joiners

Networking

* 2026-12-19: more robust disconnects, quitting and timeouts
* 2026-12-22 to 2026-12-23: resending of lost data in order, fragments, optional bad network simulator

Interface and server

* 2026-12-23: map icons and messages with icons
* 2026-12-24: multiplayer menu in the style of the game, server settings in the pause menu, commands and a web page
  for the dedicated server
* 2026-12-25: character import from the save selection, pictures of the players on the web page

## New files of note

Besides new C# files, this fork added `SSMP/Resource/boss-rewards.json`, `SSMP/Resource/quests.json`, the web page in
`SSMPServer/Web/Page/` (its fonts are under the SIL Open Font License, see `fonts-licence.txt` there) and documents
in `docs/`.

## Modified files without a notice of their own

* `SSMP/Resource/action-registry.json`
  * 2026-08-01: entries for entity synchronisation (entity-sync branch)
  * 2026-12-21: every action that runs every frame continues after a host transfer; waiting, moving and special death
    actions added
* `SSMP/Resource/entity-registry.json`
  * 2026-08-01 to 2026-10-17: Silksong enemies and bosses in place of the previous list (entity-sync branch)
  * 2026-12-19 to 2026-12-20: missing enemies, summoned variants, boss defeat flags and boss fixes
  * 2026-12-21 to 2026-12-24: more bosses, their parts and special cases, hunt rooms
* `SSMP/Resource/music-data.json`
  * 2026-11-15: music data for Silksong (entity-sync branch)
* `SSMP/Resource/save-data.json`
  * 2026-11-15 to 2026-11-19: save values to synchronise for Silksong (entity-sync branch)
  * 2026-12-19: each value classed as belonging to the world or to the player, missing values added
  * 2026-12-20 to 2026-12-23: many saved scene items added, loot and pickups made personal
  * 2026-12-24 to 2026-12-25: values of shared quests, story steps and the flea festival
* `SSMP/Resource/string-data.json`
  * 2026-11-15: strings for Silksong (entity-sync branch)

## Deleted files

Files of the original that this version no longer has.

* 2026-09-17: `SSMP/Game/Client/Entity/Component/SpawnJarComponent.cs`: spawn jar component (entity-sync branch)
* 2026-11-15: `SSMP/Resource/save-data-godseeker.json`: Hollow Knight boss door, statue and Godseeker data (entity-sync branch)
* 2026-11-15: `SSMP/Serialization/BossSequenceDoorCompletion.cs`: Hollow Knight boss door, statue and Godseeker data (entity-sync branch)
* 2026-11-15: `SSMP/Serialization/BossStatueCompletion.cs`: Hollow Knight boss door, statue and Godseeker data (entity-sync branch)
* 2026-11-28: `SSMP/Ui/Resources/Images/hkmp_logo.png`: logo of the Hollow Knight mod (entity-sync branch)
* 2026-12-21: `SSMP/Game/Client/Save/SaveChanges.cs`: replaced by the live room display
* 2026-12-24: `SSMP/Game/Command/Server/CopySaveCommand.cs`: no per-player data on the server left to copy
* 2026-12-24: `SSMP/Ui/Component/ButtonComponent.cs`: previous multiplayer menu, replaced
* 2026-12-24: `SSMP/Ui/Component/HiddenInputComponent.cs`: previous multiplayer menu, replaced
* 2026-12-24: `SSMP/Ui/Component/IButtonComponent.cs`: previous multiplayer menu, replaced
* 2026-12-24: `SSMP/Ui/Component/IpInputComponent.cs`: previous multiplayer menu, replaced
* 2026-12-24: `SSMP/Ui/Component/LobbyBrowserPanel.cs`: previous multiplayer menu, replaced
* 2026-12-24: `SSMP/Ui/Component/LobbyConfigPanel.cs`: previous multiplayer menu, replaced
* 2026-12-24: `SSMP/Ui/Component/PortInputComponent.cs`: previous multiplayer menu, replaced
* 2026-12-24: `SSMP/Ui/Component/TabButtonComponent.cs`: previous multiplayer menu, replaced
* 2026-12-24: `SSMP/Ui/Resources/Images/button_background_active.dat`: button images of the previous menu
* 2026-12-24: `SSMP/Ui/Resources/Images/button_background_active.png`: button images of the previous menu
* 2026-12-24: `SSMP/Ui/Resources/Images/button_background_disabled.dat`: button images of the previous menu
* 2026-12-24: `SSMP/Ui/Resources/Images/button_background_disabled.png`: button images of the previous menu
* 2026-12-24: `SSMP/Ui/Resources/Images/button_background_hover.dat`: button images of the previous menu
* 2026-12-24: `SSMP/Ui/Resources/Images/button_background_hover.png`: button images of the previous menu
* 2026-12-24: `SSMP/Ui/Resources/Images/button_background_neutral.dat`: button images of the previous menu
* 2026-12-24: `SSMP/Ui/Resources/Images/button_background_neutral.png`: button images of the previous menu
* 2026-12-24: `SSMP/Ui/Util/ConnectInterfaceHelpers.cs`: previous multiplayer menu, replaced
* 2026-12-24: `SSMP/Ui/Util/UiUtils.cs`: previous multiplayer menu, replaced
* 2026-12-24: `SSMPServer/ConsoleSaveFile.cs`: unused save file code

`SSMP/Ui/Component/PanelComponent.cs`, added on the entity-sync branch, was deleted on 2026-12-24 with the previous menu.
