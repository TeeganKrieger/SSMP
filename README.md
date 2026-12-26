<!--
This file is part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
Changes:
2026-12-20 to 2026-12-25: documented difficulty, teleport, worlds, saves, menus, commands, server and settings
2026-12-25: added the section on license and origin
-->
# SSMP <img src="res/round_icon.svg" width="52" align="right">

## What is Silksong Multiplayer?
As the name might suggest, Silksong Multiplayer (SSMP) is a multiplayer mod for the popular 2D action-adventure game Hollow Knight: Silksong.
The main purpose of this mod is to allow people to host games and let others join them in their adventures.
There is a dedicated [Discord server](https://discord.gg/KbgxvDyzHP) for the mod where you can ask questions or generally talk about the mod.
Moreover, you can leave suggestions or bug reports. The latest announcements will be posted there.

## License and origin
This is a modified version of [SSMP](https://github.com/Extremelyd1/SSMP) by Extremelyd1 and contributors, licensed
under the [GNU Lesser General Public License, version 2.1](LICENSE) or later.
What was changed, when, and from which version of the original is listed in [CHANGELOG.md](CHANGELOG.md) and at the top
of the modified files. The source code of this version is at <https://github.com/TeeganKrieger/SSMP> (branch `dev`).
The releases and the Thunderstore package mentioned below are those of the original project, not of this version.

## Install
### Thunderstore
When using an installer that is compatible with Thunderstore, everything should work auto-magically.

### Manual install
SSMP works with the [BepInExPack for Silksong](https://thunderstore.io/c/hollow-knight-silksong/p/BepInEx/BepInExPack_Silksong/) 
found on the [Silksong Thunderstore community](https://thunderstore.io/c/hollow-knight-silksong).
Follow the instructions for the BepInExPack on Thunderstore and once completed, do the following:
- Make a new directory named `SSMP` in the BepInEx plugins folder found: `path\to\Hollow Knight Silksong\BepInEx\plugins\`
- Unzip the `SSMP.zip` file from the [releases](https://github.com/Extremelyd1/SSMP/releases) into this new directory
  - Make sure that all `.dll` files are in the `SSMP` directory without any additional directories

## Usage
The mod can be accessed by using the "Start Multiplayer" option in the main menu of the game.
Choose "Host a Game" to open one of your worlds for others, or "Join a Game" to play in the world of somebody else.
Then choose how you find each other: through Steam, with a lobby code, or by address and port.
Your name and your own difficulty are set on the first page too.

To go on alone with a multiplayer character, choose "Start Game" and select an empty save slot: below it is "Import from Multiplayer".
It copies the character with its world into that slot; the multiplayer character stays as it is.
Existing saves are never replaced. The choice only appears if no file of the slot is left in the game's save folder.
Otherwise a line below the slot says that files of an old save are left: a slot that you cleared in the game still has backups there (such as `user2.dat.bak1`); move them to another folder first.

### Steam Support
SSMP fully supports Steam networking.
This means you can easily host a game and invite your friends through the Steam overlay without worrying about port forwarding or IP addresses.
- **Hosting**: Choose "Host a Game", "Steam Friends" and who can join.
- **Inviting**: Once hosting, you can use the Steam overlay to invite friends, or use the `/invite` command in-game.
- **Joining**: Friends can join your game directly through their Friends list or by accepting your invite.

### Matchmaking Service (MMS)
The mod includes a built-in server browser powered by our Matchmaking Service.
- **Lobby Code**: Choose "Host a Game" and "Lobby Code". Others enter the code from your chat under "Join a Game".
- **Lobby Browser**: You can browse public lobbies under "Join a Game" and "Public Lobbies".
- **Hole Punching**: The MMS facilitates NAT hole-punching, which allows players to connect to each other directly (P2P) without needing to port forward in most cases.

### Direct Connection & LAN
For those who prefer a traditional connection, you can still connect directly via IP address.
- **Hosting**: Choose "Host a Game" and "Address and Port", and forward the port (default `26960`) on your router to your device.
- **LAN**: Playing on the same local network works out of the box.
- **VPN**: Tools like [Hamachi](https://vpn.net) can be used to simulate a LAN over the internet.

If you start hosting or joining a server, the mod will prompt you to select a save file to use.
This save file is only used locally and will not synchronise with the server.

### Commands
The mod features a chat window that allows users to enter commands.
The chat input can be opened with a key-bind (`Y` by default), which features the following commands:
- `/help`: Show the list of available commands.
- `/list`: List the names of the currently connected players.
- `/invite` or `/inv`: Open Steam's invite dialog to invite friends to your lobby.
- `/addon <enable|disable|list> [addon(s)]`: Enable, disable, or list client addons.
- `/set <setting name> [value]`: Read or write a setting with the given name and value.
- `/skin <skin ID>`: Change the currently used skin ID for the player.
- `/team <None|Moss|Hive|Grimm|Lifeblood>`: Change the team that the player is on.
- `/announce <message>`: Broadcast a chat message to all connected players (Admin only).
- `/kick <auth key|username|ip address>`: Kick a player (Admin only).
- `/ban <auth key|username>`: Ban a player (Admin only).
- `/unban <auth key>`: Unban a player (Admin only).
- `/banip <auth key|username|ip address>`: Ban an IP address (Admin only).
- `/unbanip <ip address>`: Unban an IP address (Admin only).
- `/debug`: Output various debug information to the log.

### Authentication/authorization
Each user will locally generate an auth key for authentication and authorization.
This key can be used to whitelist and authorize specific users to allow them to join
the server or execute commands that require higher permission.

- `/whitelist [args]`: Manage the whitelist with following options:
    - `on|off`: Enable/disable the whitelist.
    - `add|remove [name|auth key]`: Add/remove a user.
    - `clear [prelist]`: Clear the whitelist.
- `/auth <name|auth key>`: Authorize a player.
- `/deauth <name|auth key>`: De-authorize a player.

### Standalone server
It is possible to run a standalone server on Windows, Linux and Mac.
The server must be built from the same version of this mod as the one the players use.
The downloads on the page of the original project do not fit: they know no worlds, and players of this version are refused there.

To build it, install the .NET 9.0 SDK and run `dotnet publish SSMPServer -o server` in the folder of this repository.
The finished server is then in the folder `server`. The program file made this way runs on the kind of system it was built on;
`dotnet SSMPServer.dll` works on Windows, Linux and Mac.

The standalone server can be run using .NET 9.0.
On a machine that only runs a finished server, the [.NET 9.0 runtime](https://dotnet.microsoft.com/en-us/download/dotnet/9.0) is enough.

Start it from a terminal in its folder with `dotnet SSMPServer.dll [port]`.
Without a port it uses the one in `consolesettings.json`, which is `26960` until you change it.
The first line shows the full version and the port. Players need exactly that version.

#### Starting and choosing a world
The server saves the game of everybody who plays on it, in a folder called `worlds` beside the program.
A "world" is one playthrough: what has happened in the game (levers, walls, bosses, shared quests) and the characters of the people who play it.

1. Start the server once. It creates `consolesettings.json` (and `serversettings.json`) and a new world called `world`.
2. To play another world, stop the server (`exit`), open `consolesettings.json`, change `"World"` to the name you want and start it again.
   A name that does not exist yet creates a new world. An empty name (`""`) means nothing is saved at all.
3. `"Port"` in the same file is the port that is used if you give none on the command line.
4. `"FullSynchronisation"` only matters without a world (empty name). With a world it is always on.

#### Joining
In the game, open the multiplayer menu, choose "Join a Game" and "Address and Port" and enter the address of the server's machine and the port.
Then pick one of your characters from the server's list or make a new one.
For players outside your own network, the UDP port has to be open and forwarded to that machine.

Players join with the same version of the mod as the server. Anybody else is refused and told both versions.

Stop the server with `exit` (or Ctrl+C), so that everything is written.
If a world file is damaged, the server loads an older copy, keeps the damaged file and tells the players.
If it cannot write the world (for example because the disk is full), it tells the players too.

The server will also read/create a server settings file called `serversettings.json`, which can be changed to control the server settings as listed in the following section.
Alternatively, type `set <name> <value>` in the server's window. `help` lists all commands.

#### Managing the server in a browser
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

#### Commands of the server
Type these in the server's window, without a `/`. Names with spaces go in "quotes".
In addition to the commands described above there are:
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

#### Admins
`auth <player name>` makes a connected player an admin (`deauth` takes it back).
Admins see "Rename" and "Delete" in the list of characters (join again after being made an admin),
and can use `/characters` in the game's chat. Worlds can only be renamed or deleted in the server's window.

### Settings
There are a lot of configurable settings that can change how the mod functions.

The host and server admins can change them in the game: pause and choose "Server Settings". The entry is only there
while you are connected and allowed. Each row shows its help text and default; a value that differs from the default
is colored. Left and right change a value (hold to go faster), "Reset" sets one back, "Reset all" all of them.
Changes apply at once for everybody and are saved. Unlike in single player, the game goes on while the menu is open,
and it closes if you are hit.

The values below can be read and modified by the `/set` command described above.
All names for the settings are case-insensitive, but are written in case for clarity.
- `IsPvpEnabled`: whether player vs. player damage is enabled.
    - Aliases: `pvp`
- `AlwaysShowMapIcons`: whether player's map locations are always shared on the in-game map.
    - Aliases: `globalmapicons`
- `OnlyBroadcastMapIconWithWaywardCompass`: whether a player's map location is only shared when they have the Wayward Compass charm equipped.
  Note that if map locations are always shared, this setting has no effect.
    - Aliases: `compassicon`, `compassicons`, `waywardicon`, `waywardicons`
- `DisplayNames`: Whether overhead names should be displayed.
    - Aliases: `names`
- `TeamsEnabled`: Whether player teams are enabled.
  Players on the same team cannot damage each other.
  Teams can be selected from the client settings menu.
    - Aliases: `teams`
- `AllowSkins`: Whether player skins are allowed.
  If disabled, players will not be able to use a skin locally, nor will it be transmitted to other players.
    - Aliases: `skins`
- `EnforceVersion`: Whether players that run a different SSMP version (version number plus git commit) than the server
  are refused when joining. Default on.
    - Aliases: `enforceversion`, `versioncheck`
- `EnemyHealthScaling`: Whether enemies and bosses have more health when more players are in the same room.
    - Aliases: `enemyhpscaling`, `hpscaling`
    - Default: true
- `BossHealthScalingPercent`: The extra health, in percent, that bosses have for each additional player in the room.
    - Aliases: `bosshppercent`, `bosshpscale`
    - Default: 75
- `EnemyHealthScalingPercent`: The same for normal enemies.
    - Aliases: `enemyhppercent`, `enemyhpscale`
    - Default: 50
- `EnemyHealthScalingMaxPlayers`: The most players that count for the extra health (0 = no limit).
    - Aliases: `hpscalingmaxplayers`, `hpscalingcap`
    - Default: 4
- `EnemyHealthScaleDown`: Whether the extra health goes down again when a player leaves the room.
    - Alias: `hpscaledown`
    - Default: true
- `NeedleDamage`: The number of masks of damage that a player's needle swing deals.
    - Aliases: `needledmg`
    - Default: 1
- `NeedleStrikeDamage`: The number of masks of damage that Needle Strikes deal.
    - Aliases: `needlestrikedmg`, `strikedmg`, `artdmg`
    - Default: 2
- `VoltFilamentDamage`: The number of extra half-masks of damage that silk skills with volt filament should deal.
  Damage is rounded down after modifiers.
    - Aliases: `voltfilamentdmg`, `voltdmg`, `filamentdmg`, `voltmodifier`, `voltmod`
    - Default: 1
- `ShamanDamage`: The number of extra half-masks of damage that silk skills on shaman crest should deal.
  Damage is rounded down after modifiers.
    - Aliases: `shamandmg`, `shamanmodifier`, `shamanmod`
    - Default: 1
- `CrossStitchDamage`: The number of masks of damage that Cross Stitch deals.
    - Aliases: `crossstitchdmg`, `stitchdmg`, `parrydmg`
    - Default: 1
- `PaleNailsDamage`: The number of masks of damage that Pale Nails deals.
    - Aliases: `palenailsdmg`, `palenaildmg`, `paledmg`
    - Default: 1
- `RuneRageDamage`: The number of masks of damage that Rune Rage deals.
    - Aliases: `runeragedmg`
    - Default: 1
- `SharpDartDamage`: The number of masks of damage that Sharpdart deals.
    - Aliases: `sharpdartdmg`, `dartdmg`
    - Default: 1
- `SilkSpearDamage`: The number of masks of damage that Silk Spear deals.
    - Aliases: `silkspeardmg`, `speardmg`
    - Default: 1
- `ThreadStormDamage`: The number of masks of damage that Thread Storm deals.
    - Aliases: `threadstormdmg`, `stormdmg`
    - Default: 1
- `WardingBellDamage`: The number of masks of damage that the Warding Bell deals.
    - Aliases: `wardingbelldmg`, `bindbelldmg`, `belldmg`
    - Default: 1
- `ClawMirrorDamage`: The number of masks of damage that the base Claw Mirror deals.
    - Aliases: `clawmirrordmg`, `mirrordmg`, `mirror1dmg`
    - Default: 1
- `ClawMirrorUpgradedDamage`: The number of masks of damage that the upgraded Claw Mirrors deal.
    - Aliases: `clawmirrorupgradeddmg`, `mirror2dmg`
    - Default: 1
- `SawtoothCircletDamage`: The number of masks of damage that Sawtooth Circlet deals.
    - Aliases: `sawtoothcircletdmg`, `circletdmg`, `umbrelladmg`
    - Default: 1
- `PoisonBrewDamage`: The number of masks of damage that a cloud from the poisoned Flea Brew deals.
    - Aliases: `poisonbrewdmg`, `brewdmg`, `fleabrewdmg`
    - Default: 1
- `StraightPinDamage`: The number of masks of damage that a Straight Pin deals.
    - Aliases: `straightpindmg`, `pindmg`, `pindamage`
    - Default: 1
- `ThreefoldPinDamage`: The number of masks of damage that a Threefold Pin deals.
    - Aliases: `threefoldpindmg`, `threepindmg`, `threepindamage`
    - Default: 1
- `LongpinDamage`: The number of masks of damage that a Longpin deals.
    - Aliases: `longpindmg`
    - Default: 1
- `TacksDamage`: The number of masks of damage that Tacks deal.
    - Aliases: `tackdmg`, `tacksdmg`, `tackdamage`
    - Default: 1

### Skins
The system for skins is currently not implemented entirely.
While it is possible to change skin IDs using the command system, it will most likely not work correctly.

## Contributing
There are a few ways you can contribute to this project, which are all outlined below.
Please also read and adhere to the [contributing guide](https://github.com/Extremelyd1/SSMP/blob/master/CONTRIBUTING.md).

### Github issues
If you have any suggestions or bug reports, please leave them at the [issues page](https://github.com/Extremelyd1/SSMP/issues).
Make sure to label the issues correctly and provide a proper explanation.
Suggestions or feature requests can be labeled with "Enhancement", bug reports with "Bug", etc.

## Patreon
If you like this project and are interested in its development, consider becoming a supporter on
[Patreon](https://www.patreon.com/Extremelyd1). You will get access to development posts, sneak peeks
and early access to new features. Additionally, you'll receive a role in the Discord server with access
to exclusive channels.

## Copyright and license
HKMP is a game modification for Hollow Knight that adds multiplayer.  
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
