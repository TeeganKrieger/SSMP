// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections.Generic;
using System.Linq;
using SSMP.Api.Command;
using SSMP.Api.Command.Server;
using SSMP.Game.Client.Save;
using SSMP.Game.Server;
using SSMP.Game.World;
using SSMP.Util;

namespace SSMP.Game.Command.Server;

/// <summary>
/// Admin command that gives a player something for their character: <c>/give &lt;player&gt; &lt;item&gt;</c>,
/// <c>/give &lt;player&gt; catchup</c> and <c>/give list [filter]</c>. The player's game does the giving and answers.
/// </summary>
internal class GiveCommand : IServerCommand, ICommandWithDescription {
    private const int MostListed = 80;
    private const int PerLine = 10;

    /// <inheritdoc />
    public string Trigger => "/give";

    /// <inheritdoc />
    public string[] Aliases => [];

    /// <inheritdoc />
    public string Description => "Give a player an ability or item, or what most others have (catchup).";

    /// <inheritdoc />
    public bool AuthorizedOnly => true;

    private readonly ServerManager _serverManager;

    public GiveCommand(ServerManager serverManager) {
        _serverManager = serverManager;
    }

    private static IEnumerable<string> OwnBools() =>
        SaveDataMapping.Instance.PlayerDataVarProperties
                       .Where(p => p.Value.Class == SaveDataMapping.SaveClass.Personal &&
                                   p.Value.VarType == "System.Boolean")
                       .Select(p => p.Key!);

    /// <inheritdoc />
    public void Execute(ICommandSender commandSender, string[] args) {
        if (args.Length >= 2 && args[1] == "list") {
            List(commandSender, args.Length > 2 ? string.Join(" ", args.Skip(2)) : "");
            return;
        }

        if (args.Length < 3) {
            commandSender.SendMessage($"Usage: {Trigger} <player> <item|catchup> or {Trigger} list [filter]");
            return;
        }

        if (!CommandUtil.TryGetPlayerByName(_serverManager.Players, args[1], out var player)) {
            commandSender.SendMessage($"There is no online player named '{args[1]}'");
            return;
        }

        var by = commandSender is IPlayerCommandSender playerSender
            ? _serverManager.Players.FirstOrDefault(p => p.Id == playerSender.Id)?.Username ?? "An admin"
            : "The server";
        var name = player.Username;
        void Reply(string text) => commandSender.SendMessage($"{name}: {text}");

        var wanted = string.Join(" ", args.Skip(2));
        if (wanted == "catchup") {
            _serverManager.Worlds.CatchUpNow(player.Id, by, Reply);
            return;
        }

        if (GiveNames.Resolve(wanted, OwnBools()) is not { } grants) {
            commandSender.SendMessage($"Unknown item '{wanted}', see {Trigger} list {wanted}");
            return;
        }

        TestEventLog.Log("give_command", ("player", name), ("item", wanted), ("by", by));
        _serverManager.Worlds.Ask(player.Id, new PersonalRequest { Grants = [..grants], By = by }, Reply);
    }

    private void List(ICommandSender commandSender, string filter) {
        var names = GiveNames.List(filter, OwnBools());
        for (var i = 0; i < System.Math.Min(names.Count, MostListed); i += PerLine) {
            commandSender.SendMessage(string.Join(", ", names.Skip(i).Take(System.Math.Min(PerLine, MostListed - i))));
        }

        if (names.Count > MostListed) commandSender.SendMessage($"and {names.Count - MostListed} more, add a filter");
        commandSender.SendMessage("Also: tool:<name>, crest:<name>, item:<name> by the game's names, and catchup");
    }
}
