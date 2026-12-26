// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using SSMP.Api.Command;
using SSMP.Api.Command.Server;
using SSMP.Game.Server.World;

namespace SSMPServer.Command;

/// <summary>
/// Command that writes the world to disk now.
/// </summary>
internal class SaveWorldCommand(ServerWorldManager worlds) : IServerCommand, ICommandWithDescription {
    /// <inheritdoc />
    public string Trigger => "/saveworld";

    /// <inheritdoc />
    public string[] Aliases => [];

    /// <inheritdoc />
    public string Description => "Write the world to disk now.";

    /// <inheritdoc />
    public bool AuthorizedOnly => true;

    /// <inheritdoc />
    public void Execute(ICommandSender commandSender, string[] arguments) {
        commandSender.SendMessage(
            worlds.SaveNow() ? "World saved" : $"The world was NOT saved: {worlds.DiskError ?? "no world is open"}"
        );
    }
}
