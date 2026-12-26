// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changes:
// 2026-12-21: Objects spawned for remote players no longer count against enemies
// 2026-12-23: Spawns under an inactive holder and strips screen-only effects first

using HutongGames.PlayMaker.Actions;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Animation.Effects;

internal static class EffectUtils {
    /// <summary>
    /// Removes the AutoRecycleSelf component from a specified GameObject, ensuring that any active timers and
    /// subscriptions are stopped before removal.
    /// </summary>
    /// <param name="obj">The GameObject from which to remove the AutoRecycleSelf from.</param>
    public static void SafelyRemoveAutoRecycle(GameObject obj) {
        var recycler = obj.GetComponent<AutoRecycleSelf>();
        if (recycler != null) {
            // Stop listeners before destroying
            AutoRecycleSelf.activeRecyclers.Remove(recycler);
            recycler.recycleTimerRunning = false;
            recycler.subbed = false;

            Object.Destroy(recycler);
        }
    }

    /// <summary>
    /// Instantiates an object from the global pool at the specified location
    /// </summary>
    /// <param name="spawner">The spawner responsible for providing the global pool object.</param>
    /// <param name="spawnLocation">The location where the object will be spawned.</param>
    /// <param name="destroyAfterDelay">The duration, in seconds, after which the spawned object will be destroyed.</param>
    /// <param name="keepParent">Whether to keep the parent or unparent the new object</param>
    /// <returns>A newly spawned GameObject from the global pool.</returns>
    public static GameObject? SpawnGlobalPoolObject(SpawnObjectFromGlobalPool? spawner, Transform spawnLocation, float destroyAfterDelay, bool keepParent = false) {
        if (spawner == null) {
            Logger.Warn("Unable to find global pool object");
            return null;
        }

        return SpawnGlobalPoolObject(spawner.gameObject.Value, spawnLocation, destroyAfterDelay, keepParent);
    }

    /// <inheritdoc cref="SpawnGlobalPoolObject(SpawnObjectFromGlobalPool?, Transform, float, bool)" path="/summary" />
    /// <param name="globalObj">The GameObject to spawn</param>
    /// <param name="spawnLocation">The location where the object will be spawned.</param>
    /// <param name="destroyAfterDelay">The duration, in seconds, after which the spawned object will be destroyed.</param>
    /// <param name="keepParent">Whether to keep the parent or unparent the new object</param>
    /// <returns>A newly spawned GameObject from the global pool.</returns>
    public static GameObject? SpawnGlobalPoolObject(GameObject? globalObj, Transform spawnLocation, float destroyAfterDelay, bool keepParent = false) {
        if (globalObj == null) {
            Logger.Warn("Unable to find global pool object");
            return null;
        }

        // Regardless of if the parent is kept, the object needs to be moved outside
        // of the HideAndDontSave flag, which can be done by moving to the other object's scene.
        // It is made under an inactive holder, so that nothing that shakes or vibrates on coming on runs before it is taken off
        var holder = new GameObject("Remote Spawn");
        holder.SetActive(false);
        holder.transform.SetParent(spawnLocation, false);

        var newObj = Object.Instantiate(globalObj, holder.transform);
        if (newObj == null) {
            Object.Destroy(holder);
            Logger.Warn($"Unable to spawn global pool object {globalObj.name}");
            return null;
        }

        OwnScreen.Strip(newObj);
        newObj.transform.SetParent(spawnLocation, false);
        Object.Destroy(holder);

        // Now it can be orphaned if needed.
        if (!keepParent) {
            newObj.transform.SetParent(null);
            newObj.transform.position = spawnLocation.position;
        } else {
            newObj.transform.localPosition = Vector3.zero;
        }

        newObj.SetActive(true);

        SafelyRemoveAutoRecycle(newObj);

        // Everything spawned here belongs to a remote player: its damagers must never count against enemies
        DamageAnimationEffect.FixRemoteAttack(newObj);

        if (destroyAfterDelay > 0) {
            newObj.DestroyAfterTime(destroyAfterDelay);
        }

        return newObj;
    }
}
