// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using MonoMod.RuntimeDetour;
using SSMP.Game.Client.Arena;
using SSMP.Game.Client.BossDeath;
using SSMP.Game.Client.Entity;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;
using PmFsm = HutongGames.PlayMaker.Fsm;

namespace SSMP.Game.Client.Room;

/// <summary>
/// A room FSM that wakes a boss when the local player walks in tells the boss directly. For a player who is not the
/// scene host that only reaches their own copy, which does nothing, so the event is given to the scene host, whose
/// boss takes it while it still waits. The host's room FSM is not moved. Once that boss is dead, the room FSM of a
/// player who never walked in does not start the fight any more.
/// </summary>
internal partial class BossWakeSync {
    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    /// <summary>How long the scene host waits for its boss to be ready.</summary>
    private const float ApplySeconds = 5f;

    /// <summary>Marks what is asked for as a bool to set instead of an event to send.</summary>
    private const string BoolMark = "=";

    /// <summary>Asks for a boss that can be hurt.</summary>
    private const string Vulnerable = "!vulnerable";

    /// <summary>Only bools that say a fight begins: a room also tells its boss things about its own hero.</summary>
    private static bool SaysStart(string name) =>
        StartWords.Concat(["ENTER", "ARRIVE"]).Any(word => name.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0);

    /// <summary>The same event of one action is not asked for again within this time.</summary>
    private const float RepeatSeconds = 2f;

    /// <summary>The game's own end of the room has this long before it is played for one who never walked in.</summary>
    private const float CleanupSeconds = 6f;

    private const float Interval = 0.2f;

    private static readonly string[] StartWords = ["START", "WAKE", "BEGIN", "APPEAR"];

    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    private readonly EntityManager _entityManager;
    private readonly Func<bool> _connected;
    private readonly Func<bool> _othersInScene;
    private readonly Action<string> _send;
    private readonly List<Hook> _hooks = [];

    private record struct Pending(ushort Id, string Fsm, string Event, float Due, float Until);

    /// <summary>Events to ask the scene host for, once their delay is over.</summary>
    private readonly List<Pending> _toSend = [];
    private readonly Dictionary<string, float> _asked = new();

    /// <summary>Scene host: requests that wait for the boss, and what was applied.</summary>
    private readonly List<Pending> _toApply = [];
    private readonly Dictionary<(ushort, string), float> _applied = new();

    /// <summary>Last seen and highest HP of each boss: one that lost some is in a fight.</summary>
    private readonly Dictionary<ushort, (int InitHp, int Hp, int Most)> _health = new();
    private readonly HashSet<ushort> _harmed = [];
    private readonly HashSet<ushort> _dead = [];

    /// <summary>Room FSMs that have told a boss something here: the player walked in.</summary>
    private readonly HashSet<PmFsm> _told = [];

    /// <summary>Room FSMs of a dead boss, with the states that would still start its fight.</summary>
    private readonly Dictionary<PmFsm, HashSet<string>> _stopped = new();

    private readonly List<(float Due, string Event)> _cleanup = [];

    /// <summary>Doors that the end of a room opens by telling them, not by a register event.</summary>
    private readonly List<(float Due, GameObject Gates, string Event)> _opens = [];

    /// <summary>Room FSMs of this player that started the fight and wait to be told that it is over.</summary>
    private readonly List<(float Due, PlayMakerFSM Room)> _unended = [];

    /// <summary>The boss tells its room after this long at the latest.</summary>
    private const float EndSeconds = 12f;

    private const string EndEvent = "BATTLE END";
    private float _nextTick;

    public BossWakeSync(
        EntityManager entityManager, Func<bool> connected, Func<bool> othersInScene, Action<string> send
    ) {
        _entityManager = entityManager;
        _connected = connected;
        _othersInScene = othersInScene;
        _send = send;
    }

    private static string CurrentScene => SceneUtil.GetCurrentSceneName();

    public void RegisterHooks() {
        Add<SendEventByName>("OnEnter", a => (a.eventTarget, a.sendEvent?.Value, a.delay));
        Add<SendEventByNameV2>("OnEnter", a => (a.eventTarget, a.sendEvent?.Value, a.delay));
        Add<SendEventByNameV3>(
            "OnEnter", a => a.activeBool is { IsNone: false, Value: false }
                ? (null, null, null)
                : (a.eventTarget, a.sendEvent?.Value, a.delay)
        );
        Add<SendEvent>("OnEnter", a => (a.eventTarget, a.sendEvent?.Name, a.delay));
        Add<SendEventByNameOnExit>("OnExit", a => (a.eventTarget, a.sendEvent?.Value, null));
        AddDirect<SendEventToFsm>(a => (a.gameObject, a.fsmName?.Value, a.sendEvent?.Value, a.delay));
        AddDirect<SendEventToGameObjectOptimized>(a => (a.target, null, a.sendEvent?.Value, null));
        AddDirect<SendEventEnableFsm>(a => (a.Target, null, a.EventName?.Value, null));
        // A room that tells its boss with a variable instead of an event ("Hero Entered")
        Hook<SetFsmBool>("OnEnter", a => {
            var name = a.variableName?.Value;
            if (a.setValue?.Value != true || name == null || !SaysStart(name)) return;

            Note(a, a.gameObject, a.fsmName?.Value, BoolMark + name, null);
        });
        // A room that keeps its boss from being hurt until a player is in (Savage Beastfly): the scene host's room
        // still does
        Hook<SetInvincible>("OnEnter", a => {
            if (a.Invincible?.Value == false) Note(a, a.target, null, Vulnerable, null);
        });
        HookEntryRanges();
        HookBossTalks();
        Entity.Action.RoarStun.Ended += OnRoarEnded;
        ArenaSync.BossDying += OnBossDying;
    }

    public void DeregisterHooks() {
        foreach (var hook in _hooks) hook.Dispose();
        _hooks.Clear();
        Entity.Action.RoarStun.Ended -= OnRoarEnded;
        ArenaSync.BossDying -= OnBossDying;
        Clear();
    }

    public void Clear() {
        _toSend.Clear();
        _asked.Clear();
        _toApply.Clear();
        _applied.Clear();
        _health.Clear();
        _harmed.Clear();
        _dead.Clear();
        _told.Clear();
        _stopped.Clear();
        _cleanup.Clear();
        _opens.Clear();
        _unended.Clear();
        ClearSkippedTalks();
        ClearRoomWalls();
        ClearRanges();
        ClearHold();
    }

    /// <summary>Hook an action that sends to an event target.</summary>
    private void Add<T>(string method, Func<T, (FsmEventTarget?, string?, FsmFloat?)> read) where T : FsmStateAction =>
        Hook<T>(method, action => {
            var (target, eventName, delay) = read(action);
            if (target?.target is not (FsmEventTarget.EventTarget.GameObject
                    or FsmEventTarget.EventTarget.GameObjectFSM) || target.sendToChildren?.Value == true) return;

            var fsmName = target.target == FsmEventTarget.EventTarget.GameObjectFSM ? target.fsmName?.Value : null;
            Note(action, target.gameObject, fsmName, eventName, delay);
        });

    /// <summary>Hook an action that names its object itself.</summary>
    private void AddDirect<T>(Func<T, (FsmOwnerDefault?, string?, string?, FsmFloat?)> read) where T : FsmStateAction =>
        Hook<T>("OnEnter", action => {
            var (owner, fsmName, eventName, delay) = read(action);
            Note(action, owner, fsmName, eventName, delay);
        });

    private void Hook<T>(string method, Action<T> note) where T : FsmStateAction {
        try {
            _hooks.Add(new Hook(typeof(T).GetMethod(method, Members), (Action<Action<T>, T>) ((orig, self) => {
                try {
                    note(self);
                } catch (Exception e) {
                    Logger.Debug($"Could not check an event of '{self.Fsm?.Name}': {e.Message}");
                }

                orig(self);
            })));
        } catch (Exception e) {
            Logger.Warn($"Could not hook {typeof(T).Name}.{method}: {e.Message}");
        }
    }

    /// <summary>The synced entity whose original or copy the object is.</summary>
    private Entity.Entity? EntityOf(GameObject target) =>
        _entityManager.ActiveEntities.FirstOrDefault(e => e.Object.Host == target || e.Object.Client == target);

    private void Note(
        FsmStateAction action, FsmOwnerDefault? owner, string? fsmName, string? eventName, FsmFloat? delay
    ) {
        if (!_connected() || owner == null || string.IsNullOrEmpty(eventName) || action.Fsm == null) return;

        var target = action.Fsm.GetOwnerDefaultTarget(owner);
        var sender = action.Fsm.GameObject;
        if (target == null || sender == null || target == sender) return;

        // Cheap before the entity lookups: only objects of the room
        var scene = sender.scene.name;
        if (scene == "DontDestroyOnLoad" || EntityOf(target) is not { } boss || !BossRegistry.IsBoss(boss.Type) ||
            !IsRoomSender(action.Fsm, sender, target)) return;

        _told.Add(action.Fsm);

        Ask(boss.Id, fsmName, eventName!, delay is { IsNone: false } ? delay.Value : 0f);
    }

    /// <summary>Anybody but the scene host: have the scene host tell its boss.</summary>
    private void Ask(ushort id, string? fsmName, string eventName, float delay) {
        if (!_entityManager.IsSceneRoleDetermined || _entityManager.IsSceneHost || !_othersInScene()) return;

        NoteHold();

        var key = $"{id}|{fsmName}|{eventName}";
        if (_asked.TryGetValue(key, out var last) && Time.unscaledTime - last < RepeatSeconds) return;

        _asked[key] = Time.unscaledTime;
        _toSend.Add(new Pending(id, fsmName ?? "", eventName, Time.unscaledTime + delay, 0f));
    }

    /// <summary>
    /// Whether the FSM is a room FSM that no other sync speaks for: no part of an entity, of a running battle (the arena)
    /// or of the tables of room signals, conductors and boss starters.
    /// </summary>
    private bool IsRoomSender(PmFsm fsm, GameObject sender, GameObject target) {
        for (var t = sender.transform; t; t = t.parent) {
            if (RegisterRelay.IsSyncedEntity?.Invoke(t.gameObject) == true) return false;
        }

        if (sender.GetComponentInParent<BattleScene>(true) != null) return false;

        // A boss of a battle that only starts once it is awake (Summoned Saviour) is still the room's to wake
        var battle = target.GetComponentInParent<BattleScene>(true);
        if (battle != null && typeof(BattleScene).GetField("started", Members)?.GetValue(battle) is not false) return false;

        var scene = CurrentScene;
        // Manhunt: only runners start a boss
        if (Arena.HuntFights.LocalIsHunter && Game.World.HuntBossRooms.Find(scene) != null) return false;

        var name = sender.name;
        // Blue Angel's catch is this player's own: her boss must not be released by another one's
        if (name == "Grab Cutscene Control") return false;

        return !StartSignals.All.Any(s => s.Scene == scene && s.Object == name && s.Fsm == fsm.Name) &&
               !Conductors.All.Any(c => c.Scene == scene && c.Object == name && c.Fsm == fsm.Name) &&
               !BossStarterTable.Starters.Any(s => s.Scene == scene && s.Object == name) &&
               !BossStarterTable.RoomIntros.Any(s => s.Scene == scene && s.Object == name) &&
               !BossStarterTable.TalkIntros.Any(s => s.Scene == scene && s.Boss == target.name.Replace("(Clone)", ""));
    }

    /// <summary>"wake|id|fsm|event" of another player of the room.</summary>
    public void OnPulse(string[] parts) {
        if (parts.Length < 4 || !_entityManager.IsSceneRoleDetermined || !_entityManager.IsSceneHost) return;

        var id = ushort.Parse(parts[1], Invariant);
        _toApply.Add(new Pending(id, parts[2], parts[3], 0f, Time.unscaledTime + ApplySeconds));
    }

    public void Update() {
        if (Time.unscaledTime < _nextTick) return;
        _nextTick = Time.unscaledTime + Interval;
        if (!_connected()) return;

        for (var i = _toSend.Count - 1; i >= 0; i--) {
            var pending = _toSend[i];
            if (Time.unscaledTime < pending.Due) continue;

            _toSend.RemoveAt(i);
            _send($"wake|{pending.Id.ToString(Invariant)}|{pending.Fsm}|{pending.Event}");
            TestEventLog.Log(
                "boss_wake_asked", ("scene", CurrentScene), ("ssmpId", pending.Id), ("fsmEvent", pending.Event)
            );
        }

        for (var i = _toApply.Count - 1; i >= 0; i--) {
            var pending = _toApply[i];
            var how = TryApply(pending);
            if (how is "not_waiting" or "host_busy" && Time.unscaledTime < pending.Until) continue;

            _toApply.RemoveAt(i);
            TestEventLog.Log(
                "boss_wake_applied", ("scene", CurrentScene), ("ssmpId", pending.Id), ("fsmEvent", pending.Event),
                ("how", how)
            );
        }

        TrackBosses();
        CheckBossRanges();
        CheckRoomStarts();
        CheckDefeatTalks();
        UpdateSkippedTalks();
        UpdateHold();

        UpdateEnds();

        for (var i = _cleanup.Count - 1; i >= 0; i--) {
            var (due, eventName) = _cleanup[i];
            if (Time.unscaledTime < due) continue;

            _cleanup.RemoveAt(i);
            EventRegister.SendEvent(eventName);
            TestEventLog.Log("boss_wake_cleanup", ("scene", CurrentScene), ("fsmEvent", eventName));
        }
    }

    private string TryApply(Pending pending) {
        var boss = _entityManager.ActiveEntities.FirstOrDefault(e => e.Id == pending.Id);
        if (boss == null || !BossRegistry.IsBoss(boss.Type) || boss.Object.Host == null) return "no_boss";
        // Two players who walk in together. Not for good: the boss waits again when the fight is reset in this room
        if (_applied.TryGetValue((pending.Id, pending.Event), out var last) &&
            Time.unscaledTime - last < ApplySeconds) return "already";

        var host = boss.Object.Host;
        if (!host.activeInHierarchy) return "not_waiting";

        if (!IsUnharmed(pending.Id, host)) return "harmed";

        if (pending.Event == Vulnerable) {
            if (host.GetComponent<HealthManager>() is not { IsInvincible: true } health) return "already";

            health.IsInvincible = false;
            return "set";
        }

        var talk = pending.Event.StartsWith(TalkMark, StringComparison.Ordinal);
        var name = talk ? pending.Event.Substring(TalkMark.Length) : pending.Event;
        foreach (var fsm in host.GetComponents<PlayMakerFSM>()) {
            if (!fsm.isActiveAndEnabled || pending.Fsm.Length > 0 && fsm.FsmName != pending.Fsm) continue;

            if (pending.Event.StartsWith(BoolMark, StringComparison.Ordinal)) {
                if (fsm.FsmVariables.FindFsmBool(pending.Event.Substring(BoolMark.Length)) is not { } flag) continue;
                if (flag.Value) return "already";

                _applied[(pending.Id, pending.Event)] = Time.unscaledTime;
                ArenaSync.RemoteWakeAt = Time.unscaledTime;
                flag.Value = true;
                return "set";
            }

            // Only what the state waits for: a global transition (death, stun) is never set off from outside
            if (fsm.FsmGlobalTransitions.Any(t => t.EventName == name)) continue;

            var state = fsm.FsmStates.FirstOrDefault(s => s.Name == fsm.ActiveStateName);
            var next = state?.Transitions.FirstOrDefault(t => t.EventName == name)?.ToState;
            if (next == null) continue;

            // Another player talked: the words were theirs to start, this one is left out wherever they stand
            if (talk) {
                if (!SkipTalk(fsm)) return "takes_hero";
            }
            // A first meeting with a scene would hold this player, who may be elsewhere: it starts when they walk in
            else if (StateThatTakesHero(fsm, next) != null && (HostPresent(host) || !SkipTalk(fsm))) {
                if (!MeetsHostAnywhere.Contains((CurrentScene, host.name))) return "takes_hero";
                if (HostBusy() != null) return "host_busy";
            }

            _applied[(pending.Id, pending.Event)] = Time.unscaledTime;
            ArenaSync.RemoteWakeAt = Time.unscaledTime;
            fsm.SendEvent(name);
            return "sent";
        }

        return "not_waiting";
    }

    #region After the boss

    private void UpdateEnds() {
        for (var i = _opens.Count - 1; i >= 0; i--) {
            var (due, gates, eventName) = _opens[i];
            if (Time.unscaledTime < due) continue;

            _opens.RemoveAt(i);
            if (gates == null) continue;

            foreach (var gate in gates.GetComponentsInChildren<PlayMakerFSM>()) gate.SendEvent(eventName);
            TestEventLog.Log(
                "boss_wake_cleanup", ("scene", CurrentScene), ("fsmEvent", eventName), ("object", gates.name)
            );
        }

        for (var i = _unended.Count - 1; i >= 0; i--) {
            var (due, room) = _unended[i];
            if (Time.unscaledTime < due) continue;

            _unended.RemoveAt(i);
            // The boss's own word arrived: the room has moved on
            if (room == null || !room.isActiveAndEnabled || !WaitsForEnd(room)) continue;

            room.SendEvent(EndEvent);
            TestEventLog.Log("boss_wake_room_ended", ("scene", CurrentScene), ("object", room.name));
        }
    }

    private static bool WaitsForEnd(PlayMakerFSM fsm) =>
        fsm.FsmStates.FirstOrDefault(s => s.Name == fsm.ActiveStateName)?.Transitions
           .Any(t => t.EventName == EndEvent) == true;

    /// <summary>
    /// The game destroys some bosses in the frame they die in, after which nothing tells which rooms would wake them.
    /// </summary>
    private void OnBossDying(ushort id) {
        try {
            var boss = _entityManager.ActiveEntities.FirstOrDefault(e => e.Id == id);
            if (boss != null && BossRegistry.IsBoss(boss.Type) && _dead.Add(id)) StopRooms(boss);
        } catch (Exception e) {
            Logger.Warn($"Could not stop the rooms of a dead boss: {e.Message}");
        }
    }

    private void TrackBosses() {
        foreach (var boss in _entityManager.ActiveEntities) {
            if (!BossRegistry.IsBoss(boss.Type) || _dead.Contains(boss.Id)) continue;

            var own = _entityManager.IsSceneHost ? boss.Object.Host : boss.Object.Client;
            var ownHealth = own == null ? null : own.GetComponent<HealthManager>();
            if (ownHealth != null) {
                // Scaling for the number of players changes initHp along with hp: that is no damage
                var known = _health.TryGetValue(boss.Id, out var seen) && seen.InitHp == ownHealth.initHp;
                if (known && ownHealth.hp < seen.Hp) _harmed.Add(boss.Id);
                // Back to full: the fight was reset
                else if (known && ownHealth.hp > seen.Hp && ownHealth.hp >= seen.Most) _harmed.Remove(boss.Id);

                _health[boss.Id] = (
                    ownHealth.initHp, ownHealth.hp, known ? System.Math.Max(seen.Most, ownHealth.hp) : ownHealth.hp
                );
            }

            var dead = false;
            foreach (var copy in new[] { boss.Object.Host, boss.Object.Client }) {
                var health = copy == null ? null : copy.GetComponent<HealthManager>();
                if (health == null) continue;

                // A special death stays at zero HP without being marked
                dead |= health.isDead || health.hp <= 0 && ArenaSync.BossDied;
            }

            if (!dead) continue;

            _dead.Add(boss.Id);
            StopRooms(boss);
        }
    }

    /// <summary>
    /// The room FSMs that would wake this boss and never did here: their player did not walk in. They must not lock
    /// the camera or the doors for a boss that is gone.
    /// </summary>
    private void StopRooms(Entity.Entity boss) {
        foreach (var component in Object.FindObjectsByType<PlayMakerFSM>(FindObjectsSortMode.None)) {
            var fsm = component.Fsm;
            if (_told.Contains(fsm)) {
                if (WaitsForEnd(component)) _unended.Add((Time.unscaledTime + EndSeconds, component));
                continue;
            }

            var sending = new HashSet<string>();
            foreach (var state in component.FsmStates) {
                foreach (var action in state.Actions) {
                    var target = action switch {
                        SendEventByName a => a.eventTarget,
                        SendEventByNameV2 a => a.eventTarget,
                        SendEventByNameV3 a => a.eventTarget,
                        _ => null
                    };
                    var eventName = action switch {
                        SendEventByName a => a.sendEvent?.Value,
                        SendEventByNameV2 a => a.sendEvent?.Value,
                        SendEventByNameV3 a => a.sendEvent?.Value,
                        _ => null
                    };
                    // Only what starts something: a room may also tell a boss about its end, which must stay
                    if (!action.Enabled || target?.gameObject == null || eventName == null ||
                        !StartWords.Any(eventName.Contains)) continue;

                    var receiver = fsm.GetOwnerDefaultTarget(target.gameObject);
                    if (receiver != null && (receiver == boss.Object.Host || receiver == boss.Object.Client) &&
                        IsRoomSender(fsm, component.gameObject, receiver)) {
                        sending.Add(state.Name);
                    }
                }
            }

            var current = component.ActiveStateName;
            // Past it, or never on the way
            if (sending.Count == 0 || sending.Contains(current) || !sending.Any(s => Leads(component, current, s))) {
                continue;
            }

            var before = component.FsmStates.Select(s => s.Name)
                                  .Where(n => sending.Contains(n) || sending.Any(s => Leads(component, n, s)))
                                  .ToHashSet();
            _stopped[fsm] = before;
            DisableInteraction(component);

            // The end of the room, as far as it only takes down what stands in the way
            foreach (var eventName in EndEvents(component, sending)) {
                _cleanup.Add((Time.unscaledTime + CleanupSeconds, eventName));
            }

            foreach (var (gates, eventName) in EndOpens(component, sending)) {
                _opens.Add((Time.unscaledTime + CleanupSeconds, gates, eventName));
            }

            TestEventLog.Log(
                "boss_wake_room_stopped", ("scene", CurrentScene), ("object", component.name), ("state", current)
            );
        }
    }

    /// <summary>A prompt that would start the fight goes: nothing would give the player back control.</summary>
    private static void DisableInteraction(PlayMakerFSM fsm) {
        var state = fsm.FsmStates.FirstOrDefault(s => s.Name == fsm.ActiveStateName);
        if (state == null) return;

        foreach (var action in state.Actions.Where(a => a.GetType().Name == "ActivateInteractible")) {
            if (action.GetType().GetField("Target")?.GetValue(action) is not FsmOwnerDefault owner) continue;

            var target = fsm.Fsm.GetOwnerDefaultTarget(owner);
            var interactable = target == null ? null : target.GetComponent<InteractableBase>();
            if (interactable == null) continue;

            interactable.Deactivate(false);
            interactable.enabled = false;
        }
    }

    /// <summary>The register events about gates and spikes of the last states that follow the fight.</summary>
    private static IEnumerable<string> EndEvents(PlayMakerFSM fsm, HashSet<string> sending) =>
        fsm.FsmStates
           .Where(s => s.Transitions.Length == 0 && sending.Any(from => Leads(fsm, from, s.Name)))
           .SelectMany(s => s.Actions)
           .Select(a => a switch {
               SendEventToRegister send => send.eventName?.Value,
               SendEventToRegisterDelay send => send.EventName?.Value,
               _ => null
           })
           .Where(e => e != null && (e.Contains("GATE") || e.Contains("SPIKE")))
           .Select(e => e!)
           .Distinct();

    /// <summary>The doors that the last states after the fight open by an event to them.</summary>
    private static IEnumerable<(GameObject, string)> EndOpens(PlayMakerFSM fsm, HashSet<string> sending) {
        var opens = new List<(GameObject, string)>();
        foreach (var state in fsm.FsmStates) {
            if (state.Transitions.Length != 0 || !sending.Any(from => Leads(fsm, from, state.Name))) continue;

            foreach (var action in state.Actions) {
                if (action is not SendEventByName { Enabled: true } send || send.eventTarget?.gameObject == null ||
                    send.sendEvent?.Value is not ("BG OPEN" or "BG QUICK OPEN")) continue;

                var gates = fsm.Fsm.GetOwnerDefaultTarget(send.eventTarget.gameObject);
                if (gates != null) opens.Add((gates, send.sendEvent.Value));
            }
        }

        return opens;
    }

    /// <summary>Whether the state <paramref name="to"/> can follow on <paramref name="from"/>.</summary>
    private static bool Leads(PlayMakerFSM fsm, string from, string to) {
        var open = new Stack<string>([from]);
        var seen = new HashSet<string>();
        while (open.Count > 0) {
            var name = open.Pop();
            if (!seen.Add(name)) continue;

            var state = fsm.FsmStates.FirstOrDefault(s => s.Name == name);
            if (state == null) continue;

            foreach (var transition in state.Transitions) {
                if (transition.ToState == to) return true;

                open.Push(transition.ToState);
            }
        }

        return false;
    }

    /// <summary>
    /// Before an event is processed. Returns false for one that would lead a room FSM to the start of the fight of a
    /// boss that is dead.
    /// </summary>
    public bool Allow(PmFsm receiver, FsmEvent? fsmEvent) {
        if (_stopped.Count == 0 || fsmEvent == null || !_stopped.TryGetValue(receiver, out var before)) return true;

        var next = receiver.ActiveState?.Transitions.FirstOrDefault(t => t.EventName == fsmEvent.Name)?.ToState;
        return next == null || !before.Contains(next);
    }

    #endregion
}
