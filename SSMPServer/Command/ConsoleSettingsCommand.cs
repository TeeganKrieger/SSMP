// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changes:
// 2026-12-25: The file of the settings is not written while a world keeps them

using SSMP.Api.Command.Server;
using SSMP.Game.Command.Server;
using SSMP.Game.Server;
using SSMP.Game.Settings;

namespace SSMPServer.Command;

/// <summary>
/// The settings command for the console program.
/// </summary>
internal class ConsoleSettingsCommand : SettingsCommand {
    public ConsoleSettingsCommand(
        ServerManager serverManager,
        ServerSettings serverSettings,
        Action save
    ) : base(serverManager, serverSettings) {
        _save = save;
    }

    /// <summary>Writes the file of the settings, unless a world keeps them.</summary>
    private readonly Action _save;

    /// <inheritdoc />
    public override void Execute(ICommandSender commandSender, string[] args) {
        base.Execute(commandSender, args);

        _save();
    }
}
