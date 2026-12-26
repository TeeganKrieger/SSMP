// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using SSMP.Animation.Effects;
using SSMP.Game.Client.BossDeath;
using SSMP.Game.Client.Spectate;
using SSMP.Hooks;
using SSMP.Networking.Client;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client.Run;

/// <summary>
/// What taking a cocoon does to the own player: she hangs where she is, the shadow in the broken shell glows and goes
/// over into her in threads as with a Silk Heart, the screen goes black, and she wakes on safe ground and gets up. It
/// is a state that is stepped once a frame with the game's time; whatever ends it goes through <see cref="Release"/>.
/// </summary>
internal class TakeShow {
    /// <summary>The longest it may hold her, in seconds of the running game.</summary>
    private const float LimitSeconds = 12f;

    /// <summary>The glow before the first thread; in step with <see cref="TakeEffect"/>.</summary>
    private const float GlowSeconds = 0.4f;

    /// <summary>How long the threads take, should there be none to say so.</summary>
    private const float ThreadsSeconds = 1.6f;

    /// <summary>The black: going to it, in it before she is moved, in it at all, and the way back.</summary>
    private const float BlackInSeconds = 0.05f, MoveAfter = 0.15f, BlackSeconds = 1f, LightSeconds = 1f;

    /// <summary>How long she lies on in the light.</summary>
    private const float LieSeconds = 0.6f;

    /// <summary>How high she is drawn up, over how long, and the small start before.</summary>
    private const float Lift = 0.25f, LiftSeconds = 0.7f, Jolt = 0.08f, JoltSeconds = 0.25f;

    /// <summary>How long she cannot be hurt after it, with the game's blinking.</summary>
    private const float AfterSeconds = 1.5f;

    private enum Step { Pending, Glow, Threads, Black, Lying, Rising }

    /// <summary>
    /// Whether the infested bar and the aura of the own player are still to be hidden: from the hit until the screen is
    /// black.
    /// </summary>
    public static bool Hides { get; private set; }

    /// <summary>
    /// The same for the aura of another player and the bar of who watches them: until their own screen would be black.
    /// </summary>
    public static bool HidesFor(ushort player) =>
        Arriving.TryGetValue(player, out var effect) && effect != null && !effect.Over;

    private static readonly Dictionary<ushort, TakeEffect> Arriving = new();

    private readonly NetClient _netClient;
    private readonly BossDeathManager _bossDeath;

    /// <summary>Why the run or match does not allow it to go on, null while it does.</summary>
    private readonly Func<string?> _whyNot;

    /// <summary>What marks the threads as arrived.</summary>
    private readonly Action<Transform> _arrived;

    /// <summary>What it takes to keep her unhurt; also given back by itself should everything else fail.</summary>
    private readonly object _unhurt = new();

    private Step? _step;
    private string _character = "";
    private bool _debug, _confirmed, _relinquished, _dark, _owesControl;
    private float _time, _stepTime, _answerBy, _rising;
    private string _scene = "";
    private Vector3 _figure;
    private object? _fight;
    private Vector3 _held;
    private float _room;
    private bool _moved;
    private AudioSource? _yell;
    private CameraShakeProfile? _rumble;
    private TakeEffect? _effect;

    public TakeShow(NetClient netClient, BossDeathManager bossDeath, Func<string?> whyNot, Action<Transform> arrived) {
        _netClient = netClient;
        _bossDeath = bossDeath;
        _whyNot = whyNot;
        _arrived = arrived;
    }

    public bool Running => _step != null;

    /// <summary>The character whose cocoon the show is of, while the server has not said that it is hers.</summary>
    public string? Waiting => Running && !_confirmed ? _character : null;

    public string Character => Running ? _character : "";

    public void Confirm() => _confirmed = true;

    /// <summary>
    /// The full form. It begins with the next frame, so that the blow that started it is over.
    /// </summary>
    /// <param name="character">Whose cocoon.</param>
    /// <param name="figure">Where the cocoon lay.</param>
    /// <param name="answerSeconds">How long the server has to say that it is hers; 0 with nobody to ask.</param>
    /// <param name="shadow">The dark Hornet out of it, null without one.</param>
    public void Start(string character, Vector3 figure, GameObject? shadow, float answerSeconds) {
        if (Running) Release("another");

        _character = character;
        _figure = figure;
        _debug = answerSeconds <= 0f;
        _confirmed = _debug;
        _answerBy = Time.unscaledTime + answerSeconds;
        _time = _stepTime = 0f;
        _scene = SceneUtil.GetCurrentSceneName();
        _fight = _bossDeath.PhaseHere;
        _step = Step.Pending;
        Hides = true;
        // To be seen from the blow on
        var hero = HeroController.SilentInstance;
        if (hero != null) _effect = TakeEffect.Create(figure, shadow, hero.transform, true, _arrived);
    }

    /// <summary>The threads and nothing else: for a cocoon that was taken before.</summary>
    /// <param name="player">Who gets them, null for the own player.</param>
    /// <param name="figure">Where the cocoon lay.</param>
    /// <param name="target">Who they go to.</param>
    /// <param name="full">With the glow, at the pace of the full form.</param>
    public void Show(ushort? player, Vector3 figure, GameObject? shadow, Transform target, bool full) {
        var effect = TakeEffect.Create(figure, shadow, target, full, _arrived);
        if (player is { } id && effect != null) Arriving[id] = effect;
    }

    /// <summary>Once a frame.</summary>
    public void Tick() {
        var hero = HeroController.SilentInstance;
        if (_owesControl && hero != null && !hero.cState.transitioning) {
            _owesControl = false;
            if (!IsOthers(hero)) {
                Guarded(hero.RegainControl);
                Guarded(hero.AcceptInput);
            }
        }

        if (_step == null) return;

        try {
            if (WhyStop(hero) is { } why) {
                Release(why);
                return;
            }

            var seconds = Time.deltaTime;
            _time += seconds;
            _stepTime += seconds;
            if (_time > LimitSeconds) {
                Release("limit");
                return;
            }

            Advance(hero!);
        } catch (Exception e) {
            Logger.Error($"Taking a cocoon failed:\n{e}");
            Release("error");
        }
    }

    private string? WhyStop(HeroController? hero) {
        if (hero == null) return "no_hero";
        if (EventHooks.IsReturningToMainMenu) return "menu";
        if (!_netClient.IsConnected) return "disconnected";
        if (SceneUtil.GetCurrentSceneName() != _scene || hero.cState.transitioning) return "room";
        if (hero.cState.dead || hero.cState.hazardDeath) return "death";
        if (IsOthers(hero)) return "down";
        if (!Equals(_fight, _bossDeath.PhaseHere)) return "boss_fight";
        return _debug ? null : _whyNot();
    }

    /// <summary>Whether something else holds her now, which her control is left to.</summary>
    private bool IsOthers(HeroController hero) => hero.cState.dead || _bossDeath.IsDown || WorldSpectator.IsSpectating;

    private void Next(Step step) {
        _step = step;
        _stepTime = 0f;
        TestEventLog.Log("take_step", ("step", step.ToString()), ("seconds", _time));
    }

    private void Advance(HeroController hero) {
        switch (_step) {
            case Step.Pending:
                Lock(hero);
                break;
            case Step.Glow:
                Hang(hero, _room >= Jolt ? Jolt * Mathf.Sin(Mathf.PI * Mathf.Clamp01(_stepTime / JoltSeconds)) : 0f);
                if (_stepTime >= GlowSeconds) Catch(hero);
                break;
            case Step.Threads:
                Hang(hero, Mathf.Min(Lift, _room) * Mathf.SmoothStep(0f, 1f, _stepTime / LiftSeconds));
                DownShow.DrawHeld(
                    hero.GetComponent<tk2dSpriteAnimator>(),
                    hero.GetComponent<HeroAnimationController>().GetClip(DownShow.HeldClip), _stepTime
                );
                if (_effect != null ? !_effect.Arrived : _stepTime < ThreadsSeconds) return;

                // Somebody was faster, or no answer yet: nothing of the black before it is certain
                if (!_confirmed) {
                    if (Time.unscaledTime > _answerBy) Release("no_answer");
                    return;
                }

                Pull(hero);
                break;
            case Step.Black:
                if (!_moved) {
                    Hang(hero, Mathf.Min(Lift, _room));
                    if (_stepTime >= MoveAfter) Place(hero);
                    return;
                }

                Follow(hero);
                if (_stepTime < BlackSeconds) return;

                _dark = false;
                Watching.Fade(new Color(0f, 0f, 0f, 0f), LightSeconds);
                Next(Step.Lying);
                break;
            case Step.Lying:
                if (_stepTime < LightSeconds + LieSeconds) return;

                _rising = BossDeathManager.StartRise(hero);
                Next(Step.Rising);
                break;
            case Step.Rising:
                if (_stepTime >= _rising) Release("done");
                break;
        }
    }

    /// <summary>Take her over as the game's scenes do, at once and where she is, also in the air.</summary>
    private void Lock(HeroController hero) {
        _relinquished = true;
        HeroInvincibilitySource.Add(_unhurt);
        hero.RelinquishControl();
        hero.StopAnimationControl();
        hero.CancelAttack();
        EventRegister.SendEvent(EventRegisterEvents.FsmCancel);
        hero.AffectedByGravity(false);
        hero.GetComponent<Rigidbody2D>().linearVelocity = Vector2.zero;
        if (_figure.x > hero.transform.position.x) hero.FaceRight();
        else hero.FaceLeft();

        _held = hero.transform.position;
        _room = RoomAbove(hero);
        _moved = false;
        hero.GetComponent<HeroAnimationController>().PlayClipForced(hero.cState.onGround ? "Idle" : "Airborne");
        TakeVoice.Play(TakeVoice.Start);
        Next(Step.Glow);
    }

    /// <summary>How far she can be drawn up without going into anything.</summary>
    private static float RoomAbove(HeroController hero) {
        var box = hero.GetComponent<Collider2D>();
        if (box == null) return 0f;

        var top = new Vector2(box.bounds.center.x, box.bounds.max.y);
        return Helper.IsRayHittingNoTriggers(top, Vector2.up, Lift + 0.1f, 1 << 8, out var hit)
            ? Mathf.Max(0f, hit.distance - 0.1f)
            : Lift;
    }

    private void Hang(HeroController hero, float up) {
        hero.GetComponent<Rigidbody2D>().linearVelocity = Vector2.zero;
        hero.transform.position = _held + new Vector3(0f, up, 0f);
    }

    /// <summary>The first thread leaves: she is caught, and cries out.</summary>
    private void Catch(HeroController hero) {
        // The others show the same held pose until she lies
        if (_netClient.IsConnected) {
            _netClient.UpdateManager.UpdatePlayerAnimation(
                Animation.AnimationClip.DownedFall, 0, [(byte) DownShow.Held]
            );
        }

        _yell = TakeVoice.Play(TakeVoice.Yell);
        Guarded(() => {
            _rumble = GlobalSettings.Camera.MainCameraShakeManager != null
                ? GlobalSettings.Camera._instance.medRumble
                : null;
            if (_rumble != null) GlobalSettings.Camera.MainCameraShakeManager!.DoShake(_rumble, hero, false);
        });
        Next(Step.Threads);
    }

    /// <summary>The threads pull tight.</summary>
    private void Pull(HeroController hero) {
        Quiet();
        TakeVoice.Play(TakeVoice.Impact);
        Guarded(() => {
            var camera = GlobalSettings.Camera.MainCameraShakeManager;
            if (camera != null) camera.DoShake(GlobalSettings.Camera._instance.averageShake, hero, false);
        });
        _dark = true;
        Watching.Fade(Color.black, BlackInSeconds);
        Next(Step.Black);
    }

    /// <summary>Stop the yell and the rumble.</summary>
    private void Quiet() {
        if (_yell != null) Guarded(_yell.Stop);
        _yell = null;
        var rumble = _rumble;
        _rumble = null;
        if (rumble != null) Guarded(() => GlobalSettings.Camera.MainCameraShakeManager.CancelShake(rumble));
    }

    /// <summary>In the black: onto safe ground, lying.</summary>
    private void Place(HeroController hero) {
        _moved = true;
        Hides = false;
        var from = hero.transform.position;
        var (at, way) = _bossDeath.SpotAfterTaking(hero);
        hero.transform.position = at;
        hero.GetComponent<Rigidbody2D>().linearVelocity = Vector2.zero;
        hero.AffectedByGravity(true);
        // Or the way down before counts as a long fall
        hero.ResetHardLandingTimer();
        // Or a hazard would put her back to where she was
        if (way != "none") hero.SetHazardRespawn(at, hero.cState.facingRight);
        hero.GetComponent<HeroAnimationController>().PlayClipForced("Prostrate");
        TestEventLog.Log(
            "take_place", ("way", way), ("distance", Vector2.Distance(from, at)), ("x", at.x), ("y", at.y)
        );
        Follow(hero);
    }

    /// <summary>The camera is there before the light is, without a sweep.</summary>
    private static void Follow(HeroController hero) {
        var camera = global::GameManager.instance.cameraCtrl;
        // Not "direct": that ignores the zone
        if (camera != null) camera.PositionToHeroInstant(false);
    }

    /// <summary>
    /// Give everything back. Safe to call at any time, as often as wanted; each part is on its own.
    /// </summary>
    public void Release(string why) {
        if (_step == null) return;

        var step = _step;
        _step = null;
        // Or the others see her hang on while she stands still again
        if (step == Step.Threads && why != "done" && _netClient.IsConnected) {
            Guarded(() => _netClient.UpdateManager.UpdatePlayerAnimation(Animation.AnimationClip.Idle, 0, null));
        }
        Hides = false;
        Quiet();
        TestEventLog.Log("take_end", ("why", why), ("step", step.ToString()), ("seconds", _time));

        var done = why == "done";
        // What was on the way to her goes with an early end
        if (!done && _effect != null) Guarded(() => Object.Destroy(_effect!.gameObject));
        _effect = null;
        if (_dark) {
            _dark = false;
            Guarded(() => Watching.Fade(new Color(0f, 0f, 0f, 0f), why is "menu" or "room" ? 0f : 0.2f));
        }

        if (!_relinquished) return;

        _relinquished = false;
        Guarded(() => HeroInvincibilitySource.Remove(_unhurt));
        var hero = HeroController.SilentInstance;
        if (hero == null) return;

        // Also for who goes down or dies in the air of it; a watcher is held by the watching
        if (!WorldSpectator.IsSpectating && !hero.cState.transitioning) Guarded(() => hero.AffectedByGravity(true));
        // Who is down, dead or watching is held by what did that
        if (IsOthers(hero)) return;

        Guarded(hero.ResetHardLandingTimer);
        Guarded(hero.StartAnimationControl);
        // Not in the middle of the way into a room
        if (hero.cState.transitioning) _owesControl = true;
        else {
            Guarded(hero.RegainControl);
            Guarded(hero.AcceptInput);
        }

        Guarded(() => BossDeathManager.Blink(hero, AfterSeconds));
    }

    private static void Guarded(Action action) {
        try {
            action();
        } catch (Exception e) {
            Logger.Error($"Could not give back after taking a cocoon:\n{e}");
        }
    }
}

/// <summary>What of a <see cref="TakeEffect"/> is shown: all, or for trying it out one half.</summary>
internal enum TakePart { All, Glow, Threads }

/// <summary>
/// The figure in the broken shell, its glow and the threads to who takes it, as every game shows it for itself. It goes
/// with the room, and with its end.
/// </summary>
internal class TakeEffect : MonoBehaviour {
    private const int Strands = 14, Points = 28, RimCopies = 8;

    /// <summary>The length of a thread, in parts of its flight.</summary>
    private const float Length = 0.8f;

    /// <summary>How long after the arrival the others still keep the aura and the infested bar back: until the
    /// screen of who took it is black.</summary>
    private const float UntilBlack = 0.2f;

    /// <summary>How long she takes to come out of the half seen state of the shell into her full strength.</summary>
    private const float EmergeSeconds = 0.1f;

    private static readonly Color Pale = new(0.82f, 0.88f, 1f), Edge = new(0.04f, 0.04f, 0.09f);

    private static Material? _lineMaterial;
    private static Sprite? _light;

    private Transform _target = null!;
    private Action<Transform>? _arrive;
    private Transform? _holder, _figure;
    private Vector3 _middle, _size;
    private float _from = 1f, _faint = 1f;
    private Vector2 _shake;
    private float[] _tilt = [], _wide = [], _height = [], _climb = [], _round = [];
    private SpriteRenderer? _body, _white, _halo;
    private readonly List<SpriteRenderer> _rim = [];
    private LineRenderer[] _lines = [], _edges = [];
    private Vector3[] _starts = [];
    private float[] _launch = [], _lift = [], _angle = [];
    private float _time, _glowStart, _glowSeconds, _start, _spread, _flight, _wind, _nextTremble;
    private int _layer, _order;
    private bool _arrivedSaid, _full;
    private TakePart _part;

    /// <summary>Whether the threads have reached her and pulled tight.</summary>
    public bool Arrived => _arrivedSaid;

    /// <summary>Whether what she carries then may be seen by others.</summary>
    public bool Over => _time >= End + (_full ? UntilBlack : 0f);

    private float End => _start + _spread + _flight + _wind;

    /// <param name="cocoon">Where the cocoon lay.</param>
    /// <param name="figure">The dark Hornet out of it, which is the effect's from here on; null without one.</param>
    public static TakeEffect? Create(
        Vector3 cocoon, GameObject? figure, Transform target, bool full, Action<Transform> arrive,
        TakePart part = TakePart.All
    ) {
        try {
            var anchor = new GameObject("SSMP Take");
            anchor.transform.position = cocoon;
            var effect = anchor.AddComponent<TakeEffect>();
            effect._part = part;
            effect.Make(cocoon, figure, target, full, arrive);
            return effect;
        } catch (Exception e) {
            Logger.Warn($"Could not show the taking of a cocoon: {e.Message}");
            if (figure != null) Destroy(figure);
            return null;
        }
    }

    private void Make(Vector3 cocoon, GameObject? figure, Transform target, bool full, Action<Transform> arrive) {
        _target = target;
        _arrive = arrive;
        _full = full;
        // The burst of the breaking shell covers the first fifth of a second
        _glowStart = full ? 0.1f : 0f;
        _glowSeconds = full ? 0.3f : 0f;
        _start = full ? 0.4f : 0f;
        _spread = full ? 0.4f : 0.08f;
        _flight = full ? 0.5f : 0.22f;
        _wind = full ? 0.7f : 0.1f;
        if (_part == TakePart.Threads) _glowStart = _glowSeconds = _start = 0f;
        // The threads never leave
        else if (_part == TakePart.Glow) _start = 1000f;

        // In front of the debris and the scenery
        var look = target.GetComponent<MeshRenderer>();
        _layer = look != null ? look.sortingLayerID : 0;
        _order = look != null ? look.sortingOrder : 0;

        var centre = cocoon;
        var size = new Vector2(0.8f, 1.2f);
        _body = figure == null ? null : figure.GetComponent<SpriteRenderer>();
        if (_body != null && _body.sprite != null) {
            var bounds = _body.bounds;
            centre = bounds.center;
            size = bounds.size;
            // Held at its top, so that it is used up from below
            _holder = new GameObject("Figure").transform;
            _holder.SetParent(transform, false);
            _holder.position = new Vector3(centre.x, bounds.max.y, figure!.transform.position.z);
            _figure = figure.transform;
            _figure.SetParent(_holder, true);
            // As she lay in the shell, or in her own size already
            _faint = _body.color.a;
            _from = _faint < 1f ? CocoonVisual.LyingSize : 1f;
            _size = _figure.localScale / _from;
            _middle = _holder.InverseTransformPoint(centre);
            // Held where she will end when she has grown
            var grown = size.y / _from;
            var top = new Vector3(centre.x, centre.y + grown / 2f, _holder.position.z);
            var move = top - _holder.position;
            _holder.position = top;
            _figure.position -= move;
            _middle -= move;
            Order(_body, 3);
            if (full) {
                MakeRim(_body);
                _white = Silhouette(_body, "Glow", 4);
            }
        } else if (figure != null) {
            Destroy(figure);
        }

        if (full) {
            _halo = Halo(centre);
            Sound(HeroController.SilentInstance?.audioCtrl?.nailArtCharge?.clip);
        }

        TestEventLog.Log(
            "take_effect", ("full", full), ("figure", _body != null && _body.sprite != null ? _body.sprite.name : null),
            ("x", cocoon.x), ("y", cocoon.y)
        );

        MakeThreads(centre, size);
    }

    private void MakeThreads(Vector3 centre, Vector2 size) {
        _lineMaterial ??= new Material(Shader.Find("Sprites/Default"));
        var thick = LooksSettings.Current.Thick;
        _lines = new LineRenderer[Strands];
        _edges = new LineRenderer[Strands];
        _starts = new Vector3[Strands];
        _launch = new float[Strands];
        _lift = new float[Strands];
        _angle = new float[Strands];
        _tilt = new float[Strands];
        _wide = new float[Strands];
        _height = new float[Strands];
        _climb = new float[Strands];
        _round = new float[Strands];
        for (var i = 0; i < Strands; i++) {
            _edges[i] = Line(0.045f * thick + 0.045f, Edge, Edge, 5);
            _lines[i] = Line(0.045f * thick, Color.white, Pale, 6);
            _starts[i] = centre + new Vector3(
                UnityEngine.Random.Range(-0.35f, 0.35f) * size.x, UnityEngine.Random.Range(-0.35f, 0.35f) * size.y, 0f
            );
            // One after another, each arc its own: mostly high, some low
            _launch[i] = _spread * i / (Strands - 1f);
            _lift[i] = i % 4 == 3 ? -0.6f : 1.2f + 2.2f * (i * 5 % Strands) / Strands;
            _angle[i] = i * 2.4f;
            // No two wound alike: its own slant, width, height and way, so that they cross
            _tilt[i] = UnityEngine.Random.Range(-0.45f, 0.45f) + (i % 5 == 2 ? (i % 2 == 0 ? 0.7f : -0.7f) : 0f);
            _wide[i] = UnityEngine.Random.Range(0.7f, 1.2f);
            _height[i] = -1f + 1.9f * (i * 9 % Strands) / (Strands - 1f) + UnityEngine.Random.Range(-0.12f, 0.12f);
            _climb[i] = UnityEngine.Random.Range(-0.55f, 0.55f);
            _round[i] = UnityEngine.Random.Range(2.2f, 4f) * Mathf.PI * (i % 3 == 0 ? -1f : 1f);
        }
    }

    private LineRenderer Line(float width, Color head, Color tail, int order) {
        var line = new GameObject("Thread").AddComponent<LineRenderer>();
        line.transform.SetParent(transform, false);
        line.sharedMaterial = _lineMaterial;
        line.useWorldSpace = true;
        line.positionCount = Points;
        line.widthCurve = new AnimationCurve(
            new Keyframe(0f, 0.45f), new Keyframe(0.15f, 1f), new Keyframe(0.6f, 0.75f), new Keyframe(1f, 0.1f)
        );
        line.widthMultiplier = width;
        line.startColor = head;
        line.endColor = tail;
        line.sortingLayerID = _layer;
        line.sortingOrder = _order + order;
        line.enabled = false;
        return line;
    }

    private void Update() {
        if (_target == null) {
            Destroy(gameObject);
            return;
        }

        _time += Time.deltaTime;
        var glow = _glowSeconds <= 0f ? 1f : Mathf.Clamp01((_time - _glowStart) / _glowSeconds);
        // Used up as the threads leave it
        var used = Mathf.Clamp01((_time - _start) / (_spread + _flight * 0.6f));
        var left = 1f - Mathf.Clamp01((used - 0.6f) / 0.4f);

        var emerged = Mathf.SmoothStep(0f, 1f, _time / EmergeSeconds);
        if (_holder != null && _figure != null && _body != null && _body.sprite != null) {
            _holder.localScale = new Vector3(1f - 0.45f * used, 1f - 0.85f * used, 1f);
            if (Time.deltaTime > 0f && _time >= _nextTremble) {
                _nextTremble = _time + 0.035f;
                _shake = UnityEngine.Random.insideUnitCircle * (0.025f + 0.03f * glow);
            }

            // Grows about her middle
            var scale = _size * Mathf.Lerp(_from, 1f, emerged);
            _figure.localScale = scale;
            _figure.localPosition = _middle + (Vector3) _shake -
                                    _figure.localRotation * Vector3.Scale(_body.sprite.bounds.center, scale);
        }

        if (_body != null) Alpha(_body, left * Mathf.Lerp(_faint, 1f, emerged));
        if (_white != null) Alpha(_white, glow * left);
        foreach (var rim in _rim) Alpha(rim, (0.75f + 0.25f * glow) * left);
        if (_halo != null) {
            Alpha(_halo, (0.45f + 0.35f * glow) * left);
            _halo.transform.localScale = Vector3.one * (2.4f + 1.4f * glow);
        }

        Draw();
        if (!_arrivedSaid && _time >= End) {
            _arrivedSaid = true;
            Arrive();
        }

        // Long enough for the Bind silk, the sound of the arrival and what the others wait for
        if (_time > (_part == TakePart.Glow ? 1.3f : End + 1.5f)) Destroy(gameObject);
    }

    private static void Alpha(SpriteRenderer sprite, float alpha) {
        var colour = sprite.color;
        colour.a = alpha;
        sprite.color = colour;
    }

    /// <summary>
    /// Each thread flies in an arc to her, winds round her and pulls tight. Along its way, 0 to 1 is the flight and 1
    /// to 2 the winding.
    /// </summary>
    private void Draw() {
        var collider = _target.GetComponent<Collider2D>();
        var to = collider != null && collider.enabled ? (Vector3) (Vector2) collider.bounds.center : _target.position;
        to.z = _target.position.z - 0.001f;
        for (var i = 0; i < Strands; i++) {
            var passed = _time - _start - _launch[i];
            // All are tight at the same moment: the first ones wind longer
            var winding = _wind + _spread - _launch[i];
            var head = passed < _flight ? passed / _flight : 1f + (passed - _flight) / winding;
            var shown = passed > 0f && head - Length < 2f;
            _lines[i].enabled = _edges[i].enabled = shown;
            if (!shown) continue;

            for (var p = 0; p < Points; p++) {
                var u = Mathf.Clamp(head - Length * p / (Points - 1), 0f, 2f);
                var at = At(i, u, to);
                _lines[i].SetPosition(p, at);
                _edges[i].SetPosition(p, at);
            }
        }
    }

    private Vector3 At(int i, float u, Vector3 to) {
        if (u > 1f) return to + Wound(i, u - 1f);

        var end = to + Wound(i, 0f);
        var middle = Vector3.Lerp(_starts[i], end, 0.5f) + Vector3.up * _lift[i];
        var a = Vector3.Lerp(_starts[i], middle, u);
        var b = Vector3.Lerp(middle, end, u);
        return Vector3.Lerp(a, b, u);
    }

    /// <summary>Where a thread is on its way round her, from where it meets her (0) to drawn tight (1).</summary>
    private Vector3 Wound(int i, float part) {
        var tight = part * part;
        var turn = _angle[i] + part * _round[i];
        var height = _height[i] + _climb[i] * part;
        var width = Shape(height) * _wide[i] * Mathf.Lerp(1.25f, 0.55f, tight);
        var across = Mathf.Cos(turn) * width;
        // Seen a little from above, and slanted
        return new Vector3(across, height + Mathf.Sin(turn) * width * 0.25f + across * _tilt[i], 0f);
    }

    /// <summary>Half the width of who is wrapped, by the height from their middle: narrow at feet and neck.</summary>
    private static float Shape(float height) =>
        height < -0.5f ? Mathf.Lerp(0.2f, 0.7f, (height + 1.1f) / 0.6f)
        : height < 0.3f ? Mathf.Lerp(0.7f, 0.3f, (height + 0.5f) / 0.8f)
        : height < 0.75f ? Mathf.Lerp(0.3f, 0.55f, (height - 0.3f) / 0.45f)
        : Mathf.Lerp(0.55f, 0.2f, (height - 0.75f) / 0.5f);

    private void Arrive() {
        try {
            _arrive?.Invoke(_target);
            Sound(HeroController.SilentInstance?.nailArtChargeComplete);
            BindSilk();
        } catch (Exception e) {
            Logger.Warn($"Could not show the arrival of the threads: {e.Message}");
        }
    }

    /// <summary>The game's silk of a Bind, once, around whoever the threads went into.</summary>
    private void BindSilk() {
        var hero = HeroController.SilentInstance;
        var source = hero == null ? null :
            hero.gameObject.FindGameObjectInChildren("Bind Effects")?.FindGameObjectInChildren("Bind Silk");
        if (hero == null || source == null) return;

        var copy = RemoteCopy.Create(source, transform);
        copy.transform.position = _target.position + (source.transform.position - hero.transform.position);
        copy.SetActive(true);
        var animator = copy.GetComponent<tk2dSpriteAnimator>();
        var clip = animator == null ? null : animator.GetClipByName("Bind Silk Quick");
        if (clip != null) animator!.Play(clip);
    }

    private void Sound(AudioClip? clip) {
        if (clip != null) AudioUtil.GetAudioSourceObject(gameObject).PlayOneShot(clip);
    }

    private void Order(SpriteRenderer sprite, int order) {
        sprite.sortingLayerID = _layer;
        sprite.sortingOrder = _order + order;
    }

    /// <summary>A pale edge: the shape once more, moved a little to every side, behind the dark figure.</summary>
    private void MakeRim(SpriteRenderer body) {
        for (var i = 0; i < RimCopies; i++) {
            if (Silhouette(body, "Rim", 2) is not { } copy) return;

            var angle = i * Mathf.PI * 2f / RimCopies;
            copy.transform.localPosition = new Vector3(Mathf.Cos(angle), Mathf.Sin(angle), 0f) * 0.07f;
            copy.color = new Color(Pale.r, Pale.g, Pale.b, 0.75f);
            _rim.Add(copy);
        }
    }

    /// <summary>The same picture once more, all in one colour.</summary>
    private SpriteRenderer? Silhouette(SpriteRenderer body, string name, int order) {
        var shader = Shader.Find("GUI/Text Shader");
        if (shader == null) return null;

        var made = new GameObject(name).AddComponent<SpriteRenderer>();
        made.transform.SetParent(body.transform, false);
        made.sprite = body.sprite;
        made.flipX = body.flipX;
        made.material = new Material(shader);
        Order(made, order);
        made.color = new Color(1f, 1f, 1f, 0f);
        return made;
    }

    /// <summary>A soft round light behind the figure, made here.</summary>
    private SpriteRenderer Halo(Vector3 at) {
        if (_light == null) {
            const int size = 64;
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
            for (var x = 0; x < size; x++) {
                for (var y = 0; y < size; y++) {
                    var away = new Vector2(x - size / 2f, y - size / 2f).magnitude / (size / 2f);
                    var strength = Mathf.Clamp01(1f - away);
                    texture.SetPixel(x, y, new Color(1f, 1f, 1f, strength * strength));
                }
            }

            texture.Apply();
            _light = Sprite.Create(texture, new Rect(0f, 0f, size, size), new Vector2(0.5f, 0.5f), size);
        }

        var made = new GameObject("Light").AddComponent<SpriteRenderer>();
        made.transform.SetParent(transform, false);
        made.transform.position = at;
        made.sprite = _light;
        made.color = new Color(Pale.r, Pale.g, Pale.b, 0f);
        Order(made, 1);
        return made;
    }

    private void OnDestroy() {
        if (_white != null) Destroy(_white.sharedMaterial);
        foreach (var rim in _rim) {
            if (rim != null) Destroy(rim.sharedMaterial);
        }
    }
}
