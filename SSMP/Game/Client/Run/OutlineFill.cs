// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections.Generic;
using UnityEngine;

namespace SSMP.Game.Client.Run;

/// <summary>
/// A thin soft edge of light around her own shape, taken from the very frame that is drawn: copies of it in one colour,
/// moved a little to all sides and put behind her. It is light up to a level and thin and dark above; the level rises
/// from the feet to the horns as the cocoon fills. Full, it is closed all round and breathes slowly.
/// </summary>
[DefaultExecutionOrder(1001)]
internal class OutlineFill : ProgressAura {
    private const int Ways = 8;
    private const float Width = 0.04f;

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
    private float _level, _flash, _fill, _time, _low;
    private bool _started;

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
        }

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
        var level = Full || _level > 0.995f ? float.MaxValue : from + height * _level;

        var pulse = Full ? 0.5f + 0.5f * Mathf.Sin(_time * 3f) : 0f;
        var width = Width * Size * (1f + 0.25f * pulse) / size;
        var strength = Mathf.Clamp01(Strength);
        var dark = Carry.maxColorComponent < 0.45f;

        _points.Clear();
        _uvs.Clear();
        _colours.Clear();
        _triangles.Clear();
        // Under the level: light, with a fainter rim around it
        Ring(width, Faint(Whole, 0.3f * strength), float.MinValue, level);
        Ring(width * 2.2f, Faint(Whole, (0.09f + 0.05f * pulse) * strength), float.MinValue, level);
        // Above: thin and dark, with a trace of a pale edge to be seen in dark rooms
        if (level < float.MaxValue) {
            if (dark && Rim > 0f) {
                Ring(width * 1.2f, Faint(new Color(0.8f, 0.79f, 0.92f), 0.08f * Rim * strength), level, float.MaxValue);
            }

            Ring(width * 0.65f, Faint(Carry, 0.6f * strength), level, float.MaxValue);
        }

        // New silk or lost: a short light where the level is
        if (_flash > 0f && level < float.MaxValue) {
            Ring(width * 2.6f, Faint(Color.white, 0.3f * _flash * strength), level - 0.12f, level + 0.12f);
        }

        _mesh.Clear();
        _mesh.SetVertices(_points);
        _mesh.SetUVs(0, _uvs);
        _mesh.SetColors(_colours);
        _mesh.SetTriangles(_triangles, 0);

        void Ring(float away, Color32 colour, float above, float below) {
            for (var way = 0; way < Ways; way++) {
                var angle = way * Mathf.PI * 2f / Ways;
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
