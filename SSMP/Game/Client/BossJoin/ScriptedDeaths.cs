// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using MonoMod.RuntimeDetour;
using SSMP.Game.Client.Arena;
using SSMP.Game.Client.Entity;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.BossJoin;

/// <summary>
/// Special death bosses that are never marked dead: their FSM plays the death itself and leaves the object with no HP
/// (the Blueblood Whale). No HP alone does not tell that from a phase change or a faked death, so one of these has to
/// show it too. Only the scene host runs the FSMs, so only there this finds anything, which is enough for the server.
/// </summary>
internal class ScriptedDeaths {
    private const string ZeroHp = "ZERO HP";

    /// <summary>
    /// States in which the death of a boss ends although they can be left again (to talk to it, or to replay a pose).
    /// </summary>
    private static readonly Dictionary<EntityType, string> EndStates = new() {
        { EntityType.Trobbio, "Fanning" },
        { EntityType.Voltvyrm, "Open Arena" },
        { EntityType.BayPirateBoss, "Activate Final NPC" },
        { EntityType.GarmondAndZaza, "Death NPC" }
    };

    /// <summary>
    /// Bosses that are dead for everybody long before their object says so: the states of the script from the last hit
    /// to the end of the death. Such a boss is no fight to join and starts none. The Bell Eater's parts stay whole
    /// through its death, which lasts half a minute. The pair of Great Conchflies ends with one of them: the room's
    /// script kills that one and only stops the other, which keeps its HP.
    /// </summary>
    private static readonly Dictionary<EntityType, (string Object, string Fsm, string[] States)> DeathStates = new() {
        {
            EntityType.BellEater, ("Centipede Control", "Control", [
                "Wait For Both Left", "Death Pause", "Death Head Antic", "Death Head Up", "Death Head Roar",
                "Bellbeast Jumps In", "Bell Beast Connect", "Yank Wall L", "Shake Sequence", "Spit Head Out",
                "Bell Best Appear"
            ])
        }, {
            // The pair (listed under this type)
            EntityType.RagingConchfly, ("Boss Scene", "Control", [
                "Kill Final Driller", "Send Mourn Driller", "End Pause", "Battle End"
            ])
        }
    };

    /// <summary>The scripts of <see cref="DeathStates"/> found in this scene, and when to look again.</summary>
    private readonly Dictionary<EntityType, PlayMakerFSM> _deathScripts = new();
    private readonly Dictionary<EntityType, float> _nextLookup = new();
    private readonly HashSet<EntityType> _dying = [];

    /// <summary>The bosses whose FSM entered the kill into the journal.</summary>
    private readonly HashSet<HealthManager> _recorded = [];

    /// <summary>The bosses that were reported as dead, to log each once.</summary>
    private readonly HashSet<HealthManager> _over = [];

    private readonly List<Hook> _hooks = [];

    public void RegisterHooks() {
        try {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public;
            _hooks.Add(new Hook(
                typeof(RecordJournalKill).GetMethod(nameof(RecordJournalKill.OnEnter), flags), OnRecordKill
            ));
            _hooks.Add(new Hook(
                typeof(RecordJournalKillV2).GetMethod(nameof(RecordJournalKillV2.OnEnter), flags), OnRecordKillV2
            ));
        } catch (Exception e) {
            Logger.Error($"Could not hook the journal kill records for joining boss fights:\n{e}");
        }
    }

    public void DeregisterHooks() {
        foreach (var hook in _hooks) hook.Dispose();
        _hooks.Clear();
        Clear();
    }

    public void Clear() {
        _recorded.Clear();
        _over.Clear();
        _deathScripts.Clear();
        _nextLookup.Clear();
        _dying.Clear();
    }

    /// <summary>Whether a boss of this type plays its death, see <see cref="DeathStates"/>.</summary>
    public bool IsDying(EntityType type) {
        if (!DeathStates.TryGetValue(type, out var death)) return false;

        if (!_deathScripts.TryGetValue(type, out var script) || script == null) {
            if (_nextLookup.TryGetValue(type, out var next) && Time.unscaledTime < next) return false;

            _nextLookup[type] = Time.unscaledTime + 1f;
            script = UnityEngine.Object.FindObjectsByType<PlayMakerFSM>(FindObjectsSortMode.None)
                                .FirstOrDefault(f => f.name == death.Object && f.FsmName == death.Fsm &&
                                                     f.FsmStates.Any(s => s.Name == death.States[0]));
            if (script == null) return false;

            _deathScripts[type] = script;
        }

        if (!death.States.Contains(script.ActiveStateName)) {
            _dying.Remove(type);
            return false;
        }

        if (_dying.Add(type)) {
            TestEventLog.Log("boss_dying", ("boss", type.ToString()), ("state", script.ActiveStateName));
        }

        return true;
    }

    /// <summary>Whether a special death boss with no HP has finished dying.</summary>
    public bool IsOver(EntityType type, HealthManager health) {
        if (health.hp > 0) {
            // Alive again (a next phase, a reset)
            _recorded.Remove(health);
            _over.Remove(health);
            return false;
        }

        if (_over.Contains(health)) return true;

        var by = _recorded.Contains(health) ? "journal" :
            IsInEndState(type, health.gameObject) ? "end_state" :
            IsAtRest(health.gameObject) ? "at_rest" : null;
        if (by == null) return false;

        _over.Add(health);
        ArenaSync.NoteScriptedDeath(health);
        TestEventLog.Log("boss_scripted_death", ("object", health.gameObject.name), ("by", by));
        return true;
    }

    private static bool IsInEndState(EntityType type, GameObject boss) =>
        EndStates.TryGetValue(type, out var state) &&
        boss.GetComponents<PlayMakerFSM>().Any(f => f.enabled && f.ActiveStateName == state);

    /// <summary>
    /// Whether every FSM that reacts to the boss running out of HP sits in a state that leads nowhere.
    /// </summary>
    private static bool IsAtRest(GameObject boss) {
        var any = false;
        foreach (var fsm in boss.GetComponents<PlayMakerFSM>()) {
            if (!fsm.enabled || !(fsm.FsmGlobalTransitions.Any(t => t.EventName == ZeroHp) ||
                                  fsm.FsmStates.Any(s => s.Transitions.Any(t => t.EventName == ZeroHp)))) continue;

            var state = fsm.Fsm.ActiveState;
            if (state == null || state.Transitions.Length > 0) return false;

            any = true;
        }

        return any;
    }

    private void OnRecordKill(Action<RecordJournalKill> orig, RecordJournalKill self) {
        orig(self);
        Note(self.Fsm?.GameObject);
    }

    private void OnRecordKillV2(Action<RecordJournalKillV2> orig, RecordJournalKillV2 self) {
        orig(self);
        Note(self.Fsm?.GameObject);
    }

    /// <summary>The kill belongs to the nearest thing with health, so a minion's does not count for its boss.</summary>
    private void Note(GameObject? owner) {
        if (owner == null) return;

        var health = owner.GetComponentInParent<HealthManager>();
        if (health != null && health.hasSpecialDeath) _recorded.Add(health);
    }
}
