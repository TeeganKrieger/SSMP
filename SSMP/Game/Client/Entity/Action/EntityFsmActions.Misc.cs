// Part of SSMP. First written by contributors of the original project on its entity-sync branch,
// modified in this fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Work dated 2026-12-16 or earlier comes from the original project's entity-sync branch.
// Changes:
// 2026-12-21: CallMethodProper also replays conveyor zone, NonBouncer and ConstrainPosition calls
// 2026-12-22: Added launch of spawned wisp fireballs with the scene host's position, velocity and curve
// 2026-12-24: Added replay of SendMessageDelay; moved message parameter selection into a shared helper

using System;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;
using Object = UnityEngine.Object;
using Logger = SSMP.Logging.Logger;

// ReSharper disable UnusedMember.Local
// ReSharper disable UnusedParameter.Local
#pragma warning disable CS0618
#pragma warning disable CS8600
#pragma warning disable CS8618

namespace SSMP.Game.Client.Entity.Action;

internal static partial class EntityFsmActions {
    #region ActivateAllChildren

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(
        EntityNetworkData _,
        HutongGames.PlayMaker.Actions.ActivateAllChildren __
    ) => true;

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(
        EntityNetworkData _,
        HutongGames.PlayMaker.Actions.ActivateAllChildren action
    ) => action.OnEnter();

    #endregion

    #region SetTag

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, SetTag action) {
        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, SetTag action) {
        var gameObject = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        if (gameObject == null) {
            return;
        }

        gameObject.tag = action.tag.Value;
    }

    #endregion

    #region DestroyObject

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, DestroyObject action) {
        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, DestroyObject action) {
        var gameObject = action.gameObject.Value;
        if (gameObject == null) {
            return;
        }

        var delay = action.delay.Value;
        if (delay <= 0) {
            Object.Destroy(gameObject);
        } else {
            Object.Destroy(gameObject, delay);
        }

        if (action.detachChildren.Value) {
            gameObject.transform.DetachChildren();
        }
    }

    #endregion

    #region SetStringValue

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, SetStringValue action) {
        return action is { stringVariable: not null, stringValue: not null };
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, SetStringValue action) {
        action.stringVariable.Value = action.stringValue.Value;
    }

    #endregion

    #region GetRandomChild

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, GetRandomChild action) {
        if (!RandomActionValues.TryGetValue(action, out var queue)) {
            return false;
        }

        if (queue.Count == 0) {
            //Logger.Debug("Getting data for GetRandomChild has not enough items in queue");
            return false;
        }

        var randomIndex = (int) queue.Dequeue();
        data.Packet.Write((byte) randomIndex);

        queue.Clear();

        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, GetRandomChild action) {
        var randomIndex = data.Packet.ReadByte();

        var gameObject = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        if (gameObject == null) {
            return;
        }

        var childCount = gameObject.transform.childCount;
        if (childCount == 0) {
            return;
        }

        action.storeResult.Value = gameObject.transform.GetChild(randomIndex).gameObject;
    }

    #endregion

    #region DestroyComponent

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, DestroyComponent action) {
        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, DestroyComponent action) {
        var gameObject = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        if (gameObject == null) {
            return;
        }

        var component = gameObject.GetComponent(ReflectionUtils.GetGlobalType(action.component.Value));
        if (component == null) {
            return;
        }

        // A client-side controller body can be made kinematic, but destroying it invalidates cached references in
        // native death/corpse components. Corpse-owned bodies must remain intact for the native death lifecycle.
        if (component is Rigidbody2D rigidbody) {
            EntityInitializer.ConfigureClientRigidbody(rigidbody);
            return;
        }

        Object.Destroy(component);
    }

    #endregion

    #region AddComponent

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, AddComponent action) {
        return !action.removeOnExit.Value;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, AddComponent action) {
        var gameObject = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        if (gameObject == null) {
            return;
        }

        var component = gameObject.AddComponent(ReflectionUtils.GetGlobalType(action.component.Value));
        action.storeComponent.Value = component;
    }

    #endregion

    #region PreBuildTK2DSprites

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, PreBuildTK2DSprites action) {
        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, PreBuildTK2DSprites action) {
        var gameObject = action.gameObject.Value;
        if (gameObject == null) {
            return;
        }

        var sprites = action.useChildren
            ? gameObject.GetComponentsInChildren<tk2dSprite>(true)
            : gameObject.GetComponents<tk2dSprite>();

        foreach (var sprite in sprites) {
            sprite.ForceBuild();
        }
    }

    #endregion

    #region CallMethodProper

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, CallMethodProper action) {
        //Logger.Debug($"Getting network data for CallMethodProper: {action.Fsm.GameObject.name}, {action.Fsm.Name}");

        if (IsWispShot(action)) {
            return WriteWispShot(data, action);
        }

        return action.Fsm.GameObject.name.StartsWith("Colosseum Manager") &&
               action.Fsm.Name.Equals("Battle Control") ||
               action.Fsm.GameObject.name.StartsWith("Mantis Lord Throne") &&
               action.Fsm.Name.Equals("Mantis Throne Main") ||
               action.Fsm.GameObject.name.Equals("Radiance") &&
               action.Fsm.Name.Equals("Control") ||
               // A boss that drives a conveyor in its room (the pull of Groal's suck attack)
               action.behaviour.Value == "ConveyorZone" ||
               // What the client copy itself is: whether the local nail bounces off it, and the bounds it is held in
               action.behaviour.Value is "NonBouncer" or "ConstrainPosition";
    }

    /// <summary>
    /// The fireballs in the flame wave of Father of the Flame. Spawning one only places it on the core; this launches it.
    /// </summary>
    private static bool IsWispShot(CallMethodProper action) =>
        action.behaviour.Value == nameof(WispFireballLight) &&
        action.methodName.Value == nameof(WispFireballLight.Fire);

    /// <summary>Writes where a fireball starts, its velocity and the force that bends its path.</summary>
    private static bool WriteWispShot(EntityNetworkData data, CallMethodProper action) {
        var shot = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        if (shot == null || action.parameters.Length != 2) {
            return false;
        }

        var position = shot.transform.position;
        data.Packet.Write(position.x);
        data.Packet.Write(position.y);
        data.Packet.Write(position.z);
        foreach (var parameter in action.parameters) {
            parameter.UpdateValue();
            var vector = parameter.GetValue() is Vector2 value ? value : Vector2.zero;
            data.Packet.Write(vector.x);
            data.Packet.Write(vector.y);
        }

        return true;
    }

    /// <summary>Launches the fireball that was spawned last like the scene host's.</summary>
    private static void ApplyWispShot(EntityNetworkData? data, CallMethodProper action) {
        // Not when the state is only set up
        if (data == null) {
            return;
        }

        var position = new Vector3(data.Packet.ReadFloat(), data.Packet.ReadFloat(), data.Packet.ReadFloat());
        var velocity = new Vector2(data.Packet.ReadFloat(), data.Packet.ReadFloat());
        var curve = new Vector2(data.Packet.ReadFloat(), data.Packet.ReadFloat());

        var gameObject = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        var shot = gameObject == null ? null : gameObject.GetComponent<WispFireballLight>();
        if (shot == null) {
            TestEventLog.Log("wisp_shot_missing");
            return;
        }

        shot.transform.position = position;
        shot.Fire(velocity, curve);
        TestEventLog.Log(
            "wisp_shot_replayed",
            ("x", position.x), ("y", position.y), ("vx", velocity.x), ("vy", velocity.y),
            ("cx", curve.x), ("cy", curve.y)
        );
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, CallMethodProper action) {
        if (action.behaviour.Value == null) {
            return;
        }

        if (IsWispShot(action)) {
            ApplyWispShot(data, action);
            return;
        }

        var gameObject = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        if (gameObject == null) {
            return;
        }

        var component = gameObject.GetComponent(action.behaviour.Value) as MonoBehaviour;
        if (component == null) {
            return;
        }

        var type = component.GetType();
        var methodInfo = type.GetMethod(action.methodName.Value);
        if (methodInfo == null) {
            return;
        }

        var parameterInfo = methodInfo.GetParameters();

        object obj;
        if (parameterInfo.Length == 0) {
            obj = methodInfo.Invoke(component, null);
        } else {
            var paramArray = new object[action.parameters.Length];

            for (var i = 0; i < action.parameters.Length; i++) {
                var fsmVar = action.parameters[i];
                fsmVar.UpdateValue();
                paramArray[i] = fsmVar.GetValue();
            }

            try {
                obj = methodInfo.Invoke(component, paramArray);
            } catch (Exception e) {
                Logger.Error($"Error applying CallMethodProper:\n{e}");
                return;
            }
        }

        if (component is NonBouncer or ConstrainPosition) {
            TestEventLog.Log(
                "entity_method_replayed",
                ("component", component.GetType().Name), ("method", action.methodName.Value),
                ("object", gameObject.name)
            );
        }

        if (component is ConveyorZone) {
            TestEventLog.Log(
                "scene_signal_replayed",
                ("scene", SceneUtil.GetCurrentSceneName()), ("action", nameof(CallMethodProper)),
                ("event", action.methodName.Value), ("target", gameObject.name)
            );
        }

        if (action.storeResult.Type == VariableType.Unknown) {
            return;
        }

        action.storeResult.SetValue(obj);
    }

    #endregion

    #region SendMessage

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, SendMessage action) {
        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, SendMessage action) {
        var gameObject = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        if (gameObject == null) {
            return;
        }

        var parameter = MessageParameter(action.functionCall);

        switch (action.delivery) {
            case SendMessage.MessageType.SendMessage:
                gameObject.SendMessage(action.functionCall.FunctionName, parameter, action.options);
                break;
            case SendMessage.MessageType.SendMessageUpwards:
                gameObject.SendMessageUpwards(action.functionCall.FunctionName, parameter, action.options);
                break;
            case SendMessage.MessageType.BroadcastMessage:
                gameObject.BroadcastMessage(action.functionCall.FunctionName, parameter, action.options);
                break;
            default:
                throw new ArgumentOutOfRangeException();
        }
    }

    private static object? MessageParameter(FunctionCall call) => call.ParameterType switch {
        "Array" => call.ArrayParameter.Values,
        "Color" => call.ColorParameter.Value,
        "Enum" => call.EnumParameter.Value,
        "GameObject" => call.GameObjectParameter.Value,
        "Material" => call.MaterialParameter.Value,
        "Object" => call.ObjectParameter.Value,
        "Quaternion" => call.QuaternionParameter.Value,
        "Rect" => call.RectParamater.Value,
        "Texture" => call.TextureParameter.Value,
        "Vector2" => call.Vector2Parameter.Value,
        "Vector3" => call.Vector3Parameter.Value,
        "bool" => call.BoolParameter.Value,
        "float" => call.FloatParameter.Value,
        "int" => call.IntParameter.Value,
        "string" => call.StringParameter.Value,
        _ => null
    };

    #endregion

    #region SendMessageDelay

    /// <summary>Builds network data from the FSM action, at the time the scene host sends the message.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, SendMessageDelay action) {
        return true;
    }

    /// <summary>Applies network data to the FSM action: the delay has passed on the scene host.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData? data, SendMessageDelay action) {
        // Not for a late entrant (no data): the host may not have sent it yet
        var gameObject = data == null ? null : action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        if (gameObject == null) {
            return;
        }

        var function = action.functionCall.FunctionName;
        var parameter = MessageParameter(action.functionCall);

        switch (action.delivery) {
            case SendMessageDelay.MessageType.SendMessage:
                gameObject.SendMessage(function, parameter, action.options);
                break;
            case SendMessageDelay.MessageType.SendMessageUpwards:
                gameObject.SendMessageUpwards(function, parameter, action.options);
                break;
            case SendMessageDelay.MessageType.BroadcastMessage:
                gameObject.BroadcastMessage(function, parameter, action.options);
                break;
            default:
                throw new ArgumentOutOfRangeException();
        }

        TestEventLog.Log("delayed_message_replayed", ("object", gameObject.name), ("function", function));
    }

    #endregion

    #region EndGGBossScene

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, EndGGBossScene action) {
        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, EndGGBossScene action) {
        if (BossSceneController.Instance) {
            BossSceneController.Instance.EndBossScene();
        }
    }

    #endregion
}
