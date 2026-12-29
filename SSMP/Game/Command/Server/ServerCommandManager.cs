// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changes:
// 2026-12-29: The texts that players read come from texts.json

using System.Collections.Generic;
using System.Linq;
using SSMP.Api.Command.Server;
using SSMP.Util;

namespace SSMP.Game.Command.Server;

/// <summary>
/// Class that managed commands for server-side.
/// </summary>
internal class ServerCommandManager : CommandManager<IServerCommand>, IServerCommandManager {
    /// <summary>
    /// Try to process a command given the sender and the message.
    /// </summary>
    /// <param name="commandSender">The sender of the command.</param>
    /// <param name="message">A user-input string message.</param>
    /// <returns>True if the message was processed as a command, false otherwise.</returns>
    public bool ProcessCommand(ICommandSender commandSender, string message) {
        var arguments = GetArguments(message);

        if (arguments.Length == 0) {
            return false;
        }

        var commandString = arguments[0];
        if (Commands.TryGetValue(commandString, out var command)) {
            if (command.AuthorizedOnly && !commandSender.IsAuthorized) {
                commandSender.SendMessage(Texts.Get("commands.manager.you_are_not_authorized_to"));
                return true;
            }

            command.Execute(commandSender, arguments);

            return true;
        }

        return false;
    }

    /// <summary>
    /// Returns the distinct set of registered server commands (one per command, aliases collapsed).
    /// </summary>
    public IEnumerable<IServerCommand> GetRegisteredCommands() {
        return Commands.Values.Distinct();
    }
}
