// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using GlobalSettings;
using SSMP.Animation;
using SSMP.Game.Client.Run;
using SSMP.Game.History;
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
/// The toll of a bell shrine for everybody. In the shrine's room the game's own bell rings; where it did not, it is
/// played at the bell. Everywhere else it sounds from far away: quieter, dull and with an echo.
/// </summary>
internal class BellToll {
    private const string Clip = "bellshrine_bell_ring_final";

    /// <summary>The bundle that should hold the clip; if not, the other bundles of sounds are looked through.</summary>
    private const string LikelyBundle = "sfxstatic_assets_areabellshrine";

    /// <summary>What the shrine's bell sends when its last toll sounds.</summary>
    private const string RingEvent = "BELL RING FINAL";

    private const string BellObject = "Physics Bell";

    /// <summary>Seconds that the own bell of the room has to ring by itself.</summary>
    private const float RoomGrace = 3f;

    private const float FarVolume = 0.35f;
    private const float FarCutoff = 1100f;

    private readonly NetClient _netClient;
    private readonly Dictionary<string, float> _heard = new();

    private GameObject? _register;
    private AsyncOperationHandle<IAssetBundleResource> _bundle;
    private AudioClip? _clip;
    private bool _tried;

    public BellToll(NetClient netClient) => _netClient = netClient;

    public void RegisterHooks() {
        if (_register == null) {
            _register = new GameObject("SSMP Bell Toll");
            Object.DontDestroyOnLoad(_register);
            EventRegister.GetRegisterGuaranteed(_register, RingEvent).ReceivedEvent += OnOwnRing;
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

    /// <summary>The bell of the room this player is in rang.</summary>
    private void OnOwnRing() {
        if (!_netClient.IsConnected || !NewsTables.BellShrines.TryGetValue(SceneUtil.GetCurrentSceneName(), out var flag)) {
            return;
        }

        _heard[flag] = Time.unscaledTime;
        _netClient.UpdateManager.AddNews(new NewsData { Kind = NewsKind.Bell, Subject = flag });
        TestEventLog.Log("bell_rung", ("flag", flag));
    }

    /// <summary>The server says that a shrine was rung.</summary>
    public void OnRung(string flag) {
        // Nothing on the title screen or in the menus before the game
        if (_register == null || !InGame()) return;

        var scene = NewsTables.BellShrines.FirstOrDefault(s => s.Value == flag).Key;
        if (scene == null) return;

        if (SceneUtil.GetCurrentSceneName() == scene) MonoBehaviourUtil.Instance.StartCoroutine(InRoom(flag, scene));
        else PlayFar(flag);
    }

    private static bool InGame() =>
        HeroController.SilentInstance != null && global::GameManager.SilentInstance is { } game && game.IsGameplayScene();

    private IEnumerator InRoom(string flag, string scene) {
        var asked = Time.unscaledTime;
        yield return new WaitForSecondsRealtime(RoomGrace);

        // Rung here by itself, just before the word came or since
        if (_heard.TryGetValue(flag, out var at) && at > asked - RoomGrace * 2f) {
            TestEventLog.Log("bell_skipped", ("flag", flag), ("why", "rang_here"));
            yield break;
        }

        if (!InGame() || SceneUtil.GetCurrentSceneName() != scene || _clip == null) yield break;

        try {
            var bell = GameObject.Find(BellObject);
            var at3 = bell != null ? bell.transform.position : HeroController.instance.transform.position;
            new AudioEvent { Clip = _clip, PitchMin = 1f, PitchMax = 1f, Volume = 1f }
                .SpawnAndPlayOneShot(Audio.DefaultAudioSourcePrefab, at3);
            TestEventLog.Log("bell_played", ("flag", flag), ("how", "room"));
        } catch (Exception e) {
            Logger.Warn($"Could not ring the bell of the room: {e.Message}");
        }
    }

    private void PlayFar(string flag) {
        if (_clip == null) {
            TestEventLog.Log("bell_skipped", ("flag", flag), ("why", "no_clip"));
            return;
        }

        try {
            // A source of its own beside everything else: no music and no other sound is touched
            var holder = new GameObject("SSMP Far Bell");
            Object.DontDestroyOnLoad(holder);
            var source = RemoteSound.AddSource(holder);
            source.clip = _clip;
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
            Object.Destroy(holder, _clip.length + 3f);
            TestEventLog.Log("bell_played", ("flag", flag), ("how", "far"));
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
        foreach (var name in names) {
            var handle = Addressables.LoadAssetAsync<IAssetBundleResource>(entries[name]);
            while (!handle.IsDone) yield return null;

            looked++;
            var bundle = handle.Status == AsyncOperationStatus.Succeeded ? handle.Result?.GetAssetBundle() : null;
            var path = bundle?.GetAllAssetNames().FirstOrDefault(p => string.Equals(
                System.IO.Path.GetFileNameWithoutExtension(p), Clip, StringComparison.OrdinalIgnoreCase
            ));
            if (path != null) {
                var request = bundle!.LoadAssetAsync<AudioClip>(path);
                yield return request;
                _clip = request.asset as AudioClip;
                if (_clip != null) {
                    // Held from then on
                    _bundle = handle;
                    _clip.LoadAudioData();
                    TestEventLog.Log("bell_loaded", ("ok", true), ("bundle", name), ("looked", looked));
                    yield break;
                }
            }

            Addressables.Release(handle);
        }

        TestEventLog.Log("bell_loaded", ("ok", false), ("bundle", null), ("looked", looked));
    }
}
