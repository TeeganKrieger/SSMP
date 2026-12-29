// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using GlobalSettings;
using SSMP.Animation;
using SSMP.Game.Client.Run;
using SSMP.Game.History;
using SSMP.Game.Server.History;
using SSMP.Networking.Client;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using TeamCherry.SharedUtils;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.AsyncOperations;
using UnityEngine.ResourceManagement.ResourceLocations;
using UnityEngine.ResourceManagement.ResourceProviders;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client.World;

/// <summary>
/// The tolls of a bell shrine for everybody: three small rings and the last one. In the shrine's room the game's own bell
/// rings; where it did not, it is played at the bell. Everywhere else they sound from far away: quieter, dull and with an
/// echo.
/// </summary>
internal class BellToll {
    private const string Clip = "bellshrine_bell_ring_final";

    /// <summary>The clips by ring number: the last ring (0), then the three small ones as the bell plays them.</summary>
    private static readonly string[] Clips = [
        Clip, "bellshrine_bell_ring_note_3", "bellshrine_bell_ring_note_2", "bellshrine_bell_ring_note_3"
    ];

    /// <summary>The bundle that should hold the clips; if not, the other bundles of sounds are looked through.</summary>
    private const string LikelyBundle = "sfxstatic_assets_areabellshrine";

    /// <summary>What the shrine's bell sends when its last toll sounds.</summary>
    private const string RingEvent = "BELL RING FINAL";

    /// <summary>What the bell sends for each ring before the last, just before it counts it.</summary>
    private const string SmallRingEvent = "BELL RING SMALL";

    private const string RingFsm = "Sound Effects";
    private const string RingCount = "Rings";
    private const string RingState = "Ring";

    private const string BellObject = "Physics Bell";

    /// <summary>Seconds that the own bell of the room has to ring by itself.</summary>
    private const float RoomGrace = 3f;

    private const float FarVolume = 0.35f;
    private const float FarCutoff = 1100f;

    private readonly NetClient _netClient;
    private readonly Dictionary<string, float> _heard = new();

    private GameObject? _register;
    private readonly List<AsyncOperationHandle<IAssetBundleResource>> _bundles = [];
    private readonly Dictionary<string, AudioClip> _clips = new(StringComparer.OrdinalIgnoreCase);
    private bool _tried;

    public BellToll(NetClient netClient) => _netClient = netClient;

    public void RegisterHooks() {
        if (_register == null) {
            _register = new GameObject("SSMP Bell Toll");
            Object.DontDestroyOnLoad(_register);
            EventRegister.GetRegisterGuaranteed(_register, RingEvent).ReceivedEvent += OnOwnRing;
            EventRegister.GetRegisterGuaranteed(_register, SmallRingEvent).ReceivedEvent += OnOwnSmallRing;
        }

        // Loaded ahead, so that the first ring is not late
        if (_tried) return;

        _tried = true;
        MonoBehaviourUtil.Instance.StartCoroutine(Load());
    }

    public void DeregisterHooks() {
        if (_register != null) Object.Destroy(_register);
        _register = null;
        _heard.Clear();
    }

    /// <summary>The bell of the room this player is in rang for the last time.</summary>
    private void OnOwnRing() => Report(0);

    /// <summary>The bell of the room this player is in rang one of its small rings.</summary>
    private void OnOwnSmallRing() {
        // The bell's script counts after it has told of the ring, so whoever came in late numbers it right too
        // A shrine has two bells: once the threads are cut it is the other one, "Physics Bell Return", that hangs there
        var count = Object.FindObjectsByType<PlayMakerFSM>(FindObjectsSortMode.None)
                          .FirstOrDefault(f => f.FsmName == RingFsm && f.ActiveStateName == RingState &&
                                               f.gameObject.name.StartsWith(BellObject))
                          ?.FsmVariables.FindFsmInt(RingCount);
        if (count == null) {
            TestEventLog.Log("bell_skipped", ("flag", SceneUtil.GetCurrentSceneName()), ("why", "no_count"));
            return;
        }

        if (count.Value < ServerBells.SmallRings) Report(count.Value + 1);
    }

    private void Report(int ring) {
        if (!_netClient.IsConnected || !NewsTables.BellShrines.TryGetValue(SceneUtil.GetCurrentSceneName(), out var flag)) {
            return;
        }

        var subject = ServerBells.Subject(flag, ring);
        _heard[subject] = Time.unscaledTime;
        _netClient.UpdateManager.AddNews(new NewsData { Kind = NewsKind.Bell, Subject = subject });
        TestEventLog.Log("bell_rung", ("flag", flag), ("ring", ring));
    }

    /// <summary>The server says that a shrine was rung.</summary>
    public void OnRung(string subject) {
        // Nothing on the title screen or in the menus before the game
        if (_register == null || !InGame() || !ServerBells.TryParse(subject, out var flag, out var ring)) return;

        var scene = NewsTables.BellShrines.FirstOrDefault(s => s.Value == flag).Key;
        if (scene == null) return;

        if (SceneUtil.GetCurrentSceneName() == scene) {
            MonoBehaviourUtil.Instance.StartCoroutine(InRoom(flag, ring, scene));
        } else PlayFar(flag, ring);
    }

    private static bool InGame() =>
        HeroController.SilentInstance != null && global::GameManager.SilentInstance is { } game && game.IsGameplayScene();

    private IEnumerator InRoom(string flag, int ring, string scene) {
        var asked = Time.unscaledTime;
        yield return new WaitForSecondsRealtime(RoomGrace);

        // Rung here by itself, just before the word came or since
        if (_heard.TryGetValue(ServerBells.Subject(flag, ring), out var at) && at > asked - RoomGrace * 2f) {
            TestEventLog.Log("bell_skipped", ("flag", flag), ("ring", ring), ("why", "rang_here"));
            yield break;
        }

        if (!InGame() || SceneUtil.GetCurrentSceneName() != scene) yield break;
        if (!_clips.TryGetValue(Clips[ring], out var clip)) yield break;

        try {
            var bell = GameObject.Find(BellObject);
            var at3 = bell != null ? bell.transform.position : HeroController.instance.transform.position;
            new AudioEvent { Clip = clip, PitchMin = 1f, PitchMax = 1f, Volume = 1f }
                .SpawnAndPlayOneShot(Audio.DefaultAudioSourcePrefab, at3);
            TestEventLog.Log("bell_played", ("flag", flag), ("ring", ring), ("how", "room"));
        } catch (Exception e) {
            Logger.Warn($"Could not ring the bell of the room: {e.Message}");
        }
    }

    private void PlayFar(string flag, int ring) {
        if (!_clips.TryGetValue(Clips[ring], out var clip)) {
            TestEventLog.Log("bell_skipped", ("flag", flag), ("ring", ring), ("why", "no_clip"));
            return;
        }

        try {
            // A source of its own beside everything else: no music and no other sound is touched
            var holder = new GameObject("SSMP Far Bell");
            Object.DontDestroyOnLoad(holder);
            var source = RemoteSound.AddSource(holder);
            source.clip = clip;
            source.volume = FarVolume;

            holder.AddComponent<AudioLowPassFilter>().cutoffFrequency = FarCutoff;
            var echo = holder.AddComponent<AudioEchoFilter>();
            echo.delay = 420f;
            echo.decayRatio = 0.3f;
            echo.dryMix = 1f;
            echo.wetMix = 0.35f;
            holder.AddComponent<AudioReverbFilter>().reverbPreset = AudioReverbPreset.Mountains;

            source.Play();
            // With some time for the echo to die away
            Object.Destroy(holder, clip.length + 3f);
            TestEventLog.Log("bell_played", ("flag", flag), ("ring", ring), ("how", "far"));
        } catch (Exception e) {
            Logger.Warn($"Could not ring a far bell: {e.Message}");
        }
    }

    private IEnumerator Load() {
        Dictionary<string, IResourceLocation> entries = null!;
        yield return BundleCatalog.Read(read => entries = read);

        var names = entries.Keys.Where(k => k.StartsWith("sfx", StringComparison.OrdinalIgnoreCase))
                           .OrderByDescending(k => string.Equals(k, LikelyBundle, StringComparison.OrdinalIgnoreCase))
                           .ThenByDescending(k => k.Contains("bell") || k.Contains("shrine"))
                           .ToList();
        var looked = 0;
        var from = new List<string>();
        var wanted = Clips.Distinct().ToList();
        foreach (var name in names) {
            var handle = Addressables.LoadAssetAsync<IAssetBundleResource>(entries[name]);
            while (!handle.IsDone) yield return null;

            looked++;
            var bundle = handle.Status == AsyncOperationStatus.Succeeded ? handle.Result?.GetAssetBundle() : null;
            var paths = bundle?.GetAllAssetNames() ?? [];
            var used = false;
            foreach (var clipName in wanted.ToList()) {
                var path = paths.FirstOrDefault(p => string.Equals(
                    System.IO.Path.GetFileNameWithoutExtension(p), clipName, StringComparison.OrdinalIgnoreCase
                ));
                if (path == null) continue;

                var request = bundle!.LoadAssetAsync<AudioClip>(path);
                yield return request;
                if (request.asset is not AudioClip clip) continue;

                clip.LoadAudioData();
                _clips[clipName] = clip;
                wanted.Remove(clipName);
                used = true;
            }

            // Held from then on
            if (used) {
                _bundles.Add(handle);
                from.Add(name);
            } else Addressables.Release(handle);

            if (wanted.Count == 0) break;
        }

        TestEventLog.Log(
            "bell_loaded", ("ok", wanted.Count == 0), ("bundle", string.Join(",", from)), ("looked", looked),
            ("missing", string.Join(",", wanted))
        );
    }
}
