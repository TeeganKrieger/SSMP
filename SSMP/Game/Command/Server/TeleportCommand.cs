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
/// <see cref="Settings.ServerSettings.AllowTeleport"/> is enabled, or if their difficulty profile allows it.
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
                commandSender.SendMessage("You are not authorized to teleport other players");
                return;
            }

            if (!CommandUtil.TryGetPlayerByName(_serverManager.Players, args[1], out var otherPlayer)) {
                commandSender.SendMessage($"Could not find player '{args[1]}'");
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
                commandSender.SendMessage("Teleporting is disabled on this server");
                TestEventLog.Log(
                    "teleport_refused",
                    ("player", senderPlayer.Username),
                    ("target", args[1]),
                    ("by", requestedBy),
                    ("side", "server"),
                    ("reason", "Teleporting is disabled on this server")
                );
                return;
            }

            player = senderPlayer;
            targetName = args[1];
        }

        if (!CommandUtil.TryGetPlayerByName(_serverManager.Players, targetName, out var target)) {
            commandSender.SendMessage($"Could not find player '{targetName}'");
            return;
        }

        if (!_teleportManager.TryTeleport(player, (ServerPlayerData) target, requestedBy, out var reason)) {
            commandSender.SendMessage($"Cannot teleport: {reason}");
            return;
        }

        commandSender.SendMessage($"Teleporting '{player.Username}' to '{target.Username}'");
    }

    /// <summary>
    /// Find the online player data for the given ID.
    /// </summary>
    private ServerPlayerData? FindPlayer(ushort id) {
        return _serverManager.Players.Cast<ServerPlayerData>().FirstOrDefault(p => p.Id == id);
    }
}
