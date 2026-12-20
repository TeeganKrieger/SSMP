# Death sync (special death enemies)

## Vanilla flow (`HealthManager.Die`, decompiled)

`Die(dir, type, nail, source, ignoreEvasion, flingMult, overrideSpecialDeath, disallowDropFling)` returns at once when
`isDead`. Otherwise, when `overrideSpecialDeath` is false it sends `ZERO HP` to the FSM (and `LAVA DEATH`). If
`hasSpecialDeath` it then only runs `NonFatalHit` and the drop action and **returns, isDead stays false**; without it,
`FATAL DAMAGE` is sent and the entity dies (`isDead = true`, `OnDeath`, `EnemyDeathEffects.ReceiveDeathEvent`).

A special death enemy dies later: its FSM reacts to `ZERO HP` and runs `InstaDeath`, which calls
`Die(..., overrideSpecialDeath: true)`. That second call is the real death. `HealthManager.Update` calls `Die` every frame
for a live enemy below y -400, and hits on an enemy with hp <= 0 call it again, each call re-sending `ZERO HP`.

## What our code did wrong

`HealthManagerComponent.HealthManagerOnDie` (host copy) sent a Death packet after **every** Die call, also when the
entity did not die and also when it was already dead. The client applied it with `Die(dir, type, ignoreEvasion)`, i.e.
`overrideSpecialDeath = false`. For a special death client copy that is the non-fatal path again, so the final real
death (override true on the host) never killed the client copy (its FSMs are disabled, nothing else finishes it).
Per-frame Die calls (summons below y -400, Moss Mother fight) also produced a packet per frame (the 2-8 fps hang) and a
`ZERO HP` per frame that restarts the death sequence of the host FSM. Introduced with the first entity sync
(`8f141b9`); the `entity_die_deferred` log (`e4625db`) made it visible and was logged on each of those calls.
The client FSM guard (`e4625db`) only touches `_fsms.Client` in the controlled branch, never the host FSMs.

## Handling now

- Host Die on a dead entity: nothing is sent.
- Special death, non-fatal call: forwarded to the game at most every 0.25 s (unscaled) per entity; no packet; the
  `entity_die_deferred` event is logged once per entity.
- Real death on the host (isDead after the call): Death packet. The client copy runs
  `Die(..., overrideSpecialDeath: client.hasSpecialDeath)` so corpse, drops and death effects play.
- The client FSM guard skips anything on the host object or in the host FSM list.

## Late joiners

A client that enters a scene mid fight can get entity updates for IDs it did not register at scene load. Such updates
request up to 3 rescans per scene (2 s apart, scene clients only) that register objects that are not part of a
registered entity yet, then replay the buffered updates (`entity_late_rescan` event). If the missing entity is
registered by the host under an ID derived from another position than the late joiner computes, the IDs still differ;
check `entity_late_rescan` live.
