using SSMP.Util;
using UnityEngine;

namespace SSMP.Animation.Effects;

/// <summary>
/// Copies of effect objects of the local hero for a remote player that only look the part.
/// </summary>
internal static class RemoteCopy {
    /// <summary>
    /// Create an active copy of an effect object without the components that would act on the local game: FSMs, camera
    /// shakes, hit stop, vibration and self recycling.
    /// </summary>
    /// <param name="source">The object to copy.</param>
    /// <param name="parent">The parent of the copy.</param>
    /// <param name="volume">Factor on the volume of the copy's audio sources.</param>
    /// <returns>The copy.</returns>
    public static GameObject Create(GameObject source, Transform parent, float volume = 1f) {
        // Components are removed under an inactive holder, so that none of them runs first
        var holder = new GameObject("Remote Copy");
        holder.SetActive(false);
        holder.transform.SetParent(parent, false);

        var copy = Object.Instantiate(source, holder.transform);
        copy.DestroyComponentsInChildren<PlayMakerFSM>();
        copy.DestroyComponentsInChildren<CameraControlAnimationEvents>();
        copy.DestroyComponentsInChildren<CameraShakeOnEnable>();
        copy.DestroyComponentsInChildren<FreezeMomentOnEnable>();
        copy.DestroyComponentsInChildren<VibrationPlayer>();
        copy.DestroyComponentsInChildren<AutoRecycleSelf>();
        DamageAnimationEffect.FixRemoteAttack(copy);
        // Nothing of it may touch enemies, breakable objects or the local hero
        foreach (var collider in copy.GetComponentsInChildren<Collider2D>(true)) {
            collider.enabled = false;
        }

        foreach (var damager in copy.GetComponentsInChildren<DamageEnemies>(true)) {
            damager.enabled = false;
        }

        // Before activation: effects play their sound while being enabled
        foreach (var audio in copy.GetComponentsInChildren<AudioSource>(true)) {
            audio.volume *= volume;
        }

        copy.transform.SetParent(parent, false);
        copy.SetActive(true);
        Object.Destroy(holder);

        return copy;
    }
}
