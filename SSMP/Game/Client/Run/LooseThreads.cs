// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using UnityEngine;

namespace SSMP.Game.Client.Run;

/// <summary>
/// A few loose silk threads that hang from her cloak and trail behind her, as torn silk she is tangled in: small ropes
/// that hang, drag and stream as she moves. How far the cocoon is filled is their number and length: one short dark one
/// at first, nine long ones when full. They turn to the full colour one by one, and when full a slow glint runs along
/// them.
/// </summary>
[DefaultExecutionOrder(1001)]
internal class LooseThreads : ProgressAura {
    private const int Most = 9, Points = 10, Samples = Points * 2 - 1, Across = 6;
    private const int PerStrand = Samples * Across;

    private const float Gravity = 14f, Drag = 4.5f;

    /// <summary>Further in one frame is a jump to another place: the threads go with her at once.</summary>
    private const float Jump = 3f;

    private const float GlintEvery = 2.2f, GlintTakes = 0.9f;

    /// <summary>
    /// Where each thread hangs: behind (-) or before the middle of her body and above or below it, standing; in the
    /// order in which they come. Those in front are low, never near the face.
    /// </summary>
    private static readonly (float Back, float Up, bool Front)[] Places = [
        (-0.25f, -0.35f, false), (-0.15f, -0.1f, false), (-0.3f, -0.6f, false), (0.05f, -0.55f, true),
        (-0.2f, 0.02f, false), (-0.35f, -0.45f, false), (-0.1f, -0.7f, false), (-0.1f, -0.4f, true),
        (-0.22f, -0.22f, false)
    ];

    private readonly Vector2[] _at = new Vector2[Most * Points], _was = new Vector2[Most * Points];
    private readonly float[] _shown = new float[Most], _white = new float[Most];
    private readonly Vector2[] _line = new Vector2[Samples];

    private readonly Vector3[] _near = new Vector3[Most * PerStrand], _far = new Vector3[Most * PerStrand];
    private readonly Color32[] _nearColours = new Color32[Most * PerStrand], _farColours = new Color32[Most * PerStrand];

    private Mesh _nearMesh = null!, _farMesh = null!;
    private Material _material = null!;
    private AuraPose _pose = null!;
    private Vector2 _before;
    private float _fill, _length, _time, _glint = 1f;
    private int _glinting = -1;
    private bool _placed;

    public override void Make(Renderer look, Transform carrier) {
        base.Make(look, carrier);
        _pose = new AuraPose(carrier);
        _material = new Material(Shader.Find("Sprites/Default")) { mainTexture = Texture2D.whiteTexture };
        var triangles = new int[Most * (Samples - 1) * (Across - 1) * 6];
        var t = 0;
        for (var strand = 0; strand < Most; strand++) {
            for (var i = 0; i < Samples - 1; i++) {
                for (var j = 0; j < Across - 1; j++) {
                    var a = strand * PerStrand + i * Across + j;
                    triangles[t++] = a;
                    triangles[t++] = a + Across;
                    triangles[t++] = a + 1;
                    triangles[t++] = a + 1;
                    triangles[t++] = a + Across;
                    triangles[t++] = a + Across + 1;
                }
            }
        }

        _nearMesh = Half("Near", -Step, _near);
        _farMesh = Half("Far", Step, _far);

        Mesh Half(string name, float depth, Vector3[] points) {
            var mesh = new Mesh();
            mesh.MarkDynamic();
            mesh.vertices = points;
            mesh.triangles = triangles;
            mesh.bounds = new Bounds(Vector3.zero, new Vector3(14f, 14f, 1f));
            Part(name, depth, mesh, _material);
            return mesh;
        }
    }

    /// <summary>Where a thread hangs on her now, in the world.</summary>
    private Vector2 Anchor(int strand, float forwards) {
        var (back, up, _) = Places[strand];
        Vector2 centre = transform.position;
        var high = Mathf.Clamp01((up + 1.2f) / 2.7f);
        var standing = new Vector2(
            back * forwards + _pose.Bend * high * Mathf.Sqrt(high),
            -1.2f + _pose.Feet + (up + 1.2f) * _pose.Tall
        );
        if (_pose.Lie > 0f) {
            // Along a body that lies, from the feet end towards the head
            var lying = (Vector2) Carrier.position - centre + _pose.LieMiddle +
                        new Vector2(_pose.LieHalf * (up * 1.2f + 0.2f), 0.5f * _pose.LieRound);
            standing = Vector2.Lerp(standing, lying, _pose.Lie);
        }

        return centre + standing;
    }

    private void LateUpdate() {
        if (Carrier == null) return;

        var passed = Mathf.Min(Time.deltaTime, 0.05f);
        _pose.Update(passed);
        var forwards = Carrier.lossyScale.x < 0f ? 1f : -1f;
        Vector2 her = Carrier.position;
        var snap = !_placed || (her - _before).sqrMagnitude > Jump * Jump;
        var falling = passed > 0f ? (her.y - _before.y) / passed : 0f;
        _before = her;

        var fill = Full ? 1f : Mathf.Clamp01(Fill);
        if (!_placed) _fill = fill;
        var count = 1 + Mathf.FloorToInt(fill * (Most - 1) + 0.01f);
        // Silk has come: a glint runs down the newest
        if (fill > _fill + 0.01f) {
            _glinting = count - 1;
            _glint = 0f;
        }

        _fill = fill;
        _glint += passed / 0.45f;
        _time += passed;
        var wanted = Mathf.Lerp(0.6f, 1.7f, fill) * Size;
        _length = _placed ? Mathf.MoveTowards(_length, wanted, passed * 2f) : wanted;
        var whites = Mathf.RoundToInt(fill * count);
        // At her feet they lie on the ground, unless she is on her way up or down
        var ground = transform.position.y - 1.2f + _pose.Feet;
        var rests = Mathf.Abs(falling) < 1f;

        for (var i = 0; i < Most; i++) {
            var anchor = Anchor(i, forwards);
            var segment = _length * (0.82f + 0.36f * Part01(i * 0.618f)) / (Points - 1);
            var first = i * Points;
            var comes = i < count;
            if (snap || _shown[i] <= 0f && comes) {
                // Falls into place from a little above; at a jump it hangs at rest
                var way = snap ? new Vector2(-0.35f * forwards, -1f) : new Vector2(-forwards, 0.5f);
                way.Normalize();
                for (var p = 0; p < Points; p++) {
                    var at = anchor + way * (segment * p);
                    if (snap && at.y < ground) at.y = ground;
                    _at[first + p] = _was[first + p] = at;
                }
            }

            _shown[i] = snap ? comes ? 1f : 0f : Mathf.MoveTowards(_shown[i], comes ? 1f : 0f, passed * 3f);
            var whitened = i < whites ? 1f : 0f;
            _white[i] = snap ? whitened : Mathf.MoveTowards(_white[i], whitened, passed * 3f);
            if (_shown[i] > 0f && passed > 0f) Swing(i, anchor, segment, forwards, passed, rests, ground);
            Draw(i);
        }

        _placed = true;
        _nearMesh.SetVertices(_near);
        _nearMesh.SetColors(_nearColours);
        _farMesh.SetVertices(_far);
        _farMesh.SetColors(_farColours);
    }

    private static float Part01(float value) => value - Mathf.Floor(value);

    /// <summary>One step of the small rope: it keeps its way, falls, is held back by the air and keeps its length.</summary>
    private void Swing(
        int strand, Vector2 anchor, float segment, float forwards, float passed, bool rests, float ground
    ) {
        var first = strand * Points;
        const int steps = 3;
        var step = passed / steps;
        var from = _at[first];
        for (var s = 1; s <= steps; s++) {
            var keep = Mathf.Exp(-Drag * step);
            // Draped backwards a little, with a trace of wind
            var wind = 1.2f * Mathf.Sin(_time * 1.3f + strand * 1.7f) * Mathf.Sin(_time * 0.47f + strand);
            var pull = new Vector2(-0.3f * Gravity * forwards + wind, -Gravity) * (step * step);
            _at[first] = Vector2.Lerp(from, anchor, (float) s / steps);
            for (var p = 1; p < Points; p++) {
                var i = first + p;
                var now = _at[i];
                _at[i] = now + (now - _was[i]) * keep + pull;
                _was[i] = now;
            }

            for (var round = 0; round < 4; round++) {
                for (var p = 1; p < Points; p++) {
                    var i = first + p;
                    var away = _at[i] - _at[i - 1];
                    var far = away.magnitude;
                    if (far > 0.0001f) _at[i] = _at[i - 1] + away * (segment / far);
                    if (rests && _at[i].y < ground) _at[i].y = ground;
                }
            }
        }
    }

    /// <summary>The thread as a thin ribbon with a solid core and an edge, smoothed between the rope's points.</summary>
    private void Draw(int strand) {
        var front = Places[strand].Front;
        var points = front ? _near : _far;
        var colours = front ? _nearColours : _farColours;
        var start = strand * PerStrand;
        var alpha = _shown[strand] * Mathf.Clamp01(Strength);
        if (alpha <= 0f) {
            for (var i = start; i < start + PerStrand; i++) colours[i] = default;
            return;
        }

        var first = strand * Points;
        for (var p = 0; p < Points; p++) {
            _line[p * 2] = _at[first + p];
            if (p == Points - 1) break;

            // The middle of a smooth curve through the neighbours
            var a = _at[first + Mathf.Max(0, p - 1)];
            var b = _at[first + p];
            var c = _at[first + p + 1];
            var d = _at[first + Mathf.Min(Points - 1, p + 2)];
            _line[p * 2 + 1] = (b + c) * 0.5625f - (a + d) * 0.0625f;
        }

        var core = Color.Lerp(Carry, Whole, _white[strand]);
        var dark = core.maxColorComponent < 0.45f;
        var edge = dark ? new Color(0.8f, 0.79f, 0.92f) : new Color(core.r * 0.3f, core.g * 0.28f, core.b * 0.32f);
        var edgeAlpha = Mathf.Clamp01((dark ? 0.75f : 0.6f) * Rim);
        var width = 0.016f * Thick * Size;
        Vector2 root = transform.position;
        // Full: now and then; new silk: once, down the newest
        var slow = Full ? _time % GlintEvery / GlintTakes : 2f;
        var quick = strand == _glinting ? _glint : 2f;
        for (var i = 0; i < Samples; i++) {
            var along = i / (Samples - 1f);
            var way = _line[Mathf.Min(Samples - 1, i + 1)] - _line[Mathf.Max(0, i - 1)];
            var far = way.magnitude;
            var side = far > 0.0001f ? new Vector2(-way.y, way.x) / far : Vector2.right;
            var glint = Mathf.Max(Bump(along - slow), Bump(along - quick));
            var thin = (1f - 0.6f * along * along) * (1f + 0.9f * glint);
            var shade = alpha * (1f - 0.35f * along * along);
            var lit = Color.Lerp(core, Color.white, glint);
            var soft = Color.Lerp(edge, Color.white, glint);
            var at = start + i * Across;
            for (var j = 0; j < Across; j++) {
                var outward = j < 3 ? -1f : 1f;
                var row = j < 3 ? 2 - j : j - 3;
                var away = (width + (row > 0 ? 0.012f : 0f) + (row > 1 ? 0.014f + 0.03f * glint : 0f)) * thin;
                var point = _line[i] + side * (away * outward) - root;
                points[at + j] = new Vector3(point.x, point.y, 0f);
                var colour = row == 0 ? lit : soft;
                colour.a = row == 0 ? shade : row == 1 ? shade * Mathf.Max(edgeAlpha, glint * 0.6f) : 0f;
                colours[at + j] = colour;
            }
        }
    }

    private static float Bump(float away) => Mathf.Abs(away) >= 0.25f ? 0f : 1f - Mathf.Abs(away) * 4f;

    private void OnDestroy() {
        if (_nearMesh != null) Destroy(_nearMesh);
        if (_farMesh != null) Destroy(_farMesh);
        if (_material != null) Destroy(_material);
    }
}
