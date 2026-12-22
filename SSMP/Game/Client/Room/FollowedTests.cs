using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using MonoMod.RuntimeDetour;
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
/// </summary>
internal class FollowedTests {
    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    /// <summary>Seconds after a late load until waiting FSMs test again, when the loaded objects have started.</summary>
    private const float AgainDelay = 0.5f;

    private readonly List<Hook> _hooks = [];

    /// <summary>Per room and loader: the followed scene and the values that count.</summary>
    private readonly Dictionary<(string Room, string Loader), (string Scene, Dictionary<string, bool> Values)> _followed =
        new();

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

        AddHook(typeof(TestGameObjectActivator).GetMethod("Evaluate", Members),
            new Action<Action<TestGameObjectActivator>, TestGameObjectActivator>(OnActivator));
        AddHook(typeof(PlayerDataTest).GetProperty("IsFulfilled", Members)?.GetGetMethod(),
            new Func<Func<PlayerDataTest, bool>, PlayerDataTest, bool>(OnPlayerDataTest));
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

    public void Follow(string room, string loader, string scene, Dictionary<string, bool> values) {
        if (values.Count > 0) _followed[(room, loader)] = (scene, values);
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
            if (values != null && Mentions(ActivatorTest(activator), values)) activator.DoEvaluate();
        }
    }

    /// <summary>The values that count for the given object, or null.</summary>
    private Dictionary<string, bool>? ValuesFor(GameObject? owner) {
        if (_followed.Count == 0 || !owner) return null;

        var scene = owner!.scene.name;
        Dictionary<string, bool>? values = null;
        foreach (var pair in _followed) {
            if (pair.Key.Room != scene && pair.Value.Scene != scene) continue;

            values ??= new Dictionary<string, bool>();
            foreach (var value in pair.Value.Values) values[value.Key] = value.Value;
        }

        return values;
    }

    /// <summary>Do what the action does, with the values that count. False if none of them is asked.</summary>
    private bool Answer(FsmStateAction action) {
        if (_followed.Count == 0) return false;

        var values = ValuesFor(action.Owner);
        if (values == null || !Evaluate(action, values, true, out var sent)) return false;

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
        _activator = ValuesFor(self.gameObject);
        try {
            orig(self);
        } finally {
            _activator = null;
        }
    }

    private bool OnPlayerDataTest(Func<PlayerDataTest, bool> orig, PlayerDataTest self) {
        var values = _activator;
        if (values == null || !Mentions(self, values)) return orig(self);

        return self.TestGroups.Any(group => group.Tests.All(test =>
            test.Type == PlayerDataTest.TestType.Bool && values.TryGetValue(test.FieldName, out var value)
                ? value == test.BoolValue
                : test.IsFulfilled(PlayerData.instance)));
    }
}
