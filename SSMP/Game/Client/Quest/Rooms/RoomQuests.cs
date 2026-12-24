using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HutongGames.PlayMaker;
using MonoMod.RuntimeDetour;
using QuestPlaymakerActions;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client.Quest.Rooms;

/// <summary>
/// What a room only has with an accepted quest, it has if any player in it has that quest active: the players of a
/// room tell each other their active quests, and the room's own quest gates are answered with those as well. Only
/// the gates of the room are: what a player is offered, can turn in, counts and gets dropped stays their own, and
/// nothing is written to any save.
/// </summary>
/// <remarks>
/// The gates are <see cref="TestGameObjectActivator"/>, <see cref="SceneAdditiveLoadConditional"/> and the quest state
/// actions of room FSMs that neither talk nor start, count or end a quest. When another player's quests arrive, at the
/// next quiet moment: activators are evaluated again, loaders that loaded nothing load their scene late (see
/// <see cref="Room.AdditiveSceneSync.OnQuestsRaised"/>), and an FSM that ended for want of the quest starts over. The
/// quests of a player who leaves stay counted until the room is left, so nothing that is there is taken away.
/// </remarks>
internal class RoomQuests {
    /// <summary>The first part of the message with a player's active quests.</summary>
    public const string PulseType = "quests";

    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private const float Interval = 0.5f;

    /// <summary>Actions that make an FSM more than a room's gate: a talk, a board or a change of the quest.</summary>
    private static readonly string[] PersonalActionParts = [
        "Dialogue", "BeginQuest", "EndQuest", "YesNo", "QuestBoard", "QuestReward", "ConsumeTarget", "QuestCounter"
    ];

    /// <summary>Actions that keep an FSM from being started over.</summary>
    private static readonly string[] UnsafeActionParts = [
        "Spawn", "Create", "Instantiate", "Reward", "Collect", "Pickup", "SetPlayerData", "Save", "Currency", "GiveItem"
    ];

    private delegate bool Fulfilled(ref QuestTest test);

    private delegate bool FulfilledDetour(Fulfilled orig, ref QuestTest test);

    private readonly Func<bool> _othersInScene;
    private readonly Func<bool> _quiet;
    private readonly Action _raised;
    private readonly Action<string> _send;
    private readonly List<Hook> _hooks = [];

    /// <summary>The active quests of the other players of the room, as far as they have told them.</summary>
    private readonly HashSet<string> _others = [];

    private readonly HashSet<string> _logged = [];

    /// <summary>Quests of others that the room has not been asked about yet.</summary>
    private readonly List<string> _pending = [];

    /// <summary>
    /// Room FSMs that were told that the quest is not there, with the state that answer leads to, null if it only sets
    /// variables.
    /// </summary>
    private readonly Dictionary<PlayMakerFSM, (string Quest, string? NoState)> _refused = new();

    /// <summary>Set while a test is asked for the own player alone.</summary>
    private static bool _ownOnly;

    /// <summary>How deep the calls are inside a room's gate.</summary>
    private int _gate;

    private object? _ownSource;
    private string _own = "";
    private string? _sent;
    private float _next;

    /// <param name="othersInScene">Whether another player is in the room.</param>
    /// <param name="quiet">Whether this is no fight, talk or change of rooms.</param>
    /// <param name="raised">Called in a quiet moment after the quests of the room grew.</param>
    /// <param name="send">Sends to the others of the room.</param>
    public RoomQuests(Func<bool> othersInScene, Func<bool> quiet, Action raised, Action<string> send) {
        _othersInScene = othersInScene;
        _quiet = quiet;
        _raised = raised;
        _send = send;
    }

    /// <summary>What a test says about the own player, also while a gate of the room is being answered.</summary>
    public static T OwnOnly<T>(Func<T> read) {
        var before = _ownOnly;
        _ownOnly = true;
        try {
            return read();
        } finally {
            _ownOnly = before;
        }
    }

    public void RegisterHooks() {
        Add(typeof(QuestTest).GetProperty(nameof(QuestTest.IsFulfilled))?.GetGetMethod(),
            (FulfilledDetour) OnIsFulfilled);
        Add(typeof(TestGameObjectActivator).GetMethod("Evaluate", Members),
            (Action<Action<TestGameObjectActivator>, TestGameObjectActivator>) ((orig, self) => {
                _gate++;
                try {
                    orig(self);
                } finally {
                    _gate--;
                }
            }));
        Add(typeof(SceneAdditiveLoadConditional).GetMethod("TryTestLoad", Members),
            (Func<Func<SceneAdditiveLoadConditional, bool>, SceneAdditiveLoadConditional, bool>) ((orig, self) => {
                _gate++;
                try {
                    return orig(self);
                } finally {
                    _gate--;
                }
            }));

        AddAction<CheckQuestState>(
            (action, _) => action.Fsm.Event(action.TrackedEvent), action => action.NotTrackedEvent
        );
        AddAction<CheckQuestStateV2>(
            (action, _) => action.Fsm.Event(action.IncompleteEvent), action => action.NotTrackedEvent
        );
        AddAction<GetQuestState>(
            (action, _) => {
                action.IsAccepted.Value = true;
                action.IsCompleted.Value = false;
            }, _ => null
        );
    }

    public void DeregisterHooks() {
        foreach (var hook in _hooks) hook.Dispose();
        _hooks.Clear();
    }

    /// <summary>Another room.</summary>
    public void Clear() {
        _others.Clear();
        _logged.Clear();
        _pending.Clear();
        _refused.Clear();
        _sent = null;
        _next = Time.unscaledTime + Interval;
    }

    public void Update() {
        if (Time.unscaledTime < _next) return;

        _next = Time.unscaledTime + Interval;
        if (_pending.Count > 0 && _quiet()) {
            var added = _pending.ToList();
            _pending.Clear();
            Reevaluate(added);
            RestartRefused(added);
            _raised();
        }

        if (!_othersInScene()) {
            // Who comes next has not heard it
            _sent = null;
            return;
        }

        var own = Own();
        if (own == _sent) return;

        // The first time in this room the others are asked for theirs
        Send(own, _sent == null);
    }

    public void OnPulse(string[] parts) {
        if (parts.Length < 3) return;

        var added = parts[2].Split(';').Where(n => n.Length > 0 && _others.Add(n)).ToList();
        if (added.Count > 0) {
            TestEventLog.Log(
                "room_quests_received", ("scene", SceneUtil.GetCurrentSceneName()), ("added", string.Join(";", added))
            );
            _pending.AddRange(added);
        }

        if (parts[1] == "1") Send(Own(), false);
    }

    private void Send(string own, bool ask) {
        _sent = own;
        _send($"{PulseType}|{(ask ? "1" : "0")}|{own}");
        TestEventLog.Log(
            "room_quests_sent", ("scene", SceneUtil.GetCurrentSceneName()), ("quests", own), ("ask", ask)
        );
    }

    /// <summary>The names of the own accepted and unfinished quests.</summary>
    private string Own() {
        try {
            // The game keeps this list until a quest changes
            var active = QuestManager.GetActiveQuests();
            if (!ReferenceEquals(active, _ownSource)) {
                _ownSource = active;
                _own = string.Join(";", active.Where(q => q).Select(q => q.name));
            }
        } catch (Exception e) {
            Logger.Debug($"Could not read the active quests: {e.Message}");
        }

        return _own;
    }

    /// <summary>The activators of the room that ask for one of the quests.</summary>
    private void Reevaluate(List<string> quests) {
        foreach (var activator in Object.FindObjectsByType<TestGameObjectActivator>(FindObjectsSortMode.None)) {
            if (typeof(TestGameObjectActivator).GetField("questTests", Members)?.GetValue(activator)
                    is not QuestTest[] tests ||
                !tests.Any(t => t.Quest && quests.Contains(t.Quest.name))) continue;

            try {
                activator.DoEvaluate();
            } catch (Exception e) {
                Logger.Warn($"Could not evaluate the quest gate '{activator.name}' again:\n{e}");
            }
        }
    }

    /// <summary>
    /// Starts an FSM over that ended because the quest was not there, if that is where it still is: in a state with no
    /// way on, so nothing has happened to it since. Never one whose states spawn, give or save something.
    /// </summary>
    private void RestartRefused(List<string> quests) {
        foreach (var (fsm, (quest, noState)) in _refused.Where(p => quests.Contains(p.Value.Quest)).ToList()) {
            _refused.Remove(fsm);
            if (!fsm) continue;

            var state = fsm.Fsm.ActiveState;
            var why = !fsm.isActiveAndEnabled ? "switched_off" :
                state == null || noState != null && state.Name != noState ? "moved_on" :
                state.Transitions.Length > 0 ? "not_ended" :
                fsm.FsmStates.Any(s => s.Actions.Any(a => ActionNamed(a, UnsafeActionParts))) ? "unsafe" : null;
            TestEventLog.Log(
                why == null ? "room_quest_fsm_restarted" : "room_quest_fsm_left",
                ("scene", SceneUtil.GetCurrentSceneName()), ("quest", quest), ("object", fsm.gameObject.name),
                ("fsm", fsm.FsmName), ("state", state?.Name), ("why", why)
            );
            if (why != null) continue;

            try {
                fsm.SetState(fsm.Fsm.StartState);
            } catch (Exception e) {
                Logger.Warn($"Could not start the quest gate '{fsm.name}' over:\n{e}");
            }
        }
    }

    /// <summary>Remembers an FSM that was told "no quest", to be started over if somebody brings it.</summary>
    private void Refused(FsmStateAction action, string quest, FsmEvent? noEvent) {
        if (!IsRoomGate(action.Fsm) || action.Fsm.FsmComponent is not { } component) return;

        var noState = action.State.Transitions.FirstOrDefault(t => noEvent != null && t.FsmEvent == noEvent)?.ToState;
        _refused[component] = (quest, noState);
    }

    private static bool ActionNamed(FsmStateAction action, string[] parts) =>
        parts.Any(action.GetType().Name.Contains);

    private bool OnIsFulfilled(Fulfilled orig, ref QuestTest test) {
        var own = orig(ref test);
        if (_gate == 0 || _ownOnly || !test.Quest) return own;

        var name = test.Quest.name;
        // Every gate that the room asks, once: the list of what hangs on a quest
        if (_logged.Add("gate|" + name)) {
            TestEventLog.Log(
                "room_quest_gate", ("scene", SceneUtil.GetCurrentSceneName()), ("quest", name), ("own", own),
                ("others", _others.Contains(name))
            );
        }

        if (!test.CheckAccepted && !test.CheckCompleted || !_others.Contains(name)) return own;

        // As for somebody who has it accepted and unfinished; the rest of the test stays the own player's
        var rest = test;
        rest.CheckAccepted = false;
        rest.CheckCompleted = false;
        var room = (!test.CheckAccepted || test.IsAccepted) && (!test.CheckCompleted || !test.IsCompleted) &&
                   orig(ref rest);
        if (room != own && _logged.Add("for|" + name)) {
            TestEventLog.Log(
                "room_quest_for_others", ("scene", SceneUtil.GetCurrentSceneName()), ("quest", name),
                ("own", own), ("room", room)
            );
        }

        return room;
    }

    private void AddAction<T>(Action<T, FullQuestBase> asActive, Func<T, FsmEvent?> noEvent)
        where T : QuestFsmAction =>
        Add(typeof(T).GetMethod("DoQuestAction", Members),
            (Action<Action<T, FullQuestBase>, T, FullQuestBase>) ((orig, self, quest) => {
                var name = quest.name;
                var without = !quest.IsAccepted || quest.IsCompleted;
                if (!without || !_others.Contains(name) || !IsRoomGate(self.Fsm)) {
                    // Before the answer moves the FSM on
                    if (without) Refused(self, name, noEvent(self));
                    orig(self, quest);
                    return;
                }

                TestEventLog.Log(
                    "room_quest_for_others", ("scene", SceneUtil.GetCurrentSceneName()), ("quest", name),
                    ("object", self.Fsm.GameObject.name), ("fsm", self.Fsm.Name), ("state", self.State.Name)
                );
                asActive(self, quest);
            }));

    private static bool IsRoomGate(HutongGames.PlayMaker.Fsm fsm) {
        var owner = fsm.GameObject;
        return owner != null && owner.scene.name != "DontDestroyOnLoad" &&
               !owner.GetComponentInParent<HeroController>(true) &&
               !fsm.States.Any(s => s.Actions.Any(a => PersonalActionParts.Any(a.GetType().Name.Contains)));
    }

    private void Add(MethodBase? method, Delegate detour) {
        try {
            _hooks.Add(new Hook(method, detour));
        } catch (Exception e) {
            Logger.Warn($"Could not hook {method?.DeclaringType?.Name}.{method?.Name} for quest rooms: {e.Message}");
        }
    }
}
