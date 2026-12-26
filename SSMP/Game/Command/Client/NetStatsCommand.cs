// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using SSMP.Api.Command;
using SSMP.Api.Command.Client;

namespace SSMP.Game.Command.Client;

/// <summary>
/// Client command that prints a summary of the network statistics of the connection and logs the test event
/// <c>net_stats</c> with <c>trigger:"command"</c>.
/// </summary>
internal class NetStatsCommand : IClientCommand, ICommandWithDescription {
    /// <inheritdoc />
    public string Trigger => "/netstats";

    /// <inheritdoc />
    public string[] Aliases => ["/net"];

    /// <inheritdoc />
    public string Description => "Show RTT, traffic and entity sync statistics of the connection.";

    /// <summary>
    /// The action that reports the statistics.
    /// </summary>
    private readonly Action<string> _reportAction;

    public NetStatsCommand(Action<string> reportAction) {
        _reportAction = reportAction;
    }

    /// <inheritdoc />
    public void Execute(string[] arguments) {
        _reportAction.Invoke("command");
    }
}
