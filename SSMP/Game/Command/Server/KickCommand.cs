// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changes:
// 2026-12-29: The texts that players read come from texts.json

using System.Linq;
using SSMP.Api.Command.Server;
using SSMP.Api.Server;
using SSMP.Game.Server;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using SSMP.Api.Command;

namespace SSMP.Game.Command.Server;

/// <summary>
/// Command for kicking users.
/// </summary>
internal class KickCommand : IServerCommand, ICommandWithDescription {
    /// <inheritdoc />
    public string Trigger => "/kick";

    /// <inheritdoc />
    public string[] Aliases => [];

    /// <inheritdoc />
    public string Description => Texts.Get("commands.kick.description");

    /// <inheritdoc />
    public bool AuthorizedOnly => true;

    /// <summary>
    /// The server manager instance.
    /// </summary>
    private readonly ServerManager _serverManager;

    public KickCommand(ServerManager serverManager) {
        _serverManager = serverManager;
    }

    /// <inheritdoc />
    public void Execute(ICommandSender commandSender, string[] args) {
        if (args.Length < 2) {
            commandSender.SendMessage(Texts.Get("commands.kick.invalid_usage", ("trigger", Trigger)));
            return;
        }

        var identifier = args[1];

        // Cast each element in the collection of players to ServerPlayerData
        var players = _serverManager.Players.Select(p => (ServerPlayerData) p).ToList();

        // Check if the identifier argument is an authentication key, which by definition means that it can't
        // be a player name or IP address
        if (AuthUtil.IsValidAuthKey(identifier)) {
            if (!CommandUtil.TryGetPlayerByAuthKey(players, identifier, out var playerWithAuthKey)) {
                commandSender.SendMessage(Texts.Get("commands.kick.could_not_find_player_with"));
                return;
            }

            commandSender.SendMessage(Texts.Get("commands.kick.player_with_auth_key_has"));
            KickPlayer(playerWithAuthKey);
            return;
        }

        // Check if a player is connected that has the same IP as the given argument
        if (CommandUtil.TryGetPlayerByIpAddress(players, identifier, out var playerWithIp)) {
            commandSender.SendMessage(Texts.Get("commands.kick.player_with_ip_has_been", ("identifier", identifier)));
            KickPlayer(playerWithIp);
            return;
        }

        // Check if a player is connected with the same name as the given argument
        if (CommandUtil.TryGetPlayerByName(_serverManager.Players, identifier, out var playerWithName)) {
            commandSender.SendMessage(Texts.Get("commands.kick.player_has_been_kicked", ("player", playerWithName.Username)));
            KickPlayer(playerWithName);
            return;
        }

        commandSender.SendMessage(Texts.Get("commands.kick.could_not_find_player_with_2", ("identifier", identifier)));
    }

    /// <summary>
    /// Disconnects the player with the given player data by kicking them.
    /// </summary>
    /// <param name="player">The server player data instance for the player.</param>
    private void KickPlayer(IServerPlayer player) {
        _serverManager.InternalDisconnectPlayer(player.Id, DisconnectReason.Kicked);
    }
}
