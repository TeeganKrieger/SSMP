// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using SSMP.Game.World;
using UnityEngine;
using UnityEngine.UI;
using W = SSMP.Ui.World.WorldWidgets;

namespace SSMP.Ui.World;

/// <summary>What the icons of a world's card say.</summary>
/// <param name="Act">The act that the world is in.</param>
/// <param name="Copied">It came from another player's server.</param>
/// <param name="FromBackup">The save was damaged and an older copy is used.</param>
/// <param name="Age">Which of several copies of the world it is.</param>
internal record WorldMarks(int Act, bool Copied, bool FromBackup, CopyAge Age);

/// <summary>
/// The icons of a world's card. The game has nothing for them that is known to be loaded at the title: the icons of its
/// save slots stand for finished endings. So these are simple shapes drawn here, in the white of the slot's frame.
/// </summary>
internal static class WorldIcons {
    private const int Pixels = 128;
    /// <summary>Points looked at per pixel in each direction, for smooth edges.</summary>
    private const int Samples = 4;

    private static Sprite? _disc;
    private static Sprite? _ring;
    private static Sprite? _own;
    private static Sprite? _copy;
    private static Sprite? _warning;
    private static Sprite? _star;
    private static Sprite? _clock;

    /// <summary>
    /// The row of icons: act, whose world, warning. Each has its own place, also if the warning is missing.
    /// </summary>
    public static void Draw(Transform parent, WorldMarks marks, float left, float y, float size, float step, Font? font) {
        var act = Badge("Icon act", 0, null);
        var numeral = W.Line(act, "", 0f, 0f, size, size, Mathf.RoundToInt(size * 0.46f), W.Plain);
        if (font != null) numeral.font = font;
        numeral.text = marks.Act switch { 1 => "I", 2 => "II", 3 => "III", _ => marks.Act.ToString() };

        Badge(marks.Copied ? "Icon copy" : "Icon own", 1, marks.Copied
            ? Shape(ref _copy, IsCopy)
            : Shape(ref _own, IsOwn));
        if (marks.FromBackup) Add(parent, "Icon warning", 2, Shape(ref _warning, IsWarning), W.Warning);
        return;

        RectTransform Badge(string name, int place, Sprite? shape) {
            // Darkens the picture behind, or white lines would be lost on a light one
            var badge = Add(parent, name, place, Shape(ref _disc, (x, h) => x * x + h * h < 0.9f),
                new Color(0f, 0f, 0f, 0.55f));
            Inside(badge, Shape(ref _ring, IsRing));
            if (shape != null) Inside(badge, shape);
            return badge;
        }

        void Inside(Transform badge, Sprite sprite) =>
            W.Box(badge, "Shape", 0f, 0f, size, size, W.Plain).GetComponent<Image>().sprite = sprite;

        RectTransform Add(Transform to, string name, int place, Sprite sprite, Color color) {
            var box = W.Box(to, name, left + size / 2f + place * step, y, size, size, color);
            box.GetComponent<Image>().sprite = sprite;
            return box;
        }
    }

    /// <summary>The sign in front of the word that says which copy it is.</summary>
    public static void DrawAge(Transform parent, bool newest, float x, float y, float size) {
        var sign = W.Box(parent, newest ? "Icon newest" : "Icon older", x, y, size, size, newest ? W.Gold : W.Plain);
        sign.GetComponent<Image>().sprite = newest ? Shape(ref _star, IsStar) : Shape(ref _clock, IsClock);
        // As the word beside it
        var shadow = sign.gameObject.AddComponent<Shadow>();
        shadow.effectColor = new Color(0f, 0f, 0f, 0.8f);
        shadow.effectDistance = new Vector2(2f, -2f);
    }

    // The shapes, in coordinates from -1 to 1 with y going up

    private static bool IsRing(float x, float y) => x * x + y * y is > 0.76f and < 0.94f;

    /// <summary>A house: a world of this computer.</summary>
    private static bool IsOwn(float x, float y) {
        x = Mathf.Abs(x);
        if (y is >= 0.02f and < 0.56f) return x < (0.56f - y) * 1.07f;

        return y is > -0.46f and < 0.02f && x < 0.38f && !(x < 0.12f && y < -0.1f);
    }

    /// <summary>An arrow down into a tray: came from somewhere else.</summary>
    private static bool IsCopy(float x, float y) {
        x = Mathf.Abs(x);
        return y is > 0f and < 0.56f && x < 0.1f ||
               y is > -0.26f and < 0.1f && x < (y + 0.26f) * 0.95f ||
               y is > -0.52f and < -0.4f && x < 0.5f ||
               y is > -0.52f and < -0.2f && x is > 0.38f and < 0.5f;
    }

    /// <summary>A star with four points.</summary>
    private static bool IsStar(float x, float y) =>
        Mathf.Sqrt(Mathf.Abs(x)) + Mathf.Sqrt(Mathf.Abs(y)) < 0.98f || x * x + y * y < 0.1f;

    /// <summary>A clock.</summary>
    private static bool IsClock(float x, float y) =>
        x * x + y * y is > 0.6f and < 0.9f ||
        Mathf.Abs(x) < 0.09f && y is > -0.09f and < 0.58f || Mathf.Abs(y) < 0.09f && x is > -0.09f and < 0.45f;

    /// <summary>A triangle with an exclamation mark cut out of it.</summary>
    private static bool IsWarning(float x, float y) {
        x = Mathf.Abs(x);
        if (y is <= -0.72f or >= 0.86f || x >= (0.86f - y) * 0.6f) return false;

        var stem = y is > -0.18f and < 0.42f && x < 0.1f;
        return !stem && x * x + (y + 0.44f) * (y + 0.44f) > 0.0145f;
    }

    private static Sprite Shape(ref Sprite? kept, Func<float, float, bool> inside) {
        if (kept != null) return kept;

        var colors = new Color32[Pixels * Pixels];
        for (var i = 0; i < colors.Length; i++) {
            var hits = 0;
            for (var s = 0; s < Samples * Samples; s++) {
                var x = i % Pixels + (s % Samples + 0.5f) / Samples;
                var y = i / Pixels + (s / Samples + 0.5f) / Samples;
                if (inside(x * 2f / Pixels - 1f, y * 2f / Pixels - 1f)) hits++;
            }

            colors[i] = new Color32(255, 255, 255, (byte) (hits * 255 / (Samples * Samples)));
        }

        // With smaller versions of itself, as it is drawn at a fifth of its size on a small screen
        var texture = new Texture2D(Pixels, Pixels, TextureFormat.RGBA32, true) {
            wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear, hideFlags = HideFlags.HideAndDontSave
        };
        texture.SetPixels32(colors);
        texture.Apply(true, true);
        kept = Sprite.Create(texture, new Rect(0f, 0f, Pixels, Pixels), new Vector2(0.5f, 0.5f));
        kept.hideFlags = HideFlags.HideAndDontSave;
        return kept;
    }
}
