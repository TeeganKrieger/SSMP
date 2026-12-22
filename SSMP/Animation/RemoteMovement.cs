using System;
using HutongGames.PlayMaker.Actions;
using SSMP.Animation.Effects;
using SSMP.Internals;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Animation;

/// <summary>
/// What a remote player does with their feet, derived from the clip that is synced anyway, so that it costs no packets:
/// footsteps, jump, landing, dash and wall sounds, landing dust, and standing on a moving lift. The lift is this
/// client's own object and moves at a slightly different time than the positions that arrive for the player.
/// </summary>
internal class RemoteMovement : MonoBehaviour {
    /// <summary>
    /// How far above or below the feet the ground of a moving platform is searched.
    /// </summary>
    private const float PlatformRange = 1.5f;

    /// <summary>
    /// How long the player keeps to a platform after it was last seen moving.
    /// </summary>
    private const float PlatformHold = 0.3f;

    private const string WallSlideName = "SSMP Wall Slide Sound";
    private const string NeedolinName = "SSMP Needolin Sound";

    private static int _terrainMask;

    private tk2dSpriteAnimator _animator = null!;
    private GameObject? _needolin;
    private BoxCollider2D _collider = null!;

    private tk2dSpriteAnimationClip? _clip;
    private float _stepInterval;
    private float _nextStep;
    private float _jumpCheckTime;
    private float _jumpCheckHeight;
    private bool _grounded;

    private Collider2D? _platform;
    private float _platformY;
    private float _platformUntil;

    private void Awake() {
        _animator = GetComponent<tk2dSpriteAnimator>();
        _collider = GetComponent<BoxCollider2D>();
        _terrainMask = 1 << (int) GlobalEnums.PhysLayers.TERRAIN;
    }

    private void OnDisable() {
        // The object is reused for the next player
        StopSound(NeedolinName);
        StopSound(WallSlideName);
        _clip = null;
        _platform = null;
        _stepInterval = 0f;
        _jumpCheckTime = 0f;
        transform.localPosition = Vector3.zero;
    }

    private void LateUpdate() {
        var clip = _animator.CurrentClip;
        if (!ReferenceEquals(clip, _clip)) {
            var previous = _clip;
            _clip = clip;
            OnClipChanged(previous?.name, clip?.name ?? "");
        }

        // A stopped animator (death) ends the song for certain
        if (_needolin && !_animator.Playing) {
            StopSound(NeedolinName);
        }

        var hero = HeroController.SilentInstance;
        if (hero == null) {
            return;
        }

        if (_stepInterval > 0f && Time.time >= _nextStep) {
            _nextStep = Time.time + _stepInterval;
            var table = hero.audioCtrl.footstepsTable;
            if (table && RemoteSound.Falloff(transform.position) > 0f) {
                RemoteSound.Play(gameObject, table.SelectClip(true), volume: 0.6f);
            }
        }

        // Leaving the ground is a jump only if the player goes up, otherwise they walked off a ledge
        if (_jumpCheckTime > 0f && Time.time >= _jumpCheckTime) {
            _jumpCheckTime = 0f;
            if (transform.parent.position.y > _jumpCheckHeight + 0.3f) {
                var jump = hero.audioCtrl.jump;
                RemoteSound.Play(gameObject, jump ? jump.clip : null);
            }
        }

        StandOnPlatform();
    }

    private void OnClipChanged(string? previous, string name) {
        var wasGrounded = _grounded;
        _grounded = IsGrounded(name);

        _stepInterval = name switch {
            "Run" => 0.3f,
            "Walk" => 0.42f,
            "Sprint" or "Sprint Lv2" or "Sprint Lv3" => 0.22f,
            _ => 0f
        };
        _nextStep = Time.time + _stepInterval * 0.5f;
        _jumpCheckTime = 0f;

        var wallSlide = gameObject.FindGameObjectInChildren(WallSlideName);
        if (wallSlide && name != "Wall Slide") {
            StopSound(WallSlideName);
        }

        UpdateNeedolin(name);

        // Nothing is known about what happened before the first clip of a player who just appeared
        var hero = HeroController.SilentInstance;
        if (previous == null || hero == null || RemoteSound.Falloff(transform.position) <= 0f) {
            return;
        }

        var audio = hero.audioCtrl;
        switch (name) {
            case "Airborne" when wasGrounded:
                _jumpCheckTime = Time.time + 0.1f;
                _jumpCheckHeight = transform.parent.position.y;
                break;
            case "Land":
                RemoteSound.Play(gameObject, audio.softLanding.clip);
                Dust(hero.softLandingEffectPrefab);
                break;
            case "HardLand" or "HardLand Greymoor" or "Super Hard Land":
                RemoteSound.Play(gameObject, audio.hardLanding.clip);
                Dust(hero.hardLandingEffectPrefab);
                break;
            case "Dash" or "Air Dash" or "Dash Down":
                RemoteSound.Play(gameObject, audio.dash.clip);
                break;
            case "Double Jump":
                RemoteSound.Play(gameObject, hero.doubleJumpClip);
                break;
            case "Walljump":
                RemoteSound.Play(gameObject, audio.walljump.clip);
                break;
            case "Wall Slide" when !wallSlide:
                RemoteSound.Play(gameObject, audio.wallslide.clip, WallSlideName, loop: true, maxSeconds: 30f);
                break;
        }
    }

    /// <summary>
    /// The needolin music plays for as long as the player's clip is one of playing it.
    /// </summary>
    private void UpdateNeedolin(string name) {
        if (!name.Contains("Needolin")) {
            StopSound(NeedolinName);
            return;
        }

        // Turning around does not interrupt the song
        if (name.Contains("Turn")) {
            return;
        }

        if (!name.Contains("Play") || name.Contains("End")) {
            StopSound(NeedolinName);
            return;
        }

        if (_needolin || HeroController.SilentInstance == null) {
            return;
        }

        var clip = GetNeedolinClip();
        _needolin = RemoteSound.Play(gameObject, clip, NeedolinName, loop: true, maxSeconds: 600f);
        if (_needolin) {
            TestEventLog.Log(
                "remote_needolin", ("player", transform.parent?.name), ("clip", clip!.name));
        }
    }

    /// <summary>
    /// The default song, from the sub FSM that the hero plays the needolin with.
    /// </summary>
    private static AudioClip? GetNeedolinClip() {
        var run = HeroObjects.Fsm("Silk Specials")?.GetFirstAction<RunFSM>("Needolin Sub");
        var states = run?.fsmTemplateControl.fsmTemplate?.fsm.States;
        if (states != null) {
            foreach (var state in states) {
                foreach (var action in state.Actions) {
                    if (action is StartNeedolinAudioLoop loop && loop.DefaultClip.Value is AudioClip clip) {
                        return clip;
                    }
                }
            }
        }

        // What the local hero played last
        var source = HeroController.instance.transform.Find("Sounds/Needolin");
        return source ? source.GetComponent<AudioSource>().clip : null;
    }

    private void StopSound(string soundName) {
        var sound = gameObject.FindGameObjectInChildren(soundName);
        if (sound) {
            sound!.name = "Removed";
            Destroy(sound);
        }
    }

    private void Dust(GameObject prefab) {
        if (!prefab) {
            return;
        }

        var dust = RemoteCopy.Create(prefab, transform);
        dust.transform.SetParent(null, true);
        dust.transform.position = transform.position;
        dust.DestroyAfterTime(2f);
    }

    private static bool IsGrounded(string name) =>
        name.StartsWith("Idle", StringComparison.Ordinal) || name.StartsWith("Sit", StringComparison.Ordinal) ||
        name.Contains("Land") || name is "Run" or "Walk" or "Sprint" or "Turn" or "Run To Idle" or "Idle To Run" or
            "Walk To Idle" or "Dash To Idle" or "Map Idle" or "Map Walk";

    /// <summary>
    /// Keep a standing player on top of a moving platform of this client. Only the sprite object is moved, the
    /// positions from the network keep driving its parent.
    /// </summary>
    private void StandOnPlatform() {
        var parent = transform.parent;
        if (!_grounded || !parent) {
            _platform = null;
            transform.localPosition = Vector3.zero;
            return;
        }

        var feetOffset = _collider.offset.y - _collider.size.y * 0.5f;
        var feet = parent.position + new Vector3(_collider.offset.x, feetOffset);
        var hit = Physics2D.Raycast(
            new Vector2(feet.x, feet.y + PlatformRange), Vector2.down, PlatformRange * 2f, _terrainMask);

        // Distance zero: the ray began inside something above the feet
        if (!hit || hit.distance <= 0f) {
            _platform = null;
            transform.localPosition = Vector3.zero;
            return;
        }

        var y = hit.collider.transform.position.y;
        if (hit.collider == _platform) {
            if (Mathf.Abs(y - _platformY) > 0.001f) {
                if (Time.time > _platformUntil) {
                    TestEventLog.Log("remote_on_platform", ("platform", hit.collider.name), ("player", parent.name));
                }

                _platformUntil = Time.time + PlatformHold;
            }
        } else {
            _platform = hit.collider;
            _platformUntil = 0f;
        }

        _platformY = y;
        transform.localPosition = Time.time <= _platformUntil
            ? new Vector3(0f, hit.point.y - feet.y, 0f)
            : Vector3.zero;
    }
}
