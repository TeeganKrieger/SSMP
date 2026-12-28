// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Reflection;
using MonoMod.RuntimeDetour;
using SSMP.Logging;
using SSMP.Util;
using UnityEngine;
using UnityEngine.SceneManagement;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Hooks;

/// <summary>
/// The game's <see cref="HeroController.SilentInstance"/> searches all objects on every call while there is no hero.
/// Connected on the title screen, several per-frame updates ask for the hero, and each search takes milliseconds (the
/// menu pages ran at 20 fps). On the title screen one search per frame is enough until the game loads a hero.
/// </summary>
internal static class HeroSearchThrottle {
    private static Hook? _hook;
    private static int _searchedFrame = -1;
    private static bool _logged;

    public static void Initialize() {
        try {
            var getter = typeof(HeroController)
                         .GetProperty(nameof(HeroController.SilentInstance), BindingFlags.Public | BindingFlags.Static)
                         ?.GetGetMethod();
            if (getter == null) {
                Logger.Warn("Could not find HeroController.SilentInstance, hero search not throttled");
                return;
            }

            _hook = new Hook(getter, (Func<Func<HeroController?>, HeroController?>) OnSilentInstance);
        } catch (Exception e) {
            Logger.Error($"Could not hook HeroController.SilentInstance:\n{e}");
        }
    }

    private static HeroController? OnSilentInstance(Func<HeroController?> orig) {
        // From the moment the game loads the hero nothing is held back: the parts of the hero wake before the hero has
        // registered itself, still in the title scene, and many keep what they are given here for good. A down attack
        // that got null never bounces.
        var gm = GameManager.UnsafeInstance;
        if (HeroController.UnsafeInstance != null || gm == null || gm.heroPrefabHandle.IsValid() ||
            SceneManager.GetActiveScene().name != "Menu_Title") {
            return orig();
        }

        var frame = Time.frameCount;
        if (frame == _searchedFrame) {
            if (!_logged) {
                _logged = true;
                TestEventLog.Log("hero_search_throttled");
            }

            return null;
        }

        _searchedFrame = frame;
        return orig();
    }
}
