// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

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
/// Gives the signals of <see cref="StartSignals"/> that the local player's room sends to the scene host.
/// </summary>
internal class StartSignalSync {
    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private readonly Action<int> _send;
    private readonly List<Hook> _hooks = [];

    /// <param name="send">Sends the signal with this index to the scene host, if this player is not it.</param>
    public StartSignalSync(Action<int> send) => _send = send;

    public void RegisterHooks() {
        try {
            _hooks.Add(new Hook(typeof(SendEventToRegister).GetMethod("OnEnter", Members), OnRegister));
            _hooks.Add(new Hook(typeof(SendEventByName).GetMethod("OnEnter", Members), OnEventByName));
        } catch (Exception e) {
            Logger.Warn($"Could not hook the start signals: {e.Message}");
        }
    }

    public void DeregisterHooks() {
        foreach (var hook in _hooks) hook.Dispose();
        _hooks.Clear();
    }

    private void OnRegister(Action<SendEventToRegister> orig, SendEventToRegister self) {
        Report(self, self.eventName?.Value, false);
        orig(self);
    }

    private void OnEventByName(Action<SendEventByName> orig, SendEventByName self) {
        Report(self, self.sendEvent?.Value, true);
        orig(self);
    }

    private void Report(FsmStateAction action, string? signal, bool toObject) {
        for (var i = 0; i < StartSignals.All.Length; i++) {
            var start = StartSignals.All[i];
            if (start.Signal != signal || start.Target != null != toObject || !action.Owner ||
                action.Owner.name != start.Object || action.Fsm.Name != start.Fsm ||
                !action.Owner.scene.name.StartsWith(start.Scene, StringComparison.Ordinal)) continue;

            TestEventLog.Log("start_signal_local", ("scene", start.Scene), ("signal", start.Signal));
            _send(i);
        }
    }

    /// <summary>Scene host: another player's room set off a boss.</summary>
    public void Apply(int index) {
        if (index < 0 || index >= StartSignals.All.Length) return;

        var start = StartSignals.All[index];
        var room = SceneUtil.GetCurrentSceneName();
        if (room != start.Scene) return;

        // The own room FSM tells whether the boss still waits; it is not moved
        var fsm = Object.FindObjectsByType<PlayMakerFSM>(FindObjectsSortMode.None).FirstOrDefault(f =>
            f.name == start.Object && f.FsmName == start.Fsm &&
            f.gameObject.scene.name.StartsWith(room, StringComparison.Ordinal));
        var how = "sent";
        if (!fsm || !start.Waiting.Contains(fsm!.ActiveStateName)) {
            how = "not_waiting";
        } else if (start.Target == null) {
            EventRegister.SendEvent(start.Signal);
        } else {
            var target = fsm.FsmVariables.FindFsmGameObject(start.Target)?.Value;
            var receivers = target ? target!.GetComponents<PlayMakerFSM>() : [];
            foreach (var receiver in receivers) receiver.SendEvent(start.Signal);
            if (receivers.Length == 0) how = "no_receiver";
        }

        TestEventLog.Log(
            "start_signal_applied", ("scene", room), ("signal", start.Signal), ("how", how),
            ("state", fsm ? fsm!.ActiveStateName : "")
        );
    }
}
