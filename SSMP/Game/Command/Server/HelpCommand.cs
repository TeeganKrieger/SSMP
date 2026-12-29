// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changes:
// 2026-12-29: The texts that players read come from texts.json

using System.Collections.Generic;
using System.Linq;
using SSMP.Api.Command;
using SSMP.Api.Command.Server;
using SSMP.Game.Server;
using SSMP.Util;

namespace SSMP.Game.Command.Server;

/// <summary>
/// Lists available server commands for the sender.
/// </summary>
internal class HelpCommand : IServerCommand, ICommandWithDescription {
    /// <inheritdoc />
    public string Trigger => "/help";

    /// <inheritdoc />
    public string[] Aliases => ["/commands", "/?"];

    /// <inheritdoc />
    public string Description => Texts.Get("commands.help.description");

    /// <inheritdoc />
    public bool AuthorizedOnly => false;

    private readonly ServerManager _serverManager;

    public HelpCommand(ServerManager serverManager) {
        _serverManager = serverManager;
    }

    /// <inheritdoc />
    public void Execute(ICommandSender commandSender, string[] arguments) {
        var commands = GetAvailableCommands(commandSender);

        if (commands.Count == 0) {
            commandSender.SendMessage(Texts.Get("commands.help.no_commands_available"));
            return;
        }

        SendCommandList(commandSender, commands);
    }

    private List<IServerCommand> GetAvailableCommands(ICommandSender sender) {
        return _serverManager
            .GetRegisteredCommands()
            .Where(cmd => sender.IsAuthorized || !cmd.AuthorizedOnly)
            .OrderBy(cmd => cmd.Trigger)
            .ToList();
    }

    private static void SendCommandList(ICommandSender sender, List<IServerCommand> commands) {
        sender.SendMessage(Texts.Get("commands.help.available_commands", ("count", commands.Count)));

        foreach (var command in commands) {
            var description = GetCommandDescription(command);
            var line = string.IsNullOrEmpty(description)
                ? $"&a - &b{command.Trigger}"
                : $"&a - &b{command.Trigger}&8 : &7{description}";
            
            sender.SendMessage(line);
        }
    }

    private static string GetCommandDescription(IServerCommand command) {
        return (command as ICommandWithDescription)?.Description ?? string.Empty;
    }
}
