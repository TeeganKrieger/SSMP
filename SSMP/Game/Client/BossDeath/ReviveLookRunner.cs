// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using SSMP.Animation.Effects;
using SSMP.Game.Client.Run;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client.BossDeath;

/// <summary>Takes back what was moved in the last frame, before anything else moves it.</summary>
[DefaultExecutionOrder(-32000)]
internal class ReviveLookRestore : MonoBehaviour {
    public static Transform? Moved;
    public static Vector3 By;

    private void Update() => Undo();

    public static void Undo() {
        if (Moved != null) Moved.position -= By;
        Moved = null;
    }
}

/// <summary>
/// What the one who binds does in each look for reviving (<see cref="ReviveLooks"/>), drawn over the game's own Bind,
/// whose time and script stay as they are. Only their game draws it; what the lift does to the body is
/// <see cref="ReviveRaise"/>.
/// </summary>
[DefaultExecutionOrder(32000)]
internal class ReviveLookRunner : MonoBehaviour {
    /// <summary>What she does: into it, holding it until the heal, at the heal, and back out at the end.</summary>
    private record Poses(string Intro, string Hold, bool Loops, string Release, string? Outro);

    private static readonly Poses[] All = [
        new("Harpoon Antic", "Harpoon Throw", false, "Harpoon Catch", null),
        new("Needolin Start", "Needolin Play", true, "Needolin Play High", "Needolin End"),
        new("Kneeling", "Kneeling", false, "Kneeling", null),
        new("Challenge Strong", "Challenge Strong", false, "Challenge Strong", "ChallengeStrongToIdle"),
        new("Weaver Pray Prepare", "Weaver Pray", true, "Weaver Pray End", null)
    ];

    /// <summary>The whole Bind and the time to its heal, per crest, as last measured.</summary>
    private static readonly Dictionary<string, (float Whole, float Heal)> Times = new();

    private const float GuessWhole = 1.5f, GuessHeal = 1.15f;

    private static readonly Color Silk = new(0.93f, 0.96f, 1f);

    private static ReviveLookRunner? _one;

    private PlayMakerFSM? _bind;
    private bool _running, _healed;
    private ReviveLook _variant;
    private int _beat;
    private float _start, _healAt, _whole, _heal, _next;
    private string _crest = "";

    private Transform? _body;
    private Vector3 _lies;

    private GameObject? _stage;
    private Material? _material;
    private int _layer, _order;
    private readonly List<Renderer> _hidden = [];
    private readonly List<(SpriteRenderer Dot, float Born, float Life, Vector3 From, Vector3 To, float Size, float Bend)> _motes = [];
    private readonly List<(LineRenderer Line, float Born, Vector3 At, float Reach)> _rings = [];
    private readonly List<LineRenderer> _threads = [];
    private SpriteRenderer? _glow;
    private float _jolt = -1f;

    private static tk2dSpriteAnimationClip? Clip(string name) {
        var hero = HeroController.SilentInstance;
        if (hero == null) return null;

        return hero.GetComponent<HeroAnimationController>().GetClip(name) ??
               hero.GetComponent<tk2dSpriteAnimator>().GetClipByName(name);
    }

    private static float Seconds(tk2dSpriteAnimationClip? clip) =>
        clip?.frames is { Length: > 0 } && clip.fps > 0f ? clip.frames.Length / clip.fps : 0f;

    /// <summary>A Bind over a body has begun.</summary>
    public static void Begin(HeroController hero, PlayMakerFSM bind, Transform body) {
        if (ReviveLooks.InUse == ReviveLook.Standard) return;

        if (_one == null) {
            var holder = new GameObject("SSMP Revive Look");
            Object.DontDestroyOnLoad(holder);
            holder.AddComponent<ReviveLookRestore>();
            _one = holder.AddComponent<ReviveLookRunner>();
        }

        _one.Started(hero, bind, body);
    }

    /// <summary>The Bind has come to its heal.</summary>
    public static void Heal() {
        if (_one != null) _one.Healed();
    }

    public static void Stop() {
        if (_one != null && _one._running) _one.End();
    }

    private void Started(HeroController hero, PlayMakerFSM bind, Transform body) {
        try {
            if (_running) End();

            _bind = bind;
            _running = true;
            _healed = false;
            _variant = ReviveLooks.InUse;
            _beat = 0;
            _start = Time.time;
            _next = 0f;
            _jolt = -1f;
            _crest = PlayerData.instance.CurrentCrestID ?? "";
            (_whole, _heal) = Times.TryGetValue(_crest, out var times) ? times : (GuessWhole, GuessHeal);
            _healAt = _heal;
            _body = body;

            if (_body.position.x > hero.transform.position.x) hero.FaceRight();
            else hero.FaceLeft();
            _lies = _body.position;
            var look = hero.GetComponent<MeshRenderer>();
            _layer = look.sortingLayerID;
            _order = look.sortingOrder;
            _stage = new GameObject("SSMP Revive Stage");
            _glow = Dot(Color.clear, 1f);
            if (_variant == ReviveLook.Song) NeedolinThread(hero);
        } catch (Exception e) {
            Logger.Warn($"Could not start the revive look: {e}");
        }
    }

    private void Healed() {
        if (!_running || _healed) return;

        _healed = true;
        _healAt = Time.time - _start;
        if (_body == null || _variant == ReviveLook.Lift) return;

        try {
            Burst(_lies + new Vector3(0f, -0.6f, -0.003f));
        } catch (Exception e) {
            Logger.Warn($"Could not show the burst on the body: {e.Message}");
        }
    }

    /// <summary>A soft burst at the body: two rings and sparks, small enough that both stay to be seen.</summary>
    private void Burst(Vector3 at) {
        Ring(at, 1.7f);
        Ring(at, 0.9f);
        for (var i = 0; i < 14; i++) {
            var angle = i * Mathf.PI * 2f / 14f;
            var out_ = new Vector3(Mathf.Cos(angle), Mathf.Sin(angle) * 0.8f, 0f);
            Mote(at, at + out_ * UnityEngine.Random.Range(1.2f, 2f), 0.4f, 0.3f, 0f);
        }
    }

    private void LateUpdate() {
        if (!_running) return;

        var hero = HeroController.SilentInstance;
        var t = Time.time - _start;
        // The script is back at rest: over, or broken off
        if (hero == null || _bind == null || t > 6f || t > 0.2f && _bind.ActiveStateName == "Idle") {
            if (hero != null && _healed) Times[_crest] = (t, _healAt);
            End();
            return;
        }

        if (_body == null) return;

        try {
            Hide(hero);
            Pose(hero, t);
            Show(hero, t);
            Run(t);
        } catch (Exception e) {
            Logger.Warn($"The revive look failed: {e}");
            End();
        }
    }

    /// <summary>Her clips at their own speed; only when there is too little time are they quickened.</summary>
    private void Pose(HeroController hero, float t) {
        var poses = All[(int) _variant - 1];
        var intro = Clip(poses.Intro);
        var hold = Clip(poses.Hold);
        var release = Clip(poses.Release);
        var outro = poses.Outro == null ? null : Clip(poses.Outro);
        var introFor = Mathf.Min(Seconds(intro), _heal * 0.7f);
        var tail = Mathf.Max(0.05f, _whole - _heal);
        var ending = Seconds(release) * 0.6f + Seconds(outro);
        var outroFor = ending <= tail ? Seconds(outro) : tail * Seconds(outro) / ending;

        if (t < introFor) Draw(hero, intro, t / introFor, false);
        else if (!_healed && t < _whole - outroFor) Draw(hero, hold, (t - introFor) / Mathf.Max(0.01f, Seconds(hold)), poses.Loops);
        else if (outro != null && t >= _whole - outroFor) Draw(hero, outro, (t - (_whole - outroFor)) / outroFor, false);
        else Draw(hero, release, (t - _healAt) / Mathf.Max(0.01f, Mathf.Min(Seconds(release), tail - outroFor)), false);
    }

    private static void Draw(HeroController hero, tk2dSpriteAnimationClip? clip, float part, bool loops) {
        if (clip?.frames is not { Length: > 0 } frames) return;

        var index = Mathf.Max(0, (int) (part * frames.Length));
        var frame = frames[loops ? index % frames.Length : Mathf.Min(index, frames.Length - 1)];
        // Not stopped: the Bind's script waits for the ends of its own clips
        hero.GetComponent<tk2dSprite>().SetSprite(frame.spriteCollection, frame.spriteId);
    }

    private void Hide(HeroController hero) {
        var effects = hero.gameObject.FindGameObjectInChildren("Bind Effects");
        if (effects == null) return;

        foreach (var renderer in effects.GetComponentsInChildren<Renderer>(false)) {
            if (!renderer.enabled) continue;

            renderer.enabled = false;
            _hidden.Add(renderer);
        }
    }

    private void Show(HeroController hero, float t) {
        var her = hero.transform.position;
        var way = _lies.x > her.x ? 1f : -1f;
        var hand = her + new Vector3(way * 0.55f, -0.15f, -0.002f);
        var body = _lies + new Vector3(0f, -0.75f, -0.002f);
        var rise = Mathf.Clamp01(t / _heal);
        var after = _healed ? Mathf.Clamp01((t - _healAt) / Mathf.Max(0.1f, _whole - _healAt)) : 0f;
        var lift = 0f;
        var glow = rise * 0.45f;

        switch (_variant) {
            case ReviveLook.Thread: {
                if (_threads.Count == 0) _threads.Add(Line(2, 0.09f));
                var reach = Mathf.Clamp01((t - 0.12f) / 0.25f);
                // Slack it arcs up over her, and draws tight as the heal comes
                var sag = _healed ? 0f : -(0.9f * (1f - rise * rise) + 0.08f);
                Thread(_threads[0], hand, Vector3.Lerp(hand, body, reach), sag, t);
                _threads[0].startColor = _threads[0].endColor = Fade(Silk, reach * (1f - after));
                if (!_healed && reach >= 1f && t >= _next) {
                    _next = t + Mathf.Lerp(0.26f, 0.09f, rise);
                    Mote(hand, body, 0.45f, 0.55f, -sag);
                }

                break;
            }
            case ReviveLook.Song: {
                if (!_healed && t >= _next) {
                    _next = t + 0.045f;
                    var bend = UnityEngine.Random.Range(0.4f, 1.5f);
                    Mote(her + new Vector3(way * 0.35f, 0.35f), body + (Vector3) (UnityEngine.Random.insideUnitCircle * 0.5f),
                        0.6f, UnityEngine.Random.Range(0.25f, 0.55f), bend);
                }

                if (!_healed && t >= _beat * 0.36f + 0.2f) {
                    _beat++;
                    Ring(her + new Vector3(0f, 0f, 0.003f), 1.5f);
                }

                glow = rise * (0.6f + 0.35f * Mathf.Sin(t * 14f));
                break;
            }
            case ReviveLook.Weave: {
                // Loop upon loop around the body, drawn tighter until the heal opens them
                if (!_healed && t >= _next && _threads.Count < 9) {
                    _next = t + _heal / 10f;
                    _threads.Add(Line(40, 0.055f));
                }

                for (var i = 0; i < _threads.Count; i++) {
                    var line = _threads[i];
                    var wide = Mathf.Lerp(1.35f, 0.95f, rise) + 0.08f * (i % 3) + after * 1.6f;
                    var high = 0.22f + 0.05f * (i % 4) + after;
                    var tilt = ((i * 47) % 50 - 25) * Mathf.Deg2Rad;
                    var turn = t * (i % 2 == 0 ? 7f : -6f) + i * 2.1f;
                    for (var k = 0; k < line.positionCount; k++) {
                        var angle = turn + k / (line.positionCount - 1f) * 5.4f;
                        var x = Mathf.Cos(angle) * wide;
                        var y = Mathf.Sin(angle) * high;
                        line.SetPosition(k, body + new Vector3(
                            x * Mathf.Cos(tilt) - y * Mathf.Sin(tilt),
                            x * Mathf.Sin(tilt) + y * Mathf.Cos(tilt) + 0.15f, -0.003f
                        ));
                    }

                    line.startColor = Fade(Silk, 0.15f * (1f - after));
                    line.endColor = Fade(Silk, 0.95f * (1f - after));
                }

                break;
            }
            case ReviveLook.Rally: {
                float[] beats = [0.2f, 0.55f, 0.9f];
                if (!_healed && _beat < beats.Length && t >= beats[_beat] * _heal) {
                    _beat++;
                    Ring(her, Mathf.Abs(body.x - her.x) + 0.8f);
                    _jolt = t;
                }

                var since = t - _jolt - 0.12f;
                if (_jolt >= 0f && since is >= 0f and < 0.2f) {
                    lift = 0.35f * Mathf.Sin(since / 0.2f * Mathf.PI);
                    glow = 0.95f;
                }

                break;
            }
            case ReviveLook.Lift:
                glow = 0f;
                break;
        }

        if (lift != 0f) {
            ReviveLookRestore.Moved = _body;
            ReviveLookRestore.By = new Vector3(0f, lift, 0f);
            _body!.position += ReviveLookRestore.By;
        }

        _glow!.transform.position = body + new Vector3(0f, lift + 0.2f, 0.004f);
        _glow.transform.localScale = Vector3.one * (2.6f + 1.4f * rise);
        _glow.color = Fade(Silk, glow * (1f - after));
    }

    private void Run(float t) {
        for (var i = _motes.Count - 1; i >= 0; i--) {
            var (dot, born, life, from, to, size, bend) = _motes[i];
            var age = (t - born) / life;
            if (age >= 1f) {
                Destroy(dot.gameObject);
                _motes.RemoveAt(i);
                continue;
            }

            dot.transform.position = Vector3.Lerp(from, to, age) + new Vector3(0f, bend * Mathf.Sin(age * Mathf.PI), 0f);
            dot.transform.localScale = Vector3.one * size;
            dot.color = Fade(Silk, Mathf.Sin(age * Mathf.PI) * 0.95f);
        }

        for (var i = _rings.Count - 1; i >= 0; i--) {
            var (line, born, at, reach) = _rings[i];
            var age = (t - born) / 0.35f;
            if (age >= 1f) {
                Destroy(line.gameObject);
                _rings.RemoveAt(i);
                continue;
            }

            var radius = Mathf.Lerp(0.3f, reach, 1f - (1f - age) * (1f - age));
            for (var p = 0; p < line.positionCount; p++) {
                var angle = p * Mathf.PI * 2f / (line.positionCount - 1);
                line.SetPosition(p, at + new Vector3(Mathf.Cos(angle) * radius, Mathf.Sin(angle) * radius * 0.8f, -0.003f));
            }

            line.startColor = line.endColor = Fade(Silk, 0.8f * (1f - age));
        }
    }

    private void NeedolinThread(HeroController hero) {
        var source = hero.transform.Find("Effects/Needolin Thread");
        if (source == null) return;

        var made = RemoteCopy.Create(source.gameObject, _stage!.transform);
        made.transform.position = source.position;
        var fade = made.GetComponent<TeamCherry.NestedFadeGroup.NestedFadeGroupBase>();
        if (fade != null) fade.AlphaSelf = 1f;
    }

    private void Mote(Vector3 from, Vector3 to, float life, float size, float bend) =>
        _motes.Add((Dot(Color.clear, size), Time.time - _start, life, from, to, size, bend));

    private void Ring(Vector3 at, float reach) => _rings.Add((Line(40, 0.14f), Time.time - _start, at, reach));

    private static Sprite? _dot;

    public static Sprite DotSprite() {
        if (_dot == null) {
            var texture = new Texture2D(64, 64, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
            for (var y = 0; y < 64; y++) {
                for (var x = 0; x < 64; x++) {
                    var far = new Vector2(x - 31.5f, y - 31.5f).magnitude / 32f;
                    var alpha = Mathf.Clamp01(1f - far);
                    texture.SetPixel(x, y, new Color(1f, 1f, 1f, alpha * alpha));
                }
            }

            texture.Apply();
            _dot = Sprite.Create(texture, new Rect(0, 0, 64, 64), new Vector2(0.5f, 0.5f), 64f);
        }

        return _dot;
    }

    private SpriteRenderer Dot(Color colour, float size) {

        var made = new GameObject("Dot");
        made.transform.SetParent(_stage!.transform, false);
        made.transform.localScale = Vector3.one * size;
        var renderer = made.AddComponent<SpriteRenderer>();
        renderer.sprite = DotSprite();
        renderer.color = colour;
        renderer.sortingLayerID = _layer;
        renderer.sortingOrder = _order + 1;
        return renderer;
    }

    private LineRenderer Line(int points, float width) {
        _material ??= new Material(Shader.Find("Sprites/Default"));
        var made = new GameObject("Thread");
        made.transform.SetParent(_stage!.transform, false);
        var line = made.AddComponent<LineRenderer>();
        line.sharedMaterial = _material;
        line.useWorldSpace = true;
        line.positionCount = points == 2 ? 16 : points;
        line.widthMultiplier = width;
        line.startColor = line.endColor = Color.clear;
        line.sortingLayerID = _layer;
        line.sortingOrder = _order + 1;
        return line;
    }

    private static void Thread(LineRenderer line, Vector3 from, Vector3 to, float sag, float t) {
        var count = line.positionCount;
        for (var i = 0; i < count; i++) {
            var part = i / (count - 1f);
            var hang = Mathf.Sin(part * Mathf.PI);
            line.SetPosition(i, Vector3.Lerp(from, to, part) +
                                new Vector3(0f, hang * (-sag + 0.04f * Mathf.Sin(t * 22f + part * 9f)), 0f));
        }
    }

    private static Color Fade(Color colour, float alpha) {
        colour.a = Mathf.Clamp01(alpha);
        return colour;
    }

    private void End() {
        _running = false;
        ReviveLookRestore.Undo();
        foreach (var renderer in _hidden) {
            if (renderer != null) renderer.enabled = true;
        }

        _hidden.Clear();
        _motes.Clear();
        _rings.Clear();
        _threads.Clear();
        if (_stage != null) Destroy(_stage);
        _stage = null;
        _body = null;
    }
}
