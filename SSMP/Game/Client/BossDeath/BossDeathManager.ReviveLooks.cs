// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

// DEBUG ONLY, branch look/revive-variants: other looks for reviving, to be judged from recordings. Not for release.
// Nothing happens until the test harness calls LookUse (reflect/call type=BossDeathManager). No setting. The looks are
// drawn by the game of who binds only, over the game's own Bind, whose time and script stay as they are; the lift is
// drawn by every game (ReviveRaise).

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

internal partial class BossDeathManager {
    private static ReviveLookRunner? _look;

    internal static int RestPose => _restPose;

    /// <summary>Choose a look, 0 for the game's own Bind (which is then only timed). Call on who binds.</summary>
    public static string LookUse(int variant) {
        var hero = HeroController.SilentInstance;
        if (hero == null || _reviver == null) return "not in a session";
        if (variant < 0 || variant >= ReviveLookRunner.Names.Length) return "no such variant";

        if (_look == null) {
            var holder = new GameObject("SSMP Revive Look");
            Object.DontDestroyOnLoad(holder);
            holder.AddComponent<ReviveLookRestore>();
            _look = holder.AddComponent<ReviveLookRunner>();
        }

        if (!_look.Hook(hero)) return "no Bind script on the hero";

        _look.Variant = variant;
        _look.Send = (step, body) => _reviver?.SendRaise(step, body);
        _look.Others = () => _reviver?._playerData.Keys.ToList() ?? [];
        var missing = _look.Missing(variant);
        return $"{variant} {ReviveLookRunner.Names[variant]}" + (missing.Length > 0 ? $", missing clips: {missing}" : "");
    }

    /// <summary>Fall and stay lying, as somebody who is downed, without any death. Call on who is to be revived.</summary>
    public static string LookLie() {
        var hero = HeroController.SilentInstance;
        if (hero == null || _reviver == null || hero.cState.dead || _reviver._demo) return "not now";

        MonoBehaviourUtil.Instance.StartCoroutine(_reviver.LieDemo(hero));
        return "lying";
    }

    private static bool _lookRise;

    /// <summary>Get up as a revived player does.</summary>
    public static string LookRise() {
        _lookRise = true;
        return "rising";
    }

    private static int _restPose;
    private bool _lies, _raising, _raised;

    /// <summary>The pose that the lift sets her down in (see ReviveRaise.Poses). Call on who binds.</summary>
    public static string LookRest(int pose) {
        if (pose < 0 || pose >= ReviveRaise.Poses.Length) return "no such pose";

        _restPose = pose;
        var (rest, stand) = ReviveRaise.Poses[pose];
        var missing = ReviveRaise.Missing(pose);
        return $"{pose} {rest}, then {stand ?? "idle"}" + (missing.Length > 0 ? $", missing clips: {missing}" : "");
    }

    /// <summary>Tell the other games of a step of the lift over a body.</summary>
    private void SendRaise(byte step, Vector3 body) {
        if (!_netClient.IsConnected) return;

        var info = new byte[11];
        info[0] = ReviveRaise.Code;
        info[1] = step;
        info[2] = (byte) _restPose;
        BitConverter.GetBytes(body.x).CopyTo(info, 3);
        BitConverter.GetBytes(body.y).CopyTo(info, 7);
        _netClient.UpdateManager.UpdatePlayerAnimation(Animation.AnimationClip.DownedFall, 0, info);
    }

    /// <summary>
    /// A step of another player's lift. The body is the player nearest to the place that was named: the own hero who
    /// lies there for this look, or the copy of a third player.
    /// </summary>
    internal static void OnRaise(GameObject sender, byte[] info) {
        if (info.Length < 11 || _reviver is not { } self) return;

        var at = new Vector2(BitConverter.ToSingle(info, 3), BitConverter.ToSingle(info, 7));
        var hero = HeroController.SilentInstance;
        GameObject? body = null;
        var nearest = 2.5f;
        var own = false;
        if (hero != null && self._demo && (self._lies || self._raising)) {
            var away = Vector2.Distance(hero.transform.position, at);
            // Raised already, she is above the place that was named
            if (self._raising) away = Mathf.Abs(hero.transform.position.x - at.x);
            if (away < nearest) {
                nearest = away;
                body = hero.gameObject;
                own = true;
            }
        }

        foreach (var id in self._playerData.Keys) {
            if (PlayerTargetRegistry.GetRemotePlayerObject(id) is not { activeInHierarchy: true } other ||
                other == sender) continue;

            var away = info[1] == ReviveRaise.Start
                ? Vector2.Distance(other.transform.position, at)
                : Mathf.Abs(other.transform.position.x - at.x);
            if (away >= nearest) continue;

            nearest = away;
            body = other;
            own = false;
        }

        if (body == null) return;

        if (info[1] != ReviveRaise.Start) {
            ReviveRaise.End(body, info[1] == ReviveRaise.Heal);
        } else if (!own) {
            ReviveRaise.Begin(body, sender, info[2], null);
        } else if (!self._raising) {
            self.BeginOwnRaise(hero!, sender, info[2]);
        }
    }

    private void BeginOwnRaise(HeroController hero, GameObject reviver, int pose) {
        _raising = true;
        _lies = false;
        var body = hero.GetComponent<Rigidbody2D>();
        var kinematic = body.isKinematic;
        hero.AffectedByGravity(false);
        body.isKinematic = true;
        // Nothing hurts her from here until a moment after she stands
        _unhurtUntil = Time.time + 8f;
        ReviveRaise.Begin(hero.gameObject, reviver, pose, up => {
            _raising = false;
            // The game was left meanwhile
            if (hero == null || body == null) return;

            body.isKinematic = kinematic;
            hero.AffectedByGravity(true);
            _unhurtUntil = Time.time + ProtectedSeconds;
            if (up) {
                _raised = true;
                HandBack(hero);
            } else if (!hero.cState.dead) {
                _lies = true;
                hero.GetComponent<HeroAnimationController>().PlayClipForced("Prostrate");
            }
        });
    }

    private System.Collections.IEnumerator LieDemo(HeroController hero) {
        _demo = true;
        _lookRise = false;
        _lies = _raised = false;
        var scene = SceneUtil.GetCurrentSceneName();
        var animation = hero.GetComponent<HeroAnimationController>();
        bool GoOn() => hero != null && SceneUtil.GetCurrentSceneName() == scene && !hero.cState.dead;
        hero.RelinquishControl();
        hero.StopAnimationControl();
        hero.GetComponent<Rigidbody2D>().linearVelocity = Vector2.zero;

        var fall = FallDown(hero, DownShow.Used, GoOn);
        while (fall.MoveNext()) yield return fall.Current;
        if (GoOn()) animation.PlayClipForced("Prostrate");
        _lies = true;
        // Not for ever, should the call be lost. Raised by the lift, she gets up by it
        for (var time = 0f; time < 120f && GoOn() && (_raising || !_raised && !_lookRise); time += Time.deltaTime) {
            yield return null;
        }

        _lies = false;
        if (_raised) {
            _demo = false;
            yield break;
        }

        if (GoOn()) {
            animation.PlayClipForced(RiseClip);
            yield return new WaitForSeconds(Mathf.Max(0f, animation.GetClipDuration(RiseClip)));
        }

        if (hero != null && !hero.cState.dead) {
            hero.StartAnimationControl();
            hero.RegainControl();
        }

        _demo = false;
    }
}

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

[DefaultExecutionOrder(32000)]
internal class ReviveLookRunner : MonoBehaviour {
    public static readonly string[] Names = ["standard", "thread", "song", "weave", "rally", "lift"];

    /// <summary>What she does: into it, holding it until the heal, at the heal, and back out at the end.</summary>
    private record Poses(string Intro, string Hold, bool Loops, string Release, string? Outro);

    private static readonly Poses[] All = [
        new("", "", false, "", null),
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

    public int Variant;
    public Func<List<ushort>> Others = () => [];
    public Action<byte, Vector3>? Send;

    private PlayMakerFSM? _bind;
    private bool _running, _healed;
    private int _variant, _beat;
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

    public bool Hook(HeroController hero) {
        var bind = hero.GetComponents<PlayMakerFSM>().FirstOrDefault(f => f.FsmName == "Bind");
        if (bind == null) return false;
        if (bind == _bind) return true;

        _bind = bind;
        bind.InsertMethod("Bind Start", 0, () => Started(bind));
        bind.InsertMethod("Heal", 0, () => Healed(bind));
        return true;
    }

    public string Missing(int variant) {
        if (variant == 0) return "";

        var p = All[variant];
        return string.Join(", ", new[] { p.Intro, p.Hold, p.Release, p.Outro }
            .Where(n => n != null && Clip(n) == null).Distinct());
    }

    private static tk2dSpriteAnimationClip? Clip(string name) {
        var hero = HeroController.SilentInstance;
        if (hero == null) return null;

        return hero.GetComponent<HeroAnimationController>().GetClip(name) ??
               hero.GetComponent<tk2dSpriteAnimator>().GetClipByName(name);
    }

    private static float Seconds(tk2dSpriteAnimationClip? clip) =>
        clip?.frames is { Length: > 0 } && clip.fps > 0f ? clip.frames.Length / clip.fps : 0f;

    private void Started(PlayMakerFSM bind) {
        if (bind != _bind) return;

        try {
            if (_running) End();
            var hero = HeroController.SilentInstance;
            if (hero == null) return;

            _running = true;
            _healed = false;
            _variant = Variant;
            _beat = 0;
            _start = Time.time;
            _next = 0f;
            _jolt = -1f;
            _crest = PlayerData.instance.CurrentCrestID ?? "";
            var known = Times.TryGetValue(_crest, out var times);
            (_whole, _heal) = known ? times : (GuessWhole, GuessHeal);
            _healAt = _heal;

            _body = null;
            var nearest = 8f;
            foreach (var id in Others()) {
                if (PlayerTargetRegistry.GetRemotePlayerObject(id) is not { activeInHierarchy: true } other) continue;

                var away = Vector2.Distance(other.transform.position, hero.transform.position);
                if (away >= nearest) continue;

                nearest = away;
                _body = other.transform;
            }

            TestEventLog.Log(
                "revive_look", ("step", "start"), ("variant", _variant), ("name", Names[_variant]), ("crest", _crest),
                ("whole", _whole), ("heal", _heal), ("measured", known), ("body", _body != null)
            );
            if (_variant == 0 || _body == null) return;

            if (_body.position.x > hero.transform.position.x) hero.FaceRight();
            else hero.FaceLeft();
            _lies = _body.position;
            var look = hero.GetComponent<MeshRenderer>();
            _layer = look.sortingLayerID;
            _order = look.sortingOrder;
            _stage = new GameObject("SSMP Revive Stage");
            _glow = Dot(Color.clear, 1f);
            if (_variant == 5) Raise(ReviveRaise.Start, hero);
            if (_variant == 2) NeedolinThread(hero);
        } catch (Exception e) {
            Logger.Warn($"Could not start the revive look: {e}");
        }
    }

    private void Healed(PlayMakerFSM bind) {
        if (bind != _bind || !_running || _healed) return;

        _healed = true;
        _healAt = Time.time - _start;
        TestEventLog.Log("revive_look", ("step", "heal"), ("variant", _variant), ("t", _healAt));
        if (_variant == 0 || _body == null) return;

        try {
            if (_variant == 5) Raise(ReviveRaise.Heal, HeroController.SilentInstance);
            else Burst(_lies + new Vector3(0f, -0.6f, -0.003f));
        } catch (Exception e) {
            Logger.Warn($"Could not show the burst on the body: {e.Message}");
        }
    }

    /// <summary>A step of the lift: drawn here over the copy of who lies there, and told to the others.</summary>
    private void Raise(byte step, HeroController? hero) {
        if (_body == null) return;

        if (step == ReviveRaise.Start) ReviveRaise.Begin(_body.gameObject, hero?.gameObject, BossDeathManager.RestPose, null);
        else ReviveRaise.End(_body.gameObject, step == ReviveRaise.Heal);
        Send?.Invoke(step, _lies);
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
            if (hero != null && _healed) {
                Times[_crest] = (t, _healAt);
            }

            TestEventLog.Log("revive_look", ("step", "end"), ("variant", _variant), ("t", t), ("healed", _healed));
            End();
            return;
        }

        if (_variant == 0 || _body == null) return;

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
        var poses = All[_variant];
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
            case 1: {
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
            case 2: {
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
            case 3: {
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
            case 4: {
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
            case 5:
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
        // Broken off before the heal
        if (_running && !_healed && _variant == 5) Raise(ReviveRaise.Abort, HeroController.SilentInstance);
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
