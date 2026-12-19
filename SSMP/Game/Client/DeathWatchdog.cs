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
    /// Wait for the scene to change after death and log the respawn state if it does not.
    /// </summary>
    private IEnumerator Watch(string deathScene) {
        var start = Time.unscaledTime;
        while (Time.unscaledTime - start < StuckSeconds) {
            if (SceneManager.GetActiveScene().name != deathScene) {
                _coroutine = null;
                yield break;
            }

            yield return null;
        }

        _coroutine = null;

        var gameManager = global::GameManager.SilentInstance;
        var playerData = PlayerData.instance;
        var runningSave = SaveDataUtility._runningSaveTask;

        Logger.Warn($"Respawn after death in {deathScene} did not start within {StuckSeconds} s");
        TestEventLog.Log(
            "death_respawn_stuck",
            ("scene", deathScene),
            ("seconds", StuckSeconds),
            ("timeScale", Time.timeScale),
            ("gameState", gameManager != null ? gameManager.GameState.ToString() : null),
            ("uiState", UIManager.instance != null ? UIManager.instance.uiState.ToString() : null),
            ("isPaused", gameManager != null && gameManager.isPaused),
            ("saveRunning", runningSave is { IsCompleted: false }),
            ("saveQueue", SaveDataUtility._saveTaskQueue?.Count ?? 0),
            ("respawnScene", playerData?.respawnScene),
            ("respawnMarker", playerData?.respawnMarkerName),
            ("hp", playerData?.health ?? -1)
        );
    }
}
