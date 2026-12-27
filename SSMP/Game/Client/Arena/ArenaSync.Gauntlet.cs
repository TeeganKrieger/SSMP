// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections.Generic;
using System.Linq;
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
    /// <summary>Longer than an enemy hides in a fight or a wave takes to come.</summary>
    private const float GauntletStuckSeconds = 25f;

    /// <summary>How far outside the arena an enemy still counts as one that can be reached.</summary>
    private const float GauntletReach = 25f;

    /// <summary>The same from the battle object, where the arena's area is not known.</summary>
    private const float GauntletUnknownReach = 150f;

    /// <summary>Whether a gauntlet of the current scene runs. A room with a boss is a boss room, not a gauntlet.</summary>
    public bool GauntletRuns => _arenas.Values.Any(a =>
        a.Scene != null && a.Phase is ArenaPhase.Locked or ArenaPhase.Started && GauntletRooms.Is(a.Scene)) &&
                                !HasBossEntity();

    /// <summary>Whether the current scene has a gauntlet, running or not.</summary>
    public bool HasGauntlet => _arenas.Values.Any(a => a.Scene != null && GauntletRooms.Is(a.Scene)) &&
                               !HasBossEntity();

    private bool HasBossEntity() => _entityManager.ActiveEntities.Any(e => BossRegistry.IsBoss(e.Type));

    /// <summary>
    /// Scene host: while no enemy of the waves so far can be hit (not there, not visible, not solid or far out of the
    /// room) and the battle does not go on, the leftovers are killed and the waves counted again.
    /// </summary>
    private void TickStuckGauntlet(BattleArena arena) {
        var now = Time.time;
        if (now < arena.NextStuckCheck) return;

        arena.NextStuckCheck = now + 1f;
        var scene = arena.Scene;
        if (arena.Phase != ArenaPhase.Started || arena.RecountAt > 0f || !scene.isActiveAndEnabled ||
            !GauntletRooms.Is(scene) || arena.StuckWave != scene.currentWave ||
            HasBossEntity() || CanFight(arena)) {
            arena.StuckWave = scene.currentWave;
            arena.StuckSince = now;
            return;
        }

        var next = scene.currentWave + 1 < scene.waves.Count ? scene.waves[scene.currentWave + 1] : null;
        if (now - arena.StuckSince < GauntletStuckSeconds + (next != null ? next.startDelay : 0f)) return;

        arena.StuckSince = now;
        var left = new List<string>();
        foreach (var health in WaveEnemies(scene).ToList()) {
            if (IsDead(health)) continue;

            left.Add(health.name);
            // A second round for one that did not die: it is taken out of its wave
            if (arena.Tried.Add(health) && health.gameObject.activeInHierarchy) {
                health.Die(null, AttackTypes.Generic, true);
            } else {
                Remove(health.transform);
            }
        }

        TestEventLog.Log(
            "arena_gauntlet_recovered", ("scene", CurrentScene), ("key", arena.Key), ("wave", scene.currentWave),
            ("enemies", string.Join(",", left)), ("count", scene.currentEnemies)
        );
        // Counts again once the deaths are through, which also moves on a battle that only miscounted
        arena.RecountAt = Time.unscaledTime + TakeoverCheckDelay;
    }

    /// <summary>The enemies of the waves that have come, as far as they are still in their wave.</summary>
    private static IEnumerable<HealthManager> WaveEnemies(BattleScene scene) =>
        scene.waves.Take(scene.currentWave + 1)
             .Where(wave => wave != null)
             .SelectMany(wave => wave.transform.Cast<Transform>())
             .Select(child => child.GetComponent<HealthManager>())
             .Where(health => health != null);

    /// <summary>Whether there is anything to fight: an enemy of the waves, or any other that stands in the arena.</summary>
    private bool CanFight(BattleArena arena) {
        var origin = (Vector2) arena.Scene.transform.position;

        bool Reachable(HealthManager health) {
            if (IsDead(health) || !health.gameObject.activeInHierarchy) return false;

            var position = (Vector2) health.transform.position;
            var there = arena.Inside is { } inside
                ? Rect.MinMaxRect(
                    inside.xMin - GauntletReach, inside.yMin - GauntletReach,
                    inside.xMax + GauntletReach, inside.yMax + GauntletReach
                ).Contains(position)
                : Vector2.Distance(position, origin) < GauntletUnknownReach;
            return there && health.GetComponentsInChildren<Collider2D>().Any(c => c.enabled) &&
                   health.GetComponentsInChildren<Renderer>().Any(r => r.enabled);
        }

        // Some leave their wave as they fight, and summoned ones were never in it
        return WaveEnemies(arena.Scene).Any(Reachable) || _entityManager.ActiveEntities.Any(e =>
            e.Object.Host != null && e.Object.Host.GetComponent<HealthManager>() is { } health && Reachable(health));
    }
}
