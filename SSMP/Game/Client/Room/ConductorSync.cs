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
using SSMP.Game.Client.Entity.Action;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;
using PmFsm = HutongGames.PlayMaker.Fsm;

namespace SSMP.Game.Client.Room;

/// <summary>
/// Sends what the conductor of a fight (see <see cref="Conductors"/>) tells the room from the scene host to the
/// others: its events and variables to room FSMs, and the sights and sounds of some of its states. A player who
/// enters later gets the last event of each receiver; a new scene host continues the conductor.
/// </summary>
internal class ConductorSync {
    /// <summary>The most messages per second.</summary>
    private const int MaxPerSecond = 30;

    /// <summary>Seconds that a signal waits for its receiver to be there.</summary>
    private const float ReceiverWait = 10f;

    private const float SearchInterval = 0.5f;

    /// <summary>A start that the scene host did not follow is asked for again after this long, a few times.</summary>
    private const float AskAgainSeconds = 3f;

    private const int MaxAsks = 5;

    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>Action types that are only seen or heard: all that is replayed of a shown state.</summary>
    private static readonly HashSet<string> ShownTypes = [
        "PlayAudioEvent", "AudioPlayInState", "AudioStop", "AudioPlayerOneShotSingle", "TransitionToAudioSnapshot",
        "DoCameraShake", "ActivateGameObject", "SetPositionToObject2D", "SetScale", "EaseFloat", "EaseSpriteColor",
        "ApplyMusicCue", "CancelCameraShake"
    ];

    private readonly EntityManager _entityManager;
    private readonly Func<bool> _connected;
    private readonly Func<bool> _othersInScene;
    private readonly Action<string> _send;
    private readonly Action<PlayMakerFSM> _watch;
    private readonly List<Hook> _hooks = [];

    private Conductor? _entry;
    private PlayMakerFSM? _conductor;
    private readonly HashSet<string> _events = [];
    private float _nextSearch;

    /// <summary>The last signal of each receiver and variable, for a late entrant and a new scene host.</summary>
    private readonly Dictionary<string, string> _history = new();
    private readonly HashSet<(int, string)> _sentThisFrame = [];
    private int _sentFrame;
    private float _rateStart;
    private int _rateCount;
    private string? _lastState;
    private int _lastPhase;
    private bool _wasHost;

    /// <summary>Another player walked in and set off the fight, so the scene host may be outside its doors.</summary>
    private bool _startedForOther;

    /// <summary>When this player asked the scene host to start, or -1.</summary>
    private float _askedAt = -1f;
    private int _asks;

    /// <summary>The NPC whose talk starts the fight.</summary>
    private PlayMakerFSM? _npc;

    /// <summary>The fight started without this player's talk, and the NPC was sent on.</summary>
    private bool _followed;

    private sealed class Waiting {
        public string Path = "";
        public string Fsm = "";
        public string Event = "";
        public int Seed;
        public bool Late;
        public float Since;
        public string Reason = "";
    }

    /// <summary>Signals that cannot be applied yet, one per receiver.</summary>
    private readonly Dictionary<string, Waiting> _waiting = new();
    private readonly Dictionary<string, string> _applied = new();
    private readonly Dictionary<string, PlayMakerFSM> _receivers = new();
    private float _nextRetry;

    /// <summary>The actions of the shown state that is being replayed.</summary>
    private readonly List<FsmStateAction> _shown = [];
    private float _shownSince;

    /// <summary>What is left of a shown state that runs its actions one after the other, with its waits.</summary>
    private readonly Queue<FsmStateAction> _sequence = new();
    private FsmStateAction? _step;
    private float _stepTime;

    /// <summary>Whether these gates may close now for the local player.</summary>
    public Func<IReadOnlyList<PlayMakerFSM>, bool>? MayCloseGates;

    public ConductorSync(
        EntityManager entityManager, Func<bool> connected, Func<bool> othersInScene, Action<string> send,
        Action<PlayMakerFSM> watch
    ) {
        _entityManager = entityManager;
        _connected = connected;
        _othersInScene = othersInScene;
        _send = send;
        _watch = watch;
    }

    private static string CurrentScene => SceneUtil.GetCurrentSceneName();

    public void RegisterHooks() {
        Add(typeof(PmFsm), nameof(PmFsm.EnterState), OnEnterState);
        Add(typeof(SetFsmBool), nameof(SetFsmBool.OnEnter), OnSetBool);
        Add(typeof(SetFsmFloat), nameof(SetFsmFloat.OnEnter), OnSetFloat);
        Add(typeof(SendEventToRegister), nameof(SendEventToRegister.OnEnter), OnRegister);
        Add(typeof(SendEventToRegisterV2), nameof(SendEventToRegisterV2.OnEnter), OnRegisterV2);
    }

    public void DeregisterHooks() {
        foreach (var hook in _hooks) hook.Dispose();
        _hooks.Clear();
        Clear();
    }

    private void Add(Type type, string name, Delegate detour) {
        try {
            _hooks.Add(new Hook(type.GetMethod(
                name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
            ), detour));
        } catch (Exception e) {
            Logger.Warn($"Could not hook {type.Name}.{name}: {e.Message}");
        }
    }

    public void Clear() {
        _sequence.Clear();
        _step = null;
        StopShown();
        _shown.Clear();
        _entry = null;
        _conductor = null;
        _events.Clear();
        _history.Clear();
        _waiting.Clear();
        _applied.Clear();
        _receivers.Clear();
        _lastState = null;
        _lastPhase = 0;
        _nextSearch = 0f;
        _wasHost = false;
        _startedForOther = false;
        _askedAt = -1f;
        _asks = 0;
        _npc = null;
        _followed = false;
        ArenaSync.SingleGateSide = null;
    }

    public void Update() {
        if (_conductor == null) {
            if (Time.unscaledTime < _nextSearch) return;

            _nextSearch = Time.unscaledTime + SearchInterval;
            Find();
        }

        UpdateShown();
        UpdateStart();

        var host = _entityManager.IsSceneRoleDetermined && _entityManager.IsSceneHost;
        if (_entityManager.IsSceneRoleDetermined) {
            // Only a change within this room: who entered as host has nothing to continue
            if (host && !_wasHost && _lastState != null) Resume();
            _wasHost = host;
        }

        if (_waiting.Count == 0 || Time.unscaledTime < _nextRetry) return;

        _nextRetry = Time.unscaledTime + 0.25f;
        foreach (var (key, waiting) in _waiting.ToList()) {
            if (Deliver(waiting)) {
                _waiting.Remove(key);
            } else if (waiting.Reason != "gates" && Time.unscaledTime - waiting.Since > ReceiverWait) {
                _waiting.Remove(key);
                LogApplied(waiting, waiting.Reason + "_timeout");
            }
        }
    }

    private void Find() {
        var scene = CurrentScene;
        _entry = Conductors.All.FirstOrDefault(c => c.Scene == scene);
        if (_entry == null) return;

        _conductor = Object.FindObjectsByType<PlayMakerFSM>(FindObjectsInactive.Include, FindObjectsSortMode.None)
                           .FirstOrDefault(f => f.FsmName == _entry.Fsm && f.name == _entry.Object);
        if (_conductor == null) return;

        if (_entry.Talk is { } talk) {
            _npc = Object.FindObjectsByType<PlayMakerFSM>(FindObjectsInactive.Include, FindObjectsSortMode.None)
                         .FirstOrDefault(f => f.FsmName == talk.Fsm && f.name == talk.Object);
            // With a single door this tells on which side of it the fight is
            if (_npc != null) ArenaSync.SingleGateSide = _npc.transform.position;
        }

        EntityInitializer.CheckPreProcessFsm(_conductor);
        // Only these count: an event that code sends still names the last sender
        foreach (var action in _conductor.FsmStates.SelectMany(s => s.Actions)) {
            var name = action switch {
                SendEventByName send => send.sendEvent?.Value,
                SendEventByNameV2 send => send.sendEvent?.Value,
                _ => null
            };
            if (!string.IsNullOrEmpty(name)) _events.Add(name!);
        }
    }

    /// <summary>What the fight's start needs from this player, whether they are the scene host or not.</summary>
    private void UpdateStart() {
        if (_conductor == null || !_connected() || !_entityManager.IsSceneRoleDetermined) return;

        var host = _entityManager.IsSceneHost;
        var state = host ? _conductor.ActiveStateName : _lastState;
        var next = string.IsNullOrEmpty(state) ? null : _entry!.Resume(state!, _lastPhase);
        var running = next != null && state != _entry!.Idle;

        if (running) {
            _askedAt = -1f;
            _asks = 0;
            if (next == "End") {
                // Doors that still wait for this player would close on a finished fight
                foreach (var key in _waiting.Where(w => w.Value.Reason == "gates").Select(w => w.Key).ToList()) {
                    _waiting.Remove(key);
                }

                // Somebody who comes after the fight must not set it off for themselves
                if (_npc != null && _npc.isActiveAndEnabled && _npc.ActiveStateName == _entry.Talk?.Ready) {
                    _npc.gameObject.SetActive(false);
                }
            } else {
                FollowTalk();
            }

            return;
        }

        _followed = false;
        // The request may have gone to a scene host that was just leaving
        if (_askedAt < 0f || _asks >= MaxAsks || Time.unscaledTime - _askedAt < AskAgainSeconds) return;

        _askedAt = Time.unscaledTime;
        _asks++;
        if (host) {
            if (_conductor.isActiveAndEnabled && _conductor.ActiveStateName == _entry!.Idle) {
                _conductor.SendEvent(_entry.StartEvent);
            }
        } else if (_othersInScene()) {
            _send("signal|q|" + _entry!.StartEvent);
        }

        TestEventLog.Log("conductor_start_asked", ("scene", CurrentScene), ("again", _asks));
    }

    /// <summary>
    /// The fight runs and this player did not end the talk: their NPC leaves as in a rematch, an open talk ends.
    /// </summary>
    private void FollowTalk() {
        if (_followed || _entry?.Talk is not { } talk || _npc == null || !_npc.isActiveAndEnabled) return;

        var from = _npc.ActiveStateName;
        var talking = talk.Talking.Contains(from);
        // Anything else: this player's own talk ended and goes on by itself
        if (from != talk.Ready && !talking) return;

        _followed = true;
        try {
            if (talking) IntroTalkSync.Close(_npc.gameObject);

            EntityInitializer.CheckPreProcessFsm(_npc);
            var prepare = _npc.FsmStates.FirstOrDefault(s => s.Name == talk.Prepare);
            foreach (var activate in prepare?.Actions.OfType<ActivateGameObject>() ?? []) {
                var target = _npc.Fsm.GetOwnerDefaultTarget(activate.gameObject);
                if (activate.Enabled && target != null) target.SetActive(activate.activate.Value);
            }

            _npc.SetState(talk.Skip);
            if (talking) IntroTalkSync.Release();

            TestEventLog.Log(
                "conductor_talk_followed", ("scene", CurrentScene), ("npc", talk.Object), ("from", from),
                ("talking", talking)
            );
        } catch (Exception e) {
            Logger.Warn($"Could not send '{talk.Object}' on: {e.Message}");
        }
    }

    private bool IsConductor(PmFsm? fsm) => fsm != null && _conductor != null && ReferenceEquals(_conductor.Fsm, fsm);

    private bool IsSending => _entry != null && _connected() && _entityManager.IsSceneRoleDetermined &&
                              _entityManager.IsSceneHost;

    #region Scene host

    /// <summary>
    /// Before an event is processed. Returns false if it must not be: the conductor of a player who does not run the
    /// scene stays idle, also when its hero walks into the range that starts the fight.
    /// </summary>
    public bool OnEvent(PmFsm receiver, FsmEvent? fsmEvent, PmFsm? sender) {
        if (_conductor == null || fsmEvent == null) return true;

        if (IsConductor(receiver)) {
            // Only while it waits: it gets there by events of its own
            if (!_connected() || !_entityManager.IsSceneRoleDetermined || _entityManager.IsSceneHost ||
                !_othersInScene() || _conductor.ActiveStateName != _entry!.Idle) return true;

            if (fsmEvent.Name == _entry.StartEvent && !_followed) {
                // Whoever walks in or talks first starts the fight, but it is the scene host's conductor that begins
                _askedAt = Time.unscaledTime;
                _asks = 0;
                _send("signal|q|" + fsmEvent.Name);
                TestEventLog.Log("conductor_start_asked", ("scene", CurrentScene));
            }

            return false;
        }

        // The doors that the sent-on NPC closes
        if (_followed && _npc != null && ReferenceEquals(sender, _npc.Fsm)) {
            return !HoldForDoors(receiver, fsmEvent.Name);
        }

        if (!IsConductor(sender) || !IsSending || !_events.Contains(fsmEvent.Name)) return true;

        try {
            Relay(receiver, fsmEvent.Name);
        } catch (Exception e) {
            Logger.Warn($"Could not relay '{fsmEvent.Name}' of the conductor: {e.Message}");
        }

        return !_startedForOther || !HoldForDoors(receiver, fsmEvent.Name);
    }

    /// <summary>
    /// Scene host: keep an event back that would shut the doors in front of this player, until they are inside. Only if
    /// another player started the fight; who starts it is where the game expects them.
    /// </summary>
    private bool HoldForDoors(PmFsm receiver, string eventName) {
        try {
            var fsm = receiver.FsmComponent;
            var next = (receiver.ActiveState?.Transitions ?? []).Concat(receiver.GlobalTransitions)
                                                                .FirstOrDefault(t => t.EventName == eventName)?.ToState;
            if (!fsm || next == null) return false;

            var gates = GatesClosed(fsm, eventName, next);
            if (gates.Count == 0 || MayCloseGates?.Invoke(gates) != false) return false;

            var path = RoomSync.PathOf(fsm.transform);
            var waiting = new Waiting {
                Path = path, Fsm = fsm.FsmName, Event = eventName, Since = Time.unscaledTime, Reason = "gates"
            };
            _waiting[path + "|" + fsm.FsmName] = waiting;
            LogApplied(waiting, "waiting_gates");
            return true;
        } catch (Exception e) {
            Logger.Warn($"Could not check the doors for '{eventName}': {e.Message}");
            return false;
        }
    }

    private void Relay(PmFsm receiver, string eventName) {
        var fsm = receiver.FsmComponent;
        if (!fsm || RegisterRelay.IsDeniedSignal(eventName) || !IsRoomReceiver(fsm) || !Knows(receiver, eventName)) {
            return;
        }

        var path = RoomSync.PathOf(fsm.transform);
        var key = "e|" + path + "|" + fsm.FsmName;

        if (_sentFrame != Time.frameCount) {
            _sentFrame = Time.frameCount;
            _sentThisFrame.Clear();
        }

        if (!_sentThisFrame.Add((fsm.GetInstanceID(), eventName))) return;

        var seed = 0;
        var rolled = _entry!.Rolled.Contains(eventName);
        if (rolled) {
            seed = UnityEngine.Random.Range(1, int.MaxValue);
            SharedRolls.SeedRoom(fsm.gameObject, seed);
        }

        _watch(fsm);
        // The own room may have missed what came before, e.g. its doors waited for this player before a takeover
        if (!receiver.GlobalTransitions.Concat(receiver.ActiveState?.Transitions ?? [])
                     .Any(t => t.EventName == eventName)) {
            _waiting[path + "|" + fsm.FsmName] = new Waiting {
                Path = path, Fsm = fsm.FsmName, Event = eventName, Since = Time.unscaledTime
            };
        } else {
            _waiting.Remove(path + "|" + fsm.FsmName);
        }

        var message = $"e|{path}|{fsm.FsmName}|{eventName}|{seed.ToString(Invariant)}";
        // An attack of the past is not for a late entrant
        if (!rolled) _history[key] = message;
        if (Send(message)) LogSent(fsm.name, eventName, "event");
    }

    private bool IsRoomReceiver(PlayMakerFSM fsm) {
        if (fsm == _conductor || fsm.gameObject.scene.name == "DontDestroyOnLoad" ||
            ClientHeroGuard.IsLocalHero(fsm.gameObject) || fsm.GetComponent<HealthManager>() ||
            fsm.FsmGlobalTransitions.Any(t => t.EventName.StartsWith("BG ", StringComparison.Ordinal))) {
            return false;
        }

        for (var t = fsm.transform; t; t = t.parent) {
            if (RegisterRelay.IsSyncedEntity?.Invoke(t.gameObject) == true) return false;
        }

        return true;
    }

    private static bool Knows(PmFsm fsm, string eventName) =>
        fsm.GlobalTransitions.Any(t => t.EventName == eventName) ||
        fsm.States.Any(s => s.Transitions.Any(t => t.EventName == eventName));

    private bool Send(string message) {
        if (!_othersInScene()) return false;

        if (Time.unscaledTime - _rateStart >= 1f) {
            _rateStart = Time.unscaledTime;
            _rateCount = 0;
        }

        if (++_rateCount > MaxPerSecond) return false;

        _send("signal|" + message);
        return true;
    }

    private static void LogSent(string receiver, string what, string kind) => TestEventLog.Log(
        "conductor_signal_sent", ("scene", CurrentScene), ("receiver", receiver), ("event", what), ("kind", kind)
    );

    private void OnSetBool(Action<SetFsmBool> orig, SetFsmBool self) {
        orig(self);
        if (IsConductor(self.Fsm)) {
            Note(self.gameObject, self.fsmName?.Value, self.variableName?.Value, "b",
                self.setValue?.Value == true ? "1" : "0");
        }
    }

    private void OnSetFloat(Action<SetFsmFloat> orig, SetFsmFloat self) {
        orig(self);
        if (IsConductor(self.Fsm)) {
            Note(self.gameObject, self.fsmName?.Value, self.variableName?.Value, "f",
                (self.setValue?.Value ?? 0f).ToString("R", Invariant));
        }
    }

    private void Note(FsmOwnerDefault owner, string? fsmName, string? variable, string type, string value) {
        try {
            if (!IsSending || string.IsNullOrEmpty(variable)) return;

            var target = _conductor!.Fsm.GetOwnerDefaultTarget(owner);
            var fsm = target == null ? null : ActionHelpers.GetGameObjectFsm(target, fsmName);
            if (fsm == null || !IsRoomReceiver(fsm)) return;

            var path = RoomSync.PathOf(fsm.transform);
            var message = $"v|{path}|{fsm.FsmName}|{variable}|{type}|{value}";
            _history[$"v|{path}|{fsm.FsmName}|{variable}"] = message;
            if (Send(message)) LogSent(fsm.name, variable + "=" + value, "variable");
        } catch (Exception e) {
            Logger.Warn($"Could not send '{variable}' of the conductor: {e.Message}");
        }
    }

    private void OnRegister(Action<SendEventToRegister> orig, SendEventToRegister self) {
        RelayRegister(self.Fsm, self.eventName.Value);
        orig(self);
    }

    private void OnRegisterV2(Action<SendEventToRegisterV2> orig, SendEventToRegisterV2 self) {
        RelayRegister(self.Fsm, self.EventName.Value);
        orig(self);
    }

    private void RelayRegister(PmFsm fsm, string eventName) {
        if (IsConductor(fsm) && IsSending && _entry!.Registers.Contains(eventName) && Send("r|" + eventName)) {
            LogSent("registers", eventName, "register");
        }
    }

    private void OnEnterState(Action<PmFsm, FsmState> orig, PmFsm self, FsmState state) {
        if (IsConductor(self) && IsSending && state != null) {
            try {
                NoteState(state);
            } catch (Exception e) {
                Logger.Warn($"Could not send the conductor state '{state.Name}': {e.Message}");
            }
        }

        orig(self, state!);
    }

    private void NoteState(FsmState state) {
        var phase = _conductor!.FsmVariables.FindFsmInt("Phase")?.Value ?? 0;
        var position = "|";
        var follow = state.Actions.OfType<SetPositionToObject2D>().FirstOrDefault();
        var target = follow?.targetObject?.Value;
        if (target != null) {
            var at = target.transform.position;
            position = at.x.ToString("0.###", Invariant) + "|" + at.y.ToString("0.###", Invariant);
        }

        var message = $"s|{state.Name}|{phase.ToString(Invariant)}|{position}";
        _history["s"] = message;
        if (Send(message)) LogSent(_conductor.name, state.Name, "state");
    }

    /// <summary>What a player who enters is told.</summary>
    public IEnumerable<string> History() => _history.Values;

    /// <summary>
    /// The dancers of a new scene host never danced, so they do not know at which of the positions they stand, and
    /// their first order fails on that. They stand where the copies of the old host's dancers were.
    /// </summary>
    private void PlaceDancers() {
        var spots = _conductor!.GetComponentsInChildren<Transform>(true)
                               .Where(t => t.name.StartsWith("Pos", StringComparison.Ordinal) && t.name.Length > 3 &&
                                           t.name.Skip(3).All(char.IsDigit))
                               .ToList();
        if (spots.Count == 0) return;

        foreach (var dancer in _conductor.GetComponentsInChildren<PlayMakerFSM>(true)) {
            var variables = dancer.FsmVariables;
            var current = variables.FindFsmGameObject("Current Pos");
            if (current == null) continue;

            foreach (var spot in spots) {
                if (variables.FindFsmGameObject(spot.name) is { } known && known.Value == null) {
                    known.Value = spot.gameObject;
                }
            }

            if (current.Value != null) continue;

            var position = (Vector2) dancer.transform.position;
            current.Value = spots.OrderBy(s => ((Vector2) s.position - position).sqrMagnitude).First().gameObject;
            if (variables.FindFsmGameObject("Next Pos") is { } next && next.Value == null) next.Value = current.Value;

            TestEventLog.Log("conductor_dancer_placed", ("dancer", dancer.name), ("at", current.Value.name));
        }
    }

    private void Resume() {
        var state = _entry!.Resume(_lastState!, _lastPhase);
        var from = _lastState;
        _lastState = null;
        StopShown();
        if (state == null || _conductor == null || !_conductor.isActiveAndEnabled ||
            _conductor.ActiveStateName != _entry.Idle || _conductor.FsmStates.All(s => s.Name != state)) return;

        var phase = _conductor.FsmVariables.FindFsmInt("Phase");
        if (phase != null && _lastPhase > 0) phase.Value = _lastPhase;

        TestEventLog.Log(
            "conductor_resumed", ("scene", CurrentScene), ("from", from), ("state", state), ("phase", _lastPhase)
        );
        try {
            PlaceDancers();
            _entry.Prepare?.Invoke(_conductor, state);
        } catch (Exception e) {
            Logger.Warn($"Could not prepare the conductor: {e.Message}");
        }

        // Its beat runs on its own and was started by the signal; a second start does nothing
        foreach (var fsm in _conductor.GetComponents<PlayMakerFSM>()) {
            if (fsm != _conductor && fsm.FsmName == "Beat Control") fsm.SendEvent("BEGIN");
        }

        _conductor.SetState(state);
    }

    #endregion

    #region Others

    public void Apply(string[] parts, bool late) {
        if (parts.Length < 2 || !_connected()) return;

        if (_conductor == null) Find();
        if (parts[0] == "q") {
            if (IsSending && _conductor != null && _conductor.isActiveAndEnabled &&
                _conductor.ActiveStateName == _entry!.Idle) {
                TestEventLog.Log("conductor_started_for_other", ("scene", CurrentScene));
                _startedForOther = true;
                _conductor.SendEvent(parts[1]);
            }

            return;
        }

        if (_entry == null || _entityManager.IsSceneRoleDetermined && _entityManager.IsSceneHost) return;

        switch (parts[0]) {
            case "e" when parts.Length >= 5:
                var waiting = new Waiting {
                    Path = parts[1], Fsm = parts[2], Event = parts[3], Seed = int.Parse(parts[4], Invariant),
                    Late = late, Since = Time.unscaledTime
                };
                var key = waiting.Path + "|" + waiting.Fsm;
                if (!_entry.Rolled.Contains(waiting.Event)) _history["e|" + key] = string.Join("|", parts);
                // Told it already while being here
                if (late && _applied.TryGetValue(key, out var done) && done == waiting.Event) return;

                // A newer signal replaces one that still waits
                _waiting.Remove(key);
                if (!Deliver(waiting)) _waiting[key] = waiting;
                break;
            case "v" when parts.Length >= 6:
                _history[$"v|{parts[1]}|{parts[2]}|{parts[3]}"] = string.Join("|", parts);
                ApplyVariable(parts);
                break;
            case "r":
                EventRegister.SendEvent(parts[1]);
                LogApplied("registers", parts[1], "sent");
                break;
            case "s" when parts.Length >= 5:
                _history["s"] = string.Join("|", parts);
                _lastState = parts[1];
                _lastPhase = int.Parse(parts[2], Invariant);
                if (!late) Show(parts);
                break;
        }
    }

    private PlayMakerFSM? Receiver(string path, string fsmName) {
        var key = path + "|" + fsmName;
        if (_receivers.TryGetValue(key, out var known) && known && RoomSync.PathOf(known.transform) == path) {
            return known;
        }

        var found = Object.FindObjectsByType<PlayMakerFSM>(FindObjectsInactive.Include, FindObjectsSortMode.None)
                          .FirstOrDefault(f => f.FsmName == fsmName && path.EndsWith(f.name, StringComparison.Ordinal) &&
                                               RoomSync.PathOf(f.transform) == path);
        if (found != null) _receivers[key] = found;
        return found;
    }

    /// <returns>False if it has to wait.</returns>
    private bool Deliver(Waiting signal) {
        var fsm = Receiver(signal.Path, signal.Fsm);
        if (fsm == null || !fsm.isActiveAndEnabled || string.IsNullOrEmpty(fsm.ActiveStateName)) {
            signal.Reason = "no_receiver";
            return false;
        }

        if (RegisterRelay.IsSyncedEntity?.Invoke(fsm.gameObject) == true ||
            RegisterRelay.IsDeniedSignal(signal.Event)) {
            return true;
        }

        EntityInitializer.CheckPreProcessFsm(fsm);
        var current = fsm.FsmStates.FirstOrDefault(s => s.Name == fsm.ActiveStateName);
        if (current == null) return true;

        var next = current.Transitions.Concat(fsm.FsmGlobalTransitions)
                          .FirstOrDefault(t => t.EventName == signal.Event)?.ToState;
        var forced = next == null;
        if (forced) {
            var targets = fsm.FsmStates.SelectMany(s => s.Transitions).Where(t => t.EventName == signal.Event)
                             .Select(t => t.ToState).Distinct().ToList();
            // Only forwards: the target must lie ahead and there must be no way from it to here. A room that shows the
            // fight as done never gets back into it
            if (targets.Count != 1 || !Leads(fsm, current.Name, targets[0]) || Leads(fsm, targets[0], current.Name)) {
                LogApplied(signal, "ignored_" + current.Name);
                return true;
            }

            // A state that is about to end by itself may know the event a moment later
            if (current.Transitions.Any(t => t.EventName == "FINISHED")) {
                signal.Reason = "busy";
                return false;
            }

            next = targets[0];
        }

        // The doors never close behind or on top of a player who is outside
        var gates = GatesClosed(fsm, signal.Event, next!);
        if (gates.Count > 0 && MayCloseGates?.Invoke(gates) == false) {
            if (signal.Reason != "gates") LogApplied(signal, "waiting_gates");
            signal.Reason = "gates";
            return false;
        }

        if (signal.Seed != 0) SharedRolls.SeedRoom(fsm.gameObject, signal.Seed);
        _applied[signal.Path + "|" + signal.Fsm] = signal.Event;
        if (forced) fsm.SetState(next);
        else fsm.SendEvent(signal.Event);

        LogApplied(signal, forced ? "forced_state" : signal.Late ? "sent_late" : "sent");
        return true;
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
    /// The doors that the event closes: the receiver is a door itself (with its neighbours, to know the inside), or
    /// entering its next state closes some.
    /// </summary>
    private static List<PlayMakerFSM> GatesClosed(PlayMakerFSM fsm, string eventName, string next) {
        if (eventName is not ("BG CLOSE" or "BG QUICK CLOSE") || !ArenaSync.IsGateFsm(fsm.Fsm)) {
            return GatesClosedBy(fsm, next);
        }

        var parent = fsm.transform.parent;
        return parent == null ? [fsm] : parent.GetComponentsInChildren<PlayMakerFSM>(true).ToList();
    }

    /// <summary>The gates that entering the state closes.</summary>
    internal static List<PlayMakerFSM> GatesClosedBy(PlayMakerFSM fsm, string stateName) {
        var gates = new List<PlayMakerFSM>();
        var state = fsm.FsmStates.FirstOrDefault(s => s.Name == stateName);
        if (state == null) return gates;

        foreach (var action in state.Actions) {
            var (target, name) = action switch {
                SendEventByName send => (send.eventTarget, send.sendEvent?.Value),
                SendEventByNameV2 send => (send.eventTarget, send.sendEvent?.Value),
                _ => (null, null)
            };
            if (!action.Enabled || name is not ("BG CLOSE" or "BG QUICK CLOSE") || target == null) continue;

            var gameObject = fsm.Fsm.GetOwnerDefaultTarget(target.gameObject);
            if (gameObject != null) gates.AddRange(gameObject.GetComponentsInChildren<PlayMakerFSM>(true));
        }

        return gates;
    }

    private void ApplyVariable(string[] parts) {
        var fsm = Receiver(parts[1], parts[2]);
        if (fsm == null || RegisterRelay.IsSyncedEntity?.Invoke(fsm.gameObject) == true) {
            LogApplied(parts[2], parts[3] + "=" + parts[5], "no_receiver");
            return;
        }

        if (parts[4] == "b") {
            var variable = fsm.FsmVariables.FindFsmBool(parts[3]);
            if (variable != null) variable.Value = parts[5] == "1";
        } else {
            var variable = fsm.FsmVariables.FindFsmFloat(parts[3]);
            if (variable != null) variable.Value = float.Parse(parts[5], Invariant);
        }

        LogApplied(fsm.name, parts[3] + "=" + parts[5], "variable");
    }

    private static void LogApplied(Waiting signal, string how) {
        var slash = signal.Path.LastIndexOf('/');
        LogApplied(signal.Path.Substring(slash + 1), signal.Event, how);
    }

    private static void LogApplied(string receiver, string what, string how) => TestEventLog.Log(
        "conductor_signal_applied", ("scene", CurrentScene), ("receiver", receiver), ("event", what), ("how", how)
    );

    /// <summary>Replay the sights and sounds of a state of the conductor, not its logic.</summary>
    private void Show(string[] parts) {
        StopShown();
        if (_conductor == null || !_entry!.ShownStates.Contains(parts[1])) return;

        var state = _conductor.FsmStates.FirstOrDefault(s => s.Name == parts[1]);
        if (state == null) return;

        EntityInitializer.CheckPreProcessFsm(_conductor);
        var actions = state.Actions.Where(a => a.Enabled && IsShown(a)).ToList();
        var played = actions.Count;
        _shownSince = Time.unscaledTime;
        if (state.IsSequence) {
            foreach (var action in state.Actions.Where(a => a.Enabled && (a is Wait || IsShown(a)))) {
                action.Init(state);
                _sequence.Enqueue(action);
            }

            UpdateSequence();
        } else {
            foreach (var action in actions) {
                action.Init(state);
                if (action is SetPositionToObject2D follow) {
                    // It follows an enemy that only the scene host knows: take the position that came along
                    var moved = _conductor.Fsm.GetOwnerDefaultTarget(follow.gameObject);
                    if (moved != null && parts[3].Length > 0) {
                        moved.transform.position = new Vector3(
                            float.Parse(parts[3], Invariant), float.Parse(parts[4], Invariant),
                            moved.transform.position.z
                        );
                    }
                } else {
                    Play(action);
                }
            }
        }

        TestEventLog.Log(
            "conductor_state_replayed", ("scene", CurrentScene), ("state", parts[1]), ("actions", played),
            ("sequence", state.IsSequence)
        );
    }

    private bool IsShown(FsmStateAction action) {
        // A message can be anything; the hit stop is one of the few that is only for the eye
        if (action is SendMessage message && message.functionCall?.FunctionName != "FreezeMoment") return false;

        var type = action.GetType().Name;
        return ShownTypes.Contains(type) || _entry?.AlsoShown?.Contains(type) == true;
    }

    private void Play(FsmStateAction action) {
        try {
            action.Finished = false;
            if (action is StartRoarEmitter roar) {
                Roar(roar);
                action.Finished = true;
            } else {
                action.OnEnter();
            }

            _shown.Add(action);
        } catch (Exception e) {
            action.Finished = true;
            Logger.Debug($"Could not replay {action.GetType().Name}: {e.Message}");
        }
    }

    /// <summary>The rings, and the hold of the hero with its limits (range, busy, longest time).</summary>
    private void Roar(StartRoarEmitter roar) {
        var source = roar.Fsm.GetOwnerDefaultTarget(roar.spawnPoint);
        if (source == null) return;

        var position = source.transform.position;
        var emitter = RoarEmitter(roar);
        if (emitter != null && !roar.noVisualEffect.Value) {
            emitter.transform.position = new Vector3(position.x, position.y, 0f);
            FSMUtility.SendEventToGameObject(emitter, roar.roarBurst.Value ? "BURST" : "START");
        }

        if (roar.stunHero.Value) RoarStun.Start(position, roar.roarBurst.Value, false);
    }

    private static void EndRoar(StartRoarEmitter roar) {
        if (!roar.stopOnExit) return;

        var emitter = RoarEmitter(roar);
        if (emitter != null) FSMUtility.SendEventToGameObject(emitter, "END");
        RoarStun.Release("conductor");
    }

    private static GameObject? RoarEmitter(StartRoarEmitter roar) {
        var cameras = GameCameras.SilentInstance;
        var found = cameras == null
            ? null
            : cameras.transform.Find(roar.isSmall.Value ? "Roar Wave Emitter Small" : "Roar Wave Emitter");
        return found == null ? null : found.gameObject;
    }

    /// <summary>Goes on in a state whose actions wait for each other, as the game does.</summary>
    private void UpdateSequence() {
        // The waits are counted here: their own update would send the conductor to its next state
        if (_step is Wait wait) {
            _stepTime += wait.realTime ? Time.unscaledDeltaTime : Time.deltaTime;
            if (_stepTime < wait.time.Value) return;
        } else if (_step is { Finished: false }) {
            return;
        }

        _step = null;
        while (_sequence.Count > 0) {
            _step = _sequence.Dequeue();
            if (_step is Wait) {
                _stepTime = 0f;
                return;
            }

            Play(_step);
            if (!_step.Finished) return;
        }

        _step = null;
    }

    private void UpdateShown() {
        if (_step != null || _sequence.Count > 0) UpdateSequence();
        if (_shown.Count == 0) return;

        // The next state ends it; without one, e.g. the host left
        if (_step == null && Time.unscaledTime - _shownSince > ReceiverWait) {
            StopShown();
            return;
        }

        foreach (var action in _shown) {
            if (action.Finished) continue;

            try {
                action.OnUpdate();
            } catch (Exception e) {
                Logger.Debug($"Could not replay {action.GetType().Name}: {e.Message}");
                action.Finished = true;
            }
        }
    }

    private void StopShown() {
        // The scene host is further on already: what is left still has to happen, without the waits
        _step = null;
        while (_sequence.Count > 0) {
            var action = _sequence.Dequeue();
            if (action is not Wait) Play(action);
        }

        if (_shown.Count == 0) return;

        // An ease that did not end yet goes to its end, then the actions that show it run once more
        foreach (var ease in _shown.OfType<EaseFloat>()) {
            if (!ease.Finished && ease.floatVariable != null) ease.floatVariable.Value = ease.toValue.Value;
        }

        // A sound that only waits for its delay still comes: the state of the kill ends right after it
        var coming = _shown.Where(a => a is AudioPlayerOneShotSingle && !a.Finished).ToList();
        foreach (var action in _shown.Except(coming)) {
            try {
                if (action is SetScale && !action.Finished) action.OnUpdate();
                if (action is StartRoarEmitter roar) EndRoar(roar);
                else action.OnExit();
            } catch (Exception e) {
                Logger.Debug($"Could not end {action.GetType().Name}: {e.Message}");
            }
        }

        _shown.Clear();
        _shown.AddRange(coming);
    }

    #endregion
}
