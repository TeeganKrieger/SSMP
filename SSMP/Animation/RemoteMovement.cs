using System;
using System.Linq;
using HutongGames.PlayMaker.Actions;
using MonoMod.RuntimeDetour;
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

    /// <summary>
    /// The one rule for the movement sounds of others: the volume the game plays the sound at for the own hero, times
    /// this, times the distance.
    /// </summary>
    private const float QuietVolume = 0.6f;

    /// <summary>The range in which the game varies the pitch of jumps and wall jumps.</summary>
    private const float JumpPitchMin = 0.9f;

    private const float JumpPitchMax = 1.1f;

    /// <summary>
    /// Sounds that the own game plays in an FSM of the hero without a clip that would tell of them: the state they are
    /// in. Sent from there, see <see cref="Register"/>.
    /// </summary>
    private static readonly string[] FsmSoundStates = ["Skid SFX?", "Turn Anim", "Run To WallBonk", "Bonk Sfx"];

    private const string WoundFsmName = "Roar and Wound States";

    private static Hook? _fsmSoundHook;

    /// <summary>Tell the others when an FSM of the own hero plays one of <see cref="FsmSoundStates"/>.</summary>
    /// <param name="send">Sends the name of the state.</param>
    public static void Register(Action<string> send) {
        // The method belongs to the base of all these actions, so others come by here as well
        var method = typeof(PlayAudioEventBase).GetMethod(nameof(PlayAudioEventBase.OnEnter));
        _fsmSoundHook = new Hook(method!, (Action<Action<PlayAudioEventBase>, PlayAudioEventBase>) ((orig, self) => {
            orig(self);
            if (self is not PlayAudioEvent) return;

            var hero = HeroController.SilentInstance;
            var state = self.State?.Name;
            if (!hero || state == null || !FsmSoundStates.Contains(state) || self.Fsm.GameObject != hero!.gameObject) {
                return;
            }

            send(state);
            SoundLog.Log(("sound", "sent"), ("state", state));
        }));
    }

    public static void Deregister() {
        _fsmSoundHook?.Dispose();
        _fsmSoundHook = null;
    }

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
            var volume = RemoteSound.Falloff(transform.position) * QuietVolume * Volume(hero.audioCtrl.footSteps);
            if (table && volume > 0f) {
                if (!_steps) {
                    var obj = new GameObject("SSMP Steps");
                    obj.transform.SetParent(transform, false);
                    _steps = RemoteSound.AddSource(obj);
                }

                _steps!.pitch = UnityEngine.Random.Range(table.pitchMin, table.pitchMax);
                _steps.PlayOneShot(
                    table.SelectClip(true), volume * UnityEngine.Random.Range(table.volumeMin, table.volumeMax));
            }
        }

        // Leaving the ground is a jump only if the player goes up, otherwise they walked off a ledge
        if (_jumpCheckTime > 0f && Time.time >= _jumpCheckTime) {
            _jumpCheckTime = 0f;
            if (transform.parent.position.y > _jumpCheckHeight + 0.3f) {
                Source(hero.audioCtrl.jump, JumpPitchMin, JumpPitchMax);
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
            Table(audio.runStartClips, "run_start");
        }

        switch (name) {
            case "Airborne" when wasGrounded:
                _jumpCheckTime = Time.time + 0.1f;
                _jumpCheckHeight = transform.parent.position.y;
                break;
            case "Land":
                Source(audio.softLanding);
                Dust(hero.softLandingEffectPrefab);
                break;
            case "HardLand" or "HardLand Greymoor" or "Super Hard Land":
                Source(audio.hardLanding);
                Dust(hero.hardLandingEffectPrefab);
                break;
            case "Dash" or "Air Dash" or "Dash Down":
                Source(audio.dash);
                Voice(hero.gruntAudioTable, "grunt");
                break;
            case "Slash" or "SlashAlt" or "UpSlash":
                Voice(hero.attackAudioTable, "attack_voice");
                break;
            case "Double Jump":
                // The game plays it once on the hero's own source
                RemoteSound.Play(
                    gameObject, hero.doubleJumpClip, volume: Volume(hero.audioSource) * QuietVolume);
                break;
            case "Walljump":
                Source(audio.walljump, JumpPitchMin, JumpPitchMax);
                break;
            case "Wall Slide" when !wallSlide:
                RemoteSound.Play(
                    gameObject, audio.wallslide.clip, WallSlideName, Volume(audio.wallslide) * QuietVolume,
                    loop: true, maxSeconds: 30f);
                break;
        }
    }

    /// <summary>
    /// A voice sound with the chance the game gives it. A forced pick leaves the own hero's voice alone and still
    /// follows the setting for voices.
    /// </summary>
    private void Voice(RandomAudioClipTable table, string kind) {
        if (table && UnityEngine.Random.value <= table.totalProbability) {
            Table(table, kind);
        }
    }

    /// <summary>A clip of a table, at the volume and pitch of that table.</summary>
    private void Table(RandomAudioClipTable table, string kind) {
        if (!table) return;

        var clip = table.SelectClip(true);
        var volume = UnityEngine.Random.Range(table.volumeMin, table.volumeMax) * QuietVolume;
        var pitch = UnityEngine.Random.Range(table.pitchMin, table.pitchMax);
        if (RemoteSound.Play(gameObject, clip, volume: volume, pitch: pitch)) {
            SoundLog.Log(("sound", kind), ("clip", clip!.name), ("player", transform.parent.name));
        }
    }

    /// <summary>
    /// The volume a source of the hero is set to. The game does not change it for these while playing.
    /// </summary>
    private static float Volume(AudioSource? source) => source ? source!.volume : 1f;

    /// <summary>The clip of a source of the hero, at that source's volume and pitch.</summary>
    private void Source(AudioSource? source) {
        if (source) Source(source, source!.pitch, source.pitch);
    }

    private void Source(AudioSource? source, float pitchMin, float pitchMax) {
        if (!source) return;

        RemoteSound.Play(
            gameObject, source!.clip, volume: source.volume * QuietVolume,
            pitch: UnityEngine.Random.Range(pitchMin, pitchMax));
    }

    /// <summary>
    /// A sound that the other player's game played in an FSM of the hero: the same actions of the own FSM say which.
    /// </summary>
    public void PlayFsmSound(string stateName) {
        var hero = HeroController.SilentInstance;
        if (hero == null || !FsmSoundStates.Contains(stateName)) return;

        var state = hero.sprintFSM.GetStateOrNull(stateName) ??
                    hero.GetComponents<PlayMakerFSM>().FirstOrDefault(fsm => fsm.FsmName == WoundFsmName)
                        ?.GetStateOrNull(stateName);
        if (state == null) return;

        foreach (var action in state.Actions) {
            if (action is PlayRandomAudioClipTable { Table.Value: RandomAudioClipTable table }) {
                Table(table, "bonk_voice");
            }

            if (action is not PlayAudioEvent audio || audio.audioClip.Value is not AudioClip clip) continue;

            var pitch = UnityEngine.Random.Range(audio.pitchMin.Value, audio.pitchMax.Value);
            if (RemoteSound.Play(gameObject, clip, volume: audio.volume.Value * QuietVolume, pitch: pitch)) {
                SoundLog.Log(("sound", "fsm"), ("clip", clip.name), ("player", transform.parent.name));
            }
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
                // The water control fades these two in and out by their volume, which starts at 1
                RemoteSound.Play(gameObject, source.clip, SwimName, QuietVolume, loop: true, maxSeconds: 60f);
            }

            if (fast && previous != "Swim Dash Turn") {
                RemoteSound.Play(gameObject, water.fastSwimStart, volume: QuietVolume);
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

        RemoteSound.Play(
            gameObject, nearest!.splashSound.Clip, volume: nearest.splashSound.Volume * QuietVolume);
        Dust(nearest.splashInPrefab);
    }

    private void Dust(GameObject prefab) {
        if (!prefab) {
            return;
        }

        var dust = RemoteCopy.Create(prefab, transform);
        dust.transform.SetParent(null, true);
        dust.transform.position = transform.position;
        // The landing effects bring their own sound
        foreach (var source in dust.GetComponentsInChildren<AudioSource>(true)) {
            source.volume *= QuietVolume * RemoteSound.Falloff(transform.position);
        }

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
