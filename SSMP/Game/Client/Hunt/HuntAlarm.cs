// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Hunt;

/// <summary>Two short tones: a hunter is in the room. Made here, so that it sounds like nothing of the game.</summary>
internal class HuntAlarm {
    private const int Rate = 22050;

    private AudioSource? _source;

    public void Play() {
        try {
            if (_source == null) {
                var holder = new GameObject("SSMP Hunt Alarm");
                UnityEngine.Object.DontDestroyOnLoad(holder);
                _source = holder.AddComponent<AudioSource>();
                _source.spatialBlend = 0f;
                _source.ignoreListenerPause = true;
                _source.clip = Make();
            }

            var settings = global::GameManager.SilentInstance?.gameSettings;
            var volume = settings == null ? 1f : settings.masterVolume / 10f * (settings.soundVolume / 10f);
            _source.PlayOneShot(_source.clip, Mathf.Clamp01(volume) * 0.6f);
        } catch (Exception e) {
            Logger.Warn($"Could not sound the alarm: {e.Message}");
        }
    }

    private static AudioClip Make() {
        var samples = new float[Rate / 2];
        for (var i = 0; i < samples.Length; i++) {
            var time = (float) i / Rate;
            var part = time % 0.25f;
            var pitch = time < 0.25f ? 660f : 880f;
            var shape = Mathf.Clamp01(part / 0.01f) * Mathf.Clamp01((0.18f - part) / 0.05f);
            samples[i] = Mathf.Sin(2f * Mathf.PI * pitch * time) * shape * 0.5f;
        }

        var clip = AudioClip.Create("SSMP Hunt Alarm", samples.Length, 1, Rate, false);
        clip.SetData(samples, 0);
        return clip;
    }
}
