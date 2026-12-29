// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changes:
// 2026-12-29: The texts that players read come from texts.json

using SSMP.Api.Command.Server;
using SSMP.Game.Server;
using SSMP.Game.Server.Auth;
using SSMP.Util;
using SSMP.Api.Command;

namespace SSMP.Game.Command.Server;

/// <summary>
/// Command for managing authorization of users.
/// </summary>
internal class AuthorizeCommand : IServerCommand, ICommandWithDescription {
    /// <inheritdoc />
    public string Trigger => "/auth";

    /// <inheritdoc />
    public string[] Aliases => ["/deauth", "/authorize", "/deauthorize"];

    /// <inheritdoc />
    public string Description => Texts.Get("commands.authorize.description");

    /// <inheritdoc />
    public bool AuthorizedOnly => true;

    /// <summary>
    /// The authorized list instance.
    /// </summary>
    private readonly AuthKeyList _authorizedList;

    /// <summary>
    /// The server manager instance.
    /// </summary>
    private readonly ServerManager _serverManager;

    public AuthorizeCommand(AuthKeyList authorizedList, ServerManager serverManager) {
        _authorizedList = authorizedList;
        _serverManager = serverManager;
    }

    /// <inheritdoc />
    public void Execute(ICommandSender commandSender, string[] args) {
        if (args.Length < 2) {
            SendUsage(commandSender);
            return;
        }

        // Store whether the action is to authorize or whether to de-authorize
        var authAction = !args[0].Contains("deauth");
        var identifier = args[1];

        if (AuthUtil.IsValidAuthKey(identifier)) {
            if (authAction) {
                _authorizedList.Add(identifier);
                commandSender.SendMessage(Texts.Get("commands.authorize.auth_key_has_been_authorized"));
            } else {
                _authorizedList.Remove(identifier);
                commandSender.SendMessage(Texts.Get("commands.authorize.auth_key_has_been_deauthorized"));
            }
        } else {
            // Since the given argument was not a valid auth key, we try player names instead
            if (!CommandUtil.TryGetPlayerByName(_serverManager.Players, identifier, out var player)) {
                commandSender.SendMessage(Texts.Get("commands.authorize.could_not_find_player_with", ("identifier", identifier)));
                return;
            }

            var playerData = (ServerPlayerData) player;

            if (authAction) {
                _authorizedList.Add(playerData.AuthKey);
                commandSender.SendMessage(Texts.Get("commands.authorize.auth_key_of_player_has", ("player", player.Username)));
            } else {
                _authorizedList.Remove(playerData.AuthKey);
                commandSender.SendMessage(Texts.Get("commands.authorize.auth_key_of_player_has_2", ("player", player.Username)));
            }
        }
    }

    /// <summary>
    /// Sends the command usage to the given command sender.
    /// </summary>
    /// <param name="commandSender">The command sender to send to.</param>
    private void SendUsage(ICommandSender commandSender) {
        commandSender.SendMessage(Texts.Get("commands.authorize.invalid_usage", ("trigger", Trigger), ("alias", Aliases[0])));
    }
}
