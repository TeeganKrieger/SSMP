// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using SSMP.Api.Command;
using SSMP.Api.Command.Server;
using SSMP.Game.Server.World;
using SSMP.Game.World;

namespace SSMPServer.Command;

/// <summary>
/// Command that lists the worlds of the server.
/// </summary>
internal class WorldsCommand(Func<WorldStore?> store, ServerWorldManager worlds)
    : IServerCommand, ICommandWithDescription {
    /// <inheritdoc />
    public string Trigger => "/worlds";

    /// <inheritdoc />
    public string[] Aliases => [];

    /// <inheritdoc />
    public string Description => "List, rename or delete the saved worlds.";

    /// <inheritdoc />
    public bool AuthorizedOnly => true;

    /// <inheritdoc />
    public void Execute(ICommandSender commandSender, string[] arguments) {
        if (store() is not { } worldStore) {
            commandSender.SendMessage("This server plays no world (see \"World\" in consolesettings.json)");
            return;
        }

        var action = arguments.Length > 1 ? arguments[1].ToLowerInvariant() : "list";
        if (action != "list") {
            Edit(commandSender, action, arguments);
            return;
        }

        var open = worlds.Folder;
        foreach (var world in worldStore.List()) {
            commandSender.SendMessage(
                $"{(world.Folder == open ? "* " : "  ")}{world.Meta.Name} (folder '{world.Folder}'): {Mode(world.Meta)}, " +
                $"act {world.Meta.Act}, " +
                $"last played {world.Meta.LastPlayed:yyyy-MM-dd HH:mm} UTC, characters: " +
                (world.Characters.Count == 0 ? "none" : string.Join(", ", world.Characters.Select(c => c.Name))) +
                (world.FromBackup ? " [damaged, loaded from a backup]" : "")
            );
        }

        foreach (var folder in worldStore.Unreadable()) {
            commandSender.SendMessage($"  folder '{folder}': CANNOT BE READ");
        }

        if (worlds.DiskError is { } error) commandSender.SendMessage($"WARNING: the world is not being saved: {error}");
    }

    private static string Mode(WorldMeta meta) => meta.Gamemode == Gamemode.Standard
        ? "Standard"
        : $"{(meta.Gamemode == Gamemode.SteelSoul ? "Steel Soul" : meta.Gamemode.ToString())}, preset {meta.Preset}" +
          (meta.RunOver ? ", run over" : "");

    /// <summary>Only who sits at the server may change worlds.</summary>
    private void Edit(ICommandSender commandSender, string action, string[] arguments) {
        if (commandSender is IPlayerCommandSender) {
            commandSender.SendMessage("Worlds can only be renamed or deleted on the server's console.");
            return;
        }

        var admin = new WorldAdmin(worlds);
        switch (action) {
            case "rename" when arguments.Length == 4:
                CharactersCommand.Answer(
                    commandSender, admin.EditWorld(arguments[2], arguments[3], "console"), "Renamed."
                );
                break;
            case "delete" when arguments.Length == 3:
                commandSender.SendMessage(
                    $"This removes the world. To confirm, give the name twice: " +
                    $"worlds delete \"{arguments[2]}\" \"{arguments[2]}\""
                );
                break;
            case "delete" when arguments.Length == 4:
                if (arguments[2] != arguments[3]) {
                    commandSender.SendMessage("The two names are not the same, nothing was deleted.");
                    break;
                }

                CharactersCommand.Answer(
                    commandSender, admin.EditWorld(arguments[2], null, "console"),
                    "Deleted. It was moved to the folder of deleted worlds inside \"worlds\"."
                );
                break;
            default:
                commandSender.SendMessage(
                    "Usage: worlds [list] | worlds rename <name> <new name> | worlds delete <name> <name>. " +
                    "Names with spaces go in \"quotes\"."
                );
                break;
        }
    }
}
