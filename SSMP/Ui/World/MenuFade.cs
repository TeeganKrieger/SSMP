// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections.Generic;
using SSMP.Util;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SSMP.Ui.World;

/// <summary>
/// The fades between the menus of the mod on the title screen, as quick as the game's between its own menu screens:
/// first what was there goes, then what is new comes. State changes at once, only the pictures are late, so nothing of
/// the menus has to wait for a fade. What fades out is kept here until it is gone.
/// </summary>
internal static class MenuFade {
    /// <summary>The scene the fades are for; over the game, as in the pause menu, a menu switches at once.</summary>
    private const string TitleScene = "Menu_Title";

    private static readonly List<CanvasGroup> Gone = [];
    private static bool _listening;

    public static bool OnTitle => SceneUtil.GetCurrentSceneName() == TitleScene;

    /// <summary>Whether something still fades out; what is new waits for it.</summary>
    public static bool Leaving => Gone.Count > 0;

    public static float Speed {
        get {
            var ui = global::UIManager.instance;
            return ui != null && ui.MENU_FADE_SPEED > 0f ? ui.MENU_FADE_SPEED : 3.2f;
        }
    }

    /// <summary>
    /// How much the alpha changes in this frame. A frame that hangs, as the one that builds the cards of the worlds,
    /// must not do the whole fade at once.
    /// </summary>
    public static float Step => Mathf.Min(Time.unscaledDeltaTime, 1f / 30f) * Speed;

    /// <summary>
    /// Fade this out and destroy it. It takes no input any more: neither the mouse nor tools find its entries.
    /// </summary>
    public static void LeaveBehind(CanvasGroup group) {
        group.interactable = false;
        group.blocksRaycasts = false;
        foreach (var trigger in group.GetComponentsInChildren<UnityEngine.EventSystems.EventTrigger>(true)) {
            Object.Destroy(trigger);
        }

        GameMenuLook.Animate(group.transform, false);
        Gone.Add(group);
        if (_listening) return;

        _listening = true;
        MonoBehaviourUtil.Instance.OnUpdateEvent += Update;
    }

    private static void Update() {
        var title = OnTitle;
        for (var i = Gone.Count - 1; i >= 0; i--) {
            var group = Gone[i];
            if (group != null) {
                group.alpha -= Step;
                if (title && group.alpha > 0.05f) continue;

                Object.Destroy(group.gameObject);
            }

            Gone.RemoveAt(i);
        }

        if (Gone.Count > 0) return;

        _listening = false;
        MonoBehaviourUtil.Instance.OnUpdateEvent -= Update;
    }
}
