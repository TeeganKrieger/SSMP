// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

// The "lift" look for reviving (docs/design/downed.md). Loose threads raise who lies there, she hangs in them as when
// a silk heart is taken, is set down on her feet, sinks into a weakened pose and stands up. Every game draws it for
// itself: who binds tells the others when it begins and when it breaks off, in the effect info of the message of a
// fall; whether she was got up is known from what the server says of the fight.

using System;
using System.Collections.Generic;
using SSMP.Game.Client.Run;
using SSMP.Util;
using TMProOld;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.BossDeath;

/// <summary>One raising of one body, on the own hero or on the copy of another player.</summary>
[DefaultExecutionOrder(32001)]
internal class ReviveRaise : MonoBehaviour {
    /// <summary>The variant of a fall's message that means this.</summary>
    public const byte Code = 200;

    public const byte Start = 0, Abort = 1;

    /// <summary>The weakened pose that she comes down in, and the way up from it.</summary>
    private const string RestClip = "Weakened Stun", StandClip = "Weak Rise To Idle";

    /// <summary>The clip by which she stirs before the threads take her, and how much of it is used.</summary>
    private const string TurnClip = "Prostrate Rise Slow";

    private const float TurnPart = 0.25f;

    /// <summary>
    /// Shortly before her feet touch, the first frames of the clip in the threads are shown backwards, in which she
    /// comes upright: from lying in the air to the pose on the ground in one turn.
    /// </summary>
    private const float SettleSeconds = 0.12f;

    private const int SettleFrames = 3;

    private const float RaiseAfter = 0.15f, RaiseSeconds = 0.85f, MostLift = 1.5f, HeadRoom = 1.2f;
    private const float SilkSeconds = 0.5f;

    private const float LowerSeconds = 0.45f, SinkSeconds = 0.35f, HoldSeconds = 0.6f, LooseSeconds = 0.9f;

    /// <summary>The part of the sinking during which she keeps the hanging pose.</summary>
    private const float SinkHeld = 0.8f;

    /// <summary>With no word of a heal for this long, it has broken off.</summary>
    private const float MostWait = 4f;

    private const int Threads = 5, Points = 24;
    private const int TerrainMask = 1 << 8;

    private static readonly Color Silk = new(0.93f, 0.96f, 1f);

    /// <summary>The thread itself is brighter than what glows and bursts.</summary>
    private static readonly Color Bright = Color.white;

    /// <summary>The raisings that run, by body.</summary>
    private static readonly Dictionary<GameObject, ReviveRaise> Running = new();

    private static Material? _material;

    /// <summary>
    /// Where the threads hold her, from her position, for one who faces left: as she lies, as she hangs in the threads
    /// (on her back in the air, the head forward) and as she kneels.
    /// </summary>
    private static readonly Vector2[] Lying = [
        new(-0.75f, -0.9f), new(-0.4f, -0.95f), new(0f, -0.9f), new(0.4f, -0.95f), new(0.75f, -0.9f)
    ];

    /// <summary>Head, chest, hip, legs and the tip of the cloak.</summary>
    private static readonly Vector2[] Hanging = [
        new(-0.9f, 0.85f), new(-0.35f, 0.35f), new(0.1f, 0.15f), new(0.2f, -0.55f), new(0.6f, 0.4f)
    ];

    private static readonly Vector2[] Kneeling = [
        new(-0.5f, 0.1f), new(-0.3f, -0.45f), new(0f, -0.6f), new(0.3f, -0.55f), new(0.5f, -0.7f)
    ];

    private class Rope {
        public readonly Vector3[] At = new Vector3[Points];
        public readonly Vector3[] Was = new Vector3[Points];
        public LineRenderer Line = null!;
        public Vector3 Top;
        public float Length, Phase, Pace;

        /// <summary>Where it held her in the last frame.</summary>
        public Vector3 Held;
    }

    private readonly Rope[] _ropes = new Rope[Threads];
    private readonly SpriteRenderer[] _motes = new SpriteRenderer[14];
    private readonly LineRenderer[] _rings = new LineRenderer[2];
    private SpriteRenderer _glow = null!;

    private GameObject _body = null!;
    /// <summary>Who binds over her: more than one may.</summary>
    private readonly HashSet<GameObject> _revivers = [];
    private tk2dSprite _sprite = null!;
    private string _scene = "";
    private float _start, _waitUntil, _endAt = -1f, _liftAtEnd, _lift, _most, _floor;
    private bool _healed, _letGo;
    private int _layer, _order;

    /// <summary>The names that are drawn over the threads, and where they were drawn before.</summary>
    private readonly List<(Renderer Name, int Layer, int Order)> _names = [];

    /// <summary>The silk of the Bind of who binds, hidden in the games of the others as in their own.</summary>
    private readonly List<Renderer> _hidden = [];

    /// <summary>Null while it is open; true once she is got up, false once that will not be.</summary>
    private Func<bool?> _fate = () => null;

    /// <summary>Only for the own hero: she is moved, and this is called once she stands or lies again.</summary>
    private Action<bool>? _own;

    /// <summary>
    /// A Bind over a body has begun. <paramref name="own"/> is given for the own hero, and told whether she got up.
    /// </summary>
    public static bool Begin(GameObject body, GameObject reviver, Func<bool?> fate, Action<bool>? own) {
        try {
            if (Running.TryGetValue(body, out var old) && old != null) {
                if (old._endAt < 0f) {
                    old._revivers.Add(reviver);
                    old._waitUntil = Time.time + MostWait;
                    return false;
                }

                // Still sinking or standing up; only once she is let go can another lift begin
                if (!old._letGo) return false;
            }

            var sprite = body.GetComponent<tk2dSprite>();
            var look = body.GetComponent<MeshRenderer>();
            if (sprite == null || look == null) return false;

            var holder = new GameObject("SSMP Revive Raise");
            var made = holder.AddComponent<ReviveRaise>();
            made._body = body;
            made._revivers.Add(reviver);
            made._fate = fate;
            made._sprite = sprite;
            made._scene = SceneUtil.GetCurrentSceneName();
            made._own = own;
            made.Make(look.sortingLayerID, look.sortingOrder);
            Running[body] = made;
            if (own == null) DownShow.StopRemote(body);
            TestEventLog.Log(
                "revive_raise", ("step", "start"), ("own", own != null), ("lift", made._most), ("missing", Missing())
            );
            return true;
        } catch (Exception e) {
            Logger.Warn($"Could not begin to raise a body: {e}");
            return false;
        }
    }

    /// <summary>A Bind over a body has broken off: with none left, she sinks back.</summary>
    public static void Break(GameObject body, GameObject reviver) {
        if (!Running.TryGetValue(body, out var raise) || raise == null) return;

        raise._revivers.Remove(reviver);
        if (raise._revivers.Count == 0) raise.Ends(false);
    }

    /// <summary>End it at once, as she lay.</summary>
    public static void Cancel(GameObject body) {
        if (Running.TryGetValue(body, out var raise) && raise != null) raise.Finish();
    }

    public static void CancelAll() {
        foreach (var raise in new List<ReviveRaise>(Running.Values)) {
            if (raise != null) raise.Finish();
        }
    }

    private void Ends(bool healed) {
        if (_endAt >= 0f) return;

        _healed = healed;
        _endAt = Time.time - _start;
        _liftAtEnd = _lift;
        TestEventLog.Log("revive_raise", ("step", healed ? "heal" : "abort"), ("t", _endAt));
    }

    private static string Missing() {
        var missing = "";
        foreach (var name in new[] { TurnClip, DownShow.HeldClip, RestClip, StandClip }) {
            if (Clip(name) == null) missing += name + ";";
        }

        return missing;
    }

    private static tk2dSpriteAnimationClip? Clip(string name) {
        var hero = HeroController.SilentInstance;
        if (hero == null) return null;

        return hero.GetComponent<HeroAnimationController>().GetClip(name) ??
               hero.GetComponent<tk2dSpriteAnimator>().GetClipByName(name);
    }

    private static float Seconds(tk2dSpriteAnimationClip? clip) =>
        clip?.frames is { Length: > 0 } && clip.fps > 0f ? clip.frames.Length / clip.fps : 0f;

    private void Make(int layer, int order) {
        _start = Time.time;
        _waitUntil = _start + MostWait;
        var at = _body.transform.position;
        _floor = at.y;
        _most = Helper.IsRayHittingNoTriggers(at, Vector2.up, MostLift + HeadRoom, TerrainMask, out var hit)
            ? Mathf.Clamp(hit.distance - HeadRoom, 0f, MostLift)
            : MostLift;

        _material ??= new Material(Shader.Find("Sprites/Default"));
        for (var i = 0; i < Threads; i++) {
            var rope = _ropes[i] = new Rope {
                // From well above the name
                Length = 4.5f + 0.8f * (i * 3 % Threads) / (Threads - 1f) * 2f,
                Phase = i * 2.39f,
                Pace = 0.9f + 0.22f * (i % 3)
            };
            rope.Line = Line(Points, i % 2 == 0 ? 0.09f : 0.06f, layer, order + 1);
            rope.Line.widthCurve = new AnimationCurve(new Keyframe(0f, 1f), new Keyframe(0.7f, 0.8f), new Keyframe(1f, 0.2f));
            var on = On(i, 0f, -1f);
            rope.Held = at + on;
            rope.Top = at + on + new Vector3(on.x * 0.8f, rope.Length, 0f);
            for (var k = 0; k < Points; k++) {
                rope.At[k] = rope.Was[k] = Vector3.Lerp(at + on, rope.Top, k / (Points - 1f));
            }
        }

        _layer = layer;
        _order = order;
        NamesOnTop();
        for (var i = 0; i < _rings.Length; i++) _rings[i] = Line(40, 0.14f, layer, order + 1);
        for (var i = 0; i < _motes.Length; i++) _motes[i] = Dot(layer, order + 1);
        _glow = Dot(layer, order - 1);
    }

    /// <summary>The threads cross the names of the players: those stay in front, for as long as this lasts.</summary>
    private void NamesOnTop() {
        foreach (var text in FindObjectsByType<TextMeshPro>(FindObjectsSortMode.None)) {
            if (text.gameObject.name != PlayerManager.UsernameObjectName ||
                !text.TryGetComponent<MeshRenderer>(out var name)) continue;

            _names.Add((name, name.sortingLayerID, name.sortingOrder));
            name.sortingLayerID = _layer;
            name.sortingOrder = _order + 3;
        }
    }

    /// <summary>
    /// The game of who binds hides the silk of that Bind (ReviveLookRunner); here the same is done on their copy.
    /// </summary>
    private void HideSilk() {
        var hero = HeroController.SilentInstance;
        // After a Bind that broke off, what shows that is to be seen; after the heal, once that Bind is over
        if (_endAt >= 0f && (!_healed || Time.time - _start - _endAt > SilkSeconds)) {
            ShowSilk();
            return;
        }

        foreach (var reviver in _revivers) {
            if (reviver == null || hero != null && reviver == hero.gameObject) continue;

            var effects = reviver.FindGameObjectInChildren("Bind Effects");
            if (effects == null) continue;

            foreach (var renderer in effects.GetComponentsInChildren<Renderer>(false)) {
                if (!renderer.enabled) continue;

                renderer.enabled = false;
                _hidden.Add(renderer);
            }
        }
    }

    private void ShowSilk() {
        foreach (var renderer in _hidden) {
            // The silk of the Bind's start is switched on by its next start, and off at its end
            if (renderer != null && renderer.gameObject.name != "Bind Silk") renderer.enabled = true;
        }

        _hidden.Clear();
    }

    /// <summary>The place of a thread on the body as it is at a time, mirrored with the way she faces.</summary>
    private Vector3 On(int i, float t, float since) {
        var on = Vector2.Lerp(Lying[i], Hanging[i], Mathf.SmoothStep(0f, 1f, (t - RaiseAfter) / 0.3f));
        if (since >= 0f && _healed) {
            on = Vector2.Lerp(on, Kneeling[i], Mathf.SmoothStep(0f, 1f, (since - LowerSeconds + SettleSeconds) / 0.3f));
        } else if (since >= 0f) {
            on = Vector2.Lerp(on, Lying[i], Mathf.SmoothStep(0f, 1f, since / SinkSeconds));
        }

        return new Vector3(on.x * Mathf.Sign(_body.transform.lossyScale.x), on.y, -0.002f);
    }

    private LineRenderer Line(int points, float width, int layer, int order) {
        var made = new GameObject("Thread");
        made.transform.SetParent(transform, false);
        var line = made.AddComponent<LineRenderer>();
        line.sharedMaterial = _material;
        line.useWorldSpace = true;
        line.positionCount = points;
        line.widthMultiplier = width;
        line.startColor = line.endColor = Color.clear;
        line.sortingLayerID = layer;
        line.sortingOrder = order;
        return line;
    }

    private SpriteRenderer Dot(int layer, int order) {
        var made = new GameObject("Dot");
        made.transform.SetParent(transform, false);
        var renderer = made.AddComponent<SpriteRenderer>();
        renderer.sprite = ReviveLookRunner.DotSprite();
        renderer.color = Color.clear;
        renderer.sortingLayerID = layer;
        renderer.sortingOrder = order;
        return renderer;
    }

    private void LateUpdate() {
        try {
            if (_body == null || !_body.activeInHierarchy || SceneUtil.GetCurrentSceneName() != _scene) {
                Finish();
                return;
            }

            var t = Time.time - _start;
            if (_endAt < 0f) {
                _revivers.RemoveWhere(r => r == null || !r.activeInHierarchy);
                if (_fate() is { } word) Ends(word);
                else if (Time.time > _waitUntil || _revivers.Count == 0) Ends(false);
            }

            var since = _endAt < 0f ? -1f : t - _endAt;
            var up = Mathf.SmoothStep(0f, 1f, (t - RaiseAfter) / RaiseSeconds);
            var down = since < 0f ? 0f : Mathf.SmoothStep(0f, 1f, since / (_healed ? LowerSeconds : SinkSeconds));
            _lift = since < 0f ? _most * up + 0.05f * up * Mathf.Sin(t * 3f) : _liftAtEnd * (1f - down);
            if (_own != null) Move(_lift);
            if (!_letGo) Pose(t, since);
            Sway(t, since);
            HideSilk();
            Light(t, since, up);

            if (since < 0f) return;

            var standFor = Mathf.Min(Seconds(Clip(StandClip)), Seconds(Clip(TurnClip)));
            var over = _healed ? LowerSeconds + HoldSeconds + standFor : SinkSeconds;
            if (since >= over && !_letGo) LetGo(_healed);
            if (since >= over + LooseSeconds) Destroy(gameObject);
        } catch (Exception e) {
            Logger.Warn($"Raising a body failed: {e}");
            Finish();
        }
    }

    private void Move(float lift) {
        var hero = HeroController.SilentInstance;
        if (hero == null) return;

        var body = hero.GetComponent<Rigidbody2D>();
        body.linearVelocity = Vector2.zero;
        var at = hero.transform.position;
        at.y = _floor + lift;
        hero.transform.position = at;
    }

    private void Pose(float t, float since) {
        if (since >= SinkSeconds * SinkHeld && !_healed) {
            // Back to lying, only just above the ground: the lying pose looks wrong up in the air
            var lying = Clip("Prostrate");
            if (lying?.frames is { Length: > 0 }) Draw(lying.frames[0]);
            return;
        }

        if (since >= LowerSeconds + HoldSeconds && Clip(StandClip) is { frames.Length: > 0 } way) {
            var seconds = Mathf.Min(Seconds(way), Seconds(Clip(TurnClip)));
            var part = seconds <= 0f ? 1f : (since - LowerSeconds - HoldSeconds) / seconds;
            Draw(way.frames[Mathf.Clamp((int) (part * way.frames.Length), 0, way.frames.Length - 1)]);
            return;
        }

        if (since >= LowerSeconds) {
            // Her feet are on the ground
            if (Clip(RestClip) is { frames.Length: > 0 } rest) {
                var index = Mathf.Max(0, (int) ((since - LowerSeconds) * rest.fps));
                var loops = rest.wrapMode is tk2dSpriteAnimationClip.WrapMode.Loop
                    or tk2dSpriteAnimationClip.WrapMode.LoopSection;
                Draw(rest.frames[loops ? index % rest.frames.Length : Mathf.Min(index, rest.frames.Length - 1)]);
            }

            return;
        }

        if (t < RaiseAfter) {
            // She stirs, before the threads take her
            if (Clip(TurnClip) is { frames.Length: > 0 } turn) {
                var index = (int) (t / RaiseAfter * TurnPart * turn.frames.Length);
                Draw(turn.frames[Mathf.Clamp(index, 0, turn.frames.Length - 1)]);
            }

            return;
        }

        if (Clip(DownShow.HeldClip) is not { frames.Length: > 0 } held) return;

        var frame = DownShow.HeldFrame((t - RaiseAfter) * held.fps);
        var settling = since - (LowerSeconds - SettleSeconds);
        if (since >= 0f && settling >= 0f) {
            frame = SettleFrames - 1 - (int) (settling / SettleSeconds * SettleFrames);
        }

        Draw(held.frames[Mathf.Clamp(frame, 0, held.frames.Length - 1)]);
    }

    private void Draw(tk2dSpriteAnimationFrame frame) {
        var animator = _body.GetComponent<tk2dSpriteAnimator>();
        if (animator != null && animator.Playing) animator.Stop();
        _sprite.SetSprite(frame.spriteCollection, frame.spriteId);
    }

    /// <summary>
    /// The threads as ropes of points: a little longer than the way they span, so that they hang in curves, pushed by
    /// a slow sway of their own and trailing behind the body. Let go, their lower ends are free.
    /// </summary>
    private void Sway(float t, float since) {
        var step = Mathf.Min(Time.deltaTime, 0.033f);
        if (step <= 0f) return;

        var down = _body.transform.position;
        // Loosening from the heal on
        var loose = since < 0f ? 0f : Mathf.Clamp01(since / (LowerSeconds + 0.2f));
        var gone = since < 0f ? 0f : Mathf.Clamp01((since - (_healed ? LowerSeconds : SinkSeconds)) / LooseSeconds);
        var shown = Mathf.Clamp01(t / 0.3f) * (1f - gone);
        for (var i = 0; i < Threads; i++) {
            var rope = _ropes[i];
            var free = since >= (_healed ? LowerSeconds : SinkSeconds);
            var from = On(i, t, since);
            var on = down + from;
            var drift = new Vector3(Mathf.Sin(t * rope.Pace + rope.Phase) * (0.6f + 0.35f * loose), 0f, 0f);
            var top = on + new Vector3(from.x * 0.8f, rope.Length * (0.91f - 0.2f * loose), 0f) + drift;
            // The far end follows late
            rope.Top = Vector3.Lerp(rope.Top, top, 1f - Mathf.Exp(-2.5f * step));
            var link = rope.Length / (Points - 1);
            // What it holds takes the lower end of it along, more the nearer: or it would hook under her as she rises
            var moved_ = free ? Vector3.zero : on - rope.Held;
            rope.Held = on;
            for (var k = 0; k < Points; k++) {
                var along = 1f - k / (Points - 1f);
                rope.At[k] += moved_ * along;
                rope.Was[k] += moved_ * along;
                var moved = (rope.At[k] - rope.Was[k]) * 0.92f;
                rope.Was[k] = rope.At[k];
                var wave = Mathf.Sin(t * rope.Pace * 1.6f + rope.Phase - k * 0.25f);
                var push = new Vector3(wave * (7f + 2f * loose) * Mathf.Min(1f, k / 8f), 0.55f, 0f);
                rope.At[k] += moved + push * (step * step);
            }

            for (var pass = 0; pass < 8; pass++) {
                if (!free) rope.At[0] = on;
                rope.At[Points - 1] = rope.Top;
                for (var k = 0; k < Points - 1; k++) {
                    var apart = rope.At[k + 1] - rope.At[k];
                    var far = apart.magnitude;
                    // Silk pulls, it does not push
                    if (far <= link || far < 0.0001f) continue;

                    var back = apart * ((far - link) / far * 0.5f);
                    rope.At[k] += back;
                    rope.At[k + 1] -= back;
                }
            }

            if (!free) rope.At[0] = on;
            // Or what is slack of it folds into teeth
            for (var k = 1; k < Points - 1; k++) {
                rope.At[k] = Vector3.Lerp(rope.At[k], (rope.At[k - 1] + rope.At[k + 1]) * 0.5f, 0.3f);
            }

            rope.Line.SetPositions(rope.At);
            rope.Line.startColor = Fade(Bright, shown * (1f - 0.3f * loose));
            rope.Line.endColor = Fade(Bright, 0f);
        }
    }

    /// <summary>A soft glow about her, and at the heal a burst where she is at that moment.</summary>
    private void Light(float t, float since, float up) {
        var high = since < 0f ? up : up * (1f - Mathf.Clamp01(since / LowerSeconds));
        var about = _body.transform.position + new Vector3(0f, Mathf.Lerp(-0.55f, 0.25f, high), 0.004f);
        _glow.transform.position = about;
        _glow.transform.localScale = Vector3.one * (2.6f + up);
        _glow.color = Fade(Silk, up * 0.35f * (since < 0f ? 1f : 1f - Mathf.Clamp01(since / LowerSeconds)));

        if (!_healed || since < 0f) return;

        var age = since / 0.4f;
        var centre = _body.transform.position +
                     new Vector3(0f, Mathf.Lerp(-0.55f, 0.25f, Mathf.Clamp01(_lift)), -0.003f);
        for (var i = 0; i < _rings.Length; i++) {
            var line = _rings[i];
            var radius = Mathf.Lerp(0.3f, i == 0 ? 1.7f : 0.9f, 1f - (1f - age) * (1f - age));
            for (var p = 0; p < line.positionCount; p++) {
                var angle = p * Mathf.PI * 2f / (line.positionCount - 1);
                line.SetPosition(p, centre + new Vector3(Mathf.Cos(angle) * radius, Mathf.Sin(angle) * radius * 0.8f, 0f));
            }

            line.startColor = line.endColor = Fade(Silk, age >= 1f ? 0f : 0.8f * (1f - age));
        }

        for (var i = 0; i < _motes.Length; i++) {
            var angle = i * Mathf.PI * 2f / _motes.Length;
            var reach = (1.2f + 0.8f * (i * 5 % 7) / 6f) * Mathf.Clamp01(age);
            _motes[i].transform.position = centre + new Vector3(Mathf.Cos(angle), Mathf.Sin(angle) * 0.8f, 0f) * reach;
            _motes[i].transform.localScale = Vector3.one * 0.3f;
            _motes[i].color = Fade(Silk, age >= 1f ? 0f : Mathf.Sin(age * Mathf.PI) * 0.95f);
        }
    }

    private static Color Fade(Color colour, float alpha) {
        colour.a = Mathf.Clamp01(alpha);
        return colour;
    }

    /// <summary>She is on the ground again, standing or lying: she is her own from here on.</summary>
    private void LetGo(bool up) {
        _letGo = true;
        // Who lies again is shown lying; who stood up gets their clips from their own game
        if (!up && _body != null && _body.GetComponent<tk2dSpriteAnimator>() is not { Playing: true } &&
            Clip("Prostrate") is { frames.Length: > 0 } lying) {
            _sprite.SetSprite(lying.frames[0].spriteCollection, lying.frames[0].spriteId);
        }
        var own = _own;
        _own = null;
        TestEventLog.Log("revive_raise", ("step", "down"), ("up", up), ("t", Time.time - _start));
        own?.Invoke(up);
    }

    private void Finish() {
        if (!_letGo) {
            if (_own != null && HeroController.SilentInstance != null) Move(0f);
            LetGo(false);
        }

        Destroy(gameObject);
    }

    private void OnDestroy() {
        ShowSilk();
        foreach (var (name, layer, order) in _names) {
            if (name == null) continue;

            name.sortingLayerID = layer;
            name.sortingOrder = order;
        }

        if (_body != null && Running.TryGetValue(_body, out var now) && now == this) Running.Remove(_body);
    }
}
