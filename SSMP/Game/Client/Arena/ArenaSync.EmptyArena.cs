// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections.Generic;
using System.Linq;
using HutongGames.PlayMaker;
using SSMP.Game.Client.Entity;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Arena;

/// <summary>
/// A last safety net: doors that shut this player in with nothing to fight open again. Only in rooms of a boss and not
/// for arenas with waves (their BattleScene looks after its doors). After the death of a boss it comes sooner and first
/// lets the room's own script run its end.
/// </summary>
internal partial class ArenaSync {
    /// <summary>
    /// Long enough for a boss that enters late, a pause between two parts of a fight and the game's own end of one.
    /// </summary>
    private const float EmptyArenaSeconds = 30f;

    /// <summary>The same once a boss of the room died: nothing more is to come then.</summary>
    private const float BeatenArenaSeconds = 10f;

    private const string BattleEnd = "BATTLE END";

    /// <summary>Without a known arena, only a player this close to a shut door is shut in by it.</summary>
    private const float NearDoorDistance = 30f;

    /// <summary>From the boss's death the heart of a room has this long to appear.</summary>
    private const float HeartComesSeconds = 60f;

    private float _beatenSince = -1f;
    private bool _heldForReward;
    private float _rewardCheck;
    private float _emptySince = -1f;
    private bool _roomEndTried;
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
        if (shut.Count == 0 || ArenaRuns() || !IsShutIn(hero.transform.position, shut) || !IsBossRoomEmpty() ||
            RewardKeepsDoors()) {
            _emptySince = -1f;
            return;
        }

        if (_emptySince < 0f) _emptySince = Time.unscaledTime;
        // A wave fight that is not over keeps the longer time, whatever died in it
        var beaten = (_bossDead || _scriptedDeath) &&
                     _arenas.Values.All(a => a.Scene == null || a.Phase == ArenaPhase.Completed);
        if (Time.unscaledTime - _emptySince < (beaten ? BeatenArenaSeconds : EmptyArenaSeconds)) return;

        _emptySince = -1f;
        // Its gates, camera and floors. Should the doors stay shut all the same, they get their event next time
        if (beaten && !_roomEndTried && TryEndRoomScript()) return;

        foreach (var gate in shut) {
            _applyingGate = gate;
            gate.Fsm.SendEvent(GateOpen);
            _applyingGate = null;
            if (beaten) {
                TestEventLog.Log(
                    "arena_gates_forced", ("scene", CurrentScene), ("by", "gate_event"), ("key", gate.Key)
                );
            } else {
                TestEventLog.Log("arena_gate_no_enemy", ("scene", CurrentScene), ("key", gate.Key));
            }
        }
    }

    /// <summary>
    /// The game keeps the doors of a heart room shut until the heart is taken: no safety net may open them before.
    /// </summary>
    private bool RewardKeepsDoors() {
        if (Time.unscaledTime < _rewardCheck) return _heldForReward;

        _rewardCheck = Time.unscaledTime + 1f;
        var held = false;
        if (Reward.SilkHearts.FlagOfRoom(SceneUtil.GetCurrentSceneName()) is { } flag && PlayerData.instance != null) {
            if (!_bossDead && !_scriptedDeath) _beatenSince = -1f;
            else if (_beatenSince < 0f) _beatenSince = Time.unscaledTime;

            held = Room.SilkHeartOfferSync.Waits() || _beatenSince >= 0f && !PlayerData.instance.GetBool(flag) &&
                Time.unscaledTime - _beatenSince < HeartComesSeconds;
        }

        if (held && !_heldForReward) TestEventLog.Log("arena_gates_held_reward", ("scene", CurrentScene));
        return _heldForReward = held;
    }

    /// <summary>
    /// Run the end of the room's own battle script: send the event it waits for, or, if it never got as far as waiting
    /// for it, put it where that event leads.
    /// </summary>
    private bool TryEndRoomScript() {
        foreach (var fsm in UnityEngine.Object.FindObjectsByType<PlayMakerFSM>(UnityEngine.FindObjectsSortMode.None)) {
            if (fsm.FsmName != "Control" || fsm.name != "Boss Scene" || !fsm.isActiveAndEnabled) continue;

            var listeners = fsm.FsmStates.Where(s => s.Transitions.Any(t => t.EventName == BattleEnd)).ToList();
            var ends = listeners.Select(s => s.Transitions.First(t => t.EventName == BattleEnd).ToState)
                .Distinct().ToList();
            var current = fsm.Fsm.ActiveState;
            if (ends.Count != 1 || current == null) continue;

            var own = current.Name;
            string by;
            if (listeners.Contains(current)) {
                by = "room_event";
                fsm.SendEvent(BattleEnd);
            } else if (LeadsTo(current, listeners)) {
                by = "room_state";
                fsm.SetState(ends[0]);
            } else {
                continue;
            }

            _roomEndTried = true;
            TestEventLog.Log(
                "arena_gates_forced", ("scene", CurrentScene), ("by", by), ("own", own), ("to", ends[0])
            );
            return true;
        }

        return false;
    }

    /// <summary>Whether the script can still get from this state to one of the others: it is before them.</summary>
    private static bool LeadsTo(FsmState from, List<FsmState> targets) {
        var seen = new HashSet<FsmState> { from };
        var open = new Stack<FsmState>();
        open.Push(from);
        while (open.Count > 0) {
            foreach (var transition in open.Pop().Transitions) {
                var next = transition.ToFsmState;
                if (next == null || !seen.Add(next)) continue;
                if (targets.Contains(next)) return true;

                open.Push(next);
            }
        }

        return false;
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
            if (shown != null && shown.TryGetComponent<HealthManager>(out var fallen) && fallen.hp <= 0 &&
                ScriptedDead.Contains(fallen)) {
                continue;
            }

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
