// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections.Generic;
using System.Linq;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SSMP.Game.Client.Entity;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.BossJoin;

/// <summary>
/// Follows the bosses of a scene that were seen alive. The scene host tells the server which journal entry each has
/// (for its name in the defeat message) and, for a boss without a defeat flag, when it is really beaten.
/// </summary>
internal class BossWinWatch {
    /// <summary>Bosses that no defeat flag records. Karmelita only in her memory, elsewhere she has one.</summary>
    private static readonly HashSet<EntityType> Flagless = [
        EntityType.SummonedSaviour, EntityType.BellEater, EntityType.GarmondAndZaza, EntityType.PlasmifiedZango,
        EntityType.GargantGloom, EntityType.GrandMotherSilk, EntityType.LostLace, EntityType.LastClaw,
        EntityType.SkarrsingerKarmelita, EntityType.Shakra, EntityType.MapperSparNPC
    ];

    /// <summary>
    /// Bosses whose HP runs out before the end (phases, several parts): only this state of this script is the end.
    /// </summary>
    private static readonly Dictionary<EntityType, (string Fsm, string State)> EndStates = new() {
        { EntityType.BellEater, ("Centipede Control", "Bell Best Appear") },
        { EntityType.GrandMotherSilk, ("Phase Control", "Disappear") },
        { EntityType.GarmondAndZaza, ("Control", "Death NPC") },
        // Shakra's duel fills her health again when she yields. Only running out of it leads here, not a lost duel
        { EntityType.MapperSparNPC, ("Attack Enemies", "Defeat Shout 2") }
    };

    /// <summary>
    /// Bosses of which each body is a boss of its own: a room has several that have nothing to do with each other, so
    /// one that sleeps or walks elsewhere holds up no win (two Gargant Glooms in Abyss_02b). The server has the same
    /// list.
    /// </summary>
    private static readonly HashSet<EntityType> OwnBodies = [EntityType.GargantGloom];

    private class Boss {
        public EntityType Type;
        public HealthManager Health = null!;
        public string Record = "";
        public PlayMakerFSM? End;
        public float NextLookup;
        /// <summary>The HP it was first seen with.</summary>
        public int StartHp;
        /// <summary>
        /// It lost HP while watched. A boss that the room removes on loading, as beaten before, never does.
        /// </summary>
        public bool Hurt;
        public bool Told;
        /// <summary>Its win was passed on (<see cref="OwnBodies"/>, the others go by their type).</summary>
        public bool Won;
    }

    private readonly ScriptedDeaths _scriptedDeaths;
    private readonly System.Action<System.Action<BossJoinData>> _send;

    private readonly List<Boss> _bosses = [];
    private readonly HashSet<EntityType> _beaten = [];

    public BossWinWatch(ScriptedDeaths scriptedDeaths, System.Action<System.Action<BossJoinData>> send) {
        _scriptedDeaths = scriptedDeaths;
        _send = send;
    }

    public void Clear() {
        _bosses.Clear();
        _beaten.Clear();
    }

    /// <summary>A boss that lives. One that was dead on entering never gets here, so it is never announced.</summary>
    public void Watch(EntityType type, HealthManager health) {
        if (_bosses.Any(b => ReferenceEquals(b.Health, health))) return;

        // The room was loaded anew under the same name: a new fight, with its own win
        if (_bosses.All(b => b.Type != type || b.Health == null)) _beaten.Remove(type);

        _bosses.Add(new Boss {
            Type = type, Health = health, StartHp = health.hp, Record = RecordOf(health.gameObject)
        });
    }

    public void Check(string scene, bool isSceneHost) {
        if (!isSceneHost) return;

        foreach (var boss in _bosses) {
            // The field is still there after the object is gone
            boss.Hurt |= boss.Health.hp < boss.StartHp;

            // Also without a record: the server learns which boss the room has
            if (!boss.Told) {
                boss.Told = true;
                Send(boss, false);
            }

            if (!Flagless.Contains(boss.Type) || boss.Won || _beaten.Contains(boss.Type) ||
                boss.Type == EntityType.SkarrsingerKarmelita && !scene.StartsWith("Memory_") || !IsBeaten(boss)) {
                continue;
            }

            if (OwnBodies.Contains(boss.Type)) {
                boss.Won = true;
            } else {
                _beaten.Add(boss.Type);
            }
            Send(boss, true);
            TestEventLog.Log("boss_win_seen", ("scene", scene), ("boss", boss.Type.ToString()), ("record", boss.Record));
        }
    }

    private void Send(Boss boss, bool won) => _send(data => {
        data.Boss = boss.Type.ToString();
        data.Record = boss.Record;
        data.Won = won;
    });

    private bool IsBeaten(Boss boss) {
        // Shakra may lose all of it in one hit and be full again before the next look; her end state says enough
        if (!boss.Hurt && boss.Type != EntityType.MapperSparNPC) return false;

        if (EndStates.TryGetValue(boss.Type, out var end)) {
            if (boss.End == null && Time.unscaledTime >= boss.NextLookup) {
                boss.NextLookup = Time.unscaledTime + 1f;
                boss.End = Object.FindObjectsByType<PlayMakerFSM>(FindObjectsSortMode.None).FirstOrDefault(
                    f => (f.FsmName == end.Fsm || f.name == end.Fsm) && f.FsmStates.Any(s => s.Name == end.State)
                );
            }

            return boss.End != null && boss.End.ActiveStateName == end.State;
        }

        // Also read after the object is gone: a dead boss may be destroyed before the next look
        var health = boss.Health;
        var dead = health.isDead ||
                   health != null && health.hp <= 0 && health.hasSpecialDeath &&
                   _scriptedDeaths.IsOver(boss.Type, health);

        // Of several bodies the last one decides
        return dead && (OwnBodies.Contains(boss.Type) || !_bosses.Any(
            other => other.Type == boss.Type && other.Health != null && !other.Health.isDead && other.Health.hp > 0
        ));
    }

    /// <summary>
    /// The journal record of a boss: the one of its death effects, else the one its own script enters, else the one
    /// the script of its prepared corpse enters (Blue Angel).
    /// </summary>
    internal static string RecordOf(GameObject boss) {
        var effects = boss.GetComponent<EnemyDeathEffects>();
        var record = effects == null ? null : EnemyDeathEffectsAccess.JournalRecordOf(effects);
        if (record != null) return record.name;

        var corpses = boss.GetComponentsInChildren<PlayMakerFSM>(true)
                          .Where(fsm => fsm.gameObject != boss && fsm.name.StartsWith("Corpse "));
        foreach (var action in boss.GetComponents<PlayMakerFSM>().Concat(corpses).SelectMany(Actions)) {
            var value = action switch {
                RecordJournalKill kill => kill.Record?.Value,
                RecordJournalKillV2 kill => kill.Record?.Value,
                _ => null
            };
            if (value is EnemyJournalRecord entered) return entered.name;
        }

        return "";
    }

    private static IEnumerable<FsmStateAction> Actions(PlayMakerFSM fsm) {
        // A corpse that waits to be used has its actions not loaded yet
        EntityInitializer.CheckPreProcessFsm(fsm);
        return fsm.FsmStates.SelectMany(state => state.Actions);
    }
}
