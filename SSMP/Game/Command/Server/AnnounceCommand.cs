// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changes:
// 2026-12-29: The texts that players read come from texts.json

using System.Collections.Concurrent;
using SSMP.Api.Command;
using SSMP.Api.Command.Server;
using SSMP.Game.Server;
using SSMP.Networking.Server;
using SSMP.Util;

namespace SSMP.Game.Command.Server;

/// <summary>
/// Command for announcing messages to all connected players.
/// </summary>
internal class AnnounceCommand : IServerCommand, ICommandWithDescription {
    /// <inheritdoc />
    public string Trigger => "/announce";

    /// <inheritdoc />
    public string[] Aliases => [];
    
    /// <inheritdoc />
    public string Description => Texts.Get("commands.announce.description");

    /// <inheritdoc />
    public bool AuthorizedOnly => true;

    /// <summary>
    /// A reference to the server player data dictionary.
    /// </summary>
    private readonly ConcurrentDictionary<ushort, ServerPlayerData> _playerData;

    /// <summary>
    /// The net server instance.
    /// </summary>
    private readonly NetServer _netServer;

    public AnnounceCommand(ConcurrentDictionary<ushort, ServerPlayerData> playerData, NetServer netServer) {
        _playerData = playerData;
        _netServer = netServer;
    }

    /// <inheritdoc />
    public void Execute(ICommandSender commandSender, string[] args) {
        if (args.Length < 2) {
            commandSender.SendMessage(Texts.Get("commands.announce.invalid_usage", ("trigger", Trigger)));
            return;
        }

        var message = $"<SERVER>: {string.Join(" ", args)[(Trigger.Length + 1)..]}";

        foreach (var playerData in _playerData.Values) {
            _netServer.GetUpdateManagerForClient(playerData.Id)?.AddChatMessage(message);
        }
    }
}
