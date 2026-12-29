// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changes:
// 2026-12-27: a hero stranded in a room entry is released first, so that the return works

using System;
using GlobalEnums;
using SSMP.Api.Server;
using SSMP.Ui;
using SSMP.Util;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SSMP.Game.Client.Teleport;

/// <summary>
/// Executes the <c>/return</c> command: sends the local player back to their last bench (their respawn point) the
/// way the game does after a death, but without a death: no currency, silk or health is lost and nothing is
/// written to the save. Used to get out of a place where the player is stuck (e.g. behind a closed door after a
/// desync). It is purely local, so it also works for the host.
/// </summary>
internal class ClientReturnManager {
    /// <summary>
    /// Minimum time in seconds between two returns.
    /// </summary>
    internal const float CooldownSeconds = 15f;

    /// <summary>
    /// The server settings, for <see cref="IServerSettings.AllowReturn"/>.
    /// </summary>
    private readonly IServerSettings _serverSettings;

    /// <summary>
    /// Whether the local player hosts the server (the host may always return).
    /// </summary>
    private readonly Func<bool> _isHost;

    /// <summary>
    /// Whether the local player is in an active boss arena (as reported to the server).
    /// </summary>
    private readonly Func<bool> _inBossFight;

    /// <summary>
    /// Releases a respawn held back by the boss death mode, false if none is.
    /// </summary>
    public Func<bool>? ReleaseHeldRespawn;

    /// <summary>
    /// Why a Steel Soul run does not allow a return now, or null. No exception for the host.
    /// </summary>
    public Func<string?>? RunForbids;

    /// <summary>
    /// Unscaled time at which the next return is allowed.
    /// </summary>
    private float _nextAllowed;

    public ClientReturnManager(IServerSettings serverSettings, Func<bool> isHost, Func<bool> inBossFight) {
        _serverSettings = serverSettings;
        _isHost = isHost;
        _inBossFight = inBossFight;
    }

    /// <summary>
    /// Try to return the local player to their respawn point. Writes the result to the chat and logs
    /// <c>player_return</c> or <c>player_return_refused</c>.
    /// </summary>
    /// <param name="force">Whether to skip the boss fight and cutscene checks (the player is stuck).</param>
    /// <param name="bySystem">The mod itself sends the player back: no permission or cooldown.</param>
    public void Execute(bool force, bool bySystem = false) {
        var from = CurrentPosition();

        // Spectating: the game's own respawn takes the player back, never a second load here
        if (ReleaseHeldRespawn?.Invoke() == true) {
            TestEventLog.Log("player_return", ("from", from), ("reason", "stop_spectating"));
            return;
        }

        if (!bySystem && RunForbids?.Invoke() is { } why) {
            Refuse("steel_soul", why, from);
            return;
        }

        if (!bySystem && !_isHost() && !_serverSettings.AllowReturn) {
            Refuse(Texts.Get("return.disabled"), "/return is disabled on this server", from);
            return;
        }

        var heroController = HeroController.SilentInstance;
        var gameManager = global::GameManager.SilentInstance;
        var playerData = PlayerData.instance;
        if (heroController == null || gameManager == null || playerData == null) {
            Refuse("not_in_game", Texts.Get("return.not_in_game"), from);
            return;
        }

        // Stuck in a room entry that never ends: let go of her first, every check below would refuse
        if (TeleportRecovery.ReleaseStranded("return")) {
            force = true;
        }

        var state = heroController.cState;
        var dead = state.dead || state.hazardDeath;

        if (!bySystem && Time.unscaledTime < _nextAllowed) {
            Refuse(
                "cooldown",
                Texts.Get("return.wait", ("seconds", Mathf.CeilToInt(_nextAllowed - Time.unscaledTime))),
                from
            );
            return;
        }

        if ((dead || gameManager.RespawningHero) && !force) {
            // The game is already respawning the hero
            Refuse(Texts.Get("return.respawning"), "You are already respawning. If it never finishes use /return force", from);
            return;
        }

        var scene = SceneManager.GetActiveScene().name;
        if (gameManager.IsInSceneTransition || heroController.transitionState != HeroTransitionState.WAITING_TO_TRANSITION) {
            Refuse(Texts.Get("return.transition"), "Cannot return during a scene transition (try /unstick if it never ends)", from);
            return;
        }

        if (ClientTeleportManager.IsMemoryScene(scene) || gameManager.GetCurrentMapZoneEnum() == MapZone.MEMORY) {
            Refuse("memory", Texts.Get("return.memory"), from);
            return;
        }

        if (gameManager.GameState != GameState.PLAYING) {
            Refuse("not_playing", Texts.Get("return.busy"), from);
            return;
        }

        if (playerData.atBench) {
            Refuse("at_bench", Texts.Get("return.at_bench"), from);
            return;
        }

        if (!force && !dead) {
            if (_inBossFight()) {
                Refuse(
                    "boss_fight",
                    "Cannot return during a boss fight. If you are stuck in the arena use /return force",
                    from
                );
                return;
            }

            if (gameManager.IsGamePaused() || !heroController.acceptingInput ||
                heroController.controlReqlinquished || state.isInCutsceneMovement) {
                Refuse(
                    "busy",
                    "Cannot return right now (cutscene, dialogue or paused). If you are stuck use /return force",
                    from
                );
                return;
            }
        }

        var (respawnScene, respawnMarker) = RespawnHelper.GetCurrentRespawn(playerData);
        // Stuck in the room of the own bench: going back to it does not help
        var stuckHere = force && !dead && !string.IsNullOrEmpty(respawnScene) &&
                        global::GameManager.GetBaseSceneName(respawnScene) == global::GameManager.GetBaseSceneName(scene);
        if (stuckHere || !RespawnHelper.IsValidRespawn(respawnScene, respawnMarker)) {
            // The game falls back to the start of the game for an invalid respawn point, use a bench of the player
            if (RespawnHelper.TryFindBench(playerData, stuckHere ? [respawnScene!] : [], out var benchScene, out var benchMarker, out _)) {
                playerData.ResetTempRespawn();
                playerData.respawnScene = benchScene;
                playerData.respawnMarkerName = benchMarker;
                playerData.respawnType = RespawnHelper.RespawnTypeFor(benchMarker);
                respawnScene = benchScene;
                respawnMarker = benchMarker;
            } else if (!stuckHere) {
                respawnScene = RespawnHelper.FallbackScene;
                respawnMarker = "Death Respawn Marker Init";
            }
        }

        _nextAllowed = Time.unscaledTime + CooldownSeconds;

        var reason = dead ? "dead" : force ? (_inBossFight() ? "force_boss_fight" : "force") : "command";
        TestEventLog.Log(
            "player_return",
            ("from", from),
            ("to", new { scene = respawnScene, marker = respawnMarker }),
            ("reason", reason),
            ("host", _isHost()),
            ("geo", playerData.geo),
            ("silk", playerData.silk),
            ("health", playerData.health)
        );
        UiManager.InternalChatBox.AddMessage(Texts.Get("return.returning", ("room", respawnScene)));

        // Same call as the game's death sequence makes once the hero is dead: a regular scene transition to the
        // respawn point. The hero is alive, so nothing of the death handling (currency, shade) runs.
        gameManager.ReadyForRespawn(isFirstLevelForPlayer: false);
    }

    /// <summary>
    /// Refuse the command: chat message and <c>player_return_refused</c> event.
    /// </summary>
    private static void Refuse(string reason, string message, object from) {
        UiManager.InternalChatBox.AddMessage(message);
        TestEventLog.Log("player_return_refused", ("reason", reason), ("from", from));
    }

    /// <summary>
    /// The current position of the hero as event field.
    /// </summary>
    private static object CurrentPosition() {
        var scene = SceneManager.GetActiveScene().name;
        var hero = HeroController.SilentInstance;
        if (hero == null) {
            return new { scene };
        }

        var position = hero.transform.position;
        return TestEventLog.Position(scene, position.x, position.y);
    }
}
