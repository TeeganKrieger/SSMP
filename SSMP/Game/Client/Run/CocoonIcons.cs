// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client.Run;

/// <summary>
/// The carried cocoons below the silk spool, one small cocoon each: see-through, filled from below as the silk comes in,
/// glowing once full. They are part of the game's display and move and hide with it.
/// </summary>
internal class CocoonIcons {
    /// <summary>The picture is made large and with smaller copies, so that it is sharp at every size.</summary>
    private const int Fine = 4, Width = 48 * Fine, Height = 64 * Fine;

    private const float PerUnit = 100f * Fine;

    /// <summary>The height of the whole shape in units of the display.</summary>
    public const float Tall = Height / PerUnit;

    /// <summary>Where the first stands from the spool, how far apart they are, in units of the display.</summary>
    private static readonly Vector3 First = new(0.45f, -0.85f, 0f);

    private const float Apart = 0.55f;

    private static Sprite? _shape, _glow;

    private readonly List<(SpriteRenderer Back, SpriteRenderer Fill, SpriteRenderer Glow, int[] Cropped)> _icons = [];
    private readonly Dictionary<int, Sprite> _crops = new();
    private GameObject? _root;
    private string _said = "";

    /// <summary>Show one icon for each part filled from 0 to 1, in this order.</summary>
    public void Update(IReadOnlyList<float> fills) {
        var looks = LooksSettings.Current;
        try {
            var cameras = GameCameras.SilentInstance;
            var spool = cameras == null ? null : cameras.silkSpool;
            if (spool == null || fills.Count == 0 && _root == null) return;

            if (_root == null) {
                _icons.Clear();
                _root = new GameObject("SSMP Cocoon Icons") { layer = spool.gameObject.layer };
                _root.transform.SetParent(spool.transform, false);
            }

            _root.transform.localPosition = First + new Vector3(looks.Rights[0], looks.Ups[0], 0f);
            _root.transform.localScale = Vector3.one * looks.Sizes[0];

            while (_icons.Count < fills.Count) Add(spool);
            for (var i = 0; i < _icons.Count; i++) {
                var (back, fill, glow, cropped) = _icons[i];
                var shown = i < fills.Count;
                back.transform.parent.gameObject.SetActive(shown);
                if (!shown) continue;

                var rows = Mathf.RoundToInt(Mathf.Clamp01(fills[i]) * Height);
                if (cropped[0] != rows) {
                    cropped[0] = rows;
                    fill.sprite = rows > 0 ? Cropped(rows) : null;
                }

                var full = fills[i] >= 1f;
                glow.enabled = full;
                if (full) {
                    var colour = looks.Full;
                    colour.a = 0.65f + 0.3f * Mathf.Sin(Time.unscaledTime * 4f);
                    glow.color = colour;
                }
            }

            var say = string.Join(",", fills.Select(f => Mathf.RoundToInt(f * 100)));
            if (say == _said) return;

            _said = say;
            var at = cameras!.hudCamera.WorldToViewportPoint(_root.transform.position);
            TestEventLog.Log(
                "run_icons", ("percent", say), ("viewportX", at.x), ("viewportY", at.y), ("hud", cameras.IsHudVisible)
            );
        } catch (Exception e) {
            Logger.Warn($"Could not show the carried cocoons: {e.Message}");
        }
    }

    private void Add(SilkSpool spool) {
        // Drawn with the spool, and above it
        var beside = spool.GetComponentsInChildren<MeshRenderer>(true).FirstOrDefault();
        var one = new GameObject("Cocoon") { layer = _root!.layer };
        one.transform.SetParent(_root.transform, false);
        one.transform.localPosition = new Vector3(Apart * _icons.Count, 0f, 0f);

        var glow = Part("Glow", Glow(), 0, Vector3.zero);
        var back = Part("Back", Shape(), 1, new Vector3(0f, -Tall / 2f, 0f));
        back.color = new Color(0.75f, 0.8f, 0.88f, 0.3f);
        var fill = Part("Fill", null, 2, new Vector3(0f, -Tall / 2f, 0f));
        fill.color = new Color(0.82f, 0.87f, 0.95f, 1f);
        _icons.Add((back, fill, glow, [0]));

        SpriteRenderer Part(string name, Sprite? sprite, int order, Vector3 at) {
            var part = new GameObject(name) { layer = one.layer };
            part.transform.SetParent(one.transform, false);
            part.transform.localPosition = at;
            var renderer = part.AddComponent<SpriteRenderer>();
            renderer.sprite = sprite;
            if (beside != null) {
                renderer.sortingLayerID = beside.sortingLayerID;
                renderer.sortingOrder = beside.sortingOrder + 10 + order;
            }

            return renderer;
        }
    }

    /// <summary>The lower rows of the shape, standing on the same spot.</summary>
    private Sprite Cropped(int rows) {
        if (_crops.TryGetValue(rows, out var sprite) && sprite != null) return sprite;

        sprite = Sprite.Create(
            Shape().texture, new Rect(0, 0, Width, rows), new Vector2(0.5f, 0f), PerUnit, 0, SpriteMeshType.FullRect
        );
        _crops[rows] = sprite;
        return sprite;
    }

    /// <summary>A cocoon: an egg that is wound with thread and hangs on one. The pivot is at its bottom.</summary>
    public static Sprite Shape() {
        if (_shape != null) return _shape;

        var texture = Draw(Width, Height, (x, y) => {
            var up = y / (Height - 1f);
            var side = Mathf.Abs(x - (Width - 1) / 2f);
            // Widest a little below the middle, the top eighth is the thread
            if (up > 0.86f) return Mathf.Clamp01(1.5f * Fine - side);

            var middle = (up - 0.43f) / 0.43f;
            var half = Width * 0.42f * Mathf.Sqrt(Mathf.Max(0f, 1f - middle * middle)) * (1f - 0.15f * middle);
            var inside = Mathf.Clamp01(half - side);
            // The windings
            var wound = Mathf.Repeat(y + x * 0.35f, 11f * Fine) < 1.6f * Fine ? 0.55f : 1f;
            return inside * wound;
        });
        _shape = Sprite.Create(
            texture, new Rect(0, 0, Width, Height), new Vector2(0.5f, 0f), PerUnit, 0, SpriteMeshType.FullRect
        );
        return _shape;
    }

    public static Sprite Glow() {
        if (_glow != null) return _glow;

        const int size = 176;
        var texture = Draw(size, size, (x, y) => {
            var far = new Vector2(x - (size - 1) / 2f, y - (size - 1) / 2f).magnitude / (size / 2f);
            return Mathf.Clamp01(1f - far) * 1.4f;
        });
        _glow = Sprite.Create(texture, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 200f);
        return _glow;
    }

    public static Texture2D Draw(int width, int height, Func<int, int, float> alpha) {
        var texture = new Texture2D(width, height, TextureFormat.RGBA32, true) {
            wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear
        };
        var pixels = new Color[width * height];
        for (var y = 0; y < height; y++) {
            for (var x = 0; x < width; x++) pixels[y * width + x] = new Color(1f, 1f, 1f, Mathf.Clamp01(alpha(x, y)));
        }

        texture.SetPixels(pixels);
        texture.Apply();
        return texture;
    }

    public void Clear() {
        if (_root != null) Object.Destroy(_root);
        _root = null;
        _icons.Clear();
        _said = "";
    }
}
