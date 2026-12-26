// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections.Generic;
using HutongGames.PlayMaker.Actions;
using SSMP.Animation.Effects;
using SSMP.Internals;
using SSMP.Util;
using TeamCherry.NestedFadeGroup;
using UnityEngine;

namespace SSMP.Animation;

/// <summary>
/// The needolin of a remote player: the thread, and the song that the player really plays, which their game reports
/// while they play. It ends with the clip of playing, a stopped or hidden player, the recycled object, and when the
/// reports stop.
/// </summary>
internal class RemoteNeedolin : MonoBehaviour {
    /// <summary>
    /// How long the song goes on without another report. The player's game repeats it more often.
    /// </summary>
    private const float Lifetime = 7f;

    /// <summary>
    /// How long to wait for the report of the song before the default one is played.
    /// </summary>
    private const float ReportWait = 0.6f;

    private const string ThreadName = "SSMP Needolin Thread";

    /// <summary>
    /// The clips found by name, and when a name that was not found is looked for again.
    /// </summary>
    private static readonly Dictionary<string, (AudioClip? Clip, float Retry)> Clips = new();

    /// <summary>
    /// The players shown in this room.
    /// </summary>
    public static readonly HashSet<RemoteNeedolin> Players = [];

    /// <summary>
    /// Whether this player's game reports the Musician Charm, which widens the range of the song.
    /// </summary>
    public bool HasMusicianCharm { get; private set; }

    /// <summary>
    /// Whether this player is playing right now, as far as their synced clip shows.
    /// </summary>
    public bool IsPerforming => _playing && _animator.Playing && _renderer.enabled &&
                                IsSongClip(_clip?.name ?? "");

    private tk2dSpriteAnimator _animator = null!;
    private MeshRenderer _renderer = null!;

    private tk2dSpriteAnimationClip? _clip;
    private bool _playing;
    private float _playingSince;

    private AudioClip? _song;
    private float _reportedUntil;

    private GameObject? _sound;
    private AudioClip? _soundClip;
    private GameObject? _thread;

    /// <summary>
    /// Whether a clip of the hero is one of holding the needolin.
    /// </summary>
    public static bool IsNeedolinClip(string name) =>
        name.Contains("Needolin") && !name.Contains("End") && !name.Contains("Idle") &&
        name != "Needolin Prompted Start";

    /// <summary>
    /// Whether the song sounds during a clip.
    /// </summary>
    public static bool IsSongClip(string name) =>
        IsNeedolinClip(name) && (name.Contains("Play") || name.Contains("Turn"));

    private void Awake() {
        _animator = GetComponent<tk2dSpriteAnimator>();
        _renderer = GetComponent<MeshRenderer>();
    }

    private void OnEnable() {
        Players.Add(this);
    }

    private void OnDisable() {
        Players.Remove(this);
        HasMusicianCharm = false;
        // The object is reused for the next player
        End();
        _clip = null;
    }

    /// <summary>
    /// The report of the player's game about the song it plays.
    /// </summary>
    /// <param name="clipName">The name of the audio clip, or empty if nothing is played.</param>
    public void Report(string clipName) {
        if (clipName.Length > 0) {
            HasMusicianCharm = clipName[0] == NeedolinSong.CharmMark;
            clipName = clipName.TrimStart(NeedolinSong.CharmMark);
        }

        _song = clipName.Length == 0 ? null : FindClip(clipName) ?? DefaultSong();
        _reportedUntil = Time.unscaledTime + Lifetime;

        if (_song) {
            TestEventLog.Log("remote_needolin_song", ("player", transform.parent?.name), ("clip", clipName));
        }
    }

    private void LateUpdate() {
        var clip = _animator.CurrentClip;
        if (!ReferenceEquals(clip, _clip)) {
            var previous = _clip?.name;
            _clip = clip;
            OnClipChanged(previous, clip?.name ?? "");
        }

        // A stopped animator (death) or a hidden player ends it for certain
        if (!_playing || !_animator.Playing || !_renderer.enabled) {
            StopSound();
            return;
        }

        var now = Time.unscaledTime;
        if (!IsSongClip(_clip?.name ?? "")) {
            return;
        }

        // Reports arrive and then stop: the player is gone or stopped without a clip saying so
        if (_song && now > _reportedUntil) {
            StopSound();
            return;
        }

        var song = _song;
        if (!song) {
            if (now - _playingSince < ReportWait || _reportedUntil > 0f && now > _reportedUntil) {
                return;
            }

            song = DefaultSong();
        }

        if (_sound && _soundClip == song) {
            return;
        }

        StopSound();
        _sound = RemoteSound.Play(gameObject, song, "SSMP Needolin Sound", loop: true, maxSeconds: 600f);
        _soundClip = song;
        if (_sound) {
            TestEventLog.Log("remote_needolin", ("player", transform.parent?.name), ("clip", song!.name));
        }
    }

    private void OnClipChanged(string? previous, string name) {
        var wasPlaying = _playing;
        _playing = IsNeedolinClip(name);
        if (!_playing) {
            End();
            return;
        }

        if (wasPlaying) {
            return;
        }

        _playingSince = Time.unscaledTime;

        var hero = HeroController.SilentInstance;
        if (hero == null) {
            return;
        }

        var effects = gameObject.FindGameObjectInChildren("Effects");
        var source = hero.transform.Find("Effects/Needolin Thread");
        if (effects != null && source) {
            _thread = RemoteCopy.Create(source!.gameObject, effects.transform);
            _thread.name = ThreadName;
            _thread.transform.localPosition = source.localPosition;
            var fade = _thread.GetComponent<NestedFadeGroupBase>();
            if (fade) {
                fade.AlphaSelf = 1f;
            }
        }

        // The sound of taking the instrument out, only when it is seen happening
        if (previous != null && name.EndsWith("Start")) {
            var run = HeroObjects.Fsm("Silk Specials")?.GetFirstAction<RunFSM>("Needolin Sub");
            var action = FindAction<PlayAudioEvent>(run, "Start Needolin");
            RemoteSound.Play(gameObject, action?.audioClip.Value as AudioClip);
        }
    }

    private void End() {
        _playing = false;
        // Forgotten here and not at the start: a report can arrive before the first frame of its clip
        _song = null;
        _reportedUntil = 0f;
        StopSound();
        if (_thread) {
            Destroy(_thread);
        }

        _thread = null;
    }

    private void StopSound() {
        if (_sound) {
            Destroy(_sound);
        }

        _sound = null;
    }

    /// <summary>
    /// The first action of a type in a state of the sub FSM that the hero plays the needolin with.
    /// </summary>
    private static T? FindAction<T>(RunFSM? run, string stateName) where T : class {
        var states = run?.fsmTemplateControl.fsmTemplate?.fsm.States;
        if (states == null) {
            return null;
        }

        foreach (var state in states) {
            if (state.Name != stateName) {
                continue;
            }

            foreach (var action in state.Actions) {
                if (action is T found) {
                    return found;
                }
            }
        }

        return null;
    }

    private static AudioClip? DefaultSong() {
        var run = HeroObjects.Fsm("Silk Specials")?.GetFirstAction<RunFSM>("Needolin Sub");
        var loop = FindAction<StartNeedolinAudioLoop>(run, "Start Needolin Proper");
        return loop?.DefaultClip.Value as AudioClip;
    }

    /// <summary>
    /// A loaded audio clip by name. The songs of rooms and characters are loaded with their room.
    /// </summary>
    private static AudioClip? FindClip(string name) {
        // Searching all loaded clips is not cheap, and reports repeat
        if (Clips.TryGetValue(name, out var cached) && (cached.Clip || Time.unscaledTime < cached.Retry)) {
            return cached.Clip;
        }

        AudioClip? found = null;
        foreach (var clip in Resources.FindObjectsOfTypeAll<AudioClip>()) {
            if (clip.name == name) {
                found = clip;
                break;
            }
        }

        Clips[name] = (found, Time.unscaledTime + 30f);
        return found;
    }
}
