// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// 2026-12-27: Only as traps shared by the world

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using MonoMod.RuntimeDetour;
using SSMP.Game.Client.Entity;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Room;

/// <summary>
/// A hazard of the room that a range of its own lets fall when a player comes under it (falling boulders, stalactites)
/// falls on every screen when it falls on one. Who it hits is for each game and its own hero. A player who enters after
/// it fell does not find it anymore.
/// </summary>
/// <remarks>
/// Such an FSM trap is told by its build, not its name: it can hurt, is no enemy, and waits for the local hero to enter
/// a trigger on a child of its own object.
/// </remarks>
internal class FallTraps {
    /// <summary>The first part of the pulse that lets one fall.</summary>
    public const string PulseType = "fall";

    /// <summary>The first part of an answer about one that fell before the entrant came.</summary>
    public const string StateType = "fallen";

    /// <summary>Whether traps fall for everyone in the room now.</summary>
    public static Func<bool>? Shared;

    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    /// <summary>Report a fall that the local hero set off: the trap and "FSM|event", both empty for a stalactite.</summary>
    private readonly Action<Component, string> _report;

    private readonly List<Hook> _hooks = [];

    /// <summary>What fell in this room and does not wait again, with the FSM name.</summary>
    private readonly List<(Transform Trap, string Fsm)> _fallen = [];

    public FallTraps(Action<Component, string> report) => _report = report;

    public void RegisterHooks() {
        try {
            _hooks.Add(new Hook(typeof(Trigger2dEvent).GetMethod("TriggerEnter2D", Members), OnRange));
            _hooks.Add(new Hook(typeof(StalactiteControl).GetMethod("HandleTriggerEnter", Members), OnStalactite));
        } catch (Exception e) {
            Logger.Warn($"Could not hook the falling traps: {e.Message}");
        }
    }

    public void DeregisterHooks() {
        foreach (var hook in _hooks) hook.Dispose();
        _hooks.Clear();
        Clear();
    }

    public void Clear() {
        _fallen.Clear();
        RangeFallen.Clear();
    }

    /// <summary>The stalactites that fell by their range, not by a nail.</summary>
    private static readonly HashSet<StalactiteControl> RangeFallen = [];

    /// <summary>
    /// Whether a damager is part of a falling trap. The scene host's game has the same trap falling, so on the others
    /// it must not take HP from a copy of an enemy: the loss would reach the host a second time.
    /// </summary>
    public static bool IsTrapDamager(GameObject? source) {
        // Where each game has its own traps, the host has not the same one falling
        if (source == null || Shared?.Invoke() == false) return false;

        for (var t = source.transform; t != null; t = t.parent) {
            if (t.TryGetComponent<StalactiteControl>(out var stalactite)) {
                // A nail that knocks it away takes the damage from the hero and makes it that player's hit
                return RangeFallen.Contains(stalactite) &&
                       RoomLiveState.Get(stalactite, "heroDamage") is DamageHero damage && damage;
            }

            foreach (var fsm in t.GetComponents<PlayMakerFSM>()) {
                if (fsm.FsmStates.Any(s => s.Actions.Any(a => a is Trigger2dEvent range && IsOwnRange(range, fsm)))) {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// A trap that waits for its range is let fall by something else (another boulder, a plate): each game does that by
    /// itself, so it is not reported, but a player who enters later must not find it either.
    /// </summary>
    public void OnEvent(HutongGames.PlayMaker.Fsm fsm, FsmEvent fsmEvent) {
        var state = fsm.ActiveState;
        if (state == null || fsmEvent == null) return;

        foreach (var action in state.Actions) {
            if (action is not Trigger2dEvent range || range.sendEvent == null || range.sendEvent.Name == fsmEvent.Name ||
                fsm.FsmComponent is not { } component || !component || !IsOwnRange(range, component)) continue;

            var target = state.Transitions.FirstOrDefault(t => t.EventName == fsmEvent.Name)?.ToState;
            if (target != null &&
                state.Transitions.Any(t => t.EventName == range.sendEvent.Name && t.ToState == target) &&
                IsOnce(component, range.sendEvent.Name, target)) {
                _fallen.Add((component.transform, component.FsmName));
            }

            return;
        }
    }

    private void OnRange(Action<Trigger2dEvent, Collider2D> orig, Trigger2dEvent self, Collider2D other) {
        PlayMakerFSM? trap = null;
        var from = "";
        try {
            from = self.Fsm.ActiveStateName;
            var fsm = self.Fsm.FsmComponent;
            if (other && ClientHeroGuard.IsLocalHero(other.gameObject) && fsm && IsOwnRange(self, fsm)) trap = fsm;
        } catch (Exception e) {
            Logger.Warn($"Could not look at a range:\n{e}");
        }

        orig(self, other);

        // Not left: it was another kind of collider, or the state does not wait for this
        if (!trap || trap!.ActiveStateName == from) return;

        try {
            var signal = self.sendEvent.Name;
            if (IsOnce(trap, signal, trap.ActiveStateName)) _fallen.Add((trap.transform, trap.FsmName));
            _report(trap, trap.FsmName + "|" + signal);
        } catch (Exception e) {
            Logger.Warn($"Could not share the fall of '{trap.name}':\n{e}");
        }
    }

    private static bool IsOwnRange(Trigger2dEvent action, PlayMakerFSM fsm) {
        if (action.trigger != Trigger2DType.OnTriggerEnter2D || action.sendEvent == null ||
            action.gameObject.OwnerOption == OwnerDefaultOption.UseOwner) return false;

        var owner = fsm.gameObject;
        var range = action.gameObject.GameObject?.Value;
        return owner && range && range != owner && range.transform.IsChildOf(owner.transform) && IsTrap(owner);
    }

    /// <summary>It can hurt, and nothing about it is an enemy or somebody to talk to.</summary>
    private static bool IsTrap(GameObject owner) =>
        owner.scene.name != "DontDestroyOnLoad" &&
        owner.GetComponentInChildren<DamageHero>(true) &&
        !owner.GetComponentInParent<HealthManager>(true) &&
        !owner.GetComponentInChildren<HealthManager>(true) &&
        !owner.GetComponentInChildren<NPCControlBase>(true) &&
        RegisterRelay.IsSyncedEntity?.Invoke(owner) != true;

    /// <summary>Whether no state that waits for the signal can be reached again after it.</summary>
    private static bool IsOnce(PlayMakerFSM fsm, string signal, string from) {
        var states = fsm.FsmStates.ToDictionary(s => s.Name);
        var seen = new HashSet<string>();
        var open = new Stack<string>();
        open.Push(from);
        while (open.Count > 0) {
            var name = open.Pop();
            if (!seen.Add(name) || !states.TryGetValue(name, out var state)) continue;
            if (state.Transitions.Any(t => t.EventName == signal)) return false;

            foreach (var transition in state.Transitions) open.Push(transition.ToState);
        }

        return true;
    }

    private void OnStalactite(
        Action<StalactiteControl, Collider2D, GameObject> orig, StalactiteControl self, Collider2D collider,
        GameObject sender
    ) {
        orig(self, collider, sender);

        // It switches the range off when it starts to fall
        if (!sender || sender.activeSelf || !collider || !ClientHeroGuard.IsLocalHero(collider.gameObject) ||
            RegisterRelay.IsSyncedEntity?.Invoke(self.gameObject) == true) return;

        RangeFallen.Add(self);
        _fallen.Add((self.transform, ""));
        _report(self, "|");
    }

    /// <summary>Another player let it fall. "not_needed" if it is already falling or gone here.</summary>
    public string Fall(string path, string fsmName, string signal) {
        if (fsmName == "") return FallStalactite(path);

        var owner = RoomSync.FindByPath<Transform>(path);
        var fsm = owner ? owner!.GetComponents<PlayMakerFSM>().FirstOrDefault(f => f.FsmName == fsmName) : null;
        if (!fsm || !fsm!.isActiveAndEnabled || !IsTrap(fsm.gameObject) ||
            fsm.FsmStates.FirstOrDefault(s => s.Name == fsm.ActiveStateName)?.Transitions
               .Any(t => t.EventName == signal) != true) return "not_needed";

        fsm.SendEvent(signal);
        if (IsOnce(fsm, signal, fsm.ActiveStateName)) _fallen.Add((fsm.transform, fsmName));
        return "played";
    }

    private string FallStalactite(string path) {
        var stalactite = RoomSync.FindByPath<StalactiteControl>(path);
        if (!stalactite || !stalactite!.isActiveAndEnabled || RoomLiveState.Get(stalactite, "fallen") is true ||
            RoomLiveState.Get(stalactite, "trigger") is not TriggerEnterEvent range || !range ||
            !range.gameObject.activeSelf || RoomLiveState.Get(stalactite, "fallDelay") is not float delay ||
            typeof(StalactiteControl).GetMethod("Fall", Members)?.Invoke(stalactite, [delay]) is not
                System.Collections.IEnumerator fall) return "not_needed";

        range.gameObject.SetActive(false);
        RangeFallen.Add(stalactite);
        stalactite.StartCoroutine(fall);
        _fallen.Add((stalactite.transform, ""));
        return "played";
    }

    /// <summary>Something that went off in this room and does not wait again.</summary>
    public void Remember(Transform? trap, string fsmName) {
        if (trap) _fallen.Add((trap!, fsmName));
    }

    /// <summary>Scene host: the answers for what fell.</summary>
    public IEnumerable<string> Answers() =>
        _fallen.Where(f => f.Trap).Select(f => $"{StateType}|{RoomSync.PathOf(f.Trap)}|{f.Fsm}").Distinct();

    /// <summary>It fell before this player came: it is gone, without the fall.</summary>
    public string Remove(string path, string fsmName) {
        var trap = RoomSync.FindByPath<Transform>(path);
        if (!trap || !trap!.gameObject.activeSelf) return "not_needed";

        trap.gameObject.SetActive(false);
        _fallen.Add((trap, fsmName));
        return "applied";
    }
}
