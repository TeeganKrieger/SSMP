// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using SSMP.Api.Command;
using SSMP.Api.Command.Client;
using SSMP.Util;

namespace SSMP.Game.Command.Client;

/// <summary>
/// Client command that reports the enemy health scaling state of the current scene to chat and the log
/// (test event <c>health_scale_state</c>).
/// </summary>
internal class EnemyHealthCommand : IClientCommand, ICommandWithDescription {
    /// <inheritdoc />
    public string Trigger => "/enemyhp";

    /// <inheritdoc />
    public string[] Aliases => ["/hpscale"];

    /// <inheritdoc />
    public string Description => Texts.Get("commands.enemy_health.description");

    /// <summary>
    /// The action that reports the state.
    /// </summary>
    private readonly Action _reportAction;

    public EnemyHealthCommand(Action reportAction) {
        _reportAction = reportAction;
    }

    /// <inheritdoc />
    public void Execute(string[] arguments) {
        _reportAction();
    }
}
