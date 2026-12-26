// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using UnityEngine;

namespace SSMP.Animation;

/// <summary>
/// Shows a hidden player again when the object this is on is destroyed, by time or because the player is recycled.
/// </summary>
internal class ShowOnDestroy : MonoBehaviour {
    /// <summary>
    /// The renderer to enable again.
    /// </summary>
    public MeshRenderer? Renderer;

    private void OnDestroy() {
        // A newer marker may have hidden the player again in the meantime
        if (Renderer && !name.StartsWith("Removed")) {
            Renderer!.enabled = true;
        }
    }
}
