// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using SSMP.Api.Command;
using SSMP.Api.Command.Client;
using SSMP.Game.Client.Teleport;

namespace SSMP.Game.Command.Client;

/// <summary>
/// Client command that sends the local player back to their last bench without a death, see
/// <see cref="ClientReturnManager"/>. <c>/return force</c> skips the boss fight and cutscene checks.
/// </summary>
internal class ReturnCommand : IClientCommand, ICommandWithDescription {
    /// <inheritdoc />
    public string Trigger => "/return";

    /// <inheritdoc />
    public string[] Aliases => ["/home"];

    /// <inheritdoc />
    public string Description => "Go back to your last bench when stuck (/return force skips the safety checks).";

    private readonly ClientReturnManager _returnManager;

    public ReturnCommand(ClientReturnManager returnManager) {
        _returnManager = returnManager;
    }

    /// <inheritdoc />
    public void Execute(string[] arguments) {
        var force = arguments.Length > 1 && arguments[1].Equals("force", StringComparison.OrdinalIgnoreCase);
        _returnManager.Execute(force);
    }
}
