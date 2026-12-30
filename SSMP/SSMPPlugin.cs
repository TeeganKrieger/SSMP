// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changes:
// 2026-12-19: Made quitting robust: releases time controls, logs the quit and catches shutdown errors
// 2026-12-21: Starts the stalled clock watch and the FSM loop diagnostics
// 2026-12-27: Starts the throttle of the hero search on the title screen
// 2026-12-29: The texts that players read come from texts.json
// 2026-12-29: Own plugin ID, does not load beside the original mod

using BepInEx;
using SSMP.Hooks;
using SSMP.Logging;
using SSMP.Util;

namespace SSMP;

/// <summary>
/// BepInEx Plugin class for SSMP.
/// </summary>
[BepInAutoPlugin(id: "ssmp_resynced", name: "SSMP-Resynced")]
[BepInIncompatibility(Api.Addon.AddonCheck.OriginalId)]
public partial class SSMPPlugin : BaseUnityPlugin {
    /// <summary>
    /// The game manager instance for the mod.
    /// </summary>
    private Game.GameManager? _gameManager;

    /// <summary>
    /// Plugin constructor that initializes the static classes with hooks.
    /// </summary>
    public SSMPPlugin() {
        Logging.Logger.AddLogger(new BepInExLogger());
        // Here, so that an own texts.json is read and complained about at the start
        Texts.Reload();

        EventHooks.Initialize();
        CustomHooks.Initialize();
        TimeControlGuard.Initialize();
    }

    private void Awake() {
        Logging.Logger.Info($"Plugin {Name} ({Id}) has loaded!");

        // Register the event to initialize SSMP once we enter the main menu.
        EventHooks.UIManagerUIGoToMainMenu += Initialize;
    }

    /// <summary>
    /// Initializes the mod by initializing the <see cref="GameManager"/>.
    /// </summary>
    private void Initialize() {
        Logging.Logger.Info("Initializing SSMP");

        EventHooks.UIManagerUIGoToMainMenu -= Initialize;

        // Add the MonoBehaviourUtil to the game object associated with this plugin
        gameObject.AddComponent<MonoBehaviourUtil>();
        TimeControlGuard.InstallStallWatch();
        HeroSearchThrottle.Initialize();
        Fsm.FsmLoopDiagnostics.Initialize();

        _gameManager = new Game.GameManager();
        _gameManager.Initialize();
    }

    /// <summary>
    /// Called by Unity when the application quits. Disconnects and stops networking; never throws.
    /// </summary>
    private void OnApplicationQuit() {
        try {
            TestEventLog.Log("app_quit", ("initialized", _gameManager != null));
        } catch (System.Exception) {
            // Logging must not prevent the shutdown
        }

        // Release the game's remaining time controls on the main thread, since their finalizers would otherwise
        // set Time.timeScale from the finalizer thread during shutdown and crash the player
        TimeControlGuard.ReleaseAllOnQuit();

        try {
            _gameManager?.Shutdown();
        } catch (System.Exception e) {
            Logging.Logger.Warn($"Error during shutdown: {e}");
        }
    }
}
