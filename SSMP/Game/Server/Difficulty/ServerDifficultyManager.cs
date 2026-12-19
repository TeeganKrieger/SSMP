using System.Collections.Generic;
using System.Linq;
using SSMP.Api.Server;
using SSMP.Game.Settings;
using SSMP.Networking.Packet.Data;
using SSMP.Networking.Packet.Update;
using SSMP.Networking.Server;
using SSMP.Util;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Server.Difficulty;

/// <summary>
/// Server-side manager for per-player difficulty (assist) profiles. Profiles are persisted by authentication key and
/// sent to the corresponding client when they first enter a scene after connecting and whenever they change.
/// Contains no Unity or game code, so it works for both the in-game hosted server and the standalone server.
/// </summary>
internal class ServerDifficultyManager {
    /// <summary>
    /// The server manager instance.
    /// </summary>
    private readonly ServerManager _serverManager;

    /// <summary>
    /// The net server instance for sending profile updates.
    /// </summary>
    private readonly NetServer _netServer;

    /// <summary>
    /// The persistent store of profiles.
    /// </summary>
    private readonly DifficultyStore _store;

    /// <summary>
    /// Set of IDs of players that have received their profile since connecting.
    /// </summary>
    private readonly HashSet<ushort> _profileSent = [];

    /// <summary>
    /// Lock for <see cref="_profileSent"/>.
    /// </summary>
    private readonly object _lock = new();

    public ServerDifficultyManager(ServerManager serverManager, NetServer netServer) {
        _serverManager = serverManager;
        _netServer = netServer;
        _store = DifficultyStore.LoadFromFile();

        _serverManager.PlayerEnterSceneEvent += OnPlayerEnterScene;
        _serverManager.PlayerDisconnectEvent += OnPlayerDisconnect;
        _serverManager.ServerShutdownEvent += OnServerShutdown;
    }

    /// <summary>
    /// Get a copy of the profile for the given authentication key.
    /// </summary>
    /// <param name="authKey">The authentication key.</param>
    /// <returns>A copy of the profile.</returns>
    public DifficultyProfile GetProfile(string authKey) {
        return _store.Get(authKey);
    }

    /// <summary>
    /// Get a copy of the profile for the online player with the given ID, or null if no such player is online.
    /// </summary>
    /// <param name="id">The ID of the player.</param>
    /// <returns>A copy of the profile, or null.</returns>
    public DifficultyProfile? GetProfile(ushort id) {
        var player = FindOnlinePlayer(id);
        return player == null ? null : _store.Get(player.AuthKey);
    }

    /// <summary>
    /// Set and persist the profile for the given authentication key, and send it to the player if they are online.
    /// </summary>
    /// <param name="authKey">The authentication key of the player.</param>
    /// <param name="displayName">A name for the player used in logging.</param>
    /// <param name="profile">The new profile.</param>
    /// <param name="changedBy">A description of who changed the profile, for logging.</param>
    public void SetProfile(string authKey, string displayName, DifficultyProfile profile, string changedBy) {
        _store.Set(authKey, profile);

        Logger.Info($"Difficulty profile of '{displayName}' set by '{changedBy}': {profile.ToDisplayString()}");
        TestEventLog.Log(
            "difficulty_set",
            ("player", displayName),
            ("by", changedBy),
            ("profile", profile.ToLogObject())
        );

        var onlinePlayer = _serverManager.Players
                                         .Cast<ServerPlayerData>()
                                         .FirstOrDefault(p => p.AuthKey == authKey);
        if (onlinePlayer != null) {
            SendProfile(onlinePlayer.Id, profile);
        }
    }

    /// <summary>
    /// Callback for when a player enters a scene. Sends the player's profile the first time after connecting, since
    /// at that point the client is in-game and ready to apply it.
    /// </summary>
    /// <param name="player">The player that entered a scene.</param>
    private void OnPlayerEnterScene(IServerPlayer player) {
        lock (_lock) {
            if (!_profileSent.Add(player.Id)) {
                return;
            }
        }

        SendProfile(player.Id, _store.Get(player.AuthKey));
    }

    /// <summary>
    /// Callback for when a player disconnects, so that they receive their profile again on the next connection.
    /// </summary>
    /// <param name="player">The player that disconnected.</param>
    private void OnPlayerDisconnect(IServerPlayer player) {
        lock (_lock) {
            _profileSent.Remove(player.Id);
        }
    }

    /// <summary>
    /// Callback for when the server shuts down, which clears player data without disconnect events.
    /// </summary>
    private void OnServerShutdown() {
        lock (_lock) {
            _profileSent.Clear();
        }
    }

    /// <summary>
    /// Send the given profile to the player with the given ID.
    /// </summary>
    /// <param name="id">The ID of the player.</param>
    /// <param name="profile">The profile to send.</param>
    private void SendProfile(ushort id, DifficultyProfile profile) {
        _netServer.GetUpdateManagerForClient(id)?.SetPacketData(
            ClientUpdatePacketId.DifficultyProfile,
            new DifficultyProfileUpdate { Profile = profile.Clone() }
        );
    }

    /// <summary>
    /// Find the online player data for the given ID.
    /// </summary>
    /// <param name="id">The ID of the player.</param>
    /// <returns>The player data, or null if not found.</returns>
    private ServerPlayerData? FindOnlinePlayer(ushort id) {
        return _serverManager.Players.Cast<ServerPlayerData>().FirstOrDefault(p => p.Id == id);
    }
}
