// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using SSMP.Ui.Chat;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client.Reward;

/// <summary>
/// Shows the game's own screen of an ability (the Needolin of Widow) to a player who got it as a shared reward and not
/// by binding the boss. It waits for a calm moment, shows once, and closes itself if nobody presses a button.
/// </summary>
internal class AbilityScreen {
    /// <summary>Seconds after the grant in the boss room: the binder's own screen comes after this long.</summary>
    private const float BindDelay = 10f;

    /// <summary>Seconds that everything must be calm before the screen opens.</summary>
    private const float CalmSeconds = 1.5f;

    /// <summary>Seconds after which an open screen is closed.</summary>
    private const float MaxOpenSeconds = 60f;

    /// <summary>Whether the local player is in a boss fight.</summary>
    public Func<bool>? InBossFight;

    private PowerUpGetMsg.PowerUps? _pending;
    private float _notBefore;
    private float _calmSince = -1f;

    private PowerUpGetMsg? _open;

    /// <summary>Whether this player is protected while reading the screen.</summary>
    public static bool Protects { get; private set; }
    private float _openedAt;
    private bool _madeInvincible;
    private bool _missingLogged;

    /// <summary>Note a granted reward; only abilities with a screen of their own get one.</summary>
    public void OnGranted(string rewardId) {
        if (rewardId != "pd:hasNeedolin") return;

        _pending = PowerUpGetMsg.PowerUps.Needolin;
        _notBefore = Time.unscaledTime + (SceneUtil.GetCurrentSceneName() == "Belltown_Shrine" ? BindDelay : 0f);
        _calmSince = -1f;
        _missingLogged = false;
    }

    public void Reset() {
        _pending = null;
        Close("reset");
    }

    /// <summary>Called a few times a second.</summary>
    public void Update() {
        // Not a plain null check: a screen that the game destroyed must still be cleaned up after
        if (!ReferenceEquals(_open, null)) {
            var hero = HeroController.SilentInstance;
            if (_open == null) {
                Close("destroyed");
            } else if (hero == null || hero.cState.dead) {
                Close("dead");
            } else if (global::GameManager.SilentInstance?.IsInSceneTransition == true) {
                Close("scene_change");
            } else if (Time.unscaledTime - _openedAt > MaxOpenSeconds) {
                Close("timeout");
            }

            return;
        }

        if (_pending is not { } skill) return;

        if (Time.unscaledTime < _notBefore || !IsCalm()) {
            _calmSince = -1f;
            return;
        }

        if (_calmSince < 0f) _calmSince = Time.unscaledTime;
        if (Time.unscaledTime - _calmSince < CalmSeconds) return;

        // The prefab is loaded with the rooms that give an ability; a player who was elsewhere waits for one
        var prefabs = Resources.FindObjectsOfTypeAll<PowerUpGetMsg>();
        var prefab = Array.Find(prefabs, p => !p.gameObject.scene.IsValid());
        if (prefab == null) {
            if (!_missingLogged) {
                _missingLogged = true;
                TestEventLog.Log("ability_screen", ("state", "no_prefab"), ("ability", skill.ToString()));
            }

            return;
        }

        _pending = null;
        Open(prefab, skill);
    }

    private bool IsCalm() {
        var gameManager = global::GameManager.SilentInstance;
        var hero = HeroController.SilentInstance;
        var playerData = PlayerData.instance;
        return gameManager != null && hero != null && !gameManager.isPaused && !gameManager.IsInSceneTransition &&
               !gameManager.RespawningHero && !gameManager.IsMemoryScene() && !playerData.disablePause &&
               hero.acceptingInput && !hero.controlReqlinquished && !hero.cState.dead && !hero.cState.hazardDeath &&
               hero.cState.onGround && !ChatBox.IsInventoryOpen() && !BossDeath.BossDeathManager.IsHolding &&
               InBossFight?.Invoke() != true;
    }

    private void Open(PowerUpGetMsg prefab, PowerUpGetMsg.PowerUps skill) {
        try {
            // Spawn returns nothing, the new screen is the one that was not there before
            var before = Object.FindObjectsByType<PowerUpGetMsg>(FindObjectsSortMode.None);
            PowerUpGetMsg.Spawn(prefab, skill, OnClosed);
            foreach (var msg in Object.FindObjectsByType<PowerUpGetMsg>(FindObjectsSortMode.None)) {
                if (Array.IndexOf(before, msg) < 0) _open = msg;
            }
        } catch (Exception e) {
            Logger.Warn($"Could not show the ability screen: {e.Message}");
            return;
        }

        _openedAt = Time.unscaledTime;
        _madeInvincible = !PlayerData.instance.isInvincible;
        PlayerData.instance.isInvincible = true;
        Protects = true;
        TestEventLog.Log("ability_screen", ("state", "shown"), ("ability", skill.ToString()));
    }

    private void OnClosed() {
        GameCameras.instance.HUDIn();
        EndProtection();
        _open = null;
        TestEventLog.Log("ability_screen", ("state", "closed"), ("reason", "button"));
    }

    /// <summary>Takes the screen away without a button press and undoes what opening it did.</summary>
    private void Close(string reason) {
        if (ReferenceEquals(_open, null)) return;

        var msg = _open;
        _open = null;
        HeroController.SilentInstance?.RemoveInputBlocker(msg);
        msg.SetIsInMsg(false);
        if (msg != null) Object.Destroy(msg.gameObject);
        // The screen had faded the rumble out and fades it in again only on the button
        VibrationManager.FadeVibration(1f, 0.25f);
        if (GameCameras.SilentInstance != null) GameCameras.SilentInstance.HUDIn();
        EndProtection();
        TestEventLog.Log("ability_screen", ("state", "closed"), ("reason", reason));
    }

    private void EndProtection() {
        if (_madeInvincible) PlayerData.instance.isInvincible = false;
        _madeInvincible = false;
        Protects = false;
    }
}
