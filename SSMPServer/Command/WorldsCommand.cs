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
    public string Description => "List the saved worlds.";

    /// <inheritdoc />
    public bool AuthorizedOnly => true;

    /// <inheritdoc />
    public void Execute(ICommandSender commandSender, string[] arguments) {
        if (store() is not { } worldStore) {
            commandSender.SendMessage("This server plays no world (see \"World\" in consolesettings.json)");
            return;
        }

        var open = worlds.Folder;
        foreach (var world in worldStore.List()) {
            commandSender.SendMessage(
                $"{(world.Folder == open ? "* " : "  ")}{world.Meta.Name} (folder '{world.Folder}'): act {world.Meta.Act}, " +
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
}
