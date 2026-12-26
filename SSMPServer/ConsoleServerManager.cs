// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changes:
// 2026-12-24: Removed the unused save file code and the server start override
// 2026-12-24: Open a world chosen by name, add world and character commands, stop cleanly on Ctrl+C
// 2026-12-24: Save changed settings, allow added commands and a lock for outside control
// 2026-12-25: A new world takes gamemode and rules from the config; a world keeps its own settings

using SSMP.Api.Command.Server;
using SSMP.Game.Server;
using SSMP.Game.Server.World;
using SSMP.Game.Settings;
using SSMP.Game.World;
using SSMP.Logging;
using SSMP.Networking.Packet;
using SSMP.Networking.Server;
using SSMPServer.Command;
using SSMPServer.Logging;

namespace SSMPServer;

/// <summary>
/// Specialization of the server manager for the console program.
/// </summary>
internal class ConsoleServerManager : ServerManager {
    /// <summary>
    /// The exit command for exiting the server.
    /// </summary>
    private readonly IServerCommand _exitCommand;
    /// <summary>
    /// The console settings command for changing console settings.
    /// </summary>
    private readonly IServerCommand _consoleSettingsCommand;
    /// <summary>
    /// The log command for changing log levels.
    /// </summary>
    private readonly IServerCommand _logCommand;

    /// <summary>
    /// The commands around worlds.
    /// </summary>
    private readonly IServerCommand[] _worldCommands;

    /// <summary>
    /// Commands added from outside.
    /// </summary>
    private readonly List<IServerCommand> _addedCommands = [];

    /// <summary>
    /// The worlds beside the program, null if the server plays none.
    /// </summary>
    private WorldStore? _worlds;

    /// <summary>
    /// Held by whoever manages the server from outside the game (a command of the console, the web page), so that they
    /// take turns.
    /// </summary>
    public object ControlLock { get; } = new();

    /// <summary>
    /// Keeps two writes of the settings file apart.
    /// </summary>
    private readonly object _settingsFileLock = new();

    public ConsoleServerManager(
        NetServer netServer,
        PacketManager packetManager,
        ServerSettings serverSettings,
        ConsoleLogger consoleLogger
    ) : base(netServer, packetManager, serverSettings) {
        _exitCommand = new ExitCommand(this);
        _consoleSettingsCommand = new ConsoleSettingsCommand(this, InternalServerSettings, SaveDefaultSettings);
        _logCommand = new LogCommand(consoleLogger);
        _worldCommands = [
            new WorldsCommand(() => _worlds, Worlds),
            new SaveWorldCommand(Worlds),
            new CharactersCommand(new WorldAdmin(Worlds))
        ];
    }

    /// <summary>
    /// Load the world with this name (created if there is none) before the server starts.
    /// </summary>
    /// <param name="root">The folder that holds the worlds.</param>
    /// <param name="name">The name or folder of the world.</param>
    /// <param name="options">The settings that name the gamemode and rules of a new world.</param>
    public void OpenWorld(string root, string name, ConsoleSettings options) {
        _worlds = new WorldStore(root, WorldStore.ComputerId(root));
        var folder = ServerWorldManager.OpenOrCreate(
            _worlds, name,
            worldName => NewWorldOptions.Create(
                worldName, options.Gamemode, options.Preset, options.Rules, InternalServerSettings
            ),
            out var created
        );
        if (!created && (!string.IsNullOrWhiteSpace(options.Gamemode) || !string.IsNullOrWhiteSpace(options.Preset) ||
                         options.Rules is { Count: > 0 })) {
            Logger.Info(
                $"The world '{name}' exists already: \"Gamemode\", \"Preset\" and \"Rules\" of " +
                "consolesettings.json only count for a new world"
            );
        }

        Worlds.Open(_worlds, folder);
        Logger.Info($"World '{name}' opened from {Path.Combine(root, folder)}");
    }

    /// <summary>
    /// Add a command before the server starts.
    /// </summary>
    public void AddCommand(IServerCommand command) => _addedCommands.Add(command);

    /// <summary>
    /// Every change of the settings is kept, also one made by an admin in the game.
    /// </summary>
    public override void OnUpdateServerSettings() {
        base.OnUpdateServerSettings();
        SaveDefaultSettings();
    }

    /// <summary>
    /// With a world open its settings are kept in it, and the file only gives those of new worlds.
    /// </summary>
    public void SaveDefaultSettings() {
        if (Worlds.IsOpen) return;

        lock (_settingsFileLock) ConfigManager.SaveServerSettings(InternalServerSettings);
    }

    /// <inheritdoc />
    public override void Initialize() {
        base.Initialize();

        // Start loading addons
        AddonManager.LoadAddons();

        // Register a callback for when the application is closed to stop the server
        AppDomain.CurrentDomain.ProcessExit += (_, _) => {
            if (Environment.ExitCode == 5) {
                return;
            }

            Stop();
        };

        // Ctrl+C: stop, so that the world is saved
        Console.CancelKeyPress += (_, args) => {
            args.Cancel = true;
            Stop();
            Environment.Exit(5);
        };
    }

    /// <inheritdoc />
    protected override void RegisterCommands() {
        base.RegisterCommands();

        CommandManager.RegisterCommand(_exitCommand);
        CommandManager.RegisterCommand(_consoleSettingsCommand);
        CommandManager.RegisterCommand(_logCommand);
        foreach (var command in _worldCommands) CommandManager.RegisterCommand(command);
        foreach (var command in _addedCommands) CommandManager.RegisterCommand(command);
    }

    /// <inheritdoc />
    protected override void DeregisterCommands() {
        base.DeregisterCommands();
        
        CommandManager.DeregisterCommand(_exitCommand);
        CommandManager.DeregisterCommand(_consoleSettingsCommand);
        CommandManager.DeregisterCommand(_logCommand);
        foreach (var command in _worldCommands) CommandManager.DeregisterCommand(command);
        foreach (var command in _addedCommands) CommandManager.DeregisterCommand(command);
    }
}
