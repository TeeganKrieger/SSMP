# Deaths in a boss fight (experiment)

Server setting `BossDeathMode`, changeable while playing by an admin: `/set bossdeathmode normal|spectate|respawnoutside`
(or 0/1/2). Default `Normal`, which is the unchanged game: the client detour returns the game's own method and the
server keeps no fight records.

## What a boss fight is
A running arena (a `BattleScene` in Locked/Started, or a closed arena gate, as stored by the server), with a player
inside it and a living boss reported in the scene (`BossRegistry`). Latched until the arena stops running. Gauntlets
(a `BattleScene` with waves and doors, no boss) count as boss fights while they run: the client reports them as one, and
their enemies scale by the boss health factor. Steel Soul saves behave as in Normal. In a memory (every death there is non-lethal) a spectator
without cocoon or lost rosaries watches the same way and then wakes where the game would have woken them; Red's
memory is left alone.
Members: every player who has been inside while it ran.

While no arena runs, a fight also starts with the first hit between a living boss and a player (also in a room whose
doors may still shut; the arena takes over then), with everyone in the scene as member (`ServerFightTracker`, see
`boss-join.md`). There a locked out player is sent back to the bench on entering the room.

## Spectate
The death animation plays, then the respawn is held back. The camera follows a living member (left/right switches), a
line of text names them. The spectator is hidden for the others, so not targeted or hit.
The hold sits BEFORE `GameManager.PlayerDead` runs: that method preloads the respawn scene, and another load during a
pending preload hangs the game. The game is saved when the hold starts; the respawn afterwards is the game's own.

Released by: fight won (3 s later), wipe, fight over, no living member to show (5 s), mode changed, `/return`,
disconnect or server shutdown, quit to menu (no load is started), a scene change, 300 s timeout.

## RespawnOutside
The death and respawn are the game's own. Until the fight ends the arena doors close for that player while they are
outside, `/tp` to the fight is refused, and if they still get inside they are sent back to the bench after 1.5 s.

## Wipe and reset
Wipe: no member alive in the fight. Members who left the scene (teleport, quit, crash) or are outside the arena bounds
for 8 s count as gone. An emptied scene resets by itself. If other players are still in it, the server drops the
scene's entity and arena state and they load the scene again where they stand.

In Blue Angel's cave who is left of the battle gate (x 52.5) is inside the fight, in every mode. In the normal mode,
which otherwise keeps no record, the cave alone is reset this way 5 s after everybody inside has died and left.

## Scene host
A dying scene host already hands the role to another player in the scene; this stays. A spectator or dead member is
only picked if nobody else is there, so boss logic never depends on a dead hero.

## Events
`boss_death_mode_changed`, `boss_fight_started`, `boss_fight_over`, `boss_wipe`, `boss_reset` (kind forced/natural),
`boss_reset_reload`, `spectate_started`, `spectate_target`, `spectate_ended` (reason), `spectate_skipped` (reason),
`respawn_blocked_door` (doors_closed/returned).
