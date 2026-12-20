# Enemy and boss aggro

The scene host runs the AI of all enemies, so only the scene host decides whom an enemy targets. Targeting is
implemented in `GamePatcher.EnemyTargeting.cs`, `GamePatcher.PlayerDetection.cs` and `GamePatcher.Aggro.cs`.

## Building blocks (unchanged)

- Every enemy owner (the `HealthManager` object) has an *approved target* (`EnemyApprovedTargets`), a tracked player
  root: the local hero or a registered remote player (`PlayerTargetRegistry`).
- The approved target is forced onto the enemy's AI: `GetHero` actions, targeted FSM actions (`ActionRegistry`
  target action list, retargeted on `OnEnter` and every 0.2 s for the active state), `Walker`/`WalkerV2`/
  `ScuttlerControl` hero fields, `AlertRange.IsHeroInRange` and `LineOfSightDetector`.
- Acquisition: `AlertRange.IsHeroInRange` and `LineOfSightDetector.Update` pick the nearest player inside an
  acquiring alert range (with line of sight) and approve it. Ranges whose name contains `Chomp`, `Unalert`, `Hit`
  (or the registry's `non_acquiring_ranges`) only validate an existing target.

## Behaviour before (Vanilla)

- A target is only ever approved through alert ranges or line-of-sight detectors. An enemy without them (most
  bosses) never gets an approved target and keeps vanilla behaviour: it targets the local `HeroController`, i.e.
  the host player, regardless of who fights it.
- An approved target is replaced only when an alert range reports a candidate that is closer by more than
  `TargetSwitchDistanceBias` (4 squared units) or when the approved target is no longer in/visible from the range.
  This is evaluated only when the FSM queries the range, not periodically.
- The 0.2 s refresh only copies the approved target into the AI; it never chooses one.
- When the approved target leaves all alert ranges the line-of-sight detector drops it. A target that is destroyed
  (disconnect, scene change) or inactive is treated as none and the enemy falls back to the vanilla hero. A dead
  player was not treated specially. The maps are cleared on scene change.

## Modes (`EnemyAggroMode`, server setting, byte)

| Value | Mode | Behaviour |
| --- | --- | --- |
| 0 (default) | Hybrid | The last player that hit the enemy within `AggroLastHitSeconds` (default 4) is targeted; otherwise the closest valid player. |
| 1 | Closest | Always the closest valid player. |
| 2 | LastAttacker | The last player that hit the enemy as long as it is valid (no time limit), otherwise the closest valid player. |
| 3 | Vanilla | The behaviour described above; none of the new logic runs. |

Set with `/set aggro <0-3>` and `/set aggrolasthit <seconds>`.

### Last attacker

- Local hits: the `HealthManager.TakeDamage` IL hook records the host hero when the hit source is local.
- Remote hits: the health update relayed by the server already carries the sender player ID
  (`EntityNetworkData.SenderId`). `HealthManagerComponent.UpdateHealth` calls `GamePatcher.NoteRemoteEnemyHit` on
  the scene host for every damaging update. No packet change was needed.
- The record is `(player, unscaled time)` per enemy owner. It is cleared with the target caches on scene change
  and on entity destruction.
- A last attacker is valid when its object exists (in the scene, not disconnected), is active, not dead (local
  `cState.dead`; remote: a `PlayerDeath` report within the last 5 s) and within 80 units of the enemy.

### Closest

- Evaluated on the 0.2 s refresh (`RefreshEnemyAggroTargets`, scene host only) for every active entity with a live
  `HealthManager`.
- Candidates: alive, active players; for enemies with acquiring alert ranges additionally inside one of the ranges
  with line of sight; for enemies without alert ranges (bosses) any player within 80 units.
- Hysteresis: the target only switches when the candidate is closer by the 4 squared unit bias and closer than 0.7x
  the squared distance of the current target, or when the current target is no longer a candidate (dead, left,
  out of range).
- Enemies with alert ranges that have no target yet are not given one by the refresh (aggro stays with the
  alert-range acquisition, so sleeping enemies do not wake up), except through a last hit. Enemies without alert
  ranges are given the closest player (`reason: acquire`).
- The acquisition hooks respect the modes: while a valid last attacker exists they do not switch away from it.

## Test event

`enemy_target_changed`, see `docs/test-events.md`. Logged on every approved target change with the reason
`acquire`, `closest` or `lastHit`.

## Risks and limitations

- AI that caches the hero transform when a state is entered (and does not run a targeted action or one of the
  refreshed fields afterwards) keeps its old target until the next state entry. Retargeting covers the `GetHero`
  and targeted FSM actions of the active state, `WalkerV2` and `ScuttlerControl`; other enemies may react only
  after their next attack or state change.
- Remote player death is only known from the `PlayerDeath` packet and ignored for 5 s; revival is not tracked, so a
  revived player can be skipped briefly.
- An enemy hit from outside its alert ranges keeps targeting the attacker but the range check can still report
  "not in range" to the FSM, which may de-aggro it as in vanilla.
- Hits that do not reduce HP of a non-host player's health update (for example blocked) are not recorded.
