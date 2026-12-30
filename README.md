<!--
This file is part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
Changes:
2026-12-20 to 2026-12-25: documented difficulty, teleport, worlds, saves, menus, commands, server and settings
2026-12-25: added the section on license and origin
2026-12-25: renamed to SSMP-Resynced, described the features, checked and corrected commands, settings and installation
2026-12-26: described the game modes, corrected what they changed
2026-12-27: what hunters see of bodies and cocoons
2026-12-27: /door and /flags for admins
2026-12-29: fork, differences and credits explained, pictures, downloads; no lobby codes, add-ons refused
-->
# SSMP-Resynced <img src="res/logo.svg" width="72" align="right" alt="">

SSMP-Resynced is a multiplayer mod for Hollow Knight: Silksong. You host one of your worlds, others join it, and you play
through the game together: the same enemies, bosses, doors, quests and story for everybody.

![Two players in a boss fight](docs/images/boss-fight.jpg)

> **This is a fork.** It is built on [SSMP (Silksong Multiplayer)](https://github.com/Extremelyd1/SSMP) by
> **[Extremelyd1](https://github.com/Extremelyd1)** and contributors, who made multiplayer in Silksong possible: see
> [Credits](#credits). It is a project of its own, not made or supported by them. Please
> [bring problems with it here](#contributing), not to them.

**The two mods do not work together.** Everybody in a game needs SSMP-Resynced, in exactly the same version. Remove the original
before you install it. Files and the mod's log are still called SSMP.

- [What is different from the original](#what-is-different-from-the-original)
- [Status](#status)
- [Features](#features)
- [Game modes](#game-modes)
- [Install](#install)
- [Playing](#playing)
- [Commands](#commands)
- [Settings](#settings)
- [Standalone server](#standalone-server)
- [Contributing](#contributing)
- [License and origin](#license-and-origin)

## What is different from the original
This compares with version 0.3.2 of SSMP, the one this fork started from. The original goes on being developed, so look at
[its page](https://github.com/Extremelyd1/SSMP) for what it does today.

| | SSMP 0.3.2 | SSMP-Resynced |
|---|---|---|
| Progress | Everybody uses a save file of their own, which is not synchronized | [One shared world](#one-world-for-everybody) with everybody's characters, separate from your single-player saves |
| Enemies and bosses | Being worked on in a branch, which this fork continued | Synchronized, with more health for more players |
| Dying in a boss fight | As in the game | [Down instead of dead](#boss-fights-for-groups) while a friend still fights; join a running fight |
| Quests and story | Each player's own | [Shared](#one-world-for-everybody), with catch-up for who joins late |
| Game modes | One | Standard, [Steel Soul](#steel-soul) and [Manhunt](#manhunt) |
| Settings | Commands and files | Also in the pause menu, and in a [web page](#managing-the-server-in-a-browser) of the standalone server |
| Lobby codes, public lobbies | Yes | No. They run on the original project's server, which is for its players |
| Add-ons | Yes | Those made for the original are not loaded |

**Worlds and characters**: pick a world, then a character in it. Multiplayer does not use your single-player saves.

![List of worlds in the multiplayer menu](docs/images/worlds.jpg)

**Game modes**: choose one, with its rules, when you make a world.

![Choosing the game mode of a new world](docs/images/game-mode.jpg)

**Steel Soul**: carry a friend's cocoon back to their body and bind them to life.

![A cocoon above a dead player's body](docs/images/steel-soul.jpg)

**Manhunt**: runners race to a goal while hunters try to stop them.

![Runners and hunters picking teams in the lobby](docs/images/manhunt.jpg)

**Settings while you play**: for the host and admins, in the style of the game.

![Server settings in the pause menu](docs/images/server-settings.jpg)

## Status
SSMP-Resynced is an early version. It was tested with version 1.1.33502 of the game: mostly with scripted tests of two to eight
players on one computer, and in a few long sessions of up to four friends over the internet.
Expect problems, and keep a copy of your saves. Much of its code was written with an AI assistant (Claude).

Known limits:
- The [game modes](#game-modes) Steel Soul and Manhunt are new and [little tested](#little-tested).
- [Skins](#skins) are not finished.
- A character cannot be brought from single player into a multiplayer world. The other way [works](#single-player).

## Features

### One world for everybody
- **Worlds**: a world is one playthrough with its own name. It holds what has happened in it and the characters of
  everybody who plays there. You can have as many as you like.
- **Characters**: everybody plays their own character with their own items. A character belongs to its world.
- **A copy for each player**: everybody who joins gets a copy of the world, so any of you can host it the next time.
- **Your single-player saves are left alone.** Multiplayer keeps its worlds in a folder of its own.

| Shared by everybody | Your own |
|---|---|
| Enemies, bosses and whether they are beaten | Rosaries and shell shards |
| Doors, levers, walls and shortcuts | Items that you pick up, tools and crests |
| Bellways and Ventrica stations | Mask shards, spool fragments and needle upgrades |
| Main story and acts | Maps |
| Wishes that change the world, donations | Wishes to collect or hunt something |
| Abilities and items that a boss gives directly | Difficulty |
| Rescued fleas | Crumbling platforms and traps, unless the world [shares them](#world-and-server) |

- **Late joiners** get the story, the boss rewards and the items that characters of the story hand out.
- **Catch-up**: in Standard worlds, whoever joins also gets the abilities, tools, crests, maps, keys and upgrades that more
  than half of the other characters have. What they got this way counts as collected. The setting
  [`CatchUpMode`](#bosses) can limit it to abilities or turn it off, and `CatchUpWho` limits it to new characters.
- **Donations** are paid by all together: anybody can give something, and it adds up.
- **Resting** at a bench brings the enemies back for everybody.

### Boss fights for groups
This is how it works in Standard; see [Game modes](#game-modes) for the others.

- **Down instead of dead**: if you run out of health while others are still fighting, you go down and watch them. If they
  win, you get up with 1 health and lose nothing. If everybody goes down, the fight is lost and all of you die as usual.
  Leaving the game while you are down counts as a death. Duels that nobody dies in keep the game's own rules.
- **Join a running fight**: if you are in the room of a fight that started without you, you are asked to join. Double-tap the button of the
  Needolin, or hold `G` or the left stick.
- **Gauntlets count too**: rooms that lock you in with waves of enemies work the same way, with the health of bosses.
- **Get a friend up** (off by default): with the setting [`ReviveInBossFights`](#bosses), a Bind next to a downed player gets
  them up with 2 masks instead of healing you. Loose silk lifts them, sets them down on their knees, and they stand up.
- **Downed outside boss fights** (off by default): with the setting [`GoDownEverywhere`](#bosses) you also go down outside boss
  fights, as long as another player is up. A friend gets you up with a Bind, or you hold the button on the screen to
  give up and wake at your bench.
- **Less clutter**: show the other players and the effects of their hits see-through during boss fights, only on your own screen.
- **Rewards for all**: Needolin, Cross Stitch, Rune Rage, Silk Hearts and other things that a boss gives directly go to
  every player, even to those who were not there.
- **Shared scenes**: endings and other scenes of the story are seen together by those who are there.

### Enemies and more players
- **Health** grows with the number of players in the room: the first extra player adds 75 % for
  bosses and gauntlets and 50 % for other enemies, and each further one 20 % less than the one before.
- **Targets**: enemies go after whoever hit them last, otherwise after the closest player.

### For each player
- **Difficulty** of your own, from "normal" to "story", without changing it for the others.
- **History**: a page in the inventory that lists the bosses you beat together, the bell shrines you rang, the fleas you rescued, and what you found.
- **Chat notifications**: who beat a boss or a gauntlet, rescued a flea, completed a wish, opened a station or got a new
  ability, crest, tool, Silk Heart, mask, spool or needle upgrade, with a small picture. You can turn it off under
  Multiplayer Settings, and the host chooses [what is told](#notifications).
- **Map**: see where the others are (by default while they wear the Compass).
- **Help when stuck**: `/return` takes you to your last bench, `/tp` to another player if the host allows it.

### Hosting
- **Menus in the style of the game** for hosting, joining, worlds and characters, for controller, keyboard and mouse.
- **Server settings** in the pause menu, for the host and admins, while the game goes on.
- **Player settings** in the pause menu, for everybody, while the game goes on: see [Player settings](#player-settings).
- **Standalone server** for Windows, Linux and Mac that keeps worlds without a running game, with a
  [web page](#managing-the-server-in-a-browser) to manage it.

## Game modes
You choose the game mode when you make a new world: "Host a Game", "New World", then the game mode and its rules. It stays
with the world. In Steel Soul and Manhunt many [server settings](#settings) are fixed or locked too; you see them
before the world is created.

### Standard
The game as you know it, together. Dying costs what it costs in the game. In boss fights the
[group rules](#boss-fights-for-groups) apply.

### Steel Soul
Death is for good, unless the living bring you back. The rules cannot be changed after the world is created.

**How to start**: make a new world, choose "Steel Soul", then a preset or "Custom". Then everybody makes a character and
picks a difficulty, which cannot be changed later.

**When you die** you leave behind your body, where you fell, and a cocoon above it. You watch the others. You can also
watch your own cocoon and body. You keep your items. A boss fight works differently from Standard: with others still
fighting you go down and watch, and **by default it is a death even if they win**.

**How to bring someone back**
1. Hit the cocoon with your needle. You now carry it. By default you can carry one, and you cannot put it down.
2. Fight. Every needle hit that would give you silk fills the cocoon instead. By default it needs 30 silk after the
   first death, 60 after the second, and so on. Getting hit spills 3. Resting at a bench spills half of a cocoon that
   is not full.
3. While you carry it, your silk bar is overgrown: it holds only 3 silk and Bind fails, also when the cocoon is full.
   This ends when the player is back. You cannot use Bellways, Ventrica or `/return` while you carry.
4. The outline around you shows the fill, from black (empty) to white (full).
5. Carry the full cocoon **back to the body**. A bench is not enough. Stand by the body and press Bind (or up).
6. Press Bind three times. Jump lets go. A hit breaks it off. It does not work during a boss fight.

The player wakes where the body lay, with half their masks and no silk.

**What it costs**: in the default preset "Balanced" each player can be revived twice. Each revival takes one mask from
that player for good, but never below 3 masks. After the second revival their Bind heals one mask less. The next death
is final.

**Worth knowing**
- If the carrier dies, the cocoon falls there and loses half its silk. The bodies stay where they are.
- If the carrier leaves the game, the cocoon stays behind. They get it back when they return.
- Quitting while you are down in a boss fight is a death. If you leave a boss fight in any other way, you have 5 minutes
  to come back.
- A dead character cannot be replaced by a new one.
- The run is over when nobody is left alive. Players who are away and alive keep it going; once somebody has beaten a
  boss, only those who have beaten one count. While watching, the host can end such a waiting run, and you can give up
  your own character for good. A run that is over can only be looked at.

**Presets**
| Preset | What is different |
|---|---|
| Balanced | The rules above. |
| Forgiving | Less silk (20, then 10 more each time), little silk lost, you can still Bind while carrying, any number of revivals, no weaker Bind, and a beaten boss gets everybody up. |
| Brutal | 45 silk, then 45 more each time. A hit spills 6, a rest empties the cocoon. One revival. Only "normal" difficulty. |
| Original | No revivals: one death and you are out. |

With "Custom" you can also let benches revive, allow putting a cocoon down (double-tap Taunt), only count silk from
the area of the death, carry several cocoons, and more. Every rule has a help text.

### Manhunt
Runners play through the game and try to reach a goal. Hunters try to stop them.

**Lobby and start**: make a new world, choose "Manhunt" and a preset. Everybody joins and lands in the lobby. There you
pick teams, and the host can change the rules and settings. The host starts the match. It needs at least one runner and
one hunter. **Everybody starts a new game** in an emptied world (a backup of the world is kept).

**The goal**: by default the runners have to reach the Citadel (end of act 1). "Complete Act 2" and "Complete Act 3" can be
chosen instead.

**Runners** use the rules of Steel Soul: a runner who dies can be revived by another runner, once, in the way described
above, with less silk (15, then 15 more each time). It costs no masks. They get double rosaries and shell shards.
By default the hunters win when no runner is alive.
With only one runner, the first death ends the match.

**Hunters** start 90 seconds later. After a death they are back after 90 seconds, at the start of the game or at an
open Bellway station away from the runners. They start with 4 masks, gain the runners' movement abilities, and more
masks as the runners gain them. Their silk refills slowly. They can use doors and benches, but not talk, shop, pick
things up or pull levers, and benches do not heal them.

**Fairness**
- A hit from another player takes at most 1 mask.
- Boss arenas are closed to hunters until a runner is inside. At most 2 hunters fight in one, and bosses do not aim at
  them.
- On the map you see your own team.
- A hunter in the room sees a runner's body, cocoon and carrying, but can do nothing with them and gets no sign of them
  on the map.
- Hunters are told when a boss is beaten, when a runner travels, and about progress such as new abilities.
- Every 5 minutes a hunter can reveal the runners (`H` or the right stick button). The hunters see them for 15
  seconds, and the runners are told.

The host can pause. A match also pauses when a team has nobody online, and that team loses after 5 minutes. A match can
be saved: quit, open the world again, and go on. At the end there is a recap with highlights and a timeline; it is also
kept in the world's folder `recaps`.

Other presets: "Staggered" (the hunters start one after another), "Infection" (no revivals, a runner who dies becomes
a hunter) and "Against the Clock" (runners always come back, each death costs seven minutes of two hours).

### Little tested
The game modes are new. They were mostly tested with scripts and several copies of the game on one computer. In
particular not tried: a real session over Steam, deaths in lava or pits, and a Manhunt over a whole act.

## Install
**With a mod manager** (Gale, r2modman): remove the original SSMP and its add-ons, then install `SSMP_Resynced` by `Saltymate8`
from [Thunderstore](https://thunderstore.io/c/hollow-knight-silksong/).

**By hand**:
1. Install the [BepInExPack for Silksong](https://thunderstore.io/c/hollow-knight-silksong/p/silksong_modding/BepInExPack_Silksong/)
   and follow its instructions.
2. Remove the original SSMP and its add-ons if you have them.
3. Download `SSMP_Resynced-….zip` from the [releases](https://github.com/TeeganKrieger/SSMP/releases). "Pre-release" marks test
   builds of the newest changes.
4. Make a folder named `SSMP` in the plugins folder of BepInEx (`Hollow Knight Silksong\BepInEx\plugins\`) and copy the content of
   the zip's `plugins` folder into it.

If the original mod is there too, SSMP-Resynced stays off and says so on the title screen. A mod manager installs the original
along with any of its add-ons, so that is the first thing to look for. Add-ons that are refused are named there as well.

**From source**: install the [.NET 10 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/10.0), get the source with git, run
`dotnet build SSMP -c Release` and copy `SSMP.dll` and `BouncyCastle.Cryptography.dll` from `bin/Release/netstandard2.1`. The
version contains the commit it was built from, so build once and give the same files to everybody.

## Playing
Choose "Multiplayer" in the main menu. Under "Multiplayer Settings" you set your name and your own difficulty.

- **Host a Game**: choose how the others find you, then one of your worlds or "New World" (with its
  [game mode](#game-modes)), then a character.
- **Join a Game**: choose how you find the host, then one of the characters of that world or "New Character".

In a Manhunt world there is a lobby instead of the list of characters.

A character that somebody is playing cannot be chosen. The host can rename and delete characters and worlds in these lists.

If you join a world of which you have a newer copy, for example because you played on with somebody else, you are told so.
The host's copy is played and yours is kept.

### Player settings
While you play, pause and choose "Player Settings". The host and admins find it in "Server Settings", as the first line, and in
a Manhunt match it is also a line of "Match". It has what "Multiplayer Settings" has in the main menu:

- **Player Name**: the others see the new name at once. Not while a Manhunt match runs or during an ending, and not a name
  that somebody else has.
- **Player Opacity**: how solid you see the other players, their attacks and the effects of their hits during a boss fight.
  It counts at once.
- **Chat Notifications**: on or off.

All three are kept for the next time.

### Ways to connect
- **Steam Friends**: needs no open ports. Your friends join through their friends list or an invite, which you send in
  the Steam overlay or with `/invite`. You choose whether all your friends or only invited players can join.
- **Direct Connection**: for the same network, a [standalone server](#standalone-server) or an open port. The port is UDP `26960`
  unless you change it; over the internet it has to be forwarded to the host's computer.

### Keys
| Action | Default |
|---|---|
| Open the chat | `Y` |
| Join a running boss fight | Double-tap the button of the Needolin, or hold `G` or the left stick |
| While you watch: next player | Left and right |

The chat key and the keys that you hold to join a fight can be changed in `modsettings.json`, in the folder `ssmp` in the game's save folder. The worlds are there too.

### Difficulty
Your difficulty is only for you. Set your own under "Multiplayer Settings". In a world it belongs to your character and
is chosen when you first play it. In Standard worlds the host and admins can change it later; in Steel Soul it cannot be
changed, and in Manhunt the match rules set it.

In the chat:
- `/difficulty`: Show yours.
- `/difficulty <player name>`: Show the one of another player.
- `/difficulty presets`: Explain the presets and values.

Only on a server without a world can you also use `/difficulty <normal|easy|assist|story>`,
`/difficulty set <setting> <value>` (`damagetaken`, `maxhit`, `damagedealt`, `hazardprotection` or `invuln`) and
`/difficulty reset`.

### Single player
To go on alone with a multiplayer character, choose "Start Game" and select an empty save slot: below it is
"Import from Multiplayer". It copies the character with its world into that slot; the multiplayer character stays as it is.

Existing saves are never replaced. The choice only appears if no file of the slot is left in the game's save folder.
Otherwise a line below the slot says that files of an old save are left: a slot that you cleared in the game still has
backups there (such as `user2.dat.bak1`). Move them to another folder first.

## Commands
Type these in the chat. Aliases are in brackets.

**Everybody**
- `/help` (`/commands`, `/?`): List the commands.
- `/list`: List the players.
- `/difficulty` (`/diff`, `/assist`): See [Difficulty](#difficulty).
- `/return` (`/home`): Go back to your last bench. `/return force` skips the safety checks. The server can turn it off.
- `/tp <player>` (`/goto`, `/teleport`): Teleport to another player. Off by default, except for admins.
- `/unstick`: Get out of a change of rooms that never ends.
- `/invite` (`/inv`): Open Steam's invite window. Only while you host through Steam.
- `/team <None|Moss|Hive|Grimm|Lifeblood>`: Choose a team, if the server allows teams.
- `/skin <skin ID>`: Change your skin, see [Skins](#skins).
- `/addon <enable|disable|list> [addon(s)]`: Manage add-ons. Those made for the original mod are not loaded.

**Host and admins**
- `/set <setting> [value]`: Show or change a [setting](#settings).
- `/tp <player> <target>`: Teleport one player to another.
- `/announce <message>`: Send a message to everybody.
- `/door list [page]`, `/door open|close <number|name|all>` (`/doors`): The arena gates, doors and spikes of the room you
  are in, and force them open or shut for everybody there, when the group is stuck. It is not saved: the room is as
  before when it is loaded again. With `--save`, doors that the world remembers keep it (arena gates have nothing to
  remember). Only in the game.
- `/flags [filter] [page]`: The saved values that your room uses, each with whether it belongs to the world or to the
  player, and the `/worlddata` command that changes it. The full list is also written to the log. Only in the game.
- `/give <player> <item>`: Give a player an ability, a tool, a crest, a mask, a spool and more; `/give list [filter]` shows the
  names. `/give <player> catchup` gives them what most of the others have.
- `/kick <auth key|name|IP address>`: Kick a player.
- `/ban <auth key|name>`, `/unban <auth key|name|all>`: Ban a player, or take it back.
- `/banip <auth key|name|IP address|Steam ID>`, `/unbanip <auth key|name|IP address|Steam ID|all>`: The same for the address or Steam account.
- `/auth <auth key|name>` (`/authorize`), `/deauth <auth key|name>` (`/deauthorize`): Make a player an admin, or take it back.
- `/whitelist <on|off>`: Only let players on the whitelist join.
- `/whitelist <add|remove> <auth key|name>`: Change the whitelist. The name of a player who is not online is kept until they join.
- `/whitelist prelist`: List those names. `/whitelist clear [prelist]` clears the whitelist, or only those names.

The auth key is made on each player's computer and tells the server who they are.

**For finding problems**
- `/netstats` (`/net`): Quality of the connection.
- `/enemyhp` (`/hpscale`): Extra health of the enemies in the room.
- `/ssmpinfo` (`/instance`), `/mpsaves`: Which settings file and save folder are in use.
- `/debug` (`/dbg`): Write details to the log.
- `/worlddata` (`/wd`), `/netsim` (admins): Change values of the world, or [simulate a bad connection](docs/network-simulator.md). For tests
  only; `/worlddata` can damage a world.

## Settings
The host and admins can change these in the game: pause and choose "Server Settings". Each row shows its help text and
default; a value that differs from the default is colored. Left and right change a value (hold to go faster), "Reset"
sets one back, "Reset All" all of them. Changes apply at once for everybody and are saved. Unlike in single player, the
game goes on while the menu is open, and it closes if you are hit.

Steel Soul worlds keep most settings as they were when the world was made; only teams, map icons, the Compass rule,
names, skins, the version check and the [notifications](#notifications) can change. In Manhunt the settings can be changed in the lobby, not during a match,
and some are fixed.

The wording of menus, messages and the web page can be changed with a `texts.json` beside the mod: see
[docs/texts.md](docs/texts.md).

The names below are for `/set` and for the file of the [standalone server](#standalone-server). For `/set`, upper and lower case do not matter.
In the file, `BossDeathMode` is called `BossDeath`, and it and `BossJoinMode` are numbers from 0 in the order
`Normal`, `Downed`, `RespawnOutside`, `Spectate` and `Off`, `Ask`, `Auto`.

### Bosses
| Setting | Default | Meaning | Also accepted |
|---|---|---|---|
| `BossDeathMode` | `Downed` | What happens when you die in a boss fight while others are still fighting. `Downed`: you stay down and get up if they win. `Normal`: back to your bench. `RespawnOutside`: back to your bench, and you sit the fight out. `Spectate`: you watch until it is over. | `bossdeath`, `deathmode` |
| `BossJoinMode` | `Ask` | Joining a boss fight that is already running: `Off`, `Ask` or `Auto`. | `bossjoin`, `joinboss` |
| `ReviveInBossFights` | `false` | Standard worlds with `BossDeathMode` `Downed`: a Bind next to a downed player gets them up instead of healing you. | `revive`, `bossrevive` |
| `ReviveMasks` | `2` | How many masks a player gets up with after a friend revived them. | `revivemasks`, `revivehealth` |
| `GoDownEverywhere` | `false` | Standard worlds: go down outside boss fights too, and be revived with a Bind or give up. | `downeverywhere`, `godown` |
| `CatchUpMode` | `2` | Standard worlds: what a joining player gets if more than half of the other characters have it. `0` nothing, `1` abilities only, `2` everything. | `catchup` |
| `CatchUpWho` | `0` | Who gets the catch-up: `0` all players whenever they join, `1` only a new character when it starts. | `catchupwho`, `catchupfor` |
| `ShareBossRewards` | `true` | Abilities and items that a boss gives directly go to every player. | `bossrewards`, `sharerewards` |

### Enemies
| Setting | Default | Meaning | Also accepted |
|---|---|---|---|
| `EnemyHealthScaling` | `true` | Enemies and bosses get extra health for every extra player in the room. | `enemyhpscaling`, `hpscaling` |
| `BossHealthScalingPercent` | `75` | Extra health of bosses for the first extra player, in percent (0 to 1000). | `bosshppercent`, `bosshpscale` |
| `EnemyHealthScalingPercent` | `50` | Extra health of normal enemies for the first extra player, in percent (0 to 1000). | `enemyhppercent`, `enemyhpscale` |
| `HealthScalingFalloffPercent` | `20` | How much less health each extra player adds than the one before, in percent (0 to 100). Bosses with 2, 3, 4 and 5 players: 1.75, 2.35, 2.83 and 3.21 times the health. | `hpfalloff`, `hpscalingfalloff` |
| `EnemyHealthScalingMaxPlayers` | `0` | The most players that count for the extra health (`0` = no limit). | `hpscalingmaxplayers`, `hpscalingcap` |
| `EnemyHealthScaleDown` | `true` | The extra health goes away again when a player leaves the room. | `hpscaledown` |
| `EnemyAggroMode` | `0` | Who enemies go after: `0` the last attacker, then the closest player; `1` the closest player; `2` the last attacker; `3` as in the original game. | `aggro`, `aggromode` |
| `AggroLastHitSeconds` | `4` | How long they go after whoever hit them. Only matters for mode `0`. | `aggrolasthit`, `aggroseconds` |

### Players
| Setting | Default | Meaning | Also accepted |
|---|---|---|---|
| `DisplayNames` | `true` | Names are shown above the players. | `names` |
| `AllowSkins` | `true` | Players may use skins (see [Skins](#skins)). | `skins` |
| `AlwaysShowMapIcons` | `false` | Everybody is always shown on the map. | `globalmapicons` |
| `OnlyBroadcastMapIconWithCompass` | `true` | Others see you on their map while you wear the Compass. If this and `AlwaysShowMapIcons` are both off, nobody is shown. | `compassicon`, `compassicons` |
| `AllowTeleport` | `false` | Everybody may use `/tp`. Admins always can. | `teleport`, `tp` |
| `AllowReturn` | `true` | Everybody may use `/return`. The host always can. | `return`, `allowreturn` |

### World and Server
| Setting | Default | Meaning | Also accepted |
|---|---|---|---|
| `SharedTraps` | `false` | A trap or crumbling platform one player sets off goes off for everyone in the room. New Manhunt worlds start with it on. | `sharedtraps`, `traps` |
| `DonationPriceMultiplier` | `1` | What wishes that ask for a donation cost (0.1 to 10): `2` is twice the normal price. | `donationprice`, `donations` |
| `EnforceVersion` | `true` | Only players with exactly the same version (number and commit) can join. | `enforceversion`, `versioncheck` |

### Notifications
What the chat tells everybody, each line with a small picture before the name it belongs to. These can be changed at
any time; each player can also turn all of it off for themselves ("Chat Notifications").

In **Manhunt** all of them are off unless chosen: a line that is on goes to everybody, hunters too, so it tells hunters
what runners do. They are rules of the match: chosen when the world is made or in the lobby, locked while it runs. What
hunters are given or do themselves is not told. The hunters' notices stay as the match sets them: a hunter who gets a
notice about a beaten boss, an opened way, an ability, mask or needle gets no line about the same thing; runners get the
line. The defaults below are those of the other game modes.

| Setting | Default | Meaning | Also accepted |
|---|---|---|---|
| `NotifyBosses` | `true` | Who defeated a boss. What you receive from it is always said. | `newsbosses` |
| `NotifyGauntlets` | `true` | Who won a gauntlet. | `newsgauntlets` |
| `NotifyFleas` | `true` | Who rescued a flea, and how many are saved. | `newsfleas` |
| `NotifyWishes` | `true` | Who completed a wish. | `newswishes` |
| `NotifyStations` | `true` | Who opened a station or another way. | `newsstations` |
| `NotifyActs` | `true` | That a new act has begun. | `newsacts` |
| `NotifyAbilities` | `true` | Who got an ability or a crest. | `newsabilities` |
| `NotifyUpgrades` | `true` | Who got more masks or silk, a Silk Heart or a better needle. | `newsupgrades` |
| `NotifyTools` | `true` | Who got a new tool or silk skill. Upgrades of a tool and refills are not said. | `newstools` |

### Player vs. Player
| Setting | Default | Meaning | Also accepted |
|---|---|---|---|
| `IsPvpEnabled` | `false` | Players can hurt each other. | `pvp` |
| `TeamsEnabled` | `false` | Players can pick a team with `/team`. Teammates cannot hurt each other. | `teams` |

The masks that a player loses when another player hits them, if `IsPvpEnabled` is on:

| Setting | Default | Meaning | Also accepted |
|---|---|---|---|
| `NeedleDamage` | `1` | Needle | `needledmg` |
| `NeedleStrikeDamage` | `2` | Needle Strike | `needlestrikedmg`, `strikedmg`, `artdmg` |
| `SilkSpearDamage` | `1` | Silkspear | `silkspeardmg`, `speardmg` |
| `ThreadStormDamage` | `1` | Thread Storm | `threadstormdmg`, `stormdmg` |
| `CrossStitchDamage` | `1` | Cross Stitch | `crossstitchdmg`, `stitchdmg`, `parrydmg` |
| `SharpDartDamage` | `1` | Sharpdart | `sharpdartdmg`, `dartdmg` |
| `RuneRageDamage` | `1` | Rune Rage | `runeragedmg` |
| `PaleNailsDamage` | `1` | Pale Nails | `palenailsdmg`, `palenaildmg`, `paledmg` |
| `VoltFilamentDamage` | `1` | Volt Filament: extra **half** masks on silk skills, rounded down | `voltfilamentdmg`, `voltdmg`, `filamentdmg`, `voltmodifier`, `voltmod` |
| `ShamanDamage` | `1` | Shaman Crest: extra **half** masks on silk skills, rounded down | `shamandmg`, `shamanmodifier`, `shamanmod` |
| `StraightPinDamage` | `1` | Straight Pin | `straightpindmg`, `pindmg`, `pindamage` |
| `ThreefoldPinDamage` | `1` | Threefold Pin | `threefoldpindmg`, `threepindmg`, `threepindamage` |
| `LongpinDamage` | `1` | Longpin | `longpindmg` |
| `TacksDamage` | `1` | Tacks | `tackdmg`, `tacksdmg`, `tackdamage` |
| `WardingBellDamage` | `1` | Warding Bell | `wardingbelldmg`, `bindbelldmg`, `belldmg` |
| `ClawMirrorDamage` | `1` | Claw Mirror | `clawmirrordmg`, `mirrordmg`, `mirror1dmg` |
| `ClawMirrorUpgradedDamage` | `1` | Claw Mirrors (upgraded) | `clawmirrorupgradeddmg`, `mirror2dmg` |
| `SawtoothCircletDamage` | `1` | Sawtooth Circlet | `sawtoothcircletdmg`, `circletdmg`, `umbrelladmg` |
| `PoisonBrewDamage` | `1` | Cloud of poisoned Flea Brew | `poisonbrewdmg`, `brewdmg`, `fleabrewdmg` |

### Skins
Skins are not finished. You can change the skin ID with `/skin`, but it will most likely not work correctly.

## Standalone server
It is possible to run a standalone server on Windows, Linux and Mac.
The server must be built from the same version of SSMP-Resynced as the one the players use.
The server downloads of the original project do not fit.

Download `SSMP_Resynced_Server-….zip` from the same [release](https://github.com/TeeganKrieger/SSMP/releases) as the mod. It runs on
Windows, Linux and Mac and needs the [.NET 9.0 runtime](https://dotnet.microsoft.com/en-us/download/dotnet/9.0).
To build it yourself, run `dotnet publish SSMPServer -c Release -o server` in the folder of this repository.

Start it from a terminal in its folder with `dotnet SSMPServer.dll [port]`.
Without a port it uses the one in `consolesettings.json`, which is `26960` until you change it.
The first line shows the full version and the port. Players need exactly that version.

### Starting and choosing a world
The server saves the game of everybody who plays on it, in a folder called `worlds` beside the program.
A "world" is one playthrough: what has happened in the game (levers, walls, bosses, shared quests) and the characters of the people who play it.

1. Start the server once. It creates `consolesettings.json` (and `serversettings.json`) and a new world called `world`.
2. To play another world, stop the server (`exit`), open `consolesettings.json`, change `"World"` to the name you want and start it again.
   A name that does not exist yet creates a new world. An empty name (`""`) means nothing is saved at all.
3. `"Port"` in the same file is the port that is used if you give none on the command line.
4. `"Gamemode"` (`standard` or `steelsoul`), `"Preset"` and `"Rules"` count for a new world only. A Manhunt world
   cannot be created here.
5. `"FullSynchronisation"` only matters without a world (empty name). With a world it is always on.

### Joining
In the game, open the multiplayer menu, choose "Join a Game" and "Direct Connection" and enter the address of the server's machine and the port.
Then pick one of your characters from the server's list or make a new one.
For players outside your own network, the UDP port has to be open and forwarded to that machine.

Players join with the same version of the mod as the server. Anybody else is refused and told both versions.

Stop the server with `exit` (or Ctrl+C), so that everything is written.
If a world file is damaged, the server loads an older copy, keeps the damaged file and tells the players.
If it cannot write the world (for example because the disk is full), it tells the players too.

The server will also read/create a server settings file called `serversettings.json`, which can be changed to control the server settings as listed under [Settings](#settings).
Alternatively, type `set <name> <value>` in the server's window. `help` lists all commands.

### Managing the server in a browser
The server has a web page for its settings, the players who are online, and the worlds and characters.
It is on by default and only reachable from the server's own machine.
The server's window says where to open it, normally [http://localhost:26980/](http://localhost:26980/).

- **Password**: at the first start one is made and shown once in the server's window (not in the log files).
  Note it down. `webpassword` in that window makes a new one, `webpassword <your own>` sets yours (12 signs or more).
  Only a salted hash of it is kept, in `webpassword.json`.
- **Settings** apply at once, are saved to `serversettings.json` and reach all players.
- **Players** can be kicked, banned (`unban` in the server's window takes it back) and made admins.
- **World**: characters and worlds can be renamed and deleted, but not the ones in use.
- **Map**: shows where everybody is, whatever the settings for map icons and the Compass say. It is only for those who
  can log in here. The picture is the sketch map of [scripterswar.com](https://scripterswar.com/silksong/map?image=sketch)
  (artwork by Team Cherry). Your browser loads it from there once you open the section; the server neither has nor
  passes on any of it, and tells that site nothing. Without that site there is only the list of players and areas.
  Hornet's face comes from the game of one of the players, who is asked for it once somebody is logged in here. The
  server keeps it in memory only. Until then, or if there is none, a plain figure is shown.
- **Controller**: works too, once you press a button. Stick or D-pad move and change values, the lower button selects,
  the right one goes back, the upper one resets a setting, the shoulder buttons change the section. Typing needs a
  keyboard. Browsers may offer controllers only on `localhost` or over HTTPS.

In `consolesettings.json`:

| Setting            | Default       | Meaning                                                                                       |
|--------------------|---------------|-----------------------------------------------------------------------------------------------|
| `WebPage`          | `true`        | `false` switches the page off.                                                                |
| `WebPagePort`      | `26980`       | Its TCP port, not the port of the game. If it is taken, the server runs without the page.     |
| `WebPageAddress`   | `"localhost"` | The IP address to listen on. Anything else than `localhost` is open to others, see below.     |
| `WebPageHostNames` | `""`          | Further names the page is opened under (a domain), separated by commas.                       |
| `WebPageMap`       | `true`        | `false` removes the map; the page then loads nothing from other sites.                        |
| `WebPageMapSource` | `null`        | Only needed if the map's site changes its picture, see below.                                 |

`WebPageMapSource` replaces single built-in values, everything in it may be left out:
`{ "Tiles": "https://…/{z}_{x}_{y}.webp?v=2", "Page": "https://…", "Scale": 19.2, "X": 197.9, "Y": 673.9, "Areas": { "Bay_Fort": { "Scale": 19.3, "X": 504.8, "Y": 832.8 } } }`.
`X` and `Y` are where the middle of the first town is on the picture; `Areas` are the islands that it shows apart
(all built-in values are in `SSMPServer/Web/SketchMap.cs`).

A file from an older version does not have these lines: the defaults apply, add a line to change one.

**From another machine**: the page is plain HTTP, so password and session could be read on the way.
Leave `WebPageAddress` as it is and use one of these:

- An SSH tunnel: `ssh -L 26980:localhost:26980 you@your-server`, then open `http://localhost:26980/` on your machine.
  The number must be the same on both sides, the server checks it.
- A reverse proxy with HTTPS. It has to pass on the name (nginx: `proxy_set_header Host $http_host;` with
  `proxy_pass http://127.0.0.1:26980;`), and that name goes into `WebPageHostNames`.
  Everybody behind the proxy then shares the limit of login attempts (5 wrong ones in 5 minutes).

### Commands of the server
Type these in the server's window, without a `/`. Names with spaces go in "quotes".
In addition to the commands for admins [above](#commands) there are:
- `exit`: Stop the server and disconnect its players.
- `log [log level(s)]`: Choose which log messages are shown.
- `saveworld`: Write the world to disk now (it also happens by itself).
- `characters`: List the characters of the world and who played them last.
- `characters rename <name> <new name>`: Rename a character.
- `characters delete <name> <name>`: Delete a character. You give the name twice to confirm.
- `worlds`: List the saved worlds; `*` marks the one being played.
- `worlds rename <name> <new name>`: Rename a world.
- `worlds delete <name> <name>`: Delete a world. It is only moved to the folder `worlds/deleted`, from where you can move it back by hand.

A character somebody is playing and the world the server has open cannot be renamed or deleted.
To rename or delete the open world, first change `"World"` to another one and restart.

### Admins
`auth <player name>` makes a connected player an admin (`deauth` takes it back).
Admins see "Rename" and "Delete" in the list of characters (join again after being made an admin),
and can use `/characters` in the game's chat. Worlds can only be renamed or deleted in the server's window.

## Contributing
Please read the [contributing guide](CONTRIBUTING.md), and [how branches and releases work](docs/releasing.md).
How the parts of this version work is described in [docs](docs), and the changes are listed in [CHANGELOG.md](CHANGELOG.md).

Please do not report problems with SSMP-Resynced to the original project. This repository has no issue page yet.

## License and origin
### Credits
SSMP was created by **[Extremelyd1](https://github.com/Extremelyd1)**, who also made [HKMP](https://github.com/Extremelyd1/HKMP), the
multiplayer mod for Hollow Knight. Players that see each other, networking, Steam, the chat, teams, the standalone server, and
the first synchronization of enemies all come from that project. Its history also has work by Panayiotis Stylianopoulos,
Liparakis, BobbyTheCatfish, fireb0rngg, Michael Harvey and bsendpacket. If you like this fork, please support the
original: [Patreon](https://www.patreon.com/Extremelyd1), [Discord](https://discord.gg/KbgxvDyzHP).

Hollow Knight: Silksong is by Team Cherry. This mod is not made or endorsed by them.

### License
SSMP-Resynced is a modified version of [SSMP](https://github.com/Extremelyd1/SSMP) by Extremelyd1 and contributors, licensed
under the [GNU Lesser General Public License, version 2.1](LICENSE) or later.
It also contains the original project's `entity-sync` branch, on which the synchronization of enemies is based.
What was changed, when, and from which version of the original is listed in [CHANGELOG.md](CHANGELOG.md) and at the top
of the modified files. The source code of this version is at <https://github.com/TeeganKrieger/SSMP>; the version a
build shows ends in the commit it was made from.
The licenses of the libraries that go along with it are in [THIRD-PARTY-LICENSES.md](THIRD-PARTY-LICENSES.md).

SSMP is a game modification for Hollow Knight: Silksong that adds multiplayer.  
Copyright (C) 2026  Extremelyd1

    This library is free software; you can redistribute it and/or
    modify it under the terms of the GNU Lesser General Public
    License as published by the Free Software Foundation; either
    version 2.1 of the License, or (at your option) any later version.

    This library is distributed in the hope that it will be useful,
    but WITHOUT ANY WARRANTY; without even the implied warranty of
    MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the GNU
    Lesser General Public License for more details.

    You should have received a copy of the GNU Lesser General Public
    License along with this library; if not, write to the Free Software
    Foundation, Inc., 51 Franklin Street, Fifth Floor, Boston, MA  02110-1301
    USA
