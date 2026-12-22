using System;
using System.Reflection;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using MonoMod.RuntimeDetour;
using SSMP.Internals;
using SSMP.Util;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client;

/// <summary>
/// Room and boss FSMs end their fight when "the hero" dies. While this player is dead but another one in the room
/// still fights (the dead scene host spectates and keeps running them), they must go on: the boss does not stop at
/// "HORNET DEATH", and a win still counts (Last Judge: his arena and corpse ask whether the hero is dead).
/// </summary>
internal partial class GamePatcher {
    private const string HeroDeathEvent = "HORNET DEATH";

    private Hook? _heroDeadStateHook;
    private Hook? _heroDeathEventHook;

    private void RegisterHeroDeathHooks() {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        try {
            _heroDeadStateHook = new Hook(
                typeof(GetHeroCState).GetMethod(nameof(GetHeroCState.OnEnter), flags), OnGetHeroCStateEnter);
            _heroDeathEventHook = new Hook(
                typeof(HutongGames.PlayMaker.Fsm).GetMethod(nameof(HutongGames.PlayMaker.Fsm.ProcessEvent), flags), OnFsmProcessEvent);
        } catch (Exception e) {
            Logger.Error($"Could not hook the hero death checks:\n{e}");
        }
    }

    private void DisposeHeroDeathHooks() {
        _heroDeadStateHook?.Dispose();
        _heroDeathEventHook?.Dispose();
        _heroDeadStateHook = _heroDeathEventHook = null;
    }

    /// <summary>
    /// Whether the local hero is dead and another player in this room is alive.
    /// </summary>
    private static bool OthersFightOn() {
        var hero = HeroController.SilentInstance;
        if (hero == null || !hero.cState.dead) {
            return false;
        }

        foreach (var player in PlayerTargetRegistry.GetTrackedPlayers()) {
            if (player != hero.gameObject && !PlayerTargetRegistry.IsPlayerDead(player)) {
                return true;
            }
        }

        return false;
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
        if (fsmEvent?.Name == HeroDeathEvent && OthersFightOn() && self.GameObject != null &&
            // Only what belongs to the room: cameras, HUD and the hero itself still learn of this death
            self.GameObject.scene.name != "DontDestroyOnLoad" &&
            self.GameObject.GetComponentInParent<HeroController>() == null) {
            // Only what would end something: an FSM with no transition for it ignores it anyway
            if (HasTransition(self, HeroDeathEvent)) {
                TestEventLog.Log(
                    "hero_death_ignored", ("object", self.GameObject.name), ("state", self.ActiveStateName));
                return;
            }
        }

        orig(self, fsmEvent!, eventData);
    }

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
