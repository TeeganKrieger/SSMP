// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Run;

/// <summary>
/// Holds an aura on its carrier. It is no child of the hero, whose scale turns with her and who takes children along
/// into the next room, but it is placed after everything that moves her in the frame, so that it never trails behind.
/// </summary>
[DefaultExecutionOrder(1000)]
internal class AuraAnchor : MonoBehaviour {
    private Transform _carrier = null!;
    private bool _atRoot;

    /// <summary>At the middle of her body, or at her own place, where the game hangs its effects.</summary>
    public static void Hold(GameObject aura, Transform carrier, bool atRoot = false) {
        var anchor = aura.GetComponent<AuraAnchor>();
        if (anchor == null) anchor = aura.AddComponent<AuraAnchor>();
        anchor._carrier = carrier;
        anchor._atRoot = atRoot;
        anchor.LateUpdate();
    }

    private void LateUpdate() {
        if (_carrier == null) return;

        var centre = _atRoot ? (Vector2) _carrier.position : CarrierAura.Centre(_carrier);
        transform.position = new Vector3(centre.x, centre.y, _carrier.position.z);
    }
}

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
[DefaultExecutionOrder(1001)]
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
/// The pose of a carrier, read from the frame that is drawn: its height and feet from the frame's picture, and how far
/// it leans from the name of the animation, for which the picture's box alone does not say it. Changes are smoothed.
/// </summary>
internal class AuraPose {
    private const float Smoothing = 0.06f;

    /// <summary>Coming upright again is followed faster, or the top would stay ahead of her.</summary>
    private const float Straightening = 0.05f;

    /// <summary>Animations during which the lean goes away as they play.</summary>
    private static readonly string[] Ending = ["Sprint To Run", "Sprint Skid", "Run To"];

    /// <summary>
    /// How far the head is ahead of the feet, forwards, for animations whose name begins so; the first that fits.
    /// These are estimates, to be set right by what is seen.
    /// </summary>
    private static readonly (string Begins, float Lean)[] Leans = [
        ("Idle To Run", 0.35f), ("Idle Hurt", 0.2f), ("Run To", 0.35f), ("Run", 0.8f),
        ("Sprint Backflip", 0f), ("Sprint Skid", 0.4f), ("Sprint To Run", 0.7f), ("Sprint", 0.9f), ("Skid End", 0.4f), ("Scuttle", 1f),
        ("Dash Down", 0.6f), ("Dash Upper", 0.3f), ("Dash Attack", 0.9f), ("Dash", 1.1f), ("Air Dash", 1.1f),
        ("Harpoon Dash", 1.1f), ("Swim Dash", 1.1f),
        ("Downspike Recovery", 0.2f), ("DownSpike", 0.3f), ("Downspike", 0.6f),
        ("Wallrun", 0.2f), ("Wall Scramble", 0.2f), ("Wall Slide", -0.3f), ("Wall Cling", -0.1f), ("Walljump", 0.2f),
        ("FallToProstrate", 0.9f), ("Fall", 0.15f), ("Weak Fall", 0.2f),
        ("Prostrate Rise", 0.3f), ("ProstrateRise", 0.3f), ("Kneeling", 0.4f), ("Abyss Kneel", 0.5f),
        ("Sit", 0.1f), ("Bench", 0.1f), ("NeedolinSit", 0.1f),
        ("HardLand", 0.2f), ("Super Hard Land", 0.5f), ("Slide", 0.4f), ("Weak Walk", 0.35f), ("Walk", 0.2f),
        ("Stun", 0.2f)
    ];

    /// <summary>
    /// Animations whose picture reaches below where the body stands (a needle, a cloak) or not down to it: here the
    /// feet stay where they stand.
    /// </summary>
    private static readonly string[] Standing = ["DownSpike", "Airborne"];

    /// <summary>Feet lower than this are a needle or a cloak in the picture, not the body.</summary>
    private const float Lowest = -0.1f;

    private readonly Transform _carrier;
    private readonly tk2dSprite? _sprite;
    private readonly tk2dSpriteAnimator? _animator;
    private float _standing, _ground;

    /// <summary>Her height standing still and where her feet are then, in the units of her picture.</summary>
    public float StandingHeight => _standing;

    public float Ground => _ground;
    private string? _clip;

    public float Bend, Feet;
    public float Tall = 1f;

    /// <summary>
    /// How much the body lies flat, 0 to 1, and then where its middle is from the carrier's place, half its length
    /// towards the head, and how far it is around it.
    /// </summary>
    public float Lie, LieHalf, LieRound = 0.4f;
    public Vector2 LieMiddle;

    public AuraPose(Transform carrier) {
        _carrier = carrier;
        _sprite = carrier.GetComponent<tk2dSprite>();
        _animator = carrier.GetComponent<tk2dSpriteAnimator>();
    }

    public void Update(float passed) {
        if (_carrier == null || _sprite == null || _animator == null) return;

        var box = _sprite.GetBounds();
        if (_standing <= 0f) Measure(box);
        if (_standing <= 0f) return;

        var name = _animator.CurrentClip?.name ?? "";
        var lean = 0f;
        foreach (var (begins, value) in Leans) {
            if (!name.StartsWith(begins, System.StringComparison.Ordinal)) continue;

            lean = value;
            break;
        }

        var clip = _animator.CurrentClip;
        var frames = clip?.frames?.Length ?? 0;
        var played = frames > 1 ? Mathf.Clamp01(_animator.CurrentFrame / (frames - 1f)) : 0f;
        foreach (var begins in Ending) {
            if (name.StartsWith(begins, System.StringComparison.Ordinal)) lean *= 1f - played;
        }

        // She is upright after the first frames of the stop
        if (name.StartsWith("Skid End", System.StringComparison.Ordinal)) lean *= Mathf.Clamp01(1f - 4f * played);

        var scale = _carrier.lossyScale;
        // Heroes are drawn looking left, and mirrored to look right
        var forwards = scale.x < 0f ? 1f : -1f;
        var tall = Mathf.Clamp(box.size.y / _standing, 0.45f, 1.15f);
        var feet = Mathf.Clamp((box.min.y - _ground) * Mathf.Abs(scale.y), Lowest, 1.2f);
        foreach (var begins in Standing) {
            if (name.StartsWith(begins, System.StringComparison.Ordinal)) feet = 0f;
        }

        // Low on the ground the whirl lies along the body, inside its picture: flat while lying, and coming up with
        // the body as a rising animation plays
        var lies = 0f;
        if (name.StartsWith("Prostrate", System.StringComparison.Ordinal)) {
            var rises = name.Contains("Rise");
            var up = Mathf.Clamp01((played - 0.35f) / 0.65f);
            lies = rises ? 1f - up * up * (3f - 2f * up) : 1f;
        }
        var follow = _clip == null ? 1f : 1f - Mathf.Exp(-passed / Smoothing);
        var straightens = Mathf.Abs(lean) < Mathf.Abs(Bend) && _clip != null;
        Bend = Mathf.Lerp(Bend, lean * forwards, straightens ? 1f - Mathf.Exp(-passed / Straightening) : follow);
        Tall = Mathf.Lerp(Tall, tall, follow);
        Feet = Mathf.Lerp(Feet, feet, follow);
        Lie = Mathf.Lerp(Lie, lies, follow);
        if (lies > 0f) {
            float width = box.size.x * Mathf.Abs(scale.x), height = box.size.y * Mathf.Abs(scale.y);
            // Never higher than the picture, so nothing above the horns, and inside its two ends
            LieRound = Mathf.Clamp(0.42f * height, 0.2f, 0.6f);
            LieHalf = Mathf.Max(0.2f, 0.5f * width - LieRound) * forwards;
            LieMiddle = new Vector2(
                box.center.x * scale.x, box.min.y * Mathf.Abs(scale.y) + Mathf.Max(LieRound, 0.45f * height)
            );
        }

        if (name == _clip) return;

        _clip = name;
        TestEventLog.Log(
            "looks_pose", ("clip", name), ("lean", lean), ("forwards", forwards), ("tall", tall), ("feet", feet),
            ("lies", lies), ("width", box.size.x), ("round", LieRound), ("middle", LieMiddle.y),
            ("box", box.size.y), ("standing", _standing)
        );
    }

    /// <summary>The height and feet of the hero standing still, against which every pose is measured.</summary>
    private void Measure(Bounds now) {
        var idle = _animator!.GetClipByName("Idle");
        if (idle is { frames.Length: > 0 } && idle.frames[0].spriteCollection != null) {
            var frame = idle.frames[0];
            var box = frame.spriteCollection.inst.spriteDefinitions[frame.spriteId].GetBounds();
            _standing = box.size.y * Mathf.Abs(_sprite!.scale.y);
            _ground = box.min.y * Mathf.Abs(_sprite.scale.y);
        } else {
            _standing = now.size.y;
            _ground = now.min.y;
        }
    }
}

/// <summary>
/// The silk whirl (<see cref="TornadoStrands"/>) around a carrier: two meshes, one drawn just before the body and one just
/// behind it, made anew every frame without new memory. It leans back a little when the carrier moves. When full, a soft
/// light stands behind it.
/// </summary>
[DefaultExecutionOrder(1001)]
internal class AuraTornado : MonoBehaviour {
    private const float Step = 0.001f;

    /// <summary>Half the width of a hero's body.</summary>
    private const float HalfBody = 0.5f;

    /// <summary>How fast the lean follows the movement.</summary>
    private const float Follow = 6f;

    private const int CostFrames = 300;

    public float Speed = 1f, Amount = 1f, Strength = 1f, Rim = 1f, Thick = 1f, Fill;
    public bool Full, Mix;
    public Color Colour = Color.black, FullColour = Color.white;

    /// <summary>How fast the shown fill follows: silk spilled by a hit takes its threads away in half a second.</summary>
    private const float Spill = 0.17f;

    private static int[]? _triangles;

    private AuraPose _pose = null!;
    private Transform _carrier = null!;
    private float _fill, _flash;
    private bool _wasFull, _started;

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

    public void Make(Renderer look, bool tight, Transform carrier) {
        _carrier = carrier;
        _pose = new AuraPose(carrier);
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

        if (!_started) {
            _started = true;
            _fill = Fill;
            _wasFull = Full;
        }

        _fill += (Fill - _fill) * (1f - Mathf.Exp(-passed / Spill));
        if (Full && !_wasFull) _flash = 1f;
        _wasFull = Full;
        _flash = Mathf.Max(0f, _flash - passed / 0.6f);
        // The carrier may go before the aura is taken away
        if (_carrier == null) return;

        _pose.Update(passed);
        var apart = (Vector2) (_carrier.position - transform.position);
        var lying = (apart + _pose.LieMiddle) / size;

        _time += passed;
        _turned += passed * Speed * TornadoStrands.TurnRate(_fill);
        _climbed += passed * Speed * (0.6f + 1.6f * _fill);
        var state = new TornadoStrands.State {
            Turned = _turned, Climbed = _climbed, Time = _time,
            // Only a little, or it would take back the forward lean of running
            LeanX = Mathf.Clamp(-_moving.x * 0.006f, -0.05f, 0.05f) / size,
            LeanY = Mathf.Clamp(-_moving.y * 0.008f, -0.1f, 0.1f) / size,
            Fill = _fill, Full = Full, Amount = Amount, Strength = Strength, Rim = Rim, Thick = Thick,
            Red = Colour.r, Green = Colour.g, Blue = Colour.b,
            FullRed = FullColour.r, FullGreen = FullColour.g, FullBlue = FullColour.b,
            // Short of full, a few threads stay as they were
            Turn = Full ? 1f : Mix ? 0.92f * _fill : 0f,
            Flash = _flash,
            Bend = _pose.Bend / size, Tall = _pose.Tall, Feet = _pose.Feet / size,
            // Her body's sides, wherever the pose takes it; a needle in the picture is no part of it
            Left = (Mathf.Min(0f, _pose.Bend) - HalfBody) / size, Right = (Mathf.Max(0f, _pose.Bend) + HalfBody) / size,
            Lie = _pose.Lie, LieX = lying.x, LieY = lying.y, LieHalf = _pose.LieHalf / size,
            LieRound = _pose.LieRound / size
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

        var breath = 0.42f + 0.1f * Mathf.Sin(_time * 4f) + 0.5f * _flash;
        _light.color = new Color(
            FullColour.r, FullColour.g, FullColour.b, Mathf.Clamp01(breath) * Mathf.Clamp01(Strength)
        );
        _light.transform.localScale = new Vector3(3.4f, 4.3f * _pose.Tall, 1f) * (1f + 0.4f * _flash);
        var upright = new Vector3(
            0.5f * _pose.Bend / size, _pose.Feet / size - 1.2f * (1f - _pose.Tall), 2f * Step
        );
        _light.transform.localPosition =
            Vector3.Lerp(upright, new Vector3(lying.x, lying.y, 2f * Step), _pose.Lie);
        if (_pose.Lie > 0.5f) _light.transform.localScale = new Vector3(4.3f, 2.4f, 1f) * (1f + 0.4f * _flash);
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
