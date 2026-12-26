// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using UnityEngine;

namespace SSMP.Game.Client.Run;

/// <summary>
/// One torn ribbon of silk that trails from the back of her collar like a scarf: a few threads that run together and
/// part only at their ends, all behind her. How far the cocoon is filled is its length, and the full colour rises in it
/// from the collar to the ends; when full a slow glint runs along it.
/// </summary>
[DefaultExecutionOrder(1001)]
internal class SilkRibbon : ProgressAura {
    private const int Points = 14, PerSpan = 3, Samples = (Points - 1) * PerSpan + 1, Threads = 4, Across = 6;
    private const int PerThread = Samples * Across;

    private const float Gravity = 13f, Drag = 5.5f;

    /// <summary>Further in one frame is a jump to another place: the ribbon goes with her at once.</summary>
    private const float Jump = 3f;

    private const float Shortest = 0.4f, Longest = 2.2f;

    /// <summary>How high on her the collar is, of her height standing, and how far behind her middle.</summary>
    private const float Collar = 0.5f, Behind = 0.14f;

    private const float GlintEvery = 2.4f, GlintTakes = 1.1f;

    private readonly Vector2[] _at = new Vector2[Points], _was = new Vector2[Points];
    private readonly Vector2[] _line = new Vector2[Samples];
    private readonly Vector3[] _points = new Vector3[Threads * PerThread];
    private readonly Color32[] _colours = new Color32[Threads * PerThread];

    private Mesh _mesh = null!;
    private Material _material = null!;
    private AuraPose _pose = null!;
    private Vector2 _before;
    private float _fill, _length, _time, _side, _flash;
    private bool _placed;

    public override void Make(Renderer look, Transform carrier) {
        base.Make(look, carrier);
        _pose = new AuraPose(carrier);
        _material = new Material(Shader.Find("Sprites/Default")) { mainTexture = Texture2D.whiteTexture };
        var triangles = new int[Threads * (Samples - 1) * (Across - 1) * 6];
        var t = 0;
        for (var thread = 0; thread < Threads; thread++) {
            for (var i = 0; i < Samples - 1; i++) {
                for (var j = 0; j < Across - 1; j++) {
                    var a = thread * PerThread + i * Across + j;
                    triangles[t++] = a;
                    triangles[t++] = a + Across;
                    triangles[t++] = a + 1;
                    triangles[t++] = a + 1;
                    triangles[t++] = a + Across;
                    triangles[t++] = a + Across + 1;
                }
            }
        }

        _mesh = new Mesh();
        _mesh.MarkDynamic();
        _mesh.vertices = _points;
        _mesh.triangles = triangles;
        _mesh.bounds = new Bounds(Vector3.zero, new Vector3(14f, 14f, 1f));
        // All of it behind her
        Part("Ribbon", Step, _mesh, _material);
    }

    /// <summary>The back of her collar in the world, in the pose she is in.</summary>
    private Vector2 Neck() {
        var scale = Mathf.Abs(Carrier.lossyScale.y);
        Vector2 her = Carrier.position;
        var neck = her + new Vector2(
            -Behind * _side + _pose.Bend * Collar * Mathf.Sqrt(Collar),
            _pose.Ground * scale + _pose.Feet + Collar * _pose.StandingHeight * scale * _pose.Tall
        );
        if (_pose.Lie <= 0f) return neck;

        var lying = her + _pose.LieMiddle + new Vector2(0.3f * _pose.LieHalf, 0.4f * _pose.LieRound);
        return Vector2.Lerp(neck, lying, _pose.Lie);
    }

    private void LateUpdate() {
        if (Carrier == null) return;

        var passed = Mathf.Min(Time.deltaTime, 0.05f);
        _pose.Update(passed);
        if (_pose.StandingHeight <= 0f) return;

        var forwards = Carrier.lossyScale.x < 0f ? 1f : -1f;
        Vector2 her = Carrier.position;
        var snap = !_placed || (her - _before).sqrMagnitude > Jump * Jump;
        var falling = passed > 0f ? (her.y - _before.y) / passed : 0f;
        _before = her;

        // It goes round behind her as she turns, not through her in one step
        _side = snap ? forwards : Mathf.MoveTowards(_side, forwards, passed * 9f);
        var fill = Full ? 1f : Mathf.Clamp01(Fill);
        if (!_placed) _fill = fill;
        if (Mathf.Abs(fill - _fill) > 0.01f) _flash = 1f;
        _fill = Mathf.MoveTowards(_fill, fill, passed * 1.5f);
        _flash = Mathf.Max(0f, _flash - passed / 0.45f);
        _time += passed;
        var wanted = Mathf.Lerp(Shortest, Longest, fill) * Size;
        _length = _placed ? Mathf.MoveTowards(_length, wanted, passed * 2.5f) : wanted;

        var neck = Neck();
        var segment = _length / (Points - 1);
        // On the ground it lies along it, unless she is on her way up or down
        var ground = her.y + _pose.Ground * Mathf.Abs(Carrier.lossyScale.y) + _pose.Feet;
        var rests = Mathf.Abs(falling) < 1f;
        if (snap) {
            var way = new Vector2(-0.45f * forwards, -1f).normalized;
            for (var p = 0; p < Points; p++) {
                var at = neck + way * (segment * p);
                if (at.y < ground) at.y = ground;
                _at[p] = _was[p] = at;
            }

            _placed = true;
        } else if (passed > 0f) {
            Swing(neck, segment, passed, rests, ground);
        }

        Draw();
    }

    /// <summary>A step of the rope: it keeps its way, falls, is held back by the air, stays smooth and behind her.</summary>
    private void Swing(Vector2 neck, float segment, float passed, bool rests, float ground) {
        const int steps = 3;
        var step = passed / steps;
        var from = _at[0];
        for (var s = 1; s <= steps; s++) {
            var keep = Mathf.Exp(-Drag * step);
            var sway = 1.1f * Mathf.Sin(_time * 1.1f) + 0.4f * Mathf.Sin(_time * 2.3f);
            _at[0] = Vector2.Lerp(from, neck, (float) s / steps);
            for (var p = 1; p < Points; p++) {
                var along = p / (Points - 1f);
                var pull = new Vector2(-0.3f * Gravity * _side + sway * along, -Gravity) * (step * step);
                var now = _at[p];
                _at[p] = now + (now - _was[p]) * keep + pull;
                _was[p] = now;
            }

            // Stiff enough that no kink stays
            for (var p = 1; p < Points - 1; p++) {
                _at[p] = Vector2.Lerp(_at[p], (_at[p - 1] + _at[p + 1]) * 0.5f, 0.2f);
            }

            for (var p = 1; p < Points; p++) {
                var point = _at[p];
                // Never round to her face side
                var ahead = (point.x - _at[0].x) * _side - 0.05f;
                if (ahead > 0f) point.x -= ahead * _side * 0.5f;
                if (rests && point.y < ground) point.y = ground;
                var away = point - _at[p - 1];
                var far = away.magnitude;
                _at[p] = far > 0.0001f ? _at[p - 1] + away * (segment / far) : point;
            }
        }
    }

    private void Draw() {
        // A smooth curve through the points
        for (var p = 0; p < Points - 1; p++) {
            var a = _at[Mathf.Max(0, p - 1)];
            var b = _at[p];
            var c = _at[p + 1];
            var d = _at[Mathf.Min(Points - 1, p + 2)];
            for (var k = 0; k < PerSpan; k++) {
                var t = k / (float) PerSpan;
                _line[p * PerSpan + k] = 0.5f * (
                    2f * b + (c - a) * t + (2f * a - 5f * b + 4f * c - d) * (t * t) +
                    (3f * b - a - 3f * c + d) * (t * t * t)
                );
            }
        }

        _line[Samples - 1] = _at[Points - 1];

        var thick = Thick / 1.4f * Size;
        var strength = Mathf.Clamp01(Strength);
        var glintAt = Full ? _time % GlintEvery / GlintTakes : 2f;
        Vector2 root = transform.position;
        for (var i = 0; i < Samples; i++) {
            var along = i / (Samples - 1f);
            var way = _line[Mathf.Min(Samples - 1, i + 1)] - _line[Mathf.Max(0, i - 1)];
            var far = way.magnitude;
            var side = far > 0.0001f ? new Vector2(-way.y, way.x) / far : Vector2.right;
            // The full colour up to the fill, with a short soft step
            var whole = Full ? 1f : _fill <= 0.001f ? 0f : Mathf.Clamp01((_fill - along) / 0.08f + 0.5f);
            var core = Color.Lerp(Carry, Whole, whole);
            var dark = core.maxColorComponent < 0.45f;
            var edge = dark ? new Color(0.8f, 0.8f, 0.9f) : new Color(core.r * 0.3f, core.g * 0.3f, core.b * 0.36f);
            var edgeAlpha = Mathf.Clamp01((dark ? 0.7f : 0.6f) * Rim);
            var glint = Mathf.Max(Bump(along - glintAt), _flash * Bump(along - _fill));
            core = Color.Lerp(core, Color.white, glint);
            edge = Color.Lerp(edge, Color.white, glint);
            var parts = Mathf.Clamp01((along - 0.62f) / 0.38f);

            for (var thread = 0; thread < Threads; thread++) {
                var lane = thread - (Threads - 1) / 2f;
                // Together at first; at the ends each goes its own way, and ends a little differently
                var off = lane * (0.017f + 0.05f * parts * parts) * thick +
                          0.025f * parts * Mathf.Sin(_time * 2.1f + thread * 2f + along * 6f);
                var ends = thread is 0 or 3 ? Mathf.Clamp01((0.92f - along) / 0.1f) : 1f;
                var width = 0.011f * thick * (1f - 0.55f * parts) * (1f + 0.6f * glint);
                var alpha = strength * ends * Mathf.Clamp01((1f - along) / 0.06f + 0.25f);
                var at = thread * PerThread + i * Across;
                for (var j = 0; j < Across; j++) {
                    var outward = j < 3 ? -1f : 1f;
                    var row = j < 3 ? 2 - j : j - 3;
                    var away = width + (row > 0 ? 0.008f : 0f) + (row > 1 ? 0.012f + 0.03f * glint : 0f);
                    var point = _line[i] + side * (off + away * outward) - root;
                    _points[at + j] = new Vector3(point.x, point.y, 0f);
                    // The edge round the whole ribbon; between its threads only where they part
                    var outer = thread == 0 && outward < 0f || thread == Threads - 1 && outward > 0f;
                    var colour = row == 0 ? core : edge;
                    colour.a = row == 0 ? alpha
                        : row == 1 ? alpha * Mathf.Max(edgeAlpha * (outer ? 1f : 0.15f + 0.6f * parts), glint * 0.5f)
                        : 0f;
                    _colours[at + j] = colour;
                }
            }
        }

        _mesh.SetVertices(_points);
        _mesh.SetColors(_colours);
    }

    private static float Bump(float away) => Mathf.Abs(away) >= 0.2f ? 0f : 1f - Mathf.Abs(away) * 5f;

    private void OnDestroy() {
        if (_mesh != null) Destroy(_mesh);
        if (_material != null) Destroy(_material);
    }
}
