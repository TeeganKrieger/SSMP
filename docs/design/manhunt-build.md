# Manhunt: how it is built

Rules: `gamemodes-and-settings.md`, section 5 (its proposals count as agreed; the owner said on 2026-12-25 to build it).
Read `gamemodes-build.md` first: Steel Soul is done and is the base. The shared core is the contract:
`Game/World/HuntState.cs` (state, actions, messages), the `Hunt...` rules, presets and locks in `WorldRules.cs`,
`WorldSave.Hunt`, packets `Hunt` (`ClientUpdateManager.AddHuntAction`, `ServerUpdateManager.AddHuntMessage`; handled as
`RunData`, read as `HuntAction` / `HuntMessage`). Do not change the contract alone; small additions are fine if you report them.

## Flow

1. **Lobby.** A Manhunt world opens in `HuntPhase.Lobby`. Whoever connects gets the `CharacterList` as always and a
   `HuntStatus`; the client then shows the lobby instead of the list of characters. Joining a match that runs: into the
   team they had, otherwise a hunter.
2. **Start** (host or admin; at least one runner and one hunter online). The server empties the world (new game: values,
   quests, boss rewards, characters, cocoons; same world ID, name, rules, members), locks rules and settings, draws random
   teams and the order, makes a character named after each player with the difficulty of the team, gives its ID in the
   receiver's own `HuntPlayer.Character`, and goes to `Loading`. Each client picks that character by itself.
3. **Loading -> Running:** once every runner sent `Loaded`, or after 90 seconds. Nobody can move before. The clock starts.
4. **Hunters** load at once too, but stay black and held (`Waiting`) with their countdown. As soon as any hunter is
   `Playing` they watch one with `IWorldSpectator` (only hunters are targets). When `SpawnAt` is reached the first spawn
   happens by itself at the start of the game; later ones after the choice of a station (`Stations`), or at the start if
   there is none or nothing was chosen for 30 seconds. The client sends `Spawn`, the server answers with `Playing`.
5. **Runners** play by `WorldRules.ForRunners()` with the code of Steel Soul (`ServerRunManager`, `RunManager`), but with
   `permadeathMode` Off. "Lives": a death costs one, the runner starts again at their bench after 5 seconds. "Clock":
   the same, and the time. Out: watch runners, or turn into a hunter with a NEW character (rule "infection").
6. **Pause:** `Paused` holds every player (no input, no damage, game not frozen), the clock stands; resuming counts down
   5 seconds. The world and the state are saved. The host may simply leave: opening the world later finds the match
   `Paused` with everybody's team. A team with nobody online pauses by itself and loses after 5 minutes of real time,
   unless a manager is online and paused it on purpose.
7. **End:** the server makes the `HuntRecap`, writes it to `recaps/` in the world's folder, sets `Lobby`. Clients show
   "The runners have won" or so for 8 seconds, go to the main menu WITHOUT losing the session, and the lobby opens with
   the recap. The host's server keeps running the whole time. If a client cannot keep the connection, it joins again by
   itself.

**Goal:** Act 1: the world value `act2Started`, set by a runner. Act 2 / 3: `HuntActionKind.Ending` from a runner's game with a
flag of `CompletedEndings` (Act2Regular 1, Act2Cursed 2, Act2SoulSnare 4; Act3Ending 8), checked against the state of the act.

**Secrecy:** the server never sends a hunter the place of a runner: no map icon, no room, no spectating, except in the same
room and as `Sightings`. Runners do not get the hunters' places either. Teammates see each other. The web page's map is
off during a match, `/tp`, `/return` and the boss join offer are off for everybody.

**What hunters cannot do:** pick up, buy, take wishes, move levers, set world values, hurt bosses, enter memories. Clients stop
it at the source; the server also ignores world values and entity damage to bosses from hunters.

## Parts

Branches from `feat/manhunt`; merged back by the main agent.

| Part | Branch | Owns |
|---|---|---|
| A Server | `feat/hunt-server` | `Game/Server/Hunt/**` (new), `Game/Server/**` except `Arena/**`, `Game/Command/Server/**`, `SSMPServer/**` without `Web/**`, `Game/World/**`; tests in `worldtest-hunt` |
| B Menus and web | `feat/hunt-ui` | `Ui/**`: lobby, recap, creating a Manhunt world, HUD of the match (clock, countdown, lifeline, choice of a station); `SSMPServer/Web/**`; tests in `webtest-hunt` |
| C Players | `feat/hunt-client` | `Game/Client/Hunt/**` (new), `World/**`, `Run/**`, `Spectate/**`, `Save/**`, `Teleport/**`, `Difficulty/**`, the wiring in `ClientManager` |
| D Fights | `feat/hunt-fights` | `Game/Client/Arena/**`, `Game/Client/BossDeath/**`, `Game/Client/BossJoin/**`, `Game/Client/Entity/**`, the `GamePatcher*` targeting files, `Game/Server/Arena/**` |

Between the parts:

* **B and C** meet at `Game/Client/Hunt/HuntLink.cs` (in the core): B draws what it says and calls its methods, C fills and
  answers it.
* **C and D** meet at `HuntLink` too: `OwnTeam`, `TeamOf(id)`, `IsPlaying(id)`, `Rules`, `ArenaClosed(scene)`.
* **A and D**: the server side of the arenas asks `ServerManager.HuntTeamOf(id)` (A writes it, D may stub it in its branch).
  D tells A who is inside a boss area (`ServerFightTracker` or a new event); A decides `ClosedArenas` and refuses hits
  from hunters who should not be there.
