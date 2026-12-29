// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Linq;
using SSMP.Api.Command;
using SSMP.Api.Command.Server;
using SSMP.Game.Server;
using SSMP.Game.Server.Difficulty;
using SSMP.Util;

namespace SSMP.Game.Command.Server;

/// <summary>
/// Read-only server command for viewing the difficulty (assist) profiles that players chose for themselves.
/// <para>
/// Syntax: <c>/difficulty</c> lists the profile of every online player, <c>/difficulty &lt;player&gt;</c> shows the
/// profile of a single player.
/// </para>
/// In a world the difficulty belongs to the character and is chosen when it is created; without one, players change their
/// own profile on the client, which forwards <c>/difficulty &lt;player&gt;</c> to this command.
/// </summary>
internal class DifficultyCommand : IServerCommand, ICommandWithDescription {
    /// <inheritdoc />
    public string Trigger => "/difficulty";

    /// <inheritdoc />
    public string[] Aliases => ["/diff", "/assist"];

    /// <inheritdoc />
    public string Description => Texts.Get("commands.difficulty_of_others.description");

    /// <inheritdoc />
    public bool AuthorizedOnly => false;

    /// <summary>
    /// The server manager instance.
    /// </summary>
    private readonly ServerManager _serverManager;

    /// <summary>
    /// The server difficulty manager instance.
    /// </summary>
    private readonly ServerDifficultyManager _difficultyManager;

    public DifficultyCommand(ServerManager serverManager, ServerDifficultyManager difficultyManager) {
        _serverManager = serverManager;
        _difficultyManager = difficultyManager;
    }

    /// <inheritdoc />
    public void Execute(ICommandSender commandSender, string[] args) {
        if (args.Length < 2) {
            var players = _serverManager.Players.Cast<ServerPlayerData>().ToList();
            if (players.Count == 0) {
                commandSender.SendMessage(Texts.Get("commands.difficulty_of_others.no_players_are_online"));
                return;
            }

            foreach (var player in players) {
                SendProfile(commandSender, player);
            }

            return;
        }

        var target = _difficultyManager.FindPlayer(args[1]);
        TestEventLog.Log(
            "difficulty_view",
            ("by", GetSenderName(commandSender)),
            ("target", target?.Username ?? args[1]),
            ("found", target != null),
            ("profile", target?.Difficulty.ToLogObject())
        );

        if (target == null) {
            commandSender.SendMessage(Texts.Get("commands.difficulty_of_others.could_not_find_online_player", ("player", args[1])));
            return;
        }

        SendProfile(commandSender, target);
    }

    /// <summary>
    /// Get the name of the command sender for logging: the username of the player, or "console".
    /// </summary>
    private string GetSenderName(ICommandSender commandSender) {
        if (commandSender is not IPlayerCommandSender playerCommandSender) {
            return "console";
        }

        return _serverManager.Players
                             .Cast<ServerPlayerData>()
                             .FirstOrDefault(p => p.Id == playerCommandSender.Id)?.Username ?? "unknown";
    }

    /// <summary>
    /// Send the profile of the given player to the command sender, one line at a time.
    /// </summary>
    private static void SendProfile(ICommandSender commandSender, ServerPlayerData player) {
        var lines = player.Difficulty.ToDisplayString().Split('\n');
        commandSender.SendMessage(Texts.Get("commands.difficulty_of_others.difficulty_of", ("player", player.Username), ("profile", lines[0])));
        foreach (var line in lines.Skip(1)) {
            commandSender.SendMessage(line);
        }
    }
}
