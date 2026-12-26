// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Linq;
using SSMP.Game.Settings;
using SSMP.Networking.Packet;
using SSMP.Networking.Packet.Data;
using SSMP.Networking.Packet.Update;
using SSMP.Util;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Server.Difficulty;

/// <summary>
/// Server-side manager for per-player difficulty (assist) profiles, kept on the <see cref="ServerPlayerData"/> so that
/// they can be viewed with the <c>/difficulty</c> command. With a world open the profile belongs to the character and
/// comes from the world. Without one, players choose it on the client, which applies it locally and sends it here; it is
/// trusted and not persisted.
/// Contains no Unity or game code, so it works for both the in-game hosted server and the standalone server.
/// </summary>
internal class ServerDifficultyManager {
    /// <summary>
    /// The server manager instance.
    /// </summary>
    private readonly ServerManager _serverManager;

    public ServerDifficultyManager(ServerManager serverManager) {
        _serverManager = serverManager;
    }

    /// <summary>The world says which difficulty counts for a player.</summary>
    public void Set(ushort id, DifficultyProfile profile) {
        var player = _serverManager.Players.Cast<ServerPlayerData>().FirstOrDefault(p => p.Id == id);
        if (player == null) return;

        player.HasReceivedDifficulty = true;
        player.Difficulty = profile;
        TestEventLog.Log(
            "difficulty_synced",
            ("player", player.Username), ("id", id), ("profile", profile.ToLogObject())
        );
    }

    /// <summary>
    /// Register the packet handler for difficulty profiles sent by clients.
    /// </summary>
    /// <param name="packetManager">The packet manager to register on.</param>
    public void RegisterPacketHandlers(PacketManager packetManager) {
        packetManager.RegisterServerUpdatePacketHandler<DifficultyProfileUpdate>(
            ServerUpdatePacketId.DifficultyProfile,
            OnDifficultyProfileUpdate
        );
    }

    /// <summary>
    /// Deregister the packet handler for difficulty profiles sent by clients.
    /// </summary>
    /// <param name="packetManager">The packet manager to deregister from.</param>
    public void DeregisterPacketHandlers(PacketManager packetManager) {
        packetManager.DeregisterServerUpdatePacketHandler(ServerUpdatePacketId.DifficultyProfile);
    }

    /// <summary>
    /// Find the online player with the given username (case-insensitive).
    /// </summary>
    /// <param name="username">The username.</param>
    /// <returns>The player data, or null if no such player is online.</returns>
    public ServerPlayerData? FindPlayer(string username) {
        return _serverManager.Players
                             .Cast<ServerPlayerData>()
                             .FirstOrDefault(p => p.Username.Equals(
                                     username,
                                     System.StringComparison.InvariantCultureIgnoreCase
                                 )
                             );
    }

    /// <summary>
    /// Callback for when a client sends its difficulty profile.
    /// </summary>
    /// <param name="id">The ID of the player.</param>
    /// <param name="update">The packet data with the profile.</param>
    private void OnDifficultyProfileUpdate(ushort id, DifficultyProfileUpdate update) {
        var player = _serverManager.Players.Cast<ServerPlayerData>().FirstOrDefault(p => p.Id == id);
        if (player == null) {
            Logger.Debug($"Received difficulty profile from unknown player ID {id}");
            return;
        }

        // It belongs to the character then
        if (_serverManager.Worlds.IsOpen) return;

        // Values are already clamped on read, Sanitize also limits the preset name
        var profile = update.Profile;
        profile.Sanitize();

        // The client only sends its profile on connect and when it changed, so an identical profile is a duplicate
        // delivery of the same update (e.g. reliable data that was resent after a delayed acknowledgement)
        if (player.HasReceivedDifficulty && profile.Equals(player.Difficulty)) {
            Logger.Debug($"Ignoring duplicate difficulty profile of '{player.Username}'");
            return;
        }

        player.HasReceivedDifficulty = true;
        player.Difficulty = profile;

        Logger.Info($"Received difficulty profile of '{player.Username}': {profile.ToDisplayString()}");
        TestEventLog.Log(
            "difficulty_synced",
            ("player", player.Username),
            ("id", id),
            ("profile", profile.ToLogObject())
        );
    }
}
