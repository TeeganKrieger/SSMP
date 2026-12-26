// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using MonoMod.RuntimeDetour;
using SSMP.Util;
using UnityEngine;
using UnityEngine.Audio;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.BossDeath;

/// <summary>
/// What a spectator hears. The game's death sequence turns the music and the actor sounds off and drops the music cue,
/// and only the respawn brings them back. It also takes the hero out of the sound regions of the room. A spectator gets the room's sound back while watching, and the death's own
/// sound again right before the respawn, so that the respawn finds what it expects.
/// </summary>
internal class WatchSound {

    /// <summary>The mixers that the death sequence changes, and what it sets them to.</summary>
    private static readonly Dictionary<string, string> DeathSnapshots = new() {
        { "Music", "Silent" }, { "Actors", "Off" }, { "Atmos", "at None" }
    };

    /// <summary>The death's cue without any music.</summary>
    private const string NoCue = "None";

    private const float FadeSeconds = 1f;

    /// <summary>The mixer of the room's echo, which follows the sound region that the hero is in.</summary>
    private const string RegionMixer = "EnviroEffects";

    /// <summary>How long after its start a cue's sources play: the game schedules them this far ahead.</summary>
    private const float CueLead = 0.1f;

    /// <summary>The latest snapshot of the room per mixer, and what the death set over it.</summary>
    private readonly Dictionary<string, AudioMixerSnapshot> _room = new();

    private readonly Dictionary<string, AudioMixerSnapshot> _death = new();

    private MusicCue? _roomCue;
    private MusicCue? _deathCue;
    private bool _watching;

    /// <summary>The cue at the death, where its channels were and when.</summary>
    private MusicCue? _playedCue;

    private readonly List<(int Channel, AudioClip Clip, float Time)> _played = new();
    private double _playedAt;

    private Hook? _snapshotHook;
    private Hook? _cueHook;

    public void RegisterHooks() {
        try {
            _snapshotHook = new Hook(
                typeof(AudioMixerSnapshot).GetMethod(nameof(AudioMixerSnapshot.TransitionTo), [typeof(float)]),
                OnTransitionTo
            );
            _cueHook = new Hook(
                typeof(AudioManager).GetMethod(
                    nameof(AudioManager.ApplyMusicCue), BindingFlags.Instance | BindingFlags.Public
                ),
                OnApplyMusicCue
            );
        } catch (Exception e) {
            Logger.Warn($"Could not follow the sound for spectating:\n{e}");
        }
    }

    public void DeregisterHooks() {
        _snapshotHook?.Dispose();
        _snapshotHook = null;
        _cueHook?.Dispose();
        _cueHook = null;
        // A held respawn still calls Leave, which needs what the death set
    }

    /// <summary>The hero just died: the death sequence has not touched the sound yet.</summary>
    public void OnDie() {
        _watching = false;
        _death.Clear();
        _deathCue = null;
        var audio = global::GameManager.SilentInstance?.AudioManager;
        if (audio != null && audio.CurrentMusicCue != null) _roomCue = audio.CurrentMusicCue;

        _played.Clear();
        _playedCue = audio != null ? audio.CurrentMusicCue : null;
        _playedAt = AudioSettings.dspTime;
        var sources = audio != null ? audio.MusicSources : null;
        for (var i = 0; sources != null && i < sources.Length; i++) {
            var source = sources[i];
            if (source != null && source.clip != null && source.isPlaying) _played.Add((i, source.clip, source.time));
        }
    }

    /// <summary>
    /// The camera goes to a living player: play what the room plays. Changes from here on arrive by themselves.
    /// </summary>
    public void Enter() {
        _watching = true;
        try {
            foreach (var pair in _death) {
                if (!_room.TryGetValue(pair.Key, out var snapshot) || snapshot == null || IsDeathValue(snapshot)) {
                    // Nothing known from before the death: the usual one, if the mixer has it
                    var usual = pair.Key == "Actors" ? "On" : pair.Key == "Music" ? "Normal" : null;
                    snapshot = usual == null ? null : pair.Value.audioMixer.FindSnapshot(usual);
                    // A silent room stays silent
                    if (pair.Key == "Music" && _room.ContainsKey(pair.Key)) continue;
                }

                if (snapshot != null) snapshot.TransitionTo(FadeSeconds);
            }

            var audio = global::GameManager.SilentInstance?.AudioManager;
            if (_deathCue != null && _roomCue != null && audio != null) {
                audio.ApplyMusicCue(_roomCue, 0f, FadeSeconds, false);
                // The cue starts from the beginning; the fighters have heard it on since the death
                if (_roomCue == _playedCue && _played.Count > 0) {
                    MonoBehaviourUtil.Instance.StartCoroutine(Resume(audio, _roomCue));
                }
            }

            Log("started", _roomCue);
        } catch (Exception e) {
            Logger.Warn($"Could not bring the sound back for spectating: {e.Message}");
        }
    }

    /// <summary>
    /// Once the game has started the cue again, put its channels where they would be by now, all in one frame so that
    /// they stay in step.
    /// </summary>
    private IEnumerator Resume(AudioManager audio, MusicCue cue) {
        var sources = audio.MusicSources;
        var played = _played.ToList();
        var playedAt = _playedAt;
        var until = Time.unscaledTime + 2f;
        // Not in the first frame: the sources still have what played before, stopped
        yield return null;

        while (played.Any(p => sources[p.Channel].clip != p.Clip || !sources[p.Channel].isPlaying)) {
            if (!_watching || _roomCue != cue || Time.unscaledTime > until) yield break;

            yield return null;
        }

        if (!_watching || _roomCue != cue) yield break;

        var passed = (float) (AudioSettings.dspTime - playedAt) + CueLead;
        foreach (var (channel, clip, time) in played) {
            sources[channel].time = Mathf.Repeat(time + passed, clip.length);
        }

        TestEventLog.Log(
            "watch_sound", ("action", "resumed"), ("cue", cue.name),
            ("position", sources[played[0].Channel].time), ("passed", passed)
        );
    }

    /// <summary>Right before the spectator respawns: leave the sound as the death left it.</summary>
    public void Leave() {
        _watching = false;
        try {
            foreach (var snapshot in _death.Values.ToList()) {
                if (snapshot != null) snapshot.TransitionTo(FadeSeconds);
            }

            var audio = global::GameManager.SilentInstance?.AudioManager;
            if (_deathCue != null && audio != null) audio.ApplyMusicCue(_deathCue, 0f, 0f, false);
            Log("ended", _deathCue);
        } catch (Exception e) {
            Logger.Warn($"Could not end the spectating sound: {e.Message}");
        }
    }

    /// <summary>The watching ended without a respawn: the sound belongs to whatever comes now.</summary>
    public void Drop() => _watching = false;

    private void Log(string action, MusicCue? cue) {
        TestEventLog.Log(
            "watch_sound",
            ("action", action), ("cue", cue == null ? null : cue.name),
            ("mixers", string.Join(",", _death.Keys.OrderBy(key => key)))
        );
    }

    private static bool IsDeathValue(AudioMixerSnapshot snapshot) =>
        snapshot.audioMixer != null && DeathSnapshots.TryGetValue(snapshot.audioMixer.name, out var name) &&
        snapshot.name == name;

    /// <summary>Whether a change now is one of the death sequence rather than of the room.</summary>
    private bool IsDying => !_watching && HeroController.SilentInstance is { cState.dead: true };

    private void OnTransitionTo(Action<AudioMixerSnapshot, float> orig, AudioMixerSnapshot self, float time) {
        orig(self, time);
        if (self == null || self.audioMixer == null) return;

        // The death turns the hero's collider off, and with it the hero leaves the region: not a change of the room
        if (IsDying && (IsDeathValue(self) || self.audioMixer.name == RegionMixer)) {
            _death[self.audioMixer.name] = self;
        } else {
            _room[self.audioMixer.name] = self;
        }
    }

    private void OnApplyMusicCue(
        Action<AudioManager, MusicCue, float, float, bool> orig,
        AudioManager self,
        MusicCue cue,
        float delayTime,
        float transitionTime,
        bool applySnapshot
    ) {
        orig(self, cue, delayTime, transitionTime, applySnapshot);
        if (cue == null) return;

        if (IsDying && cue.name == NoCue) {
            _deathCue = cue;
        } else {
            _roomCue = cue;
        }
    }
}
