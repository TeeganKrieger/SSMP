// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using MonoMod.RuntimeDetour;
using SSMP.Internals;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client;

/// <summary>
/// Room and boss FSMs end their fight when "the hero" dies. While this player is dead but another one in the room
/// still fights (the dead scene host spectates and keeps running them), they must go on: the boss does not stop at
/// "HORNET DEATH", and a win still counts (Last Judge: his arena and corpse ask whether the hero is dead).
/// The game announces a death with the register event "HERO DEATH" BEFORE the hero counts as dead, and an
/// <see cref="EventRegister"/> can then set a flag on a boss FSM ("Hornet Dead") that its choice states read later.
/// </summary>
internal partial class GamePatcher {
    private const string HeroDeathEvent = "HORNET DEATH";

    private const string HeroDeathRegisterEvent = "HERO DEATH";

    /// <summary>Names of states and flags that mean "the player is dead", for example "Hornet Dead".</summary>
    internal static readonly Regex HeroDeadName = new(
        @"(hornet|hero)\s*(is\s*)?(dead|death|defeated)", RegexOptions.IgnoreCase | RegexOptions.Compiled
    );

    private static readonly FieldInfo? RegisterTargetField =
        typeof(EventRegister).GetField("targetFsm", BindingFlags.Instance | BindingFlags.NonPublic);

    private static readonly FieldInfo? RegisterBoolField =
        typeof(EventRegister).GetField("setFsmBool", BindingFlags.Instance | BindingFlags.NonPublic);

    /// <summary>Whether the hero death register event is being delivered right now.</summary>
    private static bool _heroDying;

    private Hook? _heroDeadEventHook;
    private Hook? _heroDeathRegisterHook;
    private Hook? _heroDeadStateHook;
    private Hook? _heroDeathEventHook;

    private void RegisterHeroDeathHooks() {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        try {
            _heroDeadStateHook = new Hook(
                typeof(GetHeroCState).GetMethod(nameof(GetHeroCState.OnEnter), flags), OnGetHeroCStateEnter);
            _heroDeadEventHook = new Hook(
                typeof(GetHeroCStateEvent).GetMethod("DoAction", flags), OnGetHeroCStateEvent);
            _heroDeathEventHook = new Hook(
                typeof(HutongGames.PlayMaker.Fsm).GetMethod(nameof(HutongGames.PlayMaker.Fsm.ProcessEvent), flags), OnFsmProcessEvent);
            _heroDeathRegisterHook = new Hook(
                typeof(EventRegister).GetMethod(nameof(EventRegister.ReceiveEvent), flags), OnEventRegisterReceive);
        } catch (Exception e) {
            Logger.Error($"Could not hook the hero death checks:\n{e}");
        }
    }

    private void DisposeHeroDeathHooks() {
        _heroDeadStateHook?.Dispose();
        _heroDeadEventHook?.Dispose();
        _heroDeadEventHook = null;
        _heroDeathEventHook?.Dispose();
        _heroDeathRegisterHook?.Dispose();
        _heroDeadStateHook = _heroDeathEventHook = _heroDeathRegisterHook = null;
    }

    /// <summary>
    /// Whether the local hero is dead and another player in this room is alive.
    /// </summary>
    private static bool OthersFightOn() {
        var hero = HeroController.SilentInstance;
        if (hero == null || (!hero.cState.dead && !_heroDying)) {
            return false;
        }

        foreach (var player in PlayerTargetRegistry.GetTrackedPlayers()) {
            if (player != hero.gameObject && !PlayerTargetRegistry.IsPlayerDead(player)) {
                return true;
            }
        }

        return false;
    }

    private static void OnEventRegisterReceive(Action<EventRegister> orig, EventRegister self) {
        if (self.SubscribedEvent != HeroDeathRegisterEvent) {
            orig(self);
            return;
        }

        var wasDying = _heroDying;
        _heroDying = true;
        try {
            var target = RegisterTargetField?.GetValue(self) as PlayMakerFSM;
            var boolName = RegisterBoolField?.GetValue(self) as string;
            var flag = target != null && !string.IsNullOrEmpty(boolName) && HeroDeadName.IsMatch(boolName) &&
                       IsRoomObject(target.gameObject) && OthersFightOn()
                ? target.FsmVariables.FindFsmBool(boolName)
                : null;
            var previous = flag?.Value ?? false;

            orig(self);

            if (flag != null && flag.Value != previous) {
                flag.Value = previous;
                TestEventLog.Log(
                    "hero_death_ignored", ("object", target!.gameObject.name), ("state", target.ActiveStateName),
                    ("flag", boolName));
            }
        } finally {
            _heroDying = wasDying;
        }
    }

    /// <summary>Whether this belongs to the room: cameras, HUD and the hero itself still learn of this death.</summary>
    private static bool IsRoomObject(GameObject? gameObject) =>
        gameObject != null && gameObject.scene.name != "DontDestroyOnLoad" &&
        gameObject.GetComponentInParent<HeroController>() == null;

    /// <summary>
    /// The same question asked as an event ("Death Checker: Notify Parent" cancels the death of the Conchflies when the
    /// hero is dead).
    /// </summary>
    private static void OnGetHeroCStateEvent(Action<GetHeroCStateEvent> orig, GetHeroCStateEvent self) {
        if (self.VariableName.Value != "dead" || !OthersFightOn()) {
            orig(self);
            return;
        }

        if (!self.StoreValue.IsNone) {
            self.StoreValue.Value = false;
        }

        TestEventLog.Log(
            "hero_death_ignored", ("object", self.Fsm.GameObject.name), ("state", self.State.Name));
        self.Fsm.Event(self.FalseEvent);
    }

    private static void OnGetHeroCStateEnter(Action<GetHeroCState> orig, GetHeroCState self) {
        orig(self);

        if (self.VariableName.Value != "dead" || !self.StoreValue.Value || !OthersFightOn()) {
            return;
        }

        self.StoreValue.Value = false;
        TestEventLog.Log(
            "hero_death_ignored", ("object", self.Fsm.GameObject.name), ("state", self.State.Name));
    }

    private static void OnFsmProcessEvent(
        Action<HutongGames.PlayMaker.Fsm, FsmEvent, FsmEventData> orig,
        HutongGames.PlayMaker.Fsm self,
        FsmEvent fsmEvent,
        FsmEventData eventData
    ) {
        if (fsmEvent != null && (fsmEvent.Name == HeroDeathEvent || _heroDying) && OthersFightOn() &&
            IsRoomObject(self.GameObject)) {
            // Only what would end something: an FSM with no transition for it ignores it anyway. A register can
            // send the death under another name: then only a transition into a "player is dead" state is held back
            if (fsmEvent.Name == HeroDeathEvent
                    ? HasTransition(self, HeroDeathEvent)
                    : LeadsToHeroDeadState(self, fsmEvent.Name)) {
                TestEventLog.Log(
                    "hero_death_ignored", ("object", self.GameObject.name), ("state", self.ActiveStateName));
                return;
            }
        }

        orig(self, fsmEvent!, eventData);
    }

    private static bool LeadsToHeroDeadState(HutongGames.PlayMaker.Fsm fsm, string eventName) =>
        (fsm.ActiveState?.Transitions ?? []).Concat(fsm.GlobalTransitions)
        .Any(t => t.EventName == eventName && HeroDeadName.IsMatch(t.ToState ?? ""));

    private static bool HasTransition(HutongGames.PlayMaker.Fsm fsm, string eventName) {
        foreach (var transition in fsm.ActiveState?.Transitions ?? []) {
            if (transition.EventName == eventName) {
                return true;
            }
        }

        foreach (var transition in fsm.GlobalTransitions) {
            if (transition.EventName == eventName) {
                return true;
            }
        }

        return false;
    }
}
