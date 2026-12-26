// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections;
using SSMP.Hooks;
using SSMP.Util;
using UnityEngine;
using UnityEngine.SceneManagement;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client;

/// <summary>
/// Diagnostics for the local hero's death while connected: logs <c>local_death</c> when the hero dies and, if the
/// game has not left the death scene after <see cref="StuckSeconds"/>, logs <c>death_respawn_stuck</c> with the
/// state that the game's respawn flow (<c>GameManager.PlayerDead</c>) waits on: the save callback, scaled time and
/// the respawn scene. Does not change any behaviour.
/// </summary>
internal class DeathWatchdog {
    /// <summary>
    /// Seconds (unscaled) after death after which the respawn is considered stuck.
    /// </summary>
    private const float StuckSeconds = 20f;

    /// <summary>
    /// The running watchdog coroutine, or null.
    /// </summary>
    private Coroutine? _coroutine;

    /// <summary>
    /// Register the death hook.
    /// </summary>
    public void RegisterHooks() {
        EventHooks.HeroControllerDie += OnDeath;
    }

    /// <summary>
    /// Deregister the death hook and stop the watchdog.
    /// </summary>
    public void DeregisterHooks() {
        EventHooks.HeroControllerDie -= OnDeath;

        if (_coroutine != null) {
            MonoBehaviourUtil.Instance.StopCoroutine(_coroutine);
            _coroutine = null;
        }
    }

    /// <summary>
    /// Callback for when the local hero dies.
    /// </summary>
    private void OnDeath(bool nonLethal, HeroController.DeathTypes deathType) {
        var scene = SceneManager.GetActiveScene().name;
        var playerData = PlayerData.instance;

        TestEventLog.Log(
            "local_death",
            ("scene", scene),
            ("nonLethal", nonLethal),
            ("deathType", deathType.ToString()),
            ("respawnScene", playerData?.respawnScene),
            ("respawnMarker", playerData?.respawnMarkerName),
            ("timeScale", Time.timeScale)
        );

        if (nonLethal) {
            return;
        }

        if (_coroutine != null) {
            MonoBehaviourUtil.Instance.StopCoroutine(_coroutine);
        }

        _coroutine = MonoBehaviourUtil.Instance.StartCoroutine(Watch(scene));
    }

    /// <summary>
    /// Wait for the respawn (the hero has health again) and log the respawn state if it does not happen. The scene
    /// changing does not end the watch, because a respawn that stalls halfway through loading must be reported too.
    /// </summary>
    private IEnumerator Watch(string deathScene) {
        var start = Time.unscaledTime;
        var lastScene = deathScene;
        var stage = 0;
        var left = false;
        float[] reportAt = [StuckSeconds, 3 * StuckSeconds];

        while (stage < reportAt.Length) {
            yield return null;

            // A held respawn (boss death mode) is not a stuck one
            if (BossDeath.BossDeathManager.IsHolding || Spectate.WorldSpectator.IsSpectating) start = Time.unscaledTime;

            var scene = SceneManager.GetActiveScene().name;
            if (scene != lastScene) {
                TestEventLog.Log(
                    "death_respawn_scene_changed",
                    ("from", lastScene),
                    ("to", scene),
                    ("seconds", Time.unscaledTime - start)
                );
                lastScene = scene;
            }

            // The respawn may lead into the same scene, which the game loads again
            var gameManager = global::GameManager.SilentInstance;
            var playing = gameManager != null && gameManager.GameState == GlobalEnums.GameState.PLAYING;
            left |= !playing;

            var playerData = PlayerData.instance;
            if (playerData != null && playerData.health > 0 && (scene != deathScene || left && playing)) {
                _coroutine = null;
                yield break;
            }

            if (Time.unscaledTime - start >= reportAt[stage]) {
                ReportStuck(deathScene, scene, reportAt[stage]);
                stage++;
            }
        }

        _coroutine = null;
    }

    private static void ReportStuck(string deathScene, string scene, float seconds) {
        var gameManager = global::GameManager.SilentInstance;
        var playerData = PlayerData.instance;
        var runningSave = SaveDataUtility._runningSaveTask;
        var hero = HeroController.SilentInstance;

        Logger.Warn($"Respawn after death in {deathScene} did not complete within {seconds} s (now in {scene})");
        TestEventLog.Log(
            "death_respawn_stuck",
            ("scene", deathScene),
            ("activeScene", scene),
            ("seconds", seconds),
            ("timeScale", Time.timeScale),
            ("gameState", gameManager != null ? gameManager.GameState.ToString() : null),
            ("uiState", UIManager.instance != null ? UIManager.instance.uiState.ToString() : null),
            ("isPaused", gameManager != null && gameManager.isPaused),
            ("inSceneTransition", gameManager != null && gameManager.IsInSceneTransition),
            ("heroDead", hero != null && hero.cState.dead),
            ("saveRunning", runningSave is { IsCompleted: false }),
            ("saveQueue", SaveDataUtility._saveTaskQueue?.Count ?? 0),
            ("respawnScene", playerData?.respawnScene),
            ("respawnMarker", playerData?.respawnMarkerName),
            ("hp", playerData?.health ?? -1)
        );
    }
}
