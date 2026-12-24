using System;
using System.Linq;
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
    private const string SwimName = "SSMP Swim Sound";

    private static int _terrainMask;

    private tk2dSpriteAnimator _animator = null!;
    private BoxCollider2D _collider = null!;

    /// <summary>
    /// One source for all footsteps, they come several times a second.
    /// </summary>
    private AudioSource? _steps;

    private tk2dSpriteAnimationClip? _clip;
    private float _stepInterval;
    private float _nextStep;
    private float _jumpCheckTime;
    private float _jumpCheckHeight;
    private bool _grounded;

    private Collider2D? _platform;
    private float _platformY;
    private float _platformUntil;

    /// <summary>Other players' footsteps, rustle and voice are quieter than one's own.</summary>
    private const float QuietVolume = 0.6f;

    private static readonly RateLimitedEventLog SoundLog = new("remote_move_sound", 50);

    private void Awake() {
        _animator = GetComponent<tk2dSpriteAnimator>();
        _collider = GetComponent<BoxCollider2D>();
        _terrainMask = 1 << (int) GlobalEnums.PhysLayers.TERRAIN;
    }

    private void OnDisable() {
        // The object is reused for the next player
        StopSound(WallSlideName);
        StopSound(SwimName);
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

        var hero = HeroController.SilentInstance;
        if (hero == null) {
            return;
        }

        if (_stepInterval > 0f && Time.time >= _nextStep) {
            _nextStep = Time.time + _stepInterval;
            var table = hero.audioCtrl.footstepsTable;
            var volume = RemoteSound.Falloff(transform.position) * QuietVolume;
            if (table && volume > 0f) {
                if (!_steps) {
                    var obj = new GameObject("SSMP Steps");
                    obj.transform.SetParent(transform, false);
                    _steps = RemoteSound.AddSource(obj);
                }

                _steps!.PlayOneShot(table.SelectClip(true), volume);
            }
        }

        // Leaving the ground is a jump only if the player goes up, otherwise they walked off a ledge
        if (_jumpCheckTime > 0f && Time.time >= _jumpCheckTime) {
            _jumpCheckTime = 0f;
            if (transform.parent.position.y > _jumpCheckHeight + 0.3f) {
                var jump = hero.audioCtrl.jump;
                RemoteSound.Play(gameObject, jump ? jump.clip : null);
                Voice(hero.gruntAudioTable, "grunt");
            }
        }

        StandOnPlatform();
    }

    private void OnClipChanged(string? previous, string name) {
        var wasGrounded = _grounded;
        var oldInterval = _stepInterval;
        _stepInterval = name switch {
            // The clips that lead into running count: a short run is over before "Run" begins
            "Run" or "RunQ" or "Run Q" or "Idle To Run" or "Idle To Run Short" or "Idle To Run Weak" or "Land To Run" or
                "Dash To Run" or "Sprint To Run" or "Sprint Skid To Run" or "Slash To Run" or "Mantle Land To Run" =>
                0.3f,
            "Walk" or "Walk Q" or "Run To Walk" or "Land To Walk" => 0.42f,
            "Sprint" or "Sprint Lv2" or "Sprint Lv3" => 0.22f,
            // A runner turning around goes on stepping
            "Turn" => oldInterval,
            _ => 0f
        };
        // From one moving clip to the next the rhythm goes on
        if (oldInterval <= 0f) {
            _nextStep = Time.time + _stepInterval * 0.5f;
        }

        _grounded = IsGrounded(name) || _stepInterval > 0f;
        _jumpCheckTime = 0f;

        var wallSlide = gameObject.FindGameObjectInChildren(WallSlideName);
        if (wallSlide && name != "Wall Slide") {
            StopSound(WallSlideName);
        }


        UpdateSwim(previous, name);

        // Nothing is known about what happened before the first clip of a player who just appeared
        var hero = HeroController.SilentInstance;
        if (previous == null || hero == null || RemoteSound.Falloff(transform.position) <= 0f) {
            return;
        }

        var audio = hero.audioCtrl;
        // As in the own game: a rustle when setting off, not between the clips of one run
        if (oldInterval <= 0f && _stepInterval > 0f && !name.StartsWith("Sprint", StringComparison.Ordinal)) {
            var rustle = audio.runStartClips;
            if (rustle) {
                Quiet(rustle.SelectClip(true), "run_start");
            }
        }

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
                Voice(hero.gruntAudioTable, "grunt");
                break;
            case "Slash" or "SlashAlt" or "UpSlash":
                Voice(hero.attackAudioTable, "attack_voice");
                break;
            case "Skid End 1":
                Slide(hero, "Skid SFX?", 1f);
                break;
            case "Sprint Turn":
                Slide(hero, "Turn Anim", UnityEngine.Random.Range(1.25f, 1.4f));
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
    /// A voice sound with the chance the game gives it. A forced pick leaves the own hero's voice alone and still
    /// follows the setting for voices.
    /// </summary>
    private void Voice(RandomAudioClipTable table, string kind) {
        if (table && UnityEngine.Random.value <= table.totalProbability) {
            Quiet(table.SelectClip(true), kind);
        }
    }

    private void Quiet(AudioClip? clip, string kind) {
        if (RemoteSound.Play(gameObject, clip, volume: QuietVolume)) {
            SoundLog.Log(("sound", kind), ("clip", clip!.name), ("player", transform.parent.name));
        }
    }

    /// <summary>
    /// The slide after a sprint. Its clip only exists in the sprint FSM of the hero.
    /// </summary>
    private void Slide(HeroController hero, string state, float pitch) {
        var action = hero.sprintFSM.GetStateOrNull(state)?.Actions.OfType<PlayAudioEvent>().FirstOrDefault();
        if (action?.audioClip.Value is not AudioClip clip) {
            return;
        }

        var sound = RemoteSound.Play(gameObject, clip);
        if (sound) {
            sound!.GetComponent<AudioSource>().pitch = pitch;
            SoundLog.Log(("sound", "slide"), ("clip", clip.name), ("player", transform.parent.name));
        }
    }

    /// <summary>
    /// End what only the next clip would end, for a player whose clips stop (death).
    /// </summary>
    public void StopLoops() {
        StopSound(WallSlideName);
        StopSound(SwimName);
        _stepInterval = 0f;
    }

    private void StopSound(string soundName) {
        var sound = gameObject.FindGameObjectInChildren(soundName);
        if (sound) {
            sound!.name = "Removed";
            Destroy(sound);
        }
    }

    /// <summary>
    /// The splashes and the loops of swimming, which last as long as their clips.
    /// </summary>
    private void UpdateSwim(string? previous, string name) {
        var fast = name is "Swim Dash" or "Swim Dash Turn";
        var swimming = fast || name.EndsWith("ToSwim", StringComparison.Ordinal);

        StopSound(SwimName);

        var hero = HeroController.SilentInstance;
        if (hero == null || RemoteSound.Falloff(transform.position) <= 0f) {
            return;
        }

        var water = hero.WaterCtrl;
        if (swimming && water) {
            var source = fast ? water.fastSwimAudio : water.normalSwimAudio;
            if (source) {
                RemoteSound.Play(gameObject, source.clip, SwimName, loop: true, maxSeconds: 60f);
            }

            if (fast && previous != "Swim Dash Turn") {
                RemoteSound.Play(gameObject, water.fastSwimStart);
            }
        }

        if (previous != null && name is "Surface In" or "Spa Surface In") {
            Splash();
        }
    }

    /// <summary>
    /// The splash of going into water, from the water region of the room that the player is at.
    /// </summary>
    private void Splash() {
        SurfaceWaterRegion? nearest = null;
        var best = float.MaxValue;
        foreach (var region in FindObjectsByType<SurfaceWaterRegion>(FindObjectsSortMode.None)) {
            var distance = Vector2.Distance(region.transform.position, transform.position);
            if (distance < best) {
                best = distance;
                nearest = region;
            }
        }

        if (!nearest) {
            return;
        }

        RemoteSound.Play(gameObject, nearest!.splashSound.Clip);
        Dust(nearest.splashInPrefab);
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
