// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SSMP.Networking.Packet.Data;
using UnityEngine;

// ReSharper disable UnusedMember.Local
// ReSharper disable UnusedParameter.Local
#pragma warning disable CS0618
#pragma warning disable CS8600
#pragma warning disable CS8618

namespace SSMP.Game.Client.Entity.Action;

/// <summary>
/// Sync of the random choices of the scene host: the random actions (RandomFloat, SelectRandom..., etc.) write their
/// result to an FSM variable that later actions use (positions of spawns, timed spawners, SetFsm... and so on). The host
/// sends the result and the client writes it to the same variable of its (disabled) FSM copy, so every replayed action
/// that reads the variable sees the value of the host instead of the initial one.
/// </summary>
internal static partial class EntityFsmActions {
    /// <summary>
    /// Called from the static constructor. Nothing has to be hooked: the OnEnter hook of the entity is enough because
    /// the random actions finish their roll in OnEnter. Kept as the single place that documents this.
    /// </summary>
    private static void RegisterRandomVariableSync() {
    }

    private static bool CanSync(NamedVariable? variable) => variable != null && !variable.IsNone;

    #region Float results

    private static bool GetNetworkDataFromAction(EntityNetworkData data, RandomFloat action) =>
        WriteFloat(data, action.storeResult);

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, RandomFloat action) =>
        ReadFloat(data, action.storeResult);

    private static bool GetNetworkDataFromAction(EntityNetworkData data, RandomFloatV2 action) =>
        WriteFloat(data, action.storeResult);

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, RandomFloatV2 action) =>
        ReadFloat(data, action.storeResult);

    private static bool GetNetworkDataFromAction(EntityNetworkData data, RandomFloatEither action) =>
        WriteFloat(data, action.storeResult);

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, RandomFloatEither action) =>
        ReadFloat(data, action.storeResult);

    private static bool GetNetworkDataFromAction(EntityNetworkData data, RandomlyFlipFloat action) =>
        WriteFloat(data, action.storeResult);

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, RandomlyFlipFloat action) =>
        ReadFloat(data, action.storeResult);

    private static bool GetNetworkDataFromAction(EntityNetworkData data, FloatAddRandom action) =>
        WriteFloat(data, action.floatVariable);

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, FloatAddRandom action) =>
        ReadFloat(data, action.floatVariable);

    private static bool GetNetworkDataFromAction(EntityNetworkData data, SelectRandomFloat action) =>
        WriteFloat(data, action.storeFloat);

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, SelectRandomFloat action) =>
        ReadFloat(data, action.storeFloat);

    private static bool WriteFloat(EntityNetworkData data, FsmFloat? variable) {
        if (!CanSync(variable)) {
            return false;
        }

        data.Packet.Write(variable!.Value);
        return true;
    }

    private static void ReadFloat(EntityNetworkData data, FsmFloat? variable) {
        if (data == null || data.Packet.Remaining < sizeof(float)) {
            return;
        }

        var value = data.Packet.ReadFloat();
        if (CanSync(variable)) {
            variable!.Value = value;
        }
    }

    #endregion

    #region Int results

    private static bool GetNetworkDataFromAction(EntityNetworkData data, RandomInt action) =>
        WriteInt(data, action.storeResult);

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, RandomInt action) =>
        ReadInt(data, action.storeResult);

    private static bool GetNetworkDataFromAction(EntityNetworkData data, RandomlyFlipInt action) =>
        WriteInt(data, action.storeResult);

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, RandomlyFlipInt action) =>
        ReadInt(data, action.storeResult);

    private static bool GetNetworkDataFromAction(EntityNetworkData data, SelectRandomInt action) =>
        WriteInt(data, action.storeInt);

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, SelectRandomInt action) =>
        ReadInt(data, action.storeInt);

    private static bool WriteInt(EntityNetworkData data, FsmInt? variable) {
        if (!CanSync(variable)) {
            return false;
        }

        data.Packet.Write(variable!.Value);
        return true;
    }

    private static void ReadInt(EntityNetworkData data, FsmInt? variable) {
        if (data == null || data.Packet.Remaining < sizeof(int)) {
            return;
        }

        var value = data.Packet.ReadInt();
        if (CanSync(variable)) {
            variable!.Value = value;
        }
    }

    #endregion

    #region Bool results

    private static bool GetNetworkDataFromAction(EntityNetworkData data, RandomBool action) =>
        WriteBool(data, action.storeResult);

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, RandomBool action) =>
        ReadBool(data, action.storeResult);

    private static bool GetNetworkDataFromAction(EntityNetworkData data, RandomBoolPercent action) =>
        WriteBool(data, action.storeResult);

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, RandomBoolPercent action) =>
        ReadBool(data, action.storeResult);

    private static bool WriteBool(EntityNetworkData data, FsmBool? variable) {
        if (!CanSync(variable)) {
            return false;
        }

        data.Packet.Write(variable!.Value);
        return true;
    }

    private static void ReadBool(EntityNetworkData data, FsmBool? variable) {
        if (data == null || data.Packet.Remaining < 1) {
            return;
        }

        var value = data.Packet.ReadBool();
        if (CanSync(variable)) {
            variable!.Value = value;
        }
    }

    #endregion

    #region String results

    private static bool GetNetworkDataFromAction(EntityNetworkData data, SelectRandomString action) {
        if (!CanSync(action.storeString)) {
            return false;
        }

        data.Packet.Write(action.storeString.Value ?? string.Empty);
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, SelectRandomString action) {
        if (data == null || data.Packet.Remaining < 1) {
            return;
        }

        var value = data.Packet.ReadString();
        if (CanSync(action.storeString)) {
            action.storeString.Value = value;
        }
    }

    #endregion

    #region Vector results

    private static bool GetNetworkDataFromAction(EntityNetworkData data, RandomVector2 action) =>
        WriteVector2(data, action.StoreResult);

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, RandomVector2 action) =>
        ReadVector2(data, action.StoreResult);

    private static bool GetNetworkDataFromAction(EntityNetworkData data, SelectRandomVector2 action) =>
        WriteVector2(data, action.storeVector2);

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, SelectRandomVector2 action) =>
        ReadVector2(data, action.storeVector2);

    private static bool GetNetworkDataFromAction(EntityNetworkData data, RandomVector3 action) =>
        WriteVector3(data, action.StoreResult);

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, RandomVector3 action) =>
        ReadVector3(data, action.StoreResult);

    private static bool GetNetworkDataFromAction(EntityNetworkData data, SelectRandomVector3 action) =>
        WriteVector3(data, action.storeVector3);

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, SelectRandomVector3 action) =>
        ReadVector3(data, action.storeVector3);

    private static bool WriteVector2(EntityNetworkData data, FsmVector2? variable) {
        if (!CanSync(variable)) {
            return false;
        }

        var value = variable!.Value;
        data.Packet.Write(value.x);
        data.Packet.Write(value.y);
        return true;
    }

    private static void ReadVector2(EntityNetworkData data, FsmVector2? variable) {
        if (data == null || data.Packet.Remaining < 2 * sizeof(float)) {
            return;
        }

        var value = new Vector2(data.Packet.ReadFloat(), data.Packet.ReadFloat());
        if (CanSync(variable)) {
            variable!.Value = value;
        }
    }

    private static bool WriteVector3(EntityNetworkData data, FsmVector3? variable) {
        if (!CanSync(variable)) {
            return false;
        }

        var value = variable!.Value;
        data.Packet.Write(value.x);
        data.Packet.Write(value.y);
        data.Packet.Write(value.z);
        return true;
    }

    private static void ReadVector3(EntityNetworkData data, FsmVector3? variable) {
        if (data == null || data.Packet.Remaining < 3 * sizeof(float)) {
            return;
        }

        var value = new Vector3(data.Packet.ReadFloat(), data.Packet.ReadFloat(), data.Packet.ReadFloat());
        if (CanSync(variable)) {
            variable!.Value = value;
        }
    }

    #endregion

    #region GameObject results (sent as the index into the action's own list)

    private static bool GetNetworkDataFromAction(EntityNetworkData data, SelectRandomGameObject action) =>
        WriteGameObjectIndex(data, action.gameObjects, action.storeGameObject);

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, SelectRandomGameObject action) =>
        ReadGameObjectIndex(data, action.gameObjects, action.storeGameObject);

    private static bool GetNetworkDataFromAction(EntityNetworkData data, SelectRandomGameObjectV2 action) =>
        WriteGameObjectIndex(data, action.gameObjects, action.storeGameObject);

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, SelectRandomGameObjectV2 action) =>
        ReadGameObjectIndex(data, action.gameObjects, action.storeGameObject);

    private static bool GetNetworkDataFromAction(EntityNetworkData data, SelectRandomGameObjectFair action) {
        if (!CanSync(action.StoreGameObject) || action.GameObjects == null) {
            return false;
        }

        var chosen = action.StoreGameObject.Value;
        for (var i = 0; i < action.GameObjects.Length; i++) {
            if (action.GameObjects[i].GameObject == chosen) {
                data.Packet.Write((byte) i);
                return true;
            }
        }

        return false;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData data, SelectRandomGameObjectFair action) {
        if (data == null || data.Packet.Remaining < 1) {
            return;
        }

        var index = data.Packet.ReadByte();
        if (CanSync(action.StoreGameObject) && action.GameObjects != null && index < action.GameObjects.Length) {
            action.StoreGameObject.Value = action.GameObjects[index].GameObject;
        }
    }

    private static bool WriteGameObjectIndex(
        EntityNetworkData data,
        FsmGameObject[]? gameObjects,
        FsmGameObject? store
    ) {
        if (!CanSync(store) || gameObjects == null) {
            return false;
        }

        var chosen = store!.Value;
        for (var i = 0; i < gameObjects.Length; i++) {
            if (gameObjects[i].Value == chosen) {
                data.Packet.Write((byte) i);
                return true;
            }
        }

        return false;
    }

    private static void ReadGameObjectIndex(
        EntityNetworkData data,
        FsmGameObject[]? gameObjects,
        FsmGameObject? store
    ) {
        if (data == null || data.Packet.Remaining < 1) {
            return;
        }

        var index = data.Packet.ReadByte();
        if (CanSync(store) && gameObjects != null && index < gameObjects.Length) {
            store!.Value = gameObjects[index].Value;
        }
    }

    #endregion
}
