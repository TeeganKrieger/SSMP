// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using SSMP.Internals;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Animation.Effects;

/// <summary>
/// A player who died to a hazard (spikes, acid, ...) is hidden until the respawn, like on their own screen, and the
/// hazard's burst is shown where it happened. The game's prefab also drives the camera, which the copy leaves out.
/// </summary>
internal class HazardDeathEffect : AnimationEffect {
    private const string MarkerName = "SSMP Hazard Hidden";

    /// <summary>
    /// The player is shown again after this time, in case the respawn is never reported.
    /// </summary>
    private const float MaxSeconds = 6f;

    /// <summary>
    /// Whether this instance ends the hidden state.
    /// </summary>
    private readonly bool _respawn;

    public HazardDeathEffect(bool respawn) {
        _respawn = respawn;
    }

    /// <inheritdoc/>
    public override byte[]? GetEffectInfo() => null;

    /// <inheritdoc/>
    public override void Play(GameObject playerObject, CrestType crestType, byte[]? effectInfo) {
        var effects = GetPlayerEffects(playerObject);
        var marker = effects.FindGameObjectInChildren(MarkerName);
        // A repeat only matters to someone who missed the death: hide without the burst
        var repeat = effectInfo is { Length: 2 } && effectInfo[1] == 1;
        if (repeat && marker) {
            return;
        }

        if (marker) {
            marker!.name = "Removed";
            Object.Destroy(marker);
        }

        TestEventLog.Log(
            "remote_hazard_death", ("player", playerObject.transform.parent?.name), ("respawn", _respawn));

        if (_respawn) {
            var renderer = playerObject.GetComponent<MeshRenderer>();
            renderer.enabled = true;
            return;
        }

        var hero = HeroController.instance;
        var prefab = (GlobalEnums.HazardType) (effectInfo is { Length: 2 } ? effectInfo[0] : 0) switch {
            GlobalEnums.HazardType.SPIKES => hero.spikeDeathPrefab,
            GlobalEnums.HazardType.COAL_SPIKES => hero.coalSpikeDeathPrefab,
            GlobalEnums.HazardType.ACID => hero.acidDeathPrefab,
            GlobalEnums.HazardType.LAVA => hero.lavaDeathPrefab,
            GlobalEnums.HazardType.COAL => hero.coalDeathPrefab,
            GlobalEnums.HazardType.ZAP => hero.zapDeathPrefab,
            GlobalEnums.HazardType.SINK => hero.sinkDeathPrefab,
            GlobalEnums.HazardType.STEAM => hero.steamDeathPrefab,
            _ => null
        };

        if (prefab && !repeat) {
            var burst = RemoteCopy.Create(prefab!, effects.transform);
            burst.transform.SetParent(null, true);
            burst.transform.position = playerObject.transform.position;
            burst.DestroyAfterTime(2f);
        }

        playerObject.GetComponent<MeshRenderer>().enabled = false;

        marker = new GameObject(MarkerName);
        marker.transform.SetParent(effects.transform, false);
        marker.AddComponent<ShowOnDestroy>().Renderer = playerObject.GetComponent<MeshRenderer>();
        marker.DestroyAfterTime(MaxSeconds);
    }
}
