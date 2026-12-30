// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using BepInEx;
using BepInEx.Bootstrap;
using SSMP.Api.Addon;
using SSMP.Util;
using UnityEngine;

namespace SSMP;

/// <summary>
/// A plugin of its own that only tells why SSMP-Resynced is off: BepInEx does not load <see cref="SSMPPlugin"/> while the
/// original mod is installed, and would say so in the log only. A mod manager brings the original along with any
/// of its add-ons, so this happens without anybody choosing it.
/// </summary>
[BepInPlugin("ssmp_resynced.notice", "SSMP-Resynced Notice", "1.0.0")]
public class OriginalModNotice : BaseUnityPlugin {
    private GUIStyle? _style;

    private void Start() {
        // BepInEx has seen all plugins by now
        if (Chainloader.PluginInfos.ContainsKey(AddonCheck.OriginalId)) {
            Logger.LogError(Texts.Get("errors.addons.original_installed"));
        } else {
            enabled = false;
        }
    }

    private void OnGUI() {
        // The title screen only, so that it is never in the way of a game
        if (global::GameManager.SilentInstance is not { } game || !game.IsMenuScene()) return;

        _style ??= new GUIStyle(GUI.skin.box) {
            alignment = TextAnchor.MiddleCenter, wordWrap = true, normal = { textColor = Color.white }
        };
        _style.fontSize = Screen.height / 40;
        var width = Screen.width * 0.6f;
        GUI.Box(new Rect((Screen.width - width) / 2f, Screen.height * 0.02f, width, Screen.height * 0.12f),
            Texts.Get("errors.addons.original_installed"), _style);
    }
}
