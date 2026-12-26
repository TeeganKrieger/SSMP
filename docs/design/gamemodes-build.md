# Gamemodes: how it is built

Rules: `gamemodes-and-settings.md` (the owner told us on 2026-12-25 to build steps 1 to 5; its proposals count as
agreed, server settings belong to the world). Manhunt is NOT part of this: only keep the enum value.
The shared core is done and is the contract: `Game/World/WorldRules.cs` (rules, presets, locks), `RunState.cs`
(Steel Soul state and actions, packets `Run`), new fields in `WorldSave.cs` and `WorldMessages.cs`,
`Game/Client/Spectate/IWorldSpectator.cs`, `WorldSession.Gamemode/Rules`, `ServerWorldManager.Gamemode/Rules`,
`WorldAdmin.SetDifficulty`. Do not change the contract alone; report what is missing.

## Flow

* **Creating a world:** the menus build it with `WorldSave.Create(name, mode, rules, settings)`. The settings start from
  the host's current ones. The standalone server takes gamemode, preset or single rules of a NEW world from its config,
  ignores them for an existing world, and says so in the log.
* **Opening a world:** the server applies `save.Settings` to its `InternalServerSettings` (null: the world adopts the
  present ones) and `RuleCatalog.ApplyFixed`. Every change of a setting is stored in the world as well. With a world
  open, the settings file of the standalone server only gives the defaults of new worlds.
* **Locks:** `RuleCatalog.LockOf`. The SERVER refuses a locked or fixed setting on every way in (`/set`, settings menu,
  the old settings packet, web page, addon API). `/tp` and `/return` have no exception for admins or host in Steel Soul.
* **Difficulty:** belongs to the character. The pick brings it only for a new character or one without any; the server
  checks it with `RuleCatalog.Refuses`, and the client applies what `CharacterPickResult.Difficulty` and later
  `WorldMessageKind.Difficulty` say. The client sends no profile of its own any more when a world is open; the old
  packet is then ignored. Admin changes only in Standard, also for characters that are offline, during a boss fight
  applied when the fight is over, with a chat line to everybody and an entry in `DifficultyLog`.
* **Steel Soul:** the server owns the state. It sends `RunStatus` to everybody on every change (cocoon silk at most 4
  times a second) and after a pick. Clients send `RunAction`s; anything that does not fit the state is ignored.
  * Dying: the client stops the game's own death (as going down does), keeps rosaries, items, silk spool and
    deliveries, sends `Died`, and watches with `IWorldSpectator`. `permadeathMode` is On from the first moment of the
    character and stays On while Bound; Dead only when Fallen, and never through the game's own Game Over way.
    The character's save must stay valid the whole time: a crash or quit while Bound leaves a Bound character.
  * In a boss fight with others alive: down as today. Won and `GetUpAfterBoss`: gets up as today. Otherwise the end of
    the fight, won or lost, sends `Died`.
  * Fill: the server adds what the client reports (at most 5 per message), clients count needle hits at
    `HeroController.SilkGain(HitInstance)` only; that silk does not go to the own spool.
  * Rest with a full cocoon: the server makes the character Alive with `Wake` set. Its client loads that bench, half the
    masks, no silk, sends `Woke`. Offline: happens after the next pick, before play starts.
  * Lost masks: `maxHealth` is lowered after `CharmUpdate`, never `maxHealthBase`, never below `WorldRules.LeastMasks`.
  * Run over: nobody Alive, and nobody away who is Alive and `Counts` (somebody new without a boss win does not keep it going;
    but while no character of the world `Counts` yet, every Alive one does). Then all are Fallen and `RunOver`.

## Parts

| Part | Branch | Owns |
|---|---|---|
| A Server | `feat/modes-server` | `Game/Server/**`, `Game/Command/Server/**`, `SSMPServer/**` without `Web/**`, `Game/World/**`; the tests in the copy of `worldtest` |
| B Menus and web | `feat/modes-ui` | `Ui/**`, `Game/Client/ServerSettingsLink.cs`, `SSMPServer/Web/**`; the tests in the copy of `webtest` |
| C Steel Soul client | `feat/modes-client` | `Game/Client/Run/**` (new), `Difficulty/**`, `World/**`, `BossDeath/**`, `Save/**`, `Teleport/ClientReturnManager.cs`, the wiring in `ClientManager` |
| D Spectating anywhere | `feat/modes-spectate` | `Game/Client/Spectate/**` (new), `Teleport/ClientTeleportManager.cs`, what other client parts and the server need to know about a spectator (small, marked changes in `ServerManager` and entity code) |
