// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;

// ReSharper disable UnusedMember.Local
// ReSharper disable UnusedParameter.Local

namespace SSMP.Game.Client.Entity.Action;

/// <summary>
/// Actions that choose at random where an attack goes or which object makes it. The scene host's result is sent, so
/// that a client is not hit by something it sees elsewhere.
/// </summary>
internal static partial class EntityFsmActions {
    /// <summary>
    /// Maximum number of flung pieces that is sent for one action.
    /// </summary>
    private const int MaxFlungPieces = 64;

    #region Picks from arrays

    private static bool GetNetworkDataFromAction(EntityNetworkData data, ArrayGetRandom action) {
        if (action.storeValue.IsNone || action.index == null) {
            return false;
        }

        data.Packet.Write((ushort) action.index.Value);
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData? data, ArrayGetRandom action) {
        if (data == null || data.Packet.Remaining < sizeof(ushort)) {
            return;
        }

        var index = data.Packet.ReadUShort();
        if (action.storeValue.IsNone || index >= action.array.Length) {
            return;
        }

        if (action.index != null) {
            action.index.Value = index;
        }

        action.storeValue.SetValue(action.array.Get(index));
        LogRandomPlacement(action, $"index {index}");
    }

    private static bool GetNetworkDataFromAction(EntityNetworkData data, ArrayListGetRandom action) {
        if (action.randomIndex == null) {
            return false;
        }

        data.Packet.Write((ushort) action.randomIndex.Value);
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData? data, ArrayListGetRandom action) {
        if (data == null || data.Packet.Remaining < sizeof(ushort)) {
            return;
        }

        var index = data.Packet.ReadUShort();
        var target = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        if (target == null) {
            return;
        }

        foreach (var proxy in target.GetComponents<PlayMakerArrayListProxy>()) {
            var reference = action.reference?.Value;
            if (!string.IsNullOrEmpty(reference) && proxy.referenceName != reference) {
                continue;
            }

            if (proxy.arrayList == null || index >= proxy.arrayList.Count) {
                return;
            }

            if (action.randomIndex != null) {
                action.randomIndex.Value = index;
            }

            PlayMakerUtils.ApplyValueToFsmVar(action.Fsm, action.randomItem, proxy.arrayList[index]);
            LogRandomPlacement(action, $"index {index}");
            return;
        }
    }

    #endregion

    #region Random rotation and offset

    private static bool GetNetworkDataFromAction(EntityNetworkData data, SetRandomRotation action) {
        var target = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        if (target == null || IsObjectInRegistry(target)) {
            return false;
        }

        WriteVector(data, target.transform.localEulerAngles);
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData? data, SetRandomRotation action) {
        if (data == null) {
            return;
        }

        var euler = ReadVector(data);
        var target = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        if (target == null) {
            return;
        }

        target.transform.localEulerAngles = euler;
        LogRandomPlacement(action, $"angle {euler.z:F0}");
    }

    private static bool GetNetworkDataFromAction(EntityNetworkData data, TranslateRandom action) {
        var target = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        if (target == null || IsObjectInRegistry(target)) {
            return false;
        }

        WriteVector(data, target.transform.position);
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData? data, TranslateRandom action) {
        if (data == null) {
            return;
        }

        var position = ReadVector(data);
        var target = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        if (target == null) {
            return;
        }

        target.transform.position = position;
        LogRandomPlacement(action, $"at {position.x:F1},{position.y:F1}");
    }

    private static void WriteVector(EntityNetworkData data, Vector3 value) {
        data.Packet.Write(value.x);
        data.Packet.Write(value.y);
        data.Packet.Write(value.z);
    }

    private static Vector3 ReadVector(EntityNetworkData data) =>
        new(data.Packet.ReadFloat(), data.Packet.ReadFloat(), data.Packet.ReadFloat());

    #endregion

    #region Flung pieces

    /// <summary>
    /// Writes where the pieces of a container were put and how fast they were flung, by their index in it.
    /// </summary>
    private static bool WriteFlungPieces(EntityNetworkData data, GameObject? container) {
        if (container == null) {
            return false;
        }

        var parent = container.transform;
        var count = 0;
        for (var i = 0; i < parent.childCount && count < MaxFlungPieces; i++) {
            if (IsFlungPiece(parent.GetChild(i), out _)) {
                count++;
            }
        }

        data.Packet.Write((byte) count);
        for (var i = 0; i < parent.childCount && count > 0; i++) {
            var piece = parent.GetChild(i);
            if (!IsFlungPiece(piece, out var body)) {
                continue;
            }

            data.Packet.Write((ushort) i);
            WriteVector(data, piece.position);
            data.Packet.Write(body!.linearVelocity.x);
            data.Packet.Write(body.linearVelocity.y);
            count--;
        }

        return true;
    }

    /// <summary>
    /// What is flung is loose debris that nothing syncs (the pieces of The Unravelled), so it gets the physics back that
    /// the client copy of an enemy does not have, with the start that the scene host rolled.
    /// </summary>
    private static void ApplyFlungPieces(EntityNetworkData? data, FsmStateAction action, GameObject? container) {
        if (data == null || data.Packet.Remaining < 1) {
            return;
        }

        var count = data.Packet.ReadByte();
        var applied = 0;
        for (var i = 0; i < count; i++) {
            var index = data.Packet.ReadUShort();
            var position = ReadVector(data);
            var velocity = new Vector2(data.Packet.ReadFloat(), data.Packet.ReadFloat());

            if (container == null || index >= container.transform.childCount ||
                !IsFlungPiece(container.transform.GetChild(index), out var body)) {
                continue;
            }

            EntityInitializer.RestoreClientRigidbody(body!);
            body!.transform.position = position;
            body.linearVelocity = velocity;
            applied++;
        }

        LogRandomPlacement(action, $"{applied} of {count} pieces");
    }

    private static bool IsFlungPiece(Transform piece, out Rigidbody2D? body) {
        body = piece.GetComponent<Rigidbody2D>();
        return body != null && piece.GetComponentInChildren<HealthManager>(true) == null;
    }

    #endregion

    #region Animations of children

    // Not random, but of the same kind: what a boss does to objects of its room (the ceiling tendrils of Voltvyrm)

    private static bool GetNetworkDataFromAction(EntityNetworkData data, Tk2dPlayAnimationChildren action) {
        var target = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        return target != null && !IsObjectInRegistry(target);
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData? data, Tk2dPlayAnimationChildren action) {
        var target = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        if (target == null) {
            return;
        }

        var played = 0;
        foreach (Transform child in target.transform) {
            if (child.TryGetComponent<tk2dSpriteAnimator>(out var animator)) {
                animator.Play(action.clipName.Value);
                played++;
            }
        }

        if (data != null) {
            TestEventLog.Log(
                "entity_children_animated", ("object", target.name), ("clip", action.clipName.Value),
                ("children", played)
            );
        }
    }

    #endregion

    private static void LogRandomPlacement(FsmStateAction action, string value) => TestEventLog.Log(
        "entity_random_applied", ("action", action.GetType().Name),
        ("object", action.Fsm.GameObject.name), ("state", action.State?.Name), ("value", value)
    );
}
