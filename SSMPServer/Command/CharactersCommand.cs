// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using SSMP.Api.Command;
using SSMP.Api.Command.Server;
using SSMP.Game.Server.World;
using SSMP.Game.Settings;
using SSMP.Util;

namespace SSMPServer.Command;

/// <summary>
/// Command that lists, renames and deletes the characters of the open world.
/// </summary>
internal class CharactersCommand(WorldAdmin admin) : IServerCommand, ICommandWithDescription {
    /// <inheritdoc />
    public string Trigger => "/characters";

    /// <inheritdoc />
    public string[] Aliases => [];

    /// <inheritdoc />
    public string Description => Texts.Get("commands.characters.description");

    /// <inheritdoc />
    public bool AuthorizedOnly => true;

    /// <inheritdoc />
    public void Execute(ICommandSender commandSender, string[] arguments) {
        var by = commandSender is IPlayerCommandSender ? "admin" : "console";
        switch (arguments.Length > 1 ? arguments[1].ToLowerInvariant() : "list") {
            case "list" when arguments.Length <= 2:
                List(commandSender);
                break;
            case "rename" when arguments.Length == 4:
                Answer(commandSender, admin.EditCharacter(arguments[2], arguments[3], by), Texts.Get("commands.characters.renamed"));
                break;
            case "delete" when arguments.Length == 3:
                commandSender.SendMessage(
                    Texts.Get("commands.characters.confirm_delete", ("name", arguments[2]))
                );
                break;
            case "delete" when arguments.Length == 4:
                if (arguments[2] != arguments[3]) {
                    commandSender.SendMessage(Texts.Get("commands.characters.names_differ"));
                    break;
                }

                Answer(commandSender, admin.EditCharacter(arguments[2], null, by), Texts.Get("commands.characters.deleted"));
                break;
            case "difficulty" when arguments.Length is 4 or 5:
                SetDifficulty(commandSender, arguments, by);
                break;
            default:
                commandSender.SendMessage(
                    Texts.Get("commands.characters.usage")
                );
                break;
        }
    }

    private void SetDifficulty(ICommandSender commandSender, string[] arguments, string by) {
        var found = admin.FindCharacter(arguments[2], out var character);
        if (found != AdminResult.Ok) {
            Answer(commandSender, found, "");
            return;
        }

        DifficultyProfile profile;
        if (arguments.Length == 4) {
            if (!DifficultyProfile.TryCreateFromPreset(arguments[3], out profile)) {
                commandSender.SendMessage(Texts.Get("commands.characters.presets", ("presets", string.Join(", ", DifficultyProfile.PresetNames))));
                return;
            }
        } else {
            profile = character!.Difficulty?.Clone() ?? new DifficultyProfile();
            if (!profile.TrySetSetting(arguments[3], arguments[4], out var message)) {
                commandSender.SendMessage(message);
                return;
            }
        }

        var result = admin.SetDifficulty(character!.Id, profile, by);
        Answer(commandSender, result, Texts.Get("commands.characters.set"));
    }

    private void List(ICommandSender commandSender) {
        if (admin.Characters() is not { } characters) {
            Answer(commandSender, AdminResult.NoWorld, "");
            return;
        }

        if (characters.Count == 0) commandSender.SendMessage(Texts.Get("commands.characters.none"));
        foreach (var c in characters) {
            var difficulty = c.Difficulty?.Preset ?? Texts.Get("commands.characters.not_chosen");
            var row = Texts.Get("commands.characters.row", ("name", c.Name), ("id", c.Id[..Math.Min(8, c.Id.Length)]), ("player", c.LastPlayedBy), ("played", $"{c.LastPlayed:yyyy-MM-dd HH:mm}"), ("life", c.Life.ToString().ToLowerInvariant()), ("difficulty", difficulty));
            commandSender.SendMessage(c.InUse ? Texts.Get("commands.characters.row_playing", ("row", row)) : row);
        }
    }

    internal static void Answer(ICommandSender commandSender, AdminResult result, string done) =>
        commandSender.SendMessage(result switch {
            AdminResult.Ok => done,
            AdminResult.NoWorld => Texts.Get("commands.characters.no_world"),
            AdminResult.NotFound => Texts.Get("commands.characters.not_found"),
            AdminResult.Ambiguous => Texts.Get("commands.characters.several"),
            AdminResult.InUse => Texts.Get("commands.characters.in_use"),
            AdminResult.BadName => Texts.Get("commands.characters.name_length", ("longest", ServerWorldManager.MaxNameLength)),
            AdminResult.NameTaken => Texts.Get("commands.characters.name_taken"),
            AdminResult.NotAllowed => Texts.Get("commands.characters.not_in_gamemode"),
            AdminResult.NotSaved => Texts.Get("commands.characters.not_written"),
            _ => Texts.Get("commands.characters.failed")
        });
}
