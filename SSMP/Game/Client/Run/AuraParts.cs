// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Run;

/// <summary>
/// Keeps a copied animated effect of the game going and in one colour: its animation runs once, and it puts its own
/// material back with every frame of it.
/// </summary>
internal class AuraSprite : MonoBehaviour {
    public Color Tint;
    public float Speed = 1f;

    private Material? _material;
    private Renderer? _renderer;
    private tk2dSpriteAnimator? _animator;

    private void Update() {
        if (_animator == null) _animator = GetComponent<tk2dSpriteAnimator>();
        if (_animator == null || _animator.CurrentClip == null) return;

        if (!_animator.Playing) _animator.PlayFromFrame(0);
        _animator.ClipFps = _animator.CurrentClip.fps * Speed;
    }

    /// <summary>Just before it is drawn, after the animation has chosen its frame.</summary>
    private void OnWillRenderObject() {
        if (_renderer == null) _renderer = GetComponent<Renderer>();
        if (_renderer == null || _renderer.sharedMaterial == null) return;

        if (_material != null) _material.color = Tint;
        if (_renderer.sharedMaterial == _material) return;

        // Takes only the shape of the picture: an additive or black picture gets the colour all the same
        var shader = Shader.Find("GUI/Text Shader") ?? Shader.Find("Sprites/Default");
        if (shader == null) return;

        var texture = _renderer.sharedMaterial.mainTexture;
        if (_material == null) _material = new Material(shader) { color = Tint };
        _material.mainTexture = texture;
        _renderer.sharedMaterial = _material;
    }

    private void OnDestroy() {
        if (_material != null) Destroy(_material);
    }
}

/// <summary>
/// Loose silk made here: thin threads that wind slowly around the body and drag behind it. Each is a chain of points that
/// follows its first one, which circles the carrier. The longer kind is finer, slower and fainter.
/// </summary>
internal class AuraThreads : MonoBehaviour {
    private const float Step = 0.001f;

    public float Speed = 1f, Size = 1f;

    private LineRenderer[] _lines = [];
    private Vector3[]?[] _points = [];
    private Material? _material;
    private Color _tint;
    private bool _longer;
    private float _time;

    private int PointCount => _longer ? 32 : 18;
    private float Segment => (_longer ? 0.11f : 0.085f) * Size;

    public void Make(Color tint, Renderer look, bool longer, float amount) {
        _tint = tint;
        _longer = longer;
        var count = Mathf.Clamp(Mathf.RoundToInt(11 * amount), 3, 40);
        _lines = new LineRenderer[count];
        _points = new Vector3[count][];
        _material = new Material(Shader.Find("Sprites/Default"));
        for (var i = 0; i < count; i++) {
            var part = new GameObject("Thread") { layer = look.gameObject.layer == 2 ? 0 : look.gameObject.layer };
            part.transform.SetParent(transform, false);
            var line = part.AddComponent<LineRenderer>();
            line.sharedMaterial = _material;
            line.useWorldSpace = true;
            line.positionCount = PointCount;
            line.widthCurve = AnimationCurve.Linear(0f, 1f, 1f, 0.15f);
            line.sortingLayerID = look.sortingLayerID;
            line.sortingOrder = look.sortingOrder;
            _lines[i] = line;
        }

        Alpha(1f);
    }

    public void Alpha(float strength) {
        var first = Mathf.Clamp01((_longer ? 0.55f : 0.95f) * strength);
        foreach (var line in _lines) {
            if (line == null) continue;

            line.startColor = new Color(_tint.r, _tint.g, _tint.b, first);
            line.endColor = new Color(_tint.r, _tint.g, _tint.b, first * (_longer ? 0f : 0.15f));
        }
    }

    private void LateUpdate() {
        _time += Time.deltaTime * Speed * (_longer ? 0.6f : 1f);
        var centre = transform.position;
        var count = _lines.Length;
        for (var i = 0; i < count; i++) {
            var turn = _time * (0.7f + 0.09f * (i % 9)) * (i % 2 == 0 ? 1f : -1f) + i * 2.4f;
            var head = centre + Size * new Vector3(
                Mathf.Cos(turn) * (0.45f + 0.04f * (i % 4)),
                -1f + 2f * i / Mathf.Max(1, count - 1) + 0.25f * Mathf.Sin(_time * 0.9f + i), 0f
            );
            // In front on the near half of its way round, behind on the far one
            head.z = centre.z + (Mathf.Sin(turn) > 0.5f ? -Step : Step);

            var points = _points[i];
            if (points == null || (points[0] - head).sqrMagnitude > 9f) {
                _points[i] = points = new Vector3[PointCount];
                for (var p = 0; p < points.Length; p++) points[p] = head;
            }

            points[0] = head;
            for (var p = 1; p < points.Length; p++) {
                // Curls and floats up a little, and never longer than its thread
                var curl = new Vector3(
                    Mathf.PerlinNoise(p * 0.21f + i * 3.1f, _time * 0.6f) - 0.5f,
                    Mathf.PerlinNoise(p * 0.21f + i * 5.7f, _time * 0.6f + 9f) - 0.3f, 0f
                );
                var at = points[p] + curl * (1.4f * Time.deltaTime * Speed);
                var away = at - points[p - 1];
                away.z = 0f;
                if (away.magnitude > Segment) at = points[p - 1] + away.normalized * Segment;
                at.z = head.z;
                points[p] = at;
            }

            _lines[i].widthMultiplier = (_longer ? 0.028f : 0.045f) * Size;
            _lines[i].SetPositions(points);
        }
    }

    private void OnDestroy() {
        if (_material != null) Destroy(_material);
    }
}

/// <summary>
/// The silk whirl (<see cref="TornadoStrands"/>) around a carrier: two meshes, one drawn just before the body and one just
/// behind it, made anew every frame without new memory. It leans back a little when the carrier moves. When full, a soft
/// light stands behind it.
/// </summary>
internal class AuraTornado : MonoBehaviour {
    private const float Step = 0.001f;

    /// <summary>How fast the lean follows the movement.</summary>
    private const float Follow = 6f;

    private const int CostFrames = 300;

    public float Speed = 1f, Amount = 1f, Strength = 1f, Rim = 1f, Thick = 1f, Fill;
    public bool Full;
    public Color Colour = Color.black;

    private static int[]? _triangles;

    private TornadoStrands _strands = null!;
    private readonly Vector3[] _points = new Vector3[TornadoStrands.Points];
    private readonly Color32[] _nearColours = new Color32[TornadoStrands.Points];
    private readonly Color32[] _farColours = new Color32[TornadoStrands.Points];
    private Mesh _near = null!, _far = null!;
    private Material? _material;
    private SpriteRenderer _light = null!;
    private int _count;
    private float _turned, _climbed, _time;
    private Vector3 _before;
    private Vector2 _moving;
    private bool _placed;
    private readonly System.Diagnostics.Stopwatch _spent = new();
    private int _frames;

    public void Make(Renderer look, bool tight) {
        _strands = new TornadoStrands(tight);
        _triangles ??= TornadoStrands.Triangles();
        _material = new Material(Shader.Find("Sprites/Default")) { mainTexture = Texture2D.whiteTexture };
        var layer = look.gameObject.layer == 2 ? 0 : look.gameObject.layer;
        _near = Half("Near", -Step);
        _far = Half("Far", Step);

        var light = new GameObject("Light") { layer = layer };
        light.transform.SetParent(transform, false);
        light.transform.localPosition = new Vector3(0f, 0f, 2f * Step);
        _light = light.AddComponent<SpriteRenderer>();
        _light.sprite = CocoonIcons.Glow();
        _light.sortingLayerID = look.sortingLayerID;
        _light.sortingOrder = look.sortingOrder;
        _light.enabled = false;

        Mesh Half(string name, float depth) {
            var part = new GameObject(name) { layer = layer };
            part.transform.SetParent(transform, false);
            part.transform.localPosition = new Vector3(0f, 0f, depth);
            var mesh = new Mesh();
            mesh.MarkDynamic();
            part.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = part.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = _material;
            renderer.sortingLayerID = look.sortingLayerID;
            renderer.sortingOrder = look.sortingOrder;
            return mesh;
        }
    }

    private void LateUpdate() {
        // What a frame of it costs, said once
        if (_frames < CostFrames) _spent.Start();
        Draw();
        if (_frames >= CostFrames) return;

        _spent.Stop();
        if (++_frames == CostFrames) {
            TestEventLog.Log(
                "looks_tornado_ms", ("perFrame", _spent.Elapsed.TotalMilliseconds / CostFrames), ("strands", _count)
            );
        }
    }

    private void Draw() {
        var passed = Time.deltaTime;
        var at = transform.position;
        var size = Mathf.Max(0.01f, transform.localScale.x);
        var moved = _placed && passed > 0f ? (Vector2) (at - _before) / passed : Vector2.zero;
        // A jump from one place to another is no movement
        if (moved.sqrMagnitude > 900f) moved = Vector2.zero;
        _before = at;
        _placed = true;
        _moving = Vector2.Lerp(_moving, moved, 1f - Mathf.Exp(-Follow * passed));

        _time += passed;
        _turned += passed * Speed * TornadoStrands.TurnRate(Fill);
        _climbed += passed * Speed * (1f + Fill);
        var state = new TornadoStrands.State {
            Turned = _turned, Climbed = _climbed, Time = _time,
            LeanX = Mathf.Clamp(-_moving.x * 0.055f, -0.5f, 0.5f) / size,
            LeanY = Mathf.Clamp(-_moving.y * 0.025f, -0.3f, 0.3f) / size,
            Fill = Fill, Full = Full, Amount = Amount, Strength = Strength, Rim = Rim, Thick = Thick,
            Red = Colour.r, Green = Colour.g, Blue = Colour.b
        };
        var count = _strands.Build(state);
        var used = count * TornadoStrands.PerStrand;
        for (var i = 0; i < used; i++) {
            _points[i] = new Vector3(_strands.X[i], _strands.Y[i], 0f);
            var b = i * 4;
            _nearColours[i] = new Color32(
                _strands.Near[b], _strands.Near[b + 1], _strands.Near[b + 2], _strands.Near[b + 3]
            );
            _farColours[i] = new Color32(
                _strands.Far[b], _strands.Far[b + 1], _strands.Far[b + 2], _strands.Far[b + 3]
            );
        }

        var changed = count != _count;
        _count = count;
        Upload(_near, _nearColours, used, changed);
        Upload(_far, _farColours, used, changed);

        _light.enabled = Full;
        if (!Full) return;

        var breath = 0.36f + 0.1f * Mathf.Sin(_time * 4f);
        _light.color = new Color(Colour.r, Colour.g, Colour.b, breath * Mathf.Clamp01(Strength));
        _light.transform.localScale = new Vector3(3.4f, 4.3f, 1f);
    }

    private void Upload(Mesh mesh, Color32[] colours, int used, bool changed) {
        if (changed) mesh.Clear();
        mesh.SetVertices(_points, 0, used);
        mesh.SetColors(colours, 0, used);
        if (!changed) return;

        mesh.SetTriangles(_triangles!, 0, _count * TornadoStrands.Indices, 0, false);
        // Wide enough for every strand, so that it need not be worked out again
        mesh.bounds = new Bounds(Vector3.zero, new Vector3(8f, 8f, 1f));
    }

    private void OnDestroy() {
        if (_near != null) Destroy(_near);
        if (_far != null) Destroy(_far);
        if (_material != null) Destroy(_material);
    }
}
