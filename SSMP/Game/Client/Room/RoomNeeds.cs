// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SSMP.Game.Client.Entity;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Room;

/// <summary>
/// The part of the room that a living boss's fight needs, as it is for the scene host: the parents of the boss, what
/// the room FSMs on those parents can switch (any branch: which one runs is chosen by each player's own save), and the
/// objects that the boss talks to (targets of the events of its FSMs and its GameObject variables, with an FSM of
/// their own, and their parents). A player whose own room chose a variant without the fight follows the scene host
/// while the boss is alive, and so does who becomes scene host: a boss that sends an event to an object that is off
/// waits for the answer forever (Tormented Trobbio and the trapdoors). Objects are only switched, no FSM of the room
/// is set or sent anything, so nothing goes into this player's save.
/// </summary>
internal class RoomNeeds {
    /// <summary>The first part of the message about the list.</summary>
    public const string PulseType = "needed";

    private const float Interval = 1f;

    /// <summary>Least time between two messages: the variables of a fighting boss change all the time.</summary>
    private const float SendInterval = 3f;

    private const int MaxObjects = 128;

    /// <summary>How often one object is switched on: what keeps switching itself off is left alone.</summary>
    private const int MaxSwitches = 3;

    private readonly Dictionary<string, int> _switches = new();

    /// <summary>Marks of an entry: a parent of the boss, any other object that is on, one that is off.</summary>
    private const char Boss = 'b';

    private const char On = '1';
    private const char Off = '0';

    private static readonly Dictionary<Type, FieldInfo[]> TargetFields = new();

    private readonly EntityManager _entityManager;
    private readonly Func<bool> _othersInScene;
    private readonly Action<string> _send;

    /// <summary>The event targets of the FSMs of the bosses, read once per FSM.</summary>
    private readonly Dictionary<PlayMakerFSM, List<FsmEventTarget>> _targets = new();

    /// <summary>Scene host: what was last said. Otherwise: what the scene host last said.</summary>
    private string _sent = "";

    private (char Mark, string Path)[] _received = [];

    /// <summary>The objects of the received paths that were found, and what was last logged about each.</summary>
    private readonly Dictionary<string, Transform> _found = new();

    private readonly Dictionary<string, string> _logged = new();
    private float _next;
    private float _nextSend;

    private readonly RoomLooks _looks;

    public RoomNeeds(RoomLooks looks, EntityManager entityManager, Func<bool> othersInScene, Action<string> send) {
        _looks = looks;
        _entityManager = entityManager;
        _othersInScene = othersInScene;
        _send = send;
    }

    public void Clear() {
        _targets.Clear();
        _sent = "";
        _received = [];
        _found.Clear();
        _logged.Clear();
        _switches.Clear();
    }

    /// <summary>Scene host: say the list again, somebody new is here.</summary>
    public void Repeat() {
        _sent = "";
        _next = _nextSend = 0f;
    }

    public void Update() {
        if (Time.unscaledTime < _next) return;

        _next = Time.unscaledTime + Interval;
        if (!_entityManager.IsSceneRoleDetermined) return;

        try {
            if (!_entityManager.IsSceneHost) {
                // Whoever is here after this player was host has to be told anew
                _sent = "";
                Follow();
                return;
            }

            if (!_othersInScene()) {
                _sent = "";
                return;
            }

            var entries = Entries();
            // A boss that is hidden for a moment keeps the list, a dead one ends it
            if (entries.Count == 0 && IsBossLeft()) return;

            var list = string.Join("|", entries.Select(e => e.Mark + e.Path));
            if (list == _sent || Time.unscaledTime < _nextSend) return;

            _sent = list;
            _nextSend = Time.unscaledTime + SendInterval;
            _send(PulseType + "|" + list);
            TestEventLog.Log(
                "room_needed_sent", ("count", entries.Count), ("objects", entries.Select(e => e.Mark + e.Path).ToList())
            );
        } catch (Exception e) {
            Logger.Debug($"Could not keep up what the fight of the room needs: {e.Message}");
        }
    }

    public void OnPulse(string[] parts) {
        _received = parts.Skip(1).Where(p => p.Length > 1).Select(p => (p[0], p.Substring(1))).ToArray();
        _next = 0f;
    }

    /// <summary>Scene host: what the fights of the living bosses need, parents first.</summary>
    public List<(char Mark, string Path)> Entries() {
        var entries = new List<(char Mark, string Path)>();
        foreach (var entity in _entityManager.ActiveEntities.ToArray()) {
            if (!BossRegistry.IsLivingActiveBoss(entity, true)) continue;

            var boss = entity.Object.Host;
            var parents = new Stack<Transform>();
            for (var t = boss.transform.parent; t != null; t = t.parent) parents.Push(t);

            foreach (var parent in parents) Put(entries, boss, parent.gameObject, Boss);
            foreach (var parent in parents) AddSwitched(entries, boss, parent);

            foreach (var fsm in boss.GetComponentsInChildren<PlayMakerFSM>(true)) {
                if (!_targets.TryGetValue(fsm, out var targets)) _targets[fsm] = targets = Targets(fsm);

                foreach (var target in targets) {
                    if (target.gameObject != null) {
                        AddAddressed(entries, boss, fsm.Fsm.GetOwnerDefaultTarget(target.gameObject));
                    }
                }

                foreach (var variable in fsm.FsmVariables.GameObjectVariables) {
                    AddAddressed(entries, boss, variable.Value);
                }
            }
        }

        return entries;
    }

    /// <summary>
    /// Scene host: the paths of the particle systems of the room that the living bosses' FSMs started and that go on
    /// (the fog on the floor of Tormented Trobbio's stage).
    /// </summary>
    public List<string> Particles() {
        var paths = new List<string>();
        foreach (var entity in _entityManager.ActiveEntities.ToArray()) {
            if (!BossRegistry.IsLivingActiveBoss(entity, true)) continue;

            var boss = entity.Object.Host;
            foreach (var fsm in boss.GetComponentsInChildren<PlayMakerFSM>(true)) {
                EntityInitializer.CheckPreProcessFsm(fsm);

                foreach (var action in fsm.FsmStates.SelectMany(s => s.Actions)) {
                    var owner = action switch {
                        PlayParticleEmitter a => a.gameObject,
                        PlayParticleEmitterChildren a => a.gameObject,
                        _ => null
                    };
                    var target = owner == null ? null : fsm.Fsm.GetOwnerDefaultTarget(owner);
                    if (target == null || target.scene != boss.scene || target.transform.IsChildOf(boss.transform) ||
                        !RoomLooks.MayFollow(target)) continue;

                    foreach (var particles in target.GetComponentsInChildren<ParticleSystem>()) {
                        // A burst is over before anybody enters
                        if (!particles.isEmitting || !particles.main.loop) continue;

                        var path = RoomSync.PathOf(particles.transform);
                        if (paths.Count < MaxObjects && !paths.Contains(path)) paths.Add(path);
                    }
                }
            }
        }

        return paths;
    }

    /// <summary>Who is about to become scene host: switch on what was on for the previous one.</summary>
    public void OnBecomingHost() {
        Apply(false);
        _received = [];
    }

    /// <summary>
    /// Scene client: if the fight stands in a part of the room that is off here (this player's own save chose another
    /// variant of the room), have the room as the scene host has it.
    /// </summary>
    private void Follow() {
        if (_received.Any(e => e.Mark == Boss && Find(e.Path) is { } parent && !parent.gameObject.activeSelf)) {
            Apply(true);
        }
    }

    private void Apply(bool alsoOff) {
        foreach (var (mark, path) in _received) {
            if (mark == Off && !alsoOff) continue;

            _switches.TryGetValue(path, out var switches);
            if (switches >= MaxSwitches) continue;

            try {
                // The same rules as for a player who enters: no walls on top of this player, no pickups taken away
                var how = Find(path) == null
                    ? "missing"
                    : _looks.Apply([RoomLooks.Type, path, "a", mark == Off ? "0" : "1"]);
                if (how == "on") _switches[path] = switches + 1;
                if (how.Length == 0 || _logged.TryGetValue(path, out var last) && last == how) continue;

                _logged[path] = how;
                TestEventLog.Log("room_needed_applied", ("object", path), ("how", how));
            } catch (Exception e) {
                Logger.Warn($"Could not switch '{path}' as the scene host has it:\n{e}");
            }
        }
    }

    private Transform? Find(string path) {
        if (_found.TryGetValue(path, out var found) && found != null) return found;

        found = RoomSync.FindByPath<Transform>(path);
        if (found != null) _found[path] = found!;
        return found;
    }

    private bool IsBossLeft() => _entityManager.ActiveEntities.Any(e =>
        BossRegistry.IsBoss(e.Type) && e.Object.Host != null &&
        e.Object.Host.TryGetComponent<HealthManager>(out var health) && health.hp > 0 && !health.isDead
    );

    /// <summary>What the FSMs of a parent of the boss can switch, each as it is now.</summary>
    private static void AddSwitched(List<(char Mark, string Path)> entries, GameObject boss, Transform parent) {
        foreach (var fsm in parent.GetComponents<PlayMakerFSM>()) {
            EntityInitializer.CheckPreProcessFsm(fsm);

            foreach (var action in fsm.FsmStates.SelectMany(s => s.Actions)) {
                switch (action) {
                    case ActivateGameObject a:
                        Switched(fsm.Fsm.GetOwnerDefaultTarget(a.gameObject));
                        break;
                    case ActivateGameObjectDelay a:
                        Switched(fsm.Fsm.GetOwnerDefaultTarget(a.gameObject));
                        break;
                    case HutongGames.PlayMaker.Actions.ActivateAllChildren a:
                        Children(a.gameObject.Value);
                        break;
                    case ActivateAllChildrenV2 a:
                        Children(a.gameObject.Value);
                        break;
                }
            }
        }

        return;

        void Switched(GameObject? target) {
            if (target != null) Put(entries, boss, target, target.activeSelf ? On : Off);
        }

        void Children(GameObject? of) {
            if (of == null) return;

            foreach (Transform child in of.transform) Switched(child.gameObject);
        }
    }

    private static void AddAddressed(List<(char Mark, string Path)> entries, GameObject boss, GameObject? target) {
        // Only what can receive an event and is on
        if (target == null || !target.activeInHierarchy || !target.GetComponent<PlayMakerFSM>()) return;

        var chain = new Stack<Transform>();
        for (var t = target.transform; t != null; t = t.parent) chain.Push(t);

        foreach (var node in chain) Put(entries, boss, node.gameObject, On);
    }

    private static void Put(List<(char Mark, string Path)> entries, GameObject boss, GameObject target, char mark) {
        // Not the boss and its parts, and not what was made while playing: the other player does not find it
        if (target.scene != boss.scene || target.transform.IsChildOf(boss.transform) ||
            target.transform.root.name.EndsWith("(Clone)", StringComparison.Ordinal) ||
            !RoomLooks.MayFollow(target)) return;

        var path = RoomSync.PathOf(target.transform);
        if (entries.Count < MaxObjects && entries.All(e => e.Path != path)) entries.Add((mark, path));
    }

    private static List<FsmEventTarget> Targets(PlayMakerFSM fsm) {
        var targets = new List<FsmEventTarget>();
        EntityInitializer.CheckPreProcessFsm(fsm);

        foreach (var state in fsm.FsmStates) {
            foreach (var action in state.Actions) {
                if (action == null) continue;

                var type = action.GetType();
                if (!TargetFields.TryGetValue(type, out var fields)) {
                    TargetFields[type] = fields = type.GetFields(BindingFlags.Instance | BindingFlags.Public)
                        .Where(f => f.FieldType == typeof(FsmEventTarget)).ToArray();
                }

                foreach (var field in fields) {
                    if (field.GetValue(action) is FsmEventTarget {
                            target: FsmEventTarget.EventTarget.GameObject or
                            FsmEventTarget.EventTarget.GameObjectFSM
                        } target) targets.Add(target);
                }
            }
        }

        return targets;
    }
}
