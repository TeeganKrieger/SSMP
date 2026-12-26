// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Linq;
using SSMP.Api.Command;
using SSMP.Api.Command.Server;
using SSMP.Networking.Server;

namespace SSMP.Game.Command.Server;

/// <summary>
/// Authorized command that makes the connections bad on purpose, for tests (see <see cref="NetworkSimulator"/>).
/// </summary>
internal class NetSimCommand : IServerCommand, ICommandWithDescription {
    /// <inheritdoc />
    public string Trigger => "/netsim";

    /// <inheritdoc />
    public string[] Aliases => [];

    /// <inheritdoc />
    public string Description => "Simulate a bad connection (delay, loss), for testing.";

    /// <inheritdoc />
    public bool AuthorizedOnly => true;

    /// <inheritdoc />
    public void Execute(ICommandSender commandSender, string[] args) {
        commandSender.SendMessage(NetworkSimulator.Run(string.Join(" ", args.Skip(1))));
    }
}
