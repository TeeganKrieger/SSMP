// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changes:
// 2026-12-29: The texts that players read come from texts.json

using SSMP.Api.Command.Server;
using SSMP.Game.Server;
using SSMP.Api.Command;
using SSMP.Util;

namespace SSMP.Game.Command.Server;

/// <summary>
/// Command for changing the skin of the player.
/// </summary>
internal class SkinCommand : IServerCommand, ICommandWithDescription {
    /// <inheritdoc />
    public string Trigger => "/skin";

    /// <inheritdoc />
    public string[] Aliases => [];

    /// <inheritdoc />
    public string Description => Texts.Get("commands.skin.description");

    /// <inheritdoc />
    public bool AuthorizedOnly => false;

    /// <summary>
    /// The server manager instance.
    /// </summary>
    private readonly ServerManager _serverManager;

    public SkinCommand(ServerManager serverManager) {
        _serverManager = serverManager;
    }

    /// <inheritdoc />
    public void Execute(ICommandSender commandSender, string[] arguments) {
        if (commandSender.Type == CommandSenderType.Console) {
            commandSender.SendMessage(Texts.Get("commands.skin.console_cannot_change_skins"));
            return;
        }

        var sender = (PlayerCommandSender) commandSender;

        if (arguments.Length != 2) {
            sender.SendMessage(Texts.Get("commands.skin.usage", ("trigger", Trigger)));
            return;
        }

        var skinIdArg = arguments[1];
        if (!byte.TryParse(skinIdArg, out var skinId)) {
            sender.SendMessage(Texts.Get("commands.skin.unknown_skin_id_please_provide", ("skinIdArg", skinIdArg)));
            return;
        }

        if (_serverManager.TryUpdatePlayerSkin(sender.Id, skinId, out var reason)) {
            sender.SendMessage(Texts.Get("commands.skin.skin_id_changed_to", ("skinId", skinId)));
        } else {
            sender.SendMessage(reason);
        }
    }
}
