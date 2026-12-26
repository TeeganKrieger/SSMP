// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using HutongGames.PlayMaker.Actions;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client.Run;

/// <summary>
/// The game's cursed vines in metal: no shader of the game is known to do that, so the pictures the vines are drawn from
/// are recoloured. Only the parts of the atlas that are drawn are copied, each into a small texture of its own: the
/// brightness of the drawing is mapped onto a ramp from dark outlines to narrow highlights, with a light edge to stand
/// out from the dark. Done a little in each frame, ahead of time where possible, kept in memory only.
/// </summary>
internal static class InfestMetal {
    /// <summary>The work of one frame ends after this.</summary>
    private const float FrameMs = 4f;

    private const float RimMix = 0.75f;

    /// <summary>The colours from the darkest to the brightest part of the drawing, and that of the edge.</summary>
    private class Metal(Color32 rim, params Color32[] stops) {
        public readonly Color32 Rim = rim;
        public readonly Color32[] Table = Enumerable.Range(0, 256).Select(i => At(stops, i / 255f)).ToArray();

        private static Color32 At(Color32[] stops, float t) {
            // Bent downwards: a gray body, and only little of it shines
            var at = Mathf.Pow(t, 1.3f);
            float[] places = [0f, 0.25f, 0.55f, 0.8f, 1f];
            var i = 0;
            while (i < places.Length - 2 && at > places[i + 1]) i++;
            return Color32.Lerp(stops[i], stops[i + 1], (at - places[i]) / (places[i + 1] - places[i]));
        }
    }

    private static Color32 C(byte r, byte g, byte b) => new(r, g, b, 255);

    private static readonly Dictionary<string, Metal> Metals = new() {
        // The steel of the lying cocoon: its blue gray up to its glint
        ["steel"] = new Metal(
            C(196, 212, 236), C(14, 17, 27), C(62, 74, 98), C(117, 133, 158), C(184, 201, 224), C(247, 252, 255)
        ),
        ["silver"] = new Metal(
            C(255, 255, 255), C(40, 46, 62), C(112, 122, 142), C(180, 190, 205), C(232, 240, 250), C(255, 255, 255)
        ),
        ["dark steel"] = new Metal(
            C(170, 188, 214), C(8, 9, 14), C(28, 34, 48), C(58, 66, 82), C(110, 124, 146), C(208, 222, 242)
        ),
        ["bronze"] = new Metal(
            C(232, 196, 134), C(24, 12, 8), C(84, 52, 40), C(150, 98, 52), C(216, 166, 98), C(255, 236, 190)
        ),
        ["black"] = new Metal(
            C(130, 126, 160), C(2, 2, 5), C(10, 10, 18), C(24, 22, 32), C(52, 50, 68), C(132, 128, 156)
        ),
        ["white"] = new Metal(
            C(255, 255, 255), C(118, 126, 150), C(175, 182, 200), C(215, 220, 232), C(242, 244, 250), C(255, 255, 255)
        )
    };

    private class Piece {
        public Texture2D Source = null!;
        public RectInt Area;
        public Color32[]? Pixels;
        /// <summary>Null until it is made.</summary>
        public Texture2D? Made;
        public Vector2[]? Uvs;
        public tk2dSpriteDefinition? Definition;
        public Sprite? Sprite, MadeSprite;
    }

    private static readonly Dictionary<object, Piece> Pieces = new();
    private static readonly Queue<Piece> Waiting = new();

    /// <summary>The darkest and brightest of a source, the same for all its parts: else frames would flicker.</summary>
    private static readonly Dictionary<Texture2D, (int Low, int High)> Ranges = new();

    private static string _tone = "";
    private static bool _working, _prepared;
    private static int _generation;

    public static bool Has(string tone) => Metals.ContainsKey(tone);

    public static Color32 ParticleColour(string tone) => Metals[tone].Table[190];

    /// <summary>Drops everything made, when the tone changes or the session ends.</summary>
    public static void Free() {
        _generation++;
        foreach (var piece in Pieces.Values) {
            if (piece.MadeSprite != null) Object.Destroy(piece.MadeSprite);
            if (piece.Made != null) Object.Destroy(piece.Made);
        }

        Pieces.Clear();
        Waiting.Clear();
        Ranges.Clear();
        _working = _prepared = false;
        _tone = "";
    }

    private static void Use(string tone) {
        if (_tone == tone) return;

        Free();
        _tone = tone;
    }

    /// <summary>
    /// Makes what the bar, the Bind and its burst are drawn from before it is first seen, so that nothing waits at the
    /// moment a cocoon is taken. Once per tone; false while the game's objects are not all there.
    /// </summary>
    public static void Prepare(GameObject? bar, PlayMakerFSM? bind) {
        var tone = LooksSettings.Current.InfestColour;
        if (!Has(tone)) return;

        Use(tone);
        if (_prepared || bar == null || bind == null) return;

        _prepared = true;
        Gather(bar, "Spool Cursed");
        Gather(bind.FsmVariables.GetFsmGameObject("Cursed Bind")?.Value, "Bind Cursed");
        var burst = bind.FsmStates.FirstOrDefault(s => s.Name == "Cursed Damage")?.Actions
                        .OfType<SpawnObjectFromGlobalPool>().FirstOrDefault()?.gameObject?.Value;
        Gather(burst, null);
    }

    /// <param name="root">The object whose pictures are needed, with its children.</param>
    /// <param name="clips">How the clips to prepare start, null for the one that plays by itself.</param>
    private static void Gather(GameObject? root, string? clips) {
        if (root == null) return;

        foreach (var animator in root.GetComponentsInChildren<tk2dSpriteAnimator>(true)) {
            var wanted = clips == null
                ? [animator.DefaultClip]
                : animator.Library == null
                    ? []
                    : animator.Library.clips.Where(c => c.name.StartsWith(clips, StringComparison.Ordinal)).ToArray();
            foreach (var clip in wanted) {
                if (clip?.frames == null) continue;

                foreach (var frame in clip.frames) {
                    if (frame.spriteCollection == null) continue;

                    Find(frame.spriteCollection.inst.spriteDefinitions[frame.spriteId]);
                }
            }
        }

        foreach (var renderer in root.GetComponentsInChildren<SpriteRenderer>(true)) {
            if (renderer.sprite != null) Find(renderer.sprite);
        }
    }

    /// <summary>The recoloured part of a tk2d sprite and its places in it, false while it is not made.</summary>
    public static bool TryGet(tk2dSpriteDefinition definition, out Texture2D texture, out Vector2[] uvs) {
        Use(LooksSettings.Current.InfestColour);
        var piece = Find(definition);
        texture = piece?.Made!;
        uvs = piece?.Uvs!;
        return texture != null;
    }

    /// <summary>The recoloured sprite, null while it is not made.</summary>
    public static Sprite? Get(Sprite sprite) {
        Use(LooksSettings.Current.InfestColour);
        return Find(sprite)?.MadeSprite;
    }

    private static Piece? Find(tk2dSpriteDefinition definition) {
        if (Pieces.TryGetValue(definition, out var piece)) return piece;

        var material = definition.materialInst != null ? definition.materialInst : definition.material;
        if (material == null || material.mainTexture is not Texture2D source || definition.uvs is not { Length: > 0 }) {
            return null;
        }

        var size = new Vector2(source.width, source.height);
        var low = definition.uvs.Aggregate(Vector2.Min);
        var high = definition.uvs.Aggregate(Vector2.Max);
        var x = System.Math.Max(0, Mathf.FloorToInt(low.x * size.x));
        var y = System.Math.Max(0, Mathf.FloorToInt(low.y * size.y));
        var area = new RectInt(
            x, y, System.Math.Min(source.width, Mathf.CeilToInt(high.x * size.x)) - x,
            System.Math.Min(source.height, Mathf.CeilToInt(high.y * size.y)) - y
        );
        if (area.width <= 0 || area.height <= 0) return null;

        piece = new Piece {
            Source = source, Area = area, Definition = definition,
            Uvs = definition.uvs.Select(
                uv => new Vector2((uv.x * size.x - area.x) / area.width, (uv.y * size.y - area.y) / area.height)
            ).ToArray()
        };
        return Queue(definition, piece);
    }

    private static Piece? Find(Sprite sprite) {
        if (Pieces.TryGetValue(sprite, out var piece)) return piece;
        // A sprite packed by its outline has no rectangle of its own to copy
        if (sprite.packed && sprite.packingMode == SpritePackingMode.Tight || sprite.texture == null) return null;

        var rect = sprite.textureRect;
        var area = new RectInt((int) rect.x, (int) rect.y, (int) rect.width, (int) rect.height);
        return area.width <= 0 || area.height <= 0
            ? null
            : Queue(sprite, new Piece { Source = sprite.texture, Area = area, Sprite = sprite });
    }

    private static Piece Queue(object key, Piece piece) {
        Pieces[key] = piece;
        Waiting.Enqueue(piece);
        if (!_working) {
            _working = true;
            MonoBehaviourUtil.Instance.StartCoroutine(Work(_generation));
        }

        return piece;
    }

    private static IEnumerator Work(int generation) {
        var frame = Stopwatch.StartNew();
        double worked = 0;
        long pixels = 0;
        int count = 0, frames = 1;
        while (generation == _generation && Waiting.Count > 0) {
            var batch = Waiting.ToList();
            Waiting.Clear();
            var histograms = new Dictionary<Texture2D, int[]>();

            foreach (var piece in batch) {
                Guarded(() => {
                    piece.Pixels = Read(piece.Source, piece.Area);
                    if (Ranges.ContainsKey(piece.Source)) return;

                    if (!histograms.TryGetValue(piece.Source, out var histogram)) {
                        histograms[piece.Source] = histogram = new int[256];
                    }

                    foreach (var p in piece.Pixels) {
                        if (p.a > 128 && !Red(p)) histogram[Light(p)]++;
                    }
                });
                if (frame.Elapsed.TotalMilliseconds < FrameMs) continue;

                worked += frame.Elapsed.TotalMilliseconds;
                frames++;
                yield return null;
                if (generation != _generation) yield break;

                frame.Restart();
            }

            foreach (var pair in histograms) Ranges[pair.Key] = Range(pair.Value);

            foreach (var piece in batch) {
                Guarded(() => Make(piece));
                pixels += piece.Area.width * piece.Area.height;
                count++;
                if (frame.Elapsed.TotalMilliseconds < FrameMs) continue;

                worked += frame.Elapsed.TotalMilliseconds;
                frames++;
                yield return null;
                if (generation != _generation) yield break;

                frame.Restart();
            }
        }

        if (generation != _generation) yield break;

        _working = false;
        TestEventLog.Log(
            "run_infest_metal", ("tone", _tone), ("pieces", count), ("mb", pixels * 4 / 1048576.0),
            ("ms", worked + frame.Elapsed.TotalMilliseconds), ("frames", frames)
        );
    }

    /// <summary>A part of a texture that cannot be read itself, through the graphics card.</summary>
    private static Color32[] Read(Texture2D source, RectInt area) {
        var target = RenderTexture.GetTemporary(area.width, area.height, 0, RenderTextureFormat.ARGB32);
        var before = RenderTexture.active;
        var copy = new Texture2D(area.width, area.height, TextureFormat.RGBA32, false);
        try {
            var size = new Vector2(source.width, source.height);
            Graphics.Blit(
                source, target, new Vector2(area.width / size.x, area.height / size.y),
                new Vector2(area.x / size.x, area.y / size.y)
            );
            RenderTexture.active = target;
            copy.ReadPixels(new Rect(0, 0, area.width, area.height), 0, 0);
            return copy.GetPixels32();
        } finally {
            RenderTexture.active = before;
            RenderTexture.ReleaseTemporary(target);
            Object.Destroy(copy);
        }
    }

    private static int Light(Color32 p) => (p.r * 54 + p.g * 183 + p.b * 19) >> 8;

    /// <summary>Her cloak, should it be part of a picture, keeps its colour.</summary>
    private static bool Red(Color32 p) => p.r > 90 && p.r * 5 > p.g * 8 && p.r * 5 > p.b * 7;

    private static (int, int) Range(int[] histogram) {
        var total = histogram.Sum();
        int low = 0, high = 255, sum = 0;
        for (var i = 0; i < 256; i++) {
            sum += histogram[i];
            if (sum <= total * 0.03) low = i;
            if (sum >= total * 0.97) {
                high = i;
                break;
            }
        }

        return (low, System.Math.Max(high, low + 40));
    }

    private static void Make(Piece piece) {
        if (piece.Pixels is not { } from) return;

        piece.Pixels = null;
        var metal = Metals[_tone];
        var (low, high) = Ranges.TryGetValue(piece.Source, out var range) ? range : (0, 255);
        int width = piece.Area.width, height = piece.Area.height;
        var to = new Color32[from.Length];
        for (var y = 0; y < height; y++) {
            for (var x = 0; x < width; x++) {
                var i = y * width + x;
                var p = from[i];
                if (p.a == 0 || Red(p)) {
                    to[i] = p;
                    continue;
                }

                var colour = metal.Table[Mathf.Clamp((Light(p) - low) * 255 / (high - low), 0, 255)];
                // Near the outline of the drawing: a light edge
                if (p.a > 96 && (Clear(x - 2, y) || Clear(x + 2, y) || Clear(x, y - 2) || Clear(x, y + 2))) {
                    colour = Color32.Lerp(colour, metal.Rim, RimMix);
                }

                colour.a = p.a;
                to[i] = colour;
            }
        }

        var made = new Texture2D(width, height, TextureFormat.RGBA32, false) {
            filterMode = piece.Source.filterMode, wrapMode = TextureWrapMode.Clamp, name = "SSMP Infest Metal"
        };
        made.SetPixels32(to);
        made.Apply(false, true);
        piece.Made = made;
        if (piece.Sprite is { } sprite && sprite != null) {
            piece.MadeSprite = Sprite.Create(
                made, new Rect(0, 0, width, height),
                new Vector2(
                    (sprite.pivot.x - sprite.textureRectOffset.x) / width,
                    (sprite.pivot.y - sprite.textureRectOffset.y) / height
                ), sprite.pixelsPerUnit
            );
        }

        return;

        bool Clear(int x, int y) => x < 0 || y < 0 || x >= width || y >= height || from[y * width + x].a < 64;
    }

    private static void Guarded(Action action) {
        try {
            action();
        } catch (Exception e) {
            Logger.Warn($"Could not recolour a picture of the infestation: {e.Message}");
        }
    }
}
