// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;

// ReSharper disable UnusedMember.Local
// ReSharper disable UnusedParameter.Local

namespace SSMP.Game.Client.Entity.Action;

/// <summary>
/// What an enemy tells other objects of its room: register events and events by name.
/// </summary>
internal static partial class EntityFsmActions {
    #region SendEventToRegister

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, SendEventToRegister action) {
        return WriteRegisterEvent(data, action.eventName);
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, SendEventToRegister action) {
        RelayRegisterEvent(data, action, 0f);
    }

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, SendEventToRegisterV2 action) {
        return WriteRegisterEvent(data, action.EventName);
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, SendEventToRegisterV2 action) {
        RelayRegisterEvent(data, action, 0f);
    }

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, SendEventToRegisterConditional action) {
        return action.active.Value && WriteRegisterEvent(data, action.EventName);
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, SendEventToRegisterConditional action) {
        RelayRegisterEvent(data, action, 0f);
    }

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, SendEventToRegisterDelay action) {
        return WriteRegisterEvent(data, action.EventName);
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, SendEventToRegisterDelay action) {
        RelayRegisterEvent(data, action, action.delay.Value);
    }

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, SendEventToRegisterOnExit action) {
        return WriteRegisterEvent(data, action.EventName);
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, SendEventToRegisterOnExit action) {
        RelayRegisterEvent(data, action, 0f);
    }

    private static bool WriteRegisterEvent(EntityNetworkData data, FsmString eventName) {
        // The name can be a variable, which only the scene host's FSM sets
        if (string.IsNullOrEmpty(eventName.Value)) {
            return false;
        }

        data.Packet.Write(eventName.Value);
        return true;
    }

    private static void RelayRegisterEvent(EntityNetworkData data, FsmStateAction action, float delay) {
        // Initialization (no data) sends nothing, and an enabled copy (NPCs) sends its events itself
        if (data == null || action.Fsm.FsmComponent != null && action.Fsm.FsmComponent.enabled) {
            return;
        }

        var eventName = data.Packet.ReadString();
        if (delay <= 0f) {
            RegisterRelay.Deliver(eventName);
            return;
        }

        var scene = SceneUtil.GetCurrentSceneName();
        MonoBehaviourUtil.Instance.StartCoroutine(DelayDeliver());

        IEnumerator DelayDeliver() {
            yield return new WaitForSeconds(delay);

            if (SceneUtil.GetCurrentSceneName() == scene) {
                RegisterRelay.Deliver(eventName);
            }
        }
    }

    #endregion

    #region SendEventByNameV3

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, SendEventByNameV3 action) {
        // The bool is a variable that only the scene host's FSM sets
        return !action.activeBool.IsNone && action.activeBool.Value &&
               action.eventTarget.target != FsmEventTarget.EventTarget.Self;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, SendEventByNameV3 action) {
        // Initialization has no bool from the scene host
        if (data == null) {
            return;
        }

        var scene = SceneUtil.GetCurrentSceneName();
        if (action.delay.Value < 1.0 / 1000.0) {
            Send();
        } else {
            MonoBehaviourUtil.Instance.StartCoroutine(DelayEvent());
        }

        return;

        IEnumerator DelayEvent() {
            yield return new WaitForSeconds(action.delay.Value);

            if (SceneUtil.GetCurrentSceneName() == scene && action.Fsm.GameObject != null) {
                Send();
            }
        }

        void Send() {
            var target = action.Fsm.GetOwnerDefaultTarget(action.eventTarget.gameObject);
            if (!RegisterRelay.MaySendTo(action.eventTarget, target, action.sendEvent.Value)) {
                return;
            }

            action.Fsm.Event(action.eventTarget, action.sendEvent.Value);
            TestEventLog.Log(
                "scene_signal_replayed",
                ("scene", scene), ("action", nameof(SendEventByNameV3)), ("event", action.sendEvent.Value),
                ("target", target == null ? null : target.name)
            );
        }
    }

    #endregion
}
