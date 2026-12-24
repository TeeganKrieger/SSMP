using System.Linq;
using SSMP.Game.Client.Entity;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Arena;

/// <summary>
/// A last safety net: doors that shut this player in with nothing to fight open again. Only in rooms of a boss and not
/// for arenas with waves (their BattleScene looks after its doors).
/// </summary>
internal partial class ArenaSync {
    /// <summary>
    /// Long enough for a boss that enters late, a pause between two parts of a fight and the game's own end of one.
    /// </summary>
    private const float EmptyArenaSeconds = 30f;

    /// <summary>Without a known arena, only a player this close to a shut door is shut in by it.</summary>
    private const float NearDoorDistance = 30f;

    private float _emptySince = -1f;
    private float _nextEmptyCheck;

    private void TickEmptyArena() {
        if (Time.unscaledTime < _nextEmptyCheck) return;

        _nextEmptyCheck = Time.unscaledTime + 1f;
        var hero = HeroController.instance;
        // Not while the game holds the player (cutscenes) or stands still
        if (_muted || !_netClient.IsConnected || hero == null || !hero.acceptingInput || Time.timeScale <= 0f) {
            _emptySince = -1f;
            return;
        }

        var shut = _gates.Values.Where(
            g => g.Fsm != null && g.Closed && (g.LocalClose || g.WasClosed) && g.Fsm.isActiveAndEnabled &&
                 IsShut(g.Fsm.gameObject)
        ).ToList();
        if (shut.Count == 0 || ArenaRuns() || !IsShutIn(hero.transform.position, shut) || !IsBossRoomEmpty()) {
            _emptySince = -1f;
            return;
        }

        if (_emptySince < 0f) _emptySince = Time.unscaledTime;
        if (Time.unscaledTime - _emptySince < EmptyArenaSeconds) return;

        _emptySince = -1f;
        foreach (var gate in shut) {
            _applyingGate = gate;
            gate.Fsm.SendEvent(GateOpen);
            _applyingGate = null;
            TestEventLog.Log("arena_gate_no_enemy", ("scene", CurrentScene), ("key", gate.Key));
        }
    }

    private bool IsShutIn(Vector2 hero, System.Collections.Generic.List<Gate> shut) =>
        GateArenaArea() is { } area
            ? area.Contains(hero)
            : shut.Any(g => Vector2.Distance(g.Fsm.transform.position, hero) < NearDoorDistance);

    /// <summary>Whether this room has a boss, and neither a boss nor another enemy in the arena is alive.</summary>
    private bool IsBossRoomEmpty() {
        var bossRoom = false;
        var area = GateArenaArea();
        foreach (var entity in _entityManager.ActiveEntities) {
            var boss = BossRegistry.IsBoss(entity.Type);
            bossRoom |= boss;

            var shown = IsHost ? entity.Object.Host : entity.Object.Client;
            if (shown == null || !shown.activeInHierarchy ||
                !boss && area?.Contains((Vector2) shown.transform.position) != true) continue;

            // His fight goes on although there is no health to see
            if (BossRegistry.LivesWithoutHealth(entity.Type)) return false;

            if (!shown.TryGetComponent<HealthManager>(out var health) || health.isDead ||
                health.hp <= 0 && !health.hasSpecialDeath) continue;

            // A body that passes its damage on (the second Conchfly) is beaten with the one it passes it to, and alone
            // if that one is gone. The target counts on its own as well
            var target = health.SendDamageTo;
            if (target == null || target.gameObject.activeInHierarchy && !target.isDead &&
                (target.hp > 0 || target.hasSpecialDeath)) {
                return false;
            }
        }

        return bossRoom;
    }
}
