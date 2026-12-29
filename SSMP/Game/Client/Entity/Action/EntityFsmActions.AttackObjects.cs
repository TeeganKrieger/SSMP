// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections;
using System.Runtime.CompilerServices;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;

// ReSharper disable UnusedMember.Local
// ReSharper disable UnusedParameter.Local
#pragma warning disable CS0618
#pragma warning disable CS8618

namespace SSMP.Game.Client.Entity.Action;

/// <summary>
/// Actions that place, turn and launch the attack objects of an enemy (a thrown shield or pin, a crosshair, a slash
/// aimed at a hero). Those are children or scene objects without a position sync of their own: the client copies started
/// their attack from wherever the object was last left. The scene host sends the result of the action, not its inputs,
/// which only its own FSM variables have. The entity object itself has the position, scale and velocity sync.
/// </summary>
internal static partial class EntityFsmActions {
    /// <summary>
    /// The target of the action on the scene host, or null if there is none or it is the entity object itself.
    /// </summary>
    private static GameObject? AttackObject(FsmStateAction action, FsmOwnerDefault ownerDefault) {
        var target = action.Fsm.GetOwnerDefaultTarget(ownerDefault);
        return target == null || target == action.Fsm.GameObject ? null : target;
    }

    private static void WritePosition(EntityNetworkData data, Vector3 position, bool local) {
        data.Packet.Write(local);
        data.Packet.Write(position.x);
        data.Packet.Write(position.y);
        data.Packet.Write(position.z);
    }

    /// <summary>
    /// The place of an object in its parent. The client copy of an entity has no parent, its local place is meant in
    /// the parent of the original (e.g. a boss scene that is not at the origin).
    /// </summary>
    private static void SetLocalPosition(GameObject target, Vector3 local) {
        if (OriginalParentOf(target) is { } parent) {
            target.transform.position = parent.TransformPoint(local);
        } else {
            target.transform.localPosition = local;
        }
    }

    private static Vector3 GetLocalPosition(GameObject target) =>
        OriginalParentOf(target) is { } parent
            ? parent.InverseTransformPoint(target.transform.position)
            : target.transform.localPosition;

    private static Transform? OriginalParentOf(GameObject target) {
        if (target.transform.parent != null) return null;

        var parent = EntityInitializer.GetOriginalParent(target);
        return parent != null ? parent.transform : null;
    }

    private static void ApplyPosition(EntityNetworkData? data, FsmStateAction action, FsmOwnerDefault ownerDefault) {
        // No data while initialising a client copy: nothing of the scene host to show yet
        if (data == null) {
            return;
        }

        var local = data.Packet.ReadBool();
        var position = new Vector3(data.Packet.ReadFloat(), data.Packet.ReadFloat(), data.Packet.ReadFloat());
        var target = action.Fsm.GetOwnerDefaultTarget(ownerDefault);
        if (target != null) {
            if (local) {
                SetLocalPosition(target, position);
            } else {
                target.transform.position = position;
            }
        }

        LogAttackObject(action, target);
    }

    /// <summary>
    /// The number of the latest follow of each object, to end the previous one.
    /// </summary>
    private static readonly ConditionalWeakTable<GameObject, object> Followers = new();

    /// <summary>
    /// The longest an object follows: the state that moves it ends long before.
    /// </summary>
    private const float MaxFollowTime = 10f;

    /// <summary>
    /// Keep placing the object every frame like the host's action does, for as long as both are active. A hero that is
    /// followed is the scene host's: its avatar here, which is already interpolated.
    /// </summary>
    private static void Follow(
        ushort hostId,
        FsmStateAction action,
        FsmOwnerDefault ownerDefault,
        FsmGameObject targetObject,
        FsmFloat xOffset,
        FsmFloat yOffset
    ) {
        var target = action.Fsm.GetOwnerDefaultTarget(ownerDefault);
        var source = targetObject.Value;
        if (ClientHeroGuard.IsLocalHero(source)) source = PlayerTargetRegistry.GetRemotePlayerObject(hostId);
        if (target == null || source == null || ClientHeroGuard.IsLocalHero(target)) return;

        var token = new object();
        Followers.Remove(target);
        Followers.Add(target, token);
        var copy = action.Fsm.GameObject;
        MonoBehaviourUtil.Instance.StartCoroutine(Run());

        IEnumerator Run() {
            var end = Time.time + MaxFollowTime;
            while (Time.time < end && target != null && source != null && copy != null && copy.activeInHierarchy &&
                   target.activeInHierarchy && source.activeInHierarchy &&
                   Followers.TryGetValue(target, out var latest) && latest == token) {
                var position = source.transform.position;
                if (!xOffset.IsNone) position.x += xOffset.Value;
                if (!yOffset.IsNone) position.y += yOffset.Value;
                position.z = target.transform.position.z;
                target.transform.position = position;
                yield return null;
            }
        }
    }

    private static void LogAttackObject(FsmStateAction action, GameObject? target) {
        TestEventLog.Log(
            "entity_attack_object_replayed",
            ("action", action.GetType().Name), ("state", action.State?.Name),
            ("object", action.Fsm.GameObject != null ? action.Fsm.GameObject.name : null),
            ("target", target != null ? target.name : null)
        );

        if (target != null && action.State?.Name == "Throw Rise" && target.name == "Censer Throw") {
            MonoBehaviourUtil.Instance.StartCoroutine(TraceMotion(target));
        }
    }

    /// <summary>
    /// How an attack object of a copy moves for the next two seconds, and what on it could move it: Last Judge's far
    /// throw looked choppy to the other players, and nothing yet says why.
    /// </summary>
    private static IEnumerator TraceMotion(GameObject target) {
        var end = Time.time + 2f;
        var last = target.transform.position;
        int frames = 0, moved = 0;
        var largest = 0f;
        while (Time.time < end && target != null) {
            yield return null;
            if (target == null) break;

            var position = target.transform.position;
            var step = Vector3.Distance(position, last);
            frames++;
            if (step > 0.001f) moved++;
            largest = Mathf.Max(largest, step);
            last = position;
        }

        if (target == null) yield break;

        TestEventLog.Log(
            "entity_attack_object_motion", ("target", target.name), ("frames", frames), ("framesMoved", moved),
            ("largestStep", largest),
            ("components", string.Join(",", System.Linq.Enumerable.Select(
                target.GetComponents<UnityEngine.Component>(), c => c.GetType().Name)))
        );
    }

    #region Translate

    /// <summary>The longest a sweeping emitter is moved: the state that moves it ends long before.</summary>
    private const float MaxSweepSeconds = 10f;

    /// <summary>
    /// Only the sweep of a particle emitter beside the entity: Last Judge's stomp sends two of them out of the room,
    /// where they go on for good. Left in place on a copy, they puffed at the boss for the rest of the fight. What has
    /// a position of its own sync is not moved here.
    /// </summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, Translate action) {
        var target = action.everyFrame ? AttackObject(action, action.gameObject) : null;
        return target != null && target.GetComponent<ParticleSystem>() != null;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData? data, Translate action) {
        var target = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        // No data while initialising a client copy: the state is not running
        if (data == null || target == null) return;

        var move = action.vector.IsNone
            ? new Vector3(action.x.Value, action.y.Value, action.z.Value)
            : action.vector.Value;
        if (!action.x.IsNone) move.x = action.x.Value;
        if (!action.y.IsNone) move.y = action.y.Value;
        if (!action.z.IsNone) move.z = action.z.Value;

        var ended = false;
        TrackEffect(action, true, MaxSweepSeconds, _ => ended = true);
        MonoBehaviourUtil.Instance.StartCoroutine(Run());
        LogAttackObject(action, target);

        IEnumerator Run() {
            while (!ended && target != null) {
                target.transform.Translate(action.perSecond ? move * Time.deltaTime : move, action.space);
                yield return null;
            }
        }
    }

    #endregion

    #region SetPosition2D

    private static bool GetNetworkDataFromAction(EntityNetworkData data, SetPosition2D action) {
        var target = AttackObject(action, action.GameObject);
        if (target == null) {
            return false;
        }

        var local = action.Space == Space.Self;
        var position = local ? target.transform.localPosition : target.transform.position;
        if (action.UsingVector()) {
            position.x = action.Vector.Value.x;
            position.y = action.Vector.Value.y;
        } else {
            if (!action.X.IsNone) position.x = action.X.Value;
            if (!action.Y.IsNone) position.y = action.Y.Value;
        }

        WritePosition(data, position, local);
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData? data, SetPosition2D action) =>
        ApplyPosition(data, action, action.GameObject);

    #endregion

    #region SetPosition2d

    private static bool GetNetworkDataFromAction(EntityNetworkData data, SetPosition2d action) {
        var target = AttackObject(action, action.gameObject);
        if (target == null) {
            return false;
        }

        var local = action.space == Space.Self;
        var position = local ? target.transform.localPosition : target.transform.position;
        if (!action.vector.IsNone) {
            position.x = action.vector.Value.x;
            position.y = action.vector.Value.y;
        }

        if (!action.x.IsNone) position.x = action.x.Value;
        if (!action.y.IsNone) position.y = action.y.Value;

        WritePosition(data, position, local);
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData? data, SetPosition2d action) =>
        ApplyPosition(data, action, action.gameObject);

    #endregion

    #region SetPositionToObject

    private static bool GetNetworkDataFromAction(EntityNetworkData data, SetPositionToObject action) {
        var target = AttackObject(action, action.gameObject);
        if (target == null || action.targetObject.IsNone || action.targetObject.Value == null) {
            return false;
        }

        // The action has run: the target is where it put it
        WritePosition(data, target.transform.position, false);
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData? data, SetPositionToObject action) {
        ApplyPosition(data, action, action.gameObject);
        if (data != null && action.everyFrame) {
            Follow(data.SenderId, action, action.gameObject, action.targetObject, action.xOffset, action.yOffset);
        }
    }

    #endregion

    #region SetPositionToObject2D

    private static bool GetNetworkDataFromAction(EntityNetworkData data, SetPositionToObject2D action) {
        var target = AttackObject(action, action.gameObject);
        if (target == null || action.targetObject.IsNone || action.targetObject.Value == null) {
            return false;
        }

        WritePosition(data, target.transform.position, false);
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData? data, SetPositionToObject2D action) {
        ApplyPosition(data, action, action.gameObject);
        if (data != null && action.everyFrame) {
            Follow(data.SenderId, action, action.gameObject, action.targetObject, action.xOffset, action.yOffset);
        }
    }

    #endregion

    #region SetPositionToObjectDelay

    private static bool GetNetworkDataFromAction(EntityNetworkData data, SetPositionToObjectDelay action) =>
        AttackObject(action, action.gameObject) != null && !action.targetObject.IsNone &&
        action.targetObject.Value != null;

    private static void ApplyNetworkDataFromAction(EntityNetworkData? data, SetPositionToObjectDelay action) {
        var delay = action.delay.Value;

        IEnumerator Run() {
            yield return new WaitForSeconds(delay);

            var target = action.Fsm == null ? null : AttackObject(action, action.gameObject);
            var to = action.targetObject.Value;
            if (target == null || to == null) yield break;

            var position = to.transform.position;
            if (!action.xOffset.IsNone) position.x += action.xOffset.Value;
            if (!action.yOffset.IsNone) position.y += action.yOffset.Value;
            if (!action.zOffset.IsNone) position.z += action.zOffset.Value;
            if (!action.overrideZ.IsNone) position.z = action.overrideZ.Value;
            target.transform.position = position;
        }

        MonoBehaviourUtil.Instance.StartCoroutine(Run());
    }

    #endregion

    #region SetBoxCollider2DSize

    // The boss changes the size of its own body hitbox in some attacks, there is no component sync for that
    private static bool GetNetworkDataFromAction(EntityNetworkData data, SetBoxCollider2DSize action) {
        var target = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        return target != null && target.GetComponent<BoxCollider2D>() != null;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData? data, SetBoxCollider2DSize action) {
        var target = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        if (target != null && target.GetComponent<BoxCollider2D>() != null) {
            action.SetDimensions();
        }
    }

    #endregion

    #region ScreenFlashTrobbio

    // The white flash of the Trobbio bursts
    private static bool GetNetworkDataFromAction(EntityNetworkData data, ScreenFlashTrobbio action) => true;

    private static void ApplyNetworkDataFromAction(EntityNetworkData? data, ScreenFlashTrobbio action) {
        var gameManager = global::GameManager.instance;
        if (gameManager != null && gameManager.cameraCtrl != null) {
            gameManager.cameraCtrl.ScreenFlashBomb();
        }
    }

    #endregion

    #region MatchScaleSign

    private static bool GetNetworkDataFromAction(EntityNetworkData data, MatchScaleSign action) {
        var target = AttackObject(action, action.Target);
        if (target == null) {
            return false;
        }

        data.Packet.Write(target.transform.localScale.x);
        data.Packet.Write(target.transform.localScale.y);
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData? data, MatchScaleSign action) {
        if (data == null) {
            return;
        }

        var x = data.Packet.ReadFloat();
        var y = data.Packet.ReadFloat();
        var target = action.Fsm.GetOwnerDefaultTarget(action.Target);
        if (target != null) {
            target.transform.localScale = new Vector3(x, y, target.transform.localScale.z);
        }

        LogAttackObject(action, target);
    }

    #endregion

    #region Launching

    private static bool WriteVelocity(EntityNetworkData data, GameObject? target) {
        var body = target != null ? target.GetComponent<Rigidbody2D>() : null;
        if (body == null) {
            return false;
        }

        data.Packet.Write(body.linearVelocity.x);
        data.Packet.Write(body.linearVelocity.y);
        return true;
    }

    private static void ApplyVelocity(EntityNetworkData? data, FsmStateAction action, FsmOwnerDefault ownerDefault) {
        if (data == null) {
            return;
        }

        var velocity = new Vector2(data.Packet.ReadFloat(), data.Packet.ReadFloat());
        var target = action.Fsm.GetOwnerDefaultTarget(ownerDefault);
        if (target != null && target.TryGetComponent<Rigidbody2D>(out var body)) {
            body.linearVelocity = velocity;
        }

        LogAttackObject(action, target);
    }

    private static bool GetNetworkDataFromAction(EntityNetworkData data, SetVelocityByScale action) =>
        WriteVelocity(data, AttackObject(action, action.gameObject));

    private static void ApplyNetworkDataFromAction(EntityNetworkData? data, SetVelocityByScale action) =>
        ApplyVelocity(data, action, action.gameObject);

    // The speed and angle are rolled inside the action
    private static bool GetNetworkDataFromAction(EntityNetworkData data, FlingObject action) =>
        WriteVelocity(data, AttackObject(action, action.flungObject));

    private static void ApplyNetworkDataFromAction(EntityNetworkData? data, FlingObject action) =>
        ApplyVelocity(data, action, action.flungObject);

    private static bool GetNetworkDataFromAction(EntityNetworkData data, AddForce2d action) {
        if (AttackObject(action, action.gameObject) == null) {
            return false;
        }

        // The force only changes the velocity with the next physics step, so the force itself is sent
        var force = action.vector.IsNone ? new Vector2(action.x.Value, action.y.Value) : action.vector.Value;
        if (!action.vector3.IsNone) force = action.vector3.Value;
        if (!action.x.IsNone) force.x = action.x.Value;
        if (!action.y.IsNone) force.y = action.y.Value;

        data.Packet.Write(force.x);
        data.Packet.Write(force.y);
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData? data, AddForce2d action) {
        if (data == null) {
            return;
        }

        var force = new Vector2(data.Packet.ReadFloat(), data.Packet.ReadFloat());
        var target = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        if (target != null && target.TryGetComponent<Rigidbody2D>(out var body)) {
            body.AddForce(force, action.forceMode);
        }

        LogAttackObject(action, target);
    }

    #endregion

    #region Object references

    // Without these the variables of a client copy stay empty, and every later replay that uses them does nothing

    private static bool GetNetworkDataFromAction(EntityNetworkData data, FindNamedChild action) => true;

    private static void ApplyNetworkDataFromAction(EntityNetworkData? data, FindNamedChild action) {
        // Not in the first initialisation pass: with these set, its SetParent actions would start to take the copy apart
        if (data == null && !EntityInitializer.FillingReferences) {
            return;
        }

        var parent = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        if (parent == null) {
            return;
        }

        // Not found: the child was unparented since (initialisation ran before), keep the reference we have
        var child = parent.transform.Find(action.storeResult.Name);
        if (child != null) {
            action.storeResult.Value = child.gameObject;
        }
    }

    private static bool GetNetworkDataFromAction(EntityNetworkData data, SetGameObjectSelf action) => true;

    private static void ApplyNetworkDataFromAction(EntityNetworkData? data, SetGameObjectSelf action) {
        var target = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        if (target != null) {
            action.variable.Value = target;
        }
    }

    #endregion
}
