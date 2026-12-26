// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections.Generic;
using UnityEngine;

namespace SSMP.Game.Client.Run;

/// <summary>
/// A soft edge around her own shape, taken from the very frame that is drawn: copies of it in one colour, moved a little
/// to all sides and put behind her. It is light up to a level and a wider dark smoke above; the level rises from the
/// feet to the root of the horns as the cocoon fills. Only full does the light close over the horns, wider, breathing
/// slowly, after one sweep from the feet to the tips.
/// </summary>
[DefaultExecutionOrder(1001)]
internal class OutlineFill : ProgressAura {
    private const float Width = 0.045f;

    /// <summary>Where the level ends short of full: at the root of the horns, of her height.</summary>
    private const float HornRoot = 0.8f;

    /// <summary>Half the height over which the light turns into the dark, and how long the sweep of full takes.</summary>
    private const float Soft = 0.07f, SweepSeconds = 0.5f;

    private static readonly Dictionary<Texture, Material> Materials = new();

    private readonly List<Vector3> _points = [];
    private readonly List<Vector2> _uvs = [];
    private readonly List<Color32> _colours = [];
    private readonly List<int> _triangles = [];
    private readonly Vector3[] _corner = new Vector3[8];
    private readonly Vector2[] _cornerUv = new Vector2[8];

    private Mesh _mesh = null!;
    private MeshRenderer _renderer = null!;
    private Transform _shape = null!;
    private tk2dSprite? _sprite;
    private AuraPose _pose = null!;
    private float _level, _flash, _fill, _time, _low, _sweep = 2f;
    private bool _started, _wasFull;

    public override void Make(Renderer look, Transform carrier) {
        base.Make(look, carrier);
        _pose = new AuraPose(carrier);
        _sprite = carrier.GetComponent<tk2dSprite>();
        _mesh = new Mesh();
        _mesh.MarkDynamic();
        var part = Part("Shape", Step, _mesh, Flat(Texture2D.whiteTexture));
        _shape = part.transform;
        _renderer = part.GetComponent<MeshRenderer>();
    }

    private void LateUpdate() {
        if (Carrier == null || _sprite == null) return;

        var passed = Time.deltaTime;
        _pose.Update(passed);
        var definition = _sprite.CurrentSprite;
        var material = definition == null ? null
            : definition.materialInst != null ? definition.materialInst : definition.material;
        _renderer.enabled = Look.enabled && material != null && material.mainTexture != null && _pose.StandingHeight > 0f;
        if (!_renderer.enabled) return;

        _renderer.sharedMaterial = Flat(material!.mainTexture!);
        // Where she is drawn, a little behind her
        _shape.position = Carrier.position + new Vector3(0f, 0f, Step);
        _shape.rotation = Carrier.rotation;
        _shape.localScale = Carrier.lossyScale;

        var fill = Full ? 1f : Mathf.Clamp01(Fill);
        if (!_started) {
            _started = true;
            _level = _fill = fill;
            _wasFull = Full;
        }

        if (Full && !_wasFull) _sweep = 0f;
        _wasFull = Full;
        _sweep += passed / SweepSeconds;

        if (fill > _fill + 0.01f || fill < _fill - 0.01f) _flash = 1f;
        _fill = fill;
        _level += (fill - _level) * (1f - Mathf.Exp(-passed / 0.17f));
        _flash = Mathf.Max(0f, _flash - passed / 0.45f);
        _time += passed;
        Build(definition!);
    }

    private void Build(tk2dSpriteDefinition definition) {
        var scale = _sprite!.scale;
        var size = Mathf.Max(0.01f, Mathf.Abs(Carrier.lossyScale.y));
        // By her height standing, so that the level does not jump with each pose; low on the ground or curled up, by
        // the frame itself, which is calmer there
        var low = _pose.Lie > 0.5f || _pose.Tall < 0.65f ? 1f : 0f;
        _low = Mathf.MoveTowards(_low, low, Time.deltaTime * 5f);
        var box = _sprite.GetBounds();
        var from = Mathf.Lerp(_pose.Ground, box.min.y, _low);
        var height = Mathf.Lerp(_pose.StandingHeight, box.size.y, _low);
        // Full is closed all round; short of it the level stays below the horns
        var level = Full ? float.MaxValue : from + height * HornRoot * _level;

        var pulse = Full ? 0.5f + 0.5f * Mathf.Sin(_time * 3f) : 0f;
        var width = Width * Size * (1f + 0.25f * pulse) / size;
        var strength = Mathf.Clamp01(Strength);
        var light = Whole;
        var dark = Carry;
        // A trace of cool grey in the outer smoke, or it is lost in a dark room
        var smoke = Color.Lerp(Carry, new Color(0.34f, 0.4f, 0.52f), Carry.maxColorComponent < 0.45f ? 0.55f * Rim : 0f);

        _points.Clear();
        _uvs.Clear();
        _colours.Clear();
        _triangles.Clear();

        // Under the level: light, with a fainter rim around it
        var under = level < float.MaxValue ? level - Soft : level;
        Ring(width, Faint(light, 0.45f * strength), float.MinValue, under, 8);
        Ring(width * 2f, Faint(light, (0.14f + 0.06f * pulse) * strength), float.MinValue, under, 12);
        if (level < float.MaxValue) {
            // A short soft step from the light to the dark
            const int slices = 3;
            for (var i = 0; i < slices; i++) {
                var part = (i + 0.5f) / slices;
                var above = level - Soft + 2f * Soft * i / slices;
                var below = level - Soft + 2f * Soft * (i + 1) / slices;
                var colour = Color.Lerp(light, dark, part);
                Ring(width * (1f + 0.3f * part), Faint(colour, Mathf.Lerp(0.45f, 0.26f, part) * strength), above, below, 8);
                Ring(width * (2f + 0.4f * part), Faint(colour, Mathf.Lerp(0.14f, 0.09f, part) * strength), above, below, 12);
            }

            // Above: a soft dark smoke, clearly wider than her own line
            Ring(width * 1.3f, Faint(dark, 0.26f * strength), level + Soft, float.MaxValue, 8);
            Ring(width * 2.4f, Faint(smoke, 0.11f * strength), level + Soft, float.MaxValue, 12);
            // A tiny brighter spot where the level meets her sides
            Ring(width * 1.3f, Faint(Color.white, 0.55f * strength), level - 0.025f, level + 0.025f, 8);
        } else {
            // Full: a wider glow
            Ring(width * 3.2f, Faint(light, (0.08f + 0.05f * pulse) * strength), float.MinValue, level, 12);
            Ring(width * 4.6f, Faint(light, (0.04f + 0.025f * pulse) * strength), float.MinValue, level, 12);
        }

        // New silk or lost: a short light where the level is
        if (_flash > 0f && level < float.MaxValue) {
            Ring(width * 2.6f, Faint(Color.white, 0.25f * _flash * strength), level - 0.12f, level + 0.12f, 8);
        }

        // Becoming full: one short bright sweep from the feet to the tips
        if (_sweep < 1f) {
            var at = from + height * 1.1f * _sweep;
            Ring(width * 2.8f, Faint(Color.white, 0.6f * strength), at - 0.2f, at + 0.2f, 8);
        }

        _mesh.Clear();
        _mesh.SetVertices(_points);
        _mesh.SetUVs(0, _uvs);
        _mesh.SetColors(_colours);
        _mesh.SetTriangles(_triangles, 0);

        void Ring(float away, Color32 colour, float above, float below, int ways) {
            for (var way = 0; way < ways; way++) {
                var angle = way * Mathf.PI * 2f / ways;
                var moved = new Vector3(Mathf.Cos(angle) * away, Mathf.Sin(angle) * away, 0f);
                var indices = definition.indices;
                for (var i = 0; i + 2 < indices.Length; i += 3) {
                    var count = 0;
                    for (var j = 0; j < 3; j++) {
                        var index = indices[i + j];
                        _corner[count] = Vector3.Scale(definition.positions[index], scale);
                        _cornerUv[count++] = definition.uvs[index];
                    }

                    Cut(count, above, below, moved, colour);
                }
            }
        }
    }

    /// <summary>Add the part of one triangle that lies between two heights, moved to its side.</summary>
    private void Cut(int count, float above, float below, Vector3 moved, Color32 colour) {
        // Clip at the lower height into the second half of the arrays, then at the upper one into the mesh
        var kept = 4;
        for (var i = 0; i < count; i++) {
            var j = (i + 1) % count;
            Vector3 a = _corner[i], b = _corner[j];
            if (a.y >= above) {
                _corner[kept] = a;
                _cornerUv[kept++] = _cornerUv[i];
            }

            if (a.y >= above == b.y >= above) continue;

            var along = (above - a.y) / (b.y - a.y);
            _corner[kept] = Vector3.Lerp(a, b, along);
            _cornerUv[kept++] = Vector2.Lerp(_cornerUv[i], _cornerUv[j], along);
        }

        var first = _points.Count;
        for (var i = 4; i < kept; i++) {
            var j = i + 1 < kept ? i + 1 : 4;
            Vector3 a = _corner[i], b = _corner[j];
            if (a.y <= below) Add(a, _cornerUv[i]);
            if (a.y <= below == b.y <= below) continue;

            var along = (below - a.y) / (b.y - a.y);
            Add(Vector3.Lerp(a, b, along), Vector2.Lerp(_cornerUv[i], _cornerUv[j], along));
        }

        for (var i = first + 1; i < _points.Count - 1; i++) {
            _triangles.Add(first);
            _triangles.Add(i);
            _triangles.Add(i + 1);
        }

        void Add(Vector3 point, Vector2 uv) {
            _points.Add(point + moved);
            _uvs.Add(uv);
            _colours.Add(colour);
        }
    }

    private static Color32 Faint(Color colour, float alpha) {
        colour.a = Mathf.Clamp01(alpha);
        return colour;
    }

    /// <summary>A material that draws only the shape of a sheet of frames, in the colour of the points.</summary>
    private static Material Flat(Texture texture) {
        if (Materials.TryGetValue(texture, out var made) && made != null) return made;

        made = new Material(Shader.Find("GUI/Text Shader") ?? Shader.Find("Sprites/Default")) {
            mainTexture = texture
        };
        Materials[texture] = made;
        return made;
    }

    private void OnDestroy() {
        if (_mesh != null) Destroy(_mesh);
    }
}
