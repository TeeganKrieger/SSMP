// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections.Generic;
using System.Linq;
using SSMP.Game.Client.Ending;
using SSMP.Game.Client.Entity;
using SSMP.Game.Client.Reward;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Arena;

/// <summary>
/// Once the boss of a room counts as beaten, no takeover, reload, late entry or change of host may leave or make its
/// doors shut: a player who did not finish the boss is not sent away and back, and has nothing that would open them.
/// Such doors are not shut on the host's word any more, and a player who is shut in by them for
/// <see cref="BeatenShutSeconds"/> with full control has them opened.
/// </summary>
internal partial class ArenaSync {
    private const float BeatenShutSeconds = 10f;

    /// <summary>Two doors this close in height, with the hero between them and this near, shut the hero in.</summary>
    private const float PairHeight = 8f;

    private const float PairDistance = 60f;

    private float _beatenShutSince = -1f;
    private float _nextBeatenCheck;

    /// <summary>The doors that got their open event and may still be shut.</summary>
    private readonly HashSet<PlayMakerFSM> _beatenAsked = [];

    private static ArenaSync? _beatenRooms;

    /// <summary>Whether the boss of the current room is beaten and nothing wants its doors shut.</summary>
    public static bool IsBeatenRoom() => _beatenRooms?.IsBeatenAndQuiet() == true;

    private void ClearBeatenDoors() {
        _beatenShutSince = -1f;
        _beatenAsked.Clear();
    }

    /// <summary>
    /// Whether the boss of this room is beaten. A room with a known defeat flag goes by that alone (a later fight in the
    /// same room has its own), else by the death seen here or the flags of the bosses that stand in the room.
    /// </summary>
    private bool IsRoomBeaten() {
        var data = PlayerData.instance;
        if (data == null) return false;

        var scene = CurrentScene;
        var flags = BossRewardTable.ByFlag.Values
                                   .Where(b => b.Scene == scene && !b.Flag.Contains(':')).Select(b => b.Flag).ToList();
        if (SilkHearts.FlagOfRoom(scene) is { } heart) flags.Add(heart);
        if (flags.Count > 0) return flags.All(data.GetBool);
        // A death seen here is not the room's while a boss that is still to be beaten lives: a wave of the gauntlet
        // before it can count as a boss (the Fly Chief before Karmelita), and so can the first of a pair
        if (_bossDead || _scriptedDeath) return !UnbeatenBossStands(data);

        flags = _entityManager.ActiveEntities.Select(e => BossNames.FlagOf(e.Type)).OfType<string>()
                              .Where(f => !f.Contains(':')).ToList();
        return flags.Count > 0 && flags.All(data.GetBool);
    }

    /// <summary>
    /// A living boss that is switched on here and whose defeat flag is not set. Never a switched off one: rooms hold
    /// pooled copies and other variants of their boss, which would keep a won room's doors shut for good.
    /// </summary>
    private bool UnbeatenBossStands(PlayerData data) {
        foreach (var entity in _entityManager.ActiveEntities) {
            if (!BossRegistry.IsBoss(entity.Type) || BossNames.FlagOf(entity.Type) is not { } flag ||
                flag.Contains(':') || data.GetBool(flag)) {
                continue;
            }

            if (!BossRegistry.IsLivingActiveBoss(entity, IsHost)) continue;

            var boss = IsHost ? entity.Object.Host : entity.Object.Client;
            if (boss.GetComponent<HealthManager>() is { } health && ScriptedDead.Contains(health)) continue;

            if (_overruledDeathLogged != CurrentScene) {
                _overruledDeathLogged = CurrentScene;
                TestEventLog.Log("arena_room_not_beaten", ("scene", CurrentScene), ("boss", entity.Type.ToString()));
            }

            return true;
        }

        return false;
    }

    private string? _overruledDeathLogged;

    /// <summary>The boss is beaten and nothing is left that could want the doors shut.</summary>
    private bool IsBeatenAndQuiet() =>
        IsRoomBeaten() && !ArenaRuns() && !IsBossFighting() && !BindSequence.IsBinding && !RewardKeepsDoors();

    private void TickBeatenDoors() {
        if (Time.unscaledTime < _nextBeatenCheck) return;

        _nextBeatenCheck = Time.unscaledTime + 1f;
        var hero = HeroController.SilentInstance;
        if (_muted || hero == null || !InvulnerabilityWatch.HasFullControl(hero) || EndingSync.InSequence ||
            !IsBeatenAndQuiet() || ShuttingIn(hero.transform.position) is not { Count: > 0 } doors) {
            ClearBeatenDoors();
            return;
        }

        if (_beatenShutSince < 0f) _beatenShutSince = Time.unscaledTime;
        if (Time.unscaledTime - _beatenShutSince < BeatenShutSeconds) return;

        // Again after a moment, should a door not have reacted
        _beatenShutSince = Time.unscaledTime - BeatenShutSeconds + 3f;
        foreach (var fsm in doors) {
            var byEvent = _beatenAsked.Add(fsm);
            if (byEvent) {
                _applyingGate = GetGate(fsm);
                fsm.SendEvent(GateOpen);
                _applyingGate = null;
            } else {
                fsm.gameObject.SetActive(false);
            }

            TestEventLog.Log(
                "arena_beaten_gate_opened", ("scene", CurrentScene), ("key", PathOf(fsm.transform)),
                ("by", byEvent ? "event" : "inactive")
            );
        }
    }

    /// <summary>
    /// The shut doors that hold a hero at this place: those that this mod knows were closed, if the hero is inside
    /// them, and a pair on both sides of the hero (also of doors that were shut since the room loaded).
    /// </summary>
    private List<PlayMakerFSM> ShuttingIn(Vector2 hero) {
        static bool Shut(PlayMakerFSM? fsm) => fsm != null && fsm.isActiveAndEnabled && IsShut(fsm.gameObject);

        var closed = _gates.Values.Where(g => Shut(g.Fsm) && g.Closed && (g.LocalClose || g.WasClosed)).ToList();
        var all = closed.Select(g => g.Fsm).Concat(_gateWatches.Select(w => w.Fsm).Where(Shut)).Distinct().ToList();

        var doors = new HashSet<PlayMakerFSM>();
        if (closed.Count > 0 && IsShutIn(hero, closed)) doors.UnionWith(closed.Select(g => g.Fsm));

        bool Beside(PlayMakerFSM fsm) =>
            Mathf.Abs(fsm.transform.position.y - hero.y) < PairHeight &&
            Mathf.Abs(fsm.transform.position.x - hero.x) < PairDistance;
        var left = all.Where(f => Beside(f) && f.transform.position.x < hero.x).ToList();
        var right = all.Where(f => Beside(f) && f.transform.position.x > hero.x).ToList();
        if (left.Count > 0 && right.Count > 0) {
            doors.UnionWith(left);
            doors.UnionWith(right);
        }

        return doors.ToList();
    }
}
