using System.Linq;
using SSMP.Api.Command;
using SSMP.Api.Command.Server;
using SSMP.Game.Server;
using SSMP.Game.Server.Difficulty;
using SSMP.Game.Settings;
using SSMP.Util;

namespace SSMP.Game.Command.Server;

/// <summary>
/// Command for viewing and changing per-player difficulty (assist) profiles.
/// <para>
/// Syntax:
/// <c>/difficulty</c> (show own),
/// <c>/difficulty presets</c> (list presets and settings),
/// <c>/difficulty &lt;player&gt;</c> (show),
/// <c>/difficulty &lt;player&gt; &lt;preset&gt;</c>,
/// <c>/difficulty &lt;player&gt; reset</c>,
/// <c>/difficulty &lt;player&gt; set &lt;setting&gt; &lt;value&gt;</c>.
/// <c>&lt;player&gt;</c> is an online username, an authentication key (also for offline players), or "me".
/// Shorthands for the sender: <c>/difficulty &lt;preset&gt;</c> and <c>/difficulty set &lt;setting&gt; &lt;value&gt;</c>.
/// </para>
/// Changing someone else's profile requires authorization. Players may change their own profile only if the server
/// setting <see cref="ServerSettings.AllowSelfDifficulty"/> is enabled, and may never grant themselves teleport.
/// </summary>
internal class DifficultyCommand : IServerCommand, ICommandWithDescription {
    /// <inheritdoc />
    public string Trigger => "/difficulty";

    /// <inheritdoc />
    public string[] Aliases => ["/diff", "/assist"];

    /// <inheritdoc />
    public string Description => "View or change the difficulty (assist) profile of a player.";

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

    /// <summary>
    /// The server settings.
    /// </summary>
    private readonly ServerSettings _serverSettings;

    public DifficultyCommand(
        ServerManager serverManager,
        ServerDifficultyManager difficultyManager,
        ServerSettings serverSettings
    ) {
        _serverManager = serverManager;
        _difficultyManager = difficultyManager;
        _serverSettings = serverSettings;
    }

    /// <inheritdoc />
    public void Execute(ICommandSender commandSender, string[] args) {
        var senderPlayer = GetSenderPlayer(commandSender);

        if (args.Length < 2) {
            if (senderPlayer == null) {
                SendUsage(commandSender);
                return;
            }

            ShowProfile(commandSender, senderPlayer.Username, senderPlayer.AuthKey);
            return;
        }

        var first = args[1].ToLowerInvariant();
        if (first is "presets" or "list" or "help") {
            SendPresets(commandSender);
            return;
        }

        string targetName;
        string targetAuthKey;
        int restIndex;

        if (TryResolveTarget(args[1], senderPlayer, out var resolvedName, out var resolvedAuthKey)) {
            targetName = resolvedName;
            targetAuthKey = resolvedAuthKey;
            restIndex = 2;
        } else if (senderPlayer != null && (first == "set" || first == "reset" || IsPresetName(first))) {
            // Shorthand that targets the sender: "/difficulty <preset>" or "/difficulty set <setting> <value>"
            targetName = senderPlayer.Username;
            targetAuthKey = senderPlayer.AuthKey;
            restIndex = 1;
        } else {
            commandSender.SendMessage($"Could not find player with name or auth key '{args[1]}'");
            return;
        }

        var isSelf = senderPlayer != null && senderPlayer.AuthKey == targetAuthKey;

        if (!isSelf && !commandSender.IsAuthorized) {
            commandSender.SendMessage("You are not authorized to view or change the difficulty of other players");
            return;
        }

        if (args.Length <= restIndex) {
            ShowProfile(commandSender, targetName, targetAuthKey);
            return;
        }

        var canChange = commandSender.IsAuthorized || (isSelf && _serverSettings.AllowSelfDifficulty);
        if (!canChange) {
            commandSender.SendMessage("You are not allowed to change your own difficulty on this server");
            return;
        }

        var current = _difficultyManager.GetProfile(targetAuthKey);
        var action = args[restIndex].ToLowerInvariant();
        DifficultyProfile newProfile;

        if (action == "set") {
            if (args.Length < restIndex + 3) {
                commandSender.SendMessage($"Usage: {Trigger} <player> set <setting> <value>");
                return;
            }

            var settingName = args[restIndex + 1];
            var normalizedSetting = settingName.ToLowerInvariant().Replace("_", "").Replace("-", "");
            if (!commandSender.IsAuthorized && normalizedSetting is "teleport" or "allowteleport" or "tp") {
                commandSender.SendMessage("Only authorized players can grant teleport permission");
                return;
            }

            newProfile = current.Clone();
            if (!newProfile.TrySetSetting(settingName, args[restIndex + 2], out var error)) {
                commandSender.SendMessage(error);
                return;
            }
        } else {
            var presetName = action == "reset" ? DifficultyProfile.NormalPresetName : action;
            if (!DifficultyProfile.TryCreateFromPreset(presetName, current, out newProfile)) {
                commandSender.SendMessage(
                    $"Unknown preset '{action}'. Presets: {string.Join(", ", DifficultyProfile.PresetNames)}"
                );
                return;
            }
        }

        var changedBy = senderPlayer?.Username ?? "console";
        _difficultyManager.SetProfile(targetAuthKey, targetName, newProfile, changedBy);

        commandSender.SendMessage($"Difficulty of '{targetName}' changed:");
        SendLines(commandSender, newProfile.ToDisplayString());
    }

    /// <summary>
    /// Try to resolve the given identifier to a player name and auth key.
    /// </summary>
    /// <param name="identifier">"me"/"self", an online username or an auth key.</param>
    /// <param name="senderPlayer">The player that sent the command, if any.</param>
    /// <param name="name">The resolved display name.</param>
    /// <param name="authKey">The resolved auth key.</param>
    /// <returns>True if the identifier was resolved, false otherwise.</returns>
    private bool TryResolveTarget(
        string identifier,
        ServerPlayerData? senderPlayer,
        out string name,
        out string authKey
    ) {
        name = "";
        authKey = "";

        var lower = identifier.ToLowerInvariant();
        if (lower is "me" or "self") {
            if (senderPlayer == null) {
                return false;
            }

            name = senderPlayer.Username;
            authKey = senderPlayer.AuthKey;
            return true;
        }

        if (CommandUtil.TryGetPlayerByName(_serverManager.Players, identifier, out var player)) {
            name = player.Username;
            authKey = player.AuthKey;
            return true;
        }

        if (AuthUtil.IsValidAuthKey(identifier)) {
            var players = _serverManager.Players.Cast<ServerPlayerData>().ToList();
            if (CommandUtil.TryGetPlayerByAuthKey(players, identifier, out var playerWithKey)) {
                name = playerWithKey.Username;
                authKey = playerWithKey.AuthKey;
            } else {
                name = "offline player";
                authKey = identifier;
            }

            return true;
        }

        return false;
    }

    /// <summary>
    /// Get the online player data of the command sender, or null if the sender is not a player.
    /// </summary>
    private ServerPlayerData? GetSenderPlayer(ICommandSender commandSender) {
        if (commandSender is not IPlayerCommandSender playerCommandSender) {
            return null;
        }

        return _serverManager.Players
                             .Cast<ServerPlayerData>()
                             .FirstOrDefault(p => p.Id == playerCommandSender.Id);
    }

    /// <summary>
    /// Send the profile of the given player to the command sender.
    /// </summary>
    private void ShowProfile(ICommandSender commandSender, string name, string authKey) {
        var profile = _difficultyManager.GetProfile(authKey);
        commandSender.SendMessage($"Difficulty of '{name}':");
        SendLines(commandSender, profile.ToDisplayString());
    }

    /// <summary>
    /// Send the list of presets and settings to the command sender.
    /// </summary>
    private void SendPresets(ICommandSender commandSender) {
        commandSender.SendMessage($"Presets: {string.Join(", ", DifficultyProfile.PresetNames)}");
        commandSender.SendMessage("Settings:");
        foreach (var (name, description) in DifficultyProfile.SettingDescriptions) {
            commandSender.SendMessage($"  {name}: {description}");
        }

        SendUsage(commandSender);
    }

    /// <summary>
    /// Send the usage of this command to the command sender.
    /// </summary>
    private void SendUsage(ICommandSender commandSender) {
        commandSender.SendMessage($"Usage: {Trigger} [player|me] [preset|reset|set <setting> <value>]");
    }

    /// <summary>
    /// Whether the given string is the name of a preset.
    /// </summary>
    private static bool IsPresetName(string name) {
        return DifficultyProfile.PresetNames.Contains(name.ToLowerInvariant());
    }

    /// <summary>
    /// Send a multi-line message line by line, since chat messages are sent per line.
    /// </summary>
    private static void SendLines(ICommandSender commandSender, string message) {
        foreach (var line in message.Split('\n')) {
            commandSender.SendMessage(line);
        }
    }
}
