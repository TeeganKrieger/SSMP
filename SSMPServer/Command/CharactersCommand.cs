// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using SSMP.Api.Command;
using SSMP.Api.Command.Server;
using SSMP.Game.Server.World;
using SSMP.Game.Settings;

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
    public string Description => "List, rename or delete the characters of the world, or set their difficulty.";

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
                Answer(commandSender, admin.EditCharacter(arguments[2], arguments[3], by), "Renamed.");
                break;
            case "delete" when arguments.Length == 3:
                commandSender.SendMessage(
                    $"This deletes the character for good. To confirm, give the name twice: " +
                    $"characters delete \"{arguments[2]}\" \"{arguments[2]}\""
                );
                break;
            case "delete" when arguments.Length == 4:
                if (arguments[2] != arguments[3]) {
                    commandSender.SendMessage("The two names are not the same, nothing was deleted.");
                    break;
                }

                Answer(commandSender, admin.EditCharacter(arguments[2], null, by), "Deleted.");
                break;
            case "difficulty" when arguments.Length is 4 or 5:
                SetDifficulty(commandSender, arguments, by);
                break;
            default:
                commandSender.SendMessage(
                    "Usage: characters [list] | characters rename <name> <new name> | characters delete <name> <name> | " +
                    "characters difficulty <name> <preset> | characters difficulty <name> <setting> <value>. " +
                    "Names with spaces go in \"quotes\"."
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
                commandSender.SendMessage($"The presets are: {string.Join(", ", DifficultyProfile.PresetNames)}.");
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
        Answer(commandSender, result, "Set. In a boss fight it takes effect when the fight is over.");
    }

    private void List(ICommandSender commandSender) {
        if (admin.Characters() is not { } characters) {
            Answer(commandSender, AdminResult.NoWorld, "");
            return;
        }

        if (characters.Count == 0) commandSender.SendMessage("The world has no characters yet.");
        foreach (var c in characters) {
            commandSender.SendMessage(
                $"  {c.Name} (id {c.Id[..Math.Min(8, c.Id.Length)]}), last played by {c.LastPlayedBy} " +
                $"{c.LastPlayed:yyyy-MM-dd HH:mm} UTC, {c.Life.ToString().ToLowerInvariant()}, difficulty " +
                $"{c.Difficulty?.Preset ?? "not chosen"}{(c.InUse ? " [playing now]" : "")}"
            );
        }
    }

    internal static void Answer(ICommandSender commandSender, AdminResult result, string done) =>
        commandSender.SendMessage(result switch {
            AdminResult.Ok => done,
            AdminResult.NoWorld => "This server plays no world (see \"World\" in consolesettings.json).",
            AdminResult.NotFound => "Nothing has this name. The list command shows what there is.",
            AdminResult.Ambiguous => "Several have this name: use the id (characters) or folder (worlds) of the list.",
            AdminResult.InUse => "It is in use: a player plays it, or a server has this world open. Nothing changed.",
            AdminResult.BadName => $"A name has 1 to {ServerWorldManager.MaxNameLength} signs.",
            AdminResult.NameTaken => "That name is taken already.",
            AdminResult.NotAllowed => "The gamemode of this world does not allow that.",
            AdminResult.NotSaved => "Changed, but the world could NOT be written to disk. See the log.",
            _ => "That did not work, see the log."
        });
}
