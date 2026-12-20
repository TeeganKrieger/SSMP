using System.Collections;
using HutongGames.PlayMaker.Actions;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;
using Random = UnityEngine.Random;

// ReSharper disable UnusedMember.Local
// ReSharper disable UnusedParameter.Local
#pragma warning disable CS0618
#pragma warning disable CS8600
#pragma warning disable CS8618

namespace SSMP.Game.Client.Entity.Action;

internal static partial class EntityFsmActions {
    #region SpawnObjectFromGlobalPool

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, SpawnObjectFromGlobalPool action) {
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
            //Logger.Debug($"Tried getting SpawnObjectFromGlobalPool network data, but spawned object is entity");
            return false;
        }

        var position = Vector3.zero;
        var euler = Vector3.zero;

        var spawnPoint = action.spawnPoint.Value;
        if (spawnPoint != null) {
            position = spawnPoint.transform.position;
            if (!action.position.IsNone) {
                position += action.position.Value;
            }

            euler = !action.rotation.IsNone ? action.rotation.Value : spawnPoint.transform.eulerAngles;
        } else {
            if (!action.position.IsNone)
                position = action.position.Value;
            if (!action.rotation.IsNone)
                euler = action.rotation.Value;
        }

        data.Packet.Write(position.x);
        data.Packet.Write(position.y);
        data.Packet.Write(position.z);

        data.Packet.Write(euler.x);
        data.Packet.Write(euler.y);
        data.Packet.Write(euler.z);

        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, SpawnObjectFromGlobalPool action) {
        if (data == null) {
            return;
        }

        var position = new Vector3(
            data.Packet.ReadFloat(),
            data.Packet.ReadFloat(),
            data.Packet.ReadFloat()
        );
        var euler = new Vector3(
            data.Packet.ReadFloat(),
            data.Packet.ReadFloat(),
            data.Packet.ReadFloat()
        );

        if (action.gameObject == null || action.gameObject.Value == null) {
            return;
        }

        var spawnedObject = action.gameObject.Value.Spawn(position, Quaternion.Euler(euler));
        action.storeObject.Value = spawnedObject;
    }

    #endregion

    #region FlingObjectsFromGlobalPool

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, FlingObjectsFromGlobalPool action) {
        // We first check whether the game object belonging to the Rigidbody2D in the action is an object that is
        // managed by the system. Because if so, it means that we have already caught its spawning in the IL hook
        // for the action and sent an EntitySpawn packet instead. So we need not also network this action separately.
        var rigidbody = action.rb2d;
        if (rigidbody != null && rigidbody.gameObject != null && IsObjectInRegistry(rigidbody.gameObject)) {
            //Logger.Debug(
            //    "Skipping getting network data for FlingObjectsFromGlobalPool, because spawned objects are managed by
            // system"
            //);
            return false;
        }

        var position = Vector3.zero;

        var spawnPoint = action.spawnPoint.Value;
        if (spawnPoint != null) {
            position = spawnPoint.transform.position;
            if (!action.position.IsNone) {
                position += action.position.Value;
            }
        } else if (!action.position.IsNone) {
            position = action.position.Value;
        }

        if (!RandomActionValues.TryGetValue(action, out var queue)) {
            return false;
        }

        if (queue.Count == 0) {
            //Logger.Debug("Getting data for FlingObjectsFromGlobalPool has not enough items in queue 1");
            return false;
        }

        data.Packet.Write(position.x);
        data.Packet.Write(position.y);
        data.Packet.Write(position.z);

        var numSpawns = (int) queue.Dequeue();
        data.Packet.Write((byte) numSpawns);

        for (var i = 0; i < numSpawns; i++) {
            if (action.originVariationX != null) {
                if (queue.Count == 0) {
                    //Logger.Debug("Getting data for FlingObjectsFromGlobalPool has not enough items in queue 2");
                    return false;
                }

                var originVariationX = (float) queue.Dequeue();
                data.Packet.Write(originVariationX);
            } else {
                data.Packet.Write(0f);
            }

            if (action.originVariationY != null) {
                if (queue.Count == 0) {
                    //Logger.Debug("Getting data for FlingObjectsFromGlobalPool has not enough items in queue 3");
                    return false;
                }

                var originVariationY = (float) queue.Dequeue();
                data.Packet.Write(originVariationY);
            } else {
                data.Packet.Write(0f);
            }

            if (queue.Count < 2) {
                //Logger.Debug("Getting data for FlingObjectsFromGlobalPool has not enough items in queue 4");
                queue.Clear();
                return false;
            }

            var speed = (float) queue.Dequeue();
            var angle = (float) queue.Dequeue();

            data.Packet.Write(speed);
            data.Packet.Write(angle);
        }

        queue.Clear();
        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, FlingObjectsFromGlobalPool action) {
        if (data == null) {
            return;
        }

        var position = new Vector3(
            data.Packet.ReadFloat(),
            data.Packet.ReadFloat(),
            data.Packet.ReadFloat()
        );

        var prefab = action.gameObject.Value;
        var numSpawns = data.Packet.ReadByte();
        for (var i = 0; i < numSpawns; i++) {
            // Always read all values of this spawn first so a skipped spawn does not shift the following ones
            var originVariationX = data.Packet.ReadFloat();
            var originVariationY = data.Packet.ReadFloat();
            var speed = data.Packet.ReadFloat();
            var angle = data.Packet.ReadFloat();

            if (prefab == null) {
                continue;
            }

            // The variation is relative to the base position for every spawn (it does not accumulate)
            var go = prefab.Spawn(
                new Vector3(position.x + originVariationX, position.y + originVariationY, position.z),
                Quaternion.Euler(Vector3.zero)
            );

            var x = speed * Mathf.Cos(angle * ((float) System.Math.PI / 180f));
            var y = speed * Mathf.Sin(angle * ((float) System.Math.PI / 180f));

            var rigidBody = go.GetComponent<Rigidbody2D>();
            if (rigidBody != null) {
                rigidBody.velocity = new Vector2(x, y);
            }

            if (!action.FSM.IsNone && !string.IsNullOrEmpty(action.FSM.Value)) {
                var fsm = FSMUtility.LocateFSM(go, action.FSM.Value);
                if (fsm != null) {
                    fsm.SendEvent(action.FSMEvent.Value);
                }
            }
        }
    }

    #endregion

    #region FlingObjectsFromGlobalPoolVel

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, FlingObjectsFromGlobalPoolVel action) {
        // We first check whether the game object belonging to the Rigidbody2D in the action is an object that is
        // managed by the system. Because if so, it means that we have already caught its spawning in the IL hook
        // for the action and sent an EntitySpawn packet instead. So we need not also network this action separately.
        var rigidbody = action.rb2d;
        if (rigidbody != null && rigidbody.gameObject != null && IsObjectInRegistry(rigidbody.gameObject)) {
            //Logger.Debug(
            //    "Skipping getting network data for FlingObjectsFromGlobalPool, because spawned objects are managed by
            // system"
            //);
            return false;
        }

        var position = Vector3.zero;

        var spawnPoint = action.spawnPoint.Value;
        if (spawnPoint != null) {
            position = spawnPoint.transform.position;
            if (!action.position.IsNone) {
                position += action.position.Value;
            }
        } else if (!action.position.IsNone) {
            position = action.position.Value;
        }

        if (!RandomActionValues.TryGetValue(action, out var queue)) {
            return false;
        }

        if (queue.Count == 0) {
            //Logger.Debug("Getting data for FlingObjectsFromGlobalPoolVel has not enough items in queue 1");
            return false;
        }

        data.Packet.Write(position.x);
        data.Packet.Write(position.y);
        data.Packet.Write(position.z);

        var numSpawns = (int) queue.Dequeue();
        data.Packet.Write((byte) numSpawns);

        for (var i = 0; i < numSpawns; i++) {
            if (action.originVariationX != null) {
                if (queue.Count == 0) {
                    //Logger.Debug("Getting data for FlingObjectsFromGlobalPoolVel has not enough items in queue 2");
                    return false;
                }

                var originVariationX = (float) queue.Dequeue();
                data.Packet.Write(originVariationX);
            } else {
                data.Packet.Write(0f);
            }

            if (action.originVariationY != null) {
                if (queue.Count == 0) {
                    //Logger.Debug("Getting data for FlingObjectsFromGlobalPoolVel has not enough items in queue 3");
                    return false;
                }

                var originVariationY = (float) queue.Dequeue();
                data.Packet.Write(originVariationY);
            } else {
                data.Packet.Write(0f);
            }

            if (queue.Count < 2) {
                //Logger.Debug("Getting data for FlingObjectsFromGlobalPoolVel has not enough items in queue 4");
                queue.Clear();
                return false;
            }

            var speedX = (float) queue.Dequeue();
            var speedY = (float) queue.Dequeue();

            data.Packet.Write(speedX);
            data.Packet.Write(speedY);
        }

        queue.Clear();
        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, FlingObjectsFromGlobalPoolVel action) {
        if (data == null) {
            return;
        }

        var position = new Vector3(
            data.Packet.ReadFloat(),
            data.Packet.ReadFloat(),
            data.Packet.ReadFloat()
        );

        var prefab = action.gameObject.Value;
        var numSpawns = data.Packet.ReadByte();
        for (var i = 0; i < numSpawns; i++) {
            var originVariationX = data.Packet.ReadFloat();
            var originVariationY = data.Packet.ReadFloat();
            var speedX = data.Packet.ReadFloat();
            var speedY = data.Packet.ReadFloat();

            if (prefab == null) {
                continue;
            }

            var go = prefab.Spawn(
                new Vector3(position.x + originVariationX, position.y + originVariationY, position.z),
                Quaternion.Euler(Vector3.zero)
            );

            var rigidBody = go.GetComponent<Rigidbody2D>();
            if (rigidBody != null) {
                rigidBody.velocity = new Vector2(speedX, speedY);
            }
        }
    }

    #endregion

    #region FlingObjectsFromGlobalPoolTime

    /// <summary>Builds network data from the FSM action.</summary>
    private static bool GetNetworkDataFromAction(EntityNetworkData data, FlingObjectsFromGlobalPoolTime action) {
        return true;
    }

    /// <summary>Applies network data to the FSM action.</summary>
    private static void ApplyNetworkDataFromAction(EntityNetworkData data, FlingObjectsFromGlobalPoolTime action) {
        var coroutine = MonoBehaviourUtil.Instance.StartCoroutine(Behaviour());

        new ActionInState {
            Fsm = action.Fsm,
            StateName = action.State.Name,
            Coroutine = coroutine
        }.Register();
        return;

        IEnumerator Behaviour() {
            if (action.startDelay != null && action.startDelay.Value > 0f) {
                yield return new WaitForSeconds(action.startDelay.Value);
            }

            while (true) {
                yield return new WaitForSeconds(Mathf.Max(action.frequency.Value, 0.01f));

                if (action.gameObject.Value == null) {
                    break;
                }

                var position = Vector3.zero;

                var spawnPoint = action.spawnPoint.Value;
                if (spawnPoint != null) {
                    position = spawnPoint.transform.position;
                    if (!action.position.IsNone) {
                        position += action.position.Value;
                    }
                } else if (!action.position.IsNone) {
                    position = action.position.Value;
                }

                var numSpawns = Random.Range(action.spawnMin.Value, action.spawnMax.Value + 1);
                for (var i = 0; i < numSpawns; i++) {
                    var gameObject = action.gameObject.Value.Spawn(position, Quaternion.Euler(Vector3.zero));

                    var spawnPosition = position;
                    if (action.originVariationX != null) {
                        spawnPosition.x += Random.Range(-action.originVariationX.Value, action.originVariationX.Value);
                    }

                    if (action.originVariationY != null) {
                        spawnPosition.y += Random.Range(-action.originVariationY.Value, action.originVariationY.Value);
                    }

                    gameObject.transform.position = spawnPosition;

                    var rigidBody = gameObject.GetComponent<Rigidbody2D>();
                    if (rigidBody == null) {
                        continue;
                    }

                    var speed = Random.Range(action.speedMin.Value, action.speedMax.Value);
                    var angle = Random.Range(action.angleMin.Value, action.angleMax.Value);

                    var x = speed * Mathf.Cos(angle * ((float) System.Math.PI / 180f));
                    var y = speed * Mathf.Sin(angle * ((float) System.Math.PI / 180f));

                    rigidBody.velocity = new Vector2(x, y);
                }
            }
        }
    }

    #endregion
}
