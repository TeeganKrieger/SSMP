// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changes:
// 2026-12-29: The texts that players read come from texts.json

using SSMP.Api.Command.Server;
using SSMP.Game.Server;
using SSMP.Api.Command;
using SSMP.Util;

namespace SSMPServer.Command;

/// <summary>
/// Command to exit and shutdown the server.
/// </summary>
internal class ExitCommand : IServerCommand, ICommandWithDescription {
    /// <inheritdoc />
    public string Trigger => "/exit";

    /// <inheritdoc />
    public string[] Aliases => [];

    /// <inheritdoc />
    public string Description => Texts.Get("commands.exit.description");

    /// <inheritdoc />
    public bool AuthorizedOnly => true;

    /// <summary>
    /// The server manager instance.
    /// </summary>
    private readonly ServerManager _serverManager;

    /// <summary>
    /// Construct the exit command with the given server manager.
    /// </summary>
    /// <param name="serverManager">The server manager instance.</param>
    public ExitCommand(ServerManager serverManager) {
        _serverManager = serverManager;
    }

    /// <inheritdoc />
    public void Execute(ICommandSender commandSender, string[] arguments) {
        if (commandSender.Type == CommandSenderType.Console) {
            _serverManager.Stop();

            commandSender.SendMessage(Texts.Get("commands.exit.exiting"));
            Environment.Exit(5);

            return;
        }

        commandSender.SendMessage(Texts.Get("commands.exit.console_only"));
    }
}
