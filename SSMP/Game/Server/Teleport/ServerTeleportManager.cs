// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using SSMP.Api.Server;
using SSMP.Game.Settings;
using SSMP.Game.World;
using SSMP.Logging;
using SSMP.Networking.Packet;
using SSMP.Networking.Packet.Data;
using SSMP.Networking.Packet.Update;
using SSMP.Networking.Server;
using SSMP.Util;

namespace SSMP.Game.Server.Teleport;

/// <summary>
/// Server-side manager for teleporting players to other players. The server knows the current scene and last known
/// position of every player; clients additionally report whether they are in an active boss arena (see
/// <see cref="PlayerStatusUpdate"/>). On a valid request the server sends a <see cref="TeleportData"/> packet to the
/// player that should be teleported, whose client performs the actual teleport and does the final local checks.
/// Contains no Unity or game code, so it works for both the in-game hosted server and the standalone server.
/// </summary>
internal class ServerTeleportManager {
    /// <summary>
    /// The server manager instance.
    /// </summary>
    private readonly ServerManager _serverManager;

    /// <summary>
    /// The net server instance for sending teleport packets.
    /// </summary>
    private readonly NetServer _netServer;

    /// <summary>
    /// The server settings.
    /// </summary>
    private readonly ServerSettings _serverSettings;

    /// <summary>
    /// Dictionary mapping player IDs to the scene name in which they reported being in an active boss arena.
    /// A player is in a boss fight if the stored scene equals their current scene.
    /// </summary>
    private readonly ConcurrentDictionary<ushort, string> _bossFightScenes = new();

    /// <summary>
    /// Counter for teleport request IDs.
    /// </summary>
    private int _requestCounter;

    public ServerTeleportManager(
        ServerManager serverManager,
        NetServer netServer,
        ServerSettings serverSettings
    ) {
        _serverManager = serverManager;
        _netServer = netServer;
        _serverSettings = serverSettings;

        _serverManager.PlayerDisconnectEvent += player => _bossFightScenes.TryRemove(player.Id, out _);
        _serverManager.ServerShutdownEvent += () => _bossFightScenes.Clear();
    }

    /// <summary>
    /// Register the packet handler for player status updates.
    /// </summary>
    /// <param name="packetManager">The packet manager to register on.</param>
    public void RegisterPacketHandlers(PacketManager packetManager) {
        packetManager.RegisterServerUpdatePacketHandler<PlayerStatusUpdate>(
            ServerUpdatePacketId.PlayerStatus,
            OnPlayerStatusUpdate
        );
    }

    /// <summary>
    /// Deregister the packet handler for player status updates.
    /// </summary>
    /// <param name="packetManager">The packet manager to deregister from.</param>
    public void DeregisterPacketHandlers(PacketManager packetManager) {
        packetManager.DeregisterServerUpdatePacketHandler(ServerUpdatePacketId.PlayerStatus);
    }

    /// <summary>
    /// Whether the given player is allowed to teleport themselves.
    /// </summary>
    /// <param name="player">The player.</param>
    /// <returns>True if the player may teleport.</returns>
    public bool MayTeleport(ServerPlayerData player) {
        // Nobody jumps to anybody while a match runs
        if (_serverManager.Worlds?.InMatch == true) return false;

        // In Steel Soul the rule of the world counts for everybody, admins too
        return player.IsAuthorized && !IsSteelSoul || _serverSettings.AllowTeleport;
    }

    private bool IsSteelSoul => _serverManager.Worlds?.Gamemode == Gamemode.SteelSoul;

    /// <summary>
    /// Whether the given scene is a memory scene, which are entered and left through the game's own sequences.
    /// </summary>
    /// <param name="sceneName">The scene name.</param>
    /// <returns>True if the scene name starts with <c>Memory_</c>.</returns>
    private static bool IsMemoryScene(string? sceneName) {
        return sceneName != null && sceneName.StartsWith("Memory_", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Raised with the scene when a player's boss fight status changed.
    /// </summary>
    public event Action<string>? BossStatusChanged;

    /// <summary>
    /// Whether the player may not join the fight in the scene (boss death mode RespawnOutside).
    /// </summary>
    public Func<ushort, string, bool>? IsLockedOut;

    /// <summary>
    /// Whether the given player reported being in an active boss arena in their current scene.
    /// </summary>
    /// <param name="player">The player.</param>
    /// <returns>True if the player is in a boss fight.</returns>
    public bool IsInBossFight(IServerPlayer player) {
        return _bossFightScenes.TryGetValue(player.Id, out var scene) &&
               scene.Length > 0 &&
               scene == player.CurrentScene;
    }

    /// <summary>
    /// Try to teleport a player to another player. Does the server-side checks and sends the teleport packet.
    /// </summary>
    /// <param name="player">The player that should be teleported.</param>
    /// <param name="target">The player to teleport to.</param>
    /// <param name="requestedBy">The name of who requested the teleport, for logging.</param>
    /// <param name="reason">The reason if the teleport was refused.</param>
    /// <returns>True if the teleport packet was sent, false otherwise.</returns>
    public bool TryTeleport(
        ServerPlayerData player,
        ServerPlayerData target,
        string requestedBy,
        [NotNullWhen(false)] out string? reason
    ) {
        reason = null;

        if (player.Id == target.Id) {
            reason = "Cannot teleport to yourself";
        } else if (_serverManager.Worlds?.InMatch == true) {
            reason = "Teleporting is off during a match";
        } else if (IsSteelSoul && !_serverSettings.AllowTeleport) {
            reason = "Teleporting is disabled in this world";
        } else if (_serverManager.Worlds?.IsCarrying(player.Id) == true) {
            reason = $"'{player.Username}' carries a cocoon";
        } else if (_serverManager.Worlds?.IsDead(player.Id) == true ||
                   _serverManager.Worlds?.IsDead(target.Id) == true) {
            reason = "The dead cannot teleport or be teleported to";
        } else if (string.IsNullOrEmpty(player.CurrentScene)) {
            reason = $"'{player.Username}' is not in a scene (loading or in a menu)";
        } else if (string.IsNullOrEmpty(target.CurrentScene) || target.Position == null) {
            reason = $"'{target.Username}' is not in a scene (loading or in a menu)";
        } else if (IsLockedOut?.Invoke(player.Id, target.CurrentScene) == true) {
            reason = "You fell in this boss fight, you can join again when it is over";
        } else if (player.CurrentScene != target.CurrentScene && IsInBossFight(target)) {
            reason = $"'{target.Username}' is in a boss fight, joining boss fights is not supported";
        } else if (player.CurrentScene != target.CurrentScene && IsMemoryScene(player.CurrentScene)) {
            reason = $"'{player.Username}' is in a memory, teleporting out of memories is not supported";
        } else if (player.CurrentScene != target.CurrentScene && IsMemoryScene(target.CurrentScene)) {
            reason = $"'{target.Username}' is in a memory, teleporting into memories is not supported";
        }

        if (reason != null) {
            TestEventLog.Log(
                "teleport_refused",
                ("player", player.Username),
                ("target", target.Username),
                ("by", requestedBy),
                ("side", "server"),
                ("reason", reason)
            );
            return false;
        }

        var requestId = (ushort) Interlocked.Increment(ref _requestCounter);
        var position = target.Position!;

        _netServer.GetUpdateManagerForClient(player.Id)?.SetPacketData(
            ClientUpdatePacketId.Teleport,
            new TeleportData {
                RequestId = requestId,
                TargetUsername = target.Username,
                SceneName = target.CurrentScene,
                Position = position
            }
        );

        Logger.Info(
            $"Teleport request {requestId}: '{player.Username}' to '{target.Username}' in {target.CurrentScene} " +
            $"({position.X}, {position.Y}), requested by '{requestedBy}'"
        );
        TestEventLog.Log(
            "teleport_request",
            ("requestId", requestId),
            ("player", player.Username),
            ("target", target.Username),
            ("by", requestedBy),
            ("to", TestEventLog.Position(target.CurrentScene, position.X, position.Y))
        );

        return true;
    }

    /// <summary>
    /// Callback for a player status update from a client.
    /// </summary>
    /// <param name="id">The ID of the player.</param>
    /// <param name="statusUpdate">The status update data.</param>
    private void OnPlayerStatusUpdate(ushort id, PlayerStatusUpdate statusUpdate) {
        if (statusUpdate.InBossFight) {
            _bossFightScenes[id] = statusUpdate.SceneName;
        } else {
            _bossFightScenes.TryRemove(id, out _);
        }

        BossStatusChanged?.Invoke(statusUpdate.SceneName);

        Logger.Debug($"Player {id} status: in boss fight = {statusUpdate.InBossFight} ({statusUpdate.SceneName})");
    }
}
