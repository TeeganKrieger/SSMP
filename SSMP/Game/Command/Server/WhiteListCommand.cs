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
/// Command for managing the white-list.
/// </summary>
internal class WhiteListCommand : IServerCommand, ICommandWithDescription {
    /// <inheritdoc />
    public string Trigger => "/whitelist";

    /// <inheritdoc />
    public string[] Aliases => [];

    /// <inheritdoc />
    public string Description => Texts.Get("commands.white_list.description");

    /// <inheritdoc />
    public bool AuthorizedOnly => true;

    /// <summary>
    /// The white-list instance.
    /// </summary>
    private readonly WhiteList _whiteList;

    /// <summary>
    /// The server manager instance.
    /// </summary>
    private readonly ServerManager _serverManager;

    public WhiteListCommand(WhiteList whiteList, ServerManager serverManager) {
        _whiteList = whiteList;
        _serverManager = serverManager;
    }

    /// <inheritdoc />
    public void Execute(ICommandSender commandSender, string[] args) {
        if (args.Length < 2) {
            SendUsage(commandSender);
            return;
        }

        var action = args[1].ToLower();

        if (action == "on") {
            if (_whiteList.IsEnabled) {
                commandSender.SendMessage(Texts.Get("commands.white_list.whitelist_was_already_enabled"));
                return;
            }

            _whiteList.IsEnabled = true;
            commandSender.SendMessage(Texts.Get("commands.white_list.whitelist_has_been_enabled"));
        } else if (action == "off") {
            if (!_whiteList.IsEnabled) {
                commandSender.SendMessage(Texts.Get("commands.white_list.whitelist_was_already_disabled"));
                return;
            }

            _whiteList.IsEnabled = false;
            commandSender.SendMessage(Texts.Get("commands.white_list.whitelist_has_been_disabled"));
        } else if (action == "add" || action == "remove") {
            if (args.Length < 3) {
                commandSender.SendMessage(Texts.Get("commands.white_list.invalid_usage", ("trigger", Trigger)));
                return;
            }

            // Store whether the action is to add or whether to remove
            var addAction = action == "add";

            var identifier = args[2];
            if (AuthUtil.IsValidAuthKey(identifier)) {
                if (addAction) {
                    _whiteList.Add(identifier);
                    commandSender.SendMessage(Texts.Get("commands.white_list.auth_key_has_been_added"));
                } else {
                    _whiteList.Remove(identifier);
                    commandSender.SendMessage(Texts.Get("commands.white_list.auth_key_has_been_removed"));
                }
            } else {
                // Since the given argument was not a valid auth key, we try player names instead
                if (!CommandUtil.TryGetPlayerByName(_serverManager.Players, identifier, out var player)) {
                    if (addAction) {
                        _whiteList.AddPreList(identifier);
                        commandSender.SendMessage(
                            Texts.Get("commands.white_list.added_player_name_to_pre", ("identifier", identifier)));
                    } else {
                        _whiteList.RemovePreList(identifier);
                        commandSender.SendMessage(
                            Texts.Get("commands.white_list.removed_player_name_from_pre", ("identifier", identifier)));
                    }

                    return;
                }

                var playerData = (ServerPlayerData) player;

                if (addAction) {
                    _whiteList.Add(playerData.AuthKey);
                    commandSender.SendMessage(
                        Texts.Get("commands.white_list.auth_key_of_player_has", ("player", player.Username)));
                } else {
                    _whiteList.Remove(playerData.AuthKey);
                    commandSender.SendMessage(
                        Texts.Get("commands.white_list.auth_key_of_player_has_2", ("player", player.Username)));
                }
            }
        } else if (action == "prelist") {
            commandSender.SendMessage(Texts.Get("commands.white_list.pre_listed_player_names", ("names", _whiteList.GetPreListed())));
        } else if (action == "clear") {
            if (args.Length < 3) {
                _whiteList.Clear();
                commandSender.SendMessage(Texts.Get("commands.white_list.cleared_whitelist"));
                return;
            }

            if (args[2] == "prelist") {
                _whiteList.ClearPreList();
                commandSender.SendMessage(Texts.Get("commands.white_list.clear_pre_list_of_whitelist"));
            } else {
                commandSender.SendMessage(Texts.Get("commands.white_list.invalid_usage_clear_prelist_to", ("trigger", Trigger)));
            }
        } else {
            SendUsage(commandSender);
        }
    }

    /// <summary>
    /// Send the general command usage to the given command sender.
    /// </summary>
    /// <param name="commandSender">The command sender to send to.</param>
    private void SendUsage(ICommandSender commandSender) {
        commandSender.SendMessage(Texts.Get("commands.white_list.invalid_usage_arguments", ("trigger", Trigger)));
    }
}
