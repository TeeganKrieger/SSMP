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
/// The sound of VICTORY and of DEFEAT at the end of a match: short pieces of the game's own. Which bundle holds them
/// is not known ahead, so the bundles of sounds are looked through in the background while the match runs.
/// </summary>
internal static class HuntStings {
    /// <summary>The first of each list that the game has is the one that sounds; the other is its alternative.</summary>
    private static readonly string[] Victory = ["H179 Boss Defeat Revision 2", "H95 End Sting"];

    private static readonly string[] Defeat = ["Abyss Battle Start Sting", "H181ClockworkDancersSting"];

    /// <summary>Bundles with these in their name are looked through first.</summary>
    private static readonly string[] Likely = ["aqueduct", "abyss", "shared", "cog"];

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

        var wanted = Victory.Concat(Defeat).ToList();
        var looked = 0;
        foreach (var key in entries.Keys.Where(k => k.StartsWith("sfx", StringComparison.OrdinalIgnoreCase))
                                   .OrderByDescending(k => Likely.Any(k.Contains)).ToList()) {
            if (wanted.All(Clips.ContainsKey)) break;

            var handle = Addressables.LoadAssetAsync<IAssetBundleResource>(entries[key]);
            while (!handle.IsDone) yield return null;

            looked++;
            var bundle = handle.Status == AsyncOperationStatus.Succeeded ? handle.Result?.GetAssetBundle() : null;
            var held = false;
            foreach (var path in bundle != null ? bundle.GetAllAssetNames() : []) {
                var file = System.IO.Path.GetFileNameWithoutExtension(path);
                var name = wanted.FirstOrDefault(n => string.Equals(n, file, StringComparison.OrdinalIgnoreCase));
                if (name == null || Clips.ContainsKey(name)) continue;

                var request = bundle!.LoadAssetAsync<AudioClip>(path);
                yield return request;
                var clip = request.asset as AudioClip;
                if (clip == null) continue;

                clip.LoadAudioData();
                Clips[name] = clip;
                held = true;
                TestEventLog.Log("hunt_sting_loaded", ("clip", name), ("bundle", key), ("seconds", clip.length));
            }

            // What holds a clip stays loaded
            if (held) Held.Add(handle);
            else Addressables.Release(handle);
        }

        TestEventLog.Log("hunt_stings", ("found", Clips.Count), ("looked", looked));
    }

    public static void Play(bool victory) {
        try {
            var clip = (victory ? Victory : Defeat).Where(Clips.ContainsKey).Select(n => Clips[n]).FirstOrDefault();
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
