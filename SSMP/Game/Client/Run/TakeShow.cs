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
/// What taking a cocoon does to the own player: she is locked, the shadow in the broken shell glows and goes over into
/// her in threads, she falls, and gets up out of the black as after a won boss fight. It is a state that is stepped once
/// a frame with the game's time; whatever ends it goes through <see cref="Release"/>.
/// </summary>
internal class TakeShow {
    /// <summary>The longest it may hold her, in seconds of the running game.</summary>
    private const float LimitSeconds = 8f;

    private const float LandSeconds = 2f, FallBlackSeconds = 0.25f, HoldSeconds = 0.3f, LightenSeconds = 0.6f;

    /// <summary>How long she cannot be hurt after it, with the game's blinking.</summary>
    private const float AfterSeconds = 1.5f;

    private enum Step { Pending, Landing, Threads, Falling, Black, Rising }

    /// <summary>
    /// Whether the infested bar and the aura of the own player are still to be hidden: from the hit until the screen is
    /// black.
    /// </summary>
    public static bool Hides { get; private set; }

    /// <summary>The same for the aura of another player: until the threads have reached them.</summary>
    public static bool HidesFor(ushort player) =>
        Arriving.TryGetValue(player, out var effect) && effect != null && !effect.Arrived;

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
    private IEnumerator? _fall;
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
    public void Start(string character, Vector3 figure, float answerSeconds) {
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
    }

    /// <summary>The threads and nothing else: for a cocoon that was taken before.</summary>
    /// <param name="player">Who gets them, null for the own player.</param>
    /// <param name="figure">Where the cocoon lay.</param>
    /// <param name="target">Who they go to.</param>
    /// <param name="full">With the glow, at the pace of the full form.</param>
    public void Show(ushort? player, Vector3 figure, Transform target, bool full) {
        var effect = TakeEffect.Create(figure, target, full, _arrived);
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
            case Step.Landing:
                if (hero.cState.onGround) {
                    Stand(hero);
                    Next(Step.Threads);
                } else if (_stepTime > LandSeconds) {
                    Release("no_landing");
                }

                break;
            case Step.Threads:
                if (_effect != null && !_effect.Arrived) return;

                // Somebody was faster, or no answer yet: nothing of the fall before it is certain
                if (!_confirmed) {
                    if (Time.unscaledTime > _answerBy) Release("no_answer");
                    return;
                }

                Fall(hero);
                break;
            case Step.Falling:
                if (_fall != null && _fall.MoveNext()) return;

                _dark = true;
                Watching.Fade(Color.black, FallBlackSeconds);
                Next(Step.Black);
                break;
            case Step.Black:
                if (_stepTime < FallBlackSeconds) return;

                Hides = false;
                if (_stepTime < FallBlackSeconds + HoldSeconds) return;

                _rising = BossDeathManager.StartRise(hero);
                _dark = false;
                Watching.Fade(new Color(0f, 0f, 0f, 0f), LightenSeconds);
                Next(Step.Rising);
                break;
            case Step.Rising:
                if (_stepTime >= _rising) Release("done");
                break;
        }
    }

    /// <summary>
    /// Take her over as the game's scenes do. In the air she falls down first; where there is no safe ground below, she
    /// is left alone and only sees the threads.
    /// </summary>
    private void Lock(HeroController hero) {
        var ground = hero.cState.onGround;
        if (hero.cState.swimming ||
            !ground && BossDeathManager.SafeStandBelow(hero, hero.transform.position, 40f) == null) {
            Show(null, _figure, hero.transform, false);
            Release("no_ground");
            return;
        }

        _relinquished = true;
        HeroInvincibilitySource.Add(_unhurt);
        hero.RelinquishControl();
        hero.StopAnimationControl();
        hero.CancelAttack();
        EventRegister.SendEvent(EventRegisterEvents.FsmCancel);
        hero.AffectedByGravity(true);
        var body = hero.GetComponent<Rigidbody2D>();
        body.linearVelocity = Vector2.zero;
        if (_figure.x > hero.transform.position.x) hero.FaceRight();
        else hero.FaceLeft();

        _effect = TakeEffect.Create(_figure, hero.transform, true, _arrived);
        if (ground) {
            Stand(hero);
            Next(Step.Threads);
        } else {
            hero.GetComponent<HeroAnimationController>().PlayClipForced("Fall");
            Next(Step.Landing);
        }
    }

    private static void Stand(HeroController hero) {
        hero.GetComponent<Rigidbody2D>().linearVelocity = Vector2.zero;
        hero.GetComponent<HeroAnimationController>().PlayClipForced("Idle");
    }

    private void Fall(HeroController hero) {
        var controller = hero.GetComponent<HeroAnimationController>();
        // The others see it through the effect that goes with a fall of a downed player
        if (_netClient.IsConnected) {
            _netClient.UpdateManager.UpdatePlayerAnimation(
                Animation.AnimationClip.DownedFall, 0, [(byte) DownShow.Taken]
            );
        }

        _fall = DownShow.Fall(
            hero.GetComponent<tk2dSpriteAnimator>(), DownShow.Taken, controller.GetClip, () => _step == Step.Falling
        );
        Next(Step.Falling);
    }

    /// <summary>
    /// Give everything back. Safe to call at any time, as often as wanted; each part is on its own.
    /// </summary>
    public void Release(string why) {
        if (_step == null) return;

        var step = _step;
        _step = null;
        _fall = null;
        Hides = false;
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
        // Who is down, dead or watching is held by what did that
        if (hero == null || IsOthers(hero)) return;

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

/// <summary>
/// The figure in the broken shell, its glow and the threads to who takes it, as every game shows it for itself. It goes
/// with the room, and with its end.
/// </summary>
internal class TakeEffect : MonoBehaviour {
    private const int Strands = 12, Points = 16;
    private const float Tail = 0.4f, Winding = 0.45f;

    private static Material? _lineMaterial;
    private static Sprite? _light;

    private Transform _target = null!;
    private Action<Transform>? _arrive;
    private GameObject? _figure;
    private SpriteRenderer? _body, _white, _halo;
    private LineRenderer[] _lines = [];
    private Vector3[] _from = [];
    private float[] _delay = [], _lift = [], _angle = [];
    private float _time, _glowStart, _glowSeconds, _travelSeconds;
    private bool _arrivedSaid;

    /// <summary>Whether the threads have reached her.</summary>
    public bool Arrived => _arrivedSaid;

    public static TakeEffect? Create(Vector3 cocoon, Transform target, bool full, Action<Transform> arrive) {
        try {
            var anchor = new GameObject("SSMP Take");
            anchor.transform.position = cocoon;
            var effect = anchor.AddComponent<TakeEffect>();
            effect.Make(cocoon, target, full, arrive);
            return effect;
        } catch (Exception e) {
            Logger.Warn($"Could not show the taking of a cocoon: {e.Message}");
            return null;
        }
    }

    private void Make(Vector3 cocoon, Transform target, bool full, Action<Transform> arrive) {
        _target = target;
        _arrive = arrive;
        _glowStart = full ? 0.25f : 0f;
        _glowSeconds = full ? 0.5f : 0f;
        _travelSeconds = full ? 0.8f : 0.4f;

        var centre = cocoon;
        var size = new Vector2(0.8f, 1.2f);
        _figure = CocoonVisual.Figure(cocoon);
        if (_figure != null) {
            _figure.transform.SetParent(transform, true);
            _body = _figure.GetComponent<SpriteRenderer>();
            if (_body.sprite != null) {
                centre = _body.bounds.center;
                size = _body.bounds.size;
            }

            if (full) _white = Overlay(_body);
        }

        if (full) {
            _halo = Halo(centre);
            Sound(HeroController.SilentInstance?.audioCtrl?.nailArtCharge?.clip);
        }

        TestEventLog.Log(
            "take_effect", ("full", full), ("figure", _body != null && _body.sprite != null ? _body.sprite.name : null),
            ("x", cocoon.x), ("y", cocoon.y)
        );

        var look = target.GetComponent<MeshRenderer>();
        _lineMaterial ??= new Material(Shader.Find("Sprites/Default"));
        _lines = new LineRenderer[Strands];
        _from = new Vector3[Strands];
        _delay = new float[Strands];
        _lift = new float[Strands];
        _angle = new float[Strands];
        for (var i = 0; i < Strands; i++) {
            var line = new GameObject("Thread").AddComponent<LineRenderer>();
            line.transform.SetParent(transform, false);
            line.sharedMaterial = _lineMaterial;
            line.useWorldSpace = true;
            line.positionCount = Points;
            line.widthCurve = AnimationCurve.Linear(0f, 0.07f, 1f, 0.01f);
            line.startColor = Color.white;
            line.endColor = new Color(0.7f, 0.75f, 0.85f, 0.2f);
            if (look != null) {
                line.sortingLayerID = look.sortingLayerID;
                line.sortingOrder = look.sortingOrder + 1;
            }

            line.enabled = false;
            _lines[i] = line;
            _from[i] = centre + new Vector3(
                UnityEngine.Random.Range(-0.4f, 0.4f) * size.x, UnityEngine.Random.Range(-0.4f, 0.4f) * size.y, 0f
            );
            _delay[i] = UnityEngine.Random.Range(0f, 0.25f);
            _lift[i] = UnityEngine.Random.Range(-0.8f, 2.2f);
            _angle[i] = i * Mathf.PI * 2f / Strands;
        }
    }

    private void Update() {
        if (_target == null) {
            Destroy(gameObject);
            return;
        }

        _time += Time.deltaTime;
        var glow = _glowSeconds <= 0f ? 1f : Mathf.Clamp01((_time - _glowStart) / _glowSeconds);
        var travelStart = _glowStart + _glowSeconds;
        var travel = (_time - travelStart) / _travelSeconds;

        // The figure brightens, then is used up by the threads
        var left = 1f - Mathf.Clamp01(travel * 1.8f);
        if (_white != null) _white.color = new Color(1f, 1f, 1f, glow * left);
        if (_body != null) {
            var colour = _body.color;
            colour.a = left;
            _body.color = colour;
        }

        if (_halo != null) {
            _halo.color = new Color(0.85f, 0.92f, 1f, 0.55f * glow * left);
            _halo.transform.localScale = Vector3.one * (2f + 1.5f * glow);
        }

        if (travel > 0f) Draw(travel);
        if (!_arrivedSaid && travel >= 1f) {
            _arrivedSaid = true;
            Arrive();
        }

        // Long enough for the Bind silk and the sound of the arrival
        if (_time > travelStart + _travelSeconds + 1.5f) Destroy(gameObject);
    }

    /// <summary>Each thread flies in an arc to her and then winds into her.</summary>
    private void Draw(float travel) {
        var collider = _target.GetComponent<Collider2D>();
        var to = collider != null && collider.enabled ? (Vector3) (Vector2) collider.bounds.center : _target.position;
        to.z = _target.position.z - 0.001f;
        for (var i = 0; i < Strands; i++) {
            var head = (travel - _delay[i]) / (1f - 0.25f) * (1f + Winding);
            var line = _lines[i];
            line.enabled = head > 0f && head - Tail < 1f + Winding;
            if (!line.enabled) continue;

            for (var p = 0; p < Points; p++) {
                var u = Mathf.Clamp(head - Tail * p / (Points - 1), 0f, 1f + Winding);
                line.SetPosition(p, At(i, u, to));
            }
        }
    }

    private Vector3 At(int i, float u, Vector3 to) {
        var around = new Vector3(Mathf.Cos(_angle[i]), Mathf.Sin(_angle[i]) * 0.8f, 0f) * 0.75f;
        if (u <= 1f) {
            var end = to + around;
            var middle = Vector3.Lerp(_from[i], end, 0.5f) + Vector3.up * _lift[i];
            var a = Vector3.Lerp(_from[i], middle, u);
            var b = Vector3.Lerp(middle, end, u);
            return Vector3.Lerp(a, b, u);
        }

        var part = (u - 1f) / Winding;
        var turn = _angle[i] + part * Mathf.PI * 1.5f;
        return to + new Vector3(Mathf.Cos(turn), Mathf.Sin(turn) * 0.8f, 0f) * (0.75f * (1f - part));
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

    /// <summary>The same picture once more, all white.</summary>
    private static SpriteRenderer? Overlay(SpriteRenderer body) {
        var shader = Shader.Find("GUI/Text Shader");
        if (shader == null || body.sprite == null) return null;

        var made = new GameObject("Glow").AddComponent<SpriteRenderer>();
        made.transform.SetParent(body.transform, false);
        made.sprite = body.sprite;
        made.flipX = body.flipX;
        made.material = new Material(shader);
        made.sortingLayerID = body.sortingLayerID;
        made.sortingOrder = body.sortingOrder + 1;
        made.color = new Color(1f, 1f, 1f, 0f);
        return made;
    }

    /// <summary>A soft round light, made here.</summary>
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
        made.color = new Color(1f, 1f, 1f, 0f);
        if (_body != null) {
            made.sortingLayerID = _body.sortingLayerID;
            made.sortingOrder = _body.sortingOrder - 1;
        }

        return made;
    }

    private void OnDestroy() {
        if (_white != null) Destroy(_white.sharedMaterial);
    }
}
