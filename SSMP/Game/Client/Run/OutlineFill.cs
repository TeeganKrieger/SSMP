// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections.Generic;
using UnityEngine;

namespace SSMP.Game.Client.Run;

/// <summary>
/// A soft edge around her own shape, taken from the very frame that is drawn: copies of it in one colour, moved a little
/// to all sides and put behind her. Empty it is a dark smoke; as the cocoon fills it fades over silver to white and grows
/// wider and stronger. Full it is a wide glow that breathes slowly, after one sweep from the feet to the tips.
/// </summary>
[DefaultExecutionOrder(1001)]
internal class OutlineFill : ProgressAura {
    private const float Width = 0.045f;

    /// <summary>How long the sweep takes as it becomes full.</summary>
    private const float SweepSeconds = 0.5f;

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
    private float _level, _flash, _fill, _time, _sweep = 2f;
    private bool _started, _wasFull;

    public override void Make(Renderer look, Transform carrier) {
        base.Make(look, carrier);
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
        var definition = _sprite.CurrentSprite;
        var material = definition == null ? null
            : definition.materialInst != null ? definition.materialInst : definition.material;
        _renderer.enabled = Look.enabled && material != null && material.mainTexture != null;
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

        if (Mathf.Abs(fill - _fill) > 0.01f) _flash = 1f;
        _fill = fill;
        _level += (fill - _level) * (1f - Mathf.Exp(-passed / 0.17f));
        _flash = Mathf.Max(0f, _flash - passed / 0.45f);
        _time += passed;
        Build(definition!);
    }

    private void Build(tk2dSpriteDefinition definition) {
        var scale = _sprite!.scale;
        var size = Mathf.Max(0.01f, Mathf.Abs(Carrier.lossyScale.y));
        var pulse = Full ? 0.5f + 0.5f * Mathf.Sin(_time * 3f) : 0f;
        var width = Width * Size * (1f + 0.25f * pulse) / size;
        var strength = Mathf.Clamp01(Strength);

        _points.Clear();
        _uvs.Clear();
        _colours.Clear();
        _triangles.Clear();

        if (Full) {
            Ring(width, Faint(Whole, 0.45f * strength), float.MinValue, float.MaxValue, 8);
            Ring(width * 2f, Faint(Whole, (0.14f + 0.06f * pulse) * strength), float.MinValue, float.MaxValue, 12);
            Ring(width * 3.2f, Faint(Whole, (0.08f + 0.05f * pulse) * strength), float.MinValue, float.MaxValue, 12);
            Ring(width * 4.6f, Faint(Whole, (0.04f + 0.025f * pulse) * strength), float.MinValue, float.MaxValue, 12);
        } else {
            var colour = Shade(_level);
            var bright = 1f + 0.4f * _flash;
            colour = Color.Lerp(colour, Color.white, 0.3f * _flash);
            // A trace of cool grey where it is dark, or it is lost in a dark room
            var grey = (1f - Mathf.Clamp01(_level * 2f)) * (Carry.maxColorComponent < 0.45f ? Rim : 0f);
            var cool = new Color(0.42f, 0.49f, 0.64f);
            var inner = Color.Lerp(colour, cool, 0.2f * grey);
            var outer = Color.Lerp(colour, cool, 0.75f * grey);
            Ring(
                width * (1.15f + 0.15f * _level), Faint(inner, Mathf.Lerp(0.28f, 0.38f, _level) * bright * strength),
                float.MinValue, float.MaxValue, 8
            );
            Ring(
                width * (2.3f + 0.3f * _level), Faint(outer, Mathf.Lerp(0.14f, 0.12f, _level) * bright * strength),
                float.MinValue, float.MaxValue, 12
            );
            if (_level > 0.3f) {
                Ring(width * 3f, Faint(colour, 0.035f * _level * strength), float.MinValue, float.MaxValue, 12);
            }
        }

        // Becoming full: one short bright sweep from the feet to the tips
        if (_sweep < 1f) {
            var box = _sprite.GetBounds();
            var at = box.min.y + box.size.y * 1.1f * _sweep;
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

    /// <summary>From the carry color over silver to the full one, so that the middle is no flat grey.</summary>
    private Color Shade(float fill) {
        var silver = Color.Lerp(Carry, Whole, 0.5f);
        // Between dark and light a cool, clear silver stands better than the plain middle
        if (Carry.maxColorComponent < 0.45f && Whole.maxColorComponent > 0.8f && Whole.b > 0.8f) {
            silver = new Color(0.56f, 0.64f, 0.8f);
        }

        return fill < 0.5f ? Color.Lerp(Carry, silver, fill * 2f) : Color.Lerp(silver, Whole, fill * 2f - 1f);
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
