// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using SSMP.Internals;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Animation.Effects;

/// <summary>
/// The burst and the sounds of a player being hit. The clip of the hit is sent separately.
/// </summary>
internal class HeroHurt : AnimationEffect {
    /// <summary>
    /// Seconds after which the burst is removed.
    /// </summary>
    private const float Lifetime = 3f;

    /// <summary>
    /// Effect info for a hit that took the given number of masks.
    /// </summary>
    public static byte[] Encode(int damage) => [(byte) (damage > 1 ? 1 : 0)];

    /// <inheritdoc/>
    public override byte[]? GetEffectInfo() => null;

    /// <inheritdoc/>
    public override void Play(GameObject playerObject, CrestType crestType, byte[]? effectInfo) {
        var hero = HeroController.instance;
        var heavy = effectInfo is [1];

        var prefab = heavy ? hero.takeHitDoubleEffectPrefab : hero.takeHitSingleEffectPrefab;
        if (prefab) {
            var effects = GetPlayerEffects(playerObject);
            var burst = RemoteCopy.Create(prefab, effects.transform);
            burst.transform.SetParent(null, true);
            burst.transform.position = playerObject.transform.position;
            burst.DestroyAfterTime(Lifetime);
        }

        var takeHit = hero.audioCtrl ? hero.audioCtrl.takeHit : null;
        if (takeHit && takeHit!.clip) {
            AudioUtil.PlayAudio(takeHit.clip, playerObject);
        }

        var wound = heavy ? hero.woundHeavyAudioTable : hero.woundAudioTable;
        if (wound) {
            var clip = wound.SelectClip(true);
            if (clip) {
                AudioUtil.PlayAudio(clip, playerObject);
            }
        }

        TestEventLog.Log("remote_hero_hurt", ("player", playerObject.transform.parent?.name), ("heavy", heavy));
    }
}
