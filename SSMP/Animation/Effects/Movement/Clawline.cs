// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using HutongGames.PlayMaker.Actions;
using SSMP.Internals;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Animation.Effects.Movement;

/// <summary>
/// The needle, thread, effects and sounds of the Clawline, following the clips of the hero.
/// </summary>
internal class Clawline : AnimationEffect {
    /// <summary>
    /// The part of the Clawline that a clip belongs to.
    /// </summary>
    public enum Stage {
        Antic,
        Throw,
        Needle,
        Dash,
        Catch
    }

    private const string FsmName = "Harpoon Dash";

    /// <summary>
    /// Longest time a part is shown if the clip that ends it never arrives.
    /// </summary>
    private const float MaxSeconds = 1.5f;

    private readonly Stage _stage;

    public Clawline(Stage stage) {
        _stage = stage;
    }

    /// <inheritdoc/>
    public override byte[]? GetEffectInfo() {
        if (_stage != Stage.Needle) {
            return null;
        }

        // Where the needle went, relative to the hero
        var needle = HeroObjects.Get(FsmName, "Needle");
        if (!needle) {
            return null;
        }

        var offset = HeroController.instance.transform.InverseTransformPoint(needle!.transform.position);
        var animator = needle.GetComponent<tk2dSpriteAnimator>();
        var inWall = animator && animator.CurrentClip?.name == "Harpoon Needle Wall Hit";

        var x = (short) Mathf.Clamp(offset.x * 100f, short.MinValue, short.MaxValue);
        var y = (short) Mathf.Clamp(offset.y * 100f, short.MinValue, short.MaxValue);
        return [(byte) (inWall ? 2 : 1), (byte) x, (byte) (x >> 8), (byte) y, (byte) (y >> 8)];
    }

    /// <inheritdoc/>
    public override void Play(GameObject playerObject, CrestType crestType, byte[]? effectInfo) {
        var effects = GetPlayerEffects(playerObject);

        switch (_stage) {
            case Stage.Antic:
                Cleanup(effects);
                var antic = HeroObjects.Fsm(FsmName)?.GetFirstAction<AudioPlaySimple>("Antic");
                RemoteSound.Play(effects, antic?.oneShotClip.Value as AudioClip);
                break;
            case Stage.Throw:
                HeroObjects.Show(effects, FsmName, "Throw Effect", MaxSeconds);
                break;
            case Stage.Needle:
                PlaceNeedle(playerObject, effects, effectInfo);
                break;
            case Stage.Dash:
                HeroObjects.Show(effects, FsmName, "Dash Effect", MaxSeconds);
                break;
            case Stage.Catch:
                Cleanup(effects);
                HeroObjects.Show(effects, FsmName, "Grab Effect", 0.5f);
                break;
        }
    }

    private static void PlaceNeedle(GameObject playerObject, GameObject effects, byte[]? info) {
        // The needle stays where it was thrown while the player dashes to it, so it has no parent
        RemoveNeedle(playerObject);
        if (info is not { Length: 5 } || info[0] == 0) {
            return;
        }

        var needle = HeroObjects.Show(effects, FsmName, "Needle", MaxSeconds);
        if (!needle) {
            return;
        }

        var x = (short) (info[1] | info[2] << 8) / 100f;
        var y = (short) (info[3] | info[4] << 8) / 100f;
        needle!.transform.localPosition = new Vector3(x, y, -0.001f);
        var scale = needle.transform.localScale;
        needle.transform.localScale = new Vector3(Mathf.Abs(scale.x), scale.y, scale.z);
        needle.transform.SetParent(null, true);

        var thread = needle.FindGameObjectInChildren("Thread");
        thread?.SetActive(true);

        var animator = needle.GetComponent<tk2dSpriteAnimator>();
        if (animator) {
            animator.Play(info[0] == 2 ? "Harpoon Needle Wall Hit" : "Harpoon Needle");
        }

        // Remember it, so that the catch can remove it although it is no longer a child of the player
        var marker = new GameObject(NeedleMarkerName);
        marker.transform.SetParent(effects.transform, false);
        marker.AddComponent<DestroyWithOwner>().Target = needle;

        TestEventLog.Log(
            "remote_clawline_needle", ("player", playerObject.transform.parent?.name), ("x", x), ("y", y));
    }

    private const string NeedleMarkerName = "SSMP Needle Marker";

    private static void RemoveNeedle(GameObject playerObject) {
        var marker = playerObject.FindGameObjectInChildren("Effects")?.FindGameObjectInChildren(NeedleMarkerName);
        if (marker) {
            marker!.name = "Removed";
            Object.Destroy(marker);
        }
    }

    private static void Cleanup(GameObject effects) {
        HeroObjects.Hide(effects, "Throw Effect");
        HeroObjects.Hide(effects, "Dash Effect");
        var marker = effects.FindGameObjectInChildren(NeedleMarkerName);
        if (marker) {
            marker!.name = "Removed";
            Object.Destroy(marker);
        }
    }
}
