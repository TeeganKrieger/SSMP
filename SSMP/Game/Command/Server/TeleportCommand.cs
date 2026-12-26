// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Linq;
using SSMP.Api.Command;
using SSMP.Api.Command.Server;
using SSMP.Game.Server;
using SSMP.Game.Server.Teleport;
using SSMP.Util;

namespace SSMP.Game.Command.Server;

/// <summary>
/// Command for teleporting to another player.
/// <para>
/// Syntax: <c>/tp &lt;target&gt;</c> teleports the sender to the target player.
/// <c>/tp &lt;player&gt; &lt;target&gt;</c> teleports another player to the target (authorized only).
/// </para>
/// A player may teleport themselves if they are authorized, if the server setting
/// <see cref="Settings.ServerSettings.AllowTeleport"/> is enabled.
/// The server refuses teleports into another scene while the target is in an active boss arena; the client of the
/// teleported player refuses while it is dead, in a scene transition, in a cutscene, at a bench or paused.
/// </summary>
internal class TeleportCommand : IServerCommand, ICommandWithDescription {
    /// <inheritdoc />
    public string Trigger => "/tp";

    /// <inheritdoc />
    public string[] Aliases => ["/goto", "/teleport"];

    /// <inheritdoc />
    public string Description => "Teleport to another player.";

    /// <inheritdoc />
    public bool AuthorizedOnly => false;

    /// <summary>
    /// The server manager instance.
    /// </summary>
    private readonly ServerManager _serverManager;

    /// <summary>
    /// The server teleport manager instance.
    /// </summary>
    private readonly ServerTeleportManager _teleportManager;

    public TeleportCommand(ServerManager serverManager, ServerTeleportManager teleportManager) {
        _serverManager = serverManager;
        _teleportManager = teleportManager;
    }

    /// <inheritdoc />
    public void Execute(ICommandSender commandSender, string[] args) {
        if (args.Length < 2 || args.Length > 3) {
            commandSender.SendMessage($"Usage: {Trigger} <target> or {Trigger} <player> <target>");
            return;
        }

        var senderPlayer = commandSender is IPlayerCommandSender playerCommandSender
            ? FindPlayer(playerCommandSender.Id)
            : null;
        var requestedBy = senderPlayer?.Username ?? "console";

        ServerPlayerData? player;
        string targetName;

        if (args.Length == 3) {
            if (!commandSender.IsAuthorized) {
                Refuse(
                    commandSender, args[1], args[2], requestedBy, "not authorized",
                    "You are not authorized to teleport other players"
                );
                return;
            }

            if (!CommandUtil.TryGetPlayerByName(_serverManager.Players, args[1], out var otherPlayer)) {
                Refuse(
                    commandSender, args[1], args[2], requestedBy, "player not found",
                    $"Cannot teleport: there is no online player named '{args[1]}'"
                );
                return;
            }

            player = (ServerPlayerData) otherPlayer;
            targetName = args[2];
        } else {
            if (senderPlayer == null) {
                commandSender.SendMessage($"Only players can teleport themselves, use: {Trigger} <player> <target>");
                return;
            }

            if (!_teleportManager.MayTeleport(senderPlayer)) {
                Refuse(
                    commandSender, senderPlayer.Username, args[1], requestedBy,
                    "Teleporting is disabled on this server", "Teleporting is disabled on this server"
                );
                return;
            }

            player = senderPlayer;
            targetName = args[1];
        }

        if (!CommandUtil.TryGetPlayerByName(_serverManager.Players, targetName, out var target)) {
            Refuse(
                commandSender, player.Username, targetName, requestedBy, "player not found",
                $"Cannot teleport: there is no online player named '{targetName}'"
            );
            return;
        }

        if (!_teleportManager.TryTeleport(player, (ServerPlayerData) target, requestedBy, out var reason)) {
            commandSender.SendMessage($"Cannot teleport: {reason}");
            return;
        }

        commandSender.SendMessage($"Teleporting '{player.Username}' to '{target.Username}'");
    }

    /// <summary>
    /// Refuse a teleport command: send the message to the command sender and log a <c>teleport_refused</c> event.
    /// </summary>
    /// <param name="commandSender">The command sender to inform.</param>
    /// <param name="player">The (typed) name of the player that would be teleported.</param>
    /// <param name="target">The (typed) name of the target player.</param>
    /// <param name="requestedBy">Who ran the command.</param>
    /// <param name="reason">The reason for the event log.</param>
    /// <param name="message">The chat message for the command sender.</param>
    private static void Refuse(
        ICommandSender commandSender,
        string player,
        string target,
        string requestedBy,
        string reason,
        string message
    ) {
        commandSender.SendMessage(message);
        TestEventLog.Log(
            "teleport_refused",
            ("player", player),
            ("target", target),
            ("by", requestedBy),
            ("side", "server"),
            ("reason", reason)
        );
    }

    /// <summary>
    /// Find the online player data for the given ID.
    /// </summary>
    private ServerPlayerData? FindPlayer(ushort id) {
        return _serverManager.Players.Cast<ServerPlayerData>().FirstOrDefault(p => p.Id == id);
    }
}
