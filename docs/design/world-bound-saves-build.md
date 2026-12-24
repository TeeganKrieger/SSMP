# World-bound saves: how it is built

Rules: `world-bound-saves.md`. This is the technical split. Core (done, `SSMP/Game/World/`): `WorldSave` (the file),
`WorldStore` (disk, backups, copies), `WorldMessages` (messages; `SendWorldMessage`/`WorldMessageEvent` on both
connection managers; on the client the event comes on the main thread, on the server on the receiving thread).

## Flow of a join

1. Client connects; `ServerInfo` as today, with the world overlay. The server sends `CharacterList`.
2. The client shows the list (`IWorldUi.PickCharacter`), sends `CharacterPick`. The server reserves the character under
   its lock and answers with `CharacterPickResult`. Refused: the list again, with the reason. A changed list is sent
   to everybody who is still picking.
3. With `Save`: the client loads it directly (`GameManager.LoadGameFromUI(slot, SaveGameData)`), else it starts a new
   game. Then the world overlay as today (`OnJoinSlotLoaded` -> `ApplyHostWorld`).
4. Every `GameManager.SaveGame` of the client: the JSON goes to the cache on disk and as `CharacterUpload` to the
   server, which stores it and answers `CharacterStored`. Quit to menu: wait for the last `CharacterStored` (max. 5 s)
   before disconnecting.
5. The character is free again when the player has left. An upload is only taken from the player who holds it.

**Connection lost before the last upload arrived:** the cache on disk keeps the JSON with world ID, character ID and
the `SaveCounter` it was based on. On the next pick of the same character the client offers it (`CharacterUpload` right
after the pick, before loading); the server takes it if nobody saved that character since. Else the server's stays.

## The host

The host is a client like all others, in the same process: chooses a world (`IWorldUi.PickWorld`), the server starts
with that `WorldSave`, then the host picks a character by the same flow. The world never comes from the host's own save
any more (`SeedWorldFromHost`, `NoteHostWorld` and the start from `GetCurrentSaveData` go away).

Folders: worlds in `<save dir>/ssmp/worlds` (standalone: `worlds` beside the program). The game's own slot files of a
session go to `<save dir>/ssmp/worlds-cache/user1.dat` (slot 1 there, never the default folder, never the old `ssmp`
slots). `MultiplayerSaveLocation` and `SaveOriginGuard` protect this as before.

## Parts

| Part | Branch | Owns |
|---|---|---|
| Server and standalone | `feat/worlds-server` | `Game/Server/**` save parts (new `Game/Server/World/ServerWorldManager.cs`), `SSMPServer/**`, `Game/World/**` |
| Client | `feat/worlds-client` | `Game/Client/Save/**`, new `Game/Client/World/WorldSession.cs`, the join code in `ClientManager`, `ModServerManager`'s start |
| Menus | `feat/worlds-ui` | `Ui/**`, new `Ui/World/**` |
| (Downed) | `feat/downed` | `Game/Client/BossDeath/**`, `Game/Server/BossDeath/**` |

The parts meet only in `IWorldUi` (below), `WorldMessages` and `ServerWorldManager`'s public methods:

```csharp
// Game/Server/World/ServerWorldManager.cs, owned by ServerManager as Worlds
void Open(WorldStore store, string folder);   // before Start; loads the world into ServerSaveData
void Close();                                  // on Stop: last save
```

`IWorldUi` (`SSMP/Game/World/IWorldUi.cs`) is what the client part calls and the menus implement; both sides can build
against it from the start (client: a test double that picks by launch option, which the harness needs anyway).

## What the server does with the messages

* A save is written on its own thread: one second after a change of the world, at once at every upload and pick.
* `CharacterUpload.Number` rises within one pick; a lower or equal one is answered but not stored.
* `CharacterUpload.BasedOn` is set only for the offline upload: taken if it is the version the server has, or if every
  version since was saved by the same computer. `CharacterStored.Refused` says it was not taken.
* No `CharacterStored` at all: the file could not be written; the client keeps its cache.
* `CharacterUpload.Final`: the copy of the world is sent before the answer if it is at most 1 MB compressed, else after
  it (a leaving client waits 5 s). Larger copies are also sent less often than once a minute.
* The host gets no copy: the world is on its computer.
* Without an opened world the server sends no `CharacterList`.
