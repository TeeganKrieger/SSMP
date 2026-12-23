using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HutongGames.PlayMaker;
using SSMP.Game.Client.Entity;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Room;

/// <summary>
/// The objects of the room that a living boss talks to (targets of the events of its FSMs and its GameObject
/// variables, with an FSM of their own, and their parents) as far as they are switched on for the scene host. A boss
/// that sends an event to an object that is off waits for the answer forever (Tormented Trobbio and the trapdoors),
/// so who becomes scene host switches them on first. The list of the previous host is gone when they leave, so the
/// scene host says it ahead, whenever it changes.
/// </summary>
internal class RoomNeeds {
    /// <summary>The first part of the message about the list.</summary>
    public const string PulseType = "needed";

    private const float Interval = 1f;

    private const int MaxObjects = 48;

    private static readonly Dictionary<Type, FieldInfo[]> TargetFields = new();

    private readonly EntityManager _entityManager;
    private readonly Func<bool> _othersInScene;
    private readonly Action<string> _send;

    /// <summary>The event targets of the FSMs of the bosses, read once per FSM.</summary>
    private readonly Dictionary<PlayMakerFSM, List<FsmEventTarget>> _targets = new();

    /// <summary>Scene host: what was last said. Otherwise: what the scene host last said.</summary>
    private string _sent = "";

    private string[] _received = [];
    private float _next;

    public RoomNeeds(EntityManager entityManager, Func<bool> othersInScene, Action<string> send) {
        _entityManager = entityManager;
        _othersInScene = othersInScene;
        _send = send;
    }

    public void Clear() {
        _targets.Clear();
        _sent = "";
        _received = [];
    }

    /// <summary>Scene host: say the list again, somebody new is here.</summary>
    public void Repeat() {
        _sent = "";
        _next = 0f;
    }

    public void Update() {
        if (Time.unscaledTime < _next) return;

        _next = Time.unscaledTime + Interval;
        if (!_entityManager.IsSceneRoleDetermined || !_entityManager.IsSceneHost || !_othersInScene()) {
            // Whoever is here next, or after this player was host again, has to be told anew
            _sent = "";
            return;
        }

        try {
            var paths = Paths();
            // A boss that is hidden for a moment keeps the list, a dead one ends it
            if (paths.Count == 0 && IsBossLeft()) return;

            var list = string.Join("|", paths);
            if (list == _sent) return;

            _sent = list;
            _send(PulseType + "|" + list);
            TestEventLog.Log("room_needed_sent", ("count", paths.Count), ("objects", paths));
        } catch (Exception e) {
            Logger.Debug($"Could not list what the boss talks to: {e.Message}");
        }
    }

    public void OnPulse(string[] parts) => _received = parts.Skip(1).Where(p => p.Length > 0).ToArray();

    /// <summary>Scene host: the paths of the switched on objects that the living bosses talk to, parents first.
    /// </summary>
    public List<string> Paths() {
        var paths = new List<string>();
        foreach (var entity in _entityManager.ActiveEntities.ToArray()) {
            if (!BossRegistry.IsLivingActiveBoss(entity, true)) continue;

            var boss = entity.Object.Host;
            foreach (var fsm in boss.GetComponentsInChildren<PlayMakerFSM>(true)) {
                if (!_targets.TryGetValue(fsm, out var targets)) _targets[fsm] = targets = Targets(fsm);

                foreach (var target in targets) {
                    if (target.gameObject != null) {
                        Add(paths, boss, fsm.Fsm.GetOwnerDefaultTarget(target.gameObject));
                    }
                }

                foreach (var variable in fsm.FsmVariables.GameObjectVariables) {
                    Add(paths, boss, variable.Value);
                }
            }
        }

        return paths;
    }

    /// <summary>Who is about to become scene host: switch on what was on for the previous one.</summary>
    public void OnBecomingHost() {
        foreach (var path in _received) {
            try {
                var found = RoomSync.FindByPath<Transform>(path);
                if (found != null && found!.gameObject.activeSelf) continue;

                var how = "missing";
                if (found != null) {
                    var target = found!.gameObject;
                    if (!RoomLooks.MayFollow(target)) {
                        how = "refused";
                    } else if (RoomLooks.IsWallAtHero(target)) {
                        how = "solid";
                    } else {
                        target.SetActive(true);
                        how = "on";
                    }
                }

                TestEventLog.Log("room_needed_activated", ("object", path), ("how", how));
            } catch (Exception e) {
                Logger.Warn($"Could not switch on '{path}' that the boss talks to:\n{e}");
            }
        }

        _received = [];
    }

    private bool IsBossLeft() => _entityManager.ActiveEntities.Any(e =>
        BossRegistry.IsBoss(e.Type) && e.Object.Host != null &&
        e.Object.Host.TryGetComponent<HealthManager>(out var health) && health.hp > 0 && !health.isDead
    );

    private static void Add(List<string> paths, GameObject boss, GameObject? target) {
        // Only what can receive an event, is on, and is not a part of the boss
        if (target == null || !target.activeInHierarchy || target.scene != boss.scene ||
            target.transform.IsChildOf(boss.transform) || !target.GetComponent<PlayMakerFSM>() ||
            target.transform.root.name.EndsWith("(Clone)", StringComparison.Ordinal) ||
            !RoomLooks.MayFollow(target)) return;

        var chain = new Stack<Transform>();
        for (var t = target.transform; t != null; t = t.parent) chain.Push(t);

        foreach (var node in chain) {
            var path = RoomSync.PathOf(node);
            if (paths.Count < MaxObjects && !paths.Contains(path)) paths.Add(path);
        }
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
