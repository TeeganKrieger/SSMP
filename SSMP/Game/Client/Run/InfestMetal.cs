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
/// <para>The bar is drawn by the camera of the display, which shows colours as they are. The Bind and its burst are in
/// the room, whose camera bends the colours of each scene and adds saturation: the pictures for the room are made with
/// the reverse of that, so that the same metal is seen on the screen.</para>
/// </summary>
internal static class InfestMetal {
    /// <summary>The work of one frame ends after this.</summary>
    private const float FrameMs = 4f;

    private const float RimMix = 0.75f;

    /// <summary>In the room the drawing's own outline stays dark: only a trace of the light edge.</summary>
    private const float WorldRimMix = 0.3f;

    /// <summary>
    /// In the room only this much of the tone's colour is kept, and of the reverse of the room's grading for blue only
    /// this much: with all of both the metal was seen as violet navy and light blue (compared in the game with the bar).
    /// </summary>
    private const float WorldChroma = 0.55f, BlueBack = 0.3f;

    /// <summary>A room's colours have changed when a sample of them moved this far.</summary>
    private const float Changed = 0.04f;

    /// <summary>The colours from the darkest to the brightest part of the drawing, and that of the edge.</summary>
    private class Metal(int floor, Color32 rim, params Color32[] stops) {
        /// <summary>How far the dark parts are lifted in the room, where the Bind is large and reads as a tube.</summary>
        public readonly int Floor = floor;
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
            36,
            C(196, 212, 236), C(14, 17, 27), C(62, 74, 98), C(117, 133, 158), C(184, 201, 224), C(247, 252, 255)
        ),
        ["silver"] = new Metal(
            20,
            C(255, 255, 255), C(40, 46, 62), C(112, 122, 142), C(180, 190, 205), C(232, 240, 250), C(255, 255, 255)
        ),
        ["dark steel"] = new Metal(
            28,
            C(170, 188, 214), C(8, 9, 14), C(28, 34, 48), C(58, 66, 82), C(110, 124, 146), C(208, 222, 242)
        ),
        ["bronze"] = new Metal(
            30,
            C(232, 196, 134), C(24, 12, 8), C(84, 52, 40), C(150, 98, 52), C(216, 166, 98), C(255, 236, 190)
        ),
        ["black"] = new Metal(
            0,
            C(130, 126, 160), C(2, 2, 5), C(10, 10, 18), C(24, 22, 32), C(52, 50, 68), C(132, 128, 156)
        ),
        ["white"] = new Metal(
            0,
            C(255, 255, 255), C(118, 126, 150), C(175, 182, 200), C(215, 220, 232), C(242, 244, 250), C(255, 255, 255)
        )
    };

    private class Piece {
        public Texture2D Source = null!;
        /// <summary>Drawn by the camera of the room.</summary>
        public bool World;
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

    private static Grade _grade = Grade.None;
    private static float[]? _seen;
    private static float _lookAt;

    private static string _tone = "";
    private static bool _working, _prepared;
    private static int _generation;

    public static bool Has(string tone) => Metals.ContainsKey(tone);

    public static Color32 ParticleColour(string tone) => InRoom(Metals[tone], Metals[tone].Table[190]);

    /// <summary>
    /// Once a frame: frees the pictures of a tone that is not chosen any more, and makes those for the room anew once
    /// the colours of another room have settled.
    /// </summary>
    public static void Watch(string tone) {
        if (_tone != "" && _tone != tone) Free();
        if (_tone == "" || Time.unscaledTime < _lookAt) return;

        _lookAt = Time.unscaledTime + 0.5f;
        var now = Grade.Read();
        // Still fading from one to another
        var settled = _seen != null && now.Distance(_seen) < 0.01f;
        _seen = now.Sample;
        if (!settled || now.Distance(_grade.Sample) < Changed) return;

        _grade = now;
        foreach (var piece in Pieces.Values.Where(p => p.World && p.Made != null)) Waiting.Enqueue(piece);
        Start();
    }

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
        _seen = null;
        _tone = "";
    }

    private static void Use(string tone) {
        if (_tone == tone) return;

        Free();
        _tone = tone;
        _grade = Grade.Read();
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
        Gather(bar, "Spool Cursed", false);
        Gather(bind.FsmVariables.GetFsmGameObject("Cursed Bind")?.Value, "Bind Cursed", true);
        var burst = bind.FsmStates.FirstOrDefault(s => s.Name == "Cursed Damage")?.Actions
                        .OfType<SpawnObjectFromGlobalPool>().FirstOrDefault()?.gameObject?.Value;
        Gather(burst, null, true);
    }

    /// <param name="root">The object whose pictures are needed, with its children.</param>
    /// <param name="clips">How the clips to prepare start, null for the one that plays by itself.</param>
    /// <param name="world">Whether the camera of the room draws it.</param>
    private static void Gather(GameObject? root, string? clips, bool world) {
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

                    Find(frame.spriteCollection.inst.spriteDefinitions[frame.spriteId], world);
                }
            }
        }

        foreach (var renderer in root.GetComponentsInChildren<SpriteRenderer>(true)) {
            if (renderer.sprite != null) Find(renderer.sprite, world);
        }
    }

    /// <summary>The recoloured part of a tk2d sprite and its places in it, false while it is not made.</summary>
    public static bool TryGet(
        tk2dSpriteDefinition definition, bool world, out Texture2D texture, out Vector2[] uvs
    ) {
        Use(LooksSettings.Current.InfestColour);
        var piece = Find(definition, world);
        texture = piece?.Made!;
        uvs = piece?.Uvs!;
        return texture != null;
    }

    /// <summary>The recoloured sprite, null while it is not made.</summary>
    public static Sprite? Get(Sprite sprite, bool world) {
        Use(LooksSettings.Current.InfestColour);
        return Find(sprite, world)?.MadeSprite;
    }

    private static Piece? Find(tk2dSpriteDefinition definition, bool world) {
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
            Source = source, Area = area, World = world, Definition = definition,
            Uvs = definition.uvs.Select(
                uv => new Vector2((uv.x * size.x - area.x) / area.width, (uv.y * size.y - area.y) / area.height)
            ).ToArray()
        };
        return Queue(definition, piece);
    }

    private static Piece? Find(Sprite sprite, bool world) {
        if (Pieces.TryGetValue(sprite, out var piece)) return piece;
        // A sprite packed by its outline has no rectangle of its own to copy
        if (sprite.packed && sprite.packingMode == SpritePackingMode.Tight || sprite.texture == null) return null;

        var rect = sprite.textureRect;
        var area = new RectInt((int) rect.x, (int) rect.y, (int) rect.width, (int) rect.height);
        return area.width <= 0 || area.height <= 0
            ? null
            : Queue(sprite, new Piece { Source = sprite.texture, Area = area, World = world, Sprite = sprite });
    }

    private static Piece Queue(object key, Piece piece) {
        Pieces[key] = piece;
        Waiting.Enqueue(piece);
        Start();
        return piece;
    }

    private static void Start() {
        if (_working || Waiting.Count == 0) return;

        _working = true;
        MonoBehaviourUtil.Instance.StartCoroutine(Work(_generation));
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
                    // In the room each picture is stretched by itself
                    if (piece.World || Ranges.ContainsKey(piece.Source)) return;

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
        int low = 0, high = 255;
        if (piece.World) {
            var histogram = new int[256];
            foreach (var p in from) {
                if (p.a > 128 && !Red(p)) histogram[Light(p)]++;
            }

            (low, high) = Range(histogram);
        } else if (Ranges.TryGetValue(piece.Source, out var range)) {
            (low, high) = range;
        }

        var table = piece.World ? RoomTable(metal) : metal.Table;
        var rim = piece.World ? InRoom(metal, metal.Rim) : metal.Rim;
        var rimMix = piece.World ? WorldRimMix : RimMix;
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

                var colour = table[Mathf.Clamp((Light(p) - low) * 255 / (high - low), 0, 255)];
                // Near the outline of the drawing: a light edge
                if (p.a > 96 && (Clear(x - 2, y) || Clear(x + 2, y) || Clear(x, y - 2) || Clear(x, y + 2))) {
                    colour = Color32.Lerp(colour, rim, rimMix);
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
        // One made anew for another room takes the place of the old one
        if (piece.Made != null) Object.Destroy(piece.Made);
        if (piece.MadeSprite != null) Object.Destroy(piece.MadeSprite);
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

    /// <summary>
    /// The frames of the Bind are softly shaded and large: most of each stays in the gray body and little shines.
    /// </summary>
    private static Color32[] RoomTable(Metal metal) => Enumerable.Range(0, 256)
        .Select(i => InRoom(metal, metal.Table[Mathf.RoundToInt(Mathf.Pow(i / 255f, 1.8f) * 255f)]))
        .ToArray();

    /// <summary>What to draw in the room so that the wanted metal is seen.</summary>
    private static Color32 InRoom(Metal metal, Color32 colour) {
        var lifted = new Vector3(colour.r, colour.g, colour.b) * ((255 - metal.Floor) / 255f) +
                     Vector3.one * metal.Floor;
        var gray = 0.22f * lifted.x + 0.707f * lifted.y + 0.071f * lifted.z;
        var soft = Vector3.one * gray + (lifted - Vector3.one * gray) * WorldChroma;
        var wanted = new Color32(Byte(soft.x), Byte(soft.y), Byte(soft.z), colour.a);
        var drawn = _grade.Undo(wanted);
        drawn.b = Byte(Mathf.Lerp(drawn.g + wanted.b - wanted.g, drawn.b, BlueBack));
        return drawn;

        static byte Byte(float value) => (byte) Mathf.Clamp(Mathf.RoundToInt(value), 0, 255);
    }

    /// <summary>What the camera of the room does to colours: a curve for each channel, then saturation.</summary>
    private class Grade {
        public static readonly Grade None = new(null, null, null, 1f);

        private readonly AnimationCurve?[] _curves;
        /// <summary>Made when first needed: a grading is read far more often than it is used.</summary>
        private byte[][]? _back;
        private readonly float _saturation;

        /// <summary>A few values that tell one grading from another.</summary>
        public readonly float[] Sample;

        private Grade(AnimationCurve? red, AnimationCurve? green, AnimationCurve? blue, float saturation) {
            _saturation = saturation < 0.05f ? 1f : saturation;
            _curves = [red, green, blue];
            Sample = _curves.SelectMany(c => new[] { 0.1f, 0.3f, 0.5f, 0.7f, 0.9f }.Select(x => c?.Evaluate(x) ?? x))
                           .Append(_saturation).ToArray();
        }

        public static Grade Read() {
            var cameras = GameCameras.SilentInstance;
            var curves = cameras == null ? null : cameras.colorCorrectionCurves;
            return curves == null || !curves.enabled
                ? None
                : new Grade(curves.redChannel, curves.greenChannel, curves.blueChannel, curves.saturation);
        }

        public float Distance(float[] sample) => Sample.Zip(sample, (a, b) => Mathf.Abs(a - b)).Max();

        /// <summary>For each value wanted, the value that the curve turns into the nearest to it.</summary>
        private static byte[] Reverse(AnimationCurve? curve) {
            var out256 = Enumerable.Range(0, 256)
                                   .Select(i => curve == null ? i / 255f : Mathf.Clamp01(curve.Evaluate(i / 255f)))
                                   .ToArray();
            var back = new byte[256];
            for (var wanted = 0; wanted < 256; wanted++) {
                var best = 0;
                for (var i = 1; i < 256; i++) {
                    if (Mathf.Abs(out256[i] - wanted / 255f) < Mathf.Abs(out256[best] - wanted / 255f)) best = i;
                }

                back[wanted] = (byte) best;
            }

            return back;
        }

        /// <summary>The colour that the camera turns into the wanted one, as near as it can.</summary>
        public Color32 Undo(Color32 wanted) {
            // Saturation moves a colour away from its gray and leaves the gray where it is
            var gray = 0.22f * wanted.r + 0.707f * wanted.g + 0.071f * wanted.b;
            var back = _back ??= _curves.Select(Reverse).ToArray();
            return new Color32(Back(0, wanted.r), Back(1, wanted.g), Back(2, wanted.b), wanted.a);

            byte Back(int channel, byte value) =>
                back[channel][Mathf.Clamp(Mathf.RoundToInt(gray + (value - gray) / _saturation), 0, 255)];
        }
    }

    private static void Guarded(Action action) {
        try {
            action();
        } catch (Exception e) {
            Logger.Warn($"Could not recolour a picture of the infestation: {e.Message}");
        }
    }
}
