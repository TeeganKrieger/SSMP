// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections.Generic;
using UnityEngine;

namespace SSMP.Game.Client.Run;

/// <summary>
/// A soft edge around her own shape, taken from the very frame that is drawn: copies of it in one colour, moved a little
/// to all sides and put behind her. Empty it is a wide black halo; as the cocoon fills it fades over silver to white and
/// grows stronger. Full it is a wide glow that breathes slowly, after one sweep from the feet to the tips.
/// </summary>
[DefaultExecutionOrder(1001)]
internal class OutlineFill : MonoBehaviour {
    private const float Width = 0.045f;

    /// <summary>The step in depth behind her.</summary>
    private const float Step = 0.001f;

    /// <summary>The colour of an empty cocoon and that of a full one.</summary>
    private static readonly Color Carry = Color.black, Whole = new(0.96f, 0.97f, 1f);

    /// <summary>How long the sweep takes as it becomes full.</summary>
    private const float SweepSeconds = 0.5f;

    // The look at these fills; in between it goes evenly from one to the next. Outside lies the halo in the carry color,
    // which fades out; inside grows the light line: how light it is, how far it reaches (in widths), and how dense one copy
    // of each of its three layers is. As one stands against the other, neither is lost where the room is as bright.
    private static readonly float[] Fills = [0f, 0.2f, 0.4f, 0.6f, 0.8f, 0.95f, 1f];
    private static readonly float[] Halos = [1f, 0.85f, 0.6f, 0.3f, 0f, 0f, 0f];
    private static readonly float[] Shades = [0.4f, 0.55f, 0.74f, 0.86f, 0.94f, 0.98f, 1f];
    private static readonly float[] Reaches = [1.5f, 1.7f, 2f, 2.4f, 3f, 3.5f, 3.6f];
    private static readonly float[] Outer = [0f, 0f, 0.008f, 0.02f, 0.035f, 0.045f, 0.047f];
    private static readonly float[] Middle = [0f, 0.02f, 0.045f, 0.065f, 0.085f, 0.095f, 0.098f];
    private static readonly float[] Inner = [0f, 0.15f, 0.23f, 0.26f, 0.28f, 0.3f, 0.31f];

    /// <summary>How far the halo reaches, in widths.</summary>
    private const float Halo = 3.4f;

    private static readonly Dictionary<Texture, Material> Materials = new();

    private readonly List<Vector3> _points = [];
    private readonly List<Vector2> _uvs = [];
    private readonly List<Color32> _colours = [];
    private readonly List<int> _triangles = [];
    private readonly Vector3[] _corner = new Vector3[8];
    private readonly Vector2[] _cornerUv = new Vector2[8];

    /// <summary>How full the cocoon is, from 0 to 1, and whether it is full.</summary>
    public float Fill;

    public bool Full;

    private Transform _carrier = null!;
    private Renderer _look = null!;
    private Mesh _mesh = null!;
    private MeshRenderer _renderer = null!;
    private Transform _shape = null!;
    private tk2dSprite? _sprite;
    private float _level, _flash, _fill, _time, _sweep = 2f;
    private bool _started, _wasFull;

    public void Make(Renderer look, Transform carrier) {
        _look = look;
        _carrier = carrier;
        _sprite = carrier.GetComponent<tk2dSprite>();
        _mesh = new Mesh();
        _mesh.MarkDynamic();
        var part = new GameObject("Shape") { layer = look.gameObject.layer == 2 ? 0 : look.gameObject.layer };
        part.transform.SetParent(transform, false);
        part.AddComponent<MeshFilter>().sharedMesh = _mesh;
        _renderer = part.AddComponent<MeshRenderer>();
        _renderer.sharedMaterial = Flat(Texture2D.whiteTexture);
        _renderer.sortingLayerID = look.sortingLayerID;
        _renderer.sortingOrder = look.sortingOrder;
        _shape = part.transform;
    }

    private void LateUpdate() {
        if (_carrier == null || _sprite == null) return;

        var passed = Time.deltaTime;
        var definition = _sprite.CurrentSprite;
        var material = definition == null ? null
            : definition.materialInst != null ? definition.materialInst : definition.material;
        _renderer.enabled = _look.enabled && material != null && material.mainTexture != null;
        if (!_renderer.enabled) return;

        _renderer.sharedMaterial = Flat(material!.mainTexture!);
        // Where she is drawn, a little behind her
        _shape.position = _carrier.position + new Vector3(0f, 0f, Step);
        _shape.rotation = _carrier.rotation;
        _shape.localScale = _carrier.lossyScale;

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
        var size = Mathf.Max(0.01f, Mathf.Abs(_carrier.lossyScale.y));
        var pulse = Full ? 0.5f + 0.5f * Mathf.Sin(_time * 3f) : 0f;
        var width = Width * (1f + 0.25f * pulse) / size;

        _points.Clear();
        _uvs.Clear();
        _colours.Clear();
        _triangles.Clear();

        if (Full) {
            Ring(width, Faint(Whole, 0.45f), float.MinValue, float.MaxValue, 8);
            Ring(width * 2f, Faint(Whole, 0.14f + 0.06f * pulse), float.MinValue, float.MaxValue, 12);
            Ring(width * 3.2f, Faint(Whole, 0.08f + 0.05f * pulse), float.MinValue, float.MaxValue, 12);
            Ring(width * 4.6f, Faint(Whole, 0.04f + 0.025f * pulse), float.MinValue, float.MaxValue, 12);
        } else {
            // Empty a wide black halo; with the fill a light line grows inside it and the halo goes
            var bright = 1f + 0.4f * _flash;
            var colour = Color.Lerp(Shade(At(Shades, _level)), Color.white, 0.3f * _flash);
            var halo = At(Halos, _level);
            if (halo > 0f) {
                // A thin cool grey edge outside the halo, or it is lost in a dark room. It is drawn first: the halo covers
                // all of it but that edge
                Band(Halo + 0.45f, new Color(0.42f, 0.49f, 0.60f), 0.065f * halo, 12);

                Band(Halo, Carry, 0.05f * halo, 12);
                Band(Halo * 0.66f, Carry, 0.085f * halo, 12);
                Band(Halo * 0.36f, Carry, 0.22f * halo, 8);
            }

            var reach = At(Reaches, _level);
            Band(reach, colour, At(Outer, _level) * bright, 12);
            Band(reach * 0.66f, colour, At(Middle, _level) * bright, 12);
            Band(Mathf.Max(1.1f, reach * 0.36f), colour, At(Inner, _level) * bright, 8);

            void Band(float away, Color shade, float alpha, int ways) =>
                Ring(width * away, Faint(shade, alpha), float.MinValue, float.MaxValue, ways);
        }

        // Becoming full: one short bright sweep from the feet to the tips
        if (_sweep < 1f) {
            var box = _sprite.GetBounds();
            var at = box.min.y + box.size.y * 1.1f * _sweep;
            Ring(width * 2.8f, Faint(Color.white, 0.6f), at - 0.2f, at + 0.2f, 8);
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

    /// <summary>A value of one of the tables at this fill.</summary>
    private static float At(float[] values, float fill) {
        var i = 1;
        while (i < Fills.Length - 1 && fill > Fills[i]) i++;
        return Mathf.Lerp(values[i - 1], values[i], Mathf.InverseLerp(Fills[i - 1], Fills[i], fill));
    }

    /// <summary>
    /// Between the carry color (0) and the full one (1). Between black and white the silver is a touch cool, as a plain
    /// grey looks brown or lilac.
    /// </summary>
    private Color Shade(float along) {
        var colour = Color.Lerp(Carry, Whole, along);
        var cool = Mathf.Clamp01(4f * along * (1f - along));
        colour.r *= 1f - 0.04f * cool;
        colour.b = Mathf.Min(1f, colour.b * (1f + 0.035f * cool));
        return colour;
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
