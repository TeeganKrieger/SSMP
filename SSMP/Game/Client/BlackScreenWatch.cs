// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changes:
// 2026-12-27: a hazard death that never ends in a respawn is finished

using System.Collections;
using System.Reflection;
using SSMP.Game.Client.BossDeath;
using SSMP.Networking.Client;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client;

/// <summary>
/// Safety net for a player who is left with a black screen or without the HUD although they play: fades in and brings
/// the HUD back. The fader saying black is not proof (seen with a normal picture), so the drawn frame is checked too.
/// Only in multiplayer, and only after the state lasted some seconds.
/// </summary>
internal class BlackScreenWatch {
    private const float Interval = 1f;
    private const float BlackSeconds = 6f;
    private const float HudSeconds = 10f;
    private const float HazardSeconds = 5f;

    private static readonly FieldInfo? DoingHazardRespawn = typeof(HeroController).GetField(
        "doingHazardRespawn", BindingFlags.Instance | BindingFlags.NonPublic);
    private const int MaxFixesPerScene = 2;

    /// <summary>Reading the frame costs time, and the fader may say black for minutes over a normal picture.</summary>
    private const float SecondsAfterBrightFrame = 15f;

    private const int Grid = 5;

    private readonly NetClient _netClient;
    private float _nextTick;
    private float _nextSample;
    private float _blackSince = -1f;
    private float _hudSince = -1f;
    private float _hazardSince = -1f;
    private string _scene = "";
    private int _fixes;
    private bool _sampling;
    private Texture2D? _frame;

    public BlackScreenWatch(NetClient netClient) {
        _netClient = netClient;
    }

    public void RegisterHooks() {
        MonoBehaviourUtil.Instance.OnUpdateEvent += OnUpdate;
    }

    public void DeregisterHooks() {
        MonoBehaviourUtil.Instance.OnUpdateEvent -= OnUpdate;
        _blackSince = _hudSince = -1f;
        _sampling = false;
    }

    private void OnUpdate() {
        if (Time.unscaledTime < _nextTick) return;
        _nextTick = Time.unscaledTime + Interval;

        CheckHazardRespawn();

        var scene = SceneUtil.GetCurrentSceneName();
        if (scene != _scene) {
            _scene = scene;
            _fixes = 0;
            _blackSince = _hudSince = -1f;
            _nextSample = 0f;
        }

        if (!ShouldSee() || _fixes >= MaxFixesPerScene) {
            _blackSince = _hudSince = -1f;
            return;
        }

        if (ScreenFaderUtils.IsInBlack) {
            if (!_sampling && Time.unscaledTime >= _nextSample) {
                _sampling = true;
                MonoBehaviourUtil.Instance.StartCoroutine(Sample());
            }
        } else {
            _blackSince = -1f;
        }

        var gameCameras = GameCameras.SilentInstance;
        if (PlayerData.instance.bindCutscenePlayed && gameCameras != null && !gameCameras.IsHudVisible &&
            !global::GameManager.instance.IsMemoryScene()) {
            if (_hudSince < 0f) _hudSince = Time.unscaledTime;
            if (Time.unscaledTime - _hudSince >= HudSeconds) {
                _hudSince = -1f;
                Fix("hud", false);
            }
        } else {
            _hudSince = -1f;
        }
    }

    /// <summary>
    /// The game loses a second hazard death that comes while it still respawns from the first: its respawn routine
    /// refuses to run twice, and the hero stays dead behind a black screen for good (#490). Run it again.
    /// </summary>
    private void CheckHazardRespawn() {
        var gameManager = global::GameManager.SilentInstance;
        var hero = HeroController.SilentInstance;
        if (!_netClient.IsConnected || gameManager == null || hero == null || !hero.cState.hazardDeath ||
            hero.cState.dead || gameManager.IsInSceneTransition || BossDeathManager.IsHolding ||
            Spectate.WorldSpectator.IsSpectating) {
            _hazardSince = -1f;
            return;
        }

        // Scaled time: the respawn waits with it too
        if (_hazardSince < 0f) _hazardSince = Time.time;
        if (Time.time - _hazardSince < HazardSeconds) return;

        _hazardSince = -1f;
        TestEventLog.Log(
            "hazard_respawn_forced",
            ("scene", SceneUtil.GetCurrentSceneName()),
            ("stillRespawning", hero.DoingHazardRespawn),
            ("health", PlayerData.instance.health)
        );
        DoingHazardRespawn?.SetValue(hero, false);
        gameManager.HazardRespawn();
    }

    /// <summary>Whether this player plays normally right now, so that they should see the room and the HUD.</summary>
    private bool ShouldSee() {
        if (!_netClient.IsConnected || BossDeathManager.IsHolding || Spectate.WorldSpectator.IsSpectating) return false;

        var gameManager = global::GameManager.SilentInstance;
        var hero = HeroController.SilentInstance;
        var playerData = PlayerData.instance;
        if (gameManager == null || hero == null || playerData == null) return false;

        // Cutscenes take control or forbid the pause menu; deaths, hazards and transitions have their own fades
        return gameManager.GameState == GlobalEnums.GameState.PLAYING && !gameManager.isPaused &&
               !gameManager.IsInSceneTransition && !gameManager.IsLoadingSceneTransition &&
               !gameManager.RespawningHero && !playerData.disablePause && hero.acceptingInput &&
               !hero.controlReqlinquished && !hero.cState.dead && !hero.cState.hazardDeath &&
               !hero.cState.hazardRespawning && !hero.cState.transitioning &&
               !(GameCameras.SilentInstance != null && GameCameras.SilentInstance.IsInCinematic);
    }

    private IEnumerator Sample() {
        yield return new WaitForEndOfFrame();
        _sampling = false;

        var width = Screen.width;
        var height = Screen.height;
        if (_frame == null || _frame.width != width || _frame.height != height) {
            _frame = new Texture2D(width, height, TextureFormat.RGB24, false);
        }

        _frame.ReadPixels(new Rect(0, 0, width, height), 0, 0, false);

        // Names and chat may be drawn on top of the fader, so a few bright points do not count
        var bright = 0;
        for (var x = 1; x <= Grid; x++) {
            for (var y = 1; y <= Grid; y++) {
                var pixel = _frame.GetPixel(width * x / (Grid + 1), height * y / (Grid + 1));
                if (pixel.maxColorComponent > 0.03f) bright++;
            }
        }

        if (bright > 2) _nextSample = Time.unscaledTime + SecondsAfterBrightFrame;
        if (bright > 2 || !ShouldSee()) {
            _blackSince = -1f;
            yield break;
        }

        if (_blackSince < 0f) _blackSince = Time.unscaledTime;
        if (Time.unscaledTime - _blackSince < BlackSeconds) yield break;

        _blackSince = -1f;
        Fix("black", true);
    }

    private void Fix(string what, bool fade) {
        _fixes++;
        if (fade) {
            ScreenFaderUtils.Fade(ScreenFaderUtils.GetColour(), new Color(0f, 0f, 0f, 0f), 0.5f);
        }

        if (PlayerData.instance.bindCutscenePlayed && GameCameras.SilentInstance != null) {
            GameCameras.SilentInstance.HUDIn();
        }

        TestEventLog.Log("screen_restored", ("what", what), ("scene", _scene), ("fixes", _fixes));
    }
}
