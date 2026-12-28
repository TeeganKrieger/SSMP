// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Work dated 2026-12-16 or earlier comes from the original project's entity-sync branch.
// Changes:
// 2026-08-01: Restored pause hooks on the current API so the world keeps running while paused in multiplayer
// 2026-12-16: Adapted the hero death handler to the new signature of HeroController.Die
// 2026-12-21: The pause menu state is read from the UI, so it no longer stays set after the first pause
// 2026-12-27: Pausing stops Hornet where she is, no sliding and no jump back afterwards
// 2026-12-22: Only the hero reaching a scene transition unpauses, not enemies or projectiles
// 2026-12-28: The world keeps running through hit freezes and other time effects while the menu is open

using System.Collections;
using System.Reflection;
using GlobalEnums;
using MonoMod.RuntimeDetour;
using SSMP.Hooks;
using SSMP.Networking.Client;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client;

/// <summary>
/// Handles pause-related behavior while connected to a server.
/// </summary>
/// <remarks>
/// The game expects a standing clock: it keeps Hornet's speed when pausing and puts her back with it afterwards. With
/// the world running she slid on that speed until she was unpaused and then jumped back (#466).
/// <para>
/// The clock is started again through <see cref="TimeManager"/>, never through <c>Time.timeScale</c>. The game works
/// that out from the value of <see cref="TimeManager"/> and its running time effects whenever one of them changes (hit
/// freeze, parry, boss stagger, death). Writing only <c>Time.timeScale</c> left the game's own value at the pause's 0,
/// so the first such effect behind the menu stopped the world until it was closed.
/// </para>
/// </remarks>
internal sealed class PauseManager {
    /// <summary>
    /// Minimum positive time scale accepted by the vanilla time-scale logic.
    /// Smaller values are treated as paused.
    /// </summary>
    private const float MinPositiveTimeScale = 0.00999999977648258f;

    /// <summary>
    /// Binding flags used to access vanilla instance members regardless of visibility.
    /// </summary>
    private const BindingFlags InstanceMemberFlags =
        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    /// <summary>Ends the hero's jump, dash and other movement. The parameter keeps the nail charge.</summary>
    private static readonly MethodInfo? ResetMotion =
        typeof(HeroController).GetMethod("ResetMotion", BindingFlags.Instance | BindingFlags.NonPublic);

    /// <summary>Whether the game is to put Hornet back where she was paused.</summary>
    private static readonly FieldInfo? CapturedBody =
        typeof(global::GameManager).GetField("pauseCapturedHeroBody", InstanceMemberFlags);

    /// <summary>
    /// Whether the vanilla pause menu is currently open while connected to a server. Read from the UI itself: the
    /// vanilla unpause (pause key or 'Continue') does not pass through any of the hooks below, so a stored value
    /// stayed true after the first pause.
    /// </summary>
    public static bool IsMultiplayerPauseMenuOpen {
        get {
            if (_activeNetClient?.IsConnected != true) return false;

            var uiManager = UIManager.instance;
            return uiManager != null && uiManager.uiState == UIState.PAUSED;
        }
    }

    /// <summary>
    /// The net client while the hooks are registered, for <see cref="IsMultiplayerPauseMenuOpen"/>.
    /// </summary>
    private static NetClient? _activeNetClient;

    /// <summary>
    /// The net client used to determine whether multiplayer pause handling should be active.
    /// </summary>
    private readonly NetClient _netClient;

    /// <summary>
    /// Hook for <c>UIManager.TogglePauseGame</c>.
    /// </summary>
    private Hook? _uiManagerTogglePauseGameHook;

    /// <summary>
    /// Hook for <c>HeroController.Pause</c>.
    /// Used only to restore world time after vanilla pauses the local hero.
    /// </summary>
    private Hook? _heroControllerPauseHook;

    /// <summary>
    /// Hook for <c>TransitionPoint.OnTriggerEnter2D</c>.
    /// </summary>
    private Hook? _transitionPointOnTriggerEnter2DHook;

    /// <summary>
    /// Hook for <c>HeroController.DieFromHazard</c>.
    /// </summary>
    private Hook? _heroControllerDieFromHazardHook;

    /// <summary>
    /// Creates a new pause manager.
    /// </summary>
    /// <param name="netClient">The client used to determine multiplayer connection state.</param>
    public PauseManager(NetClient netClient) {
        _netClient = netClient;
    }

    /// <summary>
    /// Registers pause-related hooks.
    /// </summary>
    public void RegisterHooks() {
        _activeNetClient = _netClient;

        _uiManagerTogglePauseGameHook = new Hook(
            typeof(UIManager).GetMethod("TogglePauseGame", InstanceMemberFlags)!,
            UIManagerOnTogglePauseGame
        );

        _heroControllerPauseHook = new Hook(
            typeof(HeroController).GetMethod("Pause", InstanceMemberFlags)!,
            HeroControllerOnPause
        );

        _transitionPointOnTriggerEnter2DHook = new Hook(
            typeof(TransitionPoint).GetMethod("OnTriggerEnter2D", InstanceMemberFlags)!,
            TransitionPointOnTriggerEnter2D
        );

        _heroControllerDieFromHazardHook = new Hook(
            typeof(HeroController).GetMethod("DieFromHazard", InstanceMemberFlags)!,
            HeroControllerOnDieFromHazard
        );

        EventHooks.HeroControllerDie += HeroControllerDieHook;
        MonoBehaviourUtil.Instance.OnUpdateEvent += HoldStill;
    }

    /// <summary>
    /// Deregisters pause-related hooks.
    /// </summary>
    public void DeregisterHooks() {
        _uiManagerTogglePauseGameHook?.Dispose();
        _uiManagerTogglePauseGameHook = null;

        _heroControllerPauseHook?.Dispose();
        _heroControllerPauseHook = null;

        _transitionPointOnTriggerEnter2DHook?.Dispose();
        _transitionPointOnTriggerEnter2DHook = null;

        _heroControllerDieFromHazardHook?.Dispose();
        _heroControllerDieFromHazardHook = null;

        EventHooks.HeroControllerDie -= HeroControllerDieHook;
        MonoBehaviourUtil.Instance.OnUpdateEvent -= HoldStill;

        _activeNetClient = null;
    }

    /// <summary>
    /// Original <c>UIManager.TogglePauseGame</c> delegate signature.
    /// </summary>
    /// <param name="self">The UI manager instance.</param>
    private delegate void OrigTogglePauseGame(UIManager self);

    /// <summary>
    /// Detour for <c>UIManager.TogglePauseGame</c>.
    /// Lets vanilla pause and unpause run normally, then restores simulation time while connected.
    /// </summary>
    /// <param name="orig">The original vanilla method.</param>
    /// <param name="self">The UI manager instance.</param>
    private void UIManagerOnTogglePauseGame(OrigTogglePauseGame orig, UIManager self) {
        orig(self);

        if (_netClient.IsConnected && self.uiState == UIState.PAUSED) {
            SetTimeScale(1f);
        }
    }


    /// <summary>
    /// Event callback fired when the hero dies.
    /// </summary>
    /// <param name="nonLethal">Whether the death was non-lethal.</param>
    /// <param name="deathTypes">The damage type that caused the death.</param>
    private void HeroControllerDieHook(bool nonLethal, HeroController.DeathTypes deathTypes) {
        ImmediateUnpauseIfPaused();
    }

    /// <summary>
    /// Original <c>HeroController.DieFromHazard</c> delegate signature.
    /// </summary>
    /// <param name="self">The hero controller instance.</param>
    /// <param name="hazardType">The hazard type that caused the death.</param>
    /// <param name="angle">The hazard impact angle.</param>
    /// <returns>The original hazard death coroutine.</returns>
    private delegate IEnumerator OrigDieFromHazard(HeroController self, HazardType hazardType, float angle);

    /// <summary>
    /// Detour for <c>HeroController.DieFromHazard</c>.
    /// Forces an immediate unpause before starting the hazard death coroutine.
    /// </summary>
    /// <param name="orig">The original vanilla method.</param>
    /// <param name="self">The hero controller instance.</param>
    /// <param name="hazardType">The hazard type that caused the death.</param>
    /// <param name="angle">The hazard impact angle.</param>
    /// <returns>The original hazard death coroutine.</returns>
    private IEnumerator HeroControllerOnDieFromHazard(
        OrigDieFromHazard orig,
        HeroController self,
        HazardType hazardType,
        float angle
    ) {
        ImmediateUnpauseIfPaused();
        return orig(self, hazardType, angle);
    }

    /// <summary>
    /// Original <c>TransitionPoint.OnTriggerEnter2D</c> delegate signature.
    /// </summary>
    /// <param name="self">The transition point instance.</param>
    /// <param name="obj">The collider that entered the transition trigger.</param>
    private delegate void OrigOnTriggerEnter2D(TransitionPoint self, Collider2D obj);

    /// <summary>
    /// Detour for <c>TransitionPoint.OnTriggerEnter2D</c>.
    /// Forces an immediate unpause before non-door scene transitions.
    /// </summary>
    /// <param name="orig">The original vanilla method.</param>
    /// <param name="self">The transition point instance.</param>
    /// <param name="obj">The collider that entered the transition trigger.</param>
    private void TransitionPointOnTriggerEnter2D(
        OrigOnTriggerEnter2D orig,
        TransitionPoint self,
        Collider2D obj
    ) {
        // Only the hero goes through: enemies and projectiles that reach a transition must not close the menu or
        // end a slow down of time
        if (!self.isADoor && obj.gameObject.layer == 9 && obj.GetComponentInParent<HeroController>() != null) {
            ImmediateUnpauseIfPaused();
        }

        orig(self, obj);
    }


    /// <summary>
    /// Original <c>HeroController.Pause</c> delegate signature.
    /// </summary>
    /// <param name="self">The hero controller instance.</param>
    private delegate void OrigPause(HeroController self);

    /// <summary>
    /// Detour for <c>HeroController.Pause</c>.
    /// Lets vanilla pause Hornet normally, then restores world time while connected.
    /// </summary>
    /// <param name="orig">The original vanilla method.</param>
    /// <param name="self">The hero controller instance.</param>
    private void HeroControllerOnPause(OrigPause orig, HeroController self) {
        orig(self);

        if (!_netClient.IsConnected) {
            return;
        }

        if (UIManager.instance != null && UIManager.instance.uiState == UIState.PAUSED) {
            SetTimeScale(1f);
            StopForPause(self);
        }
    }

    /// <summary>Stop her where she is: she still falls, and nothing puts her back afterwards.</summary>
    private static void StopForPause(HeroController hero) {
        // A running sprint sets her speed again and again
        if (hero.cState.isSprinting && hero.sprintFSM != null) {
            hero.sprintFSM.SendEvent("SPRINT CANCEL");
            // The cancel only tidies up the sprint (it is meant for a hit), control stays with it otherwise
            hero.RegainControl();
            hero.StartAnimationControl();
            hero.AffectedByGravity(true);
        }

        // A dash or wall sprint jump goes on by itself in the physics step, and a dash that ends turns into a sprint.
        // The game's own reset ends all of it. Not while something else has her (skill, grab, cutscene).
        if (!hero.controlReqlinquished) ResetMotion?.Invoke(hero, new object[] { false });

        var body = hero.rb2d;
        if (body != null) {
            body.linearVelocity = new Vector2(0f, Mathf.Min(body.linearVelocity.y, 0f));
        }

        var gameManager = global::GameManager.SilentInstance;
        if (gameManager != null) {
            CapturedBody?.SetValue(gameManager, false);
        }

        TestEventLog.Log("pause_stopped", ("x", hero.transform.position.x), ("y", hero.transform.position.y));
    }

    /// <summary>
    /// A dash or double jump that was under way sets her speed once more after the pause began, and nothing takes it
    /// away again while input is off. So it is taken away as long as the menu is open.
    /// </summary>
    private void HoldStill() {
        if (!_netClient.IsConnected || UIManager.instance == null || UIManager.instance.uiState != UIState.PAUSED) {
            return;
        }

        // Without control something else moves her on purpose (cutscene, skill, grab)
        var hero = HeroController.SilentInstance;
        if (hero == null || hero.controlReqlinquished || hero.cState.transitioning || hero.rb2d == null) return;

        hero.move_input = 0f;
        var velocity = hero.rb2d.linearVelocity;
        if (velocity.x != 0f) hero.rb2d.linearVelocity = new Vector2(0f, velocity.y);
    }

    /// <summary>
    /// Unpauses the game immediately if the UI is currently in the paused state.
    /// Used for death, hazard death, and scene transitions where the pause menu must not remain open.
    /// </summary>
    private static void ImmediateUnpauseIfPaused() {
        if (UIManager.instance == null || UIManager.instance.uiState != UIState.PAUSED) {
            SetTimeScale(1f);
            return;
        }

        var gameManager = global::GameManager.instance;

        gameManager.gameCams.ResumeCameraShake();
        gameManager.inputHandler.PreventPause();
        gameManager.actorSnapshotUnpaused.TransitionTo(0f);
        gameManager.isPaused = false;
        gameManager.ui.AudioGoToGameplay(0.2f);
        gameManager.ui.SetState(UIState.PLAYING);
        gameManager.SetState(GameState.PLAYING);

        if (HeroController.instance != null) {
            HeroController.instance.UnPause();
        }

        MenuButtonList.ClearAllLastSelected();
        gameManager.inputHandler.AllowPause();

        SetTimeScale(1f);
    }

    /// <summary>
    /// Sets the game's time scale using the same lower-bound behavior as <c>GameManager.SetTimeScale</c>. Running time
    /// effects of the game stay on top of it and end by themselves.
    /// </summary>
    /// <param name="timeScale">The requested time scale.</param>
    public static void SetTimeScale(float timeScale) {
        TimeManager.TimeScale = timeScale > MinPositiveTimeScale ? timeScale : 0f;
    }
}
