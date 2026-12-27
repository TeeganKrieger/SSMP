# Joining a running boss fight

A player in the scene of a running boss fight who is not in it is offered to join it. Server setting `BossJoinMode`,
`/set bossjoin off|ask|auto` (or 0/1/2), default `ask`. Full synchronisation only. `/tp` is unchanged.

## When does a fight run
`ServerFightTracker` is the one source, also for the death modes (which behave as before for arenas).

* **Arena** (doors known): a running `BattleScene` or closed arena gate, a player inside, a living boss reported. Kept
  until the arena stops running. A dormant boss closes no door. A running gauntlet counts
  as a fight with a boss (offered as "the gauntlet").
* **From hits** (no arena runs): starts with the first hit between a living boss and a player, in either direction,
  also where doors may still shut, so that deaths, members and the boss reset count from then on. A hit of the player
  counts when it takes health (a poke at a boss that cannot be hurt does nothing). Everyone in the scene is a member.
  If an arena then runs with a player inside, it takes over (`boss_fight_handover`): no wipe or win, starter kept, the
  other members count as outside until their client reports. Ends when the boss is dead or everyone there died or left.
  A boss that is away or untouchable does not end it: only 60 s without a living boss and without a hit, or 180 s
  without any hit. Fighting around the boss counts as a hit for both times (`Busy`): an enemy of the room that the
  hero hits or is hurt by (not spikes or water), or one that came after the fight began and lives near the hero. Only
  from a living player within 40 units of where the boss was seen or 60 of a living one, and it starts no fight. So a
  long part with the boss dormant or away (the Unravelled's husks) stays a fight, while one that everybody left ends.

  A boss that is **acting** keeps the fight too, hit or not (`boss_fight_busy` what `boss_acting`): the scene host
  sees it go through 3 states that are not rest within 20 s (`BossActivity`, the calm states of a boss besides) with a
  living player within 60 units. The server takes it only while somebody of the fight is alive in the room.

* **Walls that are not gates** (table in `BodyWalls`: only the Bell Eater's two body walls): the walls shut the arena
  before any hit, so the scene host reports them once they stand (both solid, the fight's conductor awake) and the
  second source starts as from a hit (`source` `walls`), while somebody alive is between them. In such a room only who
  is between the walls is inside, for the members and the join target; everyone else is outside. A player between them
  gets no offer, outside them the offer is that of any fight without doors. The collapse
  behind the arena falls for an entrant only between the walls. So it does for who was in the room when the fight
  began: outside the walls their fallen collapse is taken back (`room_collapse_held`) until they are inside.

In `bossdeathmode` spectate and respawnoutside the second source works like a fight with doors, except that a locked
out player is sent back to the bench on entering the room (no doors to close).

## What keeps and ends a fight
The class is decided per room while it runs: a room whose arena reports (`boss_fight_running` source `arena`, also by a
handover after the first hit) is an arena fight, every other one a fight without doors.

| Class | Kept by | Ends | Dead left alone |
| --- | --- | --- | --- |
| Arena (doors or `BattleScene`) | the arena running, members inside | arena stops or is completed; nobody alive inside (outside for a few seconds counts as out) | that rule: no living member inside. Distance to the boss does not count |
| Without doors | hits, `Busy` (enemies around the boss), `Acting` | boss dead or won; everybody in the room dead or gone; 60 s without a living boss and without a hit, busy or acting; 180 s without any of those | 20 s with no living player of the fight in the room. Of the fight: who saw the boss near, hit or was hit, until they leave the room. A player who only stands in the room is not |
| Walls (Bell Eater) | as without doors | as without doors | members are who is between the walls; no left-alone rule |
| Duels (Shakra, Garmond, Pinstress) | their own record | their own rules, see `downed.md` | nobody goes down |

Seen as arena fights in test logs: Trobbio (Library_13), Crawfather, Phantom, Forebrothers, Clover Dancers,
Broodmother, Cogwork Dancers, Great Conchflies, Bell Beast, Karmelita's memory, Summoned Saviour. Seen running without
doors: Second Sentinel, Lace 2, The Unravelled, Seth, First Sinner, Nyleth, Last Judge, Watcher, Gargant Gloom, Widow,
Moorwing, Skull Tyrant, Sister Splinter, Lugoli, Plasmified Zango, Grand Mother Silk, Raging Conchfly. A boss not named
here follows its room's class by the same rule.

Thrown things are no part of their boss. Those in `BossRegistry.Thrown` count as its hit while it lives in the room, so
that the first shot starts the fight, also the one that kills. Bosses with a wake title card are running before that.

`Acting` is the scene host seeing a boss go through 3 states that are not rest within 20 s, with a living player within
60 units. Only scripts that move or attack are read, all of a boss's own at once: `Control`, `Attack Control`,
`Behaviour`, `Summon Control`, `Cast Control`, `Summon Bullets`, `Spawn Bombs`, `Spurt Bullets`. Looks, sound, stun,
phase and check scripts never count. No script of a child object is read: what a child does is started by these. A part of
a boss without health of its own is read while another part of the same boss lives: Fourth Chorus has its health on the
head (`SG_head`) and its attacks on the golem (`song_golem`).

Without doors, never a fight without end: a sleeping or stuck boss changes no state, a friendly one is in talk or idle
states, and with everybody alive more than 60 units from the boss nothing is reported, so 180 s after the last hit it
ends. The open case is a boss that goes on attacking nobody it can reach while a fighter stays within 60 units.

## When is the boss dead
All boss entities of the scene are dead: `isDead`, or HP 0 without a special death, or HP 0 with a special death after
a real death was noted in the scene. A special death boss at HP 0 before that (a fake death, a phase change) is alive.

Some special death bosses are never marked dead and no real death is noted: their FSM plays the death and leaves the
object at HP 0 (the Blueblood Whale). On the scene host such a boss at HP 0 is dead once (`ScriptedDeaths`) its own FSM
records the journal kill, or every FSM that handles `ZERO HP` is in a state without transitions, or it is in a known
end state that can be left (Trobbio, Voltvyrm, Captain Blueblood, Garmond).

| Boss | Treatment |
| --- | --- |
| Widow | Special death. Alive until the real death; the client copy stays (bind), the noted death counts it dead. |
| Lost Lace, Savage Beastfly, Pinstress, Bay Pirate | Special death, same rule. Real death seen in logs except Bay Pirate. |
| Phantom, Grand Mother Silk | Special death; no real death seen in logs. If the game never marks it, the fight ends without a win (arena stops, or 60 s without a living boss). |
| Forebrothers, Great Conchflies, Cogwork and Clover Dancers | Several entities: over when all are dead. |
| Lace 1 and 2, Watcher, Skarrsinger, Last Judge, others | No special death seen: dead at HP 0 or `isDead`. A second form that is created only later would end the fight early (a hit starts a new one). |

## The offer
Shown 1 s after the conditions hold (a fight from hits in a room whose doors may still shut: 4 s after its start; a
room with a gate that has been shut since it loaded, as Widow's, does not count): "Moss Mother has started. Double tap [Y] to join" for 6 s, then a small reminder
for the rest of the fight.
The offer looks like the game's button prompts ("Bind" at the start of the game): an own copy of their object
(`JoinPrompt`), with "Double tap" above the picture of the Needolin button as bound on the device in use, "Join the
fight against Moss Mother" beside it, and after 6 s "Join the boss fight", smaller and lower. It fades as the game's
prompts do, goes with the HUD, and moves up while a prompt of the game is shown. Where the game's object is not found,
the offer is the plain text above. Not shown to players inside the arena (no doors: with the boss in their camera view), dead,
spectating, locked out, in a memory, or in a menu, pause or chat (then it takes no input either). Mode `auto`:
teleports 3 s after the offer, once per visit of the scene and fight, and never a player who died in this fight.
Where the arena's bounds are unknown (one gate), "inside" means near the boss, for the offer and the target.
Without doors a player who was near the boss once stays "inside" for the offer until they are 45 units from there or
die: a boss can be out of sight for long (the Blueblood Whale dives).

## Input
* Double tap of the game's Needolin button (whatever it is bound to; Y and D by default): two presses within 0.35 s.
  The first must be a tap (at most 0.25 s) made while the hero was controllable, so playing the instrument never
  counts. Needs no Needolin.
* Holding left stick click or G for 1 s, with a progress bar. Rebindable in the mod settings file
  (`Keybinds`: `JoinBossFight`, `JoinBossFightButton`). Not mentioned by the prompt.

A tap with the Needolin unlocked starts the instrument as usual. Nothing is cancelled by force: the join waits until
the button is up and the game has given control back, then teleports. A double tap waits up to 5 s, a hold as long as
it is held, auto as long as the offer stands. Otherwise the reason is shown.

## The request
The client asks only while the hero is controllable (`ClientTeleportManager.CanTeleportNow`). The server checks: setting,
same scene, fight runs, not locked out, not dead or spectating, not in it already. Target: the player who started the
fight, else another living one inside (no doors: near the boss), else refused. Position: where the target last stood on
the ground in the fight, else its last known position. The client places the hero there, moves the hazard respawn
point there and is invulnerable for 1.5 s. Doors, camera locks and membership follow from the position as for a player
who walked in.

## Events
Server: `boss_fight_running` (source arena/hit, starter), `boss_fight_ended` (reason), `boss_join_granted`,
`boss_join_refused` (reason). Client: `boss_hit_reported`, `boss_join_state`, `boss_join_offer` (shown, reason),
`boss_join_input` (DoubleTap/Hold/Auto), `boss_join_waiting`, `boss_join_request`, `boss_join_cancelled`,
`boss_joined`, `boss_join_protection_ended`.

## Locks
The fight tracker calls nothing in the arena manager and raises no event under its own lock; the arena manager raises
its event outside its lock. The death manager queries the tracker under its lock (one direction only) and resets a
wiped scene after releasing it.

## Open
Projectiles that are not part of the boss object do not count as a boss hit (`DamageHero` has no owner, and the mod
tracks the spawner only for objects that are entities).
