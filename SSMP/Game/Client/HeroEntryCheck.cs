// Added in this fork of SSMP, 2026. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client;

/// <summary>
/// Event log only: tells when entering a room ends with Hornet swimming. A player once came through a side gate and
/// was put on the surface of water below the floor; this records what led there.
/// </summary>
internal static class HeroEntryCheck {
    /// <summary>How long after the entry the water is looked for, in seconds.</summary>
    private const float WatchSeconds = 1.5f;

    public static void OnEntered(string scene) {
        var hero = HeroController.instance;
        if (hero) MonoBehaviourUtil.Instance.StartCoroutine(Watch(hero, scene));
    }

    private static IEnumerator Watch(HeroController hero, string scene) {
        var start = hero.transform.position;
        var exitedSwimming = hero.exitedSwimming;
        var fps = Time.unscaledDeltaTime > 0 ? (int) (1f / Time.unscaledDeltaTime) : 0;
        for (var time = 0f; time < WatchSeconds; time += Time.unscaledDeltaTime) {
            if (!hero || UnityEngine.SceneManagement.SceneManager.GetActiveScene().name != scene) yield break;

            if (hero.cState.swimming) {
                var position = hero.transform.position;
                TestEventLog.Log(
                    "hero_entry_water", ("scene", scene), ("gate", global::GameManager.instance.entryGateName),
                    ("startX", start.x), ("startY", start.y), ("x", position.x), ("y", position.y),
                    ("after", time), ("exitedSwimming", exitedSwimming), ("fps", fps)
                );
                yield break;
            }

            yield return null;
        }
    }
}
