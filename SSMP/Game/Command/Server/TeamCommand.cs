// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changes:
// 2026-12-29: The texts that players read come from texts.json

using System;
using SSMP.Api.Command.Server;
using SSMP.Game.Server;
using SSMP.Api.Command;
using SSMP.Util;

namespace SSMP.Game.Command.Server;

/// <summary>
/// Command for changing the team of the player.
/// </summary>
internal class TeamCommand : IServerCommand, ICommandWithDescription {
    /// <inheritdoc />
    public string Trigger => "/team";

    /// <inheritdoc />
    public string[] Aliases => [];

    /// <inheritdoc />
    public string Description => Texts.Get("commands.team.description");

    /// <inheritdoc />
    public bool AuthorizedOnly => false;

    /// <summary>
    /// The server manager instance.
    /// </summary>
    private readonly ServerManager _serverManager;

    public TeamCommand(ServerManager serverManager) {
        _serverManager = serverManager;
    }

    /// <inheritdoc />
    public void Execute(ICommandSender commandSender, string[] arguments) {
        if (commandSender.Type == CommandSenderType.Console) {
            commandSender.SendMessage(Texts.Get("commands.team.console_cannot_change_teams"));
            return;
        }

        var sender = (PlayerCommandSender) commandSender;

        if (arguments.Length != 2) {
            sender.SendMessage(Texts.Get("commands.team.usage", ("trigger", Trigger)));
            return;
        }

        var teamName = arguments[1];
        if (!Enum.TryParse<Team>(teamName, true, out var team)) {
            sender.SendMessage(Texts.Get("commands.team.unknown_team_name", ("teamName", teamName)));
            return;
        }

        if (_serverManager.TryUpdatePlayerTeam(sender.Id, team, out var reason)) {
            sender.SendMessage(Texts.Get("commands.team.team_changed_to", ("team", team)));
        } else {
            sender.SendMessage(reason);
        }
    }
}
