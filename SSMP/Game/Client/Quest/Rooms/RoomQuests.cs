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
/// actions of room FSMs that neither talk nor start, count or end a quest. Activators are evaluated again when another
/// player's quests arrive; a loader or FSM that has already decided does so again when the room is loaded anew.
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

    private delegate bool Fulfilled(ref QuestTest test);

    private delegate bool FulfilledDetour(Fulfilled orig, ref QuestTest test);

    private readonly Func<bool> _othersInScene;
    private readonly Action<string> _send;
    private readonly List<Hook> _hooks = [];

    /// <summary>The active quests of the other players of the room, as far as they have told them.</summary>
    private readonly HashSet<string> _others = [];

    private readonly HashSet<string> _logged = [];

    /// <summary>How deep the calls are inside a room's gate.</summary>
    private int _gate;

    private object? _ownSource;
    private string _own = "";
    private string? _sent;
    private float _next;

    public RoomQuests(Func<bool> othersInScene, Action<string> send) {
        _othersInScene = othersInScene;
        _send = send;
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

        AddAction<CheckQuestState>((action, _) => action.Fsm.Event(action.TrackedEvent));
        AddAction<CheckQuestStateV2>((action, _) => action.Fsm.Event(action.IncompleteEvent));
        AddAction<GetQuestState>((action, _) => {
            action.IsAccepted.Value = true;
            action.IsCompleted.Value = false;
        });
    }

    public void DeregisterHooks() {
        foreach (var hook in _hooks) hook.Dispose();
        _hooks.Clear();
    }

    /// <summary>Another room.</summary>
    public void Clear() {
        _others.Clear();
        _logged.Clear();
        _sent = null;
        _next = Time.unscaledTime + Interval;
    }

    public void Update() {
        if (Time.unscaledTime < _next) return;

        _next = Time.unscaledTime + Interval;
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
            Reevaluate(added);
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

    private bool OnIsFulfilled(Fulfilled orig, ref QuestTest test) {
        var own = orig(ref test);
        if (_gate == 0 || !test.Quest) return own;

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

    private void AddAction<T>(Action<T, FullQuestBase> asActive) where T : QuestFsmAction =>
        Add(typeof(T).GetMethod("DoQuestAction", Members),
            (Action<Action<T, FullQuestBase>, T, FullQuestBase>) ((orig, self, quest) => {
                var name = quest.name;
                var others = _others.Contains(name) && (!quest.IsAccepted || quest.IsCompleted);
                if (!others || !IsRoomGate(self.Fsm)) {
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
