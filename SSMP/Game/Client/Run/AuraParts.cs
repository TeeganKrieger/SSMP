// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using UnityEngine;

namespace SSMP.Game.Client.Run;

/// <summary>
/// Keeps a copied animated effect of the game going and in one colour: its animation runs once, and it puts its own
/// material back with every frame of it.
/// </summary>
internal class AuraSprite : MonoBehaviour {
    public Color Tint;

    private Material? _material;
    private Renderer? _renderer;
    private tk2dSpriteAnimator? _animator;

    private void Update() {
        if (_animator == null) _animator = GetComponent<tk2dSpriteAnimator>();
        if (_animator != null && !_animator.Playing && _animator.CurrentClip != null) _animator.PlayFromFrame(0);
    }

    /// <summary>Just before it is drawn, after the animation has chosen its frame.</summary>
    private void OnWillRenderObject() {
        if (_renderer == null) _renderer = GetComponent<Renderer>();
        if (_renderer == null || _renderer.sharedMaterial == null || _renderer.sharedMaterial == _material) return;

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
/// follows its first one, which circles the carrier.
/// </summary>
internal class AuraThreads : MonoBehaviour {
    private const int Count = 11, Points = 18;
    private const float Segment = 0.085f, Width = 0.045f, Step = 0.001f;

    private readonly LineRenderer[] _lines = new LineRenderer[Count];
    private readonly Vector3[][] _points = new Vector3[Count][];
    private Material? _material;

    public void Make(Color tint, Renderer look) {
        _material = new Material(Shader.Find("Sprites/Default"));
        for (var i = 0; i < Count; i++) {
            var part = new GameObject("Thread") { layer = look.gameObject.layer == 2 ? 0 : look.gameObject.layer };
            part.transform.SetParent(transform, false);
            var line = part.AddComponent<LineRenderer>();
            line.sharedMaterial = _material;
            line.useWorldSpace = true;
            line.positionCount = Points;
            line.widthMultiplier = Width;
            line.widthCurve = AnimationCurve.Linear(0f, 1f, 1f, 0.15f);
            line.startColor = new Color(tint.r, tint.g, tint.b, 0.95f);
            line.endColor = new Color(tint.r, tint.g, tint.b, 0.15f);
            line.sortingLayerID = look.sortingLayerID;
            line.sortingOrder = look.sortingOrder;
            _lines[i] = line;
        }
    }

    private void LateUpdate() {
        var time = Time.time;
        var centre = transform.position;
        for (var i = 0; i < Count; i++) {
            var turn = time * (0.7f + 0.09f * i) * (i % 2 == 0 ? 1f : -1f) + i * 2.4f;
            var head = centre + new Vector3(
                Mathf.Cos(turn) * (0.45f + 0.04f * (i % 4)),
                -1f + 2f * i / (Count - 1) + 0.25f * Mathf.Sin(time * 0.9f + i),
                // In front on the near half of its way round, behind on the far one
                Mathf.Sin(turn) > 0.5f ? -Step : Step
            );

            var points = _points[i];
            if (points == null || (points[0] - head).sqrMagnitude > 9f) {
                _points[i] = points = new Vector3[Points];
                for (var p = 0; p < Points; p++) points[p] = head;
            }

            points[0] = head;
            for (var p = 1; p < Points; p++) {
                // Curls and floats up a little, and never longer than its thread
                var curl = new Vector3(
                    Mathf.PerlinNoise(p * 0.21f + i * 3.1f, time * 0.6f) - 0.5f,
                    Mathf.PerlinNoise(p * 0.21f + i * 5.7f, time * 0.6f + 9f) - 0.3f, 0f
                );
                var at = points[p] + curl * (1.4f * Time.deltaTime);
                var away = at - points[p - 1];
                away.z = 0f;
                if (away.magnitude > Segment) at = points[p - 1] + away.normalized * Segment;
                at.z = head.z;
                points[p] = at;
            }

            _lines[i].SetPositions(points);
        }
    }

    private void OnDestroy() {
        if (_material != null) Destroy(_material);
    }
}
