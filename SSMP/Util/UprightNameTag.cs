using UnityEngine;

namespace SSMP.Util;

/// <summary>
/// Keeps a name tag readable: at the end of every frame (after animations and the game's own scale changes), the
/// world rotation is reset and the world x/y scale is made positive. The game's <c>KeepWorldScalePositive</c> only
/// corrects the scale in a batched update, so states that flip or rotate the player after it ran (e.g. sitting on a
/// bench or lying down) could leave the name tag mirrored for the rest of the frame.
/// </summary>
internal class UprightNameTag : MonoBehaviour {
    /// <summary>
    /// Correct the orientation of the name tag after all updates of this frame.
    /// </summary>
    private void LateUpdate() {
        var selfTransform = transform;

        if (selfTransform.rotation != Quaternion.identity) {
            selfTransform.rotation = Quaternion.identity;
        }

        var lossyScale = selfTransform.lossyScale;
        if (lossyScale.x >= 0f && lossyScale.y >= 0f) {
            return;
        }

        var localScale = selfTransform.localScale;
        if (lossyScale.x < 0f) {
            localScale.x = -localScale.x;
        }

        if (lossyScale.y < 0f) {
            localScale.y = -localScale.y;
        }

        selfTransform.localScale = localScale;
    }
}
