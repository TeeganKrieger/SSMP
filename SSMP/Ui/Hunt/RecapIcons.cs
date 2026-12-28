// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using SSMP.Game.Client.Reward;
using UnityEngine;

namespace SSMP.Ui.Hunt;

/// <summary>
/// The icons of the timeline. The game's own where the title screen has one (abilities), else a simple shape drawn
/// here.
/// </summary>
internal static class RecapIcons {
    private const int Pixels = 64;
    private const int Samples = 4;

    private static readonly Dictionary<RecapMark, Sprite> Shapes = new();
    private static readonly Dictionary<string, Sprite?> Abilities = new();
    private static Sprite? _disc;

    public static Sprite Disc => _disc != null ? _disc : _disc = Shape((x, y) => x * x + y * y < 0.96f);

    /// <summary>
    /// The game's picture of an ability, null if it has none at hand. Looked for once: the page is drawn anew often.
    /// </summary>
    public static Sprite? Ability(string field) {
        if (Abilities.TryGetValue(field, out var kept)) return kept;

        return Abilities[field] = RewardIcons.For("pd:" + field);
    }

    public static Sprite Of(RecapMark mark) {
        if (Shapes.TryGetValue(mark, out var kept) && kept != null) return kept;

        Func<float, float, bool> inside = mark switch {
            RecapMark.Kill => IsBlades,
            RecapMark.Death => IsSkull,
            RecapMark.Revival => IsPlus,
            RecapMark.Boss => IsCrown,
            RecapMark.Ability => IsDiamond,
            RecapMark.Spawn => IsArrow,
            RecapMark.Turned => IsSwap,
            RecapMark.Left => IsDoor,
            _ => IsEye
        };
        return Shapes[mark] = Shape(inside);
    }

    // The shapes, in coordinates from -1 to 1 with y going up

    /// <summary>Two blades crossed.</summary>
    private static bool IsBlades(float x, float y) {
        var a = Mathf.Abs(x - y);
        var b = Mathf.Abs(x + y);
        return (a < 0.2f || b < 0.2f) && Mathf.Abs(x) < 0.78f && Mathf.Abs(y) < 0.78f;
    }

    private static bool IsSkull(float x, float y) {
        var eye = (Mathf.Abs(x) - 0.27f) * (Mathf.Abs(x) - 0.27f) + (y - 0.1f) * (y - 0.1f) < 0.035f;
        var head = x * x + (y - 0.12f) * (y - 0.12f) < 0.4f;
        var jaw = Mathf.Abs(x) < 0.38f && y is > -0.75f and < -0.3f && !(Mathf.Abs(Mathf.Abs(x) - 0.13f) < 0.04f);
        return (head || jaw) && !eye;
    }

    private static bool IsPlus(float x, float y) =>
        Mathf.Abs(x) < 0.22f && Mathf.Abs(y) < 0.75f || Mathf.Abs(y) < 0.22f && Mathf.Abs(x) < 0.75f;

    private static bool IsCrown(float x, float y) {
        if (Mathf.Abs(x) > 0.75f || y < -0.5f || y > 0.65f) return false;

        var teeth = Mathf.Max(0.65f - Mathf.Abs(x) * 2.2f, 0.55f - Mathf.Abs(Mathf.Abs(x) - 0.75f) * 2.2f);
        return y < Mathf.Max(0f, teeth);
    }

    private static bool IsDiamond(float x, float y) => Mathf.Abs(x) * 1.3f + Mathf.Abs(y) < 0.85f;

    private static bool IsArrow(float x, float y) => x is > -0.45f and < 0.65f && Mathf.Abs(y) < (0.65f - x) * 0.62f;

    /// <summary>Two arrows, one each way.</summary>
    private static bool IsSwap(float x, float y) =>
        y > 0.05f && IsArrowTo(x, y - 0.38f, 1f) || y < -0.05f && IsArrowTo(x, y + 0.38f, -1f);

    private static bool IsArrowTo(float x, float y, float way) {
        x *= way;
        return x is > -0.7f and < 0.2f && Mathf.Abs(y) < 0.1f || x is >= 0.15f and < 0.75f && Mathf.Abs(y) < (0.75f - x) * 0.6f;
    }

    /// <summary>A frame with an arrow out of it.</summary>
    private static bool IsDoor(float x, float y) =>
        Mathf.Abs(x + 0.55f) < 0.1f && Mathf.Abs(y) < 0.7f || x is > -0.65f and < -0.1f && Mathf.Abs(Mathf.Abs(y) - 0.6f) < 0.1f ||
        IsArrowTo(x - 0.1f, y, 1f);

    private static bool IsEye(float x, float y) {
        var lid = Mathf.Abs(y) < (0.85f * 0.85f - x * x) * 0.75f;
        var iris = x * x + y * y;
        return lid && !(iris is > 0.05f and < 0.14f);
    }

    private static Sprite Shape(Func<float, float, bool> inside) {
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

        var texture = new Texture2D(Pixels, Pixels, TextureFormat.RGBA32, true) {
            wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear, hideFlags = HideFlags.HideAndDontSave
        };
        texture.SetPixels32(colors);
        texture.Apply(true, true);
        var sprite = Sprite.Create(texture, new Rect(0f, 0f, Pixels, Pixels), new Vector2(0.5f, 0.5f));
        sprite.hideFlags = HideFlags.HideAndDontSave;
        return sprite;
    }
}
