// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using HutongGames.PlayMaker.Actions;
using SSMP.Game.Client.Entity;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Arena;

/// <summary>
/// Gauntlets (see <see cref="GauntletRooms"/>): whether one runs here, and a safety net for one that has nothing left to
/// fight and does not go on.
/// </summary>
internal partial class ArenaSync {
    /// <summary>
    /// After this long with nothing to fight, the enemies that are left get what a takeover gives them, once.
    /// </summary>
    private const float GauntletReviveSeconds = 15f;

    /// <summary>After this long, if that did not help, they are killed.</summary>
    private const float GauntletKillSeconds = 30f;

    /// <summary>Who was hit this recently is being fought and is left alone.</summary>
    private const float GauntletHitSeconds = 15f;

    /// <summary>An enemy that gets this far in a second moves as in a fight.</summary>
    private const float GauntletMoves = 0.5f;

    /// <summary>What the safety net knows of one enemy of a gauntlet.</summary>
    internal sealed class EnemyWatch {
        public int Hp;
        public float HitAt = float.NegativeInfinity;
        public Vector2 Position;
        public bool Moved;
        public bool Revived;
        public int Wave = -1;
    }

    /// <summary>Where an enemy was last inside its arena, how far out it was at the last look and how often in a row it
    /// had gone further.</summary>
    internal readonly record struct Stray(Vector2? LastInside, float Outside, int Looks);

    /// <summary>How far outside the arena an enemy still counts as one that can be reached.</summary>
    private const float GauntletReach = 10f;

    /// <summary>The same from the battle object, where the arena's area is not known.</summary>
    private const float GauntletUnknownReach = 150f;

    /// <summary>A relative move this far takes an enemy out of the room until its wave.</summary>
    private const float ParkingDistance = 100f;

    /// <summary>Further than this from the origin an object is in no room: it is parked.</summary>
    private const float ParkedBeyond = 600f;

    /// <summary>
    /// Some wave enemies wait for their wave far above the room: their start moves them there by a relative move, and
    /// their entry moves them back by the same. Switching such an enemy off and on (the room and this mod both do)
    /// restarts its FSM, which would move it a second time and let its entry end out of reach, so that the battle
    /// never goes on. A far move that takes an already parked object further away is left out.
    /// </summary>
    private static void OnTranslate(Action<Translate> orig, Translate self) {
        if (!self.everyFrame && !self.lateUpdate && !self.fixedUpdate && self.Fsm != null &&
            self.Fsm.GetOwnerDefaultTarget(self.gameObject) is { } target) {
            var offset = self.vector is { IsNone: false } vector ? vector.Value : Vector3.zero;
            if (self.x is { IsNone: false } x) offset.x = x.Value;
            if (self.y is { IsNone: false } y) offset.y = y.Value;
            offset.z = 0f;

            var position = (Vector2) target.transform.position;
            if (offset.magnitude >= ParkingDistance && position.magnitude >= ParkedBeyond &&
                (position + (Vector2) offset).magnitude > position.magnitude) {
                TestEventLog.Log(
                    "entity_parked_move_skipped", ("scene", CurrentScene), ("object", target.name),
                    ("y", System.Math.Round(position.y, 1))
                );
                self.Finish();
                return;
            }
        }

        orig(self);
    }

    /// <summary>Whether a gauntlet of the current scene runs. A room with a boss is a boss room, not a gauntlet.</summary>
    public bool GauntletRuns => _arenas.Values.Any(a =>
        a.Scene != null && a.Phase is ArenaPhase.Locked or ArenaPhase.Started && GauntletRooms.Is(a.Scene)) &&
                                !HasBossEntity();

    /// <summary>Whether the current scene has a gauntlet, running or not.</summary>
    public bool HasGauntlet => _arenas.Values.Any(a => a.Scene != null && GauntletRooms.Is(a.Scene)) &&
                               !HasBossEntity();

    /// <summary>A gauntlet was won here, with the zone of the map it is in.</summary>
    public event Action<string>? GauntletWon;

    /// <summary>Scene host: tell of a gauntlet whose end came after it was seen running.</summary>
    private void NoteGauntlet(BattleArena arena) {
        var phase = arena.Phase;
        if (phase is ArenaPhase.Locked or ArenaPhase.Started) {
            if (!GauntletRooms.Is(arena.Scene)) return;

            arena.RanAsGauntlet = true;
            // Also dead at the end, so looked at while it runs
            arena.RanWithBoss |= HasBossEntity();
        } else if (phase == ArenaPhase.Completed && arena.RanAsGauntlet) {
            arena.RanAsGauntlet = false;
            var gameManager = global::GameManager.SilentInstance;
            if (!arena.RanWithBoss && gameManager != null) {
                GauntletWon?.Invoke(CurrentScene + "|" + gameManager.GetCurrentMapZone());
            }
        }
    }

    private bool HasBossEntity() => _entityManager.ActiveEntities.Any(BossRegistry.IsFightableBoss);

    /// <summary>
    /// Scene host: while no enemy of the waves so far can be fought (not there, not visible, not solid or far out of
    /// the room) and the battle does not go on, first switch them on again and only then kill them. A part of the battle
    /// without enemies, which the room plays itself, does not count, and neither does time in which this player cannot
    /// act (talks, cutscenes).
    /// </summary>
    private void TickStuckGauntlet(BattleArena arena) {
        var now = Time.time;
        if (now < arena.NextStuckCheck) return;

        arena.NextStuckCheck = now + 1f;
        var scene = arena.Scene;
        if (arena.Phase != ArenaPhase.Started || arena.RecountAt > 0f || !scene.isActiveAndEnabled ||
            !GauntletRooms.Is(scene) || HasBossEntity()) {
            arena.StuckFor = 0f;
            return;
        }

        Watch(arena, now);
        ReturnRunaways(arena);
        var left = WaveEnemies(scene).Where(h => !IsDead(h)).ToList();
        // Nothing living: only a count that is behind, where the current wave had enemies that are gone now
        var miscounted = left.Count == 0 && scene.currentEnemies > scene.enemiesToNext &&
                         arena.Watched.Values.Any(w => w.Wave == scene.currentWave);
        if (arena.StuckWave != scene.currentWave || left.Count == 0 && !miscounted || CanFight(arena, now)) {
            arena.StuckWave = scene.currentWave;
            arena.StuckFor = 0f;
            return;
        }

        var hero = HeroController.SilentInstance;
        if (hero == null || !hero.acceptingInput) return;

        arena.StuckFor += 1f;
        var next = scene.currentWave + 1 < scene.waves.Count ? scene.waves[scene.currentWave + 1] : null;
        var extra = next != null ? next.startDelay : 0f;
        // Enemies that were never switched on may wait for a part that the room plays: they get twice the time
        var patience = left.Count > 0 && left.All(h => !h.gameObject.activeInHierarchy) ? 2f : 1f;

        if (arena.StuckFor >= GauntletReviveSeconds * patience + extra) {
            Revive(arena, left);
        }

        if (arena.StuckFor < GauntletKillSeconds * patience + extra) return;

        arena.StuckFor = 0f;
        foreach (var health in left) {
            // A second round for one that did not die: it is taken out of its wave
            if (arena.Killed.Add(health) && health.gameObject.activeInHierarchy) {
                health.Die(null, AttackTypes.Generic, true);
            } else {
                Remove(health.transform);
            }
        }

        TestEventLog.Log(
            "arena_gauntlet_recovered", ("scene", CurrentScene), ("key", arena.Key), ("wave", scene.currentWave),
            ("enemies", string.Join(",", left.Select(h => h.name))), ("count", scene.currentEnemies)
        );
        // Counts again once the deaths are through, which also moves on a battle that only miscounted
        arena.RecountAt = Time.unscaledTime + TakeoverCheckDelay;
    }

    /// <summary>
    /// A wave enemy on its way out of the room for good (a jump of a body that no gravity pulls back) is brought back
    /// to where it was last inside, else to the middle of the arena, with a body that falls and lands.
    /// </summary>
    private void ReturnRunaways(BattleArena arena) {
        if (arena.Inside is not { } inside) return;

        foreach (var wave in arena.Scene.waves) {
            if (wave == null) continue;

            foreach (Transform child in wave.transform) {
                var health = child.GetComponent<HealthManager>();
                if (health == null || IsDead(health) || !child.gameObject.activeInHierarchy) continue;

                var position = (Vector2) child.position;
                var outside = ArenaFixes.Outside(
                    inside.xMin, inside.yMin, inside.xMax, inside.yMax, position.x, position.y
                );
                arena.Strays.TryGetValue(health, out var stray);
                if (outside <= 0f) {
                    arena.Strays[health] = new Stray(position, 0f, 0);
                    continue;
                }

                var looks = ArenaFixes.RunsAway(outside, stray.Outside) ? stray.Looks + 1 : 0;
                arena.Strays[health] = stray with { Outside = outside, Looks = looks };
                if (looks < 3) continue;

                var back = stray.LastInside ?? inside.center;
                var body = child.GetComponent<Rigidbody2D>();
                TestEventLog.Log(
                    "arena_runaway_returned", ("scene", CurrentScene), ("key", arena.Key), ("enemy", child.name),
                    ("x", System.Math.Round(position.x, 1)), ("y", System.Math.Round(position.y, 1)),
                    ("kinematic", body != null && body.isKinematic),
                    ("states", string.Join(",", child.GetComponents<PlayMakerFSM>()
                        .Select(fsm => $"{fsm.FsmName}:{fsm.ActiveStateName}")))
                );

                child.position = new Vector3(back.x, back.y, child.position.z);
                if (body != null) {
                    body.isKinematic = false;
                    body.linearVelocity = Vector2.zero;
                }

                foreach (var collider in child.GetComponents<Collider2D>()) collider.enabled = true;
                if (child.GetComponent<MeshRenderer>() is { } renderer) renderer.enabled = true;
                arena.Strays[health] = new Stray(back, 0f, 0);
            }
        }
    }

    /// <summary>Once for each enemy: shown, solid, its FSMs on and told of the battle again.</summary>
    private void Revive(BattleArena arena, List<HealthManager> enemies) {
        var revived = new List<string>();
        foreach (var health in enemies) {
            if (!arena.Watched.TryGetValue(health, out var watch) || watch.Revived) continue;

            watch.Revived = true;
            var enemy = health.gameObject;
            if (!enemy.activeSelf) Entity.Entity.ActivateObject(enemy, true);
            if (enemy.GetComponent<MeshRenderer>() is { } renderer) renderer.enabled = true;
            foreach (var collider in enemy.GetComponents<Collider2D>()) collider.enabled = true;
            foreach (var fsm in enemy.GetComponents<PlayMakerFSM>()) fsm.enabled = true;
            if (enemy.GetComponent<PlayMakerFSM>() != null) FSMUtility.SendEventToGameObject(enemy, "BATTLE START");
            revived.Add(health.name);
        }

        if (revived.Count == 0) return;

        TestEventLog.Log(
            "arena_gauntlet_revived", ("scene", CurrentScene), ("key", arena.Key), ("wave", arena.Scene.currentWave),
            ("enemies", string.Join(",", revived))
        );
    }

    /// <summary>Note who was hit and who moved since the last look.</summary>
    private void Watch(BattleArena arena, float now) {
        foreach (var health in Enemies(arena)) {
            var position = (Vector2) health.transform.position;
            if (!arena.Watched.TryGetValue(health, out var watch)) {
                arena.Watched[health] = watch = new EnemyWatch { Hp = health.hp, Position = position };
            }

            if (health.hp < watch.Hp) watch.HitAt = now;
            watch.Moved = Vector2.Distance(position, watch.Position) > GauntletMoves;
            watch.Hp = health.hp;
            watch.Position = position;
        }

        for (var i = 0; i <= arena.Scene.currentWave && i < arena.Scene.waves.Count; i++) {
            foreach (Transform child in arena.Scene.waves[i].transform) {
                if (child.GetComponent<HealthManager>() is { } health && arena.Watched.TryGetValue(health, out var w)) {
                    w.Wave = i;
                }
            }
        }
    }

    /// <summary>The enemies of the waves so far, and any other in the scene: some leave their wave as they fight, and
    /// summoned ones were never in it.</summary>
    private IEnumerable<HealthManager> Enemies(BattleArena arena) =>
        WaveEnemies(arena.Scene).Concat(_entityManager.ActiveEntities
            .Select(e => e.Object.Host == null ? null : e.Object.Host.GetComponent<HealthManager>())
            .Where(h => h != null))
            .Distinct();

    /// <summary>The enemies of the waves that have come, as far as they are still in their wave.</summary>
    private static IEnumerable<HealthManager> WaveEnemies(BattleScene scene) =>
        scene.waves.Take(scene.currentWave + 1)
             .Where(wave => wave != null)
             .SelectMany(wave => wave.transform.Cast<Transform>())
             .Select(child => child.GetComponent<HealthManager>())
             .Where(health => health != null);

    /// <summary>
    /// Whether there is anything to fight: an enemy that was just hit, or one in reach that is solid and can be seen or
    /// moves about.
    /// </summary>
    private bool CanFight(BattleArena arena, float now) {
        var origin = (Vector2) arena.Scene.transform.position;

        return Enemies(arena).Any(health => {
            if (IsDead(health) || !arena.Watched.TryGetValue(health, out var watch)) return false;
            if (now - watch.HitAt < GauntletHitSeconds) return true;
            if (!health.gameObject.activeInHierarchy) return false;

            var position = (Vector2) health.transform.position;
            var there = arena.Inside is { } inside
                ? Rect.MinMaxRect(
                    inside.xMin - GauntletReach, inside.yMin - GauntletReach,
                    inside.xMax + GauntletReach, inside.yMax + GauntletReach
                ).Contains(position)
                : Vector2.Distance(position, origin) < GauntletUnknownReach;
            return there && IsSolid(health) &&
                   (watch.Moved || health.GetComponentsInChildren<Renderer>().Any(r => r.enabled));
        });
    }

    /// <summary>
    /// Whether the enemy can be hit: by its own colliders, as those below it are mostly ranges it watches with, which
    /// stay on. Only one without any of its own is judged by those below.
    /// </summary>
    private static bool IsSolid(HealthManager health) {
        var own = health.GetComponents<Collider2D>();
        if (own.Length == 0) own = health.GetComponentsInChildren<Collider2D>();
        return own.Any(c => c.enabled);
    }
}
