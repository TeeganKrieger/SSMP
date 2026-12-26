// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Entity;

/// <summary>
/// The blasts, smoke, shakes and sounds of a followed corpse whose FSM is off. A corpse with a talk or a pickup stays frozen
/// (see <see cref="CorpseFsmCheck"/>), but the same FSM makes the death's effects (Lost Garmond). For every state the
/// scene host's corpse has gone through, only the actions that are seen or heard are run here; nothing that talks, gives,
/// saves, moves the hero or sends the FSM on. The lookups of the corpse's own parts run as well: the sounds and blasts
/// are placed at them.
/// </summary>
internal class CorpseEffectReplay {
    /// <summary>Starts of the action type names that are only seen or heard.</summary>
    private static readonly string[] EffectPrefixes = [
        "PlayAudio", "PlayRandomAudio", "AudioPlay", "LoopAudio", "AudioStop", "FadeAudio", "SetAudio",
        "SetRandomAudioClip", "PlayParticle", "StopParticle", "DoCameraShake", "CancelCameraShake",
        "ActivateWorldRumble", "TriggerWorldRumble", "PlayVibration", "StopVibration", "Tk2dSpriteSetColor",
        "Tk2dSpriteTweenColor"
    ];

    /// <summary>The last state that was replayed, or null before the first.</summary>
    private string? _state;

    /// <summary>The actions of that state that ran, to be left with it (effects that last as long as a state).</summary>
    private readonly List<FsmStateAction> _ran = [];

    public void Clear() {
        // A shake or loop that lasts as long as its state must not outlive the corpse
        foreach (var action in _ran) {
            Run(action.OnExit, action);
        }

        _state = null;
        _ran.Clear();
    }

    /// <summary>
    /// The host's corpse is in the given state: replay the states up to it. Short ones (the explosion lasts a frame)
    /// are never reported, so the way there is taken from the transitions.
    /// </summary>
    public void Advance(PlayMakerFSM fsm, string target) {
        EntityInitializer.CheckPreProcessFsm(fsm);

        var states = fsm.FsmStates;
        var from = _state;
        var count = 0;
        if (from == null) {
            from = fsm.Fsm.StartState;
            count += Enter(fsm, from);
        }

        // Each state at most once: the way through the transitions is the shortest one
        for (var i = 0; from != target && i < states.Length; i++) {
            var step = CorpseFsmCheck.FindStepTowards(fsm, from, target);
            var next = step == null
                ? target
                : states.First(s => s.Name == from).Transitions.First(t => t.EventName == step).ToState;
            from = next;
            count += Enter(fsm, from);
        }

        _state = target;
        if (count > 0) {
            TestEventLog.Log(
                "boss_corpse_effects", ("corpse", fsm.gameObject.name), ("state", target), ("actions", count)
            );
        }
    }

    /// <summary>
    /// A sound or shake with a delay, a repeated shake and a fade run from the update of their action, which the frozen
    /// FSM does not call.
    /// </summary>
    public void Tick() {
        foreach (var action in _ran) {
            if (!action.Finished && UpdatesLater(action)) {
                Run(action.OnUpdate, action);
            }
        }
    }

    private static bool UpdatesLater(FsmStateAction action) {
        var type = action.GetType();
        return action is FadeAudio or FadeAudioV2 or Tk2dSpriteTweenColor ||
               type.Name.StartsWith("DoCameraShakeRepeating", StringComparison.Ordinal) ||
               (type.GetField("delay") ?? type.GetField("Delay"))?.GetValue(action) is FsmFloat { Value: > 0f };
    }

    private int Enter(PlayMakerFSM fsm, string name) {
        foreach (var action in _ran) {
            Run(action.OnExit, action);
        }

        _ran.Clear();

        var state = fsm.FsmStates.FirstOrDefault(s => s.Name == name);
        if (state == null) return 0;

        // Set by an action of an earlier state, which did not run
        var self = fsm.FsmVariables.FindFsmGameObject("Self");
        if (self != null && self.Value == null) self.Value = fsm.gameObject;

        foreach (var action in state.Actions) {
            if (!action.Enabled || !IsEffect(action)) continue;

            action.Init(state);
            action.Finished = false;
            Run(action.OnEnter, action);
            _ran.Add(action);
        }

        return _ran.Count;
    }

    private static void Run(System.Action call, FsmStateAction action) {
        try {
            call();
        } catch (Exception e) {
            Logger.Debug($"Could not replay {action.GetType().Name} of a corpse: {e.Message}");
        }
    }

    private static bool IsEffect(FsmStateAction action) {
        switch (action) {
            case GetOwner or GetParent or FindChild or GetChild:
                return true;
            case SpawnObjectFromGlobalPool spawn:
                return IsEffect(spawn.gameObject?.Value);
            case CreateObject create:
                return IsEffect(create.gameObject?.Value);
            // Only the camera shake
            case SendEventByName send:
                return send.eventTarget?.gameObject?.GameObject?.Name == "CameraParent";
            case SendMessage message:
                return message.functionCall?.FunctionName.StartsWith("Flash", StringComparison.Ordinal) == true;
        }

        var name = action.GetType().Name;
        return EffectPrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.Ordinal));
    }

    /// <summary>A spawned thing that is nothing to pick up, talk to or fight.</summary>
    private static bool IsEffect(GameObject? prefab) =>
        prefab != null && !CorpseFsmCheck.HasPickup(prefab) &&
        prefab.GetComponentInChildren<HealthManager>(true) == null;
}
