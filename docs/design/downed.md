# Downed instead of dead in boss fights

Status: **decided by the project owner on 2026-12-24, being built.** Replaces `Spectate` of `boss-death.md` as the
default death mode. `Normal` and `RespawnOutside` stay as they are.

## Rules

* A player whose health runs out in a running boss fight with another living member goes **down** instead of dying. The
  game's own death (`HeroController.Die`: cocoon, rosaries, silk spool, broken deliveries, bench) does not run.
* A downed player lies on the ground (clip `Prostrate`), visible to everyone, cannot be hit or targeted, cannot act,
  is never picked as scene host while a living player is there, and watches the others as spectators do today.
* **The show** (own screen only; everything that counts happens at once, before any of it): the hit, then a 1.3 s fall
  with the game's big camera shake and rumble ebbing away, 0.4 s lying, 0.3 s to black, the change to the watching view
  under black, 0.3 s back. With nobody left to watch there is no fade. A hero hit in the air falls straight down; over a pit,
  spikes or water she stays where the hit was and is moved to the lying spot under black. Getting up after a fight: 0.3 s to black, camera and hero placed, the slow
  rise starts and the black fades over its first half (about 1 s). Others see the fall and the rise at normal speed,
  without shake or fades. The black is taken away on every way out. The falls are one table (`DownShow.Variants`,
  `DownShow.Used`); `/debug fall 1|2|3` plays each on a standing hero without any death.
* **Fight won:** every downed player gets up (`Prostrate Rise`) in the arena with 1 health, keeps everything (rosaries,
  silk, cocoon from before, deliveries) and is invulnerable for a moment. If the boss's death plays a sequence or
  cutscene, they get up when it is over. They count as present for the win, its rewards and what the boss leaves.
  For 10 s after standing (in that room, no new fight running) enemies and explosions cannot hurt them: a beaten boss's
  farewell show must not kill who just got up. Spikes, acid and the like still do. A hit by a boss beaten by its flag
  starts no new fight until the room was empty.
* **Fight lost** (nobody alive in it any more, by the rules of `boss-death.md`, also left alone for 20 s, see "What keeps and ends a fight" in `boss-join.md`): now the
  game's own death runs for every downed player, with everything it costs, then the wipe as today.
* **Behind shut doors:** where a fight's doors are shut on somebody inside, a living player outside them is no fighter,
  as outside an arena: the last one inside dies instead of lying down, and the wipe follows at once should the others
  there go. It goes by the doors of those inside (their game reports them, the host's may stand open), not by the
  outsider's own. Who walks in counts again. A room without shut doors is not changed.
* **Last resort:** somebody who has lain for 60 s with no living player in the room who is neither down, dead nor
  behind shut doors dies after all.
* **Leaving while down is a death:** quitting to the menu, closing the game, a lost connection, `/return`: the save
  has the cocoon and the bench respawn. The character's save must therefore already be the dead one while the player is
  down, and is only written alive again when they get up.
* Nobody lies or gets up where they would die: a place counts only with ground under both sides, room to stand and
  nothing that hurts at or just below the feet (spikes, pit, acid, lava, void, water). Down over such a place or in
  the air: own last safe ground, else where a living player of the fight stands, else the hazard respawn point of the
  room. While somebody lies, the newest safe ground of the living is remembered a few times a second.
* No place in or beside a way out of the room (the transition triggers, the left and right end of the room), or getting
  up carries them into the next room: the nearest safe ground further inside is taken instead. A living player at a way
  out or outside the fight's doors is not gone to while the lying player's own place is safe.
* Should a hazard still catch who just got up with their last health (10 s after standing), they are put back as after
  a hazard, without the hit. What hurts without a hit (a strong current as around Blueblood, frost, salt, chomping, tags on the hero)
  takes nothing in that time; the current still carries them off and sets them back as it does.
* A fight that goes on in another room or on another floor: downed players come along and get up where the fight ends.
* Duels that do not kill in the game (Shakra, Garmond in the Library, Pinstress): nobody goes down, the game's own way
  stays. The loser wakes in the room with everything, also after a hit of something else than the duellist.
  With others in the room the loser sits the duel out (not attacked, their hits do not count, may watch) until it
  is won, or everybody in the room has lost or left: then it ends as lost and can be asked for again
  (`DuelLossSync`, Garmond: `IntroTalkSync`).
  Every pick of a target skips who sits out (approved target, hero reads, alert ranges). A death within 30 s of the
  duel's record ending is still spared, and a duel boss with no duel accepted is never "rescued" after a takeover.
  Garmond is told again that he was met whatever `garmondLibraryDefeatedHornet` says: it means he has beaten the
  player, and the game sets it already when the duel is accepted.
* Alone in the fight, outside boss fights, Steel Soul: the game's own death.
* Memories: the same rules; a lost fight ends as the game ends a death in a memory (no cocoon).

## Doors

Everyone is inside when the boss is dead, so the safety net for shut doors must leave them shut while the room still
has a reward to take that the game keeps them shut for (Bell Beast's Silk Heart). It must not hold up the getting up:
that follows the boss's death, not the doors.

## Revive by Bind

With the setting `ReviveInBossFights`, the Bind of another next to a downed player gets them up during the fight
(`BossDeathManager.Revive`, `ServerBossDeathManager.Revive`). The Bind keeps its price, its time and its breaking off;
the server decides, and the revived player gets up with `ReviveMasks` masks, protected for a moment. After a won fight
nothing of this applies: everybody gets up the usual way. Steel Soul's binding of a cocoon is something else.

### The look

`ReviveLooks.InUse` (`Game/Client/BossDeath/ReviveLooks.cs`) is the look of everybody; there is no setting. To switch,
change that one value and build.

| Value | The one who binds | The one who is revived |
|---|---|---|
| `Standard` | the game's own Bind | the slow get-up under a short black |
| `Thread`, `Song`, `Weave`, `Rally` | other poses and silk, seen by themself only (`ReviveLookRunner`) | the slow get-up under a short black |
| `Lift` (in use) | kneeling in prayer, their Bind's silk hidden | lifted in loose threads, set down weakened, stands up (`ReviveRaise`) |

The lift is drawn by every game for itself. Who binds says when it begins and when it breaks off (effect info of the
`DownedFall` animation: 200, step, id of the body; it may get lost, then the plain get-up is seen or the lift ends by
itself after 4 s). Whether the body was got up comes from the server's state of the fight. The revived player's own game
moves their hero, shows it to them instead of whom they watched, and gets them up once they stand.

The tools that the looks were tried out and recorded with are in the tag `archive/revive-looks-dec28`.

## Late wins

Where the game writes the defeat flag some seconds after the fight can no longer be lost (`LateWins`), the scene host
tells the server. From then on the fight counts as beaten. The flag is left to the game while somebody stands in the
room; when nobody does, or the server stops, the server stores it, and the rewards follow the flag as usual (once).

Three bosses write the flag only after a talk. They are covered because nothing of the talk is lost with a stored flag:
Tormented Trobbio (the room has a "Re-Entry Pickup Upgrade" for the flag, not yet seen in game), Second Sentinel (the
Reserve Bind is a shared boss reward; with those off the flag is not stored and he comes back), Bay town assault (the
talk gives nothing).

Nobody lies longer than 15 s after the flag or the end of the script (`BeatenLimitSeconds`): the fight is then ended as
won, whatever still keeps it open.
The same holds for a boss that is only seen dead, without flag or script: nobody lies longer than 15 s while no boss
and no wave enemy lives, for a battle that never completes must keep nobody down. Anything living again starts the time
anew. The scene host reports the wave enemies while somebody lies there. Not ended by this: an ending that everybody
watches.
Not covered: a crash of the hosting game itself (the server goes with it), and wins that still need an input.

## Go down everywhere (2026-12-29)

Asked by two players, chosen by the owner. World rule "Go down everywhere" (`GoDownEverywhere`), Standard only, off by
default; fixed to off in Steel Soul and Manhunt. It does not depend on "If you die in a boss fight": boss fights and
gauntlets keep whatever that says.

**When.** A deadly hit while no boss fight and no gauntlet runs in the room, and at least one other player is
connected and not down. Otherwise the game's death at once. A mini-boss that does not lock you in and has no fight
counts as outside.

**Never** for a death the game scripts (non-lethal: duels, story rooms) or any death in a memory or dream. Those are
the game's own.

**While down.** As in a boss fight: lying on safe ground (spikes, lava and pits put you at the last safe ground), no
time limit. "Hold [Dream Nail] Give up" for 1.5 seconds is the game's normal death: cocoon with the rosaries where you
lie, then the bench. The others get one chat line "X is down in <area>", and a mark on their map. You watch the others
in the room (left and right switches), or your own body if nobody is there.

**Revive.** The same Bind, reach, Lift look, masks ("Masks after a revive") and protection as in a boss fight, also
with "Revive in boss fights" off.

**Everybody down or gone.** Everybody who lies dies the normal death: the last one up falls (anywhere, also in a boss
fight) or leaves the server. Giving up does not count as gone: who gave up is at their bench and can come.
Disconnecting while down is a death, as in a boss fight. The setting switched off gets everybody up.

**What happens around the body.**
- The others leave the room: the body stays, the downed player keeps the room.
- The scene host: a downed host hands over to another player of the room, as in boss fights. Alone in the room they
  stay host, also for who enters later.
- A boss fight or gauntlet starts in the room: who lay down before is no member of it. They stay down under these
  rules (revive, give up), the fight does not wait for them, and winning or losing it does not get them up or kill
  them. If the lost fight resets the room, their game loads it again once they are up. An intro that moves the hero
  or shuts doors may leave the body out of reach until the fight is over.
- Scene changes of others, benches the others rest at: nothing for the one who lies.
- Taken to another room by an ending or a cutscene: up there, as in a boss fight.
- Enemies: a downed player is no target (marked as the dead are).

The server keeps these players apart from the fights (`ServerBossDeathManager.Everywhere.cs`); the client asks as for
a boss fight and the server says which of the two it is, so that a first blow that starts a fight stays a boss death.
