// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changes:
// 2026-12-18: Claims an instance slot so several game copies use separate settings
// 2026-12-19: Local server stops when the host's client leaves; each quit step is guarded
// 2026-12-25: The server runs on a copy of the mod's server settings

using System.IO;
using SSMP.Game.Client;
using SSMP.Game.Server;
using SSMP.Game.Settings;
using SSMP.Networking.Client;
using SSMP.Networking.Packet;
using SSMP.Networking.Server;
using SSMP.Ui;
using SSMP.Ui.Resources;
using SSMP.Util;

namespace SSMP.Game;

/// <summary>
/// Instantiates all necessary classes to start multiplayer activities.
/// </summary>
internal class GameManager {
    /// <summary>
    /// The UI manager instance for the mod.
    /// </summary>
    private readonly UiManager _uiManager;

    /// <summary>
    /// The client manager instance for the mod.
    /// </summary>
    private readonly ClientManager _clientManager;

    /// <summary>
    /// The server manager instance for the mod.
    /// </summary>
    private readonly ModServerManager _serverManager;
    
    /// <summary>
    /// Constructs this GameManager instance by instantiating all other necessary classes.
    /// </summary>
    public GameManager() {
        // Claim the per-process instance slot first, since it determines which settings file is used
        InstanceSlot.Initialize();
        var modSettings = ModSettings.Load();
        TestEventLog.Log(
            "ssmp_instance",
            ("slot", InstanceSlot.Slot),
            ("source", InstanceSlot.Source),
            ("settingsFile", Path.Combine(FileUtil.GetConfigPath(), InstanceSlot.SettingsFileName)),
            ("createdFromDefault", modSettings.CreatedFromDefaultInstance)
        );

        var packetManager = new PacketManager();

        var netClient = new NetClient(packetManager);
        var netServer = new NetServer(packetManager);

        var clientServerSettings = new ServerSettings();
        if (modSettings.ServerSettings == null) {
            modSettings.ServerSettings = new ServerSettings();
        }
        // A copy: an opened world sets the running settings, the mod settings keep the player's own
        var serverServerSettings = modSettings.ServerSettings.GetCopy();

        _uiManager = new UiManager(
            modSettings,
            netClient
        );

        _serverManager = new ModServerManager(
            netServer,
            packetManager,
            serverServerSettings,
            _uiManager,
            modSettings
        );

        _clientManager = new ClientManager(
            netClient,
            packetManager,
            _uiManager,
            clientServerSettings,
            modSettings
        );

        // Stop a locally hosted server whenever the local client leaves the session and the game is back at the
        // main menu, so that no orphaned server keeps running with remote players connected
        _clientManager.DisconnectEvent += () => _serverManager.OnLocalClientDisconnected(
            () => netClient.ConnectionStatus != ClientConnectionStatus.NotConnected,
            () => _clientManager.IsRejoining
        );
    }

    /// <summary>
    /// Initialize all the managers and static utilities.
    /// </summary>
    public void Initialize() {
        ThreadUtil.Instantiate();

        TextureManager.LoadTextures();

        // Initialize Steam if available
        if (SteamManager.Initialize()) {
            // Hook lobby cleanup to UI's stop request (explicit user action), NOT ServerShutdownEvent
            // ServerShutdownEvent fires on server restarts too, which would prematurely clean up lobbies
            _uiManager.RequestServerStopHostEvent += () => {
                SteamManager.LeaveLobby();
                // Also close MMS lobby registration if any (for public Steam lobbies)
                _uiManager.ConnectInterface.MmsClient.CloseLobby();
            };
        }

        _uiManager.Initialize();
        _serverManager.Initialize();
        _clientManager.Initialize(_serverManager);
    }

    /// <summary>
    /// Shuts down the game manager and all its subsystems.
    /// </summary>
    public void Shutdown() {
        Logging.Logger.Info("GameManager: Shutting down...");

        // Every step is guarded, since an exception in the quit handler must never abort the remaining cleanup.
        // Only network resources are released; Unity-side cleanup is skipped because the game is being torn down.

        // Stop client first to disconnect from any server
        RunShutdownStep("disconnect client", _clientManager.DisconnectForQuit);

        // Stop server if hosting (remote players receive a shutdown disconnect)
        RunShutdownStep("stop server", _serverManager.Stop);

        // Clean up Steam if initialized
        RunShutdownStep("shut down Steam", () => {
            if (SteamManager.IsInitialized) {
                SteamManager.Shutdown();
            }
        });

        RunShutdownStep("release instance slot", InstanceSlot.Release);
    }

    /// <summary>
    /// Run a shutdown step, logging instead of throwing on failure.
    /// </summary>
    /// <param name="name">The name of the step for logging.</param>
    /// <param name="step">The step.</param>
    private static void RunShutdownStep(string name, System.Action step) {
        try {
            step();
        } catch (System.Exception e) {
            Logging.Logger.Warn($"GameManager: could not {name} on shutdown: {e.GetType().Name}: {e.Message}");
        }
    }
}
