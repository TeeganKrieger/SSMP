// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using SSMP.Game.Client.BossDeath;
using SSMP.Game.Client.Spectate;
using SSMP.Hooks;
using SSMP.Networking.Client;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Run;

/// <summary>
/// Binding the body of a player, after the game's binding of the dead for a crest: she jumps onto the body, drives the
/// needle into it and binds hanging on it, a press for each bind; after the last one the body is given back its life.
/// A hit breaks off the bind under way, the ones done are kept for a moment. Stepped once a frame; whatever ends it
/// goes through <see cref="Release"/>.
/// </summary>
internal class BindShow {
    public const int Binds = 3;

    /// <summary>
    /// How long after the server was told (at the start of the last bind) the screen of who binds goes white.
    /// </summary>
    public const float WhiteAfterSendSeconds = BindSeconds + BurstSeconds;

    /// <summary>How long it stays white at least, before it fades.</summary>
    public const float WhiteSeconds = FinalSeconds;

    /// <summary>How long done binds are kept after a break.</summary>
    private const float KeptSeconds = 10f;

    private const float RiseSeconds = 0.5f, StabSeconds = 0.06f, LandSeconds = 0.6f, BindSeconds = BindLight.LoopSeconds,
        BurstSeconds = 0.7f, FinalSeconds = 0.8f, AnswerSeconds = 5f, DownSeconds = 0.4f, WaitSeconds = 30f;

    /// <summary>The heights of the game's scene: where she hangs over the body, and how far above that she jumps.</summary>
    private const float HangHeight = 0.35f, JumpHeight = 2.25f;

    private enum Step { Jump, Stab, Land, Ready, Bind, Burst, Final, Down }

    private readonly NetClient _netClient;
    private readonly BossDeathManager _bossDeath;
    private readonly object _unhurt = new();

    private Step? _step;
    private float _time, _stepTime, _sentAt;
    private Vector3 _from, _top, _hang, _stand;
    private int _left, _health;
    private string _scene = "", _character = "";
    private bool _sent, _answered, _safe;
    private CameraShakeProfile? _rumble;
    private Func<string?> _whyNot = () => null;
    private Action _send = () => { };
    private Action<bool> _done = _ => { };

    /// <summary>Binds that were done on a body before it was broken off, and until when they count.</summary>
    private readonly Dictionary<string, (int Left, float Until)> _kept = new();

    public BindShow(NetClient netClient, BossDeathManager bossDeath) {
        _netClient = netClient;
        _bossDeath = bossDeath;
    }

    public bool Running => _step != null;

    /// <summary>She hangs on the body and the next press of Bind is waited for.</summary>
    public bool Waiting => _step == Step.Ready;

    public string Character => Running ? _character : "";

    /// <summary>Whether the server has been told that the body is bound.</summary>
    public bool Sent => _sent;

    /// <summary>The server has revived the one in the body.</summary>
    public void Confirm() => _answered = true;

    /// <param name="body">Where the character lies, as a position of the hero.</param>
    /// <param name="send">Says to the server that the body is bound.</param>
    /// <param name="whyNot">Why it may not go on, null while it may.</param>
    /// <param name="done">Called at its end, with whether the body was bound.</param>
    public void Start(string character, Vector3 body, Action send, Func<string?> whyNot, Action<bool> done) {
        var hero = HeroController.SilentInstance;
        if (hero == null || Running) return;

        _character = character;
        _send = send;
        _whyNot = whyNot;
        _done = done;
        _left = _kept.TryGetValue(character, out var kept) && Time.unscaledTime < kept.Until ? kept.Left : Binds;
        _sent = _answered = _safe = false;
        _time = 0f;
        _scene = SceneUtil.GetCurrentSceneName();
        _health = Health;
        _from = hero.transform.position;
        _hang = new Vector3(body.x, body.y + HangHeight, _from.z);
        _top = _hang + Vector3.up * JumpHeight;
        _stand = BossDeathManager.SafeStandBelow(hero, body + new Vector3(_from.x < body.x ? -1f : 1f, 0.5f, 0f), 6f) ??
                 _from;

        hero.RelinquishControl();
        hero.StopAnimationControl();
        hero.CancelAttack();
        EventRegister.SendEvent(EventRegisterEvents.FsmCancel);
        hero.AffectedByGravity(false);
        hero.GetComponent<Rigidbody2D>().linearVelocity = Vector2.zero;
        if (body.x > _from.x) hero.FaceRight();
        else hero.FaceLeft();
        Guarded(() => Shake(GlobalSettings.Camera._instance.tinyShake));
        Next(Step.Jump);
        Say(hero, BindPhase.Jump);
    }

    private static int Health => PlayerData.instance.health + PlayerData.instance.healthBlue;

    private void Next(Step step) {
        _step = step;
        _stepTime = 0f;
        TestEventLog.Log("bind_body", ("step", step.ToString()), ("binds_left", _left), ("seconds", _time));
    }

    /// <summary>Show a phase here and at the others.</summary>
    private void Say(HeroController hero, BindPhase phase) {
        if (_netClient.IsConnected) {
            _netClient.UpdateManager.UpdatePlayerAnimation(
                Animation.AnimationClip.DownedFall, 0, [(byte) phase, (byte) (Binds - _left)]
            );
        }

        BindLook.Begin(hero.gameObject, phase, true, Binds - _left);
    }

    /// <summary>Once a frame.</summary>
    /// <param name="press">Bind was pressed.</param>
    /// <param name="leave">Jump was pressed.</param>
    public void Tick(bool press, bool leave) {
        if (_step == null) return;

        try {
            var hero = HeroController.SilentInstance;
            if (WhyStop(hero) is { } why) {
                Release(why);
                return;
            }

            _time += Time.deltaTime;
            _stepTime += Time.deltaTime;
            Advance(hero!, press, leave);
        } catch (Exception e) {
            Logger.Error($"Binding a body failed:\n{e}");
            Release("error");
        }
    }

    private string? WhyStop(HeroController? hero) {
        if (hero == null) return "no_hero";
        if (EventHooks.IsReturningToMainMenu) return "menu";
        if (!_netClient.IsConnected) return "disconnected";
        if (SceneUtil.GetCurrentSceneName() != _scene || hero.cState.transitioning) return "room";
        if (hero.cState.dead || hero.cState.hazardDeath) return "death";
        if (_bossDeath.IsDown || WorldSpectator.IsSpectating) return "down";
        if (!_safe && Health < _health) return "hit";
        _health = Health;
        if (_answered) return null;
        return _bossDeath.InRealFight ? "boss_fight" : _whyNot();
    }

    private void Advance(HeroController hero, bool press, bool leave) {
        var animator = hero.GetComponent<tk2dSpriteAnimator>();
        var controller = hero.GetComponent<HeroAnimationController>();
        var at = _hang;
        var phase = BindPhase.Hang;
        var clock = _stepTime;
        switch (_step) {
            case Step.Jump:
                // Eased out, as the game's
                var up = Mathf.Sqrt(1f - Mathf.Pow(1f - Mathf.Clamp01(_stepTime / RiseSeconds), 2f));
                at = Vector3.Lerp(_from, _top, up);
                phase = BindPhase.Jump;
                if (_stepTime >= RiseSeconds) {
                    Next(Step.Stab);
                    Say(hero, BindPhase.Stab);
                }

                break;
            case Step.Stab:
                at = Vector3.Lerp(_top, _hang, _stepTime / StabSeconds);
                phase = BindPhase.Stab;
                if (_stepTime >= StabSeconds) {
                    Next(Step.Land);
                    // With the beams, not after them
                    Veil();
                    Say(hero, BindPhase.Hang);
                    Guarded(() => Shake(GlobalSettings.Camera._instance.averageShake));
                    Guarded(() => Rumble(GlobalSettings.Camera._instance.smallRumble));
                }

                break;
            case Step.Land:
                if (_stepTime >= LandSeconds) Next(Step.Ready);
                break;
            case Step.Ready:
                if (leave) {
                    Release("left");
                    return;
                }

                if (_stepTime > WaitSeconds) {
                    Release("waited");
                    return;
                }

                if (press) {
                    _left--;
                    Next(Step.Bind);
                    Veil();
                    Say(hero, BindPhase.Bind);
                    Guarded(() => Shake(GlobalSettings.Camera._instance.enemyKillShake));
                    if (_left <= 0) {
                        // The answer is to be there at the burst
                        _sent = true;
                        _sentAt = Time.unscaledTime;
                        _send();
                        Guarded(() => Rumble(GlobalSettings.Camera._instance.medRumble));
                    }
                }

                break;
            case Step.Bind:
                phase = BindPhase.Bind;
                if (_stepTime >= BindSeconds) {
                    Next(Step.Burst);
                    Say(hero, BindPhase.Burst);
                    Guarded(() => Shake(GlobalSettings.Camera._instance.averageShake));
                    if (_left <= 0) {
                        _safe = true;
                        HeroInvincibilitySource.Add(_unhurt);
                    }
                }

                break;
            case Step.Burst:
                phase = BindPhase.Burst;
                if (_stepTime < BurstSeconds) break;

                if (_left > 0) {
                    Next(Step.Ready);
                    Say(hero, BindPhase.Hang);
                } else {
                    Next(Step.Final);
                    Watching.Fade(Color.white, 0.15f);
                    Voice(hero.deathAudioTable, hero);
                    Guarded(() => Shake(GlobalSettings.Camera._instance.bigShake));
                }

                break;
            case Step.Final:
                if (_stepTime < FinalSeconds) break;

                if (!_answered) {
                    // Refused or lost: a calm end, the cocoon is kept
                    if (Time.unscaledTime - _sentAt > AnswerSeconds) Release("no_answer");
                    break;
                }

                Quiet();
                // Out of the white, not through black
                Watching.Fade(new Color(1f, 1f, 1f, 0f), 0.8f);
                Next(Step.Down);
                break;
            case Step.Down:
                var down = Mathf.Clamp01(_stepTime / DownSeconds);
                at = Vector3.Lerp(_hang, _stand, down) + Vector3.up * Mathf.Sin(down * Mathf.PI) * 0.8f;
                phase = BindPhase.Jump;
                if (_stepTime >= DownSeconds) {
                    Release("done");
                    return;
                }

                break;
        }

        hero.GetComponent<Rigidbody2D>().linearVelocity = Vector2.zero;
        hero.transform.position = at;
        // Down from the body she is herself again
        BindLook.Draw(animator, controller.GetClip, phase, clock, _step != Step.Down);
    }

    /// <summary>The grey-blue veil over the whole picture at each stroke.</summary>
    private static void Veil() {
        Watching.Fade(new Color(0.34f, 0.5f, 0.55f, 0.35f), 0f);
        MonoBehaviourUtil.Instance.StartCoroutine(Clear());
    }

    private static System.Collections.IEnumerator Clear() {
        yield return new WaitForSeconds(0.12f);
        Watching.Fade(new Color(0.34f, 0.5f, 0.55f, 0f), 0.45f);
    }

    private static void Voice(RandomAudioClipTable? table, HeroController hero) {
        if (table != null) Guarded(() => table.SpawnAndPlayOneShot(hero.transform.position, true));
    }

    private static void Shake(CameraShakeProfile profile) {
        var camera = GlobalSettings.Camera.MainCameraShakeManager;
        if (camera != null) camera.DoShake(profile, HeroController.instance, false);
    }

    private void Rumble(CameraShakeProfile profile) {
        Quiet();
        _rumble = profile;
        Shake(profile);
    }

    private void Quiet() {
        var rumble = _rumble;
        _rumble = null;
        if (rumble != null) Guarded(() => GlobalSettings.Camera.MainCameraShakeManager.CancelShake(rumble));
    }

    /// <summary>Give everything back. Safe to call at any time.</summary>
    public void Release(string why) {
        if (_step == null) return;

        var step = _step;
        _step = null;
        var bound = why == "done" || _answered;
        if (bound) _kept.Remove(_character);
        else if (_left < Binds) {
            // The last one that was not answered is to be done again
            _kept[_character] = (Mathf.Max(1, _left), Time.unscaledTime + KeptSeconds);
        }

        TestEventLog.Log("bind_body", ("step", "end"), ("reason", why), ("at", step.ToString()), ("sent", _sent));
        Quiet();
        // Done: the way out of the white is under way
        if (why != "done") {
            Guarded(() => Watching.Fade(new Color(0f, 0f, 0f, 0f), why is "menu" or "room" ? 0f : 0.2f));
        }
        // Quietly a moment longer after it is done, with nothing to see of it
        var unhurt = _unhurt;
        if (why == "done") MonoBehaviourUtil.Instance.StartCoroutine(RemoveLater(unhurt));
        else Guarded(() => HeroInvincibilitySource.Remove(unhurt));

        var hero = HeroController.SilentInstance;
        if (hero != null) {
            if (!WorldSpectator.IsSpectating && !hero.cState.transitioning) {
                Guarded(() => hero.AffectedByGravity(true));
                Guarded(hero.ResetHardLandingTimer);
            }

            if (!hero.cState.dead && !_bossDeath.IsDown && !WorldSpectator.IsSpectating) {
                // Ends the pose also for the others, who would else see her hang on
                if (_netClient.IsConnected) {
                    Guarded(() => _netClient.UpdateManager.UpdatePlayerAnimation(Animation.AnimationClip.Idle, 0, null));
                }

                Guarded(hero.StartAnimationControl);
                Guarded(hero.RegainControl);
                Guarded(hero.AcceptInput);
            }
        }

        Guarded(() => _done(bound));
    }

    private static System.Collections.IEnumerator RemoveLater(object unhurt) {
        yield return new WaitForSeconds(1.5f);
        Guarded(() => HeroInvincibilitySource.Remove(unhurt));
    }

    private static void Guarded(Action action) {
        try {
            action();
        } catch (Exception e) {
            Logger.Error($"Could not give back after binding a body:\n{e}");
        }
    }
}
