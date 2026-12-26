// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using MonoMod.RuntimeDetour;
using QuestPlaymakerActions;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client.Room;

/// <summary>
/// A player who has an extra scene of a room only because of another player (see <see cref="AdditiveSceneSync"/>) must
/// also pass the tests of that room which ask the same of them, or e.g. the room's boss control never leaves its first
/// state. The own values that the loader failed on count as the loader wanted them, in the tests of the FSMs and
/// activators of that room and of the followed scene only. Nothing is written to the player data.
/// The same goes for a quest that the loader asked for, where the room rearranges itself for it: the room of the Savage
/// Beastfly takes its own lava floors away for who has the hunt, and the followed arena brings its own.
/// Besides these, the objects of a boss listed in <see cref="BossPresence"/> answer with the save host's values.
/// </summary>
internal class FollowedTests {
    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    /// <summary>Seconds after a late load until waiting FSMs test again, when the loaded objects have started.</summary>
    private const float AgainDelay = 0.5f;

    private readonly List<Hook> _hooks = [];

    /// <summary>Per room and loader: the followed scene, and the values and quest tests that count.</summary>
    private readonly Dictionary<(string Room, string Loader),
        (string Scene, Dictionary<string, bool> Values, List<QuestTest> Quests)> _followed = new();

    /// <summary>The values of the activator that is evaluating right now.</summary>
    private Dictionary<string, bool>? _activator;

    private float _againAt = -1f;

    public void RegisterHooks() {
        Add<PlayerDataBoolTest>();
        Add<PlayerDataBoolTrueAndFalse>();
        Add<PlayerDataBoolAllTrue>();
        Add<PlayerDataBoolMultiTest>();
        Add<PlayerDataVariableTest>();
        Add<GetPlayerDataBool>();
        // Declared once, on their base class
        AddHook(typeof(QuestFsmAction).GetMethod("OnEnter", Members),
            new Action<Action<QuestFsmAction>, QuestFsmAction>((orig, self) => {
                if (!AnswerQuest(self)) orig(self);
            }));

        AddHook(typeof(TestGameObjectActivator).GetMethod("Evaluate", Members),
            new Action<Action<TestGameObjectActivator>, TestGameObjectActivator>(OnActivator));
        AddHook(typeof(PlayerDataTest).GetProperty("IsFulfilled", Members)?.GetGetMethod(),
            new Func<Func<PlayerDataTest, bool>, PlayerDataTest, bool>(OnPlayerDataTest));

        AddHook(typeof(DeactivateIfPlayerdataTrue).GetMethod("ForceEvaluate", Members),
            new Action<Action<DeactivateIfPlayerdataTrue>, DeactivateIfPlayerdataTrue>(OnDeactivateIfTrue));
        AddHook(typeof(DeactivateIfPlayerdataFalse).GetMethod("ForceEvaluate", Members),
            new Action<Action<DeactivateIfPlayerdataFalse>, DeactivateIfPlayerdataFalse>(OnDeactivateIfFalse));
        AddHook(typeof(DeactivatePlayerDataTest).GetMethod("OnEnable", Members),
            new Action<Action<DeactivatePlayerDataTest>, DeactivatePlayerDataTest>(OnDeactivateTest));
    }

    private void Add<T>() where T : FsmStateAction =>
        AddHook(typeof(T).GetMethod("OnEnter", Members), new Action<Action<T>, T>((orig, self) => {
            if (!Answer(self)) orig(self);
        }));

    private void AddHook(MethodBase? method, Delegate detour) {
        try {
            _hooks.Add(new Hook(method, detour));
        } catch (Exception e) {
            Logger.Warn($"Could not hook {method?.DeclaringType?.Name}.{method?.Name}: {e.Message}");
        }
    }

    public void DeregisterHooks() {
        foreach (var hook in _hooks) hook.Dispose();
        _hooks.Clear();
        _followed.Clear();
        _againAt = -1f;
    }

    private void OnDeactivateIfTrue(Action<DeactivateIfPlayerdataTrue> orig, DeactivateIfPlayerdataTrue self) =>
        SwitchOff(orig, self, self.boolName, self.objectToDeactivate, true);

    private void OnDeactivateIfFalse(Action<DeactivateIfPlayerdataFalse> orig, DeactivateIfPlayerdataFalse self) =>
        SwitchOff(orig, self, self.boolName, self.objectToDeactivate, false);

    /// <summary>The component switches its object off on the given value: the save host's, where it counts.</summary>
    private static void SwitchOff<T>(Action<T> orig, T self, string field, GameObject? target, bool offOn)
        where T : Component {
        if (BossPresence.ValuesFor(self.gameObject) is not { } host || !host.TryGetValue(field, out var value)) {
            orig(self);
            return;
        }

        BossPresence.Report(self.gameObject, field, value);
        if (value == offOn) (target ? target! : self.gameObject).SetActive(false);
    }

    private void OnDeactivateTest(Action<DeactivatePlayerDataTest> orig, DeactivatePlayerDataTest self) =>
        WithHostValues(self.gameObject, () => orig(self));

    /// <summary>
    /// Run a test of the game with the save host's values for the given object, if it belongs to a boss.
    /// </summary>
    public void WithHostValues(GameObject owner, Action test) {
        var before = _activator;
        if (BossPresence.ValuesFor(owner) is { } host) {
            _activator = host;
            _presenceOwner = owner;
        }

        try {
            test();
        } finally {
            _activator = before;
            _presenceOwner = null;
        }
    }

    /// <summary>The object that <see cref="WithHostValues"/> currently answers for.</summary>
    private GameObject? _presenceOwner;

    public void Follow(
        string room, string loader, string scene, Dictionary<string, bool> values, List<QuestTest> quests
    ) {
        if (values.Count > 0 || quests.Count > 0) _followed[(room, loader)] = (scene, values, quests);
        else _followed.Remove((room, loader));
    }

    public void Unfollow(string room, string loader) => _followed.Remove((room, loader));

    public void OnRoomChanged(string room) {
        foreach (var key in _followed.Keys.Where(k => k.Room != room).ToList()) _followed.Remove(key);
        _againAt = -1f;
    }

    /// <summary>The extra scene came in after the room: what waits on a test that now passes must ask again.</summary>
    public void OnLateLoad() => _againAt = Time.unscaledTime + AgainDelay;

    public void Update() {
        if (_againAt < 0f || Time.unscaledTime < _againAt) return;

        _againAt = -1f;
        foreach (var fsm in Object.FindObjectsByType<PlayMakerFSM>(FindObjectsSortMode.None)) {
            var values = ValuesFor(fsm.gameObject);
            if (values == null) continue;

            var state = fsm.FsmStates.FirstOrDefault(s => s.Name == fsm.ActiveStateName);
            if (state == null || !state.Actions.Any(a =>
                    a.Enabled && Evaluate(a, values, false, out var sent) && sent != null &&
                    state.Transitions.Any(t => t.EventName == sent.Name))) continue;

            TestEventLog.Log("followed_test_again", ("object", fsm.name), ("state", state.Name));
            // The whole state again: it may also have looked for objects of the scene that was not there
            fsm.SetState(state.Name);
        }

        foreach (var activator in Object.FindObjectsByType<TestGameObjectActivator>(FindObjectsSortMode.None)) {
            var values = ValuesFor(activator.gameObject);
            if (values != null && Mentions(ActivatorTest(activator), values) || AsksFollowedQuest(activator)) {
                activator.DoEvaluate();
            }
        }
    }

    /// <summary>The values that count for the given object, or null.</summary>
    private Dictionary<string, bool>? ValuesFor(GameObject? owner) {
        if (!owner) return null;

        var values = BossPresence.ValuesFor(owner!);
        if (_followed.Count == 0) return values;

        var scene = owner!.scene.name;
        foreach (var pair in _followed) {
            if (pair.Key.Room != scene && pair.Value.Scene != scene) continue;

            values ??= new Dictionary<string, bool>();
            foreach (var value in pair.Value.Values) values[value.Key] = value.Value;
        }

        return values;
    }

    /// <summary>The quest tests that count for the given object.</summary>
    private IEnumerable<QuestTest> QuestsFor(GameObject? owner) {
        if (!owner) return [];

        var scene = owner!.scene.name;
        return _followed.Where(p => p.Key.Room == scene || p.Value.Scene == scene).SelectMany(p => p.Value.Quests);
    }

    /// <summary>
    /// A quest question in a state that also switches objects: answered as for who has the quest and is not done with
    /// it, as the player the arena was loaded for. Other quest questions (rewards, turning in) stay the player's own.
    /// </summary>
    private bool AnswerQuest(QuestFsmAction action) {
        if (_followed.Count == 0 || action.Quest?.Value is not FullQuestBase quest ||
            QuestsFor(action.Owner).All(t => t.Quest != quest) || quest.IsAccepted || quest.IsCompleted ||
            action.State?.Actions.Any(a => a is ActivateGameObject) != true) return false;

        FsmEvent? sent;
        switch (action) {
            case CheckQuestStateV2 state:
                sent = state.IncompleteEvent;
                break;
            case CheckQuestState state:
                sent = state.TrackedEvent;
                break;
            case CanEndQuest end:
                sent = end.CannotEndEvent;
                if (end.StoreValue != null) end.StoreValue.Value = false;
                break;
            default:
                return false;
        }

        TestEventLog.Log(
            "followed_quest_test", ("object", action.Owner.name), ("state", action.State.Name),
            ("test", action.GetType().Name), ("quest", quest.name), ("event", sent?.Name ?? "")
        );
        if (sent != null) action.Fsm.Event(sent);
        action.Finish();
        return true;
    }

    private static QuestTest[] QuestTestsOf(TestGameObjectActivator activator) =>
        typeof(TestGameObjectActivator).GetField("questTests", Members)?.GetValue(activator) as QuestTest[] ?? [];

    private static GameObject? TargetOf(TestGameObjectActivator activator, string field) =>
        typeof(TestGameObjectActivator).GetField(field, Members)?.GetValue(activator) as GameObject;

    /// <summary>
    /// Whether the activator switches ground on one of the followed quest tests. Only ground: what else such a test
    /// puts into the room (pickups, trails of the quest) is not for who only came along.
    /// </summary>
    private bool AsksFollowedQuest(TestGameObjectActivator activator) {
        if (_followed.Count == 0) return false;

        var wanted = QuestsFor(activator.gameObject).ToList();
        return wanted.Count > 0 && QuestTestsOf(activator).Any(t => wanted.Contains(t)) &&
               new[] { "activateGameObject", "deactivateGameObject" }.Any(field =>
                   TargetOf(activator, field) is { } target && target &&
                   target.GetComponentsInChildren<Collider2D>(true)
                         .Any(c => !c.isTrigger && c.gameObject.layer == (int) GlobalEnums.PhysLayers.TERRAIN));
    }

    /// <summary>Switch as the activator would for who passes the followed quest tests.</summary>
    private void EvaluateFollowed(TestGameObjectActivator activator) {
        var wanted = QuestsFor(activator.gameObject).ToList();
        var fulfilled = ActivatorTest(activator)?.IsFulfilled == true &&
                        QuestTestsOf(activator).All(t => wanted.Contains(t) || t.IsFulfilled);
        if (!fulfilled) return;

        TestEventLog.Log("followed_quest_activator", ("object", activator.name));
        var on = TargetOf(activator, "activateGameObject");
        if (on) on!.SetActive(true);
        var off = TargetOf(activator, "deactivateGameObject");
        if (off) off!.SetActive(false);
    }

    /// <summary>Do what the action does, with the values that count. False if none of them is asked.</summary>
    private bool Answer(FsmStateAction action) {
        var values = ValuesFor(action.Owner);
        if (values == null || !Evaluate(action, values, true, out var sent)) return false;

        if (BossPresence.ValuesFor(action.Owner) is { } host) {
            foreach (var pair in host) BossPresence.Report(action.Owner, pair.Key, pair.Value);
        }

        TestEventLog.Log(
            "followed_test", ("object", action.Owner.name), ("state", action.State?.Name ?? ""),
            ("test", action.GetType().Name), ("event", sent?.Name ?? "")
        );
        if (sent != null) action.Fsm.Event(sent);
        // As in the game, where this one does not finish
        if (action is not PlayerDataBoolAllTrue) action.Finish();
        return true;
    }

    /// <summary>The outcome of a test action. False if it asks for none of the given values.</summary>
    /// <param name="action">The action.</param>
    /// <param name="values">The values that count.</param>
    /// <param name="store">Whether to write the results into the FSM's variables.</param>
    /// <param name="sent">The event the action sends.</param>
    private static bool Evaluate(
        FsmStateAction action, Dictionary<string, bool> values, bool store, out FsmEvent? sent
    ) {
        sent = null;
        var gameManager = global::GameManager.instance;
        if (!gameManager) return false;

        bool Value(string name) => values.TryGetValue(name, out var value) ? value : gameManager.GetPlayerDataBool(name);
        bool Asks(FsmString? name) => name != null && values.ContainsKey(name.Value ?? "");

        switch (action) {
            case PlayerDataBoolTest test when Asks(test.boolName):
                sent = Value(test.boolName.Value) ? test.isTrue : test.isFalse;
                return true;
            case PlayerDataBoolTrueAndFalse test when Asks(test.trueBool) || Asks(test.falseBool):
                sent = Value(test.trueBool.Value) && !Value(test.falseBool.Value) ? test.isTrue : test.isFalse;
                return true;
            case PlayerDataBoolAllTrue test when test.stringVariables.Any(Asks):
                var all = test.stringVariables.All(v => Value(v.Value));
                sent = all ? test.trueEvent : test.falseEvent;
                if (store) test.storeResult.Value = all;
                return true;
            case PlayerDataBoolMultiTest test when test.boolTests.Any(t => Asks(t.boolName)):
                var passed = true;
                foreach (var part in test.boolTests) {
                    var name = part.boolName.Value;
                    var named = !string.IsNullOrEmpty(name);
                    if (!named && part.inputBool.IsNone) {
                        passed = false;
                        continue;
                    }

                    var value = named ? Value(name) : part.inputBool.Value;
                    if (named && store) part.storeValue.Value = value;
                    if (part.expectedValue.Value != value) passed = false;
                }

                if (store) test.storeValue.Value = passed;
                sent = passed ? test.passedEvent : test.failedEvent;
                return true;
            case PlayerDataVariableTest test when Asks(test.VariableName) &&
                                                  test.ExpectedValue.GetValue() is bool expected:
                sent = Value(test.VariableName.Value) == expected ? test.IsExpectedEvent : test.IsNotExpectedEvent;
                return true;
            case GetPlayerDataBool get when Asks(get.boolName):
                if (store) get.storeValue.Value = Value(get.boolName.Value);
                return true;
            default:
                return false;
        }
    }

    private static PlayerDataTest? ActivatorTest(TestGameObjectActivator activator) =>
        typeof(TestGameObjectActivator).GetField("playerDataTest", Members)?.GetValue(activator) as PlayerDataTest;

    private static bool Mentions(PlayerDataTest? test, Dictionary<string, bool> values) =>
        test?.TestGroups?.Any(g => g.Tests.Any(t => values.ContainsKey(t.FieldName))) == true;

    private void OnActivator(Action<TestGameObjectActivator> orig, TestGameObjectActivator self) {
        var before = _activator;
        _activator = ValuesFor(self.gameObject);
        _presenceOwner = BossPresence.ValuesFor(self.gameObject) == null ? null : self.gameObject;
        try {
            orig(self);
            if (AsksFollowedQuest(self)) EvaluateFollowed(self);
        } finally {
            _activator = before;
            _presenceOwner = null;
        }
    }

    private bool OnPlayerDataTest(Func<PlayerDataTest, bool> orig, PlayerDataTest self) {
        var values = _activator;
        if (values == null || !Mentions(self, values)) return orig(self);

        if (_presenceOwner) {
            foreach (var test in self.TestGroups.SelectMany(g => g.Tests)) {
                if (values.TryGetValue(test.FieldName, out var host)) {
                    BossPresence.Report(_presenceOwner!, test.FieldName, host);
                }
            }
        }

        return self.TestGroups.Any(group => group.Tests.All(test =>
            test.Type == PlayerDataTest.TestType.Bool && values.TryGetValue(test.FieldName, out var value)
                ? value == test.BoolValue
                : test.IsFulfilled(PlayerData.instance)));
    }
}
