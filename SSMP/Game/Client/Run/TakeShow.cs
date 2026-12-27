// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections;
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
/// is a state that is stepped once a frame with game time (which the pause menu does not stop online); whatever ends it
/// goes through <see cref="Release"/>.
/// </summary>
internal class TakeShow {
    /// <summary>The longest it may hold her, in seconds of game time.</summary>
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

    /// <summary>How long she cannot be hurt after it, with nothing to see of it.</summary>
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
    private object _unhurt = new();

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
        _unhurt = new object();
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
        // Quietly a moment longer: the game's blinking is mostly white, and looked like a glow stuck on her
        var unhurt = _unhurt;
        if (why is "session" or "reset" or "menu" or "disconnected") {
            Guarded(() => HeroInvincibilitySource.Remove(unhurt));
        } else {
            MonoBehaviourUtil.Instance.StartCoroutine(RemoveLater(unhurt));
        }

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

    }

    private static IEnumerator RemoveLater(object unhurt) {
        yield return new WaitForSeconds(AfterSeconds);
        Guarded(() => HeroInvincibilitySource.Remove(unhurt));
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
// Create and its parts are also called by the animation window of the test harness, by reflection
internal enum TakePart { All, Glow, Threads }

/// <summary>
/// The figure in the broken shell, its glow and the threads to who takes it, as every game shows it for itself. It goes
/// with the room, and with its end.
/// </summary>
internal class TakeEffect : MonoBehaviour {
    private const int Strands = 14, Points = 48, Samples = 64, RimCopies = 8;

    /// <summary>The length of a thread in units, and how much faster it gets on its way (the power of the time).</summary>
    private const float Length = 1.5f, EaseIn = 1.8f;

    /// <summary>Her white glow: what it climbs to, what each thread adds for a moment, and how fast that goes.</summary>
    private const float Glow = 0.8f, Flash = 0.35f, FlashSeconds = 0.09f;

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
    private SpriteRenderer? _body, _white, _halo;
    private readonly List<SpriteRenderer> _rim = [];
    private LineRenderer[] _lines = [], _edges = [];
    private Vector3[] _starts = [], _outs = [], _ins = [];
    private float[] _launch = [], _widths = [];
    private bool[] _in = [];
    private readonly Vector3[] _way = new Vector3[Samples];
    private readonly float[] _far = new float[Samples];
    private Vector3 _aim;
    private bool _aimed;
    private int _entered;
    private float _flash, _level;
    private MeshRenderer? _shine;
    private MeshFilter? _shineShape;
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
        _spread = full ? 0.93f : 0.08f;
        _flight = full ? 0.5f : 0.22f;
        _wind = full ? 0.17f : 0.1f;
        if (_part == TakePart.Threads) _glowStart = _glowSeconds = _start = 0f;
        // The threads never leave
        else if (_part == TakePart.Glow) _start = 1000f;

        // In front of the debris and the scenery
        var look = target.GetComponent<MeshRenderer>();
        _layer = look != null ? look.sortingLayerID : 0;
        _order = look != null ? look.sortingOrder : 0;
        // Sorted as she is, by depth: a higher order would draw over the scenery in front of her
        var depth = target.position.z;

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
            _holder.position = new Vector3(centre.x, bounds.max.y, depth + 0.002f);
            var placed = figure!.transform.position;
            figure.transform.position = new Vector3(placed.x, placed.y, depth + 0.002f);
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
            Order(_body);
            if (full) {
                MakeRim(_body);
                _white = Silhouette(_body, "Glow", -0.0005f);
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
        _lines = new LineRenderer[Strands];
        _edges = new LineRenderer[Strands];
        _starts = new Vector3[Strands];
        _outs = new Vector3[Strands];
        _ins = new Vector3[Strands];
        _launch = new float[Strands];
        _widths = new float[Strands];
        _in = new bool[Strands];
        for (var i = 0; i < Strands; i++) {
            // Its own width: the slider for the auras is not for this
            _widths[i] = UnityEngine.Random.Range(0.11f, 0.16f);
            _edges[i] = Line(_widths[i] + 0.025f, new Color(Edge.r, Edge.g, Edge.b, 0.85f));
            _lines[i] = Line(_widths[i], Color.white);
            _starts[i] = centre + new Vector3(
                UnityEngine.Random.Range(-0.3f, 0.3f) * size.x, UnityEngine.Random.Range(-0.3f, 0.3f) * size.y, 0f
            );
            // Out to both sides in turn: most high above the shadow, every third far to the side
            var side = i % 2 == 0 ? -1f : 1f;
            _outs[i] = i % 3 == 2
                ? new Vector3(side * UnityEngine.Random.Range(5f, 6f), UnityEngine.Random.Range(1.5f, 2.8f), 0f)
                : new Vector3(side * UnityEngine.Random.Range(3f, 4.8f), UnityEngine.Random.Range(4f, 6f), 0f);
            _ins[i] = new Vector3(
                side * UnityEngine.Random.Range(1.4f, 2.6f), UnityEngine.Random.Range(-0.4f, 1.6f), 0f
            );
            _launch[i] = _spread * i / (Strands - 1f);
        }
    }

    /// <summary>A pure white thread, or its dark edge: a point at its tail.</summary>
    private LineRenderer Line(float width, Color colour) {
        var line = new GameObject("Thread").AddComponent<LineRenderer>();
        line.transform.SetParent(transform, false);
        line.sharedMaterial = _lineMaterial;
        line.useWorldSpace = true;
        line.positionCount = Points;
        line.numCapVertices = 2;
        line.widthCurve = new AnimationCurve(
            new Keyframe(0f, 0.45f), new Keyframe(0.15f, 1f), new Keyframe(0.55f, 0.65f), new Keyframe(1f, 0f)
        );
        line.widthMultiplier = width;
        line.startColor = line.endColor = colour;
        line.sortingLayerID = _layer;
        line.sortingOrder = _order;
        line.enabled = false;
        return line;
    }

    // Late: her frame of this moment is drawn by then
    private void LateUpdate() {
        if (_target == null) {
            Destroy(gameObject);
            return;
        }

        _time += Time.deltaTime;
        var glow = _glowSeconds <= 0f ? 1f : Mathf.Clamp01((_time - _glowStart) / _glowSeconds);
        // Used up in the same measure as she fills with light
        var used = _level;
        var left = 1f - used;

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
        // Darker again as it is used up: with both white it is not clear which one is her
        if (_white != null) Alpha(_white, glow * left * Mathf.Lerp(1f, 0.25f, used * 2f));
        foreach (var rim in _rim) Alpha(rim, (0.75f + 0.25f * glow) * left);
        if (_halo != null) {
            Alpha(_halo, (0.45f + 0.35f * glow) * left);
            _halo.transform.localScale = Vector3.one * (2.4f + 1.4f * glow);
        }

        Draw();
        Shine();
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
    /// Each thread leaves the shadow in a wide arc, gets faster on its way and goes into the middle of her, its tail
    /// after its head.
    /// </summary>
    private void Draw() {
        _level = Mathf.MoveTowards(_level, (float) _entered / Strands, Time.deltaTime * 4f);
        var chest = Chest();
        _entered = 0;
        for (var i = 0; i < Strands; i++) {
            var time = (_time - _start - _launch[i]) / _flight;
            if (time >= 1f) {
                _entered++;
                if (!_in[i]) {
                    _in[i] = true;
                    _flash = Flash;
                }
            }

            if (time <= 0f) {
                _lines[i].enabled = _edges[i].enabled = false;
                continue;
            }

            var length = Way(i, chest);
            // Past the end it keeps the speed it has there, until the tail is in as well
            var head = time < 1f ? Mathf.Pow(time, EaseIn) * length : length * (1f + EaseIn * (time - 1f));
            var tail = head - Length;
            var shown = tail < length;
            _lines[i].enabled = _edges[i].enabled = shown;
            if (!shown) continue;

            var from = Mathf.Min(head, length);
            var to = Mathf.Max(0f, tail);
            for (var p = 0; p < Points; p++) {
                var at = At(Mathf.Lerp(from, to, p / (Points - 1f)));
                _lines[i].SetPosition(p, at);
                _edges[i].SetPosition(p, at + Vector3.forward * 0.0005f);
            }
        }
    }

    /// <summary>Take the way of a thread as points with their distance from its start; its length comes back.</summary>
    private float Way(int i, Vector3 chest) {
        var start = new Vector3(_starts[i].x, _starts[i].y, chest.z);
        var first = start + _outs[i];
        var second = chest + _ins[i];
        for (var s = 0; s < Samples; s++) {
            var u = s / (Samples - 1f);
            var v = 1f - u;
            _way[s] = v * v * v * start + 3f * v * v * u * first + 3f * v * u * u * second + u * u * u * chest;
            _far[s] = s == 0 ? 0f : _far[s - 1] + Vector3.Distance(_way[s - 1], _way[s]);
        }

        return _far[Samples - 1];
    }

    private Vector3 At(float far) {
        var s = Array.BinarySearch(_far, far);
        if (s >= 0) return _way[s];

        s = Mathf.Clamp(~s, 1, Samples - 1);
        return Vector3.Lerp(_way[s - 1], _way[s], Mathf.InverseLerp(_far[s - 1], _far[s], far));
    }

    /// <summary>
    /// The middle of what is drawn of her now, smoothed, and a little towards the cape: her pose in the threads lies
    /// flat and high, far from the middle of what she collides with.
    /// </summary>
    private Vector3 Chest() {
        var look = _target.GetComponent<MeshRenderer>();
        var middle = look != null && look.enabled ? look.bounds.center : _target.position;
        // Her art faces left at a positive scale
        middle.x += Mathf.Sign(_target.lossyScale.x) * 0.12f;
        var offset = middle - _target.position;
        _aim = _aimed ? Vector3.Lerp(_aim, offset, 1f - Mathf.Exp(-12f * Time.deltaTime)) : offset;
        _aimed = true;
        var chest = _target.position + _aim;
        // Just in front of her
        chest.z = _target.position.z - 0.002f;
        return chest;
    }

    /// <summary>Her own frame once more, all white, as strong as she is full.</summary>
    private void Shine() {
        if (!_full || _part != TakePart.All && _part != TakePart.Threads) return;

        var sprite = _target.GetComponent<tk2dSprite>();
        var shape = _target.GetComponent<MeshFilter>();
        var look = _target.GetComponent<MeshRenderer>();
        var definition = sprite == null ? null : sprite.CurrentSprite;
        var material = definition == null ? null
            : definition.materialInst != null ? definition.materialInst : definition.material;
        _flash = Mathf.MoveTowards(_flash, 0f, Time.deltaTime * Flash / FlashSeconds);
        // Gone in the black, before the light shows her lying
        var alpha = Mathf.Min(1f, Glow * _level + _flash) * (1f - Mathf.Clamp01((_time - End - 0.15f) / 0.35f));
        if (_shine == null) {
            var shader = Shader.Find("GUI/Text Shader");
            if (shader == null || shape == null || look == null) return;

            var made = new GameObject("Shine");
            made.transform.SetParent(transform, false);
            _shineShape = made.AddComponent<MeshFilter>();
            _shine = made.AddComponent<MeshRenderer>();
            _shine.material = new Material(shader);
            _shine.sortingLayerID = _layer;
            _shine.sortingOrder = _order;
        }

        _shine.enabled = alpha > 0.01f && material != null && shape != null && look != null && look.enabled;
        if (!_shine.enabled) return;

        _shineShape!.sharedMesh = shape!.sharedMesh;
        _shine.sharedMaterial.mainTexture = material!.mainTexture;
        _shine.sharedMaterial.color = new Color(1f, 1f, 1f, alpha);
        var at = _target.position;
        _shine.transform.position = new Vector3(at.x, at.y, at.z - 0.001f);
        _shine.transform.rotation = _target.rotation;
        _shine.transform.localScale = _target.lossyScale;
    }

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
    private void BindSilk() => BindSilk(transform, _target, "Bind Silk Quick", 0f);

    /// <summary>A copy of the silk around a target, under a parent that ends it.</summary>
    public static bool BindSilk(
        Transform parent, Transform target, string clipName, float seconds, float scale = 1f
    ) {
        var hero = HeroController.SilentInstance;
        var source = hero == null ? null :
            hero.gameObject.FindGameObjectInChildren("Bind Effects")?.FindGameObjectInChildren("Bind Silk");
        if (hero == null || source == null) return false;

        var copy = RemoteCopy.Create(source, parent);
        copy.transform.position = target.position + (source.transform.position - hero.transform.position);
        copy.transform.localScale *= scale;
        if (seconds > 0f) Destroy(copy, seconds);
        copy.SetActive(true);
        var animator = copy.GetComponent<tk2dSpriteAnimator>();
        var clip = animator == null ? null : animator.GetClipByName(clipName);
        if (clip != null) animator!.Play(clip);
        return clip != null;
    }

    private void Sound(AudioClip? clip) {
        if (clip != null) AudioUtil.GetAudioSourceObject(gameObject).PlayOneShot(clip);
    }

    private void Order(SpriteRenderer sprite) {
        sprite.sortingLayerID = _layer;
        sprite.sortingOrder = _order;
    }

    /// <summary>A pale edge: the shape once more, moved a little to every side, behind the dark figure.</summary>
    private void MakeRim(SpriteRenderer body) {
        for (var i = 0; i < RimCopies; i++) {
            if (Silhouette(body, "Rim", 0.0005f) is not { } copy) return;

            var angle = i * Mathf.PI * 2f / RimCopies;
            copy.transform.localPosition = new Vector3(
                Mathf.Cos(angle) * 0.07f, Mathf.Sin(angle) * 0.07f, copy.transform.localPosition.z
            );
            copy.color = new Color(Pale.r, Pale.g, Pale.b, 0.75f);
            _rim.Add(copy);
        }
    }

    /// <summary>The same picture once more, all in one colour.</summary>
    private SpriteRenderer? Silhouette(SpriteRenderer body, string name, float depth) {
        var shader = Shader.Find("GUI/Text Shader");
        if (shader == null) return null;

        var made = new GameObject(name).AddComponent<SpriteRenderer>();
        made.transform.SetParent(body.transform, false);
        made.transform.localPosition = new Vector3(0f, 0f, depth);
        made.sprite = body.sprite;
        made.flipX = body.flipX;
        made.material = new Material(shader);
        Order(made);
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
        made.transform.position = new Vector3(at.x, at.y, _target.position.z + 0.004f);
        made.sprite = _light;
        made.color = new Color(Pale.r, Pale.g, Pale.b, 0f);
        Order(made);
        return made;
    }

    private void OnDestroy() {
        if (_white != null) Destroy(_white.sharedMaterial);
        if (_shine != null) Destroy(_shine.sharedMaterial);
        foreach (var rim in _rim) {
            if (rim != null) Destroy(rim.sharedMaterial);
        }
    }
}
