// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Linq;
using SSMP.Api.Command;
using SSMP.Api.Command.Server;
using SSMP.Game.Server;
using SSMP.Util;

namespace SSMP.Game.Command.Server;

/// <summary>
/// Authorized command to read and change the world state the server stores, mainly for tests.
/// <para>
/// <c>/worlddata get &lt;scene&gt; &lt;id&gt;</c> and <c>/worlddata set &lt;scene&gt; &lt;id&gt; &lt;value&gt;</c>
/// for persistent items (bool: true/false, int: -1 to 254, geo rock: hits left).
/// <c>/worlddata get pd &lt;name&gt; [player]</c> and <c>/worlddata set pd &lt;name&gt; &lt;value&gt; [player]</c>
/// for PlayerData (bool, int, float, string); per player variables (e.g. <c>defeated*</c>) need the player.
/// <c>/worlddata reset entities &lt;scene|all&gt;</c> clears the stored entity state (hp etc.) of a scene.
/// A player's own variables need the player too: they are read and written in that player's game, not stored.
/// Changes are stored and sent to the clients. IDs with spaces must be quoted.
/// </para>
/// </summary>
internal class WorldDataCommand : IServerCommand, ICommandWithDescription {
    /// <inheritdoc />
    public string Trigger => "/worlddata";

    /// <inheritdoc />
    public string[] Aliases => ["/wd"];

    /// <inheritdoc />
    public string Description => "Get or set server world data (persistent items, PlayerData).";

    /// <inheritdoc />
    public bool AuthorizedOnly => true;

    /// <summary>
    /// The server manager instance.
    /// </summary>
    private readonly ServerManager _serverManager;

    public WorldDataCommand(ServerManager serverManager) {
        _serverManager = serverManager;
    }

    /// <inheritdoc />
    public void Execute(ICommandSender commandSender, string[] args) {
        var by = commandSender is IPlayerCommandSender playerSender
            ? _serverManager.Players.FirstOrDefault(p => p.Id == playerSender.Id)?.Username ?? "player"
            : "console";

        if (args.Length == 4 && args[1] == "reset" && args[2] == "entities") {
            _serverManager.TryResetEntityData(args[3], by, out var message);
            commandSender.SendMessage(message);
            return;
        }

        if (args.Length >= 2 && args[1] == "get" && args.Length >= 4 && args[2] == "pd") {
            if (!TryGetOptionalPlayer(commandSender, args, 4, out var player)) {
                return;
            }

            if (ServerManager.IsPersonalValue(args[3], player != null)) {
                _serverManager.AskPersonalValue(args[3], null, player, by, commandSender.SendMessage);
                return;
            }

            _serverManager.TryGetPlayerDataWorldData(args[3], player, out var message);
            commandSender.SendMessage(message);
            return;
        }

        if (args.Length >= 2 && args[1] == "set" && args.Length >= 5 && args[2] == "pd") {
            if (!TryGetOptionalPlayer(commandSender, args, 5, out var player)) {
                return;
            }

            if (ServerManager.IsPersonalValue(args[3], player != null)) {
                _serverManager.AskPersonalValue(args[3], args[4], player, by, commandSender.SendMessage);
                return;
            }

            _serverManager.TrySetPlayerDataWorldData(args[3], args[4], player, by, out var message);
            commandSender.SendMessage(message);
            return;
        }

        if (args.Length == 4 && args[1] == "get") {
            _serverManager.TryGetPersistentWorldData(args[2], args[3], out var message);
            commandSender.SendMessage(message);
            return;
        }

        if (args.Length == 5 && args[1] == "set") {
            _serverManager.TrySetPersistentWorldData(args[2], args[3], args[4], by, out var message);
            commandSender.SendMessage(message);
            return;
        }

        commandSender.SendMessage(
            $"Usage: {Trigger} get|set <scene> <id> [value] or {Trigger} get|set pd <name> [value] [player] or {Trigger} reset entities <scene|all>"
        );
    }

    /// <summary>
    /// Get the player named at the given argument index, if present.
    /// </summary>
    private bool TryGetOptionalPlayer(
        ICommandSender commandSender,
        string[] args,
        int index,
        out ServerPlayerData? player
    ) {
        player = null;
        if (args.Length <= index) {
            return true;
        }

        if (!CommandUtil.TryGetPlayerByName(_serverManager.Players, args[index], out var found)) {
            commandSender.SendMessage($"There is no online player named '{args[index]}'");
            return false;
        }

        player = (ServerPlayerData) found;
        return true;
    }
}
