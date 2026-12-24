using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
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
        _settingsCommand = new SettingsCommand(this, InternalServerSettings);
        NetworkSimulator.IsHostPlayer = id => Players.Any(p => p.Id == id && p.AuthKey == _modSettings.AuthKey);
    }

    /// <inheritdoc />
    protected override bool IsHostPlayer(ServerPlayerData playerData) => playerData.AuthKey == _modSettings.AuthKey;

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
        SaveManager.HostWorldSeedNeeded += SeedWorldFromHost;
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
    public void OnLocalClientDisconnected(Func<bool> isClientConnected) {
        if (!NetServer.IsStarted) {
            return;
        }

        if (_orphanStopCoroutine != null) {
            MonoBehaviourUtil.Instance.StopCoroutine(_orphanStopCoroutine);
        }

        Logger.Info("Local client left the session while hosting, stopping the server once at the main menu");
        _orphanStopCoroutine = MonoBehaviourUtil.Instance.StartCoroutine(StopWhenAtMainMenu(isClientConnected));
    }

    /// <summary>
    /// Wait until the game is at the main menu and stop the local server, unless the local client connected again.
    /// </summary>
    private IEnumerator StopWhenAtMainMenu(Func<bool> isClientConnected) {
        yield return new WaitUntil(() => {
            var gameManager = global::GameManager.SilentInstance;
            return gameManager == null || gameManager.GameState == GlobalEnums.GameState.MAIN_MENU;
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
    /// Overwrite the server's world store with the values of the host's live save (the host is the source of truth,
    /// stale values from before the save was loaded or from tests are replaced) and send changed values to the
    /// remote players. Logs <c>world_seeded_from_host</c>.
    /// </summary>
    private void SeedWorldFromHost() {
        if (!NetServer.IsStarted || !_modSettings.FullSynchronisation) {
            return;
        }

        NoteHostWorld();
        var current = SaveManager.GetCurrentSaveData(true, out var semiIndices);
        var changedIndices = new List<ushort>();
        foreach (var (index, value) in current) {
            if (!ServerSaveData.GlobalSaveData.TryGetValue(index, out var old) || !old.SequenceEqual(value)) {
                changedIndices.Add(index);
            }

            ServerSaveData.GlobalSaveData[index] = value;
        }

        // The host's live save decides which of the values it has are semi-persistent
        foreach (var index in current.Keys) {
            if (semiIndices.Contains(index)) {
                ServerSaveData.SemiPersistentIndices.Add(index);
            } else {
                ServerSaveData.SemiPersistentIndices.Remove(index);
            }
        }

        foreach (var player in Players) {
            if (player.AuthKey == _modSettings.AuthKey) {
                continue;
            }

            var updateManager = NetServer.GetUpdateManagerForClient(player.Id);
            foreach (var index in changedIndices) {
                updateManager?.SetSaveUpdate(index, current[index], semiIndices.Contains(index));
            }
        }

        var fastTravelIndex = SaveDataMapping.Instance.PlayerDataIndices.TryGetValue("DiscoveredLocations", out var ftIndex)
            ? (int) ftIndex
            : -1;
        TestEventLog.Log(
            "fast_travel_state",
            ("stage", "host_seeded"),
            ("index", fastTravelIndex),
            ("inValues", fastTravelIndex >= 0 && current.ContainsKey((ushort) fastTravelIndex)),
            ("hostLocations",
                fastTravelIndex >= 0 && current.TryGetValue((ushort) fastTravelIndex, out var ftValue)
                    ? SSMP.Util.FastTravelJson.Count(ftValue)
                    : -1)
        );
        TestEventLog.Log("world_seeded_from_host", ("count", current.Count), ("changed", changedIndices.Count));
    }

    /// <summary>
    /// The world of a hosting player is their save: the same ID whenever they host that slot again.
    /// </summary>
    private void NoteHostWorld() {
        var gameManager = global::GameManager.instance;
        if (gameManager == null) return;

        using var hash = SHA256.Create();
        WorldId = hash.ComputeHash(Encoding.UTF8.GetBytes($"{_modSettings.AuthKey}/{gameManager.profileID}"))
                      .Take(16)
                      .ToArray();
    }

    /// <summary>
    /// Callback method for when the UI requests the server to be started as a host.
    /// </summary>
    /// <param name="port">The port to start the server on.</param>
    /// <param name="fullSynchronisation">Whether full synchronisation is enabled.</param>
    /// <param name="transportType">The type of transport to use.</param>
    private void OnRequestServerStartHost(int port, bool fullSynchronisation, TransportType transportType) {
        if (fullSynchronisation) {
            // Get the global save data from the save manager, which obtains the global save data from the loaded
            // save file that the user selected
            NoteHostWorld();
            ServerSaveData.GlobalSaveData = SaveManager.GetCurrentSaveData(true, out var semiIndices);
            ServerSaveData.SemiPersistentIndices = semiIndices;

            // Personal data is never stored by the server any more (every player has their own save), so the
            // per-player data of the old <config>/user<slot>.modsav is ignored (decision D6), and not rewritten
            ServerSaveData.PlayerSaveData = new Dictionary<string, Dictionary<ushort, byte[]>>();
            LogLegacyModSaveIgnored(global::GameManager.instance.profileID);
        }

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

    /// <summary>
    /// Get the path of the file that stores the remote players' save data for the given save slot.
    /// </summary>
    /// <param name="saveSlot">The save slot index.</param>
    /// <returns>The path of the file.</returns>
    private static string GetModSavePath(int saveSlot) {
        return Path.Combine(FileUtil.GetConfigPath(), $"user{saveSlot}.modsav");
    }

    /// <summary>
    /// Log the test event <c>legacy_modsav_ignored</c> once per server start if an old <c>user&lt;slot&gt;.modsav</c>
    /// with per-player data exists. The file is neither read into the server nor changed or deleted.
    /// </summary>
    /// <param name="saveSlot">The save slot of the hosted save.</param>
    private static void LogLegacyModSaveIgnored(int saveSlot) {
        var path = GetModSavePath(saveSlot);
        if (!File.Exists(path)) {
            return;
        }

        var players = -1;
        try {
            var parsed = JObject.Parse(File.ReadAllText(path));
            players = (parsed["playerSaveData"] as JObject)?.Count ?? 0;
        } catch (Exception e) {
            Logger.Debug($"Could not count the players of the legacy mod save: {e.Message}");
        }

        Logger.Info($"Ignoring legacy remote player save data in {path}");
        TestEventLog.Log("legacy_modsav_ignored", ("slot", saveSlot), ("players", players), ("path", path));
    }
}
