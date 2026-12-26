// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Work dated 2026-12-16 or earlier comes from the original project's entity-sync branch.
// Changes:
// 2026-11-15 to 2026-12-24: Removed the old commented-out save data code
// 2026-12-19: Stop the hosted server once at the main menu after the hosting player left the session
// 2026-12-22 to 2026-12-24: Tell the server and the network simulator which player is the host
// 2026-12-23 to 2026-12-24: Keep the shared history per save or world, with play time and cleared slots
// 2026-12-24: Save the mod settings on every server settings change
// 2026-12-25: A world's settings stay out of the host's own ones

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SSMP.Game.Command.Server;
using SSMP.Game.Settings;
using SSMP.Networking.Packet;
using SSMP.Networking.Server;
using SSMP.Networking.Transport.Common;
using SSMP.Networking.Transport.HolePunch;
using SSMP.Networking.Transport.SteamP2P;
using SSMP.Networking.Transport.UDP;
using SSMP.Game.Server.Save;
using SSMP.Game.Client.History;
using SSMP.Game.Client.Save;
using SSMP.Hooks;
using SSMP.Logging;
using SSMP.Ui;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Server;

/// <summary>
/// Specialization of <see cref="ServerManager"/> that adds handlers for the mod specific things.
/// </summary>
internal class ModServerManager : ServerManager {
    /// <summary>
    /// The UiManager instance for registering events for starting and stopping a server.
    /// </summary>
    private readonly UiManager _uiManager;

    /// <summary>
    /// The mod settings instance for retrieving the auth key of the local player to set player save data when
    /// hosting a server.
    /// </summary>
    private readonly ModSettings _modSettings;

    /// <summary>
    /// The settings command.
    /// </summary>
    private readonly SettingsCommand _settingsCommand;

    /// <summary>
    /// The coroutine that waits for the main menu to stop the local server after the local client left, or null.
    /// </summary>
    private Coroutine? _orphanStopCoroutine;

    public ModServerManager(
        NetServer netServer,
        PacketManager packetManager,
        ServerSettings serverSettings,
        UiManager uiManager,
        ModSettings modSettings
    ) : base(netServer, packetManager, serverSettings) {
        _uiManager = uiManager;
        _modSettings = modSettings;
        // The running settings are a copy, so that a world's are never written into the mod settings
        DefaultSettings = modSettings.ServerSettings;
        _settingsCommand = new SettingsCommand(this, InternalServerSettings);
        NetworkSimulator.IsHostPlayer = id => Players.Any(p => p.Id == id && p.AuthKey == _modSettings.AuthKey);
    }

    /// <inheritdoc />
    protected override bool IsHostPlayer(ServerPlayerData playerData) => playerData.AuthKey == _modSettings.AuthKey;

    /// <inheritdoc />
    protected override bool HasHostPlayer => true;

    /// <inheritdoc />
    public override void Initialize() {
        base.Initialize();

        // Start addon loading, since all addons that are also mods should be registered during the Awake phase of
        // their MonoBehaviour
        AddonManager.LoadAddons();

        // Register handlers for UI events
        _uiManager.RequestServerStartHostEvent += (_, port, _, transportType, _) =>
            OnRequestServerStartHost(port, _modSettings.FullSynchronisation, transportType);
        _uiManager.RequestServerStopHostEvent += Stop;
        WatchSaveForHistory();
        PlayerConnectEvent += _ => UpdateMatchmakingRemotePlayerCount();
        PlayerDisconnectEvent += _ => UpdateMatchmakingRemotePlayerCount();
        ServerShutdownEvent += () => UpdateMatchmakingRemotePlayerCount(0);

        // Register application quit handler
        // ModHooks.ApplicationQuitHook += Stop;
    }

    /// <summary>
    /// Callback for when the local client left the session for any reason (timeout, kick, ban, shutdown, session
    /// replaced, error or a normal disconnect). If this game hosts a server, the server is stopped once the game is
    /// back at the main menu (after the game's own return-to-menu save, so that remote players' save data is still
    /// written), the same as when quitting to the menu normally. Remote players receive a shutdown disconnect.
    /// </summary>
    /// <param name="isClientConnected">Function that returns whether the local client is connected (again).</param>
    /// <param name="isRejoining">Function that returns whether the client is about to join this server again, which
    /// takes it through the main menu.</param>
    public void OnLocalClientDisconnected(Func<bool> isClientConnected, Func<bool> isRejoining) {
        if (!NetServer.IsStarted) {
            return;
        }

        if (_orphanStopCoroutine != null) {
            MonoBehaviourUtil.Instance.StopCoroutine(_orphanStopCoroutine);
        }

        Logger.Info("Local client left the session while hosting, stopping the server once at the main menu");
        _orphanStopCoroutine = MonoBehaviourUtil.Instance.StartCoroutine(
            StopWhenAtMainMenu(isClientConnected, isRejoining)
        );
    }

    /// <summary>
    /// Wait until the game is at the main menu and stop the local server, unless the local client connected again.
    /// </summary>
    private IEnumerator StopWhenAtMainMenu(Func<bool> isClientConnected, Func<bool> isRejoining) {
        yield return new WaitUntil(() => {
            var gameManager = global::GameManager.SilentInstance;
            return !isRejoining() &&
                   (gameManager == null || gameManager.GameState == GlobalEnums.GameState.MAIN_MENU);
        });

        _orphanStopCoroutine = null;

        if (!NetServer.IsStarted || isClientConnected()) {
            yield break;
        }

        var remotePlayers = Players.Count(player => player.AuthKey != _modSettings.AuthKey);
        Logger.Info($"Stopping the local server, local client left the session ({remotePlayers} remote player(s))");
        TestEventLog.Log(
            "local_server_stopped",
            ("reason", "local_client_left"),
            ("remotePlayers", remotePlayers)
        );

        _uiManager.RequestServerStop();
    }

    /// <summary>
    /// Callback method for when the UI requests the server to be started as a host.
    /// </summary>
    /// <param name="port">The port to start the server on.</param>
    /// <param name="fullSynchronisation">Whether full synchronisation is enabled.</param>
    /// <param name="transportType">The type of transport to use.</param>
    private void OnRequestServerStartHost(int port, bool fullSynchronisation, TransportType transportType) {
        IEncryptedTransportServer transportServer = transportType switch {
            TransportType.Udp => new UdpEncryptedTransportServer(),
            TransportType.Steam => new SteamEncryptedTransportServer(),
            TransportType.HolePunch => CreateHolePunchServer(),
            _ => throw new ArgumentOutOfRangeException(nameof(transportType), transportType, null)
        };

        Start(port, fullSynchronisation, transportServer);
        UpdateMatchmakingRemotePlayerCount();
    }

    /// <summary>
    /// Creates a HolePunch server with the MmsClient for lobby cleanup on shutdown.
    /// </summary>
    private HolePunchEncryptedTransportServer CreateHolePunchServer() {
        return new HolePunchEncryptedTransportServer(_uiManager.ConnectInterface.MmsClient);
    }

    /// <inheritdoc />
    protected override string? GetHistoryPath() {
        if (Worlds.IsOpen && MultiplayerSaveLocation.DefaultSaveDirPath is { } saves) {
            return HistoryPaths.WorldFolder(Path.Combine(Client.World.WorldSession.StoreRoot(saves), Worlds.Folder));
        }

        var gameManager = global::GameManager.instance;
        return gameManager == null || gameManager.profileID <= 0 ? null : HistoryPaths.World(gameManager.profileID);
    }

    /// <summary>
    /// Keep the history informed about the hosted save: its play time and whether its slot got a new character.
    /// </summary>
    private void WatchSaveForHistory() {
        var playTime = 0f;
        MonoBehaviourUtil.Instance.OnUpdateEvent += () => {
            var gameManager = global::GameManager.SilentInstance;
            var pd = PlayerData.instance;
            if (gameManager != null && pd != null) playTime = Mathf.Max(pd.playTime, gameManager.PlayTime);
        };
        History.PlayTime = () => playTime;
        HistoryPaths.SlotCleared += History.Clear;
    }

    /// <inheritdoc />
    public override void OnUpdateServerSettings() {
        base.OnUpdateServerSettings();

        // Not only on quitting the game: a change from the menu or /set must survive a crash too
        ThreadUtil.RunActionOnMainThread(() => _modSettings.Save());
    }

    /// <inheritdoc />
    protected override void RegisterCommands() {
        base.RegisterCommands();

        CommandManager.RegisterCommand(_settingsCommand);
    }

    /// <inheritdoc />
    protected override void DeregisterCommands() {
        base.DeregisterCommands();

        CommandManager.DeregisterCommand(_settingsCommand);
    }

    /// <summary>
    /// Pushes the current remote-player count to MMS heartbeat state.
    /// </summary>
    /// <param name="count">The number of players to set in the update, or -1 if the number needs to be retrieved
    /// from the server.</param>
    private void UpdateMatchmakingRemotePlayerCount(int count = -1) {
        if (count != -1) {
            _uiManager.ConnectInterface.MmsClient.SetConnectedPlayers(count);
            return;
        }

        var hostAuthKey = _modSettings.AuthKey;
        var remotePlayerCount = hostAuthKey == null
            ? 0
            : Players.Count(player => player.AuthKey != hostAuthKey);
        _uiManager.ConnectInterface.MmsClient.SetConnectedPlayers(remotePlayerCount);
    }
}
