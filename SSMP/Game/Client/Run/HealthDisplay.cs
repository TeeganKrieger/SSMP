// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Run;

/// <summary>
/// Draws the masks of the game's display anew after the maximum changed, also to fewer. "HEALTH UPDATE" alone leaves the
/// slot of a lost or new mask as it was: "TOOL EQUIPS CHANGED" wakes it, and it then waits for "HUD FRAME CHANGED", which
/// the game sends on a change of crest.
/// </summary>
internal static class HealthDisplay {
    /// <summary>A request that could not be served for this long is served anyway.</summary>
    private const float WaitSeconds = 30f;

    private static bool _waiting;

    /// <summary>Draw it now.</summary>
    public static void Refresh() {
        EventRegister.SendEvent(EventRegisterEvents.EquipsChangedEvent);
        EventRegister.SendEvent(EventRegisterEvents.HudFrameChanged);
        EventRegister.SendEvent(EventRegisterEvents.HealthUpdate);
        TestEventLog.Log("health_display", ("max", PlayerData.instance?.CurrentMaxHealth));
    }

    /// <summary>Draw it as soon as the hero and the display are there, which they are not while waking up.</summary>
    public static void RefreshWhenBack() {
        if (_waiting) return;

        _waiting = true;
        MonoBehaviourUtil.Instance.StartCoroutine(Wait());
    }

    private static IEnumerator Wait() {
        var until = Time.unscaledTime + WaitSeconds;
        // At least a moment: the masks may change again in the same go
        do {
            yield return new WaitForSecondsRealtime(0.25f);
        } while (!IsBack() && Time.unscaledTime < until);

        _waiting = false;
        if (global::GameManager.SilentInstance != null && HeroController.SilentInstance != null) Refresh();
    }

    private static bool IsBack() {
        var gameManager = global::GameManager.SilentInstance;
        var hero = HeroController.SilentInstance;
        var cameras = GameCameras.SilentInstance;
        return gameManager != null && !gameManager.IsInSceneTransition && hero != null && !hero.cState.dead &&
               (hero.acceptingInput || PlayerData.instance.atBench) && cameras != null && cameras.IsHudVisible;
    }
}
