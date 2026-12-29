// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using SSMP.Api.Command;
using SSMP.Api.Command.Server;
using SSMP.Game.Server.World;
using SSMP.Game.World;
using SSMP.Util;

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
    public string Description => Texts.Get("commands.worlds.description");

    /// <inheritdoc />
    public bool AuthorizedOnly => true;

    /// <inheritdoc />
    public void Execute(ICommandSender commandSender, string[] arguments) {
        if (store() is not { } worldStore) {
            commandSender.SendMessage(Texts.Get("commands.worlds.no_world"));
            return;
        }

        var action = arguments.Length > 1 ? arguments[1].ToLowerInvariant() : "list";
        if (action != "list") {
            Edit(commandSender, action, arguments);
            return;
        }

        var open = worlds.Folder;
        foreach (var world in worldStore.List()) {
            var characters = world.Characters.Count == 0
                ? Texts.Get("commands.worlds.no_characters")
                : string.Join(", ", world.Characters.Select(c => c.Name));
            var row = Texts.Get("commands.worlds.row", ("name", world.Meta.Name), ("folder", world.Folder), ("mode", Mode(world.Meta)), ("act", world.Meta.Act), ("played", $"{world.Meta.LastPlayed:yyyy-MM-dd HH:mm}"), ("characters", characters));
            if (world.FromBackup) row = Texts.Get("commands.worlds.from_backup_row", ("row", row));
            commandSender.SendMessage((world.Folder == open ? "* " : "  ") + row);
        }

        foreach (var folder in worldStore.Unreadable()) {
            commandSender.SendMessage(Texts.Get("commands.worlds.unreadable_row", ("folder", folder)));
        }

        if (worlds.DiskError is { } error) commandSender.SendMessage(Texts.Get("commands.worlds.not_saved", ("error", error)));
    }

    private static string Mode(WorldMeta meta) => meta.Gamemode == Gamemode.Standard
        ? Texts.Get("commands.worlds.standard")
        : ModeAndPreset(meta);

    private static string ModeAndPreset(WorldMeta meta) {
        var mode = meta.Gamemode == Gamemode.SteelSoul ? Texts.Get("commands.worlds.steel_soul") : meta.Gamemode.ToString();
        var line = Texts.Get("commands.worlds.mode_and_preset", ("mode", mode), ("preset", meta.Preset));
        return meta.RunOver ? Texts.Get("commands.worlds.run_over_row", ("row", line)) : line;
    }

    /// <summary>Only who sits at the server may change worlds.</summary>
    private void Edit(ICommandSender commandSender, string action, string[] arguments) {
        if (commandSender is IPlayerCommandSender) {
            commandSender.SendMessage(Texts.Get("commands.worlds.console_only"));
            return;
        }

        var admin = new WorldAdmin(worlds);
        switch (action) {
            case "rename" when arguments.Length == 4:
                CharactersCommand.Answer(
                    commandSender, admin.EditWorld(arguments[2], arguments[3], "console"), Texts.Get("commands.worlds.renamed")
                );
                break;
            case "delete" when arguments.Length == 3:
                commandSender.SendMessage(
                    Texts.Get("commands.worlds.confirm_delete", ("name", arguments[2]))
                );
                break;
            case "delete" when arguments.Length == 4:
                if (arguments[2] != arguments[3]) {
                    commandSender.SendMessage(Texts.Get("commands.worlds.names_differ"));
                    break;
                }

                CharactersCommand.Answer(
                    commandSender, admin.EditWorld(arguments[2], null, "console"),
                    Texts.Get("commands.worlds.deleted")
                );
                break;
            default:
                commandSender.SendMessage(
                    Texts.Get("commands.worlds.usage")
                );
                break;
        }
    }
}
