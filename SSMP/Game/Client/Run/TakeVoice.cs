// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using SSMP.Animation;
using SSMP.Util;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.AsyncOperations;
using UnityEngine.ResourceManagement.ResourceLocations;
using UnityEngine.ResourceManagement.ResourceProviders;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Run;

/// <summary>
/// Hornet's voice of taking a Silk Heart, for taking a cocoon. The tables are part of the rooms with a heart and
/// mostly not loaded elsewhere: they are looked for in the game's own bundles, once, ahead of time, and the bundles
/// that hold them are kept until the session ends. Without them a voice of hers that is always there stands in.
/// </summary>
internal static class TakeVoice {
    public const string Start = "hornet_silk_heart_get_start";
    public const string Yell = "Hornet_silk_heart_get_yell_exterior";
    public const string Impact = "hornet_silk_heart_get_impact";

    private const string StandIn = "Hornet Yell";

    /// <summary>
    /// The bundle of the game that holds the three tables (found in the running game). Its name changes with an update
    /// of the game, then the rooms' bundles are looked through.
    /// </summary>
    private const string Known = "63a92a37e0f174ffa6ad767ee20279b9";

    /// <summary>Frames between two bundles of the search, so that it does not show.</summary>
    private const int Pause = 15;

    private static readonly string[] Wanted = [Start, Yell, Impact];

    /// <summary>The rooms of the three hearts and of their memories, whose bundles may hold the tables.</summary>
    private static readonly string[] Rooms = [
        "Memory_Silk_Heart_BellBeast", "Memory_Silk_Heart_LaceTower", "Memory_Silk_Heart_WardBoss",
        "Bone_05", "Song_Tower_01", "Ward_02"
    ];

    private static readonly Dictionary<string, RandomAudioClipTable> Found = new(StringComparer.OrdinalIgnoreCase);
    private static readonly List<AsyncOperationHandle<IAssetBundleResource>> Held = [];
    private static Coroutine? _search;
    private static bool _searched;

    /// <summary>Look for the tables, once a session.</summary>
    public static void Prepare() {
        if (_searched) return;

        _searched = true;
        _search = MonoBehaviourUtil.Instance.StartCoroutine(Search());
    }

    /// <summary>Give the bundles back.</summary>
    public static void Unload() {
        if (_search != null) MonoBehaviourUtil.Instance.StopCoroutine(_search);
        _search = null;
        _searched = false;
        Found.Clear();
        foreach (var handle in Held) {
            if (handle.IsValid()) Addressables.Release(handle);
        }

        Held.Clear();
    }

    private static bool Complete => Wanted.All(n => Found.TryGetValue(n, out var table) && table != null);

    private static void TakeLoaded() {
        foreach (var table in Resources.FindObjectsOfTypeAll<RandomAudioClipTable>()) {
            if (table.name == StandIn || Wanted.Contains(table.name, StringComparer.OrdinalIgnoreCase)) {
                Found[table.name] = table;
            }
        }
    }

    private static IEnumerator Search() {
        TakeLoaded();
        var clock = Stopwatch.StartNew();
        var bundles = new List<IResourceLocation>();
        var known = false;
        var looked = 0;
        foreach (var room in Rooms) {
            if (Complete || known) break;

            var locations = Addressables.LoadResourceLocationsAsync("Scenes/" + room);
            yield return locations;
            if (locations.Status == AsyncOperationStatus.Succeeded) {
                foreach (var location in locations.Result.Where(l => l.HasDependencies)
                                                  .SelectMany(l => l.Dependencies)) {
                    if (IsKnown(location)) {
                        known = true;
                        yield return Load(location);
                        looked++;
                        break;
                    }

                    if (bundles.All(b => b.InternalId != location.InternalId)) bundles.Add(location);
                }
            }

            Addressables.Release(locations);
        }

        foreach (var location in bundles) {
            if (Complete) break;

            for (var frame = 0; frame < Pause; frame++) yield return null;

            yield return Load(location);
            looked++;
        }

        TakeLoaded();
        _search = null;
        TestEventLog.Log(
            "take_voice_search", ("bundles", looked), ("known", known), ("seconds", clock.Elapsed.TotalSeconds),
            ("found", string.Join(",", Found.Keys))
        );
    }

    private static bool IsKnown(IResourceLocation location) =>
        location.InternalId.Contains(Known) ||
        location.Data is AssetBundleRequestOptions options && options.BundleName.Contains(Known);

    /// <summary>One bundle: kept if it holds one of the tables.</summary>
    private static IEnumerator Load(IResourceLocation location) {
        var handle = Addressables.LoadAssetAsync<IAssetBundleResource>(location);
        Held.Add(handle);
        yield return handle;

        var bundle = handle.Status == AsyncOperationStatus.Succeeded ? handle.Result?.GetAssetBundle() : null;
        var keep = false;
        if (bundle != null && !bundle.isStreamedSceneAssetBundle) {
            foreach (var path in bundle.GetAllAssetNames()) {
                var name = Path.GetFileNameWithoutExtension(path);
                if (!Wanted.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;

                var request = bundle.LoadAssetAsync<RandomAudioClipTable>(path);
                yield return request;
                if (request.asset is not RandomAudioClipTable table) continue;

                Found[table.name] = table;
                keep = true;
                TestEventLog.Log("take_voice_bundle", ("table", table.name), ("bundle", bundle.name));
            }
        }

        if (!keep) {
            Held.Remove(handle);
            Addressables.Release(handle);
        }
    }

    /// <summary>The table by name, or the stand-in; which it is goes into the log.</summary>
    private static RandomAudioClipTable? Table(string name, string whose) {
        if (!Found.TryGetValue(name, out var table) || table == null) {
            // Its room may have been entered since
            TakeLoaded();
            Found.TryGetValue(name, out table);
        }

        var used = table;
        // No second voice over the arrival
        if (used == null && name != Impact) {
            var hero = HeroController.SilentInstance;
            if (!Found.TryGetValue(StandIn, out used) || used == null) used = hero?.gruntAudioTable;
        }

        TestEventLog.Log("take_voice", ("sound", name), ("used", used != null ? used.name : null), ("whose", whose));
        return used != null ? used : null;
    }

    /// <summary>On the own hero, through the game's own player of voices and with its setting for them.</summary>
    public static AudioSource? Play(string name) {
        try {
            var hero = HeroController.SilentInstance;
            var table = hero == null ? null : Table(name, "own");
            return table == null ? null : table.SpawnAndPlayOneShot(hero!.transform.position, true);
        } catch (Exception e) {
            Logger.Warn($"Could not play a voice for taking a cocoon: {e.Message}");
            return null;
        }
    }

    /// <summary>At another player, quieter with the distance. Destroying what is returned stops it.</summary>
    public static GameObject? PlayAt(GameObject player, string name) {
        try {
            var table = Table(name, "other");
            var clip = table == null ? null : table.SelectClip(true);
            return clip == null
                ? null
                : RemoteSound.Play(player, clip, volume: table!.SelectVolume(), pitch: table.SelectPitch());
        } catch (Exception e) {
            Logger.Warn($"Could not play the voice of another player: {e.Message}");
            return null;
        }
    }
}
