// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using MonoMod.RuntimeDetour;
using SSMP.Game.Client.Entity;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client.Room;

/// <summary>
/// Layouts that a room picks by chance when it loads (which pads a trap sits on): every game picks its own. The pick
/// of the scene host is shown to everybody else. Each kind of chooser is hooked where it rolls, what it chose is which
/// of its options are on. Choosers whose options are only decoration, and those of enemies (the entity
/// synchronisation has them), are left alone.
/// </summary>
internal class SharedChoices {
    public const string PulseType = "roll";

    /// <summary>A layout does not change while the local player is this close to anything that would.</summary>
    private const float Distance = 7f;

    /// <summary>A room with many choosers says them in a few messages, not in one each.</summary>
    private const int PerMessage = 20;

    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private readonly Func<bool> _isSceneHost;
    private readonly Func<bool> _isGuest;
    private readonly Func<bool> _othersInScene;
    private readonly Action<string> _send;

    /// <summary>Makes a roll with the number that every game derives for it (see SceneSeeds).</summary>
    private readonly Action<Component, string, System.Action> _common;

    private readonly List<Hook> _hooks = [];
    private readonly Dictionary<string, Roll> _rolls = new();

    /// <summary>What the scene host said, also for a chooser that did not roll here yet.</summary>
    private readonly Dictionary<string, ulong> _hostPicks = new();

    private class Roll {
        public Component Chooser = null!;
        public GameObject[] Options = [];
        public ulong Mask;
        public bool Sent;

        /// <summary>The variable in which an FSM keeps its pick.</summary>
        public FsmGameObject? Variable;

        /// <summary>Whether the chosen options leave their parent, as the game's chooser has them do.</summary>
        public bool Deparents;

        /// <summary>A yes or no instead of options (whether a lily pad is an enemy): the variables that hold it.</summary>
        public List<FsmBool>? Flags;

        /// <summary>The frame of the pick: several picks in one frame make one layout.</summary>
        public int Frame;
    }

    public SharedChoices(
        Func<bool> isSceneHost, Func<bool> isGuest, Func<bool> othersInScene, Action<string> send,
        Action<Component, string, System.Action> common
    ) {
        _common = common;
        _isSceneHost = isSceneHost;
        _isGuest = isGuest;
        _othersInScene = othersInScene;
        _send = send;
    }

    #region Where a room rolls

    public void RegisterHooks() {
        Add(typeof(ActivateRandomChild), "DoActivateRandomChildren",
            (Action<Action<ActivateRandomChild>, ActivateRandomChild>) ((orig, self) => {
                Lay(self, () => orig(self));
                Guard(() => Note(
                    self,
                    Get(self, "getChildren") is true ? Children(self.transform) : ToObjects(Get(self, "children"))
                ));
            }));

        Add(typeof(RandomiseEnabledChild), "OnEnable",
            (Action<Action<RandomiseEnabledChild>, RandomiseEnabledChild>) ((orig, self) => {
                Lay(self, () => orig(self));
                Guard(() => Note(self, ToObjects(Get(self, "targets"))));
            }));

        Add(typeof(EnableRandomGameObjectOnEnable), "OnEnable",
            (Action<Action<EnableRandomGameObjectOnEnable>, EnableRandomGameObjectOnEnable>) ((orig, self) => {
                Lay(self, () => orig(self));
                Guard(() => {
                    if (Get(self, "gameObjects") is not Array entries) return;

                    Note(self, entries.Cast<object>().Select(e => Get(e, "Child") as GameObject).ToArray()!);
                });
            }));

        Add(typeof(ActivateRandomChildren), "OnEnable",
            (Action<Action<ActivateRandomChildren>, ActivateRandomChildren>) ((orig, self) => {
                // The chosen ones may leave the parent, so the options are taken before
                var options = Children(self.transform);
                orig(self);
                Guard(() => Note(self, options, deparents: Get(self, "deparentAfterActivated") is true));
            }));

        Add(typeof(DeactivateRandomly), "Start",
            (Action<Action<DeactivateRandomly>, DeactivateRandomly>) ((orig, self) => {
                Lay(self, () => orig(self));
                Guard(() => Note(self, [self.gameObject]));
            }));

        Add(typeof(GetRandomChild), nameof(GetRandomChild.OnEnter),
            (Action<Action<GetRandomChild>, GetRandomChild>) ((orig, self) => {
                Lay(self, self.storeResult?.Name, () => orig(self));
                Guard(() => {
                    var parent = self.Fsm.GetOwnerDefaultTarget(self.gameObject);
                    if (parent) NoteFsm(self, Children(parent.transform), self.storeResult);
                });
            }));

        Add(typeof(GetRandomChildSceneSeed), nameof(GetRandomChildSceneSeed.OnEnter),
            (Action<Action<GetRandomChildSceneSeed>, GetRandomChildSceneSeed>) ((orig, self) => {
                orig(self);
                Guard(() => {
                    var parent = self.Fsm.GetOwnerDefaultTarget(self.Parent);
                    if (parent) NoteFsm(self, Children(parent.transform), self.StoreResult);
                });
            }));

        Add(typeof(RandomBool), nameof(RandomBool.OnEnter),
            (Action<Action<RandomBool>, RandomBool>) ((orig, self) => {
                Lay(self, self.storeResult?.Name, () => orig(self));
                Guard(() => NoteFlag(self));
            }));

        Add(typeof(SelectRandomGameObject), nameof(SelectRandomGameObject.OnEnter),
            (Action<Action<SelectRandomGameObject>, SelectRandomGameObject>) ((orig, self) => {
                Lay(self, self.storeGameObject?.Name, () => orig(self));
                Guard(() => NoteFsm(
                    self, self.gameObjects.Select(o => o.Value).ToArray(), self.storeGameObject
                ));
            }));
    }

    public void DeregisterHooks() {
        foreach (var hook in _hooks) hook.Dispose();
        _hooks.Clear();
        _rolls.Clear();
        _hostPicks.Clear();
    }

    private void Add(Type type, string name, Delegate detour) {
        try {
            _hooks.Add(new Hook(type.GetMethod(name, Members), detour));
        } catch (Exception e) {
            Logger.Warn($"Could not hook {type.Name}.{name}: {e.Message}");
        }
    }

    /// <summary>
    /// Rolls what lays out the room with the common number, so that two who enter at once have the same without a
    /// word between them. Everything else rolls as the game does.
    /// </summary>
    private void Lay(Component chooser, System.Action roll) {
        if (IsOfTheRoom(chooser)) _common(chooser, chooser.GetType().Name, roll);
        else roll();
    }

    private void Lay(FsmStateAction action, string? variable, System.Action roll) {
        var fsm = action.Fsm.FsmComponent;
        var lays = false;
        Guard(() => {
            if (!fsm || variable == null || !IsOfTheRoom(fsm)) return;

            var start = StartStates(fsm);
            lays = start.Contains(action.State) && !IsRolledAgain(fsm, start, variable);
        });

        if (lays) _common(fsm, fsm.FsmName + "/" + action.State.Name + "/" + variable, roll);
        else roll();
    }

    /// <summary>The room must load whatever happens here.</summary>
    private static void Guard(System.Action note) {
        try {
            note();
        } catch (Exception e) {
            Logger.Warn($"Could not note a random choice of the room:\n{e}");
        }
    }

    /// <summary>
    /// A roll of an FSM counts if the FSM makes it on its way from the start and then switches the pick on: not what
    /// an FSM rolls again and again while the room runs.
    /// </summary>
    private void NoteFsm(FsmStateAction action, GameObject[] options, FsmGameObject variable) {
        var fsm = action.Fsm.FsmComponent;
        if (!fsm || variable == null || !variable.Value) return;

        var start = StartStates(fsm);
        // One that rolls into the same variable again later (which picture a falling boulder has) lays out nothing
        if (!start.Contains(action.State) || IsRolledAgain(fsm, start, variable.Name)) return;

        var activates = fsm.FsmStates.SelectMany(s => s.Actions).OfType<ActivateGameObject>().Any(a =>
            a.gameObject?.GameObject != null && a.gameObject.GameObject.Name == variable.Name
        );
        if (activates) Note(fsm, options, action.State.Name, variable);
    }

    private static bool IsRolledAgain(PlayMakerFSM fsm, List<FsmState> start, string variable) =>
        fsm.FsmStates.Where(s => !start.Contains(s)).SelectMany(s => s.Actions).Any(a => variable == a switch {
            GetRandomChild roll => roll.storeResult?.Name,
            GetRandomChildSceneSeed roll => roll.StoreResult?.Name,
            SelectRandomGameObject roll => roll.storeGameObject?.Name,
            RandomBool roll => roll.storeResult?.Name,
            _ => null
        });

    /// <summary>
    /// A yes or no that an FSM rolls when it starts, also handed to other FSMs in the same state (a lily pad that is
    /// an enemy or not).
    /// </summary>
    private void NoteFlag(RandomBool action) {
        var fsm = action.Fsm.FsmComponent;
        var variable = action.storeResult;
        if (!fsm || variable == null) return;

        var start = StartStates(fsm);
        if (!start.Contains(action.State) || IsRolledAgain(fsm, start, variable.Name)) return;

        var flags = new List<FsmBool> { variable };
        foreach (var set in action.State.Actions.OfType<SetFsmBool>()) {
            if (set.setValue?.Name != variable.Name) continue;

            var target = action.Fsm.GetOwnerDefaultTarget(set.gameObject);
            if (!target) continue;

            flags.AddRange(
                target.GetComponents<PlayMakerFSM>().Where(f => f.FsmName == set.fsmName.Value)
                      .Select(f => f.FsmVariables.FindFsmBool(set.variableName.Value)).Where(v => v != null)
            );
        }

        if (!IsOfTheRoom(fsm)) return;

        var key = KeyOf(fsm, action.State.Name + "/" + variable.Name);
        var mask = variable.Value ? 1UL : 0UL;
        var matters = Matters(fsm.gameObject);
        TestEventLog.Log("room_roll", ("key", key), ("options", 2), ("mask", mask), ("shared", matters));
        if (matters) _rolls[key] = new Roll { Chooser = fsm, Mask = mask, Flags = flags };
    }

    private static bool IsOfTheRoom(Component chooser) =>
        chooser && chooser.gameObject.scene.name != "DontDestroyOnLoad" &&
        !chooser.GetComponentInParent<HeroController>(true) && !chooser.GetComponentInParent<HealthManager>(true) &&
        RegisterRelay.IsSyncedEntity?.Invoke(chooser.gameObject) != true;

    private static string KeyOf(Component chooser, string state) => string.Join(
        "/", chooser.gameObject.scene.name, RoomSync.PathOf(chooser.transform), chooser.GetType().Name, state
    );

    /// <summary>The states an FSM goes through by itself when it starts.</summary>
    private static List<FsmState> StartStates(PlayMakerFSM fsm) {
        var states = new List<FsmState>();
        var state = fsm.Fsm.GetState(fsm.Fsm.StartState);
        while (state != null && !states.Contains(state)) {
            states.Add(state);
            var next = state.Transitions.FirstOrDefault(t => t.EventName == "FINISHED")?.ToState;
            state = next == null ? null : fsm.Fsm.GetState(next);
        }

        return states;
    }

    private void Note(
        Component chooser, GameObject[] options, string state = "", FsmGameObject? variable = null,
        bool deparents = false
    ) {
        options = options.Where(o => o).ToArray();
        if (options.Length == 0 || !IsOfTheRoom(chooser)) return;

        var key = KeyOf(chooser, state);
        // An FSM that picks several one after the other (a crowd of two to four) adds to what it picked before
        if (variable != null && _rolls.TryGetValue(key, out var earlier) && earlier.Chooser == chooser &&
            earlier.Frame == Time.frameCount) {
            earlier.Mask |= MaskOf(earlier.Options, variable.Value);
            earlier.Sent = false;
            return;
        }

        if (options.Length > 64) return;

        var matters = options.Any(Matters);
        var mask = variable != null ? MaskOf(options, variable.Value) : MaskOf(options);
        TestEventLog.Log(
            "room_roll", ("key", key), ("options", options.Length), ("mask", mask), ("shared", matters),
            ("first", options[0].name)
        );
        if (!matters) return;

        var roll = new Roll {
            Chooser = chooser, Options = options, Mask = mask, Variable = variable, Deparents = deparents,
            Frame = Time.frameCount
        };
        // A scene host's word that is here already is followed at the next update
        _rolls[key] = roll;
    }

    /// <summary>Whether an option is something to fight, stand on, be hurt by, take or talk to.</summary>
    private static bool Matters(GameObject option) =>
        option.GetComponentInChildren<HealthManager>(true) || option.GetComponentInChildren<DamageHero>(true) ||
        option.GetComponentInChildren<Collider2D>(true) ||
        option.GetComponentInChildren<CollectableItemPickup>(true);

    private static ulong MaskOf(GameObject[] options) {
        ulong mask = 0;
        for (var i = 0; i < options.Length; i++) {
            if (options[i].activeSelf) mask |= 1UL << i;
        }

        return mask;
    }

    private static ulong MaskOf(GameObject[] options, GameObject picked) {
        var index = Array.IndexOf(options, picked);
        return index < 0 ? 0 : 1UL << index;
    }

    private static GameObject[] Children(Transform parent) =>
        parent.Cast<Transform>().Select(t => t.gameObject).ToArray();

    private static GameObject[] ToObjects(object? list) =>
        list is System.Collections.IEnumerable entries
            ? entries.Cast<object>().Select(e => e is Transform t ? t ? t.gameObject : null! : (e as GameObject)!)
                     .ToArray()
            : [];

    private static object? Get(object target, string field) => RoomLiveState.Get(target, field);

    #endregion

    public void Clear() {
        // The rolls of a room that is being entered are made before this is called: only what is gone is forgotten
        foreach (var key in _rolls.Where(r => !r.Value.Chooser).Select(r => r.Key).ToArray()) _rolls.Remove(key);
        _hostPicks.Clear();
    }

    /// <summary>Somebody asked how the room is.</summary>
    public void Resend() {
        foreach (var roll in _rolls.Values) roll.Sent = false;
    }

    public void Update() {
        if (_rolls.Count == 0) return;

        if (_isSceneHost()) {
            if (!_othersInScene()) return;

            var message = new StringBuilder(PulseType);
            var count = 0;
            foreach (var (key, roll) in _rolls) {
                if (roll.Sent || !roll.Chooser) continue;

                roll.Sent = true;
                message.Append('|').Append(key).Append('|').Append(roll.Mask.ToString(CultureInfo.InvariantCulture));
                TestEventLog.Log("room_roll_sent", ("key", key), ("mask", roll.Mask));
                if (++count == PerMessage) break;
            }

            if (count > 0) _send(message.ToString());
            return;
        }

        if (!_isGuest()) return;

        // What waited until the local player went away
        // (a copy of the list: what gets switched on may roll too)
        foreach (var (key, roll) in _rolls.ToArray()) {
            if (roll.Chooser && _hostPicks.TryGetValue(key, out var pick) && pick != roll.Mask) Show(key, roll, pick);
        }
    }

    /// <summary>"roll|key|mask|key|mask..." from the scene host.</summary>
    public void OnPulse(string[] parts) {
        if (!_isGuest()) return;

        for (var i = 1; i + 1 < parts.Length; i += 2) {
            if (!ulong.TryParse(parts[i + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var mask)) {
                continue;
            }

            _hostPicks[parts[i]] = mask;
            if (_rolls.TryGetValue(parts[i], out var roll) && roll.Chooser && roll.Mask != mask) {
                Show(parts[i], roll, mask);
            }
        }
    }

    /// <summary>Change to the scene host's pick, unless the local player is next to something that would change.</summary>
    private void Show(string key, Roll roll, ulong pick) {
        if (roll.Flags != null) {
            if (IsHeroNear(roll.Chooser.gameObject)) return;

            foreach (var flag in roll.Flags) flag.Value = pick != 0;
            roll.Mask = pick;
            TestEventLog.Log("room_roll_applied", ("key", key), ("mask", pick));
            return;
        }

        var changes = roll.Mask ^ pick;
        for (var i = 0; i < roll.Options.Length; i++) {
            if ((changes >> i & 1) != 0 && roll.Options[i] && IsHeroNear(roll.Options[i])) return;
        }

        for (var i = 0; i < roll.Options.Length; i++) {
            var option = roll.Options[i];
            if ((changes >> i & 1) == 0 || !option) continue;

            var on = (pick >> i & 1) != 0;
            // An FSM that has not switched its pick on yet does so itself, with the variable set below
            if (!on) option.SetActive(false);
            else {
                if (roll.Variable != null) roll.Variable.Value = option;
                option.SetActive(true);
                if (roll.Deparents) option.transform.parent = null;
            }
        }

        roll.Mask = pick;
        TestEventLog.Log("room_roll_applied", ("key", key), ("mask", pick));
    }

    private static bool IsHeroNear(GameObject option) {
        var hero = HeroController.instance;
        return hero && option.GetComponentsInChildren<Transform>(true).Any(t =>
            Vector2.Distance(hero.transform.position, t.position) < Distance
        );
    }

    /// <summary>
    /// For testing: the FSMs of the room that roll something else by chance when they start, which is not shared.
    /// Only on demand: it looks at every FSM of the room.
    /// </summary>
    public static void LogUnshared() {
        foreach (var fsm in Object.FindObjectsByType<PlayMakerFSM>(
                     FindObjectsInactive.Include, FindObjectsSortMode.None
                 )) {
            if (fsm.gameObject.scene.name == "DontDestroyOnLoad" || fsm.GetComponentInParent<HealthManager>(true) ||
                fsm.GetComponentInParent<HeroController>(true)) continue;

            var rolls = StartStates(fsm).SelectMany(s => s.Actions).Select(a => a.GetType().Name).Where(n =>
                n.StartsWith("SendRandomEvent", StringComparison.Ordinal) ||
                n is "RandomInt" or "RandomEvent" or "RandomlyFlipInt" or "GetRandomFromChildList"
                    or "SelectRandomGameObjectFair" or "SelectRandomGameObjectV2" or "ArrayGetRandom"
            ).Distinct().ToArray();
            if (rolls.Length == 0) continue;

            TestEventLog.Log(
                "room_roll_unshared", ("scene", fsm.gameObject.scene.name), ("path", RoomSync.PathOf(fsm.transform)),
                ("fsm", fsm.FsmName), ("actions", string.Join(",", rolls))
            );
        }
    }
}
