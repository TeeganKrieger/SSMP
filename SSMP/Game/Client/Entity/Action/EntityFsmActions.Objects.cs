// Part of SSMP. First written by contributors of the original project on its entity-sync branch,
// modified in this fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Work dated 2026-12-16 or earlier comes from the original project's entity-sync branch.
// Changes:
// 2026-12-20: FireAtTarget sends the scene host's resulting velocity instead of the target position
// 2026-12-21 to 2026-12-22: GetParent and GetPosition respect the original parent of a client copy
// 2026-12-22: Added BoolTestToGameObject and following of a GUID placeholder object after a boss wakes
// 2026-12-22 to 2026-12-23: Added replay of flung room pieces, using the scene host's results
// 2026-12-23: SetParent keeps a root copy unparented and notes room objects that left their folder
// 2026-12-23: Spawned homing shots go for the player chosen by the scene host

using HutongGames.PlayMaker.Actions;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using Logger = SSMP.Logging.Logger;
using UnityEngine;
using Object = UnityEngine.Object;
using Random = UnityEngine.Random;

// ReSharper disable UnusedMember.Local
// ReSharper disable UnusedParameter.Local
#pragma warning disable CS0618
#pragma warning disable CS8600
#pragma warning disable CS8618

namespace SSMP.Game.Client.Entity.Action;

internal static partial class EntityFsmActions {
    #region CreateObject

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, CreateObject action) {
        // We first check whether this action results in the spawning of an entity that is managed by the
        // system. Because if so, it would already be handled by an EntitySpawn packet instead, and this will only
        // duplicate the spawning and leave it uncontrolled. So we don't send the data at all
        if (EntitySpawnEvent?.Invoke(
                new EntitySpawnDetails {
                    Type = EntitySpawnType.FsmAction,
                    Action = action,
                    GameObject = action.storeObject.Value
                }
            ) == true) {
            //Logger.Debug($"Tried getting CreateObject network data, but spawned object is entity");
            return false;
        }

        var original = action.gameObject.Value;
        if (original == null) {
            return false;
        }

        var position = Vector3.zero;
        var euler = Vector3.zero;

        if (action.spawnPoint.Value != null) {
            position = action.spawnPoint.Value.transform.position;
            if (!action.position.IsNone) {
                position += action.position.Value;
            }

            euler = !action.rotation.IsNone ? action.rotation.Value : action.spawnPoint.Value.transform.eulerAngles;
        } else {
            if (!action.position.IsNone) {
                position = action.position.Value;
            }

            if (!action.rotation.IsNone) {
                euler = action.rotation.Value;
            }
        }

        data.Packet.Write(position.x);
        data.Packet.Write(position.y);
        data.Packet.Write(position.z);

        data.Packet.Write(euler.x);
        data.Packet.Write(euler.y);
        data.Packet.Write(euler.z);

        HomingShots.Write(data, action.storeObject.Value, action.Fsm.GameObject);
        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData? data, CreateObject action) {
        //Logger.Debug("ApplyNetworkDataFromAction CreateObject");

        Vector3 position;
        Vector3 euler;

        if (data == null) {
            position = Vector3.zero;
            euler = Vector3.zero;
            if (action.spawnPoint.Value != null) {
                position = action.spawnPoint.Value.transform.position;

                if (!action.position.IsNone) {
                    position += action.position.Value;
                }

                euler = !action.rotation.IsNone ? action.rotation.Value : action.spawnPoint.Value.transform.eulerAngles;
            } else {
                if (!action.position.IsNone) {
                    position = action.position.Value;
                }

                if (!action.rotation.IsNone) {
                    euler = action.rotation.Value;
                }
            }
        } else {
            position = new Vector3(
                data.Packet.ReadFloat(),
                data.Packet.ReadFloat(),
                data.Packet.ReadFloat()
            );
            euler = new Vector3(
                data.Packet.ReadFloat(),
                data.Packet.ReadFloat(),
                data.Packet.ReadFloat()
            );
        }

        var original = action.gameObject.Value;
        if (original == null) {
            return;
        }

        var spawnedObject = Object.Instantiate(original, position, Quaternion.Euler(euler));
        action.storeObject.Value = spawnedObject;
        if (data != null) {
            HomingShots.Read(data, spawnedObject);
        }
    }

    #endregion

    #region FireAtTarget

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, FireAtTarget action) {
        // The action finishes without doing anything if it has no target, owner or rigidbody
        if (action.target == null || action.target.Value == null) {
            return false;
        }

        var self = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        if (self == null) {
            return false;
        }

        var rigidBody = self.GetComponent<Rigidbody2D>();
        if (rigidBody == null) {
            return false;
        }

        // Send the velocity that the action just set instead of the target position: the action rolls a random
        // spread, which would differ per client if the clients computed the angle themselves
        var velocity = rigidBody.velocity;
        data.Packet.Write(velocity.x);
        data.Packet.Write(velocity.y);

        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, FireAtTarget action) {
        if (data == null) {
            return;
        }

        var velocityX = data.Packet.ReadFloat();
        var velocityY = data.Packet.ReadFloat();

        var selfGameObject = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        if (selfGameObject == null) {
            return;
        }

        var rigidBody = selfGameObject.GetComponent<Rigidbody2D>();
        if (rigidBody == null) {
            return;
        }

        rigidBody.velocity = new Vector2(velocityX, velocityY);
    }

    #endregion

    #region SetGameObject

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, SetGameObject action) {
        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, SetGameObject action) {
        action.variable.Value = action.gameObject.Value;
    }

    #endregion

    #region BoolTestToGameObject

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, BoolTestToGameObject action) {
        // The copy's own bool is not kept up, so the scene host's answer is sent
        data.Packet.Write(action.Test.Value == action.ExpectedValue.Value);
        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, BoolTestToGameObject action) {
        action.StoreResult.Value = data.Packet.ReadBool() ? action.TrueGameObject.Value : action.FalseGameObject.Value;
    }

    #endregion

    #region GetOwner

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, GetOwner action) {
        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, GetOwner action) {
        action.storeGameObject.Value = action.Owner;
    }

    #endregion

    #region GetHero

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, GetHero action) {
        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, GetHero action) {
        var heroController = HeroController.instance;
        action.storeResult.Value = heroController == null ? null : heroController.gameObject;
    }

    #endregion

    #region GetChild

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, GetChild action) {
        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, GetChild action) {
        var gameObject = action.Fsm.GetOwnerDefaultTarget(action.gameObject);

        var result = GetChild.DoGetChildByName(gameObject, action.childName.value, action.withTag.value);
        action.storeResult.Value = result;
    }

    #endregion

    #region FindChild

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, FindChild action) {
        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, FindChild action) {
        if (action.Fsm == null) {
            return;
        }

        var gameObject = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        if (gameObject == null) {
            return;
        }

        var transform = gameObject.transform.Find(action.childName.Value);
        action.storeResult.Value = transform == null ? null : transform.gameObject;
    }

    #endregion

    #region FindGameObject

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, FindGameObject action) {
        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, FindGameObject action) {
        if (action.withTag.Value == "Untagged") {
            action.store.Value = GameObject.Find(action.objectName.Value);
            return;
        }

        if (string.IsNullOrEmpty(action.objectName.Value)) {
            action.store.Value = GameObject.FindGameObjectWithTag(action.withTag.Value);
            return;
        }

        foreach (var gameObject in GameObject.FindGameObjectsWithTag(action.withTag.Value)) {
            if (gameObject.name == action.objectName.Value) {
                action.store.Value = gameObject;
                return;
            }
        }

        action.store.Value = null;
    }

    #endregion

    #region SetProperty

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, SetProperty action) {
        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, SetProperty action) {
        action.targetProperty.SetValue();
    }

    #endregion

    #region SetParent

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, SetParent action) {
        // Whether it got a parent: the copy's own variable for it may be empty
        data.Packet.Write(action.parent.Value != null);
        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, SetParent action) {
        var gameObject = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        if (gameObject == null) {
            return;
        }

        // Null: the first initialisation of the copy, which says nothing about the scene host's entity
        if (data != null) {
            var home = data.Packet.ReadBool();
            var folder = EntityInitializer.GetOriginalParent(gameObject);
            if (folder != null) Room.LeftChildren.Note(gameObject, folder, home);
        }

        var parent = action.parent.Value;
        // A client copy that was made without a parent stays so: the positions of its entity are world positions, which
        // the interpolation writes as local ones. Under a parent (a bone worm in its nest) it would show elsewhere
        var keptAtRoot = parent != null && EntityInitializer.GetOriginalParent(gameObject) != null;
        if (keptAtRoot) {
            if (action.resetLocalPosition.Value) {
                gameObject.transform.position = parent!.transform.position;
            }

            if (action.resetLocalRotation.Value) {
                gameObject.transform.rotation = parent!.transform.rotation;
            }

            TestEventLog.Log("entity_copy_kept_at_root", ("object", gameObject.name), ("parent", parent!.name));
        } else {
            gameObject.transform.parent = parent != null ? parent.transform : null;

            if (action.resetLocalPosition.Value) {
                gameObject.transform.localPosition = Vector3.zero;
            }

            if (action.resetLocalRotation.Value) {
                gameObject.transform.localRotation = Quaternion.identity;
            }
        }

        if (parent == null) {
            var fsms = gameObject.GetComponents<PlayMakerFSM>();
            foreach (var fsm in fsms) {
                if (fsm.Fsm.Name.Equals("destroy_if_gameobject_null")) {
                    Object.Destroy(fsm);

                    //Logger.Debug($"De-parented object contained \"{fsm.Fsm.Name}\" FSM, removing it");
                }
            }
        }
    }

    #endregion

    #region FindAlertRange

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, FindAlertRange action) {
        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, FindAlertRange action) {
        var fsmOwner = action.Fsm.GameObject;
        var target = action.target.GetSafe(action);

        // FindAlertRange stores a live component reference in an FSM object variable. Do not allow
        // a reference from another enemy (or a detached pooled object) to survive initialization or
        // network replay. The vanilla action is expected to search within the current FSM hierarchy.
        if (fsmOwner == null || target == null ||
            (target != fsmOwner && !target.transform.IsChildOf(fsmOwner.transform))) {
            action.storeResult.Value = null;
            return;
        }

        var resolvedRange = AlertRange.Find(target, action.childName);
        if (resolvedRange != null &&
            resolvedRange.gameObject != fsmOwner &&
            !resolvedRange.transform.IsChildOf(fsmOwner.transform)) {
            Logger.Warn(
                $"Rejected cross-instance FindAlertRange result '{resolvedRange.name}' " +
                $"for FSM '{action.Fsm.Name}' on '{fsmOwner.name}'."
            );
            resolvedRange = null;
        }

        action.storeResult.Value = resolvedRange;
    }

    #endregion

    #region GetParent

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, GetParent action) {
        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, GetParent action) {
        var gameObject = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        if (gameObject == null) {
            action.storeResult.Value = null;
            return;
        }

        var parent = gameObject.transform.parent;
        if (parent == null) {
            // Null during the first initialisation pass, see EntityInitializer.InitializeFsm
            action.storeResult.Value = data == null && !EntityInitializer.FillingReferences
                ? null
                : EntityInitializer.GetOriginalParent(gameObject);
            return;
        }

        action.storeResult.Value = parent.gameObject;
    }

    #endregion

    #region FlingObjects

    private static bool GetNetworkDataFromAction(EntityNetworkData data, FlingObjects action) =>
        WriteFlungPieces(data, action.containerObject.Value);

    private static void ApplyNetworkDataFromAction(EntityNetworkData? data, FlingObjects action) =>
        ApplyFlungPieces(data, action, action.containerObject.Value);

    private static bool GetNetworkDataFromAction(EntityNetworkData data, FlingObjectsV2 action) =>
        WriteFlungPieces(data, action.containerObject.Value);

    private static void ApplyNetworkDataFromAction(EntityNetworkData? data, FlingObjectsV2 action) =>
        ApplyFlungPieces(data, action, action.containerObject.Value);

    #endregion

    #region GetGuidReferenceHolderGameObject

    /// <summary>
    /// Builds network data from the FSM action. The boss runs its initialisation when it wakes up, and the replay of
    /// its GetParent points the copy at the placeholder again: this one must follow it.
    /// </summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, GetGuidReferenceHolderGameObject action) {
        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, GetGuidReferenceHolderGameObject action) {
        // The second initialisation pass does it itself, the first one runs without references into the room
        if (data != null) {
            EntityInitializer.FollowPlaceholder(action);
        }
    }

    #endregion

    #region GetPosition

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, GetPosition action) {
        //Logger.Debug($"Getting network data for GetPosition: {action.Fsm.GameObject.name}, {action.Fsm.Name}");

        return action.Fsm.GameObject.name.StartsWith("Colosseum Manager") && action.Fsm.Name.Equals("Battle Control");
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, GetPosition action) {
        var gameObject = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        if (gameObject == null) {
            return;
        }

        var vector3 = action.space == Space.World ? gameObject.transform.position : GetLocalPosition(gameObject);
        action.vector.Value = vector3;
        action.x.Value = vector3.x;
        action.y.Value = vector3.y;
        action.z.Value = vector3.z;
    }

    #endregion

    #region PreSpawnGameObjects

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, PreSpawnGameObjects action) {
        {
            var spawnedEntity = false;

            var arr = action.storeArray.Values;
            foreach (var t in arr) {
                var spawnedGo = (GameObject) t;

                if (EntitySpawnEvent?.Invoke(
                        new EntitySpawnDetails {
                            Type = EntitySpawnType.FsmAction,
                            Action = action,
                            GameObject = spawnedGo
                        }
                    ) == true) {
                    //Logger.Debug("Tried getting PreSpawnGameObjects network data, but spawned objects contains
                    // entity");
                    spawnedEntity = true;
                }
            }

            if (spawnedEntity) {
                return false;
            }
        }

        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, PreSpawnGameObjects action) {
        if (action.prefab.Value == null) {
            return;
        }

        if (action.storeArray.IsNone) {
            return;
        }

        if (action.spawnAmount.Value <= 0 || action.spawnAmountMultiplier.Value <= 0) {
            return;
        }

        var length = action.spawnAmount.Value * action.spawnAmountMultiplier.Value;
        action.storeArray.Resize(length);

        for (var i = 0; i < length; i++) {
            var go = Object.Instantiate(action.prefab.Value);
            go.SetActive(false);
            action.storeArray.Values[i] = go;
        }
    }

    #endregion
}
