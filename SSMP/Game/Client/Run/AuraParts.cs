// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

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
