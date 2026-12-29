// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using SSMP.Game.Client.BossDeath;
using SSMP.Ui;
using SSMP.Ui.Component;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Spectate;

/// <summary>
/// What watching another player looks like, in one boss room and anywhere in the world.
/// </summary>
internal static class Watching {
    /// <summary>
    /// The player to watch now: the next or previous one after left or right, the same one otherwise, and the first
    /// one if the watched player is not among the candidates. The candidates must not be empty.
    /// </summary>
    public static ushort Next(IReadOnlyList<ushort> candidates, ushort? current) {
        var index = -1;
        for (var i = 0; i < candidates.Count; i++) {
            if (candidates[i] == current) index = i;
        }

        if (index < 0) return candidates[0];

        var input = InputHandler.Instance?.inputActions;
        if (input == null) return candidates[index];
        if (input.Right.WasPressed) return candidates[(index + 1) % candidates.Count];
        if (input.Left.WasPressed) return candidates[(index + candidates.Count - 1) % candidates.Count];

        return candidates[index];
    }

    public static string Label(string name, int choices) => WithHint(Texts.Get("downed.watching", ("name", name)), choices);

    /// <summary>The line for a place, which is one of the choices too.</summary>
    public static string PlaceLabel(string place, int choices) => WithHint(Texts.Get("downed.watching_place", ("place", place)), choices);

    private static string WithHint(string line, int choices) =>
        choices > 1 ? Texts.Get("downed.switch_hint", ("line", line)) : line;

    /// <summary>
    /// Move the camera one frame towards the watched player, or right there.
    /// </summary>
    public static void Aim(CameraController camera, WatchView view, Vector3 goal, ref bool snap) {
        if (camera.mode != CameraController.CameraMode.FROZEN) camera.FreezeInPlace(true);

        var position = camera.transform.position;
        var aim = view.Follow(camera, goal);
        var blend = snap ? 1f : 1f - Mathf.Exp(-6f * Time.unscaledDeltaTime);
        snap = false;
        camera.transform.position = new Vector3(
            Mathf.Lerp(position.x, aim.x, blend), Mathf.Lerp(position.y, aim.y, blend), position.z
        );
    }

    public static void Fade(Color color, float seconds) {
        try {
            ScreenFaderUtils.Fade(ScreenFaderUtils.GetColour(), color, seconds);
        } catch (Exception e) {
            Logger.Warn($"Could not fade the screen: {e.Message}");
        }
    }
}

/// <summary>
/// The line of a watcher's screen, at the top and in the middle: under the clock and objective of a match and under a
/// long row of masks. The bottom belongs to button prompts.
/// </summary>
/// <param name="height">
/// Where it stands, from the lower edge of the screen, of the 1080 that the screen is high at every resolution.
/// </param>
internal class WatchText(float height = 910f) {
    private ComponentGroup? _group;
    private ITextComponent? _text;
    private string? _shown;

    /// <summary>Show the line, or nothing for null.</summary>
    public void Set(string? text) {
        if (text == _shown) return;

        try {
            if (_group == null) {
                if (text == null) return;

                _group = new ComponentGroup(false);
                _text = new TextComponent(
                    _group, new Vector2(960f, height), new Vector2(1000f, 40f), "", UiManager.NormalFontSize
                );
            }

            if (text != null) _text!.SetText(text);
            _group.SetActive(text != null);
            _shown = text;
        } catch (Exception e) {
            Logger.Warn($"Could not show the spectate text: {e.Message}");
        }
    }
}
