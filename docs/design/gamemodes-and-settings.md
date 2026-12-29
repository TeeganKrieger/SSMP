# Gamemodes and settings

Status: **draft for the project owner, 2026-12-25. Nothing here is built.** Code facts were checked against
`feat/last-fixes` and the decompiled game 1.1.33502.

Each rule is marked:

* **[Decided]** the owner has said so.
* **[Proposed]** a suggestion, with the default we would build if nobody objects.
* **[Open]** needs an answer, see section 9.

## 1. Overview

A world gets a **gamemode** when it is created. The gamemode decides which rules exist, what they start at and which of
them can still be changed later. How hard the game is for one player belongs to that player's **character**.

| Gamemode | In one sentence | State |
|---|---|---|
| **Standard** | Explore Pharloom together; death costs what it costs in the game. | The mod as it is today |
| **Steel Soul** | Death is permanent unless the living bring you back; when nobody is left alive, the run is over. | Next to design and build |
| **Manhunt** | Runners try to complete a goal before the hunters kill them. | Later |

Who can change what:

| Level | Belongs to | Set when | Changed later by | Example |
|---|---|---|---|---|
| Gamemode | The world | World creation | Nobody **[Decided]** | Steel Soul |
| World rules | The world | World creation | Nobody **[Decided]** | Silk needed for a revival |
| Server settings | The world **[Proposed]** | Any time | Host and admins | Show player names |
| Character settings | The character | Character creation | Admins, in Standard only **[Decided]** | Damage taken |
| Personal settings | The player's PC | Any time | That player | Player name |

The same setting can be a world rule in one gamemode and a server setting in another. Boss health, for example, is
locked in Steel Soul but not in Standard.

## 2. World rules

* Chosen while creating the world, stored in its `save.json`, enforced by the server. **[Decided]**
* Everything about a gamemode is configurable. **[Decided]** Each gamemode offers **presets** first and a "Custom" page
  for single values. **[Proposed]**
* Shown before joining: gamemode and preset on the world and character screens, all values on a page behind them.
  Nobody should enter a permadeath world by surprise. **[Proposed]**
* A world stores **every** value, not only the changed ones, so a new default in a later version changes no existing
  world. A rule added by an update gets the value that keeps old worlds playing as before. **[Proposed]**
* A wrong value cannot be corrected. The way out is **"New world with these characters"**: a copy with its own world ID
  and different rules. A copy of a Steel Soul world is marked as such for good. **[Proposed]**

### Where today's server settings go **[Proposed]**

Today one set of server settings applies to whatever world is hosted (`serversettings.json` on the standalone server).
They would move into the world, since a Steel Soul and a Manhunt world on one PC need different values.

L = locked at creation, S = server setting, F = fixed by the gamemode.

| Setting | Standard | Steel Soul | Manhunt |
|---|---|---|---|
| Tougher with more players, extra boss and enemy health, player cap, easier when someone leaves | S | L | L (counts runners only) |
| If you die in a boss fight | S | F (section 4) | F (section 5) |
| Join a fight in progress | S | L | F (hunters walk in, 5.5) |
| Everyone gets boss rewards | S | L | F (hunters gain abilities, 5.4) |
| Who enemies go after, seconds they chase | S | L | L |
| Cost of donations | S | L | L |
| Teleport to other players | S | L, never while carrying a cocoon | F (off) |
| Return to the bench | S | L, never while carrying a cocoon | F (off) |
| Players can hurt each other, damage values | S | L | F (on), damage values L |
| Allow teams | S | S | F (runners and hunters) |
| Show everyone on the map, compass shows you | S | S | F (5.6) |
| Show player names | S | S | F (on screen only) |
| Allow skins, same mod version required | S | S | S |
| Shared traps and platforms | S (off) | L (off) | S (on in a new match) |

Two of these need care in Steel Soul:

* `/return` is a free escape from a lost position. In a boss fight it already counts as a death while down.
* Admins can always teleport today, whatever the setting. In Steel Soul and Manhunt that exception has to go.

## 3. Standard

The base gamemode: today's behaviour, with no new rules.

* World shared and server-authoritative, characters personal (`world-bound-saves.md`), quests by `quest-audit.md`.
* Boss fights: players go down and get up with 1 health when the boss is beaten (`downed.md`).
* Boss health +75% and enemy health +50% for the first extra player, each further one 20% less than the one before.
* All settings stay changeable while playing. Only the gamemode itself is locked.
* Difficulty is the one thing that changes: it moves to the character, where only admins can adjust it (section 6).

Existing worlds become Standard worlds with the settings the host uses at that moment.

## 4. Steel Soul

### 4.1 States of a character

| State | Meaning | Can play | Ends by |
|---|---|---|---|
| **Alive** | Normal play | Yes | Death |
| **Bound** | Dead, but can be brought back; the cocoon lies in the world | No, spectates | Revival, or the end of the run |
| **Fallen** | Dead with no revivals left | No, spectates for the rest of the run **[Decided]** | Never |

A character is Bound even while its player is offline. It can be revived then, and wakes at the next login.

**The run is over when no character is Alive.** All characters become Fallen and the world can only be looked at.

### 4.2 Death

1. The character becomes Bound. Its cocoon appears where the game would leave it, so a death in a pit or lava does not
   put it out of reach.
2. The player spectates anyone alive, anywhere in the world. **[Decided as the goal]** The camera is always that of the
   watched player; the dead do not scout on their own. **[Proposed]**
3. Everyone gets a message with the name and the area. The cocoon is marked on the map. **[Proposed]**

**Boss fights.** Players go down as in Standard. What a won fight does for them is a rule **[Decided: configurable]**:

* **Cocoon** (default **[Proposed]**): the downed leave their cocoon in the arena and have to be revived.
* **Get up:** as in Standard, with 1 health and nothing lost. It removes much of the danger from the hardest fights.

A lost fight makes everyone in it Bound, with either choice.

Deaths the game itself treats as non-lethal, such as those in memories, stay non-lethal.

### 4.3 Reviving: filling the cocoon **[Decided]**

A living player picks up the cocoon, gathers the silk it needs, and brings it back to the body of the dead player.

1. **Pick up.** One cocoon per carrier. No teleport, `/return` or fast travel while carrying.
2. **Fill.** Every silk the carrier earns with needle hits goes into the cocoon instead of their own spool. Repeated
   enemies count. **[Decided]**
3. **Risk.** The carrier cannot Bind until the player is back, also once the cocoon is full, and every hit taken spills
   silk. A full cocoon spills nothing. **[Decided 2026-12-26]**
4. **Revive. [Decided 2026-12-26]** With the full cocoon the carrier goes back to the body and binds it into it. The dead
   player wakes there. The body stays where the player died, however far the cocoon has been carried. Not during a boss
   fight. With the rule "Benches revive too" (off by default, Steel Soul and Manhunt each have their own) resting at any
   bench with a full cocoon revives as well, at that bench.

Silk needed, where `deaths` is how often **the player being revived** has died in this world **[Decided: grows with
deaths; numbers proposed]**:

    needed = base + increase x (deaths - 1)        Standard preset: 30 + 30 per further death

| Death | Silk needed | Needle hits, if none is spilled |
|---|---|---|
| 1st | 30 | about 30 |
| 2nd | 60 | about 60 |
| 3rd | 90 | about 90 |

Details, all **[Proposed]**:

* **Only silk from hits counts.** The game regenerates silk by itself with Silk Hearts, and gives it for some objects
  and items. If that counted, a carrier could fill the cocoon by standing still.
* **Resting before the cocoon is full spills some of its silk. The amount is a rule [Decided]**, half by default.
  Repeated enemies count and a bench brings enemies back, so without this the safest rescue is to fight beside a
  bench, rest, and repeat.
* **One cocoon at a time [Decided 2026-12-26].** How many one player can carry is a rule of Steel Soul and of Manhunt, 1
  by default. Several fill one after another in the order they were taken.
* **The carrier looks infested [Decided 2026-12-26]** until the cocoon is full: the silk bar is overgrown as by the game's
  Twisted Bud and holds 3 silk at most, and trying to Bind plays the game's animation for that. In black or white, not in
  the game's colors. With the rule "Carrier can heal" on there is none of this.
* **Whoever takes a cocoon keeps it [Decided 2026-12-26]** until its player is back or they die themselves. Otherwise it
  would be put down to heal and taken again. The rule "Allow dropping cocoon" (off) lets a double tap of Taunt put it
  down, and "Silk lost when dropping cocoon" (100%) is what that costs; a full cocoon loses nothing. Both show only where
  revivals are on. Steel Soul and Manhunt have their own.
* **The carrier dies:** both cocoons lie at that place, the first with half its silk. Each is carried by itself.
* **The carrier disconnects:** the cocoon stays where they were, with its silk, and others can take it. If nobody did,
  the carrier has it again when they come back.
* **Other players** can protect the carrier, but only the carrier's hits fill the cocoon. Eight players should not fill
  it at once.
* **A boss fight** can fill a cocoon, but nobody is revived before it ends.

### 4.4 What a revival costs

A permanent debuff on the revived player keeps groups from reviving each other without end. **[Decided: there is one;
its form is proposed]**

| Revival | Permanent cost, Standard preset |
|---|---|
| 1st | One maximum mask |
| 2nd | One more mask, and Bind heals one mask less |
| No revivals left | The next death makes the character Fallen: they spectate for the rest of the run **[Decided]** |

* **How many revivals are allowed is a rule. [Decided]**
* **A revived player never has fewer than 3 maximum masks. [Decided]** This is fixed, not a rule. A new character has 5,
  so two losses reach it. After that, further revivals cost no more masks, only more silk.
* The player comes back with half their masks, no silk, and all rosaries and items.
* Later mask upgrades still add masks; the lost ones never return.
* **Not the silk spool:** a new character's spool holds 9 silk and Bind costs exactly 9. One less and they could never
  heal.

### 4.5 Rules and presets **[Proposed]**

| Rule | Range | Forgiving | Standard | Brutal |
|---|---|---|---|---|
| Base silk | 0 to 500 | 20 | 30 | 45 |
| More silk per further death | 0 to 500 | 10 | 30 | 45 |
| Silk spilled per hit | 0 to 50 | 1 | 3 | 6 |
| Silk spilled by resting | 0 to 100% | 0% | 50% | 100% |
| Carrier can Bind | on/off | On | Off | Off |
| Silk counts only in the area of the death | on/off | Off | Off | Off |
| Revivals per character | 0 to 20, or no limit | No limit | 2 | 1 |
| Masks lost per revival | 0 to 5 | 1 | 1 | 1 |
| Bind penalty from the 2nd revival on | on/off | Off | On | On |
| After a won boss fight | get up / cocoon | Get up | Cocoon | Cocoon |
| Easiest difficulty allowed (section 6) | any / preset | Any | Any | Normal |

The original's rule, one death and out, is "Revivals per character: 0". All numbers are first guesses to be tuned in
play.

### 4.6 Special cases **[Proposed]**

| Case | Rule |
|---|---|
| Everyone online is Bound, someone Alive is offline | The run is not over. It waits for them; the online players see who. |
| That player never comes back | The host may end the run after a question. |
| The last living player disconnects | The world pauses. Same rule as above. |
| Disconnecting in a boss fight | Back within 5 minutes: nothing happens. Otherwise it counts as a death. |
| Quitting while down | A death, as in Standard. |
| The host dies | Keeps hosting while spectating. |
| Someone joins a running world | A new character, Alive. It does not keep a run going until it has taken part in a boss win, so nobody can park a spare character. |
| A Bound player creates a second character | Refused while a character they created is Bound or Fallen. |
| Someone picks another player's Bound character | Possible as today, but the character stays Bound. |
| Two cocoons in one place | Picked up one after the other. |
| A body in a room that is no longer reachable | Open. Until then only "Benches revive too" helps. |
| Leaving for good | A player can give up their Bound character, which becomes Fallen. |

**Copies.** Every player has a copy of the world, so someone could host an older one and undo a death. The mod cannot
prevent this, and should not pretend to. It can make it visible: a run continued from an older copy is marked.

**Import into single player.** Importing already turns Steel Soul off in the copy. A Fallen character could so go on as
a normal single-player save. That seems kind rather than harmful, as it never returns to the run.

### 4.7 What the game does by itself

* Steel Soul is a value in each player's own save (`PlayerData.permadeathMode`: Off, On, Dead). Every character of such
  a world must start with On.
* With On, the game shows its Steel Soul content: a wish ("A Vassal Lost"), a journal entry, Materium entries, and
  some wishes that are missing. `quest-audit.md` left "A Vassal Lost" out as unsupported; it has to be sorted into a
  group. Its three places are chosen per save (`SteelQuestSpots`) and must be the same for everyone.
* `HeroController.Die` sets the value to Dead at once, and `SaveManager` then stops sending. The mod must keep it at On
  while a character is Bound, and set Dead only for Fallen.

### 4.9 Look of dying and reviving **[Final, approved 2026-12-26]**

Replaces what sections 4.2 and 4.3 say about looks and texts. The same in Steel Soul and for the runners of a match.

The body of a dead player stays where they died, with the game's own cocoon over it, tinted like steel; whoever hits
the cocoon takes it, and one player can carry several. The carrier has an outline around them, black while empty,
growing white as their fullest cocoon fills, with one sweep and a slow breathing when it is full. Their silk bar is
infested as with the Cursed crest, and the bar and the Bind that fails are in dark steel. Nothing else shows the
cocoons. The full cocoon is brought to the body and bound into it in three binds, and the dead player wakes there.

* **Dying** plays the game's own death animation, fades to black, then watching begins; also in a boss fight, where the
  cocoon appears once the fight is over. **Exception:** if the rule lets players get up after a won fight, a death in a
  boss fight is going down (Steel Soul and Manhunt), with the slow fall and getting up of a Standard world.
* **A watcher sees the display of the player they watch:** health, silk, and the infested bar. The name of who is
  watched stands at the top of the screen, in every kind of world.
* **The own cocoon can be watched too,** as long as it lies: it is one more choice beside the living players. So the dead
  can tell the others where it is.
* **Giving up** is offered in the lower half of the screen, small, in the look of the other button prompts (as joining a
  boss fight), and so is ending a run that waits (host). Both are entries of the pause menu too.

## 5. Manhunt (later)

Based on the manhunt videos people make in Minecraft, Hollow Knight and Silksong. Two teams: **runners** try to complete
a configurable goal, **hunters** try to kill them first.

### 5.1 What others have learned

Sources in 5.9. The Silksong matches by fireb0rn and friends were played on SSMP with an add-on, "TheHuntIsOn". Its
rules changed over five years of matches, first in Hollow Knight, and that history is the most useful thing we have.

| What they ran into | What they do | For us |
|---|---|---|
| **Boss rooms.** In 2021 hunters were kept out. By 2024 everyone could walk through arena gates | In Silksong (2026) hunters can enter and the gate is meant to close behind them; bosses cannot be hurt by hunters | Supports the owner's idea. Section 5.5 |
| **Lives.** In the 2 against 5 match they "tried lives and died really fast" | A time limit instead; each runner death costs 7 minutes | One life must not be the only choice. Section 5.3 |
| **Losing the runner.** A viewer noted that Silksong is faster than Hollow Knight, which makes runners easy to lose | Notices of what runners do, plus "lifelines": a short look at the map, limited in number | Section 5.6 |
| **Falling behind.** Hunters who do not explore lack abilities | Hunters cannot collect anything, but gain abilities and masks when runners do | Section 5.4 |
| **Cheap kills** at benches, lifts, shops and room changes | First a gentlemen's agreement, later a mod that makes players invulnerable there | Build it in. Section 5.7 |
| **Endless healing** | Benches do not heal; hunters heal slower | Rules, section 5.8 |
| **Long way back** | Hunters wait 90 seconds and start again in Moss Grotto, beside a Bellway station | Section 5.4 |
| **Double damage** | All damage was reduced to one mask | The damage values we already have |

**One important difference.** Our world is shared: one boss, one set of doors, one story. What hunters do to it, they do
to the runners' game. Several of the rules below exist only for that reason.

### 5.2 Teams

* Runners and hunters, any number of each, **at least one of each**. **[Decided]**
* Teams are chosen in the **lobby**, see 5.2.1, then fixed. **[Decided]**
* A match is a new world with new characters. Someone who joins later becomes a hunter. **[Proposed]**
* If a team has nobody online, the match pauses. After 5 minutes the other team wins, unless the host saves the match. **[Proposed]**
* **The host can pause a match and save it, to finish it another day. [Decided]** Everybody keeps their team, all timers stop.
* Suggested sizes: 1 runner against 2 to 4 hunters, or 2 against 4 to 5. The menu shows this as a hint only.

#### 5.2.1 Lobby and start **[Decided, details proposed where marked]**

1. Whoever joins a Manhunt world comes to the lobby, a menu screen: runners, hunters, undecided. Nobody is in the game.
2. Players pick a team there. The host and admins can move people **[Proposed]** and start the match.
3. **The rules can be changed in the lobby** and are locked once the match starts. This is the one exception to "rules are
   set when the world is created".
4. The runners spawn first. **Hunters spawn at the same place**, the start of the game, after a delay: all together, or
   one after another (first at 1:30, second at 3:00, third at 4:30).
5. **While they wait,** hunters see a black screen with their own countdown until the first hunter has spawned. From then
   on they can spectate any hunter who is active. Never a runner: the server does not send them one.

| Rule | Range | Default |
|---|---|---|
| How teams are picked | Players choose / host decides / random | Players choose |
| Runners, for random teams | 1 or more | 1 |
| First hunter after | 0 to 10 minutes | 1:30 |
| Next hunters | All together, or one every 0:15 to 5:00 | All together |
| Order of the hunters | Random / host decides | Random |

#### 5.2.2 After the match **[Decided]**

Everybody returns to the lobby, which shows a **recap** of the match: events and statistics. The next match starts from
there with a fresh world, the same teams and rules unless somebody changes them **[Proposed]**.

What the recap shows, all **[Proposed]**:

* **Result:** who won, how (goal reached, last runner killed, time up), and the length of the match.
* **Events on a timeline** with the time since the start: hunters spawned, kills (who, whom, with what, where), deaths
  by enemies and hazards, revivals, turned runners, bosses beaten, abilities gained, acts reached.
* **Per runner:** time survived, deaths, hits taken from hunters, bosses beaten, abilities found, rooms visited.
* **Per hunter:** runner kills, hits landed, deaths, time spent in the same room as a runner.
* **A few highlights,** such as longest chase, first blood and closest escape.

Later, after the first version: the route of the runners on the map. **[Decided]**

The server records it from what it already sees. The recap stays open until the next match starts and is kept as a file
in the world's folder.

### 5.3 Goal and end

**The goal is configurable [Decided]**: a list of one or more objectives, done in any order by any runner.

| Kind of objective | Example |
|---|---|
| Beat a boss | Widow |
| Reach an area | The Citadel, by whichever route |
| Get an ability or item | Clawline |
| Finish the game | The normal ending, as in the videos |

| Goal **[Decided]** | Done when | How the game knows |
|---|---|---|
| **Act 1** (default) | The Citadel is reached, by whichever route | `act2Started` |
| **Act 2** | Act 2 is finished, with any of its endings | `CompletedEndings` |
| **Act 3** | Act 3 is finished | `CompletedEndings` |

Single objectives, such as beating one boss, can follow later.

The runners in the videos are speedrunners. For ordinary groups the full game is far too long, so the shorter goals
matter more to us than to them.

**Runners win** when all objectives are done. How they lose is a rule:

| Rule | Meaning |
|---|---|
| **Steel Soul** (default) | The owner's idea: runners play by Steel Soul rules, and the hunters win when no runner is left alive **[Decided]** |
| Lives | Each runner has a number of lives **[Proposed]** |
| Against the clock | Deaths cost time, not the match; hunters win when it runs out **[Proposed]** |

A time limit can be added to the first two as well. Any death of a runner counts, also by enemies or spikes.

**Reviving runners. [Decided]** Runners can revive each other with the cocoon (section 4.3), filling it while being
hunted. How many revivals each runner gets is a rule. Hunters cannot pick the cocoon up or destroy it. Defaults
**[Proposed]**: one revival, 15 silk. With one runner left there is nobody to revive them, so their death ends the
match.

**What hunters see of it. [Decided 2026-12-27]** In the room they are in, or the room of the hunter they watch, hunters
see bodies, lying cocoons and the outline of a carrier. They only look: they cannot hit, take, fill or bind a cocoon,
their needle meets nothing of it, and there is no prompt, message, name over the body or outline of their own. Nothing
of it is on their map. The server tells a hunter only what is in that room, so no place of another room reaches their
game. Still hidden from them: the threads of a cocoon being taken (its breaking is seen).

#### Infection **[Decided: supported]**

A rule, "Runners who are out", with two values:

* **Spectate** (default): they watch the rest of the match.
* **Infection:** they become hunters.

How infection works, all **[Proposed]**:

* **When a runner turns.** Out means dead with no revival left. With revivals left, the cocoon lies for 3 minutes; if
  nobody revives them in time, they turn. They can also give up and turn at once. With 0 revivals, every death turns the
  runner immediately, which is the pure form and the default of the "Infection" preset.
* **Winning.** Runners win if anyone still a runner completes the goal. Hunters win when the last runner falls. The
  result screen lists how long each runner lasted, so there is something to play for on the losing side too.
* **What they become.** The same player and world, with the hunters' masks and abilities. What they collected as a runner
  is put away. Otherwise the best-equipped runner becomes the strongest hunter.
* **Snowballing.** Every kill removes a runner and adds a hunter. To keep the last runner's chances alive, the hunters'
  respawn time grows by 15 seconds per turned runner, and the limit of hunters in one boss fight stays.
* **Knowledge.** The turned player knows where the others were. That is part of the fun, and cannot be prevented.
* **Teams.** Good starts are 1 hunter against 3 or more runners. At least one of each at the start still applies.
* **With "against the clock"** nobody is ever out, so infection has no effect there. The menu greys it out.
* **Leaving** the match for longer than 5 minutes counts as out, but creates no hunter until the player is back.

### 5.4 Hunters

Hunters play by Standard rules: they respawn and lose nothing for good. **[Decided]** On top of that, all
**[Proposed]**:

* **They cannot change the world.** No pickups, shops, wishes, story steps or levers, and no damage to bosses. Otherwise
  hunters could complete the goal by accident or shut a runner out.
* **They grow with the runners.** When a runner gains a movement ability, all hunters get it. On larger steps, such as a
  needle upgrade or a completed mask, they get a mask shard. A hunter who was offline catches up on joining.
* **They start with** 4 masks and silk that regenerates quickly.
* **After a death [Decided]** they wait 90 seconds, watching any active hunter, then choose a Bellway station that is
  already open, but none in the runners' area. With none open they start where the game starts. No cocoon and no lost rosaries.
* **Head start:** see 5.2.1. The videos use between 30 seconds and 2 minutes.
* **Ordinary enemies** treat them as in Standard. "Enemies ignore hunters" is a rule to try if they fall behind.

### 5.5 Hunters in boss rooms **[Decided: they can enter a running fight]**

How, all **[Proposed]**:

* **Doors:** a hunter walks through a closed arena door from the outside. It stays shut for runners, and for the hunter
  once inside, until the fight ends or the hunter dies.
* **No teleport.** Today's "join the fight" puts a player beside the one who started it. For a hunter that would be a
  free ambush, so it is off.
* **Only runners start a boss. [Decided, configurable]** Hunters cannot wait inside an arena; how, see below.
* **The boss aims only at runners** and hunters cannot hurt it. Its attacks do hurt hunters, so going in is a risk.
* **Boss health counts only runners.** With today's scaling, hunters in the room would make the boss tougher.
* **Hunters dying in there** respawn as in 5.4 instead of going down.
* **Rule "Hunters in one fight":** no limit, or 1 to 7 at once. Proposal: 2, as four hunters and a boss against one
  runner is hardly a fight.
* **After the win** runners cannot be hurt for 5 seconds, or until any reward scene is over.
* **Memories** cannot be entered by hunters. A runner who comes out is protected in the same way.

#### Keeping hunters from camping boss rooms

The rule "Boss rooms before a runner arrives" has three values: **Closed** (default), **Report** (hunters may enter, but
the runners are told) and **Open**.

The mod can already keep one player out of an arena. In the boss death mode "respawn outside", the doors close only in
that player's own game, and if they get in anyway they are sent back after 1.5 seconds. Closed reuses this, with a
different reason for the lock:

1. **When it applies.** The boss is not beaten and no living runner is inside the arena. The server decides this, as it
   knows the teams, the bosses beaten and every position.
2. **Arenas with doors.** The doors are shut for hunters only, with a line of text: "No runner is here yet." Runners see
   them open as always.
3. **Bosses without doors,** such as Widow, Lace 2 or Moorwing. There the area around the boss counts. A hunter in it gets
   a 3 second warning and is then put back at the entrance they came in by. Until then they cannot hurt a runner.
4. **The lock opens** 5 seconds after a runner goes in, whether or not the boss has started. So the runner gets a moment,
   but an arena is no safe place to hide.
5. **The lock returns** when the last runner in there dies or leaves. Hunters still inside are put back at the entrance.
6. **Changed clients:** the server checks positions itself and refuses hits from a hunter who should not be there.

**Waiting right outside the door** cannot be forbidden, as nobody can say where a chase ends and camping starts. It can
be made less useful: a hunter who stays 30 seconds in a room with an unbeaten boss, with no runner in it, is reported to
the runners.

To check before building:

* Today's lock works while a fight runs. Here it has to work **before** one. The arena's area comes from its doors, camera
  zones and triggers, so it should be known by then.
* For some arenas the area is unknown (one door only). These need a hand-made entry, as do the bosses without doors.
* A hunter who needs to cross an arena to get further is stuck until a runner has been there. The choice of Bellway
  stations after a death is the way around; look for places where that is not enough.

This is the most work and the least certain part: doors, camera locks and "who is in the fight" were all built on the
idea that everyone inside is on the same side.

### 5.6 Who knows what **[Proposed]**

* **Notices** tell hunters what a runner did and in which area: boss beaten, bell shrine, purchase, lever, flea,
  Bellway or Ventrica ride. Each kind can be switched off.
* **News in the chat** (the server's "Notifications" settings) are all off in a Manhunt world unless chosen; chosen in
  the lobby, locked in the match. On, everybody gets the line, hunters too, except where a
  notice already tells a hunter of the same thing: the notices are rules of the match and name the area, so they stay and
  the line is left out for that hunter. Only what runners do is told; the history page still notes nothing during a match.
* **Lifeline:** one look at the runners' exact positions for 15 seconds. The hunters share one every 5 minutes.
* **Otherwise hunters see no runner on the map.** Teammates always see each other.
* **Runners** hear a warning sound when a hunter enters their room, and see how many objectives are left.
* **Names** show only on screen. Teams need clearly different looks; the videos use skins, which are unfinished in our
  mod, so a team colour on the name is the first step.

**It has to be the server that hides things.** If a runner's position is sent to a hunter's game, a changed client can
show it. In the same room it must be sent; elsewhere it must not be. Three more leaks:

* The web page's map shows admins every player. It is switched off during a match.
* The host's PC runs the server and so knows everything. Among friends that is a matter of trust; for a strict match use
  the standalone server.
* Voice chat. In the videos the runner cannot hear the hunters. The mod can only remind people.

### 5.7 Fair play **[Proposed]**

* No damage between players while one of them is resting, talking, shopping, paying a toll, riding or changing rooms,
  and for 1.5 seconds after. Attacking ends one's own protection. It must not be possible to stay protected by sitting
  on a bench: there it lasts 5 seconds, once per minute.
* `/tp` and `/return` are off for everyone, admins included.
* Admins cannot change character difficulty or rules during a match.
* The host can **pause** the match for everyone, with a countdown before it goes on. Respawn times wait too.
* Different loading times decide chases. The videos use a mod that evens them out; look at this once matches are played.

### 5.8 Rules

| Rule | Range | Default |
|---|---|---|
| Goal | Act 1 / act 2 / act 3 | Act 1: reach the Citadel |
| Runners lose by | Steel Soul / lives / clock | Steel Soul |
| Lives per runner | 1 to 10 | 3 (only with "lives") |
| Time limit | Off, or 10 minutes to 10 hours | Off; 2 hours with "clock" |
| Time lost per runner death | 0 to 30 minutes | 7 minutes (only with "clock") |
| Revivals per runner | 0 to 20, or no limit | 1 |
| Get up after a won boss fight | on/off | Off |
| Silk for a revival, more per further death | 0 to 500 each | 15, 15 |
| Runners who are out | Spectate / infection | Spectate |
| Infection: time to be revived | 0 to 10 minutes | 3 minutes |
| Infection: extra hunter respawn time per turned runner | 0 to 60 seconds | 15 seconds |
| Hunter respawn time | 0 to 5 minutes | 90 seconds |
| Hunter starting masks | 1 to 10 | 4 |
| Hunters gain the runners' abilities | on/off | On |
| Hunters in one boss fight | None, 1 to 7, no limit | 2 |
| Boss rooms before a runner arrives | Closed / report / open | Closed |
| Hunters may follow into an arena after | 0 to 30 seconds | 5 seconds |
| Bosses aim at hunters | on/off | Off |
| Enemies ignore hunters | on/off | Off |
| Notices, by kind | on/off each | All on |
| Lifeline every, for how long | Off or 1 to 60 minutes, 5 to 60 seconds | 5 minutes, 15 seconds |
| Benches heal | Everyone / runners / nobody | Runners |
| Most damage between players per hit | 1 to 5 masks, no limit | 1 mask |
| Hunters can hurt each other | on/off | Off |
| Character difficulty | One for each team | Normal for both |
| Runners' rosaries and shards | 100% to 500% | 200% |

Values from the videos where there were any: 7 minutes, 90 seconds, 4 masks, 1 mask of damage, 200%. The others are
first guesses.

### 5.9 Building it, and sources

| Exists | Missing |
|---|---|
| Combat between players with damage values, teams | Lobby, roles, goal, start and end of a match |
| Fight tracking, arena doors, who is inside, keeping one player out | Doors that let one team in or keep it out, bosses that ignore one team |
| Choice of who enemies aim at | The same by team |
| Sharing boss rewards | Passing on every movement ability, also ones not from a boss |
| Events for bosses, levers and quests | Notices built on them |
| Map icons | Hiding by role on the server |

* **Runners and `permadeathMode`:** keep the game's own Steel Soul value **off** for all characters of a match and apply
  the rules ourselves. With it on for some, the game would show runners and hunters different things in the same world.
* **First version:** one runner, goal "beat a boss", one life, no notices. It tests the only truly uncertain part,
  hunters in boss rooms and keeping them out before a runner comes, before the rest is built around it.
* **The existing add-on** (by dplochcoder, LGPL-2.1, still being changed in December 2026) is written for the original
  SSMP. Whether it runs with our version is untested. It is worth asking its author what they would do differently.
  Take over no code before the licence review.

Sources, read on 2026-12-25 (the video pages' rule lists, not the footage):

* Silksong, 2 runners against 5 hunters, August 2026, with the full rules: https://www.youtube.com/watch?v=nr8T2-_aObs
* Silksong, 1 against 4, February 2026: https://www.youtube.com/watch?v=hzStATm-H2s
* The add-on: https://github.com/dplochcoder/Silksong.TheHuntIsOn
* Hollow Knight: rules of 2021 https://pastebin.com/Wmz9f2YG, on Steel Soul 2023
  https://www.youtube.com/watch?v=pzsh2BPdMCc, 2024 https://www.youtube.com/watch?v=v47tjVREbkM, the older mod
  https://github.com/Korzer420/TheHuntIsOn
* Minecraft: https://github.com/ericyoondotcom/MinecraftManhunt (head start, compass, dead runners spectate)

## 6. Character settings

### 6.1 What changes **[Decided]**

Difficulty moves from the player's own settings to **character creation**, and is **locked to that character**.

| | Today | New |
|---|---|---|
| Chosen in | "Multiplayer Settings" and `/difficulty` | Creating a character |
| Stored in | The mod settings on the player's PC | The character, in the world's `save.json` |
| Applies to | Every world this player visits | This character only |
| Changeable | Any time, by the player | Not by the player; in Standard by admins |
| Authority | The client; the server only remembers it | The server, which tells the client |

Why it is better: nobody can make a boss easy for themselves for one fight, everyone knows how a character was played,
and one player can have an easy character in one world and a hard one in another.

### 6.2 The settings

The five that exist today, with their present ranges:

| Setting | Range | Normal | Easy | Assist | Story |
|---|---|---|---|---|---|
| Damage taken | 10% to 400% | 100% | 100% | 50% | 50% |
| Max damage per hit | 1 to 10 masks, or no limit | No limit | 1 | 1 | 1 |
| Damage dealt | 10% to 1000% | 100% | 125% | 150% | 200% |
| Hazard protection | on/off | Off | Off | On | On |
| Invulnerability time after a hit | 50% to 1000% | 100% | 150% | 200% | 300% |

A character with any other combination is shown as "Custom". There is no preset **harder** than Normal; one is worth
adding, for example "Hard" with 150% damage taken. **[Proposed]**

### 6.3 Creating a character **[Proposed]**

1. Name, as today.
2. **Difficulty:** a preset, or single values. The page now in "Multiplayer Settings" can move here nearly unchanged.
   Normal is selected at the start.
3. A summary with the world's gamemode and one clear line: *"You cannot change the difficulty later."*

The difficulty section disappears from "Multiplayer Settings", which keeps the player's name. `/difficulty` only shows
values, for oneself and others. The character list shows the preset of each character.

### 6.4 Rules around it **[Proposed]**

* **The world sets limits.** World rules can name the easiest difficulty allowed, or one difficulty for everyone
  (Manhunt). Choices outside are shown greyed, with the reason.
* **Taking over a character** takes over its difficulty.
* **Characters that exist already** ask once, at the next pick, with the player's present settings filled in. Then they
  are locked.
* **Import into single player** does not carry the difficulty along, as single player is never changed by the mod.
* **Steel Soul penalties are separate.** Lost masks come from deaths and are stored beside the difficulty.
* **Damage dealt and the cocoon:** a character that deals less damage needs more hits per enemy, so gets more silk from
  each. This balances itself, as those enemies live longer too.

### 6.5 Admins can adjust it in Standard **[Decided]**

The lock keeps players from changing their own difficulty on the fly. It should not trap someone who finds out after 20
hours that they chose wrongly. So in **Standard**, admins and the host can change the difficulty of any character:

* **In the game:** a "Characters" page in the Server Settings menu: list, character, the five values.
* **On the web page:** a "Characters" tab with the same values. The web page belongs to the standalone server, so in a
  world hosted from the game the in-game page is the way.

Details, all **[Proposed]**:

* It works for characters whose player is offline too.
* It applies at once, but during a boss fight only when the fight is over.
* The player gets a message with the new values. The character keeps a short log: who, when, from what to what.
* An admin can change their own character as well. Everybody sees a message, which is enough among friends.
* In **Steel Soul and Manhunt** the values are shown but cannot be changed, for admins neither. The server refuses it,
  not only the menu.

## 7. Menus **[Proposed]**

All pages use the existing world screens, in the style of the game's own menus.

    Host a Game
      -> World list -> New world
           1 Name
           2 Gamemode          Standard / Steel Soul / Manhunt, one sentence each
           3 Rules             preset; "Custom" opens the single values      (Standard: skipped)
           4 Summary           "The rules cannot be changed later."
      -> Character list -> New character
           1 Name
           2 Difficulty
           3 Summary

      -> Manhunt: lobby with both teams, "Ready", start by the host

    Join a Game
      -> Gamemode and rules of the world, if not Standard
      -> Character list -> as above

In a running game, the Server Settings menu and the web page show locked rules greyed with "Set when the world was
created". The standalone server takes the gamemode and rules of a **new** world from its config and ignores them for an
existing one, with a line in the log.

## 8. Building it

### 8.1 Data in `save.json`

New fields; an older file without them is a Standard world with Alive characters.

    meta:
      gamemode         standard | steelsoul | manhunt
      preset           name of the preset, or custom
      copiedFrom       world ID, if made with "New world with these characters"
    rules:             every rule of the gamemode with its value
    settings:          the server settings of this world
    run:               state (running | over), ended; Manhunt: teams, objectives done, time left
    cocoons:           by character ID: scene, position, silk, carrier
    characters.<id>:
      difficulty       the five values and the preset name; no value: ask at the next pick
      life             alive | bound | fallen
      deaths, revivals, lostMasks

### 8.2 Where it touches the code

| Part | Change |
|---|---|
| `SettingCatalog` | One description per rule, as for settings now, plus gamemode and lock (L, S, F). Menus, web page and commands keep sharing it |
| `WorldSave`, `WorldMessages` | The fields above. `CharacterPick` carries the difficulty of a new character, `CharacterPickResult` returns the valid one |
| `ServerDifficultyManager`, `ClientDifficultyManager` | The server takes the values from the character; the client applies what the server says and no longer sends its own |
| `WorldAdmin`, web page, in-game settings menu | Admins change a character's difficulty by its ID, as renaming today; refused outside Standard |
| `OwnSettingsPage`, `/difficulty` | Difficulty page moves to character creation; the command only shows |
| `ServerManager.OnPlayerDeath` | Its old Steel Soul code can no longer run and is replaced by the states of 4.1 |
| `BossDeathManager` | Steel Soul is excluded from being downed today; it gets the ending of 4.2 instead |
| Spectating | From "the room of a running fight" to any player anywhere. The largest single piece: the spectator's game has to load the rooms of the player they watch |

Useful facts from the game:

* Needle hits give silk through one method, `HeroController.SilkGain(HitInstance)`. Everything else, the regeneration
  included, goes to `AddSilk` directly. So "only silk from hits" is one place to hook.
* Lost masks must **not** be taken from `maxHealthBase`. The game derives mask progress, achievements and completion
  from it (`(maxHealthBase - 5) * 4`). Lower `maxHealth` instead, again after every `HeroController.CharmUpdate`, which
  sets it back.
* The game breaks delivery items on death (`DeliveryQuestItem.BreakAll`). Its delivery display may serve for the
  cocoon's fill state; not checked yet.

### 8.3 Order

1. **Character difficulty**, with the admin pages. Independent of everything else, useful in Standard at once.
2. **Gamemode and world rules:** storage, creation pages, locks. Standard only.
3. **Steel Soul without revival:** states, end of the run, spectating in the same room.
4. **Spectating anywhere.**
5. **Cocoons and revival.**
6. **Manhunt**, starting with the small first version of 5.9.

Steps 1 and 2 change `save.json`, so they are best built together with, or right after, the present save work.

### 8.4 Must be tested

* A player cannot change their difficulty by any way; an admin can in Standard and cannot elsewhere.
* A rule cannot be changed by command, web page, settings file or a changed client.
* A death at the moment of a disconnect, a save, a room change and a revival leaves exactly one state.
* Manhunt: a runner enters an arena at the same moment as a hunter; a runner dies in the arena with hunters inside.
* Infection: the last two runners die at once; a runner turns while their cocoon is being carried.
* Two players die at once; the carrier and the last living player die at once.
* A character is revived while its player is offline.
* Lost masks survive changing crests and tools, resting, reloading and new mask upgrades.
* The server restarts while a cocoon is carried.
* A world of an older version opens as Standard with nothing changed.

## 9. Questions for the owner

| # | Question | Proposal |
|---|---|---|
| 1 | Do server settings move into each world? | Yes |
| 2 | May easy characters play Steel Soul? | Yes, except in Brutal; shown to everyone |
| 3 | Must a player have unlocked Steel Soul in the game first? | No |
| 4 | Infection: does a turned runner keep what they collected? | No, they get the hunters' equipment |
| 5 | Manhunt: what may hunters know? | Notices with the area, and one short look every 5 minutes |

Question 1 is needed before step 2 of the build. The others can wait.

Answered on 2026-12-25: silk lost by resting and the number of revivals are rules; never below 3 maximum masks; without
revivals left a player spectates to the end; admins can adjust difficulty in Standard; Manhunt has two teams, a
configurable goal, runners by Steel Soul and hunters by Standard rules, and hunters can enter running boss fights.
Also: what a won boss fight does for the downed in Steel Soul is a rule; runners can revive each other, with a
configurable number of revivals; infection is supported; hunters cannot camp boss rooms, and that is a rule too.
