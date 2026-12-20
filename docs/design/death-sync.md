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

## Revives

Some enemies come back after a real death: Slubberlug and the Wraith (FSM runs `SetHP`/`RefillHP`/`HealToMax`, object
is re-enabled, e.g. hp 33/68 again), Pond Skipper (Death then Emerge), wisp-type enemies. The Death packet already made
the client copy dead (`isDead` true, object deactivated), and the active update alone did not clear that state, so the
client no longer saw an enemy the host had alive.

- Detection (host, `HealthManagerComponent.CheckHostRevive`, each frame after the HP check): a Death packet was sent
  (`_deathSent`) and the host object now has `isDead` false, `hp > 0` and is active in the hierarchy. It stays pending
  while the object is still inactive. The special death flow cannot trigger it: no Death packet is sent while
  `isDead` is false, so `_deathSent` is not set.
- Packet: no new packet type. The `Death` component data now starts with a bool; `true` is a revive followed by the
  host hp (int), `false` is the unchanged death payload. The HP delta packet of the same frame is sent first, the
  absolute hp in the revive packet then wins on the client.
- Client (`ApplyRevive`): sets hp and `isDead = false` on both copies, resets the pending heal correction and reactivates
  the client copy. Position, animation and FSM sync resume as for any active controlled entity (the normal Active
  update from the host is idempotent with it).
- No spawn is involved, so a pooled or reset object cannot double-spawn: the revive only touches the existing client copy.
  Scene reloads destroy the component (and `_deathSent`); host transfer clears `_deathSent` in `InitializeHost/Client`.
- Late joiners: the Death/revive packet is not stored by the server. Its stored state is Active plus Health (hp), which
  after a revive is active with hp > 0, so a fresh copy is correct without the packet.
- Test events: `entity_revived` (host), `entity_revive_applied` (client), see `docs/test-events.md`.

## Bosses that stay after their death (follow mode)

A boss whose death leads to an interaction (Widow's bind) must not end the client copy at the Death packet. The Death
payload carries a follow mode (`none`, `object`, `corpse`): the client copy stays and mirrors the host object, or its
corpse is frozen and mirrored, and interactions of the dying boss are blocked on scene clients. See
`docs/design/boss-rewards.md` sections 3 and 4. The Death payload starts with a kind byte now (0 death, 1 revive,
2 corpse state).

## Hit events of remote hits (special death FSMs)

A remote hit reaches the scene host as an HP delta only, so the FSMs of the host object never got the events that
`HealthManager.TakeDamage` sends (`HIT`, `TOOK DAMAGE`, `SING DURATION END`). Special death FSMs (Savage Beastfly, Bell
Eater, Volt Vyrm "Death Hit", Groal, Lost Lace, Grandmother Silk, Phantom, Immolater) wait for such a hit event after
`ZERO HP` and stayed at hp <= 0 with `isDead` false. `HealthManagerComponent.DeliverRemoteHitEvents` now sends them on
the host object (before the HP is applied, like vanilla) for every remote hit with damage, and sends `TOOK DAMAGE` once
more after `Die` for a special death enemy at or below zero HP that is not dead yet (the FSM entered its death state on
`ZERO HP` in between). The repeated `Die` per further hit (1b45c73) stays: it is what vanilla does for hits on hp <= 0.
