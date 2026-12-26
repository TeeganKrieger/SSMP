// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using UnityEngine;

namespace SSMP.Animation;

/// <summary>
/// Destroys an unparented object together with the object this is on, which belongs to a player.
/// </summary>
internal class DestroyWithOwner : MonoBehaviour {
    /// <summary>
    /// The object to destroy.
    /// </summary>
    public GameObject? Target;

    private void OnDestroy() {
        if (Target) {
            Destroy(Target);
        }
    }
}
