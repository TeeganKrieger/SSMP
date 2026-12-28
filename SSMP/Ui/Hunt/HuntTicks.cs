// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using SSMP.Game.Client.Run;
using SSMP.Util;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.AsyncOperations;
using UnityEngine.ResourceManagement.ResourceLocations;
using UnityEngine.ResourceManagement.ResourceProviders;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Ui.Hunt;

/// <summary>
/// The sounds of the countdowns of Manhunt: the bells of the Sprintmaster's race, taken from the game's bundle of
/// them, which can be loaded anywhere. Until they are there, or if they cannot be, the click of the menus.
/// </summary>
internal static class HuntTicks {
    private const string Bundle = "sfxstatic_assets_areaaqueduct";
    private const string Count = "sprintmaster_companion_countdown_bell";
    private const string Final = "sprintmaster_companion_final_countdown_bell";

    private static AsyncOperationHandle<IAssetBundleResource> _bundle;
    private static AudioClip? _count;
    private static AudioClip? _final;
    private static AudioSource? _source;
    private static bool _loading;

    /// <summary>Load the bells ahead of the first countdown, so that nothing hitches in it.</summary>
    public static void Prepare() {
        if (_loading || _count != null && _final != null) return;

        _loading = true;
        MonoBehaviourUtil.Instance.StartCoroutine(Load());
    }

    private static IEnumerator Load() {
        try {
            Dictionary<string, IResourceLocation> entries = null!;
            yield return BundleCatalog.Read(read => entries = read);
            if (!entries.TryGetValue(Bundle, out var location)) {
                TestEventLog.Log("hunt_ticks", ("ok", false), ("why", "no_bundle"));
                yield break;
            }

            // Held from then on
            if (!_bundle.IsValid()) _bundle = Addressables.LoadAssetAsync<IAssetBundleResource>(location);
            while (!_bundle.IsDone) yield return null;

            var bundle = _bundle.Status == AsyncOperationStatus.Succeeded ? _bundle.Result?.GetAssetBundle() : null;
            foreach (var name in new[] { Count, Final }) {
                var path = bundle?.GetAllAssetNames().FirstOrDefault(p => string.Equals(
                    System.IO.Path.GetFileNameWithoutExtension(p), name, StringComparison.OrdinalIgnoreCase
                ));
                if (path == null) continue;

                var request = bundle!.LoadAssetAsync<AudioClip>(path);
                yield return request;
                var clip = request.asset as AudioClip;
                if (clip == null) continue;

                clip.LoadAudioData();
                if (name == Count) _count = clip;
                else _final = clip;
            }

            TestEventLog.Log("hunt_ticks", ("ok", _count != null && _final != null), ("why", null));
        } finally {
            _loading = false;
        }
    }

    /// <summary>The sound of a number of a countdown from 5: each a little higher than the one before.</summary>
    public static void Number(int number) =>
        Play(_count, Mathf.Clamp(1f + (5 - number) * 0.05f, 1f, 1.2f), number);

    /// <summary>The sound of the end of a countdown.</summary>
    public static void Go() => Play(_final, 1f, 0);

    private static void Play(AudioClip? clip, float pitch, int number) {
        try {
            var menu = global::UIManager.instance?.uiAudioPlayer;
            if (_source == null) {
                var holder = new GameObject("SSMP Hunt Ticks");
                Object.DontDestroyOnLoad(holder);
                _source = holder.AddComponent<AudioSource>();
                _source.spatialBlend = 0f;
                _source.playOnAwake = false;
                _source.ignoreListenerPause = true;
            }

            // The group of the menus' sounds follows the player's sound volume
            var group = menu != null && menu.audioSource != null ? menu.audioSource.outputAudioMixerGroup : null;
            _source.outputAudioMixerGroup = group;
            var settings = global::GameManager.SilentInstance?.gameSettings;
            _source.volume = group != null || settings == null
                ? 1f
                : Mathf.Clamp01(settings.masterVolume / 10f * (settings.soundVolume / 10f));
            var played = clip != null ? clip : menu != null ? menu.slider : null;
            if (played == null) return;

            // One source: the ring of the bell before is cut off, so that they do not pile up
            _source.Stop();
            _source.clip = played;
            _source.pitch = pitch;
            _source.Play();
            TestEventLog.Log("hunt_tick", ("number", number), ("clip", played.name), ("pitch", pitch));
        } catch (Exception e) {
            Logger.Warn($"Could not sound a countdown: {e.Message}");
        }
    }
}
