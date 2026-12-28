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
/// The sound of VICTORY and of DEFEAT at the end of a match: short pieces of the game's own, each from a bundle of
/// sounds that can be loaded anywhere.
/// </summary>
internal static class HuntStings {
    /// <summary>The first of each list that the game has is the one that sounds; the other is its alternative.</summary>
    private static readonly (string Clip, string Bundle)[] Victory = [
        ("secret_discovered_temp", "sfxstatic_assets_shared"),
        ("flea_games_start_sting", "sfxstatic_assets_areaaqueduct")
    ];

    private static readonly (string Clip, string Bundle)[] Defeat = [
        ("H181ClockworkDancersSting", "sfxstatic_assets_areacog"),
        ("ui_hud_fractured_mask_break", "sfxstatic_assets_ui")
    ];

    private static readonly Dictionary<string, AudioClip> Clips = new(StringComparer.OrdinalIgnoreCase);
    private static readonly List<AsyncOperationHandle<IAssetBundleResource>> Held = [];
    private static AudioSource? _source;
    private static bool _tried;

    public static void Prepare() {
        if (_tried) return;

        _tried = true;
        MonoBehaviourUtil.Instance.StartCoroutine(Load());
    }

    private static IEnumerator Load() {
        Dictionary<string, IResourceLocation> entries = null!;
        yield return BundleCatalog.Read(read => entries = read);

        foreach (var (name, key) in Victory.Concat(Defeat).ToList()) {
            if (!entries.TryGetValue(key, out var location)) continue;

            var handle = Addressables.LoadAssetAsync<IAssetBundleResource>(location);
            while (!handle.IsDone) yield return null;

            // Held from then on
            Held.Add(handle);
            var bundle = handle.Status == AsyncOperationStatus.Succeeded ? handle.Result?.GetAssetBundle() : null;
            var path = bundle?.GetAllAssetNames().FirstOrDefault(p => string.Equals(
                System.IO.Path.GetFileNameWithoutExtension(p), name, StringComparison.OrdinalIgnoreCase
            ));
            if (path == null) continue;

            var request = bundle!.LoadAssetAsync<AudioClip>(path);
            yield return request;
            var clip = request.asset as AudioClip;
            if (clip == null) continue;

            clip.LoadAudioData();
            Clips[name] = clip;
            TestEventLog.Log("hunt_sting_loaded", ("clip", name), ("bundle", key), ("seconds", clip.length));
        }

        TestEventLog.Log("hunt_stings", ("found", Clips.Count));
    }

    public static void Play(bool victory) {
        try {
            var clip = (victory ? Victory : Defeat).Where(c => Clips.ContainsKey(c.Clip)).Select(c => Clips[c.Clip])
                                                   .FirstOrDefault();
            // Without them the menus' own sound of a choice
            if (clip == null) clip = global::UIManager.instance?.uiAudioPlayer?.submit;
            if (clip == null) return;

            if (_source == null) {
                var holder = new GameObject("SSMP Hunt Stings");
                Object.DontDestroyOnLoad(holder);
                _source = holder.AddComponent<AudioSource>();
                _source.spatialBlend = 0f;
                _source.playOnAwake = false;
                _source.ignoreListenerPause = true;
            }

            HuntTicks.FollowVolume(_source);
            _source.clip = clip;
            _source.Play();
            TestEventLog.Log("hunt_sting", ("victory", victory), ("clip", clip.name));
        } catch (Exception e) {
            Logger.Warn($"Could not sound the end of a match: {e.Message}");
        }
    }
}
